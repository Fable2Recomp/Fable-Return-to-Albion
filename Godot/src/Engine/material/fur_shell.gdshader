// SHELL FUR, MODERN (Engine_ModernFur): the furred surface drawn again once per shell, pushed out
// along its normal with quadratic gravity/spring bend, cut by multi-scale Voronoi tuft & tapered
// guard-hair geometry (Engine_ModernFurTexture), and shaded with unbounded linear-HDR Marschner
// dual-lobe hair specular (R cuticle + pigment-absorbed TRT), deep multiple scattering, and
// grazing backlit rim velvet (TT).
//
// Per shell, h = layer / N (layer 1..N-1). Per vertex, its fur record: COLOR.a = the hair's
// length share, CUSTOM0 = the fur texture's uv at the root (xy) and its comb drift per unit h (zw).
//
//   reach      r = (h + length - 1) L                        L = bounded physical coat reach
//   h_local    emerged strand height [0..1] over the vertex's own active shell span
//   position   vertex + max(r, 0) normal + h_local^2 * tangent_clamped(gravity + spring)
//   cutout     tapered tuft height + grazing silhouette fluff >= h_local (zero far-fill ballooning!)
//   lighting   unclamped FP16 scene-referred HDR: wrapped fiber diffuse + pigment deep scatter +
//              backlit rim velvet + Marschner R (cuticle) & pigment-tinted TRT along 3D comb strand T.
//
// THE CUT AND THE FADE. Under Forward+, `depth_prepass_alpha` runs the exact cutout in
// MODE_RENDER_DEPTH so Hardware Early-Z leaves at most one surviving shell per pixel in
// PASS_MODE_COLOR (zero `discard;` in PASS_MODE_COLOR for D3D12 / Intel Arc DXIL safety).
shader_type spatial;
render_mode blend_mix, depth_draw_opaque, cull_back;

#include "res://src/Engine/material/fur_shell.gdshaderinc"
