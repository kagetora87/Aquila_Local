using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Win32.SafeHandles;

namespace AquilaLocal;

public sealed class Engine : IDisposable
{
	private struct BasicLimits
	{
		public long PerProcessUserTimeLimit;

		public long PerJobUserTimeLimit;

		public uint LimitFlags;

		public nuint MinimumWorkingSetSize;

		public nuint MaximumWorkingSetSize;

		public uint ActiveProcessLimit;

		public nuint Affinity;

		public uint PriorityClass;

		public uint SchedulingClass;
	}

	private struct IoCounters
	{
		public ulong ReadOperationCount;

		public ulong WriteOperationCount;

		public ulong OtherOperationCount;

		public ulong ReadTransferCount;

		public ulong WriteTransferCount;

		public ulong OtherTransferCount;
	}

	private struct JobLimits
	{
		public BasicLimits Basic;

		public IoCounters Io;

		public nuint ProcessMemoryLimit;

		public nuint JobMemoryLimit;

		public nuint PeakProcessMemoryUsed;

		public nuint PeakJobMemoryUsed;
	}

	[StructLayout(LayoutKind.Sequential)]
	private sealed class MemoryStatus
	{
		public uint Length = 64u;

		public uint Load;

		public ulong Total;

		public ulong Available;

		public ulong PageTotal;

		public ulong PageAvailable;

		public ulong VirtualTotal;

		public ulong VirtualAvailable;

		public ulong Extended;
	}

	private Process? process;

	private SafeFileHandle? job;

	private HttpClient? http;

	private string fingerprint = "";

	private readonly string logPath;

	/// <summary>Where the conversation's working memory is saved while the engine is paused for a picture.</summary>
	private readonly string slotFolder;

	private const string ParkedSlotFile = "parked-conversation.bin";

	/// <summary>The chat's working memory, saved when Aquila closes and loaded back on the next start.</summary>
	private const string ResumeSlotFile = "resume-conversation.bin";

	private const string ResumeInfoFile = "resume-conversation.json";

	private readonly object logLock = new object();

	private readonly Queue<string> tail = new Queue<string>();

	private string alias = "";

	/// <summary>
	/// Sends a background chore (memory notes, summaries, picture descriptions) to a helper PC's own model. Returns
	/// null when no helper can take it; the chore then runs here on the second slot as before.
	/// </summary>
	public Func<JsonObject, bool, CancellationToken, Task<HttpResponseMessage?>>? ChoreRoute { get; set; }

	/// <summary>
	/// Asks the helper PCs to lend their cards for a pooled model; null or an empty list means the laptop alone.
	/// Only asked when the model is (re)loaded, never between replies.
	/// </summary>
	public Func<CancellationToken, Task<IReadOnlyList<AquilaLocal.Companion.Helpers.PoolMember>>>? PoolProvider { get; set; }

	/// <summary>Whether a pooled model should be used (Settings › Other PCs). The model reloads when this changes.</summary>
	public Func<bool>? WantPool { get; set; }

	/// <summary>The helpers the running model is spread over (empty when it runs on the laptop alone).</summary>
	public IReadOnlyList<AquilaLocal.Companion.Helpers.PoolMember> PooledWith { get; private set; } = Array.Empty<AquilaLocal.Companion.Helpers.PoolMember>();

	/// <summary>The helpers a pooled load is being spread over right now (their cards must stay lent while it loads).</summary>
	public IReadOnlyList<AquilaLocal.Companion.Helpers.PoolMember> PoolLoading { get; private set; } = Array.Empty<AquilaLocal.Companion.Helpers.PoolMember>();

	/// <summary>The model file that's loaded (the sharper copy while shared, else the usual one).</summary>
	public string LoadedModelPath { get; private set; } = "";

	/// <summary>The sharper copy for the shared mode, when one was downloaded and is still there.</summary>
	public static string? SharpModel(Settings settings)
	{
		string path = settings.Helpers?.PoolModelPath ?? "";
		return path.Length > 0 && File.Exists(path) ? path : null;
	}

	/// <summary>The pooled load failed or no helper answered; set until the next deliberate reload.</summary>
	private bool poolDeclined;

	public bool Ready
	{
		get
		{
			Process process = this.process;
			if (process != null && !process.HasExited && http != null)
			{
				return fingerprint.Length > 0;
			}
			return false;
		}
	}

	public int? ProcessId
	{
		get
		{
			Process process = this.process;
			if (process == null || process.HasExited)
			{
				return null;
			}
			return this.process.Id;
		}
	}

	public int Port { get; private set; }

