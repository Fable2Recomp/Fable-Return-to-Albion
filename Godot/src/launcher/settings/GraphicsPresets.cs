using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Refii.AndroidRuntime;

namespace Refii.Launcher.Core;

/// <summary>
/// Unified 5-tier graphics presets (<c>graphics_preset</c>) shared across desktop (Forward+ &amp;
/// Mobile) and mobile/handheld builds.
/// </summary>
/// <remarks>
/// Captures only visual-quality and GPU-budget trade-offs (<c>ultra_low</c>, <c>low</c>,
/// <c>balanced</c>, <c>high</c>, <c>ultra</c>, plus <c>custom</c>); lossless optimizations default ON
/// across the engine and are intentionally omitted from preset dictionaries. Automatically adapts
/// member keys to active capabilities (<see cref="SettingMetadata.ActiveCapabilities"/>) while
/// leaving the user's Look (<c>lighting_model</c>, <c>materials_modernized</c>,
/// <c>modern_tone_curve</c>), <c>texture_upscaling_enabled</c>, <c>hdr_output</c>, and
/// <c>bloom_scale</c> untouched.
/// </remarks>
public static class GraphicsPresets
{
    /// <summary>The <c>refii.toml</c> key storing the selected unified graphics preset.</summary>
    public const string Key = "graphics_preset";

    /// <summary>The <c>refii.toml</c> key recording which preset revision wrote the current values.</summary>
    public const string RevisionKey = "graphics_preset_revision";

    /// <summary>Legacy desktop preset key migrated automatically by <see cref="Upgrade"/>.</summary>
    public const string LegacyDesktopKey = "performance_preset";

    /// <summary>Legacy desktop preset revision key removed on <see cref="Upgrade"/>.</summary>
    public const string LegacyDesktopRevisionKey = "performance_preset_revision";

    /// <summary>Current unified revision (above legacy desktop rev 6 and legacy Android rev 21).</summary>
    public const int Revision = 33;

    private const int LowRamTierRevision = 21;
    private const int PromotedLosslessDefaultsRevision = 24;
    private const int UltraLowPopInAndEntityTuningRevision = 26;
    private const int UltraLowDepthCopyAndHdr2DRevision = 27;

