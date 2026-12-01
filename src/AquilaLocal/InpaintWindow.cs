using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Ink;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using AquilaLocal.Companion;
using AquilaLocal.Companion.Pictures;

namespace AquilaLocal;

/// <summary>What the brush editor asks for: the picture, where it was painted (one byte per pixel, 255 = change), and how.</summary>
public sealed record InpaintOrder(string Picture, byte[] Mask, int Width, int Height, string Model, string Change, double Strength);

/// <summary>
/// The brush editor: paint over part of a picture, say what it should become, and the picture engine redraws only
/// that part. Each result is saved as a new picture (the original stays as it was), and you can keep editing it.
/// </summary>
public sealed class InpaintWindow : AquilaWindow
{
	/// <summary>Redraws with the order; returns the new picture's path, or "" (having said why through the status).</summary>
	private readonly Func<InpaintOrder, Action<string, bool>, CancellationToken, Task<string>> redraw;

	private readonly Image image = new Image { Stretch = Stretch.Fill };

	private readonly InkCanvas ink = new InkCanvas { Background = Brushes.Transparent, Opacity = 0.55, Cursor = Cursors.Pen };

	private readonly Grid canvas = new Grid();

	private readonly TextBlock status = new TextBlock { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 10, 0, 0) };

	private readonly Slider brush = new Slider { Minimum = 1, Maximum = 20, Value = 6, SmallChange = 1, LargeChange = 2 };

	private readonly Slider strength = new Slider { Minimum = Inpaint.MinStrength, Maximum = 1.0, Value = Inpaint.DefaultStrength, SmallChange = 0.05, LargeChange = 0.1 };

	private readonly TextBox change = new TextBox { TextWrapping = TextWrapping.Wrap, Height = 76, VerticalContentAlignment = VerticalAlignment.Top, MaxLength = 400, AcceptsReturn = false };

	private readonly ComboBox engine = new ComboBox();

	private readonly Button paint;

	private readonly Button erase;

	private readonly Button go;

	private readonly Button stop;

	private readonly Button undoEdit;

	/// <summary>Pictures made in this window, newest last (Undo edit goes back one and removes it).</summary>
	private readonly List<string> made = new List<string>();

	private string picture;

	private int pixelWidth;

	private int pixelHeight;

	private CancellationTokenSource? running;

	/// <summary>Whether a new picture was made (My Media should refresh).</summary>
	public bool MadeAny { get; private set; }

	/// <summary>The picture open when the window closed.</summary>
	public string Latest => picture;

	public InpaintWindow(string picture, string model, Func<InpaintOrder, Action<string, bool>, CancellationToken, Task<string>> redraw)
	{
		this.picture = picture;
		this.redraw = redraw;
		Title = "Aquila · Brush edit";
		Width = 1220;
		Height = 880;
		MinWidth = 860;
		MinHeight = 600;
		WindowStartupLocation = WindowStartupLocation.CenterOwner;
		CloseOnEscape = true;

		Grid layout = new Grid { Margin = new Thickness(20) };
		layout.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
		layout.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(360) });

		// The picture with the paint over it. The canvas is the picture's own size in pixels, scaled to fit, so
		// strokes are recorded in the picture's pixels.
		RenderOptions.SetBitmapScalingMode(image, BitmapScalingMode.HighQuality);
		canvas.Children.Add(image);
		canvas.Children.Add(ink);
		Viewbox fit = new Viewbox { Stretch = Stretch.Uniform, Child = canvas, Margin = new Thickness(8) };
		layout.Children.Add(new Border { CornerRadius = new CornerRadius(12), ClipToBounds = true, Background = Ui.Brush("Surface.1"), Child = fit, Margin = new Thickness(0, 0, 20, 0) });

		StackPanel side = new StackPanel();
		side.Children.Add(Ui.Text("Brush edit", "Type.Title"));
		TextBlock how = Ui.Text("Paint over the part you want changed, say what it should become, and press Redraw. Only the painted part is redrawn; the rest stays exactly as it is.", "Type.Small");
		how.Margin = new Thickness(0, 4, 0, 0);
		side.Children.Add(how);

		// Brush.
		side.Children.Add(Ui.Section("Brush", 16));
		WrapPanel tools = new WrapPanel();
		paint = Ui.Button(Ui.IconLabel("", "Paint"), "Btn.Primary", delegate { SetErasing(false); });
		erase = Ui.Button(Ui.IconLabel("", "Erase"), "Btn.Secondary", delegate { SetErasing(true); });
		Button undoStroke = Ui.Button(Ui.IconLabel("", "Undo stroke"), "Btn.Ghost", delegate { UndoStroke(); });
		undoStroke.ToolTip = "Takes back the last stroke (Ctrl+Z)";
		Button clear = Ui.Button(Ui.IconLabel("", "Clear"), "Btn.Ghost", delegate { ink.Strokes.Clear(); });
		clear.ToolTip = "Removes all the paint";
		foreach (Button b in new[] { paint, erase, undoStroke, clear })
		{
			b.Margin = new Thickness(0, 0, 8, 8);
			tools.Children.Add(b);
		}
		side.Children.Add(tools);
		brush.ValueChanged += delegate { ApplyBrush(); };
		side.Children.Add(Ui.Field("Brush size", Ui.SliderWithEnds(brush, "Fine", "Broad"), "The [ and ] keys change it too.", 4));

		// What it becomes.
		side.Children.Add(Ui.Section("What should it become?", 16));
		Ui.SetPlaceholder(change, "For example: \"holding a coffee cup\", \"a red silk dress\", \"fix the hand\", \"closed eyes, smiling\"");
		side.Children.Add(change);
		strength.ToolTip = "Low keeps close to what's there (good for fixing details). High redraws the painted part from scratch (needed to add or replace something).";
		side.Children.Add(Ui.Field("Strength", Ui.SliderWithEnds(strength, "Light touch-up", "Redraw completely"), "To add or swap something, keep it high. To tidy a detail, try it lower.", 12));
		foreach ((string key, string label) in PictureModels.All)
		{
			engine.Items.Add(new ComboBoxItem { Content = label, Tag = key });
		}
		engine.SelectedIndex = PictureModels.IndexOf(model);
		side.Children.Add(Ui.Field("Picture engine", engine, "Anime pictures look best with WAI-Illustrious. FLUX Klein is quickest; Qwen blends most naturally but takes longest.", 12));

		go = Ui.Button(Ui.IconLabel("", "Redraw the painted area"), "Btn.Primary", async delegate { await RedrawAsync(); });
		go.Margin = new Thickness(0, 16, 8, 0);
		stop = Ui.Button("Stop", "Btn.Secondary", delegate { running?.Cancel(); });
		stop.Margin = new Thickness(0, 16, 0, 0);
		stop.Visibility = Visibility.Collapsed;
		WrapPanel actions = new WrapPanel();
		actions.Children.Add(go);
		actions.Children.Add(stop);
		side.Children.Add(actions);
		side.Children.Add(status);

		// Going back.
		undoEdit = Ui.Button(Ui.IconLabel("", "Undo this edit"), "Btn.Ghost", delegate { UndoEdit(); });
		undoEdit.ToolTip = "Goes back to the picture before this edit and deletes the edited copy";
		undoEdit.Margin = new Thickness(0, 14, 0, 0);
		undoEdit.HorizontalAlignment = HorizontalAlignment.Left;
		undoEdit.Visibility = Visibility.Collapsed;
		side.Children.Add(undoEdit);

		ScrollViewer sideScroll = new ScrollViewer { Content = side, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
		Grid.SetColumn(sideScroll, 1);
		layout.Children.Add(sideScroll);
		Content = layout;

		PreviewKeyDown += OnKey;
		Closing += delegate
		{
			running?.Cancel();
		};
		if (!Show(picture))
		{
			go.IsEnabled = false;
		}
	}

	/// <summary>Opens a picture in the editor, without paint. False (and says why) when it can't be read.</summary>
	private bool Show(string path)
	{
		BitmapSource? bitmap = Load(path);
		if (bitmap == null)
		{
			Say("This picture couldn't be opened. It may be a format Windows can't read; try a PNG or JPG.", bad: true);
			return false;
		}
		picture = path;
		pixelWidth = bitmap.PixelWidth;
		pixelHeight = bitmap.PixelHeight;
		image.Source = bitmap;
		canvas.Width = pixelWidth;
		canvas.Height = pixelHeight;
		ink.Width = pixelWidth;
		ink.Height = pixelHeight;
		ink.Strokes.Clear();
		ApplyBrush();
		return true;
	}

	/// <summary>Reads a picture at its full size (no file lock is kept).</summary>
	public static BitmapSource? Load(string path)
	{
		try
		{
			BitmapImage b = new BitmapImage();
			b.BeginInit();
			b.CacheOption = BitmapCacheOption.OnLoad;
			b.CreateOptions = BitmapCreateOptions.IgnoreColorProfile;
			b.StreamSource = new MemoryStream(File.ReadAllBytes(path));
			b.EndInit();
			b.Freeze();
			return b;
		}
		catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is NotSupportedException || ex is ArgumentException || ex is FileFormatException || ex is InvalidOperationException)
		{
			return null;
		}
	}

	private double BrushPixels => Math.Max(4, Math.Min(pixelWidth, pixelHeight) * brush.Value / 100.0);

	private bool erasing;

	private void ApplyBrush()
	{
		double size = BrushPixels;
		ink.DefaultDrawingAttributes = new DrawingAttributes
		{
			Color = Color.FromRgb(0xFF, 0x3D, 0x6E),
			Width = size,
			Height = size,
			StylusTip = StylusTip.Ellipse,
			FitToCurve = false,
			IgnorePressure = true
		};
		ink.EraserShape = new EllipseStylusShape(size, size);
		ink.EditingMode = erasing ? InkCanvasEditingMode.EraseByPoint : InkCanvasEditingMode.Ink;
	}

	private void SetErasing(bool value)
	{
		erasing = value;
		paint.Style = Ui.Style(value ? "Btn.Secondary" : "Btn.Primary");
		erase.Style = Ui.Style(value ? "Btn.Primary" : "Btn.Secondary");
		ApplyBrush();
	}

	private void UndoStroke()
	{
		if (ink.Strokes.Count > 0)
		{
			ink.Strokes.RemoveAt(ink.Strokes.Count - 1);
		}
	}

	private void OnKey(object sender, KeyEventArgs e)
	{
		if (change.IsKeyboardFocusWithin)
		{
			return;
		}
		if (e.Key == Key.Z && (Keyboard.Modifiers & ModifierKeys.Control) != 0)
		{
			UndoStroke();
			e.Handled = true;
		}
		else if (e.Key == Key.OemOpenBrackets)
		{
			brush.Value = Math.Max(brush.Minimum, brush.Value - 1);
			e.Handled = true;
		}
		else if (e.Key == Key.OemCloseBrackets)
		{
			brush.Value = Math.Min(brush.Maximum, brush.Value + 1);
			e.Handled = true;
		}
	}

	/// <summary>The paint as a mask: one byte per picture pixel, 255 where painted.</summary>
	private byte[] Mask()
	{
		DrawingVisual visual = new DrawingVisual();
		using (DrawingContext dc = visual.RenderOpen())
		{
			dc.DrawRectangle(Brushes.Black, null, new Rect(0, 0, pixelWidth, pixelHeight));
			foreach (Stroke s in ink.Strokes)
			{
				Stroke white = s.Clone();
				white.DrawingAttributes.Color = Colors.White;
				white.DrawingAttributes.IsHighlighter = false;
				white.Draw(dc);
			}
		}
		RenderTargetBitmap target = new RenderTargetBitmap(pixelWidth, pixelHeight, 96, 96, PixelFormats.Pbgra32);
		target.Render(visual);
		byte[] bgra = new byte[pixelWidth * pixelHeight * 4];
		target.CopyPixels(bgra, pixelWidth * 4, 0);
		byte[] mask = new byte[pixelWidth * pixelHeight];
		for (int i = 0; i < mask.Length; i++)
		{
			mask[i] = bgra[i * 4 + 2];
		}
		return mask;
	}

	private async Task RedrawAsync()
	{
		if (running != null)
		{
			return;
		}
		if (ink.Strokes.Count == 0)
		{
			Say("Paint over the part you want changed first.", bad: true);
			return;
		}
		if (change.Text.Trim().Length == 0)
		{
			Say("Say what the painted part should become.", bad: true);
			change.Focus();
			return;
		}
		byte[] mask = Mask();
		double share = Inpaint.PaintedShare(mask);
		if (share < 0.0005)
		{
			Say("The paint is too small to redraw. Paint a little more of the area.", bad: true);
			return;
		}
		string model = (engine.SelectedItem as ComboBoxItem)?.Tag as string ?? PictureModels.Fast;
		InpaintOrder order = new InpaintOrder(picture, mask, pixelWidth, pixelHeight, model, change.Text.Trim(), Math.Round(strength.Value, 2));
		running = new CancellationTokenSource();
		SetRunning(true);
		try
		{
			string result = await redraw(order, Say, running.Token);
			if (result.Length > 0)
			{
				made.Add(picture);
				MadeAny = true;
				if (Show(result))
				{
					Say("Done. It's saved as a new picture in My Media, and the original is kept. Paint again to keep editing this one, or press Undo this edit to go back.");
				}
			}
		}
		finally
		{
			running.Dispose();
			running = null;
			SetRunning(false);
		}
	}

	private void SetRunning(bool value)
	{
		go.IsEnabled = !value;
		stop.Visibility = value ? Visibility.Visible : Visibility.Collapsed;
		ink.IsEnabled = !value;
		engine.IsEnabled = !value;
		undoEdit.Visibility = !value && made.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
	}

	/// <summary>Back to the picture before the last edit; the edited copy (made here moments ago) is deleted.</summary>
	private void UndoEdit()
	{
		if (made.Count == 0 || running != null)
		{
			return;
		}
		string edited = picture;
		string previous = made[^1];
		if (!Show(previous))
		{
			return;
		}
		made.RemoveAt(made.Count - 1);
		try
		{
			File.Delete(edited);
			File.Delete(Path.ChangeExtension(edited, ".txt"));
			Say("Back to the picture before that edit. The edited copy was deleted.");
		}
		catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
		{
			Say("Back to the picture before that edit, but the edited copy couldn't be deleted: " + ex.Message, bad: true);
		}
		undoEdit.Visibility = made.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
	}

	private void Say(string text, bool bad = false)
	{
		status.Text = text;
		status.Foreground = Ui.Brush(bad ? "Danger" : "Text.Secondary");
	}
}
