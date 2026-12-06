#include <atomic>
#include <cstring>
#include <cstdlib>
#include <string_view>
#include <unordered_map>
#include "vfs_hooks_private.h"
#include "core/entity_walk_common.h"
#include "core/payload_bridge_fable2.h"
#include "core/rex_payload_bridge.h"
#include "core/guest_build.h"

// ============================================================================================
// THE NULL RENDER FRAME. Godot renders; the guest's 3D Engine thread still walked its scene,
// built every draw and handed it to a device that discards it — ~30% of a core after pacing,
// two cores before. `Render_SubPassOrchestrator_INFERRED` (sub_821C3C60) is the whole draw:
// material/sampler setup, the render context and frustum, shader constants, the opaque pass,
// the transparent/post pass, the fullscreen effects. Both call sites in `sub_821C3858`
// (0x821C3B38, 0x821C3B4C) branch past its result. Everything the rest of the game reads
// back happens OUTSIDE it and still runs: the ring replay and fence that the GameThread waits
// on (`sub_822DFE08`, opcode 17), view create/destroy, the preload gate → `IsEnginePreLoading`,
// fades, camera keyframes, the loading-screen state machine and its PulseEvent, the Bink and
// pub-game state machines, the engine's rendered-time stamp, the present. REFII_GUEST_RENDER=1
// restores the guest's draw (a reference instrument, like the renderer build).
// ============================================================================================
namespace {
// The guest's draw is OFF: Godot renders. REFII_GUEST_RENDER=1, or the debug channel's
// `guestrender` op at runtime, runs it as a reference instrument: its constant setters then
// fill the device shadow the classic renderer is checked against.
bool GuestRenderWanted() {
  static const bool from_environment = [] {
    const char* value = std::getenv("REFII_GUEST_RENDER");
    return value != nullptr && std::string_view(value) == "1";
  }();
  // The debug channel's switch (src/core/guest_render_state.cpp): -1 follows the environment.
  const int32_t override_value = refii_bridge_guest_render_override();
  return override_value >= 0 ? override_value != 0 : from_environment;
}
}  // namespace

