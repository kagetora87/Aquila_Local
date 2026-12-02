using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using AquilaLocal.Companion;
using AquilaLocal.Companion.Pictures;
using Microsoft.Win32;

namespace AquilaLocal;

/// <summary>One album: its pictures as a grid with everyone's reactions under each, and ways to add more.</summary>
public sealed class AlbumWindow : AquilaWindow
{
	private readonly AlbumStore store;

	private Album album;

	private readonly string userName;

	private readonly Func<Album, Album?> edit;

	private readonly Func<Window, Album, List<string>> pickAquila;

	private readonly Dictionary<string, string> names;

	private readonly StackPanel body = new StackPanel();

	private readonly TextBlock status = new TextBlock { TextWrapping = TextWrapping.Wrap };

	public AlbumWindow(AlbumStore store, Album album, string userName, Func<Album, Album?> edit, Dictionary<string, string> names, Func<Window, Album, List<string>> pickAquila)
	{
		this.pickAquila = pickAquila;
		this.store = store;
		this.album = album;
		this.userName = userName;
		this.edit = edit;
		this.names = names;
		Title = "Aquila · " + album.Name;
		Width = 1000;
		Height = 820;
		MinWidth = 640;
		MinHeight = 480;
		WindowStartupLocation = WindowStartupLocation.CenterOwner;
		CloseOnEscape = true;
		Button fromAquila = Ui.Button(Ui.IconLabel("\uE91B", "Add your Aquila pictures…"), "Btn.Primary", delegate { AddFromAquila(); });
		Button add = Ui.Button(Ui.IconLabel("", "Add photos from your PC…"), "Btn.Secondary", delegate { AddFromPc(); });
		Button change = Ui.Button(Ui.IconLabel("", "Edit album…"), "Btn.Secondary", delegate
		{
			if (this.edit(this.album) is Album a)
			{
				this.album = a;
				Title = "Aquila · " + a.Name;
				Build();
			}
		});
		Button delete = Ui.Button("Delete album…", "Btn.Ghost", delegate { Delete(); });
		Button close = Ui.Button("Close", "Btn.Secondary", delegate { Close(); });
		Content = Ui.DialogScaffold(album.Name, About(), body, status, delete, change, add, close, fromAquila);
		Build();
	}

	private string About()
	{
		string who = string.Join(", ", album.People.Select((string id) => names.TryGetValue(id, out string? n) ? n : "").Where((string n) => n.Length > 0));
		string whose = album.OwnedByYou ? "Your album. " : (names.TryGetValue(album.Owner, out string? on) ? on : "A companion") + "'s album: they look back through it now and then. ";
		return (album.Description.Length > 0 ? album.Description + " · " : "") + whose + (who.Length > 0 ? "Shared with " + who + ": they look back through it now and then, react and comment." : album.OwnedByYou ? "Not shared with anyone yet: press Edit album to choose who sees it." : "");
	}

	private void Build()
	{
		body.Children.Clear();
		try
		{
			album = store.Load(album.Id) ?? album;
		}
		catch (PersonaConfigException ex)
		{
			Say(ex.Message, bad: true);
		}
		if (album.Photos.Count == 0)
		{
			body.Children.Add(Ui.Text("No pictures yet.", "Type.Body"));
			return;
		}
		UniformGrid grid = new UniformGrid { Columns = 4 };
		foreach (AlbumPhoto p in album.Photos)
		{
			grid.Children.Add(Tile(p));
		}
		body.Children.Add(grid);
	}

