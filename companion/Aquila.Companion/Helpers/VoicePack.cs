using System.IO.Compression;

namespace AquilaLocal.Companion.Helpers;

/// <summary>
/// Her voice runtime, packed into one file to send to a helper PC: the bundled Python (with its CUDA torch), the Kitten
/// voice model her cloned voice uses, and the speech worker. The other speech model (Qwen, about 4 GB) stays behind:
/// cloned and Kitten voices don't need it. Stored without compression (the files are already compressed or binary), so
/// packing is about as fast as copying.
/// </summary>
public static class VoicePack
{
    /// <summary>The parts of the speech folder that go along.</summary>
    public static readonly IReadOnlyList<string> Folders = new[] { "python", Path.Combine("models", "kitten"), "kitten-hub", "kitten-packages", "licenses" };

    public const string Worker = "SpeechWorker.py";

    /// <summary>Everything that goes in: (file on this PC, name in the pack). Missing parts mean the voice can't go.</summary>
    public static List<(string File, string Entry)> Contents(string speechFolder, string workerScript)
    {
        var list = new List<(string, string)>();
        foreach (string folder in Folders)
        {
            string dir = Path.Combine(speechFolder, folder);
            if (!Directory.Exists(dir))
            {
                if (folder == "licenses")
                {
                    continue;
                }
                throw new IOException("Her voice files aren't complete on this PC (" + folder + " is missing), so they can't be sent.");
            }
            foreach (string f in Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories))
            {
                list.Add((f, Path.GetRelativePath(speechFolder, f).Replace('\\', '/')));
            }
        }
        foreach (string f in Directory.EnumerateFiles(speechFolder, "*.json"))
        {
            list.Add((f, Path.GetFileName(f)));
        }
        if (!File.Exists(workerScript))
        {
            throw new IOException("The speech worker is missing beside Aquila, so her voice can't be sent.");
        }
        list.Add((workerScript, Worker));
        return list;
    }

    public static long Size(IEnumerable<(string File, string Entry)> contents) => contents.Sum(c => new FileInfo(c.File).Length);

    /// <summary>Writes the pack; progress is bytes packed of the total.</summary>
    public static void Build(IReadOnlyList<(string File, string Entry)> contents, string zipPath, Action<long, long>? progress, CancellationToken ct)
    {
        long total = Size(contents);
        long done = 0;
        string temp = zipPath + ".building";
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(zipPath))!);
        using (var zip = ZipFile.Open(temp, ZipArchiveMode.Create))
        {
            foreach ((string file, string entry) in contents)
            {
                ct.ThrowIfCancellationRequested();
                zip.CreateEntryFromFile(file, entry, CompressionLevel.NoCompression);
                done += new FileInfo(file).Length;
                progress?.Invoke(done, total);
            }
        }
        File.Move(temp, zipPath, overwrite: true);
    }

    /// <summary>On the helper: unpacks into <paramref name="speechFolder"/>, replacing what was there only once it's all out.</summary>
    public static void Unpack(string zipPath, string speechFolder)
    {
        string fresh = speechFolder + ".new";
        if (Directory.Exists(fresh))
        {
            Directory.Delete(fresh, recursive: true);
        }
        ZipFile.ExtractToDirectory(zipPath, fresh);
        if (!File.Exists(Path.Combine(fresh, "python", "python.exe")) && !File.Exists(Path.Combine(fresh, "python", "python")))
        {
            Directory.Delete(fresh, recursive: true);
            throw new IOException("The voice pack is incomplete (no Python in it).");
        }
        if (Directory.Exists(speechFolder))
        {
            Directory.Delete(speechFolder, recursive: true);
        }
        Directory.Move(fresh, speechFolder);
    }

    public static bool Ready(string speechFolder) => File.Exists(Path.Combine(speechFolder, "python", "python.exe")) && File.Exists(Path.Combine(speechFolder, Worker));
}
