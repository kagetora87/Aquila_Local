using AquilaLocal.Companion.Group;
using Xunit;

namespace AquilaLocal.Companion.Tests;

public class GroupChatTests
{
    [Fact]
    public void Relationships_are_one_way_with_a_shared_label()
    {
        string path = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N") + ".json");
        var book = new RelationshipBook(path);
        book.Set("kayla", "vicki", 7, "best friend", DateTimeOffset.Now);
        book.Set("vicki", "kayla", -3, "best friend", DateTimeOffset.Now);
        book.Save();
        var again = new RelationshipBook(path);
        Assert.Equal(7, again.ScoreOf("kayla", "vicki"));
        Assert.Equal(-3, again.ScoreOf("vicki", "kayla"));
        Assert.Equal("best friend", again.LabelOf("vicki", "kayla"));
        string ties = again.Render("kayla", "Kayla", new[] { ("vicki", "Vicki"), ("user", "Ru") });
        Assert.Contains("Vicki (best friend): Kayla is very fond of Vicki (+7/10)", ties);
        Assert.Contains("Vicki seems to dislike Kayla (-3/10)", ties);
        Assert.DoesNotContain("Ru", ties);
        File.Delete(path);
    }

    [Fact]
    public void Scores_are_clamped()
    {
        var book = new RelationshipBook(Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N") + ".json"));
        book.Set("a", "b", 40, "", DateTimeOffset.Now);
        Assert.Equal(10, book.ScoreOf("a", "b"));
        Assert.Equal("adores", RelationshipBook.Feeling(10));
        Assert.Equal("can't stand", RelationshipBook.Feeling(-10));
    }

    [Fact]
    public void Others_thoughts_are_hidden_but_your_own_and_the_users_are_kept()
    {
        var lines = new[]
        {
            new GroupLine("user", "Ru", "Hi <thought>nervous</thought>"),
            new GroupLine("vicki", "Vicki", "Hey <thought>secret</thought><mood strength=\"5\" why=\"x\">calm</mood>"),
            new GroupLine("kayla", "Kayla", "", GroupLine.Arrived),
        };
        string t = GroupChat.Transcript(lines, "kayla");
        Assert.Contains("nervous", t);
        Assert.DoesNotContain("secret", t);
        Assert.DoesNotContain("mood", t);
        Assert.Contains("[Kayla joins the conversation]", t);
    }

    [Fact]
    public void Narrator_notes_reach_only_the_host()
    {
        var guest = new ChatGuest { PersonaId = "kayla", Name = "Kayla", Knows = "invited for movie night", NarratorNotes = "her ex is outside" };
        string host = GroupChat.HostNote("Vicki", "Ru", new[] { guest }, null, "vicki");
        Assert.Contains("her ex is outside", host);
        Assert.Contains("movie night", host);
        string brief = GroupChat.GuestBrief(guest, "Vicki", "Ru", "", "");
        Assert.DoesNotContain("her ex", brief);
        Assert.Contains("movie night", brief);
    }

    [Theory]
    [InlineData("(quiet)", true)]
    [InlineData("  (Quiet) ", true)]
    [InlineData("<mood strength=\"3\" why=\"x\">calm</mood>", true)]
    [InlineData("Quiet down, you two!", false)]
    public void Quiet_is_detected(string reply, bool quiet) => Assert.Equal(quiet, GroupChat.IsQuiet(reply));
}

public class GroupPictureTests
{
    [Fact]
    public void Other_people_are_counted_and_described_separately()
    {
        var request = new AquilaLocal.Companion.Pictures.PictureRequest("the three of them on the couch", true, "scene");
        string user = AquilaLocal.Companion.Pictures.PicturePrompt.WriterUser(request, "", "Vicki", "red hair", false, "", Genders.Female, ("Ru", "tall man"),
            new[] { ("Kayla", Genders.Female, "black bob, green eyes"), ("Mia", Genders.Female, "blonde"), ("Zoe", Genders.Female, "too many") });
        Assert.Contains("Kayla (a woman): black bob, green eyes", user);
        Assert.Contains("Mia", user);
        Assert.DoesNotContain("Zoe", user);
        Assert.Contains("3 women", user);
        Assert.Contains("left to right", user);
    }
}

public class PresenceTests
{
    [Fact]
    public void A_guest_on_the_phone_is_told_so_and_the_host_too()
    {
        var guest = new ChatGuest { PersonaId = "kayla", Name = "Kayla", Presence = Presences.Phone };
        Assert.Contains("phone call", GroupChat.GuestBrief(guest, "Vicki", "Ru", "", "the flat"));
        Assert.Contains("on the phone", GroupChat.HostNote("Vicki", "Ru", new[] { guest }, null, "vicki"));
        Assert.Equal("[Kayla is on the phone now]", GroupChat.Line(new GroupLine("kayla", "Kayla", Presences.Phone, GroupLine.Arrived), "vicki"));
        Assert.False(Presences.InTheRoom(Presences.Phone));
        Assert.True(Presences.InTheRoom(Presences.Story));
    }
}
