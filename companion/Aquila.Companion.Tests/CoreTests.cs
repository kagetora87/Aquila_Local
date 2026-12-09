using System.IO.Compression;
using AquilaLocal.Companion;
using AquilaLocal.Companion.Cores;
using Microsoft.Data.Sqlite;
using Xunit;

namespace Aquila.Companion.Tests;

public class CoreTests
{
    /// <summary>A small Data folder laid out like the laptop's: two companions, shared books, chats and pictures.</summary>
    private static (string Data, PersonaRegistry Reg) Fixture(TempDir dir)
    {
        string data = Path.Combine(dir.Path, "Aquila Local 2.1", "Data");
        var reg = new PersonaRegistry(Path.Combine(data, "personas"));
        PersonaConfig vicki = TestPersona.Config();
        vicki.Avatar = "Vicki";
        reg.Register(vicki, "vicki", makeActive: true);
        reg.Register(TestPersona.Config("mae", "Mae"), "mae", makeActive: false);
        reg.Provision("vicki", TestPersona.T0);
        reg.Provision("mae", TestPersona.T0);
        Write(data, "personas/vicki/references/portrait.png", "png-portrait");
        Write(data, "personas/relationships.json", "{\"vicki\":\"mae\"}");
        Write(data, "living/vicki/journal.jsonl", "{\"text\":\"I painted the river\",\"picture\":\"C:\\\\Aquila\\\\Data\\\\pictures\\\\2026-12\\\\20261201-101010-river.png\"}\n");
        Write(data, "living/vicki/days/2026-12-01.jsonl", "{\"x\":1}\n");
        Write(data, "living/mae/journal.jsonl", "{\"text\":\"mae only\",\"picture\":\"20261202-111111-maes-cat.png\"}\n");
        Write(data, "living/standing.json", "{}");
        Write(data, "living/meetups/2026-12-02.jsonl", "{}\n");
        Write(data, "avatars/Vicki/wave/a.mp4", "video");
        Write(data, "avatars/Mae/wave/a.mp4", "mae-video");
        Write(data, "pictures/2026-12/20261201-101010-river.png", "river");
        Write(data, "pictures/2026-12/20261202-111111-maes-cat.png", "cat");
        Write(data, "pictures/2026-12/20261203-121212-in-chat.png", "chatpic");
        Write(data, "pictures/2026-11/unrelated.png", "nobody");
        Write(data, "chats/aaa.json", "{\"PersonaId\":\"vicki\",\"Turns\":[{\"Text\":\"look\",\"Image\":\"pictures/2026-12/20261203-121212-in-chat.png\"}]}");
        Write(data, "chats/bbb.json", "{\"PersonaId\":\"mae\",\"Guests\":[{\"PersonaId\":\"vicki\",\"Present\":false}]}");
        Write(data, "chats/ccc.json", "{\"PersonaId\":\"mae\",\"Guests\":[]}");
        Write(data, "chats/plain.json", "{\"PersonaId\":\"\"}");
        Write(data, "settings.json", "{}");
        return (data, reg);
    }

    private static void Write(string data, string rel, string text)
    {
        string p = Path.Combine(data, rel.Replace('/', Path.DirectorySeparatorChar));
        Directory.CreateDirectory(Path.GetDirectoryName(p)!);
        File.WriteAllText(p, text);
    }

    private static string Read(string data, string rel) => File.ReadAllText(Path.Combine(data, rel.Replace('/', Path.DirectorySeparatorChar)));

    private static HashSet<string> Entries(string zip)
    {
        using ZipArchive z = ZipFile.OpenRead(zip);
        return z.Entries.Select(e => e.FullName).ToHashSet();
    }

