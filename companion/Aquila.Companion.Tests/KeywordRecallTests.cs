using AquilaLocal.Companion;
using Xunit;

namespace Aquila.Companion.Tests;

public sealed class KeywordRecallTests
{
    [Fact]
    public void A_rare_name_finds_its_moment_and_common_words_find_nothing()
    {
        var docs = new List<string>();
        for (int i = 0; i < 100; i++)
        {
            docs.Add($"We talked about the weather and dinner again, moment {i}, it was nice.");
        }
        docs.Add("You told me your sister Akiko moved to Sapporo last spring.");
        var hits = KeywordRecall.Rank(docs, "how is Akiko doing these days?", 3);
        Assert.Single(hits);
        Assert.Equal(100, hits[0].Index);
        Assert.Empty(KeywordRecall.Rank(docs, "what about dinner and the weather", 3));
    }

    [Fact]
    public void Plurals_and_possessives_match_and_short_words_alone_do_not()
    {
        Assert.Contains("akiko", KeywordRecall.Terms("Akiko's cat"));
        Assert.Contains("lantern", KeywordRecall.Terms("the lanterns"));
        var docs = Enumerable.Range(0, 50).Select(i => "plain line " + i).Append("we ate pho at the corner").ToList();
        Assert.Empty(KeywordRecall.Rank(docs, "pho", 3));   // 3 letters, alone: too likely a coincidence
        Assert.NotEmpty(KeywordRecall.Rank(docs, "pho corner", 3));
    }

    [Fact]
    public void A_moment_that_shares_a_name_comes_back_even_when_the_meaning_search_misses_it()
    {
        using var dir = new TempDir();
        PersonaConfig c = TestPersona.Config();
        PersonaStore store = PersonaStore.Create(dir.File("v.db"), c, TestPersona.T0);
        var memory = new VectorMemory(store, new FakeEmbedder());
        for (int i = 0; i < 60; i++)
        {
            memory.Add("chat", "t" + i, TestPersona.T0.AddMinutes(i), "hi there " + i, "Hello! Lovely to see you, how was your day " + i + "?");
        }
        memory.Add("chat", "tk", TestPersona.T0.AddMinutes(99), "My old teacher Mrs Okonkwo called", "Oh, the one who taught you piano!");
        List<Recalled> hits = memory.KeywordSearch("did Okonkwo call again", 2);
        Assert.Single(hits);
        Assert.Equal("tk", hits[0].Exchange.TurnId);
        Assert.Empty(memory.KeywordSearch("did Okonkwo call again", 2, new HashSet<string> { "tk" }));
    }
}
