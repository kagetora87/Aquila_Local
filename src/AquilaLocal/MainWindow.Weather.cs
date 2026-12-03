using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;
using AquilaLocal.Companion;
using AquilaLocal.Companion.Pictures;

namespace AquilaLocal;

/// <summary>
/// Under the place picture: the real weather where she is (Open-Meteo, updated through the hour) in a little card,
/// and today's date and time. She's told the same weather with each message.
/// </summary>
public partial class MainWindow
{
	private static readonly TimeSpan WeatherFreshFor = TimeSpan.FromMinutes(20);

	private static readonly TimeSpan WeatherToldFor = TimeSpan.FromMinutes(90);

	private HttpClient? weatherHttp;

	private readonly Dictionary<string, (double Lat, double Lon, string Name)?> weatherPlaces = new Dictionary<string, (double, double, string)?>(StringComparer.OrdinalIgnoreCase);

	private readonly Dictionary<string, WeatherNow> weatherNow = new Dictionary<string, WeatherNow>(StringComparer.OrdinalIgnoreCase);

	private readonly Dictionary<string, DateTimeOffset> weatherFailed = new Dictionary<string, DateTimeOffset>(StringComparer.OrdinalIgnoreCase);

	private readonly HashSet<string> weatherFetching = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

	private DispatcherTimer? clockTimer;

	private DateTime weatherLastCheck = DateTime.MinValue;

	private string weatherShownTown = "";

	private static bool Fahrenheit => !RegionInfo.CurrentRegion.IsMetric;

	/// <summary>The town for a place: the place's own (from the Places album), else where the companion lives.</summary>
	private string TownFor(PlaceAsk? here)
	{
		if (here == null || companion == null)
		{
			return "";
		}
		try
		{
			ChatSession? chat = here.FromChat && here.ChatId.Length > 0 ? chats.FirstOrDefault((ChatSession c) => c.Id == here.ChatId) : null;
			if (chat != null && chat.Town.Trim().Length > 0)
			{
				return chat.Town.Trim();
			}
			string city = PlacesAlbum.FindWording(here.Scope, here.Wording)?.City ?? "";
			if (city.Trim().Length > 0)
			{
				return city.Trim();
			}
			foreach (string id in new[] { here.PersonaId, here.Scope }.Distinct())
			{
				string c = companion.Registry.LoadConfig(id).City.Trim();
				if (c.Length > 0)
				{
					return c;
				}
			}
		}
		catch (Exception ex) when (ex is PersonaConfigException || ex is System.IO.IOException || ex is UnauthorizedAccessException)
		{
		}
		return "";
	}

	/// <summary>The weather in a town if it's been fetched lately; starts a fetch if it's getting old.</summary>
	private WeatherNow? WeatherFor(string town, TimeSpan maxAge)
	{
		if (town.Length == 0)
		{
			return null;
		}
		weatherNow.TryGetValue(town, out WeatherNow? w);
		if (w == null || DateTimeOffset.Now - w.FetchedAt > WeatherFreshFor)
		{
			_ = FetchWeatherAsync(town);
		}
		return w != null && DateTimeOffset.Now - w.FetchedAt <= maxAge ? w : null;
	}

