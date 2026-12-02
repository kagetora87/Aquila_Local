using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net.Http;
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
/// Albums in My Media: you gather pictures (yours from My Media, or photos from your PC) into albums and say which
/// companions they involve. You can caption, react and comment like on social media, and so can they: when one feels
/// like looking back, they go through an album they're in, see the pictures, react, comment and answer you.
/// </summary>
public partial class MainWindow
{
	private AlbumStore AlbumShelf => new AlbumStore(PicturesRoot);

	/// <summary>My Media shows albums instead of every picture.</summary>
	private bool mediaAlbums;

	// ---------------- The albums view ----------------

	private FrameworkElement AlbumsView(List<PersonaEntry> people)
	{
		StackPanel list = new StackPanel { Margin = new Thickness(0, 0, 0, 28) };
		Button make = Ui.Button(Ui.IconLabel("", "New album"), "Btn.Primary", delegate
		{
			Album? made = EditAlbum(null);
			if (made != null)
			{
				OpenAlbum(made.Id);
			}
		});
		make.HorizontalAlignment = HorizontalAlignment.Left;
		make.Margin = new Thickness(0, 0, 0, 14);
		list.Children.Add(make);
		List<Album> albums;
		try
		{
			albums = AlbumShelf.All();
		}
		catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
		{
			list.Children.Add(Ui.Text("Your albums couldn't be read: " + ex.Message, "Type.Small"));
			return list;
		}
		// The Places album is always there, first: every place the stories have been.
		UniformGrid placesRow = new UniformGrid { Columns = 4 };
		placesRow.Children.Add(PlacesAlbumTile());
		list.Children.Add(placesRow);
		if (albums.Count == 0)
		{
			TextBlock none = Ui.Text("No albums yet. Press New album, then add pictures: from a picture's card here (Add to album), or photos from your PC. Say which companions an album is about, and they'll look back through it now and then, react and comment.", "Type.Body");
			none.Foreground = Ui.Brush("Text.Secondary");
			none.TextWrapping = TextWrapping.Wrap;
			list.Children.Add(none);
			return list;
		}
		Dictionary<string, string> names = people.ToDictionary((PersonaEntry p) => p.Id, (PersonaEntry p) => p.Name);
		UniformGrid grid = new UniformGrid { Columns = 4 };
		foreach (Album a in albums)
		{
			grid.Children.Add(AlbumTile(a, names));
		}
		list.Children.Add(grid);
		return list;
	}

	private FrameworkElement AlbumTile(Album a, Dictionary<string, string> names)
	{
		Grid face = new Grid { Height = 220 };
		AlbumPhoto? cover = a.Photos.FirstOrDefault((AlbumPhoto p) => File.Exists(p.Path));
		ImageSource? thumb = cover == null ? null : MediaThumb(cover.Path, 360);
		face.Children.Add(thumb != null ? new Border { CornerRadius = new CornerRadius(10), Background = new ImageBrush(thumb) { Stretch = Stretch.UniformToFill } } : Ui.Icon("", 28, "Text.Tertiary"));
		int unseen = a.Unseen;
		if (unseen > 0)
		{
			face.Children.Add(new Border
			{
				Background = Ui.Brush("Accent"),
				CornerRadius = new CornerRadius(10),
				Padding = new Thickness(8, 2, 8, 2),
				HorizontalAlignment = HorizontalAlignment.Right,
				VerticalAlignment = VerticalAlignment.Top,
				Margin = new Thickness(0, 8, 8, 0),
				IsHitTestVisible = false,
				Child = new TextBlock { Text = unseen + " new", Foreground = Brushes.White, FontSize = 12, FontWeight = FontWeights.SemiBold }
			});
		}
		StackPanel content = new StackPanel();
		content.Children.Add(new Border { CornerRadius = new CornerRadius(10), ClipToBounds = true, Background = Ui.Brush("Surface.2"), Child = face });
		content.Children.Add(new TextBlock { Text = a.Name, FontWeight = FontWeights.SemiBold, Foreground = Ui.Brush("Text.Primary"), TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(2, 6, 0, 0) });
		string who = string.Join(", ", a.People.Select((string id) => names.TryGetValue(id, out string? n) ? n : "").Where((string n) => n.Length > 0));
		string whose = a.OwnedByYou ? "" : (names.TryGetValue(a.Owner, out string? on) ? on : "?") + "'s · ";
		content.Children.Add(new TextBlock { Text = whose + a.Photos.Count + (a.Photos.Count == 1 ? " picture" : " pictures") + (who.Length > 0 ? " · shared with " + who : ""), FontSize = 12, Foreground = Ui.Brush("Text.Secondary"), TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(2, 2, 0, 0) });
		Button b = new Button { Style = Ui.Style("Btn.Ghost"), Content = content, Padding = new Thickness(0), Margin = new Thickness(0, 0, 12, 16), MinHeight = 0, HorizontalContentAlignment = HorizontalAlignment.Stretch };
		Ui.SetRadius(b, new CornerRadius(10));
		b.Click += delegate { OpenAlbum(a.Id); };
		return b;
	}

