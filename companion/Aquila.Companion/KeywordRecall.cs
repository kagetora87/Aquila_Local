using System.Text.RegularExpressions;

namespace AquilaLocal.Companion;

/// <summary>
/// Recall by exact words, beside recall by meaning. The meaning search is good at "the same kind of moment" but
/// can miss a name, a place or a date ("Akiko", "Kyoto", "the 14th"), since those carry little meaning of their own.
/// This finds past moments and memories that share a rare, specific word with your message: a word that shows up in
/// only a few of them, so ordinary words never count.
/// </summary>
public static partial class KeywordRecall
{
    /// <summary>A word counts as rare when it's in at most this share of everything (and at most <see cref="MaxDocs"/>).</summary>
    public const double RareShare = 0.03;

    public const int MaxDocs = 12;

    private static readonly HashSet<string> Stop = new(StringComparer.Ordinal)
    {
        "the","and","you","your","yours","for","with","that","this","what","when","where","who","why","how","are","was","were","have","has","had",
        "not","but","all","any","can","could","would","should","will","just","like","about","from","they","them","their","there","then","than",
        "been","being","into","out","our","ours","its","it's","i'm","im","i've","i'll","i'd","you're","you've","you'll","don't","dont","didn't","didnt",
        "does","did","doing","done","get","got","going","gonna","want","wanna","know","think","really","very","much","more","some","one","two",
        "too","also","still","yes","yeah","yep","nope","okay","well","now","today","tonight","here","his","her","hers","him","she","he","we","me",
        "my","mine","off","over","back","again","let","let's","lets","make","made","see","say","said","tell","told","come","came","feel","felt",
        "good","nice","love","little","bit","maybe","sure","right","thing","things","time","way","day","haha","hehe","lol","hmm","mmm","ooh",
        "oh","ah","um","uh","because","even","ever","never","always","only","both","each","other","same","such","own","which","while","who's"
    };

    [GeneratedRegex(@"[\p{L}\p{N}][\p{L}\p{N}'’]*", RegexOptions.CultureInvariant)]
    private static partial Regex Word();

    /// <summary>The distinct words worth matching: no common words, nothing shorter than 3 letters, plurals folded.</summary>
    public static HashSet<string> Terms(string text)
    {
        var terms = new HashSet<string>(StringComparer.Ordinal);
        foreach (Match m in Word().Matches(text ?? ""))
        {
            string w = m.Value.ToLowerInvariant().Replace('’', '\'');
            if (w.EndsWith("'s", StringComparison.Ordinal))
            {
                w = w[..^2];
            }
            if (w.Length < 3 || Stop.Contains(w))
            {
                continue;
            }
            if (w.Length > 4 && w.EndsWith('s') && !w.EndsWith("ss", StringComparison.Ordinal))
            {
                w = w[..^1];
            }
            terms.Add(w);
        }
        return terms;
    }

    /// <summary>
    /// The documents that share rare words with the query, best first: index into <paramref name="docs"/> and score
    /// (sum of how rare each shared word is). A single shared word only counts when it's specific: 4 letters or more,
    /// or a number.
    /// </summary>
    public static List<(int Index, double Score)> Rank(IReadOnlyList<string> docs, string query, int topK) => Rank(docs.Select(Terms).ToList(), query, topK);

    public static List<(int Index, double Score)> Rank(IReadOnlyList<HashSet<string>> docTerms, string query, int topK)
    {
        HashSet<string> q = Terms(query);
        int n = docTerms.Count;
        if (q.Count == 0 || n == 0 || topK <= 0)
        {
            return new List<(int, double)>();
        }
        int rareLimit = Math.Max(1, Math.Min(MaxDocs, (int)Math.Ceiling(n * RareShare)));
        var idf = new Dictionary<string, double>(StringComparer.Ordinal);
        foreach (string t in q)
        {
            int df = docTerms.Count(d => d.Contains(t));
            if (df > 0 && df <= rareLimit)
            {
                idf[t] = Math.Log((n + 1.0) / df);
            }
        }
        if (idf.Count == 0)
        {
            return new List<(int, double)>();
        }
        var hits = new List<(int Index, double Score)>();
        for (int i = 0; i < n; i++)
        {
            List<string> shared = idf.Keys.Where(t => docTerms[i].Contains(t)).ToList();
            if (shared.Count == 0 || (shared.Count == 1 && shared[0].Length < 4 && !shared[0].Any(char.IsDigit)))
            {
                continue;
            }
            hits.Add((i, shared.Sum(t => idf[t])));
        }
        return hits.OrderByDescending(h => h.Score).ThenByDescending(h => h.Index).Take(topK).ToList();
    }
}
