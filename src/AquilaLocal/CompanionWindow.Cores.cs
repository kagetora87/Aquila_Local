using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using AquilaLocal.Companion;
using AquilaLocal.Companion.Cores;
using Microsoft.Win32;

namespace AquilaLocal;

/// <summary>Companions window: the "Backup (core)" section and "Restore from a core…".</summary>
public sealed partial class CompanionWindow
{
	private CoreActions? coreActions;

	/// <summary>Set by the main window; without it the backup controls don't show.</summary>
	public CoreActions? CoreActions
	{
		get => coreActions;
		set
		{
			coreActions = value;
			Build();
		}
	}

	/// <summary>The core the person chose to restore; the main window restarts Aquila to do it once this window closes.</summary>
	public string? RestoreRequested { get; private set; }

	/// <summary>The companion the person chose to remove; the main window restarts Aquila to do it safely.</summary>
	public string? RemoveRequested { get; private set; }

	private bool coreBusy;

	private FrameworkElement CoreView(PersonaConfig config)
	{
		CoreActions actions = coreActions!;
		StackPanel panel = new StackPanel();
		TextBlock about = Ui.Text(config.Name + W("'s core is one file holding everything that makes {o} who {s} is: personality and settings, private memory, chats {s} is part of, {p} journal, moods and days, the shared story, {p} avatar and voice, and the pictures {s} remembers. If something ever goes wrong, Restore brings ") + config.Name + W(" back exactly as {s} was. Cores are kept in the Cores folder inside Aquila's folder; copy that folder anywhere to keep them safe."), "Type.Small");
		about.TextWrapping = TextWrapping.Wrap;
		about.Foreground = Ui.Brush("Text.Secondary");
		about.Margin = new Thickness(0, 0, 0, 10);
		panel.Children.Add(about);

		TextBlock last = Ui.Text(LastCoreLine(actions.Cores(), config), "Type.Body");
		last.TextWrapping = TextWrapping.Wrap;
		last.Margin = new Thickness(0, 0, 0, 10);
		panel.Children.Add(last);

		WrapPanel row = new WrapPanel { Margin = new Thickness(0, 0, 0, 8) };
		Button one = Ui.Button("Back up " + config.Name + " now", "Btn.Primary");
		Button all = Ui.Button("Back up everyone now", "Btn.Secondary");
		async void Run(string? id, string what)
		{
			if (coreBusy)
			{
				return;
			}
			coreBusy = true;
			one.IsEnabled = all.IsEnabled = false;
			Ok("Backing up " + what + "… (this takes a minute; you can keep using Aquila)");
			try
			{
				string result = await actions.BackUp(id);
				if (result.Contains("Problems:", StringComparison.Ordinal))
				{
					Problem(result);
				}
				else
				{
					Ok(result);
				}
				last.Text = LastCoreLine(actions.Cores(), config);
			}
			finally
			{
				coreBusy = false;
				one.IsEnabled = all.IsEnabled = true;
			}
		}
		one.Click += delegate { Run(config.Id, config.Name); };
		all.Click += delegate { Run(null, "everyone"); };
		one.Margin = new Thickness(0, 0, 8, 8);
		all.Margin = new Thickness(0, 0, 8, 8);
		row.Children.Add(one);
		row.Children.Add(all);
		Button restore = Ui.Button("Restore " + config.Name + "…", "Btn.Secondary", delegate
		{
			ChooseCoreToRestore(config.Id);
		});
		restore.Margin = new Thickness(0, 0, 8, 8);
		row.Children.Add(restore);
		Button open = Ui.Button("Open the Cores folder", "Btn.Secondary", delegate
		{
			OpenCoresFolder(actions.Cores().CoresRoot);
		});
		open.Margin = new Thickness(0, 0, 8, 8);
		row.Children.Add(open);
		panel.Children.Add(row);

		CheckBox daily = new CheckBox { Content = "Back up every companion automatically once a day (the newest 3 of each are kept)", IsChecked = actions.Daily(), Margin = new Thickness(0, 4, 0, 8) };
		daily.Checked += delegate { actions.SetDaily(true); };
		daily.Unchecked += delegate { actions.SetDaily(false); };
		panel.Children.Add(daily);

		string copy = actions.CopyFolder();
		TextBlock copyLine = Ui.Text(copy.Length > 0 ? "Every new core is also copied to: " + copy : "Also keep copies somewhere else, like OneDrive or a USB stick (optional):", "Type.Small");
		copyLine.TextWrapping = TextWrapping.Wrap;
		copyLine.Margin = new Thickness(0, 0, 0, 6);
		panel.Children.Add(copyLine);
		WrapPanel copyRow = new WrapPanel();
		Button choose = Ui.Button(copy.Length > 0 ? "Change folder…" : "Choose a folder…", "Btn.Secondary", delegate
		{
			OpenFolderDialog pick = new OpenFolderDialog { Title = "Choose where to keep a second copy of every core" };
			if (pick.ShowDialog(this) == true)
			{
				string chosen = pick.FolderName;
				if (IsInside(chosen, actions.Cores().CoresRoot) || IsInside(chosen, actions.Cores().DataRoot))
				{
					Problem("Choose a folder outside Aquila's own folders, so the copies are kept apart.");
					return;
				}
				actions.SetCopyFolder(chosen);
				Ok("New cores will also be copied to " + chosen + ". Press \"Back up everyone now\" to put copies there right away.");
				Build();
			}
		});
		choose.Margin = new Thickness(0, 0, 8, 0);
		copyRow.Children.Add(choose);
		if (copy.Length > 0)
		{
			Button stop = Ui.Button("Stop copying", "Btn.Secondary", delegate
			{
				actions.SetCopyFolder("");
				Ok("Cores are only kept in the Cores folder now. Copies already made stay where they are.");
				Build();
			});
			copyRow.Children.Add(stop);
		}
		panel.Children.Add(copyRow);
		if (!IsSelf(config.Id))
		{
			TextBlock removeLine = Ui.Text(W("Removing a companion saves {o} as a core first (kept for good), then takes {p} memory, sheet, days, avatar and own chats out of Aquila. Chats {s} was only a guest in, and the shared story, stay."), "Type.Small");
			removeLine.TextWrapping = TextWrapping.Wrap;
			removeLine.Foreground = Ui.Brush("Text.Secondary");
			removeLine.Margin = new Thickness(0, 16, 0, 6);
			panel.Children.Add(removeLine);
			Button remove = Ui.Button("Remove " + config.Name + "…", "Btn.Secondary", delegate
			{
				if (AquilaDialog.Confirm(this, "Remove " + config.Name + "?", config.Name + W(" will be saved as a core first, and that core is never deleted automatically. Then {p} memory, settings, journal, days, avatar and {p} own chats are taken out of Aquila.\n\nYou can bring ") + config.Name + W(" back any time with \"Restore from a core…\".\n\nAquila will close and open again to do it."), "Remove and restart", "Keep " + config.Name, DialogKind.Danger))
				{
					RemoveRequested = config.Id;
					Close();
				}
			});
			remove.Foreground = Ui.Brush("Danger");
			panel.Children.Add(remove);
		}
		return panel;
	}

