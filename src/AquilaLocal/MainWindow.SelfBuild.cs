using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using AquilaLocal.Companion;
using AquilaLocal.Companion.Priming;
using AquilaLocal.Companion.Self;
using Microsoft.Win32;

namespace AquilaLocal;

/// <summary>
/// The Self Construct building itself: from the few details you gave in the six steps, it reads your chats with
/// companions and any files you chose, a part at a time while you're away, then writes its own personality, drives
/// and memories. Until it has manifested, it goes first: the companions don't think, dream or talk.
/// </summary>
public partial class MainWindow
{
	private readonly List<PrimeSource> selfLearnFiles = new List<PrimeSource>();

	private string selfLearnSpeaker = "";

	private string selfLearnAliases = "";

	private bool selfLearnChats = true;

	private SelfBuild? selfBuild;

	private bool selfBuildLoaded;

	private DateTimeOffset selfBuildRetryAfter = DateTimeOffset.MinValue;

	private string SelfBuildPath => Path.Combine(companion.LivingRoot, "self", "build.json");

	private string SelfSourcesFolder => Path.Combine(companion.LivingRoot, "self", "build-sources");

	private SelfBuild? CurrentSelfBuild()
	{
		if (!selfBuildLoaded && companion != null)
		{
			try
			{
				selfBuild = SelfBuild.Load(SelfBuildPath);
			}
			catch (PersonaConfigException ex)
			{
				Notice(ex.Message);
			}
			selfBuildLoaded = true;
		}
		return selfBuild;
	}

	private void SaveSelfBuild(SelfBuild build)
	{
		build.Save(SelfBuildPath);
		selfBuild = build;
		selfBuildLoaded = true;
	}

