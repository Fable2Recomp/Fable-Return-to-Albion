#version 450
layout(local_size_x = 8, local_size_y = 8, local_size_z = 1) in;

layout(set = 0, binding = 0, std430) restrict readonly buffer BvhNodes {
	vec4 nodes[];
} bvh_nodes;

layout(set = 0, binding = 1, std430) restrict readonly buffer BvhTris {
	vec4 tris[];
} bvh_tris;

layout(set = 0, binding = 2, std430) restrict readonly buffer GhfHeightsBuf {
	float values[];
} ghf_buf;

layout(set = 0, binding = 3, std430) restrict writeonly buffer MidAo {
	vec4 samples[];
} out_buf;

layout(set = 0, binding = 4, std430) restrict readonly buffer XzGridBuf {
	ivec2 cells[];
} xz_grid;

layout(push_constant, std430) uniform Push {
	int terrain_w;
	int terrain_h;
	int row_offset;
	int halo_h;
	int ghf_w;
	int ghf_h;
	float ghf_origin_x;
	float ghf_origin_z;
	float ghf_spacing;
	float crop_origin_x;
	float crop_origin_z;
	float crop_span_x;
	float crop_span_z;
	float max_radius;
	float min_ao;
	int col_offset;
} push;

const vec3 HEMISPHERE_KERNEL[12] = vec3[12](
	vec3(0.07396608, 0.19025128, 0.97894501),
	vec3(-0.31707036, -0.15648128, 0.93541435),
	vec3(0.43825210, -0.12758565, 0.88975652),
	vec3(-0.28047316, 0.46153827, 0.84162541),
	vec3(-0.11906867, -0.60068515, 0.79056942),
	vec3(0.54718928, 0.39881150, 0.73598007),
	vec3(-0.73545516, 0.02779112, 0.67700320),
	vec3(0.52198574, -0.59365889, 0.61237244),
	vec3(0.01701476, 0.84145340, 0.54006172),
	vec3(-0.67103604, -0.58478926, 0.45643546),
	vec3(0.93334901, 0.06212582, 0.35355339),
	vec3(-0.62583606, 0.75263708, 0.20412415)
);

void build_orthonormal_basis(vec3 n, out vec3 tangent, out vec3 bitangent) {
	if (n.z < -0.999999) {
		tangent = vec3(0.0, -1.0, 0.0);
		bitangent = vec3(-1.0, 0.0, 0.0);
		return;
	}
	float a = 1.0 / (1.0 + n.z);
	float b = -n.x * n.y * a;
	tangent = vec3(1.0 - n.x * n.x * a, b, -n.x);
	bitangent = vec3(b, 1.0 - n.y * n.y * a, -n.y);
}

float read_ghf(int x, int z) {
	int cx = clamp(x, 0, push.ghf_w - 1);
	int cz = clamp(z, 0, push.ghf_h - 1);
	return ghf_buf.values[cz * push.ghf_w + cx];
}

void sample_height_and_normal(float local_x, float local_z, out float height, out vec3 world_normal) {
	float inv_span_x = 1.0 / max(float(push.ghf_w - 1) * push.ghf_spacing, 1e-5);
	float inv_span_z = 1.0 / max(float(push.ghf_h - 1) * push.ghf_spacing, 1e-5);
	float u = clamp((local_x - push.ghf_origin_x) * inv_span_x, 0.0, 1.0);
	float v = clamp((local_z - push.ghf_origin_z) * inv_span_z, 0.0, 1.0);

	float fx = u * float(push.ghf_w - 1);
	float fz = v * float(push.ghf_h - 1);
	int x0 = clamp(int(floor(fx)), 0, push.ghf_w - 1);
	int z0 = clamp(int(floor(fz)), 0, push.ghf_h - 1);
	int x1 = min(x0 + 1, push.ghf_w - 1);
	int z1 = min(z0 + 1, push.ghf_h - 1);
	float tx = fx - float(x0);
	float tz = fz - float(z0);

	float h00 = read_ghf(x0, z0);
	float h10 = read_ghf(x1, z0);
	float h01 = read_ghf(x0, z1);
	float h11 = read_ghf(x1, z1);
	height = mix(mix(h00, h10, tx), mix(h01, h11, tx), tz);

	int xm = max(x0 - 1, 0);
	int xp = min(x0 + 1, push.ghf_w - 1);
	int zm = max(z0 - 1, 0);
	int zp = min(z0 + 1, push.ghf_h - 1);
	float dhdx = (read_ghf(xp, z0) - read_ghf(xm, z0)) / (float(max(1, xp - xm)) * max(push.ghf_spacing, 1e-5));
	float dhdz = (read_ghf(x0, zp) - read_ghf(x0, zm)) / (float(max(1, zp - zm)) * max(push.ghf_spacing, 1e-5));

	vec3 n = vec3(dhdx, 1.0, -dhdz);
	world_normal = normalize(n);
}

