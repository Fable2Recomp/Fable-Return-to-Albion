shader_type spatial;
render_mode blend_add, cull_disabled, depth_draw_never, unshaded, shadows_disabled, fog_disabled;

#include "res://src/Engine/fx/fx_billboard.gdshaderinc"

uniform sampler2D fx_tex : hint_default_white, filter_linear, repeat_disable;
global uniform sampler2D fx_scene_depth;
global uniform float fx_scene_depth_valid;
global uniform mat4 fx_scene_depth_prev_view;
global uniform vec2 fx_scene_depth_prev_fov_scale;
#include "res://src/Engine/core/views.gdshaderinc"
#include "res://src/Engine/fx/fx_soft_math.gdshaderinc"

void fragment() {
	// Zero-discard `depth_draw_never` blend path: output `ALPHA = 0.0` when occluded so
	// hardware Early-Z remains active without `discard;`.
	vec2 uv_dx = dFdx(UV);
	vec2 uv_dy = dFdy(UV);
	vec4 texel = textureGrad(fx_tex, UV, uv_dx, uv_dy);
	bool should_discard = false;
	if (fx_scene_depth_valid > 0.5) {
		vec2 depth_uv = SCREEN_UV;
		float frag_z = FRAGCOORD.z;
		if (fx_reproject_prev_depth(
				VERTEX, INV_VIEW_MATRIX, REFII_SCENE_DEPTH_PREV_VIEW, PROJECTION_MATRIX,
				fx_scene_depth_prev_fov_scale, depth_uv, frag_z)) {
			float scene_z = REFII_SCENE_DEPTH(depth_uv).r;
			if (frag_z < scene_z - 0.00001) {
				should_discard = true;
			}
		}
	}
	ALBEDO = vec3(0.0);
	ALPHA = 0.0;
	if (!should_discard) {
		vec3 rgb = texel.rgb * texel.rgb * COLOR.rgb;
		float py = texel.a * COLOR.a;
		float a = max(sqrt(max(py, 0.0)), 0.001);
		ALBEDO = rgb / a;
		ALPHA = a;
	}
}
