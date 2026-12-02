using System.Diagnostics;
using System.Globalization;
using System.IO.Compression;
using System.Security.Cryptography;

namespace AquilaHelper;

/// <summary>What nvidia-smi says about the card (empty name when there's no NVIDIA card).</summary>
internal sealed record GpuInfo(string Name, long TotalBytes, long FreeBytes, string Driver);

internal sealed class Gpu
{
    public GpuInfo Read()
    {
        string? fake = Environment.GetEnvironmentVariable("AQUILA_HELPER_FAKE_GPU");
        string text;
        if (fake is { Length: > 0 })
        {
            text = fake;
        }
        else
        {
            try
            {
                var info = new ProcessStartInfo("nvidia-smi")
                {
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true
                };
                foreach (string a in new[] { "--query-gpu=name,memory.total,memory.free,driver_version", "--format=csv,noheader,nounits" })
                {
                    info.ArgumentList.Add(a);
                }
                using Process p = Process.Start(info)!;
                text = p.StandardOutput.ReadToEnd();
                if (!p.WaitForExit(8000))
                {
                    p.Kill();
                    return new GpuInfo("", 0, 0, "");
                }
            }
            catch (Exception ex) when (ex is System.ComponentModel.Win32Exception || ex is InvalidOperationException)
            {
                return new GpuInfo("", 0, 0, "");
            }
        }
        // One line per card: use the one with the most memory.
        GpuInfo best = new("", 0, 0, "");
        foreach (string line in text.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            string[] f = line.Split(',', StringSplitOptions.TrimEntries);
            if (f.Length >= 4 && double.TryParse(f[1], NumberStyles.Float, CultureInfo.InvariantCulture, out double total) && double.TryParse(f[2], NumberStyles.Float, CultureInfo.InvariantCulture, out double free))
            {
                var g = new GpuInfo(f[0], (long)(total * 1048576), (long)(free * 1048576), f[3]);
                if (g.TotalBytes > best.TotalBytes)
                {
                    best = g;
                }
            }
        }
        return best;
    }
}

/// <summary>
/// The language engine (llama.cpp build 12110, the same build Aquila uses, so the pooled model's pieces speak the
/// same language). The helper fetches NVIDIA's CUDA 12.4 build of it from llama.cpp's GitHub releases the first time
/// it starts, checks the files against known fingerprints, and unpacks it into "llama".
/// </summary>
internal sealed class Engines(string root, Log log)
{
    public const string Build = "b12110";

    private static readonly (string Url, string Sha256, long Bytes)[] Downloads =
    {
        ("https://github.com/ggml-org/llama.cpp/releases/download/b12110/llama-b12110-bin-win-cuda-12.4-x64.zip", "1ce755bc3a061889234048f88e33328e17971eaad73c4666cfeb26026b317fee", 287014657),
        ("https://github.com/ggml-org/llama.cpp/releases/download/b12110/cudart-llama-bin-win-cuda-12.4-x64.zip", "8c79a9b226de4b3cacfd1f83d24f962d0773be79f1e7b75c6af4ded7e32ae1d6", 391443627)
    };

    private readonly object gate = new();

    private Task? running;

    public string Folder => Environment.GetEnvironmentVariable("AQUILA_HELPER_LLAMA_DIR") is { Length: > 0 } d ? d : Path.Combine(root, "llama");

    public string Problem { get; private set; } = "Getting the engine ready…";

    public bool Ready => Find("llama-server") != null && Find("ggml-rpc-server", "rpc-server") != null;

    public string? Server => Find("llama-server");

    public string? PoolServer => Find("ggml-rpc-server", "rpc-server");

    private string? Find(params string[] names)
    {
        foreach (string n in names)
        {
            foreach (string candidate in new[] { n + ".exe", n })
            {
                string path = Path.Combine(Folder, candidate);
                if (File.Exists(path))
                {
                    return path;
                }
            }
        }
        return null;
    }

    public void StartDownload()
    {
        lock (gate)
        {
            if (running is { IsCompleted: false })
            {
                return;
            }
            running = Task.Run(EnsureAsync);
        }
    }

    private async Task EnsureAsync()
    {
        while (!Ready)
        {
            if (!OperatingSystem.IsWindows() || Environment.GetEnvironmentVariable("AQUILA_HELPER_NO_DOWNLOAD") == "1")
            {
                Problem = "No engine in " + Folder + " (set AQUILA_HELPER_LLAMA_DIR to a llama.cpp build).";
                return;
            }
            try
            {
                Directory.CreateDirectory(Folder);
                string downloads = Path.Combine(root, "downloads");
                Directory.CreateDirectory(downloads);
                using var http = new HttpClient { Timeout = TimeSpan.FromMinutes(30) };
                http.DefaultRequestHeaders.UserAgent.ParseAdd("AquilaHelper/1.0");
                foreach ((string url, string sha, long bytes) in Downloads)
                {
                    string zip = Path.Combine(downloads, Path.GetFileName(new Uri(url).LocalPath));
                    if (!File.Exists(zip) || new FileInfo(zip).Length != bytes || !await HashMatchesAsync(zip, sha))
                    {
                        Problem = $"Downloading the engine ({bytes / (1 << 20):N0} MB)…";
                        log.Write($"Downloading {Path.GetFileName(zip)} ({bytes / (1 << 20):N0} MB) from GitHub…");
                        await DownloadAsync(http, url, zip, bytes);
                        if (!await HashMatchesAsync(zip, sha))
                        {
                            File.Delete(zip);
                            throw new IOException(Path.GetFileName(zip) + " didn't match its fingerprint, so it wasn't used.");
                        }
                    }
                    ZipFile.ExtractToDirectory(zip, Folder, overwriteFiles: true);
                }
                if (!Ready)
                {
                    throw new IOException("The engine download didn't contain llama-server and ggml-rpc-server.");
                }
                foreach (string zip in Directory.GetFiles(downloads, "*.zip"))
                {
                    File.Delete(zip);
                }
                log.Write("Engine ready (llama.cpp " + Build + ", CUDA 12.4).");
            }
            catch (Exception ex) when (ex is IOException || ex is HttpRequestException || ex is UnauthorizedAccessException || ex is InvalidDataException || ex is TaskCanceledException)
            {
                Problem = "Couldn't get the engine: " + ex.Message + " Trying again in 5 minutes.";
                log.Write(Problem);
                await Task.Delay(TimeSpan.FromMinutes(5));
            }
        }
        Problem = "";
    }

    private async Task DownloadAsync(HttpClient http, string url, string file, long bytes)
    {
        string part = file + ".part";
        using HttpResponseMessage r = await http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead);
        r.EnsureSuccessStatusCode();
        await using (Stream from = await r.Content.ReadAsStreamAsync())
        await using (var to = new FileStream(part, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 20, useAsync: true))
        {
            byte[] buffer = new byte[1 << 20];
            long done = 0;
            int lastTenth = 0;
            int n;
            while ((n = await from.ReadAsync(buffer)) > 0)
            {
                await to.WriteAsync(buffer.AsMemory(0, n));
                done += n;
                int tenth = (int)(done * 10 / Math.Max(1, bytes));
                if (tenth > lastTenth && tenth < 10)
                {
                    lastTenth = tenth;
                    log.Write($"  {tenth * 10}%");
                }
            }
        }
        File.Move(part, file, overwrite: true);
    }

    private static async Task<bool> HashMatchesAsync(string file, string sha)
    {
        await using var s = File.OpenRead(file);
        return Convert.ToHexString(await SHA256.HashDataAsync(s)).Equals(sha, StringComparison.OrdinalIgnoreCase);
    }
}