    private static readonly (string Key, string LegacyDefault)[] PromotedLosslessDefaults =
    {
        // Cross-platform lossless optimizations promoted to on/auto/all by default (revs 22-23).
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
        // Capability-gated (MobileRenderer / Touch / AndroidOs) promoted lossless defaults.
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

    /// <summary>Default mobile/touch frame cap set beside the preset on first run.</summary>
    public const string TouchFrameCap = "30";

    /// <summary>Lowest-cost preset using the <c>ultra_low</c> shader variant (formerly <c>android_low</c>).</summary>
    public const string UltraLow = "ultra_low";

    /// <summary>Performance-focused preset using <c>lite</c> shaders and reduced shadows/foliage.</summary>
    public const string Low = "low";

    /// <summary>Default cross-platform preset targeting smooth 60 FPS desktop / 30 FPS mobile play.</summary>
    public const string Balanced = "balanced";

    /// <summary>High-fidelity preset (native scale, SDFGI/SMAA on Forward+; 67% &amp; 120 m shadows on Mobile).</summary>
    public const string High = "high";

    /// <summary>Maximum-fidelity preset.</summary>
    public const string Ultra = "ultra";

    /// <summary>Read-only preset state when any member setting differs from all named presets.</summary>
    public const string Custom = "custom";

    /// <summary>First-install default preset on all platforms unless downgraded for low-end mobile GPUs/RAM.</summary>
    public const string DefaultPreset = Balanced;

    /// <summary>Ordered named presets from lowest GPU cost to highest fidelity.</summary>
    public static readonly IReadOnlyList<string> Order = [UltraLow, Low, Balanced, High, Ultra];

    // Legacy Android stored names (revisions 1..21) and retired low_lean.
    private const string LegacyAndroidLow = "android_low";
    private const string LegacyAndroidLowLean = "android_low_lean";
    private const string LegacyAndroidMedium = "android_mid";
    private const string LegacyAndroidBalanced = "android";
    private const string LegacyAndroidHigh = "android_high";

    private static readonly IReadOnlyDictionary<string, string> ForwardBalanced =
        new Dictionary<string, string>(StringComparer.Ordinal)
        {
            [Refii.Models.Engine_ShaderVariant.Key] = "full",
            [Refii.Models.Engine_ShaderSpecialisation.ShadowlessKey] = "false",
            [Refii.Models.Engine_ShaderVariant.NormalMapsKey] = "full",
            [Refii.Models.Engine_FlatLeaves.Key] = "false",
            [Refii.Models.Engine_FlatCutouts.Key] = "false",
            [Refii.Models.Engine_FlatCutouts.SwayingKey] = "false",
            [Refii.Models.Engine_VertexLitProps.Key] = "false",
            [Refii.Models.Engine_VertexLitProps.NoSpecularKey] = "false",
            [Refii.Models.Engine_ShaderVariant.WorldVertexKey] = "false",
            [Refii.Models.Engine_ShaderVariant.HalfPrecisionLightingKey] = "false",
            [Refii.Models.Engine_LeanVaryings.MediumpKey] = "false",
            [Refii.Models.Engine_GroundShading.Key] = Refii.Models.Engine_GroundShading.Near,
            [Refii.Level.Engine_AtmosphereExtinctionLut.FogKey] = Refii.Level.Engine_AtmosphereExtinctionLut.FogDefault,
            [Refii.Lighting.Engine_LeanModern.Key] = "false",
            [Refii.Models.Engine_ShaderSpecialisation.TerrainMaxLayersKey] = "0",
            [Refii.Models.Engine_ShaderSpecialisation.TerrainMinWeightKey] = "0",
            [Refii.Models.Engine_ShaderSpecialisation.TerrainCliffSharpnessKey] = "0",
            [Refii.Models.Engine_ShaderSpecialisation.TerrainTrilinearKey] = "false",
            [Refii.Models.Engine_ShaderSpecialisation.TerrainVertexFogKey] = "false",
            [Refii.Models.Engine_ShaderVariant.FoldModernModelKey] = "false",
            [Refii.Models.Engine_LeanVaryings.PropFragmentWorldKey] = "false",
            [Refii.Models.Engine_LeanVaryings.PackLightmapUvKey] = "false",
            [Refii.Models.Engine_CharacterShading.LiteKey] = "false",
            [Refii.Models.Engine_CharacterCull.Key] = "false",
            [Refii.Models.Engine_CharacterShading.NormalMapsKey] = "full",
            [Refii.Models.Engine_CharacterShading.GroundAoKey] = "near",
            [Refii.Models.Engine_CharacterFarLods.Key] = "0",
            [Refii.Models.Engine_TranslucentPass.Key] = "false",
            [Refii.Entities.Engine_CharacterLevers.LodBiasKey] = "1",
            [Refii.Entities.Engine_CharacterLevers.FarShadingKey] = "0",
            [Refii.Entities.Engine_CharacterLevers.FarSinglePassKey] = "25",
            ["far_rig_pose_hz"] = "15",
            [Refii.Game.GameEntities.PoseFullRateRadiusKey] = "28",
            [Refii.Entities.Engine_EntityPropLevers.BatchesKey] = Refii.Entities.Engine_EntityPropLevers.Auto,
            [Refii.Entities.Engine_EntityPropLevers.LodBiasKey] = "1",
            [Refii.Entities.Engine_EntityPropLevers.DistanceKey] = "1",
            [Refii.Models.Engine_FurShells.Key] = "0",
            [Refii.Models.Engine_FurShellLods.Key] = "true",
            ["fur_quality"] = "balanced",
            ["glass_quality"] = "balanced",
            ["render_scaler"] = "bilinear",
            ["fsr_quality"] = "custom",
            ["render_scale_percent"] = "100",
            ["hdr_2d"] = "true",
            ["screen_space_aa"] = "fxaa",
            [Refii.Fx.Engine_FxDepthReads.HardAllKey] = "false",
            ["sdfgi_enabled"] = "false",
            ["gi_half_resolution"] = "true",
            ["volumetric_fog"] = "true",
            ["water_quality"] = "balanced",
            ["sun_shadows"] = "true",
            ["sun_shadow_map"] = "2048",
            ["sun_shadow_splits"] = "4",
            ["sun_shadow_filter"] = "2",
            ["sun_shadow_distance"] = "120",
            ["sun_shadow_reach_scale"] = "1",
            ["tree_shadow_reach"] = "stated",
            ["placed_light_limit"] = "32",
            ["placed_light_shadows"] = "true",
            ["placed_shadow_limit"] = "2",
            ["lighting_preset"] = "balanced",
            ["placed_light_range"] = "65.0",
            ["placed_shadow_range"] = "50.0",
            ["terrain_ao_resolution"] = "4096",
            ["static_shadow_resolution"] = "2048",
            ["texture_orm_height_enabled"] = "true",
            ["terrain_normal_maps"] = "true",
            ["anisotropic_filtering"] = "4",
            ["debanding"] = "true",
            [Refii.Level.Engine_TreeCards.Key] = "false",
            [Refii.Level.Engine_TreeCards.StartKey] = "1",
            ["tree_card_lod"] = "true",
            [Refii.Models.Engine_TreeCardLods.ClusterKey] = "true",
            [Refii.Models.Engine_TreeCardLods.TrunkKey] = "true",
            [Refii.Level.Engine_TreeReach.TreeHandoverKey] = "1",
            [Refii.Level.Engine_TreeSwayFar.Key] = "0",
            ["mesh_lod_pixels"] = "1.25",
            [Refii.Models.Engine_MeshCompression.Key] = "false",
            [Refii.Models.Engine_MdlAutoLod.SkinnedKey] = "false",
            ["tree_lod_bias"] = "1",
            ["terrain_lod_bias"] = "1",
            ["prop_cull_distance_scale"] = "0.85",
            ["entity_draw_distance_scale"] = "1.5",
            [Refii.Level.Engine_LevelProps.FoliageDensityKey] = "1",
            [Refii.Level.Engine_LevelProps.FoliageCellKey] = "0",
            [Refii.Physics.Engine_ClothBody.DistanceScaleKey] = "1.25",
            ["corpse_lifetime_seconds"] = "45",
        };

    private static readonly IReadOnlyDictionary<string, string> ForwardUltraLow =
        WithOverrides(ForwardBalanced, new Dictionary<string, string>(StringComparer.Ordinal)
        {
            [Refii.Models.Engine_ShaderVariant.Key] = "ultra_low",
            [Refii.Models.Engine_ShaderSpecialisation.ShadowlessKey] = "true",
            [Refii.Models.Engine_ShaderVariant.NormalMapsKey] = "off",
            [Refii.Models.Engine_FlatLeaves.Key] = "true",
            [Refii.Models.Engine_FlatCutouts.Key] = "true",
            [Refii.Models.Engine_FlatCutouts.SwayingKey] = "true",
            [Refii.Models.Engine_VertexLitProps.Key] = "false",
            [Refii.Models.Engine_VertexLitProps.NoSpecularKey] = "true",
            [Refii.Models.Engine_ShaderVariant.WorldVertexKey] = "true",
            [Refii.Models.Engine_ShaderVariant.HalfPrecisionLightingKey] = "true",
            [Refii.Models.Engine_LeanVaryings.MediumpKey] = "true",
            [Refii.Models.Engine_GroundShading.Key] = Refii.Models.Engine_GroundShading.Near,
            [Refii.Level.Engine_AtmosphereExtinctionLut.FogKey] = "table",
            [Refii.Lighting.Engine_LeanModern.Key] = "true",
            [Refii.Models.Engine_ShaderSpecialisation.TerrainMaxLayersKey] = "2",
            [Refii.Models.Engine_ShaderSpecialisation.TerrainMinWeightKey] = "0.12",
            [Refii.Models.Engine_ShaderSpecialisation.TerrainCliffSharpnessKey] = "0.25",
            [Refii.Models.Engine_ShaderSpecialisation.TerrainTrilinearKey] = "true",
            [Refii.Models.Engine_ShaderSpecialisation.TerrainVertexFogKey] = "true",
            [Refii.Models.Engine_ShaderVariant.FoldModernModelKey] = "true",
            [Refii.Models.Engine_LeanVaryings.PropFragmentWorldKey] = "true",
            [Refii.Models.Engine_LeanVaryings.PackLightmapUvKey] = "true",
            [Refii.Models.Engine_CharacterShading.LiteKey] = "true",
            [Refii.Models.Engine_CharacterCull.Key] = "true",
            [Refii.Models.Engine_CharacterShading.NormalMapsKey] = "fast",
            [Refii.Models.Engine_CharacterShading.GroundAoKey] = "near",
            [Refii.Models.Engine_CharacterFarLods.Key] = "4",
            [Refii.Models.Engine_TranslucentPass.Key] = "true",
            [Refii.Entities.Engine_CharacterLevers.LodBiasKey] = "0.5",
            [Refii.Entities.Engine_CharacterLevers.FarShadingKey] = "12",
            [Refii.Entities.Engine_CharacterLevers.FarSinglePassKey] = "15",
            ["far_rig_pose_hz"] = "10",
            [Refii.Game.GameEntities.PoseFullRateRadiusKey] = "15",
            [Refii.Entities.Engine_EntityPropLevers.BatchesKey] = Refii.Entities.Engine_EntityPropLevers.Cells,
            [Refii.Entities.Engine_EntityPropLevers.LodBiasKey] = "0.5",
            [Refii.Entities.Engine_EntityPropLevers.DistanceKey] = "0.6",
            [Refii.Models.Engine_FurShells.Key] = "2",
            [Refii.Models.Engine_FurShellLods.Key] = "true",
            ["fur_quality"] = "low",
            ["hdr_2d"] = "false",
            ["screen_space_aa"] = "off",
            [Refii.Fx.Engine_FxDepthReads.HardAllKey] = "true",
            ["volumetric_fog"] = "false",
            ["water_quality"] = "low",
            ["fur_quality"] = "low",
            ["glass_quality"] = "low",
            ["sun_shadows"] = "false",
            ["sun_shadow_splits"] = "2",
            ["sun_shadow_filter"] = "2",
            ["sun_shadow_distance"] = "0",
            ["sun_shadow_reach_scale"] = "0.5",
            ["placed_light_limit"] = "12",
            ["placed_light_shadows"] = "false",
            ["placed_shadow_limit"] = "1",
            ["lighting_preset"] = "performance",
            ["placed_light_range"] = "45.0",
            ["placed_shadow_range"] = "30.0",
            ["terrain_ao_resolution"] = "2048",
            ["texture_orm_height_enabled"] = "false",
            ["terrain_normal_maps"] = "false",
            ["anisotropic_filtering"] = "4",
            ["debanding"] = "false",
            [Refii.Level.Engine_TreeCards.Key] = "true",
            [Refii.Models.Engine_TreeCardLods.ClusterKey] = "true",
            [Refii.Models.Engine_TreeCardLods.TrunkKey] = "true",
            [Refii.Level.Engine_TreeReach.TreeHandoverKey] = "0.5",
            [Refii.Level.Engine_TreeSwayFar.Key] = "150",
            ["mesh_lod_pixels"] = "1.5",
            [Refii.Models.Engine_MeshCompression.Key] = "true",
            [Refii.Models.Engine_MdlAutoLod.SkinnedKey] = "true",
            ["tree_lod_bias"] = "1",
            ["terrain_lod_bias"] = "1",
            ["prop_cull_distance_scale"] = "0.7",
            ["entity_draw_distance_scale"] = "1",
            [Refii.Level.Engine_LevelProps.FoliageDensityKey] = "0.25",
            [Refii.Level.Engine_LevelProps.FoliageCellKey] = "16",
            [Refii.Physics.Engine_ClothBody.DistanceScaleKey] = "0.5",
            ["corpse_lifetime_seconds"] = "0",
        });

    private static readonly IReadOnlyDictionary<string, string> ForwardLow =
        WithOverrides(ForwardBalanced, new Dictionary<string, string>(StringComparer.Ordinal)
        {
            [Refii.Models.Engine_ShaderVariant.Key] = "lite",
            ["volumetric_fog"] = "false",
            ["water_quality"] = "low",
            ["fur_quality"] = "low",
            ["glass_quality"] = "low",
            ["sun_shadow_splits"] = "2",
            ["sun_shadow_filter"] = "2",
            ["sun_shadow_distance"] = "100",
            ["placed_light_limit"] = "16",
            ["placed_shadow_limit"] = "1",
            ["lighting_preset"] = "performance",
            ["placed_light_range"] = "45.0",
            ["placed_shadow_range"] = "30.0",
            ["terrain_ao_resolution"] = "2048",
            ["texture_orm_height_enabled"] = "false",
            ["anisotropic_filtering"] = "4",
            ["debanding"] = "false",
            [Refii.Level.Engine_TreeCards.Key] = "true",
            [Refii.Models.Engine_TreeCardLods.ClusterKey] = "true",
            [Refii.Models.Engine_TreeCardLods.TrunkKey] = "true",
            ["mesh_lod_pixels"] = "2",
            [Refii.Models.Engine_MeshCompression.Key] = "true",
            [Refii.Models.Engine_MdlAutoLod.SkinnedKey] = "true",
            ["prop_cull_distance_scale"] = "0.65",
            ["entity_draw_distance_scale"] = "1",
            [Refii.Level.Engine_LevelProps.FoliageDensityKey] = "0.75",
            [Refii.Physics.Engine_ClothBody.DistanceScaleKey] = "0.75",
            ["corpse_lifetime_seconds"] = "10",
        });

    private static readonly IReadOnlyDictionary<string, string> ForwardHigh =
        WithOverrides(ForwardBalanced, new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["screen_space_aa"] = "smaa",
            ["sdfgi_enabled"] = "true",
            ["water_quality"] = "high",
            ["fur_quality"] = "high",
            ["glass_quality"] = "high",
            ["sun_shadow_map"] = "4096",
            ["sun_shadow_filter"] = "4",
            ["sun_shadow_distance"] = "200",
            [Refii.Entities.Engine_CharacterLevers.FarSinglePassKey] = "0",
            ["far_rig_pose_hz"] = "0",
            [Refii.Game.GameEntities.PoseFullRateRadiusKey] = "0",
            [Refii.Models.Engine_FurShells.Key] = "0",
            [Refii.Models.Engine_FurShellLods.Key] = "false",
            ["tree_shadow_reach"] = "full",
            ["placed_light_limit"] = "48",
            ["placed_shadow_limit"] = "4",
            ["anisotropic_filtering"] = "16",
            ["debanding"] = "true",
            ["tree_card_lod"] = "false",
            ["mesh_lod_pixels"] = "1",
            ["prop_cull_distance_scale"] = "1",
            ["entity_draw_distance_scale"] = "2",
            [Refii.Physics.Engine_ClothBody.DistanceScaleKey] = "2",
            ["corpse_lifetime_seconds"] = "120",
        });

