using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Threading;
using AquilaLocal.Companion;
using AquilaLocal.Companion.Cores;

namespace AquilaLocal;

/// <summary>What the Companions window needs to back up and restore companion cores.</summary>
public sealed class CoreActions
{
	public required Func<PersonaCores> Cores { get; init; }

	/// <summary>Makes cores in the background (one persona, or everyone when null) and reports a line for the person.</summary>
	public required Func<string?, Task<string>> BackUp { get; init; }

	public required Func<bool> Daily { get; init; }

	public required Action<bool> SetDaily { get; init; }

	public required Func<string> CopyFolder { get; init; }

	public required Action<string> SetCopyFolder { get; init; }
}

public partial class MainWindow
{
	/// <summary>Cores: one backup file per companion in the Cores folder beside Data.</summary>
	private PersonaCores Cores => new PersonaCores(store.Root);

	private int coresRunning;

	private DispatcherTimer? coreTimer;

	private bool restartAfterClose;

	private string? coreRestoreNotice;

	/// <summary>
	/// Runs a restore asked for before the last restart. Called before anything opens the companions' files.
	/// </summary>
	private void ApplyPendingCoreRestore()
	{
		try
		{
			PersonaCores.PendingResult? done = Cores.ApplyPending(DateTimeOffset.Now);
			if (done?.Restored is RestoreResult r)
			{
				CoreLog("Restored " + r.Name + ": " + r.Replaced + " of their own files, " + r.AddedBack + " missing shared files put back, " + r.KeptNewer + " newer shared files kept" + (r.SafetyCore != null ? "; saved first as " + r.SafetyCore : "") + ".");
				coreRestoreNotice = r.Name + " is back as they were in that core." + (r.SafetyCore != null ? "\n\nWho they were just before is saved as a core too (\"" + Path.GetFileName(r.SafetyCore) + "\"), so you can go back with Restore if you change your mind." : (r.Registered ? "\n\nThey've been added to your companions." : ""));
			}
			else if (done?.Removed is PersonaCores.RemoveResult x)
			{
				CoreLog("Removed " + x.Name + " (" + x.PersonaId + "): " + x.FoldersRemoved + " folders, " + x.ChatsRemoved + " of their own chats; saved first as " + x.Core + (x.AvatarKept ? "; avatar kept (another companion uses it)" : "") + ".");
				coreRestoreNotice = x.Name + " has been removed. Everything about them is saved in the core \"" + Path.GetFileName(x.Core) + "\" in the Cores folder, which is kept for good: Companions → Restore from a core… brings them back exactly as they were." + (x.AvatarKept ? "\n\nTheir avatar was kept because another companion uses it too." : "");
			}
		}
		catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is InvalidDataException || ex is PersonaConfigException || ex is Microsoft.Data.Sqlite.SqliteException || ex is System.Text.Json.JsonException)
		{
			App.LogError(ex);
			coreRestoreNotice = "That didn't go through: " + ex.Message;
		}
	}

	/// <summary>Shows how the restore went, and starts the daily backups.</summary>
	private void StartCores()
	{
		base.Loaded += delegate
		{
			if (coreRestoreNotice != null)
			{
				string text = coreRestoreNotice;
				coreRestoreNotice = null;
				base.Dispatcher.InvokeAsync(() => AquilaDialog.Alert(this, "Companion cores", text), DispatcherPriority.ApplicationIdle);
			}
		};
		base.Closed += delegate
		{
			coreTimer?.Stop();
			if (restartAfterClose)
			{
				StartAgain();
			}
		};
		// First look 10 minutes after starting (so starting up stays quick), then every half hour.
		coreTimer = new DispatcherTimer { Interval = TimeSpan.FromMinutes(10) };
		coreTimer.Tick += delegate
		{
			coreTimer.Interval = TimeSpan.FromMinutes(30);
			if (settings.CoresDaily)
			{
				_ = DailyCoresAsync();
			}
		};
		coreTimer.Start();
	}

	private async Task DailyCoresAsync()
	{
		try
		{
			PersonaCores cores = Cores;
			if (!await Task.Run(() => cores.Due(DateTimeOffset.Now, TimeSpan.FromHours(20))))
			{
				return;
			}
			await BackUpCoresAsync(null, CoreKinds.Daily);
		}
		catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is PersonaConfigException)
		{
			App.LogError(ex);
		}
	}

	/// <summary>
	/// Makes cores (one persona, or everyone) off the screen's thread, copies them to the extra folder if one is set,
	/// and returns a plain line saying what happened. Only one backup runs at a time.
	/// </summary>
	private async Task<string> BackUpCoresAsync(string? personaId, string kind)
	{
		if (Interlocked.Exchange(ref coresRunning, 1) == 1)
		{
			return "A backup is already running; it'll be done in a moment.";
		}
		try
		{
			PersonaCores cores = Cores;
			string copyTo = (settings.CoresCopyFolder ?? "").Trim();
			return await Task.Run(delegate
			{
				DateTimeOffset now = DateTimeOffset.Now;
				var made = new System.Collections.Generic.List<CoreInfo>();
				var problems = new System.Collections.Generic.List<string>();
				if (personaId == null)
				{
					(made, problems) = cores.MakeAll(kind, now);
				}
				else
				{
					try
					{
						made.Add(cores.Make(personaId, kind, now));
					}
					catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is PersonaConfigException || ex is InvalidDataException || ex is Microsoft.Data.Sqlite.SqliteException)
					{
						problems.Add(ex.Message);
					}
				}
				string copied = "";
				if (copyTo.Length > 0 && made.Count > 0)
				{
					try
					{
						foreach (CoreInfo c in made)
						{
							cores.CopyTo(c, copyTo);
						}
						copied = " A copy is in " + copyTo + ".";
					}
					catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is NotSupportedException || ex is ArgumentException)
					{
						problems.Add("Couldn't copy to " + copyTo + ": " + ex.Message);
					}
				}
				foreach (CoreInfo c in made)
				{
					CoreLog("Made " + c.Manifest.Kind + " core for " + c.Manifest.Name + ": " + c.File + " (" + c.Manifest.Files.Count + " files, " + Size(c.Bytes) + ")");
				}
				foreach (string p in problems)
				{
					CoreLog("Problem: " + p);
				}
				string done = made.Count == 0 ? "" : (made.Count == 1 ? "Saved " + made[0].Manifest.Name + "'s core (" + Size(made[0].Bytes) + ")." : "Saved " + made.Count + " cores (" + Size(made.Sum(c => c.Bytes)) + " in all).") + copied;
				return (done + (problems.Count > 0 ? " Problems: " + string.Join(" ", problems) : "")).Trim();
			});
		}
		finally
		{
			Interlocked.Exchange(ref coresRunning, 0);
		}
	}

	internal static string Size(long bytes) =>
		bytes >= 1L << 30 ? (bytes / (double)(1L << 30)).ToString("0.0", CultureInfo.InvariantCulture) + " GB"
		: bytes >= 1L << 20 ? (bytes / (double)(1L << 20)).ToString("0", CultureInfo.InvariantCulture) + " MB"
		: Math.Max(1, bytes / 1024).ToString(CultureInfo.InvariantCulture) + " KB";

	private void CoreLog(string line)
	{
		try
		{
			string folder = Path.Combine(store.Root, "logs");
			Directory.CreateDirectory(folder);
			File.AppendAllText(Path.Combine(folder, "cores.log"), DateTimeOffset.Now.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture) + "  " + line + Environment.NewLine);
		}
		catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
		{
		}
	}

	private CoreActions CoreActionsFor() => new CoreActions
	{
		Cores = () => Cores,
		BackUp = id => BackUpCoresAsync(id, CoreKinds.Manual),
		Daily = () => settings.CoresDaily,
		SetDaily = on =>
		{
			settings.CoresDaily = on;
			SaveCoreSettings();
		},
		CopyFolder = () => settings.CoresCopyFolder ?? "",
		SetCopyFolder = folder =>
		{
			settings.CoresCopyFolder = folder;
			SaveCoreSettings();
		}
	};

	private void SaveCoreSettings()
	{
		try
		{
			store.SaveSettings(settings);
		}
		catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
		{
			App.LogError(ex);
		}
	}

	/// <summary>Notes the core to restore, then closes Aquila and opens it again (the restore runs before anything loads).</summary>
	private void RestoreAndRestart(string zipPath)
	{
		try
		{
			Cores.QueueRestore(zipPath);
		}
		catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is InvalidDataException || ex is System.Text.Json.JsonException)
		{
			AquilaDialog.Alert(this, "Restore from a core", "That core can't be used, so nothing was changed: " + ex.Message);
			return;
		}
		// Closing finishes on its own (it waits for a reply being written, then saves and shuts everything down);
		// once the window is gone, Aquila starts again and the restore runs first.
		restartAfterClose = true;
		Close();
	}

	/// <summary>Notes the companion to remove, then restarts Aquila; the removal runs before anything opens their files.</summary>
	private void RemoveAndRestart(string personaId)
	{
		try
		{
			Cores.QueueRemoval(personaId);
		}
		catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is PersonaConfigException)
		{
			AquilaDialog.Alert(this, "Remove companion", "Nothing was changed: " + ex.Message);
			return;
		}
		restartAfterClose = true;
		Close();
	}

	private static void StartAgain()
	{
		try
		{
			string? exe = Environment.ProcessPath;
			if (string.IsNullOrEmpty(exe))
			{
				return;
			}
			var info = new ProcessStartInfo(exe) { UseShellExecute = false, WorkingDirectory = AppContext.BaseDirectory };
			string[] args = Environment.GetCommandLineArgs().Skip(1).ToArray();
			for (int i = 0; i < args.Length; i++)
			{
				if (args[i] == "--after-pid")
				{
					i++;
					continue;
				}
				info.ArgumentList.Add(args[i]);
			}
			info.ArgumentList.Add("--after-pid");
			info.ArgumentList.Add(Environment.ProcessId.ToString(CultureInfo.InvariantCulture));
			Process.Start(info);
		}
		catch (Exception ex) when (ex is System.ComponentModel.Win32Exception || ex is InvalidOperationException || ex is IOException)
		{
			App.LogError(ex);
		}
	}
}
