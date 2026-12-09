using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using AquilaLocal.Companion;
using AquilaLocal.Companion.Group;
using AquilaLocal.Companion.Living;
using AquilaLocal.Companion.Pictures;
using Microsoft.Win32;

namespace AquilaLocal;

/// <summary>
/// Under the avatar, below everything else: a picture of where she is now. Every place lives in the permanent Places
/// album (Data\locations). A place the story already visited reuses its picture; only a new place is drawn, from what
/// the story says about it, with nobody in it, and only between replies.
/// </summary>
public partial class MainWindow
{
	/// <summary>One place to look up (and draw if it's new).</summary>
	private sealed record PlaceAsk(string Scope, string PersonaId, string Name, string Wording, string ChatId, bool FromChat);

	private PlaceBook? placeBook;

	private PlaceBook PlacesAlbum => placeBook ??= new PlaceBook(Path.Combine(store.Root, "locations"));

	private readonly Queue<PlaceAsk> placeQueue = new Queue<PlaceAsk>();

	private readonly HashSet<string> placeQueued = new HashSet<string>(StringComparer.Ordinal);

	/// <summary>Places that failed lately, so a broken picture model isn't asked again on every message.</summary>
	private readonly Dictionary<string, DateTimeOffset> placeFailed = new Dictionary<string, DateTimeOffset>(StringComparer.Ordinal);

	private bool placeWorking;

	private string placeProblemShown = "";

	/// <summary>The place picture showing now, so it isn't read from disk again on every message.</summary>
	private string placeShownPath = "";

	private ImageSource? placeShownThumb;

	private static readonly TimeSpan PlaceRetryAfter = TimeSpan.FromMinutes(30);

	/// <summary>Where the avatar's companion is now: the chat's place, unless she has moved on in her own life since the chat last moved.</summary>
	private PlaceAsk? CurrentPlaceFor(ChatSession? s, string? personaId = null)
	{
		if (companion == null)
		{
			return null;
		}
		string pid = personaId ?? (s != null ? AvatarPersonaFor(s) : "");
		if (pid.Length == 0)
		{
			return null;
		}
		string name = s != null && s.IsCompanion ? AvatarNameFor(s, pid) : NameOf(pid);
		DateTimeOffset now = DateTimeOffset.Now;
		try
		{
			Whereabouts? w = Whereabouts.Get(pid);
			if (w != null && w.Where.Trim().Length > 0 && (s == null || s.Location.Trim().Length == 0 || w.OutNow(now) || w.At > SceneTimeOf(s, pid)))
			{
				return new PlaceAsk(pid, pid, name, w.Where.Trim(), "", FromChat: false);
			}
		}
		catch (Exception ex) when (ex is PersonaConfigException || ex is IOException)
		{
		}
		if (s != null && s.Location.Trim().Length > 0)
		{
			// The chat's wording ("my home") belongs to the chat's own companion, whoever the avatar shows.
			return new PlaceAsk(s.PersonaId, pid, name, s.Location.Trim(), s.Id, FromChat: true);
		}
		return null;
	}

	private string NameOf(string personaId)
	{
		try
		{
			return companion.Registry.Load().Personas.FirstOrDefault((PersonaEntry p) => p.Id == personaId)?.Name ?? personaId;
		}
		catch (PersonaConfigException)
		{
			return personaId;
		}
	}

