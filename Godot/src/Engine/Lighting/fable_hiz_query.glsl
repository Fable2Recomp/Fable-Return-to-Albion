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
	vec4 hiz_info;         // x = mip0 width, y = mip0 height, z = max_mip, w = query_count
	vec4 near_c0;          // xyz = world-space near-plane corner (-1, -1, 1)
	vec4 near_c1;          // xyz = world-space near-plane corner (+1, -1, 1)
	vec4 near_c2;          // xyz = world-space near-plane corner (+1, +1, 1)
	vec4 near_c3;          // xyz = world-space near-plane corner (-1, +1, 1)
	vec4 ray_d0;           // xyz = unit world ray direction from near_c0 into frustum
	vec4 ray_d1;           // xyz = unit world ray direction from near_c1 into frustum
	vec4 ray_d2;           // xyz = unit world ray direction from near_c2 into frustum
	vec4 ray_d3;           // xyz = unit world ray direction from near_c3 into frustum
	vec4 sun_travel_reach; // xyz = normalized light travel, w = active sun shadow distance (<= 0 disables shadow pass)
	vec4 shadow_params;    // x = reach_scale, y = frustum_min_y, z = shadow_bit_word_offset (256.0), w = unused
	vec4 motion_pad;       // x = world_pad_m, y = uv_pad_x, z = uv_pad_y, w = unused
} params;

void mark_visible(uint gid) {
	atomicOr(visible_bits[gid >> 5u], 1u << (gid & 31u));
}

void mark_shadow_visible(uint gid) {
	uint word_off = uint(params.shadow_params.z);
	atomicOr(visible_bits[word_off + (gid >> 5u)], 1u << (gid & 31u));
}

uint clip_outcode(vec4 p) {
	uint m = 0u;
	if (p.w + p.x < 0.0) m |= 1u;
	if (p.w - p.x < 0.0) m |= 2u;
	if (p.w + p.y < 0.0) m |= 4u;
	if (p.w - p.y < 0.0) m |= 8u;
	if (p.z < 0.0)       m |= 16u;
	if (p.w - p.z < 0.0) m |= 32u;
	return m;
}

void accum_clip(
	vec4 p,
	inout float min_x,
	inout float max_x,
	inout float min_y,
	inout float max_y,
	inout float z_nearest,
	inout bool has_pt)
{
	float inv_w = 1.0 / max(p.w, 1e-4);
	vec3 ndc = p.xyz * inv_w;
	min_x = min(min_x, ndc.x);
	max_x = max(max_x, ndc.x);
	min_y = min(min_y, ndc.y);
	max_y = max(max_y, ndc.y);
	z_nearest = max(z_nearest, ndc.z);
	has_pt = true;
}

bool clip_plane_seg(float da, float db, inout float t0, inout float t1) {
	if (da < 0.0 && db < 0.0) {
		return false;
	}
	if (da < 0.0) {
		float denom = da - db;
		if (abs(denom) > 1e-7) {
			t0 = max(t0, da / denom);
		}
	} else if (db < 0.0) {
		float denom = da - db;
		if (abs(denom) > 1e-7) {
			t1 = min(t1, da / denom);
		}
	}
	return t0 <= t1;
}

void accum_clipped_edge(
	vec4 a,
	vec4 b,
	inout float min_x,
	inout float max_x,
	inout float min_y,
	inout float max_y,
	inout float z_nearest,
	inout bool has_pt)
{
	float t0 = 0.0;
	float t1 = 1.0;
	if (!clip_plane_seg(a.w + a.x, b.w + b.x, t0, t1)) return;
	if (!clip_plane_seg(a.w - a.x, b.w - b.x, t0, t1)) return;
	if (!clip_plane_seg(a.w + a.y, b.w + b.y, t0, t1)) return;
	if (!clip_plane_seg(a.w - a.y, b.w - b.y, t0, t1)) return;
	if (!clip_plane_seg(a.z,       b.z,       t0, t1)) return;
	if (!clip_plane_seg(a.w - a.z, b.w - b.z, t0, t1)) return;

	vec4 p0 = mix(a, b, t0);
	vec4 p1 = mix(a, b, t1);
	if (p0.w > 1e-4) {
		accum_clip(p0, min_x, max_x, min_y, max_y, z_nearest, has_pt);
	}
	if (p1.w > 1e-4) {
		accum_clip(p1, min_x, max_x, min_y, max_y, z_nearest, has_pt);
	}
}