	private bool IsSelf(string id)
	{
		try
		{
			return host.Registry.Entry(id).Self;
		}
		catch (PersonaConfigException)
		{
			return true;
		}
	}

	private static string LastCoreLine(PersonaCores cores, PersonaConfig config)
	{
		CoreInfo? newest = cores.List().FirstOrDefault(c => c.Manifest.PersonaId == config.Id && CoreKinds.Rotates(c.Manifest.Kind));
		return newest == null
			? config.Name + " hasn't been backed up yet."
			: "Last backed up " + newest.Manifest.Made.ToLocalTime().ToString("MMM d, h:mm tt", System.Globalization.CultureInfo.CurrentCulture) + " (" + MainWindow.Size(newest.Bytes) + ", " + newest.Manifest.Files.Count + " files).";
	}

	/// <summary>Lets the person pick a core (any companion's when personaId is null) and confirms what will happen.</summary>
	private void ChooseCoreToRestore(string? personaId)
	{
		if (CoreActions == null)
		{
			return;
		}
		PersonaCores cores = CoreActions.Cores();
		string start = cores.CoresRoot;
		if (personaId != null)
		{
			string? mine = cores.List().Where(c => c.Manifest.PersonaId == personaId).Select(c => Path.GetDirectoryName(c.File)).FirstOrDefault();
			start = mine ?? start;
		}
		Directory.CreateDirectory(cores.CoresRoot);
		OpenFileDialog dialog = new OpenFileDialog { Filter = "Companion core (*.zip)|*.zip", Title = "Choose the core to restore from", InitialDirectory = start };
		if (dialog.ShowDialog(this) != true)
		{
			return;
		}
		CoreManifest? m = PersonaCores.TryReadManifest(dialog.FileName);
		if (m == null)
		{
			Problem("That file isn't a companion core, or it's damaged. Nothing was changed.");
			return;
		}
		if (personaId != null && m.PersonaId != personaId)
		{
			Problem("That core is " + m.Name + "'s, not this companion's. Use \"Restore from a core…\" at the top to bring back someone else.");
			return;
		}
		bool exists;
		try
		{
			exists = host.Registry.Load().Personas.Any(p => p.Id == m.PersonaId);
		}
		catch (PersonaConfigException ex)
		{
			Problem(ex.Message);
			return;
		}
		string when = m.Made.ToLocalTime().ToString("MMMM d 'at' h:mm tt", System.Globalization.CultureInfo.CurrentCulture);
		string message = exists
			? m.Name + " will go back to how they were on " + when + ": their memories, settings, journal, days, avatar and voice. Shared things (chats, the story, albums) that are missing are put back; anything newer is kept.\n\nWho " + m.Name + " is right now is saved as a core first, so you can undo this.\n\nAquila will close and open again to do it."
			: m.Name + " will be added from this core (made " + when + (m.Machine.Length > 0 ? " on " + m.Machine : "") + "), with their memories, settings, days, avatar and the chats and pictures that go with them.\n\nAquila will close and open again to do it.";
		if (!AquilaDialog.Confirm(this, exists ? "Restore " + m.Name + "?" : "Add " + m.Name + " back?", message, exists ? "Restore and restart" : "Add and restart"))
		{
			return;
		}
		RestoreRequested = dialog.FileName;
		Close();
	}

	private void OpenCoresFolder(string folder)
	{
		try
		{
			Directory.CreateDirectory(folder);
			Process.Start(new ProcessStartInfo("explorer.exe") { ArgumentList = { folder } });
		}
		catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is System.ComponentModel.Win32Exception)
		{
			Problem(ex.Message);
		}
	}

	private static bool IsInside(string path, string root)
	{
		string p = Path.GetFullPath(path).TrimEnd('\\', '/');
		string r = Path.GetFullPath(root).TrimEnd('\\', '/');
		return p.Equals(r, StringComparison.OrdinalIgnoreCase) || p.StartsWith(r + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
	}
}
