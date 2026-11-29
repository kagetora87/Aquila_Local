using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using AquilaLocal.Companion;
using AquilaLocal.Companion.Group;

namespace AquilaLocal;

/// <summary>
/// Invite another companion into a chat: who, what they know, what only the narrator knows, whether they speak
/// as soon as they arrive, and how they feel about everyone already here. Also edits a guest who's already in.
/// </summary>
public sealed class InviteWindow : AquilaWindow
{
	/// <summary>Someone already in the chat (or you) that the guest has a relationship with.</summary>
	public sealed record Party(string Id, string Name, ImageSource? Picture);

	private sealed class Tie
	{
		public Party Other = null!;
		public Slider Mine = null!;
		public Slider Theirs = null!;
		public TextBox Label = null!;
		public TextBlock Score = null!;
		public TextBlock Caption = null!;
	}

	private readonly CompanionHost host;

	private readonly RelationshipBook book;

	private readonly IReadOnlyList<Party> parties;

	private readonly ChatGuest? editing;

	private readonly ComboBox who = new ComboBox { MinWidth = 260 };

	private readonly Ellipse face = new Ellipse { Width = 96, Height = 96, Fill = Ui.Brush("Accent.Subtle"), Stroke = Ui.Brush("Stroke.Default"), StrokeThickness = 1 };

	private readonly TextBox knows = Box(90);

	private readonly TextBox narrator = Box(90);

	private readonly RadioButton speakNow = new RadioButton { Content = "Speaks as soon as they arrive", GroupName = "arrival", Margin = new Thickness(0, 0, 0, 6) };

	private readonly RadioButton waitToBeSpoken = new RadioButton { Content = "Appears, and waits until someone talks to them", GroupName = "arrival", IsChecked = true };

	private readonly ComboBox presence = new ComboBox { MinWidth = 260, HorizontalAlignment = HorizontalAlignment.Left };

	private readonly StackPanel tiesPanel = new StackPanel();

	private readonly List<Tie> ties = new List<Tie>();

	private readonly TextBlock status = new TextBlock { TextWrapping = TextWrapping.Wrap };

	private readonly TextBlock knowsLabel = Ui.Text("", "Type.BodyStrong");

	private readonly TextBlock narratorLabel = Ui.Text("", "Type.BodyStrong");

	/// <summary>The guest, once Invite (or Save) is pressed.</summary>
	public ChatGuest? Result { get; private set; }

	private string GuestName => editing?.Name ?? ((who.SelectedItem as ComboBoxItem)?.Content as string) ?? "them";

	private string GuestId => editing?.PersonaId ?? ((who.SelectedItem as ComboBoxItem)?.Tag as string) ?? "";

