using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using AquilaLocal.Companion;

namespace AquilaLocal;

/// <summary>Your usual day, one part per line ("22:00-06:00 asleep"), so your status follows it by itself.</summary>
public sealed class YourDayWindow : AquilaWindow
{
	private readonly TextBox box;

	private readonly TextBlock status;

	public List<YourBlock> Blocks { get; private set; } = new List<YourBlock>();

	public YourDayWindow(string current)
	{
		base.Title = "Aquila · My usual day";
		base.Width = 560;
		base.Height = 520;
		base.WindowStartupLocation = WindowStartupLocation.CenterOwner;
		CloseOnEscape = true;
		box = new TextBox
		{
			Text = current.Length > 0 ? current : "22:00-06:00 asleep\n06:00-07:00 at home\n07:00-16:00 at work\n16:00-22:00 at home and free",
			AcceptsReturn = true,
			TextWrapping = TextWrapping.NoWrap,
			MinHeight = 200,
			VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
			FontFamily = new System.Windows.Media.FontFamily("Consolas")
		};
		status = new TextBlock { TextWrapping = TextWrapping.Wrap, Foreground = Ui.Brush("Danger") };
		StackPanel body = new StackPanel();
		body.Children.Add(Ui.Field("One part of your day per line: start-end what you're doing", box, "Times in 24 hours. A part can cross midnight (22:00-06:00). Gaps are fine: nothing is said about those hours."));
		Button save = Ui.Button("Save", "Btn.Primary", delegate { Save(); });
		save.IsDefault = true;
		Button cancel = Ui.Button("Cancel", "Btn.Secondary", delegate { DialogResult = false; });
		base.Content = Ui.DialogScaffold("My usual day", "Your companions use this to know where you are when you're not chatting: asleep, at work, free. You can still set a different status by hand any time.", body, status, cancel, save);
	}

	private void Save()
	{
		(List<YourBlock> blocks, List<string> bad) = YourDay.Parse(box.Text);
		if (bad.Count > 0)
		{
			status.Text = "These lines couldn't be read (write them like 07:00-16:00 at work): " + string.Join(" · ", bad);
			return;
		}
		Blocks = blocks;
		DialogResult = true;
	}

	/// <summary>Asks for a few words; null when cancelled.</summary>
	public static string? Ask(Window owner, string title, string message, string start)
	{
		TextBox box = new TextBox { Text = start, MaxLength = 80 };
		AquilaWindow w = new AquilaWindow { Title = "Aquila · " + title, Width = 480, SizeToContent = SizeToContent.Height, Owner = owner, WindowStartupLocation = WindowStartupLocation.CenterOwner, CloseOnEscape = true };
		string? result = null;
		Button ok = Ui.Button("OK", "Btn.Primary", delegate { result = box.Text; w.DialogResult = true; });
		ok.IsDefault = true;
		Button cancel = Ui.Button("Cancel", "Btn.Secondary", delegate { w.DialogResult = false; });
		w.Content = Ui.DialogScaffold(title, message, box, null, cancel, ok);
		w.Loaded += delegate { box.Focus(); };
		return w.ShowDialog() == true ? result : null;
	}
}
