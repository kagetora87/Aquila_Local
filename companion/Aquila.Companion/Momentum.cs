using System.Text.RegularExpressions;

namespace AquilaLocal.Companion;

/// <summary>
/// Keeping a scene moving. Two habits of the model wear scenes down: it reaches for the same stock words over and
/// over ("ruin me", "I'm a wreck"), and it circles, with each side saying again what they want and waiting for the
/// other to do it. The rule goes in every companion's system prompt; the words each companion has worn out are
/// named on the message where it matters; and the narrator of their talks with each other spots circling and has
/// the next speaker make something happen (see <c>MeetupPrompt</c>).
/// </summary>
public static class Momentum
{
    /// <summary>For the system prompt.</summary>
    public const string Guidance =
        "Keep the story moving. Every reply should add something real: something you do, a decision, a new detail, a change of place, pace or subject. " +
        "When you want something and it's welcome, take the next step yourself and do it; don't just say again how much you want it or ask the other person to do it. " +
        "Once something has been asked for and agreed, it's happening now, not still being asked for. If things are going in circles, you're the one who changes something. " +
        "Use your own words, not stock romance-novel phrases (being \"ruined\", \"wrecked\", \"undone\", \"destroyed\", \"claimed\", \"owned\", \"shattered\", \"feral\", \"breathless\"): say plainly and concretely what you feel and do.";

    /// <summary>
    /// For everything else they write (thoughts, dreams, journals, outings, notes, captions, comments, messages):
    /// added to the system prompt of every story feature at the one door they all go through.
    /// </summary>
    public const string Writing =
        "How to write everything here: in your own fresh, concrete words, never stock romance-novel phrases (being \"ruined\", \"wrecked\", \"undone\", \"destroyed\", \"claimed\", \"owned\", \"shattered\", \"feral\", \"breathless\"). " +
        "Don't get stuck on one feeling or want and keep saying it again: let something happen, be decided, be done or change, and move on to what comes next.";

    /// <summary>The rule plus the words this companion has worn out across everything she's written lately ("" for none).</summary>
    public static string ForWriting(IReadOnlyList<string> recentWriting, IEnumerable<string> names)
    {
        string worn = WornCue(recentWriting, names);
        return Writing + (worn.Length > 0 ? " " + worn.Replace("of your last", "of the last things you wrote") : "");
    }

    /// <summary>How many of her latest replies are looked at for worn words.</summary>
    public const int Window = 12;

    /// <summary>A word in at least this many of them has worn out.</summary>
    public const int Worn = 4;

    // Everyday words that are fine to use often; only the striking ones wear out.
    private static readonly HashSet<string> Plain = new(StringComparer.OrdinalIgnoreCase)
    {
        "about","above","after","again","against","almost","along","already","also","always","another","anything","around","away","back","because","been","before","behind","being","better",
        "between","both","bring","came","can't","come","comes","could","didn't","does","doesn't","doing","done","don't","down","each","even","ever","every","everything","eyes","face","feel",
        "feeling","feels","felt","find","first","from","give","going","gone","good","gonna","hand","hands","have","having","head","hear","here","herself","himself","hold","into","it's","just",
        "keep","kind","know","last","laugh","least","left","like","little","long","look","looking","love","made","make","making","many","maybe","mean","more","most","much","must","myself",
        "need","never","next","nothing","okay","once","only","other","over","really","right","said","same","say","says","see","seem","should","since","smile","some","something","still",
        "such","sure","take","talk","tell","than","that","that's","their","them","then","there","these","they","thing","things","think","this","those","though","through","time","today",
        "together","told","tonight","touch","toward","under","until","very","voice","want","wanted","wants","well","went","were","what","when","where","which","while","with","without",
        "would","yeah","you're","your","yours","yourself","i'm","i've","i'd","i'll","won't","isn't","wasn't","you'll","you've","we're","let's","there's","what's","here's","kiss","close",
        "word","words","thought","action","right","bit","day","night","morning","home","another","they're","she's","he's","want","better","enough","around","though","whole","again"
    };

