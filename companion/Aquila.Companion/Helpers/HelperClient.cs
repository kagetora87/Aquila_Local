using System.Net;
using System.Net.Http.Headers;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace AquilaLocal.Companion.Helpers;

/// <summary>Aquila's side of a conversation with one helper PC. Failures are thrown as <see cref="HelperException"/>.</summary>
public sealed class HelperClient : IDisposable
{
    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    private readonly HttpClient http;

    public HelperClient(string host, string code, int port = HelperProtocol.HttpPort)
    {
        Host = host;
        http = new HttpClient(new SocketsHttpHandler
        {
            UseProxy = false,
            ConnectTimeout = TimeSpan.FromSeconds(3)
        })
        {
            BaseAddress = new Uri($"http://{FormatHost(host)}:{port}/"),
            Timeout = Timeout.InfiniteTimeSpan
        };
        http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", HelperProtocol.NormalizeCode(code));
    }

    public string Host { get; }

    private static string FormatHost(string host) => IPAddress.TryParse(host, out IPAddress? ip) && ip.AddressFamily == AddressFamily.InterNetworkV6 ? "[" + host + "]" : host;

    /// <summary>Asks a helper who it is (no code needed). Null when nothing answers in time.</summary>
    public static async Task<HelperHello?> HelloAsync(string host, CancellationToken ct, int port = HelperProtocol.HttpPort)
    {
        using var client = new HelperClient(host, "", port);
        try
        {
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
            deadline.CancelAfter(TimeSpan.FromSeconds(4));
            return await client.http.GetFromJsonOrNull<HelperHello>("hello", deadline.Token);
        }
        catch (Exception ex) when (ex is HttpRequestException || ex is JsonException || (ex is OperationCanceledException && !ct.IsCancellationRequested))
        {
            return null;
        }
    }

    /// <summary>
    /// Shouts on the home network and collects the helpers that answer within <paramref name="wait"/>, each with the
    /// address it answered from.
    /// </summary>
    public static async Task<List<(HelperHello Hello, string Address)>> DiscoverAsync(TimeSpan wait, CancellationToken ct, int port = HelperProtocol.DiscoveryPort)
    {
        var found = new Dictionary<string, (HelperHello, string)>();
        using var udp = new UdpClient(new IPEndPoint(IPAddress.Any, 0)) { EnableBroadcast = true };
        if (OperatingSystem.IsWindows())
        {
            // Windows quirk: a probe that reaches a computer with no helper (this laptop itself, on the loopback
            // address) comes back as "port unreachable", and the next receive then fails with "connection reset",
            // which ended the search before any helper's answer was read. Turn that report off.
            const int SioUdpConnReset = -1744830452;
            try
            {
                udp.Client.IOControl(SioUdpConnReset, new byte[] { 0, 0, 0, 0 }, null);
            }
            catch (SocketException)
            {
            }
        }
        byte[] probe = Encoding.UTF8.GetBytes(HelperProtocol.Probe);
        foreach (IPAddress target in BroadcastAddresses())
        {
            try
            {
                await udp.SendAsync(probe, probe.Length, new IPEndPoint(target, port));
            }
            catch (SocketException)
            {
            }
        }
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(wait);
        try
        {
            while (true)
            {
                UdpReceiveResult r;
                try
                {
                    r = await udp.ReceiveAsync(deadline.Token);
                }
                catch (SocketException ex) when (ex.SocketErrorCode == SocketError.ConnectionReset)
                {
                    // An unreachable address answered "nobody here"; keep listening for the helpers.
                    continue;
                }
                try
                {
                    HelperHello? hello = JsonSerializer.Deserialize<HelperHello>(r.Buffer, Json);
                    if (hello != null && hello.Id.Length > 0)
                    {
                        found[hello.Id] = (hello, r.RemoteEndPoint.Address.ToString());
                    }
                }
                catch (JsonException)
                {
                }
            }
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
        }
        catch (SocketException)
        {
        }
        return found.Values.ToList();
    }

