using System.Collections.Generic;

namespace Refii.Launcher.Core;

public static partial class RuntimeCVarsGodot
{
    private static IEnumerable<RuntimeCVarDefinition> GraphicsDefinitions() =>
    [
        new("fx_remaster_magic_circle", Category, RuntimeCVarType.Bool, "true",
            "Enhance Will spell targeting and charge circles with counter-rotating arcane "
            + "rings, rising Will motes, and cyan ground light. Off keeps the original "
            + "single-band circle."),

        new("texture_upscaling_enabled", Category, RuntimeCVarType.Bool, Refii.AndroidRuntime.AndroidPhoneLauncher.TextureUpscalingDefault,
            "Enhance textures at runtime. Off keeps the original assets exactly as shipped. Takes effect at the next launch.",
            ApplyTiming: SettingApplyTiming.NextLaunch),

        new("texture_upscaling_model", Category, RuntimeCVarType.String, "resample",
            "Which upscaler to use: 'resample' is the built-in classical filter, "
            + "'realesrgan' the neural one (falls back to resample if unavailable). Takes effect at the next launch.",
            "resample,realesrgan",
            ApplyTiming: SettingApplyTiming.NextLaunch),

        new("texture_upscaling_workers", Category, RuntimeCVarType.Int, "0",
            "Textures enhanced at once; 0 picks half the CPU cores. Clamped to 1-4 — measured to stop scaling past four. Takes effect at the next launch.",
            ApplyTiming: SettingApplyTiming.NextLaunch),

        new("texture_upscaling_weights", Category, RuntimeCVarType.String, "realesr-general-x4v3",
            "Base name of the neural weights beside the build (.param/.bin). The scale is "
            + "read from this name. Takes effect at the next launch.",
            ApplyTiming: SettingApplyTiming.NextLaunch),

        new("texture_upscaling_when", Category, RuntimeCVarType.String, "boot",
            "When textures are enhanced — all of them: props, UI and terrain alike. "
            + "'boot' prepares the whole game behind the start-up screen, so everything "
            + "is sharp from the first frame; 'play' spreads the cost through play — "
            + "props and menus sharpen moments after they appear, terrain pays a longer "
            + "FIRST load per region; 'off' turns enhancement off everywhere. Takes effect at the next launch.",
            "boot,play,off",
            ApplyTiming: SettingApplyTiming.NextLaunch),

        new("texture_orm_enabled", Category, RuntimeCVarType.Bool, "true",
            "Modernized materials: occlusion, roughness, metallic and height packed into one "
            + "ORM texture, all four derived from the shipped maps. Off falls back to the "
            + "original specular-only shading. Modern lighting model only. "
            + "Applies at the next level load, not immediately.",
            ApplyTiming: SettingApplyTiming.NextLevelLoad),

        new("texture_orm_ao_strength_percent", Category, RuntimeCVarType.Int, "50",
            "How strongly cavity occlusion derived from the normal map fills the ORM's red "
            + "channel. 0 disables it; the original game applies no occlusion at all. Applies at the next level load.",
            ApplyTiming: SettingApplyTiming.NextLevelLoad),

        new("texture_orm_metallic_strength_percent", Category, RuntimeCVarType.Int, "100",
            "How strongly a metallic channel is derived from the specular map's colour, which "
            + "is a Fresnel term in all but name — bright and coloured is metal, grey and dim is "
            + "not. 0 disables it. About a fifth of the game's specular maps describe metal; the "
            + "rest are untouched whatever this says. Needs texture_orm_enabled. Applies at the next level load.",
            ApplyTiming: SettingApplyTiming.NextLevelLoad),

        new("texture_orm_height_enabled", Category, RuntimeCVarType.Bool, "true",
            "Solve a height field from the normal map into the ORM's alpha channel, so "
            + "surfaces can take parallax. 89.8% of materials have a normal map to derive it "
            + "from. Off buys back half the ORM's bytes — a varying alpha forces a larger "
            + "block format. Needs texture_orm_enabled. Applies at the next level load.",
            ApplyTiming: SettingApplyTiming.NextLevelLoad),

        new("texture_cache_enabled", Category, RuntimeCVarType.Bool, "true",
            "Keep decoded and enhanced textures on disk so the work happens once per asset. Takes effect at the next launch.",
            ApplyTiming: SettingApplyTiming.NextLaunch),

        new("texture_cache_max_mb", Category, RuntimeCVarType.Int, "0",
            "Disk the texture cache may hold; 0 picks 4 GB, or 12 GB with upscaling on. "
            + "The oldest entries are evicted above it. Takes effect at the next launch.",
            ApplyTiming: SettingApplyTiming.NextLaunch),

        new(Refii.Textures.Engine_CompositeCache.ConfigKey, Category, RuntimeCVarType.Bool, "true",
            "Keep prepared multi-layer composite textures on disk so level loads skip rebuilding them. "
            + "Applies at the next launch.",
            ApplyTiming: SettingApplyTiming.NextLaunch),

        new("android_tex_upload_cache", DisplayCategory, RuntimeCVarType.Bool, "true",
            "Mobile renderer: keep each texture's GPU-ready form on disk so later loads skip the conversion. Applies at the next launch.",
            Capabilities: SettingCapabilities.MobileRenderer,
            ApplyTiming: SettingApplyTiming.NextLaunch),

        new("android_eac_normals", DisplayCategory, RuntimeCVarType.Bool, "false",
            "Mobile GPUs without BC: store normal maps as EAC RG11 rather than RG8, at half the "
            + "memory. A one-time conversion cost as each is first loaded. Applies at the next launch.",
            Capabilities: SettingCapabilities.MobileRenderer,
            ApplyTiming: SettingApplyTiming.NextLaunch),

        new("pubgame_vector_shapes", Category, RuntimeCVarType.Bool, "true",
            "Draw the pub games (Keystone and friends) as vector geometry, so their artwork "
            + "is sharp at any window size. Off falls back to drawing it into bitmaps at the "
            + "size it was authored at, which is softer, slower and uses more memory. Applies at the next launch.",
            OwnerTitle: Fable2PubGames,
            ApplyTiming: SettingApplyTiming.NextLaunch),

        new("pubgame_raster_scale_percent", Category, RuntimeCVarType.Int, "100",
            "How sharply the pub games (Keystone and friends) draw their Flash artwork. "
            + "100 is the size it was authored at; 0 follows the window. Higher is sharper "
            + "but slower to load — Keystone measures 4.6 s and 109 MB at 100, and 11.9 s "
            + "and 348 MB at 250, because the artwork is drawn on the CPU. Ignored unless "
            + "pubgame_vector_shapes is off. Applies at the next launch.",
            OwnerTitle: Fable2PubGames,
            ApplyTiming: SettingApplyTiming.NextLaunch),

        new("hdr_output", LightingCategory, RuntimeCVarType.Bool, "false",
            "Output HDR to a display that supports it: highlights the SDR picture clips at "
            + "white are shown up to the display's peak brightness, and everything below "
            + "white is unchanged. Requires Direct3D 12 on Windows (selected automatically). "
            + "Falls back to SDR where the display or OS has no HDR, and follows the window between screens.",
            Capabilities: SettingCapabilities.ForwardPlus),

        new("hdr_reference_nits", LightingCategory, RuntimeCVarType.Double, "200",
            "The brightness of white — the UI, and everything the SDR picture shows — in "
            + "HDR, in nits. Recommended: 200 nits. 0 follows the OS's own SDR brightness setting.",
            Capabilities: SettingCapabilities.ForwardPlus),

        new("hdr_peak_nits", LightingCategory, RuntimeCVarType.Double, "1000",
            "The brightest the display can show, in nits, which bounds the highlights. 0 "
            + "uses what the display reports; set it when that report is wrong.",
            Capabilities: SettingCapabilities.ForwardPlus),

        new("baked_light_range", LightingCategory, RuntimeCVarType.Double, "150.0",
            "Maximum distance from the eye in metres beyond which baked static lights fade and cull (UltraLow: 90m, Low: 110m, Balanced: 150m, High: 200m, Ultra: 260m)."),

        new("baked_shadow_range", LightingCategory, RuntimeCVarType.Double, "60.0",
            "Maximum distance from the eye in metres beyond which baked static light shadows are sampled (UltraLow: 30m, Low: 45m, Balanced: 60m, High: 80m, Ultra: 110m)."),

        new("placed_shadow_range", LightingCategory, RuntimeCVarType.Double, "50.0",
            "Maximum distance from the eye in metres beyond which placed light shadows fade and cull (Performance: 30m, Balanced: 50m, Quality: 70m)."),

        new("sun_shadow_distance", LightingCategory, RuntimeCVarType.Double, "200",
            "How far from the eye the sun and moon cast dynamic shadows, in metres, by day; "
            + "night uses half. The four cascades share this depth, so a longer reach spends "
            + "the same shadow map over more ground and draws every caster in it: 300 m "
            + "measured four times the visible geometry again in the shadow passes. 200 "
            + "keeps the shadows a player looks at and drops the ones under the horizon haze. "
            + "0 turns the sun's dynamic shadow off, even where the theme casts it."),

        new("sun_shadow_reach_scale", LightingCategory, RuntimeCVarType.Double, "1",
            "Multiplier on size-tiered sun shadow reach distances. Lower values cull small and medium prop shadows earlier while keeping large landscape shadows intact."),

        new("sun_shadow_splits", LightingCategory, RuntimeCVarType.Int, "4",
            "How many cascades the sun's shadow map is split into by day, 2 or 4. Every "
            + "cascade draws every caster in its slice again: four measured four times the "
            + "visible geometry in the shadow passes. Two keeps a sharp near cascade to 35 m "
            + "and one beyond; four is finer past that at twice the shadow cost.",
            "2|2 Cascades (Lower GPU load),4|4 Cascades (Crisper near shadows)"),

        new("sun_shadow_map", LightingCategory, RuntimeCVarType.Int, "4096",
            "The sun's shadow map size in pixels, split four ways into cascades. 4096 is "
            + "Godot's default; the shadow bias follows the texel, so 2048 trades edge "
            + "sharpness for fill on a slow GPU without striping the ground, and 8192 suits "
            + "a 4K display.",
            "1024|1024 x 1024 (Mobile),2048|2048 x 2048 (Performance),4096|4096 x 4096 (Standard),8192|8192 x 8192 (Ultra)"),

        new("sun_shadow_filter", LightingCategory, RuntimeCVarType.Int, "3",
            "Directional sun shadow edge filtering quality: 0 is Hard, 1 Soft Very Low, "
            + "2 Soft Low, 3 Soft Medium, 4 Soft High, 5 Soft Ultra. Applies immediately.",
            "0|Hard,1|Soft Very Low,2|Soft Low,3|Soft Medium,4|Soft High,5|Soft Ultra"),

        new("sun_shadows", LightingCategory, RuntimeCVarType.Bool, "true",
            "Let the sun and moon cast dynamic shadows. Fable 2 gates this on the day-set's "
            + "MainLightShadowed, which ships as 0 for most themes — the shadowing is "
            + "baked into the lightmaps instead. On is the remastered default; off follows "
            + "the shipped theme exactly."),

        new("tree_shadow_reach", LightingCategory, RuntimeCVarType.String, "full",
            "How far a tree casts its shadow. 'full' casts it as far as the sun's shadow "
            + "cascades reach; 'stated' stops it at the tree's own shadow distance from the "
            + "level file, as the 360 did, which leaves distant trees unshadowed. Applies "
            + "at the next launch.",
            "full|Full Cascade Depth (recommended),stated|Stated Range (authentic 360)",
            ApplyTiming: SettingApplyTiming.NextLaunch),

        new("placed_light_limit", LightingCategory, RuntimeCVarType.Int, "0",
            "The most placed lights (lamps, torches, fixtures) lit at once: the nearest that "
            + "reach the view, the others fading out until they are among the nearest again. "
            + "0 lights every one within placed_light_range. Each lit light is shaded on "
            + "everything it reaches, so a town at night costs a GPU most in its far lamps."),

        new("stable_light_counts", LightingCategory, RuntimeCVarType.Bool, "true",
            "Mobile renderer: zero-energy, never-shaded lights paired with every object, so each draw "
            + "keeps the same light count as lamps come and go and Godot compiles no new "
            + "pipeline for it. The same picture; turning it on recompiles each material once.",
            Capabilities: SettingCapabilities.MobileRenderer),

        new("stable_light_counts_sentinel", LightingCategory, RuntimeCVarType.Bool, "false",
            "With stable_light_counts: one filler of each type kept in the light buffer, so an "
            + "object no lamp reaches shades a defined light that adds nothing instead of an "
            + "unwritten entry. Costs two cheap light evaluations per pixel; only for when the "
            + "plain fillers show a stray light. Live.",
            Capabilities: SettingCapabilities.MobileRenderer),

        new("placed_light_fade", LightingCategory, RuntimeCVarType.Bool, "true",
            "Whether a placed light fades out and stops drawing past its authored camera "
            + "cutoff, as the 360 did. Off keeps every fixture lit at any distance; its "
            + "range still bounds what it reaches. The fable model always fades."),

        new("placed_light_shadows", LightingCategory, RuntimeCVarType.Bool, "true",
            "Let torches, lamps and fixtures cast dynamic shadows within placed_shadow_range. "
            + "Off follows the shipped data, where only the few spot lights marked to cast do."),

        new("placed_shadow_limit", LightingCategory, RuntimeCVarType.Int, "2",
            "Maximum number of nearby torches, lamps, and braziers that cast dynamic lights and dynamic cubemap shadows "
            + "on characters and static world at once within placed_shadow_range (UltraLow: 0, Low: 1, Balanced: 2, High: 3, Ultra: 4). "
            + "All remaining static fixtures render via per-light baked direct lighting and static octahedral shadows."),

        new("sdfgi_enabled", LightingCategory, RuntimeCVarType.Bool, "false",
            "Legacy fallback only: enable Godot voxel SDFGI when no pre-baked .lgi GI volume is active. "
            + "Retired by default in favor of leak-free multi-bounce GPU-BVH baked lighting (.lgi).",
            Capabilities: SettingCapabilities.ForwardPlus),

        new("water_quality", LightingCategory, RuntimeCVarType.String, "balanced",
            "Water rendering fidelity in Modern mode: Low uses fast sky-dome reflections and 2-octave ripples; "
            + "Balanced adds low-cadence planar reflections, contact SSR, 3-octave anti-tiled normals, and Beer-Lambert refraction; "
            + "High and Ultra increase planar reflection resolution and cadence, add rain ripples, macro swell, and shoreline detail. "
            + "Applies immediately.",
            "low|Low,balanced|Balanced,high|High,ultra|Ultra"),

        new("fur_quality", LightingCategory, RuntimeCVarType.String, "balanced",
            "Fur rendering fidelity on the dog and wolves in Modern mode: Low uses 6-12 shells with fast single-lobe hair lighting; "
            + "Balanced uses 6-20 shells with Voronoi tuft clumping, Marschner dual-lobe highlights, deep scatter, and motion spring; "
            + "High increases density to 8-28 shells with 3D tuft micro-normals and rain/snow response; "
            + "Ultra increases density to 10-38 shells with directional tuft self-shadowing. Applies immediately.",
            "low|Low,balanced|Balanced,high|High,ultra|Ultra"),

        new("glass_quality", LightingCategory, RuntimeCVarType.String, "balanced",
            "Glass and architectural window rendering fidelity in Modern mode across both translucent and facade panes: "
            + "Low uses lean Fresnel reflections; "
            + "Balanced enables antique hand-blown wave normals, roughness-blurred cubemaps, sky/lantern analytical reflections, Beer-Lambert rim tint, single-lobe GGX clearcoat, backlit jewel scatter, and delicate thin-film sheen; "
            + "High adds dual-layer thick-glass ghost reflection echoes and fine secondary wave ripples; "
            + "Ultra adds dual-lobe GGX microfacet sparkle and richer spectral dispersion. Applies immediately.",
            "low|Low,balanced|Balanced,high|High,ultra|Ultra"),

        new("gi_half_resolution", LightingCategory, RuntimeCVarType.Bool, "true",
            "Resolve the bounced light at half the screen's resolution and scale it up. The "
            + "bounce itself is unchanged; its edges where one surface meets another are a "
            + "little softer. Frees graphics-card time at high resolutions. Off resolves it "
            + "at every pixel.",
            Capabilities: SettingCapabilities.ForwardPlus),

        new("modern_dark_lift", LightingCategory, RuntimeCVarType.Double, "1",
            "Maximum lift for frames far darker than the original's average-luminance floor "
            + "in the modern lighting model. The original pins a frame's mean at that floor, "
            + "so a cave whose mean sits at a fortieth of it renders at 7% grey; the lift "
            + "lowers the floor only for frames more than ten times darker than it, up to "
            + "this factor, and leaves daylight and ordinary night alone. 1 follows the original."),

        new("placed_light_range", LightingCategory, RuntimeCVarType.Double, "65.0",
            "Maximum distance from the eye in metres beyond which placed fixture lights fade and cull (Performance: 45m, Balanced: 65m, Quality: 85m)."),

        new("placed_light_scale", LightingCategory, RuntimeCVarType.Double, "1.0",
            "Multiplier on torch, lamp and fixture light intensity. 1.0 is the vanilla "
            + "baseline following the shipped data; higher values brighten fixtures."),

        new("placed_light_reach_scale", LightingCategory, RuntimeCVarType.Double, "1.0",
            "Multiplier on torch, lamp and fixture radius (reach). 1.0 is the "
            + "vanilla baseline using the shipped radius; higher values expand reach."),

        new("building_interior_ambient_scale", LightingCategory, RuntimeCVarType.Double, "1.0",
            "Multiplier on ambient fill inside town buildings in outdoor levels "
            + "(taverns, shops, houses). 1.0 is the vanilla baseline. Caves and sky-less "
            + "levels are unaffected and use interior_ambient_scale instead."),

        new("building_interior_light_scale", LightingCategory, RuntimeCVarType.Double, "1.0",
            "Multiplier on placed light intensity inside town buildings in outdoor levels. "
            + "1.0 is the vanilla baseline. Caves are unaffected."),

        new("building_interior_reach_scale", LightingCategory, RuntimeCVarType.Double, "1.0",
            "Multiplier on placed light radius (reach) inside town buildings in outdoor "
            + "levels. 1.0 preserves the authored room reach without over-overlapping. "
            + "Caves are unaffected."),

        new("floating_light_softness", LightingCategory, RuntimeCVarType.Double, "1.0",
            "Soft-core volume radius scale for unattached floating ambient lights (such as "
            + "PlaceableLight mood fills in Wraithmarsh houses and clearings). 1.0 spreads "
            + "the central point into a uniform ambient volume while preserving full reach "
            + "and window light shafts; 0.0 restores a point-source hotspot. Physical torches "
            + "and lamps are unaffected."),

        new(Refii.Lighting.Engine_BakePolicy.Key, DisplayCategory, RuntimeCVarType.String,
            Refii.Lighting.Engine_BakePolicy.DefaultValue,
            "Mobile renderer: when lamp shadows and ground AO are baked on-device and drawn from the stored result. "
            + "'true' (Before playing): Play bakes every area first, lamp shadows and ground AO, about 2.5 GB; "
            + "'while_playing': each area's lamp shadows and ground AO bake the first time it is entered; "
            + "'false' (Off): none, and baked files are ignored. Applies at the next launch.",
            Refii.Lighting.Engine_BakePolicy.Options,
            Capabilities: SettingCapabilities.MobileRenderer,
            ApplyTiming: SettingApplyTiming.NextLaunch),

        new("static_shadow_resolution", LightingCategory, RuntimeCVarType.Int, "2048",
            "Atlas resolution for pre-baked static fixture shadow maps (2048, 4096, 8192). "
            + "Automatically selects the optimal lights-per-slice grid for each preset (36 at 2K, 64 at 4K/8K). "
            + "Baked on-demand on the GPU when entering a level.",
            "2048|2048 (Default),4096|4096 (High),8192|8192 (Ultra)"),

        new("terrain_ao_resolution", LightingCategory, RuntimeCVarType.Int, "4096",
            "Resolution of the cropped 2D ground contact ambient occlusion map (2048 Performance, 4096 Balanced, 8192 Quality). "
            + "Baked on-demand on the GPU when entering a level.",
            "2048|2048 (Performance),4096|4096 (Balanced),8192|8192 (Quality)"),

        new("screen_space_ao", LightingCategory, RuntimeCVarType.Bool, "true",
            "Enable GTAO (Screen-Space Ambient Occlusion / SSAO) contact & crevice darkening in Modern mode.",
            Capabilities: SettingCapabilities.ForwardPlus),

        new("ssao_quality", LightingCategory, RuntimeCVarType.String, "balanced",
            "Quality preset for custom PreOpaque GTAO screen-space ambient occlusion: "
            + "Low/Balanced run half-res 2x3 horizon tracing, High runs half-res 3x3, Ultra runs full-res 3x4.",
            "low|Low,balanced|Balanced,high|High,ultra|Ultra",
            Capabilities: SettingCapabilities.ForwardPlus),

        new("baked_ao_enabled", LightingCategory, RuntimeCVarType.Bool, "true",
            "Enable Baked Ambient Occlusion (pre-baked model self-AO and cropped GPU ground contact AO) in Modern mode."),

        new("baked_ao_strength", LightingCategory, RuntimeCVarType.Double, "1.0",
            "Multiplier/exponent on ambient occlusion darkening in Modern mode (0.0 to 2.0). "
            + "1.0 is the calibrated baseline; 0.0 disables AO darkening."),

        new("ao_light_affect", LightingCategory, RuntimeCVarType.Double, "0.25",
            "How strongly ambient occlusion (GTAO / SSAO and baked AO) attenuates direct lights in crevices (0.0 to 1.0)."),

        new("baked_lighting_quality", LightingCategory, RuntimeCVarType.String, "medium",
            "Quality preset for GPU-BVH multi-bounce baked lighting (.lgi sparse 3D L1-SH GI brickmap and spatial light grid): "
            + "Low/Balanced/High/Ultra control probe spacing and ray bounces when baking locally. "
            + "If a native .rfbake prebaked pack is present, it is used automatically regardless of preset.",
            "low|Low,medium|Balanced,high|High,ultra|Ultra"),

        new("prefer_prebaked_packs", LightingCategory, RuntimeCVarType.Bool, "true",
            "Accept native prebaked .rfbake packs (and <app>/prebaked files) unconditionally at their full "
            + "authored resolution across shadows, AO, and multi-bounce GI regardless of preset settings."),

        new("lighting_model", LightingCategory, RuntimeCVarType.String, "modern",
            "How the world is lit. 'modern' is the remaster: Godot's lighting and modern materials, with the "
            + "ambient derived live from the sky dome blended with the region's authored "
            + "palette so every surface breathes with the visible sky. 'classic' is the "
            + "original: the game's own shaders, translated and drawn with the constants the "
            + "game states each frame — built by Compile Shaders, or during install. "
            + "Locked at launch; changing takes effect on restart.",
            "modern|Modern,classic|Classic",
            ApplyTiming: SettingApplyTiming.NextLaunch),

        new("bloom_scale", LightingCategory, RuntimeCVarType.Double, "0.25",
            "Multiplier on the scene's bloom in the modern compositor. 0.25, the default, "
            + "balances scene bloom with volumetric fog scattering; 0.0 disables scene bloom; higher values "
            + "increase the dreamy glow. The sun, the moon and lamp halos glow regardless."),

        new("sun_shafts", LightingCategory, RuntimeCVarType.Double, "0",
            "Strength of the sun shafts in the modern compositor: light streaming from the sun through gaps "
            + "in clouds, trees and buildings. 0 turns them off; 1 is the calibrated look. Applies immediately."),

        new("halo_distance_fade", LightingCategory, RuntimeCVarType.Bool, "true",
            "Gradually attenuate the bloom halos of distant point light fixtures (street lamps, "
            + "market stalls, torches) so they do not produce oversized screen halos at long distance. "
            + "Sun and moon glare remain unaffected. Default is on."),

        new("hdr_wide_gamut", LightingCategory, RuntimeCVarType.Bool, "true",
            "Expand high-luminance chromatic lights and legacy SDR emissives into HDR 3D color volume "
            + "when HDR output is active, while keeping neutral midtones and low-luminance "
            + "albedos anchored. Default is on."),

        new("hdr_wcg_scrgb", LightingCategory, RuntimeCVarType.String, "auto",
            "Emit negative linear scRGB channels for true Display-P3 / Rec.2020 wide gamut when running "
            + "a patched Godot build (auto-patched on export, or source patch 0018). 'auto' enables it "
            + "automatically when the running binary has the patched blit.glsl and keeps it off on "
            + "unpatched stock Godot builds.",
            "auto|Auto (Patched Builds),true|Force On,false|Off"),

        new("ambient_light_scale", LightingCategory, RuntimeCVarType.Double, "1.0",
            "The one fill dial. In the modern model it scales both halves of the fill: the flat "
            + "floor every surface keeps in shadow, and the sky light Godot's global illumination "
            + "spreads where the sky is seen. 1.0 is the level the theme states. In the fable model "
            + "it lifts the 360's own probe and theme ambient."),

        new("interior_ambient_scale", LightingCategory, RuntimeCVarType.Double, "1.0",
            "Scales the theme's flat ambient in levels with no sky. 1.0 is the shipped "
            + "value and the one to keep: the room's brightness comes from the exposure "
            + "gain (interior_dark_lift), which lifts the whole frame; scaling one term "
            + "breaks the authored balance between ambient and bake. Modern model only."),

        new("interior_ambient_neutral", LightingCategory, RuntimeCVarType.Double, "0.0",
            "How far the interior ambient lift is pulled toward neutral. The cave themes "
            + "state a saturated orange ambient; lifted as-is it paints every surface "
            + "orange. 0 keeps the theme's colour, 1 lifts with white."),

        new("modern_tone_curve", LightingCategory, RuntimeCVarType.String, "fable",
            "The tone curve in the modern model. 'fable' (the default) uses the original's "
            + "Extended Reinhard + smoothed CDF local contrast + HDR/SDR highlight shoulder "
            + "+ shadow toe everywhere; 'filmic' applies an ACES curve where there is no sky "
            + "(caves, rooms); 'all' applies the ACES curve outdoors too; 'agx' uses a modern "
            + "chromaticity-preserving AgX + AllenWP HDR curve. The original's exposure, key and "
            + "floors are kept in every mode.",
            "fable|Fable (Stylised HDR + CDF contrast),filmic|Filmic (Interiors only),all|All (Filmic everywhere),agx|AgX (Modern HDR Filmic)"),

        new("modern_depth_of_field", LightingCategory, RuntimeCVarType.Bool, "false",
            "Whether the modern model applies the original's depth of field. The "
            + "themes blur everything past their far plane, twenty metres in a cave, "
            + "which reads as a soft picture on a modern display. The fable model "
            + "always applies it."),

        new("interior_dark_lift", LightingCategory, RuntimeCVarType.Double, "1.0",
            "Normalized multiplier (1.0 = calibrated baseline for the active tone curve) "
            + "on the exposure floor lift in sky-less cave levels; outdoors uses modern_dark_lift. Modern model only."),

        new("interior_fog_scale", LightingCategory, RuntimeCVarType.Double, "1.0",
            "Multiplier on authored fog optical depth in sky-less cave and interior levels. "
            + "1.0 matches the base game's authored fog curve, 0 removes it, values above 1.0 "
            + "thicken the fog exponentially. Modern model only."),

        new("outdoor_fog_scale", LightingCategory, RuntimeCVarType.Double, "1.0",
            "Multiplier on authored fog optical depth in outdoor sky-lit levels. "
            + "1.0 matches the base game's authored fog curve, 0 removes it, values above 1.0 "
            + "thicken the fog exponentially. Modern model only."),

        new("outdoor_volumetric_shaft_scale", LightingCategory, RuntimeCVarType.Double, "1.0",
            "Normalized multiplier (1.0 = calibrated outdoor baseline) on volumetric light-shaft in-scattering radiance across placed and dynamic lights in outdoor sky-lit levels (not celestial sun/moon rays). "
            + "0 disables outdoor light shafts, values above 1.0 intensify shafts without changing atmosphere fog density. Modern model only."),

        new("interior_volumetric_shaft_scale", LightingCategory, RuntimeCVarType.Double, "1.0",
            "Normalized multiplier (1.0 = calibrated indoor baseline) on volumetric light-shaft in-scattering radiance across placed and dynamic lights in sky-less cave and interior levels. "
            + "0 disables indoor light shafts, values above 1.0 intensify shafts without changing atmosphere fog density. Modern model only."),

        new("volumetric_fog", LightingCategory, RuntimeCVarType.Bool, "true",
            "Whether the modern model uses Godot's 3D Volumetric Fog in the near-to-mid field "
            + "so dynamic lights, spot shadows, and sun cascades scatter through the fog and "
            + "produce volumetric light shafts. Modern model only.",
            Capabilities: SettingCapabilities.ForwardPlus),

        new("volumetric_fog_quality", LightingCategory, RuntimeCVarType.String, "balanced",
            "Volumetric light-shaft raymarch step & temporal quality (Close 1:1, Mid 1/2x, Far 1/4x on all presets): "
            + "Low (8/6/4 steps), Balanced (10/6/4 steps), High (12/8/4 steps), Ultra (16/10/6 steps).",
            "low|Low,balanced|Balanced,high|High,ultra|Ultra",
            Capabilities: SettingCapabilities.ForwardPlus),

        new("volumetric_close_range", LightingCategory, RuntimeCVarType.Double, "0",
            "Distance in metres from the eye for Tier-1 full-resolution Close volumetric light shafts with dynamic character capsule shadows (0 disables Tier-1 Close).",
            Capabilities: SettingCapabilities.ForwardPlus),

        new("volumetric_mid_range", LightingCategory, RuntimeCVarType.Double, "20",
            "Distance in metres from the eye for Tier-2 half-resolution Mid volumetric light shafts (0 to 120 m).",
            Capabilities: SettingCapabilities.ForwardPlus),

        new("volumetric_far_range", LightingCategory, RuntimeCVarType.Double, "40",
            "Distance in metres from the eye for Tier-3 Far quarter-resolution static volumetric light shafts (0 to 200 m).",
            Capabilities: SettingCapabilities.ForwardPlus),

        new("volumetric_shaft_limit", LightingCategory, RuntimeCVarType.Int, "16",
            "Safety ceiling on simultaneous Tier-1 Close volumetric light shafts ray-marched per frame on Forward+ (0 to 16).",
            "0|Off (0),4|4,8|8,12|12,16|16 (Default)",
            Capabilities: SettingCapabilities.ForwardPlus),

        new("volumetric_far_shaft_limit", LightingCategory, RuntimeCVarType.Int, "48",
            "Safety ceiling on simultaneous Mid+Far volumetric light shafts on Forward+ (0 to 64).",
            "0|Off (0),12|12,24|24,32|32,48|48 (Default),64|64 (Ultra)",
            Capabilities: SettingCapabilities.ForwardPlus),

        new("baked_light_weight", LightingCategory, RuntimeCVarType.Double, "0.45",
            "FABLE MODEL ONLY: the modern model lights every surface from Godot's ambient and GI and emits no authored bake. One weight on every AUTHORED exterior bake — the terrain lightmap and prop "
            + "vertex colours — so adjacent surfaces scale together. Lower hands the look "
            + "to the live sun, lamps and their shadows, which is what makes their "
            + "shadows READ; 1.0 is the shipped richness exactly. In the modern model "
            + "interior lightmaps ignore this (they have no live sun to fall back on), "
            + "and the probe ambient and flat ambient floor are never scaled. Applies at the next level load.",
            ApplyTiming: SettingApplyTiming.NextLevelLoad),

        new("prop_probe_bake_weight", LightingCategory, RuntimeCVarType.Bool, "false",
            "FABLE MODEL ONLY: the modern model emits no probe fill to weight. Apply baked_light_weight to STATIC PROPS the artists never baked, which fall "
            + "back to probe ambient — a silver birch, a barrel, a door. Applies at the next level load.",
            ApplyTiming: SettingApplyTiming.NextLevelLoad),

        new("fx_additive_gain", LightingCategory, RuntimeCVarType.Double, "1.0",
            "How strongly the additive particle layer (fire, sparkles, spell cores — every "
            + "ONE/ONE effect) joins the scene before the bloom extract and the tonemap. "
            + "The original composited that layer scaled by its framebuffer brightness; "
            + "1.0 adds it as scene radiance. Takes effect at the next launch.",
            ApplyTiming: SettingApplyTiming.NextLaunch),

        new(Refii.Renderer.Mobile.MobileNearFog.Key, DisplayCategory, RuntimeCVarType.Bool, "true",
            "Mobile renderer, modern lighting model: keep the haze near the camera. The modern model takes "
            + "the first 128 m of the distance fog out of every surface for Godot's volumetric fog to "
            + "put back, which the mobile renderer never draws. Takes effect live.",
            Capabilities: SettingCapabilities.MobileRenderer),

        new(Refii.Lighting.Engine_LeanModern.Key, DisplayCategory, RuntimeCVarType.Bool, "false",
            "Modern lighting model: particles keep the fable model's reach, fade and light "
            + "cutoff, people and scenery draw without batches, and lamps take the reach and fade "
            + "below. Much less main-thread and GPU work for nearly the same picture. Applies at "
            + "the next launch.",
            ApplyTiming: SettingApplyTiming.NextLaunch),

        new(Refii.Lighting.Engine_LeanModern.LampReachKey, DisplayCategory, RuntimeCVarType.Double, "1",
            "Modern lighting model with lean_modern: how far lamps, torches and "
            + "effect lights reach, as a multiple of the original game's reach (0.5 to 1.5). Takes effect live."),

        new(Refii.Lighting.Engine_LeanModern.LampFadeKey, DisplayCategory, RuntimeCVarType.Double, "0",
            "Modern lighting model with lean_modern: the share of a lamp's fade "
            + "distance over which it fades out. 0 keeps the modern model's; 0.05 to 1. Takes effect live."),

        new(Refii.Lighting.Engine_InteriorSun.Key, DisplayCategory, RuntimeCVarType.Bool, "true",
            "In a level whose lighting states no sun or moon (caves, crypts), the "
            + "unlit sun is removed instead of shaded on every pixel at no brightness. "
            + "Takes effect at the sun's next update."),

        new(Refii.Renderer.Mobile.MobileNoSpotLights.Key, DisplayCategory, RuntimeCVarType.Bool, "false",
            "Mobile renderer: spot lights are not drawn, so surfaces skip the spot-light pass. Spot-lit "
            + "areas lose that light. Applies at the next launch.",
            Capabilities: SettingCapabilities.MobileRenderer,
            ApplyTiming: SettingApplyTiming.NextLaunch),

        new("cull_back_faces", VideoCategory, RuntimeCVarType.Bool, "true",
            "Draw ordinary models from their front side only, as the original game does. "
            + "Halves the pixel work on solid shapes. Off draws every surface from both "
            + "sides. Trees and leaves are always drawn from both. Takes effect on the next "
            + "level load.",
            ApplyTiming: SettingApplyTiming.NextLevelLoad),

        new("dynamic_sky_and_weather", VideoCategory, RuntimeCVarType.Bool, "false",
            "Dynamic Sky and Weather. On draws the new procedural sky — sun, moon, stars, "
            + "moving clouds — with weather that changes from visit to visit: rain, storms, "
            + "fog, overcast. Off keeps the original Fable 2 sky dome and weather as shipped."),

        new("dynamic_sky_lighting_override", VideoCategory, RuntimeCVarType.Bool, "false",
            "Use the dynamic sky's sun as the scene's directional light, with elevation-dependent colour and intensity."),

        new("dynamic_sky_cloud_shadows", VideoCategory, RuntimeCVarType.Bool, "false",
            "Clouds cast moving shadows from the sun in the modern renderer, and the sun light follows the "
            + "dynamic sky's sun so every shadow lines up with it. The game's own light colour and brightness "
            + "are kept unless Lighting Override is on. Requires Dynamic Sky and Weather."),

        new("dynamic_sky_volumetric_clouds", VideoCategory, RuntimeCVarType.Bool, "false",
            "Cloud rendering for Dynamic Sky and Weather. Off uses the 2D procedural layers. "
            + "On raymarches a 3D cloud volume with self-shadowing. Applies immediately."),

        new("dynamic_sky_weather", VideoCategory, RuntimeCVarType.String, "theme",
            "Weather override for the dynamic sky. 'theme' lets each region decide.",
            "theme,clear,partlycloudy,cloudy,overcast,rain,storm,snow,fog,lightrain,lightsnow,blizzard"),

        new("dynamic_sky_time_of_day", VideoCategory, RuntimeCVarType.String, "auto",
            "Time of day override for Dynamic Sky and Weather. Auto follows the game clock.",
            "auto,0,1,2,3,4,5,6,7,8,9,10,11,12,13,14,15,16,17,18,19,20,21,22,23"),

        new("dynamic_sky_aurora", VideoCategory, RuntimeCVarType.String, "auto",
            "Aurora: Auto gives each game night a 10% chance. On forces it at night; Off hides it.",
            "auto,on,off"),

        new("dynamic_sky_surface_weather", VideoCategory, RuntimeCVarType.Bool, "false",
            "Surface Weather: rain wets exposed terrain and meshes and forms puddles on flat areas; "
            + "snow builds up on upward-facing surfaces and melts into wetness. Off restores original materials immediately."),
    ];
}