	/// <summary>Fills the place section under the avatar for the open chat, and asks for a picture if the place has none yet.</summary>
	private void ShowPlacePicture()
	{
		if (featuresClosing || PlaceSection == null)
		{
			return;
		}
		ShowWeatherAndClock();
		if (current == null || !current.IsCompanion || current.PersonaId.Length == 0 || companion == null)
		{
			PlaceSection.Visibility = Visibility.Collapsed;
			return;
		}
		PlaceAsk? here = CurrentPlaceFor(current);
		if (here == null)
		{
			PlaceSection.Visibility = Visibility.Collapsed;
			return;
		}
		Place? p = null;
		string path = "";
		try
		{
			p = PlacesAlbum.FindWording(here.Scope, here.Wording);
			path = PlacesAlbum.PictureOf(p);
		}
		catch (Exception ex) when (ex is PersonaConfigException || ex is IOException || ex is UnauthorizedAccessException)
		{
			SayPlaceProblem("The Places album couldn't be read: " + ex.Message);
		}
		string placeName = p?.Name.Length > 0 ? p.Name : here.Wording;
		PlaceCaption.Text = here.FromChat ? placeName : here.Name + " is at: " + placeName;
		PlaceSection.ToolTip = (here.FromChat ? "Where you are in the story" : "Where " + here.Name + " is in " + Genders.Possessive(GenderOf(here.PersonaId)) + " own day") + (p != null && p.Wordings.Count > 1 ? " (also written as: " + string.Join("; ", p.Wordings.Select(PlaceBook.Unscoped).Distinct().Take(4)) + ")" : "") + ". Click to open the Places album.";
		ImageSource? thumb = path.Length == 0 ? null : path == placeShownPath && placeShownThumb != null ? placeShownThumb : MediaThumb(path, 720);
		placeShownPath = path;
		placeShownThumb = thumb;
		if (thumb != null)
		{
			PlaceImage.Background = new ImageBrush(thumb) { Stretch = Stretch.UniformToFill };
			PlaceImage.Visibility = Visibility.Visible;
			PlacePending.Visibility = Visibility.Collapsed;
		}
		else
		{
			PlaceImage.Visibility = Visibility.Collapsed;
			bool queued = QueuePlace(here);
			PlacePending.Text = placeQueued.Contains(PlaceBook.WordingKey(here.Scope, here.Wording))
				? "Picturing this place… (it's drawn between replies, once, then kept in the Places album)"
				: !settings.Pictures.Enabled
					? "No picture of this place yet (pictures are turned off in Settings)."
					: queued ? "Picturing this place…" : "No picture of this place yet. It's tried again later.";
			PlacePending.Visibility = Visibility.Visible;
		}
		PlaceSection.Visibility = Visibility.Visible;
		if (!placeWorking && placeQueue.Count == 0 && CanSeePictures && DateTimeOffset.Now - placeSweepAt >= TimeSpan.FromMinutes(10))
		{
			_ = PumpPlacesAsync();
		}
	}

	private void SayPlaceProblem(string problem)
	{
		if (problem != placeProblemShown)
		{
			placeProblemShown = problem;
			Notice(problem);
		}
	}

	/// <summary>Puts a place in line to be looked up (and drawn if new). False if it can't be now.</summary>
	private bool QueuePlace(PlaceAsk ask)
	{
		if (!settings.Pictures.Enabled || companion == null)
		{
			return false;
		}
		string key = PlaceBook.WordingKey(ask.Scope, ask.Wording);
		if (placeQueued.Contains(key))
		{
			return true;
		}
		if (placeFailed.TryGetValue(key, out DateTimeOffset failedAt) && DateTimeOffset.Now - failedAt < PlaceRetryAfter)
		{
			return false;
		}
		try
		{
			if (PlacesAlbum.PictureOf(PlacesAlbum.FindWording(ask.Scope, ask.Wording)).Length > 0)
			{
				return true;
			}
		}
		catch (Exception ex) when (ex is PersonaConfigException || ex is IOException || ex is UnauthorizedAccessException)
		{
			return false;
		}
		placeQueued.Add(key);
		placeQueue.Enqueue(ask);
		_ = PumpPlacesAsync();
		return true;
	}

	/// <summary>Someone's whereabouts changed (an outing, a meetup): picture the new place ahead of time.</summary>
	private void OnWhereaboutsChanged(Whereabouts w)
	{
		base.Dispatcher.InvokeAsync(delegate
		{
			if (w.Where.Trim().Length > 0 && companion != null)
			{
				QueuePlace(new PlaceAsk(w.PersonaId, w.PersonaId, NameOf(w.PersonaId), w.Where.Trim(), "", FromChat: false));
			}
			ShowPlacePicture();
		});
	}

	/// <summary>One place at a time, in the background, between replies.</summary>
	private async Task PumpPlacesAsync()
	{
		if (placeWorking)
		{
			return;
		}
		placeWorking = true;
		try
		{
			while (placeQueue.Count > 0 && !featuresClosing)
			{
				PlaceAsk ask = placeQueue.Dequeue();
				string key = PlaceBook.WordingKey(ask.Scope, ask.Wording);
				bool keep = false;
				bool failed = false;
				try
				{
					keep = await ResolvePlaceAsync(ask, CancellationToken.None);
				}
				catch (Exception ex) when (ex is IOException || ex is HttpRequestException || ex is InvalidOperationException || ex is PersonaConfigException || ex is JsonException || ex is UnauthorizedAccessException || ex is TaskCanceledException)
				{
					failed = true;
					placeFailed[key] = DateTimeOffset.Now;
					try
					{
						File.AppendAllText(Path.Combine(store.Root, "errors.log"), DateTimeOffset.Now.ToString("u") + " Place picture for \"" + ask.Wording + "\": " + ex + Environment.NewLine);
					}
					catch (Exception logEx) when (logEx is IOException || logEx is UnauthorizedAccessException)
					{
					}
					PictureStatus(null);
				}
				finally
				{
					placeQueued.Remove(key);
				}
				if (!keep && !failed)
				{
					// Not now (a reply was running, or no model is loaded): tried again the next time it's shown, but not
					// for 2 minutes. (This always overwrites an older failure: keeping an old one let the same place be
					// queued again at once, and with no model loaded that looped forever and froze the window.)
					placeFailed[key] = DateTimeOffset.Now - PlaceRetryAfter + TimeSpan.FromMinutes(2);
				}
				ShowPlacePicture();
				// Let the window breathe between places, so this can never hold it even if a place keeps coming back.
				await Task.Yield();
			}
		}
		finally
		{
			placeWorking = false;
		}
		if (!placeWorking && placeQueue.Count == 0)
		{
			placeWorking = true;
			try
			{
				await CheckOldPlacesAsync();
			}
			finally
			{
				placeWorking = false;
			}
		}
	}

