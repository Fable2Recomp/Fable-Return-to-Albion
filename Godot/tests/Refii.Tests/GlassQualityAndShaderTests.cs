using System;
using System.Collections.Generic;
using System.IO;
using System.Text.RegularExpressions;
using GdUnit4;
using Refii.Level;
using Refii.Lighting;
using Refii.Models;
using static GdUnit4.Assertions;

namespace Refii.Tests;

/// <summary>
/// Pure-managed unit tests for <see cref="Engine_GlassQuality"/>, surface glass classification,
/// DXIL/HDR invariants on <c>fable_glass.gdshaderinc</c> / <c>standard_material_body.gdshaderinc</c>,
/// and <c>project.godot</c> global shader registration.
/// </summary>
[TestSuite]
public sealed class GlassQualityAndShaderTests
{
    private static string FindGodotRoot()
    {
        string? dir = AppContext.BaseDirectory;
        while (!string.IsNullOrEmpty(dir))
        {
            if (Directory.Exists(Path.Combine(dir, "src", "Engine", "material")))
            {
                return dir;
            }

            string candidate = Path.Combine(dir, "Godot");
            if (Directory.Exists(Path.Combine(candidate, "src", "Engine", "material")))
            {
                return candidate;
            }

            dir = Path.GetDirectoryName(dir);
        }

        throw new DirectoryNotFoundException("Could not locate Godot/src/Engine/material from test base directory.");
    }

    private static string StripShaderComments(string source)
    {
        string withoutBlock = Regex.Replace(source, @"/\*[\s\S]*?\*/", string.Empty);
        return Regex.Replace(withoutBlock, @"//.*", string.Empty);
    }

    [TestCase]
    public void GlassQuality_ParsesToTokenAndResolvesFallbacks()
    {
        AssertThat(Engine_GlassQuality.Parse(null)).IsEqual(GlassQualityTier.Balanced);
        AssertThat(Engine_GlassQuality.Parse("")).IsEqual(GlassQualityTier.Balanced);
        AssertThat(Engine_GlassQuality.Parse("low")).IsEqual(GlassQualityTier.Low);
        AssertThat(Engine_GlassQuality.Parse("0")).IsEqual(GlassQualityTier.Low);
        AssertThat(Engine_GlassQuality.Parse("medium")).IsEqual(GlassQualityTier.Balanced);
        AssertThat(Engine_GlassQuality.Parse("balanced")).IsEqual(GlassQualityTier.Balanced);
        AssertThat(Engine_GlassQuality.Parse("HIGH")).IsEqual(GlassQualityTier.High);
        AssertThat(Engine_GlassQuality.Parse("ultra")).IsEqual(GlassQualityTier.Ultra);
        AssertThat(Engine_GlassQuality.Parse("3")).IsEqual(GlassQualityTier.Ultra);
        AssertThat(Engine_GlassQuality.Parse("\"high\"")).IsEqual(GlassQualityTier.High);
        AssertThat(Engine_GlassQuality.Parse("bogus", GlassQualityTier.Ultra)).IsEqual(GlassQualityTier.Ultra);

        AssertThat(Engine_GlassQuality.ToToken(GlassQualityTier.Low)).IsEqual("low");
        AssertThat(Engine_GlassQuality.ToToken(GlassQualityTier.Balanced)).IsEqual("balanced");
        AssertThat(Engine_GlassQuality.ToToken(GlassQualityTier.High)).IsEqual("high");
        AssertThat(Engine_GlassQuality.ToToken(GlassQualityTier.Ultra)).IsEqual("ultra");

        AssertThat(Engine_GlassQuality.ResolveFromValues(null, isMobileRenderer: false))
            .IsEqual(GlassQualityTier.Balanced);
        AssertThat(Engine_GlassQuality.ResolveFromValues(null, isMobileRenderer: true))
            .IsEqual(GlassQualityTier.Low);
        AssertThat(Engine_GlassQuality.ResolveFromValues(
            new Dictionary<string, string> { [Engine_GlassQuality.CVarName] = "ultra" },
            isMobileRenderer: true)).IsEqual(GlassQualityTier.Ultra);
    }

