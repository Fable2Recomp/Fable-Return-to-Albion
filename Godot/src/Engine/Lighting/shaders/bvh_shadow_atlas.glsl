#version 450
layout(local_size_x = 8, local_size_y = 8, local_size_z = 1) in;

layout(set = 0, binding = 0, std430) restrict readonly buffer BvhNodes {
	vec4 nodes[];
} bvh_nodes;

layout(set = 0, binding = 1, std430) restrict readonly buffer BvhTris {
	vec4 tris[];
} bvh_tris;

layout(set = 0, binding = 2, std430) restrict readonly buffer LightSpecs {
	vec4 lights[];
} light_specs;

layout(set = 0, binding = 3, std430) restrict writeonly buffer OutDepth {
	uint depth_bits[];
} out_buf;

layout(push_constant, std430) uniform Push {
	int inner_size;
	int batch_count;
	int row_offset;
	int row_count;
	float inv_inner;
	float texel_angle;
	int pad0;
	int pad1;
} push;

vec3 direction_from_octahedral_uv(vec2 uv) {
	vec2 o = uv * 2.0 - 1.0;
	vec3 n = vec3(o.x, o.y, 1.0 - abs(o.x) - abs(o.y));
	if (n.z < 0.0) {
		float ox = (1.0 - abs(o.y)) * (o.x >= 0.0 ? 1.0 : -1.0);
		float oy = (1.0 - abs(o.x)) * (o.y >= 0.0 ? 1.0 : -1.0);
		n.x = ox;
		n.y = oy;
	}
	float len_sq = dot(n, n);
	return len_sq > 1e-12 ? n * inversesqrt(len_sq) : vec3(0.0, 0.0, 1.0);
}

bool intersect_aabb(vec3 origin, vec3 inv_dir, vec3 bmin, vec3 bmax, float t_min, float t_max, out float entry_t) {
	vec3 t1 = (bmin - origin) * inv_dir;
	vec3 t2 = (bmax - origin) * inv_dir;
	vec3 tmin3 = min(t1, t2);
	vec3 tmax3 = max(t1, t2);
	float tmin = max(max(t_min, tmin3.x), max(tmin3.y, tmin3.z));
	float tmax = min(min(t_max, tmax3.x), min(tmax3.y, tmax3.z));
	entry_t = tmin;
	return tmax >= tmin;
}

bool trace_closest_hit(int start_node, vec3 origin, vec3 dir, float t_min, float t_max, out float hit_dist, out vec3 hit_normal) {
	hit_dist = t_max;
	hit_normal = vec3(0.0, 1.0, 0.0);
	if (start_node < 0) {
		return false;
	}

	vec3 inv_dir = vec3(
		abs(dir.x) > 1e-8 ? 1.0 / dir.x : (dir.x >= 0.0 ? 1e8 : -1e8),
		abs(dir.y) > 1e-8 ? 1.0 / dir.y : (dir.y >= 0.0 ? 1e8 : -1e8),
		abs(dir.z) > 1e-8 ? 1.0 / dir.z : (dir.z >= 0.0 ? 1e8 : -1e8));

	float root_tmin;
	if (!intersect_aabb(origin, inv_dir, bvh_nodes.nodes[start_node * 2].xyz, bvh_nodes.nodes[start_node * 2 + 1].xyz, t_min, hit_dist, root_tmin)) {
		return false;
	}

	int stack[32];
	int sp = 0;
	int node_idx = start_node;
	bool any_hit = false;
	bool from_pop = false;

	while (true) {
		vec4 n0 = bvh_nodes.nodes[node_idx * 2];
		vec4 n1 = bvh_nodes.nodes[node_idx * 2 + 1];
		float pop_tmin;
		if (from_pop && any_hit && (!intersect_aabb(origin, inv_dir, n0.xyz, n1.xyz, t_min, hit_dist, pop_tmin) || pop_tmin >= hit_dist)) {
			if (sp <= 0) {
				break;
			}
			node_idx = stack[--sp];
			from_pop = true;
			continue;
		}
		from_pop = false;

		int left_or_first = floatBitsToInt(n0.w);
		int count = floatBitsToInt(n1.w);
		if (count > 0) {
			int end = left_or_first + count;
			for (int i = left_or_first; i < end; ++i) {
				int to = i * 4;
				vec4 n_and_flags = bvh_tris.tris[to + 3];
				if ((floatBitsToUint(n_and_flags.w) & 1u) == 0u) {
					continue;
				}
				vec3 v0 = bvh_tris.tris[to].xyz;
				vec3 e1 = bvh_tris.tris[to + 1].xyz;
				vec3 e2 = bvh_tris.tris[to + 2].xyz;
				vec3 pvec = cross(dir, e2);
				float det = dot(e1, pvec);
				if (abs(det) < 1e-8) {
					continue;
				}
				float inv_det = 1.0 / det;
				vec3 tvec = origin - v0;
				float u = dot(tvec, pvec) * inv_det;
				if (u < 0.0 || u > 1.0) {
					continue;
				}
				vec3 qvec = cross(tvec, e1);
				float v = dot(dir, qvec) * inv_det;
				if (v < 0.0 || (u + v) > 1.0) {
					continue;
				}
				float t = dot(e2, qvec) * inv_det;
				if (t > t_min && t < hit_dist) {
					hit_dist = t;
					hit_normal = n_and_flags.xyz;
					any_hit = true;
				}
			}
		} else {
			int left_idx = left_or_first;
			int right_idx = left_or_first + 1;
			vec4 ln0 = bvh_nodes.nodes[left_idx * 2];
			vec4 ln1 = bvh_nodes.nodes[left_idx * 2 + 1];
			vec4 rn0 = bvh_nodes.nodes[right_idx * 2];
			vec4 rn1 = bvh_nodes.nodes[right_idx * 2 + 1];
			int lc = floatBitsToInt(ln1.w);
			int rc = floatBitsToInt(rn1.w);
			bool mask_l = (lc > 0) || ((uint(-lc) & 1u) != 0u);
			bool mask_r = (rc > 0) || ((uint(-rc) & 1u) != 0u);
			float tmin_l = 0.0;
			float tmin_r = 0.0;
			bool hit_l = mask_l && intersect_aabb(origin, inv_dir, ln0.xyz, ln1.xyz, t_min, hit_dist, tmin_l);
			bool hit_r = mask_r && intersect_aabb(origin, inv_dir, rn0.xyz, rn1.xyz, t_min, hit_dist, tmin_r);
			if (hit_l && hit_r) {
				if (tmin_l <= tmin_r) {
					if (sp < 32) {
						stack[sp++] = right_idx;
					}
					node_idx = left_idx;
				} else {
					if (sp < 32) {
						stack[sp++] = left_idx;
					}
					node_idx = right_idx;
				}
				continue;
			}
			if (hit_l) {
				node_idx = left_idx;
				continue;
			}
			if (hit_r) {
				node_idx = right_idx;
				continue;
			}
		}

		if (sp <= 0) {
			break;
		}
		node_idx = stack[--sp];
		from_pop = true;
	}

	return any_hit;
}