bool overlaps_box(vec3 nmin, vec3 nmax, vec3 bmin, vec3 bmax) {
	return nmax.x >= bmin.x && nmin.x <= bmax.x &&
	       nmax.y >= bmin.y && nmin.y <= bmax.y &&
	       nmax.z >= bmin.z && nmin.z <= bmax.z;
}

int narrow_local_root(int start_node, vec3 box_min, vec3 box_max, uint req_mask) {
	if (start_node < 0) {
		return -1;
	}
	vec4 r0 = bvh_nodes.nodes[start_node * 2];
	vec4 r1 = bvh_nodes.nodes[start_node * 2 + 1];
	int r_count = floatBitsToInt(r1.w);
	if (!overlaps_box(r0.xyz, r1.xyz, box_min, box_max)) {
		return -1;
	}
	if (r_count <= 0 && (uint(-r_count) & req_mask) == 0u) {
		return -1;
	}

	int cur = start_node;
	for (int step = 0; step < 24; ++step) {
		vec4 n0 = bvh_nodes.nodes[cur * 2];
		vec4 n1 = bvh_nodes.nodes[cur * 2 + 1];
		int left_or_first = floatBitsToInt(n0.w);
		int count = floatBitsToInt(n1.w);
		if (count > 0) {
			int end = left_or_first + count;
			for (int i = left_or_first; i < end; ++i) {
				uint tf = floatBitsToUint(bvh_tris.tris[i * 4 + 3].w);
				uint tmask = ((tf & 1u) != 0u ? 1u : 0u) | ((tf & 4u) != 0u ? (((tf & 2u) != 0u) ? 2u : 4u) : 0u);
				if ((tmask & req_mask) != 0u) {
					return cur;
				}
			}
			return -1;
		}

		int left_idx = left_or_first;
		int right_idx = left_or_first + 1;
		vec4 ln0 = bvh_nodes.nodes[left_idx * 2];
		vec4 ln1 = bvh_nodes.nodes[left_idx * 2 + 1];
		vec4 rn0 = bvh_nodes.nodes[right_idx * 2];
		vec4 rn1 = bvh_nodes.nodes[right_idx * 2 + 1];
		int lc = floatBitsToInt(ln1.w);
		int rc = floatBitsToInt(rn1.w);
		bool hit_l = ((lc > 0) || ((uint(-lc) & req_mask) != 0u)) && overlaps_box(ln0.xyz, ln1.xyz, box_min, box_max);
		bool hit_r = ((rc > 0) || ((uint(-rc) & req_mask) != 0u)) && overlaps_box(rn0.xyz, rn1.xyz, box_min, box_max);
		if (hit_l && hit_r) {
			return cur;
		}
		if (hit_l) {
			cur = left_idx;
			continue;
		}
		if (hit_r) {
			cur = right_idx;
			continue;
		}
		return -1;
	}

	return cur;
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

bool trace_any_hit(int start_node, uint req_subtree_mask, vec3 origin, vec3 dir, float t_min, float t_max, uint flag_mask, uint flag_expected) {
	if (start_node < 0) {
		return false;
	}

	vec3 inv_dir = vec3(
		abs(dir.x) > 1e-8 ? 1.0 / dir.x : (dir.x >= 0.0 ? 1e8 : -1e8),
		abs(dir.y) > 1e-8 ? 1.0 / dir.y : (dir.y >= 0.0 ? 1e8 : -1e8),
		abs(dir.z) > 1e-8 ? 1.0 / dir.z : (dir.z >= 0.0 ? 1e8 : -1e8));

	float root_tmin;
	if (!intersect_aabb(origin, inv_dir, bvh_nodes.nodes[start_node * 2].xyz, bvh_nodes.nodes[start_node * 2 + 1].xyz, t_min, t_max, root_tmin)) {
		return false;
	}

	int stack[32];
	int sp = 0;
	int node_idx = start_node;

	while (true) {
		vec4 n0 = bvh_nodes.nodes[node_idx * 2];
		vec4 n1 = bvh_nodes.nodes[node_idx * 2 + 1];
		int left_or_first = floatBitsToInt(n0.w);
		int count = floatBitsToInt(n1.w);
		if (count > 0) {
			int end = left_or_first + count;
			for (int i = left_or_first; i < end; ++i) {
				int to = i * 4;
				vec4 n_and_flags = bvh_tris.tris[to + 3];
				if ((floatBitsToUint(n_and_flags.w) & flag_mask) != flag_expected) {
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
				if (t > t_min && t < t_max) {
					return true;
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
			bool mask_l = (lc > 0) || ((uint(-lc) & req_subtree_mask) != 0u);
			bool mask_r = (rc > 0) || ((uint(-rc) & req_subtree_mask) != 0u);
			float tmin_l = 0.0;
			float tmin_r = 0.0;
			bool hit_l = mask_l && intersect_aabb(origin, inv_dir, ln0.xyz, ln1.xyz, t_min, t_max, tmin_l);
			bool hit_r = mask_r && intersect_aabb(origin, inv_dir, rn0.xyz, rn1.xyz, t_min, t_max, tmin_r);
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
	}

	return false;
}

bool trace_closest_hit(int start_node, uint req_subtree_mask, vec3 origin, vec3 dir, float t_min, float t_max, uint flag_mask, uint flag_expected, out float hit_dist, out vec3 hit_normal) {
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
				if ((floatBitsToUint(n_and_flags.w) & flag_mask) != flag_expected) {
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
			bool mask_l = (lc > 0) || ((uint(-lc) & req_subtree_mask) != 0u);
			bool mask_r = (rc > 0) || ((uint(-rc) & req_subtree_mask) != 0u);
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

float eval_hemisphere_ao(int cell_ao_root, int tx, int ty, vec3 world_pos, vec3 world_normal, out int hit_count) {
	hit_count = 0;
	if (cell_ao_root < 0) {
		return 1.0;
	}

	vec3 ray_origin = world_pos + world_normal * 0.03;
	vec3 r_vec = vec3(push.max_radius + 0.02);
	int ao_root = narrow_local_root(cell_ao_root, ray_origin - r_vec, ray_origin + r_vec, 6u);
	if (ao_root < 0) {
		return 1.0;
	}

	if (world_normal.y > 0.0) {
		float sin_tilt = sqrt(max(0.0, 1.0 - world_normal.y * world_normal.y));
		float min_ray_y = ray_origin.y - push.max_radius * sin_tilt;
		if (bvh_nodes.nodes[ao_root * 2 + 1].y < min_ray_y) {
			return 1.0;
		}
	}

	vec3 base_t;
	vec3 base_b;
	build_orthonormal_basis(world_normal, base_t, base_b);

	// 2x2 Bayer interleaved azimuth rotation (48 unique stratified directions per 2x2 quad, 12 rays/texel).
	int bx = tx & 1;
	int by = ty & 1;
	int bayer = (bx << 1) | (by ^ bx);
	float rot_angle = float(bayer) * 0.59999081;
	float cr = cos(rot_angle);
	float sr = sin(rot_angle);
	vec3 tangent = base_t * cr + base_b * sr;
	vec3 bitangent = -base_t * sr + base_b * cr;

	float inv_radius = 1.0 / max(push.max_radius, 0.1);
	float max_occ = (1.0 - push.min_ao) * 12.0;
	float occ_sum = 0.0;
	int far_roof_hits = 0;

	for (int r = 0; r < 12; ++r) {
		vec3 local_dir = HEMISPHERE_KERNEL[r];
		vec3 dir = normalize(tangent * local_dir.x + bitangent * local_dir.y + world_normal * local_dir.z);
		float hit_dist;
		vec3 hit_n;
		if (trace_closest_hit(ao_root, 6u, ray_origin, dir, 0.04, push.max_radius, 4u, 4u, hit_dist, hit_n)) {
			float falloff = max(0.0, 1.0 - hit_dist * inv_radius);
			occ_sum += falloff * falloff;
			hit_count++;
			if (local_dir.z > 0.70 && hit_dist > 2.25) {
				far_roof_hits++;
			}
			if (occ_sum >= max_occ && (r + 1 - hit_count) >= 2) {
				break;
			}
		}
	}

	float raw_ao = clamp(1.0 - occ_sum * (1.0 / 12.0), push.min_ao, 1.0);
	if (hit_count >= 11 && far_roof_hits >= 3) {
		raw_ao = mix(raw_ao, 0.85, 0.75);
	}
	return raw_ao;
}

bool probe_floor_at(int ao_root, float px, float pz, float cand_y) {
	float d;
	vec3 n;
	return trace_closest_hit(ao_root, 4u, vec3(px, cand_y + 0.16, pz), vec3(0.0, -1.0, 0.0), 0.0, 0.32, 6u, 4u, d, n) && abs(n.y) >= 0.62;
}

bool has_continuous_2d_floor(int ao_root, float wx, float wz, float cand_y) {
	if (ao_root < 0) {
		return false;
	}
	const float r1 = 0.32;
	const float r2 = 0.64;
	bool px1 = probe_floor_at(ao_root, wx + r1, wz, cand_y);
	bool nx1 = probe_floor_at(ao_root, wx - r1, wz, cand_y);
	bool span_x = (px1 && nx1)
		|| (px1 && probe_floor_at(ao_root, wx + r2, wz, cand_y))
		|| (nx1 && probe_floor_at(ao_root, wx - r2, wz, cand_y));
	if (!span_x) {
		return false;
	}
	bool pz1 = probe_floor_at(ao_root, wx, wz + r1, cand_y);
	bool nz1 = probe_floor_at(ao_root, wx, wz - r1, cand_y);
	return (pz1 && nz1)
		|| (pz1 && probe_floor_at(ao_root, wx, wz + r2, cand_y))
		|| (nz1 && probe_floor_at(ao_root, wx, wz - r2, cand_y));
}

void main() {
	int tx = int(gl_GlobalInvocationID.x) + push.col_offset;
	int local_y = int(gl_GlobalInvocationID.y);
	if (tx >= push.terrain_w || local_y >= push.halo_h) {
		return;
	}

	int ty = clamp(push.row_offset + local_y - 2, 0, push.terrain_h - 1);
	float u = push.terrain_w > 1 ? float(tx) / float(push.terrain_w - 1) : 0.0;
	float v = push.terrain_h > 1 ? float(ty) / float(push.terrain_h - 1) : 0.0;
	float local_x = push.crop_origin_x + u * push.crop_span_x;
	float local_z = push.crop_origin_z + v * push.crop_span_z;
	float world_x = -local_x;
	float world_z = local_z;

	int gx = clamp(int(u * 256.0), 0, 255);
	int gz = clamp(int(v * 256.0), 0, 255);
	ivec2 cell_roots = xz_grid.cells[gz * 256 + gx];
	int cell_ao_root = cell_roots.x;
	int cell_col_root = cell_roots.y;

	float bvh_min_y = bvh_nodes.nodes[0].y;
	float bvh_max_y = bvh_nodes.nodes[1].y;
	bool has_ghf = (push.ghf_w >= 2 && push.ghf_h >= 2);
	bool in_ghf = false;

	float ghf_y = bvh_min_y;
	vec3 ghf_normal = vec3(0.0, 1.0, 0.0);
	if (has_ghf) {
		float ghf_max_x = push.ghf_origin_x + float(push.ghf_w - 1) * push.ghf_spacing;
		float ghf_max_z = push.ghf_origin_z + float(push.ghf_h - 1) * push.ghf_spacing;
		in_ghf = (local_x >= push.ghf_origin_x - 0.5 && local_x <= ghf_max_x + 0.5 &&
		          local_z >= push.ghf_origin_z - 0.5 && local_z <= ghf_max_z + 0.5);
		sample_height_and_normal(local_x, local_z, ghf_y, ghf_normal);
	}

	float walk_y = ghf_y;
	float raw_walk_ao = 1.0;
	bool found_arch = false;
	bool has_sealed_floor = false;
	float sealed_floor_y = ghf_y;

	float cur_y = has_ghf ? (ghf_y - 0.60) : (bvh_min_y - 0.25);
	float max_scan_y = bvh_max_y + 0.50;
	vec3 up_dir = vec3(0.0, 1.0, 0.0);

	int prop_col_root = (cell_col_root >= 0 && cur_y <= max_scan_y)
		? narrow_local_root(cell_col_root, vec3(world_x - 0.01, cur_y, world_z - 0.01), vec3(world_x + 0.01, max_scan_y, world_z + 0.01), 4u)
		: -1;

	if (prop_col_root >= 0) {
		for (int step_idx = 0; step_idx < 8; ++step_idx) {
			if (cur_y > max_scan_y) {
				break;
			}
			float cand_dist;
			vec3 cand_n;
			if (!trace_closest_hit(prop_col_root, 4u, vec3(world_x, cur_y, world_z), up_dir, 0.0, max_scan_y - cur_y, 6u, 4u, cand_dist, cand_n)) {
				break;
			}
			float cand_y = cur_y + cand_dist;
			if (abs(cand_n.y) < 0.65) {
				cur_y = cand_y + 0.04;
				continue;
			}

			bool elevated_above_support = (has_ghf && in_ghf && cand_y > ghf_y + 0.45) ||
				(has_sealed_floor && cand_y > sealed_floor_y + 0.35);
			if (elevated_above_support && !has_continuous_2d_floor(cell_ao_root, world_x, world_z, cand_y)) {
				// Reject isolated crate lids, fence pillar caps, gravestone tops, and statue heads
				// so walk_y stays on the underlying terrain or architectural plaza support floor.
				cur_y = cand_y + 0.04;
				continue;
			}

			vec3 up_n = cand_n.y < 0.0 ? -cand_n : cand_n;
			int head_root = narrow_local_root(
				cell_ao_root,
				vec3(world_x - 0.01, cand_y + 0.03, world_z - 0.01),
				vec3(world_x + 0.01, cand_y + 1.83, world_z + 0.01),
				6u);
			bool any_head_hit = head_root >= 0 &&
				trace_any_hit(head_root, 6u, vec3(world_x, cand_y + 0.03, world_z), up_dir, 0.0, 1.80, 4u, 4u);
			if (!any_head_hit) {
				walk_y = cand_y;
				int arch_hits;
				raw_walk_ao = eval_hemisphere_ao(cell_ao_root, tx, ty, vec3(world_x, walk_y, world_z), up_n, arch_hits);
				found_arch = true;
				break;
			}

			float head_dist = 1.80;
			vec3 head_n = vec3(0.0, 1.0, 0.0);
			trace_closest_hit(head_root, 6u, vec3(world_x, cand_y + 0.03, world_z), up_dir, 0.0, 1.80, 4u, 4u, head_dist, head_n);
			if (head_dist < 0.22) {
				if (!has_sealed_floor) {
					has_sealed_floor = true;
					sealed_floor_y = cand_y;
				}
				cur_y = cand_y + 0.015 + head_dist;
				continue;
			}

			int cand_hits;
			float cand_ao = eval_hemisphere_ao(cell_ao_root, tx, ty, vec3(world_x, cand_y, world_z), up_n, cand_hits);
			if (cand_hits < 12) {
				walk_y = cand_y;
				raw_walk_ao = cand_ao;
				found_arch = true;
				break;
			}

			if (!has_sealed_floor) {
				has_sealed_floor = true;
				sealed_floor_y = cand_y;
			}
			cur_y = cand_y + 0.015 + head_dist;
		}
	}

	if (!found_arch && has_sealed_floor) {
		walk_y = sealed_floor_y;
		raw_walk_ao = push.min_ao;
		found_arch = true;
	}

	float raw_terrain_ao = 1.0;
	if (has_ghf && in_ghf) {
		if (found_arch && walk_y > ghf_y + 0.45 && prop_col_root >= 0 &&
		    trace_any_hit(prop_col_root, 4u, vec3(world_x, ghf_y + 0.05, world_z), up_dir, 0.0, min(walk_y - ghf_y + 0.15, 2.60), 6u, 4u)) {
			// Subterranean .ghf sealed beneath an architectural floor/building foundation: skip 12 hemisphere rays.
			raw_terrain_ao = push.min_ao;
		} else {
			int terrain_hits;
			raw_terrain_ao = eval_hemisphere_ao(cell_ao_root, tx, ty, vec3(world_x, ghf_y, world_z), ghf_normal, terrain_hits);
		}
	}

	if (!found_arch) {
		raw_walk_ao = raw_terrain_ao;
	} else if (!has_ghf) {
		ghf_y = walk_y;
		raw_terrain_ao = raw_walk_ao;
	}

	out_buf.samples[local_y * push.terrain_w + tx] = vec4(raw_terrain_ao, ghf_y, raw_walk_ao, walk_y);
}