	private async Task FetchWeatherAsync(string town)
	{
		if (weatherFetching.Contains(town) || (weatherFailed.TryGetValue(town, out DateTimeOffset failed) && DateTimeOffset.Now - failed < TimeSpan.FromMinutes(10)))
		{
			return;
		}
		weatherFetching.Add(town);
		try
		{
			weatherHttp ??= new HttpClient { Timeout = TimeSpan.FromSeconds(15) };
			if (!weatherHttp.DefaultRequestHeaders.UserAgent.Any())
			{
				weatherHttp.DefaultRequestHeaders.UserAgent.ParseAdd("AquilaLocal/2.1");
			}
			if (!weatherPlaces.TryGetValue(town, out (double Lat, double Lon, string Name)? spot))
			{
				// The town that fits the state too; failing that, a township of that name there (Warren, NJ is
				// Warren Township); only then the biggest town of that name.
				string found = await weatherHttp.GetStringAsync(OpenMeteo.GeocodeQuery(town));
				spot = OpenMeteo.ParseGeocode(found, town, strict: true);
				foreach (string alt in town.Contains(',') ? new[] { " Township", "Township of " } : Array.Empty<string>())
				{
					spot ??= OpenMeteo.ParseGeocode(await weatherHttp.GetStringAsync(OpenMeteo.GeocodeQuery(town, alt)), town, strict: true);
				}
				spot ??= OpenMeteo.ParseGeocode(found, town);
				weatherPlaces[town] = spot;
			}
			if (spot == null)
			{
				weatherFailed[town] = DateTimeOffset.Now;
				return;
			}
			(double lat, double lon, string name) = spot.Value;
			WeatherNow? w = OpenMeteo.ParseForecast(await weatherHttp.GetStringAsync(OpenMeteo.ForecastQuery(lat, lon, Fahrenheit)), name, Fahrenheit, DateTimeOffset.Now);
			if (w == null)
			{
				weatherFailed[town] = DateTimeOffset.Now;
				return;
			}
			weatherNow[town] = w;
			weatherFailed.Remove(town);
		}
		catch (Exception ex) when (ex is HttpRequestException || ex is TaskCanceledException || ex is InvalidOperationException || ex is UriFormatException)
		{
			weatherFailed[town] = DateTimeOffset.Now;
		}
		finally
		{
			weatherFetching.Remove(town);
		}
		if (town == weatherShownTown)
		{
			ShowWeatherAndClock();
		}
	}

	/// <summary>For her message: the real weather where she is (only if it's known; never waits for the internet).</summary>
	private string WeatherLineFor(ChatSession session)
	{
		try
		{
			string town = TownFor(CurrentPlaceFor(session, session.PersonaId));
			WeatherNow? w = WeatherFor(town, WeatherToldFor);
			return w != null ? w.Line(DateTimeOffset.Now, DateTimeOffset.Now.Offset) + "\n" : town.Length > 0 ? "[The town you're in: " + town + "]\n" : "";
		}
		catch (Exception ex) when (ex is PersonaConfigException || ex is System.IO.IOException || ex is InvalidOperationException)
		{
			return "";
		}
	}

