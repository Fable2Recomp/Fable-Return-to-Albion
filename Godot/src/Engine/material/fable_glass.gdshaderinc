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
    bool high_harmonic,
    float amp_scale)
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

    vec2 perturb = slope * (0.042 * amp_scale * fade);
    vec3 raw_n = mapped_view + (tangent_v * perturb.x) + (binormal_v * perturb.y);
    float len2 = dot(raw_n, raw_n);
    return len2 > 1e-8 ? (raw_n * inversesqrt(len2)) : mapped_view;
}

// Zero-tap multi-band analytical environment reflection for windows and glass surfaces lacking
// an authored cubemap (or supplementing dark night alleys). Models sky zenith, town horizon
// glow, warm lantern/ground bounce, and a soft directional sun/moon specular reflection lobe.
vec3 fable_glass_fallback_env(vec3 reflected, vec3 local_ambient, vec3 sun_toward, float smoothness) {
    float up = clamp((reflected.y * 0.5) + 0.5, 0.0, 1.0);
    vec3 sky_zenith = mix(vec3(0.42, 0.52, 0.68), vec3(0.86, 0.94, 1.06), smoothness);
    vec3 sky_horizon = mix(vec3(0.62, 0.60, 0.58), vec3(0.95, 0.88, 0.78), smoothness);
    vec3 sky_col = mix(sky_horizon, sky_zenith, smoothstep(0.48, 0.92, up));

    float azimuth = (sin((reflected.x * 2.5) + (reflected.z * 1.9)) * 0.5) + 0.5;
    vec3 warm_bounce = mix(vec3(0.24, 0.16, 0.11), vec3(0.42, 0.28, 0.16), azimuth);
    vec3 gradient = mix(warm_bounce, sky_col, smoothstep(0.22, 0.78, up));

    float horizon_band = exp(-abs(reflected.y) * 5.0);
    vec3 horizon_glow = vec3(0.32, 0.28, 0.22) * horizon_band;

    float sun_len2 = dot(sun_toward, sun_toward);
    vec3 safe_sun = sun_len2 > 1e-6 ? (sun_toward * inversesqrt(sun_len2)) : vec3(0.0, 1.0, 0.0);
    float sun_align = max(dot(reflected, safe_sun), 0.0);
    float sun_power = mix(6.0, 28.0, smoothness);
    vec3 sun_lobe = vec3(0.55, 0.48, 0.38) * (pow(sun_align, sun_power) * mix(0.20, 0.75, smoothness));

    vec3 base_radiance = max(local_ambient, vec3(0.055, 0.060, 0.075));
    return base_radiance * (gradient + horizon_glow + sun_lobe);
}

