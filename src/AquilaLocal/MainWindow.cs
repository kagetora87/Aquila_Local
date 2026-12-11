using System;
using System.CodeDom.Compiler;
using System.Collections;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Threading;
using AquilaAvatarProtocol;
using Microsoft.Win32;

namespace AquilaLocal;

public partial class MainWindow : AquilaWindow
{
	private record InstalledModel(string Name, string Path);

	private readonly AvatarHost avatar;

	private AvatarWindow? avatarWindow;

	private string avatarState = "idle";

	private string avatarUtterance = "";

	private int avatarTransition;

	private SpriteAvatarView? spriteView;

	private GestureMatcher? gestures;

	private AvatarPopoutWindow? avatarPopout;

	private AnimationsWindow? animationsWindow;

	private string spriteRoot = "";

	/// <summary>The avatar used when the chat's persona has none of her own.</summary>
	private string sharedSpriteRoot = "";

	private DispatcherTimer? listeningTimer;

	internal Func<ChatSession, bool>? ConfirmDeleteForVerification;

	private bool uiReady;

	private bool synchronizingContext;

	private bool refreshingModels;

	private bool attaching;

	private bool featuresClosing;

	private readonly HashSet<string> codingApprovedChats = new HashSet<string>();

	private int contextTokens = 8192;

	private int modelGeneration;

	private ModelInfo modelInfo = new ModelInfo("Model", "unknown", 262144, 0L, 262144.0, MetadataKnown: false);

	private ContextAdvice? advice;

	private GpuSnapshot? gpuSnapshot;

	private readonly CancellationTokenSource monitorCancellation = new CancellationTokenSource();

	private readonly List<Attachment> pendingAttachments = new List<Attachment>();

	private bool refreshingPersonalities;

	private Task inferenceStartup = Task.CompletedTask;

	private bool modelInfoReady;

	private readonly SpeechService speech;

	private readonly SoundboardPlayer sounds = new SoundboardPlayer();

	private VoiceWindow? voiceWindow;

	private readonly Storage store;

	private Settings settings;

	private readonly Engine engine;

	private readonly MemoryStore memories;

	private readonly SemanticMemory semantic;

	private readonly CompanionHost companion;

	/// <summary>A persona's background summary pass; the next send waits for it.</summary>
	private Task? pendingCompanion;

	private readonly PersonalityStore personalities;

	private readonly ObservableCollection<ChatSession> chats;

	private ChatSession? current;

	private CancellationTokenSource? operation;

	private bool busy;

	private bool followBottom = true;

	private readonly DispatcherTimer renderTimer;

	private MessageView? live;

	/// <summary>The chat her reply is being written in, while it is: you can look at other chats meanwhile.</summary>
	private ChatSession? liveSession;

	/// <summary>The reply view of each turn in the open chat, so notices like "New memory created" can be added later.</summary>
	private readonly Dictionary<string, MessageView> replyViews = new Dictionary<string, MessageView>();

	/// <summary>Your message view of each turn in the open chat, so a companion's emoji reaction can be shown on it.</summary>
	private readonly Dictionary<string, MessageView> userViews = new Dictionary<string, MessageView>();

	private Turn? activeTurn;

	private bool dirtyRender;















































































	internal AvatarHost AvatarForVerification => avatar;

	public static RoutedUICommand RenameChatCommand { get; } = new RoutedUICommand("Rename chat", "RenameChatCommand", typeof(MainWindow));

	public static RoutedUICommand ArchiveChatCommand { get; } = new RoutedUICommand("Archive chat", "ArchiveChatCommand", typeof(MainWindow));

	public static RoutedUICommand DeleteChatCommand { get; } = new RoutedUICommand("Delete chat", "DeleteChatCommand", typeof(MainWindow));

	private InferenceProfile SelectedProfile => InferenceProfile.Resolve(settings.Inference, settings.Hardware);

	internal SpeechService SpeechForVerification => speech;

