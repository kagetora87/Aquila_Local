using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using AquilaLocal.Companion;
using AquilaLocal.Companion.Group;
using AquilaLocal.Companion.Living;

namespace AquilaLocal;

/// <summary>
/// While you're away, companions who know each other get in touch: a call, a few texts, or lunch together. Each
/// talks from her own persona and memory on the second slot (so your chat's cache is untouched), knows where she
/// is and where the other one is, and keeps what happened. A narrator follows along: whether they've met up, where
/// and until when, how their feelings moved (a point a day at most, more only for something huge), a photo-worthy
/// moment, and anything that changes their story (kept so you can undo it). The talks are logged by day.
/// </summary>
public partial class MainWindow
{
	private WhereaboutsBook? whereaboutsBook;

	private MeetupBook? meetupBook;

	private MeetupLog? meetupLog;

	private ChangesBetween? changesBetween;

	private WhereaboutsBook Whereabouts => whereaboutsBook ??= NewWhereaboutsBook();

	private WhereaboutsBook NewWhereaboutsBook()
	{
		WhereaboutsBook book = new WhereaboutsBook(Path.Combine(companion.Registry.Root, "whereabouts.json"));
		book.Changed += OnWhereaboutsChanged;
		return book;
	}

	/// <summary>Meetup id → what the narrator says should happen next, when their talk has been going in circles (for the next speaker only).</summary>
	private readonly Dictionary<string, string> meetupPush = new Dictionary<string, string>();

	private MeetupBook Meetups => meetupBook ??= new MeetupBook(Path.Combine(companion.LivingRoot, "meetups", "meetups.json"));

	private MeetupLog TalkLog => meetupLog ??= new MeetupLog(Path.Combine(companion.LivingRoot, "meetups"));

	private ChangesBetween Changes => changesBetween ??= new ChangesBetween(Path.Combine(companion.Registry.Root, "changes-between.json"));

	/// <summary>
	/// One step of their social life, from the living tick while you're away and they're awake: carries on a talk
	/// that's under way, or (when it's time) lets one companion decide whether to get in touch with another.
	/// True if it used the slot.
	/// </summary>
	private async Task<bool> MaybeMeetupAsync(List<PersonaEntry> personas, DateTimeOffset now)
	{
		if (!settings.Living.Meetups || livingRunning || personas.Count < 2)
		{
			return false;
		}
		List<string> ids = personas.Select((PersonaEntry p) => p.Id).ToList();
		Meetup? open = Meetups.Open();
		if (open != null)
		{
			bool bothHere = ids.Contains(open.A) && ids.Contains(open.B);
			// A call doesn't pick up hours later; an outing goes on until they part.
			bool stillOn = open.Together ? (open.Until == null ? now - open.LastAt < TimeSpan.FromHours(3) : open.Until > now) : now - open.LastAt < TimeSpan.FromMinutes(20);
			if (!bothHere || !stillOn)
			{
				await EndMeetupAsync(open, "", CancellationToken.None, quiet: true);
				return false;
			}
			// Out together, time passes between sittings.
			if (open.Together && now - open.LastAt < TimeSpan.FromMinutes(12))
			{
				return false;
			}
			await SittingAsync(open, "");
			return true;
		}
		// What they arranged happens when its time comes, whatever the usual waits.
		ExpirePlans(now);
		MeetupPlan? due = MeetupPlans.Due(Meetups.Plans, ids, now);
		if (due != null && SameReality(due.A, due.B))
		{
			await KeepPlanAsync(due, now);
			return true;
		}
		if (now < Meetups.NextCheck)
		{
			return false;
		}
		Meetups.NextCheck = now + MeetupRules.NextWait(Random.Shared);
		Meetups.Save();
		Relationships.Reload();
		// Only companions in the same reality meet (paused realities that keep living have their own talks).
		List<(string A, string B)> pairs = MeetupRules.Pairs(ids, Relationships).Where(((string A, string B) p) => MeetupRules.WhyNot(p.A, p.B, Meetups, now) == null && SameReality(p.A, p.B)).ToList();
		if (pairs.Count == 0)
		{
			return false;
		}
		Dictionary<string, string> stories = ids.ToDictionary((string id) => id, (string id) => StoryTextFor(id, now), StringComparer.OrdinalIgnoreCase);
		Dictionary<string, string> names = personas.ToDictionary((PersonaEntry p) => p.Id, (PersonaEntry p) => p.Name, StringComparer.OrdinalIgnoreCase);
		(string a, string b) = PickWeighted(pairs, ((string A, string B) p) => MeetupRules.PairWeight(
			MeetupRules.Warmth(Relationships, p.A, p.B),
			MeetupRules.InStory(names[p.A], stories[p.A], names[p.B], stories[p.B]),
			Meetups.LastBetween(p.A, p.B) == null));
		// The more sociable today reaches out.
		DailyState? da = Today.Load(a, now);
		DailyState? db = Today.Load(b, now);
		double wa = da?.Social ?? 5;
		double wb = db?.Social ?? 5;
		if (Random.Shared.NextDouble() * (wa + wb) >= wa)
		{
			(a, b) = (b, a);
		}
		string aName = personas.First((PersonaEntry p) => p.Id == a).Name;
		string bName = personas.First((PersonaEntry p) => p.Id == b).Name;
		livingRunning = true;
		livingCts = new CancellationTokenSource();
		CancellationToken ct = livingCts.Token;
		Meetup? started = null;
		string why = "";
		try
		{
			SetLivingStatus(aName + " is thinking about " + bName + "…");
			Whereabouts? mine = await WhereNowAsync(a, aName, now, ct);
			Whereabouts? theirs = await WhereNowAsync(b, bName, now, ct);
			if (mine?.Asleep == true || theirs?.Asleep == true)
			{
				SetLivingStatus((mine?.Asleep == true ? aName : bName) + " is asleep, so " + aName + " and " + bName + " aren't talking.");
				return true;
			}
			CompanionRuntime runtime = companion.Open(a);
			string ties = Relationships.Render(a, aName, new List<(string, string)> { (b, bName) });
			string answer = await AskInnerLifeAsync(new StoryOf(a, aName), MeetupPrompt.PlanSystem(aName, bName, runtime.Config.Gender) + "\n\n[Who " + aName + " is]\n" + runtime.Config.PersonalitySheet,
				MeetupPrompt.PlanUser(aName, bName, ties, mine?.Line(now) ?? "unknown", theirs?.Line(now) ?? "unknown", (string.Join("\n", LastMoments(a, aName, 6)) + "\n" + CommitmentsLine(a)).Trim(), now), ct, 300, 0.8);
			(bool reach, string mode, string reason) = MeetupPrompt.ParsePlan(answer);
			if (!reach)
			{
				SetLivingStatus(aName + " thought about getting in touch with " + bName + ", but not now.");
				return true;
			}
			bool together = mine != null && theirs != null && (mine.OutWithId == b || theirs.OutWithId == a);
			if (together)
			{
				mode = MeetupModes.InPerson;
			}
			else if (mode == MeetupModes.InPerson)
			{
				// Apart: they arrange it first, on the phone.
				mode = MeetupModes.Call;
			}
			if (mode == MeetupModes.Call && theirs?.Busy == true)
			{
				mode = MeetupModes.Text;
			}
			why = reason;
			started = new Meetup
			{
				Id = Guid.NewGuid().ToString("N"),
				A = a,
				AName = aName,
				B = b,
				BName = bName,
				Mode = mode,
				Together = together,
				Place = together ? mine!.Where : "",
				StartedAt = now,
				LastAt = now,
				Next = a
			};
			Meetups.All.Add(started);
			Meetups.Save();
			TalkLog.Append(new MeetupLine
			{
				At = now,
				MeetupId = started.Id,
				Kind = "start",
				Text = mode == MeetupModes.Text ? aName + " texts " + bName + "." : mode == MeetupModes.InPerson ? aName + " and " + bName + " are together" + (started.Place.Length > 0 ? " at " + started.Place : "") + "." : aName + " calls " + bName + ".",
				Mode = mode
			});
		}
		catch (OperationCanceledException)
		{
			SetLivingStatus("You came back, so " + aName + " didn't get in touch with " + bName + ".");
			return true;
		}
		catch (Exception ex) when (ex is IOException || ex is PersonaConfigException || ex is HttpRequestException || ex is UnauthorizedAccessException || ex is InvalidOperationException || ex is JsonException || ex is DriveStateUnavailableException || ex is AppearanceCardUnavailableException)
		{
			LivingProblem(aName + " and " + bName + ": " + ex.Message);
			return true;
		}
		finally
		{
			livingRunning = false;
			livingCts?.Dispose();
			livingCts = null;
		}
		await SittingAsync(started, why);
		return true;
	}

