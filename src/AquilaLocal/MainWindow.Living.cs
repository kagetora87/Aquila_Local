using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Input;
using System.Windows.Threading;
using AquilaLocal.Companion;
using AquilaLocal.Companion.Living;

namespace AquilaLocal;

/// <summary>
/// Living mode: while you're away from Aquila, a persona has thoughts of her own on the chat model's idle second
/// slot (no extra model, nothing added to your chat), may look something up, and may message you first.
/// Every thought goes into her journal and her memory.
/// </summary>
public partial class MainWindow
{
	private DispatcherTimer? livingTimer;

	private DateTimeOffset lastActivity = DateTimeOffset.Now;

	private readonly DateTimeOffset livingStarted = DateTimeOffset.Now;

	private readonly Dictionary<string, DateTimeOffset?> lastThought = new Dictionary<string, DateTimeOffset?>();

	private readonly Dictionary<string, double> livingJitter = new Dictionary<string, double>();

	private CancellationTokenSource? livingCts;

	private bool livingRunning;

	private string lastLivingProblem = "";

	private InnerLifeJournal? journal;

	/// <summary>What living mode is doing now (shown in its window).</summary>
	private string livingStatus = "";

	/// <summary>Raised on the UI thread after a thought is written or the status changes.</summary>
	private event Action? LivingChanged;

	private InnerLifeJournal Journal => journal ??= new InnerLifeJournal(Path.Combine(store.Root, "living"));

