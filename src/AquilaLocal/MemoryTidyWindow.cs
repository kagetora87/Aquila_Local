using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using AquilaLocal.Companion;
using AquilaLocal.Companion.Living;

namespace AquilaLocal;

/// <summary>
/// "Memory tidy-ups": every change her nightly memory tidy-up made (repeated memories combined, ones that no longer
/// hold let go), newest first, with what it was before, why, and an Undo button. Opening it marks them as seen.
/// </summary>
public sealed class MemoryTidyWindow : AquilaWindow
{
	private readonly CompanionHost host;

	private readonly TidyStore tidies;

	private readonly string personaId;

	private readonly string name;

	private readonly StackPanel body = new StackPanel();

	private readonly TextBlock status = new TextBlock { TextWrapping = TextWrapping.Wrap };

	private readonly HashSet<string> unseen;

	public MemoryTidyWindow(CompanionHost host, TidyStore tidies, string personaId, string name)
	{
		this.host = host;
		this.tidies = tidies;
		this.personaId = personaId;
		this.name = name;
		base.Title = "Aquila · " + name + "'s memory tidy-ups";
		base.Width = 760;
		base.Height = 780;
		base.MinWidth = 520;
		base.MinHeight = 400;
		base.WindowStartupLocation = WindowStartupLocation.CenterOwner;
		CloseOnEscape = true;
		List<TidyChange> all = tidies.Changes(personaId);
		unseen = all.Where((TidyChange c) => !c.Seen).Select((TidyChange c) => c.Id).ToHashSet();
		if (unseen.Count > 0)
		{
			foreach (TidyChange c in all)
			{
				c.Seen = true;
			}
			tidies.SaveChanges(personaId, all);
		}
		Button close = Ui.Button("Close", "Btn.Primary", delegate { Close(); });
		base.Content = Ui.DialogScaffold(name + "'s memory tidy-ups", "About once a day, while asleep, " + name + " goes over everything in long-term memory: memories that say the same thing are combined into one, and ones that are no longer true or no longer matter are let go. Nothing is ever deleted. Undo any change here and the memories go back exactly as they were.", body, status, close);
		Build();
	}

	private void Build()
	{
		body.Children.Clear();
		List<TidyChange> all = tidies.Changes(personaId);
		if (all.Count == 0)
		{
			body.Children.Add(Ui.Text(name + " hasn't tidied anything yet. It happens while Living mode is on and you're away, once there are enough memories to be worth it.", "Type.Body"));
			return;
		}
		foreach (TidyChange c in Enumerable.Reverse(all))
		{
			body.Children.Add(Card(c));
		}
	}

	private UIElement Card(TidyChange c)
	{
		StackPanel panel = new StackPanel { Margin = new Thickness(0, 0, 0, 4) };
		StackPanel head = new StackPanel { Orientation = Orientation.Horizontal };
		string what = c.Kind == "merge" ? "Combined " + c.Before.Count + " memories" : "Let go of a memory";
		head.Children.Add(new TextBlock { Text = c.At.ToLocalTime().ToString("ddd, MMM d") + "  ·  " + what, FontWeight = FontWeights.SemiBold, Foreground = Ui.Brush("Text.Primary"), VerticalAlignment = VerticalAlignment.Center });
		if (c.Undone)
		{
			head.Children.Add(new TextBlock { Text = "  ·  You undid this", Foreground = Ui.Brush("Text.Tertiary"), VerticalAlignment = VerticalAlignment.Center });
		}
		else if (unseen.Contains(c.Id))
		{
			head.Children.Add(new Border
			{
				Background = Ui.Brush("Accent"),
				CornerRadius = new CornerRadius(8),
				Padding = new Thickness(7, 1, 7, 1),
				Margin = new Thickness(10, 0, 0, 0),
				VerticalAlignment = VerticalAlignment.Center,
				Child = new TextBlock { Text = "New", FontSize = 11, FontWeight = FontWeights.SemiBold, Foreground = Ui.Brush("Bg.Sidebar") }
			});
		}
		Expander x = new Expander { Header = head, Style = Ui.Style("Expander.Card"), Margin = new Thickness(0, 0, 0, 8), IsExpanded = unseen.Contains(c.Id) };
		if (c.Why.Length > 0)
		{
			panel.Children.Add(Ui.Text("Why: " + c.Why, "Type.Small"));
		}
		GrowthWindow.AddLines(panel, c.Kind == "merge" ? "Before" : "The memory", c.Before, "Danger");
		if (c.Kind == "merge")
		{
			GrowthWindow.AddLines(panel, "Now one memory", new List<string> { c.After }, "Accent");
		}
		if (!c.Undone)
		{
			Button undo = Ui.Button(Ui.IconLabel("", "Undo this"), "Btn.Secondary", delegate { Undo(c); });
			undo.Margin = new Thickness(0, 12, 0, 0);
			undo.HorizontalAlignment = HorizontalAlignment.Left;
			panel.Children.Add(undo);
		}
		x.Content = panel;
		return x;
	}

	private void Undo(TidyChange c)
	{
		try
		{
			CompanionRuntime runtime = host.Open(personaId);
			List<TidyChange> all = tidies.Changes(personaId);
			TidyChange? mine = all.FirstOrDefault((TidyChange t) => t.Id == c.Id);
			if (mine == null || !MemoryTidy.Undo(runtime.Store, mine, DateTimeOffset.Now))
			{
				Say("These memories have changed again since (a later note or tidy-up corrected them), so this wasn't undone. You can edit them in Memories.", bad: true);
				return;
			}
			tidies.SaveChanges(personaId, all);
			host.Forget(personaId);
			Say("Undone. The memories are back as they were, from " + name + "'s next message.", bad: false);
			Build();
		}
		catch (Exception ex) when (ex is PersonaConfigException || ex is IOException || ex is UnauthorizedAccessException || ex is ArgumentException)
		{
			Say(ex.Message, bad: true);
		}
	}

	private void Say(string text, bool bad)
	{
		status.Text = text;
		status.Foreground = Ui.Brush(bad ? "Danger" : "Text.Secondary");
	}
}
