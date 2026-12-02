using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using AquilaLocal.Companion;
using AquilaLocal.Companion.Living;

namespace AquilaLocal;

/// <summary>
/// "Her life": what she's going after and how far she's got, what she did on her own days (by day, with how it went,
/// what changed and any picture), her interests, the people and places in her life, and the changes that applied
/// by themselves, each with an undo. Opening it marks the changes as seen.
/// </summary>
public sealed class LifeWindow : AquilaWindow
{
	private readonly LifeStore store;

	private readonly WorkStore works;

	private readonly string personaId;

	private readonly string name;

	private readonly string gender;

	private readonly Action<long> withdrawMemory;

	private readonly StackPanel body = new StackPanel();

	private readonly TextBlock status = new TextBlock { TextWrapping = TextWrapping.Wrap };

	private readonly ComboBox dayPick = new ComboBox { Width = 220, HorizontalAlignment = HorizontalAlignment.Left };

	private readonly HashSet<string> unseen;

	private string W(string text) => Genders.Words(text, gender);

	public LifeWindow(LifeStore store, WorkStore works, string personaId, string name, string gender, Action<long> withdrawMemory)
	{
		this.store = store;
		this.works = works;
		this.personaId = personaId;
		this.name = name;
		this.gender = gender;
		this.withdrawMemory = withdrawMemory;
		base.Title = "Aquila · " + name + "'s life";
		base.Width = 820;
		base.Height = 860;
		base.MinWidth = 560;
		base.MinHeight = 420;
		base.WindowStartupLocation = WindowStartupLocation.CenterOwner;
		CloseOnEscape = true;
		LifeBook book = store.Load(personaId);
		unseen = book.Changes.Where((LifeChange c) => !c.Seen).Select((LifeChange c) => c.Id).ToHashSet();
		if (unseen.Count > 0)
		{
			foreach (LifeChange c in book.Changes)
			{
				c.Seen = true;
			}
			store.Save(personaId, book);
		}
		Button close = Ui.Button("Close", "Btn.Primary", delegate { Close(); });
		base.Content = Ui.DialogScaffold(name + "'s life", W("While you're away, " + name + " goes after what {s} wants and it really happens: some days go well, some don't. What changed is already in place. Undo anything that doesn't feel like {o}."), body, status, close);
		foreach (string d in store.Days(personaId))
		{
			dayPick.Items.Add(d);
		}
		dayPick.SelectedIndex = dayPick.Items.Count > 0 ? 0 : -1;
		dayPick.SelectionChanged += delegate { Build(); };
		Build();
	}

	private void Build()
	{
		body.Children.Clear();
		LifeBook book;
		try
		{
			book = store.Load(personaId);
		}
		catch (PersonaConfigException ex)
		{
			Say(ex.Message, bad: true);
			return;
		}

		body.Children.Add(Ui.Section(W("What {s}'s going after"), 0));
		List<Pursuit> active = book.ActivePursuits.ToList();
		if (active.Count == 0)
		{
			body.Children.Add(Ui.Text(W("Nothing yet. With Living mode on, " + name + " picks something {s} wants the first time {s} goes out."), "Type.Small"));
		}
		foreach (Pursuit p in active)
		{
			body.Children.Add(PursuitCard(p));
		}
		List<Pursuit> past = book.Pursuits.Where((Pursuit p) => p.Status is OwnDays.Done or OwnDays.Dropped or OwnDays.SetAside).Reverse().Take(8).ToList();
		if (past.Count > 0)
		{
			body.Children.Add(Ui.Text("Earlier: " + string.Join(" · ", past.Select((Pursuit p) => p.Title + " (" + (p.Status == OwnDays.Done ? "achieved" : p.Status == OwnDays.Dropped ? "gave up" : "set aside") + ")")), "Type.Small"));
		}

		List<Work> made;
		try
		{
			made = works.All(personaId).Where((Work w) => w.Current.Any()).ToList();
		}
		catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is PersonaConfigException)
		{
			made = new List<Work>();
			Say(ex.Message, bad: true);
		}
		body.Children.Add(Ui.Section(W("What {s}'s made")));
		if (made.Count == 0)
		{
			body.Children.Add(Ui.Text(W("Nothing yet. When what {s}'s going after produces something (writing, research, a theory, songs), each session adds the real thing here, building over time."), "Type.Small"));
		}
		foreach (Work w in made)
		{
			body.Children.Add(WorkCard(w));
		}

