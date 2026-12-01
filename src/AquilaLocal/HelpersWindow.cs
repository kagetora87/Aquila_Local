using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using AquilaLocal.Companion.Helpers;
using AquilaLocal.Companion.Pictures;

namespace AquilaLocal;

/// <summary>
/// Settings › Other PCs: pair the PCs running Aquila Helper, choose what each one does, copy what they need, and
/// switch the shared big model on or off.
/// </summary>
public sealed class HelpersWindow : AquilaWindow
{
	private readonly MainWindow main;

	private readonly Settings settings;

	private readonly HelperHub hub;

	private readonly Engine engine;

	private readonly PictureKit laptopKit;

	private readonly StackPanel pcsPanel = new StackPanel();

	private readonly StackPanel foundPanel = new StackPanel();

	private readonly TextBlock status = new TextBlock { TextWrapping = TextWrapping.Wrap };

	private readonly CancellationTokenSource closing = new CancellationTokenSource();

	/// <summary>PC id → what its copy is doing right now (shown on its card).</summary>
	private readonly Dictionary<string, string> copying = new Dictionary<string, string>();

	public HelpersWindow(MainWindow main, Settings settings, HelperHub hub, Engine engine, PictureKit laptopKit)
	{
		this.main = main;
		this.settings = settings;
		this.hub = hub;
		this.engine = engine;
		this.laptopKit = laptopKit;
		base.Title = "Aquila · Other PCs";
		base.Width = 720.0;
		base.Height = 760.0;
		base.WindowStartupLocation = WindowStartupLocation.CenterOwner;

		StackPanel body = new StackPanel();
		body.Children.Add(Ui.Section("Your PCs", 0.0));
		body.Children.Add(pcsPanel);

		body.Children.Add(Ui.Section("Add a PC"));
		TextBlock how = Ui.Text("On the other PC, install and start Aquila Helper (the setup guide shows how). It shows a pairing code. Then look for it here and type that code.", "Type.Small");
		how.Margin = new Thickness(4.0, 0.0, 4.0, 10.0);
		body.Children.Add(how);
		Button look = Ui.Button("Look for PCs on the network", "Btn.Secondary");
		look.HorizontalAlignment = HorizontalAlignment.Left;
		look.Click += async delegate
		{
			look.IsEnabled = false;
			await FindAsync();
			look.IsEnabled = true;
		};
		body.Children.Add(look);
		body.Children.Add(foundPanel);
		DockPanel byName = new DockPanel { Margin = new Thickness(0.0, 12.0, 0.0, 0.0) };
		TextBox nameBox = new TextBox { MaxLength = 200 };
		Ui.SetPlaceholder(nameBox, "Or type the PC's name or address (for example TAU-MK7 or 192.168.1.20)");
		Button addByName = Ui.Button("Find", "Btn.Secondary");
		addByName.Margin = new Thickness(8.0, 0.0, 0.0, 0.0);
		DockPanel.SetDock(addByName, Dock.Right);
		byName.Children.Add(addByName);
		byName.Children.Add(nameBox);
		addByName.Click += async delegate
		{
			string host = nameBox.Text.Trim();
			if (host.Length == 0)
			{
				return;
			}
			addByName.IsEnabled = false;
			Say("Looking for " + host + "…");
			HelperHello? hello = await HelperClient.HelloAsync(host, closing.Token);
			addByName.IsEnabled = true;
			if (hello == null)
			{
				Say("Nothing answered at " + host + ". Check that Aquila Helper is running there and the PC is on the same Wi-Fi.", bad: true);
				return;
			}
			foundPanel.Children.Clear();
			foundPanel.Children.Add(FoundRow(hello, host));
			Say("");
		};
		body.Children.Add(byName);

		body.Children.Add(Ui.Section("One big model across all the cards"));
		CheckBox pool = new CheckBox
		{
			Content = "Share one model across this laptop and the other PCs' graphics cards",
			IsChecked = settings.Helpers.Pool
		};
		StackPanel poolPanel = new StackPanel();
		poolPanel.Children.Add(pool);
		TextBlock poolWhy = Ui.Text(
			"For a bigger, smarter model than this laptop holds alone, for your chats and for your companions' own time while you're away. " +
			"The cards' memory adds up (for example 24 + 12 + 8 GB). The cost: over Wi-Fi every word of a reply travels between the PCs, so replies come noticeably slower, roughly a third to half of the laptop's speed. " +
			"The very first load sends the model's pieces over Wi-Fi and can take 10 minutes or more; the other PCs keep a copy, so later loads are quick. " +
			"While it's on, those PCs give their whole card to the model, so pictures and background jobs go back to this laptop. If a PC is off, the model loads on the others, or on this laptop alone.",
			"Type.Small");
		poolWhy.Margin = new Thickness(26.0, 6.0, 0.0, 0.0);
		poolPanel.Children.Add(poolWhy);
		TextBlock poolNow = Ui.Text(PoolNow(), "Type.Caption");
		poolNow.Margin = new Thickness(26.0, 8.0, 0.0, 0.0);
		poolPanel.Children.Add(poolNow);
		Button reload = Ui.Button("Reload the model now", "Btn.Secondary");
		reload.HorizontalAlignment = HorizontalAlignment.Left;
		reload.Margin = new Thickness(26.0, 10.0, 0.0, 0.0);
		reload.Click += delegate
		{
			if (main.ReloadModelForHelpers())
			{
				poolNow.Text = PoolNow();
				Say("The model will load again with your next message" + (settings.Helpers.Pool ? ", shared with whichever PCs are on." : "."));
			}
			else
			{
				Say("Wait until the current reply has finished, then try again.", bad: true);
			}
		};
		poolPanel.Children.Add(reload);
		poolPanel.Children.Add(SharpModelPanel());
		pool.Checked += delegate
		{
			settings.Helpers.Pool = true;
			main.SaveHelperSettings();
			Say("On. The model loads across your PCs the next time it starts; press Reload the model now to do it straight away.");
		};
		pool.Unchecked += delegate
		{
			settings.Helpers.Pool = false;
			main.SaveHelperSettings();
			Say("Off. The model goes back to this laptop alone the next time it starts; press Reload the model now to do it straight away.");
		};
		body.Children.Add(Ui.Card(poolPanel));

		Button done = Ui.Button("Done", "Btn.Primary", delegate
		{
			Close();
		});
		done.IsDefault = true;
		base.Content = Ui.DialogScaffold("Other PCs", "Let your other computers' graphics cards help. Pictures and background jobs go to them when they're on; when they're off, this laptop does everything, as before.", body, status, done);

		hub.Changed += OnHubChanged;
		base.Closed += delegate
		{
			hub.Changed -= OnHubChanged;
			closing.Cancel();
		};
		base.Closing += delegate(object? _, System.ComponentModel.CancelEventArgs e)
		{
			if (copying.Count > 0 && !AquilaDialog.Confirm(this, "Stop copying?", "Files are still being copied or downloaded. You can leave this window open (or minimise it) and keep chatting meanwhile. If you close it, the copy stops and carries on from where it stopped the next time you press the button again.", "Stop and close", "Keep copying"))
			{
				e.Cancel = true;
			}
		};
		ShowPcs();
		base.Loaded += async delegate
		{
			await main.RefreshHelpersAsync();
		};
	}