// ============================================================================================
// THE LIGHT VISIBILITY STAMP, STATED BY THE HOST. The light manager's update `sub_82240CE8`
// (0x821C3AF4, before the draw) keeps a non-directional light active only while
// `sub_82AB5AB8` passes: `(ctx+0xA0 - L+0x94) <u 2` (0x82AB5B34-48), ctx being the first
// render context of index 0 in `dword_834A57B0..B4` (`sub_821EFDB0`, 0 when none). L+0x94 is
// written only by the light's vtable +8 `sub_8221FAE0` (`L[37 + ctx->index] = ctx+0xA0`),
// which the draw's visibility walk (`sub_82192528` -> `sub_82ABD718`) calls on the primitives
// whose AABB (L+0x50 min, L+0x60 max; `sub_82A6DF48`) passes the view's planes at view+0x2F0
// (`sub_822362F8`: 16-byte planes, count at +0x100, outside when -w > dot3(p-vertex, n)).
// The planes are built by `sub_8228B4E0` at 0x821C3B08, before the draw. With the draw
// skipped no light was ever stamped (all stayed at the constructor's -100) and the manager
// held the sun alone: 182 torches and lamps in Westcliff at night, none active.
//
// The walk's answer, given here: the scene's lights (registry nodes with flag 1 at
// scene+3412+24..+28, objects at node+12..+16, as `sub_821FF800` iterates them) whose class
// stamps through `sub_8221FAE0` get the context's counter when their box met the planes of
// THIS OR THE PREVIOUS draw, and a stamp two passes old otherwise. The guest's counter
// advances once per stamping draw (`sub_821AE258`), so with several views a frame (the main
// view, reflections, a menu's preview) its test `< 2` passes a light any of the last two draws
// saw; a last-writer stamp would let a narrow view switch off a lamp the main view shows.
// Occlusion queries (the walk's vtable +0x48 when pass+0x709) have no answer without a GPU
// and are not applied.
// ============================================================================================
namespace {
// The draw each light was last seen in, by light address; draws counted here.
// Owned exclusively by the 3D Engine thread executing StateDrawnLights; level unloads bump
// g_light_draw_epoch atomically so the next Classic pass clears stale entries without a lock.
std::unordered_map<uint32_t, uint32_t> g_light_last_drawn;
uint32_t g_light_draws = 0;
std::atomic<uint32_t> g_light_draw_epoch{0};
uint32_t g_seen_light_draw_epoch = 0;

void ClearDrawnLightsOnEngineThread() {
  if (!g_light_last_drawn.empty()) {
    g_light_last_drawn.clear();
  }
  g_light_draws = 0;
}

void StateDrawnLights(uint8_t* base, uint32_t view) {
  const uint32_t epoch = g_light_draw_epoch.load(std::memory_order_acquire);
  if (epoch != g_seen_light_draw_epoch) {
    g_seen_light_draw_epoch = epoch;
    ClearDrawnLightsOnEngineThread();
  }
  ++g_light_draws;
  const auto copy_fn = refii_bridge_guarded_copy_fn();
  const auto load32 = [base, copy_fn](uint32_t at) -> uint32_t {
    if (base == nullptr || !refii::walk::PlausibleAddress(at)) {
      return 0u;
    }
    uint32_t raw = 0u;
    if (copy_fn != nullptr) {
      if (!copy_fn(base, at, &raw, sizeof(raw))) {
        return 0u;
      }
    } else {
      std::memcpy(&raw, base + at, sizeof(raw));
    }
    return __builtin_bswap32(raw);
  };
  const auto loadf = [&load32](uint32_t at) {
    const uint32_t bits = load32(at);
    float value;
    std::memcpy(&value, &bits, sizeof(value));
    return value;
  };
  const auto store32 = [base](uint32_t at, uint32_t value) {
    const uint32_t raw = __builtin_bswap32(value);
    std::memcpy(base + at, &raw, sizeof(raw));
  };
  const auto plausible = [](uint32_t at) { return refii::walk::PlausibleAlignedPointer(at); };
  const uint32_t kStampLight = refii::guest::Address(0x8221FAE0u);

  const uint32_t scene = load32(view + 0x14u);
  if (!plausible(scene)) {
    return;
  }

  // `sub_821EFDB0`: the first registered context whose index is 0; its +0xA0 is the counter.
  uint32_t counter = 0;
  const uint32_t contexts = load32(refii::guest::Address(0x834A57B0u));
  const uint32_t contexts_end = load32(refii::guest::Address(0x834A57B4u));
  if (plausible(contexts) && contexts_end >= contexts && contexts_end - contexts <= 4u * 64u) {
    for (uint32_t at = contexts; at + 4u <= contexts_end; at += 4u) {
      const uint32_t context = load32(at);
      if (plausible(context) && load32(context) == 0u) {
        counter = load32(context + 0xA0u);
        break;
      }
    }
  }

  const uint32_t planes = view + 0x2F0u;
  const int32_t plane_count = static_cast<int32_t>(load32(planes + 0x100u));
  const auto box_meets_planes = [&](uint32_t light) {
    const float lo[3] = {loadf(light + 0x50u), loadf(light + 0x54u), loadf(light + 0x58u)};
    const float hi[3] = {loadf(light + 0x60u), loadf(light + 0x64u), loadf(light + 0x68u)};
    for (int32_t i = 0; i < plane_count && i < 16; ++i) {
      const uint32_t plane = planes + static_cast<uint32_t>(i) * 16u;
      float dot = 0.0f;
      for (uint32_t axis = 0; axis < 3u; ++axis) {
        const float n = loadf(plane + axis * 4u);
        dot += n * (n >= 0.0f ? hi[axis] : lo[axis]);
      }
      if (-loadf(plane + 12u) > dot) {
        return false;
      }
    }
    return true;
  };

  const uint32_t registry = scene + 3412u;
  const uint32_t nodes_begin = load32(registry + 24u);
  const uint32_t nodes_end = load32(registry + 28u);
  if (!plausible(nodes_begin) || nodes_end < nodes_begin || (nodes_end - nodes_begin) % 24u != 0u ||
      (nodes_end - nodes_begin) / 24u > 64u) {
    return;
  }
  for (uint32_t node = nodes_begin; node < nodes_end; node += 24u) {
    if ((load32(node + 4u) & 1u) == 0u) {
      continue;
    }
    const uint32_t objects = load32(node + 12u);
    const uint32_t objects_end = load32(node + 16u);
    if (!plausible(objects) || objects_end < objects || objects_end - objects > 4u * 4096u) {
      continue;
    }
    for (uint32_t at = objects; at < objects_end; at += 4u) {
      const uint32_t light = load32(at);
      if (!plausible(light)) {
        continue;
      }
      const uint32_t vtable = load32(light);
      if (!plausible(vtable) || load32(vtable + 8u) != kStampLight) {
        continue;
      }
      uint32_t& last = g_light_last_drawn[light];
      if (box_meets_planes(light)) {
        last = g_light_draws;
      }
      const bool recent = last != 0u && g_light_draws - last < 2u;
      store32(light + 0x94u, recent ? counter : counter - 2u);
    }
  }
}
}  // namespace