    [Fact]
    public void A_core_holds_everything_that_is_hers_and_nothing_of_anyone_elses()
    {
        using var dir = new TempDir();
        (string data, _) = Fixture(dir);
        var cores = new PersonaCores(data);

        CoreInfo core = cores.Make("vicki", CoreKinds.Manual, TestPersona.T0);

        Assert.Equal(Path.Combine(dir.Path, "Aquila Local 2.1", "Cores", "Vicki"), Path.GetDirectoryName(core.File));
        HashSet<string> e = Entries(core.File);
        Assert.Contains("core.json", e);
        Assert.Contains("data/personas/vicki/persona.json", e);
        Assert.Contains("data/personas/vicki/memory.db", e);
        Assert.Contains("data/personas/vicki/references/portrait.png", e);
        Assert.Contains("data/living/vicki/journal.jsonl", e);
        Assert.Contains("data/living/vicki/days/2026-12-01.jsonl", e);
        Assert.Contains("data/avatars/Vicki/wave/a.mp4", e);
        Assert.Contains("data/personas/relationships.json", e);
        Assert.Contains("data/living/standing.json", e);
        Assert.Contains("data/living/meetups/2026-12-02.jsonl", e);
        Assert.Contains("data/chats/aaa.json", e);
        Assert.Contains("data/chats/bbb.json", e);                       // a guest, even if she has left
        Assert.Contains("data/pictures/2026-12/20261201-101010-river.png", e);   // from her journal
        Assert.Contains("data/pictures/2026-12/20261203-121212-in-chat.png", e); // from her chat
        Assert.DoesNotContain("data/chats/ccc.json", e);
        Assert.DoesNotContain("data/chats/plain.json", e);
        Assert.DoesNotContain("data/living/mae/journal.jsonl", e);
        Assert.DoesNotContain("data/personas/mae/memory.db", e);
        Assert.DoesNotContain("data/avatars/Mae/wave/a.mp4", e);
        Assert.DoesNotContain("data/pictures/2026-12/20261202-111111-maes-cat.png", e);
        Assert.DoesNotContain("data/pictures/2026-11/unrelated.png", e);
        Assert.DoesNotContain("data/settings.json", e);
        Assert.Contains("personas/vicki", core.Manifest.OwnFolders);
        Assert.Contains("living/vicki", core.Manifest.OwnFolders);
        Assert.Contains("avatars/Vicki", core.Manifest.OwnFolders);
        Assert.Empty(Directory.GetFiles(Path.GetDirectoryName(core.File)!, "*.partial"));
    }

    [Fact]
    public void Her_memory_is_copied_whole_while_it_is_open()
    {
        using var dir = new TempDir();
        (string data, PersonaRegistry reg) = Fixture(dir);
        using (reg.OpenStore("vicki").Hold())
        {
            CoreInfo core = new PersonaCores(data).Make("vicki", CoreKinds.Manual, TestPersona.T0);
            string copy = Path.Combine(dir.Path, "copy.db");
            using (ZipArchive z = ZipFile.OpenRead(core.File))
            {
                z.GetEntry("data/personas/vicki/memory.db")!.ExtractToFile(copy);
            }
            using var c = new SqliteConnection("Data Source=" + copy + ";Pooling=False");
            c.Open();
            using SqliteCommand q = c.CreateCommand();
            q.CommandText = "PRAGMA integrity_check;";
            Assert.Equal("ok", q.ExecuteScalar() as string);
        }
    }

    [Fact]
    public void Restoring_brings_her_back_and_saves_who_she_was_first()
    {
        using var dir = new TempDir();
        (string data, PersonaRegistry reg) = Fixture(dir);
        var cores = new PersonaCores(data);
        CoreInfo core = cores.Make("vicki", CoreKinds.Manual, TestPersona.T0);

        // Things change after the backup: her journal, a new file of hers, Mae's journal and a shared book.
        Write(data, "living/vicki/journal.jsonl", "broken");
        Write(data, "living/vicki/stray.json", "{}");
        Write(data, "living/mae/journal.jsonl", "mae newer");
        Write(data, "personas/relationships.json", "{\"newer\":true}");
        File.Delete(Path.Combine(data, "chats", "aaa.json"));
        File.Delete(Path.Combine(data, "pictures", "2026-12", "20261201-101010-river.png"));

        RestoreResult r = cores.Restore(core.File, TestPersona.T0.AddHours(1));

        Assert.Contains("I painted the river", Read(data, "living/vicki/journal.jsonl"));
        Assert.False(File.Exists(Path.Combine(data, "living", "vicki", "stray.json")));
        Assert.Equal("mae newer", Read(data, "living/mae/journal.jsonl"));          // nobody else is touched
        Assert.Equal("{\"newer\":true}", Read(data, "personas/relationships.json"));  // shared: newer kept
        Assert.True(File.Exists(Path.Combine(data, "chats", "aaa.json")));            // missing: put back
        Assert.True(File.Exists(Path.Combine(data, "pictures", "2026-12", "20261201-101010-river.png")));
        Assert.Empty(Directory.GetDirectories(Path.Combine(data, "living"), "*.restoring-*"));
        Assert.NotNull(r.SafetyCore);
        Assert.Contains("broken", ReadEntry(r.SafetyCore!, "data/living/vicki/journal.jsonl"));
        Assert.Equal(CoreKinds.BeforeRestore, PersonaCores.ReadManifest(r.SafetyCore!).Kind);
        Assert.NotNull(reg.OpenStore("vicki"));
    }

