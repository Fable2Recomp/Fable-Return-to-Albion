using System;
using System.Collections.Generic;
using System.Globalization;
using Godot;
using Refii.Core;

namespace Refii.Camera;

/// <summary>
/// Host-owned gameplay Field of View offset (<c>camera_fov_offset</c>, in vertical degrees).
/// Supports live updates from <see cref="Engine_RefiiConfig.OnConfigChanged"/> as well as
/// temporary uncommitted preview while stepping the slider in the in-game Options menu.
/// </summary>
public static class Engine_CameraFov
{
	public const string Key = "camera_fov_offset";
	public const int MinOffset = -15;
	public const int MaxOffset = 35;
	public const int Step = 1;

	/// <summary>Vanilla 70° 4:3 horizontal FOV converted to vertical degrees (<c>2 * atan(0.75 * tan(35°))</c>).</summary>
	public const float ReferenceVerticalFov = 55.41f;

	private static float _configuredOffset;
	private static float? _previewOffset;

	public static float ConfiguredOffsetDegrees => _configuredOffset;

	public static float EffectiveOffsetDegrees => _previewOffset ?? _configuredOffset;

	static Engine_CameraFov()
	{
		RefreshFromConfig();
		Engine_RefiiConfig.OnConfigChanged += OnConfigChanged;
	}

	private static void OnConfigChanged(string name, string value)
	{
		if (string.Equals(name, Key, StringComparison.OrdinalIgnoreCase))
		{
			_configuredOffset = ParseOffset(value);
		}
	}

	/// <summary>Reloads <c>camera_fov_offset</c> from the active runtime config.</summary>
	public static void RefreshFromConfig()
	{
		string raw = "0";
		try
		{
			IReadOnlyDictionary<string, string> values = Engine_RefiiConfig.Read(out _);
			raw = Engine_RefiiConfig.String(values, Key, "0");
		}
		catch (Exception)
		{
		}

		_configuredOffset = ParseOffset(raw);
	}

	/// <summary>Applies a temporary live preview offset while the in-game Options page is open.</summary>
	public static void SetPreviewOffset(float? degrees)
	{
		_previewOffset = degrees is { } v && float.IsFinite(v)
			? Math.Clamp(v, MinOffset, MaxOffset)
			: null;
	}

	/// <summary>Clears any uncommitted live preview offset (on B cancel or after commit).</summary>
	public static void ClearPreview() => _previewOffset = null;

	public static float ParseOffset(string? raw)
	{
		if (string.IsNullOrWhiteSpace(raw))
		{
			return 0f;
		}

		string cleaned = raw.Trim().Trim('"');
		return float.TryParse(cleaned, NumberStyles.Float, CultureInfo.InvariantCulture, out float parsed) &&
			float.IsFinite(parsed)
			? Math.Clamp(parsed, MinOffset, MaxOffset)
			: 0f;
	}

	/// <summary>Applies the active <see cref="EffectiveOffsetDegrees"/> to a base vertical FOV in degrees.</summary>
	public static float ApplyVerticalFov(float baseVerticalFovDegrees, bool isAiming, bool isFullCutscene) =>
		ApplyVerticalFov(baseVerticalFovDegrees, EffectiveOffsetDegrees, isAiming, isFullCutscene);

	/// <summary>
	/// Pure calculation adjusting <paramref name="baseVerticalFovDegrees"/> by <paramref name="offsetDegrees"/>.
	/// Bypasses full letterboxed cutscenes and scales proportionally during zoomed ranged aiming.
	/// </summary>
	public static float ApplyVerticalFov(
		float baseVerticalFovDegrees,
		float offsetDegrees,
		bool isAiming,
		bool isFullCutscene)
	{
		if (!float.IsFinite(baseVerticalFovDegrees) || !float.IsFinite(offsetDegrees) ||
			offsetDegrees == 0f || isFullCutscene)
		{
			return baseVerticalFovDegrees;
		}

		float scale = isAiming
			? Math.Clamp(baseVerticalFovDegrees / ReferenceVerticalFov, 0.15f, 1f)
			: 1f;
		return Math.Clamp(baseVerticalFovDegrees + (offsetDegrees * scale), 15f, 130f);
	}
}
