using System.Text.RegularExpressions;

namespace AquilaLocal.Companion;

/// <summary>
/// Length anchoring: a model reads its own last replies every turn and copies their shape, so once replies settle
/// at one size they stay there, whatever the moment. When her recent replies have all been about the same length,
/// she's reminded (on the current message only) that this one can be as long or as short as the moment wants.
/// Like the mood streak note, it names what's happening instead of pushing her one way.
/// </summary>
public static class LengthVariety
{
    /// <summary>How many of her recent replies are compared.</summary>
    public const int Window = 5;

    /// <summary>All within this fraction of their average counts as "the same length".</summary>
    public const double Spread = 0.3;

    public static int Words(string reply)
    {
        string plain = Regex.Replace(reply, "<(mood|gesture|sound|react)[^>]*>.*?</\\1>", " ", RegexOptions.Singleline | RegexOptions.IgnoreCase, TimeSpan.FromSeconds(1));
        plain = Regex.Replace(plain, "<[^>]+>", " ", RegexOptions.None, TimeSpan.FromSeconds(1));
        return plain.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Length;
    }

    /// <param name="recent">Her latest replies in this chat, oldest first.</param>
    /// <param name="replyLength">Her Reply length setting: "shorter" companions aren't nudged.</param>
    public static string Cue(IReadOnlyList<string> recent, string? replyLength = null)
    {
        if (ReplyLengths.Normalize(replyLength) == ReplyLengths.Shorter || recent.Count < Window)
        {
            return "";
        }
        List<int> words = recent.TakeLast(Window).Select(Words).ToList();
        double mean = words.Average();
        if (mean < 15 || words.Any(w => Math.Abs(w - mean) > mean * Spread))
        {
            return "";
        }
        int about = (int)(Math.Round(mean / 10) * 10);
        return $"(Your last {Window} replies have all been about {about} words, which is a habit, not a choice. Let this one be whatever length this moment really wants: if there's a scene to play out, a story, a feeling or something they put effort into, take your time and go into it fully, several paragraphs if it deserves them; if it only needs a line, give a line.)";
    }
}
