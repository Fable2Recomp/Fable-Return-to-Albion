// The ground's whole shader, included by terrain_splat.gdshader and by the mobile lite variants
// (terrain_splat.gdshader plus defines, built by Engine_ShaderVariant and chosen by
// Engine_TerrainSplatMaterial under `shader_variant = "lite"`). Each
// define REMOVES code at compile time:
//   FABLE_LITE               dead or exactly zero in EITHER lighting model: parallax; the surface
//                            weather and its specular; the debug views; the shader-cost diagnostic
//                            and the zero-work A/B switches (their default sides kept); the vista
//                            page branch.
//   FABLE_LITE_MODERN        (the modern model only) the lightmap fetch, darkening
//                            and tether, which `fable_unified` = 1 multiplies by zero (the ground is
//                            never amb3). Under the fable model they are the ground's ambient.
//   FABLE_LITE_NO_CLIFF      the cliff triplanar block, for a chunk whose every normal is inside
//                            the level's ground band (slope weight exactly 0 at every pixel).
//   FABLE_LITE_FLAT_TERRAIN  the layer normal maps, the cavity that rides them, and the bake's
//                            normal-map darkening (exactly 1 without them).
//   FABLE_TERRAIN_PAGE       the vista page only: no splat loop at all.
//   FABLE_SPEC_TERRAIN_ONE_SAMPLE  (a lite build specialised in code, `lite_terrain_single_fetch`)
//                            the second inlined layer fetch: the no-weight fallback becomes the
//                            splat loop's last pass, through the same code.
#ifdef FABLE_LITE_MODERN
#ifndef FABLE_LITE
#define FABLE_LITE
#endif
#endif
#ifdef FABLE_TERRAIN_PAGE
#ifndef FABLE_LITE_FLAT_TERRAIN
#define FABLE_LITE_FLAT_TERRAIN
#endif
#ifndef FABLE_LITE_NO_CLIFF
#define FABLE_LITE_NO_CLIFF
#endif
#endif
#ifdef FABLE_LITE_FLAT_TERRAIN
#ifndef FABLE_LITE
#define FABLE_LITE
#endif
#endif
#ifdef FABLE_LITE_NO_CLIFF
#ifndef FABLE_LITE
#define FABLE_LITE
#endif
#endif

#if defined(FABLE_LITE) || defined(FABLE_SPEC_NO_WEATHER)
#ifndef FABLE_NO_SPEC_PATH
#define FABLE_NO_SPEC_PATH
#endif
#endif

#include "res://src/Engine/material/fable_lighting.gdshaderinc"
#include "res://src/Engine/level/environment/fable_atmosphere.gdshaderinc"
#if !defined(FABLE_LITE) && !defined(FABLE_SPEC_NO_WEATHER)
#include "res://src/Engine/level/environment/dynamic/dynamic_surface_weather.gdshaderinc"
varying vec3 v_weather_normal;
varying float v_weather_specular;
varying float v_weather_power;
#endif
#ifndef FABLE_NO_MIRROR_CLIP
#include "res://src/Engine/level/water/fable_mirror_clip.gdshaderinc"
#endif

global uniform int fable_light_debug;
// fable_lighting.gdshaderinc owns the diagnostic global shared by lit materials.
global uniform bool fable_sparse_terrain_work;
global uniform bool fable_zero_cliff_work;
instance uniform int terrain_active_material_mask = -1;

uniform bool has_lightmap = false;

// THE BACKGROUND PATH (Engine_EhfPages): a vista's albedo is its pre-baked colour page at UV,
// squared as PS 7 does (`r4 = tex*tex`), in place of the splat. The page is an atlas of 16-texel
// chunk rectangles packed edge to edge (black filler between), so it carries no generated mips:
// they would average neighbouring rectangles into every chunk seam.
uniform bool page_mode = false;
uniform sampler2D page_albedo : filter_linear, repeat_disable, hint_default_black;

uniform sampler2DArray lod_array : FABLE_TERRAIN_LOD_FILTER, repeat_enable, hint_default_white;
uniform sampler2DArray lod_detail_array : FABLE_TERRAIN_LOD_FILTER, repeat_enable, hint_default_white;

// The per-layer normal maps, sampled with their colour partner's UV because that is what the
// guest does — `sub_82215BE0` passes the SAME scale float to the ground pair (material+0xB0 and
// +0xB4, samplers s0/s2, both scaled by UVGroundFactor at +0xBC) and a different one to the
// cliff pair (+0xC8/+0xCC, s13/s14, UVCliffFactor at +0xD4). There is no normal-only UV set.
uniform sampler2DArray lod_normal_array : hint_normal, filter_linear_mipmap_anisotropic, repeat_enable;
uniform sampler2DArray lod_detail_normal_array : hint_normal, filter_linear_mipmap_anisotropic, repeat_enable;
uniform bool has_normals = false;

// The ground's share of the ORM: per-layer cavity derived from the normal slices — base
// occlusion in R, the cliff projection's in G — sampled with the colour's own tiling. Linear
// data, no source_color. It darkens only the AMBIENT half below, like the props' ao does.
uniform sampler2DArray lod_ao_array : filter_linear_mipmap_anisotropic, repeat_enable, hint_default_white;
uniform bool has_ao = false;

// The ground's PARALLAX — the same offset-mapping the props run, from a height the same
// wrapped Poisson solved out of each layer's tiling normal, packed in lod_ao_array's B.
// Same formula, same default scale as standard_material, so a cobble prop and the cobbled
// ground displace identically.
uniform bool has_height = false;
uniform float parallax_scale : hint_range(0.0, 0.1) = 0.02;

uniform sampler2DArray material_weight : filter_linear, repeat_disable, hint_default_black;
// Which material planes are painted near each weight texel, 32 bits as RGBA8
// (Engine_TerrainSplatMaterial). Unbound it is white: every layer, the full loop.
uniform sampler2D material_mask : filter_nearest, repeat_disable, hint_default_white;

// THE BAKE TAKES TWO DECODES, AND BOTH ARE REAL. This looks like a mistake and is not.
//
// First the hardware. The .lmp loader creates every lightmap texture through `sub_82B8CEE0`
// with a3 == 1, and that arm walks the format table for `stated | 0x7E00` — the sRGB sibling
// of whatever format the blob's own header names — and the chosen D3DFORMAT goes straight to
// XGSetTextureHeader. So the sample arrives already sRGB-decoded, which is what `source_color`
// reproduces here.
//
// Then the shader, on top of it:
//
//     r2.xyw = log2(|lightmap.xyz|) * g_LightmapFactorAndSRGBGamma.www
//     r4.xyz = exp2(r2.xyw)
//
// THE EXPONENT IS 1.3, NOT 2.2, and getting that wrong is a visible exposure error rather than
// a rounding one. There is no binding-id setter for this constant, which is what made an
// earlier reading call it an unwritable 2.2 shader literal — but the CPU writes it DIRECTLY
// into the device constant shadow instead, bypassing the binding table entirely.
// `sub_821B16F8` loads `flt_8209950C` (0x3FA66666 = 1.3f), permutes it against the theme's
// lightmap colour and stores the result to the pixel constant at device+0x18D0..0x18DC —
// which is c21, and the shipped shaders name c21 `g_LightmapFactorAndSRGBGamma`.
//
// The 1.3 is therefore a contrast lift applied after a real sRGB decode, not a gamma standing
// in for one.
//
// AND IT APPLIES TO THE PROPS TOO — this comment used to say the props use 2.2 INSTEAD, and that
// is the one thing here that was wrong. The 2.2 is real and is a literal in the AMB1 vertex
// shader, but it does not replace this exponent, it precedes it: blob 0244 computes
// `oColor0 = pow(iColor0, 2.2)`, and the matching pixel shader (blob 0327) opens with
// `float4 r3 = iColor0` and then raises r3 by `g_LightmapFactorAndSRGBGamma.w` exactly as the
// line above does. A per-vertex bake is decoded by 2.2 * 1.3 = 2.86 in total, which is why the
// engine uploads a literal 2.86 to the vertex side for the path that collapses the two.
//
// The pixel shader has no way to know which vertex shader ran, so this exponent is unconditional
// and the DIFFERENCE between prop and terrain is only whether a 2.2 happened upstream. See
// fable_lighting.gdshaderinc, which now carries both halves.
// CLAMP, not repeat. The engine never calls D3DDevice_SetSamplerState_* at all — sampler state
// lives in deferred state-var records drained by `Render_ApplyDirtyStateVar` — and the
// once-per-frame default pass `sub_822C2C60` writes stage 3 (the lightmap's) as
// AddressU = AddressV = g_Address2DMode = 2 = D3DTADDRESS_CLAMP, Min/Mag/Mip = LINEAR.
// It matters at exactly one place, the outermost half-texel, where wrapping folds the far edge
// of the region onto the near one.
uniform sampler2D lightmap : source_color, filter_linear, repeat_disable, hint_default_white;

