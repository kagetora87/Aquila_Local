using System.Globalization;
using System.IO.Compression;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Data.Sqlite;

namespace AquilaLocal.Companion.Cores;

/// <summary>One file in a core, and how a restore treats it.</summary>
public sealed class CoreFile
{
    /// <summary>Path inside Data, with forward slashes (also its name inside the zip, under "data/").</summary>
    public string Path { get; set; } = "";

    public long Bytes { get; set; }

    /// <summary><see cref="CoreParts"/>: own (replaced on restore), shared or media (only put back when missing).</summary>
    public string Part { get; set; } = CoreParts.Own;
}

public static class CoreParts
{
    /// <summary>Only theirs: their persona folder, living folder, avatar and voice. A restore replaces these.</summary>
    public const string Own = "own";

    /// <summary>Shared with others (chats they're in, the story books, albums). A restore only puts back what's missing.</summary>
    public const string Shared = "shared";

    /// <summary>Pictures their memories and chats point at. A restore only puts back what's missing.</summary>
    public const string Media = "media";
}

public static class CoreKinds
{
    public const string Daily = "daily";
    public const string Manual = "manual";
    public const string BeforeRestore = "before-restore";

    /// <summary>Made when a companion is removed; never pruned, so they can always be brought back.</summary>
    public const string Removed = "removed";

    /// <summary>The kinds that rotate (newest few kept).</summary>
    public static bool Rotates(string kind) => kind == Daily || kind == Manual;
}

/// <summary>What's written as core.json at the top of every core.</summary>
public sealed class CoreManifest
{
    public int Version { get; set; } = 1;
    public string PersonaId { get; set; } = "";
    public string Name { get; set; } = "";
    public bool Self { get; set; }
    public string ConfigPath { get; set; } = "";
    public string MemoryPath { get; set; } = "";
    public DateTimeOffset Made { get; set; }
    public string Kind { get; set; } = CoreKinds.Manual;
    public string Machine { get; set; } = "";

    /// <summary>The folders (inside Data) that are wholly theirs; a restore swaps each one for the core's copy.</summary>
    public List<string> OwnFolders { get; set; } = new();

    public List<CoreFile> Files { get; set; } = new();
}

/// <summary>A core on disk, as listed.</summary>
public sealed record CoreInfo(string File, CoreManifest Manifest, long Bytes);

public sealed record RestoreResult(string PersonaId, string Name, int Replaced, int AddedBack, int KeptNewer, bool Registered, string? SafetyCore);

/// <summary>
/// Persona cores: one zip per companion (and the Self Construct) holding everything that makes them who they are,
/// so they can be backed up without the whole program. Kept in the Cores folder beside Data:
/// Cores\&lt;Name&gt;\&lt;Name&gt; 2026-12-09 0700.zip, with core.json inside describing it.
///
/// What goes in: their persona folder (sheet, private memory, pictures of them), living folder (journal, moods,
/// days, projects, works), their avatar set and cloned voice, every chat and scene they're part of, the shared
/// story books (relationships, realities, whereabouts, what just happened, talks, albums, places), and every
/// picture their memories or chats point at.
///
/// Restoring replaces only what is theirs alone (the current state is saved as a core first) and only puts
/// back shared things that are missing, so nobody else loses anything newer.
/// </summary>
public sealed class PersonaCores
{
    public const string ManifestName = "core.json";
    public const string PendingName = "core-restore-pending.json";
    private const string DataPrefix = "data/";

    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true, PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

