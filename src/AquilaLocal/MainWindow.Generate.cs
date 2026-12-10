using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using AquilaLocal.Companion;
using AquilaLocal.Companion.Pictures;

namespace AquilaLocal;

/// <summary>
/// The Generate screen: pick a companion (their looks go into the prompt by themselves), an action, an outfit
/// and a scene from the presets on the right (or describe your own with Custom), and make a picture or a video.
/// </summary>
public partial class MainWindow
{
	private PresetLibrary? presetLibrary;

	private PresetLibrary Presets => presetLibrary ??= new PresetLibrary(Path.Combine(store.Root, "presets"));

	// What's picked, kept while you move around the app.
	private string genAction = "";
	/// <summary>The outfit picked for each person in the picture (persona id, or "you"); nobody listed wears their usual outfit.</summary>
	private readonly Dictionary<string, string> genOutfits = new Dictionary<string, string>();

	/// <summary>Whose outfit the Outfit tiles pick right now ("" = the main person).</summary>
	private string genDressing = "";

	private const string GenYou = "you";

	/// <summary>The main person's outfit preset id, or "".</summary>
	private string genOutfit => generateFor.Length > 0 && genOutfits.TryGetValue(generateFor, out string? o) ? o : "";

	/// <summary>Who the Outfit tiles dress: the person picked for it if they're still in the picture, else the main person.</summary>
	private string DressingKey => genDressing.Length > 0 && GenPeopleKeys().Contains(genDressing) ? genDressing : generateFor;

	/// <summary>Everyone in the picture, main person first, then the others, then you.</summary>
	private List<string> GenPeopleKeys()
	{
		List<string> keys = new List<string>();
		if (generateFor.Length > 0)
		{
			keys.Add(generateFor);
		}
		keys.AddRange(generateAlso.Where((string id) => id != generateFor));
		if (genWithYou)
		{
			keys.Add(GenYou);
		}
		return keys;
	}
	private string genScene = "";
	private string genExtra = "";

	/// <summary>Dress them in their usual outfit (from their appearance card) when no outfit preset is picked.</summary>
	private bool genKeepOutfit = true;

	/// <summary>Use their reference pictures this time (null: as set in Pictures).</summary>
	private bool? genUseRefs;
	private string genMotion = "";
	private string genShot = "";
	private string genTab = PresetKinds.Action;
	private bool genVideo;
	private string genModel = "";

	private StackPanel? genEncoderRow;

	/// <summary>What was made this session, newest first.</summary>
	private readonly List<(string File, string Clip, string Who, string Prompt)> genResults = new List<(string File, string Clip, string Who, string Prompt)>();

	private bool generating;
	private bool makingTiles;
	private CancellationTokenSource? genCts;
	private string genStatusText = "";
	private bool genStatusBad;

	// The parts of the page that refill in place (so scroll positions and typing aren't lost).
	private WrapPanel? genCompanions;
	private StackPanel? genPicks;
	private WrapPanel? genTiles;
	private StackPanel? genResultsPanel;
	private TextBlock? genStatus;
	private Button? genGo;
	private Button? genStop;
	private StackPanel? genTileBanner;
	private FrameworkElement? genShotRow;
	private FrameworkElement? genMotionRow;
	private TextBox? genMotionBox;
	private readonly Dictionary<string, RadioButton> genTabs = new Dictionary<string, RadioButton>();

	private static readonly (string Key, string Label)[] Shots =
	{
		("", "Auto (suits the action)"), ("portrait", "Portrait"), ("half body", "Half body"), ("full body", "Full body"), ("scene", "Wide scene"), ("landscape", "Landscape")
	};

