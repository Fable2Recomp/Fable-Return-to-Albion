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

# The component lookup against freed guest pages. Windows only: elsewhere the guarded reads need the
# bridge's fault handlers installed.
if(WIN32 AND NOT CMAKE_CROSSCOMPILING)
    add_executable(refii_entity_component_test
        ${CMAKE_CURRENT_LIST_DIR}/tests/entity_component_test.cpp)
    target_include_directories(refii_entity_component_test PRIVATE
        ${CMAKE_CURRENT_LIST_DIR}/src
        ${CMAKE_CURRENT_LIST_DIR}/../vfs/include)
    target_link_libraries(refii_entity_component_test PRIVATE refii_hostcore)
    set_target_properties(refii_entity_component_test PROPERTIES
        CXX_STANDARD 23
        CXX_STANDARD_REQUIRED ON
        RUNTIME_OUTPUT_DIRECTORY ${CMAKE_CURRENT_BINARY_DIR})
    refii_stage_windows_runtime_dlls(refii_entity_component_test)
    add_custom_command(TARGET refii_entity_component_test POST_BUILD
        COMMAND refii_entity_component_test
        COMMENT "Fable 2 component lookup: freed guest pages")
endif()

# One hook source compiled as the payload compiles it, run against a test that stands in for the guest calls it makes.
function(refii_add_hook_test name hook_source comment)
    add_executable(refii_${name}
        ${CMAKE_CURRENT_LIST_DIR}/tests/${name}.cpp
        ${CMAKE_CURRENT_LIST_DIR}/../vfs/src/hooks/${hook_source})
    target_include_directories(refii_${name} PRIVATE $<TARGET_PROPERTY:refii_hooks,INCLUDE_DIRECTORIES>)
    target_compile_definitions(refii_${name} PRIVATE $<TARGET_PROPERTY:refii_hooks,COMPILE_DEFINITIONS>)
    target_compile_options(refii_${name} PRIVATE $<TARGET_PROPERTY:refii_hooks,COMPILE_OPTIONS>)
    target_link_libraries(refii_${name} PRIVATE rex::runtime)
    set_target_properties(refii_${name} PROPERTIES RUNTIME_OUTPUT_DIRECTORY ${CMAKE_CURRENT_BINARY_DIR})
    add_custom_command(TARGET refii_${name} POST_BUILD
        COMMAND refii_${name}
        COMMENT "Fable 2 ${comment}")
endfunction()

if(NOT CMAKE_CROSSCOMPILING AND TARGET refii_hooks)
    refii_add_hook_test(book_levers_test gui_screen_stub_book_levers.cpp
        "item books: a change of clothes restates the list")
    refii_add_hook_test(gift_screen_test gui_screen_stub_gift.cpp
        "gift book: a row fills both pages")
    refii_add_hook_test(texture_holder_test render_suppression_hooks.cpp
        "texture holders: every listed holder is answered")
    refii_add_hook_test(page_fills_test page_fills_stated.cpp
        "page fills: an element found below a parent is named")
endif()
