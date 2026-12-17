#[compute]
#version 450

layout(local_size_x = 8, local_size_y = 8, local_size_z = 1) in;

layout(rgba16f, set = 0, binding = 0) uniform restrict image2D color_image;

layout(set = 0, binding = 1, std430) restrict readonly buffer StateBuffer {
	float v[];
} state;

layout(set = 0, binding = 2, std140) uniform PostFxParams {
	vec4 frame;
	vec4 bounds;
	vec4 pct;
	vec4 contrast;
	vec4 bloom;
	vec4 radial;
	vec4 dof;
	vec4 dof2;
	vec4 sat;
	vec4 misc;
	vec4 bits;
	vec4 depth;
	vec4 composite;
	vec4 reserved0;
	vec4 reserved1;
	vec4 reserved2;
} params;

layout(set = 0, binding = 3) uniform sampler2D bloom_tex;
layout(set = 0, binding = 4) uniform sampler2D dof_tex;
layout(set = 0, binding = 5) uniform sampler2D depth_tex;
// g_SaturationMaskSampler (Engine_PostFxSaturationMask): 1 where a SetSaturationMask entity drew.
layout(set = 0, binding = 6) uniform sampler2D satmask_tex;
layout(set = 0, binding = 7) uniform sampler2D rays_tex;

layout(push_constant, std430) uniform Params {
	ivec2 size;
	float rays_gain;
	float pad1;
	vec4 depth;
} push;

const int S_PREV = 2;
const int S_SM_BLACK = 3;
const int S_SM_MID = 4;
const int S_SM_WHITE = 5;
const int S_SM_P99 = 6;
const int S_EXPOSURE_FRAME = 15;
const int S_APPLIED_FRAME = 16;
const int S_CURVE_SCALE = 29;
const int S_INV_WHITE_SQ = 30;
const int S_LUT = 544;
const int S_CDF = 1056;
const int S_CDF_INV_P99_BINS = 1572;
const int S_CDF_DEV_SCALE = 1573;
const int LUT_SIZE = 512;

/// The title's tone map texture T(L)/L (`sub_8217E428`, 512 x 1, built into the state by the
/// reduce pass) as its 1D fetch reads it: linear between texel centres, clamped.
float classic_tone(float t) {
	float x = clamp(t, 0.0, 1.0) * float(LUT_SIZE) - 0.5;
	int i0 = clamp(int(floor(x)), 0, LUT_SIZE - 1);
	int i1 = min(i0 + 1, LUT_SIZE - 1);
	float f = clamp(x - floor(x), 0.0, 1.0);
	return mix(state.v[S_LUT + i0], state.v[S_LUT + i1], f);
}
const vec3 LUMINANCE_WEIGHTS = vec3(0.2125, 0.7154, 0.0721);

float linear_depth(float z) {
	float ndc_z = z;
	float view_z = push.depth.x * ndc_z + push.depth.y;
	float view_w = push.depth.z * ndc_z + push.depth.w;
	float safe_w = abs(view_w) > 1e-6 ? view_w : 1e-6;
	return -view_z / safe_w;
}

/// The ACES fitted curve: a toe that reaches black and a shoulder that rolls off.
float fable_filmic(float u) {
	return clamp((u * (2.51 * u + 0.03)) / (u * (2.43 * u + 0.59) + 0.14), 0.0, 1.0);
}

/// The legacy 2008 extended Reinhard curve with white point.
float fable_reinhard(float x, float inv_white_sq) {
	return ((x * inv_white_sq) + 1.0) * x / (x + 1.0);
}

const float HDR_PIVOT_X = 0.22;
const float HDR_TARGET_SLOPE = 1.40;
const float HDR_SLOPE_KNEE = 0.20;
const float HDR_SHOULDER_FRACTION = 0.62;
const float HDR_BLEND_CEILING = 1.35;

float fable_reinhard_deriv(float x, float inv_white_sq) {
	float denom = x + 1.0;
	return (1.0 + (2.0 * inv_white_sq * x) + (inv_white_sq * x * x)) / (denom * denom);
}

float fable_hdr_blend(float headroom) {
	return smoothstep(1.0, HDR_BLEND_CEILING, headroom);
}

const float SDR_KNEE_Y = 0.58;
const float HDR_KNEE_Y = 0.80;

