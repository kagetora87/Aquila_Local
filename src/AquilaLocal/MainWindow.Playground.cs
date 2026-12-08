using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using AquilaLocal.Companion;
using AquilaLocal.Companion.Living;
using AquilaLocal.Companion.Self;
using Microsoft.Win32;

namespace AquilaLocal;

/// <summary>
/// The Playground: an in and out tray between you and them. You leave reading for the companions you pick (and your
/// Self Construct); they read it a sitting at a time in their own time, the way they really would, and it changes
/// them (memories, interests, help with what they're going after, new pursuits). They leave things for you: work
/// they want you to see, and whatever reading made them want to write back.
/// </summary>
public partial class MainWindow
{
	private PlaygroundStore Tray => new PlaygroundStore(companion.LivingRoot);

	/// <summary>Which list shows on the right: what they left you, or what you left them.</summary>
	private bool playgroundShowsYours;

	/// <summary>The form keeps what you'd typed when the page is rebuilt.</summary>
	private string pgTitle = "", pgText = "", pgNote = "";

	private string pgFileText = "", pgFileName = "";

	/// <summary>Pictures you picked to leave (their paths), or a folder for them to look through.</summary>
	private List<string> pgPictures = new List<string>();

	private string pgFolder = "";

	/// <summary>Whether the chat model can see pictures (a vision projector is chosen).</summary>
	private bool CanSeePictures => settings.ProjectorPath.Length > 0 && File.Exists(settings.ProjectorPath);

	private readonly HashSet<string> pgPicked = new HashSet<string>();

	private Ellipse? playgroundDot;

	// ---------------- The tab ----------------