	/// <summary>What the engine has loaded right now (null when stopped): some models need their own request settings.</summary>
	public ModelInfo? LoadedModel { get; private set; }

	public bool SupportsDry { get; private set; }

	public int? SlotContext { get; private set; }

	public static string VulkanExecutable => Path.Combine(AppContext.BaseDirectory, "engine", "llama-server.exe");

	/// <summary>NVIDIA's CUDA build of the same engine, optional. On an RTX 5090 it read prompts about
	/// 40% faster and wrote about 14% faster than the Vulkan build.</summary>
	public static string CudaExecutable => Path.Combine(AppContext.BaseDirectory, "engine-cuda", "llama-server.exe");

	private static bool? useCuda;

	/// <summary>Use CUDA when it is installed and an NVIDIA card is present; detection turns this off
	/// again if the CUDA engine can't see the card (for example an old driver).</summary>
	public static bool UseCuda
	{
		get
		{
			if (!useCuda.HasValue)
			{
				try
				{
					useCuda = File.Exists(CudaExecutable) && GpuMonitor.GetAdapters().Any((GpuAdapter a) => a.Name.Contains("NVIDIA", StringComparison.OrdinalIgnoreCase));
				}
				catch (Exception)
				{
					useCuda = false;
				}
			}
			return useCuda.Value;
		}
		set
		{
			useCuda = value;
		}
	}

	public static string Executable => UseCuda ? CudaExecutable : VulkanExecutable;

	public long WorkingSetBytes
	{
		get
		{
			try
			{
				Process process = this.process;
				if (process == null || process.HasExited)
				{
					return 0L;
				}
				this.process.Refresh();
				return this.process.WorkingSet64;
			}
			catch
			{
				return 0L;
			}
		}
	}

	public string Alias => alias;

	public event Action<string>? Status;

	private readonly string dataRoot;

	public Engine(string dataRoot)
	{
		this.dataRoot = dataRoot;
		logPath = Path.Combine(dataRoot, "logs", "engine.log");
		slotFolder = Path.Combine(dataRoot, "engine-cache");
	}

	public async Task StartAsync(Settings settings, CancellationToken token)
	{
		bool want = WantPool?.Invoke() == true && PoolProvider != null && UseCuda;
		if (!want)
		{
			poolDeclined = false;
			await StartWhenAwakeAsync(settings, Array.Empty<AquilaLocal.Companion.Helpers.PoolMember>(), token);
			return;
		}
		IReadOnlyList<AquilaLocal.Companion.Helpers.PoolMember> members;
		if (Ready && (PooledWith.Count > 0 || poolDeclined))
		{
			// Already running (pooled, or alone because pooling didn't work out): don't ask the network between replies.
			members = PooledWith;
		}
		else
		{
			this.Status?.Invoke("Asking your other PCs to lend their graphics cards…");
			try
			{
				members = await PoolProvider!(token) ?? Array.Empty<AquilaLocal.Companion.Helpers.PoolMember>();
			}
			catch (Exception ex) when (ex is IOException || ex is HttpRequestException || ex is AquilaLocal.Companion.Helpers.HelperException)
			{
				members = Array.Empty<AquilaLocal.Companion.Helpers.PoolMember>();
			}
			if (members.Count == 0)
			{
				poolDeclined = true;
				this.Status?.Invoke("None of your other PCs answered, so the model runs on this laptop alone.");
			}
		}
		if (members.Count == 0)
		{
			await StartWhenAwakeAsync(settings, members, token);
			return;
		}
		try
		{
			// A pooled load takes minutes; until it's done the helpers must keep lending their cards.
			PoolLoading = members;
			await StartWhenAwakeAsync(settings, members, token);
			poolDeclined = false;
		}
		catch (Exception ex) when (!token.IsCancellationRequested && (ex is IOException || ex is TimeoutException || ex is ArgumentException))
		{
			// The pooled load failed (a PC went away, too little memory, Wi-Fi trouble): load on the laptop alone.
			Log("[aquila] pooled load failed, loading on this laptop alone: " + ex.Message);
			this.Status?.Invoke("Sharing the model with your other PCs didn't work (" + ex.Message.Truncate(160) + "). Loading it on this laptop alone…");
			poolDeclined = true;
			PoolLoading = Array.Empty<AquilaLocal.Companion.Helpers.PoolMember>();
			await StartWhenAwakeAsync(settings, Array.Empty<AquilaLocal.Companion.Helpers.PoolMember>(), token);
		}
		finally
		{
			PoolLoading = Array.Empty<AquilaLocal.Companion.Helpers.PoolMember>();
		}
	}

