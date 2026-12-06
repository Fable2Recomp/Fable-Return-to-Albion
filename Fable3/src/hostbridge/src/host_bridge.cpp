// refii - Fable 3's host bridge feeds
//
// The exports every title shares — the ABI version, the guest's lifecycle, the debug
// channel, audio, input, time, mods, player state, achievements, RexNet — are
// refii_hostcore's (src/hostcore), linked whole into this library. Fable 3's own feeds: the world
// it stands in (level_feed.cpp). It adds nothing to the core's lifecycle yet.
// The shell's title feeds it cannot answer yet are answered as nothing in unstated_feeds.cpp.

#include "host_core.h"
#include "../../vfs/include/fable3_guest_build.h"

namespace refii::fable3::bridge {
uint32_t PollDrunkPlayers();
uint32_t Fable3ClassicScene(const uint8_t* base);
uint32_t Fable3GetClassicSceneLights(float* out, uint32_t capacity);
uint32_t Fable3GetClassicWeather(float* out, uint32_t capacity);
uint32_t Fable3GetClassicParticles(float* out, uint32_t capacity);
uint32_t Fable3GetClassicTrails(float* out, uint32_t capacity);
void Fable3HaloSpan(const uint8_t* base, uint32_t* out_begin, uint32_t* out_end);
uint32_t Fable3FindComponent(const uint8_t* base, uint32_t entity, uint32_t component_id);
uint64_t Fable3SkeletonKey(const uint8_t* base, uint32_t entity);
uint32_t Fable3FxTwinTable(const uint8_t* base, uint32_t* out_table, uint32_t* out_end);
uint32_t Fable3FxMeshDescriptorVtable();
}  // namespace refii::fable3::bridge

namespace {

/// Fable 3's part of the core's lifecycle and shared title callbacks: drunk polling, build/address
/// translation, stated HUD/options routing, entity/classic layout, and Fable 3 world-sprite rules.
const bool g_fable3_registered = [] {
    refii::hostcore::TitleCallbacks callbacks{};
    callbacks.poll_drunk_players = &refii::fable3::bridge::PollDrunkPlayers;
    callbacks.world_sprites_fable3_rules = true;
    callbacks.guest_address = &refiii_guest_address;
    callbacks.guest_address_to_named = &refiii_guest_address_to_tu3;
    callbacks.guest_build = &refiii_guest_build;
    callbacks.use_stated_hud = true;
    callbacks.use_stated_options = true;
    callbacks.find_component = &refii::fable3::bridge::Fable3FindComponent;
    callbacks.read_skeleton_key = &refii::fable3::bridge::Fable3SkeletonKey;
    callbacks.entity_uid_offset = 0x18u;
    callbacks.cloth_distance_offset = 0x3Cu;
    callbacks.comp5_begin_offset = 0x10u;
    callbacks.comp5_end_offset = 0x14u;
    callbacks.comp5_cap_offset = 0x18u;
    callbacks.comp5_interior_offset = 0x3Cu;
    callbacks.comp5_interior_mask = 0u;
    callbacks.comp5_check_bitmask = false;
    callbacks.anim_walk_stats_five_required = true;
    callbacks.classic_scene = &refii::fable3::bridge::Fable3ClassicScene;
    callbacks.classic_typed_list_offset = 1000u;
    callbacks.classic_node_objects_begin = 8u;
    callbacks.classic_node_objects_end = 12u;
    callbacks.classic_light_manager_offset = 0x4F4u;
    callbacks.classic_intensity_offset = 444u;
    callbacks.classic_range_scale_offset = 448u;
    callbacks.classic_flags_offset = 340u;
    callbacks.classic_light_read_w220 = true;
    callbacks.classic_shadow_params_on_light = true;
    callbacks.classic_halo_hash_on_light = true;
    callbacks.classic_halo_scale_offset = 444u;
    callbacks.classic_halo_span = &refii::fable3::bridge::Fable3HaloSpan;
    constexpr uint32_t kF3ThemeTextureOffsets[15] = {
        0u, 164u, 292u, 252u, 0u, 320u, 352u, 368u, 588u, 648u, 0u, 0u, 720u, 0u, 0u,
    };
    for (uint32_t i = 0u; i < 15u; ++i) {
        callbacks.classic_theme_texture_offsets[i] = kF3ThemeTextureOffsets[i];
    }
    callbacks.read_classic_scene_lights = &refii::fable3::bridge::Fable3GetClassicSceneLights;
    callbacks.read_classic_weather = &refii::fable3::bridge::Fable3GetClassicWeather;
    callbacks.read_classic_particles = &refii::fable3::bridge::Fable3GetClassicParticles;
    callbacks.read_classic_trails = &refii::fable3::bridge::Fable3GetClassicTrails;
    callbacks.use_stated_fx_meshes = false;
    callbacks.fx_twin_table = &refii::fable3::bridge::Fable3FxTwinTable;
    callbacks.fx_mesh_descriptor_vtable = &refii::fable3::bridge::Fable3FxMeshDescriptorVtable;
    refii::hostcore::RegisterTitle(callbacks);
    return true;
}();

}  // namespace
