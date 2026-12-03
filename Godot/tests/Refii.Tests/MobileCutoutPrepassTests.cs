using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using GdUnit4;
using Refii.Launcher.Core;
using Refii.Models;
using static GdUnit4.Assertions;

namespace Refii.Tests;

/// <summary>
/// `android_cutout_depth_prepass` (2026-11-17): the cut-outs drawn depth first by godot-patches/0017, marked by
/// `depth_prepass_alpha` in their lite builds. Off by default and enabled in Mobile Low only.
/// </summary>
[TestSuite]
public sealed class MobileCutoutPrepassTests
{
    private const string Prop = "res://src/Engine/material/lite/standard_material_lite.gdshader";
    private const string Tree = "res://src/Engine/material/lite/standard_material_tree_lite.gdshader";
    private const string Wind = "res://src/Engine/material/lite/standard_material_wind_lite.gdshader";
    private const string Culled = "res://src/Engine/material/lite/standard_material_culled_lite.gdshader";
    private const string Translucent = "res://src/Engine/material/lite/standard_material_translucent_lite.gdshader";

    private const string PropWrapper =
        "shader_type spatial;\nrender_mode blend_mix, depth_draw_opaque, cull_disabled;\n" +
        "#define FABLE_LITE\n#include \"res://src/Engine/material/standard_material_body.gdshaderinc\"\n";

    private static string Repo(string relative) =>
        Path.Combine(RepoSourceHelper.RepoRoot, relative.Replace('/', Path.DirectorySeparatorChar));

    private static readonly string[] Presets = { GraphicsPresets.UltraLow, GraphicsPresets.Low, GraphicsPresets.Balanced, GraphicsPresets.High, GraphicsPresets.Ultra };

    /// <summary>A display row, off by default, named for a phone with the restart line, on in Mobile Low only;
    /// the EQUAL switch a developer row, on (EQUAL is the default compare), in no preset.</summary>
    [TestCase]
    public void KeysAreRestartOnlyAndOnInMobileLowOnly()
    {
        RuntimeCVarDefinition? row = RuntimeCVarSet.All.SingleOrDefault(d => d.Name == Engine_MobileCutoutPrepass.Key);
        AssertThat(row).IsNotNull();
        AssertThat(row!.DefaultValue).IsEqual("false");
        AssertThat(row.Category).IsEqual(RuntimeCVarsGodot.DisplayCategory);
        AssertThat(row.Capabilities.HasFlag(SettingCapabilities.MobileRenderer)).IsTrue();
        AssertThat(row.NeedsRestart).IsTrue();
        AssertThat(SettingMetadata.NeedsRestart(Engine_MobileCutoutPrepass.Key)).IsTrue();

        RuntimeCVarDefinition? equal = RuntimeCVarSet.All.SingleOrDefault(d => d.Name == Engine_MobileCutoutPrepass.EqualKey);
        AssertThat(equal).IsNotNull();
        AssertThat(equal!.DefaultValue).IsEqual("true");
        AssertThat(equal.Category).IsEqual(RuntimeCVarsGodot.DeveloperCategory);
        AssertThat(equal.NeedsRestart).IsTrue();

        AssertThat(RuntimeCVarSet.All.Any(d => d.Name == Engine_MobileCutoutPrepass.Key)).IsTrue();
        AssertThat(GraphicsPresets.Values(GraphicsPresets.Low, SettingMetadata.MobilePhone)![Engine_MobileCutoutPrepass.Key]).IsEqual("true");
        foreach (string other in new[] { GraphicsPresets.UltraLow, GraphicsPresets.Balanced, GraphicsPresets.High, GraphicsPresets.Ultra })
        {
            AssertThat(GraphicsPresets.Values(other, SettingMetadata.MobilePhone)![Engine_MobileCutoutPrepass.Key]).IsEqual("false");
        }

        AssertThat(RuntimeCVarSet.All.Any(d => d.Name == Engine_MobileCutoutPrepass.EqualKey)).IsTrue();
        foreach (SettingCapabilities profile in new[] { SettingMetadata.MobilePhone, SettingMetadata.DesktopForwardPlus })
        {
            foreach (string preset in Presets)
            {
                AssertThat(GraphicsPresets.Values(preset, profile)!.ContainsKey(Engine_MobileCutoutPrepass.EqualKey)).OverrideFailureMessage(preset).IsFalse();
            }
        }

        SettingMetadata.CapabilitiesOverride = SettingMetadata.MobilePhone;
        try
        {
            AssertThat(SettingMetadata.Label(Engine_MobileCutoutPrepass.Key)).IsNotNull();
            AssertThat(SettingMetadata.About(Engine_MobileCutoutPrepass.Key)).EndsWith(SettingMetadata.RestartSettingNote);
        }
        finally
        {
            SettingMetadata.CapabilitiesOverride = null;
        }

        AssertThat(Engine_MobileCutoutPrepass.Wanted(new Dictionary<string, string>())).IsFalse();
        AssertThat(Engine_MobileCutoutPrepass.Wanted(new Dictionary<string, string> { [Engine_MobileCutoutPrepass.Key] = "true" })).IsTrue();
    }

