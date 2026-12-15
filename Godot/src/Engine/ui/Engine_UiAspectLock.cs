using System;
using System.Collections.Generic;
using Godot;
using Refii.Core;

namespace Refii.Ui;

/// <summary>
/// Host-owned ultrawide aspect locks for the HUD (<c>hud_aspect_lock</c>) and full-screen menus/loading
/// screens (<c>menu_aspect_lock</c>). Subscribes to <see cref="Engine_RefiiConfig.OnConfigChanged"/> so
/// live CVar updates propagate in zero-allocation O(1) via <see cref="Generation"/>.
/// </summary>
public static class Engine_UiAspectLock
{
	public const string HudKey = "hud_aspect_lock";
	public const string MenuKey = "menu_aspect_lock";
	public const string DefaultLock = "16:9";

	public static float HudMaxAspect { get; private set; } = 16f / 9f;
	public static float MenuMaxAspect { get; private set; } = 16f / 9f;
	public static int Generation { get; private set; }

	static Engine_UiAspectLock()
	{
		RefreshFromConfig();
		Engine_RefiiConfig.OnConfigChanged += OnConfigChanged;
	}

	private static void OnConfigChanged(string name, string _)
	{
		if (string.Equals(name, HudKey, StringComparison.OrdinalIgnoreCase) ||
			string.Equals(name, MenuKey, StringComparison.OrdinalIgnoreCase))
		{
			RefreshFromConfig();
		}
	}

	/// <summary>Reloads both aspect locks from the active runtime config and bumps <see cref="Generation"/> on change.</summary>
	public static void RefreshFromConfig()
	{
		string hud = DefaultLock;
		string menu = DefaultLock;
		try
		{
			IReadOnlyDictionary<string, string> values = Engine_RefiiConfig.Read(out _);
			hud = Engine_RefiiConfig.String(values, HudKey, DefaultLock);
			menu = Engine_RefiiConfig.String(values, MenuKey, DefaultLock);
		}
		catch (Exception)
		{
		}

		Apply(ParseAspect(hud), ParseAspect(menu));
	}

	/// <summary>Applies explicit maximum aspect ratios (used internally and by unit tests).</summary>
	internal static void Apply(float hudMaxAspect, float menuMaxAspect)
	{
		if (hudMaxAspect != HudMaxAspect || menuMaxAspect != MenuMaxAspect)
		{
			HudMaxAspect = hudMaxAspect;
			MenuMaxAspect = menuMaxAspect;
			++Generation;
		}
	}

	/// <summary>Parses a named aspect ratio ("16:9", "21:9", "32:9") into width/height, or +Infinity if unconstrained.</summary>
	public static float ParseAspect(string? value)
	{
		if (string.IsNullOrWhiteSpace(value))
		{
			return float.PositiveInfinity;
		}

		return value.Trim().Trim('"') switch
		{
			"16:9" => 16f / 9f,
			"21:9" => 21f / 9f,
			"32:9" => 32f / 9f,
			_ => float.PositiveInfinity,
		};
	}

	/// <summary>
	/// Normalized screen width [0, 0.5) of each left/right pillarbox bar for <paramref name="window"/>
	/// under the active <see cref="MenuMaxAspect"/>. Returns 0 when the window is at or narrower than the lock.
	/// </summary>
	public static float MenuPillarboxFraction(Vector2 window) =>
		MenuPillarboxFraction(window, MenuMaxAspect);

	/// <summary>Pure overload of <see cref="MenuPillarboxFraction(Vector2)"/> for unit tests.</summary>
	public static float MenuPillarboxFraction(Vector2 window, float maxAspect)
	{
		if (window.X <= 0f || window.Y <= 0f || !float.IsFinite(maxAspect) || maxAspect <= 0f)
		{
			return 0f;
		}

		float winAspect = window.X / window.Y;
		if (winAspect <= maxAspect + 0.01f)
		{
			return 0f;
		}

		return Mathf.Max(0f, (1f - (maxAspect / winAspect)) * 0.5f);
	}
}
