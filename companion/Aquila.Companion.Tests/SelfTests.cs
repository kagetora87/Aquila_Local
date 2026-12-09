using AquilaLocal.Companion.Group;
using AquilaLocal.Companion.Priming;
using AquilaLocal.Companion.Self;
using Xunit;

namespace AquilaLocal.Companion.Tests;

public class SelfTests
{
    private static readonly DateTimeOffset Noon = new(2026, 11, 29, 12, 0, 0, TimeSpan.FromHours(-8));

    [Fact]
    public void The_construct_dwells_alone_in_the_inner_universe()
    {
        var book = new RealityBook(Path.Combine(Path.GetTempPath(), "rb-" + Guid.NewGuid().ToString("N") + ".json"));
        Assert.True(book.Ensure(new[] { "kayla", "self" }, SelfConstruct.Id));
        Reality inner = Assert.Single(book.All, r => r.Inner);
        Assert.Equal(new[] { "self" }, inner.PersonaIds);
        Assert.Equal(RealityBook.DefaultName, book.Active.Name);
        Assert.False(book.IsLive("self"));
        Assert.Single(book.Stories);
        book.Move("kayla", inner.Id);
        Assert.Equal(new[] { "self" }, inner.PersonaIds);
        Assert.False(book.Remove(inner.Id));
        book.Switch(inner.Id, Noon);
        Assert.True(book.IsLive("self"));
        Assert.False(book.IsLive("kayla"));
        // Deleting the construct takes its universe with it, and the story comes back.
        Assert.True(book.Ensure(new[] { "kayla" }, null));
        Assert.DoesNotContain(book.All, r => r.Inner);
        Assert.True(book.IsLive("kayla"));
    }

    [Fact]
    public void Registry_lists_companions_without_the_construct()
    {
        var m = new RegistryManifest();
        m.Personas.Add(new PersonaEntry { Id = "kayla", Name = "Kayla" });
        m.Personas.Add(new PersonaEntry { Id = "self", Name = "Ru", Self = true });
        Assert.Equal(new[] { "kayla" }, m.Companions.Select(p => p.Id));
        Assert.Equal("self", m.SelfEntry!.Id);
    }

    [Fact]
    public void Reads_its_answers()
    {
        Assert.Equal("Hey, you.", SelfPrompt.ParseReply("{\"reply\":\"Hey, you.\"}"));
        Assert.Null(SelfPrompt.ParseReply("nothing"));
        // Cut off by the length limit: read as far as it got.
        Assert.Equal("Hey, I was thinking about the boat", SelfPrompt.ParseReply("{\"reply\": \"Hey, I was thinking about the boat"));
        Assert.Equal("Done.", SelfPrompt.ParseReply("```json\n{\"reply\":\"Done.\"}\n```"));
        SelfDay? day = SelfPrompt.ParseJournal("{\"journal\":\"I had lunch with Kayla.\",\"learned\":[{\"about\":\"Kayla\",\"text\":\"I'm fond of her.\"},{\"about\":\"me\",\"text\":\"I like quiet days.\"},{\"about\":\"\",\"text\":\"x\"}]}");
        Assert.NotNull(day);
        Assert.Equal(2, day!.Learned.Count);
        var names = new[] { ("kayla", "Kayla") };
        Assert.Equal("kayla", SelfPrompt.AboutId("Kayla", "Ru", names));
        Assert.Equal(SelfConstruct.Me, SelfPrompt.AboutId("Ru", "Ru", names));
        Assert.Null(SelfPrompt.AboutId("Mae", "Ru", names));
    }

    [Fact]
    public void Transcripts_keep_the_end_and_chunks_keep_order()
    {
        var lines = Enumerable.Range(1, 50).Select(i => new SelfLine(Noon.AddMinutes(i), "Ru", "line " + i)).ToList();
        string t = SelfPrompt.Transcript(lines, 200);
        Assert.Contains("line 50", t);
        Assert.DoesNotContain("line 1:", t);
        List<string> chunks = SelfPrompt.Chunks(lines, 300);
        Assert.True(chunks.Count > 1);
        Assert.Contains("line 1", chunks[0]);
        Assert.Contains("line 50", chunks[^1]);
    }

    [Fact]
    public void The_journal_keeps_one_entry_a_day()
    {
        var j = new SelfJournal(Path.Combine(Path.GetTempPath(), "sj-" + Guid.NewGuid().ToString("N") + ".json"));
        j.Set(new SelfJournalEntry { Day = "2026-11-28", Text = "a" });
        j.Set(new SelfJournalEntry { Day = "2026-11-29", Text = "b" });
        j.Set(new SelfJournalEntry { Day = "2026-11-29", Text = "c" });
        j.Save();
        var again = new SelfJournal(j.Path);
        Assert.Equal(2, again.All.Count);
        Assert.Equal("c", again.Newest()[0].Text);
    }

    private sealed class Capture : ITextGenerator
    {
        public List<string> Systems { get; } = new();

        public Task<string> GenerateJsonAsync(string system, string user, int maxTokens, CancellationToken ct)
        {
            Systems.Add(system);
            return Task.FromResult("{\"traits\":[\"calm\"]}");
        }
    }

    [Fact]
    public async Task Building_the_construct_learns_you_not_the_companion()
    {
        var gen = new Capture();
        var request = new PrimeRequest
        {
            Self = true,
            CompanionName = "Ru",
            CompanionSpeaker = "Ru",
            Aliases = new List<string> { "You" },
            Sources = new List<PrimeSource> { new("chat", "Ru: hey Mae\nMae: hi Ru!\nRu: lunch?\nMae: yes") }
        };
        var primer = new Primer(gen);
        Assert.Equal(1, primer.PartsFor(request));
        string notes = await primer.ReadPartAsync(request, 0, CancellationToken.None);
        Assert.Contains("calm", notes);
        Assert.Contains("it is the user themself, Ru", gen.Systems[0]);
        Assert.Contains("(Mae) are Ru's companions", gen.Systems[0]);
    }

    [Fact]
    public void Chat_snapshots_label_you_by_name()
    {
        string text = SelfBuild.ChatText("My chat with Mae", new[] { new SelfLine(Noon, "Ru", "hi"), new SelfLine(Noon, "Mae", "hey") });
        Assert.Contains("Ru: hi\nMae: hey", text);
        Assert.Equal("002 Chat with Mae.txt", SelfBuild.FileName(2, "Chat with Mae"));
    }
}
