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
        AssertThat(injected).Contains("vertex_lighting");
        AssertThat(injected).Contains("unshaded");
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
        AssertThat(desktopUltraLow["lite_vertex_lit_no_specular"]).IsEqual("true");
        AssertThat(desktopUltraLow["lite_ground_ao"]).IsEqual("near");
        AssertThat(desktopUltraLow["render_scaler"]).IsEqual("bilinear");
        AssertThat(desktopUltraLow["fsr_quality"]).IsEqual("custom");
        AssertThat(desktopUltraLow["render_scale_percent"]).IsEqual("100");
        AssertThat(desktopUltraLow[Engine_ShaderVariant.NormalMapsKey]).IsEqual("off");

        string qualitySource = ReadGodotFile("src/Engine/material/Engine_ShaderQualityOptions.cs");
        AssertThat(qualitySource).Contains("Engine_ShaderVariant.NoStaticShadowsOn");
        AssertThat(qualitySource).Contains("Engine_RefiiConfig.String(values, Key, Default)");

        // IsTestHost is true under unit tests, and Lite also suppresses custom screen-space AO.
        AssertThat(Engine_LevelLighting.ShouldRunCustomScreenSpaceAo()).IsFalse();
        string lightingSource = ReadGodotFile("src/Engine/Lighting/Engine_LevelLighting.cs");
        AssertThat(lightingSource).Contains("!Refii.Models.Engine_ShaderVariant.Lite");
    }

    [TestCase]
    public void ConfigRevision24MigratesStalePromotedLosslessCVarsAndPreservesOptOuts()
    {
        AssertThat(GraphicsPresets.Revision).IsEqual(29);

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
        AssertThat(desktopValues[GraphicsPresets.RevisionKey]).IsEqual(GraphicsPresets.Revision.ToString());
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
        AssertThat(mobileValues[GraphicsPresets.RevisionKey]).IsEqual(GraphicsPresets.Revision.ToString());
        foreach ((string key, _) in capabilityGatedKeys)
        {
            AssertThat(RuntimeCVarSet.TryGet(key, out RuntimeCVarDefinition? def)).OverrideFailureMessage(key).IsTrue();
            AssertThat(mobileValues[key]).OverrideFailureMessage(key).IsEqual(def!.DefaultValue);
        }

        // Deliberate user opt-outs after reaching current revision must be preserved.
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
                [GraphicsPresets.RevisionKey] = "26",
            };

            File.WriteAllText(primaryPath, "graphics_preset = \"ultra_low\"\ngraphics_preset_revision = 26\n");

            bool ok = RuntimeConfig.ShareWithOtherTitles(primaryPath, before, after);
            AssertThat(ok).IsTrue();

            IReadOnlyDictionary<string, string> siblingValues = RuntimeConfig.ReadValues(siblingPath);
            AssertThat(siblingValues[GraphicsPresets.RevisionKey]).IsEqual("26");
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
        AssertThat(hygieneSource).Contains("ShouldForgetStaticMesh(");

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

    [TestCase]
    public void AllForwardPresetsDisableFsrByDefaultMakingItOptInOnly()
    {
        foreach (string preset in GraphicsPresets.Order)
        {
            IReadOnlyDictionary<string, string>? values = GraphicsPresets.Values(preset, SettingMetadata.DesktopForwardPlus);
            AssertThat(values).IsNotNull();
            AssertThat(values!["render_scaler"]).OverrideFailureMessage(preset).IsEqual("bilinear");
            AssertThat(values["fsr_quality"]).OverrideFailureMessage(preset).IsEqual("custom");
            AssertThat(values["render_scale_percent"]).OverrideFailureMessage(preset).IsEqual("100");
        }
    }

    [TestCase]
    public void LiteStaticShadowsUseFourTapBilinearFastPath()
    {
        string lighting = ReadGodotFile("src/Engine/material/fable_lighting.gdshaderinc");
        int idx = lighting.IndexOf("float fable_sample_static_shadow_tiered(", StringComparison.Ordinal);
        AssertThat(idx).IsGreater(-1);
        int endIdx = lighting.IndexOf("float fable_sample_static_shadow(", idx, StringComparison.Ordinal);
        AssertThat(endIdx).IsGreater(idx);
        string body = lighting[idx..endIdx];
        AssertThat(body).Contains("#ifdef FABLE_LITE");
        AssertThat(body).Contains("return fable_sample_static_shadow_bilinear_pcf(");
    }

    [TestCase]
    public void LevelLightsAndGameWindowFilterOnConfigChangedByKey()
    {
        string levelLights = ReadGodotFile("src/Engine/Lighting/Engine_LevelLights.cs");
        AssertThat(levelLights).Contains("RelevantConfigKeys.Contains(key)");
        AssertThat(levelLights).NotContains("lighting_debug_view");

        string gameWindow = ReadGodotFile("src/game/GameWindow.cs");
        AssertThat(gameWindow).Contains("IsRelevantWindowConfigKey(key)");
        AssertThat(gameWindow).NotContains("lighting_debug_view");

        string upload = ReadGodotFile("src/Engine/tex/Engine_TextureUpload.cs");
        AssertThat(upload).Contains("Engine.GetFramesDrawn()");
    }

    [TestCase]
    public void MaterialCopyPureCSharpUniformParserHandlesTypesIncludesAndSkipsGlobals()
    {
        string code =
            "shader_type spatial;\n" +
            "#include \"res://shared.gdshaderinc\" // comment after include\n" +
            "global uniform sampler2D global_tex;\n" +
            "instance uniform vec4 inst_tint = vec4(1.0);\n" +
            "uniform sampler2D depth_tex : hint_depth_texture, filter_nearest;\n" +
            "uniform sampler2D albedo_tex : source_color, hint_default_white;\n" +
            "uniform vec4 tint : source_color = vec4(1.0);\n" +
            "uniform vec4 plain_vec4 = vec4(0.0);\n" +
            "uniform vec3 weights[4];\n" +
            "uniform samplerCube envmap_tex;\n";
        string inc =
            "#include \"res://nested.gdshaderinc\"\n" +
            "// uniform float commented_out = 1.0;\n" +
            "/* uniform int block_commented = 2; */\n" +
            "uniform float rough_scale = 1.0;\n";
        string nested = "uniform bool nested_flag = false;\n";

        Engine_MaterialCopy.ParsedUniform[]? parsed = Engine_MaterialCopy.ParseUniformsFromCode(
            code,
            path => path == "res://shared.gdshaderinc" ? inc : path == "res://nested.gdshaderinc" ? nested : null);

        AssertThat(parsed).IsNotNull();
        var byName = parsed!.ToDictionary(u => u.Name, StringComparer.Ordinal);
        AssertThat(byName.ContainsKey("global_tex")).IsFalse();
        AssertThat(byName.ContainsKey("inst_tint")).IsFalse();
        AssertThat(byName.ContainsKey("depth_tex")).IsFalse();
        AssertThat(byName.ContainsKey("commented_out")).IsFalse();
        AssertThat(byName.ContainsKey("block_commented")).IsFalse();

        AssertThat(byName["albedo_tex"].Type).IsEqual(Variant.Type.Object);
        AssertThat(byName["albedo_tex"].HintString).IsEqual("Texture2D");
        AssertThat(byName["tint"].Type).IsEqual(Variant.Type.Color);
        AssertThat(byName["plain_vec4"].Type).IsEqual(Variant.Type.Vector4);
        AssertThat(byName["weights"].Type).IsEqual(Variant.Type.PackedVector3Array);
        AssertThat(byName["envmap_tex"].HintString).IsEqual("Cubemap");
        AssertThat(byName["rough_scale"].Type).IsEqual(Variant.Type.Float);
        AssertThat(byName["nested_flag"].Type).IsEqual(Variant.Type.Bool);
    }

    [TestCase]
    public void InteriorMeshPathIsExcludedFromOutdoorBuildingsAndOccluders()
    {
        AssertThat(Engine_PropStreamer.IsInteriorMeshPath("Buildings/BWSMarket/Shop/interior.mdl")).IsTrue();
        AssertThat(Engine_PropStreamer.IsInteriorMeshPath("Buildings/BWSMarket/Shop/exterior.mdl")).IsFalse();
        AssertThat(Engine_PropStreamer.IsBuildingPath("Buildings/BWSMarket/Shop/interior.mdl", 6.0f)).IsFalse();
        AssertThat(Engine_PropStreamer.IsBuildingPath("Buildings/BWSMarket/Shop/exterior.mdl", 6.0f)).IsTrue();
        AssertThat(Engine_PropStreamer.IsBuildingPath("Structures/StoneWall_Long.mdl", 6.0f)).IsTrue();
        AssertThat(Engine_PropStreamer.IsBuildingPath("Structures/StoneArch_01.mdl", 5.0f)).IsTrue();
        AssertThat(Engine_PropStreamer.IsBuildingPath("Structures/WoodFence_01.mdl", 5.0f)).IsFalse();
        AssertThat(Engine_PropStreamer.IsBuildingPath("Props/MarketStall_01.mdl", 5.0f)).IsFalse();
    }

    [TestCase]
    public void SeeThroughShaderPathAndTerrainReliefGuardWindowSafeOccluders()
    {
        AssertThat(Engine_BuildingOccluders.IsSeeThroughShaderPath("res://src/Engine/material/lite/standard_material_translucent_lite.gdshader")).IsTrue();
        AssertThat(Engine_BuildingOccluders.IsSeeThroughShaderPath("res://src/Engine/level/water/water.gdshader")).IsTrue();
        AssertThat(Engine_BuildingOccluders.IsSeeThroughShaderPath("res://src/Engine/material/window_glass.gdshader")).IsTrue();
        AssertThat(Engine_BuildingOccluders.IsSeeThroughShaderPath("res://src/Engine/material/lite/standard_material_lite.gdshader")).IsFalse();

        AssertThat(Engine_BuildingOccluders.TerrainMinReliefMetres).IsEqual(3.0f);
        AssertThat(Engine_BuildingOccluders.ShouldOccludeTerrainRelief(3.5f, 64f)).IsTrue();
        AssertThat(Engine_BuildingOccluders.ShouldOccludeTerrainRelief(6.5f, 64f)).IsTrue();
        AssertThat(Engine_BuildingOccluders.ShouldOccludeTerrainRelief(2.5f, 64f)).IsFalse();
        AssertThat(Engine_BuildingOccluders.ShouldOccludeTerrainRelief(7.0f, 9f)).IsFalse();
    }

    [TestCase]
    public void ConservativeTerrainHullIsStrictlyBelowSurfaceAndParallelSafe()
    {
        var vertices = new Vector3[25];
        int w = 0;
        for (int z = 0; z <= 4; z++)
        {
            for (int x = 0; x <= 4; x++)
            {
                float y = 2.0f + MathF.Sin(x * 0.9f) * 3.0f + (z * 1.5f);
                vertices[w++] = new Vector3(x * 8f, y, z * 8f);
            }
        }

        (Vector3[] Vertices, int[] Indices)? first = null;
        System.Threading.Tasks.Parallel.For(0, 16, i =>
        {
            (Vector3[] Vertices, int[] Indices)? hull = Engine_BuildingOccluders.BuildConservativeTerrainHull(vertices, 4);
            AssertThat(hull).IsNotNull();
            AssertThat(hull!.Value.Vertices.Length).IsEqual(25);
            AssertThat(hull.Value.Indices.Length).IsEqual(96);
            if (i == 0)
            {
                first = hull;
            }
        });

        AssertThat(first).IsNotNull();
        // Every hull corner lies at or below every terrain sample in adjacent cells (conservative).
        foreach (Vector3 hv in first!.Value.Vertices)
        {
            float adjacentMin = vertices
                .Where(v => MathF.Abs(v.X - hv.X) <= 8.01f && MathF.Abs(v.Z - hv.Z) <= 8.01f)
                .Min(v => v.Y);
            AssertThat(hv.Y <= adjacentMin + 1e-4f).IsTrue();
        }
    }

    [TestCase]
    public void WeldPositionsCollapsesUvSeamVertices()
    {
        var verts = new[]
        {
            new Vector3(0f, 0f, 0f),
            new Vector3(1f, 0f, 0f),
            new Vector3(0f, 1f, 0f),
            new Vector3(1.0001f, 0f, 0f),
            new Vector3(1f, 1f, 0f),
            new Vector3(-0.0001f, 1f, 0f),
        };
        var indices = new[] { 0, 1, 2, 3, 4, 5 };
        (Vector3[] welded, int[] remapped) = Engine_BuildingOccluders.WeldPositions(verts, indices);
        AssertThat(welded.Length).IsEqual(4);
        AssertThat(remapped.Length).IsEqual(6);
    }

    [TestCase]
    public void AutoLodNonDegenerateCountAndFinestFirstOrderAreSafe()
    {
        var verts = new[]
        {
            new Vector3(0f, 0f, 0f),
            new Vector3(1f, 0f, 0f),
            new Vector3(0f, 1f, 0f),
            new Vector3(0f, 0f, 0f),
        };
        var idx = new[] { 0, 1, 2, 0, 1, 3, 0, 0, 1 };
        AssertThat(Engine_MdlAutoLod.CountNonDegenerateTriangles(verts, idx)).IsEqual(1);
        string src = ReadGodotFile("src/Engine/mdl/Engine_MdlAutoLod.cs");
        AssertThat(src).Contains("for (int e = 0; e < errors.Length; e++)");
        AssertThat(src).Contains("level.Length <= 36");
    }

    [TestCase]
    public void AutoLodErrorsAndCutoffAdaptToSurfaceSizeAndVistaPagesRecordLods()
    {
        AssertThat(Engine_MdlAutoLod.ErrorsFor(true, 300).Length).IsEqual(3);
        AssertThat(Engine_MdlAutoLod.ErrorsFor(true, 900).Length).IsEqual(4);
        AssertThat(Engine_MdlAutoLod.ErrorsFor(true, 1500).Length).IsEqual(5);
        AssertThat(Engine_MdlAutoLod.MaxRetainedPercentFor(600)).IsEqual(70);
        AssertThat(Engine_MdlAutoLod.MaxRetainedPercentFor(2000)).IsEqual(85);

        string ehfPages = ReadGodotFile("src/Engine/level/terrain/Engine_EhfPages.cs");
        AssertThat(ehfPages).Contains("Engine_TerrainLod.For(");
        AssertThat(ehfPages).Contains("Engine_MdlSurfaceArrays.RecordLevels(");
    }

    [TestCase]
    public void ShadowProxyAndEntityPromotionBudgetPreventHitches()
    {
        AssertThat(Engine_ShadowProxy.AnyShadowsEnabled(false, false)).IsFalse();
        AssertThat(Engine_ShadowProxy.AnyShadowsEnabled(true, false)).IsTrue();
        AssertThat(Engine_ShadowProxy.AnyShadowsEnabled(false, true)).IsTrue();

        AssertThat(Refii.Game.GameEntities.MaxPromotionsPerWalk).IsEqual(24);
        AssertThat(Refii.Game.GameEntities.CanPromoteInWalk(0, 0.0)).IsTrue();
        AssertThat(Refii.Game.GameEntities.CanPromoteInWalk(23, 0.4)).IsTrue();
        AssertThat(Refii.Game.GameEntities.CanPromoteInWalk(24, 0.1)).IsFalse();
        AssertThat(Refii.Game.GameEntities.CanPromoteInWalk(4, 0.5)).IsFalse();
    }

    [TestCase]
    public void Revision26UpdatesUltraLowPopInDefaultsAndMigratesStaleEntityTuning()
    {
        IReadOnlyDictionary<string, string>? ultraLow = GraphicsPresets.Values(GraphicsPresets.UltraLow, SettingMetadata.DesktopForwardPlus);
        AssertThat(ultraLow).IsNotNull();
        AssertThat(ultraLow!["mesh_lod_pixels"]).IsEqual("1.5");
        AssertThat(ultraLow["anisotropic_filtering"]).IsEqual("4");
        AssertThat(ultraLow["prop_cull_distance_scale"]).IsEqual("0.7");
        AssertThat(ultraLow["terrain_lod_bias"]).IsEqual("1");
        AssertThat(ultraLow["tree_lod_bias"]).IsEqual("1");
        AssertThat(ultraLow["placed_light_limit"]).IsEqual("12");

        var values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            [GraphicsPresets.Key] = GraphicsPresets.UltraLow,
            [GraphicsPresets.RevisionKey] = "25",
            ["entity_still_reconcile_scale"] = "1",
            [Engine_EntityPropLevers.CellKey] = "8",
        };
        AssertThat(GraphicsPresets.Upgrade(values, SettingCapabilities.None)).IsTrue();
        AssertThat(values[GraphicsPresets.RevisionKey]).IsEqual(GraphicsPresets.Revision.ToString());
        AssertThat(values["entity_still_reconcile_scale"]).IsEqual("4");
        AssertThat(values[Engine_EntityPropLevers.CellKey]).IsEqual("24");
        AssertThat(values["mesh_lod_pixels"]).IsEqual("1.5");

        // User opt-out after reaching current revision is preserved.
        values[Engine_EntityPropLevers.CellKey] = "8";
        AssertThat(GraphicsPresets.Upgrade(values, SettingCapabilities.None)).IsFalse();
        AssertThat(values[Engine_EntityPropLevers.CellKey]).IsEqual("8");
    }

    [TestCase]
    public void WaterAndCloudsLowShadersStripScreenAndDepthCopies()
    {
        string waterSrc = ReadGodotFile("src/Engine/level/water/water.gdshader");
        AssertThat(waterSrc).Contains("#ifndef FABLE_WATER_LOW");
        AssertThat(waterSrc).Contains("#ifdef FABLE_WATER_LOW");

        string lowWater = Engine_WaterZenith.Compose(waterSrc, zenithOnce: true, lowQuality: true);
        AssertThat(lowWater).Contains("#define FABLE_WATER_ZENITH_VERTEX");
        AssertThat(lowWater).Contains("#define FABLE_WATER_LOW");

        string cloudsSrc = ReadGodotFile("src/Engine/level/environment/clouds.gdshader");
        AssertThat(cloudsSrc).Contains("#ifdef FABLE_CLOUDS_LOW");
    }

    [TestCase]
    public void HudRatePauseHelperPostFxHalosAndHdr2DWorkAsDesigned()
    {
        var noneState = new Refii.Ui.Engine_UiModel.PauseState(31u, 0u, 1u, 0u);
        var pauseRootState = new Refii.Ui.Engine_UiModel.PauseState(0u, 0u, 1u, 1u);
        var itemsState = new Refii.Ui.Engine_UiModel.PauseState(15u, 0u, 1u, 4u);
        var dialogState = new Refii.Ui.Engine_UiModel.PauseState(31u, 0u, 2u, 0u);

        AssertThat(Refii.Titles.Fable2.GameUi.IsPauseOrModalOpen(true, noneState)).IsFalse();
        AssertThat(Refii.Titles.Fable2.GameUi.IsPauseOrModalOpen(false, pauseRootState)).IsFalse();
        AssertThat(Refii.Titles.Fable2.GameUi.IsPauseOrModalOpen(true, pauseRootState)).IsTrue();
        AssertThat(Refii.Titles.Fable2.GameUi.IsPauseOrModalOpen(true, itemsState)).IsTrue();
        AssertThat(Refii.Titles.Fable2.GameUi.IsPauseOrModalOpen(false, itemsState)).IsTrue();
        AssertThat(Refii.Titles.Fable2.GameUi.IsPauseOrModalOpen(true, dialogState)).IsTrue();
        AssertThat(Refii.Titles.Fable2.GameUi.IsPauseOrModalOpen(true, null)).IsFalse();

        AssertThat(Engine_PostFxParams.AreHalosConsumed(postUnseen: false, bloomEnabled: true, ultraLowPost: false)).IsTrue();
        AssertThat(Engine_PostFxParams.AreHalosConsumed(postUnseen: false, bloomEnabled: true, ultraLowPost: true)).IsFalse();
        AssertThat(Engine_PostFxParams.AreHalosConsumed(postUnseen: false, bloomEnabled: false, ultraLowPost: false)).IsFalse();
        AssertThat(Engine_PostFxParams.AreHalosConsumed(postUnseen: true, bloomEnabled: true, ultraLowPost: false)).IsFalse();

        AssertThat(Refii.Game.GameWindowSettings.ResolveEffectiveHdr2D(false, false, 1.0f)).IsFalse();
        AssertThat(Refii.Game.GameWindowSettings.ResolveEffectiveHdr2D(false, true, 2.0f)).IsTrue();
        AssertThat(Refii.Game.GameWindowSettings.ResolveEffectiveHdr2D(true, false, 1.0f)).IsTrue();
    }

    [TestCase]
    public void Revision27SetsFxHardAllAndSdrHdr2DOnUltraLowAndMigratesLegacyKey()
    {
        IReadOnlyDictionary<string, string>? ultraLow = GraphicsPresets.Values(GraphicsPresets.UltraLow, SettingMetadata.DesktopForwardPlus);
        IReadOnlyDictionary<string, string>? balanced = GraphicsPresets.Values(GraphicsPresets.Balanced, SettingMetadata.DesktopForwardPlus);
        AssertThat(ultraLow![Refii.Fx.Engine_FxDepthReads.HardAllKey]).IsEqual("true");
        AssertThat(ultraLow["hdr_2d"]).IsEqual("false");
        AssertThat(balanced![Refii.Fx.Engine_FxDepthReads.HardAllKey]).IsEqual("false");
        AssertThat(balanced["hdr_2d"]).IsEqual("true");

        var legacyRev26 = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            [GraphicsPresets.Key] = GraphicsPresets.UltraLow,
            [GraphicsPresets.RevisionKey] = "26",
            [Refii.Fx.Engine_FxDepthReads.LegacyHardAllKey] = "false",
        };
        AssertThat(GraphicsPresets.Upgrade(legacyRev26, SettingMetadata.DesktopForwardPlus)).IsTrue();
        AssertThat(legacyRev26[GraphicsPresets.RevisionKey]).IsEqual(GraphicsPresets.Revision.ToString());
        AssertThat(legacyRev26.ContainsKey(Refii.Fx.Engine_FxDepthReads.LegacyHardAllKey)).IsFalse();
        AssertThat(legacyRev26[Refii.Fx.Engine_FxDepthReads.HardAllKey]).IsEqual("true");
        AssertThat(legacyRev26["hdr_2d"]).IsEqual("false");
    }

    [TestCase]
    public void BodyVariantShouldAbortUnrecordedMergeAndRevision29RaisesBalancedAndHighPresets()
    {
        AssertThat(Engine_BodyVariants.ShouldAbortUnrecordedMerge(UInt128.Zero, surfaceRecorded: false)).IsTrue();
        AssertThat(Engine_BodyVariants.ShouldAbortUnrecordedMerge(UInt128.Zero, surfaceRecorded: true)).IsFalse();
        AssertThat(Engine_BodyVariants.ShouldAbortUnrecordedMerge(UInt128.One, surfaceRecorded: false)).IsFalse();

        IReadOnlyDictionary<string, string>? balanced =
            GraphicsPresets.Values(GraphicsPresets.Balanced, SettingMetadata.DesktopForwardPlus);
        AssertThat(balanced!["anisotropic_filtering"]).IsEqual("8");
        AssertThat(balanced["debanding"]).IsEqual("true");
        AssertThat(balanced["placed_light_limit"]).IsEqual("32");

        var rev27Balanced = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            [GraphicsPresets.Key] = GraphicsPresets.Balanced,
            [GraphicsPresets.RevisionKey] = "27",
            ["anisotropic_filtering"] = "2",
        };
        AssertThat(GraphicsPresets.Upgrade(rev27Balanced, SettingMetadata.DesktopForwardPlus)).IsTrue();
        AssertThat(rev27Balanced[GraphicsPresets.RevisionKey]).IsEqual(GraphicsPresets.Revision.ToString());
        AssertThat(rev27Balanced["anisotropic_filtering"]).IsEqual("8");
    }
}
