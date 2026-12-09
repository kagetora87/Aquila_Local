using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace AquilaLocal;

/// <summary>
/// A plain text file per model, Data\writing-style\&lt;model&gt;.txt, that you can edit yourself: its words are added
/// to the end of every instruction that model gets (chats, thoughts, Answer for me, everything). It's re-read when
/// saved, so the next reply already uses it, no restart. Lines starting with # are notes to you and are skipped.
/// Qwen4 starts with a plain-spoken style note (Dec 2026); every other model starts empty, so nothing changes for it.
/// </summary>
public static class WritingStyle
{
	public const string Header =
		"# HOW THIS MODEL WRITES\n" +
		"# Everything below these # lines is added to the end of every instruction this model gets:\n" +
		"# chats, Answer for me, thoughts, outings, talks between companions, everything.\n" +
		"# Edit it, save (Ctrl+S), and the next reply uses it. No restart needed.\n" +
		"# Delete everything below to switch it off. Lines starting with # are ignored.\n" +
		"# Tip: say what you DO want, with a short example of the kind of line you like. Models copy examples.\n" +
		"# The default text for this model is kept in the same folder as <name>.default.txt.\n\n";

	public const string Qwen4Default =
		"How to write (defaults: if the character description above says how this character talks or writes, such as poetic, flowery, formal, chatty or long-winded, follow that instead of these defaults): " +
		"like a real person talking or texting, not like a novelist. Plain everyday words, mostly what people say and do, short sentences. " +
		"No clever metaphors, quirky asides, wry observations about yourself, or poetic description; no em-dashes. Keep any narration to a brief line of action. " +
		"When flirting or being intimate, sound like a real adult who wants the other person: simple, direct lines that say plainly what you want and feel; no witty banter, wordplay, or self-aware jokes about the moment. " +
		"Keep replies about as long as a person would actually say or text in the moment: most are a short paragraph or two (under about 150 words); go longer only when a scene is truly moving forward. " +
		"Say each thing once, stop when the moment lands, and never pad to fill space. Inventing fresh story details is good; dressing them up in fancy prose is not.";

	private static readonly Regex SplitSuffix = new Regex(@"-\d{5}-of-\d{5}$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

	public static string Folder(string dataRoot) => Path.Combine(dataRoot, "writing-style");

	/// <summary>The file's name for a model: "qwen4" for every Qwen4 35B file, otherwise the model file's own name.</summary>
	public static string KeyFor(string modelPath, ModelInfo model)
	{
		if (model.IsQwen4Moe)
		{
			return "qwen4";
		}
		string stem = SplitSuffix.Replace(Path.GetFileNameWithoutExtension(modelPath), "");
		string safe = new string(stem.Select((char c) => Path.GetInvalidFileNameChars().Contains(c) ? '_' : c).ToArray());
		return safe.Length > 0 ? safe : "model";
	}

	/// <summary>The style file for a model, created with its default the first time.</summary>
	public static string Ensure(string dataRoot, string modelPath, ModelInfo model)
	{
		string folder = Folder(dataRoot);
		string key = KeyFor(modelPath, model);
		string file = Path.Combine(folder, key + ".txt");
		try
		{
			Directory.CreateDirectory(folder);
			string body = model.IsQwen4Moe ? Qwen4Default : "";
			if (!File.Exists(file))
			{
				File.WriteAllText(file, Header + body + (body.Length > 0 ? "\n" : ""), new UTF8Encoding(false));
			}
			if (body.Length > 0)
			{
				File.WriteAllText(Path.Combine(folder, key + ".default.txt"), Header + body + "\n", new UTF8Encoding(false));
			}
		}
		catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
		{
		}
		return file;
	}

	private static readonly object gate = new object();

	private static string cachedPath = "";

	private static DateTime cachedStamp;

	private static string cachedText = "";

	/// <summary>The words to add (empty when the file is empty, missing or only notes). Re-read only when saved.</summary>
	public static string Read(string file)
	{
		if (file.Length == 0)
		{
			return "";
		}
		try
		{
			DateTime stamp = File.Exists(file) ? File.GetLastWriteTimeUtc(file) : DateTime.MinValue;
			lock (gate)
			{
				if (file == cachedPath && stamp == cachedStamp)
				{
					return cachedText;
				}
			}
			string text = stamp == DateTime.MinValue ? "" : Clean(File.ReadAllText(file));
			lock (gate)
			{
				cachedPath = file;
				cachedStamp = stamp;
				cachedText = text;
			}
			return text;
		}
		catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
		{
			lock (gate)
			{
				return file == cachedPath ? cachedText : "";
			}
		}
	}

	public static string Clean(string raw) =>
		string.Join("\n", raw.Replace("\r\n", "\n").Split('\n').Where((string l) => !l.TrimStart().StartsWith("#", StringComparison.Ordinal))).Trim();
}