const float FABLE_LIGHTMAP_GAMMA = 1.3;

// The remaster's bake weight, SHARED WITH EVERY AUTHORED PROP BAKE through the global — one
// weight, one rule, so the bridge, the rocks and the ground it meets scale together. The
// terrain lightmap is a full lighting solution (the sun pre-painted at a theme factor of five
// to seven in daylight); weighting it hands the ground's daylight to the real-time sun and
// its shadows. The flat GlobalAmbient floor is never scaled. `baked_light_weight` in the
// launcher; 1.0 is the shipped balance exactly. Declared in fable_lighting.gdshaderinc.

uniform vec4 chunk_origin_extent;

uniform vec4 chunk_grid_size;

uniform vec4 splat_params;

uniform vec4 mesh_xform;

uniform vec4 weight_size;

// g_CliffBlendOffsetAndScale (offset, scale): ground weight = saturate(|n.up| x scale + offset).
// The default is the band this shader used before the level's own pair was read.
uniform vec2 cliff_blend = vec2(-8.0, 10.0);
uniform vec4 material_params[32];

#ifdef FABLE_TERRAIN_LOCAL_VARYING
varying vec3 v_local;
#endif
#ifdef FABLE_TERRAIN_NORMAL_VARYING
varying FABLE_VARY_MP vec3 v_local_normal;
#endif
#ifdef FABLE_TERRAIN_PAGE_RECT_VARYING
varying flat vec4 v_page_rect;
#endif
varying float v_combined_ao;
#ifdef FABLE_VERTEX_TERRAIN_AO
varying FABLE_VARY_MP float v_terrain_contact_ao;
#endif
#ifdef FABLE_LITE_TERRAIN_VERTEX_FOG
varying FABLE_VARY_MP vec3 v_fog_t;
varying FABLE_VARY_MP vec3 v_fog_c;
#endif

void vertex() {
#ifdef FABLE_TERRAIN_LOCAL_VARYING
	v_local = VERTEX;
#endif
#ifdef FABLE_TERRAIN_PAGE_RECT_VARYING
	v_page_rect = CUSTOM0;
#endif
#ifdef FABLE_TERRAIN_NORMAL_VARYING
	v_local_normal = NORMAL;
#endif
	vec3 world_at = (MODEL_MATRIX * vec4(VERTEX, 1.0)).xyz;
#ifdef FABLE_WORLD_VARYING
#ifdef FABLE_LITE
	fable_world = world_at;
#else
	fable_world = (MODEL_MATRIX * vec4(VERTEX, 1.0)).xyz;
#endif
#endif
#ifdef FABLE_VERTEX_TERRAIN_AO
	v_terrain_contact_ao = fable_sample_terrain_ao(world_at);
#endif
#ifdef FABLE_LITE_TERRAIN_VERTEX_FOG
	vec3 fog_t = vec3(1.0);
	vec3 fog_c = vec3(0.0);
	fable_atmosphere_terms((VIEW_MATRIX * vec4(world_at, 1.0)).xyz, INV_VIEW_MATRIX, fog_t, fog_c);
	v_fog_t = fog_t;
	v_fog_c = fog_c;
#endif
#if !defined(FABLE_LITE) && !defined(FABLE_SPEC_NO_WEATHER)
	v_weather_normal = normalize(MODEL_NORMAL_MATRIX * NORMAL);
#endif
#ifndef FABLE_NO_MIRROR_CLIP
	POSITION = fable_mirror_clip_position(world_at, MODELVIEW_MATRIX * vec4(VERTEX, 1.0), PROJECTION_MATRIX, CAMERA_POSITION_WORLD);
#endif
}

/// The two vertical projections a cliff layer is sampled through, and their weights.
///
/// THE CLIFF IS TRIPLANAR AND THE GROUND IS NOT. The guest projects its ground layer straight
/// down — horizontal world position times UVGroundFactor — and its cliff layer through two
/// VERTICAL planes times UVCliffFactor, blended by how much the surface faces each of the two
/// horizontal axes: `|n.x|` and `|n.y|` in the guest's Z-up axes, normalised by their sum plus
/// a small epsilon. Sampling a cliff with the ground's downward projection is what smears a
/// texture into vertical streaks on anything steep, which is the whole reason the second
/// projection exists.
///
/// `v_local` is already world space here — `mesh_xform` is (1, 1, 0, 0) — so the height axis is
/// simply `v_local.y`, and the guest's two horizontal axes are our x and z.
void cliff_projection(
		vec3 local, vec3 n, float scale, out vec2 uv_x, out vec2 uv_z, out vec2 w) {
	// V RUNS DOWN THE FACE, as the title's (0176: TC0 = (Y, -height), TC1 = (X, -height)).
	uv_x = vec2(local.z, -local.y) * scale;
	uv_z = vec2(local.x, -local.y) * scale;

	float wx = abs(n.x);
	float wz = abs(n.z);
	w = vec2(wx, wz) / (wx + wz + 0.0001);
}

/// The ground's UV: (X, -Y) x scale, the title's (0176 1401: v = groundF x -Y). The mesh frame
/// matches (B along -Y; Engine_LevelScene's tangent w).
vec2 ground_uv(vec2 world_xy, float scale) {
	return vec2(world_xy.x, -world_xy.y) * scale;
}

