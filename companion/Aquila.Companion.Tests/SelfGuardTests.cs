using AquilaLocal.Companion.Living;
using AquilaLocal.Companion.Self;
using Xunit;

namespace AquilaLocal.Companion.Tests;

public class SelfGuardTests
{
    [Theory]
    [InlineData("Finished it last night, babe. The ending got me.", "Finished it last night. The ending got me.")]
    [InlineData("Babe, you need to read chapter four.", "You need to read chapter four.")]
    [InlineData("Hey babe, left you a note.", "Hey, left you a note.")]
    [InlineData("Morning, love. Coffee first.", "Morning. Coffee first.")]
    [InlineData("Hope you like it babe.", "Hope you like it.")]
    [InlineData("Here's the poem, my love! Tell me what you think xoxo", "Here's the poem! Tell me what you think")]
    [InlineData("Thought of you 😘 while reading.", "Thought of you while reading.")]
    [InlineData("Thanks sweetheart.", "Thanks.")]
    public void PetNamesKissesAndHeartsComeOut(string written, string expected)
    {
        Assert.Equal(expected, SelfGuard.Scrub(written));
    }

    [Theory]
    [InlineData("I love the way the second act turns.")]
    [InlineData("There's no love lost between those two characters.")]
    [InlineData("The ending was sad, and honestly beautiful.")]
    [InlineData("The kisses in chapter three felt forced.")]
    [InlineData("Dear Ru, this one is about your habit of quitting books early.")]
    public void OrdinaryWritingIsLeftAlone(string written)
    {
        Assert.Equal(written, SelfGuard.Scrub(written));
        Assert.False(SelfGuard.IsRomantic(written));
    }

    [Theory]
    [InlineData("I love you, you know that.")]
    [InlineData("Can't wait to have you in my arms again.")]
    [InlineData("Sending kisses to you tonight.")]
    public void RomanceTowardTheReaderIsCaught(string written)
    {
        Assert.True(SelfGuard.IsRomantic(SelfGuard.Scrub(written)));
    }

    [Fact]
    public void EveryPromptWhereItSpeaksToYouCarriesTheRule()
    {
        Assert.Contains("babe", SelfPrompt.Nature("Ru"));
        Assert.Contains("not Ru's partner", SelfPrompt.Nature("Ru"));
        Assert.Contains("never how you talk to Ru", Playground.SelfWho("Echo", "Ru"));
        Assert.Contains("never how you talk to Ru", Playground.Prompt("Echo", "Ru", self: true));
    }
}
