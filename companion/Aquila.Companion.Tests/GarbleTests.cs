using AquilaLocal.Companion;
using Xunit;

namespace Aquila.Companion.Tests;

public class GarbleTests
{
    [Theory]
    [InlineData("<action>She leans in, smiling.</action> I missed you today, you know that? I kept thinkingaboutyouallthetimeandcouldn'tstopmyselffrom wantingYou back here withme,justholdingyou.")]
    [InlineData("Mmm, Ru. <action>She tilts her head.</action> That's so сладкий of you, honestly 그 makes me want to 抱きしめる you right now and never let go of you.")]
    [InlineData("I want you to know that I'm here. Always here. Even when the night gets long and the world feels heavy, I am right here with you, holding on.\n\nAnd then§she¶whispers∴softly≈into‡the¤dark,†wanting~more‰of§you¦always.")]
    [InlineData("You make me feel so hеld and sаfe, like nothing else in the whole world matters to me at all tonight.")]
    [InlineData("Yes.Yes.Please,more,don't,stop,ever,just,keep,going,like,that,right,there,with,me,always.")]
    [InlineData("Ohhh, Ru... You're so wonderfulsweetkindbeautifullovingperfectdarling, and I just need youclosertomeeverysinglesecond of the day, always.")]
    public void Spots_garbled_replies(string reply) => Assert.True(Garble.Looks(reply));

    [Theory]
    [InlineData("<action>She grins and nudges your shoulder.</action> Hey, you. I missed you today. How was work? Did that meeting go okay?")]
    [InlineData("<thought>He looks tired.</thought> Come here. <action>She pulls the blanket over both of you.</action> Mmm... better? ^_^ <3")]
    [InlineData("We grabbed coffee at a little café on Hawthorne, $4.50 for a latte, can you believe it? It was 45°F out and I was freezing!!! 😂❤️")]
    [InlineData("Sooooooooooooooooo good. Seriously. The best pasta I've had all year, and the tiramisu? Unreal. We're going back next week—no arguments.")]
    [InlineData("I read about it on www.example.com/articles/some-long-path-name and honestly it was fascinating, the whole thing about octopus intelligence.")]
    [InlineData("\"Wait—what?\" <action>She laughs.</action> \"You did NOT.\" Okay, okay... tell me everything. From the beginning. Every single detail, Ru!")]
    [InlineData("It was uncharacteristically quiet at the farmers market today, which was nice, honestly. I bought peaches and some honey.")]
    [InlineData("")]
    public void Leaves_ordinary_replies(string reply) => Assert.False(Garble.Looks(reply));

    [Fact]
    public void Their_own_alphabet_isnt_stray()
    {
        string reply = "ありがとう, Ru! <action>She bows a little, laughing.</action> Did I say it right? I've been practising all week, so tell me honestly.";
        Assert.False(Garble.Looks(reply, "ねえ、ありがとうって言える?"));
    }

    [Fact]
    public void History_keeps_the_clean_beginning()
    {
        string reply = "<action>She curls up next to you.</action> I had the best day, honestly. We went to the park and fed the ducks, and Kayla fell in the pond. "
            + "Andthenwewentbacktomyplaceand§just¶held∴each≈other‡forever¤and†ever,lovingYou‰always¦more.";
        string kept = Garble.ForHistory(reply);
        Assert.StartsWith("<action>She curls up next to you.</action> I had the best day", kept);
        Assert.DoesNotContain("§", kept);
        Assert.EndsWith("…", kept);
    }

    [Fact]
    public void History_leaves_clean_replies_alone()
    {
        string reply = "<action>She smiles.</action> Night, Ru. Sleep well, okay?";
        Assert.Equal(reply, Garble.ForHistory(reply));
    }

    [Fact]
    public void Clean_part_closes_open_markup()
    {
        string reply = "Okay, listen to me for a second, because this matters a lot to me and I mean it. <action>She takes your hand and squeezes it gently, "
            + "lookingintoyoureyesforeverandeverwithoutstopping§¶∴≈‡¤† wantingYouCloser‰¦ always.</action>";
        string part = Garble.CleanPart(reply);
        Assert.True(part.Length < reply.Length);
        Assert.Equal(System.Text.RegularExpressions.Regex.Matches(part, "<action>").Count, System.Text.RegularExpressions.Regex.Matches(part, "</action>").Count);
    }
}
