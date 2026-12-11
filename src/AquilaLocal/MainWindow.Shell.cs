using System;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;

namespace AquilaLocal;

/// <summary>
/// The window "shell": the settings drawer, header chips, status dot, welcome screen, composer
/// states, keyboard shortcuts and interface sounds.
/// </summary>
public partial class MainWindow
{
	private bool drawerOpen;

	private string shellState = "";

	private string dotState = "";

	private bool composerHighlight;

	private DateTime sendStarted;

	private void InitializeShell()
	{
		UiSounds.IsSpeaking = () => speech.Active;
		ApplyUiSoundSettings();
		// Any button in the More menu closes the menu after it runs.
		MoreMenu.AddHandler(ButtonBase.ClickEvent, new RoutedEventHandler(delegate
		{
			MoreMenu.IsOpen = false;
		}), handledEventsToo: true);
		base.SizeChanged += delegate
		{
			FitSidebar();
		};
		RefreshShell();
		UpdateSendEnabled();
		InitializeReceipts();
		InitializeGuests();
		InitializeRealities();
		InitializeSelf();
	}

	/// <summary>The avatar fills its pane's width at a portrait shape, but never taller than the window allows.</summary>
	private void FitSidebar()
	{
		double width = (AvatarColumn.ActualWidth > 0.0) ? AvatarColumn.ActualWidth : AvatarColumn.Width.Value;
		double tallest = Math.Max(120.0, base.ActualHeight - 300.0);
		AvatarSlot.Height = Math.Clamp((width - 40.0) * 1.35, 120.0, tallest);
	}

	/// <summary>"Qwen3.8-27B-Turbo-…-IQ4_XS" becomes "Qwen3.8-27B": the name up to the size.</summary>
	private static string ShortModelName(string name)
	{
		string[] parts = name.Split('-', '_', ' ');
		string result = "";
		foreach (string part in parts)
		{
			result = (result.Length == 0) ? part : (result + "-" + part);
			if (System.Text.RegularExpressions.Regex.IsMatch(part, "^[0-9.]+[BbMm]$"))
			{
				break;
			}
		}
		if (result.Length > 18)
		{
			result = result.Substring(0, 17).TrimEnd('-', '.') + "…";
		}
		return result;
	}

	/// <summary>Writes "prefix" + state into a label, with the state in bright green when it's switched on.</summary>
	internal static void ShowOnLabel(System.Windows.Controls.TextBlock label, string prefix, string? onWord, string offText)
	{
		label.Inlines.Clear();
		if (onWord == null)
		{
			label.Text = prefix + offText;
			return;
		}
		label.Inlines.Add(new System.Windows.Documents.Run(prefix));
		label.Inlines.Add(new System.Windows.Documents.Run(onWord) { Foreground = Ui.Brush("On"), FontWeight = FontWeights.SemiBold });
	}

	private void ApplyUiSoundSettings()
	{
		UiSounds.Enabled = settings.UiSounds;
		UiSounds.Volume = settings.UiSoundVolume;
	}

	/// <summary>Called on the render tick: updates the dot, welcome screen and chips only when something changed.</summary>
	private void RefreshShell()
	{
		bool ready = engine.Ready;
		bool hasModel = !string.IsNullOrEmpty(settings.ModelPath) && File.Exists(settings.ModelPath);
		string model = string.IsNullOrEmpty(settings.ModelPath) ? "" : Path.GetFileNameWithoutExtension(settings.ModelPath);
		bool empty = current == null || current.Turns.Count == 0;
		string state = $"{ready}|{hasModel}|{model}|{empty}|{busy}|{settings.WebMode}|{ChatSampling.EffectiveMode(settings)}";
		string dot = busy ? "busy" : (ready ? "ready" : "off");
		bool speaking = speech.Active;
		if (VoiceStopButton.IsEnabled != speaking)
		{
			VoiceStopButton.IsEnabled = speaking;
		}
		MetricsText.Visibility = (MetricsText.Text.Length == 0) ? Visibility.Collapsed : Visibility.Visible;
		if (dot != dotState)
		{
			dotState = dot;
			Motion.StopPulse(StatusDot);
			StatusDot.Fill = Ui.Brush((dot == "off") ? "Text.Tertiary" : "On");
			if (dot == "busy")
			{
				Motion.Pulse(StatusDot, 0.3, TimeSpan.FromMilliseconds(1200.0));
			}
		}
		if (state == shellState)
		{
			return;
		}
		shellState = state;
		ModelChipText.Text = (model.Length == 0) ? "Choose a model" : ShortModelName(model);
		ModelChip.ToolTip = (model.Length == 0) ? "Choose the model Aquila uses" : (settings.ModelPath + "\nClick to change model settings.");
		WebChip.Visibility = (settings.WebMode == "Off") ? Visibility.Collapsed : Visibility.Visible;
		ShowOnLabel(WebChipText, "Web: ", (settings.WebMode == "Automatic") ? "on" : null, "ask first");
		UpdateSamplingModeChip();
		Welcome.Visibility = empty ? Visibility.Visible : Visibility.Collapsed;
		WelcomeNoModel.Visibility = ready ? Visibility.Collapsed : Visibility.Visible;
		WelcomeReady.Visibility = ready ? Visibility.Visible : Visibility.Collapsed;
		if (!hasModel)
		{
			WelcomeLoadButton.Content = "Choose a model…";
			WelcomeLoadButton.IsEnabled = !busy;
			WelcomeLoadHint.Text = "Pick a .gguf model file on this computer to get started.";
		}
		else if (busy)
		{
			WelcomeLoadButton.Content = "Starting…";
			WelcomeLoadButton.IsEnabled = false;
			WelcomeLoadHint.Text = "Starting up. This can take a minute.";
		}
		else
		{
			WelcomeLoadButton.Content = "Start Aquila";
			WelcomeLoadButton.IsEnabled = true;
			WelcomeLoadHint.Text = "This can take a minute the first time.";
		}
	}

