using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using AquilaLocal.Companion;
using AquilaLocal.Companion.Group;
using AquilaLocal.Companion.Living;

namespace AquilaLocal;

/// <summary>
/// Keeping their story straight between your chats and their own lives: the latest scene a companion was in is
/// wherever she last was, as host or as a guest in someone else's chat; what she's arranged with another companion
/// stands until it happens; and what she decided recently stays in front of her.
/// </summary>
public partial class MainWindow
{
	/// <summary>When a chat's latest finished moment was.</summary>
	private static DateTimeOffset LastMomentOf(ChatSession c)
	{
		Turn? t = c.Turns.LastOrDefault((Turn x) => x.Status == "complete");
		return t == null ? DateTimeOffset.MinValue : t.AnsweredAt ?? t.Created;
	}

	/// <summary>Chats she's been in (her own, or someone else's as a guest), latest scene first.</summary>
	private List<ChatSession> ScenesOf(string personaId, int take = 2, bool calls = false) =>
		chats.Where((ChatSession c) => (calls || !c.IsCall) && c.Turns.Count > 0 && (c.PersonaId == personaId || c.Guests.Any((ChatGuest g) => g.PersonaId == personaId)))
			.OrderByDescending(LastMomentOf).Take(take).ToList();

	/// <summary>The last few moments of the latest scene she was in, when it's someone else's chat and newer than her own; else "".</summary>
	private string LaterSceneNote(string personaId, string name, ChatSession? own)
	{
		ChatSession? latest = ScenesOf(personaId, 1).FirstOrDefault();
		if (latest == null || latest == own || latest.PersonaId == personaId || LastMomentOf(latest) <= (own == null ? DateTimeOffset.MinValue : LastMomentOf(own)))
		{
			return "";
		}
		string userName = UserNameForCompanions();
		List<string> lines = new List<string>();
		foreach (Turn t in latest.Turns.Where((Turn t) => t.Status == "complete").TakeLast(4))
		{
			if (!t.Unprompted && t.User.Trim().Length > 0)
			{
				lines.Add(userName + ": " + Squeeze(ThoughtMarkup.StripThoughts(Attachments.VisibleText(t)), 300));
			}
			if (t.Answer.Trim().Length > 0)
			{
				lines.Add((t.ByGuest ? t.SpeakerName : latest.PersonaName) + ": " + Squeeze(ThoughtMarkup.StripThoughts(t.Answer), 400));
			}
		}
		return "[Your latest scene was more recent than this chat: with " + userName + " and " + latest.PersonaName + ", ending " + LastMomentOf(latest).ToLocalTime().ToString("ddd h:mm tt", CultureInfo.InvariantCulture)
			+ ". Carry on from where that left you (where you are, who you're with, whether you're asleep), not from this chat's last moments]\n" + string.Join("\n", lines.TakeLast(6)) + "\n[End]";
	}

	/// <summary>
	/// Whose story a request to the side model adds to (so it's given "what just happened" first), or
	/// <see cref="None"/> for a chore that isn't part of anyone's story (picking a gesture, tidying memory…).
	/// Every request has to say which: that's how no feature can forget the latest context.
	/// </summary>
	private readonly record struct StoryOf(string PersonaId, string Name)
	{
		public static StoryOf None => default;
	}

	private Endings? endingsBook;

	/// <summary>Endings that stick (Data\living\standing.json).</summary>
	private Endings EndingsBook => endingsBook ??= new Endings(Path.Combine(companion.LivingRoot, "standing.json"));

	/// <summary>
	/// "What just happened" for one companion, from everywhere in the app: the last moments of her latest chats,
	/// calls and talks, her own latest doings (reading, outings, albums, the feed, thoughts), how recent scenes ended,
	/// where she is, where you are, and what she's arranged. Newest last.
	/// </summary>
	private string StoryBlock(string personaId, string name)
	{
		DateTimeOffset now = DateTimeOffset.Now;
		List<StoryMoment> moments = new List<StoryMoment>();
		List<string> standing = new List<string>();
		string whereNow = "", userNow = "", commitments = "";
		try
		{
			moments.AddRange(LastMomentsTimed(personaId, name, 4));
			if (!IsSelf(personaId))
			{
				foreach (JournalEntry e in Journal.Read(personaId).Where((JournalEntry e) => now - e.At < TimeSpan.FromHours(12)).TakeLast(5))
				{
					moments.Add(new StoryMoment(e.At, "on " + Genders.Possessive(GenderOf(personaId)) + " own", "(" + e.Kind + ") " + e.Text + (e.Message.Length > 0 ? " Then messaged " + UserNameForCompanions() + ": " + e.Message : "")));
				}
				whereNow = Whereabouts.Get(personaId)?.Line(now) ?? "";
			}
			EndingsBook.Reload();
			standing = Endings.Lines(EndingsBook.StandingFor(personaId, now), now);
			userNow = NowFor(personaId, now);
			commitments = CommitmentsLine(personaId, withEndings: false);
		}
		catch (Exception ex) when (ex is IOException || ex is PersonaConfigException || ex is UnauthorizedAccessException || ex is System.Text.Json.JsonException)
		{
		}
		return StoryNow.Block(name, moments, standing, whereNow, userNow, commitments, now);
	}

