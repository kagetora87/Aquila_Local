using AquilaLocal.Companion.Group;
using Xunit;

namespace AquilaLocal.Companion.Tests;

public class RealitiesLivingTests
{
    private static RealityBook Book(out Reality main, out Reality other)
    {
        var book = new RealityBook(System.IO.Path.Combine(System.IO.Path.GetTempPath(), "realities-" + Guid.NewGuid().ToString("N") + ".json"));
        book.Ensure(new[] { "a", "b" });
        main = book.Active;
        other = book.Create("Other");
        book.Move("b", other.Id);
        return book;
    }

    [Fact]
    public void A_paused_reality_is_frozen_unless_it_keeps_living()
    {
        RealityBook book = Book(out _, out Reality other);
        Assert.True(book.IsAlive("a"));
        Assert.False(book.IsAlive("b"));
        DateTimeOffset now = other.FrozenAt!.Value.AddHours(5);
        TimeSpan pause = book.SetKeepsLiving(other, true, now);
        Assert.True(book.IsAlive("b"));
        Assert.False(book.IsLive("b"));
        Assert.Equal(TimeSpan.FromHours(5), pause);
        Assert.Null(other.FrozenAt);
        book.SetKeepsLiving(other, false, now.AddHours(1));
        Assert.False(book.IsAlive("b"));
        Assert.Equal(now.AddHours(1), other.FrozenAt);
    }

    [Fact]
    public void Leaving_a_living_reality_does_not_freeze_it_and_coming_back_has_no_pause()
    {
        RealityBook book = Book(out Reality main, out Reality other);
        DateTimeOffset now = DateTimeOffset.Now;
        book.SetKeepsLiving(main, true, now);
        book.Switch(other.Id, now);
        Assert.Null(main.FrozenAt);
        Assert.True(book.IsAlive("a"));
        Assert.Equal(TimeSpan.Zero, book.Switch(main.Id, now.AddHours(3)));
    }

    [Fact]
    public void Every_reality_can_keep_living_at_once()
    {
        RealityBook book = Book(out _, out Reality other);
        List<(Reality Reality, TimeSpan Pause)> thawed = book.SetAllKeepLiving(true, other.FrozenAt!.Value.AddMinutes(30));
        Assert.Single(thawed);
        Assert.True(book.IsAlive("b"));
        book.SetAllKeepLiving(false, DateTimeOffset.Now);
        Assert.False(book.IsAlive("b"));
    }
}
