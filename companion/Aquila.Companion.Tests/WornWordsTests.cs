using AquilaLocal.Companion.Living;
using Xunit;

namespace AquilaLocal.Companion.Tests;

public class WornWordsTests
{
    [Fact]
    public void Words_many_dreams_share_are_found_but_not_names_or_common_words()
    {
        var texts = new[]
        {
            "A heavy ledger of sandpaper scrapes my skin while Ru watches.",
            "The floor turns to warm skin under my feet; the silence is a physical weight.",
            "Walls of yellowed paper pages; ink pulses under my skin.",
            "A train ticket made of skin; Ru's eyes in the window; a heavy weight.",
            "A teal sea, glass arms, and Ru standing dry.",
        };
        List<string> worn = DreamThemes.WornWords(texts, new[] { "Ru", "Vicki" }, minTexts: 2);
        Assert.Equal("skin", worn[0]);
        Assert.Contains("heavy", worn);
        Assert.Contains("weight", worn);
        Assert.DoesNotContain("ru", worn);
        Assert.DoesNotContain("while", worn);
    }

    [Fact]
    public void Self_with_the_users_name_is_told_who_is_who()
    {
        string who = Playground.SelfWho("Ru", "Ru");
        Assert.Contains("also called Ru", who);
        Assert.Contains("never \"Ru\"", who);
        Assert.Contains("aren't their partner", Playground.SelfWho("Echo", "Ru"));
    }
}