	/// <summary>Finds the place in the album, or draws it. False if it couldn't be done now (try later).</summary>
	private async Task<bool> ResolvePlaceAsync(PlaceAsk ask, CancellationToken ct)
	{
		Place? known = PlacesAlbum.FindWording(ask.Scope, ask.Wording);
		if (known != null && PlacesAlbum.PictureOf(known).Length > 0)
		{
			return true;
		}
		// The chat model reads the story; never while it's writing a reply.
		await WhenNotBusyAsync(TimeSpan.FromMinutes(10), ct);
		if (busy || !engine.Ready)
		{
			return false;
		}
		DateTimeOffset now = DateTimeOffset.Now;
		Place? place = known;
		if (place == null)
		{
			List<Place> candidates = PlacesAlbum.Candidates(ask.Wording);
			List<(string Id, string Name, string Home)> people = PeopleThere(ask);
			string user = PlacePrompt.User(ask.Wording, WhoIsThere(ask, people), PlaceHappening(ask), KnownPlaces(ask), candidates, now, people.Select(((string Id, string Name, string Home) p) => (p.Name, p.Home)).ToList());
			string answer = await AskInnerLifeAsync(StoryOf.None, PlacePrompt.System(), user, ct, 500, 0.4);
			PlaceDecision decision = PlacePrompt.Parse(answer, candidates) ?? throw new InvalidOperationException("The model's answer about the place couldn't be read: " + Squeeze(answer, 200));
			ApplyHomeChange(decision, people, ask, now);
			place = decision.MatchId.Length > 0 ? PlacesAlbum.Get(decision.MatchId) : null;
			if (place != null && place.City.Length == 0 && decision.City.Length > 0)
			{
				place.City = decision.City;
			}
			if (place == null)
			{
				(string Id, string Name, string Home) owner = people.FirstOrDefault(((string Id, string Name, string Home) p) => p.Name.Equals(decision.Whose, StringComparison.OrdinalIgnoreCase));
				place = new Place
				{
					Name = decision.Name,
					Building = decision.Building,
					Whose = decision.Whose,
					Scene = decision.Scene,
					City = decision.City,
					Made = now,
					HomeWas = owner.Id != null ? HomeOf(owner.Id) : ""
				};
			}
			PlacesAlbum.AddWording(place, ask.Scope, ask.Wording, now);
			if (PlacesAlbum.PictureOf(place).Length > 0)
			{
				return true;
			}
		}
		await DrawPlaceAsync(place, ct);
		return true;
	}

