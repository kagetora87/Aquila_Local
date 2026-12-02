using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using AquilaLocal.Companion;
using AquilaLocal.Companion.Pictures;

namespace AquilaLocal;

/// <summary>
/// Brush edits (inpainting): the brush editor sends the picture, where it was painted and what it should become;
/// this draws it with the chosen engine, then lays only the painted part (with a soft edge) back onto the original,
/// so nothing else moves by a pixel. The result is a new picture in My Media.
/// </summary>
public partial class MainWindow
{
	/// <summary>Opens the brush editor on a picture. Returns whether any new picture was made.</summary>
	private bool OpenBrushEditor(string picture, string ownerName, Window? owner = null)
	{
		InpaintWindow window = new InpaintWindow(picture, settings.Pictures.Model, (InpaintOrder order, Action<string, bool> say, CancellationToken ct) => InpaintAsync(order, ownerName, say, ct))
		{
			Owner = owner ?? this
		};
		window.ShowDialog();
		if (window.MadeAny)
		{
			RefreshMediaIfShowing();
		}
		return window.MadeAny;
	}

	/// <summary>Picks a picture on this PC (a photo, a download, anything) and opens it in the brush editor.</summary>
	private void BrushEditFromPc()
	{
		Microsoft.Win32.OpenFileDialog dialog = new Microsoft.Win32.OpenFileDialog
		{
			Title = "A picture to edit with the brush",
			Filter = "Pictures|*.png;*.jpg;*.jpeg;*.bmp;*.webp;*.gif;*.tif;*.tiff"
		};
		if (dialog.ShowDialog(this) == true)
		{
			OpenBrushEditor(dialog.FileName, "");
		}
	}