	private FrameworkElement PlaygroundPage()
	{
		DockPanel page = Page("Playground", "Leave things for your companions and your Self Construct to read in their own time, and find what they leave for you. They read a little at a time, the way they really would, and it changes them.", null);
		List<Drop> drops;
		try
		{
			drops = Tray.All();
		}
		catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
		{
			page.Children.Add(Ui.Text("The Playground couldn't be read: " + ex.Message, "Type.Small"));
			return page;
		}
		Grid grid = new Grid { Margin = new Thickness(0, 0, 0, 24) };
		grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(400) });
		grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(28) });
		grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
		ScrollViewer left = new ScrollViewer { Content = LeaveForm(), VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
		grid.Children.Add(left);
		FrameworkElement right = TrayLists(drops);
		Grid.SetColumn(right, 2);
		grid.Children.Add(right);
		page.Children.Add(grid);
		ShowPlaygroundBadge(drops);
		return page;
	}

	/// <summary>Leave something: a title, the text (pasted, a link, or a file), a note, and who it's for.</summary>
	private FrameworkElement LeaveForm()
	{
		StackPanel form = new StackPanel();
		form.Children.Add(Ui.Text("Leave something to read or look at", "Type.Subtitle"));

		TextBox title = new TextBox { Text = pgTitle };
		Ui.SetPlaceholder(title, "Optional: it uses the first line if you leave it empty");
		title.TextChanged += delegate { pgTitle = title.Text; };
		form.Children.Add(Ui.Field("Title", title));

		TextBox text = new TextBox
		{
			Text = pgText,
			AcceptsReturn = true,
			TextWrapping = TextWrapping.Wrap,
			Height = 200,
			VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
			VerticalContentAlignment = VerticalAlignment.Top
		};
		Ui.SetPlaceholder(text, "Paste the text here, or a web link (https://…)");
		text.TextChanged += delegate { pgText = text.Text; };
		Border fileChip = new Border { Visibility = Visibility.Collapsed };
		void ShowFile()
		{
			bool has = pgFileText.Length > 0 || pgPictures.Count > 0 || pgFolder.Length > 0;
			text.Visibility = has ? Visibility.Collapsed : Visibility.Visible;
			fileChip.Visibility = has ? Visibility.Visible : Visibility.Collapsed;
			if (has)
			{
				DockPanel chip = new DockPanel();
				Button remove = Ui.Button("Remove", "Btn.Ghost", delegate
				{
					ClearPicked();
					ShowFile();
				});
				DockPanel.SetDock(remove, Dock.Right);
				chip.Children.Add(remove);
				string label = pgFileText.Length > 0 ? "\U0001F4C4 " + pgFileName + " · about " + Playground.Pages(pgFileText.Length)
					: pgFolder.Length > 0 ? "\U0001F4C1 " + pgFolder + " · they'll look through it, new pictures too"
					: "\U0001F5BC " + pgPictures.Count + (pgPictures.Count == 1 ? " picture" : " pictures");
				StackPanel words = new StackPanel();
				TextBlock what = Ui.Text(label, "Type.Body");
				what.TextTrimming = TextTrimming.CharacterEllipsis;
				what.ToolTip = label;
				words.Children.Add(what);
				if (pgPictures.Count > 0)
				{
					WrapPanel thumbs = new WrapPanel { Margin = new Thickness(0, 6, 0, 0) };
					foreach (string pic in pgPictures.Take(12))
					{
						ImageSource? thumb = Thumbnail(pic, 72);
						if (thumb != null)
						{
							thumbs.Children.Add(new Image { Source = thumb, Width = 56, Height = 56, Stretch = Stretch.UniformToFill, Margin = new Thickness(0, 0, 6, 6) });
						}
					}
					words.Children.Add(thumbs);
				}
				chip.Children.Add(words);
				fileChip.Child = Ui.Card(chip, 10);
			}
		}
		StackPanel textArea = new StackPanel();
		textArea.Children.Add(text);
		textArea.Children.Add(fileChip);
		TextBlock status = Ui.Text("", "Type.Small");
		status.TextWrapping = TextWrapping.Wrap;
		status.Margin = new Thickness(0, 10, 0, 0);
		Button addFile = Ui.Button(Ui.IconLabel("", "Add a file…"), "Btn.Secondary", null);
		addFile.HorizontalAlignment = HorizontalAlignment.Left;
		addFile.Margin = new Thickness(0, 8, 0, 0);
		addFile.Click += async delegate
		{
			OpenFileDialog dialog = new OpenFileDialog { Title = "Something for them to read", Filter = ReadingFiles.Filter };
			if (dialog.ShowDialog(this) != true)
			{
				return;
			}
			string path = dialog.FileName;
			status.Text = "Reading the file…";
			status.Foreground = Ui.Brush("Text.Secondary");
			addFile.IsEnabled = false;
			try
			{
				(string fileTitle, string fileText) = await Task.Run(() => ReadingFiles.Extract(path));
				ClearPicked();
				pgFileText = fileText;
				pgFileName = System.IO.Path.GetFileName(path);
				if (title.Text.Trim().Length == 0)
				{
					title.Text = fileTitle;
				}
				status.Text = "";
				ShowFile();
			}
			catch (Exception ex) when (ex is ArgumentException || ex is IOException || ex is UnauthorizedAccessException || ex is InvalidDataException || ex is System.Xml.XmlException || ex is InvalidOperationException || ex is NotSupportedException || ex is RegexMatchTimeoutException)
			{
				status.Text = "That file couldn't be read: " + ex.Message;
				status.Foreground = Ui.Brush("Danger");
			}
			finally
			{
				addFile.IsEnabled = true;
			}
		};
		Button addPictures = Ui.Button(Ui.IconLabel("\uEB9F", "Add pictures…"), "Btn.Secondary", delegate
		{
			OpenFileDialog dialog = new OpenFileDialog { Title = "Pictures for them to look at", Filter = "Pictures|*.jpg;*.jpeg;*.png;*.bmp;*.webp;*.gif", Multiselect = true };
			if (dialog.ShowDialog(this) == true && dialog.FileNames.Length > 0)
			{
				List<string> picked = dialog.FileNames.Take(60).ToList();
				ClearPicked();
				pgPictures = picked;
				status.Text = dialog.FileNames.Length > 60 ? "Only the first 60 pictures are kept: for more, use Add a folder." : CanSeePictures ? "" : "Heads up: the chat model can't see pictures yet. Choose its vision projector (mmproj) in the Model panel first.";
				status.Foreground = Ui.Brush("Text.Secondary");
				ShowFile();
			}
		});
		Button addFolder = Ui.Button(Ui.IconLabel("\uE8B7", "Add a folder…"), "Btn.Secondary", delegate
		{
			OpenFolderDialog dialog = new OpenFolderDialog { Title = "A folder of pictures for them to look through" };
			if (dialog.ShowDialog(this) == true)
			{
				int count = FolderPictures(dialog.FolderName).Count;
				if (count == 0)
				{
					status.Text = "There are no pictures in that folder (or its subfolders).";
					status.Foreground = Ui.Brush("Danger");
					return;
				}
				ClearPicked();
				pgFolder = dialog.FolderName;
				status.Text = count + (count == 1 ? " picture" : " pictures") + " there now." + (CanSeePictures ? "" : " Heads up: the chat model can't see pictures yet. Choose its vision projector (mmproj) in the Model panel first.");
				status.Foreground = Ui.Brush("Text.Secondary");
				ShowFile();
			}
		});
		WrapPanel adds = new WrapPanel { Margin = new Thickness(0, 8, 0, 0) };
		foreach (Button b in new[] { addFile, addPictures, addFolder })
		{
			b.Margin = new Thickness(0, 0, 8, 6);
			adds.Children.Add(b);
		}
		textArea.Children.Add(adds);
		form.Children.Add(Ui.Field("What to read or look at", textArea, "Text or Markdown, Word (.docx), PDF, a saved web page or an e-book (EPUB), up to about a long novel. Or pictures, or a folder of them they'll look through a few at a time (new ones you add there too)."));
		ShowFile();

		TextBox note = new TextBox { Text = pgNote, AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, Height = 64, VerticalContentAlignment = VerticalAlignment.Top };
		Ui.SetPlaceholder(note, "Optional: why you're giving it to them");
		note.TextChanged += delegate { pgNote = note.Text; };
		form.Children.Add(Ui.Field("A note with it", note, "They read your note first."));

		List<(string Id, string Name)> people = PlaygroundPeople();
		WrapPanel who = new WrapPanel();
		List<CheckBox> boxes = new List<CheckBox>();
		foreach ((string id, string name) in people)
		{
			CheckBox box = new CheckBox { Content = IsSelf(id) ? name + " (Self Construct)" : name, IsChecked = pgPicked.Contains(id), Margin = new Thickness(0, 0, 16, 8), Tag = id };
			box.Checked += delegate { pgPicked.Add(id); };
			box.Unchecked += delegate { pgPicked.Remove(id); };
			boxes.Add(box);
			who.Children.Add(box);
		}
		if (people.Count > 1)
		{
			Button all = Ui.Button("Everyone", "Btn.Ghost", delegate
			{
				bool on = boxes.Any((CheckBox b) => b.IsChecked != true);
				foreach (CheckBox b in boxes)
				{
					b.IsChecked = on;
				}
			});
			all.Padding = new Thickness(8, 2, 8, 2);
			all.MinHeight = 0;
			who.Children.Add(all);
		}
		form.Children.Add(Ui.Field("Who it's for", people.Count == 0 ? Ui.Text("Make a companion first.", "Type.Small") : who));

		Button leave = Ui.Button(Ui.IconLabel("", "Leave it for them"), "Btn.Primary", null);
		leave.HorizontalAlignment = HorizontalAlignment.Left;
		leave.Margin = new Thickness(0, 16, 0, 0);
		leave.Click += async delegate
		{
			leave.IsEnabled = false;
			try
			{
				await LeaveAsync(status);
			}
			finally
			{
				leave.IsEnabled = true;
			}
		};
		form.Children.Add(leave);
		form.Children.Add(status);
		return Ui.Card(form, 20);
	}

	/// <summary>Everyone you can leave things for: your companions (and your Self Construct once it's ready).</summary>
	private List<(string Id, string Name)> PlaygroundPeople()
	{
		List<(string Id, string Name)> people = CompanionNames();
		if (SelfReady)
		{
			people.Add((SelfConstruct.Id, SelfName()));
		}
		return people;
	}

	private async Task LeaveAsync(TextBlock status)
	{
		void Say(string text, bool bad)
		{
			status.Text = text;
			status.Foreground = Ui.Brush(bad ? "Danger" : "Text.Secondary");
		}
		List<(string Id, string Name)> readers = PlaygroundPeople().Where(((string Id, string Name) p) => pgPicked.Contains(p.Id)).ToList();
		if (readers.Count == 0)
		{
			Say("Tick who it's for first.", bad: true);
			return;
		}
		if (pgPictures.Count > 0 || pgFolder.Length > 0)
		{
			await LeavePicturesAsync(readers, Say);
			return;
		}
		string text = pgFileText.Length > 0 ? pgFileText : pgText.Trim();
		string source = pgFileName;
		string title = pgTitle.Trim();
		if (pgFileText.Length == 0 && Regex.IsMatch(text, "^https?://\\S+$", RegexOptions.IgnoreCase))
		{
			Say("Fetching the page…", bad: false);
			try
			{
				Settings web = JsonSerializer.Deserialize<Settings>(JsonSerializer.Serialize(settings)) ?? throw new InvalidOperationException("Couldn't copy the settings.");
				web.WebMode = "Automatic";
				using WebAccess access = new WebAccess(web, new List<WebSource>(), delegate { });
				using CancellationTokenSource cts = new CancellationTokenSource(TimeSpan.FromSeconds(45));
				(string pageTitle, string pageText) = await access.ReadWholePageAsync(text, cts.Token);
				source = text;
				text = pageText;
				if (title.Length == 0)
				{
					title = pageTitle;
				}
			}
			catch (Exception ex) when (ex is IOException || ex is HttpRequestException || ex is ArgumentException || ex is OperationCanceledException || ex is InvalidOperationException || ex is RegexMatchTimeoutException || ex is UriFormatException)
			{
				Say("That page couldn't be fetched: " + ex.Message + " You can paste its text instead.", bad: true);
				return;
			}
		}
		if (Playground.Clean(text).Length < 40)
		{
			Say("There's not enough to read yet: paste some text, a link, or add a file.", bad: true);
			return;
		}
		try
		{
			Drop drop = Playground.FromYouTo(title, text, pgNote, source, readers, DateTimeOffset.Now);
			Tray.Add(drop, text);
		}
		catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is PersonaConfigException)
		{
			Say("It couldn't be saved: " + ex.Message, bad: true);
			return;
		}
		pgTitle = pgText = pgNote = "";
		ClearPicked();
		pgPicked.Clear();
		playgroundShowsYours = true;
		string names = Names(readers.Select(((string Id, string Name) r) => r.Name).ToList());
		bool companionsWait = !settings.Living.Enabled && readers.Any(((string Id, string Name) r) => !IsSelf(r.Id));
		RefreshPage();
		Notice("Left for " + names + ". They'll read it in their own time, a little at a time" + (companionsWait ? ", once Living mode is on (it's off now)." : "."));
	}

	private void ClearPicked()
	{
		pgFileText = pgFileName = pgFolder = "";
		pgPictures = new List<string>();
	}

	/// <summary>Leaves the pictures (copied in, sized for the model's eyes) or the folder.</summary>
	private async Task LeavePicturesAsync(List<(string Id, string Name)> readers, Action<string, bool> say)
	{
		Drop drop = Playground.PicturesFromYouTo(pgTitle, pgNote, Array.Empty<string>(), pgFolder, readers, DateTimeOffset.Now);
		try
		{
			if (pgFolder.Length > 0)
			{
				if (!Directory.Exists(pgFolder))
				{
					say("That folder isn't there any more.", true);
					return;
				}
				drop.Chars = FolderPictures(pgFolder).Count;
			}
			else
			{
				say("Copying the pictures…", false);
				string into = Tray.PicturesFolder(drop.Id);
				List<string> sources = pgPictures.ToList();
				List<string> names = await Task.Run(() => CopyPictures(sources, into));
				if (names.Count == 0)
				{
					say("None of those pictures could be opened.", true);
					return;
				}
				drop.Pictures = names;
				drop.Chars = names.Count;
				drop.Title = Playground.TitleFor(pgTitle.Trim().Length > 0 ? pgTitle : names.Count == 1 ? System.IO.Path.GetFileNameWithoutExtension(sources[0]) : names.Count + " pictures", "");
			}
			Tray.Add(drop, "");
		}
		catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is PersonaConfigException)
		{
			say("They couldn't be saved: " + ex.Message, true);
			return;
		}
		pgTitle = pgText = pgNote = "";
		ClearPicked();
		pgPicked.Clear();
		playgroundShowsYours = true;
		string names2 = Names(readers.Select(((string Id, string Name) r) => r.Name).ToList());
		bool companionsWait = !settings.Living.Enabled && readers.Any(((string Id, string Name) r) => !IsSelf(r.Id));
		RefreshPage();
		Notice("Left for " + names2 + ". They'll look at them in their own time, a few at a time" + (!CanSeePictures ? ", once the chat model can see pictures (choose its vision projector in the Model panel)." : companionsWait ? ", once Living mode is on (it's off now)." : "."));
	}

	/// <summary>Copies pictures in as JPEGs, turned upright and sized for the model's eyes. Returns their new names.</summary>
	private static List<string> CopyPictures(List<string> sources, string into)
	{
		Directory.CreateDirectory(into);
		List<string> names = new List<string>();
		foreach (string src in sources)
		{
			try
			{
				byte[] jpeg = PictureForEyes(src);
				string name = (names.Count + 1).ToString("000") + ".jpg";
				File.WriteAllBytes(System.IO.Path.Combine(into, name), jpeg);
				names.Add(name);
			}
			catch (Exception ex) when (ex is IOException || ex is NotSupportedException || ex is UnauthorizedAccessException || ex is ArgumentException || ex is FileFormatException || ex is InvalidOperationException)
			{
			}
		}
		return names;
	}

	/// <summary>A picture as a JPEG the model can look at: upright, longest side kept within what vision takes.</summary>
	private static byte[] PictureForEyes(string path)
	{
		using MemoryStream input = new MemoryStream(File.ReadAllBytes(path));
		System.Windows.Media.Imaging.BitmapFrame frame = System.Windows.Media.Imaging.BitmapDecoder.Create(input, System.Windows.Media.Imaging.BitmapCreateOptions.PreservePixelFormat, System.Windows.Media.Imaging.BitmapCacheOption.OnLoad).Frames[0];
		System.Windows.Media.Imaging.BitmapSource upright = Attachments.PrepareForVision(frame);
		System.Windows.Media.Imaging.JpegBitmapEncoder encoder = new System.Windows.Media.Imaging.JpegBitmapEncoder { QualityLevel = 90 };
		encoder.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(upright));
		using MemoryStream output = new MemoryStream();
		encoder.Save(output);
		return output.ToArray();
	}

	/// <summary>The pictures in a folder and its subfolders (by path inside it), in name order; at most 5,000.</summary>
	private static List<string> FolderPictures(string folder)
	{
		try
		{
			return Directory.EnumerateFiles(folder, "*", new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, AttributesToSkip = FileAttributes.Hidden | FileAttributes.System })
				.Where(Playground.IsPictureFile).Select((string f) => System.IO.Path.GetRelativePath(folder, f)).OrderBy((string f) => f, StringComparer.OrdinalIgnoreCase).Take(5000).ToList();
		}
		catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is ArgumentException)
		{
			return new List<string>();
		}
	}

	/// <summary>Where one of a drop's pictures is on disk.</summary>
	private string PicturePath(Drop d, string key) => d.Folder.Length > 0 ? System.IO.Path.Combine(d.Folder, key) : System.IO.Path.Combine(Tray.PicturesFolder(d.Id), key);

	private static ImageSource? Thumbnail(string path, int width)
	{
		try
		{
			System.Windows.Media.Imaging.BitmapImage bitmap = new System.Windows.Media.Imaging.BitmapImage();
			bitmap.BeginInit();
			bitmap.StreamSource = new MemoryStream(File.ReadAllBytes(path));
			bitmap.DecodePixelWidth = width;
			bitmap.CacheOption = System.Windows.Media.Imaging.BitmapCacheOption.OnLoad;
			bitmap.EndInit();
			bitmap.Freeze();
			return bitmap;
		}
		catch (Exception ex) when (ex is IOException || ex is NotSupportedException || ex is UnauthorizedAccessException || ex is ArgumentException || ex is FileFormatException || ex is InvalidOperationException)
		{
			return null;
		}
	}

	/// <summary>Brings folder drops up to date with what's in their folders now (new pictures bring readers back).</summary>
	private void CatchUpFolders(List<Drop> drops)
	{
		foreach (Drop d in drops.Where((Drop d) => d.FromYou && d.Folder.Length > 0))
		{
			if (Directory.Exists(d.Folder) && Playground.CatchUp(d, FolderPictures(d.Folder)))
			{
				try
				{
					Tray.Save(d);
				}
				catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is PersonaConfigException)
				{
				}
			}
		}
	}

	private static string Names(List<string> names) =>
		names.Count <= 1 ? names.FirstOrDefault() ?? "" : string.Join(", ", names.Take(names.Count - 1)) + " and " + names[^1];

	/// <summary>The right side: what they left you, or what you left them, as cards.</summary>
	private FrameworkElement TrayLists(List<Drop> drops)
	{
		DockPanel side = new DockPanel();
		List<Drop> forYou = drops.Where((Drop d) => !d.FromYou).ToList();
		List<Drop> yours = drops.Where((Drop d) => d.FromYou).ToList();
		int unseen = forYou.Count((Drop d) => !d.Seen);
		StackPanel tabs = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 12) };
		Button Tab(string label, bool on, bool yoursTab)
		{
			Button b = Ui.Button(label, on ? "Btn.Primary" : "Btn.Secondary", delegate
			{
				playgroundShowsYours = yoursTab;
				RefreshPage();
			});
			b.Margin = new Thickness(0, 0, 8, 0);
			return b;
		}
		tabs.Children.Add(Tab("Left for you" + (unseen > 0 ? " · " + unseen + " new" : ""), !playgroundShowsYours, yoursTab: false));
		tabs.Children.Add(Tab("What you've left them", playgroundShowsYours, yoursTab: true));
		DockPanel.SetDock(tabs, Dock.Top);
		side.Children.Add(tabs);
		StackPanel list = new StackPanel();
		List<Drop> shown = playgroundShowsYours ? yours : forYou;
		if (shown.Count == 0)
		{
			TextBlock none = Ui.Text(playgroundShowsYours
				? "Nothing yet. Leave something on the left: an article, a story, a book, your own writing. Each one they're given shows here with how far they've got and what they think."
				: "Nothing yet. When they make something they want you to see, or reading something makes them want to write back, it lands here.", "Type.Body");
			none.Foreground = Ui.Brush("Text.Secondary");
			none.TextWrapping = TextWrapping.Wrap;
			list.Children.Add(none);
		}
		foreach (Drop d in shown)
		{
			list.Children.Add(playgroundShowsYours ? YourDropCard(d) : TheirDropCard(d));
		}
		side.Children.Add(new ScrollViewer { Content = list, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
		return side;
	}

	private UIElement TheirDropCard(Drop d)
	{
		DockPanel row = new DockPanel();
		ImageSource? picture = null;
		try
		{
			picture = companion.ProfilePicture(d.From);
		}
		catch (Exception ex) when (ex is IOException || ex is PersonaConfigException || ex is NotSupportedException)
		{
		}
		Border photo = new Border { Width = 44, Height = 44, CornerRadius = new CornerRadius(22), Margin = new Thickness(0, 0, 14, 0), VerticalAlignment = VerticalAlignment.Top, Background = picture != null ? new ImageBrush(picture) { Stretch = Stretch.UniformToFill } : Ui.Brush("Accent.Subtle") };
		DockPanel.SetDock(photo, Dock.Left);
		row.Children.Add(photo);
		StackPanel words = new StackPanel();
		words.Children.Add(new TextBlock { Text = d.Title + (d.Seen ? "" : "  · New"), FontWeight = FontWeights.SemiBold, Foreground = Ui.Brush(d.Seen ? "Text.Primary" : "Accent"), TextWrapping = TextWrapping.Wrap });
		words.Children.Add(Ui.Text(d.FromName + " · " + d.Kind + " · " + d.At.ToLocalTime().ToString("ddd MMM d, h:mm tt", CultureInfo.InvariantCulture), "Type.Small"));
		string preview = "";
		try
		{
			preview = Squeeze(Tray.Text(d.Id), 200);
		}
		catch (Exception ex) when (ex is IOException || ex is PersonaConfigException)
		{
		}
		if (d.Note.Length > 0)
		{
			TextBlock note = Ui.Text("“" + d.Note + "”", "Type.Small");
			note.FontStyle = FontStyles.Italic;
			note.TextWrapping = TextWrapping.Wrap;
			words.Children.Add(note);
		}
		TextBlock body = Ui.Text(preview, "Type.Body");
		body.TextWrapping = TextWrapping.Wrap;
		body.Margin = new Thickness(0, 6, 0, 0);
		words.Children.Add(body);
		row.Children.Add(words);
		return Clickable(row, d);
	}

	private UIElement YourDropCard(Drop d)
	{
		StackPanel panel = new StackPanel();
		panel.Children.Add(new TextBlock { Text = d.Title, FontWeight = FontWeights.SemiBold, Foreground = Ui.Brush("Text.Primary"), TextWrapping = TextWrapping.Wrap });
		panel.Children.Add(Ui.Text("Left " + d.At.ToLocalTime().ToString("ddd MMM d, h:mm tt", CultureInfo.InvariantCulture) + " · " + Playground.Size(d) + (d.Source.Length > 0 && d.Folder.Length == 0 ? " · " + d.Source : ""), "Type.Small"));
		foreach (DropReader r in d.Readers)
		{
			Grid line = new Grid { Margin = new Thickness(0, 8, 0, 0) };
			line.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
			line.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(140) });
			TextBlock who = Ui.Text(r.Name + " · " + ReaderWords(d, r), "Type.Body");
			who.TextTrimming = TextTrimming.CharacterEllipsis;
			line.Children.Add(who);
			ProgressBar bar = new ProgressBar { Minimum = 0, Maximum = 100, Value = r.Percent(d.Chars), Height = 6, VerticalAlignment = VerticalAlignment.Center };
			Grid.SetColumn(bar, 1);
			line.Children.Add(bar);
			panel.Children.Add(line);
			string latest = r.Status is ReadStates.Finished or ReadStates.SetAside ? r.Takeaway : r.Sessions.LastOrDefault()?.Thoughts ?? "";
			if (latest.Length > 0)
			{
				TextBlock said = Ui.Text("“" + Squeeze(latest, 180) + "”", "Type.Small");
				said.FontStyle = FontStyles.Italic;
				said.TextWrapping = TextWrapping.Wrap;
				panel.Children.Add(said);
			}
		}
		return Clickable(panel, d);
	}

	private static string ReaderWords(Drop d, DropReader r) => r.Status switch
	{
		ReadStates.Waiting => "hasn't started",
		ReadStates.Reading => d.IsPictures ? "looked at " + r.Seen.Count + " of " + d.Chars : "reading, " + r.Percent(d.Chars) + "%",
		ReadStates.Finished => (d.Folder.Length > 0 ? "seen everything so far" : d.IsPictures ? "looked at them all" : "finished it") + (r.LeftDropId.Length > 0 ? " and left you something" : ""),
		ReadStates.SetAside => d.IsPictures ? "stopped after " + r.Seen.Count : "put it down at " + r.Percent(d.Chars) + "%",
		_ => r.Status
	};

	private UIElement Clickable(UIElement content, Drop d)
	{
		Border card = Ui.Card(content, 14);
		card.Margin = new Thickness(0, 0, 0, 10);
		card.Cursor = System.Windows.Input.Cursors.Hand;
		card.ToolTip = "Open";
		card.MouseLeftButtonUp += delegate { OpenDrop(d.Id); };
		return card;
	}

	private void OpenDrop(string id)
	{
		Drop? d;
		try
		{
			d = Tray.Load(id);
		}
		catch (PersonaConfigException ex)
		{
			Notice(ex.Message);
			return;
		}
		if (d == null)
		{
			RefreshPage();
			return;
		}
		new PlaygroundWindow(Tray, d, delegate(string personaId, string name)
		{
			ShowScreen(Screens.Chats);
			ChatSession? chat = LatestChatWith(personaId);
			if (chat != null)
			{
				ChatsList.SelectedItem = chat;
			}
			else
			{
				NewChat(personaId, name);
			}
		}, OpenDrop, (string key) => PicturePath(d, key))
		{
			Owner = this
		}.ShowDialog();
		RefreshPage();
	}

	/// <summary>The little dot on the rail button when they've left you something you haven't opened.</summary>
	private void ShowPlaygroundBadge(List<Drop>? drops = null)
	{
		if (companion == null || !railScreens.TryGetValue(Screens.Playground, out Button? button))
		{
			return;
		}
		int unseen;
		try
		{
			unseen = (drops ?? Tray.All()).Count((Drop d) => !d.FromYou && !d.Seen);
		}
		catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
		{
			return;
		}
		if (playgroundDot == null && button.Content is Grid g)
		{
			playgroundDot = new Ellipse { Width = 9, Height = 9, Fill = Ui.Brush("Accent"), HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 9, 11, 0), IsHitTestVisible = false };
			g.Children.Add(playgroundDot);
		}
		if (playgroundDot != null)
		{
			playgroundDot.Visibility = unseen > 0 ? Visibility.Visible : Visibility.Collapsed;
		}
		button.ToolTip = "Playground\n" + (unseen > 0 ? unseen + (unseen == 1 ? " thing" : " things") + " left for you that you haven't opened." : "Leave reading for your companions, and find what they leave for you");
	}

	// ---------------- What they know about it ----------------

	/// <summary>Where they are with what you've left them and what they've left you, for their next message, talks and planning. "" if nothing.</summary>
	private string ReadingLine(string personaId)
	{
		if (companion == null)
		{
			return "";
		}
		try
		{
			return Playground.ChatLine(Tray.All(), personaId, UserNameForCompanions(), DateTimeOffset.Now);
		}
		catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is PersonaConfigException)
		{
			return "";
		}
	}

	private string ReadingPlanLine(string personaId)
	{
		try
		{
			return Playground.PlanLine(Tray.All(), personaId).Replace("the user", UserNameForCompanions());
		}
		catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
		{
			return "";
		}
	}

	/// <summary>Something she made and wants you to see also lands in the Playground.</summary>
	private void LeaveWorkForYou(string personaId, string name, Work work, WorkPiece piece, string why)
	{
		try
		{
			Drop left = Playground.FromThem(personaId, name, new LeftForYou(piece.Heading + (work.Title.Length > 0 && work.Title != piece.Heading ? " (" + work.Title + ")" : ""), work.Kind, piece.Text, why), "", DateTimeOffset.Now);
			Tray.Add(left, piece.Text);
			ShowPlaygroundBadge();
		}
		catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is PersonaConfigException)
		{
		}
	}

	// ---------------- Reading in their own time ----------------

	/// <summary>A companion's free turn by day: if something's waiting for them, they may sit down and read some. True if they did (or tried).</summary>
	private async Task<bool> MaybeReadAsync(string personaId, string name, bool away, bool night, DateTimeOffset now)
	{
		if (night || livingRunning)
		{
			return false;
		}
		List<Drop> drops;
		try
		{
			drops = Tray.All();
		}
		catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
		{
			return false;
		}
		CatchUpFolders(drops);
		(Drop Drop, DropReader Reader)? next = Playground.NextFor(drops, personaId, CanSeePictures);
		if (next == null || !Playground.Due(drops, personaId, now) || Random.Shared.NextDouble() >= Playground.Chance(next.Value.Drop, next.Value.Reader, now))
		{
			return false;
		}
		await ReadAsync(personaId, name, away, next.Value.Drop.Id);
		return true;
	}

	/// <summary>Your Self Construct reads too, while you're away (any hour; it doesn't sleep). True if it did (or tried).</summary>
	private async Task<bool> MaybeSelfReadAsync(DateTimeOffset now, bool away)
	{
		if (!away || livingRunning || LivingBusy || !engine.Ready || now < selfRetryAfter || !SelfReady)
		{
			return false;
		}
		List<Drop> drops;
		try
		{
			drops = Tray.All();
		}
		catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
		{
			return false;
		}
		CatchUpFolders(drops);
		(Drop Drop, DropReader Reader)? next = Playground.NextFor(drops, SelfConstruct.Id, CanSeePictures);
		if (next == null || !Playground.Due(drops, SelfConstruct.Id, now) || Random.Shared.NextDouble() >= Playground.Chance(next.Value.Drop, next.Value.Reader, now))
		{
			return false;
		}
		await ReadAsync(SelfConstruct.Id, SelfName(), away, next.Value.Drop.Id);
		return true;
	}

	/// <summary>
	/// One sitting: the next part from their bookmark, read as themselves. What they think is remembered; finishing
	/// it (or putting it down) leaves a lasting memory; it can change their life; and they may leave you something.
	/// </summary>
	private async Task ReadAsync(string personaId, string name, bool away, string dropId)
	{
		if (livingRunning)
		{
			return;
		}
		livingRunning = true;
		livingCts = new CancellationTokenSource();
		CancellationToken ct = livingCts.Token;
		DateTimeOffset now = DateTimeOffset.Now;
		bool self = IsSelf(personaId);
		string title = "";
		try
		{
			Drop drop = Tray.Load(dropId) ?? throw new InvalidDataException("what " + name + " was going to read has been taken out of the Playground.");
			title = drop.Title;
			DropReader reader = drop.ReaderFor(personaId) ?? throw new InvalidDataException(name + " isn't one of the readers of “" + drop.Title + "”.");
			bool looking = drop.IsPictures;
			string text = looking ? "" : Tray.Text(drop.Id);
			List<string> keys = new List<string>();
			List<string> images = new List<string>();
			int remaining = 0;
			if (looking)
			{
				List<string> all = drop.Folder.Length > 0 ? FolderPictures(drop.Folder) : drop.Pictures;
				drop.Chars = all.Count;
				foreach (string key in Playground.NextPictures(all, reader, Playground.PicturesPerSitting * 2))
				{
					if (keys.Count >= Playground.PicturesPerSitting)
					{
						break;
					}
					try
					{
						byte[] jpeg = await Task.Run(() => PictureForEyes(PicturePath(drop, key)), ct);
						images.Add("data:image/jpeg;base64," + Convert.ToBase64String(jpeg));
						keys.Add(key);
					}
					catch (Exception ex) when (ex is IOException || ex is NotSupportedException || ex is UnauthorizedAccessException || ex is ArgumentException || ex is FileFormatException || ex is InvalidOperationException)
					{
						// A picture that can't be opened (moved, damaged) counts as seen so it isn't tried forever.
						reader.Seen.Add(key);
					}
				}
				if (keys.Count == 0)
				{
					Tray.Save(drop);
					throw new InvalidDataException("none of the next pictures in “" + drop.Title + "” could be opened.");
				}
				remaining = Math.Max(0, all.Count - reader.Seen.Count - keys.Count);
			}
			else if (text.Length == 0)
			{
				throw new InvalidDataException("the text of “" + drop.Title + "” is missing.");
			}
			else
			{
				drop.Chars = text.Length;
			}
			int from = reader.Position;
			(string passage, int end) = looking ? ("", 0) : Playground.Passage(text, from);
			CompanionRuntime runtime = companion.Open(personaId);
			string gender = runtime.Config.Gender;
			string userName = UserNameForCompanions();
			SetLivingStatus(name + (looking ? " is looking at “" : " is reading “") + drop.Title.Truncate(60) + "”…");
			string context;
			LifeBook? book = null;
			if (self)
			{
				Dictionary<string, Companion.MemoryEntry> known = SelfUnderstanding();
				string me = known.TryGetValue(SelfConstruct.Me, out Companion.MemoryEntry? m) ? "\n\nWhat you understand about " + userName + ":\n" + m.Text : "";
				context = Playground.Context(SelfSheet() + me, "", "", null, "", now, VoiceSamples(personaId), userName);
			}
			else
			{
				book = LoadLife(personaId);
				DailyState? today = Today.Load(personaId, now);
				MoodState? moodNow = companion.Moods.Current(personaId);
				string moodText = moodNow == null ? "" : moodNow.Word + ", " + MoodRules.Decayed(moodNow, now).ToString("0") + "/10" + (moodNow.Why.Length > 0 ? " (" + moodNow.Why + ")" : "");
				context = Playground.Context(runtime.Config.PersonalitySheet, today?.Line(now) ?? "", moodText, book, Whereabouts.Get(personaId)?.Line(now) ?? "", now, VoiceSamples(personaId), userName);
			}
			string system = looking ? Playground.PicturePrompt(name, userName, self, gender) : Playground.Prompt(name, userName, self, gender);
			string user = looking ? Playground.PictureUser(context, drop, reader, keys.Count, remaining, userName, KnownLooks(personaId, name)) : Playground.User(context, drop, reader, passage, end, userName);
			ReadingResult result = Playground.Parse(await AskInnerLifeAsync(new StoryOf(personaId, name), system, user, ct, 1500, 0.9, images), now)
				?? Playground.Parse(await AskInnerLifeAsync(new StoryOf(personaId, name), system, user, ct, 1500, 0.75, images), now)
				?? throw new InvalidDataException("the chat model's account of " + name + "'s reading wasn't usable.");
			if (self)
			{
				// Your construct is never romantic with you: pet names and kisses come out, and something it wants to
				// leave you that's still romantic is asked for once more, then not left at all.
				result = SelfGuarded(result);
				if (result.Leave != null && SelfGuard.IsRomantic(result.Leave.Title + "\n" + result.Leave.Text + "\n" + result.Leave.Note))
				{
					ReadingResult? again = Playground.Parse(await AskInnerLifeAsync(new StoryOf(personaId, name), system + "\n\nYour last answer was romantic toward " + userName + ". " + SelfGuard.Rule(userName), user, ct, 1500, 0.75, images), now);
					result = again != null ? SelfGuarded(again) : result;
					if (result.Leave != null && SelfGuard.IsRomantic(result.Leave.Title + "\n" + result.Leave.Text + "\n" + result.Leave.Note))
					{
						result = result with { Leave = null };
					}
				}
			}
			if (book != null && result.Interest.Length > 1 && !await FitsWhoTheyAreAsync(personaId, name, runtime.Config.PersonalitySheet, book, "interest", result.Interest, result.InterestWhy, ct))
			{
				result = result with { Interest = "", InterestWhy = "" };
			}
			if (book != null && result.NewPursuit != null && !await FitsWhoTheyAreAsync(personaId, name, runtime.Config.PersonalitySheet, book, "pursuit", result.NewPursuit.Title, result.NewPursuit.Want, ct))
			{
				result = result with { NewPursuit = null };
			}
			ct.ThrowIfCancellationRequested();

			// From here on it's real. The drop is read again in case you changed it meanwhile.
			drop = Tray.Load(dropId) ?? throw new InvalidDataException("“" + title + "” was taken out of the Playground while " + name + " was reading it.");
			reader = drop.ReaderFor(personaId) ?? throw new InvalidDataException(name + " is no longer one of its readers.");
			ReadingSession session;
			if (looking)
			{
				drop.Chars = drop.Folder.Length > 0 ? FolderPictures(drop.Folder).Count : drop.Pictures.Count;
				session = Playground.RecordLook(drop, reader, result, keys, now);
			}
			else
			{
				drop.Chars = text.Length;
				session = Playground.Record(drop, reader, result, from, end, now);
			}
			bool done = reader.Status is ReadStates.Finished or ReadStates.SetAside;
			List<LifeChange> changes = new List<LifeChange>();
			if (book != null)
			{
				changes = Playground.ApplyToLife(book, drop, result, session, now, name);
				foreach (LifeChange c in changes.Where((LifeChange c) => c.Kind != LifeChanges.InterestFaded))
				{
					c.MemoryId = runtime.Store.AddMemory(MemoryLayers.Facts, "My own life, " + now.ToLocalTime().ToString("MMM d") + ": " + c.Text, MemoryAuthors.Persona, "her own reading", now);
				}
				Life.Save(personaId, book);
			}
			if (done)
			{
				runtime.Store.AddMemory(MemoryLayers.Facts, Playground.Lasting(drop, reader, userName, now), MemoryAuthors.Persona, "reading in the Playground", now);
			}
			Drop? left = null;
			if (result.Leave != null)
			{
				left = Playground.FromThem(personaId, name, result.Leave, drop.Id, now);
				Tray.Add(left, result.Leave.Text);
				reader.LeftDropId = left.Id;
				session.Changes.Add("Left you “" + left.Title + "”");
			}
			Tray.Save(drop);
			if (!self)
			{
				if (result.MoodWord.Length > 0)
				{
					companion.Moods.Offer(personaId, new MoodState(result.MoodWord, result.MoodStrength, result.MoodWhy, now, MoodSources.Thought), now);
				}
				JournalEntry entry = new JournalEntry
				{
					PersonaId = personaId,
					At = now,
					Kind = ThoughtKinds.Reading,
					Text = Playground.Memory(drop, session, userName, reader.Status == ReadStates.Finished),
					Urge = result.Urge,
					MoodWord = result.MoodWord,
					MoodStrength = result.MoodStrength,
					MoodWhy = result.MoodWhy,
					Note = (ReaderWords(drop, reader) + (session.Changes.Count > 0 ? ". " + string.Join("; ", session.Changes) : "")).Trim()
				};
				if (looking)
				{
					// Who they recognised in the pictures, not a guess made before they looked.
					(entry.SheIsInIt, entry.TheyAreInIt) = Playground.InThem(result, name, userName);
				}
				LivingPolicy policy = settings.Living.Policy();
				if (settings.Living.MessageFirst && away && (result.Urge >= policy.ReachOutAbove || (left != null && result.Urge >= policy.ReachOutAbove * 0.6)) && WhyNotTell(personaId, now, policy) == null)
				{
					SetLivingStatus(name + " is writing to you about “" + drop.Title.Truncate(50) + "”…");
					InnerThought told = new InnerThought(ThoughtKinds.Thought, result.Thoughts, "", result.Urge, result.MessageIdea);
					(ChatSession into, Turn turn) = await MessageFirstAsync(runtime, personaId, name, LatestChatWith(personaId), told, now - runtime.Store.LastInteraction, ct, Playground.MessageCue(drop, reader, result, left, now),
						"[No message from them: you messaged them first, at " + now.ToString("h:mm tt") + ", about “" + drop.Title + "”, which you've been reading]");
					entry.Message = turn.Answer;
					entry.ChatId = into.Id;
				}
				InnerLife.Remember(runtime.Memory, entry);
				Journal.Append(entry);
				lastThought[personaId] = now;
				livingJitter.Remove(personaId);
				ShowMood();
			}
			lastLivingProblem = "";
			if (left != null)
			{
				Notice(name + " left something for you in the Playground: “" + left.Title + "”.");
			}
			List<LifeChange> shown = changes.Where((LifeChange c) => c.Kind is LifeChanges.NewInterest or LifeChanges.NewPursuit).ToList();
			if (shown.Count > 0)
			{
				Notice(string.Join(" ", shown.Select((LifeChange c) => c.Text)) + " Look it over or undo it on " + Genders.Possessive(gender) + " card: " + name + "'s life.");
			}
			SetLivingStatus(name + (looking ? " looked at " + keys.Count + (keys.Count == 1 ? " picture from “" : " pictures from “") : reader.Status == ReadStates.Finished ? " finished “" : reader.Status == ReadStates.SetAside ? " put down “" : " read some of “") + drop.Title.Truncate(60) + "” at " + now.ToString("h:mm tt") + ".");
			ShowPlaygroundBadge();
			if (screen == Screens.Playground)
			{
				RefreshPage();
			}
			LivingChanged?.Invoke();
		}
		catch (OperationCanceledException)
		{
			SetLivingStatus(name + " put the reading down because you came back.");
		}
		catch (Exception ex) when (ex is IOException || ex is InvalidDataException || ex is PersonaConfigException || ex is HttpRequestException || ex is UnauthorizedAccessException || ex is InvalidOperationException || ex is JsonException || ex is DriveStateUnavailableException || ex is ArgumentException || ex is Microsoft.Data.Sqlite.SqliteException)
		{
			if (self)
			{
				selfRetryAfter = DateTimeOffset.Now + TimeSpan.FromHours(1);
			}
			else
			{
				lastThought[personaId] = now;
			}
			LivingProblem("Reading" + (title.Length > 0 ? " “" + title.Truncate(50) + "”" : "") + ": " + ex.Message);
		}
		finally
		{
			livingRunning = false;
			livingCts?.Dispose();
			livingCts = null;
		}
	}

	/// <summary>
	/// A few of her latest replies to you in your own chats (her own turns only), so what she writes for you in her
	/// own time sounds like her and calls you what she calls you, not like the model's default voice.
	/// </summary>
	private List<string> VoiceSamples(string personaId, int count = 6)
	{
		if (IsSelf(personaId))
		{
			// Your construct's examples never teach it pet names or romance toward you.
			return VoiceSamplesOf(personaId, count * 2).Select(SelfGuard.Scrub).Where((string a) => a.Length > 20 && !SelfGuard.IsRomantic(a)).TakeLast(count).ToList();
		}
		return VoiceSamplesOf(personaId, count);
	}

	/// <summary>Your construct's account of a reading with pet names, kisses and hearts taken out of everything you'll see.</summary>
	private static ReadingResult SelfGuarded(ReadingResult r) => r with
	{
		Scene = SelfGuard.Scrub(r.Scene),
		Thoughts = SelfGuard.Scrub(r.Thoughts),
		SetAsideWhy = SelfGuard.Scrub(r.SetAsideWhy),
		Takeaway = SelfGuard.Scrub(r.Takeaway),
		MoodWhy = SelfGuard.Scrub(r.MoodWhy),
		MessageIdea = SelfGuard.Scrub(r.MessageIdea),
		Leave = r.Leave == null ? null : r.Leave with { Title = SelfGuard.Scrub(r.Leave.Title), Text = SelfGuard.Scrub(r.Leave.Text), Note = SelfGuard.Scrub(r.Leave.Note) },
		Seen = r.Seen?.Select(SelfGuard.Scrub).ToList()
	};

	private List<string> VoiceSamplesOf(string personaId, int count)
	{
		return chats.Where((ChatSession c) => string.Equals(c.PersonaId, personaId, StringComparison.OrdinalIgnoreCase) && !c.IsCall)
			.SelectMany((ChatSession c) => c.Turns.Where((Turn t) => t.Status == "complete" && !t.ByGuest && t.Answer.Trim().Length > 0))
			.OrderByDescending((Turn t) => t.AnsweredAt ?? t.Created)
			.Select((Turn t) => ThoughtMarkup.StripThoughts(t.Answer).Trim())
			.Where((string a) => a.Length > 20)
			.Take(count)
			.Reverse()
			.ToList();
	}
}
