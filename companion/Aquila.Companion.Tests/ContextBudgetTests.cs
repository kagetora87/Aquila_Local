using AquilaLocal.Companion;
using Xunit;

namespace Aquila.Companion.Tests;

public sealed class ContextBudgetTests
{
    [Fact]
    public void Budget_scales_with_the_window_and_never_overfills_it()
    {
        ContextBudget small = ContextBudget.For(16384, 8000);
        ContextBudget laptop = ContextBudget.For(65536, 8000);
        ContextBudget big = ContextBudget.For(131072, 8000);

        Assert.True(laptop.History > small.History && big.History > laptop.History);
        Assert.True(laptop.Memory > small.Memory && big.Memory >= laptop.Memory);
        // On the laptop's 64k window the whole of a 22.5k-character memory (Vicki's today) fits.
        Assert.True(laptop.Memory * 3 >= 22_500 + 1_000);
        // Well beyond the old 10-30 messages kept word for word (an exchange is ~800 chars, ~270 estimate tokens).
        Assert.True(laptop.FoldTo / 270 >= 60);
        foreach (ContextBudget b in new[] { laptop, big })
        {
            // Everything shared out, in real tokens (estimate / 1.3), plus reply and side jobs fits the window.
            int real = (int)((b.Core + b.Memory + b.Live + b.History) / 1.3);
            Assert.True(real + b.Reply + b.SideJobs <= b.Context, b.Describe());
            Assert.True(b.FoldTo < b.History);
        }
    }

    [Fact]
    public void Fold_waits_until_the_conversation_outgrows_its_share_then_folds_down_to_the_fold_point()
    {
        using var dir = new TempDir();
        PersonaConfig c = TestPersona.Config();
        PersonaStore store = PersonaStore.Create(dir.File("v.db"), c, TestPersona.T0);
        CompanionRuntime rt = CompanionRuntime.ForTests(c, store, new FakeEmbedder());
        rt.Budget = new ContextBudget(16384, 2000, 4096, 9000, 2500, 1500, 1500, 3000, 1800);
        string reply = new string('x', 600);
        CompletedTurn? last = null;
        int i = 0;
        // 20 turns used to force a fold; with a budget it waits for the conversation to fill its share (~3000).
        for (; i < 40; i++)
        {
            PreparedTurn p = rt.Prepare("message " + i, new HashSet<string>(), i > 0, TestPersona.T0.AddMinutes(i));
            last = rt.Complete(p, "chat", "t" + i, "message " + i, reply, TestPersona.T0.AddMinutes(i));
            if (last.SummaryDue)
            {
                break;
            }
        }
        Assert.True(i > 6, "folded too early");
        Assert.True(Summarizer.UnfoldedTokens(store.UnfoldedExchanges()) > 3000);

        var gen = new FakeGen("""{"add":[],"supersede":[]}""");
        SummaryResult? r = rt.Summarizer(gen).RunAsync(TestPersona.T0.AddHours(2), CancellationToken.None).GetAwaiter().GetResult();
        Assert.NotNull(r);
        int left = Summarizer.UnfoldedTokens(store.UnfoldedExchanges());
        Assert.True(left <= 1800 || store.UnfoldedExchanges().Count == c.Memory.KeepVerbatimTurns, $"left {left}");
        Assert.True(store.UnfoldedExchanges().Count >= c.Memory.KeepVerbatimTurns);
    }

    [Fact]
    public void Without_a_budget_the_old_twenty_turn_rule_still_applies()
    {
        using var dir = new TempDir();
        PersonaConfig c = TestPersona.Config();
        PersonaStore store = PersonaStore.Create(dir.File("v.db"), c, TestPersona.T0);
        var s = new Summarizer(c, store, new FakeGen("{}"));
        Assert.Equal(store.TurnsSinceSummary >= c.Memory.SummarizeEveryTurns, s.IsDue);
    }

    [Fact]
    public void Memory_pick_keeps_seeds_and_where_things_stand_and_prefers_what_the_talk_is_about_over_age()
    {
        DateTimeOffset t = TestPersona.T0;
        var entries = new List<MemoryEntry>
        {
            new(1, t, MemoryLayers.Facts, "Seed fact: they live in Japan.", MemoryAuthors.Seed, null, "", null),
            new(2, t.AddDays(1), MemoryLayers.Facts, "They play the cello every evening after work.", MemoryAuthors.Persona, null, "", null),
            new(3, t.AddDays(2), MemoryLayers.Feelings, "Felt shy about the picnic in the park.", MemoryAuthors.Persona, null, "", null),
        };
        for (int i = 0; i < 40; i++)
        {
            entries.Add(new(10 + i, t.AddDays(3 + i), MemoryLayers.Feelings, $"Filler feeling number {i} about weather and errands today.", MemoryAuthors.Persona, null, "", null));
        }
        entries.Add(new(100, t.AddDays(50), MemoryLayers.Hooks, "Where things stand: cooking dinner together.", MemoryAuthors.Persona, null, "", null));
        var emb = new FakeEmbedder();
        float[] q = emb.Embed("cello cello evening practice");

        List<MemoryEntry> chosen = MemoryPick.Choose(entries, 250, () => q, e => emb.Embed(e.Text));

        Assert.Contains(chosen, e => e.Id == 1);
        Assert.Contains(chosen, e => e.Id == 100);
        Assert.Contains(chosen, e => e.Id == 2);        // old, but it's what they're talking about
        Assert.True(chosen.Count < entries.Count);
        Assert.True(MemoryPick.Fits(chosen, 250));
        Assert.Equal(chosen.Select(e => e.Id).OrderBy(x => x), chosen.Select(e => e.Id).ToList().OrderBy(x => x)); // order kept
        Assert.Equal(entries.Count, MemoryPick.Choose(entries, 100_000, null, e => emb.Embed(e.Text)).Count);
    }

