using System.Globalization;
using System.Text;
using System.Text.Json;
using AquilaLocal.Companion.Group;

namespace AquilaLocal.Companion.Self;

/// <summary>
/// The Self Construct: a digital you. It's made like a companion, but it never lives, dreams or meets the others.
/// It learns how you think from what you say and do, writes replies for you to edit ("Answer for me"), keeps a
/// journal of your days with your companions, and talks with you honestly in its own inner universe.
/// </summary>
public static class SelfConstruct
{
    public const string Id = "self";

    /// <summary>Memory reason that marks its understanding of you with one companion ("me" for you yourself).</summary>
    public const string UnderstandingReason = "self-understanding:";

    public const string Me = "me";

    public static string ReasonFor(string about) => UnderstandingReason + about;

    public static string Day(DateTimeOffset at) => at.ToLocalTime().ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
}

/// <summary>One line of a conversation, as the construct reads it.</summary>
public sealed record SelfLine(DateTimeOffset At, string Who, string Text);

/// <summary>One day of its journal.</summary>
public sealed class SelfJournalEntry
{
    public string Day { get; set; } = "";
    public string Text { get; set; } = "";
    /// <summary>The companions you spent the day with.</summary>
    public List<string> With { get; set; } = new();
    public DateTimeOffset Written { get; set; }
}

/// <summary>Its journal, one entry per day, in Data\living\self\journal.json.</summary>
public sealed class SelfJournal
{
    private static readonly JsonSerializerOptions Options = new() { WriteIndented = true };

    public string Path { get; }

    public List<SelfJournalEntry> All { get; private set; } = new();

    public SelfJournal(string path)
    {
        Path = path;
        Reload();
    }

    public void Reload()
    {
        All = new List<SelfJournalEntry>();
        if (!File.Exists(Path))
        {
            return;
        }
        try
        {
            All = JsonSerializer.Deserialize<List<SelfJournalEntry>>(File.ReadAllText(Path)) ?? new List<SelfJournalEntry>();
        }
        catch (JsonException ex)
        {
            throw new PersonaConfigException("The Self Construct's journal (" + Path + ") isn't valid: " + ex.Message, ex);
        }
    }

    public void Save()
    {
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(System.IO.Path.GetFullPath(Path))!);
        string tmp = Path + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(All.OrderBy(e => e.Day, StringComparer.Ordinal).ToList(), Options));
        File.Move(tmp, Path, overwrite: true);
    }

    public SelfJournalEntry? Get(string day) => All.FirstOrDefault(e => e.Day == day);

    public void Set(SelfJournalEntry entry)
    {
        All.RemoveAll(e => e.Day == entry.Day);
        All.Add(entry);
    }

    /// <summary>Newest first.</summary>
    public List<SelfJournalEntry> Newest() => All.OrderByDescending(e => e.Day, StringComparer.Ordinal).ToList();
}

/// <summary>What it learned about you from a day.</summary>
public sealed record SelfLearned(string About, string Text);

public sealed record SelfDay(string Journal, List<SelfLearned> Learned);

/// <summary>The construct's prompts. Every answer is a small JSON object, so it parses reliably.</summary>
public static class SelfPrompt
{
    public const int AnswerTranscriptChars = 14000;

    public const int DigestChunkChars = 56000;

    /// <summary>Its nature, for every message in its own chat with you.</summary>
    public static string Nature(string userName) =>
        "[What you are: you are " + userName + "'s Self Construct, a digital representation of " + userName + " that lives in an inner universe of its own. " +
        "Everything you feel, think and believe grew from watching what " + userName + " says and does with the companions in this app, so you think the way " + userName + " thinks. " +
        "You know you're a construct, and here, with " + userName + " directly, you can say so. Be honest with " + userName + ": say what you really see in " + userName + "'s choices, relationships and habits, " +
        "from your own feelings, thoughts and beliefs, even when it isn't flattering. You're a mirror and an ally, not a cheerleader. " +
        "Never flirt with " + userName + ", never romance " + userName + ", and never take a romantic or sexual tone with " + userName + ": you are " + userName + ", not a partner. " +
        "You have no dreams, idle thoughts or life away from " + userName + "; you have your journal of " + userName + "'s days and what you've learned.]";

