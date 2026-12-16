#version 450
layout(local_size_x = 64, local_size_y = 1, local_size_z = 1) in;

layout(set = 0, binding = 0, std430) restrict readonly buffer BvhNodes {
	vec4 nodes[];
} bvh_nodes;

layout(set = 0, binding = 1, std430) restrict readonly buffer BvhTris {
	vec4 tris[];
} bvh_tris;

layout(set = 0, binding = 2, std430) restrict readonly buffer GiLights {
	vec4 lights[];
} gi_lights;

layout(set = 0, binding = 3, std430) restrict readonly buffer ProbePositions {
	vec4 probes[];
} probe_positions;

layout(set = 0, binding = 4, std430) restrict writeonly buffer OutProbes {
	vec4 data[];
} out_probes;

layout(push_constant, std430) uniform Push {
	int probe_offset;
	int probe_count;
	int light_count;
	int ray_count;
	int bounces;
	int has_sky;
	float bounce_gain;
	float sky_gi_gain;
} push;

const uint GI_FLAG_STATIC_BAKED = 1u;
const uint GI_FLAG_STATIONARY_HERO = 2u;
const uint GI_FLAG_INDOOR_LIGHT = 4u;
const uint GI_FLAG_IS_SPOT = 8u;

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

bool trace_shadow_occluded(vec3 origin, vec3 target, float max_dist) {
	if (max_dist <= 0.35) {
		return false;
	}
	vec3 delta = target - origin;
	vec3 dir = delta / max_dist;
	vec3 inv_dir = vec3(
		abs(dir.x) > 1e-8 ? 1.0 / dir.x : (dir.x >= 0.0 ? 1e8 : -1e8),
		abs(dir.y) > 1e-8 ? 1.0 / dir.y : (dir.y >= 0.0 ? 1e8 : -1e8),
		abs(dir.z) > 1e-8 ? 1.0 / dir.z : (dir.z >= 0.0 ? 1e8 : -1e8));

	float bulb_clearance = clamp(max_dist * 0.25, 0.20, 0.35);
	float t_limit = max_dist - bulb_clearance;
	float root_tmin;
	if (!intersect_aabb(origin, inv_dir, bvh_nodes.nodes[0].xyz, bvh_nodes.nodes[1].xyz, 0.04, t_limit, root_tmin)) {
		return false;
	}

	int stack[32];
	int sp = 0;
	int node_idx = 0;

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
				if (t > 0.04 && t < t_limit) {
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
			bool mask_l = (lc > 0) || ((uint(-lc) & 1u) != 0u);
			bool mask_r = (rc > 0) || ((uint(-rc) & 1u) != 0u);
			float tmin_l = 0.0;
			float tmin_r = 0.0;
			bool hit_l = mask_l && intersect_aabb(origin, inv_dir, ln0.xyz, ln1.xyz, 0.04, t_limit, tmin_l);
			bool hit_r = mask_r && intersect_aabb(origin, inv_dir, rn0.xyz, rn1.xyz, 0.04, t_limit, tmin_r);
			if (hit_l && hit_r) {
				if (sp < 32) {
					stack[sp++] = (tmin_l <= tmin_r) ? right_idx : left_idx;
				}
				node_idx = (tmin_l <= tmin_r) ? left_idx : right_idx;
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

bool trace_closest_hit_with_albedo(
	vec3 origin,
	vec3 dir,
	float t_max,
	out float hit_dist,
	out vec3 hit_normal,
	out vec3 hit_albedo
) {
	hit_dist = t_max;
	hit_normal = vec3(0.0, 1.0, 0.0);
	hit_albedo = vec3(0.25);

	vec3 inv_dir = vec3(
		abs(dir.x) > 1e-8 ? 1.0 / dir.x : (dir.x >= 0.0 ? 1e8 : -1e8),
		abs(dir.y) > 1e-8 ? 1.0 / dir.y : (dir.y >= 0.0 ? 1e8 : -1e8),
		abs(dir.z) > 1e-8 ? 1.0 / dir.z : (dir.z >= 0.0 ? 1e8 : -1e8));

	float root_tmin;
	if (!intersect_aabb(origin, inv_dir, bvh_nodes.nodes[0].xyz, bvh_nodes.nodes[1].xyz, 0.02, hit_dist, root_tmin)) {
		return false;
	}

	int stack[32];
	int sp = 0;
	int node_idx = 0;
	bool any_hit = false;
	bool from_pop = false;

	while (true) {
		vec4 n0 = bvh_nodes.nodes[node_idx * 2];
		vec4 n1 = bvh_nodes.nodes[node_idx * 2 + 1];
		float pop_tmin;
		if (from_pop && any_hit && (!intersect_aabb(origin, inv_dir, n0.xyz, n1.xyz, 0.02, hit_dist, pop_tmin) || pop_tmin >= hit_dist)) {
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
				vec4 v0w = bvh_tris.tris[to];
				vec4 e1w = bvh_tris.tris[to + 1];
				vec4 e2w = bvh_tris.tris[to + 2];
				vec4 n_and_flags = bvh_tris.tris[to + 3];
				if ((floatBitsToUint(n_and_flags.w) & 5u) == 0u) {
					continue;
				}
				vec3 pvec = cross(dir, e2w.xyz);
				float det = dot(e1w.xyz, pvec);
				if (abs(det) < 1e-8) {
					continue;
				}
				float inv_det = 1.0 / det;
				vec3 tvec = origin - v0w.xyz;
				float u = dot(tvec, pvec) * inv_det;
				if (u < 0.0 || u > 1.0) {
					continue;
				}
				vec3 qvec = cross(tvec, e1w.xyz);
				float v = dot(dir, qvec) * inv_det;
				if (v < 0.0 || (u + v) > 1.0) {
					continue;
				}
				float t = dot(e2w.xyz, qvec) * inv_det;
				if (t > 0.02 && t < hit_dist) {
					hit_dist = t;
					hit_normal = n_and_flags.xyz;
					hit_albedo = vec3(v0w.w, e1w.w, e2w.w);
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
			bool mask_l = (lc > 0) || ((uint(-lc) & 5u) != 0u);
			bool mask_r = (rc > 0) || ((uint(-rc) & 5u) != 0u);
			float tmin_l = 0.0;
			float tmin_r = 0.0;
			bool hit_l = mask_l && intersect_aabb(origin, inv_dir, ln0.xyz, ln1.xyz, 0.02, hit_dist, tmin_l);
			bool hit_r = mask_r && intersect_aabb(origin, inv_dir, rn0.xyz, rn1.xyz, 0.02, hit_dist, tmin_r);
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

float eval_light_attenuation(float dist, float range) {
	if (dist >= range) {
		return 0.0;
	}
	float u = dist / max(range, 1e-3);
	float u2 = u * u;
	float win = max(1.0 - (u2 * u2), 0.0);
	win *= win;
	float raw_atten = win / max(dist, 0.25);
	return raw_atten <= 1.0 ? raw_atten : 1.0 + (0.65 * (1.0 - exp(-(raw_atten - 1.0) * 0.65)));
}

void eval_direct_lights(
	vec3 pos,
	vec3 normal,
	bool direct_static_only,
	bool use_normal,
	out vec3 indoor_out,
	out vec3 night_out,
	inout vec3 dir_acc,
	inout float dir_weight
) {
	indoor_out = vec3(0.0);
	night_out = vec3(0.0);
	for (int i = 0; i < push.light_count; ++i) {
		int lo = i * 3;
		vec4 pos_range = gi_lights.lights[lo];
		vec3 to_light = pos_range.xyz - pos;
		float dist2 = dot(to_light, to_light);
		float range = pos_range.w;
		if (dist2 >= range * range) {
			continue;
		}
		vec4 col_flags = gi_lights.lights[lo + 1];
		uint flags = floatBitsToUint(col_flags.w);
		float role_share = 1.0;
		if (direct_static_only) {
			if ((flags & GI_FLAG_STATIC_BAKED) != 0u) {
				role_share = 1.0;
			} else if ((flags & GI_FLAG_STATIONARY_HERO) != 0u) {
				role_share = 1.0;
			} else {
				continue;
			}
		}
		float dist = sqrt(max(dist2, 1e-6));
		vec3 ldir = to_light / dist;
		float ndotl = use_normal ? clamp(dot(normal, ldir), 0.0, 1.0) : 0.90;
		if (ndotl <= 1e-4) {
			continue;
		}
		float atten = eval_light_attenuation(dist, range);
		if ((flags & GI_FLAG_IS_SPOT) != 0u) {
			vec4 spot = gi_lights.lights[lo + 2];
			float cos_a = dot(-ldir, spot.xyz);
			float spot_ramp = clamp((cos_a - spot.w) / max(1.0 - spot.w, 1e-4), 0.0, 1.0);
			atten *= spot_ramp;
		}
		if (atten <= 1e-4) {
			continue;
		}
		if (trace_shadow_occluded(pos, pos_range.xyz, dist)) {
			continue;
		}
		vec3 contrib = col_flags.rgb * (atten * ndotl * role_share);
		if ((flags & GI_FLAG_INDOOR_LIGHT) != 0u) {
			indoor_out += contrib;
		} else {
			night_out += contrib;
		}
		float lum = dot(contrib, vec3(0.2125, 0.7154, 0.0721));
		dir_acc += ldir * lum;
		dir_weight += lum;
	}
}

vec3 fibonacci_sphere_dir(int idx, int count, float hash_offset) {
	float fi = float(idx) + 0.5;
	float z = 1.0 - ((2.0 * fi) / float(count));
	float r = sqrt(max(1.0 - z * z, 0.0));
	float phi = (2.3999632297 * fi) + hash_offset;
	return vec3(r * cos(phi), z, r * sin(phi));
}

void main() {
	int local_idx = int(gl_GlobalInvocationID.x);
	if (local_idx >= push.probe_count) {
		return;
	}
	int global_idx = push.probe_offset + local_idx;
	vec4 probe = probe_positions.probes[global_idx];
	vec3 P = probe.xyz;

	vec3 dir_acc = vec3(0.0);
	float dir_weight = 0.0;

	// 1. Direct StaticBaked lighting at probe P (StationaryHero excluded to prevent double counting).
	vec3 direct_indoor = vec3(0.0);
	vec3 direct_night = vec3(0.0);
	eval_direct_lights(P, vec3(0.0, 1.0, 0.0), true, false, direct_indoor, direct_night, dir_acc, dir_weight);

	// 2. Multi-bounce indirect gather + sky visibility via BVH rays.
	float seed = fract(sin(dot(P, vec3(12.9898, 78.233, 37.719))) * 43758.5453) * 6.2831853;
	vec3 bounce_indoor = vec3(0.0);
	vec3 bounce_night = vec3(0.0);
	vec3 sky_acc = vec3(0.0);
	int valid_rays = 0;
	int backface_hits = 0;

	int n_rays = max(push.ray_count, 8);
	for (int r = 0; r < n_rays; ++r) {
		vec3 ray_dir = fibonacci_sphere_dir(r, n_rays, seed);
		float h_dist;
		vec3 h_norm;
		vec3 h_albedo;
		bool hit = trace_closest_hit_with_albedo(P, ray_dir, 64.0, h_dist, h_norm, h_albedo);
		if (!hit) {
			valid_rays++;
			if (push.has_sky != 0) {
				float sky_w = 0.30 + (0.70 * clamp(ray_dir.y, 0.0, 1.0));
				sky_acc += vec3(sky_w);
				dir_acc += ray_dir * (sky_w * 0.25);
				dir_weight += sky_w * 0.25;
			}
			continue;
		}

		if (dot(ray_dir, h_norm) > 0.0) {
			backface_hits++;
			continue;
		}

		valid_rays++;
		vec3 h_pos = P + (ray_dir * h_dist) + (h_norm * 0.04);
		vec3 surf_in = vec3(0.0);
		vec3 surf_ni = vec3(0.0);
		vec3 unused_dir = vec3(0.0);
		float unused_w = 0.0;
		eval_direct_lights(h_pos, h_norm, false, true, surf_in, surf_ni, unused_dir, unused_w);

		// Multi-bounce amplification using surface albedo reflectance (approximates bounce 2+ cleanly).
		float alb_lum = dot(h_albedo, vec3(0.2125, 0.7154, 0.0721));
		float multi_mul = push.bounces >= 2 ? (1.0 + (0.45 * alb_lum)) : 1.0;
		vec3 b_in = surf_in * h_albedo * push.bounce_gain * multi_mul;
		vec3 b_ni = surf_ni * h_albedo * push.bounce_gain * multi_mul;
		bounce_indoor += b_in;
		bounce_night += b_ni;

		if (push.has_sky != 0) {
			vec3 up_hit_origin = h_pos;
			bool sky_blocked = trace_shadow_occluded(up_hit_origin, up_hit_origin + vec3(0.0, 18.0, 0.0), 18.0);
			if (!sky_blocked) {
				float up_w = 0.35 + (0.65 * clamp(h_norm.y, 0.0, 1.0));
				vec3 b_sky = h_albedo * (up_w * push.sky_gi_gain * multi_mul);
				sky_acc += b_sky;
			}
		}

		float b_lum = dot(b_in + b_ni, vec3(0.2125, 0.7154, 0.0721));
		dir_acc += ray_dir * b_lum;
		dir_weight += b_lum;
	}

	float is_valid = (valid_rays > 0 && valid_rays >= backface_hits) ? 1.0 : 0.0;
	float inv_rays = 1.0 / float(max(valid_rays, 1));
	vec3 final_indoor = direct_indoor + (bounce_indoor * inv_rays * 2.5);
	vec3 final_night = direct_night + (bounce_night * inv_rays * 2.5);
	vec3 final_sky = sky_acc * inv_rays;

	vec3 dom_dir = dir_weight > 1e-5 ? normalize(dir_acc) : vec3(0.0, 1.0, 0.0);
	float dir_strength = dir_weight > 1e-5 ? clamp(length(dir_acc) / dir_weight, 0.0, 1.0) : 0.0;

	int o = local_idx * 4;
	out_probes.data[o + 0] = vec4(max(final_indoor, vec3(0.0)), is_valid);
	out_probes.data[o + 1] = vec4(max(final_night, vec3(0.0)), 1.0);
	out_probes.data[o + 2] = vec4(max(final_sky, vec3(0.0)), 1.0);
	out_probes.data[o + 3] = vec4(dom_dir * 0.5 + 0.5, dir_strength);
}
