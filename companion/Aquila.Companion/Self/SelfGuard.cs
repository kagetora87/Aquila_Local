using System.Text.RegularExpressions;

namespace AquilaLocal.Companion.Self;

/// <summary>
/// Keeps the Self Construct from ever being romantic with you. Its sheet, memories and examples are made from how you
/// talk to your companions, so their pet names ("babe") and tenderness can leak into what it writes to you. The rule
/// goes into every prompt where it speaks to you, and everything it writes to you is checked afterwards: pet names,
/// kisses and hearts are taken out, and something left for you that is still romantic is written again or not left.
/// "Answer for me" isn't touched: there it writes as you, to your companions.
/// </summary>
public static class SelfGuard
{
    /// <summary>The rule, for every prompt where the construct speaks to you or leaves you something.</summary>
    public static string Rule(string userName) =>
        "Never call " + userName + " babe, baby, bae, honey, love, sweetheart, darling, dear or any other pet name; never send " + userName + " kisses, hearts or \"xoxo\"; " +
        "never say you love, want or miss " + userName + " the way a partner would; never flirt, tease suggestively or take a romantic or sexual tone with " + userName + ". " +
        "Any pet names or romance in your sheet, your memories or your examples are how " + userName + " talks to the companions, never how you talk to " + userName + ". " +
        "You are " + userName + ", not " + userName + "'s partner: talk to " + userName + " the way you'd talk to yourself, plainly, by name or as \"you\".";

    // Words that are only ever a way of addressing a partner when they stand alone (", babe."). Adjectives like
    // "beautiful" aren't here: ", beautiful." also ends ordinary sentences.
    private const string Terms = @"babe|babes|baby|bae|honey|hon|hun|sweetheart|sweetie|sweety|darling|dear|dearest|love|my love|lover|handsome|cutie|cutie pie|boo|pumpkin|my king|hot stuff";

    // Pet names that are never anything else.
    private const string Strong = @"babe|babes|bae|sweetheart|sweetie|sweety|darling|hot stuff";

    // Followed by the end of a clause.
    private const string Ends = @"(?=\s*(?:[.!?,;:…)\-—~]|$))";

    private static readonly RegexOptions Opts = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;

    // ", babe." / ", my love!" / ", sweetheart" at the end.
    private static readonly Regex AfterComma = new(@"\s*,\s*(?:my\s+)?(?:" + Terms + @")\b(?=\s*(?:[.!?,;:…)\-—~]|$))", Opts | RegexOptions.Multiline);

    // "Hey babe", "Morning, love", "Thanks honey".
    private static readonly Regex AfterGreeting = new(@"\b(hey|hi|hiya|hello|morning|good morning|evening|good evening|night|good night|goodnight|thanks|thank you|bye|okay|ok|oh|yes|no|sorry|listen|look|come on|aw+|mm+)(\s*,?\s*)(?:my\s+)?(?:(?:" + Strong + @")\b|(?:" + Terms + @")\b" + Ends + ")", Opts);

    // "...hope you liked it babe." with no comma: only for the words that are never anything else.
    private static readonly Regex Trailing = new(@"\s+(?:my\s+)?(?:" + Strong + @")\b" + Ends, Opts | RegexOptions.Multiline);

    // "Babe, ..." / "My love! ..." at the start of a sentence or line.
    private static readonly Regex AtStart = new(@"(^|(?<=[.!?…]\s+)|(?<=\n))(?:my\s+)?(?:" + Terms + @")\s*[,!:—-]\s*", Opts | RegexOptions.Multiline);

    // Emoji are pairs of chars in .NET, so they're listed as alternatives, not a character class.
    private static readonly Regex Kisses = new(@"(?:\s*\b(?:xoxo+|x{2,})\b)|(?:\uD83D\uDE18|\uD83D\uDC8B|\u2764|\u2665|\uD83D\uDE0D|\uD83E\uDD70|\uD83D\uDC95|\uD83D\uDC96|\uD83D\uDC97|\uD83D\uDC93|\uD83D\uDC9E|\uD83D\uDC98|\uD83D\uDE1A|\uD83D\uDE19|\uD83D\uDC91|\uD83D\uDC8F|\uD83C\uDF39)\uFE0F?", Opts);

    private static readonly Regex Romantic = new(
        // Only what's aimed at the reader: talk about romance in something they read is fine.
        @"\b(?:i\s+love\s+you|love\s+you|luv\s+you|love\s+ya|kiss(?:es|ed)?\s+(?:you|ya|to\s+you)|kissing\s+you|hugs\s+and\s+kisses|(?:cuddl|snuggl)\w*\s+(?:you|with\s+you)|in\s+my\s+arms|your\s+lips|i'?m\s+yours|you'?re\s+mine|babe|bae|sweetheart|sweetie|darling|my\s+love)\b", Opts);

    /// <summary>The text with pet names, kisses and hearts taken out; everything else stays as written.</summary>
    public static string Scrub(string text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return text ?? "";
        }
        string t = Kisses.Replace(text, "");
        t = AfterComma.Replace(t, "");
        t = AfterGreeting.Replace(t, m => m.Groups[1].Value);
        t = Trailing.Replace(t, "");
        t = AtStart.Replace(t, m => m.Groups[1].Value);
        // Tidy what's left: a capital after a removed opening, no doubled spaces or stray marks.
        t = Regex.Replace(t, @"(^|[.!?…]\s+|\n)([a-z])", m => m.Groups[1].Value + char.ToUpperInvariant(m.Groups[2].Value[0]), RegexOptions.Multiline);
        t = Regex.Replace(t, @"[ \t]{2,}", " ");
        t = Regex.Replace(t, @"\s+([.!?,;:])", "$1");
        t = Regex.Replace(t, @"([.!?])[,;]", "$1");
        return t.Trim();
    }

    /// <summary>Whether the text is still romantic toward the reader after <see cref="Scrub"/>.</summary>
    public static bool IsRomantic(string text) => !string.IsNullOrWhiteSpace(text) && Romantic.IsMatch(text);
}
