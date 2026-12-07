using AquilaLocal.Companion;
using AquilaLocal.Companion.Living;
using Xunit;

namespace Aquila.Companion.Tests;

/// <summary>Memory passes and tidy-ups stay small enough to run beside a loaded chat, however many memories she has.</summary>
public class SidePassSizeTests
{
    private static MemoryEntry M(long id, string layer, string text) =>
        new(id, TestPersona.T0.AddMinutes(id), layer, text, MemoryAuthors.Persona, null, "", null);

    private static List<MemoryEntry> Many(int n) => Enumerable.Range(1, n)
        .Select(i => M(i, i % 3 == 0 ? MemoryLayers.Hooks : i % 3 == 1 ? MemoryLayers.Facts : MemoryLayers.Feelings, $"Memory number {i} about an ordinary afternoon and nothing in particular happening, filler filler."))
        .ToList();

    [Fact]
    public void A_pass_sends_only_what_fits_and_keeps_the_related_ones()
    {
        List<MemoryEntry> active = Many(600);
        active.Add(M(1000, MemoryLayers.Facts, "Ru's sister Haruka is visiting from Osaka in January."));
        active.Add(M(1001, MemoryLayers.Hooks, "Where things stand: on the couch watching a movie."));
        var batch = new List<Exchange> { new(1, "c", "t", TestPersona.T0, "Haruka lands in January, remember?", "Osaka! I can't wait to meet her.", false) };

        List<MemoryEntry> shown = Summarizer.ForPass(active, batch, 12_000);

        Assert.True(shown.Sum(e => e.Text.Length + 40) <= 12_000);
        Assert.Contains(shown, e => e.Id == 1000);
        Assert.Contains(shown, e => e.Id == 1001);
        Assert.Equal(shown.OrderBy(e => e.Id).Select(e => e.Id), shown.Select(e => e.Id));
    }

    [Fact]
    public void A_small_memory_goes_whole()
    {
        List<MemoryEntry> active = Many(20);
        Assert.Same(active, Summarizer.ForPass(active, new List<Exchange>(), 12_000));
    }

    [Fact]
    public void Tidy_pieces_are_per_layer_and_bounded()
    {
        List<MemoryEntry> active = Many(600);
        List<List<MemoryEntry>> pieces = MemoryTidy.Pieces(active, MemoryTidy.MaxPieceChars);
        Assert.All(pieces, p => Assert.Single(p.Select(e => e.Layer).Distinct()));
        Assert.All(pieces, p => Assert.True(p.Sum(e => e.Text.Length + 40) <= MemoryTidy.MaxPieceChars));
        Assert.Equal(600, pieces.Sum(p => p.Count));
    }
}
