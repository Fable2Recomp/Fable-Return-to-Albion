shader_type canvas_item;
render_mode unshaded;

uniform bool volumetric_clouds = false;
uniform sampler3D cloud_volume_shape : filter_linear, repeat_enable;
uniform sampler3D cloud_volume_detail : filter_linear, repeat_enable;
uniform sampler2D cloud_shape : hint_default_black, filter_linear_mipmap, repeat_enable;
uniform sampler2D cloud_detail : hint_default_black, filter_linear_mipmap, repeat_enable;
uniform float cloud_coverage = 0.45;
uniform float cloud_density = 0.70;
uniform float cloud_softness = 0.35;
uniform float cloud_scale = 1.0;
uniform float cloud_height = 0.12;
uniform vec2 cloud_offset = vec2(0.0);
uniform float cirrus_amount = 0.35;
uniform float overcast = 0.0;
uniform float storm = 0.0;
uniform vec3 sun_engine = vec3(1.0, 0.0, 0.0);
uniform vec3 view_origin = vec3(0.0);
uniform float disc_radius = 0.034;
#include "res://src/Engine/level/environment/dynamic/dynamic_cloud_density.gdshaderinc"
#include "res://src/Engine/level/environment/dynamic/dynamic_cloud_layers.gdshaderinc"

float volume_cover(vec3 origin, vec3 dir) {
	if (abs(dir.y) < 0.001) {
		return 0.0;
	}
	float a = (CLOUD_BASE - origin.y) / dir.y;
	float b = (CLOUD_BASE + CLOUD_DEPTH - origin.y) / dir.y;
	float entry = max(min(a, b), 0.0);
	float exit_distance = min(max(a, b), CLOUD_DISTANCE);
	if (exit_distance <= entry) {
		return 0.0;
	}
	float step_length = (exit_distance - entry) / float(CLOUD_STEPS);
	float transmission = 1.0;
	for (int i = 0; i < CLOUD_STEPS; i++) {
		vec3 position = origin + dir * (entry + (float(i) + 0.5) * step_length);
		float density = volume_density(position);
		if (density > 0.001) {
			transmission *= exp(-density * step_length * CLOUD_EXTINCTION);
			if (transmission < 0.01) {
				break;
			}
		}
	}
	return (1.0 - transmission) * smoothstep(0.0, 0.035, abs(dir.y));
}

float layer_cover(vec3 origin, vec3 dir) {
	if (dir.y <= 0.0) {
		return 0.0;
	}
	float layer_distance = (CLOUD_LAYER_ALTITUDE - origin.y) / dir.y;
	if (layer_distance <= 0.0) {
		return 0.0;
	}
	float horizon_fade = smoothstep(0.0, 0.16, dir.y);
	float a = cloud_layer_opacity(cloud_layer_noise(cloud_layer_uv(origin + dir * layer_distance))) * horizon_fade;
	vec2 drift = cloud_offset * 0.004;
	vec3 cirrus_position = origin + dir * ((CLOUD_LAYER_ALTITUDE * 1.8 - origin.y) / dir.y);
	vec2 p2 = cirrus_position.xz / CLOUD_LAYER_ALTITUDE * cloud_height * 0.55 * cloud_scale;
	vec2 uv2 = p2 * vec2(0.55, 1.7) + drift * 1.8 + vec2(0.31, 0.77);
	float cirrus = smoothstep(0.58, 0.86, textureLod(cloud_shape, uv2, 0.0).r) * cirrus_amount * 0.45 * horizon_fade;
	cirrus *= 1.0 - overcast;
	return a + cirrus * (1.0 - a);
}

void fragment() {
	vec3 sun = normalize(vec3(sun_engine.x, sun_engine.z, sun_engine.y));
	vec3 axis = abs(sun.y) > 0.99 ? vec3(0.0, 0.0, 1.0) : vec3(0.0, 1.0, 0.0);
	vec3 right = normalize(cross(axis, sun));
	vec3 up = cross(sun, right);
	vec2 local = (UV * 2.0 - 1.0) * disc_radius;
	vec3 dir = normalize(sun + right * local.x + up * local.y);
	float cover = volumetric_clouds ? volume_cover(view_origin, dir) : layer_cover(view_origin, dir);
	COLOR = vec4(vec3(1.0 - clamp(cover, 0.0, 1.0)), 1.0);
}
