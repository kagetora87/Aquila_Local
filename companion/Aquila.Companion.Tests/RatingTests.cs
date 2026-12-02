using AquilaLocal.Companion;
using AquilaLocal.Companion.Living;
using Xunit;

namespace Aquila.Companion.Tests;

public sealed class RatingTests
{
    [Fact]
    public void Liked_replies_become_examples_and_ratings_can_be_taken_back()
    {
        using var dir = new TempDir();
        var store = new RatingStore(dir.Path);
        store.Set("v", "c", "t1", "hi", "<action>waves</action> Hey you!<mood strength=\"6\" why=\"x\">glad</mood>", 1, TestPersona.T0);
        store.Set("v", "c", "t2", "how", "Meh.", -1, TestPersona.T0.AddMinutes(1));
        string block = RatingStore.ExamplesBlock(store.All("v"));
        Assert.Contains("<action>waves</action> Hey you!", block);
        Assert.DoesNotContain("mood", block);
        Assert.DoesNotContain("Meh.", block);
        store.Set("v", "c", "t1", "", "", 0, TestPersona.T0.AddMinutes(2));
        Assert.Equal("", RatingStore.ExamplesBlock(store.All("v")));
        Assert.Single(store.All("v"));
    }

    [Fact]
    public void Examples_stay_put_until_the_chat_is_recut()
    {
        using var dir = new TempDir();
        PersonaConfig c = TestPersona.Config();
        PersonaStore ps = PersonaStore.Create(dir.File("v.db"), c, TestPersona.T0);
        CompanionRuntime rt = CompanionRuntime.ForTests(c, ps, new FakeEmbedder());
        rt.PinKey = "chat:0";
        rt.OfferStyleExamples("EXAMPLE ONE");
        string first = rt.Prepare("hello", new HashSet<string>(), false, TestPersona.T0).SystemPrompt;
        Assert.Contains("EXAMPLE ONE", first);
        rt.OfferStyleExamples("EXAMPLE TWO");
        Assert.Contains("EXAMPLE ONE", rt.Prepare("again", new HashSet<string>(), true, TestPersona.T0).SystemPrompt);
        rt.PinKey = "chat:5";
        rt.OfferStyleExamples("EXAMPLE TWO");
        Assert.Contains("EXAMPLE TWO", rt.Prepare("again", new HashSet<string>(), true, TestPersona.T0).SystemPrompt);
    }
}
