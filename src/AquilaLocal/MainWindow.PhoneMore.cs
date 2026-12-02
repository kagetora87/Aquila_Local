using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using AquilaLocal.Companion;
using AquilaLocal.Companion.Group;
using AquilaLocal.Companion.Living;
using AquilaLocal.Companion.Pictures;
using Http = Microsoft.AspNetCore.Http;
using WebApp = Microsoft.AspNetCore.Builder.WebApplication;
using Microsoft.AspNetCore.Builder;

namespace AquilaLocal;

/// <summary>
/// The rest of the laptop's chat on the phone: settings, trying a reply again, "Answer for me", "Picture this
/// moment", sending a picture that's already in Aquila, and a companion's timeline and time with the others.
/// </summary>
public partial class MainWindow
{
	private void MapPhoneMore(WebApp app)
	{
		app.MapGet("/api/settings/all", () => OnUi(() => Ok(PhoneAllSettings())));
		app.MapPost("/api/settings/all", async (Http.HttpContext ctx) =>
		{
			JsonElement body = await Body(ctx);
			return await OnUi(() => PhoneChangeSettings(body));
		});
		app.MapPost("/api/chats/{id}/retry", (string id) => PhoneOnChatAsync(id, async delegate(ChatSession s)
		{
			Turn? last = s.Turns.LastOrDefault();
			if (last == null || last.ByGuest || last.Status == "generating" || (last.Answer.Trim().Length == 0 && last.Status == "complete"))
			{
				return Problem("There's no reply of " + s.Speaker + "'s to try again.", 409);
			}
			int count = s.Turns.Count;
			Task trying = TryAgainAsync(s, last);
			// Wait until the new try has started (or it gave up).
			for (int i = 0; i < 600 && !trying.IsCompleted && (s.Turns.LastOrDefault() == last || s.Turns.Count < count); i++)
			{
				await Task.Delay(100);
			}
			return s.Turns.LastOrDefault() != last && s.Turns.Count >= count ? Ok(new { ok = true }) : Problem("The reply couldn't be tried again yet (the model may still be loading). Try again in a minute.", 409);
		}));
		app.MapPost("/api/chats/{id}/picture", async (string id, Http.HttpContext ctx) =>
		{
			JsonElement body = await Body(ctx);
			bool tell = !(body.ValueKind == JsonValueKind.Object && body.TryGetProperty("tell", out JsonElement t) && t.ValueKind == JsonValueKind.False);
			return await PhoneOnChatAsync(id, delegate(ChatSession s)
			{
				if (!s.IsCompanion)
				{
					return Task.FromResult(Problem("Pictures of the moment are for chats with companions."));
				}
				if (!settings.Pictures.Enabled)
				{
					return Task.FromResult(Problem("Pictures are turned off on the laptop (Settings › Pictures on the phone).", 409));
				}
				if (drawingMoment)
				{
					return Task.FromResult(Problem("A picture of the moment is already being drawn.", 409));
				}
				_ = PictureMomentAsync(tell);
				return Task.FromResult(Ok(new { ok = true, tell }));
			});
		});
		app.MapPost("/api/chats/{id}/answer-for-me", async (string id, Http.HttpContext ctx) =>
		{
			JsonElement body = await Body(ctx);
			string typed = Str(body, "typed").Trim();
			return await OnUiAsync(async delegate
			{
				ChatSession? s = chats.FirstOrDefault((ChatSession c) => c.Id == id);
				if (s == null)
				{
					return Problem("That chat isn't on the laptop any more.", 404);
				}
				if (!s.IsCompanion || IsSelf(s.PersonaId) || s.IsCall || !SelfReady)
				{
					return Problem("Answer for me needs your Self Construct, in a chat with a companion.", 409);
				}
				(string? reply, string problem) = await AnswerForYouAsync(s, typed);
				return reply == null ? Problem(problem.Length > 0 ? problem : "No answer came.", 409) : Ok(new { text = reply });
			});
		});
		app.MapGet("/api/companions/{id}/timeline", (string id) => OnUi(() => PhoneTimeline(id)));
		app.MapGet("/api/companions/{id}/others", (string id) => OnUi(() => PhoneOthers(id)));
	}

