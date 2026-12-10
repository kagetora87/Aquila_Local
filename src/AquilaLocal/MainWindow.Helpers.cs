using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Threading;
using AquilaLocal.Companion.Helpers;
using AquilaLocal.Companion.Pictures;

namespace AquilaLocal;

/// <summary>
/// Your other PCs (Aquila Helper): pictures and background chores go to them when they're on, the model can be
/// shared across their cards when you ask for it, and everything falls back to this laptop when they're off.
/// </summary>
public partial class MainWindow
{
	private HelperHub? helperHub;

	private DispatcherTimer? helperTimer;

	private readonly CancellationTokenSource helperStop = new CancellationTokenSource();

	/// <summary>The paired PCs with their codes decrypted, rebuilt on the UI thread whenever the list changes.</summary>
	private volatile IReadOnlyList<HelperPc> helperSnapshot = Array.Empty<HelperPc>();

	private string lastChoreProblem = "";

	internal HelperHub HelperHub => helperHub!;

	private void InitializeHelpers()
	{
		settings.Helpers ??= new HelperOptions();
		settings.Helpers.Pcs ??= new List<HelperPcSettings>();
		RebuildHelperSnapshot();
		helperHub = new HelperHub(() => helperSnapshot);
		speech.Remote = SpeakOnHelperAsync;
		helperHub.Moved += delegate(string id, string address)
		{
			base.Dispatcher.InvokeAsync(delegate
			{
				HelperPcSettings? pc = settings.Helpers.Pcs.FirstOrDefault((HelperPcSettings p) => p.Id == id);
				if (pc != null && pc.Address != address)
				{
					pc.Address = address;
					RebuildHelperSnapshot();
					SaveHelperSettings();
				}
			});
		};
		helperHub.ChoresDone += delegate(string name, string problem)
		{
			// One line in the status bar the first time a helper's chores fail, not a pop-up for every one.
			if (problem.Length > 0 && problem != lastChoreProblem)
			{
				lastChoreProblem = problem;
				base.Dispatcher.InvokeAsync(() => StatusText.Text = name + " couldn't do a background job, so this laptop did it (" + problem.Truncate(140) + ")");
			}
			else if (problem.Length == 0)
			{
				lastChoreProblem = "";
			}
		};
		engine.ChoreRoute = (payload, stream, ct) => helperHub.TryChoresAsync(payload, stream, ct);
		engine.WantPool = () => settings.Helpers.Pool && helperSnapshot.Count > 0;
		engine.PoolProvider = async delegate(CancellationToken ct)
		{
			IReadOnlyList<PoolMember> members = await helperHub.PoolMembersAsync(ct);
			if (members.Count == 0)
			{
				_ = base.Dispatcher.InvokeAsync(() => Notice("Sharing the model with your other PCs is on, but none of them answered, so the model is running on this laptop alone. Switch a PC on and use Settings › Other PCs › Reload the model to share it again."));
			}
			return members;
		};
		helperTimer = new DispatcherTimer
		{
			Interval = TimeSpan.FromSeconds(60.0)
		};
		helperTimer.Tick += delegate
		{
			_ = RefreshHelpersAsync();
		};
		helperTimer.Start();
		base.Loaded += async delegate
		{
			await Task.Delay(3000);
			await RefreshHelpersAsync();
		};
	}

	/// <summary>Decrypts the codes once, here on the UI thread, so the hub never reads settings from other threads.</summary>
	internal void RebuildHelperSnapshot()
	{
		List<HelperPc> list = new List<HelperPc>();
		foreach (HelperPcSettings p in settings.Helpers.Pcs)
		{
			string code;
			try
			{
				code = p.CodeProtected.Length > 0 ? WebSecrets.Unprotect(p.CodeProtected) : "";
			}
			catch (Exception ex) when (ex is System.ComponentModel.Win32Exception || ex is FormatException || ex is InvalidOperationException)
			{
				code = "";
			}
			list.Add(new HelperPc(p.Id, p.Name, p.Address, code, p.Pictures, p.Chores, p.Voice));
		}
		helperSnapshot = list;
	}

	internal void SaveHelperSettings()
	{
		try
		{
			store.SaveSettings(settings);
		}
		catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
		{
			Notice("Couldn't save your other PCs' settings: " + ex.Message);
		}
	}

	/// <summary>Asks the helpers how they are and releases any whose card the running model doesn't use.</summary>
	internal async Task RefreshHelpersAsync()
	{
		if (helperHub == null || featuresClosing || helperSnapshot.Count == 0)
		{
			return;
		}
		// The cards in use, and the ones a pooled load still in progress is spreading over: telling those to stop
		// mid-load used to cut the load off (and it fell back to the laptop alone).
		helperHub.Lending = engine.PooledWith.Concat(engine.PoolLoading).Select((PoolMember m) => m.Id).Distinct().ToList();
		try
		{
			await helperHub.RefreshAsync(helperStop.Token);
		}
		catch (OperationCanceledException)
		{
		}
	}

