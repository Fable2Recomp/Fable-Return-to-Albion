// Targeting highlight silhouette: one object's second draw into the half-res highlight
// buffer, the host's `PSHADER_OUTLINEMATERIAL_GLT1` (Shaders.sbk entry 1076, blob 0520).
//
// Forward+ writes (R = slot / 8, G = 1, B = clamp(-VERTEX.z / 256.0, 0.0, 1.0)) and defers
// scene-depth occlusion (`-VERTEX.z <= scene + 0.15`) to `fable_postfx_highlightprep.glsl`, where
// the exact current frame's scene depth is bound. G = 1 marks the full silhouette so the
// composite keeps its glow off (`stencil 0x20`).
//
// On Mobile (where the compute post chain does not run), scene depth uses the previous frame's
// `fx_scene_depth` capture, preserving the guarded `abs(view.w) > 1e-6` projection test.
shader_type spatial;
render_mode unshaded, cull_disabled, fog_disabled, shadows_disabled, ambient_light_disabled, specular_disabled;
#if CURRENT_RENDERER == RENDERER_FORWARD_PLUS
render_mode blend_mix, depth_prepass_alpha;
#endif

global uniform sampler2D fx_scene_depth;
global uniform float fx_scene_depth_valid;
#include "res://src/Engine/core/views.gdshaderinc"

uniform float slot = 0.0;
uniform sampler2D albedo_tex : hint_default_white, filter_linear_mipmap;
uniform bool alpha_scissor_on = false;
uniform float alpha_scissor_threshold = 0.5;

/// `c255.x` in the guest's pixel shader: how far behind the scene a silhouette pixel may lie.
const float OcclusionTolerance = 0.15;

void fragment() {
	// D3D12 / Intel Arc DXIL warning: NEVER place `discard;` before the tail of `fragment()`.
	// Precompute UV derivatives in uniform control flow, guard texture work inside `if (!should_discard)`
	// using explicit `textureGrad`/`textureLod`, and emit ONE tail `if (should_discard) { discard; }` on non-Forward+.
	vec2 uv_dx = dFdx(UV);
	vec2 uv_dy = dFdy(UV);
	bool should_discard = false;

	if (alpha_scissor_on) {
		float a = textureGrad(albedo_tex, UV, uv_dx, uv_dy).a;
		if (a < alpha_scissor_threshold) {
			should_discard = true;
		}
	}

#if CURRENT_RENDERER == RENDERER_FORWARD_PLUS
	float encoded_depth = clamp(-VERTEX.z / 256.0, 0.0, 1.0);
	ALBEDO = should_discard ? vec3(0.0) : vec3(slot / 8.0, 1.0, encoded_depth);
	ALPHA = should_discard ? 0.0 : 1.0;
#else
	float visible = 1.0;
	if (!should_discard && fx_scene_depth_valid > 0.5) {
		float z = REFII_SCENE_DEPTH(SCREEN_UV).r;
		vec4 view = INV_PROJECTION_MATRIX * vec4(SCREEN_UV * 2.0 - 1.0, z, 1.0);
		float safe_w = abs(view.w) > 1e-6 ? view.w : 1e-6;
		float scene = -view.z / safe_w;
		if (-VERTEX.z > scene + OcclusionTolerance) {
			visible = 0.0;
		}
	}

	ALBEDO = should_discard ? vec3(0.0) : vec3(visible * slot / 8.0, 1.0, 0.0);
	if (should_discard) {
		discard;
	}
#endif
}
