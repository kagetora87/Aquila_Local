using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace AquilaLocal.Companion;

/// <summary>One block of your usual day: from a time to a time (it can cross midnight), what you're doing.</summary>
public sealed class YourBlock
{
    public string From { get; set; } = "";
    public string To { get; set; } = "";
    public string Status { get; set; } = "";
}

/// <summary>
/// What you're doing, so your companions know where you are when you're not in the chat: your usual day as time
/// blocks (asleep, at work, home and free…), and a status you can set by hand. One set by hand lasts until your
/// schedule moves on to its next block. They read it in every reply, when deciding whether to head out, and to
/// bridge the gap when you come back after hours.
/// </summary>
public sealed partial class YourDay
{
    public List<YourBlock> Blocks { get; set; } = new();

    /// <summary>A status you picked by hand, or empty to follow the schedule.</summary>
    public string Manual { get; set; } = "";

    public DateTimeOffset? ManualFrom { get; set; }

    public static readonly string[] Suggestions = { "asleep", "at home and free", "at work", "out", "busy" };

    [GeneratedRegex(@"^\s*(\d{1,2})(?::?(\d{2}))?\s*(?:-|–|to)\s*(\d{1,2})(?::?(\d{2}))?\s*(.+?)\s*$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex LineRx();

    private static int? Minutes(string hhmm)
    {
        string[] p = hhmm.Split(':');
        if (p.Length != 2 || !int.TryParse(p[0], out int h) || !int.TryParse(p[1], out int m) || h < 0 || h > 24 || m < 0 || m > 59)
        {
            return null;
        }
        return h * 60 % 1440 + m;
    }

    /// <summary>Reads "22:00-06:00 asleep" lines; returns the blocks and the lines it couldn't read.</summary>
    public static (List<YourBlock> Blocks, List<string> Bad) Parse(string text)
    {
        var blocks = new List<YourBlock>();
        var bad = new List<string>();
        foreach (string raw in (text ?? "").Split('\n'))
        {
            string line = raw.Trim();
            if (line.Length == 0)
            {
                continue;
            }
            Match m = LineRx().Match(line);
            int h1 = m.Success ? int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture) : -1;
            int h2 = m.Success ? int.Parse(m.Groups[3].Value, CultureInfo.InvariantCulture) : -1;
            if (!m.Success || h1 > 24 || h2 > 24)
            {
                bad.Add(line);
                continue;
            }
            string from = $"{h1 % 24:00}:{(m.Groups[2].Success ? m.Groups[2].Value : "00")}";
            string to = $"{h2 % 24:00}:{(m.Groups[4].Success ? m.Groups[4].Value : "00")}";
            if (Minutes(from) == null || Minutes(to) == null || from == to)
            {
                bad.Add(line);
                continue;
            }
            blocks.Add(new YourBlock { From = from, To = to, Status = m.Groups[5].Value.Trim().TrimEnd('.') });
        }
        return (blocks, bad);
    }

    public string Format() => string.Join("\n", Blocks.Select(b => b.From + "-" + b.To + " " + b.Status));

    /// <summary>The block in force at this local time of day, or null.</summary>
    private YourBlock? BlockAt(int minute)
    {
        foreach (YourBlock b in Blocks)
        {
            int? f = Minutes(b.From), t = Minutes(b.To);
            if (f == null || t == null)
            {
                continue;
            }
            bool inside = f < t ? minute >= f && minute < t : minute >= f || minute < t;
            if (inside)
            {
                return b;
            }
        }
        return null;
    }

    private static int MinuteOf(DateTimeOffset t) => t.Hour * 60 + t.Minute;

    /// <summary>The next moment after <paramref name="t"/> where the schedule's block changes (at most a day ahead).</summary>
    private DateTimeOffset NextChange(DateTimeOffset t)
    {
        YourBlock? now = BlockAt(MinuteOf(t));
        DateTimeOffset probe = new DateTimeOffset(t.Year, t.Month, t.Day, t.Hour, t.Minute, 0, t.Offset).AddMinutes(1);
        for (int i = 0; i < 1440; i++, probe = probe.AddMinutes(1))
        {
            if (!ReferenceEquals(BlockAt(MinuteOf(probe)), now))
            {
                return probe;
            }
        }
        return t.AddDays(1);
    }

    private bool ManualActive(DateTimeOffset t) =>
        Manual.Trim().Length > 0 && ManualFrom is DateTimeOffset from && t >= from && t < NextChange(from);

    /// <summary>What you're doing at this (local) moment; empty when nothing says.</summary>
    public string StatusAt(DateTimeOffset local) => ManualActive(local) ? Manual.Trim() : BlockAt(MinuteOf(local))?.Status ?? "";

    public bool FollowingSchedule(DateTimeOffset local) => !ManualActive(local);

    /// <summary>What you did between two (local) moments, as stretches of the same status.</summary>
    public List<(DateTimeOffset From, DateTimeOffset To, string Status)> Timeline(DateTimeOffset from, DateTimeOffset to)
    {
        var list = new List<(DateTimeOffset, DateTimeOffset, string)>();
        DateTimeOffset t = from;
        for (int guard = 0; t < to && guard < 200; guard++)
        {
            string status = StatusAt(t);
            DateTimeOffset next = ManualActive(t) ? NextChange(ManualFrom!.Value) : NextChange(t);
            if (ManualFrom is DateTimeOffset mf && mf > t && mf < next && Manual.Trim().Length > 0)
            {
                next = mf;
            }
            if (next > to)
            {
                next = to;
            }
            if (list.Count > 0 && list[^1].Item3 == status)
            {
                list[^1] = (list[^1].Item1, next, status);
            }
            else
            {
                list.Add((t, next, status));
            }
            t = next;
        }
        return list;
    }

    private static string Clock(DateTimeOffset t) => t.ToString("h:mm tt", CultureInfo.InvariantCulture);

    /// <summary>"Right now Ru is at work (until 4:00 PM)." Empty when nothing's set.</summary>
    public string NowLine(string name, DateTimeOffset local)
    {
        string status = StatusAt(local);
        if (status.Length == 0)
        {
            return "";
        }
        DateTimeOffset until = ManualActive(local) ? NextChange(ManualFrom!.Value) : NextChange(local);
        return $"Right now {name} is {status} (until about {Clock(until)}).";
    }

    /// <summary>
    /// The timeline with what really happened laid over the schedule: stretches where you were actually with
    /// someone (a scene in a chat) replace whatever the schedule said for those times.
    /// </summary>
    public List<(DateTimeOffset From, DateTimeOffset To, string Status)> Timeline(DateTimeOffset from, DateTimeOffset to, IEnumerable<(DateTimeOffset From, DateTimeOffset To, string Status)> overrides)
    {
        List<(DateTimeOffset From, DateTimeOffset To, string Status)> parts = Timeline(from, to);
        foreach ((DateTimeOffset of, DateTimeOffset ot, string os) in overrides.Where(o => o.To > from && o.From < to).OrderBy(o => o.From))
        {
            DateTimeOffset a = of < from ? from : of, b = ot > to ? to : ot;
            var next = new List<(DateTimeOffset, DateTimeOffset, string)>();
            foreach ((DateTimeOffset pf, DateTimeOffset pt, string ps) in parts)
            {
                if (pt <= a || pf >= b)
                {
                    next.Add((pf, pt, ps));
                    continue;
                }
                if (pf < a)
                {
                    next.Add((pf, a, ps));
                }
                if (pt > b)
                {
                    next.Add((b, pt, ps));
                }
            }
            next.Add((a, b, os));
            parts = next.OrderBy(p => p.Item1).ToList();
        }
        // Join neighbours that say the same.
        var joined = new List<(DateTimeOffset From, DateTimeOffset To, string Status)>();
        foreach (var p in parts)
        {
            if (joined.Count > 0 && joined[^1].Status == p.Status && joined[^1].To >= p.From)
            {
                joined[^1] = (joined[^1].From, p.To, p.Status);
            }
            else
            {
                joined.Add(p);
            }
        }
        return joined;
    }

    /// <summary>"Since then Ru was asleep until 6:00 AM, then at home until 7:00 AM, then at work until now." Empty when nothing's set.</summary>
    public string SinceLine(string name, DateTimeOffset from, DateTimeOffset local, IEnumerable<(DateTimeOffset From, DateTimeOffset To, string Status)>? overrides = null)
    {
        List<(DateTimeOffset From, DateTimeOffset To, string Status)> parts = (overrides == null ? Timeline(from, local) : Timeline(from, local, overrides)).Where(p => p.Status.Length > 0).ToList();
        if (parts.Count == 0)
        {
            return "";
        }
        var sb = new StringBuilder("Since then ").Append(name).Append(" was ");
        for (int i = 0; i < parts.Count; i++)
        {
            if (i > 0)
            {
                sb.Append(", then ");
            }
            sb.Append(parts[i].Status).Append(i == parts.Count - 1 && parts[i].To >= local ? " until now" : " until " + Clock(parts[i].To));
        }
        return sb.Append('.').ToString();
    }
}