	/// <summary>
	/// Starts the engine, and if the graphics card was missing because Windows had powered it down (a laptop in
	/// Modern Standby, or switching modes), waits for it to come back and tries again instead of giving up.
	/// </summary>
	private async Task StartWhenAwakeAsync(Settings settings, IReadOnlyList<AquilaLocal.Companion.Helpers.PoolMember> pool, CancellationToken token)
	{
		DateTime giveUpAt = DateTime.UtcNow + TimeSpan.FromMinutes(20);
		while (true)
		{
			try
			{
				await StartCoreAsync(settings, pool, token);
				return;
			}
			catch (IOException ex) when (!token.IsCancellationRequested && GpuWentAway(ex.Message) && settings.Hardware?.Gpu is InferenceGpu gpu && DateTime.UtcNow < giveUpAt)
			{
				Log("[aquila] the graphics card (" + gpu.Device + ") wasn't there; waiting for Windows to wake it");
				this.Status?.Invoke("The graphics card is asleep (Windows power saving). Waiting for it to wake up, then loading the model again…");
				while (DateTime.UtcNow < giveUpAt)
				{
					await Task.Delay(TimeSpan.FromSeconds(10), token);
					string listing = await HardwareInventory.ListDevicesAsync(Executable, new StringBuilder());
					if (listing.Contains(gpu.Device + ":", StringComparison.OrdinalIgnoreCase))
					{
						Log("[aquila] " + gpu.Device + " is back; loading again");
						break;
					}
				}
			}
		}
	}

	private static bool GpuWentAway(string message) =>
		message.Contains("invalid device", StringComparison.OrdinalIgnoreCase)
		|| message.Contains("no CUDA-capable device", StringComparison.OrdinalIgnoreCase)
		|| message.Contains("CUDA error", StringComparison.OrdinalIgnoreCase) && message.Contains("device", StringComparison.OrdinalIgnoreCase)
		|| message.Contains("failed to initialize CUDA", StringComparison.OrdinalIgnoreCase);

	/// <summary>Reload next time with a fresh look at the helper PCs (Other PCs › Reload).</summary>
	public void ForgetPoolDecision()
	{
		poolDeclined = false;
	}

