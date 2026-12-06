using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace AquilaLocal.Companion;

/// <summary>
/// Spots a reply that has gone "slurred": words run together with the spaces gone, stray symbols, letters from
/// other alphabets dropped into English words, punctuation salad. That happens when the anti-repetition settings
/// squeeze the model so hard that its natural wording is blocked and it reaches for odd pieces instead, and it
/// gets worse over time because each garbled reply is fed back as part of the conversation.
/// A garbled reply is quietly written again with gentler settings, and garbled stretches of older replies are
/// kept out of what the model re-reads, so one bad reply can't teach the next one.
/// </summary>
public static class Garble
{
    /// <summary>What she's told when the reply is written again. It doesn't blame her: it just asks for plain words.</summary>
    public const string RedoNote = "[Trying again: your last try came out garbled (words run together, stray symbols or other languages). Write this reply again in clear, ordinary English with normal spacing.]";

    // Markup she's meant to use, and links: not judged.
    private static readonly Regex Markup = new(@"</?\s*[A-Za-z][A-Za-z_-]{0,20}(\s+[^<>]{0,300})?\s*/?>|https?://\S+|www\.\S+", RegexOptions.CultureInvariant);

    // Emoticons such as ^_^ -_- >_< o_O ^^ :3 <3
    private static readonly Regex Emoticon = new(@"[\^>\-oOTxX;:=][_.]+[\^<\-oOTxX;:=]|\^\^+|<3+|[:;=]-?[\)\(DPp3\]\[/\\|]", RegexOptions.CultureInvariant);

    // "word,word" or "end.Start" with the space gone (two letters each side, so e.g. and decimals don't count).
    private static readonly Regex MissingSpace = new(@"\p{Ll}{2}[,;!?]\p{L}{2}|\p{Ll}{2}\.\p{Lu}\p{Ll}", RegexOptions.CultureInvariant);

    // Three or more mixed punctuation marks in a row ("?!" "..." "!!!" and "—" runs are fine).
    private static readonly Regex PunctuationSalad = new(@"[,;:.!?'""\-–—()\[\]{}/\\|]{3,}", RegexOptions.CultureInvariant);

    private const string OddAscii = "{}|\\^=_`#@";

    /// <summary>True when any stretch of the reply looks garbled.</summary>
    /// <param name="theirMessage">What she was answering: an alphabet they used themselves isn't counted as stray.</param>
    public static bool Looks(string answer, string? theirMessage = null) => CleanLength(answer, theirMessage) < (answer ?? "").Length;

    /// <summary>
    /// How much of the reply, from the start, reads cleanly: the whole length when nothing is garbled, otherwise
    /// where the first garbled stretch begins (at a sentence or line break).
    /// </summary>
    public static int CleanLength(string answer, string? theirMessage = null)
    {
        string text = answer ?? "";
        if (text.Trim().Length == 0)
        {
            return text.Length;
        }
        HashSet<string> theirScripts = Scripts(theirMessage ?? "");
        List<(int Start, int End)> pieces = Sentences(text);
        // Judge windows of neighbouring sentences (about 300 characters), so one odd word in a long reply doesn't
        // count, but a run of them does.
        for (int i = 0; i < pieces.Count; i++)
        {
            int end = i;
            while (end + 1 < pieces.Count && pieces[end + 1].End - pieces[i].Start <= 320)
            {
                end++;
            }
            string window = text[pieces[i].Start..pieces[end].End];
            if (Score(window, theirScripts) >= 2.0)
            {
                // The garbling starts at the first sentence of this window that scores anything at all.
                for (int j = i; j <= end; j++)
                {
                    if (Score(text[pieces[j].Start..pieces[j].End], theirScripts) > 0.0)
                    {
                        return pieces[j].Start;
                    }
                }
                return pieces[i].Start;
            }
            if (end == pieces.Count - 1)
            {
                break;
            }
        }
        return text.Length;
    }

