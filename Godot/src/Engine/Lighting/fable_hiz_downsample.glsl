#[compute]
#version 450

// Conservative Reversed-Z Hi-Z Depth Pyramid Downsampler.
// Godot 4 uses Reversed-Z (near = 1.0, far = 0.0), so the conservative farthest-depth
// reduction in each tile is strictly min(). On non-PoT mip0 or odd mip sizes we include
// trailing edge texels (2..3x2..3) so screen edges never drop occlusion coverage.

layout(local_size_x = 8, local_size_y = 8, local_size_z = 1) in;

layout(set = 0, binding = 0) uniform sampler2D u_src_depth;
layout(r32f, set = 0, binding = 1) uniform writeonly image2D u_dst_hiz;

layout(push_constant, std430) uniform PushConstants {
	ivec2 src_size;
	ivec2 dst_size;
	uint is_mip0;
	uint pad0;
	uint pad1;
	uint pad2;
} pc;

void main() {
	ivec2 dst = ivec2(gl_GlobalInvocationID.xy);
	if (dst.x >= pc.dst_size.x || dst.y >= pc.dst_size.y) {
		return;
	}

	ivec2 max_src = max(pc.src_size - ivec2(1), ivec2(0));
	float min_depth = 1.0;

	if (pc.is_mip0 != 0u) {
		vec2 ratio = vec2(pc.src_size) / max(vec2(pc.dst_size), vec2(1.0));
		ivec2 s0 = ivec2(floor(vec2(dst) * ratio));
		ivec2 s1 = max(s0, ivec2(ceil(vec2(dst + ivec2(1)) * ratio)) - ivec2(1));
		s0 = clamp(s0, ivec2(0), max_src);
		s1 = clamp(s1, s0, min(s0 + ivec2(7), max_src));
		for (int y = s0.y; y <= s1.y; y++) {
			for (int x = s0.x; x <= s1.x; x++) {
				float d = texelFetch(u_src_depth, ivec2(x, y), 0).r;
				min_depth = min(min_depth, d);
			}
		}
	} else {
		ivec2 base = dst * 2;
		int end_x = ((pc.src_size.x & 1) != 0 && dst.x == pc.dst_size.x - 1) ? 2 : 1;
		int end_y = ((pc.src_size.y & 1) != 0 && dst.y == pc.dst_size.y - 1) ? 2 : 1;
		for (int oy = 0; oy <= end_y; oy++) {
			for (int ox = 0; ox <= end_x; ox++) {
				ivec2 sc = min(base + ivec2(ox, oy), max_src);
				float d = texelFetch(u_src_depth, sc, 0).r;
				min_depth = min(min_depth, d);
			}
		}
	}

	imageStore(u_dst_hiz, dst, vec4(min_depth, 0.0, 0.0, 0.0));
}
