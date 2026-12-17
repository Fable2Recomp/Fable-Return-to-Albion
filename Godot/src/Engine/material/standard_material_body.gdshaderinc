// The whole of the standard material. Two shader files include it and differ in one word of their
// render mode: `standard_material.gdshader` draws both sides, `standard_material_culled.gdshader`
// culls back faces as the guest does. A render mode is fixed per shader file, so the body lives
// here once.
//
// THE MOBILE LITE VARIANT is this same body compiled with defines (each full shader plus defines,
// built and chosen at material build by Engine_ShaderVariant under `shader_variant = "lite"`). Each define
// REMOVES code at compile time — a uniform branch removes nothing from a GPU's register budget:
//   FABLE_LITE             what is dead or exactly zero in EITHER lighting model: parallax; the
//                          surface weather and cloud shadow (the variant is refused while they
//                          are on); the debug views; the shader-cost diagnostic and the zero-work
//                          A/B switch (its default side kept).
//   FABLE_LITE_MODERN      (the modern model only) the modern model's multiply-by-
//                          zero at fable_unified = 1: the PRT vertex transfer, the probe/vertex
//                          bakes, their darkening and sky tether — amb3 keeps its 0.35 share.
//                          Under the fable model that path IS the ambient, so it stays.
//   FABLE_LITE_NO_ENVMAP   the environment-cube block (a material that binds none).
//   FABLE_LITE_NO_SPEC     the whole specular path — fetch, ORM reconstruction, reflection and the
//                          per-light Phong lobe — for a material whose specular colour is zero.
#ifdef FABLE_LITE_MODERN
#ifndef FABLE_LITE
#define FABLE_LITE
#endif
#endif
#ifdef FABLE_LITE_VERTEX_LIT_NO_SPEC
#ifndef FABLE_LITE_NO_SPEC
#define FABLE_LITE_NO_SPEC
#endif
#endif
#ifdef FABLE_LITE_NO_SPEC
#ifndef FABLE_LITE
#define FABLE_LITE
#endif
#endif
// Lossless specular strip for Full shaders without forcing FABLE_LITE (keeps parallax, full normal maps, debug views).
// Keep v_specular alive while dynamic surface weather is active, because rain wetness writes specular reflectance.
#if defined(FABLE_LITE_NO_SPEC) || (defined(FABLE_SPEC_NO_SPECULAR) && (defined(FABLE_LITE) || defined(FABLE_TRANSLUCENT) || defined(FABLE_SPEC_NO_WEATHER)))
#define FABLE_NO_SPEC_PATH
#endif
// Prop vertex-space and normal-map switches (must precede fable_lighting so FABLE_MODEL_HEIGHT marks FABLE_VARY_PROPS).
#ifdef FABLE_LITE_WORLD_VERTEX
render_mode world_vertex_coords;
#define FABLE_WORLD_VERTEX
#endif
#ifdef FABLE_WORLD_VERTEX
#define FABLE_MODEL_HEIGHT(v) (dot((v) - MODEL_MATRIX[3].xyz, MODEL_MATRIX[1].xyz) / dot(MODEL_MATRIX[1].xyz, MODEL_MATRIX[1].xyz))
#define FABLE_MODEL_UP normalize(MODEL_MATRIX[1].xyz)
#define FABLE_MODEL_NORMAL normalize(NORMAL)
#else
#define FABLE_MODEL_HEIGHT(v) (v).y
#define FABLE_MODEL_UP vec3(0.0, 1.0, 0.0)
#define FABLE_MODEL_NORMAL NORMAL
#endif
#if defined(FABLE_LITE_NM_DERIV) || defined(FABLE_LITE_NM_FRAME_ONLY)
#ifndef FABLE_LITE_NM_DIRECT
#define FABLE_LITE_NM_DIRECT
#endif
#endif

#if (defined(FABLE_TRANSLUCENT) || (!defined(FABLE_LITE) && !defined(FABLE_TREE_WIND) && !defined(FABLE_WIND))) && !defined(FABLE_SPEC_NO_GLASS)
#define FABLE_GLASS_ENABLED
#endif

#if !defined(FABLE_SOLID) && !defined(FABLE_TRANSLUCENT) && CURRENT_RENDERER == RENDERER_FORWARD_PLUS
render_mode depth_prepass_alpha;
#endif

#include "res://src/Engine/material/fable_lighting.gdshaderinc"
#include "res://src/Engine/material/fable_dither.gdshaderinc"
#include "res://src/Engine/level/environment/fable_atmosphere.gdshaderinc"
#if !defined(FABLE_LITE) && !defined(FABLE_TRANSLUCENT) && !defined(FABLE_SPEC_NO_WEATHER)
#include "res://src/Engine/level/environment/dynamic/dynamic_surface_weather.gdshaderinc"
#endif
#ifndef FABLE_NO_MIRROR_CLIP
#include "res://src/Engine/level/water/fable_mirror_clip.gdshaderinc"
#endif
#ifdef FABLE_TREE_WIND
#include "res://src/Engine/material/fable_tree_sway.gdshaderinc"
#endif
#ifdef FABLE_GLASS_ENABLED
#include "res://src/Engine/material/fable_glass.gdshaderinc"
#endif
#if defined(FABLE_GLASS_ENABLED) && !defined(FABLE_LITE)
#include "res://src/Engine/level/environment/fable_roofs.gdshaderinc"
#endif

// NOT source_color. Fable decodes its colour textures by SQUARING them, not with the sRGB
// transfer function — PSHADER_STANDARDMATERIAL_..._AMB1, recompiled out of Shaders.sbk, reads
// the diffuse raw and does `r4.yzw = r4.yzw * r4.yzw`, and the specular the same. That is a
// gamma of exactly 2.0; sRGB is ~2.4 with a linear toe near black, so `source_color` was
// darkening every midtone relative to the original and lifting the darks.
//
// Note the swizzle in the guest's line: rgb only. Alpha is left alone, which matters because
// it is the scissor threshold.
uniform sampler2D albedo_tex : hint_default_white, filter_linear_mipmap_anisotropic;
uniform sampler2D normal_tex : hint_normal, filter_linear_mipmap_anisotropic;
uniform sampler2D emission_tex : hint_default_black, filter_linear_mipmap_anisotropic;

// BLACK, not white. An unbound specular map has to contribute nothing — the guest's own fallback
// for this slot is a 16x16 transparent black texture, which is also how its identity as the
// specular slot was settled.
uniform sampler2D specular_tex : hint_default_black, filter_linear_mipmap_anisotropic;

/// The environment cube, sampled by the reflection vector. 36 of these ship; 526 material records
/// name one.
///
/// Bound to s14 in the guest and sampled with `tfetchCube` by ALL 192
/// PSHADER_STANDARDMATERIAL permutations — none of them branch on `g_NeedsEnvmapping`, which is
/// defined as bit 22 of the bool word and read by not one shader. So the binding is the gate, not
/// the flag: a material naming no cube gets the guest's fallback and the term multiplies out to
/// nothing. `has_envmap` reproduces that, and the specular weight below makes it doubly true.
uniform samplerCube envmap_tex : filter_linear_mipmap;

uniform bool has_normal = false;
uniform bool has_emission = false;
uniform bool has_specular = false;
uniform bool has_envmap = false;

/// A packed ORM texture: R = ambient occlusion, G = roughness, B = metallic.
///
/// OFF unless the player asks for it, because for shipped data it changes nothing. Fable 2 has no
/// AO map and no metallic map, so R and B are constants and G is the same roughness this shader
/// already derives from the specular alpha. It is here for §25 phase 5, when those maps start
/// being generated instead of being absent.
///
/// It does NOT replace the specular map. There is no ORM slot for specular colour, and that
/// colour is also what weights the environment reflection.
uniform sampler2D orm_tex : hint_default_white, filter_linear_mipmap_anisotropic;
uniform bool has_orm = false;

/// Flag indicating that the material uses modern authored PBR assets rather than legacy 2008 Blinn-Phong.
/// When true: albedo is linearized from sRGB, authored Roughness/Metallic/AO are preserved, and reflection probes contribute.
uniform bool is_pbr = false;

// Whether the ORM's alpha carries a SOLVED height. The heightless sentinel is opaque white —
// read as relief it is +0.5 everywhere, a permanent view-dependent UV shift on surfaces with no
// relief at all — so parallax runs only when the packer says the channel is real.
uniform bool has_height = false;

/// How far the ORM's height channel displaces the texture coordinates.
///
/// PARALLAX IS THE CONSUMER THE HEIGHT WAS BUILT FOR. Engine_TexHeight solves a height field out of
/// the normal map's gradient and packs it in the ORM's alpha, and until something samples it the
/// solve is a cost with no picture attached.
///
/// 0.02 because the height is normalised to its own range, not to a physical depth. Poisson fixes a
/// gradient and leaves the additive constant free, so there is no absolute scale to inherit and the
/// displacement has to be chosen. A twentieth of a UV unit reads as surface relief at the distances
/// Fable 2's surfaces are seen from; more starts to swim at grazing angles, which is offset
/// mapping's characteristic failure.
uniform float parallax_scale : hint_range(0.0, 0.1) = 0.02;
uniform bool alpha_scissor_on = false;
uniform float alpha_scissor_threshold = 0.25;

uniform bool premultiplied_alpha = false;

uniform bool foliage_normals = false;

/// The exponent where the specular map's alpha is 0 and 1: the shader's c24.x and c24.y.
///
/// THE SHIPPED DATA STATES ONE PAIR AND ONLY ONE: (1, 100) on every single one of the 9,293
/// material records, from a stored minimum of 1.0 and a stored RANGE of 99.0. So the exponent is
/// driven entirely by the specular map's alpha, and the material contributes no variation to it.
///
/// A field that never varies is a field worth doubting, so this was tested rather than accepted:
/// the whole 45-byte block was captured and its other floats counted, and they are authored values
/// too — exactly 0.0 in most slots, with 0.4 and 4.703 appearing in two of them. Misaligned reads
/// do not produce clean round numbers like 1.0 and 99.0 next to exact zeroes; they produce
/// denormals and 10^30. The block is being split correctly and Fable 2's exporter simply writes a
/// near-constant scalar block.
///
/// They stay uniforms rather than becoming constants because the material states them, and a mod
/// or a later asset revision that varies them should work without a shader change.
uniform float spec_power_min = 1.0;
uniform float spec_power_max = 100.0;

