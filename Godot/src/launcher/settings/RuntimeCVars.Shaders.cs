using System.Collections.Generic;

namespace Refii.Launcher.Core;

public static partial class RuntimeCVarsGodot
{
    private static IEnumerable<RuntimeCVarDefinition> ShaderDefinitions() =>
    [
        new("shader_variant", DisplayCategory, RuntimeCVarType.String, "full",
            "Surface shaders: 'full' keeps every feature enabled; 'lite' compiles out unused weather, debug views, and heavy effects to free GPU registers; "
            + "'lite_flat' also drops terrain bump maps; 'ultra_low' uses simplified unshaded leaves/cutouts and vertex-lit props for maximum speed. "
            + "Applies at the next launch.",
            "full|Full,lite|Lite,lite_flat|Lite (Flat Ground),ultra_low|Ultra Low",
            ApplyTiming: SettingApplyTiming.NextLaunch),

        new("lite_extra_defines", DeveloperCategory, RuntimeCVarType.String, "",
            "Comma-separated preprocessor defines added to every lite shader build for profiling or shader experiments. "
            + "Applies at the next launch.",
            ApplyTiming: SettingApplyTiming.NextLaunch),

        new("lite_shadowless", DisplayCategory, RuntimeCVarType.Bool, "false",
            "Lite shaders: compile out Godot's shadow sampling while the settings render "
            + "no shadow map (sun_shadow_distance 0, placed_light_shadows off). Applies at the next launch.",
            ApplyTiming: SettingApplyTiming.NextLaunch),

        new("lite_bake_variants", DisplayCategory, RuntimeCVarType.Bool, "true",
            "Lite shaders: a static prop draws with a shader built for its own baked "
            + "lighting (lightmap, vertex bake, none), with the other modes and the PRT transfer "
            + "compiled out. The same picture; up to five builds of each surface shader. Applies at the next launch.",
            ApplyTiming: SettingApplyTiming.NextLaunch),

        new("lite_material_folds", DisplayCategory, RuntimeCVarType.Bool, "true",
            "Lite shaders: each model material's fixed switches (authored PBR, ORM, "
            + "self-illumination, premultiplied alpha, grass bend, and its normal map) are compiled "
            + "into its shader instead of read at draw. A surface without a normal map stops "
            + "carrying tangents too. The same picture. Applies at the next launch.",
            ApplyTiming: SettingApplyTiming.NextLaunch),

        new("lite_material_folds_low_ram", DisplayCategory, RuntimeCVarType.String, "all",
            "Lite shaders, in the low-memory tier: which of lite_material_folds' switches are "
            + "compiled in, since each mix of them is a shader build of its own. Applies at the next launch.",
            "off|Off,const|No extra builds,normal|With the normal map,all|All",
            ApplyTiming: SettingApplyTiming.NextLaunch),

        new(Refii.Models.Engine_ShaderSpecialisation.VegetationFoldsKey, DisplayCategory, RuntimeCVarType.Bool, "true",
            "Lite shaders: plants' fixed switches (leaves, grass, their own normals) are "
            + "compiled into their shaders instead of read at draw, and trees stop passing an "
            + "always-zero value between shader stages. The same picture. Applies at the next launch.",
            ApplyTiming: SettingApplyTiming.NextLaunch),

        new("lite_terrain_single_fetch", DisplayCategory, RuntimeCVarType.Bool, "true",
            "Lite ground: the fallback for ground no layer is painted on is drawn by the "
            + "splat loop's own layer fetch instead of a second copy of it, a smaller shader with "
            + "the same result. Applies at the next launch.",
            ApplyTiming: SettingApplyTiming.NextLaunch),

        new(Refii.Models.Engine_ShaderSpecialisation.TerrainBitLoopKey, DisplayCategory, RuntimeCVarType.Bool, "true",
            "Lite ground: the splat loop visits only the layers painted near each pixel "
            + "instead of stepping past every absent one. The same picture bit for bit. Applies at the next launch.",
            ApplyTiming: SettingApplyTiming.NextLaunch),

        new(Refii.Models.Engine_ShaderSpecialisation.TerrainMaxLayersKey, DisplayCategory, RuntimeCVarType.Int, "0",
            "Lite ground: at most this many of a pixel's painted layers are drawn, the "
            + "strongest, their weight rescaled so the ground keeps its brightness. "
            + "1 to 4; 0 draws them all. Applies at the next launch.",
            ApplyTiming: SettingApplyTiming.NextLaunch),

        new(Refii.Models.Engine_ShaderSpecialisation.TerrainMinWeightKey, DisplayCategory, RuntimeCVarType.Double, "0",
            "Lite ground: a painted layer weighing less than this (0 to 0.5) is not drawn and "
            + "the rest are rescaled to its weight; 0 draws every layer. Applies at the next launch.",
            ApplyTiming: SettingApplyTiming.NextLaunch),

        new(Refii.Models.Engine_ShaderSpecialisation.TerrainCliffSharpnessKey, DisplayCategory, RuntimeCVarType.Double, "0",
            "Lite ground: how much of a rock face's blend between its two projections is "
            + "given to one of them (0 to 0.45), so most faces sample one cliff texture instead of "
            + "two. 0 blends as the original. Applies at the next launch.",
            ApplyTiming: SettingApplyTiming.NextLaunch),

        new(Refii.Models.Engine_ShaderSpecialisation.TerrainTrilinearKey, DisplayCategory, RuntimeCVarType.Bool, "false",
            "Lite ground: the ground's layer and cliff textures filtered without anisotropy, "
            + "fewer texture reads where the ground is seen at a grazing angle. The far ground "
            + "turns softer. Applies at the next launch.",
            ApplyTiming: SettingApplyTiming.NextLaunch),

        new(Refii.Models.Engine_ShaderSpecialisation.TerrainVertexFogKey, DisplayCategory, RuntimeCVarType.Bool, "false",
            "Lite ground: the distance fog on the ground worked out at each corner of the "
            + "ground's mesh and blended across it, instead of at every pixel. Applies at the next launch.",
            ApplyTiming: SettingApplyTiming.NextLaunch),

        new(Refii.Models.Engine_ShaderVariant.SkipBlackLightsKey, DisplayCategory, RuntimeCVarType.Bool, "true",
            "Lite shaders: the lighting maths is skipped for lights that add nothing (Godot's "
            + "empty first slot for each light type). The same picture. Applies at the next launch.",
            ApplyTiming: SettingApplyTiming.NextLaunch),

        new(Refii.Models.Engine_GroundShading.Key, DisplayCategory, RuntimeCVarType.String, Refii.Models.Engine_GroundShading.Default,
            "Lite shaders under the modern lighting model (lighting_model = \"modern\"): how the "
            + "baked ground-contact shadow (where objects meet the ground) is fetched. 'full' on every "
            + "pixel; 'near' only on the pixels of objects within a metre of the ground; 'fast' at the objects' vertices; "
            + "'fastest' at the ground's vertices too; 'off' without it. Applies at the next launch.",
            "full|Full,near|Near the ground,fast|Fast,fastest|Fastest,off|Off",
            ApplyTiming: SettingApplyTiming.NextLaunch),

        new(Refii.Models.Engine_GroundShading.GatherKey, DisplayCategory, RuntimeCVarType.Bool, "true",
            "Surface and ground shaders under the modern lighting model: the ground-contact shadow's four "
            + "texels read with three gather instructions instead of four fetches. The same "
            + "picture. Applies at the next launch.",
            ApplyTiming: SettingApplyTiming.NextLaunch),

        new(Refii.Models.Engine_ShaderVariant.FableNoBakedAoKey, DisplayCategory, RuntimeCVarType.Bool, "true",
            "Lite shaders under the fable lighting model: the baked ambient-occlusion lookups, "
            + "which that model always runs at zero strength, are compiled out of the surface and ground "
            + "shaders. The same picture. Applies at the next launch.",
            ApplyTiming: SettingApplyTiming.NextLaunch),

        new(Refii.Models.Engine_ShaderVariant.FoldFableModelKey, DisplayCategory, RuntimeCVarType.Bool, "true",
            "Lite shaders under the fable lighting model: the lighting values that model "
            + "never changes are compiled into the surface and ground shaders instead of read per pixel. "
            + "The same picture. No effect under the modern model. Applies at the next launch.",
            ApplyTiming: SettingApplyTiming.NextLaunch),

        new(Refii.Models.Engine_ShaderVariant.NormalMapsKey, DisplayCategory, RuntimeCVarType.String, "full",
            "Lite shaders: how models' normal maps (the small bumps on walls, clothes and "
            + "props) are drawn. full: through each model's stored tangents. direct: the "
            + "shader's own bumped normal is used as is. fast: tangents worked out per pixel from the screen "
            + "instead of carried by every vertex. off: no bumps. Applies at the next launch.",
            "full|Full,direct|Direct,fast|Fast,off|Off",
            ApplyTiming: SettingApplyTiming.NextLaunch),

        new(Refii.Models.Engine_ShaderVariant.HalfPrecisionLightingKey, DisplayCategory, RuntimeCVarType.Bool, "false",
            "Lite shaders: the lighting maths' colours, light falloff and shading weights are "
            + "marked half precision (FABLE_LITE_MEDIUMP), which a mobile or integrated GPU may run faster. "
            + "Positions, distances and the specular cosine stay full precision. Nearly the same "
            + "picture; the faintest dark gradients may band. Applies at the next launch.",
            ApplyTiming: SettingApplyTiming.NextLaunch),

        new(Refii.Models.Engine_ShaderVariant.FoldModernModelKey, DisplayCategory, RuntimeCVarType.Bool, "false",
            "Shaders under the modern lighting model (lighting_model = \"modern\"): the "
            + "model's fixed blend is compiled into the surface and ground shaders. The same picture. "
            + "No effect under the fable model. Applies at the next launch.",
            ApplyTiming: SettingApplyTiming.NextLaunch),

        new(Refii.Level.Engine_AtmosphereExtinctionLut.FogKey, DisplayCategory, RuntimeCVarType.String, Refii.Level.Engine_AtmosphereExtinctionLut.FogDefault,
            "Surface and ground shaders: how distance fog transmittance is evaluated. lean/full: "
            + "the exact atmosphere formula; table: fetched from a 1D extinction lookup table built whenever the "
            + "atmosphere changes instead of worked out per pixel. Applies under the modern lighting model "
            + "only (lighting_model = \"modern\"), where it is faster; under the fable model, where it is slower, "
            + "table draws as lean. Applies at the next launch.",
            "full|Full,lean|Lean,table|Table",
            ApplyTiming: SettingApplyTiming.NextLaunch),

        new(Refii.Models.Engine_FogTrims.Key, DisplayCategory, RuntimeCVarType.Bool, "true",
            "Lite shaders with lite_fog lean: three exact trims of the fog. The sun's angle is "
            + "taken through the view matrix instead of turning every pixel's ray; the volumetric cancel is "
            + "compiled out where unused. The same picture. Applies the next time you start the game.",
            ApplyTiming: SettingApplyTiming.NextLaunch),

        new(Refii.Lighting.Engine_FableAmbientOff.Key, DisplayCategory, RuntimeCVarType.Bool, "true",
            "Lite shaders under the fable lighting model: the fable builds compiled with "
            + "ambient_light_disabled, dropping Godot's ambient block, which that model always runs at "
            + "zero. Fable 2 only. The same picture. Applies the next time you start the game.",
            ApplyTiming: SettingApplyTiming.NextLaunch),

        new(Refii.Entities.Engine_ShadowTwinDither.Key, DisplayCategory, RuntimeCVarType.Bool, "true",
            "Sun shadows: a prop batch's cast-only twin is drawn without the fade dither while it "
            + "has no fade band and has finished arriving, where the dither discards nothing, so the shadow "
            + "pass has no discard for it. The same picture. Applies the next time you start the game.",
            ApplyTiming: SettingApplyTiming.NextLaunch),

        new(Refii.Level.Engine_WaterZenith.Key, DisplayCategory, RuntimeCVarType.Bool, "true",
            "Water: the foam's sky colour straight up worked out at the water's vertices and "
            + "passed on unchanged, instead of on every foam pixel. The same picture. Applies the next "
            + "time you start the game.",
            ApplyTiming: SettingApplyTiming.NextLaunch),

        new(Refii.Level.Engine_SkyGlobals.Key, DisplayCategory, RuntimeCVarType.Bool, "true",
            "Sky: the dome reads the sun and its two scattering colours from global shader "
            + "values, so the atmosphere's 15 Hz update no longer writes the sky material. "
            + "The same picture; the dome's sun moves every frame instead of 15 times a second. Applies the next time you start the game.",
            ApplyTiming: SettingApplyTiming.NextLaunch),

        new(Refii.Models.Engine_LeanVaryings.TrimKey, DisplayCategory, RuntimeCVarType.Bool, "true",
            "Surface and ground shaders: values the vertex stage hands to the pixel stage that no pixel reads "
            + "are not handed on. The same picture bit for bit; less vertex memory. Applies at the next launch.",
            ApplyTiming: SettingApplyTiming.NextLaunch),

        new(Refii.Models.Engine_LeanVaryings.PackKey, DisplayCategory, RuntimeCVarType.Bool, "true",
            "Surface and ground shaders under the modern lighting model (lighting_model = \"modern\"): a prop's height "
            + "above the ground, its fade and its per-corner ground shadow ride the vertex colour "
            + "instead of values of their own. The same picture. Applies at the next launch.",
            ApplyTiming: SettingApplyTiming.NextLaunch),

        new(Refii.Models.Engine_LeanVaryings.FragmentWorldKey, DisplayCategory, RuntimeCVarType.Bool, "false",
            "Lite shaders: each pixel works out its world position from the camera's view of it "
            + "instead of every vertex handing it on: three values fewer per vertex. The same picture to rounding. Applies at the next launch.",
            ApplyTiming: SettingApplyTiming.NextLaunch),

        new(Refii.Models.Engine_LeanVaryings.TerrainViewFrameKey, DisplayCategory, RuntimeCVarType.Bool, "false",
            "Lite ground: each pixel works out the ground's own position and normal from the camera's "
            + "instead of every vertex handing them on, six values fewer per vertex. Within a level or two of 255. Applies at the next launch.",
            ApplyTiming: SettingApplyTiming.NextLaunch),

        new(Refii.Models.Engine_LeanVaryings.MediumpKey, DisplayCategory, RuntimeCVarType.Bool, "false",
            "Lite shaders: the small-range values the vertex stage hands on (fog, ground shadow, heights, "
            + "the ground's normal) are marked half precision. Nearly the same picture. Applies at the next launch.",
            ApplyTiming: SettingApplyTiming.NextLaunch),

        new(Refii.Models.Engine_LeanVaryings.PropFragmentWorldKey, DisplayCategory, RuntimeCVarType.Bool, "false",
            "Lite shaders: lite_fragment_world for objects only (props, buildings, people): each of their pixels "
            + "works out its world position from the camera's view of it; the ground keeps handing its own on. Applies at the next launch.",
            ApplyTiming: SettingApplyTiming.NextLaunch),

        new(Refii.Models.Engine_LeanVaryings.PackLightmapUvKey, DisplayCategory, RuntimeCVarType.Bool, "false",
            "Lite shaders under the modern lighting model with lite_pack_varyings: a solid object's "
            + "indoor light map coordinates ride the vertex colour's two free channels instead of values of their own. Applies at the next launch.",
            ApplyTiming: SettingApplyTiming.NextLaunch),

        new(Refii.Models.Engine_ShaderVariant.WorldVertexKey, DisplayCategory, RuntimeCVarType.Bool, "false",
            "Lite shaders: models' vertex shaders work in world space, so each vertex skips "
            + "multiplying the camera into its model's matrix. The same picture. Applies at the next launch.",
            ApplyTiming: SettingApplyTiming.NextLaunch),

        new(Refii.Lighting.Engine_ModernAmbientFold.Key, DisplayCategory, RuntimeCVarType.Bool, "false",
            "Lite shaders under the modern lighting model (lighting_model = \"modern\"): "
            + "Godot's own ambient light is compiled out of the surface shaders, which add the same "
            + "ambient themselves. No effect under the fable model. Applies at the next launch.",
            ApplyTiming: SettingApplyTiming.NextLaunch),

        new(Refii.Lighting.Engine_LightTable.OneRowKey, DisplayCategory, RuntimeCVarType.Bool, "true",
            "Lite shaders: each lamp's record in the light table is read in one fetch instead "
            + "of three. The same picture. Applies at the next launch.",
            ApplyTiming: SettingApplyTiming.NextLaunch),

        new(Refii.Models.Engine_CharacterCull.Key, DisplayCategory, RuntimeCVarType.Bool, "false",
            "Lite shaders: people's and creatures' cut-out and see-through surfaces (hair, "
            + "lace, fringes, hems) draw only the side facing the camera, as the original game draws "
            + "them, instead of both sides. Applies at the next launch.",
            ApplyTiming: SettingApplyTiming.NextLaunch),

        new(Refii.Models.Engine_CharacterShading.LiteKey, DisplayCategory, RuntimeCVarType.Bool, "false",
            "Lite shaders: people's and creatures' surfaces on shaders of their own without "
            + "what no character uses and with their materials' fixed switches built in. The same picture. "
            + "Applies at the next launch.",
            ApplyTiming: SettingApplyTiming.NextLaunch),

        new(Refii.Models.Engine_CharacterShading.NormalMapsKey, DisplayCategory, RuntimeCVarType.String, "full",
            "Lite shaders: how people's and creatures' normal maps are applied. 'fast' "
            + "works their tangents out per pixel instead of carrying them from every vertex; "
            + "'full' draws them as the rest of the world. Applies at the next launch.",
            "full|As the world,fast|Fast",
            ApplyTiming: SettingApplyTiming.NextLaunch),

        new(Refii.Models.Engine_CharacterShading.FragmentWorldKey, DisplayCategory, RuntimeCVarType.Bool, "false",
            "Lite shaders: people and creatures work out their world position per pixel "
            + "instead of carrying it from every vertex. The same picture to rounding. Applies at the next launch.",
            ApplyTiming: SettingApplyTiming.NextLaunch),

        new(Refii.Models.Engine_CharacterShading.GroundAoKey, DisplayCategory, RuntimeCVarType.String, "near",
            "Lite shaders: the ground's contact shadow on people's and creatures' feet. "
            + "'origin' decides which pixels are near enough the ground by their height above the feet; "
            + "'off' drops it from characters; 'near' draws it as on objects. Applies at the next launch.",
            "near|As objects,origin|From the feet,off|Off",
            ApplyTiming: SettingApplyTiming.NextLaunch),

        new(Refii.Models.Engine_FlatLeaves.Key, DisplayCategory, RuntimeCVarType.Bool, "false",
            "Trees: the lite tree shaders drawn unshaded, each leaf lit at half the sun's "
            + "full strength instead of by its own facing, plus its bake and fog as before. "
            + "Takes effect at the next launch.",
            ApplyTiming: SettingApplyTiming.NextLaunch),

        new(Refii.Models.Engine_FlatCutouts.DebugKey, DeveloperCategory, RuntimeCVarType.String, "off",
            "Testing, lite shaders: the cut-out surfaces (hedges, undergrowth, leaves) drawn wrong on "
            + "purpose to price a depth pre-pass. Takes effect at the next launch.",
            "off|Off,opaque|Opaque,depth_only|Depth only,hidden|Hidden",
            ApplyTiming: SettingApplyTiming.NextLaunch),

        new(Refii.Models.Engine_FlatCutouts.Key, DisplayCategory, RuntimeCVarType.Bool, "false",
            "Lite shaders: hedges, brambles, bushes and other cut-out objects are lit at one "
            + "level from the sun instead of at every pixel. Applies the next time the game starts.",
            ApplyTiming: SettingApplyTiming.NextLaunch),

        new(Refii.Models.Engine_FlatCutouts.SwayingKey, DisplayCategory, RuntimeCVarType.Bool, "false",
            "Lite shaders: swaying plants (nettles, ferns, flowers and grass on the wind shader) "
            + "lit at one level from the sun as flat cut-outs are. Applies the next time you start the game.",
            ApplyTiming: SettingApplyTiming.NextLaunch),

        new(Refii.Models.Engine_VertexLitProps.NoSpecularKey, DisplayCategory, RuntimeCVarType.Bool, "false",
            "With lite_vertex_lit_props: objects lit at their corners skip Godot's per-corner highlight "
            + "(every material but authored PBR). Applies at the next launch.",
            ApplyTiming: SettingApplyTiming.NextLaunch),

        new(Refii.Models.Engine_VertexLitProps.Key, DisplayCategory, RuntimeCVarType.Bool, "false",
            "Objects: the lite prop and building shaders compiled with vertex_lighting, their "
            + "direct light worked out at their corners by Godot's own light functions instead of per "
            + "pixel by the game's. Takes effect at the next launch.",
            ApplyTiming: SettingApplyTiming.NextLaunch),

        new("shader_warmup_enabled", DeveloperCategory, RuntimeCVarType.Bool, "true",
            "Compile every shader pipeline behind a preparation screen before the guest "
            + "boots. Skipping it lets pipeline compilation stall the main thread during "
            + "guest boot, which can hang the launch after any shader change.",
            ApplyTiming: SettingApplyTiming.NextLaunch),

        new("android_pipeline_warmup", DisplayCategory, RuntimeCVarType.Bool, "true",
            "Under each level's loading screen, every surface the level draws is drawn "
            + "once more beside the camera under each light count it can meet in play, "
            + "so walking compiles no pipelines. Applies at the next level load.",
            ApplyTiming: SettingApplyTiming.NextLevelLoad),

        new(Refii.Fx.Engine_ParticleVertexLighting.Key, DisplayCategory, RuntimeCVarType.Bool, "false",
            "Effects: the game's own smoke, fire and trail particles are lit at their "
            + "corners instead of at every pixel, as the original game lights them. Takes effect at the next launch.",
            ApplyTiming: SettingApplyTiming.NextLaunch),
    ];
}