	/// <summary>Draws (or draws again) a place's picture, with nobody in it, and keeps it in the album.</summary>
	private async Task DrawPlaceAsync(Place place, CancellationToken ct)
	{
		// The fast model draws an empty room in seconds and usually fits beside the chat model; the anime model would pause it.
		string model = PictureDrawer.Kit.Check(PictureModels.Fast).Ready ? PictureModels.Fast : settings.Pictures.Model;
		(bool ready, string problem) = PictureDrawer.Kit.Check(model);
		if (!ready)
		{
			throw new InvalidOperationException(problem);
		}
		string art = "";
		try
		{
			art = Presets.Style.Art;
		}
		catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is JsonException || ex is PersonaConfigException)
		{
		}
		// No reference pictures: the reference lead talks about a person's face (which drew people in), and the
		// models copy what's in them (a bedroom's bed turned up in every other room of the same home).
		string prompt = PlacePrompt.Picture(place, art, PictureModels.UsesTags(model), false);
		Directory.CreateDirectory(PlacesAlbum.Folder);
		try
		{
			for (int attempt = 1; attempt <= PlaceDrawAttempts; attempt++)
			{
				PictureStatus("Picturing " + place.Name + " for the Places album" + (attempt > 1 ? " (try " + attempt + ")" : "") + "…");
				string made = await DrawAsync(model, prompt, (1216, 832), Array.Empty<string>(), "place", ct, PlacesAlbum.NewPicturePath(place), lockIfLaptop: true);
				PlacesAlbum.SetPicture(place, made, yours: false);
				bool? bad = await PlacePictureIsWrongAsync(place, made, ct);
				if (bad != true)
				{
					place.Checked = bad == false;
					PlacesAlbum.Put(place);
					return;
				}
			}
			// Still not right after every try: keep the last one, and don't keep checking it.
			place.Checked = true;
			PlacesAlbum.Put(place);
		}
		finally
		{
			PictureStatus(null);
		}
	}

	private const int PlaceDrawAttempts = 3;

	/// <summary>Looks at a place picture: true if someone is in it (or a bed where none belongs), false if it's fine, null if it can't look now.</summary>
	private async Task<bool?> PlacePictureIsWrongAsync(Place place, string path, CancellationToken ct)
	{
		if (!CanSeePictures || !engine.Ready)
		{
			return null;
		}
		await WhenNotBusyAsync(TimeSpan.FromMinutes(5), ct);
		if (busy)
		{
			return null;
		}
		try
		{
			byte[] jpeg = await Task.Run(() => PictureForEyes(path), ct);
			string answer = await AskInnerLifeAsync(StoryOf.None, PlacePrompt.CheckSystem(), "This should be an empty picture of: " + place.Name + ". What's in it?", ct, 80, 0.1, new List<string> { "data:image/jpeg;base64," + Convert.ToBase64String(jpeg) });
			return PlacePrompt.NeedsRedraw(answer, place.Name + " " + place.Building);
		}
		catch (Exception ex) when (ex is IOException || ex is HttpRequestException || ex is InvalidOperationException || ex is NotSupportedException || ex is UnauthorizedAccessException || ex is ArgumentException || ex is JsonException || ex is TaskCanceledException)
		{
			return null;
		}
	}

	private DateTimeOffset placeSweepAt = DateTimeOffset.MinValue;

	/// <summary>Pictures drawn before they were looked at get checked once, a few at a time between replies, and drawn again if someone's in them or a bed doesn't belong.</summary>
	private async Task CheckOldPlacesAsync()
	{
		if (!settings.Pictures.Enabled || DateTimeOffset.Now - placeSweepAt < TimeSpan.FromMinutes(10))
		{
			return;
		}
		placeSweepAt = DateTimeOffset.Now;
		List<Place> todo;
		try
		{
			todo = PlacesAlbum.All().Where((Place p) => !p.Checked && !p.Yours && PlacesAlbum.PictureOf(p).Length > 0 && (CanSeePictures || PlacePrompt.DrewFromReferences(PlacesAlbum.PictureOf(p)))).Take(4).ToList();
		}
		catch (PersonaConfigException)
		{
			return;
		}
		foreach (Place p in todo)
		{
			if (featuresClosing || placeQueue.Count > 0 || busy || !engine.Ready)
			{
				return;
			}
			// A picture drawn from reference pictures (older builds) copied that room and often drew a person: always redrawn.
			bool? bad = PlacePrompt.DrewFromReferences(PlacesAlbum.PictureOf(p)) ? true : await PlacePictureIsWrongAsync(p, PlacesAlbum.PictureOf(p), CancellationToken.None);
			if (bad == null)
			{
				continue;
			}
			try
			{
				if (bad == true)
				{
					await DrawPlaceAsync(p, CancellationToken.None);
				}
				else
				{
					p.Checked = true;
					PlacesAlbum.Put(p);
				}
			}
			catch (Exception ex) when (ex is IOException || ex is HttpRequestException || ex is InvalidOperationException || ex is PersonaConfigException || ex is UnauthorizedAccessException || ex is TaskCanceledException)
			{
				return;
			}
			ShowPlacePicture();
			await Task.Yield();
		}
	}

	/// <summary>Who could be there, with their home on record: the place's own companion and anyone in the chat's room.</summary>
	private List<(string Id, string Name, string Home)> PeopleThere(PlaceAsk ask)
	{
		List<string> ids = new List<string> { ask.Scope, ask.PersonaId };
		ChatSession? chat = ask.ChatId.Length > 0 ? chats.FirstOrDefault((ChatSession c) => c.Id == ask.ChatId) : null;
		if (chat != null)
		{
			ids.AddRange(chat.PresentGuests.Where((ChatGuest g) => Presences.InTheRoom(g.Presence)).Select((ChatGuest g) => g.PersonaId));
		}
		try
		{
			Whereabouts? w = ask.FromChat ? null : Whereabouts.Get(ask.PersonaId);
			if (w != null && w.OutWithId.Length > 0)
			{
				ids.Add(w.OutWithId);
			}
		}
		catch (Exception ex) when (ex is PersonaConfigException || ex is IOException)
		{
		}
		List<(string, string, string)> list = new List<(string, string, string)>();
		foreach (string id in ids.Where((string i) => i.Length > 0).Distinct())
		{
			try
			{
				PersonaConfig c = companion.Registry.LoadConfig(id);
				list.Add((id, c.Name, c.Home));
			}
			catch (Exception ex) when (ex is PersonaConfigException || ex is IOException || ex is UnauthorizedAccessException)
			{
			}
		}
		return list;
	}

	private string WhoIsThere(PlaceAsk ask, List<(string Id, string Name, string Home)> people)
	{
		string userName = UserNameForCompanions();
		List<string> names = people.Select(((string Id, string Name, string Home) p) => p.Name + (CityOf(p.Id) is string town && town.Length > 0 ? " (lives in " + town + ")" : "")).ToList();
		if (ask.FromChat)
		{
			names.Insert(0, userName + " (the user)");
			string storyTown = chats.FirstOrDefault((ChatSession c) => c.Id == ask.ChatId)?.Town.Trim() ?? "";
			return string.Join(", ", names) + (storyTown.Length > 0 ? ". The story is in " + storyTown : "") + ". The place was written in " + NameOf(ask.Scope) + "'s chat with " + userName + ": \"my\" there can mean either of them, so tell from what's happening.";
		}
		return string.Join(", ", names) + ". This is " + ask.Name + "'s own day, away from " + userName + ".";
	}

	/// <summary>A little of what's going on there, so the picture fits the story.</summary>
	private string PlaceHappening(PlaceAsk ask)
	{
		StringBuilder sb = new StringBuilder();
		string userName = UserNameForCompanions();
		ChatSession? chat = ask.ChatId.Length > 0 ? chats.FirstOrDefault((ChatSession c) => c.Id == ask.ChatId) : null;
		if (chat != null)
		{
			foreach (Turn t in chat.Turns.Where((Turn t) => t.Status == "complete").TakeLast(4))
			{
				if (!t.Unprompted && t.User.Trim().Length > 0)
				{
					sb.Append(userName).Append(": ").Append(Squeeze(ThoughtMarkup.StripThoughts(Attachments.VisibleText(t)), 350)).Append('\n');
				}
				if (t.Answer.Trim().Length > 0)
				{
					sb.Append(t.ByGuest ? t.SpeakerName : chat.PersonaName).Append(": ").Append(Squeeze(ThoughtMarkup.StripThoughts(t.Answer), 450)).Append('\n');
				}
			}
			return sb.ToString();
		}
		try
		{
			Whereabouts? w = Whereabouts.Get(ask.PersonaId);
			if (w != null)
			{
				sb.Append(ask.Name).Append(": ").Append(w.Line(DateTimeOffset.Now)).Append('\n');
			}
			foreach (string m in LastMoments(ask.PersonaId, ask.Name, 2))
			{
				sb.Append(m).Append('\n');
			}
		}
		catch (Exception ex) when (ex is PersonaConfigException || ex is IOException || ex is JsonException)
		{
		}
		return sb.ToString();
	}

	/// <summary>Places her own days have taken her, as she knows them.</summary>
	private string KnownPlaces(PlaceAsk ask)
	{
		try
		{
			LifeBook book = Life.Load(ask.PersonaId);
			return string.Join("\n", book.Places.OrderByDescending((LifePlace p) => p.LastVisit).Take(8).Select((LifePlace p) => "- " + p.Name + (p.What.Length > 0 ? ": " + p.What : "")));
		}
		catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is JsonException || ex is PersonaConfigException)
		{
			return "";
		}
	}

	private string CityOf(string personaId)
	{
		try
		{
			return companion.Registry.LoadConfig(personaId).City.Trim();
		}
		catch (Exception ex) when (ex is PersonaConfigException || ex is IOException || ex is UnauthorizedAccessException)
		{
			return "";
		}
	}

	private string HomeOf(string personaId)
	{
		try
		{
			return companion.Registry.LoadConfig(personaId).Home;
		}
		catch (Exception ex) when (ex is PersonaConfigException || ex is IOException || ex is UnauthorizedAccessException)
		{
			return "";
		}
	}

	/// <summary>The story showed someone really moved (or their home changed): it's changed on its own, and you're told, with the old one kept for undo.</summary>
	private void ApplyHomeChange(PlaceDecision decision, List<(string Id, string Name, string Home)> people, PlaceAsk ask, DateTimeOffset now)
	{
		if (decision.HomeOf.Length == 0 || decision.HomeNow.Trim().Length == 0)
		{
			return;
		}
		(string Id, string Name, string Home) who = people.FirstOrDefault(((string Id, string Name, string Home) p) => p.Name.Equals(decision.HomeOf.Trim(), StringComparison.OrdinalIgnoreCase));
		if (who.Id == null || PlaceBook.Words(who.Home).SetEquals(PlaceBook.Words(decision.HomeNow)))
		{
			return;
		}
		try
		{
			PersonaConfig config = companion.Registry.LoadConfig(who.Id);
			string home = decision.HomeNow.Trim();
			config.HomeBefore = config.Home;
			config.Home = home.Length > PersonaConfig.MaxHomeChars ? home.Substring(0, PersonaConfig.MaxHomeChars).Trim() : home;
			config.HomeChangedAt = now;
			config.HomeChangedWhy = "from the story, at " + ask.Wording;
			config.Save(companion.ConfigPath(who.Id));
			companion.Forget(who.Id);
			Notice(who.Name + "'s home is now: " + config.Home + (config.HomeBefore.Length > 0 ? " (it was: " + config.HomeBefore + ")" : "") + ". It changed in the story. To put it back, open " + who.Name + "'s settings.");
		}
		catch (Exception ex) when (ex is PersonaConfigException || ex is IOException || ex is UnauthorizedAccessException)
		{
			SayPlaceProblem(who.Name + "'s home changed in the story, but it couldn't be saved: " + ex.Message);
		}
	}

	private void PlacePicture_Click(object sender, RoutedEventArgs e)
	{
		OpenPlaces();
	}

	/// <summary>The permanent Places album.</summary>
	private void OpenPlaces()
	{
		try
		{
			PlacesAlbum.Reload();
		}
		catch (PersonaConfigException ex)
		{
			Notice(ex.Message);
			return;
		}
		new PlacesWindow(PlacesAlbum, RedrawPlaceAsync) { Owner = this }.ShowDialog();
		ShowPlacePicture();
		RefreshMediaIfShowing();
	}

	private async Task<string?> RedrawPlaceAsync(Place place)
	{
		if (busy)
		{
			return "Wait for the reply to finish, then draw it again.";
		}
		try
		{
			await DrawPlaceAsync(place, CancellationToken.None);
			return null;
		}
		catch (Exception ex) when (ex is IOException || ex is HttpRequestException || ex is InvalidOperationException || ex is PersonaConfigException || ex is UnauthorizedAccessException || ex is TaskCanceledException)
		{
			return "It couldn't be drawn: " + ex.Message;
		}
	}

	/// <summary>The Places album's tile at the top of My Media's albums.</summary>
	private FrameworkElement PlacesAlbumTile()
	{
		List<Place> all;
		try
		{
			all = PlacesAlbum.All();
		}
		catch (PersonaConfigException)
		{
			all = new List<Place>();
		}
		Grid face = new Grid { Height = 220 };
		string cover = all.OrderByDescending((Place p) => p.LastSeen).Select((Place p) => PlacesAlbum.PictureOf(p)).FirstOrDefault((string f) => f.Length > 0) ?? "";
		ImageSource? thumb = cover.Length > 0 ? MediaThumb(cover, 360) : null;
		face.Children.Add(thumb != null ? new Border { CornerRadius = new CornerRadius(10), Background = new ImageBrush(thumb) { Stretch = Stretch.UniformToFill } } : Ui.Icon("", 28, "Text.Tertiary"));
		StackPanel content = new StackPanel();
		content.Children.Add(new Border { CornerRadius = new CornerRadius(10), ClipToBounds = true, Background = Ui.Brush("Surface.2"), Child = face });
		content.Children.Add(new TextBlock { Text = "Places", FontWeight = FontWeights.SemiBold, Foreground = Ui.Brush("Text.Primary"), Margin = new Thickness(2, 6, 0, 0) });
		content.Children.Add(new TextBlock { Text = all.Count + (all.Count == 1 ? " place" : " places") + " · always kept", FontSize = 12, Foreground = Ui.Brush("Text.Secondary"), Margin = new Thickness(2, 2, 0, 0) });
		Button b = new Button { Style = Ui.Style("Btn.Ghost"), Content = content, Padding = new Thickness(0), Margin = new Thickness(0, 0, 12, 16), MinHeight = 0, HorizontalContentAlignment = HorizontalAlignment.Stretch, ToolTip = "Every place the stories have been, drawn once with nobody in it. The picture under the avatar comes from here." };
		Ui.SetRadius(b, new CornerRadius(10));
		b.Click += delegate { OpenPlaces(); };
		return b;
	}

	/// <summary>For the phone: where she is now and its picture (null if there's no place).</summary>
	private object? PhonePlace(string personaId, ChatSession? chat)
	{
		ChatSession? s = chat ?? chats.Where((ChatSession c) => c.PersonaId == personaId && !c.Archived && !c.IsCall && c.Turns.Count > 0).OrderByDescending((ChatSession c) => c.Updated).FirstOrDefault();
		PlaceAsk? here = CurrentPlaceFor(s, personaId);
		if (here == null)
		{
			return null;
		}
		try
		{
			Place? p = PlacesAlbum.FindWording(here.Scope, here.Wording);
			string path = PlacesAlbum.PictureOf(p);
			// The phone only shows what's there; the laptop itself pictures places when they come up there.
			return new
			{
				name = p?.Name.Length > 0 ? p.Name : here.Wording,
				picture = path.Length > 0 ? FileLink(path, 720) : null,
				fromChat = here.FromChat
			};
		}
		catch (Exception ex) when (ex is PersonaConfigException || ex is IOException || ex is UnauthorizedAccessException)
		{
			return null;
		}
	}
}

