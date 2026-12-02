using AquilaLocal.Companion;
using Xunit;

namespace Aquila.Companion.Tests;

public sealed class ThinkingGateTests
{
    private static readonly TimeSpan Soon = TimeSpan.FromMinutes(2);

    [Theory]
    [InlineData("good morning", 0)]
    [InlineData("haha yes, me too", 0)]
    [InlineData("*hugs you tight*", 0)]
    [InlineData("did you sleep well?", ThinkingGate.Short)]
    [InlineData("I went to the store after work and they had those peaches you like, so I got some for us", ThinkingGate.Short)]
    [InlineData("tell me a story about the lighthouse", 2500)]
    [InlineData("why do you think she said that", 2500)]
    [InlineData("remember when we went to the beach", 2500)]
    public void Casual_messages_think_less_and_real_asks_think_fully(string text, int expected)
    {
        Assert.Equal(expected, ThinkingGate.Budget(text, false, false, Soon, 2500));
    }

    [Fact]
    public void Pictures_retries_long_messages_and_coming_back_get_full_thinking()
    {
        Assert.Equal(2500, ThinkingGate.Budget("hi", true, false, Soon, 2500));
        Assert.Equal(2500, ThinkingGate.Budget("hi", false, true, Soon, 2500));
        Assert.Equal(2500, ThinkingGate.Budget("hi", false, false, TimeSpan.FromHours(9), 2500));
        Assert.Equal(2500, ThinkingGate.Budget("hi", false, false, null, 2500));
        Assert.Equal(2500, ThinkingGate.Budget(string.Join(" ", Enumerable.Repeat("word", 70)), false, false, Soon, 2500));
    }

    [Fact]
    public void A_small_budget_is_left_alone()
    {
        Assert.Equal(400, ThinkingGate.Budget("good morning", false, false, Soon, 400));
    }
}
