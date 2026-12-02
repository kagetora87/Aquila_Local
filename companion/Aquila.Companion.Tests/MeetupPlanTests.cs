using AquilaLocal.Companion.Group;
using Xunit;

namespace Aquila.Companion.Tests;

public sealed class MeetupPlanTests
{
    private static readonly DateTimeOffset Now = new DateTimeOffset(2026, 12, 1, 11, 0, 0, TimeSpan.Zero).ToLocalTime();

    [Fact]
    public void When_reads_minutes_clock_times_and_vague_words()
    {
        Assert.Equal(Now.AddMinutes(20), MeetupPlans.When("in 20 minutes", Now));
        Assert.Equal(Now.AddHours(2), MeetupPlans.When("in 2 hours", Now));
        Assert.Equal(Now.AddMinutes(30), MeetupPlans.When("right now", Now));
        DateTimeOffset at = MeetupPlans.When("3:00 PM", Now.Date.AddHours(12) is DateTime d ? new DateTimeOffset(d, Now.Offset) : Now);
        Assert.Equal(15, at.Hour);
    }

    [Fact]
    public void A_plan_comes_due_only_for_companions_who_are_around_and_not_too_late()
    {
        var plan = new MeetupPlan { A = "kayla", B = "tanya", At = Now.AddMinutes(-5) };
        Assert.Same(plan, MeetupPlans.Due(new[] { plan }, new[] { "kayla", "tanya" }, Now));
        Assert.Null(MeetupPlans.Due(new[] { plan }, new[] { "kayla" }, Now));
        Assert.Null(MeetupPlans.Due(new[] { plan }, new[] { "kayla", "tanya" }, Now.AddHours(5)));
        var later = new MeetupPlan { A = "kayla", B = "tanya", At = Now.AddHours(1) };
        Assert.Null(MeetupPlans.Due(new[] { later }, new[] { "kayla", "tanya" }, Now));
    }

    [Fact]
    public void Each_sees_what_they_arranged()
    {
        var plan = new MeetupPlan { A = "kayla", AName = "Kayla", B = "tanya", BName = "Tanya", Place = "Tanya's apartment", At = Now.AddMinutes(30), What = "spend the afternoon together" };
        string line = MeetupPlans.Line(new[] { plan }, "kayla", Now);
        Assert.Contains("meeting Tanya at Tanya's apartment", line);
        Assert.Contains("spend the afternoon together", line);
        Assert.Equal("", MeetupPlans.Line(new[] { plan }, "vicki", Now));
        plan.State = MeetupPlans.Happened;
        Assert.Equal("", MeetupPlans.Line(new[] { plan }, "kayla", Now));
    }

    [Fact]
    public void The_narrator_can_report_an_arranged_meeting()
    {
        MeetupRead? read = MeetupPrompt.ParseRead("{\"state\":\"ended\",\"together\":false,\"how\":\"call\",\"summary\":\"They agree to meet.\",\"meet\":{\"place\":\"Tanya's apartment\",\"when\":\"in 20 minutes\",\"what\":\"to spend the day together\"}}", Now);
        Assert.True(read!.Arranged);
        Assert.Equal("Tanya's apartment", read.MeetPlace);
        MeetupRead? none = MeetupPrompt.ParseRead("{\"state\":\"talking\",\"together\":false,\"how\":\"call\",\"meet\":null}", Now);
        Assert.False(none!.Arranged);
        Assert.Contains("\"meet\"", MeetupPrompt.NarratorSystem("Kayla", "Tanya"));
    }

    [Fact]
    public void Plans_survive_a_save_and_reload()
    {
        string path = Path.Combine(Path.GetTempPath(), "plans-" + Guid.NewGuid().ToString("N"), "meetups.json");
        try
        {
            var book = new MeetupBook(path);
            book.Plans.Add(new MeetupPlan { A = "a", B = "b", Place = "park", At = Now });
            book.Save();
            Assert.Equal("park", new MeetupBook(path).Plans.Single().Place);
        }
        finally
        {
            Directory.Delete(Path.GetDirectoryName(path)!, true);
        }
    }
}
