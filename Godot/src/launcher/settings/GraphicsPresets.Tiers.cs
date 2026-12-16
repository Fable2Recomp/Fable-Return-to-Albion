using System;
using System.Collections.Generic;

namespace Refii.Launcher.Core;

public static partial class GraphicsPresets
{
    private static Dictionary<string, string> BuildForwardTier(
        string propDrawScale,
        string propCullScale,
        string propCullMinPixels,
        string meshLodPixels,
        string treeLodBias,
        string terrainLodBias,
        string treeHandoverScale,
        string treeBillboards,
        string treeBillboardStartScale,
        string treeCardLod,
        string treeCardFarLevels,
        string characterLodBias,
        string entityPropLodBias,
        string entityPropDistanceScale,
        string entityDrawDistanceScale,
        string sunShadowReachScale,
        string placedLightRange,
        string placedShadowRange,
        string bakedLightRange,
        string bakedShadowRange,
        string terrainAoResolution,
        string staticShadowResolution,
        string fxFreezeDistance,
        string decalFadeDistance,
        string animFacialDistance,
        string fxLightLimit,
        string screenSpaceAo,
        string propFarShadingMetres,
        string anisotropicFiltering,
        string bakedLightingQuality) =>
        new(StringComparer.Ordinal)
        {
            ["prop_draw_distance_scale"] = propDrawScale,
            ["prop_cull_distance_scale"] = propCullScale,
            ["prop_cull_min_pixels"] = propCullMinPixels,
            ["mesh_lod_pixels"] = meshLodPixels,
            ["tree_lod_bias"] = treeLodBias,
            ["terrain_lod_bias"] = terrainLodBias,
            [Refii.Level.Engine_TreeReach.TreeHandoverKey] = treeHandoverScale,
            [Refii.Level.Engine_TreeCards.Key] = treeBillboards,
            [Refii.Level.Engine_TreeCards.StartKey] = treeBillboardStartScale,
            ["tree_card_lod"] = treeCardLod,
            ["tree_card_far_levels"] = treeCardFarLevels,
            [Refii.Entities.Engine_CharacterLevers.LodBiasKey] = characterLodBias,
            [Refii.Entities.Engine_EntityPropLevers.LodBiasKey] = entityPropLodBias,
            [Refii.Entities.Engine_EntityPropLevers.DistanceKey] = entityPropDistanceScale,
            ["entity_draw_distance_scale"] = entityDrawDistanceScale,
            ["sun_shadow_reach_scale"] = sunShadowReachScale,
            ["placed_light_range"] = placedLightRange,
            ["placed_shadow_range"] = placedShadowRange,
            ["baked_light_range"] = bakedLightRange,
            ["baked_shadow_range"] = bakedShadowRange,
            ["terrain_ao_resolution"] = terrainAoResolution,
            ["static_shadow_resolution"] = staticShadowResolution,
            ["baked_lighting_quality"] = bakedLightingQuality,
            ["fx_freeze_distance"] = fxFreezeDistance,
            ["decal_fade_distance"] = decalFadeDistance,
            ["anim_facial_distance"] = animFacialDistance,
            [Refii.Fx.Engine_FxLightLimit.Key] = fxLightLimit,
            ["screen_space_ao"] = screenSpaceAo,
            ["prop_far_shading_metres"] = propFarShadingMetres,
            ["anisotropic_filtering"] = anisotropicFiltering,
        };