	private FrameworkElement Tile(AlbumPhoto p)
	{
		Grid face = new Grid { Height = 200 };
		ImageSource? thumb = Thumb(p.Path, 360);
		face.Children.Add(thumb != null ? new Border { CornerRadius = new CornerRadius(10), Background = new ImageBrush(thumb) { Stretch = Stretch.UniformToFill } } : Ui.Icon("", 28, "Text.Tertiary"));
		StackPanel content = new StackPanel();
		content.Children.Add(new Border { CornerRadius = new CornerRadius(10), ClipToBounds = true, Background = Ui.Brush("Surface.2"), Child = face });
		string reactions = string.Join(" ", p.Reactions.GroupBy((PhotoReaction r) => r.Emoji).Select((IGrouping<string, PhotoReaction> g) => g.Key + (g.Count() > 1 ? g.Count().ToString() : "")));
		int theirs = p.Comments.Count((PhotoComment c) => c.By != Albums.You && !c.Seen);
		string line = (reactions.Length > 0 ? reactions + "  " : "") + (p.Comments.Count > 0 ? "💬 " + p.Comments.Count : "") + (theirs > 0 ? "  · " + theirs + " new" : "");
		content.Children.Add(new TextBlock { Text = line.Length > 0 ? line : p.Caption.Length > 0 ? p.Caption : " ", FontSize = 13, Foreground = Ui.Brush(theirs > 0 ? "Accent" : "Text.Secondary"), TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(2, 5, 0, 0) });
		Button b = new Button { Style = Ui.Style("Btn.Ghost"), Content = content, Padding = new Thickness(0), Margin = new Thickness(0, 0, 10, 14), MinHeight = 0, HorizontalContentAlignment = HorizontalAlignment.Stretch, ToolTip = p.Caption.Length > 0 ? p.Caption : null };
		Ui.SetRadius(b, new CornerRadius(10));
		b.Click += delegate
		{
			new PhotoWindow(store, album.Id, p.Id, userName) { Owner = this }.ShowDialog();
			Build();
		};
		return b;
	}

	private void AddFromAquila()
	{
		List<string> picked = pickAquila(this, album);
		if (picked.Count == 0)
		{
			return;
		}
		try
		{
			Album a = store.Load(album.Id) ?? album;
			int added = 0;
			foreach (string p in picked.Where((string p) => !a.Photos.Any((AlbumPhoto x) => string.Equals(x.Path, p, StringComparison.OrdinalIgnoreCase))))
			{
				a.Photos.Add(new AlbumPhoto { Path = p, Added = DateTimeOffset.Now });
				added++;
			}
			store.Save(a);
			album = a;
			Say(added + (added == 1 ? " picture added." : " pictures added."), bad: false);
			Build();
		}
		catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is PersonaConfigException)
		{
			Say(ex.Message, bad: true);
		}
	}

	private void AddFromPc()
	{
		OpenFileDialog dialog = new OpenFileDialog { Title = "Photos for “" + album.Name + "”", Filter = "Pictures|*.jpg;*.jpeg;*.png;*.bmp;*.webp;*.gif", Multiselect = true };
		if (dialog.ShowDialog(this) != true)
		{
			return;
		}
		try
		{
			// Aquila's own pictures (picked from its pictures folder) stay where they are, so their story can be found.
			string albums = System.IO.Path.GetFullPath(store.Folder);
			string root = System.IO.Path.GetDirectoryName(albums)! + System.IO.Path.DirectorySeparatorChar;
			List<string> own = dialog.FileNames.Where((string f) => System.IO.Path.GetFullPath(f).StartsWith(root, StringComparison.OrdinalIgnoreCase) && !System.IO.Path.GetFullPath(f).StartsWith(albums, StringComparison.OrdinalIgnoreCase)).ToList();
			List<string> copied = own.Concat(MainWindow.CopyIntoAlbum(dialog.FileNames.Except(own), store.FilesFolder(album.Id))).ToList();
			Album a = store.Load(album.Id) ?? album;
			foreach (string c in copied)
			{
				a.Photos.Add(new AlbumPhoto { Path = c, Added = DateTimeOffset.Now });
			}
			store.Save(a);
			album = a;
			Say(copied.Count + (copied.Count == 1 ? " photo added." : " photos added."), bad: false);
			Build();
		}
		catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is PersonaConfigException)
		{
			Say(ex.Message, bad: true);
		}
	}

	private void Delete()
	{
		if (!AquilaDialog.Confirm(this, "Delete “" + album.Name + "”?", "The album, its captions, reactions and comments are deleted, along with copies of photos you added from your PC. Your pictures in My Media stay. What your companions remember of it stays theirs.", "Delete", "Keep it", DialogKind.Danger))
		{
			return;
		}
		try
		{
			store.Delete(album.Id);
			Close();
		}
		catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is PersonaConfigException)
		{
			Say(ex.Message, bad: true);
		}
	}

	internal static ImageSource? Thumb(string path, int width)
	{
		try
		{
			BitmapImage image = new BitmapImage();
			image.BeginInit();
			image.CacheOption = BitmapCacheOption.OnLoad;
			image.StreamSource = new MemoryStream(File.ReadAllBytes(path));
			image.DecodePixelWidth = width;
			image.EndInit();
			image.Freeze();
			return image;
		}
		catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is NotSupportedException || ex is ArgumentException || ex is FileFormatException || ex is InvalidOperationException)
		{
			return null;
		}
	}

	private void Say(string text, bool bad)
	{
		status.Text = text;
		status.Foreground = Ui.Brush(bad ? "Danger" : "Text.Secondary");
	}
}

