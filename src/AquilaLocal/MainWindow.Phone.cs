using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using AquilaLocal.Companion;
using AquilaLocal.Companion.Group;
using AquilaLocal.Companion.Living;
using AquilaLocal.Companion.Pictures;
using AquilaLocal.Companion.Sounds;
using Http = Microsoft.AspNetCore.Http;
using WebApp = Microsoft.AspNetCore.Builder.WebApplication;
using Microsoft.AspNetCore.Builder;

namespace AquilaLocal;

/// <summary>
/// Your phone: the Aquila app on it talks to this laptop through the phone link (see <see cref="PhoneLink"/>).
/// Everything the phone sees is read here on the window's own thread, from the same chats and files the window uses,
/// and a message you send from the phone goes through the same send as the message box (so she answers it exactly
/// as she would here, and the laptop shows the chat too).
/// </summary>
public partial class MainWindow
{
	private PhoneLink? phone;

	private readonly SemaphoreSlim phoneSends = new SemaphoreSlim(1, 1);

	private string phoneProblem = "";

	/// <summary>Raised (on the window's thread) when the link starts, stops or the phone checks in.</summary>
	internal event Action? PhoneChanged;

	private static readonly JsonSerializerOptions PhoneJson = new JsonSerializerOptions(JsonSerializerDefaults.Web);

	private void InitializePhone()
	{
		settings.Phone ??= new PhoneLinkOptions();
		phone = new PhoneLink(Path.Combine(store.Root, "phone"));
		if (settings.Phone.Enabled)
		{
			base.Loaded += async delegate
			{
				await StartPhoneAsync();
			};
		}
	}

	/// <summary>Starts the link (making its certificate and pairing key the first time). Returns a problem, or "".</summary>
	private async Task<string> StartPhoneAsync()
	{
		if (phone == null)
		{
			return "The phone link isn't ready.";
		}
		try
		{
			await Task.Run(() => phone.Prepare());
			await phone.StartAsync(settings.Phone.Port, MapPhone);
			phoneProblem = "";
		}
		catch (Exception ex) when (ex is IOException || ex is System.Net.Sockets.SocketException || ex is InvalidOperationException || ex is System.Security.Cryptography.CryptographicException || ex is UnauthorizedAccessException || ex is AggregateException)
		{
			phoneProblem = (ex is IOException && ex.Message.Contains("address already in use", StringComparison.OrdinalIgnoreCase)) || ex.InnerException is System.Net.Sockets.SocketException
				? "Port " + settings.Phone.Port + " is already used by another program."
				: ex.Message;
		}
		PhoneChanged?.Invoke();
		return phoneProblem;
	}

	private async Task StopPhoneAsync()
	{
		if (phone != null)
		{
			await phone.StopAsync();
		}
		PhoneChanged?.Invoke();
	}

	private void Phone_Click(object sender, RoutedEventArgs e)
	{
		if (phone == null)
		{
			return;
		}
		new PhoneWindow(this, phone, settings.Phone)
		{
			Owner = this
		}.ShowDialog();
	}

	// The window (PhoneWindow) works through these.

	internal string PhoneProblem => phoneProblem;

	internal async Task<string> SetPhoneEnabledAsync(bool on)
	{
		settings.Phone.Enabled = on;
		SaveSettingsQuietly();
		if (on)
		{
			return await StartPhoneAsync();
		}
		await StopPhoneAsync();
		return "";
	}

	internal void SavePhoneSettings()
	{
		SaveSettingsQuietly();
	}

	// ---------------- The server ----------------

	/// <summary>How long a phone request waits for the window before telling the phone it's busy (so a stuck window never leaves the phone spinning).</summary>
	private static readonly TimeSpan PhoneWaitsFor = TimeSpan.FromSeconds(30);

	private Task<T> OnUi<T>(Func<T> work) => base.Dispatcher.InvokeAsync(work).Task.WaitAsync(PhoneWaitsFor);

	private Task<T> OnUiAsync<T>(Func<Task<T>> work) => base.Dispatcher.InvokeAsync(work).Task.Unwrap();

	private static Http.IResult Ok(object value) => Http.Results.Json(value, PhoneJson);

	private static Http.IResult Problem(string text, int status = 400) => Http.Results.Json(new { error = text }, PhoneJson, statusCode: status);

	private static async Task<JsonElement> Body(Http.HttpContext ctx)
	{
		try
		{
			using JsonDocument doc = await JsonDocument.ParseAsync(ctx.Request.Body);
			return doc.RootElement.Clone();
		}
		catch (JsonException)
		{
			return default;
		}
	}

	private static string Str(JsonElement e, string name)
	{
		return e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out JsonElement v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";
	}

