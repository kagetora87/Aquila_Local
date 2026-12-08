using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Threading;
using AquilaLocal.Companion;
using AquilaLocal.Companion.Living;

namespace AquilaLocal;

/// <summary>
/// Promises and follow-ups: when you tell her something's coming up, she notes it with a time (on the chat
/// model's second slot, after her reply), and once it's past she asks how it went: in your next chat, or with
/// Living mode, in a message of her own.
/// </summary>
public partial class MainWindow
{
	private FollowUpStore FollowUpStore => new FollowUpStore(companion.LivingRoot);

	/// <summary>Follow-ups put in front of her for the reply being written, marked asked once it's done.</summary>
	private readonly Dictionary<string, List<string>> followUpsOffered = new Dictionary<string, List<string>>();

	/// <summary>Runs after the turn's other background work, so the second slot isn't asked twice at once.</summary>
	private Task NoteFollowUpsAfter(Task? before, ChatSession session, string user, string reply)
	{
		if (!FollowUps.MayHold(user, reply))
		{
			return before ?? Task.CompletedTask;
		}
		string personaId = session.PersonaId;
		string name = session.PersonaName;
		string chatId = session.Id;
		return ChainAsync(before, () => NoteFollowUpsAsync(personaId, name, chatId, user, reply));
	}

	private static async Task ChainAsync(Task? before, Func<Task> next)
	{
		if (before != null)
		{
			try
			{
				await before;
			}
			catch (Exception)
			{
				// The earlier step reports its own problems.
			}
		}
		await next();
	}

	private async Task NoteFollowUpsAsync(string personaId, string name, string chatId, string user, string reply)
	{
		if (!engine.Ready)
		{
			return;
		}
		try
		{
			DateTimeOffset now = DateTimeOffset.Now;
			FollowUpStore store = FollowUpStore;
			List<FollowUp> open = store.Open(personaId, now);
			string answer = await AskInnerLifeAsync(new StoryOf(personaId, name), FollowUps.Prompt(name, GenderOf(personaId)), FollowUps.User(user, reply, name, now, open), monitorCancellation.Token, maxTokens: 400, temperature: 0.3);
			List<FollowUp> found = FollowUps.Parse(answer, now, chatId, open);
			if (found.Count > 0)
			{
				store.Add(personaId, found);
			}
		}
		catch (OperationCanceledException)
		{
		}
		catch (Exception ex) when (ex is IOException || ex is PersonaConfigException || ex is HttpRequestException || ex is UnauthorizedAccessException || ex is InvalidOperationException || ex is JsonException)
		{
			// Only a nicety: a missed follow-up isn't worth interrupting you for.
			try
			{
				File.AppendAllText(Path.Combine(store.Root, "errors.log"), DateTimeOffset.Now.ToString("u") + " Follow-ups for " + name + ": " + ex.Message + Environment.NewLine);
			}
			catch (Exception)
			{
			}
		}
	}

	/// <summary>The line on your next message when something you told her about is past, or "".</summary>
	private string FollowUpLines(string personaId)
	{
		try
		{
			DateTimeOffset now = DateTimeOffset.Now;
			List<FollowUp> due = FollowUps.Due(FollowUpStore.Load(personaId), now).Take(2).ToList();
			if (due.Count == 0)
			{
				followUpsOffered.Remove(personaId);
				return "";
			}
			followUpsOffered[personaId] = due.Select((FollowUp f) => f.Id).ToList();
			return FollowUps.Reminder(due, now);
		}
		catch (Exception ex) when (ex is PersonaConfigException || ex is IOException || ex is UnauthorizedAccessException)
		{
			return "";
		}
	}