	private async Task StartCoreAsync(Settings settings, IReadOnlyList<AquilaLocal.Companion.Helpers.PoolMember> pool, CancellationToken token)
	{
		settings.Validate();
		string modelPath = settings.ModelPath;
		string projectorPath = settings.ProjectorPath;
		if (pool.Count > 0 && SharpModel(settings) is string sharp)
		{
			// Shared across the PCs: the sharper copy of the model (same model, more detail kept). Its picture
			// reader is the usual one's when both are the same kind of model.
			if (projectorPath.Length > 0 && !ModelInfo.Read(sharp).Architecture.Equals(ModelInfo.Read(modelPath).Architecture, StringComparison.OrdinalIgnoreCase))
			{
				projectorPath = "";
			}
			modelPath = sharp;
		}
		ModelInfo modelInfo = ModelInfo.Read(modelPath);
		if (settings.Hardware?.Gpu == null && File.Exists(Executable))
		{
			// Startup detection can miss a graphics card that was asleep or switching modes. Try again
			// right before loading rather than silently falling back to the processor.
			this.Status?.Invoke("Looking for your graphics card…");
			HardwareInventory again = await HardwareInventory.DetectAsync(Executable);
			if (again.Gpu != null || settings.Hardware == null)
			{
				settings.Hardware = again;
			}
		}
		InferenceLaunch inferenceLaunch = InferenceLaunch.Resolve(settings, modelInfo, pool);
		if (inferenceLaunch.AutoContext > 0)
		{
			settings.Context = inferenceLaunch.AutoContext;
			settings.MaxTokens = Math.Min(settings.MaxTokens, settings.Context / 2);
		}
		int threads = ((settings.CpuThreads > 0) ? settings.CpuThreads : inferenceLaunch.AutoThreads);
		string rpc = string.Join(",", pool.Select((AquilaLocal.Companion.Helpers.PoolMember m) => m.Endpoint));
		string next = $"{modelPath}|{projectorPath}|{settings.Context}|{inferenceLaunch}|{threads}|{settings.EffectiveThinkingBudget}|{rpc}";
		if (Ready && next == fingerprint)
		{
			return;
		}
		Stop();
		if (!File.Exists(modelPath))
		{
			throw new FileNotFoundException("Choose an existing GGUF model in the Model panel.");
		}
		if (Path.GetFileName(modelPath).Contains("mmproj", StringComparison.OrdinalIgnoreCase))
		{
			throw new ArgumentException("Choose the language model as Model, and its mmproj file as Vision projector.");
		}
		if (ModelFiles.MissingPart(modelPath) is string missingPart)
		{
			throw new FileNotFoundException("This model comes in several files, and " + missingPart + " isn't beside the first part. Put it in the same folder, then load again.");
		}
		if (modelInfo.MetadataKnown && settings.Context > modelInfo.NativeContext)
		{
			throw new ArgumentException($"This model declares a {modelInfo.NativeContext:N0}-token native context. Lower the context slider before loading.");
		}
		if (settings.Context > InferenceProfile.Resolve(settings.Inference, settings.Hardware).Maximum)
		{
			throw new ArgumentException("The context exceeds the selected inference profile's limit.");
		}
		if (projectorPath.Length > 0 && !File.Exists(projectorPath))
		{
			throw new FileNotFoundException("The selected vision projector is missing. Choose its matching mmproj file or clear it.");
		}
		using (FileStream fileStream = File.OpenRead(modelPath))
		{
			byte[] array = new byte[4];
			if (fileStream.Read(array) != 4 || Encoding.ASCII.GetString(array) != "GGUF")
			{
				throw new ArgumentException("This file is not a GGUF model.");
			}
		}
		MemoryStatus memoryStatus = new MemoryStatus();
		if (GlobalMemoryStatusEx(memoryStatus))
		{
			// Only a CPU load needs the whole model in system RAM. With GPU offload most of it goes to
			// video memory, so just make sure Windows has some breathing room.
			ulong num = (ulong)((inferenceLaunch.CpuOnly || !inferenceLaunch.FullOffload) ? (ModelFiles.TotalBytes(modelPath) + ((projectorPath.Length > 0) ? new FileInfo(projectorPath).Length : 0) + 805306368) : (1610612736 + inferenceLaunch.HostBytes));
			if (!inferenceLaunch.CpuOnly && !inferenceLaunch.FullOffload)
			{
				num /= 2uL;
			}
			if (memoryStatus.Available < num)
			{
				throw new IOException($"Not enough free system memory to load this model comfortably. Available: {(double)memoryStatus.Available / 1073741824.0:0.0} GB; estimated minimum: {(double)num / 1073741824.0:0.0} GB. Close other work before loading, choose a smaller model, or use GPU offload when the GPU is free. Nothing has been loaded.");
			}
		}
		string executable = Executable;
		if (!File.Exists(executable))
		{
			throw new FileNotFoundException("The bundled engine is missing. Keep the engine folder beside Aquila Local.exe.");
		}
		Directory.CreateDirectory(Path.GetDirectoryName(logPath));
		if (File.Exists(logPath) && new FileInfo(logPath).Length > 2000000)
		{
			File.Move(logPath, logPath + ".previous", overwrite: true);
		}
		lock (logLock)
		{
			tail.Clear();
		}
		TcpListener tcpListener = new TcpListener(IPAddress.Loopback, 0);
		tcpListener.Start();
		Port = ((IPEndPoint)tcpListener.LocalEndpoint).Port;
		tcpListener.Stop();
		alias = "aquila-" + Guid.NewGuid().ToString("N");
		// llama-server refuses to start ("not a directory") if --slot-save-path doesn't exist yet.
		Directory.CreateDirectory(slotFolder);
		string text = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
		ProcessStartInfo start = new ProcessStartInfo(executable)
		{
			UseShellExecute = false,
			CreateNoWindow = true,
			WorkingDirectory = Path.GetDirectoryName(executable),
			RedirectStandardError = true,
			RedirectStandardOutput = true,
			StandardOutputEncoding = Encoding.UTF8,
			StandardErrorEncoding = Encoding.UTF8
		};
		Arg(new string[]
		{
			"--model",
			modelPath,
			"--alias",
			alias,
			"--host",
			"127.0.0.1",
			"--port",
			Port.ToString(),
			"--ctx-size",
			(settings.Context + 4096).ToString(),
			// Two slots sharing one cache pool: slot 0 holds the conversation, slot 1 serves short
			// background jobs (memory learning, summaries) without evicting the conversation.
			"--parallel",
			"2",
			"--kv-unified",
			// Without this, a request on slot 1 parks the idle conversation in the RAM prompt cache and
			// clears it; hybrid (recurrent) models then fail to restore it and re-read the whole chat.
			"--no-cache-idle-slots",
			"--batch-size",
			inferenceLaunch.Batch.ToString(),
			"--ubatch-size",
			// With a vision projector, 1024: Gemma 4 reads an image in one micro-batch, so llama.cpp caps
			// image tokens at this size, and 512 would halve the 1024 that --image-max-tokens asks for
			// (measured on the laptop: +0.4 GB, chat speed unchanged).
			(projectorPath.Length > 0 && inferenceLaunch.Batch >= 1024 ? 1024 : inferenceLaunch.MicroBatch).ToString(),
			"--no-webui",
			// Lets the conversation's working memory be saved to disk and loaded back when the engine is
			// paused for the best-quality picture model, so the chat isn't re-read afterwards.
			"--slot-save-path",
			slotFolder,
			"--jinja",
			"--reasoning-format",
			"deepseek",
			// Room the engine's own fitting leaves free on the card, in MiB. On engine b13085, 1024 pushed one of Gemma
			// 4 31B's layers off the card (35 -> 27 tokens/s, measured on the laptop); 512 keeps it at full speed.
			"--fit-target",
			"512"
		});
		Arg(new string[10]
		{
			"--threads",
			threads.ToString(),
			"--threads-batch",
			threads.ToString(),
			"--threads-http",
			"2",
			"--poll",
			"0",
			"--poll-batch",
			"0"
		});
		Arg(new string[2]
		{
			"--reasoning-budget",
			settings.EffectiveThinkingBudget.ToString()
		});
		if (projectorPath.Length > 0)
		{
			Arg(new string[4] { "--mmproj", projectorPath, "--image-max-tokens", "1024" });
			if (pool.Count > 0 && settings.Hardware?.Gpu != null)
			{
				// The picture reader stays on the laptop's card, not on a helper over Wi-Fi.
				Arg(new string[2] { "--mmproj-device", settings.Hardware.Gpu.Device });
			}
		}
		if (pool.Count > 0)
		{
			Arg(new string[2] { "--rpc", rpc });
		}
		inferenceLaunch.AddArguments(Arg);
		ClearInheritedArgs(start);
		// Record exactly how the engine was started (the API key is passed via the environment, not here).
		Log("[aquila] launch: " + executable + " " + string.Join(" ", start.ArgumentList.Select((string a) => a.Contains(' ') ? ("\"" + a + "\"") : a)));
		start.Environment["LLAMA_API_KEY"] = text;
		this.Status?.Invoke(pool.Count > 0 ? "Loading the model across your PCs (the first time, its pieces travel over Wi-Fi and this can take several minutes)…" : "Loading model into memory…");
		try
		{
			job = CreateJobObject(IntPtr.Zero, null);
			if (job.IsInvalid)
			{
				throw new Win32Exception(Marshal.GetLastWin32Error());
			}
			JobLimits info = new JobLimits
			{
				Basic = new BasicLimits
				{
					LimitFlags = 8192u
				}
			};
			if (!SetInformationJobObject(job, 9, ref info, (uint)Marshal.SizeOf<JobLimits>()))
			{
				throw new Win32Exception(Marshal.GetLastWin32Error());
			}
			process = new Process
			{
				StartInfo = start
			};
			if (!process.Start())
			{
				throw new IOException("Could not start the bundled engine.");
			}
			// Normal priority: BelowNormal let any background task starve the thread that feeds the GPU.
			process.PriorityClass = ProcessPriorityClass.Normal;
			if (!AssignProcessToJobObject(job, process.Handle))
			{
				throw new Win32Exception(Marshal.GetLastWin32Error());
			}
			process.OutputDataReceived += delegate(object _, DataReceivedEventArgs e)
			{
				Log(e.Data);
			};
			process.ErrorDataReceived += delegate(object _, DataReceivedEventArgs e)
			{
				Log(e.Data);
			};
			process.BeginOutputReadLine();
			process.BeginErrorReadLine();
			http = new HttpClient(new SocketsHttpHandler
			{
				UseProxy = false
			})
			{
				BaseAddress = new Uri($"http://127.0.0.1:{Port}/"),
				Timeout = Timeout.InfiniteTimeSpan
			};
			http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", text);
			Stopwatch watch = Stopwatch.StartNew();
			// Pooled: the first load sends gigabytes over Wi-Fi to the helpers (they keep a copy afterwards).
			TimeSpan loadLimit = TimeSpan.FromMinutes(pool.Count > 0 ? 40.0 : 5.0);
			while (watch.Elapsed < loadLimit)
			{
				token.ThrowIfCancellationRequested();
				if (process.HasExited)
				{
					throw new IOException("The model engine stopped during loading. Try CPU mode or fewer GPU layers.\n" + RecentLog());
				}
				try
				{
					using CancellationTokenSource deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
					deadline.CancelAfter(2000);
					using HttpResponseMessage response = await http.GetAsync("v1/models", deadline.Token);
					if (response.IsSuccessStatusCode)
					{
						JsonNode? jsonNode = JsonNode.Parse(await response.Content.ReadAsStringAsync(deadline.Token));
						if (jsonNode != null && jsonNode["data"]?.AsArray().Any((JsonNode m) => m?["id"]?.GetValue<string>() == alias) == true)
						{
							await ReadServerPropertiesAsync(http, token);
							fingerprint = next;
							PooledWith = pool;
							LoadedModelPath = modelPath;
							LoadedModel = modelInfo;
							StyleFile = WritingStyle.Ensure(dataRoot, modelPath, modelInfo);
							await RestoreFromLastTimeAsync(next, token);
							this.Status?.Invoke(pool.Count > 0 ? "Model ready, shared with " + string.Join(" and ", pool.Select((AquilaLocal.Companion.Helpers.PoolMember m) => m.Name)) : "Model ready");
							return;
						}
					}
				}
				catch (HttpRequestException)
				{
				}
				catch (OperationCanceledException) when (!token.IsCancellationRequested)
				{
				}
				await Task.Delay(350, token);
			}
			throw new TimeoutException(pool.Count > 0 ? "Loading the model across your PCs took longer than 40 minutes." : "Model loading took longer than five minutes. Try CPU mode or a smaller context window.");
		}
		catch
		{
			Stop();
			throw;
		}
		void Arg(string[] values)
		{
			foreach (string item in values)
			{
				start.ArgumentList.Add(item);
			}
		}
	}