// Zero-screen-copy live atmospheric sky-dome + sun corona reflection for exterior glass faces.
// Uses 1 explicit textureLod tap into the live 64-texel atmos_inscatter LUT (DXIL-safe, zero
// implicit derivatives) paired with Godot world-space fable_sun_toward and fable_sun_colour.
vec3 fable_glass_live_sky_env(
    vec3 reflected,
    vec3 sun_toward,
    vec3 sun_colour,
    vec3 local_ambient,
    float smoothness,
    sampler2D inscatter_lut)
{
    float sun_len2 = dot(sun_toward, sun_toward);
    vec3 safe_sun = sun_len2 > 1e-6 ? (sun_toward * inversesqrt(sun_len2)) : vec3(0.0, 1.0, 0.0);
    float sun_dot = dot(reflected, safe_sun);

    const float half_texel = 0.5 / 64.0;
    float lut_u = clamp(sun_dot, half_texel, 1.0 - half_texel);
    vec3 sky_scatter = textureLod(inscatter_lut, vec2(lut_u, 0.5), 0.0).rgb;

    // Upper sky vs horizon glow vs darker warm street bounce so antique wave ripples have
    // crisp dark-to-bright horizon ribbons as the camera moves.
    float elev = reflected.y;
    float sky_depth = mix(1.08, 0.72, smoothstep(0.0, 0.85, max(elev, 0.0)));
    vec3 sky_upper = sky_scatter * sky_depth;

    float horizon_band = exp(-abs(elev - 0.05) * 4.2);
    vec3 horizon_glow = (sky_scatter * 0.45 + max(local_ambient, vec3(0.04)) * 0.35) * horizon_band;

    float azimuth = (sin((reflected.x * 2.5) + (reflected.z * 1.9)) * 0.5) + 0.5;
    vec3 street_bounce = max(local_ambient, vec3(0.035, 0.032, 0.030)) *
        mix(vec3(0.28, 0.22, 0.18), vec3(0.55, 0.44, 0.34), azimuth);
    vec3 env = mix(street_bounce, sky_upper + horizon_glow, smoothstep(-0.18, 0.16, elev));

    // Live sun corona + specular disc reflection (attenuates cleanly when sun is below horizon),
    // handing over smoothly to a cool silver-sapphire moon reflection at night.
    float horiz_mask = smoothstep(-0.22, 0.04, elev);
    float sun_up = smoothstep(-0.06, 0.14, safe_sun.y);
    float sun_align = max(sun_dot, 0.0);
    float corona = pow(sun_align, mix(5.0, 14.0, smoothness)) * 0.34;
    float disc = pow(sun_align, mix(24.0, 96.0, smoothness)) * mix(0.45, 1.10, smoothness);
    env += sun_colour * ((corona + disc) * sun_up * horiz_mask);

    float moon_up = 1.0 - sun_up;
    vec3 moon_raw = vec3(-safe_sun.x, max(-safe_sun.y, 0.22), -safe_sun.z);
    float moon_len2 = dot(moon_raw, moon_raw);
    vec3 safe_moon = moon_len2 > 1e-6 ? (moon_raw * inversesqrt(moon_len2)) : vec3(0.0, 1.0, 0.0);
    float moon_align = max(dot(reflected, safe_moon), 0.0);
    float moon_corona = pow(moon_align, mix(6.0, 16.0, smoothness)) * 0.32;
    float moon_disc = pow(moon_align, mix(28.0, 110.0, smoothness)) * mix(0.40, 0.95, smoothness);
    vec3 moon_col = max(sun_colour, vec3(0.10, 0.22, 0.52));
    env += moon_col * ((moon_corona + moon_disc) * moon_up * horiz_mask);

    return env;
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

// Thin-slab backlit microfacet transmission: mirrors LIGHT across the unperturbed geometric
// pane normal `geo_n` (never across the bumped normal, which would cancel the normal map) so
// baked hand-blown ripples and pane-edge bevels catch crisp glints from opposite-side lights.
float fable_glass_backlit_ggx(
    vec3 glass_n,
    vec3 geo_n,
    vec3 view_dir,
    vec3 light_dir,
    float rough,
    bool ultra_sparkle)
{
    float geo_len2 = dot(geo_n, geo_n);
    vec3 safe_geo = geo_len2 > 1e-6 ? (geo_n * inversesqrt(geo_len2)) : glass_n;
    vec3 l_mirror_raw = light_dir - ((2.0 * dot(safe_geo, light_dir)) * safe_geo);
    float lm_len2 = dot(l_mirror_raw, l_mirror_raw);
    vec3 l_mirror = lm_len2 > 1e-6 ? (l_mirror_raw * inversesqrt(lm_len2)) : -light_dir;

    float primary = fable_glass_ggx_coat(glass_n, view_dir, l_mirror, clamp(rough * 1.35, 0.07, 0.22));
    float broad = fable_glass_ggx_coat(glass_n, view_dir, l_mirror, clamp((rough * 3.0) + 0.14, 0.20, 0.36));
    float glint = primary + (broad * 0.42);
    if (ultra_sparkle) {
        glint = (0.65 * glint) + (0.55 * fable_glass_ggx_coat(glass_n, view_dir, l_mirror, max(rough * 0.50, 0.035)));
    }
    return glint;
}