	private void StartLiving()
	{
		PreviewKeyDown += delegate { lastActivity = DateTimeOffset.Now; };
		PreviewMouseDown += delegate { lastActivity = DateTimeOffset.Now; };
		PreviewMouseWheel += delegate { lastActivity = DateTimeOffset.Now; };
		livingTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(30) };
		livingTimer.Tick += async delegate { await LivingTickAsync(); };
		livingTimer.Start();
		ShowLivingButton();
	}

	private void StopLiving()
	{
		livingTimer?.Stop();
		livingCts?.Cancel();
	}

	/// <summary>You're using Aquila: any thought in progress stops, so the chat model is all yours.</summary>
	private void InterruptLiving()
	{
		lastActivity = DateTimeOffset.Now;
		livingCts?.Cancel();
	}

	private bool LivingBusy => busy || attaching || pendingSpeechResume is { IsCompleted: false } || pendingCompanion is { IsCompleted: false } || pendingLearning is { IsCompleted: false } || voiceMode == VoiceMode.Call;

	private void ShowLivingButton()
	{
		// The little badge next to her name: a green dot while Living mode is on.
		bool on = settings.Living.Enabled;
		LivingDot.Fill = Ui.Brush(on ? "On" : "Text.Disabled");
		LivingGlyph.Foreground = Ui.Brush(on ? "Accent" : "Text.Tertiary");
		LivingButton.ToolTip = on
			? "Living mode is on: your companions think, dream and keep a journal while you're away. Click to open it."
			: "Living mode is off. Click to open it and switch it on.";
	}

	/// <summary>The personas who live: the chosen ones, or every persona that's set up.</summary>
	private List<PersonaEntry> LivingPersonas()
	{
		List<PersonaEntry> all = (companion?.Registry?.Load()?.Personas ?? new List<PersonaEntry>()).Where((PersonaEntry p) => p != null && companion!.IsSetUp(p.Id)).ToList();
		List<string> chosen = settings?.Living?.PersonaIds ?? new List<string>();
		// Companions in a paused reality are frozen in time, unless you let that reality keep living.
		all = all.Where((PersonaEntry p) => IsAlive(p.Id) && WrittenAsAdult(p)).ToList();
		return chosen.Count == 0 ? all : all.Where((PersonaEntry p) => chosen.Contains(p.Id)).ToList();
	}

	/// <summary>Companions already told about (so the notice shows once a session).</summary>
	private readonly HashSet<string> youngSheetTold = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

	/// <summary>
	/// Whether their personality sheet keeps them an adult. One that calls them under 18 (whatever the age box says)
	/// doesn't live on their own, meet the others or write anything while you're away until it's fixed.
	/// </summary>
	private bool WrittenAsAdult(PersonaEntry p)
	{
		string? found;
		try
		{
			found = PersonaConfig.MinorAgeIn(companion!.Registry.LoadConfig(p.Id).PersonalitySheet);
		}
		catch (Exception ex) when (ex is PersonaConfigException || ex is IOException || ex is UnauthorizedAccessException)
		{
			return true;
		}
		if (found == null)
		{
			youngSheetTold.Remove(p.Id);
			return true;
		}
		if (youngSheetTold.Add(p.Id))
		{
			Notice(p.Name + "'s personality sheet says \u201C" + found + "\u201D. Companions are always adults, so " + p.Name + " is on hold (no life of their own, no talks with the others) until you change it to 18 or older in their settings.");
		}
		return false;
	}

	private DateTimeOffset? LastThoughtOf(string personaId)
	{
		if (!lastThought.TryGetValue(personaId, out DateTimeOffset? at))
		{
			at = Journal.Read(personaId).LastOrDefault()?.At;
			lastThought[personaId] = at;
		}
		return at;
	}

	private double JitterOf(string personaId)
	{
		if (!livingJitter.TryGetValue(personaId, out double j))
		{
			j = Random.Shared.NextDouble();
			livingJitter[personaId] = j;
		}
		return j;
	}

	private void SetLivingStatus(string text)
	{
		if (livingStatus != text)
		{
			livingStatus = text;
			LivingChanged?.Invoke();
		}
	}

	private async Task LivingTickAsync()
	{
		// The timer can tick before the window has finished starting up.
		if (featuresClosing || livingRunning || companion == null)
		{
			return;
		}
		// Your Self Construct's journal is its own thing: it's written at night whether or not Living mode is on.
		if (OwnedWindows.Count > 0)
		{
			lastActivity = DateTimeOffset.Now;
		}
		bool awayNow = DateTimeOffset.Now - lastActivity >= TimeSpan.FromMinutes(settings.Living.Policy().IdleMinutes);
		// Anyone with no relationship to you written down gets one from their own memories (a quick side question).
		try
		{
			using CancellationTokenSource tiesCts = new CancellationTokenSource(TimeSpan.FromMinutes(3));
			await FillMissingUserTiesAsync(tiesCts.Token);
		}
		catch (OperationCanceledException)
		{
		}
		// A companion you made from someone already in another one's story takes over that part of the story.
		try
		{
			using CancellationTokenSource bridgeCts = new CancellationTokenSource(TimeSpan.FromMinutes(4));
			await MaybeBridgeStoriesAsync(bridgeCts.Token);
		}
		catch (OperationCanceledException)
		{
		}
		// While your construct is still becoming you, it goes first and the companions wait.
		if (await MaybeBuildSelfAsync(DateTimeOffset.Now, awayNow) || await MaybeSelfJournalAsync(DateTimeOffset.Now, awayNow) || await MaybeSelfReadAsync(DateTimeOffset.Now, awayNow))
		{
			return;
		}
		if (!settings.Living.Enabled)
		{
			SetLivingStatus("Living mode is off.");
			return;
		}
		try
		{
			LivingPolicy policy = settings.Living.Policy();
			DateTimeOffset now = DateTimeOffset.Now;
			// A chat that's gone quiet: what it ended on is noted first, so everything after starts from there.
			if (await MaybeNoteEndingAsync(now))
			{
				return;
			}
			List<PersonaEntry> personas = LivingPersonas();
			if (personas.Count == 0)
			{
				SetLivingStatus("No persona is set up yet.");
				return;
			}
			bool night = LivingSchedule.IsNight(now.LocalDateTime.Hour, policy);
			// An open Aquila window (pictures, a scene, settings…) means you're here.
			if (OwnedWindows.Count > 0)
			{
				lastActivity = now;
			}
			bool away = now - lastActivity >= TimeSpan.FromMinutes(policy.IdleMinutes);
			// While you're chatting with one companion, the others go on living (thinking and dreaming on the
			// second slot between your messages); their dream pictures wait until you're away.
			string chattingWith = (current?.IsCompanion == true) ? current.PersonaId : "";
			if (!away)
			{
				personas = personas.Where((PersonaEntry p) => p.Id != chattingWith).ToList();
				if (personas.Count == 0)
				{
					SetLivingStatus("Waiting until you've been away " + policy.IdleMinutes + " minutes.");
					return;
				}
			}
			else if (!LivingBusy && engine.Ready && await PaintPendingDreamAsync())
			{
				return;
			}
			// By day, companions who know each other call, text and meet up while you're away.
			if (away && !night && !LivingBusy && engine.Ready && await MaybeMeetupAsync(personas.Where((PersonaEntry p) => !StillWithYou(p.Id, now)).ToList(), now))
			{
				return;
			}
			// Once a night, while she sleeps, she goes over the day; about once a week she grows a little from it.
			if (night && !LivingBusy && engine.Ready && await SleepWorkAsync(personas, now))
			{
				return;
			}
			// A memory tidy-up that's long overdue (the laptop was off at night) runs by day while you're away.
			if (away && !night && !LivingBusy && engine.Ready && await OverdueTidyAsync(personas, now))
			{
				return;
			}
			PersonaEntry next = personas.OrderBy((PersonaEntry p) => LivingSchedule.NextThought(LastThoughtOf(p.Id), livingStarted, policy, JitterOf(p.Id), night)).First();
			DateTimeOffset due = LivingSchedule.NextThought(LastThoughtOf(next.Id), livingStarted, policy, JitterOf(next.Id), night);
			// A dream that stayed with her comes first: once she's awake and allowed to, she tells you about it.
			if (settings.Living.MessageFirst && !night && LivingSchedule.WhyNotNow(now, now, lastActivity, policy, LivingBusy, engine.Ready) == null)
			{
				foreach (PersonaEntry p in personas)
				{
					if (shareRetryAfter.TryGetValue(p.Id, out DateTimeOffset retry) && now < retry)
					{
						continue;
					}
					ToTell? waiting = companion.ToTell.Load(p.Id, now);
					if (waiting != null && WhyNotTell(p.Id, now, policy) == null)
					{
						await ShareToTellAsync(p.Id, p.Name, waiting);
						return;
					}
					// Something you told her about is over by now and you haven't written: she asks how it went.
					FollowUp? ask = FollowUpToSend(p.Id, now);
					if (ask != null && WhyNotTell(p.Id, now, policy) == null)
					{
						await SendFollowUpAsync(p.Id, p.Name, ask);
						return;
					}
				}
			}
			// With you here, she only waits for a short pause (you reading or typing to someone else), not for you to leave.
			DateTimeOffset activity = away ? lastActivity : lastActivity - TimeSpan.FromMinutes(policy.IdleMinutes) + PauseWhileHere;
			string? why = LivingSchedule.WhyNotNow(now, due, activity, policy, LivingBusy, engine.Ready);
			if (why != null)
			{
				SetLivingStatus(next.Name + ": " + (away ? why : why.Replace("waiting until you've been away " + policy.IdleMinutes + " minutes", "waiting for a pause in your chat")) + ".");
				return;
			}
			// Feeling nostalgic: she now and then looks back through an album she's in, reacts and comments.
			if (await MaybeAlbumAsync(next.Id, next.Name, away, night, now))
			{
				return;
			}
			// Something new on the feed, or someone answered her there: she scrolls it, reacts and comments.
			if (await MaybeFeedAsync(next.Id, next.Name, away, night, now))
			{
				return;
			}
			// A picture from your chat together: now and then she decides whether to post it.
			if (await MaybeChatPostAsync(next.Id, next.Name, away, night, now))
			{
				return;
			}
			// Something you left her in the Playground: by day she now and then sits down and reads some of it.
			if (await MaybeReadAsync(next.Id, next.Name, away, night, now))
			{
				return;
			}
			// Her own day: by day she often goes and does something she wants; at night she now and then wakes and gets up.
			if ((!night || Random.Shared.NextDouble() < NightOutingShare) && await MaybeOutingAsync(next.Id, next.Name, away, night, now))
			{
				return;
			}
			// Without her own days, her free time now and then goes to a project of her own instead of a passing thought.
			if (!night && !settings.Living.OwnDays && await MaybeWorkOnProjectAsync(next.Id, next.Name, away, now))
			{
				return;
			}
			await LiveOnceAsync(next.Id, next.Name, paintLater: !away);
		}
		catch (Exception ex) when (ex is PersonaConfigException || ex is IOException || ex is UnauthorizedAccessException)
		{
			LivingProblem(ex.Message);
		}
	}

	/// <summary>With you in the app, how long a pause in your chat lets another companion think.</summary>
	private static readonly TimeSpan PauseWhileHere = TimeSpan.FromSeconds(40);

	/// <summary>Paints the oldest dream whose picture waited while you were busy (last two days). True if it painted one.</summary>
	private async Task<bool> PaintPendingDreamAsync()
	{
		if (!settings.Living.DrawDreams || livingRunning)
		{
			return false;
		}
		DateTimeOffset now = DateTimeOffset.Now;
		foreach (PersonaEntry p in LivingPersonas())
		{
			JournalEntry? waiting = Journal.Read(p.Id).FirstOrDefault((JournalEntry e) => e.PicturePending && e.Kind == ThoughtKinds.Dream && now - e.At < TimeSpan.FromDays(2));
			if (waiting == null)
			{
				continue;
			}
			livingRunning = true;
			livingCts = new CancellationTokenSource();
			try
			{
				SetLivingStatus(p.Name + "'s dream from " + waiting.At.ToLocalTime().ToString("h:mm tt") + " is being painted…");
				CompanionRuntime runtime = companion.Open(p.Id);
				InnerThought dream = new InnerThought(ThoughtKinds.Dream, waiting.Text, "", waiting.Urge, "", waiting.SheIsInIt, waiting.TheyAreInIt)
				{
					MoodWord = waiting.MoodWord,
					MoodWhy = waiting.MoodWhy
				};
				bool animate = settings.Video.AnimateDreams && PictureDrawer.Video.Check().Ready;
				waiting.Picture = await DrawDreamAsync(runtime, p.Id, p.Name, dream, animate, livingCts.Token);
				if (animate)
				{
					waiting.Video = await AnimateAsync(waiting.Picture, AquilaLocal.Companion.Pictures.VideoRequest.ClipPrompt("Slow, dreamlike motion: the scene gently drifts, shifts and flows, soft light changing", waiting.Text), livingCts.Token);
				}
				waiting.PicturePending = false;
				waiting.Note = waiting.Note.Replace(PaintLaterNote, "").Trim();
				Journal.Replace(waiting);
				SetLivingStatus(p.Name + "'s dream picture is ready.");
				LivingChanged?.Invoke();
			}
			catch (OperationCanceledException)
			{
				SetLivingStatus(p.Name + "'s dream picture waits: you came back.");
			}
			catch (Exception ex) when (ex is IOException || ex is PersonaConfigException || ex is HttpRequestException || ex is UnauthorizedAccessException || ex is InvalidOperationException || ex is DriveStateUnavailableException)
			{
				// Don't retry it forever: note it and move on.
				waiting.PicturePending = false;
				waiting.Note = (waiting.Note.Replace(PaintLaterNote, "") + " The dream picture didn't work: " + ex.Message.Truncate(300)).Trim();
				Journal.Replace(waiting);
				LivingProblem(ex.Message);
			}
			finally
			{
				PictureStatus(null);
				livingRunning = false;
				livingCts?.Dispose();
				livingCts = null;
			}
			return true;
		}
		return false;
	}

	private const string PaintLaterNote = "Its picture will be painted once you're away.";

	/// <summary>What every companion dreamt lately (last day and a half), newest first, so a new dream doesn't reuse them.</summary>
	private List<string> RecentDreamsOfAll(DateTimeOffset now)
	{
		List<JournalEntry> all = new List<JournalEntry>();
		foreach (PersonaEntry p in companion.Registry.Load().Companions)
		{
			try
			{
				all.AddRange(Journal.Read(p.Id).Where((JournalEntry e) => e.Kind == ThoughtKinds.Dream && now - e.At < TimeSpan.FromHours(36)));
			}
			catch (Exception ex) when (ex is IOException || ex is PersonaConfigException || ex is UnauthorizedAccessException)
			{
			}
		}
		return all.OrderByDescending((JournalEntry e) => e.At).Take(10).Select((JournalEntry e) => e.Text).ToList();
	}

	/// <summary>Words everyone's dreams and thoughts of the last day and a half keep coming back to.</summary>
	private List<string> WornWordsOfAll(DateTimeOffset now)
	{
		List<string> texts = new List<string>();
		List<string> names = new List<string> { UserNameForCompanions() };
		foreach (PersonaEntry p in companion.Registry.Load().Companions)
		{
			names.Add(p.Name);
			try
			{
				texts.AddRange(Journal.Read(p.Id).Where((JournalEntry e) => now - e.At < TimeSpan.FromHours(36)).Select((JournalEntry e) => e.Text));
			}
			catch (Exception ex) when (ex is IOException || ex is PersonaConfigException || ex is UnauthorizedAccessException)
			{
			}
		}
		// Only once there's enough to tell a habit from chance.
		return texts.Count < 8 ? new List<string>() : DreamThemes.WornWords(texts, names, Math.Max(3, texts.Count / 6));
	}

	/// <summary>When telling you about a dream failed, the next try waits a while.</summary>
	private readonly Dictionary<string, DateTimeOffset> shareRetryAfter = new Dictionary<string, DateTimeOffset>();

	/// <summary>Her latest chat with you (where her messages land), or null.</summary>
	private ChatSession? LatestChatWith(string personaId) =>
		chats.Where((ChatSession c) => c.PersonaId == personaId && !c.IsCall && c.Turns.Count > 0).OrderByDescending((ChatSession c) => c.Updated).FirstOrDefault();

	/// <summary>Why she can't message you now (the same rules as any message she sends first), or null.</summary>
	/// <summary>
	/// Whether they may message you first. Not a companion who doesn't know you (Relationships on their card says
	/// you're strangers) and whom you've never written to: a stranger doesn't text you out of nowhere. Once you've
	/// written to them yourself, they may answer and follow up like anyone.
	/// </summary>
	private bool MayReachOut(string personaId)
	{
		if (companion == null || !companion.StrangerToYouCheck(personaId))
		{
			return true;
		}
		return chats.Any((ChatSession c) => c.PersonaId == personaId && c.Turns.Any((Turn t) => !t.Unprompted && t.User.Trim().Length > 0));
	}

	private string? WhyNotTell(string personaId, DateTimeOffset now, LivingPolicy policy)
	{
		if (!IsLive(personaId))
		{
			// Her reality is living on while you're in another one: what she'd tell you waits until you're back there.
			return "her reality isn't the one you're in";
		}
		if (!MayReachOut(personaId))
		{
			return "they don't know you";
		}
		bool waiting = LatestChatWith(personaId)?.Turns.LastOrDefault()?.Unprompted == true;
		List<DateTimeOffset> earlier = Journal.Read(personaId).Where((JournalEntry e) => e.MessagedYou).Select((JournalEntry e) => e.At).ToList();
		return LivingSchedule.WhyNoMessage(now, now.LocalDateTime.Hour, 1.0, earlier, waiting, policy, GenderOf(personaId));
	}

	/// <summary>She messages you about the dream (or feeling) that stayed with her, then lets it go.</summary>
	private async Task ShareToTellAsync(string personaId, string name, ToTell waiting)
	{
		if (livingRunning)
		{
			return;
		}
		livingRunning = true;
		livingCts = new CancellationTokenSource();
		CancellationToken ct = livingCts.Token;
		DateTimeOffset now = DateTimeOffset.Now;
		try
		{
			if (!MayReachOut(personaId))
			{
				companion.ToTell.Clear(personaId);
				return;
			}
			SetLivingStatus(name + " is writing to you about " + (waiting.Kind == ThoughtKinds.Dream ? "her dream" : "something on her mind") + "…");
			CompanionRuntime runtime = companion.Open(personaId);
			TimeSpan since = now - runtime.Store.LastInteraction;
			InnerThought thought = new InnerThought(waiting.Kind, waiting.Text, "", 1.0, waiting.Idea);
			(ChatSession into, Turn turn) = await MessageFirstAsync(runtime, personaId, name, LatestChatWith(personaId), thought, since, ct, ToTellStore.Cue(waiting, now, since));
			companion.ToTell.Clear(personaId);
			Journal.Append(new JournalEntry
			{
				PersonaId = personaId,
				At = now,
				Kind = ThoughtKinds.Memory,
				Text = (waiting.Kind == ThoughtKinds.Dream ? "I finally told them about my dream from " : "I finally told them what's been on my mind since ") + waiting.At.ToLocalTime().ToString("ddd h:mm tt") + ".",
				Urge = 1.0,
				Message = turn.Answer,
				ChatId = into.Id
			});
			shareRetryAfter.Remove(personaId);
			lastLivingProblem = "";
			SetLivingStatus(name + " told you about " + (waiting.Kind == ThoughtKinds.Dream ? "her dream" : "what was on her mind") + " at " + now.ToString("h:mm tt") + ".");
			LivingChanged?.Invoke();
		}
		catch (OperationCanceledException)
		{
			SetLivingStatus(name + " was about to tell you something, but you came back. She'll bring it up.");
		}
		catch (Exception ex) when (ex is IOException || ex is PersonaConfigException || ex is HttpRequestException || ex is UnauthorizedAccessException || ex is InvalidOperationException || ex is JsonException || ex is DriveStateUnavailableException || ex is AppearanceCardUnavailableException || ex is ArgumentException)
		{
			shareRetryAfter[personaId] = now.AddMinutes(30);
			LivingProblem(ex.Message);
		}
		finally
		{
			livingRunning = false;
			livingCts?.Dispose();
			livingCts = null;
		}
	}

	private void LivingProblem(string message)
	{
		SetLivingStatus("Problem: " + message);
		if (message != lastLivingProblem)
		{
			lastLivingProblem = message;
			Notice("Living mode: " + message);
		}
	}

	/// <summary>One thought for one persona. Returns her journal entry, or null if it was stopped or failed (the reason is in the status).</summary>
	/// <param name="dream">True to dream now whatever the time (the "Have a dream now" button).</param>
	/// <param name="paintLater">You're in the app (with someone else): a dream's picture waits until you're away.</param>
	private async Task<JournalEntry?> LiveOnceAsync(string personaId, string name, bool dream = false, bool paintLater = false)
	{
		if (livingRunning)
		{
			return null;
		}
		livingRunning = true;
		livingCts = new CancellationTokenSource();
		CancellationToken ct = livingCts.Token;
		DateTimeOffset now = DateTimeOffset.Now;
		try
		{
			SetLivingStatus(name + " is thinking…");
			CompanionRuntime runtime = companion.Open(personaId);
			PersonaConfig config = runtime.Config;
			bool night = LivingSchedule.IsNight(now.LocalDateTime.Hour, settings.Living.Policy());
			// At night most thoughts are dreams, but now and then she lies awake thinking instead.
			bool asleep = dream || LivingSchedule.DreamsNow(night, Random.Shared.NextDouble());
			bool canLookUp = settings.Living.WebLookups && !night;

			Dictionary<string, DriveValue> drives = runtime.Store.ReadDrives(config.Drives.Select((DriveSpec d) => d.Name));
			foreach (DriveChange change in DriveEngine.Tick(config, drives, runtime.Store.LastTick, now))
			{
				drives[change.Drive] = drives[change.Drive] with { Value = change.New };
			}
			string top = DriveEngine.TopDrive(config, drives);
			if (!night)
			{
				// Her day is planned with her first waking thought, so it's ready when you write.
				await EnsureTodayAsync(personaId, ct);
			}
			List<JournalEntry> history = Journal.Read(personaId);
			DateTimeOffset lastTalk = runtime.Store.LastInteraction;
			MoodState? moodNow = companion.Moods.Current(personaId);
			string moodText = moodNow == null ? "" : moodNow.Word + ", " + MoodRules.Decayed(moodNow, now).ToString("0") + "/10" + (moodNow.Why.Length > 0 ? " (" + moodNow.Why + ")" : "") + MoodMarkup.StreakNote(moodNow.Word, companion.Moods.Streak(personaId));
			InnerLifeInput input = new InnerLifeInput(
				name,
				config.PersonalitySheet,
				runtime.Store.ReadSummary().CappedTo(config.Memory.SummaryTokenCap).Render(),
				ContextInjector.DriveBlock(config, drives, top),
				runtime.Store.RecentExchanges(8),
				history.TakeLast(6).Select((JournalEntry e) => e.Text).ToList(),
				LastLocation(personaId),
				now,
				now - lastTalk,
				companion.AboutYouFor(personaId),
				canLookUp,
				asleep,
				moodText,
				config.Gender,
				companion.YourLooksFor(personaId, config.ImageOfYou),
				asleep ? DreamThemes.Pick(Random.Shared, top, config.Drives.FirstOrDefault((DriveSpec d) => d.Name == top)?.Description ?? "") : "",
				asleep ? RecentDreamsOfAll(now) : null,
				WornWordsOfAll(now));

			// Her own sleeping mind picks what the dream grows from; now and then it's just an odd dream from the list.
			DreamSeed? seed = null;
			if (asleep && Random.Shared.NextDouble() >= DreamSeeds.OddDreamShare)
			{
				SetLivingStatus(name + " is drifting off…");
				string kind = Genders.Words(DreamSeeds.KindLine(Random.Shared, history.Where((JournalEntry e) => e.Kind == ThoughtKinds.Dream).Select((JournalEntry e) => e.Text)), config.Gender);
				seed = DreamSeeds.Parse(await AskInnerLifeAsync(new StoryOf(personaId, name), DreamSeeds.Prompt(name, config.Gender), InnerLifePrompt.WriterUser(input with { DreamTheme = "" }) + kind, ct));
				if (seed != null)
				{
					input = input with { DreamTheme = DreamSeeds.Line(Random.Shared, seed) };
				}
			}
			if (asleep)
			{
				SetLivingStatus(name + " is dreaming…");
			}
			else if (night)
			{
				SetLivingStatus(name + " is lying awake, thinking…");
			}
			string system = asleep ? InnerLifePrompt.DreamSystem(name, config.Gender) : InnerLifePrompt.WriterSystem(name, canLookUp, config.Gender);
			InnerThought thought = InnerLifePrompt.Parse(await AskInnerLifeAsync(new StoryOf(personaId, name), system, InnerLifePrompt.WriterUser(input), ct), name);
			JournalEntry entry = new JournalEntry { PersonaId = personaId, At = now };
			if (thought.LookUp.Length > 0 && canLookUp)
			{
				SetLivingStatus(name + " is looking up “" + thought.LookUp + "”…");
				(string found, string problem) = await LivingLookUpAsync(thought.LookUp, entry.Lookups, ct);
				if (found.Length > 0)
				{
					SetLivingStatus(name + " is reading about “" + thought.LookUp + "”…");
					InnerThought after = InnerLifePrompt.Parse(await AskInnerLifeAsync(new StoryOf(personaId, name), InnerLifePrompt.WriterSystem(name, canLookUp: false, config.Gender), InnerLifePrompt.AfterLookUpUser(input, thought, found), ct), name);
					thought = after with { LookUp = thought.LookUp, MoodWord = after.MoodWord.Length > 0 ? after.MoodWord : thought.MoodWord, MoodStrength = after.MoodWord.Length > 0 ? after.MoodStrength : thought.MoodStrength, MoodWhy = after.MoodWord.Length > 0 ? after.MoodWhy : thought.MoodWhy };
				}
				else
				{
					entry.Note = "The lookup didn't work: " + problem;
				}
			}
			if (asleep)
			{
				thought = thought with { Kind = ThoughtKinds.Dream, LookUp = "" };
			}
			if (seed != null)
			{
				entry.Note = (entry.Note + " Grew from: " + (seed.Source.Length > 0 ? seed.Source : seed.Theme) + (seed.Why.Length > 0 ? " (" + seed.Why.TrimEnd('.') + ")." : ".")).Trim();
			}
			else if (asleep)
			{
				entry.Note = (entry.Note + " An odd dream, from nowhere in particular.").Trim();
			}
			entry.Kind = thought.Kind;
			entry.Text = thought.Text;
			entry.Urge = thought.Urge;
			entry.MoodWord = thought.MoodWord;
			entry.MoodStrength = thought.MoodStrength;
			entry.MoodWhy = thought.MoodWhy;
			entry.SheIsInIt = thought.SheIsInIt;
			entry.TheyAreInIt = thought.TheyAreInIt;
			if (thought.Kind == ThoughtKinds.Dream && settings.Living.DrawDreams && paintLater)
			{
				entry.PicturePending = true;
				entry.Note = PaintLaterNote;
			}
			else if (thought.Kind == ThoughtKinds.Dream && settings.Living.DrawDreams)
			{
				try
				{
					bool animate = settings.Video.AnimateDreams && PictureDrawer.Video.Check().Ready;
					entry.Picture = await DrawDreamAsync(runtime, personaId, name, thought, animate, ct);
					if (animate)
					{
						SetLivingStatus(name + " is dreaming… bringing the dream to life (a few minutes).");
						entry.Video = await AnimateAsync(entry.Picture, AquilaLocal.Companion.Pictures.VideoRequest.ClipPrompt("Slow, dreamlike motion: the scene gently drifts, shifts and flows, soft light changing", thought.Text), ct);
					}
				}
				catch (Exception ex) when (ex is IOException || ex is PersonaConfigException || ex is HttpRequestException || ex is UnauthorizedAccessException || ex is InvalidOperationException)
				{
					entry.Note = ("The dream picture didn't work: " + ex.Message.Truncate(300)).Trim();
				}
				finally
				{
					PictureStatus(null);
				}
			}

			if (settings.Living.MessageFirst && IsLive(personaId) && MayReachOut(personaId))
			{
				ChatSession? chat = chats.Where((ChatSession c) => c.PersonaId == personaId && !c.IsCall && c.Turns.Count > 0).OrderByDescending((ChatSession c) => c.Updated).FirstOrDefault();
				bool waiting = chat?.Turns.LastOrDefault()?.Unprompted == true;
				List<DateTimeOffset> earlier = history.Where((JournalEntry e) => e.MessagedYou).Select((JournalEntry e) => e.At).ToList();
				string? whyNot = LivingSchedule.WhyNoMessage(now, now.LocalDateTime.Hour, thought.Urge, earlier, waiting, settings.Living.Policy(), config.Gender);
				if (whyNot == null)
				{
					SetLivingStatus(name + " is writing to you…");
					(ChatSession into, Turn turn) = await MessageFirstAsync(runtime, personaId, name, chat, thought, now - lastTalk, ct);
					entry.Message = turn.Answer;
					entry.ChatId = into.Id;
				}
				else if (thought.Urge >= 0.5)
				{
					entry.Note = (entry.Note + " She wanted to message you, but didn't: " + whyNot + ".").Trim();
				}
			}

			try
			{
				await AfterThoughtAsync(personaId, entry, thought, asleep);
			}
			catch (Exception ex) when (ex is IOException || ex is PersonaConfigException || ex is UnauthorizedAccessException)
			{
				entry.Note = (entry.Note + " Her mood or what she wants to tell you wasn't saved: " + ex.Message.Truncate(200)).Trim();
			}
			InnerLife.Remember(runtime.Memory, entry);
			Journal.Append(entry);
			lastThought[personaId] = now;
			ShowMood();
			livingJitter.Remove(personaId);
			lastLivingProblem = "";
			SetLivingStatus(name + " had a thought at " + now.ToString("h:mm tt") + ".");
			LivingChanged?.Invoke();
			return entry;
		}
		catch (OperationCanceledException)
		{
			SetLivingStatus(name + "'s thought was set aside because you came back.");
			return null;
		}
		catch (Exception ex) when (ex is IOException || ex is PersonaConfigException || ex is HttpRequestException || ex is UnauthorizedAccessException || ex is InvalidOperationException || ex is JsonException || ex is DriveStateUnavailableException || ex is AppearanceCardUnavailableException || ex is ArgumentException)
		{
			// Wait a full interval before trying again, so a problem isn't retried every 30 seconds.
			lastThought[personaId] = now;
			LivingProblem(ex.Message);
			return null;
		}
		finally
		{
			livingRunning = false;
			livingCts?.Dispose();
			livingCts = null;
		}
	}

	/// <summary>
	/// Paints her dream with the picture model chosen in Pictures (and her appearance and reference pictures when
	/// she's in it). The best model pauses the chat model, which is fine: she's dreaming because you're away.
	/// </summary>
	private async Task<string> DrawDreamAsync(CompanionRuntime runtime, string personaId, string name, InnerThought dream, bool forVideo, CancellationToken ct)
	{
		string model = settings.Pictures.Model;
		(bool ready, string problem) = PictureDrawer.Kit.Check(model);
		if (!ready)
		{
			throw new InvalidOperationException(problem);
		}
		SetLivingStatus(name + " is dreaming… painting the dream.");
		string? appearance = null;
		List<string> references = new List<string>();
		if (dream.SheIsInIt)
		{
			try
			{
				appearance = AppearanceCaption.For(name, runtime.Store.ReadAppearance());
			}
			catch (AppearanceCardUnavailableException)
			{
				appearance = CompanionHost.Looks(runtime);
			}
			if (settings.Pictures.UseReferences)
			{
				references = AquilaLocal.Companion.Pictures.PictureFiles.References(companion.Folder(personaId)).Take(AquilaLocal.Companion.Pictures.PictureCommand.MaxReferences).ToList();
			}
		}
		string her = Genders.IsMale(runtime.Config.Gender) ? "His" : "Her";
		string feeling = dream.MoodWord.Length > 0 ? " " + her + " feeling in it: " + dream.MoodWord + (dream.MoodWhy.Length > 0 ? " (" + dream.MoodWhy + ")" : "") + "." : "";
		AquilaLocal.Companion.Pictures.PictureRequest request = new AquilaLocal.Companion.Pictures.PictureRequest(
			her + " dream: " + dream.Text + feeling
			+ " Paint the dream's key moment as the dreamer saw it, true to what it shows and the feeling it carries (what " + Genders.Subject(runtime.Config.Gender) + " longs for or fears in it), dreamlike and a little impossible."
			+ (dream.TheyAreInIt ? " The person " + name + " talks with is in it." : " The person " + name + " talks with is not in it."),
			dream.SheIsInIt, "scene");
		(string Name, string Looks)? you = dream.TheyAreInIt ? YouAsSeenBy(personaId) : null;
		// Other companions she dreams about by name are painted as themselves.
		List<string> dreamt = new List<string>();
		try
		{
			foreach (AquilaLocal.Companion.PersonaEntry p in companion.Registry.Load().Companions)
			{
				if (p.Id != personaId && p.Name.Trim().Length > 1 && System.Text.RegularExpressions.Regex.IsMatch(dream.Text, @"(?<![\p{L}])" + System.Text.RegularExpressions.Regex.Escape(p.Name.Trim()) + @"(?![\p{L}])", System.Text.RegularExpressions.RegexOptions.IgnoreCase))
				{
					dreamt.Add(p.Id);
				}
			}
		}
		catch (Exception ex) when (ex is PersonaConfigException || ex is IOException || ex is UnauthorizedAccessException)
		{
		}
		string prompt = await WritePicturePromptAsync(request, "", dream.SheIsInIt ? name : null, appearance, references.Count > 0, "inside " + Genders.Possessive(runtime.Config.Gender) + " dream", ct, runtime.Config.Gender, model, you, PeopleFor(dreamt));
		return await DrawAsync(model, AquilaLocal.Companion.Pictures.PicturePrompt.WithReferences(prompt, references.Count), forVideo ? AquilaLocal.Companion.Pictures.VideoRequest.StillSize : request.Size(), references, name + " dream", ct);
	}

	/// <summary>
	/// One JSON answer from the chat model's second slot (the conversation's cache on slot 0 is untouched). The one
	/// door for everything that adds to a companion's story: with <paramref name="story"/> set, "what just happened"
	/// is attached after the task, so the answer starts from the latest moments wherever they happened.
	/// </summary>
	private async Task<string> AskInnerLifeAsync(StoryOf story, string system, string user, CancellationToken ct, int maxTokens = 700, double temperature = 0.95, IReadOnlyList<string>? images = null)
	{
		if (!string.IsNullOrEmpty(story.PersonaId))
		{
			user = StoryNow.Attach(user, StoryBlock(story.PersonaId, story.Name));
			// Everything they write keeps moving and in fresh words, not only their chat replies.
			system = system.TrimEnd() + "\n\n" + Momentum.ForWriting(RecentWriting(story.PersonaId), new[] { story.Name, UserNameForCompanions() });
		}
		// Pictures (data URLs) go with the text for a model that can see.
		JsonNode content = user;
		if (images is { Count: > 0 })
		{
			JsonArray parts = new JsonArray { new JsonObject { ["type"] = "text", ["text"] = user } };
			foreach (string url in images)
			{
				parts.Add(new JsonObject { ["type"] = "image_url", ["image_url"] = new JsonObject { ["url"] = url } });
			}
			content = parts;
		}
		JsonObject payload = new JsonObject
		{
			["model"] = engine.Alias,
			["id_slot"] = 1,
			["messages"] = new JsonArray
			{
				new JsonObject { ["role"] = "system", ["content"] = system },
				new JsonObject { ["role"] = "user", ["content"] = content }
			},
			["stream"] = false,
			["temperature"] = temperature,
			["top_p"] = 0.95,
			["max_tokens"] = maxTokens,
			["chat_template_kwargs"] = new JsonObject { ["enable_thinking"] = false },
			["response_format"] = new JsonObject { ["type"] = "json_object" }
		};
		using HttpResponseMessage response = await engine.PostAsync("v1/chat/completions", payload, stream: false, ct);
		JsonNode? node = JsonNode.Parse(await response.Content.ReadAsStringAsync(ct));
		return node?["choices"]?.AsArray().FirstOrDefault()?["message"]?["content"]?.GetValue<string>() ?? throw new IOException("The chat model returned no thought.");
	}

	/// <summary>
	/// The latest things she's written anywhere, oldest first: her chat replies and her journal (thoughts, dreams,
	/// outings, readings, messages), so words she's worn out in one place are caught in all of them.
	/// </summary>
	private List<string> RecentWriting(string personaId)
	{
		List<(DateTimeOffset At, string Text)> all = new List<(DateTimeOffset, string)>();
		try
		{
			all.AddRange(chats.Where((ChatSession c) => string.Equals(c.PersonaId, personaId, StringComparison.OrdinalIgnoreCase))
				.SelectMany((ChatSession c) => c.Turns.Where((Turn t) => t.Status == "complete" && !t.ByGuest && t.Answer.Length > 0))
				.OrderByDescending((Turn t) => t.AnsweredAt ?? t.Created).Take(Momentum.Window)
				.Select((Turn t) => (t.AnsweredAt ?? t.Created, t.Answer)));
			if (!IsSelf(personaId))
			{
				all.AddRange(Journal.Read(personaId).TakeLast(Momentum.Window).Select((JournalEntry e) => (e.At, (e.Text + " " + e.Message).Trim())));
			}
		}
		catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is PersonaConfigException || ex is System.Text.Json.JsonException)
		{
		}
		return all.Where(x => x.Text.Length > 0).OrderBy(x => x.At).TakeLast(Momentum.Window).Select(x => x.Text).ToList();
	}

	/// <summary>
	/// Her own lookup: with a Brave Search key, a web search and the top page; without one, Wikipedia. Every
	/// request is listed in her journal. Her switch in Living mode allows it, whatever the chat's Internet setting is.
	/// </summary>
	private async Task<(string Found, string Problem)> LivingLookUpAsync(string query, List<JournalLookup> lookups, CancellationToken ct)
	{
		Settings web = JsonSerializer.Deserialize<Settings>(JsonSerializer.Serialize(settings)) ?? throw new InvalidOperationException("Couldn't copy the settings.");
		web.WebMode = "Automatic";
		List<WebSource> sources = new List<WebSource>();
		string said = "";
		using WebAccess access = new WebAccess(web, sources, delegate(string text) { said = text; });
		if (settings.WebKeyProtected.Length > 0)
		{
			lookups.Add(new JournalLookup(JournalLookup.Search, query, ""));
			string answer = await access.ExecuteAsync("web_search", JsonSerializer.Serialize(new { query }), ct);
			if (sources.Count == 0)
			{
				return ("", answer.Truncate(200));
			}
			List<WebSource> results = sources.ToList();
			WebSource top = results[0];
			await access.ExecuteAsync("web_read", JsonSerializer.Serialize(new { url = top.Url }), ct);
			WebSource page = sources.First((WebSource s) => s.Url == top.Url);
			lookups.Add(new JournalLookup(JournalLookup.Read, top.Url, top.Title));
			string snippets = string.Join("\n", results.Select((WebSource s) => "- " + s.Title + ": " + s.Text.Truncate(300)));
			return ("Search results:\n" + snippets + "\n\nThe top page, " + page.Title + ":\n" + page.Text.Truncate(3500), "");
		}
		string url = "https://en.wikipedia.org/w/index.php?title=Special:Search&go=Go&search=" + Uri.EscapeDataString(query);
		lookups.Add(new JournalLookup(JournalLookup.Search, query + " (Wikipedia)", ""));
		string read = await access.ExecuteAsync("web_read", JsonSerializer.Serialize(new { url }), ct);
		if (sources.Count == 0)
		{
			return ("", (said.Length > 0 ? said : read).Truncate(200));
		}
		WebSource found = sources[0];
		lookups.Add(new JournalLookup(JournalLookup.Read, found.Url, found.Title));
		return (found.Title + ":\n" + found.Text.Truncate(4000), "");
	}

	/// <summary>
	/// She writes to you first, in her own chat voice (her full persona prompt and your recent chat, on the second
	/// slot), and the message lands in your latest chat with her with a sound.
	/// </summary>
	/// <param name="cue">What prompts her (by default: the thought she can't keep to herself).</param>
	private async Task<(ChatSession Chat, Turn Turn)> MessageFirstAsync(CompanionRuntime runtime, string personaId, string name, ChatSession? chat, InnerThought thought, TimeSpan sinceTheyWrote, CancellationToken ct, string? cue = null, string? turnContext = null)
	{
		runtime.AboutUser = companion.AboutYouFor(personaId);
		runtime.Gestures = GesturePromptFor(personaId);
		try
		{
			runtime.Soundboard = companion.SoundboardPrompt(settings.SoundboardEnabled);
		}
		catch (PersonaConfigException)
		{
			runtime.Soundboard = "";
		}
		(InjectedContext context, _, _) = runtime.Assemble();
		DateTimeOffset now = DateTimeOffset.Now;
		JsonArray messages = new JsonArray
		{
			new JsonObject { ["role"] = "system", ["content"] = context.SystemPrompt }
		};
		foreach (Turn t in chat?.Turns.Where((Turn t) => t.Status == "complete").TakeLast(8) ?? Enumerable.Empty<Turn>())
		{
			messages.Add(new JsonObject { ["role"] = "user", ["content"] = t.Unprompted ? t.Context : t.User });
			messages.Add(new JsonObject { ["role"] = "assistant", ["content"] = AquilaLocal.Companion.Garble.ForHistory(t.Answer, t.User) });
		}
		string moodLine = MoodMarkup.TurnLine(companion.Moods.Current(personaId), now, companion.Moods.Streak(personaId));
		// If her latest scene was somewhere else (a guest in another companion's chat), she carries on from there.
		string later = LaterSceneNote(personaId, name, chat);
		string commitments = CommitmentsLine(personaId);
		messages.Add(new JsonObject { ["role"] = "user", ["content"] = context.InnerState + "\n" + moodLine + (later.Length > 0 ? "\n" + later : "") + (commitments.Length > 0 ? "\n" + commitments : "") + "\n\n" + (cue ?? InnerLifePrompt.ReachOutCue(thought, now, sinceTheyWrote)) });
		JsonObject payload = new JsonObject
		{
			["model"] = engine.Alias,
			["id_slot"] = 1,
			["messages"] = messages,
			["stream"] = false,
			["temperature"] = 0.85,
			["max_tokens"] = 500,
			["chat_template_kwargs"] = new JsonObject { ["enable_thinking"] = false }
		};
		using HttpResponseMessage response = await engine.PostAsync("v1/chat/completions", payload, stream: false, ct);
		JsonNode? node = JsonNode.Parse(await response.Content.ReadAsStringAsync(ct));
		string written = node?["choices"]?.AsArray().FirstOrDefault()?["message"]?["content"]?.GetValue<string>() ?? "";
		MoodState? mood = MoodMarkup.Read(written, now);
		string? cued = GestureCues.Names(written).FirstOrDefault();
		string message = InnerLifePrompt.CleanMessage(MoodMarkup.Strip(written));
		ct.ThrowIfCancellationRequested();

		if (chat == null)
		{
			chat = new ChatSession { PersonaId = personaId, PersonaName = name, Title = "Chat with " + name, Location = LastLocation(personaId), Town = LastTown(personaId) };
			chats.Insert(0, chat);
		}
		Turn turn = new Turn
		{
			User = "",
			Context = turnContext ?? InnerLifePrompt.ReachOutContext(thought, now),
			Answer = message,
			Status = "complete",
			Unprompted = true,
			Created = now,
			AnsweredAt = now,
			Mood = mood?.Word ?? "",
			MoodStrength = mood?.Strength ?? 0,
			MoodWhy = mood?.Why ?? ""
		};
		chat.Turns.Add(turn);
		if (mood != null)
		{
			companion.Moods.Append(personaId, mood);
		}
		if (current?.PersonaId == personaId)
		{
			ClearDaydream();
			ShowMood();
		}
		store.SaveChat(chat);
		runtime.Memory.Add(chat.Id, turn.Id, now, "", message);
		if (chats.IndexOf(chat) > 0)
		{
			chats.Move(chats.IndexOf(chat), 0);
		}
		ChatsList.Items.Refresh();
		if (current == chat)
		{
			RenderChat();
		}
		else
		{
			Notice(name + " sent you a message. It's in “" + chat.Title.Truncate(60) + "”.");
		}
		UiSounds.Play(UiSound.Reply);
		gestureSoundFiles.Clear();
		if (cued != null && current?.PersonaId == personaId && spriteView != null)
		{
			string? gesture = GestureCues.Match(cued, spriteView.Animations.Where((SpriteAnimation a) => a.Kind == SpriteKind.Gesture).Select((SpriteAnimation a) => a.Name));
			if (gesture != null)
			{
				PlayGestureWithSound(gesture);
			}
		}
		_ = PlayCuedSoundsAsync(persona: true, message);
		return (chat, turn);
	}

	private void Living_Click(object sender, System.Windows.RoutedEventArgs e)
	{
		LivingWindow window = new LivingWindow(settings, companion, Journal, () => livingStatus, delegate
		{
			store.SaveSettings(settings);
			lastThought.Clear();
			ShowLivingButton();
		}, async delegate(string personaId, string name, bool dream)
		{
			if (LivingBusy || !engine.Ready)
			{
				throw new InvalidOperationException(engine.Ready ? "Wait until the current reply finishes." : "The chat model isn't loaded yet.");
			}
			return await LiveOnceAsync(personaId, name, dream);
		}, PictureDrawer.Video.Check().Ready)
		{
			Owner = this
		};
		void Changed() => window.Refresh();
		LivingChanged += Changed;
		try
		{
			window.ShowDialog();
		}
		finally
		{
			LivingChanged -= Changed;
		}
	}
}