	internal static void ClearInheritedArgs(ProcessStartInfo start)
	{
		string[] array = start.Environment.Keys.Where((string k) => k.StartsWith("LLAMA_ARG_", StringComparison.OrdinalIgnoreCase) || k.Equals("GGML_RPC_SERVERS", StringComparison.OrdinalIgnoreCase) || k.Equals("LLAMA_API_KEY", StringComparison.OrdinalIgnoreCase)).ToArray();
		foreach (string key in array)
		{
			start.Environment.Remove(key);
		}
	}

	private async Task ReadServerPropertiesAsync(HttpClient client, CancellationToken token)
	{
		_ = 1;
		try
		{
			using CancellationTokenSource deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
			deadline.CancelAfter(1500);
			using HttpResponseMessage response = await client.GetAsync("props", deadline.Token);
			if (!response.IsSuccessStatusCode)
			{
				return;
			}
			JsonNode jsonNode = JsonNode.Parse(await response.Content.ReadAsStringAsync(deadline.Token))?["default_generation_settings"];
			Engine engine = this;
			int? num = jsonNode?["n_ctx"]?.GetValue<int>();
			int? slotContext;
			if (num.HasValue)
			{
				int valueOrDefault = num.GetValueOrDefault();
				if (valueOrDefault > 0)
				{
					slotContext = valueOrDefault;
					goto IL_01d3;
				}
			}
			slotContext = null;
			goto IL_01d3;
			IL_01d3:
			engine.SlotContext = slotContext;
			SupportsDry = jsonNode?["params"]?["dry_multiplier"] != null;
		}
		catch (OperationCanceledException) when (!token.IsCancellationRequested)
		{
		}
		catch (Exception ex2) when (((ex2 is HttpRequestException || ex2 is JsonException || ex2 is InvalidOperationException || ex2 is FormatException) ? 1 : 0) != 0)
		{
		}
	}

