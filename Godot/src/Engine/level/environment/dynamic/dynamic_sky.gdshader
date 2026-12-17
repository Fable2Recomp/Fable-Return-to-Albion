shader_type sky;
render_mode use_quarter_res_pass, use_half_res_pass, disable_fog;

#include "res://src/Engine/level/environment/sky_dome.gdshaderinc"

uniform sampler2D in_scatter_lut : hint_default_black, filter_linear, repeat_disable;
uniform vec3 beta_rayleigh = vec3(0.001, 0.0015, 0.004);
uniform vec3 beta_mie = vec3(0.0056, 0.0064, 0.0105);
uniform vec3 sun_engine = vec3(1.0, 0.0, 0.0);
uniform float horizon_distance = 1900.0;
uniform bool cubemap_fable_dome = true;

global uniform float dynamic_sky_time;
global uniform vec4 dynamic_sky_lightning;
uniform vec3 moon_dir_world = vec3(-0.6, 0.3, -0.5);
uniform float moon_phase_offset = 0.0;
uniform float moon_phase = -1.0;

uniform vec3 colour_zenith : source_color = vec3(0.42, 0.56, 0.76);
uniform vec3 colour_horizon : source_color = vec3(0.78, 0.72, 0.64);
uniform vec3 colour_sunset : source_color = vec3(1.0, 0.52, 0.30);
uniform vec3 colour_night : source_color = vec3(0.045, 0.09, 0.22);
uniform vec3 colour_ground : source_color = vec3(0.30, 0.29, 0.28);
uniform float exposure = 1.0;
uniform float haze = 0.40;
uniform float dream = 0.60;

uniform vec3 sun_colour : source_color = vec3(1.0, 0.94, 0.82);
uniform float sun_intensity = 1.0;
uniform float sun_size = 0.025;
uniform float sun_glow = 1.0;

uniform vec3 moon_colour : source_color = vec3(0.86, 0.90, 1.0);
uniform float moon_brightness = 1.0;
uniform float moon_size = 0.035;
uniform bool moon_use_texture = false;
uniform sampler2D moon_texture : hint_default_black, source_color, filter_linear_mipmap, repeat_enable;

uniform float star_brightness = 1.0;
uniform float star_density = 0.28;
uniform bool star_use_texture = false;
uniform sampler2D star_texture : hint_default_black, filter_linear_mipmap, repeat_enable;
uniform float star_rotation = 0.0;
uniform float star_glow = 1.0;
uniform float aurora_strength = 0.0;
uniform float nebula_strength = 0.18;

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
uniform float cloud_speed = 1.0;
uniform float cloud_time = 0.0;
uniform vec2 cloud_offset = vec2(0.0);
uniform float cloud_motion_multiplier = 1.0;
uniform vec2 wind_dir = vec2(1.0, 0.25);
uniform float cirrus_amount = 0.35;
uniform vec3 cloud_colour : source_color = vec3(1.0, 0.98, 0.96);
uniform vec3 cloud_shadow_colour : source_color = vec3(0.62, 0.64, 0.72);

uniform float overcast = 0.0;
uniform float storm = 0.0;
uniform float snow = 0.0;
uniform float fog_haze = 0.0;

const vec3 LUMA = vec3(0.299, 0.587, 0.114);

vec3 sun_world() {
	return normalize(vec3(sun_engine.x, sun_engine.z, sun_engine.y));
}

float hash12(vec2 p) {
	vec3 p3 = fract(vec3(p.xyx) * 0.1031);
	p3 += dot(p3, p3.yzx + 33.33);
	return fract((p3.x + p3.y) * p3.z);
}

vec2 hash22(vec2 p) {
	vec3 p3 = fract(vec3(p.xyx) * vec3(0.1031, 0.1030, 0.0973));
	p3 += dot(p3, p3.yzx + 33.33);
	return fract((p3.xx + p3.yz) * p3.zy);
}

float daylight(vec3 sun) {
	return smoothstep(-0.14, 0.10, sun.y);
}

vec3 moon_world(vec3 sun) {
	vec3 moon = normalize(moon_dir_world);
	float lift = (1.0 - smoothstep(0.0, 0.2, moon.y)) * (1.0 - daylight(sun));
	moon.y = mix(moon.y, max(moon.y, -sun.y), lift);
	return normalize(moon);
}

