using AquilaLocal.Companion.Group;
using Xunit;

namespace AquilaLocal.Companion.Tests;

public class MeetupTests
{
    private static readonly DateTimeOffset Noon = new(2026, 11, 29, 12, 0, 0, TimeSpan.FromHours(-8));

    [Fact]
    public void Drift_is_one_point_a_day_unless_extreme()
    {
        Assert.Equal(6, MeetupRules.Clamp(5, 3, extreme: false, changedToday: 0));
        Assert.Equal(5, MeetupRules.Clamp(5, 1, extreme: false, changedToday: 1));
        Assert.Equal(4, MeetupRules.Clamp(5, -1, extreme: false, changedToday: 0));
        Assert.Equal(7, MeetupRules.Clamp(5, 3, extreme: true, changedToday: 1));
        Assert.Equal(10, MeetupRules.Clamp(10, 1, extreme: false, changedToday: 0));
    }

    [Fact]
    public void Only_companions_who_know_each_other_pair_up()
    {
        string path = Path.Combine(Path.GetTempPath(), "rel-" + Guid.NewGuid().ToString("N") + ".json");
        var book = new RelationshipBook(path);
        book.Set("kayla", "tanya", 6, "best friends", Noon);
        List<(string A, string B)> pairs = MeetupRules.Pairs(new[] { "kayla", "tanya", "mae" }, book);
        Assert.Single(pairs);
        Assert.Equal(("kayla", "tanya"), pairs[0]);
    }

    [Fact]
    public void A_pair_waits_after_talking_and_has_a_daily_limit()
    {
        var book = new MeetupBook(Path.Combine(Path.GetTempPath(), "mb-" + Guid.NewGuid().ToString("N") + ".json"));
        book.All.Add(new Meetup { Id = "1", A = "kayla", B = "tanya", StartedAt = Noon, LastAt = Noon, Ended = true });
        Assert.NotNull(MeetupRules.WhyNot("tanya", "kayla", book, Noon.AddHours(1)));
        Assert.Null(MeetupRules.WhyNot("tanya", "kayla", book, Noon.AddHours(3.5)));
        book.All.Add(new Meetup { Id = "2", A = "kayla", B = "mae", StartedAt = Noon, LastAt = Noon, Ended = true });
        book.All.Add(new Meetup { Id = "3", A = "kayla", B = "zoe", StartedAt = Noon, LastAt = Noon, Ended = true });
        Assert.Equal("they've talked enough today", MeetupRules.WhyNot("tanya", "kayla", book, Noon.AddHours(3.5)));
    }

    [Fact]
    public void The_log_keeps_one_file_per_day()
    {
        var log = new MeetupLog(Path.Combine(Path.GetTempPath(), "ml-" + Guid.NewGuid().ToString("N")));
        log.Append(new MeetupLine { At = Noon, MeetupId = "m", SpeakerName = "Kayla", Text = "Hey!" });
        log.Append(new MeetupLine { At = Noon.AddDays(1), MeetupId = "m", SpeakerName = "Tanya", Text = "Morning." });
        Assert.Equal(new[] { "2026-11-30", "2026-11-29" }, log.Days());
        Assert.Equal(2, log.Last("m", 5).Count);
        Assert.Equal("Hey!", log.Last("m", 5)[0].Text);
    }

    [Fact]
    public void Reads_the_narrator()
    {
        MeetupRead? r = MeetupPrompt.ParseRead("ok {\"state\":\"ended\",\"together\":true,\"how\":\"call\",\"place\":\"Luigi's\",\"until\":\"2:00 PM\",\"a_to_b\":\"+1\",\"b_to_a\":5,\"extreme\":false,\"summary\":\"Lunch.\"}", Noon);
        Assert.NotNull(r);
        Assert.True(r!.Over);
        Assert.Equal(MeetupModes.InPerson, r.Mode);
        Assert.Equal(1, r.AToB);
        Assert.Equal(3, r.BToA);
        Assert.Equal(14, r.Until!.Value.Hour);
        Assert.Null(MeetupPrompt.ParseRead("no json", Noon));
    }

