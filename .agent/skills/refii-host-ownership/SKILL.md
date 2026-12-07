---
name: refii-host-ownership
description: >-
  Architectural guide and strict checklist enforcing host-first ownership and
  eliminating unessential guest polling across Fable 2 and Fable 3. The guest
  is an authoritative simulation server only; Godot (C#) owns presentation,
  attached FX placement, animation playback, static world rendering, HUD/UI,
  lighting, and GPU Hi-Z culling locally at display refresh.
---

# Refii Host-First Ownership & Anti-Polling Guide

Use this skill whenever adding, modifying, or debugging C# (`Godot/`) or C++ (`src/runtime/`, `src/hostcore/`, `Fable2/`, `Fable3/`) gameplay/bridge code.

---

## 1. Core Architectural Boundary

| Layer | Owns Exclusively | Must NOT Do |
| :--- | :--- | :--- |
| **Guest (PPC Recomp + Native Hooks)** | Authoritative simulation: AI, quests, physics/collision, combat/script state, economy, save state, and **sparse structural/lifecycle state transitions** (`CREATE`, `ATTACH`, `DESPAWN`, `EntityBecameDynamic`, `DIRTY`). | Per-tick bone matrix folding for host-animated NPCs, particle curve/matrix sim in Modern mode, per-tick transform streaming for attached FX, or driving presentation frame-rate. |
| **Host (Godot 4 / C#)** | 100% presentation at display Hz: rendering, clip playback & skeleton pose folding, cloth/hair/crumble physics, particle/FX simulation & **attached FX placement**, static world rendering (`Engine_StaticWorldRegistry`), lighting/sky/weather interpolation, camera smoothing & local mouse-look, HUD/UI smoothing, GPU Hi-Z culling (`Engine_VisibilityOracle`). | Polling guest RAM/P-Invoke at display refresh (`_Process` without `Engine_GuestFrame.Changed`), overriding guest static-world ownership unilaterally, or requesting guest transforms to solve host attachment placement. |

---

## 2. Hard Bans (Forbidden Patterns)

1. **NO Per-Tick Guest Transform Streaming for Attached FX or Host-Simulated Effects**:
   - Never bypass or remove `if (e.attached_entity != 0u && e.emitted_initial_transform) return;` in [`stated_fx_events.cpp`](file:///c:/Users/Miki/Documents/programming/refii/src/runtime/src/core/stated_fx_events.cpp) to "fix" a stuck attached particle (such as the Hero Halo or carried torches).
   - The guest emits `CREATE` + `ATTACH(owner, target, dummy)` **once** (plus initial placement if non-bone). If an attached effect appears stuck at spawn, the bug is either a dropped `ATTACH` event, a stale bone/dummy resolution cache on the host (`Engine_EntityAttachments`), or an unlatched host-local offset (`initialTargetStated^-1 * initialEffectStated`) — never missing guest per-tick positions.
   - Similarly, once disarticulated crumble or cloth sim begins on the host, sample the initial guest pose **once** and simulate 100% locally on the host.

2. **NO Display-Hz Guest Polling or Raw Guest `Peek` Loops**:
   - Display-rate `_Process()` runs at 60–144+ Hz while the guest simulation steps at ~30 Hz. **Never** call `HostBridge.*` or `HostBridge.Peek*` every display frame unless an explicit `Engine_GuestFrame.Changed` guard gates the guest read (e.g., `GameWorld.Streaming.GetCameraAndMouseLook`, `GameUi`, `Fable3WorldIcons`, `Fable3Reticles`, `Fable3MapTable`, `GameInput.TryGetVibration`).
   - Do **not** fall back to polling entity poses (`HostBridge.GetEntityPose`) on settled bone attachments (`Engine_EntityAttachments`) or polling `GetEntityMorphState` at 1 Hz when idle; invalidate from dirty events or rig/part reference changes instead.
   - Short-circuit inactive systems (`GameCoopChannelPump` when offline, front-end dialogs when closed, HUD documents sharing a single `Engine_HudValues` snapshot).

3. **NO Unilateral C# Promotion of Guest Static World Entities**:
   - `Engine_StaticWorldRegistry` owns `.save` static buildings/props cleanly on the host.
   - Never call `NotifyEntityBecameDynamic` from C# dynamic node creation paths (`GameEntities`). C++ `StaticWorldEventKind.EntityBecameDynamic` (emitted when an entity genuinely moves or becomes an animated creature/morph) is the sole promotion authority. If `IsOwnedByStaticWorld(recordHash)` is true during pre-arm drain, skip dynamic `MeshInstance3D` creation completely.

4. **NO Hot-Loop Managed/Native Interop Allocations**:
   - Never allocate `NodePath` from strings (`GetNodeOrNull("Child")`, `proxy.Skeleton.IsEmpty`), `new Godot.Collections.Array<T>`, `SetMeta`/`GetMeta` Variant boxes, or per-document `Dictionary` copies inside entity or HUD frame loops. Cache child node references / `bool` flags and implement `FillHud(...)` in place.

---

## 3. Required Host-Ownership Patterns

1. **Event-Driven / Edge-Gated Transitions**:
   - Communicate attachment, lifecycle, morph/appearance dirtiness, and static-to-dynamic promotion via sparse event queues (`REFII_FX_EVENT_ATTACH`, `StaticWorldEventKind`, `AppearanceDirtyMask`) or generation counters (`morph_generation`, `owned_gen`).
   - Edge-gate stateful P/Invokes such as `SetTimeBaseFrozen` so native calls happen only when state flips.

2. **Host-Latched Local Offsets (`targetDrawn * latchedLocal`)**:
   - When an attached FX cannot bind to a named bone (`dummy == ""` or non-bone world offset), latch `latchedLocal = initialTargetStated.AffineInverse() * initialEffectStated` **once** on the host and evaluate `targetDrawn * latchedLocal` every display frame — zero guest transforms required.
   - When `ApplyEventTransform` receives split `HasPos`-only and `HasOrient`-only events, preserve the unchanged component rather than zeroing origin or resetting rotation to identity.

3. **Single Snapshot per Guest Frame Across Subsystems**:
   - Read shared guest state once per guest tick and share it across consumers: `GetPauseState()` keyed on `Engine_GuestFrame.Frame`, `GetHeroVitals()` shared across all `Engine_HudModPieces`, `ThemeStack` shared between `Engine_SkyEnvironmentNode` and `Engine_PaintedDaySets`, and `GetEntityInteriorMeshes` reused across interior/roof systems.

4. **Zero-Copy Native Hostbridge Short-Circuits**:
   - In `RefiiHostGetPoseDeltas` (F2 & F3), check `cache.MatchesPublishedBlockUnlocked(entity, published, req_flags)` **before** `ReadGuestWords` copies and byte-swaps bulk skeleton matrices (~7.7 KB/rig).
   - In `RefiiHostGetEntityMorphState` (F2 & F3), cache hashed morph buffers by pointer + `morph_generation`.
   - Inside entity walks (`fable2_entity_walk.h`, `fable3_entity_walk.h`), cache invariant `model_hash`, `is_mm`, and `has_interior` inside `PartitionState` instead of re-scanning entity components at 30 Hz.

---

## 4. Review Checklist

Before merging any C# or C++ change:
1. Are all guest reads (`HostBridge.*`, `Peek*`) gated on `Engine_GuestFrame.Changed`, dirty events, or generation changes (zero un-gated display-Hz polling)?
2. For any attached FX, cloth, crumble, or camera/UI interpolation bug: did you fix host placement/attachment/caching rather than streaming per-tick transforms from the guest?
3. Are C++ hostbridge getters short-circuiting on unchanged published pointers/generations *before* reading bulk guest memory?
4. Do static world entities stay exclusively under `Engine_StaticWorldRegistry` unless promoted by C++ `EntityBecameDynamic`?
5. Are hot entity/HUD loops free of per-frame `NodePath`, `Dictionary`, `Godot.Collections.Array`, and `SetMeta` GC allocations?
