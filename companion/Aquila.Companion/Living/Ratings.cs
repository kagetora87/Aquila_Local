using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace AquilaLocal.Companion.Living;

/// <summary>Your 👍 or 👎 on one of her replies, with the message it answered.</summary>
public sealed class Rating
{
    public DateTimeOffset At { get; set; }
    public string ChatId { get; set; } = "";
    public string TurnId { get; set; } = "";
    public string User { get; set; } = "";
    public string Reply { get; set; } = "";

    /// <summary>+1 liked, -1 not liked.</summary>
    public int Score { get; set; }
}

/// <summary>
/// Your ratings of her replies (Data\living\&lt;id&gt;\ratings.json). Liked replies become a few examples of her at her
/// best in her prompt; both kinds are kept as the collection any later custom training would learn from.
/// </summary>
public sealed class RatingStore(string livingRoot)
{
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true, PropertyNamingPolicy = JsonNamingPolicy.CamelCase, PropertyNameCaseInsensitive = true };

    /// <summary>How many liked replies she's shown, and how much of each.</summary>
    public const int ExamplesShown = 3;
    public const int ExampleChars = 900;

    private string PathOf(string personaId) => System.IO.Path.Combine(livingRoot, personaId, "ratings.json");

    public List<Rating> All(string personaId)
    {
        string path = PathOf(personaId);
        if (!File.Exists(path))
        {
            return new List<Rating>();
        }
        try
        {
            return JsonSerializer.Deserialize<List<Rating>>(File.ReadAllText(path), Json) ?? new List<Rating>();
        }
        catch (JsonException ex)
        {
            throw new PersonaConfigException("Her ratings file isn't valid (" + path + "): " + ex.Message, ex);
        }
    }

    /// <summary>Sets (score ±1) or clears (0) your rating of one reply.</summary>
    public void Set(string personaId, string chatId, string turnId, string user, string reply, int score, DateTimeOffset at)
    {
        List<Rating> all = All(personaId);
        all.RemoveAll(r => r.TurnId == turnId);
        if (score != 0)
        {
            all.Add(new Rating { At = at, ChatId = chatId, TurnId = turnId, User = user, Reply = reply, Score = Math.Sign(score) });
        }
        string path = PathOf(personaId);
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(path)!);
        string temp = path + ".saving";
        File.WriteAllText(temp, JsonSerializer.Serialize(all, Json));
        File.Move(temp, path, overwrite: true);
    }

    /// <summary>Her most recent liked replies, as a block for her prompt ("" when none).</summary>
    public static string ExamplesBlock(IEnumerable<Rating> ratings, string userName = "they")
    {
        List<Rating> liked = ratings.Where(r => r.Score > 0 && r.Reply.Trim().Length > 0).OrderByDescending(r => r.At).Take(ExamplesShown).ToList();
        if (liked.Count == 0)
        {
            return "";
        }
        var sb = new StringBuilder();
        sb.Append("Replies of yours they especially loved (examples of you at your best: your voice, and the kind of reply that lands with them. Learn from them; never repeat or copy them, and don't mention them):\n");
        foreach (Rating r in liked.OrderBy(r => r.At))
        {
            sb.Append("- They said: \"").Append(Clip(r.User, 240)).Append("\" / You said: \"").Append(Clip(Clean(r.Reply), ExampleChars)).Append("\"\n");
        }
        return sb.ToString().TrimEnd();
    }

    /// <summary>Her reply without the hidden tags (mood, gesture, sound, reaction); actions and thoughts stay, they're part of her style.</summary>
    public static string Clean(string reply)
    {
        string s = Regex.Replace(reply ?? "", "<(mood|gesture|sound|react)[^>]*>.*?</\\1>", "", RegexOptions.Singleline | RegexOptions.IgnoreCase, TimeSpan.FromSeconds(1));
        s = Regex.Replace(s, "<react[^>]*/>", "", RegexOptions.IgnoreCase, TimeSpan.FromSeconds(1));
        return s.Trim();
    }

    private static string Clip(string s, int max)
    {
        s = Regex.Replace(s ?? "", @"\s+", " ").Trim();
        return s.Length > max ? s[..(max - 3)] + "..." : s;
    }
}
