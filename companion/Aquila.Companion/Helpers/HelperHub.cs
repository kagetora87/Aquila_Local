using System.Text.Json.Nodes;

namespace AquilaLocal.Companion.Helpers;

/// <summary>A paired helper PC as Aquila remembers it (the code is kept encrypted by the app and given here in plain).</summary>
public sealed record HelperPc(string Id, string Name, string Address, string Code, bool Pictures, bool Chores, bool Voice = true);

/// <summary>A helper lending its card to the pooled model: where its pool server listens and how much it can hold.</summary>
public sealed record PoolMember(string Id, string Name, string Endpoint, long FreeBytes, long TotalBytes);

/// <summary>What Aquila last heard from a helper.</summary>
public sealed record HelperLive(HelperStatus? Status, string Address, DateTimeOffset? Seen, string Problem)
{
    public bool Online => Status != null;
}

/// <summary>
/// Keeps track of the paired helper PCs: finds them on the network (their address can change), asks how they are,
/// and picks one for a job. Every job falls back to the laptop when no helper can take it, so a PC being switched
/// off only ever means "the laptop does it, like before".
/// </summary>
public sealed class HelperHub(Func<IReadOnlyList<HelperPc>> pcs, int discoveryPort = HelperProtocol.DiscoveryPort, int httpPort = HelperProtocol.HttpPort)
{
    private readonly Dictionary<string, HelperLive> live = new();

    private readonly SemaphoreSlim refreshing = new(1, 1);

    /// <summary>Something about a helper changed (status, address, problem).</summary>
    public event Action? Changed;

    /// <summary>A helper answered from a new address; the app saves it so it's found faster next time.</summary>
    public event Action<string, string>? Moved;

    public HelperLive? Live(string id)
    {
        lock (live)
        {
            return live.TryGetValue(id, out HelperLive? l) ? l : null;
        }
    }

    public HelperClient Client(HelperPc pc, string? address = null) => new(address ?? Live(pc.Id)?.Address ?? pc.Address, pc.Code, httpPort);

    private volatile string[] lending = Array.Empty<string>();

    /// <summary>
    /// The helpers whose cards the running model is using. They are kept lending (each refresh doubles as the
    /// "Aquila is still here" ping); any other helper that is still lending is told to stop and do its own jobs.
    /// </summary>
    public IReadOnlyCollection<string> Lending
    {
        get => lending;
        set => lending = value.ToArray();
    }

    /// <summary>
    /// Asks every paired helper how it is. Helpers that don't answer at their last address are looked for on the
    /// network.
    /// </summary>
    public async Task RefreshAsync(CancellationToken ct)
    {
        if (!await refreshing.WaitAsync(0, ct))
        {
            return;
        }
        try
        {
            IReadOnlyList<HelperPc> list = pcs();
            if (list.Count == 0)
            {
                return;
            }
            List<(HelperHello Hello, string Address)>? found = null;
            foreach (HelperPc pc in list)
            {
                string address = Live(pc.Id)?.Address is { Length: > 0 } a ? a : pc.Address;
                (HelperStatus? status, string problem) = address.Length > 0 ? await TryStatus(pc, address, ct) : (null, "not found yet");
                if (status == null || status.Id != pc.Id)
                {
                    found ??= await HelperClient.DiscoverAsync(TimeSpan.FromSeconds(2), ct, discoveryPort);
                    var hit = found.FirstOrDefault(f => f.Hello.Id == pc.Id);
                    if (hit.Address != null && hit.Address != address)
                    {
                        address = hit.Address;
                        (status, problem) = await TryStatus(pc, address, ct);
                        if (status != null)
                        {
                            Moved?.Invoke(pc.Id, address);
                        }
                    }
                    else if (status != null)
                    {
                        // Something else answers at the old address now.
                        status = null;
                        problem = "a different PC answers at " + address;
                    }
                }
                if (status != null)
                {
                    try
                    {
                        using HelperClient c = Client(pc, address);
                        bool keep = lending.Contains(pc.Id);
                        if (keep && status.EngineReady)
                        {
                            await c.PoolStartAsync(ct);
                            status = status with { Pooling = true };
                        }
                        else if (!keep && status.Pooling)
                        {
                            await c.PoolStopAsync(ct);
                            status = status with { Pooling = false };
                        }
                    }
                    catch (HelperException ex)
                    {
                        problem = ex.Message;
                    }
                }
                lock (live)
                {
                    live[pc.Id] = new HelperLive(status, address, status != null ? DateTimeOffset.Now : Live(pc.Id)?.Seen, status != null ? problem : (problem.Length > 0 ? problem : "not answering"));
                }
            }
            Changed?.Invoke();
        }
        finally
        {
            refreshing.Release();
        }
    }

    private async Task<(HelperStatus?, string)> TryStatus(HelperPc pc, string address, CancellationToken ct)
    {
        try
        {
            using HelperClient c = Client(pc, address);
            return (await c.StatusAsync(ct, TimeSpan.FromSeconds(4)), "");
        }
        catch (HelperException ex)
        {
            return (null, ex.WrongCode ? "the pairing code was refused (pair it again)" : "not answering");
        }
    }

