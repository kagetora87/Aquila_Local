using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using AquilaLocal.Companion;
using AquilaLocal.Companion.Living;

namespace AquilaLocal;

public partial class MainWindow
{
	private void OpenHealth()
	{
		HealthWindow window = new HealthWindow(HealthLines)
		{
			Owner = this
		};
		window.ShowDialog();
	}

	private List<HealthLine> HealthLines()
	{
		List<HealthLine> lines = new List<HealthLine>();
		string model = string.IsNullOrEmpty(settings.ModelPath) ? "No model chosen" : Path.GetFileNameWithoutExtension(settings.ModelPath);
		lines.Add(new HealthLine("Model", !string.IsNullOrEmpty(settings.ModelPath), $"{model}, with room for {settings.Context:N0} tokens of conversation" + (engine.Ready ? ", loaded and ready." : "; it loads with your next message."), string.IsNullOrEmpty(settings.ModelPath) ? "Choose a model in All settings." : ""));
		lines.Add(HealthCheck.Speed(chats.SelectMany((ChatSession c) => c.Turns).Where((Turn t) => t.Metrics.Length > 0).OrderBy((Turn t) => t.RepliedAt ?? t.Created).Select((Turn t) => t.Metrics)));
		GpuSnapshot? gpu = gpuSnapshot;
		GpuAdapter? card = gpu?.Adapters.OrderByDescending((GpuAdapter a) => a.DedicatedBytes).FirstOrDefault();
		if (gpu != null && card != null && gpu.LocalUsage.TryGetValue(card.Key, out long used))
		{
			lines.Add(HealthCheck.Card(card.Name, used, card.DedicatedBytes));
		}
		lines.Add(HealthCheck.OtherPcs(helperSnapshot.Count, engine.PooledWith.Count, settings.Helpers.Pool));
		try
		{
			string? root = Path.GetPathRoot(Path.GetFullPath(companion.DataRoot));
			if (!string.IsNullOrEmpty(root))
			{
				lines.Add(HealthCheck.Disk(new DriveInfo(root).AvailableFreeSpace / 1073741824.0));
			}
		}
		catch (Exception ex) when (ex is IOException || ex is ArgumentException || ex is UnauthorizedAccessException)
		{
		}
		DateTimeOffset now = DateTimeOffset.Now;
		TidyStore tidies = Tidies;
		foreach (PersonaEntry p in companion.Registry.Load().Companions)
		{
			bool lives = settings.Living.Enabled && (settings.Living.PersonaIds.Count == 0 || settings.Living.PersonaIds.Contains(p.Id));
			CompanionHealth health;
			try
			{
				CompanionRuntime runtime = companion.Open(p.Id);
				health = new CompanionHealth(p.Name, runtime.Store.ActiveMemory().Count, runtime.Store.ExchangeCount(), tidies.LastTidied(p.Id), lives);
			}
			catch (Exception ex) when (ex is PersonaConfigException || ex is IOException || ex is UnauthorizedAccessException || ex is Microsoft.Data.Sqlite.SqliteException)
			{
				health = new CompanionHealth(p.Name, 0, 0, null, lives, ex.Message);
			}
			lines.Add(HealthCheck.Companion(health, now));
		}
		return lines;
	}
}
