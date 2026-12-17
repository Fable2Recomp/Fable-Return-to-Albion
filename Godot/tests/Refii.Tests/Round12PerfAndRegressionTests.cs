namespace Refii.Tests;

using System;
using System.Collections.Generic;
using GdUnit4;
using Godot;
using Refii.Core;
using Refii.Game;
using Refii.Host;
using Refii.Launcher.Core;
using Refii.Level;
using Refii.Models;
using Refii.Textures;
using Refii.Ui;
using static GdUnit4.Assertions;

[TestSuite]
public class Round12PerfAndRegressionTests
{
	[TestCase]
	public void GraphicsPresets_BalancedDisablesGtaoAndBumpsRevisionTo41()
	{
		AssertThat(GraphicsPresets.Revision).IsEqual(42);

		IReadOnlyDictionary<string, string>? balanced = GraphicsPresets.Values(
			GraphicsPresets.Balanced,
			SettingCapabilities.ForwardPlus);
		AssertThat(balanced).IsNotNull();
		AssertThat(balanced!["screen_space_ao"]).IsEqual("false");

		// High and Ultra keep GTAO enabled by default.
		IReadOnlyDictionary<string, string>? high = GraphicsPresets.Values(
			GraphicsPresets.High,
			SettingCapabilities.ForwardPlus);
		AssertThat(high!["screen_space_ao"]).IsEqual("true");
	}

	[TestCase]
	public void TextureUpload_ShouldDeferBarrierRearmToMainThread_PreventsSameThreadSyncAdvance()
	{
		AssertThat(Engine_TextureUpload.ShouldDeferBarrierRearmToMainThread(
			retireSubmitEpoch: 5UL, completedEpoch: 4UL)).IsTrue();
		AssertThat(Engine_TextureUpload.ShouldDeferBarrierRearmToMainThread(
			retireSubmitEpoch: 5UL, completedEpoch: 5UL)).IsFalse();
		AssertThat(Engine_TextureUpload.IsBarrierMatured(
			afterFrame: 100UL, nowFrame: 105UL, isSeparateRenderThread: true, submitEpoch: 5UL, ackEpoch: 4L)).IsFalse();
		AssertThat(Engine_TextureUpload.IsBarrierMatured(
			afterFrame: 100UL, nowFrame: 105UL, isSeparateRenderThread: true, submitEpoch: 5UL, ackEpoch: 5L)).IsTrue();
	}

	[TestCase]
	public void UiParticles_LogoFxUsesNativeResolutionAndPreservesHudQuarterRes()
	{
		AssertThat(Engine_UiParticles.ShouldUseFullResolutionGlint("frontendstartupscreen", hasLogoEffect: false)).IsTrue();
		AssertThat(Engine_UiParticles.ShouldUseFullResolutionGlint("frontendmainmenu", hasLogoEffect: false)).IsTrue();
		AssertThat(Engine_UiParticles.ShouldUseFullResolutionGlint("hud", hasLogoEffect: true)).IsTrue();
		AssertThat(Engine_UiParticles.ShouldUseFullResolutionGlint("hud", hasLogoEffect: false)).IsFalse();

		AssertThat(Engine_UiParticles.ResolveGlintViewportSize(new Vector2I(1920, 1080), fullResolution: true))
			.IsEqual(new Vector2I(1920, 1080));
		AssertThat(Engine_UiParticles.ResolveGlintViewportSize(new Vector2I(1920, 1080), fullResolution: false))
			.IsEqual(new Vector2I(480, 270));
	}

	[TestCase]
	public void ArrivalFit_Accepts30HzGuestStepsAndSynchronizesSharedDelay()
	{
		Engine_ArrivalFit fit = Engine_ArrivalFit.Rent(
			Vector3.Zero, Quaternion.Identity, 0f,
			Vector3.Zero, Quaternion.Identity, 0f,
			stillWhenUnchanged: true, lastUsec: 1_000_000UL);
		try
		{
			// Advance in 33.3 ms (30 Hz) steps along +X and verify playhead tracks shared camera delay.
			ulong t = 1_000_000UL;
			for (int step = 1; step <= 8; step++)
			{
				t += 33_333UL;
				fit.Observe(new Vector3(step * 0.25f, 0f, 0f), Quaternion.Identity, 0f, still: false);
				fit.Advance(t, out _, out _, out _, sharedDelayUsec: 112_500.0);
			}

			AssertThat(fit.CurrentDelayUsec).IsEqualApprox(112_500.0, 1.0);
		}
		finally
		{
			Engine_ArrivalFit.Return(fit);
		}
	}

