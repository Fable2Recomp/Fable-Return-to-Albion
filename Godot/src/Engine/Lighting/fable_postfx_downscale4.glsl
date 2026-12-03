#[compute]
#version 450

layout(local_size_x = 8, local_size_y = 8, local_size_z = 1) in;

layout(set = 0, binding = 0) uniform sampler2D color_tex;
layout(rgba16f, set = 0, binding = 1) uniform restrict writeonly image2D quarter_image;

layout(set = 0, binding = 2, std430) restrict readonly buffer StateBuffer {
	float v[];
} state;

layout(push_constant, std430) uniform Params {
	ivec2 full_size;
	ivec2 quarter_size;
	vec4 flags;     // x: the scene is already exposed (the classic look's materials apply E)
} params;

const int S_APPLIED_FRAME = 16;

void main() {
	ivec2 coord = ivec2(gl_GlobalInvocationID.xy);
	if (coord.x >= params.quarter_size.x || coord.y >= params.quarter_size.y) {
		return;
	}

	vec2 full = vec2(max(params.full_size, ivec2(1)));
	vec2 inv_full = 1.0 / full;
	vec2 max_uv = (full - vec2(0.5)) * inv_full;
	vec2 base = vec2(coord * 4);

	vec2 uv00 = min((base + vec2(1.0, 1.0)) * inv_full, max_uv);
	vec2 uv10 = min((base + vec2(3.0, 1.0)) * inv_full, max_uv);
	vec2 uv01 = min((base + vec2(1.0, 3.0)) * inv_full, max_uv);
	vec2 uv11 = min((base + vec2(3.0, 3.0)) * inv_full, max_uv);

	vec3 total =
		textureLod(color_tex, uv00, 0.0).rgb +
		textureLod(color_tex, uv10, 0.0).rgb +
		textureLod(color_tex, uv01, 0.0).rgb +
		textureLod(color_tex, uv11, 0.0).rgb;

	// The bright pass and the histogram both measure the EXPOSED image: the adapted bounds are
	// floored at 0.1/0.3/0.6 around a middle grey of 0.36, which are display-space numbers. The
	// classic look's materials already multiplied E in (PS c20.w), as the title's did, so its
	// HDR target is downscaled as it stands.
	float applied = params.flags.x > 0.5 ? 1.0 : state.v[S_APPLIED_FRAME];
	imageStore(quarter_image, coord, vec4(total * 0.25 * applied, 1.0));
}
