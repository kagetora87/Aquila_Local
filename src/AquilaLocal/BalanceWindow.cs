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
using AquilaLocal.Companion.Living;

namespace AquilaLocal;

/// <summary>
/// Balance her personality: the chat model suggests the everyday side a wound-heavy sheet is missing (tastes,
/// humour, interests, habits), and you look it over, edit it and use it, or leave the sheet as it is. A used
/// change goes in "How she's changed", where it can be undone.
/// </summary>
public sealed class BalanceWindow : AquilaWindow
{
	private readonly CompanionHost host;

	private readonly GrowthStore growths;

	private readonly string personaId;

	private readonly string name;

	private readonly string gender;

	private readonly Func<string, string, CancellationToken, Task<string>> ask;

	private readonly StackPanel body = new StackPanel();

	private readonly TextBlock status = new TextBlock { TextWrapping = TextWrapping.Wrap };

	private readonly Button use;

	private readonly Button again;

	private readonly CancellationTokenSource cts = new CancellationTokenSource();

	private string before = "";

	private SheetBalanceSuggestion? suggestion;

	private TextBox? edit;

	private string W(string text) => Genders.Words(text, gender);

	public BalanceWindow(CompanionHost host, GrowthStore growths, string personaId, string name, string gender, Func<string, string, CancellationToken, Task<string>> ask)
	{
		this.host = host;
		this.growths = growths;
		this.personaId = personaId;
		this.name = name;
		this.gender = gender;
		this.ask = ask;
		base.Title = "Aquila · Balance " + name + "'s personality";
		base.Width = 780;
		base.Height = 820;
		base.MinWidth = 560;
		base.MinHeight = 420;
		base.WindowStartupLocation = WindowStartupLocation.CenterOwner;
		CloseOnEscape = true;
		use = Ui.Button("Use this", "Btn.Primary", delegate { Use(); });
		use.IsEnabled = false;
		again = Ui.Button("Suggest again", "Btn.Secondary", async delegate { await SuggestAsync(); });
		again.IsEnabled = false;
		Button cancel = Ui.Button("Close", "Btn.Secondary", delegate { Close(); });
		base.Content = Ui.DialogScaffold("Balance " + name + "'s personality", W("Personality sheets often say a lot about a character's fears and longings and little about {p} everyday self, so {s} keeps coming back to the same feelings. This adds what's missing (what {s} likes and argues about, what makes {o} laugh, hobbies, little habits) and keeps everything you wrote. Nothing changes until you press Use this."), new ScrollViewer { Content = body, VerticalScrollBarVisibility = ScrollBarVisibility.Auto }, status, again, cancel, use);
		base.Loaded += async delegate { await SuggestAsync(); };
		base.Closed += delegate { cts.Cancel(); };
	}

	private async Task SuggestAsync()
	{
		use.IsEnabled = false;
		again.IsEnabled = false;
		body.Children.Clear();
		body.Children.Add(Ui.Text(W("Reading " + name + "'s personality and what {s} remembers… This takes a minute or two."), "Type.Body"));
		Say("", bad: false);
		try
		{
			string path = host.ConfigPath(personaId);
			PersonaConfig config = PersonaConfig.Load(path);
			before = MainWindow.Normalize(config.PersonalitySheet);
			List<string> memories = new List<string>();
			try
			{
				memories = host.Open(personaId).Store.ActiveMemory().Select((AquilaLocal.Companion.MemoryEntry m) => m.Text).ToList();
			}
			catch (Exception ex) when (ex is IOException || ex is PersonaConfigException || ex is DriveStateUnavailableException || ex is UnauthorizedAccessException)
			{
			}
			string answer = await ask(SheetBalance.Prompt(name, config.Gender), SheetBalance.User(before, memories), cts.Token);
			suggestion = SheetBalance.Parse(answer, before);
			Show();
		}
		catch (OperationCanceledException)
		{
		}
		catch (Exception ex) when (ex is IOException || ex is PersonaConfigException || ex is HttpRequestException || ex is InvalidOperationException || ex is JsonException || ex is UnauthorizedAccessException)
		{
			body.Children.Clear();
			Say("It couldn't be done: " + ex.Message, bad: true);
		}
		finally
		{
			again.IsEnabled = true;
		}
	}

	private void Show()
	{
		body.Children.Clear();
		edit = null;
		if (suggestion == null)
		{
			body.Children.Add(Ui.Text("The model's answer rewrote too much of the sheet (or wasn't usable), so it was set aside. Press Suggest again to try once more.", "Type.Body"));
			return;
		}
		if (!suggestion.Needed)
		{
			body.Children.Add(Ui.Text(W(name + "'s personality already has a good everyday side, so nothing was suggested. You can press Suggest again if you'd like a second opinion."), "Type.Body"));
			return;
		}
		if (suggestion.Summary.Length > 0)
		{
			TextBlock summary = Ui.Text("“" + suggestion.Summary + "”", "Type.Body");
			summary.FontStyle = FontStyles.Italic;
			body.Children.Add(summary);
		}
		(List<string> taken, List<string> added) = GrowthWindow.Diff(before, suggestion.After);
		GrowthWindow.AddLines(body, "Softened or taken out", taken, "Danger");
		GrowthWindow.AddLines(body, "Added", added, "Accent");
		body.Children.Add(Ui.Section(W("{P} whole personality with this (you can edit it before using it)"), 16));
		edit = new TextBox { Text = suggestion.After, AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, Height = 300, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, VerticalContentAlignment = VerticalAlignment.Top };
		body.Children.Add(edit);
		use.IsEnabled = true;
	}

	private void Use()
	{
		if (edit == null)
		{
			return;
		}
		string after = MainWindow.Normalize(edit.Text);
		if (after.Length == 0)
		{
			Say("The personality can't be empty.", bad: true);
			return;
		}
		try
		{
			string path = host.ConfigPath(personaId);
			PersonaConfig config = PersonaConfig.Load(path);
			if (MainWindow.Normalize(config.PersonalitySheet) != before)
			{
				Say(W(name + "'s personality changed while this was being written, so it wasn't touched. Press Suggest again."), bad: true);
				return;
			}
			if (PersonaConfig.MinorAgeIn(after) is string young)
			{
				Say(name + "'s new wording says \u201C" + young + "\u201D, so it wasn't saved. Companions are always adults.", bad: true);
				return;
			}
			config.PersonalitySheet = after;
			config.Save(path);
			host.Forget(personaId);
			growths.Add(personaId, new GrowthChange
			{
				At = DateTimeOffset.Now,
				Before = before,
				After = after,
				Summary = suggestion?.Summary ?? "",
				Why = "You asked to balance " + Genders.Possessive(gender) + " personality.",
				Seen = true,
				YourChange = after == MainWindow.Normalize(suggestion?.After ?? "") ? "" : "edited"
			});
			use.IsEnabled = false;
			before = after;
			Say(W("Done. " + name + " is like this from the next message. To undo it, use How " + name + " has changed in {p} card's … menu."), bad: false);
		}
		catch (Exception ex) when (ex is PersonaConfigException || ex is IOException || ex is UnauthorizedAccessException)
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
