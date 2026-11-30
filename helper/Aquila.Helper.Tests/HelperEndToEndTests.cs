using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using System.Text.Json.Nodes;
using AquilaLocal.Companion.Helpers;
using AquilaLocal.Companion.Pictures;
using Xunit;

namespace Aquila.Helper.Tests;

/// <summary>
/// Runs the real helper program on this machine and talks to it the way Aquila does. Picture tests use a stand-in
/// picture engine (a script, so Linux/macOS only). Chores and pooling use a real llama.cpp build when
/// AQUILA_TEST_LLAMA_DIR points at one (b12110, with llama-server and ggml-rpc-server) and AQUILA_TEST_MODEL at a
/// small GGUF; otherwise those tests return early.
/// </summary>
public sealed class HelperEndToEndTests : IDisposable
{
    private readonly string root = Path.Combine(Path.GetTempPath(), "aquila-helper-test-" + Guid.NewGuid().ToString("N"));

    private readonly List<Process> processes = new();

    public void Dispose()
    {
        foreach (Process p in processes)
        {
            try
            {
                if (!p.HasExited)
                {
                    p.Kill(entireProcessTree: true);
                    p.WaitForExit(5000);
                }
            }
            catch (InvalidOperationException)
            {
            }
            p.Dispose();
        }
        try
        {
            Directory.Delete(root, recursive: true);
        }
        catch (IOException)
        {
        }
    }

    private static int FreeTcp()
    {
        var l = new TcpListener(IPAddress.Loopback, 0);
        l.Start();
        int p = ((IPEndPoint)l.LocalEndpoint).Port;
        l.Stop();
        return p;
    }

    private static int FreeUdp()
    {
        using var u = new UdpClient(0);
        return ((IPEndPoint)u.Client.LocalEndPoint!).Port;
    }

    private sealed record Running(string Folder, int Port, int Discovery, int Pool, string Code, string Id);