	/// <summary>The weather card and the date and time, under the place picture.</summary>
	private void ShowWeatherAndClock()
	{
		if (featuresClosing || WeatherSlot == null)
		{
			return;
		}
		if (clockTimer == null)
		{
			clockTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(20) };
			clockTimer.Tick += delegate
			{
				UpdateClock();
				if (DateTime.UtcNow - weatherLastCheck > TimeSpan.FromMinutes(10))
				{
					ShowWeatherAndClock();
				}
			};
			clockTimer.Start();
		}
		weatherLastCheck = DateTime.UtcNow;
		UpdateClock();
		ShowTownChip();
		PlaceAsk? here = current != null && current.IsCompanion && current.PersonaId.Length > 0 ? CurrentPlaceFor(current) : null;
		string town = TownFor(here);
		weatherShownTown = town;
		if (here == null)
		{
			WeatherSlot.Content = null;
			return;
		}
		if (town.Length == 0)
		{
			TextBlock hint = Ui.Text("Add the town " + here.Name + " lives in (" + Genders.Possessive(GenderOf(here.PersonaId)) + " settings) to see the real weather there.", "Type.Caption");
			hint.TextWrapping = TextWrapping.Wrap;
			hint.TextAlignment = TextAlignment.Center;
			hint.Margin = new Thickness(8, 0, 8, 0);
			WeatherSlot.Content = hint;
			return;
		}
		WeatherNow? w = WeatherFor(town, TimeSpan.FromHours(3));
		WeatherSlot.Content = w != null ? WeatherCard(w) : WeatherWaiting(town);
	}

	/// <summary>The town chip under the location: which real town the story is in. Click to change it.</summary>
	private void ShowTownChip()
	{
		if (TownChip == null)
		{
			return;
		}
		if (current == null || !current.IsCompanion || current.PersonaId.Length == 0 || companion == null)
		{
			TownChip.Visibility = Visibility.Collapsed;
			return;
		}
		PlaceAsk? chatPlace = current.Location.Trim().Length > 0 ? new PlaceAsk(current.PersonaId, current.PersonaId, current.PersonaName, current.Location.Trim(), current.Id, FromChat: true) : new PlaceAsk(current.PersonaId, current.PersonaId, current.PersonaName, "", current.Id, FromChat: true);
		string town = TownFor(chatPlace);
		TownChipText.Text = town.Length > 0 ? town : "Which town?";
		TownChip.Visibility = Visibility.Visible;
	}

	private void Town_Click(object sender, RoutedEventArgs e)
	{
		if (current == null || !current.IsCompanion)
		{
			return;
		}
		ChatSession session = current;
		AquilaWindow dialog = new AquilaWindow { Title = "Aquila · Which town?", Width = 520, Height = 320, ResizeMode = ResizeMode.NoResize, WindowStartupLocation = WindowStartupLocation.CenterOwner, Owner = this, CloseOnEscape = true };
		TextBox town = new TextBox { Text = session.Town, MaxLength = 100 };
		Ui.SetPlaceholder(town, "For example: Portland, Oregon, USA");
		Button save = Ui.Button("Save", "Btn.Primary", delegate { dialog.DialogResult = true; });
		save.IsDefault = true;
		Button cancel = Ui.Button("Cancel", "Btn.Secondary", delegate { dialog.Close(); });
		dialog.Content = Ui.DialogScaffold("Which town is the story in?", "", Ui.Field("Town (city, state or region, country)", town, "Used for the real weather and local time, and " + session.PersonaName + " is told it. Leave empty to use the town " + session.PersonaName + " lives in (" + Genders.Possessive(GenderOf(session.PersonaId)) + " settings). " + session.PersonaName + " can also move the story to another town.", 0), null, cancel, save);
		if (dialog.ShowDialog() == true)
		{
			session.Town = town.Text.Trim();
			try
			{
				store.SaveChat(session);
			}
			catch (Exception ex) when (ex is System.IO.IOException || ex is UnauthorizedAccessException)
			{
				Notice("Couldn't save the town: " + ex.Message);
			}
			ShowLocation();
		}
	}

	private void UpdateClock()
	{
		if (ClockLine != null)
		{
			ClockLine.Text = DateTime.Now.ToString("dddd, MMMM d · h:mm tt", CultureInfo.CurrentCulture);
		}
	}

	private FrameworkElement WeatherWaiting(string town)
	{
		bool failed = weatherFailed.ContainsKey(town) && !weatherFetching.Contains(town);
		Border card = new Border { CornerRadius = new CornerRadius(14), Padding = new Thickness(14), Background = Ui.Brush("Surface.2") };
		TextBlock t = Ui.Text(failed ? "Couldn't get the weather for " + town + " (no internet, or the town wasn't found). It's tried again soon." : "Checking the weather in " + town + "…", "Type.Caption");
		t.TextWrapping = TextWrapping.Wrap;
		t.TextAlignment = TextAlignment.Center;
		card.Child = t;
		return card;
	}

	/// <summary>A weather-app style card: town and time, big temperature, a little picture, high and low, and details.</summary>
	internal static FrameworkElement WeatherCard(WeatherNow w)
	{
		DateTimeOffset now = DateTimeOffset.Now;
		(Color skyTop, Color skyBottom) = WeatherArt.Sky(w.Kind, w.IsDay);
		Border card = new Border
		{
			CornerRadius = new CornerRadius(14),
			Padding = new Thickness(16, 14, 16, 12),
			Background = new LinearGradientBrush(skyTop, skyBottom, new Point(0, 0), new Point(1, 1)),
			SnapsToDevicePixels = true
		};
		Brush white = Brushes.White;
		Brush soft = new SolidColorBrush(Color.FromArgb(0xD9, 0xFF, 0xFF, 0xFF));
		Grid grid = new Grid();
		grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
		grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
		grid.RowDefinitions.Add(new RowDefinition());
		grid.RowDefinitions.Add(new RowDefinition());
		StackPanel left = new StackPanel();
		bool otherZone = w.UtcOffsetSeconds != (int)now.Offset.TotalSeconds;
		left.Children.Add(new TextBlock
		{
			Text = w.Town + (otherZone ? " · " + w.LocalTime(now).ToString("ddd h:mm tt", CultureInfo.CurrentCulture) : ""),
			Foreground = soft,
			FontSize = 12.5,
			FontWeight = FontWeights.SemiBold,
			TextTrimming = TextTrimming.CharacterEllipsis
		});
		left.Children.Add(new TextBlock { Text = WeatherNow.Degrees(w.Temperature), Foreground = white, FontSize = 44, FontWeight = FontWeights.Light, Margin = new Thickness(0, 0, 0, -4) });
		left.Children.Add(new TextBlock { Text = w.Words, Foreground = white, FontSize = 14, FontWeight = FontWeights.SemiBold });
		Grid.SetColumn(left, 0);
		grid.Children.Add(left);
		StackPanel right = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 0, 0) };
		right.Children.Add(new Viewbox { Width = 76, Height = 76, Child = WeatherArt.Icon(w.Kind, w.IsDay) });
		right.Children.Add(new TextBlock { Text = "H " + WeatherNow.Degrees(w.High) + "   L " + WeatherNow.Degrees(w.Low), Foreground = white, FontSize = 12.5, FontWeight = FontWeights.SemiBold, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 2, 0, 0) });
		Grid.SetColumn(right, 1);
		grid.Children.Add(right);
		Border line = new Border { Height = 1, Background = new SolidColorBrush(Color.FromArgb(0x40, 0xFF, 0xFF, 0xFF)), Margin = new Thickness(0, 10, 0, 8) };
		DockPanel bottom = new DockPanel { LastChildFill = true };
		TextBlock updated = new TextBlock { Text = w.FetchedAt.ToLocalTime().ToString("h:mm tt", CultureInfo.CurrentCulture), Foreground = soft, FontSize = 11, ToolTip = "Real weather from Open-Meteo, last updated at this time (it updates through the hour)." };
		DockPanel.SetDock(updated, Dock.Right);
		bottom.Children.Add(updated);
		bottom.Children.Add(new TextBlock { Text = "Feels " + WeatherNow.Degrees(w.FeelsLike) + " · Wind " + Math.Round(w.Wind).ToString("0", CultureInfo.InvariantCulture) + " " + w.WindUnit + " · " + w.Humidity + "% humid", Foreground = soft, FontSize = 11, TextTrimming = TextTrimming.CharacterEllipsis });
		StackPanel foot = new StackPanel { Children = { line, bottom } };
		Grid.SetRow(foot, 1);
		Grid.SetColumnSpan(foot, 2);
		grid.Children.Add(foot);
		card.Child = grid;
		return card;
	}

	/// <summary>For the phone: the same weather, ready to draw (null if unknown).</summary>
	private object? PhoneWeather(string personaId)
	{
		ChatSession? s = chats.Where((ChatSession c) => c.PersonaId == personaId && !c.Archived && !c.IsCall && c.Turns.Count > 0).OrderByDescending((ChatSession c) => c.Updated).FirstOrDefault();
		// Only weather the laptop already has; the phone never starts a lookup.
		string town = TownFor(CurrentPlaceFor(s, personaId));
		if (town.Length == 0 || !weatherNow.TryGetValue(town, out WeatherNow? w) || w == null || DateTimeOffset.Now - w.FetchedAt > TimeSpan.FromHours(3))
		{
			return null;
		}
		DateTimeOffset now = DateTimeOffset.Now;
		return new
		{
			town = w.Town,
			temp = WeatherNow.Degrees(w.Temperature),
			words = w.Words,
			kind = w.Kind,
			day = w.IsDay,
			high = WeatherNow.Degrees(w.High),
			low = WeatherNow.Degrees(w.Low),
			feels = WeatherNow.Degrees(w.FeelsLike),
			wind = Math.Round(w.Wind).ToString("0", CultureInfo.InvariantCulture) + " " + w.WindUnit,
			humidity = w.Humidity,
			localTime = w.UtcOffsetSeconds != (int)now.Offset.TotalSeconds ? w.LocalTime(now).ToString("ddd h:mm tt", CultureInfo.InvariantCulture) : "",
			updated = w.FetchedAt.ToLocalTime().ToString("h:mm tt", CultureInfo.InvariantCulture)
		};
	}
}