float sun_low(vec3 sun) {
	return (1.0 - smoothstep(0.02, 0.40, sun.y)) * smoothstep(-0.30, -0.06, sun.y);
}

float horizon_band(float up, float width) {
	return exp(-max(up, 0.0) / max(width, 0.02));
}

vec3 sky_gradient(vec3 dir, vec3 sun, float day) {
	if (cubemap_fable_dome) {
		return fable_sky_inscatter(vec3(dir.x, dir.z, dir.y), sun_engine, in_scatter_lut,
			beta_rayleigh, beta_mie, horizon_distance);
	}
	float up = dir.y;
	float band = horizon_band(up, haze * 0.5 + fog_haze * 0.6);
	vec3 col = mix(colour_zenith, colour_horizon, band);

	vec2 flat_dir = normalize(dir.xz + vec2(1e-4, 0.0));
	vec2 flat_sun = normalize(sun.xz + vec2(1e-4, 0.0));
	float toward = dot(flat_dir, flat_sun) * 0.5 + 0.5;
	float warm = sun_low(sun) * band * (toward * toward);
	col = mix(col, colour_sunset, warm);

	vec3 night = colour_night * (1.0 + band * 0.9);
	col = mix(night, col, day);

	float grey = mix(1.0, 0.72, overcast) * mix(1.0, 0.80, storm);
	col = mix(col * grey, vec3(dot(col, LUMA)) * grey, overcast * 0.55 + snow * 0.25);
	col = mix(col, col * vec3(0.94, 0.97, 1.04), snow);

	col = mix(col, colour_ground * mix(night, vec3(1.0), day) * 0.9,
		1.0 - smoothstep(-0.12, 0.0, up));

	col += dream * band * colour_horizon * 0.45 * day * (1.0 - overcast * 0.7);
	col = mix(col, vec3(dot(col, LUMA)), dream * 0.12);
	return col;
}

float cloud_scene_energy() {
	if (!cubemap_fable_dome) { return 1.0; }
	vec3 zenith = fable_sky_inscatter(vec3(0.0, 0.0, 1.0), sun_engine, in_scatter_lut,
		beta_rayleigh, beta_mie, horizon_distance);
	return max(dot(zenith, LUMA), 0.0);
}

vec3 cloud_light_tint(vec3 colour) {
	return cubemap_fable_dome ? colour / max(dot(colour, LUMA), 0.0001) : colour;
}

vec3 sun_terms(vec3 dir, vec3 sun, float day, float cloud_cover) {
	float cos_s = dot(dir, sun);
	float low = sun_low(sun);
	vec3 tint = mix(sun_colour, colour_sunset, low * 0.8);
	float clear = 1.0 - cloud_cover;

	float g = max(cos_s, 0.0);
	float g2 = g * g;
	float g4 = g2 * g2;
	float g8 = g4 * g4;
	float g32 = g8 * g8 * g8 * g8;
	float halo = (g8 * 0.22 + g32 * 0.45) * sun_glow * (1.0 + dream * 0.8);
	halo *= mix(1.0, 0.35, overcast);

	float disc = smoothstep(cos(sun_size * 1.35), cos(sun_size), cos_s);
	float corona = pow(max(cos_s, 0.0), 180.0) * 2.5 * clear;
	float above = smoothstep(-sun_size, 0.0, sun.y);
	disc *= above;

	vec3 halo_light = cubemap_fable_dome
		? cloud_light_tint(tint) * cloud_scene_energy() : tint * sun_intensity;
	return halo_light * (halo + corona * above) * day + tint * (disc * clear * sun_intensity * 15.0 * above);
}

float sun_disc_visibility(float transmission) {
	float t = clamp(transmission, 0.0, 1.0);
	return t * t * t;
}

vec3 sun_disc_terms(vec3 dir, vec3 sun) {
	float cos_s = dot(dir, sun);
	float disc = smoothstep(cos(sun_size * 1.35), cos(sun_size), cos_s);
	float corona = pow(max(cos_s, 0.0), 180.0) * 2.5;
	float above = smoothstep(-sun_size, 0.0, sun.y);
	vec3 tint = mix(sun_colour, colour_sunset, sun_low(sun) * 0.8);
	return tint * ((disc * 15.0) + corona) * (above * above * sun_intensity);
}