vec2 wrap_octahedral_uv(vec2 uv) {
	float u = uv.x;
	float v = uv.y;
	if (u < 0.0) {
		u = -u;
		v = 1.0 - v;
	} else if (u > 1.0) {
		u = 2.0 - u;
		v = 1.0 - v;
	}
	if (v < 0.0) {
		v = -v;
		u = 1.0 - u;
	} else if (v > 1.0) {
		v = 2.0 - v;
		u = 1.0 - u;
	}
	return clamp(vec2(u, v), vec2(0.0), vec2(1.0));
}

void main() {
	int tx = int(gl_GlobalInvocationID.x);
	int local_ty = int(gl_GlobalInvocationID.y);
	int batch_idx = int(gl_GlobalInvocationID.z);
	int tile_total = push.pad0;
	if (tx >= tile_total || local_ty >= push.row_count || batch_idx >= push.batch_count) {
		return;
	}

	int ty = push.row_offset + local_ty;
	int out_idx = (batch_idx * push.row_count + local_ty) * tile_total + tx;
	vec4 l0 = light_specs.lights[batch_idx * 3];
	vec4 l1 = light_specs.lights[batch_idx * 3 + 1];
	vec4 l2 = light_specs.lights[batch_idx * 3 + 2];
	int start_node = floatBitsToInt(l2.x);
	if (start_node < 0) {
		out_buf.depth_bits[out_idx] = 0x7BFFu;
		return;
	}

	vec3 origin = l0.xyz;
	float max_range = l0.w;
	vec3 spot_fwd = l1.xyz;
	float spot_cos = l1.w;

	float raw_u = (float(tx - 1) + 0.5) * push.inv_inner;
	float raw_v = (float(ty - 1) + 0.5) * push.inv_inner;
	float u = raw_u;
	float v = raw_v;
	if (tx == 0 || tx == tile_total - 1 || ty == 0 || ty == tile_total - 1) {
		vec2 wrapped = wrap_octahedral_uv(vec2(raw_u, raw_v));
		float f_inner = float(push.inner_size);
		float src_ix = clamp(floor(wrapped.x * f_inner), 0.0, f_inner - 1.0);
		float src_iy = clamp(floor(wrapped.y * f_inner), 0.0, f_inner - 1.0);
		u = (src_ix + 0.5) * push.inv_inner;
		v = (src_iy + 0.5) * push.inv_inner;
	}

	vec3 dir = direction_from_octahedral_uv(vec2(u, v));

	if (spot_cos > -1.5 && dot(dir, spot_fwd) < spot_cos) {
		out_buf.depth_bits[out_idx] = 0x7BFFu;
		return;
	}

	float hit_dist;
	vec3 hit_normal;
	if (trace_closest_hit(start_node, origin, dir, 0.20, max_range, hit_dist, hit_normal)) {
		float cos_theta = abs(dot(hit_normal, dir));
		float sin_theta = sqrt(max(0.0, 1.0 - cos_theta * cos_theta));
		float tan_theta = min(sin_theta / max(cos_theta, 0.08), 8.0);
		float biased = min(hit_dist + 0.025 + hit_dist * push.texel_angle * (0.75 + tan_theta), 65504.0);
		out_buf.depth_bits[out_idx] = packHalf2x16(vec2(biased, 0.0)) & 0xFFFFu;
	} else {
		out_buf.depth_bits[out_idx] = 0x7BFFu;
	}
}
