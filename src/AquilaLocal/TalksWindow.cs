using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using AquilaLocal.Companion;
using AquilaLocal.Companion.Group;
using Microsoft.Win32;

namespace AquilaLocal;

/// <summary>
/// What the companions said to each other while you were away, one day at a time (only the talks one companion
/// was in, when opened from her card), with the photos they took. Saves a day, or every day, as a PDF.
/// </summary>
public sealed class TalksWindow : AquilaWindow
{
	private readonly MeetupLog log;

	private readonly MeetupBook book;

	private readonly string personaId;

	private readonly string name;

	private readonly ListBox days = new ListBox { MinWidth = 190 };

	private readonly StackPanel lines = new StackPanel { Margin = new Thickness(18, 0, 0, 0) };

	private readonly ScrollViewer scroll = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto };

	private readonly TextBlock status = new TextBlock { TextWrapping = TextWrapping.Wrap };

	public TalksWindow(MeetupLog log, MeetupBook book, string personaId, string name)
	{
		this.log = log;
		this.book = book;
		this.personaId = personaId;
		this.name = name;
		base.Title = "Aquila · " + (name.Length > 0 ? name + "'s talks with others" : "Companions' talks");
		base.Width = 980;
		base.Height = 820;
		base.MinWidth = 640;
		base.MinHeight = 420;
		base.WindowStartupLocation = WindowStartupLocation.CenterOwner;
		CloseOnEscape = true;
		Grid body = new Grid();
		body.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
		body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
		body.Children.Add(days);
		scroll.Content = lines;
		Grid.SetColumn(scroll, 1);
		body.Children.Add(scroll);
		days.SelectionChanged += delegate { ShowDay(); };
		Button saveDay = Ui.Button("Save this day as PDF…", "Btn.Secondary", async delegate { await SaveAsync(all: false); });
		Button saveAll = Ui.Button("Save every day as PDF…", "Btn.Secondary", async delegate { await SaveAsync(all: true); });
		Button close = Ui.Button("Close", "Btn.Primary", delegate { Close(); });
		base.Content = Ui.DialogScaffold(name.Length > 0 ? name + "'s talks with others" : "Companions' talks", "Calls, texts and meetups while you were away, by day. Their pictures are in My Media too.", body, status, saveDay, saveAll, close);
		foreach (string day in Days())
		{
			days.Items.Add(new ListBoxItem { Content = DateTime.ParseExact(day, "yyyy-MM-dd", CultureInfo.InvariantCulture).ToString("ddd, MMM d, yyyy", CultureInfo.InvariantCulture), Tag = day });
		}
		if (days.Items.Count > 0)
		{
			days.SelectedIndex = 0;
		}
		else
		{
			lines.Children.Add(Ui.Text("No talks yet. Companions who know each other get in touch while you're away, by day, when Living mode is on.", "Type.Body"));
			saveDay.IsEnabled = false;
			saveAll.IsEnabled = false;
		}
	}

	private bool Mine(MeetupLine l)
	{
		if (personaId.Length == 0)
		{
			return true;
		}
		Meetup? m = book.All.FirstOrDefault((Meetup x) => x.Id == l.MeetupId);
		return m != null && m.Has(personaId);
	}

	private List<string> Days() => log.Days().Where((string d) => log.Read(d).Any(Mine)).ToList();

	private List<MeetupLine> LinesOf(string day) => log.Read(day).Where(Mine).OrderBy((MeetupLine l) => l.At).ToList();

	private void ShowDay()
	{
		lines.Children.Clear();
		if ((days.SelectedItem as ListBoxItem)?.Tag is not string day)
		{
			return;
		}
		string meetup = "";
		foreach (MeetupLine l in LinesOf(day))
		{
			if (l.MeetupId != meetup)
			{
				meetup = l.MeetupId;
				Meetup? m = book.All.FirstOrDefault((Meetup x) => x.Id == meetup);
				TextBlock head = Ui.Text((m != null ? m.AName + " and " + m.BName : "A talk") + " · " + l.At.ToLocalTime().ToString("h:mm tt", CultureInfo.InvariantCulture), "Type.Subtitle");
				head.Margin = new Thickness(0, lines.Children.Count == 0 ? 0 : 22, 0, 6);
				lines.Children.Add(head);
			}
			if (l.Kind == "said")
			{
				TextBlock who = Ui.Text(l.SpeakerName + "  " + l.At.ToLocalTime().ToString("h:mm tt", CultureInfo.InvariantCulture), "Type.BodyStrong");
				who.Margin = new Thickness(0, 10, 0, 2);
				lines.Children.Add(who);
				TextBlock said = Ui.Text(ThoughtMarkup.Plain(l.Text), "Type.Body");
				said.TextWrapping = TextWrapping.Wrap;
				lines.Children.Add(said);
			}
			else
			{
				TextBlock note = Ui.Text(l.Text, "Type.Small");
				note.FontStyle = FontStyles.Italic;
				note.TextWrapping = TextWrapping.Wrap;
				note.Margin = new Thickness(0, 8, 0, 4);
				lines.Children.Add(note);
			}
			if (l.Picture.Length > 0 && File.Exists(l.Picture))
			{
				try
				{
					BitmapImage image = new BitmapImage();
					image.BeginInit();
					image.CacheOption = BitmapCacheOption.OnLoad;
					image.DecodePixelWidth = 640;
					image.UriSource = new Uri(l.Picture);
					image.EndInit();
					image.Freeze();
					lines.Children.Add(new Image { Source = image, MaxWidth = 520, HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 4, 0, 8) });
				}
				catch (Exception ex) when (ex is IOException || ex is NotSupportedException || ex is UriFormatException)
				{
				}
			}
		}
		scroll.ScrollToTop();
	}

	private async Task SaveAsync(bool all)
	{
		List<string> chosen = all ? Days().OrderBy((string d) => d, StringComparer.Ordinal).ToList() : ((days.SelectedItem as ListBoxItem)?.Tag is string d ? new List<string> { d } : new List<string>());
		if (chosen.Count == 0)
		{
			return;
		}
		string who = name.Length > 0 ? name + "'s talks" : "Companions' talks";
		SaveFileDialog dialog = new SaveFileDialog
		{
			Title = "Save " + who + " as a PDF",
			Filter = "PDF|*.pdf",
			FileName = who + " " + (chosen.Count == 1 ? chosen[0] : chosen[0] + " to " + chosen[^1]) + ".pdf"
		};
		if (dialog.ShowDialog(this) != true)
		{
			return;
		}
		string pdf = dialog.FileName;
		status.Text = "Saving the PDF…";
		try
		{
			DreamJournalPdf.UseFonts(DreamJournalWindow.LoadFont);
			List<(string Day, List<MeetupLine> Lines)> content = chosen.Select((string day) => (day, LinesOf(day))).ToList();
			string subtitle = (chosen.Count == 1 ? "" : chosen.Count + " days · ") + content.Sum(((string Day, List<MeetupLine> Lines) c) => c.Lines.Count((MeetupLine l) => l.Kind == "said")) + " lines";
			await Task.Run(delegate
			{
				string work = Path.Combine(Path.GetTempPath(), "aquila-talks-" + Guid.NewGuid().ToString("N"));
				Directory.CreateDirectory(work);
				try
				{
					int n = 0;
					List<(string Day, IReadOnlyList<DreamJournalPdf.TalkItem> Items)> days = new List<(string, IReadOnlyList<DreamJournalPdf.TalkItem>)>();
					foreach ((string day, List<MeetupLine> dayLines) in content)
					{
						List<DreamJournalPdf.TalkItem> items = new List<DreamJournalPdf.TalkItem>();
						foreach (MeetupLine l in dayLines)
						{
							string? picture = null;
							if (l.Picture.Length > 0 && File.Exists(l.Picture))
							{
								try
								{
									picture = DreamJournalWindow.AsJpeg(l.Picture, Path.Combine(work, n++ + ".jpg"));
								}
								catch (Exception ex) when (ex is IOException || ex is NotSupportedException || ex is UnauthorizedAccessException)
								{
								}
							}
							items.Add(new DreamJournalPdf.TalkItem(l, picture));
						}
						days.Add((day, items));
					}
					DreamJournalPdf.WriteTalks(pdf, who, subtitle, days);
				}
				finally
				{
					try
					{
						Directory.Delete(work, recursive: true);
					}
					catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
					{
					}
				}
			});
			status.Text = "Saved " + Path.GetFileName(pdf) + ".";
		}
		catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is InvalidOperationException)
		{
			status.Text = "Couldn't save the PDF: " + ex.Message;
		}
	}
}
