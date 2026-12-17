#[compute]
#version 450

layout(local_size_x = 8, local_size_y = 8, local_size_z = 1) in;

layout(set = 0, binding = 0) uniform sampler2D depth_tex;
layout(r32f, set = 0, binding = 1) uniform restrict writeonly image2D out_image;

layout(push_constant, std430) uniform Params {
	ivec2 dst_size;
	ivec2 src_size;
} params;

void main() {
	ivec2 p = ivec2(gl_GlobalInvocationID.xy);
	if (p.x >= params.dst_size.x || p.y >= params.dst_size.y) {
		return;
	}
	ivec2 base = p * 2;
	ivec2 max_src = max(params.src_size - ivec2(1), ivec2(0));
	ivec2 c00 = min(base, max_src);
	ivec2 c10 = min(base + ivec2(1, 0), max_src);
	ivec2 c01 = min(base + ivec2(0, 1), max_src);
	ivec2 c11 = min(base + ivec2(1, 1), max_src);
	// Conservative Reversed-Z min depth (farthest of the 2x2 block) prevents 1px silhouettes
	// from falsely clipping foreground FX particles, silhouettes, and world markers.
	float d = min(
		min(texelFetch(depth_tex, c00, 0).r, texelFetch(depth_tex, c10, 0).r),
		min(texelFetch(depth_tex, c01, 0).r, texelFetch(depth_tex, c11, 0).r));
	imageStore(out_image, p, vec4(d, 0.0, 0.0, 0.0));
}