	public InviteWindow(CompanionHost host, RelationshipBook book, IReadOnlyList<(string Id, string Name)> invitable, IReadOnlyList<Party> parties, ChatGuest? editing)
	{
		this.host = host;
		this.book = book;
		this.parties = parties;
		this.editing = editing;
		base.Title = editing == null ? "Aquila · Invite someone" : "Aquila · " + editing.Name;
		base.Width = 720;
		base.Height = 860;
		base.MinWidth = 560;
		base.MinHeight = 500;
		base.WindowStartupLocation = WindowStartupLocation.CenterOwner;
		CloseOnEscape = true;
		StackPanel body = new StackPanel();
		// Who, with their picture beside the list.
		DockPanel top = new DockPanel();
		DockPanel.SetDock(face, Dock.Left);
		face.Margin = new Thickness(0, 0, 18, 0);
		top.Children.Add(face);
		StackPanel pick = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
		if (editing == null)
		{
			foreach ((string id, string name) in invitable)
			{
				who.Items.Add(new ComboBoxItem { Content = name, Tag = id });
			}
			pick.Children.Add(Ui.Field("Who", who, invitable.Count == 0 ? "Everyone you could invite is already here (or not set up yet)." : "", 0));
			who.SelectionChanged += delegate { Picked(); };
		}
		else
		{
			TextBlock name = Ui.Text(editing.Name, "Type.Subtitle");
			pick.Children.Add(name);
			pick.Children.Add(Ui.Text("Already here. Change what they know or how they feel about everyone.", "Type.Small"));
		}
		top.Children.Add(pick);
		body.Children.Add(top);
		knowsLabel.Margin = new Thickness(0, 18, 0, 6);
		body.Children.Add(knowsLabel);
		body.Children.Add(knows);
		body.Children.Add(Ui.Text("Why they're here, what they've been told, what they know about the others. Everyone here knows this too.", "Type.Small"));
		narratorLabel.Margin = new Thickness(0, 18, 0, 6);
		body.Children.Add(narratorLabel);
		body.Children.Add(narrator);
		body.Children.Add(Ui.Text("Secrets and story direction. It shapes what happens, but they're never told it.", "Type.Small"));
		foreach ((string key, string label) in Presences.All)
		{
			presence.Items.Add(new ComboBoxItem { Content = label, Tag = key });
		}
		string have = Presences.Normalize(editing?.Presence);
		presence.SelectedItem = presence.Items.OfType<ComboBoxItem>().First((ComboBoxItem i) => (string)i.Tag == have);
		body.Children.Add(Ui.Field("How they're here", presence, "On the phone or texting, they can't see anyone or be seen, and they're left out of pictures of the room. \"Work it out from the story\" lets them go by what they know and what's been said.", 18));
		if (editing == null)
		{
			body.Children.Add(Ui.Section("When they arrive", 18));
			body.Children.Add(speakNow);
			body.Children.Add(waitToBeSpoken);
		}
		body.Children.Add(Ui.Section("Relationships with everyone here", 22));
		body.Children.Add(Ui.Text("From −10 (can't stand them) to +10 (adores them). Feelings can be one-sided, so each way has its own slider.", "Type.Small"));
		body.Children.Add(tiesPanel);
		Button cancel = Ui.Button("Cancel", "Btn.Secondary", delegate { Close(); });
		Button ok = Ui.Button(editing == null ? "Invite" : "Save", "Btn.Primary", delegate { Done(); });
		base.Content = Ui.DialogScaffold(editing == null ? "Invite someone" : editing.Name, editing == null ? "Bring another companion into this chat. They keep their own personality and memories." : "Change what they know, or how everyone feels about each other.", new ScrollViewer { Content = body, VerticalScrollBarVisibility = ScrollBarVisibility.Auto }, status, cancel, ok);
		if (editing != null)
		{
			knows.Text = editing.Knows;
			narrator.Text = editing.NarratorNotes;
			Picked();
		}
		else if (who.Items.Count > 0)
		{
			who.SelectedIndex = 0;
		}
		else
		{
			ok.IsEnabled = false;
		}
	}

	private static TextBox Box(double height) => new TextBox
	{
		AcceptsReturn = true,
		TextWrapping = TextWrapping.Wrap,
		Height = height,
		VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
		VerticalContentAlignment = VerticalAlignment.Top
	};

	private void Picked()
	{
		string id = GuestId;
		string name = GuestName;
		knowsLabel.Text = "What " + name + " knows";
		narratorLabel.Text = "What only the narrator knows (" + name + " doesn't)";
		ImageSource? picture = null;
		try
		{
			picture = id.Length > 0 ? host.ProfilePicture(id) : null;
		}
		catch (Exception ex) when (ex is PersonaConfigException || ex is IOException || ex is UnauthorizedAccessException)
		{
		}
		face.Fill = picture != null ? new ImageBrush(picture) { Stretch = Stretch.UniformToFill } : Ui.Brush("Accent.Subtle");
		BuildTies(id, name);
	}