bool slab_axis(float origin, float dir, float bmin, float bmax, inout float t_enter, inout float t_exit) {
	if (abs(dir) < 1e-6) {
		return origin >= bmin && origin <= bmax;
	}
	float inv = 1.0 / dir;
	float ta = (bmin - origin) * inv;
	float tb = (bmax - origin) * inv;
	float lo = min(ta, tb);
	float hi = max(ta, tb);
	t_enter = max(t_enter, lo);
	t_exit = min(t_exit, hi);
	return t_enter <= t_exit;
}

bool aabb_slab_hit(vec3 origin, vec3 dir, vec3 bmin, vec3 bmax, out float t_enter, out float t_exit) {
	t_enter = -1e20;
	t_exit = 1e20;
	if (!slab_axis(origin.x, dir.x, bmin.x, bmax.x, t_enter, t_exit)) return false;
	if (!slab_axis(origin.y, dir.y, bmin.y, bmax.y, t_enter, t_exit)) return false;
	if (!slab_axis(origin.z, dir.z, bmin.z, bmax.z, t_enter, t_exit)) return false;
	return true;
}

bool test_near_segment(vec3 a, vec3 b, vec3 bmin, vec3 bmax) {
	float t_enter;
	float t_exit;
	if (!aabb_slab_hit(a, b - a, bmin, bmax, t_enter, t_exit)) {
		return false;
	}
	return t_exit >= 0.0 && t_enter <= 1.0;
}

bool test_frustum_ray(
	vec3 origin,
	vec3 dir,
	vec3 bmin,
	vec3 bmax,
	inout float min_x,
	inout float max_x,
	inout float min_y,
	inout float max_y,
	inout float z_nearest,
	inout bool has_pt)
{
	float t_enter;
	float t_exit;
	if (!aabb_slab_hit(origin, dir, bmin, bmax, t_enter, t_exit) || t_exit < 0.0) {
		return false;
	}
	if (t_enter <= 0.0) {
		return true; // Near-plane corner lies inside AABB.
	}
	vec4 enter_clip = params.view_proj * vec4(origin + dir * t_enter, 1.0);
	if (enter_clip.w > 1e-4 && enter_clip.z >= -1e-4 && enter_clip.z <= enter_clip.w + 1e-4) {
		accum_clip(enter_clip, min_x, max_x, min_y, max_y, z_nearest, has_pt);
	}
	vec4 exit_clip = params.view_proj * vec4(origin + dir * t_exit, 1.0);
	if (exit_clip.w > 1e-4 && exit_clip.z >= -1e-4 && exit_clip.z <= exit_clip.w + 1e-4) {
		accum_clip(exit_clip, min_x, max_x, min_y, max_y, z_nearest, has_pt);
	}
	return false;
}

