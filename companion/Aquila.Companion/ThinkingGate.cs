using System.Text.RegularExpressions;

namespace AquilaLocal.Companion;

/// <summary>
/// How much a companion thinks before this reply. Thinking before every reply meant even "good morning" could
/// wait a minute while she thought. Now a quick, casual message gets no thinking, an ordinary one a little, and
/// anything that needs it (a story, a real question, a picture you sent, a retry, coming back after a long time
/// away) her full thinking budget.
/// Thinking stays switched on in the prompt either way; only how long she may think changes, so the engine's
/// memory of the chat is kept between messages.
/// </summary>
public static class ThinkingGate
{
    /// <summary>A little thinking, for ordinary messages.</summary>
    public const int Short = 1280;

    /// <summary>At most this many words, with nothing that asks for more, counts as quick.</summary>
    public const int QuickWords = 12;

    /// <summary>At least this many words always gets full thinking.</summary>
    public const int LongWords = 60;

    public static readonly TimeSpan LongAway = TimeSpan.FromHours(6);

    private static readonly Regex Deep = new(
        @"\b(story|stories|tell me|explain|why|how (do|does|did|would|could|should|can|come)|what do you think|what would you|imagine|pretend|plan|help me|remember (when|that|the)|describe|write|poem|advice|decide|should i|what if|honestly|feel about|serious)\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    /// <summary>The thinking budget for this reply, in tokens: 0, <see cref="Short"/> or <paramref name="full"/>.</summary>
    /// <param name="userText">Your message as typed.</param>
    /// <param name="hasAttachments">A picture or file came with it.</param>
    /// <param name="retry">You asked for this reply again.</param>
    /// <param name="sinceLast">Time since the previous message in this chat (null for the first).</param>
    public static int Budget(string userText, bool hasAttachments, bool retry, TimeSpan? sinceLast, int full)
    {
        if (full <= Short)
        {
            return full;
        }
        string text = (userText ?? "").Trim();
        int words = text.Length == 0 ? 0 : text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Length;
        if (hasAttachments || retry || words >= LongWords || Deep.IsMatch(text) || sinceLast == null || sinceLast >= LongAway)
        {
            return full;
        }
        if (words <= QuickWords && !text.Contains('?'))
        {
            return 0;
        }
        return Short;
    }

    public static string Describe(int budget, int full) => budget == 0 ? "a quick message, so no thinking" : budget < full ? "an ordinary message, so a little thinking" : "full thinking";
}
