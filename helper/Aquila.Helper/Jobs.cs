using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using AquilaLocal.Companion;
using AquilaLocal.Companion.Helpers;
using AquilaLocal.Companion.Pictures;

namespace AquilaHelper;

/// <summary>
/// The work this PC does for Aquila: holding copied files, the background-chores model, pictures, and lending the
/// card to a pooled model. One kind of work holds the card at a time: pooling puts chores and pictures aside, and a
/// picture unloads the chores model first (it reloads by itself when the next chore comes).
/// </summary>
internal sealed partial class Jobs(string root, HelperConfig config, Gpu gpu, Engines engines, Log log, int poolPort)
{
    /// <summary>The chores model is unloaded after this long without work, so the card is free for this PC's own use.</summary>
    private static readonly TimeSpan ChoresIdle = TimeSpan.FromMinutes(10);

    /// <summary>The pool server is stopped when Aquila hasn't checked in for this long (Aquila closed or the laptop slept).</summary>
    private static readonly TimeSpan PoolIdle = TimeSpan.FromMinutes(15);

    private readonly SemaphoreSlim card = new(1, 1);

    private readonly object gate = new();

    private Process? chores;

    private int choresPort;

    private string choresKey = "";

    private string choresLoaded = "";

    private DateTime choresUsed = DateTime.UtcNow;

    private Process? pool;

    private DateTime poolSeen;

    private volatile string busy = "";

    private GpuInfo? cardInfo;

    private DateTime cardRead;

    private GpuInfo Card()
    {
        if (cardInfo == null || DateTime.UtcNow - cardRead > TimeSpan.FromSeconds(10))
        {
            cardInfo = gpu.Read();
            cardRead = DateTime.UtcNow;
        }
        return cardInfo;
    }

    public HelperHello Hello()
    {
        GpuInfo g = Card();
        return new HelperHello(config.Id, config.Name, HelperProtocol.Version, g.Name, g.TotalBytes);
    }

    public HelperStatus Status()
    {
        GpuInfo g = Card();
        var kit = new PictureKit(root);
        List<string> pictures = PictureModels.All.Select(m => m.Key).Where(m => kit.Check(m).Ready).ToList();
        return new HelperStatus(config.Id, config.Name, HelperProtocol.Version, g.Name, g.TotalBytes, g.FreeBytes, g.Driver,
            engines.Ready, engines.Problem, Files(), pictures, config.Chores?.Model ?? "", config.Chores?.Context ?? 0,
            ChoresRunning, PoolRunning, busy, VoiceReady, VoiceRunning, CanVoice: true);
    }

    private bool ChoresRunning
    {
        get
        {
            lock (gate)
            {
                return chores is { HasExited: false };
            }
        }
    }

    private bool PoolRunning
    {
        get
        {
            lock (gate)
            {
                return pool is { HasExited: false };
            }
        }
    }

    private List<HelperFile> Files()
    {
        var list = new List<HelperFile>();
        foreach (string top in HelperProtocol.FileRoots)
        {
            string dir = Path.Combine(root, top);
            if (!Directory.Exists(dir))
            {
                continue;
            }
            foreach (string f in Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories))
            {
                if (f.EndsWith(".part", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }
                string rel = Path.GetRelativePath(root, f).Replace('\\', '/');
                list.Add(new HelperFile(rel, new FileInfo(f).Length));
            }
        }
        return list;
    }

    private string? Local(string path)
    {
        string? safe = HelperProtocol.SafeRelative(path);
        if (safe == null)
        {
            return null;
        }
        string full = Path.GetFullPath(Path.Combine(root, safe.Replace('/', Path.DirectorySeparatorChar)));
        string top = Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        return full.StartsWith(top, StringComparison.Ordinal) ? full : null;
    }

    /// <summary>How many bytes of a file are here (the finished file, or the copy in progress).</summary>
    public long? PartialBytes(string path)
    {
        string? local = Local(path);
        if (local == null)
        {
            return null;
        }
        if (File.Exists(local + ".part"))
        {
            return new FileInfo(local + ".part").Length;
        }
        return File.Exists(local) ? new FileInfo(local).Length : 0;
    }

