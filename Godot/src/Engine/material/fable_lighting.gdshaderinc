// THE lighting model. One copy, included by every surface that Fable lights.
//
// A region is lit by two terms and they come from different places:
//
//   BAKED   — what the level's own bake says reaches this point with the sun ignored. Props
//             read it from the light-probe SH field, terrain reads it from the .lmp lightmap
//             texture. Same term, two storage formats, so the SOURCE is the caller's job and
//             the composition is here.
//   DIRECT  — the theme's main light, evaluated live so it moves with time of day and casts
//             real shadows.
//
// Keeping this in one file is not tidiness. A second lighting model for terrain — `unshaded`
// with the bake folded in — gives the ground no sun, no shadow and no ambient while
// everything standing on it takes all three, and a street whose buildings darken at dusk over
// a path that does not reads as "the lighting is broken" rather than as two models.

// FABLE_LITE (the mobile lite variant, Engine_ShaderVariant) compiles out the dynamic sky's cloud
// shadow on the sun, in either lighting model: the variant is refused while cloud shadows or
// surface weather are on.
#if !defined(FABLE_LITE) && !defined(FABLE_SPEC_NO_CLOUD_SHADOW)
#include "res://src/Engine/level/environment/dynamic/dynamic_cloud_receiver.gdshaderinc"
#endif
#include "res://src/Engine/core/fable_hdr_emissive.gdshaderinc"
#include "res://src/Engine/material/fable_baked_light_globals.gdshaderinc"

// Compile-time lighting switches (previously split between fable_lighting and fable_lite_switches).
#if defined(FABLE_LITE) && defined(FABLE_LITE_MEDIUMP)
#define FABLE_LITE_MP mediump
#else
#define FABLE_LITE_MP
#endif

#if defined(FABLE_LITE_FOLD_FABLE_MODEL) && !defined(FABLE_LITE_MODERN) && !defined(FABLE_MODERN_DIRECT)
#define FABLE_UNIFIED 0.0
#define FABLE_SKY_TETHER 0.0
#define FABLE_INTERIOR 0.0
#define FABLE_INTERIOR_BAKE 1.0
#define FABLE_FILL_FLOOR vec3(0.0)
#else
#if (defined(FABLE_LITE_MODERN) || defined(FABLE_MODERN_DIRECT)) && defined(FABLE_LITE_FOLD_MODERN_MODEL)
#define FABLE_UNIFIED 1.0
#else
#define FABLE_UNIFIED fable_unified
#endif
#define FABLE_SKY_TETHER fable_sky_ambient.w
#define FABLE_INTERIOR fable_interior
#define FABLE_INTERIOR_BAKE fable_interior_bake
#define FABLE_FILL_FLOOR fable_fill_floor
#endif

#if (defined(FABLE_LITE_MODERN) || defined(FABLE_MODERN_DIRECT)) && defined(FABLE_LITE_FOLD_AO_DEFAULTS)
#define FABLE_AO_LIGHT_AFFECT 0.25
#define FABLE_AO_STRENGTH 1.0
#else
#define FABLE_AO_LIGHT_AFFECT fable_ao_light_affect
#define FABLE_AO_STRENGTH fable_ao_strength
#endif

#if defined(FABLE_LITE) && defined(FABLE_LITE_VERTEX_GROUND_AO) && !defined(FABLE_LITE_NO_BAKED_AO) && !defined(FABLE_LITE_NO_PROP_GROUND_AO)
#define FABLE_VERTEX_GROUND_AO
#elif (defined(FABLE_LITE_NEAR_GROUND_AO) || defined(FABLE_SPEC_NEAR_GROUND_AO)) && !defined(FABLE_LITE_NO_BAKED_AO) && !defined(FABLE_LITE_NO_PROP_GROUND_AO)
#define FABLE_NEAR_GROUND_AO
#define FABLE_NEAR_GROUND_REACH 1.0
#endif
#if (defined(FABLE_LITE_VERTEX_TERRAIN_AO) || defined(FABLE_SPEC_VERTEX_TERRAIN_AO)) && !defined(FABLE_LITE_NO_BAKED_AO) && !defined(FABLE_LITE_NO_TERRAIN_GROUND_AO)
#define FABLE_VERTEX_TERRAIN_AO
#endif
#if defined(FABLE_LITE) && (defined(FABLE_LITE_NO_BAKED_AO) || defined(FABLE_LITE_NO_TERRAIN_GROUND_AO))
#define FABLE_LITE_OWN_TERRAIN_AO
#endif
#if defined(FABLE_LITE) && (defined(FABLE_LITE_NO_BAKED_AO) || defined(FABLE_LITE_NO_PROP_GROUND_AO))
#define FABLE_LITE_OWN_PROP_AO
#endif

#ifdef FABLE_LITE_TERRAIN_TRILINEAR
#define FABLE_TERRAIN_LOD_FILTER filter_linear_mipmap
#else
#define FABLE_TERRAIN_LOD_FILTER filter_linear_mipmap_anisotropic
#endif

#define FABLE_LIGHT_LIVE(c) (any(greaterThan(LIGHT_COLOR, vec3(0.0))) && (c))

instance uniform vec4 probe_r = vec4(0.0);
// Opt-in cost diagnostic: 1 terrain, 2 standard fragment, 4 canopy fragment, 8 vertex PRT; 0 is normal.
global uniform int fable_shader_cost_diagnostic;
instance uniform vec4 probe_g = vec4(0.0);
instance uniform vec4 probe_b = vec4(0.0);

// rgb: this instance's own bake dial (1.0 unless the prop bake-weight option reaches it); the
// theme's LightmapColour is `fable_lightmap_tint`, read through `fable_lightmap_rgb()`.
// w: WHICH BAKE this surface has, because the guest picks between them per instance rather
// than blending, and each arrives by a different route:
//   0 = none                          1 = probe SH, in the probe_* instance uniforms (guest AMB2)
//   2 = COLOR, single decode          3 = COLOR, double decode (guest AMB1)
//
// The names say SINGLE and DOUBLE rather than LINEAR and GAMMA because no bake reaches the light
// undecoded — see `fable_bake`. Mode 2 differs from mode 3 by the vertex shader's extra 2.2, not
// by having no transfer at all.
instance uniform vec4 lightmap_colour = vec4(1.0, 1.0, 1.0, 0.0);

// THE BAKE MODE AS A CONSTANT, for a lite build specialised to one (Engine_ShaderSpecialisation,
// `lite_bake_variants`): the instances drawing it all state that mode, so every branch on it
// folds at compile time. Unspecialised, it is the instance's own `lightmap_colour.w`.
#if defined(FABLE_SPEC_BAKE_AMB3)
#define FABLE_MODE 4.0
#elif defined(FABLE_SPEC_BAKE_COLOR_DOUBLE)
#define FABLE_MODE 3.0
#elif defined(FABLE_SPEC_BAKE_COLOR_SINGLE)
#define FABLE_MODE 2.0
#elif defined(FABLE_SPEC_BAKE_PROBE)
#define FABLE_MODE 1.0
#elif defined(FABLE_SPEC_BAKE_NONE)
#define FABLE_MODE 0.0
#else
#define FABLE_MODE lightmap_colour.w
#endif

/// Per-instance ambient scale: 1.0 for outdoor surfaces, scaled down by
/// `building_interior_ambient_scale` for interior building architecture, indoor props,
/// and characters inside buildings in outdoor levels.
instance uniform float fable_ambient_scale = 1.0;

/// THE THEME'S LIGHTING IS GLOBAL, published every frame by Engine_LevelLighting. As instance
/// uniforms these were rewritten on every node once per five game minutes, spread over many
/// frames, so each step crossed the world as a visible wave.
///
/// The theme's LightmapColour — the guest's `g_LightmapFactorAndSRGBGamma.xyz`.
global uniform vec3 fable_lightmap_tint;

vec3 fable_lightmap_rgb() {
	return lightmap_colour.rgb * fable_lightmap_tint;
}

/// The region's object lightmaps in one texture (the amb3 interiors), published by
/// Engine_LevelBakedLighting when the container's atlas builds.
global uniform sampler2D fable_prop_lightmaps;

/// This instance's window into the atlas: offset.xy, scale.zw. Zero size = no texture bake.
instance uniform vec4 lightmap_rect = vec4(0.0);

/// THE REMASTER'S BAKE WEIGHT (`baked_light_weight` in the launcher; 1.0 = shipped balance).
/// Applied to the AUTHORED bakes only — vertex colours, instance colours, texture lightmaps —
/// never to the probe field or the flat GlobalAmbient. Scaling only the terrain's bake left
/// the bridge glowing its full golden bake beside a weighted ground and probe-lit rocks:
/// three adjacent surfaces in three different lighting worlds. One weight, every painted bake.
global uniform float fable_bake_weight;

/// The modern model's SKY TETHER for the probe field. rgb = the live sky-derived ambient (the
/// same value fable_ambient_colour carries, in the same ambient_light_scale space); w = how far the
/// probe bake is pulled toward it. The probes are a baked-era snapshot — authored locality
/// (interiors dark, under-canopy dim) worth keeping, level and tint worth retiring — so the
/// blend keeps their shape at 1-w while the sky sets the tone. w = 0 in the fable model.
global uniform vec4 fable_sky_ambient;

/// 1.0 in the modern model when the level has no sky (a cave, a windowless interior): the
/// authored bakes are then the only light there was, and they ride at full strength instead of
/// the modern bake weight, which was balanced for exteriors where the live sun carries the rest.
global uniform float fable_interior = 0.0;

/// The remaster's interior BAKE lift (`interior_bake_scale`), 1.0 where the level has a sky.
global uniform float fable_interior_bake = 1.0;

/// The placed lights' records, one texel per light: (world x, y, z, range). Published by
/// Engine_LightTable. `light()` is given no position, so a light names its texel through the one
/// per-light scalar that does reach it: SPECULAR_AMOUNT, which Godot fills with 2 × LightSpecular
/// (light_storage.cpp, `specular_amount = param[SPECULAR] * 2.0`). The host sets
/// LightSpecular = slot + 2; anything lower — Godot's default 0.5, an FX light — has no record.
/// Our shaders use SPECULAR_AMOUNT for nothing else.
global uniform sampler2D fable_light_table;

/// Pre-baked static world shadow atlas (octahedral R16F depth in metres), published by
/// Engine_LightTable when a level's `.shadows` container is loaded. Hardware bilinear filtering
/// (`filter_linear`) pairs with each octahedral tile's 1-texel wrapped border gutter.
global uniform sampler2DArray fable_static_shadow_atlas : filter_linear;

/// The fragment's world position, assigned at the end of every including shader's vertex().
varying vec3 fable_world;

const float FABLE_BAKE_NONE = 0.0;
const float FABLE_BAKE_PROBE = 1.0;
const float FABLE_BAKE_COLOR_SINGLE = 2.0;
const float FABLE_BAKE_COLOR_DOUBLE = 3.0;

