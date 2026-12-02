using AquilaLocal.Companion;
using AquilaLocal.Companion.Living;
using Xunit;

namespace Aquila.Companion.Tests;

public sealed class MemoryTidyTests
{
    private static (TempDir Dir, PersonaStore Store, Dictionary<string, long> Ids) Setup()
    {
        var dir = new TempDir();
        PersonaConfig c = TestPersona.Config();
        PersonaStore store = PersonaStore.Create(dir.File("v.db"), c, TestPersona.T0);
        var ids = new Dictionary<string, long>
        {
            ["cello1"] = store.AddMemory(MemoryLayers.Facts, "Ru plays the cello.", MemoryAuthors.Persona, "t", TestPersona.T0.AddHours(1)),
            ["cello2"] = store.AddMemory(MemoryLayers.Facts, "Ru plays the cello every evening.", MemoryAuthors.Persona, "t", TestPersona.T0.AddHours(2)),
            ["plan"] = store.AddMemory(MemoryLayers.Hooks, "Ask how the recital goes on Friday.", MemoryAuthors.Persona, "t", TestPersona.T0.AddHours(3)),
            ["feel"] = store.AddMemory(MemoryLayers.Feelings, "I feel close to Ru.", MemoryAuthors.Persona, "t", TestPersona.T0.AddHours(4)),
            ["stand"] = store.AddMemory(MemoryLayers.Hooks, "Where things stand: cooking dinner.", MemoryAuthors.Persona, "t", TestPersona.T0.AddHours(5)),
        };
        for (int i = 0; i < 30; i++)
        {
            store.AddMemory(MemoryLayers.Feelings, $"Filler {i} about a quiet day.", MemoryAuthors.Persona, "t", TestPersona.T0.AddHours(6 + i));
        }
        return (dir, store, ids);
    }

    [Fact]
    public void Parse_keeps_only_safe_changes()
    {
        (TempDir dir, PersonaStore store, Dictionary<string, long> ids) = Setup();
        using (dir)
        {
            List<MemoryEntry> active = store.ActiveMemory();
            long seed = active.First(e => e.Author == MemoryAuthors.Seed).Id;
            string answer = $$"""
            {"merge":[{"ids":[{{ids["cello1"]}},{{ids["cello2"]}}],"text":"Ru plays the cello every evening.","why":"same fact"},
                      {"ids":[{{ids["feel"]}},{{ids["plan"]}}],"text":"mixed layers, must be refused","why":"x"},
                      {"ids":[{{seed}},{{ids["feel"]}}],"text":"a seed must never be merged away here","why":"x"}],
             "retire":[{"id":{{ids["plan"]}},"why":"the recital happened"},{"id":{{ids["stand"]}},"why":"x"},{"id":{{seed}},"why":"x"},{"id":999999,"why":"x"}]}
            """;
            TidyPlan plan = MemoryTidy.Parse(answer, active);
            Assert.Single(plan.Merges);
            Assert.Single(plan.Retires);
            Assert.Equal(ids["plan"], plan.Retires[0].Id);
        }
    }

    [Fact]
    public void Apply_then_undo_puts_memories_back()
    {
        (TempDir dir, PersonaStore store, Dictionary<string, long> ids) = Setup();
        using (dir)
        {
            int before = store.ActiveMemory().Count;
            var plan = new TidyPlan(new() { new TidyMerge(new() { ids["cello1"], ids["cello2"] }, "Ru plays the cello every evening.", "same") }, new() { new TidyRetire(ids["plan"], "done") });
            List<TidyChange> changes = MemoryTidy.Apply(store, plan, TestPersona.T0.AddDays(2));
            List<string> now = store.ActiveMemory().Select(e => e.Text).ToList();
            Assert.Equal(before - 2, now.Count);
            Assert.Single(now, t => t.StartsWith("Ru plays the cello"));
            Assert.DoesNotContain(now, t => t.Contains("recital"));

            foreach (TidyChange c in changes)
            {
                Assert.True(MemoryTidy.Undo(store, c, TestPersona.T0.AddDays(3)));
                Assert.False(MemoryTidy.Undo(store, c, TestPersona.T0.AddDays(3)));
            }
            List<string> back = store.ActiveMemory().Select(e => e.Text).ToList();
            Assert.Equal(before, back.Count);
            Assert.Contains("Ru plays the cello.", back);
            Assert.Contains("Ask how the recital goes on Friday.", back);
        }
    }

    [Fact]
    public void Store_logs_changes_and_knows_when_a_tidy_is_due()
    {
        using var dir = new TempDir();
        var tidy = new TidyStore(dir.Path);
        Assert.False(tidy.Due("v", 10, TestPersona.T0));
        Assert.True(tidy.Due("v", 40, TestPersona.T0));
        tidy.Record("v", new[] { new TidyChange { Kind = "retire", Before = { "x" }, Written = { 1 } } }, TestPersona.T0);
        Assert.False(tidy.Due("v", 40, TestPersona.T0.AddHours(5)));
        Assert.True(tidy.Due("v", 40, TestPersona.T0.AddHours(21)));
        Assert.Equal(1, tidy.Unseen("v"));
    }
}