	/// <summary>Your label in the chats plus the other names you go by (and "You", which chat exports use).</summary>
	private List<string> SelfAliases()
	{
		List<string> names = selfLearnAliases.Split(',').Select((string a) => a.Trim()).Where((string a) => a.Length > 0).ToList();
		names.Add(SelfSpeaker());
		names.Add("You");
		return names.Where((string n) => n.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
	}

	private string SelfSpeaker() => selfLearnSpeaker.Trim().Length > 0 ? selfLearnSpeaker.Trim() : draft.Name.Trim().Length > 0 ? draft.Name.Trim() : UserNameForCompanions();

	/// <summary>Step 5, for the Self Construct: what it should read to learn who you are.</summary>
	private FrameworkElement SelfLearnPanel()
	{
		Border panel = new Border { Background = Ui.Brush("Surface.1"), BorderBrush = Ui.Brush("Stroke.Default"), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(8), Padding = new Thickness(16, 12, 16, 14), Margin = new Thickness(0, 0, 0, 20) };
		StackPanel body = new StackPanel();
		body.Children.Add(Ui.Text("Let it learn who you are", "Type.Subtitle"));
		TextBlock about = Ui.Text("A few details below are enough to start. After you bring it to life, it reads your chats with companions and any files you add here, while you're away, and writes its own personality, ways of talking and memories from them. Until it has manifested, the companions stay quiet (no thoughts, dreams or talks), so it gets the chat model to itself.", "Type.Small");
		about.TextWrapping = TextWrapping.Wrap;
		about.Margin = new Thickness(0, 4, 0, 8);
		body.Children.Add(about);
		TextBox speaker = new TextBox { Text = selfLearnSpeaker.Length > 0 ? selfLearnSpeaker : SelfSpeaker(), MaxLength = 40, Width = 260, HorizontalAlignment = HorizontalAlignment.Left };
		speaker.TextChanged += delegate { selfLearnSpeaker = speaker.Text; };
		body.Children.Add(Ui.Field("You are this person in the chats and files", speaker, "The name you go by there, for example Ru. It learns this person, and reads everyone else as your companions."));
		TextBox aliases = new TextBox { Text = selfLearnAliases, MaxLength = 200, Width = 420, HorizontalAlignment = HorizontalAlignment.Left };
		Ui.SetPlaceholder(aliases, "For example: Takeru, Me");
		aliases.TextChanged += delegate { selfLearnAliases = aliases.Text; };
		body.Children.Add(Ui.Field("Other names you go by (optional, separated by commas)", aliases));
		CheckBox chatsBox = new CheckBox { Content = "Read all my chats with companions", IsChecked = selfLearnChats, Margin = new Thickness(0, 12, 0, 0) };
		chatsBox.Checked += delegate { selfLearnChats = true; };
		chatsBox.Unchecked += delegate { selfLearnChats = false; };
		body.Children.Add(chatsBox);
		Button add = Ui.Button(Ui.IconLabel(Ui.Glyph.Attach, "Add files to read…"), "Btn.Secondary", delegate
		{
			OpenFileDialog dialog = new OpenFileDialog
			{
				Title = "Choose things for your Self Construct to read",
				Multiselect = true,
				Filter = "Chats and documents|*.txt;*.md;*.markdown;*.log;*.html;*.htm;*.docx;*.rtf;*.pdf;*.json;*.jsonl|All files (*.*)|*.*"
			};
			if (dialog.ShowDialog(this) != true)
			{
				return;
			}
			List<string> problems = new List<string>();
			foreach (string path in dialog.FileNames)
			{
				try
				{
					selfLearnFiles.Add(new PrimeSource(Path.GetFileName(path), PrimeWindow.ReadFile(path, "Them")));
				}
				catch (Exception ex) when (ex is InvalidDataException || ex is IOException || ex is UnauthorizedAccessException || ex is JsonException || ex is InvalidOperationException || ex is KeyNotFoundException || ex is System.Xml.XmlException || ex is ArgumentException || ex is UglyToad.PdfPig.Core.PdfDocumentFormatException)
				{
					problems.Add(Path.GetFileName(path) + ": " + ex.Message);
				}
			}
			if (problems.Count > 0)
			{
				ShowCreateStatus(string.Join(" ", problems), bad: true);
			}
			RefreshCreate();
		});
		add.HorizontalAlignment = HorizontalAlignment.Left;
		add.Margin = new Thickness(0, 12, 0, 0);
		add.ToolTip = "Text files, Word documents, PDFs, saved web pages, and chat exports from ChatGPT, Claude.ai, SillyTavern or Aquila";
		body.Children.Add(add);
		foreach (PrimeSource f in selfLearnFiles.ToList())
		{
			PrimeSource file = f;
			DockPanel row = new DockPanel { Margin = new Thickness(0, 4, 0, 0) };
			Button remove = Ui.Button("Remove", "Btn.Link", delegate
			{
				selfLearnFiles.Remove(file);
				RefreshCreate();
			});
			DockPanel.SetDock(remove, Dock.Right);
			row.Children.Add(remove);
			row.Children.Add(Ui.Text(file.Name + "  ·  " + (file.Text.Length / 1000).ToString() + "k characters", "Type.Body"));
			body.Children.Add(row);
		}
		panel.Child = body;
		return panel;
	}

	/// <summary>
	/// Right after it's brought to life: snapshots what it should read and starts the build. Returns a problem to
	/// show, or null.
	/// </summary>
	private string? StartSelfBuild(PersonaConfig config)
	{
		bool readChats = selfLearnChats;
		List<PrimeSource> files = selfLearnFiles.ToList();
		string speaker = SelfSpeaker();
		List<string> aliases = SelfAliases();
		selfLearnFiles.Clear();
		selfLearnAliases = "";
		selfLearnSpeaker = "";
		selfLearnChats = true;
		if (!readChats && files.Count == 0)
		{
			return null;
		}
		try
		{
			if (Directory.Exists(SelfSourcesFolder))
			{
				foreach (string old in Directory.GetFiles(SelfSourcesFolder, "*.txt"))
				{
					File.Delete(old);
				}
			}
			Directory.CreateDirectory(SelfSourcesFolder);
			List<string> sources = new List<string>();
			string userName = UserNameForCompanions();
			if (readChats)
			{
				foreach (ChatSession chat in chats.Where((ChatSession c) => c.IsCompanion && c.PersonaId.Length > 0 && !IsSelf(c.PersonaId) && !c.IsCall).OrderBy((ChatSession c) => c.Turns.FirstOrDefault()?.Created ?? c.Updated))
				{
					List<SelfLine> lines = LinesOf(chat, null).Select((SelfLine l) => l.Who == userName ? l with { Who = speaker } : l).ToList();
					if (lines.Count == 0)
					{
						continue;
					}
					string path = Path.Combine(SelfSourcesFolder, SelfBuild.FileName(sources.Count + 1, "Chat with " + chat.PersonaName));
					File.WriteAllText(path, SelfBuild.ChatText("My chat with " + chat.PersonaName + " (" + chat.Title + ")", lines));
					sources.Add(path);
				}
			}
			foreach (PrimeSource f in files)
			{
				string path = Path.Combine(SelfSourcesFolder, SelfBuild.FileName(sources.Count + 1, Path.GetFileNameWithoutExtension(f.Name)));
				File.WriteAllText(path, f.Text);
				sources.Add(path);
			}
			if (sources.Count == 0)
			{
				return "There were no chats with companions or files to read, so your Self Construct starts from what you wrote.";
			}
			SelfBuild build = new SelfBuild { Speaker = speaker, Aliases = aliases, Notes = config.PersonalitySheet, Sources = sources, Started = DateTimeOffset.Now };
			build.Total = MakeSelfPrimer().PartsFor(SelfBuildRequest(build, config));
			SaveSelfBuild(build);
			return null;
		}
		catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
		{
			return "Your Self Construct couldn't save what it should read (" + ex.Message + "), so it starts from what you wrote.";
		}
	}

	private Primer MakeSelfPrimer()
	{
		int ctx = engine.SlotContext ?? settings.Context;
		return new Primer(new CompanionHost.EngineGenerator(engine, "Building your Self Construct")) { MaxPartChars = Math.Clamp((ctx - 8000) * 3, 6000, Primer.DefaultMaxPartChars) };
	}

	private PrimeRequest SelfBuildRequest(SelfBuild build, PersonaConfig config)
	{
		List<string> known = new List<string>();
		try
		{
			known = companion.Open(SelfConstruct.Id).Store.ActiveMemory().Select((Companion.MemoryEntry m) => m.Text).ToList();
		}
		catch (Exception ex) when (ex is PersonaConfigException || ex is IOException || ex is InvalidOperationException || ex is Microsoft.Data.Sqlite.SqliteException)
		{
		}
		return new PrimeRequest
		{
			Sources = build.Sources.Where(File.Exists).Select((string p) => new PrimeSource(Path.GetFileNameWithoutExtension(p), File.ReadAllText(p))).ToList(),
			CompanionName = config.Name,
			Gender = config.Gender,
			UserName = build.Speaker,
			CompanionSpeaker = build.Speaker,
			Aliases = build.Aliases,
			Notes = build.Notes,
			Drives = config.Drives,
			KnownMemories = known,
			Self = true
		};
	}

	/// <summary>
	/// While it's building, it goes first: true means the companions wait this tick. It reads one part per tick while
	/// you're away (or right away, if you asked it not to wait), and manifests after the last.
	/// </summary>
	private async Task<bool> MaybeBuildSelfAsync(DateTimeOffset now, bool away)
	{
		SelfBuild? build = CurrentSelfBuild();
		if (build == null || !build.Active)
		{
			return false;
		}
		if (!SelfExists)
		{
			// The construct was removed: nothing left to build.
			build.State = SelfBuild.Failed;
			build.Problem = "The Self Construct was removed.";
			SaveSelfBuild(build);
			return false;
		}
		if (!away && !build.Eager)
		{
			SetLivingStatus("Your Self Construct builds itself while you're away; the companions wait until it has manifested.");
			return true;
		}
		if (livingRunning || LivingBusy || !engine.Ready || now < selfBuildRetryAfter)
		{
			return true;
		}
		livingRunning = true;
		livingCts = new CancellationTokenSource();
		try
		{
			await SelfBuildStepAsync(build, livingCts.Token);
			build.Failures = 0;
		}
		catch (OperationCanceledException)
		{
			SetLivingStatus("Your Self Construct paused its reading because you came back.");
		}
		catch (Exception ex) when (ex is IOException || ex is PersonaConfigException || ex is HttpRequestException || ex is UnauthorizedAccessException || ex is InvalidOperationException || ex is JsonException || ex is ArgumentException || ex is InvalidDataException || ex is Microsoft.Data.Sqlite.SqliteException)
		{
			build.Failures++;
			build.Problem = ex.Message;
			if (build.Failures >= 3 && build.PartNotes.Count < build.Total)
			{
				// One part that keeps failing is skipped rather than holding everything up.
				build.PartNotes.Add("{}");
				build.Failures = 0;
			}
			selfBuildRetryAfter = DateTimeOffset.Now + TimeSpan.FromMinutes(10);
			LivingProblem("Your Self Construct's build: " + ex.Message);
		}
		finally
		{
			try
			{
				SaveSelfBuild(build);
			}
			catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
			{
				LivingProblem("Your Self Construct's build couldn't be saved: " + ex.Message);
			}
			livingRunning = false;
			livingCts?.Dispose();
			livingCts = null;
			if (screen == Screens.Self)
			{
				RefreshPage();
			}
		}
		return true;
	}

	private async Task SelfBuildStepAsync(SelfBuild build, CancellationToken ct)
	{
		PersonaConfig config = companion.Registry.LoadConfig(SelfConstruct.Id);
		Primer primer = MakeSelfPrimer();
		PrimeRequest request = SelfBuildRequest(build, config);
		build.Total = primer.PartsFor(request);
		if (build.PartNotes.Count < build.Total)
		{
			int part = build.PartNotes.Count;
			SetLivingStatus(config.Name + " is reading part " + (part + 1) + " of " + build.Total + " to learn who you are…");
			build.PartNotes.Add(await primer.ReadPartAsync(request, part, ct));
			build.Problem = "";
			return;
		}
		SetLivingStatus(config.Name + " is putting it all together…");
		List<string> notes = build.PartNotes.Where((string n) => n != "{}").ToList();
		if (notes.Count == 0)
		{
			throw new InvalidDataException("nothing could be learned from the chats and files.");
		}
		PrimeProposal proposal = await primer.FinishAsync(request, notes, null, ct);
		PrimeChoice choice = new PrimeChoice
		{
			Source = "your chats and files",
			Personality = proposal.Personality,
			Drives = proposal.Drives.Where((DriveSuggestion d) => !d.Remove).ToList(),
			Memories = proposal.Memories,
			WritingStyle = proposal.WritingStyle,
			Samples = proposal.Samples
		};
		DateTimeOffset now = DateTimeOffset.Now;
		PersonaStore store = companion.Open(SelfConstruct.Id).Store;
		List<string> done = await Task.Run(() => PrimeApplier.ToPersona(config, store, choice, companion.Embed, now), ct);
		config.Save(companion.ConfigPath(SelfConstruct.Id));
		companion.Forget(SelfConstruct.Id);
		build.State = SelfBuild.Done;
		build.Finished = now;
		build.Problem = "";
		SetLivingStatus(config.Name + " has manifested.");
		Notice("Your Self Construct, " + config.Name + ", has manifested: it read " + build.Total + " part" + (build.Total == 1 ? "" : "s") + " of your chats and files" + (done.Count > 0 ? " (" + string.Join(", ", done) + ")" : "") + ". Open the Self Construct tab to meet it. The companions carry on as usual now.");
	}

	private FrameworkElement SelfBuildingPanel(SelfBuild build)
	{
		StackPanel panel = new StackPanel { HorizontalAlignment = HorizontalAlignment.Left, MaxWidth = 720 };
		panel.Children.Add(Ui.Text(SelfName() + " is still becoming you", "Type.Title"));
		int read = Math.Min(build.PartNotes.Count, build.Total);
		string where = read < build.Total ? "It has read " + read + " of " + build.Total + " part" + (build.Total == 1 ? "" : "s") + " of your chats and files." : "It has read everything and is putting it together.";
		TextBlock progress = Ui.Text(where + (build.Eager ? " It's working on it now, whether you're here or not." : " It reads while you're away (after " + settings.Living.Policy().IdleMinutes + " minutes without using Aquila).") + " Until it has manifested, the companions don't think, dream or talk to each other.", "Type.Body");
		progress.TextWrapping = TextWrapping.Wrap;
		progress.Margin = new Thickness(0, 6, 0, 12);
		panel.Children.Add(progress);
		if (build.Problem.Length > 0)
		{
			TextBlock problem = Ui.Text("Last problem: " + build.Problem + " It tries again in a few minutes.", "Type.Small");
			problem.Foreground = Ui.Brush("Danger");
			problem.TextWrapping = TextWrapping.Wrap;
			problem.Margin = new Thickness(0, 0, 0, 12);
			panel.Children.Add(problem);
		}
		WrapPanel buttons = new WrapPanel();
		Button now = Ui.Button(build.Eager ? "Wait until I'm away" : "Don't wait for me to be away", "Btn.Primary", delegate
		{
			build.Eager = !build.Eager;
			SaveSelfBuild(build);
			RefreshPage();
		});
		now.ToolTip = "Reading uses the chat model's second slot, so chatting can be a little slower while it works.";
		now.Margin = new Thickness(0, 0, 8, 8);
		buttons.Children.Add(now);
		Button stop = Ui.Button("Stop building", "Btn.Secondary", delegate
		{
			if (!AquilaDialog.Confirm(this, "Stop building?", "It keeps what you wrote in the six steps and won't use what it has read so far. The companions carry on as usual.", "Stop building", "Keep building"))
			{
				return;
			}
			livingCts?.Cancel();
			build.State = SelfBuild.Failed;
			build.Problem = "You stopped it.";
			SaveSelfBuild(build);
			RefreshPage();
		});
		stop.Margin = new Thickness(0, 0, 8, 8);
		buttons.Children.Add(stop);
		panel.Children.Add(buttons);
		return panel;
	}
}