/// The gamma the PIXEL shader applies to a bake: `g_LightmapFactorAndSRGBGamma.w`.
///
/// IT IS 1.3, NOT 2.2, and this was wrong in a way that darkened every baked prop in the region.
/// The constant is uploaded by `sub_821B16F8`, verified in raw disassembly rather than taken from
/// a summary:
///
///     821b17cc  lfs   f0, flt_8209950C          ; 0x3FA66666 = 1.3
///     821b17d4  stfs  f0, var_40(r1)            ; -> the float4's w
///     821b1810  stfs  f0, 0x18D0(r11)           ; r11 = g_D3DDevice_PresentModule
///
/// and 0x18D0 is 6352 = 6016 + 21*16, i.e. pixel constant register c21 — which the recompiled
/// microcode names for us: `float4 g_LightmapFactorAndSRGBGamma : packoffset(c21)`. All four
/// components are stored (0x18D0/0x18D4/0x18D8/0x18DC), xyz being the theme's LightmapColour.
const float FABLE_BAKE_GAMMA = 1.3;

/// The EXTRA decode the AMB1 vertex shader applies before the pixel shader's, and the reason 2.2
/// looked right for so long.
///
/// Blob 0244 is `pow(iColor0, 2.2)` — `log2`, multiply by c255.x = 0x400CCCCD, `exp2` — and the
/// pixel shader then raises THAT by 1.3. The two compose, so a per-vertex bake is decoded by
/// 2.2 * 1.3 = 2.86 in total, and the engine knows it: `sub_821B16F8` uploads the same colour with
/// a literal 2.86 in w to the vertex side for the path that does it in one step.
///
/// WHICH BAKE GETS IT IS DECIDED BY THE VERTEX SHADER, and the three variants are distinct:
///   amb1 (blob 0244) reads `iColor0` and applies this 2.2 — a per-vertex authored bake.
///   amb2 (blob 0248) reads `g_PRTConstants` and applies NOTHING — this is the probe/SH path.
///   amb3 (blob 0255) reads neither and applies nothing.
/// The pixel shader cannot tell them apart; it raises whatever reached oColor0 by 1.3. So the
/// probe bake takes 1.3 alone and only the vertex-colour bake takes the pair.
const float FABLE_VERTEX_BAKE_GAMMA = 2.2;

/// The theme's AmbientColour already multiplied by its energy.
global uniform vec3 fable_ambient_colour;

/// The theme's AmbientNormalMapDarkeningColour — how dark the ambient goes where a mapped
/// normal turns away from the surface. WHITE IS THE NEUTRAL VALUE, not black: the guest's term
/// is `lerp(this, 1, ndotn^2)`, so this colour is the FLOOR the ambient falls to, and a default
/// of white leaves a surface with no normal map exactly as it was.
///
/// It carries no Factor. This is the only lighting colour the guest registers as type 1 rather
/// than type 2 (`dword_8349EB8C = 1` at 0x83288CA0); the type-1 arm reads Red, Green and Blue,
/// forces w to 1.0 and scales by 1/255, and never looks for the Factor field the type-2 colours
/// have.
global uniform vec3 fable_darkening;

/// The bent-normal reference direction for the darkening, dome convention (x, z, y of Godot
/// world): the guest's VS c19 = the main-light RIG direction the sun controller posts to the
/// ambient light each frame (`sub_821DF670`), not the visible disc the modern sun is aimed at.
global uniform vec3 fable_ambient_ref = vec3(0.0, 0.0, 1.0);

/// The probe field's order-2 spherical harmonics, evaluated for a world normal.
///
/// THE BASIS IS D3DX's, AND ITS SIGNS ARE NOT SYMMETRIC. Decompiling `D3DXSHEvalDirection`
/// (0x82D13BB0) gives the four band coefficients directly — it computes 1/sqrt(PI) and
/// sqrt(3)/sqrt(PI) at runtime with `__fsqrts`, which is why searching the image for the
/// literals finds nothing:
///
///     out[0] =  0.2820948            (0x82D13C0C)
///     out[1] = -0.4886025 * y        (0x82D13C20)
///     out[2] = +0.4886025 * z        (0x82D13C28)
///     out[3] = -0.4886025 * x        (0x82D13C30)
///
/// TWO THINGS ARE EASY TO GET WRONG HERE, and both present as a bake lit from somewhere else
/// rather than as a bug. The band constants are not optional — without them the flat term is
/// 3.5x too strong. And the three directional coefficients are NOT plainly x, y, z:
/// coefficient 1 goes with y and NEGATED, 2 with z, 3 with x and negated.
///
/// The field is stored in the GUEST's axes — X right, Y forward, Z up — so the normal is
/// carried back into them first. Godot's is Y-up and the level root is mirrored through X on
/// top of that, which is the (x, y, z) -> (-x, z, y) below.
vec3 fable_probe_bake(vec3 world_normal) {
	vec3 gn = vec3(-world_normal.x, world_normal.z, world_normal.y);
	vec4 basis = vec4(0.2820948, -0.4886025 * gn.y, 0.4886025 * gn.z, -0.4886025 * gn.x);
	vec3 sh = vec3(dot(probe_r, basis), dot(probe_g, basis), dot(probe_b, basis));
	return max(sh, vec3(0.0));
}

/// The guest's PRT ambient for one vertex: rgb, and a = 1 when the mesh carries transfer.
///
/// VERTEX STAGE. The AMB2 vertex shader computes `P0 + dot(T, P1..3)` per channel, where the
/// P are the model's cluster mean and PCA bases dotted with the entity's probe
/// (`sub_8225DC80`). `Engine_MdlTransfer` undoes the compression at mesh build, so CUSTOM0..2
/// hold the vertex's own transfer vector per channel and this is `dot(t_c, L_c)`. The transfer
/// carries the surface's self-occlusion, which a lookup along the normal cannot.
///
/// The guest dots the two raw, so they share one basis — the one `fable_probe_bake` states.
/// Transfer is in MODEL space and the probe in world: the linear band is carried to world as
/// a normal is (the loader's x, z, -y, then the instance rotation) and met there by the same
/// guest-axis map the normal lookup uses. `sub_8225DC80` rotates the probe into model space
/// instead, and only for the `sub_82219AB8` draw class; rotating always is ours.
///
/// A mesh without the channels reads zeros, which no lit vertex holds: its mean is never zero.
vec4 fable_transfer(vec4 tr, vec4 tg, vec4 tb, mat3 model) {
	// Diagnostic only: price the custom vertex PRT path independently of material fragment work.
#ifndef FABLE_LITE
	if ((fable_shader_cost_diagnostic & 8) != 0) { return vec4(0.0); }
#endif
	float present = step(1e-6, dot(abs(tr) + abs(tg) + abs(tb), vec4(1.0)));
	mat3 turn = mat3(normalize(model[0]), normalize(model[1]), normalize(model[2]));
	vec3 lr = turn * vec3(-tr.w, tr.z, tr.y);
	vec3 lg = turn * vec3(-tg.w, tg.z, tg.y);
	vec3 lb = turn * vec3(-tb.w, tb.z, tb.y);
	vec3 rgb = vec3(
		tr.x * probe_r.x + dot(vec3(-probe_r.w, -probe_r.y, probe_r.z), vec3(-lr.x, lr.z, lr.y)),
		tg.x * probe_g.x + dot(vec3(-probe_g.w, -probe_g.y, probe_g.z), vec3(-lg.x, lg.z, lg.y)),
		tb.x * probe_b.x + dot(vec3(-probe_b.w, -probe_b.y, probe_b.z), vec3(-lb.x, lb.z, lb.y)));
	return vec4(rgb, present);
}

/// The bake for this surface, whichever of the guest's modes it is carrying. `vertex_colour` is
/// the interpolated COLOR attribute — a per-instance value on a MultiMesh, a per-vertex one on a
/// mesh that was given an authored bake.
///
/// EVERY MODE TAKES THE PIXEL-SIDE GAMMA. The pixel shader cannot see which vertex shader
/// produced oColor0 — it raises whatever arrived by `g_LightmapFactorAndSRGBGamma.w` and moves
/// on — so the exponent is not a property of the bake's storage. Mode 2 used to return its colour
/// raw, which is the one reading the microcode does not support.
/// The remaster's authored-bake weight, in one place.
///
/// It rides the AUTHORED bakes only; the probe field stays at full strength — it is the
/// ambient a dynamic thing stands in, not a painted picture of sunlight, and dimming it
/// blacked out every character at night.
///
/// One function so the terrain and model shaders cannot drift apart.
/// `Engine_LevelBakedLighting.AuthoredBakeWeight` mirrors it, because the host applies the same
/// figure to a probe-lit prop's instance uniform; keep the two identical.
float fable_authored_bake_weight() {
	float w = fable_bake_weight > 1.0 ? fable_bake_weight
		: (FABLE_INTERIOR > 0.5 || fable_bake_weight <= 0.0 ? 1.0 : fable_bake_weight);
	return w * FABLE_INTERIOR_BAKE;
}

/// The amb3 TEXTURE bake on its own — `fable_bake`'s mode 4, and the one bake the modern model
/// still emits (its 0.35 share in `fable_ambient`), so the lite variant calls it directly.
vec3 fable_bake_amb3(vec2 lightmap_uv) {
	// Not an interior test: `fable_sky_ambient.w` is the sky TETHER, published by
	// `Engine_LevelLighting` and 0 in the fable model. It decides model, not roof.
	float tethered = FABLE_SKY_TETHER > 0.0 ? 1.0 : fable_authored_bake_weight();
	vec2 at = lightmap_rect.xy + lightmap_uv * lightmap_rect.zw;
	// D3D12 / Intel Arc DXIL warning: light() and post-discard callers can run with inactive
	// helper lanes; always use explicit textureLod(..., 0.0) here so no implicit derivatives occur.
	return tethered * pow(max(textureLod(fable_prop_lightmaps, at, 0.0).rgb, vec3(0.0)),
		vec3(FABLE_BAKE_GAMMA));
}