    [TestCase]
    public void GlassQuality_IsGlassSurfaceDistinguishesGlassFromNonGlassAssets()
    {
        var rigidInfo = new MdlInfo();
        var foliageInfo = new MdlInfo { MeshKind = 1, MovementMode = 1 };
        var grassInfo = new MdlInfo { MeshKind = 4, MovementMode = 0 };

        // Positive cases: windows, shop flasks, potion bottles, microscopes, street lamps, ice
        AssertThat(Engine_GlassQuality.IsGlassSurface(
            new MdlMaterial { Diffuse = "esa_wdarchedwin_glass.tex" }, "glass9", rigidInfo)).IsTrue();
        AssertThat(Engine_GlassQuality.IsGlassSurface(
            new MdlMaterial { Diffuse = "esa_bs_wdarchedwin.tex" }, "pane", rigidInfo)).IsTrue();
        AssertThat(Engine_GlassQuality.IsGlassSurface(
            new MdlMaterial { Diffuse = "funnelflask diffuse.tex", EnvironmentMap = "esa_environmentgeneral_env.tex" },
            "FunnelBottle_Material", rigidInfo)).IsTrue();
        AssertThat(Engine_GlassQuality.IsGlassSurface(
            new MdlMaterial { Diffuse = "bw_potion_v2.tex" }, "body", rigidInfo)).IsTrue();
        AssertThat(Engine_GlassQuality.IsGlassSurface(
            new MdlMaterial { Diffuse = "microscope diffuse.tex" }, "brass", rigidInfo)).IsTrue();
        AssertThat(Engine_GlassQuality.IsGlassSurface(
            new MdlMaterial { Diffuse = "bo_street_lamp_diff.tex" }, "glow", rigidInfo)).IsTrue();
        AssertThat(Engine_GlassQuality.IsGlassSurface(
            new MdlMaterial { Diffuse = "mi_icelake_surface.tex" }, "ice", rigidInfo)).IsTrue();
        AssertThat(Engine_GlassQuality.IsGlassSurface(
            new MdlMaterial { Diffuse = "custom_ornate.tex", EnvironmentMap = "env.tex" }, "trim", rigidInfo)).IsTrue();

        // Negative cases: flowers, hair, eyelashes, banners, cobwebs, clothing, weapons, vegetation
        AssertThat(Engine_GlassQuality.IsGlassSurface(
            new MdlMaterial { Diffuse = "esa_housepotplants_01.tex" }, "petals", rigidInfo)).IsFalse();
        AssertThat(Engine_GlassQuality.IsGlassSurface(
            new MdlMaterial { Diffuse = "hero_hair_long.tex", EnvironmentMap = "hair_sheen_env.tex" },
            "hair", rigidInfo)).IsFalse();
        AssertThat(Engine_GlassQuality.IsGlassSurface(
            new MdlMaterial { Diffuse = "eyelashes_fem.tex" }, "lashes", rigidInfo)).IsFalse();
        AssertThat(Engine_GlassQuality.IsGlassSurface(
            new MdlMaterial { Diffuse = "esa_shop_banner_v3.tex" }, "window_flag", rigidInfo)).IsFalse();
        AssertThat(Engine_GlassQuality.IsGlassSurface(
            new MdlMaterial { Diffuse = "cobweb_corner.tex" }, "web", rigidInfo)).IsFalse();
        AssertThat(Engine_GlassQuality.IsGlassSurface(
            new MdlMaterial { Diffuse = "coat_cloth_noble.tex" }, "glass_trim", rigidInfo)).IsFalse();
        AssertThat(Engine_GlassQuality.IsGlassSurface(
            new MdlMaterial { Diffuse = "sword_steel.tex", EnvironmentMap = "env.tex" }, "blade", rigidInfo)).IsFalse();
        AssertThat(Engine_GlassQuality.IsGlassSurface(
            new MdlMaterial { Diffuse = "glass_fern.tex" }, "glass", foliageInfo)).IsFalse();
        AssertThat(Engine_GlassQuality.IsGlassSurface(
            new MdlMaterial { Diffuse = "glass_grass.tex" }, "glass", grassInfo)).IsFalse();
        AssertThat(Engine_GlassQuality.IsGlassSurface(null, "glass", rigidInfo)).IsFalse();
        AssertThat(Engine_GlassQuality.IsGlassSurface(new MdlMaterial(), "glass", rigidInfo)).IsFalse();
    }