    private static readonly Regex Hidden = new("<(mood|gesture|sound|react|voice)[^>]*>.*?</\\1>|<[^>]+>", RegexOptions.Singleline | RegexOptions.IgnoreCase, TimeSpan.FromSeconds(1));

    private static readonly Regex Word = new(@"[A-Za-z][A-Za-z'’]*", RegexOptions.None, TimeSpan.FromSeconds(1));

    /// <summary>"ruined", "ruining", "ruins" → "ruin"; "wrecks", "wrecked" → "wreck".</summary>
    public static string Stem(string word)
    {
        string w = word.ToLowerInvariant().Replace('’', '\'');
        foreach (string end in new[] { "ing", "ed", "es", "s" })
        {
            if (w.EndsWith(end, StringComparison.Ordinal) && w.Length - end.Length >= 4 && !w.EndsWith("ss", StringComparison.Ordinal))
            {
                string s = w[..^end.Length];
                // "ruinning" isn't a thing, but "stopping" → "stopp" → "stop".
                if (end is "ing" or "ed" && s.Length >= 5 && s[^1] == s[^2])
                {
                    s = s[..^1];
                }
                return s;
            }
        }
        return w;
    }

    /// <summary>The striking words that turn up in many of these texts: (stem, a form she used, in how many).</summary>
    public static List<(string Stem, string Shown, int Count)> WornWords(IEnumerable<string> texts, IEnumerable<string> names, int worn = Worn, int max = 6)
    {
        var skip = new HashSet<string>(names.SelectMany(n => (n ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries)).Select(Stem), StringComparer.OrdinalIgnoreCase);
        var counts = new Dictionary<string, int>(StringComparer.Ordinal);
        var shown = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (string text in texts)
        {
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (Match m in Word.Matches(Hidden.Replace(text ?? "", " ")))
            {
                string raw = m.Value.Trim('\'', '’');
                if (raw.Length < 4 || Plain.Contains(raw))
                {
                    continue;
                }
                string stem = Stem(raw);
                if (stem.Length < 4 || Plain.Contains(stem) || skip.Contains(stem))
                {
                    continue;
                }
                if (seen.Add(stem))
                {
                    counts[stem] = counts.TryGetValue(stem, out int c) ? c + 1 : 1;
                    shown[stem] = raw.ToLowerInvariant();
                }
            }
        }
        return counts.Where(kv => kv.Value >= worn).OrderByDescending(kv => kv.Value).ThenBy(kv => kv.Key, StringComparer.Ordinal).Take(max)
            .Select(kv => (kv.Key, shown[kv.Key], kv.Value)).ToList();
    }

    /// <summary>The words she's worn out lately, for the current message; "" when there are none.</summary>
    /// <param name="recent">Her latest replies, oldest first.</param>
    public static string WornCue(IReadOnlyList<string> recent, IEnumerable<string> names)
    {
        List<string> window = recent.TakeLast(Window).ToList();
        if (window.Count < Worn)
        {
            return "";
        }
        var worn = WornWords(window, names);
        if (worn.Count == 0)
        {
            return "";
        }
        string list = string.Join(", ", worn.Select(w => "\"" + w.Shown + "\" (in " + w.Count + " of your last " + window.Count + ")"));
        return "(Words you've worn out lately: " + list + ". They've gone stale. Leave them and their obvious stand-ins out this time, and say what you mean in fresh, concrete words.)";
    }

    /// <summary>For the next speaker when a talk has been going in circles.</summary>
    public static string PushCue(string next) =>
        "[This has been going in circles: the same wants said again and again, with nothing actually happening. Don't say again what you want or ask for it. Make something happen yourself, now"
        + (next.Trim().Length > 0 ? ", for example: " + next.Trim().TrimEnd('.') : "")
        + ". Or anything else that really changes the moment.]";
}