	[TestCase]
	public void HudView_CanReuseLiveFeedDigest_RequiresRefreshedNonZeroMatchingGeneration()
	{
		AssertThat(Engine_HudView.CanReuseLiveFeedDigest(refreshed: false, liveFeedGeneration: 3UL, cachedGeneration: 3UL)).IsFalse();
		AssertThat(Engine_HudView.CanReuseLiveFeedDigest(refreshed: true, liveFeedGeneration: 0UL, cachedGeneration: 0UL)).IsFalse();
		AssertThat(Engine_HudView.CanReuseLiveFeedDigest(refreshed: true, liveFeedGeneration: 4UL, cachedGeneration: 3UL)).IsFalse();
		AssertThat(Engine_HudView.CanReuseLiveFeedDigest(refreshed: true, liveFeedGeneration: 4UL, cachedGeneration: 4UL)).IsTrue();
	}

	[TestCase]
	public void ShaderSpecialisation_FullDefines_SeparatesMatteFromSpecularArchetypes()
	{
		var matteNorm = new Engine_ShaderSpecialisation.FullMaterialFacts(
			Pbr: false, Orm: false, Emission: false, Premultiplied: false,
			NormalMap: true, GrassBend: false, Specular: false, Envmap: false,
			Glass: false, Foliage: false, Grass: false, FoliageNormals: false, Tree: false);
		var specNorm = matteNorm with { Specular = true };

		string[] matteDefs = Engine_ShaderSpecialisation.FullDefines(matteNorm, surfaceWeather: true, cloudShadows: false, modernOnly: true);
		string[] specDefs = Engine_ShaderSpecialisation.FullDefines(specNorm, surfaceWeather: true, cloudShadows: false, modernOnly: true);

		AssertThat(Array.IndexOf(matteDefs, "FABLE_SPEC_NO_SPECULAR") >= 0).IsTrue();
		AssertThat(Array.IndexOf(matteDefs, "FABLE_SPEC_NO_ENVMAP") >= 0).IsTrue();
		AssertThat(Array.IndexOf(matteDefs, "FABLE_SPEC_NO_ORM") >= 0).IsTrue();
		AssertThat(Array.IndexOf(specDefs, "FABLE_SPEC_NO_SPECULAR") >= 0).IsFalse();
	}

	[TestCase]
	public void WaterQuality_ShouldAllowImmediateMirrorRefresh_ThrottlesOnlyAtOrBelowBalanced()
	{
		var baseEye = new Transform3D(Basis.Identity, Vector3.Zero);
		var walkMove = new Transform3D(Basis.Identity, new Vector3(1.0f, 0f, 0f));
		var teleport = new Transform3D(Basis.Identity, new Vector3(10.0f, 0f, 0f));

		AssertThat(Engine_WaterQuality.ShouldAllowImmediateMirrorRefresh(
			WaterQualityTier.Balanced, baseEye, walkMove, 60f, 60f)).IsFalse();
		AssertThat(Engine_WaterQuality.ShouldAllowImmediateMirrorRefresh(
			WaterQualityTier.Low, baseEye, walkMove, 60f, 60f)).IsFalse();
		AssertThat(Engine_WaterQuality.ShouldAllowImmediateMirrorRefresh(
			WaterQualityTier.Balanced, baseEye, teleport, 60f, 60f)).IsTrue();
		AssertThat(Engine_WaterQuality.ShouldAllowImmediateMirrorRefresh(
			WaterQualityTier.High, baseEye, walkMove, 60f, 60f)).IsTrue();
		AssertThat(Engine_WaterQuality.ShouldAllowImmediateMirrorRefresh(
			WaterQualityTier.Ultra, baseEye, walkMove, 60f, 60f)).IsTrue();
		AssertThat(Engine_WaterQuality.MirrorMinIntervalSeconds(WaterQualityTier.Balanced))
			.IsGreater(0.03);
		AssertThat(Engine_WaterQuality.MirrorMinIntervalSeconds(WaterQualityTier.High))
			.IsEqual(0.0);
	}
}