vec3 sun_through_cloud(vec3 dir, vec3 sun, float day, float cover) {
	if (cover <= 0.001) {
		return vec3(0.0);
	}
	float transmission = 1.0 - cover;
	float spread = mix(0.05, 0.22, cover);
	float angle = acos(clamp(dot(dir, sun), -1.0, 1.0));
	float corona = exp(-(angle * angle) / (spread * spread));
	float above = smoothstep(-sun_size, 0.0, sun.y);
	vec3 tint = mix(sun_colour, colour_sunset, sun_low(sun) * 0.8);
	vec3 light = cubemap_fable_dome
		? cloud_light_tint(tint) * cloud_scene_energy() : tint * sun_intensity;
	float strength = cover * sqrt(transmission) * (1.0 - overcast * 0.7) * (1.0 - storm * 0.6);
	float veil_size = sun_size * mix(2.2, 4.0, cover);
	float veil = exp(-(angle * angle) / (veil_size * veil_size));
	float veiled = transmission * (1.0 - sun_disc_visibility(transmission)) * (1.0 - storm * 0.6);
	return light * (corona * strength * 0.9 + veil * veiled * 0.6) * day * above;
}

float moon_illumination(vec3 sun, vec3 moon) {
	return moon_phase >= 0.0 ? 0.5 - 0.5 * cos(fract(moon_phase) * TAU)
		: clamp(0.5 - 0.5 * dot(sun, moon), 0.0, 1.0);
}

vec3 moon_terms(vec3 dir, vec3 moon, vec3 sun, float day) {
	float cos_m = dot(dir, moon);
	float night = 1.0 - day;
	if (moon.y < -moon_size || night <= 0.001) {
		return vec3(0.0);
	}

	float g = max(cos_m, 0.0);
	float g4 = g * g * g * g;
	float g16 = g4 * g4 * g4 * g4;
	float glow = g16 * g16 * 0.10 * moon_brightness * moon_illumination(sun, moon);

	vec3 col = moon_colour * glow;

	float edge = cos(moon_size);
	if (cos_m > edge * 0.999) {
		vec3 axis = abs(moon.y) > 0.99 ? vec3(0.0, 0.0, 1.0) : vec3(0.0, 1.0, 0.0);
		vec3 right = normalize(cross(axis, moon));
		vec3 up = cross(moon, right);
		vec3 p = dir - moon * cos_m;
		vec2 local = vec2(dot(p, right), dot(p, up)) / sin(moon_size);
		float r2 = dot(local, local);
		float inside = 1.0 - smoothstep(0.92, 1.0, r2);
		if (inside > 0.0) {
			float z = sqrt(max(1.0 - r2, 0.0));
			vec3 n = right * local.x + up * local.y - moon * z;
			vec3 lit_dir = normalize(sun - moon * moon_phase_offset);
			if (moon_phase >= 0.0) {
				float phase_angle = fract(moon_phase) * TAU;
				lit_dir = right * sin(phase_angle) + moon * cos(phase_angle);
			}
			float lambert = max(dot(n, lit_dir), 0.0);
			float earthshine = 0.04;
			vec3 albedo = vec3(1.0);
			if (moon_use_texture) {
				vec2 uv = vec2(atan(local.x, z) / TAU + 0.5, acos(clamp(local.y, -1.0, 1.0)) / PI);
				albedo = textureLod(moon_texture, uv, 0.0).rgb * 1.6;
			}
			float face = (lambert + earthshine) * moon_brightness * 0.9;
			col = mix(col, moon_colour * albedo * face, inside);
		}
	}

	return col * night;
}

