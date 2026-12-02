using System.Globalization;
using System.Text.Json;

namespace AquilaLocal.Companion.Group;

/// <summary>
/// A reality: a named group of companions with their own story. Only the active reality goes on: everyone in
/// the others is frozen in time (no thoughts, dreams or talks), and when their reality is brought back they
/// simply carry on in the present, without noticing the pause.
/// </summary>
public sealed class Reality
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Name { get; set; } = "";
    public List<string> PersonaIds { get; set; } = new();
    /// <summary>When it was set aside (null while active, or if it never was).</summary>
    public DateTimeOffset? FrozenAt { get; set; }
    /// <summary>How long it was set aside, the last time it came back.</summary>
    public TimeSpan LastPause { get; set; }
    /// <summary>Companions who haven't yet been told, in their first message back, that time moved on.</summary>
    public List<string> ToTell { get; set; } = new();
    /// <summary>The Self Construct's own reality, the inner universe: only it lives there.</summary>
    public bool Inner { get; set; }
    /// <summary>Its companions go on living (thinking, outings, talks with each other) while it's paused.</summary>
    public bool KeepsLiving { get; set; }
}

/// <summary>The realities and which one is active, in Data\personas\realities.json. Each companion is in exactly one.</summary>
public sealed class RealityBook
{
    private static readonly JsonSerializerOptions Options = new() { WriteIndented = true };

    public const string DefaultName = "Main";

    public const string InnerName = "Inner universe";

    public string Path { get; }

    public List<Reality> All { get; private set; } = new();

    public string ActiveId { get; set; } = "";

    /// <summary>Every reality goes on living while paused (new ones too).</summary>
    public bool AllKeepLiving { get; set; }

    private sealed class Saved
    {
        public string Active { get; set; } = "";
        public bool AllKeepLiving { get; set; }
        public List<Reality> Realities { get; set; } = new();
    }

    public RealityBook(string path)
    {
        Path = path;
        Reload();
    }

    public void Reload()
    {
        All = new List<Reality>();
        ActiveId = "";
        if (!File.Exists(Path))
        {
            return;
        }
        try
        {
            Saved s = JsonSerializer.Deserialize<Saved>(File.ReadAllText(Path)) ?? new Saved();
            All = s.Realities;
            ActiveId = s.Active;
            AllKeepLiving = s.AllKeepLiving;
        }
        catch (JsonException ex)
        {
            throw new PersonaConfigException("The realities file (" + Path + ") isn't valid: " + ex.Message, ex);
        }
    }