    private static readonly IReadOnlyDictionary<string, string> ForwardUltra =
        WithOverrides(ForwardHigh, new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["gi_half_resolution"] = "false",
            ["water_quality"] = "ultra",
            ["fur_quality"] = "ultra",
            ["glass_quality"] = "ultra",
            ["sun_shadow_map"] = "8192",
            ["sun_shadow_filter"] = "5",
            ["sun_shadow_distance"] = "250",
            ["placed_light_limit"] = "0",
            ["placed_shadow_limit"] = "8",
            ["lighting_preset"] = "quality",
            ["placed_light_range"] = "85.0",
            ["placed_shadow_range"] = "70.0",
            ["terrain_ao_resolution"] = "8192",
            ["static_shadow_resolution"] = "4096",
            ["anisotropic_filtering"] = "16",
            ["mesh_lod_pixels"] = "0.75",
            ["prop_cull_distance_scale"] = "1.25",
            ["entity_draw_distance_scale"] = "2.5",
            [Refii.Physics.Engine_ClothBody.DistanceScaleKey] = "3",
            ["corpse_lifetime_seconds"] = "300",
        });

    private static readonly IReadOnlyDictionary<string, string> MobileBalancedBase =
        new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["render_scale_percent"] = "50",
            ["hdr_2d"] = "false",
            [Refii.Models.Engine_ShaderVariant.Key] = "lite",
            ["water_quality"] = "low",
            ["fur_quality"] = "low",
            ["glass_quality"] = "low",
            ["anisotropic_filtering"] = "2",
            ["entity_draw_distance_scale"] = "1",
            ["corpse_lifetime_seconds"] = "20",
            ["tree_shadow_reach"] = "stated",
            ["mesh_lod_pixels"] = "2",
            ["tree_lod_bias"] = "0.75",
            ["terrain_lod_bias"] = "1",
            [Refii.Level.Engine_TreeSwayFar.Key] = "150",
            ["prop_cull_distance_scale"] = "0.5",
            [Refii.Level.Engine_LevelProps.FoliageDensityKey] = "0.75",
            [Refii.Level.Engine_LevelProps.FoliageCellKey] = "0",
            ["terrain_normal_maps"] = "false",
            ["sun_shadows"] = "false",
            ["sun_shadow_distance"] = "80",
            ["sun_shadow_reach_scale"] = "0.5",
            ["sun_shadow_map"] = "2048",
            ["sun_shadow_filter"] = "2",
            [Refii.Models.Engine_ShaderSpecialisation.ShadowlessKey] = "false",
            ["placed_light_limit"] = "16",
            ["placed_light_shadows"] = "false",
            ["placed_light_range"] = "45.0",
            ["placed_shadow_range"] = "30.0",
            ["tree_card_lod"] = "true",
            [Refii.Models.Engine_TreeCardLods.ClusterKey] = "true",
            [Refii.Models.Engine_TreeCardLods.TrunkKey] = "true",
            [Refii.Level.Engine_TreeReach.TreeHandoverKey] = "1",
            [Refii.Level.Engine_TreeCards.Key] = "true",
            [Refii.Level.Engine_TreeCards.StartKey] = "1",
            [Refii.Models.Engine_ShaderVariant.WorldVertexKey] = "false",
            [Refii.Models.Engine_ShaderVariant.NormalMapsKey] = "full",
            [Refii.Models.Engine_FlatLeaves.Key] = "false",
            [Refii.Models.Engine_VertexLitProps.Key] = "false",
            [Refii.Models.Engine_VertexLitProps.NoSpecularKey] = "false",
            [Refii.Models.Engine_FlatCutouts.Key] = "false",
            [Refii.Models.Engine_MobileCutoutPrepass.Key] = "false",
            [Refii.Lighting.Engine_LeanModern.Key] = "true",
            [Refii.Fx.Engine_FxDepthReads.HardAllKey] = "false",
            [Refii.Models.Engine_ShaderSpecialisation.TerrainMaxLayersKey] = "0",
            [Refii.Models.Engine_ShaderSpecialisation.TerrainMinWeightKey] = "0",
            [Refii.Models.Engine_ShaderSpecialisation.TerrainCliffSharpnessKey] = "0",
            [Refii.Models.Engine_ShaderSpecialisation.TerrainTrilinearKey] = "false",
            [Refii.Models.Engine_ShaderSpecialisation.TerrainVertexFogKey] = "false",
            [Refii.Level.Engine_AtmosphereExtinctionLut.FogKey] = Refii.Level.Engine_AtmosphereExtinctionLut.FogDefault,
            [Refii.Models.Engine_GroundShading.Key] = Refii.Models.Engine_GroundShading.Default,
            [Refii.Models.Engine_LeanVaryings.PropFragmentWorldKey] = "false",
            [Refii.Models.Engine_LeanVaryings.PackLightmapUvKey] = "false",
            [Refii.Models.Engine_ShaderVariant.FoldModernModelKey] = "false",
        };

    private static readonly IReadOnlyDictionary<string, string> MobileUltraLowBase =
        WithOverrides(MobileBalancedBase, new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["render_scale_percent"] = "40",
            [Refii.Models.Engine_ShaderVariant.Key] = "ultra_low",
            ["sun_shadow_distance"] = "0",
            ["placed_light_limit"] = "4",
            ["prop_cull_distance_scale"] = "0.4",
            ["mesh_lod_pixels"] = "4",
            ["corpse_lifetime_seconds"] = "0",
            [Refii.Models.Engine_ShaderSpecialisation.ShadowlessKey] = "true",
            ["tree_lod_bias"] = "0.5",
            ["terrain_lod_bias"] = "0.5",
            [Refii.Level.Engine_LevelProps.FoliageDensityKey] = "0.25",
            [Refii.Level.Engine_LevelProps.FoliageCellKey] = "16",
            [Refii.Models.Engine_ShaderVariant.WorldVertexKey] = "true",
            [Refii.Models.Engine_ShaderVariant.NormalMapsKey] = "off",
            [Refii.Models.Engine_FlatLeaves.Key] = "true",
            [Refii.Level.Engine_TreeReach.TreeHandoverKey] = "0.5",
            [Refii.Models.Engine_VertexLitProps.Key] = "true",
            [Refii.Models.Engine_VertexLitProps.NoSpecularKey] = "true",
            [Refii.Models.Engine_FlatCutouts.Key] = "true",
            [Refii.Models.Engine_ShaderSpecialisation.TerrainMaxLayersKey] = "2",
            [Refii.Models.Engine_ShaderSpecialisation.TerrainMinWeightKey] = "0.12",
            [Refii.Models.Engine_ShaderSpecialisation.TerrainCliffSharpnessKey] = "0.25",
            [Refii.Models.Engine_ShaderSpecialisation.TerrainTrilinearKey] = "true",
            [Refii.Models.Engine_ShaderSpecialisation.TerrainVertexFogKey] = "true",
            [Refii.Level.Engine_AtmosphereExtinctionLut.FogKey] = "table",
            [Refii.Models.Engine_ShaderVariant.FoldModernModelKey] = "true",
            [Refii.Models.Engine_LeanVaryings.PropFragmentWorldKey] = "true",
            [Refii.Models.Engine_LeanVaryings.PackLightmapUvKey] = "true",
            [Refii.Models.Engine_GroundShading.Key] = Refii.Models.Engine_GroundShading.Near,
            [Refii.Fx.Engine_FxDepthReads.HardAllKey] = "true",
        });

    private static readonly IReadOnlyDictionary<string, string> MobileLowBase =
        WithOverrides(MobileBalancedBase, new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["render_scale_percent"] = "45",
            ["sun_shadow_distance"] = "0",
            [Refii.Models.Engine_ShaderSpecialisation.ShadowlessKey] = "true",
            ["placed_light_limit"] = "8",
            ["mesh_lod_pixels"] = "3",
            ["corpse_lifetime_seconds"] = "10",
            ["tree_lod_bias"] = "0.5",
            ["terrain_lod_bias"] = "0.75",
            [Refii.Models.Engine_FlatCutouts.Key] = "true",
            [Refii.Models.Engine_MobileCutoutPrepass.Key] = "true",
        });

    private static readonly IReadOnlyDictionary<string, string> MobileHighBase =
        WithOverrides(MobileBalancedBase, new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["render_scale_percent"] = "67",
            ["water_quality"] = "balanced",
            ["fur_quality"] = "balanced",
            ["glass_quality"] = "balanced",
            ["anisotropic_filtering"] = "4",
            [Refii.Level.Engine_TreeCards.StartKey] = "3",
            [Refii.Models.Engine_TreeCardLods.ClusterKey] = "false",
            [Refii.Models.Engine_TreeCardLods.TrunkKey] = "false",
            ["mesh_lod_pixels"] = "1",
            ["prop_cull_distance_scale"] = "1",
            ["corpse_lifetime_seconds"] = "45",
            ["sun_shadow_distance"] = "120",
            ["sun_shadow_reach_scale"] = "1",
            ["sun_shadow_filter"] = "3",
            ["placed_light_limit"] = "32",
            ["placed_light_range"] = "65.0",
            ["tree_lod_bias"] = "1",
            [Refii.Level.Engine_LevelProps.FoliageDensityKey] = "1",
            [Refii.Level.Engine_TreeSwayFar.Key] = "0",
            ["terrain_normal_maps"] = "true",
        });

    private static readonly IReadOnlyDictionary<string, string> MobileUltraBase =
        WithOverrides(MobileHighBase, new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["render_scale_percent"] = "85",
            [Refii.Models.Engine_ShaderVariant.Key] = "full",
            ["hdr_2d"] = "true",
            ["water_quality"] = "high",
            ["fur_quality"] = "high",
            ["glass_quality"] = "high",
            ["anisotropic_filtering"] = "8",
            ["sun_shadows"] = "true",
            ["sun_shadow_distance"] = "200",
            ["sun_shadow_map"] = "4096",
            ["tree_shadow_reach"] = "full",
            [Refii.Level.Engine_TreeCards.Key] = "false",
            ["tree_card_lod"] = "false",
            ["entity_draw_distance_scale"] = "1.5",
            ["corpse_lifetime_seconds"] = "120",
        });

    private static readonly IReadOnlyDictionary<string, string> TouchBalanced = WithExtra(MobileBalancedBase, Refii.Game.GameCanvasResolution.Key, "false");
    private static readonly IReadOnlyDictionary<string, string> TouchUltraLow = WithExtra(MobileUltraLowBase, Refii.Game.GameCanvasResolution.Key, "true");
    private static readonly IReadOnlyDictionary<string, string> TouchLow = WithExtra(MobileLowBase, Refii.Game.GameCanvasResolution.Key, "false");
    private static readonly IReadOnlyDictionary<string, string> TouchHigh = WithExtra(MobileHighBase, Refii.Game.GameCanvasResolution.Key, "false");
    private static readonly IReadOnlyDictionary<string, string> TouchUltra = WithExtra(MobileUltraBase, Refii.Game.GameCanvasResolution.Key, "false");

    /// <summary>Normalizes a stored or legacy preset name (<c>android_low</c>, <c>android_mid</c>, etc.) to canonical spelling.</summary>
    public static string Canonical(string? preset)
    {
        string name = (preset ?? string.Empty).Trim().Trim('"').ToLowerInvariant();
        return name switch
        {
            LegacyAndroidLow or LegacyAndroidLowLean => UltraLow,
            LegacyAndroidMedium => Low,
            LegacyAndroidBalanced => Balanced,
            LegacyAndroidHigh => High,
            _ => name,
        };
    }

    /// <summary>Every CVar key governed by the active capability profile's presets.</summary>
    public static IReadOnlyCollection<string> Members => MembersFor(SettingMetadata.ActiveCapabilities);

    /// <summary>Every CVar key governed by presets under <paramref name="capabilities"/>.</summary>
    public static IReadOnlyCollection<string> MembersFor(SettingCapabilities capabilities) =>
        (IReadOnlyCollection<string>)Values(Balanced, capabilities)!.Keys;

    /// <summary>Human-readable display label for <paramref name="preset"/>.</summary>
    public static string Label(string? preset) => Canonical(preset) switch
    {
        UltraLow => "Ultra Low",
        Low => "Low",
        Balanced => "Balanced",
        High => "High",
        Ultra => "Ultra",
        _ => "Custom",
    };

    /// <summary>Concise one-line summary describing what <paramref name="preset"/> enables on the active capability profile.</summary>
    public static string Summary(string? preset) => Summary(preset, SettingMetadata.ActiveCapabilities);

    /// <summary>Concise one-line summary describing what <paramref name="preset"/> enables under <paramref name="capabilities"/>.</summary>
    public static string Summary(string? preset, SettingCapabilities capabilities)
    {
        if (AndroidGraphicsPresets.Supports(capabilities) && AndroidGraphicsPresets.Summary(Canonical(preset)) is { } summary) return summary;
        bool mobile = IsMobileProfile(capabilities);
        return Canonical(preset) switch
        {
            UltraLow when mobile => "40% resolution, Ultra Low shaders (unshaded leaves & cut-outs, vertex-lit props, flat bumps), 4 lamps & tree billboards for maximum FPS.",
            UltraLow => "Native 100%, Ultra Low shaders (no-specular props, flat leaves & cut-outs, shadowless), lean characters, tree billboards & 25% foliage for integrated GPUs.",
            Low when mobile => "45% resolution, Lite shaders (normal maps on, depth-first hedges), 8 lamps & tree billboards — balanced mobile endurance.",
            Low => "Native 100%, Lite shaders, fast static shadows, fog off & 1 cubemap lamp shadow — high FPS on entry-level GPUs.",
            Balanced when mobile => "50% resolution, Lite shaders, 2048 sun shadows where cast, 16 lamps, 75% foliage & tree billboards.",
            Balanced => "Native 100%, Full shaders, volumetric fog, 2048 sun shadows & 2 cubemap lamp shadows — crisp 60 FPS target.",
            High when mobile => "67% resolution, 120 m 3-cascade-grade sun shadows, 32 lamps, full foliage, terrain bumps & distant billboards.",
            High => "Native 100%, SMAA, real-time SDFGI global illumination, 4096 sun & 4 cubemap lamp shadows — recommended for discrete GPUs.",
            Ultra when mobile => "85% resolution, Full shaders, HDR 2D color, High water, 200 m 4096 sun shadows & real distant trees.",
            Ultra => "Native 100%, full-res SDFGI, 8192 4-cascade sun shadows, 8 cubemap lamp shadows & extended draw reach.",
            _ => "One or more graphics or display scaling settings have been customized individually.",
        };
    }

    /// <summary>Confirmation warning before applying <paramref name="preset"/>, or null when immediate.</summary>
    public static string? PickWarning(string? preset) =>
        SettingMetadata.IsTouchLayout && Canonical(preset) == Ultra
            ? "Ultra is not intended for casual use and has performance issues. Expect lower frame rates and a hotter phone. For normal play, use High or lower."
            : null;

    /// <summary>Member CVar dictionary for a named <paramref name="preset"/> under active capabilities, or null for Custom/unknown.</summary>
    public static IReadOnlyDictionary<string, string>? Values(string? preset) =>
        Values(preset, SettingMetadata.ActiveCapabilities);

    /// <summary>Member CVar dictionary for a named <paramref name="preset"/> under <paramref name="capabilities"/>, or null for Custom/unknown.</summary>
    public static IReadOnlyDictionary<string, string>? Values(string? preset, SettingCapabilities capabilities)
    {
        string canonical = Canonical(preset);
        if (AndroidGraphicsPresets.Supports(capabilities)) return AndroidGraphicsPresets.Values(canonical);
        if (IsMobileProfile(capabilities))
        {
            bool touch = IsTouchProfile(capabilities);
            return canonical switch
            {
                UltraLow => touch ? TouchUltraLow : MobileUltraLowBase,
                Low => touch ? TouchLow : MobileLowBase,
                Balanced => touch ? TouchBalanced : MobileBalancedBase,
                High => touch ? TouchHigh : MobileHighBase,
                Ultra => touch ? TouchUltra : MobileUltraBase,
                _ => null,
            };
        }

        return canonical switch
        {
            UltraLow => ForwardUltraLow,
            Low => ForwardLow,
            Balanced => ForwardBalanced,
            High => ForwardHigh,
            Ultra => ForwardUltra,
            _ => null,
        };
    }

    /// <summary>Settings written when applying <paramref name="preset"/> over <paramref name="values"/>; null for Custom/unknown.</summary>
    public static IReadOnlyDictionary<string, string>? Writes(string? preset, IReadOnlyDictionary<string, string> values) =>
        Writes(preset, values, SettingMetadata.ActiveCapabilities);

    /// <summary>Settings written when applying <paramref name="preset"/> under <paramref name="capabilities"/>; null for Custom/unknown.</summary>
    public static IReadOnlyDictionary<string, string>? Writes(
        string? preset,
        IReadOnlyDictionary<string, string> values,
        SettingCapabilities capabilities)
    {
        if (Values(preset, capabilities) is not { } chosen)
        {
            return null;
        }

        var writes = new Dictionary<string, string>(chosen, StringComparer.Ordinal);
        string stored = values.TryGetValue(Key, out string? name) ? Canonical(name) : string.Empty;
        if (stored != Canonical(preset) && Values(stored, capabilities) is { } leaving)
        {
            foreach (string key in leaving.Keys)
            {
                if (!writes.ContainsKey(key))
                {
                    writes[key] = DefaultOf(key);
                }
            }
        }

        return writes;
    }

    /// <summary>Returns the canonical preset matching <paramref name="values"/> under active capabilities, or <see cref="Custom"/>.</summary>
    public static string Current(IReadOnlyDictionary<string, string> values) =>
        Current(values, SettingMetadata.ActiveCapabilities);

    /// <summary>Returns the canonical preset matching <paramref name="values"/> under <paramref name="capabilities"/>, or <see cref="Custom"/>.</summary>
    public static string Current(IReadOnlyDictionary<string, string> values, SettingCapabilities capabilities)
    {
        string storedName = values.TryGetValue(Key, out string? name) ? Canonical(name) : string.Empty;
        IReadOnlyDictionary<string, string>? stored = Values(storedName, capabilities);
        if (stored is not null && Matches(values, stored))
        {
            return storedName;
        }

        foreach (string preset in Order)
        {
            IReadOnlyDictionary<string, string> target = Values(preset, capabilities)!;
            if (Matches(values, target) &&
                (stored is null || stored.Keys.All(key => target.ContainsKey(key) || SameValue(ValueOf(values, key), DefaultOf(key)))))
            {
                return preset;
            }
        }

        return Custom;
    }

    /// <summary>Applies a named <paramref name="preset"/> under active capabilities, recording <see cref="Key"/> and <see cref="RevisionKey"/>.</summary>
    public static bool Apply(string? preset, IDictionary<string, string> values) =>
        Apply(preset, values, SettingMetadata.ActiveCapabilities);

    /// <summary>Applies a named <paramref name="preset"/> under <paramref name="capabilities"/>, recording <see cref="Key"/> and <see cref="RevisionKey"/>.</summary>
    public static bool Apply(string? preset, IDictionary<string, string> values, SettingCapabilities capabilities)
    {
        if (Writes(preset, new Dictionary<string, string>(values, StringComparer.Ordinal), capabilities) is not { } chosen)
        {
            return false;
        }

        foreach ((string key, string value) in chosen)
        {
            values[key] = value;
        }

        values[Key] = Canonical(preset);
        values[RevisionKey] = Revision.ToString(CultureInfo.InvariantCulture);
        return true;
    }

    /// <summary>Use the same device recommendation for a new configuration and Reset All.</summary>
    internal static string InitialPreset => AndroidGraphicsPresets.Supports(SettingMetadata.ActiveCapabilities) ? AndroidPhoneLauncher.RecommendedPreset() : DefaultPreset;

    /// <summary>Seeds a fresh configuration with no recorded preset key.</summary>
    public static bool ApplyInitialPresetOnce(IDictionary<string, string> values)
    {
        if (values.ContainsKey(Key) || values.ContainsKey(LegacyDesktopKey))
        {
            return false;
        }

        if (!Apply(InitialPreset, values))
        {
            return false;
        }

        if (SettingMetadata.IsTouchLayout)
        {
            values["max_fps"] = TouchFrameCap;
        }

        AndroidPhoneLauncher.ApplyInstallDefaults(values);
        values["placed_light_shadows_world"] = "false";
        return true;
    }

    /// <summary>
    /// Upgrades configurations from legacy desktop <c>performance_preset</c> or earlier
    /// <c>graphics_preset</c> revisions to <see cref="Revision"/> without overwriting custom settings.
    /// </summary>
    public static bool Upgrade(IDictionary<string, string> values) =>
        Upgrade(values, SettingMetadata.ActiveCapabilities);

    /// <summary>Upgrades configurations under explicit <paramref name="capabilities"/>.</summary>
    public static bool Upgrade(IDictionary<string, string> values, SettingCapabilities capabilities)
    {
        string currentRev = Revision.ToString(CultureInfo.InvariantCulture);
        int revision = 0;
        string preset;

        if (!values.ContainsKey(Key))
        {
            if (!values.TryGetValue(LegacyDesktopKey, out string? legacyDesktop))
            {
                return false;
            }

            preset = legacyDesktop;
        }
        else
        {
            bool hasRevision = values.TryGetValue(RevisionKey, out string? storedRev) &&
                int.TryParse(storedRev, NumberStyles.Integer, CultureInfo.InvariantCulture, out revision);
            if (hasRevision && revision >= Revision)
            {
                return revision == Revision && AndroidGraphicsPresets.UpgradeSharedPreset(values, capabilities);
            }

            preset = values[Key];
        }

        string canonical = Canonical(preset);
        values.Remove(LegacyDesktopKey);
        values.Remove(LegacyDesktopRevisionKey);
        values.Remove("omni_shadow_mode");
        values.Remove("android_modern_lighting");

        if (values.TryGetValue(Refii.Core.Engine_MemoryTier.LegacyLowRamModeKey, out string? legacyTier))
        {
            if (!values.ContainsKey(Refii.Core.Engine_MemoryTier.LowRamModeKey))
            {
                values[Refii.Core.Engine_MemoryTier.LowRamModeKey] = legacyTier;
            }
            values.Remove(Refii.Core.Engine_MemoryTier.LegacyLowRamModeKey);
        }

        if (values.TryGetValue(Refii.Fx.Engine_FxDepthReads.LegacyHardAllKey, out string? legacyHardAll))
        {
            if (!values.ContainsKey(Refii.Fx.Engine_FxDepthReads.HardAllKey))
            {
                values[Refii.Fx.Engine_FxDepthReads.HardAllKey] = legacyHardAll;
            }
            values.Remove(Refii.Fx.Engine_FxDepthReads.LegacyHardAllKey);
        }

        if (canonical == UltraLow && revision < LowRamTierRevision &&
            values.TryGetValue(Refii.Core.Engine_MemoryTier.LowRamModeKey, out string? tier) &&
            SameValue(tier, "on"))
        {
            values[Refii.Core.Engine_MemoryTier.LowRamModeKey] = "auto";
        }

        if (revision < PromotedLosslessDefaultsRevision)
        {
            MigratePromotedLosslessDefaults(values, capabilities);
        }

        if (revision < UltraLowPopInAndEntityTuningRevision)
        {
            if (values.TryGetValue("entity_still_reconcile_scale", out string? scale) && SameValue(scale, "1"))
            {
                values["entity_still_reconcile_scale"] = "4";
            }

            if (values.TryGetValue(Refii.Entities.Engine_EntityPropLevers.CellKey, out string? cell) && SameValue(cell, "8"))
            {
                values[Refii.Entities.Engine_EntityPropLevers.CellKey] = "24";
            }
        }

        if (canonical != Custom) AndroidPhoneLauncher.UpgradeLightingDefaults(values, capabilities);
        if (canonical == Custom || !Apply(canonical, values, capabilities))
        {
            values[Key] = Custom;
            values[RevisionKey] = currentRev;
        }

        return true;
    }

    private static void MigratePromotedLosslessDefaults(
        IDictionary<string, string> values,
        SettingCapabilities capabilities)
    {
        foreach ((string key, string legacyDefault) in PromotedLosslessDefaults)
        {
            if (!values.TryGetValue(key, out string? current) || !SameValue(current, legacyDefault))
            {
                continue;
            }

            if (RuntimeCVarSet.TryGet(key, out RuntimeCVarDefinition? def) && def.IsSupportedBy(capabilities))
            {
                values[key] = def.DefaultValue;
            }
            else
            {
                values.Remove(key);
            }
        }
    }

    internal static bool SameValue(string actual, string expected) =>
        RuntimeConfig.SameValue(actual, expected);

    private static bool IsMobileProfile(SettingCapabilities capabilities) =>
        (capabilities & SettingCapabilities.MobileRenderer) != 0;

    private static bool IsTouchProfile(SettingCapabilities capabilities) =>
        (capabilities & SettingCapabilities.Touch) != 0;

    private static bool Matches(
        IReadOnlyDictionary<string, string> values,
        IReadOnlyDictionary<string, string> preset)
    {
        foreach ((string key, string expected) in preset)
        {
            if (!SameValue(ValueOf(values, key), expected))
            {
                return false;
            }
        }

        return true;
    }

    private static string ValueOf(IReadOnlyDictionary<string, string> values, string key) =>
        values.TryGetValue(key, out string? found) && found.Length != 0 ? found : DefaultOf(key);

    private static string DefaultOf(string key) => RuntimeCVarSet.DefaultOf(key);

    private static IReadOnlyDictionary<string, string> WithOverrides(
        IReadOnlyDictionary<string, string> source,
        IReadOnlyDictionary<string, string> overrides)
    {
        var merged = new Dictionary<string, string>(source, StringComparer.Ordinal);
        foreach ((string key, string value) in overrides)
        {
            if (!merged.ContainsKey(key))
            {
                throw new InvalidOperationException($"Unknown preset member key '{key}'.");
            }

            merged[key] = value;
        }

        return merged;
    }

    private static IReadOnlyDictionary<string, string> WithExtra(
        IReadOnlyDictionary<string, string> source,
        string key,
        string value) =>
        new Dictionary<string, string>(source, StringComparer.Ordinal) { [key] = value };
}