    private static IReadOnlyDictionary<string, string> ForwardTier(string preset) => preset switch
    {
        UltraLow => BuildForwardTier(
            propDrawScale: "0.75", propCullScale: "0.6", propCullMinPixels: "8", meshLodPixels: "2.5",
            treeLodBias: "0.5", terrainLodBias: "0.5", treeHandoverScale: "0.5",
            treeBillboards: "true", treeBillboardStartScale: "1", treeCardLod: "true", treeCardFarLevels: "true",
            characterLodBias: "0.5", entityPropLodBias: "0.5", entityPropDistanceScale: "0.6", entityDrawDistanceScale: "1",
            sunShadowReachScale: "0.5", placedLightRange: "35.0", placedShadowRange: "30.0",
            bakedLightRange: "90.0", bakedShadowRange: "30.0",
            terrainAoResolution: "2048", staticShadowResolution: "2048",
            fxFreezeDistance: "25", decalFadeDistance: "24", animFacialDistance: "6", fxLightLimit: "4",
            screenSpaceAo: "false", propFarShadingMetres: "25", anisotropicFiltering: "4",
            bakedLightingQuality: "low"),
        Low => BuildForwardTier(
            propDrawScale: "0.85", propCullScale: "0.75", propCullMinPixels: "6", meshLodPixels: "1.75",
            treeLodBias: "0.75", terrainLodBias: "0.75", treeHandoverScale: "0.75",
            treeBillboards: "true", treeBillboardStartScale: "1", treeCardLod: "true", treeCardFarLevels: "true",
            characterLodBias: "0.75", entityPropLodBias: "0.75", entityPropDistanceScale: "0.8", entityDrawDistanceScale: "1.25",
            sunShadowReachScale: "0.75", placedLightRange: "40.0", placedShadowRange: "30.0",
            bakedLightRange: "110.0", bakedShadowRange: "45.0",
            terrainAoResolution: "2048", staticShadowResolution: "2048",
            fxFreezeDistance: "35", decalFadeDistance: "40", animFacialDistance: "10", fxLightLimit: "8",
            screenSpaceAo: "false", propFarShadingMetres: "40", anisotropicFiltering: "8",
            bakedLightingQuality: "low"),
        Balanced => BuildForwardTier(
            propDrawScale: "1", propCullScale: "0.9", propCullMinPixels: "4", meshLodPixels: "1.15",
            treeLodBias: "1", terrainLodBias: "1", treeHandoverScale: "1",
            treeBillboards: "true", treeBillboardStartScale: "1.5", treeCardLod: "true", treeCardFarLevels: "false",
            characterLodBias: "1", entityPropLodBias: "1", entityPropDistanceScale: "1", entityDrawDistanceScale: "1.5",
            sunShadowReachScale: "1", placedLightRange: "50.0", placedShadowRange: "50.0",
            bakedLightRange: "150.0", bakedShadowRange: "60.0",
            terrainAoResolution: "4096", staticShadowResolution: "2048",
            fxFreezeDistance: "50", decalFadeDistance: "64", animFacialDistance: "15", fxLightLimit: "16",
            screenSpaceAo: "true", propFarShadingMetres: "0", anisotropicFiltering: "16",
            bakedLightingQuality: "medium"),
        High => BuildForwardTier(
            propDrawScale: "1.35", propCullScale: "1.05", propCullMinPixels: "2", meshLodPixels: "0.65",
            treeLodBias: "1.35", terrainLodBias: "1.5", treeHandoverScale: "1.4",
            treeBillboards: "false", treeBillboardStartScale: "1", treeCardLod: "false", treeCardFarLevels: "false",
            characterLodBias: "1.35", entityPropLodBias: "1.35", entityPropDistanceScale: "1.25", entityDrawDistanceScale: "2.25",
            sunShadowReachScale: "1.35", placedLightRange: "65.0", placedShadowRange: "60.0",
            bakedLightRange: "200.0", bakedShadowRange: "80.0",
            terrainAoResolution: "4096", staticShadowResolution: "4096",
            fxFreezeDistance: "90", decalFadeDistance: "100", animFacialDistance: "22", fxLightLimit: "32",
            screenSpaceAo: "true", propFarShadingMetres: "0", anisotropicFiltering: "16",
            bakedLightingQuality: "high"),
        Ultra => BuildForwardTier(
            propDrawScale: "1.65", propCullScale: "1.25", propCullMinPixels: "0", meshLodPixels: "0.4",
            treeLodBias: "1.75", terrainLodBias: "2", treeHandoverScale: "2",
            treeBillboards: "false", treeBillboardStartScale: "1", treeCardLod: "false", treeCardFarLevels: "false",
            characterLodBias: "1.75", entityPropLodBias: "1.75", entityPropDistanceScale: "1.5", entityDrawDistanceScale: "3",
            sunShadowReachScale: "1.75", placedLightRange: "80.0", placedShadowRange: "70.0",
            bakedLightRange: "260.0", bakedShadowRange: "110.0",
            terrainAoResolution: "8192", staticShadowResolution: "4096",
            fxFreezeDistance: "140", decalFadeDistance: "150", animFacialDistance: "32", fxLightLimit: "0",
            screenSpaceAo: "true", propFarShadingMetres: "0", anisotropicFiltering: "16",
            bakedLightingQuality: "ultra"),
        _ => throw new ArgumentOutOfRangeException(nameof(preset), preset, null),
    };

