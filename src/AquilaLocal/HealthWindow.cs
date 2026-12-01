using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using AquilaLocal.Companion;

namespace AquilaLocal;

/// <summary>"How everything's running": one plain line per part of Aquila, a tick or a warning, and what to do when something's off.</summary>
public sealed class HealthWindow : AquilaWindow
{
	private readonly StackPanel body = new StackPanel();

	private readonly Func<List<HealthLine>> check;

	public HealthWindow(Func<List<HealthLine>> check)
	{
		this.check = check;
		base.Title = "Aquila · How everything's running";
		base.Width = 720;
		base.Height = 720;
		base.MinWidth = 480;
		base.MinHeight = 360;
		base.WindowStartupLocation = WindowStartupLocation.CenterOwner;
		CloseOnEscape = true;
		Button again = Ui.Button("Check again", "Btn.Secondary", delegate { Build(); });
		Button close = Ui.Button("Close", "Btn.Primary", delegate { Close(); });
		base.Content = Ui.DialogScaffold("How everything's running", "A quick look at reply speed, the graphics card, your other PCs, disk space and each companion's memory. It only looks; nothing is changed.", body, null, again, close);
		Build();
	}

	private void Build()
	{
		body.Children.Clear();
		List<HealthLine> lines;
		try
		{
			lines = check();
		}
		catch (Exception ex) when (ex is System.IO.IOException || ex is UnauthorizedAccessException || ex is InvalidOperationException || ex is PersonaConfigException)
		{
			body.Children.Add(Ui.Text("Couldn't check just now: " + ex.Message, "Type.Body"));
			return;
		}
		int problems = 0;
		foreach (HealthLine line in lines)
		{
			if (!line.Ok)
			{
				problems++;
			}
		}
		body.Children.Add(new TextBlock
		{
			Text = problems == 0 ? "Everything looks fine." : (problems == 1 ? "One thing needs a look." : problems + " things need a look."),
			FontSize = 16,
			FontWeight = FontWeights.SemiBold,
			Foreground = Ui.Brush(problems == 0 ? "Text.Primary" : "Danger"),
			Margin = new Thickness(0, 0, 0, 14)
		});
		foreach (HealthLine line in lines)
		{
			Grid row = new Grid { Margin = new Thickness(0, 0, 0, 12) };
			row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(28) });
			row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
			TextBlock mark = new TextBlock
			{
				Text = line.Ok ? "" : "",
				FontFamily = new FontFamily("Segoe MDL2 Assets"),
				FontSize = 15,
				Foreground = Ui.Brush(line.Ok ? "Accent" : "Danger"),
				Margin = new Thickness(0, 2, 0, 0)
			};
			StackPanel text = new StackPanel();
			text.Children.Add(new TextBlock { Text = line.Area, FontWeight = FontWeights.SemiBold, Foreground = Ui.Brush("Text.Primary") });
			text.Children.Add(Ui.Text(line.Says, "Type.Body"));
			if (line.Advice.Length > 0)
			{
				text.Children.Add(Ui.Text(line.Advice, "Type.Small"));
			}
			Grid.SetColumn(text, 1);
			row.Children.Add(mark);
			row.Children.Add(text);
			body.Children.Add(row);
		}
	}
}
