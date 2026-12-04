using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using AquilaHelper;
using AquilaLocal.Companion.Helpers;
using Microsoft.AspNetCore.Server.Kestrel.Core;

// Aquila Helper: lends this PC's graphics card to Aquila on the laptop. It answers on the home network only,
// and every job needs the pairing code shown below.

string root = Environment.GetEnvironmentVariable("AQUILA_HELPER_ROOT") is { Length: > 0 } r ? Path.GetFullPath(r) : AppContext.BaseDirectory;
int port = int.TryParse(Environment.GetEnvironmentVariable("AQUILA_HELPER_PORT"), out int p) ? p : HelperProtocol.HttpPort;
int discoveryPort = int.TryParse(Environment.GetEnvironmentVariable("AQUILA_HELPER_DISCOVERY_PORT"), out int dp) ? dp : HelperProtocol.DiscoveryPort;
int poolPort = int.TryParse(Environment.GetEnvironmentVariable("AQUILA_HELPER_POOL_PORT"), out int pp) ? pp : HelperProtocol.PoolPort;
Directory.CreateDirectory(root);

var log = new Log(Path.Combine(root, "helper.log"));
var config = HelperConfig.LoadOrCreate(Path.Combine(root, "helper.json"));
if (args.Contains("--new-code"))
{
    config.Code = HelperProtocol.NewCode();
    config.Save();
}
var gpu = new Gpu();
var engines = new Engines(root, log);
var jobs = new Jobs(root, config, gpu, engines, log, poolPort);