/// <summary>The little weather pictures (drawn, so they're sharp at any size) and the sky colours behind them.</summary>
internal static class WeatherArt
{
	public static (Color Top, Color Bottom) Sky(string kind, bool day)
	{
		if (!day)
		{
			return kind is "clear" or "partly" ? (C("#1B2A4E"), C("#3A4C7E")) : kind == "storm" ? (C("#1E2229"), C("#3B4250")) : (C("#252C3D"), C("#46506A"));
		}
		return kind switch
		{
			"clear" => (C("#3D8FE0"), C("#7EC2F5")),
			"partly" => (C("#4A8FD6"), C("#9CC5EA")),
			"fog" => (C("#7D8B99"), C("#AEB9C4")),
			"drizzle" or "rain" => (C("#4D6178"), C("#7C91A8")),
			"snow" => (C("#7F9DBE"), C("#C3D5E8")),
			"storm" => (C("#33394A"), C("#5B6478")),
			_ => (C("#6C7D92"), C("#9EADBF"))
		};
	}

	private static Color C(string hex) => (Color)ColorConverter.ConvertFromString(hex);

	/// <summary>A 64×64 picture for the kind of weather.</summary>
	public static Canvas Icon(string kind, bool day)
	{
		Canvas c = new Canvas { Width = 64, Height = 64 };
		switch (kind)
		{
		case "clear":
			if (day)
			{
				Sun(c, 32, 32, 13);
			}
			else
			{
				Moon(c, 32, 30, 15);
			}
			break;
		case "partly":
			if (day)
			{
				Sun(c, 23, 22, 10);
			}
			else
			{
				Moon(c, 23, 21, 11);
			}
			Cloud(c, 8, 8, 1.0, false);
			break;
		case "fog":
			Cloud(c, 0, -4, 1.0, false);
			for (int i = 0; i < 3; i++)
			{
				c.Children.Add(new Line { X1 = 14 + i * 3, Y1 = 46 + i * 6, X2 = 50 - i * 3, Y2 = 46 + i * 6, Stroke = B("#E3EAF0"), StrokeThickness = 3, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round });
			}
			break;
		case "drizzle":
			Cloud(c, 0, -6, 1.0, false);
			foreach ((double x, double y) in new[] { (22.0, 46.0), (32.0, 50.0), (42.0, 46.0), (27.0, 56.0), (37.0, 58.0) })
			{
				Dot(c, x, y, 2.2, "#6EC6FF");
			}
			break;
		case "rain":
			Cloud(c, 0, -6, 1.0, false);
			foreach (double x in new[] { 22.0, 32.0, 42.0 })
			{
				Drop(c, x, 46);
			}
			break;
		case "snow":
			Cloud(c, 0, -6, 1.0, false);
			foreach ((double x, double y) in new[] { (22.0, 47.0), (32.0, 52.0), (42.0, 47.0), (27.0, 58.0), (37.0, 59.0) })
			{
				Flake(c, x, y);
			}
			break;
		case "storm":
			Cloud(c, 0, -6, 1.0, true);
			Polygon bolt = new Polygon { Points = new PointCollection { new Point(33, 38), new Point(25, 51), new Point(31, 51), new Point(27, 62), new Point(40, 46), new Point(33, 46), new Point(37, 38) }, Fill = Gradient("#FFE680", "#FFB300"), Stroke = B("#E89A00"), StrokeThickness = 0.8, StrokeLineJoin = PenLineJoin.Round };
			c.Children.Add(bolt);
			break;
		default:
			Cloud(c, 10, -8, 0.8, true);
			Cloud(c, -2, 4, 1.0, false);
			break;
		}
		return c;
	}

