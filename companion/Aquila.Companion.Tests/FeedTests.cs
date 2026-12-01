using AquilaLocal.Companion.Pictures;
using Xunit;

namespace Aquila.Companion.Tests;

public sealed class FeedTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 1, 15, 0, 0, TimeSpan.Zero);

    // Tanya, Mae and Kayla all know each other and share a reality; Vicki lives in another one.
    private static bool World(string a, string b) => a != "vicki" && b != "vicki" || a == b;

    private static bool Know(string owner, string viewer) => owner != viewer && World(owner, viewer);

    [Fact]
    public void A_post_with_you_in_it_is_only_seen_by_the_poster_and_the_people_in_it()
    {
        var yours = new FeedPost { By = Feed.You, Name = "Ru", At = Now, Tags = { "tanya" } };
        Assert.True(Feed.MaySee(yours, "tanya", Know, World));
        Assert.False(Feed.MaySee(yours, "mae", Know, World));
        Assert.True(Feed.MaySee(yours, Feed.You, Know, World));

        var hers = new FeedPost { By = "tanya", Name = "Tanya", At = Now, Tags = { Feed.You } };
        Assert.True(Feed.MaySee(hers, "tanya", Know, World));
        Assert.False(Feed.MaySee(hers, "mae", Know, World));
        Assert.False(Feed.MaySee(hers, "kayla", Know, World));
    }

    [Fact]
    public void Their_own_posts_reach_friends_in_their_reality_only()
    {
        var solo = new FeedPost { By = "tanya", Name = "Tanya", At = Now };
        Assert.True(Feed.MaySee(solo, "mae", Know, World));
        Assert.False(Feed.MaySee(solo, "vicki", Know, World));
        var withKayla = new FeedPost { By = "tanya", Name = "Tanya", At = Now, Tags = { "kayla" } };
        Assert.True(Feed.MaySee(withKayla, "kayla", Know, World));
        Assert.True(Feed.MaySee(withKayla, "mae", Know, World));
    }

    [Fact]
    public void What_you_say_under_someone_elses_post_is_between_you_and_them()
    {
        var solo = new FeedPost { By = "tanya", Name = "Tanya", At = Now.AddHours(-3) };
        solo.Comments.Add(new PhotoComment { Id = "c1", By = Feed.You, Name = "Ru", Text = "Gorgeous", At = Now.AddHours(-2) });
        solo.Comments.Add(new PhotoComment { Id = "c2", By = "tanya", Name = "Tanya", Text = "For you", At = Now.AddHours(-1), ReplyTo = "c1" });
        solo.Comments.Add(new PhotoComment { Id = "c3", By = "kayla", Name = "Kayla", Text = "Cute!", At = Now.AddMinutes(-30) });
        solo.Reactions.Add(new PhotoReaction { By = Feed.You, Name = "Ru", Emoji = "😍", At = Now });
        Assert.Equal(new[] { "c3" }, Feed.CommentsFor(solo, "mae").Select(c => c.Id));
        Assert.Empty(Feed.ReactionsFor(solo, "mae"));
        Assert.Equal(3, Feed.CommentsFor(solo, "tanya").Count);
        string user = Feed.User("ctx", new[] { solo }, "mae", id => id == "tanya" ? "Tanya" : id == "kayla" ? "Kayla" : "", "Ru", Now);
        Assert.DoesNotContain("Gorgeous", user);
        Assert.DoesNotContain("For you", user);
        Assert.Contains("Cute!", user);
    }

    [Fact]
    public void Comments_on_their_post_bring_them_back_and_their_answer_replies()
    {
        var hers = new FeedPost { By = "tanya", Name = "Tanya", At = Now.AddHours(-5), Path = "a.png" };
        hers.LookedAt["tanya"] = Now.AddHours(-5);
        var maes = new FeedPost { By = "mae", Name = "Mae", At = Now.AddHours(-1), Path = "b.png" };
        IReadOnlyList<FeedPost> feed = Feed.Visible(new[] { hers, maes }, "tanya", Know, World);
        Assert.Equal(Feed.Chance, Feed.ChanceFor(feed, "tanya", Now));
        hers.Comments.Add(new PhotoComment { Id = "k1", By = "kayla", Name = "Kayla", Text = "Where is this?", At = Now.AddHours(-2) });
        Assert.True(Feed.Calls(hers, "tanya"));
        Assert.Equal(Feed.AnswerChance, Feed.ChanceFor(feed, "tanya", Now));
        List<FeedPost> pick = Feed.Pick(feed, "tanya", Now);
        Assert.Same(hers, pick[0]);
        var visit = new AlbumVisit(new List<PhotoTake> { new(0, "A lake", "", "The old lake road!", "", "") , new(1, "Mae at a cafe", "😂", "", "", "") }, "Nice to see everyone.", "", 0, "", 0, "");
        List<string> done = Feed.Apply(pick, visit, "tanya", "Tanya", Now);
        Assert.Equal(2, done.Count);
        Assert.Equal("k1", hers.Comments.Last().ReplyTo);
        Assert.Empty(hers.Reactions);
        Assert.Single(maes.Reactions);
        Assert.False(Feed.Calls(hers, "tanya"));
        Assert.Equal(0, Feed.ChanceFor(feed, "tanya", Now));
    }

    [Fact]
    public void Tags_come_from_names_in_who_they_were_with()
    {
        var people = new[] { ("tanya", "Tanya"), ("mae", "Mae"), ("kayla", "Kayla") };
        Assert.Equal(new[] { "mae" }, Feed.TagsIn("Mae and a coworker", people, "tanya"));
        Assert.Empty(Feed.TagsIn("Maeve from the shop", people, "tanya"));
        Assert.Empty(Feed.TagsIn("", people, "tanya"));
    }
}