	/// <summary>What the phone may offer in this chat (shown with the chat).</summary>
	private object PhoneChatCan(ChatSession s) => new
	{
		answerForMe = s.IsCompanion && s.PersonaId.Length > 0 && !IsSelf(s.PersonaId) && !s.IsCall && SelfReady,
		selfName = SelfExists ? SelfName() : "",
		pictureThis = s.IsCompanion && settings.Pictures.Enabled
	};

	/// <summary>The path behind a signed file link the phone was given ("/f/sig/b64?w=…"), or null.</summary>
	private string? PathOfLink(string link)
	{
		if (phone == null)
		{
			return null;
		}
		string l = link.Split('?')[0];
		int at = l.IndexOf("/f/", StringComparison.Ordinal);
		if (at < 0)
		{
			return null;
		}
		string[] parts = l[(at + 3)..].Split('/');
		if (parts.Length != 2)
		{
			return null;
		}
		string? path = phone.Verify(parts[0], parts[1]);
		return path != null && File.Exists(path) ? path : null;
	}

	/// <summary>
	/// Does something in a chat the way the laptop would: waits for a reply in progress, opens the chat on the laptop
	/// (in its reality), then runs the step on the window. One phone action at a time.
	/// </summary>
	private async Task<Http.IResult> PhoneOnChatAsync(string id, Func<ChatSession, Task<Http.IResult>> act)
	{
		if (!await phoneSends.WaitAsync(TimeSpan.FromMinutes(3)))
		{
			return Problem("Aquila is still busy with your last request. Try again in a moment.", 409);
		}
		try
		{
			for (int i = 0; i < 120; i++)
			{
				if (await OnUi(() => !busy && !attaching))
				{
					break;
				}
				await Task.Delay(500);
			}
			return await OnUiAsync(async delegate
			{
				if (busy || attaching)
				{
					return Problem("Aquila is busy with another reply. Try again when it's done.", 409);
				}
				ChatSession? s = chats.FirstOrDefault((ChatSession c) => c.Id == id);
				if (s == null)
				{
					return Problem("That chat isn't on the laptop any more.", 404);
				}
				if (!File.Exists(settings.ModelPath))
				{
					return Problem("No chat model is chosen on the laptop.", 409);
				}
				if (s.IsCompanion && !IsLive(s.PersonaId) && Realities.Of(s.PersonaId) is Reality theirs)
				{
					SwitchReality(theirs.Id, pickChat: false);
				}
				if (screen != Screens.Chats)
				{
					ShowScreen(Screens.Chats);
				}
				if (current != s)
				{
					ChatsList.SelectedItem = s;
					if (current != s)
					{
						current = s;
						RenderChat();
					}
				}
				return await act(s);
			});
		}
		finally
		{
			phoneSends.Release();
		}
	}

	// ---------------- Settings ----------------

	private object PhoneAllSettings() => new
	{
		thinking = settings.Thinking,
		smartThinking = settings.SmartThinking,
		thinkingBudget = settings.ThinkingBudget,
		temperature = settings.Temperature,
		maxTokens = settings.MaxTokens,
		maxTokensLimit = Math.Min(32768, settings.Context / 2),
		context = settings.Context,
		replyEmoji = settings.ReplyEmoji,
		readReceipts = settings.ReadReceipts,
		showThoughts = settings.Phone.ShowThoughts,
		living = settings.Living.Enabled,
		livingMeetups = settings.Living.Meetups,
		livingOwnDays = settings.Living.OwnDays,
		livingMessageFirst = settings.Living.MessageFirst,
		livingMaxMessages = settings.Living.MaxMessagesPerDay,
		livingQuietHours = settings.Living.QuietHours,
		livingDreams = settings.Living.DrawDreams,
		pictures = settings.Pictures.Enabled,
		busy
	};