/// One layer's colour, tangent-space normal and cavity, through ONE parallax/cavity fetch and ONE
/// cliff projection. `cliff_live` is false only where the layer's cliff weight is exactly zero
/// across the whole pixel quad, and there `mix(x, cliff, 0)` is x — so skipping the six cliff
/// fetches leaves every output bit for bit as it was, and the lanes that do fetch are the same
/// ones, with the same derivatives.
void sample_layer(int slice, vec2 world_xy, vec3 local, vec3 n, float slope_w, vec2 par_dir,
		bool cliff_live, bool sample_detail, float detail_fade, vec3 local_dx, vec3 local_dy,
		out vec3 colour, out vec3 normal, out float cavity) {
	int max_slice = max(int(chunk_grid_size.z) - 1, 0);
	int s = min(max(slice, 0), max_slice);
	float fs = float(s);
	vec4 mp = material_params[s];

	// PER MATERIAL, not one global scale for the whole landscape. mp.x is the layer's
	// UVGroundFactor and mp.y its UVCliffFactor — two different authored numbers that the guest
	// hands to two different sampler pairs. Each normal map rides its colour partner's UV and
	// projection — the guest passes the same scale float to s0/s2 and the same one to s13/s14.
	float base_scale = mp.x > 0.0 ? mp.x : splat_params.y;
	float cliff_scale = mp.y > 0.0 ? mp.y : base_scale;

	// mp.w is NOT part of the cliff weight. It is the layer's UVCliffMacroMapFactor — a UV scale
	// for a macro map the guest samples elsewhere.
	float cliff_w = slope_w * clamp(mp.z, 0.0, 1.0);
#ifdef FABLE_LITE
	bool live = cliff_live && mp.z > 0.0 && cliff_w > 1e-4;
#else
	bool live = (!fable_zero_cliff_work || (cliff_live && mp.z > 0.0)) && (cliff_w > 1e-4);
#endif
#if defined(FABLE_LITE_NO_CLIFF) || defined(FABLE_SPEC_NO_CLIFF)
	bool skip_ground = false;
#else
	bool skip_ground = live && (cliff_w >= 0.9999);
#endif

	// The cavity's R and the height's B share the undisplaced ground coordinate: one fetch.
	// has_height implies has_ao (Engine_TerrainSplatMaterial binds them together).
	//
	// D3D12 / Intel Arc DXIL warning: `sample_layer` runs inside the per-pixel divergent splat
	// loop below. Every texture fetch here MUST use explicit `textureGrad` with derivatives
	// computed before any per-pixel branch or `discard;`, NEVER implicit `texture()`.
	vec2 buv = ground_uv(world_xy, base_scale);
	vec2 buv_dx = vec2(local_dx.x * mesh_xform.x, -local_dx.z * mesh_xform.y) * base_scale;
	vec2 buv_dy = vec2(local_dy.x * mesh_xform.x, -local_dy.z * mesh_xform.y) * base_scale;
	bool need_ao_tex = (FABLE_AO_STRENGTH > 0.001) || (FABLE_UNIFIED <= 0.5);
#ifndef FABLE_LITE
	bool need_height_tex = dot(par_dir, par_dir) > 0.0;
#else
	bool need_height_tex = false;
#endif
#ifdef FABLE_LITE_FLAT_TERRAIN
	vec4 aoh = vec4(1.0, 1.0, 0.5, 1.0);
#else
	vec4 aoh = (sample_detail && !skip_ground && has_ao && (need_ao_tex || need_height_tex))
		? textureGrad(lod_ao_array, vec3(buv, fs), buv_dx, buv_dy)
		: vec4(1.0, 1.0, 0.5, 1.0);
#endif

	// One-tap offset mapping in this layer's own UV space, exactly the props' line. The cliff
	// projections stay unoffset — a near-vertical face under the ground's tangent frame would
	// smear, not displace. The normal uses the same displaced coordinate as the colour.
#ifndef FABLE_LITE
	if (!skip_ground && dot(par_dir, par_dir) > 0.0) {
		buv += par_dir * (aoh.b - 0.5);
	}
#endif

	// Gamma 2.0 by squaring, PER SAMPLE — the position matters. The guest squares each fetch
	// the instant it lands, `r11.xyz = r11.zxy * r11.zxy` straight after the tfetch, and it
	// draws one pass per material blending into the framebuffer. So what accumulates is a
	// weighted sum of SQUARED colours. Squaring the blended result instead computes
	// (sum w*c)^2 where the guest computes sum w*c^2, and those differ wherever two layers
	// overlap — which is every transition in the region.
	vec3 base = vec3(0.0);
	if (!skip_ground) {
		base = textureGrad(lod_array, vec3(buv, fs), buv_dx, buv_dy).rgb;
		base *= base;
	}
	colour = base;

	// Z IS RECONSTRUCTED rather than read. The guest's landscape normals are two-channel — it
	// decodes `n.xy = sample.xy * 2 - 1` and then `n.z = sqrt(1 - x*x - y*y)` — and reconstructing
	// gives the same answer for a three-channel map.
	normal = vec3(0.0, 0.0, 1.0);
#ifndef FABLE_LITE_FLAT_TERRAIN
	if (sample_detail && !skip_ground && has_normals) {
		vec2 gxy = (textureGrad(lod_normal_array, vec3(buv, fs), buv_dx, buv_dy).xy * 2.0 - 1.0) * detail_fade;
		normal = vec3(gxy, sqrt(max(1.0 - dot(gxy, gxy), 0.0)));
	}
#endif
	cavity = (sample_detail && has_ao) ? mix(1.0, aoh.r, detail_fade) : 1.0;

#if !defined(FABLE_LITE_NO_CLIFF) && !defined(FABLE_SPEC_NO_CLIFF)
	if (live) {
		vec2 uv_x;
		vec2 uv_z;
		vec2 pw;
		cliff_projection(local, n, cliff_scale, uv_x, uv_z, pw);

#ifdef FABLE_LITE_TERRAIN_CLIFF_SHARP
#ifndef FABLE_LITE_TERRAIN_CLIFF_SHARP_VALUE
#define FABLE_LITE_TERRAIN_CLIFF_SHARP_VALUE 0.35
#endif
		pw = clamp((pw - FABLE_LITE_TERRAIN_CLIFF_SHARP_VALUE) / (1.0 - (2.0 * FABLE_LITE_TERRAIN_CLIFF_SHARP_VALUE)), 0.0, 1.0);
		vec3 cliff = vec3(0.0);
		if (pw.x > 0.0) {
			cliff += textureGrad(lod_detail_array, vec3(uv_x, fs), local_dx.zy * cliff_scale, local_dy.zy * cliff_scale).rgb * pw.x;
		}
		if (pw.y > 0.0) {
			cliff += textureGrad(lod_detail_array, vec3(uv_z, fs), local_dx.xy * cliff_scale, local_dy.xy * cliff_scale).rgb * pw.y;
		}
#else
		vec3 cliff =
			textureGrad(lod_detail_array, vec3(uv_x, fs), local_dx.zy * cliff_scale, local_dy.zy * cliff_scale).rgb * pw.x +
			textureGrad(lod_detail_array, vec3(uv_z, fs), local_dx.xy * cliff_scale, local_dy.xy * cliff_scale).rgb * pw.y;
#endif
		cliff *= cliff;
		colour = mix(base, cliff, cliff_w);

#ifndef FABLE_LITE_FLAT_TERRAIN
		if (sample_detail && has_normals) {
			// EACH CLIFF PLANE DECODED ON ITS OWN, then turned into the ground's frame by its own
			// swizzle (blob 0197 1337-1417): the plane facing X (a, on (Y, -h)) and the plane
			// facing Y (b, on (X, -h)) give
			//     x = -wA a.x - sign(n.y) wB b.y,   y = -wA a.y + wB b.x,   z = wA a.z + wB b.z
			// and only the mix with the ground is normalised.
			vec2 axy = (textureGrad(lod_detail_normal_array, vec3(uv_x, fs), local_dx.zy * cliff_scale, local_dy.zy * cliff_scale).xy * 2.0 - 1.0) * detail_fade;
			vec2 bxy = (textureGrad(lod_detail_normal_array, vec3(uv_z, fs), local_dx.xy * cliff_scale, local_dy.xy * cliff_scale).xy * 2.0 - 1.0) * detail_fade;
			vec3 a = vec3(axy, sqrt(max(1.0 - dot(axy, axy), 0.0)));
			vec3 b = vec3(bxy, sqrt(max(1.0 - dot(bxy, bxy), 0.0)));
			float facing = n.z >= 0.0 ? 1.0 : -1.0;
			vec3 cliff_n = vec3(
				-(pw.x * a.x) - (facing * pw.y * b.y),
				-(pw.x * a.y) + (pw.y * b.x),
				(pw.x * a.z) + (pw.y * b.z));
			normal = mix(normal, cliff_n, cliff_w);
		}

		if (sample_detail && has_ao && need_ao_tex) {
			// The cavity's G channel rides the cliff's two planes.
			float cliff_ao = mix(
				1.0,
				textureGrad(lod_ao_array, vec3(uv_x, fs), local_dx.zy * cliff_scale, local_dy.zy * cliff_scale).g * pw.x +
				textureGrad(lod_ao_array, vec3(uv_z, fs), local_dx.xy * cliff_scale, local_dy.xy * cliff_scale).g * pw.y,
				detail_fade);
			cavity = mix(cavity, cliff_ao, cliff_w);
		}
#endif
	}
#endif
}

