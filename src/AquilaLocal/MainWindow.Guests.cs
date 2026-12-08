using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using AquilaLocal.Companion;
using AquilaLocal.Companion.Group;
using AquilaLocal.Companion.Living;
using AquilaLocal.Companion.Scenes;

namespace AquilaLocal;

/// <summary>
/// Group chats: invite other companions into a chat with one of yours. Each guest keeps their own personality,
/// memory and mood; they hear only what's said out loud from when they arrive. Your message goes to whoever you
/// pick, or whoever fits best, and one other person may react.
/// </summary>
public partial class MainWindow
{
	private RelationshipBook? relationshipBook;

	private Button? inviteChip;

	private ComboBox? replyFromBox;

	private bool fillingReplyFrom;

	/// <summary>How many reactions have followed your message so far (one at most).</summary>
	private int groupChain;

	private readonly Random groupRandom = new Random();

	private RelationshipBook Relationships
	{
		get
		{
			if (relationshipBook == null)
			{
				relationshipBook = new RelationshipBook(Path.Combine(companion.Registry.Root, "relationships.json"));
			}
			return relationshipBook;
		}
	}

	private string UserNameForCompanions()
	{
		try
		{
			string nick = companion.LoadAboutYou().Nickname.Trim();
			return nick.Length > 0 ? nick : "You";
		}
		catch (PersonaConfigException)
		{
			return "You";
		}
	}