/// <summary>The Places album: every place, with ways to rename, draw again, use your own picture, or remove one.</summary>
public sealed class PlacesWindow : AquilaWindow
{
	private readonly PlaceBook book;

	private readonly Func<Place, Task<string?>> redraw;

	private readonly StackPanel body = new StackPanel();

	private readonly TextBlock status = new TextBlock { TextWrapping = TextWrapping.Wrap };

	private bool drawing;

	public PlacesWindow(PlaceBook book, Func<Place, Task<string?>> redraw)
	{
		this.book = book;
		this.redraw = redraw;
		Title = "Aquila · Places";
		Width = 1000;
		Height = 820;
		MinWidth = 640;
		MinHeight = 480;
		WindowStartupLocation = WindowStartupLocation.CenterOwner;
		CloseOnEscape = true;
		Button close = Ui.Button("Close", "Btn.Secondary", delegate { Close(); });
		Content = Ui.DialogScaffold("Places", "Every place the stories have been, each drawn once with nobody in it and kept here for good. When the story goes somewhere, Aquila looks here first and only draws a place it hasn't seen. The picture under the avatar comes from here.", body, status, close);
		Build();
	}

	private void Build()
	{
		body.Children.Clear();
		List<Place> all = book.All();
		if (all.Count == 0)
		{
			TextBlock none = Ui.Text("No places yet. Once a chat has a place (the pin under the avatar) or a companion goes somewhere on their own day, it shows up here.", "Type.Body");
			none.TextWrapping = TextWrapping.Wrap;
			none.Foreground = Ui.Brush("Text.Secondary");
			body.Children.Add(none);
			return;
		}
		UniformGrid grid = new UniformGrid { Columns = 3 };
		foreach (Place p in all)
		{
			grid.Children.Add(Tile(p));
		}
		body.Children.Add(grid);
	}