	private string PoolNow()
	{
		if (engine.PooledWith.Count > 0)
		{
			string which = engine.LoadedModelPath.Length > 0 && engine.LoadedModelPath == settings.Helpers.PoolModelPath ? "The sharper model" : "The model";
			return "Right now " + which.ToLowerInvariant() + " is shared with " + string.Join(" and ", engine.PooledWith.Select((PoolMember m) => m.Name)) + ".";
		}
		return engine.Ready ? "Right now the model runs on this laptop alone." : "The model isn't loaded right now.";
	}

	/// <summary>
	/// The sharper copy of the chat model for the shared mode: download it once (about 26 GB, resumable, checked
	/// against its fingerprint), then it's used whenever the model is shared, and the usual one otherwise.
	/// </summary>
	private UIElement SharpModelPanel()
	{
		StackPanel panel = new StackPanel { Margin = new Thickness(26.0, 16.0, 0.0, 0.0) };
		panel.Children.Add(Ui.Text("Sharper model for sharing", "Type.Body"));
		TextBlock about = Ui.Text(
			"The same Gemma 4 31B ARA-heretic your companions use now, stored with more detail (Q6_K, about 26 GB instead of 17). Same voice, better at nuance and at staying in character. " +
			"It's too big for this laptop alone, so it's only used while the model is shared; when it isn't, the usual model loads.",
			"Type.Small");
		about.Margin = new Thickness(0.0, 4.0, 0.0, 0.0);
		panel.Children.Add(about);
		TextBlock state = Ui.Text("", "Type.Caption");
		state.Margin = new Thickness(0.0, 8.0, 0.0, 0.0);
		panel.Children.Add(state);
		Button get = Ui.Button("Download the sharper model (about 26 GB)", "Btn.Secondary");
		get.HorizontalAlignment = HorizontalAlignment.Left;
		get.Margin = new Thickness(0.0, 10.0, 0.0, 0.0);
		panel.Children.Add(get);
		void Show()
		{
			string? sharp = Engine.SharpModel(settings);
			if (sharp != null)
			{
				state.Text = "Ready: " + Path.GetFileName(sharp) + ". It loads the next time the model is shared.";
				get.Visibility = Visibility.Collapsed;
			}
			else
			{
				state.Text = settings.Helpers.Pool ? "Not downloaded yet, so sharing uses the usual model." : "Not downloaded yet.";
				get.Visibility = Visibility.Visible;
			}
		}
		Show();
		get.Click += async delegate
		{
			string folder = SharpModelFolder();
			get.IsEnabled = false;
			copying["sharp-model"] = "downloading";
			try
			{
				Directory.CreateDirectory(folder);
				using System.Net.Http.HttpClient http = new System.Net.Http.HttpClient { Timeout = System.Threading.Timeout.InfiniteTimeSpan };
				http.DefaultRequestHeaders.UserAgent.ParseAdd("AquilaLocal/2.1");
				state.Text = "Asking Hugging Face for the file…";
				HubFile file = await BigModelDownload.FindAsync(http, closing.Token);
				string target = Path.Combine(folder, Path.GetFileName(file.Name));
				string part = target + ".part";
				long have = File.Exists(target) ? new FileInfo(target).Length : (File.Exists(part) ? new FileInfo(part).Length : 0);
				long free = new DriveInfo(Path.GetPathRoot(Path.GetFullPath(folder))!).AvailableFreeSpace;
				if (free < file.Bytes - have + BigModelDownload.SpareBytes)
				{
					state.Text = $"Not enough free space on that drive: it needs {HelperSetup.Size(file.Bytes - have + BigModelDownload.SpareBytes)} free and has {HelperSetup.Size(free)}. Free some space, then try again.";
					return;
				}
				DateTime started = DateTime.UtcNow;
				long startedAt = have;
				Progress<DownloadProgress> progress = new Progress<DownloadProgress>(delegate(DownloadProgress p)
				{
					if (p.Checking)
					{
						state.Text = "Downloaded. Checking the file's fingerprint (a minute or two)…";
						return;
					}
					double seconds = (DateTime.UtcNow - started).TotalSeconds;
					double rate = seconds > 3 ? (p.Done - startedAt) / seconds : 0;
					string left = rate > 0 ? $", about {Math.Max(1, (int)Math.Ceiling((p.Total - p.Done) / rate / 60)):N0} min left" : "";
					state.Text = $"Downloading: {HelperSetup.Size(p.Done)} of {HelperSetup.Size(p.Total)} ({p.Done * 100 / Math.Max(1, p.Total)}%{left}). You can keep chatting.";
				});
				string path = await BigModelDownload.DownloadAsync(http, BigModelDownload.FileUrl(file), file, folder, progress, closing.Token);
				settings.Helpers.PoolModelPath = path;
				main.SaveHelperSettings();
				Show();
				Say(settings.Helpers.Pool
					? "The sharper model is ready. Press Reload the model now to load it across your PCs."
					: "The sharper model is ready. Switch on sharing above to use it.");
			}
			catch (OperationCanceledException)
			{
				state.Text = "Download stopped. Press the button again and it carries on from where it stopped.";
			}
			catch (Exception ex) when (ex is IOException || ex is System.Net.Http.HttpRequestException || ex is UnauthorizedAccessException || ex is System.Text.Json.JsonException || ex is ArgumentException)
			{
				state.Text = "The download didn't finish: " + ex.Message + " Press the button again to carry on.";
			}
			finally
			{
				copying.Remove("sharp-model");
				get.IsEnabled = true;
			}
		};
		return panel;
	}