void refii::vfs::detail::ResetDrawnLightsEpoch() {
  g_light_draw_epoch.fetch_add(1u, std::memory_order_release);
}

REX_EXTERN(rex_lhRenderer_DrawScene) {
  REX_FUNC_PROLOGUE();
  if (GuestRenderWanted()) {
    __imp__rex_lhRenderer_DrawScene(ctx, base);
    return;
  }

  if (refii_bridge_is_classic_renderer() != 0) {
    StateDrawnLights(base, ctx.r3.u32);
  }

  // THE TWO QUESTIONS THE DRAW USED TO ANSWER, ANSWERED BY THE HOST. Nothing in the guest
  // draws any more, so "are this view's textures resident?" has one honest answer: yes,
  // Godot has them. Two readers ask it: the pre-warm `sub_82A54500` (evaluates every layer
  // node's readiness and sets the view's warmed byte at +3692, else waits out a timeout at
  // +3704 — the level load sat 6 minutes on that) and the texture holders' boxes (`box+8`,
  // written by `sub_82A67188` from the resident mip; the front-end tick waits on two and
  // parks the title in state 9). Both readiness paths needed the draw to REQUEST the
  // textures first (`*(tex+132)` wanted mips), so calling them here produced nothing.
  //
  // Views: the table `dword_8349F79C..dword_8349F7A0` (128 slots), each V with +3692 the
  // warmed byte and the object container at V+3412: sorted 24-byte nodes from `*(list+4)`
  // to `*(list+8)`, node+0 the object tag, node+12..+16 the object pointer array
  // (`sub_82A8B998`, `sub_821D4F60`). Tag 46 = texture holder (`sub_82A41680`: +80 box).
  // Verified live 2026-09-04 against the front end (2218 holders) and the level view.
  const auto load32 = [base](uint32_t at) {
    uint32_t raw;
    std::memcpy(&raw, base + at, sizeof(raw));
    return __builtin_bswap32(raw);
  };
  const auto store32 = [base](uint32_t at, uint32_t value) {
    const uint32_t raw = __builtin_bswap32(value);
    std::memcpy(base + at, &raw, sizeof(raw));
  };
  const auto plausible = [](uint32_t at) { return at >= 0x10000u && at < 0xE0000000u; };

  static uint32_t frames = 0, warmed = 0, boxes = 0;
  static uint32_t refused_nodes = 0, refused_objects = 0;
  ++frames;

  // Span ceilings reject torn reads, not real containers: the walk runs while the guest may be
  // mid-write, so a begin/end pair can describe gigabytes. They are sized far above any real
  // list, and every rejection is counted and logged, because a skipped node leaves its texture
  // boxes unstated and the level load waits on residency.
  constexpr uint32_t kMaxNodes = 64u * 1024u;
  constexpr uint32_t kMaxObjects = 256u * 1024u;

  // THE COMPLETION DRAIN STAYS. Streamed-texture reads complete in `sub_82191F50` (each
  // pending entry's vtable +20 → `sub_82A7AF68`, `--dword_83496E78`), which the draw called
  // from its post pass and nothing else calls while a view is up. The level's declared
  // textures (the preload list `dword_8349FB5C`, processed by `sub_82181828`) are read
  // regardless of drawing and their completions gate `IsEnginePreLoading`: without this
  // call the fence monitor showed "streamed-texture residency BLOCKS the level load" for
  // five minutes (2026-09-04, build131).
  __imp__rex_lhStreamedTexture_PollPendingCompletions(ctx, base);

  const uint32_t table_begin = load32(refii::guest::Address(0x8349F79Cu));
  const uint32_t table_end = load32(refii::guest::Address(0x8349F7A0u));
  if (!plausible(table_begin) || table_end < table_begin || table_end - table_begin > 4u * 1024u) {
    return;
  }

  struct Tag46ViewCache {
    uint32_t nodes_begin = 0u;
    uint32_t nodes_end = 0u;
    uint64_t objects_sig = 0u;
    bool all_satisfied = false;
  };
  static std::unordered_map<uint32_t, Tag46ViewCache> s_tag46_cache;
  static uint32_t s_tag46_epoch = 0u;
  const uint32_t cur_epoch = g_light_draw_epoch.load(std::memory_order_acquire);
  if (cur_epoch != s_tag46_epoch) {
    s_tag46_epoch = cur_epoch;
    s_tag46_cache.clear();
  }

  for (uint32_t slot = table_begin; slot + 4u <= table_end; slot += 4u) {
    const uint32_t view = load32(slot);
    if (!plausible(view)) {
      continue;
    }

    if (base[view + 3692u] == 0u) {
      base[view + 3692u] = 1u;
      ++warmed;
    }

    const uint32_t list = view + 3412u;
    const uint32_t nodes_begin = load32(list + 4u);
    const uint32_t nodes_end = load32(list + 8u);
    if (!plausible(nodes_begin) || nodes_end < nodes_begin ||
        (nodes_end - nodes_begin) % 24u != 0u) {
      continue;
    }
    if ((nodes_end - nodes_begin) / 24u > kMaxNodes) {
      if (++refused_nodes <= 8u || (refused_nodes & (refused_nodes - 1u)) == 0u) {
        REXLOG_WARN("Refii null-frame: view 0x{:08X} node list spans {} entries, over the {} "
                    "torn-read ceiling — SKIPPED, its texture boxes go unstated (#{})",
                    view, (nodes_end - nodes_begin) / 24u, kMaxNodes, refused_nodes);
      }
      continue;
    }

    uint64_t obj_sig = 0ull;
    for (uint32_t node = nodes_begin; node + 24u <= nodes_end; node += 24u) {
      if (load32(node) == 46u) {
        const uint32_t objects_begin = load32(node + 12u);
        const uint32_t objects_end = load32(node + 16u);
        obj_sig = (obj_sig * 1315423911ull) ^
                  (static_cast<uint64_t>(objects_begin) << 32) ^ objects_end;
      }
    }

    Tag46ViewCache& view_cache = s_tag46_cache[view];
    if (view_cache.all_satisfied && view_cache.nodes_begin == nodes_begin &&
        view_cache.nodes_end == nodes_end && view_cache.objects_sig == obj_sig) {
      continue;
    }

    bool view_all_satisfied = true;
    for (uint32_t node = nodes_begin; node + 24u <= nodes_end; node += 24u) {
      if (load32(node) != 46u) {
        continue;
      }

      const uint32_t objects_begin = load32(node + 12u);
      const uint32_t objects_end = load32(node + 16u);
      if (!plausible(objects_begin) || objects_end < objects_begin) {
        view_all_satisfied = false;
        continue;
      }
      if ((objects_end - objects_begin) / 4u > kMaxObjects) {
        if (++refused_objects <= 8u || (refused_objects & (refused_objects - 1u)) == 0u) {
          REXLOG_WARN("Refii null-frame: view 0x{:08X} holder array spans {} entries, over the {} "
                      "torn-read ceiling — SKIPPED, those textures stay unready (#{})",
                      view, (objects_end - objects_begin) / 4u, kMaxObjects, refused_objects);
        }
        view_all_satisfied = false;
        continue;
      }

      for (uint32_t at = objects_begin; at + 4u <= objects_end; at += 4u) {
        const uint32_t holder = load32(at);
        if (!plausible(holder) || load32(holder + 4u) != 46u) {
          continue;
        }

        const uint32_t box = load32(holder + 80u);
        if (!plausible(box)) {
          view_all_satisfied = false;
          continue;
        }
        if (load32(box + 8u) == 0u) {
          store32(box + 8u, 1u);
          ++boxes;
        }
      }
    }
    view_cache.nodes_begin = nodes_begin;
    view_cache.nodes_end = nodes_end;
    view_cache.objects_sig = obj_sig;
    view_cache.all_satisfied = view_all_satisfied;
  }

  if (frames % 300u == 1u) {
    REXLOG_INFO("Refii null-frame: frames={} views warmed={} boxes stated={} refused nodes={} "
                "objects={}", frames, warmed, boxes, refused_nodes, refused_objects);
  }
}