void fragment() {
	FABLE_TERRAIN_FRAGMENT_IN
    // D3D12 / Intel Arc DXIL warning: precompute ALL screen-space derivatives unconditionally in
    // uniform control flow at the top of `fragment()` BEFORE any conditional/diagnostic/per-layer
    // branches or `discard;`. Never execute `dFdx*`/`dFdy*` inside a diagnostic `if` block.
    vec3 local_dx = dFdx(v_local);
    vec3 local_dy = dFdy(v_local);
    vec2 page_dx = dFdx(UV);
    vec2 page_dy = dFdy(UV);
    vec3 geom_cross = cross(dFdx(VERTEX), dFdy(VERTEX));
    vec3 geom_normal = normalize(v_local_normal);
#if defined(FABLE_LITE_NO_CLIFF) || defined(FABLE_SPEC_NO_CLIFF)
    // The chunk was proven flat at build (Engine_TerrainSplatMaterial.ForChunk): every vertex
    // normal, so every interpolated one, is inside the ground band and this is exactly zero.
    float slope_w = 0.0;
    bool quad_cliff = false;
#else
    float slope_w = 1.0 - clamp(abs(geom_normal.y) * cliff_blend.y + cliff_blend.x, 0.0, 1.0);

    // Whether ANY lane of this pixel quad has a slope: slope_w is never negative, so
    // x + |dx| > 0 exactly when x or its horizontal neighbour is, and the same again vertically
    // covers all four. One answer per quad keeps the cliff fetches' derivatives what they were.
    float quad_x = slope_w + abs(dFdxFine(slope_w));
    bool quad_cliff = (quad_x + abs(dFdyFine(quad_x))) > 0.0;
#endif
    // Keep the diagnostic neutral by default; derivatives precede per-layer branches.
#ifndef FABLE_LITE
    if ((fable_shader_cost_diagnostic & 1) == 0) {
#endif
	// TWO-SIDED, LIKE THE PROPS — AND THIS LINE IS WHY THE GROUND TOOK NO LIGHT. The level
	// root carries Scale(-1, 1, 1), which flips the winding of everything under it, so the
	// terrain's TOP rasterises as a BACK face and Godot hands fragment NORMAL through
	// un-flipped — pointing into the ground. Every NdotL in light() — the sun's AND every
	// lamp's — clamped to zero, while the shadow term (no NdotL) stayed perfect, which is
	// exactly the year of "shadows received but never seen". standard_material has carried
	// this pair since the beginning; the splat never did.
	float side = fable_normal_side_precomputed(NORMAL, geom_cross, VIEW);
	NORMAL *= side;
#if !defined(FABLE_LITE_FLAT_TERRAIN) && !defined(FABLE_LITE_TERRAIN_NM_ANALYTIC)
	BINORMAL *= side;
#endif

	vec2 mesh_xy = vec2(v_local.x, v_local.z);
	vec2 world_xy = (mesh_xy * mesh_xform.xy) + mesh_xform.zw;

	vec2 origin = chunk_origin_extent.xy;
	vec2 extent = max(chunk_origin_extent.zw, vec2(1e-4));
	float cw = chunk_grid_size.x;
	float ch = chunk_grid_size.y;

	vec2 chunk_co = (world_xy - origin) / extent;
	vec2 chunk_clamped = clamp(chunk_co, vec2(0.0), vec2(cw - 0.001, ch - 0.001));

	// The view direction in the mesh's tangent frame, once per fragment — the analytic frame
	// ToArrayMesh emits (T = local +X, B = local -Z via w = +1) maps tangent xy straight onto
	// the ground UV's axes, so this IS the props' offset-mapping line on the ground's UVs.
	float view_dist_sq = dot(VERTEX, VERTEX);
	bool sample_detail = view_dist_sq < 2025.0;
	float detail_fade = sample_detail ? clamp((45.0 - sqrt(view_dist_sq)) * 0.1, 0.0, 1.0) : 0.0;
	vec2 par_dir = vec2(0.0);
#ifndef FABLE_LITE
	if (has_height && parallax_scale > 0.0) {
		if (view_dist_sq < 324.0) {
			float par_fade = clamp((18.0 - sqrt(view_dist_sq)) * (1.0 / 6.0), 0.0, 1.0);
			vec3 tangent_view = normalize(vec3(
				dot(VIEW, TANGENT), dot(VIEW, BINORMAL), dot(VIEW, NORMAL)));
			par_dir = tangent_view.xy * (parallax_scale * par_fade) / max(tangent_view.z, 0.4);
		}
	}
#endif

	vec3 final = vec3(0.0);
	vec3 mapped_normal = vec3(0.0);
	float ao = 0.0;
	float weight_sum = 0.0;

#ifdef FABLE_TERRAIN_PAGE
	// THE VISTA PAGE ALONE: what the page branch below does, with no splat loop compiled.
	{
		vec2 half_texel = 0.5 / vec2(textureSize(page_albedo, 0));
		vec2 page_uv = clamp(UV, v_page_rect.xy + half_texel, max(v_page_rect.zw - half_texel, v_page_rect.xy + half_texel));
		vec3 page = textureGrad(page_albedo, page_uv, page_dx, page_dy).rgb;
		final = page * page;
		mapped_normal = vec3(0.0, 0.0, 1.0);
		ao = 1.0;
	}
#else
#if !defined(FABLE_LITE) && !defined(FABLE_SPEC_NOT_PAGE)
	if (page_mode) {
		vec2 half_texel = 0.5 / vec2(textureSize(page_albedo, 0));
		vec2 page_uv = clamp(UV, v_page_rect.xy + half_texel, max(v_page_rect.zw - half_texel, v_page_rect.xy + half_texel));
		vec3 page = textureGrad(page_albedo, page_uv, page_dx, page_dy).rgb;
		final = page * page;
		mapped_normal = vec3(0.0, 0.0, 1.0);
		ao = 1.0;
	} else {
#endif
	vec2 inv_weight_size = weight_size.zw;
	vec2 weight_uv = ((chunk_clamped * 32.0) + 0.5) * inv_weight_size;
	vec2 edge_uv = 0.5 * inv_weight_size;
	weight_uv = clamp(weight_uv, edge_uv, vec2(1.0) - edge_uv);

	ivec2 mask_texel = clamp(
		ivec2(round(weight_uv * weight_size.xy - 0.5)), ivec2(0), textureSize(material_mask, 0) - 1);
	uvec4 mask_bytes = uvec4(round(texelFetch(material_mask, mask_texel, 0) * 255.0));
	uint layer_mask = mask_bytes.r | (mask_bytes.g << 8u) | (mask_bytes.b << 16u) | (mask_bytes.a << 24u);

#ifndef FABLE_LITE_TERRAIN_MIN_WEIGHT_VALUE
#define FABLE_LITE_TERRAIN_MIN_WEIGHT_VALUE 0.08
#endif
#ifndef FABLE_LITE_TERRAIN_MAX_LAYERS_VALUE
#define FABLE_LITE_TERRAIN_MAX_LAYERS_VALUE 3
#endif

	// Unified findLSB splat loop across all tiers: visits only active, painted layers via a single `sample_layer`.
	int tl_count = clamp(int(chunk_grid_size.z), 0, 32);
#ifdef FABLE_LITE
	uint tl_active = layer_mask & uint(terrain_active_material_mask);
#else
	uint tl_active = fable_sparse_terrain_work ? (layer_mask & uint(terrain_active_material_mask)) : 0xFFFFFFFFu;
#endif
	uint tl_bits = tl_active & (tl_count >= 32 ? 0xFFFFFFFFu : ((1u << uint(tl_count)) - 1u));
	float tl_total = 0.0;
	bool tl_dropped = false;

#ifdef FABLE_LITE_TERRAIN_MAX_LAYERS
	// Scalar top-K insertion registers (1 <= K <= 4) avoid OpVectorExtractDynamic on DXIL.
	float w0 = 0.0, g0 = 0.0; int i0 = -1;
	float w1 = 0.0, g1 = 0.0; int i1 = -1;
	float w2 = 0.0, g2 = 0.0; int i2 = -1;
	float w3 = 0.0, g3 = 0.0; int i3 = -1;
	int tl_weighed = 0;
	for (int pass = 0; pass < 32; pass++) {
		if (tl_bits == 0u) {
			break;
		}
		int mat = int(findLSB(tl_bits));
		tl_bits &= tl_bits - 1u;
		vec2 ws = textureLod(material_weight, vec3(weight_uv, float(mat)), 0.0).rg;
		if (ws.r <= 0.001) {
			continue;
		}
		tl_total += ws.r;
		tl_weighed++;
		float cw = ws.r;
		float cg = ws.g;
		int ci = mat;
		if (cw > w0) { float sw = w0; float sg = g0; int si = i0; w0 = cw; g0 = cg; i0 = ci; cw = sw; cg = sg; ci = si; }
#if FABLE_LITE_TERRAIN_MAX_LAYERS_VALUE >= 2
		if (cw > w1) { float sw = w1; float sg = g1; int si = i1; w1 = cw; g1 = cg; i1 = ci; cw = sw; cg = sg; ci = si; }
#endif
#if FABLE_LITE_TERRAIN_MAX_LAYERS_VALUE >= 3
		if (cw > w2) { float sw = w2; float sg = g2; int si = i2; w2 = cw; g2 = cg; i2 = ci; cw = sw; cg = sg; ci = si; }
#endif
#if FABLE_LITE_TERRAIN_MAX_LAYERS_VALUE >= 4
		if (cw > w3) { w3 = cw; g3 = cg; i3 = ci; }
#endif
		if (tl_total >= 0.999) {
			break;
		}
	}
	if (i0 < 0) {
		w0 = 1.0; g0 = 1.0; i0 = 0;
	}
	int tl_sampled = 0;
	for (int k = 0; k < FABLE_LITE_TERRAIN_MAX_LAYERS_VALUE; k++) {
		float sw = k == 0 ? w0 : (k == 1 ? w1 : (k == 2 ? w2 : w3));
		float sg = k == 0 ? g0 : (k == 1 ? g1 : (k == 2 ? g2 : g3));
		int si = k == 0 ? i0 : (k == 1 ? i1 : (k == 2 ? i2 : i3));
		if (si < 0) {
			break;
		}
#ifdef FABLE_LITE_TERRAIN_MIN_WEIGHT
		if (k > 0 && sw < FABLE_LITE_TERRAIN_MIN_WEIGHT_VALUE) {
			break;
		}
#endif
		vec3 layer_colour;
		vec3 layer_normal;
		float layer_cavity;
		sample_layer(si, world_xy, v_local, geom_normal, slope_w * sg, par_dir, quad_cliff,
			sample_detail, detail_fade, local_dx, local_dy,
			layer_colour, layer_normal, layer_cavity);
		final += layer_colour * sw;
#ifndef FABLE_LITE_FLAT_TERRAIN
		if (has_normals) {
			mapped_normal += layer_normal * sw;
		}
		if (has_ao) {
			ao += layer_cavity * sw;
		}
#endif
		weight_sum += sw;
		tl_sampled++;
	}
	tl_dropped = tl_sampled < tl_weighed;
#else
#ifdef FABLE_LITE_TERRAIN_MIN_WEIGHT
	float tl_low_w = 0.0;
	float tl_low_g = 1.0;
	int tl_low_i = 0;
#endif
	// D3D12 / Intel Arc DXIL warning: every layer fetch inside this per-pixel divergent loop
	// (including `material_weight`) MUST use explicit `textureGrad` / `textureLod`.
	for (int pass = 0; pass <= 32; pass++) {
		bool last = tl_bits == 0u;
		int slice = 0;
		float w = 1.0;
		float layer_slope = slope_w;
		if (last) {
			if (weight_sum > 0.001) {
				break;
			}
#ifdef FABLE_LITE_TERRAIN_MIN_WEIGHT
			if (tl_low_w > 0.0) {
				slice = tl_low_i;
				w = tl_low_w;
				layer_slope = slope_w * tl_low_g;
			}
#endif
			final = vec3(0.0);
			mapped_normal = vec3(0.0);
			ao = 0.0;
			weight_sum = 0.0;
		} else {
			int mat = int(findLSB(tl_bits));
			tl_bits &= tl_bits - 1u;
			vec2 ws = textureLod(material_weight, vec3(weight_uv, float(mat)), 0.0).rg;
			w = ws.r;
			if (w <= 0.001) {
				continue;
			}
#ifdef FABLE_LITE_TERRAIN_MIN_WEIGHT
			tl_total += w;
			if (w < FABLE_LITE_TERRAIN_MIN_WEIGHT_VALUE) {
				tl_dropped = true;
				if (w > tl_low_w) {
					tl_low_w = w;
					tl_low_g = ws.g;
					tl_low_i = mat;
				}
				continue;
			}
#endif
			slice = mat;
			layer_slope = slope_w * ws.g;
		}

		vec3 layer_colour;
		vec3 layer_normal;
		float layer_cavity;
		sample_layer(slice, world_xy, v_local, geom_normal, layer_slope, par_dir, quad_cliff,
			sample_detail, detail_fade, local_dx, local_dy,
			layer_colour, layer_normal, layer_cavity);
		final += layer_colour * w;
#ifndef FABLE_LITE_FLAT_TERRAIN
		if (has_normals) {
			mapped_normal += layer_normal * w;
		}
		if (has_ao) {
			ao += layer_cavity * w;
		}
#endif
		weight_sum += w;
		if (last) {
			break;
		}
	}
#endif

	if (tl_dropped && weight_sum > 0.001) {
		float restore = tl_total / weight_sum;
		final *= restore;
		mapped_normal *= restore;
		ao *= restore;
		weight_sum = tl_total;
	}

	mapped_normal /= weight_sum;
	ao /= weight_sum;
#if !defined(FABLE_LITE) && !defined(FABLE_SPEC_NOT_PAGE)
	}
#endif
#endif

#ifdef FABLE_LITE_FLAT_TERRAIN
	ao = 1.0;
	mapped_normal = vec3(0.0, 0.0, 1.0);
#else
	if (!has_ao) {
		ao = 1.0;
	}

	mapped_normal = has_normals ? normalize(mapped_normal) : vec3(0.0, 0.0, 1.0);
#endif

	// `final` is already squared — `sample_layer` does it per fetch, where the guest does.
	//
	// That decode is what the ground was missing, and it is why the theme's LightmapFactor
	// could not be applied before: an unsquared albedo is roughly the square root of the
	// guest's, about twice as bright through the midtones, so a factor authored against the
	// darker operand drove the whole surface to white. The ground reading visibly hotter than
	// the props standing on it was the same defect seen from the other end.
	ROUGHNESS = 1.0;
	METALLIC = 0.0;
	SPECULAR = 0.0;
#if !defined(FABLE_LITE) && !defined(FABLE_SPEC_NO_WEATHER)
	v_weather_specular = 0.0;
	v_weather_power = 70.0;
	vec3 weather_weights = vec3(0.0);
	if (dynamic_surface_weather.w * surface_weather_response > 0.001) {
		weather_weights = surface_weights(fable_world, normalize(v_weather_normal));
		surface_material(weather_weights, fable_world, final, ROUGHNESS, METALLIC);
		v_weather_specular = weather_weights.x * (1.0 - weather_weights.y);
		v_weather_power = mix(70.0, 350.0, weather_weights.z);
		SPECULAR = v_weather_specular * 0.5;
	}
#endif
	ALBEDO = final;

	// Godot builds the heightfield's tangent frame; the guest builds its own in the vertex
	// shader from a region-wide normal texture. Handing it the blended tangent-space normal is
	// what makes the direct light respond to the layers' bumps at all — the darkening term
	// below only affects the AMBIENT half.
#ifndef FABLE_LITE_FLAT_TERRAIN
#ifdef FABLE_LITE_TERRAIN_NM_ANALYTIC
	vec3 nm_x = mat3(VIEW_MATRIX) * MODEL_MATRIX[0].xyz;
	vec3 nm_t = nm_x - (NORMAL * dot(NORMAL, nm_x));
	nm_t *= inversesqrt(max(dot(nm_t, nm_t), 1e-30));
	vec3 nm_b = cross(NORMAL, nm_t);
	nm_b *= dot(nm_b, mat3(VIEW_MATRIX) * MODEL_MATRIX[2].xyz) > 0.0 ? -side : side;
#endif
	if (has_normals) {
#ifdef FABLE_LITE_TERRAIN_NM_ANALYTIC
		NORMAL = normalize((nm_t * mapped_normal.x) + (nm_b * mapped_normal.y) + (NORMAL * mapped_normal.z));
#else
		NORMAL_MAP = mapped_normal * 0.5 + 0.5;
#endif
	}
#endif
#if !defined(FABLE_LITE) && !defined(FABLE_SPEC_NO_WEATHER)
	if (max(weather_weights.y, weather_weights.z) > 0.001) {
		vec2 ripple = surface_ripple(fable_world) * weather_weights.z;
#if !defined(FABLE_LITE_TERRAIN_NM_ANALYTIC) || defined(FABLE_LITE_FLAT_TERRAIN)
		NORMAL_MAP = mix(mapped_normal * 0.5 + 0.5, vec3(0.5 + ripple.x, 0.5 + ripple.y, 1.0),
			max(weather_weights.z, weather_weights.y * 0.8));
#else
		vec3 base_nm = has_normals ? mapped_normal : vec3(0.0, 0.0, 1.0);
		vec3 geom_n = NORMAL;
		vec3 wnm = mix(base_nm, vec3(ripple.x * 2.0, ripple.y * 2.0, 1.0),
			max(weather_weights.z, weather_weights.y * 0.8));
		if (has_normals) {
			NORMAL = normalize((nm_t * wnm.x) + (nm_b * wnm.y) + (geom_n * wnm.z));
		} else {
			NORMAL = normalize((nm_t * wnm.x) + (nm_b * wnm.y) + (geom_n * wnm.z));
		}
#endif
	}
#endif

	// THE TERRAIN HAS A LIGHTMAP, and the shipped shader is what says so:
	// PSHADER_LANDSCAPEMATERIAL_..._AMB1 binds `g_TextureLightmapSampler` and samples it with
	// its own UV set. There is no type-6 override of the lightmap-fetch virtual to find on the
	// CPU side — the binding is data-driven through the shared material path.
	//
	// The guest's composition, from the same shader:
	//
	//     darken  = lerp(AmbientNormalMapDarkeningColour, 1, saturate(dot(Nbent, Nmapped))^2)
	//     ambient = pow(lightmap, gamma) * LightmapFactor * darken + GlobalAmbient
	//
	// TWO THINGS ABOUT THAT DOT ARE EASY TO GET WRONG.
	// It is SQUARED — `r0.xy = r0.xy * r0.zy` feeds the lerp, not the raw cosine, and
	// two independent shader blobs (0189 and the CLF1 variant 0205) agree. And the first
	// operand is NOT the geometric normal: the vertex shader builds a BENT normal,
	//
	//     t     = 0.5 * (dot(N, g_AmbientLightReferenceDirection) + 1)
	//     Nbent = normalize(lerp(N, g_AmbientLightReferenceDirection, t))
	//
	// and passes it down as its own interpolator. So the term does not vanish on flat ground
	// the way a geometric-vs-mapped dot would.
	//
	// TWO DIVERGENCES REMAIN, and they are in the first operand rather than the shape. The
	// guest's bent normal leans toward `g_AmbientLightReferenceDirection`, a constant whose
	// source we have not established, so the geometric normal stands in for it — which makes
	// the dot measure how far the normal map departs from the surface, the term's evident
	// intent, but not the guest's exact cosine. And the guest builds its tangent frame in the
	// vertex shader from a region-wide normal texture it fetches at s17, Gram-Schmidt'd against
	// the interpolated normal; ours is Godot's heightfield frame. Both make this darker or
	// lighter by degrees, neither changes what it is.
	//
	// With no normal maps loaded the term is exactly 1: `mapped_normal` is (0,0,1), the dot is
	// 1, and the lerp returns the second operand.
	//
	// THE UV IS A PLANAR WORLD PROJECTION, AND IT IS THE HEIGHTFIELD'S OWN. The landscape
	// vertex shader states it in two lines, with no offset of its own anywhere:
	//
	//     oTexCoord3.xy = g_LandscapeLightmapUVFactor.xy * worldXY
	//
	// where worldXY is the same landscape-relative position the heightfield fetch uses,
	// `worldXY * g_TexCoordScale.xy`. Two different constants, and they turn out to be the
	// same number:
	//
	//     g_TexCoordScale.xy            = 1 / ((sampleCount - 1) * metresPerTexel)   [VS binding 393]
	//     g_LandscapeLightmapUVFactor   = 1 / (lightmapTexelDim   * metresPerTexel)  [sub_82A8EA50]
	//
	// The second is built into landscape+0x100 beside the texture lookup and uploaded by
	// `sub_822AA878`, which binds the bake at sampler 3 and writes that float4 to the device
	// constant shadow at +0x860 — the same register the no-lightmap path explicitly zeroes.
	//
	// They agree because a bake's texel grid is exactly the heightfield's CELL grid. Checked
	// against the shipped .lmp rather than assumed — its records carry the sample counts beside
	// the blob, and both of this level's heightfields are exact:
	//
	//     landscape  samples 577x577 -> bake 576x576     (577-1, 577-1)
	//     sea vista  samples  33x65  -> bake  32x64      ( 33-1,  65-1)
	//
	// So the bake spans the heightfield's extent one texel per cell, and the normalised
	// heightfield coordinate below IS that projection. Nothing per-patch is involved: the
	// patches carry no id of their own, and one lightmap covers a landscape's whole grid.
	// THE GUEST'S EXACT MAPPING (sub_82A8EA50, 0x82A8EB18): uv = cell / lightmapTexDim, where
	// the divisor is the LIGHTMAP TEXTURE'S OWN DIMENSIONS — 1/(GetDimensions × metresPerCell)
	// against (world − heightfield origin) — with NO half-texel offset and CLAMP addressing
	// (engine defaults, 0x82B76290). Dividing by the cell count instead (32 × chunks) matched
	// only while a bake really was one texel per cell; any other .lmp size smeared the baked
	// shadows linearly across the region — "the shadows don't line up". `repeat_disable` on
	// the sampler is the guest's CLAMP; texel i owns cell span [i, i+1), corner-aligned, so
	// bilinear at cell/dim needs no +0.5 — adding one would shift the bake half a cell.
	float combined_ao = 1.0;
	if (FABLE_UNIFIED > 0.5) {
		if (FABLE_AO_STRENGTH > 0.001) {
#ifdef FABLE_VERTEX_TERRAIN_AO
			float terrain_contact_ao = v_terrain_contact_ao;
#else
			float terrain_contact_ao = fable_sample_terrain_ao(fable_world);
#endif
			combined_ao = fable_apply_ao_strength(max(ao, 0.0) * fable_screen_ao_union(terrain_contact_ao, SCREEN_UV, CAMERA_VISIBLE_LAYERS));
		}
	} else {
		combined_ao = max(ao, 0.0);
	}
	v_combined_ao = clamp(combined_ao, 0.0, 1.0);
	AO_LIGHT_AFFECT = FABLE_UNIFIED * FABLE_AO_LIGHT_AFFECT;

	FABLE_LITE_MP vec3 darken = vec3(1.0);
#ifndef FABLE_LITE_FLAT_TERRAIN
	vec3 mapped_world = vec3(0.0);
	bool has_mapped_world = false;
	if (has_normals) {
		vec3 world_geom = normalize((MODEL_MATRIX * vec4(geom_normal, 0.0)).xyz);
		vec3 world_t = normalize((MODEL_MATRIX * vec4(1.0, 0.0, 0.0, 0.0)).xyz);
		vec3 world_b = cross(world_geom, world_t);
		mapped_world = normalize(
			(world_t * mapped_normal.x) + (world_b * mapped_normal.y) +
			(world_geom * mapped_normal.z));
		has_mapped_world = true;
		darken = fable_lean_darken_dir(world_geom, mapped_world, vec3(fable_ambient_ref.x, fable_ambient_ref.z, fable_ambient_ref.y));
	}
#endif

#if defined(FABLE_LITE_MODERN) || defined(FABLE_MODERN_DIRECT)
	// THE MODERN MODEL EMITS NONE OF IT. The ground is never amb3, so `fable_ambient` scales the
	// whole authored term below by max(1 - fable_unified, 0) = 0: the lightmap fetch and the tether
	// are compiled out, and the flat floor + baked static GI reach EMISSION. The cavity and contact AO
	// occlude both the GI and the ambient floor.
	vec3 world_normal = normalize((INV_VIEW_MATRIX * vec4(NORMAL, 0.0)).xyz);
	EMISSION = final * (fable_ambient_occluded(vec3(0.0), combined_ao, darken)
		+ fable_sample_baked_gi_ao(fable_world, world_normal, combined_ao));
	AO = combined_ao;
#else
	if (FABLE_UNIFIED > 0.999) {
		vec3 world_normal = normalize((INV_VIEW_MATRIX * vec4(NORMAL, 0.0)).xyz);
		EMISSION = final * (fable_ambient_occluded(vec3(0.0), combined_ao, darken)
			+ fable_sample_baked_gi_ao(fable_world, world_normal, combined_ao));
		AO = combined_ao;
	} else {
	// D3D12 warning: `lightmap` uses `filter_linear` (no mipmaps) and sits inside divergent
	// `if (fable_unified ...)` / `has_lightmap ? ... : ...` control flow — use `textureLod(..., 0.0)`.
	vec2 lm_dim = vec2(textureSize(lightmap, 0));
	vec2 lm_uv = (chunk_clamped * 32.0) / max(lm_dim, vec2(1.0));
	vec3 bake = has_lightmap
		? pow(max(textureLod(lightmap, lm_uv, 0.0).rgb, vec3(0.0)), vec3(FABLE_LIGHTMAP_GAMMA))
		: vec3(0.0);

	// The theme's LightmapFactor, applied now that it has the operand the guest authored it
	// against. `fable_ambient` adds the flat GlobalAmbient on top, so this line is the guest's
	// `bake * LightmapFactor + GlobalAmbient` with the darkening term collapsed to 1.
	//
	// `g_LandscapeAmbientLightFactor` IS DELIBERATELY ABSENT, AND ITS VALUE HERE IS 1. The guest's
	// landscape pixel shader ends on
	//
	//     r0.xyz = ambient * g_LandscapeAmbientLightFactor.xxx + direct;
	//
	// which reads like a brightness control on the ambient half and is not one. It is pixel
	// constant c11, written only by `sub_822159D8` at 0x82215BB4, and its value is a splatted
	// literal chosen by a PASS COUNTER — 1.0 on a patch's first pass, 0.0 on every later one
	// (0x82215B48 `lwz r11, 0x54(r30)`, then `vspltisw v0, 1` / `vspltisw v0, 0`). It exists so
	// that the additive terms land ONCE PER PATCH rather than once per blend layer, because the
	// guest draws terrain one layer per pass; `g_AtmosphericFactors` is gated by the same
	// predicate two instructions earlier.
	//
	// We draw the whole splat in ONE pass, so we are permanently the first pass and the factor is
	// permanently 1. Multiplying by it would be a no-op; adding it as a uniform would invite
	// someone to tune it, which would be tuning a pass counter. IF THIS SHADER EVER GOES
	// MULTI-PASS, both this ambient term and the atmosphere block below have to be gated off on
	// every pass after the first, or the region gains one extra ambient and one extra in-scatter
	// per layer.
	// CAVITY DARKENS THE WHOLE AMBIENT HALF, the authored bake included — no double count: the
	// terrain lightmap is one texel per heightfield cell, metres across, so it cannot carry
	// texture-scale occlusion. The direct half is untouched, same as the props' ao.
	// The same weight the props take, interior exemption and interior bake factor included.
	float authored_weight = fable_authored_bake_weight();
	FABLE_LITE_MP vec3 authored = bake * fable_lightmap_rgb() * darken * authored_weight;

	// THE TERRAIN'S SKY TETHER — the SAME plain mix the probe field takes in `fable_bake`,
	// deliberately NOT a chroma-only retint. The painted lightmap carries the 360's baked sun
	// and shadows at full amplitude, and that amplitude is what made the ground a different
	// lighting world from the bridge beside it: the live sun's term (and therefore its
	// SHADOWS) modulated a small fraction of the total and read as nothing, while the props'
	// moderate vertex bakes let their direct share show. Pulling the bake toward the flat sky
	// ambient hands the ground's modelling to the live sun, its shadows and the lamps — the
	// bridge look. A first chroma-only version kept the painted amplitude and changed nothing
	// the eye could see. `fable_sky_ambient.w` is 0 in the fable model: authored, untouched.
	authored = fable_sky_tether(authored);

	// AO ON THE BAKE HALF ONLY, exactly where standard_material puts it: the flat GlobalAmbient
	// floor stays unoccluded in the fable model, as it does on the props beside the ground. The
	// cavity still occludes the terrain bake itself: the lightmap is metres-per-texel and cannot
	// carry texture-scale occlusion.
	EMISSION = final * fable_ambient_occluded(authored * ao, combined_ao, darken);
	// Godot's ambient and GI take the AO the guest's fill took above; 1 in the fable model.
	AO = mix(1.0, combined_ao, FABLE_UNIFIED);
	}
#endif

	if (FABLE_UNIFIED > 0.5 && fable_baked_light_grid_dims.w > 0.5) {
#ifndef FABLE_LITE_FLAT_TERRAIN
		vec3 terrain_world_n = has_mapped_world
			? mapped_world
			: normalize((INV_VIEW_MATRIX * vec4(NORMAL, 0.0)).xyz);
#else
		vec3 terrain_world_n = normalize((INV_VIEW_MATRIX * vec4(NORMAL, 0.0)).xyz);
#endif
		vec3 view_world = normalize((INV_VIEW_MATRIX * vec4(VIEW, 0.0)).xyz);
		vec3 baked_diff;
		vec3 baked_spec;
#if !defined(FABLE_LITE) && !defined(FABLE_SPEC_NO_WEATHER)
		vec3 w_spec_col = v_weather_specular > 0.001 ? vec3(0.04 * v_weather_specular) : vec3(0.0);
		float w_spec_pow = v_weather_power;
#else
		vec3 w_spec_col = vec3(0.0);
		float w_spec_pow = 4.0;
#endif
		fable_sample_baked_direct_lights(
			fable_world, terrain_world_n, view_world,
			w_spec_col, w_spec_pow, combined_ao, 0.0,
			baked_diff, baked_spec);
		EMISSION += max((final * baked_diff) + baked_spec, vec3(0.0));
	}

	// LAST, because it attenuates everything above it. Exact here: the ground is
	// `specular_disabled`, so ALBEDO and EMISSION between them carry the whole surface, and the
	// guest's landscape pixel shader (blob 0007) runs the same block instruction for instruction
	// as the props standing on it. Opaque, so the guest's alpha factor is 1.
#ifdef FABLE_LITE_TERRAIN_VERTEX_FOG
	fable_atmosphere_apply(v_fog_t, v_fog_c, 1.0, ALBEDO, EMISSION);
#else
	vec3 fog_t;
	vec3 fog_c;
	if (fable_atmosphere_terms(VERTEX, INV_VIEW_MATRIX, fog_t, fog_c)) {
		fable_atmosphere_apply(fog_t, fog_c, 1.0, ALBEDO, EMISSION);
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
			EMISSION = final;
			ALBEDO = vec3(0.0);
		} else if (fable_light_debug == 4) {
			EMISSION = darken;
			ALBEDO = vec3(0.0);
		} else if (fable_light_debug == 8) {
			EMISSION = (NORMAL * 0.5) + 0.5;
			ALBEDO = vec3(0.0);
		} else if (fable_light_debug == 9) {
			// Every light, and under the unified model Godot's ambient and GI, on a WHITE ground.
			EMISSION = vec3(0.0);
			ALBEDO = vec3(1.0);
		} else if (fable_light_debug == 10) {
			EMISSION = FRONT_FACING ? vec3(0.1, 1.0, 0.1) : vec3(1.0, 0.1, 0.1);
			ALBEDO = vec3(0.0);
		} else if (fable_light_debug == 5) {
			// Terrain has one bake source: cyan = its lightmap texture is bound, red = missing.
			EMISSION = has_lightmap ? vec3(0.1, 1.0, 1.0) : vec3(1.0, 0.1, 0.1);
			ALBEDO = vec3(0.0);
		} else if (fable_light_debug == 6 || fable_light_debug == 7) {
			// 6: the directional shadow term alone; 7: SIGNED NdotL (0.5 = grazing, white =
			// facing the sun, black = facing away) — see the same views in standard_material.
			EMISSION = vec3(0.0);
			ALBEDO = vec3(1.0);
		} else if (fable_light_debug == 11) {
			// 11: combined ambient occlusion (micro-cavity normal AO * baked terrain contact AO).
			EMISSION = vec3(combined_ao);
			ALBEDO = vec3(0.0);
		}
	}
#endif
#ifndef FABLE_LITE
    } else {
        ALBEDO = vec3(0.5);
        EMISSION = vec3(0.0);
        NORMAL_MAP = vec3(0.5, 0.5, 1.0);
        ROUGHNESS = 1.0;
        v_combined_ao = 1.0;
    }
