using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using AquilaLocal.Companion.Coding;

namespace AquilaLocal;

/// <summary>
/// Workspace coding tools: edit_file, write_file, git_info, git_action, and run_dotnet.
/// Only active when the user explicitly enables Settings.WorkspaceCoding. Every mutating action
/// (file edit/write, git branch/commit, dotnet build/test/publish) requires user approval first.
/// </summary>
public sealed class CodingTools
{
	private readonly string root;
	private readonly Func<string, string, Task<bool>> approve;
	private readonly string testCopyFolder;

	public static readonly HashSet<string> ToolNames = new HashSet<string>(StringComparer.Ordinal)
	{
		"edit_file",
		"write_file",
		"git_info",
		"git_action",
		"run_dotnet",
		"run_cmake"
	};

	public static bool IsTool(string name) => ToolNames.Contains(name);

	/// <summary>Mutating/stateful tools must never be deduplicated by Agent's doneCalls cache.</summary>
	public static bool IsMutating(string name) => name is "edit_file" or "write_file" or "git_action" or "run_dotnet" or "run_cmake" or "git_info";

	public const string SystemPrompt =
		"\nWorkspace coding mode is enabled for the selected folder. In addition to list_files, read_file, and search_files, you have: "
		+ "edit_file (exact search-and-replace), write_file (create/overwrite a text file), git_info (status/diff/branch/log), "
		+ "git_action (create_branch/commit), run_dotnet (build/test/publish for C#/.NET), and run_cmake (configure_cuda/configure_cpu/build for C++/CUDA projects like stable-diffusion.cpp). "
		+ "Workflow rules: (1) Always read files before editing them; use large read_file ranges (200-400 lines) instead of tiny 15-20 line reads, and use total_lines to jump straight to the end when needed. (2) Before editing a git repo, check git_info(branch) and create a new feature branch with git_action(create_branch) rather than editing main directly. "
		+ "(3) Prefer small, exact edit_file calls with enough surrounding context to match uniquely. Never use write_file to rewrite an existing file — always use edit_file for existing files. Never guess or invent class or method names you have not verified with read_file or search_files. "
		+ "(4) Keep calling tools until the entire requested task is complete — do not stop partway after just creating a branch or reading a file. After editing code, run run_dotnet(build/test) for .NET or run_cmake(configure_cuda/build) for C++/CUDA to verify there are no compiler errors or test failures, and fix any issues you see. "
		+ "(5) Every edit, git write, dotnet run, and cmake run may ask the user for approval first; if denied, stop and ask how they want to proceed. Only say you are done after run_dotnet(test)/run_dotnet(build) (or run_cmake) returned ok: true with exit_code: 0; if any error remains, fix it first. "
		+ "(6) Final reply format: Do NOT paste raw code blocks unless the user specifically asks to see code. Always end with a concise plain-English summary with three short headings: "
		+ "'What I did' (branch name and files changed), 'Build & test' (whether build/test/publish ran and passed, and whether the Test Copy was updated), and 'Next step' (either 'Done — ready to test' or clearly state anything you still need from the user).";

