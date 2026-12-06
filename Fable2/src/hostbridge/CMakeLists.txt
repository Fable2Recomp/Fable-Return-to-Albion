# Fable 2's host bridge — the C ABI Godot P/Invokes to host Fable 2's guest.
#
# SHARED and C-linkage on purpose: Godot reaches this through P/Invoke, the same
# arrangement as refii_recompiler and refii_shader_sbk. It is the shared core
# (refii_hostcore, src/hostcore: lifecycle, debug channel, audio, input, mods, RexNet)
# linked whole, plus Fable 2's feeds and its part of the core's lifecycle in host_bridge.cpp.

set(REFII_HOSTBRIDGE_ROOT ${CMAKE_CURRENT_LIST_DIR})

add_library(refii_hostbridge SHARED
    ${REFII_HOSTBRIDGE_ROOT}/src/host_bridge.cpp
    ${REFII_HOSTBRIDGE_ROOT}/src/entity_feed.cpp
    ${REFII_HOSTBRIDGE_ROOT}/src/anim_feed.cpp
    ${REFII_HOSTBRIDGE_ROOT}/src/classic_feed.cpp
    ${REFII_HOSTBRIDGE_ROOT}/src/world_feed.cpp
    ${REFII_HOSTBRIDGE_ROOT}/src/lighting_feed.cpp
    ${REFII_HOSTBRIDGE_ROOT}/src/level_feed.cpp
    ${REFII_HOSTBRIDGE_ROOT}/src/hud_feed.cpp
    ${REFII_HOSTBRIDGE_ROOT}/src/menu_ui_feed.cpp
    ${REFII_HOSTBRIDGE_ROOT}/src/coop_feed.cpp
    ${REFII_HOSTBRIDGE_ROOT}/src/camera_feed.cpp
    ${REFII_HOSTBRIDGE_ROOT}/src/economy_feed.cpp
    ${REFII_HOSTBRIDGE_ROOT}/src/frontend_feed.cpp
    ${REFII_HOSTBRIDGE_ROOT}/src/loading_feed.cpp
    ${REFII_HOSTBRIDGE_ROOT}/src/quest_feed.cpp
)

# The whole core, --no-undefined and OUTPUT_NAME refii_hostbridge (src/hostcore/CMakeLists.txt).
refii_link_hostcore(refii_hostbridge)

# Fable 2's own shared state: its movies, effects, appearances, menus and sampled pages.
target_link_libraries(refii_hostbridge
    PRIVATE
        refii_vfs
)

set_target_properties(refii_hostbridge PROPERTIES
    LIBRARY_OUTPUT_DIRECTORY "${REFII_LIBRARY_OUTPUT_DIR}"
    RUNTIME_OUTPUT_DIRECTORY "${REFII_LIBRARY_OUTPUT_DIR}"
)

# Restaged into Godot/build/<arch>/bin after every link: the shared natives to bin/, Fable 2's
# instance (REFII_TITLE_INSTANCE_TARGETS_Fable2) to bin/Fable2/. The refii_stage_godot target
# (cmake/refii_stage_godot.cmake) stages every title's on every build.
refii_stage_title_bridge(refii_hostbridge Fable2)

# Fable 2's header-only entity walk (fable2_entity_walk.h) verified on synthetic guest memory.
if(NOT CMAKE_CROSSCOMPILING)
    add_executable(refii_entity_walk_test
        ${CMAKE_CURRENT_LIST_DIR}/tests/entity_walk_test.cpp
        ${CMAKE_SOURCE_DIR}/src/runtime/src/core/stated_static_world.cpp
        ${CMAKE_SOURCE_DIR}/src/runtime/src/core/stated_entities.cpp
        ${CMAKE_SOURCE_DIR}/src/runtime/src/core/stated_appearance.cpp)
    target_include_directories(refii_entity_walk_test PRIVATE
        ${CMAKE_CURRENT_LIST_DIR}/../vfs/include
        ${CMAKE_SOURCE_DIR}/src/runtime/include
        ${CMAKE_SOURCE_DIR}/src/hostcore/include)
    set_target_properties(refii_entity_walk_test PROPERTIES RUNTIME_OUTPUT_DIRECTORY ${CMAKE_CURRENT_BINARY_DIR})
    add_custom_command(TARGET refii_entity_walk_test POST_BUILD
        COMMAND refii_entity_walk_test
        COMMENT "Fable 2 entity walk: synthetic big-endian guest walk & P4 consumption")
endif()