/// How much of the self-illumination map is added: the shader's c24.z.
///
/// Also invariant in the shipped data — exactly 1.0 on all 9,293 records — so the map's own
/// intensity is what carries the effect.
uniform float self_illum_scale = 1.0;

const vec3 LUMA = vec3(0.2126, 0.7152, 0.0722);

/// Whether this surface sways (the mesh header's movement byte 1 with an amplitude): the WIND1
/// pair. The amplitude's VALUE is the scene's, folded into fable_wind_factors (Engine_SceneWind);
/// here it is the gate.
uniform float wind_amplitude : hint_range(0.0, 0.5) = 0.0;

/// g_SwaySpeed: the mesh header's own speed (.mdl +84), unclamped as the title takes it.
uniform float wind_speed = 1.0;

/// A tree (movement mode 2): the TRUNK1 pair every shipped tree draws, leaves included —
/// Lambert without specular, and the ambient darkening only with its own normal map.
global uniform int fable_light_debug;

// False evaluates the original zero-color work for same-process profiling only.
global uniform bool fable_zero_specular_work;

uniform bool foliage = false;

/// Repeated scatter (grass, MeshKind 4): the GRASS1 pair, which has no specular and no
/// ambient normal-map darkening.
uniform bool grass = false;

/// g_NormalMapGradient_Enable_Factor_Offset as (enable, factor, offset) in model height
/// (`sub_82233570`; built from the header's gradient in Engine_MdlMaterial.ApplyVegetation).
uniform vec3 grass_normal_gradient = vec3(0.0);

global uniform vec3 fable_wind_direction;
global uniform vec2 fable_wind_factors;


// A MATERIAL'S OWN FLAGS AS CONSTANTS, for a lite build specialised to them
// (Engine_ShaderSpecialisation, `lite_material_folds`): a flag is a uniform the material sets once
// at build and never again, so a build drawn only by materials with the flag off can fold it.
// Unspecialised, each reads its uniform as before.
#ifdef FABLE_SPEC_NOT_PBR
#define FABLE_IS_PBR false
#else
#define FABLE_IS_PBR is_pbr
#endif
#ifdef FABLE_SPEC_NO_ORM
#define FABLE_HAS_ORM false
#else
#define FABLE_HAS_ORM has_orm
#endif
#ifdef FABLE_SPEC_NO_EMISSION
#define FABLE_HAS_EMISSION false
#else
#define FABLE_HAS_EMISSION has_emission
#endif
#ifdef FABLE_SPEC_NOT_PREMULTIPLIED
#define FABLE_PREMULTIPLIED false
#else
#define FABLE_PREMULTIPLIED premultiplied_alpha
#endif
// No normal map: the fetch, the tangent frame and NORMAL_MAP itself go, so Godot drops the
// tangent and binormal from the vertex stage too.
#ifdef FABLE_SPEC_NO_NORMAL_MAP
#define FABLE_HAS_NORMAL false
#else
#define FABLE_HAS_NORMAL has_normal
#endif
#ifdef FABLE_SPEC_NO_GRASS_BEND
#define FABLE_GRASS_BEND false
#else
#define FABLE_GRASS_BEND (grass_normal_gradient.x > 0.5)
#endif
// The vegetation family's flags (`lite_vegetation_folds`), each folded to the value its build's
// materials hold; set once in Engine_MdlMaterial.ApplyVegetation, never written again.
#ifdef FABLE_SPEC_FOLIAGE
#define FABLE_FOLIAGE true
#else
#ifdef FABLE_SPEC_NOT_FOLIAGE
#define FABLE_FOLIAGE false
#else
#define FABLE_FOLIAGE foliage
#endif
#endif
#ifdef FABLE_SPEC_GRASS
#define FABLE_GRASS true
#else
#ifdef FABLE_SPEC_NOT_GRASS
#define FABLE_GRASS false
#else
#define FABLE_GRASS grass
#endif
#endif
#ifdef FABLE_SPEC_FOLIAGE_NORMALS
#define FABLE_FOLIAGE_NORMALS true
#else
#ifdef FABLE_SPEC_NO_FOLIAGE_NORMALS
#define FABLE_FOLIAGE_NORMALS false
#else
#define FABLE_FOLIAGE_NORMALS foliage_normals
#endif
#endif
// A tree's transfer is the constant zero (vertex() below): FABLE_SPEC_TREE_NO_TRANSFER drops the
// varying and its test instead of interpolating four zeros.
#if !defined(FABLE_LITE_MODERN) && !defined(FABLE_MODERN_DIRECT)
#if (defined(FABLE_TREE_WIND) && defined(FABLE_SPEC_TREE_NO_TRANSFER)) || defined(FABLE_TRANSFER_CONSTANT)
#else
#define FABLE_TRANSFER_VARYING
#endif
#endif

/// THE SPECULAR TERMS, HANDED TO `light()`. Godot's `light()` cannot reach a fragment local, and
/// the guest's specular is Phong over the material's own maps, so the colour and the exponent
/// travel as varyings — the same arrangement `standard_material_phong` uses.
/// rgb: the entity's stated TINT — CECGraphicAppearance+80 (SetTintColour, and the corpse tint
/// every creature death sets through `sub_82573570`), which the guest binds to
/// `g_StandardMaterialTintColour` (PS c49, `sub_82220CA8`). Its shader multiplies the summed
/// diffuse, self-illumination and reflection by `.xyz` before the atmosphere; `.w` is never read.
instance uniform vec4 entity_tint = vec4(1.0);

/// THE TWIN'S ALPHA REFERENCE AT 255: an entity whose definition states DisableAlphaDepthWrites
/// (CECGraphicAppearance +192; Engine_EntityAppearance). The twin's reference (+228, 254 from
/// `sub_82AA2658`) binds as ALPHAREF under GREATER on every alpha-tested draw that is not a cutout
/// only (`sub_822251D8` 0x82225ac4); at 255 none passes, so such a surface writes neither colour
/// nor depth and a translucent one keeps only its blended pass (FABLE_TRANSLUCENT, unscissored).
/// The materials state that reference as their threshold, Engine_MdlMaterial.OpaquePassAlpha
/// (254.5/255), and a cutout only its own 128.5/255, so a threshold above
/// FABLE_TWIN_ALPHA_REF_FROM is the twin's. Pinned clear of the unhinted 0..6 and the pins 9..15.
instance uniform bool entity_no_alpha_depth : instance_index(7) = false;
instance uniform float fable_surface_indoor : instance_index(8) = 0.0;
#define FABLE_TWIN_ALPHA_REF_FROM 0.75

#ifndef FABLE_NO_SPEC_PATH
varying vec3 v_specular;
varying float v_specular_power;
#endif
#ifdef FABLE_GLASS_ENABLED
// Fragment -> Light varyings (written ONLY in fragment()):
// v_glass_params: x=smoothness, y=fresnel, z=alpha_comp, w=glass_pane_mask.
varying vec4 v_glass_params;
varying vec3 v_glass_normal;
#ifdef FABLE_TRANSLUCENT
varying vec3 v_glass_geo_normal;
#endif
#endif

/// The PRT ambient, computed per vertex as the guest's AMB2 vertex shader does; a = present.
/// Not in FABLE_LITE_MODERN: the modern model multiplies every probe bake by zero.
#ifdef FABLE_TRANSFER_VARYING
varying FABLE_VARY_MP vec4 v_transfer;
#endif

/// A TREE'S PER-PLACEMENT FADE (`sub_8220AF90`; Engine_PropDrawRange.TreeBand stamps the band):
/// (start, 1/length, power) in and (end, 1/length, power) out, measured from the main camera to
/// this copy's own box centre — per copy, so a batch fades tree by tree as the title's does.
/// End 0 is no tree band. A TIER-CULLED PROP carries the same out band at its cull radius
/// (Engine_PropFade.SetRadius, centre = its origin in a batch), so a cell's undergrowth dithers in
/// copy by copy as each crosses into range instead of appearing with the cell.
/// PINNED SLOTS, the same four in shadow_caster.gdshader. A prop's cast-only twin is one instance
/// holding the caster material (its merged surface) and the body's own material (each alpha-cut
/// surface it keeps, Engine_ShadowProxy.Build). Godot numbers unhinted instance uniforms in
/// declaration order, so unpinned the caster had these at 0..3 and the body at 7..10: one slot
/// set per name, the kept surfaces read slots nobody wrote, and every rebuild warned. 10..13 sit
/// above this body's own unhinted seven (fable_lighting's six, the tint) and below the classic
/// shaders' pins (14, 15).
instance uniform vec4 xr_tree_fade_in : instance_index(10) = vec4(0.0);
instance uniform vec4 xr_tree_fade_out : instance_index(11) = vec4(0.0);
instance uniform vec3 xr_tree_centre : instance_index(12) = vec3(0.0);
/// A PROP'S ARRIVAL: 0 the frame its mesh stood, 1 after Engine_PropFade.ArrivalSeconds, so a copy
/// the streamer delivers inside its radius dithers in instead of popping. 1 is standing.
instance uniform float xr_fade_alpha : instance_index(13) = 1.0;
#ifdef FABLE_TREE_FADE_VARYING
varying FABLE_TREE_FADE_QUAL float v_tree_fade;
#endif
varying float v_combined_ao;
#if (!defined(FABLE_LITE) || !defined(FABLE_SOLID)) && !(defined(FABLE_SPEC_NOT_GRASS) && defined(FABLE_SPEC_NOT_FOLIAGE))
varying float v_model_height;
#endif
#ifdef FABLE_LITE_VERTEX_FOG
varying FABLE_VARY_MP vec3 v_fog_t;
varying FABLE_VARY_MP vec3 v_fog_c;
#endif
#ifdef FABLE_GROUND_AO_VARYING
varying FABLE_VARY_MP vec4 v_prop_ground_ao;
#elif defined(FABLE_GROUND_HEIGHT_VARYING)
varying FABLE_VARY_MP float v_prop_ground_height;
#endif
#if defined(FABLE_LITE_FLAT_LEAVES) || defined(FABLE_GLASS_ENABLED)
global uniform vec3 fable_sun_colour;
#endif
#ifdef FABLE_GLASS_ENABLED
global uniform vec3 fable_sun_toward;
#endif

