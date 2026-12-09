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

// Zero-tap analytical environment reflection for windows and glass surfaces without an authored
// cubemap (e.g. frosted shop windows). Scales by local ambient luminance so dark interiors stay
// grounded while sunlit exteriors pick up crisp sky and horizon sheen.
vec3 fable_glass_fallback_env(vec3 reflected, vec3 local_ambient, float smoothness) {
    float up = clamp((reflected.y * 0.5) + 0.5, 0.0, 1.0);
    vec3 sky_tint = mix(vec3(0.45, 0.52, 0.62), vec3(0.88, 0.95, 1.05), smoothness);
    vec3 ground_tint = vec3(0.32, 0.24, 0.17);
    vec3 gradient = mix(ground_tint, sky_tint, smoothstep(0.18, 0.85, up));
    float horizon_band = exp(-abs(reflected.y) * 5.0);
    vec3 base_radiance = max(local_ambient, vec3(0.025));
    return base_radiance * (gradient + (vec3(0.30, 0.28, 0.24) * horizon_band));
}

// Delicate blown-glass thin-film interference tint along grazing silhouettes (Ultra tier).
vec3 fable_glass_thin_film(float ndotv) {
    float phase = (1.0 - clamp(ndotv, 0.0, 1.0)) * 6.2831853;
    return vec3(
        0.5 + (0.5 * cos(phase)),
        0.5 + (0.5 * cos(phase + 2.0943951)),
        0.5 + (0.5 * cos(phase + 4.1887902)));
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
