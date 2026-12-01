using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using AquilaLocal.Companion;
using AquilaLocal.Companion.Pictures;
using Http = Microsoft.AspNetCore.Http;
using WebApp = Microsoft.AspNetCore.Builder.WebApplication;
using Microsoft.AspNetCore.Builder;

namespace AquilaLocal;

/// <summary>The feed on your phone: see everything posted, post your own photos (only to the companions you pick), react and comment.</summary>
public partial class MainWindow
{
	private void MapPhoneFeed(WebApp app)
	{
		app.MapGet("/api/feed", (int? read) => OnUi(() => Ok(PhoneFeed(read == 1))));
		app.MapGet("/api/feed/{id}", (string id) => OnUi(() => PhoneFeedPost(id)));
		app.MapPost("/api/feed", async (Http.HttpContext ctx) =>
		{
			JsonElement body = await Body(ctx);
			List<string> people = body.ValueKind == JsonValueKind.Object && body.TryGetProperty("people", out JsonElement r) && r.ValueKind == JsonValueKind.Array
				? r.EnumerateArray().Where((JsonElement x) => x.ValueKind == JsonValueKind.String).Select((JsonElement x) => x.GetString() ?? "").ToList()
				: new List<string>();
			return await PhonePostAsync(Str(body, "image"), Str(body, "caption"), people);
		});
		app.MapPost("/api/feed/{id}/comment", async (string id, Http.HttpContext ctx) =>
		{
			JsonElement body = await Body(ctx);
			return await OnUi(() => PhoneFeedComment(id, Str(body, "text"), Str(body, "replyTo")));
		});
		app.MapPost("/api/feed/{id}/react", async (string id, Http.HttpContext ctx) =>
		{
			JsonElement body = await Body(ctx);
			return await OnUi(() => PhoneFeedReact(id, Str(body, "emoji")));
		});
		app.MapPost("/api/feed/{id}/delete", (string id) => OnUi(() => PhoneFeedDelete(id)));
	}

	private object FeedPostForPhone(FeedPost p, List<(string Id, string Name)> names)
	{
		string NameOf(string id) => id == Feed.You ? "You" : names.FirstOrDefault(((string Id, string Name) n) => n.Id == id).Name ?? "";
		List<string> audience = names.Where(((string Id, string Name) n) => n.Id != p.By && Feed.MaySee(p, n.Id, FeedScore, SameWorld)).Select(((string Id, string Name) n) => n.Name).ToList();
		return new
		{
			id = p.Id,
			by = p.By,
			name = p.ByYou ? "You" : p.Name,
			mine = p.ByYou,
			avatar = p.ByYou ? "/crest.png" : PictureOf(p.By),
			at = p.At,
			thumb = FileLink(p.Path, 720),
			full = FileLink(p.Path, 1400),
			caption = p.Caption,
			place = p.Place,
			tags = p.Tags.Where((string t) => t != p.By).Select((string t) => new { id = t, name = NameOf(t) }).ToList(),
			// Who of your companions can see it (besides whoever posted it).
			audience,
			isPrivate = p.WithYou,
			fresh = !p.ByYou && !p.Seen,
			reactions = p.Reactions.Select((PhotoReaction r) => new { name = r.By == Feed.You ? "You" : r.Name, emoji = r.Emoji, mine = r.By == Feed.You }).ToList(),
			comments = p.Comments.OrderBy((PhotoComment c) => c.At).Select((PhotoComment c) => new
			{
				id = c.Id,
				name = c.By == Feed.You ? "You" : c.Name,
				text = c.Text,
				at = c.At,
				replyTo = c.ReplyTo,
				mine = c.By == Feed.You,
				fresh = !c.Seen && c.By != Feed.You,
				avatar = c.By == Feed.You ? "/crest.png" : PictureOf(c.By, 96)
			}).ToList()
		};
	}