	/// <summary>Her own promises made in this chat, for the reply being written: the ones whose time has come count as kept once it's done.</summary>
	private string PromiseLines(string personaId, string chatId)
	{
		try
		{
			DateTimeOffset now = DateTimeOffset.Now;
			List<FollowUp> all = FollowUpStore.Load(personaId);
			List<FollowUp> open = all.Where((FollowUp f) => f.ChatId == chatId && FollowUps.MineOpen(f, now)).OrderBy((FollowUp f) => f.Due).Take(3).ToList();
			// Ones whose moment passed while Aquila was closed: she still remembers them, in any chat with you.
			List<FollowUp> missed = all.Where((FollowUp f) => FollowUps.MineMissed(f, now)).OrderBy((FollowUp f) => f.Due).Take(2).ToList();
			if (open.Count == 0 && missed.Count == 0)
			{
				return "";
			}
			List<string> due = open.Where((FollowUp f) => f.Due <= now).Concat(missed).Select((FollowUp f) => f.Id).ToList();
			if (due.Count > 0)
			{
				List<string> offered = followUpsOffered.TryGetValue(personaId, out List<string>? had) ? had : new List<string>();
				followUpsOffered[personaId] = offered.Concat(due).Distinct().ToList();
			}
			string lines = FollowUps.PromiseReminder(open, now);
			string late = FollowUps.MissedReminder(missed, now);
			return lines.Length > 0 && late.Length > 0 ? lines + "\n" + late : lines + late;
		}
		catch (Exception ex) when (ex is PersonaConfigException || ex is IOException || ex is UnauthorizedAccessException)
		{
			return "";
		}
	}

	private DispatcherTimer? promiseTimer;

	private bool promiseRunning;

