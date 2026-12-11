using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using AquilaLocal.Companion;
using AquilaLocal.Companion.Pictures;

namespace AquilaLocal;

/// <summary>
/// Inspect every active imagegen/video setting, resolved model file, exact sd-cli.exe command line,
/// and hardcoded/model-level restriction — and edit per-model overrides directly.
/// </summary>
public sealed class ImagegenSettingsWindow : AquilaWindow
{
	private const string VideoKey = "video";

	private readonly Settings settings;
	private readonly PictureEngine drawer;
	private readonly Action saveSettings;
	private readonly PictureTuningSet draft;
	private readonly bool useReferences;
	private readonly bool videoFast;

	private readonly ComboBox modelPicker = new ComboBox { Width = 320, HorizontalAlignment = HorizontalAlignment.Left };
	private readonly StackPanel editorHost = new StackPanel();
	private readonly TextBox reportBox = new TextBox
	{
		IsReadOnly = true,
		AcceptsReturn = true,
		TextWrapping = TextWrapping.NoWrap,
		FontFamily = Ui.FontMono,
		FontSize = 12,
		Height = 320,
		VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
		HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
		VerticalContentAlignment = VerticalAlignment.Top
	};
	private readonly TextBlock status = new TextBlock { TextWrapping = TextWrapping.Wrap };

	private string currentKey;
	private bool loadingForm;

