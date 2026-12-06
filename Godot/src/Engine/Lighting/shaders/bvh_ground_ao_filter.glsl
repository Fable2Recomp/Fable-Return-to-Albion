#version 450
layout(local_size_x = 8, local_size_y = 8, local_size_z = 1) in;

layout(set = 0, binding = 0, std430) restrict readonly buffer MidAo {
	vec4 samples[];
} mid_buf;

layout(set = 0, binding = 1, std430) restrict writeonly buffer OutRgba8 {
	uint packed_rgba8[];
} out_buf;

layout(push_constant, std430) uniform Push {
	int terrain_w;
	int strip_h;
	int pad0;
	int pad1;
	float min_h;
	float inv_h_span;
	float pad2;
	float pad3;
} push;

float spatial_axis_weight(int d) {
	int ad = abs(d);
	return ad == 0 ? 1.0 : (ad == 1 ? 0.72 : 0.34);
}

void main() {
	int tx = int(gl_GlobalInvocationID.x);
	int out_y = int(gl_GlobalInvocationID.y);
	if (tx >= push.terrain_w || out_y >= push.strip_h) {
		return;
	}

	int mid_cy = out_y + 2;
	vec4 center = mid_buf.samples[mid_cy * push.terrain_w + tx];
	float center_terr_ao = center.x;
	float center_terr_h = center.y;
	float center_walk_ao = center.z;
	float center_walk_h = center.w;

	float sum_terr_ao = 0.0;
	float sum_terr_w = 0.0;
	float sum_walk_ao = 0.0;
	float sum_walk_w = 0.0;

	for (int dy = -2; dy <= 2; ++dy) {
		int ny = mid_cy + dy;
		int row_base = ny * push.terrain_w;
		float wy = spatial_axis_weight(dy);
		for (int dx = -2; dx <= 2; ++dx) {
			int nx = clamp(tx + dx, 0, push.terrain_w - 1);
			vec4 s = mid_buf.samples[row_base + nx];
			float spatial_w = wy * spatial_axis_weight(dx);

			float dt = s.y - center_terr_h;
			float dt2 = dt * dt * 2.5;
			float wt = spatial_w / (1.0 + dt2 + 0.5 * dt2 * dt2);
			sum_terr_ao += s.x * wt;
			sum_terr_w += wt;

			float dw = s.w - center_walk_h;
			float dw2 = dw * dw * 7.5;
			float ww = spatial_w / (1.0 + dw2 + 0.5 * dw2 * dw2);
			sum_walk_ao += s.z * ww;
			sum_walk_w += ww;
		}
	}

	float filt_terr = sum_terr_w > 1e-6 ? (sum_terr_ao / sum_terr_w) : center_terr_ao;
	float filt_walk = sum_walk_w > 1e-6 ? (sum_walk_ao / sum_walk_w) : center_walk_ao;
	float norm_h = clamp((center_walk_h - push.min_h) * push.inv_h_span, 0.0, 1.0);

	uint r_byte = uint(clamp(int(round(filt_terr * 255.0)), 0, 255));
	uint g_byte = uint(clamp(int(round(filt_walk * 255.0)), 0, 255));
	uint h16 = uint(clamp(int(round(norm_h * 65535.0)), 0, 65535));
	uint b_byte = h16 & 0xFFu;
	uint a_byte = (h16 >> 8) & 0xFFu;

	out_buf.packed_rgba8[out_y * push.terrain_w + tx] = r_byte | (g_byte << 8) | (b_byte << 16) | (a_byte << 24);
}
