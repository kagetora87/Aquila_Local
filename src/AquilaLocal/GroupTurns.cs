using System.Collections.Generic;
using System.Linq;
using AquilaLocal.Companion.Group;

namespace AquilaLocal;

/// <summary>Turns of a group chat as lines everyone in the room heard.</summary>
public static class GroupTurns
{
	public static List<GroupLine> Lines(Turn turn, string hostId, string hostName, string userName)
	{
		List<GroupLine> lines = new List<GroupLine>();
		string speakerId = turn.ByGuest ? turn.SpeakerId : hostId;
		string speakerName = turn.ByGuest ? turn.SpeakerName : hostName;
		if (turn.Arrival)
		{
			lines.Add(new GroupLine(speakerId, speakerName, turn.Cue, GroupLine.Arrived));
		}
		if (turn.Departure)
		{
			lines.Add(new GroupLine(speakerId, speakerName, "", GroupLine.Left));
		}
		if (!turn.Unprompted && turn.User.Trim().Length > 0)
		{
			lines.Add(new GroupLine(RelationshipBook.UserId, userName, turn.User));
		}
		if (turn.Status == "complete" && !GroupChat.IsQuiet(turn.Answer))
		{
			lines.Add(new GroupLine(speakerId, speakerName, turn.Answer));
		}
		return lines;
	}

	public static List<GroupLine> Lines(IEnumerable<Turn> turns, string hostId, string hostName, string userName) =>
		turns.SelectMany((Turn t) => Lines(t, hostId, hostName, userName)).ToList();
}
