using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using QRCoder;

namespace AquilaLocal;

/// <summary>
/// Settings › Your phone: switch the phone link on, pair the Aquila app on your phone by scanning a code, and see
/// whether it can reach this laptop from away (Tailscale).
/// </summary>
public sealed class PhoneWindow : AquilaWindow
{
	private readonly MainWindow main;

	private readonly PhoneLink link;

	private readonly PhoneLinkOptions options;

	private readonly TextBlock state = new TextBlock { TextWrapping = TextWrapping.Wrap };

	private readonly StackPanel pairPanel = new StackPanel();

	private readonly TextBlock status = new TextBlock { TextWrapping = TextWrapping.Wrap };

	private readonly DispatcherTimer timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(5) };

	private readonly CheckBox enabled;

	private string shownCode = "";

	public PhoneWindow(MainWindow main, PhoneLink link, PhoneLinkOptions options)
	{
		this.main = main;
		this.link = link;
		this.options = options;
		base.Title = "Aquila · Your phone";
		base.Width = 680.0;
		base.Height = 820.0;
		base.WindowStartupLocation = WindowStartupLocation.CenterOwner;

		StackPanel body = new StackPanel();
		body.Children.Add(Ui.Section("Phone link", 0.0));
		enabled = new CheckBox { Content = "Let the Aquila app on my phone connect to this laptop", IsChecked = options.Enabled };
		body.Children.Add(enabled);
		state.Margin = new Thickness(26.0, 6.0, 0.0, 0.0);
		state.Style = Ui.Style("Type.Small");
		body.Children.Add(state);
		enabled.Click += async delegate
		{
			bool on = enabled.IsChecked == true;
			enabled.IsEnabled = false;
			if (on && !options.FirewallAllowed)
			{
				Say("Windows will ask whether Aquila may accept your phone's connections. Press Yes.");
				options.FirewallAllowed = await AllowThroughFirewallAsync(options.Port);
				main.SavePhoneSettings();
			}
			string problem = await main.SetPhoneEnabledAsync(on);
			enabled.IsEnabled = true;
			Say(problem, bad: problem.Length > 0);
			Refresh();
		};

		CheckBox thoughts = new CheckBox { Content = "Show companions' private thoughts on the phone (the blue lines)", IsChecked = options.ShowThoughts, Margin = new Thickness(0.0, 12.0, 0.0, 0.0) };
		thoughts.Click += delegate
		{
			options.ShowThoughts = thoughts.IsChecked == true;
			main.SavePhoneSettings();
		};
		body.Children.Add(thoughts);

		body.Children.Add(Ui.Section("Pair your phone"));
		body.Children.Add(pairPanel);

		body.Children.Add(Ui.Section("If your phone can't connect"));
		TextBlock help = Ui.Text(
			"At home, the phone and this laptop must be on the same Wi-Fi. Away from home, both need Tailscale switched on. " +
			"If it still can't connect, press the button below once: it asks Windows to let your phone through the firewall.",
			"Type.Small");
		help.Margin = new Thickness(4.0, 0.0, 4.0, 10.0);
		body.Children.Add(help);
		Button firewall = Ui.Button("Let my phone through the Windows firewall", "Btn.Secondary");
		firewall.HorizontalAlignment = HorizontalAlignment.Left;
		firewall.Click += async delegate
		{
			firewall.IsEnabled = false;
			options.FirewallAllowed = await AllowThroughFirewallAsync(options.Port);
			main.SavePhoneSettings();
			firewall.IsEnabled = true;
			Say(options.FirewallAllowed ? "Done: Windows lets your phone in now." : "Windows didn't make the change (the question was closed or said no).", bad: !options.FirewallAllowed);
		};
		body.Children.Add(firewall);

		body.Children.Add(Ui.Section("A new code"));
		TextBlock newWhy = Ui.Text("If you've lost your phone or got a new one, make a new code. The old phone can't get in any more until it scans the new one.", "Type.Small");
		newWhy.Margin = new Thickness(4.0, 0.0, 4.0, 10.0);
		body.Children.Add(newWhy);
		Button fresh = Ui.Button("Make a new pairing code", "Btn.Secondary");
		fresh.HorizontalAlignment = HorizontalAlignment.Left;
		fresh.Click += delegate
		{
			if (MessageBox.Show(this, "Make a new code? The phone that's paired now will have to scan it again.", "Aquila", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes)
			{
				return;
			}
			try
			{
				link.Prepare();
				link.NewPairing();
				shownCode = "";
				Say("New code made. Scan it with your phone.");
			}
			catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is System.Security.Cryptography.CryptographicException)
			{
				Say("A new code couldn't be made: " + ex.Message, bad: true);
			}
			Refresh();
		};
		body.Children.Add(fresh);

		Button done = Ui.Button("Done", "Btn.Primary", delegate { Close(); });
		base.Content = Ui.DialogScaffold("Your phone", "Chat with Aquila and your companions from your phone, and see their days, dreams, albums and the Playground. The laptop stays the brain, so it has to be on.", body, status, done);
		timer.Tick += delegate { Refresh(); };
		timer.Start();
		base.Closed += delegate { timer.Stop(); };
		main.PhoneChanged += Refresh;
		base.Closed += delegate { main.PhoneChanged -= Refresh; };
		Refresh();
	}

	private void Say(string text, bool bad = false)
	{
		status.Text = text;
		status.Foreground = Ui.Brush(bad ? "Danger" : "Text.Secondary");
	}

	private void Refresh()
	{
		bool on = options.Enabled;
		List<PhoneAddress> addresses = PhoneLink.Addresses();
		bool tailscale = addresses.Any((PhoneAddress a) => a.Kind == "Tailscale");
		if (!on)
		{
			state.Text = "Off. Tick the box to let your phone in.";
		}
		else if (!link.Running)
		{
			state.Text = main.PhoneProblem.Length > 0 ? "It couldn't start: " + main.PhoneProblem : "Starting…";
		}
		else if (link.LastSeen is DateTimeOffset seen)
		{
			string from = link.LastFrom.StartsWith("100.", StringComparison.Ordinal) ? " (through Tailscale)" : link.LastFrom.Length > 0 ? " (on your Wi-Fi)" : "";
			state.Text = "On. Your phone last checked in " + Ago(seen) + from + ".";
		}
		else
		{
			state.Text = "On, waiting for your phone.";
		}

		if (!on || !link.Running)
		{
			if (pairPanel.Tag as string != "off")
			{
				pairPanel.Children.Clear();
				pairPanel.Tag = "off";
				shownCode = "";
				TextBlock off = Ui.Text("Switch the phone link on first. Then a code appears here for your phone to scan.", "Type.Small");
				off.Margin = new Thickness(4.0, 0.0, 4.0, 0.0);
				pairPanel.Children.Add(off);
			}
			return;
		}
		string code = link.PairingCode();
		if (code == shownCode)
		{
			return;
		}
		shownCode = code;
		pairPanel.Tag = "on";
		pairPanel.Children.Clear();
		TextBlock steps = Ui.Text(
			"1. Install the Aquila app on your phone (the setup guide has the link).\n" +
			"2. Open it and tap Scan the code.\n" +
			"3. Point the phone at this code.",
			"Type.Body");
		steps.Margin = new Thickness(4.0, 0.0, 4.0, 12.0);
		pairPanel.Children.Add(steps);
		ImageSource? qr = QrImage(code);
		if (qr != null)
		{
			pairPanel.Children.Add(new Border
			{
				Background = Brushes.White,
				CornerRadius = new CornerRadius(12.0),
				Padding = new Thickness(14.0),
				HorizontalAlignment = HorizontalAlignment.Left,
				Child = new Image { Source = qr, Width = 300, Height = 300, SnapsToDevicePixels = true }
			});
		}
		Button copy = Ui.Button("Copy the code (if the phone can't scan)", "Btn.Secondary", delegate
		{
			try
			{
				Clipboard.SetText(code);
				Say("Copied. Send it to your phone (for example in a message to yourself) and paste it in the app under Type the code instead. Keep it private: it's the key to Aquila.");
			}
			catch (System.Runtime.InteropServices.COMException ex)
			{
				Say("It couldn't be copied: " + ex.Message, bad: true);
			}
		});
		copy.HorizontalAlignment = HorizontalAlignment.Left;
		copy.Margin = new Thickness(0.0, 10.0, 0.0, 0.0);
		pairPanel.Children.Add(copy);
		TextBlock where = Ui.Text("Your phone will look for this laptop at:\n" + (addresses.Count == 0
			? "  (no network found: is the Wi-Fi on?)"
			: string.Join("\n", addresses.Select((PhoneAddress a) => "  " + a.Kind + ": " + a.Host + ":" + link.Port.ToString(CultureInfo.InvariantCulture)))), "Type.Small");
		where.Margin = new Thickness(4.0, 12.0, 4.0, 0.0);
		pairPanel.Children.Add(where);
		if (!tailscale)
		{
			TextBlock away = Ui.Text(
				"Away from home: Tailscale isn't on this laptop yet. Install it here and on your phone (it's free), sign in to both with the same account, and leave it switched on. " +
				"Then open this window again and scan the new code, so your phone also knows the Tailscale address.",
				"Type.Small");
			away.Margin = new Thickness(4.0, 12.0, 4.0, 6.0);
			away.Foreground = Ui.Brush("Warning");
			pairPanel.Children.Add(away);
			Button get = Ui.Button("Get Tailscale for this laptop", "Btn.Secondary", delegate
			{
				try
				{
					Process.Start(new ProcessStartInfo("https://tailscale.com/download/windows") { UseShellExecute = true });
				}
				catch (Exception ex) when (ex is System.ComponentModel.Win32Exception || ex is InvalidOperationException)
				{
					Say("The page couldn't be opened: " + ex.Message, bad: true);
				}
			});
			get.HorizontalAlignment = HorizontalAlignment.Left;
			pairPanel.Children.Add(get);
		}
		else
		{
			TextBlock away = Ui.Text("Away from home works too: Tailscale is on.", "Type.Small");
			away.Margin = new Thickness(4.0, 8.0, 4.0, 0.0);
			away.Foreground = Ui.Brush("On");
			pairPanel.Children.Add(away);
		}
	}

	private static string Ago(DateTimeOffset at)
	{
		TimeSpan ago = DateTimeOffset.Now - at;
		if (ago < TimeSpan.FromMinutes(1))
		{
			return "just now";
		}
		if (ago < TimeSpan.FromHours(1))
		{
			int m = (int)ago.TotalMinutes;
			return m + (m == 1 ? " minute ago" : " minutes ago");
		}
		return "at " + at.ToLocalTime().ToString("h:mm tt", CultureInfo.InvariantCulture);
	}

	private static ImageSource? QrImage(string text)
	{
		try
		{
			using QRCodeGenerator generator = new QRCodeGenerator();
			using QRCodeData data = generator.CreateQrCode(text, QRCodeGenerator.ECCLevel.M);
			byte[] png = new PngByteQRCode(data).GetGraphic(10);
			BitmapImage image = new BitmapImage();
			using MemoryStream ms = new MemoryStream(png);
			image.BeginInit();
			image.CacheOption = BitmapCacheOption.OnLoad;
			image.StreamSource = ms;
			image.EndInit();
			image.Freeze();
			return image;
		}
		catch (Exception ex) when (ex is ArgumentException || ex is InvalidOperationException || ex is NotSupportedException || ex is IOException)
		{
			return null;
		}
	}

	/// <summary>Asks Windows (one Yes) to let the phone's connections in: Aquila's own rules are replaced by one that allows them.</summary>
	internal static async Task<bool> AllowThroughFirewallAsync(int port)
	{
		string? exe = Environment.ProcessPath;
		if (string.IsNullOrEmpty(exe))
		{
			return false;
		}
		string args = "/c netsh advfirewall firewall delete rule name=all program=\"" + exe + "\" dir=in"
			+ " & netsh advfirewall firewall delete rule name=\"Aquila phone link\""
			+ " & netsh advfirewall firewall add rule name=\"Aquila phone link\" dir=in action=allow program=\"" + exe + "\" protocol=TCP localport=" + port.ToString(CultureInfo.InvariantCulture) + " profile=any enable=yes";
		try
		{
			using Process? p = Process.Start(new ProcessStartInfo("cmd.exe", args)
			{
				UseShellExecute = true,
				Verb = "runas",
				WindowStyle = ProcessWindowStyle.Hidden
			});
			if (p == null)
			{
				return false;
			}
			await p.WaitForExitAsync();
			return p.ExitCode == 0;
		}
		catch (Exception ex) when (ex is System.ComponentModel.Win32Exception || ex is InvalidOperationException)
		{
			return false;
		}
	}
}
