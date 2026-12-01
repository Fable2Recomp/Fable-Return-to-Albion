using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using GdUnit4;
using Godot;
using Refii.Core;
using Refii.Entities;
using Refii.Launcher.Core;
using Refii.Level;
using Refii.Lighting;
using Refii.Models;
using static GdUnit4.Assertions;

namespace Refii.Tests;

/// <summary>
/// Regression suite for the Ultra Low bug fixes, config v24 lossless-CVar promotion migration,
/// and runtime hitch / server-sync / allocation eliminations.
/// </summary>
[TestSuite]
public sealed class LiveUltraLowBugAndHitchTests
{
    private static string ReadGodotFile(string relativePath) => RepoSourceHelper.ReadGodotFile(relativePath);

    [TestCase]
    public void CameraFadeUsesModelViewMatrixUnlessWorldVertexIsEnabled()
    {
        string body = ReadGodotFile("src/Engine/material/standard_material_body.gdshaderinc");
        AssertThat(body).Contains("#ifdef FABLE_WORLD_VERTEX");
        AssertThat(body).Contains("VIEW_MATRIX * vec4(world_at, 1.0)");
        AssertThat(body).Contains("MODELVIEW_MATRIX * vec4(VERTEX, 1.0)");

        string appearance = ReadGodotFile("src/Engine/entities/Engine_EntityAppearance.cs");
        AssertThat(appearance).Contains("OverlayShader(int overlay)");
        AssertThat(appearance).Contains("Engine_ShaderSpecialisation.WithRenderMode(shader.Code, \"world_vertex_coords\")");
    }

    [TestCase]
    public void LiteDebugViewsSpecialisationAndSkyNodeSubscriptionWorkAsDesigned()
    {
        string code =
            "shader_type spatial;\n" +
            "render_mode blend_mix, vertex_lighting, unshaded;\n" +
            "#include \"res://src/Engine/material/standard_material_body.gdshaderinc\"\n";

        string stripped = Engine_ShaderSpecialisation.WithoutRenderMode(code, Engine_VertexLitProps.RenderModeWord);
        AssertThat(stripped).NotContains("vertex_lighting");
        AssertThat(stripped).Contains("blend_mix");
        AssertThat(stripped).Contains("unshaded");

        string injected = Engine_ShaderSpecialisation.InjectDebugViews(code);
        AssertThat(injected).NotContains("vertex_lighting");
        AssertThat(injected).NotContains("unshaded");
        AssertThat(injected).Contains("#define " + Engine_ShaderSpecialisation.DebugViewsDefine);
        AssertThat(Engine_ShaderSpecialisation.InjectDebugViews(injected)).IsEqual(injected);

        string stdBody = ReadGodotFile("src/Engine/material/standard_material_body.gdshaderinc");
        AssertThat(stdBody).Contains("#if !defined(FABLE_LITE) || defined(FABLE_LITE_DEBUG_VIEWS)");
        AssertThat(stdBody).Contains("if (fable_light_debug == 0)");

        string terrainBody = ReadGodotFile("src/Engine/level/terrain/terrain_splat_body.gdshaderinc");
        AssertThat(terrainBody).Contains("instance uniform int terrain_active_material_mask");
        AssertThat(terrainBody).Contains("#if !defined(FABLE_LITE) || defined(FABLE_LITE_DEBUG_VIEWS)");

        string skyNode = ReadGodotFile("src/Engine/level/environment/Engine_SkyEnvironmentNode.cs");
        AssertThat(skyNode).Contains("Engine_RefiiConfig.OnConfigChanged += OnConfigChanged;");
        AssertThat(skyNode).Contains("Engine_RefiiConfig.OnConfigChanged -= OnConfigChanged;");
        AssertThat(skyNode).Contains("Engine_ShaderSpecialisation.EnableDebugViews();");
    }