bool test_hiz_rect(float min_x, float max_x, float min_y, float max_y, float z_nearest, vec2 uv_pad) {
	vec2 ndc_min = clamp(vec2(min_x, min_y), vec2(-1.0), vec2(1.0));
	vec2 ndc_max = clamp(vec2(max_x, max_y), vec2(-1.0), vec2(1.0));
	vec2 uv_min = max(ndc_min * 0.5 + 0.5 - uv_pad, vec2(0.0));
	vec2 uv_max = min(ndc_max * 0.5 + 0.5 + uv_pad, vec2(1.0));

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
	uint query_count = uint(params.hiz_info.w);
	if (gid >= query_count) {
		return;
	}

	vec3 center = queries[gid].center_radius.xyz;
	vec3 base_half = max(queries[gid].half_extents_pad.xyz, vec3(0.05));
	float world_pad = max(params.motion_pad.x, 0.0);
	vec3 half_ext = base_half + vec3(world_pad);
	vec3 bmin = center - half_ext;
	vec3 bmax = center + half_ext;

	vec4 c0 = params.view_proj * vec4(bmin.x, bmin.y, bmin.z, 1.0);
	vec4 c1 = params.view_proj * vec4(bmax.x, bmin.y, bmin.z, 1.0);
	vec4 c2 = params.view_proj * vec4(bmin.x, bmax.y, bmin.z, 1.0);
	vec4 c3 = params.view_proj * vec4(bmax.x, bmax.y, bmin.z, 1.0);
	vec4 c4 = params.view_proj * vec4(bmin.x, bmin.y, bmax.z, 1.0);
	vec4 c5 = params.view_proj * vec4(bmax.x, bmin.y, bmax.z, 1.0);
	vec4 c6 = params.view_proj * vec4(bmin.x, bmax.y, bmax.z, 1.0);
	vec4 c7 = params.view_proj * vec4(bmax.x, bmax.y, bmax.z, 1.0);

	uint m0 = clip_outcode(c0);
	uint m1 = clip_outcode(c1);
	uint m2 = clip_outcode(c2);
	uint m3 = clip_outcode(c3);
	uint m4 = clip_outcode(c4);
	uint m5 = clip_outcode(c5);
	uint m6 = clip_outcode(c6);
	uint m7 = clip_outcode(c7);

	bool sun_active = params.sun_travel_reach.w > 0.0;
	uint all_out = m0 & m1 & m2 & m3 & m4 & m5 & m6 & m7;
	if (all_out == 0u) {
		float min_x = 1e9;
		float max_x = -1e9;
		float min_y = 1e9;
		float max_y = -1e9;
		float z_nearest = -1e9;
		bool has_pt = false;

		uint any_out = m0 | m1 | m2 | m3 | m4 | m5 | m6 | m7;
		if (any_out == 0u) {
			accum_clip(c0, min_x, max_x, min_y, max_y, z_nearest, has_pt);
			accum_clip(c1, min_x, max_x, min_y, max_y, z_nearest, has_pt);
			accum_clip(c2, min_x, max_x, min_y, max_y, z_nearest, has_pt);
			accum_clip(c3, min_x, max_x, min_y, max_y, z_nearest, has_pt);
			accum_clip(c4, min_x, max_x, min_y, max_y, z_nearest, has_pt);
			accum_clip(c5, min_x, max_x, min_y, max_y, z_nearest, has_pt);
			accum_clip(c6, min_x, max_x, min_y, max_y, z_nearest, has_pt);
			accum_clip(c7, min_x, max_x, min_y, max_y, z_nearest, has_pt);
		} else {
			if (m0 == 0u) accum_clip(c0, min_x, max_x, min_y, max_y, z_nearest, has_pt);
			if (m1 == 0u) accum_clip(c1, min_x, max_x, min_y, max_y, z_nearest, has_pt);
			if (m2 == 0u) accum_clip(c2, min_x, max_x, min_y, max_y, z_nearest, has_pt);
			if (m3 == 0u) accum_clip(c3, min_x, max_x, min_y, max_y, z_nearest, has_pt);
			if (m4 == 0u) accum_clip(c4, min_x, max_x, min_y, max_y, z_nearest, has_pt);
			if (m5 == 0u) accum_clip(c5, min_x, max_x, min_y, max_y, z_nearest, has_pt);
			if (m6 == 0u) accum_clip(c6, min_x, max_x, min_y, max_y, z_nearest, has_pt);
			if (m7 == 0u) accum_clip(c7, min_x, max_x, min_y, max_y, z_nearest, has_pt);

			accum_clipped_edge(c0, c1, min_x, max_x, min_y, max_y, z_nearest, has_pt);
			accum_clipped_edge(c2, c3, min_x, max_x, min_y, max_y, z_nearest, has_pt);
			accum_clipped_edge(c4, c5, min_x, max_x, min_y, max_y, z_nearest, has_pt);
			accum_clipped_edge(c6, c7, min_x, max_x, min_y, max_y, z_nearest, has_pt);
			accum_clipped_edge(c0, c2, min_x, max_x, min_y, max_y, z_nearest, has_pt);
			accum_clipped_edge(c1, c3, min_x, max_x, min_y, max_y, z_nearest, has_pt);
			accum_clipped_edge(c4, c6, min_x, max_x, min_y, max_y, z_nearest, has_pt);
			accum_clipped_edge(c5, c7, min_x, max_x, min_y, max_y, z_nearest, has_pt);
			accum_clipped_edge(c0, c4, min_x, max_x, min_y, max_y, z_nearest, has_pt);
			accum_clipped_edge(c1, c5, min_x, max_x, min_y, max_y, z_nearest, has_pt);
			accum_clipped_edge(c2, c6, min_x, max_x, min_y, max_y, z_nearest, has_pt);
			accum_clipped_edge(c3, c7, min_x, max_x, min_y, max_y, z_nearest, has_pt);

			if (test_near_segment(params.near_c0.xyz, params.near_c1.xyz, bmin, bmax) ||
			    test_near_segment(params.near_c1.xyz, params.near_c2.xyz, bmin, bmax) ||
			    test_near_segment(params.near_c2.xyz, params.near_c3.xyz, bmin, bmax) ||
			    test_near_segment(params.near_c3.xyz, params.near_c0.xyz, bmin, bmax)) {
				mark_visible(gid);
				if (sun_active) mark_shadow_visible(gid);
				return;
			}

			if (test_frustum_ray(params.near_c0.xyz, params.ray_d0.xyz, bmin, bmax, min_x, max_x, min_y, max_y, z_nearest, has_pt) ||
			    test_frustum_ray(params.near_c1.xyz, params.ray_d1.xyz, bmin, bmax, min_x, max_x, min_y, max_y, z_nearest, has_pt) ||
			    test_frustum_ray(params.near_c2.xyz, params.ray_d2.xyz, bmin, bmax, min_x, max_x, min_y, max_y, z_nearest, has_pt) ||
			    test_frustum_ray(params.near_c3.xyz, params.ray_d3.xyz, bmin, bmax, min_x, max_x, min_y, max_y, z_nearest, has_pt)) {
				mark_visible(gid);
				if (sun_active) mark_shadow_visible(gid);
				return;
			}
		}

		if (has_pt && max_x >= -1.0 && min_x <= 1.0 && max_y >= -1.0 && min_y <= 1.0 && z_nearest >= 0.0) {
			if (test_hiz_rect(min_x, max_x, min_y, max_y, z_nearest, params.motion_pad.yz)) {
				mark_visible(gid);
				if (sun_active) mark_shadow_visible(gid);
				return;
			}
		}
	}

	if (!sun_active) {
		return;
	}

	float base_reach = queries[gid].half_extents_pad.w;
	if (base_reach <= 0.0) {
		return;
	}

	vec3 sbmin = center - base_half;
	vec3 sbmax = center + base_half;
	if (sbmax.y < params.shadow_params.y && params.sun_travel_reach.y < 0.0) {
		return;
	}

	float max_reach = min(params.sun_travel_reach.w, base_reach * max(params.shadow_params.x, 0.1));
	float drop_y = max(sbmax.y - params.shadow_params.y, sbmax.y - sbmin.y);
	float sin_elev = max(-params.sun_travel_reach.y, 0.08);
	float cast_len = clamp(drop_y / sin_elev, 0.0, max_reach);
	if (cast_len <= 0.01) {
		return;
	}

	vec3 sweep_vec = params.sun_travel_reach.xyz * cast_len;
	vec4 bc0 = c0, bc1 = c1, bc2 = c2, bc3 = c3, bc4 = c4, bc5 = c5, bc6 = c6, bc7 = c7;
	uint bm0 = m0, bm1 = m1, bm2 = m2, bm3 = m3, bm4 = m4, bm5 = m5, bm6 = m6, bm7 = m7;
	if (world_pad > 0.0) {
		bc0 = params.view_proj * vec4(sbmin.x, sbmin.y, sbmin.z, 1.0);
		bc1 = params.view_proj * vec4(sbmax.x, sbmin.y, sbmin.z, 1.0);
		bc2 = params.view_proj * vec4(sbmin.x, sbmax.y, sbmin.z, 1.0);
		bc3 = params.view_proj * vec4(sbmax.x, sbmax.y, sbmin.z, 1.0);
		bc4 = params.view_proj * vec4(sbmin.x, sbmin.y, sbmax.z, 1.0);
		bc5 = params.view_proj * vec4(sbmax.x, sbmin.y, sbmax.z, 1.0);
		bc6 = params.view_proj * vec4(sbmin.x, sbmax.y, sbmax.z, 1.0);
		bc7 = params.view_proj * vec4(sbmax.x, sbmax.y, sbmax.z, 1.0);
		bm0 = clip_outcode(bc0); bm1 = clip_outcode(bc1); bm2 = clip_outcode(bc2); bm3 = clip_outcode(bc3);
		bm4 = clip_outcode(bc4); bm5 = clip_outcode(bc5); bm6 = clip_outcode(bc6); bm7 = clip_outcode(bc7);
	}

	vec4 clip_delta = params.view_proj * vec4(sweep_vec, 0.0);
	vec4 e0 = bc0 + clip_delta;
	vec4 e1 = bc1 + clip_delta;
	vec4 e2 = bc2 + clip_delta;
	vec4 e3 = bc3 + clip_delta;
	vec4 e4 = bc4 + clip_delta;
	vec4 e5 = bc5 + clip_delta;
	vec4 e6 = bc6 + clip_delta;
	vec4 e7 = bc7 + clip_delta;

	uint em0 = clip_outcode(e0);
	uint em1 = clip_outcode(e1);
	uint em2 = clip_outcode(e2);
	uint em3 = clip_outcode(e3);
	uint em4 = clip_outcode(e4);
	uint em5 = clip_outcode(e5);
	uint em6 = clip_outcode(e6);
	uint em7 = clip_outcode(e7);

	uint sall_out = bm0 & bm1 & bm2 & bm3 & bm4 & bm5 & bm6 & bm7 &
	                em0 & em1 & em2 & em3 & em4 & em5 & em6 & em7;
	if (sall_out != 0u) {
		return;
	}

	// Near-plane corner backward-ray guard: catches shadows sweeping directly across the near plane.
	vec3 inv_sun = -params.sun_travel_reach.xyz;
	float te, tx;
	if ((aabb_slab_hit(params.near_c0.xyz, inv_sun, sbmin, sbmax, te, tx) && tx >= 0.0 && te <= cast_len) ||
	    (aabb_slab_hit(params.near_c1.xyz, inv_sun, sbmin, sbmax, te, tx) && tx >= 0.0 && te <= cast_len) ||
	    (aabb_slab_hit(params.near_c2.xyz, inv_sun, sbmin, sbmax, te, tx) && tx >= 0.0 && te <= cast_len) ||
	    (aabb_slab_hit(params.near_c3.xyz, inv_sun, sbmin, sbmax, te, tx) && tx >= 0.0 && te <= cast_len)) {
		mark_shadow_visible(gid);
		return;
	}

	float s_min_x = 1e9, s_max_x = -1e9, s_min_y = 1e9, s_max_y = -1e9, s_z_nearest = -1e9;
	bool s_has_pt = false;

	if (bm0 == 0u) accum_clip(bc0, s_min_x, s_max_x, s_min_y, s_max_y, s_z_nearest, s_has_pt);
	if (bm1 == 0u) accum_clip(bc1, s_min_x, s_max_x, s_min_y, s_max_y, s_z_nearest, s_has_pt);
	if (bm2 == 0u) accum_clip(bc2, s_min_x, s_max_x, s_min_y, s_max_y, s_z_nearest, s_has_pt);
	if (bm3 == 0u) accum_clip(bc3, s_min_x, s_max_x, s_min_y, s_max_y, s_z_nearest, s_has_pt);
	if (bm4 == 0u) accum_clip(bc4, s_min_x, s_max_x, s_min_y, s_max_y, s_z_nearest, s_has_pt);
	if (bm5 == 0u) accum_clip(bc5, s_min_x, s_max_x, s_min_y, s_max_y, s_z_nearest, s_has_pt);
	if (bm6 == 0u) accum_clip(bc6, s_min_x, s_max_x, s_min_y, s_max_y, s_z_nearest, s_has_pt);
	if (bm7 == 0u) accum_clip(bc7, s_min_x, s_max_x, s_min_y, s_max_y, s_z_nearest, s_has_pt);

	if (em0 == 0u) accum_clip(e0, s_min_x, s_max_x, s_min_y, s_max_y, s_z_nearest, s_has_pt);
	if (em1 == 0u) accum_clip(e1, s_min_x, s_max_x, s_min_y, s_max_y, s_z_nearest, s_has_pt);
	if (em2 == 0u) accum_clip(e2, s_min_x, s_max_x, s_min_y, s_max_y, s_z_nearest, s_has_pt);
	if (em3 == 0u) accum_clip(e3, s_min_x, s_max_x, s_min_y, s_max_y, s_z_nearest, s_has_pt);
	if (em4 == 0u) accum_clip(e4, s_min_x, s_max_x, s_min_y, s_max_y, s_z_nearest, s_has_pt);
	if (em5 == 0u) accum_clip(e5, s_min_x, s_max_x, s_min_y, s_max_y, s_z_nearest, s_has_pt);
	if (em6 == 0u) accum_clip(e6, s_min_x, s_max_x, s_min_y, s_max_y, s_z_nearest, s_has_pt);
	if (em7 == 0u) accum_clip(e7, s_min_x, s_max_x, s_min_y, s_max_y, s_z_nearest, s_has_pt);

	// 8 extrusion edges
	accum_clipped_edge(bc0, e0, s_min_x, s_max_x, s_min_y, s_max_y, s_z_nearest, s_has_pt);
	accum_clipped_edge(bc1, e1, s_min_x, s_max_x, s_min_y, s_max_y, s_z_nearest, s_has_pt);
	accum_clipped_edge(bc2, e2, s_min_x, s_max_x, s_min_y, s_max_y, s_z_nearest, s_has_pt);
	accum_clipped_edge(bc3, e3, s_min_x, s_max_x, s_min_y, s_max_y, s_z_nearest, s_has_pt);
	accum_clipped_edge(bc4, e4, s_min_x, s_max_x, s_min_y, s_max_y, s_z_nearest, s_has_pt);
	accum_clipped_edge(bc5, e5, s_min_x, s_max_x, s_min_y, s_max_y, s_z_nearest, s_has_pt);
	accum_clipped_edge(bc6, e6, s_min_x, s_max_x, s_min_y, s_max_y, s_z_nearest, s_has_pt);
	accum_clipped_edge(bc7, e7, s_min_x, s_max_x, s_min_y, s_max_y, s_z_nearest, s_has_pt);

	// 12 shifted box edges
	accum_clipped_edge(e0, e1, s_min_x, s_max_x, s_min_y, s_max_y, s_z_nearest, s_has_pt);
	accum_clipped_edge(e2, e3, s_min_x, s_max_x, s_min_y, s_max_y, s_z_nearest, s_has_pt);
	accum_clipped_edge(e4, e5, s_min_x, s_max_x, s_min_y, s_max_y, s_z_nearest, s_has_pt);
	accum_clipped_edge(e6, e7, s_min_x, s_max_x, s_min_y, s_max_y, s_z_nearest, s_has_pt);
	accum_clipped_edge(e0, e2, s_min_x, s_max_x, s_min_y, s_max_y, s_z_nearest, s_has_pt);
	accum_clipped_edge(e1, e3, s_min_x, s_max_x, s_min_y, s_max_y, s_z_nearest, s_has_pt);
	accum_clipped_edge(e4, e6, s_min_x, s_max_x, s_min_y, s_max_y, s_z_nearest, s_has_pt);
	accum_clipped_edge(e5, e7, s_min_x, s_max_x, s_min_y, s_max_y, s_z_nearest, s_has_pt);
	accum_clipped_edge(e0, e4, s_min_x, s_max_x, s_min_y, s_max_y, s_z_nearest, s_has_pt);
	accum_clipped_edge(e1, e5, s_min_x, s_max_x, s_min_y, s_max_y, s_z_nearest, s_has_pt);
	accum_clipped_edge(e2, e6, s_min_x, s_max_x, s_min_y, s_max_y, s_z_nearest, s_has_pt);
	accum_clipped_edge(e3, e7, s_min_x, s_max_x, s_min_y, s_max_y, s_z_nearest, s_has_pt);

	if ((bm0 & bm1 & bm2 & bm3 & bm4 & bm5 & bm6 & bm7) == 0u) {
		accum_clipped_edge(bc0, bc1, s_min_x, s_max_x, s_min_y, s_max_y, s_z_nearest, s_has_pt);
		accum_clipped_edge(bc2, bc3, s_min_x, s_max_x, s_min_y, s_max_y, s_z_nearest, s_has_pt);
		accum_clipped_edge(bc4, bc5, s_min_x, s_max_x, s_min_y, s_max_y, s_z_nearest, s_has_pt);
		accum_clipped_edge(bc6, bc7, s_min_x, s_max_x, s_min_y, s_max_y, s_z_nearest, s_has_pt);
		accum_clipped_edge(bc0, bc2, s_min_x, s_max_x, s_min_y, s_max_y, s_z_nearest, s_has_pt);
		accum_clipped_edge(bc1, bc3, s_min_x, s_max_x, s_min_y, s_max_y, s_z_nearest, s_has_pt);
		accum_clipped_edge(bc4, bc6, s_min_x, s_max_x, s_min_y, s_max_y, s_z_nearest, s_has_pt);
		accum_clipped_edge(bc5, bc7, s_min_x, s_max_x, s_min_y, s_max_y, s_z_nearest, s_has_pt);
		accum_clipped_edge(bc0, bc4, s_min_x, s_max_x, s_min_y, s_max_y, s_z_nearest, s_has_pt);
		accum_clipped_edge(bc1, bc5, s_min_x, s_max_x, s_min_y, s_max_y, s_z_nearest, s_has_pt);
		accum_clipped_edge(bc2, bc6, s_min_x, s_max_x, s_min_y, s_max_y, s_z_nearest, s_has_pt);
		accum_clipped_edge(bc3, bc7, s_min_x, s_max_x, s_min_y, s_max_y, s_z_nearest, s_has_pt);
	}

	vec3 smin = min(sbmin, sbmin + sweep_vec);
	vec3 smax = max(sbmax, sbmax + sweep_vec);
	if (test_frustum_ray(params.near_c0.xyz, params.ray_d0.xyz, smin, smax, s_min_x, s_max_x, s_min_y, s_max_y, s_z_nearest, s_has_pt) ||
	    test_frustum_ray(params.near_c1.xyz, params.ray_d1.xyz, smin, smax, s_min_x, s_max_x, s_min_y, s_max_y, s_z_nearest, s_has_pt) ||
	    test_frustum_ray(params.near_c2.xyz, params.ray_d2.xyz, smin, smax, s_min_x, s_max_x, s_min_y, s_max_y, s_z_nearest, s_has_pt) ||
	    test_frustum_ray(params.near_c3.xyz, params.ray_d3.xyz, smin, smax, s_min_x, s_max_x, s_min_y, s_max_y, s_z_nearest, s_has_pt)) {
		mark_shadow_visible(gid);
		return;
	}

	if (!s_has_pt || s_max_x < -1.0 || s_min_x > 1.0 || s_max_y < -1.0 || s_min_y > 1.0 || s_z_nearest < 0.0) {
		return;
	}

	if (test_hiz_rect(s_min_x, s_max_x, s_min_y, s_max_y, s_z_nearest, params.motion_pad.yz)) {
		mark_shadow_visible(gid);
	}
}
