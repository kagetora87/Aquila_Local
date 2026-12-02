using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using AquilaLocal.Companion;
using AquilaLocal.Companion.Group;
using AquilaLocal.Companion.Self;
using Microsoft.Win32;

namespace AquilaLocal;

/// <summary>
/// The Self Construct: your digital self. It has its own tab, lives alone in the inner universe (a reality of its
/// own), writes replies for you to edit ("Answer for me"), and each night, while you're away and the companions
/// are quiet, writes the journal of your day with them and updates what it understands about you.
/// </summary>
public partial class MainWindow
{
	private SelfJournal? selfJournal;

	private Button? answerForMeButton;

	private bool answeringForYou;

	private DateTimeOffset selfRetryAfter = DateTimeOffset.MinValue;

	private SelfJournal SelfJournal => selfJournal ??= new SelfJournal(Path.Combine(companion.LivingRoot, "self", "journal.json"));

	/// <summary>Whether the construct exists and is set up.</summary>
	private bool SelfExists
	{
		get
		{
			try
			{
				return companion != null && companion.Registry.Load().SelfEntry != null && companion.IsSetUp(SelfConstruct.Id);
			}
			catch (PersonaConfigException)
			{
				return false;
			}
		}
	}

	/// <summary>It exists and has manifested (isn't still building itself).</summary>
	private bool SelfReady => SelfExists && CurrentSelfBuild()?.Active != true;

	private static bool IsSelf(string personaId) => personaId == SelfConstruct.Id;

	private string SelfName()
	{
		try
		{
			return companion.Registry.LoadConfig(SelfConstruct.Id).Name;
		}
		catch (PersonaConfigException)
		{
			return "Self Construct";
		}
	}

	private string SelfSheet()
	{
		try
		{
			return companion.Registry.LoadConfig(SelfConstruct.Id).PersonalitySheet;
		}
		catch (PersonaConfigException)
		{
			return "";
		}
	}

	/// <summary>Its current understanding of you ("me") and of you with each companion (by id).</summary>
	private Dictionary<string, Companion.MemoryEntry> SelfUnderstanding()
	{
		Dictionary<string, Companion.MemoryEntry> known = new Dictionary<string, Companion.MemoryEntry>();
		try
		{
			foreach (Companion.MemoryEntry e in companion.Open(SelfConstruct.Id).Store.ActiveMemory().Where((Companion.MemoryEntry e) => e.Reason.StartsWith(SelfConstruct.UnderstandingReason, StringComparison.Ordinal)))
			{
				known[e.Reason.Substring(SelfConstruct.UnderstandingReason.Length)] = e;
			}
		}
		catch (Exception ex) when (ex is PersonaConfigException || ex is IOException || ex is InvalidOperationException || ex is Microsoft.Data.Sqlite.SqliteException)
		{
		}
		return known;
	}

	private List<(string Id, string Name)> CompanionNames()
	{
		try
		{
			return companion.Registry.Load().Companions.Select((PersonaEntry p) => (p.Id, p.Name)).ToList();
		}
		catch (PersonaConfigException)
		{
			return new List<(string, string)>();
		}
	}

	// ---------------- The tab ----------------

