using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Xml;
using System.Xml.Linq;
using AquilaLocal.Companion.Living;
using UglyToad.PdfPig;
using UglyToad.PdfPig.Content;
using UglyToad.PdfPig.DocumentLayoutAnalysis.TextExtractor;

namespace AquilaLocal;

/// <summary>
/// Turns a file you leave in the Playground into text they can read: plain text and Markdown, Word documents, PDFs
/// (with selectable text), web pages saved as HTML, and e-books (EPUB, without DRM). Much roomier than chat
/// attachments: up to about a long novel.
/// </summary>
public static class ReadingFiles
{
	public const string Filter = "Things to read|*.txt;*.md;*.markdown;*.pdf;*.docx;*.html;*.htm;*.epub|All files|*.*";

	private const long MaxBytes = 150L * 1024 * 1024;

	private const int MaxPdfPages = 3000;

	/// <summary>The file's title (its own, or its name) and readable text. Throws ArgumentException with a plain reason.</summary>
	public static (string Title, string Text) Extract(string path)
	{
		FileInfo file = new FileInfo(path);
		if (!file.Exists)
		{
			throw new ArgumentException("That file isn't there any more.");
		}
		if (file.Length > MaxBytes)
		{
			throw new ArgumentException("That file is too big (over 150 MB).");
		}
		string name = Path.GetFileNameWithoutExtension(file.Name);
		string ext = file.Extension.ToLowerInvariant();
		(string title, string text) = ext switch
		{
			".pdf" => (name, Pdf(file.FullName)),
			".docx" => (name, Word(File.ReadAllBytes(file.FullName))),
			".epub" => Epub(File.ReadAllBytes(file.FullName), name),
			".html" or ".htm" => Html(PlainText(file.FullName), name),
			".exe" or ".dll" or ".zip" or ".7z" or ".rar" or ".png" or ".jpg" or ".jpeg" or ".gif" or ".webp" or ".mp3" or ".mp4" or ".wav" or ".doc" => throw new ArgumentException("That kind of file can't be read as text. Use a text, Word (.docx), PDF, web page or EPUB file."),
			_ => (name, PlainText(file.FullName))
		};
		text = Playground.Clean(text);
		if (text.Length < 20)
		{
			throw new ArgumentException("No readable text was found in that file.");
		}
		return (title.Trim().Length > 0 ? title.Trim() : name, text);
	}

	private static string PlainText(string path)
	{
		byte[] bytes = File.ReadAllBytes(path);
		if (Array.IndexOf(bytes, (byte)0, 0, Math.Min(bytes.Length, 8000)) >= 0 && !HasUnicodeMark(bytes))
		{
			throw new ArgumentException("That looks like a program or a picture, not text.");
		}
		try
		{
			using StreamReader reader = new StreamReader(new MemoryStream(bytes), new UTF8Encoding(false, throwOnInvalidBytes: true), detectEncodingFromByteOrderMarks: true);
			return reader.ReadToEnd();
		}
		catch (DecoderFallbackException)
		{
			// Older Windows text files.
			return Encoding.Latin1.GetString(bytes);
		}
	}

	private static bool HasUnicodeMark(byte[] b) => b.Length >= 2 && ((b[0] == 0xFF && b[1] == 0xFE) || (b[0] == 0xFE && b[1] == 0xFF));

	private static string Pdf(string path)
	{
		using PdfDocument pdf = PdfDocument.Open(path);
		if (pdf.NumberOfPages > MaxPdfPages)
		{
			throw new ArgumentException("That PDF has over " + MaxPdfPages + " pages.");
		}
		StringBuilder sb = new StringBuilder();
		foreach (Page page in pdf.GetPages())
		{
			sb.Append(ContentOrderTextExtractor.GetText(page).Trim()).Append("\n\n");
			if (sb.Length > Playground.MaxChars)
			{
				break;
			}
		}
		if (sb.ToString().Trim().Length < pdf.NumberOfPages * 16)
		{
			throw new ArgumentException("That PDF has little or no text in it (it may be scanned pages). Try a version with real text.");
		}
		return sb.ToString();
	}

	private static string Word(byte[] bytes)
	{
		using ZipArchive zip = new ZipArchive(new MemoryStream(bytes), ZipArchiveMode.Read);
		ZipArchiveEntry entry = zip.GetEntry("word/document.xml") ?? throw new ArgumentException("That isn't a valid Word document.");
		XDocument doc = LoadXml(entry);
		XNamespace w = "http://schemas.openxmlformats.org/wordprocessingml/2006/main";
		return string.Join("\n\n", doc.Descendants(w + "p").Select((XElement p) => string.Concat(p.Descendants(w + "t").Select((XElement t) => t.Value))).Where((string p) => p.Trim().Length > 0));
	}