	private static SolidColorBrush B(string hex) => new SolidColorBrush(C(hex));

	private static LinearGradientBrush Gradient(string top, string bottom) => new LinearGradientBrush(C(top), C(bottom), 90);

	private static void Sun(Canvas c, double cx, double cy, double r)
	{
		for (int i = 0; i < 8; i++)
		{
			double a = i * Math.PI / 4;
			c.Children.Add(new Line
			{
				X1 = cx + Math.Cos(a) * (r + 3.5),
				Y1 = cy + Math.Sin(a) * (r + 3.5),
				X2 = cx + Math.Cos(a) * (r + 8.5),
				Y2 = cy + Math.Sin(a) * (r + 8.5),
				Stroke = B("#FFC43D"),
				StrokeThickness = 3,
				StrokeStartLineCap = PenLineCap.Round,
				StrokeEndLineCap = PenLineCap.Round
			});
		}
		Ellipse sun = new Ellipse { Width = r * 2, Height = r * 2, Fill = new RadialGradientBrush(C("#FFF2A8"), C("#FFB300")) { GradientOrigin = new Point(0.35, 0.35) } };
		Canvas.SetLeft(sun, cx - r);
		Canvas.SetTop(sun, cy - r);
		c.Children.Add(sun);
	}

	private static void Moon(Canvas c, double cx, double cy, double r)
	{
		Geometry crescent = new CombinedGeometry(GeometryCombineMode.Exclude, new EllipseGeometry(new Point(cx, cy), r, r), new EllipseGeometry(new Point(cx + r * 0.55, cy - r * 0.35), r * 0.85, r * 0.85));
		c.Children.Add(new Path { Data = crescent, Fill = Gradient("#FFF6CF", "#F2D98A") });
		foreach ((double x, double y, double s) in new[] { (cx + r * 0.9, cy + r * 0.6, 1.6), (cx + r * 1.3, cy - r * 0.2, 1.2) })
		{
			Dot(c, x, y, s, "#FFF6CF");
		}
	}

