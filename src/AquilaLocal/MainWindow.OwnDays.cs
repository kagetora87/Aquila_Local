using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using AquilaLocal.Companion;
using AquilaLocal.Companion.Group;
using AquilaLocal.Companion.Living;

namespace AquilaLocal;

/// <summary>
/// Their own days: while you're away, a companion goes after what she wants (her pursuits, drawn from her drives,
/// personality, interests and what's come up in talks). An outing is planned, rolled for how it goes, and written as
/// a real event with consequences: progress, drives met, mood, people and places she'll remember, new interests.
/// Changes apply by themselves and show up in "Her life" on her card, with an undo.
/// </summary>
public partial class MainWindow
{
	private LifeStore Life => new LifeStore(companion.LivingRoot);

	private WorkStore WorkShelf => new WorkStore(companion.LivingRoot);

	/// <summary>Night outings are rare: of the night turns, this share checks whether she wakes and gets up.</summary>
	private const double NightOutingShare = 0.2;

	/// <summary>Her life book, with her old projects brought in the first time.</summary>
	private LifeBook LoadLife(string personaId)
	{
		LifeBook book = Life.Load(personaId);
		if (!book.ProjectsImported)
		{
			OwnDays.ImportProjects(book, ProjectStore.Load(personaId));
			Life.Save(personaId, book);
		}
		return book;
	}