vec3 nebula_terms(vec3 dir, vec3 moon, vec3 sun, float day) {
	if (nebula_strength <= 0.001 || day >= 0.99 || dir.y <= 0.02) {
		return vec3(0.0);
	}
	vec3 centre = normalize(vec3(0.38, 0.66, -0.65));
	float facing = dot(dir, centre);
	if (facing <= 0.25) { return vec3(0.0); }
	vec3 right = normalize(cross(centre, vec3(0.0, 1.0, 0.0)));
	vec3 up = cross(right, centre);
	vec2 p = vec2(dot(dir, right), dot(dir, up)) / facing;
	p = mat2(vec2(0.8, -0.6), vec2(0.6, 0.8)) * p;
	vec2 warp = vec2(textureLod(cloud_shape, p * 0.18 + vec2(0.37, 0.11), 0.0).r,
		textureLod(cloud_shape, p * 0.18 + vec2(0.71, 0.53), 0.0).r) - 0.5;
	vec2 q = p + warp * 0.65;
	float shape = textureLod(cloud_shape, q * vec2(0.30, 0.75) + vec2(0.10, 0.40), 0.0).r;
	float filaments = textureLod(cloud_shape, q * 1.7 + vec2(0.57, 0.21), 0.0).r;
	float detail = textureLod(cloud_detail, q * 2.8 + vec2(0.31, 0.71), 0.0).r;
	vec2 spread = q * vec2(0.65, 1.8);
	float envelope = exp(-dot(spread, spread) * 2.0);
	float dust = smoothstep(0.25, 0.75, filaments);
	float wisps = pow(max(shape - 0.18, 0.0), 1.4) * (0.35 + detail * 0.65) * (1.0 - dust * 0.7);
	vec3 colour = mix(vec3(0.38, 0.16, 0.58), vec3(0.14, 0.32, 0.38),
		clamp(0.5 + q.x * 0.28 + warp.y * 0.5, 0.0, 1.0));
	colour = mix(colour, vec3(0.62, 0.18, 0.32), smoothstep(0.55, 0.80, filaments) * 0.3);
	float moonlight = moon_illumination(sun, moon) * smoothstep(-0.05, 0.20, moon.y);
	float fade = pow(1.0 - day, 3.0) * smoothstep(0.02, 0.25, dir.y)
		* smoothstep(0.25, 0.50, facing) * (1.0 - moonlight * 0.7);
	return colour * wisps * envelope * fade * nebula_strength;
}

vec3 star_terms(vec3 dir, float day, float cloud_cover) {
	float night = 1.0 - day;
	if (night <= 0.001 || dir.y < -0.05) {
		return vec3(0.0);
	}

	float fade = night * (1.0 - cloud_cover) * star_brightness * smoothstep(-0.05, 0.15, dir.y);

	if (star_use_texture) {
		float c = cos(star_rotation);
		float s = sin(star_rotation);
		vec3 d = vec3(dir.x * c - dir.z * s, dir.y, dir.x * s + dir.z * c);
		vec2 uv = vec2(atan(d.x, -d.z) / TAU + 0.5, acos(clamp(d.y, -1.0, 1.0)) / PI);
		vec3 stars = textureLod(star_texture, uv, 0.0).rgb;
		vec2 texel = 1.0 / vec2(textureSize(star_texture, 0));
		vec3 halo = vec3(0.0);
		for (int i = 0; i < 12; i++) {
			float angle = float(i) * 2.399963;
			float radius = sqrt((float(i) + 0.5) / 12.0) * 4.0;
			vec3 sample_star = textureLod(star_texture, uv + vec2(cos(angle), sin(angle)) * texel * radius, 0.0).rgb;
			float bright = max(max(sample_star.r, sample_star.g), sample_star.b);
			halo += sample_star * smoothstep(0.65, 1.5, bright) * exp(-radius * 0.5) / 12.0;
		}
		float twinkle = 0.94 + 0.06 * sin(cloud_time * 1.2 + d.x * 283.0 + d.z * 417.0);
		return (stars * 0.55 * twinkle + halo * star_glow * 5.0) * fade;
	}

	vec2 sph = vec2(atan(dir.z, dir.x), asin(clamp(dir.y, -1.0, 1.0)));
	vec2 grid = sph * vec2(70.0, 70.0);
	vec2 cell = floor(grid);
	vec2 f = fract(grid);
	vec2 h = hash22(cell);
	float present = step(1.0 - star_density, hash12(cell + 7.1));
	vec2 centre = 0.2 + h * 0.6;
	float d = length(f - centre);
	float size = hash12(cell + 19.8);
	float bright = smoothstep(0.88, 1.0, h.y);
	float radius = mix(0.035, 0.11, size * size) + bright * 0.025;
	float twinkle = 0.86 + 0.14 * sin(dynamic_sky_time * (1.2 + h.x * 2.0) + h.y * TAU);
	float star = 1.0 - smoothstep(0.0, radius, d);
	vec3 tint = mix(vec3(0.55, 0.72, 1.0), vec3(1.0, 0.96, 0.90), smoothstep(0.0, 0.55, h.x));
	tint = mix(tint, vec3(1.0, 0.62, 0.38), smoothstep(0.65, 1.0, h.x));
	float glow_radius = radius * 2.5;
	float glow = exp(-d * d / (glow_radius * glow_radius)) * (0.025 + bright * 0.28) * star_glow;
	return tint * present * (star * (0.35 + size * 0.65 + bright * 1.8) + glow) * twinkle * fade;
}