	private object PhoneFeed(bool read)
	{
		List<(string Id, string Name)> names = CompanionNames();
		try
		{
			FeedStore shelf = FeedShelf;
			List<FeedPost> all = shelf.All().Take(60).ToList();
			List<object> posts = all.Select((FeedPost p) => FeedPostForPhone(p, names)).ToList();
			if (read)
			{
				foreach (FeedPost p in all.Where((FeedPost p) => !p.Seen || p.Comments.Any((PhotoComment c) => !c.Seen)))
				{
					p.Seen = true;
					foreach (PhotoComment c in p.Comments)
					{
						c.Seen = true;
					}
					shelf.Save(p);
				}
			}
			return new { posts, people = names.Select(((string Id, string Name) n) => new { id = n.Id, name = n.Name, avatar = PictureOf(n.Id, 96) }).ToList() };
		}
		catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is JsonException || ex is PersonaConfigException)
		{
			return new { posts = new List<object>(), people = new List<object>(), error = ex.Message };
		}
	}

	private Http.IResult PhoneFeedPost(string id)
	{
		try
		{
			FeedPost? p = FeedShelf.Load(id);
			return p == null ? Problem("That post isn't there any more.", 404) : Ok(FeedPostForPhone(p, CompanionNames()));
		}
		catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is JsonException || ex is PersonaConfigException)
		{
			return Problem(ex.Message);
		}
	}

	private async Task<Http.IResult> PhonePostAsync(string image, string caption, List<string> people)
	{
		caption = (caption ?? "").Trim().Truncate(Feed.MaxCaptionChars * 3);
		if (image.Length == 0)
		{
			return Problem("Pick a photo first.");
		}
		List<(string Id, string Name)> names = await OnUi(() => CompanionNames());
		people = people.Where((string p) => names.Any(((string Id, string Name) n) => n.Id == p)).Distinct().ToList();
		if (people.Count == 0)
		{
			return Problem("Pick who it's for: only they will see it.");
		}
		string path;
		try
		{
			byte[] bytes = Convert.FromBase64String(image.Contains(',') ? image[(image.IndexOf(',') + 1)..] : image);
			string folder = FeedShelf.FilesFolder;
			Directory.CreateDirectory(folder);
			path = Path.Combine(folder, DateTime.Now.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture) + "-" + Guid.NewGuid().ToString("N")[..6] + ".jpg");
			await File.WriteAllBytesAsync(path, bytes);
		}
		catch (Exception ex) when (ex is FormatException || ex is IOException || ex is UnauthorizedAccessException)
		{
			return Problem("The photo couldn't be received: " + ex.Message);
		}
		return await OnUi(delegate
		{
			FeedPost post = new FeedPost
			{
				By = Feed.You,
				Name = UserNameForCompanions(),
				At = DateTimeOffset.Now,
				Path = path,
				Caption = caption,
				Tags = people,
				Seen = true
			};
			try
			{
				FeedShelf.Save(post);
			}
			catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is PersonaConfigException)
			{
				return Problem(ex.Message);
			}
			FeedChanged?.Invoke();
			return Ok(FeedPostForPhone(post, names));
		});
	}

	private Http.IResult PhoneFeedComment(string id, string text, string replyTo)
	{
		text = (text ?? "").Trim();
		if (text.Length == 0)
		{
			return Problem("Write something first.");
		}
		try
		{
			FeedPost? p = FeedShelf.Load(id);
			if (p == null)
			{
				return Problem("That post isn't there any more.", 404);
			}
			p.Comments.Add(new PhotoComment { By = Feed.You, Name = UserNameForCompanions(), Text = text.Truncate(2000), At = DateTimeOffset.Now, Seen = true, ReplyTo = p.Comments.Any((PhotoComment c) => c.Id == replyTo) ? replyTo : "" });
			FeedShelf.Save(p);
			return Ok(FeedPostForPhone(p, CompanionNames()));
		}
		catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is JsonException || ex is PersonaConfigException)
		{
			return Problem(ex.Message);
		}
	}

	private Http.IResult PhoneFeedReact(string id, string emoji)
	{
		emoji = (emoji ?? "").Trim();
		if (emoji.Length > 0 && !Albums.IsEmoji(emoji))
		{
			return Problem("That isn't an emoji.");
		}
		try
		{
			FeedPost? p = FeedShelf.Load(id);
			if (p == null)
			{
				return Problem("That post isn't there any more.", 404);
			}
			bool same = p.Reactions.Any((PhotoReaction r) => r.By == Feed.You && r.Emoji == emoji);
			p.Reactions.RemoveAll((PhotoReaction r) => r.By == Feed.You);
			if (emoji.Length > 0 && !same)
			{
				p.Reactions.Add(new PhotoReaction { By = Feed.You, Name = UserNameForCompanions(), Emoji = emoji, At = DateTimeOffset.Now });
			}
			FeedShelf.Save(p);
			return Ok(FeedPostForPhone(p, CompanionNames()));
		}
		catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is JsonException || ex is PersonaConfigException)
		{
			return Problem(ex.Message);
		}
	}

	private Http.IResult PhoneFeedDelete(string id)
	{
		try
		{
			FeedPost? p = FeedShelf.Load(id);
			if (p == null)
			{
				return Ok(new { deleted = true });
			}
			if (!p.ByYou)
			{
				return Problem("You can only delete your own posts.", 403);
			}
			FeedShelf.Delete(id);
			return Ok(new { deleted = true });
		}
		catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is JsonException || ex is PersonaConfigException)
		{
			return Problem(ex.Message);
		}
	}

	/// <summary>New posts and comments from them since the phone last asked.</summary>
	private void FeedNotify(List<object> items, DateTimeOffset since)
	{
		try
		{
			foreach (FeedPost p in FeedShelf.All().Take(60))
			{
				if (!p.ByYou && !p.Seen && p.At > since)
				{
					items.Add(new { kind = "feed", postId = p.Id, title = p.Name + " posted a photo", text = p.Caption.Truncate(160), at = p.At, picture = PictureOf(p.By) });
				}
				foreach (PhotoComment c in p.Comments.Where((PhotoComment c) => c.By != Feed.You && !c.Seen && c.At > since))
				{
					items.Add(new { kind = "feed", postId = p.Id, title = c.Name + " commented on " + (p.ByYou ? "your photo" : p.By == c.By ? "their photo" : p.Name + "'s photo"), text = c.Text.Truncate(160), at = c.At, picture = PictureOf(c.By) });
				}
			}
		}
		catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is JsonException || ex is PersonaConfigException)
		{
		}
	}
}
