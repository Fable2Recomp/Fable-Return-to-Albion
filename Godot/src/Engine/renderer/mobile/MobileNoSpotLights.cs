using System;
using Refii.Core;

namespace Refii.Renderer.Mobile;

/// <summary>
/// <c>android_no_spot_lights</c>: suppress spot lights under the Mobile renderer (neither stable-count fillers nor placed fixtures).
/// </summary>
/// <remarks>
/// Godot Mobile's light loop always evaluates slot 0 of each light type, so one paired spot makes every pixel
/// of the instance run the material's light(). With no placed spot visible the per-object spot count is
/// "none" everywhere, so pipelines don't change. Omni fixtures and fillers are untouched.
/// </remarks>
public static class MobileNoSpotLights
{
	/// <summary>refii.toml's key; off by default.</summary>
	public const string Key = "android_no_spot_lights";

	private static readonly Lazy<bool> _on = new(() => Engine_Platform.IsMobileRenderer && Read());

	/// <summary>True on the Mobile renderer when refii.toml turns the option on; read once.</summary>
	public static bool Active => _on.Value;

	/// <summary>Whether a fixture may be shown: every omni, and a spot only when spots are not suppressed.</summary>
	/// <param name="omni">Whether the fixture is an omni light.</param>
	/// <param name="noSpots">Whether spot lights are suppressed.</param>
	public static bool Shown(bool omni, bool noSpots) => omni || !noSpots;

	private static bool Read()
	{
		try
		{
			return Engine_RefiiConfig.Bool(Engine_RefiiConfig.Read(out _), Key, false);
		}
		catch (Exception)
		{
			return false;
		}
	}
}