	private void Log(string? line)
	{
		if (line == null)
		{
			return;
		}
		lock (logLock)
		{
			tail.Enqueue(line);
			while (tail.Count > 16)
			{
				tail.Dequeue();
			}
			try
			{
				if (File.Exists(logPath) && new FileInfo(logPath).Length > 2000000)
				{
					File.Move(logPath, logPath + ".previous", overwrite: true);
				}
				File.AppendAllText(logPath, line + Environment.NewLine);
			}
			catch (IOException)
			{
			}
			catch (UnauthorizedAccessException)
			{
			}
		}
	}

	private string RecentLog()
	{
		lock (logLock)
		{
			return string.Join('\n', tail).Truncate(2400);
		}
	}

	public async Task<HttpResponseMessage> PostAsync(string endpoint, JsonObject payload, bool stream, CancellationToken token)
	{
		if (!Ready || http == null)
		{
			throw new IOException("The model is not loaded. Load it again from the Model panel.");
		}
		if (LoadedModel is { IsQwen4Moe: true } && endpoint.StartsWith("v1/chat/completions", StringComparison.Ordinal))
		{
			payload = Qwen4Moe.Adapt(payload, counting: endpoint != "v1/chat/completions");
		}
		if (endpoint.StartsWith("v1/chat/completions", StringComparison.Ordinal) && WritingStyle.Read(StyleFile) is { Length: > 0 } style)
		{
			payload = WithStyle(payload, style);
		}
		using HttpRequestMessage request = new HttpRequestMessage(HttpMethod.Post, endpoint)
		{
			Content = new StringContent(payload.ToJsonString(), Encoding.UTF8, "application/json")
		};
		HttpResponseMessage response = await http.SendAsync(request, stream ? HttpCompletionOption.ResponseHeadersRead : HttpCompletionOption.ResponseContentRead, token);
		if (!response.IsSuccessStatusCode)
		{
			string value = await response.Content.ReadAsStringAsync(token);
			HttpStatusCode statusCode = response.StatusCode;
			response.Dispose();
			throw new IOException($"Model request failed ({statusCode}). {value.Truncate(1000)}");
		}
		return response;
	}