    [TestCase]
    public void GlassQuality_IsGlassSurfaceDetectsOpaqueAndCutoutWindowsWhileExcludingTraps()
    {
        var rigidInfo = new MdlInfo();
        var foliageInfo = new MdlInfo { MeshKind = 1, MovementMode = 1 };

        // Positive opaque / cutout architectural windows & glass props
        AssertThat(Engine_GlassQuality.IsGlassSurface(
            new MdlMaterial { Diffuse = "smallshop_facade_window.tex", Specular = "esa_facade_window_spec.tex", EnvironmentMap = "esa_wdarchedwin_glass_environ.tex" },
            "window_facade", rigidInfo, isTranslucent: false)).IsTrue();
        AssertThat(Engine_GlassQuality.IsGlassSurface(
            new MdlMaterial { Diffuse = "esa_facade_window_blue.tex", Specular = "esa_facade_window_spec.tex", EnvironmentMap = "esa_wdarchedwin_glass_environ.tex" },
            "window_facade3", rigidInfo, isTranslucent: false)).IsTrue();
        AssertThat(Engine_GlassQuality.IsGlassSurface(
            new MdlMaterial { Diffuse = "esa_mdarchedwin_diff.tex", Specular = "esa_mdarchedwin_spec.tex", EnvironmentMap = "esa_wdarchedwin_glass_environ.tex" },
            "Scene_Material3", rigidInfo, isTranslucent: false)).IsTrue();
        AssertThat(Engine_GlassQuality.IsGlassSurface(
            new MdlMaterial { Diffuse = "esa_glass_2.tex", Specular = "esa_glass_2_spec.tex", EnvironmentMap = "esa_wdarchedwin_glass_environ.tex" },
            "Scene_Material2", rigidInfo, isTranslucent: false)).IsTrue();
        AssertThat(Engine_GlassQuality.IsGlassSurface(
            new MdlMaterial { Diffuse = "bs_market_tarotstall_window.tex", Specular = "bs_market_tarotstall_window_spec.tex", EnvironmentMap = "esa_wdarchedwin_glass_environ.tex" },
            "bigwindows", rigidInfo, isTranslucent: false)).IsTrue();
        AssertThat(Engine_GlassQuality.IsGlassSurface(
            new MdlMaterial { Diffuse = "fc_window_arched.tex", Specular = "fc_window_arched_spec.tex", EnvironmentMap = "esa_wdarchedwin_glass_environ.tex" },
            "window_arched6", rigidInfo, isTranslucent: false)).IsTrue();
        AssertThat(Engine_GlassQuality.IsGlassSurface(
            new MdlMaterial { Diffuse = "esa_mdboxwin_diff.tex", Specular = "esa_mdboxwin_spec.tex", EnvironmentMap = "esa_wdarchedwin_glass_environ.tex" },
            "window7", rigidInfo, isTranslucent: false)).IsTrue();
        AssertThat(Engine_GlassQuality.IsGlassSurface(
            new MdlMaterial { Diffuse = "esa_wdarchedwin_glass_slum.tex", Specular = "esa_wdarchedwin_glass_spec.tex" },
            "glass", rigidInfo, isTranslucent: false)).IsTrue();
        AssertThat(Engine_GlassQuality.IsGlassSurface(
            new MdlMaterial { Diffuse = "obj_winebottle.tex", Specular = "obj_winebottle_spec.tex", EnvironmentMap = "ob_silverkey_env.tex" },
            "Material7", rigidInfo, isTranslucent: false)).IsTrue();
        AssertThat(Engine_GlassQuality.IsGlassSurface(
            new MdlMaterial { Diffuse = "lanternrusticglass.tex", Specular = "lantern_spec.tex", EnvironmentMap = "esa_wdarchedwin_glass_environ.tex" },
            "LanternGlass4", rigidInfo, isTranslucent: false)).IsTrue();

        // Negative opaque false-positive traps sharing "win"/"glass" names
        AssertThat(Engine_GlassQuality.IsGlassSurface(
            new MdlMaterial { Diffuse = "bw_window_boxes_01.tex" }, "Window_Box", rigidInfo, isTranslucent: false)).IsFalse();
        AssertThat(Engine_GlassQuality.IsGlassSurface(
            new MdlMaterial { Diffuse = "bw_window_boxes_02.tex", Specular = "bw_window_boxes_spec_02.tex" },
            "Window_Box2", rigidInfo, isTranslucent: false)).IsFalse();
        AssertThat(Engine_GlassQuality.IsGlassSurface(
            new MdlMaterial { Diffuse = "bs_stone_01.tex", Specular = "bs_stone_01_spec.tex" },
            "window_sill7", rigidInfo, isTranslucent: false)).IsFalse();
        AssertThat(Engine_GlassQuality.IsGlassSurface(
            new MdlMaterial { Diffuse = "bs_wood_rough.tex", Specular = "bs_wood_rough_spec.tex" },
            "Window16", rigidInfo, isTranslucent: false)).IsFalse();
        AssertThat(Engine_GlassQuality.IsGlassSurface(
            new MdlMaterial { Diffuse = "esa_wdarchedwin_lead.tex", Specular = "esa_wdarchedwin_lead_spec.tex" },
            "wooden_beams10", rigidInfo, isTranslucent: false)).IsFalse();
        AssertThat(Engine_GlassQuality.IsGlassSurface(
            new MdlMaterial { Diffuse = "bw_treewinteroak_trunk.tex" },
            "trunk5", rigidInfo, isTranslucent: false)).IsFalse();
        AssertThat(Engine_GlassQuality.IsGlassSurface(
            new MdlMaterial { Diffuse = "windseal diffuse.tex", Specular = "windseal_spec.tex" },
            "Guild_Seal_Material1", rigidInfo, isTranslucent: false)).IsFalse();
        AssertThat(Engine_GlassQuality.IsGlassSurface(
            new MdlMaterial { Diffuse = "lanternrustic.tex" },
            "LanternRustic4", rigidInfo, isTranslucent: false)).IsFalse();
        AssertThat(Engine_GlassQuality.IsGlassSurface(
            new MdlMaterial { Diffuse = "mi_potion_bottles.tex" },
            "potion_bottles", rigidInfo, isTranslucent: false)).IsFalse();
        AssertThat(Engine_GlassQuality.IsGlassSurface(
            new MdlMaterial { Diffuse = "ob_potionbottle_experience_strength_liquid.tex" },
            "Scene_Material19", rigidInfo, isTranslucent: false)).IsFalse();
        AssertThat(Engine_GlassQuality.IsGlassSurface(
            new MdlMaterial { Diffuse = "smallshop_facade_window.tex", Specular = "spec.tex" },
            "win", foliageInfo, isTranslucent: false)).IsFalse();
    }