	/// <summary>
	/// Sets up the picture avatar: a folder of animations (Data\avatar by default), placeholder
	/// pictures on first run, and the gesture matcher that reacts to what the assistant says.
	/// The old 3D avatar is no longer started.
	/// </summary>
	private void InitializeAvatar()
	{
		SpriteAvatarOptions options = settings.Sprite;
		spriteRoot = string.IsNullOrWhiteSpace(options.Folder) ? Path.Combine(store.Root, "avatar") : options.Folder;
		sharedSpriteRoot = spriteRoot;
		spriteView = new SpriteAvatarView();
		spriteView.AnimationStarted += delegate(string name)
		{
			base.Dispatcher.InvokeAsync(delegate
			{
				AnimationSoundOnStart(name);
			});
		};
		gestures = new GestureMatcher(Path.Combine(AppContext.BaseDirectory, "embeddings"))
		{
			Sensitivity = options.Sensitivity
		};
		gestures.Fired += delegate(string name)
		{
			base.Dispatcher.InvokeAsync(delegate
			{
				if (!featuresClosing)
				{
					PlayGestureWithSound(name);
				}
			});
		};
		try
		{
			if (!Directory.Exists(spriteRoot) || SpriteLibrary.Load(spriteRoot).Count == 0)
			{
				AvatarPlaceholders.EnsureIn(spriteRoot);
			}
			AvatarPlaceholders.UpgradeDescriptions(spriteRoot);
		}
		catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is ArgumentException)
		{
			Notice("Avatar: could not create placeholder pictures (" + ex.Message + ").");
		}
		ReloadSpriteAvatar();
		Composer.TextChanged += delegate
		{
			ComposerTyping();
		};
		if (options.Enabled && options.PoppedOut)
		{
			PopOutAvatar();
		}
		else
		{
			DockAvatar();
		}
	}

	private void ReloadSpriteAvatar()
	{
		if (spriteView != null && gestures != null)
		{
			spriteView.Load(spriteRoot);
			spriteView.SetState(SpriteStateFor(avatarState));
			gestures.SetAnimations(spriteView.Animations);
			gestures.Sensitivity = settings.Sprite.Sensitivity;
		}
	}

	private static string SpriteStateFor(string state)
	{
		if (!(state == "interrupted"))
		{
			return state;
		}
		return "idle";
	}

	/// <summary>The composer's text when the avatar last reacted, so clicks and formatting (which also raise
	/// TextChanged) don't count as typing.</summary>

	/// <summary>Typing never changes her animation: whatever she's doing stays on screen, unchanged, until her next reply.
	/// (Switching to "listening" and back on every pause in typing made her flicker.)</summary>
	private void ComposerTyping()
	{
		// Typing frees the graphics card: a companion thinking in the background stops and tries again later.
		if (livingRunning && Composer.HasText)
		{
			livingCts?.Cancel();
		}
	}

	private void AvatarPop_Click(object sender, RoutedEventArgs e)
	{
		if (avatarPopout != null)
		{
			DockAvatar();
		}
		else
		{
			PopOutAvatar();
		}
	}

	private void PopOutAvatar()
	{
		if (spriteView == null || avatarPopout != null)
		{
			return;
		}
		if (double.IsNaN(settings.Sprite.Left) || double.IsNaN(settings.Sprite.Top))
		{
			PlaceAvatarBesideWindow();
		}
		AvatarSlot.Content = null;
		AvatarSlot.Visibility = Visibility.Collapsed;
		AvatarPoppedText.Visibility = Visibility.Visible;
		avatarPopout = new AvatarPopoutWindow(spriteView, settings.Sprite);
		avatarPopout.DockRequested += DockAvatar;
		avatarPopout.Closed += delegate
		{
			// Closed by Windows (e.g. Alt+F4): treat as "put back".
			if (avatarPopout != null)
			{
				avatarPopout = null;
				if (!featuresClosing)
				{
					DockAvatar();
				}
			}
		};
		settings.Sprite.PoppedOut = true;
		avatarPopout.Show();
		SaveAvatarSettings();
	}

	/// <summary>First pop-out: stand next to Aquila rather than on top of it, when there is room.</summary>
	private void PlaceAvatarBesideWindow()
	{
		SpriteAvatarOptions options = settings.Sprite;
		Rect work = SystemParameters.WorkArea;
		bool maximized = base.WindowState == WindowState.Maximized;
		double right = maximized ? 0.0 : (work.Right - (base.Left + base.ActualWidth) - 8.0);
		double left = maximized ? 0.0 : (base.Left - work.Left - 8.0);
		bool useRight = right >= left;
		double room = Math.Max(right, left);
		// Start no bigger than Medium, and shrink (down to Small) to fit the free space beside Aquila.
		double height = Math.Min(Math.Clamp(options.Height, 120, 900), 320.0);
		if (height * 0.82 > room)
		{
			height = Math.Max(200.0, Math.Floor(room / 0.82));
		}
		options.Height = (int)height;
		double width = height * 0.82;
		options.Top = work.Bottom - height - 8.0;
		if (width <= room)
		{
			options.Left = useRight ? (base.Left + base.ActualWidth + 8.0) : (base.Left - width - 8.0);
		}
		else
		{
			// No free space: tuck it into the screen corner on the roomier side, over Aquila's edge.
			options.Left = useRight ? (work.Right - width - 8.0) : (work.Left + 8.0);
		}
	}

	private void DockAvatar()
	{
		if (spriteView == null)
		{
			return;
		}
		AvatarPopoutWindow? window = avatarPopout;
		avatarPopout = null;
		if (window != null)
		{
			window.Content = null;
			window.Close();
		}
		AvatarSlot.Content = spriteView;
		AvatarSlot.Visibility = Visibility.Visible;
		AvatarPoppedText.Visibility = Visibility.Collapsed;
		if (settings.Sprite.PoppedOut)
		{
			settings.Sprite.PoppedOut = false;
			SaveAvatarSettings();
		}
	}

	private void SaveAvatarSettings()
	{
		try
		{
			store.SaveSettings(settings);
		}
		catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
		{
			Notice("Avatar: settings were not saved (" + ex.Message + ").");
		}
	}

	private async Task StartSavedAvatar()
	{
		try
		{
			await ApplyAvatar(settings.Avatar, enabled: true, restart: false, settings.AvatarFolder, settings.AvatarModelPath);
		}
		catch (Exception ex)
		{
			Notice("Avatar: " + ex.Message + " Chat remains available.");
		}
	}

	private async Task ApplyAvatar(AvatarPresentation config, bool enabled, bool restart, string folder, string modelPath)
	{
		if (!enabled)
		{
			await avatar.StopAsync();
		}
		else if (!avatar.Running || restart || !AvatarCatalog.SamePath(avatar.ModelPath, AvatarCatalog.Resolve(modelPath)))
		{
			await avatar.StartAsync(config, CancellationToken.None, headless: false, modelPath);
			await avatar.SetStateAsync(avatarState, preview: false, "none", avatarUtterance);
		}
		else
		{
			await avatar.UpdatePresentationAsync(config);
		}
		settings.Avatar = config;
		settings.AvatarEnabled = enabled;
		settings.AvatarFolder = folder;
		settings.AvatarModelPath = modelPath;
		store.SaveSettings(settings);
	}

	private void Avatar_Click(object sender, RoutedEventArgs e)
	{
		if (gestures == null)
		{
			return;
		}
		if (animationsWindow != null)
		{
			animationsWindow.Activate();
			return;
		}
		animationsWindow = new AnimationsWindow(settings.Sprite, spriteRoot, gestures, delegate
		{
			ReloadSpriteAvatar();
			SaveAvatarSettings();
		}, companion.AvatarsRoot)
		{
			Owner = this,
			SoundNames = SoundboardNames
		};
		animationsWindow.Closed += delegate
		{
			animationsWindow = null;
			SaveAvatarSettings();
		};
		animationsWindow.Show();
	}

	private void SetAvatarState(string state, string utterance = "")
	{
		avatarTransition++;
		avatarState = state;
		avatarUtterance = utterance;
		listeningTimer?.Stop();
		if (state == "thinking" || state == "talking" || state == "speaking")
		{
			// She's talking to you now: her daydream picture gives the avatar back.
			ClearDaydream();
		}
		spriteView?.SetState(SpriteStateFor(state));
		ShowAvatarStatus();
		avatar.SetStateAsync(state, preview: false, "none", utterance);
	}

	private async void AvatarInterrupted()
	{
		SetAvatarState("interrupted");
		int ticket = avatarTransition;
		await Task.Delay(1800);
		if (!featuresClosing && ticket == avatarTransition)
		{
			SetAvatarState("idle");
		}
	}

	private async Task PreviewAvatar(string state)
	{
		int ticket = ++avatarTransition;
		await avatar.SetStateAsync(state, preview: true, (state == "listening") ? "nod" : ((state == "speaking") ? "smile" : "none"));
		await Task.Delay(2500);
		if (!featuresClosing && ticket == avatarTransition)
		{
			await avatar.SetStateAsync(avatarState, preview: false, "none", avatarUtterance);
		}
	}

	private void Chat_RightClick(object sender, MouseButtonEventArgs e)
	{
		if (sender is ListBoxItem listBoxItem && !busy && !attaching)
		{
			listBoxItem.IsSelected = true;
			listBoxItem.Focus();
		}
	}

	// ---------------- Renaming a chat (click its title, or right-click it in the list) ----------------

	private void RenameChat_Executed(object sender, ExecutedRoutedEventArgs e)
	{
		e.Handled = true;
		if (DeleteTarget(e.Parameter) is ChatSession chat && chat != current && !busy && !attaching)
		{
			ChatsList.SelectedItem = chat;
		}
		Dispatcher.BeginInvoke(new Action(StartRenaming), System.Windows.Threading.DispatcherPriority.Input);
	}

	private void ChatTitle_Click(object sender, MouseButtonEventArgs e)
	{
		StartRenaming();
	}

	private void StartRenaming()
	{
		if (current == null)
		{
			return;
		}
		ChatTitleBox.Text = current.Title;
		ChatTitle.Visibility = Visibility.Hidden;
		ChatTitleBox.Visibility = Visibility.Visible;
		ChatTitleBox.Focus();
		Keyboard.Focus(ChatTitleBox);
		ChatTitleBox.SelectAll();
	}

	private void ChatTitleBox_KeyDown(object sender, KeyEventArgs e)
	{
		if (e.Key == Key.Return)
		{
			e.Handled = true;
			FinishRenaming(keep: true);
		}
		else if (e.Key == Key.Escape)
		{
			e.Handled = true;
			FinishRenaming(keep: false);
		}
	}

	private void ChatTitleBox_LostFocus(object sender, KeyboardFocusChangedEventArgs e)
	{
		FinishRenaming(keep: true);
	}

	private void FinishRenaming(bool keep)
	{
		if (ChatTitleBox.Visibility != Visibility.Visible)
		{
			return;
		}
		ChatTitleBox.Visibility = Visibility.Collapsed;
		ChatTitle.Visibility = Visibility.Visible;
		string name = ChatTitleBox.Text.Replace('\n', ' ').Replace('\r', ' ').Trim();
		if (!keep || current == null || name.Length == 0 || name == current.Title)
		{
			Composer.Focus();
			return;
		}
		current.Title = name.Truncate(80);
		current.Renamed = true;
		ChatTitle.Text = current.Title;
		ChatsList.Items.Refresh();
		try
		{
			store.SaveChat(current);
		}
		catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
		{
			Notice("Could not save the new name: " + ex.Message);
		}
		Composer.Focus();
	}

	private ChatSession? DeleteTarget(object? parameter)
	{
		return (parameter as ChatSession) ?? (ChatsList.SelectedItem as ChatSession);
	}

	private void DeleteChat_CanExecute(object sender, CanExecuteRoutedEventArgs e)
	{
		int canExecute;
		if (!busy && !attaching && !featuresClosing)
		{
			ChatSession chatSession = DeleteTarget(e.Parameter);
			if (chatSession != null)
			{
				canExecute = (chats.Contains(chatSession) ? 1 : 0);
				goto IL_0038;
			}
		}
		canExecute = 0;
		goto IL_0038;
		IL_0038:
		e.CanExecute = (byte)canExecute != 0;
		e.Handled = true;
	}

	/// <summary>Puts a chat away (or brings it back). Archived chats leave the list unless the archive button shows them.</summary>
	private void ArchiveChat_Executed(object sender, ExecutedRoutedEventArgs e)
	{
		e.Handled = true;
		ChatSession? chat = DeleteTarget(e.Parameter);
		if (busy || attaching || featuresClosing || chat == null || !chats.Contains(chat))
		{
			return;
		}
		chat.Archived = !chat.Archived;
		try
		{
			store.SaveChat(chat);
		}
		catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
		{
			chat.Archived = !chat.Archived;
			Notice("The chat couldn't be saved: " + ex.Message);
			return;
		}
		if (chat.Archived && chat == current && !showArchived)
		{
			ChatSession? next = chats.FirstOrDefault(c => c != chat && !c.Archived);
			if (next != null)
			{
				ChatsList.SelectedItem = next;
			}
			else
			{
				NewChat();
			}
		}
		ApplyChatFilter();
		RefreshChatRows();
	}

	private void DeleteChat_Executed(object sender, ExecutedRoutedEventArgs e)
	{
		e.Handled = true;
		ChatSession chatSession = DeleteTarget(e.Parameter);
		if (busy || attaching || featuresClosing || chatSession == null || !chats.Contains(chatSession) || !(ConfirmDeleteForVerification?.Invoke(chatSession) ?? AquilaDialog.Confirm(this, "Delete this chat?", "“" + chatSession.Title.Truncate(100) + "” and its saved attachments will be deleted. This cannot be undone.\n\nMemories learned from this chat are kept; use Memories to forget them. Existing exports and backups are kept.", "Delete chat", "Cancel", DialogKind.Danger)))
		{
			return;
		}
		speech.Stop();
		try
		{
			store.DeleteChat(chatSession.Id);
			int val = chats.IndexOf(chatSession);
			bool num = current == chatSession;
			chats.Remove(chatSession);
			UiSounds.Play(UiSound.Delete);
			if (num)
			{
				if (chats.Count > 0)
				{
					ChatsList.SelectedItem = chats[Math.Min(val, chats.Count - 1)];
				}
				else
				{
					current = null;
					NewChat();
				}
			}
			CommandManager.InvalidateRequerySuggested();
		}
		catch (Exception ex) when (((ex is IOException || ex is UnauthorizedAccessException || ex is ArgumentException) ? 1 : 0) != 0)
		{
			Notice("Could not delete this chat: " + ex.Message);
		}
	}

	private void RefreshContextControls()
	{
		if (CompactButton != null && SummaryButton != null)
		{
			CompactButton.IsEnabled = !busy && !attaching && !featuresClosing && current != null && !current.IsCompanion && ConversationContext.CanCompact(current);
			SummaryButton.IsEnabled = !busy && !attaching;
			SummaryButton.Visibility = ((current?.CompactedContext == null) ? Visibility.Collapsed : Visibility.Visible);
		}
	}

	private async void Compact_Click(object sender, RoutedEventArgs e)
	{
		if (busy || attaching || current == null || current.IsCompanion || !ConversationContext.CanCompact(current) || !ReadSettings() || !AquilaDialog.Confirm(this, "Shorten this conversation?", "Aquila will summarise the earlier part of this chat so it can keep going. The four most recent exchanges and everything you can see stay as they are.\n\nSummaries can leave out or misstate details, including picture content. You can review or undo it with View summary. This uses the loaded model for a moment.", "Summarise"))
		{
			return;
		}
		ChatSession chat = current;
		ContextCheckpoint previous = chat.CompactedContext;
		operation = new CancellationTokenSource();
		SetBusy(value: true);
		StatusText.Text = "Shortening the conversation…";
		try
		{
			SetAvatarState("thinking");
			ContextCheckpoint contextCheckpoint = (chat.CompactedContext = await new ChatCompactor(engine, delegate(string text)
			{
				StatusText.Text = text;
			}).CompactAsync(settings, chat, operation.Token));
			try
			{
				store.SaveChat(chat);
			}
			catch
			{
				chat.CompactedContext = previous;
				throw;
			}
			int count = ConversationContext.ActiveTurns(chat).Count;
			Notice($"Context compacted through {contextCheckpoint.CoveredTurns} earlier turns. Full chat history is retained. Review the summary before relying on important details." + ((count > 4) ? $" {count} complete turns remain unsummarized; compact again to continue." : ""));
		}
		catch (OperationCanceledException)
		{
			Notice("Compaction stopped. Previous context and full history were kept.");
		}
		catch (Exception ex2)
		{
			Notice("Compaction: " + ex2.Message);
		}
		finally
		{
			SetAvatarState("idle");
			operation.Dispose();
			operation = null;
			SetBusy(value: false);
			RefreshUsage();
			StatusText.Text = (engine.Ready ? "Ready" : "No model loaded");
			try
			{
				store.SaveChat(chat);
			}
			catch (Exception ex3) when (((ex3 is IOException || ex3 is UnauthorizedAccessException) ? 1 : 0) != 0)
			{
				Notice("Could not save session usage: " + ex3.Message);
			}
		}
	}

	private void Summary_Click(object sender, RoutedEventArgs e)
	{
		if (busy || attaching)
		{
			return;
		}
		ContextCheckpoint summary = current?.CompactedContext;
		if (summary == null)
		{
			return;
		}
		ChatSession chat = current;
		ContextSummaryWindow contextSummaryWindow = new ContextSummaryWindow(summary, delegate
		{
			chat.CompactedContext = null;
			try
			{
				store.SaveChat(chat);
				RefreshContextControls();
				RefreshUsage();
			}
			catch
			{
				chat.CompactedContext = summary;
				throw;
			}
		});
		contextSummaryWindow.Owner = this;
		contextSummaryWindow.ShowDialog();
	}

	private void RefreshPersonalities()
	{
		refreshingPersonalities = true;
		try
		{
			List<PersonalityProfile> list = personalities.List();
			PersonalityCombo.ItemsSource = list;
			PersonalityCombo.SelectedItem = list.FirstOrDefault((PersonalityProfile p) => p.Id == settings.PersonalityId) ?? list[0];
			UpdatePersonalitySummary();
		}
		finally
		{
			refreshingPersonalities = false;
		}
	}

	private void Personality_Changed(object sender, SelectionChangedEventArgs e)
	{
		if (PersonalityCombo.SelectedItem is PersonalityProfile personalityProfile)
		{
			UpdatePersonalitySummary();
			if (uiReady && !refreshingPersonalities && !busy)
			{
				settings.PersonalityId = personalityProfile.Id;
				store.SaveSettings(settings);
				StatusText.Text = "Personality changed";
			}
		}
	}

	private void UpdatePersonalitySummary()
	{
		if (PersonalitySummary != null && PersonalityCombo.SelectedItem is PersonalityProfile personalityProfile)
		{
			PersonalitySummary.Text = ((personalityProfile.Id == "default") ? "Uses your existing global instructions." : (personalityProfile.LearnMemories ? "Speaking style only · factual memory stays separate." : "Speaking style active · automatic memory learning paused for this profile."));
		}
	}

	private void Personalities_Click(object sender, RoutedEventArgs e)
	{
		if (busy || !ReadSettings())
		{
			return;
		}
		try
		{
			PersonalityWindow personalityWindow = new PersonalityWindow(personalities, settings.PersonalityId, delegate(string id)
			{
				settings.PersonalityId = id;
				store.SaveSettings(settings);
			});
			personalityWindow.Owner = this;
			personalityWindow.ShowDialog();
			RefreshPersonalities();
			settings.PersonalityId = ((PersonalityProfile)PersonalityCombo.SelectedItem).Id;
			store.SaveSettings(settings);
		}
		catch (Exception ex)
		{
			Notice(ex.Message);
		}
	}

	private void InitializeFeatures()
	{
		base.Width = Math.Min(base.Width, SystemParameters.WorkArea.Width - 20.0);
		base.Height = Math.Min(base.Height, SystemParameters.WorkArea.Height - 20.0);
		uiReady = true;
		SetContext(settings.Context);
		UpdateModelChoices();
		inferenceStartup = Task.WhenAll(RefreshModelInfoAsync(), DetectHardwareAsync());
		MonitorGpuAsync();
		RefreshUsage();
		RefreshThinkingSummary();
	}

	private void Reasoning_Changed(object sender, RoutedEventArgs e)
	{
		if (uiReady)
		{
			RefreshThinkingSummary();
		}
	}

	private void RefreshThinkingSummary()
	{
		if (ThinkingSummary == null)
		{
			return;
		}
		if (ThinkingCheck.IsChecked != true)
		{
			ThinkingSummary.Text = "Thinking off · direct replies";
			return;
		}
		int result;
		bool flag = !int.TryParse(ThinkingBudgetBox.Text, out result);
		if (!flag)
		{
			bool flag2 = ((result < 0 || result > 16384) ? true : false);
			flag = flag2;
		}
		if (flag || !int.TryParse(MaxTokensBox.Text, out var result2) || result2 < 128)
		{
			ThinkingSummary.Text = "Enter valid whole-token budgets to see the allowance.";
			return;
		}
		Settings settings = new Settings
		{
			Thinking = true,
			ThinkingBudget = result,
			MaxTokens = result2
		};
		ThinkingSummary.Text = ((settings.EffectiveThinkingBudget == 0) ? "Budget 0 · no reasoning tokens requested" : ($"Up to {settings.EffectiveThinkingBudget:N0} thinking tokens · at least {result2 - settings.EffectiveThinkingBudget:N0} tokens reserved for the answer" + ((result > settings.EffectiveThinkingBudget) ? " · capped by response limit" : "")));
	}

	private void RefreshUsage()
	{
		if (SessionUsageText != null && current != null)
		{
			SessionUsageText.Text = $"Session · {current.TotalTokens:N0} tokens · {current.PromptTokens:N0} in / {current.CompletionTokens:N0} out" + (current.UsageIncomplete ? " · partial counts" : "");
			long value = current.Turns.Sum((Turn t) => t.MemoryPromptTokens + t.MemoryCompletionTokens);
			long value2 = current.CompactionPromptTokens + current.CompactionCompletionTokens;
			SessionUsageText.ToolTip = $"Cumulative server-reported input/output across chat, tools, memory learning and context compaction. Includes repeated history, cached input and thinking. Memory learning: {value:N0} tokens included. Context compaction: {value2:N0} tokens included. This is not context occupancy. Interrupted requests can have incomplete counts.";
		}
	}

	private void UpdateModelChoices()
	{
		refreshingModels = true;
		try
		{
			string path = Path.Combine(AppContext.BaseDirectory, "models");
			List<InstalledModel> list = (Directory.Exists(path) ? (from p in Directory.EnumerateFiles(path, "*.gguf")
				where ModelFiles.IsChoosable(p)
				select new InstalledModel(Path.GetFileNameWithoutExtension(p), p) into p
				orderby p.Name
				select p).ToList() : new List<InstalledModel>());
			if (settings.ModelPath.Length > 0 && !list.Any((InstalledModel m) => m.Path.Equals(settings.ModelPath, StringComparison.OrdinalIgnoreCase)))
			{
				// The models folder can be a link to another folder (on the laptop it points at the old
				// install's models), so the chosen model may be the same file under another path: show it once.
				int same = list.FindIndex((InstalledModel m) => SameFile(m.Path, settings.ModelPath));
				if (same >= 0)
				{
					list[same] = new InstalledModel(list[same].Name, settings.ModelPath);
				}
				else
				{
					list.Add(new InstalledModel(Path.GetFileNameWithoutExtension(settings.ModelPath), settings.ModelPath));
				}
			}
			InstalledModelsCombo.ItemsSource = list;
			InstalledModelsCombo.SelectedItem = list.FirstOrDefault((InstalledModel m) => m.Path.Equals(settings.ModelPath, StringComparison.OrdinalIgnoreCase));
		}
		finally
		{
			refreshingModels = false;
		}
	}

	/// <summary>Same name and size: the same model file reached through two folders.</summary>
	private static bool SameFile(string a, string b)
	{
		try
		{
			return Path.GetFileName(a).Equals(Path.GetFileName(b), StringComparison.OrdinalIgnoreCase) && File.Exists(a) && File.Exists(b) && new FileInfo(a).Length == new FileInfo(b).Length;
		}
		catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is ArgumentException || ex is NotSupportedException)
		{
			return false;
		}
	}

	private async void InstalledModels_Changed(object sender, SelectionChangedEventArgs e)
	{
		if (uiReady && !refreshingModels && !busy && InstalledModelsCombo.SelectedItem is InstalledModel installedModel && !installedModel.Path.Equals(settings.ModelPath, StringComparison.OrdinalIgnoreCase))
		{
			if (!ReadSettings())
			{
				UpdateModelChoices();
			}
			else
			{
				await SelectModelAsync(installedModel.Path);
			}
		}
	}

	/// <summary>Opens the chosen model's writing-style note (Data\writing-style) in Notepad, creating it if needed.</summary>
	private void WritingStyle_Click(object sender, RoutedEventArgs e)
	{
		if (settings.ModelPath.Length == 0 || !File.Exists(settings.ModelPath))
		{
			Notice("Choose a model first; each model has its own writing-style note.");
			return;
		}
		try
		{
			ModelInfo info = modelInfoReady ? modelInfo : ModelInfo.Read(settings.ModelPath);
			string file = WritingStyle.Ensure(store.Root, settings.ModelPath, info);
			System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("notepad.exe") { ArgumentList = { file }, UseShellExecute = false });
			StatusText.Text = "Writing style opened in Notepad. Save it (Ctrl+S) and the next reply uses it.";
		}
		catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is System.ComponentModel.Win32Exception || ex is InvalidOperationException)
		{
			Notice("Couldn't open the writing-style note: " + ex.Message);
		}
	}

	private async Task SelectModelAsync(string path)
	{
		if (Path.GetFileName(path).Contains("mmproj", StringComparison.OrdinalIgnoreCase))
		{
			Notice("Choose the language model here. Select mmproj under Vision projector.");
			return;
		}
		if (ModelFiles.IsLaterPart(path))
		{
			// Part 2 of a split model isn't a model of its own: choose the first part, which loads them all.
			path = ModelFiles.Parts(path)[0];
		}
		if (ModelFiles.MissingPart(path) is string missingPart)
		{
			Notice("This model comes in several files, and " + missingPart + " isn't in the same folder yet. Put it beside the first part, then choose the model again.");
			return;
		}
		engine.Stop();
		settings.ModelPath = path;
		settings.ProjectorPath = ModelInfo.FindProjector(path);
		settings.VisionDisabled = false;
		RefreshPaths();
		UpdateModelChoices();
		await RefreshModelInfoAsync();
		settings.Context = contextTokens;
		if (int.TryParse(MaxTokensBox.Text, out var result))
		{
			settings.MaxTokens = result;
		}
		store.SaveSettings(settings);
		StatusText.Text = "Model chosen";
	}

	private async Task RefreshModelInfoAsync()
	{
		int generation = ++modelGeneration;
		string path = settings.ModelPath;
		modelInfoReady = false;
		UpdateAdvice();
		ModelInfo modelInfo = await Task.Run(() => ModelInfo.Read(path));
		if (generation == modelGeneration && !featuresClosing)
		{
			this.modelInfo = modelInfo;
			modelInfoReady = true;
			SetContext(RequestedContext());
		}
	}

	private void Projector_Click(object sender, RoutedEventArgs e)
	{
		if (!busy && ReadSettings())
		{
			OpenFileDialog openFileDialog = new OpenFileDialog
			{
				Title = "Choose this model's matching mmproj vision projector",
				Filter = "GGUF projectors (*.gguf)|*.gguf",
				InitialDirectory = Path.GetDirectoryName(settings.ModelPath)
			};
			if (openFileDialog.ShowDialog(this) == true)
			{
				engine.Stop();
				settings.ProjectorPath = openFileDialog.FileName;
				settings.VisionDisabled = false;
				store.SaveSettings(settings);
				RefreshPaths();
				UpdateAdvice();
			}
		}
	}

	private void ClearProjector_Click(object sender, RoutedEventArgs e)
	{
		if (!busy && ReadSettings())
		{
			engine.Stop();
			settings.ProjectorPath = "";
			settings.VisionDisabled = true;
			store.SaveSettings(settings);
			RefreshPaths();
			UpdateAdvice();
		}
	}

	private void SetContext(int value, bool remember = false)
	{
		if (ContextSlider == null)
		{
			return;
		}
		synchronizingContext = true;
		try
		{
			InferenceProfile selectedProfile = SelectedProfile;
			int num = Math.Min(selectedProfile.Maximum, modelInfoReady ? modelInfo.NativeContext : 262144);
			contextTokens = Math.Clamp((int)Math.Round((double)value / 1024.0) * 1024, 2048, num);
			if (remember)
			{
				selectedProfile.Remember(settings.Inference, contextTokens);
				if (settings.Inference.AutoContextPerModel && modelInfoReady && settings.ModelPath.Length > 0)
				{
					settings.Inference.ModelContexts ??= new Dictionary<string, int>();
					settings.Inference.ModelContexts[InferencePreferences.ModelKey(settings.ModelPath)] = contextTokens;
				}
			}
			ContextSlider.Maximum = Math.Log2(num);
			ContextSlider.Value = Math.Log2(contextTokens);
			ComboBoxItem[] array = (from ComboBoxItem i in ContextCombo.Items
				where i.Tag?.ToString() == "custom"
				select i).ToArray();
			foreach (ComboBoxItem removeItem in array)
			{
				ContextCombo.Items.Remove(removeItem);
			}
			ComboBoxItem comboBoxItem = ContextCombo.Items.Cast<ComboBoxItem>().FirstOrDefault((ComboBoxItem i) => i.Content.ToString() == contextTokens.ToString());
			if (comboBoxItem == null)
			{
				comboBoxItem = new ComboBoxItem
				{
					Content = contextTokens.ToString(),
					Tag = "custom"
				};
				ContextCombo.Items.Add(comboBoxItem);
			}
			foreach (ComboBoxItem item in (IEnumerable)ContextCombo.Items)
			{
				item.IsEnabled = int.Parse(item.Content.ToString()) <= num;
			}
			ContextCombo.SelectedItem = comboBoxItem;
			ContextValue.Text = $"{contextTokens:N0} tokens";
			if (int.TryParse(MaxTokensBox.Text, out var result) && result > contextTokens / 2)
			{
				MaxTokensBox.Text = Math.Min(32768, contextTokens / 2).ToString();
			}
		}
		finally
		{
			synchronizingContext = false;
		}
		UpdateAdvice();
	}

	private void ContextSlider_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
	{
		if (uiReady && !synchronizingContext)
		{
			SetContext((int)Math.Pow(2.0, e.NewValue), remember: true);
		}
	}

	private void ContextCombo_Changed(object sender, SelectionChangedEventArgs e)
	{
		if (uiReady && !synchronizingContext && ContextCombo.SelectedItem is ComboBoxItem comboBoxItem && int.TryParse(comboBoxItem.Content.ToString(), out var result))
		{
			SetContext(result, remember: true);
		}
	}

	private void Thresholds_SizeChanged(object sender, SizeChangedEventArgs e)
	{
		PositionMarkers();
	}

	private void Compute_Changed(object sender, TextChangedEventArgs e)
	{
		if (uiReady)
		{
			UpdateAdvice();
		}
	}

	private void UpdateAdvice()
	{
		if (!uiReady)
		{
			return;
		}
		InferenceLaunch inferenceLaunch = CurrentLaunch();
		long availableSystemMemory = GpuMonitor.AvailableSystemMemory;
		long? freeGpu = settings.Hardware?.Gpu?.FreeBytes;
		long num = 0L;
		InferenceGpu device = settings.Hardware?.Gpu;
		if ((object)device != null && (object)gpuSnapshot != null && gpuSnapshot.LocalUsage.TryGetValue(device.AdapterKey, out var value))
		{
			freeGpu = Math.Clamp(device.DedicatedBytes - value, 0L, device.DedicatedBytes);
			num = gpuSnapshot.Apps.Where((GpuApp a) => a.Name == "Aquila model" && a.AdapterKey == device.AdapterKey).Sum((GpuApp a) => a.LocalBytes);
		}
		RenderProfile(inferenceLaunch, availableSystemMemory, freeGpu);
		if (!modelInfoReady || (object)settings.Hardware == null || !modelInfo.MetadataKnown)
		{
			advice = null;
			ThresholdCanvas.Visibility = Visibility.Hidden;
			ContextThresholds.Text = ((!modelInfoReady || (object)settings.Hardware == null) ? "Reading model and hardware information…" : "Context metadata unavailable.");
			ContextRisk.Text = "";
		}
		else
		{
			long available = (inferenceLaunch.CpuOnly ? (availableSystemMemory + engine.WorkingSetBytes) : (freeGpu.GetValueOrDefault() + num));
			RenderContextAdvice(inferenceLaunch, available);
		}
	}

	private void RenderContextAdvice(InferenceLaunch launch, long available)
	{
		InferenceLaunch plan = AutoPlan;
		if (plan != null)
		{
			ThresholdCanvas.Visibility = Visibility.Collapsed;
			ContextThresholds.Text = "Set automatically: " + InferenceLaunch.Describe(plan.AutoContext) + ".";
			ContextRisk.Text = "Longer conversations are remembered in full up to this length. Older parts are left out after that.";
			ContextRisk.Foreground = (Brush)FindResource("Muted");
			return;
		}
		long projectorBytes = (File.Exists(settings.ProjectorPath) ? new FileInfo(settings.ProjectorPath).Length : 0);
		int num = Math.Min(SelectedProfile.Target, modelInfo.NativeContext);
		advice = modelInfo.Advice(available, projectorBytes, launch.Cache)with
		{
			Recommended = num
		};
		ThresholdCanvas.Visibility = Visibility.Visible;
		(int Context, bool Remembered)? perModel = PerModelContext();
		ContextThresholds.Text = $"Profile target {num:N0} · Native max {advice.NativeMaximum:N0}" + (perModel is (int, bool remembered) ? (remembered ? " · Your setting for this model" : " · Best fit for this model") : "");
		ProfileTargetMarker.ToolTip = $"Profile target: {num:N0} tokens. This is the profile’s default allowance.";
		bool flag = launch.ExpertCpuLayers == 0;
		bool flag2 = !launch.CpuOnly && !launch.FullOffload;
		bool flag3 = advice.FitsMinimum && (advice.FitsNativeMaximum || contextTokens <= advice.Danger);
		string text = (launch.CpuOnly ? "RAM estimate" : "Full GPU estimate");
		string text2 = ((!advice.FitsMinimum) ? "below 2,048 tokens" : (advice.FitsNativeMaximum ? "covers the native maximum" : $"up to {advice.Danger:N0} tokens"));
		string value = ((launch.Layers == "auto") ? "Automatic GPU fit can place some layers in RAM." : "The selected GPU layer count can place some layers in RAM.");
		ContextRisk.Text = ((!flag) ? "Memory estimate varies with MoE expert placement." : (flag2 ? $"{text}: {text2}.\n{value}" : (flag3 ? (text + ": " + text2 + ".") : $"Selected allowance exceeds the {text.ToLowerInvariant()}.\n{text}: {text2}.")));
		ContextRisk.ToolTip = (flag ? "This estimate uses current free memory, model weights and KV cache. Other applications can change it." : "This estimate is unavailable while some MoE expert weights are assigned to system RAM.");
		ContextRisk.Foreground = (Brush)FindResource((!flag || flag3) ? "Muted" : (flag2 ? "ContextAdvisoryInk" : "ContextWarningInk"));
		MemoryEstimateLine.Background = (Brush)FindResource(flag2 ? "ContextAdvisoryInk" : "ContextWarningInk");
		MemoryEstimateMarker.Visibility = ((!flag || !advice.FitsMinimum || advice.FitsNativeMaximum || !(Math.Log2(advice.Danger) <= ContextSlider.Maximum)) ? Visibility.Hidden : Visibility.Visible);
		PositionMarkers();
	}

	private void PositionMarkers()
	{
		if ((object)advice != null && ThresholdCanvas != null && ContextSlider != null)
		{
			Canvas.SetLeft(ProfileTargetMarker, Position(advice.Recommended));
			Canvas.SetLeft(MemoryEstimateMarker, Position(advice.Danger));
		}
		double Position(int tokens)
		{
			return Math.Clamp((Math.Log2(tokens) - ContextSlider.Minimum) / Math.Max(1.0, ContextSlider.Maximum - ContextSlider.Minimum), 0.0, 1.0) * Math.Max(0.0, ThresholdCanvas.ActualWidth - ProfileTargetMarker.Width);
		}
	}

	private async Task MonitorGpuAsync()
	{
		try
		{
			await Task.Run(async delegate
			{
				using GpuMonitor monitor = new GpuMonitor();
				while (!monitorCancellation.IsCancellationRequested)
				{
					GpuSnapshot snapshot = monitor.Sample(await base.Dispatcher.InvokeAsync(() => engine.ProcessId));
					await base.Dispatcher.InvokeAsync(delegate
					{
						if (!featuresClosing)
						{
							gpuSnapshot = snapshot;
							RenderGpu();
							UpdateAdvice();
						}
					});
					await Task.Delay(2000, monitorCancellation.Token);
				}
			});
		}
		catch (OperationCanceledException)
		{
		}
		catch (Exception ex2)
		{
			if (!featuresClosing)
			{
				GpuSummary.Text = "GPU monitoring unavailable: " + ex2.Message;
				GpuAppsList.ItemsSource = null;
			}
		}
	}

	private void GpuAdapter_Changed(object sender, SelectionChangedEventArgs e)
	{
		if (uiReady)
		{
			RenderGpu(updateAdapters: false);
		}
	}

	private void RenderGpu(bool updateAdapters = true)
	{
		if ((object)gpuSnapshot == null)
		{
			return;
		}
		if (updateAdapters && (GpuAdapterCombo.Items.Count != gpuSnapshot.Adapters.Count || GpuAdapterCombo.Items.Count == 0))
		{
			string key = (GpuAdapterCombo.SelectedItem as GpuAdapter)?.Key;
			GpuAdapterCombo.ItemsSource = gpuSnapshot.Adapters;
			GpuAdapterCombo.SelectedItem = gpuSnapshot.Adapters.FirstOrDefault((GpuAdapter a) => a.Key == key) ?? gpuSnapshot.Adapters.OrderByDescending((GpuAdapter a) => a.DedicatedBytes).FirstOrDefault();
		}
		if (gpuSnapshot.Error != null)
		{
			GpuSummary.Text = gpuSnapshot.Error;
			GpuAppsList.ItemsSource = null;
			return;
		}
		object selectedItem = GpuAdapterCombo.SelectedItem;
		GpuAdapter selected = selectedItem as GpuAdapter;
		if ((object)selected == null)
		{
			GpuSummary.Text = "No WDDM GPU adapter was reported.";
			return;
		}
		List<GpuApp> list = gpuSnapshot.Apps.Where((GpuApp a) => a.AdapterKey == selected.Key).ToList();
		GpuAppsList.ItemsSource = list;
		long value;
		string text = (gpuSnapshot.LocalUsage.TryGetValue(selected.Key, out value) ? $"{(double)value / 1073741824.0:0.00} / {(double)selected.DedicatedBytes / 1073741824.0:0.0} GB local" : "Local memory total unavailable");
		GpuSummary.Text = $"GPU {gpuSnapshot.EngineUsage.GetValueOrDefault(selected.Key):0.0}% · " + text + ((list.Count == 0) ? "\nNo attributed app activity in this sample." : "");
		GpuFootnote.Text = $"Updated {gpuSnapshot.At.LocalDateTime:h:mm:ss tt} · 2s interval";
	}

	private async void Attach_Click(object sender, RoutedEventArgs e)
	{
		OpenFileDialog openFileDialog = new OpenFileDialog
		{
			Title = "Attach files to this local conversation",
			Multiselect = true,
			Filter = "Supported files|*.txt;*.md;*.pdf;*.docx;*.csv;*.tsv;*.json;*.xml;*.yaml;*.yml;*.cs;*.gd;*.tscn;*.py;*.js;*.ts;*.png;*.jpg;*.jpeg;*.bmp;*.webp|All files|*.*"
		};
		if (openFileDialog.ShowDialog(this) == true)
		{
			await StageFilesAsync(openFileDialog.FileNames);
		}
	}

	private void Files_DragOver(object sender, DragEventArgs e)
	{
		if (e.Data.GetDataPresent(DataFormats.FileDrop))
		{
			e.Effects = ((!busy && !attaching) ? DragDropEffects.Copy : DragDropEffects.None);
			e.Handled = true;
			if (!composerHighlight && !busy && !attaching)
			{
				composerHighlight = true;
				UpdateComposerFocus();
			}
		}
	}

	private async void Files_Drop(object sender, DragEventArgs e)
	{
		if (e.Data.GetDataPresent(DataFormats.FileDrop) && e.Data.GetData(DataFormats.FileDrop) is string[] paths)
		{
			e.Handled = true;
			await StageFilesAsync(paths);
		}
	}

	/// <summary>Ctrl+V with a picture (or copied files) on the clipboard attaches it, like dragging it in.</summary>
	private async void Composer_PastePicture(object sender, KeyEventArgs e)
	{
		if (e.Key != Key.V || (Keyboard.Modifiers & ModifierKeys.Control) == 0 || busy || attaching)
		{
			return;
		}
		try
		{
			if (Clipboard.ContainsFileDropList())
			{
				List<string> files = Clipboard.GetFileDropList().Cast<string>().Where(File.Exists).ToList();
				if (files.Count > 0)
				{
					e.Handled = true;
					await StageFilesAsync(files);
				}
			}
			else if (Clipboard.ContainsImage() && !Clipboard.ContainsText())
			{
				System.Windows.Media.Imaging.BitmapSource image = Clipboard.GetImage();
				if (image == null)
				{
					return;
				}
				e.Handled = true;
				string folder = Path.Combine(store.Root, "pasted");
				Directory.CreateDirectory(folder);
				string file = Path.Combine(folder, "pasted picture " + DateTime.Now.ToString("yyyy-MM-dd HHmmss") + ".png");
				System.Windows.Media.Imaging.PngBitmapEncoder encoder = new System.Windows.Media.Imaging.PngBitmapEncoder();
				encoder.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(image));
				using (FileStream stream = File.Create(file))
				{
					encoder.Save(stream);
				}
				await StageFilesAsync(new string[1] { file });
			}
		}
		catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is System.Runtime.InteropServices.COMException || ex is NotSupportedException)
		{
			Notice("Couldn't paste that picture: " + ex.Message + " You can drag the file in or use the paperclip instead.");
		}
	}

	private async Task StageFilesAsync(IEnumerable<string> paths)
	{
		if (busy || attaching)
		{
			return;
		}
		attaching = true;
		AttachButton.IsEnabled = false;
		SendButton.IsEnabled = false;
		List<string> errors = new List<string>();
		try
		{
			foreach (string path in paths.Take(9))
			{
				try
				{
					if (pendingAttachments.Count >= 8)
					{
						throw new ArgumentException("At most 8 files can be attached to one message.");
					}
					Attachment attachment = await Task.Run(() => Attachments.Read(path));
					if (!pendingAttachments.Any((Attachment a) => a.ContentDigest == attachment.ContentDigest))
					{
						if (pendingAttachments.Sum((Attachment a) => a.Text.Length) + attachment.Text.Length > 120000)
						{
							throw new ArgumentException("Combined attached text exceeds 120,000 characters. Use smaller excerpts.");
						}
						if (pendingAttachments.Sum((Attachment a) => a.Base64.Length) + attachment.Base64.Length > 12582912)
						{
							throw new ArgumentException("Combined image data is too large. Attach fewer or smaller images.");
						}
						pendingAttachments.Add(attachment);
						UiSounds.Play(UiSound.Attach);
					}
				}
				catch (Exception ex)
				{
					errors.Add(Path.GetFileName(path) + ": " + ex.Message);
				}
			}
		}
		finally
		{
			attaching = false;
			AttachButton.IsEnabled = !busy;
			composerHighlight = false;
			UpdateComposerFocus();
			RenderAttachmentChips();
		}
		if (errors.Count > 0)
		{
			Notice(string.Join("\n", errors));
		}
	}

	private void RenderAttachmentChips()
	{
		AttachmentChips.Children.Clear();
		foreach (Attachment attachment in pendingAttachments)
		{
			StackPanel content = new StackPanel
			{
				Orientation = Orientation.Horizontal
			};
			content.Children.Add(Ui.Icon(Ui.Glyph.Attach, 12.0, "Text.Secondary"));
			TextBlock name = new TextBlock
			{
				Text = attachment.Name,
				MaxWidth = 220.0,
				TextTrimming = TextTrimming.CharacterEllipsis,
				Margin = new Thickness(6.0, 0.0, 8.0, 0.0),
				VerticalAlignment = VerticalAlignment.Center
			};
			content.Children.Add(name);
			content.Children.Add(Ui.Icon(Ui.Glyph.Close, 10.0, "Text.Tertiary"));
			Button button = Ui.Button(content, "Btn.Chip", delegate
			{
				pendingAttachments.Remove(attachment);
				RenderAttachmentChips();
			});
			button.ToolTip = attachment.Label + "\nClick to remove.";
			button.Margin = new Thickness(0.0, 0.0, 6.0, 0.0);
			AttachmentChips.Children.Add(button);
		}
		AttachmentChips.Visibility = (pendingAttachments.Count == 0) ? Visibility.Collapsed : Visibility.Visible;
		UpdateSendEnabled();
	}

	private void ShowInferenceSettings()
	{
		InferencePreferences inference = settings.Inference;
		ProfileCombo.SelectedValue = inference.Profile;
		LaptopQ4Check.IsChecked = inference.LaptopQ4;
		AutoContextCheck.IsChecked = inference.AutoContextPerModel;
		CustomCacheCombo.SelectedValue = inference.CustomCache;
		ExpertLayersBox.Text = inference.ExpertCpuLayers.ToString(CultureInfo.InvariantCulture);
		CreativeCheck.IsChecked = inference.Creative;
		CreativeTempBox.Text = inference.CreativeTemperature.ToString(CultureInfo.InvariantCulture);
		TopPBox.Text = inference.TopP.ToString(CultureInfo.InvariantCulture);
		MinPBox.Text = inference.MinP.ToString(CultureInfo.InvariantCulture);
		DryMultiplierBox.Text = inference.DryMultiplier.ToString(CultureInfo.InvariantCulture);
		DryBaseBox.Text = inference.DryBase.ToString(CultureInfo.InvariantCulture);
		DryLengthBox.Text = inference.DryAllowedLength.ToString(CultureInfo.InvariantCulture);
		RefreshCreativeFields();
	}

	private InferencePreferences ReadInferenceSettings()
	{
		InferencePreferences inference = settings.Inference;
		return new InferencePreferences
		{
			Profile = ((ProfileCombo.SelectedValue as string) ?? "Auto"),
			HighContext = inference.HighContext,
			LaptopContext = inference.LaptopContext,
			CustomContext = inference.CustomContext,
			AutoContextPerModel = (AutoContextCheck.IsChecked == true),
			ModelContexts = inference.ModelContexts ?? new Dictionary<string, int>(),
			LaptopQ4 = (LaptopQ4Check.IsChecked == true),
			CustomCache = ((CustomCacheCombo.SelectedValue as string) ?? "f16"),
			ExpertCpuLayers = Integer(ExpertLayersBox, "MoE expert layers"),
			Creative = (CreativeCheck.IsChecked == true),
			CreativeTemperature = Number(CreativeTempBox, "creative temperature"),
			MinP = Number(MinPBox, "min-p"),
			TopP = Number(TopPBox, "top-p"),
			DryMultiplier = Number(DryMultiplierBox, "DRY multiplier"),
			DryBase = Number(DryBaseBox, "DRY base"),
			DryAllowedLength = Integer(DryLengthBox, "DRY allowed length")
		};
		static int Integer(TextBox field, string label)
		{
			if (!int.TryParse(field.Text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var result))
			{
				throw new ArgumentException("Enter a whole number for " + label + ".");
			}
			return result;
		}
		static double Number(TextBox field, string label)
		{
			if (!double.TryParse(field.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out var result))
			{
				throw new ArgumentException("Enter a number for " + label + ".");
			}
			return result;
		}
	}

	private async Task DetectHardwareAsync()
	{
		HardwareInventory.LogPath = Path.Combine(store.Root, "logs", "hardware.log");
		HardwareInventory hardware = await Task.Run(() => HardwareInventory.DetectAsync(Engine.Executable));
		if (!featuresClosing)
		{
			settings.Hardware = hardware;
			SetContext(RequestedContext());
		}
	}

	private void Profile_Changed(object sender, SelectionChangedEventArgs e)
	{
		if (uiReady)
		{
			InferencePreferences inference = settings.Inference;
			if (inference != null && ProfileCombo.SelectedValue is string profile)
			{
				inference.Profile = profile;
				SetContext(RequestedContext());
			}
		}
	}

	private void Cache_Changed(object sender, RoutedEventArgs e)
	{
		if (uiReady)
		{
			InferencePreferences inference = settings.Inference;
			if (inference != null)
			{
				inference.LaptopQ4 = LaptopQ4Check.IsChecked == true;
				inference.CustomCache = (CustomCacheCombo.SelectedValue as string) ?? "f16";
				UpdateAdvice();
			}
		}
	}

	private void Creative_Changed(object sender, RoutedEventArgs e)
	{
		if (uiReady)
		{
			RefreshCreativeFields();
		}
	}

	private void RefreshCreativeFields()
	{
		if (CreativeControls != null)
		{
			CreativeControls.IsEnabled = CreativeCheck.IsChecked == true;
		}
		if (TempBox != null)
		{
			TempBox.IsEnabled = CreativeCheck.IsChecked != true;
		}
	}

	private InferenceLaunch CurrentLaunch()
	{
		InferencePreferences inference = settings.Inference;
		int.TryParse(GpuBox.Text, out var result);
		int.TryParse(ExpertLayersBox.Text, out var result2);
		return InferenceLaunch.Resolve(new Settings
		{
			Hardware = settings.Hardware,
			GpuLayers = result,
			Inference = new InferencePreferences
			{
				Profile = inference.Profile,
				LaptopQ4 = inference.LaptopQ4,
				CustomCache = inference.CustomCache,
				ExpertCpuLayers = result2
			}
		}, modelInfo);
	}

	/// <summary>The automatic plan for the selected model and detected hardware, or null when the user
	/// picked a manual profile or detection hasn't finished.</summary>
	private InferenceLaunch? AutoPlan
	{
		get
		{
			if (SelectedProfile.Key != "Auto" || !modelInfoReady || (object)settings.Hardware == null)
			{
				return null;
			}
			long projector = ((settings.ProjectorPath.Length > 0 && File.Exists(settings.ProjectorPath)) ? new FileInfo(settings.ProjectorPath).Length : 0);
			return InferenceLaunch.PlanAuto(settings.Hardware, modelInfo, projector);
		}
	}

	private int RequestedContext()
	{
		return AutoPlan?.AutoContext ?? PerModelContext()?.Context ?? SelectedProfile.Requested(settings.Inference);
	}

	/// <summary>
	/// In a manual profile with "Adjust automatically for each model" on: the context you last chose for this
	/// model, or for one you haven't tuned yet, the largest that fits fully on the graphics card (capped by the
	/// profile). Null when it's off or the model and hardware aren't known yet.
	/// </summary>
	private (int Context, bool Remembered)? PerModelContext()
	{
		InferencePreferences inference = settings.Inference;
		if (inference == null || !inference.AutoContextPerModel || SelectedProfile.Key == "Auto" || !modelInfoReady || settings.ModelPath.Length == 0)
		{
			return null;
		}
		int max = Math.Min(SelectedProfile.Maximum, modelInfo.NativeContext);
		if (inference.ContextFor(settings.ModelPath) is int mine)
		{
			return (Math.Min(mine, max), true);
		}
		InferenceGpu gpu = settings.Hardware?.Gpu;
		if ((object)gpu == null || !modelInfo.MetadataKnown)
		{
			return null;
		}
		InferenceLaunch launch = CurrentLaunch();
		if (launch.CpuOnly)
		{
			return null;
		}
		long projector = ((settings.ProjectorPath.Length > 0 && File.Exists(settings.ProjectorPath)) ? new FileInfo(settings.ProjectorPath).Length : 0);
		int fit = InferenceLaunch.FullGpuContext(gpu, modelInfo, projector, launch.Cache);
		return fit > 0 ? (Math.Min(fit, max), false) : null;
	}

	private void AutoContext_Changed(object sender, RoutedEventArgs e)
	{
		if (uiReady && settings.Inference != null)
		{
			settings.Inference.AutoContextPerModel = AutoContextCheck.IsChecked == true;
			SetContext(RequestedContext());
		}
	}

	private void RenderProfile(InferenceLaunch launch, long freeSystem, long? freeGpu)
	{
		string label = SelectedProfile.Label;
		bool automatic = SelectedProfile.Key == "Auto";
		ContextSlider.IsEnabled = !automatic;
		ContextCombo.IsEnabled = !automatic;
		// Automatic mode already sizes the context for each model.
		AutoContextCheck.Visibility = automatic ? Visibility.Collapsed : Visibility.Visible;
		InferenceLaunch plan = AutoPlan;
		if (plan != null)
		{
			HardwareText.Text = plan.Summary + "\nAquila picks the best setup for your computer. Choose a manual profile only if you want to tune it yourself.";
			if (contextTokens != plan.AutoContext)
			{
				SetContext(plan.AutoContext);
			}
			return;
		}
		LaptopQ4Check.Visibility = ((!(SelectedProfile.Key == "Laptop")) ? Visibility.Collapsed : Visibility.Visible);
		AutoContextCheck.Visibility = Visibility.Visible;
		CustomCachePanel.Visibility = ((!(SelectedProfile.Key == "Custom")) ? Visibility.Collapsed : Visibility.Visible);
		GpuBox.IsEnabled = SelectedProfile.Key == "Custom";
		ExpertLayersBox.IsEnabled = modelInfoReady && modelInfo.ExpertCount > 1 && !launch.CpuOnly && SelectedProfile.Key != "High";
		ExpertsHint.Text = ((!modelInfoReady) ? "" : ((modelInfo.ExpertCount <= 1) ? "This model does not have MoE experts." : ((SelectedProfile.Key == "High") ? "Profile A keeps all layers on the GPU." : (launch.CpuOnly ? "MoE expert placement needs a GPU." : $"0–{modelInfo.BlockCount} layers. Only the expert weights in those layers move to CPU."))));
		HardwareInventory hardware = settings.Hardware;
		if ((object)hardware == null)
		{
			HardwareText.Text = "Detecting hardware…";
			return;
		}
		long num = 1073741824L;
		InferenceGpu gpu = hardware.Gpu;
		string value = (((object)gpu != null) ? ($"{gpu.Name} · {(double)gpu.DedicatedBytes / (double)num:0.#} GiB dedicated" + (freeGpu.HasValue ? $" · {(double)freeGpu.Value / (double)num:0.0} GiB free" : "")) : "No supported dedicated GPU found");
		string value2 = (launch.CpuOnly ? "CPU" : ((launch.ExpertCpuLayers > 0) ? "GPU + CPU experts" : (launch.FullOffload ? "full GPU" : ((launch.Layers == "auto") ? "automatic GPU fit" : ("GPU layers " + launch.Layers)))));
		HardwareText.Text = $"{label} · {value2} · {launch.Cache} KV\n{value}\nRAM {(double)freeSystem / (double)num:0.0} GiB free / {(double)hardware.RamBytes / (double)num:0.0} GiB";
	}

	internal Task SendForVoiceVerification(string text)
	{
		Composer.Text = text;
		return SendAsync();
	}

	internal Task SpeakForVoiceVerification(ChatSession session, Turn turn)
	{
		return SpeakCompletedReply(session, turn);
	}

	private void InitializeVoice()
	{
		speech.Status += delegate(string text)
		{
			base.Dispatcher.InvokeAsync(delegate
			{
				if (!featuresClosing)
				{
					VoiceStatusText.Text = text;
					VoiceStopButton.IsEnabled = speech.Active;
				}
			});
		};
		speech.Frame += delegate(SpeechFrame frame)
		{
			base.Dispatcher.InvokeAsync(delegate
			{
				if (!featuresClosing)
				{
					HerVoicePlaying(frame.Playing && speech.CurrentUtterance == frame.Utterance);
					if (frame.Playing && speech.CurrentUtterance == frame.Utterance)
					{
						avatarState = "speaking";
						avatarUtterance = frame.Utterance;
						spriteView?.SetState("speaking");
						avatar.SetSpeechFrameAsync(frame.Utterance, frame.Mood, frame.Mouth);
					}
					else if (!frame.Playing && avatarUtterance == frame.Utterance)
					{
						SetAvatarState("idle");
					}
				}
			});
		};
		VoiceStatusText.Text = (settings.Voice.Enabled ? ("Voice enabled · " + speech.VoiceLabel(settings.Voice.Speaker)) : "Voice off · choose Voice… to enable");
	}

	private void Voice_Click(object sender, RoutedEventArgs e)
	{
		if (voiceWindow != null)
		{
			voiceWindow.Activate();
		}
		else
		{
			if (busy || !ReadSettings())
			{
				return;
			}
			voiceWindow = new VoiceWindow(settings.Voice, speech, async delegate(VoiceOptions options, bool preview)
			{
				if (busy)
				{
					throw new InvalidOperationException("Finish or stop the current reply before changing its voice.");
				}
				if (preview)
				{
					await speech.SpeakAsync(new Turn
					{
						Answer = "Hello. I am here, and ready to talk with you.",
						SpeechMood = ((options.Mood == "Auto") ? "warm" : options.Mood)
					}, options);
				}
				else
				{
					bool num = settings.Voice.RevealTags != options.RevealTags;
					speech.Stop();
					settings.Voice = options;
					store.SaveSettings(settings);
					VoiceStatusText.Text = (options.Enabled ? ("Voice enabled · " + speech.VoiceLabel(options.Speaker)) : "Voice off");
					if (num)
					{
						RenderChat();
					}
				}
			})
			{
				Owner = this
			};
			voiceWindow.Closed += delegate
			{
				voiceWindow = null;
			};
			voiceWindow.Show();
		}
	}

	/// <summary>Aquila's voice settings, with a companion's own voice when her persona has one.</summary>
	private VoiceOptions VoiceFor(ChatSession session) => VoiceForPersona(session.IsCompanion ? session.PersonaId : "");

	/// <summary>Aquila's voice settings, with a persona's own voice when she has one (empty id: Aquila's voice).</summary>
	private VoiceOptions VoiceForPersona(string personaId)
	{
		VoiceOptions options = JsonSerializer.Deserialize<VoiceOptions>(JsonSerializer.Serialize(settings.Voice))!;
		if (personaId.Length > 0)
		{
			try
			{
				string own = companion.Registry.LoadConfig(personaId).Voice;
				if (!string.IsNullOrWhiteSpace(own))
				{
					options.Speaker = own;
				}
			}
			catch (AquilaLocal.Companion.PersonaConfigException ex)
			{
				VoiceStatusText.Text = "Voice: couldn't read her voice setting (" + ex.Message.Truncate(200) + "), using Aquila's voice.";
			}
		}
		return options;
	}

	/// <summary>While her voice is being made on the graphics card, the chat model is paused; this finishes when it's back.</summary>
	private Task? pendingSpeechResume;

	/// <summary>
	/// Speaks a reply. Kitten and cloned voices run on the graphics card when that's switched on: the chat model's place in
	/// the conversation is saved, the model is unloaded, her voice is made (faster than real time), the speech model is
	/// unloaded, and the chat model loads again while the last part is still playing. Calls and scenes don't pause.
	/// </summary>
	private async Task SpeakTurnAsync(ChatSession? session, Turn turn, VoiceOptions options)
	{
		// With a helper PC making her voice, nothing on the laptop needs to move aside.
		bool pause = options.SpeakOnGraphicsCard && options.UsesKitten && options.Device != "cpu" && engine.Ready && session?.IsCall != true && !featuresClosing && helperHub?.VoiceHelper() == null;
		if (pause)
		{
			// Let the reply's own follow-up work that uses the model (her memory summary, learning) finish first.
			while (busy && !featuresClosing)
			{
				await Task.Delay(100);
			}
			foreach (Task? job in new[] { pendingCompanion, pendingLearning, pendingSpeechResume })
			{
				if (job != null)
				{
					try
					{
						await job;
					}
					catch
					{
					}
				}
			}
			pause = engine.Ready && !busy && !featuresClosing;
		}
		if (!pause)
		{
			await speech.SpeakAsync(turn, options);
			return;
		}
		TaskCompletionSource resumed = new TaskCompletionSource();
		pendingSpeechResume = resumed.Task;
		bool restore = false;
		try
		{
			StatusText.Text = "Pausing the chat model so her voice can use the graphics card…";
			restore = await engine.ParkAsync(CancellationToken.None);
		}
		catch (Exception ex) when (ex is IOException || ex is System.Net.Http.HttpRequestException || ex is UnauthorizedAccessException)
		{
			Notice("Voice: couldn't pause the chat model (" + ex.Message.Truncate(200) + "), so she speaks on the processor this time.");
			resumed.TrySetResult();
			await speech.SpeakAsync(turn, options);
			return;
		}
		int resumeStarted = 0;
		Task Resume()
		{
			if (Interlocked.Exchange(ref resumeStarted, 1) == 1)
			{
				return resumed.Task;
			}
			return base.Dispatcher.InvokeAsync(async delegate
			{
				try
				{
					if (!featuresClosing)
					{
						StatusText.Text = "Loading the chat model again…";
						await engine.ResumeAsync(settings, restore, CancellationToken.None);
						StatusText.Text = engine.Ready ? "Ready" : "No model loaded";
					}
				}
				catch (Exception ex) when (ex is IOException || ex is System.Net.Http.HttpRequestException || ex is InvalidOperationException || ex is UnauthorizedAccessException || ex is System.ComponentModel.Win32Exception)
				{
					Notice("The chat model didn't load again after she spoke: " + ex.Message.Truncate(300) + " Load it from the Model panel.");
				}
				finally
				{
					resumed.TrySetResult();
				}
			}).Task.Unwrap();
		}
		options.Device = "prefer-gpu";
		try
		{
			await speech.SpeakAsync(turn, options, default(CancellationToken), null, Resume);
		}
		finally
		{
			// Normally done the moment her voice is made; this covers a stop before anything was made.
			await Resume();
		}
	}

	/// <summary>
	/// Any soundboard sounds she cued, and her voice (if it's on). The sounds start straight away instead of waiting
	/// for her to finish speaking: her voice takes a few seconds to make (longer on another PC), so a short sound is
	/// usually over before she starts, and a stopped or slow voice can no longer swallow the sound.
	/// </summary>
	private async Task SpeakThenPlaySoundsAsync(ChatSession session, Turn turn)
	{
		Task cued = PlayCuedSoundsAsync(session.IsCompanion, turn.Answer);
		await SpeakCompletedReply(session, turn);
		await cued;
	}

	/// <summary>Plays the soundboard sounds a persona's reply cues, when the soundboard is on.</summary>
	private async Task PlayCuedSoundsAsync(bool persona, string reply, CancellationToken ct = default(CancellationToken))
	{
		if (!persona || !settings.SoundboardEnabled || featuresClosing || !AquilaLocal.Companion.Sounds.SoundCues.HasCue(reply))
		{
			return;
		}
		try
		{
			List<string> files = (await Task.Run(() => companion.SoundsFor(reply), ct)).Where((string f) => !gestureSoundFiles.Contains(f)).ToList();
			if (!featuresClosing)
			{
				await sounds.PlayAsync(files, settings.SoundboardVolume, ct);
			}
		}
		catch (OperationCanceledException)
		{
		}
		catch (Exception ex) when (ex is AquilaLocal.Companion.PersonaConfigException || ex is IOException || ex is UnauthorizedAccessException || ex is UriFormatException)
		{
			Notice("Soundboard: " + ex.Message);
		}
	}

	private void Soundboard_Click(object sender, RoutedEventArgs e)
	{
		SoundboardWindow window = new SoundboardWindow(companion.Soundboard, settings, delegate
		{
			store.SaveSettings(settings);
		}) { Owner = this };
		window.ShowDialog();
	}

	private async Task SpeakCompletedReply(ChatSession session, Turn turn)
	{
		if ((!settings.Voice.Enabled && !session.IsCall) || turn.Status != "complete")
		{
			return;
		}
		VoiceOptions options = VoiceFor(session);
		try
		{
			await SpeakTurnAsync(session, turn, options);
			if (!featuresClosing && chats.Contains(session))
			{
				store.SaveChat(session);
				if (current == session && !busy)
				{
					RenderChat();
				}
			}
		}
		catch (Exception ex)
		{
			if (!featuresClosing)
			{
				VoiceStatusText.Text = "Voice: " + ex.Message.Truncate(400);
			}
		}
	}

	private const string TryAgainTip = "Try this reply again";

	private const string LikeTip = "Good reply: she learns from replies you like";
	private const string LikedTip = "You liked this reply (click to take it back)";
	private const string DislikeTip = "Not a good reply (kept for later training)";
	private const string DislikedTip = "You marked this as not good (click to take it back)";

	/// <summary>👍 / 👎 on her reply. Liked replies become examples of her at her best; both are kept for later training.</summary>
	private void AddRatingActions(MessageView view, ChatSession session, Turn turn)
	{
		foreach (string tip in new[] { LikeTip, LikedTip, DislikeTip, DislikedTip })
		{
			view.RemoveAction(tip);
		}
		view.AddAction("\uE8E1", turn.Rating > 0 ? LikedTip : LikeTip, delegate
		{
			Rate(view, session, turn, turn.Rating > 0 ? 0 : 1);
		});
		view.AddAction("\uE8E0", turn.Rating < 0 ? DislikedTip : DislikeTip, delegate
		{
			Rate(view, session, turn, turn.Rating < 0 ? 0 : -1);
		});
		view.MarkAction(LikedTip);
		view.MarkAction(DislikedTip);
	}

	private void Rate(MessageView view, ChatSession session, Turn turn, int score)
	{
		try
		{
			new AquilaLocal.Companion.Living.RatingStore(companion.LivingRoot).Set(session.PersonaId, session.Id, turn.Id, Attachments.VisibleText(turn), turn.Answer, score, DateTimeOffset.Now);
			turn.Rating = score;
			store.SaveChat(session);
			AddRatingActions(view, session, turn);
			StatusText.Text = score > 0 ? "Liked. " + session.PersonaName + " will see it among her best replies from her next chat." : score < 0 ? "Noted as not a good reply." : "Rating taken back.";
		}
		catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is AquilaLocal.Companion.PersonaConfigException)
		{
			Notice("The rating couldn't be saved: " + ex.Message);
		}
	}

	private void AddReplyActions(MessageView view, ChatSession session, Turn turn)
	{
		if (turn.Status != "generating" && session.IsCompanion && session.Turns.LastOrDefault() == turn)
		{
			view.AddAction("\uE74D", DeleteTip, delegate
			{
				DeleteLatest(session, turn);
			});
		}
		if (turn.ByGuest)
		{
			return;
		}
		if (turn.Status != "generating" && session.Turns.LastOrDefault() == turn)
		{
			view.AddAction("\uE72C", TryAgainTip, delegate
			{
				_ = TryAgainAsync(session, turn);
			});
		}
		if (session.IsCompanion && turn.Status == "complete" && !string.IsNullOrWhiteSpace(turn.Answer))
		{
			view.AddAction("\uE76E", "React with an emoji", delegate
			{
				ShowReactionPicker(view, session, turn);
			});
		}
		if (session.IsCompanion && turn.Status == "complete" && !string.IsNullOrWhiteSpace(turn.Answer))
		{
			AddRatingActions(view, session, turn);
		}
		if (turn.Status == "complete" && !string.IsNullOrWhiteSpace(turn.Answer))
		{
			view.AddAction(Ui.Glyph.Audio, "Save as audio (a sound file you can play or send)", delegate
			{
				_ = SaveReplyAudioAsync(session, turn);
			});
		}
	}

	/// <summary>
	/// Try again: the latest reply is set aside and written afresh. The model is told what went wrong last time
	/// (the error, that it ran out of room, or the reply they didn't want) so it doesn't do the same again. In her
	/// chats, the set-aside reply is withdrawn from her memory too (kept in the file, with the reason).
	/// </summary>
	/// <summary>Keeps a note of each garbled reply in Data\logs\garble.log, so how often it happens (and with which settings) can be checked.</summary>
	private void NoteGarble(string line)
	{
		try
		{
			string folder = Path.Combine(store.Root, "logs");
			Directory.CreateDirectory(folder);
			File.AppendAllText(Path.Combine(folder, "garble.log"), DateTimeOffset.Now.ToString("u") + " " + line + Environment.NewLine);
		}
		catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
		{
		}
	}

	private async Task TryAgainAsync(ChatSession session, Turn turn, string? because = null)
	{
		if (busy || current != session)
		{
			return;
		}
		if (session.Turns.LastOrDefault() != turn)
		{
			Notice("Only the latest reply can be tried again.");
			return;
		}
		string error = turn.Activity.LastOrDefault((string a) => a.StartsWith("Error: ", StringComparison.Ordinal))?.Substring("Error: ".Length) ?? "";
		string who = session.IsCompanion ? "your" : "the";
		string note = turn.Status switch
		{
			"error" => "[Trying again: " + who + " last try at this reply failed (" + error.Truncate(300) + ")."
				+ ((error.Contains("tool", StringComparison.OrdinalIgnoreCase) || turn.Activity.Count((string a) => a.StartsWith("Skipped", StringComparison.Ordinal)) > 0)
					? " It got stuck using tools. This time use one tool at most, or none, and answer in words."
					: " Keep it simpler this time.") + "]",
			"limit" => "[Trying again: " + who + " last try ran out of room before it finished. Keep this reply shorter, and don't think for long before answering.]",
			"cancelled" => "[Trying again: " + who + " last try was stopped partway. Write a fresh reply.]"
				+ ((turn.Answer.Trim().Length > 0) ? " It began: \"" + turn.Answer.Trim().Truncate(400) + "\"" : ""),
			_ => "[They asked for this reply again. " + (session.IsCompanion ? "Your" : "The") + " previous try was: \"" + turn.Answer.Trim().Truncate(1200) + "\" Write a different reply that doesn't repeat it: other words, and a different direction if that one missed.]"
		};
		if (because != null)
		{
			note = because;
		}
		if (session.IsCompanion && session.PersonaId.Length > 0)
		{
			try
			{
				AquilaLocal.Companion.CompanionRuntime runtime = companion.Open(session.PersonaId);
				runtime.Store.WithdrawExchange(turn.Id, because == null ? "they asked her to try this reply again" : because.StartsWith(AquilaLocal.Companion.Garble.RedoNote, StringComparison.Ordinal) ? "her reply came out garbled, so it was written again" : "her reply showed her planning, so it was written again", DateTimeOffset.Now);
			}
			catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is InvalidOperationException || ex is AquilaLocal.Companion.PersonaConfigException || ex is AquilaLocal.Companion.DriveStateUnavailableException || ex is Microsoft.Data.Sqlite.SqliteException)
			{
				Notice("Couldn't set the earlier reply aside in " + session.PersonaName + "'s memory, so nothing was changed: " + ex.Message);
				return;
			}
		}
		session.Turns.Remove(turn);
		if (userViews.Remove(turn.Id, out MessageView? mine))
		{
			Messages.Children.Remove(mine);
		}
		if (replyViews.Remove(turn.Id, out MessageView? theirs))
		{
			Messages.Children.Remove(theirs);
		}
		store.SaveChat(session);
		bool quiet = turn.Unprompted && turn.Cue.Contains("\"Picture this moment\"", StringComparison.Ordinal);
		await SendAsync(turn.Unprompted ? turn.Cue : null, turn.Unprompted ? turn.Attachments.FirstOrDefault() : null, again: turn, retryNote: note, quiet: quiet);
	}

	/// <summary>Saves one reply as a WAV file in the voice she speaks with, so it can be played or sent elsewhere.</summary>
	private async Task SaveReplyAudioAsync(ChatSession session, Turn turn)
	{
		string who = session.IsCompanion ? session.Speaker : "Aquila";
		SaveFileDialog dialog = new SaveFileDialog
		{
			Filter = "Sound file (*.wav)|*.wav",
			FileName = who + " " + DateTime.Now.ToString("yyyy-MM-dd HHmm") + ".wav"
		};
		if (dialog.ShowDialog(this) != true)
		{
			return;
		}
		VoiceOptions options = VoiceFor(session);
		VoiceStatusText.Text = "Voice: saving audio…";
		try
		{
			TimeSpan length = await speech.SaveAudioAsync(turn, options, dialog.FileName, monitorCancellation.Token);
			if (!featuresClosing)
			{
				VoiceStatusText.Text = "Voice: saved " + System.IO.Path.GetFileName(dialog.FileName) + $" ({length.TotalSeconds:0} s)";
				Notice("Saved " + who + "'s reply as audio: " + dialog.FileName);
			}
		}
		catch (OperationCanceledException)
		{
			if (!featuresClosing)
			{
				VoiceStatusText.Text = "Voice: saving audio stopped.";
			}
		}
		catch (Exception ex)
		{
			if (!featuresClosing)
			{
				VoiceStatusText.Text = "Voice: " + ex.Message.Truncate(400);
				Notice("Couldn't save the audio: " + ex.Message.Truncate(400));
				UiSounds.Play(UiSound.Notice);
			}
		}
	}

	private async void ReplayVoice_Click(object sender, RoutedEventArgs e)
	{
		if (busy || current == null)
		{
			return;
		}
		ChatSession session = current;
		Turn turn = session.Turns.LastOrDefault((Turn t) => t.Status == "complete");
		if (turn == null)
		{
			Notice("Complete a reply before replaying speech.");
			return;
		}
		VoiceOptions options = VoiceFor(session);
		try
		{
			await SpeakTurnAsync(session, turn, options);
			if (!featuresClosing && chats.Contains(session))
			{
				store.SaveChat(session);
			}
		}
		catch (Exception ex)
		{
			if (!featuresClosing)
			{
				VoiceStatusText.Text = "Voice: " + ex.Message.Truncate(400);
			}
		}
	}

	private void StopVoice_Click(object sender, RoutedEventArgs e)
	{
		speech.Stop();
		sounds.Stop();
	}

	public MainWindow(string? dataRoot = null, string? speechAssets = null)
	{
		InitializeComponent();
		Composer.PreviewKeyDown += Composer_PastePicture;
		base.CommandBindings.Add(new CommandBinding(DeleteChatCommand, DeleteChat_Executed, DeleteChat_CanExecute));
		base.CommandBindings.Add(new CommandBinding(RenameChatCommand, RenameChat_Executed, DeleteChat_CanExecute));
		base.CommandBindings.Add(new CommandBinding(ArchiveChatCommand, ArchiveChat_Executed, DeleteChat_CanExecute));
		base.CommandBindings.Add(new CommandBinding(CarryOverCommand, CarryOver_Executed, CarryOver_CanExecute));
		LivingChanged += RefreshJournalButton;
		MessageView.AnimateRequested += AnimateChatPicture;
		store = new Storage(dataRoot);
		// A restore from a core asked for before the restart happens now, before anything opens the companions' files.
		ApplyPendingCoreRestore();
		this.settings = store.LoadSettings();
		Settings settings = this.settings;
		// Capture the shipped theme colours once, then re-apply any colours the user saved.
		ThemeScheme.CaptureDefaults();
		ThemeScheme.Apply(settings.ColorScheme);
		MessageView.ShowPersonaThoughts = settings.ShowPersonaThoughts;
		AquilaLocal.Companion.ThoughtMarkup.Person = settings.ThoughtPerson == "third" ? AquilaLocal.Companion.MarkupPerson.Third : AquilaLocal.Companion.MarkupPerson.First;
		{
			Color thoughtColor = MarkupColors.Parse(settings.ThoughtColor, MarkupColors.DefaultThought);
			Color actionColor = MarkupColors.Parse(settings.ActionColor, MarkupColors.DefaultAction);
			if (thoughtColor != actionColor)
			{
				MarkupColors.Set(thoughtColor, actionColor);
			}
		}
		MarkupBar.Attach(Composer);
		StartLiving();
		SidebarColumn.Width = new GridLength(Math.Clamp(settings.SidebarWidth, SidebarColumn.MinWidth, SidebarColumn.MaxWidth));
		AvatarColumn.Width = new GridLength(Math.Clamp(settings.AvatarWidth, AvatarColumn.MinWidth, AvatarColumn.MaxWidth));
		FitSidebar();
		MarkupBar.ShowThoughts = settings.ShowPersonaThoughts;
		MarkupBar.ShowThoughtsChanged += delegate(bool show)
		{
			MessageView.ShowPersonaThoughts = show;
			SaveMarkupLook();
		};
		MarkupBar.LookChanged += SaveMarkupLook;
		if (settings.Inference == null)
		{
			InferencePreferences obj = new InferencePreferences
			{
				CustomContext = this.settings.Context
			};
			InferencePreferences inferencePreferences = obj;
			settings.Inference = obj;
		}
		memories = new MemoryStore(store.Root);
		semantic = new SemanticMemory(memories, store.Root);
		personalities = new PersonalityStore(store.Root);
		companion = new CompanionHost(store.Root);
		StartCores();
		base.Loaded += delegate { NoticeUnseenGrowth(); };
		engine = new Engine(store.Root);
		speech = new SpeechService(store.Root, speechAssets);
		avatar = new AvatarHost(store.Root);
		engine.Status += delegate(string text)
		{
			base.Dispatcher.InvokeAsync(() => StatusText.Text = text);
		};
		if (this.settings.UnreadSince == null)
		{
			this.settings.UnreadSince = DateTimeOffset.Now;
			try
			{
				store.SaveSettings(this.settings);
			}
			catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
			{
			}
		}
		ChatSession.UnreadSince = this.settings.UnreadSince.Value;
		chats = new ObservableCollection<ChatSession>(store.LoadChats());
		ChatsList.ItemsSource = chats;
		ApplyChatFilter();
		ShowSettings();
		BuildRail();
		StatusText.Text = "No model loaded";
		if (chats.Count > 0)
		{
			ChatsList.SelectedItem = chats[0];
		}
		else
		{
			NewChat();
		}
		base.Loaded += delegate
		{
			_ = StartWakeIfEnabledAsync();
		};
		renderTimer = new DispatcherTimer
		{
			Interval = TimeSpan.FromMilliseconds(100.0)
		};
		renderTimer.Tick += delegate
		{
			RenderLive(final: false);
			RefreshShell();
		};
		renderTimer.Start();
		InitializeFeatures();
		InitializeHelpers();
		InitializePhone();
		InitializeAvatar();
		InitializeVoice();
		InitializeShell();
		if (store.RecoveryNotice != null)
		{
			Notice(store.RecoveryNotice);
		}
	}

	private void ShowSettings()
	{
		RefreshPaths();
		MemoryBox.Text = settings.Memory;
		InstructionsBox.Text = settings.Instructions;
		ShowInferenceSettings();
		ReplyEmojiCheck.IsChecked = settings.ReplyEmoji;
		LearnMemoryCheck.IsChecked = settings.LearnMemories;
		UseMemoryCheck.IsChecked = settings.UseMemories;
		SemanticMemoryCheck.IsChecked = settings.SemanticMemories;
		RefreshPersonalities();
		TempBox.Text = settings.Temperature.ToString(CultureInfo.InvariantCulture);
		string effMode = ChatSampling.EffectiveMode(settings);
		SamplingModeCombo.SelectedItem = SamplingModeCombo.Items.Cast<ComboBoxItem>().FirstOrDefault((ComboBoxItem i) => (i.Tag as string) == effMode) ?? SamplingModeCombo.Items[0];
		GpuBox.Text = settings.GpuLayers.ToString();
		MaxTokensBox.Text = settings.MaxTokens.ToString();
		ThinkingCheck.IsChecked = settings.Thinking;
		SmartThinkingCheck.IsChecked = settings.SmartThinking;
		ToolsCheck.IsChecked = settings.WorkspaceTools;
		CodingCheck.IsChecked = settings.WorkspaceCoding;
		CodingAutoCheck.IsChecked = settings.WorkspaceCodingAutoApprove;
		TestCopyBox.Text = settings.TestCopyFolder ?? "";
		MainAppBox.Text = settings.MainAppFolder ?? "";
		UpdateStagingMenuButtons();
		CpuBox.Text = settings.CpuThreads.ToString();
		ThinkingBudgetBox.Text = settings.ThinkingBudget.ToString();
		LookupCheck.IsChecked = settings.RequireLookup;
		UiSoundsCheck.IsChecked = settings.UiSounds;
		UiSoundVolumeSlider.Value = settings.UiSoundVolume;
		UiSoundVolumePanel.IsEnabled = settings.UiSounds;
		ShowDetailsCheck.IsChecked = settings.ShowTechnicalDetails;
		ContextCombo.SelectedItem = ContextCombo.Items.Cast<ComboBoxItem>().FirstOrDefault((ComboBoxItem i) => i.Content.ToString() == settings.Context.ToString()) ?? ContextCombo.Items[1];
	}

	private void RefreshPaths()
	{
		ModelName.Text = (string.IsNullOrEmpty(settings.ModelPath) ? "No model selected" : Path.GetFileNameWithoutExtension(settings.ModelPath));
		ModelName.ToolTip = settings.ModelPath;
		VisionStatus.Text = (string.IsNullOrEmpty(settings.ProjectorPath) ? "Vision: no projector selected" : ("Vision ready · " + Path.GetFileName(settings.ProjectorPath)));
		WorkspaceName.Text = (string.IsNullOrEmpty(settings.Workspace) ? "No folder selected" : settings.Workspace);
		WorkspaceName.ToolTip = settings.Workspace;
	}

	private bool ReadSettings()
	{
		try
		{
			// Start from a copy of everything (voice commands, listening, soundboard, pictures, thought colours…),
			// then take what the settings panel shows. Building a fresh object here used to drop newer options.
			Settings settings = System.Text.Json.JsonSerializer.Deserialize<Settings>(System.Text.Json.JsonSerializer.Serialize(this.settings)) ?? new Settings();
			settings.ModelPath = this.settings.ModelPath;
			settings.ProjectorPath = this.settings.ProjectorPath;
			settings.VisionDisabled = this.settings.VisionDisabled;
			settings.Workspace = this.settings.Workspace;
			settings.Memory = MemoryBox.Text;
			settings.Instructions = InstructionsBox.Text;
			settings.Context = contextTokens;
			settings.ReplyEmoji = (ReplyEmojiCheck.IsChecked == true);
			settings.MaxTokens = int.Parse(MaxTokensBox.Text, CultureInfo.InvariantCulture);
			settings.Temperature = double.Parse(TempBox.Text, CultureInfo.InvariantCulture);
			settings.SamplingMode = ((SamplingModeCombo.SelectedItem as ComboBoxItem)?.Tag as string) ?? ChatSampling.EffectiveMode(this.settings);
			settings.GpuLayers = int.Parse(GpuBox.Text, CultureInfo.InvariantCulture);
			settings.CpuThreads = int.Parse(CpuBox.Text, CultureInfo.InvariantCulture);
			settings.Inference = ReadInferenceSettings();
			settings.Hardware = this.settings.Hardware;
			settings.ThinkingBudget = int.Parse(ThinkingBudgetBox.Text, CultureInfo.InvariantCulture);
			settings.RequireLookup = (LookupCheck.IsChecked == true);
			settings.LearnMemories = (LearnMemoryCheck.IsChecked == true);
			settings.UseMemories = (UseMemoryCheck.IsChecked == true);
			settings.SemanticMemories = (SemanticMemoryCheck.IsChecked == true);
			settings.PersonalityId = ((PersonalityCombo.SelectedItem as PersonalityProfile)?.Id ?? "default");
			settings.Voice = this.settings.Voice;
			settings.AvatarEnabled = this.settings.AvatarEnabled;
			settings.Avatar = this.settings.Avatar;
			settings.AvatarFolder = this.settings.AvatarFolder;
			settings.AvatarModelPath = this.settings.AvatarModelPath;
			settings.Sprite = this.settings.Sprite;
			settings.WebMode = this.settings.WebMode;
			settings.WebKeyProtected = this.settings.WebKeyProtected;
			settings.Thinking = (ThinkingCheck.IsChecked == true);
			settings.SmartThinking = (SmartThinkingCheck.IsChecked == true);
			settings.WorkspaceTools = (ToolsCheck.IsChecked == true);
			settings.WorkspaceCoding = (CodingCheck.IsChecked == true);
			settings.WorkspaceCodingAutoApprove = (CodingAutoCheck.IsChecked == true);
			settings.TestCopyFolder = (TestCopyBox.Text ?? "").Trim();
			settings.MainAppFolder = (MainAppBox.Text ?? "").Trim();
			settings.UiSounds = (UiSoundsCheck.IsChecked == true);
			settings.UiSoundVolume = UiSoundVolumeSlider.Value;
			settings.ShowTechnicalDetails = (ShowDetailsCheck.IsChecked == true);
			settings.Validate();
			store.SaveSettings(settings);
			this.settings = settings;
			ApplyUiSoundSettings();
			UpdateStagingMenuButtons();
			return true;
		}
		catch (Exception ex) when (((ex is ArgumentException || ex is FormatException || ex is OverflowException || ex is IOException || ex is UnauthorizedAccessException) ? 1 : 0) != 0)
		{
			Notice("Settings: " + ex.Message);
			return false;
		}
	}

	private void NewChat(string personaId = "", string personaName = "")
	{
		if (!busy)
		{
			ChatSession chatSession = chats.FirstOrDefault((ChatSession c) => c.Turns.Count == 0 && c.PersonaId == personaId);
			if (chatSession == null)
			{
				chatSession = new ChatSession
				{
					PersonaId = personaId,
					PersonaName = personaName,
					Title = (personaId.Length > 0) ? ("Chat with " + personaName) : "New conversation",
					Location = LastLocation(personaId),
					Town = LastTown(personaId)
				};
				chats.Insert(0, chatSession);
			}
			ChatsList.SelectedItem = chatSession;
			if (personaId.Length > 0 && chatSession.Turns.Count == 0)
			{
				ChatSession opening = chatSession;
				base.Dispatcher.BeginInvoke(new Action(delegate
				{
					_ = OpenChatAsync(opening);
				}), DispatcherPriority.Background);
			}
		}
	}

	/// <summary>A new chat with her: she opens it herself, in her own words, from who she is, what she remembers and how
	/// long it's been. Only when the model is already loaded (a new chat never starts loading it by itself).</summary>
	private async Task OpenChatAsync(ChatSession session)
	{
		if (current != session || session.Turns.Count > 0 || busy || attaching || !engine.Ready)
		{
			return;
		}
		Turn? lastTalk = chats.Where((ChatSession c) => c != session && c.PersonaId == session.PersonaId).SelectMany((ChatSession c) => c.Turns).Where((Turn t) => t.Status == "complete").OrderByDescending((Turn t) => t.Created).FirstOrDefault();
		string since = (lastTalk == null) ? "This is the very first time you two are talking." : ("You last talked on " + AquilaLocal.Companion.ContextInjector.When(lastTalk.Created, DateTimeOffset.Now) + ".");
		string cue = session.CarryOver.Trim().Length > 0
			? "[No message from them yet. They've just opened a new chat to carry on from your last one. " + since + " Pick up right where you left off (your notes say how things stood), in your own voice, as if no time had passed unless it has. Keep it short.]"
			: "[No message from them yet. They've just opened a new chat with you. " + since
			+ " Start the conversation yourself, in your own voice: something that fits who you are, how you feel right now, the time of day, and what you remember about them and where things stand (a plan, something they mentioned, something on your mind). Don't open with a generic greeting or by asking how you can help. Keep it short.]";
		await SendAsync(cue);
	}

	private void New_Click(object sender, RoutedEventArgs e)
	{
		NewChat();
	}

	private void Chats_Changed(object sender, SelectionChangedEventArgs e)
	{
		if (ChatsList.SelectedItem is ChatSession chatSession)
		{
			speech.Stop();
			current = chatSession;
			RenderChat();
			MarkRead();
			ApplyChatFilter();
		}
	}

	private void RenderChat()
	{
		Messages.Children.Clear();
		MetricsText.Text = "";
		NoticeBox.Visibility = Visibility.Collapsed;
		if (current == null)
		{
			return;
		}
		ChatTitle.Text = current.Title;
		ShowLocation();
		RefreshContextMeter();
		ImageSource? avatar = RefreshChatAvatar(current);
		RefreshAvatarIdentity();
		replyViews.Clear();
		userViews.Clear();
		Welcome.Visibility = ((current.Turns.Count != 0) ? Visibility.Collapsed : Visibility.Visible);
		foreach (Turn turn in current.Turns)
		{
			if (turn.Arrival || turn.Departure)
			{
				AddArrivalNote(turn);
				if (turn.Answer.Trim().Length == 0 && turn.Status == "complete")
				{
					continue;
				}
			}
			MessageView messageView = new MessageView("You");
			messageView.SetTime(turn.Created);
			messageView.ShowPictures(turn.Attachments);
			messageView.Update(Attachments.VisibleText(turn), "", null, "", renderMarkdown: false);
			messageView.SetReaction(turn.Reaction, current.Speaker);
			if (turn.Unprompted)
			{
				// Living mode: she messaged first, so there's no message from you to show.
				messageView.Visibility = Visibility.Collapsed;
			}
			Messages.Children.Add(messageView);
			userViews[turn.Id] = messageView;
			if (live != null && turn == activeTurn && current == liveSession)
			{
				// Back in the chat she's still writing in: show the same reply, still filling in.
				Messages.Children.Add(live);
				replyViews[turn.Id] = live;
				continue;
			}
			MessageView messageView2 = turn.ByGuest ? new MessageView(turn.SpeakerName, animate: false, GuestPicture(turn.SpeakerId)) : new MessageView(current.Speaker, animate: false, avatar);
			ShowReply(messageView2, turn, generating: false);
			messageView2.SetReaction(turn.UserReaction, "You");
			Messages.Children.Add(messageView2);
			replyViews[turn.Id] = messageView2;
			RefreshNotices(current, turn);
			AddReplyActions(messageView2, current, turn);
		}
		RefreshGuests();
		RefreshUsage();
		followBottom = true;
		ChatScroll.ScrollToEnd();
		RefreshContextControls();
		RefreshShell();
		MarkRead();
	}


	private async void Send_Click(object sender, RoutedEventArgs e)
	{
		await SendAsync();
	}

	private Task? pendingLearning;

	private async Task LearnInBackgroundAsync(ChatSession session, Turn turn)
	{
		try
		{
			if ((object)(await new MemoryLearner(engine, memories, personalities).LearnAsync(settings, session, turn, monitorCancellation.Token)) != null)
			{
				turn.Activity.Add("Memory: " + turn.MemoryLearningStatus + $" · {turn.MemoryPromptTokens + turn.MemoryCompletionTokens:N0} tokens included in session usage.");
				RefreshNotices(session, turn);
			}
		}
		catch (OperationCanceledException)
		{
			turn.MemoryLearningStatus = "stopped";
		}
		catch (Exception ex)
		{
			turn.MemoryLearningStatus = "failed";
			turn.Activity.Add("Memory update failed: " + ex.Message + ". Your completed answer is saved.");
		}
		try
		{
			store.SaveChat(session);
		}
		catch (Exception ex2) when (ex2 is IOException || ex2 is UnauthorizedAccessException)
		{
		}
	}

	/// <summary>
	/// After a persona's reply: satisfaction loop, remember the exchange, and start the summary pass when due.
	/// A failure here is shown loudly; the reply itself is already saved.
	/// </summary>
	private async Task CompleteCompanionTurnAsync(ChatSession session, Turn turn, AquilaLocal.Companion.CompanionRuntime runtime, AquilaLocal.Companion.PreparedTurn prepared)
	{
		try
		{
			string chatId = session.Id;
			string turnId = turn.Id;
			string user = Attachments.VisibleText(turn);
			string reply = turn.Answer;
			bool spoken = turn.Spoken;
			AquilaLocal.Companion.CompletedTurn done = await Task.Run(() => runtime.Complete(prepared, chatId, turnId, user, reply, DateTimeOffset.Now, spoken));
			AquilaLocal.Companion.LoopResult loop = done.Loop;
			turn.DriveReport = loop.Drive + (loop.Satisfied ? " satisfied" : " not satisfied") + " (" + loop.Reason + ")"
				+ string.Concat(loop.Changes.Select((AquilaLocal.Companion.DriveChange c) => $" · {c.Drive} {c.Old:0.0}→{c.New:0.0}"))
				+ (loop.Milestones.Count > 0 ? " · milestone: " + string.Join(", ", loop.Milestones.Select((AquilaLocal.Companion.Milestone m) => m.Kind)) : "");
			turn.Activity.Add(session.PersonaName + ": " + turn.DriveReport);
			if (done.SummaryDue)
			{
				pendingCompanion = SummarizeCompanionAsync(session, turn, runtime);
			}
			else if (done.NotesDue)
			{
				pendingCompanion = SummarizeCompanionAsync(session, turn, runtime, notesOnly: true);
			}
			// Anything they said is coming up is noted, so she can ask how it went afterwards.
			pendingCompanion = NoteFollowUpsAfter(pendingCompanion, session, user, reply);
		}
		catch (Exception ex)
		{
			turn.Activity.Add(session.PersonaName + "'s drives were NOT updated: " + ex.Message);
			Notice(session.PersonaName + "'s reply is saved, but her drives and memory were NOT updated: " + ex.Message);
			UiSounds.Play(UiSound.Notice);
			companion.Forget(session.PersonaId);
		}
	}

	/// <param name="notesOnly">The quick pass every few messages: she notes what's new, nothing is folded.</param>
	private async Task SummarizeCompanionAsync(ChatSession session, Turn turn, AquilaLocal.Companion.CompanionRuntime runtime, bool notesOnly = false, string? who = null)
	{
		string name = who ?? session.PersonaName;
		try
		{
			AquilaLocal.Companion.Summarizer summarizer = CompanionHost.SummarizerFor(runtime, engine, Math.Min(settings.Context, engine.SlotContext ?? settings.Context));
			AquilaLocal.Companion.SummaryResult result = notesOnly ? await summarizer.NoteAsync(DateTimeOffset.Now, monitorCancellation.Token) : await summarizer.RunAsync(DateTimeOffset.Now, monitorCancellation.Token);
			if (result != null && notesOnly)
			{
				int n = result.Added + result.Corrected;
				turn.Activity.Add(name + ": " + (n == 0 ? "looked over the last few messages; nothing new to remember." : n == 1 ? "noted 1 thing to remember from the last few messages." : $"noted {n} things to remember from the last few messages."));
				turn.CompanionMemoryIds = result.NewEntryIds.ToList();
				RefreshNotices(session, turn);
			}
			else if (result != null)
			{
				turn.Activity.Add($"{name}: folded {result.FoldedExchanges} older exchange(s) into her long-term memory (about {result.Tokens:N0} tokens).");
				turn.CompanionMemoryIds = result.NewEntryIds.ToList();
				RefreshNotices(session, turn);
			}
		}
		catch (OperationCanceledException)
		{
		}
		catch (Exception ex)
		{
			turn.Activity.Add($"{name}'s memory summary failed and will be retried next turn: {ex.Message}");
			// Fail loud: without this, her long-term memory quietly stops growing.
			Notice($"{name}'s long-term memory couldn't be updated (it will retry next message): {ex.Message}");
		}
		try
		{
			store.SaveChat(session);
		}
		catch (Exception ex2) when (ex2 is IOException || ex2 is UnauthorizedAccessException)
		{
		}
	}

	/// <summary>Saves how thoughts and actions look (shown or hidden, colours, first or third person) and redraws the chat.</summary>
	private void SaveMarkupLook()
	{
		settings.ShowPersonaThoughts = MessageView.ShowPersonaThoughts;
		settings.ThoughtColor = MarkupColors.Hex(MarkupColors.ThoughtColor);
		settings.ActionColor = MarkupColors.Hex(MarkupColors.ActionColor);
		settings.ThoughtPerson = AquilaLocal.Companion.ThoughtMarkup.Person == AquilaLocal.Companion.MarkupPerson.Third ? "third" : "first";
		MarkupBar.ShowThoughts = MessageView.ShowPersonaThoughts;
		try
		{
			store.SaveSettings(settings);
		}
		catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
		{
			Notice("Couldn't save how thoughts and actions look: " + ex.Message);
		}
		if (!busy)
		{
			RenderChat();
		}
	}

	private void Scenes_Click(object sender, RoutedEventArgs e)
	{
		if (busy)
		{
			return;
		}
		SceneDirector director = new SceneDirector(engine, companion);
		Func<string, string, CancellationToken, Task>? speakLine = null;
		if (settings.Voice.Enabled)
		{
			speakLine = async delegate(string personaId, string text, CancellationToken ct)
			{
				Turn line = new Turn { Answer = text, Status = "complete" };
				await speech.SpeakAsync(line, VoiceForPersona(personaId), ct);
			};
		}
		SceneWindow window = new SceneWindow(companion, director, () => settings, speakLine, SaveMarkupLook, (string text, CancellationToken ct) => PlayCuedSoundsAsync(persona: true, text, ct));
		window.Owner = this;
		window.CastChanged += ShowRoom;
		try
		{
			window.ShowDialog();
		}
		finally
		{
			ShowRoom(Array.Empty<(string Id, string Name)>());
		}
	}

	private void Companion_Click(object sender, RoutedEventArgs e)
	{
		if (busy)
		{
			return;
		}
		OpenCompanions(null, null);
	}

	private void OpenCompanions(string? personaId, IEnumerable<long>? highlight, IEnumerable<long>? highlightWardrobe = null)
	{
		bool started = false;
		CompanionWindow window = new CompanionWindow(companion, delegate(string id, string name)
		{
			started = true;
			NewChat(id, name);
		}, personaId, highlight, highlightWardrobe, speech.VoiceChoices);
		window.PrimeKit = PrimeKitNow;
		window.CoreActions = CoreActionsFor();
		window.Owner = this;
		window.ShowDialog();
		if (window.RestoreRequested != null)
		{
			RestoreAndRestart(window.RestoreRequested);
			return;
		}
		if (window.RemoveRequested != null)
		{
			RemoveAndRestart(window.RemoveRequested);
			return;
		}
		if (!started && current != null && current.IsCompanion && !busy)
		{
			// Her profile picture may have changed.
			RenderChat();
		}
	}

	/// <summary>Shows her profile picture beside the chat title in a companion chat, and returns it for her messages.</summary>
	private ImageSource? RefreshChatAvatar(ChatSession session)
	{
		ImageSource? avatar = (session.IsCompanion && session.PersonaId.Length > 0) ? companion.ProfilePicture(session.PersonaId) : null;
		ChatAvatar.Fill = (avatar != null) ? new ImageBrush(avatar) { Stretch = Stretch.UniformToFill } : null;
		ChatAvatar.Visibility = (avatar != null) ? Visibility.Visible : Visibility.Collapsed;
		if (session == current)
		{
			RefreshAvatarIdentity();
		}
		return avatar;
	}

	/// <summary>Puts a clickable "New memory created" notice under a reply once memories came out of it.</summary>
	private void RefreshNotices(ChatSession session, Turn turn)
	{
		if (session != current || !replyViews.TryGetValue(turn.Id, out MessageView? view))
		{
			return;
		}
		List<(string Text, Action Open)> items = new List<(string Text, Action Open)>();
		if (session.IsCompanion)
		{
			List<long> ids = turn.CompanionMemoryIds.ToList();
			if (ids.Count > 0)
			{
				string personaId = session.PersonaId;
				items.Add((ids.Count == 1 ? "New memory created" : $"{ids.Count} new memories created", delegate
				{
					OpenCompanions(personaId, ids);
				}));
			}
			if (turn.MovedTo.Length > 0)
			{
				items.Add(("Moved to: " + turn.MovedTo.Truncate(60), delegate
				{
					Location_Click(this, new RoutedEventArgs());
				}));
			}
			List<long> outfits = turn.CompanionWardrobeIds.ToList();
			if (outfits.Count > 0)
			{
				string personaId = session.PersonaId;
				items.Add(("Changed outfit", delegate
				{
					OpenCompanions(personaId, null, outfits);
				}));
			}
		}
		else
		{
			List<string> ids = turn.LearnedMemoryIds.ToList();
			if (ids.Count > 0)
			{
				items.Add((ids.Count == 1 ? "New memory created" : $"{ids.Count} new memories created", delegate
				{
					OpenMemories(ids[0]);
				}));
			}
		}
		view.SetNotices(items);
	}

	/// <summary>Sends what's in the message box; with a cue, she speaks first instead (no message from you),
	/// told only why (a new chat opening, a picture you had her draw).</summary>
	/// <param name="again">The reply being tried again: its message is sent once more, with <paramref name="retryNote"/>.</param>
	/// <param name="quiet">Her reaction to a picture: no new pictures, videos or web lookups in it.</param>
	private async Task SendAsync(string? cue = null, Attachment? cuePicture = null, Turn? again = null, string retryNote = "", bool quiet = false)
	{
		bool cued = cue != null;
		if (pendingSpeechResume is { IsCompleted: false })
		{
			StatusText.Text = "Loading the chat model again…";
			await pendingSpeechResume;
		}
		await inferenceStartup;
		if (pendingLearning != null)
		{
			Task learning = pendingLearning;
			pendingLearning = null;
			await learning;
		}
		if (pendingCompanion != null)
		{
			Task summarizing = pendingCompanion;
			pendingCompanion = null;
			await summarizing;
		}
		if (busy || attaching || (!cued && again == null && string.IsNullOrWhiteSpace(Composer.Text) && pendingAttachments.Count == 0) || current == null || (cued && !current.IsCompanion) || !ReadSettings())
		{
			return;
		}
		if (!File.Exists(settings.ModelPath))
		{
			Notice("Choose a GGUF model in Settings before sending a message.");
			return;
		}
		if (Composer.Text.Length > 100000)
		{
			Notice("This message is too long. Please use a smaller excerpt.");
			return;
		}
		if (!cued && again == null && current.IsCompanion && AquilaLocal.Companion.PersonaTuning.IsCommand(Composer.Text))
		{
			// /tune is handled here and never sent to the model.
			try
			{
				AquilaLocal.Companion.TuningResult tuned = companion.Tune(current.PersonaId, Composer.Text);
				Notice(tuned.Message);
				Composer.Clear();
			}
			catch (Exception ex) when (ex is ArgumentException || ex is AquilaLocal.Companion.PersonaConfigException || ex is AquilaLocal.Companion.DriveStateUnavailableException || ex is IOException)
			{
				Notice("Tuning: " + ex.Message);
			}
			return;
		}
		if (!cued && again == null && current.IsCompanion && current.PresentGuests.Count > 0)
		{
			// Someone else is here: your message goes to whoever you picked, or whoever fits best.
			ChatSession groupChat = current;
			string answerer = await PickResponderAsync(groupChat, Composer.Text);
			AquilaLocal.Companion.Group.ChatGuest? guestAnswers = groupChat.PresentGuests.FirstOrDefault((AquilaLocal.Companion.Group.ChatGuest g) => g.PersonaId == answerer);
			if (guestAnswers != null && !busy && current == groupChat)
			{
				NoticeBox.Visibility = Visibility.Collapsed;
				await GuestAnswerAsync(groupChat, guestAnswers);
				return;
			}
		}
		if (speech.Active || !settings.Voice.KeepLoaded)
		{
			speech.Stop();
		}
		NoticeBox.Visibility = Visibility.Collapsed;
		InterruptLiving();
		followUpCts?.Cancel();
		ChatSession session = current;
		// What she's told about her last message: your reaction to it and, with read receipts, when you read it.
		Turn? previous = session.Turns.LastOrDefault((Turn t) => t.Status == "complete");
		string aboutLast = (again != null) ? again.Cue : (!cued && session.IsCompanion && previous != null)
			? AquilaLocal.Companion.ReadReceipts.NextMessageNote(previous.UserReaction, previous.AnsweredAt, previous.ReadAt, DateTimeOffset.Now, settings.ReadReceipts)
			: "";
		Turn turn = cued ? new Turn
		{
			User = "",
			Cue = cue!,
			Unprompted = true,
			Attachments = (cuePicture != null) ? new List<Attachment> { cuePicture } : new List<Attachment>(),
			Status = "generating"
		} : (again != null) ? new Turn
		{
			User = again.User,
			Cue = aboutLast,
			Attachments = again.Attachments.ToList(),
			Status = "generating",
			Spoken = again.Spoken,
			FollowUp = again.FollowUp
		} : new Turn
		{
			User = (string.IsNullOrWhiteSpace(Composer.Text) ? "Please review the attached files." : AquilaLocal.Companion.EmojiShortcodes.ReplaceAll(Composer.Text.Trim())),
			Cue = aboutLast,
			Attachments = pendingAttachments.ToList(),
			Status = "generating",
			Spoken = pendingSpoken
		};
		if (!cued && again == null)
		{
			pendingSpoken = false;
		}
		// Only the newest reply can be tried again.
		Turn? before = session.Turns.LastOrDefault();
		if (before != null && replyViews.TryGetValue(before.Id, out MessageView? beforeView))
		{
			beforeView.RemoveAction(TryAgainTip);
			beforeView.RemoveAction(DeleteTip);
		}
		if (!cued && !session.Renamed && session.Turns.All((Turn t) => t.Unprompted))
		{
			session.Title = AquilaLocal.Companion.ThoughtMarkup.Plain(turn.User).Replace('\n', ' ').Replace('\r', ' ').Truncate(42);
		}
		session.Turns.Add(turn);
		store.SaveChat(session);
		if (chats.IndexOf(session) > 0)
		{
			chats.Move(chats.IndexOf(session), 0);
		}
		ChatsList.Items.Refresh();
		ChatTitle.Text = session.Title;
		ImageSource? replyAvatar = RefreshChatAvatar(session);
		Welcome.Visibility = Visibility.Collapsed;
		if (!cued)
		{
			MessageView messageView = new MessageView("You", animate: true);
			messageView.SetTime(turn.Created);
			messageView.ShowPictures(turn.Attachments);
			messageView.Update(Attachments.VisibleText(turn), "", null, "", renderMarkdown: false);
			Messages.Children.Add(messageView);
			userViews[turn.Id] = messageView;
		}
		live = new MessageView(session.Speaker, animate: true, replyAvatar);
		ShowReply(live, turn, generating: true);
		Messages.Children.Add(live);
		replyViews[turn.Id] = live;
		UiSounds.Play(UiSound.Send);
		sendStarted = DateTime.UtcNow;
		activeTurn = turn;
		liveSession = session;
		if (!cued && again == null)
		{
			Composer.Clear();
			pendingAttachments.Clear();
			RenderAttachmentChips();
		}
		followBottom = true;
		SetBusy(value: true);
		bool leaked = false;
		bool garbled = false;
		operation = new CancellationTokenSource();
		Agent agent = new Agent(engine, memories, semantic, personalities);
		agent.Companion = companion;
		agent.GesturePrompt = GesturePromptFor;
		agent.RetryNote = retryNote;
		agent.GentleSampling = retryNote.StartsWith(AquilaLocal.Companion.Garble.RedoNote, StringComparison.Ordinal);
		agent.AllowWeb = !quiet;
		string? toldAbout = null;
		if (session.IsCompanion && session.PersonaId.Length > 0)
		{
			try
			{
				if (!IsSelf(session.PersonaId) && engine.Ready && Today.Load(session.PersonaId, DateTimeOffset.Now) == null)
				{
					using CancellationTokenSource dayCts = new CancellationTokenSource(TimeSpan.FromSeconds(40));
					StatusText.Text = session.PersonaName + " is starting " + AquilaLocal.Companion.Genders.Possessive(GenderOf(session.PersonaId)) + " day…";
					await EnsureTodayAsync(session.PersonaId, dayCts.Token);
				}
			}
			catch (OperationCanceledException)
			{
			}
			(agent.ExtraInnerState, toldAbout) = MoodInnerState(session.PersonaId, session, turn);
			agent.UserName = UserNameForCompanions();
			if (session.PresentGuests.Count > 0)
			{
				string groupNote = "";
				try
				{
					Relationships.Reload();
					groupNote = AquilaLocal.Companion.Group.GroupChat.HostNote(session.PersonaName, agent.UserName, session.PresentGuests, Relationships, session.PersonaId);
				}
				catch (AquilaLocal.Companion.PersonaConfigException ex)
				{
					Notice(ex.Message);
					groupNote = AquilaLocal.Companion.Group.GroupChat.HostNote(session.PersonaName, agent.UserName, session.PresentGuests, null, session.PersonaId);
				}
				agent.ExtraInnerState = (agent.ExtraInnerState + "\n" + groupNote).Trim();
			}
			// Where she is and what she's been up to with the others since you last talked.
			string meetupNote = (SelfNoteFor(session) + "\n" + RealityNoteFor(session.PersonaId) + "\n" + MeetupNoteFor(session, session.PersonaId, turn)).Trim();
			if (meetupNote.Length > 0)
			{
				agent.ExtraInnerState = (agent.ExtraInnerState + "\n" + meetupNote).Trim();
			}
			// Where you are right now (your status), and after hours apart, what happened in between as she remembers it.
			string statusNote = YourStatusNote(session.PersonaId, DateTimeOffset.Now);
			if (statusNote.Length > 0)
			{
				agent.ExtraInnerState = (agent.ExtraInnerState + "\n" + statusNote).Trim();
			}
			if (!quiet && !IsSelf(session.PersonaId))
			{
				string bridge = await BridgeTheGapAsync(session, turn, operation.Token);
				if (bridge.Length > 0)
				{
					agent.ExtraInnerState = (agent.ExtraInnerState + "\n" + bridge).Trim();
				}
			}
		}
		if (settings.Pictures.Enabled && !quiet)
		{
			agent.MakePicture = (string arguments, Turn pictureTurn, CancellationToken pictureCt) => MakePictureForTurnAsync(session, pictureTurn, arguments, pictureCt);
		}
		if (settings.Video.Enabled && !quiet)
		{
			agent.MakeVideo = (string arguments, Turn videoTurn, CancellationToken videoCt) => MakeVideoForTurnAsync(session, videoTurn, arguments, videoCt);
		}
		agent.ApproveWeb = (string action) => Task.FromResult(AquilaDialog.Confirm(this, "Allow web lookup?", action + "\n\nThis search or address will be sent over the internet.", "Allow", "Don't allow"));
		agent.ApproveCoding = (string title, string detail) =>
		{
			if (settings.WorkspaceCodingAutoApprove || codingApprovedChats.Contains(session.Id))
			{
				return Task.FromResult(true);
			}
			return base.Dispatcher.Invoke(() =>
			{
				CodingApproval decision = CodingTools.ConfirmAction(this, title, detail);
				if (decision == CodingApproval.AllowChat)
				{
					codingApprovedChats.Add(session.Id);
				}
				return Task.FromResult(decision != CodingApproval.Deny);
			});
		};
		agent.WeatherLine = (ChatSession s) => base.Dispatcher.Invoke(() => WeatherLineFor(s));
		agent.LocationChanged += delegate
		{
			base.Dispatcher.InvokeAsync(ShowLocation);
		};
		agent.Reacted += delegate(string emoji)
		{
			base.Dispatcher.InvokeAsync(delegate
			{
				if (current == session && userViews.TryGetValue(turn.Id, out MessageView? view))
				{
					view.SetReaction(emoji, session.Speaker);
				}
			});
		};
		agent.AnswerStarted += delegate
		{
			SetAvatarState("thinking", turn.Id);
		};
		if (gestures != null)
		{
			// In her chats only what she visibly does picks a gesture; elsewhere the reply's sentences do.
			gestures.ActionsOnly = session.IsCompanion;
			gestures.PreferCues = session.IsCompanion;
			gestures.Picker = session.IsCompanion && !IsSelf(session.PersonaId) ? GesturePicker(session.Speaker, turn.User) : null;
			gestures.Reset();
			gestureSoundFiles.Clear();
		}
		agent.Token += delegate(string text, bool reasoning)
		{
			dirtyRender = true;
			if (reasoning)
			{
				gestures?.FeedReasoning(text);
			}
			else
			{
				gestures?.Feed(text);
				base.Dispatcher.InvokeAsync(delegate
				{
					if (busy && avatarState == "thinking")
					{
						spriteView?.SetState("talking");
					}
				});
			}
		};
		agent.Activity += delegate(string text)
		{
			dirtyRender = true;
			StatusText.Text = (text.StartsWith("Recalled memory") ? "Using saved memories…" : "Working…");
		};
		try
		{
			await agent.RunAsync(settings, session, turn, operation.Token);
			// Her thinking ran out mid-plan and the plan came out as the reply: write it again (once), quietly.
			leaked = session.IsCompanion && turn.Status == "complete" && !retryNote.StartsWith(AquilaLocal.Companion.ThinkingLeak.RedoNote, StringComparison.Ordinal) && AquilaLocal.Companion.ThinkingLeak.Looks(turn.Answer);
			if (leaked)
			{
				turn.Activity.Add("The reply showed " + session.PersonaName + "'s planning instead of what she says, so it's being written again.");
			}
			// Her reply came out slurred (words run together, stray symbols, other alphabets): write it again (once),
			// quietly, with gentle settings. A redo that is still garbled is kept, and only its clean part is re-read later.
			if (!leaked && session.IsCompanion && turn.Status == "complete" && retryNote.Length == 0 && AquilaLocal.Companion.Garble.Looks(turn.Answer, turn.User))
			{
				leaked = true;
				garbled = true;
				turn.Activity.Add(session.PersonaName + "'s reply came out garbled, so it's being written again with gentler settings.");
				NoteGarble(session.PersonaName + " (chat): redone. " + turn.Answer.Length + " chars, clean for " + AquilaLocal.Companion.Garble.CleanLength(turn.Answer, turn.User) + ": " + turn.Answer.Replace("\r", " ").Replace("\n", " ").Truncate(1500));
			}
			if (IsSelf(session.PersonaId) && turn.Answer.Length > 0)
			{
				// Your construct is never romantic with you: any pet name, kiss or heart that slipped through comes out.
				turn.Answer = Companion.Self.SelfGuard.Scrub(turn.Answer);
			}
			turn.AnsweredAt = DateTimeOffset.Now;
			MarkRead();
			RefreshChatRows();
			gestures?.Flush();
			SetAvatarState("idle");
			store.SaveChat(session);
			RenderLive(final: true);
			RefreshNotices(session, turn);
			if (replyViews.TryGetValue(turn.Id, out MessageView? finishedView))
			{
				AddReplyActions(finishedView, session, turn);
			}
			if (turn.Status == "complete")
			{
				if (!settings.Voice.Enabled && (DateTime.UtcNow - sendStarted >= TimeSpan.FromSeconds(4.0) || !base.IsActive))
				{
					UiSounds.Play(UiSound.Reply);
				}
				if (!leaked)
				{
					_ = SpeakThenPlaySoundsAsync(session, turn);
				}
			}
			if (session.IsCompanion && turn.Status == "complete" && !leaked)
			{
				RecordMood(session, turn, toldAbout);
			}
			if (session.IsCompanion && turn.Status == "complete" && !leaked && agent.CompanionRuntime != null && agent.CompanionTurn != null)
			{
				await CompleteCompanionTurnAsync(session, turn, agent.CompanionRuntime, agent.CompanionTurn);
			}
			if (!session.IsCompanion && settings.LearnMemories && turn.Status == "complete" && MemoryLearner.Eligible(turn.User))
			{
				// Learn in the background on the engine's second slot, so the chat stays usable and its
				// prompt cache is untouched. The next send waits for it only if it is still running.
				pendingLearning = LearnInBackgroundAsync(session, turn);
			}
			MetricsText.Text = turn.Metrics;
			RefreshContextMeter();
			StatusText.Text = "Ready";
			if (turn.Status == "limit")
			{
				Notice(turn.Activity.LastOrDefault() ?? "Response reached the token limit.");
			}
		}
		catch (OperationCanceledException)
		{
			AvatarInterrupted();
			turn.Status = "cancelled";
			turn.Activity.Add("Generation stopped. Partial output has been saved.");
			StatusText.Text = (engine.Ready ? "Stopped" : "Loading stopped");
		}
		catch (Exception ex4)
		{
			AvatarInterrupted();
			turn.Status = "error";
			turn.Activity.Add("Error: " + ex4.Message);
			Notice(ex4.Message);
			UiSounds.Play(UiSound.Notice);
			StatusText.Text = (engine.Ready ? "Ready · last reply failed" : "No model loaded");
		}
		finally
		{
			live?.SetGenerating(false);
			RenderLive(final: true);
			store.SaveChat(session);
			if (replyViews.TryGetValue(turn.Id, out MessageView? endedView))
			{
				AddReplyActions(endedView, session, turn);
			}
			if (session == current)
			{
				ShowOutfit();
			}
			activeTurn = null;
			live = null;
			liveSession = null;
			operation.Dispose();
			operation = null;
			SetBusy(value: false);
			RefreshUsage();
			ChatsList.Items.Refresh();
			Composer.Focus();
		}
		if (leaked && current == session && session.Turns.LastOrDefault() == turn)
		{
			await TryAgainAsync(session, turn, garbled ? AquilaLocal.Companion.Garble.RedoNote : AquilaLocal.Companion.ThinkingLeak.RedoNote);
			return;
		}
		await SendQueuedSpokenAsync();
		if (session.IsCompanion && session.PresentGuests.Count > 0)
		{
			await AfterGroupReplyAsync(session, turn);
		}
	}

	private void RenderLive(bool final)
	{
		if (live != null && activeTurn != null && (dirtyRender || final))
		{
			ShowReply(live, activeTurn, activeTurn.Status == "generating");
			RefreshUsage();
			dirtyRender = false;
			if (followBottom && (liveSession == null || current == liveSession))
			{
				ChatScroll.ScrollToEnd();
			}
		}
	}

	private void SetBusy(bool value)
	{
		busy = value;
		NewButton.IsEnabled = !value;
		// While she writes a reply you can still look at your other chats (sending waits until she's done).
		ChatsList.IsEnabled = !value || liveSession != null;
		SetupControls.IsEnabled = !value;
		VoiceReplayButton.IsEnabled = !value;
		PictureMomentButton.IsEnabled = !value && !drawingMoment;
		ShowAnswerForMe();
		ScenesButton.IsEnabled = !value;
		SetRailBusy(value);
		RefreshSpeakBubbles();
		if (inviteChip != null)
		{
			inviteChip.IsEnabled = !value;
		}
		RefreshContextControls();
		CommandManager.InvalidateRequerySuggested();
		AttachButton.IsEnabled = !value && !attaching;
		AttachmentChips.IsEnabled = !value;
		SendButton.Visibility = (value ? Visibility.Collapsed : Visibility.Visible);
		StopButton.Visibility = ((!value) ? Visibility.Collapsed : Visibility.Visible);
		StopButton.IsEnabled = value;
		UpdateSendEnabled();
		RefreshShell();
	}

	private void Stop_Click(object sender, RoutedEventArgs e)
	{
		operation?.Cancel();
		StopButton.IsEnabled = false;
		StatusText.Text = "Stopping…";
		UiSounds.Play(UiSound.Stop);
	}

	private void Composer_KeyDown(object sender, KeyEventArgs e)
	{
		if (e.Key == Key.Enter && Keyboard.Modifiers == ModifierKeys.None)
		{
			e.Handled = true;
			SendAsync();
		}
	}

	private void Chat_ScrollChanged(object sender, ScrollChangedEventArgs e)
	{
		if (e.ExtentHeightChange == 0.0)
		{
			followBottom = ChatScroll.ScrollableHeight - ChatScroll.VerticalOffset < 50.0;
		}
	}

	private async void Model_Click(object sender, RoutedEventArgs e)
	{
		if (ReadSettings())
		{
			OpenFileDialog openFileDialog = new OpenFileDialog
			{
				Filter = "GGUF models (*.gguf)|*.gguf",
				Title = "Choose a local language model"
			};
			string text = Path.Combine(AppContext.BaseDirectory, "models");
			if (Directory.Exists(text))
			{
				openFileDialog.InitialDirectory = text;
			}
			if (openFileDialog.ShowDialog(this) == true)
			{
				await SelectModelAsync(openFileDialog.FileName);
			}
		}
	}

	private async void Load_Click(object sender, RoutedEventArgs e)
	{
		await inferenceStartup;
		if (busy || !ReadSettings())
		{
			return;
		}
		operation = new CancellationTokenSource();
		SetBusy(value: true);
		NoticeBox.Visibility = Visibility.Collapsed;
		try
		{
			await engine.StartAsync(settings, operation.Token);
			StatusText.Text = "Ready";
			UiSounds.Play(UiSound.Ready);
		}
		catch (OperationCanceledException)
		{
			StatusText.Text = "Loading stopped";
		}
		catch (Exception ex2)
		{
			Notice(ex2.Message);
			UiSounds.Play(UiSound.Notice);
			StatusText.Text = "Could not load model";
		}
		finally
		{
			operation.Dispose();
			operation = null;
			SetBusy(value: false);
		}
	}

	private void Unload_Click(object sender, RoutedEventArgs e)
	{
		if (!busy)
		{
			engine.Stop();
			StatusText.Text = "Model unloaded";
		}
	}

	private void Workspace_Click(object sender, RoutedEventArgs e)
	{
		if (!ReadSettings())
		{
			return;
		}
		OpenFolderDialog openFolderDialog = new OpenFolderDialog
		{
			Title = "Choose a project folder for file search and reading",
			Multiselect = false
		};
		if (openFolderDialog.ShowDialog(this) != true)
		{
			return;
		}
		try
		{
			new WorkspaceTools(openFolderDialog.FolderName);
			settings.Workspace = openFolderDialog.FolderName;
			store.SaveSettings(settings);
			RefreshPaths();
		}
		catch (Exception ex)
		{
			Notice(ex.Message);
		}
	}

	private void ClearWorkspace_Click(object sender, RoutedEventArgs e)
	{
		if (ReadSettings())
		{
			settings.Workspace = "";
			store.SaveSettings(settings);
			RefreshPaths();
		}
	}



	private void Internet_Click(object sender, RoutedEventArgs e)
	{
		if (!busy && !attaching && ReadSettings())
		{
			InternetWindow internetWindow = new InternetWindow(settings, delegate
			{
				store.SaveSettings(settings);
			});
			internetWindow.Owner = this;
			internetWindow.ShowDialog();
		}
	}

	private void Import_Click(object sender, RoutedEventArgs e)
	{
		MoreMenu.IsOpen = false;
		if (busy || attaching)
		{
			Notice("Wait for the current reply to finish, then import.");
			return;
		}
		OpenFileDialog dialog = new OpenFileDialog
		{
			Title = "Choose chats to import",
			Filter = "Chats (*.json;*.jsonl;*.md;*.txt)|*.json;*.jsonl;*.md;*.txt|All files (*.*)|*.*",
			Multiselect = true
		};
		if (dialog.ShowDialog(this) != true)
		{
			return;
		}
		List<ImportedChat> found = new List<ImportedChat>();
		foreach (string file in dialog.FileNames)
		{
			try
			{
				found.AddRange(ChatImporter.Read(file));
			}
			catch (Exception ex) when (ex is InvalidDataException || ex is IOException || ex is UnauthorizedAccessException || ex is System.Text.Json.JsonException || ex is InvalidOperationException || ex is KeyNotFoundException)
			{
				AquilaDialog.Alert(this, "Couldn't import " + Path.GetFileName(file), ex.Message);
				return;
			}
		}
		List<AquilaLocal.Companion.PersonaEntry> personas = new List<AquilaLocal.Companion.PersonaEntry>();
		try
		{
			personas = companion.Registry.Load().Personas.Where((AquilaLocal.Companion.PersonaEntry p) => companion.IsSetUp(p.Id)).ToList();
		}
		catch (AquilaLocal.Companion.PersonaConfigException ex)
		{
			Notice("Companions couldn't be listed, so the chats will be imported as regular chats: " + ex.Message);
		}
		int messages = found.Sum((ImportedChat c) => c.Messages.Count);
		string summary = (found.Count == 1)
			? ("Found “" + found[0].Title.Truncate(80) + "” (" + found[0].Format + ", " + messages.ToString("N0") + " messages).")
			: ("Found " + found.Count.ToString("N0") + " conversations with " + messages.ToString("N0") + " messages in all. Each becomes its own chat.");
		ImportChatWindow ask = new ImportChatWindow(summary, personas) { Owner = this };
		if (ask.ShowDialog() != true)
		{
			return;
		}
		AquilaLocal.Companion.PersonaEntry? persona = ask.Persona;
		ChatSession? first = null;
		try
		{
			foreach (ImportedChat chat in found.AsEnumerable().Reverse())
			{
				ChatSession session = new ChatSession
				{
					Title = (chat.Title.Length > 0 ? chat.Title : "Imported chat").Truncate(80),
					Renamed = true,
					PersonaId = persona?.Id ?? "",
					PersonaName = persona?.Name ?? ""
				};
				foreach ((string user, string answer, DateTimeOffset? at) in ChatImporter.Pair(chat.Messages))
				{
					session.Turns.Add(new Turn
					{
						User = user,
						Answer = answer,
						Unprompted = user.Length == 0,
						Status = (answer.Length > 0) ? "complete" : "interrupted",
						Created = at ?? DateTimeOffset.Now
					});
				}
				if (session.Turns.Count == 0)
				{
					continue;
				}
				store.SaveChat(session);
				chats.Insert(0, session);
				first = session;
			}
		}
		catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
		{
			Notice("Importing stopped: " + ex.Message);
		}
		if (first != null)
		{
			ChatsList.SelectedItem = first;
			UiSounds.Play(UiSound.Ready);
		}
	}

	private void Export_Click(object sender, RoutedEventArgs e)
	{
		if (current == null || current.Turns.Count == 0)
		{
			Notice("Send a message before exporting this conversation.");
			return;
		}
		SaveFileDialog saveFileDialog = new SaveFileDialog
		{
			Filter = "Markdown (*.md)|*.md",
			FileName = "Aquila conversation.md"
		};
		if (saveFileDialog.ShowDialog(this) != true)
		{
			return;
		}
		StringBuilder stringBuilder = new StringBuilder("# " + current.Title + "\n\n");
		stringBuilder.AppendLine($"Cumulative tokens: {current.PromptTokens:N0} input + {current.CompletionTokens:N0} output = {current.TotalTokens:N0}" + (current.UsageIncomplete ? " (partial counts)" : "") + "\n");
		ContextCheckpoint compactedContext = current.CompactedContext;
		if (compactedContext != null)
		{
			StringBuilder stringBuilder2 = stringBuilder;
			StringBuilder stringBuilder3 = stringBuilder2;
			StringBuilder.AppendInterpolatedStringHandler handler = new StringBuilder.AppendInterpolatedStringHandler(98, 2, stringBuilder2);
			handler.AppendLiteral("## Context summary\n\n");
			handler.AppendFormatted(compactedContext.Summary);
			handler.AppendLiteral("\n\n_Summarizes ");
			handler.AppendFormatted(compactedContext.CoveredTurns);
			handler.AppendLiteral(" earlier turns for model input. Full original history follows._\n");
			stringBuilder3.AppendLine(ref handler);
		}
		foreach (Turn turn in current.Turns)
		{
			StringBuilder stringBuilder2 = stringBuilder;
			StringBuilder stringBuilder4 = stringBuilder2;
			StringBuilder.AppendInterpolatedStringHandler handler = new StringBuilder.AppendInterpolatedStringHandler(29, 4, stringBuilder2);
			handler.AppendLiteral("## You\n\n");
			handler.AppendFormatted(Attachments.VisibleText(turn));
			handler.AppendLiteral("\n\n## Aquila\n\n");
			handler.AppendFormatted(turn.Answer);
			handler.AppendLiteral("\n\n_");
			handler.AppendFormatted(turn.Status);
			handler.AppendLiteral(" · ");
			handler.AppendFormatted(turn.Metrics);
			handler.AppendLiteral("_\n");
			stringBuilder4.AppendLine(ref handler);
		}
		try
		{
			File.WriteAllText(saveFileDialog.FileName, stringBuilder.ToString());
			StatusText.Text = "Conversation exported";
		}
		catch (Exception ex)
		{
			Notice(ex.Message);
		}
	}

	private void Data_Click(object sender, RoutedEventArgs e)
	{
		Process.Start(new ProcessStartInfo("explorer.exe")
		{
			ArgumentList = { store.Root }
		});
	}

	private void Memories_Click(object sender, RoutedEventArgs e)
	{
		OpenMemories(null);
	}

	private void OpenMemories(string? selectId)
	{
		// Memories are saved one change at a time behind a lock, so they can be looked at (and edited) while someone replies.
		if (!busy && !ReadSettings())
		{
			return;
		}
		MemoryWindow memoryWindow = new MemoryWindow(memories, settings.Workspace, delegate(MemorySource source)
		{
			ChatSession chatSession = chats.FirstOrDefault((ChatSession c) => c.Id == source.ChatId);
			if (chatSession == null)
			{
				Notice("The source conversation is no longer available. The supporting quote is preserved in Memories.");
			}
			else
			{
				ChatsList.SelectedItem = chatSession;
				Notice("Memory source: “" + source.Quote + "”");
				int num = chatSession.Turns.FindIndex((Turn t) => t.Id == source.TurnId);
				if (num >= 0 && Messages.Children.Count > num * 2)
				{
					((FrameworkElement)Messages.Children[num * 2]).BringIntoView();
				}
			}
		});
		memoryWindow.Owner = this;
		if (selectId != null)
		{
			memoryWindow.Loaded += delegate
			{
				memoryWindow.Select(selectId);
			};
		}
		memoryWindow.ShowDialog();
	}

	/// <summary>The whole notice (the box shows at most 1,800 characters); the copy button copies all of it.</summary>
	private string noticeFull = "";

	private void CopyNotice_Click(object sender, RoutedEventArgs e)
	{
		try
		{
			Clipboard.SetText(noticeFull.Length > 0 ? noticeFull : NoticeText.Text);
			CopyNoticeButton.ToolTip = "Copied";
		}
		catch (System.Runtime.InteropServices.COMException)
		{
			CopyNoticeButton.ToolTip = "Couldn't copy; try again";
		}
	}

	private void Notice(string text)
	{
		noticeFull = text;
		CopyNoticeButton.ToolTip = "Copy this message";
		NoticeText.Text = text.Truncate(1800);
		NoticeBox.Visibility = Visibility.Visible;
	}

	private void Dismiss_Click(object sender, RoutedEventArgs e)
	{
		NoticeBox.Visibility = Visibility.Collapsed;
	}

	private async void Window_Closing(object? sender, CancelEventArgs e)
	{
		if (featuresClosing)
		{
			return;
		}
		if (busy || attaching || speech.Active)
		{
			e.Cancel = true;
			operation?.Cancel();
			speech.Stop();
			DispatcherTimer closer = new DispatcherTimer
			{
				Interval = TimeSpan.FromMilliseconds(150.0)
			};
			closer.Tick += delegate
			{
				if (!busy && !attaching && !speech.Active)
				{
					closer.Stop();
					Close();
				}
			};
			closer.Start();
		}
		else
		{
			e.Cancel = true;
			ReadSettings();
			featuresClosing = true;
			StopLiving();
			monitorCancellation.Cancel();
			renderTimer.Stop();
			using (CancellationTokenSource saveDeadline = new CancellationTokenSource(TimeSpan.FromSeconds(30.0)))
			{
				// So the next start doesn't re-read the whole chat before the first reply.
				await engine.SaveForNextStartAsync(saveDeadline.Token);
			}
			await StopPhoneAsync();
			await StopHelpersAsync();
			engine.Dispose();
			semantic.Dispose();
			companion.Dispose();
			DisposeListening();
			await speech.DisposeAsync();
			await avatar.DisposeAsync();
			if (avatarPopout != null)
			{
				AvatarPopoutWindow window = avatarPopout;
				avatarPopout = null;
				window.Close();
			}
			animationsWindow?.Close();
			gestures?.Dispose();
			base.Dispatcher.BeginInvoke(new Action(base.Close));
		}
	}

	private void CleanBackups_Click(object sender, RoutedEventArgs e)
	{
		// Find all .before-* files in AppContext.BaseDirectory (Aquila Local.exe.before-*)
		// and settings.json.before-* files in store.Root
		var exeBackups = Directory.GetFiles(AppContext.BaseDirectory, "Aquila Local.exe.before-*")
			.Select(f => new FileInfo(f))
			.OrderByDescending(f => f.CreationTime)
			.ToList();

		var settingsBackups = Directory.GetFiles(store.Root, "settings.json.before-*")
			.Select(f => new FileInfo(f))
			.OrderByDescending(f => f.CreationTime)
			.ToList();

		// Keep only the newest backup of each type
		var exeBackupToKeep = exeBackups.FirstOrDefault();
		var settingsBackupToKeep = settingsBackups.FirstOrDefault();

		var exeBackupsToDelete = exeBackups.Skip(1).ToList();
		var settingsBackupsToDelete = settingsBackups.Skip(1).ToList();

		int totalFilesToDelete = exeBackupsToDelete.Count + settingsBackupsToDelete.Count;
		long totalSizeToDelete = exeBackupsToDelete.Sum(f => f.Length) + settingsBackupsToDelete.Sum(f => f.Length);

		if (totalFilesToDelete == 0)
		{
			Notice("No old backups found to clean.");
			return;
		}

		// Format size for display
		string sizeString = FormatFileSize(totalSizeToDelete);

		string message = $"This will delete {totalFilesToDelete} backup files ({sizeString}) from your system.\\n\\n";
		message += "These are old .before-* backup files created when Aquila Local updated.\\n\\n";
		message += "Only the newest backup of each type will be kept.";

		if (AquilaDialog.Confirm(this, "Clean old backups?", message, "Clean", "Cancel"))
		{
			// Delete old backups
			foreach (var file in exeBackupsToDelete)
			{
				try
				{
					File.Delete(file.FullName);
				}
				catch (Exception ex)
				{
					Notice($"Could not delete {file.Name}: {ex.Message}");
				}
			}

			foreach (var file in settingsBackupsToDelete)
			{
				try
				{
					File.Delete(file.FullName);
				}
				catch (Exception ex)
				{
					Notice($"Could not delete {file.Name}: {ex.Message}");
				}
			}

			Notice($"Cleaned up {totalFilesToDelete} old backup files ({sizeString}).");
		}
	}

	private string FormatFileSize(long bytes)
	{
		string[] sizes = { "B", "KB", "MB", "GB" };
		double len = bytes;
		int order = 0;
		while (len >= 1024 && order < sizes.Length - 1)
		{
			order++;
			len = len / 1024;
		}
		return $"{len:0.##} {sizes[order]}";
	}
}
