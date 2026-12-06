#[compute]
#version 450

layout(local_size_x = 8, local_size_y = 8, local_size_z = 1) in;

layout(set = 0, binding = 0) uniform sampler2D src_tex;
layout(rgba16f, set = 0, binding = 1) uniform restrict writeonly image2D dst_image;

layout(push_constant, std430) uniform Params {
	ivec2 size;
	ivec2 dir;
	float w0;
	float w1;
	float w2;
	float w3;
	float w4;
	float w5;
	float w6;
	float pad0;
} params;

void main() {
	ivec2 coord = ivec2(gl_GlobalInvocationID.xy);
	if (coord.x >= params.size.x || coord.y >= params.size.y) {
		return;
	}

	vec2 inv_size = 1.0 / vec2(params.size);
	vec2 uv = (vec2(coord) + 0.5) * inv_size;
	vec2 axis = vec2(params.dir) * inv_size;
	vec4 c = textureLod(src_tex, uv, 0.0) * params.w0;

	float w12 = params.w1 + params.w2;
	if (w12 > 1e-6) {
		vec2 o = axis * (1.0 + (params.w2 / w12));
		c += (textureLod(src_tex, uv + o, 0.0) + textureLod(src_tex, uv - o, 0.0)) * w12;
	}

	float w34 = params.w3 + params.w4;
	if (w34 > 1e-6) {
		vec2 o = axis * (3.0 + (params.w4 / w34));
		c += (textureLod(src_tex, uv + o, 0.0) + textureLod(src_tex, uv - o, 0.0)) * w34;
	}

	float w56 = params.w5 + params.w6;
	if (w56 > 1e-6) {
		vec2 o = axis * (5.0 + (params.w6 / w56));
		c += (textureLod(src_tex, uv + o, 0.0) + textureLod(src_tex, uv - o, 0.0)) * w56;
	}

	imageStore(dst_image, coord, c);
}