	/// <summary>They meet as arranged: an in-person talk at the agreed place, the one who was coming arriving.</summary>
	private async Task KeepPlanAsync(MeetupPlan plan, DateTimeOffset now)
	{
		plan.State = MeetupPlans.Happened;
		Meetup started = new Meetup
		{
			Id = Guid.NewGuid().ToString("N"),
			A = plan.A,
			AName = plan.AName,
			B = plan.B,
			BName = plan.BName,
			Mode = MeetupModes.InPerson,
			Together = true,
			Place = plan.Place,
			Doing = plan.What,
			StartedAt = now,
			LastAt = now,
			Next = plan.A
		};
		Meetups.All.Add(started);
		Meetups.Save();
		TalkLog.Append(new MeetupLine { At = now, MeetupId = started.Id, Kind = "start", Text = "As they arranged, " + plan.AName + " and " + plan.BName + " meet" + (plan.Place.Length > 0 ? " at " + plan.Place : "") + (plan.What.Length > 0 ? " (" + plan.What.TrimEnd('.') + ")" : "") + ".", Mode = MeetupModes.InPerson });
		foreach (string id in new[] { plan.A, plan.B })
		{
			Whereabouts w = Whereabouts.Get(id) ?? new Whereabouts { PersonaId = id };
			w.Where = plan.Place.Length > 0 ? plan.Place : w.Where;
			w.With = plan.NameOf(plan.Other(id));
			w.OutWithId = plan.Other(id);
			w.OutWithName = plan.NameOf(plan.Other(id));
			w.Doing = plan.What;
			w.Busy = false;
			w.Asleep = false;
			w.Until = null;
			w.At = now;
			w.Source = "plan with " + plan.NameOf(plan.Other(id));
			Whereabouts.Set(w);
		}
		await SittingAsync(started, "You arranged this" + (plan.What.Length > 0 ? ": " + plan.What : "") + ". You've just met up" + (plan.Place.Length > 0 ? " at " + plan.Place : "") + "; pick up from the plan you made, don't arrange it again.");
	}

	/// <summary>What a companion has going on right now, as text to look for other companions' names in.</summary>
	private string StoryTextFor(string personaId, DateTimeOffset now)
	{
		List<string> parts = new List<string>();
		try
		{
			parts.Add(CommitmentsLine(personaId));
			LifeBook book = Life.Load(personaId);
			parts.AddRange(book.ActivePursuits.Select((Pursuit p) => p.Title + " " + p.Want));
			parts.AddRange(Journal.Read(personaId).Where((JournalEntry e) => now - e.At < TimeSpan.FromHours(24)).TakeLast(6).Select((JournalEntry e) => e.Text));
		}
		catch (Exception ex) when (ex is IOException || ex is PersonaConfigException || ex is UnauthorizedAccessException || ex is JsonException)
		{
		}
		return string.Join("\n", parts);
	}

	private static T PickWeighted<T>(IReadOnlyList<T> items, Func<T, double> weight)
	{
		double total = items.Sum(weight);
		double roll = Random.Shared.NextDouble() * total;
		foreach (T item in items)
		{
			roll -= weight(item);
			if (roll <= 0)
			{
				return item;
			}
		}
		return items[^1];
	}

