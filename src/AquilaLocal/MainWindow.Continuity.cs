using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using AquilaLocal.Companion;
using AquilaLocal.Companion.Group;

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
	private List<ChatSession> ScenesOf(string personaId, int take = 2) =>
		chats.Where((ChatSession c) => !c.IsCall && c.Turns.Count > 0 && (c.PersonaId == personaId || c.Guests.Any((ChatGuest g) => g.PersonaId == personaId)))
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
	/// Where things stand right now for her side activities (reading, albums, the feed, thoughts): the last moments of
	/// her latest chats and talks, where you are now, and what she's arranged. Without it they go by older memory and
	/// say things the last chat has already changed.
	/// </summary>
	private string LatestStory(string personaId, string name)
	{
		List<string> lines = new List<string>();
		try
		{
			lines.AddRange(LastMoments(personaId, name, 4));
			string you = NowFor(personaId, DateTimeOffset.Now);
			if (you.Trim().Length > 0)
			{
				lines.Add(you.Trim());
			}
			string commitments = CommitmentsLine(personaId);
			if (commitments.Length > 0)
			{
				lines.Add(commitments);
			}
		}
		catch (Exception ex) when (ex is IOException || ex is PersonaConfigException || ex is UnauthorizedAccessException || ex is System.Text.Json.JsonException)
		{
		}
		return string.Join("\n", lines);
	}

	/// <summary>What she's arranged with others and what she decided lately, for any prompt of hers.</summary>
	private string CommitmentsLine(string personaId)
	{
		DateTimeOffset now = DateTimeOffset.Now;
		List<string> parts = new List<string>();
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