	private async Task<string> InpaintAsync(InpaintOrder order, string ownerName, Action<string, bool> say, CancellationToken windowCt)
	{
		if (generating || makingTiles || busy)
		{
			say("Wait for the picture, video or reply in progress to finish first.", true);
			return "";
		}
		(bool ready, string problem) = PictureDrawer.Kit.Check(order.Model);
		if (!ready)
		{
			say(problem, true);
			return "";
		}
		generating = true;
		genCts = CancellationTokenSource.CreateLinkedTokenSource(windowCt);
		CancellationToken ct = genCts.Token;
		SetBusy(value: true);
		string work = Path.Combine(Path.GetTempPath(), "aquila-brush-" + Guid.NewGuid().ToString("N"));
		try
		{
			Directory.CreateDirectory(work);
			BitmapSource? source = InpaintWindow.Load(order.Picture);
			if (source == null)
			{
				say("The picture couldn't be read any more.", true);
				return "";
			}
			int w0 = order.Width;
			int h0 = order.Height;
			(int w, int h) = Inpaint.DrawSize(w0, h0);
			string init = Path.Combine(work, "picture.png");
			string mask = Path.Combine(work, "mask.png");
			string drawn = Path.Combine(work, "drawn.png");
			SavePng(Scaled(source, w, h), init);
			SavePng(Scaled(BitmapSource.Create(w0, h0, 96, 96, PixelFormats.Gray8, null, order.Mask, w0), w, h), mask);

			// The prompt. Klein and Qwen see the picture itself and take an edit instruction; the anime model reads
			// tags for the whole picture, so its saved prompt gets the change worked in.
			string original = PicturePrompt.WithoutReferences(MediaLibrary.ReadSidecar(order.Picture).Prompt);
			string prompt;
			string saved;
			List<string> references = new List<string>();
			if (PictureModels.TakesReferences(order.Model))
			{
				prompt = Inpaint.EditInstruction(order.Change);
				references.Add(init);
				saved = original.Length > 0 ? original + " (Brush edit: " + order.Change + ")" : "Brush edit: " + order.Change;
			}
			else
			{
				prompt = "";
				if (original.Length > 0 && engine.Ready)
				{
					say("Working your change into the picture's prompt…", false);
					try
					{
						prompt = await RewritePromptAsync(original, order.Change + " (only in one part of the picture; keep the rest)", ct);
					}
					catch (Exception ex) when (ex is HttpRequestException || ex is IOException || ex is PersonaConfigException || ex is InvalidOperationException || ex is System.Text.Json.JsonException)
					{
						prompt = "";
					}
				}
				if (prompt.Trim().Length == 0)
				{
					prompt = Inpaint.Describe(order.Change, original);
				}
				saved = prompt;
			}

			say("Redrawing the painted part with " + PictureModels.Label(order.Model) + "…", false);
			await DrawAsync(order.Model, prompt, (w, h), references, "brush edit", ct, saveAs: drawn, edit: (init, mask, order.Strength));

			say("Blending it in…", false);
			BitmapSource? redrawn = InpaintWindow.Load(drawn);
			if (redrawn == null)
			{
				say("The engine's picture couldn't be read.", true);
				return "";
			}
			byte[] before = Pixels(source, w0, h0);
			byte[] after = Pixels(Scaled(redrawn, w0, h0), w0, h0);
			int radius = Math.Max(2, (int)Math.Round(Math.Min(w0, h0) * Inpaint.FeatherShare));
			byte[] mixed = await Task.Run(() => Inpaint.Composite(before, after, Inpaint.Soften(order.Mask, w0, h0, radius)), ct);

			string about = ownerName.Length > 0 ? "edit " + ownerName : "brush edit";
			string output = PictureFiles.NewOutput(PicturesRoot, about, DateTimeOffset.Now);
			SavePng(BitmapSource.Create(w0, h0, 96, 96, PixelFormats.Bgra32, null, mixed, w0 * 4), output);
			File.WriteAllText(Path.ChangeExtension(output, ".txt"), saved + Environment.NewLine + Environment.NewLine
				+ "Model: " + PictureModels.Label(order.Model) + Environment.NewLine
				+ "References: " + Environment.NewLine
				+ "Brush edit of: " + order.Picture + Environment.NewLine
				+ "Change: " + order.Change + Environment.NewLine
				+ "Strength: " + order.Strength.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture));
			return output;
		}
		catch (OperationCanceledException)
		{
			say("Stopped.", true);
			return "";
		}
		catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is InvalidOperationException || ex is HttpRequestException || ex is PersonaConfigException || ex is NotSupportedException || ex is ArgumentException)
		{
			say("It didn't work: " + ex.Message, true);
			return "";
		}
		finally
		{
			generating = false;
			genCts?.Dispose();
			genCts = null;
			SetBusy(value: false);
			PictureStatus(null);
			try
			{
				Directory.Delete(work, recursive: true);
			}
			catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
			{
			}
		}
	}

	/// <summary>A picture redrawn at exactly w×h pixels (smooth scaling).</summary>
	private static BitmapSource Scaled(BitmapSource source, int w, int h)
	{
		DrawingVisual visual = new DrawingVisual();
		RenderOptions.SetBitmapScalingMode(visual, BitmapScalingMode.HighQuality);
		using (DrawingContext dc = visual.RenderOpen())
		{
			dc.DrawImage(source, new Rect(0, 0, w, h));
		}
		RenderTargetBitmap target = new RenderTargetBitmap(w, h, 96, 96, PixelFormats.Pbgra32);
		target.Render(visual);
		target.Freeze();
		return target;
	}

	/// <summary>A picture's pixels as BGRA, w×h.</summary>
	private static byte[] Pixels(BitmapSource source, int w, int h)
	{
		FormatConvertedBitmap bgra = new FormatConvertedBitmap(source, PixelFormats.Bgra32, null, 0);
		if (bgra.PixelWidth != w || bgra.PixelHeight != h)
		{
			throw new InvalidOperationException("The picture changed size while it was being edited.");
		}
		byte[] pixels = new byte[w * h * 4];
		bgra.CopyPixels(pixels, w * 4, 0);
		return pixels;
	}

	private static void SavePng(BitmapSource bitmap, string path)
	{
		PngBitmapEncoder encoder = new PngBitmapEncoder();
		encoder.Frames.Add(BitmapFrame.Create(bitmap));
		using FileStream stream = File.Create(path);
		encoder.Save(stream);
	}
}