	/// <summary>Beside the usual model (the laptop's Models folder), or the app's models folder.</summary>
	private string SharpModelFolder()
	{
		string? usual = settings.ModelPath.Length > 0 ? Path.GetDirectoryName(settings.ModelPath) : null;
		return usual != null && Directory.Exists(usual) ? usual : Path.Combine(AppContext.BaseDirectory, "models");
	}

	private void OnHubChanged()
	{
		base.Dispatcher.InvokeAsync(ShowPcs);
	}

	private void Say(string text, bool bad = false)
	{
		status.Text = text;
		status.Foreground = bad ? Ui.Brush("Danger") : Ui.Brush("Text.Secondary");
	}

	private void ShowPcs()
	{
		pcsPanel.Children.Clear();
		if (settings.Helpers.Pcs.Count == 0)
		{
			TextBlock none = Ui.Text("No other PCs yet. Add one below.", "Type.Small");
			none.Margin = new Thickness(4.0, 0.0, 0.0, 8.0);
			pcsPanel.Children.Add(none);
			return;
		}
		foreach (HelperPcSettings pc in settings.Helpers.Pcs.ToList())
		{
			pcsPanel.Children.Add(PcCard(pc));
		}
	}

	private Border PcCard(HelperPcSettings pc)
	{
		HelperLive? live = hub.Live(pc.Id);
		HelperStatus? s = live?.Status;
		StackPanel card = new StackPanel();
		DockPanel top = new DockPanel();
		Button remove = Ui.Button("Remove", "Btn.Ghost");
		DockPanel.SetDock(remove, Dock.Right);
		top.Children.Add(remove);
		Button setup = Ui.Button(s == null ? "Set up" : "Set up / update", "Btn.Secondary");
		setup.Margin = new Thickness(0.0, 0.0, 8.0, 0.0);
		setup.IsEnabled = s != null && !copying.ContainsKey(pc.Id);
		DockPanel.SetDock(setup, Dock.Right);
		top.Children.Add(setup);
		StackPanel names = new StackPanel();
		names.Children.Add(Ui.Text(pc.Name, "Type.BodyStrong"));
		string card1 = s != null && s.Gpu.Length > 0 ? $"{s.Gpu} · {s.VramBytes / (double)(1L << 30):0} GB" : "";
		names.Children.Add(Ui.Text(card1.Length > 0 ? card1 : (pc.Address.Length > 0 ? pc.Address : ""), "Type.Caption"));
		top.Children.Add(names);
		card.Children.Add(top);

		TextBlock state = Ui.Text(StateLine(pc, live), "Type.Small");
		state.Margin = new Thickness(0.0, 8.0, 0.0, 0.0);
		state.TextWrapping = TextWrapping.Wrap;
		card.Children.Add(state);
		if (copying.TryGetValue(pc.Id, out string? doing))
		{
			TextBlock c = Ui.Text(doing, "Type.Small");
			c.Margin = new Thickness(0.0, 4.0, 0.0, 0.0);
			c.TextWrapping = TextWrapping.Wrap;
			card.Children.Add(c);
		}

		CheckBox pictures = new CheckBox { Content = "Make pictures here", IsChecked = pc.Pictures, Margin = new Thickness(0.0, 10.0, 0.0, 0.0) };
		CheckBox chores = new CheckBox { Content = "Do background jobs here (memory notes, chat summaries, picture descriptions)", IsChecked = pc.Chores, Margin = new Thickness(0.0, 6.0, 0.0, 0.0) };
		pictures.Click += delegate
		{
			pc.Pictures = pictures.IsChecked == true;
			Changed();
		};
		chores.Click += delegate
		{
			pc.Chores = chores.IsChecked == true;
			Changed();
		};
		CheckBox voice = new CheckBox { Content = "Make her voice here (Kitten and cloned voices)", IsChecked = pc.Voice, Margin = new Thickness(0.0, 6.0, 0.0, 0.0) };
		voice.Click += delegate
		{
			pc.Voice = voice.IsChecked == true;
			Changed();
		};
		card.Children.Add(pictures);
		card.Children.Add(chores);
		card.Children.Add(voice);

		setup.Click += async delegate
		{
			await SetUpAsync(pc);
		};
		remove.Click += delegate
		{
			if (copying.ContainsKey(pc.Id))
			{
				Say("Wait for the copy to finish first.", bad: true);
				return;
			}
			if (AquilaDialog.Confirm(this, "Remove " + pc.Name + "?", "Aquila stops using this PC. The files already copied stay on it; delete its AquilaHelper folder there if you want the space back.", "Remove", "Keep"))
			{
				settings.Helpers.Pcs.Remove(pc);
				Changed();
				ShowPcs();
			}
		};
		Border b = Ui.Card(card);
		b.Margin = new Thickness(0.0, 0.0, 0.0, 10.0);
		return b;
	}

