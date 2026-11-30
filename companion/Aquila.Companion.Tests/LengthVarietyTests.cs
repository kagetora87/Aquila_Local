using AquilaLocal.Companion;
using Xunit;

namespace Aquila.Companion.Tests;

public sealed class LengthVarietyTests
{
    private static string Of(int words) => string.Join(' ', Enumerable.Repeat("word", words)) + "<mood strength=\"5\" why=\"x y z\">calm</mood>";

    [Fact]
    public void Same_length_replies_get_a_reminder_and_varied_ones_do_not()
    {
        var same = new[] { Of(100), Of(110), Of(95), Of(105), Of(100) };
        string cue = LengthVariety.Cue(same);
        Assert.Contains("about 100 words", cue);
        Assert.Contains("several paragraphs", cue);
        Assert.Equal("", LengthVariety.Cue(new[] { Of(100), Of(30), Of(250), Of(100), Of(90) }));
        Assert.Equal("", LengthVariety.Cue(same.Take(4).ToList()));
        Assert.Equal("", LengthVariety.Cue(same, ReplyLengths.Shorter));
        Assert.NotEqual("", LengthVariety.Cue(same, ReplyLengths.Longer));
    }

    [Fact]
    public void Tags_are_not_counted_as_words_but_actions_and_thoughts_are()
    {
        Assert.Equal(4, LengthVariety.Words("<action>she smiles</action> hello there<gesture>wave</gesture>"));
    }
}
