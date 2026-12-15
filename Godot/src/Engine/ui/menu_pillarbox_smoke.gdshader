shader_type canvas_item;

// -1.0 = left bar (top-left Good Blue smoke), +1.0 = right bar (bottom-right Evil Red smoke)
uniform float bar_side = -1.0;
uniform float bar_fraction : hint_range(0.0, 0.45) = 0.25;

uniform vec4 blue_smoke_color : source_color = vec4(0.12, 0.40, 0.85, 1.0);
uniform vec4 blue_light_core  : source_color = vec4(0.40, 0.75, 1.00, 1.0);
uniform float blue_light_radius : hint_range(0.2, 2.0) = 0.95;
uniform float blue_intensity : hint_range(0.5, 3.0) = 1.35;

uniform vec4 red_smoke_color  : source_color = vec4(0.85, 0.12, 0.25, 1.0);
uniform vec4 red_light_core   : source_color = vec4(1.00, 0.40, 0.45, 1.0);
uniform float red_light_radius : hint_range(0.2, 2.0) = 0.95;
uniform float red_intensity : hint_range(0.5, 3.0) = 1.35;

uniform vec4 void_color : source_color = vec4(0.0, 0.0, 0.0, 1.0);
uniform vec4 seam_tint  : source_color = vec4(0.18, 0.14, 0.06, 1.0);

global uniform float fable_emission_boost = 1.0;

uniform sampler2D noise_texture : hint_default_black, repeat_enable, filter_linear;
uniform float flow_speed : hint_range(0.005, 0.15) = 0.02;
uniform float distortion_intensity : hint_range(0.0, 1.0) = 0.5;

void fragment() {
	float aspect = (SCREEN_PIXEL_SIZE.x > 0.0 && SCREEN_PIXEL_SIZE.y > 0.0)
		? (SCREEN_PIXEL_SIZE.y / SCREEN_PIXEL_SIZE.x)
		: 1.777778;

	// Use SCREEN_UV scaled by physical screen aspect so smoke plumes stay isotropic and locked
	// to the physical screen corners across 21:9, 32:9, and any menu aspect lock.
	vec2 base_uv = vec2(SCREEN_UV.x * aspect, SCREEN_UV.y);

	vec2 flow_a = vec2(TIME * flow_speed * 0.6, TIME * flow_speed * 0.4);
	vec2 flow_b = vec2(-TIME * flow_speed * 0.35, TIME * flow_speed * 0.55);
	vec2 flow_c = vec2(TIME * flow_speed * 0.2, -TIME * flow_speed * 0.3);

	float warp_x = texture(noise_texture, base_uv + flow_a).r;
	float warp_y = texture(noise_texture, base_uv + flow_b).r;
	vec2 warped_uv = base_uv + vec2(warp_x - 0.5, warp_y - 0.5) * distortion_intensity;

	float smoke1 = texture(noise_texture, warped_uv + flow_c).r;
	float smoke2 = texture(noise_texture, (warped_uv * 1.55) - flow_a).r;
	float raw_density = (smoke1 * 0.6) + (smoke2 * 0.4);
	float smoke_density = smoothstep(0.26, 0.72, raw_density);

	bool is_left = bar_side < 0.0;
	vec2 corner_uv = is_left ? SCREEN_UV : (vec2(1.0) - SCREEN_UV);
	vec2 corner_offset = vec2(corner_uv.x * aspect * 0.65, corner_uv.y);
	float dist = length(corner_offset);

	float radius = is_left ? blue_light_radius : red_light_radius;
	float intensity = is_left ? blue_intensity : red_intensity;
	vec3 smoke_col = is_left ? blue_smoke_color.rgb : red_smoke_color.rgb;
	vec3 core_col = is_left ? blue_light_core.rgb : red_light_core.rgb;

	float boost = max(fable_emission_boost, 1.0);
	float factor = clamp(1.0 - (dist / max(radius, 0.001)), 0.0, 1.0);
	factor = smoothstep(0.0, 1.0, factor);

	vec3 lit = mix(smoke_col, core_col * boost, pow(factor, 1.8));
	vec3 smoke_illumination = lit * (factor * intensity);

	// Feather smoke away from the inner menu seam and draw a subtle dark-gold hairline at the border.
	float inner_dist = is_left ? (1.0 - UV.x) : UV.x;
	float seam_fade = smoothstep(0.0, 0.22, inner_dist);
	float seam_px = (2.0 * SCREEN_PIXEL_SIZE.x) / max(bar_fraction, 0.001);
	float seam_line = (1.0 - smoothstep(0.0, max(seam_px, 0.002), inner_dist)) * 0.65;

	float final_alpha = smoke_density * clamp(factor * intensity, 0.0, 1.0) * seam_fade;
	vec3 col = mix(void_color.rgb, smoke_illumination, final_alpha) + (seam_tint.rgb * seam_line);
	COLOR = vec4(max(col, vec3(0.0)), 1.0);
}