    [TestCase]
    public void GlassAndTranslucentShaders_MeetDxilHdrAndDeadCodeContracts()
    {
        string root = FindGodotRoot();
        string glassPath = Path.Combine(root, "src", "Engine", "material", "fable_glass.gdshaderinc");
        string bodyPath = Path.Combine(root, "src", "Engine", "material", "standard_material_body.gdshaderinc");
        string transPath = Path.Combine(root, "src", "Engine", "material", "standard_material_translucent.gdshader");
        string transCulledPath = Path.Combine(root, "src", "Engine", "material", "standard_material_translucent_culled.gdshader");
        string projectGodotPath = Path.Combine(root, "project.godot");

        AssertThat(File.Exists(glassPath)).IsTrue();
        string glassClean = StripShaderComments(File.ReadAllText(glassPath));
        string bodyRaw = File.ReadAllText(bodyPath);
        string bodyClean = StripShaderComments(bodyRaw);
        string transClean = StripShaderComments(File.ReadAllText(transPath));
        string transCulledClean = StripShaderComments(File.ReadAllText(transCulledPath));
        string projectGodot = File.ReadAllText(projectGodotPath);

        // 1. project.godot global registration matches Engine_GlassQuality
        AssertThat(projectGodot.Contains("fable_glass_quality={", StringComparison.Ordinal)).IsTrue();
        AssertThat(glassClean.Contains("global uniform int fable_glass_quality;", StringComparison.Ordinal)).IsTrue();
        AssertThat(glassClean.Contains("uniform bool is_glass = false;", StringComparison.Ordinal)).IsTrue();

        // 2. Zero screen copy (hint_screen_texture breaks depth_prepass_alpha cutouts behind windows/beakers)
        AssertThat(glassClean.Contains("hint_screen_texture", StringComparison.Ordinal)).IsFalse();
        AssertThat(bodyClean.Contains("hint_screen_texture", StringComparison.Ordinal)).IsFalse();
        AssertThat(transClean.Contains("hint_screen_texture", StringComparison.Ordinal)).IsFalse();
        AssertThat(transCulledClean.Contains("hint_screen_texture", StringComparison.Ordinal)).IsFalse();

        // 3. Zero discard; in fable_glass.gdshaderinc and zero emission boost on Fresnel glass reflections
        AssertThat(glassClean.Contains("discard;", StringComparison.Ordinal)).IsFalse();
        AssertThat(glassClean.Contains("fable_emission_boost", StringComparison.Ordinal)).IsFalse();

        // 4. Strict Pass 1/2 alpha complement skip zeroes ALPHA & EMISSION under FABLE_TRANSLUCENT
        AssertThat(bodyClean.Contains("alpha_scissor_threshold > FABLE_TWIN_ALPHA_REF_FROM", StringComparison.Ordinal)).IsTrue();
        AssertThat(bodyClean.Contains("alb.a >= alpha_scissor_threshold", StringComparison.Ordinal)).IsTrue();
        AssertThat(bodyClean.Contains("EMISSION = vec3(0.0);\n        ALPHA = 0.0;", StringComparison.Ordinal) ||
                   bodyClean.Contains("EMISSION = vec3(0.0);\r\n        ALPHA = 0.0;", StringComparison.Ordinal)).IsTrue();

        // 5. Dead work stripped under FABLE_TRANSLUCENT (parallax, weather, foliage terrain AO, grass bend)
        AssertThat(bodyClean.Contains("#if !defined(FABLE_LITE) && !defined(FABLE_TRANSLUCENT)", StringComparison.Ordinal)).IsTrue();
        AssertThat(bodyClean.Contains("&& !defined(FABLE_TRANSLUCENT)", StringComparison.Ordinal)).IsTrue();
        AssertThat(bodyRaw.Contains("#ifndef FABLE_TRANSLUCENT", StringComparison.Ordinal)).IsTrue();

        // 6. No texture() in wave helpers, zero cos() in polynomial thin-film, antique wave normal present
        AssertThat(glassClean.Contains("texture(", StringComparison.Ordinal)).IsFalse();
        AssertThat(glassClean.Contains("fable_glass_live_sky_env", StringComparison.Ordinal)).IsTrue();
        AssertThat(glassClean.Contains("textureLod(inscatter_lut,", StringComparison.Ordinal)).IsTrue();
        int thinFilmStart = glassClean.IndexOf("vec3 fable_glass_thin_film(", StringComparison.Ordinal);
        int ggxStart = glassClean.IndexOf("float fable_glass_ggx_coat(", StringComparison.Ordinal);
        AssertThat(thinFilmStart).IsGreater(0);
        AssertThat(ggxStart).IsGreater(thinFilmStart);
        string thinFilmBlock = glassClean.Substring(thinFilmStart, ggxStart - thinFilmStart);
        AssertThat(thinFilmBlock.Contains("cos(", StringComparison.Ordinal)).IsFalse();
        AssertThat(glassClean.Contains("fable_glass_antique_wave_normal", StringComparison.Ordinal)).IsTrue();

        // 7. Unified desktop opaque/cutout + translucent glass (FABLE_GLASS_ENABLED) & Bc1 roughness fix
        AssertThat(bodyClean.Contains("#define FABLE_GLASS_ENABLED", StringComparison.Ordinal)).IsTrue();
        AssertThat(bodyClean.Contains("!defined(FABLE_LITE) && !defined(FABLE_TREE_WIND) && !defined(FABLE_WIND)", StringComparison.Ordinal)).IsTrue();
        AssertThat(bodyClean.Contains("spec_power_max > (spec_power_min + 0.5)", StringComparison.Ordinal)).IsTrue();
        AssertThat(bodyClean.Contains("smoothstep(0.015, 0.14, spec_luma)", StringComparison.Ordinal)).IsTrue();

        // 8. Pass 3 & 4: roof-gated exterior sky reflection, sun globals, backlit static shadow/atten,
        //    thin-slab refracted GGX mirrored across unperturbed geometric normal, dual sun lobe, zero return in light()
        AssertThat(glassClean.Contains("float fable_glass_backlit_ggx(", StringComparison.Ordinal)).IsTrue();
        AssertThat(glassClean.Contains("safe_geo", StringComparison.Ordinal)).IsTrue();
        AssertThat(bodyClean.Contains("#if defined(FABLE_GLASS_ENABLED) && !defined(FABLE_LITE)", StringComparison.Ordinal)).IsTrue();
        AssertThat(bodyRaw.Contains("#include \"res://src/Engine/level/environment/fable_roofs.gdshaderinc\"", StringComparison.Ordinal)).IsTrue();
        AssertThat(bodyClean.Contains("global uniform vec3 fable_sun_toward;", StringComparison.Ordinal)).IsTrue();
        AssertThat(bodyClean.Contains("global uniform vec3 fable_sun_colour;", StringComparison.Ordinal)).IsTrue();
        AssertThat(bodyClean.Contains("fable_under_roof(", StringComparison.Ordinal)).IsTrue();
        AssertThat(bodyClean.Contains("#ifdef FABLE_TRANSLUCENT\nvarying vec3 v_glass_geo_normal;", StringComparison.Ordinal) ||
                   bodyClean.Contains("#ifdef FABLE_TRANSLUCENT\r\nvarying vec3 v_glass_geo_normal;", StringComparison.Ordinal)).IsTrue();
        AssertThat(bodyClean.Contains("v_glass_geo_normal = NORMAL;", StringComparison.Ordinal)).IsTrue();
        int lightStart = bodyClean.IndexOf("void light()", StringComparison.Ordinal);
        AssertThat(lightStart).IsGreater(0);
        string lightBlock = bodyClean.Substring(lightStart);
        AssertThat(lightBlock.Contains("return;", StringComparison.Ordinal)).IsFalse();
        AssertThat(lightBlock.Contains("glass_geo_ndotl < -1e-4", StringComparison.Ordinal)).IsTrue();
        AssertThat(lightBlock.Contains("glass_geo_ndotl >= -1e-4", StringComparison.Ordinal)).IsTrue();
        AssertThat(lightBlock.Contains("fable_glass_backlit_ggx(", StringComparison.Ordinal)).IsTrue();
        AssertThat(lightBlock.Contains("sun_sheen_rough", StringComparison.Ordinal)).IsTrue();
        int backStart = lightBlock.IndexOf("glass_geo_ndotl < -1e-4", StringComparison.Ordinal);
        int frontStart = lightBlock.IndexOf("ndotl > 1e-4", StringComparison.Ordinal);
        AssertThat(frontStart).IsGreater(backStart);
        string backBlock = lightBlock.Substring(backStart, frontStart - backStart);
        AssertThat(backBlock.Contains("fable_attenuation_weighted_spec(", StringComparison.Ordinal)).IsTrue();
        AssertThat(backBlock.Contains("fable_glass_backlit_ggx(", StringComparison.Ordinal)).IsTrue();

        // 9. Dynamic entities resolve portal paths via ModelHash (never null rec.ModelKey) & static windows zone immediately
        string gameZonesSource = File.ReadAllText(Path.Combine(root, "src", "game", "GameEntities.LightingAndZones.cs"));
        string propStreamerSource = File.ReadAllText(Path.Combine(root, "src", "Engine", "level", "props", "Engine_PropStreamer.VertexBake.cs"));
        AssertThat(gameZonesSource.Contains("IsWindowPortalModel(", StringComparison.Ordinal)).IsTrue();
        AssertThat(gameZonesSource.Contains("IsWindowPortalPath(rec.ModelKey)", StringComparison.Ordinal)).IsFalse();
        AssertThat(propStreamerSource.Contains("ZonedWindowPortal(", StringComparison.Ordinal)).IsTrue();
    }