	private FrameworkElement Tile(Place p)
	{
		string path = book.PictureOf(p);
		ImageSource? thumb = path.Length > 0 ? LoadThumb(path, 480) : null;
		Grid face = new Grid { Height = 190 };
		face.Children.Add(thumb != null ? new Border { CornerRadius = new CornerRadius(10), Background = new ImageBrush(thumb) { Stretch = Stretch.UniformToFill } } : new TextBlock { Text = "Not drawn yet", Foreground = Ui.Brush("Text.Tertiary"), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center });
		StackPanel tile = new StackPanel { Margin = new Thickness(0, 0, 12, 18) };
		tile.Children.Add(new Border { CornerRadius = new CornerRadius(10), ClipToBounds = true, Background = Ui.Brush("Surface.2"), Child = face, ToolTip = p.Scene.Length > 0 ? p.Scene : null });
		tile.Children.Add(new TextBlock { Text = p.Name, FontWeight = FontWeights.SemiBold, Foreground = Ui.Brush("Text.Primary"), TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(2, 6, 0, 0) });
		List<string> wordings = p.Wordings.Select(PlaceBook.Unscoped).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
		tile.Children.Add(new TextBlock
		{
			Text = (p.Whose.Length > 0 ? p.Whose + "'s · " : "") + (p.City.Length > 0 ? p.City.Split(',')[0].Trim() + " · " : "") + (p.Yours ? "your picture" : "drawn " + p.Made.ToLocalTime().ToString("d MMM", CultureInfo.InvariantCulture)) + (wordings.Count > 1 ? " · written " + wordings.Count + " ways" : ""),
			FontSize = 12,
			Foreground = Ui.Brush("Text.Secondary"),
			TextTrimming = TextTrimming.CharacterEllipsis,
			Margin = new Thickness(2, 2, 0, 4),
			ToolTip = wordings.Count > 0 ? "The story has called it: " + string.Join("; ", wordings) : null
		});
		WrapPanel actions = new WrapPanel();
		actions.Children.Add(Small("Edit", delegate { Rename(p); }));
		actions.Children.Add(Small("Draw again", async delegate { await Redraw(p); }));
		actions.Children.Add(Small("Your picture…", delegate { UseYours(p); }));
		actions.Children.Add(Small("Remove", delegate { Remove(p); }));
		tile.Children.Add(actions);
		return tile;
	}