	/// <summary>The Invite chip under her outfit, and the "who answers" list in the composer.</summary>
	private void InitializeGuests()
	{
		inviteChip = new Button
		{
			Style = Ui.Style("Btn.HeaderChip"),
			Margin = new Thickness(0, 6, 0, 0),
			HorizontalAlignment = HorizontalAlignment.Center,
			Visibility = Visibility.Collapsed,
			ToolTip = "Invite another companion into this chat"
		};
		StackPanel chip = new StackPanel { Orientation = Orientation.Horizontal };
		chip.Children.Add(new TextBlock { Text = "", FontFamily = Ui.FontIcon, FontSize = 12, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 6, 0) });
		chip.Children.Add(new TextBlock { Text = "Invite someone…", VerticalAlignment = VerticalAlignment.Center });
		inviteChip.Content = chip;
		inviteChip.Click += delegate { Run(() => InviteAsync(null)); };
		if (OutfitChip.Parent is Panel pane)
		{
			pane.Children.Insert(pane.Children.IndexOf(OutfitChip) + 1, inviteChip);
		}
		replyFromBox = new ComboBox
		{
			MinWidth = 130,
			Height = 30,
			Margin = new Thickness(8, 0, 0, 0),
			VerticalAlignment = VerticalAlignment.Center,
			Visibility = Visibility.Collapsed,
			ToolTip = "Who answers your next message"
		};
		replyFromBox.SelectionChanged += delegate
		{
			if (fillingReplyFrom || current == null)
			{
				return;
			}
			current.ReplyFrom = (replyFromBox.SelectedItem as ComboBoxItem)?.Tag as string ?? "";
			store.SaveChat(current);
		};
		if (PictureMomentButton.Parent is Panel tools)
		{
			tools.Children.Add(replyFromBox);
		}
	}

	/// <summary>Shows who's here for the open chat: their tiles under the avatar, the invite chip, and the answer picker.</summary>
	private void RefreshGuests()
	{
		bool companionChat = current != null && current.IsCompanion && current.PersonaId.Length > 0 && !current.IsCall;
		if (inviteChip != null)
		{
			inviteChip.Visibility = companionChat ? Visibility.Visible : Visibility.Collapsed;
			inviteChip.IsEnabled = !busy;
		}
		List<ChatGuest> present = companionChat ? current!.PresentGuests : new List<ChatGuest>();
		RoomPeople.Children.Clear();
		// Everyone the avatar isn't showing: her too, when a guest spoke last.
		string onAvatar = present.Count > 0 ? AvatarPersonaFor(current!) : "";
		if (present.Count > 0 && onAvatar != current!.PersonaId)
		{
			StackPanel hostTile = new StackPanel { Width = 88, Margin = new Thickness(6, 0, 6, 12) };
			hostTile.Children.Add(InviteWindow.Face(new InviteWindow.Party(current.PersonaId, current.PersonaName, GuestPicture(current.PersonaId)), 56));
			hostTile.Children.Add(new TextBlock { Text = current.PersonaName, FontSize = 13, Foreground = Ui.Brush("Text.Primary"), HorizontalAlignment = HorizontalAlignment.Center, TextAlignment = TextAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(0, 6, 0, 0) });
			RoomPeople.Children.Add(hostTile);
		}
		foreach (ChatGuest g in present.Where((ChatGuest g) => g.PersonaId != onAvatar))
		{
			RoomPeople.Children.Add(GuestTile(g));
		}
		if (present.Any((ChatGuest g) => g.PersonaId == onAvatar))
		{
			// The guest on the avatar can still be clicked: their options are under the avatar's name.
			ChatGuest shown = present.First((ChatGuest g) => g.PersonaId == onAvatar);
			RoomPeople.Children.Add(GuestTile(shown));
		}
		RoomSection.Visibility = present.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
		if (replyFromBox == null)
		{
			return;
		}
		fillingReplyFrom = true;
		replyFromBox.Items.Clear();
		if (present.Count > 0)
		{
			replyFromBox.Items.Add(new ComboBoxItem { Content = "Best fit answers", Tag = "" });
			replyFromBox.Items.Add(new ComboBoxItem { Content = "To " + current!.PersonaName, Tag = current.PersonaId });
			foreach (ChatGuest g in present)
			{
				replyFromBox.Items.Add(new ComboBoxItem { Content = "To " + g.Name, Tag = g.PersonaId });
			}
			string want = current.ReplyFrom;
			ComboBoxItem? chosen = replyFromBox.Items.OfType<ComboBoxItem>().FirstOrDefault((ComboBoxItem i) => (string)i.Tag == want);
			replyFromBox.SelectedItem = chosen ?? replyFromBox.Items[0];
		}
		replyFromBox.Visibility = present.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
		fillingReplyFrom = false;
		RefreshSpeakBubbles();
	}

	private UIElement GuestTile(ChatGuest g)
	{
		StackPanel tile = new StackPanel { Width = 88, Margin = new Thickness(6, 0, 6, 12), Cursor = System.Windows.Input.Cursors.Hand, Background = Brushes.Transparent, ToolTip = g.Name + (g.Waiting ? " (waiting to be spoken to)" : "") + ". Click for options." };
		tile.Children.Add(InviteWindow.Face(new InviteWindow.Party(g.PersonaId, g.Name, GuestPicture(g.PersonaId)), 56));
		tile.Children.Add(new TextBlock { Text = g.Name, FontSize = 13, Foreground = Ui.Brush("Text.Primary"), HorizontalAlignment = HorizontalAlignment.Center, TextAlignment = TextAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(0, 6, 0, 0) });
		ContextMenu menu = new ContextMenu();
		MenuItem edit = new MenuItem { Header = "What " + g.Name + " knows, and relationships…" };
		edit.Click += delegate { Run(() => InviteAsync(g)); };
		MenuItem talk = new MenuItem { Header = "Talk to " + g.Name };
		talk.Click += delegate
		{
			if (current != null)
			{
				current.ReplyFrom = g.PersonaId;
				store.SaveChat(current);
				RefreshGuests();
				Composer.Focus();
			}
		};
		MenuItem leave = new MenuItem { Header = "Ask " + g.Name + " to leave", ToolTip = g.Name + " says goodbye in character (a fond farewell, a sulk, storming out…), then leaves." };
		leave.Click += delegate { Run(() => AskToLeaveAsync(g)); };
		MenuItem remove = new MenuItem { Header = "Remove " + g.Name + " (no goodbye)", ToolTip = g.Name + " is simply gone from the chat; nobody's told they were asked to go." };
		remove.Click += delegate { GuestLeaves(g); };
		menu.Items.Add(talk);
		menu.Items.Add(edit);
		menu.Items.Add(new Separator());
		menu.Items.Add(leave);
		menu.Items.Add(remove);
		tile.ContextMenu = menu;
		tile.MouseLeftButtonUp += delegate
		{
			if (!busy)
			{
				menu.PlacementTarget = tile;
				menu.IsOpen = true;
			}
		};
		return tile;
	}

	private ImageSource? GuestPicture(string personaId)
	{
		try
		{
			return companion.ProfilePicture(personaId);
		}
		catch (Exception ex) when (ex is PersonaConfigException || ex is IOException || ex is UnauthorizedAccessException)
		{
			return null;
		}
	}

	private ImageSource? YourPicture()
	{
		try
		{
			return InviteWindow.PictureOf(companion.AboutYouPicture());
		}
		catch (PersonaConfigException)
		{
			return null;
		}
	}

	/// <summary>Invite someone new (guest = null), or change what a guest who's here knows.</summary>
	private async Task InviteAsync(ChatGuest? editing)
	{
		if (busy || current == null || !current.IsCompanion || current.PersonaId.Length == 0)
		{
			return;
		}
		ChatSession session = current;
		List<(string Id, string Name)> invitable = new List<(string, string)>();
		try
		{
			foreach (PersonaEntry p in companion.Registry.Load().Companions)
			{
				if (p.Id != session.PersonaId && !session.PresentGuests.Any((ChatGuest g) => g.PersonaId == p.Id) && companion.IsSetUp(p.Id) && IsLive(p.Id))
				{
					invitable.Add((p.Id, p.Name));
				}
			}
			Relationships.Reload();
		}
		catch (Exception ex) when (ex is PersonaConfigException || ex is IOException || ex is UnauthorizedAccessException)
		{
			Notice("Couldn't open the invite: " + ex.Message);
			return;
		}
		string userName = UserNameForCompanions();
		List<InviteWindow.Party> parties = new List<InviteWindow.Party>
		{
			new InviteWindow.Party(session.PersonaId, session.PersonaName, GuestPicture(session.PersonaId)),
			new InviteWindow.Party(RelationshipBook.UserId, userName == "You" ? "You" : userName + " (you)", YourPicture())
		};
		foreach (ChatGuest g in session.PresentGuests)
		{
			parties.Add(new InviteWindow.Party(g.PersonaId, g.Name, GuestPicture(g.PersonaId)));
		}
		InviteWindow window = new InviteWindow(companion, Relationships, invitable, parties, editing) { Owner = this };
		if (window.ShowDialog() != true || window.Result == null)
		{
			return;
		}
		ChatGuest guest = window.Result;
		if (editing != null)
		{
			store.SaveChat(session);
			RefreshGuests();
			return;
		}
		Turn arrival = new Turn
		{
			User = "",
			Unprompted = true,
			Arrival = true,
			Cue = guest.Presence,
			SpeakerId = guest.PersonaId,
			SpeakerName = guest.Name,
			Status = guest.SpeaksOnArrival ? "generating" : "complete",
			AnsweredAt = guest.SpeaksOnArrival ? null : DateTimeOffset.Now,
			ReadAt = DateTimeOffset.Now
		};
		guest.JoinedTurnId = arrival.Id;
		// Someone they arrived with before and left: they come back in, with what you wrote now.
		session.Guests.RemoveAll((ChatGuest g) => g.PersonaId == guest.PersonaId);
		session.Guests.Add(guest);
		session.Turns.Add(arrival);
		store.SaveChat(session);
		RefreshGuests();
		AddArrivalNote(arrival);
		if (guest.SpeaksOnArrival)
		{
			await GuestSpeakAsync(session, arrival, guest, arriving: true, mayStayQuiet: false);
		}
	}

	/// <summary>You ask them to go: they answer in character, as the moment calls for, and then they're gone.</summary>
	private async Task AskToLeaveAsync(ChatGuest g)
	{
		if (busy || current == null)
		{
			return;
		}
		ChatSession session = current;
		string userName = UserNameForCompanions();
		Turn goodbye = new Turn { User = "", Unprompted = true, SpeakerId = g.PersonaId, SpeakerName = g.Name, Status = "generating" };
		string cue = "[Your turn] " + userName + " has asked you to leave the conversation now. Write how " + g.Name + " takes it and goes, true to the moment and to how you feel about everyone here: a warm goodbye, a reluctant one, a sulk, storming out, hanging up or signing off, whatever fits. Speak only for yourself. End with " + g.Name + " gone.";
		await GuestSpeakAsync(session, goodbye, g, arriving: false, mayStayQuiet: false, cueOverride: cue);
		if (current == session && g.Present)
		{
			GuestLeaves(g);
		}
	}

	private void GuestLeaves(ChatGuest g)
	{
		if (busy || current == null)
		{
			return;
		}
		ChatSession session = current;
		g.Present = false;
		g.Waiting = false;
		if (session.ReplyFrom == g.PersonaId)
		{
			session.ReplyFrom = "";
		}
		Turn gone = new Turn
		{
			User = "",
			Unprompted = true,
			Departure = true,
			SpeakerId = g.PersonaId,
			SpeakerName = g.Name,
			Status = "complete",
			AnsweredAt = DateTimeOffset.Now,
			ReadAt = DateTimeOffset.Now
		};
		session.Turns.Add(gone);
		store.SaveChat(session);
		AddArrivalNote(gone);
		RefreshGuests();
		// On the way out they go over what happened while they were here and keep what matters.
		try
		{
			CompanionRuntime runtime = companion.Open(g.PersonaId);
			pendingCompanion = AfterPending(pendingCompanion, () => SummarizeCompanionAsync(session, gone, runtime, notesOnly: true, who: g.Name));
		}
		catch (PersonaConfigException ex)
		{
			Notice(g.Name + " couldn't go over what happened before leaving: " + ex.Message);
		}
	}

	/// <summary>Runs memory work after whatever memory work is already going, one at a time on the second slot.</summary>
	private static async Task AfterPending(Task? before, Func<Task> next)
	{
		if (before != null)
		{
			try
			{
				await before;
			}
			catch (Exception)
			{
				// Its own failure was already reported.
			}
		}
		await next();
	}

	/// <summary>"Kayla joined the chat" / "Kayla left", centred between the messages.</summary>
	private void AddArrivalNote(Turn turn)
	{
		string how = Presences.Short(turn.Cue);
		TextBlock note = Ui.Text(turn.SpeakerName + (turn.Departure ? " left" : " joined the chat" + (how.Length > 0 ? " (" + how + ")" : "")), "Type.Caption");
		note.HorizontalAlignment = HorizontalAlignment.Center;
		note.FontStyle = FontStyles.Italic;
		note.Margin = new Thickness(0, 10, 0, 10);
		Messages.Children.Add(note);
		followBottom = true;
		ChatScroll.ScrollToEnd();
	}

	/// <summary>The person who should answer your message: the one you picked, or whoever fits best ("" = her).</summary>
	private async Task<string> PickResponderAsync(ChatSession session, string text)
	{
		List<ChatGuest> present = session.PresentGuests;
		if (present.Count == 0)
		{
			return session.PersonaId;
		}
		string chosen = session.ReplyFrom;
		if (chosen == session.PersonaId || present.Any((ChatGuest g) => g.PersonaId == chosen))
		{
			return chosen;
		}
		try
		{
			string userName = UserNameForCompanions();
			List<RankedSpeaker> ranked = await Task.Run(() => RankSpeakers(session, RelationshipBook.UserId, userName, text, exclude: "", forFirst: true));
			return ranked.Count == 0 ? session.PersonaId : TurnScheduler.Pick(ranked, groupRandom).PersonaId;
		}
		catch (Exception ex) when (ex is PersonaConfigException || ex is IOException || ex is SceneException || ex is DriveStateUnavailableException || ex is InvalidOperationException)
		{
			return session.PersonaId;
		}
	}

	/// <summary>
	/// Ranks who'd speak next after a line, the same way scenes do: being named, how relevant it is to them, how
	/// strongly their drives push them, and who's had the floor. Guests still waiting are only in it if named.
	/// </summary>
	private List<RankedSpeaker> RankSpeakers(ChatSession session, string lastId, string lastName, string lastText, string exclude, bool forFirst)
	{
		List<SceneCandidate> candidates = new List<SceneCandidate>();
		List<(string Id, string Name)> everyone = new List<(string, string)> { (session.PersonaId, session.PersonaName) };
		foreach (ChatGuest g in session.PresentGuests)
		{
			bool named = System.Text.RegularExpressions.Regex.IsMatch(lastText, @"(?<![\p{L}])" + System.Text.RegularExpressions.Regex.Escape(g.Name) + @"(?![\p{L}])", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
			if (!g.Waiting || named)
			{
				everyone.Add((g.PersonaId, g.Name));
			}
		}
		foreach ((string id, string name) in everyone)
		{
			if (id == exclude)
			{
				continue;
			}
			CompanionRuntime runtime = companion.Open(id);
			Dictionary<string, DriveValue> drives = runtime.Store.ReadDrives(runtime.Config.Drives.Select((DriveSpec d) => d.Name));
			candidates.Add(new SceneCandidate(id, name, Array.Empty<string>(), companion.Interests(runtime), TurnScheduler.Urge(runtime.Config, drives)));
		}
		if (candidates.Count == 0)
		{
			return new List<RankedSpeaker>();
		}
		string userName = UserNameForCompanions();
		List<SceneEvent> recent = new List<SceneEvent>();
		long n = 0;
		foreach (Turn t in session.Turns.TakeLast(12))
		{
			foreach (GroupLine line in GroupTurns.Lines(t, session.PersonaId, session.PersonaName, userName))
			{
				if (line.Kind == GroupLine.Said)
				{
					recent.Add(new SceneEvent(++n, t.AnsweredAt ?? DateTimeOffset.Now, SceneEventKinds.Said, line.SpeakerId, line.SpeakerName, line.Text));
				}
			}
		}
		SceneEvent last = new SceneEvent(++n, DateTimeOffset.Now, SceneEventKinds.Said, lastId, lastName, lastText);
		float[]? vector = lastText.Trim().Length > 0 ? companion.Embed(ThoughtMarkup.Plain(lastText)) : null;
		return TurnScheduler.Rank(candidates, last, recent, vector, new TurnPolicy());
	}

	/// <summary>A guest answers your message (they were picked, or fit best).</summary>
	private async Task GuestAnswerAsync(ChatSession session, ChatGuest guest)
	{
		Turn turn = new Turn
		{
			User = string.IsNullOrWhiteSpace(Composer.Text) ? "(no words, just the attached files)" : AquilaLocal.Companion.EmojiShortcodes.ReplaceAll(Composer.Text.Trim()),
			Attachments = pendingAttachments.Where((Attachment a) => a.Kind != "image").ToList(),
			SpeakerId = guest.PersonaId,
			SpeakerName = guest.Name,
			Status = "generating",
			Spoken = pendingSpoken
		};
		pendingSpoken = false;
		if (!session.Renamed && session.Turns.All((Turn t) => t.Unprompted))
		{
			session.Title = ThoughtMarkup.Plain(turn.User).Replace('\n', ' ').Replace('\r', ' ').Truncate(42);
			ChatTitle.Text = session.Title;
		}
		session.Turns.Add(turn);
		Composer.Clear();
		pendingAttachments.Clear();
		RenderAttachmentChips();
		MessageView mine = new MessageView("You", animate: true);
		mine.SetTime(turn.Created);
		mine.Update(Attachments.VisibleText(turn), "", null, "", renderMarkdown: false);
		Messages.Children.Add(mine);
		userViews[turn.Id] = mine;
		UiSounds.Play(UiSound.Send);
		bool spoke = await GuestSpeakAsync(session, turn, guest, arriving: false, mayStayQuiet: false);
		if (spoke)
		{
			await AfterGroupReplyAsync(session, turn);
		}
	}

	/// <summary>
	/// Has a guest say their next line into the chat, from their own personality, mood and memories, knowing
	/// only what was said out loud since they arrived. Runs on the engine's second slot, so her own place in the
	/// conversation stays cached. Returns false if they stayed quiet or it failed.
	/// </summary>
	private bool avatarErrorLogged;

	/// <summary>Runs an avatar step; if it fails, the details go to errors.log once and the reply carries on.</summary>
	private void SafeAvatar(Action step)
	{
		try
		{
			step();
		}
		catch (Exception ex)
		{
			if (!avatarErrorLogged)
			{
				avatarErrorLogged = true;
				App.LogError(ex);
			}
		}
	}

	/// <summary>Starts a button's work; anything that goes wrong is shown and logged instead of vanishing.</summary>
	private async void Run(Func<Task> work)
	{
		try
		{
			await work();
		}
		catch (Exception ex)
		{
			string where = App.LogError(ex);
			Notice("Something went wrong: " + ex.Message + where);
			if (busy)
			{
				SetBusy(value: false);
			}
		}
	}

	private async Task<bool> GuestSpeakAsync(ChatSession session, Turn turn, ChatGuest guest, bool arriving, bool mayStayQuiet, string? cueOverride = null)
	{
		if (busy || !ReadSettings())
		{
			return false;
		}
		if (!companion.IsSetUp(guest.PersonaId))
		{
			Notice(guest.Name + " hasn't been set up yet, so they can't talk. Set them up in My Companions first.");
			session.Turns.Remove(turn);
			store.SaveChat(session);
			return false;
		}
		if (speech.Active || !settings.Voice.KeepLoaded)
		{
			speech.Stop();
		}
		InterruptLiving();
		followUpCts?.Cancel();
		if (pendingSpeechResume is { IsCompleted: false })
		{
			await pendingSpeechResume;
		}
		guest.Waiting = false;
		turn.Status = "generating";
		if (!session.Turns.Contains(turn))
		{
			Turn? before = session.Turns.LastOrDefault();
			if (before != null && replyViews.TryGetValue(before.Id, out MessageView? beforeView))
			{
				beforeView.RemoveAction(TryAgainTip);
				beforeView.RemoveAction(DeleteTip);
			}
			session.Turns.Add(turn);
		}
		store.SaveChat(session);
		live = new MessageView(guest.Name, animate: true, GuestPicture(guest.PersonaId));
		// The avatar shows them while they talk, with their own animations.
		RefreshAvatarIdentity();
		if (gestures != null)
		{
			gestures.ActionsOnly = true;
			gestures.PreferCues = true;
			gestures.Picker = GesturePicker(guest.Name, session.Turns.LastOrDefault((Turn t) => t.User.Length > 0)?.User ?? "");
			gestures.Reset();
			gestureSoundFiles.Clear();
		}
		SetAvatarState("thinking", turn.Id);
		ShowReply(live, turn, generating: true);
		if (current == session)
		{
			Messages.Children.Add(live);
			replyViews[turn.Id] = live;
		}
		activeTurn = turn;
		followBottom = true;
		// Like her own replies: you can look at your other chats while a guest is talking.
		liveSession = session;
		SetBusy(value: true);
		RefreshGuests();
		operation = new CancellationTokenSource();
		CancellationToken ct = operation.Token;
		StatusText.Text = guest.Name + " is thinking…";
		bool spoke = false;
		string userName = UserNameForCompanions();
		try
		{
			await engine.StartAsync(settings, ct);
			int contextLimit = Math.Min(settings.Context, engine.SlotContext ?? settings.Context);
			int replyLimit = Math.Clamp(contextLimit / 8, 384, 1536);
			// They think first, like the main companion does (shown in the reply's Thinking section).
			bool thinking = settings.Thinking;
			int thinkLimit = thinking ? 2600 : 0;
			CompanionRuntime runtime = companion.Open(guest.PersonaId);
			runtime.AboutUser = companion.AboutYouFor(guest.PersonaId);
			string gesturePrompt = GesturePromptFor(guest.PersonaId);
			runtime.Gestures = gesturePrompt;
			try
			{
				runtime.Soundboard = companion.SoundboardPrompt(settings.SoundboardEnabled);
			}
			catch (PersonaConfigException)
			{
				runtime.Soundboard = "";
			}
			// What they witnessed: from the turn they arrived on, plus what you just said to them.
			int from = Math.Max(0, session.Turns.FindIndex((Turn t) => t.Id == guest.JoinedTurnId));
			List<Turn> since = session.Turns.Skip(from).Where((Turn t) => t != turn && (t.Status == "complete" || t.Arrival || t.Departure)).ToList();
			List<GroupLine> lines = GroupTurns.Lines(since, session.PersonaId, session.PersonaName, userName);
			if (arriving)
			{
				lines.Add(new GroupLine(guest.PersonaId, guest.Name, guest.Presence, GroupLine.Arrived));
			}
			if (!turn.Unprompted && turn.User.Trim().Length > 0)
			{
				lines.Add(new GroupLine(RelationshipBook.UserId, userName, turn.User));
			}
			string recent = GroupChat.Transcript(lines.TakeLast(6), guest.PersonaId);
			bool spokeBefore = since.Any((Turn t) => t.SpeakerId == guest.PersonaId && t.Answer.Trim().Length > 0);
			DateTimeOffset now = DateTimeOffset.Now;
			PreparedTurn prepared = await Task.Run(() => runtime.Prepare(recent.Length > 0 ? recent : "[arriving]", new HashSet<string>(), spokeBefore, now), ct);
			List<(string Id, string Name)> others = new List<(string, string)> { (session.PersonaId, session.PersonaName), (RelationshipBook.UserId, userName) };
			others.AddRange(session.PresentGuests.Where((ChatGuest g) => g.PersonaId != guest.PersonaId).Select((ChatGuest g) => (g.PersonaId, g.Name)));
			string ties = "";
			try
			{
				Relationships.Reload();
				ties = Relationships.Render(guest.PersonaId, guest.Name, others);
			}
			catch (PersonaConfigException ex)
			{
				Notice(ex.Message);
			}
			string brief = GroupChat.GuestBrief(guest, session.PersonaName, userName, ties, session.Location);
			string meetupNote = (RealityNoteFor(guest.PersonaId) + "\n" + MeetupNoteFor(session, guest.PersonaId, turn)).Trim();
			string privatePart = brief + (meetupNote.Length > 0 ? "\n" + meetupNote : "") + "\n[Private to you, " + guest.Name + ". Nobody else here sees this.]\n[Now: " + DateTime.Now.ToString("dddd d MMMM yyyy, h:mm tt") + "]\n" + prepared.InnerState + (prepared.RecalledText.Length > 0 ? "\n\n" + prepared.RecalledText : "") + "\nThere are no tools here: just speak and act." + (gesturePrompt.Length > 0 ? "\n[Avatar: if you visibly do something that's on your animation list in this reply, put its <gesture>name</gesture> where you do it, in the reply itself.]" : "") + "\n[End private]";
			string cue = cueOverride ?? GroupChat.GuestCue(guest.Name, others.Select(((string Id, string Name) o) => o.Name), arriving, mayStayQuiet);
			int budgetChars = Math.Max(4000, (contextLimit - replyLimit - thinkLimit) * 3 - (prepared.SystemPrompt.Length + privatePart.Length + cue.Length) - 2000);
			List<string> rendered = lines.Select((GroupLine l) => GroupChat.Line(l, guest.PersonaId)).ToList();
			int first = rendered.Count;
			int used = 0;
			while (first > 0 && used + rendered[first - 1].Length + 1 <= budgetChars)
			{
				first--;
				used += rendered[first].Length + 1;
			}
			string transcript = (first > 0 ? "[Earlier parts are left out]\n" : "") + string.Join("\n", rendered.Skip(first));
			string user = (transcript.Trim().Length > 0 ? "[What's been said out loud since you arrived]\n" + transcript + "\n[End]\n\n" : "") + privatePart + "\n\n" + cue;
			JsonObject request = new JsonObject
			{
				["model"] = engine.Alias,
				["messages"] = new JsonArray
				{
					new JsonObject { ["role"] = "system", ["content"] = prepared.SystemPrompt },
					new JsonObject { ["role"] = "user", ["content"] = user }
				},
				["stream"] = true,
				["max_tokens"] = replyLimit + thinkLimit,
				["chat_template_kwargs"] = new JsonObject { ["enable_thinking"] = thinking },
				["id_slot"] = 1,
				["cache_prompt"] = true
			};
			ChatSampling.Apply(request, settings, engine.SupportsDry);
			ChatSampling.ApplyCompanion(request, runtime.Config.Repetition, engine.SupportsDry, contextLimit);
			StringBuilder content = new StringBuilder();
			using (HttpResponseMessage response = await engine.PostAsync("v1/chat/completions", request, stream: true, ct))
			using (StreamReader reader = new StreamReader(await response.Content.ReadAsStreamAsync(ct), Encoding.UTF8))
			{
				StatusText.Text = guest.Name + " is talking…";
				while (true)
				{
					string? line = await reader.ReadLineAsync(ct);
					if (line == null)
					{
						break;
					}
					if (!line.StartsWith("data:", StringComparison.Ordinal))
					{
						continue;
					}
					string data = line.Substring(5).Trim();
					if (data == "[DONE]")
					{
						break;
					}
					JsonNode? node = JsonNode.Parse(data);
					if (node?["error"] is JsonNode error)
					{
						throw new IOException("The model refused the request: " + error.ToJsonString());
					}
					JsonNode? delta = node?["choices"]?.AsArray().FirstOrDefault()?["delta"];
					string? thought = (delta?["reasoning_content"] ?? delta?["reasoning"])?.GetValue<string>();
					if (!string.IsNullOrEmpty(thought))
					{
						turn.Reasoning += thought;
						SafeAvatar(() => gestures?.FeedReasoning(thought));
						dirtyRender = true;
					}
					string? piece = delta?["content"]?.GetValue<string>();
					if (!string.IsNullOrEmpty(piece))
					{
						content.Append(piece);
						// The avatar is a nicety: a problem with their animations must never stop them talking.
						SafeAvatar(() =>
						{
							gestures?.Feed(piece);
							if (avatarState == "thinking")
							{
								SetAvatarState("talking", turn.Id);
							}
						});
						turn.Answer = ScenePrompt.CleanReply(content.ToString(), guest.Name);
						dirtyRender = true;
					}
				}
			}
			SafeAvatar(() => gestures?.Flush());
			MoodState? mood = MoodMarkup.Read(content.ToString(), DateTimeOffset.Now);
			string reply = ScenePrompt.CleanReply(content.ToString(), guest.Name);
			if (mayStayQuiet && GroupChat.IsQuiet(reply))
			{
				// They had nothing to add: nothing goes in the chat.
				session.Turns.Remove(turn);
				Messages.Children.Remove(live);
				replyViews.Remove(turn.Id);
				return false;
			}
			if (AquilaLocal.Companion.Garble.Looks(reply))
			{
				// Came out slurred partway: keep the clean part, so the room (and the next reply) doesn't build on it.
				NoteGarble(guest.Name + " (guest in " + session.PersonaName + "'s chat): cut to clean part. " + reply.Replace("\r", " ").Replace("\n", " ").Truncate(1500));
				reply = AquilaLocal.Companion.Garble.CleanPart(reply);
			}
			if (reply.Length == 0)
			{
				throw new IOException(guest.Name + " didn't say anything (the model returned an empty reply).");
			}
			turn.Answer = reply;
			turn.Status = "complete";
			turn.RepliedAt = DateTimeOffset.Now;
			turn.AnsweredAt = DateTimeOffset.Now;
			if (current == session && IsActive)
			{
				turn.ReadAt = DateTimeOffset.Now;
			}
			if (mood != null)
			{
				turn.Mood = mood.Word;
				turn.MoodStrength = mood.Strength;
				turn.MoodWhy = mood.Why;
				try
				{
					companion.Moods.Append(guest.PersonaId, mood);
				}
				catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is PersonaConfigException)
				{
				}
			}
			spoke = true;
			store.SaveChat(session);
			string context = "[In " + session.PersonaName + "'s chat with " + userName + "]\n" + GroupChat.Transcript(lines.TakeLast(6), guest.PersonaId);
			CompletedTurn done = await Task.Run(() => runtime.Complete(prepared, session.Id + ":with-" + session.PersonaId, turn.Id, context, reply, DateTimeOffset.Now), ct);
			// Their long-term memory grows on the same schedule as anyone's: quick notes every few messages, a fold when due.
			if (done.SummaryDue || done.NotesDue)
			{
				bool notesOnly = !done.SummaryDue;
				pendingCompanion = AfterPending(pendingCompanion, () => SummarizeCompanionAsync(session, turn, runtime, notesOnly, guest.Name));
			}
			StatusText.Text = "Ready";
			if (!settings.Voice.Enabled)
			{
				UiSounds.Play(UiSound.Reply);
			}
		}
		catch (OperationCanceledException)
		{
			turn.Status = "cancelled";
			StatusText.Text = "Stopped";
		}
		catch (Exception ex) when (ex is IOException || ex is HttpRequestException || ex is PersonaConfigException || ex is DriveStateUnavailableException || ex is InvalidOperationException || ex is System.Text.Json.JsonException)
		{
			turn.Status = "error";
			turn.Activity.Add("Error: " + ex.Message);
			Notice(guest.Name + " couldn't answer: " + ex.Message);
			StatusText.Text = "Ready · last reply failed";
		}
		catch (Exception ex)
		{
			// Anything unexpected: the reply ends as failed (never stuck on "talking"), and the details are kept so it can be fixed.
			turn.Status = "error";
			turn.Activity.Add("Error: " + ex.Message);
			string where = App.LogError(ex);
			Notice(guest.Name + " couldn't answer: " + ex.Message + where);
			StatusText.Text = "Ready · last reply failed";
		}
		finally
		{
			SafeAvatar(() => SetAvatarState("idle"));
			live?.SetGenerating(false);
			RenderLive(final: true);
			store.SaveChat(session);
			if (live != null && session.Turns.Contains(turn))
			{
				AddReplyActions(live, session, turn);
			}
			activeTurn = null;
			live = null;
			liveSession = null;
			operation?.Dispose();
			operation = null;
			SetBusy(value: false);
			RefreshGuests();
			RefreshUsage();
			ChatsList.Items.Refresh();
			Composer.Focus();
		}
		if (spoke)
		{
			await SpeakGuestAsync(session, turn, guest);
		}
		return spoke;
	}

	private async Task SpeakGuestAsync(ChatSession session, Turn turn, ChatGuest guest)
	{
		try
		{
			if (settings.Voice.Enabled && turn.Status == "complete")
			{
				await SpeakTurnAsync(session, turn, VoiceForPersona(guest.PersonaId));
			}
			await PlayCuedSoundsAsync(persona: true, turn.Answer);
		}
		catch (Exception ex) when (ex is IOException || ex is InvalidOperationException || ex is HttpRequestException)
		{
			Notice("Couldn't speak " + guest.Name + "'s reply: " + ex.Message);
		}
	}

	/// <summary>
	/// After someone answers you in a group chat, one other person may react, if they were named or it really
	/// concerns them (the same bar scenes use). Then it's your turn again.
	/// </summary>
	private async Task AfterGroupReplyAsync(ChatSession session, Turn answered)
	{
		if (groupChain > 0 || session != current || session.PresentGuests.Count == 0 || answered.Status != "complete" || featuresClosing)
		{
			return;
		}
		string speakerId = answered.ByGuest ? answered.SpeakerId : session.PersonaId;
		string speakerName = answered.ByGuest ? answered.SpeakerName : session.PersonaName;
		RankedSpeaker? top;
		try
		{
			top = await Task.Run(() => RankSpeakers(session, speakerId, speakerName, answered.Answer, exclude: speakerId, forFirst: false).FirstOrDefault());
		}
		catch (Exception ex) when (ex is PersonaConfigException || ex is IOException || ex is SceneException || ex is DriveStateUnavailableException || ex is InvalidOperationException)
		{
			return;
		}
		if (top == null || !TurnScheduler.ShouldContinue(top, 1, new TurnPolicy()) || busy)
		{
			return;
		}
		groupChain++;
		try
		{
			if (top.PersonaId == session.PersonaId)
			{
				await SendAsync("[" + speakerName + " just said that, out loud, with you there. React to it only as you naturally would; keep it short if it doesn't need much.]");
			}
			else
			{
				ChatGuest? guest = session.PresentGuests.FirstOrDefault((ChatGuest g) => g.PersonaId == top.PersonaId);
				if (guest != null)
				{
					Turn reaction = new Turn { User = "", Unprompted = true, SpeakerId = guest.PersonaId, SpeakerName = guest.Name, Status = "generating" };
					await GuestSpeakAsync(session, reaction, guest, arriving: false, mayStayQuiet: true);
				}
			}
		}
		finally
		{
			groupChain--;
		}
	}

	private const string DeleteTip = "Delete this reply (and your message before it, which goes back in the writing box)";

	/// <summary>
	/// Takes back the latest exchange, for testing: the newest reply and everything since your last message are
	/// removed (from the chat and from everyone's memory), and your message goes back in the writing box. If that
	/// reaches back to someone arriving, they're un-invited too.
	/// </summary>
	private void DeleteLatest(ChatSession session, Turn turn)
	{
		if (busy || current != session || session.Turns.LastOrDefault() != turn)
		{
			return;
		}
		List<Turn> gone = new List<Turn>();
		for (int i = session.Turns.Count - 1; i >= 0; i--)
		{
			Turn t = session.Turns[i];
			gone.Add(t);
			if ((!t.Unprompted && t.User.Trim().Length > 0) || t.Arrival)
			{
				break;
			}
		}
		foreach (Turn t in gone)
		{
			string who = t.ByGuest ? t.SpeakerId : session.PersonaId;
			if (t.Arrival || t.Departure || t.Answer.Trim().Length == 0 || who.Length == 0)
			{
				continue;
			}
			try
			{
				companion.Open(who).Store.WithdrawExchange(t.Id, "they deleted this reply", DateTimeOffset.Now);
			}
			catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is InvalidOperationException || ex is PersonaConfigException || ex is DriveStateUnavailableException || ex is Microsoft.Data.Sqlite.SqliteException)
			{
				Notice("The reply was deleted, but it couldn't be taken out of " + (t.ByGuest ? t.SpeakerName : session.PersonaName) + "'s memory: " + ex.Message);
			}
		}
		Turn? yours = gone.LastOrDefault((Turn t) => !t.Unprompted && t.User.Trim().Length > 0);
		foreach (Turn t in gone)
		{
			session.Turns.Remove(t);
			if (t.Arrival)
			{
				session.Guests.RemoveAll((ChatGuest g) => g.JoinedTurnId == t.Id);
			}
			if (t.Departure)
			{
				ChatGuest? back = session.Guests.LastOrDefault((ChatGuest g) => g.PersonaId == t.SpeakerId);
				if (back != null)
				{
					back.Present = true;
				}
			}
		}
		if (session.ReplyFrom.Length > 0 && session.ReplyFrom != session.PersonaId && !session.PresentGuests.Any((ChatGuest g) => g.PersonaId == session.ReplyFrom))
		{
			session.ReplyFrom = "";
		}
		store.SaveChat(session);
		RenderChat();
		if (yours != null)
		{
			string typed = Composer.Text.Trim();
			Composer.Text = yours.User + (typed.Length > 0 ? "\n" + typed : "");
			foreach (Attachment a in yours.Attachments.Where((Attachment a) => !a.FromProfile))
			{
				pendingAttachments.Add(a);
			}
			RenderAttachmentChips();
		}
		Composer.Focus();
	}

	private WrapPanel? speakBubbles;

	/// <summary>A round picture button: click and that person speaks next.</summary>
	internal static Button SpeakBubble(string name, ImageSource? picture, RoutedEventHandler click)
	{
		Button bubble = new Button
		{
			Style = Ui.Style("Btn.Ghost"),
			Padding = new Thickness(2),
			Margin = new Thickness(0, 0, 6, 0),
			MinHeight = 0,
			Content = InviteWindow.Face(new InviteWindow.Party("", name, picture), 34),
			ToolTip = name + " speaks next (after what you've typed, if anything)"
		};
		System.Windows.Automation.AutomationProperties.SetName(bubble, name + " speaks next");
		bubble.Click += click;
		return bubble;
	}

	/// <summary>Everyone in a group chat, as bubbles above Send.</summary>
	private void RefreshSpeakBubbles()
	{
		if (speakBubbles == null)
		{
			speakBubbles = new WrapPanel { HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 0, 4, 6) };
			if (AttachmentChips.Parent is Panel composerArea)
			{
				composerArea.Children.Insert(composerArea.Children.IndexOf(AttachmentChips) + 1, speakBubbles);
			}
		}
		speakBubbles.Children.Clear();
		ChatSession? session = current;
		if (session == null || !session.IsCompanion || session.PresentGuests.Count == 0)
		{
			speakBubbles.Visibility = Visibility.Collapsed;
			return;
		}
		speakBubbles.Visibility = Visibility.Visible;
		speakBubbles.Children.Add(new TextBlock { Text = "Next to speak:", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0), Foreground = Ui.Brush("Text.Secondary"), FontSize = 12 });
		speakBubbles.Children.Add(SpeakBubble(session.PersonaName, GuestPicture(session.PersonaId), delegate { Run(() => SpeakNextAsync(session, session.PersonaId)); }));
		foreach (ChatGuest g in session.PresentGuests)
		{
			ChatGuest guest = g;
			speakBubbles.Children.Add(SpeakBubble(guest.Name, GuestPicture(guest.PersonaId), delegate { Run(() => SpeakNextAsync(session, guest.PersonaId)); }));
		}
		foreach (UIElement child in speakBubbles.Children)
		{
			child.IsEnabled = !busy;
		}
	}

	/// <summary>
	/// A bubble was clicked. With something typed, it goes to that person; with nothing typed, they simply carry
	/// the conversation on with the others, and nobody else chimes in after.
	/// </summary>
	private async Task SpeakNextAsync(ChatSession session, string personaId)
	{
		if (busy || current != session)
		{
			return;
		}
		if (!Composer.IsEmpty || pendingAttachments.Count > 0)
		{
			string before = session.ReplyFrom;
			session.ReplyFrom = personaId;
			try
			{
				await SendAsync();
			}
			finally
			{
				session.ReplyFrom = before;
				store.SaveChat(session);
				RefreshGuests();
			}
			return;
		}
		groupChain++;
		try
		{
			if (personaId == session.PersonaId)
			{
				await SendAsync("[No message from " + UserNameForCompanions() + " this time: they're letting the conversation carry on. Carry it on naturally with the others here: answer what was just said, or pick it up with someone.]");
				return;
			}
			ChatGuest? guest = session.PresentGuests.FirstOrDefault((ChatGuest g) => g.PersonaId == personaId);
			if (guest != null)
			{
				Turn next = new Turn { User = "", Unprompted = true, SpeakerId = guest.PersonaId, SpeakerName = guest.Name, Status = "generating" };
				await GuestSpeakAsync(session, next, guest, arriving: false, mayStayQuiet: false);
			}
		}
		finally
		{
			groupChain--;
		}
	}
}