    private static Dictionary<string, string> BuildMobileTier(
        string propDrawScale,
        string propCullScale,
        string propCullMinPixels,
        string meshLodPixels,
        string treeLodBias,
        string terrainLodBias,
        string treeHandoverScale,
        string characterLodBias,
        string entityPropLodBias,
        string entityPropDistanceScale,
        string entityDrawDistanceScale,
        string clothDistanceScale,
        string farRigPoseHz,
        string poseFullRateMetres,
        string fxFreezeDistance,
        string decalFadeDistance,
        string animFacialDistance,
        string fxLightLimit,
        string propFarShadingMetres,
        string treeCardFarLevels,
        string bakedLightingQuality,
        string bakedLightRange,
        string bakedShadowRange) =>
        new(StringComparer.Ordinal)
        {
            ["prop_draw_distance_scale"] = propDrawScale,
            ["prop_cull_distance_scale"] = propCullScale,
            ["prop_cull_min_pixels"] = propCullMinPixels,
            ["mesh_lod_pixels"] = meshLodPixels,
            ["tree_lod_bias"] = treeLodBias,
            ["terrain_lod_bias"] = terrainLodBias,
            [Refii.Level.Engine_TreeReach.TreeHandoverKey] = treeHandoverScale,
            [Refii.Entities.Engine_CharacterLevers.LodBiasKey] = characterLodBias,
            [Refii.Entities.Engine_EntityPropLevers.LodBiasKey] = entityPropLodBias,
            [Refii.Entities.Engine_EntityPropLevers.DistanceKey] = entityPropDistanceScale,
            ["entity_draw_distance_scale"] = entityDrawDistanceScale,
            [Refii.Physics.Engine_ClothBody.DistanceScaleKey] = clothDistanceScale,
            ["far_rig_pose_hz"] = farRigPoseHz,
            [Refii.Game.GameEntities.PoseFullRateRadiusKey] = poseFullRateMetres,
            ["fx_freeze_distance"] = fxFreezeDistance,
            ["decal_fade_distance"] = decalFadeDistance,
            ["anim_facial_distance"] = animFacialDistance,
            [Refii.Fx.Engine_FxLightLimit.Key] = fxLightLimit,
            ["prop_far_shading_metres"] = propFarShadingMetres,
            ["tree_card_far_levels"] = treeCardFarLevels,
            ["baked_lighting_quality"] = bakedLightingQuality,
            ["baked_light_range"] = bakedLightRange,
            ["baked_shadow_range"] = bakedShadowRange,
        };

