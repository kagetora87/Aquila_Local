using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using AquilaLocal.Companion;
using AquilaLocal.Companion.Pictures;
using Microsoft.Win32;

namespace AquilaLocal;

/// <summary>The feed in My Media: the same posts as on your phone, newest first, and posting your own photos.</summary>
public partial class MainWindow
{
	/// <summary>My Media shows the feed instead of every picture.</summary>
	private bool mediaFeed;

	/// <summary>Who of your companions can see a post, in words.</summary>
	private string FeedWhoSees(FeedPost post)
	{
		List<(string Id, string Name)> names = CompanionNames();
		List<string> can = names.Where(((string Id, string Name) n) => n.Id != post.By && Feed.MaySee(post, n.Id, FeedScore, SameWorld)).Select(((string Id, string Name) n) => n.Name).ToList();
		if (post.ByYou)
		{
			return "Only " + (can.Count > 0 ? string.Join(", ", can) : "you") + " can see this.";
		}
		return can.Count == 0 ? "Only you and " + post.Name + " can see this." : "Seen by you, " + post.Name + " and " + string.Join(", ", can) + ".";
	}

	private FrameworkElement FeedView()
	{
		StackPanel list = new StackPanel { Margin = new Thickness(0, 0, 0, 28), MaxWidth = 680, HorizontalAlignment = HorizontalAlignment.Left };
		Button make = Ui.Button(Ui.IconLabel("", "Post a photo"), "Btn.Primary", delegate
		{
			if (PostPhoto())
			{
				RefreshMediaIfShowing();
			}
		});
		make.HorizontalAlignment = HorizontalAlignment.Left;
		make.Margin = new Thickness(0, 0, 0, 14);
		list.Children.Add(make);
		List<FeedPost> posts;
		FeedStore shelf = FeedShelf;
		try
		{
			Relationships.Reload();
		}
		catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is System.Text.Json.JsonException || ex is PersonaConfigException)
		{
		}
		try
		{
			posts = shelf.All().Take(80).ToList();
		}
		catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
		{
			list.Children.Add(Ui.Text("The feed couldn't be read: " + ex.Message, "Type.Small"));
			return list;
		}
		if (posts.Count == 0)
		{
			TextBlock none = Ui.Text("Nothing posted yet. When your companions are out living their own days and take a photo they'd want to share, they post it here. You can post one too.", "Type.Body");
			none.Foreground = Ui.Brush("Text.Secondary");
			none.TextWrapping = TextWrapping.Wrap;
			list.Children.Add(none);
			return list;
		}
		foreach (FeedPost p in posts)
		{
			list.Children.Add(FeedCard(p));
		}
		// Showing them counts as seeing the posts (comments are seen when you open one).
		foreach (FeedPost p in posts.Where((FeedPost p) => !p.Seen))
		{
			p.Seen = true;
			try
			{
				shelf.Save(p);
			}
			catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is PersonaConfigException)
			{
			}
		}
		return list;
	}

	private FrameworkElement FeedCard(FeedPost p)
	{
		StackPanel card = new StackPanel();
		string with = string.Join(", ", p.Tags.Where((string t) => t != p.By && t != Feed.You).Select((string t) => CompanionNames().FirstOrDefault(((string Id, string Name) n) => n.Id == t).Name ?? "").Where((string n) => n.Length > 0));
		StackPanel head = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(2, 0, 0, 6) };
		head.Children.Add(new TextBlock { Text = p.ByYou ? "You" : p.Name, FontWeight = FontWeights.SemiBold, FontSize = 15, Foreground = Ui.Brush("Text.Primary") });
		if (with.Length > 0)
		{
			head.Children.Add(new TextBlock { Text = (p.ByYou ? "  for " : "  with ") + with, FontSize = 14, Foreground = Ui.Brush("Text.Secondary") });
		}
		head.Children.Add(new TextBlock { Text = "  ·  " + p.At.ToLocalTime().ToString("MMM d, h:mm tt") + (p.Place.Length > 0 ? " · " + p.Place : ""), FontSize = 13, Foreground = Ui.Brush("Text.Tertiary"), VerticalAlignment = VerticalAlignment.Center });
		int fresh = p.Comments.Count((PhotoComment c) => c.By != Feed.You && !c.Seen) + (!p.ByYou && !p.Seen ? 1 : 0);
		if (fresh > 0)
		{
			head.Children.Add(new Border { Background = Ui.Brush("Accent"), CornerRadius = new CornerRadius(9), Padding = new Thickness(7, 0, 7, 1), Margin = new Thickness(10, 0, 0, 0), Child = new TextBlock { Text = "new", Foreground = Brushes.White, FontSize = 12, FontWeight = FontWeights.SemiBold } });
		}
		card.Children.Add(head);
		ImageSource? thumb = MediaThumb(p.Path, 900);
		card.Children.Add(new Border
		{
			CornerRadius = new CornerRadius(12),
			ClipToBounds = true,
			Background = Ui.Brush("Surface.2"),
			Height = 520,
			Child = thumb != null ? new Image { Source = thumb, Stretch = Stretch.UniformToFill } : Ui.Icon("", 28, "Text.Tertiary")
		});
		string reactions = string.Join("   ", p.Reactions.Select((PhotoReaction r) => r.Emoji + " " + (r.By == Feed.You ? "You" : r.Name)));
		if (reactions.Length > 0)
		{
			card.Children.Add(new Emoji.Wpf.TextBlock { Text = reactions, Foreground = Ui.Brush("Text.Secondary"), Margin = new Thickness(2, 8, 0, 0), TextWrapping = TextWrapping.Wrap });
		}
		if (p.Caption.Length > 0)
		{
			card.Children.Add(new Emoji.Wpf.TextBlock { Text = p.Caption, Foreground = Ui.Brush("Text.Primary"), FontSize = 14.5, Margin = new Thickness(2, 6, 0, 0), TextWrapping = TextWrapping.Wrap });
		}
		foreach (PhotoComment c in p.Comments.OrderBy((PhotoComment c) => c.At).TakeLast(2))
		{
			card.Children.Add(new Emoji.Wpf.TextBlock { Text = (c.By == Feed.You ? "You" : c.Name) + ": " + c.Text.Truncate(160), Foreground = Ui.Brush("Text.Secondary"), FontSize = 13.5, Margin = new Thickness(2, 4, 0, 0), TextWrapping = TextWrapping.Wrap });
		}
		card.Children.Add(new TextBlock { Text = (p.Comments.Count > 2 ? "View all " + p.Comments.Count + " comments  ·  " : "") + "🔒 " + FeedWhoSees(p), FontSize = 12, Foreground = Ui.Brush("Text.Tertiary"), Margin = new Thickness(2, 6, 0, 0), TextWrapping = TextWrapping.Wrap });
		Button b = new Button { Style = Ui.Style("Btn.Ghost"), Content = card, Padding = new Thickness(8), Margin = new Thickness(0, 0, 0, 22), MinHeight = 0, HorizontalContentAlignment = HorizontalAlignment.Stretch };
		Ui.SetRadius(b, new CornerRadius(12));
		string id = p.Id;
		b.Click += delegate { OpenFeedPost(id); };
		return b;
	}

	private void OpenFeedPost(string id)
	{
		new FeedPostWindow(FeedShelf, id, UserNameForCompanions(), FeedWhoSees) { Owner = this }.ShowDialog();
		RefreshMediaIfShowing();
	}

	/// <summary>Post one of your photos to the feed, for the companions you pick. True if posted.</summary>
	private bool PostPhoto()
	{
		OpenFileDialog pick = new OpenFileDialog { Title = "Pick a photo to post", Filter = "Pictures|*.png;*.jpg;*.jpeg;*.webp;*.bmp" };
		if (pick.ShowDialog(this) != true)
		{
			return false;
		}
		string source = pick.FileName;
		AquilaWindow dialog = new AquilaWindow { Title = "Aquila · Post a photo", Width = 520, Height = 620, MinHeight = 420, WindowStartupLocation = WindowStartupLocation.CenterOwner, Owner = this, CloseOnEscape = true };
		StackPanel body = new StackPanel();
		ImageSource? preview = MediaThumb(source, 480);
		if (preview != null)
		{
			body.Children.Add(new Border { CornerRadius = new CornerRadius(10), ClipToBounds = true, Height = 220, Child = new Image { Source = preview, Stretch = Stretch.UniformToFill } });
		}
		TextBox caption = new TextBox { TextWrapping = TextWrapping.Wrap, MaxLength = Feed.MaxCaptionChars * 3 };
		Ui.SetPlaceholder(caption, "Optional: a caption");
		body.Children.Add(Ui.Field("Caption", caption));
		WrapPanel who = new WrapPanel();
		foreach ((string id, string n) in CompanionNames())
		{
			who.Children.Add(new CheckBox { Content = n, Tag = id, Margin = new Thickness(0, 0, 16, 8) });
		}
		body.Children.Add(Ui.Field("Who it's for", who, "Only the companions you tick see it, and they're tagged in it. Nobody else ever sees it or what's said under it."));
		TextBlock status = new TextBlock { TextWrapping = TextWrapping.Wrap, Foreground = Ui.Brush("Danger") };
		bool posted = false;
		Button go = Ui.Button("Post", "Btn.Primary", delegate
		{
			List<string> people = who.Children.OfType<CheckBox>().Where((CheckBox c) => c.IsChecked == true).Select((CheckBox c) => (string)c.Tag).ToList();
			if (people.Count == 0)
			{
				status.Text = "Tick who it's for.";
				return;
			}
			try
			{
				FeedStore shelf = FeedShelf;
				Directory.CreateDirectory(shelf.FilesFolder);
				string to = Path.Combine(shelf.FilesFolder, DateTime.Now.ToString("yyyyMMdd-HHmmss") + "-" + Guid.NewGuid().ToString("N")[..6] + Path.GetExtension(source).ToLowerInvariant());
				File.Copy(source, to);
				shelf.Save(new FeedPost { By = Feed.You, Name = UserNameForCompanions(), At = DateTimeOffset.Now, Path = to, Caption = caption.Text.Trim(), Tags = people, Seen = true });
			}
			catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is PersonaConfigException || ex is ArgumentException || ex is NotSupportedException)
			{
				status.Text = "It couldn't be posted: " + ex.Message;
				return;
			}
			posted = true;
			FeedChanged?.Invoke();
			dialog.Close();
		});
		Button cancel = Ui.Button("Cancel", "Btn.Secondary", delegate { dialog.Close(); });
		dialog.Content = Ui.DialogScaffold("Post a photo", "Only the companions you pick will see it.", body, status, cancel, go);
		dialog.ShowDialog();
		return posted;
	}
}
