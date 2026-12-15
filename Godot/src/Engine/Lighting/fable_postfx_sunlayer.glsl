#[compute]
#version 450

// THE SUN LAYER — the rays' source, rebuilt natively.
//
// The guest keeps TWO half-res FX layers (sub_821CB750): the glow-sprite layer that feeds
// bloom, and the SUN layer at off_8331A9A8 — the depth-tested, occlusion-query-scaled sun and
// moon disc draws — which is the ONLY input to the rays chain (DOWNSCALE2X, then RADIALBLUR
// twice). Radial-blurring the scene instead washed the whole frame; synthesizing beams with no
// depth test shone the sun through cave walls. This pass is the stated middle: the disc's own
// texture and colour, drawn at its projected position, per-pixel depth-tested against the
// scene — exactly what the guest's layer holds, without a second scene render.
//
// The [0,1] per-channel clamp is the layer's FORMAT in the guest (2_10_10_10 UNORM with
// ONE/ONE blending — the ROP saturates each channel), which is where the overlap invariance
// comes from. min() reproduces it.

layout(local_size_x = 8, local_size_y = 8, local_size_z = 1) in;

layout(set = 0, binding = 0) uniform sampler2D depth_tex;
layout(set = 0, binding = 1) uniform sampler2D disc_tex;
layout(rgba16f, set = 0, binding = 2) uniform restrict writeonly image2D dst_image;
layout(set = 0, binding = 3) uniform sampler2D shaft_mask_tex;

layout(push_constant, std430) uniform Params {
	ivec2 size;
	float far_value;
	float shaft_strength;
	vec2 sun_uv;
	vec2 half_uv;
	vec4 colour;
	vec4 water_plane;
	vec4 sun_view;
	vec4 right_view;
	vec4 up_view;
} push;

const float SHAFT_WIDTH = 0.45;
const float SHAFT_GAIN = 0.12;
const float SHAFT_CLOUD_BOOST = 3.0;
const vec3 SHAFT_FALLBACK_TINT = vec3(1.0, 0.93, 0.82);

float shaft_transmission(vec2 tangent) {
	if (push.sun_view.w <= 0.0) {
		return 1.0;
	}
	vec2 mask_uv = tangent / push.sun_view.w * 0.5 + 0.5;
	if (any(lessThan(mask_uv, vec2(0.0))) || any(greaterThan(mask_uv, vec2(1.0)))) {
		return 1.0;
	}
	return clamp(textureLod(shaft_mask_tex, mask_uv, 0.0).r, 0.0, 1.0);
}

float shaft_cloudiness() {
	if (push.sun_view.w <= 0.0) {
		return 0.0;
	}
	float sum = 0.0;
	for (int y = 0; y < 4; y++) {
		for (int x = 0; x < 4; x++) {
			vec2 uv = (vec2(float(x), float(y)) + 0.5) * 0.15 + 0.2;
			sum += clamp(textureLod(shaft_mask_tex, uv, 0.0).r, 0.0, 1.0);
		}
	}
	return 1.0 - sum / 16.0;
}

vec3 shaft_tint() {
	float peak = max(push.colour.r, max(push.colour.g, push.colour.b));
	if (peak <= 1e-4) {
		return SHAFT_FALLBACK_TINT;
	}
	return push.colour.rgb / peak * clamp(peak, 1.0, 10.0);
}

void main() {
	ivec2 coord = ivec2(gl_GlobalInvocationID.xy);
	if (coord.x >= push.size.x || coord.y >= push.size.y) {
		return;
	}

	vec2 uv = (vec2(coord) + 0.5) / vec2(push.size);
	vec2 local = (uv - push.sun_uv) / max(push.half_uv, vec2(1e-6));
	bool in_disc = abs(local.x) <= 1.0 && abs(local.y) <= 1.0;
	bool shafts = push.shaft_strength > 0.0;
	if (!in_disc && !shafts) {
		imageStore(dst_image, coord, vec4(0.0));
		return;
	}

	// Ocean water writes depth_draw_never so depth_tex stays at far_value past coastal seafloors;
	// analytically occlude any below-horizon pixel where the view ray hits the ocean plane closer than the sun.
	vec2 ndc = vec2((uv.x * 2.0) - 1.0, 1.0 - (uv.y * 2.0));
	if (push.water_plane.x > 0.0) {
		float ray_y = push.water_plane.y + (ndc.x * push.water_plane.z) + (ndc.y * push.water_plane.w);
		if (ray_y < -1e-5 && (push.water_plane.x / (-ray_y)) < 8000.0) {
			imageStore(dst_image, coord, vec4(0.0));
			return;
		}
	}

	// THE DEPTH TEST IS THE POINT. The disc sits at the far plane, so it survives only where
	// the scene wrote nothing — sky. A hill in front of the sun removes its pixels from this
	// layer and the rays fade exactly as far as the hill covers, which is the guest's own
	// per-pixel Z test on the layer draw.
	float scene_depth = texture(depth_tex, uv).r;
	if (abs(scene_depth - push.far_value) > 1e-6) {
		imageStore(dst_image, coord, vec4(0.0));
		return;
	}

	vec3 c = vec3(0.0);
	if (in_disc) {
		vec4 disc = texture(disc_tex, (local * 0.5) + 0.5);
		c += push.colour.rgb * push.colour.w * disc.rgb * disc.a;
	}

	if (shafts) {
		float cloudiness = shaft_cloudiness();
		vec3 ray = normalize(vec3(ndc.x * push.right_view.w, ndc.y * push.up_view.w, -1.0));
		float facing = dot(ray, push.sun_view.xyz);
		if (facing > 0.05) {
			vec2 tangent = vec2(dot(ray, push.right_view.xyz), dot(ray, push.up_view.xyz)) / facing;
			float falloff = exp(-dot(tangent, tangent) / (SHAFT_WIDTH * SHAFT_WIDTH));
			float through = shaft_transmission(tangent);
			float gap = mix(through, smoothstep(0.2, 0.8, through), cloudiness);
			float gain = SHAFT_GAIN * mix(1.0, SHAFT_CLOUD_BOOST, cloudiness);
			c += shaft_tint() * push.shaft_strength * gain * falloff * gap;
		}
	}

	imageStore(dst_image, coord, vec4(max(c, vec3(0.0)), 0.0));
}
