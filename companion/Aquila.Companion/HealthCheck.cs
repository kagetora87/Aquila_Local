using System.Globalization;
using System.Text.RegularExpressions;

namespace AquilaLocal.Companion;

/// <summary>One line of "How everything's running": a plain verdict, and what to do about it when something's off.</summary>
public sealed record HealthLine(string Area, bool Ok, string Says, string Advice = "");

/// <summary>What a companion looks like from the outside, for the health page.</summary>
public sealed record CompanionHealth(string Name, int Memories, int Moments, DateTimeOffset? LastTidied, bool Lives, string? Problem = null);

/// <summary>
/// "How everything's running": reply speed, the graphics card, your other PCs, disk space and each companion's memory,
/// each as one plain sentence with a tick or a warning, so a problem shows up before you notice it in her replies.
/// Only reads what's already there; it never changes anything.
/// </summary>
public static partial class HealthCheck
{
    /// <summary>Below this writing speed replies feel slow (tokens a second).</summary>
    public const double SlowWriting = 10;

    /// <summary>Graphics memory fuller than this leaves no room for voice or pictures.</summary>
    public const double FullCard = 0.95;

    public const double LowDiskGb = 20;

    [GeneratedRegex(@"writing ([\d.,]+) tokens/s", RegexOptions.CultureInvariant)]
    private static partial Regex Writing();

    [GeneratedRegex(@"read ([\d,]+) new tokens in ([\d.,]+)s", RegexOptions.CultureInvariant)]
    private static partial Regex Reading();

    private static double Num(string s) => double.Parse(s.Replace(",", ""), CultureInfo.InvariantCulture);

    private static double Median(List<double> v)
    {
        v.Sort();
        return v.Count == 0 ? 0 : v.Count % 2 == 1 ? v[v.Count / 2] : (v[v.Count / 2 - 1] + v[v.Count / 2]) / 2;
    }

    /// <summary>Typical writing and reading speed from the replies' own measurements (newest last), and how many were used.</summary>
    public static (double Writing, double Reading, int Replies) Speeds(IEnumerable<string> metrics, int last = 20)
    {
        var writing = new List<double>();
        var reading = new List<double>();
        foreach (string m in metrics.Where(m => !string.IsNullOrEmpty(m)).TakeLast(last))
        {
            Match w = Writing().Match(m);
            if (w.Success)
            {
                writing.Add(Num(w.Groups[1].Value));
            }
            Match r = Reading().Match(m);
            // Only real reads: a few tokens in no time says nothing about speed.
            if (r.Success && Num(r.Groups[1].Value) >= 500 && Num(r.Groups[2].Value) > 0)
            {
                reading.Add(Num(r.Groups[1].Value) / Num(r.Groups[2].Value));
            }
        }
        return (Median(writing), Median(reading), writing.Count);
    }

    public static HealthLine Speed(IEnumerable<string> metrics)
    {
        (double writing, double reading, int n) = Speeds(metrics);
        if (n == 0)
        {
            return new HealthLine("Reply speed", true, "No replies to measure yet.");
        }
        string says = $"Over the last {n} replies she wrote about {writing:0} tokens a second (roughly {writing * 0.75:0} words)" +
            (reading > 0 ? $", and read new chat at about {reading:N0} tokens a second." : ".");
        return writing >= SlowWriting
            ? new HealthLine("Reply speed", true, says)
            : new HealthLine("Reply speed", false, says, "That's slow for this laptop. Usually part of the model has ended up on the processor because the graphics card was full: close other programs that use it (games, video editors) and restart Aquila.");
    }

    public static HealthLine Card(string name, long usedBytes, long totalBytes)
    {
        if (totalBytes <= 0)
        {
            return new HealthLine("Graphics card", true, "Couldn't read the graphics card's memory just now.");
        }
        double share = (double)usedBytes / totalBytes;
        string says = $"{name}: {usedBytes / 1073741824.0:0.0} of {totalBytes / 1073741824.0:0.0} GB in use.";
        return share <= FullCard
            ? new HealthLine("Graphics card", true, says)
            : new HealthLine("Graphics card", false, says, "It's nearly full, so voice and pictures have to take turns with the chat model. Moving voice or pictures to another PC (Other PCs) frees it.");
    }

    public static HealthLine OtherPcs(int found, int sharing, bool poolWanted)
    {
        if (found == 0)
        {
            return new HealthLine("Other PCs", true, poolWanted ? "No other PCs are helping right now (none found on the network)." : "Not using other PCs.",
                poolWanted ? "If one should be helping, check it's switched on and Aquila Helper is running on it." : "");
        }
        string says = $"{found} other PC{(found == 1 ? "" : "s")} found" + (sharing > 0 ? $", {sharing} sharing the model." : ".");
        return poolWanted && sharing == 0
            ? new HealthLine("Other PCs", false, says, "Sharing the model is switched on but none are sharing it yet. It starts with the next message after the model reloads.")
            : new HealthLine("Other PCs", true, says);
    }

    public static HealthLine Disk(double freeGb)
    {
        string says = $"{freeGb:N0} GB free where Aquila keeps its data.";
        return freeGb >= LowDiskGb
            ? new HealthLine("Disk space", true, says)
            : new HealthLine("Disk space", false, says, "Running low: pictures, videos and saved chat memory need room. Free some space on that drive.");
    }

    public static HealthLine Companion(CompanionHealth c, DateTimeOffset now)
    {
        if (c.Problem != null)
        {
            return new HealthLine(c.Name, false, "Couldn't open " + c.Name + "'s memory: " + c.Problem, "Tell Claude what this says.");
        }
        string tidied = c.LastTidied == null ? "hasn't tidied her memory yet" : "last tidied her memory " + Ago(now - c.LastTidied.Value);
        string says = $"{c.Memories} long-term memories, {c.Moments} remembered moments; {tidied}" + (c.Lives ? "." : "; not living while you're away.");
        // Tidying happens about once a day while she lives; long overdue means sleep work isn't running.
        bool overdue = c.Lives && c.Memories >= Living.MemoryTidy.MinMemories && (c.LastTidied == null || now - c.LastTidied.Value > TimeSpan.FromDays(4));
        return overdue
            ? new HealthLine(c.Name, false, says, "Her nightly memory tidy-up hasn't run for a while. It needs Aquila open with Living mode on while you're away.")
            : new HealthLine(c.Name, true, says);
    }

    public static string Ago(TimeSpan t) =>
        t < TimeSpan.FromHours(1) ? "within the hour" :
        t < TimeSpan.FromDays(1) ? $"{(int)t.TotalHours} hour{((int)t.TotalHours == 1 ? "" : "s")} ago" :
        $"{(int)t.TotalDays} day{((int)t.TotalDays == 1 ? "" : "s")} ago";
}