    /// <summary>The engine value: 0 off (whatever the EQUAL switch says), 1 GREATER_OR_EQUAL, 2 EQUAL.</summary>
    [TestCase]
    public void TheEngineValueFollowsBothKeys()
    {
        AssertThat(Engine_MobileCutoutPrepass.EngineValue(false, false)).IsEqual(0);
        AssertThat(Engine_MobileCutoutPrepass.EngineValue(false, true)).IsEqual(0);
        AssertThat(Engine_MobileCutoutPrepass.EngineValue(true, false)).IsEqual(1);
        AssertThat(Engine_MobileCutoutPrepass.EngineValue(true, true)).IsEqual(2);
        AssertThat(Engine_MobileCutoutPrepass.EngineSetting).StartsWith("rendering/renderer/");
        AssertThat(Engine_MobileCutoutPrepass.EngineSetting).EndsWith("_mobile");
    }

    /// <summary>Cut-out and grass passes on the builds that discard; never solid builds, the blended build or a character's, nor when off.</summary>
    [TestCase]
    public void OnlyCutoutPassesOnDiscardingBuildsAreMarked()
    {
        foreach (string build in new[] { Prop, Tree, Wind })
        {
            AssertThat(Engine_MobileCutoutPrepass.Marks(build, cutout: true, grass: false, blended: false, character: false, on: true)).OverrideFailureMessage(build).IsTrue();
            AssertThat(Engine_MobileCutoutPrepass.Marks(build, cutout: false, grass: true, blended: false, character: false, on: true)).OverrideFailureMessage(build).IsTrue();
            // A trunk or a solid two-sided prop: no holes to gain from.
            AssertThat(Engine_MobileCutoutPrepass.Marks(build, cutout: false, grass: false, blended: false, character: false, on: true)).OverrideFailureMessage(build).IsFalse();
            AssertThat(Engine_MobileCutoutPrepass.Marks(build, cutout: true, grass: false, blended: false, character: true, on: true)).OverrideFailureMessage(build).IsFalse();
            AssertThat(Engine_MobileCutoutPrepass.Marks(build, cutout: true, grass: false, blended: false, character: false, on: false)).OverrideFailureMessage(build).IsFalse();
        }

        AssertThat(Engine_MobileCutoutPrepass.Marks(Culled, cutout: true, grass: false, blended: false, character: false, on: true)).IsFalse();
        // A translucent material's blended second pass: its own build, no discard.
        AssertThat(Engine_MobileCutoutPrepass.Marks(Translucent, cutout: true, grass: false, blended: true, character: false, on: true)).IsFalse();
    }

    /// <summary>The census rows: the build a marked pass is on, a translucent material's opaque pass, and why one is not marked.</summary>
    [TestCase]
    public void TheCensusNamesEachRow()
    {
        AssertThat(Engine_MobileCutoutPrepass.Row(Prop, cutout: true, grass: false, blended: false, character: false)).IsEqual(Engine_MobileCutoutPrepass.Census.TwoSided);
        AssertThat(Engine_MobileCutoutPrepass.Row(Tree, cutout: true, grass: false, blended: false, character: false)).IsEqual(Engine_MobileCutoutPrepass.Census.Tree);
        AssertThat(Engine_MobileCutoutPrepass.Row(Wind, cutout: false, grass: true, blended: false, character: false)).IsEqual(Engine_MobileCutoutPrepass.Census.Wind);
        AssertThat(Engine_MobileCutoutPrepass.Row(Prop, cutout: true, grass: false, blended: true, character: false)).IsEqual(Engine_MobileCutoutPrepass.Census.TranslucentOpaque);
        AssertThat(Engine_MobileCutoutPrepass.Row(Prop, cutout: true, grass: false, blended: false, character: true)).IsEqual(Engine_MobileCutoutPrepass.Census.Character);
        AssertThat(Engine_MobileCutoutPrepass.Row(Translucent, cutout: true, grass: false, blended: true, character: false)).IsEqual(Engine_MobileCutoutPrepass.Census.OtherBuild);
        AssertThat(Engine_MobileCutoutPrepass.Row(Culled, cutout: true, grass: false, blended: false, character: false)).IsEqual(Engine_MobileCutoutPrepass.Census.OtherBuild);
        AssertThat(Engine_MobileCutoutPrepass.Row(Prop, cutout: false, grass: false, blended: false, character: false)).IsNull();
    }

