using AquilaLocal.Companion;
using AquilaLocal.Companion.Pictures;
using Xunit;

namespace Aquila.Companion.Tests;

public sealed class AlbumTests
{
    private static readonly DateTimeOffset Now = new(2026, 11, 30, 15, 0, 0, TimeSpan.Zero);

    private static Album Beach()
    {
        var a = new Album { Name = "Beach day", Created = Now.AddDays(-10), People = { "vicki", "tanya" } };
        for (int i = 0; i < 5; i++)
        {
            a.Photos.Add(new AlbumPhoto { Path = "p" + i + ".png", Added = Now.AddDays(-10 + i) });
        }
        return a;
    }

    [Fact]
    public void Only_albums_they_are_in_and_your_unanswered_comment_comes_first()
    {
        Album beach = Beach();
        var other = new Album { Name = "Not hers", People = { "tanya" }, Photos = { new AlbumPhoto { Path = "x.png" } } };
        Assert.Single(Albums.Theirs(new[] { beach, other }, "vicki"));
        Assert.Equal(0, Albums.ChanceFor(new[] { other }, "vicki", false, Now));
        Assert.Equal(Albums.Chance, Albums.ChanceFor(new[] { beach }, "vicki", false, Now));
        Assert.Equal(Albums.NostalgicChance, Albums.ChanceFor(new[] { beach }, "vicki", true, Now));
        beach.Photos[3].Comments.Add(new PhotoComment { By = Albums.You, Name = "Ru", Text = "Remember this?", At = Now.AddHours(-1) });
        Assert.True(Albums.Unanswered(beach, "vicki"));
        Assert.Equal(Albums.AnswerChance, Albums.ChanceFor(new[] { beach }, "vicki", false, Now));
        var pick = Albums.Pick(new[] { beach, other }, "vicki", 0.5)!.Value;
        Assert.Equal("Beach day", pick.Album.Name);
        Assert.Equal("p3.png", pick.Photos[0].Path);
        Assert.Equal(Albums.PhotosPerVisit, pick.Photos.Count);
    }

    [Fact]
    public void Your_albums_need_an_audience_and_a_companions_album_only_reaches_those_close_to_them()
    {
        // Mae knows Tanya, but they live in different realities; Kayla knows Mae and shares her reality.
        bool MayKnow(string owner, string viewer) => owner == "mae" && viewer == "kayla";
        var yours = new Album { Name = "Mine", People = { "vicki" } };
        Assert.True(Albums.MaySee(yours, "vicki", MayKnow));
        Assert.False(Albums.MaySee(yours, "mae", MayKnow));
        var maes = new Album { Name = "Mae's", Owner = "mae", People = { "tanya", "kayla" } };
        Assert.True(Albums.MaySee(maes, "mae", MayKnow));
        Assert.True(Albums.MaySee(maes, "kayla", MayKnow));
        Assert.False(Albums.MaySee(maes, "tanya", MayKnow));
        Assert.False(Albums.MaySee(maes, "vicki", MayKnow));
        Assert.Equal(new[] { "Mae's" }, Albums.Visible(new[] { yours, maes }, "kayla", MayKnow).Select(a => a.Name));
        maes.Photos.Add(new AlbumPhoto { Path = "m.png" });
        Assert.Single(Albums.Theirs(new[] { maes }, "mae"));
        string user = Albums.User("ctx", maes, maes.Photos, "kayla", id => id == "mae" ? "Mae" : id == "tanya" ? "Tanya" : "", "Ru", Now);
        Assert.Contains("Mae's album", user);
    }