	/// <summary>The "What just happened" window for a companion (card menu).</summary>
	private void OpenStoryNow(string personaId, string name)
	{
		new StoryNowWindow(EndingsBook, personaId, name, () => StoryBlock(personaId, name)) { Owner = this }.ShowDialog();
	}

	/// <summary>
	/// Endings that stick: when a chat has gone quiet, the side model reads how it ended and notes what stands from
	/// it for everyone who was there. One chat per tick. True if it ran.
	/// </summary>
	private async Task<bool> MaybeNoteEndingAsync(DateTimeOffset now)
	{
		if (LivingBusy || !engine.Ready)
		{
			return false;
		}
		EndingsBook.Reload();
		ChatSession? chat = chats.Where((ChatSession c) => c.IsCompanion && c.Turns.Any((Turn t) => t.Status == "complete"))
			.Where((ChatSession c) => EndingsBook.Due(c.Id, LastMomentOf(c), now))
			.OrderByDescending(LastMomentOf).FirstOrDefault();
		if (chat == null)
		{
			return false;
		}
		DateTimeOffset last = LastMomentOf(chat);
		List<string> ids = chat.Guests.Select((ChatGuest g) => g.PersonaId).Prepend(chat.PersonaId).Where((string id) => id.Length > 0).Distinct().ToList();
		string userName = UserNameForCompanions();
		List<string> lines = new List<string>();
		foreach (Turn t in chat.Turns.Where((Turn t) => t.Status == "complete").TakeLast(8))
		{
			if (!t.Unprompted && t.User.Trim().Length > 0)
			{
				lines.Add(userName + ": " + Squeeze(ThoughtMarkup.StripThoughts(Attachments.VisibleText(t)), 500));
			}
			if (t.Answer.Trim().Length > 0)
			{
				lines.Add((t.ByGuest ? t.SpeakerName : chat.PersonaName) + ": " + Squeeze(ThoughtMarkup.StripThoughts(t.Answer), 600));
			}
		}
		List<StandingNote> before = EndingsBook.Notes.Where((StandingNote n) => n.Stands(now) && n.PersonaIds.Intersect(ids).Any()).ToList();
		livingRunning = true;
		livingCts = new CancellationTokenSource();
		try
		{
			SetLivingStatus("Noting how your chat with " + chat.PersonaName + " ended…");
			string answer = await AskInnerLifeAsync(StoryOf.None, Endings.Prompt(userName), Endings.User((chat.IsCall ? "(a call)\n" : "") + string.Join("\n", lines), before, last, now), livingCts.Token, 400, 0.2);
			EndingRead? read = Endings.Parse(answer);
			EndingsBook.Reload();
			if (read == null)
			{
				// Unreadable: try again next tick, but not forever.
				EndingsBook.ReadThrough[chat.Id] = last;
			}
			else
			{
				EndingsBook.Apply(read, chat.Id, ids, last, now);
			}
			EndingsBook.Save();
		}
		catch (Exception ex) when (ex is IOException || ex is HttpRequestException || ex is OperationCanceledException || ex is PersonaConfigException || ex is System.Text.Json.JsonException || ex is InvalidOperationException)
		{
			LivingProblem("Noting how a chat ended: " + ex.Message);
			if (ex is not OperationCanceledException)
			{
				// Not tried again and again: it's read afresh once the chat moves on.
				try
				{
					EndingsBook.ReadThrough[chat.Id] = last;
					EndingsBook.Save();
				}
				catch (Exception inner) when (inner is IOException || inner is UnauthorizedAccessException)
				{
				}
			}
		}
		finally
		{
			livingRunning = false;
			livingCts?.Dispose();
			livingCts = null;
		}
		return true;
	}