	private string StateLine(HelperPcSettings pc, HelperLive? live)
	{
		if (live == null)
		{
			return "Checking…";
		}
		HelperStatus? s = live.Status;
		if (s == null)
		{
			string seen = live.Seen.HasValue ? " Last seen " + live.Seen.Value.ToString("ddd HH:mm") + "." : "";
			return "Not answering (" + live.Problem + "), so this laptop does its jobs." + seen;
		}
		if (s.Version != HelperProtocol.Version)
		{
			return "Its Aquila Helper is a different version. Install the current one there (the setup guide shows how).";
		}
		if (!s.EngineReady)
		{
			return "On, getting ready: " + (s.EngineProblem.Length > 0 ? s.EngineProblem : "downloading its engine…");
		}
		if (s.Pooling)
		{
			return "On, lending its card to the shared model.";
		}
		List<string> does = new List<string>();
		if (pc.Pictures && s.PictureModels.Count > 0)
		{
			does.Add("pictures (" + string.Join(", ", s.PictureModels.Select(PictureModels.Label)) + ")");
		}
		if (pc.Chores && s.ChoresModel.Length > 0 && s.Files.Any((HelperFile f) => f.Path == s.ChoresModel))
		{
			does.Add("background jobs");
		}
		if (pc.Voice && s.VoiceReady)
		{
			does.Add("her voice");
		}
		if (does.Count == 0)
		{
			return "On, but it doesn't have anything to work with yet. Press Set up to copy what it needs.";
		}
		return "On, doing " + string.Join(" and ", does) + (s.Busy.Length > 0 ? " (busy with " + s.Busy + " now)." : ".");
	}