    [TestCase]
    public void UltraLowGroundAoVertexLitAndCustomSsaoGuardsHold()
    {
        IReadOnlyDictionary<string, string>? desktopUltraLow = GraphicsPresets.Values(
            GraphicsPresets.UltraLow,
            SettingCapabilities.None);
        AssertThat(desktopUltraLow).IsNotNull();

        AssertThat(desktopUltraLow!["lite_vertex_lit_props"]).IsEqual("false");
        AssertThat(desktopUltraLow["lite_ground_ao"]).IsEqual("fastest");
        AssertThat(desktopUltraLow[Engine_ShaderVariant.NormalMapsKey]).IsEqual("off");

        string qualitySource = ReadGodotFile("src/Engine/material/Engine_ShaderQualityOptions.cs");
        AssertThat(qualitySource).Contains("Engine_ShaderVariant.NoStaticShadowsOn");
        AssertThat(qualitySource).Contains("Engine_ShaderVariant.UltraLow ? Fastest : Default");

        // IsTestHost is true under unit tests, and Lite also suppresses custom screen-space AO.
        AssertThat(Engine_LevelLighting.ShouldRunCustomScreenSpaceAo()).IsFalse();
        string lightingSource = ReadGodotFile("src/Engine/Lighting/Engine_LevelLighting.cs");
        AssertThat(lightingSource).Contains("!Refii.Models.Engine_ShaderVariant.Lite");
    }

    [TestCase]
    public void ConfigRevision24MigratesStalePromotedLosslessCVarsAndPreservesOptOuts()
    {
        AssertThat(GraphicsPresets.Revision).IsEqual(24);

        (string Key, string LegacyDefault)[] crossPlatformKeys =
        {
            ("android_displacement_in_view", "false"),
            ("android_displacement_rect", "false"),
            ("android_lean_tree_streams", "false"),
            ("android_water_zenith_once", "false"),
            ("lite_bake_variants", "false"),
            ("lite_fable_ambient_off", "false"),
            ("lite_fog_trims", "false"),
            ("lite_fold_fable_model", "false"),
            ("lite_ground_ao_gather", "false"),
            ("lite_material_folds", "false"),
            ("lite_material_folds_low_ram", "off"),
            ("lite_terrain_single_fetch", "false"),
            ("lite_vegetation_folds", "false"),
            ("mesh_auto_lod_far", "false"),
            ("occlusion_culling", "false"),
            ("prop_shadow_twin_whole", "false"),
            ("android_cloth_land_predraw", "false"),
            ("android_interior_no_sun", "false"),
            ("android_loh_compaction", "false"),
            ("android_pipeline_warmup", "false"),
            ("anim_collapse_constant_tracks", "false"),
            ("fx_no_depth_reads", "false"),
            ("fx_prefetch_prepare", "false"),
            ("sky_dome_globals", "false"),
            ("sky_radiance_lean", "false"),
        };

        (string Key, string LegacyDefault)[] capabilityGatedKeys =
        {
            ("android_opaque_front_to_back", "false"),
            ("android_sun_shadow_skip_beyond_fade", "false"),
            ("android_sun_shadow_skip_facing_away", "false"),
            ("android_lamp_skip_out_of_range", "false"),
            ("stable_light_counts", "false"),
            ("canvas_lean", "false"),
            ("android_render_thread", "false"),
            ("android_guest_prime_core", "false"),
            ("android_host_off_prime", "false"),
            ("android_dotnet_gc", ""),
        };

        var desktopValues = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            [GraphicsPresets.Key] = GraphicsPresets.UltraLow,
            [GraphicsPresets.RevisionKey] = "23",
        };
        foreach ((string key, string legacy) in crossPlatformKeys.Concat(capabilityGatedKeys))
        {
            desktopValues[key] = legacy;
        }

        AssertThat(GraphicsPresets.Upgrade(desktopValues, SettingCapabilities.None)).IsTrue();
        AssertThat(desktopValues[GraphicsPresets.RevisionKey]).IsEqual("24");
        foreach ((string key, _) in crossPlatformKeys)
        {
            AssertThat(RuntimeCVarSet.TryGet(key, out RuntimeCVarDefinition? def)).OverrideFailureMessage(key).IsTrue();
            AssertThat(desktopValues[key]).OverrideFailureMessage(key).IsEqual(def!.DefaultValue);
        }
        AssertThat(desktopValues.ContainsKey("android_dotnet_gc")).IsFalse();

