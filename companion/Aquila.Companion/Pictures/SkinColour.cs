using System.Text.RegularExpressions;

namespace AquilaLocal.Companion.Pictures;

/// <summary>
/// The anime model (Illustrious) has learned that coloured skin next to a man means a demon man: ask for a
/// red-skinned woman with an ordinary man, and it tends to make him the red demon and her ordinary. Its text
/// encoder doesn't tie a colour to one person, and its training pictures decide who gets it.
///
/// For a picture with a woman and a man where one of them has unusual skin, this:
/// - names the colour with the tag the model learned for that person ("red-skinned female", not just "red skin"),
/// - and adds the other person's version of it to what to avoid ("red-skinned male", "demon boy", ...),
/// but only when that other person wasn't asked to be a demon or monster themselves. Nothing is ever banned:
/// ask for a demon man and nothing is added.
/// </summary>
public static class SkinColour
{
    /// <summary>The skin colours that aren't a human skin tone.</summary>
    public static readonly IReadOnlyList<string> Colours = new[] { "red", "blue", "purple", "green", "pink", "grey", "gray", "orange", "yellow", "lavender" };

    private static readonly string ColourGroup = "(" + string.Join("|", Colours) + ")";

    private static readonly Regex Gendered = new(@"\b" + ColourGroup + @"[- ]skinned\s+(female|woman|girl|male|man|boy)\b", RegexOptions.IgnoreCase);

    private static readonly Regex Plain = new(@"\b" + ColourGroup + @"\s+skin\b", RegexOptions.IgnoreCase);

    private static readonly Regex FemaleToken = new(@"\b(\d\+?\s?girls?|multiple girls|female|woman|women|girl|lady|ladies|wife|girlfriend|she|her|hers|herself)\b", RegexOptions.IgnoreCase);

    private static readonly Regex MaleToken = new(@"\b(\d\+?\s?boys?|multiple boys|male|man|men|boy|guy|husband|boyfriend|he|him|his|himself)\b", RegexOptions.IgnoreCase);

    /// <summary>The man was asked to be something other than human: then nothing about him is held back.</summary>
    private static readonly Regex MaleNotHuman = new(@"\b(demon boy|demon man|male demon|incubus|devil|monster boy|monster(?!\s*girl)|orc|goblin|minotaur|oni(?!\s*girl)|horned (?:man|male|boy)|alien|android|robot)\b", RegexOptions.IgnoreCase);

    /// <summary>The woman was asked to be something other than human.</summary>
    private static readonly Regex FemaleNotHuman = new(@"\b(demon girl|female demon|succubus|monster girl|oni girl|lamia|alien|android|robot)\b", RegexOptions.IgnoreCase);

    private static readonly Regex Horns = new(@"\bhorns?\b", RegexOptions.IgnoreCase);

    /// <summary>The prompt with each unusual skin colour named for its owner, and what to add to the avoid list (", ..." or "").</summary>
    public static (string Prompt, string Avoid) Fit(string prompt)
    {
        string p = prompt ?? "";
        bool hasWoman = FemaleToken.IsMatch(p);
        bool hasMan = MaleToken.IsMatch(p);
        if (!hasWoman || !hasMan)
        {
            return (p, "");
        }
        var female = new List<string>();
        var male = new List<string>();
        foreach (Match m in Gendered.Matches(p))
        {
            string colour = Norm(m.Groups[1].Value);
            bool isFemale = m.Groups[2].Value.ToLowerInvariant() is "female" or "woman" or "girl";
            Add(isFemale ? female : male, colour);
        }

        // "red skin" on its own belongs to whoever was described just before it (or, failing that, just after).
        var plain = Plain.Matches(p).Cast<Match>().ToList();
        var owners = new List<(Match Match, bool Female)>();
        foreach (Match m in plain)
        {
            bool? owner = OwnerAt(p, m.Index);
            bool isFemale = owner ?? true;
            owners.Add((m, isFemale));
            Add(isFemale ? female : male, Norm(m.Groups[1].Value));
        }
        if (female.Count == 0 && male.Count == 0)
        {
            return (p, "");
        }

        // Name each plain colour with the owner's tag, right where it was written (so its place in the prompt keeps).
        for (int i = owners.Count - 1; i >= 0; i--)
        {
            (Match m, bool isFemale) = owners[i];
            string colour = Norm(m.Groups[1].Value);
            string tag = colour + "-skinned " + (isFemale ? "female" : "male");
            if (Regex.IsMatch(p, @"\b" + Regex.Escape(colour) + @"[- ]skinned\s+" + (isFemale ? "(female|woman|girl)" : "(male|man|boy)") + @"\b", RegexOptions.IgnoreCase))
            {
                continue;
            }
            p = p[..m.Index] + tag + ", " + p[m.Index..];
        }
        if (!Regex.IsMatch(p, @"\bcolou?red skin\b", RegexOptions.IgnoreCase))
        {
            Match first = Gendered.Match(p);
            if (first.Success)
            {
                p = p[..(first.Index + first.Length)] + ", colored skin" + p[(first.Index + first.Length)..];
            }
        }

        var avoid = new List<string>();
        // Only one of them coloured: keep the colour off the other one.
        if (female.Count > 0 && male.Count == 0 && !MaleNotHuman.IsMatch(p))
        {
            avoid.AddRange(female.Select(c => c + "-skinned male"));
            avoid.AddRange(new[] { "demon boy", "monster boy", "incubus" });
            if (!Horns.IsMatch(p))
            {
                avoid.Add("horns");
            }
        }
        else if (male.Count > 0 && female.Count == 0 && !FemaleNotHuman.IsMatch(p))
        {
            avoid.AddRange(male.Select(c => c + "-skinned female"));
            avoid.AddRange(new[] { "demon girl", "monster girl", "succubus" });
            if (!Horns.IsMatch(p))
            {
                avoid.Add("horns");
            }
        }
        return (p, avoid.Count > 0 ? ", " + string.Join(", ", avoid.Distinct()) : "");
    }