	private static void Cloud(Canvas c, double dx, double dy, double scale, bool dark)
	{
		GeometryGroup g = new GeometryGroup { FillRule = FillRule.Nonzero };
		g.Children.Add(new EllipseGeometry(new Point(20, 34), 10, 10));
		g.Children.Add(new EllipseGeometry(new Point(31, 27), 13, 13));
		g.Children.Add(new EllipseGeometry(new Point(44, 33), 10, 10));
		g.Children.Add(new RectangleGeometry(new Rect(16, 32, 32, 12), 6, 6));
		TransformGroup t = new TransformGroup();
		t.Children.Add(new ScaleTransform(scale, scale, 32, 32));
		t.Children.Add(new TranslateTransform(dx, dy));
		g.Transform = t;
		c.Children.Add(new Path { Data = g, Fill = dark ? Gradient("#B7C1CC", "#7D8894") : Gradient("#FFFFFF", "#DCE5EE") });
	}

	private static void Dot(Canvas c, double x, double y, double r, string hex)
	{
		Ellipse e = new Ellipse { Width = r * 2, Height = r * 2, Fill = B(hex) };
		Canvas.SetLeft(e, x - r);
		Canvas.SetTop(e, y - r);
		c.Children.Add(e);
	}

	private static void Drop(Canvas c, double x, double y)
	{
		PathGeometry drop = Geometry.Parse("M 0,0 C 1,3 4,6 4,9 A 4,4 0 1 1 -4,9 C -4,6 -1,3 0,0 Z").GetFlattenedPathGeometry();
		drop.Transform = new TransformGroup { Children = { new RotateTransform(18), new TranslateTransform(x, y) } };
		c.Children.Add(new Path { Data = drop, Fill = Gradient("#8FD8FF", "#2F9BE8") });
	}

	private static void Flake(Canvas c, double x, double y)
	{
		for (int i = 0; i < 3; i++)
		{
			double a = i * Math.PI / 3;
			c.Children.Add(new Line { X1 = x - Math.Cos(a) * 3.5, Y1 = y - Math.Sin(a) * 3.5, X2 = x + Math.Cos(a) * 3.5, Y2 = y + Math.Sin(a) * 3.5, Stroke = Brushes.White, StrokeThickness = 1.6, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round });
		}
	}
}