	/// <summary>Checks every 20 seconds whether it's time for her to do what she said she would.</summary>
	private void StartPromiseTimer()
	{
		promiseTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(20) };
		promiseTimer.Tick += async delegate
		{
			await PromiseTickAsync();
		};
		promiseTimer.Start();
	}

	/// <summary>
	/// She said she'd be ready in a few minutes, or get back to you: when that time comes she writes in that chat,
	/// whether or not Living mode is on (Aquila needs to be open). If you're writing or she's busy, she waits a moment.
	/// </summary>
	private async Task PromiseTickAsync()
	{
		if (promiseRunning || followUpRunning || featuresClosing || companion == null || !engine.Ready || LivingBusy || livingRunning)
		{
			return;
		}
		DateTimeOffset now = DateTimeOffset.Now;
		foreach (ChatSession chat in chats.Where((ChatSession c) => c.IsCompanion && !c.IsCall && c.PersonaId.Length > 0 && !IsSelf(c.PersonaId) && IsLive(c.PersonaId)).GroupBy((ChatSession c) => c.PersonaId).Select((IGrouping<string, ChatSession> g) => g.First()).ToList())
		{
			List<FollowUp> due;
			try
			{
				due = FollowUps.MineDue(FollowUpStore.Load(chat.PersonaId), now);
			}
			catch (Exception ex) when (ex is PersonaConfigException || ex is IOException || ex is UnauthorizedAccessException)
			{
				continue;
			}
			foreach (FollowUp f in due)
			{
				ChatSession? into = chats.FirstOrDefault((ChatSession c) => c.Id == f.ChatId);
				if (into == null || into.IsCall)
				{
					// The chat is gone: nothing to follow through in.
					TryMarkAsked(chat.PersonaId, f.Id, now);
					continue;
				}
				Turn? last = into.Turns.LastOrDefault();
				if (last == null || last.Status != "complete" || (current == into && !Composer.IsEmpty))
				{
					// She's mid-reply or you're typing to her: she'll do it in that reply, or in a moment.
					continue;
				}
				await KeepPromiseAsync(into, f);
				return;
			}
		}
	}

	private async Task KeepPromiseAsync(ChatSession chat, FollowUp f)
	{
		promiseRunning = true;
		livingRunning = true;
		CancellationTokenSource cts = new CancellationTokenSource();
		followUpCts?.Cancel();
		string personaId = chat.PersonaId;
		string name = chat.PersonaName;
		DateTimeOffset now = DateTimeOffset.Now;
		try
		{
			// Counted as kept first, so a problem can't make her send it twice.
			FollowUpStore.MarkAsked(personaId, new[] { f.Id }, now);
			if (!MayReachOut(personaId))
			{
				return;
			}
			CompanionRuntime runtime = companion.Open(personaId);
			InnerThought thought = new InnerThought(ThoughtKinds.Thought, "I said I'd " + f.About + ".", "", 1.0, "");
			(ChatSession into, Turn turn) = await MessageFirstAsync(runtime, personaId, name, chat, thought, now - runtime.Store.LastInteraction, cts.Token, FollowUps.KeepCue(f, now));
			store.SaveChat(into);
			MarkRead();
		}
		catch (OperationCanceledException)
		{
		}
		catch (Exception ex) when (ex is IOException || ex is PersonaConfigException || ex is HttpRequestException || ex is UnauthorizedAccessException || ex is InvalidOperationException || ex is JsonException || ex is DriveStateUnavailableException || ex is AppearanceCardUnavailableException || ex is ArgumentException)
		{
			Notice(name + " meant to " + f.About + ", but the message couldn't be written: " + ex.Message);
		}
		finally
		{
			promiseRunning = false;
			livingRunning = false;
			cts.Dispose();
		}
	}

	private bool HasOpenPromise(ChatSession chat, DateTimeOffset now)
	{
		try
		{
			return FollowUpStore.Load(chat.PersonaId).Any((FollowUp f) => f.ChatId == chat.Id && FollowUps.MineOpen(f, now));
		}
		catch (Exception ex) when (ex is PersonaConfigException || ex is IOException || ex is UnauthorizedAccessException)
		{
			return false;
		}
	}

	private void TryMarkAsked(string personaId, string id, DateTimeOffset at)
	{
		try
		{
			FollowUpStore.MarkAsked(personaId, new[] { id }, at);
		}
		catch (Exception ex) when (ex is PersonaConfigException || ex is IOException || ex is UnauthorizedAccessException)
		{
		}
	}

	/// <summary>After her reply: what she was reminded to ask about counts as asked.</summary>
	private void MarkFollowUpsAsked(string personaId)
	{
		if (!followUpsOffered.Remove(personaId, out List<string>? ids))
		{
			return;
		}
		try
		{
			FollowUpStore.MarkAsked(personaId, ids, DateTimeOffset.Now);
		}
		catch (Exception ex) when (ex is PersonaConfigException || ex is IOException || ex is UnauthorizedAccessException)
		{
		}
	}

	/// <summary>A follow-up she could write to you about now: past due by a while, and you haven't written since.</summary>
	private FollowUp? FollowUpToSend(string personaId, DateTimeOffset now)
	{
		DateTimeOffset lastTalk = companion.Open(personaId).Store.LastInteraction;
		return FollowUps.Due(FollowUpStore.Load(personaId), now).FirstOrDefault((FollowUp f) => now - f.Due >= FollowUps.MessageAfter && lastTalk < f.Due);
	}

	/// <summary>She writes to you to ask how it went.</summary>
	private async Task SendFollowUpAsync(string personaId, string name, FollowUp f)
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
				return;
			}
			SetLivingStatus(name + " is writing to ask how " + f.About + " went…");
			CompanionRuntime runtime = companion.Open(personaId);
			TimeSpan since = now - runtime.Store.LastInteraction;
			InnerThought thought = new InnerThought(ThoughtKinds.Thought, "I wonder how " + f.About + " went.", "", 1.0, f.Ask);
			(ChatSession into, Turn turn) = await MessageFirstAsync(runtime, personaId, name, LatestChatWith(personaId), thought, since, ct, FollowUps.ReachOutCue(f, now));
			FollowUpStore.MarkAsked(personaId, new[] { f.Id }, now);
			Journal.Append(new JournalEntry
			{
				PersonaId = personaId,
				At = now,
				Kind = ThoughtKinds.Thought,
				Text = "I asked them how " + f.About + " went.",
				Urge = 1.0,
				Message = turn.Answer,
				ChatId = into.Id
			});
			shareRetryAfter.Remove(personaId);
			lastLivingProblem = "";
			SetLivingStatus(name + " asked how " + f.About + " went, at " + now.ToString("h:mm tt") + ".");
			LivingChanged?.Invoke();
		}
		catch (OperationCanceledException)
		{
			SetLivingStatus(name + " was about to ask you something, but you came back, so " + Genders.Words("{s}", GenderOf(personaId)) + "'ll ask in your chat.");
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
}