vec3 fable_bake(vec3 world_normal, vec4 vertex_colour, vec2 lightmap_uv) {
	float mode = FABLE_MODE;

	// The remaster weight rides the AUTHORED bakes (modes 2/3/4). The probe field stays at
	// full strength — it is the ambient a dynamic thing stands in, not a painted picture of
	// sunlight, and dimming it blacked out every character at night.
	float authored = fable_authored_bake_weight();

	if (mode > 3.5) {
		// The amb3 TEXTURE bake — the mesh's own TexUV2 channel, absolute over the object's
		// 64x64 lightmap (remapped into the region atlas). Single 1.3 decode: the amb3 vertex
		// shader applies no 2.2, unlike amb1's vertex colours.
		//
		// NO SKY TETHER AND NO RESIDUAL WEIGHT HERE, alone of the lit modes: amb3 lightmaps
		// are INTERIORS-ONLY in the shipped data. A windowless room must not tint toward a sky
		// it cannot see, and it has no live sun to hand its look to — the modern model's lower
		// bake weight would simply darken it. The tether being active IS the modern signal, so
		// interiors ride at full authored strength there; fable mode keeps the dial for both.
		return fable_bake_amb3(lightmap_uv);
	}

	if (mode > 2.5) {
		// The vertex-colour bake, decoded twice: 2.2 in the AMB1 vertex shader, then 1.3 here.
		return authored * pow(
			max(vertex_colour.rgb, vec3(0.0)),
			vec3(FABLE_VERTEX_BAKE_GAMMA * FABLE_BAKE_GAMMA));
	}
	if (mode > 1.5) {
		return authored * pow(max(vertex_colour.rgb, vec3(0.0)), vec3(FABLE_BAKE_GAMMA));
	}
	if (mode > 0.5) {
		// The PRT probe, which its own vertex shader (AMB2) hands over undecoded.
		return pow(fable_probe_bake(world_normal), vec3(FABLE_BAKE_GAMMA));
	}
	return vec3(0.0);
}

/// THE SKY TETHER, ONE RULE FOR EVERY EXTERIOR BAKE — and it runs on the FINISHED ambient
/// half, AFTER LightmapColour. Mixing inside fable_bake put the sky target UNDER the theme's
/// lightmap factor, and that factor is enormous and blue — (4.6, 5.1, 7.1) at midday in
/// chapter2posh, the 360's way of pushing skylight into its bakes — so the "sky" the props
/// blended toward arrived five-to-seven-fold too strong and deep blue, while terrain mixed
/// after the factor: a wash AND a seam. Tethering the probes alone was the previous seam
/// (probe-lit bridge segments tracking a red sunset beside untethered vertex-baked ones), so
/// the rule covers modes 1/2/3; mode 4 (amb3, interiors-only) never calls this — a windowless
/// room must not tint toward a sky it cannot see. `fable_sky_ambient.w` is 0 in fable mode.
vec3 fable_sky_tether(vec3 ambient_half) {
	return mix(ambient_half, fable_sky_ambient.rgb, FABLE_SKY_TETHER);
}

/// Baked irradiance plus the theme's flat ambient — the second half of the guest's line.
///
/// The whole composition is `bake * LightmapFactor + GlobalAmbient`, and it is PROVEN from the
/// shipped shader rather than the executable. Recompiling the Xenos microcode in Shaders.sbk
/// gives PSHADER_STANDARDMATERIAL_..._AMB1 a named constant buffer and one line:
///
///     r12.xyz = bake.xyz * g_LightmapFactorAndSRGBGamma.xyz + g_GlobalAmbientAndBrightness.xyz
///
/// So the theme's LightmapColour IS the lightmap factor — the constant says so in its own name.
/// This is why IDA could not close it: the multiply never happens on the CPU, which is exactly
/// why `theme+0x40` looked like a value nothing consumed.
///
/// THE FACTOR IS THE CALLER'S, not applied here, because the two callers are not in the same
/// state. Props multiply it in and the magnitudes agree — the SH lands near 0.17 for this
/// region and 0.17 x 3.54 is 0.60. Terrain does not, because our lightmap binding is still
/// wrong in three ways and applying the factor to the wrong operand clips the ground to white;
/// the reasoning is recorded at that call site.
/// 1.0 WHEN GODOT'S GI CARRIES THE BAKE — the modern model. The guest's fill is two terms,
/// `bake * LightmapColour + GlobalAmbient`, and they are different KINDS of light:
///   the BAKE is occluded and varies across space — that is what Godot's GI now is, so at 1 no
///   per-instance bake (probe/PRT, vertex colours, texture lightmap) emits, or the GI would
///   bounce it a second time;
///   GLOBALAMBIENT is flat, unoccluded and added last — a FLOOR. It stays in both models and it
///   cannot be Godot's environment ambient: inside an SDFGI cascade the engine does
///   `ambient_light = diffuse` (scene_forward_clustered.glsl), REPLACING that ambient with the
///   trace, which is zero under a canopy or beside a wall. Gating the floor off as well left
///   every shadow in Fairfax Gardens black.
/// 0 is the fable model, where Godot's ambient has no energy and both terms are emitted here.
global uniform float fable_unified = 0.0;

/// Physical radiance boost for emissive maps in HDR output mode (1.0 in SDR).
global uniform float fable_emission_boost = 1.0;

/// THE BAKE'S UNOCCLUDED SHARE, modern model only (zero in the fable model). The guest's bake is
/// fill that reaches UNDER a canopy — a night forest floor holds `bake * LightmapColour`, blue and
/// readable — and the GI's sky light reaches only where the sky is seen, so handing it the whole
/// bake left that floor black. A share of the mean bake stays here, flat, in the theme's own
/// `LightmapColour`; the rest is the ambient the GI traces. See `ModernFloorShare`.
global uniform vec3 fable_fill_floor = vec3(0.0);

#if defined(FABLE_LITE_AMBIENT_FOLD) || defined(FABLE_LITE_FLAT_LEAVES)
/// The environment's Color-source ambient as the renderer reads it, `srgb_to_linear(colour) *
/// energy`; zero where the environment has none.
global uniform vec3 fable_godot_ambient = vec3(0.0);

vec3 fable_godot_ambient_fold(vec3 albedo, float ao, float metallic) {
	return albedo * fable_godot_ambient * (ao * (1.0 - metallic));
}
#endif

/// Closed-form ambient normal-map darkening: `mix(fable_darkening, 1, nb^2)` where
/// `nb = saturate(dot(normalize(mix(N, A, t)), M))` and `t = (dot(N, A) + 1) / 2`, using the
/// closed-form squared length `(1 + c + c^2 - c^3) / 2` in one division instead of three normalises.
vec3 fable_lean_darken_dir(vec3 normal, vec3 mapped, vec3 ref_dir) {
	vec3 a = normalize(ref_dir);
	float c = dot(normal, a);
	float t = 0.5 * (c + 1.0);
	float x = max(mix(dot(normal, mapped), dot(a, mapped), t), 0.0);
	float bent_sq = 0.5 * (1.0 + (c * (1.0 + (c * (1.0 - c)))));
	FABLE_LITE_MP float nb_sq = min((x * x) / bent_sq, 1.0);
	return mix(fable_darkening, vec3(1.0), nb_sq);
}

vec3 fable_lean_darken(vec3 normal, vec3 mapped, mat4 inv_view) {
	return fable_lean_darken_dir(normal, mapped, vec3(fable_ambient_ref.x, fable_ambient_ref.z, fable_ambient_ref.y) * mat3(inv_view));
}

/// Pre-baked 2D world-space ground contact AO + walkable-floor height map
/// (RGBA8 UNORM: R = terrain AO, G = walkable-floor AO, B/A = little-endian 16-bit normalized walkable height).
/// fable_terrain_ao_height carries (minH, spanH, texWidth, texHeight); texWidth > 1.5 indicates an active bake.
global uniform sampler2D fable_terrain_contact_ao : filter_linear, repeat_disable, hint_default_white;
global uniform vec4 fable_terrain_ao_rect = vec4(0.0);
global uniform vec4 fable_terrain_ao_height = vec4(0.0, 1.0, 0.0, 0.0);
global uniform float fable_ao_strength = 1.0;
global uniform float fable_ao_light_affect = 0.25;

/// Per-placement baked static world AO factor for single MeshInstance3D props (MultiMesh props carry it in COLOR.a).
instance uniform float instance_baked_ao : instance_index(9) = 1.0;

vec2 fable_sample_terrain_ao_and_height(vec3 world_pos) {
	if (FABLE_UNIFIED <= 0.5 || FABLE_AO_STRENGTH <= 0.001 ||
	    fable_terrain_ao_rect.z <= 0.0 || fable_terrain_ao_rect.w <= 0.0) {
		return vec2(1.0, world_pos.y);
	}
	vec2 grid_uv = vec2(
		(-world_pos.x - fable_terrain_ao_rect.x) * fable_terrain_ao_rect.z,
		(world_pos.z - fable_terrain_ao_rect.y) * fable_terrain_ao_rect.w);
	if (grid_uv.x < 0.0 || grid_uv.x > 1.0 || grid_uv.y < 0.0 || grid_uv.y > 1.0) {
		return vec2(1.0, world_pos.y);
	}
	vec2 dim = max(fable_terrain_ao_height.zw, vec2(2.0));
	vec2 tex_uv = (grid_uv * (dim - 1.0) + 0.5) / dim;
	vec4 raw = textureLod(fable_terrain_contact_ao, tex_uv, 0.0);
	float norm_h = (raw.b * 255.0 + raw.a * 65280.0) * (1.0 / 65535.0);
	float ground_y = fable_terrain_ao_height.z > 1.5
		? (fable_terrain_ao_height.x + norm_h * fable_terrain_ao_height.y)
		: world_pos.y;
	return vec2(raw.r, ground_y);
}

float fable_sample_terrain_ao(vec3 world_pos) {
#ifdef FABLE_LITE_OWN_TERRAIN_AO
	return 1.0;
#else
	if (FABLE_UNIFIED <= 0.5 || FABLE_AO_STRENGTH <= 0.001 ||
	    fable_terrain_ao_rect.z <= 0.0 || fable_terrain_ao_rect.w <= 0.0) {
		return 1.0;
	}
	vec2 grid_uv = vec2(
		(-world_pos.x - fable_terrain_ao_rect.x) * fable_terrain_ao_rect.z,
		(world_pos.z - fable_terrain_ao_rect.y) * fable_terrain_ao_rect.w);
	if (grid_uv.x < 0.0 || grid_uv.x > 1.0 || grid_uv.y < 0.0 || grid_uv.y > 1.0) {
		return 1.0;
	}
	vec2 dim = max(fable_terrain_ao_height.zw, vec2(2.0));
	vec2 tex_uv = (grid_uv * (dim - 1.0) + 0.5) / dim;
	return textureLod(fable_terrain_contact_ao, tex_uv, 0.0).r;
#endif
}

/// The map's 2x2 block from texel base_f (its lower corner, in texels): G and the decoded floor height
/// of each tap, in textureGather's order x = (0, 1), y = (1, 1), z = (1, 0), w = (0, 0). The gather
/// point is the block's centre, half a texel from any edge of the footprint's choice, so the hardware
/// picks the block floor() picked; at the map's last row or column the clamp-to-edge sampler repeats
/// the edge texel, as the texelFetch readers' min() does.
void fable_gather_ground_taps(vec2 base_f, out vec4 g, out vec4 h) {
	vec2 uv = (base_f + 1.0) / fable_terrain_ao_height.zw;
	g = textureGather(fable_terrain_contact_ao, uv, 1);
	vec4 lo = textureGather(fable_terrain_contact_ao, uv, 2);
	vec4 hi = textureGather(fable_terrain_contact_ao, uv, 3);
	h = fable_terrain_ao_height.x + (lo * 255.0 + hi * 65280.0) * (fable_terrain_ao_height.y * (1.0 / 65535.0));
}