/// Unified C1 exponential highlight shoulder applied in curve output space (`curved > knee`)
/// for both SDR (`headroom == 1.0`, `knee = 0.58`) and HDR (`headroom > 1.0`, `knee = 0.80`).
/// Because it operates on the combined curve output (after blending Extended Reinhard with the
/// CDF `pw`), its knee value and unit slope (`1.0`) are invariant to white-point adaptation and
/// never invert or subtract an uncompressed curve.
float fable_shoulder(float curved, float headroom) {
	float knee = headroom > 1.001 ? HDR_KNEE_Y : SDR_KNEE_Y;
	if (curved <= knee) {
		return curved;
	}
	float room = max(headroom - knee, 1e-4);
	return knee + room * (1.0 - exp(-(curved - knee) / room));
}

/// Shared C1 HDR headroom expansion + exponential highlight shoulder used across both Fable and Filmic
/// tone curves. Anchors shadows and midtones (`x <= pivot_x`) bit-identically to SDR, then releases
/// the SDR shoulder slope smoothly into display headroom.
float fable_hdr_expand_shoulder(
	float x,
	float sdr_val,
	float pivot_x,
	float pivot_y,
	float pivot_slope,
	float headroom
) {
	if (headroom <= 1.001 || x <= pivot_x) {
		return sdr_val;
	}
	float dx = x - pivot_x;
	float s_hi = max(pivot_slope, HDR_TARGET_SLOPE);
	float u = (s_hi * dx) - ((s_hi - pivot_slope) * HDR_SLOPE_KNEE * log(1.0 + (dx / HDR_SLOPE_KNEE)));
	float y_lin = pivot_y + u;
	float y_k = clamp(HDR_SHOULDER_FRACTION * headroom, 0.85, max(headroom - 0.15, 0.85));
	float hdr_val;
	if (y_lin <= y_k) {
		hdr_val = y_lin;
	} else {
		float r_k = max(headroom - y_k, 1e-4);
		hdr_val = headroom - (r_k * exp(-(y_lin - y_k) / r_k));
	}
	float blend = fable_hdr_blend(headroom);
	return blend >= 1.0 ? hdr_val : mix(sdr_val, hdr_val, blend);
}

/// Scene-referred Fable tone curve spanning SDR (`headroom == 1.0`) and HDR displays.
float fable_tone_curve(float x, float inv_white_sq, float headroom) {
	float safe_x = max(x, 0.0);
	float sdr = fable_shoulder(fable_reinhard(safe_x, inv_white_sq), 1.0);
	return fable_hdr_expand_shoulder(
		safe_x,
		sdr,
		HDR_PIVOT_X,
		fable_reinhard(HDR_PIVOT_X, inv_white_sq),
		fable_reinhard_deriv(HDR_PIVOT_X, inv_white_sq),
		headroom);
}

/// Scene-referred ACES Filmic tone curve spanning SDR and HDR displays via the shared HDR expander.
float fable_filmic_hdr(float x, float headroom) {
	float safe_x = max(x, 0.0);
	float sdr = fable_filmic(safe_x * 0.6);
	float up = HDR_PIVOT_X * 0.6;
	float y0 = fable_filmic(up);
	float s0 = ((fable_filmic(up + 1e-4) - fable_filmic(up - 1e-4)) / 2e-4) * 0.6;
	return fable_hdr_expand_shoulder(safe_x, sdr, HDR_PIVOT_X, y0, s0, headroom);
}

vec3 fable_allenwp_curve(vec3 x, float headroom) {
	const float awp_cross = 0.18;
	const float awp_contrast = 1.22;
	const float awp_toe_a = pow(awp_cross, awp_contrast - 1.0) * (1.0 - awp_cross);
	const float awp_base_slope = awp_contrast * (1.0 - awp_cross);
	float awp_slope = mix(awp_base_slope, 1.34, fable_hdr_blend(headroom));
	float shoulder_max = max(headroom - awp_cross, 1e-4);

	vec3 safe_x = max(x, vec3(0.0));
	vec3 xc = pow(safe_x, vec3(awp_contrast));
	vec3 toe = xc / (xc + vec3(awp_toe_a));

	vec3 dx = max(safe_x - vec3(awp_cross), vec3(0.0));
	vec3 shoulder = vec3(awp_cross) + shoulder_max * (vec3(1.0) - exp(-(dx * awp_slope) / shoulder_max));
	return mix(shoulder, toe, lessThanEqual(safe_x, vec3(awp_cross)));
}

