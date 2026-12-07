---
name: refii-culling
description: >-
  Architectural guide and strict checklist for all visibility, occlusion,
  distance, shadow, and freeze-view culling in Refii. Enforces the single DRY
  GPU Hi-Z oracle (Engine_VisibilityOracle + Engine_HiZPyramidEffect) paired
  with CVar-driven variable distance cutoffs across Fable 2 and Fable 3, and
  forbids custom frustum cullers or CPU/Embree fallbacks.
---

# Refii Unified GPU Hi-Z & Variable-Distance Culling Guide

Use this skill whenever adding, modifying, or auditing any visibility check, LOD/distance cutoff, particle/cloth/NPC update gate, light/volumetric/shadow culling path, or Freeze View (Free-Cam) behavior in Refii (`Godot/` C# and GLSL compute shaders).

---

## 1. Core Mandate & Hard Bans

Every cullable subsystem in Refii (Fable 2 and Fable 3) MUST route through the single GPU Hi-Z visibility pipeline (**`Engine_VisibilityOracle`** + **`Engine_HiZPyramidEffect`**) combined with **CVar / quality-tier variable distance thresholds**.

1. **Single Visibility Authority (`Engine_VisibilityOracle`)**:
   - All frustum, variable-distance (`farDistanceMetres`), and depth-buffer occlusion checks run on the GPU against the `512 x 256` Reversed-Z min-depth pyramid (`fable_hiz_downsample.glsl` -> `fable_hiz_query.glsl`, exact `<= 4x4` `texelFetch`) over an **8,192-slot** buffer (`MaxSlots = 8192`, `BitWordCount = 256`, `1,024`-byte readback ring).
   - High-volume GPU-driven foliage uses `Engine_GpuIndirectFoliage` (`fable_multimesh_cull.glsl`) against the same Hi-Z pyramid.

2. **Forbidden Patterns (Hard Bans)**:
   - **NO Custom Frustum Cullers**: Never write per-subsystem frustum-plane loops, `Camera3D.GetFrustum()` checks, `Engine_ViewSphere.InsideAll` / `IsSphereInAnyView` loops, or ad-hoc `Plane[]` projections in subsystem code (Props, FX, Cloth, Lights, Volumetrics, Shadows, Displacement/Ripples). For transient AABBs without a slot (e.g., batched GPU/static props), use `Engine_VisibilityOracle.IsAabbInAnyView(in Aabb, farDistanceMetres)`.
   - **NO CPU / Embree Occlusion Fallbacks**: CPU Embree raycasting was retired permanently. Never reintroduce CPU ray-triangle occlusion or separate CPU visibility paths for desktop or mobile.
   - **NO Hardcoded Fixed Distance Cutoffs**: Distance limits (`EffectiveFreezeDistance`, `MaxFogRangeMetres`, shadow reach, LOD/freeze bounds) must come from CVars, quality presets, or `Engine_ShadowReach.CalculateShadowReach` — never silent magic constants that drift across subsystems or hardware tiers.
   - **NO Arbitrary Indoor/Interior Light Bans**: Do not hardcode "indoor = zero shadows" on point/spot lights or props/NPCs that are actually visible indoors (`VisibleNear` / `VisibleFar`). Indoor *sun/moon* shadows may be suppressed by `EvaluateSunShadowVisibility*`, while indoor lamp shadows remain active.

---

## 2. Subsystem Integration Guide

### Oracle Categories (All 7 Tracked in Dev Menu -> Culling Tab)

| Category | Producers | Key Distance / Bound Source |
| :--- | :--- | :--- |
| `Character` | `GameEntities` (NPCs, hero, creatures, doors/signs) | `GameEntities.ComputeSkinnedEntityWorldBounds` (`+0.06 m` door/sign pad) + entity freeze/draw range |
| `Cloth` | `Engine_ClothBody` | Parent character bounds + cloth freeze distance |
| `Fx` | `FableFx`, `Engine_FxDriver` | `Engine_FxSystem.ComputeFxOracleWorldBounds` (`0.75 m` compact fallback, emitted AABB `+ 0.20 m`, `ActiveBoundRadius` only if `> 0.05f`) + `Engine_FxSystem.EffectiveFreezeDistance` |
| `Light` | `Engine_LightShadowBudget` (`ComputeLightHiZProbe`) | Light attenuation radius + shadow budget CVar range |
| `Prop` | `Engine_StaticHiZCuller`, `Engine_PropStreamer` | Tight AABBs (`PropAabbPadMetres = 0.0f`, `BuildingAabbPadMetres = 0.04f`, `TerrainAabbPadMetres = 0.15f`) + `PropNearGuardMetres = 0.50f` / `BuildingNearGuardMetres = 0.75f` |
| `Volumetric` | `Engine_LightShadowBudget` (`ComputeVolumetricHiZProbe`, `VolumetricSlot`), `Engine_ModernMist` | `MaxFogRangeMetres` (`VolumetricFogScale > 0`) |
| `Water` | `Engine_WaterReflection` | Water surface/reflection AABB + planar reflection range |

### Integration Rules

1. **Tight World Bounds & Minimal Near-Guards**:
   - Register the *true* object AABB plus only the minimal surface padding needed (`MinCullableExtentMetres = 0.10f`). Inflated fallback bounds (e.g., `28 m` particle cubes) cause objects behind walls to stay `VisibleNear` and leak or animate invisibly.
   - For MultiMesh batches or FX emitters, pass the *single-item* or *active emitted* bounds — never an uninitialized container extent or wide cluster spread.
   - Mark interior meshes explicitly via `Engine_PropStreamer.IsInteriorMeshPath` (matches `"interior"`) so indoor structures receive prop-grade near-guards (`0.50 m`) rather than wide exterior building guards.

2. **Slot Lifecycle & Dirty-Write Hygiene**:
   - Store the `int slot` initialized to `-1`; call `Register(...)` once, `UpdateBounds(...)` only when center, half-extents, `nearGuardMetres`, or dynamic `farDistanceMetres` actually change, and `Unregister(slot)` deterministically on teardown/despawn so all 8,192 slots stay healthy.
   - Wake/sleep hysteresis (`SleepAfterFrames = 5`, camera triggers `RapidTurnDegrees = 12.0f` / `TeleportMetres = 3.0f`) is centralized inside `Engine_VisibilityOracle` — do not duplicate frame counters per subsystem.

---

## 3. Unified Directional Sun/Moon Shadow Culling

Directional shadow casters must use the single-source-of-truth helpers on `Engine_VisibilityOracle`:

- **`EvaluateSunShadowVisibilityForBounds(...)`** — for static/MultiMesh casters (`Engine_StaticHiZCuller`, `Engine_ShadowReach`).
- **`EvaluateSunShadowVisibility(...)`** — for Oracle-slotted dynamic casters (`GameEntities` NPCs, props).

Rules enforced by these helpers:
1. **Exact 16-Vertex Sun-Swept Convex Frustum Test**: `IsSunSweptPrismInFrustum` sweeps each caster AABB along the active sun/moon light direction up to its shadow reach distance and tests the exact 16-vertex prism against the camera frustum + `CalculateShadowReach(itemExtent)`. Never approximate this with a spherical distance loop.
2. **Per-Item Extent, Not Batch Spread**: When querying MultiMesh groups in `Engine_ShadowReach`, pass the **scaled single-item mesh extent** (`RegisterProp` item extent), not the aggregate batch AABB extent — otherwise tiny tabletop props inside a scattered cluster inherit huge shadow reach and leak across the map.
3. **Indoor Sun-Shadow Exclusion Preserves Indoor Lamp Shadows**:
   - When an indoor NPC or prop is *visible* (`VisibleNear` / `VisibleFar`), directional sun/moon shadow casting may be suppressed via `EvaluateSunShadowVisibility` (because sun rays cannot reach the enclosed interior).
   - **Never** globally toggle `CastShadow = Off` or hide `ShadowProxy.Visible` for *visible* indoor entities unless the entity itself is culled (`Occluded` / `FrustumCulled`), or indoor omni/spot lamp shadows will vanish.
   - Always call `Engine_ShadowSkeletons.SetOracleShadowSuppressed(...)` rather than poking `ShadowProxy.Visible` directly so `EndWalk()` cannot re-enable culled shadow proxies on the next frame.

---

## 4. Freeze View (Free-Cam) & Simulation/Animation Gating

1. **Always Resolve the Frozen Game View**:
   - Never query `GetViewport().GetCamera3D()` when running culling, distance checks, FX camera proximity, LOD, or shadow reach — when **Freeze View (Free-Cam)** is active, the viewport camera is the diagnostic spectator camera!
   - Always read **`Engine_Views.Primary(GetViewport())`** (used by `Engine_FxDriver`, `FableFx.Step`, `Engine_VisibilityOracle`, `Engine_ShadowReach`, and `GameEntities`).

2. **Freeze-Locking & Un-Hide Guards**:
   - When `Engine_CullingAudit.FreezeFreeCamActive` is `true`, culled nodes recorded in `_frozenHiddenIds` (`Engine_CullingAudit.IsNodeFrozenHidden`) **must stay hidden** even if gameplay logic triggers outfit swaps, attachment rebuilds, or FX restarts (e.g., `Engine_EntityAppearance.Apply`, `FableFx.EnforceFrozenVisibilityAll`).
   - Any object visible from the frozen primary view remains frozen-visible; anything culled (`Occluded` / `FrustumCulled`) stops both rendering **and** CPU animation/simulation (`inView` / `InViewForRepose`, `FableFx` step gating, `Engine_ClothBody` simulation, `Engine_DisplacementMeshes.AnyStaticShownIn`).

---

## 5. Indirect Foliage, DX12 Safety & Observability

1. **D3D12 Buffer Clear Safety**: Never issue non-zero-offset `rd.BufferClear` calls in compute culling/pyramid shaders (crashes D3D12 driver validation on Intel Arc / Vulkan parity). Follow `Engine_GpuIndirectFoliage` (`fable_multimesh_cull.glsl` Mode 2 GPU-side counter clear).
2. **Audit Exemptions & Zero Overhead When Off**: `Engine_CullingAudit` must allocate and scan nothing when `DeepAuditEnabled` is disabled, and exclude sky/celestial nodes (`IsAuditExemptNodeName`: `SunDisc`, `SunBeams`, `Moon*`, `SkyDome*`) and frozen-hidden nodes (`IsNodeFrozenHidden`) so Dev Menu leak counts stay accurate.
3. **Volumetric Shaft Telemetry**: Count culled volumetric light shafts in `Engine_LightShadowBudget` **before** `!f.Shown` early-outs so `HiZCulledVolumetricShafts` and the Culling tab remain truthful.

---

## 6. Verification & Review Checklist

Before merging any change touching visibility, distance cutoffs, shadows, or free-cam:

1. **Code Audit**: Confirm zero new `GetFrustum()`, `InsideAll`, `IsSphereInAnyView`, hardcoded magic distance cutoffs, or CPU raycast fallbacks.
2. **Headless Unit Test Safety**: Keep all pure culling/bound/shadow math on pure managed classes (`Engine_VisibilityOracle`, `Engine_FxSystem`, `Engine_ShadowReach`) — **never** on Godot `Node` subclasses containing `static readonly StringName` fields (such as `FableFx`), which trigger `.cctor()` AV crashes under headless `dotnet test`.
3. **Build & Test**:
   - `dotnet build Godot/refii-launcher.csproj` (0 warnings/errors, all GdUnit4Net tests passing per `refii-testing` skill).
   - `dotnet build Godot/refii-launcher.csproj -c ExportRelease` (0 warnings/errors).
4. **D3D12 + Vulkan Parity**: Run a D3D12 `--gpu-validation` check (verifying buffer barriers and `8192`-slot readback stability) alongside live `refii-live` (`refii_culling` / Dev Menu Culling tab) verification of all 7 Oracle categories, `Freeze View (Free-Cam)`, shadow counts, and 0 behind-wall leaks.