	/// <summary>Your own writing-style note for this model (Data\writing-style), added after the first instruction.</summary>
	private static JsonObject WithStyle(JsonObject payload, string style)
	{
		if (payload["messages"] is not JsonArray messages || messages.Count == 0 || messages[0] is not JsonObject first || (string?)first["role"] != "system" || first["content"] is not JsonValue value || !value.TryGetValue(out string? text) || text == null)
		{
			return payload;
		}
		JsonObject copy = (JsonObject)payload.DeepClone();
		((JsonObject)((JsonArray)copy["messages"]!)[0]!)["content"] = text.TrimEnd() + "\n\n" + style;
		return copy;
	}

	/// <summary>The writing-style file for the loaded model (empty when nothing is loaded).</summary>
	public string StyleFile { get; private set; } = "";

	/// <summary>
	/// A background chore: on a helper PC's model when one can take it, otherwise here on the second slot. Use it only
	/// for work where a smaller model's wording is fine (notes, summaries, picture descriptions), never for a
	/// companion's own voice.
	/// </summary>
	public async Task<HttpResponseMessage> PostChoreAsync(JsonObject payload, bool stream, CancellationToken token)
	{
		if (ChoreRoute != null)
		{
			HttpResponseMessage? routed = null;
			try
			{
				routed = await ChoreRoute(payload, stream, token);
			}
			catch (Exception ex) when (!token.IsCancellationRequested && (ex is IOException || ex is HttpRequestException || ex is AquilaLocal.Companion.Helpers.HelperException))
			{
				routed = null;
			}
			if (routed != null)
			{
				return routed;
			}
		}
		return await PostAsync("v1/chat/completions", payload, stream, token);
	}

	public async Task<int> CountPromptAsync(JsonArray messages, JsonArray? tools, bool thinking, CancellationToken token)
	{
		JsonObject jsonObject = new JsonObject
		{
			["model"] = Alias,
			["messages"] = messages.DeepClone(),
			["chat_template_kwargs"] = new JsonObject { ["enable_thinking"] = thinking }
		};
		if (tools != null)
		{
			jsonObject["tools"] = tools.DeepClone();
		}
		using HttpResponseMessage countResponse = await PostAsync("v1/chat/completions/input_tokens", jsonObject, stream: false, token);
		return JsonNode.Parse(await countResponse.Content.ReadAsStringAsync(token))?["input_tokens"]?.GetValue<int>() ?? throw new IOException("Engine returned no token count.");
	}

	/// <summary>
	/// Pauses the engine to free graphics memory: saves the conversation's working memory to disk (if it can),
	/// then unloads the model. Returns whether the working memory was saved.
	/// </summary>
	public async Task<bool> ParkAsync(CancellationToken token)
	{
		bool saved = false;
		if (Ready)
		{
			try
			{
				Directory.CreateDirectory(slotFolder);
				string file = Path.Combine(slotFolder, ParkedSlotFile);
				if (File.Exists(file))
				{
					File.Delete(file);
				}
				using HttpResponseMessage response = await PostAsync("slots/0?action=save", new JsonObject { ["filename"] = ParkedSlotFile }, stream: false, token);
				saved = File.Exists(file);
			}
			catch (Exception ex) when (ex is IOException || ex is HttpRequestException || ex is UnauthorizedAccessException)
			{
				this.Status?.Invoke("Couldn't save the chat's working memory (" + ex.Message.Truncate(120) + "); it will be re-read after the picture.");
			}
		}
		Stop();
		return saved;
	}

