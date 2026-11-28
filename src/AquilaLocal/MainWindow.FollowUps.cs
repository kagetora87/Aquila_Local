using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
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
		if (!FollowUps.MayHold(user))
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
			string answer = await AskInnerLifeAsync(FollowUps.Prompt(name, GenderOf(personaId)), FollowUps.User(user, reply, name, now, open), monitorCancellation.Token, maxTokens: 400, temperature: 0.3);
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