	/// <summary>Make a new album (album null) or change one's name, description and who it's with. Returns it, or null if cancelled.</summary>
	private Album? EditAlbum(Album? album)
	{
		AquilaWindow dialog = new AquilaWindow { Title = album == null ? "Aquila · New album" : "Aquila · " + album.Name, Width = 540, Height = 660, MinHeight = 420, WindowStartupLocation = WindowStartupLocation.CenterOwner, Owner = this, CloseOnEscape = true };
		StackPanel body = new StackPanel();
		TextBox name = new TextBox { Text = album?.Name ?? "", MaxLength = 80 };
		Ui.SetPlaceholder(name, "For example: Beach day, Our first month");
		body.Children.Add(Ui.Field("Name", name, "", 0));
		TextBox about = new TextBox { Text = album?.Description ?? "", AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, Height = 70, VerticalContentAlignment = VerticalAlignment.Top, MaxLength = 400 };
		Ui.SetPlaceholder(about, "Optional: what it's about");
		body.Children.Add(Ui.Field("About it", about));
		List<(string Id, string Name)> companions = CompanionNames();
		try
		{
			Relationships.Reload();
		}
		catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is JsonException)
		{
		}
		ComboBox whose = new ComboBox { Width = 260, HorizontalAlignment = HorizontalAlignment.Left };
		whose.Items.Add("Yours");
		foreach ((string _, string n) in companions)
		{
			whose.Items.Add(n + "'s");
		}
		int owner = album == null || album.OwnedByYou ? -1 : companions.FindIndex(((string Id, string Name) c) => c.Id == album.Owner);
		whose.SelectedIndex = owner + 1;
		body.Children.Add(Ui.Field("Whose album", whose, "A companion's album is only ever seen by companions who have a relationship with them and live in the same reality."));
		WrapPanel who = new WrapPanel();
		TextBlock whoHint = new TextBlock { TextWrapping = TextWrapping.Wrap, FontSize = 12, Foreground = Ui.Brush("Text.Secondary"), Margin = new Thickness(0, 2, 0, 0) };
		StackPanel whoBox = new StackPanel();
		whoBox.Children.Add(who);
		whoBox.Children.Add(whoHint);
		HashSet<string> ticked = new HashSet<string>(album?.People ?? new List<string>());
		void FillWho()
		{
			foreach (CheckBox c in who.Children.OfType<CheckBox>())
			{
				if (c.IsChecked == true)
				{
					ticked.Add((string)c.Tag);
				}
				else
				{
					ticked.Remove((string)c.Tag);
				}
			}
			who.Children.Clear();
			string ownerId = whose.SelectedIndex > 0 ? companions[whose.SelectedIndex - 1].Id : Albums.You;
			List<(string Id, string Name)> can = ownerId == Albums.You ? companions : companions.Where(((string Id, string Name) c) => c.Id != ownerId && MayKnow(ownerId, c.Id)).ToList();
			foreach ((string id, string n) in can)
			{
				who.Children.Add(new CheckBox { Content = n, Tag = id, IsChecked = ticked.Contains(id), Margin = new Thickness(0, 0, 16, 8) });
			}
			whoHint.Text = ownerId == Albums.You
				? (companions.Count == 0 ? "No companions yet." : "Only the companions you tick can look back through it, react and comment. Nobody else sees it.")
				: (can.Count == 0 ? "Only " + companions[whose.SelectedIndex - 1].Name + " sees it: nobody else has a relationship with them in their reality." : companions[whose.SelectedIndex - 1].Name + " always sees it. Tick who else may: only those close to them in the same reality are listed.");
		}
		whose.SelectionChanged += delegate { FillWho(); };
		FillWho();
		body.Children.Add(Ui.Field("Shared with", whoBox, ""));
		TextBlock status = new TextBlock { TextWrapping = TextWrapping.Wrap };
		Album? result = null;
		Button save = Ui.Button(album == null ? "Make the album" : "Save", "Btn.Primary", delegate
		{
			if (name.Text.Trim().Length == 0)
			{
				status.Text = "Give it a name.";
				status.Foreground = Ui.Brush("Danger");
				return;
			}
			Album a = album ?? new Album { Created = DateTimeOffset.Now };
			a.Name = name.Text.Trim();
			a.Description = about.Text.Trim();
			a.Owner = whose.SelectedIndex > 0 ? companions[whose.SelectedIndex - 1].Id : Albums.You;
			a.People = who.Children.OfType<CheckBox>().Where((CheckBox c) => c.IsChecked == true).Select((CheckBox c) => (string)c.Tag).ToList();
			try
			{
				AlbumShelf.Save(a);
				result = a;
				dialog.Close();
			}
			catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is PersonaConfigException)
			{
				status.Text = ex.Message;
				status.Foreground = Ui.Brush("Danger");
			}
		});
		Button cancel = Ui.Button("Cancel", "Btn.Secondary", delegate { dialog.Close(); });
		dialog.Content = Ui.DialogScaffold(album == null ? "New album" : "Edit album", "An album of pictures, and who it's with.", body, status, cancel, save);
		dialog.ShowDialog();
		return result;
	}

	/// <summary>The menu on a picture's card: add it to an album (or a new one).</summary>
	private void AddToAlbumMenu(FrameworkElement anchor, string path, Action<string> said)
	{
		ContextMenu menu = new ContextMenu { PlacementTarget = anchor, Placement = PlacementMode.Bottom };
		List<Album> albums;
		try
		{
			albums = AlbumShelf.All();
		}
		catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
		{
			albums = new List<Album>();
		}
		foreach (Album a in albums.OrderBy((Album a) => a.Name, StringComparer.CurrentCultureIgnoreCase))
		{
			bool has = a.Photos.Any((AlbumPhoto p) => string.Equals(p.Path, path, StringComparison.OrdinalIgnoreCase));
			MenuItem item = new MenuItem { Header = a.Name + (has ? "  (already in it)" : ""), IsEnabled = !has };
			string id = a.Id;
			item.Click += delegate { said(AddToAlbum(id, new[] { path }) ? "Added to “" + a.Name + "”." : "It couldn't be added."); };
			menu.Items.Add(item);
		}
		if (albums.Count > 0)
		{
			menu.Items.Add(new Separator());
		}
		MenuItem fresh = new MenuItem { Header = "New album…" };
		fresh.Click += delegate
		{
			Album? made = EditAlbum(null);
			if (made != null)
			{
				said(AddToAlbum(made.Id, new[] { path }) ? "Added to the new album “" + made.Name + "”." : "It couldn't be added.");
			}
		};
		menu.Items.Add(fresh);
		menu.IsOpen = true;
	}

	private bool AddToAlbum(string albumId, IEnumerable<string> paths)
	{
		try
		{
			Album? a = AlbumShelf.Load(albumId);
			if (a == null)
			{
				return false;
			}
			foreach (string p in paths.Where((string p) => !a.Photos.Any((AlbumPhoto x) => string.Equals(x.Path, p, StringComparison.OrdinalIgnoreCase))))
			{
				a.Photos.Add(new AlbumPhoto { Path = p, Added = DateTimeOffset.Now });
			}
			AlbumShelf.Save(a);
			return true;
		}
		catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is PersonaConfigException)
		{
			Notice("The album couldn't be saved: " + ex.Message);
			return false;
		}
	}

	private void OpenAlbum(string albumId)
	{
		Album? a;
		try
		{
			a = AlbumShelf.Load(albumId);
		}
		catch (PersonaConfigException ex)
		{
			Notice(ex.Message);
			return;
		}
		if (a == null)
		{
			return;
		}
		RelinkCopies(a);
		new AlbumWindow(AlbumShelf, a, UserNameForCompanions(), (Album x) => EditAlbum(x), CompanionNames().ToDictionary(((string Id, string Name) p) => p.Id, ((string Id, string Name) p) => p.Name), (Window owner, Album x) => PickAquilaPictures(owner, x))
		{
			Owner = this
		}.ShowDialog();
		RefreshMediaIfShowing();
	}

	/// <summary>
	/// Aquila pictures that were added through "from your PC" got copied, which loses their story. Point any such copy
	/// back at the identical Aquila picture (same size and bytes), so who looks at it can be told when and how it was made.
	/// </summary>
	private void RelinkCopies(Album album)
	{
		try
		{
			string files = System.IO.Path.GetFullPath(AlbumShelf.Folder);
			List<AlbumPhoto> copies = album.Photos.Where((AlbumPhoto p) => System.IO.Path.GetFullPath(p.Path).StartsWith(files, StringComparison.OrdinalIgnoreCase) && File.Exists(p.Path)).ToList();
			if (copies.Count == 0)
			{
				return;
			}
			ILookup<long, string> bySize = Media.Scan().Select((MediaItem i) => i.Path).Where(File.Exists).ToLookup((string p) => new FileInfo(p).Length);
			bool changed = false;
			foreach (AlbumPhoto photo in copies)
			{
				byte[] mine = File.ReadAllBytes(photo.Path);
				string? same = bySize[mine.Length].FirstOrDefault((string p) => File.ReadAllBytes(p).AsSpan().SequenceEqual(mine));
				if (same != null && !album.Photos.Any((AlbumPhoto x) => string.Equals(x.Path, same, StringComparison.OrdinalIgnoreCase)))
				{
					photo.Path = same;
					changed = true;
				}
			}
			if (changed)
			{
				AlbumShelf.Save(album);
			}
		}
		catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is PersonaConfigException || ex is ArgumentException)
		{
		}
	}

	/// <summary>
	/// Pick pictures made in Aquila (chats, dreams, days out, Generate) for an album, several at once. They're added
	/// as they are (not copied), so whoever looks at them later can be told when and how each was made.
	/// </summary>
	private List<string> PickAquilaPictures(Window owner, Album album)
	{
		List<PersonaEntry> people;
		List<MediaItem> items;
		Dictionary<string, string> owners;
		try
		{
			people = companion.Registry.Load().Personas;
			items = Media.Scan();
			owners = MediaOwners(people, items);
		}
		catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is PersonaConfigException)
		{
			Notice("Your pictures couldn't be read: " + ex.Message);
			return new List<string>();
		}
		HashSet<string> already = new HashSet<string>(album.Photos.Select((AlbumPhoto p) => p.Path), StringComparer.OrdinalIgnoreCase);
		HashSet<string> chosen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
		List<string> result = new List<string>();
		AquilaWindow dialog = new AquilaWindow { Title = "Aquila · Add to “" + album.Name + "”", Width = 1000, Height = 800, MinWidth = 640, MinHeight = 480, WindowStartupLocation = WindowStartupLocation.CenterOwner, Owner = owner, CloseOnEscape = true };
		ComboBox who = new ComboBox { Width = 240, HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 0, 0, 12) };
		who.Items.Add("Everyone's pictures");
		foreach (PersonaEntry p in people)
		{
			who.Items.Add(p.Name + "'s pictures");
		}
		// Start on the album owner's pictures, else everyone's.
		int start = album.OwnedByYou ? -1 : people.FindIndex((PersonaEntry p) => p.Id == album.Owner);
		who.SelectedIndex = start + 1;
		UniformGrid grid = new UniformGrid { Columns = 5 };
		StackPanel list = new StackPanel();
		list.Children.Add(grid);
		Button more = Ui.Button("Show more", "Btn.Secondary", delegate { });
		more.HorizontalAlignment = HorizontalAlignment.Center;
		more.Margin = new Thickness(0, 10, 0, 10);
		list.Children.Add(more);
		TextBlock status = new TextBlock { TextWrapping = TextWrapping.Wrap };
		Button add = Ui.Button("Add the chosen pictures", "Btn.Primary", delegate
		{
			result = items.Where((MediaItem i) => chosen.Contains(i.Path)).OrderBy((MediaItem i) => i.At).Select((MediaItem i) => i.Path).ToList();
			dialog.Close();
		});
		add.IsEnabled = false;
		List<MediaItem> shown = new List<MediaItem>();
		int count = 0;
		void Fill(bool reset)
		{
			if (reset)
			{
				string id = who.SelectedIndex > 0 ? people[who.SelectedIndex - 1].Id : "";
				shown = items.Where((MediaItem i) => id.Length == 0 || (owners.TryGetValue(i.Path, out string? o) && o == id)).ToList();
				grid.Children.Clear();
				count = 0;
			}
			foreach (MediaItem item in shown.Skip(count).Take(40))
			{
				grid.Children.Add(PickTile(item));
			}
			count = Math.Min(shown.Count, count + 40);
			more.Visibility = count < shown.Count ? Visibility.Visible : Visibility.Collapsed;
			if (shown.Count == 0)
			{
				status.Text = "No pictures here yet.";
			}
		}
		FrameworkElement PickTile(MediaItem item)
		{
			bool inAlbum = already.Contains(item.Path);
			Grid face = new Grid { Height = 150 };
			ImageSource? thumb = MediaThumb(item.Path, 260);
			face.Children.Add(thumb != null ? new Border { CornerRadius = new CornerRadius(8), Background = new ImageBrush(thumb) { Stretch = Stretch.UniformToFill } } : Ui.Icon("\uE91B", 22, "Text.Tertiary"));
			Border tick = new Border
			{
				Width = 26,
				Height = 26,
				CornerRadius = new CornerRadius(13),
				Background = Ui.Brush("Accent"),
				HorizontalAlignment = HorizontalAlignment.Right,
				VerticalAlignment = VerticalAlignment.Top,
				Margin = new Thickness(0, 6, 6, 0),
				IsHitTestVisible = false,
				Child = new TextBlock { Text = "\u2713", Foreground = Brushes.White, FontWeight = FontWeights.Bold, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center },
				Visibility = chosen.Contains(item.Path) ? Visibility.Visible : Visibility.Collapsed
			};
			face.Children.Add(tick);
			if (inAlbum)
			{
				face.Children.Add(new Border { Background = new SolidColorBrush(Color.FromArgb(150, 0, 0, 0)), CornerRadius = new CornerRadius(8), IsHitTestVisible = false, Child = new TextBlock { Text = "Already in it", Foreground = Brushes.White, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center } });
			}
			StackPanel content = new StackPanel();
			content.Children.Add(new Border { CornerRadius = new CornerRadius(8), ClipToBounds = true, Background = Ui.Brush("Surface.2"), Child = face });
			string ownerName = owners.TryGetValue(item.Path, out string? o) ? people.FirstOrDefault((PersonaEntry p) => p.Id == o)?.Name ?? "" : "";
			content.Children.Add(new TextBlock { Text = item.At.ToLocalTime().ToString("MMM d, h:mm tt", CultureInfo.InvariantCulture) + (ownerName.Length > 0 ? " · " + ownerName : ""), FontSize = 12, Foreground = Ui.Brush("Text.Secondary"), TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(2, 4, 0, 0) });
			Button b = new Button { Style = Ui.Style("Btn.Ghost"), Content = content, Padding = new Thickness(0), Margin = new Thickness(0, 0, 10, 12), MinHeight = 0, HorizontalContentAlignment = HorizontalAlignment.Stretch, IsEnabled = !inAlbum, ToolTip = item.Prompt.Length > 0 ? Squeeze(item.Prompt, 200) : null };
			b.Click += delegate
			{
				if (!chosen.Remove(item.Path))
				{
					chosen.Add(item.Path);
				}
				tick.Visibility = chosen.Contains(item.Path) ? Visibility.Visible : Visibility.Collapsed;
				add.IsEnabled = chosen.Count > 0;
				add.Content = chosen.Count == 0 ? "Add the chosen pictures" : "Add " + chosen.Count + (chosen.Count == 1 ? " picture" : " pictures");
				status.Text = "";
			};
			return b;
		}
		more.Click += delegate { Fill(reset: false); };
		who.SelectionChanged += delegate { status.Text = ""; Fill(reset: true); };
		Fill(reset: true);
		DockPanel body = new DockPanel();
		DockPanel.SetDock(who, Dock.Top);
		body.Children.Add(who);
		body.Children.Add(new ScrollViewer { Content = list, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled });
		Button cancel = Ui.Button("Cancel", "Btn.Secondary", delegate { dialog.Close(); });
		dialog.Content = Ui.DialogScaffold("Add your Aquila pictures", "Click pictures to choose them (click again to unchoose). Pictures from a chat, dream or day out keep their story: whoever looks back at them is told when and how they were made.", body, status, cancel, add);
		dialog.ShowDialog();
		return result;
	}

	/// <summary>Copies photos from your PC into an album (sized like the originals, kept even if you move yours).</summary>
	internal static List<string> CopyIntoAlbum(IEnumerable<string> sources, string folder)
	{
		Directory.CreateDirectory(folder);
		List<string> made = new List<string>();
		foreach (string src in sources)
		{
			try
			{
				// Named by when the photo was taken (its file time), so they know when it's from.
				string name = File.GetLastWriteTime(src).ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture) + "-" + Guid.NewGuid().ToString("N")[..6] + System.IO.Path.GetExtension(src).ToLowerInvariant();
				string to = System.IO.Path.Combine(folder, name);
				File.Copy(src, to);
				made.Add(to);
			}
			catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is ArgumentException || ex is NotSupportedException)
			{
			}
		}
		return made;
	}

	// ---------------- Who may see what ----------------

	/// <summary>Whether <paramref name="viewer"/> is part of <paramref name="owner"/>'s life: the same companion, or a relationship between them and both in the same reality.</summary>
	private bool MayKnow(string owner, string viewer)
	{
		if (owner == viewer)
		{
			return true;
		}
		try
		{
			if (!Relationships.Known(owner, viewer))
			{
				return false;
			}
			Reality? a = Realities.Of(owner);
			Reality? b = Realities.Of(viewer);
			return a != null && b != null && a.Id == b.Id;
		}
		catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is JsonException || ex is PersonaConfigException)
		{
			return false;
		}
	}

	/// <summary>The albums a companion may see: your albums only if you shared them with them; a companion's only if they're close to that companion and live in the same reality.</summary>
	private List<Album> AlbumsFor(string viewer, IEnumerable<Album> all)
	{
		try
		{
			Relationships.Reload();
		}
		catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is JsonException)
		{
		}
		return Albums.Visible(all, viewer, MayKnow);
	}

	// ---------------- What they know about it ----------------

	private string AlbumLine(string personaId)
	{
		if (companion == null)
		{
			return "";
		}
		try
		{
			return Albums.ChatLine(AlbumsFor(personaId, AlbumShelf.All()), personaId, UserNameForCompanions(), DateTimeOffset.Now);
		}
		catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
		{
			return "";
		}
	}

	/// <summary>
	/// When and how a picture was made: the chat it was drawn in (the moments around it, with the date), the dream or
	/// day of theirs it came from, or else just when it was made and what was asked for. "" if nothing's known.
	/// </summary>
	/// <summary>How she and the others in an album look, so she recognises herself and them in the pictures.</summary>
	private string AlbumLooks(CompanionRuntime runtime, string name, string personaId, Album album)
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
		foreach ((string Name, string Gender, string Looks) other in PeopleFor(album.People.Append(album.Owner).Where((string id) => id != personaId && id != Albums.You)))
		{
			sb.Append("- ").Append(other.Name).Append(": ").Append(other.Looks.Trim().Truncate(500)).Append('\n');
		}
		(string Name, string Looks)? you = YouAsSeenBy(personaId);
		if (you.HasValue)
		{
			sb.Append("- ").Append(you.Value.Name.Length > 0 ? you.Value.Name : UserNameForCompanions()).Append(": ").Append(you.Value.Looks.Trim().Truncate(500)).Append('\n');
		}
		return sb.ToString().TrimEnd();
	}

	private string PictureBackstory(string path, string personaId)
	{
		string userName = UserNameForCompanions();
		string still = MessageView.IsVideo(path) ? System.IO.Path.ChangeExtension(path, ".png") : path;
		foreach (ChatSession chat in chats.Where((ChatSession c) => c.IsCompanion))
		{
			int at = chat.Turns.FindIndex((Turn t) => t.Pictures.Any((string p) => string.Equals(MessageView.IsVideo(p) ? System.IO.Path.ChangeExtension(p, ".png") : p, still, StringComparison.OrdinalIgnoreCase)));
			if (at < 0)
			{
				continue;
			}
			Turn turn = chat.Turns[at];
			string when = turn.Created.ToLocalTime().ToString("dddd, MMMM d, yyyy 'around' h tt", CultureInfo.InvariantCulture);
			if (chat.PersonaId != personaId)
			{
				// Someone else's chat is theirs: say only that much, and only to someone close to them.
				return MayKnow(chat.PersonaId, personaId) ? when + ", made in a chat between " + userName + " and " + chat.PersonaName + " (you weren't there)." : when + ".";
			}
			string who = "your chat with " + userName;
			List<string> lines = new List<string>();
			foreach (Turn t in chat.Turns.Skip(Math.Max(0, at - 2)).Take(Math.Min(3, at + 1)))
			{
				if (!t.Unprompted && t.User.Trim().Length > 0)
				{
					lines.Add(userName + ": " + Squeeze(Attachments.VisibleText(t), 220));
				}
				if (t.Answer.Trim().Length > 0)
				{
					lines.Add((t.ByGuest ? t.SpeakerName : chat.PersonaName) + ": " + Squeeze(ThoughtMarkup.StripThoughts(t.Answer), 220));
				}
			}
			return turn.Created.ToLocalTime().ToString("dddd, MMMM d, yyyy 'around' h tt", CultureInfo.InvariantCulture) + ", made in " + who + (chat.Location.Length > 0 ? " (" + chat.Location + ")" : "") + ". Around it: " + string.Join(" / ", lines);
		}
		foreach ((string id, string name) in CompanionNames())
		{
			try
			{
				JournalEntry? e = Journal.Read(id).FirstOrDefault((JournalEntry e) => string.Equals(e.Picture, still, StringComparison.OrdinalIgnoreCase));
				if (e != null && id != personaId)
				{
					return e.At.ToLocalTime().ToString("dddd, MMMM d, yyyy", CultureInfo.InvariantCulture) + (MayKnow(id, personaId) ? ": a picture from " + name + "'s own day (you weren't there)." : ".");
				}
				if (e != null)
				{
					string what = e.Kind == ThoughtKinds.Dream ? "a dream" : e.Kind == ThoughtKinds.Outing ? "a day out" : "a daydream";
					return e.At.ToLocalTime().ToString("dddd, MMMM d, yyyy 'around' h tt", CultureInfo.InvariantCulture) + ": a picture of " + (id == personaId ? "your " : name + "'s ") + what + ": " + Squeeze(e.Text, 400);
				}
			}
			catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is PersonaConfigException || ex is JsonException)
			{
			}
		}
		try
		{
			DateTimeOffset made = MediaLibrary.WhenMade(path);
			string prompt = MediaLibrary.ReadSidecar(path).Prompt;
			return made.ToLocalTime().ToString("MMMM d, yyyy", CultureInfo.InvariantCulture) + (prompt.Length > 0 ? ": made in Aquila from the description “" + Squeeze(prompt, 300) + "”" : ": a photo " + userName + " added");
		}
		catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is ArgumentException)
		{
			return "";
		}
	}

	// ---------------- Looking back, in their own time ----------------

	/// <summary>A free day turn: if they feel like looking back (or you commented on a picture of theirs), they go through an album they're in. True if they did (or tried).</summary>
	private async Task<bool> MaybeAlbumAsync(string personaId, string name, bool away, bool night, DateTimeOffset now)
	{
		if (night || livingRunning || !CanSeePictures)
		{
			return false;
		}
		List<Album> albums;
		try
		{
			albums = AlbumsFor(personaId, AlbumShelf.All());
		}
		catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
		{
			return false;
		}
		if (Albums.Theirs(albums, personaId).Count == 0)
		{
			return false;
		}
		foreach (Album a in Albums.Theirs(albums, personaId))
		{
			RelinkCopies(a);
		}
		List<string> feelings = new List<string>();
		MoodState? mood = companion.Moods.Current(personaId);
		if (mood != null)
		{
			feelings.Add(mood.Word + " " + mood.Why);
		}
		try
		{
			feelings.AddRange(Journal.Read(personaId).Where((JournalEntry e) => now - e.At < TimeSpan.FromHours(12)).TakeLast(3).Select((JournalEntry e) => e.Text));
		}
		catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is PersonaConfigException)
		{
		}
		double chance = Albums.ChanceFor(albums, personaId, Albums.SoundsNostalgic(feelings), now);
		if (chance <= 0 || Random.Shared.NextDouble() >= chance)
		{
			return false;
		}
		await LookBackAsync(personaId, name, away, albums);
		return true;
	}

	private async Task LookBackAsync(string personaId, string name, bool away, List<Album> albums)
	{
		if (livingRunning)
		{
			return;
		}
		livingRunning = true;
		livingCts = new CancellationTokenSource();
		CancellationToken ct = livingCts.Token;
		DateTimeOffset now = DateTimeOffset.Now;
		string albumName = "";
		try
		{
			(Album Album, List<AlbumPhoto> Photos) pick = Albums.Pick(albums, personaId, Random.Shared.NextDouble()) ?? throw new InvalidDataException("there's no album for " + name + " to look through.");
			Album album = pick.Album;
			albumName = album.Name;
			List<AlbumPhoto> photos = new List<AlbumPhoto>();
			List<string> images = new List<string>();
			foreach (AlbumPhoto p in pick.Photos)
			{
				try
				{
					string path = p.Path;
					byte[] jpeg = await Task.Run(() => PictureForEyes(path), ct);
					images.Add("data:image/jpeg;base64," + Convert.ToBase64String(jpeg));
					photos.Add(p);
				}
				catch (Exception ex) when (ex is IOException || ex is NotSupportedException || ex is UnauthorizedAccessException || ex is ArgumentException || ex is FileFormatException || ex is InvalidOperationException)
				{
				}
			}
			if (photos.Count == 0)
			{
				throw new InvalidDataException("the pictures in “" + album.Name + "” couldn't be opened (were they moved or deleted?).");
			}
			CompanionRuntime runtime = companion.Open(personaId);
			string gender = runtime.Config.Gender;
			string userName = UserNameForCompanions();
			SetLivingStatus(name + " is looking back through “" + album.Name.Truncate(50) + "”…");
			DailyState? today = Today.Load(personaId, now);
			MoodState? moodNow = companion.Moods.Current(personaId);
			string moodText = moodNow == null ? "" : moodNow.Word + ", " + MoodRules.Decayed(moodNow, now).ToString("0") + "/10" + (moodNow.Why.Length > 0 ? " (" + moodNow.Why + ")" : "");
			string context = Playground.Context(runtime.Config.PersonalitySheet, today?.Line(now) ?? "", moodText, null, Whereabouts.Get(personaId)?.Line(now) ?? "", now);
			Dictionary<string, string> names = CompanionNames().ToDictionary(((string Id, string Name) p) => p.Id, ((string Id, string Name) p) => p.Name);
			context = context.TrimEnd() + "\n\n" + AlbumLooks(runtime, name, personaId, album);
			string system = Albums.Prompt(name, userName, gender);
			string user = Albums.User(context, album, photos, personaId, (string id) => names.TryGetValue(id, out string? n) ? n : "", userName, now, (AlbumPhoto p) => PictureBackstory(p.Path, personaId));
			AlbumVisit visit = Albums.Parse(await AskInnerLifeAsync(new StoryOf(personaId, name), system, user, ct, 1200, 0.9, images), photos.Count)
				?? Albums.Parse(await AskInnerLifeAsync(new StoryOf(personaId, name), system, user, ct, 1200, 0.75, images), photos.Count)
				?? throw new InvalidDataException("the chat model's account of " + name + " looking back wasn't usable.");
			ct.ThrowIfCancellationRequested();

			// Read it again in case you changed it meanwhile, and match the pictures by id.
			Album fresh = AlbumShelf.Load(album.Id) ?? throw new InvalidDataException("“" + album.Name + "” was deleted meanwhile.");
			List<AlbumPhoto> same = photos.Select((AlbumPhoto p) => fresh.Photos.FirstOrDefault((AlbumPhoto f) => f.Id == p.Id) ?? p).ToList();
			List<string> done = Albums.Apply(fresh, same, visit, personaId, name, now);
			AlbumShelf.Save(fresh);
			if (visit.MoodWord.Length > 0)
			{
				companion.Moods.Offer(personaId, new MoodState(visit.MoodWord, visit.MoodStrength, visit.MoodWhy, now, MoodSources.Thought), now);
			}
			JournalEntry entry = new JournalEntry
			{
				PersonaId = personaId,
				At = now,
				Kind = ThoughtKinds.Album,
				Text = Albums.Memory(fresh, same, visit, userName),
				Urge = visit.Urge,
				MoodWord = visit.MoodWord,
				MoodStrength = visit.MoodStrength,
				MoodWhy = visit.MoodWhy,
				Note = done.Count > 0 ? "In “" + fresh.Name + "”: " + string.Join("; ", done) : "Looked through “" + fresh.Name + "”."
			};
			LivingPolicy policy = settings.Living.Policy();
			if (settings.Living.MessageFirst && away && visit.Urge >= policy.ReachOutAbove && WhyNotTell(personaId, now, policy) == null)
			{
				SetLivingStatus(name + " is writing to you about “" + fresh.Name.Truncate(50) + "”…");
				InnerThought told = new InnerThought(ThoughtKinds.Memory, visit.Thoughts, "", visit.Urge, visit.MessageIdea);
				string cue = "[No new message from them. It's " + now.ToString("dddd h:mm tt") + ". You've just been looking back through the album \"" + fresh.Name + "\" they made of you. " + entry.Text
					+ (visit.MessageIdea.Length > 0 ? " You want to tell them: " + visit.MessageIdea + "." : "") + " Write only the message you send now, in your usual style. Don't mention being prompted.]";
				(ChatSession into, Turn turn) = await MessageFirstAsync(runtime, personaId, name, LatestChatWith(personaId), told, now - runtime.Store.LastInteraction, ct, cue,
					"[No message from them: you messaged them first, at " + now.ToString("h:mm tt") + ", after looking back through the album “" + fresh.Name + "”]");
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
				Notice(name + " looked back through “" + fresh.Name + "” and left " + (done.Count == 1 ? "a reaction" : done.Count + " reactions") + ": " + done[0] + " See it in My Media → Albums.");
			}
			SetLivingStatus(name + " looked back through “" + fresh.Name.Truncate(50) + "” at " + now.ToString("h:mm tt") + ".");
			RefreshMediaIfShowing();
			LivingChanged?.Invoke();
		}
		catch (OperationCanceledException)
		{
			SetLivingStatus(name + " closed the album because you came back.");
		}
		catch (Exception ex) when (ex is IOException || ex is InvalidDataException || ex is PersonaConfigException || ex is HttpRequestException || ex is UnauthorizedAccessException || ex is InvalidOperationException || ex is JsonException || ex is DriveStateUnavailableException || ex is ArgumentException)
		{
			lastThought[personaId] = now;
			LivingProblem("Looking back" + (albumName.Length > 0 ? " through “" + albumName.Truncate(40) + "”" : "") + ": " + ex.Message);
		}
		finally
		{
			livingRunning = false;
			livingCts?.Dispose();
			livingCts = null;
		}
	}
}