	/// <summary>
	/// When Aquila closes: saves the conversation's working memory so the next start doesn't re-read the whole chat
	/// before the first reply. Kept only for the same model and settings; anything else and it's simply not used.
	/// </summary>
	public async Task SaveForNextStartAsync(CancellationToken token)
	{
		if (!Ready)
		{
			return;
		}
		string file = Path.Combine(slotFolder, ResumeSlotFile);
		string info = Path.Combine(slotFolder, ResumeInfoFile);
		try
		{
			Directory.CreateDirectory(slotFolder);
			File.Delete(info);
			File.Delete(file);
			using HttpResponseMessage response = await PostAsync("slots/0?action=save", new JsonObject { ["filename"] = ResumeSlotFile }, stream: false, token);
			if (response.IsSuccessStatusCode && File.Exists(file))
			{
				File.WriteAllText(info, new JsonObject { ["fingerprint"] = fingerprint, ["saved"] = DateTimeOffset.Now.ToString("o") }.ToJsonString());
			}
		}
		catch (Exception ex) when (ex is IOException || ex is HttpRequestException || ex is UnauthorizedAccessException || ex is OperationCanceledException)
		{
			Log("[aquila] couldn't save the chat for next start: " + ex.Message);
		}
	}

	private async Task RestoreFromLastTimeAsync(string next, CancellationToken token)
	{
		string file = Path.Combine(slotFolder, ResumeSlotFile);
		string info = Path.Combine(slotFolder, ResumeInfoFile);
		try
		{
			if (!File.Exists(file) || !File.Exists(info))
			{
				return;
			}
			string? saved = JsonNode.Parse(File.ReadAllText(info))?["fingerprint"]?.GetValue<string>();
			if (saved != next)
			{
				return;
			}
			this.Status?.Invoke("Picking up the chat where you left off…");
			using HttpResponseMessage response = await PostAsync("slots/0?action=restore", new JsonObject { ["filename"] = ResumeSlotFile }, stream: false, token);
		}
		catch (Exception ex) when (ex is IOException || ex is HttpRequestException || ex is UnauthorizedAccessException || ex is System.Text.Json.JsonException || ex is InvalidOperationException)
		{
			Log("[aquila] couldn't restore the chat from last time (it will be re-read): " + ex.Message);
		}
		finally
		{
			try
			{
				File.Delete(info);
				File.Delete(file);
			}
			catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
			{
			}
		}
	}

	/// <summary>Loads the model again after a pause and restores the conversation's working memory if it was saved.</summary>
	public async Task ResumeAsync(Settings settings, bool restore, CancellationToken token)
	{
		await StartAsync(settings, token);
		string file = Path.Combine(slotFolder, ParkedSlotFile);
		if (!restore || !File.Exists(file))
		{
			return;
		}
		try
		{
			using HttpResponseMessage response = await PostAsync("slots/0?action=restore", new JsonObject { ["filename"] = ParkedSlotFile }, stream: false, token);
		}
		catch (Exception ex) when (ex is IOException || ex is HttpRequestException)
		{
			this.Status?.Invoke("Couldn't restore the chat's working memory (" + ex.Message.Truncate(120) + "); the next reply re-reads the chat.");
		}
		finally
		{
			try
			{
				File.Delete(file);
			}
			catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
			{
			}
		}
	}

	public void Stop()
	{
		fingerprint = "";
		PooledWith = Array.Empty<AquilaLocal.Companion.Helpers.PoolMember>();
		LoadedModelPath = "";
		LoadedModel = null;
		StyleFile = "";
		SlotContext = null;
		SupportsDry = false;
		http?.Dispose();
		http = null;
		if (process != null)
		{
			try
			{
				if (!process.HasExited)
				{
					process.Kill(entireProcessTree: true);
					process.WaitForExit(5000);
				}
			}
			catch (InvalidOperationException)
			{
			}
			catch (Win32Exception)
			{
			}
			process.Dispose();
			process = null;
		}
		job?.Dispose();
		job = null;
	}

	public void Dispose()
	{
		Stop();
	}

	[DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
	private static extern SafeFileHandle CreateJobObject(nint attributes, string? name);

	[DllImport("kernel32.dll", SetLastError = true)]
	[return: MarshalAs(UnmanagedType.Bool)]
	private static extern bool SetInformationJobObject(SafeFileHandle job, int infoClass, ref JobLimits info, uint size);

	[DllImport("kernel32.dll", SetLastError = true)]
	[return: MarshalAs(UnmanagedType.Bool)]
	private static extern bool AssignProcessToJobObject(SafeFileHandle job, nint process);

	[DllImport("kernel32.dll", SetLastError = true)]
	[return: MarshalAs(UnmanagedType.Bool)]
	private static extern bool GlobalMemoryStatusEx([In][Out] MemoryStatus status);
}