REX_EXTERN(rex_lhRenderer_Tag8_11) {
  REX_FUNC_PROLOGUE();
  if (!GuestRenderWanted() && refii_bridge_is_classic_renderer() == 0) {
    ctx.r3.u64 = 0u;
    return;
  }
  __imp__rex_lhRenderer_Tag8_11(ctx, base);
}

REX_EXTERN(rex_lhRenderer_ShadowAtlas16) {
  REX_FUNC_PROLOGUE();
  if (!GuestRenderWanted() && refii_bridge_is_classic_renderer() == 0) {
    ctx.r3.u64 = 0u;
    return;
  }
  __imp__rex_lhRenderer_ShadowAtlas16(ctx, base);
}

REX_EXTERN(rex_lhRenderer_LightMgr) {
  REX_FUNC_PROLOGUE();
  if (!GuestRenderWanted() && refii_bridge_is_classic_renderer() == 0) {
    ctx.r3.u64 = 0u;
    return;
  }
  __imp__rex_lhRenderer_LightMgr(ctx, base);
}

REX_EXTERN(rex_lhRenderer_Tag24Atmos) {
  REX_FUNC_PROLOGUE();
  if (!GuestRenderWanted() && refii_bridge_is_classic_renderer() == 0) {
    ctx.r3.u64 = 0u;
    return;
  }
  __imp__rex_lhRenderer_Tag24Atmos(ctx, base);
}