    private static IReadOnlyDictionary<string, string> MobileTier(string preset) => preset switch
    {
        UltraLow => BuildMobileTier(
            propDrawScale: "0.6", propCullScale: "0.45", propCullMinPixels: "10", meshLodPixels: "4",
            treeLodBias: "0.5", terrainLodBias: "0.5", treeHandoverScale: "0.5",
            characterLodBias: "0.5", entityPropLodBias: "0.5", entityPropDistanceScale: "0.5", entityDrawDistanceScale: "0.85",
            clothDistanceScale: "0.25", farRigPoseHz: "8", poseFullRateMetres: "12",
            fxFreezeDistance: "20", decalFadeDistance: "20", animFacialDistance: "4", fxLightLimit: "2",
            propFarShadingMetres: "20", treeCardFarLevels: "true", bakedLightingQuality: "low",
            bakedLightRange: "65.0", bakedShadowRange: "0.0"),
        Low => BuildMobileTier(
            propDrawScale: "0.75", propCullScale: "0.6", propCullMinPixels: "8", meshLodPixels: "3",
            treeLodBias: "0.6", terrainLodBias: "0.75", treeHandoverScale: "0.75",
            characterLodBias: "0.75", entityPropLodBias: "0.75", entityPropDistanceScale: "0.7", entityDrawDistanceScale: "1",
            clothDistanceScale: "0.5", farRigPoseHz: "10", poseFullRateMetres: "18",
            fxFreezeDistance: "30", decalFadeDistance: "32", animFacialDistance: "8", fxLightLimit: "4",
            propFarShadingMetres: "30", treeCardFarLevels: "true", bakedLightingQuality: "low",
            bakedLightRange: "80.0", bakedShadowRange: "25.0"),
        Balanced => BuildMobileTier(
            propDrawScale: "0.9", propCullScale: "0.8", propCullMinPixels: "6", meshLodPixels: "2",
            treeLodBias: "0.75", terrainLodBias: "1", treeHandoverScale: "1",
            characterLodBias: "1", entityPropLodBias: "1", entityPropDistanceScale: "0.9", entityDrawDistanceScale: "1",
            clothDistanceScale: "0.75", farRigPoseHz: "15", poseFullRateMetres: "25",
            fxFreezeDistance: "45", decalFadeDistance: "48", animFacialDistance: "12", fxLightLimit: "8",
            propFarShadingMetres: "45", treeCardFarLevels: "true", bakedLightingQuality: "medium",
            bakedLightRange: "100.0", bakedShadowRange: "40.0"),
        High => BuildMobileTier(
            propDrawScale: "1", propCullScale: "1", propCullMinPixels: "3", meshLodPixels: "1",
            treeLodBias: "1", terrainLodBias: "1.25", treeHandoverScale: "1.15",
            characterLodBias: "1", entityPropLodBias: "1", entityPropDistanceScale: "1", entityDrawDistanceScale: "1.25",
            clothDistanceScale: "1", farRigPoseHz: "15", poseFullRateMetres: "35",
            fxFreezeDistance: "65", decalFadeDistance: "72", animFacialDistance: "18", fxLightLimit: "16",
            propFarShadingMetres: "0", treeCardFarLevels: "false", bakedLightingQuality: "high",
            bakedLightRange: "130.0", bakedShadowRange: "55.0"),
        Ultra => BuildMobileTier(
            propDrawScale: "1.25", propCullScale: "1.15", propCullMinPixels: "1", meshLodPixels: "0.75",
            treeLodBias: "1.25", terrainLodBias: "1.5", treeHandoverScale: "1.35",
            characterLodBias: "1.25", entityPropLodBias: "1.25", entityPropDistanceScale: "1.25", entityDrawDistanceScale: "1.5",
            clothDistanceScale: "1.5", farRigPoseHz: "0", poseFullRateMetres: "0",
            fxFreezeDistance: "90", decalFadeDistance: "96", animFacialDistance: "24", fxLightLimit: "24",
            propFarShadingMetres: "0", treeCardFarLevels: "false", bakedLightingQuality: "ultra",
            bakedLightRange: "160.0", bakedShadowRange: "70.0"),
        _ => throw new ArgumentOutOfRangeException(nameof(preset), preset, null),
    };