bool fable_gather_ground_taps_if_near(
		vec2 base_f, float min_h, float span_h, float world_y, float below_margin, float above_margin,
		out vec4 g, out vec4 h) {
	vec2 uv = (base_f + 1.0) / fable_terrain_ao_height.zw;
	// Stage 1: fetch only the high height byte (channel A). If every texel in the 2x2 footprint
	// cannot possibly reach world_y within [-below_margin, +above_margin], hw is identically 0.
	vec4 hi = textureGather(fable_terrain_contact_ao, uv, 3);
	float min_hi = min(min(hi.x, hi.y), min(hi.z, hi.w));
	float max_hi = max(max(hi.x, hi.y), max(hi.z, hi.w));
	float min_h_coarse = min_h + min_hi * (span_h * (65280.0 / 65535.0));
	float max_h_coarse = min_h + (255.0 + max_hi * 65280.0) * (span_h * (1.0 / 65535.0));
	if (world_y > max_h_coarse + above_margin || world_y < min_h_coarse - below_margin) {
		return false;
	}
	// Stage 2: fetch occlusion (channel G). Open ground with zero contact AO skips the lo gather.
	g = textureGather(fable_terrain_contact_ao, uv, 1);
	if (min(min(g.x, g.y), min(g.z, g.w)) >= 0.999) {
		return false;
	}
	vec4 lo = textureGather(fable_terrain_contact_ao, uv, 2);
	h = min_h + (lo * 255.0 + hi * 65280.0) * (span_h * (1.0 / 65535.0));
	return true;
}

float fable_evaluate_prop_baked_ao(float color_alpha, vec3 world_pos) {
#if defined(FABLE_LITE) && defined(FABLE_LITE_NO_BAKED_AO)
	return 1.0;
#else
	if (FABLE_UNIFIED <= 0.5 || FABLE_AO_STRENGTH <= 0.001) {
		return 1.0;
	}
	float vertex_ao = color_alpha > 0.001 ? color_alpha : 1.0;
	float inst_ao = instance_baked_ao > 0.001 ? instance_baked_ao : 1.0;
#if defined(FABLE_LITE) && defined(FABLE_LITE_NO_PROP_GROUND_AO)
	return vertex_ao * inst_ao;
#else
	if (fable_terrain_ao_height.z <= 1.5 ||
	    fable_terrain_ao_rect.z <= 0.0 || fable_terrain_ao_rect.w <= 0.0) {
		return vertex_ao * inst_ao;
	}
	float min_h = fable_terrain_ao_height.x;
	float span_h = fable_terrain_ao_height.y;
	if (world_pos.y < min_h - 0.45 || world_pos.y > min_h + span_h + 0.45) {
		return vertex_ao * inst_ao;
	}
	vec2 grid_uv = vec2(
		(-world_pos.x - fable_terrain_ao_rect.x) * fable_terrain_ao_rect.z,
		(world_pos.z - fable_terrain_ao_rect.y) * fable_terrain_ao_rect.w);
	if (grid_uv.x < 0.0 || grid_uv.x > 1.0 || grid_uv.y < 0.0 || grid_uv.y > 1.0) {
		return vertex_ao * inst_ao;
	}

	vec2 st = grid_uv * (fable_terrain_ao_height.zw - vec2(1.0));
	vec2 base_f = floor(st);
	vec2 f = st - base_f;
	vec4 g;
	vec4 h;
	if (!fable_gather_ground_taps_if_near(base_f, min_h, span_h, world_pos.y, 0.42, 0.42, g, h)) {
		return vertex_ao * inst_ao;
	}

	vec4 hw = vec4(1.0) - smoothstep(vec4(0.06), vec4(0.42), abs(vec4(world_pos.y) - h));
	vec4 b = vec4((1.0 - f.x) * f.y, f.x * f.y, f.x * (1.0 - f.y), (1.0 - f.x) * (1.0 - f.y));
	float sum_w = dot(b, hw);
	float bilin_occ = dot(b, (vec4(1.0) - g) * hw);
	float boost = mix(1.18, 1.0, min(sum_w, 1.0));
	float ground_contact_ao = max(1.0 - bilin_occ * boost, 0.08);
	return vertex_ao * min(inst_ao, ground_contact_ao);
#endif
#endif
}

float fable_evaluate_prop_baked_ao_normal(float color_alpha, vec3 world_pos, vec3 world_normal) {
#if defined(FABLE_LITE) && defined(FABLE_LITE_NO_BAKED_AO)
	return 1.0;
#else
	if (FABLE_UNIFIED <= 0.5 || FABLE_AO_STRENGTH <= 0.001) {
		return 1.0;
	}
	float vertex_ao = color_alpha > 0.001 ? color_alpha : 1.0;
	float inst_ao = instance_baked_ao > 0.001 ? instance_baked_ao : 1.0;
#if defined(FABLE_LITE) && defined(FABLE_LITE_NO_PROP_GROUND_AO)
	return vertex_ao * inst_ao;
#else
	if (fable_terrain_ao_height.z <= 1.5 ||
	    fable_terrain_ao_rect.z <= 0.0 || fable_terrain_ao_rect.w <= 0.0) {
		return vertex_ao * inst_ao;
	}
	float min_h = fable_terrain_ao_height.x;
	float span_h = fable_terrain_ao_height.y;
	if (world_pos.y < min_h - 0.55 || world_pos.y > min_h + span_h + 0.65) {
		return vertex_ao * inst_ao;
	}

	// Downward-facing undersides (eaves, archway soffits, carriage chassis bottoms) must never receive upward ground walk_ao.
	float down_reject = smoothstep(-0.45, -0.05, world_normal.y);
	if (down_reject <= 0.001) {
		return vertex_ao * inst_ao;
	}
	float up_ny = max(0.0, min(1.0, world_normal.y));
	float horiz_share = smoothstep(0.15, 0.65, up_ny);
	vec2 n_xz = vec2(world_normal.x, world_normal.z);
	float n_xz_len = length(n_xz);
	// Offset outward from vertical bases (~1.15 ground-AO texels, 9..14 cm) so walls, crates, fence plinths,
	// and statue bases sample adjacent floor contact without overshooting narrow 22 cm stone steps.
	vec2 texel_metres = vec2(
		1.0 / max(fable_terrain_ao_height.z * fable_terrain_ao_rect.z, 2.0),
		1.0 / max(fable_terrain_ao_height.w * fable_terrain_ao_rect.w, 2.0));
	vec2 outward_reach = min(max(texel_metres * 1.15, vec2(0.09)), vec2(0.14));
	vec2 sample_xz = world_pos.xz;
	if (n_xz_len > 1e-3) {
		sample_xz += (n_xz / n_xz_len) * outward_reach * (1.0 - 0.65 * horiz_share);
	}

	vec2 grid_uv = vec2(
		(-sample_xz.x - fable_terrain_ao_rect.x) * fable_terrain_ao_rect.z,
		(sample_xz.y - fable_terrain_ao_rect.y) * fable_terrain_ao_rect.w);
	if (grid_uv.x < 0.0 || grid_uv.x > 1.0 || grid_uv.y < 0.0 || grid_uv.y > 1.0) {
		return vertex_ao * inst_ao;
	}

	float inner_h = mix(0.03, 0.05, horiz_share);
	float outer_h = mix(0.42, 0.32, horiz_share);
	vec2 st = grid_uv * (fable_terrain_ao_height.zw - vec2(1.0));
	vec2 base_f = floor(st);
	vec2 f = st - base_f;
	vec4 g;
	vec4 h;
	if (!fable_gather_ground_taps_if_near(base_f, min_h, span_h, world_pos.y, 0.26, outer_h, g, h)) {
		return vertex_ao * inst_ao;
	}

	// Signed elevation above support floor: reject taps that jumped onto a ledge >26 cm above this fragment,
	// and blend per-tap occlusion strictly bilinearly (C0 continuous across height steps, zero texel stamps).
	vec4 dy = vec4(world_pos.y) - h;
	vec4 hw = (vec4(1.0) - smoothstep(vec4(0.05), vec4(0.26), max(-dy, vec4(0.0))))
		* (vec4(1.0) - smoothstep(vec4(inner_h), vec4(outer_h), max(dy, vec4(0.0))));
	vec4 b = vec4((1.0 - f.x) * f.y, f.x * f.y, f.x * (1.0 - f.y), (1.0 - f.x) * (1.0 - f.y));
	float sum_w = dot(b, hw);
	float bilin_occ = dot(b, (vec4(1.0) - g) * hw) * down_reject;
	float boost = mix(1.22, 1.0, min(sum_w, 1.0));
	float min_wall_floor = mix(0.18, 0.05, horiz_share);
	float ground_contact_ao = max(1.0 - bilin_occ * boost, min_wall_floor);
	return vertex_ao * min(inst_ao, ground_contact_ao);
#endif
#endif
}

float fable_apply_ao_strength(float raw_ao) {
#if defined(FABLE_LITE) && defined(FABLE_LITE_NO_BAKED_AO)
	return 1.0;
#else
	if (FABLE_AO_STRENGTH <= 0.001 || raw_ao >= 0.999) {
		return 1.0;
	}
#if defined(FABLE_LITE) && defined(FABLE_LITE_AO_LINEAR)
	return max(mix(1.0, raw_ao, FABLE_AO_STRENGTH), 1e-4);
#elif (defined(FABLE_LITE_MODERN) || defined(FABLE_MODERN_DIRECT)) && defined(FABLE_LITE_FOLD_AO_DEFAULTS)
	return max(raw_ao, 1e-4);
#else
	if (abs(FABLE_AO_STRENGTH - 1.0) < 0.01) {
		return max(raw_ao, 1e-4);
	}
	return pow(max(raw_ao, 1e-4), FABLE_AO_STRENGTH);
#endif
#endif
}

#ifndef FABLE_LITE
global uniform sampler2D fable_ssao_tex : filter_linear, repeat_disable, hint_default_white;
global uniform sampler2D fable_ssao_tex_second : filter_linear, repeat_disable, hint_default_white;
global uniform float fable_ssao_valid = 0.0;

float fable_sample_screen_ao(vec2 screen_uv, uint cam_layers) {
	if (fable_ssao_valid <= 0.5 || FABLE_UNIFIED <= 0.5 ||
	    FABLE_AO_STRENGTH <= 0.001 || (cam_layers & 1u) == 0u) {
		return 1.0;
	}
	bool second_view = (cam_layers & (1u << 28u)) != 0u;
	float raw = second_view
		? textureLod(fable_ssao_tex_second, screen_uv, 0.0).r
		: textureLod(fable_ssao_tex, screen_uv, 0.0).r;
	return max(0.0, min(1.0, raw));
}
#endif

