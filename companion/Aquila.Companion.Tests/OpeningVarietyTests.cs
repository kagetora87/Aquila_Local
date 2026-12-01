using AquilaLocal.Companion;
using Xunit;

namespace Aquila.Companion.Tests;

public sealed class OpeningVarietyTests
{
    [Fact]
    public void Repeated_openings_are_named_and_varied_ones_are_left_alone()
    {
        var varied = new List<string> { "Morning! I slept badly.", "Wait, really? Tell me more.", "That sounds lovely, honestly.", "Hmm. I'm not sure about that." };
        Assert.Equal("", OpeningVariety.Cue(varied));

        var habit = new List<string>
        {
            "Oh, you sweet thing, I missed you.",
            "<gesture>smile</gesture>Oh, you sweet thing! That's wonderful.",
            "Well, that was a day.",
            "Oh, you sweet thing… come here.\n<mood strength=\"6\" why=\"x\">happy</mood>",
        };
        string cue = OpeningVariety.Cue(habit);
        Assert.Contains("\"Oh, you sweet…\" (3 times)", cue);
        Assert.DoesNotContain("Well", cue);
    }

    [Fact]
    public void Only_the_last_twenty_count()
    {
        var replies = new List<string> { "Oh my goodness, yes.", "Oh my goodness, no." };
        replies.AddRange(Enumerable.Range(0, 20).Select(i => $"Reply number {i} starts its own way."));
        Assert.Equal("", OpeningVariety.Cue(replies));
    }
}