    /// <summary>A pass's facts reach the marker (Engine_MdlMaterial.SpecialisationDefines), beside the flat-lit hedges' own.</summary>
    [TestCase]
    public void APassesFactsReachTheMarker()
    {
        AssertThat(Defines(Engine_MdlMaterial.FactAlphaCut, prepass: true)).Contains(Engine_MobileCutoutPrepass.Define);
        AssertThat(Defines(Engine_MdlMaterial.FactFoliage, prepass: true)).Contains(Engine_MobileCutoutPrepass.Define);
        AssertThat(Defines(Engine_MdlMaterial.FactGrass, prepass: true)).Contains(Engine_MobileCutoutPrepass.Define);
        AssertThat(Defines(0, prepass: true)).NotContains(Engine_MobileCutoutPrepass.Define);
        // A translucent material's opaque alpha-tested pass carries the blended fact too and is marked on its two-sided build.
        AssertThat(Defines(Engine_MdlMaterial.FactAlphaCut | Engine_MdlMaterial.FactBlended, prepass: true)).Contains(Engine_MobileCutoutPrepass.Define);
        AssertThat(Defines(Engine_MdlMaterial.FactAlphaCut | Engine_MdlMaterial.FactSkinned, prepass: true)).NotContains(Engine_MobileCutoutPrepass.Define);
        AssertThat(Defines(Engine_MdlMaterial.FactAlphaCut | Engine_MdlMaterial.FactCharacter, prepass: true)).NotContains(Engine_MobileCutoutPrepass.Define);
        AssertThat(Defines(Engine_MdlMaterial.FactAlphaCut)).NotContains(Engine_MobileCutoutPrepass.Define);

        // Medium's flat-lit hedges keep their own marker and take this one too.
        string[] both = Defines(Engine_MdlMaterial.FactAlphaCut, prepass: true, flat: true);
        AssertThat(both).Contains(Engine_MobileCutoutPrepass.Define);
        AssertThat(both).Contains(Engine_FlatCutouts.Define);
    }

    /// <summary>The marker adds `depth_prepass_alpha` to the build's render mode and its define before the body; nothing else changes.</summary>
    [TestCase]
    public void AMarkedBuildDeclaresDepthPrepassAlpha()
    {
        string marked = Engine_ShaderSpecialisation.Compose(PropWrapper, new[] { Engine_MobileCutoutPrepass.Define }, false);
        AssertThat(marked).Contains("render_mode blend_mix, depth_draw_opaque, cull_disabled, depth_prepass_alpha;");
        AssertThat(marked.IndexOf("#define " + Engine_MobileCutoutPrepass.Define + "\n", System.StringComparison.Ordinal))
            .IsLess(marked.IndexOf("#include", System.StringComparison.Ordinal));

        // With the flat-lit hedges' marker as well: both render modes, each once.
        string flat = Engine_ShaderSpecialisation.Compose(PropWrapper, new[] { Engine_MobileCutoutPrepass.Define, Engine_FlatCutouts.Define }, false);
        AssertThat(Regex.Matches(flat, "depth_prepass_alpha").Count).IsEqual(1);
        AssertThat(Regex.Matches(flat, @"\bunshaded\b").Count).IsEqual(1);

        AssertThat(Engine_MobileCutoutPrepass.Compose(PropWrapper, new[] { "OTHER" })).IsEqual(PropWrapper);
        AssertThat(Engine_ShaderSpecialisation.Compose(PropWrapper, new[] { "OTHER" }, false)).NotContains("depth_prepass_alpha");
    }