#include "res://src/Engine/level/environment/dynamic/dynamic_cloud_layers.gdshaderinc"

vec4 cloud_layers(vec3 origin, vec3 dir, vec3 sun, vec3 moon, float day) {
	if (dir.y <= 0.0) {
		return vec4(0.0);
	}

    float layer_distance = (CLOUD_LAYER_ALTITUDE - origin.y) / dir.y;
    if (layer_distance <= 0.0) { return vec4(0.0); }
    float horizon_fade = smoothstep(0.0, 0.16, dir.y);
    vec2 drift = cloud_offset * 0.004;
    vec2 uv = cloud_layer_uv(origin + dir * layer_distance);
    float n = cloud_layer_noise(uv);
    float a = cloud_layer_opacity(n);

	vec2 sun_flat = sun.xz;
	float sun_len = length(sun_flat);
	vec2 to_sun = sun_len > 1e-3 ? sun_flat / sun_len : vec2(0.0);
	float n_sun = textureLod(cloud_shape, uv + to_sun * 0.012 * cloud_scale * (1.0 - abs(sun.y)), 0.0).r;
	float lit = clamp((n - n_sun) * 3.0 + 0.55, 0.0, 1.0);
	lit = mix(lit, 0.5, overcast * 0.7);

	float low = sun_low(sun);
	vec3 light_tint = cloud_light_tint(mix(sun_colour, colour_sunset, low * 0.9));
	vec3 moon_tint = moon_colour * 0.08 * moon_brightness * moon_illumination(sun, moon) * smoothstep(-0.1, 0.2, moon.y);
	vec3 day_light = mix(cloud_shadow_colour, cloud_colour, lit) * light_tint;
	vec3 night_light = mix(cloud_shadow_colour * 0.08, cloud_shadow_colour * 0.25, lit) *
		vec3(0.55, 0.72, 1.0) + moon_tint;
	vec3 col = mix(night_light, day_light, day);

	float edge = a * (1.0 - a) * 4.0;
	float toward = max(dot(dir, sun), 0.0);
	float t4 = toward * toward * toward * toward;
	col += light_tint * edge * t4 * t4 * 0.95 * day * (1.0 - overcast);

	col *= mix(1.0, 0.55, overcast) * mix(1.0, 0.45, storm);
	col = mix(col, vec3(dot(col, LUMA)) * vec3(0.96, 0.98, 1.02), snow * 0.6 + overcast * 0.3);

	vec2 lf = dynamic_sky_lightning.xz;
	float ll = length(lf);
	vec2 flash_dir = ll > 1e-3 ? lf / ll : vec2(0.0, 1.0);
	float toward_flash = dot(normalize(dir.xz + vec2(1e-4, 0.0)), flash_dir) * 0.5 + 0.5;
	float flash = dynamic_sky_lightning.w * (toward_flash * toward_flash * toward_flash) * (0.35 + a);
	col += vec3(0.85, 0.88, 1.0) * flash;

	a *= horizon_fade;

	vec3 cirrus_position = origin + dir * ((CLOUD_LAYER_ALTITUDE * 1.8 - origin.y) / dir.y);
    vec2 p2 = cirrus_position.xz / CLOUD_LAYER_ALTITUDE * cloud_height * 0.55 * cloud_scale;
	vec2 uv2 = p2 * vec2(0.55, 1.7) + drift * 1.8 + vec2(0.31, 0.77);
	float wisp = textureLod(cloud_shape, uv2, 0.0).r;
	float cirrus = smoothstep(0.58, 0.86, wisp) * cirrus_amount * 0.45 * horizon_fade;
	cirrus *= 1.0 - overcast;
	vec3 cirrus_col = mix(cloud_colour, light_tint, 0.6) * mix(0.12, 1.0, day);
	cirrus_col += vec3(0.85, 0.88, 1.0) * flash * 0.5;

	float out_a = a + cirrus * (1.0 - a);
	vec3 out_rgb = (col * a + cirrus_col * cirrus * (1.0 - a));
	return vec4(out_rgb * cloud_scene_energy(), out_a);
}

#include "res://src/Engine/level/environment/dynamic/dynamic_cloud_density.gdshaderinc"