try
{
    Console.OutputEncoding = System.Text.Encoding.UTF8;
    Console.Title = "Aquila Helper";
}
catch (Exception ex) when (ex is IOException || ex is PlatformNotSupportedException)
{
}
GpuInfo card = gpu.Read();
Console.WriteLine();
Console.WriteLine("  Aquila Helper " + typeof(Jobs).Assembly.GetName().Version?.ToString(3));
Console.WriteLine("  ------------------------------------------------------------");
Console.WriteLine($"  This PC:       {config.Name}");
Console.WriteLine($"  Graphics card: {(card.Name.Length > 0 ? $"{card.Name} ({card.TotalBytes / (double)(1L << 30):0} GB)" : "none found (Aquila can't use this PC without an NVIDIA card)")}");
Console.WriteLine();
Console.WriteLine($"  Pairing code:  {config.Code}");
Console.WriteLine();
Console.WriteLine("  In Aquila on your main computer, open Settings > Other PCs,");
Console.WriteLine("  pick this PC and type the pairing code above.");
Console.WriteLine("  Leave this window open (you can minimise it).");
Console.WriteLine("  ------------------------------------------------------------");
Console.WriteLine();
log.Write("Started. Folder " + root);
if (PortFree(port))
{
    // Not a second copy of the helper: end anything an earlier helper left running from this folder.
    int leftovers = ChildProcesses.EndLeftovers(root);
    if (leftovers > 0)
    {
        log.Write($"Ended {leftovers} program(s) an earlier helper left running (they were holding graphics memory).");
    }
}

engines.StartDownload();

var builder = WebApplication.CreateSlimBuilder(new WebApplicationOptions { Args = args, ContentRootPath = root });
builder.Logging.ClearProviders();
builder.WebHost.ConfigureKestrel(k =>
{
    k.Listen(IPAddress.Any, port);
    k.Limits.MaxRequestBodySize = null;
    k.Limits.MinRequestBodyDataRate = new MinDataRate(1, TimeSpan.FromSeconds(60));
    k.Limits.KeepAliveTimeout = TimeSpan.FromMinutes(5);
    k.Limits.RequestHeadersTimeout = TimeSpan.FromSeconds(30);
});
WebApplication app = builder.Build();

var guard = new Guard(config, log);
app.Use(async (ctx, next) =>
{
    if (ctx.Request.Path == "/hello" || guard.Allowed(ctx))
    {
        await next();
        return;
    }
    ctx.Response.StatusCode = 401;
    await ctx.Response.WriteAsync("Wrong or missing pairing code.");
});

app.MapGet("/hello", () => Results.Json(jobs.Hello(), HelperClient.Json));
app.MapGet("/status", () => Results.Json(jobs.Status(), HelperClient.Json));
app.MapGet("/files/partial", (string path) => jobs.PartialBytes(path) is long b ? Results.Json(new { bytes = b }) : Results.BadRequest("Not a helper file path."));
app.MapPut("/files", async (HttpContext ctx, string path, long offset, long total) => await jobs.ReceiveFileAsync(ctx, path, offset, total));
// Each handler takes a CancellationToken too: a lambda of HttpContext alone would be taken as a raw request
// delegate and its result never written.
app.MapPost("/chores/config", async (HttpContext ctx, CancellationToken _) =>
{
    ChoresConfig? c = await ctx.Request.ReadFromJsonAsync<ChoresConfig>(HelperClient.Json, ctx.RequestAborted);
    return c == null ? Results.BadRequest() : jobs.SetChores(c);
});
app.MapPost("/chores/v1/chat/completions", async (HttpContext ctx, CancellationToken _) => await jobs.ChatAsync(ctx));
app.MapPost("/picture", async (HttpContext ctx, CancellationToken _) => await jobs.PictureAsync(ctx));
app.MapPost("/voice/install", async (CancellationToken ct) => await jobs.InstallVoiceAsync(ct));
app.MapPost("/voice/speak", async (HttpContext ctx, CancellationToken _) => await jobs.SpeakAsync(ctx));
app.MapPost("/pool/start", async (CancellationToken ct) => await jobs.PoolStartAsync(ct));
app.MapPost("/pool/stop", () => jobs.PoolStop("Aquila asked"));

using var stopping = new CancellationTokenSource();
_ = Task.Run(() => Discovery.AnswerAsync(discoveryPort, jobs, log, stopping.Token));
_ = Task.Run(() => jobs.HousekeepingAsync(stopping.Token));

try
{
    await app.RunAsync();
}
catch (IOException ex)
{
    Console.WriteLine("  Couldn't start: " + ex.Message);
    Console.WriteLine("  Is Aquila Helper already running? Look for another window.");
    log.Write("Couldn't start: " + ex.Message);
    if (!Console.IsInputRedirected)
    {
        Console.WriteLine("  Press Enter to close.");
        Console.ReadLine();
    }
}
finally
{
    stopping.Cancel();
    jobs.StopAll();
}

static bool PortFree(int port)
{
    try
    {
        var l = new System.Net.Sockets.TcpListener(IPAddress.Any, port);
        l.Start();
        l.Stop();
        return true;
    }
    catch (System.Net.Sockets.SocketException)
    {
        return false;
    }
}

namespace AquilaHelper
{
    /// <summary>Answers Aquila's "any helpers here?" shout with this helper's hello.</summary>
    internal static class Discovery
    {
        public static async Task AnswerAsync(int port, Jobs jobs, Log log, CancellationToken ct)
        {
            UdpClient udp;
            try
            {
                udp = new UdpClient(new IPEndPoint(IPAddress.Any, port)) { EnableBroadcast = true };
            }
            catch (SocketException ex)
            {
                log.Write("Can't listen for Aquila's search on port " + port + ": " + ex.Message + ". Aquila can still add this PC by name.");
                return;
            }
            using (udp)
            {
                while (!ct.IsCancellationRequested)
                {
                    try
                    {
                        UdpReceiveResult r = await udp.ReceiveAsync(ct);
                        if (Encoding.UTF8.GetString(r.Buffer).Trim() != HelperProtocol.Probe)
                        {
                            continue;
                        }
                        byte[] answer = JsonSerializer.SerializeToUtf8Bytes(jobs.Hello(), HelperClient.Json);
                        await udp.SendAsync(answer, answer.Length, r.RemoteEndPoint);
                    }
                    catch (OperationCanceledException)
                    {
                        return;
                    }
                    catch (SocketException)
                    {
                        await Task.Delay(500, ct).ContinueWith(_ => { });
                    }
                }
            }
        }
    }

    /// <summary>Checks the pairing code on every request, and slows down anyone guessing.</summary>
    internal sealed class Guard(HelperConfig config, Log log)
    {
        private readonly Queue<DateTime> failures = new();

        public bool Allowed(HttpContext ctx)
        {
            string header = ctx.Request.Headers.Authorization.ToString();
            string code = header.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase) ? header[7..] : "";
            lock (failures)
            {
                while (failures.Count > 0 && DateTime.UtcNow - failures.Peek() > TimeSpan.FromMinutes(10))
                {
                    failures.Dequeue();
                }
                if (failures.Count >= 30)
                {
                    return false;
                }
                if (HelperProtocol.SameCode(code, config.Code))
                {
                    return true;
                }
                failures.Enqueue(DateTime.UtcNow);
                if (failures.Count == 30)
                {
                    log.Write("Too many wrong pairing codes from " + ctx.Connection.RemoteIpAddress + "; refusing everyone for a few minutes.");
                }
                return false;
            }
        }
    }

    /// <summary>Writes to the window and to helper.log.</summary>
    internal sealed class Log(string path)
    {
        private readonly object gate = new();

        public void Write(string line)
        {
            string stamped = $"{DateTime.Now:HH:mm:ss}  {line}";
            lock (gate)
            {
                Console.WriteLine("  " + stamped);
                try
                {
                    if (File.Exists(path) && new FileInfo(path).Length > 2_000_000)
                    {
                        File.Move(path, path + ".previous", overwrite: true);
                    }
                    File.AppendAllText(path, $"{DateTime.Now:yyyy-MM-dd} {stamped}{Environment.NewLine}");
                }
                catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
                {
                }
            }
        }
    }

    /// <summary>helper.json: who this helper is, its pairing code, and the chores model Aquila chose.</summary>
    internal sealed class HelperConfig
    {
        public string Id { get; set; } = "";

        public string Code { get; set; } = "";

        public string Name { get; set; } = "";

        public ChoresConfig? Chores { get; set; }

        [System.Text.Json.Serialization.JsonIgnore]
        public string FilePath { get; private set; } = "";

        public static HelperConfig LoadOrCreate(string path)
        {
            HelperConfig? c = null;
            try
            {
                if (File.Exists(path))
                {
                    c = JsonSerializer.Deserialize<HelperConfig>(File.ReadAllText(path), HelperClient.Json);
                }
            }
            catch (Exception ex) when (ex is JsonException || ex is IOException)
            {
                File.Copy(path, path + ".broken", overwrite: true);
            }
            c ??= new HelperConfig();
            c.FilePath = path;
            bool changed = false;
            if (c.Id.Length == 0)
            {
                c.Id = Guid.NewGuid().ToString("N");
                changed = true;
            }
            if (HelperProtocol.NormalizeCode(c.Code).Length < 8)
            {
                c.Code = HelperProtocol.NewCode();
                changed = true;
            }
            if (c.Name.Length == 0)
            {
                c.Name = Environment.MachineName;
                changed = true;
            }
            if (changed)
            {
                c.Save();
            }
            return c;
        }

        public void Save()
        {
            string tmp = FilePath + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(this, new JsonSerializerOptions(HelperClient.Json) { WriteIndented = true }));
            File.Move(tmp, FilePath, overwrite: true);
        }
    }
}