    /// <summary>
    /// The pre-pass draws a marked build's SHADOW version, where Mobile defines IN_SHADOW_PASS true. The cut-out's
    /// coverage (alpha scissor, fade dither) must not read it, or the depth draw and the colour draw would discard
    /// different pixels. Nothing the lite props' body includes reads it.
    /// </summary>
    [TestCase]
    public void TheCutoutBodyNeverReadsInShadowPass()
    {
        var sources = new List<string>
        {
            Repo("Godot/src/Engine/material/standard_material_body.gdshaderinc"),
            Repo("Godot/src/Engine/material/fable_lighting.gdshaderinc"),
            Repo("Godot/src/Engine/material/fable_dither.gdshaderinc"),
            Repo("Godot/src/Engine/material/fable_tree_sway.gdshaderinc"),
        };
        sources.AddRange(Directory.GetFiles(Repo("Godot/src/Engine/material"), "fable_*_lite.gdshaderinc"));
        foreach (string file in sources)
        {
            AssertThat(File.Exists(file)).OverrideFailureMessage(file).IsTrue();
            foreach (string line in File.ReadAllLines(file))
            {
                string code = line.Split("//")[0];
                AssertThat(code.Contains("IN_SHADOW_PASS", System.StringComparison.Ordinal)).OverrideFailureMessage(file + ": " + line).IsFalse();
                AssertThat(code.Contains("Z_CLIP_SCALE", System.StringComparison.Ordinal)).OverrideFailureMessage(file + ": " + line).IsFalse();
            }
        }
    }

    /// <summary>The engine patch reads the setting the game writes, off by default, and takes `depth_prepass_alpha` with a discard as the request.</summary>
    [TestCase]
    public void TheEnginePatchMatchesTheGame()
    {
        string path = Repo("tools/android/godot-patches/0017-mobile-cutout-depth-prepass.diff");
        AssertThat(File.Exists(path)).IsTrue();
        string patch = File.ReadAllText(path);
        AssertThat(patch).Contains("\"" + Engine_MobileCutoutPrepass.EngineSetting + "\"");
        AssertThat(patch).Contains("PROPERTY_HINT_ENUM, \"Off,Greater or Equal,Equal\"), 0);");
        AssertThat(patch).Contains("sd->uses_depth_prepass_alpha && sd->uses_discard && !sd->uses_alpha");
        AssertThat(patch).Contains("enable_depth_write = false;");
        AssertThat(patch).Contains("SHADER_VERSION_SHADOW_PASS");
        // The depth draws reach the viewport's draw calls (the game's VisibleCalls) and a log line.
        AssertThat(patch).Contains("VIEWPORT_RENDER_INFO_DRAW_CALLS_IN_FRAME] += depth_draws;");
        AssertThat(patch).Contains("[cutout-prepass]");
    }

