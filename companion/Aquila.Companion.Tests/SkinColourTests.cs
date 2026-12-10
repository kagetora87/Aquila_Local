using AquilaLocal.Companion.Pictures;
using Xunit;

namespace Aquila.Companion.Tests;

public class SkinColourTests
{
    [Fact]
    public void A_red_skinned_woman_with_an_ordinary_man_keeps_the_red_on_her()
    {
        (string p, string avoid) = AnimeSubject.Fit("1girl, 1boy, adult, couple, red skin, long black hair, he has short brown hair, bedroom");
        Assert.Contains("red-skinned female, colored skin, red skin", p);
        Assert.Contains("colored skin", p);
        Assert.Contains("red-skinned male", avoid);
        Assert.Contains("demon boy", avoid);
        Assert.Contains("horns", avoid);
        Assert.DoesNotContain("female", avoid);
    }

    [Fact]
    public void Plain_colour_goes_to_whoever_it_was_written_after()
    {
        (string p, string avoid) = AnimeSubject.Fit("1girl, 1boy, the man has blue skin, the woman has blonde hair");
        Assert.Contains("blue-skinned male", p);
        Assert.Contains("blue-skinned female", avoid);
        Assert.Contains("succubus", avoid);
    }

    [Fact]
    public void Asking_for_a_demon_man_adds_nothing_against_him()
    {
        (_, string avoid) = AnimeSubject.Fit("1girl, 1boy, red-skinned female, colored skin, demon boy, horns");
        Assert.DoesNotContain("red-skinned male", avoid);
        Assert.DoesNotContain("demon boy", avoid);
        (_, avoid) = AnimeSubject.Fit("1girl, 1boy, red-skinned female, incubus");
        Assert.Equal("", avoid);
        // Both coloured: both asked for, nothing held back.
        (_, avoid) = AnimeSubject.Fit("1girl, 1boy, red-skinned female, blue-skinned male");
        Assert.Equal("", avoid);
    }

    [Fact]
    public void Her_own_horns_stay_allowed()
    {
        (_, string avoid) = AnimeSubject.Fit("1girl, 1boy, red-skinned female, demon girl, horns, tail");
        Assert.Contains("red-skinned male", avoid);
        Assert.DoesNotContain("horns", avoid);
    }

    [Fact]
    public void Pictures_without_both_or_without_colour_are_left_alone()
    {
        Assert.Equal(("1girl, solo, adult, red skin", ""), AnimeSubject.Fit("1girl, solo, adult, red skin"));
        Assert.Equal("", AnimeSubject.Fit("1girl, 1boy, dark skin, tan").Avoid);
        Assert.Equal("1girl, 1boy, dark skin, tan", AnimeSubject.Fit("1girl, 1boy, dark skin, tan").Prompt);
    }

    [Fact]
    public void Break_is_put_back_in_capitals_only_as_its_own_item()
    {
        Assert.Equal("1girl, 1boy, bedroom, BREAK, 1girl, red dress, BREAK, 1boy, suit", SkinColour.Breaks("1girl, 1boy, bedroom, break, 1girl, red dress, Break, 1boy, suit"));
        Assert.Equal("lunch break, cafe", SkinColour.Breaks("lunch break, cafe"));
        Assert.Equal("1girl, red dress", SkinColour.Breaks("break, 1girl, red dress, break"));
        int one = PictureCommand.AnimeTokens("1girl, red dress, long hair");
        Assert.Equal(one, PictureCommand.AnimeTokens("1girl, red dress, long hair BREAK 1boy, suit"));
    }
}
