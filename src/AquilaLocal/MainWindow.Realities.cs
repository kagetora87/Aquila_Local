using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using AquilaLocal.Companion;
using AquilaLocal.Companion.Group;

namespace AquilaLocal;

/// <summary>
/// Realities: separate stories, each with its own companions. The chat list shows the active reality's chats;
/// companions in the others are frozen (no thoughts, dreams, messages or talks with each other). When a reality
/// comes back, its companions' clocks move on by the pause, so nothing has "piled up", and each simply takes the
/// present as it is in her first message back.
/// </summary>
public partial class MainWindow
{
	private RealityBook? realityBook;

	private Button? realityButton;

	private TextBlock? realityName;

	private RealityBook Realities
	{
		get
		{
			if (realityBook == null)
			{
				realityBook = new RealityBook(Path.Combine(companion.Registry.Root, "realities.json"));
				EnsureRealities();
			}
			return realityBook;
		}
	}

	private void EnsureRealities()
	{
		try
		{
			RegistryManifest m = companion.Registry.Load();
			List<string> ids = m.Personas.Select((PersonaEntry p) => p.Id).ToList();
			if (realityBook!.Ensure(ids, m.SelfEntry?.Id))
			{
				realityBook.Save();
			}
		}
		catch (Exception ex) when (ex is PersonaConfigException || ex is IOException || ex is UnauthorizedAccessException)
		{
			Notice("Realities: " + ex.Message);
		}
	}

	/// <summary>Whether she's in the active reality (and so lives, talks and shows in the chat list).</summary>
	private bool IsLive(string personaId)
	{
		if (personaId.Length == 0 || companion == null)
		{
			return true;
		}
		try
		{
			return Realities.IsLive(personaId);
		}
		catch (PersonaConfigException)
		{
			return true;
		}
	}

	/// <summary>Whether she goes on living: in the reality you're in, or in a paused one you let keep living.</summary>
	private bool IsAlive(string personaId)
	{
		if (personaId.Length == 0 || companion == null)
		{
			return true;
		}
		try
		{
			return Realities.IsAlive(personaId);
		}
		catch (PersonaConfigException)
		{
			return true;
		}
	}

	private bool SameReality(string a, string b)
	{
		try
		{
			return string.Equals(Realities.Of(a)?.Id, Realities.Of(b)?.Id, StringComparison.OrdinalIgnoreCase);
		}
		catch (PersonaConfigException)
		{
			return true;
		}
	}

	/// <summary>A chat belongs to the reality of the companion it's with; chats without one show everywhere.</summary>
	private bool InActiveReality(ChatSession c) => !c.IsCompanion || c.PersonaId.Length == 0 || IsLive(c.PersonaId);