	/// <summary>The lines about her own life for her next message (or a talk with another companion), or "".</summary>
	private string OwnLifeLine(string personaId)
	{
		if (!settings.Living.OwnDays)
		{
			return "";
		}
		try
		{
			DateTimeOffset now = DateTimeOffset.Now;
			string life = OwnDays.ChatLine(LoadLife(personaId), Life.Recent(personaId, now, 2), now);
			string works = Works.ChatLine(WorkShelf.All(personaId), now);
			return (life + (life.Length > 0 && works.Length > 0 ? "\n" : "") + works).Trim();
		}
		catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is PersonaConfigException || ex is JsonException)
		{
			return "";
		}
	}

	/// <summary>True if this turn of hers went to an outing (or tried to, and the reason is in the status).</summary>
	private async Task<bool> MaybeOutingAsync(string personaId, string name, bool away, bool night, DateTimeOffset now)
	{
		if (!settings.Living.OwnDays || livingRunning)
		{
			return false;
		}
		List<Outing> recent;
		try
		{
			recent = Life.Recent(personaId, now, 2);
		}
		catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is PersonaConfigException)
		{
			LivingProblem(ex.Message);
			return false;
		}
		if (!OwnDays.Due(recent, now, night) || Random.Shared.NextDouble() >= (night ? OwnDays.NightChance : OwnDays.DayChance))
		{
			return false;
		}
		if (StillWithYou(personaId, now))
		{
			// You were with her moments ago: a few minutes away from the app doesn't end the scene.
			return false;
		}
		await OutingAsync(personaId, name, away, night);
		return true;
	}

	private async Task<Outing?> OutingAsync(string personaId, string name, bool away, bool night)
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
			CompanionRuntime runtime = companion.Open(personaId);
			PersonaConfig config = runtime.Config;
			string gender = config.Gender;
			SetLivingStatus(night ? name + " woke up in the night…" : name + " is deciding what to do with " + Genders.Possessive(gender) + " day…");
			if (!night)
			{
				await EnsureTodayAsync(personaId, ct);
			}
			Dictionary<string, DriveValue> drives = runtime.Store.ReadDrives(config.Drives.Select((DriveSpec d) => d.Name));
			foreach (DriveChange change in DriveEngine.Tick(config, drives, runtime.Store.LastTick, now))
			{
				drives[change.Drive] = drives[change.Drive] with { Value = change.New };
			}
			string top = DriveEngine.TopDrive(config, drives);
			// Who can't be part of their own time: you (by the name they call you) and the other companions.
			List<string> absent = CompanionNames().Where(((string Id, string Name) c) => c.Id != personaId).Select(((string Id, string Name) c) => c.Name).Prepend(UserNameForCompanions()).Where((string n) => n != "You").ToList();
			LifeBook book = LoadLife(personaId);
			List<Outing> recent = Life.Recent(personaId, now, 4);
			DailyState? today = Today.Load(personaId, now);
			MoodState? moodNow = companion.Moods.Current(personaId);
			string moodText = moodNow == null ? "" : moodNow.Word + ", " + MoodRules.Decayed(moodNow, now).ToString("0") + "/10" + (moodNow.Why.Length > 0 ? " (" + moodNow.Why + ")" : "");
			List<string> thoughts = Journal.Read(personaId).Where((JournalEntry e) => e.Kind != ThoughtKinds.Outing && now - e.At < TimeSpan.FromDays(2)).Select((JournalEntry e) => e.Text).TakeLast(4).ToList();
			List<string> talks = new List<string>();
			try
			{
				Meetups.Reload();
				talks = Meetups.All.Where((Meetup m) => m.Has(personaId) && m.Summary.Length > 0 && now - m.LastAt < TimeSpan.FromDays(3)).OrderBy((Meetup m) => m.LastAt)
					.Select((Meetup m) => "With " + m.NameOf(m.Other(personaId)) + ": " + m.Summary).ToList();
			}
			catch (PersonaConfigException)
			{
			}
			string commitments = CommitmentsLine(personaId);
			if (commitments.Length > 0)
			{
				talks.Add(commitments);
			}
			talks.AddRange(LastMoments(personaId, name, 3).Select((string l) => "Latest moment " + l));
			List<string> withYou = runtime.Store.RecentExchanges(10).Where((Exchange e) => !InnerLife.IsThought(e)).TakeLast(6)
				.Select((Exchange e) => "They said: " + e.User.Truncate(220) + " / You said: " + ThoughtMarkup.Plain(e.Reply).Truncate(220)).ToList();
			// Where she really is now (worked out again if a chat or talk moved on since), so the day carries on from there.
			string whereNow = "";
			try
			{
				whereNow = (await WhereNowAsync(personaId, name, now, ct))?.Line(now) ?? "";
			}
			catch (Exception ex) when (ex is IOException || ex is PersonaConfigException || ex is JsonException || ex is HttpRequestException)
			{
			}
			string context = OwnDays.Context(config.PersonalitySheet, ContextInjector.DriveBlock(config, drives, top), top, today?.Line(now) ?? "", moodText, book, recent,
				thoughts, talks, withYou, whereNow, now, ReadingPlanLine(personaId),
				(Pursuit p) => OwnDays.AimsAt(p.Title + " \n " + p.Want, absent) != null);
			bool canLookUp = settings.Living.WebLookups && !night;
			// Where your last scene left her: she starts from there, or stays if she wouldn't leave.
			try
			{
				LastScene? scene = await ReadLastSceneAsync(personaId, name, now, night, ct);
				if (scene != null && !scene.CanLeave)
				{
					SetLivingStatus(name + " stayed where your last scene left off" + (scene.Why.Length > 0 ? ": " + scene.Why : "."));
					return null;
				}
				if (scene != null && scene.State.Length > 0)
				{
					context += LastSceneNote(scene, UserNameForCompanions());
				}
			}
			catch (Exception ex) when (ex is JsonException || ex is HttpRequestException || ex is IOException)
			{
				// Can't tell where things stand: better she stays than walks out of a scene.
				SetLivingStatus(name + " stayed in (couldn't tell how your last scene left off: " + ex.Message.Truncate(120) + ").");
				return null;
			}

			OutingPlan plan = OwnDays.ParsePlan(await AskInnerLifeAsync(new StoryOf(personaId, name), OwnDays.PlanPrompt(name, night, canLookUp, gender), context + "\nReturn the JSON now.", ct, 500, 0.95), book, now)
				?? throw new InvalidDataException("the chat model's plan for " + name + "'s day wasn't usable.");
			// Their own time is theirs: an outing can't be about going to you or another companion. One more try, then they stay in.
			string? aimsAt = OwnDays.PlanAimsAt(plan, plan.NewPursuit ?? book.Find(plan.PursuitId), absent);
			if (aimsAt != null)
			{
				plan = OwnDays.ParsePlan(await AskInnerLifeAsync(new StoryOf(personaId, name), OwnDays.PlanPrompt(name, night, canLookUp, gender), context + OwnDays.NotAbout(aimsAt) + "\nReturn the JSON now.", ct, 500, 0.9), book, now)
					?? throw new InvalidDataException("the chat model's plan for " + name + "'s day wasn't usable.");
				aimsAt = OwnDays.PlanAimsAt(plan, plan.NewPursuit ?? book.Find(plan.PursuitId), absent);
				if (aimsAt != null)
				{
					SetLivingStatus(name + " stayed in: what " + Genders.Subject(gender) + " wanted today was about " + aimsAt + ", and that's for your chats, not an outing.");
					return null;
				}
			}
			// Something new to go after has to fit who they are (their background, work, personality), not come from nowhere.
			if (plan.NewPursuit != null && !await FitsWhoTheyAreAsync(personaId, name, config.PersonalitySheet, book, "pursuit", plan.NewPursuit.Title, plan.NewPursuit.Want, ct))
			{
				string misfit = plan.NewPursuit.Title;
				plan = OwnDays.ParsePlan(await AskInnerLifeAsync(new StoryOf(personaId, name), OwnDays.PlanPrompt(name, night, canLookUp, gender), context + "\n\nYour last idea, \u201C" + misfit + "\u201D, isn't really you: nothing in your life points that way. Pick one of your own pursuits, or something new that grows out of who you already are." + "\nReturn the JSON now.", ct, 500, 0.9), book, now)
					?? throw new InvalidDataException("the chat model's plan for " + name + "'s day wasn't usable.");
				if (OwnDays.PlanAimsAt(plan, plan.NewPursuit ?? book.Find(plan.PursuitId), absent) != null)
				{
					SetLivingStatus(name + " stayed in today.");
					return null;
				}
				if (plan.NewPursuit != null && !await FitsWhoTheyAreAsync(personaId, name, config.PersonalitySheet, book, "pursuit", plan.NewPursuit.Title, plan.NewPursuit.Want, ct))
				{
					plan = plan with { NewPursuit = null, PursuitId = "" };
				}
			}
			Outing outing = new Outing
			{
				PersonaId = personaId,
				At = now,
				Night = night,
				Intent = plan.Intent,
				Place = plan.Place,
				Outcome = Outcomes.Roll(Random.Shared.NextDouble(), today?.Energy ?? 5),
				Surprise = Random.Shared.NextDouble() < OwnDays.SurpriseChance
			};
			Pursuit? pursuit = plan.NewPursuit ?? book.Find(plan.PursuitId);
			string found = "";
			if (canLookUp && plan.LookUp.Length > 0)
			{
				SetLivingStatus(name + " is looking up “" + plan.LookUp + "”…");
				(string text, string problem) = await LivingLookUpAsync(plan.LookUp, outing.Lookups, ct);
				found = text;
				if (text.Length == 0)
				{
					outing.Note = "The lookup didn't work: " + problem;
				}
			}
			SetLivingStatus(name + (night ? " is up in the night: " : " is out: ") + plan.Intent.Truncate(80));
			// Where she is while it happens, so a call or a chat finds her there.
			try
			{
				Whereabouts.Set(OwnDays.Whereabouts(personaId, outing, plan.With, now));
			}
			catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
			{
			}
			string liveUser = OwnDays.LiveUser(context, plan, pursuit, found);
			string livePrompt = OwnDays.LivePrompt(name, night, outing.Outcome, outing.Surprise, gender);
			OutingResult result = OwnDays.ParseResult(await AskInnerLifeAsync(new StoryOf(personaId, name), livePrompt, liveUser, ct, 1400, 0.95), now)
				?? OwnDays.ParseResult(await AskInnerLifeAsync(new StoryOf(personaId, name), livePrompt, liveUser, ct, 1400, 0.8), now)
				?? throw new InvalidDataException("the chat model's account of " + name + "'s outing wasn't usable.");
			if (result.NewInterest.Length > 1 && !await FitsWhoTheyAreAsync(personaId, name, config.PersonalitySheet, book, "interest", result.NewInterest, result.NewInterestWhy, ct))
			{
				result = result with { NewInterest = "", NewInterestWhy = "" };
			}
			if (result.NextPursuit != null && !await FitsWhoTheyAreAsync(personaId, name, config.PersonalitySheet, book, "pursuit", result.NextPursuit.Title, result.NextPursuit.Want, ct))
			{
				result = result with { NextPursuit = null };
			}
			outing.Scene = result.Scene;
			outing.Summary = result.Summary;
			outing.MoodWord = result.MoodWord;
			outing.MoodStrength = result.MoodStrength;
			outing.MoodWhy = result.MoodWhy;
			ct.ThrowIfCancellationRequested();

			// From here on it's real.
			List<LifeChange> changes = OwnDays.Apply(book, plan, result, outing, now, name);
			pursuit = book.Find(outing.PursuitId);
			if (result.DriveMet && outing.Outcome != Outcomes.Setback && pursuit != null && config.Drives.FirstOrDefault((DriveSpec d) => string.Equals(d.Name, pursuit.Drive, StringComparison.OrdinalIgnoreCase)) is DriveSpec spec)
			{
				DriveValue before = runtime.Store.ReadDrives(new[] { spec.Name })[spec.Name];
				double after = DriveEngine.Satisfied(spec, before.Value);
				if (Math.Abs(after - before.Value) > 1e-9)
				{
					runtime.Store.Apply(new[] { new DriveChange(spec.Name, before.Value, after, "her own day: " + result.Summary.Truncate(120)) }, now);
					outing.Consequences.Add(spec.Name + " met");
				}
			}
			foreach (LifeChange c in changes.Where((LifeChange c) => c.Kind != LifeChanges.InterestFaded))
			{
				c.MemoryId = runtime.Store.AddMemory(MemoryLayers.Facts, "My own life, " + now.ToLocalTime().ToString("MMM d") + ": " + c.Text, MemoryAuthors.Persona, "her own day", now);
			}
			Life.Save(personaId, book);
			// Whatever the pursuit produces (if anything), she writes the real thing, building on what's there.
			Work? work = null;
			WorkPiece? piece = null;
			WorkSession? made = null;
			if (pursuit != null)
			{
				try
				{
					SetLivingStatus(name + " is working on what " + Genders.Subject(gender) + " makes for " + pursuit.Title.Truncate(60) + "…");
					work = WorkShelf.Load(personaId, pursuit.Id);
					made = Works.Parse(await AskInnerLifeAsync(new StoryOf(personaId, name), Works.Prompt(name, outing.Outcome, gender), Works.User(config.PersonalitySheet, pursuit, work, result.Scene, found), ct, 1600, 0.9));
					if (made != null)
					{
						work ??= new Work { PursuitId = pursuit.Id, Started = now };
						piece = Works.Add(work, made, now);
						WorkShelf.Save(personaId, work);
						outing.Consequences.Add((made.Revises.Length > 0 ? "Reworked " : "Made ") + "“" + piece.Heading + "” for “" + work.Title + "”");
						if (made.Share)
						{
							// What she wants you to see also waits for you in the Playground, whether or not she can message you now.
							LeaveWorkForYou(personaId, name, work, piece, made.ShareWhy);
							outing.Consequences.Add("Left it for you in the Playground");
						}
					}
				}
				catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is PersonaConfigException || ex is JsonException || ex is HttpRequestException || ex is InvalidOperationException)
				{
					outing.Note = (outing.Note + " What " + Genders.Subject(gender) + " made wasn't saved: " + ex.Message.Truncate(200)).Trim();
				}
			}
			if (result.MoodWord.Length > 0)
			{
				companion.Moods.Offer(personaId, new MoodState(result.MoodWord, result.MoodStrength, result.MoodWhy, now, MoodSources.Thought), now);
			}
			JournalEntry entry = new JournalEntry
			{
				PersonaId = personaId,
				At = now,
				Kind = ThoughtKinds.Outing,
				Text = result.Scene,
				Urge = result.Urge,
				MoodWord = result.MoodWord,
				MoodStrength = result.MoodStrength,
				MoodWhy = result.MoodWhy,
				Lookups = outing.Lookups,
				Note = (Outcomes.Words(outing.Outcome) + (outing.Surprise ? ", with a surprise" : "") + (outing.Consequences.Count > 0 ? ". " + string.Join("; ", outing.Consequences) : "") + ". " + outing.Note).Trim()
			};
			// A good or surprising outing gets a picture (one a day), painted only while you're away; a moment she'd
			// post to her feed gets one too (a few a day).
			int drawnToday = recent.Count((Outing o) => o.Picture.Length > 0 && OwnDays.Day(o.At) == OwnDays.Day(now));
			bool posting = result.PostCaption.Length > 0 && drawnToday < AquilaLocal.Companion.Pictures.Feed.PerDay;
			bool keepsake = (outing.Surprise || outing.Outcome is Outcomes.Good or Outcomes.Great or Outcomes.Setback) && drawnToday == 0;
			if (away && settings.Living.DrawDreams && result.PictureMoment.Length > 0 && (posting || keepsake))
			{
				try
				{
					List<string> with = posting ? FeedTagsFor(personaId, plan.With) : new List<string>();
					outing.Picture = await DrawOutingAsync(runtime, personaId, name, result, outing, ct, posting, with);
					entry.Picture = outing.Picture;
					if (posting)
					{
						PostToFeed(personaId, name, outing, result.PostCaption, with, now);
						outing.Consequences.Add("Posted it to " + Genders.Possessive(gender) + " feed");
					}
				}
				catch (Exception ex) when (ex is IOException || ex is PersonaConfigException || ex is HttpRequestException || ex is UnauthorizedAccessException || ex is InvalidOperationException)
				{
					outing.Note = (outing.Note + " The picture didn't work: " + ex.Message.Truncate(200)).Trim();
				}
				finally
				{
					PictureStatus(null);
				}
			}
			if (settings.Living.MessageFirst && away && made != null && made.Share && work != null && piece != null && WhyNotTell(personaId, now, settings.Living.Policy()) == null)
			{
				// She wants you to see what she made.
				SetLivingStatus(name + " is sharing something " + Genders.Subject(gender) + " made with you…");
				InnerThought told = new InnerThought(ThoughtKinds.Thought, piece.Heading + ": " + piece.Text, "", 1.0, made.ShareWhy);
				(ChatSession into, Turn turn) = await MessageFirstAsync(runtime, personaId, name, LatestChatWith(personaId), told, now - runtime.Store.LastInteraction, ct, Works.ShareCue(work, piece, made.ShareWhy, now),
					"[No message from them: you messaged them first, at " + now.ToString("h:mm tt") + ", to share “" + piece.Heading + "” from “" + work.Title + "”, which you made today]");
				piece.Shared = true;
				WorkShelf.Save(personaId, work);
				outing.Message = turn.Answer;
				outing.ChatId = into.Id;
				entry.Message = turn.Answer;
				entry.ChatId = into.Id;
			}
			else if (settings.Living.MessageFirst && away && result.Urge >= settings.Living.Policy().ReachOutAbove && WhyNotTell(personaId, now, settings.Living.Policy()) == null)
			{
				SetLivingStatus(name + " is writing to you…");
				InnerThought told = new InnerThought(ThoughtKinds.Thought, result.Summary, "", result.Urge, result.MessageIdea);
				string cue = "[No new message from them. It's " + now.ToString("dddd h:mm tt") + ". Something just happened in your own day: " + result.Summary
					+ (result.MessageIdea.Length > 0 ? " You want to tell them: " + result.MessageIdea + "." : "")
					+ " You decide to message them about it. Write only the message you send now: natural, in your usual style, the way you'd text someone about your day. Don't mention being prompted.]";
				(ChatSession into, Turn turn) = await MessageFirstAsync(runtime, personaId, name, LatestChatWith(personaId), told, now - runtime.Store.LastInteraction, ct, cue,
					"[No message from them: you messaged them first, at " + now.ToString("h:mm tt") + ", about your day: " + result.Summary + "]");
				outing.Message = turn.Answer;
				outing.ChatId = into.Id;
				entry.Message = turn.Answer;
				entry.ChatId = into.Id;
			}
			Life.Append(outing);
			InnerLife.Remember(runtime.Memory, entry);
			Journal.Append(entry);
			lastThought[personaId] = now;
			livingJitter.Remove(personaId);
			lastLivingProblem = "";
			ShowMood();
			List<LifeChange> shown = changes.Where((LifeChange c) => c.Kind is LifeChanges.NewInterest or LifeChanges.NewPursuit or LifeChanges.PursuitDone or LifeChanges.PursuitDropped).ToList();
			if (shown.Count > 0)
			{
				Notice(string.Join(" ", shown.Select((LifeChange c) => c.Text)) + " Look it over or undo it on " + Genders.Possessive(gender) + " card: " + name + "'s life.");
			}
			SetLivingStatus(name + (night ? " was up in the night at " : " went out at ") + now.ToString("h:mm tt") + ": " + result.Summary.Truncate(90));
			LivingChanged?.Invoke();
			return outing;
		}
		catch (OperationCanceledException)
		{
			SetLivingStatus(name + "'s outing was set aside because you came back.");
			return null;
		}
		catch (Exception ex) when (ex is IOException || ex is InvalidDataException || ex is PersonaConfigException || ex is HttpRequestException || ex is UnauthorizedAccessException || ex is InvalidOperationException || ex is JsonException || ex is DriveStateUnavailableException || ex is AppearanceCardUnavailableException || ex is ArgumentException)
		{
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

	/// <summary>Paints the most vivid moment of her outing, with her appearance and reference pictures.</summary>
	private async Task<string> DrawOutingAsync(CompanionRuntime runtime, string personaId, string name, OutingResult result, Outing outing, CancellationToken ct, bool selfie = false, List<string>? with = null)
	{
		with ??= new List<string>();
		string model = settings.Pictures.Model;
		(bool ready, string problem) = PictureDrawer.Kit.Check(model);
		if (!ready)
		{
			throw new InvalidOperationException(problem);
		}
		SetLivingStatus(name + "'s day: painting a moment from it.");
		string? appearance;
		try
		{
			appearance = AppearanceCaption.For(name, runtime.Store.ReadAppearance());
		}
		catch (AppearanceCardUnavailableException)
		{
			appearance = CompanionHost.Looks(runtime);
		}
		List<string> references = settings.Pictures.UseReferences
			? AquilaLocal.Companion.Pictures.PictureFiles.References(companion.Folder(personaId)).Take(AquilaLocal.Companion.Pictures.PictureCommand.MaxReferences).ToList()
			: new List<string>();
		AquilaLocal.Companion.Pictures.PictureRequest request = new AquilaLocal.Companion.Pictures.PictureRequest(
			(selfie ? "A photo " + name + " took to post on " + Genders.Possessive(runtime.Config.Gender) + " social feed (a selfie, or one taken of " + Genders.Object(runtime.Config.Gender) + "), during " + Genders.Possessive(runtime.Config.Gender) + " own day" : "A moment from " + name + "'s own day")
			+ (outing.Place.Length > 0 ? " at " + outing.Place : "") + ": " + result.PictureMoment
			+ (selfie && result.PostCaption.Length > 0 ? " Caption: " + result.PostCaption + "." : "")
			+ (result.MoodWord.Length > 0 ? " The feeling: " + result.MoodWord + "." : "") + " Realistic and true to the moment, as a photo of it would show it. The person " + name + " talks with is not there.",
			true, "scene");
		string prompt = await WritePicturePromptAsync(request, "", name, appearance, references.Count > 0, "during " + Genders.Possessive(runtime.Config.Gender) + " own day", ct, runtime.Config.Gender, model, null, PeopleFor(with));
		return await DrawAsync(model, AquilaLocal.Companion.Pictures.PicturePrompt.WithReferences(prompt, references.Count), request.Size(), references, name + " day", ct);
	}

	private void OpenLife(string personaId, string name)
	{
		if (companion == null)
		{
			return;
		}
		try
		{
			LoadLife(personaId);
		}
		catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is PersonaConfigException)
		{
			Notice(ex.Message);
			return;
		}
		new LifeWindow(Life, WorkShelf, personaId, name, GenderOf(personaId), delegate(long memoryId)
		{
			try
			{
				companion.Open(personaId).Store.Supersede(memoryId, "", MemoryAuthors.Operator, "undone by you in " + name + "'s life", DateTimeOffset.Now);
			}
			catch (Exception ex) when (ex is IOException || ex is PersonaConfigException || ex is InvalidOperationException || ex is Microsoft.Data.Sqlite.SqliteException)
			{
				Notice("The change was undone, but its memory couldn't be withdrawn: " + ex.Message);
			}
		})
		{
			Owner = this
		}.ShowDialog();
	}
}
