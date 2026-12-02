using AquilaLocal.Companion.Pictures;

namespace AquilaLocal.Companion.Helpers;

/// <summary>A file to copy to a helper: where it goes there, where it is here, and its size.</summary>
public sealed record HelperCopy(string Path, string Local, long Bytes);

/// <summary>
/// Works out what a helper PC needs from the laptop for the jobs it's given: the picture engine and picture model
/// files (same folder layout as the laptop's imagegen folder), and a small chat model for background chores.
/// </summary>
public static class HelperSetup
{
    /// <summary>Context the helper's chores model reads at once: room for a long summary pass, small enough for 8 GB.</summary>
    public const int ChoresContext = 16384;

    /// <summary>The picture engine plus every file the chosen models need. Throws when the laptop itself lacks one.</summary>
    public static List<HelperCopy> PictureFiles(PictureKit laptop, IEnumerable<string> models)
    {
        var list = new List<HelperCopy>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (!Directory.Exists(laptop.EngineFolder))
        {
            throw new PersonaConfigException("The picture engine isn't on this computer (" + laptop.EngineFolder + "), so there's nothing to copy.");
        }
        foreach (string file in Directory.GetFiles(laptop.EngineFolder).OrderBy(f => f, StringComparer.OrdinalIgnoreCase))
        {
            Add("sd/" + Path.GetFileName(file), file);
        }
        foreach (string model in models)
        {
            PictureModelFiles files = laptop.Resolve(model);
            foreach (string f in new[] { files.Diffusion, files.TextEncoder, files.Vae, files.Vision ?? "" })
            {
                if (f.Length > 0)
                {
                    Add("models/" + Path.GetFileName(f), f);
                }
            }
        }
        return list;

        void Add(string path, string local)
        {
            string? safe = HelperProtocol.SafeRelative(path);
            if (safe != null && seen.Add(safe))
            {
                list.Add(new HelperCopy(safe, local, new FileInfo(local).Length));
            }
        }
    }

    /// <summary>
    /// The chat model for background chores on a card with this much memory: a "gemma-4-12b" file when there is one
    /// (same family as the companions' own model, and uncensored, so it summarises any chat without refusing), else
    /// the largest other model that leaves room for Windows. Vision files and models over the budget are
    /// never chosen. Null when nothing fits.
    /// </summary>
    public static string? ChoresModel(IEnumerable<string> laptopModels, long vramBytes)
    {
        // The helper's engine fits what doesn't quite fit by keeping a few layers on the processor, so allow
        // models up to the card's size less room for Windows and the working memory.
        long budget = vramBytes - (5L << 28);
        var fits = laptopModels
            .Where(f => f.EndsWith(".gguf", StringComparison.OrdinalIgnoreCase))
            .Where(f => !Path.GetFileName(f).Contains("mmproj", StringComparison.OrdinalIgnoreCase))
            .Select(f => (File: f, Bytes: SafeLength(f)))
            .Where(x => x.Bytes > 200L << 20 && x.Bytes <= budget)
            .ToList();
        var preferred = fits.Where(x => Path.GetFileName(x.File).Contains("gemma-4-12b", StringComparison.OrdinalIgnoreCase)).OrderByDescending(x => x.Bytes).ToList();
        if (preferred.Count > 0)
        {
            return preferred[0].File;
        }
        return fits.OrderByDescending(x => x.Bytes).Select(x => x.File).FirstOrDefault();
    }

    private static long SafeLength(string f)
    {
        try
        {
            return new FileInfo(f).Length;
        }
        catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
        {
            return 0;
        }
    }

    /// <summary>What's still to copy, given what the helper already holds (a file of the same size counts as there).</summary>
    public static List<HelperCopy> Missing(IEnumerable<HelperCopy> wanted, IEnumerable<HelperFile> there)
    {
        var have = there.GroupBy(f => f.Path, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First().Bytes, StringComparer.OrdinalIgnoreCase);
        return wanted.Where(w => !have.TryGetValue(w.Path, out long b) || b != w.Bytes).ToList();
    }

    /// <summary>"6.9 GB", "340 MB".</summary>
    public static string Size(long bytes) => bytes >= 1L << 30 ? $"{bytes / (double)(1L << 30):0.0} GB" : $"{Math.Max(1, bytes >> 20):N0} MB";

    /// <summary>
    /// A rough copy time over home Wi-Fi in words (about 25 MB/s is typical for 5 GHz Wi-Fi to a desktop; a cable
    /// is several times faster).
    /// </summary>
    public static string CopyTime(long bytes)
    {
        double minutes = bytes / (25.0 * (1 << 20)) / 60.0;
        return minutes < 1.5 ? "about a minute" : $"about {Math.Ceiling(minutes):0} minutes";
    }
}
