using AquilaLocal.Companion.Group;
using Xunit;

namespace AquilaLocal.Companion.Tests;

/// <summary>Talks between companions get to the point, have a set length, and keep the user out of scenes he isn't in.</summary>
public class MeetupPointTests
{
    [Fact]
    public void EveryTurnAsksForStraightTalkAndKeepsTheUserOut()
    {
        string cue = MeetupPrompt.Cue("Kayla", "Tanya", MeetupModes.InPerson, opening: false, userName: "Ru");
        Assert.Contains(MeetupPrompt.Straight, cue);
        Assert.Contains("as long as it keeps going somewhere", cue);
        Assert.Contains("Ru isn't here", cue);
        Assert.Contains("no warming up", MeetupPrompt.Cue("Kayla", "Tanya", MeetupModes.InPerson, opening: true));
        Assert.Contains("Ru is NOT here", MeetupPrompt.Brief("Kayla", "Tanya", "Ru", MeetupModes.InPerson, "the bar", "", "", "", "", true));
    }

    [Fact]
    public void AScene_ThatKeepsMoving_KeepsGoing_AndOneThatStalls_RunsOut()
    {
        var m = new Meetup { Mode = MeetupModes.InPerson };
        Assert.Equal(24, MeetupRules.Allowed(m));
        m.Lines = 20;
        Assert.False(MeetupRules.WrapUp(m));
        m.Lines = 21;
        Assert.True(MeetupRules.WrapUp(m));
        // Each time the narrator sees it moving, there are more lines ahead.
        for (int lines = 24; lines <= 120; lines += 4)
        {
            m.Lines = lines;
            MeetupRules.Moving(m);
            Assert.True(MeetupRules.Allowed(m) >= lines + MeetupRules.Runway);
        }
        // Still a safety net.
        m.Lines = 149;
        MeetupRules.Moving(m);
        Assert.Equal(MeetupRules.Ceiling(MeetupModes.InPerson), MeetupRules.Allowed(m));
        Assert.Equal(14, MeetupRules.Allowed(new Meetup { Mode = MeetupModes.Call }));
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
        Assert.Contains("\"moving\"", system);
        Assert.True(MeetupPrompt.ParseRead("{\"state\":\"talking\",\"moving\":true}", DateTimeOffset.Now)!.Moving);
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