	private static bool Bool(JsonElement e, string name)
	{
		return e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out JsonElement v) && v.ValueKind == JsonValueKind.True;
	}

	private void MapPhone(WebApp app)
	{
		PhoneLink link = phone!;
		app.Use(async delegate(Http.HttpContext ctx, Func<Task> next)
		{
			string path = ctx.Request.Path.Value ?? "/";
			ctx.Response.Headers["Cache-Control"] = "no-store";
			if (path == "/ping")
			{
				await Http.HttpResponseJsonExtensions.WriteAsJsonAsync(ctx.Response, new { app = "aquila", name = Environment.MachineName });
				return;
			}
			if (path == "/login")
			{
				string t = ctx.Request.Query["t"].ToString();
				if (link.Check(t))
				{
					ctx.Response.Cookies.Append("aq", t, new Http.CookieOptions { HttpOnly = true, Secure = true, SameSite = Http.SameSiteMode.Strict, MaxAge = TimeSpan.FromDays(3650), Path = "/" });
					string go = ctx.Request.Query["go"].ToString();
					ctx.Response.Redirect(go.StartsWith('/') && !go.StartsWith("//", StringComparison.Ordinal) ? go : "/");
					return;
				}
				await Task.Delay(500);
				ctx.Response.StatusCode = 401;
				return;
			}
			string auth = ctx.Request.Headers.Authorization.ToString();
			string? token = auth.StartsWith("Bearer ", StringComparison.Ordinal) ? auth[7..].Trim() : ctx.Request.Cookies["aq"];
			if (!link.Check(token))
			{
				await Task.Delay(500);
				ctx.Response.StatusCode = 401;
				await Http.HttpResponseJsonExtensions.WriteAsJsonAsync(ctx.Response, new { error = "This phone isn't paired with Aquila (any more). Scan the code in Aquila › Settings › Your phone." });
				return;
			}
			if (path != "/api/notify")
			{
				FreezeWatch.Note("Phone: " + ctx.Request.Method + " " + (path.StartsWith("/f/", StringComparison.Ordinal) ? "a picture" : path));
			}
			bool firstInAWhile = link.LastSeen == null || DateTimeOffset.Now - link.LastSeen > TimeSpan.FromMinutes(1);
			link.MarkSeen(ctx.Connection.RemoteIpAddress);
			if (firstInAWhile)
			{
				_ = base.Dispatcher.InvokeAsync(() => PhoneChanged?.Invoke());
			}
			try
			{
				await next();
			}
			catch (TimeoutException) when (!ctx.Response.HasStarted)
			{
				ctx.Response.StatusCode = 503;
				await Http.HttpResponseJsonExtensions.WriteAsJsonAsync(ctx.Response, new { error = "Aquila on the laptop is busy and didn't answer in time. Try again in a moment; if it keeps happening, the laptop's Aquila window may be frozen." });
			}
		});

		// The app itself (built into Aquila, so it's always the version that matches this laptop).
		app.MapGet("/", () => WebFile("index.html", "text/html; charset=utf-8"));
		app.MapGet("/app.js", () => WebFile("app.js", "text/javascript; charset=utf-8"));
		app.MapGet("/app.css", () => WebFile("app.css", "text/css; charset=utf-8"));
		app.MapGet("/crest.png", () => WebFile("crest.png", "image/png"));

		app.MapGet("/f/{sig}/{p}", (string sig, string p, int? w) => ServeFile(link, sig, p, w ?? 0));

		app.MapGet("/api/hello", () => OnUi(() => Ok(PhoneHello())));
		app.MapGet("/api/companions", () => OnUi(() => Ok(PhoneCompanions())));
		app.MapGet("/api/companions/{id}", (string id) => PhoneCompanionAsync(id));
		app.MapGet("/api/companions/{id}/journal", (string id, string? kind) => OnUi(() => PhoneJournal(id, kind ?? "")));
		app.MapGet("/api/chats", () => OnUi(() => Ok(PhoneChats())));
		app.MapGet("/api/chats/{id}", (string id, int? last, string? before, int? read) => OnUi(() => PhoneChat(id, last ?? 40, before ?? "", read == 1)));
		app.MapGet("/api/chats/{id}/att/{turn}/{index}", (string id, string turn, int index) => OnUi(() => PhoneAttachment(id, turn, index)));
		app.MapPost("/api/chats/{id}/send", async (string id, Http.HttpContext ctx) =>
		{
			JsonElement body = await Body(ctx);
			return await PhoneSendAsync(id, Str(body, "text"), Str(body, "image"), Str(body, "imageName"), Str(body, "file"));
		});
		app.MapPost("/api/chats/new", async (Http.HttpContext ctx) =>
		{
			JsonElement body = await Body(ctx);
			return await OnUi(() => PhoneNewChat(Str(body, "personaId")));
		});
		app.MapPost("/api/chats/{id}/stop", (string id) => OnUi(() => PhoneStop(id)));
		app.MapPost("/api/chats/{id}/react", async (string id, Http.HttpContext ctx) =>
		{
			JsonElement body = await Body(ctx);
			return await OnUi(() => PhoneReact(id, Str(body, "turnId"), Str(body, "emoji")));
		});
		app.MapGet("/api/playground", () => OnUi(() => Ok(PhonePlayground())));
		app.MapGet("/api/playground/{id}", (string id) => OnUi(() => PhoneDrop(id)));
		app.MapPost("/api/playground", async (Http.HttpContext ctx) =>
		{
			JsonElement body = await Body(ctx);
			List<string> readers = body.ValueKind == JsonValueKind.Object && body.TryGetProperty("readers", out JsonElement r) && r.ValueKind == JsonValueKind.Array
				? r.EnumerateArray().Where((JsonElement x) => x.ValueKind == JsonValueKind.String).Select((JsonElement x) => x.GetString() ?? "").ToList()
				: new List<string>();
			return await PhoneLeaveAsync(Str(body, "title"), Str(body, "text"), Str(body, "note"), readers);
		});
		app.MapGet("/api/albums", () => OnUi(() => Ok(PhoneAlbums())));
		app.MapGet("/api/albums/{id}", (string id) => OnUi(() => PhoneAlbum(id)));
		app.MapPost("/api/albums/{id}/comment", async (string id, Http.HttpContext ctx) =>
		{
			JsonElement body = await Body(ctx);
			return await OnUi(() => PhoneComment(id, Str(body, "photoId"), Str(body, "text"), Str(body, "replyTo")));
		});
		app.MapPost("/api/status", async (Http.HttpContext ctx) =>
		{
			JsonElement body = await Body(ctx);
			return await OnUi(delegate
			{
				SetManualStatus(Str(body, "status").Trim().Truncate(60));
				return Ok(PhoneHello());
			});
		});
		app.MapPost("/api/reality", async (Http.HttpContext ctx) =>
		{
			JsonElement body = await Body(ctx);
			return await OnUi(() => PhoneReality(Str(body, "id")));
		});
		app.MapPost("/api/settings", async (Http.HttpContext ctx) =>
		{
			JsonElement body = await Body(ctx);
			return await OnUi(() => PhoneSettings(body));
		});
		app.MapGet("/api/notify", (long? since) => OnUi(() => Ok(PhoneNotify(since ?? 0))));
		MapPhoneFeed(app);
		MapPhoneModels(app);
		MapPhoneMore(app);
	}

	// ---------------- Files ----------------

	private static Http.IResult WebFile(string name, string type)
	{
		Stream? s = typeof(MainWindow).Assembly.GetManifestResourceStream("phone/" + name);
		if (s == null)
		{
			return Http.Results.NotFound();
		}
		return Http.Results.Stream(s, type);
	}

	private static readonly Dictionary<string, string> FileTypes = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
	{
		[".png"] = "image/png",
		[".jpg"] = "image/jpeg",
		[".jpeg"] = "image/jpeg",
		[".webp"] = "image/webp",
		[".gif"] = "image/gif",
		[".bmp"] = "image/bmp",
		[".mp4"] = "video/mp4",
		[".webm"] = "video/webm",
		[".wav"] = "audio/wav",
		[".mp3"] = "audio/mpeg"
	};

	private async Task<Http.IResult> ServeFile(PhoneLink link, string sig, string encoded, int width)
	{
		string? path = link.Verify(sig, encoded);
		if (path == null || !File.Exists(path))
		{
			return Http.Results.NotFound();
		}
		string ext = Path.GetExtension(path);
		if (!FileTypes.TryGetValue(ext, out string? type))
		{
			return Http.Results.NotFound();
		}
		if (width > 0 && type.StartsWith("image/", StringComparison.Ordinal) && ext != ".gif")
		{
			string? small = await Task.Run(() => Thumbnail(link, path, Math.Clamp(width, 64, 2048)));
			if (small != null)
			{
				return Http.Results.File(small, "image/jpeg");
			}
		}
		return Http.Results.File(path, type, enableRangeProcessing: true);
	}

	/// <summary>A smaller copy of a picture for the phone (kept in Data\phone\thumbs), so pictures load quickly away from home.</summary>
	private static string? Thumbnail(PhoneLink link, string path, int width)
	{
		try
		{
			FileInfo info = new FileInfo(path);
			string key = link.Sign(path + "|" + info.Length + "|" + info.LastWriteTimeUtc.Ticks + "|" + width);
			string folder = Path.Combine(link.Folder, "thumbs");
			string target = Path.Combine(folder, key + ".jpg");
			if (File.Exists(target))
			{
				return target;
			}
			Directory.CreateDirectory(folder);
			int original;
			using (FileStream probe = File.OpenRead(path))
			{
				original = BitmapDecoder.Create(probe, BitmapCreateOptions.DelayCreation, BitmapCacheOption.None).Frames[0].PixelWidth;
			}
			BitmapImage image = new BitmapImage();
			using (FileStream fs = File.OpenRead(path))
			{
				image.BeginInit();
				image.CacheOption = BitmapCacheOption.OnLoad;
				image.StreamSource = fs;
				if (original > width)
				{
					image.DecodePixelWidth = width;
				}
				image.EndInit();
			}
			image.Freeze();
			JpegBitmapEncoder encoder = new JpegBitmapEncoder { QualityLevel = 84 };
			encoder.Frames.Add(BitmapFrame.Create(image));
			string temp = target + "." + Guid.NewGuid().ToString("N")[..6] + ".tmp";
			using (FileStream output = File.Create(temp))
			{
				encoder.Save(output);
			}
			File.Move(temp, target, overwrite: true);
			return target;
		}
		catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is NotSupportedException || ex is ArgumentException || ex is InvalidOperationException || ex is System.Runtime.InteropServices.COMException || ex is FileFormatException)
		{
			return null;
		}
	}

	private string? FileLink(string path, int width = 0)
	{
		if (phone == null || string.IsNullOrEmpty(path) || !File.Exists(path))
		{
			return null;
		}
		return phone.FileUrl(Path.GetFullPath(path), width);
	}

	private string? PictureOf(string personaId, int width = 160)
	{
		if (personaId.Length == 0)
		{
			return "/crest.png";
		}
		try
		{
			return FileLink(companion.ProfilePicturePath(personaId), width);
		}
		catch (PersonaConfigException)
		{
			return null;
		}
	}

	private static bool IsVideo(string path) => Path.GetExtension(path).Equals(".mp4", StringComparison.OrdinalIgnoreCase) || Path.GetExtension(path).Equals(".webm", StringComparison.OrdinalIgnoreCase);

	private object? PhoneMedia(string path, int width = 720)
	{
		if (string.IsNullOrEmpty(path) || !File.Exists(path))
		{
			return null;
		}
		if (IsVideo(path))
		{
			return new { kind = "video", url = FileLink(path) };
		}
		return new { kind = "image", url = FileLink(path, width), full = FileLink(path) };
	}

	// ---------------- What the phone reads ----------------

	private static string Hex(Color c) => "#" + c.R.ToString("X2") + c.G.ToString("X2") + c.B.ToString("X2");

	private object PhoneHello()
	{
		DateTimeOffset now = DateTimeOffset.Now;
		YourDay day = YourDay;
		List<object> realities = new List<object>();
		try
		{
			List<(string Id, string Name)> names = CompanionNames();
			foreach (Reality r in Realities.Stories)
			{
				realities.Add(new
				{
					id = r.Id,
					name = r.Name,
					active = r.Id == Realities.ActiveId,
					people = r.PersonaIds.Select((string p) => names.FirstOrDefault(((string Id, string Name) n) => n.Id == p).Name).Where((string n) => !string.IsNullOrEmpty(n)).ToList()
				});
			}
		}
		catch (Exception ex) when (ex is PersonaConfigException || ex is IOException)
		{
		}
		return new
		{
			name = Environment.MachineName,
			you = UserNameForCompanions(),
			status = new
			{
				text = day.StatusAt(now),
				following = day.FollowingSchedule(now),
				choices = day.Blocks.Select((YourBlock b) => b.Status).Concat(YourDay.Suggestions).Distinct(StringComparer.OrdinalIgnoreCase).ToList()
			},
			realities,
			living = settings.Living.Enabled,
			showThoughts = settings.Phone.ShowThoughts,
			thoughtColor = Hex(MarkupColors.ThoughtColor),
			actionColor = Hex(MarkupColors.ActionColor),
			modelReady = engine.Ready,
			busy,
			reactions = EmojiShortcodes.Reactions
		};
	}

	private object MoodOf(string personaId)
	{
		try
		{
			MoodState? m = companion.Moods.Current(personaId);
			return m == null ? null! : new { word = m.Word, strength = m.Strength, why = m.Why };
		}
		catch (Exception ex) when (ex is PersonaConfigException || ex is IOException || ex is JsonException)
		{
			return null!;
		}
	}

	private string DoingNow(string personaId)
	{
		string out_ = OutStatus(personaId);
		if (out_.Length > 0)
		{
			return out_;
		}
		try
		{
			Whereabouts? w = Whereabouts.Get(personaId);
			if (w != null && (w.Until == null || w.Until > DateTimeOffset.Now))
			{
				string doing = w.Asleep ? "Asleep" : w.Doing;
				string where = w.Where;
				return (doing.Length > 0 && where.Length > 0) ? doing + " · " + where : doing + where;
			}
		}
		catch (Exception ex) when (ex is PersonaConfigException || ex is IOException)
		{
		}
		return "";
	}

	private List<object> PhoneCompanions()
	{
		List<object> list = new List<object>();
		List<PersonaEntry> entries;
		try
		{
			entries = companion.Registry.Load().Personas.ToList();
		}
		catch (PersonaConfigException)
		{
			return list;
		}
		foreach (PersonaEntry e in entries.OrderBy((PersonaEntry p) => p.Self ? 1 : 0))
		{
			if (e.Self && !SelfReady)
			{
				continue;
			}
			List<ChatSession> theirs = chats.Where((ChatSession c) => c.PersonaId == e.Id && !c.Archived).OrderByDescending((ChatSession c) => c.Updated).ToList();
			list.Add(new
			{
				id = e.Id,
				name = e.Self ? SelfName() : e.Name,
				self = e.Self,
				picture = PictureOf(e.Id),
				live = IsLive(e.Id),
				setUp = companion.IsSetUp(e.Id),
				mood = e.Self ? null : MoodOf(e.Id),
				now = e.Self ? "" : DoingNow(e.Id),
				unread = theirs.Sum((ChatSession c) => c.Unread),
				lastChat = theirs.FirstOrDefault((ChatSession c) => c.Turns.Count > 0)?.Id ?? ""
			});
		}
		return list;
	}

	private static string Snippet(string text, int max = 90)
	{
		string plain = ThoughtMarkup.StripThoughts(GestureCues.Strip(MoodMarkup.Strip(text ?? "")));
		plain = ThoughtMarkup.Plain(Regex.Replace(plain, "<[^<>]{1,80}>", ""));
		plain = Regex.Replace(plain, "\\s+", " ").Trim();
		return plain.Length > max ? plain[..max].TrimEnd() + "…" : plain;
	}

	private List<object> PhoneChats()
	{
		return chats.Where((ChatSession c) => !c.Archived && c.Turns.Count > 0 && InActiveReality(c))
			.OrderByDescending((ChatSession c) => c.Updated)
			.Take(200)
			.Select((ChatSession c) =>
			{
				Turn? last = c.Turns.LastOrDefault((Turn t) => !(t.Arrival || t.Departure) || t.Answer.Trim().Length > 0);
				string snippet = last == null ? "" : last.Answer.Trim().Length > 0 ? Snippet(last.Answer) : last.User.Trim().Length > 0 ? "You: " + Snippet(last.User) : "";
				return (object)new
				{
					id = c.Id,
					title = c.Title,
					personaId = c.PersonaId,
					name = c.Speaker,
					picture = PictureOf(c.PersonaId),
					updated = c.Updated,
					snippet,
					unread = c.Unread,
					generating = busy && liveSession == c,
					now = c.IsCompanion ? DoingNow(c.PersonaId) : ""
				};
			}).ToList();
	}

	private List<object> Parts(string text, bool reply)
	{
		string s = text ?? "";
		if (reply)
		{
			s = SoundCues.ForDisplay(MoodMarkup.Strip(s));
			s = GestureCues.Strip(s);
			if (!settings.Phone.ShowThoughts)
			{
				s = ThoughtMarkup.StripThoughts(s);
			}
		}
		if (ThoughtMarkup.HasMarkup(s))
		{
			s = ThoughtMarkup.BalancePerLine(s);
		}
		return ThoughtMarkup.Parse(s).Where((MarkupPart p) => p.Text.Trim().Length > 0).Select((MarkupPart p) => (object)new
		{
			k = p.Kind == MarkupKind.Thought ? "t" : p.Kind == MarkupKind.Action ? "a" : "s",
			x = p.Text
		}).ToList();
	}

	private object TurnForPhone(ChatSession session, Turn t)
	{
		List<object> userPics = new List<object>();
		List<string> files = new List<string>();
		for (int i = 0; i < t.Attachments.Count; i++)
		{
			Attachment a = t.Attachments[i];
			if (a.FromProfile)
			{
				continue;
			}
			if (a.Kind == "image" && a.Base64.Length > 0)
			{
				userPics.Add("/api/chats/" + session.Id + "/att/" + t.Id + "/" + i);
			}
			else
			{
				files.Add(a.Name);
			}
		}
		bool generating = t.Status == "generating";
		string speaker = t.ByGuest ? t.SpeakerName : session.Speaker;
		string speakerPic = t.ByGuest ? PictureOf(t.SpeakerId) ?? "" : PictureOf(session.PersonaId) ?? "";
		return new
		{
			id = t.Id,
			at = t.Created,
			user = t.Unprompted ? null : Parts(t.User, reply: false),
			userPictures = userPics,
			userFiles = files,
			unprompted = t.Unprompted,
			followUp = t.FollowUp,
			arrival = t.Arrival,
			departure = t.Departure,
			note = (t.Arrival || t.Departure) ? (t.SpeakerName.Length > 0 ? t.SpeakerName : "Someone") + (t.Arrival ? " joined" : " left") : "",
			speaker,
			speakerPicture = speakerPic,
			reply = Parts(t.Answer, reply: true),
			status = t.Status,
			generating,
			byGuest = t.ByGuest,
			repliedAt = t.RepliedAt ?? t.AnsweredAt,
			pictures = t.Pictures.Select((string p) => PhoneMedia(p)).Where((object? m) => m != null).ToList(),
			reaction = t.Reaction,
			userReaction = t.UserReaction,
			mood = t.Mood
		};
	}

	private Http.IResult PhoneChat(string id, int last, string before, bool read)
	{
		ChatSession? s = chats.FirstOrDefault((ChatSession c) => c.Id == id);
		if (s == null)
		{
			return Problem("That chat isn't on the laptop any more.", 404);
		}
		if (read && s.IsCompanion)
		{
			PhoneMarkRead(s);
		}
		int end = s.Turns.Count;
		if (before.Length > 0)
		{
			int at = s.Turns.FindIndex((Turn t) => t.Id == before);
			if (at >= 0)
			{
				end = at;
			}
		}
		int count = Math.Clamp(last, 1, 200);
		int start = Math.Max(0, end - count);
		List<object> turns = new List<object>();
		for (int i = start; i < end; i++)
		{
			Turn t = s.Turns[i];
			if ((t.Arrival || t.Departure) && t.Answer.Trim().Length == 0 && t.Status == "complete")
			{
				turns.Add(new { id = t.Id, at = t.Created, note = (t.SpeakerName.Length > 0 ? t.SpeakerName : "Someone") + (t.Arrival ? " joined" : " left"), onlyNote = true });
				continue;
			}
			turns.Add(TurnForPhone(s, t));
		}
		return Ok(new
		{
			id = s.Id,
			title = s.Title,
			personaId = s.PersonaId,
			name = s.Speaker,
			picture = PictureOf(s.PersonaId),
			companion = s.IsCompanion,
			now = s.IsCompanion ? DoingNow(s.PersonaId) : "",
			location = s.Location,
			guests = s.PresentGuests.Select((ChatGuest g) => g.Name).ToList(),
			busy,
			generating = busy && liveSession == s,
			can = PhoneChatCan(s),
			more = start > 0,
			turns
		});
	}

	/// <summary>You've looked at the chat on your phone: her replies count as read (she knows, with read receipts on).</summary>
	private void PhoneMarkRead(ChatSession s)
	{
		DateTimeOffset now = DateTimeOffset.Now;
		bool changed = false;
		foreach (Turn t in s.Turns)
		{
			if (t.ReadAt == null && t.Status == "complete" && t.AnsweredAt != null && !string.IsNullOrWhiteSpace(t.Answer))
			{
				t.ReadAt = now;
				changed = true;
			}
		}
		if (!changed)
		{
			return;
		}
		try
		{
			store.SaveChat(s);
		}
		catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
		{
		}
		RefreshChatRows();
	}

	private Http.IResult PhoneAttachment(string id, string turnId, int index)
	{
		Turn? t = chats.FirstOrDefault((ChatSession c) => c.Id == id)?.Turns.FirstOrDefault((Turn x) => x.Id == turnId);
		if (t == null || index < 0 || index >= t.Attachments.Count || t.Attachments[index].Kind != "image")
		{
			return Http.Results.NotFound();
		}
		Attachment a = t.Attachments[index];
		try
		{
			return Http.Results.Bytes(Convert.FromBase64String(a.Base64), a.MimeType.Length > 0 ? a.MimeType : "image/jpeg");
		}
		catch (FormatException)
		{
			return Http.Results.NotFound();
		}
	}

	// ---------------- Sending from the phone ----------------

	/// <summary>
	/// Your message from the phone goes through the laptop's own message box: the chat opens on the laptop, your words go
	/// in, and it's sent exactly as if you'd typed it there. Whatever you'd left half-typed on the laptop is put back after.
	/// </summary>
	private async Task<Http.IResult> PhoneSendAsync(string id, string text, string image, string imageName, string file = "")
	{
		text = (text ?? "").Trim();
		// A picture already on the laptop (from an album or My Media), named by the signed link the phone was given.
		string onLaptop = file.Length > 0 ? PathOfLink(file) ?? "" : "";
		if (file.Length > 0 && onLaptop.Length == 0)
		{
			return Problem("That picture isn't on the laptop any more.", 404);
		}
		if (text.Length == 0 && image.Length == 0 && onLaptop.Length == 0)
		{
			return Problem("There's nothing to send.");
		}
		if (text.Length > 100000)
		{
			return Problem("That message is too long.");
		}
		string picturePath = onLaptop;
		if (picturePath.Length == 0 && image.Length > 0)
		{
			try
			{
				byte[] bytes = Convert.FromBase64String(image.Contains(',') ? image[(image.IndexOf(',') + 1)..] : image);
				string ext = Path.GetExtension(imageName ?? "").ToLowerInvariant();
				if (ext != ".png" && ext != ".jpg" && ext != ".jpeg" && ext != ".webp")
				{
					ext = ".jpg";
				}
				string folder = Path.Combine(phone!.Folder, "from-phone");
				Directory.CreateDirectory(folder);
				string name = Path.GetFileNameWithoutExtension(imageName ?? "");
				name = Regex.Replace(name.Length > 0 ? name : "photo", "[^A-Za-z0-9 _-]", "").Truncate(40);
				picturePath = Path.Combine(folder, DateTime.Now.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture) + "-" + (name.Length > 0 ? name : "photo") + ext);
				await File.WriteAllBytesAsync(picturePath, bytes);
			}
			catch (Exception ex) when (ex is FormatException || ex is IOException || ex is UnauthorizedAccessException)
			{
				return Problem("The picture couldn't be received: " + ex.Message);
			}
		}
		if (!await phoneSends.WaitAsync(TimeSpan.FromMinutes(3)))
		{
			return Problem("Aquila is still sending your last message. Try again in a moment.", 409);
		}
		try
		{
			// Wait (a little) for a reply in progress to finish: the laptop sends one message at a time.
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
				string draft = Composer.Text;
				List<Attachment> stashed = pendingAttachments.ToList();
				pendingAttachments.Clear();
				if (picturePath.Length > 0)
				{
					await StageFilesAsync(new[] { picturePath });
					if (pendingAttachments.Count == 0)
					{
						pendingAttachments.AddRange(stashed);
						RenderAttachmentChips();
						return Problem("The picture couldn't be attached (see the laptop for why).");
					}
				}
				int before = s.Turns.Count;
				Composer.Text = text;
				Task sending = SendAsync();
				_ = PutBackAfter(sending, draft, stashed);
				// Wait until her reply has started (or the send gave up, e.g. the model is still loading).
				for (int i = 0; i < 600 && s.Turns.Count == before && !sending.IsCompleted; i++)
				{
					await Task.Delay(100);
				}
				if (s.Turns.Count == before)
				{
					if (Composer.Text == text)
					{
						Composer.Text = draft;
					}
					return Problem("Aquila couldn't send it yet (the model may still be loading). Try again in a minute.", 409);
				}
				return Ok(new { ok = true, turnId = s.Turns[^1].Id });
			});
		}
		finally
		{
			phoneSends.Release();
		}
	}

	private async Task PutBackAfter(Task sending, string draft, List<Attachment> stashed)
	{
		try
		{
			await sending;
		}
		catch (Exception)
		{
		}
		if (Composer.Text.Length == 0 && draft.Length > 0)
		{
			Composer.Text = draft;
		}
		foreach (Attachment a in stashed)
		{
			if (!pendingAttachments.Any((Attachment p) => p.ContentDigest == a.ContentDigest))
			{
				pendingAttachments.Add(a);
			}
		}
		if (stashed.Count > 0)
		{
			RenderAttachmentChips();
		}
	}

	private Http.IResult PhoneNewChat(string personaId)
	{
		if (busy)
		{
			return Problem("Aquila is busy with a reply. Try again when it's done.", 409);
		}
		string name = "";
		if (personaId.Length > 0)
		{
			try
			{
				PersonaEntry? entry = companion.Registry.Load().Personas.FirstOrDefault((PersonaEntry p) => p.Id == personaId);
				if (entry == null)
				{
					return Problem("That companion isn't on the laptop.", 404);
				}
				name = entry.Self ? SelfName() : entry.Name;
			}
			catch (PersonaConfigException ex)
			{
				return Problem(ex.Message);
			}
			if (!IsLive(personaId) && Realities.Of(personaId) is Reality theirs)
			{
				SwitchReality(theirs.Id, pickChat: false);
			}
		}
		ShowScreen(Screens.Chats);
		NewChat(personaId, name);
		return current == null ? Problem("A new chat couldn't be started.") : Ok(new { id = current.Id });
	}

	private Http.IResult PhoneStop(string id)
	{
		if (busy && liveSession?.Id == id)
		{
			operation?.Cancel();
		}
		return Ok(new { ok = true });
	}

	private Http.IResult PhoneReact(string id, string turnId, string emoji)
	{
		ChatSession? s = chats.FirstOrDefault((ChatSession c) => c.Id == id);
		Turn? t = s?.Turns.FirstOrDefault((Turn x) => x.Id == turnId);
		if (s == null || t == null || t.Status != "complete")
		{
			return Problem("That message isn't there any more.", 404);
		}
		if (emoji.Length > 0 && !EmojiShortcodes.Reactions.Contains(emoji))
		{
			return Problem("That reaction isn't one of the choices.");
		}
		t.UserReaction = t.UserReaction == emoji ? "" : emoji;
		try
		{
			store.SaveChat(s);
		}
		catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
		{
			return Problem("The reaction couldn't be saved: " + ex.Message);
		}
		if (current == s && !busy)
		{
			RenderChat();
		}
		return Ok(new { ok = true, userReaction = t.UserReaction });
	}

	// ---------------- A companion's life ----------------

	private sealed record PhoneLifeParts(string Today, object? Life, List<object> Days, List<object> Works);

	/// <summary>A companion's page for the phone. Her diary and works are read from disk away from the window, so opening her never stalls Aquila.</summary>
	private async Task<Http.IResult> PhoneCompanionAsync(string id)
	{
		(PersonaEntry? entry, string error, LifeStore? lifeStore, WorkStore? workStore, DailyStateStore? todayStore) = await OnUi(StoresFor);
		if (error.Length > 0)
		{
			return Problem(error);
		}
		if (entry == null)
		{
			return Problem("That companion isn't on the laptop.", 404);
		}
		PhoneLifeParts parts = lifeStore == null ? new PhoneLifeParts("", null, new List<object>(), new List<object>()) : await Task.Run(() => PhoneLifeOf(id, lifeStore, workStore!, todayStore!));
		return await OnUi(() => PhoneCompanion(id, entry, parts));

		(PersonaEntry?, string, LifeStore?, WorkStore?, DailyStateStore?) StoresFor()
		{
			try
			{
				PersonaEntry? e = companion.Registry.Load().Personas.FirstOrDefault((PersonaEntry p) => p.Id == id);
				if (e == null || e.Self)
				{
					return (e, "", null, null, null);
				}
				return (e, "", Life, WorkShelf, Today);
			}
			catch (PersonaConfigException ex)
			{
				return (null, ex.Message, null, null, null);
			}
		}
	}

	private PhoneLifeParts PhoneLifeOf(string id, LifeStore Life, WorkStore WorkShelf, DailyStateStore Today)
	{
		DateTimeOffset now = DateTimeOffset.Now;
		string today = "";
		object? life = null;
		List<object> days = new List<object>();
		List<object> works = new List<object>();
		try
		{
			today = Today.Load(id, now)?.Line(now) ?? "";
		}
		catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is JsonException)
		{
		}
		try
		{
			LifeBook book = Life.Load(id);
			life = new
			{
				pursuits = book.Pursuits.OrderBy((Pursuit p) => p.Status == OwnDays.Active ? 0 : 1).ThenByDescending((Pursuit p) => p.LastAt).Take(12).Select((Pursuit p) => new
				{
					title = p.Title,
					want = p.Want,
					progress = p.Progress,
					status = p.Status,
					notes = p.Notes.TakeLast(3).ToList()
				}).ToList(),
				interests = book.ActiveInterests.Select((Interest i) => new { name = i.Name, why = i.Why }).ToList(),
				people = book.People.OrderByDescending((LifePerson p) => p.LastSeen).Take(20).Select((LifePerson p) => new { name = p.Name, who = p.Who, feeling = p.Feeling, times = p.Times }).ToList(),
				places = book.Places.OrderByDescending((LifePlace p) => p.LastVisit).Take(20).Select((LifePlace p) => new { name = p.Name, what = p.What, visits = p.Visits }).ToList()
			};
			foreach (string day in Life.Days(id).OrderByDescending((string d) => d).Take(7))
			{
				List<Outing> outings = Life.Read(id, day);
				if (outings.Count == 0)
				{
					continue;
				}
				days.Add(new
				{
					day,
					outings = outings.OrderByDescending((Outing o) => o.At).Select((Outing o) => new
					{
						at = o.At,
						title = o.PursuitTitle,
						intent = o.Intent,
						place = o.Place,
						outcome = o.Outcome,
						night = o.Night,
						summary = o.Summary,
						scene = o.Scene,
						consequences = o.Consequences,
						mood = o.MoodWord,
						picture = PhoneMedia(o.Picture)
					}).ToList()
				});
			}
		}
		catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is JsonException || ex is PersonaConfigException)
		{
		}
		try
		{
			foreach (Work w in WorkShelf.All(id).OrderByDescending((Work w) => w.LastAt))
			{
				works.Add(new
				{
					title = w.Title,
					kind = w.Kind,
					pieces = w.Current.OrderByDescending((WorkPiece p) => p.At).Select((WorkPiece p) => new { heading = p.Heading, text = p.Text, at = p.At, note = p.Note }).ToList()
				});
			}
		}
		catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is JsonException || ex is PersonaConfigException)
		{
		}
		return new PhoneLifeParts(today, life, days, works);
	}

	private static T Step<T>(string what, Func<T> work)
	{
		FreezeWatch.Note("Phone page: " + what);
		return work();
	}

	private Http.IResult PhoneCompanion(string id, PersonaEntry entry, PhoneLifeParts parts)
	{
		// Each step is noted, so if one ever stalls the window the freeze log names it.
		string name = Step("name", () => entry.Self ? SelfName() : entry.Name);
		string? picture = Step("picture", () => PictureOf(id, 480));
		bool live = Step("live", () => IsLive(id));
		object? mood = entry.Self ? null : Step("mood", () => MoodOf(id));
		string now = entry.Self ? "" : Step("doing", () => DoingNow(id));
		object? place = entry.Self ? null : Step("place", () => PhonePlace(id, null));
		object? weather = entry.Self ? null : Step("weather", () => PhoneWeather(id));
		FreezeWatch.Note("Phone page: chats");
		return Ok(new
		{
			id,
			name,
			self = entry.Self,
			picture,
			live,
			mood,
			now,
			place,
			weather,
			today = parts.Today,
			life = parts.Life,
			days = parts.Days,
			works = parts.Works,
			chats = chats.Where((ChatSession c) => c.PersonaId == id && !c.Archived && c.Turns.Count > 0).OrderByDescending((ChatSession c) => c.Updated).Take(30).Select((ChatSession c) => new { id = c.Id, title = c.Title, updated = c.Updated, unread = c.Unread }).ToList()
		});
	}

	private Http.IResult PhoneJournal(string id, string kind)
	{
		try
		{
			IEnumerable<JournalEntry> all = Journal.Read(id);
			all = kind == "dreams" ? all.Where((JournalEntry e) => e.Kind == ThoughtKinds.Dream) : kind == "thoughts" ? all.Where((JournalEntry e) => e.Kind != ThoughtKinds.Dream) : all;
			return Ok(all.Reverse().Take(80).Select((JournalEntry e) => new
			{
				id = e.Id,
				at = e.At,
				kind = e.Kind,
				icon = ThoughtKinds.Icon(e.Kind),
				text = e.Text,
				picture = PhoneMedia(e.Picture),
				video = PhoneMedia(e.Video),
				mood = e.MoodWord,
				message = e.Message
			}).ToList());
		}
		catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is PersonaConfigException)
		{
			return Problem(ex.Message);
		}
	}

	// ---------------- Playground ----------------

	private object PhonePlayground()
	{
		List<Drop> drops;
		try
		{
			drops = Tray.All().OrderByDescending((Drop d) => d.At).ToList();
		}
		catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is JsonException || ex is PersonaConfigException)
		{
			drops = new List<Drop>();
		}
		return new
		{
			people = PlaygroundPeople().Select(((string Id, string Name) p) => new { id = p.Id, name = p.Name, picture = PictureOf(p.Id) }).ToList(),
			forYou = drops.Where((Drop d) => !d.FromYou).Take(60).Select((Drop d) => new
			{
				id = d.Id,
				at = d.At,
				from = d.FromName,
				fromPicture = PictureOf(d.From),
				title = d.Title,
				kind = d.Kind,
				note = d.Note,
				seen = d.Seen,
				pictures = d.Pictures.Count
			}).ToList(),
			fromYou = drops.Where((Drop d) => d.FromYou).Take(60).Select((Drop d) => new
			{
				id = d.Id,
				at = d.At,
				title = d.Title,
				note = d.Note,
				pictures = d.Pictures.Count,
				readers = d.Readers.Select((DropReader r) => new { name = r.Name, status = r.Status, percent = r.Percent(d.Chars), takeaway = r.Takeaway, words = ReaderWords(d, r) }).ToList()
			}).ToList()
		};
	}

	private Http.IResult PhoneDrop(string id)
	{
		Drop? d;
		string text;
		try
		{
			d = Tray.Load(id);
			if (d == null)
			{
				return Problem("That isn't in the Playground any more.", 404);
			}
			text = d.IsPictures ? "" : Tray.Text(id);
			if (!d.FromYou && !d.Seen)
			{
				d.Seen = true;
				Tray.Save(d);
				ShowPlaygroundBadge();
			}
		}
		catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is JsonException || ex is PersonaConfigException)
		{
			return Problem(ex.Message);
		}
		return Ok(new
		{
			id = d.Id,
			at = d.At,
			fromYou = d.FromYou,
			from = d.FromName,
			title = d.Title,
			kind = d.Kind,
			note = d.Note,
			source = d.Source,
			text = text.Length > 400000 ? text[..400000] + "\n\n[…the rest is on the laptop]" : text,
			pictures = d.Pictures.Select((string key) => PhoneMedia(PicturePath(d, key))).Where((object? m) => m != null).ToList(),
			readers = d.Readers.Select((DropReader r) => new
			{
				name = r.Name,
				status = r.Status,
				percent = r.Percent(d.Chars),
				takeaway = r.Takeaway,
				words = ReaderWords(d, r),
				sessions = r.Sessions.Select((ReadingSession s) => new { at = s.At, thoughts = s.Thoughts, quote = s.Quote, mood = s.MoodWord }).ToList()
			}).ToList()
		});
	}

	private async Task<Http.IResult> PhoneLeaveAsync(string title, string text, string note, List<string> readerIds)
	{
		List<(string Id, string Name)> readers = await OnUi(() => PlaygroundPeople().Where(((string Id, string Name) p) => readerIds.Contains(p.Id)).ToList());
		if (readers.Count == 0)
		{
			return Problem("Pick who it's for first.");
		}
		text = (text ?? "").Trim();
		string source = "";
		if (Regex.IsMatch(text, "^https?://\\S+$", RegexOptions.IgnoreCase))
		{
			try
			{
				Settings web = await OnUi(() => JsonSerializer.Deserialize<Settings>(JsonSerializer.Serialize(settings)) ?? new Settings());
				web.WebMode = "Automatic";
				using WebAccess access = new WebAccess(web, new List<WebSource>(), delegate { });
				using CancellationTokenSource cts = new CancellationTokenSource(TimeSpan.FromSeconds(45));
				(string pageTitle, string pageText) = await access.ReadWholePageAsync(text, cts.Token);
				source = text;
				text = pageText;
				if (title.Trim().Length == 0)
				{
					title = pageTitle;
				}
			}
			catch (Exception ex) when (ex is IOException || ex is System.Net.Http.HttpRequestException || ex is ArgumentException || ex is OperationCanceledException || ex is InvalidOperationException || ex is RegexMatchTimeoutException || ex is UriFormatException)
			{
				return Problem("That page couldn't be fetched: " + ex.Message + " You can paste its text instead.");
			}
		}
		if (Playground.Clean(text).Length < 40)
		{
			return Problem("There's not enough to read yet: paste some text or a link.");
		}
		return await OnUi(delegate
		{
			try
			{
				Drop drop = Playground.FromYouTo(title.Trim(), text, (note ?? "").Trim(), source, readers, DateTimeOffset.Now);
				Tray.Add(drop, text);
			}
			catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is PersonaConfigException)
			{
				return Problem("It couldn't be saved: " + ex.Message);
			}
			if (screen == Screens.Playground)
			{
				RefreshPage();
			}
			bool wait = !settings.Living.Enabled && readers.Any(((string Id, string Name) r) => !IsSelf(r.Id));
			return Ok(new { ok = true, note = "Left for " + Names(readers.Select(((string Id, string Name) r) => r.Name).ToList()) + ". They'll read it in their own time" + (wait ? ", once Living mode is on (it's off now)." : ".") });
		});
	}

	// ---------------- Albums ----------------

	private string OwnerName(Album a, List<(string Id, string Name)> names) => a.OwnedByYou ? "Yours" : (names.FirstOrDefault(((string Id, string Name) n) => n.Id == a.Owner).Name ?? "Someone") + "'s";

	private List<object> PhoneAlbums()
	{
		List<(string Id, string Name)> names = CompanionNames();
		try
		{
			return AlbumShelf.All().OrderByDescending((Album a) => a.LastActivity).Select((Album a) => (object)new
			{
				id = a.Id,
				name = a.Name,
				description = a.Description,
				owner = OwnerName(a, names),
				count = a.Photos.Count,
				unseen = a.Unseen,
				cover = a.Photos.Select((AlbumPhoto p) => p.Path).Where(File.Exists).Select((string p) => FileLink(p, 360)).FirstOrDefault()
			}).ToList();
		}
		catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is JsonException || ex is PersonaConfigException)
		{
			return new List<object>();
		}
	}

	private Http.IResult PhoneAlbum(string id)
	{
		List<(string Id, string Name)> names = CompanionNames();
		Album? a;
		try
		{
			a = AlbumShelf.Load(id);
		}
		catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is JsonException || ex is PersonaConfigException)
		{
			return Problem(ex.Message);
		}
		if (a == null)
		{
			return Problem("That album isn't there any more.", 404);
		}
		object result = new
		{
			id = a.Id,
			name = a.Name,
			description = a.Description,
			owner = OwnerName(a, names),
			photos = a.Photos.Select((AlbumPhoto p) => new
			{
				id = p.Id,
				thumb = FileLink(p.Path, 360),
				full = FileLink(p.Path, 1400),
				added = p.Added,
				caption = p.Caption,
				reactions = p.Reactions.Select((PhotoReaction r) => new { name = r.Name, emoji = r.Emoji }).ToList(),
				comments = p.Comments.OrderBy((PhotoComment c) => c.At).Select((PhotoComment c) => new { id = c.Id, name = c.Name, text = c.Text, at = c.At, replyTo = c.ReplyTo, mine = c.By == Albums.You, fresh = !c.Seen && c.By != Albums.You }).ToList()
			}).ToList()
		};
		// Opening it on the phone counts as seeing their comments.
		if (a.Photos.Any((AlbumPhoto p) => p.Comments.Any((PhotoComment c) => !c.Seen)))
		{
			foreach (PhotoComment c in a.Photos.SelectMany((AlbumPhoto p) => p.Comments))
			{
				c.Seen = true;
			}
			try
			{
				AlbumShelf.Save(a);
			}
			catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is PersonaConfigException)
			{
			}
		}
		return Ok(result);
	}

	private Http.IResult PhoneComment(string albumId, string photoId, string text, string replyTo)
	{
		text = (text ?? "").Trim();
		if (text.Length == 0)
		{
			return Problem("Write something first.");
		}
		try
		{
			Album? a = AlbumShelf.Load(albumId);
			AlbumPhoto? p = a?.Photos.FirstOrDefault((AlbumPhoto x) => x.Id == photoId);
			if (a == null || p == null)
			{
				return Problem("That picture isn't there any more.", 404);
			}
			p.Comments.Add(new PhotoComment { By = Albums.You, Name = UserNameForCompanions(), Text = text.Truncate(2000), At = DateTimeOffset.Now, Seen = true, ReplyTo = replyTo ?? "" });
			AlbumShelf.Save(a);
		}
		catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is JsonException || ex is PersonaConfigException)
		{
			return Problem(ex.Message);
		}
		return PhoneAlbum(albumId);
	}

	// ---------------- Settings from the phone ----------------

	private Http.IResult PhoneReality(string id)
	{
		if (busy)
		{
			return Problem("Wait until the current reply finishes.", 409);
		}
		if (!Realities.All.Any((Reality r) => r.Id == id))
		{
			return Problem("That reality isn't there any more.", 404);
		}
		if (Realities.ActiveId != id)
		{
			SwitchReality(id);
		}
		return Ok(PhoneHello());
	}

	private Http.IResult PhoneSettings(JsonElement body)
	{
		if (body.ValueKind != JsonValueKind.Object)
		{
			return Problem("Nothing to change.");
		}
		if (body.TryGetProperty("living", out JsonElement living) && (living.ValueKind == JsonValueKind.True || living.ValueKind == JsonValueKind.False))
		{
			settings.Living.Enabled = living.ValueKind == JsonValueKind.True;
			lastThought.Clear();
			ShowLivingButton();
		}
		if (body.TryGetProperty("showThoughts", out JsonElement thoughts) && (thoughts.ValueKind == JsonValueKind.True || thoughts.ValueKind == JsonValueKind.False))
		{
			settings.Phone.ShowThoughts = thoughts.ValueKind == JsonValueKind.True;
		}
		SaveSettingsQuietly();
		return Ok(PhoneHello());
	}

	// ---------------- Notifications ----------------

	/// <summary>What's new since the phone last asked: her messages you haven't read, things left for you in the
	/// Playground, and comments on album pictures.</summary>
	private object PhoneNotify(long sinceMs)
	{
		DateTimeOffset now = DateTimeOffset.Now;
		DateTimeOffset since = sinceMs <= 0 ? now : DateTimeOffset.FromUnixTimeMilliseconds(sinceMs);
		List<object> items = new List<object>();
		foreach (ChatSession c in chats.Where((ChatSession c) => c.IsCompanion && !c.Archived))
		{
			foreach (Turn t in c.Turns)
			{
				if (t.Status == "complete" && t.ReadAt == null && t.AnsweredAt is DateTimeOffset answered && answered > since && !string.IsNullOrWhiteSpace(t.Answer))
				{
					items.Add(new { kind = "message", chatId = c.Id, title = t.ByGuest ? t.SpeakerName : c.PersonaName, text = Snippet(t.Answer, 160), at = answered, picture = PictureOf(t.ByGuest ? t.SpeakerId : c.PersonaId) });
				}
			}
		}
		try
		{
			foreach (Drop d in Tray.All().Where((Drop d) => !d.FromYou && !d.Seen && d.At > since))
			{
				items.Add(new { kind = "playground", dropId = d.Id, title = d.FromName + " left you something", text = d.Title, at = d.At, picture = PictureOf(d.From) });
			}
		}
		catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is JsonException || ex is PersonaConfigException)
		{
		}
		try
		{
			foreach (Album a in AlbumShelf.All())
			{
				foreach (AlbumPhoto p in a.Photos)
				{
					foreach (PhotoComment c in p.Comments.Where((PhotoComment c) => c.By != Albums.You && !c.Seen && c.At > since))
					{
						items.Add(new { kind = "album", albumId = a.Id, title = c.Name + " commented in " + a.Name, text = c.Text.Truncate(160), at = c.At, picture = PictureOf(c.By) });
					}
				}
			}
		}
		catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is JsonException || ex is PersonaConfigException)
		{
		}
		FeedNotify(items, since);
		return new { now = now.ToUnixTimeMilliseconds(), items = items.Take(20).ToList() };
	}
}