	/// <summary>
	/// Makes a piece of her speech on a helper PC that has her voice. Null (and the laptop makes it) when there's none or
	/// it couldn't; a helper that stopped answering is set aside until the next check.
	/// </summary>
	private async Task<byte[]?> SpeakOnHelperAsync(string text, VoiceOptions options, string mood, VoiceReference? reference, CancellationToken ct)
	{
		HelperPc? pc = helperHub?.VoiceHelper();
		if (pc == null)
		{
			return null;
		}
		VoiceOrder order = new VoiceOrder(text, options.Speaker, mood, options.Intensity, options.Pace, options.Instruction(mood),
			reference?.Id, reference == null ? null : Convert.ToBase64String(await File.ReadAllBytesAsync(reference.AudioFile, ct)), reference?.Transcript);
		try
		{
			using HelperClient client = helperHub!.Client(pc);
			return await client.SpeakAsync(order, ct);
		}
		catch (HelperException ex) when (!ct.IsCancellationRequested)
		{
			if (!ex.Picture)
			{
				helperHub!.MarkDown(pc.Id, ex.Message);
			}
			await base.Dispatcher.InvokeAsync(() => Notice("Voice: " + pc.Name + " couldn't make it (" + ex.Message.Truncate(160) + "), so this laptop does."));
			return null;
		}
	}

	/// <summary>
	/// Draws on a helper PC when one has this model and is free. Returns false (and the laptop draws it) when there's
	/// no such helper or it couldn't; the reason is shown in the picture status.
	/// </summary>
	private async Task<bool> TryDrawOnHelperAsync(string model, PictureJob job, Action<int, int> progress, CancellationToken ct)
	{
		HelperPc? pc = helperHub?.PictureHelper(model);
		if (pc == null)
		{
			return false;
		}
		PictureStatus("Drawing a picture on " + pc.Name + "…");
		List<PictureReference> refs = new List<PictureReference>();
		foreach (string r in job.References.Take(PictureCommand.MaxReferences))
		{
			refs.Add(new PictureReference(Path.GetFileName(r), Convert.ToBase64String(await File.ReadAllBytesAsync(r, ct))));
		}
		PictureKit kit = PictureDrawer.Kit;
		PictureOrder order = new PictureOrder(model, job.Prompt, job.Width, job.Height, job.Seed, kit.AnimeAvoid, kit.KleinEncoder, refs, kit.Tuning.For(model));
		try
		{
			using HelperClient client = helperHub!.Client(pc);
			await client.DrawAsync(order, job.Output, progress, ct);
			return true;
		}
		catch (HelperException ex) when (!ct.IsCancellationRequested)
		{
			if (!ex.Picture)
			{
				helperHub!.MarkDown(pc.Id, ex.Message);
			}
			PictureStatus(pc.Name + " couldn't draw it (" + ex.Message.Truncate(160) + "). Drawing it on this laptop instead…");
			return false;
		}
	}

	private void OtherPcs_Click(object sender, RoutedEventArgs e)
	{
		if (helperHub == null)
		{
			return;
		}
		// Not a dialog: copying pictures or her voice to another PC can take a while, and chatting carries on meanwhile.
		if (helpersWindow != null)
		{
			helpersWindow.Activate();
			return;
		}
		// Its own window (in the taskbar, not stuck on top of the chat), so it can sit behind while you chat.
		helpersWindow = new HelpersWindow(this, settings, helperHub, engine, PictureDrawer.Kit)
		{
			ShowInTaskbar = true,
			WindowStartupLocation = WindowStartupLocation.CenterScreen
		};
		Closed += delegate
		{
			helpersWindow?.Close();
		};
		helpersWindow.Closed += delegate
		{
			helpersWindow = null;
			RebuildHelperSnapshot();
		};
		helpersWindow.Show();
	}

	private HelpersWindow? helpersWindow;

	/// <summary>Called by the Other PCs window: reload the model on the next reply, looking at the helpers afresh.</summary>
	internal bool ReloadModelForHelpers()
	{
		if (busy || attaching)
		{
			return false;
		}
		engine.ForgetPoolDecision();
		engine.Stop();
		StatusText.Text = "The model will load again with your next message.";
		_ = RefreshHelpersAsync();
		return true;
	}

	/// <summary>On closing: stop the timer and tell helpers lending their card that they can stop (best effort, 2 s).</summary>
	private async Task StopHelpersAsync()
	{
		helperTimer?.Stop();
		if (helperHub == null)
		{
			return;
		}
		bool wasPooled = engine.PooledWith.Count > 0;
		helperStop.Cancel();
		if (wasPooled)
		{
			using CancellationTokenSource quick = new CancellationTokenSource(TimeSpan.FromSeconds(2.0));
			try
			{
				await helperHub.StopPoolingAsync(quick.Token);
			}
			catch (OperationCanceledException)
			{
			}
		}
	}
}