    /// <summary>
    /// Her earlier reply as the model should re-read it: unchanged when it's fine; the clean beginning when it went
    /// garbled partway; a bare "…" when nothing in it is clean. What's saved and shown in the chat is never changed.
    /// </summary>
    public static string ForHistory(string answer, string? theirMessage = null)
    {
        string text = answer ?? "";
        int clean = CleanLength(text, theirMessage);
        if (clean >= text.Length)
        {
            return text;
        }
        string kept = CloseMarkup(text[..clean].TrimEnd());
        return kept.Length >= 40 ? kept + " …" : "…";
    }

    /// <summary>The reply cut back to its clean beginning (for scenes and talks, where it can't be redone in place). Empty when none of it is clean.</summary>
    public static string CleanPart(string answer, string? theirMessage = null)
    {
        string text = answer ?? "";
        int clean = CleanLength(text, theirMessage);
        return clean >= text.Length ? text : CloseMarkup(text[..clean].TrimEnd());
    }

    /// <summary>How garbled one stretch of text looks: 2 or more means garbled.</summary>
    public static double Score(string piece, HashSet<string>? theirScripts = null)
    {
        string text = Emoticon.Replace(Markup.Replace(piece ?? "", " "), " ");
        double score = 0.0;
        int letters = 0;
        int foreignLetters = 0;
        int foreignRuns = 0;
        string? lastScript = null;
        int odd = 0;
        int invisible = 0;
        for (int i = 0; i < text.Length; i++)
        {
            char c = text[i];
            if (char.IsLetter(c))
            {
                letters++;
                string script = ScriptOf(c);
                if (script != "Latin" && (theirScripts == null || !theirScripts.Contains(script)))
                {
                    foreignLetters++;
                    if (lastScript != script)
                    {
                        foreignRuns++;
                    }
                }
                lastScript = script;
                continue;
            }
            lastScript = null;
            if (c is '​' or '‌' or '‍' or '⁠' or '﻿' or '­' or '�')
            {
                // Zero-width joiners belong inside emoji; anywhere else they're a way of dodging a repeat.
                bool emojiJoin = c == '‍' && i > 0 && (char.IsSurrogate(text[i - 1]) || text[i - 1] == '️');
                if (!emojiJoin)
                {
                    invisible++;
                }
                continue;
            }
            if (OddAscii.Contains(c) || IsOddSymbol(text, i))
            {
                odd++;
            }
        }
        if (letters < 12)
        {
            return 0.0;
        }
        // Another alphabet: a run of two or more letters, unless they wrote in it themselves.
        if (foreignLetters >= 2)
        {
            score += Math.Min(3.0, foreignRuns * 1.0 + (foreignLetters >= 6 ? 1.0 : 0.0));
        }
        score += Math.Min(3.0, invisible * 1.0);
        score += Math.Min(3.0, odd * 0.5);
        score += Math.Min(3.0, MissingSpace.Matches(text).Count * 0.75);
        foreach (Match m in PunctuationSalad.Matches(text))
        {
            string run = m.Value;
            if (!IsOrdinaryPunctuationRun(run))
            {
                score += 0.75;
            }
        }
        // Words run together: very long words, words joined mid-way ("wantYou"), letters of two alphabets in one word.
        int words = 0;
        int wordLetters = 0;
        foreach (string raw in text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries))
        {
            foreach (string part in raw.Split('-', '–', '—', '/'))
            {
                string word = TrimPunctuation(part);
                if (word.Length == 0 || !word.Any(char.IsLetter))
                {
                    continue;
                }
                words++;
                wordLetters += word.Count(char.IsLetter);
                int run = word.Count(char.IsLetter);
                if (run >= 17 && word.All(ch => char.IsLetter(ch) || ch is '\'' or '’') && !Stretched(word))
                {
                    score += run >= 24 ? 2.0 : 1.0;
                }
                if (Joined(word))
                {
                    score += 1.0;
                }
                if (MixedScripts(word))
                {
                    score += 2.0;
                }
            }
        }
        if (words >= 12 && (double)wordLetters / words > 8.5)
        {
            score += 2.0;
        }
        return score;
    }

    private static bool IsOrdinaryPunctuationRun(string run)
    {
        // "...", "!!!", "?!?", "—", "--", ".'", "!\"", "?)", ")." , "...?" and the like.
        string squeezed = new string(run.Distinct().ToArray());
        if (squeezed.All(ch => ch is '.' or '!' or '?' or '…'))
        {
            return true;
        }
        if (squeezed.All(ch => ch is '-' or '–' or '—'))
        {
            return true;
        }
        // Closing quotes and brackets after a sentence end, or opening ones before: at most one sentence mark kind.
        int sentenceMarks = run.Count(ch => ch is '.' or '!' or '?' or ',');
        int wrappers = run.Count(ch => ch is '"' or '\'' or ')' or '(' or '-' or '—' or '–');
        return sentenceMarks + wrappers == run.Length && run.Length <= 6 && wrappers <= 2;
    }

    private static string TrimPunctuation(string word)
    {
        int a = 0;
        int b = word.Length;
        while (a < b && !char.IsLetterOrDigit(word[a]))
        {
            a++;
        }
        while (b > a && !char.IsLetterOrDigit(word[b - 1]))
        {
            b--;
        }
        string w = word[a..b];
        // Possessives and contractions: "Takeru's", "she'd".
        int apostrophe = w.IndexOfAny(new[] { '\'', '’' });
        return apostrophe > 0 && w.Length - apostrophe <= 3 ? w[..apostrophe] : w;
    }

    /// <summary>"sooooooooooooooooo" and "mmmmmmmmhmmmmmm" are stretched, not joined.</summary>
    private static bool Stretched(string word)
    {
        return word.ToLowerInvariant().Distinct().Count() <= 5;
    }

    /// <summary>A lowercase run of 3+ letters straight into a capitalised word ("wantYou", "softlyThen"): two words with the space gone.</summary>
    private static bool Joined(string word)
    {
        for (int i = 3; i < word.Length - 2; i++)
        {
            if (char.IsUpper(word[i]) && char.IsLower(word[i + 1]) && char.IsLower(word[i + 2])
                && char.IsLower(word[i - 1]) && char.IsLower(word[i - 2]) && char.IsLower(word[i - 3]))
            {
                return true;
            }
        }
        return false;
    }

    private static bool MixedScripts(string word)
    {
        string? first = null;
        foreach (char c in word)
        {
            if (!char.IsLetter(c))
            {
                continue;
            }
            string s = ScriptOf(c);
            if (first == null)
            {
                first = s;
            }
            else if (s != first && !(IsCjk(s) && IsCjk(first)))
            {
                return true;
            }
        }
        return false;
    }

    private static bool IsCjk(string script) => script is "Han" or "Kana" or "Hangul";

    private static HashSet<string> Scripts(string text)
    {
        var scripts = new HashSet<string>();
        foreach (char c in text)
        {
            if (char.IsLetter(c))
            {
                scripts.Add(ScriptOf(c));
            }
        }
        if (scripts.Overlaps(new[] { "Han", "Kana" }))
        {
            // Japanese mixes kanji and kana.
            scripts.Add("Han");
            scripts.Add("Kana");
        }
        return scripts;
    }

    private static string ScriptOf(char c)
    {
        int u = c;
        return u switch
        {
            <= 0x024F => "Latin",
            >= 0x1E00 and <= 0x1EFF => "Latin",
            >= 0x0370 and <= 0x03FF => "Greek",
            >= 0x1F00 and <= 0x1FFF => "Greek",
            >= 0x0400 and <= 0x052F => "Cyrillic",
            >= 0x0590 and <= 0x05FF => "Hebrew",
            >= 0x0600 and <= 0x06FF => "Arabic",
            >= 0x0900 and <= 0x0DFF => "Indic",
            >= 0x0E00 and <= 0x0EFF => "Thai",
            >= 0x1100 and <= 0x11FF => "Hangul",
            >= 0xAC00 and <= 0xD7AF => "Hangul",
            >= 0x3040 and <= 0x30FF => "Kana",
            >= 0x31F0 and <= 0x31FF => "Kana",
            >= 0xFF66 and <= 0xFF9F => "Kana",
            >= 0x3400 and <= 0x9FFF => "Han",
            >= 0xF900 and <= 0xFAFF => "Han",
            _ => "Other"
        };
    }

    /// <summary>Symbols that don't belong in someone talking: maths, box drawing, private-use, odd marks. Emoji, hearts, stars, currency before a number, and degrees are fine.</summary>
    private static bool IsOddSymbol(string text, int i)
    {
        char c = text[i];
        if (char.IsSurrogate(c) || c == '️' || c == '⃣')
        {
            return false; // emoji
        }
        if (c is >= '☀' and <= '➿' || c is >= '⬀' and <= '⯿' || c is '❤' or '♥' or '♡')
        {
            return false; // hearts, stars, suns, check marks: the emoji-ish symbols
        }
        if (c is '°' or '…' or '’' or '‘' or '“' or '”' or '•' or '·' or '©' or '®' or '™' or '♪' or '♫' or '%' or '&' or '+')
        {
            return false;
        }
        if (c is '$' or '£' or '€' or '¥')
        {
            return !(i + 1 < text.Length && char.IsDigit(text[i + 1]));
        }
        if (char.IsLetterOrDigit(c) || char.IsWhiteSpace(c))
        {
            return false;
        }
        UnicodeCategory cat = char.GetUnicodeCategory(c);
        if (cat is UnicodeCategory.PrivateUse or UnicodeCategory.MathSymbol or UnicodeCategory.ModifierSymbol or UnicodeCategory.OtherSymbol or UnicodeCategory.CurrencySymbol or UnicodeCategory.Control)
        {
            return c != '\n' && c != '\r' && c != '\t' && c != '<' && c != '>' && c != '~';
        }
        // Punctuation outside everyday English: « » ‹ › ¿ ¡ § ¶ † ‡ ※ ⁂ 、 。 and the like.
        if (c > '\u007F' && cat is UnicodeCategory.OtherPunctuation or UnicodeCategory.InitialQuotePunctuation or UnicodeCategory.FinalQuotePunctuation or UnicodeCategory.OpenPunctuation or UnicodeCategory.ClosePunctuation or UnicodeCategory.ConnectorPunctuation)
        {
            return true;
        }
        return false;
    }

    /// <summary>Sentence and line pieces, as (start, end) ranges covering the whole text in order.</summary>
    private static List<(int Start, int End)> Sentences(string text)
    {
        var pieces = new List<(int, int)>();
        int start = 0;
        for (int i = 0; i < text.Length; i++)
        {
            char c = text[i];
            bool end = c == '\n'
                || ((c is '.' or '!' or '?' or '…') && i + 1 < text.Length && char.IsWhiteSpace(text[i + 1]));
            if (end || i - start >= 240)
            {
                pieces.Add((start, i + 1));
                start = i + 1;
            }
        }
        if (start < text.Length)
        {
            pieces.Add((start, text.Length));
        }
        return pieces;
    }

    /// <summary>Closes an &lt;action&gt; or &lt;thought&gt; left open where the reply was cut.</summary>
    private static string CloseMarkup(string text)
    {
        var sb = new StringBuilder(text);
        foreach (string tag in new[] { "action", "thought" })
        {
            int opens = Regex.Matches(text, "<" + tag + ">", RegexOptions.IgnoreCase).Count;
            int closes = Regex.Matches(text, "</" + tag + ">", RegexOptions.IgnoreCase).Count;
            if (opens > closes)
            {
                sb.Append("</").Append(tag).Append('>');
            }
        }
        return sb.ToString();
    }
}
