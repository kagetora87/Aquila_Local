using AquilaLocal.Companion.Pictures;
using Xunit;

namespace Aquila.Companion.Tests;

/// <summary>Two companions under the same picture don't write the same comment, and don't go back and forth forever.</summary>
public class FeedEchoTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 3, 16, 0, 0, TimeSpan.FromHours(-8));

    [Fact]
    public void ACommentThatSaysTheSameThingAgainIsACopy()
    {
        Assert.True(Feed.Echoes("That sunset over the bay is gorgeous, I'm so jealous!", new[] { "Gorgeous sunset over the bay, so jealous of you!" }));
        Assert.False(Feed.Echoes("Wait, is that Mae's jacket you're wearing? 👀", new[] { "Gorgeous sunset over the bay, so jealous of you!" }));
        Assert.False(Feed.Echoes("Love it!", new[] { "Love it!" }));
    }

    [Fact]
    public void BackAndForthWithAnotherCompanionStopsButYouAlwaysGetAnAnswer()
    {
        var post = new FeedPost { By = "tanya", Name = "Tanya", At = Now.AddHours(-2), Tags = { "kayla", Feed.You } };
        for (int i = 0; i < Feed.MaxCommentsPerPost; i++)
        {
            post.Comments.Add(new PhotoComment { By = "kayla", Name = "Kayla", Text = "line " + i, At = Now.AddMinutes(-60 + i * 10) });
            post.Comments.Add(new PhotoComment { By = "tanya", Name = "Tanya", Text = "answer " + i, At = Now.AddMinutes(-55 + i * 10), ReplyTo = post.Comments[^1].Id });
        }
        post.LookedAt["kayla"] = Now.AddMinutes(-40);
        Assert.True(Feed.SaidEnough(post, "kayla"));
        Assert.False(Feed.Calls(post, "kayla"));
        // A comment from you answering hers still calls her back.
        post.Comments.Add(new PhotoComment { By = Feed.You, Name = "Ru", Text = "you two!", At = Now, ReplyTo = post.Comments.Last(c => c.By == "kayla").Id });
        Assert.True(Feed.Calls(post, "kayla"));
    }

    [Fact]
    public void ACopiedCommentIsDroppedButTheEmojiStays()
    {
        var post = new FeedPost { By = "mae", Name = "Mae", At = Now.AddHours(-1) };
        post.Comments.Add(new PhotoComment { By = "tanya", Name = "Tanya", Text = "Gorgeous sunset over the bay, so jealous of you!", At = Now.AddMinutes(-30) });
        var visit = new AlbumVisit(new List<PhotoTake> { new(0, "a sunset", "😍", "That sunset over the bay is gorgeous, I'm so jealous!", "", "") }, "", "", 5, "", 0, "");
        Feed.Apply(new List<FeedPost> { post }, visit, "kayla", "Kayla", Now);
        Assert.Single(post.Comments);
        Assert.Contains(post.Reactions, r => r.By == "kayla" && r.Emoji == "😍");
        Assert.Equal("", visit.Photos[0].Comment);
    }
}