const mat3 REC709_TO_REC2020 = mat3(
	vec3(0.6274040, 0.0690970, 0.0163916),
	vec3(0.3292820, 0.9195400, 0.0880132),
	vec3(0.0433136, 0.0113612, 0.8955950));
const mat3 REC2020_TO_REC709 = mat3(
	vec3( 1.6604910, -0.1245505, -0.0181508),
	vec3(-0.5876411,  1.1328999, -0.1005789),
	vec3(-0.0728499, -0.0083494,  1.1187297));
const vec3 REC2020_LUMA = vec3(0.2627, 0.6780, 0.0593);

/// Clamps linear scRGB strictly inside physical Rec.2020 (`c2020 >= 0`) when `allow_neg` is true,
/// or strictly inside non-negative Rec.709 `[0, headroom]` when `allow_neg` is false.
vec3 fable_clamp_rec2020_scrgb(vec3 col, float headroom, bool allow_neg) {
	if (!allow_neg) {
		return clamp(col, vec3(0.0), vec3(headroom));
	}
	vec3 c2020 = max(REC709_TO_REC2020 * col, vec3(0.0));
	return min(REC2020_TO_REC709 * c2020, vec3(headroom));
}

/// Scene-referred AgX + AllenWP HDR tone mapper (Godot 4.7.1 inset/outset) with HDR highlight
/// slope parity, vivid wide-gamut headroom preservation, and optional Rec.2020-bounded negative scRGB output.
vec3 fable_agx_hdr(vec3 col, float headroom, bool allow_neg) {
	const mat3 AGX_INSET = mat3(
		vec3(0.544814746488245, 0.140416948464053, 0.0888104196149096),
		vec3(0.373787398372697, 0.754137554567394, 0.1788717564208580),
		vec3(0.0813978551390581, 0.105445496968552, 0.7323178239642320));
	const mat3 AGX_OUTSET = mat3(
		vec3(1.96488741169489, -0.299313364904742, -0.164352742528393),
		vec3(-0.855988495690215, 1.32639796461980, -0.238183969428088),
		vec3(-0.108898916004672, -0.0270845997150571, 1.40253671195648));

	float inset_blend = mix(1.0, 0.52, fable_hdr_blend(headroom));
	vec3 safe_col = max(col, vec3(0.0));
	vec3 inset = mix(safe_col, AGX_INSET * safe_col, inset_blend);
	vec3 curved = min(fable_allenwp_curve(inset, headroom), vec3(headroom));
	vec3 out_col = mix(curved, AGX_OUTSET * curved, inset_blend);
	return fable_clamp_rec2020_scrgb(out_col, headroom, allow_neg);
}

/// Soft per-channel HDR ceiling rolloff in the top 15% of headroom (`[0.85 * headroom, headroom]`),
/// preserving 100% chromaticity below `0.85 * headroom` and letting extreme peaks (`> headroom`)
/// roll smoothly toward incandescent yellow-white without pink-pastel desaturation.
vec3 fable_soft_ceiling(vec3 c, float headroom) {
	vec3 pos = max(c, vec3(0.0));
	if (headroom <= 1.001) {
		return min(pos, vec3(1.0));
	}
	float knee = headroom * 0.85;
	float room = max(headroom - knee, 1e-4);
	vec3 over = max(pos - vec3(knee), vec3(0.0));
	vec3 rolled = vec3(knee) + (room * (vec3(1.0) - exp(-over / room)));
	return mix(pos, rolled, step(vec3(knee), pos));
}