/// <summary>One picture in an album, social-media style: big picture, caption, everyone's emoji, and the comment thread.</summary>
public sealed class PhotoWindow : AquilaWindow
{
	private readonly AlbumStore store;

	private readonly string albumId;

	private readonly string photoId;

	private readonly string userName;

	private readonly StackPanel side = new StackPanel();

	private readonly TextBlock status = new TextBlock { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 8, 0, 0) };

	public PhotoWindow(AlbumStore store, string albumId, string photoId, string userName)
	{
		this.store = store;
		this.albumId = albumId;
		this.photoId = photoId;
		this.userName = userName;
		Width = 1100;
		Height = 820;
		MinWidth = 760;
		MinHeight = 520;
		WindowStartupLocation = WindowStartupLocation.CenterOwner;
		CloseOnEscape = true;
		(Album? album, AlbumPhoto? photo) = Find();
		Title = "Aquila · " + (album?.Name ?? "Album");
		if (album == null || photo == null)
		{
			Content = Ui.Text("This picture isn't in the album any more.", "Type.Body");
			return;
		}
		// Opening it means you've seen what they said.
		if (photo.Comments.Any((PhotoComment c) => c.By != Albums.You && !c.Seen))
		{
			foreach (PhotoComment c in photo.Comments)
			{
				c.Seen = true;
			}
			Save(album);
		}
		Grid layout = new Grid { Margin = new Thickness(20) };
		layout.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
		layout.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(380) });
		Image image = new Image { Source = AlbumWindow.Thumb(photo.Path, 1400), Stretch = Stretch.Uniform, Cursor = System.Windows.Input.Cursors.Hand, ToolTip = "Open full size" };
		RenderOptions.SetBitmapScalingMode(image, BitmapScalingMode.HighQuality);
		string path = photo.Path;
		image.MouseLeftButtonUp += delegate
		{
			try
			{
				System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(path) { UseShellExecute = true });
			}
			catch (Exception ex) when (ex is System.ComponentModel.Win32Exception || ex is InvalidOperationException)
			{
				Say(ex.Message, bad: true);
			}
		};
		layout.Children.Add(new Border { CornerRadius = new CornerRadius(12), ClipToBounds = true, Background = Ui.Brush("Surface.1"), Child = image, Margin = new Thickness(0, 0, 20, 0) });
		ScrollViewer scroll = new ScrollViewer { Content = side, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
		Grid.SetColumn(scroll, 1);
		layout.Children.Add(scroll);
		Content = layout;
		Build();
	}

	private (Album?, AlbumPhoto?) Find()
	{
		try
		{
			Album? a = store.Load(albumId);
			return (a, a?.Photos.FirstOrDefault((AlbumPhoto p) => p.Id == photoId));
		}
		catch (PersonaConfigException)
		{
			return (null, null);
		}
	}

	private void Build()
	{
		side.Children.Clear();
		(Album? album, AlbumPhoto? photo) = Find();
		if (album == null || photo == null)
		{
			side.Children.Add(Ui.Text("This picture isn't in the album any more.", "Type.Body"));
			return;
		}
		side.Children.Add(Ui.Text(album.Name, "Type.Title"));
		TextBlock when = Ui.Text("Added " + photo.Added.ToLocalTime().ToString("MMMM d, yyyy"), "Type.Small");
		when.Margin = new Thickness(0, 4, 0, 10);
		side.Children.Add(when);

		TextBox caption = new TextBox { Text = photo.Caption, TextWrapping = TextWrapping.Wrap, AcceptsReturn = false, MaxLength = 300 };
		Ui.SetPlaceholder(caption, "Write a caption");
		caption.LostFocus += delegate
		{
			Edit((Album a, AlbumPhoto p) => p.Caption = caption.Text.Trim());
		};
		side.Children.Add(Ui.Field("Caption", caption, "", 0));

		// Reactions: theirs, and yours to pick.
		side.Children.Add(Ui.Section("Reactions", 14));
		List<PhotoReaction> others = photo.Reactions.Where((PhotoReaction r) => r.By != Albums.You).ToList();
		if (others.Count > 0)
		{
			side.Children.Add(Ui.Text(string.Join("   ", others.Select((PhotoReaction r) => r.Emoji + " " + r.Name)), "Type.Body"));
		}
		string mine = photo.Reactions.FirstOrDefault((PhotoReaction r) => r.By == Albums.You)?.Emoji ?? "";
		WrapPanel quick = new WrapPanel { Margin = new Thickness(0, 6, 0, 0) };
		foreach (string emoji in Albums.QuickEmoji)
		{
			string e = emoji;
			Button b = new Button { Content = new Emoji.Wpf.TextBlock { Text = e, FontSize = 18 }, Style = Ui.Style(e == mine ? "Btn.Primary" : "Btn.Ghost"), Padding = new Thickness(6, 2, 6, 2), MinHeight = 0, Margin = new Thickness(0, 0, 4, 4), ToolTip = e == mine ? "Your reaction (click to take it back)" : "React" };
			b.Click += delegate
			{
				Edit(delegate(Album a, AlbumPhoto p)
				{
					bool same = p.Reactions.Any((PhotoReaction r) => r.By == Albums.You && r.Emoji == e);
					p.Reactions.RemoveAll((PhotoReaction r) => r.By == Albums.You);
					if (!same)
					{
						p.Reactions.Add(new PhotoReaction { By = Albums.You, Name = userName, Emoji = e, At = DateTimeOffset.Now });
					}
				});
				Build();
			};
			quick.Children.Add(b);
		}
		side.Children.Add(quick);

		// Comments: the thread, replies under what they answer.
		side.Children.Add(Ui.Section("Comments", 14));
		if (photo.Comments.Count == 0)
		{
			side.Children.Add(Ui.Text("No comments yet. Say something, and whoever's in this album may answer when they look back through it.", "Type.Small"));
		}
		foreach (PhotoComment c in Ordered(photo.Comments))
		{
			side.Children.Add(CommentRow(c, photo));
		}
		TextBox write = new TextBox { TextWrapping = TextWrapping.Wrap, AcceptsReturn = true, Height = 64, VerticalContentAlignment = VerticalAlignment.Top, MaxLength = Albums.MaxCommentChars, Margin = new Thickness(0, 10, 0, 0) };
		Ui.SetPlaceholder(write, "Add a comment");
		side.Children.Add(write);
		Button post = Ui.Button("Post", "Btn.Primary", delegate
		{
			string text = write.Text.Trim();
			if (text.Length == 0)
			{
				return;
			}
			Edit((Album a, AlbumPhoto p) => p.Comments.Add(new PhotoComment { By = Albums.You, Name = userName, Text = text, At = DateTimeOffset.Now, Seen = true }));
			Build();
		});
		post.HorizontalAlignment = HorizontalAlignment.Left;
		post.Margin = new Thickness(0, 6, 0, 0);
		side.Children.Add(post);
		if (photo.Description.Length > 0)
		{
			TextBlock saw = Ui.Text("What they see in it: " + photo.Description, "Type.Small");
			saw.TextWrapping = TextWrapping.Wrap;
			saw.Margin = new Thickness(0, 14, 0, 0);
			side.Children.Add(saw);
		}
		Button remove = Ui.Button("Remove from album", "Btn.Ghost", delegate
		{
			if (!AquilaDialog.Confirm(this, "Remove this picture from “" + album.Name + "”?", "Its caption, reactions and comments go with it. The picture itself stays in My Media.", "Remove", "Keep it"))
			{
				return;
			}
			Edit((Album a, AlbumPhoto p) => a.Photos.Remove(p));
			Close();
		});
		remove.HorizontalAlignment = HorizontalAlignment.Left;
		remove.Margin = new Thickness(0, 16, 0, 0);
		side.Children.Add(remove);
		side.Children.Add(status);
	}

	/// <summary>Oldest first, each reply right under what it answers.</summary>
	private static List<PhotoComment> Ordered(List<PhotoComment> all)
	{
		List<PhotoComment> list = new List<PhotoComment>();
		void Add(PhotoComment c)
		{
			list.Add(c);
			foreach (PhotoComment r in all.Where((PhotoComment r) => r.ReplyTo == c.Id).OrderBy((PhotoComment r) => r.At))
			{
				if (!list.Contains(r))
				{
					Add(r);
				}
			}
		}
		foreach (PhotoComment c in all.Where((PhotoComment c) => c.ReplyTo.Length == 0 || all.All((PhotoComment p) => p.Id != c.ReplyTo)).OrderBy((PhotoComment c) => c.At))
		{
			Add(c);
		}
		return list;
	}

	private UIElement CommentRow(PhotoComment c, AlbumPhoto photo)
	{
		bool reply = c.ReplyTo.Length > 0 && photo.Comments.Any((PhotoComment p) => p.Id == c.ReplyTo);
		StackPanel row = new StackPanel { Margin = new Thickness(reply ? 22 : 0, 6, 0, 2) };
		row.Children.Add(new TextBlock { Text = (c.By == Albums.You ? "You" : c.Name) + "  ·  " + c.At.ToLocalTime().ToString("MMM d, h:mm tt"), FontWeight = FontWeights.SemiBold, FontSize = 13, Foreground = Ui.Brush(c.By == Albums.You ? "Text.Secondary" : "Accent") });
		Emoji.Wpf.TextBlock text = new Emoji.Wpf.TextBlock { Text = c.Text, TextWrapping = TextWrapping.Wrap, Foreground = Ui.Brush("Text.Primary"), FontSize = 14 };
		row.Children.Add(text);
		if (c.By == Albums.You)
		{
			Button delete = Ui.Button("Delete", "Btn.Ghost", delegate
			{
				Edit((Album a, AlbumPhoto p) => p.Comments.RemoveAll((PhotoComment x) => x.Id == c.Id));
				Build();
			});
			delete.Padding = new Thickness(4, 0, 4, 0);
			delete.MinHeight = 0;
			delete.HorizontalAlignment = HorizontalAlignment.Left;
			row.Children.Add(delete);
		}
		return row;
	}

	private void Edit(Action<Album, AlbumPhoto> change)
	{
		(Album? album, AlbumPhoto? photo) = Find();
		if (album == null || photo == null)
		{
			return;
		}
		change(album, photo);
		Save(album);
	}

	private void Save(Album album)
	{
		try
		{
			store.Save(album);
		}
		catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is PersonaConfigException)
		{
			Say(ex.Message, bad: true);
		}
	}

	private void Say(string text, bool bad)
	{
		status.Text = text;
		status.Foreground = Ui.Brush(bad ? "Danger" : "Text.Secondary");
	}
}