	public static JsonArray Definitions => JsonNode.Parse("""
	[
	  {
	    "type": "function",
	    "function": {
	      "name": "edit_file",
	      "description": "Make an exact search-and-replace edit to a text/source file inside the selected workspace. Target must match uniquely. Asks the user to approve the diff first.",
	      "parameters": {
	        "type": "object",
	        "properties": {
	          "path": { "type": "string", "description": "Relative path inside the workspace" },
	          "target": { "type": "string", "description": "Exact existing text to replace (include surrounding lines so it is unique)" },
	          "replacement": { "type": "string", "description": "Exact replacement text" }
	        },
	        "required": ["path", "target", "replacement"],
	        "additionalProperties": false
	      }
	    }
	  },
	  {
	    "type": "function",
	    "function": {
	      "name": "write_file",
	      "description": "Create a new text/source file (or overwrite an existing one when overwrite=true) inside the selected workspace. Asks the user to approve first.",
	      "parameters": {
	        "type": "object",
	        "properties": {
	          "path": { "type": "string", "description": "Relative path inside the workspace" },
	          "content": { "type": "string", "description": "Full file contents" },
	          "overwrite": { "type": "boolean", "description": "Set true to overwrite an existing file (default false)" }
	        },
	        "required": ["path", "content"],
	        "additionalProperties": false
	      }
	    }
	  },
	  {
	    "type": "function",
	    "function": {
	      "name": "git_info",
	      "description": "Read-only git inspection in the workspace: status, diff, branch, or log.",
	      "parameters": {
	        "type": "object",
	        "properties": {
	          "action": { "type": "string", "enum": ["status", "diff", "branch", "log"] }
	        },
	        "required": ["action"],
	        "additionalProperties": false
	      }
	    }
	  },
	  {
	    "type": "function",
	    "function": {
	      "name": "git_action",
	      "description": "Create a new git branch or commit current workspace changes. Never commits directly to main. Asks the user to approve first.",
	      "parameters": {
	        "type": "object",
	        "properties": {
	          "action": { "type": "string", "enum": ["create_branch", "commit"] },
	          "value": { "type": "string", "description": "Branch name (for create_branch) or commit message (for commit)" }
	        },
	        "required": ["action", "value"],
	        "additionalProperties": false
	      }
	    }
	  },
	  {
	    "type": "function",
	    "function": {
	      "name": "run_dotnet",
	      "description": "Run dotnet build, test, or publish on a .csproj/.sln inside the workspace. Asks the user to approve first.",
	      "parameters": {
	        "type": "object",
	        "properties": {
	          "action": { "type": "string", "enum": ["build", "test", "publish"] },
	          "target": { "type": "string", "description": "Relative path to .csproj or .sln (optional for build/test)" }
	        },
	        "required": ["action"],
	        "additionalProperties": false
	      }
	    }
	  },
	  {
	    "type": "function",
	    "function": {
	      "name": "run_cmake",
	      "description": "Configure or build a C++/CUDA CMake project (such as stable-diffusion.cpp) in the workspace. Auto-detects a subfolder containing CMakeLists.txt if not in workspace root. Asks the user to approve first.",
	      "parameters": {
	        "type": "object",
	        "properties": {
	          "action": { "type": "string", "enum": ["configure_cuda", "configure_cpu", "build"] },
	          "target": { "type": "string", "description": "Optional CMake build target (e.g. sd-cli) for action=build" },
	          "subdir": { "type": "string", "description": "Optional relative subfolder containing CMakeLists.txt (e.g. stable-diffusion.cpp)" }
	        },
	        "required": ["action"],
	        "additionalProperties": false
	      }
	    }
	  }
	]
	""")!.AsArray();

