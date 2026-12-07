#ifndef FX_SOFT_MATH_INCLUDED
#define FX_SOFT_MATH_INCLUDED

float fx_soft_fade_ease(float inv, vec3 frag_world, vec3 scene_world) {
	vec3 d = frag_world - scene_world;
	float x = dot(d, d) * inv;
	if (x <= 0.5) {
		float t = clamp(2.0 * x, 0.0, 1.0);
		return 0.5 * t * t * t * t;
	}
	float t = clamp(2.0 * (1.0 - x), 0.0, 1.0);
	return 1.0 - 0.5 * t * t * t * t;
}

// Reprojects a current-frame view-space point into the previous frame's captured fx_scene_depth
// UV and reversed-Z clip depth so SubViewport FX passes stay locked to geometry under camera motion.
bool fx_reproject_prev_depth(
		vec3 view_pos, mat4 inv_view, mat4 prev_view, mat4 proj, vec2 fov_scale,
		out vec2 out_uv, out float out_z) {
	vec4 world_pos = inv_view * vec4(view_pos, 1.0);
	vec4 prev_view_pos = prev_view * world_pos;
	vec4 prev_clip = proj * prev_view_pos;
	prev_clip.xy *= fov_scale;
	if (prev_clip.w <= 1e-5) {
		out_uv = vec2(-1.0);
		out_z = 0.0;
		return false;
	}
	vec3 prev_ndc = prev_clip.xyz / prev_clip.w;
	out_uv = prev_ndc.xy * 0.5 + 0.5;
	out_z = prev_ndc.z;
	return all(greaterThanEqual(out_uv, vec2(0.0))) && all(lessThanEqual(out_uv, vec2(1.0)));
}

// Computes soft-particle fade against a sampled scene depth value.
// Clamps inv_proj * ndc `.w` away from zero so sky/unbound reverse-Z depth (0.0)
// cannot inject Inf/NaN into FP16 FX targets.
float fx_soft_fade_from_depth(
		float inv, float out_alpha, vec3 view_pos, vec2 screen_uv, float depth, mat4 inv_proj, mat4 inv_view) {
	if (inv <= 0.0) {
		return 1.0;
	}
	if (out_alpha <= 0.01) {
		return 0.0;
	}
	vec4 ndc = vec4(screen_uv * 2.0 - 1.0, depth, 1.0);
	vec4 scene_view = inv_proj * ndc;
	float safe_w = abs(scene_view.w) > 1e-6 ? scene_view.w : 1e-6;
	scene_view.xyz /= safe_w;
	vec3 scene_world = (inv_view * vec4(scene_view.xyz, 1.0)).xyz;
	vec3 frag_world = (inv_view * vec4(view_pos, 1.0)).xyz;
	return fx_soft_fade_ease(inv, frag_world, scene_world);
}

float fx_soft_fade_from_prev_depth(
		float inv, float out_alpha, vec3 view_pos, vec2 prev_uv, float depth,
		vec2 fov_scale, mat4 inv_proj, mat4 inv_view, mat4 prev_view) {
	if (inv <= 0.0) {
		return 1.0;
	}
	if (out_alpha <= 0.01) {
		return 0.0;
	}
	vec2 safe_scale = max(abs(fov_scale), vec2(1e-4));
	vec4 ndc = vec4((prev_uv * 2.0 - 1.0) / safe_scale, depth, 1.0);
	vec4 scene_view = inv_proj * ndc;
	float safe_w = abs(scene_view.w) > 1e-6 ? scene_view.w : 1e-6;
	scene_view.xyz /= safe_w;
	vec3 scene_world = (inverse(prev_view) * vec4(scene_view.xyz, 1.0)).xyz;
	vec3 frag_world = (inv_view * vec4(view_pos, 1.0)).xyz;
	return fx_soft_fade_ease(inv, frag_world, scene_world);
}

#endif