		body.Children.Add(Ui.Section("Days"));
		List<string> days = store.Days(personaId);
		if (days.Count == 0)
		{
			body.Children.Add(Ui.Text(W("No outings yet. They happen a few times a day while you're away, once Living mode is on."), "Type.Small"));
		}
		else
		{
			if (dayPick.Parent is Panel old)
			{
				old.Children.Remove(dayPick);
			}
			body.Children.Add(dayPick);
			foreach (Outing o in store.Read(personaId, dayPick.SelectedItem as string ?? days[0]))
			{
				body.Children.Add(OutingCard(o));
			}
		}

		body.Children.Add(Ui.Section("Interests"));
		List<Interest> interests = book.ActiveInterests.ToList();
		body.Children.Add(Ui.Text(interests.Count == 0 ? W("None picked up yet: they come from what {s} runs into.") : string.Join(" · ", interests.Select((Interest i) => i.Name + (i.From.Length > 0 ? " (from " + i.From + ")" : ""))), "Type.Body"));

		body.Children.Add(Ui.Section("People and places"));
		body.Children.Add(Ui.Text(book.People.Count == 0 ? "Nobody yet." : string.Join(" · ", book.People.OrderByDescending((LifePerson p) => p.LastSeen).Select((LifePerson p) => p.Name + " (" + p.Who + "; " + OwnDays.FeelingWords(p.Feeling) + ")")), "Type.Body"));
		if (book.Places.Count > 0)
		{
			TextBlock places = Ui.Text(string.Join(" · ", book.Places.OrderByDescending((LifePlace p) => p.Visits).Select((LifePlace p) => p.Name + (p.Visits > 1 ? " ×" + p.Visits : ""))), "Type.Small");
			places.Margin = new Thickness(0, 6, 0, 0);
			body.Children.Add(places);
		}

