using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Windows;
using Http = Microsoft.AspNetCore.Http;
using WebApp = Microsoft.AspNetCore.Builder.WebApplication;
using Microsoft.AspNetCore.Builder;

namespace AquilaLocal;

/// <summary>The chat model from your phone: see which one is chosen and loaded, pick another, load or unload it.</summary>
public partial class MainWindow
{
	private void MapPhoneModels(WebApp app)
	{
		app.MapGet("/api/models", () => OnUi(() => Ok(PhoneModels())));
		app.MapPost("/api/models/select", async (Http.HttpContext ctx) =>
		{
			JsonElement body = await Body(ctx);
			string path = Str(body, "path");
			return await OnUiAsync(async delegate
			{
				if (busy)
				{
					return Problem("Wait until the current reply or load finishes.", 409);
				}
				InstalledModel? m = PhoneModelList().FirstOrDefault((InstalledModel x) => x.Path.Equals(path, StringComparison.OrdinalIgnoreCase));
				if (m == null)
				{
					return Problem("That model isn't in Aquila's models folder.", 404);
				}
				if (!m.Path.Equals(settings.ModelPath, StringComparison.OrdinalIgnoreCase))
				{
					if (!ReadSettings())
					{
						return Problem("The laptop's settings need fixing first (open All settings there).");
					}
					await SelectModelAsync(m.Path);
				}
				return Ok(PhoneModels());
			});
		});
		app.MapPost("/api/models/load", () => OnUi(delegate
		{
			if (busy)
			{
				return Problem("Wait until the current reply or load finishes.", 409);
			}
			if (string.IsNullOrEmpty(settings.ModelPath))
			{
				return Problem("Choose a model first.");
			}
			if (!engine.Ready)
			{
				// The same as pressing Load on the laptop; the phone asks again to see when it's ready.
				Load_Click(this, new RoutedEventArgs());
			}
			return Ok(PhoneModels());
		}));
		app.MapPost("/api/models/unload", () => OnUi(delegate
		{
			if (busy)
			{
				return Problem("Wait until the current reply or load finishes.", 409);
			}
			Unload_Click(this, new RoutedEventArgs());
			return Ok(PhoneModels());
		}));
	}

	private List<InstalledModel> PhoneModelList()
	{
		UpdateModelChoices();
		return (InstalledModelsCombo.ItemsSource as IEnumerable<InstalledModel>)?.ToList() ?? new List<InstalledModel>();
	}

	private object PhoneModels()
	{
		List<object> models = new List<object>();
		foreach (InstalledModel m in PhoneModelList())
		{
			long size = 0;
			try
			{
				size = new FileInfo(m.Path).Length;
			}
			catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is ArgumentException || ex is NotSupportedException)
			{
			}
			models.Add(new { path = m.Path, name = m.Name, gb = Math.Round(size / 1073741824.0, 1), current = m.Path.Equals(settings.ModelPath, StringComparison.OrdinalIgnoreCase) });
		}
		return new
		{
			current = string.IsNullOrEmpty(settings.ModelPath) ? "" : Path.GetFileNameWithoutExtension(settings.ModelPath),
			loaded = engine.Ready,
			busy,
			status = StatusText.Text,
			context = settings.Context,
			models
		};
	}
}