#endif
#ifdef FABLE_LITE_AMBIENT_FOLD
#ifdef FABLE_LITE_DEBUG_VIEWS
	if (fable_light_debug == 0)
#endif
	{
		EMISSION += fable_godot_ambient_fold(ALBEDO, AO, METALLIC);
	}
#endif
}

void light() {
	// The same linear ramp the props take. The ground is where a torch's pool of light is most
	// readable, so terrain keeping Godot's curve while the wall beside it took the guest's would
	// be the two-lighting-models problem this file's header warns about, in a new place.
	// No ALBEDO argument: Godot multiplies DIFFUSE_LIGHT by it after this function returns.
	// The landscape's direct term carries a second gate the props do not:
	// `saturate(dot(N, PrimaryLightDirection) * 8.0)` (blob 0189, c255.x = 8.0) — a hard
	// shutter over the last ~7 degrees before the terminator, multiplied with plain NdotL.
	// For the directional light LIGHT is that primary direction, so the gate reuses it.
	float ndotl = dot(NORMAL, LIGHT);
#ifdef FABLE_LITE_DEBUG_VIEWS
	if (fable_light_debug == 6) {
		// VIEW 6 — the raw directional shadow term; see standard_material's light().
		if (LIGHT_IS_DIRECTIONAL) {
			DIFFUSE_LIGHT = vec3(clamp(ATTENUATION, 0.0, 1.0));
		}
	} else if (fable_light_debug == 7) {
		// VIEW 7 — SIGNED NdotL, the term view 2 cannot separate from the rest.
		if (LIGHT_IS_DIRECTIONAL) {
			DIFFUSE_LIGHT = vec3((ndotl * 0.5) + 0.5);
		}
	} else
#endif
	if (FABLE_LIGHT_LIVE(ndotl > 1e-4)) {
		// Facing away the term is exactly zero (saturate(NdotL) scales finite factors): skipped.
		float spec_amb;
		FABLE_LITE_MP float atten = fable_attenuation_weighted_spec(ATTENUATION, LIGHT_IS_DIRECTIONAL, SPECULAR_AMOUNT, fable_world, ndotl, spec_amb) * fable_direct_ao_for_light(v_combined_ao, LIGHT_IS_DIRECTIONAL);
		if (atten > 0.0) {
			FABLE_LITE_MP float gate = LIGHT_IS_DIRECTIONAL
				? clamp(8.0 * ndotl, 0.0, 1.0)
				: 1.0;
			DIFFUSE_LIGHT += gate * fable_direct(
				NORMAL, LIGHT,
				atten,
				LIGHT_COLOR);
#if !defined(FABLE_LITE) && !defined(FABLE_SPEC_NO_WEATHER)
			if (v_weather_specular > 0.001) {
				SPECULAR_LIGHT += fable_specular(NORMAL, LIGHT, VIEW,
					atten * spec_amb * fable_specular_ao(v_combined_ao),
					LIGHT_COLOR, vec3(0.04 * v_weather_specular), v_weather_power);
			}
#endif
		}
	}
}
