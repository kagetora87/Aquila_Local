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
using AquilaLocal.Companion.Pictures;

namespace AquilaLocal;

/// <summary>
/// The feed: companions post photos from their own days (with a caption they write), you post from your phone, and
/// they scroll it now and then, react, comment and answer. Who sees what is in <see cref="Feed"/>: a post with you in
/// it only ever reaches the people in it, and what you say under someone's post stays between you and them.
/// </summary>
public partial class MainWindow
{
	private FeedStore FeedShelf => new FeedStore(PicturesRoot);

	/// <summary>Raised when a post or comment is added (the phone shows it).</summary>
	public event Action? FeedChanged;

	/// <summary>Both live in the same reality.</summary>
	private bool SameWorld(string a, string b)
	{
		if (a == b)
		{
			return true;
		}
		try
		{
			Reality? x = Realities.Of(a);
			Reality? y = Realities.Of(b);
			return x != null && y != null && x.Id == y.Id;
		}
		catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is JsonException || ex is PersonaConfigException)
		{
			return false;
		}
	}

	/// <summary>How one companion feels about another (-10 to 10; 0 if they don't know each other).</summary>
	private int FeedScore(string from, string to)
	{
		try
		{
			return Relationships.ScoreOf(from, to);
		}
		catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is JsonException || ex is PersonaConfigException)
		{
			return 0;
		}
	}

	/// <summary>The posts a companion may see.</summary>
	private List<FeedPost> FeedFor(string viewer)
	{
		try
		{
			Relationships.Reload();
		}
		catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is JsonException)
		{
		}
		return Feed.Visible(FeedShelf.All(), viewer, FeedScore, SameWorld);
	}

	/// <summary>The companions named in who she was with on an outing.</summary>
	private List<string> FeedTagsFor(string personaId, string with)
	{
		try
		{
			return Feed.TagsIn(with, CompanionNames(), personaId);
		}
		catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is PersonaConfigException)
		{
			return new List<string>();
		}
	}

	/// <summary>She posts the picture from her outing, with her caption.</summary>
	private void PostToFeed(string personaId, string name, Outing outing, string caption, List<string> with, DateTimeOffset now)
	{
		if (outing.Picture.Length == 0 || !File.Exists(outing.Picture))
		{
			return;
		}
		FeedPost post = new FeedPost
		{
			By = personaId,
			Name = name,
			At = now,
			Path = outing.Picture,
			Caption = caption.Trim(),
			Place = outing.Place,
			Tags = with,
			OutingId = outing.Id
		};
		FeedShelf.Save(post);
		Notice(name + " posted a photo: “" + post.Caption.Truncate(120) + "” See it in the feed on your phone.");
		FeedChanged?.Invoke();
	}

	/// <summary>For their next message: their recent posts and what's been said. "" if none.</summary>
	private string FeedLine(string personaId)
	{
		if (companion == null)
		{
			return "";
		}
		try
		{
			Dictionary<string, string> names = CompanionNames().ToDictionary(((string Id, string Name) p) => p.Id, ((string Id, string Name) p) => p.Name);
			return Feed.ChatLine(FeedFor(personaId), personaId, (string id) => names.TryGetValue(id, out string? n) ? n : "", UserNameForCompanions(), DateTimeOffset.Now);
		}
		catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is PersonaConfigException)
		{
			return "";
		}
	}

	/// <summary>How she and the others in these posts look, so she recognises them.</summary>
	private string FeedLooks(CompanionRuntime runtime, string name, string personaId, IEnumerable<FeedPost> posts)
	{
		System.Text.StringBuilder sb = new System.Text.StringBuilder("How the people in these pictures look (anyone who fits none of these is someone else, a stranger, not you):\n");
		string mine;
		try
		{
			mine = AppearanceCaption.For(name, runtime.Store.ReadAppearance());
		}
		catch (AppearanceCardUnavailableException)
		{
			mine = CompanionHost.Looks(runtime);
		}
		if (mine.Trim().Length > 0)
		{
			sb.Append("- You (").Append(name).Append("): ").Append(mine.Trim().Truncate(700)).Append('\n');
		}
		List<string> ids = posts.SelectMany((FeedPost p) => p.Tags.Append(p.By)).Where((string id) => id != personaId && id != Feed.You).Distinct().ToList();
		foreach ((string Name, string Gender, string Looks) other in PeopleFor(ids))
		{
			sb.Append("- ").Append(other.Name).Append(": ").Append(other.Looks.Trim().Truncate(500)).Append('\n');
		}
		if (posts.Any((FeedPost p) => p.WithYou))
		{
			(string Name, string Looks)? you = YouAsSeenBy(personaId);
			if (you.HasValue)
			{
				sb.Append("- ").Append(you.Value.Name.Length > 0 ? you.Value.Name : UserNameForCompanions()).Append(": ").Append(you.Value.Looks.Trim().Truncate(500)).Append('\n');
			}
		}
		return sb.ToString().TrimEnd();
	}

	// ---------------- Scrolling, in their own time ----------------

	/// <summary>A free day turn: if there's something new for them (or someone answered them), they scroll the feed. True if they did (or tried).</summary>
	private async Task<bool> MaybeFeedAsync(string personaId, string name, bool away, bool night, DateTimeOffset now)
	{
		if (night || livingRunning || !CanSeePictures)
		{
			return false;
		}
		List<FeedPost> visible;
		try
		{
			visible = FeedFor(personaId);
		}
		catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
		{
			return false;
		}
		double chance = Feed.ChanceFor(visible, personaId, now);
		if (chance <= 0 || Random.Shared.NextDouble() >= chance)
		{
			return false;
		}
		await ScrollFeedAsync(personaId, name, away, visible);
		return true;
	}

	private async Task ScrollFeedAsync(string personaId, string name, bool away, List<FeedPost> visible)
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
			List<FeedPost> posts = new List<FeedPost>();
			List<string> images = new List<string>();
			foreach (FeedPost p in Feed.Pick(visible, personaId, now))
			{
				try
				{
					string path = p.Path;
					byte[] jpeg = await Task.Run(() => PictureForEyes(path), ct);
					images.Add("data:image/jpeg;base64," + Convert.ToBase64String(jpeg));
					posts.Add(p);
				}
				catch (Exception ex) when (ex is IOException || ex is NotSupportedException || ex is UnauthorizedAccessException || ex is ArgumentException || ex is FileFormatException || ex is InvalidOperationException)
				{
				}
			}
			if (posts.Count == 0)
			{
				throw new InvalidDataException("the feed's pictures couldn't be opened (were they moved or deleted?).");
			}
			CompanionRuntime runtime = companion.Open(personaId);
			string gender = runtime.Config.Gender;
			string userName = UserNameForCompanions();
			SetLivingStatus(name + " is scrolling the feed…");
			DailyState? today = Today.Load(personaId, now);
			MoodState? moodNow = companion.Moods.Current(personaId);
			string moodText = moodNow == null ? "" : moodNow.Word + ", " + MoodRules.Decayed(moodNow, now).ToString("0") + "/10" + (moodNow.Why.Length > 0 ? " (" + moodNow.Why + ")" : "");
			string context = Playground.Context(runtime.Config.PersonalitySheet, today?.Line(now) ?? "", moodText, null, Whereabouts.Get(personaId)?.Line(now) ?? "", now);
			context = context.TrimEnd() + "\n\n" + FeedLooks(runtime, name, personaId, posts);
			Dictionary<string, string> names = CompanionNames().ToDictionary(((string Id, string Name) p) => p.Id, ((string Id, string Name) p) => p.Name);
			Func<string, string> nameOf = (string id) => names.TryGetValue(id, out string? n) ? n : "";
			string system = Feed.Prompt(name, userName, gender);
			string user = Feed.User(context, posts, personaId, nameOf, userName, now, (FeedPost p) => PictureBackstory(p.Path, personaId));
			AlbumVisit visit = Albums.Parse(await AskInnerLifeAsync(new StoryOf(personaId, name), system, user, ct, 1200, 0.9, images), posts.Count)
				?? Albums.Parse(await AskInnerLifeAsync(new StoryOf(personaId, name), system, user, ct, 1200, 0.75, images), posts.Count)
				?? throw new InvalidDataException("the chat model's account of " + name + " scrolling the feed wasn't usable.");
			ct.ThrowIfCancellationRequested();

			// Read them again in case someone commented meanwhile.
			FeedStore shelf = FeedShelf;
			List<FeedPost> fresh = posts.Select((FeedPost p) => shelf.Load(p.Id) ?? p).ToList();
			List<string> done = Feed.Apply(fresh, visit, personaId, name, now);
			foreach (FeedPost p in fresh)
			{
				shelf.Save(p);
			}
			if (visit.MoodWord.Length > 0)
			{
				companion.Moods.Offer(personaId, new MoodState(visit.MoodWord, visit.MoodStrength, visit.MoodWhy, now, MoodSources.Thought), now);
			}
			JournalEntry entry = new JournalEntry
			{
				PersonaId = personaId,
				At = now,
				Kind = ThoughtKinds.Album,
				Text = Feed.Memory(fresh, visit, personaId, nameOf, userName),
				Urge = visit.Urge,
				MoodWord = visit.MoodWord,
				MoodStrength = visit.MoodStrength,
				MoodWhy = visit.MoodWhy,
				Note = done.Count > 0 ? "On the feed: " + string.Join("; ", done) : "Scrolled the feed."
			};
			LivingPolicy policy = settings.Living.Policy();
			if (settings.Living.MessageFirst && away && visit.Urge >= policy.ReachOutAbove && WhyNotTell(personaId, now, policy) == null)
			{
				SetLivingStatus(name + " is writing to you about something on the feed…");
				InnerThought told = new InnerThought(ThoughtKinds.Thought, visit.Thoughts, "", visit.Urge, visit.MessageIdea);
				string cue = "[No new message from them. It's " + now.ToString("dddd h:mm tt") + ". You've just been scrolling your feed. " + entry.Text
					+ (visit.MessageIdea.Length > 0 ? " You want to tell them: " + visit.MessageIdea + "." : "") + " Write only the message you send now, in your usual style. Don't mention being prompted.]";
				(ChatSession into, Turn turn) = await MessageFirstAsync(runtime, personaId, name, LatestChatWith(personaId), told, now - runtime.Store.LastInteraction, ct, cue,
					"[No message from them: you messaged them first, at " + now.ToString("h:mm tt") + ", after scrolling your feed]");
				entry.Message = turn.Answer;
				entry.ChatId = into.Id;
			}
			InnerLife.Remember(runtime.Memory, entry);
			Journal.Append(entry);
			lastThought[personaId] = now;
			livingJitter.Remove(personaId);
			lastLivingProblem = "";
			ShowMood();
			if (done.Count > 0)
			{
				Notice(name + " was on the feed: " + done[0] + (done.Count > 1 ? " (and " + (done.Count - 1) + " more)" : "") + ". See it on your phone.");
				FeedChanged?.Invoke();
			}
			SetLivingStatus(name + " scrolled the feed at " + now.ToString("h:mm tt") + ".");
			LivingChanged?.Invoke();
		}
		catch (OperationCanceledException)
		{
			SetLivingStatus(name + " put the phone down because you came back.");
		}
		catch (Exception ex) when (ex is IOException || ex is InvalidDataException || ex is PersonaConfigException || ex is HttpRequestException || ex is UnauthorizedAccessException || ex is InvalidOperationException || ex is JsonException || ex is DriveStateUnavailableException || ex is ArgumentException)
		{
			lastThought[personaId] = now;
			LivingProblem("Scrolling the feed: " + ex.Message);
		}
		finally
		{
			livingRunning = false;
			livingCts?.Dispose();
			livingCts = null;
		}
	}

	// ---------------- Posting a picture from your chat together ----------------

	/// <summary>Pictures from their chats with you that they've already decided about (posted or not).</summary>
	private string ConsideredFile => Path.Combine(FeedShelf.Folder, "considered.txt");

	private HashSet<string> Considered()
	{
		try
		{
			return File.Exists(ConsideredFile) ? new HashSet<string>(File.ReadAllLines(ConsideredFile), StringComparer.OrdinalIgnoreCase) : new HashSet<string>(StringComparer.OrdinalIgnoreCase);
		}
		catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
		{
			return new HashSet<string>(StringComparer.OrdinalIgnoreCase);
		}
	}

	private void MarkConsidered(string path)
	{
		try
		{
			Directory.CreateDirectory(FeedShelf.Folder);
			File.AppendAllLines(ConsideredFile, new[] { path });
		}
		catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
		{
		}
	}

	/// <summary>The newest picture from their chats with you in the last few days that they haven't decided about yet.</summary>
	private (ChatSession Chat, Turn Turn, string Path)? ChatPictureToPost(string personaId, DateTimeOffset now)
	{
		HashSet<string> done = Considered();
		HashSet<string> posted = new HashSet<string>(FeedShelf.All().Select((FeedPost p) => p.Path), StringComparer.OrdinalIgnoreCase);
		foreach (ChatSession c in chats.Where((ChatSession c) => c.PersonaId == personaId && !c.Archived))
		{
			foreach (Turn t in Enumerable.Reverse(c.Turns))
			{
				if (now - t.Created > Feed.ChatPictureAge)
				{
					break;
				}
				foreach (string pic in t.Pictures)
				{
					string still = MessageView.IsVideo(pic) ? Path.ChangeExtension(pic, ".png") : pic;
					if (File.Exists(still) && !done.Contains(still) && !posted.Contains(still))
					{
						return (c, t, still);
					}
				}
			}
		}
		return null;
	}

	/// <summary>A free day turn: now and then she decides whether to post a picture from your chat together (one a day at most).</summary>
	private async Task<bool> MaybeChatPostAsync(string personaId, string name, bool away, bool night, DateTimeOffset now)
	{
		if (night || livingRunning || !CanSeePictures)
		{
			return false;
		}
		(ChatSession Chat, Turn Turn, string Path)? pick;
		try
		{
			if (FeedShelf.All().Any((FeedPost p) => p.By == personaId && p.OutingId.Length == 0 && now - p.At < TimeSpan.FromDays(1)))
			{
				return false;
			}
			pick = ChatPictureToPost(personaId, now);
		}
		catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
		{
			return false;
		}
		if (pick == null || Random.Shared.NextDouble() >= Feed.ChatPostChance)
		{
			return false;
		}
		await PostFromChatAsync(personaId, name, pick.Value.Chat, pick.Value.Path);
		return true;
	}

	private async Task PostFromChatAsync(string personaId, string name, ChatSession chat, string path)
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
			byte[] jpeg = await Task.Run(() => PictureForEyes(path), ct);
			CompanionRuntime runtime = companion.Open(personaId);
			string userName = UserNameForCompanions();
			SetLivingStatus(name + " is looking at a picture from your chat…");
			// Who could be in it: the companions who were in that chat, and you.
			List<string> present = chat.Guests.Select((AquilaLocal.Companion.Group.ChatGuest g) => g.PersonaId).Where((string id) => id.Length > 0 && id != personaId).Distinct().ToList();
			FeedPost probe = new FeedPost { By = personaId, Tags = present.Append(Feed.You).ToList() };
			MoodState? moodNow = companion.Moods.Current(personaId);
			string moodText = moodNow == null ? "" : moodNow.Word + ", " + MoodRules.Decayed(moodNow, now).ToString("0") + "/10";
			string context = Playground.Context(runtime.Config.PersonalitySheet, Today.Load(personaId, now)?.Line(now) ?? "", moodText, null, Whereabouts.Get(personaId)?.Line(now) ?? "", now);
			context = context.TrimEnd() + "\n\n" + FeedLooks(runtime, name, personaId, new[] { probe });
			string story = PictureBackstory(path, personaId);
			string user = context + "\n\nThe picture: " + (story.Length > 0 ? story : "from your chat with " + userName + ".") + "\n\nReturn the JSON now.";
			string system = Feed.ChatPostPrompt(name, userName, runtime.Config.Gender);
			List<string> images = new List<string> { "data:image/jpeg;base64," + Convert.ToBase64String(jpeg) };
			Feed.ChatPost decided = Feed.ParseChatPost(await AskInnerLifeAsync(new StoryOf(personaId, name), system, user, ct, 500, 0.85, images))
				?? Feed.ParseChatPost(await AskInnerLifeAsync(new StoryOf(personaId, name), system, user, ct, 500, 0.7, images))
				?? throw new InvalidDataException("the chat model's answer about posting the picture wasn't usable.");
			ct.ThrowIfCancellationRequested();
			MarkConsidered(path);
			if (!decided.Post)
			{
				SetLivingStatus(name + " looked at a picture from your chat and kept it to " + Genders.Object(runtime.Config.Gender) + "self.");
				lastThought[personaId] = now;
				return;
			}
			List<(string Id, string Name)> names = CompanionNames();
			List<string> tags = decided.Others
				.Select((string n) => names.FirstOrDefault(((string Id, string Name) c) => string.Equals(c.Name, n, StringComparison.OrdinalIgnoreCase)).Id ?? "")
				.Where((string id) => id.Length > 0 && id != personaId && present.Contains(id)).Distinct().ToList();
			if (decided.WithUser)
			{
				tags.Add(Feed.You);
			}
			FeedPost post = new FeedPost { By = personaId, Name = name, At = now, Path = path, Caption = decided.Caption, Place = chat.Location, Tags = tags, Description = decided.Saw };
			FeedShelf.Save(post);
			JournalEntry entry = new JournalEntry
			{
				PersonaId = personaId,
				At = now,
				Kind = ThoughtKinds.Album,
				Text = "I posted a photo from my time with " + userName + " to my feed" + (decided.Saw.Length > 0 ? " (" + decided.Saw.TrimEnd('.') + ")" : "") + ", with the caption “" + decided.Caption + "”." + (decided.Why.Length > 0 ? " " + decided.Why : ""),
				Note = "Posted a photo from your chat: “" + decided.Caption.Truncate(120) + "”",
				Picture = path
			};
			InnerLife.Remember(runtime.Memory, entry);
			Journal.Append(entry);
			lastThought[personaId] = now;
			livingJitter.Remove(personaId);
			lastLivingProblem = "";
			Notice(name + " posted a photo from your chat: “" + decided.Caption.Truncate(120) + "” See it in the feed.");
			SetLivingStatus(name + " posted a photo from your chat at " + now.ToString("h:mm tt") + ".");
			FeedChanged?.Invoke();
			LivingChanged?.Invoke();
		}
		catch (OperationCanceledException)
		{
			SetLivingStatus(name + " put the phone down because you came back.");
		}
		catch (Exception ex) when (ex is IOException || ex is InvalidDataException || ex is PersonaConfigException || ex is HttpRequestException || ex is UnauthorizedAccessException || ex is InvalidOperationException || ex is JsonException || ex is ArgumentException || ex is NotSupportedException || ex is FileFormatException)
		{
			lastThought[personaId] = now;
			MarkConsidered(path);
			LivingProblem("Posting a picture: " + ex.Message);
		}
		finally
		{
			livingRunning = false;
			livingCts?.Dispose();
			livingCts = null;
		}
	}
}