    public void Save()
    {
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(System.IO.Path.GetFullPath(Path))!);
        string tmp = Path + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(new Saved { Active = ActiveId, AllKeepLiving = AllKeepLiving, Realities = All }, Options));
        File.Move(tmp, Path, overwrite: true);
    }

    public Reality Active => All.FirstOrDefault(r => r.Id == ActiveId) ?? All.First();

    /// <summary>
    /// Makes sure there's at least one reality and that every companion is in one: anyone new joins the active
    /// reality; companions that no longer exist are dropped. True if anything changed.
    /// </summary>
    public bool Ensure(IEnumerable<string> personaIds, string? selfId = null)
    {
        bool changed = false;
        if (!All.Any(r => !r.Inner))
        {
            All.Insert(0, new Reality { Name = DefaultName });
            changed = true;
        }
        HashSet<string> exist = personaIds.ToHashSet(StringComparer.OrdinalIgnoreCase);
        bool hasSelf = selfId != null && exist.Contains(selfId);
        Reality? inner = All.FirstOrDefault(r => r.Inner);
        if (!hasSelf && inner != null)
        {
            All.Remove(inner);
            inner = null;
            changed = true;
        }
        if (All.All(r => r.Id != ActiveId))
        {
            ActiveId = All.First(r => !r.Inner).Id;
            changed = true;
        }
        if (hasSelf && inner == null)
        {
            inner = new Reality { Name = InnerName, Inner = true, FrozenAt = DateTimeOffset.Now };
            All.Add(inner);
            changed = true;
        }
        foreach (Reality r in All)
        {
            changed |= r.PersonaIds.RemoveAll(id => !exist.Contains(id) || (hasSelf && !r.Inner && string.Equals(id, selfId, StringComparison.OrdinalIgnoreCase))) > 0;
            if (r.Inner)
            {
                // Only the construct dwells in the inner universe.
                changed |= r.PersonaIds.RemoveAll(id => !string.Equals(id, selfId, StringComparison.OrdinalIgnoreCase)) > 0;
            }
        }
        if (hasSelf && !inner!.PersonaIds.Contains(selfId!, StringComparer.OrdinalIgnoreCase))
        {
            inner.PersonaIds.Add(selfId!);
            changed = true;
        }
        foreach (string id in exist)
        {
            if (Of(id) == null)
            {
                (Active.Inner ? All.First(r => !r.Inner) : Active).PersonaIds.Add(id);
                changed = true;
            }
        }
        return changed;
    }

    /// <summary>The realities companions can be in (all but the inner universe).</summary>
    public IEnumerable<Reality> Stories => All.Where(r => !r.Inner);

    public Reality? Of(string personaId) => All.FirstOrDefault(r => r.PersonaIds.Contains(personaId, StringComparer.OrdinalIgnoreCase));

    /// <summary>Whether she's in the active reality (someone in none counts as here).</summary>
    public bool IsLive(string personaId)
    {
        Reality? r = Of(personaId);
        return r == null || r.Id == ActiveId;
    }

    /// <summary>Whether this reality goes on while paused (the inner universe never does).</summary>
    public bool Lives(Reality r) => !r.Inner && (r.Id == ActiveId || AllKeepLiving || r.KeepsLiving);

    /// <summary>Whether she goes on living: in the active reality, or in a paused one that keeps living.</summary>
    public bool IsAlive(string personaId)
    {
        Reality? r = Of(personaId);
        return r == null || r.Id == ActiveId || Lives(r);
    }

    /// <summary>
    /// Lets a paused reality go on living, or freezes it again. Returns how long it had been frozen when it starts
    /// living again (so its companions' clocks can be moved on by that much), else zero.
    /// </summary>
    public TimeSpan SetKeepsLiving(Reality r, bool on, DateTimeOffset now) => Thaw(r, () => r.KeepsLiving = on, now);

    /// <summary>Lets every paused reality go on living, or not. Returns the realities that started living again, with how long each was frozen.</summary>
    public List<(Reality Reality, TimeSpan Pause)> SetAllKeepLiving(bool on, DateTimeOffset now)
    {
        var thawed = new List<(Reality, TimeSpan)>();
        Dictionary<string, bool> before = All.ToDictionary(r => r.Id, Lives);
        AllKeepLiving = on;
        foreach (Reality r in All.Where(r => r.Id != ActiveId && !r.Inner))
        {
            bool was = before[r.Id], now2 = Lives(r);
            if (!was && now2)
            {
                TimeSpan pause = r.FrozenAt is DateTimeOffset f && now > f ? now - f : TimeSpan.Zero;
                r.FrozenAt = null;
                thawed.Add((r, pause));
            }
            else if (was && !now2)
            {
                r.FrozenAt = now;
            }
        }
        return thawed;
    }

    private TimeSpan Thaw(Reality r, Action change, DateTimeOffset now)
    {
        bool was = Lives(r);
        change();
        bool after = Lives(r);
        if (r.Id == ActiveId || was == after)
        {
            return TimeSpan.Zero;
        }
        if (!after)
        {
            r.FrozenAt = now;
            return TimeSpan.Zero;
        }
        TimeSpan pause = r.FrozenAt is DateTimeOffset f && now > f ? now - f : TimeSpan.Zero;
        r.FrozenAt = null;
        return pause;
    }

    /// <summary>Moves her into another reality.</summary>
    public void Move(string personaId, string realityId)
    {
        foreach (Reality r in All)
        {
            r.PersonaIds.RemoveAll(id => string.Equals(id, personaId, StringComparison.OrdinalIgnoreCase));
        }
        Reality target = All.FirstOrDefault(r => r.Id == realityId && !r.Inner) ?? (Active.Inner ? All.First(r => !r.Inner) : Active);
        target.PersonaIds.Add(personaId);
    }

    public Reality Create(string name)
    {
        var r = new Reality { Name = Clean(name), FrozenAt = DateTimeOffset.Now };
        All.Add(r);
        return r;
    }

    /// <summary>Removes a reality; its companions join the active one (the active one can't be removed).</summary>
    public bool Remove(string realityId)
    {
        Reality? r = All.FirstOrDefault(x => x.Id == realityId);
        if (r == null || r.Inner || r.Id == ActiveId || Stories.Count() < 2)
        {
            return false;
        }
        Reality to = Active.Inner ? Stories.First(x => x.Id != r.Id) : Active;
        to.PersonaIds.AddRange(r.PersonaIds.Where(id => !to.PersonaIds.Contains(id)));
        All.Remove(r);
        return true;
    }

    /// <summary>
    /// Sets the active reality aside (frozen now) and brings another back. Returns how long the one coming back was
    /// paused (zero if it never was), so their clocks can be moved on by that much.
    /// </summary>
    public TimeSpan Switch(string realityId, DateTimeOffset now)
    {
        Reality? next = All.FirstOrDefault(r => r.Id == realityId);
        if (next == null || next.Id == ActiveId)
        {
            return TimeSpan.Zero;
        }
        // One that keeps living isn't frozen when you leave it.
        Active.FrozenAt = Active.KeepsLiving || AllKeepLiving ? null : now;
        TimeSpan pause = next.FrozenAt is DateTimeOffset f && now > f ? now - f : TimeSpan.Zero;
        next.FrozenAt = null;
        next.LastPause = pause;
        if (pause > TimeSpan.FromMinutes(5))
        {
            next.ToTell = next.PersonaIds.ToList();
        }
        ActiveId = next.Id;
        return pause;
    }

    public static string Clean(string name)
    {
        string n = (name ?? "").Trim();
        if (n.Length > 40)
        {
            n = n[..40].Trim();
        }
        return n.Length == 0 ? "Untitled" : n;
    }

    /// <summary>For her first message after her reality comes back: the present is simply now.</summary>
    public static string BackNote(DateTimeOffset now) =>
        "[It's " + now.ToLocalTime().ToString("dddd d MMMM, h:mm tt", CultureInfo.InvariantCulture) + " now. Some time has passed since your last moment in this story, " +
        "and that's ordinary to you: you didn't experience it as waiting or absence. Carry on from where things stood, in the present time, without remarking on the gap unless it really matters.]";
}