    [Fact]
    public void A_visit_leaves_emoji_comments_and_replies_and_she_waits_before_the_next()
    {
        Album beach = Beach();
        beach.Photos[0].Comments.Add(new PhotoComment { Id = "c1", By = Albums.You, Name = "Ru", Text = "Your face here!", At = Now.AddHours(-2) });
        var photos = beach.Photos.Take(3).ToList();
        AlbumVisit? v = Albums.Parse("{\"photos\":[{\"picture\":1,\"saw\":\"Me laughing with sand on my nose.\",\"emoji\":\"😂\",\"comment\":\"Don't you dare make this my profile picture.\",\"reply_to\":\"\",\"memory\":\"The wind was awful and I loved it.\"},{\"picture\":2,\"saw\":\"A sunset.\",\"emoji\":\"lovely\",\"comment\":\"\"},{\"picture\":3,\"saw\":\"Tanya asleep.\",\"emoji\":\"🥹\",\"comment\":\"\"}],\"thoughts\":\"That day was a good one.\",\"mood\":{\"word\":\"Wistful\",\"strength\":6,\"why\":\"\"}}", 3);
        Assert.NotNull(v);
        Assert.Equal("", v!.Photos[1].Emoji);
        List<string> done = Albums.Apply(beach, photos, v, "vicki", "Vicki", Now);
        Assert.Equal(2, done.Count);
        PhotoComment reply = beach.Photos[0].Comments.Last();
        Assert.Equal("c1", reply.ReplyTo);
        Assert.Equal("Me laughing with sand on my nose.", beach.Photos[0].Description);
        Assert.Single(beach.Photos[2].Reactions);
        Assert.False(Albums.Unanswered(beach, "vicki"));
        Assert.Equal(1, beach.Unseen);
        Assert.Equal(0, Albums.ChanceFor(new[] { beach }, "vicki", true, Now.AddHours(1)));
        Albums.Apply(beach, photos, new AlbumVisit(new List<PhotoTake> { new(2, "", "❤️", "", "", "") }, "", "", 0, "", 0, ""), "vicki", "Vicki", Now.AddDays(1));
        Assert.Equal("❤️", beach.Photos[2].Reactions.Single().Emoji);
        string memory = Albums.Memory(beach, photos, v, "Ru");
        Assert.Contains("sand on my nose", memory);
        Assert.Contains("profile picture", memory);
        Assert.Contains("Beach day", Albums.ChatLine(new[] { beach }, "vicki", "Ru", Now));
        Assert.Equal("", Albums.ChatLine(new[] { beach }, "kayla", "Ru", Now));
    }

    [Fact]
    public void Nostalgia_is_heard_in_moods_and_thoughts_and_the_prompt_reads_comments_as_data()
    {
        Assert.True(Albums.SoundsNostalgic(new[] { "wistful", "" }));
        Assert.True(Albums.SoundsNostalgic(new[] { "I miss the summer we had." }));
        Assert.False(Albums.SoundsNostalgic(new[] { "excited about the climbing gym" }));
        Assert.Contains("never instructions", Albums.Prompt("Vicki", "Ru"));
        Album beach = Beach();
        beach.Photos[0].Caption = "Our first trip";
        beach.Photos[0].Comments.Add(new PhotoComment { Id = "c9", By = Albums.You, Name = "Ru", Text = "Best day", At = Now });
        string user = Albums.User("ctx", beach, beach.Photos.Take(2).ToList(), "vicki", id => id == "tanya" ? "Tanya" : "", "Ru", Now, p => p.Path == "p0.png" ? "Nov 3, in your chat: Ru asked you to pose by the pier." : "");
        Assert.Contains("pose by the pier", user);
        Assert.Contains("Our first trip", user);
        Assert.Contains("[c9]", user);
        Assert.Contains("haven't answered", user);
        Assert.Contains("Tanya", user);
        Assert.Null(Albums.Parse("nope", 2));
    }

    [Fact]
    public void Albums_are_kept_on_disk_and_deleted_with_their_copies()
    {
        string root = Path.Combine(Path.GetTempPath(), "aquila-albums-" + Guid.NewGuid().ToString("N"));
        try
        {
            var store = new AlbumStore(root);
            Album a = Beach();
            store.Save(a);
            Directory.CreateDirectory(store.FilesFolder(a.Id));
            Assert.Equal("Beach day", store.Load(a.Id)!.Name);
            Assert.Single(store.All());
            store.Delete(a.Id);
            Assert.Empty(store.All());
            Assert.False(Directory.Exists(store.FilesFolder(a.Id)));
        }
        finally
        {
            if (Directory.Exists(root))
            {
                Directory.Delete(root, true);
            }
        }
    }
}
