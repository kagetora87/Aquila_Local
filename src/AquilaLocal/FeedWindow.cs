using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using AquilaLocal.Companion;
using AquilaLocal.Companion.Pictures;

namespace AquilaLocal;

/// <summary>One post on the feed: the photo, everyone's reactions, the comments (replies under what they answer), and yours.</summary>
public sealed class FeedPostWindow : AquilaWindow
{
	private readonly FeedStore store;

	private readonly string postId;

	private readonly string userName;

	private readonly Func<FeedPost, string> whoSees;

	private readonly StackPanel side = new StackPanel();

	private readonly TextBlock status = new TextBlock { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 8, 0, 0) };

	private string replyTo = "";

	public FeedPostWindow(FeedStore store, string postId, string userName, Func<FeedPost, string> whoSees)
	{
		this.store = store;
		this.postId = postId;
		this.userName = userName;
		this.whoSees = whoSees;
		Width = 1100;
		Height = 820;
		MinWidth = 760;
		MinHeight = 520;
		WindowStartupLocation = WindowStartupLocation.CenterOwner;
		CloseOnEscape = true;
		FeedPost? post = Find();
		Title = "Aquila · " + (post == null ? "Feed" : post.ByYou ? "Your photo" : post.Name + "'s photo");
		if (post == null)
		{
			Content = Ui.Text("This post isn't there any more.", "Type.Body");
			return;
		}
		// Opening it means you've seen it and what they said.
		if (!post.Seen || post.Comments.Any((PhotoComment c) => !c.Seen))
		{
			post.Seen = true;
			foreach (PhotoComment c in post.Comments)
			{
				c.Seen = true;
			}
			Save(post);
		}
		Grid layout = new Grid { Margin = new Thickness(20) };
		layout.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
		layout.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(400) });
		Image image = new Image { Source = AlbumWindow.Thumb(post.Path, 1400), Stretch = Stretch.Uniform, Cursor = System.Windows.Input.Cursors.Hand, ToolTip = "Open full size" };
		RenderOptions.SetBitmapScalingMode(image, BitmapScalingMode.HighQuality);
		string path = post.Path;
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

	private FeedPost? Find()
	{
		try
		{
			return store.Load(postId);
		}
		catch (PersonaConfigException)
		{
			return null;
		}
	}

	private void Build()
	{
		side.Children.Clear();
		FeedPost? post = Find();
		if (post == null)
		{
			side.Children.Add(Ui.Text("This post isn't there any more.", "Type.Body"));
			return;
		}
		side.Children.Add(Ui.Text(post.ByYou ? "Your photo" : post.Name, "Type.Title"));
		TextBlock when = Ui.Text(post.At.ToLocalTime().ToString("dddd, MMMM d 'at' h:mm tt") + (post.Place.Length > 0 ? " · " + post.Place : ""), "Type.Small");
		when.Margin = new Thickness(0, 4, 0, 6);
		side.Children.Add(when);
		if (post.Caption.Length > 0)
		{
			side.Children.Add(new Emoji.Wpf.TextBlock { Text = post.Caption, TextWrapping = TextWrapping.Wrap, Foreground = Ui.Brush("Text.Primary"), FontSize = 15, Margin = new Thickness(0, 4, 0, 4) });
		}
		TextBlock who = Ui.Text("🔒 " + whoSees(post), "Type.Small");
		who.TextWrapping = TextWrapping.Wrap;
		side.Children.Add(who);

		side.Children.Add(Ui.Section("Reactions", 14));
		List<PhotoReaction> others = post.Reactions.Where((PhotoReaction r) => r.By != Feed.You).ToList();
		if (others.Count > 0)
		{
			side.Children.Add(new Emoji.Wpf.TextBlock { Text = string.Join("   ", others.Select((PhotoReaction r) => r.Emoji + " " + r.Name)), TextWrapping = TextWrapping.Wrap, Foreground = Ui.Brush("Text.Primary") });
		}
		string mine = post.Reactions.FirstOrDefault((PhotoReaction r) => r.By == Feed.You)?.Emoji ?? "";
		WrapPanel quick = new WrapPanel { Margin = new Thickness(0, 6, 0, 0) };
		foreach (string emoji in Albums.QuickEmoji)
		{
			string e = emoji;
			Button b = new Button { Content = new Emoji.Wpf.TextBlock { Text = e, FontSize = 18 }, Style = Ui.Style(e == mine ? "Btn.Primary" : "Btn.Ghost"), Padding = new Thickness(6, 2, 6, 2), MinHeight = 0, Margin = new Thickness(0, 0, 4, 4), ToolTip = e == mine ? "Your reaction (click to take it back)" : "React" };
			b.Click += delegate
			{
				Edit(delegate(FeedPost p)
				{
					bool same = p.Reactions.Any((PhotoReaction r) => r.By == Feed.You && r.Emoji == e);
					p.Reactions.RemoveAll((PhotoReaction r) => r.By == Feed.You);
					if (!same)
					{
						p.Reactions.Add(new PhotoReaction { By = Feed.You, Name = userName, Emoji = e, At = DateTimeOffset.Now });
					}
				});
				Build();
			};
			quick.Children.Add(b);
		}
		side.Children.Add(quick);

		side.Children.Add(Ui.Section("Comments", 14));
		if (post.Comments.Count == 0)
		{
			side.Children.Add(Ui.Text(post.ByYou ? "No comments yet. Whoever you posted it for may answer when they scroll their feed." : "No comments yet.", "Type.Small"));
		}
		foreach (PhotoComment c in Ordered(post.Comments))
		{
			side.Children.Add(CommentRow(c, post));
		}
		TextBlock replying = Ui.Text(replyTo.Length > 0 ? "Replying to " + (post.Comments.FirstOrDefault((PhotoComment c) => c.Id == replyTo)?.Name ?? "") : "", "Type.Small");
		replying.Margin = new Thickness(0, 10, 0, 0);
		side.Children.Add(replying);
		TextBox write = new TextBox { TextWrapping = TextWrapping.Wrap, AcceptsReturn = true, Height = 64, VerticalContentAlignment = VerticalAlignment.Top, MaxLength = Albums.MaxCommentChars * 2, Margin = new Thickness(0, 4, 0, 0) };
		Ui.SetPlaceholder(write, "Add a comment");
		side.Children.Add(write);
		Button postIt = Ui.Button("Post", "Btn.Primary", delegate
		{
			string text = write.Text.Trim();
			if (text.Length == 0)
			{
				return;
			}
			string to = replyTo;
			Edit((FeedPost p) => p.Comments.Add(new PhotoComment { By = Feed.You, Name = userName, Text = text, At = DateTimeOffset.Now, Seen = true, ReplyTo = p.Comments.Any((PhotoComment c) => c.Id == to) ? to : "" }));
			replyTo = "";
			Build();
		});
		postIt.HorizontalAlignment = HorizontalAlignment.Left;
		postIt.Margin = new Thickness(0, 6, 0, 0);
		side.Children.Add(postIt);
		if (!post.ByYou)
		{
			TextBlock between = Ui.Text("What you say or react here is only seen by " + (post.WithYou ? "the people who can see this photo" : post.Name) + ".", "Type.Small");
			between.TextWrapping = TextWrapping.Wrap;
			between.Margin = new Thickness(0, 10, 0, 0);
			side.Children.Add(between);
		}
		if (post.ByYou)
		{
			Button remove = Ui.Button("Delete this post", "Btn.Ghost", delegate
			{
				if (!AquilaDialog.Confirm(this, "Delete this post?", "It's removed from the feed for everyone, with its reactions and comments.", "Delete", "Keep it"))
				{
					return;
				}
				try
				{
					store.Delete(postId);
				}
				catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is PersonaConfigException)
				{
					Say(ex.Message, bad: true);
					return;
				}
				Close();
			});
			remove.HorizontalAlignment = HorizontalAlignment.Left;
			remove.Margin = new Thickness(0, 16, 0, 0);
			side.Children.Add(remove);
		}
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

	private UIElement CommentRow(PhotoComment c, FeedPost post)
	{
		bool reply = c.ReplyTo.Length > 0 && post.Comments.Any((PhotoComment p) => p.Id == c.ReplyTo);
		StackPanel row = new StackPanel { Margin = new Thickness(reply ? 22 : 0, 6, 0, 2) };
		row.Children.Add(new TextBlock { Text = (c.By == Feed.You ? "You" : c.Name) + "  ·  " + c.At.ToLocalTime().ToString("MMM d, h:mm tt"), FontWeight = FontWeights.SemiBold, FontSize = 13, Foreground = Ui.Brush(c.By == Feed.You ? "Text.Secondary" : "Accent") });
		row.Children.Add(new Emoji.Wpf.TextBlock { Text = c.Text, TextWrapping = TextWrapping.Wrap, Foreground = Ui.Brush("Text.Primary"), FontSize = 14 });
		Button act = c.By == Feed.You
			? Ui.Button("Delete", "Btn.Ghost", delegate
			{
				Edit((FeedPost p) => p.Comments.RemoveAll((PhotoComment x) => x.Id == c.Id));
				Build();
			})
			: Ui.Button("Reply", "Btn.Ghost", delegate
			{
				replyTo = c.Id;
				Build();
			});
		act.Padding = new Thickness(4, 0, 4, 0);
		act.MinHeight = 0;
		act.HorizontalAlignment = HorizontalAlignment.Left;
		row.Children.Add(act);
		return row;
	}

	private void Edit(Action<FeedPost> change)
	{
		FeedPost? post = Find();
		if (post == null)
		{
			return;
		}
		change(post);
		Save(post);
	}

	private void Save(FeedPost post)
	{
		try
		{
			store.Save(post);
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