	/// <summary>One sitting of their talk: until it's over, you come back, or it's time for a pause.</summary>
	private async Task SittingAsync(Meetup m, string why)
	{
		if (livingRunning)
		{
			return;
		}
		livingRunning = true;
		livingCts = new CancellationTokenSource();
		CancellationToken ct = livingCts.Token;
		string pair = m.AName + " and " + m.BName;
		bool ended = false;
		try
		{
			if (m.Together && m.Lines > 0 && DateTimeOffset.Now - m.LastAt > TimeSpan.FromMinutes(10))
			{
				TalkLog.Append(new MeetupLine { At = DateTimeOffset.Now, MeetupId = m.Id, Kind = "narration", Text = "A little later" + (m.Place.Length > 0 ? ", at " + m.Place : "") + ".", Mode = m.Mode });
			}
			string userName = UserNameForCompanions();
			// A talk that already used up its lines (from before this rule) just ends, quietly: it ran on far too long
			// to be gone over again for what to keep.
			bool overLong = m.Lines >= MeetupRules.Allowed(m);
			ended = overLong;
			for (int said = 0; !ended && said < MeetupRules.MaxLinesPerSitting; said++)
			{
				string speaker = m.Next.Length > 0 ? m.Next : m.A;
				bool wrapUp = MeetupRules.WrapUp(m);
				SetLivingStatus(m.NameOf(speaker) + " is " + (m.Mode == MeetupModes.Text ? "texting " : "talking with ") + m.NameOf(m.Other(speaker)) + "…");
				string line = await MeetupSpeakAsync(m, speaker, m.Lines == 0 ? why : "", m.Lines == 0, wrapUp, ct);
				DateTimeOffset at = DateTimeOffset.Now;
				TalkLog.Append(new MeetupLine { At = at, MeetupId = m.Id, Kind = "said", SpeakerId = speaker, SpeakerName = m.NameOf(speaker), Text = line, Mode = m.Mode });
				m.Lines++;
				m.LastAt = at;
				m.Next = m.Other(speaker);
				Meetups.Save();
				// Out of runway (the story stopped moving, or the safety net): this is the last line.
				bool lastLine = m.Lines >= MeetupRules.Allowed(m);
				if (m.Lines % MeetupRules.NarratorEvery == 0 || m.Lines == 2 || Goodbye(line) || lastLine || said == MeetupRules.MaxLinesPerSitting - 1)
				{
					SetLivingStatus("Following " + pair + "…");
					MeetupRead? read = MeetupPrompt.ParseRead(await AskInnerLifeAsync(StoryOf.None, MeetupPrompt.NarratorSystem(m.AName, m.BName, userName), MeetupPrompt.NarratorUser(Transcript(TalkLog.Last(m.Id, 16)), m.Mode, m.Place, at), ct, 500, 0.4), at);
					if (read != null)
					{
						List<string> pushes = new List<string>();
						if (read.Circling && !read.Over)
						{
							m.Circles++;
							pushes.Add(MeetupPrompt.Push(read.Next, m.Circles));
						}
						else
						{
							m.Circles = 0;
						}
						// Still going somewhere: more room ahead, however long the scene gets.
						if (read.Moving && !read.Circling && !read.Over)
						{
							MeetupRules.Moving(m);
							lastLine = m.Lines >= MeetupRules.Allowed(m);
						}
						if (read.UserHere && !read.Over)
						{
							pushes.Add(MeetupPrompt.NotHere(userName));
						}
						if (pushes.Count > 0)
						{
							meetupPush[m.Id] = string.Join("\n", pushes);
						}
						await ApplyReadAsync(m, read, ct);
						// Still circling after being pushed twice: the moment's gone, and they part.
						if (read.Over || m.Circles >= MeetupRules.CirclesToEnd || lastLine || (!m.Together && said == MeetupRules.MaxLinesPerSitting - 1))
						{
							ended = true;
							break;
						}
					}
				}
				if (lastLine)
				{
					ended = true;
					break;
				}
				// A sitting out together is a stretch of their time; the next one picks up a little later.
				if (m.Together && said >= MeetupRules.LinesPerTogetherSitting - 1)
				{
					break;
				}
			}
			if (ended)
			{
				await EndMeetupAsync(m, "", ct, quiet: overLong);
			}
			else
			{
				SetLivingStatus(pair + " are " + MeetupModes.Words(m.Mode) + (m.Place.Length > 0 ? " at " + m.Place : "") + ".");
			}
			LivingChanged?.Invoke();
		}
		catch (OperationCanceledException)
		{
			SetLivingStatus(pair + " were talking; they'll pick up later if they're still at it.");
		}
		catch (Exception ex) when (ex is IOException || ex is PersonaConfigException || ex is HttpRequestException || ex is UnauthorizedAccessException || ex is InvalidOperationException || ex is JsonException || ex is DriveStateUnavailableException || ex is AppearanceCardUnavailableException || ex is Microsoft.Data.Sqlite.SqliteException)
		{
			LivingProblem(pair + ": " + ex.Message);
		}
		finally
		{
			livingRunning = false;
			livingCts?.Dispose();
			livingCts = null;
		}
	}

	private static bool Goodbye(string line)
	{
		string t = ThoughtMarkup.StripThoughts(line).ToLowerInvariant();
		return System.Text.RegularExpressions.Regex.IsMatch(t, @"\b(bye|goodbye|talk (to you )?(later|soon)|see you|gotta go|got to go|good ?night|hanging up|ttyl|later!)\b");
	}

	private static string Transcript(IEnumerable<MeetupLine> lines) =>
		string.Join("\n", lines.Select((MeetupLine l) => l.Kind == "said" ? l.SpeakerName + ": " + ThoughtMarkup.StripThoughts(MoodMarkup.Strip(l.Text)).Trim() : "(" + l.Text + ")"));

