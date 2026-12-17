using System;
using System.Linq;
using GdUnit4;
using Refii.Models;
using static GdUnit4.Assertions;

namespace Refii.Tests;

/// <summary>Verifies lossless compile-time specialisation defines for Full surface and terrain shaders.</summary>
[TestSuite]
public sealed class FullShaderSpecialisationTests
{
    private static Engine_ShaderSpecialisation.FullMaterialFacts BaseOpaque(
        bool specular = false,
        bool envmap = false,
        bool glass = false,
        bool pbr = false,
        bool orm = false,
        bool normalMap = true,
        bool emission = false) =>
        new(
            Pbr: pbr,
            Orm: orm,
            Emission: emission,
            Premultiplied: false,
            NormalMap: normalMap,
            GrassBend: false,
            Specular: specular,
            Envmap: envmap,
            Glass: glass,
            Foliage: false,
            Grass: false,
            FoliageNormals: false,
            Tree: false);

    [TestCase]
    public void NonGlassMaterialEmitsNoGlassDefineWhileGlassKeepsGlassEnabled()
    {
        string[] nonGlass = Engine_ShaderSpecialisation.FullDefines(BaseOpaque(glass: false), surfaceWeather: false, cloudShadows: false);
        string[] glass = Engine_ShaderSpecialisation.FullDefines(BaseOpaque(glass: true), surfaceWeather: false, cloudShadows: false);

        AssertThat(nonGlass.Contains("FABLE_SPEC_NO_GLASS")).IsTrue();
        AssertThat(glass.Contains("FABLE_SPEC_NO_GLASS")).IsFalse();
        AssertThat(nonGlass.Contains("FABLE_LITE")).IsFalse();
    }

    [TestCase]
    public void MatteAndPbrMaterialsSplitCleanlyIntoSpecularAndMatteArchetypesWhileWeatherStaysSpecialized()
    {
        string[] dryMatte = Engine_ShaderSpecialisation.FullDefines(BaseOpaque(specular: false), surfaceWeather: false, cloudShadows: false);
        string[] withSpec = Engine_ShaderSpecialisation.FullDefines(BaseOpaque(specular: true), surfaceWeather: false, cloudShadows: false);
        string[] pbr = Engine_ShaderSpecialisation.FullDefines(BaseOpaque(pbr: true, orm: true, emission: true, normalMap: true), surfaceWeather: false, cloudShadows: false);
        string[] wet = Engine_ShaderSpecialisation.FullDefines(BaseOpaque(specular: false), surfaceWeather: true, cloudShadows: false);

        AssertThat(withSpec).IsEqual(pbr);
        AssertThat(dryMatte.Contains("FABLE_SPEC_NO_WEATHER")).IsTrue();
        AssertThat(wet.Contains("FABLE_SPEC_NO_WEATHER")).IsFalse();
        AssertThat(dryMatte.Contains("FABLE_SPEC_NO_SPECULAR")).IsTrue();
        AssertThat(dryMatte.Contains("FABLE_SPEC_NO_ENVMAP")).IsTrue();
        AssertThat(dryMatte.Contains("FABLE_SPEC_NO_ORM")).IsTrue();
        AssertThat(withSpec.Contains("FABLE_SPEC_NO_SPECULAR")).IsFalse();
    }

    [TestCase]
    public void WeatherAndCloudDefinesFollowActiveDynamicFlags()
    {
        string[] off = Engine_ShaderSpecialisation.FullDefines(BaseOpaque(), surfaceWeather: false, cloudShadows: false);
        string[] weatherOnly = Engine_ShaderSpecialisation.FullDefines(BaseOpaque(), surfaceWeather: true, cloudShadows: false);
        string[] cloudsOnly = Engine_ShaderSpecialisation.FullDefines(BaseOpaque(), surfaceWeather: false, cloudShadows: true);
        string[] both = Engine_ShaderSpecialisation.FullDefines(BaseOpaque(), surfaceWeather: true, cloudShadows: true);

        AssertThat(off.Contains("FABLE_SPEC_NO_WEATHER")).IsTrue();
        AssertThat(off.Contains("FABLE_SPEC_NO_CLOUD_SHADOW")).IsTrue();
        AssertThat(weatherOnly.Contains("FABLE_SPEC_NO_WEATHER")).IsFalse();
        AssertThat(weatherOnly.Contains("FABLE_SPEC_NO_CLOUD_SHADOW")).IsTrue();
        AssertThat(cloudsOnly.Contains("FABLE_SPEC_NO_WEATHER")).IsTrue();
        AssertThat(cloudsOnly.Contains("FABLE_SPEC_NO_CLOUD_SHADOW")).IsFalse();
        AssertThat(both.Contains("FABLE_SPEC_NO_WEATHER")).IsFalse();
        AssertThat(both.Contains("FABLE_SPEC_NO_CLOUD_SHADOW")).IsFalse();
    }

