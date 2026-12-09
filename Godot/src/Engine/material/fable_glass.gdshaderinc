// Remastered Fable Glass & Window Optical Helpers (Modern Forward+ / Mobile).
// Strictly zero-screen-copy (no hint_screen_texture so depth_prepass_alpha cutouts behind
// windows and flasks stay visible), DXIL-safe (zero discard;, zero implicit derivatives in
// branches, zero dynamic indexing), and Scene-Referred HDR compliant (unclamped radiance,
// zero fable_emission_boost multiplier on Fresnel/specular reflections).

uniform bool is_glass = false;
global uniform int fable_glass_quality;

// Branchless Schlick dielectric Fresnel reflectance.
float fable_glass_fresnel(float ndotv, float f0) {
    float one_minus = clamp(1.0 - ndotv, 0.0, 1.0);
    float p2 = one_minus * one_minus;
    return f0 + ((1.0 - f0) * p2 * p2 * one_minus);
}

// Procedural antique hand-blown cylinder/crown glass wave normal perturbation in view space.
// Zero texture taps; world-space ripples deform reflections & GGX glints naturally as the
// camera moves and smoothly fade to flat beyond 12..22 m so distant panes never shimmer.
vec3 fable_glass_antique_wave_normal(
    vec3 world_pos,
    vec3 mapped_view,
    vec3 tangent_v,
    vec3 binormal_v,
    float dist_sq,
    float pane_mask,
    bool high_harmonic)
{
    float fade = (1.0 - smoothstep(144.0, 484.0, dist_sq)) * pane_mask;
    float p1 = (world_pos.x * 4.3) + (world_pos.z * 3.7) + (world_pos.y * 1.15);
    float p2 = (world_pos.x * -2.9) + (world_pos.z * 4.1) + (world_pos.y * 1.85);
    vec2 slope = vec2(
        (sin(p1) * 0.65) + (cos(p2) * 0.35),
        (cos((p1 * 0.8) + 1.1) * 0.55) - (sin(p2 * 0.7) * 0.45));
    if (high_harmonic) {
        float p3 = (world_pos.x * 9.5) - (world_pos.z * 8.2) + (world_pos.y * 3.4);
        slope += vec2(sin(p3), cos(p3 + 0.7)) * 0.28;
    }

    vec2 perturb = slope * (0.042 * fade);
    vec3 raw_n = mapped_view + (tangent_v * perturb.x) + (binormal_v * perturb.y);
    float len2 = dot(raw_n, raw_n);
    return len2 > 1e-8 ? (raw_n * inversesqrt(len2)) : mapped_view;
}

// Zero-tap multi-band analytical environment reflection for windows and glass surfaces lacking
// an authored cubemap (or supplementing dark night alleys). Models sky zenith, town horizon
// glow, warm lantern/ground bounce, and a soft directional sun/moon specular reflection lobe.
vec3 fable_glass_fallback_env(vec3 reflected, vec3 local_ambient, vec3 sun_dir, float smoothness) {
    float up = clamp((reflected.y * 0.5) + 0.5, 0.0, 1.0);
    vec3 sky_zenith = mix(vec3(0.42, 0.52, 0.68), vec3(0.86, 0.94, 1.06), smoothness);
    vec3 sky_horizon = mix(vec3(0.62, 0.60, 0.58), vec3(0.95, 0.88, 0.78), smoothness);
    vec3 sky_col = mix(sky_horizon, sky_zenith, smoothstep(0.48, 0.92, up));

    float azimuth = (sin((reflected.x * 2.5) + (reflected.z * 1.9)) * 0.5) + 0.5;
    vec3 warm_bounce = mix(vec3(0.24, 0.16, 0.11), vec3(0.42, 0.28, 0.16), azimuth);
    vec3 gradient = mix(warm_bounce, sky_col, smoothstep(0.22, 0.78, up));

    float horizon_band = exp(-abs(reflected.y) * 5.0);
    vec3 horizon_glow = vec3(0.32, 0.28, 0.22) * horizon_band;

    float sun_len2 = dot(sun_dir, sun_dir);
    vec3 safe_sun = sun_len2 > 1e-6 ? (sun_dir * inversesqrt(sun_len2)) : vec3(0.0, 1.0, 0.0);
    float sun_align = max(dot(reflected, safe_sun), 0.0);
    float sun_power = mix(6.0, 28.0, smoothness);
    vec3 sun_lobe = vec3(0.55, 0.48, 0.38) * (pow(sun_align, sun_power) * mix(0.20, 0.75, smoothness));

    vec3 base_radiance = max(local_ambient, vec3(0.055, 0.060, 0.075));
    return base_radiance * (gradient + horizon_glow + sun_lobe);
}

// Fast polynomial grazing thin-film iridescence tint along silhouettes (zero trig calls).
vec3 fable_glass_thin_film(float ndotv) {
    float t = clamp(1.0 - ndotv, 0.0, 1.0);
    float t2 = t * t;
    float d0 = t - 0.25;
    float d1 = t - 0.55;
    float r = clamp(1.0 - (2.4 * d0 * d0), 0.15, 1.0);
    float g = clamp(1.0 - (2.8 * d1 * d1), 0.15, 1.0);
    float b = clamp(0.25 + (0.75 * t2), 0.15, 1.0);
    return vec3(r, g, b);
}

// Normalized isotropic Smith-GGX clearcoat microfacet lobe for glass glints.
float fable_glass_ggx_coat(vec3 n, vec3 v, vec3 l, float rough) {
    vec3 h_raw = v + l;
    float h_len2 = dot(h_raw, h_raw);
    vec3 h = h_len2 > 1e-8 ? (h_raw * inversesqrt(h_len2)) : n;
    float ndoth = max(dot(n, h), 0.0);
    float ndotl = max(dot(n, l), 0.0);
    float ndotv = max(dot(n, v), 1e-4);
    float a = max(rough * rough, 0.002);
    float a2 = a * a;
    float d_denom = ((ndoth * ndoth) * (a2 - 1.0)) + 1.0;
    float d = a2 / max(3.14159265 * d_denom * d_denom, 1e-5);
    float k = a * 0.5;
    float vis = 0.25 / max(((ndotv * (1.0 - k)) + k) * ((ndotl * (1.0 - k)) + k), 1e-4);
    return min(d * vis, 16.0) * ndotl;
}