	/// <summary>What one of them says next, from her own persona.</summary>
	private async Task<string> MeetupSpeakAsync(Meetup m, string speakerId, string why, bool opening, bool wrapUp, CancellationToken ct)
	{
		await engine.StartAsync(settings, ct);
		int contextLimit = Math.Min(settings.Context, engine.SlotContext ?? settings.Context);
		string name = m.NameOf(speakerId);
		string otherId = m.Other(speakerId);
		string other = m.NameOf(otherId);
		string userName = UserNameForCompanions();
		CompanionRuntime runtime = companion.Open(speakerId);
		runtime.AboutUser = companion.AboutYouFor(speakerId);
		runtime.Gestures = "";
		runtime.Soundboard = "";
		List<MeetupLine> lines = TalkLog.Last(m.Id, 60);
		string recent = Transcript(lines.TakeLast(6));
		DateTimeOffset now = DateTimeOffset.Now;
		PreparedTurn prepared = await Task.Run(() => runtime.Prepare(recent.Length > 0 ? recent : why.Length > 0 ? why : other, new HashSet<string>(), m.Lines > 1, now, withUser: false), ct);
		string ties = "";
		try
		{
			Relationships.Reload();
			ties = Relationships.Render(speakerId, name, new List<(string, string)> { (otherId, other), (RelationshipBook.UserId, userName) });
		}
		catch (PersonaConfigException)
		{
		}
		Whereabouts? mine = Whereabouts.Get(speakerId);
		Whereabouts? theirs = Whereabouts.Get(otherId);
		string brief = MeetupPrompt.Brief(name, other, userName, m.Mode, m.Place, mine?.Line(now) ?? "", m.Together ? "" : theirs?.Line(now) ?? "", ties, why, opening);
		string youLately = string.Join("\n", LastMoments(speakerId, name, 4));
		string commitments = CommitmentsLine(speakerId);
		if (commitments.Length > 0)
		{
			youLately = (youLately + "\n" + commitments).Trim();
		}
		List<string> earlier = Meetups.All.Where((Meetup x) => x.Id != m.Id && Meetup.PairKey(x.A, x.B) == Meetup.PairKey(m.A, m.B) && x.Summary.Length > 0 && now - x.LastAt < TimeSpan.FromDays(2))
			.OrderBy((Meetup x) => x.LastAt).TakeLast(3).Select((Meetup x) => x.StartedAt.ToLocalTime().ToString("ddd h:mm tt", CultureInfo.InvariantCulture) + " (" + MeetupModes.Words(x.Mode) + "): " + x.Summary).ToList();
		if (earlier.Count > 0)
		{
			youLately = (youLately + "\n[Your earlier talks with " + other + " (they happened; carry on from them, don't repeat them)]\n" + string.Join("\n", earlier)).Trim();
		}
		string ownLife = (OwnLifeLine(speakerId) + "\n" + ReadingLine(speakerId) + "\n" + AlbumLine(speakerId) + "\n" + FeedLine(speakerId)).Trim();
		if (ownLife.Length > 0)
		{
			youLately = (youLately + "\n" + ownLife).Trim();
		}
		string privatePart = brief
			+ (youLately.Length > 0 ? "\n[Your latest moments before this talk, for what you know and where you left off (they're over; " + userName + " isn't with you now)]\n" + youLately + "\n[End]" : "")
			+ "\n[Private to you, " + name + ". " + other + " doesn't see this.]\n[Now: " + now.ToLocalTime().ToString("dddd d MMMM yyyy, h:mm tt", CultureInfo.InvariantCulture) + "]\n"
			+ prepared.InnerState + (prepared.RecalledText.Length > 0 ? "\n\n" + prepared.RecalledText : "") + "\nThere are no tools here: just talk.\n[End private]";
		string cue = MeetupPrompt.Cue(name, other, m.Mode, opening, userName) + (wrapUp ? " It's about time to wrap up: start saying goodbye." : "");
		// Words both of them keep reaching for in this talk, and a push when it's been going in circles.
		string worn = Momentum.WornCue(lines.Where((MeetupLine l) => l.Kind == "said").Select((MeetupLine l) => l.Text).ToList(), new[] { name, other, userName });
		if (worn.Length > 0)
		{
			cue = worn.Replace("Words you've worn out lately", "Words this talk has worn out").Replace("of your last", "of the last") + "\n" + cue;
		}
		if (meetupPush.Remove(m.Id, out string? push))
		{
			cue = push + "\n" + cue;
		}
		int replyLimit = 600;
		int budgetChars = Math.Max(3000, (contextLimit - replyLimit) * 3 - (prepared.SystemPrompt.Length + privatePart.Length + cue.Length) - 2000);
		List<string> rendered = lines.Select((MeetupLine l) => l.Kind == "said" ? (l.SpeakerId == speakerId ? name + " (you): " + MoodMarkup.Strip(l.Text) : l.SpeakerName + ": " + ThoughtMarkup.StripThoughts(MoodMarkup.Strip(l.Text)).Trim()) : "(" + l.Text + ")").ToList();
		int first = rendered.Count;
		int used = 0;
		while (first > 0 && used + rendered[first - 1].Length + 1 <= budgetChars)
		{
			first--;
			used += rendered[first].Length + 1;
		}
		string transcript = (first > 0 ? "[Earlier parts are left out]\n" : "") + string.Join("\n", rendered.Skip(first));
		string user = (transcript.Trim().Length > 0 ? "[Your talk with " + other + " so far]\n" + transcript + "\n[End]\n\n" : "") + privatePart + "\n\n" + cue;
		JsonObject request = new JsonObject
		{
			["model"] = engine.Alias,
			["messages"] = new JsonArray
			{
				new JsonObject { ["role"] = "system", ["content"] = ContextInjector.ForTalkWithOther(prepared.SystemPrompt, userName, other) },
				new JsonObject { ["role"] = "user", ["content"] = user }
			},
			["stream"] = false,
			["max_tokens"] = replyLimit,
			["chat_template_kwargs"] = new JsonObject { ["enable_thinking"] = false },
			["id_slot"] = 1
		};
		ChatSampling.Apply(request, settings, engine.SupportsDry);
		ChatSampling.ApplyCompanion(request, runtime.Config.Repetition, engine.SupportsDry, contextLimit);
		string content = await MeetupContentAsync(request, ct);
		string reply = AquilaLocal.Companion.Scenes.ScenePrompt.CleanReply(content, name);
		if (AquilaLocal.Companion.Garble.Looks(reply))
		{
			// Came out slurred: one more try with gentle settings; if that's garbled too, only its clean part is kept.
			NoteGarble(name + " (talk with " + other + "): redone. " + reply.Replace("\r", " ").Replace("\n", " ").Truncate(1500));
			ChatSampling.Gentle(request);
			string again = await MeetupContentAsync(request, ct);
			string againReply = AquilaLocal.Companion.Scenes.ScenePrompt.CleanReply(again, name);
			if (againReply.Length > 0)
			{
				content = again;
				reply = againReply;
			}
			reply = AquilaLocal.Companion.Garble.CleanPart(reply);
		}
		MoodState? mood = MoodMarkup.Read(content, now);
		if (reply.Length == 0)
		{
			throw new IOException(name + " didn't say anything (the model returned an empty reply).");
		}
		if (mood != null)
		{
			try
			{
				companion.Moods.Append(speakerId, mood);
			}
			catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is PersonaConfigException)
			{
			}
		}
		string heard = lines.LastOrDefault((MeetupLine l) => l.Kind == "said" && l.SpeakerId == otherId)?.Text ?? "";
		string context = "[Talking with " + other + ", " + MeetupModes.Words(m.Mode) + (m.Place.Length > 0 ? " at " + m.Place : "") + "; " + userName + " wasn't there]\n" + (heard.Length > 0 ? other + ": " + heard : "(you got in touch)");
		await Task.Run(() => runtime.Complete(prepared, "meetup:" + Meetup.PairKey(m.A, m.B), m.Id + ":" + m.Lines, context, reply, DateTimeOffset.Now), ct);
		return reply;
	}

	private async Task<string> MeetupContentAsync(JsonObject request, CancellationToken ct)
	{
		using HttpResponseMessage response = await engine.PostAsync("v1/chat/completions", request, stream: false, ct);
		JsonNode? node = JsonNode.Parse(await response.Content.ReadAsStringAsync(ct));
		return node?["choices"]?.AsArray().FirstOrDefault()?["message"]?["content"]?.GetValue<string>() ?? "";
	}

	/// <summary>Her last moments with whoever she last talked to (you, or another companion), oldest first, with times.</summary>
	private List<string> LastMoments(string personaId, string name, int count) =>
		LastMomentsTimed(personaId, name, count).Select((AquilaLocal.Companion.Living.StoryMoment m) => "[" + m.At.ToLocalTime().ToString("ddd h:mm tt", CultureInfo.InvariantCulture) + ", " + m.Where + "] " + m.Text).ToList();

	/// <summary>The last moments of her latest chats (her own and ones she was a guest in) and her latest talk, oldest first.</summary>
	private List<AquilaLocal.Companion.Living.StoryMoment> LastMomentsTimed(string personaId, string name, int count)
	{
		List<AquilaLocal.Companion.Living.StoryMoment> moments = new List<AquilaLocal.Companion.Living.StoryMoment>();
		string userName = UserNameForCompanions();
		// Her own chats and the ones she was a guest in: the latest scene is wherever she last was.
		foreach (ChatSession chat in ScenesOf(personaId, 3, calls: true))
		{
			string with = (chat.IsCall ? "on a call " : "") + (chat.PersonaId == personaId ? "with " + userName : "with " + userName + " and " + chat.PersonaName + ", in " + chat.PersonaName + "'s place in the story");
			foreach (Turn t in TurnsSeenBy(chat, personaId).Where((Turn t) => t.Status == "complete").TakeLast(count))
			{
				if (!t.Unprompted && t.User.Trim().Length > 0)
				{
					moments.Add(new AquilaLocal.Companion.Living.StoryMoment(t.Created, with, userName + ": " + Squeeze(ThoughtMarkup.StripThoughts(Attachments.VisibleText(t)), 400)));
				}
				if (t.Answer.Trim().Length > 0)
				{
					moments.Add(new AquilaLocal.Companion.Living.StoryMoment(t.AnsweredAt ?? t.Created, with, (t.ByGuest ? t.SpeakerName : chat.PersonaName.Length > 0 ? chat.PersonaName : name) + ": " + Squeeze(ThoughtMarkup.StripThoughts(AquilaLocal.Companion.Garble.ForHistory(t.Answer, t.User)), 500)));
				}
			}
		}
		Meetup? talk = Meetups.Latest(personaId);
		if (talk != null)
		{
			foreach (MeetupLine l in TalkLog.Last(talk.Id, count))
			{
				string where = "with " + talk.NameOf(talk.Other(personaId)) + ", " + MeetupModes.Words(l.Mode);
				moments.Add(new AquilaLocal.Companion.Living.StoryMoment(l.At, where, l.Kind == "said" ? l.SpeakerName + ": " + Squeeze(ThoughtMarkup.StripThoughts(l.Text), 400) : "(" + l.Text + ")"));
			}
		}
		return moments.OrderBy((AquilaLocal.Companion.Living.StoryMoment x) => x.At).TakeLast(count * 2).ToList();
	}

	private static string Squeeze(string text, int max)
	{
		string t = System.Text.RegularExpressions.Regex.Replace(text ?? "", @"\s+", " ").Trim();
		return t.Length <= max ? t : t.Substring(0, max) + "…";
	}

	/// <summary>Where she is now: kept if it's fresh and nothing happened since, otherwise worked out from her last moments.</summary>
	private async Task<Whereabouts?> WhereNowAsync(string personaId, string name, DateTimeOffset now, CancellationToken ct)
	{
		Whereabouts? before = Whereabouts.Get(personaId);
		DateTimeOffset lastChat = ScenesOf(personaId, 1).Select((ChatSession c) => SceneTimeOf(c, personaId)).DefaultIfEmpty(DateTimeOffset.MinValue).Max();
		if (before != null && now - before.At < TimeSpan.FromMinutes(45) && before.At > lastChat && (before.Until == null || before.Until > now))
		{
			return before;
		}
		CompanionRuntime runtime = companion.Open(personaId);
		string day = "";
		try
		{
			day = Today.Load(personaId, now)?.Line(now) ?? "";
		}
		catch (Exception ex) when (ex is IOException || ex is PersonaConfigException || ex is JsonException)
		{
		}
		string answer = await AskInnerLifeAsync(StoryOf.None, WhereaboutsPrompt.System(name, runtime.Config.Gender), WhereaboutsPrompt.User(name, before, day, LastMoments(personaId, name, 5), now), ct, 300, 0.5);
		Whereabouts? found = WhereaboutsPrompt.Parse(answer, personaId, now, "worked out");
		if (found == null)
		{
			return before;
		}
		if (before != null && before.OutNow(now))
		{
			found.OutWithId = before.OutWithId;
			found.OutWithName = before.OutWithName;
		}
		Whereabouts.Set(found);
		return found;
	}

	/// <summary>What the narrator saw: where they are, how they feel about each other, a photo, a change in their story.</summary>
	private async Task ApplyReadAsync(Meetup m, MeetupRead read, CancellationToken ct)
	{
		DateTimeOffset now = DateTimeOffset.Now;
		bool metUp = read.Together && !m.Together;
		m.Together = read.Together;
		m.Mode = read.Mode;
		if (read.Place.Length > 0)
		{
			m.Place = read.Place;
		}
		if (read.Doing.Length > 0)
		{
			m.Doing = read.Doing;
		}
		if (read.Until != null)
		{
			m.Until = read.Until;
		}
		if (read.Summary.Length > 0)
		{
			m.Summary = read.Summary;
		}
		if (metUp)
		{
			m.ToldYou = false;
			TalkLog.Append(new MeetupLine { At = now, MeetupId = m.Id, Kind = "narration", Text = m.AName + " and " + m.BName + " meet up" + (m.Place.Length > 0 ? " at " + m.Place : "") + ".", Mode = m.Mode });
		}
		foreach ((string id, string otherId) in new[] { (m.A, m.B), (m.B, m.A) })
		{
			Whereabouts w = Whereabouts.Get(id) ?? new Whereabouts { PersonaId = id };
			if (m.Together)
			{
				w.Where = m.Place.Length > 0 ? m.Place : w.Where;
				w.With = m.NameOf(otherId);
				w.OutWithId = otherId;
				w.OutWithName = m.NameOf(otherId);
				w.Until = m.Until;
				w.Busy = false;
			}
			if (read.Doing.Length > 0)
			{
				w.Doing = read.Doing;
			}
			w.At = now;
			w.Source = "talk with " + m.NameOf(otherId);
			Whereabouts.Set(w);
		}
		Meetups.Save();
		Drift(m.A, m.AName, m.B, m.BName, read.AToB, read, now);
		Drift(m.B, m.BName, m.A, m.AName, read.BToA, read, now);
		if (read.StoryChange.Length > 0)
		{
			RecordStoryChange(m, read.StoryChange, now);
		}
		if (read.Arranged && !m.Together)
		{
			RecordPlan(m, read, now);
		}
		if (m.Together && !m.ToldYou && m.Place.Length > 0)
		{
			m.ToldYou = true;
			Meetups.Save();
			await TellYouTheyreOutAsync(m, ct);
		}
		if (read.Picture.Length > 0 && m.Pictures < MeetupRules.MaxPicturesPerTalk && m.Together && settings.Pictures.Enabled)
		{
			try
			{
				string file = await MeetupPictureAsync(m, read.Picture, ct);
				m.Pictures++;
				Meetups.Save();
				TalkLog.Append(new MeetupLine { At = DateTimeOffset.Now, MeetupId = m.Id, Kind = "picture", Text = read.Picture, Picture = file, Mode = m.Mode });
			}
			catch (OperationCanceledException)
			{
				throw;
			}
			catch (Exception ex) when (ex is IOException || ex is InvalidOperationException || ex is HttpRequestException || ex is UnauthorizedAccessException || ex is JsonException || ex is AppearanceCardUnavailableException || ex is PersonaConfigException)
			{
				// No photo this time; the talk goes on.
				TalkLog.Append(new MeetupLine { At = DateTimeOffset.Now, MeetupId = m.Id, Kind = "narration", Text = "(A photo couldn't be made: " + ex.Message + ")", Mode = m.Mode });
			}
		}
	}

	/// <summary>How she feels about the other moves by at most a point a day (three for something huge), and is listed so you can undo it.</summary>
	private void Drift(string from, string fromName, string to, string toName, int change, MeetupRead read, DateTimeOffset now)
	{
		string label = read.Label.Trim();
		if (change == 0 && label.Length == 0)
		{
			return;
		}
		Relationships.Reload();
		Changes.Reload();
		int old = Relationships.ScoreOf(from, to);
		string oldLabel = Relationships.LabelOf(from, to);
		int score = MeetupRules.Clamp(old, change, read.Extreme, Changes.ChangedToday(from, to, now));
		string newLabel = label.Length > 0 ? label : oldLabel;
		if (score == old && string.Equals(newLabel, oldLabel, StringComparison.OrdinalIgnoreCase))
		{
			return;
		}
		Relationships.Set(from, to, score, newLabel, now);
		Relationships.Save();
		Changes.Feelings.Add(new RelationshipChange { At = now, From = from, FromName = fromName, To = to, ToName = toName, Old = old, New = score, OldLabel = oldLabel, NewLabel = newLabel, Why = read.Why, Source = "talking with " + toName + (read.Extreme ? " (something big happened)" : "") });
		Changes.Save();
	}

	/// <summary>Something that changes their story: it's theirs to decide, so it stands, but you're told and can undo it.</summary>
	private void RecordStoryChange(Meetup m, string text, DateTimeOffset now)
	{
		Changes.Reload();
		if (Changes.Story.Any((StoryChange s) => s.MeetupId == m.Id && string.Equals(s.Text, text, StringComparison.OrdinalIgnoreCase)))
		{
			return;
		}
		StoryChange change = new StoryChange { At = now, Text = text, MeetupId = m.Id, PersonaIds = new List<string> { m.A, m.B }, Names = new List<string> { m.AName, m.BName } };
		foreach (string id in change.PersonaIds)
		{
			try
			{
				CompanionRuntime runtime = companion.Open(id);
				change.Memories[id] = runtime.Store.AddMemory(MemoryLayers.Facts, now.ToLocalTime().ToString("MMM d", CultureInfo.InvariantCulture) + ": " + text, MemoryAuthors.Persona, "decided with " + m.NameOf(m.Other(id)) + " while " + UserNameForCompanions() + " was away", now);
			}
			catch (Exception ex) when (ex is PersonaConfigException || ex is IOException || ex is ArgumentException || ex is Microsoft.Data.Sqlite.SqliteException)
			{
			}
		}
		Changes.Story.Add(change);
		Changes.Save();
		TalkLog.Append(new MeetupLine { At = now, MeetupId = m.Id, Kind = "narration", Text = "Story change: " + text, Mode = m.Mode });
		Dispatcher.InvokeAsync(delegate
		{
			Notice(m.AName + " and " + m.BName + ": " + text + " (You can undo it under Relationships on " + m.AName + "'s card.)");
		});
	}

	/// <summary>Takes back a story change: the memory goes, and each is told it didn't happen.</summary>
	private void UndoStoryChange(StoryChange change)
	{
		DateTimeOffset now = DateTimeOffset.Now;
		foreach (string id in change.PersonaIds)
		{
			try
			{
				CompanionRuntime runtime = companion.Open(id);
				if (change.Memories.TryGetValue(id, out long entry))
				{
					runtime.Store.Supersede(entry, "", MemoryAuthors.Operator, "undone by " + UserNameForCompanions(), now);
				}
				runtime.Store.AddMemory(MemoryLayers.Facts, "Correction: this didn't happen after all, it's not part of your story: " + change.Text, MemoryAuthors.Operator, "undone by " + UserNameForCompanions(), now);
			}
			catch (Exception ex) when (ex is PersonaConfigException || ex is IOException || ex is ArgumentException || ex is InvalidOperationException || ex is Microsoft.Data.Sqlite.SqliteException)
			{
				Notice("Couldn't undo it for everyone: " + ex.Message);
			}
		}
		change.Undone = true;
		Changes.Save();
	}

	/// <summary>Each lets you know in your chat that she's out with the other (a text from her, or a line of narration).</summary>
	private async Task TellYouTheyreOutAsync(Meetup m, CancellationToken ct)
	{
		string userName = UserNameForCompanions();
		foreach (string id in new[] { m.A, m.B })
		{
			ChatSession? chat = LatestChatWith(id);
			if (chat == null || chat.IsCall)
			{
				continue;
			}
			string name = m.NameOf(id);
			string other = m.NameOf(m.Other(id));
			CompanionRuntime runtime = companion.Open(id);
			string last = string.Join("\n", chat.Turns.Where((Turn t) => t.Status == "complete").TakeLast(3).Select((Turn t) => (t.Unprompted ? "" : userName + ": " + Squeeze(ThoughtMarkup.StripThoughts(t.User), 300) + "\n") + name + ": " + Squeeze(ThoughtMarkup.StripThoughts(AquilaLocal.Companion.Garble.ForHistory(t.Answer, t.User)), 300)));
			string user = "[Who " + name + " is]\n" + runtime.Config.PersonalitySheet + "\n\n[The person " + name + " chats with: " + userName + "]\n[Going out: with " + other + (m.Place.Length > 0 ? " to " + m.Place : "") + (m.Doing.Length > 0 ? ", " + m.Doing : "") + (m.Until is DateTimeOffset u ? ", until about " + u.ToLocalTime().ToString("h:mm tt", CultureInfo.InvariantCulture) : "") + "]\n" + (last.Length > 0 ? "[Their last messages]\n" + last + "\n[End]" : "");
			(string kind, string message) = MeetupPrompt.ParseAway(await AskInnerLifeAsync(new StoryOf(id, name), MeetupPrompt.AwaySystem(name, runtime.Config.Gender), user, ct, 300, 0.8));
			if (message.Length == 0)
			{
				continue;
			}
			string answer = kind == "narration" ? "<action>" + message + "</action>" : message;
			DateTimeOffset now = DateTimeOffset.Now;
			await Dispatcher.InvokeAsync(delegate
			{
				Turn turn = new Turn { User = "", Unprompted = true, Answer = answer, Status = "complete", AnsweredAt = now };
				chat.Turns.Add(turn);
				chat.Updated = now;
				try
				{
					store.SaveChat(chat);
				}
				catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
				{
					Notice("The chat couldn't be saved: " + ex.Message);
				}
				if (current == chat)
				{
					RenderChat();
				}
				RefreshChatRows();
			});
			try
			{
				runtime.Memory.Add(chat.Id, chat.Turns.Last().Id, now, "[You let " + userName + " know you're going out with " + other + "]", answer);
			}
			catch (Exception ex) when (ex is PersonaConfigException || ex is IOException || ex is Microsoft.Data.Sqlite.SqliteException)
			{
			}
		}
	}

	/// <summary>A photo of the two of them together, painted while you're away.</summary>
	private async Task<string> MeetupPictureAsync(Meetup m, string moment, CancellationToken ct)
	{
		string model = settings.Pictures.Model;
		(bool ready, string problem) = PictureDrawer.Kit.Check(model);
		if (!ready)
		{
			throw new InvalidOperationException(problem);
		}
		SetLivingStatus(m.AName + " and " + m.BName + ": taking a photo…");
		CompanionRuntime runtime = companion.Open(m.A);
		string? appearance;
		try
		{
			appearance = AppearanceCaption.For(m.AName, runtime.Store.ReadAppearance());
		}
		catch (AppearanceCardUnavailableException)
		{
			appearance = CompanionHost.Looks(runtime);
		}
		List<string> references = settings.Pictures.UseReferences
			? AquilaLocal.Companion.Pictures.PictureFiles.References(companion.Folder(m.A)).Take(AquilaLocal.Companion.Pictures.PictureCommand.MaxReferences).ToList()
			: new List<string>();
		AquilaLocal.Companion.Pictures.PictureRequest request = new AquilaLocal.Companion.Pictures.PictureRequest(
			moment + " " + m.AName + " and " + m.BName + " together" + (m.Place.Length > 0 ? " at " + m.Place : "") + ", a candid photo of the moment.", true, "scene");
		string prompt = await WritePicturePromptAsync(request, Transcript(TalkLog.Last(m.Id, 6)), m.AName, appearance, references.Count > 0, m.Place, ct, runtime.Config.Gender, model, null, PeopleFor(new[] { m.B }));
		return await DrawAsync(model, AquilaLocal.Companion.Pictures.PicturePrompt.WithReferences(prompt, references.Count), request.Size(), references, m.AName + " and " + m.BName, ct);
	}

	/// <summary>The talk is over: where each one goes next, and what they keep from it.</summary>
	private async Task EndMeetupAsync(Meetup m, string why, CancellationToken ct, bool quiet)
	{
		if (m.Ended)
		{
			return;
		}
		DateTimeOffset now = DateTimeOffset.Now;
		m.Ended = true;
		m.LastAt = m.Lines > 0 ? m.LastAt : now;
		Meetups.Save();
		TalkLog.Append(new MeetupLine { At = now, MeetupId = m.Id, Kind = "end", Text = (m.Together ? m.AName + " and " + m.BName + " part ways." : m.Mode == MeetupModes.Text ? "They stop texting." : "They hang up.") + (why.Length > 0 ? " " + why : ""), Mode = m.Mode });
		foreach (string id in new[] { m.A, m.B })
		{
			Whereabouts? w = Whereabouts.Get(id);
			if (w != null && w.OutWithId.Length > 0)
			{
				w.OutWithId = "";
				w.OutWithName = "";
				w.With = "";
				w.At = now;
				Whereabouts.Set(w);
			}
		}
		if (quiet || m.Lines == 0)
		{
			return;
		}
		// Each goes over the talk and keeps what matters, like after a chat with you.
		foreach (string id in new[] { m.A, m.B })
		{
			try
			{
				CompanionRuntime runtime = companion.Open(id);
				SetLivingStatus(m.NameOf(id) + " is thinking back over the talk with " + m.NameOf(m.Other(id)) + "…");
				Summarizer summarizer = CompanionHost.SummarizerFor(runtime, engine, Math.Min(settings.Context, engine.SlotContext ?? settings.Context));
				await summarizer.NoteAsync(now, ct);
			}
			catch (OperationCanceledException)
			{
				throw;
			}
			catch (Exception ex) when (ex is IOException || ex is PersonaConfigException || ex is HttpRequestException || ex is InvalidOperationException || ex is JsonException || ex is Microsoft.Data.Sqlite.SqliteException)
			{
				LivingProblem(m.NameOf(id) + "'s memory of the talk couldn't be saved: " + ex.Message);
			}
		}
		SetLivingStatus(m.AName + " and " + m.BName + " talked (" + m.Lines + " lines) at " + m.StartedAt.ToLocalTime().ToString("h:mm tt", CultureInfo.InvariantCulture) + ".");
	}

	/// <summary>For her chat with you: where she is, and what she's been up to with the others since you last talked.</summary>
	private string MeetupNoteFor(ChatSession session, string personaId, Turn? now)
	{
		if (personaId.Length == 0)
		{
			return "";
		}
		try
		{
			DateTimeOffset at = DateTimeOffset.Now;
			Turn? before = session.Turns.LastOrDefault((Turn t) => t != now && t.Status == "complete" && !t.Unprompted);
			DateTimeOffset since = before?.AnsweredAt ?? before?.Created ?? DateTimeOffset.MinValue;
			Whereabouts.Reload();
			Meetups.Reload();
			Whereabouts? w = Whereabouts.Get(personaId);
			if (w != null && !(w.At > since || w.OutNow(at)))
			{
				w = null;
			}
			Meetup? latest = Meetups.Latest(personaId);
			List<MeetupLine> tail = latest != null && latest.LastAt > since ? TalkLog.Last(latest.Id, 4) : new List<MeetupLine>();
			string commitments = CommitmentsLine(personaId);
			string forYou = MeetupPrompt.ForYourChat(personaId, UserNameForCompanions(), w, latest, tail, since, at);
			return (forYou + (forYou.Length > 0 && commitments.Length > 0 ? "\n" : "") + commitments).Trim();
		}
		catch (Exception ex) when (ex is PersonaConfigException || ex is IOException || ex is UnauthorizedAccessException)
		{
			return "";
		}
	}

	/// <summary>Her relationships (card menu): change, add or remove them, and undo what changed on its own.</summary>
	private void OpenRelationships(string personaId, string name)
	{
		List<InviteWindow.Party> everyone = new List<InviteWindow.Party>();
		try
		{
			string userName = UserNameForCompanions();
			everyone.Add(new InviteWindow.Party(RelationshipBook.UserId, userName == "You" ? "You" : userName + " (you)", YourPicture()));
			foreach (PersonaEntry p in companion.Registry.Load().Companions.Where((PersonaEntry p) => p.Id != personaId && companion.IsSetUp(p.Id)))
			{
				everyone.Add(new InviteWindow.Party(p.Id, p.Name, GuestPicture(p.Id)));
			}
			Relationships.Reload();
			Changes.Reload();
		}
		catch (Exception ex) when (ex is PersonaConfigException || ex is IOException || ex is UnauthorizedAccessException)
		{
			Notice("Couldn't open the relationships: " + ex.Message);
			return;
		}
		RelationshipsWindow window = new RelationshipsWindow(Relationships, Changes, personaId, name, everyone, UndoStoryChange) { Owner = this };
		window.ShowDialog();
		RefreshGuests();
	}

	/// <summary>Her talks with the other companions, by day.</summary>
	private void OpenTalks(string personaId, string name)
	{
		try
		{
			Meetups.Reload();
		}
		catch (PersonaConfigException ex)
		{
			Notice(ex.Message);
			return;
		}
		new TalksWindow(TalkLog, Meetups, personaId, name) { Owner = this }.ShowDialog();
	}

	/// <summary>"Out with Tanya until 1:30 PM", for the avatar pane.</summary>
	private string OutStatus(string personaId)
	{
		try
		{
			Whereabouts? w = Whereabouts.Get(personaId);
			DateTimeOffset now = DateTimeOffset.Now;
			return w != null && w.OutNow(now) ? "Out with " + w.OutWithName + (w.Until is DateTimeOffset u ? " until " + u.ToLocalTime().ToString("h:mm tt", CultureInfo.InvariantCulture) : "") : "";
		}
		catch (Exception ex) when (ex is PersonaConfigException || ex is IOException)
		{
			return "";
		}
	}
}
