#[compute]
#version 450

// Batched Reversed-Z Hi-Z World AABB Visibility Query (Frostbite / UE5 style).
// Godot projection in RenderSceneDataRD uses (clip.xy / w) * 0.5 + 0.5 with NO Y-flip
// (verified in fable_ssao_trace.glsl). Reversed-Z: near = 1.0, far = 0.0.
// An AABB is conservatively visible iff z_nearest >= hiz_farthest - epsilon.

layout(local_size_x = 64, local_size_y = 1, local_size_z = 1) in;

struct QueryBounds {
	vec4 center_radius;      // xyz = world center, w = bounding sphere radius
	vec4 half_extents_pad;   // xyz = padded world half-extents, w = reserved
};

layout(std430, set = 0, binding = 0) readonly buffer QueryInput {
	QueryBounds queries[];
};

layout(std430, set = 0, binding = 1) buffer VisibilityOutput {
	uint visible_bits[];
};

layout(set = 0, binding = 2) uniform sampler2D u_hiz_pyramid;

layout(std140, set = 0, binding = 3) uniform QueryParams {
	mat4 view_proj;
	vec4 hiz_info; // x = mip0 width, y = mip0 height, z = max_mip, w = query_count
} params;

void mark_visible(uint gid) {
	atomicOr(visible_bits[gid >> 5u], 1u << (gid & 31u));
}

void main() {
	uint gid = gl_GlobalInvocationID.x;
	uint query_count = uint(params.hiz_info.w);
	if (gid >= query_count) {
		return;
	}

	vec3 center = queries[gid].center_radius.xyz;
	vec3 half_ext = max(queries[gid].half_extents_pad.xyz, vec3(0.05));

	float min_x = 1e9;
	float max_x = -1e9;
	float min_y = 1e9;
	float max_y = -1e9;
	float z_nearest = -1e9;

	for (uint c = 0u; c < 8u; c++) {
		vec3 corner_sign = vec3(
			(c & 1u) != 0u ? 1.0 : -1.0,
			(c & 2u) != 0u ? 1.0 : -1.0,
			(c & 4u) != 0u ? 1.0 : -1.0);
		vec4 world_pt = vec4(center + corner_sign * half_ext, 1.0);
		vec4 clip = params.view_proj * world_pt;
		if (clip.w <= 0.05) {
			// Straddles or behind near plane: never falsely cull.
			mark_visible(gid);
			return;
		}

		vec3 ndc = clip.xyz / clip.w;
		min_x = min(min_x, ndc.x);
		max_x = max(max_x, ndc.x);
		min_y = min(min_y, ndc.y);
		max_y = max(max_y, ndc.y);
		z_nearest = max(z_nearest, ndc.z);
	}

	if (max_x < -1.0 || min_x > 1.0 || max_y < -1.0 || min_y > 1.0 || z_nearest < 0.0) {
		return;
	}

	vec2 ndc_min = clamp(vec2(min_x, min_y), vec2(-1.0), vec2(1.0));
	vec2 ndc_max = clamp(vec2(max_x, max_y), vec2(-1.0), vec2(1.0));
	vec2 uv_min = ndc_min * 0.5 + 0.5;
	vec2 uv_max = ndc_max * 0.5 + 0.5;

	vec2 rect_px = max((uv_max - uv_min) * params.hiz_info.xy, vec2(1.0));
	int max_mip_i = int(params.hiz_info.z);
	int mip = clamp(int(ceil(log2(max(rect_px.x, rect_px.y) * 0.25))), 0, max_mip_i);
	ivec2 mip_size = max(ivec2(params.hiz_info.xy) >> mip, ivec2(1));
	ivec2 tmin = clamp(ivec2(floor(uv_min * vec2(mip_size))), ivec2(0), mip_size - ivec2(1));
	ivec2 tmax = clamp(ivec2(floor(uv_max * vec2(mip_size))), tmin, mip_size - ivec2(1));
	if ((tmax.x - tmin.x) >= 4 || (tmax.y - tmin.y) >= 4) {
		mip = min(mip + 1, max_mip_i);
		mip_size = max(ivec2(params.hiz_info.xy) >> mip, ivec2(1));
		tmin = clamp(ivec2(floor(uv_min * vec2(mip_size))), ivec2(0), mip_size - ivec2(1));
		tmax = clamp(ivec2(floor(uv_max * vec2(mip_size))), tmin, mip_size - ivec2(1));
	}

	float hiz_farthest = 1.0;
	for (int ty = tmin.y; ty <= tmax.y; ty++) {
		for (int tx = tmin.x; tx <= tmax.x; tx++) {
			hiz_farthest = min(hiz_farthest, texelFetch(u_hiz_pyramid, ivec2(tx, ty), mip).r);
		}
	}

	if (z_nearest >= hiz_farthest - 1e-4) {
		mark_visible(gid);
	}
}