    /// <summary>Populates shared distance, LOD, FX, and foliage tier keys on Android phone preset dictionaries.</summary>
    internal static void ApplyMobileTierTable(
        IDictionary<string, string> ultraLow,
        IDictionary<string, string> low,
        IDictionary<string, string> balanced,
        IDictionary<string, string> high,
        IDictionary<string, string> ultra)
    {
        foreach ((string key, string value) in MobileTier(UltraLow)) ultraLow[key] = value;
        foreach ((string key, string value) in MobileTier(Low)) low[key] = value;
        foreach ((string key, string value) in MobileTier(Balanced)) balanced[key] = value;
        foreach ((string key, string value) in MobileTier(High)) high[key] = value;
        foreach ((string key, string value) in MobileTier(Ultra)) ultra[key] = value;
    }

    private static IReadOnlyDictionary<string, string> Merge(
        IReadOnlyDictionary<string, string> first,
        IReadOnlyDictionary<string, string> second)
    {
        var merged = new Dictionary<string, string>(first, StringComparer.Ordinal);
        foreach ((string key, string value) in second)
        {
            merged[key] = value;
        }

        return merged;
    }

    /// <summary>All 45 cross-platform renamed keys plus legacy aliases migrated automatically without losing overrides.</summary>
    internal static readonly IReadOnlyDictionary<string, string> LegacyRenamedKeys =
        new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["android_body_merge_any_lods"] = Refii.Entities.Engine_BodyMerge.Key,
            ["android_character_cull_back"] = Refii.Models.Engine_CharacterCull.Key,
            ["android_character_far_lod_cm"] = Refii.Models.Engine_CharacterFarLods.Key,
            ["android_character_far_shading_metres"] = Refii.Entities.Engine_CharacterLevers.FarShadingKey,
            ["android_character_far_single_pass_metres"] = Refii.Entities.Engine_CharacterLevers.FarSinglePassKey,
            ["android_character_fragment_world"] = Refii.Models.Engine_CharacterShading.FragmentWorldKey,
            ["android_character_ground_ao"] = Refii.Models.Engine_CharacterShading.GroundAoKey,
            ["android_character_lite"] = Refii.Models.Engine_CharacterShading.LiteKey,
            ["android_character_lod_bias"] = Refii.Entities.Engine_CharacterLevers.LodBiasKey,
            ["android_character_normal_maps"] = Refii.Models.Engine_CharacterShading.NormalMapsKey,
            ["android_cloth_land_predraw"] = Refii.Physics.Engine_ClothLand.Key,
            ["android_composite_cache"] = Refii.Textures.Engine_CompositeCache.ConfigKey,
            ["android_compress_mesh_attributes"] = Refii.Models.Engine_MeshCompression.Key,
            ["android_debug_idle_quit_minutes"] = Refii.Game.GameDebugServer.IdleQuitMinutesKey,
            ["android_displacement_gate_log"] = Refii.Fx.Engine_DisplacementGate.LogKey,
            ["android_displacement_in_view"] = Refii.Fx.Engine_DisplacementGate.Key,
            ["android_displacement_rect"] = Refii.Fx.Engine_DisplacementRect.Key,
            ["android_entity_prop_distance_scale"] = Refii.Entities.Engine_EntityPropLevers.DistanceKey,
            ["android_entity_prop_lod_bias"] = Refii.Entities.Engine_EntityPropLevers.LodBiasKey,
            ["android_fur_max_shells"] = Refii.Models.Engine_FurShells.Key,
            ["android_fur_shell_lods"] = Refii.Models.Engine_FurShellLods.Key,
            ["android_fx_light_limit"] = Refii.Fx.Engine_FxLightLimit.Key,
            ["android_gc_load_ceiling_mb"] = Refii.Core.Engine_MemoryTier.CeilingKey,
            ["android_gc_nonblocking"] = Refii.Core.Engine_MemoryTier.NonBlockingKey,
            ["android_guest_short_sleeps"] = Refii.Core.Engine_GuestIdleWaits.ShortSleepsKey,
            ["android_guest_tick_wait_us"] = Refii.Core.Engine_GuestIdleWaits.TickWaitKey,
            ["android_guest_wait_check_ms"] = Refii.Core.Engine_GuestIdleWaits.WaitCheckKey,
            ["android_guest_yield_backoff"] = Refii.Core.Engine_GuestIdleWaits.YieldBackoffKey,
            ["android_idle_screen_minutes"] = Refii.Game.GameIdlePower.ScreenMinutesKey,
            ["android_interior_no_sun"] = Refii.Lighting.Engine_InteriorSun.Key,
            ["android_lean_modern"] = Refii.Lighting.Engine_LeanModern.Key,
            ["android_lean_modern_lamp_fade"] = Refii.Lighting.Engine_LeanModern.LampFadeKey,
            ["android_lean_modern_lamp_reach"] = Refii.Lighting.Engine_LeanModern.LampReachKey,
            ["android_lean_tree_streams"] = Refii.Models.Engine_MdlTreeStreams.LeanKey,
            ["android_loh_compaction"] = "loh_compaction",
            ["android_memory_release"] = Refii.Core.Engine_MemoryTier.Key,
            ["android_modern_ambient_fold"] = Refii.Lighting.Engine_ModernAmbientFold.Key,
            ["android_optimize_index_order"] = Refii.Models.Engine_MdlIndexOrder.Key,
            ["android_pipeline_warmup"] = Refii.Models.Engine_PipelineWarmup.ConfigKey,
            ["android_pose_full_rate_m"] = Refii.Game.GameEntities.PoseFullRateRadiusKey,
            ["android_rexnet_idle_wait_ms"] = Refii.Core.Engine_GuestIdleWaits.RexNetIdleKey,
            ["android_skip_intro_videos"] = Refii.Game.GameStartup.SkipVideosKey,
            ["android_skip_launcher"] = Refii.Launcher.LauncherApp.SkipLauncherKey,
            ["android_translucent_single_pass"] = Refii.Models.Engine_TranslucentPass.Key,
            ["android_water_zenith_once"] = Refii.Level.Engine_WaterZenith.Key,
            [Refii.Core.Engine_MemoryTier.LegacyLowRamModeKey] = Refii.Core.Engine_MemoryTier.LowRamModeKey,
            [Refii.Fx.Engine_FxDepthReads.LegacyHardAllKey] = Refii.Fx.Engine_FxDepthReads.HardAllKey,
        };

    /// <summary>Dead or retired keys stripped automatically from loaded configuration dictionaries.</summary>
    internal static readonly string[] RetiredDeadKeys =
    {
        "lighting_preset",
        "camera_invert_y",
        "entity_still_reconcile_scale",
        "android_entity_batches",
        "android_entity_batch_cell_metres",
        "android_guest_completion_ms",
        "android_particles_vertex_lit",
        "omni_shadow_mode",
        "android_modern_lighting",
        "baked_gi_dynamic_lights_entities_only",
    };

    /// <summary>
    /// Renames legacy keys without clobbering existing canonical values and strips dead/retired keys.
    /// </summary>
    public static bool MigrateRenamedAndRetiredKeys(IDictionary<string, string> values)
    {
        bool changed = false;
        foreach ((string oldKey, string newKey) in LegacyRenamedKeys)
        {
            if (!values.TryGetValue(oldKey, out string? oldVal))
            {
                continue;
            }

            if (!values.ContainsKey(newKey))
            {
                values[newKey] = oldVal;
            }

            values.Remove(oldKey);
            changed = true;
        }

        foreach (string deadKey in RetiredDeadKeys)
        {
            if (values.Remove(deadKey))
            {
                changed = true;
            }
        }

        return changed;
    }
}