	/// <summary>Changes the settings the phone shows. Only the ones sent change; the laptop's settings panel is updated to match.</summary>
	private Http.IResult PhoneChangeSettings(JsonElement body)
	{
		if (body.ValueKind != JsonValueKind.Object)
		{
			return Problem("Nothing to change.");
		}
		// Change a copy, check it, then keep it: a bad value never half-applies.
		Settings next = JsonSerializer.Deserialize<Settings>(JsonSerializer.Serialize(settings)) ?? new Settings();
		bool? B(string name) => body.TryGetProperty(name, out JsonElement e) && (e.ValueKind == JsonValueKind.True || e.ValueKind == JsonValueKind.False) ? e.ValueKind == JsonValueKind.True : null;
		double? D(string name) => body.TryGetProperty(name, out JsonElement e) && e.ValueKind == JsonValueKind.Number ? e.GetDouble() : null;
		if (B("thinking") is bool thinking) next.Thinking = thinking;
		if (B("smartThinking") is bool smart) next.SmartThinking = smart;
		if (D("thinkingBudget") is double budget) next.ThinkingBudget = (int)Math.Clamp(budget, 256, 32768);
		if (D("temperature") is double temp) next.Temperature = Math.Round(Math.Clamp(temp, 0.0, 2.0), 2);
		if (D("maxTokens") is double max) next.MaxTokens = (int)Math.Clamp(max, 128, Math.Min(32768, next.Context / 2));
		if (B("replyEmoji") is bool emoji) next.ReplyEmoji = emoji;
		if (B("readReceipts") is bool receipts) next.ReadReceipts = receipts;
		if (B("showThoughts") is bool thoughts) next.Phone.ShowThoughts = thoughts;
		if (B("living") is bool living) next.Living.Enabled = living;
		if (B("livingMeetups") is bool meetups) next.Living.Meetups = meetups;
		if (B("livingOwnDays") is bool ownDays) next.Living.OwnDays = ownDays;
		if (B("livingMessageFirst") is bool first) next.Living.MessageFirst = first;
		if (D("livingMaxMessages") is double most) next.Living.MaxMessagesPerDay = (int)Math.Clamp(most, 0, 20);
		if (B("livingQuietHours") is bool quiet) next.Living.QuietHours = quiet;
		if (B("livingDreams") is bool dreams) next.Living.DrawDreams = dreams;
		if (B("pictures") is bool pictures) next.Pictures.Enabled = pictures;
		try
		{
			next.Validate();
		}
		catch (ArgumentException ex)
		{
			return Problem(ex.Message);
		}
		bool livingChanged = next.Living.Enabled != settings.Living.Enabled;
		settings = next;
		if (livingChanged)
		{
			lastThought.Clear();
		}
		SaveSettingsQuietly();
		// The settings panel is read back on every send, so it must show the new values or they'd be undone.
		ShowSettings();
		ShowLivingButton();
		ShowAnswerForMe();
		// Thinking changes reach the engine on the next reply (it reloads only when its launch settings changed).
		return Ok(PhoneAllSettings());
	}

	// ---------------- A companion's timeline and her time with the others ----------------

