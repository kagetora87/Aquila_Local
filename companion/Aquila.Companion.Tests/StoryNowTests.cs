using AquilaLocal.Companion.Living;
using Xunit;

namespace Aquila.Companion.Tests;

public sealed class StoryNowTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 1, 19, 30, 0, TimeSpan.FromHours(-8));

    [Fact]
    public void The_block_sorts_moments_keeps_the_newest_and_says_it_wins()
    {
        var moments = new List<StoryMoment>
        {
            new(Now.AddMinutes(-15), "with Ru and Kayla", "Ru: I'm not coming home tonight."),
            new(Now.AddHours(-3), "on her own", "(reading) I read some of the poems."),
            new(Now.AddMinutes(-14), "with Ru and Kayla", "Tanya: Okay, stay safe."),
        };
        string block = StoryNow.Block("Tanya", moments, new[] { "Tue 7:16 PM (14 min ago): Ru isn't coming home tonight." }, "at home", "Right now Ru is at work.", "", Now);
        Assert.Contains("this wins", block);
        Assert.True(block.IndexOf("I read some of the poems", StringComparison.Ordinal) < block.IndexOf("not coming home tonight.", StringComparison.Ordinal));
        Assert.Contains("15 min ago", block);
        Assert.Contains("Ru isn't coming home tonight", block);
        Assert.Contains("Where Tanya is now: at home", block);
        Assert.Equal("", StoryNow.Block("Tanya", new List<StoryMoment>(), Array.Empty<string>(), "", "", "", Now));
        string many = StoryNow.Block("Tanya", Enumerable.Range(0, 30).Select(i => new StoryMoment(Now.AddMinutes(-i), "", "moment " + i)), Array.Empty<string>(), "", "", "", Now);
        Assert.Contains("moment 0", many);
        Assert.DoesNotContain("moment 29", many);
    }

    [Fact]
    public void Attaching_puts_the_story_after_the_task_once()
    {
        string block = StoryNow.Block("Tanya", new[] { new StoryMoment(Now, "with Ru", "Ru: bye") }, Array.Empty<string>(), "", "", "", Now);
        string once = StoryNow.Attach("Do the task.\nReturn the JSON now.", block);
        Assert.StartsWith("Do the task.", once);
        Assert.EndsWith("do what was asked above.", once);
        Assert.Equal(once, StoryNow.Attach(once, block));
        Assert.Equal("Task", StoryNow.Attach("Task", ""));
    }

    [Fact]
    public void Endings_stick_until_a_later_scene_replaces_them_and_each_chat_is_read_once()
    {
        using var dir = new TempDir();
        var endings = new Endings(dir.File("standing.json"));
        DateTimeOffset last = Now.AddMinutes(-10);
        Assert.True(endings.Due("chat1", last, Now));
        Assert.False(endings.Due("chat1", Now.AddMinutes(-2), Now));
        EndingRead? read = Endings.Parse("{\"standing\":[\"Ru isn't coming home tonight.\",\"x\"],\"replaces\":[]}");
        Assert.Single(read!.Standing);
        endings.Apply(read, "chat1", new[] { "tanya", "kayla" }, last, Now);
        endings.Save();
        Assert.False(endings.Due("chat1", last, Now));
        var again = new Endings(dir.File("standing.json"));
        StandingNote note = Assert.Single(again.StandingFor("kayla", Now));
        Assert.Empty(again.StandingFor("vicki", Now));
        Assert.Contains("isn't coming home", Endings.Lines(again.StandingFor("tanya", Now), Now)[0]);
        again.Apply(new EndingRead(new[] { "Ru came home after all." }, new[] { note.Id }), "chat2", new[] { "tanya" }, Now, Now);
        Assert.Equal("Ru came home after all.", Assert.Single(again.StandingFor("tanya", Now)).Text);
        Assert.Empty(again.StandingFor("tanya", Now.AddDays(4)));
        Assert.Contains("isn't coming home tonight", Endings.Prompt("Ru"));
    }

    [Fact]
    public void Endings_she_wasnt_there_for_are_left_out()
    {
        using var dir = new TempDir();
        var endings = new Endings(dir.File("standing.json"));
        endings.Apply(new EndingRead(new[] { "Ru and Tanya stayed in bed all evening." }, Array.Empty<string>()), "tanyaChat", new[] { "tanya", "kayla" }, Now, Now);
        Assert.Single(endings.StandingFor("kayla", Now));
        Assert.Empty(endings.StandingFor("kayla", Now, n => n.ChatId != "tanyaChat"));
        Assert.Single(endings.StandingFor("tanya", Now, n => true));
    }
}
