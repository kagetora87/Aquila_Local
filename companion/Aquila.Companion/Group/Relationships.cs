using System.Text;
using System.Text.Json;

namespace AquilaLocal.Companion.Group;

/// <summary>
/// How one person feels about another: -10 (can't stand them) to +10 (adores them), and what they are to each
/// other (friend, lover, rival, sister…). It's one-way: she can adore someone who only tolerates her. The
/// "what they are" label is shared by the pair.
/// </summary>
public sealed class Relationship
{
    public string From { get; set; } = "";
    public string To { get; set; } = "";
    public int Score { get; set; }
    public string Label { get; set; } = "";
    public DateTimeOffset Updated { get; set; }
}

/// <summary>Everyone's relationships with each other, in Data\relationships.json. "user" is you.</summary>
public sealed class RelationshipBook
{
    public const string UserId = "user";
    public const int Min = -10;
    public const int Max = 10;

    public string Path { get; }

    public List<Relationship> All { get; private set; } = new();

    public RelationshipBook(string path)
    {
        Path = path;
        Reload();
    }

    public void Reload()
    {
        if (!File.Exists(Path))
        {
            All = new List<Relationship>();
            return;
        }
        try
        {
            All = JsonSerializer.Deserialize<List<Relationship>>(File.ReadAllText(Path)) ?? new List<Relationship>();
        }
        catch (JsonException ex)
        {
            throw new PersonaConfigException("The relationships file (" + Path + ") isn't valid: " + ex.Message, ex);
        }
    }

    public Relationship? Find(string from, string to) =>
        All.FirstOrDefault(r => string.Equals(r.From, from, StringComparison.OrdinalIgnoreCase) && string.Equals(r.To, to, StringComparison.OrdinalIgnoreCase));

    /// <summary>The shared label for the pair, whichever direction it was written on.</summary>
    public string LabelOf(string a, string b)
    {
        string one = Find(a, b)?.Label.Trim() ?? "";
        return one.Length > 0 ? one : Find(b, a)?.Label.Trim() ?? "";
    }

    public int ScoreOf(string from, string to) => Find(from, to)?.Score ?? 0;

    private static readonly System.Text.RegularExpressions.Regex StrangerWords = new(
        @"\b(strangers?|never met|not met|haven'?t met|have not met|don'?t know|doesn'?t know|do not know|does not know|not acquainted|unacquainted)\b",
        System.Text.RegularExpressions.RegexOptions.IgnoreCase);

    /// <summary>Whether a relationship label says the two don't know each other ("strangers", "doesn't know me").</summary>
    public static bool IsStrangerLabel(string? label) => StrangerWords.IsMatch(label ?? "");

    /// <summary>
    /// Whether this companion doesn't know you, as written under Relationships on their card (a label like
    /// "strangers" on either side). Such a companion never reaches out to you and isn't told about you.
    /// </summary>
    public bool StrangerToUser(string personaId) =>
        IsStrangerLabel(Find(personaId, UserId)?.Label) || IsStrangerLabel(Find(UserId, personaId)?.Label);

    public bool Known(string a, string b) => Find(a, b) != null || Find(b, a) != null;

    /// <summary>Sets how <paramref name="from"/> feels about <paramref name="to"/>; the label is written on both directions.</summary>
    public void Set(string from, string to, int score, string label, DateTimeOffset now)
    {
        if (string.Equals(from, to, StringComparison.OrdinalIgnoreCase))
        {
            return;
        }
        score = Math.Clamp(score, Min, Max);
        label = (label ?? "").Trim();
        Relationship r = Find(from, to) ?? Add(from, to);
        r.Score = score;
        r.Label = label;
        r.Updated = now;
        Relationship back = Find(to, from) ?? Add(to, from);
        back.Label = label;
        if (back.Updated == default)
        {
            back.Updated = now;
        }
    }

    /// <summary>They don't know each other any more (both directions go).</summary>
    public void Remove(string a, string b)
    {
        All.RemoveAll(r => (string.Equals(r.From, a, StringComparison.OrdinalIgnoreCase) && string.Equals(r.To, b, StringComparison.OrdinalIgnoreCase))
            || (string.Equals(r.From, b, StringComparison.OrdinalIgnoreCase) && string.Equals(r.To, a, StringComparison.OrdinalIgnoreCase)));
    }

    private Relationship Add(string from, string to)
    {
        var r = new Relationship { From = from, To = to };
        All.Add(r);
        return r;
    }

    public void Save()
    {
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(System.IO.Path.GetFullPath(Path))!);
        string tmp = Path + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(All, new JsonSerializerOptions { WriteIndented = true }));
        File.Move(tmp, Path, overwrite: true);
    }

    /// <summary>A few words for a score, so the model reads a feeling, not a number.</summary>
    public static string Feeling(int score) => Math.Clamp(score, Min, Max) switch
    {
        >= 9 => "adores",
        >= 6 => "is very fond of",
        >= 3 => "likes",
        >= 1 => "is warm toward",
        0 => "feels neutral about",
        >= -2 => "is a little cool toward",
        >= -5 => "dislikes",
        >= -8 => "strongly dislikes",
        _ => "can't stand",
    };

    /// <summary>
    /// What <paramref name="viewerName"/> knows about her ties to the others present: how she feels about each,
    /// what they are to each other, and how they seem to feel about her.
    /// </summary>
    public string Render(string viewerId, string viewerName, IEnumerable<(string Id, string Name)> others)
    {
        var sb = new StringBuilder();
        foreach ((string id, string name) in others)
        {
            if (string.Equals(id, viewerId, StringComparison.OrdinalIgnoreCase) || !Known(viewerId, id))
            {
                continue;
            }
            string label = LabelOf(viewerId, id);
            int mine = ScoreOf(viewerId, id);
            int theirs = ScoreOf(id, viewerId);
            sb.Append("- ").Append(name);
            if (label.Length > 0)
            {
                sb.Append(" (").Append(label).Append(')');
            }
            sb.Append(": ").Append(viewerName).Append(' ').Append(Feeling(mine)).Append(' ').Append(name)
              .Append(" (").Append(mine.ToString("+0;-0;0")).Append("/10)");
            if (Find(id, viewerId) != null)
            {
                sb.Append("; ").Append(name).Append(" seems to ").Append(Verb(Feeling(theirs))).Append(' ').Append(viewerName)
                  .Append(" (").Append(theirs.ToString("+0;-0;0")).Append("/10)");
            }
            sb.Append('\n');
        }
        return sb.ToString().TrimEnd();
    }

    /// <summary>"is very fond of" → "be very fond of", "adores" → "adore", for "seems to …".</summary>
    private static string Verb(string feeling)
    {
        if (feeling.StartsWith("is ", StringComparison.Ordinal))
        {
            return "be " + feeling.Substring(3);
        }
        if (feeling.StartsWith("feels ", StringComparison.Ordinal))
        {
            return "feel " + feeling.Substring(6);
        }
        if (feeling == "can't stand")
        {
            return "be unable to stand";
        }
        return feeling.EndsWith("s", StringComparison.Ordinal) ? feeling.Substring(0, feeling.Length - 1) : feeling;
    }
}