    [TestCase]
    public void WindowPortalPathAndDualZoneMask_CoverArchitecturalWindowsWithoutFalsePositives()
    {
        // Architectural window portals linking outdoors and interiors
        AssertThat(Engine_GlassQuality.IsWindowPortalPath(
            "Art/Environment/Shared assets/Doors_Windows/dotXSI/ESA_MdBoxWin/ESA_MdBoxWin/ESA_MdBoxWin.mdl")).IsTrue();
        AssertThat(Engine_GlassQuality.IsWindowPortalPath(
            "Art/Environment/Shared assets/Doors_Windows/dotXSI/ESA_TIStainedWin/ESA_TIStainedWin/ESA_TIStainedWin.mdl")).IsTrue();
        AssertThat(Engine_GlassQuality.IsWindowPortalPath(
            "Art/Environment/Shared assets/Doors_Windows/dotXSI/ESA_TISmBoxWin_V2/ESA_TISmBoxWin_V2/ESA_TISmBoxWin_V2.mdl")).IsTrue();
        AssertThat(Engine_GlassQuality.IsWindowPortalPath(
            "Art/Environment/Shared assets/Doors_Windows/dotXSI/ESA_ShopBayWin/ESA_ShopBayWin/ESA_ShopBayWin.mdl")).IsTrue();
        AssertThat(Engine_GlassQuality.IsWindowPortalPath(
            "Art/Environment/Shared assets/Doors_Windows/dotXSI/ESA_WdArchedWin/ESA_WdArchedWin/ESA_WdArchedWin.mdl")).IsTrue();
        AssertThat(Engine_GlassQuality.IsWindowPortalPath(
            "Art/Environment/Shared assets/Doors_Windows/dotXSI/ESA_MdBoxWin/ESA_MdBoxWin/damaged/damaged.mdl")).IsTrue();
        AssertThat(Engine_GlassQuality.IsWindowPortalPath(
            "Art/Environment/Regions/Bowerstone/Props/dotXSI/BS_house_basement_window/BS_house_basement_window.mdl")).IsTrue();

        // Non-portal doors, indoor containers, sills, frames, and building shells must stay excluded
        AssertThat(Engine_GlassQuality.IsWindowPortalPath(
            "Art/Environment/Shared assets/Doors_Windows/dotXSI/ESA_Door_Rectangle_V2/ESA_Door_Rectangle_V2.mdl")).IsFalse();
        AssertThat(Engine_GlassQuality.IsWindowPortalPath(
            "Art/Environment/Regions/Bowerstone/Props/dotXSI/BS_GrandfatherClock/BS_GrandfatherClock.mdl")).IsFalse();
        AssertThat(Engine_GlassQuality.IsWindowPortalPath(
            "Art/Environment/Regions/MysteryIsland/Props/MI_GlassBeaker.mdl")).IsFalse();
        AssertThat(Engine_GlassQuality.IsWindowPortalPath(
            "Art/Environment/Shared assets/Props/dotXSI/ESA_Crate_Wine/ESA_Crate_Wine.mdl")).IsFalse();
        AssertThat(Engine_GlassQuality.IsWindowPortalPath(
            "Art/Environment/Regions/Bowerstone/Buildings/dotXSI/BS_Market_LargeShop/BS_Market_LargeShop/interior.mdl")).IsFalse();
        AssertThat(Engine_GlassQuality.IsWindowPortalPath(
            "Art/Environment/Regions/Bowerstone/Buildings/dotXSI/BS_Market_LargeShop/BS_Market_LargeShop/exterior.mdl")).IsFalse();
        AssertThat(Engine_GlassQuality.IsWindowPortalPath("bw_window_boxes_01.mdl")).IsFalse();
        AssertThat(Engine_GlassQuality.IsWindowPortalPath("window_sill7.mdl")).IsFalse();
        AssertThat(Engine_GlassQuality.IsWindowPortalPath("shutter_wood.mdl")).IsFalse();
        AssertThat(Engine_GlassQuality.IsWindowPortalPath("lanternrustic.mdl")).IsFalse();
        AssertThat(Engine_GlassQuality.IsWindowPortalPath(
            "Art/Environment/Shared assets/Doors_Windows/dotXSI/ESA_TISmWin_V1_Portal/ESA_TISmWin_V1_Portal.mdl")).IsFalse();
        AssertThat(Engine_GlassQuality.IsWindowPortalPath(
            "Art/Environment/Shared assets/Doors_Windows/dotXSI/ESA_MdWin_V1_Portal/ESA_MdWin_V1_Portal.mdl")).IsFalse();
        AssertThat(Engine_GlassQuality.IsWindowPortalPath(
            "Art/Environment/Shared assets/Doors_Windows/dotXSI/ESA_Portal_DoubleRounded/ESA_Portal_DoubleRounded.mdl")).IsFalse();
        AssertThat(Engine_GlassQuality.IsWindowPortalPath(
            "Art/Environment/Regions/Bowerstone/Props/dotXSI/bowerstone_shop_window_large_portal.mdl")).IsFalse();
        AssertThat(Engine_GlassQuality.IsWindowPortalPath("")).IsFalse();
        AssertThat(Engine_GlassQuality.IsWindowPortalPath(null)).IsFalse();

        // Dual-zone mask bridges outdoor (1u) + indoor (IndoorMask) while stripping reflection mask
        uint maskedFromOutdoor = Engine_LightZones.ZonedWindowPortal(1u | Engine_ReflectionLayer.Mask);
        AssertThat((maskedFromOutdoor & 1u) != 0u).IsTrue();
        AssertThat((maskedFromOutdoor & Engine_LightZones.IndoorMask) != 0u).IsTrue();
        AssertThat((maskedFromOutdoor & Engine_ReflectionLayer.Mask) == 0u).IsTrue();

        uint maskedFromIndoor = Engine_LightZones.ZonedWindowPortal(Engine_LightZones.IndoorMask);
        AssertThat((maskedFromIndoor & 1u) != 0u).IsTrue();
        AssertThat((maskedFromIndoor & Engine_LightZones.IndoorMask) != 0u).IsTrue();
        AssertThat((maskedFromIndoor & Engine_LevelLighting.OutdoorSunCullMask) != 0u).IsTrue();
        AssertThat((maskedFromIndoor & Engine_LightZones.IndoorCullMask) != 0u).IsTrue();
    }
}
