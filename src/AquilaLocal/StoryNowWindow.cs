using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using AquilaLocal.Companion;
using AquilaLocal.Companion.Living;

namespace AquilaLocal;

/// <summary>
/// "What just happened" for one companion: exactly the block everything that adds to her story is given first, and
/// the scene endings she's keeping. You can take back an ending that's wrong, or add one yourself.
/// </summary>
public sealed class StoryNowWindow : AquilaWindow
{
	private readonly Endings endings;

	private readonly string personaId;

	private readonly Func<string> block;

	private readonly TextBox view = new TextBox { IsReadOnly = true, TextWrapping = TextWrapping.Wrap, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, AcceptsReturn = true, MinHeight = 260, FontFamily = new FontFamily("Cascadia Mono, Consolas") };

	private readonly StackPanel notes = new StackPanel();

	private readonly TextBox addText = new TextBox { MinWidth = 380 };

	private readonly TextBlock status = new TextBlock { TextWrapping = TextWrapping.Wrap };

	public StoryNowWindow(Endings endings, string personaId, string name, Func<string> block)
	{
		this.endings = endings;
		this.personaId = personaId;
		this.block = block;
		base.Title = "Aquila · What just happened for " + name;
		base.Width = 900;
		base.Height = 820;
		base.MinWidth = 560;
		base.MinHeight = 420;
		base.WindowStartupLocation = WindowStartupLocation.CenterOwner;
		CloseOnEscape = true;
		StackPanel body = new StackPanel();
		body.Children.Add(Ui.Text("Scene endings " + name + " is keeping (until a later scene changes them, or 3 days):", "Type.Label"));
		body.Children.Add(notes);
		DockPanel add = new DockPanel { Margin = new Thickness(0, 8, 0, 16) };
		Button addButton = Ui.Button("Add", "Btn.Secondary", delegate { Add(); });
		DockPanel.SetDock(addButton, Dock.Right);
		add.Children.Add(addButton);
		addText.Margin = new Thickness(0, 0, 8, 0);
		addText.ToolTip = "Something that stands until it changes, in plain words, like: Ru isn't coming home tonight.";
		add.Children.Add(addText);
		body.Children.Add(add);
		body.Children.Add(Ui.Text("Exactly what " + name + " is given before reading, looking back, scrolling, thinking, planning a day or writing to you:", "Type.Label"));
		body.Children.Add(view);
		ScrollViewer scroll = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = body };
		Button refresh = Ui.Button("Refresh", "Btn.Secondary", delegate { Show(); });
		Button close = Ui.Button("Close", "Btn.Primary", delegate { Close(); });
		base.Content = Ui.DialogScaffold("What just happened for " + name, "The newest moments from " + name + "'s chats, calls, talks and own doings, how recent scenes ended, where everyone is and what's planned.", scroll, status, refresh, close);
		Show();
	}

	private void Show()
	{
		DateTimeOffset now = DateTimeOffset.Now;
		notes.Children.Clear();
		try
		{
			endings.Reload();
			List<StandingNote> mine = endings.StandingFor(personaId, now);
			if (mine.Count == 0)
			{
				notes.Children.Add(Ui.Text("None right now. When a chat has been quiet for 8 minutes, what it ended on is noted here.", "Type.Small"));
			}
			foreach (StandingNote n in mine)
			{
				DockPanel row = new DockPanel { Margin = new Thickness(0, 4, 0, 4) };
				StandingNote note = n;
				Button remove = Ui.Button("Remove", "Btn.Ghost", delegate { Remove(note); });
				remove.ToolTip = "It didn't happen this way, or it no longer stands";
				DockPanel.SetDock(remove, Dock.Right);
				row.Children.Add(remove);
				row.Children.Add(new TextBlock { Text = n.At.ToLocalTime().ToString("ddd h:mm tt", CultureInfo.InvariantCulture) + "  ·  " + n.Text, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center, Foreground = Ui.Brush("Text.Primary") });
				notes.Children.Add(row);
			}
		}
		catch (Exception ex) when (ex is PersonaConfigException || ex is IOException || ex is UnauthorizedAccessException)
		{
			status.Text = ex.Message;
		}
		string text = block();
		view.Text = text.Length > 0 ? text : "Nothing yet: no recent chats, talks or doings.";
	}

	private void Remove(StandingNote note)
	{
		try
		{
			endings.Reload();
			StandingNote? n = endings.Notes.FirstOrDefault((StandingNote x) => x.Id == note.Id);
			if (n != null)
			{
				n.ReplacedAt = DateTimeOffset.Now;
				endings.Save();
			}
			status.Text = "Removed.";
		}
		catch (Exception ex) when (ex is PersonaConfigException || ex is IOException || ex is UnauthorizedAccessException)
		{
			status.Text = ex.Message;
		}
		Show();
	}

	private void Add()
	{
		string text = addText.Text.Trim();
		if (text.Length < 4)
		{
			status.Text = "Write what stands, like: Ru isn't coming home tonight.";
			return;
		}
		try
		{
			endings.Reload();
			endings.Notes.Add(new StandingNote { At = DateTimeOffset.Now, Text = text.Length <= 240 ? text : text[..240], PersonaIds = new List<string> { personaId }, ChatId = "you" });
			endings.Save();
			addText.Text = "";
			status.Text = "Added.";
		}
		catch (Exception ex) when (ex is PersonaConfigException || ex is IOException || ex is UnauthorizedAccessException)
		{
			status.Text = ex.Message;
		}
		Show();
	}
}
