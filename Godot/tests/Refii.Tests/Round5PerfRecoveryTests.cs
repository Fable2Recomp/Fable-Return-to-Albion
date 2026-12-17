using System;
using GdUnit4;
using Godot;
using Refii.Lighting;
using static GdUnit4.Assertions;

namespace Refii.Tests;

/// <summary>Covers Round 5 pure performance optimisations across PostFX scissoring and shader guards.</summary>
[TestSuite]
public sealed class Round5PerfRecoveryTests
{
	[TestCase]
	public void ComputeHighlightScissorRects_ExpandsUpstreamBlurApronsAndClampsToViewport()
	{
		var glowSize = new Vector2I(960, 540);
		var fullSize = new Vector2I(1920, 1080);

		Engine_PostFxEffect.HighlightScissorRects centered = Engine_PostFxEffect.ComputeHighlightScissorRects(
			0.25f, 0.25f, 0.50f, 0.50f, glowSize, fullSize);

		// Base glow box is [240..480, 135..270]
		AssertThat(centered.CompOrigin).IsEqual(new Vector2I(480, 270));
		AssertThat(centered.CompSize).IsEqual(new Vector2I(480, 270));
		AssertThat(centered.BlurVOrigin).IsEqual(new Vector2I(239, 134));
		AssertThat(centered.BlurVSize).IsEqual(new Vector2I(242, 137));
		AssertThat(centered.BlurHOrigin).IsEqual(new Vector2I(239, 127));
		AssertThat(centered.BlurHSize).IsEqual(new Vector2I(242, 151));
		AssertThat(centered.PrepOrigin).IsEqual(new Vector2I(232, 127));
		AssertThat(centered.PrepSize).IsEqual(new Vector2I(256, 151));

		// Edge clamping
		Engine_PostFxEffect.HighlightScissorRects edge = Engine_PostFxEffect.ComputeHighlightScissorRects(
			-0.05f, 0.90f, 1.05f, 1.02f, glowSize, fullSize);
		AssertThat(edge.PrepOrigin.X).IsEqual(0);
		AssertThat(edge.PrepOrigin.X + edge.PrepSize.X).IsEqual(glowSize.X);
		AssertThat(edge.CompOrigin.X).IsEqual(0);
		AssertThat(edge.CompSize.X).IsEqual(fullSize.X);
		AssertThat(edge.CompOrigin.Y + edge.CompSize.Y).IsEqual(fullSize.Y);

		// Empty/inverted rect produces zero dispatches
		Engine_PostFxEffect.HighlightScissorRects empty = Engine_PostFxEffect.ComputeHighlightScissorRects(
			0.6f, 0.5f, 0.4f, 0.8f, glowSize, fullSize);
		AssertThat(empty.CompSize).IsEqual(Vector2I.Zero);
		AssertThat(empty.PrepSize).IsEqual(Vector2I.Zero);
	}

	[TestCase]
	public void ShaderSources_GateDebugViewsUseAnalyticalGroundAoEarlyOutAndFastAddLayer()
	{
		string stdBody = RepoSourceHelper.ReadGodotFile("src/Engine/material/standard_material_body.gdshaderinc");
		string terrainBody = RepoSourceHelper.ReadGodotFile("src/Engine/level/terrain/terrain_splat_body.gdshaderinc");
		string lightingInc = RepoSourceHelper.ReadGodotFile("src/Engine/material/fable_lighting.gdshaderinc");
		string addLayer = RepoSourceHelper.ReadGodotFile("src/Engine/Lighting/fable_postfx_addlayer.glsl");
		string composite = RepoSourceHelper.ReadGodotFile("src/Engine/Lighting/fable_postfx_highlightcomposite.glsl");

		AssertThat(stdBody.Contains("#if !defined(FABLE_LITE) || defined(FABLE_LITE_DEBUG_VIEWS)", StringComparison.Ordinal)).IsFalse();
		AssertThat(terrainBody.Contains("#if !defined(FABLE_LITE) || defined(FABLE_LITE_DEBUG_VIEWS)", StringComparison.Ordinal)).IsFalse();
		AssertThat(terrainBody.Contains("FABLE_SPEC_NOT_PAGE", StringComparison.Ordinal)).IsTrue();
		AssertThat(terrainBody.Contains("if (tl_total >= 0.999)", StringComparison.Ordinal)).IsTrue();
		AssertThat(lightingInc.Contains("fable_gather_ground_taps_if_near", StringComparison.Ordinal)).IsTrue();
		AssertThat(addLayer.Contains("textureLod(layer_tex, uv, 0.0).rgb", StringComparison.Ordinal)).IsTrue();
		AssertThat(composite.Contains("if (hit_mask == 0u)", StringComparison.Ordinal)).IsTrue();
	}
}