	private static (string, string) Html(string html, string name)
	{
		System.Text.RegularExpressions.Match m = System.Text.RegularExpressions.Regex.Match(html, "<title[^>]*>(.*?)</title>", System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.Singleline, TimeSpan.FromSeconds(1));
		string title = m.Success ? WebAccess.CleanText(m.Groups[1].Value, 120) : "";
		return (title.Length > 0 ? title : name, WebAccess.ReadableText(html));
	}

	/// <summary>An EPUB's chapters in reading order (its spine), with its own title.</summary>
	private static (string, string) Epub(byte[] bytes, string name)
	{
		using ZipArchive zip = new ZipArchive(new MemoryStream(bytes), ZipArchiveMode.Read);
		if (zip.GetEntry("META-INF/encryption.xml") != null && zip.Entries.Any((ZipArchiveEntry e) => e.FullName.EndsWith(".xhtml", StringComparison.OrdinalIgnoreCase) && e.Length > 0 && IsScrambled(e)))
		{
			throw new ArgumentException("That e-book is copy-protected (DRM), so it can't be read.");
		}
		List<string> order = new List<string>();
		string title = name;
		ZipArchiveEntry? container = zip.GetEntry("META-INF/container.xml");
		if (container != null)
		{
			XDocument c = LoadXml(container);
			string? opfPath = c.Descendants().FirstOrDefault((XElement e) => e.Name.LocalName == "rootfile")?.Attribute("full-path")?.Value;
			ZipArchiveEntry? opfEntry = opfPath == null ? null : zip.GetEntry(opfPath);
			if (opfEntry != null)
			{
				XDocument opf = LoadXml(opfEntry);
				string folder = opfPath!.Contains('/') ? opfPath[..(opfPath.LastIndexOf('/') + 1)] : "";
				string? own = opf.Descendants().FirstOrDefault((XElement e) => e.Name.LocalName == "title")?.Value?.Trim();
				if (!string.IsNullOrEmpty(own))
				{
					title = own;
				}
				Dictionary<string, string> manifest = opf.Descendants().Where((XElement e) => e.Name.LocalName == "item")
					.Where((XElement e) => e.Attribute("id") != null && e.Attribute("href") != null)
					.GroupBy((XElement e) => e.Attribute("id")!.Value).ToDictionary((IGrouping<string, XElement> g) => g.Key, (IGrouping<string, XElement> g) => g.First().Attribute("href")!.Value);
				foreach (XElement item in opf.Descendants().Where((XElement e) => e.Name.LocalName == "itemref"))
				{
					string? id = item.Attribute("idref")?.Value;
					if (id != null && manifest.TryGetValue(id, out string? href))
					{
						order.Add(Uri.UnescapeDataString(folder + href.Split('#')[0]));
					}
				}
			}
		}
		if (order.Count == 0)
		{
			order = zip.Entries.Select((ZipArchiveEntry e) => e.FullName).Where((string n) => n.EndsWith(".xhtml", StringComparison.OrdinalIgnoreCase) || n.EndsWith(".html", StringComparison.OrdinalIgnoreCase) || n.EndsWith(".htm", StringComparison.OrdinalIgnoreCase))
				.OrderBy((string n) => n, StringComparer.Ordinal).ToList();
		}
		StringBuilder sb = new StringBuilder();
		foreach (string part in order.Distinct())
		{
			ZipArchiveEntry? e = zip.GetEntry(part);
			if (e == null || e.Length > 20L * 1024 * 1024)
			{
				continue;
			}
			using StreamReader reader = new StreamReader(e.Open(), Encoding.UTF8);
			string chapter = WebAccess.ReadableText(reader.ReadToEnd());
			if (chapter.Length > 0)
			{
				sb.Append(chapter).Append("\n\n");
			}
			if (sb.Length > Playground.MaxChars)
			{
				break;
			}
		}
		return (title, sb.ToString());
	}

	private static bool IsScrambled(ZipArchiveEntry e)
	{
		using Stream s = e.Open();
		byte[] head = new byte[64];
		int n = s.Read(head, 0, head.Length);
		string start = Encoding.UTF8.GetString(head, 0, n);
		return !start.Contains('<');
	}

	private static XDocument LoadXml(ZipArchiveEntry entry)
	{
		if (entry.Length > 20L * 1024 * 1024)
		{
			throw new ArgumentException("That document is too large to read.");
		}
		using Stream input = entry.Open();
		using XmlReader reader = XmlReader.Create(input, new XmlReaderSettings { DtdProcessing = DtdProcessing.Ignore, XmlResolver = null, MaxCharactersInDocument = 40L * 1024 * 1024 });
		return XDocument.Load(reader);
	}
}