	/// <summary>What she's arranged with others and what she decided lately, for any prompt of hers.</summary>
	private string CommitmentsLine(string personaId, bool withEndings = true)
	{
		DateTimeOffset now = DateTimeOffset.Now;
		List<string> parts = new List<string>();
		if (withEndings)
		{
			try
			{
				EndingsBook.Reload();
				List<string> standing = Endings.Lines(EndingsBook.StandingFor(personaId, now), now);
				if (standing.Count > 0)
				{
					parts.Add("[How recent scenes ended, and what still stands from them until something changes it: " + string.Join(" ", standing) + "]");
				}
			}
			catch (Exception ex) when (ex is PersonaConfigException || ex is IOException || ex is UnauthorizedAccessException)
			{
			}
		}
		try
		{
			string plans = MeetupPlans.Line(Meetups.Plans, personaId, now);
			if (plans.Length > 0)
			{
				parts.Add(plans);
			}
		}
		catch (Exception ex) when (ex is PersonaConfigException || ex is IOException)
		{
		}
		try
		{
			Changes.Reload();
			List<StoryChange> decided = Changes.Story.Where((StoryChange s) => !s.Undone && s.PersonaIds.Contains(personaId) && now - s.At < TimeSpan.FromDays(2)).OrderBy((StoryChange s) => s.At).TakeLast(4).ToList();
			if (decided.Count > 0)
			{
				parts.Add("[What you decided lately with others (it happened; build on it, don't start it over): " + string.Join("; ", decided.Select((StoryChange s) => s.At.ToLocalTime().ToString("ddd h:mm tt", CultureInfo.InvariantCulture) + ": " + s.Text.TrimEnd('.'))) + "]");
			}
		}
		catch (Exception ex) when (ex is PersonaConfigException || ex is IOException || ex is UnauthorizedAccessException)
		{
		}
		return string.Join("\n", parts);
	}

	/// <summary>On a call or by text they agreed to meet: it goes in the plans, and each knows it's coming.</summary>
	private void RecordPlan(Meetup m, MeetupRead read, DateTimeOffset now)
	{
		DateTimeOffset at = MeetupPlans.When(read.MeetWhen, now);
		MeetupPlan? same = Meetups.Plans.FirstOrDefault((MeetupPlan p) => p.State == MeetupPlans.Planned && Meetup.PairKey(p.A, p.B) == Meetup.PairKey(m.A, m.B));
		bool fresh = same == null;
		same ??= new MeetupPlan { A = m.A, AName = m.AName, B = m.B, BName = m.BName, Made = now, FromMeetup = m.Id };
		string before = same.Place + "|" + same.What + "|" + same.At.ToString("HH:mm", CultureInfo.InvariantCulture);
		if (read.MeetPlace.Length > 0)
		{
			same.Place = read.MeetPlace;
		}
		if (read.MeetWhat.Length > 0)
		{
			same.What = read.MeetWhat;
		}
		same.At = at;
		if (fresh)
		{
			Meetups.Plans.Add(same);
		}
		Meetups.Save();
		// The narrator sees the same plan on every look while they're still apart: it's only news when it's new or changed.
		if (!fresh && before == same.Place + "|" + same.What + "|" + same.At.ToString("HH:mm", CultureInfo.InvariantCulture))
		{
			return;
		}
		TalkLog.Append(new MeetupLine { At = now, MeetupId = m.Id, Kind = "narration", Text = (fresh ? "They arrange to meet" : "They change their plan: they'll meet") + (same.Place.Length > 0 ? " at " + same.Place : "") + " at about " + at.ToLocalTime().ToString("h:mm tt", CultureInfo.InvariantCulture) + (same.What.Length > 0 ? " (" + same.What.TrimEnd('.') + ")" : "") + ".", Mode = m.Mode });
		foreach (string id in new[] { m.A, m.B })
		{
			Whereabouts w = Whereabouts.Get(id) ?? new Whereabouts { PersonaId = id };
			w.Doing = "about to meet " + m.NameOf(m.Other(id)) + (same.Place.Length > 0 ? " at " + same.Place : "") + " at about " + at.ToLocalTime().ToString("h:mm tt", CultureInfo.InvariantCulture);
			w.At = now;
			w.Source = "plan with " + m.NameOf(m.Other(id));
			Whereabouts.Set(w);
		}
	}

	/// <summary>Plans whose time has passed with no chance to meet are marked missed, so they stop hanging over them.</summary>
	private void ExpirePlans(DateTimeOffset now)
	{
		bool changed = false;
		foreach (MeetupPlan p in Meetups.Plans.Where((MeetupPlan p) => p.State == MeetupPlans.Planned && now - p.At >= MeetupPlans.Grace))
		{
			p.State = MeetupPlans.Missed;
			changed = true;
		}
		if (changed)
		{
			Meetups.Save();
		}
	}
}
