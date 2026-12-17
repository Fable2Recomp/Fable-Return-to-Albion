// Shared Scene-Referred HDR Legacy Emissive Helper (Modern Forward+ / Mobile, D3D12 DXIL safe).
// Strictly gated on (!is_pbr) by all callers: never apply to PBR mod assets.
//
// Legacy 2008 emissive textures are authored in narrow 8-bit sRGB/Rec.709. When HDR output is
// active (`boost > 1.0`), this preserves luminance while gently expanding chromatic purity on
// saturated emissives (candles, fire, runes, magic) without introducing negative channels before
// bloom, auto-exposure, or gamma. Downstream in the HDR compositor, `fable_hdr_wide_gamut`
// maps high-energy chromatic emission outward into Rec.2020.

vec3 fable_legacy_emissive_hdr(vec3 linear_rgb, float boost) {
	float eff = max(boost, 1.0);
	vec3 c = max(linear_rgb, vec3(0.0));
	if (eff <= 1.001) {
		return c;
	}

	const vec3 luma_weights = vec3(0.2125, 0.7154, 0.0721);
	float hdr_t = clamp((eff - 1.0) * 0.65, 0.0, 1.0);
	float lum = dot(c, luma_weights);
	float peak = max(c.r, max(c.g, c.b));
	float min_c = min(c.r, min(c.g, c.b));
	float purity = peak > 1e-4 ? (peak - min_c) / peak : 0.0;
	float chroma_lift = 1.0 + (0.28 * hdr_t * smoothstep(0.12, 0.65, purity));
	vec3 vivid = max(vec3(lum) + (c - vec3(lum)) * chroma_lift, vec3(0.0));
	float vivid_lum = dot(vivid, luma_weights);
	if (vivid_lum > 1e-5) {
		vivid *= lum / vivid_lum;
	}
	return vivid * eff;
}