	private FrameworkElement GeneratePage()
	{
		if (genModel.Length == 0)
		{
			genModel = PictureModels.IsKnown(settings.Pictures.Model) ? settings.Pictures.Model : PictureModels.Fast;
		}
		List<PersonaEntry> entries = new List<PersonaEntry>();
		try
		{
			RegistryManifest m = companion.Registry.Load();
			entries = m.Personas;
			if (generateFor.Length == 0 || !entries.Any((PersonaEntry p) => p.Id == generateFor))
			{
				generateFor = current != null && current.IsCompanion && entries.Any((PersonaEntry p) => p.Id == current.PersonaId) ? current.PersonaId : (m.Active.Length > 0 ? m.Active : entries.FirstOrDefault()?.Id ?? "");
			}
		}
		catch (PersonaConfigException ex)
		{
			ShowGenStatus("Your companions couldn't be read: " + ex.Message, bad: true);
		}

		Grid layout = new Grid();
		layout.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star), MinWidth = 380 });
		layout.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(452) });

		// ---- Left: the creation menu, then what you made ----
		StackPanel left = new StackPanel { Margin = new Thickness(36, 28, 28, 36) };
		left.Children.Add(Ui.Text("Generate", "Type.Display"));
		TextBlock sub = Ui.Text("Pick who's in it (up to " + PicturePrompt.MaxPeople + " people, you included): their looks go into the prompt by themselves. The first one picked is the main person. Then pick an action, an outfit and a scene on the right.", "Type.Small");
		sub.Margin = new Thickness(0, 4, 0, 18);
		left.Children.Add(sub);

		left.Children.Add(Ui.Section("Who's in it", 0));
		genCompanions = new WrapPanel();
		left.Children.Add(genCompanions);
		if (entries.Count == 0)
		{
			left.Children.Add(Ui.Text("No companions yet. Create one first.", "Type.Small"));
		}

		left.Children.Add(Ui.Section("Make"));
		Border kindBox = new Border { Background = Ui.Brush("Surface.1"), CornerRadius = new CornerRadius(8), Padding = new Thickness(3), Width = 260, HorizontalAlignment = HorizontalAlignment.Left };
		UniformGrid kinds = new UniformGrid { Columns = 2 };
		RadioButton picture = new RadioButton { Style = Ui.Style("SegmentedTab"), Content = "Picture", GroupName = "GenKind", IsChecked = !genVideo };
		RadioButton video = new RadioButton { Style = Ui.Style("SegmentedTab"), Content = "Video (5 s)", GroupName = "GenKind", IsChecked = genVideo };
		picture.Checked += delegate { genVideo = false; ShowKindRows(); };
		video.Checked += delegate { genVideo = true; ShowKindRows(); };
		kinds.Children.Add(picture);
		kinds.Children.Add(video);
		kindBox.Child = kinds;
		left.Children.Add(kindBox);

		left.Children.Add(Ui.Section("Your picks"));
		genPicks = new StackPanel();
		left.Children.Add(genPicks);

		ComboBox shot = new ComboBox { ItemsSource = Shots.Select(((string Key, string Label) s) => s.Label).ToList(), SelectedIndex = Math.Max(0, Array.FindIndex(Shots, ((string Key, string Label) s) => s.Key == genShot)), Width = 240, HorizontalAlignment = HorizontalAlignment.Left };
		shot.SelectionChanged += delegate { genShot = Shots[Math.Max(0, shot.SelectedIndex)].Key; };
		genShotRow = Ui.Field("Shot", shot, "", 14);
		left.Children.Add(genShotRow);

		TextBox extra = new TextBox { Text = genExtra, AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, Height = 74, VerticalContentAlignment = VerticalAlignment.Top, MaxLength = GenerateRecipe.MaxExtraChars, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
		Ui.SetPlaceholder(extra, "Anything else: expression, a prop, the light, the time of day…");
		extra.TextChanged += delegate { genExtra = extra.Text; };
		left.Children.Add(Ui.Field("Extra details", extra, "Anything here wins over their usual looks, clothing included.", 14));
		CheckBox keepOutfit = new CheckBox { Content = "Wear their usual outfit", IsChecked = genKeepOutfit, Margin = new Thickness(0, 8, 0, 0), ToolTip = "Off: their everyday clothes from the appearance card are left out, so the clothes come only from Extra details or an Outfit preset. (Picking an Outfit preset always replaces them.)" };
		keepOutfit.Checked += delegate { genKeepOutfit = true; };
		keepOutfit.Unchecked += delegate { genKeepOutfit = false; };
		left.Children.Add(keepOutfit);
		CheckBox useRefs = new CheckBox { Content = "Use their reference pictures", IsChecked = genUseRefs ?? settings.Pictures.UseReferences, Margin = new Thickness(0, 6, 0, 0), ToolTip = "Keeps their face the same, but the picture engine also tends to copy the clothes in those pictures. Turn it off, or use reference pictures that show the outfit you want." };
		useRefs.Checked += delegate { genUseRefs = true; };
		useRefs.Unchecked += delegate { genUseRefs = false; };
		left.Children.Add(useRefs);

		genMotionBox = new TextBox { Text = genMotion, MaxLength = VideoRequest.MaxMotionChars };
		genMotionBox.TextChanged += delegate { genMotion = genMotionBox.Text; };
		genMotionRow = Ui.Field("What happens in the video", genMotionBox, "Leave empty to use the action's own movement.", 14);
		left.Children.Add(genMotionRow);

		ComboBox model = new ComboBox { ItemsSource = PictureModels.All.Select(m => m.Label).ToList(), SelectedIndex = PictureModels.IndexOf(genModel), Width = 300, HorizontalAlignment = HorizontalAlignment.Left };
		model.SelectionChanged += delegate
		{
			genModel = PictureModels.All[Math.Max(0, model.SelectedIndex)].Key;
			if (genEncoderRow != null)
			{
				genEncoderRow.Visibility = genModel == PictureModels.Fast ? Visibility.Visible : Visibility.Collapsed;
			}
		};
		left.Children.Add(Ui.Field("Picture engine", model, "Fast takes about 15 seconds. Best quality takes about a minute and pauses the chat model while it draws. Anime takes about 16 seconds, pauses the chat model too, draws anime only without censoring bodies, and can't use reference pictures.", 14));
		ComboBox encoder = new ComboBox { ItemsSource = KleinEncoders.All.Select(e => e.Label).ToList(), Width = 300, HorizontalAlignment = HorizontalAlignment.Left };
		encoder.SelectedIndex = Math.Max(0, KleinEncoders.All.ToList().FindIndex(e => e.Key == settings.Pictures.KleinEncoder));
		encoder.SelectionChanged += delegate
		{
			string key = KleinEncoders.All[Math.Max(0, encoder.SelectedIndex)].Key;
			if (key == settings.Pictures.KleinEncoder)
			{
				return;
			}
			settings.Pictures.KleinEncoder = key;
			try
			{
				store.SaveSettings(settings);
			}
			catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is ArgumentException)
			{
				ShowGenStatus("The choice couldn't be saved: " + ex.Message, bad: true);
			}
			(bool ready, string problem) = PictureDrawer.Kit.Check(PictureModels.Fast);
			if (!ready)
			{
				ShowGenStatus(problem, bad: true);
			}
		};
		StackPanel encoderRow = Ui.Field("Text encoder (fast engine)", encoder, "How the fast engine reads the prompt. Uncensored has its refusal training removed; 8-bit is recommended.", 10);
		encoderRow.Visibility = genModel == PictureModels.Fast ? Visibility.Visible : Visibility.Collapsed;
		left.Children.Add(encoderRow);
		genEncoderRow = encoderRow;

		StackPanel go = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 20, 0, 0) };
		genGo = Ui.Button(Ui.IconLabel("", "Generate"), "Btn.Large", delegate { _ = GenerateAsync(); });
		genStop = Ui.Button("Stop", "Btn.Secondary", delegate { genCts?.Cancel(); });
		genStop.Margin = new Thickness(10, 0, 0, 0);
		go.Children.Add(genGo);
		go.Children.Add(genStop);
		left.Children.Add(go);
		CheckBox perPerson = new CheckBox { Content = "Separate prompt for each person (anime, unusual skin colours)", IsChecked = settings.Pictures.PerPersonColours, Margin = new Thickness(0, 10, 0, 0), ToolTip = "On: when a woman and a man are in an anime picture and only one has an unusual skin colour (red, blue, purple…), each gets their own prompt, so the colour stays on the right person. Slower (about 35 s), and the action between them can come out looser. Off: the old way, one prompt for the whole picture. Applies to every picture, including the ones your companions make." };
		perPerson.Click += delegate
		{
			settings.Pictures.PerPersonColours = perPerson.IsChecked == true;
			try
			{
				store.SaveSettings(settings);
			}
			catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is ArgumentException)
			{
				ShowGenStatus("The choice couldn't be saved: " + ex.Message, bad: true);
			}
		};
		left.Children.Add(perPerson);
		CheckBox review = new CheckBox { Content = "Let me check the prompt before it's drawn", IsChecked = settings.Pictures.ReviewPrompt, Margin = new Thickness(0, 10, 0, 0), ToolTip = "After the prompt is written from your picks, it's shown to you: change any words, have it written again, then press Draw it. Nothing is drawn until you do." };
		review.Click += delegate
		{
			settings.Pictures.ReviewPrompt = review.IsChecked == true;
			try
			{
				store.SaveSettings(settings);
			}
			catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is ArgumentException)
			{
				ShowGenStatus("The choice couldn't be saved: " + ex.Message, bad: true);
			}
		};
		left.Children.Add(review);
		genStatus = new TextBlock { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 10, 0, 0), FontSize = 13 };
		left.Children.Add(genStatus);

		genResultsPanel = new StackPanel { Margin = new Thickness(0, 22, 0, 0) };
		left.Children.Add(genResultsPanel);

		ScrollViewer leftScroll = new ScrollViewer { Content = left, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
		layout.Children.Add(leftScroll);

		// ---- Right: the presets ----
		DockPanel right = new DockPanel { Margin = new Thickness(18, 28, 18, 0) };
		Border tabBox = new Border { Background = Ui.Brush("Surface.1"), CornerRadius = new CornerRadius(8), Padding = new Thickness(3), Margin = new Thickness(0, 0, 0, 12) };
		UniformGrid tabs = new UniformGrid { Columns = 3 };
		genTabs.Clear();
		foreach (string kind in PresetKinds.All)
		{
			string k = kind;
			RadioButton tab = new RadioButton { Style = Ui.Style("SegmentedTab"), Content = PresetKinds.Label(k), GroupName = "GenTabs", IsChecked = genTab == k };
			tab.Checked += delegate
			{
				genTab = k;
				FillTiles();
			};
			genTabs[k] = tab;
			tabs.Children.Add(tab);
		}
		tabBox.Child = tabs;
		DockPanel.SetDock(tabBox, Dock.Top);
		right.Children.Add(tabBox);
		Button styleLink = Ui.Button(Ui.IconLabel("\uE790", "Picture style…"), "Btn.Secondary", delegate { OpenTileStyle(); });
		styleLink.ToolTip = "Who's in these small pictures and how they're drawn, with a test";
		styleLink.HorizontalAlignment = HorizontalAlignment.Right;
		styleLink.Margin = new Thickness(0, 0, 0, 8);
		DockPanel.SetDock(styleLink, Dock.Top);
		right.Children.Add(styleLink);
		genTileBanner = new StackPanel();
		DockPanel.SetDock(genTileBanner, Dock.Top);
		right.Children.Add(genTileBanner);
		genTiles = new WrapPanel { Margin = new Thickness(0, 0, 0, 24) };
		right.Children.Add(new ScrollViewer { Content = genTiles, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled });
		Border rightPane = new Border { Background = Ui.Brush("Bg.Sidebar"), BorderBrush = Ui.Brush("Stroke.Subtle"), BorderThickness = new Thickness(1, 0, 0, 0), Child = right };
		Grid.SetColumn(rightPane, 1);
		layout.Children.Add(rightPane);

		FillCompanions(entries);
		FillPicks();
		FillTiles();
		FillResults();
		ShowKindRows();
		ShowGenStatus(genStatusText, genStatusBad);
		return layout;
	}

	private void ShowKindRows()
	{
		if (genShotRow != null)
		{
			genShotRow.Visibility = genVideo ? Visibility.Collapsed : Visibility.Visible;
		}
		if (genMotionRow != null)
		{
			genMotionRow.Visibility = genVideo ? Visibility.Visible : Visibility.Collapsed;
		}
		if (genMotionBox != null)
		{
			try
			{
				Ui.SetPlaceholder(genMotionBox, Recipe().Motion(""));
			}
			catch (PersonaConfigException)
			{
			}
		}
	}

	private void ShowGenStatus(string text, bool bad = false)
	{
		genStatusText = text;
		genStatusBad = bad;
		if (genStatus != null)
		{
			genStatus.Text = text;
			genStatus.Foreground = Ui.Brush(bad ? "Danger" : "Text.Secondary");
			genStatus.Visibility = text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
		}
		if (genGo != null)
		{
			genGo.IsEnabled = !generating && !makingTiles;
		}
		if (genStop != null)
		{
			genStop.Visibility = generating || makingTiles ? Visibility.Visible : Visibility.Collapsed;
		}
	}

	private string GenderOf(string personaId)
	{
		try
		{
			return companion.Registry.LoadConfig(personaId).Gender;
		}
		catch (PersonaConfigException)
		{
			return Genders.Female;
		}
	}

	/// <summary>How many people are picked for the picture (companions and you).</summary>
	private int GenPeopleCount => (generateFor.Length > 0 ? 1 : 0) + generateAlso.Count + (genWithYou ? 1 : 0);

	private void FillCompanions(List<PersonaEntry> entries)
	{
		if (genCompanions == null)
		{
			return;
		}
		genCompanions.Children.Clear();
		foreach (PersonaEntry entry in entries)
		{
			PersonaEntry e = entry;
			bool on = e.Id == generateFor;
			bool also = !on && generateAlso.Contains(e.Id);
			Button chip = PersonChip(e.Name, companion.ProfilePicture(e.Id), on, also,
				on ? e.Name + " is the main person: the outfit and action are theirs. Click to take them out." : also ? e.Name + " is in the picture too. Click to take them out, right-click to make them the main person." : "Click to put " + e.Name + " in the picture (up to " + PicturePrompt.MaxPeople + " people, you included).");
			chip.MouseRightButtonUp += delegate(object sender, System.Windows.Input.MouseButtonEventArgs args)
			{
				args.Handled = true;
				if (!also)
				{
					return;
				}
				// Make them the main person; the old main one stays in the picture.
				generateAlso.Remove(e.Id);
				if (generateFor.Length > 0)
				{
					generateAlso.Insert(0, generateFor);
				}
				generateFor = e.Id;
				FillCompanions(entries);
				FillTiles();
			};
			chip.Click += delegate
			{
				if (on)
				{
					generateFor = generateAlso.Count > 0 ? generateAlso[0] : "";
					if (generateAlso.Count > 0)
					{
						generateAlso.RemoveAt(0);
					}
					FillTiles();
				}
				else if (also)
				{
					generateAlso.Remove(e.Id);
				}
				else if (GenPeopleCount >= PicturePrompt.MaxPeople)
				{
					ShowGenStatus("Up to " + PicturePrompt.MaxPeople + " people in one picture, so each one stays recognisable. Take someone out first.", bad: true);
					return;
				}
				else if (generateFor.Length == 0)
				{
					generateFor = e.Id;
					FillTiles();
				}
				else
				{
					generateAlso.Add(e.Id);
				}
				ShowGenStatus("", bad: false);
				FillCompanions(entries);
			};
			genCompanions.Children.Add(chip);
		}
		string userName = UserNameForCompanions();
		Button you = PersonChip(userName == "You" ? "You" : userName + " (you)", YourPicture(), false, genWithYou,
			genWithYou ? "You're in the picture, drawn from how you look under About you. Click to take yourself out." : "Click to put yourself in the picture too (drawn from how you look under About you).");
		you.Click += delegate
		{
			if (!genWithYou && GenPeopleCount >= PicturePrompt.MaxPeople)
			{
				ShowGenStatus("Up to " + PicturePrompt.MaxPeople + " people in one picture, so each one stays recognisable. Take someone out first.", bad: true);
				return;
			}
			genWithYou = !genWithYou;
			ShowGenStatus("", bad: false);
			FillCompanions(entries);
		};
		genCompanions.Children.Add(you);
		// One outfit row per person in the picture.
		FillPicks();
	}

	private Button PersonChip(string name, ImageSource? pic, bool main, bool also, string tip)
	{
		Grid face = new Grid { Width = 34, Height = 34, Margin = new Thickness(0, 0, 10, 0) };
		face.Children.Add(new System.Windows.Shapes.Ellipse { Fill = Ui.Brush("Accent.Subtle") });
		face.Children.Add(new TextBlock { Text = name.Length > 0 ? char.ToUpperInvariant(name[0]).ToString() : "?", Foreground = Ui.Brush("Accent"), FontWeight = FontWeights.SemiBold, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center });
		if (pic != null)
		{
			face.Children.Add(new System.Windows.Shapes.Ellipse { Fill = new ImageBrush(pic) { Stretch = Stretch.UniformToFill } });
		}
		StackPanel content = new StackPanel { Orientation = Orientation.Horizontal };
		content.Children.Add(face);
		content.Children.Add(new TextBlock { Text = name, VerticalAlignment = VerticalAlignment.Center, FontWeight = main ? FontWeights.SemiBold : FontWeights.Normal });
		if (also)
		{
			content.Children.Add(new TextBlock { Text = " ✓", VerticalAlignment = VerticalAlignment.Center, Foreground = Ui.Brush("Accent"), FontWeight = FontWeights.SemiBold });
		}
		Button chip = new Button
		{
			Style = Ui.Style("Btn.Secondary"),
			Content = content,
			Padding = new Thickness(6, 6, 16, 6),
			Margin = new Thickness(0, 0, 8, 8),
			BorderBrush = main || also ? Ui.Brush("Accent") : Ui.Brush("Stroke.Default"),
			BorderThickness = new Thickness(main ? 2 : 1),
			Background = main ? Ui.Brush("Accent.Subtle") : Ui.Brush("Surface.2"),
			ToolTip = tip
		};
		Ui.SetRadius(chip, new CornerRadius(24));
		return chip;
	}

	/// <summary>Someone's looks with the outfit picked for them (instead of their usual one), or as they are.</summary>
	private static string WearingLine(string looks, GenPreset? outfit, string gender) =>
		outfit == null ? looks : looks.Trim().TrimEnd('.') + ". Wearing " + outfit.Prompt.Trim().TrimEnd('.') + " (instead of " + (gender.Length == 0 ? "their" : Genders.Possessive(gender)) + " usual outfit).";

	/// <summary>You, for a picture on the Generate screen: your name, how you look (About you) and your About you picture as a reference file, if any.</summary>
	private (string Name, string Looks, string Reference) YouForPicture()
	{
		AboutYou about = companion.LoadAboutYou();
		string name = about.Nickname.Trim().Length > 0 ? about.Nickname.Trim() : UserNameForCompanions();
		string looks = about.Appearance.Trim().Length > 0 ? about.Appearance.Trim() : "an adult, looks not described";
		string reference = "";
		try
		{
			Attachment? pic = companion.AboutYouPicture();
			if (pic != null && pic.Kind == "image" && pic.Base64.Length > 0)
			{
				string ext = pic.MimeType.Contains("png") ? ".png" : pic.MimeType.Contains("webp") ? ".webp" : ".jpg";
				string folder = Path.Combine(store.Root, "pictures", "tmp");
				Directory.CreateDirectory(folder);
				reference = Path.Combine(folder, "you-reference" + ext);
				File.WriteAllBytes(reference, Convert.FromBase64String(pic.Base64));
			}
		}
		catch (Exception ex) when (ex is PersonaConfigException || ex is IOException || ex is FormatException || ex is UnauthorizedAccessException)
		{
			reference = "";
		}
		return (name, looks, reference);
	}

	private GenerateRecipe Recipe()
	{
		return new GenerateRecipe(Presets.Find(genAction), Presets.Find(genOutfit), Presets.Find(genScene), genExtra, genShot);
	}

	private void FillPicks()
	{
		if (genPicks == null)
		{
			return;
		}
		genPicks.Children.Clear();
		GenPreset? a = null, o = null, s = null;
		try
		{
			a = Presets.Find(genAction);
			o = Presets.Find(genOutfit);
			s = Presets.Find(genScene);
		}
		catch (PersonaConfigException ex)
		{
			ShowGenStatus(ex.Message, bad: true);
		}
		genPicks.Children.Add(PickRow(PresetKinds.Action, "", a, "Natural and relaxed", delegate { genAction = ""; }));
		List<string> keys = GenPeopleKeys();
		if (keys.Count <= 1)
		{
			genPicks.Children.Add(PickRow(PresetKinds.Outfit, "", o, "Their usual outfit", delegate { genOutfits.Remove(generateFor); }));
		}
		else
		{
			// One outfit row per person: click a row, then an outfit on the right dresses that person.
			string dressing = DressingKey;
			foreach (string key in keys)
			{
				string k = key;
				GenPreset? theirs = null;
				try
				{
					theirs = genOutfits.TryGetValue(k, out string? id) ? Presets.Find(id) : null;
				}
				catch (PersonaConfigException)
				{
				}
				string who = k == GenYou ? "You" : NameOfPersona(k);
				genPicks.Children.Add(PickRow(PresetKinds.Outfit, "", theirs, "usual outfit", delegate { genOutfits.Remove(k); }, who, k == dressing, delegate { genDressing = k; FillPicks(); FillTiles(); }));
			}
		}
		genPicks.Children.Add(PickRow(PresetKinds.Scene, "", s, "Wherever suits it", delegate { genScene = ""; }));
	}

	/// <summary>One pick: its kind, what's chosen (or the default), a ✕ to clear it; clicking shows that kind's presets.</summary>
	private FrameworkElement PickRow(string kind, string glyph, GenPreset? chosen, string none, Action clear, string who = "", bool dressing = false, Action? select = null)
	{
		Grid row = new Grid();
		row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
		row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
		StackPanel words = new StackPanel { Orientation = Orientation.Horizontal };
		TextBlock icon = Ui.Icon(glyph, 15, chosen != null ? "Accent" : "Text.Tertiary");
		icon.Width = 24;
		words.Children.Add(icon);
		words.Children.Add(new TextBlock { Text = PresetKinds.Label(kind), Width = 70, VerticalAlignment = VerticalAlignment.Center, Foreground = Ui.Brush("Text.Secondary") });
		if (who.Length > 0)
		{
			words.Children.Add(new TextBlock { Text = who + ": ", VerticalAlignment = VerticalAlignment.Center, FontWeight = dressing ? FontWeights.SemiBold : FontWeights.Normal, Foreground = Ui.Brush(dressing ? "Accent" : "Text.Secondary") });
		}
		words.Children.Add(new TextBlock { Text = chosen?.Name ?? none, VerticalAlignment = VerticalAlignment.Center, FontWeight = chosen != null ? FontWeights.SemiBold : FontWeights.Normal, Foreground = Ui.Brush(chosen != null ? "Text.Primary" : "Text.Tertiary"), TextTrimming = TextTrimming.CharacterEllipsis });
		Button pick = new Button { Style = Ui.Style("Btn.Menu"), Content = words, Height = 40, MinHeight = 40, ToolTip = "Choose a " + PresetKinds.Label(kind).ToLowerInvariant() + " on the right" };
		if (who.Length > 0)
		{
			pick.ToolTip = dressing ? "Outfits you pick on the right now dress " + who : "Click, then pick an outfit on the right for " + who;
		}
		pick.Click += delegate
		{
			select?.Invoke();
			if (genTabs.TryGetValue(kind, out RadioButton? tab))
			{
				tab.IsChecked = true;
			}
		};
		row.Children.Add(pick);
		if (chosen != null)
		{
			Button x = Ui.IconButton("", "Clear", delegate
			{
				clear();
				FillPicks();
				FillTiles();
				ShowKindRows();
			});
			x.FontSize = 11;
			Grid.SetColumn(x, 1);
			row.Children.Add(x);
		}
		return new Border { Background = Ui.Brush("Surface.1"), CornerRadius = new CornerRadius(8), Margin = new Thickness(0, 0, 0, 6), Child = row, MaxWidth = 520, HorizontalAlignment = HorizontalAlignment.Stretch, BorderBrush = Ui.Brush("Accent"), BorderThickness = new Thickness(dressing ? 1.5 : 0) };
	}

	private string NameOfPersona(string personaId)
	{
		try
		{
			return companion.Registry.LoadConfig(personaId).Name;
		}
		catch (PersonaConfigException)
		{
			return personaId;
		}
	}

	private string ChosenFor(string kind) => kind == PresetKinds.Action ? genAction : kind == PresetKinds.Outfit ? (genOutfits.TryGetValue(DressingKey, out string? o) ? o : "") : genScene;

	private void Choose(string kind, string id)
	{
		bool same = ChosenFor(kind) == id;
		string value = same ? "" : id;
		if (kind == PresetKinds.Action)
		{
			genAction = value;
		}
		else if (kind == PresetKinds.Outfit)
		{
			string key = DressingKey;
			if (value.Length == 0)
			{
				genOutfits.Remove(key);
			}
			else if (key.Length > 0)
			{
				genOutfits[key] = value;
			}
		}
		else
		{
			genScene = value;
		}
		FillPicks();
		FillTiles();
		ShowKindRows();
	}

	private void FillTiles()
	{
		if (genTiles == null || genTileBanner == null)
		{
			return;
		}
		genTiles.Children.Clear();
		genTileBanner.Children.Clear();
		List<GenPreset> presets;
		List<GenPreset> missingHere;
		int missing;
		try
		{
			// Outfits fit whoever they dress (you: any); the rest fit the main person.
			string fitFor = genTab == PresetKinds.Outfit ? DressingKey : generateFor;
			string gender = fitFor.Length > 0 && fitFor != GenYou ? GenderOf(fitFor) : "";
			presets = Presets.Load(genTab).Where((GenPreset p) => gender.Length == 0 || p.Fits(gender)).ToList();
			// One tab at a time: only this tab's missing pictures are offered.
			missingHere = Presets.MissingTiles().Where((GenPreset p) => p.Kind == genTab).ToList();
			missing = missingHere.Count;
		}
		catch (PersonaConfigException ex)
		{
			genTileBanner.Children.Add(Ui.Text(ex.Message, "Type.Small"));
			return;
		}
		if (missing > 0 || makingTiles)
		{
			Border banner = new Border { Background = Ui.Brush("Accent.Subtle"), BorderBrush = Ui.Brush("Accent.SubtleStroke"), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(8), Padding = new Thickness(12, 10, 12, 10), Margin = new Thickness(0, 0, 0, 12) };
			StackPanel b = new StackPanel();
			if (makingTiles)
			{
				b.Children.Add(Ui.Text("Making the preset pictures… They appear here as they're done. You can stop any time and carry on later.", "Type.Small"));
			}
			else
			{
				int minutes = Math.Max(1, (int)Math.Ceiling(missing * 12 / 60.0));
				string what = PresetKinds.Label(genTab).ToLowerInvariant();
				b.Children.Add(Ui.Text(missing + " " + what + " picture" + (missing == 1 ? " hasn't" : "s haven't") + " been made yet. Your picture engine makes them once, on this computer (about " + minutes + " minute" + (minutes == 1 ? "" : "s") + "). The other tabs have their own button.", "Type.Small"));
				Button make = Ui.Button(Ui.IconLabel("", "Make the " + what + " pictures"), "Btn.Primary", delegate { _ = MakeTilesAsync(missingHere); });
				make.HorizontalAlignment = HorizontalAlignment.Left;
				make.Margin = new Thickness(0, 8, 0, 0);
				make.IsEnabled = !generating;
				b.Children.Add(make);
			}
			banner.Child = b;
			genTileBanner.Children.Add(banner);
		}
		genTiles.Children.Add(CustomTile(genTab));
		string chosen = ChosenFor(genTab);
		foreach (GenPreset p in presets)
		{
			genTiles.Children.Add(Tile(p, p.Id == chosen));
		}
	}

	private const double TileWidth = 128.0;
	private const double TileHeight = 160.0;

	private Button TileButton(UIElement face, string name, bool on, string tip)
	{
		Border frame = new Border
		{
			Width = TileWidth,
			Height = TileHeight,
			CornerRadius = new CornerRadius(10),
			BorderThickness = new Thickness(on ? 3 : 1),
			BorderBrush = on ? Ui.Brush("Accent") : Ui.Brush("Stroke.Subtle"),
			Background = Ui.Brush("Surface.2"),
			Child = face,
			ClipToBounds = true
		};
		StackPanel content = new StackPanel();
		content.Children.Add(frame);
		content.Children.Add(new TextBlock { Text = name, Width = TileWidth, TextAlignment = TextAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(0, 6, 0, 0), FontSize = 13, FontWeight = on ? FontWeights.SemiBold : FontWeights.Normal, Foreground = Ui.Brush(on ? "Text.Primary" : "Text.Secondary") });
		Button b = new Button { Style = Ui.Style("Btn.Ghost"), Content = content, Padding = new Thickness(0), Margin = new Thickness(0, 0, 10, 14), MinHeight = 0, ToolTip = tip };
		Ui.SetRadius(b, new CornerRadius(10));
		return b;
	}

	private Button Tile(GenPreset p, bool on)
	{
		Grid face = new Grid();
		ImageSource? picture = TilePicture(TilePathOrNone(p.Id));
		if (picture != null)
		{
			face.Children.Add(new Border { CornerRadius = new CornerRadius(8), Background = new ImageBrush(picture) { Stretch = Stretch.UniformToFill } });
		}
		else
		{
			string glyph = p.Kind == PresetKinds.Action ? "" : p.Kind == PresetKinds.Outfit ? "" : "";
			face.Children.Add(Ui.Icon(glyph, 30, "Text.Tertiary"));
		}
		if (on)
		{
			Border check = new Border { Width = 24, Height = 24, CornerRadius = new CornerRadius(12), Background = Ui.Brush("Accent"), HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 6, 6, 0), Child = Ui.Icon("", 12, "Accent.On") };
			face.Children.Add(check);
		}
		// Top left: draw just this one picture (again).
		Button redraw = new Button
		{
			Style = Ui.Style("Btn.Icon"),
			Content = Ui.Icon("\uE72C", 12),
			Width = 26,
			Height = 26,
			Background = new SolidColorBrush(Color.FromArgb(0xCC, 0x0B, 0x12, 0x19)),
			Foreground = Brushes.White,
			HorizontalAlignment = HorizontalAlignment.Left,
			VerticalAlignment = VerticalAlignment.Top,
			Margin = new Thickness(6, 6, 0, 0),
			ToolTip = picture != null ? "Draw this picture again" : "Make this picture",
			IsEnabled = !makingTiles && !generating && !busy
		};
		Ui.SetRadius(redraw, new CornerRadius(13));
		redraw.Click += delegate(object _, RoutedEventArgs e)
		{
			e.Handled = true;
			_ = MakeTilesAsync(new List<GenPreset> { p });
		};
		face.Children.Add(redraw);
		Button b = TileButton(face, p.Name, on, (on ? "Picked (click again to unpick): " : "") + p.Prompt + "\n\nRight-click to edit or remove it.");
		b.Click += delegate { Choose(p.Kind, p.Id); };
		ContextMenu menu = new ContextMenu();
		MenuItem edit = new MenuItem { Header = "Edit…", Icon = Ui.Icon("\uE70F", 14) };
		edit.Click += delegate { EditPreset(p); };
		menu.Items.Add(edit);
		MenuItem remove = new MenuItem { Header = "Remove this preset", Icon = Ui.Icon("\uE74D", 14, "Danger"), Foreground = Ui.Brush("Danger") };
		remove.Click += delegate
		{
			string message = p.Custom
				? "Remove “" + p.Name + "” and its picture? This can't be undone."
				: "Remove “" + p.Name + "” from the list? It's one of the built-in presets, so you can bring it back any time (right-click Custom).";
			if (!AquilaDialog.Confirm(this, "Remove preset", message, "Remove", "Cancel", DialogKind.Danger))
			{
				return;
			}
			try
			{
				Presets.Remove(p.Id);
				if (ChosenFor(p.Kind) == p.Id)
				{
					Choose(p.Kind, p.Id);
				}
			}
			catch (Exception ex) when (ex is PersonaConfigException || ex is IOException || ex is UnauthorizedAccessException)
			{
				ShowGenStatus("The preset wasn't removed: " + ex.Message, bad: true);
			}
			FillTiles();
		};
		menu.Items.Add(remove);
		b.ContextMenu = menu;
		return b;
	}

	/// <summary>Edit on a preset: its words and its picture's prompt; draws its picture again when asked.</summary>
	private void EditPreset(GenPreset p)
	{
		CustomPresetWindow window = new CustomPresetWindow(Presets, p.Kind, p, TilePromptWriter()) { Owner = this };
		if (window.ShowDialog() == true && window.Added != null)
		{
			FillTiles();
			if (window.DrawPicture)
			{
				_ = MakeTilesAsync(new List<GenPreset> { window.Added });
			}
		}
	}

	/// <summary>The chat model writing a preset picture's prompt from the standard one (null while no model is loaded).</summary>
	private Func<string, string, CancellationToken, Task<string>>? TilePromptWriter()
	{
		if (!engine.Ready)
		{
			return null;
		}
		return async (string standard, string framing, CancellationToken ct) =>
		{
			if (!engine.Ready)
			{
				throw new InvalidOperationException("the chat model isn't loaded.");
			}
			string model = Presets.Style.Engine;
			return await WritePicturePromptAsync(new PictureRequest("A small preview picture for a preset: " + standard, false, framing), "", null, null, false, "", ct, Genders.Female, model);
		};
	}

	private Button CustomTile(string kind)
	{
		StackPanel face = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
		face.Children.Add(Ui.Icon("", 26, "Accent"));
		face.Children.Add(new TextBlock { Text = "Describe your own", FontSize = 12, Foreground = Ui.Brush("Text.Secondary"), Margin = new Thickness(0, 8, 0, 0), HorizontalAlignment = HorizontalAlignment.Center });
		Button b = TileButton(face, "Custom", false, "Add your own " + PresetKinds.Label(kind).ToLowerInvariant());
		((Border)((StackPanel)b.Content).Children[0]).BorderBrush = Ui.Brush("Accent.SubtleStroke");
		b.Click += delegate
		{
			CustomPresetWindow window = new CustomPresetWindow(Presets, kind, null, TilePromptWriter()) { Owner = this };
			if (window.ShowDialog() == true && window.Added != null)
			{
				Choose(kind, window.Added.Id);
				if (window.DrawPicture)
				{
					_ = MakeTilesAsync(new List<GenPreset> { window.Added });
				}
			}
		};
		List<GenPreset> removed;
		try
		{
			removed = Presets.Removed(kind);
		}
		catch (PersonaConfigException)
		{
			removed = new List<GenPreset>();
		}
		if (removed.Count > 0)
		{
			ContextMenu menu = new ContextMenu();
			MenuItem all = new MenuItem { Header = "Bring back all " + removed.Count + " removed" };
			all.Click += delegate { RestorePresets(removed.Select((GenPreset r) => r.Id)); };
			menu.Items.Add(all);
			menu.Items.Add(new Separator());
			foreach (GenPreset r in removed)
			{
				MenuItem one = new MenuItem { Header = "Bring back “" + r.Name + "”" };
				one.Click += delegate { RestorePresets(new[] { r.Id }); };
				menu.Items.Add(one);
			}
			b.ContextMenu = menu;
			b.ToolTip += "\n\nRight-click to bring back presets you removed.";
		}
		return b;
	}

	private void RestorePresets(IEnumerable<string> ids)
	{
		try
		{
			Presets.Restore(ids);
		}
		catch (Exception ex) when (ex is PersonaConfigException || ex is IOException || ex is UnauthorizedAccessException)
		{
			ShowGenStatus("The presets weren't brought back: " + ex.Message, bad: true);
		}
		FillTiles();
	}

	/// <summary>A small picture read into memory (the file isn't kept open), or null.</summary>
	private static ImageSource? TilePicture(string path)
	{
		if (!File.Exists(path))
		{
			return null;
		}
		try
		{
			BitmapImage image = new BitmapImage();
			image.BeginInit();
			image.CacheOption = BitmapCacheOption.OnLoad;
			image.StreamSource = new MemoryStream(File.ReadAllBytes(path));
			image.DecodePixelWidth = 256;
			image.EndInit();
			image.Freeze();
			return image;
		}
		catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is NotSupportedException || ex is ArgumentException || ex is FileFormatException)
		{
			return null;
		}
	}

	/// <summary>Makes the presets' small pictures (all missing ones, or just these).</summary>
	private Task MakeTilesAsync(List<GenPreset>? only = null)
	{
		List<TileJob> jobs;
		try
		{
			jobs = (only ?? Presets.MissingTiles()).Select((GenPreset p) => Presets.TileJobFor(p)).ToList();
		}
		catch (PersonaConfigException ex)
		{
			ShowGenStatus(ex.Message, bad: true);
			return Task.CompletedTask;
		}
		return RunTilesAsync(jobs, FillTiles, ShowGenStatus);
	}

	/// <summary>A small picture's file, or "" when the picture style file can't be read (the page says why).</summary>
	private string TilePathOrNone(string id)
	{
		try
		{
			return Presets.StyledTilePath(id);
		}
		catch (PersonaConfigException)
		{
			return "";
		}
	}

	/// <summary>Picture style: who's in the small choice pictures and how they're drawn, with a test picture.</summary>
	private void OpenTileStyle()
	{
		if (makingTiles || generating || busy)
		{
			Notice("Wait for the pictures or the reply to finish, then open Picture style.");
			return;
		}
		TileStyleWindow window;
		try
		{
			window = new TileStyleWindow(Presets, DrawStyleTestAsync) { Owner = this };
		}
		catch (PersonaConfigException ex)
		{
			Notice(ex.Message);
			return;
		}
		string before = Presets.Style.Folder;
		window.ShowDialog();
		if (window.Saved)
		{
			RefreshPage();
			if (Presets.Style.Folder != before)
			{
				_ = RestyleOwnTilePromptsAsync();
			}
		}
	}

	/// <summary>
	/// Presets with their own picture prompt (often written by the AI) still describe the old look after a style
	/// change; the chat model rewrites them for the new style, keeping each one's pose and details.
	/// </summary>
	private async Task RestyleOwnTilePromptsAsync()
	{
		List<GenPreset> own;
		try
		{
			own = Presets.Load().Where((GenPreset p) => p.Tile.Trim().Length > 0).ToList();
		}
		catch (PersonaConfigException ex)
		{
			Notice(ex.Message);
			return;
		}
		if (own.Count == 0)
		{
			return;
		}
		string names = string.Join(", ", own.Select((GenPreset p) => p.Name).Take(8)) + (own.Count > 8 ? " and " + (own.Count - 8) + " more" : "");
		Func<string, string, CancellationToken, Task<string>>? writer = TilePromptWriter();
		if (writer == null)
		{
			Notice(own.Count + (own.Count == 1 ? " preset has its own picture prompt" : " presets have their own picture prompts") + " written for the old style (" + names + "), so " + (own.Count == 1 ? "it keeps" : "they keep") + " the old look. Load the chat model, then right-click each one, choose Edit and press Write it with AI. Or clear its prompt there to use the standard one.");
			return;
		}
		if (!AquilaDialog.Confirm(this, "Update their own picture prompts too?", own.Count + (own.Count == 1 ? " preset has its own picture prompt" : " presets have their own picture prompts") + " (" + names + "), still describing the old look. The chat model can rewrite " + (own.Count == 1 ? "it" : "them") + " for the new style, keeping each one's pose and details. Then " + (own.Count == 1 ? "its picture is" : "their pictures are") + " drawn again in the new style.", "Rewrite them", "Keep them as they are"))
		{
			return;
		}
		if (makingTiles || generating || busy)
		{
			Notice("Something else is being made right now. Change the style again later, or edit those presets one by one.");
			return;
		}
		makingTiles = true;
		int done = 0;
		List<GenPreset> redraw = new List<GenPreset>();
		try
		{
			foreach (GenPreset p in own)
			{
				ShowGenStatus("Rewriting picture prompts for the new style… " + (done + 1) + " of " + own.Count + " (" + p.Name + ")", bad: false);
				string standard = PresetLibrary.TilePrompt(p, Presets.Style) + " Keep the pose, action, other people and details from its earlier prompt, but take the person's looks and the art style only from what comes before (they replace the old ones). Earlier prompt: " + p.Tile.Trim();
				string framing = p.Framing.Length > 0 ? p.Framing : (p.Kind == PresetKinds.Scene ? "scene" : p.Kind == PresetKinds.Outfit ? "full body" : "half body");
				string written = (await writer(standard, framing, CancellationToken.None)).Trim();
				if (written.Length == 0)
				{
					continue;
				}
				if (written.Length > PresetLibrary.MaxTilePromptChars)
				{
					written = written.Substring(0, PresetLibrary.MaxTilePromptChars);
				}
				GenPreset now = Presets.Update(p.Id, p.Name, p.Prompt, p.Framing, p.Motion, written);
				string tile = Presets.StyledTilePath(p.Id);
				if (File.Exists(tile))
				{
					File.Delete(tile);
				}
				redraw.Add(now);
				done++;
			}
			ShowGenStatus(done == 1 ? "Its picture prompt is rewritten for the new style." : done + " picture prompts are rewritten for the new style.", bad: false);
		}
		catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is InvalidOperationException || ex is HttpRequestException || ex is PersonaConfigException)
		{
			ShowGenStatus("Rewriting the picture prompts stopped after " + done + ": " + ex.Message, bad: true);
		}
		finally
		{
			makingTiles = false;
		}
		RefreshPage();
		if (redraw.Count > 0)
		{
			await MakeTilesAsync(redraw);
		}
	}

	/// <summary>Draws one test picture for Picture style with the engine chosen there.</summary>
	private async Task DrawStyleTestAsync(string engineKey, string prompt, IReadOnlyList<string> references, string path, CancellationToken ct)
	{
		(bool ready, string problem) = PictureDrawer.Kit.Check(engineKey);
		if (!ready)
		{
			throw new InvalidOperationException("the picture engine isn't ready: " + problem);
		}
		if (makingTiles || generating || busy)
		{
			throw new InvalidOperationException("something else is being made right now.");
		}
		makingTiles = true;
		try
		{
			await DrawAsync(engineKey, prompt, PresetLibrary.TileSize, references, "preset", ct, path);
		}
		finally
		{
			makingTiles = false;
			PictureStatus(null);
		}
	}

	/// <summary>Draws small pictures with Picture style's engine, one at a time; refresh shows each as it's done.</summary>
	private async Task RunTilesAsync(List<TileJob> todo, Action refresh, Action<string, bool> status)
	{
		if (makingTiles || generating || busy || todo.Count == 0)
		{
			return;
		}
		string tileEngine = Presets.Style.Engine;
		(bool ready, string problem) = PictureDrawer.Kit.Check(tileEngine);
		if (!ready)
		{
			status("The pictures can't be made yet: " + problem, true);
			return;
		}
		makingTiles = true;
		genCts = new CancellationTokenSource();
		CancellationToken ct = genCts.Token;
		// Drawn on another PC: chatting carries on meanwhile.
		bool locks = !DrawsElsewhere(tileEngine);
		if (locks)
		{
			SetBusy(value: true);
		}
		refresh();
		int done = 0;
		string end = "";
		bool bad = false;
		try
		{
			foreach (TileJob job in todo)
			{
				ct.ThrowIfCancellationRequested();
				status("Making pictures… " + (done + 1) + " of " + todo.Count + " (" + job.Name + ")", false);
				string tilePath = Presets.StyledTilePath(job.Id);
				Directory.CreateDirectory(Path.GetDirectoryName(tilePath)!);
				await DrawAsync(tileEngine, job.Prompt, PresetLibrary.TileSize, job.References ?? Array.Empty<string>(), "preset", ct, tilePath, lockIfLaptop: !locks);
				done++;
				refresh();
			}
			end = done == 1 ? "Its picture is ready." : "All " + done + " pictures are ready.";
		}
		catch (OperationCanceledException)
		{
			end = "Stopped. " + done + " picture" + (done == 1 ? " was" : "s were") + " made; the rest can be made later.";
		}
		catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is InvalidOperationException || ex is HttpRequestException || ex is PersonaConfigException)
		{
			end = "The pictures stopped after " + done + ": " + ex.Message;
			bad = true;
		}
		finally
		{
			makingTiles = false;
			genCts = null;
			if (locks)
			{
				SetBusy(value: false);
			}
			PictureStatus(null);
			refresh();
		}
		status(end, bad);
	}

	/// <summary>Their looks for the prompt: the appearance card (or the persona file before set-up), without their usual outfit when another was picked.</summary>
	private (string Name, string Gender, string Appearance, List<string> References) LooksFor(string personaId, bool withOutfit, bool? useReferences = null)
	{
		PersonaConfig config = companion.Registry.LoadConfig(personaId);
		string appearance;
		if (companion.IsSetUp(personaId))
		{
			CompanionRuntime runtime = companion.Open(personaId);
			try
			{
				appearance = SeedCaption.ForCard(config.Name, runtime.Store.ReadAppearance(), withOutfit);
			}
			catch (AppearanceCardUnavailableException)
			{
				appearance = CompanionHost.Looks(runtime);
			}
		}
		else
		{
			appearance = SeedCaption.For(config.Name, config.Seed.Appearance, withOutfit);
		}
		List<string> references = (useReferences ?? settings.Pictures.UseReferences) ? PictureFiles.References(companion.Folder(personaId)).Take(PictureCommand.MaxReferences).ToList() : new List<string>();
		return (config.Name, config.Gender, appearance, references);
	}

	private async Task GenerateAsync()
	{
		if (generating || makingTiles)
		{
			return;
		}
		if (busy)
		{
			ShowGenStatus("Wait for the current reply to finish, then press Generate.", bad: true);
			return;
		}
		if (generateFor.Length == 0)
		{
			ShowGenStatus("Pick at least one companion first (you can put yourself in with them).", bad: true);
			return;
		}
		string model = genModel;
		(bool ready, string problem) = PictureDrawer.Kit.Check(model);
		if (!ready)
		{
			ShowGenStatus("The picture engine isn't ready: " + problem, bad: true);
			return;
		}
		bool video = genVideo;
		if (video)
		{
			(bool videoReady, string videoProblem) = PictureDrawer.Video.Check();
			if (!videoReady)
			{
				ShowGenStatus("Video isn't ready: " + videoProblem, bad: true);
				return;
			}
		}
		GenerateRecipe recipe;
		try
		{
			recipe = Recipe();
		}
		catch (PersonaConfigException ex)
		{
			ShowGenStatus(ex.Message, bad: true);
			return;
		}
		generating = true;
		genCts = new CancellationTokenSource();
		CancellationToken ct = genCts.Token;
		// A picture drawn on another PC lets you keep chatting; a video always uses this laptop.
		bool locks = video || !DrawsElsewhere(model);
		if (locks)
		{
			SetBusy(value: true);
		}
		FillTiles();
		ShowGenStatus("Getting ready…");
		try
		{
			(string name, string gender, string appearance, List<string> references) = LooksFor(generateFor, withOutfit: !recipe.NamesClothes && genKeepOutfit, genUseRefs);
			// Everyone else in it: the other companions, then you. Each gets their own reference picture where the
			// engine takes them, labelled in order, so faces don't swap between people.
			List<(string Name, string Gender, string Looks)> others = new List<(string, string, string)>();
			foreach (string id in generateAlso.Where((string id) => id != generateFor).Take(PicturePrompt.MaxOthers))
			{
				GenPreset? outfit = genOutfits.TryGetValue(id, out string? oid) ? Presets.Find(oid) : null;
				(string otherName, string otherGender, string otherLooks, List<string> _) = LooksFor(id, withOutfit: outfit == null && genKeepOutfit, false);
				others.Add((otherName, otherGender, WearingLine(otherLooks, outfit, otherGender)));
			}
			List<(string Name, int Count)> refGroups = new List<(string, int)>();
			if (PictureModels.TakesReferences(model) && (genUseRefs ?? settings.Pictures.UseReferences))
			{
				if (others.Count > 0 || genWithYou)
				{
					references = references.Take(2).ToList();
				}
				refGroups.Add((name, references.Count));
				foreach (string id in generateAlso.Where((string id) => id != generateFor).Take(PicturePrompt.MaxOthers))
				{
					List<string> theirs = PictureFiles.References(companion.Folder(id)).Take(1).ToList();
					references.AddRange(theirs);
					refGroups.Add((companion.Registry.LoadConfig(id).Name, theirs.Count));
				}
			}
			else
			{
				references.Clear();
			}
			if (genWithYou)
			{
				(string youName, string youLooks, string youRef) = YouForPicture();
				others.Add((youName, "", WearingLine(youLooks, genOutfits.TryGetValue(GenYou, out string? yo) ? Presets.Find(yo) : null, "")));
				if (youRef.Length > 0 && PictureModels.TakesReferences(model) && (genUseRefs ?? settings.Pictures.UseReferences))
				{
					references.Add(youRef);
					refGroups.Add((youName, 1));
				}
			}
			references = references.Take(PictureCommand.MaxReferences).ToList();
			int people = 1 + others.Count;
			PictureRequest request = recipe.Request(name, gender);
			request = request with { Framing = PicturePrompt.FramingFor(request.Framing, people) };
			if (video)
			{
				request = request with { Framing = "landscape" };
			}
			string prompt;
			async Task<string> WriteAsync()
			{
				if (engine.Ready)
				{
					ShowGenStatus("Writing the prompt from " + name + "'s looks and your picks…");
					PictureStatus("Writing the picture prompt…");
					return await WritePicturePromptAsync(request, "", name, appearance, references.Count > 0, "", ct, gender, model, others: others);
				}
				string direct = recipe.DirectPrompt(name, gender, appearance);
				foreach ((string otherName, string _, string otherLooks) in others)
				{
					direct += " Also in the picture: " + otherName + ", " + otherLooks;
				}
				return direct;
			}
			prompt = await WriteAsync();
			if (settings.Pictures.ReviewPrompt)
			{
				PictureStatus(null);
				ShowGenStatus("Check the prompt, then press Draw it.");
				string? checkedPrompt = await ReviewPromptAsync(prompt, name, model, WriteAsync, ct);
				if (checkedPrompt == null)
				{
					ShowGenStatus("Not drawn: you cancelled at the prompt.");
					return;
				}
				prompt = checkedPrompt;
			}
			ShowGenStatus(video ? "Drawing the video's first frame…" : "Drawing…");
			(int, int) size = video ? VideoRequest.StillSize : request.Size();
			string still = await DrawAsync(model, PicturePrompt.WithReferencesFor(prompt, refGroups), size, references, "generate " + name, ct, lockIfLaptop: !locks);
			string clip = "";
			if (video)
			{
				ShowGenStatus("Making the video (this takes a few minutes; the chat model is paused meanwhile)…");
				clip = await AnimateAsync(still, VideoRequest.ClipPrompt(recipe.Motion(genMotion), prompt), ct);
			}
			genResults.Insert(0, (still, clip, name, prompt));
			ShowGenStatus(video ? "Your video is ready." : "Your picture is ready.");
			FillResults();
		}
		catch (OperationCanceledException)
		{
			ShowGenStatus("Stopped.");
		}
		catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is InvalidOperationException || ex is HttpRequestException || ex is PersonaConfigException || ex is NotSupportedException || ex is Microsoft.Data.Sqlite.SqliteException)
		{
			ShowGenStatus("It didn't work: " + ex.Message, bad: true);
		}
		finally
		{
			generating = false;
			genCts = null;
			if (locks)
			{
				SetBusy(value: false);
			}
			PictureStatus(null);
			FillTiles();
			ShowGenStatus(genStatusText, genStatusBad);
		}
	}

	/// <summary>Shows the written prompt to change or rewrite. Returns the prompt to draw, or null if you cancelled.</summary>
	private async Task<string?> ReviewPromptAsync(string prompt, string name, string model, Func<Task<string>> rewrite, CancellationToken ct)
	{
		while (true)
		{
			AquilaWindow dialog = new AquilaWindow { Title = "Aquila · Check the prompt", Width = 760, Height = 600, MinHeight = 420, WindowStartupLocation = WindowStartupLocation.CenterOwner, Owner = this, CloseOnEscape = true };
			TextBox box = new TextBox { Text = prompt, AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, VerticalContentAlignment = VerticalAlignment.Top, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Height = 300, MaxLength = PicturePrompt.MaxPromptChars + 400, FontSize = 14 };
			TextBlock count = Ui.Text("", "Type.Caption");
			void Count()
			{
				count.Text = box.Text.Length + " characters" + (PictureModels.UsesTags(model) ? " · the anime engine reads about the first 75 words' worth of tags best, so put what matters most first" : "");
			}
			box.TextChanged += delegate { Count(); };
			Count();
			StackPanel body = new StackPanel();
			body.Children.Add(Ui.Field(PictureModels.UsesTags(model) ? "The tags the anime engine will get" : "What the picture engine will be told", box, "Change any words you like. Reference picture labels are added after this, as usual.", 0));
			body.Children.Add(count);
			bool again = false;
			Button draw = Ui.Button(Ui.IconLabel("", "Draw it"), "Btn.Primary", delegate { dialog.DialogResult = true; });
			Button rewriteButton = Ui.Button("Write it again", "Btn.Secondary", delegate
			{
				again = true;
				dialog.DialogResult = false;
			});
			Button reset = Ui.Button("Undo my changes", "Btn.Secondary", delegate { box.Text = prompt; });
			Button cancel = Ui.Button("Cancel", "Btn.Secondary", delegate { dialog.DialogResult = false; });
			dialog.Content = Ui.DialogScaffold("Check the prompt for " + name, "This is what the AI wrote from your picks. Nothing has been drawn yet.", body, null, cancel, reset, rewriteButton, draw);
			dialog.Loaded += delegate
			{
				box.Focus();
				box.CaretIndex = box.Text.Length;
			};
			bool? result = dialog.ShowDialog();
			if (result == true)
			{
				string text = box.Text.Trim();
				return text.Length > 0 ? text : prompt;
			}
			if (!again)
			{
				return null;
			}
			ct.ThrowIfCancellationRequested();
			prompt = await rewrite();
		}
	}

	private void FillResults()
	{
		if (genResultsPanel == null)
		{
			return;
		}
		genResultsPanel.Children.Clear();
		if (genResults.Count == 0)
		{
			return;
		}
		genResultsPanel.Children.Add(Ui.Section("Made this session", 0));
		foreach ((string file, string clip, string who, string prompt) in genResults.Take(12))
		{
			string f = file;
			string c = clip;
			StackPanel item = new StackPanel();
			ImageSource? picture = LoadPreview(f);
			if (picture != null)
			{
				Image image = new Image { Source = picture, MaxHeight = 460, HorizontalAlignment = HorizontalAlignment.Left, Stretch = Stretch.Uniform, Cursor = System.Windows.Input.Cursors.Hand, ToolTip = "Click to open" };
				image.MouseLeftButtonUp += delegate { OpenFile(c.Length > 0 ? c : f); };
				item.Children.Add(new Border { CornerRadius = new CornerRadius(10), ClipToBounds = true, Child = image, HorizontalAlignment = HorizontalAlignment.Left });
			}
			TextBlock caption = Ui.Text(who + (c.Length > 0 ? " · video" : "") + " · " + prompt.Truncate(220), "Type.Caption");
			caption.Margin = new Thickness(0, 6, 0, 6);
			caption.MaxWidth = 640;
			caption.HorizontalAlignment = HorizontalAlignment.Left;
			item.Children.Add(caption);
			StackPanel buttons = new StackPanel { Orientation = Orientation.Horizontal };
			if (c.Length > 0)
			{
				buttons.Children.Add(Ui.Button(Ui.IconLabel("", "Play video"), "Btn.Secondary", delegate { OpenFile(c); }));
			}
			Button open = Ui.Button(Ui.IconLabel("", "Open picture"), "Btn.Secondary", delegate { OpenFile(f); });
			open.Margin = new Thickness(c.Length > 0 ? 8 : 0, 0, 0, 0);
			buttons.Children.Add(open);
			Button folder = Ui.Button(Ui.IconLabel("", "Show in folder"), "Btn.Ghost", delegate { ShowInFolder(c.Length > 0 ? c : f); });
			folder.Margin = new Thickness(8, 0, 0, 0);
			buttons.Children.Add(folder);
			Button delete = Ui.Button(Ui.IconLabel("\uE74D", "Delete"), "Btn.Ghost", delegate
			{
				if (!AquilaDialog.Confirm(this, "Delete this " + (c.Length > 0 ? "picture and its video" : "picture") + "?", DeleteWarning, "Delete", "Cancel", DialogKind.Danger))
				{
					return;
				}
				MediaItem? found;
				try
				{
					found = Media.Scan().FirstOrDefault((MediaItem i) => string.Equals(i.Path, f, StringComparison.OrdinalIgnoreCase));
				}
				catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is PersonaConfigException)
				{
					ShowGenStatus("It wasn't deleted: " + ex.Message, bad: true);
					return;
				}
				if (found == null)
				{
					genResults.RemoveAll(r => r.File == f);
					FillResults();
					return;
				}
				if (DeleteMedia(found, text => ShowGenStatus(text, bad: true)))
				{
					genResults.RemoveAll(r => r.File == f);
					FillResults();
					ShowGenStatus("Deleted.");
				}
			});
			delete.Foreground = Ui.Brush("Danger");
			delete.Margin = new Thickness(8, 0, 0, 0);
			buttons.Children.Add(delete);
			item.Children.Add(buttons);
			item.Margin = new Thickness(0, 0, 0, 22);
			genResultsPanel.Children.Add(item);
		}
	}

	private static ImageSource? LoadPreview(string path)
	{
		try
		{
			BitmapImage image = new BitmapImage();
			image.BeginInit();
			image.CacheOption = BitmapCacheOption.OnLoad;
			image.StreamSource = new MemoryStream(File.ReadAllBytes(path));
			image.DecodePixelHeight = 920;
			image.EndInit();
			image.Freeze();
			return image;
		}
		catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is NotSupportedException || ex is ArgumentException || ex is FileFormatException)
		{
			return null;
		}
	}

	private void OpenFile(string path)
	{
		try
		{
			Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
		}
		catch (Exception ex) when (ex is System.ComponentModel.Win32Exception || ex is InvalidOperationException || ex is FileNotFoundException)
		{
			ShowGenStatus("Couldn't open it: " + ex.Message, bad: true);
		}
	}

	private void ShowInFolder(string path)
	{
		try
		{
			Process.Start(new ProcessStartInfo("explorer.exe", "/select,\"" + path + "\"") { UseShellExecute = true });
		}
		catch (Exception ex) when (ex is System.ComponentModel.Win32Exception || ex is InvalidOperationException)
		{
			ShowGenStatus("Couldn't open the folder: " + ex.Message, bad: true);
		}
	}
}
