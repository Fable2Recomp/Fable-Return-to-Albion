namespace Refii.Lighting;

/// <summary>
/// Whether the post chain's own sources (the sun's beams and disc, <see cref="Engine_PostFxSunSources"/>,
/// and the glow sprites, <see cref="Refii.Fx.Engine_PostFxHalos"/>) can go unbuilt this frame while
/// the post chain does not composite.
/// </summary>
/// <remarks>
/// On the Mobile renderer without MSAA, the colour layer has no storage/staging route so the chain stays
/// unusable (<see cref="Engine_PostFxRoute"/>); on Forward+, skipping only happens once the chain is
/// off or explicitly <see cref="Engine_PostFxRoute.State.Unusable"/> (not on frame-1 Unknown).
/// </remarks>
public static class Engine_PostFxUnseen
{
	/// <summary>Whether this frame's sun sources and halos may be left unbuilt.</summary>
	public static bool Now =>
		Skips(Engine_PostFxParams.Enabled, Engine_PostFxRoute.Current, Refii.Core.Engine_Platform.IsMobileRenderer);

	/// <summary>The gate itself: nothing the chain would read reaches the screen. Pure.</summary>
	/// <param name="chainEnabled">Whether the chain is on (<see cref="Engine_PostFxParams.Enabled"/>).</param>
	/// <param name="route">The route view 0's chain last published.</param>
	/// <param name="mobileRenderer">True on the Mobile renderer (defers Unknown until verified usable).</param>
	public static bool Skips(bool chainEnabled, Engine_PostFxRoute.State route, bool mobileRenderer = true) =>
		!chainEnabled || (mobileRenderer ? route != Engine_PostFxRoute.State.Usable : route == Engine_PostFxRoute.State.Unusable);
}
