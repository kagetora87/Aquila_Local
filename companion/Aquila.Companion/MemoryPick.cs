namespace AquilaLocal.Companion;

/// <summary>
/// Chooses which of her long-term memories are pinned in her prompt when they don't all fit its share.
/// It used to drop the oldest first, so the things she learned earliest (often the most basic facts about
/// you and her) were the first to go. Now:
/// <list type="number">
/// <item>Her seed memories and her latest "Where things stand" are always kept.</item>
/// <item>The rest are ranked by how much they have to do with what you've been talking about lately,
/// how recent they are, and a small lean towards facts, and taken best first until the share is full.</item>
/// </list>
/// The ones left out aren't lost: the runtime brings back those that match a new message, on that message.
/// Shown in their usual order, so the block reads the same as before.
/// </summary>
public static class MemoryPick
{
    public const string WhereThingsStand = "Where things stand:";

    public const double RelevanceWeight = 0.6;
    public const double RecencyWeight = 0.3;
    public const double FactLean = 0.1;

    /// <param name="query">Lazily embeds the recent conversation (only asked for when not everything fits); may return null.</param>
    /// <param name="vectorOf">Embeds one memory (the runtime caches these).</param>
    /// <param name="perEntry">Extra tokens each shown memory costs (the date in front of it).</param>
    public static List<MemoryEntry> Choose(IReadOnlyList<MemoryEntry> active, int maxTokens, Func<float[]?>? query, Func<MemoryEntry, float[]> vectorOf, int perEntry = 0)
    {
        if (Fits(active, maxTokens, perEntry))
        {
            return active.ToList();
        }
        var chosen = new HashSet<long>();
        MemoryEntry? standing = active.Where(e => e.Layer == MemoryLayers.Hooks && e.Text.TrimStart().StartsWith(WhereThingsStand, StringComparison.OrdinalIgnoreCase))
            .OrderByDescending(e => e.At).ThenByDescending(e => e.Id).FirstOrDefault();
        if (standing != null)
        {
            chosen.Add(standing.Id);
        }
        foreach (MemoryEntry e in active.Where(e => e.Author == MemoryAuthors.Seed))
        {
            chosen.Add(e.Id);
        }
        // Seeds alone too big (they're capped at setup, so only with a tiny window): keep what fits of them.
        if (!Fits(active.Where(e => chosen.Contains(e.Id)).ToList(), maxTokens, perEntry))
        {
            chosen.Clear();
            if (standing != null)
            {
                chosen.Add(standing.Id);
            }
        }
        float[]? q = query?.Invoke();
        List<MemoryEntry> byAge = active.OrderBy(e => e.At).ThenBy(e => e.Id).ToList();
        var rank = new Dictionary<long, double>();
        for (int i = 0; i < byAge.Count; i++)
        {
            MemoryEntry e = byAge[i];
            double recency = byAge.Count == 1 ? 1 : (double)i / (byAge.Count - 1);
            double relevance = q == null ? 0 : Math.Max(0, VectorMemory.Cosine(q, vectorOf(e)));
            rank[e.Id] = RelevanceWeight * relevance + RecencyWeight * recency + (e.Layer == MemoryLayers.Facts ? FactLean : 0);
        }
        int used = TokenEstimate.Of(Render(active.Where(e => chosen.Contains(e.Id)).ToList())) + perEntry * chosen.Count;
        // Layer headings ("Facts:", …) are counted once up front, so each item is just its own line.
        foreach (MemoryEntry e in active.Where(e => !chosen.Contains(e.Id)).OrderByDescending(e => rank[e.Id]))
        {
            int cost = TokenEstimate.Of("- " + e.Text.Trim() + "\n") + perEntry;
            if (used + cost > maxTokens - 10)
            {
                continue;
            }
            chosen.Add(e.Id);
            used += cost;
        }
        List<MemoryEntry> result = active.Where(e => chosen.Contains(e.Id)).ToList();
        // Rounding can leave it a hair over: drop the lowest ranked until the block really fits.
        while (result.Count > 0 && !Fits(result, maxTokens, perEntry))
        {
            MemoryEntry worst = result.Where(e => e.Id != standing?.Id).OrderBy(e => rank[e.Id]).FirstOrDefault() ?? result[0];
            result.Remove(worst);
        }
        return result;
    }

    public static bool Fits(IReadOnlyList<MemoryEntry> entries, int maxTokens, int perEntry = 0) => TokenEstimate.Of(Render(entries)) + perEntry * entries.Count <= maxTokens;

    private static string Render(IReadOnlyList<MemoryEntry> entries) => new StateBlock
    {
        Facts = entries.Where(e => e.Layer == MemoryLayers.Facts).Select(e => e.Text).ToList(),
        Feelings = entries.Where(e => e.Layer == MemoryLayers.Feelings).Select(e => e.Text).ToList(),
        Hooks = entries.Where(e => e.Layer == MemoryLayers.Hooks).Select(e => e.Text).ToList()
    }.Render();
}