    private static string ReadEntry(string zip, string name)
    {
        using ZipArchive z = ZipFile.OpenRead(zip);
        using var r = new StreamReader(z.GetEntry(name)!.Open());
        return r.ReadToEnd();
    }

    [Fact]
    public void A_core_moves_a_companion_to_a_fresh_install()
    {
        using var dir = new TempDir();
        (string data, _) = Fixture(dir);
        CoreInfo core = new PersonaCores(data).Make("vicki", CoreKinds.Manual, TestPersona.T0);

        string other = Path.Combine(dir.Path, "Other PC", "Data");
        Directory.CreateDirectory(other);
        var there = new PersonaCores(other);
        Assert.Equal(core.Manifest.Name, there.QueueRestore(core.File).Name);
        RestoreResult? r = there.ApplyPending(TestPersona.T0.AddDays(1))?.Restored;

        Assert.NotNull(r);
        Assert.True(r!.Registered);
        Assert.Null(r.SafetyCore);
        Assert.Null(there.ApplyPending(TestPersona.T0.AddDays(1)));               // done once only
        Assert.Equal("Vicki", there.Registry.LoadConfig("vicki").Name);
        Assert.True(File.Exists(Path.Combine(other, "avatars", "Vicki", "wave", "a.mp4")));
        Assert.True(File.Exists(Path.Combine(other, "chats", "bbb.json")));
        Assert.False(File.Exists(Path.Combine(other, "personas", "mae", "persona.json")));
        Assert.NotNull(there.Registry.OpenStore("vicki"));
    }

    [Fact]
    public void Old_cores_are_pruned_but_safety_cores_are_kept_apart()
    {
        using var dir = new TempDir();
        (string data, _) = Fixture(dir);
        var cores = new PersonaCores(data) { Keep = 2, KeepSafety = 1 };
        for (int i = 0; i < 4; i++)
        {
            cores.Make("vicki", CoreKinds.Daily, TestPersona.T0.AddDays(i));
        }
        cores.Make("vicki", CoreKinds.BeforeRestore, TestPersona.T0.AddDays(5));
        cores.Make("vicki", CoreKinds.BeforeRestore, TestPersona.T0.AddDays(6));

        List<CoreInfo> left = cores.List();
        Assert.Equal(2, left.Count(c => c.Manifest.Kind == CoreKinds.Daily));
        Assert.Equal(TestPersona.T0.AddDays(3), left.Where(c => c.Manifest.Kind == CoreKinds.Daily).Max(c => c.Manifest.Made));
        Assert.Single(left, c => c.Manifest.Kind == CoreKinds.BeforeRestore);
        Assert.Equal(TestPersona.T0.AddDays(3), cores.LastMade("vicki"));
        Assert.True(cores.Due(TestPersona.T0.AddDays(4), TimeSpan.FromHours(20)));   // Mae has none yet
        cores.MakeAll(CoreKinds.Daily, TestPersona.T0.AddDays(4));
        Assert.False(cores.Due(TestPersona.T0.AddDays(4).AddHours(2), TimeSpan.FromHours(20)));
    }