void vertex() {
#ifdef FABLE_TRANSFER_VARYING
#if defined(FABLE_TREE_WIND) || defined(FABLE_SPEC_NO_PRT)
    // A tree carries its wind lanes in CUSTOM1..3 (Engine_MdlTreeStreams), not transfer; a
    // FABLE_SPEC_NO_PRT build draws instances that state another bake mode, or a mesh without CUSTOM0.
    v_transfer = vec4(0.0);
#else
    v_transfer = FABLE_UNIFIED < 0.5
        ? fable_transfer(CUSTOM0, CUSTOM1, CUSTOM2, mat3(MODEL_MATRIX))
        : vec4(0.0);
#endif
#endif
#ifndef FABLE_TRANSLUCENT
    // GRASS1's normal gradient (VS 0453 1314-1371, PS 0487 1279-1287): w = saturate(height x
    // factor + offset) bends the normal toward the instance's up, and the pixel stage bends
    // the vertex normal toward that again by the same w.
    if (FABLE_GRASS_BEND) {
        float w = clamp((FABLE_MODEL_HEIGHT(VERTEX) * grass_normal_gradient.y) + grass_normal_gradient.z, 0.0, 1.0);
        vec3 bent = normalize(mix(FABLE_MODEL_NORMAL, FABLE_MODEL_UP, w));
        NORMAL = normalize(mix(FABLE_MODEL_NORMAL, bent, w));
    }
#endif
#if (!defined(FABLE_LITE) || !defined(FABLE_SOLID)) && !(defined(FABLE_SPEC_NOT_GRASS) && defined(FABLE_SPEC_NOT_FOLIAGE))
    v_model_height = FABLE_MODEL_HEIGHT(VERTEX);
#endif
    float tree_fade = 1.0;
    // FABLE_SOLID never carries a band: a tree is .mdl byte 77 == 2, which hands every one of
    // its surfaces, LOD1 included, to the two-sided or wind shader (Engine_MdlMaterial), and a
    // solid prop's dither would cost Godot's shared depth-only shadow material (it discards).
#ifndef FABLE_SOLID
    tree_fade = xr_fade_alpha;
    if (xr_tree_fade_out.x > 0.0) {
        float d = distance(MAIN_CAM_INV_VIEW_MATRIX[3].xyz, (MODEL_MATRIX * vec4(xr_tree_centre, 1.0)).xyz);
        float fade_in = xr_tree_fade_in.y > 0.0
            ? pow(clamp((d - xr_tree_fade_in.x) * xr_tree_fade_in.y, 0.0, 1.0), xr_tree_fade_in.z)
            : 1.0;
        float fade_out = pow(clamp((xr_tree_fade_out.x - d) * xr_tree_fade_out.y, 0.0, 1.0), xr_tree_fade_out.z);
        tree_fade *= fade_in * fade_out;
    }
#endif
#ifndef FABLE_TREE_FADE_NONE
    v_tree_fade = tree_fade;
#endif
    // GUARDED BY AN `if`, NOT AN EARLY `return`. Godot rejects the latter outright — "Using
    // 'return' in the 'vertex' processor function is incorrect" — and the shader then fails to
    // compile as a whole, taking every uniform with it.
    // FABLE_WIND ONLY (standard_material_wind.gdshader). The write below sets `uses_vertex` on
    // the compiled shader, which refuses Godot's shared depth-only shadow material
    // (scene_shader_forward_clustered.h:344), and its TIME read makes the material "animated",
    // which keeps every light whose shadow pass holds the surface dirty on every frame
    // (renderer_scene_cull.cpp, `_light_instance_update_shadow`). Only a surface that sways
    // carries it: `Engine_MdlMaterial.ApplyWind` hands that surface the wind shader.
#ifdef FABLE_WIND
    if (wind_amplitude > 0.0) {
        // THE WIND1 VERTEX SHADER (blob 0455 1328-1424), in the guest's world axes:
        //   f = frac(origin.x + origin.y)                  — the copy's world position (batch +
        //                                                    instance translation)
        //   c = cos(1 + f - T x SwaySpeed x (1 + 0.1 f))
        //   offset = c x (WD0 x WF.x + (-0.35, 1.53, 0) x WF.y) x saturate(5 x model height)
        // WD0 and WF are the scene's (Engine_SceneWind); the guest's x is our -x, its y our z.
        vec3 origin = MODEL_MATRIX[3].xyz;
        float f = fract(origin.z - origin.x);
        float c = cos(1.0 + f - (TIME * wind_speed * (1.0 + (0.1 * f))));
        vec3 g = c * ((fable_wind_direction * fable_wind_factors.x) + (vec3(-0.35, 1.53, 0.0) * fable_wind_factors.y));
        vec3 world_offset = vec3(-g.x, g.z, g.y) * clamp(5.0 * FABLE_MODEL_HEIGHT(VERTEX), 0.0, 1.0);
#ifdef FABLE_WORLD_VERTEX
        VERTEX += world_offset;
#else
        VERTEX += inverse(mat3(MODEL_MATRIX)) * world_offset;
#endif
    }
#endif

#ifdef FABLE_TREE_WIND
    // The title's tree wind: measured per copy to the same centre as the fade; `fable_tree_sway_far <= 0` keeps full sway.
    float sway_keep = fable_tree_sway_keep(
        distance(MAIN_CAM_INV_VIEW_MATRIX[3].xyz, (MODEL_MATRIX * vec4(xr_tree_centre, 1.0)).xyz));
    if (sway_keep > 0.0) {
#ifdef FABLE_WORLD_VERTEX
        VERTEX += mat3(MODEL_MATRIX) * (fable_tree_sway(vec3(0.0), CUSTOM1, MODEL_MATRIX) * sway_keep);
#else
        VERTEX = mix(VERTEX, fable_tree_sway(VERTEX, CUSTOM1, MODEL_MATRIX), sway_keep);
#endif
    }
#endif

    // After the wind: the light table measures to where the vertex is drawn.
#ifdef FABLE_WORLD_VERTEX
    vec3 world_at = VERTEX;
#else
    vec3 world_at = (MODEL_MATRIX * vec4(VERTEX, 1.0)).xyz;
#endif
#ifdef FABLE_WORLD_VARYING
    fable_world = world_at;
#endif
#ifdef FABLE_LITE_VERTEX_FOG
    vec3 fog_t = vec3(1.0);
    vec3 fog_c = vec3(0.0);
    fable_atmosphere_terms_for((VIEW_MATRIX * vec4(world_at, 1.0)).xyz, INV_VIEW_MATRIX, !FABLE_FOLIAGE, fog_t, fog_c);
    v_fog_t = fog_t;
    v_fog_c = fog_c;
#endif
#ifdef FABLE_VERTEX_GROUND_AO
#ifdef FABLE_GROUND_AO_IN_COLOR
    COLOR.rba = fable_vertex_prop_ground_ao(COLOR.a, world_at).xyz;
#else
    v_prop_ground_ao = fable_vertex_prop_ground_ao(COLOR.a, world_at);
#endif
#elif defined(FABLE_NEAR_GROUND_AO)
#ifdef FABLE_SPEC_GROUND_FROM_ORIGIN
    v_prop_ground_height = max(world_at.y - MODEL_MATRIX[3].y, 0.0);
#else
    v_prop_ground_height = fable_vertex_prop_ground_ao(COLOR.a, world_at).y;
#endif
#endif
#ifdef FABLE_PROP_VERTEX_OUT
    FABLE_PROP_VERTEX_OUT
#endif
#if defined(FABLE_DEBUG_CUTOUTS_HIDDEN) && !defined(FABLE_SOLID) && !defined(FABLE_TRANSLUCENT)
    POSITION = vec4(4.0, 4.0, 0.5, 1.0);
#elif !defined(FABLE_NO_MIRROR_CLIP)
#ifdef FABLE_WORLD_VERTEX
    POSITION = fable_mirror_clip_position(world_at, VIEW_MATRIX * vec4(world_at, 1.0), PROJECTION_MATRIX, CAMERA_POSITION_WORLD);
#else
    POSITION = fable_mirror_clip_position(world_at, MODELVIEW_MATRIX * vec4(VERTEX, 1.0), PROJECTION_MATRIX, CAMERA_POSITION_WORLD);
#endif
#endif
}