    private async Task<Running> StartHelperAsync(string name, string gpu = "NVIDIA GeForce RTX 4070, 12282, 11500, 581.57")
    {
        string folder = Path.Combine(root, name);
        Directory.CreateDirectory(folder);
        int port = FreeTcp(), discovery = FreeUdp(), pool = FreeTcp();
        string dll = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "Aquila.Helper", "bin",
            new DirectoryInfo(AppContext.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar)).Parent!.Name, "net8.0", "AquilaHelper.dll"));
        Assert.True(File.Exists(dll), "Build the helper first: " + dll);
        var info = new ProcessStartInfo("dotnet") { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true, RedirectStandardInput = true };
        info.ArgumentList.Add(dll);
        info.Environment["AQUILA_HELPER_ROOT"] = folder;
        info.Environment["AQUILA_HELPER_PORT"] = port.ToString();
        info.Environment["AQUILA_HELPER_DISCOVERY_PORT"] = discovery.ToString();
        info.Environment["AQUILA_HELPER_POOL_PORT"] = pool.ToString();
        info.Environment["AQUILA_HELPER_FAKE_GPU"] = gpu;
        info.Environment["AQUILA_HELPER_NO_DOWNLOAD"] = "1";
        info.Environment["AQUILA_HELPER_LLAMA_DIR"] = Environment.GetEnvironmentVariable("AQUILA_TEST_LLAMA_DIR") ?? Path.Combine(folder, "no-engine");
        Process p = Process.Start(info)!;
        p.OutputDataReceived += (_, _) => { };
        p.ErrorDataReceived += (_, _) => { };
        p.BeginOutputReadLine();
        p.BeginErrorReadLine();
        processes.Add(p);
        var watch = Stopwatch.StartNew();
        while (watch.Elapsed < TimeSpan.FromSeconds(30))
        {
            HelperHello? hello = await HelperClient.HelloAsync("127.0.0.1", CancellationToken.None, port);
            if (hello != null)
            {
                JsonNode cfg = JsonNode.Parse(File.ReadAllText(Path.Combine(folder, "helper.json")))!;
                return new Running(folder, port, discovery, pool, cfg["code"]!.GetValue<string>(), hello.Id);
            }
            await Task.Delay(200);
        }
        throw new TimeoutException("The helper didn't start.");
    }

    [Fact]
    public async Task Hello_status_and_code()
    {
        Running h = await StartHelperAsync("a");
        HelperHello hello = (await HelperClient.HelloAsync("127.0.0.1", CancellationToken.None, h.Port))!;
        Assert.Equal("NVIDIA GeForce RTX 4070", hello.Gpu);
        Assert.Equal(12282L * 1048576, hello.VramBytes);
        Assert.Equal(h.Id, hello.Id);

        using (var wrong = new HelperClient("127.0.0.1", "AAAA-AAAA", h.Port))
        {
            HelperException ex = await Assert.ThrowsAsync<HelperException>(() => wrong.StatusAsync(CancellationToken.None));
            Assert.True(ex.WrongCode);
        }
        // The code typed loosely (lower case, spaces) still works.
        using var right = new HelperClient("127.0.0.1", " " + h.Code.ToLowerInvariant().Replace("-", " ") + " ", h.Port);
        HelperStatus status = await right.StatusAsync(CancellationToken.None);
        Assert.Equal(h.Id, status.Id);
        Assert.Equal(Environment.GetEnvironmentVariable("AQUILA_TEST_LLAMA_DIR") != null, status.EngineReady);
        Assert.Empty(status.Files);
        Assert.Empty(status.PictureModels);
    }

    [Fact]
    public async Task Discovery_finds_the_helper_and_the_hub_follows_it_to_a_new_address()
    {
        Running h = await StartHelperAsync("d");
        List<(HelperHello Hello, string Address)> found = await HelperClient.DiscoverAsync(TimeSpan.FromSeconds(2), CancellationToken.None, h.Discovery);
        Assert.Contains(found, f => f.Hello.Id == h.Id);

        // Remembered at an address where nothing answers: the hub finds it again by shouting.
        var pcs = new List<HelperPc> { new(h.Id, "Test PC", "192.0.2.1", h.Code, true, true) };
        var hub = new HelperHub(() => pcs, h.Discovery, h.Port);
        string? moved = null;
        hub.Moved += (_, a) => moved = a;
        await hub.RefreshAsync(CancellationToken.None);
        Assert.True(hub.Live(h.Id)!.Online, hub.Live(h.Id)!.Problem);
        Assert.NotNull(moved);
    }

    [Fact]
    public async Task Files_copy_in_pieces_and_carry_on_after_a_break()
    {
        Running h = await StartHelperAsync("f");
        string local = Path.Combine(root, "big.bin");
        byte[] data = new byte[5_000_000];
        Random.Shared.NextBytes(data);
        File.WriteAllBytes(local, data);
        using var c = new HelperClient("127.0.0.1", h.Code, h.Port);

        // A copy that broke off after 1.5 MB.
        string part = Path.Combine(h.Folder, "models", "big.bin.part");
        Directory.CreateDirectory(Path.GetDirectoryName(part)!);
        File.WriteAllBytes(part, data.AsSpan(0, 1_500_000).ToArray());
        Assert.Equal(1_500_000, await c.HasBytesAsync("models/big.bin", CancellationToken.None));

        long first = -1;
        await c.UploadAsync("models/big.bin", local, (done, total) => { if (first < 0) { first = done; } }, CancellationToken.None);
        Assert.Equal(1_500_000, first);
        Assert.Equal(data, File.ReadAllBytes(Path.Combine(h.Folder, "models", "big.bin")));
        Assert.False(File.Exists(part));

        HelperStatus s = await c.StatusAsync(CancellationToken.None);
        Assert.Contains(s.Files, f => f.Path == "models/big.bin" && f.Bytes == data.Length);

        // Nothing outside the helper's own folders.
        await Assert.ThrowsAsync<HelperException>(() => c.UploadAsync("../evil.txt", local, null, CancellationToken.None));
        await Assert.ThrowsAsync<HelperException>(() => c.UploadAsync("llama/llama-server.exe", local, null, CancellationToken.None));
    }

    [Fact]
    public async Task Pictures_are_drawn_on_the_helper_with_progress()
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }
        Running h = await StartHelperAsync("p");
        // A stand-in "laptop" image folder: a fake engine and the anime model's two files.
        string laptop = Path.Combine(root, "laptop-imagegen");
        Directory.CreateDirectory(Path.Combine(laptop, "sd"));
        Directory.CreateDirectory(Path.Combine(laptop, "models"));
        string engine = Path.Combine(laptop, "sd", "sd-cli.exe");
        File.WriteAllText(engine, "#!/bin/sh\nout=\"\"\nwhile [ $# -gt 0 ]; do if [ \"$1\" = \"-o\" ]; then out=\"$2\"; fi; shift; done\necho \"  1/28 - 1.1s/it\"\necho \"  28/28 - 1.0s/it\"\nprintf 'PNGDATA' > \"$out\"\n");
        File.SetUnixFileMode(engine, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        File.WriteAllText(Path.Combine(laptop, "sd", "stable-diffusion.dll"), "dll");
        File.WriteAllText(Path.Combine(laptop, "models", "waiIllustriousSDXL_v170.safetensors"), "model");
        File.WriteAllText(Path.Combine(laptop, "models", "sdxl_vae-fp16-fix.safetensors"), "vae");

        List<HelperCopy> copies = HelperSetup.PictureFiles(new PictureKit(laptop), new[] { PictureModels.Anime });
        Assert.Equal(new[] { "sd/sd-cli.exe", "sd/stable-diffusion.dll", "models/waiIllustriousSDXL_v170.safetensors", "models/sdxl_vae-fp16-fix.safetensors" }, copies.Select(x => x.Path));
        using var c = new HelperClient("127.0.0.1", h.Code, h.Port);
        foreach (HelperCopy copy in copies)
        {
            await c.UploadAsync(copy.Path, copy.Local, null, CancellationToken.None);
        }
        File.SetUnixFileMode(Path.Combine(h.Folder, "sd", "sd-cli.exe"), UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        HelperStatus s = await c.StatusAsync(CancellationToken.None);
        Assert.Equal(new[] { PictureModels.Anime }, s.PictureModels);
        Assert.Empty(HelperSetup.Missing(copies, s.Files));

        var steps = new List<(int, int)>();
        string output = Path.Combine(root, "out", "pic.png");
        await c.DrawAsync(new PictureOrder(PictureModels.Anime, "1girl, smile", 832, 1216, 42, PictureCommand.AnimeAvoidDefault, KleinEncoders.Standard, Array.Empty<PictureReference>()), output, (a, b) => steps.Add((a, b)), CancellationToken.None);
        Assert.Equal("PNGDATA", File.ReadAllText(output));
        Assert.Contains((28, 28), steps);

        // A model it doesn't have is refused with the reason, not a crash.
        HelperException ex = await Assert.ThrowsAsync<HelperException>(() => c.DrawAsync(new PictureOrder(PictureModels.Best, "x", 1024, 1024, 1, "", KleinEncoders.Standard, Array.Empty<PictureReference>()), output, null, CancellationToken.None));
        Assert.Contains("can't draw yet", ex.Message);
    }

    [Fact]
    public async Task Chores_run_on_the_helpers_model_and_fall_back_when_it_is_off()
    {
        string? model = Environment.GetEnvironmentVariable("AQUILA_TEST_MODEL");
        if (Environment.GetEnvironmentVariable("AQUILA_TEST_LLAMA_DIR") == null || model == null)
        {
            return;
        }
        Running h = await StartHelperAsync("c", "NVIDIA GeForce RTX 4060, 8188, 7400, 581.57");
        using var c = new HelperClient("127.0.0.1", h.Code, h.Port);
        await c.UploadAsync("llm/" + Path.GetFileName(model), model, null, CancellationToken.None);
        await c.SetChoresAsync(new ChoresConfig("llm/" + Path.GetFileName(model), 2048), CancellationToken.None);

        var pcs = new List<HelperPc> { new(h.Id, "4060 PC", "127.0.0.1", h.Code, true, true) };
        var hub = new HelperHub(() => pcs, h.Discovery, h.Port);
        await hub.RefreshAsync(CancellationToken.None);
        Assert.NotNull(hub.ChoresHelper());

        var payload = new JsonObject
        {
            ["model"] = "aquila-123",
            ["id_slot"] = 1,
            ["messages"] = new JsonArray { new JsonObject { ["role"] = "user", ["content"] = "hello" } },
            ["max_tokens"] = 5,
            ["stream"] = false
        };
        string why = "";
        hub.ChoresDone += (_, w) => why = w;
        using (HttpResponseMessage? r = await hub.TryChoresAsync(payload, stream: false, CancellationToken.None))
        {
            Assert.True(r != null, why);
            JsonNode answer = JsonNode.Parse(await r!.Content.ReadAsStringAsync())!;
            Assert.Equal(5, answer["usage"]!["completion_tokens"]!.GetValue<int>());
        }
        HelperStatus s = await c.StatusAsync(CancellationToken.None);
        Assert.True(s.ChoresLoaded);

        // Switch the helper off: the next chore comes back empty-handed for the laptop, and the helper is marked down.
        foreach (Process p in processes)
        {
            p.Kill(entireProcessTree: true);
            p.WaitForExit();
        }
        Assert.Null(await hub.TryChoresAsync(payload, stream: false, CancellationToken.None));
        Assert.Null(hub.ChoresHelper());
    }

    [Fact]
    public async Task Pooling_lends_the_card_and_a_pooled_engine_can_use_it()
    {
        string? llama = Environment.GetEnvironmentVariable("AQUILA_TEST_LLAMA_DIR");
        string? model = Environment.GetEnvironmentVariable("AQUILA_TEST_MODEL");
        if (llama == null || model == null || OperatingSystem.IsWindows())
        {
            return;
        }
        Running h = await StartHelperAsync("pool");
        var pcs = new List<HelperPc> { new(h.Id, "4070 PC", "127.0.0.1", h.Code, true, true) };
        var hub = new HelperHub(() => pcs, h.Discovery, h.Port);
        IReadOnlyList<PoolMember> members = await hub.PoolMembersAsync(CancellationToken.None);
        PoolMember m = Assert.Single(members);
        Assert.Equal("127.0.0.1:" + h.Pool, m.Endpoint);
        Assert.Contains(h.Id, hub.Lending);
        Assert.True(hub.Live(h.Id)!.Status!.Pooling);
        // While lending, the helper turns down its own jobs (the laptop does them).
        Assert.Null(hub.ChoresHelper());

        // A "laptop" engine that puts the whole model on the helper's pool server.
        int port = FreeTcp();
        var info = new ProcessStartInfo(Path.Combine(llama, "llama-server")) { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (string a in new[] { "-m", model, "--port", port.ToString(), "-c", "512", "--rpc", m.Endpoint, "--device", "RPC0", "--gpu-layers", "all", "--jinja" })
        {
            info.ArgumentList.Add(a);
        }
        Process server = Process.Start(info)!;
        server.OutputDataReceived += (_, _) => { };
        server.ErrorDataReceived += (_, _) => { };
        server.BeginOutputReadLine();
        server.BeginErrorReadLine();
        processes.Add(server);
        using var http = new HttpClient();
        string? answer = null;
        var watch = Stopwatch.StartNew();
        while (answer == null && watch.Elapsed < TimeSpan.FromSeconds(60))
        {
            try
            {
                using HttpResponseMessage r = await http.PostAsync($"http://127.0.0.1:{port}/v1/chat/completions", new StringContent("{\"messages\":[{\"role\":\"user\",\"content\":\"hi\"}],\"max_tokens\":3}"));
                if (r.IsSuccessStatusCode)
                {
                    answer = await r.Content.ReadAsStringAsync();
                }
            }
            catch (HttpRequestException)
            {
            }
            await Task.Delay(300);
        }
        Assert.NotNull(answer);
        Assert.Equal(3, JsonNode.Parse(answer!)!["usage"]!["completion_tokens"]!.GetValue<int>());

        // Pooling off: the helper stops lending and takes its own jobs again.
        await hub.StopPoolingAsync(CancellationToken.None);
        Assert.False(hub.Live(h.Id)!.Status!.Pooling);
        Assert.Empty(hub.Lending);
    }
}
