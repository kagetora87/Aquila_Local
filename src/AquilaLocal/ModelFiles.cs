using System;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;

namespace AquilaLocal;

/// <summary>
/// Models that come in several files ("…-00001-of-00002.gguf", "…-00002-of-00002.gguf"). The engine loads the
/// first part and finds the others beside it, so only the first part is a model you can choose; the later parts
/// are hidden from the model list. Sizes count every part.
/// </summary>
public static class ModelFiles
{
	private static readonly Regex Split = new Regex(@"-(\d{5})-of-(\d{5})\.gguf$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

	/// <summary>True for part 2, 3, … of a split model: not a model of its own.</summary>
	public static bool IsLaterPart(string path)
	{
		Match m = Split.Match(Path.GetFileName(path));
		return m.Success && int.TryParse(m.Groups[1].Value, out int part) && part > 1;
	}

	/// <summary>Files the model list may offer: not a vision projector, not a later part of a split model.</summary>
	public static bool IsChoosable(string path)
	{
		string name = Path.GetFileName(path);
		return !name.Contains("mmproj", StringComparison.OrdinalIgnoreCase) && !IsLaterPart(path);
	}

	/// <summary>All parts of the model that starts at <paramref name="path"/> (just that file when it isn't split).</summary>
	public static string[] Parts(string path)
	{
		Match m = Split.Match(Path.GetFileName(path));
		if (!m.Success || !int.TryParse(m.Groups[2].Value, out int count) || count < 2 || count > 999)
		{
			return new[] { path };
		}
		string folder = Path.GetDirectoryName(path) ?? "";
		string stem = Path.GetFileName(path).Substring(0, m.Index);
		return Enumerable.Range(1, count).Select((int i) => Path.Combine(folder, $"{stem}-{i:00000}-of-{count:00000}.gguf")).ToArray();
	}

	/// <summary>Bytes of every part that is present.</summary>
	public static long TotalBytes(string path)
	{
		long total = 0L;
		foreach (string part in Parts(path))
		{
			try
			{
				if (File.Exists(part))
				{
					total += new FileInfo(part).Length;
				}
			}
			catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
			{
			}
		}
		return total;
	}

	/// <summary>The name of a part that should be beside the first one but isn't, or null when all are there.</summary>
	public static string? MissingPart(string path) => Parts(path).Skip(1).FirstOrDefault((string p) => !File.Exists(p)) is string missing ? Path.GetFileName(missing) : null;
}
