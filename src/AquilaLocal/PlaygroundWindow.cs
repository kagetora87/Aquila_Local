using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using AquilaLocal.Companion;
using AquilaLocal.Companion.Living;

namespace AquilaLocal;

/// <summary>
/// One thing in the Playground. Something you left: who it's for, how far each has got, every sitting (where they
/// read it, what they thought, the line that struck them, what it changed), what they took from it, and the text.
/// Something they left you: the piece itself to read, copy or save, and a way to talk with them about it.
/// </summary>
public sealed class PlaygroundWindow : AquilaWindow
{
	private const int MaxShownChars = 400_000;

	private readonly PlaygroundStore store;

	private readonly Drop drop;

	private readonly Action<string, string> talkWith;

	private readonly Action<string> open;

	private readonly Func<string, string> picturePath;

	private readonly StackPanel body = new StackPanel();

	private readonly TextBlock status = new TextBlock { TextWrapping = TextWrapping.Wrap };

	public PlaygroundWindow(PlaygroundStore store, Drop drop, Action<string, string> talkWith, Action<string> open, Func<string, string> picturePath)
	{
		this.picturePath = picturePath;
		this.store = store;
		this.drop = drop;
		this.talkWith = talkWith;
		this.open = open;
		base.Title = "Aquila · " + drop.Title;
		base.Width = 820;
		base.Height = 860;
		base.MinWidth = 560;
		base.MinHeight = 420;
		base.WindowStartupLocation = WindowStartupLocation.CenterOwner;
		CloseOnEscape = true;
		if (!drop.FromYou && !drop.Seen)
		{
			drop.Seen = true;
			try
			{
				store.Save(drop);
			}
			catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is PersonaConfigException)
			{
			}
		}
		List<Button> buttons = new List<Button>();
		Button remove = Ui.Button("Take it out…", "Btn.Ghost", delegate { Remove(); });
		remove.ToolTip = drop.FromYou ? "Take it out of the Playground. What they've read and thought stays theirs." : "Take it out of the Playground.";
		buttons.Add(remove);
		if (!drop.FromYou)
		{
			buttons.Add(Ui.Button("Talk with " + drop.FromName + " about it", "Btn.Secondary", delegate
			{
				Close();
				talkWith(drop.From, drop.FromName);
			}));
		}
		buttons.Add(Ui.Button("Close", "Btn.Primary", delegate { Close(); }));
		string about = drop.FromYou
			? "You left this " + drop.At.ToLocalTime().ToString("dddd, MMM d") + " for " + string.Join(", ", drop.Readers.Select((DropReader r) => r.Name)) + ". They read it in their own time, a sitting at a time."
			: drop.FromName + " left this for you " + drop.At.ToLocalTime().ToString("dddd, MMM d 'at' h:mm tt") + ".";
		base.Content = Ui.DialogScaffold(drop.Title, about, body, status, buttons.ToArray());
		Build();
	}

	private void Build()
	{
		body.Children.Clear();
		string text;
		try
		{
			text = drop.IsPictures ? "" : store.Text(drop.Id);
		}
		catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is PersonaConfigException)
		{
			text = "";
			Say(ex.Message, bad: true);
		}
		if (drop.Note.Length > 0)
		{
			TextBlock note = Ui.Text((drop.FromYou ? "Your note: “" : drop.FromName + "'s note: “") + drop.Note + "”", "Type.Body");
			note.FontStyle = FontStyles.Italic;
			note.TextWrapping = TextWrapping.Wrap;
			note.Margin = new Thickness(0, 0, 0, 8);
			body.Children.Add(note);
		}
		if (!drop.FromYou)
		{
			if (drop.ReplyTo.Length > 0)
			{
				Drop? source = null;
				try
				{
					source = store.Load(drop.ReplyTo);
				}
				catch (PersonaConfigException)
				{
				}
				if (source != null)
				{
					Button link = Ui.Button("Because of “" + source.Title + "”, which you gave " + drop.FromName, "Btn.Ghost", delegate
					{
						Close();
						open(source.Id);
					});
					link.HorizontalAlignment = HorizontalAlignment.Left;
					body.Children.Add(link);
				}
			}
			body.Children.Add(Reader(text, expanded: true));
			body.Children.Add(CopySave(text));
			return;
		}
		foreach (DropReader r in drop.Readers)
		{
			body.Children.Add(ReaderCard(r));
		}
		if (drop.IsPictures)
		{
			body.Children.Add(Ui.Section(drop.Folder.Length > 0 ? "The folder" : "The pictures"));
			if (drop.Folder.Length > 0)
			{
				body.Children.Add(Ui.Text(drop.Folder + " · " + Playground.Size(drop) + ". Add pictures there any time: they'll look at the new ones too.", "Type.Small"));
			}
			body.Children.Add(Pictures(drop.Folder.Length > 0 ? FolderKeys() : drop.Pictures));
			return;
		}
		body.Children.Add(Ui.Section("The text"));
		Expander x = new Expander { Header = "Show what you left (" + Playground.Size(drop) + ")", Style = Ui.Style("Expander.Card"), Margin = new Thickness(0, 6, 0, 6), Content = Reader(text, expanded: false) };
		body.Children.Add(x);
	}

	private List<string> FolderKeys()
	{
		HashSet<string> keys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
		foreach (DropReader r in drop.Readers)
		{
			keys.UnionWith(r.Seen);
		}
		try
		{
			foreach (string f in Directory.EnumerateFiles(drop.Folder, "*", new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true }).Where(Playground.IsPictureFile).Take(60))
			{
				keys.Add(Path.GetRelativePath(drop.Folder, f));
			}
		}
		catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is ArgumentException)
		{
		}
		return keys.OrderBy((string k) => k, StringComparer.OrdinalIgnoreCase).Take(60).ToList();
	}

	/// <summary>Thumbnails; click one to open it.</summary>
	private UIElement Pictures(IEnumerable<string> keys, int size = 120)
	{
		WrapPanel wrap = new WrapPanel { Margin = new Thickness(0, 6, 0, 0) };
		foreach (string key in keys.Take(60))
		{
			string path = picturePath(key);
			try
			{
				System.Windows.Media.Imaging.BitmapImage bitmap = new System.Windows.Media.Imaging.BitmapImage();
				bitmap.BeginInit();
				bitmap.StreamSource = new MemoryStream(File.ReadAllBytes(path));
				bitmap.DecodePixelWidth = size * 2;
				bitmap.CacheOption = System.Windows.Media.Imaging.BitmapCacheOption.OnLoad;
				bitmap.EndInit();
				bitmap.Freeze();
				Image image = new Image { Source = bitmap, Width = size, Height = size, Stretch = System.Windows.Media.Stretch.UniformToFill, Margin = new Thickness(0, 0, 8, 8), Cursor = System.Windows.Input.Cursors.Hand, ToolTip = Path.GetFileName(key) };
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
				wrap.Children.Add(image);
			}
			catch (Exception ex) when (ex is IOException || ex is NotSupportedException || ex is UnauthorizedAccessException || ex is ArgumentException || ex is FileFormatException || ex is InvalidOperationException)
			{
			}
		}
		return wrap;
	}

	private UIElement ReaderCard(DropReader r)
	{
		StackPanel panel = new StackPanel();
		string state = r.Status switch
		{
			ReadStates.Waiting => "Hasn't started it yet.",
			ReadStates.Reading when drop.IsPictures => "Looking at them: " + r.Seen.Count + " of " + drop.Chars + " so far.",
			ReadStates.Finished when drop.Folder.Length > 0 => "Has seen everything in the folder so far.",
			ReadStates.Reading => "Reading it: " + r.Percent(drop.Chars) + "% so far, in " + r.Sessions.Count + (r.Sessions.Count == 1 ? " sitting." : " sittings."),
			ReadStates.Finished => "Finished it " + (r.FinishedAt?.ToLocalTime().ToString("dddd, MMM d") ?? "") + ", in " + r.Sessions.Count + (r.Sessions.Count == 1 ? " sitting." : " sittings."),
			ReadStates.SetAside => "Put it down at " + r.Percent(drop.Chars) + "%.",
			_ => r.Status
		};
		panel.Children.Add(new ProgressBar { Minimum = 0, Maximum = 100, Value = r.Percent(drop.Chars), Height = 6, Margin = new Thickness(0, 0, 0, 6) });
		panel.Children.Add(Ui.Text(state, "Type.Small"));
		if (r.Takeaway.Length > 0 && r.Status is ReadStates.Finished or ReadStates.SetAside)
		{
			TextBlock take = Ui.Text((r.Status == ReadStates.Finished ? "What they took from it: " : "Why they put it down: ") + r.Takeaway, "Type.Body");
			take.TextWrapping = TextWrapping.Wrap;
			take.Foreground = Ui.Brush("Accent");
			take.Margin = new Thickness(0, 8, 0, 0);
			panel.Children.Add(take);
		}
		if (r.LeftDropId.Length > 0)
		{
			Button left = Ui.Button("Open what " + r.Name + " left you because of it", "Btn.Secondary", delegate
			{
				Close();
				open(r.LeftDropId);
			});
			left.HorizontalAlignment = HorizontalAlignment.Left;
			left.Margin = new Thickness(0, 8, 0, 0);
			panel.Children.Add(left);
		}
		foreach (ReadingSession s in r.Sessions.AsEnumerable().Reverse())
		{
			StackPanel sitting = new StackPanel { Margin = new Thickness(0, 14, 0, 0) };
			sitting.Children.Add(new TextBlock { Text = s.At.ToLocalTime().ToString("ddd MMM d, h:mm tt") + "  ·  " + (drop.IsPictures ? s.Pictures.Count + (s.Pictures.Count == 1 ? " picture" : " pictures") : "up to " + (drop.Chars <= 0 ? 100 : Math.Clamp((int)Math.Round(100.0 * s.To / drop.Chars), 0, 100)) + "%") + (s.MoodWord.Length > 0 ? "  ·  " + s.MoodWord : ""), FontWeight = FontWeights.SemiBold, Foreground = Ui.Brush("Text.Primary") });
			if (s.Scene.Length > 0)
			{
				TextBlock scene = Ui.Text(s.Scene, "Type.Small");
				scene.FontStyle = FontStyles.Italic;
				scene.TextWrapping = TextWrapping.Wrap;
				scene.Margin = new Thickness(0, 4, 0, 0);
				sitting.Children.Add(scene);
			}
			if (s.Pictures.Count > 0)
			{
				sitting.Children.Add(Pictures(s.Pictures, 72));
				for (int i = 0; i < s.Saw.Count; i++)
				{
					if (s.Saw[i].Length > 0)
					{
						TextBlock saw = Ui.Text((s.Saw.Count > 1 ? (i + 1) + ". " : "") + "Saw: " + s.Saw[i], "Type.Small");
						saw.TextWrapping = TextWrapping.Wrap;
						sitting.Children.Add(saw);
					}
				}
			}
			TextBlock thoughts = Ui.Text(s.Thoughts, "Type.Body");
			thoughts.TextWrapping = TextWrapping.Wrap;
			thoughts.Margin = new Thickness(0, 4, 0, 0);
			sitting.Children.Add(thoughts);
			if (s.Quote.Length > 0)
			{
				TextBlock quote = Ui.Text("“" + s.Quote.Trim('“', '”', '"') + "”", "Type.Small");
				quote.Margin = new Thickness(12, 4, 0, 0);
				quote.TextWrapping = TextWrapping.Wrap;
				sitting.Children.Add(quote);
			}
			if (s.Changes.Count > 0)
			{
				TextBlock changed = Ui.Text("What it changed: " + string.Join("; ", s.Changes), "Type.Small");
				changed.Foreground = Ui.Brush("Accent");
				changed.TextWrapping = TextWrapping.Wrap;
				changed.Margin = new Thickness(0, 4, 0, 0);
				sitting.Children.Add(changed);
			}
			panel.Children.Add(sitting);
		}
		return new Expander
		{
			Header = r.Name + "  ·  " + (r.Status == ReadStates.Reading ? (drop.IsPictures ? "looked at " + r.Seen.Count + " of " + drop.Chars : "reading, " + r.Percent(drop.Chars) + "%") : r.Status == ReadStates.Waiting ? "not started" : r.Status == ReadStates.Finished ? "finished" : "put it down"),
			Style = Ui.Style("Expander.Card"),
			Margin = new Thickness(0, 6, 0, 6),
			Content = panel,
			IsExpanded = r.Sessions.Count > 0
		};
	}

	private TextBox Reader(string text, bool expanded) => new TextBox
	{
		Text = text.Length <= MaxShownChars ? text : text[..MaxShownChars] + "\n\n[… the rest is too long to show here; they have all of it]",
		IsReadOnly = true,
		TextWrapping = TextWrapping.Wrap,
		AcceptsReturn = true,
		MaxHeight = expanded ? 560 : 420,
		VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
		VerticalContentAlignment = VerticalAlignment.Top,
		FontSize = 15
	};

	private UIElement CopySave(string text)
	{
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
			string safe = new string(drop.Title.Select((char c) => Path.GetInvalidFileNameChars().Contains(c) ? '-' : c).ToArray()).Trim();
			Microsoft.Win32.SaveFileDialog dialog = new Microsoft.Win32.SaveFileDialog { Title = "Save " + drop.Title, FileName = (safe.Length > 0 ? safe : "from " + drop.FromName) + ".md", Filter = "Markdown|*.md|Text|*.txt" };
			if (dialog.ShowDialog(this) == true)
			{
				try
				{
					File.WriteAllText(dialog.FileName, "# " + drop.Title + "\n\n" + text + "\n");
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
		return buttons;
	}

	private void Remove()
	{
		string message = drop.FromYou
			? "Take “" + drop.Title + "” out of the Playground? Anyone still reading it stops. What they've already read and thought about it stays theirs."
			: "Take “" + drop.Title + "” out of the Playground? Save a copy first if you want to keep it.";
		if (!AquilaDialog.Confirm(this, "Take it out", message, "Take it out", "Keep it"))
		{
			return;
		}
		try
		{
			store.Remove(drop.Id);
			Close();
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
