using GdUnit4;
using Refii.Models;
using static GdUnit4.Assertions;

namespace Refii.Tests;

/// <summary>
/// Verifies <see cref="Engine_ShaderSpecialisation.TerrainFullDefines"/> emits
/// <c>FABLE_LITE_TERRAIN_MAX_LAYERS</c> and <c>FABLE_LITE_TERRAIN_MIN_WEIGHT</c> cleanly for Full
/// preset splat layer pruning while leaving them omitted on Ultra (0).
/// </summary>
[TestSuite]
public sealed class TerrainFullSplatDefinesTests
{
	[TestCase]
	public void EmitsPruningDefinesOnBalancedAndHigh_OmitsOnUltra()
	{
		string[] balanced = Engine_ShaderSpecialisation.TerrainFullDefines(
			surfaceWeather: false,
			cloudShadows: false,
			noCliff: false,
			maxLayers: 4,
			minWeight: 0.02);

		AssertThat(balanced).ContainsExactly(
			"FABLE_SPEC_NO_WEATHER",
			"FABLE_SPEC_NO_CLOUD_SHADOW",
			"FABLE_LITE_TERRAIN_MAX_LAYERS",
			"FABLE_LITE_TERRAIN_MAX_LAYERS_VALUE 4",
			"FABLE_LITE_TERRAIN_MIN_WEIGHT",
			"FABLE_LITE_TERRAIN_MIN_WEIGHT_VALUE 0.02");

		string[] ultra = Engine_ShaderSpecialisation.TerrainFullDefines(
			surfaceWeather: true,
			cloudShadows: true,
			noCliff: true,
			maxLayers: 0,
			minWeight: 0.0);

		AssertThat(ultra).ContainsExactly("FABLE_SPEC_NO_CLIFF");
	}
}
