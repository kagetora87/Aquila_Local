using AquilaLocal.Companion;
using AquilaLocal.Companion.Living;
using Xunit;

namespace Aquila.Companion.Tests;

public sealed class GestureCueTests
{
    [Fact]
    public void Her_cue_names_the_animation_and_is_hidden()
    {
        string reply = "<action><gesture>putting on clothes</gesture>I pull the sweater over my head.</action> Ready! <mood strength=\"6\" why=\"x\">happy</mood>";
        Assert.Equal(new[] { "putting on clothes" }, GestureCues.Names(reply));
        Assert.DoesNotContain("gesture", MoodMarkup.Strip(reply));
        Assert.Equal(reply.Length, MoodMarkup.MaskForSpeech(reply).Length);
        Assert.DoesNotContain("<gest", MoodMarkup.Strip("Okay <gestu"));
    }

    [Fact]
    public void A_cue_matches_its_animation_loosely_but_not_a_stranger()
    {
        string[] names = { "Putting-on-clothes", "taking off clothes", "eating" };
        Assert.Equal("Putting-on-clothes", GestureCues.Match("putting on clothes", names));
        Assert.Equal("eating", GestureCues.Match("EATING", names));
        Assert.Null(GestureCues.Match("dressing a salad", names));
    }

    [Fact]
    public void The_list_is_sorted_and_says_which_bring_their_own_sound()
    {
        string a = GestureCues.Prompt(new[] { new GestureOption("wave", "saying hi", new string[0]), new GestureOption("laugh", "something funny", new[] { "Giggle 1", "Giggle 2" }) });
        string b = GestureCues.Prompt(new[] { new GestureOption("laugh", "something funny", new[] { "Giggle 1", "Giggle 2" }), new GestureOption("wave", "saying hi", new string[0]) });
        Assert.Equal(a, b);
        Assert.Contains("- laugh: something funny (plays its own sound: Giggle 1 or Giggle 2)", a);
        Assert.Equal("", GestureCues.Prompt(new GestureOption[0]));
    }

    [Fact]
    public void The_side_engine_picks_by_activity_and_its_answer_is_checked()
    {
        var options = new[]
        {
            new GestureOption("frisky", "playful, flirty, teasing", new string[0]),
            new GestureOption("cowgirl", "Actively riding in cowgirl position, not for reverse cowgirl", new string[0]),
        };
        string user = GestureCues.PickUser(options, "Come here.", "<She climbs on top and rides him.>");
        Assert.Contains("- cowgirl: Actively riding in cowgirl position, not for reverse cowgirl", user);
        Assert.Contains("Come here.", user);
        Assert.EndsWith("<She climbs on top and rides him.>", user);
        Assert.Contains("not the mood", GestureCues.PickSystem("Vicki"));
        string[] names = { "frisky", "cowgirl" };
        Assert.Equal("cowgirl", GestureCues.ParsePick("{\"gesture\": \"Cowgirl\"}", names));
        Assert.Null(GestureCues.ParsePick("{\"gesture\": \"none\"}", names));
        Assert.Null(GestureCues.ParsePick("{\"gesture\": \"spooning\"}", names));
        Assert.Null(GestureCues.ParsePick("", names));
        Assert.Contains("not by your mood", GestureCues.Prompt(options));
    }
}
