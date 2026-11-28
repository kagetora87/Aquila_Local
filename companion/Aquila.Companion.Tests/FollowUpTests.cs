using AquilaLocal.Companion.Living;
using Xunit;

namespace Aquila.Companion.Tests;

public sealed class FollowUpTests
{
    private static readonly DateTimeOffset Now = new(new DateTime(2026, 11, 28, 10, 0, 0, DateTimeKind.Local));

    [Fact]
    public void Only_messages_about_something_ahead_are_read()
    {
        Assert.True(FollowUps.MayHold("I have a job interview on Tuesday at 2pm"));
        Assert.True(FollowUps.MayHold("heading to the dentist tomorrow, ugh"));
        Assert.False(FollowUps.MayHold("haha that's so funny"));
    }

    [Fact]
    public void A_follow_up_is_kept_with_its_local_time_and_not_twice()
    {
        string answer = "{\"follow_ups\":[{\"about\":\"Ru's job interview at the bank\",\"due\":\"2026-12-01T16:00\",\"ask\":\"how it went\"},{\"about\":\"Ru's job interview at the bank\",\"due\":\"2026-12-01T17:00\",\"ask\":\"\"},{\"about\":\"something past\",\"due\":\"2026-11-27T10:00\",\"ask\":\"\"}]}";
        List<FollowUp> found = FollowUps.Parse(answer, Now, "chat", new List<FollowUp>());
        FollowUp f = Assert.Single(found);
        Assert.Equal(16, f.Due.ToLocalTime().Hour);
        Assert.Empty(FollowUps.Parse(answer, Now, "chat", found));
    }

    [Fact]
    public void A_day_without_a_time_is_asked_about_that_evening()
    {
        List<FollowUp> found = FollowUps.Parse("{\"follow_ups\":[{\"about\":\"Ru's trip home\",\"due\":\"2026-11-30\",\"ask\":\"\"}]}", Now, "chat", new List<FollowUp>());
        Assert.Equal(19, Assert.Single(found).Due.ToLocalTime().Hour);
    }

    [Fact]
    public void Due_ones_are_past_unasked_and_not_stale()
    {
        var all = new List<FollowUp>
        {
            new() { About = "a", Due = Now.AddHours(-2) },
            new() { About = "b", Due = Now.AddHours(2) },
            new() { About = "c", Due = Now.AddDays(-10) },
            new() { About = "d", Due = Now.AddHours(-1), Asked = Now }
        };
        Assert.Equal("a", Assert.Single(FollowUps.Due(all, Now)).About);
        Assert.Contains("a", FollowUps.Reminder(FollowUps.Due(all, Now), Now));
    }

    [Fact]
    public void The_store_keeps_and_marks_them()
    {
        using var dir = new TempDir();
        var store = new FollowUpStore(dir.Path);
        var f = new FollowUp { About = "exam", At = DateTimeOffset.Now, Due = DateTimeOffset.Now.AddHours(-1) };
        store.Add("mae", new[] { f });
        Assert.Single(store.Open("mae", DateTimeOffset.Now));
        store.MarkAsked("mae", new[] { f.Id }, DateTimeOffset.Now);
        Assert.Empty(store.Open("mae", DateTimeOffset.Now));
    }

    [Fact]
    public void Her_own_promise_is_kept_with_a_time_and_comes_due()
    {
        Assert.True(FollowUps.MayHold("ok", "Give me a few minutes and I'll be ready!"));
        string answer = "{\"follow_ups\":[],\"her_promises\":[{\"what\":\"finish getting ready and tell them\",\"due\":\"2026-11-28T10:07\"}]}";
        List<FollowUp> found = FollowUps.Parse(answer, Now, "chat1", Array.Empty<FollowUp>());
        FollowUp p = Assert.Single(found);
        Assert.True(p.Mine);
        Assert.Equal(Now.AddMinutes(7), p.Due);
        Assert.Empty(FollowUps.Parse(answer, Now, "chat1", found));
        Assert.Empty(FollowUps.Due(found, Now.AddMinutes(10)));
        Assert.Empty(FollowUps.MineDue(found, Now.AddMinutes(5)));
        Assert.Single(FollowUps.MineDue(found, Now.AddMinutes(8)));
        Assert.Empty(FollowUps.MineDue(found, Now.AddHours(3)));
        Assert.Contains("around", FollowUps.PromiseReminder(found, Now));
        Assert.Contains("time has come", FollowUps.PromiseReminder(found, Now.AddMinutes(8)));
    }

    [Fact]
    public void A_promise_for_right_now_still_gets_a_moment()
    {
        List<FollowUp> found = FollowUps.Parse("{\"her_promises\":[{\"what\":\"check and get back to them\",\"due\":\"2026-11-28T10:00\"}]}", Now, "c", Array.Empty<FollowUp>());
        Assert.Equal(Now.AddMinutes(2), Assert.Single(found).Due);
    }

    [Fact]
    public void A_promise_missed_while_closed_is_remembered_not_sent()
    {
        var f = new FollowUp { Mine = true, At = Now, Due = Now.AddMinutes(5), About = "finish getting ready", ChatId = "c" };
        DateTimeOffset nextDay = Now.AddDays(1);
        Assert.Empty(FollowUps.MineDue(new[] { f }, nextDay));
        Assert.True(FollowUps.MineMissed(f, nextDay));
        Assert.False(FollowUps.MineMissed(f, Now.AddMinutes(6)));
        Assert.False(FollowUps.MineMissed(f, Now.AddDays(8)));
        Assert.Contains("never got back to them", FollowUps.MissedReminder(new[] { f }, nextDay));
    }
}
