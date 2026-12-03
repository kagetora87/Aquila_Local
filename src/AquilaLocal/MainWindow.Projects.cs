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
/// Projects of her own: by day, about once a day, a thought slot goes to something she's working on (or to
/// starting something new). Each session goes into her journal and memory, she mentions it in chat when it fits,
/// and a real breakthrough may make her write to you.
/// </summary>
public partial class MainWindow
{
	private ProjectStore ProjectStore => new ProjectStore(companion.LivingRoot);

	/// <summary>True if she spent this thought on a project (or tried to and the reason is in the status).</summary>
	private async Task<bool> MaybeWorkOnProjectAsync(string personaId, string name, bool away, DateTimeOffset now)
	{
		List<Project> all = ProjectStore.Load(personaId);
		if (!Projects.WorkDue(all, now) || Random.Shared.NextDouble() >= Projects.WorkChance)
		{
			return false;
		}
		await WorkOnProjectAsync(personaId, name, away, all);
		return true;
	}

	private async Task WorkOnProjectAsync(string personaId, string name, bool away, List<Project> all)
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
			CompanionRuntime runtime = companion.Open(personaId);
			PersonaConfig config = runtime.Config;
			List<Project> active = all.Where((Project p) => p.Status == Projects.Active).ToList();
			JournalEntry entry = new JournalEntry { PersonaId = personaId, At = now, Kind = ThoughtKinds.Thought };
			InnerThought? thought = null;
			if (active.Count == 0)
			{
				SetLivingStatus(name + " is thinking about something to do of " + Genders.Possessive(config.Gender) + " own…");
				List<string> lately = runtime.Store.ActiveMemory().Select((AquilaLocal.Companion.MemoryEntry m) => m.Text).TakeLast(20).ToList();
				ProjectIdea? idea = Projects.ParseStart(await AskInnerLifeAsync(new StoryOf(personaId, name), Projects.StartPrompt(name, config.Gender), Projects.StartUser(config.PersonalitySheet, lately, all), ct, maxTokens: 400, temperature: 0.9));
				if (idea == null)
				{
					// Nothing felt right today: an ordinary thought instead, next time.
					lastThought[personaId] = now;
					SetLivingStatus(name + " thought about starting something, but nothing felt right yet.");
					return;
				}
				all.Add(new Project { Title = idea.Title, Why = idea.Why, Started = now, Steps = { new ProjectStep(now, idea.FirstStep) } });
				entry.Text = "I started something of my own: " + idea.Title + ". " + idea.FirstStep;
				entry.Note = "New project" + (idea.Why.Length > 0 ? ": " + idea.Why : ".");
				entry.Urge = 0.5;
				thought = new InnerThought(ThoughtKinds.Thought, entry.Text, "", 0.5, "tell them about " + idea.Title);
			}
			else
			{
				Project p = active.OrderBy((Project x) => x.LastWorked).First();
				SetLivingStatus(name + " is working on " + p.Title + "…");
				bool canLookUp = settings.Living.WebLookups;
				ProjectSession? session = Projects.ParseWork(await AskInnerLifeAsync(new StoryOf(personaId, name), Projects.WorkPrompt(name, canLookUp, config.Gender), Projects.WorkUser(config.PersonalitySheet, p, now), ct, maxTokens: 400, temperature: 0.9));
				if (session == null)
				{
					throw new InvalidDataException("the chat model's answer about " + p.Title + " wasn't usable.");
				}
				if (canLookUp && session.LookUp.Length > 0)
				{
					// She looks something up for today's work (listed in her journal), then writes the session with it.
					SetLivingStatus(name + " is looking up “" + session.LookUp + "” for " + p.Title + "…");
					(string found, string problem) = await LivingLookUpAsync(session.LookUp, entry.Lookups, ct);
					if (found.Length > 0)
					{
						SetLivingStatus(name + " is reading about “" + session.LookUp + "” and working on " + p.Title + "…");
						session = Projects.ParseWork(await AskInnerLifeAsync(new StoryOf(personaId, name), Projects.WorkPrompt(name, canLookUp: false, config.Gender), Projects.WorkAfterLookUpUser(config.PersonalitySheet, p, now, session.LookUp, found), ct, maxTokens: 400, temperature: 0.9)) ?? session;
					}
				}
				p.Steps.Add(new ProjectStep(now, session.Step));
				if (session.Finished)
				{
					p.Status = Projects.Done;
					p.Ended = now;
				}
				else if (session.GiveUp)
				{
					p.Status = Projects.Dropped;
					p.Ended = now;
				}
				entry.Text = session.Step;
				entry.MoodWord = session.Mood;
				entry.Urge = session.Urge;
				entry.Note = "Working on " + p.Title + (session.Finished ? " (finished!)" : session.GiveUp ? " (let it go)" : "") + ".";
				thought = new InnerThought(ThoughtKinds.Thought, p.Title + ": " + session.Step, "", session.Urge, session.MessageIdea);
			}
			ProjectStore.Save(personaId, all);
			if (settings.Living.MessageFirst && away && thought != null && thought.Urge >= 0.75 && WhyNotTell(personaId, now, settings.Living.Policy()) == null)
			{
				SetLivingStatus(name + " is writing to you…");
				(ChatSession into, Turn turn) = await MessageFirstAsync(runtime, personaId, name, LatestChatWith(personaId), thought, now - runtime.Store.LastInteraction, ct);
				entry.Message = turn.Answer;
				entry.ChatId = into.Id;
			}
			InnerLife.Remember(runtime.Memory, entry);
			Journal.Append(entry);
			lastThought[personaId] = now;
			livingJitter.Remove(personaId);
			lastLivingProblem = "";
			SetLivingStatus(name + " spent some time on " + Genders.Possessive(config.Gender) + " own project at " + now.ToString("h:mm tt") + ".");
			LivingChanged?.Invoke();
		}
		catch (OperationCanceledException)
		{
			SetLivingStatus(name + " was busy with something of " + Genders.Possessive(GenderOf(personaId)) + " own, but you came back.");
		}
		catch (Exception ex) when (ex is IOException || ex is InvalidDataException || ex is PersonaConfigException || ex is HttpRequestException || ex is UnauthorizedAccessException || ex is InvalidOperationException || ex is JsonException || ex is DriveStateUnavailableException || ex is AppearanceCardUnavailableException || ex is ArgumentException)
		{
			lastThought[personaId] = now;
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