    [Fact]
    public void Reads_where_she_is()
    {
        Whereabouts? w = WhereaboutsPrompt.Parse("{\"where\":\"the office\",\"doing\":\"working\",\"busy\":true,\"until\":\"5 pm\"}", "tanya", Noon, "check");
        Assert.NotNull(w);
        Assert.True(w!.Busy);
        Assert.Equal(17, w.Until!.Value.Hour);
        Assert.Contains("the office", w.Line(Noon));
        Assert.Null(WhereaboutsPrompt.Parse("{\"doing\":\"x\"}", "t", Noon, ""));
    }

    [Fact]
    public void Her_chat_hears_about_the_talk_only_if_it_was_since_you_talked()
    {
        var m = new Meetup { Id = "m", A = "kayla", AName = "Kayla", B = "tanya", BName = "Tanya", Mode = MeetupModes.InPerson, StartedAt = Noon, LastAt = Noon.AddHours(1), Summary = "They had lunch." };
        var where = new Whereabouts { PersonaId = "kayla", Where = "Luigi's", OutWithId = "tanya", OutWithName = "Tanya", Until = Noon.AddHours(2), At = Noon };
        string note = MeetupPrompt.ForYourChat("kayla", "Ru", where, m, new List<MeetupLine>(), Noon.AddHours(-1), Noon.AddMinutes(30));
        Assert.Contains("you and Tanya talked", note);
        Assert.Contains("out with Tanya", note);
        Assert.DoesNotContain("talked (", MeetupPrompt.ForYourChat("kayla", "Ru", null, m, new List<MeetupLine>(), Noon.AddHours(3), Noon.AddHours(4)));
    }

    [Fact]
    public void Changes_today_add_up()
    {
        var c = new ChangesBetween(Path.Combine(Path.GetTempPath(), "cb-" + Guid.NewGuid().ToString("N") + ".json"));
        c.Feelings.Add(new RelationshipChange { At = Noon, From = "a", To = "b", Old = 3, New = 4 });
        c.Feelings.Add(new RelationshipChange { At = Noon, From = "a", To = "b", Old = 4, New = 5, Undone = true });
        Assert.Equal(1, c.ChangedToday("a", "b", Noon));
        Assert.Equal(0, c.ChangedToday("b", "a", Noon));
    }
}

public class RealityTests
{
    [Fact]
    public void Everyone_starts_in_one_main_reality()
    {
        var book = new RealityBook(Path.Combine(Path.GetTempPath(), "rb-" + Guid.NewGuid().ToString("N") + ".json"));
        Assert.True(book.Ensure(new[] { "kayla", "tanya" }));
        Assert.Single(book.All);
        Assert.Equal(RealityBook.DefaultName, book.Active.Name);
        Assert.True(book.IsLive("kayla"));
        Assert.False(book.Ensure(new[] { "kayla", "tanya" }));
    }

    [Fact]
    public void Others_freeze_and_come_back_with_the_pause_measured()
    {
        var book = new RealityBook(Path.Combine(Path.GetTempPath(), "rb-" + Guid.NewGuid().ToString("N") + ".json"));
        book.Ensure(new[] { "kayla", "tanya", "mae" });
        Reality beach = book.Create("Beach house");
        book.Move("mae", beach.Id);
        Assert.False(book.IsLive("mae"));
        DateTimeOffset t0 = DateTimeOffset.Now;
        string main = book.ActiveId;
        book.Switch(beach.Id, t0);
        Assert.True(book.IsLive("mae"));
        Assert.False(book.IsLive("kayla"));
        TimeSpan pause = book.Switch(main, t0.AddHours(5));
        Assert.Equal(TimeSpan.FromHours(5), pause);
        Assert.Contains("kayla", book.Active.ToTell);
        Assert.True(book.Remove(beach.Id));
        Assert.True(book.IsLive("mae"));
    }
}