float volume_light(vec3 position, vec3 light_dir) {
	float optical_depth = 0.0;
	float step_length = 85.0;
	for (int j = 0; j < 5; j++) {
		position += light_dir * step_length;
		optical_depth += volume_density(position) * step_length * CLOUD_EXTINCTION;
		step_length *= 1.65;
	}
	return exp(-optical_depth);
}

float cloud_phase(float cosine, float g) {
	return (1.0 - g * g) / (4.0 * PI * pow(max(1.0 + g * g - 2.0 * g * cosine, 0.001), 1.5));
}

vec4 cloud_volume(vec3 origin, vec3 dir, vec3 sun, vec3 moon, float day) {
	if (abs(dir.y) < 0.001) {
		return vec4(0.0);
	}
	float a = (CLOUD_BASE - origin.y) / dir.y;
	float b = (CLOUD_BASE + CLOUD_DEPTH - origin.y) / dir.y;
	float entry = max(min(a, b), 0.0);
	float exit_distance = min(max(a, b), CLOUD_DISTANCE);
	if (exit_distance <= entry) {
		return vec4(0.0);
	}

	float step_length = (exit_distance - entry) / float(CLOUD_STEPS);
	vec3 light_dir = day >= 0.5 ? sun : moon;
	vec3 warm = mix(sun_colour, colour_sunset, sun_low(sun) * 0.9);
	vec3 direct = mix(moon_colour * moon_brightness * moon_illumination(sun, moon) * 0.16, warm * sun_intensity, day);
	vec3 ambient = mix(vec3(0.03, 0.045, 0.075), cloud_shadow_colour * 0.42, day);
	float energy = cloud_scene_energy();
	if (cubemap_fable_dome) {
		direct = cloud_light_tint(mix(moon_colour, warm, day)) * energy;
		ambient = cloud_shadow_colour * (0.42 * energy);
	}
	vec3 distant_sky = sky_gradient(dir, sun, day);
	float cosine = dot(dir, light_dir);
	float phase = mix(cloud_phase(cosine, -0.2), cloud_phase(cosine, 0.65), 0.8) * 4.0 * PI;
	vec3 radiance = vec3(0.0);
	float transmission = 1.0;
	for (int i = 0; i < CLOUD_STEPS; i++) {
		float distance_to_sample = entry + (float(i) + 0.5) * step_length;
		vec3 position = origin + dir * distance_to_sample;
		float density = volume_density(position);
		if (density > 0.001) {
			float shadow = volume_light(position, light_dir);
			float absorbed = 1.0 - exp(-density * step_length * CLOUD_EXTINCTION);
			float height = clamp((position.y - CLOUD_BASE) / CLOUD_DEPTH, 0.0, 1.0);
			float multiple_scatter = 0.28 * sqrt(shadow) + 0.12;
			float powder = 1.0 - exp(-density * 4.0);
			vec3 light = ambient * mix(0.45, 1.3, height) +
				direct * cloud_colour * (shadow * (0.55 + phase * 0.18) + multiple_scatter) *
				mix(0.85, 1.15, powder);
			float lining = cloud_phase(cosine, 0.9) * 4.0 * PI * (1.0 - powder) * shadow * day;
			light += direct * cloud_colour * lining * 0.02;
			light *= mix(1.0, 0.8, overcast) * mix(1.0, 0.7, storm);
			light = mix(light, vec3(dot(light, LUMA)) * vec3(0.96, 0.98, 1.02), snow * 0.6);
			vec2 flash_dir = normalize(dynamic_sky_lightning.xz + vec2(0.0001));
			float toward_flash = dot(normalize(dir.xz + vec2(0.0001)), flash_dir) * 0.5 + 0.5;
			light += vec3(0.85, 0.88, 1.0) * dynamic_sky_lightning.w * pow(toward_flash, 3.0) * energy;
			float aerial = 1.0 - exp(-distance_to_sample * 0.000055);
			light = mix(light, distant_sky, aerial);
			radiance += transmission * absorbed * light;
			transmission *= 1.0 - absorbed;
			if (transmission < 0.01) {
				break;
			}
		}
	}
	float horizon_fade = smoothstep(0.0, 0.035, abs(dir.y));
	return vec4(radiance * horizon_fade, (1.0 - transmission) * horizon_fade);
}