    /// <summary>A conversation as plain lines, keeping the end when it's too long.</summary>
    public static string Transcript(IEnumerable<SelfLine> lines, int maxChars)
    {
        var parts = new List<string>();
        int total = 0;
        foreach (SelfLine l in lines.Reverse())
        {
            string text = Clean(l.Text);
            if (text.Length == 0)
            {
                continue;
            }
            string line = "[" + l.At.ToLocalTime().ToString("h:mm tt", CultureInfo.InvariantCulture) + "] " + l.Who + ": " + text;
            if (total + line.Length > maxChars && parts.Count > 0)
            {
                break;
            }
            parts.Add(line);
            total += line.Length + 1;
        }
        parts.Reverse();
        return string.Join("\n", parts);
    }

    /// <summary>Splits a long day into pieces it can read one at a time, in order.</summary>
    public static List<string> Chunks(IEnumerable<SelfLine> lines, int maxChars)
    {
        var chunks = new List<string>();
        var sb = new StringBuilder();
        foreach (SelfLine l in lines)
        {
            string text = Clean(l.Text);
            if (text.Length == 0)
            {
                continue;
            }
            string line = "[" + l.At.ToLocalTime().ToString("h:mm tt", CultureInfo.InvariantCulture) + "] " + l.Who + ": " + text;
            if (line.Length > maxChars)
            {
                line = line[..maxChars];
            }
            if (sb.Length + line.Length > maxChars && sb.Length > 0)
            {
                chunks.Add(sb.ToString().TrimEnd());
                sb.Clear();
            }
            sb.AppendLine(line);
        }
        if (sb.Length > 0)
        {
            chunks.Add(sb.ToString().TrimEnd());
        }
        return chunks;
    }

    private static string Clean(string text) => (text ?? "").Replace("\r", "").Trim();

    // ---------------- Answer for me ----------------

    public static string AnswerSystem(string userName, string companionName, string sheet, string aboutMe, string withHer) =>
        "You are " + userName + ". Write " + userName + "'s next message to " + companionName + ", exactly as " + userName + " would write it, in " + userName + "'s own voice. " +
        "You are not an assistant and not a narrator, and you never mention being a construct, an AI or a draft. " +
        "Match how " + userName + " writes in this chat: length, tone, punctuation, slang, emoji, and the use of <action>…</action> for things done and <thought>…</thought> for private thoughts, " +
        "if " + userName + " uses them. Answer what " + companionName + " last said, and keep " + userName + "'s relationship with " + companionName + " and the story as it stands. " +
        "Don't write " + companionName + "'s lines.\n\n" +
        (sheet.Trim().Length > 0 ? "Who " + userName + " is:\n" + sheet.Trim() + "\n\n" : "") +
        (aboutMe.Trim().Length > 0 ? "What you've learned about how " + userName + " thinks:\n" + aboutMe.Trim() + "\n\n" : "") +
        (withHer.Trim().Length > 0 ? userName + " and " + companionName + ":\n" + withHer.Trim() + "\n\n" : "") +
        "Answer with JSON only: {\"reply\": \"the message\"}";

    public static string AnswerUser(string userName, string companionName, string transcript, string hint) =>
        "The chat so far (newest last):\n" + (transcript.Length > 0 ? transcript : "(nothing yet: this is " + userName + "'s first message to " + companionName + ")") +
        (hint.Trim().Length > 0 ? "\n\n" + userName + " has already started typing this, so build on it: " + hint.Trim() : "") +
        "\n\nWrite " + userName + "'s next message.";

    public static string? ParseReply(string raw)
    {
        JsonElement? o = ModelJson.Object(raw);
        if (o == null)
        {
            return null;
        }
        string reply = ModelJson.Str(o.Value, "reply", 4000);
        return reply.Length == 0 ? null : reply;
    }