float fable_screen_ao_union(float macro_ao, vec2 screen_uv, uint cam_layers) {
#ifdef FABLE_LITE
	return max(macro_ao, 0.0);
#else
	float b = max(0.0, min(1.0, macro_ao));
	float s = fable_sample_screen_ao(screen_uv, cam_layers);
	float lo = min(b, s);
	float hi = max(b, s);
	return lo * mix(1.0, hi, 0.25);
#endif
}

#ifndef FABLE_LITE
float fable_combine_ao(float micro_ao, float baked_ao, float screen_ao) {
	float micro_c = max(micro_ao, 0.0);
	if (FABLE_UNIFIED <= 0.5) {
		return micro_c;
	}
	float b = max(0.0, min(1.0, baked_ao));
	float s = max(0.0, min(1.0, screen_ao));
	float macro_lo = min(b, s);
	float macro_hi = max(b, s);
	float macro_union = macro_lo * mix(1.0, macro_hi, 0.25);
	return fable_apply_ao_strength(micro_c * macro_union);
}
#endif

// FULL PRECISION: relaxed precision caused Adreno 640 to blow out sun-facing modern surfaces.
float fable_direct_ao(float combined_ao) {
#if defined(FABLE_LITE) && (defined(FABLE_LITE_NO_BAKED_AO) || defined(FABLE_LITE_NO_DIRECT_AO))
	return 1.0;
#else
	float w = max(0.0, min(1.0, FABLE_UNIFIED * FABLE_AO_LIGHT_AFFECT));
	return mix(1.0, combined_ao, w);
#endif
}

float fable_direct_ao_for_light(float combined_ao, bool directional) {
#if defined(FABLE_LITE) && (defined(FABLE_LITE_NO_BAKED_AO) || defined(FABLE_LITE_NO_DIRECT_AO))
	return 1.0;
#else
	if (directional) {
		return fable_direct_ao(combined_ao);
	}
	// Callers write v_combined_ao in [0, 1], making redundant clamps unnecessary.
	float occ = 1.0 - combined_ao;
	float active_gate = step(0.001, FABLE_AO_LIGHT_AFFECT);
	float local_w = max(0.0, min(0.82, FABLE_UNIFIED * active_gate * max(FABLE_AO_LIGHT_AFFECT * 2.2, 0.58)));
	return 1.0 - local_w * occ * mix(0.55, 1.0, occ);
#endif
}

float fable_specular_ao(float combined_ao) {
#if defined(FABLE_LITE) && (defined(FABLE_LITE_NO_BAKED_AO) || defined(FABLE_LITE_NO_DIRECT_AO))
	return 1.0;
#else
	float spec_occ = min(1.0, combined_ao * combined_ao + 0.15 * combined_ao);
	return mix(1.0, spec_occ, max(0.0, min(1.0, FABLE_UNIFIED)));
#endif
}

vec3 fable_ambient(vec3 bake) {
	float is_amb3 = step(3.5, FABLE_MODE);
	return (bake * max(1.0 - FABLE_UNIFIED, is_amb3 * 0.35)) +
		(fable_ambient_colour + FABLE_FILL_FLOOR) * fable_ambient_scale;
}

vec3 fable_ambient_occluded(vec3 bake, float modern_ao, vec3 modern_darken) {
	float is_amb3 = step(3.5, FABLE_MODE);
	FABLE_LITE_MP vec3 floor_fill = (fable_ambient_colour + FABLE_FILL_FLOOR) * fable_ambient_scale;
	FABLE_LITE_MP vec3 modern_mod = mix(vec3(1.0), modern_darken * max(modern_ao, 0.05), FABLE_UNIFIED);
	float amb3_ao = mix(1.0, max(modern_ao, 0.08), 0.78 * FABLE_UNIFIED);
	return (bake * max(1.0 - FABLE_UNIFIED, is_amb3 * 0.35 * amb3_ao)) + (floor_fill * modern_mod);
}

/// The main light. Lambert, because Fable's main light is one directional source and the
/// specular response is carried by the material's own maps rather than by this term.
///
/// ATTENUATION is where the shadow arrives, so a surface only needs to pass it through.
///
/// THE SUN IS NOT A SPECIAL CASE IN THE GUEST, and that is why this same function now carries the
/// region's placed lights too. There is no separate main-light constant anywhere in the shipped
/// microcode: across all 164 `pshader_{standard,landscape,repeated,tree,fur}material_*` blobs, not
/// one references a g_LightDirection or g_LightColour. Every light — sun, torch, lantern — is a
/// slot in ONE array, `g_GlobalLightParamsPS` at pixel register c80, and the `BLT<N>` in a
/// permutation's name is how many of those slots it shades. So the accumulation Godot performs by
/// calling `light()` once per light IS the guest's sum over slots, and a placed light travels
/// exactly the arithmetic below.
///
/// WHAT WE DO NOT REPRODUCE IS THE FALLOFF CURVE, and it is worth being precise about the gap
/// rather than quietly living with it. The guest's distance term is LINEAR, one radius, no
/// inverse-square — from `0263_pshader_standardmaterial_blt1_glt1_mist0`, with c255.x = 1.0:
///
///     r2.xzw = -r2.xyz * g_GlobalLightParamsPS(0).www + g_GlobalLightParamsPS(0).xyz;
///     r1.x   = dot(r2.wxz, r2.wxz);
///     r0.w   = sqrt(abs(r1.x));                                          // d
///     r1.x   = saturate(-r0.w * g_GlobalLightParamsPS(16).x + c255.x);   // saturate(1 - d/range)
///
/// and every one of the 260 blobs touching that slot has the same form. The two combine through a
/// per-light scalar S that also selects directional: `local = lerp(1, cone * atten, S)`, with
/// S = 1 for point and spot and S = 0 for the sun.
///
/// THE DENOMINATOR IS NOT THE AUTHORED RANGE ON ITS OWN. Slot 16's value is built on the CPU by
/// the per-light fill at vtable+0x38 — `sub_8223B1B8` for point, `sub_82A6CDD0` for spot — and both
/// divide by a PRODUCT:
///
///     8223b24c  lfs   f11, 0x1C4(r3)     ; a second scale on the render light
///     8223b254  lfs   f10, 0x140(r3)     ; the authored Range
///     8223b25c  fmuls f9, f11, f10
///     8223b264  fdivs f8, f0, f9         ; f0 = 1.0  ->  A = 1 / (scale * Range)
///
/// The same product is the light's bounding-sphere radius in `sub_82AB6670`, so `scale * Range` is
/// its true reach.
///
/// +0x1C4 DEFAULTS TO 1.0, so our OmniRange — the authored Range alone — is right. The render
/// light's constructor `sub_82B1BFD0` initialises both scales explicitly:
///
///     82b1c068  *(float *)(r31 + 448) = 1.0    ; +0x1C0, the colour scale
///     82b1c070  *(float *)(r31 + 452) = 1.0    ; +0x1C4, the range scale
///
/// so `scale * Range == Range` and, on the colour side, `sub_8223B1B8` splats +0x1C0 over the
/// premultiplied colour at +0xD0 to no effect. Both were previously recorded here as unknown.
///
/// NOT FULLY CLOSED, and the gap is worth stating: the scan that found no other write to these
/// offsets looked for scalar stores. A vector store covering 0x1C0..0x1CF would not appear in a
/// `stfs`-displacement search, so "nothing ever overrides the default" is inferred, not proven.
///
/// The cone IS fully recovered, from the spot fill: `K = cos(HalfAngle)` and
/// `M = 1 / (1 - cos(HalfAngle))` (0x82A6CFB0/0x82A6CFB4), so the shader's
/// `saturate((dot(L, axis) - K) * M)` is `saturate((cos - cos θ) / (1 - cos θ))` — a linear ramp
/// from the cone edge to the axis, from ONE angle. There is no inner/outer pair anywhere.
/// Point and directional lights store the identity K = -1, M = 1.
///
/// The per-light COLOUR needs no work from us: the guest premultiplies it on the CPU at primitive
/// construction, `colour = LightColour[rgb]/255 * Intensity * IntensityFadeMultiplier`
/// (`sub_825C2108`), which is the same product Godot forms from LightColor x LightEnergy.
///
/// Seven is a hard cap, not a convention: `sub_82B1EDC0` reserves 36 constant registers (576 bytes)
/// and clears exactly seven slots, and `sub_82B1EE68` buckets the gathered count through the table
/// at 0x833216F4 = {1,1,2,4,4,7,7,7,0} to pick the BLT1/2/4/7 permutation.
///
/// Godot's native distance falloff (`OmniAttenuation = 1.0` / `SpotAttenuation = 1.0`,
/// `((1 - (d/R)^4)^2) / d`, clamped at <= 1.0 for d < 1m) and static shadow atlas lookup.
///
/// Placed lights carry a record in `fable_light_table` so `fable_attenuation` can sample the
/// baked octahedral static shadow atlas (`fable_static_shadow_atlas`) and enforce the live
/// flickering radius (`row1.x`) without moving the node's spatial AABB when shrinking.
/// Unregistered lights (FX lights, spell lights, mod lights) use `clamp(godot_attenuation, 0.0, 1.0)`
/// directly.
global uniform sampler3D fable_baked_gi_indirection : filter_nearest, repeat_disable;
global uniform sampler3D fable_baked_gi_indoor : filter_linear, repeat_disable;
global uniform sampler3D fable_baked_gi_night : filter_linear, repeat_disable;
global uniform sampler3D fable_baked_gi_sky : filter_linear, repeat_disable;
global uniform sampler3D fable_baked_gi_dir : filter_linear, repeat_disable;
global uniform vec4 fable_baked_gi_bounds_min = vec4(0.0, 0.0, 0.0, 4.0);
global uniform vec4 fable_baked_gi_bounds_inv = vec4(0.0, 0.0, 0.0, 0.0);
global uniform vec4 fable_baked_gi_grid = vec4(1.0, 1.0, 1.0, 1.0);
global uniform vec4 fable_baked_gi_weights = vec4(1.0, 1.0, 1.0, 0.0);
global uniform vec4 fable_baked_gi_sky_tint = vec4(1.0, 1.0, 1.0, 1.0);