    [TestCase]
    public void TerrainFullDefinesGateWeatherCloudsAndFlatChunkCliff()
    {
        string[] dryFlat = Engine_ShaderSpecialisation.TerrainFullDefines(surfaceWeather: false, cloudShadows: false, noCliff: true);
        string[] wetSteep = Engine_ShaderSpecialisation.TerrainFullDefines(surfaceWeather: true, cloudShadows: true, noCliff: false);

        AssertThat(dryFlat.Contains("FABLE_SPEC_NO_WEATHER")).IsTrue();
        AssertThat(dryFlat.Contains("FABLE_SPEC_NO_CLOUD_SHADOW")).IsTrue();
        AssertThat(dryFlat.Contains("FABLE_SPEC_NO_CLIFF")).IsTrue();
        AssertThat(wetSteep.Length).IsEqual(0);
    }

    [TestCase]
    public void ComposingFullDefinesIntoStandardShaderKeepsNormalMapPathAndNoLiteDefine()
    {
        string composed = Engine_ShaderSpecialisation.Compose(
            "shader_type spatial;\n#include \"res://src/Engine/material/standard_material_body.gdshaderinc\"\n",
            Engine_ShaderSpecialisation.FullDefines(BaseOpaque(normalMap: true), surfaceWeather: false, cloudShadows: false),
            shadowless: false);

        AssertThat(composed.Contains("#define FABLE_SPEC_NO_GLASS\n", StringComparison.Ordinal)).IsTrue();
        AssertThat(composed.Contains("#define FABLE_SPEC_NO_WEATHER\n", StringComparison.Ordinal)).IsTrue();
        AssertThat(composed.Contains("#define FABLE_SPEC_NO_CLOUD_SHADOW\n", StringComparison.Ordinal)).IsTrue();
        AssertThat(composed.Contains("#define FABLE_LITE\n", StringComparison.Ordinal)).IsFalse();
        AssertThat(composed.Contains("#define FABLE_SPEC_NO_NORMAL_MAP\n", StringComparison.Ordinal)).IsFalse();
    }

    [TestCase]
    public void ModernOnlyDefinesEmitNoPrtAndTerrainNoPageWhileClassicOmitsThem()
    {
        string[] modern = Engine_ShaderSpecialisation.FullDefines(BaseOpaque(), surfaceWeather: false, cloudShadows: false, modernOnly: true);
        string[] classic = Engine_ShaderSpecialisation.FullDefines(BaseOpaque(), surfaceWeather: false, cloudShadows: false, modernOnly: false);

        AssertThat(modern.Contains("FABLE_MODERN_DIRECT")).IsTrue();
        AssertThat(modern.Contains("FABLE_SPEC_NO_PRT")).IsTrue();
        AssertThat(classic.Contains("FABLE_MODERN_DIRECT")).IsFalse();
        AssertThat(classic.Contains("FABLE_SPEC_NO_PRT")).IsFalse();

        string[] terrainModern = Engine_ShaderSpecialisation.TerrainFullDefines(
            surfaceWeather: false, cloudShadows: false, noCliff: true, modernOnly: true, notPage: true);
        AssertThat(terrainModern.Contains("FABLE_MODERN_DIRECT")).IsTrue();
        AssertThat(terrainModern.Contains("FABLE_SPEC_TERRAIN_ONE_SAMPLE")).IsTrue();
        AssertThat(terrainModern.Contains("FABLE_SPEC_NOT_PAGE")).IsTrue();
    }
}
