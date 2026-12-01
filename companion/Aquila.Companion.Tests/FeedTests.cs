using AquilaLocal.Companion.Pictures;
using Xunit;

namespace Aquila.Companion.Tests;

public sealed class FeedTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 1, 15, 0, 0, TimeSpan.Zero);

    // Tanya, Mae and Kayla share a reality; Vicki lives in another one. Tanya and Kayla are friends; Mae and Kayla
    // are on good terms; Mae knows of Tanya, but Tanya doesn't know Mae.
    private static bool World(string a, string b) => a != "vicki" && b != "vicki" || a == b;

    private static int Score(string from, string to) => (from, to) switch
    {
        ("tanya", "kayla") or ("kayla", "tanya") => 6,
        ("mae", "kayla") or ("kayla", "mae") => 2,
        ("vicki", "tanya") or ("tanya", "vicki") => 8,
        ("mae", "tanya") => 4,
        _ => 0
    };

    [Fact]
    public void Your_post_is_only_seen_by_who_you_post_it_for()
    {
        var yours = new FeedPost { By = Feed.You, Name = "Ru", At = Now, Tags = { "tanya" } };
        Assert.True(Feed.MaySee(yours, "tanya", Score, World));
        Assert.False(Feed.MaySee(yours, "kayla", Score, World));
        Assert.False(Feed.MaySee(yours, "mae", Score, World));
        Assert.True(Feed.MaySee(yours, Feed.You, Score, World));
    }

    [Fact]
    public void Their_post_with_you_reaches_their_friends_and_nobody_outside_the_circle()
    {
        var hers = new FeedPost { By = "tanya", Name = "Tanya", At = Now, Tags = { Feed.You } };
        Assert.True(Feed.MaySee(hers, "tanya", Score, World));
        Assert.True(Feed.MaySee(hers, "kayla", Score, World));
        Assert.False(Feed.MaySee(hers, "mae", Score, World));
        Assert.False(Feed.MaySee(hers, "vicki", Score, World));
        var maes = new FeedPost { By = "mae", Name = "Mae", At = Now, Tags = { Feed.You } };
        Assert.False(Feed.MaySee(maes, "kayla", Score, World));
        var withKayla = new FeedPost { By = "mae", Name = "Mae", At = Now, Tags = { Feed.You, "kayla" } };
        Assert.True(Feed.MaySee(withKayla, "kayla", Score, World));
        Assert.False(Feed.MaySee(withKayla, "tanya", Score, World));
    }

    [Fact]
    public void Their_own_posts_need_good_terms_both_ways_in_the_same_reality()
    {
        var solo = new FeedPost { By = "tanya", Name = "Tanya", At = Now };
        Assert.False(Feed.MaySee(solo, "mae", Score, World));
        Assert.True(Feed.MaySee(solo, "kayla", Score, World));
        Assert.False(Feed.MaySee(solo, "vicki", Score, World));
        var maes = new FeedPost { By = "mae", Name = "Mae", At = Now };
        Assert.True(Feed.MaySee(maes, "kayla", Score, World));
        Assert.False(Feed.MaySee(maes, "tanya", Score, World));
        var withKayla = new FeedPost { By = "tanya", Name = "Tanya", At = Now, Tags = { "kayla" } };
        Assert.True(Feed.MaySee(withKayla, "kayla", Score, World));
        Assert.False(Feed.MaySee(withKayla, "mae", Score, World));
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
        var maes = new FeedPost { By = "kayla", Name = "Kayla", At = Now.AddHours(-1), Path = "b.png" };
        IReadOnlyList<FeedPost> feed = Feed.Visible(new[] { hers, maes }, "tanya", Score, World);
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