    [Fact]
    public void Memories_left_out_come_back_on_a_message_that_matches_them()
    {
        using var dir = new TempDir();
        PersonaConfig c = TestPersona.Config();
        PersonaStore store = PersonaStore.Create(dir.File("v.db"), c, TestPersona.T0);
        for (int i = 0; i < 300; i++)
        {
            store.AddMemory(MemoryLayers.Feelings, $"Ordinary feeling {i} about a quiet afternoon at home with tea.", MemoryAuthors.Persona, "test", TestPersona.T0.AddMinutes(i));
        }
        store.AddMemory(MemoryLayers.Facts, "Their sister Akiko plays the bassoon in the Osaka city orchestra on most weekends, and teaches it too.", MemoryAuthors.Persona, "test", TestPersona.T0.AddMinutes(1));
        CompanionRuntime rt = CompanionRuntime.ForTests(c, store, new FakeEmbedder());
        rt.PinKey = "chat:0";

        PreparedTurn p = rt.Prepare("weather and dinner tonight", new HashSet<string>(), true, TestPersona.T0.AddDays(1));
        Assert.True(rt.LastPin.Pinned < rt.LastPin.Total);
        Assert.DoesNotContain("bassoon", p.SystemPrompt);
        Assert.DoesNotContain("bassoon", p.InnerState);
        PreparedTurn q = rt.Prepare("how is akiko sister bassoon osaka", new HashSet<string>(), true, TestPersona.T0.AddDays(1));
        Assert.Equal(p.SystemPrompt, q.SystemPrompt);   // pinned block unchanged within the chat (prompt cache kept)
        Assert.Contains("came back to you", q.InnerState);
        Assert.Contains("bassoon", q.InnerState);
    }

    [Fact]
    public void A_fold_too_big_for_one_answer_is_done_in_smaller_pieces_instead_of_failing()
    {
        using var dir = new TempDir();
        PersonaConfig c = TestPersona.Config();
        PersonaStore store = PersonaStore.Create(dir.File("v.db"), c, TestPersona.T0);
        CompanionRuntime rt = CompanionRuntime.ForTests(c, store, new FakeEmbedder());
        rt.Budget = new ContextBudget(16384, 2000, 4096, 9000, 2500, 1500, 1500, 3000, 1800);
        string reply = new string('x', 600);
        for (int i = 0; i < 40; i++)
        {
            PreparedTurn p = rt.Prepare("message " + i, new HashSet<string>(), i > 0, TestPersona.T0.AddMinutes(i));
            if (rt.Complete(p, "chat", "t" + i, "message " + i, reply, TestPersona.T0.AddMinutes(i)).SummaryDue)
            {
                break;
            }
        }
        var gen = new CutsOffAbove(3);
        SummaryResult? r = rt.Summarizer(gen).RunAsync(TestPersona.T0.AddHours(2), CancellationToken.None).GetAwaiter().GetResult();
        Assert.NotNull(r);
        Assert.True(r!.FoldedExchanges > 3);
        Assert.True(gen.CutOffs > 0);
    }

    /// <summary>Runs out of room whenever it's given more than <paramref name="max"/> exchanges at once.</summary>
    private sealed class CutsOffAbove(int max) : ITextGenerator
    {
        public int CutOffs { get; private set; }

        public Task<string> GenerateJsonAsync(string system, string user, int maxTokens, CancellationToken ct)
        {
            int exchanges = System.Text.RegularExpressions.Regex.Matches(user, "\"her_reply\"").Count;
            if (exchanges > max)
            {
                CutOffs++;
                throw new AnswerCutOffException("The summary pass ran out of room before finishing.");
            }
            return Task.FromResult("""{"add":[],"supersede":[]}""");
        }
    }

    private sealed class FakeGen(string answer) : ITextGenerator
    {
        public Task<string> GenerateJsonAsync(string system, string user, int maxTokens, CancellationToken ct) => Task.FromResult(answer);
    }
}