	private static Button Small(string text, RoutedEventHandler click)
	{
		Button b = Ui.Button(text, "Btn.Secondary", click);
		b.Margin = new Thickness(0, 4, 6, 0);
		b.MinHeight = 0;
		b.Padding = new Thickness(10, 3, 10, 3);
		b.FontSize = 12;
		return b;
	}

	private static ImageSource? LoadThumb(string path, int width)
	{
		try
		{
			System.Windows.Media.Imaging.BitmapImage image = new System.Windows.Media.Imaging.BitmapImage();
			image.BeginInit();
			image.CacheOption = System.Windows.Media.Imaging.BitmapCacheOption.OnLoad;
			image.StreamSource = new MemoryStream(File.ReadAllBytes(path));
			image.DecodePixelWidth = width;
			image.EndInit();
			image.Freeze();
			return image;
		}
		catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is NotSupportedException || ex is ArgumentException || ex is FileFormatException)
		{
			return null;
		}
	}

	private void Rename(Place p)
	{
		AquilaWindow dialog = new AquilaWindow { Title = "Aquila · Rename place", Width = 560, Height = 600, ResizeMode = ResizeMode.NoResize, WindowStartupLocation = WindowStartupLocation.CenterOwner, Owner = this, CloseOnEscape = true };
		TextBox name = new TextBox { Text = p.Name, MaxLength = 90 };
		Button save = Ui.Button("Save", "Btn.Primary", delegate { dialog.DialogResult = true; });
		save.IsDefault = true;
		Button cancel = Ui.Button("Cancel", "Btn.Secondary", delegate { dialog.Close(); });
		TextBox town = new TextBox { Text = p.City, MaxLength = 100 };
		Ui.SetPlaceholder(town, "For example: Seattle, Washington, USA");
		StackPanel fields = new StackPanel();
		fields.Children.Add(Ui.Field("Name", name, "Only the name changes; the story's own wordings still lead here.", 0));
		fields.Children.Add(Ui.Field("Town", town, "For the real weather and local time there. Empty: the town the companion lives in."));
		TextBox scene = new TextBox { Text = p.Scene, MaxLength = PlacePrompt.MaxScene, AcceptsReturn = false, TextWrapping = TextWrapping.Wrap, Height = 90, VerticalContentAlignment = VerticalAlignment.Top, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
		fields.Children.Add(Ui.Field("What the picture shows", scene, "Change it (for example, take out something that doesn't belong), then press Draw again on the place."));
		dialog.Content = Ui.DialogScaffold("Rename place", "", fields, null, cancel, save);
		if (dialog.ShowDialog() == true && name.Text.Trim().Length > 0)
		{
			p.Name = name.Text.Trim();
			p.City = town.Text.Trim();
			if (scene.Text.Trim().Length > 0)
			{
				p.Scene = scene.Text.Trim();
			}
			Save(p);
		}
	}

	private async Task Redraw(Place p)
	{
		if (drawing)
		{
			return;
		}
		drawing = true;
		status.Text = "Drawing " + p.Name + "…";
		try
		{
			string? problem = await redraw(p);
			status.Text = problem ?? "Drawn again.";
		}
		finally
		{
			drawing = false;
		}
		Build();
	}

	private void UseYours(Place p)
	{
		OpenFileDialog dialog = new OpenFileDialog { Title = "A picture of " + p.Name, Filter = "Pictures|*.jpg;*.jpeg;*.png;*.bmp;*.webp" };
		if (dialog.ShowDialog(this) != true)
		{
			return;
		}
		try
		{
			Directory.CreateDirectory(book.Folder);
			string target = book.NewPicturePath(p, Path.GetExtension(dialog.FileName).ToLowerInvariant());
			File.Copy(dialog.FileName, target, overwrite: true);
			book.SetPicture(p, target, yours: true);
			status.Text = "Your picture is used for " + p.Name + " from now on.";
		}
		catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is PersonaConfigException)
		{
			status.Text = "Not changed: " + ex.Message;
		}
		Build();
	}

	private void Remove(Place p)
	{
		if (!AquilaDialog.Confirm(this, "Remove " + p.Name + "?", "Its picture is deleted from the Places album. If the story goes there again, it's drawn again.", "Remove", "Keep it"))
		{
			return;
		}
		try
		{
			book.Remove(p.Id);
		}
		catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
		{
			status.Text = "Not removed: " + ex.Message;
		}
		Build();
	}

	private void Save(Place p)
	{
		try
		{
			book.Put(p);
		}
		catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
		{
			status.Text = "Not saved: " + ex.Message;
		}
		Build();
	}
}
