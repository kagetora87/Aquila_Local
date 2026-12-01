using System.Text.RegularExpressions;

namespace AquilaLocal.Companion;

/// <summary>
/// Same openings: a model that reads its own last replies keeps starting new ones the same way ("Oh, you…"). The
/// sampler settings don't fix this (measured on Vicki's chats: a third of replies opened like one of her previous 20
/// whatever the settings). So when a few of her recent replies share an opening, she's told which ones, on the current
/// message only, and asked to start this one some other way.
/// </summary>
public static class OpeningVariety
{
    /// <summary>How many of her recent replies are looked at.</summary>
    public const int Window = 20;

    /// <summary>An opening used at least this many times in the window counts as a habit.</summary>
    public const int Habit = 2;

    /// <summary>The first words that make up an opening.</summary>
    public const int Words = 3;

    private static readonly Regex Hidden = new("<(mood|gesture|sound|react|voice)[^>]*>.*?</\\1>|<[^>]+>", RegexOptions.Singleline | RegexOptions.IgnoreCase, TimeSpan.FromSeconds(1));

    private static readonly Regex Word = new(@"[\p{L}\p{N}][\p{L}\p{N}'’]*", RegexOptions.None, TimeSpan.FromSeconds(1));

    /// <summary>Her first few words as she wrote them (for the cue) and as a key (lower case, no punctuation).</summary>
    public static (string Shown, string Key) Opening(string reply)
    {
        string plain = Hidden.Replace(reply ?? "", " ").Trim();
        MatchCollection words = Word.Matches(plain);
        if (words.Count < Words)
        {
            return ("", "");
        }
        Match last = words[Words - 1];
        string shown = plain[..(last.Index + last.Length)].Trim();
        string key = string.Join(" ", words.Take(Words).Select(m => m.Value.ToLowerInvariant().Replace('’', '\'')));
        return (shown, key);
    }

    /// <param name="recent">Her latest replies in this chat, oldest first.</param>
    public static string Cue(IReadOnlyList<string> recent)
    {
        var habits = recent.TakeLast(Window).Select(Opening).Where(o => o.Key.Length > 0)
            .GroupBy(o => o.Key)
            .Where(g => g.Count() >= Habit)
            .OrderByDescending(g => g.Count())
            .Take(3)
            .Select(g => (Shown: g.Last().Shown, Count: g.Count()))
            .ToList();
        if (habits.Count == 0)
        {
            return "";
        }
        string list = string.Join(", ", habits.Select(h => "\"" + h.Shown + "…\" (" + h.Count + " times)"));
        return "(Lately you've often started your replies the same way: " + list + ". That's a habit, not a choice. Start this one some other way, however the moment itself would start.)";
    }
}