	private FrameworkElement SelfPage()
	{
		DockPanel page = Page("Self Construct", "Your digital self. It learns how you think from your chats, answers for you when you ask, keeps a journal of your days, and talks with you honestly in its inner universe.", null);
		if (SelfExists && CurrentSelfBuild() is SelfBuild { Active: true } building)
		{
			page.Children.Add(SelfBuildingPanel(building));
			return page;
		}
		if (!SelfExists)
		{
			StackPanel make = new StackPanel { HorizontalAlignment = HorizontalAlignment.Left, MaxWidth = 640 };
			TextBlock about = Ui.Text("You don't have a Self Construct yet. You make it the same way as a companion, in six steps, but describing yourself. It never thinks, dreams or meets the companions on its own, and it never flirts with you.", "Type.Body");
			about.TextWrapping = TextWrapping.Wrap;
			about.Margin = new Thickness(0, 0, 0, 16);
			make.Children.Add(about);
			make.Children.Add(Ui.Button(Ui.IconLabel("", "Create your Self Construct"), "Btn.Primary", delegate
			{
				if (!creatingSelf)
				{
					ResetDraft();
				}
				creatingSelf = true;
				ShowScreen(Screens.Create);
			}));
			page.Children.Add(make);
			return page;
		}
		string name = SelfName();
		StackPanel panel = new StackPanel { HorizontalAlignment = HorizontalAlignment.Left, MaxWidth = 720 };
		ImageSource? picture = companion.ProfilePicture(SelfConstruct.Id);
		if (picture != null)
		{
			panel.Children.Add(new Border { Width = 180, Height = 180, CornerRadius = new CornerRadius(90), Background = new ImageBrush(picture) { Stretch = Stretch.UniformToFill }, HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 0, 0, 16) });
		}
		panel.Children.Add(Ui.Text(name, "Type.Title"));
		SelfJournalEntry? last = null;
		try
		{
			SelfJournal.Reload();
			last = SelfJournal.Newest().FirstOrDefault();
		}
		catch (PersonaConfigException ex)
		{
			Notice(ex.Message);
		}
		TextBlock sub = Ui.Text(last != null ? "Last journal entry: " + DayWords(last.Day) + "." : "No journal entries yet. It writes the first one tonight, after 10 PM, while you're away.", "Type.Small");
		sub.Margin = new Thickness(0, 4, 0, 16);
		panel.Children.Add(sub);
		WrapPanel buttons = new WrapPanel();
		void Add(Button b)
		{
			b.Margin = new Thickness(0, 0, 8, 8);
			buttons.Children.Add(b);
		}
		Add(Ui.Button(Ui.IconLabel("", "Talk in the inner universe"), "Btn.Primary", delegate { EnterInnerUniverse(); }));
		Add(Ui.Button(Ui.IconLabel("", "Journal"), "Btn.Secondary", delegate { OpenSelfJournal(); }));
		Add(Ui.Button(Ui.IconLabel("", "What it understands about you"), "Btn.Secondary", delegate { OpenSelfUnderstanding(); }));
		Add(Ui.Button(Ui.IconLabel("", "Settings"), "Btn.Secondary", delegate
		{
			OpenCompanions(SelfConstruct.Id, null);
			RefreshPage();
		}));
		Button over = Ui.Button(Ui.IconLabel("\uE72C", "Start over…"), "Btn.Ghost", delegate { StartSelfOver(); });
		over.ToolTip = "Set this construct aside and make a new one. Nothing is deleted: its files are kept in a folder beside it.";
		Add(over);
		panel.Children.Add(buttons);
		TextBlock how = Ui.Text("In a chat with a companion, press the Answer for me button (the person icon next to the message box). It writes what you'd say into the box, and nothing is sent until you press Send.", "Type.Small");
		how.TextWrapping = TextWrapping.Wrap;
		how.Margin = new Thickness(0, 12, 0, 0);
		panel.Children.Add(how);
		page.Children.Add(new ScrollViewer { Content = panel, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
		return page;
	}

	private static string DayWords(string day) =>
		DateTime.TryParseExact(day, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out DateTime d) ? d.ToString("dddd, MMM d", CultureInfo.InvariantCulture) : day;

	/// <summary>Goes to the inner universe (pausing the companions, like any reality) and opens your chat with it.</summary>
	private void EnterInnerUniverse()
	{
		if (busy)
		{
			Notice("Wait for the reply to finish first.");
			return;
		}
		EnsureRealities();
		Reality? inner = Realities.All.FirstOrDefault((Reality r) => r.Inner);
		if (inner == null)
		{
			Notice("The inner universe isn't ready: set up your Self Construct in its settings first.");
			return;
		}
		ShowScreen(Screens.Chats);
		if (Realities.ActiveId != inner.Id)
		{
			SwitchReality(inner.Id, pickChat: false);
		}
		// Chats with a construct you set aside are archived; this one's are the others.
		ChatSession? chat = chats.Where((ChatSession c) => IsSelf(c.PersonaId) && !c.Archived && !c.IsCall).OrderByDescending((ChatSession c) => c.Updated).FirstOrDefault();
		if (chat != null)
		{
			ChatsList.SelectedItem = chat;
		}
		else
		{
			NewChat(SelfConstruct.Id, SelfName());
		}
	}

	/// <summary>Its nature and your latest journal entries, for its own chat with you.</summary>
	private string SelfNoteFor(ChatSession session)
	{
		if (!IsSelf(session.PersonaId))
		{
			return "";
		}
		string note = SelfPrompt.Nature(UserNameForCompanions());
		try
		{
			SelfJournal.Reload();
			List<SelfJournalEntry> recent = SelfJournal.Newest().Take(2).ToList();
			if (recent.Count > 0)
			{
				note += "\n[Your journal of " + UserNameForCompanions() + "'s latest days]\n" + string.Join("\n\n", recent.Select((SelfJournalEntry e) => DayWords(e.Day) + ": " + Squeeze(e.Text, 2500))) + "\n[End journal]";
			}
		}
		catch (PersonaConfigException)
		{
		}
		string reading = ReadingLine(SelfConstruct.Id);
		if (reading.Length > 0)
		{
			note += "\n" + reading;
		}
		return note;
	}

	// ---------------- Answer for me ----------------

	private void InitializeSelf()
	{
		if (PictureMomentButton.Parent is not Panel bar)
		{
			return;
		}
		answerForMeButton = new Button
		{
			Style = (Style)FindResource("Btn.Icon"),
			Width = 36,
			Height = 36,
			Margin = new Thickness(4, 0, 0, 0),
			Content = "",
			ToolTip = "Answer for me: your Self Construct writes what you'd say into the box. Nothing is sent until you press Send.",
			Visibility = Visibility.Collapsed
		};
		answerForMeButton.Click += delegate { Run(AnswerForMeAsync); };
		bar.Children.Insert(bar.Children.IndexOf(PictureMomentButton) + 1, answerForMeButton);
	}

	private void ShowAnswerForMe()
	{
		if (answerForMeButton == null)
		{
			return;
		}
		bool show = current != null && current.IsCompanion && current.PersonaId.Length > 0 && !IsSelf(current.PersonaId) && !current.IsCall && SelfReady;
		answerForMeButton.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
		answerForMeButton.IsEnabled = !busy && !answeringForYou;
	}

	private async Task AnswerForMeAsync()
	{
		ChatSession? session = current;
		if (session == null || !session.IsCompanion || busy || answeringForYou)
		{
			return;
		}
		StatusText.Text = SelfName() + " is writing your answer…";
		(string? reply, string problem) = await AnswerForYouAsync(session, Composer.Text.Trim());
		if (reply == null)
		{
			if (problem.Length > 0)
			{
				StatusText.Text = problem;
			}
			return;
		}
		if (current == session)
		{
			Composer.Text = reply;
			Composer.Focus();
			Composer.CaretPosition = Composer.Document.ContentEnd;
			StatusText.Text = "Your answer is in the box: edit it, then press Send.";
		}
	}

	/// <summary>What your Self Construct would say next in this chat (null with a reason when it couldn't). Used by the button and by the phone.</summary>
	private async Task<(string? Reply, string Problem)> AnswerForYouAsync(ChatSession session, string typed)
	{
		if (answeringForYou)
		{
			return (null, SelfName() + " is already writing an answer.");
		}
		if (!engine.Ready)
		{
			Notice("Load the chat model first (it starts when a chat opens), then try again.");
			return (null, "The chat model isn't loaded on the laptop yet.");
		}
		answeringForYou = true;
		ShowAnswerForMe();
		// Its words come from the second slot, so your chat's own memory stays warm; her thoughts wait.
		InterruptLiving();
		string userName = UserNameForCompanions();
		string herName = session.PersonaName + (session.PresentGuests.Count > 0 ? " (with " + string.Join(", ", session.PresentGuests.Select((ChatGuest g) => g.Name)) + ")" : "");
		Dictionary<string, Companion.MemoryEntry> known = SelfUnderstanding();
		string aboutMe = known.TryGetValue(SelfConstruct.Me, out Companion.MemoryEntry? me) ? me.Text : "";
		string withHer = known.TryGetValue(session.PersonaId, out Companion.MemoryEntry? her) ? her.Text : "";
		foreach (ChatGuest g in session.PresentGuests)
		{
			if (known.TryGetValue(g.PersonaId, out Companion.MemoryEntry? guest))
			{
				withHer += (withHer.Length > 0 ? "\n" : "") + userName + " and " + g.Name + ": " + guest.Text;
			}
		}
		string transcript = SelfPrompt.Transcript(LinesOf(session, null), SelfPrompt.AnswerTranscriptChars);
		try
		{
			using CancellationTokenSource cts = new CancellationTokenSource(TimeSpan.FromMinutes(3));
			string raw = await AskInnerLifeAsync(StoryOf.None, SelfPrompt.AnswerSystem(userName, herName, SelfSheet(), aboutMe, withHer), SelfPrompt.AnswerUser(userName, herName, transcript, typed), cts.Token, 700, 0.8);
			string? reply = SelfPrompt.ParseReply(raw);
			return reply == null ? (null, "Your Self Construct didn't come up with an answer. Try again.") : (reply, "");
		}
		catch (OperationCanceledException)
		{
			return (null, "Answer for me took too long and stopped.");
		}
		catch (Exception ex) when (ex is IOException || ex is HttpRequestException || ex is InvalidOperationException || ex is JsonException)
		{
			Notice("Answer for me didn't work: " + ex.Message);
			return (null, "Answer for me didn't work: " + ex.Message);
		}
		finally
		{
			answeringForYou = false;
			ShowAnswerForMe();
		}
	}

	/// <summary>A chat as lines (yours with your markup, hers without her private thoughts), optionally only one day.</summary>
	private List<SelfLine> LinesOf(ChatSession chat, string? day)
	{
		string userName = UserNameForCompanions();
		List<SelfLine> lines = new List<SelfLine>();
		foreach (Turn t in chat.Turns.Where((Turn t) => t.Status == "complete" || t.Answer.Length > 0))
		{
			if (day != null && SelfConstruct.Day(t.Created) != day)
			{
				continue;
			}
			if (!t.Unprompted && t.User.Trim().Length > 0 && !t.Arrival && !t.Departure)
			{
				lines.Add(new SelfLine(t.Created, userName, Attachments.VisibleText(t)));
			}
			if (t.Answer.Trim().Length > 0)
			{
				lines.Add(new SelfLine(t.AnsweredAt ?? t.Created, t.ByGuest ? t.SpeakerName : chat.PersonaName, ThoughtMarkup.StripThoughts(t.Answer)));
			}
		}
		return lines;
	}

	// ---------------- The nightly journal ----------------

	/// <summary>
	/// At night (10 PM to 8 AM), while you're away and nothing else is running, it writes the journal for a day you
	/// spent with companions: today, or a recent day it missed or that went on after it wrote. True if it ran.
	/// </summary>
	private async Task<bool> MaybeSelfJournalAsync(DateTimeOffset now, bool away)
	{
		int hour = now.LocalDateTime.Hour;
		if (!away || (hour < 22 && hour >= 8) || now < selfRetryAfter || livingRunning || LivingBusy || !engine.Ready || !SelfReady)
		{
			return false;
		}
		string? day = SelfDayDue(now);
		if (day == null)
		{
			return false;
		}
		livingRunning = true;
		livingCts = new CancellationTokenSource();
		try
		{
			SetLivingStatus(SelfName() + " is writing your journal for " + DayWords(day) + "…");
			await WriteSelfJournalAsync(day, livingCts.Token);
			SetLivingStatus(SelfName() + " wrote your journal for " + DayWords(day) + ".");
		}
		catch (OperationCanceledException)
		{
			SetLivingStatus("Your journal waits: you came back.");
		}
		catch (Exception ex) when (ex is IOException || ex is PersonaConfigException || ex is HttpRequestException || ex is UnauthorizedAccessException || ex is InvalidOperationException || ex is JsonException || ex is ArgumentException || ex is Microsoft.Data.Sqlite.SqliteException)
		{
			selfRetryAfter = DateTimeOffset.Now + TimeSpan.FromHours(1);
			LivingProblem("The Self Construct's journal: " + ex.Message);
		}
		finally
		{
			livingRunning = false;
			livingCts?.Dispose();
			livingCts = null;
		}
		return true;
	}

	/// <summary>The oldest of the last three days with companion chats that has no entry, or more chat after its entry.</summary>
	private string? SelfDayDue(DateTimeOffset now)
	{
		SelfJournal.Reload();
		for (int back = 2; back >= 0; back--)
		{
			string day = SelfConstruct.Day(now.AddDays(-back));
			List<Turn> turns = DayChats(day).SelectMany(((ChatSession Chat, List<SelfLine> Lines) x) => x.Chat.Turns).Where((Turn t) => SelfConstruct.Day(t.Created) == day).ToList();
			if (turns.Count == 0)
			{
				continue;
			}
			SelfJournalEntry? entry = SelfJournal.Get(day);
			if (entry == null || turns.Any((Turn t) => (t.AnsweredAt ?? t.Created) > entry.Written))
			{
				return day;
			}
		}
		return null;
	}

	/// <summary>Your chats with companions (not with the construct) that have something from that day.</summary>
	private List<(ChatSession Chat, List<SelfLine> Lines)> DayChats(string day) =>
		chats.Where((ChatSession c) => c.IsCompanion && c.PersonaId.Length > 0 && !IsSelf(c.PersonaId))
			.Select((ChatSession c) => (c, LinesOf(c, day)))
			.Where(((ChatSession Chat, List<SelfLine> Lines) x) => x.Lines.Count > 0)
			.ToList();

	private async Task WriteSelfJournalAsync(string day, CancellationToken ct)
	{
		string userName = UserNameForCompanions();
		List<(string Name, string Happened)> digests = new List<(string, string)>();
		foreach ((ChatSession chat, List<SelfLine> lines) in DayChats(day).OrderBy(((ChatSession Chat, List<SelfLine> Lines) x) => x.Lines[0].At))
		{
			List<string> parts = SelfPrompt.Chunks(lines, SelfPrompt.DigestChunkChars);
			List<string> happened = new List<string>();
			for (int i = 0; i < parts.Count; i++)
			{
				ct.ThrowIfCancellationRequested();
				string raw = await AskInnerLifeAsync(StoryOf.None, SelfPrompt.DigestSystem(userName), SelfPrompt.DigestUser(chat.PersonaName, DayWords(day), i + 1, parts.Count, parts[i]), ct, 2200, 0.6);
				string? text = SelfPrompt.ParseDigest(raw);
				if (text != null)
				{
					happened.Add(text);
				}
			}
			if (happened.Count > 0)
			{
				string guests = string.Join(", ", chat.Guests.Select((ChatGuest g) => g.Name).Distinct());
				digests.Add((chat.PersonaName + (guests.Length > 0 ? " (and " + guests + ")" : ""), string.Join("\n\n", happened)));
			}
		}
		if (digests.Count == 0)
		{
			throw new InvalidOperationException("nothing could be read from the day's chats.");
		}
		Dictionary<string, Companion.MemoryEntry> known = SelfUnderstanding();
		List<(string Id, string Name)> names = CompanionNames();
		List<(string About, string Text)> understood = known.Select((KeyValuePair<string, Companion.MemoryEntry> k) => (k.Key == SelfConstruct.Me ? SelfConstruct.Me : names.FirstOrDefault(((string Id, string Name) n) => n.Id == k.Key).Name ?? k.Key, k.Value.Text)).ToList();
		ct.ThrowIfCancellationRequested();
		string journalRaw = await AskInnerLifeAsync(StoryOf.None, SelfPrompt.JournalSystem(userName, SelfSheet()), SelfPrompt.JournalUser(userName, DayWords(day), digests, understood), ct, 4500, 0.75);
		SelfDay written = SelfPrompt.ParseJournal(journalRaw) ?? throw new InvalidOperationException("the journal entry came back unreadable.");
		DateTimeOffset now = DateTimeOffset.Now;
		SelfJournal.Reload();
		SelfJournal.Set(new SelfJournalEntry { Day = day, Text = written.Journal, With = digests.Select(((string Name, string Happened) d) => d.Name).ToList(), Written = now });
		SelfJournal.Save();
		// What it learned replaces what it knew, one understanding per companion and one of you.
		PersonaStore store = companion.Open(SelfConstruct.Id).Store;
		foreach (SelfLearned l in written.Learned)
		{
			string? about = SelfPrompt.AboutId(l.About, userName, names);
			if (about == null)
			{
				continue;
			}
			string text = (about == SelfConstruct.Me ? "How I think: " : "Me and " + names.First(((string Id, string Name) n) => n.Id == about).Name + ": ") + l.Text;
			string reason = SelfConstruct.ReasonFor(about);
			if (known.TryGetValue(about, out Companion.MemoryEntry? old))
			{
				store.Supersede(old.Id, text, MemoryAuthors.Persona, reason, now);
			}
			else
			{
				store.AddMemory(MemoryLayers.Feelings, text, MemoryAuthors.Persona, reason, now);
			}
		}
		companion.Forget(SelfConstruct.Id);
	}

	// ---------------- Windows ----------------

	private void OpenSelfJournal()
	{
		try
		{
			SelfJournal.Reload();
		}
		catch (PersonaConfigException ex)
		{
			Notice(ex.Message);
			return;
		}
		ListBox days = new ListBox { MinWidth = 200 };
		TextBox text = new TextBox { IsReadOnly = true, TextWrapping = TextWrapping.Wrap, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, BorderThickness = new Thickness(0), Background = Brushes.Transparent, Foreground = Ui.Brush("Text.Primary"), FontSize = 15, Margin = new Thickness(18, 0, 0, 0) };
		TextBlock status = new TextBlock { TextWrapping = TextWrapping.Wrap };
		Grid body = new Grid();
		body.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
		body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
		body.Children.Add(days);
		Grid.SetColumn(text, 1);
		body.Children.Add(text);
		void Fill(string? select)
		{
			days.Items.Clear();
			foreach (SelfJournalEntry e in SelfJournal.Newest())
			{
				days.Items.Add(new ListBoxItem { Content = DayWords(e.Day), Tag = e.Day });
			}
			days.SelectedItem = days.Items.OfType<ListBoxItem>().FirstOrDefault((ListBoxItem i) => (string)i.Tag == select) ?? days.Items.OfType<ListBoxItem>().FirstOrDefault();
			if (days.Items.Count == 0)
			{
				text.Text = "No entries yet. Each night after 10 PM, while you're away and the companions are quiet, it writes about your day with them. To try it now, press Write today's entry.";
			}
		}
		days.SelectionChanged += delegate
		{
			SelfJournalEntry? e = (days.SelectedItem as ListBoxItem)?.Tag is string d ? SelfJournal.Get(d) : null;
			if (e != null)
			{
				text.Text = DayWords(e.Day) + (e.With.Count > 0 ? "  ·  with " + string.Join(", ", e.With) : "") + "\n\n" + e.Text;
				text.ScrollToHome();
			}
		};
		AquilaWindow window = new AquilaWindow { Title = "Aquila · " + SelfName() + "'s journal", Width = 1000, Height = 820, MinWidth = 640, MinHeight = 420, Owner = this, WindowStartupLocation = WindowStartupLocation.CenterOwner, CloseOnEscape = true };
		Button writeNow = Ui.Button("Write today's entry", "Btn.Secondary", null);
		writeNow.Click += async delegate
		{
			if (!engine.Ready || busy || livingRunning)
			{
				status.Text = !engine.Ready ? "Load the chat model first (it starts when a chat opens)." : "Something else is running; try again in a moment.";
				return;
			}
			string today = SelfConstruct.Day(DateTimeOffset.Now);
			if (DayChats(today).Count == 0)
			{
				status.Text = "You haven't talked with any companion today yet.";
				return;
			}
			writeNow.IsEnabled = false;
			livingRunning = true;
			livingCts = new CancellationTokenSource();
			status.Text = "Writing today's entry… (this can take a few minutes)";
			try
			{
				await WriteSelfJournalAsync(today, livingCts.Token);
				status.Text = "Written.";
				Fill(today);
			}
			catch (OperationCanceledException)
			{
				status.Text = "Stopped.";
			}
			catch (Exception ex) when (ex is IOException || ex is PersonaConfigException || ex is HttpRequestException || ex is UnauthorizedAccessException || ex is InvalidOperationException || ex is JsonException || ex is ArgumentException || ex is Microsoft.Data.Sqlite.SqliteException)
			{
				status.Text = "It didn't work: " + ex.Message;
			}
			finally
			{
				livingRunning = false;
				livingCts?.Dispose();
				livingCts = null;
				writeNow.IsEnabled = true;
			}
		};
		Button save = Ui.Button("Save every day as text…", "Btn.Secondary", delegate
		{
			SaveFileDialog dialog = new SaveFileDialog { Filter = "Text file|*.txt", FileName = SelfName() + " journal.txt" };
			if (dialog.ShowDialog(window) == true)
			{
				try
				{
					File.WriteAllText(dialog.FileName, string.Join("\n\n\n", SelfJournal.All.OrderBy((SelfJournalEntry e) => e.Day, StringComparer.Ordinal).Select((SelfJournalEntry e) => DayWords(e.Day) + "\n\n" + e.Text)));
					status.Text = "Saved.";
				}
				catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
				{
					status.Text = "Couldn't save: " + ex.Message;
				}
			}
		});
		Button close = Ui.Button("Close", "Btn.Primary", delegate { window.Close(); });
		window.Content = Ui.DialogScaffold(SelfName() + "'s journal", "Your days with your companions, as your Self Construct saw them. Private and frank: it leaves nothing out.", body, status, writeNow, save, close);
		Fill(null);
		window.Show();
	}

	private void OpenSelfUnderstanding()
	{
		Dictionary<string, Companion.MemoryEntry> known = SelfUnderstanding();
		List<(string Id, string Name)> names = CompanionNames();
		StackPanel rows = new StackPanel();
		AquilaWindow window = new AquilaWindow { Title = "Aquila · What it understands about you", Width = 760, Height = 720, Owner = this, WindowStartupLocation = WindowStartupLocation.CenterOwner, CloseOnEscape = true };
		void Fill()
		{
			rows.Children.Clear();
			if (known.Count == 0)
			{
				TextBlock none = Ui.Text("Nothing yet. After its first journal entry it knows how you think and where you stand with each companion, and it keeps that up to date every night.", "Type.Body");
				none.TextWrapping = TextWrapping.Wrap;
				rows.Children.Add(none);
			}
			foreach (KeyValuePair<string, Companion.MemoryEntry> k in known.OrderBy((KeyValuePair<string, Companion.MemoryEntry> k) => k.Key == SelfConstruct.Me ? "" : k.Key).ToList())
			{
				string title = k.Key == SelfConstruct.Me ? "You" : "You and " + (names.FirstOrDefault(((string Id, string Name) n) => n.Id == k.Key).Name ?? k.Key);
				DockPanel head = new DockPanel { Margin = new Thickness(0, rows.Children.Count == 0 ? 0 : 18, 0, 4) };
				Button forget = Ui.Button("Forget", "Btn.Ghost", delegate
				{
					try
					{
						companion.Open(SelfConstruct.Id).Store.Supersede(k.Value.Id, "", MemoryAuthors.Operator, "you asked it to forget this", DateTimeOffset.Now);
						companion.Forget(SelfConstruct.Id);
						known.Remove(k.Key);
						Fill();
					}
					catch (Exception ex) when (ex is ArgumentException || ex is IOException || ex is Microsoft.Data.Sqlite.SqliteException || ex is PersonaConfigException)
					{
						Notice(ex.Message);
					}
				});
				DockPanel.SetDock(forget, Dock.Right);
				head.Children.Add(forget);
				head.Children.Add(Ui.Text(title + " · " + k.Value.At.ToLocalTime().ToString("MMM d", CultureInfo.InvariantCulture), "Type.Subtitle"));
				rows.Children.Add(head);
				TextBlock body = Ui.Text(k.Value.Text, "Type.Body");
				body.TextWrapping = TextWrapping.Wrap;
				rows.Children.Add(body);
			}
		}
		Fill();
		Button close = Ui.Button("Close", "Btn.Primary", delegate { window.Close(); });
		window.Content = Ui.DialogScaffold("What it understands about you", "Rewritten every night from your day. Forget one and it starts that understanding fresh.", new ScrollViewer { Content = rows, VerticalScrollBarVisibility = ScrollBarVisibility.Auto }, null, close);
		window.Show();
	}

	/// <summary>
	/// Sets the construct aside so a new one can be made: its folder, journal and build are renamed (never deleted),
	/// it leaves the registry, and its chats are archived.
	/// </summary>
	private void StartSelfOver()
	{
		if (busy || livingRunning)
		{
			Notice("Wait a moment: something is still running.");
			return;
		}
		if (!AquilaDialog.Confirm(this, "Start your Self Construct over?", "This one is set aside and you make a new one in six steps. Nothing is deleted: its files, journal and chats are kept (its chats are archived).", "Start over", "Keep it"))
		{
			return;
		}
		string stamp = DateTime.Now.ToString("yyyyMMdd-HHmm", CultureInfo.InvariantCulture);
		try
		{
			string folder = companion.Folder(SelfConstruct.Id);
			companion.Forget(SelfConstruct.Id);
			Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
			if (Realities.Active.Inner)
			{
				SwitchReality(Realities.Stories.First().Id);
			}
			companion.Registry.Unregister(SelfConstruct.Id);
			if (Directory.Exists(folder))
			{
				Directory.Move(folder, folder + "-set-aside-" + stamp);
			}
			foreach (string path in new[] { SelfJournal.Path, SelfBuildPath })
			{
				if (File.Exists(path))
				{
					File.Move(path, Path.Combine(Path.GetDirectoryName(path)!, Path.GetFileNameWithoutExtension(path) + "-set-aside-" + stamp + ".json"));
				}
			}
			selfJournal = null;
			selfBuild = null;
			selfBuildLoaded = false;
			foreach (ChatSession c in chats.Where((ChatSession c) => IsSelf(c.PersonaId)))
			{
				c.Archived = true;
				store.SaveChat(c);
			}
			EnsureRealities();
			ApplyChatFilter();
			RefreshChatRows();
			ShowAnswerForMe();
		}
		catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is PersonaConfigException)
		{
			Notice("Your Self Construct couldn't be set aside: " + ex.Message);
		}
		RefreshPage();
	}
}
