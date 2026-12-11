using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Media;

namespace AquilaLocal;

/// <summary>
/// User-editable colour scheme for the harness. The settings window lets the user pick colours for the
/// main UI elements; each pick is stored in <see cref="Settings.ColorScheme"/> (token key to hex) and
/// applied here by updating the shared brush instances in the application resources, so every window
/// that uses the theme updates live without a restart.
/// </summary>
public static class ThemeScheme
{
	/// <summary>The elements the user can recolour, in the order the settings window shows them.</summary>
	public static readonly (string Label, string Token)[] Elements =
	{
		("Window background", "Bg.Window"),
		("Sidebar", "Bg.Sidebar"),
		("Panels and cards", "Surface.1"),
		("Raised surfaces", "Surface.2"),
		("Popups and menus", "Surface.3"),
		("Code background", "Surface.Code"),
		("Subtle borders", "Stroke.Subtle"),
		("Borders", "Stroke.Default"),
		("Strong borders", "Stroke.Strong"),
		("Main text", "Text.Primary"),
		("Secondary text", "Text.Secondary"),
		("Faint text", "Text.Tertiary"),
		("Accent", "Accent"),
		("Accent (hover)", "Accent.Hover"),
		("Accent (pressed)", "Accent.Pressed"),
		("Text on accent", "Accent.On"),
		("Accent tint", "Accent.Subtle"),
		("Danger", "Danger"),
		("Warning", "Warning"),
		("Info", "Info"),
		("Selection highlight", "Selection"),
		("Focus ring", "Focus"),
	};

	/// <summary>Tokens that duplicate another token's colour and must follow it (legacy keys used across the XAML).</summary>
	private static readonly Dictionary<string, string[]> Mirrors = new Dictionary<string, string[]>
	{
		["Text.Primary"] = new[] { "Ink" },
		["Text.Secondary"] = new[] { "Muted" },
		["Stroke.Default"] = new[] { "Line" },
		["Surface.3"] = new[] { "PopupSurface" },
		["Surface.2"] = new[] { "ControlTrack" },
		["Accent"] = new[] { "Focus" },
	};

	private static Dictionary<string, string>? defaults;

	/// <summary>Remembers the shipped colours so the window can show defaults and reset to them. Call once, before the first Apply.</summary>
	public static void CaptureDefaults()
	{
		if (defaults != null)
		{
			return;
		}
		defaults = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
		foreach ((_, string token) in Elements)
		{
			string hex = CurrentHex(token);
			if (hex != null)
			{
				defaults[token] = hex;
			}
		}
	}

	/// <summary>The shipped colour for a token, or null when unknown.</summary>
	public static string? DefaultHex(string token)
	{
		return (defaults != null && defaults.TryGetValue(token, out string? hex)) ? hex : CurrentHex(token);
	}

	/// <summary>A token-to-hex map of every shipped colour, for the "reset to defaults" action.</summary>
	public static Dictionary<string, string> Defaults()
	{
		CaptureDefaults();
		Dictionary<string, string> copy = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
		if (defaults != null)
		{
			foreach (KeyValuePair<string, string> pair in defaults)
			{
				copy[pair.Key] = pair.Value;
			}
		}
		return copy;
	}

	/// <summary>The colour a token currently resolves to, as #RRGGBB, or null.</summary>
	public static string? CurrentHex(string token)
	{
		try
		{
			if (Application.Current?.Resources[token] is SolidColorBrush brush)
			{
				return ToHex(brush.Color);
			}
		}
		catch (Exception ex) when (ex is KeyNotFoundException || ex is ArgumentException)
		{
		}
		return null;
	}

	/// <summary>Applies a token-to-hex map over the live theme. Unknown keys and invalid hex are ignored.</summary>
	public static void Apply(IDictionary<string, string>? scheme)
	{
		if (scheme == null || Application.Current == null)
		{
			return;
		}
		foreach (KeyValuePair<string, string> pair in scheme)
		{
			if (!TryParseHex(pair.Value, out Color color))
			{
				continue;
			}
			SetToken(pair.Key, color);
			if (Mirrors.TryGetValue(pair.Key, out string[]? mirrors))
			{
				foreach (string mirror in mirrors)
				{
					SetToken(mirror, color);
				}
			}
		}
	}

	private static void SetToken(string token, Color color)
	{
		ResourceDictionary resources = Application.Current.Resources;
		try
		{
			if (resources[token] is SolidColorBrush existing)
			{
				// Mutate in place when mutable so StaticResource references repaint live;
				// if WPF froze the brush (e.g. via a sealed Style setter), replace it in resources instead of crashing.
				if (!existing.IsFrozen)
				{
					existing.Color = color;
					return;
				}
				resources[token] = new SolidColorBrush(color);
				return;
			}
			if (resources[token] is Color)
			{
				resources[token] = color;
				return;
			}
		}
		catch (Exception ex) when (ex is KeyNotFoundException || ex is ArgumentException)
		{
		}
		resources[token] = new SolidColorBrush(color);
	}

	public static string ToHex(Color color)
	{
		return $"#{color.R:X2}{color.G:X2}{color.B:X2}";
	}

	/// <summary>Parses #RGB, #RRGGBB or #AARRGGBB.</summary>
	public static bool TryParseHex(string? text, out Color color)
	{
		color = Colors.Black;
		if (string.IsNullOrWhiteSpace(text))
		{
			return false;
		}
		string value = text.Trim();
		if (value.StartsWith("#", StringComparison.Ordinal))
		{
			value = value[1..];
		}
		try
		{
			switch (value.Length)
			{
				case 6:
					color = Color.FromArgb(0xFF, Convert.ToByte(value[..2], 16), Convert.ToByte(value.Substring(2, 2), 16), Convert.ToByte(value.Substring(4, 2), 16));
					return true;
				case 8:
					color = Color.FromArgb(Convert.ToByte(value[..2], 16), Convert.ToByte(value.Substring(2, 2), 16), Convert.ToByte(value.Substring(4, 2), 16), Convert.ToByte(value.Substring(6, 2), 16));
					return true;
				case 3:
					byte r = Convert.ToByte(new string(value[0], 2), 16);
					byte g = Convert.ToByte(new string(value[1], 2), 16);
					byte b = Convert.ToByte(new string(value[2], 2), 16);
					color = Color.FromArgb(0xFF, r, g, b);
					return true;
			}
		}
		catch (Exception ex) when (ex is FormatException || ex is OverflowException || ex is ArgumentException)
		{
		}
		return false;
	}
}