    /// <summary>Receives (part of) a file. The finished file replaces the old one only when every byte has arrived.</summary>
    public async Task<IResult> ReceiveFileAsync(HttpContext ctx, string path, long offset, long total)
    {
        string? local = Local(path);
        if (local == null || offset < 0 || total < 0 || offset > total)
        {
            return Results.BadRequest("Not a helper file path.");
        }
        Directory.CreateDirectory(Path.GetDirectoryName(local)!);
        string part = local + ".part";
        if (offset == 0 && !File.Exists(part) && File.Exists(local) && new FileInfo(local).Length == total && total > 0)
        {
            // Already here in full (Aquila asked for 0 because it went by the finished file).
            return Results.Ok();
        }
        long have = File.Exists(part) ? new FileInfo(part).Length : 0;
        if (have != offset)
        {
            if (offset == 0)
            {
                File.Delete(part);
            }
            else
            {
                return Results.Conflict(new { bytes = have });
            }
        }
        if (offset == 0)
        {
            log.Write($"Receiving {path} ({HelperSetup.Size(total)})…");
        }
        else
        {
            log.Write($"Carrying on with {path} from {HelperSetup.Size(offset)}…");
        }
        try
        {
            await using (var to = new FileStream(part, FileMode.Append, FileAccess.Write, FileShare.None, 1 << 20, useAsync: true))
            {
                byte[] buffer = new byte[1 << 20];
                long done = offset;
                int n;
                while ((n = await ctx.Request.Body.ReadAsync(buffer, ctx.RequestAborted)) > 0)
                {
                    if (done + n > total)
                    {
                        return Results.BadRequest("More bytes than the file has.");
                    }
                    await to.WriteAsync(buffer.AsMemory(0, n), ctx.RequestAborted);
                    done += n;
                }
            }
        }
        catch (Exception ex) when (ex is IOException || ex is OperationCanceledException || ex is BadHttpRequestException)
        {
            log.Write($"The copy of {path} stopped at {HelperSetup.Size(PartialBytes(path) ?? 0)}; it will carry on next time.");
            return Results.StatusCode(499);
        }
        long now = new FileInfo(part).Length;
        if (now != total)
        {
            return Results.Conflict(new { bytes = now });
        }
        if (path.StartsWith("llm/", StringComparison.Ordinal) || path.StartsWith("sd/", StringComparison.Ordinal))
        {
            // The file may be in use by a running engine.
            StopChores("a new file arrived");
        }
        File.Move(part, local, overwrite: true);
        log.Write($"Got {path}.");
        return Results.Ok();
    }

    public IResult SetChores(ChoresConfig c)
    {
        if (HelperProtocol.SafeRelative(c.Model) is not { } safe || !safe.StartsWith("llm/", StringComparison.Ordinal) || c.Context < 2048 || c.Context > 262144)
        {
            return Results.BadRequest("Choose a model in the llm folder and a context of 2,048 to 262,144.");
        }
        config.Chores = c with { Model = safe };
        config.Save();
        if (choresLoaded != safe)
        {
            StopChores("the chores model changed");
        }
        log.Write($"Background chores will use {Path.GetFileName(safe)}.");
        return Results.Ok();
    }

    /// <summary>Passes one chat request to the chores model (loading it first if needed) and streams its answer back.</summary>
    public async Task<IResult> ChatAsync(HttpContext ctx)
    {
        if (PoolRunning)
        {
            return Results.Problem("This PC is lending its card to the pooled model right now.", statusCode: 503);
        }
        if (config.Chores == null)
        {
            return Results.Problem("Aquila hasn't set up background chores on this PC yet.", statusCode: 409);
        }
        string body;
        using (var reader = new StreamReader(ctx.Request.Body, Encoding.UTF8))
        {
            body = await reader.ReadToEndAsync(ctx.RequestAborted);
        }
        JsonObject? payload;
        try
        {
            payload = JsonNode.Parse(body) as JsonObject;
        }
        catch (JsonException)
        {
            payload = null;
        }
        if (payload == null)
        {
            return Results.BadRequest("Not a chat request.");
        }
        payload.Remove("id_slot");
        payload["model"] = "chores";
        bool stream = payload["stream"]?.GetValue<bool>() == true;
        int port;
        string key;
        try
        {
            (port, key) = await EnsureChoresAsync(ctx.RequestAborted);
        }
        catch (IOException ex)
        {
            return Results.Problem(ex.Message, statusCode: 503);
        }
        busy = "chores";
        try
        {
            using var http = new HttpClient(new SocketsHttpHandler { UseProxy = false }) { Timeout = Timeout.InfiniteTimeSpan };
            http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", key);
            using var request = new HttpRequestMessage(HttpMethod.Post, $"http://127.0.0.1:{port}/v1/chat/completions")
            {
                Content = new StringContent(payload.ToJsonString(), Encoding.UTF8, "application/json")
            };
            using HttpResponseMessage r = await http.SendAsync(request, stream ? HttpCompletionOption.ResponseHeadersRead : HttpCompletionOption.ResponseContentRead, ctx.RequestAborted);
            ctx.Response.StatusCode = (int)r.StatusCode;
            ctx.Response.ContentType = r.Content.Headers.ContentType?.ToString() ?? "application/json";
            await using Stream from = await r.Content.ReadAsStreamAsync(ctx.RequestAborted);
            byte[] buffer = new byte[16384];
            int n;
            while ((n = await from.ReadAsync(buffer, ctx.RequestAborted)) > 0)
            {
                await ctx.Response.Body.WriteAsync(buffer.AsMemory(0, n), ctx.RequestAborted);
                if (stream)
                {
                    await ctx.Response.Body.FlushAsync(ctx.RequestAborted);
                }
            }
            return Results.Empty;
        }
        catch (HttpRequestException ex)
        {
            StopChores("it stopped answering");
            return Results.Problem("The chores model stopped answering: " + ex.Message, statusCode: 503);
        }
        finally
        {
            choresUsed = DateTime.UtcNow;
            busy = "";
        }
    }