    private static readonly HashSet<string> MediaExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".png", ".jpg", ".jpeg", ".webp", ".gif", ".bmp", ".mp4", ".webm", ".wav", ".mp3", ".ogg"
    };

    /// <summary>Top folders of Data that hold pictures someone's memories may point at.</summary>
    private static readonly string[] MediaFolders = { "pictures", "locations", "pasted" };

    /// <summary>The only places a companion's own folders can be (one level down): anything else in a core is refused.</summary>
    private static readonly HashSet<string> OwnParents = new(StringComparer.OrdinalIgnoreCase) { "personas", "living", "avatars", "voice-samples" };

    private static readonly Regex FileNamePattern = new(@"[A-Za-z0-9 _().,+.\-]{1,160}\.(?:png|jpe?g|webp|gif|bmp|mp4|webm|wav|mp3|ogg)", RegexOptions.IgnoreCase | RegexOptions.Compiled);

    public string DataRoot { get; }

    public string CoresRoot { get; }

    public PersonaRegistry Registry { get; }

    /// <summary>How many daily/manual cores to keep per persona (older ones are removed).</summary>
    public int Keep { get; set; } = 3;

    /// <summary>How many "before restore" safety cores to keep per persona.</summary>
    public int KeepSafety { get; set; } = 2;

    public PersonaCores(string dataRoot, string? coresRoot = null)
    {
        DataRoot = System.IO.Path.GetFullPath(dataRoot);
        CoresRoot = System.IO.Path.GetFullPath(coresRoot ?? DefaultCoresRoot(DataRoot));
        Registry = new PersonaRegistry(System.IO.Path.Combine(DataRoot, "personas"));
    }

    /// <summary>The Cores folder sits beside Data, in the program folder.</summary>
    public static string DefaultCoresRoot(string dataRoot) =>
        System.IO.Path.Combine(System.IO.Path.GetDirectoryName(System.IO.Path.GetFullPath(dataRoot).TrimEnd('\\', '/')) ?? dataRoot, "Cores");

    // ------------------------------------------------------------------ making

    /// <summary>Makes a core for every persona in the registry. One failing doesn't stop the others.</summary>
    public (List<CoreInfo> Made, List<string> Problems) MakeAll(string kind, DateTimeOffset now, CancellationToken cancel = default)
    {
        var made = new List<CoreInfo>();
        var problems = new List<string>();
        foreach (PersonaEntry e in Registry.Load().Personas)
        {
            cancel.ThrowIfCancellationRequested();
            try
            {
                made.Add(Make(e.Id, kind, now, cancel));
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is PersonaConfigException || ex is InvalidDataException || ex is SqliteException)
            {
                problems.Add((e.Name.Length > 0 ? e.Name : e.Id) + ": " + ex.Message);
            }
        }
        return (made, problems);
    }

    /// <summary>Makes one persona's core. Written to a .partial file, checked, then given its real name.</summary>
    public CoreInfo Make(string personaId, string kind, DateTimeOffset now, CancellationToken cancel = default)
    {
        PersonaEntry entry = Registry.Entry(personaId);
        CoreManifest manifest = new()
        {
            PersonaId = entry.Id,
            Name = entry.Name.Length > 0 ? entry.Name : entry.Id,
            Self = entry.Self,
            ConfigPath = entry.ConfigPath,
            MemoryPath = entry.MemoryPath,
            Made = now,
            Kind = kind,
            Machine = Environment.MachineName
        };
        Dictionary<string, string> picked = Collect(entry, manifest, cancel);
        string folder = System.IO.Path.Combine(CoresRoot, SafeName(manifest.Name));
        Directory.CreateDirectory(folder);
        string stamp = now.ToLocalTime().ToString("yyyy-MM-dd HHmm", CultureInfo.InvariantCulture);
        string baseName = SafeName(manifest.Name) + " " + stamp + (kind == CoreKinds.BeforeRestore ? " before restore" : kind == CoreKinds.Removed ? " removed" : "");
        string target = System.IO.Path.Combine(folder, baseName + ".zip");
        for (int n = 2; File.Exists(target); n++)
        {
            target = System.IO.Path.Combine(folder, baseName + " (" + n.ToString(CultureInfo.InvariantCulture) + ").zip");
        }
        string partial = target + ".partial";
        string scratch = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "aquila-core-" + Guid.NewGuid().ToString("N"));
        try
        {
            Directory.CreateDirectory(scratch);
            using (var zipStream = new FileStream(partial, FileMode.Create, FileAccess.Write, FileShare.None))
            using (var zip = new ZipArchive(zipStream, ZipArchiveMode.Create))
            {
                foreach (CoreFile f in manifest.Files.ToList())
                {
                    cancel.ThrowIfCancellationRequested();
                    string source = picked[f.Path];
                    long written = AddFile(zip, source, DataPrefix + f.Path, scratch, mustHave: f.Part == CoreParts.Own);
                    if (written < 0)
                    {
                        manifest.Files.Remove(f);
                    }
                    else
                    {
                        f.Bytes = written;
                    }
                }
                ZipArchiveEntry m = zip.CreateEntry(ManifestName, CompressionLevel.Optimal);
                using Stream ms = m.Open();
                JsonSerializer.Serialize(ms, manifest, Json);
            }
            Check(partial, manifest);
            File.Move(partial, target);
        }
        finally
        {
            TryDelete(partial);
            try
            {
                Directory.Delete(scratch, recursive: true);
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
            {
            }
        }
        Prune(personaId);
        return new CoreInfo(target, manifest, new FileInfo(target).Length);
    }

    /// <summary>Works out every file that belongs in this persona's core (Data-relative path → full path).</summary>
    private Dictionary<string, string> Collect(PersonaEntry entry, CoreManifest manifest, CancellationToken cancel)
    {
        var picked = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        void Add(string full, string part)
        {
            string rel = Relative(full);
            if (rel.Length == 0 || picked.ContainsKey(rel) || IsJunk(full))
            {
                return;
            }
            picked[rel] = full;
            manifest.Files.Add(new CoreFile { Path = rel, Part = part, Bytes = SafeLength(full) });
        }
        void AddFolder(string full, string part, bool own)
        {
            if (!Directory.Exists(full) || !IsInside(full, DataRoot) || Same(full, DataRoot))
            {
                return;
            }
            if (own && (Relative(full).Split('/').Length != 2 || !OwnParents.Contains(Relative(full).Split('/')[0])))
            {
                // Only folders one level inside personas, living, avatars or voice-samples can be swapped whole.
                own = false;
                part = CoreParts.Shared;
            }
            if (own)
            {
                string rel = Relative(full);
                if (!manifest.OwnFolders.Contains(rel, StringComparer.OrdinalIgnoreCase))
                {
                    manifest.OwnFolders.Add(rel);
                }
            }
            foreach (string f in SafeFiles(full))
            {
                Add(f, part);
            }
        }

        // Theirs alone.
        string configPath = Registry.Resolve(entry.ConfigPath);
        string memoryPath = Registry.Resolve(entry.MemoryPath);
        string personaFolder = System.IO.Path.GetDirectoryName(configPath) ?? Registry.Root;
        if (!Same(personaFolder, Registry.Root))
        {
            AddFolder(personaFolder, CoreParts.Own, own: true);
        }
        if (File.Exists(configPath))
        {
            Add(configPath, CoreParts.Own);
        }
        if (File.Exists(memoryPath))
        {
            Add(memoryPath, CoreParts.Own);
        }
        AddFolder(System.IO.Path.Combine(DataRoot, "living", entry.Id), CoreParts.Own, own: true);
        PersonaConfig? config = null;
        try
        {
            config = PersonaConfig.Load(configPath);
        }
        catch (PersonaConfigException)
        {
        }
        if (config != null)
        {
            string avatar = (config.Avatar ?? "").Trim();
            if (avatar.Length > 0)
            {
                string avatarFolder = System.IO.Path.GetFullPath(System.IO.Path.IsPathRooted(avatar) ? avatar : System.IO.Path.Combine(DataRoot, "avatars", avatar));
                AddFolder(avatarFolder, CoreParts.Own, own: true);
            }
            string voice = config.Voice ?? "";
            string voices = System.IO.Path.Combine(DataRoot, "voice-samples");
            if (voice.Length > 0 && Directory.Exists(voices))
            {
                foreach (string d in Directory.EnumerateDirectories(voices))
                {
                    if (voice.Contains(System.IO.Path.GetFileName(d), StringComparison.OrdinalIgnoreCase))
                    {
                        AddFolder(d, CoreParts.Own, own: true);
                    }
                }
            }
        }

        // Shared, but part of their story.
        foreach (string f in TopFiles(Registry.Root, "*.json"))
        {
            Add(f, CoreParts.Shared);
        }
        string living = System.IO.Path.Combine(DataRoot, "living");
        foreach (string f in TopFiles(living, "*.json"))
        {
            Add(f, CoreParts.Shared);
        }
        AddFolder(System.IO.Path.Combine(living, "meetups"), CoreParts.Shared, own: false);
        AddFolder(System.IO.Path.Combine(living, "playground"), CoreParts.Shared, own: false);
        string pictures = System.IO.Path.Combine(DataRoot, "pictures");
        AddFolder(System.IO.Path.Combine(pictures, "albums"), CoreParts.Shared, own: false);
        AddFolder(System.IO.Path.Combine(pictures, "feed"), CoreParts.Shared, own: false);
        foreach (string f in TopFiles(pictures, "*.json"))
        {
            Add(f, CoreParts.Shared);
        }
        foreach (string f in TopFiles(System.IO.Path.Combine(DataRoot, "locations"), "*.json"))
        {
            Add(f, CoreParts.Shared);
        }
        var chatFiles = new List<string>();
        foreach (string f in TopFiles(System.IO.Path.Combine(DataRoot, "chats"), "*.json"))
        {
            cancel.ThrowIfCancellationRequested();
            if (ChatHas(f, entry.Id))
            {
                Add(f, CoreParts.Shared);
                chatFiles.Add(f);
            }
        }
        string scenes = System.IO.Path.Combine(DataRoot, "scenes");
        if (Directory.Exists(scenes))
        {
            foreach (string d in Directory.EnumerateDirectories(scenes))
            {
                string sceneJson = System.IO.Path.Combine(d, "scene.json");
                if (File.Exists(sceneJson) && ReadShared(sceneJson).Contains("\"" + entry.Id + "\"", StringComparison.Ordinal))
                {
                    AddFolder(d, CoreParts.Shared, own: false);
                }
            }
        }

        // Pictures that their memories, days, chats and scenes point at.
        Dictionary<string, List<string>> media = MediaIndex();
        if (media.Count > 0)
        {
            var wanted = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (CoreFile f in manifest.Files.Where(f => f.Part == CoreParts.Own || chatFiles.Any(c => Same(c, picked[f.Path])) || f.Path.StartsWith("scenes/", StringComparison.OrdinalIgnoreCase)).ToList())
            {
                cancel.ThrowIfCancellationRequested();
                string full = picked[f.Path];
                if (MediaExtensions.Contains(System.IO.Path.GetExtension(full)))
                {
                    continue;
                }
                foreach (string name in NamesIn(full))
                {
                    wanted.Add(name);
                }
            }
            foreach (string name in wanted)
            {
                if (media.TryGetValue(name, out List<string>? hits))
                {
                    foreach (string hit in hits)
                    {
                        Add(hit, CoreParts.Media);
                    }
                }
            }
        }
        return picked;
    }

    /// <summary>Whether a chat is this persona's own or one they were a guest in.</summary>
    private static bool ChatHas(string chatFile, string personaId)
    {
        try
        {
            using FileStream s = OpenShared(chatFile);
            using JsonDocument doc = JsonDocument.Parse(s);
            JsonElement root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                return false;
            }
            if (Prop(root, "PersonaId") is JsonElement p && p.ValueKind == JsonValueKind.String && p.GetString() == personaId)
            {
                return true;
            }
            if (Prop(root, "Guests") is JsonElement g && g.ValueKind == JsonValueKind.Array)
            {
                foreach (JsonElement guest in g.EnumerateArray())
                {
                    if (guest.ValueKind == JsonValueKind.Object && Prop(guest, "PersonaId") is JsonElement gid && gid.ValueKind == JsonValueKind.String && gid.GetString() == personaId)
                    {
                        return true;
                    }
                }
            }
        }
        catch (Exception ex) when (ex is JsonException || ex is IOException || ex is UnauthorizedAccessException)
        {
        }
        return false;
    }

    private static JsonElement? Prop(JsonElement obj, string name)
    {
        foreach (JsonProperty p in obj.EnumerateObject())
        {
            if (string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase))
            {
                return p.Value;
            }
        }
        return null;
    }

    /// <summary>Every picture-like file name mentioned in a file (text, JSON lines, or the text inside a SQLite memory).</summary>
    private static IEnumerable<string> NamesIn(string file)
    {
        string text;
        try
        {
            using FileStream s = OpenShared(file);
            if (s.Length > 512L * 1024 * 1024)
            {
                return Array.Empty<string>();
            }
            using var ms = new MemoryStream();
            s.CopyTo(ms);
            // Latin1 keeps every byte, so names stored as UTF-8 text (JSON or SQLite) come through as ASCII.
            text = Encoding.Latin1.GetString(ms.GetBuffer(), 0, (int)ms.Length);
        }
        catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
        {
            return Array.Empty<string>();
        }
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (Match m in FileNamePattern.Matches(text))
        {
            // A name can sit at the end of a sentence ("she drew pasted picture 1.png"): try it from each space on.
            string v = m.Value.Trim();
            names.Add(v);
            for (int i = v.IndexOf(' '); i >= 0; i = v.IndexOf(' ', i + 1))
            {
                names.Add(v[(i + 1)..].Trim());
            }
        }
        return names;
    }

    /// <summary>File name → where it is, for every picture under the picture folders.</summary>
    private Dictionary<string, List<string>> MediaIndex()
    {
        var index = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
        foreach (string top in MediaFolders)
        {
            string folder = System.IO.Path.Combine(DataRoot, top);
            if (!Directory.Exists(folder))
            {
                continue;
            }
            foreach (string f in SafeFiles(folder))
            {
                if (!MediaExtensions.Contains(System.IO.Path.GetExtension(f)))
                {
                    continue;
                }
                string name = System.IO.Path.GetFileName(f);
                if (!index.TryGetValue(name, out List<string>? list))
                {
                    index[name] = list = new List<string>();
                }
                list.Add(f);
            }
        }
        return index;
    }

    /// <summary>
    /// Adds a file to the zip. SQLite files are copied through SQLite's own backup, so a memory in use is caught whole.
    /// -1 if it vanished, or (for shared things only) stayed locked. One of their own files that can't be read fails
    /// the whole core, because a restore would otherwise lose it.
    /// </summary>
    private static long AddFile(ZipArchive zip, string source, string entryName, string scratch, bool mustHave)
    {
        string from = source;
        if (IsSqlite(source))
        {
            from = System.IO.Path.Combine(scratch, Guid.NewGuid().ToString("N") + ".db");
            using (var src = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = source, Mode = SqliteOpenMode.ReadOnly, Pooling = false }.ToString()))
            using (var dst = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = from, Pooling = false }.ToString()))
            {
                src.Open();
                using (SqliteCommand wait = src.CreateCommand())
                {
                    wait.CommandText = "PRAGMA busy_timeout=10000;";
                    wait.ExecuteNonQuery();
                }
                dst.Open();
                src.BackupDatabase(dst);
            }
        }
        FileStream? input = null;
        for (int attempt = 1; input == null; attempt++)
        {
            try
            {
                input = OpenShared(from);
            }
            catch (Exception ex) when (ex is FileNotFoundException || ex is DirectoryNotFoundException)
            {
                return -1;
            }
            catch (IOException) when (attempt < 4)
            {
                // Something has it open for writing just now; give it a moment.
                Thread.Sleep(500);
            }
            catch (IOException) when (!mustHave)
            {
                return -1;
            }
        }
        using (input)
        {
            bool packed = MediaExtensions.Contains(System.IO.Path.GetExtension(source)) || source.EndsWith(".zip", StringComparison.OrdinalIgnoreCase);
            ZipArchiveEntry e = zip.CreateEntry(entryName, packed ? CompressionLevel.NoCompression : CompressionLevel.Fastest);
            try
            {
                e.LastWriteTime = File.GetLastWriteTime(source);
            }
            catch (ArgumentOutOfRangeException)
            {
            }
            using Stream output = e.Open();
            input.CopyTo(output);
            return input.Length;
        }
    }

    private static bool IsSqlite(string path)
    {
        if (!path.EndsWith(".db", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }
        try
        {
            using FileStream s = OpenShared(path);
            byte[] head = new byte[16];
            return s.Read(head, 0, 16) == 16 && Encoding.ASCII.GetString(head, 0, 15) == "SQLite format 3";
        }
        catch (IOException)
        {
            return false;
        }
    }

    /// <summary>Opens the finished zip again and makes sure every file is there.</summary>
    private static void Check(string zipPath, CoreManifest manifest)
    {
        using ZipArchive zip = ZipFile.OpenRead(zipPath);
        var names = new HashSet<string>(zip.Entries.Select(e => e.FullName), StringComparer.Ordinal);
        if (!names.Contains(ManifestName))
        {
            throw new InvalidDataException("The core came out without its description; it was not kept.");
        }
        foreach (CoreFile f in manifest.Files)
        {
            if (!names.Contains(DataPrefix + f.Path))
            {
                throw new InvalidDataException("The core came out missing " + f.Path + "; it was not kept.");
            }
        }
    }

    /// <summary>Keeps the newest few cores per persona (and the newest couple of "before restore" ones).</summary>
    private void Prune(string personaId)
    {
        List<CoreInfo> mine = List().Where(c => c.Manifest.PersonaId == personaId).ToList();
        foreach (CoreInfo old in mine.Where(c => CoreKinds.Rotates(c.Manifest.Kind)).OrderByDescending(c => c.Manifest.Made).Skip(Math.Max(1, Keep)))
        {
            TryDelete(old.File);
        }
        foreach (CoreInfo old in mine.Where(c => c.Manifest.Kind == CoreKinds.BeforeRestore).OrderByDescending(c => c.Manifest.Made).Skip(Math.Max(1, KeepSafety)))
        {
            TryDelete(old.File);
        }
    }

    // ------------------------------------------------------------------ listing

    /// <summary>Every core in the Cores folder, newest first. Unreadable zips are skipped.</summary>
    public List<CoreInfo> List()
    {
        var list = new List<CoreInfo>();
        if (!Directory.Exists(CoresRoot))
        {
            return list;
        }
        foreach (string f in Directory.EnumerateFiles(CoresRoot, "*.zip", SearchOption.AllDirectories))
        {
            CoreManifest? m = TryReadManifest(f);
            if (m != null)
            {
                list.Add(new CoreInfo(f, m, new FileInfo(f).Length));
            }
        }
        return list.OrderByDescending(c => c.Manifest.Made).ToList();
    }

    /// <summary>When this persona's newest core was made (null if none yet).</summary>
    public DateTimeOffset? LastMade(string personaId) =>
        List().Where(c => c.Manifest.PersonaId == personaId && CoreKinds.Rotates(c.Manifest.Kind)).Select(c => (DateTimeOffset?)c.Manifest.Made).FirstOrDefault();

    /// <summary>Whether anyone's newest core is older than <paramref name="every"/> (or missing).</summary>
    public bool Due(DateTimeOffset now, TimeSpan every)
    {
        List<CoreInfo> all = List();
        foreach (PersonaEntry e in Registry.Load().Personas)
        {
            DateTimeOffset? last = all.Where(c => c.Manifest.PersonaId == e.Id && CoreKinds.Rotates(c.Manifest.Kind)).Select(c => (DateTimeOffset?)c.Manifest.Made).FirstOrDefault();
            if (last == null || now - last.Value >= every)
            {
                return true;
            }
        }
        return false;
    }

    public static CoreManifest ReadManifest(string zipPath)
    {
        using ZipArchive zip = ZipFile.OpenRead(zipPath);
        ZipArchiveEntry? e = zip.GetEntry(ManifestName) ?? throw new InvalidDataException("This file isn't a companion core (it has no core.json).");
        using Stream s = e.Open();
        CoreManifest m = JsonSerializer.Deserialize<CoreManifest>(s, Json) ?? throw new InvalidDataException("This core's description is empty.");
        if (m.Version != 1 || !PersonaRegistry.IsValidId(m.PersonaId))
        {
            throw new InvalidDataException("This core was made by a different version of Aquila or is damaged.");
        }
        return m;
    }

    public static CoreManifest? TryReadManifest(string zipPath)
    {
        try
        {
            return ReadManifest(zipPath);
        }
        catch (Exception ex) when (ex is InvalidDataException || ex is IOException || ex is JsonException || ex is UnauthorizedAccessException || ex is NotSupportedException)
        {
            return null;
        }
    }

    // ------------------------------------------------------------------ restoring

    /// <summary>
    /// Asks for a restore at the next start (files in use can't be swapped while Aquila runs).
    /// Checks the core first, so a bad file is refused now rather than at startup.
    /// </summary>
    public CoreManifest QueueRestore(string zipPath)
    {
        CoreManifest m = ReadManifest(zipPath);
        Validate(zipPath, m);
        File.WriteAllText(System.IO.Path.Combine(DataRoot, PendingName), JsonSerializer.Serialize(new Pending { File = System.IO.Path.GetFullPath(zipPath), Asked = DateTimeOffset.Now }, Json));
        return m;
    }

    /// <summary>Asks for a companion to be removed at the next start (after a core of them is made).</summary>
    public void QueueRemoval(string personaId)
    {
        PersonaEntry e = Registry.Entry(personaId);
        File.WriteAllText(System.IO.Path.Combine(DataRoot, PendingName), JsonSerializer.Serialize(new Pending { Remove = e.Id, Asked = DateTimeOffset.Now }, Json));
    }

    private sealed class Pending
    {
        public string File { get; set; } = "";
        public string Remove { get; set; } = "";
        public DateTimeOffset Asked { get; set; }
    }

    /// <summary>What a pending start-up job did: a restore, or a removal (with the core they were saved to).</summary>
    public sealed record PendingResult(RestoreResult? Restored, RemoveResult? Removed);

    public sealed record RemoveResult(string PersonaId, string Name, string Core, int FoldersRemoved, int ChatsRemoved, bool AvatarKept);

    /// <summary>
    /// Removes a companion safely: a core of them is made and checked first (kept for good), then their own
    /// folders and their own chats go, and they leave the registry. Chats they were a guest in, and the shared
    /// story books, stay as they are. An avatar folder another companion also uses is kept.
    /// Only call while nothing has their files open (at startup).
    /// </summary>
    public RemoveResult Remove(string personaId, DateTimeOffset now)
    {
        RegistryManifest registry = Registry.Load();
        PersonaEntry entry = registry.Personas.FirstOrDefault(p => p.Id == personaId) ?? throw new PersonaConfigException($"No persona '{personaId}' in the registry.");
        CoreInfo core = Make(personaId, CoreKinds.Removed, now);
        Validate(core.File, core.Manifest);

        // Avatar folders other companions point at stay.
        var usedByOthers = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (PersonaEntry other in registry.Personas.Where(p => p.Id != personaId))
        {
            try
            {
                string avatar = (PersonaConfig.Load(Registry.Resolve(other.ConfigPath)).Avatar ?? "").Trim();
                if (avatar.Length > 0)
                {
                    usedByOthers.Add(System.IO.Path.GetFullPath(System.IO.Path.IsPathRooted(avatar) ? avatar : System.IO.Path.Combine(DataRoot, "avatars", avatar)).TrimEnd('\\', '/'));
                }
            }
            catch (PersonaConfigException)
            {
            }
        }
        // Leave the registry first, so a half-finished removal never leaves an entry pointing at missing files.
        Registry.Unregister(personaId);
        int folders = 0;
        bool avatarKept = false;
        foreach (string rel in core.Manifest.OwnFolders)
        {
            string folder = Full(rel);
            if (usedByOthers.Contains(folder.TrimEnd('\\', '/')))
            {
                avatarKept = true;
                continue;
            }
            if (Directory.Exists(folder))
            {
                Directory.Delete(folder, recursive: true);
                folders++;
            }
        }
        int chats = 0;
        foreach (CoreFile f in core.Manifest.Files.Where(f => f.Part == CoreParts.Shared && f.Path.StartsWith("chats/", StringComparison.OrdinalIgnoreCase)))
        {
            string chat = Full(f.Path);
            if (File.Exists(chat) && ChatIsTheirs(chat, personaId))
            {
                File.Delete(chat);
                chats++;
            }
        }
        return new RemoveResult(personaId, core.Manifest.Name, core.File, folders, chats, avatarKept);
    }

    /// <summary>Whether a chat is this persona's own (not one they were only a guest in).</summary>
    private static bool ChatIsTheirs(string chatFile, string personaId)
    {
        try
        {
            using FileStream s = OpenShared(chatFile);
            using JsonDocument doc = JsonDocument.Parse(s);
            return doc.RootElement.ValueKind == JsonValueKind.Object && Prop(doc.RootElement, "PersonaId") is JsonElement p && p.ValueKind == JsonValueKind.String && p.GetString() == personaId;
        }
        catch (Exception ex) when (ex is JsonException || ex is IOException || ex is UnauthorizedAccessException)
        {
            return false;
        }
    }

    /// <summary>
    /// Runs a restore or removal asked for before the restart. Call before anything opens persona files.
    /// Returns null when none was asked for; the pending note is removed either way so a bad core can't loop.
    /// </summary>
    public PendingResult? ApplyPending(DateTimeOffset now)
    {
        string note = System.IO.Path.Combine(DataRoot, PendingName);
        if (!File.Exists(note))
        {
            return null;
        }
        Pending? p;
        try
        {
            p = JsonSerializer.Deserialize<Pending>(File.ReadAllText(note), Json);
        }
        catch (JsonException)
        {
            p = null;
        }
        File.Delete(note);
        if (p == null)
        {
            return null;
        }
        if (p.Remove.Length > 0)
        {
            return new PendingResult(null, Remove(p.Remove, now));
        }
        return p.File.Length == 0 ? null : new PendingResult(Restore(p.File, now), null);
    }

    /// <summary>Restores a persona from a core. Only call while nothing has their files open (at startup).</summary>
    public RestoreResult Restore(string zipPath, DateTimeOffset now)
    {
        CoreManifest m = ReadManifest(zipPath);
        Validate(zipPath, m);
        RegistryManifest registry = Registry.Load();
        PersonaEntry? existing = registry.Personas.FirstOrDefault(e => e.Id == m.PersonaId);
        if (existing == null && m.Self && registry.SelfEntry != null)
        {
            throw new PersonaConfigException("There's already a Self Construct (" + registry.SelfEntry.Name + "), so this one can't be added beside it.");
        }

        // 1. Save who they are now, so this can be undone.
        string? safety = null;
        if (existing != null)
        {
            safety = Make(existing.Id, CoreKinds.BeforeRestore, now).File;
        }

        using ZipArchive zip = ZipFile.OpenRead(zipPath);
        string stamp = now.ToString("yyyyMMddHHmmss", CultureInfo.InvariantCulture);

        // 2. Swap their own folders: set the current ones aside, unpack, and only then remove what was set aside.
        var setAside = new List<(string Folder, string Aside)>();
        int replaced = 0;
        try
        {
            foreach (string rel in m.OwnFolders)
            {
                string folder = Full(rel);
                if (Directory.Exists(folder))
                {
                    string aside = folder.TrimEnd('\\', '/') + ".restoring-" + stamp;
                    Directory.Move(folder, aside);
                    setAside.Add((folder, aside));
                }
            }
            foreach (CoreFile f in m.Files.Where(f => f.Part == CoreParts.Own))
            {
                string target = Full(f.Path);
                Directory.CreateDirectory(System.IO.Path.GetDirectoryName(target)!);
                Extract(zip, f, target);
                replaced++;
            }
        }
        catch
        {
            // Put everything back as it was (folders that weren't there before go again).
            foreach (string rel in m.OwnFolders)
            {
                string folder = Full(rel);
                if (Directory.Exists(folder))
                {
                    Directory.Delete(folder, recursive: true);
                }
            }
            foreach ((string folder, string aside) in setAside)
            {
                Directory.Move(aside, folder);
            }
            throw;
        }
        foreach ((_, string aside) in setAside)
        {
            try
            {
                Directory.Delete(aside, recursive: true);
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
            {
            }
        }

        // 3. Shared things and pictures: only what's missing comes back, so nobody loses anything newer.
        int added = 0, kept = 0;
        foreach (CoreFile f in m.Files.Where(f => f.Part != CoreParts.Own))
        {
            if (f.Path.Equals("personas/" + PersonaRegistry.ManifestName, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }
            string target = Full(f.Path);
            if (File.Exists(target))
            {
                kept++;
                continue;
            }
            Directory.CreateDirectory(System.IO.Path.GetDirectoryName(target)!);
            Extract(zip, f, target);
            added++;
        }

        // 4. Put them back on the list of companions if they'd gone (or this is a new PC).
        bool registered = false;
        if (existing == null)
        {
            registered = Registry.AddEntry(new PersonaEntry { Id = m.PersonaId, Name = m.Name, ConfigPath = m.ConfigPath, MemoryPath = m.MemoryPath, Self = m.Self });
        }
        return new RestoreResult(m.PersonaId, m.Name, replaced, added, kept, registered, safety);
    }

    /// <summary>Refuses a core whose paths would land outside Data, or that is missing files it lists.</summary>
    private void Validate(string zipPath, CoreManifest m)
    {
        using ZipArchive zip = ZipFile.OpenRead(zipPath);
        var names = new HashSet<string>(zip.Entries.Select(e => e.FullName), StringComparer.Ordinal);
        foreach (string rel in m.OwnFolders)
        {
            string full = Full(rel);
            string[] parts = rel.Replace('\\', '/').Split('/', StringSplitOptions.RemoveEmptyEntries);
            if (!IsInside(full, DataRoot) || parts.Length != 2 || parts.Contains("..") || !OwnParents.Contains(parts[0]))
            {
                throw new InvalidDataException("This core points outside a companion's own folders, so it wasn't used.");
            }
        }
        foreach (CoreFile f in m.Files)
        {
            if (!IsInside(Full(f.Path), DataRoot))
            {
                throw new InvalidDataException("This core points outside Aquila's Data folder, so it wasn't used.");
            }
            if (!names.Contains(DataPrefix + f.Path))
            {
                throw new InvalidDataException("This core is incomplete (missing " + f.Path + "), so it wasn't used.");
            }
        }
        foreach (string p in new[] { m.ConfigPath, m.MemoryPath })
        {
            if (!IsInside(Registry.Resolve(p), DataRoot))
            {
                throw new InvalidDataException("This core's companion lives outside Aquila's Data folder, so it wasn't used.");
            }
        }
    }

    private static void Extract(ZipArchive zip, CoreFile f, string target)
    {
        ZipArchiveEntry e = zip.GetEntry(DataPrefix + f.Path) ?? throw new InvalidDataException("The core is missing " + f.Path + ".");
        string tmp = target + ".restoring";
        e.ExtractToFile(tmp, overwrite: true);
        File.Move(tmp, target, overwrite: true);
        try
        {
            File.SetLastWriteTime(target, e.LastWriteTime.LocalDateTime);
        }
        catch (Exception ex) when (ex is IOException || ex is ArgumentOutOfRangeException || ex is UnauthorizedAccessException)
        {
        }
    }

    // ------------------------------------------------------------------ helpers

    /// <summary>Copies a finished core to another folder (OneDrive, a USB stick) and keeps that folder pruned the same way.</summary>
    public string CopyTo(CoreInfo core, string folder)
    {
        string dest = System.IO.Path.Combine(folder, SafeName(core.Manifest.Name));
        Directory.CreateDirectory(dest);
        string target = System.IO.Path.Combine(dest, System.IO.Path.GetFileName(core.File));
        File.Copy(core.File, target + ".partial", overwrite: true);
        File.Move(target + ".partial", target, overwrite: true);
        var there = new PersonaCores(DataRoot, folder) { Keep = Keep, KeepSafety = KeepSafety };
        there.Prune(core.Manifest.PersonaId);
        return target;
    }

    public static string SafeName(string name)
    {
        var sb = new StringBuilder();
        foreach (char c in name.Trim())
        {
            sb.Append(System.IO.Path.GetInvalidFileNameChars().Contains(c) || c == '/' || c == '\\' || c == ':' ? '_' : c);
        }
        string s = sb.ToString().Trim('.', ' ');
        return s.Length == 0 ? "Companion" : s;
    }

    private string Relative(string full) =>
        IsInside(full, DataRoot) ? System.IO.Path.GetRelativePath(DataRoot, full).Replace('\\', '/') : "";

    private string Full(string rel) => System.IO.Path.GetFullPath(System.IO.Path.Combine(DataRoot, rel.Replace('/', System.IO.Path.DirectorySeparatorChar)));

    private static bool IsInside(string path, string root)
    {
        string p = System.IO.Path.GetFullPath(path).TrimEnd('\\', '/');
        string r = System.IO.Path.GetFullPath(root).TrimEnd('\\', '/');
        return p.Equals(r, StringComparison.OrdinalIgnoreCase) || p.StartsWith(r + System.IO.Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
    }

    private static bool Same(string a, string b) =>
        System.IO.Path.GetFullPath(a).TrimEnd('\\', '/').Equals(System.IO.Path.GetFullPath(b).TrimEnd('\\', '/'), StringComparison.OrdinalIgnoreCase);

    /// <summary>Temporary and lock files that mean nothing on their own.</summary>
    private static bool IsJunk(string path)
    {
        string name = System.IO.Path.GetFileName(path);
        return name.EndsWith(".tmp", StringComparison.OrdinalIgnoreCase)
            || name.EndsWith(".partial", StringComparison.OrdinalIgnoreCase)
            || name.EndsWith(".restoring", StringComparison.OrdinalIgnoreCase)
            || name.EndsWith("-wal", StringComparison.OrdinalIgnoreCase)
            || name.EndsWith("-shm", StringComparison.OrdinalIgnoreCase)
            || name.EndsWith("-journal", StringComparison.OrdinalIgnoreCase);
    }

    private static IEnumerable<string> SafeFiles(string folder)
    {
        try
        {
            return Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories).ToList();
        }
        catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
        {
            return Array.Empty<string>();
        }
    }

    private static IEnumerable<string> TopFiles(string folder, string pattern) =>
        Directory.Exists(folder) ? Directory.EnumerateFiles(folder, pattern, SearchOption.TopDirectoryOnly).ToList() : new List<string>();

    private static FileStream OpenShared(string path) =>
        new(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);

    private static string ReadShared(string path)
    {
        try
        {
            using FileStream s = OpenShared(path);
            using var r = new StreamReader(s);
            return r.ReadToEnd();
        }
        catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
        {
            return "";
        }
    }

    private static long SafeLength(string path)
    {
        try
        {
            return new FileInfo(path).Length;
        }
        catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
        {
            return 0;
        }
    }

    private static void TryDelete(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
        {
        }
    }
}
