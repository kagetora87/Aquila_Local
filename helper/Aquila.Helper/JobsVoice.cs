using System.Diagnostics;
using System.Text;
using System.Text.Json.Nodes;
using AquilaLocal.Companion.Helpers;

namespace AquilaHelper;

/// <summary>
/// Her voice on this PC: Aquila sends her voice runtime once (as one pack), then each piece of speech as text, and gets
/// the audio back, so the laptop's card never has to set the chat model aside for her voice. The voice model stays
/// loaded between replies (it's what makes the first words come quickly) and is unloaded after a quiet half hour, for a
/// picture, or when the card is lent to the pooled model. It reloads by itself with the next piece of speech.
/// </summary>
internal sealed partial class Jobs
{
    private static readonly TimeSpan VoiceIdle = TimeSpan.FromMinutes(30);

    private Process? voice;

    private DateTime voiceUsed = DateTime.UtcNow;

    private string SpeechFolder => Path.Combine(root, "speech");

    private bool VoiceReady => VoicePack.Ready(SpeechFolder);

    private bool VoiceRunning
    {
        get
        {
            lock (gate)
            {
                return voice is { HasExited: false };
            }
        }
    }

    public async Task<IResult> InstallVoiceAsync(CancellationToken ct)
    {
        string? zip = Local(HelperProtocol.VoicePack);
        if (zip == null || !File.Exists(zip))
        {
            return Results.BadRequest("Her voice pack hasn't been copied here yet.");
        }
        await card.WaitAsync(ct);
        try
        {
            StopVoice("her voice is being updated");
            log.Write("Unpacking her voice…");
            await Task.Run(() => VoicePack.Unpack(zip, SpeechFolder), ct);
            File.Delete(zip);
            log.Write("Her voice is ready on this PC.");
            return Results.Ok();
        }
        catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is InvalidDataException)
        {
            log.Write("Unpacking her voice failed: " + ex.Message);
            return Results.Problem("Unpacking her voice failed: " + ex.Message, statusCode: 500);
        }
        finally
        {
            card.Release();
        }
    }

    public async Task<IResult> SpeakAsync(HttpContext ctx)
    {
        VoiceOrder? order = await ctx.Request.ReadFromJsonAsync<VoiceOrder>(HelperClient.Json, ctx.RequestAborted);
        if (order == null || string.IsNullOrWhiteSpace(order.Text) || order.Text.Length > 1000)
        {
            return Results.BadRequest("Not a piece of speech.");
        }
        if (!VoiceReady)
        {
            return Results.Json(new VoiceReply(Error: "Her voice hasn't been sent to this PC yet."), HelperClient.Json);
        }
        if (!order.Speaker.StartsWith("Kitten: ", StringComparison.Ordinal) && !order.Speaker.StartsWith("Clone: ", StringComparison.Ordinal))
        {
            return Results.Json(new VoiceReply(Error: "Only Kitten and cloned voices are made on helper PCs."), HelperClient.Json);
        }
        if (PoolRunning)
        {
            return Results.Json(new VoiceReply(Error: "This PC's card is lent to the shared model right now."), HelperClient.Json);
        }
        await card.WaitAsync(ctx.RequestAborted);
        busy = "voice";
        try
        {
            string refs = Path.Combine(root, "speech-refs");
            string? reference = null;
            if (order.ReferenceKey != null)
            {
                if (order.ReferenceKey.Length != 32 || order.ReferenceKey.Any(c => !Uri.IsHexDigit(c) || char.IsUpper(c)) || order.ReferenceBase64 == null)
                {
                    return Results.Json(new VoiceReply(Error: "That voice sample isn't valid."), HelperClient.Json);
                }
                reference = Path.Combine(refs, order.ReferenceKey, "reference.wav");
                byte[] sample = Convert.FromBase64String(order.ReferenceBase64);
                if (sample.Length > 1_500_000)
                {
                    return Results.Json(new VoiceReply(Error: "That voice sample is too big."), HelperClient.Json);
                }
                if (!File.Exists(reference) || new FileInfo(reference).Length != sample.Length)
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(reference)!);
                    await File.WriteAllBytesAsync(reference, sample, ctx.RequestAborted);
                }
            }
            Process p = await VoiceWorkerAsync(refs, ctx.RequestAborted);
            string id = Guid.NewGuid().ToString("N");
            var request = new JsonObject
            {
                ["id"] = id,
                ["text"] = order.Text,
                ["speaker"] = order.Speaker,
                ["device"] = "prefer-gpu",
                ["engine"] = "kitten",
                ["direction"] = order.Direction,
                ["mood"] = order.Mood,
                ["intensity"] = order.Intensity,
                ["pace"] = order.Pace
            };
            if (reference != null)
            {
                request["reference"] = reference;
                request["reference_text"] = order.ReferenceText ?? "";
            }
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(ctx.RequestAborted);
            limit.CancelAfter(TimeSpan.FromMinutes(3));
            var watch = Stopwatch.StartNew();
            await p.StandardInput.WriteLineAsync(request.ToJsonString().AsMemory(), limit.Token);
            await p.StandardInput.FlushAsync(limit.Token);
            while (true)
            {
                string? line = await p.StandardOutput.ReadLineAsync(limit.Token);
                if (line == null)
                {
                    StopVoice("");
                    return Results.Json(new VoiceReply(Error: "The voice stopped unexpectedly on this PC (see voice.log there)."), HelperClient.Json);
                }
                JsonNode? n;
                try
                {
                    n = JsonNode.Parse(line);
                }
                catch (System.Text.Json.JsonException)
                {
                    continue;
                }
                string type = n?["type"]?.GetValue<string>() ?? "";
                if (type == "progress" || n?["id"]?.GetValue<string>() != id)
                {
                    continue;
                }
                voiceUsed = DateTime.UtcNow;
                if (type == "error")
                {
                    return Results.Json(new VoiceReply(Error: n?["message"]?.GetValue<string>() ?? "Making her voice failed."), HelperClient.Json);
                }
                string path = Path.Combine(root, "speech-out", id + ".wav");
                byte[] wav = await File.ReadAllBytesAsync(path, limit.Token);
                File.Delete(path);
                string backend = n?["backend"]?.GetValue<string>() ?? "";
                log.Write($"Spoke {order.Text.Length} characters in {watch.Elapsed.TotalSeconds:0.0} s ({(backend.StartsWith("cuda") ? "graphics card" : "processor")}).");
                return Results.Json(new VoiceReply(Convert.ToBase64String(wav), Seconds: n?["seconds"]?.GetValue<double>() ?? 0, Backend: backend), HelperClient.Json);
            }
        }
        catch (OperationCanceledException)
        {
            StopVoice("");
            return Results.Json(new VoiceReply(Error: "Her voice took too long on this PC."), HelperClient.Json);
        }
        catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is FormatException || ex is InvalidOperationException || ex is System.ComponentModel.Win32Exception)
        {
            StopVoice("");
            return Results.Json(new VoiceReply(Error: "Her voice failed on this PC: " + ex.Message), HelperClient.Json);
        }
        finally
        {
            busy = "";
            card.Release();
        }
    }

    private async Task<Process> VoiceWorkerAsync(string refs, CancellationToken ct)
    {
        lock (gate)
        {
            if (voice is { HasExited: false })
            {
                return voice;
            }
        }
        string speech = SpeechFolder;
        string output = Path.Combine(root, "speech-out");
        Directory.CreateDirectory(output);
        Directory.CreateDirectory(refs);
        var info = new ProcessStartInfo(Path.Combine(speech, "python", "python.exe"))
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            WorkingDirectory = speech,
            StandardInputEncoding = new UTF8Encoding(false),
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8
        };
        foreach (string a in new[] { "-I", "-B", "-u", Path.Combine(speech, VoicePack.Worker), "--assets", speech, "--output", output, "--references", refs })
        {
            info.ArgumentList.Add(a);
        }
        foreach (string key in info.Environment.Keys.Where(k => k.StartsWith("PYTHON", StringComparison.OrdinalIgnoreCase) || k.StartsWith("HF_", StringComparison.OrdinalIgnoreCase)).ToList())
        {
            info.Environment.Remove(key);
        }
        info.Environment["PYTHONUTF8"] = "1";
        log.Write("Loading her voice…");
        var p = new Process { StartInfo = info };
        p.Start();
        ChildProcesses.Tie(p);
        string logPath = Path.Combine(root, "voice.log");
        _ = Task.Run(async () =>
        {
            try
            {
                while (await p.StandardError.ReadLineAsync() is string line)
                {
                    await File.AppendAllTextAsync(logPath, line + Environment.NewLine);
                }
            }
            catch (Exception ex) when (ex is IOException || ex is InvalidOperationException || ex is ObjectDisposedException)
            {
            }
        });
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(TimeSpan.FromMinutes(2));
        while (true)
        {
            string? line = await p.StandardOutput.ReadLineAsync(limit.Token);
            if (line == null)
            {
                Kill(p);
                throw new IOException("Her voice didn't start on this PC (see voice.log there).");
            }
            if (line.Contains("\"ready\"", StringComparison.Ordinal))
            {
                break;
            }
        }
        lock (gate)
        {
            voice = p;
        }
        voiceUsed = DateTime.UtcNow;
        return p;
    }

    private void StopVoice(string why)
    {
        Process? p;
        lock (gate)
        {
            p = voice;
            voice = null;
        }
        if (p == null)
        {
            return;
        }
        Kill(p);
        if (why.Length > 0)
        {
            log.Write("Unloaded her voice (" + why + ").");
        }
    }
}