	/// <summary>Her last few days, newest first: outings, thoughts and dreams, talks with the others, and her posts.</summary>
	private Http.IResult PhoneTimeline(string id)
	{
		DateTimeOffset now = DateTimeOffset.Now;
		DateTimeOffset from = now - TimeSpan.FromDays(4);
		List<(DateTimeOffset At, object Item)> items = new List<(DateTimeOffset, object)>();
		string name = NameOf(id);
		try
		{
			foreach (string day in Life.Days(id).OrderByDescending((string d) => d).Take(5))
			{
				foreach (Outing o in Life.Read(id, day).Where((Outing o) => o.At >= from))
				{
					items.Add((o.At, new { at = o.At, kind = "outing", icon = o.Night ? "🌙" : "👣", title = o.PursuitTitle.Length > 0 ? o.PursuitTitle : o.Intent, text = o.Summary.Length > 0 ? o.Summary : o.Intent, place = o.Place, picture = PhoneMedia(o.Picture) }));
				}
			}
		}
		catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is JsonException || ex is PersonaConfigException)
		{
		}
		try
		{
			foreach (JournalEntry e in Journal.Read(id).Where((JournalEntry e) => e.At >= from))
			{
				items.Add((e.At, new { at = e.At, kind = e.Kind, icon = ThoughtKinds.Icon(e.Kind), title = e.Kind, text = e.Text + (e.Message.Length > 0 ? "\n💬 " + e.Message : ""), place = "", picture = PhoneMedia(e.Video.Length > 0 ? e.Video : e.Picture) }));
			}
		}
		catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is JsonException || ex is PersonaConfigException)
		{
		}
		try
		{
			foreach (Meetup m in Meetups.All.Where((Meetup m) => m.Has(id) && m.LastAt >= from))
			{
				string other = m.A == id ? m.BName : m.AName;
				List<MeetupLine> said = TalkLog.Last(m.Id, 3);
				items.Add((m.StartedAt, new
				{
					at = m.StartedAt,
					kind = "talk",
					icon = m.Mode == MeetupModes.InPerson ? "🤝" : m.Mode == MeetupModes.Text ? "💬" : "📞",
					title = MeetupModes.Words(m.Mode) + " with " + other,
					text = string.Join("\n", said.Where((MeetupLine l) => l.Kind == "said").Select((MeetupLine l) => l.SpeakerName + ": " + ThoughtMarkup.Plain(l.Text).Truncate(220))),
					place = m.Place,
					picture = PhoneMedia(said.LastOrDefault((MeetupLine l) => l.Picture.Length > 0)?.Picture ?? "")
				}));
			}
		}
		catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is JsonException || ex is PersonaConfigException)
		{
		}
		try
		{
			foreach (FeedPost p in FeedShelf.All().Where((FeedPost p) => p.By == id && p.At >= from))
			{
				items.Add((p.At, new { at = p.At, kind = "post", icon = "📷", title = "Posted a photo", text = p.Caption, place = p.Place, picture = PhoneMedia(p.Path), postId = p.Id }));
			}
		}
		catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is JsonException || ex is PersonaConfigException)
		{
		}
		return Ok(new { name, items = items.OrderByDescending(((DateTimeOffset At, object Item) x) => x.At).Take(80).Select(((DateTimeOffset At, object Item) x) => x.Item).ToList() });
	}

	/// <summary>How she feels about each of the others (and they about her), and her talks with them, newest day first.</summary>
	private Http.IResult PhoneOthers(string id)
	{
		List<object> people = new List<object>();
		List<object> days = new List<object>();
		try
		{
			Relationships.Reload();
			foreach ((string otherId, string otherName) in CompanionNames().Where(((string Id, string Name) n) => n.Id != id && Relationships.Known(id, n.Id)))
			{
				Relationship? mine = Relationships.Find(id, otherId);
				Relationship? theirs = Relationships.Find(otherId, id);
				people.Add(new
				{
					id = otherId,
					name = otherName,
					picture = PictureOf(otherId),
					feels = RelationshipBook.Feeling(mine?.Score ?? 0),
					score = mine?.Score ?? 0,
					label = mine?.Label ?? "",
					theyFeel = RelationshipBook.Feeling(theirs?.Score ?? 0),
					theirScore = theirs?.Score ?? 0,
					sameWorld = SameWorld(id, otherId)
				});
			}
		}
		catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is JsonException || ex is PersonaConfigException)
		{
		}
		try
		{
			Dictionary<string, Meetup> mine = Meetups.All.Where((Meetup m) => m.Has(id)).ToDictionary((Meetup m) => m.Id);
			foreach (string day in TalkLog.Days().OrderByDescending((string d) => d).Take(14))
			{
				List<MeetupLine> lines = TalkLog.Read(day).Where((MeetupLine l) => mine.ContainsKey(l.MeetupId)).OrderBy((MeetupLine l) => l.At).ToList();
				if (lines.Count == 0)
				{
					continue;
				}
				days.Add(new
				{
					day,
					talks = lines.GroupBy((MeetupLine l) => l.MeetupId).Select(delegate(IGrouping<string, MeetupLine> g)
					{
						Meetup m = mine[g.Key];
						return new
						{
							with = m.A == id ? m.BName : m.AName,
							how = MeetupModes.Words(m.Mode),
							place = m.Place,
							at = g.First().At,
							lines = g.Select((MeetupLine l) => new { at = l.At, said = l.Kind == "said", who = l.SpeakerName, text = l.Kind == "said" ? ThoughtMarkup.Plain(l.Text) : l.Text, picture = PhoneMedia(l.Picture) }).ToList()
						};
					}).ToList()
				});
			}
		}
		catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is JsonException || ex is PersonaConfigException)
		{
		}
		return Ok(new { people, days });
	}
}