	public ImagegenSettingsWindow(Settings settings, PictureEngine drawer, string initialModel, bool useReferences, bool videoFast, Action saveSettings)
	{
		this.settings = settings;
		this.drawer = drawer;
		this.useReferences = useReferences;
		this.videoFast = videoFast;
		this.saveSettings = saveSettings;
		this.draft = (settings.Pictures.Tuning ?? new PictureTuningSet()).Clone();
		this.currentKey = PictureModels.IsKnown(initialModel) ? initialModel : PictureModels.Fast;

		base.Title = "Aquila · Imagegen Settings & Restrictions";
		base.Width = 860;
		base.Height = 900;
		base.MinWidth = 680;
		base.MinHeight = 620;
		base.WindowStartupLocation = WindowStartupLocation.CenterOwner;
		CloseOnEscape = true;

		foreach ((string key, string label) in PictureModels.All)
		{
			modelPicker.Items.Add(new ComboBoxItem { Content = label, Tag = key });
		}
		modelPicker.Items.Add(new ComboBoxItem { Content = "Wan 2.2 I2V A14B (video)", Tag = VideoKey });
		modelPicker.SelectedIndex = Math.Max(0, PictureModels.IndexOf(currentKey));
		modelPicker.SelectionChanged += delegate
		{
			if (modelPicker.SelectedItem is ComboBoxItem item && item.Tag is string key && key != currentKey)
			{
				currentKey = key;
				BuildEditor();
				RefreshReport();
			}
		};

		StackPanel topRow = new StackPanel { Orientation = Orientation.Horizontal };
		topRow.Children.Add(modelPicker);
		Button resetModel = Ui.Button("Reset this model", "Btn.Secondary", delegate
		{
			if (currentKey == VideoKey)
			{
				draft.Video.Reset();
			}
			else
			{
				draft.For(currentKey).Reset();
			}
			BuildEditor();
			RefreshReport();
			Ok("Reset this model's overrides to defaults (press Save to keep).");
		});
		resetModel.Margin = new Thickness(10, 0, 0, 0);
		topRow.Children.Add(resetModel);

		Button resetAll = Ui.Button("Reset all", "Btn.Ghost", delegate
		{
			draft.ResetAll();
			BuildEditor();
			RefreshReport();
			Ok("Reset all model overrides to defaults (press Save to keep).");
		});
		resetAll.Margin = new Thickness(6, 0, 0, 0);
		topRow.Children.Add(resetAll);

		StackPanel body = new StackPanel();
		body.Children.Add(Ui.Field("Inspect / override model", topRow, "Leave any override blank (or Default) to use Aquila's built-in setting for that model."));
		body.Children.Add(Ui.Field("Editable overrides", editorHost));

		StackPanel reportHeader = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 6) };
		Button copyReport = Ui.Button("Copy report", "Btn.Secondary", delegate
		{
			try
			{
				Clipboard.SetText(reportBox.Text);
				Ok("Copied settings & restrictions report to clipboard.");
			}
			catch (Exception ex) when (ex is System.Runtime.InteropServices.ExternalException || ex is UnauthorizedAccessException)
			{
				Problem("Couldn't copy to clipboard: " + ex.Message);
			}
		});
		reportHeader.Children.Add(copyReport);
		
		Button copyJson = Ui.Button("Copy as JSON", "Btn.Secondary", delegate
		{
			try
			{
				// We'll need to get the current settings for the JSON
				var kit = new PictureKit(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "imagegen"));
				var tuning = draft.For(currentKey);
				string json = PictureInspector.FormatPictureJson(
					kit,
					currentKey,
					tuning,
					useReferences,
					settings.Pictures.PerPersonColours,
					settings.Pictures.ReviewPrompt,
					PictureEngine.Limit);
				
				Clipboard.SetText(json);
				Ok("Copied settings as JSON to clipboard.");
			}
			catch (Exception ex) when (ex is System.Runtime.InteropServices.ExternalException || ex is UnauthorizedAccessException)
			{
				Problem("Couldn't copy to clipboard: " + ex.Message);
			}
		});
		reportHeader.Children.Add(copyJson);

		StackPanel reportSection = new StackPanel();
		reportSection.Children.Add(reportHeader);
		reportSection.Children.Add(reportBox);
		body.Children.Add(Ui.Field("Active settings, command line & restrictions (live)", reportSection, "Updates live as you edit above. Shows resolved files, effective sd-cli.exe flags, and all hardcoded or model-level restrictions."));

		Button save = Ui.Button("Save overrides", "Btn.Primary", delegate
		{
			try
			{
				draft.Validate();
				settings.Pictures.Tuning = draft.Clone();
				drawer.Kit.Tuning = settings.Pictures.Tuning;
				saveSettings();
				DialogResult = true;
			}
			catch (Exception ex) when (ex is PersonaConfigException || ex is IOException || ex is UnauthorizedAccessException || ex is ArgumentException)
			{
				Problem(ex.Message);
			}
		});
		Button cancel = Ui.Button("Cancel", "Btn.Secondary", delegate
		{
			Close();
		});

		base.Content = Ui.DialogScaffold(
			"Imagegen settings & restrictions",
			"Directly inspect every parameter and restriction applied to sd-cli.exe, and override per-model defaults.",
			body,
			status,
			cancel,
			save);

		BuildEditor();
		RefreshReport();
	}

	private void BuildEditor()
	{
		loadingForm = true;
		editorHost.Children.Clear();
		try
		{
			if (currentKey == VideoKey)
			{
				BuildVideoEditor();
			}
			else
			{
				BuildPictureEditor(currentKey);
			}
		}
		finally
		{
			loadingForm = false;
		}
	}

	private void BuildPictureEditor(string model)
	{
		PictureModelTuning tuning = draft.For(model);
		EffectivePictureSettings defaults = EffectivePictureSettings.Resolve(model, null);
		var inv = CultureInfo.InvariantCulture;

		Grid grid = TwoColumnGrid();
		int row = 0;

		// Sampler
		ComboBox sampler = SamplerBox(defaults.SamplingMethod, tuning.SamplingMethod, v =>
		{
			tuning.SamplingMethod = v;
			OnEdited();
		});
		AddRow(grid, row++, "Sampler (--sampling-method)", sampler);

		// Steps
		TextBox steps = NumberBox(tuning.Steps?.ToString(inv) ?? "", $"Default: {defaults.Steps} (range {PictureModelTuning.MinSteps}-{PictureModelTuning.MaxSteps})", text =>
		{
			tuning.Steps = ParseIntOrNull(text);
			OnEdited();
		});
		AddRow(grid, row++, "Steps (--steps)", steps);

		// CFG scale
		TextBox cfg = NumberBox(tuning.CfgScale?.ToString("0.0#", inv) ?? "", $"Default: {defaults.CfgScale.ToString("0.0#", inv)} (range 0-30)", text =>
		{
			tuning.CfgScale = ParseDoubleOrNull(text);
			OnEdited();
		});
		AddRow(grid, row++, "CFG scale (--cfg-scale)", cfg);

		// Clip skip (anime only)
		if (model == PictureModels.Anime)
		{
			TextBox clipSkip = NumberBox(tuning.ClipSkip?.ToString(inv) ?? "", $"Default: {defaults.ClipSkip} (range {PictureModelTuning.MinClipSkip}-{PictureModelTuning.MaxClipSkip})", text =>
			{
				tuning.ClipSkip = ParseIntOrNull(text);
				OnEdited();
			});
			AddRow(grid, row++, "Clip skip (--clip-skip)", clipSkip);
		}

		// Offload to CPU
		ComboBox offload = TriStateBoolBox("On", tuning.OffloadToCpu, v =>
		{
			tuning.OffloadToCpu = v;
			OnEdited();
		});
		AddRow(grid, row++, "Offload to CPU (--offload-to-cpu)", offload);

		editorHost.Children.Add(grid);

		// Quality prefix (anime only)
		if (model == PictureModels.Anime)
		{
			StackPanel qpPanel = new StackPanel { Margin = new Thickness(0, 10, 0, 0) };
			CheckBox customPrefix = new CheckBox
			{
				Content = "Override anime quality prefix (leave box empty to prepend nothing)",
				IsChecked = tuning.QualityPrefix != null
			};
			TextBox prefixBox = new TextBox
			{
				Text = tuning.QualityPrefix ?? PictureCommand.AnimeQuality,
				IsEnabled = tuning.QualityPrefix != null,
				MaxLength = PictureModelTuning.MaxQualityPrefixChars,
				TextWrapping = TextWrapping.Wrap,
				Margin = new Thickness(0, 4, 0, 0)
			};
			customPrefix.Checked += delegate
			{
				prefixBox.IsEnabled = true;
				tuning.QualityPrefix = prefixBox.Text;
				OnEdited();
			};
			customPrefix.Unchecked += delegate
			{
				prefixBox.IsEnabled = false;
				tuning.QualityPrefix = null;
				OnEdited();
			};
			prefixBox.TextChanged += delegate
			{
				if (!loadingForm && customPrefix.IsChecked == true)
				{
					tuning.QualityPrefix = prefixBox.Text;
					OnEdited();
				}
			};
			qpPanel.Children.Add(customPrefix);
			qpPanel.Children.Add(prefixBox);
			editorHost.Children.Add(qpPanel);
		}

		// Extra CLI args
		TextBox extra = new TextBox
		{
			Text = tuning.ExtraArgs ?? "",
			MaxLength = PictureModelTuning.MaxExtraArgsChars,
			Margin = new Thickness(0, 4, 0, 0),
			FontFamily = Ui.FontMono
		};
		extra.TextChanged += delegate
		{
			if (!loadingForm)
			{
				tuning.ExtraArgs = string.IsNullOrWhiteSpace(extra.Text) ? null : extra.Text;
				OnEdited();
			}
		};
		StackPanel extraWrap = new StackPanel { Margin = new Thickness(0, 10, 0, 0) };
		extraWrap.Children.Add(Ui.Text("Extra sd-cli.exe flags (optional, e.g. --scheduler karras --vae-tiling)", "Type.Small"));
		extraWrap.Children.Add(extra);
		editorHost.Children.Add(extraWrap);
	}

	private void BuildVideoEditor()
	{
		VideoTuning tuning = draft.Video;
		bool hasLightning = drawer.Video.Check().Ready && drawer.Video.Resolve().HasLightning;
		bool lightning = videoFast && hasLightning;
		EffectiveVideoSettings defaults = EffectiveVideoSettings.Resolve(lightning, null);
		var inv = CultureInfo.InvariantCulture;

		Grid grid = TwoColumnGrid();
		int row = 0;

		AddRow(grid, row++, "Sampler (--sampling-method)", SamplerBox(defaults.SamplingMethod, tuning.SamplingMethod, v =>
		{
			tuning.SamplingMethod = v;
			OnEdited();
		}));
		AddRow(grid, row++, "Low-noise steps (--steps)", NumberBox(tuning.Steps?.ToString(inv) ?? "", $"Default: {defaults.Steps}", t =>
		{
			tuning.Steps = ParseIntOrNull(t);
			OnEdited();
		}));
		AddRow(grid, row++, "High-noise steps (--high-noise-steps)", NumberBox(tuning.HighNoiseSteps?.ToString(inv) ?? "", $"Default: {defaults.HighNoiseSteps}", t =>
		{
			tuning.HighNoiseSteps = ParseIntOrNull(t);
			OnEdited();
		}));
		AddRow(grid, row++, "CFG scale (--cfg-scale)", NumberBox(tuning.CfgScale?.ToString("0.0#", inv) ?? "", $"Default: {defaults.CfgScale.ToString("0.0#", inv)}", t =>
		{
			tuning.CfgScale = ParseDoubleOrNull(t);
			OnEdited();
		}));
		AddRow(grid, row++, "Flow shift (--flow-shift)", NumberBox(tuning.FlowShift?.ToString("0.0#", inv) ?? "", $"Default: {defaults.FlowShift.ToString("0.0#", inv)}", t =>
		{
			tuning.FlowShift = ParseDoubleOrNull(t);
			OnEdited();
		}));
		AddRow(grid, row++, "Width (256-1280, step 16)", NumberBox(tuning.Width?.ToString(inv) ?? "", $"Default: {defaults.Width}", t =>
		{
			tuning.Width = ParseIntOrNull(t);
			OnEdited();
		}));
		AddRow(grid, row++, "Height (256-1280, step 16)", NumberBox(tuning.Height?.ToString(inv) ?? "", $"Default: {defaults.Height}", t =>
		{
			tuning.Height = ParseIntOrNull(t);
			OnEdited();
		}));
		AddRow(grid, row++, "Frames (4k+1, 17-161)", NumberBox(tuning.Frames?.ToString(inv) ?? "", $"Default: {defaults.Frames}", t =>
		{
			tuning.Frames = ParseIntOrNull(t);
			OnEdited();
		}));
		AddRow(grid, row++, "Flash attention (--diffusion-fa)", TriStateBoolBox("On", tuning.DiffusionFlashAttention, v =>
		{
			tuning.DiffusionFlashAttention = v;
			OnEdited();
		}));
		AddRow(grid, row++, "Memory-mapped (--mmap)", TriStateBoolBox("On", tuning.Mmap, v =>
		{
			tuning.Mmap = v;
			OnEdited();
		}));

		editorHost.Children.Add(grid);

		StackPanel negPanel = new StackPanel { Margin = new Thickness(0, 10, 0, 0) };
		CheckBox customNeg = new CheckBox
		{
			Content = "Override video negative prompt",
			IsChecked = tuning.NegativePrompt != null
		};
		TextBox negBox = new TextBox
		{
			Text = tuning.NegativePrompt ?? VideoCommand.NegativePrompt,
			IsEnabled = tuning.NegativePrompt != null,
			MaxLength = VideoTuning.MaxNegativeChars,
			TextWrapping = TextWrapping.Wrap,
			MinHeight = 52,
			VerticalContentAlignment = VerticalAlignment.Top,
			Margin = new Thickness(0, 4, 0, 0)
		};
		customNeg.Checked += delegate
		{
			negBox.IsEnabled = true;
			tuning.NegativePrompt = negBox.Text;
			OnEdited();
		};
		customNeg.Unchecked += delegate
		{
			negBox.IsEnabled = false;
			tuning.NegativePrompt = null;
			OnEdited();
		};
		negBox.TextChanged += delegate
		{
			if (!loadingForm && customNeg.IsChecked == true)
			{
				tuning.NegativePrompt = negBox.Text;
				OnEdited();
			}
		};
		negPanel.Children.Add(customNeg);
		negPanel.Children.Add(negBox);
		editorHost.Children.Add(negPanel);

		TextBox extra = new TextBox
		{
			Text = tuning.ExtraArgs ?? "",
			MaxLength = PictureModelTuning.MaxExtraArgsChars,
			Margin = new Thickness(0, 4, 0, 0),
			FontFamily = Ui.FontMono
		};
		extra.TextChanged += delegate
		{
			if (!loadingForm)
			{
				tuning.ExtraArgs = string.IsNullOrWhiteSpace(extra.Text) ? null : extra.Text;
				OnEdited();
			}
		};
		StackPanel extraWrap = new StackPanel { Margin = new Thickness(0, 10, 0, 0) };
		extraWrap.Children.Add(Ui.Text("Extra sd-cli.exe flags (optional)", "Type.Small"));
		extraWrap.Children.Add(extra);
		editorHost.Children.Add(extraWrap);
	}

	private void OnEdited()
	{
		if (loadingForm)
		{
			return;
		}
		RefreshReport();
	}

	private void RefreshReport()
	{
		if (currentKey == VideoKey)
		{
			reportBox.Text = PictureInspector.FormatVideoReport(drawer.Video, videoFast, draft.Video, PictureEngine.VideoLimit);
			try
			{
				draft.Video.Validate();
				Ok("");
			}
			catch (PersonaConfigException ex)
			{
				Problem(ex.Message);
			}
			return;
		}
		PictureModelTuning tuning = draft.For(currentKey);
		reportBox.Text = PictureInspector.FormatPictureReport(
			drawer.Kit,
			currentKey,
			tuning,
			useReferences,
			settings.Pictures.PerPersonColours,
			settings.Pictures.ReviewPrompt,
			PictureEngine.Limit);
		try
		{
			tuning.Validate(PictureModels.Label(currentKey));
			Ok("");
		}
		catch (PersonaConfigException ex)
		{
			Problem(ex.Message);
		}
	}

	private static Grid TwoColumnGrid()
	{
		Grid g = new Grid();
		g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(250) });
		g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
		return g;
	}

	private static void AddRow(Grid grid, int row, string label, UIElement control)
	{
		grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
		TextBlock tb = Ui.Text(label, "Type.Small");
		tb.VerticalAlignment = VerticalAlignment.Center;
		tb.Margin = new Thickness(0, 4, 12, 4);
		Grid.SetRow(tb, row);
		Grid.SetColumn(tb, 0);
		grid.Children.Add(tb);

		if (control is FrameworkElement fe)
		{
			fe.Margin = new Thickness(0, 4, 0, 4);
		}
		Grid.SetRow(control, row);
		Grid.SetColumn(control, 1);
		grid.Children.Add(control);
	}

	private ComboBox SamplerBox(string defaultSampler, string? current, Action<string?> onChange)
	{
		ComboBox cb = new ComboBox { Width = 240, HorizontalAlignment = HorizontalAlignment.Left };
		cb.Items.Add(new ComboBoxItem { Content = $"Default ({defaultSampler})", Tag = "" });
		int selected = 0;
		for (int i = 0; i < PictureModelTuning.KnownSamplers.Count; i++)
		{
			string s = PictureModelTuning.KnownSamplers[i];
			cb.Items.Add(new ComboBoxItem { Content = s, Tag = s });
			if (!string.IsNullOrWhiteSpace(current) && s.Equals(current.Trim(), StringComparison.OrdinalIgnoreCase))
			{
				selected = i + 1;
			}
		}
		cb.SelectedIndex = selected;
		cb.SelectionChanged += delegate
		{
			if (!loadingForm && cb.SelectedItem is ComboBoxItem item && item.Tag is string val)
			{
				onChange(string.IsNullOrEmpty(val) ? null : val);
			}
		};
		return cb;
	}

	private ComboBox TriStateBoolBox(string defaultLabel, bool? current, Action<bool?> onChange)
	{
		ComboBox cb = new ComboBox { Width = 240, HorizontalAlignment = HorizontalAlignment.Left };
		cb.Items.Add(new ComboBoxItem { Content = $"Default ({defaultLabel})", Tag = "" });
		cb.Items.Add(new ComboBoxItem { Content = "On", Tag = "true" });
		cb.Items.Add(new ComboBoxItem { Content = "Off", Tag = "false" });
		cb.SelectedIndex = current == null ? 0 : current.Value ? 1 : 2;
		cb.SelectionChanged += delegate
		{
			if (!loadingForm && cb.SelectedItem is ComboBoxItem item && item.Tag is string val)
			{
				onChange(val == "true" ? true : val == "false" ? false : null);
			}
		};
		return cb;
	}

	private TextBox NumberBox(string initial, string tooltip, Action<string> onChange)
	{
		TextBox tb = new TextBox
		{
			Text = initial,
			Width = 240,
			HorizontalAlignment = HorizontalAlignment.Left,
			ToolTip = tooltip
		};
		Ui.SetPlaceholder(tb, tooltip);
		tb.TextChanged += delegate
		{
			if (!loadingForm)
			{
				onChange(tb.Text);
			}
		};
		return tb;
	}

	private static int? ParseIntOrNull(string text)
	{
		string t = (text ?? "").Trim();
		if (t.Length == 0)
		{
			return null;
		}
		return int.TryParse(t, NumberStyles.Integer, CultureInfo.InvariantCulture, out int v) ? v : -999999;
	}

	private static double? ParseDoubleOrNull(string text)
	{
		string t = (text ?? "").Trim();
		if (t.Length == 0)
		{
			return null;
		}
		return double.TryParse(t, NumberStyles.Float, CultureInfo.InvariantCulture, out double v) ? v : double.NaN;
	}

	private void Ok(string text)
	{
		status.Text = text;
		status.Foreground = Ui.Brush("Text.Secondary");
	}

	private void Problem(string text)
	{
		status.Text = text;
		status.Foreground = Ui.Brush("Danger");
	}
}