vec3 lightning_bolt(vec3 dir) {
	float flash = dynamic_sky_lightning.w;
	if (flash <= 0.001 || dir.y <= 0.01 || dir.y >= 0.35) { return vec3(0.0); }
	vec2 strike = normalize(dynamic_sky_lightning.xz + vec2(0.0001));
	vec2 horizontal = normalize(dir.xz + vec2(0.0001));
	if (dot(horizontal, strike) < 0.97) { return vec3(0.0); }
	float x = horizontal.x * strike.y - horizontal.y * strike.x;
	float y = dir.y / 0.35;
	float seed = dot(strike, vec2(19.7, 43.1));
	float segment = y * 20.0;
	float cell = floor(segment);
	float bend = mix(hash12(vec2(cell, seed)), hash12(vec2(cell + 1.0, seed)), fract(segment)) - 0.5;
	float center = bend * 0.025 + sin(y * 7.0 + seed) * 0.012;
	float distance_to_bolt = abs(x - center);
	float fork = abs(x - center - (0.6 - y) * 0.16);
	if (y > 0.24 && y < 0.6) distance_to_bolt = min(distance_to_bolt, fork * 1.5);
	float core = exp(-distance_to_bolt * 1800.0);
	float halo = exp(-distance_to_bolt * 170.0) * 0.3;
	float ends = smoothstep(0.02, 0.12, y) * (1.0 - smoothstep(0.8, 1.0, y));
	return vec3(0.7, 0.8, 1.0) * (core * 4.0 + halo) * ends * flash;
}

#include "res://src/Engine/level/environment/dynamic/dynamic_aurora.gdshaderinc"

void sky() {
	vec3 dir = normalize(EYEDIR);
	vec3 sun = sun_world();

	if (AT_CUBEMAP_PASS && cubemap_fable_dome) {
		if (AT_QUARTER_RES_PASS || AT_HALF_RES_PASS) {
			COLOR = vec3(0.0);
			ALPHA = 0.0;
		} else {
			COLOR = fable_sky_inscatter(
				vec3(dir.x, dir.z, dir.y),
				sun_engine,
				in_scatter_lut,
				beta_rayleigh,
				beta_mie,
				horizon_distance);
		}
	} else {
		vec3 moon = moon_world(sun);
		float day = daylight(sun);

		if (AT_QUARTER_RES_PASS) {
			vec4 c = vec4(0.0);
			if (!volumetric_clouds) {
				c = cloud_layers(POSITION, dir, sun, moon, day);
			}
			COLOR = c.rgb;
			ALPHA = c.a;
		} else if (AT_HALF_RES_PASS) {
			vec4 c = vec4(0.0);
			if (volumetric_clouds) {
				c = cloud_volume(POSITION, dir, sun, moon, day);
			}
			COLOR = c.rgb;
			ALPHA = c.a;
		} else {
			vec4 clouds = volumetric_clouds ? HALF_RES_COLOR : QUARTER_RES_COLOR;
			float cover = clamp(clouds.a, 0.0, 1.0);

			vec3 col = sky_gradient(dir, sun, day);
			float moon_mask = smoothstep(cos(moon_size * 1.02), cos(moon_size * 0.98), dot(dir, moon));
			col += nebula_terms(dir, moon, sun, day) * (1.0 - moon_mask);
			col += star_terms(dir, day, 0.0) * (1.0 - moon_mask);
			col += moon_terms(dir, moon, sun, day);
			col += sun_terms(dir, sun, day, 1.0);
			col += aurora_terms(dir, day) * (1.0 - moon_mask);

			col = col * (1.0 - cover) + clouds.rgb;
			col += sun_disc_terms(dir, sun) * sun_disc_visibility(1.0 - cover);
			col += sun_through_cloud(dir, sun, day, cover);
			col += lightning_bolt(dir);

			if (!cubemap_fable_dome) {
				float band = horizon_band(dir.y, 0.10 + fog_haze * 0.5);
				vec3 fog_col = mix(colour_horizon, vec3(dot(colour_horizon, LUMA)), 0.5) *
					mix(colour_night * 4.0, vec3(1.0), day);
				col = mix(col, fog_col * mix(1.0, 0.7, overcast), band * fog_haze * 0.85);
			}

			col += vec3(0.85, 0.88, 1.0) * dynamic_sky_lightning.w * 0.08 * cloud_scene_energy();

			COLOR = col * exposure;
		}
	}
}