	private void Changed()
	{
		main.RebuildHelperSnapshot();
		main.SaveHelperSettings();
	}

	private async Task FindAsync()
	{
		Say("Looking for PCs running Aquila Helper…");
		foundPanel.Children.Clear();
		List<(HelperHello Hello, string Address)> found = await HelperClient.DiscoverAsync(TimeSpan.FromSeconds(3.0), closing.Token);
		List<(HelperHello Hello, string Address)> fresh = found.Where(((HelperHello Hello, string Address) f) => settings.Helpers.Pcs.All((HelperPcSettings p) => p.Id != f.Hello.Id)).ToList();
		if (fresh.Count == 0)
		{
			Say(found.Count > 0 ? "Only PCs you've already added answered." : "No PCs answered. Check that Aquila Helper is running on them and they're on the same Wi-Fi, or type a PC's name below.", bad: found.Count == 0);
			return;
		}
		foreach ((HelperHello hello, string address) in fresh)
		{
			foundPanel.Children.Add(FoundRow(hello, address));
		}
		Say("");
	}

	private Border FoundRow(HelperHello hello, string address)
	{
		StackPanel panel = new StackPanel();
		panel.Children.Add(Ui.Text(hello.Name, "Type.BodyStrong"));
		panel.Children.Add(Ui.Text((hello.Gpu.Length > 0 ? $"{hello.Gpu} · {hello.VramBytes / (double)(1L << 30):0} GB · " : "No NVIDIA card found · ") + address, "Type.Caption"));
		DockPanel row = new DockPanel { Margin = new Thickness(0.0, 10.0, 0.0, 0.0) };
		TextBox code = new TextBox { MaxLength = 20, Width = 160.0 };
		Ui.SetPlaceholder(code, "Pairing code");
		Button pair = Ui.Button("Pair", "Btn.Primary");
		pair.Margin = new Thickness(8.0, 0.0, 0.0, 0.0);
		row.Children.Add(code);
		row.Children.Add(pair);
		row.HorizontalAlignment = HorizontalAlignment.Left;
		panel.Children.Add(row);
		pair.Click += async delegate
		{
			pair.IsEnabled = false;
			try
			{
				using HelperClient client = new HelperClient(address, code.Text);
				HelperStatus s = await client.StatusAsync(closing.Token);
				bool big = s.VramBytes >= 11L << 30;
				settings.Helpers.Pcs.RemoveAll((HelperPcSettings p) => p.Id == s.Id);
				settings.Helpers.Pcs.Add(new HelperPcSettings
				{
					Id = s.Id,
					Name = s.Name,
					Address = address,
					CodeProtected = WebSecrets.Protect(HelperProtocol.NormalizeCode(code.Text)),
					// The bigger card draws, the smaller one does the background jobs; both can be ticked later.
					Pictures = big,
					Chores = !big
				});
				Changed();
				foundPanel.Children.Clear();
				Say("Paired with " + s.Name + ". Press Set up on its card to copy what it needs.");
				await main.RefreshHelpersAsync();
				ShowPcs();
			}
			catch (HelperException ex)
			{
				Say(ex.Message, bad: true);
			}
			finally
			{
				pair.IsEnabled = true;
			}
		};
		Border b = Ui.Card(panel);
		b.Margin = new Thickness(0.0, 10.0, 0.0, 0.0);
		return b;
	}

