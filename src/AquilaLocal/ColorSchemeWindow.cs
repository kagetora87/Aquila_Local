using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace AquilaLocal;

/// <summary>
/// The colour scheme settings window: pick the colours of the main UI elements (backgrounds, surfaces,
/// borders, text, accent, danger, warning). Changes preview live; Save keeps them, Cancel (or closing the
/// window) reverts to the saved scheme.
/// </summary>
public sealed class ColorSchemeWindow : AquilaWindow
{
	private readonly Settings settings;
	private readonly Action saveSettings;
	private readonly StackPanel rows = new StackPanel();
	private readonly TextBlock status = new TextBlock { TextWrapping = TextWrapping.Wrap };
	private readonly List<(string Token, TextBox Box, Border Swatch)> editors = new List<(string, TextBox, Border)>();
	private bool loading;
	private bool committed;

	public ColorSchemeWindow(Settings settings, Action saveSettings)
	{
		this.settings = settings;
		this.saveSettings = saveSettings;

		base.Title = "Aquila · Colour Scheme";
		base.Width = 560;
		base.Height = 760;
		base.MinWidth = 460;
		base.MinHeight = 480;
		base.WindowStartupLocation = WindowStartupLocation.CenterOwner;
		CloseOnEscape = true;

		// Preset row across the top.
		StackPanel top = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 10) };
		top.Children.Add(Ui.Button("Night sky (default)", "Btn.Secondary", delegate { FillFrom(ThemeScheme.Defaults()); }));
		Button daylight = Ui.Button("Daylight", "Btn.Ghost", delegate { FillFrom(Presets.Daylight); });
		daylight.Margin = new Thickness(6, 0, 0, 0);
		top.Children.Add(daylight);
		Button orchid = Ui.Button("Orchid", "Btn.Ghost", delegate { FillFrom(Presets.Orchid); });
		orchid.Margin = new Thickness(6, 0, 0, 0);
		top.Children.Add(orchid);
		Button ember = Ui.Button("Ember", "Btn.Ghost", delegate { FillFrom(Presets.Ember); });
		ember.Margin = new Thickness(6, 0, 0, 0);
		top.Children.Add(ember);
		Button forest = Ui.Button("Forest", "Btn.Ghost", delegate { FillFrom(Presets.Forest); });
		forest.Margin = new Thickness(6, 0, 0, 0);
		top.Children.Add(forest);

		// Footer with the status line and the Save / Cancel buttons.
		DockPanel footer = new DockPanel { Margin = new Thickness(0, 12, 0, 0) };
		Button save = Ui.Button("Save colours", "Btn.Primary", delegate
		{
			Commit();
			committed = true;
			base.DialogResult = true;
			Close();
		});
		DockPanel.SetDock(save, Dock.Right);
		footer.Children.Add(save);
		Button cancel = Ui.Button("Cancel", "Btn.Secondary", delegate { Close(); });
		cancel.Margin = new Thickness(8, 0, 0, 0);
		DockPanel.SetDock(cancel, Dock.Right);
		footer.Children.Add(cancel);
		footer.Children.Add(status);

		// Body: presets on top, footer on the bottom, the scrolling list of colours filling the middle.
		DockPanel body = new DockPanel { Margin = new Thickness(20, 16, 20, 16) };
		DockPanel.SetDock(top, Dock.Top);
		body.Children.Add(top);
		DockPanel.SetDock(footer, Dock.Bottom);
		body.Children.Add(footer);
		ScrollViewer scroll = new ScrollViewer
		{
			VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
			HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
			Content = rows
		};
		body.Children.Add(scroll);
		base.Content = body;

		BuildRows();
		FillFrom(settings.ColorScheme);
	}

	private void BuildRows()
	{
		foreach ((string label, string token) in ThemeScheme.Elements)
		{
			Grid grid = new Grid { Margin = new Thickness(0, 0, 0, 8) };
			grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(170) });
			grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(34) });
			grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

			TextBlock labelBlock = new TextBlock
			{
				Text = label,
				VerticalAlignment = VerticalAlignment.Center,
				Foreground = Ui.Brush("Text.Secondary")
			};
			Grid.SetColumn(labelBlock, 0);
			grid.Children.Add(labelBlock);

			Border swatch = new Border
			{
				Width = 22,
				Height = 22,
				CornerRadius = new CornerRadius(4),
				BorderBrush = Ui.Brush("Stroke.Default"),
				BorderThickness = new Thickness(1),
				VerticalAlignment = VerticalAlignment.Center,
				ToolTip = token
			};
			Grid.SetColumn(swatch, 1);
			grid.Children.Add(swatch);

			TextBox box = new TextBox
			{
				Margin = new Thickness(10, 0, 0, 0),
				VerticalContentAlignment = VerticalAlignment.Center,
				FontFamily = Ui.FontMono,
				FontSize = 13
			};
			Grid.SetColumn(box, 2);
			box.TextChanged += delegate
			{
				if (loading)
				{
					return;
				}
				Preview(box, swatch);
			};
			grid.Children.Add(box);

			rows.Children.Add(grid);
			editors.Add((token, box, swatch));
		}
	}

	private void Preview(TextBox box, Border swatch)
	{
		if (!ThemeScheme.TryParseHex(box.Text, out Color color))
		{
			return;
		}
		swatch.Background = new SolidColorBrush(color);
		ThemeScheme.Apply(new Dictionary<string, string> { [box.Tag as string ?? ""] = ThemeScheme.ToHex(color) });
	}

	private void FillFrom(IDictionary<string, string>? scheme)
	{
		loading = true;
		try
		{
			foreach ((string token, TextBox box, Border swatch) in editors)
			{
				string hex = (scheme != null && scheme.TryGetValue(token, out string? saved))
					? saved
					: (ThemeScheme.DefaultHex(token) ?? "#000000");
				box.Tag = token;
				box.Text = hex;
				if (ThemeScheme.TryParseHex(hex, out Color color))
				{
					swatch.Background = new SolidColorBrush(color);
				}
			}
			// Push the whole map through once so the live preview matches the form exactly.
			Dictionary<string, string> map = new Dictionary<string, string>();
			foreach ((string token, TextBox box, _) in editors)
			{
				map[token] = box.Text;
			}
			ThemeScheme.Apply(map);
			status.Text = "Previewing. Save keeps these colours; Cancel goes back.";
		}
		finally
		{
			loading = false;
		}
	}

	private void Commit()
	{
		Dictionary<string, string> scheme = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
		foreach ((string token, TextBox box, _) in editors)
		{
			if (ThemeScheme.TryParseHex(box.Text, out _))
			{
				scheme[token] = box.Text.Trim();
			}
		}
		settings.ColorScheme = scheme;
		saveSettings();
	}

	protected override void OnClosed(EventArgs e)
	{
		// If the window was closed without saving (Cancel, Esc or the title bar), undo the live preview.
		if (!committed)
		{
			FillFrom(settings.ColorScheme);
		}
		base.OnClosed(e);
	}

	private static class Presets
	{
		public static readonly Dictionary<string, string> Daylight = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
		{
			["Bg.Window"] = "#F4F6F8",
			["Bg.Sidebar"] = "#E9EDF1",
			["Surface.1"] = "#FFFFFF",
			["Surface.2"] = "#F2F5F8",
			["Surface.3"] = "#FFFFFF",
			["Surface.Code"] = "#EEF1F4",
			["Stroke.Subtle"] = "#DDE3E9",
			["Stroke.Default"] = "#C6CFD8",
			["Stroke.Strong"] = "#AEB9C4",
			["Text.Primary"] = "#1B2430",
			["Text.Secondary"] = "#46525F",
			["Text.Tertiary"] = "#67737F",
			["Accent"] = "#0E7C66",
			["Accent.Hover"] = "#0B6553",
			["Accent.Pressed"] = "#095243",
			["Accent.On"] = "#FFFFFF",
			["Accent.Subtle"] = "#DDF2EC",
			["Danger"] = "#C24548",
			["Warning"] = "#9A6B1F",
			["Info"] = "#2F6DB4",
			["Selection"] = "#BFE3D9",
			["Focus"] = "#0E7C66",
		};

		public static readonly Dictionary<string, string> Orchid = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
		{
			["Bg.Window"] = "#120B18",
			["Bg.Sidebar"] = "#170F20",
			["Surface.1"] = "#1D1428",
			["Surface.2"] = "#251A32",
			["Surface.3"] = "#2E2140",
			["Surface.Code"] = "#0D0812",
			["Stroke.Subtle"] = "#2C2138",
			["Stroke.Default"] = "#3C2E4C",
			["Stroke.Strong"] = "#524066",
			["Text.Primary"] = "#F0E9F6",
			["Text.Secondary"] = "#BFB0CC",
			["Text.Tertiary"] = "#9484A6",
			["Accent"] = "#C99BF2",
			["Accent.Hover"] = "#D9B4F7",
			["Accent.Pressed"] = "#B583E8",
			["Accent.On"] = "#1D1029",
			["Accent.Subtle"] = "#2A1B3A",
			["Danger"] = "#F2777A",
			["Warning"] = "#F1C27D",
			["Info"] = "#8FB8F2",
			["Selection"] = "#4A3563",
			["Focus"] = "#C99BF2",
		};

		public static readonly Dictionary<string, string> Ember = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
		{
			["Bg.Window"] = "#140D0A",
			["Bg.Sidebar"] = "#1A110D",
			["Surface.1"] = "#211611",
			["Surface.2"] = "#2A1D16",
			["Surface.3"] = "#33241B",
			["Surface.Code"] = "#0E0805",
			["Stroke.Subtle"] = "#33241B",
			["Stroke.Default"] = "#463226",
			["Stroke.Strong"] = "#5C4333",
			["Text.Primary"] = "#F3EAE3",
			["Text.Secondary"] = "#C9B8AC",
			["Text.Tertiary"] = "#9C8A7D",
			["Accent"] = "#F0A05A",
			["Accent.Hover"] = "#F5B478",
			["Accent.Pressed"] = "#D98840",
			["Accent.On"] = "#241205",
			["Accent.Subtle"] = "#33200F",
			["Danger"] = "#F2777A",
			["Warning"] = "#F1C27D",
			["Info"] = "#8FB8F2",
			["Selection"] = "#5A3A22",
			["Focus"] = "#F0A05A",
		};
		public static readonly Dictionary<string, string> Forest = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
		{
			["Bg.Window"] = "#0D1B12",
			["Bg.Sidebar"] = "#132317",
			["Surface.1"] = "#192D1F",
			["Surface.2"] = "#213726",
			["Surface.3"] = "#2A4230",
			["Surface.Code"] = "#08130B",
			["Stroke.Subtle"] = "#2A4230",
			["Stroke.Default"] = "#35503A",
			["Stroke.Strong"] = "#47674C",
			["Text.Primary"] = "#E0F0E6",
			["Text.Secondary"] = "#A8C4B2",
			["Text.Tertiary"] = "#7B998B",
			["Accent"] = "#65A871",
			["Accent.Hover"] = "#79BB85",
			["Accent.Pressed"] = "#52925E",
			["Accent.On"] = "#0A130B",
			["Accent.Subtle"] = "#182B1F",
			["Danger"] = "#C24548",
			["Warning"] = "#9A6B1F",
			["Info"] = "#2F6DB4",
			["Selection"] = "#3E6045",
			["Focus"] = "#65A871",
		};
	}
}