    private static readonly Regex CountTag = new(@"^\s*(\d\+?\s?(girls?|boys?)|multiple (girls|boys))\s*$", RegexOptions.IgnoreCase);

    /// <summary>
    /// Whose a plain colour is: a person named in the same item ("the man has blue skin"), else the nearest person
    /// word before it in its block, else the block's own 1girl/1boy when it's one person's block after a BREAK.
    /// The counts at the front of a whole prompt ("1girl, 1boy") say nothing about whose it is. Null when unclear.
    /// </summary>
    private static bool? OwnerAt(string p, int at)
    {
        int itemStart = p.LastIndexOf(',', Math.Max(0, at - 1)) + 1;
        int itemEnd = p.IndexOf(',', at);
        string item = p[itemStart..(itemEnd < 0 ? p.Length : itemEnd)];
        bool? own = Person(item, counts: false);
        if (own != null)
        {
            return own;
        }
        string[] before = p[..itemStart].Split(',');
        bool? count = null;
        for (int i = before.Length - 1; i >= 0; i--)
        {
            string it = before[i].Trim();
            if (it == "BREAK")
            {
                return count;
            }
            bool? who = Person(it, counts: false);
            if (who != null)
            {
                return who;
            }
            if (CountTag.IsMatch(it))
            {
                count = Person(it, counts: true);
            }
        }
        return null;
    }

    /// <summary>True for a woman, false for a man, null for neither or both.</summary>
    private static bool? Person(string item, bool counts)
    {
        if (!counts && CountTag.IsMatch(item))
        {
            return null;
        }
        bool f = FemaleToken.IsMatch(item);
        bool m = MaleToken.IsMatch(item);
        return f == m ? null : f;
    }

    private static string Norm(string colour) => colour.ToLowerInvariant() == "gray" ? "grey" : colour.ToLowerInvariant();

    private static void Add(List<string> list, string colour)
    {
        if (!list.Contains(colour))
        {
            list.Add(colour);
        }
    }

    /// <summary>
    /// "BREAK" between groups of tags makes the anime engine read each group as its own block, which keeps one
    /// person's looks from spreading to another. It only works in capitals, as its own item; the writer writes tags
    /// in lowercase, so a lone "break" item is put back in capitals (and "break" inside a tag, like "lunch break", is left).
    /// </summary>
    public static string Breaks(string prompt)
    {
        string p = Regex.Replace(prompt ?? "", @"(?<=^|,)\s*break\s*(?=,|$)", " BREAK", RegexOptions.IgnoreCase);
        // Nothing before the first block or after the last: a BREAK there would only waste a block.
        p = Regex.Replace(p, @"^\s*BREAK\s*,?\s*", "");
        p = Regex.Replace(p, @",?\s*BREAK\s*,?\s*$", "");
        return p.Trim();
    }
}