    private async Task<(int Port, string Key)> EnsureChoresAsync(CancellationToken ct)
    {
        await card.WaitAsync(ct);
        try
        {
            ChoresConfig c = config.Chores!;
            lock (gate)
            {
                if (chores is { HasExited: false } && choresLoaded == c.Model)
                {
                    choresUsed = DateTime.UtcNow;
                    return (choresPort, choresKey);
                }
            }
            StopChores("");
            string? model = Local(c.Model);
            if (model == null || !File.Exists(model))
            {
                throw new IOException("The chores model (" + c.Model + ") hasn't been copied to this PC yet.");
            }
            string exe = engines.Server ?? throw new IOException(engines.Problem.Length > 0 ? engines.Problem : "The engine isn't ready yet.");
            int p = FreePort();
            string key = Convert.ToHexString(RandomNumberGenerator.GetBytes(24));
            var info = new ProcessStartInfo(exe)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                WorkingDirectory = Path.GetDirectoryName(exe)!,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            };
            foreach (string a in new[]
            {
                "--model", model, "--alias", "chores", "--host", "127.0.0.1", "--port", p.ToString(),
                "--ctx-size", c.Context.ToString(), "--parallel", "1", "--jinja", "--reasoning-format", "deepseek",
                "--flash-attn", "on", "--cache-type-k", "q8_0", "--cache-type-v", "q8_0", "--no-webui",
                // Keep a little more room than usual: this card also drives this PC's screen.
                "--fit-target", "1536"
            })
            {
                info.ArgumentList.Add(a);
            }
            foreach (string k in info.Environment.Keys.Where(k => k.StartsWith("LLAMA_ARG_", StringComparison.OrdinalIgnoreCase)).ToList())
            {
                info.Environment.Remove(k);
            }
            info.Environment["LLAMA_API_KEY"] = key;
            log.Write("Loading the chores model (" + Path.GetFileName(model) + ")…");
            Process proc = Process.Start(info) ?? throw new IOException("The engine didn't start.");
            ChildProcesses.Tie(proc);
            var tail = new Queue<string>();
            void Keep(string? line)
            {
                if (string.IsNullOrWhiteSpace(line))
                {
                    return;
                }
                lock (tail)
                {
                    tail.Enqueue(line);
                    while (tail.Count > 12)
                    {
                        tail.Dequeue();
                    }
                }
            }
            proc.OutputDataReceived += (_, e) => Keep(e.Data);
            proc.ErrorDataReceived += (_, e) => Keep(e.Data);
            proc.BeginOutputReadLine();
            proc.BeginErrorReadLine();
            lock (gate)
            {
                chores = proc;
                choresPort = p;
                choresKey = key;
                choresLoaded = c.Model;
            }
            using var http = new HttpClient(new SocketsHttpHandler { UseProxy = false }) { Timeout = TimeSpan.FromSeconds(3) };
            http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", key);
            var watch = Stopwatch.StartNew();
            while (watch.Elapsed < TimeSpan.FromMinutes(4))
            {
                ct.ThrowIfCancellationRequested();
                if (proc.HasExited)
                {
                    string said;
                    lock (tail)
                    {
                        said = string.Join(" | ", tail);
                    }
                    StopChores("");
                    log.Write("The chores model failed to load: " + said);
                    throw new IOException("The chores model failed to load on this PC: " + said);
                }
                try
                {
                    using HttpResponseMessage r = await http.GetAsync($"http://127.0.0.1:{p}/health", ct);
                    if (r.IsSuccessStatusCode)
                    {
                        log.Write("Chores model ready.");
                        choresUsed = DateTime.UtcNow;
                        return (p, key);
                    }
                }
                catch (Exception ex) when (ex is HttpRequestException || (ex is TaskCanceledException && !ct.IsCancellationRequested))
                {
                }
                await Task.Delay(400, ct);
            }
            StopChores("");
            throw new IOException("The chores model took more than four minutes to load.");
        }
        finally
        {
            card.Release();
        }
    }

    private void StopChores(string why)
    {
        Process? p;
        lock (gate)
        {
            p = chores;
            chores = null;
            choresLoaded = "";
        }
        if (p == null)
        {
            return;
        }
        Kill(p);
        if (why.Length > 0)
        {
            log.Write("Unloaded the chores model (" + why + ").");
        }
    }

    /// <summary>Draws one picture and streams progress, then the PNG, as JSON lines.</summary>
    public async Task<IResult> PictureAsync(HttpContext ctx)
    {
        PictureOrder? order;
        try
        {
            order = await ctx.Request.ReadFromJsonAsync<PictureOrder>(HelperClient.Json, ctx.RequestAborted);
        }
        catch (JsonException)
        {
            order = null;
        }
        if (order == null)
        {
            return Results.BadRequest("Not a picture order.");
        }
        if (PoolRunning)
        {
            return Results.Problem("This PC is lending its card to the pooled model right now.", statusCode: 503);
        }
        var kit = new PictureKit(root) { AnimeAvoid = order.Avoid, KleinEncoder = KleinEncoders.IsKnown(order.KleinEncoder) ? order.KleinEncoder : KleinEncoders.Standard };
        PictureModelFiles files;
        List<string> args;
        string work = Path.Combine(root, "work", Guid.NewGuid().ToString("N"));
        string output = Path.Combine(work, "picture.png");
        try
        {
            files = kit.Resolve(order.Model);
            Directory.CreateDirectory(work);
            var refs = new List<string>();
            int i = 0;
            foreach (PictureReference r in order.References.Take(PictureCommand.MaxReferences))
            {
                string ext = Path.GetExtension(r.Name).ToLowerInvariant();
                if (!PictureFiles.ReferenceExtensions.Contains(ext))
                {
                    ext = ".png";
                }
                string f = Path.Combine(work, $"ref{i++}{ext}");
                await File.WriteAllBytesAsync(f, Convert.FromBase64String(r.Base64), ctx.RequestAborted);
                refs.Add(f);
            }
            args = PictureCommand.Arguments(files, new PictureJob(order.Prompt, order.Width, order.Height, refs, order.Seed, output), kit.AnimeAvoid);
        }
        catch (Exception ex) when (ex is PersonaConfigException || ex is FormatException)
        {
            TryDelete(work);
            return Results.Problem(ex.Message, statusCode: 409);
        }
        ctx.Response.ContentType = "application/x-ndjson";
        ctx.Response.Headers.CacheControl = "no-store";
        await ctx.Response.StartAsync(ctx.RequestAborted);
        var writeGate = new SemaphoreSlim(1, 1);
        async Task Send(PictureProgress p)
        {
            await writeGate.WaitAsync();
            try
            {
                await ctx.Response.WriteAsync(JsonSerializer.Serialize(p, HelperClient.Json) + "\n");
                await ctx.Response.Body.FlushAsync();
            }
            catch (Exception ex) when (ex is IOException || ex is OperationCanceledException || ex is ObjectDisposedException)
            {
            }
            finally
            {
                writeGate.Release();
            }
        }
        await card.WaitAsync(ctx.RequestAborted);
        busy = "picture";
        try
        {
            StopChores("making room for a picture");
            StopVoice("making room for a picture");
            log.Write($"Drawing a picture ({PictureModels.Label(order.Model)}, {order.Width}×{order.Height})…");
            var watch = Stopwatch.StartNew();
            string error = await RunPictureAsync(files.Engine, kit.EngineFolder, args, output, (s, of) => _ = Send(new PictureProgress(s, of)), ctx.RequestAborted);
            if (error.Length > 0)
            {
                log.Write("The picture failed: " + error.Split('\n')[0]);
                await Send(new PictureProgress(Error: error));
            }
            else
            {
                log.Write($"Picture done in {watch.Elapsed.TotalSeconds:0} s.");
                await Send(new PictureProgress(Png: Convert.ToBase64String(await File.ReadAllBytesAsync(output))));
            }
        }
        catch (OperationCanceledException)
        {
            log.Write("Aquila stopped waiting for the picture.");
        }
        finally
        {
            busy = "";
            card.Release();
            TryDelete(work);
        }
        return Results.Empty;
    }

    private static async Task<string> RunPictureAsync(string engine, string folder, List<string> args, string output, Action<int, int> progress, CancellationToken ct)
    {
        var info = new ProcessStartInfo(engine)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            WorkingDirectory = folder,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8
        };
        foreach (string a in args)
        {
            info.ArgumentList.Add(a);
        }
        var tail = new Queue<string>();
        void Line(string? text)
        {
            if (string.IsNullOrWhiteSpace(text))
            {
                return;
            }
            string shown = System.Text.RegularExpressions.Regex.Replace(text, "\u001b\\[[0-9;?]*[A-Za-z]", "");
            shown = shown.Split('\r', StringSplitOptions.RemoveEmptyEntries).Select(x => x.Trim()).LastOrDefault(x => x.Length > 0) ?? "";
            (int Step, int Of)? p = PictureCommand.Progress(shown);
            if (p.HasValue)
            {
                progress(p.Value.Step, p.Value.Of);
                return;
            }
            if (shown.Length > 0 && !shown.StartsWith('|'))
            {
                lock (tail)
                {
                    tail.Enqueue(shown);
                    while (tail.Count > 8)
                    {
                        tail.Dequeue();
                    }
                }
            }
        }
        using var proc = new Process { StartInfo = info };
        proc.OutputDataReceived += (_, e) => Line(e.Data);
        proc.ErrorDataReceived += (_, e) => Line(e.Data);
        try
        {
            proc.Start();
            ChildProcesses.Tie(proc);
        }
        catch (System.ComponentModel.Win32Exception ex)
        {
            return "The picture engine didn't start on the helper PC: " + ex.Message;
        }
        proc.BeginOutputReadLine();
        proc.BeginErrorReadLine();
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(AquilaLocalPictureLimit);
        try
        {
            await proc.WaitForExitAsync(limit.Token);
        }
        catch (OperationCanceledException)
        {
            Kill(proc);
            if (ct.IsCancellationRequested)
            {
                throw;
            }
            return "The picture took longer than 6 minutes on the helper PC and was stopped.";
        }
        if (proc.ExitCode != 0 || !File.Exists(output))
        {
            string said;
            lock (tail)
            {
                said = string.Join("\n", tail);
            }
            return $"The picture engine on the helper PC failed (exit {proc.ExitCode}):\n{said}";
        }
        return "";
    }

    private static readonly TimeSpan AquilaLocalPictureLimit = TimeSpan.FromMinutes(6);

    /// <summary>Starts lending the card to Aquila's pooled model (idempotent; also Aquila's "still here" ping).</summary>
    public async Task<IResult> PoolStartAsync(CancellationToken ct)
    {
        string? exe = engines.PoolServer;
        if (exe == null)
        {
            return Results.Problem(engines.Problem.Length > 0 ? engines.Problem : "The engine isn't ready yet.", statusCode: 503);
        }
        poolSeen = DateTime.UtcNow;
        if (!PoolRunning)
        {
            await card.WaitAsync(ct);
            try
            {
                StopChores("lending the card to the pooled model");
                StopVoice("lending the card to the pooled model");
                // Only the graphics card is lent: without -d the server would also offer this PC's ordinary memory,
                // which is far too slow for the model's layers. If the card isn't called CUDA0, try without.
                bool started = await StartPoolServerAsync(exe, OperatingSystem.IsWindows() ? "CUDA0" : null, ct)
                    || (OperatingSystem.IsWindows() && await StartPoolServerAsync(exe, null, ct));
                if (!started)
                {
                    return Results.Problem("The pool server didn't start on this PC.", statusCode: 503);
                }
                log.Write("Lending this card to Aquila's pooled model.");
            }
            finally
            {
                card.Release();
            }
        }
        cardInfo = null;
        GpuInfo g = Card();
        return Results.Json(new PoolReply(poolPort, g.FreeBytes, g.TotalBytes), HelperClient.Json);
    }

    private async Task<bool> StartPoolServerAsync(string exe, string? device, CancellationToken ct)
    {
        var info = new ProcessStartInfo(exe)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            WorkingDirectory = Path.GetDirectoryName(exe)!,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };
        // -c keeps a copy of the model's pieces on this PC's disk, so after the first time they don't have to come
        // over Wi-Fi again.
        var args = new List<string> { "-H", "0.0.0.0", "-p", poolPort.ToString(), "-c" };
        if (device != null)
        {
            args.AddRange(new[] { "-d", device });
        }
        foreach (string a in args)
        {
            info.ArgumentList.Add(a);
        }
        info.Environment["LLAMA_CACHE"] = Path.Combine(root, "pool-cache");
        Process proc = Process.Start(info) ?? throw new IOException("The pool server didn't start.");
        ChildProcesses.Tie(proc);
        // Keep the last lines it printed, so a crash during a pooled load says why in the helper's log.
        var said = new Queue<string>();
        void Keep(string? line)
        {
            if (string.IsNullOrWhiteSpace(line))
            {
                return;
            }
            lock (said)
            {
                said.Enqueue(line);
                while (said.Count > 15)
                {
                    said.Dequeue();
                }
            }
        }
        proc.OutputDataReceived += (_, e) => Keep(e.Data);
        proc.ErrorDataReceived += (_, e) => Keep(e.Data);
        proc.EnableRaisingEvents = true;
        proc.Exited += (_, _) =>
        {
            bool expected;
            lock (gate)
            {
                expected = !ReferenceEquals(pool, proc);
            }
            if (!expected)
            {
                string tail;
                lock (said)
                {
                    tail = string.Join("\n", said);
                }
                log.Write("The pool server stopped by itself (exit " + proc.ExitCode + "):\n" + tail);
            }
        };
        proc.BeginOutputReadLine();
        proc.BeginErrorReadLine();
        lock (gate)
        {
            pool = proc;
        }
        var watch = Stopwatch.StartNew();
        while (!await Listening(poolPort))
        {
            if (proc.HasExited || watch.Elapsed > TimeSpan.FromSeconds(30))
            {
                PoolStop("");
                return false;
            }
            await Task.Delay(250, ct);
        }
        return true;
    }

    public IResult PoolStop(string why)
    {
        Process? p;
        lock (gate)
        {
            p = pool;
            pool = null;
        }
        if (p != null)
        {
            Kill(p);
            if (why.Length > 0)
            {
                log.Write("Stopped lending the card (" + why + ").");
            }
        }
        return Results.Ok();
    }

    private static async Task<bool> Listening(int port)
    {
        try
        {
            using var c = new TcpClient();
            using var t = new CancellationTokenSource(500);
            await c.ConnectAsync(IPAddress.Loopback, port, t.Token);
            return true;
        }
        catch (Exception ex) when (ex is SocketException || ex is OperationCanceledException)
        {
            return false;
        }
    }

    /// <summary>Frees the card when nothing has needed it for a while.</summary>
    public async Task HousekeepingAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try
            {
                await Task.Delay(TimeSpan.FromSeconds(30), ct);
            }
            catch (OperationCanceledException)
            {
                return;
            }
            if (ChoresRunning && busy.Length == 0 && DateTime.UtcNow - choresUsed > ChoresIdle)
            {
                StopChores("no chores for 10 minutes");
            }
            if (VoiceRunning && DateTime.UtcNow - voiceUsed > VoiceIdle)
            {
                StopVoice("no speech for 30 minutes");
            }
            if (PoolRunning && DateTime.UtcNow - poolSeen > PoolIdle)
            {
                PoolStop("Aquila hasn't been in touch for 15 minutes");
            }
        }
    }

    public void StopAll()
    {
        StopChores("");
        StopVoice("");
        PoolStop("");
    }

    private static void Kill(Process p)
    {
        try
        {
            if (!p.HasExited)
            {
                p.Kill(entireProcessTree: true);
                p.WaitForExit(5000);
            }
        }
        catch (Exception ex) when (ex is InvalidOperationException || ex is System.ComponentModel.Win32Exception)
        {
        }
        p.Dispose();
    }

    private static int FreePort()
    {
        var l = new TcpListener(IPAddress.Loopback, 0);
        l.Start();
        int p = ((IPEndPoint)l.LocalEndpoint).Port;
        l.Stop();
        return p;
    }

    private static void TryDelete(string dir)
    {
        try
        {
            if (Directory.Exists(dir))
            {
                Directory.Delete(dir, recursive: true);
            }
        }
        catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
        {
        }
    }
}
