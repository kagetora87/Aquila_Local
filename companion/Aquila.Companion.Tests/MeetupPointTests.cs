using AquilaLocal.Companion.Group;
using Xunit;

namespace AquilaLocal.Companion.Tests;

/// <summary>Talks between companions get to the point, have a set length, and keep the user out of scenes he isn't in.</summary>
public class MeetupPointTests
{
    [Fact]
    public void EveryTurnAsksForStraightTalkAndKeepsTheUserOut()
    {
        string cue = MeetupPrompt.Cue("Kayla", "Tanya", MeetupModes.InPerson, opening: false, linesSoFar: 2, userName: "Ru");
        Assert.Contains(MeetupPrompt.Straight, cue);
        Assert.Contains("Ru isn't here", cue);
        Assert.Contains("no warming up", MeetupPrompt.Cue("Kayla", "Tanya", MeetupModes.InPerson, opening: true));
        Assert.Contains("Ru is NOT here", MeetupPrompt.Brief("Kayla", "Tanya", "Ru", MeetupModes.InPerson, "the bar", "", "", "", "", true));
    }

    [Fact]
    public void PastHalfwayTheyMakeItHappen()
    {
        Assert.DoesNotContain("past halfway", MeetupPrompt.Cue("Kayla", "Tanya", MeetupModes.InPerson, false, 4, "Ru"));
        Assert.Contains("past halfway", MeetupPrompt.Cue("Kayla", "Tanya", MeetupModes.InPerson, false, MeetupRules.MaxLines(MeetupModes.InPerson) / 2, "Ru"));
    }

    [Fact]
    public void TalksHaveASetLengthWithWrapUpAtTheEnd()
    {
        Assert.Equal(28, MeetupRules.MaxLines(MeetupModes.InPerson));
        Assert.Equal(16, MeetupRules.MaxLines(MeetupModes.Call));
        Assert.Equal(16, MeetupRules.MaxLines(MeetupModes.Text));
        Assert.False(MeetupRules.WrapUp(MeetupModes.Call, 12));
        Assert.True(MeetupRules.WrapUp(MeetupModes.Call, 13));
        Assert.True(MeetupRules.LinesPerTogetherSitting < MeetupRules.MaxLines(MeetupModes.InPerson));
    }

    [Fact]
    public void PushesGetFirmerWhenTheyKeepCircling()
    {
        Assert.Equal(Momentum.PushCue("they kiss"), MeetupPrompt.Push("they kiss", 1));
        string firm = MeetupPrompt.Push("they kiss", 2);
        Assert.Contains("Still going in circles", firm);
        Assert.Contains("they kiss", firm);
        Assert.Equal(3, MeetupRules.CirclesToEnd);
    }

    [Fact]
    public void TheNarratorSpotsHintingAndTheUserWrittenIn()
    {
        string system = MeetupPrompt.NarratorSystem("Kayla", "Tanya", "Ru");
        Assert.Contains("hinting", system);
        Assert.Contains("user_here", system);
        Assert.Contains("Ru is NOT with them", system);
        MeetupRead? read = MeetupPrompt.ParseRead("{\"state\":\"talking\",\"user_here\":true}", DateTimeOffset.Now);
        Assert.True(read!.UserHere);
        Assert.False(MeetupPrompt.ParseRead("{\"state\":\"talking\"}", DateTimeOffset.Now)!.UserHere);
        Assert.Contains("Ru isn't", MeetupPrompt.NotHere("Ru"));
    }

    [Fact]
    public void ABotchedMoodTagIsReadAndHiddenSoItsReadingDoesntLeakIntoTheStory()
    {
        string reply = "Come here. <mood strength=\"10\" why=\"The arrival of Ru\" about=\"wanting\" reading=\"Ru is stunned\"></devoted</mood>";
        Assert.Equal("Come here.", Living.MoodMarkup.Strip(reply).Trim());
        Assert.Equal("devoted", Living.MoodMarkup.Read(reply, DateTimeOffset.Now)!.Word);
        Assert.Equal("Fine.", Living.MoodMarkup.Strip("Fine. <mood why=\"x\">").Trim());
        Assert.Equal("Hi <b>there</b>", Living.MoodMarkup.Strip("Hi <b>there</b>"));
    }

    [Fact]
    public void HerChatPromptIsRelabelledWhenSheTalksWithAnotherCompanion()
    {
        string chat = ContextInjector.SystemPrompt(global::Aquila.Companion.Tests.TestPersona.Config(), new StateBlock(), aboutUser: "I like boats.");
        Assert.Contains(ContextInjector.AboutUserHeading, chat);
        string talk = ContextInjector.ForTalkWithOther(chat, "Ru", "Tanya");
        Assert.DoesNotContain(ContextInjector.AboutUserHeading, talk);
        Assert.Contains("About Ru (who is NOT in this scene)", talk);
        Assert.Contains("I like boats.", talk);
        Assert.Contains("Right now you're talking with Tanya, not with Ru.", talk);
    }
}