    /// <summary>The everyone-on-this-network address of each connected network, plus the general one and this computer.</summary>
    public static List<IPAddress> BroadcastAddresses()
    {
        var list = new List<IPAddress> { IPAddress.Broadcast, IPAddress.Loopback };
        try
        {
            foreach (NetworkInterface nic in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (nic.OperationalStatus != OperationalStatus.Up || nic.NetworkInterfaceType == NetworkInterfaceType.Loopback)
                {
                    continue;
                }
                foreach (UnicastIPAddressInformation u in nic.GetIPProperties().UnicastAddresses)
                {
                    if (u.Address.AddressFamily != AddressFamily.InterNetwork || u.IPv4Mask == null)
                    {
                        continue;
                    }
                    byte[] a = u.Address.GetAddressBytes();
                    byte[] m = u.IPv4Mask.GetAddressBytes();
                    if (a[0] == 169 && a[1] == 254)
                    {
                        continue;
                    }
                    var b = new byte[4];
                    for (int i = 0; i < 4; i++)
                    {
                        b[i] = (byte)(a[i] | ~m[i]);
                    }
                    var ip = new IPAddress(b);
                    if (!list.Contains(ip))
                    {
                        list.Add(ip);
                    }
                }
            }
        }
        catch (NetworkInformationException)
        {
        }
        return list;
    }