	private void BuildTies(string guestId, string guestName)
	{
		tiesPanel.Children.Clear();
		ties.Clear();
		foreach (Party other in parties.Where((Party p) => p.Id != guestId))
		{
			bool you = other.Id == RelationshipBook.UserId;
			Tie tie = new Tie { Other = other };
			Grid row = new Grid { Margin = new Thickness(0, 16, 0, 0) };
			row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(110) });
			row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
			// The bubble: their picture, their name, and how the guest feels about them.
			StackPanel bubble = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center };
			bubble.Children.Add(Face(other));
			bubble.Children.Add(new TextBlock { Text = other.Name, FontSize = 13, Foreground = Ui.Brush("Text.Primary"), HorizontalAlignment = HorizontalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(0, 6, 0, 0) });
			tie.Score = new TextBlock { FontSize = 20, FontWeight = FontWeights.SemiBold, HorizontalAlignment = HorizontalAlignment.Center };
			bubble.Children.Add(tie.Score);
			tie.Caption = new TextBlock { FontSize = 11, Foreground = Ui.Brush("Text.Tertiary"), HorizontalAlignment = HorizontalAlignment.Center, TextAlignment = TextAlignment.Center, TextWrapping = TextWrapping.Wrap, MaxWidth = 104 };
			bubble.Children.Add(tie.Caption);
			row.Children.Add(bubble);
			StackPanel controls = new StackPanel();
			Grid.SetColumn(controls, 1);
			tie.Label = new TextBox { Text = book.LabelOf(guestId, other.Id) };
			Ui.SetPlaceholder(tie.Label, "friend, lover, rival, sister, coworker…");
			controls.Children.Add(Ui.Field("What they are to each other", tie.Label, "", 0));
			tie.Mine = Slider(book.ScoreOf(guestId, other.Id));
			controls.Children.Add(Ui.Field("How " + guestName + " feels about " + (you ? "you" : other.Name), Ui.SliderWithEnds(tie.Mine, "−10", "+10"), "", 10));
			tie.Theirs = Slider(book.ScoreOf(other.Id, guestId));
			controls.Children.Add(Ui.Field(you ? "How you feel about " + guestName : "How " + other.Name + " feels about " + guestName, Ui.SliderWithEnds(tie.Theirs, "−10", "+10"), "", 10));
			row.Children.Add(controls);
			tie.Mine.ValueChanged += delegate { ShowScore(tie); };
			tie.Label.TextChanged += delegate { ShowScore(tie); };
			ShowScore(tie);
			ties.Add(tie);
			tiesPanel.Children.Add(row);
		}
		if (ties.Count == 0)
		{
			tiesPanel.Children.Add(Ui.Text("Nobody else is here yet.", "Type.Small"));
		}
	}

	private static Slider Slider(int value) => new Slider
	{
		Minimum = RelationshipBook.Min,
		Maximum = RelationshipBook.Max,
		Value = value,
		TickFrequency = 1,
		IsSnapToTickEnabled = true,
		SmallChange = 1,
		LargeChange = 2
	};

	private static void ShowScore(Tie tie)
	{
		int score = (int)Math.Round(tie.Mine.Value);
		tie.Score.Text = score.ToString("+0;−0;0");
		tie.Score.Foreground = score > 0 ? Ui.Brush("Accent") : score < 0 ? Ui.Brush("Danger") : Ui.Brush("Text.Secondary");
		tie.Caption.Text = tie.Label.Text.Trim();
	}

	internal static UIElement Face(Party party, double size = 52)
	{
		if (party.Picture != null)
		{
			return new Ellipse { Width = size, Height = size, Fill = new ImageBrush(party.Picture) { Stretch = Stretch.UniformToFill }, HorizontalAlignment = HorizontalAlignment.Center };
		}
		return new Border
		{
			Width = size,
			Height = size,
			CornerRadius = new CornerRadius(size / 2),
			Background = Ui.Brush("Accent.Subtle"),
			HorizontalAlignment = HorizontalAlignment.Center,
			Child = new TextBlock { Text = party.Name.Length > 0 ? party.Name.Substring(0, 1).ToUpperInvariant() : "?", FontSize = size * 0.4, FontWeight = FontWeights.SemiBold, Foreground = Ui.Brush("Accent"), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center }
		};
	}

	/// <summary>Your About you picture, for the bubbles.</summary>
	internal static ImageSource? PictureOf(Attachment? picture)
	{
		if (picture == null || string.IsNullOrEmpty(picture.Base64))
		{
			return null;
		}
		try
		{
			BitmapImage image = new BitmapImage();
			image.BeginInit();
			image.CacheOption = BitmapCacheOption.OnLoad;
			image.DecodePixelWidth = 128;
			image.StreamSource = new MemoryStream(Convert.FromBase64String(picture.Base64));
			image.EndInit();
			image.Freeze();
			return image;
		}
		catch (Exception ex) when (ex is FormatException || ex is NotSupportedException || ex is IOException || ex is InvalidOperationException)
		{
			return null;
		}
	}

	private void Done()
	{
		string id = GuestId;
		if (id.Length == 0)
		{
			status.Text = "Pick who to invite first.";
			return;
		}
		DateTimeOffset now = DateTimeOffset.Now;
		try
		{
			foreach (Tie tie in ties)
			{
				int mine = (int)Math.Round(tie.Mine.Value);
				int theirs = (int)Math.Round(tie.Theirs.Value);
				string label = tie.Label.Text.Trim();
				bool touched = mine != 0 || theirs != 0 || label.Length > 0 || book.Known(id, tie.Other.Id);
				if (touched)
				{
					book.Set(id, tie.Other.Id, mine, label, now);
					book.Set(tie.Other.Id, id, theirs, label, now);
				}
			}
			book.Save();
		}
		catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
		{
			status.Text = "Couldn't save the relationships: " + ex.Message;
			return;
		}
		ChatGuest guest = editing ?? new ChatGuest
		{
			PersonaId = id,
			Name = GuestName,
			JoinedAt = now,
			SpeaksOnArrival = speakNow.IsChecked == true,
			Waiting = speakNow.IsChecked != true
		};
		guest.Presence = (presence.SelectedItem as ComboBoxItem)?.Tag as string ?? Presences.Story;
		guest.Knows = knows.Text.Trim();
		guest.NarratorNotes = narrator.Text.Trim();
		Result = guest;
		DialogResult = true;
	}
}