    /// <summary>`debug_cutout_prepass_scope`: a developer row at "two_sided" (the default scope), in no preset; each scope marks only its builds and the census names what it left out.</summary>
    [TestCase]
    public void TheScopeLimitsTheMarking()
    {
        RuntimeCVarDefinition? row = RuntimeCVarSet.All.SingleOrDefault(d => d.Name == Engine_MobileCutoutPrepass.ScopeKey);
        AssertThat(row).IsNotNull();
        AssertThat(row!.DefaultValue).IsEqual("two_sided");
        AssertThat(row.Category).IsEqual(RuntimeCVarsGodot.DeveloperCategory);
        AssertThat(row.NeedsRestart).IsTrue();
        foreach (SettingCapabilities profile in new[] { SettingMetadata.MobilePhone, SettingMetadata.DesktopForwardPlus })
        {
            foreach (string preset in Presets)
            {
                AssertThat(GraphicsPresets.Values(preset, profile)!.ContainsKey(Engine_MobileCutoutPrepass.ScopeKey)).IsFalse();
            }
        }

        // Unset or naming no build: the two-sided builds, with translucent materials' opaque passes, as measured.
        AssertThat(Engine_MobileCutoutPrepass.DefaultScope).IsEqual(Engine_MobileCutoutPrepass.Scope.TwoSided | Engine_MobileCutoutPrepass.Scope.Translucent);
        AssertThat(Engine_MobileCutoutPrepass.ParseScope(null)).IsEqual(Engine_MobileCutoutPrepass.DefaultScope);
        AssertThat(Engine_MobileCutoutPrepass.ParseScope("nonsense")).IsEqual(Engine_MobileCutoutPrepass.DefaultScope);
        AssertThat(Engine_MobileCutoutPrepass.ParseScope(row.DefaultValue)).IsEqual(Engine_MobileCutoutPrepass.DefaultScope);
        AssertThat(Engine_MobileCutoutPrepass.ParseScope("all")).IsEqual(Engine_MobileCutoutPrepass.Scope.All);
        AssertThat(Engine_MobileCutoutPrepass.ParseScope("\"Trees\"")).IsEqual(Engine_MobileCutoutPrepass.Scope.Trees | Engine_MobileCutoutPrepass.Scope.Translucent);
        AssertThat(Engine_MobileCutoutPrepass.ParseScope("two_sided, wind")).IsEqual(Engine_MobileCutoutPrepass.Scope.TwoSided | Engine_MobileCutoutPrepass.Scope.Wind | Engine_MobileCutoutPrepass.Scope.Translucent);
        AssertThat(Engine_MobileCutoutPrepass.ParseScope("all,no_translucent")).IsEqual(Engine_MobileCutoutPrepass.Scope.TwoSided | Engine_MobileCutoutPrepass.Scope.Wind | Engine_MobileCutoutPrepass.Scope.Trees);
        AssertThat(Engine_MobileCutoutPrepass.ParseScope("no_translucent")).IsEqual(Engine_MobileCutoutPrepass.Scope.TwoSided);
        foreach (string text in new[] { "all", "two_sided", "trees", "two_sided,wind", "all,no_translucent", "trees,no_translucent" })
        {
            AssertThat(Engine_MobileCutoutPrepass.ScopeText(Engine_MobileCutoutPrepass.ParseScope(text))).IsEqual(text);
        }

        Engine_MobileCutoutPrepass.Scope twoSided = Engine_MobileCutoutPrepass.ParseScope("two_sided");
        Engine_MobileCutoutPrepass.Scope trees = Engine_MobileCutoutPrepass.ParseScope("trees");
        AssertThat(Engine_MobileCutoutPrepass.Marks(Prop, cutout: true, grass: false, blended: false, character: false, on: true, scope: twoSided)).IsTrue();
        AssertThat(Engine_MobileCutoutPrepass.Marks(Tree, cutout: true, grass: false, blended: false, character: false, on: true, scope: twoSided)).IsFalse();
        AssertThat(Engine_MobileCutoutPrepass.Marks(Wind, cutout: false, grass: true, blended: false, character: false, on: true, scope: twoSided)).IsFalse();
        AssertThat(Engine_MobileCutoutPrepass.Marks(Tree, cutout: true, grass: false, blended: false, character: false, on: true, scope: trees)).IsTrue();
        AssertThat(Engine_MobileCutoutPrepass.Marks(Prop, cutout: true, grass: false, blended: false, character: false, on: true, scope: trees)).IsFalse();
        // A translucent tree leaf's opaque pass follows the trees, unless no_translucent.
        AssertThat(Engine_MobileCutoutPrepass.Marks(Tree, cutout: true, grass: false, blended: true, character: false, on: true, scope: trees)).IsTrue();
        AssertThat(Engine_MobileCutoutPrepass.Marks(Tree, cutout: true, grass: false, blended: true, character: false, on: true,
            scope: Engine_MobileCutoutPrepass.ParseScope("trees,no_translucent"))).IsFalse();
        AssertThat(Engine_MobileCutoutPrepass.Row(Tree, cutout: true, grass: false, blended: false, character: false, scope: twoSided))
            .IsEqual(Engine_MobileCutoutPrepass.Census.OutOfScope);

        // The facts path takes the scope too.
        AssertThat(Engine_MdlMaterial.SpecialisationDefines(Engine_MdlMaterial.FactAlphaCut, Tree, false, false, true, twoSided).ToArray())
            .NotContains(Engine_MobileCutoutPrepass.Define);
        AssertThat(Engine_MdlMaterial.SpecialisationDefines(Engine_MdlMaterial.FactAlphaCut, Tree, false, false, true, trees).ToArray())
            .Contains(Engine_MobileCutoutPrepass.Define);

        string line = Engine_MobileCutoutPrepass.CensusLine(new[] { 1, 2, 3, 4, 5, 6, 7 }, twoSided);
        AssertThat(line).Contains("scope two_sided:");
        AssertThat(line).Contains("10 of 28");
        AssertThat(line).Contains("out of scope 5");
    }

    private static string[] Defines(int facts, bool prepass = false, bool flat = false) =>
        Engine_MdlMaterial.SpecialisationDefines(facts, Prop, vertexLitOn: false, flatCutoutsOn: flat, cutoutPrepassOn: prepass).ToArray();

    /// <summary>Shared material keys stay split between characters and world props whenever cutout pre-pass or flat swaying plants are active.</summary>
    [TestCase]
    public void TranslucentPassKeySplitsCharactersFromWorldForCutoutPrepassAndFlatSwaying()
    {
        AssertThat(Engine_TranslucentPass.KeyPart(true, 1)).IsNotEqual(Engine_TranslucentPass.KeyPart(true, 0));
        string source = System.IO.File.ReadAllText(Repo("Godot/src/Engine/material/Engine_ShaderQualityOptions.cs"));
        AssertThat(source).Contains("Engine_FlatCutouts.SwayingOn");
        AssertThat(source).Contains("Engine_MobileCutoutPrepass.On");
    }
}