	/// <summary>
	/// Updates the sampling mode chip to show the current mode and handle click events.
	/// </summary>
	private void UpdateSamplingModeChip()
	{
		string mode = ChatSampling.EffectiveMode(settings);
		SamplingModeChipText.Text = $"Sampling: {mode}";
		
		// Set tooltip based on current mode
		string tooltip = mode switch
		{
			"Creative" => "Creative mode: higher temperature with DRY for roleplay",
			"Coding" => "Coding mode: lower temperature with no repetition penalties for accurate code",
			"Balanced" => "Balanced mode: manual temperature settings",
			_ => "Current sampling mode"
		};
		SamplingModeChip.ToolTip = tooltip;
	}

	private void SamplingModeChip_Click(object sender, RoutedEventArgs e)
	{
		// Toggle between Creative and Coding modes
		if (ChatSampling.EffectiveMode(settings) == "Creative")
		{
			settings.SamplingMode = "Coding";
		}
		else
		{
			settings.SamplingMode = "Creative";
		}
		
		// Update the UI to reflect the new mode
		UpdateSamplingModeChip();
		if (SamplingModeCombo != null)
		{
			string eff = ChatSampling.EffectiveMode(settings);
			SamplingModeCombo.SelectedItem = SamplingModeCombo.Items.Cast<ComboBoxItem>().FirstOrDefault((ComboBoxItem i) => (i.Tag as string) == eff) ?? SamplingModeCombo.Items[0];
		}

		// Save settings
		store.SaveSettings(settings);
	}

	private void UpdateSendEnabled()
	{
		SendButton.IsEnabled = !busy && !attaching && (Composer.HasText || pendingAttachments.Count > 0);
	}

	// ---------------- Settings drawer ----------------

	private void OpenDrawer(RadioButton? tab = null)
	{
		if (tab != null)
		{
			tab.IsChecked = true;
		}
		if (drawerOpen)
		{
			return;
		}
		drawerOpen = true;
		MoreMenu.IsOpen = false;
		DrawerScrim.Visibility = Visibility.Visible;
		SettingsDrawer.Visibility = Visibility.Visible;
		Motion.Animate(DrawerScrim, UIElement.OpacityProperty, 1.0, Motion.Base, Motion.EaseOut);
		Motion.Animate(DrawerShift, TranslateTransform.XProperty, 0.0, Motion.Slow, Motion.EaseOut);
		SettingsDrawer.Focus();
	}

	/// <summary>Closes the drawer, saving what was changed. Stays open if a value is not valid.</summary>
	private void CloseDrawer()
	{
		if (!drawerOpen)
		{
			return;
		}
		if (!busy && !ReadSettings())
		{
			UiSounds.Play(UiSound.Notice);
			return;
		}
		drawerOpen = false;
		Motion.Animate(DrawerScrim, UIElement.OpacityProperty, 0.0, Motion.Base, Motion.EaseIn, delegate
		{
			if (!drawerOpen)
			{
				DrawerScrim.Visibility = Visibility.Collapsed;
			}
		});
		Motion.Animate(DrawerShift, TranslateTransform.XProperty, 420.0, Motion.Base, Motion.EaseIn, delegate
		{
			if (!drawerOpen)
			{
				SettingsDrawer.Visibility = Visibility.Collapsed;
			}
		});
		RefreshShell();
		Composer.Focus();
	}

