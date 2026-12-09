using System.Diagnostics;
using AquilaLocal.Companion;
using AquilaLocal.Companion.Cores;
using Microsoft.Data.Sqlite;

// CoreProbe <realData> <scratchFolder>: makes everyone's core from the real Data (read only) into scratch\Cores,
// then restores each into an empty scratch\NewPC\Data and checks the memories. Never writes to the real Data.
string data = args[0], scratch = args[1];
var cores = new PersonaCores(data, Path.Combine(scratch, "Cores"));
var sw = Stopwatch.StartNew();
var (made, problems) = cores.MakeAll(CoreKinds.Manual, DateTimeOffset.Now);
Console.WriteLine($"MAKE {sw.Elapsed.TotalSeconds:0.0}s, {made.Count} cores, problems: {problems.Count}");
foreach (string p in problems) Console.WriteLine("  PROBLEM " + p);
foreach (CoreInfo c in made)
{
    var m = c.Manifest;
    Console.WriteLine($"  {m.Name} ({m.PersonaId}): {c.Bytes / 1048576.0:0.0} MB zip, {m.Files.Count} files = own {m.Files.Count(f => f.Part == "own")} ({m.Files.Where(f => f.Part == "own").Sum(f => f.Bytes) / 1048576.0:0.0} MB), shared {m.Files.Count(f => f.Part == "shared")} ({m.Files.Where(f => f.Part == "shared").Sum(f => f.Bytes) / 1048576.0:0.0} MB), media {m.Files.Count(f => f.Part == "media")} ({m.Files.Where(f => f.Part == "media").Sum(f => f.Bytes) / 1048576.0:0.0} MB); chats {m.Files.Count(f => f.Path.StartsWith("chats/"))}; own folders: {string.Join(", ", m.OwnFolders)}");
}
string newData = Path.Combine(scratch, "NewPC", "Data");
Directory.CreateDirectory(newData);
var there = new PersonaCores(newData, Path.Combine(scratch, "NewPC", "Cores"));
foreach (CoreInfo c in made)
{
    sw.Restart();
    RestoreResult r = there.Restore(c.File, DateTimeOffset.Now);
    string db = there.Registry.Resolve(there.Registry.Entry(r.PersonaId).MemoryPath);
    using var con = new SqliteConnection("Data Source=" + db + ";Mode=ReadOnly;Pooling=False");
    con.Open();
    using var q = con.CreateCommand();
    q.CommandText = "PRAGMA integrity_check;";
    Console.WriteLine($"RESTORE {r.Name}: {sw.Elapsed.TotalSeconds:0.0}s replaced {r.Replaced}, added {r.AddedBack}, kept {r.KeptNewer}, registered {r.Registered}, memory {q.ExecuteScalar()}, config loads: {there.Registry.LoadConfig(r.PersonaId).Name}");
}
// Restore again over itself (the "undo" path with a safety core).
RestoreResult again = there.Restore(made[0].File, DateTimeOffset.Now.AddMinutes(1));
Console.WriteLine($"RESTORE-AGAIN {again.Name}: safety core {(again.SafetyCore != null ? Path.GetFileName(again.SafetyCore) : "none")}");
var removed = there.Remove(made[0].Manifest.PersonaId, DateTimeOffset.Now.AddMinutes(2));
Console.WriteLine($"REMOVE {removed.Name}: folders {removed.FoldersRemoved}, own chats {removed.ChatsRemoved}, still listed: {there.Registry.Load().Personas.Any(p => p.Id == removed.PersonaId)}");
var back = there.Restore(removed.Core, DateTimeOffset.Now.AddMinutes(3));
Console.WriteLine($"BACK {back.Name}: registered {back.Registered}, config loads: {there.Registry.LoadConfig(back.PersonaId).Name}");
Console.WriteLine("DONE");