vec3 fable_sample_baked_gi_ao(vec3 world_pos, vec3 world_normal, float combined_ao) {
	if (FABLE_UNIFIED <= 0.5 || fable_baked_gi_weights.w <= 0.001) {
		return vec3(0.0);
	}

	vec3 grid_dims = max(fable_baked_gi_grid.xyz, vec3(1.0));
	vec3 cell_size = 1.0 / max(fable_baked_gi_bounds_inv.xyz * grid_dims, vec3(1e-4));
	float probe_step = (cell_size.x + cell_size.y + cell_size.z) * (1.0 / 9.0);
	vec3 biased_pos = world_pos + (world_normal * clamp(probe_step * 0.35, 0.12, 0.55));

	vec3 uvw = (biased_pos - fable_baked_gi_bounds_min.xyz) * fable_baked_gi_bounds_inv.xyz;
	if (any(lessThan(uvw, vec3(0.0))) || any(greaterThanEqual(uvw, vec3(1.0)))) {
		return vec3(0.0);
	}

	vec3 margin = min(uvw, vec3(1.0) - uvw) * grid_dims;
	float edge_fade = clamp(min(margin.x, min(margin.y, margin.z)) * 2.0, 0.0, 1.0);
	vec3 cell_f = uvw * grid_dims;
	ivec3 cell = clamp(ivec3(floor(cell_f)), ivec3(0), ivec3(grid_dims) - ivec3(1));
	vec4 ind = texelFetch(fable_baked_gi_indirection, cell, 0);
	if (ind.a < 0.5) {
		return vec3(0.0);
	}

	vec3 brick_coord = floor(ind.rgb * 255.0 + 0.5);
	float inv_pool_size = (fable_baked_gi_bounds_inv.w > 0.0 && fable_baked_gi_bounds_inv.w < 0.5)
		? fable_baked_gi_bounds_inv.w
		: (1.0 / max(float(textureSize(fable_baked_gi_indoor, 0).x), 4.0));
	vec3 local_frac = fract(cell_f);
	vec3 brick_texel = (brick_coord * 4.0) + vec3(0.5) + (local_frac * 3.0);
	vec3 pool_uv = brick_texel * inv_pool_size;

	// Uniform-gated reads skip night emission during midday and sky fill indoors across the whole wavefront.
	vec3 indoor = fable_baked_gi_weights.x > 0.005
		? textureLod(fable_baked_gi_indoor, pool_uv, 0.0).rgb * fable_baked_gi_weights.x
		: vec3(0.0);
	vec3 night = fable_baked_gi_weights.y > 0.005
		? textureLod(fable_baked_gi_night, pool_uv, 0.0).rgb * fable_baked_gi_weights.y
		: vec3(0.0);
	vec3 sky = fable_baked_gi_weights.z > 0.005
		? textureLod(fable_baked_gi_sky, pool_uv, 0.0).rgb * fable_baked_gi_sky_tint.rgb * fable_baked_gi_weights.z
		: vec3(0.0);

	float lamp_ao = fable_direct_ao_for_light(combined_ao, false);
	float sky_ao = max(combined_ao, 0.15);
	vec3 total = ((indoor + night) * lamp_ao + (sky * sky_ao)) * (fable_baked_gi_weights.w * edge_fade);

#ifndef FABLE_LITE
	if (max(total.r, max(total.g, total.b)) > 1e-4) {
		vec4 dir_info = textureLod(fable_baked_gi_dir, pool_uv, 0.0);
		vec3 dom_dir = (dir_info.xyz * 2.0) - vec3(1.0);
		float dir_len2 = dot(dom_dir, dom_dir);
		if (dir_len2 > 1e-4) {
			vec3 d = dom_dir * inversesqrt(dir_len2);
			float ndotl = dot(world_normal, d);
			float half_lambert = clamp(0.5 + (0.5 * ndotl), 0.15, 1.35);
			total *= mix(1.0, half_lambert, clamp(dir_info.w, 0.0, 0.85));
		}
	}
#endif

	return max(total, vec3(0.0));
}

vec3 fable_sample_baked_gi(vec3 world_pos, vec3 world_normal) {
	return fable_sample_baked_gi_ao(world_pos, world_normal, 1.0);
}

vec2 fable_octahedral_uv(vec3 dir) {
	vec3 n = dir / max(abs(dir.x) + abs(dir.y) + abs(dir.z), 1e-6);
	vec2 oct = n.z >= 0.0
		? n.xy
		: (1.0 - abs(n.yx)) * vec2(n.x >= 0.0 ? 1.0 : -1.0, n.y >= 0.0 ? 1.0 : -1.0);
	return oct * 0.5 + 0.5;
}

float fable_sample_static_shadow_bilinear_pcf(
	vec3 sample_dir,
	vec3 atlas_rect,
	vec2 atlas_size,
	ivec2 tile_min,
	ivec2 tile_max,
	int layer_i,
	float receiver,
	float tap_softness
) {
	vec2 tile_uv = fable_octahedral_uv(sample_dir);
	vec2 uv = atlas_rect.xy + tile_uv * atlas_rect.z;
	vec2 uv_min = (vec2(tile_min) + vec2(0.501)) / atlas_size;
	vec2 uv_max = (vec2(tile_max) - vec2(0.499)) / atlas_size;
	vec2 gather_uv = clamp(uv, uv_min, uv_max);
	vec2 texel_pos = gather_uv * atlas_size - vec2(0.5);
	vec2 base_f = floor(texel_pos);
	vec2 frac_uv = clamp(texel_pos - base_f, vec2(0.0), vec2(1.0));
	vec2 center_uv = (base_f + vec2(1.0)) / atlas_size;

	vec4 d4 = textureGather(fable_static_shadow_atlas, vec3(center_uv, float(layer_i)), 0);
	float edge0 = receiver - tap_softness;
	vec4 s4 = smoothstep(vec4(edge0), vec4(receiver), d4);
	vec4 w4 = vec4(
		(1.0 - frac_uv.x) * frac_uv.y,
		frac_uv.x * frac_uv.y,
		frac_uv.x * (1.0 - frac_uv.y),
		(1.0 - frac_uv.x) * (1.0 - frac_uv.y));
	return dot(s4, w4);
}

float fable_sample_static_shadow_fast(vec3 light_to_world, float d, vec3 atlas_rect, float layer) {
	if (atlas_rect.z <= 0.0 || d <= 1e-4) {
		return 1.0;
	}

	vec2 atlas_size = max(fable_static_shadow_atlas_inv_size.xy, vec2(4.0));
	ivec2 atlas_dims_xy = ivec2(atlas_size);
	int layer_i = clamp(int(floor(layer + 0.5)), 0, int(max(fable_static_shadow_atlas_inv_size.w, 0.0)));

	ivec2 inner_min = ivec2(round(atlas_rect.xy * atlas_size));
	ivec2 inner_max = ivec2(round((atlas_rect.xy + vec2(atlas_rect.z)) * atlas_size));
	ivec2 tile_min = max(ivec2(0), inner_min - ivec2(1));
	ivec2 tile_max = min(max(atlas_dims_xy - ivec2(1), ivec2(0)), inner_max);

	float bias = max(0.006, d * 0.0022);
	float tap_softness = max(0.008, d * 0.0022);
	float receiver = d - bias;
	vec3 dir = light_to_world / max(d, 1e-4);

	return fable_sample_static_shadow_bilinear_pcf(
		dir, atlas_rect, atlas_size, tile_min, tile_max, layer_i, receiver, tap_softness);
}

float fable_sample_static_shadow_tiered(vec3 light_to_world, float d, float atten, vec3 atlas_rect, float layer) {
	if (atlas_rect.z <= 0.0 || d <= 1e-4) {
		return 1.0;
	}

	vec2 atlas_size = max(fable_static_shadow_atlas_inv_size.xy, vec2(4.0));
	ivec2 atlas_dims_xy = ivec2(atlas_size);
	int layer_i = clamp(int(floor(layer + 0.5)), 0, int(max(fable_static_shadow_atlas_inv_size.w, 0.0)));

	// Exact integer bounds including the 1-texel octahedral wrapped gutter owned by this light tile.
	ivec2 inner_min = ivec2(round(atlas_rect.xy * atlas_size));
	ivec2 inner_max = ivec2(round((atlas_rect.xy + vec2(atlas_rect.z)) * atlas_size));
	ivec2 tile_min = max(ivec2(0), inner_min - ivec2(1));
	ivec2 tile_max = min(max(atlas_dims_xy - ivec2(1), ivec2(0)), inner_max);

	float tile_texels = max(atlas_rect.z * atlas_size.x, 16.0);
	float texel_angle = 3.6 / tile_texels;

	// ShadowAtlasShaderSource already bakes slope-scaled texel depth bias into the R16F atlas.
	// Runtime comparison adds only a minimal FP16 quantization guard + tight transition ramp so
	// Balanced 2048 shadows keep full caster definition while bilinear + rotated sub-texel PCF smooths edges.
	float bias = max(0.006, d * 0.0022);
	float tap_softness = max(0.008, d * 0.0022);
	float receiver = d - bias;

	vec3 dir = light_to_world / max(d, 1e-4);
#ifdef FABLE_LITE
	return fable_sample_static_shadow_bilinear_pcf(
		dir, atlas_rect, atlas_size, tile_min, tile_max, layer_i, receiver, tap_softness);
#else
	if (atten <= 0.25 || d >= 10.0) {
		return fable_sample_static_shadow_bilinear_pcf(
			dir, atlas_rect, atlas_size, tile_min, tile_max, layer_i, receiver, tap_softness);
	}

	// Orthonormal ray-tangent basis so 4-tap rotated-grid sub-texel PCF wraps seamlessly across octahedral folds.
	vec3 up_ref = abs(dir.y) < 0.92 ? vec3(0.0, 1.0, 0.0) : vec3(1.0, 0.0, 0.0);
	vec3 t1 = normalize(cross(up_ref, dir));
	vec3 t2 = cross(dir, t1);

	float filter_angle = clamp(max(0.011 / max(d, 0.45), texel_angle * 0.42), texel_angle * 0.30, 0.020);
	vec3 o0 = t1 * (filter_angle * 0.62) + t2 * (filter_angle * 0.28);
	vec3 o1 = -t1 * (filter_angle * 0.28) + t2 * (filter_angle * 0.62);

	float k0 = fable_sample_static_shadow_bilinear_pcf(
		dir + o0, atlas_rect, atlas_size, tile_min, tile_max, layer_i, receiver, tap_softness);
	float k1 = fable_sample_static_shadow_bilinear_pcf(
		dir - o0, atlas_rect, atlas_size, tile_min, tile_max, layer_i, receiver, tap_softness);
	float k2 = fable_sample_static_shadow_bilinear_pcf(
		dir + o1, atlas_rect, atlas_size, tile_min, tile_max, layer_i, receiver, tap_softness);
	float k3 = fable_sample_static_shadow_bilinear_pcf(
		dir - o1, atlas_rect, atlas_size, tile_min, tile_max, layer_i, receiver, tap_softness);

	return (k0 + k1 + k2 + k3) * 0.25;
#endif
}

float fable_sample_static_shadow(vec3 light_to_world, float d, vec3 atlas_rect, float layer) {
	return fable_sample_static_shadow_tiered(light_to_world, d, 1.0, atlas_rect, layer);
}