	private void Settings_Click(object sender, RoutedEventArgs e)
	{
		if (drawerOpen)
		{
			CloseDrawer();
		}
		else
		{
			OpenDrawer();
		}
	}

	private void CloseDrawer_Click(object sender, RoutedEventArgs e)
	{
		CloseDrawer();
	}

	private void DrawerScrim_Click(object sender, MouseButtonEventArgs e)
	{
		e.Handled = true;
		CloseDrawer();
	}

	private void SettingsTab_Checked(object sender, RoutedEventArgs e)
	{
		if (GeneralPanel == null || ModelPanel == null || AdvancedPanel == null)
		{
			return;
		}
		GeneralPanel.Visibility = (sender == TabGeneral) ? Visibility.Visible : Visibility.Collapsed;
		ModelPanel.Visibility = (sender == TabModel) ? Visibility.Visible : Visibility.Collapsed;
		AdvancedPanel.Visibility = (sender == TabAdvanced) ? Visibility.Visible : Visibility.Collapsed;
		DrawerScroll?.ScrollToTop();
	}

	private void SaveSettings_Click(object sender, RoutedEventArgs e)
	{
		if (ReadSettings())
		{
			StatusText.Text = "Settings saved";
			CloseDrawer();
		}
		else
		{
			UiSounds.Play(UiSound.Notice);
		}
	}

	/// <summary>Opens the colour scheme window from the More menu.</summary>
	private void ColorScheme_Click(object sender, RoutedEventArgs e)
	{
		MoreMenu.IsOpen = false;
		ColorSchemeWindow window = new ColorSchemeWindow(settings, delegate
		{
			store.SaveSettings(settings);
			ThemeScheme.Apply(settings.ColorScheme);
		});
		window.Owner = this;
		window.ShowDialog();
	}

	private void UpdateStagingMenuButtons()
	{
		bool showTest = !string.IsNullOrWhiteSpace(settings.TestCopyFolder) && !StagingDeploy.SameFolder(settings.TestCopyFolder, StagingDeploy.RunningFolder);
		bool showPromote = !string.IsNullOrWhiteSpace(settings.MainAppFolder) && !StagingDeploy.SameFolder(settings.MainAppFolder, StagingDeploy.RunningFolder);
		if (LaunchTestCopyButton != null)
		{
			LaunchTestCopyButton.Visibility = showTest ? Visibility.Visible : Visibility.Collapsed;
		}
		if (PromoteToMainButton != null)
		{
			PromoteToMainButton.Visibility = showPromote ? Visibility.Visible : Visibility.Collapsed;
		}
		base.Title = showPromote ? "Aquila Local — TEST COPY" : showTest ? "Aquila Local — MAIN" : "Aquila Local";
	}

