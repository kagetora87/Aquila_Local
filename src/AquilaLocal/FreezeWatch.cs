using System;
using System.Collections.Concurrent;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Threading;
using System.Windows.Threading;

namespace AquilaLocal;

/// <summary>
/// Notices when Aquila's window stops responding and writes down what it was doing to Data\logs\freeze.log,
/// so a freeze can be traced instead of guessed. It only watches; it never changes what the app does.
/// </summary>
internal static class FreezeWatch
{
	private const int BeatMs = 2000;

	private const int FrozenAfterMs = 10000;

	private static Dispatcher? ui;

	private static DispatcherOperation? running;

	private static long runningSince;

	private static long lastBeat = Environment.TickCount64;

	private static readonly ConcurrentQueue<string> crumbs = new ConcurrentQueue<string>();

	/// <summary>Leaves a note of something the app is about to do (shown in the log if it then freezes).</summary>
	public static void Note(string what)
	{
		crumbs.Enqueue(DateTime.Now.ToString("HH:mm:ss", CultureInfo.InvariantCulture) + "  " + what);
		while (crumbs.Count > 30 && crumbs.TryDequeue(out _))
		{
		}
	}

	public static void Start(Dispatcher dispatcher)
	{
		if (ui != null)
		{
			return;
		}
		ui = dispatcher;
		dispatcher.Hooks.OperationStarted += delegate(object? _, DispatcherHookEventArgs e)
		{
			running = e.Operation;
			Volatile.Write(ref runningSince, Environment.TickCount64);
		};
		dispatcher.Hooks.OperationCompleted += delegate(object? _, DispatcherHookEventArgs e)
		{
			if (running == e.Operation)
			{
				running = null;
			}
		};
		dispatcher.Hooks.OperationAborted += delegate(object? _, DispatcherHookEventArgs e)
		{
			if (running == e.Operation)
			{
				running = null;
			}
		};
		new Thread(Watch) { IsBackground = true, Name = "Aquila freeze watch" }.Start();
	}

	private static void Watch()
	{
		long reportedAt = 0;
		while (true)
		{
			Thread.Sleep(BeatMs);
			Dispatcher? d = ui;
			if (d == null || d.HasShutdownStarted)
			{
				return;
			}
			try
			{
				d.BeginInvoke(DispatcherPriority.Send, (Action)delegate { Volatile.Write(ref lastBeat, Environment.TickCount64); });
			}
			catch (InvalidOperationException)
			{
				return;
			}
			long now = Environment.TickCount64;
			long quiet = now - Volatile.Read(ref lastBeat);
			if (quiet > FrozenAfterMs && reportedAt == 0)
			{
				reportedAt = now;
				Write(Report(quiet));
			}
			else if (quiet <= BeatMs * 2 && reportedAt != 0)
			{
				Write(Stamp() + "  The window answered again after about " + Math.Round((now - reportedAt + FrozenAfterMs) / 1000.0) + " seconds." + Environment.NewLine + Environment.NewLine);
				reportedAt = 0;
			}
		}
	}

	private static string Stamp() => DateTimeOffset.Now.ToString("yyyy-MM-dd HH:mm:ss zzz", CultureInfo.InvariantCulture);

	private static string Report(long quietMs)
	{
		StringBuilder b = new StringBuilder();
		b.AppendLine(Stamp() + "  The window stopped responding (" + Math.Round(quietMs / 1000.0) + " s so far).");
		DispatcherOperation? op = running;
		if (op != null)
		{
			b.AppendLine("Busy with: " + Describe(op) + " (for " + Math.Round((Environment.TickCount64 - Volatile.Read(ref runningSince)) / 1000.0) + " s)");
		}
		else
		{
			b.AppendLine("Busy with: none of Aquila's own steps (Windows drawing the window, a video, or a system call).");
		}
		b.AppendLine("Recent steps:");
		foreach (string c in crumbs.ToArray())
		{
			b.AppendLine("  " + c);
		}
		b.AppendLine();
		return b.ToString();
	}

	/// <summary>Names the step the window is stuck in, as best it can be read (method and, for awaited work, the async method).</summary>
	private static string Describe(DispatcherOperation op)
	{
		try
		{
			FieldInfo[] fields = typeof(DispatcherOperation).GetFields(BindingFlags.Instance | BindingFlags.NonPublic);
			Delegate? method = fields.Where((FieldInfo f) => typeof(Delegate).IsAssignableFrom(f.FieldType)).Select((FieldInfo f) => f.GetValue(op) as Delegate).FirstOrDefault((Delegate? m) => m != null);
			object? args = fields.FirstOrDefault((FieldInfo f) => f.Name == "_args")?.GetValue(op);
			string text = Name(method);
			if (args != null)
			{
				text += " ← " + (args is Delegate a ? Name(a) : Short(args.GetType().ToString()));
			}
			return text;
		}
		catch (Exception ex) when (ex is FieldAccessException || ex is ArgumentException || ex is TargetException || ex is InvalidOperationException)
		{
			return op.ToString() ?? "unknown";
		}
	}

	private static string Name(Delegate? d)
	{
		if (d == null)
		{
			return "unknown";
		}
		string type = d.Method.DeclaringType?.FullName ?? "";
		string target = d.Target != null ? d.Target.GetType().FullName ?? "" : "";
		return Short(type + "." + d.Method.Name + (target.Length > 0 && target != type ? " [" + target + "]" : ""));
	}

	private static string Short(string s) => s.Length > 400 ? s[..400] + "…" : s;

	private static void Write(string text)
	{
		try
		{
			string folder = Path.Combine(AppContext.BaseDirectory, "Data", "logs");
			Directory.CreateDirectory(folder);
			string path = Path.Combine(folder, "freeze.log");
			if (File.Exists(path) && new FileInfo(path).Length > 1_000_000)
			{
				File.Delete(path);
			}
			File.AppendAllText(path, text);
		}
		catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
		{
		}
	}
}