	/// <summary>The reality picker at the top of the chat list.</summary>
	private void InitializeRealities()
	{
		if (ChatSearch.Parent is not FrameworkElement searchRow || searchRow.Parent is not DockPanel dock)
		{
			return;
		}
		realityName = new TextBlock { VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
		StackPanel content = new StackPanel { Orientation = Orientation.Horizontal };
		content.Children.Add(new TextBlock { Text = "", FontFamily = Ui.FontIcon, FontSize = 13, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) });
		content.Children.Add(realityName);
		content.Children.Add(new TextBlock { Text = "", FontFamily = Ui.FontIcon, FontSize = 10, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 0, 0) });
		realityButton = new Button
		{
			Style = Ui.Style("Btn.Secondary"),
			Content = content,
			Height = 34,
			MinHeight = 0,
			HorizontalAlignment = HorizontalAlignment.Stretch,
			HorizontalContentAlignment = HorizontalAlignment.Left,
			Margin = new Thickness(0, 0, 0, 10),
			ToolTip = "Realities: separate stories, each with its own companions. Everyone in the others is paused in time."
		};
		realityButton.Click += delegate { RealityMenu(); };
		DockPanel.SetDock(realityButton, Dock.Top);
		dock.Children.Insert(dock.Children.IndexOf(searchRow), realityButton);
		ShowReality();
	}

	private void ShowReality()
	{
		if (realityName == null || companion == null)
		{
			return;
		}
		try
		{
			Reality r = Realities.Active;
			realityName.Text = r.Name;
			realityButton!.Visibility = Visibility.Visible;
		}
		catch (Exception ex) when (ex is PersonaConfigException || ex is InvalidOperationException)
		{
			realityName.Text = "Realities unavailable";
		}
	}

	private void RealityMenu()
	{
		RealityBook book;
		try
		{
			book = Realities;
			book.Reload();
			EnsureRealities();
		}
		catch (PersonaConfigException ex)
		{
			Notice(ex.Message);
			return;
		}
		Dictionary<string, string> names = new Dictionary<string, string>();
		try
		{
			foreach (PersonaEntry p in companion.Registry.Load().Personas)
			{
				names[p.Id] = p.Name;
			}
		}
		catch (PersonaConfigException)
		{
		}
		ContextMenu menu = new ContextMenu { PlacementTarget = realityButton, Placement = PlacementMode.Bottom };
		foreach (Reality r in book.All)
		{
			string who = string.Join(", ", r.PersonaIds.Select((string id) => names.TryGetValue(id, out string? n) ? n : id).Take(6));
			MenuItem item = new MenuItem
			{
				Header = r.Inner ? r.Name + "  ·  your Self Construct" : r.Name + (r.PersonaIds.Count > 0 ? "  ·  " + who : "  ·  nobody yet"),
				IsCheckable = true,
				IsChecked = r.Id == book.ActiveId,
				ToolTip = r.Id == book.ActiveId ? "The story going on now" : "Paused" + (r.FrozenAt is DateTimeOffset f ? " since " + f.ToLocalTime().ToString("ddd MMM d, h:mm tt") : "") + ". Click to go back to it."
			};
			string id = r.Id;
			item.Click += delegate { SwitchReality(id); };
			menu.Items.Add(item);
		}
		menu.Items.Add(new Separator());
		menu.Items.Add(MenuEntry("", "New reality…", "Start a separate story; move companions into it", true, delegate { NewReality(); }));
		menu.Items.Add(MenuEntry("", "Who's in which reality…", "Each companion is in one reality", true, delegate { OpenRealityMembers(); }));
		menu.Items.Add(MenuEntry("", "Rename “" + book.Active.Name + "”…", "", !book.Active.Inner, delegate { RenameReality(); }));
		MenuItem remove = MenuEntry("", "Remove a paused reality…", "Its companions join this one; nothing is deleted from their memories", !book.Active.Inner && book.Stories.Any((Reality r) => r.Id != book.ActiveId), delegate { RemoveReality(); });
		menu.Items.Add(remove);
		menu.Items.Add(new Separator());
		// The app's menus have no submenus, so these sit in the menu itself under a heading.
		MenuItem lives = new MenuItem { Header = "Lives in paused realities (ticked = they go on living)", IsEnabled = false, ToolTip = "Normally everyone in a paused reality is frozen in time. Tick one to let its companions go on thinking, going out and talking to each other while you're elsewhere. They message you once you're back there." };
		menu.Items.Add(lives);
		MenuItem every = new MenuItem { Header = "    Every reality", IsCheckable = true, IsChecked = book.AllKeepLiving, ToolTip = "All paused realities go on living, new ones too" };
		every.Click += delegate { SetRealitiesLiving(null, !book.AllKeepLiving); };
		menu.Items.Add(every);
		foreach (Reality r in book.Stories)
		{
			string rid = r.Id;
			bool on = r.KeepsLiving || book.AllKeepLiving;
			MenuItem one = new MenuItem
			{
				Header = "    " + r.Name + (r.Id == book.ActiveId ? " (also after you leave it)" : ""),
				IsCheckable = true,
				IsChecked = on,
				IsEnabled = !book.AllKeepLiving,
				ToolTip = r.Id == book.ActiveId ? "Ticked, it keeps living after you switch away from it" : on ? "Its companions are living while it's paused" : "Frozen in time while paused"
			};
			one.Click += delegate { SetRealitiesLiving(rid, !r.KeepsLiving); };
			menu.Items.Add(one);
		}
		menu.IsOpen = true;
	}

	/// <summary>Sets the current story aside and brings another back; the ones coming back carry on in the present.</summary>
	private void SwitchReality(string realityId, bool pickChat = true)
	{
		if (busy)
		{
			Notice("Wait for the reply to finish, then switch realities.");
			ShowReality();
			return;
		}
		RealityBook book = Realities;
		if (book.ActiveId == realityId)
		{
			return;
		}
		InterruptLiving();
		DateTimeOffset now = DateTimeOffset.Now;
		// A reality you let keep living goes on after you leave it.
		List<string> leaving = book.Lives(book.Active) && (book.Active.KeepsLiving || book.AllKeepLiving) ? new List<string>() : book.Active.PersonaIds.ToList();
		TimeSpan pause = book.Switch(realityId, now);
		Reality back = book.Active;
		try
		{
			book.Save();
		}
		catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
		{
			Notice("Couldn't save the realities: " + ex.Message);
			return;
		}
		// A talk between companions who were just paused ends where it is.
		try
		{
			Meetups.Reload();
			foreach (Meetup m in Meetups.All.Where((Meetup m) => !m.Ended && (leaving.Contains(m.A) || leaving.Contains(m.B))).ToList())
			{
				m.Ended = true;
			}
			Meetups.Save();
		}
		catch (Exception ex) when (ex is PersonaConfigException || ex is IOException)
		{
		}
		if (pause > TimeSpan.Zero)
		{
			// Opening each companion's memory to move her clocks is the slow part, so it runs in the
			// background; the next message waits for it, so she never answers with the old clock.
			List<string> returning = back.PersonaIds.ToList();
			foreach (string id in returning)
			{
				MoveWhereaboutsOn(id, pause);
			}
			pendingCompanion = AfterPending(pendingCompanion, () => Task.Run(delegate
			{
				try
				{
					foreach (string id in returning)
					{
						MoveClocksOn(id, pause);
					}
				}
				catch (Exception ex)
				{
					App.LogError(ex);
				}
			}));
		}
		ShowReality();
		ApplyChatFilter();
		RefreshChatRows();
		if (pickChat && current != null && !InActiveReality(current))
		{
			ChatSession? next = chats.Where(InActiveReality).OrderByDescending((ChatSession c) => c.Updated).FirstOrDefault();
			if (next != null)
			{
				ChatsList.SelectedItem = next;
			}
			else
			{
				NewChat();
			}
		}
		StatusText.Text = "Now in “" + back.Name + "”";
	}

	/// <summary>Lets one paused reality (or all, with a null id) go on living, or freezes it again. Frozen time doesn't count for them.</summary>
	private void SetRealitiesLiving(string? realityId, bool on)
	{
		RealityBook book = Realities;
		book.Reload();
		DateTimeOffset now = DateTimeOffset.Now;
		List<(Reality Reality, TimeSpan Pause)> thawed = new List<(Reality, TimeSpan)>();
		List<string> frozen = new List<string>();
		if (realityId == null)
		{
			List<string> wasLiving = book.Stories.Where((Reality r) => r.Id != book.ActiveId && book.Lives(r)).Select((Reality r) => r.Id).ToList();
			thawed = book.SetAllKeepLiving(on, now);
			frozen = book.Stories.Where((Reality r) => wasLiving.Contains(r.Id) && !book.Lives(r)).SelectMany((Reality r) => r.PersonaIds).ToList();
		}
		else if (book.All.FirstOrDefault((Reality x) => x.Id == realityId) is Reality one)
		{
			bool was = book.Lives(one);
			TimeSpan pause = book.SetKeepsLiving(one, on, now);
			if (!was && book.Lives(one))
			{
				thawed.Add((one, pause));
			}
			else if (was && !book.Lives(one))
			{
				frozen.AddRange(one.PersonaIds);
			}
		}
		try
		{
			book.Save();
		}
		catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
		{
			Notice("Couldn't save the realities: " + ex.Message);
			return;
		}
		if (frozen.Count > 0)
		{
			InterruptLiving();
			EndMeetupsOf(frozen);
		}
		foreach ((Reality back, TimeSpan pause) in thawed)
		{
			if (pause <= TimeSpan.Zero)
			{
				continue;
			}
			List<string> waking = back.PersonaIds.ToList();
			foreach (string id in waking)
			{
				MoveWhereaboutsOn(id, pause);
			}
			pendingCompanion = AfterPending(pendingCompanion, () => Task.Run(delegate
			{
				try
				{
					foreach (string id in waking)
					{
						MoveClocksOn(id, pause);
					}
				}
				catch (Exception ex)
				{
					App.LogError(ex);
				}
			}));
		}
		string what = realityId == null ? "Every reality" : "“" + (book.All.FirstOrDefault((Reality x) => x.Id == realityId)?.Name ?? "That reality") + "”";
		StatusText.Text = what + (on ? " keeps living while paused." : " is frozen in time while paused.");
	}

	private void EndMeetupsOf(List<string> personaIds)
	{
		try
		{
			Meetups.Reload();
			foreach (Meetup m in Meetups.All.Where((Meetup m) => !m.Ended && (personaIds.Contains(m.A) || personaIds.Contains(m.B))).ToList())
			{
				m.Ended = true;
			}
			Meetups.Save();
		}
		catch (Exception ex) when (ex is PersonaConfigException || ex is IOException)
		{
		}
	}

	/// <summary>Her paused time doesn't count: drives, "since we last talked", plans and whereabouts all move on by the pause.</summary>
	private void MoveClocksOn(string personaId, TimeSpan pause)
	{
		try
		{
			CompanionRuntime runtime = companion.Open(personaId);
			runtime.Store.ShiftClocks(pause);
		}
		catch (Exception ex) when (ex is PersonaConfigException || ex is IOException || ex is InvalidOperationException || ex is FormatException || ex is Microsoft.Data.Sqlite.SqliteException)
		{
		}
		try
		{
			FollowUpStore.Shift(personaId, pause);
		}
		catch (Exception ex) when (ex is PersonaConfigException || ex is IOException || ex is UnauthorizedAccessException)
		{
		}
	}

	private void MoveWhereaboutsOn(string personaId, TimeSpan pause)
	{
		try
		{
			Whereabouts? w = Whereabouts.Get(personaId);
			if (w != null)
			{
				w.At += pause;
				if (w.Until is DateTimeOffset u)
				{
					w.Until = u + pause;
				}
				Whereabouts.Set(w);
			}
		}
		catch (Exception ex) when (ex is PersonaConfigException || ex is IOException || ex is UnauthorizedAccessException)
		{
		}
	}

	/// <summary>Her first message back after her reality was paused: the present is simply now. Said once.</summary>
	private string RealityNoteFor(string personaId)
	{
		try
		{
			Reality r = Realities.Active;
			if (!r.ToTell.Contains(personaId))
			{
				return "";
			}
			r.ToTell.Remove(personaId);
			Realities.Save();
			return RealityBook.BackNote(DateTimeOffset.Now);
		}
		catch (Exception ex) when (ex is PersonaConfigException || ex is IOException || ex is UnauthorizedAccessException)
		{
			return "";
		}
	}

	private void NewReality()
	{
		string? name = AskName("New reality", "What's this story called?", "");
		if (name == null)
		{
			return;
		}
		Reality r = Realities.Create(name);
		Realities.Save();
		ShowReality();
		OpenRealityMembers(r.Id);
	}

	private void RenameReality()
	{
		Reality r = Realities.Active;
		string? name = AskName("Rename reality", "A new name for “" + r.Name + "”", r.Name);
		if (name == null)
		{
			return;
		}
		r.Name = RealityBook.Clean(name);
		Realities.Save();
		ShowReality();
	}

	private void RemoveReality()
	{
		List<Reality> paused = Realities.Stories.Where((Reality r) => r.Id != Realities.ActiveId).ToList();
		if (paused.Count == 0)
		{
			return;
		}
		ComboBox pick = new ComboBox { MinWidth = 260 };
		foreach (Reality r in paused)
		{
			pick.Items.Add(new ComboBoxItem { Content = r.Name, Tag = r.Id });
		}
		pick.SelectedIndex = 0;
		AquilaWindow window = new AquilaWindow { Title = "Aquila · Remove a reality", Width = 460, Height = 300, Owner = this, WindowStartupLocation = WindowStartupLocation.CenterOwner };
		Button cancel = Ui.Button("Cancel", "Btn.Secondary", delegate { window.Close(); });
		Button ok = Ui.Button("Remove", "Btn.Primary", delegate { window.DialogResult = true; });
		window.Content = Ui.DialogScaffold("Remove a reality", "Its companions move into “" + Realities.Active.Name + "”. Their chats and memories stay as they are.", Ui.Field("Which one", pick, "", 0), null, cancel, ok);
		if (window.ShowDialog() == true && (pick.SelectedItem as ComboBoxItem)?.Tag is string id)
		{
			Realities.Remove(id);
			Realities.Save();
			ShowReality();
			ApplyChatFilter();
		}
	}

	/// <summary>Which reality each companion is in.</summary>
	private void OpenRealityMembers(string? highlight = null)
	{
		RealityBook book = Realities;
		EnsureRealities();
		List<PersonaEntry> personas;
		try
		{
			personas = companion.Registry.Load().Companions.ToList();
		}
		catch (PersonaConfigException ex)
		{
			Notice(ex.Message);
			return;
		}
		StackPanel rows = new StackPanel();
		List<(string Id, ComboBox Pick)> picks = new List<(string, ComboBox)>();
		foreach (PersonaEntry p in personas)
		{
			DockPanel row = new DockPanel { Margin = new Thickness(0, 8, 0, 0) };
			ComboBox pick = new ComboBox { Width = 240 };
			foreach (Reality r in book.Stories)
			{
				pick.Items.Add(new ComboBoxItem { Content = r.Name + (r.Id == book.ActiveId ? " (now)" : ""), Tag = r.Id });
			}
			string have = book.Of(p.Id)?.Id ?? book.ActiveId;
			pick.SelectedItem = pick.Items.OfType<ComboBoxItem>().FirstOrDefault((ComboBoxItem i) => (string)i.Tag == have);
			DockPanel.SetDock(pick, Dock.Right);
			row.Children.Add(pick);
			StackPanel who = new StackPanel { Orientation = Orientation.Horizontal };
			who.Children.Add(InviteWindow.Face(new InviteWindow.Party(p.Id, p.Name, GuestPicture(p.Id)), 32));
			who.Children.Add(new TextBlock { Text = p.Name, FontSize = 14, Foreground = Ui.Brush("Text.Primary"), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(10, 0, 0, 0) });
			row.Children.Add(who);
			rows.Children.Add(row);
			picks.Add((p.Id, pick));
		}
		AquilaWindow window = new AquilaWindow { Title = "Aquila · Realities", Width = 600, Height = 640, Owner = this, WindowStartupLocation = WindowStartupLocation.CenterOwner };
		Button cancel = Ui.Button("Cancel", "Btn.Secondary", delegate { window.Close(); });
		Button ok = Ui.Button("Save", "Btn.Primary", delegate { window.DialogResult = true; });
		string about = "Each companion is in one reality. Only the one going on now (" + book.Active.Name + ") lives: the others are paused in time, and pick up in the present when you go back to them."
			+ (highlight != null ? " Pick who's in “" + (book.All.FirstOrDefault((Reality r) => r.Id == highlight)?.Name ?? "") + "”." : "");
		window.Content = Ui.DialogScaffold("Who's in which reality", about, new ScrollViewer { Content = rows, VerticalScrollBarVisibility = ScrollBarVisibility.Auto }, null, cancel, ok);
		if (window.ShowDialog() != true)
		{
			return;
		}
		DateTimeOffset now = DateTimeOffset.Now;
		foreach ((string id, ComboBox pick) in picks)
		{
			if ((pick.SelectedItem as ComboBoxItem)?.Tag is string target && book.Of(id)?.Id != target)
			{
				bool wasLive = book.IsLive(id);
				book.Move(id, target);
				// Moving into a paused reality pauses her from now; moving into this one, she carries on.
				if (wasLive && !book.IsLive(id))
				{
					InterruptLiving();
				}
			}
		}
		book.Save();
		ShowReality();
		ApplyChatFilter();
		RefreshChatRows();
		RefreshGuests();
	}

	private string? AskName(string title, string question, string start)
	{
		TextBox box = new TextBox { Text = start, MinWidth = 320 };
		AquilaWindow window = new AquilaWindow { Title = "Aquila · " + title, Width = 480, Height = 280, Owner = this, WindowStartupLocation = WindowStartupLocation.CenterOwner };
		Button cancel = Ui.Button("Cancel", "Btn.Secondary", delegate { window.Close(); });
		Button ok = Ui.Button("OK", "Btn.Primary", delegate { window.DialogResult = true; });
		ok.IsDefault = true;
		window.Content = Ui.DialogScaffold(title, question, box, null, cancel, ok);
		window.Loaded += delegate
		{
			box.Focus();
			box.SelectAll();
		};
		return window.ShowDialog() == true && box.Text.Trim().Length > 0 ? box.Text.Trim() : null;
	}
}
