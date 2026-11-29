using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using AquilaLocal.Companion;
using AquilaLocal.Companion.Group;

namespace AquilaLocal;

/// <summary>
/// One companion's relationships (with you and the other companions): what they are to each other and how each
/// feels, to change, add or remove; and what changed on its own (feelings that moved while they talked, story
/// changes they made), each with Undo.
/// </summary>
public sealed class RelationshipsWindow : AquilaWindow
{
	private sealed class Row
	{
		public InviteWindow.Party Other = null!;
		public Slider Mine = null!;
		public Slider Theirs = null!;
		public TextBox Label = null!;
		public TextBlock Score = null!;
		public bool Removed;
		public UIElement View = null!;
	}

	private readonly RelationshipBook book;

	private readonly ChangesBetween changes;

	private readonly string personaId;

	private readonly string name;

	private readonly IReadOnlyList<InviteWindow.Party> everyone;

	private readonly Action<StoryChange> undoStory;

	private readonly StackPanel rowsPanel = new StackPanel();

	private readonly StackPanel changesPanel = new StackPanel();

	private readonly ComboBox add = new ComboBox { MinWidth = 220 };

	private readonly List<Row> rows = new List<Row>();

	private readonly TextBlock status = new TextBlock { TextWrapping = TextWrapping.Wrap };

	public RelationshipsWindow(RelationshipBook book, ChangesBetween changes, string personaId, string name, IReadOnlyList<InviteWindow.Party> everyone, Action<StoryChange> undoStory)
	{
		this.book = book;
		this.changes = changes;
		this.personaId = personaId;
		this.name = name;
		this.everyone = everyone.Where((InviteWindow.Party p) => p.Id != personaId).ToList();
		this.undoStory = undoStory;
		base.Title = "Aquila · " + name + "'s relationships";
		base.Width = 760;
		base.Height = 860;
		base.MinWidth = 560;
		base.MinHeight = 480;
		base.WindowStartupLocation = WindowStartupLocation.CenterOwner;
		CloseOnEscape = true;
		StackPanel body = new StackPanel();
		body.Children.Add(Ui.Text("From −10 (can't stand them) to +10 (adores them); each way has its own slider. Companions who know each other may call, text and meet up while you're away, and their feelings move a little as they do (a point a day at most, more only when something big happens).", "Type.Small"));
		body.Children.Add(rowsPanel);
		DockPanel adding = new DockPanel { Margin = new Thickness(0, 16, 0, 0) };
		Button addButton = Ui.Button("Add", "Btn.Secondary", delegate { AddPicked(); });
		addButton.Margin = new Thickness(8, 0, 0, 0);
		DockPanel.SetDock(addButton, Dock.Right);
		adding.Children.Add(addButton);
		adding.Children.Add(add);
		body.Children.Add(Ui.Field("Add someone " + name + " knows", adding, "", 0));
		body.Children.Add(Ui.Section("What changed on its own", 26));
		body.Children.Add(Ui.Text("Feelings that moved and decisions they made while you were away. Undo puts it back as it was.", "Type.Small"));
		body.Children.Add(changesPanel);
		Button close = Ui.Button("Cancel", "Btn.Secondary", delegate { Close(); });
		Button save = Ui.Button("Save", "Btn.Primary", delegate { Save(); });
		base.Content = Ui.DialogScaffold(name + "'s relationships", "Who " + name + " knows, what they are to each other, and how they feel.", new ScrollViewer { Content = body, VerticalScrollBarVisibility = ScrollBarVisibility.Auto }, status, close, save);
		foreach (InviteWindow.Party p in this.everyone)
		{
			if (book.Known(personaId, p.Id))
			{
				AddRow(p);
			}
		}
		RefreshAdd();
		ShowChanges();
		foreach (StoryChange s in changes.Story.Where((StoryChange s) => s.PersonaIds.Contains(personaId)))
		{
			s.Seen = true;
		}
		try
		{
			changes.Save();
		}
		catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
		{
		}
	}

