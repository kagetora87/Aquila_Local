using System;
using System.Diagnostics;
using System.IO;
using System.Text;

namespace AquilaLocal;

/// <summary>
/// Safe Main <-> Test Copy self-update workflow:
/// - Main runs Coding Mode and auto-copies out-local\Aquila Local.exe into TestCopyFolder on publish.
/// - Test Copy lets the user verify the build safely, then click "Promote this build to Main…" to back up
///   Main's exe to .bak, swap in the tested exe, and relaunch Main.
/// </summary>
public static class StagingDeploy
{
	public static string RunningFolder => Path.TrimEndingDirectorySeparator(Path.GetFullPath(AppContext.BaseDirectory));

	public static string RunningExe => Path.Combine(RunningFolder, "Aquila Local.exe");

	public static bool SameFolder(string? a, string? b)
	{
		if (string.IsNullOrWhiteSpace(a) || string.IsNullOrWhiteSpace(b))
		{
			return false;
		}
		try
		{
			string pa = Path.TrimEndingDirectorySeparator(Path.GetFullPath(a.Trim()));
			string pb = Path.TrimEndingDirectorySeparator(Path.GetFullPath(b.Trim()));
			return pa.Equals(pb, StringComparison.OrdinalIgnoreCase);
		}
		catch (Exception)
		{
			return false;
		}
	}

	/// <summary>Copies workspaceRoot\out-local\Aquila Local.exe into testCopyFolder (backing up its previous exe to .bak).</summary>
	public static (bool Ok, string Message) DeployToTestCopy(string workspaceRoot, string testCopyFolder)
	{
		try
		{
			if (string.IsNullOrWhiteSpace(testCopyFolder))
			{
				return (false, "No test copy folder is configured.");
			}
			string destDir = Path.TrimEndingDirectorySeparator(Path.GetFullPath(testCopyFolder.Trim()));
			if (!Directory.Exists(destDir))
			{
				return (false, $"Test copy folder does not exist: {destDir}");
			}
			if (SameFolder(destDir, RunningFolder))
			{
				return (false, "Test copy folder cannot be the currently running app folder.");
			}
			string sourceExe = Path.Combine(Path.GetFullPath(workspaceRoot), "out-local", "Aquila Local.exe");
			if (!File.Exists(sourceExe))
			{
				return (false, $"Published executable not found at {sourceExe}");
			}
			string destExe = Path.Combine(destDir, "Aquila Local.exe");
			if (File.Exists(destExe))
			{
				File.Copy(destExe, destExe + ".bak", overwrite: true);
			}
			File.Copy(sourceExe, destExe, overwrite: true);
			return (true, $"Updated test copy at {destExe} (previous copy backed up to .bak).");
		}
		catch (IOException ex)
		{
			return (false, $"Could not update test copy (close it first if it's running): {ex.Message}");
		}
		catch (UnauthorizedAccessException ex)
		{
			return (false, $"Permission denied updating test copy: {ex.Message}");
		}
	}

	/// <summary>Launches Aquila Local.exe from the configured test copy folder.</summary>
	public static void LaunchTestCopy(string testCopyFolder)
	{
		string dir = Path.TrimEndingDirectorySeparator(Path.GetFullPath(testCopyFolder.Trim()));
		string exe = Path.Combine(dir, "Aquila Local.exe");
		if (!File.Exists(exe))
		{
			throw new FileNotFoundException($"Aquila Local.exe was not found in {dir}.");
		}
		Process.Start(new ProcessStartInfo
		{
			FileName = exe,
			WorkingDirectory = dir,
			UseShellExecute = true
		});
	}

	/// <summary>
	/// Launches a tiny external PowerShell swapper that waits for this process to exit, backs up
	/// mainAppFolder\Aquila Local.exe to .bak, copies the currently running exe over it, and launches Main.
	/// Caller should shut down the current application right after this returns.
	/// </summary>
	public static void StartPromoteToMain(string mainAppFolder)
	{
		if (string.IsNullOrWhiteSpace(mainAppFolder))
		{
			throw new ArgumentException("No Main app folder is configured.");
		}
		string mainDir = Path.TrimEndingDirectorySeparator(Path.GetFullPath(mainAppFolder.Trim()));
		if (!Directory.Exists(mainDir))
		{
			throw new DirectoryNotFoundException($"Main app folder does not exist: {mainDir}");
		}
		if (SameFolder(mainDir, RunningFolder))
		{
			throw new InvalidOperationException("You are already running from the Main app folder.");
		}
		string sourceExe = RunningExe;
		if (!File.Exists(sourceExe))
		{
			throw new FileNotFoundException($"Current executable not found: {sourceExe}");
		}
		string mainExe = Path.Combine(mainDir, "Aquila Local.exe");
		int pid = Environment.ProcessId;
		string scriptPath = Path.Combine(Path.GetTempPath(), $"aquila-promote-{Guid.NewGuid():N}.ps1");

		static string PsQuote(string s) => "'" + s.Replace("'", "''") + "'";
		string script = $@"
$ErrorActionPreference = 'Stop'
$pidToWait = {pid}
$sourceExe = {PsQuote(sourceExe)}
$mainDir = {PsQuote(mainDir)}
$mainExe = {PsQuote(mainExe)}
$bakExe = $mainExe + '.bak'

for ($i = 0; $i -lt 40; $i++) {{
    if (-not (Get-Process -Id $pidToWait -ErrorAction SilentlyContinue)) {{ break }}
    Start-Sleep -Milliseconds 250
}}

# Retry copy in case Main is still closing
$copied = $false
for ($i = 0; $i -lt 30; $i++) {{
    try {{
        if (Test-Path $mainExe) {{
            Copy-Item -LiteralPath $mainExe -Destination $bakExe -Force
        }}
        Copy-Item -LiteralPath $sourceExe -Destination $mainExe -Force
        $copied = $true
        break
    }} catch {{
        Start-Sleep -Milliseconds 500
    }}
}}

if ($copied) {{
    Start-Process -FilePath $mainExe -WorkingDirectory $mainDir
}} else {{
    Add-Type -AssemblyName PresentationFramework
    [System.Windows.MessageBox]::Show('Could not update Main because Aquila Local.exe in ' + $mainDir + ' is still open. Close Main and try Promote again.', 'Aquila Local', 'OK', 'Warning') | Out-Null
}}
Remove-Item -LiteralPath $PSCommandPath -Force -ErrorAction SilentlyContinue
";
		File.WriteAllText(scriptPath, script, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
		Process.Start(new ProcessStartInfo
		{
			FileName = "powershell.exe",
			Arguments = $"-NoProfile -ExecutionPolicy Bypass -WindowStyle Hidden -File \"{scriptPath}\"",
			UseShellExecute = false,
			CreateNoWindow = true
		});
	}
}
