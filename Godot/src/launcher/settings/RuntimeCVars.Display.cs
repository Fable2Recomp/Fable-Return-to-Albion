using System;
using System.Collections.Generic;

namespace Refii.Launcher.Core;

public static partial class RuntimeCVarsGodot
{
    private static IEnumerable<RuntimeCVarDefinition> DisplayDefinitions() =>
    [
        new("display_aspect", DisplayCategory, RuntimeCVarType.String, "16:9",
            "The shape of the window. Picking one narrows the resolution list below to the "
            + "sizes that match it, the way a modern game's video options do.",
            "16:9,16:10,4:3,21:9,32:9",
            Capabilities: SettingCapabilities.DesktopWindow),

        new("hud_aspect_lock", DisplayCategory, RuntimeCVarType.String, "16:9",
            "Maximum aspect ratio the HUD anchors to on ultrawide displays (16:9, 21:9, or 32:9). "
            + "Keeps corner HUD elements centered without cropping the 3D world.",
            "16:9,21:9,32:9",
            Capabilities: SettingCapabilities.DesktopWindow),

        new("menu_aspect_lock", DisplayCategory, RuntimeCVarType.String, "16:9",
            "Maximum aspect ratio for full-screen menus, books, backgrounds, and loading screens on "
            + "ultrawide displays (16:9, 21:9, or 32:9). Narrower locks frame the sides with themed smoke.",
            "16:9,21:9,32:9",
            Capabilities: SettingCapabilities.DesktopWindow),

        new("display_resolution", DisplayCategory, RuntimeCVarType.String, "1280x720",
            "The window size, chosen from the sizes that fit the aspect ratio above. This "
            + "replaces typing a width and a height by hand.",
            Capabilities: SettingCapabilities.DesktopWindow),

        new("camera_fov_offset", DisplayCategory, RuntimeCVarType.Int, "0",
            "Gameplay camera vertical field-of-view offset in degrees (-15 to +35; 0 keeps each game's "
            + "original FOV). Updates live and saves back when changed in the in-game Display options."),

        new(GraphicsPresets.Key, DisplayCategory, RuntimeCVarType.String, GraphicsPresets.DefaultPreset,
            "Overall graphics preset: Ultra Low, Low, Balanced, High, Ultra, or Custom. "
            + "Adjusts shaders, resolution scaling, global illumination, sun and lamp shadow budgets, "
            + "and draw detail together without changing your chosen Look or texture enhancement. "
            + "Changing any preset setting afterwards reads as Custom.",
            "ultra_low|Ultra Low,low|Low,balanced|Balanced,high|High,ultra|Ultra,custom|Custom"),

        new(GraphicsPresets.RevisionKey, DisplayCategory, RuntimeCVarType.Int, "1",
            "The preset revision these settings were last written from; a configuration still on a "
            + "named preset takes that preset's newer values once on its next start."),

        new("max_fps", DisplayCategory, RuntimeCVarType.Int, "0",
            "Frame rate cap. 0 is uncapped, which with vsync off will run the GPU as hard "
            + "as it can. The SIMULATION is not affected: the guest advances on its own "
            + "fixed step and only the drawing rate changes."),

        new("unfocused_max_fps", DisplayCategory, RuntimeCVarType.Int, "0",
            "Frame rate cap while the game window is unfocused. 0 keeps the configured FPS "
            + "uncapped even in the background; set e.g. 30 to save GPU power when alt-tabbed.",
            Capabilities: SettingCapabilities.DesktopWindow),

        new(Refii.Game.GameFpsCounter.Key, DisplayCategory, RuntimeCVarType.Bool, "false",
            "Show the frame rate, small, in the top left corner of the screen."),

        new("ui_text_style", DisplayCategory, RuntimeCVarType.String, "console",
            "How menu and HUD text is drawn. 'Xbox 360' draws it as thin as the console did: "
            + "each glyph on whole pixels and its edges blended as the 360 blended them. "
            + "'Smooth' draws the font's own antialiased edges, softer and slightly heavier. "
            + "Takes effect the next time the game starts.",
            "console|Xbox 360,smooth|Smooth",
            OwnerTitle: Refii.Core.Engine_Title.Fable2.Folder,
            ApplyTiming: SettingApplyTiming.NextLaunch),

        new("vsync_mode", DisplayCategory, RuntimeCVarType.String, "mailbox",
            "How frames meet the display. 'mailbox' shows the newest finished frame at each "
            + "refresh with no tearing and no cap at a fraction of the refresh rate; 'on' "
            + "waits for every refresh, so a frame that misses one shows at half the rate; "
            + "'adaptive' waits when the frame is fast and tears when it is slow; 'off' "
            + "draws as fast as it can and may tear. Where the driver has no mailbox it falls "
            + "back to 'adaptive', and to 'on' only if that is missing too.",
            "mailbox|Mailbox,on|On,adaptive|Adaptive,off|Off",
            Capabilities: SettingCapabilities.DesktopWindow),

        new("draw_latency_ticks", DisplayCategory, RuntimeCVarType.Double, "0",
            "How far behind the game's simulation the picture is drawn, in 1/15 s ticks. "
            + "The 360 drew half a tick behind. 0 follows the frame time: half a tick plus "
            + "one frame, so a faster display draws closer to the simulation. A fixed value "
            + "below what the frame time allows makes motion hold and step instead of "
            + "gliding; above 1.5 adds lag for nothing."),

        new("rendering_driver", DisplayCategory, RuntimeCVarType.String,
            OperatingSystem.IsWindows() ? "d3d12"
            : OperatingSystem.IsMacOS() ? "metal"
            : "vulkan",
            "The graphics API Godot draws the game with. Windows offers Direct3D 12 (required for HDR) "
            + "or Vulkan; macOS uses Metal; everywhere else it is Vulkan. Takes effect at the next launch.",
            OperatingSystem.IsMacOS() ? "metal|Metal" : "d3d12|Direct3D 12,vulkan|Vulkan",
            Capabilities: SettingCapabilities.DesktopWindow,
            ApplyTiming: SettingApplyTiming.NextLaunch),

        new("render_thread", DisplayCategory, RuntimeCVarType.Bool, "true",
            "Run Godot's renderer on its own thread, so the frame costs the longer of the "
            + "game update and the draw rather than their sum. Godot marks this mode "
            + "experimental; off follows Godot's default. Takes effect at the next launch.",
            Capabilities: SettingCapabilities.DesktopWindow,
            ApplyTiming: SettingApplyTiming.NextLaunch),

        new("gpu_profile", DisplayCategory, RuntimeCVarType.Bool, "false",
            "Print Godot's own per-pass GPU profile once a second to the log: shadows, "
            + "opaque, sky, transparent, SDFGI, fog and tonemap, each with its GPU and CPU "
            + "milliseconds. The engine's `--gpu-profile`; costs a little per frame while "
            + "on. Takes effect at the next launch.",
            ApplyTiming: SettingApplyTiming.NextLaunch),

        new("perf_overlay", DisplayCategory, RuntimeCVarType.Bool, "false",
            "Show the live performance overlay from the start: frame rate, frame time, the "
            + "main thread, the render thread's CPU and GPU time, draw calls, video memory, "
            + "and Godot's per-pass GPU split when gpu_profile is on. F5 toggles it in game "
            + "either way. Costs nothing measurable; it redraws its text four times a second. "
            + "Takes effect at the next launch.",
            ApplyTiming: SettingApplyTiming.NextLaunch),

        new("renderdoc", DisplayCategory, RuntimeCVarType.Bool, "false",
            "Arm RenderDoc's Vulkan capture layer for the game: F12 or the debug channel's "
            + "`capture` op writes a frame capture (.rdc) into the user data folder's "
            + "captures/. Needs a RenderDoc install (renderdoc_path, or renderdoccmd on PATH, "
            + "or one under ~/.local/share/refii/renderdoc). NOT FOR PLAY: the layer costs most of "
            + "the render thread even when nothing is being captured (measured 66 -> 15 fps), so "
            + "turn it on for a capture session only. Takes effect at the next launch.",
            ApplyTiming: SettingApplyTiming.NextLaunch),

        new("renderdoc_path", DisplayCategory, RuntimeCVarType.String, "",
            "The unpacked RenderDoc directory (the one holding bin/ and lib/), when it is "
            + "not on PATH or under ~/.local/share/refii/renderdoc. Empty searches those. "
            + "Takes effect at the next launch.",
            ApplyTiming: SettingApplyTiming.NextLaunch),

        new("render_scale_percent", DisplayCategory, RuntimeCVarType.Int, "100",
            "Renders the 3D world at this percentage of the window and scales it up, "
            + "leaving the UI and text at full resolution. Below 100 buys frame rate on a "
            + "GPU-bound machine; above 100 is supersampling."),

        new("msaa", DisplayCategory, RuntimeCVarType.Int, "0",
            "Multisample anti-aliasing on the 3D world. Costs memory bandwidth rather than "
            + "shading, so it is usually cheaper than supersampling for the same edge "
            + "quality. It smooths geometry edges only, not shimmer inside a surface.",
            "0|Off,2|2x,4|4x,8|8x",
            Capabilities: SettingCapabilities.ForwardPlus),

        new("screen_space_aa", DisplayCategory, RuntimeCVarType.String, "off",
            "Post-process anti-aliasing: smooths every edge, including shimmer MSAA cannot "
            + "reach, at a small cost. FXAA is the cheapest and the softest; SMAA keeps more "
            + "detail.",
            "off|Off,fxaa|FXAA,smaa|SMAA"),

        new("taa", DisplayCategory, RuntimeCVarType.Bool, "false",
            "Temporal anti-aliasing: accumulates jittered frames, which removes shimmer that "
            + "no other method does, at the price of softness and some ghosting in motion. "
            + "Not applied with FSR 2.2, which is temporal anti-aliasing itself.",
            Capabilities: SettingCapabilities.ForwardPlus),

        new("render_scaler", DisplayCategory, RuntimeCVarType.String, "bilinear",
            "How the 3D world is scaled to the window when it renders below 100%. FSR 1.0 "
            + "sharpens each frame on its own; FSR 2.2 accumulates detail over frames and, at "
            + "Native, is anti-aliasing at full resolution. Nearest is a crisp pixel scale. "
            + "Off by default: the game reaches its frame rate at native resolution.",
            "bilinear|Bilinear,fsr|FSR 1.0,fsr2|FSR 2.2,nearest|Nearest",
            Capabilities: SettingCapabilities.ForwardPlus),

        new("fsr_quality", DisplayCategory, RuntimeCVarType.String, "custom",
            "FSR's quality mode: the resolution the 3D world renders at before FSR scales "
            + "it up, as AMD defines each mode. Custom uses render_scale_percent. Only read "
            + "when render_scaler is FSR 1.0 or FSR 2.2; FSR 1.0 at Native does nothing.",
            "custom|Custom (render_scale_percent),native|Native (100%),"
            + "ultra_quality|Ultra Quality (77%),quality|Quality (67%),"
            + "balanced|Balanced (59%),performance|Performance (50%),"
            + "ultra_performance|Ultra Performance (33%)",
            Capabilities: SettingCapabilities.ForwardPlus),

        new("fsr_sharpness", DisplayCategory, RuntimeCVarType.Double, "0.2",
            "Sharpening for FSR 1.0 and FSR 2.2: 0 is the sharpest, and sharpness halves "
            + "with each whole step up to 2. 0.2 is Godot's default.",
            Capabilities: SettingCapabilities.ForwardPlus),

        new("texture_mipmap_bias", DisplayCategory, RuntimeCVarType.Double, "0",
            "Texture sharpness at a distance. Below 100% render scale the bias already "
            + "follows the scale, so an upscaled frame keeps native texture detail; this is "
            + "added to that. Negative is sharper and grainier, positive is softer; -0.75 to "
            + "0 is the useful range."),

        new("anisotropic_filtering", DisplayCategory, RuntimeCVarType.Int, "4",
            "Texture sharpness on surfaces seen at a slant — roads and floors running away "
            + "from the camera. 4x is Godot's default.",
            "0|Off,2|2x,4|4x,8|8x,16|16x"),

        new("debanding", DisplayCategory, RuntimeCVarType.Bool, "false",
            "Adds a trace of noise to hide banding in smooth gradients such as the sky, fog "
            + "and dark interiors."),

        new("borderless", DisplayCategory, RuntimeCVarType.Bool, "false",
            "Drops the window's title bar and border. With a window sized to the monitor "
            + "this is the usual 'borderless fullscreen', which alt-tabs faster than "
            + "exclusive fullscreen.",
            Capabilities: SettingCapabilities.DesktopWindow),

        new("hdr_2d", DisplayCategory, RuntimeCVarType.Bool, "true",
            "World and 2D colour in half floats (on) or 10 bits (off). Off halves the "
            + "colour bandwidth for highlights that clip a little sooner; a change pauses the game "
            + "a few seconds while the GPU's pipelines are rebuilt."),

        new(Refii.Game.GameIdlePower.ScreenMinutesKey, DisplayCategory, RuntimeCVarType.Int, "10",
            "Minutes with no input until play pauses and the screen may turn off (0 keeps the screen awake)."),

        new(Refii.Game.GameCanvasResolution.Key, DisplayCategory, RuntimeCVarType.Bool, "false",
            "Touch devices: the window's 2D, and the world's finished image under it, drawn at the game's "
            + "layout size (about 1560 x 739) and stretched to the screen by the copy that shows the "
            + "frame, instead of at the screen's own pixels; the world keeps as many pixels as "
            + "render_scale_percent gives. The tone-map pass and every 2D pass touch about half the "
            + "pixels on a 2280 x 1080 display. The HUD is drawn at that size already; the stretch "
            + "repeats pixels rather than blending them, so text and the touch controls' edges are a "
            + "little uneven, and the target outline is thinner. Takes effect live.",
            Capabilities: SettingCapabilities.Touch),
    ];
}
