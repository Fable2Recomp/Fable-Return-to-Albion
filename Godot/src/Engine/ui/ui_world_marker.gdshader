shader_type spatial;
render_mode unshaded, cull_disabled, blend_mix, depth_draw_never;

// A world-space marker — a heart over an admirer, the sign over an owned house, a quest point —
// drawn ON THE HUD LAYER so the world's exposure and tone curve never touch it, and hidden by
// the world all the same: the guest drew these through its renderer against the scene's depth,
// and a marker seen through a wall reads as a bug.
//
// THE WORLD CUTS A MARKER PER PIXEL, as the guest's depth test does: a post in front of a sign
// hides the strip it covers and the rest stays. A test at the anchor for the whole marker made
// it blink while walking, on and off with every thin thing that passed the anchor. The marker
// stands at its anchor's depth, `sight_depth`; `fx_scene_depth` is the world viewport's depth,
// captured after the opaque pass (Engine_FxDepthCaptureEffect — raw, reversed: nearer is larger).

global uniform sampler2D fx_scene_depth;
global uniform float fx_scene_depth_valid;
// Player two's view's depth on split screen (Engine_FxDepthCaptureEffect.GlobalTextureSecondName).
// The marker draws on the HUD layer, not through the view, so the view it was projected through
// is stated: `sight_view` 1 for player two's half.
global uniform sampler2D fx_scene_depth_second;
uniform int sight_view = 0;

uniform sampler2D tex : source_color, filter_linear_mipmap, repeat_disable, hint_default_transparent;
uniform vec4 tint = vec4(1.0);

// `tex` is a glyph atlas: coverage in alpha, colour from the tint and the run's vertex colour.
uniform bool glyphs = false;

// A glyph label whose title outlines its world-icon text (Engine_UiTextContract.WorldIconTextStyle,
// Outlined): the glyphs marked outlined (UV2.x > 1.5, Engine_UiTextMesh) draw the outline
// ui_text.gdshader draws, from the shipped coverage. `supersample`: texture pixels per shipped texel.
uniform bool outline = false;
uniform float supersample = 1.0;

// The anchor's depth in the captured frame; 0 leaves the marker untested.
uniform float sight_depth = 0.0;

// From this viewport's uv to the captured one's: scale.xy, offset.zw (Engine_HudSpriteView.Place).
uniform vec4 sight_map = vec4(1.0, 1.0, 0.0, 0.0);

// How much farther than the scene the marker may read and still count as seen — a relative
// slack, since reversed depth falls off as 1/distance. Covers the sign board under its own
// marker and a head under its own heart.
const float SLACK = 0.04;

#include "res://src/Engine/ui/ui_text_outline.gdshaderinc"

float tap(ivec2 texel, ivec2 last) {
	ivec2 at = clamp(texel, ivec2(0), last);
	float scene = sight_view == 1
		? texelFetch(fx_scene_depth_second, at, 0).r
		: texelFetch(fx_scene_depth, at, 0).r;
	return sight_depth >= scene * (1.0 - SLACK) ? 1.0 : 0.0;
}

// The four nearest texels' answers, blended: the capture is half resolution, and one answer per
// texel would cut the marker in steps.
float seen(vec2 uv) {
	ivec2 size = sight_view == 1 ? textureSize(fx_scene_depth_second, 0) : textureSize(fx_scene_depth, 0);
	ivec2 last = size - ivec2(1);
	vec2 place = uv * vec2(size) - 0.5;
	ivec2 base = ivec2(floor(place));
	vec2 part = fract(place);
	return mix(
		mix(tap(base, last), tap(base + ivec2(1, 0), last), part.x),
		mix(tap(base + ivec2(0, 1), last), tap(base + ivec2(1, 1), last), part.x),
		part.y);
}

void fragment() {
	vec4 texel = texture(tex, UV);
	vec2 uv_dx = dFdx(UV);
	vec2 uv_dy = dFdy(UV);
	vec2 tex_size = max(vec2(textureSize(tex, 0)), vec2(1.0));
	vec4 colour = glyphs
		? vec4(tint.rgb * COLOR.rgb, texel.a * tint.a * COLOR.a)
		: texel * tint;
	if (outline && glyphs && UV2.x > 1.5) {
		vec2 texel_step = max(supersample, 1.0) / tex_size;
		colour = vec4(tint.rgb * COLOR.rgb * texel.a,
			ui_text_outline_cover(tex, UV, texel.a, uv_dx, uv_dy, false, 1e-4, 0.0, texel_step) *
				tint.a * COLOR.a);
	}
	float alpha = colour.a;
	if (alpha >= 0.01 && fx_scene_depth_valid > 0.5 && sight_depth > 0.0) {
		alpha *= seen(SCREEN_UV * sight_map.xy + sight_map.zw);
	}
	// Zero-discard `depth_draw_never` blend path (`ALPHA = 0.0` is a blend no-op).
	ALBEDO = vec3(0.0);
	ALPHA = 0.0;
	if (alpha >= 0.01) {
		ALBEDO = colour.rgb;
		ALPHA = alpha;
	}
}
