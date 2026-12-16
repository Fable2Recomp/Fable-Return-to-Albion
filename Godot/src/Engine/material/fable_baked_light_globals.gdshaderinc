// Shared spatial light-index grid globals and DXIL-safe lookup/attenuation helpers
// evaluated against Engine_BakedLightTable + Engine_LevelStaticLighting (.lgi v5).

global uniform sampler3D fable_baked_light_grid_0 : filter_nearest, repeat_disable;
global uniform sampler3D fable_baked_light_grid_1 : filter_nearest, repeat_disable;
global uniform sampler2D fable_baked_light_table : filter_nearest, repeat_disable;
global uniform vec4 fable_baked_light_grid_min = vec4(0.0);
global uniform vec4 fable_baked_light_grid_inv = vec4(1.0, 1.0, 1.0, 0.0);
global uniform vec4 fable_baked_light_grid_dims = vec4(0.0);
global uniform vec4 fable_static_shadow_atlas_inv_size = vec4(4.0, 4.0, 0.25, 0.0);

bool fable_baked_grid_fetch_cell(
	vec3 world_pos,
	out vec4 g0,
	out vec4 g1,
	out bool has_g1
) {
	g0 = vec4(0.0);
	g1 = vec4(0.0);
	has_g1 = false;
	if (fable_baked_light_grid_dims.w <= 0.5) {
		return false;
	}

	vec3 uvw = (world_pos - fable_baked_light_grid_min.xyz) * fable_baked_light_grid_inv.xyz;
	if (any(lessThan(uvw, vec3(0.0))) || any(greaterThanEqual(uvw, vec3(1.0)))) {
		return false;
	}

	ivec3 max_cell = max(ivec3(round(fable_baked_light_grid_dims.xyz)) - ivec3(1), ivec3(0));
	ivec3 cell = clamp(ivec3(floor(uvw * fable_baked_light_grid_dims.xyz)), ivec3(0), max_cell);
	g0 = texelFetch(fable_baked_light_grid_0, cell, 0);
	if (g0.x < 0.5) {
		return false;
	}

	if (g0.w >= 0.5 && fable_baked_light_grid_dims.w > 1.5) {
		g1 = texelFetch(fable_baked_light_grid_1, cell, 0);
		has_g1 = g1.x >= 0.5;
	}

	return true;
}