/// HDR 3D Color Volume & Wide Color Gamut expansion bounded strictly inside physical Rec.2020.
/// When `allow_neg` is false (stock Godot whose `blit.glsl` clamps negative channels at 0.0),
/// analytically caps expansion inside `[0, headroom]`. When `allow_neg` is true, guards sunlit
/// warm diffuse midtones while unlocking sapphire Rec.2020/P3 blue for moonlight & magic.
vec3 fable_hdr_color_volume(vec3 col, float headroom, float strength, bool allow_neg) {
	vec3 pos = max(col, vec3(0.0));
	float peak = max(pos.r, max(pos.g, pos.b));
	if (peak <= 1e-4 || strength <= 1e-4 || headroom <= 1.001) {
		return min(pos, vec3(headroom));
	}
	float min_c = min(pos.r, min(pos.g, pos.b));
	float chroma = (peak - min_c) / peak;
	float lum709 = dot(pos, LUMINANCE_WEIGHTS);
	float stim = max(lum709, peak * 0.92);

	// Hue-sector weights:
	// - warm_yo: sunlit yellow-orange diffuse band (plaster, dirt, stone, skin, fur) where
	//   ry_pos = (g - b) / (r - b) is in [0.30..0.52+]. Guarded below stim=0.62 so diffuse daylight
	//   stays cleanly inside Rec.709 while bright lanterns/sunsets bloom into Display-P3.
	// - warm_fire: crimson/ember/lantern orange-red (ry_pos < 0.30..0.52).
	// - cool_bc: blue-cyan band (moonlight, night sky, turquoise water, glass, Will magic).
	float warm_chroma = clamp((pos.r - pos.b) / peak, 0.0, 1.0);
	float ry_pos = (pos.g - pos.b) / max(pos.r - pos.b, 1e-4);
	float yo_t = smoothstep(0.30, 0.52, ry_pos);
	float warm_yo = warm_chroma * yo_t;
	float warm_fire = warm_chroma * (1.0 - yo_t);
	float cool_bc = clamp((pos.b - max(pos.r, pos.g * 0.78)) / peak, 0.0, 1.0);

	float e_lo = mix(0.16, 0.62, warm_yo);
	float e_hi = mix(0.68, 1.30, warm_yo);
	e_lo = mix(e_lo, 0.20, warm_fire);
	e_hi = mix(e_hi, 0.65, warm_fire);
	e_lo = mix(e_lo, 0.035, cool_bc);
	e_hi = mix(e_hi, 0.22, cool_bc);

	float energy_w = smoothstep(e_lo, e_hi, stim);
	float chroma_w = smoothstep(0.16, 0.65, chroma);
	float max_gain = mix(0.70, 0.30, warm_yo) + (0.22 * warm_fire) + (0.45 * cool_bc);
	float expand = max_gain * strength * energy_w * chroma_w;
	if (expand <= 1e-4) {
		return min(pos, vec3(headroom));
	}

	if (!allow_neg) {
		if (lum709 > min_c + 1e-5) {
			float max_safe = max((lum709 / (lum709 - min_c)) - 1.0, 0.0);
			expand = min(expand, max_safe * 0.95);
		}
		vec3 out709 = vec3(lum709) + ((pos - vec3(lum709)) * (1.0 + expand));
		return clamp(out709, vec3(0.0), vec3(headroom));
	}

	vec3 c2020 = max(REC709_TO_REC2020 * pos, vec3(0.0));
	float lum2020 = dot(c2020, REC2020_LUMA);
	float min2020 = min(c2020.r, min(c2020.g, c2020.b));
	if (lum2020 > min2020 + 1e-5) {
		float max_2020 = max((lum2020 / (lum2020 - min2020)) - 1.0, 0.0);
		expand = min(expand, max_2020 * 0.85);
	}
	vec3 exp2020 = max(vec3(lum2020) + ((c2020 - vec3(lum2020)) * (1.0 + expand)), vec3(0.0));
	return min(REC2020_TO_REC709 * exp2020, vec3(headroom));
}

