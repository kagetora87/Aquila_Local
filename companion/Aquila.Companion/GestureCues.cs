using System.Text;
using System.Text.RegularExpressions;

namespace AquilaLocal.Companion;

/// <summary>One of her avatar's animations, as she's told about it: its name, when it fits, and any sounds that play with it.</summary>
public sealed record GestureOption(string Name, string When, IReadOnlyList<string> Sounds);

/// <summary>
/// &lt;gesture&gt;name&lt;/gesture&gt;: she picks the avatar animation herself, from a list in her (stable) system
/// prompt, right where she does it. She knows the scene, so "putting on clothes" isn't set off by salad dressing.
/// </summary>
public static class GestureCues
{
    public const int MaxListed = 80;

    private static readonly Regex Cue = new(@"<gesture>([^<>\n]{1,60})</gesture\s*>", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    /// <summary>An unfinished cue at the end of a reply that's still being written.</summary>
    private static readonly Regex Partial = new(@"<(g|ge|ges|gest|gestu|gestur|gesture|gesture>[^<>\n]{0,60}(<(/(g(e(s(t(u(r(e)?)?)?)?)?)?)?)?)?)$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    public static bool HasCue(string text) => Cue.IsMatch(text ?? "");

    /// <summary>The animation names she cued, in order.</summary>
    public static List<string> Names(string text) =>
        Cue.Matches(text ?? "").Select(m => m.Groups[1].Value.Trim()).Where(n => n.Length > 0).ToList();

    /// <summary>The text without its cues (finished or still being written).</summary>
    public static string Strip(string text)
    {
        if (string.IsNullOrEmpty(text) || !text.Contains('<'))
        {
            return text ?? "";
        }
        string s = Partial.Replace(Cue.Replace(text, ""), "");
        return Regex.Replace(s, @"[ \t]{2,}", " ");
    }

    /// <summary>Cues become blanks of the same length, so the voice skips them and positions don't move.</summary>
    public static string Mask(string text)
    {
        if (string.IsNullOrEmpty(text) || !text.Contains('<'))
        {
            return text ?? "";
        }
        return Cue.Replace(text, m => new string(' ', m.Length));
    }

    /// <summary>The animation a cue means: its exact name, or the same letters ignoring case, spaces and dashes. Null when none.</summary>
    public static string? Match(string cue, IEnumerable<string> names)
    {
        List<string> list = names.ToList();
        string exact = list.FirstOrDefault(n => string.Equals(n, cue.Trim(), StringComparison.OrdinalIgnoreCase)) ?? "";
        if (exact.Length > 0)
        {
            return exact;
        }
        string want = Squash(cue);
        return want.Length == 0 ? null : list.FirstOrDefault(n => Squash(n) == want);
    }

    private static string Squash(string s) => new string(s.ToLowerInvariant().Where(char.IsLetterOrDigit).ToArray());

    /// <summary>What she's told about her avatar's animations (empty when there are none). Sorted, so it's the same every time.</summary>
    public static string Prompt(IEnumerable<GestureOption> options)
    {
        List<GestureOption> list = options.Where(o => o.Name.Trim().Length > 0).OrderBy(o => o.Name, StringComparer.OrdinalIgnoreCase).Take(MaxListed).ToList();
        if (list.Count == 0)
        {
            return "";
        }
        var sb = new StringBuilder();
        sb.Append("Your avatar: a picture of you beside the chat shows what you're doing, and it can play the animations below. ")
          .Append("When you actually do one of these in a reply (something you do, not something you only talk about or think), put <gesture>its exact name</gesture> right where you do it. ")
          .Append("At most one in a reply; if none fits what you're doing, put none. Nobody sees the tag; never mention it. ")
          .Append("Some animations bring their own sound: don't also play that sound from the soundboard.\n")
          .Append("Animations (name: when it fits):\n");
        foreach (GestureOption o in list)
        {
            sb.Append("- ").Append(o.Name.Trim());
            string when = o.When.Trim();
            if (when.Length > 0)
            {
                sb.Append(": ").Append(when.Length > 120 ? when[..120] + "…" : when);
            }
            if (o.Sounds.Count > 0)
            {
                sb.Append(" (plays its own sound: ").Append(string.Join(" or ", o.Sounds.Take(4))).Append(')');
            }
            sb.Append('\n');
        }
        return sb.ToString().TrimEnd();
    }
}