/// How much the guest's NdotL gate opens per unit of NdotL: `g_NormalMapLightAngleConstants.w`.
///
/// The writer is `sub_821B16F8`'s tail via `sub_821B1B08`, descriptor
/// `unk_8331AD90` (register 23). It uploads { -mainLightDirection.xyz, w = 4.0f } — the w is the
/// literal `flt_8209B46C`. So the guest's gate is `saturate(4.0 * NdotL)`: fully open by
/// NdotL = 0.25, a soft-but-quick shutter at the terminator rather than a slope. The constant
/// bypasses the binding table and is stored straight into the device's PS shadow at
/// device+0x1780+16*23.
const float FABLE_SPEC_ANGLE_GATE = 4.0;

void fable_eval_one_baked_light(
	int slot,
	vec3 world_pos,
	vec3 world_normal,
	vec3 view_world,
	vec3 spec_colour,
	float spec_power,
	float direct_ao,
	float spec_ao,
	float surface_indoor,
	inout vec3 out_diffuse,
	inout vec3 out_specular
) {
	if (slot < 0 || slot >= 1000) {
		return;
	}

	vec4 r0 = texelFetch(fable_baked_light_table, ivec2(slot, 0), 0);
	float stated_range = r0.w;
	vec3 to_light = r0.xyz - world_pos;
	float dist_sq = dot(to_light, to_light);
	if (stated_range <= 1e-3 || dist_sq >= stated_range * stated_range) {
		return;
	}

	vec4 r1 = texelFetch(fable_baked_light_table, ivec2(slot, 1), 0);
	if (max(r1.r, max(r1.g, r1.b)) <= 1e-5) {
		return;
	}

	int flags = int(r1.w + 0.5);
	int zone_id = flags & 3;
	if ((zone_id == 1 && surface_indoor > 0.5) ||
	    (zone_id == 2 && surface_indoor < 0.5)) {
		return;
	}

	float dist = sqrt(max(dist_sq, 1e-8));
	vec3 L = to_light / dist;
	float ndotl = clamp(dot(world_normal, L), 0.0, 1.0);
	if (ndotl <= 1e-5) {
		return;
	}

	float cone_atten = 1.0;
	if ((flags & 4) != 0) {
		vec4 r3 = texelFetch(fable_baked_light_table, ivec2(slot, 3), 0);
		if (r3.w > -1.5) {
			float cos_a = dot(-L, r3.xyz);
			cone_atten = clamp((cos_a - r3.w) / max(1.0 - r3.w, 1e-4), 0.0, 1.0);
			if (cone_atten <= 1e-4) {
				return;
			}
		}
	}

	float u_s = clamp(dist / max(stated_range, 1e-3), 0.0, 1.0);
	float w_s = 1.0 - (u_s * u_s * u_s * u_s);
	w_s *= w_s;

	float raw_atten = (w_s * cone_atten) / max(dist, 0.25);
	float diff_atten;
	float spec_atten;
	if ((flags & 8) != 0) {
		vec4 r4 = texelFetch(fable_baked_light_table, ivec2(slot, 4), 0);
		float soft_r = max(r4.x, 1e-4);
		float node_range = max(r4.y, 1e-3);
		float soft_d2 = dist_sq + soft_r * soft_r;
		float inv_soft_d = inversesqrt(soft_d2);
		float u_n = clamp(dist / node_range, 0.0, 1.0);
		float w_n = 1.0 - (u_n * u_n * u_n * u_n);
		w_n *= w_n;
		float soft_gain = (w_n * 1.35 * cone_atten) * inv_soft_d;
		if (stated_range < node_range - 1e-3) {
			soft_gain *= clamp(w_s / max(w_n, 1e-4), 0.0, 1.0);
		}
		diff_atten = soft_gain;
		spec_atten = diff_atten * (dist_sq / max(soft_d2, 1e-4));
	} else {
		diff_atten = raw_atten <= 1.0 ? raw_atten : 1.0 + (0.65 * (1.0 - exp(-(raw_atten - 1.0) * 0.65)));
		spec_atten = raw_atten <= 1.0 ? raw_atten : 1.0 + (4.0 * (1.0 - exp(-(raw_atten - 1.0) * 0.35)));
	}

	if (diff_atten <= 1e-4) {
		return;
	}

	float shadow = 1.0;
#ifndef FABLE_LITE_NO_STATIC_SHADOW
	if ((flags & 16) != 0 && (diff_atten * ndotl) > 0.004) {
		vec4 r2 = texelFetch(fable_baked_light_table, ivec2(slot, 2), 0);
		float layer_f = floor(r2.w + 1e-4);
		float shadow_fade = clamp((r2.w - layer_f) * (1.0 / 0.995), 0.0, 1.0);
		if (r2.z > 0.0 && shadow_fade > 0.001) {
			float raw_shadow = fable_sample_static_shadow_fast(
				-to_light, dist, r2.xyz, layer_f);
			shadow = mix(1.0, raw_shadow, shadow_fade);
			if (shadow <= 1e-4) {
				return;
			}
		}
	}
#endif

	// Unbounded linear HDR radiance (no [0, 1] clamp, no emission_boost).
	out_diffuse += ndotl * diff_atten * shadow * r1.rgb * direct_ao;

#ifndef FABLE_NO_SPEC_PATH
	if (any(greaterThan(spec_colour, vec3(0.0)))) {
		vec3 R = reflect(-L, world_normal);
		float cosine = clamp(dot(view_world, R), 0.0, 1.0);
		if (cosine > 0.0) {
			float c2 = cosine * cosine;
			float lobe = abs(spec_power - 4.0) < 1e-3 ? (c2 * c2) : pow(cosine, max(spec_power, 1.0));
			float gate = clamp(FABLE_SPEC_ANGLE_GATE * ndotl, 0.0, 1.0);
			float focus = clamp((max(spec_power, 1.0) + 2.0) * 0.065, 1.0, 5.0);
			float ndotv = clamp(dot(world_normal, view_world), 0.0, 1.0);
			float omv = 1.0 - ndotv;
			float omv2 = omv * omv;
			float fresnel = 1.0 + (omv2 * omv2 * omv);
			out_specular += lobe * gate * (spec_atten * shadow * spec_ao) * (focus * fresnel) * r1.rgb * spec_colour;
		}
	}
#endif
}

void fable_sample_baked_direct_lights(
	vec3 world_pos,
	vec3 world_normal,
	vec3 view_world,
	vec3 spec_colour,
	float spec_power,
	float combined_ao,
	float surface_indoor,
	out vec3 out_diffuse,
	out vec3 out_specular
) {
	out_diffuse = vec3(0.0);
	out_specular = vec3(0.0);
	if (FABLE_UNIFIED <= 0.5 || fable_baked_light_grid_dims.w <= 0.5) {
		return;
	}

	int zone_header = int(fable_baked_light_grid_min.w + 0.5);
	if (zone_header >= 4) {
		bool zone_on = (surface_indoor < 0.5)
			? ((zone_header & 1) != 0)
			: ((zone_header & 2) != 0);
		if (!zone_on) {
			return;
		}
	}

	vec4 g0;
	vec4 g1;
	bool has_g1;
	if (!fable_baked_grid_fetch_cell(world_pos, g0, g1, has_g1)) {
		return;
	}

	float direct_ao = fable_direct_ao_for_light(combined_ao, false);
	float spec_ao = fable_specular_ao(combined_ao);

	// Single DXIL-safe loop (zero OpVectorExtractDynamic) avoids 8x shader inlining bloat.
	int max_count = has_g1 ? 8 : 4;
	for (int i = 0; i < max_count; i++) {
		float raw_slot = (i < 4)
			? ((i < 2) ? (i == 0 ? g0.x : g0.y) : (i == 2 ? g0.z : g0.w))
			: ((i < 6) ? (i == 4 ? g1.x : g1.y) : (i == 6 ? g1.z : g1.w));
		if (raw_slot < 0.5) {
			break;
		}
		fable_eval_one_baked_light(
			int(round(raw_slot)) - 1,
			world_pos, world_normal, view_world,
			spec_colour, spec_power, direct_ao, spec_ao, surface_indoor,
			out_diffuse, out_specular);
	}
}

float fable_attenuation_weighted_spec(
	float godot_attenuation,
	bool directional,
	float specular_amount,
	vec3 world,
	float surface_weight,
	out float spec_amb
) {
	spec_amb = 1.0;
	if (directional) {
		if (godot_attenuation <= 1e-4) {
			return 0.0;
		}
		spec_amb = FABLE_UNIFIED > 0.5 ? 1.55 : 1.0;
#if defined(FABLE_LITE) || defined(FABLE_SPEC_NO_CLOUD_SHADOW)
		return godot_attenuation;
#else
		return godot_attenuation * surface_cloud_transmission(world);
#endif
	}

	// Preserve exact 1.0 clamp in legacy Fable mode. In Modern Mode, decouple the near-field diffuse
	// source-radius ceiling (1.65x for d < 1m so walls behind sconces keep rich amber tone instead of
	// blowing out to flat white) from the full 5.0x HDR specular highlight peak passed via `spec_amb`.
	float raw_atten = max(godot_attenuation, 0.0);
	FABLE_LITE_MP float atten = FABLE_UNIFIED > 0.5
		? (raw_atten <= 1.0 ? raw_atten : 1.0 + (0.65 * (1.0 - exp(-(raw_atten - 1.0) * 0.65))))
		: clamp(raw_atten, 0.0, 1.0);
	float spec_atten = FABLE_UNIFIED > 0.5
		? (raw_atten <= 1.0 ? raw_atten : 1.0 + (4.0 * (1.0 - exp(-(raw_atten - 1.0) * 0.35))))
		: atten;
	if (atten <= 1e-4 || atten * surface_weight <= 1e-4) {
		return 0.0;
	}
	spec_amb = atten > 1e-4 ? (spec_atten / atten) : 1.0;

	int slot = int(specular_amount * 0.5 + 0.5) - 2;
	if (slot >= 0 && slot < 1000) {
#if defined(FABLE_LITE_ONE_ROW_LIGHT) && defined(FABLE_LITE_NO_STATIC_SHADOW)
		vec4 packed_record = texelFetch(fable_light_table, ivec2(slot, 3), 0);
		vec2 range_stated = unpackHalf2x16(floatBitsToUint(packed_record.w));
		vec4 record = vec4(packed_record.xyz, range_stated.x);
		float d = distance(world, record.xyz);
		float stated = range_stated.y;
		if (d >= stated) {
			return 0.0;
		}
		vec4 row2 = vec4(0.0);
#else
		vec4 record = texelFetch(fable_light_table, ivec2(slot, 0), 0);
		float d = distance(world, record.xyz);
		if (d >= record.w) {
			return 0.0;
		}
		vec4 row1 = texelFetch(fable_light_table, ivec2(slot, 1), 0);
		float stated = row1.x;
		if (d >= stated) {
			return 0.0;
		}
		vec4 row2 = texelFetch(fable_light_table, ivec2(slot, 2), 0);
#endif

		// Floating ambient lights (`row2.y > 0.0`) replace Godot's `1 / max(d, 1e-4)` point-source
		// singularity with a volume-conserving soft-core profile (`1.35 / sqrt(d^2 + soft_r^2)`),
		// while preserving dynamic entity shadow maps, spotlight cone ramps, and outer range.
		if (row2.y > 0.0) {
			float soft_r = row2.y;
			float d2 = d * d;
			float soft_d2 = d2 + soft_r * soft_r;
			float inv_soft_d = inversesqrt(soft_d2);
			float soft_gain = 1.35 * inv_soft_d;
			atten = min(max(godot_attenuation, 0.0) * max(d, 1e-4) * soft_gain, soft_gain);
			if (atten <= 1e-4 || atten * surface_weight <= 1e-4) {
				return 0.0;
			}
			spec_amb = d2 / max(soft_d2, 1e-4);
		}

		// When a flickering light breathes inward below its node range (`stated < record.w`),
		// smoothly window the falloff to zero at `stated`.
		if (stated < record.w - 1e-3) {
			FABLE_LITE_MP float r_s = clamp(d / max(stated, 1e-3), 0.0, 1.0);
			FABLE_LITE_MP float w_s = 1.0 - (r_s * r_s * r_s * r_s);
			w_s *= w_s;
			FABLE_LITE_MP float r_n = clamp(d / max(record.w, 1e-3), 0.0, 1.0);
			FABLE_LITE_MP float w_n = 1.0 - (r_n * r_n * r_n * r_n);
			w_n *= w_n;
			atten *= clamp(w_s / max(w_n, 1e-4), 0.0, 1.0);
			if (atten <= 1e-4 || atten * surface_weight <= 1e-4) {
				return 0.0;
			}
		}

#ifdef FABLE_LITE_NO_STATIC_SHADOW
		return atten;
#else
		float weighted_atten = atten * surface_weight;
		if (row1.w > 0.0 && weighted_atten > 0.004) {
			float static_shadow = fable_sample_static_shadow_tiered(
				world - record.xyz, d, weighted_atten, row1.yzw, row2.x);
			return atten * static_shadow;
		}
		return atten;
#endif
	}

	return atten;
}

