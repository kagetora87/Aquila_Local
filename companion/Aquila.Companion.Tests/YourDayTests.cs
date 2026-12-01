using AquilaLocal.Companion;
using Xunit;

namespace Aquila.Companion.Tests;

public sealed class YourDayTests
{
    private static readonly TimeSpan Pt = TimeSpan.FromHours(-8);

    private static YourDay Takeru()
    {
        (List<YourBlock> blocks, List<string> bad) = YourDay.Parse("22:00-06:00 asleep\n6-7 at home\n07:00 - 16:00 at work\n16:00-22:00 at home and free\nnonsense");
        Assert.Single(bad);
        return new YourDay { Blocks = blocks };
    }

    [Fact]
    public void Reads_the_schedule_and_crosses_midnight()
    {
        YourDay d = Takeru();
        Assert.Equal(4, d.Blocks.Count);
        Assert.Equal("asleep", d.StatusAt(new DateTimeOffset(2026, 12, 1, 2, 0, 0, Pt)));
        Assert.Equal("asleep", d.StatusAt(new DateTimeOffset(2026, 12, 1, 23, 30, 0, Pt)));
        Assert.Equal("at home", d.StatusAt(new DateTimeOffset(2026, 12, 1, 6, 30, 0, Pt)));
        Assert.Equal("at work", d.StatusAt(new DateTimeOffset(2026, 12, 1, 12, 0, 0, Pt)));
        Assert.Contains("until about 4:00 PM", d.NowLine("Ru", new DateTimeOffset(2026, 12, 1, 12, 0, 0, Pt)));
    }

    [Fact]
    public void Timeline_from_falling_asleep_together_to_after_work()
    {
        YourDay d = Takeru();
        string since = d.SinceLine("Ru", new DateTimeOffset(2026, 11, 30, 23, 0, 0, Pt), new DateTimeOffset(2026, 12, 1, 16, 30, 0, Pt));
        Assert.Equal("Since then Ru was asleep until 6:00 AM, then at home until 7:00 AM, then at work until 4:00 PM, then at home and free until now.", since);
    }

    [Fact]
    public void A_status_set_by_hand_lasts_until_the_next_block()
    {
        YourDay d = Takeru();
        d.Manual = "out with friends";
        d.ManualFrom = new DateTimeOffset(2026, 12, 1, 17, 0, 0, Pt);
        Assert.Equal("out with friends", d.StatusAt(new DateTimeOffset(2026, 12, 1, 21, 0, 0, Pt)));
        Assert.Equal("asleep", d.StatusAt(new DateTimeOffset(2026, 12, 1, 22, 30, 0, Pt)));
        Assert.Equal("at home and free", d.StatusAt(new DateTimeOffset(2026, 12, 1, 16, 30, 0, Pt)));
        Assert.Contains("out with friends until 10:00 PM", d.SinceLine("Ru", new DateTimeOffset(2026, 12, 1, 16, 30, 0, Pt), new DateTimeOffset(2026, 12, 1, 23, 0, 0, Pt)));
    }

    [Fact]
    public void Being_with_someone_replaces_what_the_schedule_said()
    {
        YourDay d = Takeru();
        var with = new[] { (new DateTimeOffset(2026, 12, 1, 17, 0, 0, Pt), new DateTimeOffset(2026, 12, 1, 20, 0, 0, Pt), "with Mae") };
        string since = d.SinceLine("Ru", new DateTimeOffset(2026, 12, 1, 16, 30, 0, Pt), new DateTimeOffset(2026, 12, 1, 21, 0, 0, Pt), with);
        Assert.Equal("Since then Ru was at home and free until 5:00 PM, then with Mae until 8:00 PM, then at home and free until now.", since);
    }
}
