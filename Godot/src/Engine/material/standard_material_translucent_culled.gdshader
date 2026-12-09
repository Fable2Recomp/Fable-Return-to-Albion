shader_type spatial;
// TRANSLUCENT WITH BACK FACES CULLED: second-pass blended draw for translucent surfaces (flag 0x80)
// whose mesh either carries explicit opposite-wound front and back triangle twins or forms a
// closed 3D volume (such as glass bottles, beakers, and enclosed lamps), matching the original
// title's D3DCULL_CCW pass and preventing interior back-face bleeding under depth_draw_never.
render_mode blend_mix, depth_draw_never, cull_back;

#define FABLE_TRANSLUCENT

#include "res://src/Engine/material/standard_material_body.gdshaderinc"