		body.Children.Add(Ui.Section("Changes that applied by themselves"));
		List<LifeChange> changes = book.Changes.AsEnumerable().Reverse().Take(40).ToList();
		if (changes.Count == 0)
		{
			body.Children.Add(Ui.Text("None yet.", "Type.Small"));
		}
		foreach (LifeChange c in changes)
		{
			body.Children.Add(ChangeRow(c));
		}
	}

	private UIElement PursuitCard(Pursuit p)
	{
		StackPanel panel = new StackPanel();
		panel.Children.Add(new TextBlock { Text = p.Title, FontWeight = FontWeights.SemiBold, Foreground = Ui.Brush("Text.Primary"), TextWrapping = TextWrapping.Wrap });
		if (p.Want.Length > 0)
		{
			TextBlock want = Ui.Text("“" + p.Want + "”", "Type.Small");
			want.FontStyle = FontStyles.Italic;
			panel.Children.Add(want);
		}
		ProgressBar bar = new ProgressBar { Minimum = 0, Maximum = 10, Value = p.Progress, Height = 6, Margin = new Thickness(0, 8, 0, 4) };
		panel.Children.Add(bar);
		panel.Children.Add(Ui.Text(p.Progress + " of 10" + (p.Drive.Length > 0 ? " · feeds " + p.Drive : "") + (p.From.Length > 0 ? " · from " + p.From : ""), "Type.Small"));
		foreach (string note in p.Notes.TakeLast(3))
		{
			TextBlock t = Ui.Text("• " + note, "Type.Small");
			t.Margin = new Thickness(0, 2, 0, 0);
			panel.Children.Add(t);
		}
		Border card = Ui.Card(panel, 12);
		card.Margin = new Thickness(0, 6, 0, 6);
		return card;
	}

	private UIElement WorkCard(Work w)
	{
		List<WorkPiece> current = w.Current.ToList();
		string head = w.Title + "  ·  " + (w.Kind.Length > 0 ? w.Kind + ", " : "") + current.Count + (current.Count == 1 ? " piece" : " pieces") + ", since " + w.Started.ToLocalTime().ToString("MMM d");
		StackPanel panel = new StackPanel();
		string text = w.Render();
		TextBox view = new TextBox
		{
			Text = text,
			IsReadOnly = true,
			TextWrapping = TextWrapping.Wrap,
			AcceptsReturn = true,
			MaxHeight = 420,
			VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
			VerticalContentAlignment = VerticalAlignment.Top
		};
		panel.Children.Add(view);
		List<WorkPiece> notes = w.Pieces.Where((WorkPiece p) => p.Note.Length > 0).TakeLast(5).ToList();
		foreach (WorkPiece p in notes)
		{
			TextBlock t = Ui.Text(p.At.ToLocalTime().ToString("MMM d") + ": " + p.Note + (p.Shared ? W(" ({s} showed you)") : ""), "Type.Small");
			t.Margin = new Thickness(0, 2, 0, 0);
			panel.Children.Add(t);
		}
		StackPanel buttons = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 10, 0, 0) };
		Button copy = Ui.Button("Copy", "Btn.Secondary", delegate
		{
			try
			{
				Clipboard.SetText(text);
				Say("Copied.", bad: false);
			}
			catch (System.Runtime.InteropServices.ExternalException ex)
			{
				Say(ex.Message, bad: true);
			}
		});
		copy.Margin = new Thickness(0, 0, 8, 0);
		Button save = Ui.Button("Save as…", "Btn.Secondary", delegate
		{
			Microsoft.Win32.SaveFileDialog dialog = new Microsoft.Win32.SaveFileDialog { Title = "Save " + w.Title, FileName = Safe(w.Title) + ".md", Filter = "Markdown|*.md|Text|*.txt" };
			if (dialog.ShowDialog(this) == true)
			{
				try
				{
					File.WriteAllText(dialog.FileName, text);
					Say("Saved to " + dialog.FileName + ".", bad: false);
				}
				catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
				{
					Say(ex.Message, bad: true);
				}
			}
		});
		buttons.Children.Add(copy);
		buttons.Children.Add(save);
		panel.Children.Add(buttons);
		Expander x = new Expander { Header = head, Style = Ui.Style("Expander.Card"), Margin = new Thickness(0, 6, 0, 6), Content = panel, IsExpanded = DateTimeOffset.Now - w.LastAt < TimeSpan.FromDays(2) };
		return x;
	}

	private static string Safe(string name)
	{
		string s = new string((name.Length > 0 ? name : "work").Select((char c) => Path.GetInvalidFileNameChars().Contains(c) ? '-' : c).ToArray()).Trim();
		return s.Length > 0 ? s : "work";
	}

	private UIElement OutingCard(Outing o)
	{
		StackPanel panel = new StackPanel();
		string head = o.At.ToLocalTime().ToString("h:mm tt") + (o.Night ? " (night)" : "") + (o.Place.Length > 0 ? " · " + o.Place : "") + " · " + Outcomes.Words(o.Outcome) + (o.Surprise ? ", with a surprise" : "");
		panel.Children.Add(new TextBlock { Text = head, FontWeight = FontWeights.SemiBold, Foreground = Ui.Brush("Text.Primary"), TextWrapping = TextWrapping.Wrap });
		if (o.PursuitTitle.Length > 0)
		{
			panel.Children.Add(Ui.Text("For: " + o.PursuitTitle, "Type.Small"));
		}
		TextBlock scene = Ui.Text(o.Scene, "Type.Body");
		scene.Margin = new Thickness(0, 8, 0, 0);
		panel.Children.Add(scene);
		if (o.Picture.Length > 0 && File.Exists(o.Picture))
		{
			try
			{
				BitmapImage bitmap = new BitmapImage();
				bitmap.BeginInit();
				bitmap.StreamSource = new MemoryStream(File.ReadAllBytes(o.Picture));
				bitmap.DecodePixelWidth = 640;
				bitmap.CacheOption = BitmapCacheOption.OnLoad;
				bitmap.EndInit();
				bitmap.Freeze();
				Image image = new Image { Source = bitmap, MaxHeight = 360, Stretch = Stretch.Uniform, HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 10, 0, 0), Cursor = System.Windows.Input.Cursors.Hand, ToolTip = "Open the picture" };
				string path = o.Picture;
				image.MouseLeftButtonUp += delegate
				{
					try
					{
						Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
					}
					catch (Exception ex) when (ex is System.ComponentModel.Win32Exception || ex is InvalidOperationException)
					{
						Say(ex.Message, bad: true);
					}
				};
				panel.Children.Add(image);
			}
			catch (Exception ex) when (ex is IOException || ex is NotSupportedException || ex is UnauthorizedAccessException)
			{
			}
		}
		if (o.Consequences.Count > 0)
		{
			TextBlock what = Ui.Text("What changed: " + string.Join("; ", o.Consequences), "Type.Small");
			what.Margin = new Thickness(0, 8, 0, 0);
			what.Foreground = Ui.Brush("Accent");
			panel.Children.Add(what);
		}
		if (o.MoodWord.Length > 0)
		{
			panel.Children.Add(Ui.Text(W("Left {o} feeling ") + o.MoodWord + (o.MoodWhy.Length > 0 ? " (" + o.MoodWhy + ")" : ""), "Type.Small"));
		}
		if (o.Lookups.Count > 0)
		{
			panel.Children.Add(Ui.Text("Looked up: " + string.Join("; ", o.Lookups.Select((JournalLookup l) => l.Title.Length > 0 ? l.Title : l.What)), "Type.Small"));
		}
		if (o.Message.Length > 0)
		{
			panel.Children.Add(Ui.Text(W("{S} messaged you about it."), "Type.Small"));
		}
		if (o.Note.Length > 0)
		{
			panel.Children.Add(Ui.Text(o.Note, "Type.Small"));
		}
		Border card = Ui.Card(panel, 12);
		card.Margin = new Thickness(0, 8, 0, 4);
		return card;
	}

	private UIElement ChangeRow(LifeChange c)
	{
		DockPanel row = new DockPanel { Margin = new Thickness(0, 4, 0, 4), LastChildFill = true };
		if (!c.Undone)
		{
			Button undo = Ui.Button("Undo", "Btn.Secondary", delegate { Undo(c); });
			undo.Margin = new Thickness(12, 0, 0, 0);
			undo.VerticalAlignment = VerticalAlignment.Top;
			DockPanel.SetDock(undo, Dock.Right);
			row.Children.Add(undo);
		}
		TextBlock text = Ui.Text(c.At.ToLocalTime().ToString("MMM d, h:mm tt") + "  " + c.Text + (c.Undone ? "  (you undid this)" : unseen.Contains(c.Id) ? "  · New" : ""), "Type.Body");
		if (c.Undone)
		{
			text.Foreground = Ui.Brush("Text.Tertiary");
		}
		row.Children.Add(text);
		return row;
	}

	private void Undo(LifeChange c)
	{
		try
		{
			LifeBook book = store.Load(personaId);
			if (OwnDays.Undo(book, c.Id, out long? memoryId))
			{
				store.Save(personaId, book);
				if (memoryId is long id)
				{
					withdrawMemory(id);
				}
				Say("Undone. " + name + " won't remember it as having happened.", bad: false);
			}
			Build();
		}
		catch (Exception ex) when (ex is PersonaConfigException || ex is IOException || ex is UnauthorizedAccessException)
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
