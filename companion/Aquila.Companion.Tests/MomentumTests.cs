using AquilaLocal.Companion.Group;
using Xunit;

namespace AquilaLocal.Companion.Tests;

public class MomentumTests
{
    [Theory]
    [InlineData("ruined", "ruin")]
    [InlineData("ruining", "ruin")]
    [InlineData("ruins", "ruin")]
    [InlineData("wrecked", "wreck")]
    [InlineData("wrecks", "wreck")]
    [InlineData("stopping", "stop")]
    [InlineData("kiss", "kiss")]
    public void WordsCountAsOneWhateverTheirEnding(string word, string stem)
    {
        Assert.Equal(stem, Momentum.Stem(word));
    }

    [Fact]
    public void WornWordsAreNamedOnlyWhenTheyKeepComingBack()
    {
        var replies = new List<string>
        {
            "<action>I pull you closer</action> Ruin me, Ru.",
            "I want you to ruin me completely. <thought>I'm already a wreck.</thought>",
            "Look at me, I'm a wreck because of you.",
            "Then ruin me. Please.",
            "You've ruined me for anyone else, you know that?",
            "<action>I laugh</action> Coffee first, then you can wreck me.",
            "Kayla, I'm a total wreck tonight.",
        };
        string cue = Momentum.WornCue(replies, new[] { "Tanya", "Ru" });
        Assert.Contains("\"ruin", cue);
        Assert.Contains("wreck", cue);
        Assert.DoesNotContain("coffee", cue);
        Assert.DoesNotContain("\"want", cue);
        Assert.Equal("", Momentum.WornCue(replies.Take(3).ToList(), new[] { "Tanya", "Ru" }));
    }

    [Fact]
    public void NamesAndEverydayWordsNeverWearOut()
    {
        var replies = Enumerable.Repeat("Kayla, I really love you and I want to hold your hand tonight.", 8).ToList();
        Assert.Equal("", Momentum.WornCue(replies, new[] { "Kayla", "Ru" }));
    }

    [Fact]
    public void TheRuleIsInEveryCompanionsPromptAndTheNarratorSpotsCircling()
    {
        Assert.Contains("Keep the story moving", ContextInjector.SystemPrompt(global::Aquila.Companion.Tests.TestPersona.Config(), new StateBlock()));
        Assert.Contains("circling", MeetupPrompt.NarratorSystem("Kayla", "Tanya"));
        MeetupRead? read = MeetupPrompt.ParseRead("{\"state\":\"talking\",\"circling\":true,\"next\":\"Tanya pulls Kayla to the bedroom\"}", DateTimeOffset.Now);
        Assert.NotNull(read);
        Assert.True(read!.Circling);
        Assert.Equal("Tanya pulls Kayla to the bedroom", read.Next);
        Assert.Contains("Make something happen yourself", Momentum.PushCue(read.Next));
    }

    [Fact]
    public void EverythingTheyWriteGetsTheRuleAndTheirWornWords()
    {
        string plain = Momentum.ForWriting(new List<string>(), new[] { "Kayla" });
        Assert.Contains("\"ruined\"", plain);
        Assert.Contains("move on to what comes next", plain);
        var writing = Enumerable.Repeat("I dreamed I was utterly ruined by the tide.", 5).ToList();
        Assert.Contains("of the last things you wrote", Momentum.ForWriting(writing, new[] { "Kayla" }));
    }
}
