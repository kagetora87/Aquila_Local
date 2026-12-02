using System.Text.RegularExpressions;

namespace AquilaLocal.Companion;

/// <summary>
/// Spots a reply that is really her planning: when her thinking allowance ran out mid-plan, the rest of the
/// plan ("* *Step 1", "Drafting final response", a reply that opens with "thought>") came out as the reply.
/// Such a reply is quietly written again.
/// </summary>
public static class ThinkingLeak
{
    private static readonly Regex Opening = new(
        @"^\s*(<\s*/?\s*(thought|think|thinking)\s*>|(thought|thinking)\s*>|\*?\s*(thinking process|thought process)\s*:?)",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    private static readonly Regex Planning = new(
        @"(^|\n)\s*\*\s*\*\s*(Step|Draft|Plan|Analy[sz]e|Goal|Constraint)\b"
        + @"|(^|\n)\s*\**\s*(Drafting|Draft(ing)? (the )?(final )?response|Final (response|answer|polish|check)|Refin(e|ing) (the )?(response|draft)|Self-correction|Constraint check)\s*\**\s*:"
        + @"|\bDrafting (the )?final response\b"
        + @"|(^|\n)\s*\d+\.\s*\*\*(Analy[sz]e|Identify|Determine|Draft|Review|Refine)\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    /// <summary>True when the reply shows her planning instead of (or before) what she says.</summary>
    public static bool Looks(string answer)
    {
        string a = answer ?? "";
        return a.Trim().Length > 0 && (Opening.IsMatch(a) || Planning.IsMatch(a));
    }

    /// <summary>What she's told when the reply is written again.</summary>
    public const string RedoNote = "[Trying again: your last try showed your planning (steps, drafts, notes to yourself) instead of just your reply. Think it through privately, then write only what you say and do, in your own voice.]";
}
