using AquilaLocal.Companion.Living;
using Xunit;

namespace Aquila.Companion.Tests;

public sealed class ProjectTests
{
    private static readonly DateTimeOffset Now = new(2026, 11, 28, 15, 0, 0, TimeSpan.Zero);

    [Fact]
    public void A_new_project_needs_a_title_and_a_first_step()
    {
        ProjectIdea? idea = Projects.ParseStart("{\"title\":\"Learning Clair de Lune\",\"why\":\"Mum played it\",\"first_step\":\"I found the sheet music and played the first four bars.\"}");
        Assert.Equal("Learning Clair de Lune", idea!.Title);
        Assert.Null(Projects.ParseStart("{\"title\":\"\",\"why\":\"\",\"first_step\":\"\"}"));
    }

    [Fact]
    public void A_session_reads_its_step_and_flags()
    {
        ProjectSession? s = Projects.ParseWork("{\"step\":\"I got through the middle section without stopping.\",\"mood\":\"proud\",\"finished\":false,\"give_up\":false,\"urge\":0.8,\"message_idea\":\"tell them I nailed it\"}");
        Assert.Equal(0.8, s!.Urge);
        Assert.False(s.Finished);
        Assert.Null(Projects.ParseWork("not json"));
    }

    [Fact]
    public void A_session_can_ask_to_look_something_up_only_when_lookups_are_on()
    {
        ProjectSession? s = Projects.ParseWork("{\"step\":\"I want to try the left-hand part next.\",\"look_up\":\"clair de lune left hand\"}");
        Assert.Equal("clair de lune left hand", s!.LookUp);
        Assert.Contains("a short public search", Projects.WorkPrompt("Mia", canLookUp: true));
        Assert.Contains("look_up: always empty", Projects.WorkPrompt("Mia"));
        var p = new Project { Title = "Song", Started = Now };
        Assert.Contains("chords: C G Am F", Projects.WorkAfterLookUpUser("sheet", p, Now, "song chords", "chords: C G Am F"));
    }

    [Fact]
    public void Work_comes_at_most_once_a_day_and_shows_in_chat()
    {
        var p = new Project { Title = "Garden plan", Started = Now.AddDays(-3), Steps = { new ProjectStep(Now.AddHours(-3), "Sketched where the tomatoes go.") } };
        Assert.False(Projects.WorkDue(new[] { p }, Now));
        Assert.True(Projects.WorkDue(new[] { p }, Now.AddDays(1)));
        Assert.True(Projects.WorkDue(Array.Empty<Project>(), Now));
        string line = Projects.ChatLine(new[] { p }, Now);
        Assert.Contains("Garden plan", line);
        Assert.Contains("tomatoes", line);
        Assert.Equal("", Projects.ChatLine(Array.Empty<Project>(), Now));
    }
}