void fragment() {
    // D3D12 / Intel Arc DXIL warning (godot#118719 / #120857 / PR #122994):
    // NEVER emit `discard;` in Forward+ PASS_MODE_COLOR (`!MODE_RENDER_DEPTH`), and NEVER wrap
    // screen-space derivatives in `if (!IN_SHADOW_PASS)` (in Forward+, `IN_SHADOW_PASS` is a
    // runtime UBO flag, not a compile-time constant). Precompute derivatives unconditionally at
    // top of `fragment()`, gate heavy Stage-2 work behind `if (!should_discard)` using explicit
    // `textureGrad`/`textureLod`, and under Forward+ use `render_mode depth_prepass_alpha` +
    // `ALPHA = should_discard ? 0.0 : fable_instance_fade` (zero color-pass `discard;`).
    vec2 base_uv_dx = dFdx(UV);
    vec2 base_uv_dy = dFdy(UV);
    vec3 geom_cross = cross(dFdx(VERTEX), dFdy(VERTEX));
#if defined(FABLE_LITE_NM_DERIV) && !defined(FABLE_SPEC_NO_NORMAL_MAP)
    // The phone's fast normal maps (standard_lite_normal_map) rebuild the frame from VERTEX's two
    // derivatives: taken here with the rest, never inside the per-pixel `if (!should_discard)`.
    vec3 lite_dp1 = dFdx(VERTEX);
    vec3 lite_dp2 = dFdy(VERTEX);
#endif

    ALBEDO = vec3(0.5);
    EMISSION = vec3(0.0);
#if defined(FABLE_TRANSLUCENT) || (!defined(FABLE_SOLID) && CURRENT_RENDERER == RENDERER_FORWARD_PLUS)
    float fable_instance_fade = ALPHA;
    ALPHA = 0.0;
#endif
    METALLIC = 0.0;
    ROUGHNESS = 1.0;
    SPECULAR = 0.0;
#ifndef FABLE_NO_SPEC_PATH
    v_specular = vec3(0.0);
    v_specular_power = 1.0;
#endif
    v_combined_ao = 1.0;
#ifdef FABLE_GLASS_ENABLED
    v_glass_params = vec4(0.0);
    v_glass_normal = vec3(0.0, 0.0, 1.0);
#ifdef FABLE_TRANSLUCENT
    v_glass_geo_normal = vec3(0.0, 0.0, 1.0);
#endif
#endif

    bool should_discard = false;

    // The tree fade, as an ordered 4x4 dither (Godot's own pattern style; the title's is a 2x2
    // alpha-to-mask). A copy past its band is wholly discarded. Not in FABLE_SOLID: a discard
    // there refuses the shared depth-only shadow material, and no culled surface has a band.
#if !defined(FABLE_SOLID) && !defined(FABLE_DEBUG_CUTOUTS_OPAQUE)
    if (v_tree_fade < 0.999) {
        if (v_tree_fade <= fable_bayer_threshold(FRAGCOORD.xy)) {
            should_discard = true;
        }
    }
#endif

    // Stage 1: Coverage & Albedo. Bayer-discarded fragments/quads skip parallax and albedo_tex.
    if (!should_discard) {
    // PARALLAX FIRST, because every other fetch below has to use the displaced coordinate — a
    // shader that offset only the albedo would slide the colour off its own normal and specular.
    //
    // OFFSET MAPPING, not the full occlusion march. One tap and no loop, which matters because this
    // runs on every surface in the world; the march buys self-occlusion at a cost this does not
    // need to pay for what is fundamentally a derived, band-limited height.
    vec2 uv = UV;
#if !defined(FABLE_LITE) && !defined(FABLE_TRANSLUCENT)
    if (FABLE_HAS_ORM && has_height && parallax_scale > 0.0) {
        float view_dist_sq = dot(VERTEX, VERTEX);
        if (view_dist_sq < 324.0) {
            float par_fade = clamp((18.0 - sqrt(view_dist_sq)) * (1.0 / 6.0), 0.0, 1.0);
            // The view direction in TANGENT space. Godot gives VIEW in view space, and the tangent
            // frame beside it, so the three dots are the change of basis.
            vec3 tangent_view_raw = vec3(dot(VIEW, TANGENT), dot(VIEW, BINORMAL), dot(VIEW, NORMAL));
            vec3 tangent_view = dot(tangent_view_raw, tangent_view_raw) > 1e-8
                ? normalize(tangent_view_raw)
                : vec3(0.0, 0.0, 1.0);

            // Centred on 0.5, so a texel at the solved mean does not move at all and the relief
            // displaces both ways around it.
            float relief = textureGrad(orm_tex, UV, base_uv_dx, base_uv_dy).a - 0.5;

            // tangent_view.z FLOORED. It goes to zero at grazing incidence and the offset would go to
            // infinity — the smear that makes bad parallax obvious.
            uv = UV + (tangent_view.xy * (relief * parallax_scale * par_fade) / max(tangent_view.z, 0.4));
        }
    }
#endif

    vec4 alb = textureGrad(albedo_tex, uv, base_uv_dx, base_uv_dy);
    // FABLE_SOLID: no discard either — the second thing that refuses the shared shadow material.
    // A culled material has an albedo without alpha, so its scissor is never on (see vertex()).
#if !defined(FABLE_SOLID) && !defined(FABLE_DEBUG_CUTOUTS_OPAQUE)
    if (alpha_scissor_on && (alb.a < alpha_scissor_threshold ||
            (entity_no_alpha_depth && alpha_scissor_threshold > FABLE_TWIN_ALPHA_REF_FROM))) {
        should_discard = true;
    }
#endif
#ifdef FABLE_TRANSLUCENT
    if (alb.a <= 0.001 ||
        (!entity_no_alpha_depth &&
         alpha_scissor_threshold > FABLE_TWIN_ALPHA_REF_FROM &&
         alb.a >= alpha_scissor_threshold)) {
        should_discard = true;
    }
#endif

    // Stage 2: Heavy Shading & Secondary Textures. Cutout/faded fragments skip all remaining ALU/taps.
    // Keep the same vertex shader, parallax coordinate and alpha coverage during the diagnostic.
    // Only the work after coverage is bypassed; this deliberately changes the visible material.
    if (should_discard) {
        ALBEDO = vec3(0.0);
#ifdef FABLE_TRANSLUCENT
        EMISSION = vec3(0.0);
        ALPHA = 0.0;
#endif
    }
#ifdef FABLE_TRANSLUCENT
    else {
        // ALPHA ENTERS AS THE INSTANCE'S FADE (GeometryInstance3D.Transparency: an entity's stated
        // opacity, Engine_EntityAppearance; exactly 1.0 for a node at rest), so it is multiplied, not
        // replaced. The title's blended pass takes the opacity in c26 (`sub_822251D8` 0x82225374..
        // 0x822253BC splats material+0x44 x opacity, stored at 0x82225BA0) and its pixel shaders end
        // `oC0.w = c26.w * alpha`; written over, a faded hero's hair cards stayed fully drawn.
        ALPHA = fable_instance_fade * alb.a;
    }
#endif
#ifndef FABLE_LITE
    if (!should_discard && (fable_shader_cost_diagnostic & 2) == 0) {
#else
    if (!should_discard) {
#endif
    // Gamma 2.0 by squaring for legacy assets; standard sRGB linear decode for authored PBR.
    // Alpha stays raw — it was tested above as the artist authored it.
    if (FABLE_IS_PBR) {
        alb.rgb = mix(
            alb.rgb / 12.92,
            pow((alb.rgb + vec3(0.055)) / 1.055, vec3(2.4)),
            step(vec3(0.04045), alb.rgb)
        );
    } else {
        alb.rgb *= alb.rgb;
    }

    if (FABLE_PREMULTIPLIED) {
        alb.rgb /= max(alb.a * alb.a, 1e-6);
    }

    ALBEDO = alb.rgb;

    // TWO-SIDED GEOMETRY NEEDS A TWO-SIDED NORMAL, and this shader is `cull_disabled`.
    //
    // A back-facing triangle keeps the normal it was authored with, which points away from the
    // viewer — so the diffuse term collapses to zero and the surface takes no direct light at
    // all, only ambient. On a closed prop that never shows, because you never see its back
    // faces. On FOLIAGE it is most of what you see: a grass tuft or a flower is intersecting
    // single-thickness cards, so about half of every plant was lit and the other half was not,
    // which reads as flat, patchy and wrongly coloured rather than as a lighting bug.
    //
    // Flipped before the bake below as well, because the probe SH is evaluated for a direction
    // too and a back face was sampling the wrong lobe of it.
    float side = 1.0;
    if (!FABLE_FOLIAGE_NORMALS) {
        side = fable_normal_side_precomputed(NORMAL, geom_cross, VIEW);
        NORMAL *= side;
#if (!defined(FABLE_SPEC_NO_NORMAL_MAP) || (!defined(FABLE_LITE) && !defined(FABLE_TRANSLUCENT) && !defined(FABLE_SPEC_NO_WEATHER))) && !defined(FABLE_LITE_NM_DERIV)
        BINORMAL *= side;
#endif
    }

    float ndotn = 1.0;
    vec3 nm = vec3(0.5, 0.5, 1.0);
    vec3 mapped_view = NORMAL;
#ifndef FABLE_SPEC_NO_NORMAL_MAP
    if (FABLE_HAS_NORMAL) {
#ifdef FABLE_LITE_NM_FRAME_ONLY
        mapped_view = normalize(NORMAL + ((TANGENT + BINORMAL) * 1e-4));
#else
        nm = textureGrad(normal_tex, uv, base_uv_dx, base_uv_dy).rgb;
#if defined(FABLE_LITE) && !defined(FABLE_LITE_NM_DIRECT)
        NORMAL_MAP = nm;
#endif
        vec2 nxy = (nm.xy * 2.0) - 1.0;
        ndotn = sqrt(max(1.0 - dot(nxy, nxy), 0.0));
#ifdef FABLE_LITE_NM_DERIV
        vec3 dp1 = lite_dp1;
        vec3 dp2 = lite_dp2;
        vec2 duv1 = base_uv_dx;
        vec2 duv2 = base_uv_dy;
        vec3 dp2perp = cross(dp2, NORMAL);
        vec3 dp1perp = cross(NORMAL, dp1);
        vec3 t = (dp2perp * duv1.x) + (dp1perp * duv2.x);
        vec3 b = (dp2perp * duv1.y) + (dp1perp * duv2.y);
        // dp2 . (N x dp1) uses dp1perp directly instead of cross(dp1, dp2).
        float frame_sign = dot(dp1perp, dp2) < 0.0 ? -1.0 : 1.0;
        t *= frame_sign * inversesqrt(max(dot(t, t), 1e-30));
        vec3 bn = cross(NORMAL, t);
        float hand = (dot(bn, b) * frame_sign) < 0.0 ? -side : side;
        mapped_view = normalize((t * nxy.x) + (bn * (nxy.y * hand)) + (NORMAL * ndotn));
#else
        mapped_view = normalize(TANGENT * nxy.x + BINORMAL * nxy.y + NORMAL * ndotn);
#endif
#endif
    }
#endif

    METALLIC = 0.0;

    // Hoisted because the ENVIRONMENT MAP is weighted by it. The guest's line is
    // `r5.xyz = r2.xyz * envSample^2 + r5.xyz`, and r2 is the squared specular fetch
    // (`r2.x = r10.x * r10.x`, where r10 is the g_SpecularTextureSampler read) — so the specular
    // map doubles as the reflectivity mask and nothing else weights the reflection.
    //
    // Zero when there is no specular map, which is the guest's behaviour too: its fallback for
    // that slot is transparent black, so r2 is zero and the cube contributes nothing however
    // bright it is.
    FABLE_LITE_MP vec3 spec_colour = vec3(0.0);
    float spec_power = spec_power_min;

#if defined(FABLE_NO_SPEC_PATH) || defined(FABLE_SPEC_NO_SPECULAR)
    ROUGHNESS = 1.0;
    SPECULAR = 0.0;
#else
    if (has_specular) {
        // SQUARED LIKE THE ALBEDO, and by the same line — the guest reads the specular map raw
        // and then `r8.x = r8.x * r8.x` component by component, exactly as it does for the
        // diffuse. The ALPHA is left alone here too, because it is the exponent selector rather
        // than a colour.
        vec4 spec = textureGrad(specular_tex, uv, base_uv_dx, base_uv_dy);
        spec_colour = spec.rgb * spec.rgb;
        spec_power = mix(spec_power_min, spec_power_max, spec.a);

        ROUGHNESS = clamp(sqrt(2.0 / (spec_power + 2.0)), 0.0, 1.0);
        SPECULAR = clamp(dot(spec_colour, LUMA), 0.0, 1.0);
    } else {
        ROUGHNESS = 1.0;
        SPECULAR = 0.0;
    }
#endif

    // THE PACKED PATH OVERRIDES the values derived above, and only those two — the specular
    // colour computed from spec_colour still stands, because ORM has nowhere to put it.
    float ao = 1.0;
    if (FABLE_HAS_ORM) {
        vec3 orm = textureGrad(orm_tex, uv, base_uv_dx, base_uv_dy).rgb;
        ao = orm.r;
        ROUGHNESS = orm.g;
        METALLIC = orm.b;
    } else if (FABLE_HAS_NORMAL) {
        ao = mix(1.0, ndotn * ndotn, 0.35 * FABLE_UNIFIED);
    }

    // ORM HAS NOWHERE TO PUT A SPECULAR COLOUR, so the pair is reconstructed from what it does
    // carry: the exponent inverts the `sqrt(2 / (power + 2))` mapping above, and the colour is
    // the dielectric/metal split. Ours, not the guest's — it has no packed path.
#ifndef FABLE_NO_SPEC_PATH
    v_specular = spec_colour;
    v_specular_power = spec_power;
    // Legacy / upscaled vanilla assets (`!FABLE_IS_PBR`) carry their authored (and upscaled)
    // specular colour and exponent in `specular_tex`, while their synthesized ORM supplies
    // cavity AO (`orm.r`) and parallax height (`orm.a`). Overwriting `v_specular` with
    // `mix(0.04, alb.rgb, METALLIC)` and tightening `v_specular_power` from ORM roughness
    // crushes specular highlights on dark-albedo armor and melee weapons. Only reconstruct
    // `v_specular` and `v_specular_power` from ORM for authored PBR mod assets (`FABLE_IS_PBR`).
    if (FABLE_HAS_ORM && FABLE_IS_PBR) {
        v_specular_power = clamp(2.0 / max(ROUGHNESS * ROUGHNESS, 1e-4) - 2.0, 1.0, 4096.0);
        v_specular = mix(vec3(0.04), alb.rgb, METALLIC);
    }
#endif

    vec3 world_normal = normalize((INV_VIEW_MATRIX * vec4(NORMAL, 0.0)).xyz);

#ifdef FABLE_PROP_FRAGMENT_WORLD
    FABLE_PROP_FRAGMENT_WORLD
#endif
    vec3 ao_normal = (FABLE_GRASS || FABLE_FOLIAGE) ? vec3(0.0, 1.0, 0.0) : world_normal;
#ifdef FABLE_VERTEX_GROUND_AO
    float baked_ao = fable_prop_baked_ao_from_vertex(v_prop_ground_ao);
#elif defined(FABLE_NEAR_GROUND_AO)
    float baked_ao = fable_near_prop_baked_ao(COLOR.a, fable_world, ao_normal, v_prop_ground_height);
#elif defined(FABLE_LITE_GROUND_AO_SIMPLE)
    float baked_ao = fable_evaluate_prop_baked_ao(COLOR.a, fable_world);
#else
    float baked_ao = fable_evaluate_prop_baked_ao_normal(COLOR.a, fable_world, ao_normal);
#endif
    float lite_plant_terr_ao = 1.0;
    float lite_plant_root_ao = 1.0;
#if (!defined(FABLE_LITE) || (!defined(FABLE_SOLID) && !defined(FABLE_VERTEX_GROUND_AO) && !defined(FABLE_LITE_NO_PROP_GROUND_AO) && !defined(FABLE_LITE_NO_TERRAIN_GROUND_AO) && !defined(FABLE_LITE_NO_BAKED_AO))) && !defined(FABLE_TRANSLUCENT)
#if !defined(FABLE_TREE_WIND) && !(defined(FABLE_SPEC_NOT_GRASS) && defined(FABLE_SPEC_NOT_FOLIAGE))
    if (FABLE_GRASS || FABLE_FOLIAGE) {
        vec2 terr_ao_h = fable_sample_terrain_ao_and_height(fable_world);
        float terr_fade = 1.0 - smoothstep(0.10, 0.75, abs(fable_world.y - terr_ao_h.y));
        float inherited_terr_ao = mix(1.0, terr_ao_h.x, terr_fade);
        float root_ao = mix(0.60, 1.0, smoothstep(0.0, 0.34, max(v_model_height, 0.0)));
#ifdef FABLE_LITE
        lite_plant_terr_ao = inherited_terr_ao;
        lite_plant_root_ao = root_ao;
#else
        baked_ao = min(baked_ao, inherited_terr_ao) * root_ao;
#endif
    }
#endif
#endif
#ifdef FABLE_LITE
    float combined_ao = mix(max(ao, 0.0), fable_apply_ao_strength(max(ao, 0.0) * min(max(baked_ao, 0.0), lite_plant_terr_ao) * lite_plant_root_ao), step(0.5, FABLE_UNIFIED));
#else
#ifdef FABLE_TRANSLUCENT
    float screen_ao = 1.0;
#else
    float screen_ao = fable_sample_screen_ao(SCREEN_UV, CAMERA_VISIBLE_LAYERS);
#endif
    float combined_ao = fable_combine_ao(ao, baked_ao, screen_ao);
#endif
    v_combined_ao = clamp(combined_ao, 0.0, 1.0);
    if (!FABLE_IS_PBR) {
        SPECULAR = 0.0;
        METALLIC = 0.0;
        ROUGHNESS = 1.0;
        AO_LIGHT_AFFECT = FABLE_UNIFIED * FABLE_AO_LIGHT_AFFECT;
    } else {
        AO = combined_ao;
        AO_LIGHT_AFFECT = 1.0;
        SPECULAR = 0.5;
    }

#if !defined(FABLE_LITE) && !defined(FABLE_TRANSLUCENT) && !defined(FABLE_SPEC_NO_WEATHER)
    vec3 weather_weights = surface_weights(fable_world, world_normal);
    surface_material(weather_weights, fable_world, alb.rgb, ROUGHNESS, METALLIC);
    ALBEDO = alb.rgb;
    float weather_wet = weather_weights.x * (1.0 - weather_weights.y);
    if (max(weather_wet, weather_weights.y) > 0.001) {
        SPECULAR = mix(SPECULAR, 0.5, weather_wet);
        v_specular = mix(v_specular, vec3(0.04), weather_wet);
        v_specular_power = mix(v_specular_power, mix(70.0, 350.0, weather_weights.z), weather_wet);
        v_specular *= 1.0 - weather_weights.y;
        vec2 ripple = surface_ripple(fable_world) * weather_weights.z;
#if defined(FABLE_LITE) && !defined(FABLE_LITE_NM_DIRECT)
        NORMAL_MAP = mix(nm, vec3(0.5 + ripple.x, 0.5 + ripple.y, 1.0),
            max(weather_weights.z, weather_weights.y * 0.8));
#elif defined(FABLE_LITE_NM_DERIV)
        vec3 weather_dp2p = cross(lite_dp2, NORMAL);
        vec3 weather_dp1p = cross(NORMAL, lite_dp1);
        vec3 weather_t = (weather_dp2p * dFdx(fable_world.x)) + (weather_dp1p * dFdy(fable_world.x));
        vec3 weather_b = (weather_dp2p * dFdx(fable_world.z)) + (weather_dp1p * dFdy(fable_world.z));
        weather_t *= inversesqrt(max(dot(weather_t, weather_t), 1e-30));
        vec3 weather_bn = cross(NORMAL, weather_t);
        float weather_hand = dot(weather_bn, weather_b) < 0.0 ? -side : side;
        vec3 weather_tan = normalize(vec3((ripple.x) * 2.0, (ripple.y) * 2.0, 1.0));
        vec3 weather_view = normalize(weather_t * weather_tan.x + weather_bn * (weather_tan.y * weather_hand) + NORMAL * weather_tan.z);
        mapped_view = normalize(mix(mapped_view, weather_view, max(weather_weights.z, weather_weights.y * 0.8)));
#else
        vec3 weather_tan = normalize(vec3((ripple.x) * 2.0, (ripple.y) * 2.0, 1.0));
        vec3 weather_view = normalize(TANGENT * weather_tan.x + BINORMAL * weather_tan.y + NORMAL * weather_tan.z);
        mapped_view = normalize(mix(mapped_view, weather_view, max(weather_weights.z, weather_weights.y * 0.8)));
#endif
    }
#endif
    FABLE_LITE_MP vec3 darken = vec3(1.0);
    if (!FABLE_GRASS && (!FABLE_FOLIAGE || FABLE_HAS_NORMAL)) {
        darken = fable_lean_darken(NORMAL, mapped_view, INV_VIEW_MATRIX);
    }
#ifdef FABLE_GLASS_ENABLED
    FABLE_LITE_MP vec3 glass_ambient_ref = vec3(0.08);
#endif
#if defined(FABLE_LITE_MODERN) || defined(FABLE_MODERN_DIRECT)
    FABLE_LITE_MP vec3 ambient_half = vec3(0.0);
    if (FABLE_MODE > 3.5) {
        ambient_half = fable_bake_amb3(FABLE_LIGHTMAP_UV) * fable_lightmap_rgb() * darken;
    }
    FABLE_LITE_MP vec3 amb_fill = fable_ambient_occluded(ambient_half, combined_ao, darken)
        + fable_sample_baked_gi_ao(fable_world, world_normal, combined_ao);
#ifdef FABLE_GLASS_ENABLED
    glass_ambient_ref = amb_fill;
#endif
    EMISSION = alb.rgb * amb_fill;
    AO = combined_ao;
#else
    if (FABLE_UNIFIED > 0.999) {
        FABLE_LITE_MP vec3 ambient_half = vec3(0.0);
        if (FABLE_MODE > 3.5) {
            ambient_half = fable_bake_amb3(FABLE_LIGHTMAP_UV) * fable_lightmap_rgb() * darken;
        }
        FABLE_LITE_MP vec3 amb_fill = fable_ambient_occluded(ambient_half, combined_ao, darken)
        + fable_sample_baked_gi_ao(fable_world, world_normal, combined_ao);
#ifdef FABLE_GLASS_ENABLED
        glass_ambient_ref = amb_fill;
#endif
        EMISSION = alb.rgb * amb_fill;
        AO = combined_ao;
    } else {
    vec3 bake;
#ifdef FABLE_TRANSFER_VARYING
    if (v_transfer.a > 0.5 && FABLE_MODE > 0.5 && FABLE_MODE < 1.5) {
        // Mode 1 on a mesh that carries its transfer: the guest's PRT, decoded as AMB2 is.
        bake = pow(max(v_transfer.rgb, vec3(0.0)), vec3(FABLE_BAKE_GAMMA));
    } else {
        bake = fable_bake(world_normal, COLOR, FABLE_LIGHTMAP_UV);
    }
#else
    bake = fable_bake(world_normal, COLOR, FABLE_LIGHTMAP_UV);
#endif

    if (FABLE_FOLIAGE) {
        // NO SUN TERM HERE — foliage is lit in `light()`, the sun AND the lamps. Modulating the
        // bake by a sun term as well counted the sun twice and the lamps never.

        // THE GUEST'S SHADOW FLOOR IS DELIBERATELY NOT REPRODUCED HERE. Its canopy applies
        // `shadow * 0.6 + 0.4` to a 0..1 scalar from the screen shadow map, so a shadowed canopy
        // keeps 40% of its light. We have no such scalar — `bake` is a probe COLOUR, not a shadow
        // term — and the arithmetic does not transfer: written against a colour the same expression
        // is `bake * 0.6 + 0.4 * bake`, which is `bake`, a no-op wearing a comment. The floor
        // belongs wherever a real shadow term lands, and until there is one it is left out rather
        // than faked.
    }

    // `bake * LightmapFactor * darkening + GlobalAmbient`, the guest's line for this family.
    // AO multiplies the BAKE, the same place the normal-map darkening goes — the guest's flat
    // global ambient is added after and is never occluded, and folding occlusion into it would
    // give every crevice a floor of zero.
    // AO IS OURS (the generated ORM; the guest has none) and it must never occlude an
    // AUTHORED bake — a baked term already contains its occlusion, and occluding it twice is
    // what split the bridge from the terrain beside it. The probe and flat modes are synthetic
    // ambient with no baked occlusion, so the modernized AO stays legitimate there.
    float bake_ao = FABLE_MODE > 2.5 ? 1.0 : ao;
    FABLE_LITE_MP vec3 ambient_half = bake * fable_lightmap_rgb() * darken * bake_ao;

    // The sky tether runs POST-LightmapColour (see fable_sky_tether) on every exterior mode;
    // mode 4's amb3 lightmaps are interiors-only and stay authored.
    if (FABLE_MODE < 3.5) {
        ambient_half = fable_sky_tether(ambient_half);
    }

    FABLE_LITE_MP vec3 amb_fill = fable_ambient_occluded(ambient_half, combined_ao, darken)
        + fable_sample_baked_gi_ao(fable_world, world_normal, combined_ao);
#ifdef FABLE_GLASS_ENABLED
    glass_ambient_ref = amb_fill;
#endif
    EMISSION = alb.rgb * amb_fill;
    // Godot's ambient and GI take the AO the guest's fills took above; 1 in the fable model.
    AO = mix(1.0, combined_ao, FABLE_UNIFIED);
    }
#endif
    if (FABLE_HAS_EMISSION) {
        // Linear for authored PBR mod assets (is_pbr = true) with authored physical radiance.
        // Squared for legacy assets per guest pixel shader (r3.xyz = r3.xyz * r3.xyz),
        // scaled by material self_illum_scale and global fable_emission_boost for HDR headroom.
        FABLE_LITE_MP vec3 selfIllum = textureGrad(emission_tex, uv, base_uv_dx, base_uv_dy).rgb;
        if (FABLE_IS_PBR) {
            EMISSION += selfIllum * self_illum_scale;
        } else {
            EMISSION += fable_legacy_emissive_hdr(selfIllum * selfIllum, fable_emission_boost) * self_illum_scale;
        }
    }

#ifdef FABLE_GLASS_ENABLED
    if (is_glass) {
        float pane_mask = 1.0;
#if !defined(FABLE_TRANSLUCENT) && !defined(FABLE_NO_SPEC_PATH)
        if (has_specular) {
            float spec_luma = clamp(dot(spec_colour, LUMA), 0.0, 1.0);
            pane_mask = smoothstep(0.015, 0.14, spec_luma);
        }
#endif
        float glass_rough = mix(0.10, 0.24, clamp(alb.a, 0.0, 1.0));
#ifndef FABLE_NO_SPEC_PATH
        if (has_specular && (spec_power_max > (spec_power_min + 0.5))) {
            glass_rough = clamp(sqrt(2.0 / (spec_power + 2.0)), 0.04, 0.55);
        } else if (has_specular) {
            // Bc1 specular maps lack alpha exponent and ship FixedSpecularPower = 4.0:
            // infer gloss directly from authored specular luminance so panes stay crisp instead of matte.
            float gloss_hint = clamp(dot(spec_colour, LUMA) * 3.0, 0.0, 1.0);
            glass_rough = mix(0.24, 0.06, gloss_hint);
        }
#endif
        if (FABLE_HAS_ORM && FABLE_IS_PBR) {
            glass_rough = clamp(ROUGHNESS, 0.04, 0.85);
        }
        float glass_smooth = 1.0 - glass_rough;

        bool outdoor_sky_face = (FABLE_INTERIOR < 0.5) && atmos_fog_on;
#if !defined(FABLE_LITE)
        if (outdoor_sky_face) {
            outdoor_sky_face = !fable_under_roof(fable_world + (world_normal * 1.15));
        }
#else
        outdoor_sky_face = outdoor_sky_face && (FABLE_MODE < 3.5);
#endif

        vec3 glass_view_n = mapped_view;
        if (fable_glass_quality >= 1) {
            vec3 g_tan = abs(mapped_view.y) < 0.99
                ? normalize(cross(vec3(0.0, 1.0, 0.0), mapped_view))
                : normalize(cross(vec3(1.0, 0.0, 0.0), mapped_view));
#if !defined(FABLE_SPEC_NO_NORMAL_MAP) && !defined(FABLE_LITE_NM_DERIV)
            if (dot(TANGENT, TANGENT) > 1e-6) {
                vec3 proj_t = TANGENT - (mapped_view * dot(mapped_view, TANGENT));
                float proj_len2 = dot(proj_t, proj_t);
                if (proj_len2 > 1e-6) {
                    g_tan = proj_t * inversesqrt(proj_len2);
                }
            }
#endif
            vec3 g_bin = cross(mapped_view, g_tan);
            glass_view_n = fable_glass_antique_wave_normal(
                fable_world, mapped_view, g_tan, g_bin, dot(VERTEX, VERTEX), pane_mask, fable_glass_quality >= 2,
                outdoor_sky_face ? 1.55 : 1.0);
        }

        float ndotv = clamp(dot(glass_view_n, VIEW), 0.0, 1.0);
        float glass_f0 = (fable_glass_quality >= 1) ? (outdoor_sky_face ? 0.14 : 0.10) : 0.08;
        float fresnel = fable_glass_fresnel(ndotv, glass_f0);
        float edge = 1.0 - ndotv;

        vec3 g_mapped_world = normalize((INV_VIEW_MATRIX * vec4(glass_view_n, 0.0)).xyz);
        vec3 g_incident = normalize((INV_VIEW_MATRIX * vec4(-VIEW, 0.0)).xyz);
        vec3 g_reflected = reflect(g_incident, g_mapped_world);

        vec3 glass_env = vec3(0.0);
        float amb_luma = dot(glass_ambient_ref, LUMA);
        float env_mood = mix(0.45, 1.10, clamp(amb_luma * 3.5, 0.0, 1.0));
#if !defined(FABLE_LITE_NO_ENVMAP) && !defined(FABLE_SPEC_NO_ENVMAP)
        if (has_envmap) {
            float glass_mip = (fable_glass_quality >= 1) ? (glass_rough * 3.5) : 0.0;
            vec3 c = textureLod(envmap_tex, g_reflected, glass_mip).rgb;
            glass_env = (c * c) * env_mood;
            if (fable_glass_quality >= 2) {
                vec3 ghost_n = normalize(mix(g_mapped_world, world_normal, 0.55));
                vec3 ghost_c = textureLod(envmap_tex, reflect(g_incident, ghost_n), glass_mip + 1.5).rgb;
                glass_env += (ghost_c * ghost_c) * (0.24 * env_mood);
            }
            if (outdoor_sky_face && fable_glass_quality >= 1) {
                vec3 live_sky = fable_glass_live_sky_env(
                    g_reflected, fable_sun_toward, fable_sun_colour, glass_ambient_ref, glass_smooth, atmos_inscatter);
                vec3 lifted_cube = glass_env * (max(env_mood, 0.72) / max(env_mood, 0.01)) * 1.45;
                float sky_mix = mix(0.55, 0.82, smoothstep(-0.15, 0.35, g_reflected.y));
                glass_env = mix(lifted_cube, live_sky, sky_mix) + (lifted_cube * 0.25);
            }
        } else
#endif
        if (fable_glass_quality >= 1) {
            if (outdoor_sky_face) {
                glass_env = fable_glass_live_sky_env(
                    g_reflected, fable_sun_toward, fable_sun_colour, glass_ambient_ref, glass_smooth, atmos_inscatter);
                if (fable_glass_quality >= 2) {
                    vec3 ghost_r = reflect(g_incident, world_normal);
                    glass_env += fable_glass_live_sky_env(
                        ghost_r, fable_sun_toward, fable_sun_colour, glass_ambient_ref, glass_smooth * 0.5, atmos_inscatter) * 0.24;
                }
            } else {
                glass_env = fable_glass_fallback_env(g_reflected, glass_ambient_ref, fable_sun_toward, glass_smooth);
                if (fable_glass_quality >= 2) {
                    vec3 ghost_r = reflect(g_incident, world_normal);
                    glass_env += fable_glass_fallback_env(ghost_r, glass_ambient_ref, fable_sun_toward, glass_smooth * 0.5) * 0.24;
                }
            }
        }

        float spec_hint = 0.90;
#ifndef FABLE_NO_SPEC_PATH
        spec_hint = has_specular ? mix(0.55, 1.35, clamp(dot(spec_colour, LUMA) * 2.5, 0.0, 1.0)) : 0.90;
#endif
        if (fable_glass_quality >= 1) {
            float alpha_comp = 1.0;
            vec3 beer_tint = mix(vec3(1.0), clamp((alb.rgb * 0.70) + vec3(0.25), 0.15, 1.0), edge * edge * 0.55 * pane_mask);
            ALBEDO *= beer_tint;
#ifdef FABLE_TRANSLUCENT
            float lifted_alpha = clamp(alb.a + (fresnel * (1.0 - alb.a) * 0.65), 0.0, 1.0);
            ALPHA = mix(ALPHA, fable_instance_fade * lifted_alpha, 0.85);
            alpha_comp = mix(1.0, 1.0 / max(ALPHA, 0.22), 0.70);
#endif
            float refl_gain = fresnel * alpha_comp * spec_hint * pane_mask * mix(0.75, 1.25, glass_smooth);
            float film_weight = (fable_glass_quality >= 3 ? 0.16 : 0.10) * fresnel * glass_smooth * pane_mask;
            vec3 film = fable_glass_thin_film(ndotv) * film_weight * glass_env;
            EMISSION += (glass_env * refl_gain) + (film * alpha_comp);
            v_glass_params = vec4(glass_smooth, fresnel, alpha_comp, pane_mask);
            v_glass_normal = glass_view_n;
#ifdef FABLE_TRANSLUCENT
            v_glass_geo_normal = NORMAL;
#endif
        } else {
            EMISSION += glass_env * ((fresnel * spec_hint) + (0.03 * edge * edge)) * pane_mask;
        }
    } else
#endif
    {
#ifndef FABLE_NO_SPEC_PATH
#if !defined(FABLE_LITE_NO_ENVMAP) && !defined(FABLE_SPEC_NO_ENVMAP)
    if (has_envmap && any(greaterThan(spec_colour, vec3(0.0)))) {
        // THE REFLECTION, exactly as the guest builds it:
        //
        //     r6.x   = dot(D, N);                    // D = -r8.wyz, camera TO surface
        //     r6.x   = r6.x + r6.x;
        //     r6.xyw = -N * r6.xxx + D;              // D - 2*dot(D,N)*N
        //
        // which is `reflect(D, N)` term for term. D is the INCIDENT direction, so it is -VIEW:
        // Godot's VIEW points from the fragment to the camera, and the guest's r11 is
        // `g_EyePosition - position`, negated into r8. Reflecting the eye vector instead of the
        // incident one mirrors the reflection through the surface and looks plausible until you
        // move the camera.
        //
        // World space, because the cube is a world-space environment, and off the MAPPED normal
        // (0351 1663-1666 reflect about r10, the normalised mapped normal). NORMAL inside
        // fragment() is still the interpolated one — NORMAL_MAP is applied after it returns.
        vec3 mapped_world = normalize((INV_VIEW_MATRIX * vec4(mapped_view, 0.0)).xyz);
        vec3 incident = normalize((INV_VIEW_MATRIX * vec4(-VIEW, 0.0)).xyz);
        vec3 reflected = reflect(incident, mapped_world);

        // SQUARED like the albedo and the specular — `r6.xyz = r6.xyz * r6.xyz` — because gamma
        // 2.0 is the guest's decode for every colour fetch, this one included.
        // Explicit textureLod(..., 0.0) prevents post-discard implicit derivatives on cubemaps.
        FABLE_LITE_MP vec3 env = textureLod(envmap_tex, reflected, 0.0).rgb;
        EMISSION += spec_colour * env * env;
    }
#endif
#endif
    }

    if (FABLE_UNIFIED > 0.5 && fable_baked_light_grid_dims.w > 0.5) {
        vec3 baked_direct_diff;
        vec3 baked_direct_spec;
        vec3 mapped_world_n = normalize((INV_VIEW_MATRIX * vec4(mapped_view, 0.0)).xyz);
        vec3 view_world = normalize((INV_VIEW_MATRIX * vec4(VIEW, 0.0)).xyz);
#ifdef FABLE_NO_SPEC_PATH
        vec3 bd_spec_col = vec3(0.0);
        float bd_spec_pow = 4.0;
#else
        vec3 bd_spec_col = FABLE_FOLIAGE ? vec3(0.0) : v_specular;
        float bd_spec_pow = v_specular_power;
#endif
        fable_sample_baked_direct_lights(
            fable_world, mapped_world_n, view_world,
            bd_spec_col, bd_spec_pow, combined_ao, fable_surface_indoor,
            baked_direct_diff, baked_direct_spec);
        EMISSION += max((alb.rgb * baked_direct_diff) + baked_direct_spec, vec3(0.0));
    }

    // THE ENTITY TINT, over everything lit so far and under the fog, where the guest's
    // `r1.xyz = r5.xyz * g_StandardMaterialTintColour.xyz` sits.
    ALBEDO *= entity_tint.rgb;
    EMISSION *= entity_tint.rgb;
#ifndef FABLE_NO_SPEC_PATH
    v_specular *= entity_tint.rgb;
#endif

    // LAST, because it attenuates everything above it. The guest's fog is the final thing its
    // pixel shader does to the colour as well — the only line after it is the global brightness
    // multiply, which Godot owns.
#ifdef FABLE_LITE_VERTEX_FOG
    fable_atmosphere_apply(v_fog_t, v_fog_c, alpha_scissor_on ? 1.0 : alb.a, ALBEDO, EMISSION);
#else
    vec3 fog_t;
    vec3 fog_c;
    if (fable_atmosphere_terms_for(VERTEX, INV_VIEW_MATRIX, !FABLE_FOLIAGE, fog_t, fog_c)) {
        // A SCISSORED PIXEL IS OPAQUE, whatever its texture says. The in-scatter is weighted by
        // coverage so an alpha-BLENDED surface does not add a full fog term over whatever is
        // behind it — but an alpha-TESTED one has already been decided: it either survived the
        // clip or it is gone, and the survivor covers its pixel completely.
        //
        // Passing the texture's alpha there treats an opacity MASK as a coverage weight, and the
        // symptom is specific and was visible in Bower Lake: distant terrain hazed toward the
        // sunset correctly while the trees standing on it stayed near-black silhouettes. Terrain
        // has alpha 1 and received its full in-scatter; every leaf card received a fraction of
        // one, so the further away foliage was, the darker it got instead of the hazier.
        float coverage = alpha_scissor_on ? 1.0 : alb.a;
        fable_atmosphere_apply(fog_t, fog_c, coverage, ALBEDO, EMISSION);
    }
#endif

	// THE LIGHTING DEBUG VIEWS — `lighting_debug_view` in the launcher, global
	// `fable_light_debug`. ALBEDO = 0 kills the diffuse light term (Godot multiplies
	// DIFFUSE_LIGHT by ALBEDO after light()), so each mode isolates one half of
	// `albedo * (direct + bake)`: 1 = bake only, 2 = direct only, 3 = raw albedo,
	// 4 = the normal-map darken term. Specular still rides modes 1/3/4 — minor.
#ifdef FABLE_LITE_DEBUG_VIEWS
	if (fable_light_debug != 0) {
		if (fable_light_debug == 1) {
			ALBEDO = vec3(0.0);
		} else if (fable_light_debug == 2) {
			EMISSION = vec3(0.0);
		} else if (fable_light_debug == 3) {
			EMISSION = alb.rgb;
			ALBEDO = vec3(0.0);
		} else if (fable_light_debug == 4) {
			EMISSION = darken;
			ALBEDO = vec3(0.0);
		} else if (fable_light_debug == 5) {
			// WHICH BAKE MODE THIS SURFACE TOOK: red = flat ambient (0), yellow = probe (1),
			// magenta = mode 2, green = vertex bake (3), blue = texture lightmap (4).
			float m = lightmap_colour.w;
			vec3 tag = m > 3.5 ? vec3(0.1, 0.3, 1.0)
				: m > 2.5 ? vec3(0.1, 1.0, 0.1)
				: m > 1.5 ? vec3(1.0, 0.1, 1.0)
				: m > 0.5 ? vec3(1.0, 1.0, 0.1)
				: vec3(1.0, 0.1, 0.1);
			EMISSION = tag;
			ALBEDO = vec3(0.0);
		} else if (fable_light_debug == 6 || fable_light_debug == 7) {
			// 6: the directional SHADOW TERM alone; 7: signed NdotL — light() writes them into
			// DIFFUSE_LIGHT, and a white albedo with no emission lets them through unscaled.
			EMISSION = vec3(0.0);
			ALBEDO = vec3(1.0);
		} else if (fable_light_debug == 9) {
			// 9: every light's direct term on a WHITE albedo — the summed light itself, unscaled.
			EMISSION = vec3(0.0);
			ALBEDO = vec3(1.0);
		} else if (fable_light_debug == 10) {
			// WHICH WAY THE RASTERISER SAYS THIS FACE POINTS: green front, red back. Culling is off, so
			// a surface wound inside out still draws; the only sign is that its normal is negated above.
			EMISSION = FRONT_FACING ? vec3(0.1, 1.0, 0.1) : vec3(1.0, 0.1, 0.1);
			ALBEDO = vec3(0.0);
		} else if (fable_light_debug == 8) {
			// The VIEW-SPACE NORMAL as colour — the terrain-parity diagnostic.
			EMISSION = (NORMAL * 0.5) + 0.5;
			ALBEDO = vec3(0.0);
		} else if (fable_light_debug == 11) {
			// 11: combined ambient occlusion (micro-cavity ORM AO * baked vertex/inter-object AO).
			EMISSION = vec3(combined_ao);
			ALBEDO = vec3(0.0);
		}
	}
#endif
#if defined(FABLE_LITE_NM_DIRECT) || !defined(FABLE_LITE)
    NORMAL = mapped_view;
#endif
#ifdef FABLE_LITE_AMBIENT_FOLD
#ifdef FABLE_LITE_DEBUG_VIEWS
    if (fable_light_debug == 0)
#endif
    {
        EMISSION += fable_godot_ambient_fold(ALBEDO, AO, METALLIC);
    }
#endif
#ifdef FABLE_LITE_FLAT_LEAVES
#ifdef FABLE_LITE_DEBUG_VIEWS
    if (fable_light_debug == 0) {
#endif
#ifndef FABLE_LITE_AMBIENT_FOLD
    EMISSION += fable_godot_ambient_fold(ALBEDO, AO, METALLIC);
#endif
    ALBEDO = ALBEDO * (fable_sun_colour * (0.5 * fable_direct_ao_for_light(v_combined_ao, true))) + EMISSION;
    EMISSION = vec3(0.0);
#ifdef FABLE_LITE_DEBUG_VIEWS
    } else if (fable_light_debug != 2 && fable_light_debug != 6 && fable_light_debug != 7 && fable_light_debug != 9) {
        ALBEDO = EMISSION;
        EMISSION = vec3(0.0);
    }
#endif
#endif
    }
    }

#if defined(FABLE_DEBUG_CUTOUTS_DEPTH_ONLY) && !defined(FABLE_SOLID) && !defined(FABLE_TRANSLUCENT)
    ALBEDO = vec3(0.0);
    EMISSION = vec3(0.0);
#endif
    // In Forward+ (`CURRENT_RENDERER == RENDERER_FORWARD_PLUS`), `depth_prepass_alpha` tests alpha
    // during depth pre-pass and shadow passes (`MODE_RENDER_DEPTH`, zero clustered `while` loops),
    // while `PASS_MODE_COLOR` emits zero `discard;` statements and relies on Hardware Early-Z +
    // `ALPHA = 0.0` (`blend_mix` identity). FABLE_TRANSLUCENT also omits `discard;`.
#if !defined(FABLE_SOLID) && !defined(FABLE_TRANSLUCENT)
#if CURRENT_RENDERER == RENDERER_FORWARD_PLUS
    ALPHA = should_discard ? 0.0 : fable_instance_fade;
    if (should_discard) {
        ALBEDO = vec3(0.0);
    }
#else
    if (should_discard) {
        discard;
    }
#endif
#endif
}

/// THE GUEST'S MODEL, so every family shades by the same rules.
///
/// There is no separate main-light constant in the shipped microcode: every light — sun, moon, torch, lantern — is a
/// slot in `g_GlobalLightParamsPS`, and the distance term is a LINEAR ramp rather than an inverse
/// square, which is what `fable_attenuation` restores. The sun reaches it as a slot with
/// `Type = 0` and `InvRadii = 0`, so its attenuation collapses to the shadow term alone.
///
/// FOLIAGE TAKES LAMBERT AND NO SPECULAR: the TRUNK1 pair (blob 0559) every shipped tree draws.
///
/// GUARDED, NOT RETURNED FROM. Godot rejects `return` in the `light` processor outright —
/// "Using 'return' in the 'light' processor function is incorrect" — and a shader that fails to
/// compile falls back to a default material, which strips every texture in the scene.
void light() {
#if defined(FABLE_TRANSLUCENT) || (!defined(FABLE_SOLID) && CURRENT_RENDERER == RENDERER_FORWARD_PLUS)
    bool has_surface_response = (ALPHA > 0.0);
#else
    bool has_surface_response = true;
#endif
    if (has_surface_response) {
    float ndotl = dot(NORMAL, LIGHT);
#ifdef FABLE_LITE_DEBUG_VIEWS
    // VIEW 6: the directional light's RAW shadow term, greyscale, on every surface — white
    // is unshadowed, black fully shadowed. The one view that separates "the shadow map does
    // not reach this surface" from "the direct term is too weak for the shadow to show".
    if (fable_light_debug == 6) {
        if (LIGHT_IS_DIRECTIONAL) {
            DIFFUSE_LIGHT = vec3(clamp(ATTENUATION, 0.0, 1.0));
        }
    } else if (fable_light_debug == 7) {
        // SIGNED NdotL — the terrain-parity diagnostic; see terrain_splat's view 7.
        if (LIGHT_IS_DIRECTIONAL) {
            DIFFUSE_LIGHT = vec3((ndotl * 0.5) + 0.5);
        }
    } else
#endif
    {
#ifdef FABLE_GLASS_ENABLED
        bool allow_glass_light = true;
#ifdef FABLE_LITE_DEBUG_VIEWS
        allow_glass_light = (fable_light_debug == 0);
#endif
        float glass_geo_ndotl = ndotl;
#ifdef FABLE_TRANSLUCENT
        if (allow_glass_light && v_glass_params.w > 0.01) {
            float gn_len2 = dot(v_glass_geo_normal, v_glass_geo_normal);
            vec3 geo_n = gn_len2 > 1e-6 ? (v_glass_geo_normal * inversesqrt(gn_len2)) : NORMAL;
            glass_geo_ndotl = dot(geo_n, LIGHT);
            if (fable_glass_quality >= 1 && FABLE_LIGHT_LIVE(glass_geo_ndotl < -1e-4)) {
                float back_spec_amb;
                float back_atten = fable_attenuation_weighted_spec(
                    ATTENUATION, LIGHT_IS_DIRECTIONAL, SPECULAR_AMOUNT, fable_world, max(-glass_geo_ndotl, 0.25), back_spec_amb);
                if (back_atten > 0.0) {
                    float glass_rough = clamp(1.0 - v_glass_params.x, 0.04, 0.55);
                    float back_glint = fable_glass_backlit_ggx(
                        v_glass_normal, geo_n, VIEW, LIGHT, glass_rough, fable_glass_quality >= 3);
                    float back_wrap = clamp(-glass_geo_ndotl, 0.0, 1.0);
                    float trans_mask = mix(0.28, 1.0, smoothstep(0.98, 0.25, clamp(ALPHA, 0.0, 1.0)));
                    vec3 glass_tint = mix(vec3(1.0), sqrt(max(ALBEDO, vec3(0.03))), 0.60);
                    float light_scale = LIGHT_IS_DIRECTIONAL ? 0.30 : 0.65;
                    float common_gain = back_atten * trans_mask * (0.35 + (0.65 * v_glass_params.x)) * v_glass_params.w;
                    vec3 glint_term = LIGHT_COLOR * glass_tint * (back_glint * common_gain * light_scale);
                    vec3 body_glow = (LIGHT_COLOR / PI) * glass_tint * (back_wrap * common_gain * (LIGHT_IS_DIRECTIONAL ? 0.08 : 0.14));
                    SPECULAR_LIGHT += glint_term + body_glow;
                }
            }
        }
#endif
#endif
        if (FABLE_LIGHT_LIVE(ndotl > 1e-4)) {
        // FACING AWAY, BOTH TERMS ARE EXACTLY ZERO — the diffuse's saturate(NdotL) and the
        // specular's saturate(4 NdotL) gate scale finite factors — so the light is skipped there,
        // and wherever its attenuation is zero, without changing a bit of the sum.
        float spec_amb;
        FABLE_LITE_MP float atten = fable_attenuation_weighted_spec(ATTENUATION, LIGHT_IS_DIRECTIONAL, SPECULAR_AMOUNT, fable_world, ndotl, spec_amb) * fable_direct_ao_for_light(v_combined_ao, LIGHT_IS_DIRECTIONAL);
        if (atten > 0.0) {
            // Plain Lambert, no specular, on foliage: every shipped tree draws the TRUNK1 pair,
            // leaves included (blob 0559 `saturate(dot(L, N))` x the shadow; the canopy wrap of
            // 0524 is never reached), and a one-light tree has no specular (559 also serves SP1).
            DIFFUSE_LIGHT += fable_direct(NORMAL, LIGHT, atten, LIGHT_COLOR);
            // A black specular colour (no map, grass, a black texel) takes no highlight.
#ifndef FABLE_NO_SPEC_PATH
#ifdef FABLE_LITE
            if (!FABLE_FOLIAGE && any(notEqual(v_specular, vec3(0.0)))) {
#else
            if (!FABLE_FOLIAGE && (!fable_zero_specular_work || any(notEqual(v_specular, vec3(0.0))))) {
#endif
                SPECULAR_LIGHT += fable_specular(
                    NORMAL, LIGHT, VIEW, atten * spec_amb * fable_specular_ao(v_combined_ao), LIGHT_COLOR, v_specular, v_specular_power);
            }
#endif
#ifdef FABLE_GLASS_ENABLED
            if (allow_glass_light && v_glass_params.w > 0.01 && fable_glass_quality >= 1 && glass_geo_ndotl >= -1e-4) {
                float glass_rough = clamp(1.0 - v_glass_params.x, 0.04, 0.55);
                float coat = fable_glass_ggx_coat(v_glass_normal, VIEW, LIGHT, glass_rough);
                if (LIGHT_IS_DIRECTIONAL) {
                    float sun_sheen_rough = clamp((glass_rough * 3.8) + 0.14, 0.22, 0.42);
                    coat += fable_glass_ggx_coat(v_glass_normal, VIEW, LIGHT, sun_sheen_rough) * 0.55;
                }
                if (fable_glass_quality >= 3) {
                    coat = (0.65 * coat) + (0.55 * fable_glass_ggx_coat(v_glass_normal, VIEW, LIGHT, max(glass_rough * 0.35, 0.025)));
                }
                SPECULAR_LIGHT += LIGHT_COLOR * (atten * coat * (0.15 + (0.85 * v_glass_params.y)) * v_glass_params.z * v_glass_params.w * 0.95);
            }
#endif
        }
        }
    }
    }
}