    private IEnumerable<(HelperPc Pc, HelperLive Live)> Online()
    {
        foreach (HelperPc pc in pcs())
        {
            HelperLive? l = Live(pc.Id);
            if (l?.Status != null && l.Status.Version == HelperProtocol.Version)
            {
                yield return (pc, l);
            }
        }
    }

    /// <summary>The helper to draw a picture with this model, or null (the laptop draws it).</summary>
    public HelperPc? PictureHelper(string model) => Online()
        .Where(x => x.Pc.Pictures && !x.Live.Status!.Pooling && x.Live.Status.PictureModels.Contains(model))
        .OrderByDescending(x => x.Live.Status!.VramBytes)
        .Select(x => x.Pc)
        .FirstOrDefault();

    /// <summary>The helper that makes her voice, or null (the laptop does). Only one that has her voice runtime.</summary>
    public HelperPc? VoiceHelper() => Online()
        .Where(x => x.Pc.Voice && !x.Live.Status!.Pooling && x.Live.Status.VoiceReady)
        .OrderByDescending(x => x.Live.Status!.VoiceLoaded)
        .ThenByDescending(x => x.Live.Status!.VramBytes)
        .Select(x => x.Pc)
        .FirstOrDefault();

    /// <summary>The helper for background chores, or null (the laptop does them on its second slot).</summary>
    public HelperPc? ChoresHelper() => Online()
        .Where(x => x.Pc.Chores && !x.Live.Status!.Pooling && x.Live.Status.EngineReady && x.Live.Status.ChoresModel.Length > 0
            && x.Live.Status.Files.Any(f => f.Path == x.Live.Status.ChoresModel))
        .OrderBy(x => x.Live.Status!.Busy.Length)
        .ThenByDescending(x => x.Live.Status!.VramBytes)
        .Select(x => x.Pc)
        .FirstOrDefault();

    /// <summary>
    /// Sends a background chat request to a helper. Null when no helper can take it or the helper failed (the caller
    /// then asks the laptop). Cancellation by the caller is passed on.
    /// </summary>
    public async Task<HttpResponseMessage?> TryChoresAsync(JsonObject payload, bool stream, CancellationToken ct)
    {
        HelperPc? pc = ChoresHelper();
        if (pc == null)
        {
            return null;
        }
        try
        {
            using HelperClient c = Client(pc);
            HttpResponseMessage r = await c.ChatAsync(payload, stream, ct);
            ChoresDone?.Invoke(pc.Name, "");
            return r;
        }
        catch (HelperException ex)
        {
            ChoresDone?.Invoke(pc.Name, ex.Message);
            if (ex.Status == 0 || ex.Status == 503)
            {
                MarkDown(pc.Id, ex.Message);
            }
            return null;
        }
    }

    /// <summary>Reports each chore a helper took: its name and, when it failed, why (empty when it went fine).</summary>
    public event Action<string, string>? ChoresDone;

    /// <summary>Forget a helper's status until the next refresh, so jobs stop going to it at once.</summary>
    public void MarkDown(string id, string problem)
    {
        lock (live)
        {
            if (live.TryGetValue(id, out HelperLive? l))
            {
                live[id] = l with { Status = null, Problem = problem };
            }
        }
        Changed?.Invoke();
    }

    /// <summary>
    /// Asks every reachable helper to lend its card for a pooled model, right now (a helper switched off since the
    /// last refresh is simply left out). The laptop stays the first device; helpers follow, biggest card first.
    /// </summary>
    public async Task<IReadOnlyList<PoolMember>> PoolMembersAsync(CancellationToken ct)
    {
        await RefreshAsync(ct);
        var members = new List<PoolMember>();
        foreach ((HelperPc pc, HelperLive l) in Online().ToList())
        {
            if (!l.Status!.EngineReady)
            {
                continue;
            }
            try
            {
                using HelperClient c = Client(pc, l.Address);
                PoolReply reply = await c.PoolStartAsync(ct);
                string host = l.Address.Contains(':') ? "[" + l.Address + "]" : l.Address;
                members.Add(new PoolMember(pc.Id, pc.Name, host + ":" + reply.Port, reply.VramFreeBytes, reply.VramBytes));
                lock (live)
                {
                    live[pc.Id] = l with { Status = l.Status with { Pooling = true } };
                }
            }
            catch (HelperException ex)
            {
                MarkDown(pc.Id, ex.Message);
            }
        }
        Lending = members.Select(m => m.Id).ToList();
        Changed?.Invoke();
        return members.OrderByDescending(m => m.TotalBytes).ToList();
    }

    /// <summary>Tells every helper still lending its card to stop (the pooled model was unloaded or pooling switched off).</summary>
    public async Task StopPoolingAsync(CancellationToken ct)
    {
        Lending = Array.Empty<string>();
        foreach ((HelperPc pc, HelperLive l) in Online().ToList())
        {
            if (l.Status!.Pooling)
            {
                try
                {
                    using HelperClient c = Client(pc, l.Address);
                    await c.PoolStopAsync(ct);
                }
                catch (HelperException)
                {
                }
            }
        }
        await RefreshAsync(ct);
    }
}
