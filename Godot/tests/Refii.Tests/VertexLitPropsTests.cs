using GdUnit4;
using Refii.Models;
using static GdUnit4.Assertions;

namespace Refii.Tests;

/// <summary>
/// `lite_vertex_lit_props`: a prop material on the lite standard or culled builds that is not foliage, grass or a
/// character carries the marker, and the specialised build that carries it takes `vertex_lighting`.
/// </summary>
[TestSuite]
public sealed class VertexLitPropsTests
{
    private const string Lite = "res://src/Engine/material/lite/";

    private const string Prop =
        "shader_type spatial;\nrender_mode blend_mix, depth_draw_opaque, cull_disabled;\n" +
        "#define FABLE_LITE\n#include \"res://src/Engine/material/standard_material_body.gdshaderinc\"\n";

    [TestCase]
    public void TheNoSpecularMarkerAddsSpecularDisabledIndependentlyOfVertexLighting()
    {
        string both = Engine_VertexLitProps.Compose(Prop, new[] { Engine_VertexLitProps.Define, Engine_VertexLitProps.NoSpecularDefine });
        AssertThat(both.Contains("vertex_lighting")).IsTrue();
        AssertThat(both.Contains("specular_disabled")).IsTrue();

        string litOnly = Engine_VertexLitProps.Compose(Prop, new[] { Engine_VertexLitProps.Define });
        AssertThat(litOnly.Contains("specular_disabled")).IsFalse();

        // The no-specular marker adds specular_disabled even when vertex lighting is off (e.g. Ultra Low).
        string noSpecOnly = Engine_VertexLitProps.Compose(Prop, new[] { Engine_VertexLitProps.NoSpecularDefine });
        AssertThat(noSpecOnly.Contains("specular_disabled")).IsTrue();
        AssertThat(noSpecOnly.Contains("vertex_lighting")).IsFalse();
        AssertThat(Engine_VertexLitProps.NoSpecularOn).IsFalse();
    }

    [TestCase]
    public void OffMarksNothing()
    {
        AssertThat(Engine_VertexLitProps.Marks(Lite + "standard_material_lite.gdshader", false, false, false, false)).IsFalse();
        AssertThat(Engine_VertexLitProps.On).IsFalse();
    }

    [TestCase]
    public void OnMarksPlainPropsOnTheStandardAndCulledBuilds()
    {
        foreach (string name in new[]
        {
            "standard_material_lite.gdshader", "standard_material_lite_env.gdshader", "standard_material_lite_nospec.gdshader",
            "standard_material_culled_lite.gdshader", "modern/standard_material_lite.gdshader", "modern/standard_material_culled_lite_env.gdshader",
        })
        {
            AssertThat(Engine_VertexLitProps.Marks(Lite + name, false, false, false, true)).OverrideFailureMessage(name).IsTrue();
        }
    }

    [TestCase]
    public void FoliageGrassAndCharactersKeepPerPixelLight()
    {
        string path = Lite + "standard_material_lite.gdshader";
        AssertThat(Engine_VertexLitProps.Marks(path, true, false, false, true)).IsFalse();
        AssertThat(Engine_VertexLitProps.Marks(path, false, true, false, true)).IsFalse();
        AssertThat(Engine_VertexLitProps.Marks(path, false, false, true, true)).IsFalse();
    }

    [TestCase]
    public void OtherBuildsAreNeverMarked()
    {
        foreach (string path in new[]
        {
            Lite + "standard_material_tree_lite.gdshader", Lite + "modern/standard_material_tree_lite_nospec.gdshader",
            Lite + "standard_material_wind_lite.gdshader", Lite + "standard_material_translucent_lite.gdshader",
            "res://src/Engine/level/terrain/lite/terrain_splat_lite.gdshader",
            "res://src/Engine/material/standard_material.gdshader",
        })
        {
            AssertThat(Engine_VertexLitProps.Marks(path, false, false, false, true)).OverrideFailureMessage(path).IsFalse();
        }
    }

    [TestCase]
    public void OnlyAMarkedSpecialisationTakesTheWord()
    {
        string marked = Engine_ShaderSpecialisation.Compose(Prop, new[] { Engine_VertexLitProps.Define }, false);
        AssertThat(marked).Contains("render_mode blend_mix, depth_draw_opaque, cull_disabled, vertex_lighting;");
        AssertThat(marked).Contains("#define " + Engine_VertexLitProps.Define);

        string plain = Engine_ShaderSpecialisation.Compose(Prop, new[] { "FABLE_SPEC_NO_ORM" }, false);
        AssertThat(plain).NotContains("vertex_lighting");
    }
}