	public CodingTools(string workspace, Func<string, string, Task<bool>> approve, string? testCopyFolder = null)
	{
		root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(workspace));
		if (!Directory.Exists(root))
		{
			throw new DirectoryNotFoundException("The selected workspace folder no longer exists.");
		}
		this.approve = approve;
		this.testCopyFolder = (testCopyFolder ?? "").Trim();
	}

	public async Task<string> ExecuteAsync(string name, string arguments, CancellationToken ct)
	{
		try
		{
			using JsonDocument doc = JsonDocument.Parse(string.IsNullOrWhiteSpace(arguments) ? "{}" : arguments);
			JsonElement a = doc.RootElement;
			string Str(string key) => a.TryGetProperty(key, out JsonElement v) && v.ValueKind == JsonValueKind.String ? (v.GetString() ?? "") : "";
			bool Bool(string key) => a.TryGetProperty(key, out JsonElement v) && v.ValueKind == JsonValueKind.True;

			switch (name)
			{
				case "edit_file":
				{
					PreparedEdit edit = CodingToolsCore.PrepareEdit(root, Str("path"), Str("target"), Str("replacement"));
					if (!await approve("Allow file edit?", edit.Preview))
					{
						return JsonSerializer.Serialize(new { denied = true, message = "The user denied this file edit." });
					}
					CodingToolsCore.Apply(edit);
					return JsonSerializer.Serialize(new { ok = true, path = edit.RelativePath });
				}
				case "write_file":
				{
					PreparedEdit edit = CodingToolsCore.PrepareWrite(root, Str("path"), Str("content"), Bool("overwrite"));
					if (!await approve("Allow file write?", edit.Preview))
					{
						return JsonSerializer.Serialize(new { denied = true, message = "The user denied this file write." });
					}
					CodingToolsCore.Apply(edit);
					return JsonSerializer.Serialize(new { ok = true, path = edit.RelativePath });
				}
				case "git_info":
				{
					string action = Str("action").Trim().ToLowerInvariant();
					List<string> args = action switch
					{
						"status" => new List<string> { "status", "--short", "--branch" },
						"diff" => new List<string> { "diff", "--stat", "-p" },
						"branch" => new List<string> { "branch", "--show-current" },
						"log" => new List<string> { "log", "-n", "10", "--oneline" },
						_ => throw new ArgumentException("git_info action must be status, diff, branch, or log.")
					};
					return await RunProcessAsync("git", args, TimeSpan.FromSeconds(20), ct);
				}
				case "git_action":
				{
					string action = Str("action").Trim().ToLowerInvariant();
					string val = Str("value").Trim();
					if (action == "create_branch")
					{
						string branch = CodingToolsCore.ValidateBranchName(val);
						if (!await approve("Allow git branch creation?", $"git checkout -b {branch}\n\nWorkspace: {root}"))
						{
							return JsonSerializer.Serialize(new { denied = true, message = "The user denied creating the git branch." });
						}
						return await RunProcessAsync("git", new List<string> { "checkout", "-b", branch }, TimeSpan.FromSeconds(20), ct);
					}
					if (action == "commit")
					{
						if (val.Length == 0 || val.Length > 200)
						{
							throw new ArgumentException("Commit message must be 1 to 200 characters.");
						}
						// Refuse committing directly to main/master.
						(int code, string currentBranch, _) = await RunRawAsync("git", new List<string> { "branch", "--show-current" }, TimeSpan.FromSeconds(10), ct);
						string cur = currentBranch.Trim();
						if (code == 0 && (cur.Equals("main", StringComparison.OrdinalIgnoreCase) || cur.Equals("master", StringComparison.OrdinalIgnoreCase)))
						{
							throw new InvalidOperationException("Refusing to commit directly to main/master. Create a feature branch first with git_action(create_branch).");
						}
						(_, string statusText, _) = await RunRawAsync("git", new List<string> { "status", "--short" }, TimeSpan.FromSeconds(10), ct);
						if (!await approve("Allow git commit?", $"Branch: {cur}\nMessage: {val}\n\nFiles:\n{statusText.Trim()}"))
						{
							return JsonSerializer.Serialize(new { denied = true, message = "The user denied this git commit." });
						}
						(int addCode, string addOut, string addErr) = await RunRawAsync("git", new List<string> { "add", "-A" }, TimeSpan.FromSeconds(20), ct);
						if (addCode != 0)
						{
							return JsonSerializer.Serialize(new { exit_code = addCode, output = Truncate(addOut + "\n" + addErr, 8000) });
						}
						return await RunProcessAsync("git", new List<string> { "commit", "-m", val }, TimeSpan.FromSeconds(20), ct);
					}
					throw new ArgumentException("git_action must be create_branch or commit.");
				}
				case "run_dotnet":
				{
					string action = Str("action").Trim().ToLowerInvariant();
					string rawTarget = Str("target");
					if (string.IsNullOrWhiteSpace(rawTarget))
					{
						rawTarget = Str("project");
					}
					string target = CodingToolsCore.ValidateDotnetTarget(root, rawTarget);
					if (target.Length == 0 && Directory.GetFiles(root, "*.sln").Length == 0 && Directory.GetFiles(root, "*.csproj").Length == 0)
					{
						if (action == "test" && File.Exists(Path.Combine(root, "companion", "Aquila.Companion.Tests", "Aquila.Companion.Tests.csproj")))
						{
							target = Path.Combine("companion", "Aquila.Companion.Tests", "Aquila.Companion.Tests.csproj");
						}
						else if (File.Exists(Path.Combine(root, "src", "AquilaLocal.csproj")))
						{
							target = Path.Combine("src", "AquilaLocal.csproj");
						}
					}
					List<string> args;
					if (action == "build")
					{
						args = new List<string> { "build" };
						if (target.Length > 0) args.Add(target);
						args.Add("-nologo");
					}
					else if (action == "test")
					{
						args = new List<string> { "test" };
						if (target.Length > 0) args.Add(target);
						args.Add("-nologo");
					}
					else if (action == "publish")
					{
						string proj = target.Length > 0 ? target : "src/AquilaLocal.csproj";
						args = new List<string>
						{
							"publish", proj,
							"-c", "Release",
							"-r", "win-x64",
							"-o", "out-local",
							"-p:PublishSingleFile=true",
							"-p:SelfContained=true",
							"-p:EnableCompressionInSingleFile=true",
							"-nologo"
						};
					}
					else
					{
						throw new ArgumentException("run_dotnet action must be build, test, or publish.");
					}
					string cmdPreview = "dotnet " + string.Join(" ", args);
					if (!await approve("Allow dotnet command?", $"{cmdPreview}\n\nWorkspace: {root}"))
					{
						return JsonSerializer.Serialize(new { denied = true, message = "The user denied running dotnet." });
					}
					if (action == "publish")
					{
						(int code, string stdout, string stderr) = await RunRawAsync("dotnet", args, TimeSpan.FromMinutes(4), ct);
						string combined = (stdout + (stderr.Length > 0 ? "\n" + stderr : "")).Trim();
						string deployNote = "";
						if (code == 0 && testCopyFolder.Length > 0)
						{
							(bool ok, string msg) = StagingDeploy.DeployToTestCopy(root, testCopyFolder);
							deployNote = (ok ? "Auto-deployed to test copy: " : "Test copy auto-deploy failed: ") + msg;
						}
						return JsonSerializer.Serialize(new
						{
							exit_code = code,
							ok = code == 0,
							output = Truncate(combined, 12000),
							test_copy = deployNote
						});
					}
					return await RunProcessAsync("dotnet", args, TimeSpan.FromMinutes(4), ct);
				}
				case "run_cmake":
				{
					string action = Str("action").Trim().ToLowerInvariant();
					string target = CodingToolsCore.ValidateCmakeTarget(Str("target"));
					string workDir = ResolveCmakeWorkDir(Str("subdir"));
					string cmakeExe = File.Exists(@"C:\Program Files\CMake\bin\cmake.exe") ? @"C:\Program Files\CMake\bin\cmake.exe" : "cmake";
					(string? vcvars, string? ninja, string? vcvarsVer) = FindVisualStudioTools();
					string? cudaRoot = FindCudaToolkit();

					List<string> cmakeArgs;
					if (action == "configure_cuda")
					{
						cmakeArgs = new List<string>();
						if (ninja != null)
						{
							cmakeArgs.AddRange(new[] { "-G", "Ninja", "-DCMAKE_MAKE_PROGRAM=" + ninja });
						}
						cmakeArgs.AddRange(new[]
						{
							"-B", "build",
							"-DCMAKE_BUILD_TYPE=Release",
							"-DSD_CUDA=ON",
							"-DCMAKE_CUDA_ARCHITECTURES=native"
						});
						if (cudaRoot != null)
						{
							string cudaForward = cudaRoot.Replace('\\', '/');
							cmakeArgs.Add("-DCUDAToolkit_ROOT=" + cudaForward);
							cmakeArgs.Add("-DCMAKE_CUDA_COMPILER=" + cudaForward + "/bin/nvcc.exe");
						}
						if (vcvarsVer == null)
						{
							cmakeArgs.Add("-DCMAKE_CUDA_FLAGS=-allow-unsupported-compiler");
						}
					}
					else if (action == "configure_cpu")
					{
						cmakeArgs = new List<string>();
						if (ninja != null)
						{
							cmakeArgs.AddRange(new[] { "-G", "Ninja", "-DCMAKE_MAKE_PROGRAM=" + ninja });
						}
						cmakeArgs.AddRange(new[] { "-B", "build", "-DCMAKE_BUILD_TYPE=Release" });
					}
					else if (action == "build")
					{
						cmakeArgs = new List<string> { "--build", "build", "--config", "Release", "--parallel" };
						if (target.Length > 0)
						{
							cmakeArgs.Add("--target");
							cmakeArgs.Add(target);
						}
					}
					else
					{
						throw new ArgumentException("run_cmake action must be configure_cuda, configure_cpu, or build.");
					}
					string cmdPreview = "cmake " + string.Join(" ", cmakeArgs);
					if (!await approve("Allow CMake command?", $"{cmdPreview}\n\nDirectory: {workDir}"))
					{
						return JsonSerializer.Serialize(new { denied = true, message = "The user denied running CMake." });
					}
					if ((action == "configure_cuda" || action == "configure_cpu") && ninja != null)
					{
						// Clear stale MSBuild cache if switching generators to Ninja.
						string cacheFile = Path.Combine(workDir, "build", "CMakeCache.txt");
						if (File.Exists(cacheFile) && !File.ReadAllText(cacheFile).Contains("CMAKE_GENERATOR:INTERNAL=Ninja", StringComparison.Ordinal))
						{
							try { Directory.Delete(Path.Combine(workDir, "build"), recursive: true); } catch { }
						}
					}
					if (vcvars != null)
					{
						static string Q(string s) => s.Contains(' ') ? "\"" + s + "\"" : s;
						string verArg = vcvarsVer != null ? (" -vcvars_ver=" + vcvarsVer) : "";
						string bat = Path.Combine(Path.GetTempPath(), $"aquila-cmake-{Guid.NewGuid():N}.bat");
						string script = $"@echo off\r\ncall \"{vcvars}\"{verArg} >nul\r\n{Q(cmakeExe)} " + string.Join(" ", cmakeArgs.ConvertAll(Q)) + "\r\nexit /b %ERRORLEVEL%\r\n";
						File.WriteAllText(bat, script, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
						try
						{
							return await RunProcessAsync("cmd.exe", new List<string> { "/c", bat }, TimeSpan.FromMinutes(15), ct, workDir);
						}
						finally
						{
							try { File.Delete(bat); } catch { }
						}
					}
					return await RunProcessAsync(cmakeExe, cmakeArgs, TimeSpan.FromMinutes(15), ct, workDir);
				}
				default:
					throw new ArgumentException("Unknown coding tool: " + name);
			}
		}
		catch (OperationCanceledException)
		{
			throw;
		}
		catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is ArgumentException || ex is JsonException || ex is InvalidOperationException || ex is System.ComponentModel.Win32Exception)
		{
			return JsonSerializer.Serialize(new { error = ex.Message });
		}
	}

	private static (string? VcVars, string? Ninja, string? VcVarsVer) FindVisualStudioTools()
	{
		string[] years = { "18", "2026", "2022", "2019" };
		string[] editions = { "Community", "Professional", "Enterprise", "BuildTools" };
		foreach (string y in years)
		{
			foreach (string ed in editions)
			{
				string vsDir = Path.Combine(@"C:\Program Files\Microsoft Visual Studio", y, ed);
				string vcvars = Path.Combine(vsDir, "VC", "Auxiliary", "Build", "vcvars64.bat");
				if (File.Exists(vcvars))
				{
					string ninja = Path.Combine(vsDir, "Common7", "IDE", "CommonExtensions", "Microsoft", "CMake", "Ninja", "ninja.exe");
					// Prefer MSVC 14.4x (v143) when installed alongside newer VS 2026 (14.5x) for CUDA 12.9 compatibility.
					string? v143 = null;
					string msvcDir = Path.Combine(vsDir, "VC", "Tools", "MSVC");
					if (Directory.Exists(msvcDir))
					{
						foreach (string d in Directory.GetDirectories(msvcDir, "14.4*"))
						{
							v143 = Path.GetFileName(d);
						}
					}
					return (vcvars, File.Exists(ninja) ? ninja : null, v143);
				}
			}
		}
		return (null, null, null);
	}

	private static string? FindCudaToolkit()
	{
		string cudaBase = @"C:\Program Files\NVIDIA GPU Computing Toolkit\CUDA";
		if (!Directory.Exists(cudaBase))
		{
			return null;
		}
		string? best = null;
		foreach (string dir in Directory.GetDirectories(cudaBase, "v*"))
		{
			if (File.Exists(Path.Combine(dir, "bin", "nvcc.exe")))
			{
				if (best == null || string.Compare(Path.GetFileName(dir), Path.GetFileName(best), StringComparison.OrdinalIgnoreCase) > 0)
				{
					best = dir;
				}
			}
		}
		return best;
	}

	private string ResolveCmakeWorkDir(string subdir)
	{
		string sub = (subdir ?? "").Trim();
		if (sub.Length > 0)
		{
			if (Path.IsPathRooted(sub) || sub.Contains(':'))
			{
				throw new UnauthorizedAccessException("subdir must be a relative path inside the workspace.");
			}
			string full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(Path.Combine(root, sub)));
			string prefix = root + Path.DirectorySeparatorChar;
			if (!full.Equals(root, StringComparison.OrdinalIgnoreCase) && !full.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
			{
				throw new UnauthorizedAccessException("subdir is outside the workspace.");
			}
			if (!Directory.Exists(full))
			{
				throw new DirectoryNotFoundException($"Subfolder not found: {sub}");
			}
			return full;
		}
		if (File.Exists(Path.Combine(root, "CMakeLists.txt")))
		{
			return root;
		}
		// Auto-detect a single immediate subfolder containing CMakeLists.txt (e.g. C:\Diffusion Experiment\stable-diffusion.cpp).
		List<string> matches = new List<string>();
		foreach (string dir in Directory.GetDirectories(root))
		{
			if (File.Exists(Path.Combine(dir, "CMakeLists.txt")))
			{
				matches.Add(dir);
			}
		}
		return matches.Count == 1 ? matches[0] : root;
	}

	private async Task<string> RunProcessAsync(string exe, List<string> args, TimeSpan timeout, CancellationToken ct, string? workingDirectory = null)
	{
		try
		{
			(int code, string stdout, string stderr) = await RunRawAsync(exe, args, timeout, ct, workingDirectory);
			string combined = (stdout + (stderr.Length > 0 ? "\n" + stderr : "")).Trim();
			return JsonSerializer.Serialize(new
			{
				exit_code = code,
				ok = code == 0,
				output = Truncate(combined, 12000)
			});
		}
		catch (System.ComponentModel.Win32Exception) when (exe == "dotnet")
		{
			return JsonSerializer.Serialize(new
			{
				error = "dotnet SDK was not found on this PC. Install the .NET 8 SDK to build and test locally, or push your branch to GitHub Actions."
			});
		}
		catch (System.ComponentModel.Win32Exception) when (exe.Contains("cmake", StringComparison.OrdinalIgnoreCase))
		{
			return JsonSerializer.Serialize(new
			{
				error = "cmake was not found. Install CMake (Kitware.CMake) and restart Aquila."
			});
		}
		catch (System.ComponentModel.Win32Exception) when (exe == "git")
		{
			return JsonSerializer.Serialize(new
			{
				error = "git was not found on PATH."
			});
		}
	}

	private async Task<(int ExitCode, string StdOut, string StdErr)> RunRawAsync(string exe, List<string> args, TimeSpan timeout, CancellationToken ct, string? workingDirectory = null)
	{
		ProcessStartInfo info = new ProcessStartInfo
		{
			FileName = exe,
			WorkingDirectory = workingDirectory ?? root,
			UseShellExecute = false,
			CreateNoWindow = true,
			RedirectStandardOutput = true,
			RedirectStandardError = true,
			StandardOutputEncoding = Encoding.UTF8,
			StandardErrorEncoding = Encoding.UTF8
		};
		foreach (string arg in args)
		{
			info.ArgumentList.Add(arg);
		}
		using Process p = new Process { StartInfo = info };
		p.Start();
		Task<string> outTask = p.StandardOutput.ReadToEndAsync(ct);
		Task<string> errTask = p.StandardError.ReadToEndAsync(ct);
		using CancellationTokenSource limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
		limit.CancelAfter(timeout);
		try
		{
			await p.WaitForExitAsync(limit.Token);
		}
		catch (OperationCanceledException)
		{
			try { p.Kill(entireProcessTree: true); } catch { }
			if (ct.IsCancellationRequested) throw;
			throw new IOException($"{exe} timed out after {timeout.TotalSeconds:0} seconds.");
		}
		return (p.ExitCode, await outTask, await errTask);
	}

	private static string Truncate(string s, int max) => s.Length <= max ? s : s.Substring(0, max) + "\n… (truncated)";

	/// <summary>Scrollable monospace confirmation dialog for file diffs, git writes, and dotnet/cmake commands.</summary>
	public static CodingApproval ConfirmAction(Window owner, string title, string detail)
	{
		AquilaWindow win = new AquilaWindow
		{
			Title = "Aquila · " + title,
			Owner = owner,
			Width = 740,
			Height = 540,
			MinWidth = 540,
			MinHeight = 360,
			WindowStartupLocation = WindowStartupLocation.CenterOwner,
			CloseOnEscape = true
		};
		TextBox preview = new TextBox
		{
			Text = detail,
			IsReadOnly = true,
			AcceptsReturn = true,
			TextWrapping = TextWrapping.NoWrap,
			FontFamily = Ui.FontMono,
			FontSize = 12,
			VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
			HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
			VerticalContentAlignment = VerticalAlignment.Top
		};
		CodingApproval decision = CodingApproval.Deny;
		Button deny = Ui.Button("Deny", "Btn.Secondary", delegate { win.Close(); });
		Button allowChat = Ui.Button("Allow all in this chat", "Btn.Secondary", delegate
		{
			decision = CodingApproval.AllowChat;
			win.DialogResult = true;
		});
		Button allow = Ui.Button("Allow once", "Btn.Primary", delegate
		{
			decision = CodingApproval.AllowOnce;
			win.DialogResult = true;
		});
		Grid body = new Grid();
		body.Children.Add(preview);
		win.Content = Ui.DialogScaffold(title, "Review this workspace action before allowing Aquila to run it.", body, null, deny, allowChat, allow);
		win.ShowDialog();
		return decision;
	}
}

public enum CodingApproval
{
	Deny,
	AllowOnce,
	AllowChat
}
