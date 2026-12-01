using System.Collections.Generic;

namespace Refii.Launcher.Core;

public static partial class RuntimeCVarsGodot
{
    private static IEnumerable<RuntimeCVarDefinition> PlatformDefinitions() =>
    [
        // ==================== MOBILE RENDERER ====================
        new(Refii.Models.Engine_MobileOpaqueOrder.DiscardKey, DisplayCategory, RuntimeCVarType.Int, "0",
            "Mobile renderer: where surfaces that can cut holes (leaves, grass, cut-out cards, swaying and "
            + "fading objects) draw among the solid ones: -16 to 16. Applies at the next launch.",
            Capabilities: SettingCapabilities.MobileRenderer,
            ApplyTiming: SettingApplyTiming.NextLaunch),

        new(Refii.Models.Engine_MobileOpaqueOrder.FrontToBackKey, DisplayCategory, RuntimeCVarType.Bool, "true",
            "Mobile renderer: solid surfaces draw nearest first, in bands of distance, instead of grouped by "
            + "shader and material alone, so the GPU skips more of the pixels hidden behind nearer things. Takes effect live.",
            Capabilities: SettingCapabilities.MobileRenderer),

        new(Refii.Models.Engine_MobileOpaqueOrder.TerrainKey, DisplayCategory, RuntimeCVarType.Int, "0",
            "Mobile renderer: where the ground draws among the solid surfaces: -16 to 16. Applies at the next launch.",
            Capabilities: SettingCapabilities.MobileRenderer,
            ApplyTiming: SettingApplyTiming.NextLaunch),

        new(Refii.Renderer.Mobile.MobileEnginePatchSwitches.FrontToBackReachKey, DisplayCategory, RuntimeCVarType.Int, "0",
            "Mobile renderer, with android_opaque_front_to_back: only surfaces within this many metres draw "
            + "nearest first; farther ones keep the engine's grouping by shader and material. 0 sorts every distance. Takes effect live.",
            Capabilities: SettingCapabilities.MobileRenderer),

        new(Refii.Renderer.Mobile.MobileEnginePatchSwitches.SunShadowBeyondFadeKey, DisplayCategory, RuntimeCVarType.Bool, "true",
            "Mobile renderer: surfaces past the end of the sun's shadow skip looking it up, whose result "
            + "there is always no shadow. The same picture. Takes effect live.",
            Capabilities: SettingCapabilities.MobileRenderer),

        new(Refii.Renderer.Mobile.MobileEnginePatchSwitches.SunShadowFacingAwayKey, DisplayCategory, RuntimeCVarType.Bool, "true",
            "Mobile renderer: surfaces turned away from the sun skip looking up its shadow, which the game's "
            + "shaders do not use there. The same picture. A mod shader with its own light() sees "
            + "ATTENUATION 1 (no shadow) from the sun on faces turned more than about 97 degrees from it; "
            + "turn this off for a mod that lights those faces. Takes effect live.",
            Capabilities: SettingCapabilities.MobileRenderer),

        new(Refii.Renderer.Mobile.MobileEnginePatchSwitches.LampOutOfRangeKey, DisplayCategory, RuntimeCVarType.Bool, "true",
            "Mobile renderer: a lamp's lighting stops where its range ends, instead of being worked out to zero "
            + "on every pixel of an object it touches. The same picture. A mod shader's own light() is "
            + "not called for a lamp whose ATTENUATION there is zero (out of range, or outside a spot's "
            + "cone); turn this off for a mod that lights without ATTENUATION. Takes effect live.",
            Capabilities: SettingCapabilities.MobileRenderer),

        new(Refii.Renderer.Mobile.MobileEnginePatchSwitches.LampBufferSkipsUnlitKey, DisplayCategory, RuntimeCVarType.Bool, "false",
            "Mobile renderer: lamps at zero brightness are left out of the frame's lights while objects keep "
            + "their lamp counts. The same picture. Takes effect live.",
            Capabilities: SettingCapabilities.MobileRenderer),

        new(Refii.Renderer.Mobile.MobileEnginePatchSwitches.DepthNotStoredKey, DisplayCategory, RuntimeCVarType.Bool, "false",
            "Mobile renderer: the 3D depth buffer is not written back to memory when nothing after the 3D pass "
            + "reads it, saving tile-memory bandwidth every frame. The same picture. Takes effect live.",
            Capabilities: SettingCapabilities.MobileRenderer),

        new(Refii.Models.Engine_MobileCutoutPrepass.Key, DisplayCategory, RuntimeCVarType.Bool, "false",
            "Mobile renderer: hedges and bushes are drawn depth first, so the pixels behind them are not lit for nothing. "
            + "Applies the next time you start the game.",
            Capabilities: SettingCapabilities.MobileRenderer,
            ApplyTiming: SettingApplyTiming.NextLaunch),

        new(Refii.Models.Engine_MobileCutoutPrepass.EqualKey, DeveloperCategory, RuntimeCVarType.Bool, "true",
            "Mobile renderer, testing, with android_cutout_depth_prepass: the cut-outs' colour draws compare depth EQUAL. "
            + "Takes effect at the next launch.",
            Capabilities: SettingCapabilities.MobileRenderer,
            ApplyTiming: SettingApplyTiming.NextLaunch),

        new(Refii.Models.Engine_MobileCutoutPrepass.ScopeKey, DeveloperCategory, RuntimeCVarType.String, "two_sided",
            "Mobile renderer, testing, with android_cutout_depth_prepass: which cut-outs are drawn depth first. "
            + "Takes effect at the next launch.",
            Capabilities: SettingCapabilities.MobileRenderer,
            ApplyTiming: SettingApplyTiming.NextLaunch),

        new(Refii.Entities.Engine_MobileHighlight.Key, DisplayCategory, RuntimeCVarType.Bool, "true",
            "Mobile renderer: draw the glow around the person or object the hero faces. Off: no outline. Takes effect live.",
            Capabilities: SettingCapabilities.MobileRenderer),

        new(Refii.Entities.Engine_MobileHighlight.DepthTestKey, DisplayCategory, RuntimeCVarType.Bool, "false",
            "Mobile renderer: the target outline is hidden behind walls by the depth buffer's own test "
            + "instead of reading a copy of the scene's depth. Takes effect live.",
            Capabilities: SettingCapabilities.MobileRenderer),

        // ==================== TOUCH ====================
        new(Refii.AndroidRuntime.AndroidQuickSettings.TouchOpacityKey, ControlsCategory, RuntimeCVarType.Double, "0.5",
            "Opacity of the on-screen touch controls (0.1 to 1.0).",
            Capabilities: SettingCapabilities.Touch),

        new(Refii.AndroidRuntime.AndroidQuickSettings.HideTouchControlsKey, ControlsCategory, RuntimeCVarType.Bool, "false",
            "Hide the on-screen touch controls overlay.",
            Capabilities: SettingCapabilities.Touch),

        new("canvas_lean", DisplayCategory, RuntimeCVarType.Bool, "true",
            "Touch 2D: draw the touch controls in the UI layer's screen pass when nothing shows between the two. "
            + "The same picture. Live.",
            Capabilities: SettingCapabilities.Touch),

        new(Refii.Game.GameIdlePower.ScreenMinutesKey, DisplayCategory, RuntimeCVarType.Int, "10",
            "Minutes with no touch input until play pauses and the screen may turn off (0 keeps the screen awake).",
            Capabilities: SettingCapabilities.Touch),

        // ==================== Android OS ====================
        new("android_render_thread", DisplayCategory, RuntimeCVarType.Bool, "true",
            "Android: run Godot's renderer on its own thread. Kept distinct from desktop render_thread for Android resume safety. "
            + "Takes effect at the next launch.",
            Capabilities: SettingCapabilities.AndroidOs,
            ApplyTiming: SettingApplyTiming.NextLaunch),

        new("android_guest_prime_core", DisplayCategory, RuntimeCVarType.Bool, "true",
            "Android CPU: hold the game's simulation thread on the fastest CPU cores with higher priority. "
            + "Takes effect at the next launch.",
            Capabilities: SettingCapabilities.AndroidOs,
            ApplyTiming: SettingApplyTiming.NextLaunch),

        new("android_host_off_prime", DisplayCategory, RuntimeCVarType.Bool, "true",
            "Android CPU: keep other engine and runtime threads off the fastest CPU cores so the simulation thread keeps headroom. "
            + "Takes effect at the next launch.",
            Capabilities: SettingCapabilities.AndroidOs,
            ApplyTiming: SettingApplyTiming.NextLaunch),

        new(Refii.AndroidRuntime.AndroidGuestPlacement.FollowCeilingKey, DisplayCategory, RuntimeCVarType.Bool, "false",
            "Android CPU: with android_guest_prime_core, keep moving the simulation thread to whichever cores currently allow the highest clock. "
            + "Takes effect at the next launch.",
            Capabilities: SettingCapabilities.AndroidOs,
            ApplyTiming: SettingApplyTiming.NextLaunch),

        new(Refii.AndroidRuntime.AndroidLoadPlacement.Key, DisplayCategory, RuntimeCVarType.String, "off",
            "Android CPU: run worker threads (and optionally main thread) on the bigger cores while a level builds. "
            + "Takes effect at the next launch.",
            "off|Off,workers|Workers,workers_main|Workers and main thread",
            Capabilities: SettingCapabilities.AndroidOs,
            ApplyTiming: SettingApplyTiming.NextLaunch),

        new("android_dotnet_gc", DisplayCategory, RuntimeCVarType.String, "GCgen0size=2000000 GCHighMemPercent=61",
            "Android memory: space-separated .NET GC NAME=VALUE settings (without DOTNET_ prefix) applied before runtime init. "
            + "Takes effect at the next launch.",
            Capabilities: SettingCapabilities.AndroidOs,
            ApplyTiming: SettingApplyTiming.NextLaunch),

        new(Refii.AndroidRuntime.AndroidPoolSpin.Key, DisplayCategory, RuntimeCVarType.String, "auto",
            "Android CPU: how many spin rounds an idle .NET thread-pool worker runs before sleeping (auto uses 35 on low RAM). "
            + "Takes effect at the next launch.",
            Capabilities: SettingCapabilities.AndroidOs,
            ApplyTiming: SettingApplyTiming.NextLaunch),

        new("android_loh_compaction", DisplayCategory, RuntimeCVarType.Bool, "true",
            "Android memory: compact the .NET large-object heap after loading screens to reclaim gaps.",
            Capabilities: SettingCapabilities.AndroidOs),

        new("android_memory_release", DisplayCategory, RuntimeCVarType.Bool, "true",
            "Android memory: periodically collect unneeded build allocations during loading and between areas.",
            Capabilities: SettingCapabilities.AndroidOs),

        new(Refii.Core.Engine_MemoryTier.BigCoreThreadKey, DisplayCategory, RuntimeCVarType.Bool, "false",
            "Android memory: with android_memory_release, run level-load collections on a faster-core thread. "
            + "Applies at the next level load.",
            Capabilities: SettingCapabilities.AndroidOs,
            ApplyTiming: SettingApplyTiming.NextLevelLoad),

        new(Refii.Core.Engine_MemoryTier.NonBlockingKey, DisplayCategory, RuntimeCVarType.Bool, "false",
            "Android memory: with android_memory_release, run level-load collections in the background instead of blocking workers. "
            + "Applies at the next level load.",
            Capabilities: SettingCapabilities.AndroidOs,
            ApplyTiming: SettingApplyTiming.NextLevelLoad),

        new(Refii.Core.Engine_MemoryTier.CeilingKey, DisplayCategory, RuntimeCVarType.Int, "0",
            "Android memory: with android_memory_release, collect when managed heap reaches this many MB (0 triggers every 200 MB of growth). "
            + "Applies at the next level load.",
            Capabilities: SettingCapabilities.AndroidOs,
            ApplyTiming: SettingApplyTiming.NextLevelLoad),
    ];
}
