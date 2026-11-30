# Implementation Plan: Android / PC DRY Unification & Cross-Platform Performance Recovery

## Goal Description

A full audit of the repository found **259 non-UID files** under `Godot/src/android/` and `Godot/src/Titles/Fable2/android/`, plus 17 Godot engine patches and multiple native C++/CMake splits. Only **~60 files** are genuinely Android/OS/APK/touchscreen-specific. The remaining ~200 files hold general CPU/GPU/VRAM optimizations, shader specializations, memory/region-leak fixes, UX features, and parallel copies of the game host, CVar registry, metadata tables, presets, and controller remapper — gated behind `Engine_Platform.IsAndroid` or quarantined in `Godot/src/android/`.

### Why the Split Happened (Root Cause)
1. **The Ratchet Test**: [AndroidSeparationTests.cs](file:///c:/Users/Miki/Documents/programming/refii/Godot/tests/Refii.Tests/AndroidSeparationTests.cs) + [AndroidSeparationBaseline.txt](file:///c:/Users/Miki/Documents/programming/refii/Godot/tests/Refii.Tests/AndroidSeparationBaseline.txt) forbid adding `IsAndroid` or `FABLE_LITE*` lines to shared files while completely exempting `Godot/src/android/` and `*_android.*`. Every time an optimization was discovered during phone profiling, dropping a new `Android*.cs` file into `Godot/src/android/` behind `if (!Engine_Platform.IsAndroid) return;` was the path of least resistance.
2. **Conflation of Four Orthogonal Axes**: OS/APK packaging, touchscreen form factor, Godot renderer/GPU capabilities, and hardware/quality tier were all collapsed into a single `Engine_Platform.IsAndroid` boolean.

```mermaid
flowchart LR
    subgraph Before["Current Architecture (Over-Split)"]
        B1["Engine_Platform.IsAndroid"] --> B2["OS / APK / JNI / Phone Compiler"]
        B1 --> B3["Touchscreen and Notch UI"]
        B1 --> B4["Mobile Renderer and BC/ASTC Format"]
        B1 --> B5["Low-RAM Tier, Lossless Perf, and Quality Tiers"]
    end

    subgraph After["Target Architecture (4 Orthogonal Axes)"]
        A1["OS / Platform Adapter (Godot/src/android/ ~60 files)"] --> A1D["JNI, SAF, APK, On-Device Clang, Bionic/NDK, Foreground Service"]
        A2["Input and Form Factor (Touch / Cutout)"] --> A2D["Touch Controls, Mod Pills, Display Cutout Safe Area"]
        A3["Renderer and GPU Capability (Forward+ vs Mobile, BC vs ASTC, D3D12)"] --> A3D["Mobile Highlight Fallback, Depth Capture, Patched Engine Switches, ASTC/EAC, LOD Strip Guard"]
        A4["Unified Quality and Memory Tiers (Shared Engine and Presets)"] --> A4D["Lossless Perf Always On, Low-RAM Tier, Unified Low/Med/High/Ultra Presets and Lite Shaders"]
    end
```

### Bidirectional Cost of the Split
- **What PC Missed**: Over **25+ lossless CPU, GPU, VRAM, disk, and memory-leak fixes** (including 3 region-transition memory/VRAM leaks never freed on PC, 14 per-frame Godot `Environment` interop crossings, `Node.Duplicate()` render-thread stalls, desktop hot-path C++ mutexes and 8-frame stack walks on every guest `free()`, a desktop input seqlock data race, frustum/rect-gated heat haze, auto building occlusion, lean tree vertex streams, skip-index rig/building holds, composite/source-key caches, bilinear render-scale mip-bias cancellation, and real-viewport Forward+ PSO warmup), plus major optional PC Low/Med/handheld wins (lite shader specializations, tree impostor cards saving up to 44–49% GPU in forests, live in-game graphics options, skip intro videos, portable save/log zips, idle power throttling).
- **What Android Missed (and Regressions Caused by Divergence)**:
  - [AndroidGameHost.cs](file:///c:/Users/Miki/Documents/programming/refii/Godot/src/android/AndroidGameHost.cs) bypasses [GameSession.cs](file:///c:/Users/Miki/Documents/programming/refii/Godot/src/game/GameSession.cs) and **omits all 13 Modern & Classic per-frame renderer pumps** (`Engine_ClassicViews.Begin`, `Engine_ModernDecals`, `Engine_ModernMist`, `Engine_LightZones`, `Engine_ClassicTheme`, `Engine_SkyOverlay`, `Engine_RoofCut`, `Engine_SnowPushes`, `Engine_FxMeshTwins`, `Engine_ModernFur`, `Engine_ModernDrunk`, `Engine_DisplacementMeshes`, `Engine_ClassicPath`), plus early frame-start `HostEntityWalk.Kick()`, in-game cutscenes/preview movies, driven guest clock pacing, `RegisterPlayer` recovery, crash/hang watchdogs, incremental front-end prebuild (`Engine_UiFrontEndPrebuild`), and Fable 3 multi-title support.
  - [AndroidLightTablePacking.cs](file:///c:/Users/Miki/Documents/programming/refii/Godot/src/android/AndroidLightTablePacking.cs) (ON by default on Android) **corrupts `row2.y` (`soft_r`)** introduced on PC for floating ambient soft-core lights, causing all non-lite Android shaders (`fur_shell`, `phong`, `fx_guest_particle_pixel`, `tree_canopy`, full trees) to read the light's **world Y coordinate** as `soft_r`!
  - [fable_lite_lighting.gdshaderinc](file:///c:/Users/Miki/Documents/programming/refii/Godot/src/android/fable_lite_lighting.gdshaderinc) missed PC's `cosine <= 0` early-out and `c2 * c2` fast path for `specular_power == 4.0`.
  - [standard_lite_baked_ao.gdshaderinc](file:///c:/Users/Miki/Documents/programming/refii/Godot/src/android/standard_lite_baked_ao.gdshaderinc) and [fable_lite_ground_ao.gdshaderinc](file:///c:/Users/Miki/Documents/programming/refii/Godot/src/android/fable_lite_ground_ao.gdshaderinc) missed PC's normal-aware prop contact AO (`fable_evaluate_prop_baked_ao_normal`) and grass/foliage inherited terrain AO.
  - [AndroidTextureRefresh.cs](file:///c:/Users/Miki/Documents/programming/refii/Godot/src/android/AndroidTextureRefresh.cs) bypassed PC's `Engine_TextureUpload.Layouts` cache and `Engine_RdHealth.CheckTextureValid`; [AndroidTexUploadCache.cs](file:///c:/Users/Miki/Documents/programming/refii/Godot/src/android/AndroidTexUploadCache.cs) omitted `Engine_EacTranscode.Version` from its cache key; [GameWorld.Android.cs](file:///c:/Users/Miki/Documents/programming/refii/Godot/src/android/GameWorld.Android.cs) has a premature `CompactOnce` side-effect bug and Mono crash hazard; [AndroidPadRemap.cs](file:///c:/Users/Miki/Documents/programming/refii/Godot/src/android/AndroidPadRemap.cs) duplicated `Engine_PadRemap` while breaking UI prompts and P2/mod bindings; [AndroidGpuTextureCache.cs](file:///c:/Users/Miki/Documents/programming/refii/Godot/src/android/AndroidGpuTextureCache.cs) is dead code (0 callers).
  - [Engine_TreeReach.cs](file:///c:/Users/Miki/Documents/programming/refii/Godot/src/android/Engine_TreeReach.cs) has an active bug silently defaulting desktop builds to `400 m` tree clipping and `0.65` LOD bias whenever keys are omitted from `refii.toml`.

---

## User Review Required

> [!IMPORTANT]
> **Seamless Alignment with Your Current Working Tree**: The repository currently has 38 modified files (targeting highlight overhaul, Round 3 entity/anim/FX perf, and the start of promoting `fx_cpu_fastpaths` and `entity_skip_index` to always-on). Every phase below builds cleanly on top of those edits without colliding with them.

> [!WARNING]
> **Critical D3D12 / Forward+ Constraints**:
> 1. **Surface LOD Stripping on D3D12**: [Engine_ArrayMeshes.cs](file:///c:/Users/Miki/Documents/programming/refii/Godot/src/Engine/core/Engine_ArrayMeshes.cs#L35-L40) strips all runtime surface `lods` on D3D12 (`godot#120857`, Intel Arc TDR). Runtime LOD generators (`Engine_MdlAutoLod`, `Engine_TerrainLod`, `Engine_TreeCardLods`, `AndroidCharacterFarLods`, `AndroidFurShellLods`) MUST short-circuit when `StripSurfaceLods` is true so D3D12 does not burn worker CPU/VRAM on discarded LODs (especially `AndroidCharacterFarLods`, which permanently bloats skinned vertex buffers by +7–25%). They will deliver full gains on Vulkan desktop and Mobile, and automatically unlock on D3D12 if upstream fixes `#120857`.
> 2. **Mandatory Shader Fixes Before Enabling Lite/TreeCard Shaders on Forward+ PC**: [tree_cards.gdshader](file:///c:/Users/Miki/Documents/programming/refii/Godot/src/android/tree_cards.gdshader#L74-L83) uses `ALPHA_SCISSOR_THRESHOLD` and `discard;` in `PASS_MODE_COLOR` (Intel Arc TDR hazard); [AndroidTreeCardAtlas.cs](file:///c:/Users/Miki/Documents/programming/refii/Godot/src/android/AndroidTreeCardAtlas.cs#L26) binds an empty `new Texture2Drd()` before capture; [terrain_lite_layers.gdshaderinc](file:///c:/Users/Miki/Documents/programming/refii/Godot/src/android/terrain_lite_layers.gdshaderinc#L63-L134) (`FABLE_LITE_TERRAIN_MAX_LAYERS`) uses indexed local arrays in loops (`OpVectorExtractDynamic` hazard); [mobile_highlight_composite_tested.gdshader](file:///c:/Users/Miki/Documents/programming/refii/Godot/src/android/mobile_highlight_composite_tested.gdshader#L29) calls implicit `texture()` inside a short-circuit `||`. All four are fixed in Phases 1 & 4 before exposing on PC.
> 3. **Official vs. Patched Godot 4.7.1**: Desktop runs official Godot 4.7.1, whereas Android templates apply 17 patches ([README.md](file:///c:/Users/Miki/Documents/programming/refii/tools/android/godot-patches/README.md)). Features requiring patches `0011`–`0017` are strictly Mobile-renderer/patch-detected (`ProjectSettings.HasSetting(...)`) and remain cleanly isolated under `Godot/src/Engine/renderer/mobile/`.

## Open Questions

> [!IMPORTANT]
> Please confirm your preferences on these four design decisions before execution begins:
>
> 1. **Execution Scope & Rollout Order**: Do you want to execute all 7 phases incrementally (verifying each phase cleanly), or start with **Phases 1–3** (all lossless PC performance/leak wins + critical Android bugfixes + capability-driven policies) first and evaluate before tackling **Phases 4–7** (shader tier decoupling, `AndroidGameHost`/`GameSession` merge, and unified presets/UI)?
> 2. **Unified Preset Ladder (`GraphicsPresets`)**: When merging `DesktopGraphicsPresets` and Android `GraphicsPresets`, should we adopt a single 5-tier ladder (**Very Low / Handheld**, **Low**, **Medium / Balanced**, **High**, **Ultra**) — where `Very Low` & `Low` use lite shaders + tree cards + aggressive LOD/culling on both weak PCs/iGPUs/Steam Deck and phones, while `High` & `Ultra` scale up to full Forward+/HDR/SDFGI on PC and high-end Android — with automatic capability clamping for unsupported renderer features?
> 3. **Live In-Game Graphics Options on PC**: Android already has a complete translucent live in-game Graphics Options overlay ([AndroidGraphicsOptions.cs](file:///c:/Users/Miki/Documents/programming/refii/Godot/src/android/AndroidGraphicsOptions.cs) + [AndroidDiagnosticButtons.cs](file:///c:/Users/Miki/Documents/programming/refii/Godot/src/android/AndroidDiagnosticButtons.cs)). Should we promote this to PC as well (e.g., accessible from the pause Options menu / hotkey), or keep in-game graphics tuning scoped to Android for now while unifying the underlying data model?
> 4. **`occlusion_culling = "auto"` Default on PC**: Auto building occlusion culling gives **-14% to -22% GPU** in towns (draws 1085→546) with **0 ms CPU cost** in forests/lakes. Should `"auto"` be **enabled by default** across desktop presets (after verifying zero popping around Forward+ town archways), or enabled in `Very Low`/`Low`/`Balanced` and opt-in for `High`/`Ultra`?

---

## Complete Audit Taxonomy (All 259 Android-Folder Files + Native Splits)

| Category | Count | Summary of Contents | Disposition |
|---|---:|---|---|
| **1. Lossless Cross-Platform Perf & Leak Fixes** | ~42 files + 6 C++ hooks | Lock-free C++ double-free guard, hot-path C++ trace/mutex removal, `Engine_UiArtClone`, `Engine_LevelCaches` leak fixes, `GameRegionRetirement`, `AndroidEnvironmentWrites`, `AndroidSkipIndexHolds`, `AndroidDisplacementGate/Rect`, `AndroidOcclusionAuto`, `AndroidTexSourceKeys`, `AndroidCompositeCache`, `AndroidLeanTreeStreams`, `AndroidBodyMerge`, `AndroidIndexOrder`, `AndroidClothLand`, `AndroidShadowTwinDither`, `AndroidInteriorSun`, `AndroidSkyGlobals`, `AndroidWaterZenith`, `Engine_FxDepthReads`, `Engine_FxFastPaths*`, `AndroidSwfCache`, `GamePubGames` letterbox, `Engine_PipelineWarmup` Forward+, bilinear mip-bias cancel | **Promote to shared `Godot/src/Engine/` & `src/`, remove `IsAndroid` gates** (Phases 1–2) |
| **2. Critical PC → Android Divergence Bugs** | ~10 areas | `AndroidGameHost` missing all 13 `GameSession` pumps, `AndroidLightTablePacking` corrupting `row2.y` (`soft_r`), `fable_lite_lighting` missing `pow4`/early-out, stale lite contact AO, `Engine_TreeReach` desktop fallback bug, `AndroidTexUploadCache` missing EAC version, `GameWorld.Android` `CompactOnce`/Mono bugs, `AndroidTextureRefresh` & `AndroidPadRemap` regressions, dead `AndroidGpuTextureCache` | **Fix & delete dead/duplicate code** (Phases 1, 3, 5) |
| **3. Hardware / Renderer / Capability-Driven** | ~28 files | GPU BC→ASTC/EAC transcode & disk caches, `LowRamMode` (`< 7–8 GiB`), cache/worker budgets (`Engine_BnkNestedCache`, `Engine_LevelReads`, `Engine_CorpsePolicy`), Mobile renderer fallbacks (`Engine_MobileHighlight`, `AndroidDepthCapture`, `Engine_StableLightCounts`, `AndroidNearFog`, `Engine_PostFxUnseen`, patched engine switches `0012`–`0017`) | **Move to `Engine/` or `Engine/renderer/mobile/`; gate on GPU/RAM/Renderer capability, not `IsAndroid`** (Phase 3) |
| **4. Quality-Tier Shaders, LODs & Gameplay UX** | ~55 files | `Engine_ShaderVariant` & `Engine_ShaderSpecialisation`, `fable/standard/terrain_lite_*.gdshaderinc`, `AndroidTreeCards` + `tree_cards.gdshader`, `AndroidFlatLeaves/Cutouts`, `AndroidVertexLitProps`, `AndroidGroundShading`, `AndroidCharacterShading/Cull/FarLods/Levers`, `AndroidFurShells/Lods`, `Engine_MdlAutoLod`, `Engine_TerrainLod`, `Engine_TreeCardLods/Reach/SwayFar`, `Engine_LevelProps.Foliage`, `Engine_ArrivalFit`, `AndroidFxLightLimit/Spawns`, `AndroidHudRate`, `AndroidFpsCounter`, `AndroidIdlePower`, `AndroidStartup`/skip-intro, `AndroidLogBundle`/`SaveTransfer`, `vibration_strength`, `GameJoypadButtonCapture` | **Move to shared `Engine/` & `game/`; fix D3D12 hazards; expose via unified quality ladder & settings** (Phases 4–6) |
| **5. Host, Settings & Preset Duplication** | ~24 files | `AndroidGameHost` vs `GameWindow`/`GameSession`, `RuntimeCVarsAndroid` (161 defs) vs `RuntimeCVarSet` (150 defs), `AndroidSettingNames/Layout` vs `DesktopSettingMetadata`, `GraphicsPresets` vs `DesktopGraphicsPresets`, `AndroidGraphicsOptions`/`QuickSettings`/`RestartNotes` | **Consolidate into single shared host core, CVar registry, metadata table & preset engine** (Phases 5–6) |
| **6. Truly Android / OS / Touch-Only** | ~60 files + NDK C++ | On-device compiler & SAF installer (`AndroidPhoneCompiler`, `AndroidGameInstaller`, `AndroidInstall*`, `AndroidCompileCache`, `AndroidPhoneLauncher`, `AndroidBundledMods`, `AndroidHardMods`, `AndroidModPicker`, `installer/*.java`, `native/refii_gc_preinit.c`, `Android.targets`), Touch UI & cutout (`AndroidTouch*`, `*.Touch.cs`, `Engine_HudView.Android.cs`, `Fable2HudLayout.Android.cs`), Android OS/JNI/APK glue (`AndroidLastExit`, `AndroidTombstone`, `AndroidNativeLog`, `AndroidRenderThread`, `AndroidGuestPlacement`, `AndroidLoadPlacement`, `AndroidSystemKeys`, `Engine_HandheldRumble`, `GitHubApi.Android`, `Engine_AppRoot/AudioOutput/NativeLibraries/GameAssets.Android`), NDK/Bionic C++ shims (`host_backtrace_android.cpp`, `lifecycle_android.cpp`, `rexglue-net/shadow/` Bionic compat) | **Keep cleanly isolated in `Godot/src/android/` & `*_android.*`** (Phase 7) |

*(Plus ~40 companion `.import`/icon/scene/small helper files accounted for across those buckets.)*

---

## Proposed Changes

The refactoring is structured into **7 independently buildable, testable, and shippable phases**, ordered from lowest-risk/highest-value wins to deeper architectural consolidation.

---

### Phase 1: Native C++ Hot-Path Unification & Critical Bidirectional Bugfixes

Eliminate hot-path desktop penalties hidden behind `#if !defined(__ANDROID__)`, fix the desktop controller seqlock UB, fix the active `Engine_TreeReach` desktop default bug, and repair the critical PC→Android regressions caused by the split.

#### [MODIFY] [babel_text_hooks.cpp](file:///c:/Users/Miki/Documents/programming/refii/Fable2/src/vfs/src/hooks/babel_text_hooks.cpp) & [DELETE] [babel_text_hooks_android.cpp](file:///c:/Users/Miki/Documents/programming/refii/Fable2/src/vfs/src/hooks/babel_text_hooks_android.cpp) & [MODIFY] [CMakeLists.txt](file:///c:/Users/Miki/Documents/programming/refii/Fable2/src/vfs/CMakeLists.txt)
- Make Android's lock-free 64K-slot atomic hash table (`std::array<std::atomic<uint32_t>, 65536>`, 256 KB, zero mutexes, zero 8-frame guest stack walks) the **default on all platforms** for `rex_lhHeap_Alloc`/`rex_lhHeap_Free`.
- Gate the legacy mutex + 8-frame `GuestChain` stack-walk `std::unordered_map` (~130 MB) behind an opt-in env var `REFII_DOUBLE_FREE_BACKTRACE=1` (read once at startup).
- Delete `babel_text_hooks_android.cpp` and remove the `if(ANDROID)` branch in `Fable2/src/vfs/CMakeLists.txt:165-168`.

#### [MODIFY] [game_init_trace.cpp](file:///c:/Users/Miki/Documents/programming/refii/Fable2/src/vfs/src/hooks/game_init_trace.cpp), [gui_natives.cpp](file:///c:/Users/Miki/Documents/programming/refii/Fable2/src/vfs/src/hooks/gui_natives.cpp), [particle_transform.cpp](file:///c:/Users/Miki/Documents/programming/refii/Fable2/src/vfs/src/hooks/particle_transform.cpp), [rex_bridge_host.cpp](file:///c:/Users/Miki/Documents/programming/refii/src/runtime/src/core/rex_bridge_host.cpp), [host_path_file.cpp](file:///c:/Users/Miki/Documents/programming/refii/rexglue-net/shadow/rexglue-sdk/src/filesystem/devices/host_path_file.cpp)
- `game_init_trace.cpp:70-80`: Pass `rex_lhCharString_CtorConcat` straight through on all platforms (or guard with relaxed load / opt-in env flag) instead of two atomic RMWs per guest string concat on desktop.
- `gui_natives.cpp:279-291`: Gate the `static std::mutex` + `unordered_map` first-seen `GUI.*` logger behind an opt-in diagnostic flag (`REFII_TRACE_GUI_NATIVES=1`) instead of `#if !defined(__ANDROID__)`.
- `particle_transform.cpp:65-92`: Gate `NoteFxPosition`/`NoteFxOrientation` coverage counters on a relaxed runtime debug flag (toggled by `GameDebugServer` / `GameFx._report`) instead of `#if !defined(__ANDROID__)`.
- `rex_bridge_host.cpp:516-527`: Remove unconditional `g_fast_reads`/`g_locked_reads` atomic cache-line bouncing on every `mftb` on desktop (gate on diagnostic counter flag or remove).
- `host_path_file.cpp:15-90`: Remove the one-off `#if defined(__ANDROID__)` `[android-save-io]` trace block (or replace with generic env var `REFII_TRACE_SAVE_IO`).

#### [MODIFY] [host_input.cpp](file:///c:/Users/Miki/Documents/programming/refii/src/host/host_input.cpp) & [refii_app_android.h](file:///c:/Users/Miki/Documents/programming/refii/src/host/refii_app_android.h)
- Use `snapshot_mutex` (or atomic-packed state) on **all platforms** in `host_input.cpp:37-125`, fixing the desktop non-atomic struct copy data race (UB) and enabling tracked controller read receipts (`ObserveStateCopy`) cross-platform for Phase 5's `GameJoypadButtonCapture`.
- Allow `IsFlatGameDump` check unconditionally in `refii_app.h` (zero downside on desktop, supports flat dumps anywhere).

#### [MODIFY] [Engine_TreeReach.cs](file:///c:/Users/Miki/Documents/programming/refii/Godot/src/android/Engine_TreeReach.cs)
- **Fix active desktop default bug** (lines 112 & 126): Change fallback defaults from `0.65f` / `400f` to **`1f`** (`TreeLodBias`) and **`0f`** (`TreeFarReach`, unlimited), matching [RuntimeCVarSet.cs](file:///c:/Users/Miki/Documents/programming/refii/Godot/src/launcher/settings/RuntimeCVarSet.cs#L269-L273) and all Android presets (`GraphicsPresets.cs:427`).

#### [MODIFY] [AndroidLightTablePacking.cs](file:///c:/Users/Miki/Documents/programming/refii/Godot/src/android/AndroidLightTablePacking.cs), [Engine_LightTable.cs](file:///c:/Users/Miki/Documents/programming/refii/Godot/src/Engine/Lighting/Engine_LightTable.cs), [fable_lite_light_record.gdshaderinc](file:///c:/Users/Miki/Documents/programming/refii/Godot/src/android/fable_lite_light_record.gdshaderinc), [fable_lite_lighting.gdshaderinc](file:///c:/Users/Miki/Documents/programming/refii/Godot/src/android/fable_lite_lighting.gdshaderinc), [standard_lite_baked_ao.gdshaderinc](file:///c:/Users/Miki/Documents/programming/refii/Godot/src/android/standard_lite_baked_ao.gdshaderinc), [fable_lite_ground_ao.gdshaderinc](file:///c:/Users/Miki/Documents/programming/refii/Godot/src/android/fable_lite_ground_ao.gdshaderinc), [mobile_highlight_composite_tested.gdshader](file:///c:/Users/Miki/Documents/programming/refii/Godot/src/android/mobile_highlight_composite_tested.gdshader)
- **Fix critical `AndroidLightTablePacking` corruption**: Stop overwriting `row2` (which carries `soft_r` for non-lite shaders!) — store the packed single-row record in `row3` (height 4 instead of 3 when packed) so `row2.y = soft_r` remains intact for all non-lite shaders (`fur_shell`, `phong`, `fx_guest_particle_pixel`, `tree_canopy`, full trees), and preserve `soft_r` / `fable_specular_ambient_weight` cleanly.
- **Sync `fable_lite_lighting.gdshaderinc:146-147`**: Add PC's `if (cosine <= 0.0) return vec3(0.0);` early-out and `abs(specular_power - 4.0) < 1e-3 ? c2 * c2 : pow(...)` fast path from [fable_lighting.gdshaderinc](file:///c:/Users/Miki/Documents/programming/refii/Godot/src/Engine/material/fable_lighting.gdshaderinc#L1032-L1040).
- **Sync lite contact AO**: Update `standard_lite_baked_ao.gdshaderinc` and `fable_lite_ground_ao.gdshaderinc` to match PC's normal-aware `fable_evaluate_prop_baked_ao_normal` (`bilin_occ * boost`, underside rejection, outward offset) and grass/foliage inherited terrain AO.
- **Fix `mobile_highlight_composite_tested.gdshader:29`**: Replace `texture(layer_tex, uv)` inside the short-circuit `||` expression with `textureLod(layer_tex, uv, 0.0)` and add it to [Dx12AndMemoryOptimizationTests.cs](file:///c:/Users/Miki/Documents/programming/refii/Godot/tests/Refii.Tests/Dx12AndMemoryOptimizationTests.cs#L775).
- **Fix `Engine_MobileHighlight.cs` occlusion drift**: Pass `centreDepth` when Mobile lacks silhouette depth clipping (or add depth clipping in `mobile_highlight_bleed.gdshader` when `fx_scene_depth_valid > 0.5`).

#### [MODIFY] [AndroidTexUploadCache.cs](file:///c:/Users/Miki/Documents/programming/refii/Godot/src/android/AndroidTexUploadCache.cs), [GameWorld.Android.cs](file:///c:/Users/Miki/Documents/programming/refii/Godot/src/android/GameWorld.Android.cs), [GameWorld.cs](file:///c:/Users/Miki/Documents/programming/refii/Godot/src/game/GameWorld.cs) & [DELETE] [AndroidGpuTextureCache.cs](file:///c:/Users/Miki/Documents/programming/refii/Godot/src/android/AndroidGpuTextureCache.cs)
- Include `Engine_EacTranscode.Version` in `AndroidTexUploadCache.RecipeFor()` (lines 453–458).
- Fix `GameWorld.Android.cs`:
  - Remove the premature `GCSettings.LargeObjectHeapCompactionMode = CompactOnce` probe in `AndroidCompactsLargeObjects()` (only arm `CompactOnce` immediately before `GC.Collect()`, inside a `try/catch (PlatformNotSupportedException)` that ALSO covers `PumpLohHighWatermark()` for Mono safety).
  - Ensure `CollectWithoutCompaction()` does **not** skip `Engine_HeroTextureMorph.TrimDecodedSources()`, `Engine_TerrainSplatMaterial.ClearSharedCache()`, `GC.WaitForPendingFinalizers()`, and `_lohBaselineBytes` reset.
- Delete dead `AndroidGpuTextureCache.cs` (0 callers) and remove its zeroed status fields from `AndroidGameHost.cs:563-565`.

---

### Phase 2: Lossless PC Engine, Memory, Cache & Render Performance Promotions

Promote every verified **zero-visual-change** optimization out of `Godot/src/android/` into shared `Godot/src/Engine/` and `Godot/src/game/`, removing `Engine_Platform.IsAndroid` gates and wiring them into the desktop game loop.

#### 2A. Cross-Region Memory & Lifecycle Hygiene (Fixes Real PC Leaks & Hitches)
- **[MODIFY] [Engine_LevelCaches.cs](file:///c:/Users/Miki/Documents/programming/refii/Godot/src/Engine/core/Engine_LevelCaches.cs)** + fold in [Engine_LevelCaches.Android.cs](file:///c:/Users/Miki/Documents/programming/refii/Godot/src/android/Engine_LevelCaches.Android.cs), [Engine_LevelBakedLighting.Android.cs](file:///c:/Users/Miki/Documents/programming/refii/Godot/src/android/Engine_LevelBakedLighting.Android.cs), and move [Engine_RegionReferences.cs](file:///c:/Users/Miki/Documents/programming/refii/Godot/src/android/Engine_RegionReferences.cs) → `Godot/src/Engine/core/`:
  - Unconditionally call `Engine_HeroTextureMorph.ReleaseRegionTextures()`, `Engine_ClothPieces.Invalidate()`, `Engine_LevelBakedLighting.ReleaseRegionReferences()`, and `AndroidTreeCards.Forget()` on every region transition (fixes 3 real cross-region memory/VRAM leaks on PC!).
- **[MOVE] [GameRegionRetirement.cs](file:///c:/Users/Miki/Documents/programming/refii/Godot/src/android/GameRegionRetirement.cs)** → `Godot/src/game/GameRegionRetirement.cs` & **[MODIFY] [GameWorld.cs](file:///c:/Users/Miki/Documents/programming/refii/Godot/src/game/GameWorld.cs)**:
  - Use `GameRegionRetirement` on **all platforms** (waits for `Engine_RegionWorkers.GlobalActive == 0`, flushes `QueueFree()` deletion frames, frees abandoned late `_builtRegion` nodes, runs finalizer passes off the main thread).
  - Adopt `EntityReportLimit = 1` (at frame 30 under loading cover) on PC too, eliminating 10 periodic main-thread `TraceEntities` diagnostic hitches during the first minute of play.
- **[MODIFY] [AndroidMemoryRelease.cs](file:///c:/Users/Miki/Documents/programming/refii/Godot/src/android/AndroidMemoryRelease.cs)** → split lossless memory hygiene into `Godot/src/Engine/core/Engine_MemoryHygiene.cs`:
  - Promote `LevelAnimatorOneClip` (`Engine_LevelEntities.cs:230`), `ForgetMeshCopies` (drop cold CPU `Engine_MdlSurfaceArrays` after region load), `ResolveClothPart` (drop CPU mesh copy after cloth bind), and weak-ref `Engine_NewGameInventory` (~40 MB / 330k objects freed once past New Game).
- **[MOVE & RENAME] [AndroidSwfCache.cs](file:///c:/Users/Miki/Documents/programming/refii/Godot/src/android/AndroidSwfCache.cs)** → `Godot/src/Engine/swf/Engine_SwfCache.cs` & **[MODIFY] [Engine_TexSettings.cs](file:///c:/Users/Miki/Documents/programming/refii/Godot/src/Engine/tex/Engine_TexSettings.cs#L520)**:
  - Enable `SweepOtherBuilds` (fixes PC leaking 88–280 MB per pub-game board on every build) and `DeflateStream` (`Fastest`, ~70% smaller `*_shapes.bin`) on all platforms; default `pubgame_release_on_close = true` everywhere outside `testhost`.

#### 2B. Lossless CPU, Interop & Entity Walk Wins
- **[MOVE] [Engine_UiArtClone.cs](file:///c:/Users/Miki/Documents/programming/refii/Godot/src/android/Engine_UiArtClone.cs)** → `Godot/src/Engine/ui/Engine_UiArtClone.cs` & **[MODIFY] [Engine_UiTheme.cs](file:///c:/Users/Miki/Documents/programming/refii/Godot/src/Engine/ui/Engine_UiTheme.cs#L203)**:
  - Remove `Engine_Platform.IsAndroid ? ... : Duplicate()` gate; use `Engine_UiArtClone.Clone()` everywhere (eliminates synchronous render-thread `get_property_list()` round-trips on PC `--render-thread separate`!).
- **[MOVE & RENAME] [AndroidEnvironmentWrites.cs](file:///c:/Users/Miki/Documents/programming/refii/Godot/src/android/AndroidEnvironmentWrites.cs)** → `Godot/src/Engine/Lighting/Engine_EnvironmentWrites.cs`:
  - Remove `IsAndroid` gate at line 37, eliminating 14 per-frame Godot C#↔C++ `Environment` interop calls on PC (`Engine_LevelLighting.cs:668,735`).
- **[MOVE & RENAME] [AndroidSkipIndexHolds.cs](file:///c:/Users/Miki/Documents/programming/refii/Godot/src/android/AndroidSkipIndexHolds.cs)** + fold `HoldRigProps`/`HoldBuildings` from [GameEntities.Android.cs](file:///c:/Users/Miki/Documents/programming/refii/Godot/src/android/GameEntities.Android.cs) → `Godot/src/game/GameEntities.SkipIndexHolds.cs`:
  - Enable `HoldRigProps = true` and `HoldBuildings = true` alongside your working-tree `SkipIndexEnabled = true`, and sync `NextRowIsFast` with PC's `!_disarticulated` / `!_pendingCrumble` guards.
  - Note: Keep `TryDeferOffscreen` (`AndroidOffscreenRigs`) **OFF on PC** (conflicts with working-tree `offscreenAnim.Begin` at `GameEntities.cs:2208`, lossy, and auto-disabled under sun shadows).
- **[MOVE] [Engine_FxFastPaths.cs](file:///c:/Users/Miki/Documents/programming/refii/Godot/src/android/Engine_FxFastPaths.cs)**, **[Engine_FxSystem.FastPaths.cs](file:///c:/Users/Miki/Documents/programming/refii/Godot/src/android/Engine_FxSystem.FastPaths.cs)**, **[FableFx.FastPaths.cs](file:///c:/Users/Miki/Documents/programming/refii/Godot/src/android/FableFx.FastPaths.cs)** → `Godot/src/Engine/fx/` (already always-on in your working tree!).
- **[MOVE & RENAME] [AndroidClothLand.cs](file:///c:/Users/Miki/Documents/programming/refii/Godot/src/android/AndroidClothLand.cs)** → `Godot/src/Engine/physics/Engine_ClothLand.cs`:
  - Wire `Apply()` in shared host startup so PC gets pre-draw cloth landing overlap (`RenderingServer.FramePreDraw`).
- **[MOVE & RENAME] [AndroidBodyMerge.cs](file:///c:/Users/Miki/Documents/programming/refii/Godot/src/android/AndroidBodyMerge.cs)** → `Godot/src/Engine/models/Engine_BodyMerge.cs`:
  - Remove `IsAndroid` gate and default `true` on all platforms (exact LOD union merge; merges same-material character pieces even on D3D12 where LODs are stripped!).
- **[MOVE & RENAME] [AndroidIndexOrder.cs](file:///c:/Users/Miki/Documents/programming/refii/Godot/src/android/AndroidIndexOrder.cs)** → `Godot/src/Engine/models/Engine_IndexOrder.cs`:
  - Remove `IsAndroid` gate, skip LOD list optimization when `Engine_ArrayMeshes.StripSurfaceLods` is true, and benchmark load-time cost before defaulting on.
- **[MODIFY] [GameFx.cs](file:///c:/Users/Miki/Documents/programming/refii/Godot/src/game/GameFx.cs#L1161)** + [GameFx.Android.cs](file:///c:/Users/Miki/Documents/programming/refii/Godot/src/android/GameFx.Android.cs):
  - Skip per-spawn `$"LiveFx_{key:X8}"` naming on all platforms (`SpawnsUnnamed`, verified 0 lookups of `LiveFx_`).
- **[MODIFY] [Engine_UiScreenFade.cs](file:///c:/Users/Miki/Documents/programming/refii/Godot/src/Engine/ui/Engine_UiScreenFade.cs#L113)** + [GamePubGames.cs](file:///c:/Users/Miki/Documents/programming/refii/Godot/src/Titles/Fable2/game/GamePubGames.cs#L93) + [GameUi.cs](file:///c:/Users/Miki/Documents/programming/refii/Godot/src/Titles/Fable2/game/GameUi.cs#L2566):
  - Always cull invisible screen fade (`alpha < 0.5f / 255f`) without needing `canvas_lean`.
  - Unconditionally attach `GamePubGames.Letterbox` (moved out of `GamePubGames.Android.cs`, fixing 21:9/32:9 PC ultrawide bleed, and guard `QueueRedraw()` so it only redraws when `PubGameStageFit.Placed` or viewport size changes).
  - Remove redundant `IsAndroid` argument from `Engine_UiComponentLibrary.ShouldSkipStartupExport` (`GameUi.cs:2566`).

#### 2C. Lossless GPU Bandwidth, Disk Cache & Warmup Wins
- **[MOVE & RENAME] [AndroidDisplacementGate.cs](file:///c:/Users/Miki/Documents/programming/refii/Godot/src/android/AndroidDisplacementGate.cs)** + **[AndroidDisplacementRect.cs](file:///c:/Users/Miki/Documents/programming/refii/Godot/src/android/AndroidDisplacementRect.cs)** → `Godot/src/Engine/fx/Engine_DisplacementGate.cs` & `Engine_DisplacementRect.cs`:
  - Remove `IsAndroid` gates; eliminate `Type.GetField(..., BindingFlags.NonPublic)` reflection by exposing clean `internal` properties on [Engine_FxDisplacement.cs](file:///c:/Users/Miki/Documents/programming/refii/Godot/src/Engine/fx/Engine_FxDisplacement.cs); replace the fragile `ProcessPriority = int.MaxValue - 1` `AndroidDisplacementFrameEnd` node with a deterministic post-`Engine_DisplacementMeshes.Pump()` / `Engine_FrameEndNode` call.
  - Huge desktop win at 1440p/4K `RGBA16F` (eliminates up to 66 MB/frame back-buffer copy when heat haze is off-screen, and cuts copy/apply to ~10–30% of screen when in view). Verify D3D12 sub-rect `BackBufferCopy` on `UseHdr2D = true` before defaulting rect mode on D3D12.
- **[MOVE & RENAME] [AndroidOcclusionAuto.cs](file:///c:/Users/Miki/Documents/programming/refii/Godot/src/android/AndroidOcclusionAuto.cs)** → `Godot/src/Engine/level/Engine_OcclusionAuto.cs` + move `AddBuildingOccluder` from [Engine_PropStreamer.Android.cs](file:///c:/Users/Miki/Documents/programming/refii/Godot/src/android/Engine_PropStreamer.Android.cs) into `Engine_PropStreamer.cs`:
  - Enable `occlusion_culling = "auto"` (50 m town activation / 75 m deactivation) on all platforms instead of mutating `occlusion_culling` between `Bool` (desktop) and `String` (Android).
- **[MOVE & RENAME] [AndroidTexSourceKeys.cs](file:///c:/Users/Miki/Documents/programming/refii/Godot/src/android/AndroidTexSourceKeys.cs)** → `Godot/src/Engine/tex/Engine_TexSourceKeys.cs`:
  - Remove `IsAndroid` gate so PC skips reading & SHA-256 hashing thousands of shipped `.tex` blobs from `.bnk` files on repeat loads (already safe for mods/overrides). Extend to cover `Engine_TexEnhance.Enabled` by deriving `DerivedKey` from `BaseKey`.
- **[MOVE & RENAME] [AndroidCompositeCache.cs](file:///c:/Users/Miki/Documents/programming/refii/Godot/src/android/AndroidCompositeCache.cs)** + [Engine_PreparedImageFile.cs](file:///c:/Users/Miki/Documents/programming/refii/Godot/src/android/Engine_PreparedImageFile.cs) → `Godot/src/Engine/tex/Engine_CompositeCache.cs` & `Engine_PreparedImageFile.cs`:
  - Fix the two bugs found in audit first: (1) return `Image` inside `PreparedComposite` from worker `TryLoad` instead of synchronous cross-thread `CreateTexture`, and (2) offload `TryWrite` to a background write queue and avoid re-entering `Engine_ServerSyncs.RunGpuUpload` inside `CommitOnMainThread()`. Then remove the `IsAndroid` gate so PC avoids rebuilding 80–130 character composites on every load!
- **[MOVE & RENAME] [AndroidLeanTreeStreams.cs](file:///c:/Users/Miki/Documents/programming/refii/Godot/src/android/AndroidLeanTreeStreams.cs)** → `Godot/src/Engine/models/Engine_LeanTreeStreams.cs`:
  - Remove `IsAndroid` gate and default `true` in Modern/Fable modes (`!Engine_ClassicMaterial.Active`): shrinks tree vertex size from **~76 B → ~32 B** (bit-for-bit identical).
- **[MOVE & RENAME] [AndroidShadowTwinDither.cs](file:///c:/Users/Miki/Documents/programming/refii/Godot/src/android/AndroidShadowTwinDither.cs)** + [shadow_caster_whole.gdshader](file:///c:/Users/Miki/Documents/programming/refii/Godot/src/android/shadow_caster_whole.gdshader) → `Godot/src/Engine/level/` & `Godot/src/Engine/material/`:
  - Remove `IsAndroid` gate so settled non-fading batched prop shadow twins use discard-free `shadow_caster_whole.gdshader` on PC too.
- **[MOVE & RENAME] [AndroidInteriorSun.cs](file:///c:/Users/Miki/Documents/programming/refii/Godot/src/android/AndroidInteriorSun.cs)**, **[AndroidSkyGlobals.cs](file:///c:/Users/Miki/Documents/programming/refii/Godot/src/android/AndroidSkyGlobals.cs)** + **[Engine_SkyCosts.cs](file:///c:/Users/Miki/Documents/programming/refii/Godot/src/android/Engine_SkyCosts.cs)**, **[AndroidWaterZenith.cs](file:///c:/Users/Miki/Documents/programming/refii/Godot/src/android/AndroidWaterZenith.cs)** → `Godot/src/Engine/Lighting/` & `Godot/src/Engine/level/environment/`:
  - Remove `IsAndroid` gates. `Engine_SkyCosts` already auto-disables when SDFGI/VolumetricFog/Sky ambient reads the radiance map (`RadianceUnread`); `AndroidInteriorSun` skips directional light evaluation in caves/crypts with zero Forward+ recompiles; `AndroidWaterZenith` moves foam zenith lookup to `varying flat`.
- **[MOVE] [Engine_FxDepthReads.cs](file:///c:/Users/Miki/Documents/programming/refii/Godot/src/android/Engine_FxDepthReads.cs)**, **[Engine_ClassicParticles.Android.cs](file:///c:/Users/Miki/Documents/programming/refii/Godot/src/android/Engine_ClassicParticles.Android.cs)**, **[Engine_CelestialElements.Android.cs](file:///c:/Users/Miki/Documents/programming/refii/Godot/src/android/Engine_CelestialElements.Android.cs)**, **[Engine_CelestialOverlayReach.cs](file:///c:/Users/Miki/Documents/programming/refii/Godot/src/android/Engine_CelestialOverlayReach.cs)** → `Godot/src/Engine/fx/` & `Godot/src/Engine/level/environment/`:
  - Default `fx_no_depth_reads = true` (pixel-identical `FX_HARD` for zero-soft-fade particles + off-screen glare culling; keep lossy `android_fx_hard_all = false`).
- **[MOVE] [Engine_PipelineWarmup.cs](file:///c:/Users/Miki/Documents/programming/refii/Godot/src/android/Engine_PipelineWarmup.cs)** → `Godot/src/Engine/core/Engine_PipelineWarmup.cs`:
  - Extend beyond `"mobile"` to support **Forward+ PC in single `(0,0)` mode** (no 9-way light-count permutations needed on clustered Forward+!), warming real-viewport/real-vertex-format/real-skin/real-multimesh D3D12 & Vulkan PSOs during the region hold to eliminate first-sight shader stutters.
- **[MODIFY] [GameWindow.cs](file:///c:/Users/Miki/Documents/programming/refii/Godot/src/game/GameWindow.cs#L742)**:
  - Port `AndroidGameHost.cs:774-781` bilinear/FSR1 render-scale mip-bias cancellation (`-MathF.Log2(MathF.Min(scale, 1f)) + settings.MipmapBias` when `!UseTaa && scaler != Fsr2`), fixing shimmer and wasted texel bandwidth at `< 100%` desktop scale.
- **[MODIFY] [Engine_ArrayMeshes.cs](file:///c:/Users/Miki/Documents/programming/refii/Godot/src/Engine/core/Engine_ArrayMeshes.cs#L38)** + runtime LOD generators:
  - Expose `internal static bool StripSurfaceLods` and short-circuit `Engine_MdlAutoLod`, `Engine_TerrainLod`, `Engine_TreeCardLods`, `AndroidCharacterFarLods`, `AndroidFurShellLods`, and `Engine_MdlSurfaceArrays.RecordLevels` whenever `StripSurfaceLods` is true.

---

### Phase 3: Hardware-, RAM- & Renderer-Capability Pipelines

Replace OS checks (`IsAndroid`) with real hardware/renderer capability checks so 8 GB handheld PCs/laptops get low-RAM protections, 16 GB+ Android flagships aren't artificially throttled, and desktop `--rendering-method mobile` works properly.

#### [NEW] `Godot/src/Engine/core/Engine_MemoryTier.cs`
- Cross-platform total-memory & pressure detection via `GC.GetGCMemoryInfo().TotalAvailableMemoryBytes` (with `low_ram_mode = "auto" | "on" | "off"` CVar override, migrating `android_low_ram_mode`), replacing `/proc/meminfo` + `IsAndroid` checks.
- Drive RAM-proportional budgets uniformly across:
  - `Engine_BnkNestedCache.cs` (scale 256 MB / 512 MB / 1024 MB by RAM tier)
  - `Engine_LevelReads.cs` (cache budget & worker concurrency by RAM tier + `Environment.ProcessorCount`)
  - `Engine_LevelCaches.cs:38` (use `TrimToBudget` on high-RAM Android devices instead of always calling `Engine_TexLibrary.Clear()`)
  - `Engine_HeroTextureMorph` (32 MB vs 64 MB source LRU cap)
  - `Engine_SwfAssets.Android.cs` → `Engine_SwfAssets.BoardRelease.cs` (release pub-game boards on low-RAM tier)
  - `Engine_UiBookPrebuild.cs` (skip prebuild on low-RAM tier; fix stale doc comments)
  - `Engine_CorpsePolicy.cs` (merge `Engine_CorpsePolicy.Android.cs` compact caps by RAM tier)
  - `AndroidMemoryRelease.PumpLoad` (background Gen2 load pump gated by low-RAM tier / heap ceiling on any platform)

#### [MODIFY] [Engine_TextureUpload.cs](file:///c:/Users/Miki/Documents/programming/refii/Godot/src/Engine/tex/Engine_TextureUpload.cs) + [MOVE] [AndroidTextureUpload.cs](file:///c:/Users/Miki/Documents/programming/refii/Godot/src/android/AndroidTextureUpload.cs), [Engine_AstcTranscode.cs](file:///c:/Users/Miki/Documents/programming/refii/Godot/src/android/Engine_AstcTranscode.cs), [Engine_EacTranscode.cs](file:///c:/Users/Miki/Documents/programming/refii/Godot/src/android/Engine_EacTranscode.cs), [AndroidTexUploadCache.cs](file:///c:/Users/Miki/Documents/programming/refii/Godot/src/android/AndroidTexUploadCache.cs), [AndroidAstcDiskCache.cs](file:///c:/Users/Miki/Documents/programming/refii/Godot/src/android/AndroidAstcDiskCache.cs) & [DELETE] [AndroidTextureRefresh.cs](file:///c:/Users/Miki/Documents/programming/refii/Godot/src/android/AndroidTextureRefresh.cs)
- Move format transcoding & upload caches into `Godot/src/Engine/tex/` (`Engine_TextureFormatPolicy.cs`, `Engine_AstcTranscode.cs`, `Engine_EacTranscode.cs`, `Engine_TexUploadCache.cs`).
- Gate preparation on **GPU compressed-format capability** (whether GPU lacks BC1–BC5 / RGB8) + `Engine_MemoryTier.IsLowRam` top-mip drop, instead of `IsAndroid`.
- **Delete redundant `AndroidTextureRefresh.cs`** and unify `Engine_TextureUpload.SetImage` so Android uses `Engine_TextureUpload.CanUpdateInPlace` + `Layouts` cache + `Engine_RdHealth.CheckTextureValid` (saving 4 interop crossings per sky LUT refresh!).
- **Invariant guard**: Keep `.SetData(` and `.Update(` in separate `.cs` files to satisfy [Dx12AndMemoryOptimizationTests.cs](file:///c:/Users/Miki/Documents/programming/refii/Godot/tests/Refii.Tests/Dx12AndMemoryOptimizationTests.cs#L1094-L1112).

#### [MOVE] Mobile-Renderer-Specific Subsystems → `Godot/src/Engine/renderer/mobile/`
- Move and re-gate strictly on `RenderingServer.GetCurrentRenderingMethod() == "mobile"` (+ `ProjectSettings.HasSetting(...)` for patched Godot 4.7.1 switches `0012`–`0017`), removing `Engine_Platform.IsAndroid` checks:
  - `AndroidDepthCapture.cs` → `MobileDepthCapture.cs`
  - `Engine_MobileHighlight.cs` + `mobile_highlight_*.gdshader` → `MobileHighlight.cs` (update `Engine_EntityHighlightLayer.cs:132` from `IsAndroid && Engine_MobileHighlight.Composites` to `!Engine_PostFxRoute.LayersReachScreen && MobileHighlight.Composites`, and update `Dx12AndMemoryOptimizationTests.cs:775,800` paths!)
  - `Engine_StableLightCounts.cs`, `AndroidNoSpotLights.cs`, `AndroidNearFog.cs`, `AndroidModernAmbientFold.cs`, `Engine_PostFxUnseen.cs`, `Engine_PostFxHalos.Unseen.cs`, `Engine_WaterReflection.Android.cs`
  - `AndroidEnginePatchSwitches.cs`, `AndroidCutoutPrepass.cs`, `AndroidOpaqueOrder.cs` (explicitly assert `!IsForwardPlus` so `depth_prepass_alpha` is never duplicated and `CutoutRenderPriority = -16` is never clobbered on Forward+!).

---

### Phase 4: Lossless & Tiered Shader Specializations + Forward+-Safe Tree Cards

Bring both **lossless shader optimizations** to full Forward+ PC shaders and **quality-tier lite shaders & tree impostor cards** to PC Low/Med presets — with full D3D12/DXIL and HDR compliance.

#### 4A. Move & Decouple Shader Variants (`Godot/src/Engine/material/`, `terrain/`, `level/trees/`)
- Move `Engine_ShaderVariant.cs`, `Engine_ShaderSpecialisation.cs`, `Engine_MdlMaterial.Lite.cs`, `Engine_TerrainSplatMaterial.Lite.cs`, `AndroidLeanShading.cs`, `AndroidFogTrims.cs`, `AndroidLeanTerms.cs`, `AndroidLeanVaryings.cs`, `AndroidFableAmbientOff.cs`, `AndroidGroundShading.cs`, `AndroidCharacterShading.cs`, `AndroidFlatLeaves.cs`, `AndroidFlatCutouts.cs`, `AndroidVertexLitProps.cs`, and all `fable_lite_*.gdshaderinc`, `standard_lite_*.gdshaderinc`, `terrain_lite_*.gdshaderinc` out of `Godot/src/android/` into their owning `Godot/src/Engine/` folders.
- **Decouple lossless shader folds from monolithic `FABLE_LITE`**:
  - Monolithic `FABLE_LITE` strips SSAO, planar water mirror clip, parallax, dynamic surface weather, cloud shadows, and normal-aware prop AO — so it stays a **quality-tier** option (not forced on PC High/Ultra).
  - Decouple the **exact / lossless** defines so **full Forward+ PC shaders** can compile with them independently of `FABLE_LITE`:
    - `FABLE_SPEC_NOT_PBR`, `FABLE_SPEC_NO_ORM`, `FABLE_SPEC_NO_EMISSION`, `FABLE_SPEC_NOT_PREMULTIPLIED`, `FABLE_SPEC_NO_NORMAL_MAP`, `FABLE_SPEC_NO_GRASS_BEND` (`lite_material_folds`)
    - `FABLE_SPEC_FOLIAGE` / `GRASS` / `FOLIAGE_NORMALS` / `TREE_NO_TRANSFER` (`lite_vegetation_folds`)
    - `FABLE_LITE_NO_SPEC`, `FABLE_LITE_NO_ENVMAP`, per-bake-mode `lite_bake_variants`, `FABLE_LITE_NO_CLIFF` (`ForChunk` mathematical proof), `FABLE_TERRAIN_PAGE`
    - `FABLE_LITE_TERRAIN_BIT_LOOP` (`findLSB` zero-array bit loop) + `FABLE_SPEC_TERRAIN_ONE_SAMPLE`
    - `FABLE_LITE_SKIP_BLACK_LIGHTS`, `FABLE_LITE_TRIM_VARYINGS`, `FABLE_LITE_FOG_LEAN` + `FABLE_LITE_FOG_SUN_VIEW` + `FABLE_LITE_LEAN_DARKEN`, `FABLE_LITE_LEAN_LIGHT_AO`, `android_character_lite`, `lite_fable_ambient_off` (Fable 2 + Fable model), `FABLE_LITE_FOLD_FABLE_MODEL` / `FOLD_MODERN_MODEL` / `FOLD_AO_DEFAULTS`
    - Optional: `FABLE_LITE_NM_DIRECT` (apply rain-ripple/snow `NORMAL_MAP` perturbation at `standard_material_body.gdshaderinc:708-709` directly to `mapped_view` when active).
  - Keep planar water mirror clip (`fable_mirror_clip.gdshaderinc`) gated on an explicit `FABLE_NO_MIRROR_CLIP` define rather than `FABLE_LITE` so high-end devices using `lite` with planar reflections do not render unclipped underwater geometry.
  - Lift `#ifdef FABLE_LITE` around `fable_tree_sway_keep` in `fable_tree_sway.gdshaderinc:26-38` so `prop_sway_far_metres` works on PC presets too.

#### 4B. Fix D3D12/Forward+ Hazards in Quality-Tier Shaders & Tree Cards
- **[MOVE & MODIFY] [AndroidTreeCards.cs](file:///c:/Users/Miki/Documents/programming/refii/Godot/src/android/AndroidTreeCards.cs), [AndroidTreeCardAtlas.cs](file:///c:/Users/Miki/Documents/programming/refii/Godot/src/android/AndroidTreeCardAtlas.cs), [AndroidTreeCardMaths.cs](file:///c:/Users/Miki/Documents/programming/refii/Godot/src/android/AndroidTreeCardMaths.cs), [tree_cards.gdshader](file:///c:/Users/Miki/Documents/programming/refii/Godot/src/android/tree_cards.gdshader), [tree_card_atlas.glsl](file:///c:/Users/Miki/Documents/programming/refii/Godot/src/android/tree_card_atlas.glsl)** → `Godot/src/Engine/level/trees/Engine_TreeCards*`:
  - **Fix Forward+ `PASS_MODE_COLOR` `discard;` hazard (`tree_cards.gdshader:74-83`)**: Under `#if CURRENT_RENDERER == RENDERER_FORWARD_PLUS`, add `render_mode depth_prepass_alpha;`, omit `ALPHA_SCISSOR_THRESHOLD` and `discard;`, precompute UV derivatives unconditionally, output `ALPHA = should_discard ? 0.0 : 1.0;` (and `ALBEDO = vec3(0.0)` when cut), and set `RenderPriority = Engine_MdlMaterial.CutoutRenderPriority` (`-16`).
  - **Fix empty `Texture2Drd` hazard (`AndroidTreeCardAtlas.cs:26`)**: Initialize `tree_atlas` on `_material` with a valid 1×1 `ImageTexture` fallback until `EnsureTarget` produces a valid RD RID, and restore fallback on teardown.
  - Remove `IsAndroid` gate so PC Low/Balanced (and even High/Ultra at `start_scale = 3`, -5% to -11% GPU in forests!) can use tree impostor cards.
- **[MODIFY] [terrain_lite_layers.gdshaderinc](file:///c:/Users/Miki/Documents/programming/refii/Godot/src/android/terrain_lite_layers.gdshaderinc#L63-L134)**:
  - Eliminate local indexed arrays (`tl_w[k]`, `tl_g[k]`, `tl_i[k]`) under `FABLE_LITE_TERRAIN_MAX_LAYERS` (unroll top-1..4 scalar registers) so DXIL never emits `OpVectorExtractDynamic`.
- **[MODIFY] [project.godot](file:///c:/Users/Miki/Documents/programming/refii/Godot/project.godot#L153) & [AndroidLeanShading.cs](file:///c:/Users/Miki/Documents/programming/refii/Godot/src/android/AndroidLeanShading.cs)**:
  - Initialize global `atmos_extinction` with a valid 1×1 `ImageTexture` fallback in `RegisterGlobals()` (and keep `FABLE_LITE_FOG_TABLE` off whenever volumetric fog cancel is active).
- **Keep FP16/HDR safe**: Keep `FABLE_LITE_MEDIUMP` restricted to Mobile/low-end iGPUs (off on desktop HDR to prevent FP16 `LIGHT_COLOR` overflow).
- **Move remaining quality-tier geometry/FX/character levers out of `android/`**: `Engine_MdlAutoLod`, `Engine_MdlExtraLods`, `Engine_TerrainLod`, `Engine_TerrainLodBias`, `Engine_TreeCardLods`, `Engine_TreeReach`, `Engine_TreeSwayFar`, `Engine_LevelProps.Foliage`, `Engine_PropFarShading`, `AndroidFurShells`, `AndroidFurShellLods`, `AndroidCharacterCull`, `AndroidCharacterFarLods`, `AndroidCharacterLevers`, `AndroidTranslucentPass`, `AndroidFxLightLimit`, `AndroidFxSpawns`, `AndroidEntityProps`, `AndroidPoseRate`, `Engine_ArrivalFit`, `Engine_TickTimeline.ArrivalFit`, `Engine_ParticleVertexLighting`, `AndroidLeanModern`, `AndroidMeshCompression`, `AndroidCanvasResolution`, `AndroidHudRate` + `GameUi.HudRate`.

---

### Phase 5: Game Host, Session, Startup, Input & UX Unification

Collapse the duplicated `AndroidGameHost.cs` (805 L) + `AndroidNativeSession.cs` (251 L) vs `GameWindow.cs` (1,010 L) + `GameSession.cs` (752 L) into one shared runtime host with thin platform adapters.

```mermaid
flowchart TD
    subgraph Shared["Shared Game Runtime (Godot/src/game/)"]
        GH["GameHost (unified scene orchestration, viewport quality, live config, startup play-ahead, FPS counter, idle power, error overlay)"]
        GS["GameSession (all 13 Modern and Classic pumps, ModFrame, FrameStartNode early walk kick, GameVideo, TraceLevelLoad, RegisterPlayer, Watchdog, CrashContext)"]
        GH --> GS
        GS --> GL["IGuestLifecycle"]
        GH --> PA["IPlatformHostAdapter"]
    end

    GL --> DL["DesktopGuestLifecycle (main-thread init, driven Engine_GuestPacer, HostBridge.Shutdown)"]
    GL --> AL["AndroidGuestLifecycle (background-thread init, RefiiHostSetGameModulePath, Away/Held gating)"]

    PA --> DA["DesktopHostAdapter (window/HDR/VSync, Presence, StepShots, Tracy, RenderDoc)"]
    PA --> AA["AndroidHostAdapter (RefiiPlayService, Back key, TouchControls via Engine_TitleGame, renderer.cfg, cpuset placement, AndroidStatusWriter)"]
```

#### 5A. Unify `GameHost` & `GameSession`
- **Fix Android's missing 13 renderer pumps**: Run the shared Modern/Classic pump block (`Engine_ClassicViews.Begin`, `Engine_ModernDecals`, `Engine_ModernMist`, `Engine_LightZones`, `Engine_ClassicTheme`, `Engine_SkyOverlay`, `Engine_RoofCut`, `Engine_SnowPushes`, `Engine_FxMeshTwins`, `Engine_ModernFur`, `Engine_ModernDrunk`, `Engine_DisplacementMeshes`, `Engine_ClassicPath`) in unified `GameSession`, gating expensive optional effects via existing CVars/quality tiers instead of omitting the entire pipeline on Android!
- **Restore PC improvements on Android**:
  - Subscribe to `Engine_FrameStartNode.AfterGuestFrameSampled` for early `HostEntityWalk.Kick()` and **delete `AndroidEntityFeed.cs`**.
  - Remove duplicate `HostBridge.SetAssetReader`/`SetModTextLookup`/`SetAssetNameResolver` calls in `AndroidNativeSession.cs:161-164` (`Engine_GameAssets` already registers them!).
  - Replace Android's blocking 1-frame `GameUi.StartupPrebuild.cs` + `IAndroidMenuPrebuild.cs` with PC's incremental `Engine_UiFrontEndPrebuild`.
  - Keep `GameVideo` alive after startup on Android (instead of `_video.QueueFree()` in `AndroidStartup.cs:195`) and wire `_ui.Video = _video` + `ResolveMovieConceal()` so in-game cutscenes and ability preview movies play on Android too!
  - Wire `TraceLevelLoad`/`RegisterPlayer` recovery, `GameHangWatchdog`, `GameCrashContext`, `Engine_FramePhases`, and `Engine_RefiiConfig.OnConfigChanged` push reload.
  - Decouple Fable 3: remove hardcoded `Titles/Fable2/android/AndroidTouchControls.cs` from `AndroidGame.tscn` (resolve touch controls via `Engine_TitleGame.Active`) and replace hardcoded `"Albion"` strings & `Fable2.TitleId` in `AndroidSaveImporter`.
  - Remove hardcoded `REFII_MATERIALS_MODERNIZED=0`, `REFII_TEX_UPSCALE=0`, `REFII_TEX_ORM=0`, `Engine_GiRefresh.ForcedOff=true` overrides in `AndroidGameHost.cs:145-163` — let the active preset/CVar values control them so high-end Android devices can enable higher settings!

#### 5B. Promote Cross-Platform UX & Input Gems from `android/` to Shared
- **`vibration_strength` (1-line unlock!)**: Remove `Engine_Platform.IsAndroid ? ... : 1f` at [GameInput.Android.cs](file:///c:/Users/Miki/Documents/programming/refii/Godot/src/android/GameInput.Android.cs#L204) and move into `GameInput.cs`.
- **`GameJoypadButtonCapture.cs` + `HostBridge.Android.cs`**: Move to `Godot/src/game/` & `HostBridge.cs` so PC/Steam Deck get reliable read-receipt tap capture across load hitches.
- **Retire duplicate `AndroidPadRemap.cs`**: Re-point `AndroidPadRemapMenu`'s tap-to-swap UX directly onto shared `Engine_PadRemap` (`pad_p1_*` in `refii.toml`), fixing broken UI button prompts and P2/mod bindings on Android and giving PC an optional quick tap-to-swap remap dialog too!
- **Promote Startup Play-Ahead & Skip Intro Videos**: Move `AndroidStartup.cs`, `GameVideo.Android.cs`, `AndroidMovieSkipPolicy.cs`, `InteractiveFrontEndPolicy.cs`, and `Engine_ShaderWarmup.Android.cs` (`BeginStartupScreen`) into `Godot/src/game/` — giving PC `skip_intro_videos`, concurrent startup logo playback during asset mount, clean front-end reveal policy, and a proper boot screen when `shader_warmup_enabled = false`.
- **Promote `AndroidFpsCounter.cs`, `AndroidIdlePower.cs`, `AndroidIdleWaits.cs`, `AndroidDebugIdleQuit.cs`, `AndroidGcStress.cs`, `AndroidPoolSpin.cs`, `AndroidLauncherGlyphs.cs`, `AndroidDiagnosticActions.cs`, `ModdingPanel.Android.cs` (`DeferRows`), `SkipLauncher` + `ShareWithOtherTitles`** to shared `Godot/src/game/` & `Godot/src/launcher/`.
- **Promote `AndroidLogBundle.cs` + `AndroidSaveTransfer.cs`** → `Godot/src/launcher/SupportBundle.cs` & `SaveTransfer.cs` (only keeping Android's `Download` MediaStore/SAF picker in a small platform sink), giving PC one-click bug-report zips and seamless **PC ↔ Android portable save transfer**!

---

### Phase 6: Unified CVars, Metadata, Graphics Presets & Live In-Game Graphics Options

Eliminate the four duplicated configuration layers so adding/removing/tuning a setting touches **one** place instead of four.

#### 6A. Single CVar Registry with Capability Flags (`RuntimeCVarSet`)
- Merge [RuntimeCVarsAndroid.cs](file:///c:/Users/Miki/Documents/programming/refii/Godot/src/android/RuntimeCVarsAndroid.cs) (161 defs) into [RuntimeCVarSet.cs](file:///c:/Users/Miki/Documents/programming/refii/Godot/src/launcher/settings/RuntimeCVarSet.cs) (split cleanly by topic: `RuntimeCVars.Display.cs`, `RuntimeCVars.Graphics.cs`, `RuntimeCVars.Shaders.cs`, `RuntimeCVars.Performance.cs`, `RuntimeCVars.Platform.cs`), and register the missing CVars (`android_composite_cache` → `composite_disk_cache`, `android_astc_textures`).
- Extend [RuntimeCVarDefinition.cs](file:///c:/Users/Miki/Documents/programming/refii/Godot/src/launcher/settings/RuntimeCVarDefinition.cs) with:
  ```csharp
  [Flags]
  public enum SettingCapabilities
  {
      None              = 0,
      DesktopWindow     = 1 << 0, // Fullscreen, monitor, VSync, window size
      ForwardPlusOrHdr  = 1 << 1, // SDFGI, HDR, FSR2, MSAA/SMAA/TAA, volumetric fog
      MobileRenderer    = 1 << 2, // Mobile-only patches & light count stabilizers
      Touch             = 1 << 3, // Touch layout & screen controls
      AndroidOs         = 1 << 4, // Phone compiler, prime-core pin, render_thread, GC preinit
  }

  public enum SettingApplyTiming { Live, NextLevelLoad, NextLaunch }
  ```
- Retire `AndroidLauncherSettings.DesktopOnly`, `RuntimeCVarsAndroid.AllKeys`, `AndroidRestartNotes.cs`'s regex-over-English-descriptions heuristic, and the `occlusion_culling` type-mutation hack (`Bool` vs `String` — unify as `String` accepting `"off"`, `"auto"`, `"on"`, normalizing legacy `"false"`/`"true"`).

#### 6B. Single `SettingMetadata` Table
- Merge [DesktopSettingMetadata.cs](file:///c:/Users/Miki/Documents/programming/refii/Godot/src/launcher/settings/DesktopSettingMetadata.cs), [AndroidSettingNames.cs](file:///c:/Users/Miki/Documents/programming/refii/Godot/src/android/AndroidSettingNames.cs), [AndroidSettingsLayout.cs](file:///c:/Users/Miki/Documents/programming/refii/Godot/src/android/AndroidSettingsLayout.cs), and [AndroidSettingNotes.cs](file:///c:/Users/Miki/Documents/programming/refii/Godot/src/android/AndroidSettingNotes.cs) into one canonical `SettingMetadata` catalog (eliminating all 34 duplicate key definitions!), carrying: `Label`, `Summary`, `Description`, `Category`, `Tier` (`Essential` / `Advanced` / `Developer`), `PerfImpact`, wide `NumericRange`, and optional `DynamicNote(value)`.

#### 6C. Unified Tiered Preset Engine (`GraphicsPresets`)
- Merge [DesktopGraphicsPresets.cs](file:///c:/Users/Miki/Documents/programming/refii/Godot/src/launcher/settings/DesktopGraphicsPresets.cs) and [GraphicsPresets.cs](file:///c:/Users/Miki/Documents/programming/refii/Godot/src/android/GraphicsPresets.cs) into a single `GraphicsPresets` engine + single `SettingsPanel` card + single `RuntimeSettingsModel` integration:
  - **Unified Tiers**: `very_low` (Handheld / Budget Phone), `low` (iGPU / Mid Phone), `balanced` (Default PC / Flagship Phone), `high` (Discrete GPU / High-End Tablet), `ultra` (Enthusiast PC) + `custom`.
  - **Capability Clamping**: When applying a tier on a Mobile-renderer device, Forward+-only keys (`sdfgi_enabled`, `volumetric_fog`, `screen_space_aa = smaa`, `render_scaler = fsr`) automatically clamp to supported equivalents; when applying on Desktop, Android-OS-only keys (`android_render_thread`, `android_guest_prime_core`, `android_dotnet_gc`) are untouched.
  - **Seamless Config Migration**: `Upgrade()` migrates existing desktop `performance_preset` (`low`/`balanced`/`high`/`ultra`) and Android `graphics_preset` (`android_low`/`android_mid`/`android`/`android_high`/`android_low_lean`) once without wiping `custom` user overrides.
  - **Hardware Default Selector**: Small 30-line `DefaultPresetSelector` picks first-boot preset + frame cap by GPU class, RAM tier, and form factor (e.g. Adreno <700 / <7 GiB → `very_low` @ 30 FPS; flagship phone → `low`/`balanced` @ 30 FPS; desktop → `balanced` uncapped).
- **Unified Live In-Game Graphics Options** *(subject to Open Question #3)*: Promote `AndroidGraphicsOptions.cs` + `AndroidQuickSettings.cs` + translucent overlay from `AndroidDiagnosticButtons.cs` into `Godot/src/game/GameGraphicsOptions.cs`, filtering rows by `SettingCapabilities` so both PC and Android share one live in-game options system.

---

### Phase 7: Reform `AndroidSeparationTests` & Lock Clean Platform Boundaries

Once cross-platform code has been moved out of `Godot/src/android/`, make the guardrails enforce **true platform separation** instead of encouraging code quarantine.

#### [MODIFY] [AndroidSeparationTests.cs](file:///c:/Users/Miki/Documents/programming/refii/Godot/tests/Refii.Tests/AndroidSeparationTests.cs) & [AndroidSeparationBaseline.txt](file:///c:/Users/Miki/Documents/programming/refii/Godot/tests/Refii.Tests/AndroidSeparationBaseline.txt)
1. **Strip comments** (`//`, `/* */`, `#` in CMake) before matching `PhoneLine` (eliminates false positives in `Engine_ShaderCeiling.cs`, `threading_posix.cpp`, `xam_net.cpp`).
2. **Remove `FABLE_LITE\w*` from `PhoneLine`** — shader quality specialization defines are renderer/quality features, not OS checks.
3. **Add a Reverse Guard (`AndroidFolderContainsOnlyPlatformCode`)**: Verify that files remaining under `Godot/src/android/` and `Godot/src/Titles/*/android/` are restricted to true Android OS, APK/installer/compiler, JNI, and touch-control namespaces/categories — failing if general `Engine_*` rendering/shader/perf classes or `.gdshader`/`.gdshaderinc` files are dropped back into `Godot/src/android/`.
4. **Shrink `AndroidSeparationBaseline.txt`**: Regenerate after Phases 1–6 (removing stale `xam_net.cpp`, dropping all promoted C++/C#/shader files so only ~15–20 genuinely OS-specific native/C# hooks remain).

#### [MODIFY] [android.md](file:///c:/Users/Miki/Documents/programming/refii/docs/android.md) & [android-runtime.md](file:///c:/Users/Miki/Documents/programming/refii/docs/android-runtime.md)
- Update the "Where Android code goes" architectural rule to document the **4 Orthogonal Axes** (OS/APK vs Touch vs Renderer/GPU Capability vs Quality/RAM Tier) so future contributors never repeat the over-split.

---

## Verification Plan

### Automated Tests
Run after **every phase** (must pass with `Failed: 0` in `< 1 s` per `refii-testing` skill):
```pwsh
# 1. Build launcher + auto-run full GdUnit4Net test suite
dotnet test Godot/
dotnet build Godot/refii-launcher.csproj

# 2. Android tooling, shader guard & terrain include tests
python -B -m unittest discover -s tools/android/tests -p "test_*.py"
python tools/android/test-shader-guard.py
```
For Phase 1 native C++ edits:
```pwsh
# Build native desktop host/vfs/bridge targets
cmake --build out/build/<active-desktop-preset> --target refii_hostbridge refii_vfs
```

#### New / Updated Automated Tests to Add (`Godot/tests/Refii.Tests/`)
- **Phase 1**:
  - `EngineTreeReachTests`: verify omitted config keys resolve to `TreeFarReach == 0f` and `TreeLodBias == 1f` on desktop.
  - `LightTablePackingTests`: verify `row2.y` (`soft_r`) is never clobbered when packed mode is active.
  - `Dx12AndMemoryOptimizationTests`: add `mobile_highlight_composite_tested.gdshader` and `tree_cards.gdshader` to the Forward+ zero-`discard;` / uniform-derivative / sampler-hint / `Texture2Drd` scanners.
  - `GameWorldRetirementTests`: verify `CompactOnce` is never armed prematurely during defer window and `CollectWithoutCompaction` still trims decoded sources & shared caches.
- **Phase 2–3**:
  - `EngineMemoryTierTests`: verify RAM-tier thresholds (`< 7 GiB`, `8–16 GiB`, `> 16 GiB`) and CVar override across OSes.
  - `DisplacementGateAndRectTests`: verify frustum gating & projected rect clamping without private-field reflection.
  - `ArrayMeshesLodStripTests`: verify all runtime LOD generators short-circuit cleanly when `StripSurfaceLods` is true.
  - `TextureUploadUnificationTests`: preserve `.SetData`/`.Update` file separation invariant and verify `CanUpdateInPlace` + `RecipeFor` includes `Engine_EacTranscode.Version`.
- **Phase 4–7**:
  - `ShaderVariantForwardPlusTests`: verify decoupled lossless defines compile cleanly under Forward+ without stripping SSAO/weather/mirror clip/HDR, and `terrain_lite_layers.gdshaderinc` emits no dynamic local array indexing.
  - `UnifiedGraphicsPresetsTests`: verify migration from both desktop `performance_preset` and Android `graphics_preset` (`android_*`, `android_low_lean`), capability clamping on Mobile vs Forward+, and single-source metadata consistency.
  - `AndroidSeparationTests`: verify comment stripping, `FABLE_LITE` removal, shrunken baseline, and reverse guard preventing non-platform code in `Godot/src/android/`.

### Manual Verification
1. **Desktop D3D12 (Forward+, Windows) & Vulkan (Forward+ & `--rendering-method mobile`)**:
   - Load Bowerstone Market (day & night), Oakfield pub (facing toward & away from hearth heat haze), Brightwood forest, and an interior cave/crypt.
   - Verify with `F5` / `GamePerfOverlay` & `framephases`:
     - Heat haze sleeps when facing away from hearth and uses bounded copy rect when facing it (zero visual artifacts on `RGBA16F` HDR).
     - Auto building occlusion activates in Bowerstone Market (draws drop ~40–50%, zero archway popping) and turns off in Brightwood/Bower Lake.
     - Region transitions (Market → Bower Lake → Oakfield → Market) show flat steady-state RAM/VRAM (no cross-region leak from `HeroTextureMorph`, `ClothPieces`, or `LevelBakedLighting`).
     - Tree impostor cards render cleanly on D3D12 Forward+ with zero Intel Arc/D3D12 TDR or alpha-sorting glitches.
     - Bilinear/FSR1 `< 100%` render scale shows sharper, less shimmering textures; `vibration_strength` scales desktop controller rumble; Skip Intro Videos & Export Logs/Saves work cleanly.
   - Test desktop `--rendering-method mobile` to verify targeting highlights (`MobileHighlight`) and depth capture work without `IsAndroid`.
2. **Android (ARM64 NativeAOT APK — if device available)**:
   - Verify clean APK build via `tools/android/build-apk.py --dry-run` (and full build on build host).
   - Verify restored `GameSession` pumps (decals, mist, fur, drunk haze, displacement meshes, split-screen, in-game cutscenes) work without regressions on S10e / S25+, and that non-lite shaders (fur, particles, trees) no longer exhibit corrupted soft-core ambient lighting.
   - Verify existing Android `refii.toml` presets (`android_low`, `android_mid`, `android`, `android_high`) upgrade smoothly to the unified preset ladder.