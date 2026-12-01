using System.Collections.Generic;

namespace Refii.Launcher.Core;

public static partial class RuntimeCVarsGodot
{
    private static IEnumerable<RuntimeCVarDefinition> PerformanceDefinitions() =>
    [
        new(Refii.Level.Engine_BuildingOccluders.Key, DisplayCategory, RuntimeCVarType.String, "auto",
            "Experimental: skip drawing what the town's buildings hide, using each building's "
            + "own solid walls as the occluder. Saves geometry in a dense town at the cost of "
            + "some CPU on worker threads; windows and cutouts never hide anything. 'auto' turns it "
            + "on only while a building is within occlusion_auto_metres of the camera, so places "
            + "without buildings pay nothing. Applies the next time you start the game.",
            "false|Off,true|On,auto|Auto",
            ApplyTiming: SettingApplyTiming.NextLaunch),

        new(Refii.Level.Engine_BuildingOccluders.MetresKey, DisplayCategory, RuntimeCVarType.Double, "50",
            "With occlusion_culling = auto: culling turns on while a building's occluder is within "
            + "this many metres of the camera and off past 1.5 times that (5 to 500). Applies the next time you start the game.",
            ApplyTiming: SettingApplyTiming.NextLaunch),

        new(Refii.Level.Engine_BuildingOccluders.RaysKey, DisplayCategory, RuntimeCVarType.Int, "512",
            "With occlusion culling: Godot's occlusion rays per worker thread, which sets the occlusion "
            + "buffer's resolution (never under the window's pixels / 1024). Fewer cost less CPU each "
            + "frame but cull less. Applies the next time you start the game.",
            ApplyTiming: SettingApplyTiming.NextLaunch),

        new(Refii.Level.Engine_BuildingOccluders.BuildQualityKey, DisplayCategory, RuntimeCVarType.Int, "2",
            "With occlusion culling: how carefully Godot builds the occluders' ray tree, 0 low to "
            + "2 high. Lower builds faster on its own thread as town buildings stream in, but its "
            + "rays run a little slower. Applies the next time you start the game.",
            ApplyTiming: SettingApplyTiming.NextLaunch),

        new("mesh_auto_lod", DisplayCategory, RuntimeCVarType.Bool, "true",
            "Generate medium-detail mesh LODs automatically for models that shipped without any. "
            + "Reduces geometry load with negligible visual difference (skipped automatically on Direct3D 12). "
            + "Applies at the next launch.",
            ApplyTiming: SettingApplyTiming.NextLaunch),

        new("mesh_lod_pixels", DisplayCategory, RuntimeCVarType.Double, "1",
            "When a model switches to its coarser versions, in the shadow passes too. 1 "
            + "follows the 360 exactly: the game's own rule, a model's reference size "
            + "against a twentieth of the screen height per level, at any resolution. Below "
            + "1 holds the full model longer; above 1 switches sooner and cuts triangles on a "
            + "slow GPU."),

        new("prop_draw_distance_scale", DisplayCategory, RuntimeCVarType.Double, "1",
            "How far placed scenery draws, as a multiple of the distance the level data "
            + "states for each placement. 1 is the 360's own distances."),

        new("entity_draw_distance_scale", DisplayCategory, RuntimeCVarType.Double, "2",
            "How far characters and the props they carry or trade draw, as a multiple of the "
            + "distance each one's game data states. 1 is the 360's own distances; 2 doubles them. "
            + "Applies at the next launch.",
            ApplyTiming: SettingApplyTiming.NextLaunch),

        new(Refii.Physics.Engine_ClothBody.DistanceScaleKey, DisplayCategory, RuntimeCVarType.Double, "1",
            "Multiplier on each entity's stated cloth simulation distance for blowing banners, "
            + "market awnings, flags, and character garments. 1.0 is the Xbox 360's stated range "
            + "(~20-30 m); 0 disables live cloth simulation. Hot-reloadable."),

        new("corpse_lifetime_seconds", DisplayCategory, RuntimeCVarType.Int, "45",
            "How long fallen physical enemy and creature corpses remain on the ground before fading out, in seconds. "
            + "0 restores the original game's quick despawn. Hot-reloadable."),

        new("corpse_max_count", DisplayCategory, RuntimeCVarType.Int, "0",
            "Maximum number of retained fallen corpses active in the current region before "
            + "the oldest distant corpse fades out early. 0 chooses an automatic cap scaled to "
            + "corpse lifetime and platform; -1 allows unlimited corpses."),

        new("prop_fade_fraction", DisplayCategory, RuntimeCVarType.Double, "0.15",
            "The last share of a placement's draw distance over which it fades out rather "
            + "than popping. 0.15 softens the edge at modern resolutions; 0 keeps the 360's own edges."),

        new("tree_far_reach", DisplayCategory, RuntimeCVarType.Double, "0",
            "The farthest any tree draws, in metres, fading out over the last eighth. 0 keeps "
            + "the level's own reach (about 1 km). Changes live."),

        new("tree_lod_bias", DisplayCategory, RuntimeCVarType.Double, "1",
            "How soon the distant trees take their thinned levels, as Godot's level bias on "
            + "each tree's far model. Changes live."),

        new("terrain_lod", DisplayCategory, RuntimeCVarType.Bool, "true",
            "Generate coarser levels for terrain chunks and distant landscape meshes. "
            + "Reduces ground geometry cost (skipped automatically on Direct3D 12). Applies at the next launch.",
            ApplyTiming: SettingApplyTiming.NextLaunch),

        new("terrain_lod_bias", DisplayCategory, RuntimeCVarType.Double, "1",
            "How soon the ground takes its coarser levels (terrain_lod), as Godot's level bias on "
            + "every ground chunk and distant landscape. Seams never open. Changes live."),

        new("foliage_cell_metres", DisplayCategory, RuntimeCVarType.Double, "0",
            "The size of the cells ground foliage (grass, nettles, bracken) is drawn in, in "
            + "metres. 0 keeps 32 m. Applies to the next region loaded.",
            ApplyTiming: SettingApplyTiming.NextLevelLoad),

        new("prop_cull_min_pixels", DisplayCategory, RuntimeCVarType.Int, "4",
            "Scenery smaller than this many pixels tall on a 1080-line display stops "
            + "drawing and casting shadows, fading out over the last stretch. 0 draws every prop "
            + "at any distance. Applies at the next launch.",
            ApplyTiming: SettingApplyTiming.NextLaunch),

        new("prop_cull_distance_scale", DisplayCategory, RuntimeCVarType.Double, "1",
            "Scale factor for distance culling of non-building props and dressing by size. "
            + "Buildings and large objects >=2.5m are excluded. 1 is default scale; 0 disables size culling."),

        new("tree_card_lod", DisplayCategory, RuntimeCVarType.Bool, "true",
            "Thins the distant trees: the far tree models, which ship no coarser level, get "
            + "two that keep trunk and boughs and drop half, then three quarters, of the leaf cards. "
            + "Applies at the next launch.",
            ApplyTiming: SettingApplyTiming.NextLaunch),

        new("tree_card_far_levels", DisplayCategory, RuntimeCVarType.Bool, "false",
            "With tree_card_lod, two more levels for the most distant trees: an eighth, then a "
            + "sixteenth, of their leaf cards, trunk and boughs kept. Applies at the next launch.",
            ApplyTiming: SettingApplyTiming.NextLaunch),

        new("terrain_normal_maps", DisplayCategory, RuntimeCVarType.Bool, "true",
            "The ground's bump: each painted layer's normal map, with the cavity and parallax "
            + "derived from it. Off draws the ground from its colours and bake alone and frees "
            + "video memory. Applies at the next level load.",
            ApplyTiming: SettingApplyTiming.NextLevelLoad),

        new("android_optimize_index_order", DisplayCategory, RuntimeCVarType.Bool, "false",
            "Reorder each opaque (non-blended) model surface's indices, and its LOD levels', "
            + "for the vertex cache (meshoptimizer), so the GPU shades fewer vertices. Only the "
            + "index order changes; the same triangles. Applies to models built after the next launch.",
            ApplyTiming: SettingApplyTiming.NextLaunch),

        new(Refii.Models.Engine_MeshCompression.Key, DisplayCategory, RuntimeCVarType.Bool, "false",
            "Models that are not skinned (scenery, props, buildings) are stored on the GPU "
            + "with Godot's attribute compression: about 16 of a vertex's 36 bytes. "
            + "Applies to models loaded after the next launch.",
            ApplyTiming: SettingApplyTiming.NextLaunch),

        new(Refii.Models.Engine_MdlTreeStreams.LeanKey, DisplayCategory, RuntimeCVarType.Bool, "true",
            "A tree's wind data is stored in 4 bytes a vertex instead of 48 (the sway reads "
            + "the same values), so a tree vertex is about 32 bytes."),

        new(Refii.Models.Engine_TreeCardLods.ClusterKey, DisplayCategory, RuntimeCVarType.Bool, "false",
            "With tree_card_lod: trees whose crowns are built from leaf clusters (up to 32 "
            + "triangles each) thin with distance as card trees do. Applies the next time the game starts.",
            ApplyTiming: SettingApplyTiming.NextLaunch),

        new(Refii.Models.Engine_TreeCardLods.TrunkKey, DisplayCategory, RuntimeCVarType.Bool, "false",
            "With mesh_auto_lod: trees' trunks and boughs get generated simpler versions for "
            + "far away, switched by mesh_lod_pixels. Applies the next time the game starts.",
            ApplyTiming: SettingApplyTiming.NextLaunch),

        new(Refii.Level.Engine_TreeReach.TreeHandoverKey, DisplayCategory, RuntimeCVarType.Double, "1",
            "Where a tree swaps its full model for the game's own far model, as a fraction "
            + "of the distance the area states (0.25 to 1). 1 keeps the stated distance. Takes effect at once."),

        new(Refii.Models.Engine_MdlAutoLod.SkinnedKey, DisplayCategory, RuntimeCVarType.Bool, "false",
            "People's and creatures' model pieces that ship no simpler versions (the hero's "
            + "clothes, hair and body, the dog, some creatures) get generated ones too, as scenery "
            + "does under mesh_auto_lod. Applies to models loaded after the next launch.",
            ApplyTiming: SettingApplyTiming.NextLaunch),

        new(Refii.Models.Engine_MdlAutoLod.FarKey, DisplayCategory, RuntimeCVarType.Bool, "true",
            "Models that get generated simpler versions (mesh_auto_lod) also get two much "
            + "simpler ones for far away, switched by mesh_lod_pixels. "
            + "Applies to models loaded after the next launch.",
            ApplyTiming: SettingApplyTiming.NextLaunch),

        new(Refii.Models.Engine_CharacterFarLods.Key, DisplayCategory, RuntimeCVarType.Double, "0",
            "People and creatures get two much simpler versions for far away, their shapes "
            + "rebuilt on a grid of this many centimetres and 2.5 times that. "
            + "0 is off; 1 to 50. Applies to models loaded after the next launch.",
            ApplyTiming: SettingApplyTiming.NextLaunch),

        new(Refii.Models.Engine_FurShells.Key, DisplayCategory, RuntimeCVarType.Int, "0",
            "At most this many fur layers on furred creatures (the dog, wolves). The original uses 16 to 30. "
            + "0 keeps the original count. Takes effect live."),

        new(Refii.Models.Engine_FurShellLods.Key, DisplayCategory, RuntimeCVarType.Bool, "false",
            "A furred creature's fur layers (the dog, wolves) use the simpler versions its "
            + "body has, instead of always the full model. Applies at the next launch.",
            ApplyTiming: SettingApplyTiming.NextLaunch),

        new(Refii.Entities.Engine_BodyMerge.Key, DisplayCategory, RuntimeCVarType.Bool, "true",
            "A dressed body's pieces of one material are drawn as one even when their "
            + "simpler versions switch at different distances, each piece still switching where it "
            + "would alone. The same picture in fewer draws. Applies at the next launch.",
            ApplyTiming: SettingApplyTiming.NextLaunch),

        new(Refii.Models.Engine_TranslucentPass.Key, DisplayCategory, RuntimeCVarType.Bool, "false",
            "People's and creatures' see-through surfaces (hair, lace, veils) draw once, "
            + "cut out where they are more than half opaque, instead of twice. Windows and "
            + "other glass keep both. Applies at the next launch.",
            ApplyTiming: SettingApplyTiming.NextLaunch),

        new(Refii.Level.Engine_LevelProps.PropCellKey, DisplayCategory, RuntimeCVarType.Double, "0",
            "The size, in metres, of the cells placed objects, buildings and trees are "
            + "batched in (undergrowth has foliage_cell_metres); 0 keeps 32. "
            + "8 to 32. Applies at the next region load.",
            ApplyTiming: SettingApplyTiming.NextLevelLoad),

        new("foliage_density", DisplayCategory, RuntimeCVarType.Double, "1",
            "The share of ground foliage (nettles, bracken, grass clumps) drawn, from 0.25 to 1. "
            + "Applies to the next area loaded.",
            ApplyTiming: SettingApplyTiming.NextLevelLoad),

        new(Refii.Level.Engine_LevelProps.FoliageThinFixKey, DisplayCategory, RuntimeCVarType.Bool, "true",
            "With foliage_density below 1: hedges, dead trees, large brambles and wall ivy are kept whole, "
            + "and plants placed as live objects are never thinned. Applies to the next area loaded.",
            ApplyTiming: SettingApplyTiming.NextLevelLoad),

        new(Refii.Level.Engine_LevelProps.FoliageOwnCellsKey, DisplayCategory, RuntimeCVarType.Bool, "false",
            "Undergrowth: patches holding one or two plants keep their own patch instead of "
            + "joining one three times wider, so each stops drawing near the plants' own distance. "
            + "Applies at the next loading screen.",
            ApplyTiming: SettingApplyTiming.NextLevelLoad),

        new(Refii.Level.Engine_TreeSwayFar.Key, DisplayCategory, RuntimeCVarType.Double, "0",
            "Trees farther than this many metres stand still in the wind "
            + "(they settle over the last eighth of it); 0 is off and every tree sways. Takes effect live."),

        new("prop_far_shading_metres", DisplayCategory, RuntimeCVarType.Double, "0",
            "Lite shaders: props whose nearest point is farther than this many metres draw "
            + "without their normal map; 0 is off, 30 is the suggested distance. Takes effect live."),

        new(Refii.Level.Engine_TreeCards.Key, DisplayCategory, RuntimeCVarType.Bool, "false",
            "Trees: past three quarters of each tree's stated billboard distance, every tree is "
            + "drawn as a flat card showing a picture of its model, as the original game drew distant trees. "
            + "Takes effect at the next launch.",
            ApplyTiming: SettingApplyTiming.NextLaunch),

        new(Refii.Level.Engine_TreeCards.StartKey, DisplayCategory, RuntimeCVarType.Double, "1",
            "With tree_billboards: where the cards take over from the tree models, as a multiple of "
            + "each tree's stated billboard distance (64-128 m for the shipped trees). Held to 1-8. "
            + "Takes effect at the next launch.",
            ApplyTiming: SettingApplyTiming.NextLaunch),

        new(Refii.Level.Engine_TreeCards.PerFrameKey, DisplayCategory, RuntimeCVarType.Int, "4",
            "With tree_billboards: how many tree models a capture of the tree pictures draws a "
            + "frame. 0 draws all of them in one frame. Takes effect at the next launch.",
            ApplyTiming: SettingApplyTiming.NextLaunch),

        new(Refii.Level.Engine_TreeCards.TurnKey, DisplayCategory, RuntimeCVarType.Double, "0",
            "With tree_billboards: degrees the view turns before the tree pictures are captured "
            + "again from the new direction, so a tree's lit side stays where the sun is. 0 never; 5-90. "
            + "Takes effect at the next launch.",
            ApplyTiming: SettingApplyTiming.NextLaunch),

        new(Refii.Level.Engine_TreeCards.HideCardsKey, DeveloperCategory, RuntimeCVarType.Bool, "false",
            "Testing, with tree_billboards: the tree cards are never drawn, while the captures "
            + "and hand-over run as usual. Takes effect at the next launch.",
            ApplyTiming: SettingApplyTiming.NextLaunch),

        new(Refii.Level.Engine_TreeCards.OpaqueCutKey, DeveloperCategory, RuntimeCVarType.Bool, "false",
            "Testing, with tree_billboards: the tree cards cut out by a plain discard instead of "
            + "an alpha scissor. Takes effect at the next launch.",
            ApplyTiming: SettingApplyTiming.NextLaunch),

        new(Refii.Level.Engine_TreeCards.DrawLastKey, DeveloperCategory, RuntimeCVarType.Bool, "false",
            "Testing, with tree_billboards: the tree cards drawn after every other solid surface. "
            + "Takes effect at the next launch.",
            ApplyTiming: SettingApplyTiming.NextLaunch),

        new(Refii.Level.Engine_TreeCards.FirstCaptureOnlyKey, DeveloperCategory, RuntimeCVarType.Bool, "false",
            "Testing, with tree_billboards: after an area's first capture, the tree pictures are "
            + "captured only for newly loaded trees, never again for the sun or a turn. Takes effect at the next launch.",
            ApplyTiming: SettingApplyTiming.NextLaunch),

        new("entity_still_reconcile_scale", DisplayCategory, RuntimeCVarType.Int, "1",
            "CPU: still scenery the entity walk has not seen change is "
            + "re-checked against the game this many times less often (1 to 8). Live."),

        new("loh_compaction_defer_seconds", DisplayCategory, RuntimeCVarType.Int, "30",
            "Memory: the compaction of the app's large memory blocks after a load waits until the pause menu is open, "
            + "the next loading screen, or after this many seconds of play. 0 runs it at the end of the loading screen."),

        new("hero_texture_sources_mb", DisplayCategory, RuntimeCVarType.Int, "0",
            "Memory: how many MB of decoded textures are kept for building characters' layered "
            + "skins faster the next time, 0 for no limit. Applies at the next launch.",
            ApplyTiming: SettingApplyTiming.NextLaunch),

        new("anim_collapse_constant_tracks", DisplayCategory, RuntimeCVarType.Bool, "true",
            "Memory: an animation track whose keys are all the same (a bone that does not move "
            + "in that clip) is kept as one key instead of one per frame, shrinking decoded clips. "
            + "Takes effect at the next launch.",
            ApplyTiming: SettingApplyTiming.NextLaunch),

        new("fx_no_depth_reads", DisplayCategory, RuntimeCVarType.Bool, "true",
            "Effects without a soft edge are drawn by shaders that do not declare the scene's "
            + "depth, and the sun and moon glares are left out of a frame they cannot reach, avoiding unnecessary depth copies. Live."),

        new("sky_radiance_lean", DisplayCategory, RuntimeCVarType.Bool, "true",
            "Sky: the sky's reflection map is kept at its smallest size when unread, and the dome's sun is updated at 15 Hz. Live."),

        new("far_rig_pose_hz", DisplayCategory, RuntimeCVarType.Double, "0",
            "CPU: how many times a second a character farther than 20 m from the camera is "
            + "posed (4 to 30). 0 keeps the game's own half-rate rule. Live."),

        new("entity_create_budget_ms", DisplayCategory, RuntimeCVarType.Double, "0",
            "CPU: how many milliseconds a frame may spend creating characters and props as they "
            + "come into view, at least one a frame. 0 keeps up to 8 a frame. Live."),

        new("far_rig_pose_spread", DisplayCategory, RuntimeCVarType.Bool, "true",
            "With far_rig_pose_hz set: each far character posed on its own beat, so every "
            + "frame does the same share of the work."),

        new("fx_prefetch_prepare", DisplayCategory, RuntimeCVarType.Bool, "true",
            "Effects: the background read of the effect textures also converts each "
            + "one for GPUs without the game's compressed formats ahead of first use. Takes effect at the next launch.",
            ApplyTiming: SettingApplyTiming.NextLaunch),

        new(Refii.Game.GameFxSpawns.Key, DisplayCategory, RuntimeCVarType.Int, "0",
            "Effects: how many effects start in one game frame, spreading burst spawns over the next few frames. "
            + "0 starts them all at once. Applies at the next loading screen.",
            ApplyTiming: SettingApplyTiming.NextLevelLoad),

        new(Refii.Fx.Engine_FxDepthReads.HardAllKey, DisplayCategory, RuntimeCVarType.Bool, "false",
            "Effects: every smoke, steam, dust and fire particle drawn without its soft "
            + "fade where it meets a wall or the ground, so none reads the scene's depth. Takes effect live."),

        new(Refii.Fx.Engine_FxLightLimit.Key, DisplayCategory, RuntimeCVarType.Int, "0",
            "Effects: only the nearest this many effect lights (torch and brazier flames, spells) "
            + "light their surroundings at once, ranked from the camera four times a second. 0 lights them all. Takes effect live."),

        new(Refii.Fx.Engine_DisplacementGate.Key, DisplayCategory, RuntimeCVarType.Bool, "true",
            "Heat haze: the heat-haze pass runs only while a haze from an effect, body or placed mesh "
            + "can be on screen. The same picture. Takes effect live."),

        new(Refii.Fx.Engine_DisplacementGate.LogKey, DisplayCategory, RuntimeCVarType.Bool, "false",
            "Debugging: log the heat-haze pass's state and what woke it once a second. Takes effect live."),

        new(Refii.Fx.Engine_DisplacementRect.Key, DisplayCategory, RuntimeCVarType.Bool, "true",
            "Heat haze: copies and redraws only the part of the screen its sources can reach, "
            + "not the whole screen. The same picture. Takes effect live."),

        new(Refii.Game.GameEntities.PoseFullRateRadiusKey, DisplayCategory, RuntimeCVarType.Double, "0",
            "People and creatures within this many metres of the camera are posed every "
            + "frame; farther ones only on the game's tick or far_rig_pose_hz. 0 keeps 55 m. Takes effect live."),

        new(Refii.Game.GameEntities.RigPropsHoldKey, DisplayCategory, RuntimeCVarType.Bool, "true",
            "With entity_skip_index: doors, signs and lamps whose animation has settled skip "
            + "idle scene updates between periodic checks. The same picture; less main-thread time. Takes effect live."),

        new(Refii.Game.GameEntities.BuildingsHoldKey, DisplayCategory, RuntimeCVarType.Bool, "true",
            "With entity_skip_index: static buildings made of several models skip scene updates "
            + "immediately in a level's first minutes too. The same picture; less main-thread time. Takes effect live."),

        new(Refii.Entities.Engine_CharacterLevers.LodBiasKey, DisplayCategory, RuntimeCVarType.Double, "1",
            "When people and creatures switch to their simpler versions, as a multiple of "
            + "mesh_lod_pixels (0.1 to 4). Takes effect live."),

        new(Refii.Entities.Engine_CharacterLevers.FarShadingKey, DisplayCategory, RuntimeCVarType.Double, "0",
            "Lite shaders: people and creatures farther than this many metres draw without "
            + "their normal maps; 0 is off, 15 to 25 suggested. Takes effect live."),

        new(Refii.Entities.Engine_CharacterLevers.FarSinglePassKey, DisplayCategory, RuntimeCVarType.Double, "0",
            "People and creatures farther than this many metres draw their hair, lace and "
            + "other see-through surfaces once, cut out with hard edges, instead of twice. 0 is off. Takes effect live."),

        new(Refii.Entities.Engine_EntityPropLevers.BatchesKey, DisplayCategory, RuntimeCVarType.String, Refii.Entities.Engine_EntityPropLevers.Auto,
            "Modern lighting: whether still objects the game places (crates, stall parts, "
            + "bottles) are drawn in batches. Takes effect live.",
            "auto|Auto,off|Off,on|On,cells|Cells"),

        new(Refii.Entities.Engine_EntityPropLevers.CellKey, DisplayCategory, RuntimeCVarType.Double, "8",
            "The square, in metres, android_entity_batches = 'cells' gathers still objects over (4 to 64). Takes effect live."),

        new(Refii.Entities.Engine_EntityPropLevers.LodBiasKey, DisplayCategory, RuntimeCVarType.Double, "1",
            "When objects the game places (crates, stall parts, bottles, doors) switch to their "
            + "simpler versions, as a multiple of mesh_lod_pixels (0.1 to 4). Takes effect live."),

        new(Refii.Entities.Engine_EntityPropLevers.DistanceKey, DisplayCategory, RuntimeCVarType.Double, "1",
            "How far objects the game places are drawn, as a multiple of their stated distance "
            + "and prop_cull_distance_scale (0.25 to 2). Takes effect live."),

        new(Refii.Ui.Engine_HudRate.Key, DisplayCategory, RuntimeCVarType.Bool, "false",
            "HUD: the in-game HUD is drawn every other frame while nothing on it follows the "
            + "world or the camera. Takes effect live."),

        new(Refii.Physics.Engine_ClothLand.Key, DisplayCategory, RuntimeCVarType.Bool, "true",
            "CPU: the frame's cloth, solved on another thread, is collected just before "
            + "the frame goes to the renderer so it overlaps skeleton updates and transform work. "
            + "Takes effect at the next launch.",
            ApplyTiming: SettingApplyTiming.NextLaunch),

        new("motion_arrival_fit", DisplayCategory, RuntimeCVarType.Bool, "false",
            "Motion: walking characters and the camera are drawn along a line fitted through "
            + "the last few positions the game stated, timed by when each arrived instead of tick stamps. "
            + "Helpful at low or uneven frame rates; costs about 40 ms latency. Live."),

        new("gc_heaps", DisplayCategory, RuntimeCVarType.Int, "4",
            "How many threads the .NET garbage collector works with. 0 uses the single-threaded collector. "
            + "Takes effect at the next launch.",
            ApplyTiming: SettingApplyTiming.NextLaunch),

        new(Refii.Core.Engine_MemoryTier.LowRamModeKey, DisplayCategory, RuntimeCVarType.String, "auto",
            "Memory tier override: smaller texture upload caches, fewer shader shortcuts and "
            + "on-demand menus, saving memory on 4-6 GB devices. 'auto' enables it under 7 GB. "
            + "Takes effect at the next launch.",
            "auto|Auto,on|On,off|Off",
            ApplyTiming: SettingApplyTiming.NextLaunch),

        new("android_guest_real_clock", DisplayCategory, RuntimeCVarType.Bool, "false",
            "CPU: the game reads the real clock directly instead of through the stepped clock lock. "
            + "Less contention between threads. Takes effect at the next launch.",
            ApplyTiming: SettingApplyTiming.NextLaunch),

        new(Refii.Core.Engine_GuestIdleWaits.YieldBackoffKey, DisplayCategory, RuntimeCVarType.Bool, "true",
            "CPU: a guest thread that keeps yielding while it waits sleeps for a moment between yields. "
            + "Reduces busy-spin heat. Takes effect at the next launch.",
            ApplyTiming: SettingApplyTiming.NextLaunch),

        new(Refii.Core.Engine_GuestIdleWaits.ShortSleepsKey, DisplayCategory, RuntimeCVarType.Bool, "false",
            "CPU: a sleep the game asks for that is shorter than a millisecond lasts as "
            + "long as it asked instead of none at all. Takes effect at the next launch.",
            ApplyTiming: SettingApplyTiming.NextLaunch),

        new(Refii.Core.Engine_GuestIdleWaits.TickWaitKey, DisplayCategory, RuntimeCVarType.Int, "500",
            "CPU: the longest sleep, in microseconds, the game's simulation thread takes "
            + "while waiting for its next tick (500 to 8000). Takes effect at the next launch.",
            ApplyTiming: SettingApplyTiming.NextLaunch),

        new(Refii.Core.Engine_GuestIdleWaits.CompletionKey, DisplayCategory, RuntimeCVarType.Int, "1",
            "CPU: how often, in milliseconds, the frames presented are reported finished (1 to 8). "
            + "Takes effect at the next launch.",
            ApplyTiming: SettingApplyTiming.NextLaunch),

        new(Refii.Core.Engine_GuestIdleWaits.RexNetIdleKey, DisplayCategory, RuntimeCVarType.Int, "16",
            "Network: how long, in milliseconds, RexNet's event thread sleeps between "
            + "checks once idle for two seconds (16 to 1000). Takes effect at the next launch.",
            ApplyTiming: SettingApplyTiming.NextLaunch),

        new(Refii.Core.Engine_GuestIdleWaits.WaitCheckKey, DisplayCategory, RuntimeCVarType.Int, "1",
            "CPU: how often, in milliseconds, a waiting game thread looks again as a safety net (1 to 100). "
            + "Takes effect at the next launch.",
            ApplyTiming: SettingApplyTiming.NextLaunch),
    ];
}