	private void RefreshAdd()
	{
		add.Items.Clear();
		foreach (InviteWindow.Party p in everyone.Where((InviteWindow.Party p) => rows.All((Row r) => r.Other.Id != p.Id || r.Removed)))
		{
			add.Items.Add(new ComboBoxItem { Content = p.Name, Tag = p });
		}
		add.IsEnabled = add.Items.Count > 0;
		if (add.Items.Count > 0)
		{
			add.SelectedIndex = 0;
		}
		if (rows.All((Row r) => r.Removed))
		{
			status.Text = name + " doesn't know anyone yet.";
		}
		else
		{
			status.Text = "";
		}
	}

	private void AddPicked()
	{
		if ((add.SelectedItem as ComboBoxItem)?.Tag is InviteWindow.Party p)
		{
			Row? removed = rows.FirstOrDefault((Row r) => r.Other.Id == p.Id && r.Removed);
			if (removed != null)
			{
				removed.Removed = false;
				removed.View.Visibility = Visibility.Visible;
			}
			else
			{
				AddRow(p);
			}
			RefreshAdd();
		}
	}

	private void AddRow(InviteWindow.Party other)
	{
		bool you = other.Id == RelationshipBook.UserId;
		Row row = new Row { Other = other };
		Grid grid = new Grid { Margin = new Thickness(0, 16, 0, 0) };
		grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(110) });
		grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
		StackPanel bubble = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center };
		bubble.Children.Add(InviteWindow.Face(other));
		bubble.Children.Add(new TextBlock { Text = other.Name, FontSize = 13, Foreground = Ui.Brush("Text.Primary"), HorizontalAlignment = HorizontalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(0, 6, 0, 0) });
		row.Score = new TextBlock { FontSize = 20, FontWeight = FontWeights.SemiBold, HorizontalAlignment = HorizontalAlignment.Center };
		bubble.Children.Add(row.Score);
		Button remove = Ui.Button("Remove", "Btn.Ghost", delegate
		{
			row.Removed = true;
			row.View.Visibility = Visibility.Collapsed;
			RefreshAdd();
		});
		remove.Margin = new Thickness(0, 4, 0, 0);
		remove.ToolTip = name + " and " + (you ? "you" : other.Name) + " won't know each other any more (saved when you press Save)";
		bubble.Children.Add(remove);
		grid.Children.Add(bubble);
		StackPanel controls = new StackPanel();
		Grid.SetColumn(controls, 1);
		row.Label = new TextBox { Text = book.LabelOf(personaId, other.Id) };
		Ui.SetPlaceholder(row.Label, "friend, lover, rival, sister, coworker…");
		controls.Children.Add(Ui.Field("What they are to each other", row.Label, "", 0));
		row.Mine = Slider(book.ScoreOf(personaId, other.Id));
		controls.Children.Add(Ui.Field("How " + name + " feels about " + (you ? "you" : other.Name), Ui.SliderWithEnds(row.Mine, "−10", "+10"), "", 10));
		row.Theirs = Slider(book.ScoreOf(other.Id, personaId));
		controls.Children.Add(Ui.Field(you ? "How you feel about " + name : "How " + other.Name + " feels about " + name, Ui.SliderWithEnds(row.Theirs, "−10", "+10"), "", 10));
		grid.Children.Add(controls);
		row.View = grid;
		row.Mine.ValueChanged += delegate { ShowScore(row); };
		ShowScore(row);
		rows.Add(row);
		rowsPanel.Children.Add(grid);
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

	private static void ShowScore(Row row)
	{
		int score = (int)Math.Round(row.Mine.Value);
		row.Score.Text = score.ToString("+0;−0;0");
		row.Score.Foreground = score > 0 ? Ui.Brush("Accent") : score < 0 ? Ui.Brush("Danger") : Ui.Brush("Text.Secondary");
	}

	private void ShowChanges()
	{
		changesPanel.Children.Clear();
		List<(DateTimeOffset At, UIElement View)> items = new List<(DateTimeOffset, UIElement)>();
		foreach (RelationshipChange c in changes.Feelings.Where((RelationshipChange c) => c.From == personaId || c.To == personaId))
		{
			string text = c.FromName + " about " + c.ToName + ": " + c.Old.ToString("+0;−0;0") + " → " + c.New.ToString("+0;−0;0")
				+ (c.NewLabel != c.OldLabel && c.NewLabel.Length > 0 ? ", now " + c.NewLabel : "")
				+ (c.Why.Length > 0 ? " (" + c.Why + ")" : "");
			items.Add((c.At, Item(c.At, text, c.Source, c.Undone, delegate { UndoFeeling(c); })));
		}
		foreach (StoryChange s in changes.Story.Where((StoryChange s) => s.PersonaIds.Contains(personaId)))
		{
			items.Add((s.At, Item(s.At, string.Join(" and ", s.Names) + ": " + s.Text, "a change to their story", s.Undone, delegate
			{
				undoStory(s);
				ShowChanges();
			})));
		}
		foreach ((DateTimeOffset _, UIElement view) in items.OrderByDescending(((DateTimeOffset At, UIElement View) i) => i.At).Take(40))
		{
			changesPanel.Children.Add(view);
		}
		if (changesPanel.Children.Count == 0)
		{
			changesPanel.Children.Add(Ui.Text("Nothing yet.", "Type.Small"));
		}
	}

	private static UIElement Item(DateTimeOffset at, string text, string source, bool undone, Action undo)
	{
		DockPanel row = new DockPanel { Margin = new Thickness(0, 10, 0, 0) };
		Button button = Ui.Button(undone ? "Undone" : "Undo", "Btn.Ghost", delegate { undo(); });
		button.IsEnabled = !undone;
		button.VerticalAlignment = VerticalAlignment.Top;
		DockPanel.SetDock(button, Dock.Right);
		row.Children.Add(button);
		StackPanel words = new StackPanel();
		TextBlock main = Ui.Text(text, "Type.Body");
		main.TextWrapping = TextWrapping.Wrap;
		if (undone)
		{
			main.TextDecorations = TextDecorations.Strikethrough;
		}
		words.Children.Add(main);
		words.Children.Add(Ui.Text(at.ToLocalTime().ToString("ddd MMM d, h:mm tt", CultureInfo.InvariantCulture) + (source.Length > 0 ? " · " + source : ""), "Type.Small"));
		row.Children.Add(words);
		return row;
	}

	private void UndoFeeling(RelationshipChange c)
	{
		try
		{
			book.Reload();
			book.Set(c.From, c.To, c.Old, c.OldLabel, DateTimeOffset.Now);
			book.Save();
			c.Undone = true;
			changes.Save();
		}
		catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is PersonaConfigException)
		{
			status.Text = "Couldn't undo it: " + ex.Message;
			return;
		}
		// The sliders show what's saved now.
		foreach (Row row in rows.Where((Row r) => r.Other.Id == c.From || r.Other.Id == c.To))
		{
			row.Mine.Value = book.ScoreOf(personaId, row.Other.Id);
			row.Theirs.Value = book.ScoreOf(row.Other.Id, personaId);
			row.Label.Text = book.LabelOf(personaId, row.Other.Id);
		}
		ShowChanges();
	}

	private void Save()
	{
		DateTimeOffset now = DateTimeOffset.Now;
		try
		{
			book.Reload();
			foreach (Row row in rows)
			{
				if (row.Removed)
				{
					book.Remove(personaId, row.Other.Id);
					continue;
				}
				string label = row.Label.Text.Trim();
				book.Set(personaId, row.Other.Id, (int)Math.Round(row.Mine.Value), label, now);
				book.Set(row.Other.Id, personaId, (int)Math.Round(row.Theirs.Value), label, now);
			}
			book.Save();
		}
		catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is PersonaConfigException)
		{
			status.Text = "Couldn't save: " + ex.Message;
			return;
		}
		DialogResult = true;
	}
}