    [Fact]
    public void A_tampered_core_that_reaches_outside_is_refused_and_changes_nothing()
    {
        using var dir = new TempDir();
        (string data, _) = Fixture(dir);
        var cores = new PersonaCores(data);
        CoreInfo core = cores.Make("vicki", CoreKinds.Manual, TestPersona.T0);
        string bad = Path.Combine(dir.Path, "bad.zip");
        File.Copy(core.File, bad);
        using (ZipArchive z = ZipFile.Open(bad, ZipArchiveMode.Update))
        {
            CoreManifest m = PersonaCores.ReadManifest(core.File);
            m.OwnFolders.Add("living");
            z.GetEntry("core.json")!.Delete();
            using var w = new StreamWriter(z.CreateEntry("core.json").Open());
            w.Write(System.Text.Json.JsonSerializer.Serialize(m, new System.Text.Json.JsonSerializerOptions { PropertyNamingPolicy = System.Text.Json.JsonNamingPolicy.CamelCase }));
        }

        Assert.Throws<InvalidDataException>(() => cores.QueueRestore(bad));
        Assert.Throws<InvalidDataException>(() => cores.Restore(bad, TestPersona.T0));
        Assert.Equal("mae only", Read(data, "living/mae/journal.jsonl").Split('"')[3]);
        Assert.False(File.Exists(Path.Combine(data, PersonaCores.PendingName)));
    }

    [Fact]
    public void Removing_saves_her_first_takes_only_her_things_and_restore_brings_her_back()
    {
        using var dir = new TempDir();
        (string data, PersonaRegistry reg) = Fixture(dir);
        var cores = new PersonaCores(data) { Keep = 1 };
        cores.QueueRemoval("vicki");
        PersonaCores.RemoveResult? x = cores.ApplyPending(TestPersona.T0)?.Removed;

        Assert.NotNull(x);
        Assert.DoesNotContain(reg.Load().Personas, p => p.Id == "vicki");
        Assert.Contains(reg.Load().Personas, p => p.Id == "mae");
        Assert.False(Directory.Exists(Path.Combine(data, "personas", "vicki")));
        Assert.False(Directory.Exists(Path.Combine(data, "living", "vicki")));
        Assert.False(Directory.Exists(Path.Combine(data, "avatars", "Vicki")));
        Assert.False(File.Exists(Path.Combine(data, "chats", "aaa.json")));     // her own chat
        Assert.True(File.Exists(Path.Combine(data, "chats", "bbb.json")));      // Mae's chat she visited stays
        Assert.True(File.Exists(Path.Combine(data, "personas", "relationships.json")));
        Assert.True(Directory.Exists(Path.Combine(data, "avatars", "Mae")));
        Assert.Equal(1, x!.ChatsRemoved);

        // The removed core is never pruned by later backups.
        cores.MakeAll(CoreKinds.Daily, TestPersona.T0.AddDays(1));
        cores.MakeAll(CoreKinds.Daily, TestPersona.T0.AddDays(2));
        Assert.True(File.Exists(x.Core));

        RestoreResult r = cores.Restore(x.Core, TestPersona.T0.AddDays(3));
        Assert.True(r.Registered);
        Assert.Contains("I painted the river", Read(data, "living/vicki/journal.jsonl"));
        Assert.True(File.Exists(Path.Combine(data, "chats", "aaa.json")));
        Assert.NotNull(reg.OpenStore("vicki"));
    }

    [Fact]
    public void An_avatar_another_companion_uses_is_kept_on_removal()
    {
        using var dir = new TempDir();
        (string data, PersonaRegistry reg) = Fixture(dir);
        PersonaConfig mae = reg.LoadConfig("mae");
        mae.Avatar = "Vicki";
        mae.Save(reg.Resolve(reg.Entry("mae").ConfigPath));

        PersonaCores.RemoveResult x = new PersonaCores(data).Remove("vicki", TestPersona.T0);

        Assert.True(x.AvatarKept);
        Assert.True(File.Exists(Path.Combine(data, "avatars", "Vicki", "wave", "a.mp4")));
    }
}