/// Evaluates `sub_8217E428`'s parabolic-band-clamped CDF power curve `pw = eq^2` directly from
/// the smoothed cumulative histogram `state.v[S_CDF]` at exposed luminance `l_exp`. At `l_exp = 0`
/// (`t = 0`), `dev = 0` and `eq = 0`, so `pw(0) = 0` cleanly without dark-bin quantisation.
/// `p99` is floored by the effective white-point luminance (`white_lum`) so looking away from the
/// sun toward a uniform diffuse ground does not collapse `p99_bins` and stretch ground midtones
/// to paper white.
float fable_cdf_pw(float l_exp) {
	float norm = clamp(l_exp * params.misc.w, 0.0, 1.0);
	float pos = norm * float(LUT_SIZE - 1);
	int i0 = clamp(int(floor(pos)), 0, LUT_SIZE - 2);
	float f = pos - float(i0);
	float cdf = mix(state.v[S_CDF + i0], state.v[S_CDF + i0 + 1], f);
	float inv_p99_bins = state.v[S_CDF_INV_P99_BINS];
	float dev_scale = state.v[S_CDF_DEV_SCALE];
	if (inv_p99_bins <= 0.0) {
		float knee_n = params.pct.w / max(state.v[S_SM_MID] - state.v[S_SM_BLACK], 1e-4);
		float white_lum = max(state.v[S_SM_WHITE], 2.0 / max(knee_n, 1e-4));
		float p99 = max(state.v[S_SM_P99], white_lum);
		inv_p99_bins = 1.0 / max(float(LUT_SIZE) * params.misc.w * p99 * max(state.v[S_PREV], 1e-4), 256.0);
		dev_scale = (max(p99, 0.2) * params.contrast.z) * inv_p99_bins;
	}
	float t = clamp(pos * inv_p99_bins, 0.0, 1.0);
	float dev = (1.0 - t) * t * dev_scale;
	float eq = clamp(cdf, t - dev, t + dev);
	return abs(params.contrast.y - 2.0) < 0.003 ? eq * eq : pow(max(eq, 0.0), params.contrast.y);
}

/// Applies a piecewise-sRGB-to-gamma-2.2 shadow toe on [0, 1] (where sRGB's linear 12.92x segment
/// raised to 2.2 creates a smooth O(c^2.2) black-point toe that deepens shadow blacks without
/// shifting mid-grey or paper white), while passing HDR radiance above paper white (1.0) linearly
/// up to `headroom`.
vec3 fable_gamma_toe_hdr(vec3 col, float gamma_ratio, float headroom) {
	float g = gamma_ratio > 0.0 ? gamma_ratio : 1.0;
	vec3 sdr = clamp(col, 0.0, 1.0);
	vec3 srgb = mix(
		sdr * 12.92,
		1.055 * pow(max(sdr, vec3(0.0)), vec3(1.0 / 2.4)) - 0.055,
		step(vec3(0.0031308), sdr));
	vec3 curved = pow(max(srgb, vec3(0.0)), vec3(2.2 * g));
	return min(curved + max(col - 1.0, 0.0), vec3(headroom));
}

