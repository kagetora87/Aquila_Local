using AquilaLocal.Companion.Living;
using Xunit;

namespace Aquila.Companion.Tests;

public sealed class SheetBalanceTests
{
    private const string Sheet = "You are Mae, 29. You are afraid to want things. You were left alone a lot as a child. You long to be chosen.";

    [Fact]
    public void An_addition_that_keeps_the_sheet_is_suggested()
    {
        string after = Sheet + " You love bad horror films and argue that pineapple belongs on pizza. You hum while you cook.";
        string answer = System.Text.Json.JsonSerializer.Serialize(new { needed = true, sheet = after, summary = "Added her tastes and habits.", added = new[] { "You hum while you cook." } });
        SheetBalanceSuggestion? s = SheetBalance.Parse(answer, Sheet);
        Assert.True(s!.Needed);
        Assert.Equal(after, s.After);
        Assert.Single(s.Added);
    }

    [Fact]
    public void A_rewrite_or_a_balanced_answer_is_not_a_suggestion()
    {
        string answer = System.Text.Json.JsonSerializer.Serialize(new { needed = true, sheet = "You are Mae. You like cats and coffee and long walks on the beach.", summary = "", added = new string[0] });
        Assert.Null(SheetBalance.Parse(answer, Sheet));
        Assert.False(SheetBalance.Parse("{\"needed\":false}", Sheet)!.Needed);
        Assert.Null(SheetBalance.Parse("nope", Sheet));
    }
}