	private void LaunchTestCopy_Click(object sender, RoutedEventArgs e)
	{
		MoreMenu.IsOpen = false;
		try
		{
			StagingDeploy.LaunchTestCopy(settings.TestCopyFolder);
		}
		catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is ArgumentException || ex is System.ComponentModel.Win32Exception)
		{
			Notice("Test copy: " + ex.Message);
		}
	}

	private void PromoteToMain_Click(object sender, RoutedEventArgs e)
	{
		MoreMenu.IsOpen = false;
		string mainDir = (settings.MainAppFolder ?? "").Trim();
		if (mainDir.Length == 0)
		{
			Notice("Set the Main app folder in Settings first.");
			return;
		}
		bool ok = AquilaDialog.Confirm(
			this,
			"Promote this build to Main?",
			$"This will close this test copy, back up {mainDir}\\Aquila Local.exe to .bak, copy this tested build over Main, and relaunch Main.\n\nMake sure Main is closed first.",
			"Promote & relaunch Main",
			"Cancel");
		if (!ok)
		{
			return;
		}
		try
		{
			StagingDeploy.StartPromoteToMain(mainDir);
			Application.Current.Shutdown();
		}
		catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is ArgumentException || ex is InvalidOperationException || ex is System.ComponentModel.Win32Exception)
		{
			Notice("Promote to Main: " + ex.Message);
		}
	}

	private void UiSounds_Changed(object sender, RoutedEventArgs e)
	{
		if (UiSoundsCheck == null)
		{
			return;
		}
		UiSounds.Enabled = UiSoundsCheck.IsChecked == true;
		if (UiSoundVolumePanel != null)
		{
			UiSoundVolumePanel.IsEnabled = UiSounds.Enabled;
		}
	}

	private void UiSoundVolume_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
	{
		UiSounds.Volume = e.NewValue;
	}

	private void UiSoundVolume_Released(object sender, MouseButtonEventArgs e)
	{
		// A short preview at the new volume.
		UiSounds.Play(UiSound.Reply);
	}

	// ---------------- Header ----------------

	private void More_Click(object sender, RoutedEventArgs e)
	{
		RefreshContextControls();
		MoreMenu.IsOpen = !MoreMenu.IsOpen;
	}

	private void ModelChip_Click(object sender, RoutedEventArgs e)
	{
		OpenDrawer(TabModel);
	}

	// ---------------- Welcome ----------------

	private void WelcomeLoad_Click(object sender, RoutedEventArgs e)
	{
		if (busy)
		{
			return;
		}
		if (string.IsNullOrEmpty(settings.ModelPath) || !File.Exists(settings.ModelPath))
		{
			Model_Click(sender, e);
		}
		else
		{
			Load_Click(sender, e);
		}
	}

	private void Starter_Click(object sender, RoutedEventArgs e)
	{
		if (sender is Button { Tag: string text })
		{
			Composer.Text = text;
			Composer.Focus();
			Composer.CaretIndex = Composer.Text.Length;
		}
	}

	// ---------------- Composer ----------------

	private void Composer_TextChanged(object sender, TextChangedEventArgs e)
	{
		if (SendButton != null)
		{
			UpdateSendEnabled();
		}
	}

	private void Composer_FocusChanged(object sender, KeyboardFocusChangedEventArgs e)
	{
		UpdateComposerFocus();
	}

	private void UpdateComposerFocus()
	{
		if (ComposerFocus != null)
		{
			Motion.Animate(ComposerFocus, UIElement.OpacityProperty, (composerHighlight || Composer.IsKeyboardFocusWithin) ? 0.6 : 0.0, Motion.Fast, Motion.EaseOut);
		}
	}

	private void Files_DragLeave(object sender, DragEventArgs e)
	{
		composerHighlight = false;
		UpdateComposerFocus();
	}

	// ---------------- Keyboard ----------------

	private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
	{
		if (e.Key == Key.Escape)
		{
			if (MoreMenu.IsOpen)
			{
				MoreMenu.IsOpen = false;
				e.Handled = true;
			}
			else if (drawerOpen)
			{
				CloseDrawer();
				e.Handled = true;
			}
			else if (busy && operation != null)
			{
				Stop_Click(this, new RoutedEventArgs());
				e.Handled = true;
			}
		}
		else if (Keyboard.Modifiers == ModifierKeys.Control)
		{
			if (e.Key == Key.N)
			{
				NewChat();
				Composer.Focus();
				e.Handled = true;
			}
			else if (e.Key == Key.OemComma)
			{
				Settings_Click(this, new RoutedEventArgs());
				e.Handled = true;
			}
		}
	}

	// ---------------- Reply meta ----------------

	/// <summary>Plain words after "Aquila" on a reply, its colour, and the full technical line as a tooltip.</summary>
	private (string Text, string Brush, string Tooltip) Meta(Turn turn)
	{
		string personality = (turn.PersonalityId != "default" && turn.PersonalityName.Length > 0) ? turn.PersonalityName : "";
		return turn.Status switch
		{
			"complete" => (settings.ShowTechnicalDetails ? string.Join(" · ", new[] { personality, turn.Metrics }.Where((string s) => s.Length > 0)) : personality, "Text.Tertiary", turn.Metrics),
			"generating" => ("", "Text.Tertiary", ""),
			"cancelled" => ("Stopped", "Text.Tertiary", turn.Metrics),
			"error" => ("Something went wrong", "Danger", turn.Activity.LastOrDefault() ?? ""),
			"limit" => ("Reply cut short", "Warning", "The reply reached its length limit. You can raise it under Settings › Advanced."),
			_ => ("Interrupted", "Warning", ""),
		};
	}

	private void ShowReply(MessageView view, Turn turn, bool generating)
	{
		var (text, brush, tooltip) = Meta(turn);
		view.ShowTechnicalDetails = settings.ShowTechnicalDetails;
		view.SetGenerating(generating);
		view.SetMeta(brush, tooltip);
		view.SetTime(generating ? null : (turn.RepliedAt ?? turn.Created));
		view.Update(VoiceDelivery.Display(turn, settings.Voice.RevealTags), turn.Reasoning, turn.Activity, text, renderMarkdown: true, turn.Answer);
		if (turn.Pictures.Count > 0)
		{
			view.ShowPictureFiles(turn.Pictures);
		}
	}
}