// A COLOUR OVER THE CEILING CLIPS PER CHANNEL. The title's tonemap (shader 0509) ends in
// `saturate`, channel by channel: an orange flame core (3, 1, 0.3) shows as (1, 1, 0.3), yellow-
// white. A fit that pulled an over-bright pixel toward its luminance instead showed every torch
// and candle core as pink pastel (measured (249, 213, 193) where the title gives (255, 255, 149)).
void main() {
	ivec2 coord = ivec2(gl_GlobalInvocationID.xy);
	if (coord.x >= push.size.x || coord.y >= push.size.y) {
		return;
	}

	vec4 texel = imageLoad(color_image, coord);
	// In the modern pipeline, the scene colour buffer is unexposed physical radiance (`[0, inf)`),
	// whereas the classic look's materials already multiplied `E` in (`c20.w = E`).
	bool classic = params.reserved1.z > 0.5;
	float applied = classic ? 1.0 : max(state.v[S_APPLIED_FRAME], 1e-4);
	vec3 c = texel.rgb;
	vec2 uv = (vec2(coord) + 0.5) / vec2(push.size);
	if (push.rays_gain > 1e-6) {
		vec3 rays = texture(rays_tex, uv).rgb;
		rays = (any(isnan(rays)) || any(isinf(rays))) ? vec3(0.0) : max(rays, vec3(0.0));
		c += rays * (push.rays_gain / max(state.v[S_EXPOSURE_FRAME], 1e-4));
	}
	// THE CEILING IS THE DISPLAY'S (params.reserved0.z): 1 in SDR, peak / reference white with HDR
	// output, where highlights above paper white roll off up to the display's peak.
	float headroom = max(params.reserved0.z, 1.0);
	bool hdr = headroom > 1.001;

	if (params.bits.y > 0.5) {
		float z = texelFetch(depth_tex, coord, 0).r;
		float d = linear_depth(z);
		float near_w = min(max((params.dof.y - d) * params.dof.x, 0.0), params.dof2.y);
		float far_w = min(max((d - params.dof.z) * params.dof.w, 0.0), params.dof2.x);
		float w = (d < params.dof.y) ? near_w : ((d > params.dof.z) ? far_w : 0.0);
		w *= 1.0 - clamp(d - 2550.0, 0.0, 1.0);
		vec4 dof = texture(dof_tex, uv);
		vec3 blurred = dof.a > 1e-5 ? dof.rgb / (dof.a * applied) : c;
		c = mix(c, blurred, w);
	}

	// THE MASKED PAIR IS A DELTA (shader 0505): m = mask >= 0.5, then Brightness + 1 + m x
	// BrightnessMasked and Saturation + m x SaturationMasked. The Cursed Snowglobe states -1 and
	// +1: the world grey, its masked Shadows, hero and weapons in their own colour.
	float m = (params.reserved1.w > 0.5 && texelFetch(satmask_tex, coord, 0).r >= 0.5) ? 1.0 : 0.0;
	float brightness = params.sat.y + (m * params.sat.w);
	float saturation = params.sat.x + (m * params.sat.z);

	vec3 col = c;
	if (classic && params.bits.x > 0.5) {
		// PSHADER_POSTPROCESSINGMATERIAL_TONEMAP1 (shader 0500), instruction for instruction:
		// lum = dot(hdr, (.2125, .7154, .0721)); s = T(lum * c46.x) * c77.y; bloom =
		// saturate(bloom * c31.x); k = saturate(lum * c47.x); c = saturate(s * (lum + k * (hdr -
		// lum))); c = bloom + c - bloom * c; c += (c - lum(c)) * c77.x; then the gamma power.
		// c46.x = 1/range (misc.w), c47.x = 1/ColourSensitivityThreshold (misc.x), c77 =
		// (Saturation, Brightness + 1) (sat.xy), c31.x = the bloom factor (composite.x).
		float lum = dot(c, LUMINANCE_WEIGHTS);
		float s = classic_tone(lum * params.misc.w) * brightness;
		vec3 bloom = clamp(texture(bloom_tex, uv).rgb * params.composite.x, 0.0, 1.0);
		float k = clamp(lum * params.misc.x, 0.0, 1.0);
		col = clamp(s * (vec3(lum) + k * (c - vec3(lum))), 0.0, 1.0);
		col = bloom + col - bloom * col;
		float l2 = dot(col, LUMINANCE_WEIGHTS);
		col = (col - vec3(l2)) * saturation + col;
		// c78.x = GAMMA * 0.45454544 (`sub_821E5DB8`, 0x821E6404): the title writes
		// pow(col, c78.x) straight to its 8-bit back buffer. Godot sRGB-encodes this target on
		// output, so the power is decoded through sRGB here and the screen shows the power
		// exactly, toe included.
		float gamma = params.misc.y > 0.0 ? params.misc.y : 1.0;
		col = pow(clamp(col, 0.0, 1.0), vec3(0.45454544 * gamma));
		col = mix(col / 12.92, pow((col + 0.055) / 1.055, vec3(2.4)), step(vec3(0.04045), col));
		imageStore(color_image, coord, vec4(clamp(col, 0.0, 1.0), texel.a));
		return;
	}
	bool fable_style = params.reserved0.w > 0.5;
	float hdr_blend = fable_hdr_blend(headroom);
	bool allow_neg_scrgb = hdr && params.reserved2.x > 1.5;
	float hdr_mid_lift = mix(1.0, 1.22, hdr_blend);
	if (params.bits.x > 0.5) {
		float l = dot(c, LUMINANCE_WEIGHTS);
		float l_exp = l * applied;
		float tone_scale = applied * state.v[S_CURVE_SCALE];
		if (params.reserved0.y > 1.5) {
			vec3 agx_in = max(c, vec3(0.0)) * tone_scale * hdr_mid_lift * brightness;
			col = fable_agx_hdr(agx_in, headroom, allow_neg_scrgb);
		} else {
			float peak_c = max(max(c.r, c.g), c.b);
			// Blend luminance with peak channel when evaluating the Fable tone curve: 0.35 in SDR
			// to prevent red-channel clipping, relaxing to 0.08 in HDR so saturated colored lights
			// carry full chromatic volume into display headroom.
			float peak_w = mix(0.35, 0.08, hdr_blend);
			float l_tone = fable_style ? mix(l, peak_c, peak_w) : l;
			// `S_CURVE_SCALE` in `fable_postfx_reduce.glsl` is `raw_gain * knee_n / prev_exp` because
			// the 512-entry histogram/CDF table is indexed by EXPOSED luminance `l_exp = l * applied`.
			// Evaluating `x = l_tone_exp * S_CURVE_SCALE` matches `sub_8217E428`'s bin coordinate `i * s_scalar[0]`,
			// and blending `base_r` with `fable_cdf_pw(l_tone_exp)` BEFORE the highlight shoulder preserves
			// Fable 2's CDF local contrast and midtone lift without ever subtracting an uncompressed curve.
			float l_tone_exp = l_tone * applied * hdr_mid_lift;
			float x = l_tone_exp * state.v[S_CURVE_SCALE];
			float mapped;
			if (params.reserved0.y > 0.5) {
				mapped = hdr ? fable_filmic_hdr(x, headroom) : fable_filmic(x * 0.6);
			} else {
				float base_r = fable_reinhard(x, state.v[S_INV_WHITE_SQ]);
				// Matches `0x8217e734`: CDF contrast weight tapers to 0 as `base_r` approaches 1.0.
				float cdf_w = (fable_style && params.contrast.x > 0.0)
					? params.contrast.x * clamp(1.0 - base_r, 0.0, 1.0)
					: 0.0;
				if (hdr) {
					float base_hdr = fable_tone_curve(x, state.v[S_INV_WHITE_SQ], headroom);
					float cdf_taper = 1.0 - (smoothstep(HDR_PIVOT_X, 1.00, x) * hdr_blend);
					float cdf_delta = cdf_w > 0.0
						? (fable_cdf_pw(l_tone_exp) - base_r) * cdf_w * cdf_taper
						: 0.0;
					mapped = max(base_hdr + cdf_delta, 0.0);
				} else {
					float curved = cdf_w > 0.0 ? mix(base_r, fable_cdf_pw(l_tone_exp), cdf_w) : base_r;
					mapped = fable_shoulder(curved, 1.0);
				}
			}
			float gain = l_tone > 1e-6 ? mapped / l_tone : tone_scale;
			// Preserve colored torchlight, candlelight, and spell chroma on dimly lit surfaces
			// in the modern compositor instead of stripping shadow saturation to grey.
			float s = mix(0.65, 1.0, smoothstep(0.0, 0.06, l_exp));
			col = vec3(l) + s * (c - vec3(l));
			col = fable_soft_ceiling(gain * brightness * col, headroom);
		}
		if (params.composite.x > 1e-5) {
			vec3 bloom = clamp(texture(bloom_tex, uv).rgb * params.composite.x, 0.0, headroom);
			col = col + bloom * max(headroom - col, 0.0) / headroom;
		}
	} else {
		col = clamp(c * applied, 0.0, headroom);
	}

	if (params.bits.z > 0.5) {
		float lc = dot(col, LUMINANCE_WEIGHTS);
		col = col + saturation * (col - vec3(lc));
	}

	col *= params.misc.z;
	// SDR and HDR alike: softly roll extreme per-channel highlights into the upper 15% ceiling
	// before applying the non-negative gamma toe, preserving hue up to 85% headroom.
	col = fable_soft_ceiling(col, headroom);
	if (fable_style) {
		col = fable_gamma_toe_hdr(col, params.misc.y, headroom);
	} else if (params.misc.y > 0.0) {
		if (hdr) {
			vec3 sdr_part = clamp(col, 0.0, 1.0);
			vec3 sdr_curved = pow(max(sdr_part, vec3(1e-6)), vec3(params.misc.y));
			col = min(sdr_curved + max(col - 1.0, 0.0), vec3(headroom));
		} else {
			col = min(pow(max(col, vec3(1e-6)), vec3(params.misc.y)), vec3(headroom));
		}
	}

	if (hdr && params.reserved2.x > 0.5) {
		col = fable_hdr_color_volume(col, headroom, hdr_blend, allow_neg_scrgb);
	}

	col = fable_clamp_rec2020_scrgb(col, headroom, allow_neg_scrgb);
	imageStore(color_image, coord, vec4(col, texel.a));
}
