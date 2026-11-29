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

    /// <summary>How they're here: see <see cref="Presences"/> ("" = the story decides).</summary>
    public string Presence { get; set; } = "";
}

/// <summary>How a guest takes part: in the room, on the phone, on a video call, texting, or as the story says.</summary>
public static class Presences
{
    public const string Story = "";
    public const string Room = "room";
    public const string Phone = "phone";
    public const string Video = "video";
    public const string Text = "text";

    public static readonly (string Key, string Label)[] All =
    {
        (Story, "Work it out from the story"),
        (Room, "In person, in the same place"),
        (Phone, "On a phone call"),
        (Video, "On a video call"),
        (Text, "Texting"),
    };

    public static string Normalize(string? key) => All.Any(a => a.Key == key) ? key! : Story;

    /// <summary>Whether they can be drawn in a picture of the room.</summary>
    public static bool InTheRoom(string? key) => Normalize(key) is Room or Story;

    /// <summary>"[Kayla calls]", "[Kayla starts texting]"…</summary>
    public static string Arrival(string name, string? key) => Normalize(key) switch
    {
        Room => "[" + name + " arrives]",
        Phone => "[" + name + " is on the phone now]",
        Video => "[" + name + " joins on a video call]",
        Text => "[" + name + " starts texting]",
        _ => "[" + name + " joins the conversation]",
    };

    public static string Short(string? key) => Normalize(key) switch
    {
        Room => "in person",
        Phone => "on the phone",
        Video => "on a video call",
        Text => "by text",
        _ => "",
    };

    public static string ForGuest(string? key) => Normalize(key) switch
    {
        Room => "[How you're here: in person, in the same place as them.]",
        Phone => "[How you're here: on a phone call. You can only hear them and talk; you can't see them, touch anyone or be seen. Any action is only what you do on your end, wherever you are.]",
        Video => "[How you're here: on a video call. You see and hear each other on a screen, but you're not in the same place; you can't touch anyone.]",
        Text => "[How you're here: texting. Everything you say is a text message you type, so write it like texts. You can't hear or see them; any action is only what you do on your end, wherever you are.]",
        _ => "[How you're here: work it out from what you know and what's been said (the same room, a phone call, texting, a video call…). Don't assume you've walked in unless that's what happened; if it's unclear, a phone call or texting is more likely than turning up unannounced.]",
    };

    public static string ForHost(string name, string? key) => Normalize(key) switch
    {
        Room => "[" + name + " is here in person.]",
        Phone => "[" + name + " isn't in the room: they're on the phone. You hear their voice; they can't see you or anything around you.]",
        Video => "[" + name + " is on a video call: you see each other on a screen but aren't in the same place.]",
        Text => "[" + name + " isn't here: they're texting. Their lines are text messages you read on a phone; they can't hear or see you.]",
        _ => "[Go by the story for how " + name + " is present (in person, on the phone, texting…). Don't treat " + name + " as being in the room unless that's what happened.]",
    };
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
                return Presences.Arrival(line.SpeakerName, line.Text);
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
        sb.Append("[Also with you and ").Append(userName).Append(": ").Append(names).Append(". Several people are talking now: lines from others are labelled with their names. Write only ").Append(hostName).Append("'s own words and actions; never write lines, thoughts or actions for ").Append(names).Append(".]");
        foreach (ChatGuest g in present)
        {
            sb.Append('\n').Append(Presences.ForHost(g.Name, g.Presence));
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
        sb.Append("[You are ").Append(guest.Name).Append(". You're in a conversation with ").Append(hostName).Append(" and ").Append(userName).Append(" (a real person)");
        if (location.Trim().Length > 0)
        {
            sb.Append(Presences.Normalize(guest.Presence) == Presences.Room ? ", at " : "; they are at ").Append(location.Trim());
        }
        sb.Append(".]\n").Append(Presences.ForGuest(guest.Presence));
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
            ? "[Your turn] You've just joined the conversation, in the way described above. Write what " + name + " says and does now, in character."
            : "[Your turn] Write only what " + name + " says and does next, in character.";
        string rest = " Speak only for yourself; never write lines, thoughts or actions for anyone else" + (them.Length > 0 ? " (" + them + ")" : "") + ". Put what you do in <action>...</action> and private thoughts in <thought>...</thought>. " + ThoughtMarkup.PersonRule(name) + " Don't start with your name.";
        string quiet = mayStayQuiet ? " If " + name + " would naturally stay quiet right now, write only " + Quiet + "." : "";
        return first + rest + quiet;
    }

    private static readonly Regex QuietOnly = new(@"^\W*\(?\s*(quiet|silent|stays quiet|says nothing)\s*\)?\W*$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    /// <summary>She chose to say nothing this time.</summary>
    public static bool IsQuiet(string reply) => QuietOnly.IsMatch(MoodMarkup.Strip(reply ?? "").Trim()) || MoodMarkup.Strip(reply ?? "").Trim().Length == 0;
}