float fable_attenuation_weighted(float godot_attenuation, bool directional, float specular_amount, vec3 world, float surface_weight) {
	float unused_spec_amb;
	return fable_attenuation_weighted_spec(godot_attenuation, directional, specular_amount, world, surface_weight, unused_spec_amb);
}

float fable_attenuation(float godot_attenuation, bool directional, float specular_amount, vec3 world) {
	return fable_attenuation_weighted(godot_attenuation, directional, specular_amount, world, 1.0);
}

/// +1 when the interpolated normal is on the side of the surface THE CAMERA SEES, -1 when it is
/// inside out. FRAGMENT STAGE: `view_position` is VERTEX, `view` is VIEW.
///
/// The surface is judged by its own geometry — the face normal from the screen-space derivatives
/// of the position, turned toward the viewer — and NOT by FRONT_FACING. These shaders draw with
/// culling off, and the rasteriser's facing follows the winding and the parent's handedness: the
/// world sits under a region root that negates X and rasterises entirely as BACK faces, a
/// guest-driven entity's node has determinant +1, and a garment or a brazier cage is modelled
/// double-sided, so whichever copy wins the depth test decides. Measured live with the facing
/// view: everything back-facing lit correctly and everything front-facing — the hero's coat,
/// waistcoat and trousers, the brazier — lit inside out. Geometry cannot disagree with itself.
// D3D12 / Intel Arc DXIL warning: dFdx()/dFdy() requires uniform 2x2 quad control flow.
// Precompute `cross(dFdx(VERTEX), dFdy(VERTEX))` BEFORE any per-pixel `discard;` or divergent branch
// and call `fable_normal_side_precomputed(...)` instead of calling `fable_normal_side(...)` afterwards.
float fable_normal_side_precomputed(vec3 normal, vec3 geom_cross, vec3 view) {
	vec3 face = dot(geom_cross, view) < 0.0 ? -geom_cross : geom_cross;
	return dot(normal, face) < 0.0 ? -1.0 : 1.0;
}

float fable_normal_side(vec3 normal, vec3 view_position, vec3 view) {
	return fable_normal_side_precomputed(normal, cross(dFdx(view_position), dFdy(view_position)), view);
}

/// NO ALBEDO HERE — GODOT APPLIES IT, to whatever `light()` returns.
///
/// The Forward+ fragment shader composites with an unconditional `diffuse_light *= albedo`
/// (scene_forward_clustered.glsl:3048), OUTSIDE the `#ifdef LIGHT_CODE_USED` branch, so a custom
/// `light()` gets it too — which is why Godot's own documented example multiplies by LIGHT_COLOR
/// and attenuation and stops. Passing ALBEDO in as well squares it a second time on top of the
/// guest's texture decode (`alb.rgb *= alb.rgb`), composing albedo^4 against the guest's albedo^2.
///
/// The `/ PI` IS correct and is a unit conversion: Godot defines LIGHT_COLOR as
/// `colour * energy * PI` (light_storage.cpp:761, non-physical mode) precisely so a
/// physically-based `light()` can divide it out. Dividing recovers `colour * energy` — the theme's
/// MainLightColour, and what the guest puts in `g_GlobalLightParamsPS`. The guest itself applies no
/// 1/PI anywhere: the constant appears in none of the 589 shipped shader blobs.
vec3 fable_direct(vec3 normal, vec3 light, float attenuation, vec3 light_colour) {
	FABLE_LITE_MP vec3 n = normal, l = light, c = light_colour;
	FABLE_LITE_MP float a = attenuation;
	return clamp(dot(n, l), 0.0, 1.0) * a * (c / PI);
}

/// The material's own specular highlight — the guest's `_sp1` and `_sp2` permutations.
///
/// PHONG, AND THE GUEST SPELLS IT OUT rather than using a half-vector:
///
///     r2.xyw = -N * (2 * dot(N, L)) + L      // = reflect(L, N)
///     r6.x   = saturate(dot(-V, r2.xwy))     // = saturate(dot(V, reflect(-L, N)))
///
/// with V pointing toward the eye, which is Godot's VIEW. `_sp1` fixes the exponent by squaring
/// twice (cos^4); `_sp2` raises it to a per-pixel power through log2/exp2. Only `_sp2` is modelled
/// here because it subsumes `_sp1` when the exponent lands on 4.
///
/// THE SPECULAR MAP IS NOT A MASK ON THE DIFFUSE — it is the term's own colour, and its ALPHA is
/// the exponent selector. The composition is two separate multiply-adds:
///
///     r6.xyz = specTex^2 * (specScalar * LightColour) + ambient
///     r2.xyz = albedo^2  * (diffScalar * LightColour) + r6.xyz
///
/// so a material with a black specular map takes no highlight however shiny its exponent says it
/// is, and that is why binding nothing here has to mean black rather than white.
///
/// LIGHT_COLOR IS DIVIDED BY PI for the same reason `fable_direct` does it: Godot hands `light()`
/// a colour already multiplied by PI, and the guest multiplies by the raw one.
float fable_specular_ambient_weight(bool directional, float specular_amount, vec3 world) {
	if (directional) {
		return 1.0;
	}
#if defined(FABLE_LITE_ONE_ROW_LIGHT) && defined(FABLE_LITE_NO_STATIC_SHADOW)
	return 1.0;
#else
	int slot = int(specular_amount * 0.5 + 0.5) - 2;
	if (slot >= 0 && slot < 1000) {
		float soft_r = texelFetch(fable_light_table, ivec2(slot, 2), 0).y;
		if (soft_r > 0.0) {
			vec3 light_pos = texelFetch(fable_light_table, ivec2(slot, 0), 0).xyz;
			vec3 diff = world - light_pos;
			float d2 = dot(diff, diff);
			return d2 / max(d2 + soft_r * soft_r, 1e-4);
		}
	}
	return 1.0;
#endif
}

vec3 fable_specular(
		vec3 normal,
		vec3 light,
		vec3 view,
		float attenuation,
		vec3 light_colour,
		vec3 specular_colour,
		float specular_power) {
	float cosine = clamp(dot(view, reflect(-light, normal)), 0.0, 1.0);
	if (cosine <= 0.0) {
		return vec3(0.0);
	}
	float c2 = cosine * cosine;
	FABLE_LITE_MP float lobe = abs(specular_power - 4.0) < 1e-3
		? (c2 * c2)
		: pow(cosine, max(specular_power, 1.0));
	FABLE_LITE_MP vec3 n = normal, l = light, c = light_colour, s = specular_colour;
	FABLE_LITE_MP float a = attenuation;
	FABLE_LITE_MP float gate = clamp(FABLE_SPEC_ANGLE_GATE * dot(n, l), 0.0, 1.0);
	FABLE_LITE_MP float spec_boost = 1.0;
	if (FABLE_UNIFIED > 0.5) {
		FABLE_LITE_MP float focus = clamp((max(specular_power, 1.0) + 2.0) * 0.065, 1.0, 5.0);
		FABLE_LITE_MP float ndotv = clamp(dot(n, view), 0.0, 1.0);
		FABLE_LITE_MP float omv = 1.0 - ndotv;
		FABLE_LITE_MP float omv2 = omv * omv;
		FABLE_LITE_MP float fresnel = 1.0 + (omv2 * omv2 * omv);
		spec_boost = focus * fresnel;
	}
	return lobe * gate * a * spec_boost * (c / PI) * s;
}

#if defined(FABLE_VERTEX_GROUND_AO) || defined(FABLE_NEAR_GROUND_AO)
#include "res://src/Engine/material/fable_ground_ao_lite.gdshaderinc"
#endif

#if defined(FABLE_LITE) || defined(FABLE_LITE_TRIM_VARYINGS) || defined(FABLE_LITE_FRAGMENT_WORLD) || defined(FABLE_LITE_PROP_FRAGMENT_WORLD) || defined(FABLE_LITE_TERRAIN_VIEW_FRAME) || defined(FABLE_LITE_MEDIUMP_VARYINGS)
#include "res://src/Engine/material/fable_varyings_lite.gdshaderinc"
#else
#if defined(FABLE_NEAR_GROUND_AO)
#define FABLE_GROUND_HEIGHT_VARYING
#endif
#if defined(FABLE_VERTEX_GROUND_AO)
#define FABLE_GROUND_AO_VARYING
#endif
#define FABLE_VARY_MP
#define FABLE_WORLD_VARYING
#define FABLE_TREE_FADE_VARYING
#define FABLE_TREE_FADE_QUAL
#define FABLE_LIGHTMAP_UV UV2
#define FABLE_TERRAIN_PAGE_RECT_VARYING
#define FABLE_TERRAIN_LOCAL_VARYING
#define FABLE_TERRAIN_NORMAL_VARYING
#define FABLE_TERRAIN_FRAGMENT_IN
#endif