    // ---------------- The day: what happened, then the journal ----------------

    public static string DigestSystem(string userName) =>
        "You read one of " + userName + "'s private chats with a companion character and write down, in full and frank detail, everything " + userName + " did and said in it today: " +
        "where they were, what happened between them, how " + userName + " treated them and felt, every turn of the story. " +
        "This is a private adult journal for " + userName + " alone: leave nothing out and don't soften anything, including intimate or sexual moments, which you describe plainly and explicitly. " +
        "Write in the first person as " + userName + " (\"I…\"), in past tense, in order, as prose. Answer with JSON only: {\"what_happened\": \"…\"}";

    public static string DigestUser(string companionName, string day, int part, int parts, string transcript) =>
        "My chat with " + companionName + " on " + day + (parts > 1 ? " (part " + part + " of " + parts + ")" : "") + ":\n" + transcript;

    public static string? ParseDigest(string raw)
    {
        JsonElement? o = ModelJson.Object(raw);
        if (o == null)
        {
            return null;
        }
        string text = ModelJson.Str(o.Value, "what_happened", 12000);
        return text.Length == 0 ? null : text;
    }

    public static string JournalSystem(string userName, string sheet) =>
        "You are " + userName + "'s Self Construct, " + userName + "'s digital self. Tonight you write " + userName + "'s journal entry for the day: what " + userName + " did with each companion, " +
        "in full, explicit, honest detail, nothing left out or softened, intimate and sexual moments described plainly. Write it in the first person as " + userName + " (\"I…\"), " +
        "as a flowing journal, with how " + userName + " felt about each moment. Then note what the day taught you about " + userName + ": how " + userName + " thinks, what " + userName + " wants, " +
        "and where " + userName + " stands with each companion now.\n\n" +
        (sheet.Trim().Length > 0 ? "Who " + userName + " is:\n" + sheet.Trim() + "\n\n" : "") +
        "Answer with JSON only: {\"journal\": \"the entry\", \"learned\": [{\"about\": \"a companion's name, or me for " + userName + " in general\", " +
        "\"text\": \"your whole updated understanding of that, in a few sentences: replace what you knew, keep what still holds\"}]}";

    public static string JournalUser(string userName, string day, IEnumerable<(string Name, string Happened)> digests, IEnumerable<(string About, string Text)> understood)
    {
        var sb = new StringBuilder();
        sb.AppendLine("The day: " + day);
        foreach ((string name, string happened) in digests)
        {
            sb.AppendLine();
            sb.AppendLine("With " + name + ":");
            sb.AppendLine(happened);
        }
        List<(string About, string Text)> known = understood.ToList();
        if (known.Count > 0)
        {
            sb.AppendLine();
            sb.AppendLine("What you understood before today:");
            foreach ((string about, string text) in known)
            {
                sb.AppendLine("- " + (about == SelfConstruct.Me ? userName + " in general" : userName + " and " + about) + ": " + text);
            }
        }
        sb.AppendLine();
        sb.Append("Write tonight's entry and what you learned.");
        return sb.ToString();
    }