        // Mobile/Android profile upgrades all 10 capability-gated promoted keys too.
        SettingCapabilities mobileCaps = SettingCapabilities.MobileRenderer | SettingCapabilities.Touch | SettingCapabilities.AndroidOs;
        var mobileValues = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            [GraphicsPresets.Key] = GraphicsPresets.Custom,
            [GraphicsPresets.RevisionKey] = "23",
        };
        foreach ((string key, string legacy) in crossPlatformKeys.Concat(capabilityGatedKeys))
        {
            mobileValues[key] = legacy;
        }

        AssertThat(GraphicsPresets.Upgrade(mobileValues, mobileCaps)).IsTrue();
        AssertThat(mobileValues[GraphicsPresets.RevisionKey]).IsEqual("24");
        foreach ((string key, _) in capabilityGatedKeys)
        {
            AssertThat(RuntimeCVarSet.TryGet(key, out RuntimeCVarDefinition? def)).OverrideFailureMessage(key).IsTrue();
            AssertThat(mobileValues[key]).OverrideFailureMessage(key).IsEqual(def!.DefaultValue);
        }

        // Deliberate user opt-outs after reaching revision 24 must be preserved.
        desktopValues["occlusion_culling"] = "off";
        desktopValues["lite_bake_variants"] = "false";
        AssertThat(GraphicsPresets.Upgrade(desktopValues, SettingCapabilities.None)).IsFalse();
        AssertThat(desktopValues["occlusion_culling"]).IsEqual("off");
        AssertThat(desktopValues["lite_bake_variants"]).IsEqual("false");
    }

    [TestCase]
    public void ShareWithOtherTitlesUpgradesSiblingBeforeCopyingRevision24()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), "refii-share-rev24-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);
        try
        {
            string primaryPath = Path.Combine(tempDir, "refii.toml");
            string siblingPath = Path.Combine(tempDir, "refiii.toml");

            File.WriteAllText(siblingPath,
                "graphics_preset = \"custom\"\n" +
                "graphics_preset_revision = 23\n" +
                "occlusion_culling = false\n" +
                "lite_bake_variants = false\n");

            var before = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            {
                [GraphicsPresets.Key] = GraphicsPresets.UltraLow,
                [GraphicsPresets.RevisionKey] = "23",
            };
            var after = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            {
                [GraphicsPresets.Key] = GraphicsPresets.UltraLow,
                [GraphicsPresets.RevisionKey] = "24",
            };

            File.WriteAllText(primaryPath, "graphics_preset = \"ultra_low\"\ngraphics_preset_revision = 24\n");

            bool ok = RuntimeConfig.ShareWithOtherTitles(primaryPath, before, after);
            AssertThat(ok).IsTrue();

            IReadOnlyDictionary<string, string> siblingValues = RuntimeConfig.ReadValues(siblingPath);
            AssertThat(siblingValues[GraphicsPresets.RevisionKey]).IsEqual("24");
            AssertThat(siblingValues["occlusion_culling"]).IsEqual("auto");
            AssertThat(siblingValues["lite_bake_variants"]).IsEqual("true");
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }

    [TestCase]
    [RequireGodotRuntime]
    public void PropShadowInstanceColorCacheReturnsRecordedColorsWithoutGpuSet()
    {
        var mm = new MultiMesh();
        mm.TransformFormat = MultiMesh.TransformFormatEnum.Transform3D;
        mm.UseColors = true;
        mm.InstanceCount = 2;

        var slots = new float[2 * 16];
        slots[12] = 0.25f; slots[13] = 0.50f; slots[14] = 0.75f; slots[15] = 1.0f;
        slots[16 + 12] = 0.90f; slots[16 + 13] = 0.10f; slots[16 + 14] = 0.20f; slots[16 + 15] = 0.8f;
        Engine_PropShadow.RecordBuiltColors(mm, slots, stride: 16, count: 2);

        // MultiMesh.SetInstanceColor was never called on `mm`; non-default colors come strictly from StatedColors.
        Color c0 = Engine_PropShadow.InstanceColor(mm, 0);
        Color c1 = Engine_PropShadow.InstanceColor(mm, 1);

        AssertThat(c0.IsEqualApprox(new Color(0.25f, 0.50f, 0.75f, 1.0f))).IsTrue();
        AssertThat(c1.IsEqualApprox(new Color(0.90f, 0.10f, 0.20f, 0.8f))).IsTrue();
        mm.Dispose();
    }

    [TestCase]
    [RequireGodotRuntime]
    public void ShadowSkeletonsSetEveryFrameEarlyOutsWhenEmpty()
    {
        if (Engine_ShadowSkeletons.Active == 0)
        {
            var skel = new Skeleton3D();
            long missesBefore = Engine_ShadowSkeletons.EveryFrameMisses;
            Engine_ShadowSkeletons.SetEveryFrame(skel, true);
            AssertThat(Engine_ShadowSkeletons.EveryFrameMisses).IsEqual(missesBefore);
            skel.Free();
        }

        string shadowSkelSource = ReadGodotFile("src/Engine/entities/Engine_ShadowSkeletons.cs");
        AssertThat(shadowSkelSource).Contains("if (ByLive.Count == 0)");
    }

    [TestCase]
    public void MemoryHygieneTextureUploadAndMaterialCopyGuardsHold()
    {
        string hygieneSource = ReadGodotFile("src/Engine/core/Engine_MemoryHygiene.cs");
        AssertThat(hygieneSource).Contains("Engine_MemoryTier.EffectiveTier == MemoryTier.High");

        string uploadSource = ReadGodotFile("src/Engine/tex/Engine_TextureUpload.cs");
        AssertThat(uploadSource).Contains("RetireTransientImage(prepared);");

        string materialCopySource = ReadGodotFile("src/Engine/material/Engine_MaterialCopy.cs");
        AssertThat(materialCopySource).Contains("Engine_ShaderSpecialisation.PathOf(shader)");
        AssertThat(materialCopySource).Contains("Engine_ShaderSpecialisation.LoadFile(basePath)");
    }

    [TestCase]
    [RequireGodotRuntime]
    public void SurfaceArraysTryGetRecordedNeverReadsBackAndForgetTracksBytes()
    {
        var mesh = new ArrayMesh();
        int readbacksBefore = Engine_MdlSurfaceArrays.Readbacks;
        bool foundMissing = Engine_MdlSurfaceArrays.TryGetRecorded(mesh, 0, out _);
        AssertThat(foundMissing).IsFalse();
        AssertThat(Engine_MdlSurfaceArrays.Readbacks).IsEqual(readbacksBefore);

        var arrays = new Godot.Collections.Array();
        arrays.Resize((int)Mesh.ArrayType.Max);
        arrays[(int)Mesh.ArrayType.Vertex] = new[]
        {
            Vector3.Zero, Vector3.Right, Vector3.Up,
        };
        arrays[(int)Mesh.ArrayType.Index] = new[] { 0, 1, 2 };

        long bytesBefore = Engine_MdlSurfaceArrays.RecordedBytes;
        int surface = Engine_MdlSurfaceArrays.Add(mesh, Mesh.PrimitiveType.Triangles, arrays, null);
        AssertThat(surface).IsEqual(0);
        long bytesAfterAdd = Engine_MdlSurfaceArrays.RecordedBytes;
        AssertThat(bytesAfterAdd).IsGreater(bytesBefore);

        bool found = Engine_MdlSurfaceArrays.TryGetRecorded(mesh, 0, out Godot.Collections.Array recorded);
        AssertThat(found).IsTrue();
        AssertThat(recorded.Count).IsGreater((int)Mesh.ArrayType.Vertex);
        AssertThat(Engine_MdlSurfaceArrays.Readbacks).IsEqual(readbacksBefore);

        Engine_MdlSurfaceArrays.Forget(mesh);
        AssertThat(Engine_MdlSurfaceArrays.RecordedBytes).IsEqual(bytesBefore);
        AssertThat(Engine_MdlSurfaceArrays.TryGetRecorded(mesh, 0, out _)).IsFalse();
        mesh.Dispose();
    }

    [TestCase]
    public void AtmosphereExtinctionLutFogTableIntoMatchesFogTable()
    {
        var inputs = new Engine_AtmosphereExtinctionLut.FogInputs(
            HasFog: true,
            Beta: new Vector3(0.01f, 0.02f, 0.03f),
            DepthAtFar: 2.5f,
            RecipFar: 1.0f / 2000f,
            Exponent: 1.1f,
            MaxDistance: 2000f,
            Start: 5f,
            NearReady: true,
            Knot0: new Vector3(1.0f, 1.0f, 1.0f),
            Knot1: new Vector3(0.95f, 0.96f, 0.97f),
            Knot2: new Vector3(0.90f, 0.91f, 0.93f),
            Knot3: new Vector3(0.85f, 0.86f, 0.89f),
            Knot4: new Vector3(0.80f, 0.82f, 0.85f),
            FogScale: 1.0f,
            VolumetricDensity: 0.001f);

        float[] expected = Engine_AtmosphereExtinctionLut.FogTable(inputs);
        var actual = new float[expected.Length];
        Engine_AtmosphereExtinctionLut.FogTableInto(inputs, actual);
        AssertThat(actual.SequenceEqual(expected)).IsTrue();
    }
}
