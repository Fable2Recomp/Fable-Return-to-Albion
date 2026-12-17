#[compute]
#version 450

// Godot 4.7 GPU-Driven Indirect MultiMesh Foliage Culler.
// Mode 0: culls each foliage source instance against camera distance, 6 frustum planes,
//         and conservative Reversed-Z Hi-Z pyramid, compacting visible 16-float slots
//         into Godot's MultimeshGetBufferRdRid and atomically incrementing cmd[1].
// Mode 1: copies cmd[1] (instanceCount) to additional surfaces cmd[s * 5 + 1].
// Mode 2: clears cmd[s * 5 + 1] = 0 on GPU (avoids non-zero-offset BufferClear D3D12 faults).

layout(local_size_x = 64, local_size_y = 1, local_size_z = 1) in;

struct SourceInstance {
	vec4 m0;
	vec4 m1;
	vec4 m2;
	vec4 color;
	vec4 world_sphere; // xyz = world center, w = world bounding radius
};

layout(std430, set = 0, binding = 0) readonly buffer SourceInstances {
	SourceInstance src[];
};

layout(std430, set = 0, binding = 1) writeonly buffer DestInstances {
	vec4 dst[];
};

layout(std430, set = 0, binding = 2) buffer DrawCommands {
	uint cmd[];
};

layout(set = 0, binding = 3) uniform sampler2D u_hiz_pyramid;

layout(std140, set = 0, binding = 4) uniform CullParams {
	mat4 view_proj;
	vec4 frustum_planes[6];    // xyz = outward normal, w = d (dot(n, p) - d > r => outside)
	vec4 cam_pos;              // xyz = View 0 camera world pos, w = min projected diameter px (<= 0 disables)
	vec4 hiz_info;             // x = mip0 width, y = mip0 height, z = max_mip, w = use_hiz (> 0.5)
	uvec4 counts;              // x = active_view_count (1 or 2), y/z/w = reserved
	vec4 frustum_planes_v1[6]; // View 1 outward frustum planes (when counts.x > 1u)
	vec4 cam_pos_v1;           // xyz = View 1 camera world pos, w = hi-z uv padding
} params;

layout(push_constant, std430) uniform PushConstants {
	uint mode;           // 0 = cull & compact, 1 = fixup secondary surfaces, 2 = clear command counts
	uint instance_count; // batch source instance count
	uint surface_count;  // batch mesh surface count
	float max_dist;      // per-batch max draw distance (<= 0 disables)
} pc;

bool test_hiz_visible(vec3 center, float radius) {
	vec3 ext = vec3(max(radius, 0.1));
	float min_x = 1e9;
	float max_x = -1e9;
	float min_y = 1e9;
	float max_y = -1e9;
	float z_nearest = -1e9;

	for (uint c = 0u; c < 8u; c++) {
		vec3 s = vec3(
			(c & 1u) != 0u ? 1.0 : -1.0,
			(c & 2u) != 0u ? 1.0 : -1.0,
			(c & 4u) != 0u ? 1.0 : -1.0);
		vec4 clip = params.view_proj * vec4(center + s * ext, 1.0);
		if (clip.w <= 0.05) {
			return true;
		}

		vec3 ndc = clip.xyz / clip.w;
		min_x = min(min_x, ndc.x);
		max_x = max(max_x, ndc.x);
		min_y = min(min_y, ndc.y);
		max_y = max(max_y, ndc.y);
		z_nearest = max(z_nearest, ndc.z);
	}

	if (max_x < -1.0 || min_x > 1.0 || max_y < -1.0 || min_y > 1.0 || z_nearest < 0.0) {
		return false;
	}

	float uv_pad = max(params.cam_pos_v1.w, 0.0);
	vec2 uv_min = max(clamp(vec2(min_x, min_y), vec2(-1.0), vec2(1.0)) * 0.5 + 0.5 - vec2(uv_pad), vec2(0.0));
	vec2 uv_max = min(clamp(vec2(max_x, max_y), vec2(-1.0), vec2(1.0)) * 0.5 + 0.5 + vec2(uv_pad), vec2(1.0));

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

	return z_nearest >= hiz_farthest - 1e-4;
}

void main() {
	uint gid = gl_GlobalInvocationID.x;
	if (pc.mode == 2u) {
		if (gid == 0u) {
			uint surf_count = max(pc.surface_count, 1u);
			for (uint s = 0u; s < surf_count; s++) {
				cmd[s * 5u + 1u] = 0u;
			}
		}
		return;
	}

	if (pc.mode == 1u) {
		if (gid == 0u) {
			uint visible_count = cmd[1];
			uint surf_count = pc.surface_count;
			for (uint s = 1u; s < surf_count; s++) {
				cmd[s * 5u + 1u] = visible_count;
			}
		}
		return;
	}

	uint instance_count = pc.instance_count;
	if (gid >= instance_count) {
		return;
	}

	SourceInstance inst = src[gid];
	vec3 center = inst.world_sphere.xyz;
	float radius = inst.world_sphere.w;

	float max_dist = pc.max_dist;
	bool v0_ok = true;
	if (max_dist > 0.0) {
		vec3 delta0 = center - params.cam_pos.xyz;
		float limit = max_dist + radius;
		v0_ok = dot(delta0, delta0) <= limit * limit;
	}
	if (v0_ok) {
		for (int p = 0; p < 6; p++) {
			vec4 pl = params.frustum_planes[p];
			if (dot(pl.xyz, center) - pl.w > radius) {
				v0_ok = false;
				break;
			}
		}
	}

	bool v1_ok = false;
	if (params.counts.x > 1u) {
		v1_ok = true;
		if (max_dist > 0.0) {
			vec3 delta1 = center - params.cam_pos_v1.xyz;
			float limit = max_dist + radius;
			v1_ok = dot(delta1, delta1) <= limit * limit;
		}
		if (v1_ok) {
			for (int p = 0; p < 6; p++) {
				vec4 pl = params.frustum_planes_v1[p];
				if (dot(pl.xyz, center) - pl.w > radius) {
					v1_ok = false;
					break;
				}
			}
		}
	}

	if (!v0_ok && !v1_ok) {
		return;
	}

	if (params.counts.x == 1u && params.cam_pos.w > 0.0) {
		vec4 clip_c = params.view_proj * vec4(center, 1.0);
		if (clip_c.w > max(radius * 2.0, 1.0)) {
			float proj_px = (radius * abs(params.view_proj[1][1]) / clip_c.w) * 1080.0;
			if (proj_px < params.cam_pos.w) {
				return;
			}
		}
	}

	if (params.hiz_info.w > 0.5 && !test_hiz_visible(center, radius)) {
		return;
	}

	uint dst_idx = atomicAdd(cmd[1], 1u);
	if (dst_idx < instance_count) {
		uint base_vec = dst_idx * 4u;
		dst[base_vec + 0u] = inst.m0;
		dst[base_vec + 1u] = inst.m1;
		dst[base_vec + 2u] = inst.m2;
		dst[base_vec + 3u] = inst.color;
	}
}