	/// <summary>
	/// Copies what this PC needs for the jobs it's ticked for: the picture engine and models its card can run, and a
	/// small chat model for background jobs. Copies pick up where they stopped.
	/// </summary>
	private async Task SetUpAsync(HelperPcSettings pc)
	{
		HelperPc? live = HelperFor(pc);
		HelperStatus? s = hub.Live(pc.Id)?.Status;
		if (live == null || s == null)
		{
			Say(pc.Name + " isn't answering right now.", bad: true);
			return;
		}
		List<HelperCopy> wanted = new List<HelperCopy>();
		List<string> plan = new List<string>();
		ChoresConfig? chores = null;
		try
		{
			if (pc.Pictures)
			{
				// The model you use (if this card can run it), and always the anime model, the default style.
				List<string> models = HelperProtocol.PictureModelsFor(s.VramBytes)
					.Where((string m) => m == PictureModels.Anime || m == settings.Pictures.Model)
					.Where((string m) => laptopKit.Check(m).Ready)
					.ToList();
				if (models.Count > 0)
				{
					wanted.AddRange(HelperSetup.PictureFiles(laptopKit, models));
					plan.Add("pictures (" + string.Join(", ", models.Select(PictureModels.Label)) + ")");
				}
				else
				{
					plan.Add("no pictures (this laptop has no picture model that fits that card)");
				}
			}
			if (pc.Chores)
			{
				string folder = Path.GetDirectoryName(settings.ModelPath) ?? "";
				string? model = Directory.Exists(folder) ? HelperSetup.ChoresModel(Directory.GetFiles(folder, "*.gguf"), s.VramBytes) : null;
				if (model != null)
				{
					string path = "llm/" + Path.GetFileName(model);
					wanted.Add(new HelperCopy(path, model, new FileInfo(model).Length));
					chores = new ChoresConfig(path, HelperSetup.ChoresContext);
					plan.Add("background jobs (" + Path.GetFileNameWithoutExtension(model) + ")");
				}
				else
				{
					plan.Add("no background jobs (no model in " + folder + " is small enough for that card)");
				}
			}
		}
		catch (Exception ex) when (ex is AquilaLocal.Companion.PersonaConfigException || ex is IOException || ex is UnauthorizedAccessException)
		{
			Say(ex.Message, bad: true);
			return;
		}
		// Her voice: the speech runtime goes as one pack (about 10 GB), once.
		List<(string File, string Entry)>? voicePack = null;
		long voiceBytes = 0;
		if (pc.Voice && !s.VoiceReady && !s.CanVoice)
		{
			plan.Add("not her voice yet (that PC's Aquila Helper is older: run the helper installer there again)");
		}
		else if (pc.Voice && !s.VoiceReady)
		{
			try
			{
				voicePack = await Task.Run(() => VoicePack.Contents(Path.Combine(AppContext.BaseDirectory, "speech"), Path.Combine(AppContext.BaseDirectory, "SpeechWorker.py")));
				voiceBytes = VoicePack.Size(voicePack);
				plan.Add("her voice");
			}
			catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
			{
				plan.Add("not her voice (" + ex.Message + ")");
			}
		}
		if (wanted.Count == 0 && voicePack == null)
		{
			Say("Nothing to copy: " + string.Join("; ", plan) + ". Tick what this PC should do first.", bad: true);
			return;
		}
		List<HelperCopy> missing = HelperSetup.Missing(wanted, s.Files);
		long bytes = missing.Sum((HelperCopy c) => c.Bytes) + voiceBytes;
		if ((missing.Count > 0 || voicePack != null) && !AquilaDialog.Confirm(this, "Copy to " + pc.Name + "?", $"For {string.Join(" and ", plan)}, {pc.Name} needs {HelperSetup.Size(bytes)} from this laptop ({missing.Count + (voicePack != null ? 1 : 0)} files). Over Wi-Fi that takes {HelperSetup.CopyTime(bytes)}. You can keep using Aquila meanwhile; keep this window open.", "Copy", "Not now"))
		{
			return;
		}
		copying[pc.Id] = "Starting the copy…";
		ShowPcs();
		try
		{
			using HelperClient client = hub.Client(live);
			long before = 0;
			foreach (HelperCopy c in missing)
			{
				long start = before;
				await client.UploadAsync(c.Path, c.Local, delegate(long done, long _)
				{
					base.Dispatcher.InvokeAsync(delegate
					{
						if (copying.ContainsKey(pc.Id))
						{
							copying[pc.Id] = $"Copying {Path.GetFileName(c.Path)}… {HelperSetup.Size(start + done)} of {HelperSetup.Size(bytes)}";
							ShowPcs();
						}
					});
				}, closing.Token);
				before += c.Bytes;
			}
			if (chores != null)
			{
				await client.SetChoresAsync(chores, closing.Token);
			}
			if (voicePack != null)
			{
				string zip = Path.Combine(Path.GetTempPath(), "aquila-voice-pack.zip");
				if (!File.Exists(zip))
				{
					await Task.Run(() => VoicePack.Build(voicePack, zip, delegate(long done, long total)
					{
						base.Dispatcher.InvokeAsync(delegate
						{
							if (copying.ContainsKey(pc.Id))
							{
								copying[pc.Id] = $"Packing her voice… {HelperSetup.Size(done)} of {HelperSetup.Size(total)}";
								ShowPcs();
							}
						});
					}, closing.Token), closing.Token);
				}
				await client.UploadAsync(HelperProtocol.VoicePack, zip, delegate(long done, long total)
				{
					base.Dispatcher.InvokeAsync(delegate
					{
						if (copying.ContainsKey(pc.Id))
						{
							copying[pc.Id] = $"Copying her voice… {HelperSetup.Size(done)} of {HelperSetup.Size(total)}";
							ShowPcs();
						}
					});
				}, closing.Token);
				copying[pc.Id] = "Unpacking her voice on " + pc.Name + "…";
				ShowPcs();
				await client.InstallVoiceAsync(closing.Token);
				try
				{
					File.Delete(zip);
				}
				catch (IOException)
				{
				}
			}
			copying.Remove(pc.Id);
			Say(pc.Name + " is set up for " + string.Join(" and ", plan) + ".");
		}
		catch (HelperException ex)
		{
			copying.Remove(pc.Id);
			Say("The copy to " + pc.Name + " stopped: " + ex.Message + " Press Set up again to carry on from where it stopped.", bad: true);
		}
		catch (OperationCanceledException)
		{
			copying.Remove(pc.Id);
			return;
		}
		catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
		{
			copying.Remove(pc.Id);
			Say("Couldn't read a file on this laptop: " + ex.Message, bad: true);
		}
		await main.RefreshHelpersAsync();
		ShowPcs();
	}

	private HelperPc? HelperFor(HelperPcSettings pc)
	{
		main.RebuildHelperSnapshot();
		string code;
		try
		{
			code = WebSecrets.Unprotect(pc.CodeProtected);
		}
		catch (Exception ex) when (ex is System.ComponentModel.Win32Exception || ex is FormatException || ex is InvalidOperationException)
		{
			return null;
		}
		return new HelperPc(pc.Id, pc.Name, pc.Address, code, pc.Pictures, pc.Chores, pc.Voice);
	}
}
