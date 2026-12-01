using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Win32;

namespace AquilaLocal;

/// <summary>
/// Where the user manages the avatar's animations: see each one, preview it, rename it, change its
/// speed, drop new pictures on it, add new ones, import a folder, and test which animation a sentence
/// would trigger.
/// </summary>
public sealed class AnimationsWindow : AquilaWindow
{
	private static readonly Brush Muted = Ui.Brush("Text.Secondary");

	private static readonly Brush Accent = Ui.Brush("Accent");

	private static readonly Brush Card = Ui.Brush("Surface.1");

	private readonly SpriteAvatarOptions options;

	private string root;

	/// <summary>The avatar shown beside the chat: only edits to it reach the chat's avatar.</summary>
	private readonly string homeRoot;

	private bool EditingHome => string.Equals(Path.GetFullPath(root).TrimEnd('\\'), Path.GetFullPath(homeRoot).TrimEnd('\\'), StringComparison.OrdinalIgnoreCase);

	private readonly TextBlock editing = new TextBlock { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0.0, 4.0, 0.0, 0.0) };

	private readonly GestureMatcher matcher;

	/// <summary>For the Test button while editing a profile that isn't the one beside the chat.</summary>
	private GestureMatcher? profileMatcher;

	private GestureMatcher Tester => EditingHome ? matcher : profileMatcher ??= matcher.Sibling();

	private readonly Action changed;

	private readonly SpriteAvatarView preview = new SpriteAvatarView();

	private readonly StackPanel list = new StackPanel();

	private readonly TextBlock status = new TextBlock
	{
		TextWrapping = TextWrapping.Wrap,
		Foreground = Ui.Brush("Text.Secondary"),
		Margin = new Thickness(0.0, 8.0, 0.0, 0.0)
	};

	public AnimationsWindow(SpriteAvatarOptions options, string root, GestureMatcher matcher, Action changed, string? profilesRoot = null)
	{
		ProfilesRoot = profilesRoot;
		this.options = options;
		this.root = root;
		homeRoot = root;
		this.matcher = matcher;
		this.changed = changed;
		base.Title = "Aquila · Avatar animations";
		base.Width = 1040.0;
		base.Height = 760.0;
		base.MinWidth = 820.0;
		base.MinHeight = 560.0;
		base.WindowStartupLocation = WindowStartupLocation.CenterOwner;
		Grid grid = new Grid
		{
			Margin = new Thickness(22.0)
		};
		grid.ColumnDefinitions.Add(new ColumnDefinition
		{
			Width = new GridLength(300.0)
		});
		grid.ColumnDefinitions.Add(new ColumnDefinition
		{
			Width = new GridLength(22.0)
		});
		grid.ColumnDefinitions.Add(new ColumnDefinition());
		base.Content = grid;
		grid.Children.Add(BuildLeft());
		ScrollViewer scrollViewer = new ScrollViewer
		{
			VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
			Content = list
		};
		Grid.SetColumn(scrollViewer, 2);
		grid.Children.Add(scrollViewer);
		Reload();
		base.Closed += delegate
		{
			preview.SetState("idle");
			profileMatcher?.Dispose();
		};
	}

	private UIElement BuildLeft()
	{
		StackPanel stackPanel = new StackPanel();
		stackPanel.Children.Add(new TextBlock
		{
			Text = "Avatar animations",
			Style = Ui.Style("Type.Title")
		});
		stackPanel.Children.Add(editing);
		stackPanel.Children.Add(Note("Each animation is a set of pictures played in order. Name it in plain words. \"idle\", \"talking\", \"thinking\" and \"listening\" play automatically; any other name is a gesture that plays when the reply fits it.", 8.0));
		Border border = new Border
		{
			Background = Card,
			CornerRadius = new CornerRadius(8.0),
			Height = 300.0,
			Margin = new Thickness(0.0, 14.0, 0.0, 0.0),
			Padding = new Thickness(8.0),
			Child = preview
		};
		stackPanel.Children.Add(border);
		WrapPanel wrapPanel = new WrapPanel
		{
			Margin = new Thickness(0.0, 12.0, 0.0, 0.0)
		};
		Button newButton = Button("New animation…", NewAnimation);
		newButton.Style = Ui.Style("Btn.Primary");
		wrapPanel.Children.Add(newButton);
		wrapPanel.Children.Add(Button("Import folder…", ImportFolder));
		wrapPanel.Children.Add(Button("Open folder", delegate
		{
			Process.Start(new ProcessStartInfo("explorer.exe", "\"" + root + "\"")
			{
				UseShellExecute = true
			});
		}));
		wrapPanel.Children.Add(Button("Add placeholders", delegate
		{
			Run(() => (AvatarPlaceholders.EnsureIn(root) == 0) ? "All placeholder sets are already there." : "Missing placeholder sets were added.");
		}));
		if (ProfilesRoot != null)
		{
			Button save = Button("Save as profile…", SaveProfile);
			save.ToolTip = "Save a copy of all these animations as a named avatar profile that any persona can use (Companions, Settings, Her avatar).";
			wrapPanel.Children.Add(save);
			Button load = Button("Load profile…", LoadProfile);
			load.ToolTip = "Edit another saved avatar profile, or go back to the avatar beside the chat.";
			wrapPanel.Children.Add(load);
			Button fresh = Button("New profile…", NewProfile);
			fresh.ToolTip = "Start a new avatar profile with starter pictures, and edit it here.";
			wrapPanel.Children.Add(fresh);
		}
		stackPanel.Children.Add(wrapPanel);
		stackPanel.Children.Add(Label("HOW EXPRESSIVE"));
		Slider slider = new Slider
		{
			Minimum = 0.0,
			Maximum = 1.0,
			Value = options.Sensitivity,
			SmallChange = 0.05,
			LargeChange = 0.1
		};
		slider.ValueChanged += delegate
		{
			options.Sensitivity = slider.Value;
			matcher.Sensitivity = slider.Value;
			if (profileMatcher != null)
			{
				profileMatcher.Sensitivity = slider.Value;
			}
		};
		stackPanel.Children.Add(slider);
		Grid grid = new Grid();
		grid.Children.Add(new TextBlock
		{
			Text = "Only obvious moments",
			FontSize = 12.0,
			Foreground = Muted
		});
		grid.Children.Add(new TextBlock
		{
			Text = "Very expressive",
			FontSize = 12.0,
			Foreground = Muted,
			HorizontalAlignment = HorizontalAlignment.Right
		});
		stackPanel.Children.Add(grid);
		stackPanel.Children.Add(Label("TRY A SENTENCE"));
		TextBox test = new TextBox
		{
			Text = "Hi there, nice to see you!"
		};
		stackPanel.Children.Add(test);
		TextBlock result = new TextBlock
		{
			TextWrapping = TextWrapping.Wrap,
			Margin = new Thickness(0.0, 6.0, 0.0, 0.0)
		};
		Button button = Button("Test", async delegate
		{
			GestureMatcher tester = Tester;
			// Wait for a just-added or just-removed animation to be read in, so the test sees exactly what's listed.
			await tester.Ready;
			GestureMatcher.GestureMatch gestureMatch = tester.Best(test.Text);
			if (gestureMatch == null)
			{
				result.Text = "There are no gestures yet. Add an animation with a name like \"waving hello\".";
			}
			else if (gestureMatch.Score >= tester.Threshold)
			{
				result.Text = $"Would play \"{gestureMatch.Name}\" (match {gestureMatch.Score:P0}).";
				preview.PlayGesture(gestureMatch.Name);
			}
			else
			{
				result.Text = $"Nothing would play. Closest is \"{gestureMatch.Name}\" at {gestureMatch.Score:P0}; it needs {tester.Threshold:P0}. Move the slider toward \"Very expressive\" to make it react more.";
			}
		});
		button.HorizontalAlignment = HorizontalAlignment.Left;
		button.Margin = new Thickness(0.0, 6.0, 0.0, 0.0);
		stackPanel.Children.Add(button);
		stackPanel.Children.Add(result);
		stackPanel.Children.Add(status);
		return new ScrollViewer
		{
			VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
			Content = stackPanel
		};
	}

	private void Reload()
	{
		preview.Load(root);
		if (EditingHome)
		{
			matcher.SetAnimations(preview.Animations);
			changed();
		}
		else
		{
			Tester.SetAnimations(preview.Animations);
		}
		editing.Text = EditingHome ? "Editing: the avatar beside the chat (" + Path.GetFileName(root.TrimEnd('\\')) + ")" : "Editing the profile \u201C" + Path.GetFileName(root.TrimEnd('\\')) + "\u201D";
		editing.Foreground = Ui.Brush(EditingHome ? "Text.Secondary" : "Accent");
		list.Children.Clear();
		if (preview.Animations.Count == 0)
		{
			list.Children.Add(Note("No animations yet. Use \"Add placeholders\" for a starter set, or \"New animation…\" to add your own pictures or a video clip.", 0.0));
			return;
		}
		foreach (SpriteAnimation animation in preview.Animations)
		{
			list.Children.Add(BuildCard(animation));
		}
	}

	private UIElement BuildCard(SpriteAnimation animation)
	{
		Border border = new Border
		{
			Background = Card,
			CornerRadius = new CornerRadius(8.0),
			Padding = new Thickness(14.0),
			Margin = new Thickness(0.0, 0.0, 0.0, 12.0),
			AllowDrop = true
		};
		StackPanel stackPanel = (StackPanel)(border.Child = new StackPanel());
		DockPanel dockPanel = new DockPanel();
		stackPanel.Children.Add(dockPanel);
		StackPanel stackPanel2 = new StackPanel
		{
			Orientation = Orientation.Horizontal
		};
		DockPanel.SetDock(stackPanel2, Dock.Right);
		dockPanel.Children.Add(stackPanel2);
		stackPanel2.Children.Add(Button("Play", delegate
		{
			preview.Preview(animation.Name);
		}));
		stackPanel2.Children.Add(Button(animation.IsVideo ? "Replace video…" : "Replace pictures…", delegate
		{
			string[] array = PickPictures();
			if (array != null)
			{
				Run(() => SaveMedia(animation.Name, array, isNew: false));
			}
		}));
		Button deleteButton;
		stackPanel2.Children.Add(deleteButton = Button("Delete", delegate
		{
			if (AquilaDialog.Confirm(this, "Delete this animation?", "\"" + animation.Name + "\" and its " + (animation.IsVideo ? "video" : "pictures") + " will be removed from the avatar folder.", "Delete", "Cancel", DialogKind.Danger))
			{
				Run(delegate
				{
					Directory.Delete(animation.Folder, recursive: true);
					return "Deleted \"" + animation.Name + "\".";
				});
			}
		}));
		deleteButton.Style = Ui.Style("Btn.DangerGhost");
		TextBox name = new TextBox
		{
			Text = animation.Name,
			Style = Ui.Style("Text.InlineTitle"),
			Margin = new Thickness(0.0, 0.0, 12.0, 0.0),
			ToolTip = "The name in plain words. Press Enter to rename."
		};
		name.KeyDown += delegate(object _, KeyEventArgs e)
		{
			if (e.Key == Key.Return)
			{
				Rename();
			}
		};
		name.LostFocus += delegate
		{
			Rename();
		};
		dockPanel.Children.Add(name);
		stackPanel.Children.Add(Note(Describe(animation), 6.0));
		WrapPanel wrapPanel = new WrapPanel
		{
			Margin = new Thickness(0.0, 10.0, 0.0, 0.0)
		};
		stackPanel.Children.Add(wrapPanel);
		if (animation.IsVideo)
		{
			wrapPanel.Children.Add(new TextBlock
			{
				Text = "\u25B6  " + Path.GetFileName(animation.Video),
				Foreground = Muted,
				FontSize = 12.0,
				ToolTip = "Press Play to watch it in the preview. It plays muted."
			});
		}
		for (int i = 0; i < animation.Frames.Count; i++)
		{
			wrapPanel.Children.Add(Thumb(animation, i));
		}
		Grid grid = new Grid
		{
			Margin = new Thickness(0.0, 10.0, 0.0, 0.0)
		};
		grid.ColumnDefinitions.Add(new ColumnDefinition
		{
			Width = GridLength.Auto
		});
		grid.ColumnDefinitions.Add(new ColumnDefinition
		{
			Width = new GridLength(220.0)
		});
		grid.ColumnDefinitions.Add(new ColumnDefinition
		{
			Width = GridLength.Auto
		});
		grid.ColumnDefinitions.Add(new ColumnDefinition());
		stackPanel.Children.Add(grid);
		grid.Children.Add(new TextBlock
		{
			Text = "Speed",
			Foreground = Muted,
			VerticalAlignment = VerticalAlignment.Center,
			Margin = new Thickness(0.0, 0.0, 10.0, 0.0)
		});
		Slider speed = new Slider
		{
			Minimum = 0.25,
			Maximum = 3.0,
			Value = animation.Meta.Speed,
			VerticalAlignment = VerticalAlignment.Center,
			ToolTip = "Slower ← → Faster"
		};
		Grid.SetColumn(speed, 1);
		grid.Children.Add(speed);
		// Saved whenever the value settles, however it was changed (dragging, clicking the bar, arrow keys, the wheel).
		// The old way saved on mouse-up, which ran before a click on the bar had moved the value, so the old speed was kept.
		System.Windows.Threading.DispatcherTimer settle = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(350) };
		void SaveSpeed()
		{
			settle.Stop();
			double value = Math.Round(speed.Value, 2);
			if (Math.Abs(value - animation.Meta.Speed) < 0.001)
			{
				return;
			}
			animation.Meta.Speed = value;
			SaveMeta(animation, reload: false);
			preview.Load(root);
			preview.Preview(animation.Name);
		}
		settle.Tick += delegate { SaveSpeed(); };
		speed.ValueChanged += delegate
		{
			settle.Stop();
			settle.Start();
		};
		base.Closing += delegate { if (settle.IsEnabled) SaveSpeed(); };
		CheckBox loop = new CheckBox
		{
			Content = (animation.Kind == SpriteKind.Gesture) ? "Keep repeating (don't go back to idle)" : "Repeat while active",
			IsChecked = animation.Loops,
			Margin = new Thickness(16.0, 0.0, 0.0, 0.0),
			VerticalAlignment = VerticalAlignment.Center,
			ToolTip = (animation.Kind == SpriteKind.Gesture) ? "Ticked: once it starts, it loops until she does something else (thinks, talks, listens) or another gesture plays. Unticked: it plays once, then she goes back to idle." : "Base states usually repeat."
		};
		Grid.SetColumn(loop, 2);
		grid.Children.Add(loop);
		loop.Click += delegate
		{
			animation.Meta.Loop = loop.IsChecked == true;
			SaveMeta(animation, reload: false);
		};
		bool isGesture = animation.Kind == SpriteKind.Gesture;
		{
			stackPanel.Children.Add(new TextBlock
			{
				Text = isGesture ? "When should it play? (companions read this to pick it)" : "Notes (optional, for you)",
				Foreground = Muted,
				FontSize = 12.0,
				Margin = new Thickness(0.0, 10.0, 0.0, 4.0)
			});
			TextBox when = new TextBox
			{
				Text = animation.Meta.Description,
				ToolTip = isGesture ? "For example: when she says hello or goodbye to you" : "This one plays by itself (" + Describe(animation).Split('·')[0].Trim().TrimEnd('.').ToLowerInvariant() + "), so companions don't pick it. Notes here are just for you."
			};
			when.LostFocus += delegate
			{
				if (when.Text.Trim() != animation.Meta.Description)
				{
					animation.Meta.Description = when.Text.Trim();
					SaveMeta(animation, reload: true);
				}
			};
			// Closing the window straight after typing doesn't always move focus first: keep the text anyway.
			base.Closing += delegate
			{
				if (when.Text.Trim() != animation.Meta.Description)
				{
					animation.Meta.Description = when.Text.Trim();
					SaveMeta(animation, reload: false);
				}
			};
			stackPanel.Children.Add(when);
			stackPanel.Children.Add(new TextBlock
			{
				Text = isGesture ? "Sounds with it (optional; one plays at random)" : "Sounds when it starts (optional; one plays at random, at most every 30 seconds)",
				Foreground = Muted,
				FontSize = 12.0,
				Margin = new Thickness(0.0, 10.0, 0.0, 4.0)
			});
			Button soundsButton = Ui.Button(SoundsLabel(animation), "Btn.Secondary", null);
			soundsButton.HorizontalAlignment = HorizontalAlignment.Left;
			soundsButton.ToolTip = "Pick soundboard sounds that play when this animation plays. With several, one is picked at random each time. Companions are told, so they don't play the sound again.";
			soundsButton.Click += delegate
			{
				ShowSoundPicker(soundsButton, animation);
			};
			stackPanel.Children.Add(soundsButton);
		}
		border.DragOver += delegate(object _, DragEventArgs e)
		{
			e.Effects = (DroppedPictures(e).Length != 0) ? DragDropEffects.Copy : DragDropEffects.None;
			e.Handled = true;
		};
		border.Drop += delegate(object _, DragEventArgs e)
		{
			string[] files = DroppedPictures(e);
			if (files.Length != 0)
			{
				Run(() => SaveMedia(animation.Name, files, isNew: false));
			}
		};
		return border;
		void Rename()
		{
			if (!(name.Text.Trim() == animation.Name) && name.Text.Trim().Length != 0)
			{
				string newName = name.Text;
				Run(delegate
				{
					SpriteLibrary.Rename(animation, newName);
					return "Renamed to \"" + SpriteLibrary.SafeName(newName) + "\".";
				});
			}
		}
	}

	private UIElement Thumb(SpriteAnimation animation, int index)
	{
		StackPanel stackPanel = new StackPanel
		{
			Margin = new Thickness(0.0, 0.0, 8.0, 8.0)
		};
		Image image = new Image
		{
			Width = 72.0,
			Height = 88.0,
			Stretch = Stretch.Uniform,
			ToolTip = Path.GetFileName(animation.Frames[index])
		};
		try
		{
			BitmapImage bitmapImage = new BitmapImage();
			bitmapImage.BeginInit();
			bitmapImage.CacheOption = BitmapCacheOption.OnLoad;
			bitmapImage.CreateOptions = BitmapCreateOptions.IgnoreImageCache;
			bitmapImage.DecodePixelHeight = 176;
			bitmapImage.UriSource = new Uri(animation.Frames[index]);
			bitmapImage.EndInit();
			bitmapImage.Freeze();
			image.Source = bitmapImage;
		}
		catch (Exception ex) when (ex is IOException || ex is NotSupportedException || ex is ArgumentException)
		{
		}
		stackPanel.Children.Add(new Border
		{
			Background = Ui.Brush("Bg.Window"),
			CornerRadius = new CornerRadius(4.0),
			Child = image
		});
		UniformGrid uniformGrid = new UniformGrid
		{
			Columns = 2
		};
		Button button = Button("\uE76B", delegate
		{
			Move(animation, index, -1);
		});
		Button button2 = Button("\uE76C", delegate
		{
			Move(animation, index, 1);
		});
		button.IsEnabled = index > 0;
		button2.IsEnabled = index < animation.Frames.Count - 1;
		button.Margin = (button2.Margin = new Thickness(0.0, 3.0, 0.0, 0.0));
		button.Padding = (button2.Padding = new Thickness(2.0));
		button.Style = (button2.Style = Ui.Style("Btn.Icon"));
		button.FontSize = (button2.FontSize = 12.0);
		button.Width = (button2.Width = double.NaN);
		button.ToolTip = "Play this picture earlier";
		button2.ToolTip = "Play this picture later";
		uniformGrid.Children.Add(button);
		uniformGrid.Children.Add(button2);
		stackPanel.Children.Add(uniformGrid);
		return stackPanel;
	}

	private void Move(SpriteAnimation animation, int index, int delta)
	{
		List<string> list = animation.Frames.ToList();
		int num = index + delta;
		if (num < 0 || num >= list.Count)
		{
			return;
		}
		List<string> list2 = list;
		int index2 = index;
		int index3 = num;
		string value = list[num];
		string value2 = list[index];
		list2[index2] = value;
		list[index3] = value2;
		Run(delegate
		{
			SpriteLibrary.SaveFrames(root, animation.Name, list);
			return "";
		});
	}

	private void NewAnimation()
	{
		string text = Ask("Name the new animation in plain words, for example \"waving hello\", \"eating\" or \"laughing\".\nUse \"idle\", \"talking\", \"thinking\" or \"listening\" to replace one of the automatic states.");
		if (string.IsNullOrWhiteSpace(text))
		{
			return;
		}
		string[] files = PickPictures();
		if (files != null)
		{
			Run(() => SaveMedia(text, files, isNew: true));
		}
	}

	private void ImportFolder()
	{
		OpenFolderDialog openFolderDialog = new OpenFolderDialog
		{
			Title = "Choose a folder of avatar pictures or videos"
		};
		if (openFolderDialog.ShowDialog(this) == true)
		{
			string folder = openFolderDialog.FolderName;
			Run(delegate
			{
				List<string> list = SpriteLibrary.Import(folder, root);
				return (list.Count == 0) ? "No pictures or videos were found in that folder." : ("Imported: " + string.Join(", ", list) + ".");
			});
		}
	}

	/// <summary>Saves picked or dropped files into an animation: several pictures (played in file name
	/// order), or one video clip. A mix of both is refused with a plain reason.</summary>
	private string SaveMedia(string name, IReadOnlyList<string> files, bool isNew)
	{
		List<string> videos = files.Where(SpriteLibrary.IsVideo).ToList();
		string label = SpriteLibrary.SafeName(name);
		if (videos.Count > 0)
		{
			if (files.Count > 1)
			{
				throw new ArgumentException("An animation is either pictures or one video, not both. Choose a single video file, or only pictures.");
			}
			SpriteLibrary.SaveVideo(root, name, videos[0]);
			return isNew ? $"Added \"{label}\" as a video." : $"\"{label}\" now plays the video {Path.GetFileName(videos[0])}.";
		}
		SpriteLibrary.SaveFrames(root, name, files.OrderBy((string f) => Path.GetFileName(f), Comparer<string>.Create(SpriteLibrary.NaturalCompare)).ToList());
		return isNew ? $"Added \"{label}\" with {files.Count} pictures." : $"\"{label}\" now has {files.Count} pictures.";
	}

	private static string MediaPattern()
	{
		return string.Join(";", SpriteLibrary.ImageExtensions.Concat(SpriteLibrary.VideoExtensions).Select((string x) => "*" + x));
	}

	private string[]? PickPictures()
	{
		OpenFileDialog openFileDialog = new OpenFileDialog
		{
			Title = "Choose the pictures (they play in file name order), or one video clip",
			Filter = "Pictures or a video|" + MediaPattern() + "|Pictures|*.png;*.jpg;*.jpeg;*.bmp;*.gif|Videos|" + string.Join(";", SpriteLibrary.VideoExtensions.Select((string x) => "*" + x)),
			Multiselect = true
		};
		if (openFileDialog.ShowDialog(this) != true || openFileDialog.FileNames.Length == 0)
		{
			return null;
		}
		return openFileDialog.FileNames;
	}

	private static string[] DroppedPictures(DragEventArgs e)
	{
		if (!(e.Data.GetData(DataFormats.FileDrop) is string[] source))
		{
			return Array.Empty<string>();
		}
		return source.Where((string f) => SpriteLibrary.IsImage(f) || SpriteLibrary.IsVideo(f)).ToArray();
	}

	/// <summary>The soundboard's sound names (set by the main window); empty without a soundboard.</summary>
	public Func<List<string>>? SoundNames { get; set; }

	private static string SoundsLabel(SpriteAnimation animation)
	{
		List<string> list = animation.Meta.Sounds ?? new List<string>();
		return list.Count == 0 ? "No sound" : list.Count == 1 ? "Sound: " + list[0] : list.Count + " sounds: " + string.Join(", ", list.Take(3)) + (list.Count > 3 ? "…" : "");
	}

	/// <summary>A window listing every soundboard sound to tick or untick, with a search box and Clear all.</summary>
	private void ShowSoundPicker(Button anchor, SpriteAnimation animation)
	{
		List<string> names = SoundNames?.Invoke() ?? new List<string>();
		animation.Meta.Sounds ??= new List<string>();
		HashSet<string> chosen = new HashSet<string>(animation.Meta.Sounds, StringComparer.OrdinalIgnoreCase);
		// Ones picked before that are no longer on the soundboard stay listed, so they can be taken off.
		List<string> all = names.Concat(animation.Meta.Sounds.Where((string s) => !names.Contains(s, StringComparer.OrdinalIgnoreCase))).ToList();
		AquilaWindow dialog = new AquilaWindow { Title = "Aquila · Sounds for " + animation.Name, Width = 460, Height = 620, MinHeight = 360, WindowStartupLocation = WindowStartupLocation.CenterOwner, Owner = this };
		TextBox search = new TextBox { Margin = new Thickness(0, 0, 0, 8), ToolTip = "Type to filter the list" };
		StackPanel list = new StackPanel();
		TextBlock count = new TextBlock { Foreground = Muted, FontSize = 12.0, Margin = new Thickness(0, 8, 0, 0) };
		void Count() => count.Text = chosen.Count == 0 ? "No sounds picked." : chosen.Count + (chosen.Count == 1 ? " sound picked." : " sounds picked; one plays at random.");
		void Fill()
		{
			list.Children.Clear();
			string q = search.Text.Trim();
			foreach (string n in all.Where((string n) => q.Length == 0 || n.Contains(q, StringComparison.OrdinalIgnoreCase)))
			{
				string name = n;
				bool gone = !names.Contains(name, StringComparer.OrdinalIgnoreCase);
				CheckBox box = new CheckBox { Content = gone ? name + " (no longer on the soundboard)" : name, IsChecked = chosen.Contains(name), Margin = new Thickness(0, 3, 0, 3) };
				box.Click += delegate
				{
					if (box.IsChecked == true)
					{
						chosen.Add(name);
					}
					else
					{
						chosen.Remove(name);
					}
					Count();
				};
				list.Children.Add(box);
			}
			if (all.Count == 0)
			{
				list.Children.Add(new TextBlock { Text = "The soundboard has no sounds yet. Add them in Soundboard first.", TextWrapping = TextWrapping.Wrap });
			}
		}
		search.TextChanged += delegate { Fill(); };
		Fill();
		Count();
		StackPanel body = new StackPanel();
		body.Children.Add(search);
		ScrollViewer scroll = new ScrollViewer { Content = list, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Height = 380 };
		body.Children.Add(scroll);
		body.Children.Add(count);
		Button clear = Ui.Button("Clear all", "Btn.Secondary", delegate
		{
			chosen.Clear();
			Fill();
			Count();
		});
		Button cancel = Ui.Button("Cancel", "Btn.Secondary", delegate { dialog.Close(); });
		Button save = Ui.Button("Save", "Btn.Primary", delegate
		{
			// Keep the soundboard's order.
			animation.Meta.Sounds = all.Where(chosen.Contains).ToList();
			anchor.Content = SoundsLabel(animation);
			SaveMeta(animation, reload: true);
			dialog.Close();
		});
		dialog.Content = Ui.DialogScaffold("Sounds for " + animation.Name, "Tick the soundboard sounds that go with this animation. Untick one, or press Clear all, to take sounds off.", body, null, clear, cancel, save);
		dialog.ShowDialog();
	}

	private void SaveMeta(SpriteAnimation animation, bool reload)
	{
		try
		{
			SpriteLibrary.WriteMeta(animation.Folder, animation.Meta);
			if (reload)
			{
				Tester.SetAnimations(SpriteLibrary.Load(root));
				if (EditingHome)
				{
					changed();
				}
			}
			else if (EditingHome)
			{
				changed();
			}
		}
		catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
		{
			status.Text = "Could not save: " + ex.Message;
		}
	}

	private void Run(Func<string> action)
	{
		try
		{
			status.Text = action();
		}
		catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is ArgumentException)
		{
			status.Text = ex.Message;
		}
		Reload();
	}

	/// <summary>Where saved avatar profiles go (Data\avatars). Each persona can pick one in her settings.</summary>
	public string? ProfilesRoot { get; }

	/// <summary>Copies every animation here into Data\avatars\name, so it can be chosen as a persona's avatar.</summary>
	private void SaveProfile()
	{
		if (ProfilesRoot == null)
		{
			return;
		}
		string? name = Ask("Name this avatar profile, for example \"Casual look\". Aquila saves a copy of every animation here under that name. Any persona can then use it: Companions, Settings, \"Her avatar\".", "Save avatar profile", "Save profile");
		if (string.IsNullOrWhiteSpace(name))
		{
			return;
		}
		try
		{
			string safe = SpriteLibrary.SafeName(name);
			string target = Path.Combine(ProfilesRoot, safe);
			if (string.Equals(Path.GetFullPath(target).TrimEnd('\\'), Path.GetFullPath(root).TrimEnd('\\'), StringComparison.OrdinalIgnoreCase))
			{
				status.Text = "These animations already are the profile \"" + safe + "\". Changes here are saved to it as you make them.";
				return;
			}
			bool replacing = Directory.Exists(target) && Directory.EnumerateFileSystemEntries(target).Any();
			if (replacing && !AquilaDialog.Confirm(this, "Replace the profile \"" + safe + "\"?", "There's already an avatar profile with that name. Its animations will be replaced by these ones. Personas using it will show the new ones.", "Replace", "Cancel", DialogKind.Danger))
			{
				return;
			}
			Directory.CreateDirectory(ProfilesRoot);
			string incoming = target + ".saving";
			if (Directory.Exists(incoming))
			{
				Directory.Delete(incoming, recursive: true);
			}
			int files = CopyFolder(root, incoming);
			if (replacing)
			{
				string old = target + ".old";
				if (Directory.Exists(old))
				{
					Directory.Delete(old, recursive: true);
				}
				Directory.Move(target, old);
				Directory.Move(incoming, target);
				Directory.Delete(old, recursive: true);
			}
			else
			{
				if (Directory.Exists(target))
				{
					Directory.Delete(target);
				}
				Directory.Move(incoming, target);
			}
			status.Text = "Saved the profile \"" + safe + "\" (" + files + " files). Pick it for a persona in Companions, Settings, \"Her avatar\". To work on another one, use \u201CLoad profile…\u201D or \u201CNew profile…\u201D.";
		}
		catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is ArgumentException)
		{
			status.Text = "The profile wasn't saved: " + ex.Message;
		}
	}

	/// <summary>Switches this window to editing another folder (a profile, or back to the chat's avatar).</summary>
	private void EditFolder(string folder, string message)
	{
		root = folder;
		Reload();
		status.Text = message;
	}

	/// <summary>Pick a saved profile to edit (or the avatar beside the chat).</summary>
	private void LoadProfile()
	{
		if (ProfilesRoot == null)
		{
			return;
		}
		List<(string Folder, string Label)> choices = new List<(string Folder, string Label)> { (homeRoot, "The avatar beside the chat (" + Path.GetFileName(homeRoot.TrimEnd('\\')) + ")") };
		try
		{
			if (Directory.Exists(ProfilesRoot))
			{
				foreach (string dir in Directory.EnumerateDirectories(ProfilesRoot).Where((string d) => !d.EndsWith(".saving", StringComparison.OrdinalIgnoreCase) && !d.EndsWith(".old", StringComparison.OrdinalIgnoreCase)).OrderBy((string d) => d, StringComparer.OrdinalIgnoreCase))
				{
					if (!string.Equals(Path.GetFullPath(dir).TrimEnd('\\'), Path.GetFullPath(homeRoot).TrimEnd('\\'), StringComparison.OrdinalIgnoreCase))
					{
						choices.Add((dir, Path.GetFileName(dir)));
					}
				}
			}
		}
		catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
		{
			status.Text = "Couldn't list the profiles: " + ex.Message;
			return;
		}
		Window window = new AquilaWindow
		{
			Title = "Load avatar profile",
			Width = 420.0,
			SizeToContent = SizeToContent.Height,
			Owner = this,
			WindowStartupLocation = WindowStartupLocation.CenterOwner,
			Background = base.Background,
			ResizeMode = ResizeMode.NoResize
		};
		StackPanel panel = new StackPanel { Margin = new Thickness(18.0) };
		panel.Children.Add(Note(choices.Count == 1 ? "No saved profiles yet. Use \u201CSave as profile…\u201D or \u201CNew profile…\u201D first." : "Which avatar do you want to edit?", 0.0));
		ListBox listBox = new ListBox { ItemsSource = choices.Select(((string Folder, string Label) c) => c.Label).ToList(), SelectedIndex = 0, MaxHeight = 320, Margin = new Thickness(0.0, 10.0, 0.0, 0.0) };
		panel.Children.Add(listBox);
		Button open = Button("Load", delegate { window.DialogResult = true; });
		open.IsDefault = true;
		open.HorizontalAlignment = HorizontalAlignment.Right;
		open.Margin = new Thickness(0.0, 12.0, 0.0, 0.0);
		listBox.MouseDoubleClick += delegate { window.DialogResult = true; };
		panel.Children.Add(open);
		window.Content = panel;
		if (window.ShowDialog() != true || listBox.SelectedIndex < 0)
		{
			return;
		}
		(string folder, string label) = choices[listBox.SelectedIndex];
		EditFolder(folder, string.Equals(folder, homeRoot, StringComparison.OrdinalIgnoreCase)
			? "Back to the avatar beside the chat."
			: "Loaded \u201C" + label + "\u201D. Changes are saved to that profile as you make them. To show it beside a companion's chat, pick it in Companions, Settings, \u201CHer avatar\u201D.");
	}

	/// <summary>A new, named profile with the starter pictures, opened here for editing.</summary>
	private void NewProfile()
	{
		if (ProfilesRoot == null)
		{
			return;
		}
		string? name = Ask("Name the new avatar profile, for example \u201CMae evening\u201D. It starts with placeholder pictures that you can replace one animation at a time.", "New avatar profile", "Create profile");
		if (string.IsNullOrWhiteSpace(name))
		{
			return;
		}
		try
		{
			string safe = SpriteLibrary.SafeName(name);
			string target = Path.Combine(ProfilesRoot, safe);
			if (Directory.Exists(target) && Directory.EnumerateFileSystemEntries(target).Any())
			{
				status.Text = "There's already a profile called \u201C" + safe + "\u201D. Use \u201CLoad profile…\u201D to edit it, or pick another name.";
				return;
			}
			Directory.CreateDirectory(target);
			AvatarPlaceholders.EnsureIn(target);
			EditFolder(target, "Started the profile \u201C" + safe + "\u201D with placeholder pictures. Replace them with \u201CNew animation…\u201D or the buttons on each card.");
		}
		catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is ArgumentException)
		{
			status.Text = "The profile wasn't created: " + ex.Message;
		}
	}

	private static int CopyFolder(string from, string to)
	{
		Directory.CreateDirectory(to);
		int count = 0;
		foreach (string file in Directory.EnumerateFiles(from))
		{
			File.Copy(file, Path.Combine(to, Path.GetFileName(file)));
			count++;
		}
		foreach (string dir in Directory.EnumerateDirectories(from))
		{
			count += CopyFolder(dir, Path.Combine(to, Path.GetFileName(dir)));
		}
		return count;
	}

	private string? Ask(string prompt, string title = "New animation", string next = "Next: choose pictures or a video…")
	{
		Window window = new AquilaWindow
		{
			Title = title,
			Width = 460.0,
			SizeToContent = SizeToContent.Height,
			Owner = this,
			WindowStartupLocation = WindowStartupLocation.CenterOwner,
			Background = base.Background,
			ResizeMode = ResizeMode.NoResize
		};
		StackPanel stackPanel = new StackPanel
		{
			Margin = new Thickness(18.0)
		};
		stackPanel.Children.Add(Note(prompt, 0.0));
		TextBox box = new TextBox
		{
			Margin = new Thickness(0.0, 10.0, 0.0, 0.0)
		};
		stackPanel.Children.Add(box);
		Button button = Button(next, delegate
		{
			window.DialogResult = true;
		});
		button.IsDefault = true;
		button.HorizontalAlignment = HorizontalAlignment.Right;
		button.Margin = new Thickness(0.0, 12.0, 0.0, 0.0);
		stackPanel.Children.Add(button);
		window.Content = stackPanel;
		window.Loaded += delegate
		{
			box.Focus();
		};
		return (window.ShowDialog() == true) ? box.Text.Trim() : null;
	}

	private static string Describe(SpriteAnimation animation)
	{
		string text = animation.Kind switch
		{
			SpriteKind.Idle => "Plays when nothing is happening.",
			SpriteKind.Talking => "Plays while a reply is being written or spoken.",
			SpriteKind.Thinking => "Plays while the model is working on its answer.",
			SpriteKind.Listening => "Plays while you type.",
			_ => "Gesture: plays once when a reply fits it, then goes back to idle.",
		};
		return animation.IsVideo ? $"{text}  ·  video clip (plays muted)" : $"{text}  ·  {animation.Frames.Count} pictures";
	}

	private static TextBlock Note(string text, double top)
	{
		return new TextBlock
		{
			Text = text,
			TextWrapping = TextWrapping.Wrap,
			Foreground = Muted,
			FontSize = 12.0,
			Margin = new Thickness(0.0, top, 0.0, 0.0)
		};
	}

	private static TextBlock Label(string text)
	{
		return Ui.Section(text);
	}

	private static Button Button(string text, Action click)
	{
		Button button = new Button
		{
			Content = text,
			Margin = new Thickness(0.0, 0.0, 8.0, 8.0)
		};
		button.Click += delegate
		{
			click();
		};
		return button;
	}
}
