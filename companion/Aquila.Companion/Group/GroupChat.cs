using System.Text;
using System.Text.RegularExpressions;
using AquilaLocal.Companion.Living;

namespace AquilaLocal.Companion.Group;

/// <summary>Someone you invited into a chat with one of your companions.</summary>
public sealed class ChatGuest
{
    public string PersonaId { get; set; } = "";
    public string Name { get; set; } = "";

    /// <summary>What the guest knows about why they're here (also told to the companion whose chat it is).</summary>
    public string Knows { get; set; } = "";

    /// <summary>The narrator's notes: shape the story, but the guest is never told them.</summary>
    public string NarratorNotes { get; set; } = "";

    /// <summary>Speaks as soon as they arrive, or waits until someone talks to them.</summary>
    public bool SpeaksOnArrival { get; set; }

    /// <summary>Still waiting to be spoken to (only for guests who don't speak on arrival).</summary>
    public bool Waiting { get; set; }

    public DateTimeOffset JoinedAt { get; set; }

    /// <summary>The id of the turn that marks their arrival; they witnessed everything from there on.</summary>
    public string JoinedTurnId { get; set; } = "";

    public bool Present { get; set; } = true;
}

/// <summary>One line of a group chat as everyone heard it.</summary>
public sealed record GroupLine(string SpeakerId, string SpeakerName, string Text, string Kind = GroupLine.Said)
{
    public const string Said = "said";
    public const string Arrived = "arrived";
    public const string Left = "left";
}

/// <summary>The words a group chat is told in: who's here, the transcript, whose turn it is.</summary>
public static class GroupChat
{
    public const string Quiet = "(quiet)";

    /// <summary>A line as someone else heard it: other people's thoughts are theirs alone.</summary>
    public static string Line(GroupLine line, string viewerId)
    {
        switch (line.Kind)
        {
            case GroupLine.Arrived:
                return "[" + line.SpeakerName + " arrives]";
            case GroupLine.Left:
                return "[" + line.SpeakerName + " leaves]";
        }
        bool mine = string.Equals(line.SpeakerId, viewerId, StringComparison.OrdinalIgnoreCase);
        bool user = line.SpeakerId == RelationshipBook.UserId;
        string text = MoodMarkup.Strip(line.Text).Trim();
        if (!mine && !user)
        {
            text = ThoughtMarkup.StripThoughts(text).Trim();
        }
        return line.SpeakerName + (mine ? " (you)" : "") + ": " + text;
    }

    public static string Transcript(IEnumerable<GroupLine> lines, string viewerId) =>
        string.Join("\n", lines.Where(l => l.Kind != GroupLine.Said || MoodMarkup.Strip(l.Text).Trim().Length > 0).Select(l => Line(l, viewerId)));

    /// <summary>
    /// What the companion whose chat it is missed hearing as her own conversation: the others' lines since her
    /// last reply, put in front of the next message she answers.
    /// </summary>
    public static string HostCarry(IEnumerable<GroupLine> lines, string hostId)
    {
        string t = Transcript(lines, hostId);
        return t.Length == 0 ? "" : "[Meanwhile, out loud in the room]\n" + t + "\n[Now]\n";
    }

    /// <summary>The note the companion whose chat it is gets each turn while someone else is here.</summary>
    public static string HostNote(string hostName, string userName, IReadOnlyList<ChatGuest> present, RelationshipBook? book, string hostId)
    {
        if (present.Count == 0)
        {
            return "";
        }
        var sb = new StringBuilder();
        string names = string.Join(" and ", present.Select(g => g.Name));
        sb.Append("[Also here with you and ").Append(userName).Append(": ").Append(names).Append(". Several people are talking now: lines from others are labelled with their names. Write only ").Append(hostName).Append("'s own words and actions; never write lines, thoughts or actions for ").Append(names).Append(".]");
        foreach (ChatGuest g in present)
        {
            if (g.Knows.Trim().Length > 0)
            {
                sb.Append("\n[What everyone knows about ").Append(g.Name).Append(" being here: ").Append(g.Knows.Trim()).Append(']');
            }
            if (g.NarratorNotes.Trim().Length > 0)
            {
                sb.Append("\n[Narrator's notes, kept from ").Append(g.Name).Append(" (").Append(g.Name).Append(" doesn't know this; let it shape the story, don't announce it): ").Append(g.NarratorNotes.Trim()).Append(']');
            }
            if (g.Waiting)
            {
                sb.Append("\n[").Append(g.Name).Append(" has just appeared and hasn't said anything yet.]");
            }
        }
        if (book != null)
        {
            string ties = book.Render(hostId, hostName, present.Select(g => (g.PersonaId, g.Name)));
            if (ties.Length > 0)
            {
                sb.Append("\n[Between you and the others]\n").Append(ties);
            }
        }
        return sb.ToString();
    }

    /// <summary>The guest's private briefing, after the transcript.</summary>
    public static string GuestBrief(ChatGuest guest, string hostName, string userName, string ties, string location)
    {
        var sb = new StringBuilder();
        sb.Append("[You are ").Append(guest.Name).Append(". You're with ").Append(hostName).Append(" and ").Append(userName).Append(" (a real person)");
        if (location.Trim().Length > 0)
        {
            sb.Append(", at ").Append(location.Trim());
        }
        sb.Append(".]");
        if (guest.Knows.Trim().Length > 0)
        {
            sb.Append("\n[What you know about why you're here: ").Append(guest.Knows.Trim()).Append(']');
        }
        if (ties.Length > 0)
        {
            sb.Append("\n[How you feel about the people here]\n").Append(ties);
        }
        return sb.ToString();
    }

    public static string GuestCue(string name, IEnumerable<string> others, bool arriving, bool mayStayQuiet)
    {
        string them = string.Join(", ", others.Where(o => o != name));
        string first = arriving
            ? "[Your turn] You've just arrived. Write what " + name + " says and does on arriving, in character."
            : "[Your turn] Write only what " + name + " says and does next, in character.";
        string rest = " Speak only for yourself; never write lines, thoughts or actions for anyone else" + (them.Length > 0 ? " (" + them + ")" : "") + ". Put what you do in <action>...</action> and private thoughts in <thought>...</thought>. " + ThoughtMarkup.PersonRule(name) + " Don't start with your name.";
        string quiet = mayStayQuiet ? " If " + name + " would naturally stay quiet right now, write only " + Quiet + "." : "";
        return first + rest + quiet;
    }

    private static readonly Regex QuietOnly = new(@"^\W*\(?\s*(quiet|silent|stays quiet|says nothing)\s*\)?\W*$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    /// <summary>She chose to say nothing this time.</summary>
    public static bool IsQuiet(string reply) => QuietOnly.IsMatch(MoodMarkup.Strip(reply ?? "").Trim()) || MoodMarkup.Strip(reply ?? "").Trim().Length == 0;
}