    public async Task<HelperStatus> StatusAsync(CancellationToken ct, TimeSpan? limit = null)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(limit ?? TimeSpan.FromSeconds(6));
        return await Call(async t => await ReadJson<HelperStatus>(await Send(HttpMethod.Get, "status", null, t), t), deadline.Token, ct);
    }

    /// <summary>How much of a file the helper already has (complete or partly copied).</summary>
    public async Task<long> HasBytesAsync(string path, CancellationToken ct)
    {
        string safe = HelperProtocol.SafeRelative(path) ?? throw new HelperException("Not a helper file path: " + path);
        return await Call(async t =>
        {
            JsonNode? n = JsonNode.Parse(await (await Send(HttpMethod.Get, "files/partial?path=" + Uri.EscapeDataString(safe), null, t)).Content.ReadAsStringAsync(t));
            return n?["bytes"]?.GetValue<long>() ?? 0;
        }, ct, ct);
    }

    /// <summary>
    /// Copies one file to the helper, carrying on from where an earlier copy stopped. Progress reports bytes done of
    /// the whole file. The helper checks the size and only then puts the file in place.
    /// </summary>
    public async Task UploadAsync(string path, string localFile, Action<long, long>? progress, CancellationToken ct)
    {
        string safe = HelperProtocol.SafeRelative(path) ?? throw new HelperException("Not a helper file path: " + path);
        long total = new FileInfo(localFile).Length;
        long offset = await HasBytesAsync(safe, ct);
        if (offset > total)
        {
            offset = 0;
        }
        progress?.Invoke(offset, total);
        await using var source = new FileStream(localFile, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, 1 << 20, useAsync: true);
        source.Seek(offset, SeekOrigin.Begin);
        var content = new ProgressContent(source, total - offset, done => progress?.Invoke(offset + done, total));
        string url = $"files?path={Uri.EscapeDataString(safe)}&offset={offset}&total={total}";
        await Call(async t =>
        {
            using HttpResponseMessage r = await Send(HttpMethod.Put, url, content, t);
            return 0;
        }, ct, ct);
    }

    public Task SetChoresAsync(ChoresConfig config, CancellationToken ct) => PostJson("chores/config", config, ct);

    /// <summary>
    /// Sends one background chat request to the helper's own small model (the same shape llama-server takes). The
    /// caller reads and disposes the response.
    /// </summary>
    public async Task<HttpResponseMessage> ChatAsync(JsonObject payload, bool stream, CancellationToken ct)
    {
        JsonObject body = (JsonObject)payload.DeepClone();
        body.Remove("id_slot");
        // A background job never needs this long; a helper that froze mustn't hold it forever.
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(TimeSpan.FromMinutes(10));
        return await Call(t => Send(HttpMethod.Post, "chores/v1/chat/completions", new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json"), t, stream), deadline.Token, ct);
    }

    /// <summary>Draws a picture on the helper and saves the PNG to <paramref name="output"/>.</summary>
    public async Task DrawAsync(PictureOrder order, string output, Action<int, int>? progress, CancellationToken ct)
    {
        await Call(async t =>
        {
            using HttpResponseMessage r = await Send(HttpMethod.Post, "picture", JsonContent(order), t, stream: true);
            using var reader = new StreamReader(await r.Content.ReadAsStreamAsync(t));
            while (true)
            {
                string? line = await reader.ReadLineAsync(t);
                if (line == null)
                {
                    throw new HelperException("The helper stopped answering before the picture was finished.");
                }
                if (line.Length == 0)
                {
                    continue;
                }
                PictureProgress? p = JsonSerializer.Deserialize<PictureProgress>(line, Json);
                if (p == null)
                {
                    continue;
                }
                if (p.Error != null)
                {
                    throw new HelperException(p.Error, picture: true);
                }
                if (p.Png != null)
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(output))!);
                    await File.WriteAllBytesAsync(output, Convert.FromBase64String(p.Png), t);
                    return 0;
                }
                if (p.Of > 0)
                {
                    progress?.Invoke(p.Step, p.Of);
                }
            }
        }, ct, ct);
    }

    /// <summary>Makes one piece of her speech on the helper and returns the WAV bytes.</summary>
    public async Task<byte[]> SpeakAsync(VoiceOrder order, CancellationToken ct)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
        // The first piece also loads the voice model there (about 15 seconds).
        deadline.CancelAfter(TimeSpan.FromMinutes(3));
        return await Call(async t =>
        {
            VoiceReply reply = await ReadJson<VoiceReply>(await Send(HttpMethod.Post, "voice/speak", JsonContent(order), t), t);
            if (reply.Error != null || reply.Wav == null)
            {
                throw new HelperException(reply.Error ?? "The helper sent no audio.", picture: true);
            }
            return Convert.FromBase64String(reply.Wav);
        }, deadline.Token, ct);
    }

    /// <summary>Unpacks her voice runtime on the helper once <see cref="HelperProtocol.VoicePack"/> has been copied there.</summary>
    public async Task InstallVoiceAsync(CancellationToken ct)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(TimeSpan.FromMinutes(20));
        await Call(async t =>
        {
            using HttpResponseMessage r = await Send(HttpMethod.Post, "voice/install", JsonContent(new { }), t);
            return 0;
        }, deadline.Token, ct);
    }

    /// <summary>Asks the helper to lend its card to a pooled model (it puts its own jobs aside meanwhile).</summary>
    public async Task<PoolReply> PoolStartAsync(CancellationToken ct)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(TimeSpan.FromSeconds(20));
        return await Call(async t => await ReadJson<PoolReply>(await Send(HttpMethod.Post, "pool/start", JsonContent(new { }), t), t), deadline.Token, ct);
    }

    public Task PoolStopAsync(CancellationToken ct) => PostJson("pool/stop", new { }, ct);

    private async Task PostJson(string url, object body, CancellationToken ct)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(TimeSpan.FromSeconds(20));
        await Call(async t =>
        {
            using HttpResponseMessage r = await Send(HttpMethod.Post, url, JsonContent(body), t);
            return 0;
        }, deadline.Token, ct);
    }

    private static StringContent JsonContent(object body) => new(JsonSerializer.Serialize(body, Json), Encoding.UTF8, "application/json");

    private static async Task<T> ReadJson<T>(HttpResponseMessage r, CancellationToken t)
    {
        using (r)
        {
            return JsonSerializer.Deserialize<T>(await r.Content.ReadAsStringAsync(t), Json) ?? throw new HelperException("The helper sent an empty answer.");
        }
    }

    private async Task<HttpResponseMessage> Send(HttpMethod method, string url, HttpContent? content, CancellationToken t, bool stream = false)
    {
        using var request = new HttpRequestMessage(method, url) { Content = content };
        HttpResponseMessage r = await http.SendAsync(request, stream ? HttpCompletionOption.ResponseHeadersRead : HttpCompletionOption.ResponseContentRead, t);
        if (!r.IsSuccessStatusCode)
        {
            string said = "";
            try
            {
                said = (await r.Content.ReadAsStringAsync(t)).Trim();
            }
            catch (HttpRequestException)
            {
            }
            HttpStatusCode code = r.StatusCode;
            r.Dispose();
            // The helper explains refusals as a problem report: show its explanation, not the JSON around it.
            try
            {
                if (said.StartsWith('{') && JsonNode.Parse(said)?["detail"]?.GetValue<string>() is { Length: > 0 } detail)
                {
                    said = detail;
                }
            }
            catch (Exception ex) when (ex is JsonException || ex is InvalidOperationException)
            {
            }
            if (code == HttpStatusCode.Unauthorized)
            {
                throw new HelperException("The helper didn't accept the pairing code. Check the code shown on that PC.", wrongCode: true);
            }
            throw new HelperException($"The helper said no ({(int)code}): {(said.Length > 600 ? said[..600] + "…" : said)}", status: (int)code);
        }
        return r;
    }

    /// <summary>Runs a call and turns network trouble into <see cref="HelperException"/> (cancellation by the caller stays cancellation).</summary>
    private static async Task<T> Call<T>(Func<CancellationToken, Task<T>> work, CancellationToken token, CancellationToken caller)
    {
        try
        {
            return await work(token);
        }
        catch (OperationCanceledException) when (!caller.IsCancellationRequested)
        {
            throw new HelperException("The helper didn't answer in time.");
        }
        catch (HttpRequestException ex)
        {
            throw new HelperException("Couldn't reach the helper: " + ex.Message);
        }
        catch (IOException ex) when (!caller.IsCancellationRequested)
        {
            throw new HelperException("The connection to the helper broke: " + ex.Message);
        }
        catch (JsonException ex)
        {
            throw new HelperException("The helper's answer didn't make sense: " + ex.Message);
        }
        catch (FormatException ex)
        {
            throw new HelperException("The helper's answer didn't make sense: " + ex.Message);
        }
    }

    public void Dispose() => http.Dispose();

    /// <summary>Streams a file and reports how much has gone.</summary>
    private sealed class ProgressContent(Stream source, long length, Action<long> sent) : HttpContent
    {
        protected override async Task SerializeToStreamAsync(Stream stream, TransportContext? context)
        {
            byte[] buffer = new byte[1 << 20];
            long done = 0;
            long lastReport = 0;
            while (done < length)
            {
                int n = await source.ReadAsync(buffer.AsMemory(0, (int)Math.Min(buffer.Length, length - done)));
                if (n == 0)
                {
                    throw new IOException("The file got shorter while it was being copied.");
                }
                await stream.WriteAsync(buffer.AsMemory(0, n));
                done += n;
                if (done - lastReport >= 8 << 20 || done == length)
                {
                    lastReport = done;
                    sent(done);
                }
            }
        }

        protected override bool TryComputeLength(out long l)
        {
            l = length;
            return true;
        }
    }
}

internal static class HttpJson
{
    public static async Task<T?> GetFromJsonOrNull<T>(this HttpClient http, string url, CancellationToken ct)
    {
        using HttpResponseMessage r = await http.GetAsync(url, ct);
        if (!r.IsSuccessStatusCode)
        {
            return default;
        }
        return JsonSerializer.Deserialize<T>(await r.Content.ReadAsStringAsync(ct), HelperClient.Json);
    }
}

/// <summary>Something went wrong talking to a helper. Callers fall back to the laptop.</summary>
public sealed class HelperException(string message, bool wrongCode = false, int status = 0, bool picture = false) : Exception(message)
{
    /// <summary>The pairing code was refused.</summary>
    public bool WrongCode { get; } = wrongCode;

    /// <summary>The HTTP status the helper answered with (0 when it didn't answer).</summary>
    public int Status { get; } = status;

    /// <summary>The helper reached the picture engine and the engine itself failed (the laptop may do no better).</summary>
    public bool Picture { get; } = picture;
}