REX_EXTERN(rex_lhRenderer_UpdateTag34Fades) {
  REX_FUNC_PROLOGUE();
  if (!GuestRenderWanted() && refii_bridge_is_classic_renderer() == 0) {
    ctx.r3.u64 = 0u;
    return;
  }
  __imp__rex_lhRenderer_UpdateTag34Fades(ctx, base);
}

// rex_ExpandBink lives in src/payload/src/core/d3d_no_gpu.cpp.

// ============================================================================================
// THE VIEW PRE-WARM, ANSWERED AT THE ASK. `sub_82A54500(view, now)` is the guest's "is this
// view's geometry resident?": while the view's warmed byte at +3692 is clear it walks every
// layer node under +3412 (`sub_82A547B0`, recursive) and loads each missing mesh LOD
// SYNCHRONOUSLY on the 3D Engine thread — `sub_82AA3DB8` -> `sub_8221CFE8` ->
// `sub_82AB49D0` -> `sub_82C75D30`, a `while (!GetStatus()) SleepEx(0, 1)` poll per load —
// and sets +3692 once every node is ready or `now - start` passes the timeout at +3704.
//
// Godot draws the geometry, so the answer is yes, and the sweep above already states it —
// one call too late: `sub_82181B68` runs this walk at 0x821C3AB0, before the draw at
// 0x821C3B38 in the same `sub_821C3858` frame, so a view created since the last frame gets
// // its whole first walk before the sweep sees it: seconds per new view, after every level
// // release and whenever a view is created in play. The scene ring's only consumer sits on
// // this thread, so the game thread parks in `sub_8222ABE0` for the duration and the world
// // freezes while Godot keeps drawing. Stating the byte here removes the walk entirely.
//
// The writes are the guest's own completion set at 0x82A54708-0x82A54724: `+3692 = 1`,
// `dbl_834BEC48 = 0`, and the inner render view's `+7232 = 250` when `+3676` names one.
// ============================================================================================
REX_EXTERN(rex_lhRenderView_UpdatePrewarm) {
  REX_FUNC_PROLOGUE();
  if (GuestRenderWanted()) {
    __imp__rex_lhRenderView_UpdatePrewarm(ctx, base);
    return;
  }

  const uint32_t view = ctx.r3.u32;
  if (view < 0x10000u || view >= 0xE0000000u) {
    return;
  }
  if (base[view + 3692u] != 0u) {
    return;
  }

  const auto load32 = [base](uint32_t at) {
    uint32_t raw;
    std::memcpy(&raw, base + at, sizeof(raw));
    return __builtin_bswap32(raw);
  };
  const auto store32 = [base](uint32_t at, uint32_t value) {
    const uint32_t raw = __builtin_bswap32(value);
    std::memcpy(base + at, &raw, sizeof(raw));
  };

  base[view + 3692u] = 1u;
  std::memset(base + refii::guest::Address(0x834BEC48u), 0, sizeof(double));
  const uint32_t inner = load32(view + 3676u);
  if (inner >= 0x10000u && inner < 0xE0000000u) {
    store32(inner + 7232u, 250u);
  }

  static uint32_t stated = 0;
  ++stated;
  if (stated <= 8u || (stated & (stated - 1u)) == 0u) {
    REXLOG_INFO("Refii view pre-warm stated for view 0x{:08X} (#{}) — the guest's synchronous "
                "LOD walk did not run", view, stated);
  }
}

