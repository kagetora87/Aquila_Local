using AquilaLocal.Companion;
using Xunit;

namespace Aquila.Companion.Tests;

public sealed class HealthCheckTests
{
    [Fact]
    public void Speeds_come_from_the_replies_own_measurements()
    {
        var metrics = new[]
        {
            "12.0s · writing 30.5 tokens/s · read 2,000 new tokens in 1.0s (30,000 reused)",
            "9.1s · writing 28.0 tokens/s · read 40 new tokens in 0.1s",
            "",
            "3.2s · 120 tokens",
            "8.0s · writing 32.0 tokens/s · read 4,000 new tokens in 2.0s",
        };
        (double w, double r, int n) = HealthCheck.Speeds(metrics);
        Assert.Equal(3, n);
        Assert.Equal(30.5, w);
        Assert.Equal(2000, r);
        Assert.True(HealthCheck.Speed(metrics).Ok);
        Assert.False(HealthCheck.Speed(new[] { "writing 4.0 tokens/s" }).Ok);
    }

    [Fact]
    public void Warnings_for_a_full_card_low_disk_and_a_tidy_up_that_stopped_running()
    {
        Assert.False(HealthCheck.Card("RTX", 23L << 30, 24L << 30).Ok);
        Assert.True(HealthCheck.Card("RTX", 20L << 30, 24L << 30).Ok);
        Assert.False(HealthCheck.Disk(5).Ok);
        DateTimeOffset now = TestPersona.T0;
        Assert.False(HealthCheck.Companion(new CompanionHealth("Vee", 80, 300, now.AddDays(-6), true), now).Ok);
        Assert.True(HealthCheck.Companion(new CompanionHealth("Vee", 80, 300, now.AddHours(-10), true), now).Ok);
        Assert.True(HealthCheck.Companion(new CompanionHealth("Vee", 80, 300, null, false), now).Ok);
        Assert.False(HealthCheck.OtherPcs(1, 0, true).Ok);
    }
}