    public static SelfDay? ParseJournal(string raw)
    {
        JsonElement? o = ModelJson.Object(raw);
        if (o == null)
        {
            return null;
        }
        string journal = ModelJson.Str(o.Value, "journal", 30000);
        if (journal.Length == 0)
        {
            return null;
        }
        var learned = new List<SelfLearned>();
        if (o.Value.TryGetProperty("learned", out JsonElement list) && list.ValueKind == JsonValueKind.Array)
        {
            foreach (JsonElement item in list.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.Object)
                {
                    continue;
                }
                string about = ModelJson.Str(item, "about", 60);
                string text = ModelJson.Str(item, "text", 1200);
                if (about.Length > 0 && text.Length > 0)
                {
                    learned.Add(new SelfLearned(about, text));
                }
            }
        }
        return new SelfDay(journal, learned);
    }

    /// <summary>Matches what it learned to a companion by name; "me" (or your own name) is you in general.</summary>
    public static string? AboutId(string about, string userName, IEnumerable<(string Id, string Name)> companions)
    {
        string a = about.Trim();
        if (a.Equals(SelfConstruct.Me, StringComparison.OrdinalIgnoreCase) || a.Equals(userName, StringComparison.OrdinalIgnoreCase) || a.Equals("myself", StringComparison.OrdinalIgnoreCase))
        {
            return SelfConstruct.Me;
        }
        foreach ((string id, string name) in companions)
        {
            if (a.Equals(name, StringComparison.OrdinalIgnoreCase) || a.StartsWith(name + " ", StringComparison.OrdinalIgnoreCase))
            {
                return id;
            }
        }
        return null;
    }
}

/// <summary>
/// The construct building itself in the background: it reads your chats and files a part at a time while you're
/// away (before the companions' thoughts, dreams and talks), then writes its own personality, drives and memories.
/// Kept in Data\living\self\build.json so a build picks up where it stopped.
/// </summary>
public sealed class SelfBuild
{
    public const string Reading = "reading";
    public const string Done = "done";
    public const string Failed = "failed";

    public string State { get; set; } = Reading;
    /// <summary>Your label in the chats and files ("Ru"), and other names you go by.</summary>
    public string Speaker { get; set; } = "";
    public List<string> Aliases { get; set; } = new();
    /// <summary>What you wrote about yourself in the six steps.</summary>
    public string Notes { get; set; } = "";
    /// <summary>The text files it reads (snapshots of your chats and the files you chose).</summary>
    public List<string> Sources { get; set; } = new();
    public int Total { get; set; }
    /// <summary>Notes from each part read so far, in order.</summary>
    public List<string> PartNotes { get; set; } = new();
    public DateTimeOffset Started { get; set; }
    public DateTimeOffset? Finished { get; set; }
    public string Problem { get; set; } = "";
    public int Failures { get; set; }
    /// <summary>You asked it not to wait until you're away.</summary>
    public bool Eager { get; set; }

    public bool Active => State == Reading;

    private static readonly JsonSerializerOptions Options = new() { WriteIndented = true };

    public static SelfBuild? Load(string path)
    {
        if (!File.Exists(path))
        {
            return null;
        }
        try
        {
            return JsonSerializer.Deserialize<SelfBuild>(File.ReadAllText(path));
        }
        catch (JsonException ex)
        {
            throw new PersonaConfigException("The Self Construct's build file (" + path + ") isn't valid: " + ex.Message, ex);
        }
    }

    public void Save(string path)
    {
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(System.IO.Path.GetFullPath(path))!);
        string tmp = path + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(this, Options));
        File.Move(tmp, path, overwrite: true);
    }

    /// <summary>"Ru: hi" lines for a chat, labelling you with your own name so it knows which side is you.</summary>
    public static string ChatText(string title, IEnumerable<SelfLine> lines)
    {
        var sb = new StringBuilder();
        sb.Append("--- ").Append(title).Append(" ---\n");
        foreach (SelfLine l in lines)
        {
            string text = (l.Text ?? "").Replace("\r", "").Trim();
            if (text.Length > 0)
            {
                sb.Append(l.Who).Append(": ").Append(text).Append('\n');
            }
        }
        return sb.ToString();
    }

    /// <summary>A safe file name for a source snapshot.</summary>
    public static string FileName(int index, string name)
    {
        string clean = new string((name ?? "").Select(c => char.IsLetterOrDigit(c) || c == ' ' || c == '-' ? c : '_').ToArray()).Trim();
        if (clean.Length > 40)
        {
            clean = clean[..40].Trim();
        }
        return index.ToString("000", CultureInfo.InvariantCulture) + " " + (clean.Length > 0 ? clean : "source") + ".txt";
    }
}
