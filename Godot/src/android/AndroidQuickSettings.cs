using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Refii.Core;
using Refii.Launcher.Core;

namespace Refii.AndroidRuntime;

/// <summary>
/// The Options panel's frame cap, graphics preset, vibration and launcher skip: each tap sets or steps one setting and
/// writes <c>refii.toml</c>, the same file the launcher's settings edit.
/// </summary>
/// <remarks>
/// LIVE. The host rereads the cap, render scale and mesh LOD from the file
/// (AndroidGameHost.RefreshRenderScale), and <see cref="ApplyPreset"/> hands the rest to
/// <see cref="Engine_RefiiConfig.TrySetGodotCvar"/>, whose listeners reload the placed lights,
/// the sun shadow's reach (High and Ultra cast the sun, Low and Medium do not) and the
/// props' draw ranges. Vibration is the launcher's <c>controller_vibration</c>, the one switch
/// for the host's rumble whether it reaches a controller or, played by touch, the phone;
/// GameInput rereads it.
/// </remarks>
public static class AndroidQuickSettings
{
    /// <summary>The caps the Frame limit row offers, a button each, left to right; 0 is uncapped.</summary>
    /// <remarks>20, 30 and 60 divide a 60 Hz panel's refresh, and 40 an 80 or 120 Hz panel's (a Galaxy
    /// S25+ runs its panel at 80 Hz for it); on a 60 Hz panel 40 alternates one and two refreshes. 20 is for a phone that cannot
    /// hold 30: it shows every frame for three refreshes, where a missed 30 alternates two and three.</remarks>
    public static readonly int[] FrameCaps = { 0, 20, 30, 40, 60 };

    /// <summary>The presets Options offers, in order.</summary>
    public static readonly string[] Presets =
        { GraphicsPresets.UltraLow, GraphicsPresets.Low, GraphicsPresets.Balanced, GraphicsPresets.High, GraphicsPresets.Ultra };

    /// <summary>The Frame limit row's name: the cap is the button that stands pressed, unless it was set by
    /// hand to one the row doesn't offer, which the name then states.</summary>
    /// <remarks>"Frame limit", not "FPS": beside "FPS counter" the two read as one setting.</remarks>
    public static string FrameCapLabel(int cap) =>
        Array.IndexOf(FrameCaps, Math.Max(0, cap)) >= 0 ? "Frame limit" : $"Frame limit: {cap} FPS";

    /// <summary>A cap's button text in the Frame limit row: the number, or the infinity sign for uncapped.</summary>
    public static string FrameCapChoiceLabel(int cap) =>
        cap <= 0 ? "\u221E" : cap.ToString(System.Globalization.CultureInfo.InvariantCulture);

    /// <summary>The preset's button text.</summary>
    public static string PresetLabel(string preset) => "Preset: " + GraphicsPresets.Label(preset);

    /// <summary>The configured cap; absent is uncapped.</summary>
    public static int FrameCap(string config) => FrameCap(RuntimeConfig.ReadValues(config));

    /// <summary>The configured cap from pre-read config values; absent is uncapped.</summary>
    public static int FrameCap(IReadOnlyDictionary<string, string> values) =>
        Math.Max(0, Engine_RefiiConfig.Int(values, "max_fps", 0));

    /// <summary>The preset the configured settings make.</summary>
    public static string Preset(string config) => Preset(RuntimeConfig.ReadValues(config));

    /// <summary>The preset the pre-read settings make.</summary>
    public static string Preset(IReadOnlyDictionary<string, string> values) => GraphicsPresets.Current(values);

    /// <summary>The rumble switch's key, shared with the launcher's Controls settings.</summary>
    public const string VibrationKey = "controller_vibration";

    /// <summary>The FPS counter button's text.</summary>
    public static string FpsCounterLabel(bool on) => on ? "FPS counter: On" : "FPS counter: Off";

    /// <summary>Whether the frame rate shows in the corner (<see cref="Refii.Game.GameFpsCounter"/>); absent is off.</summary>
    public static bool FpsCounter(string config) => FpsCounter(RuntimeConfig.ReadValues(config));

    /// <summary>Whether the frame rate shows in the corner from pre-read config values; absent is off.</summary>
    public static bool FpsCounter(IReadOnlyDictionary<string, string> values) =>
        Engine_RefiiConfig.Bool(values, Refii.Game.GameFpsCounter.Key, false);

    /// <summary>Writes <paramref name="on"/> as <c>fps_counter</c>.</summary>
    /// <exception cref="IOException">The file could not be written.</exception>
    public static void SetFpsCounter(string config, bool on) =>
        Update(config, values => values[Refii.Game.GameFpsCounter.Key] = on ? "true" : "false");

    /// <summary>Whether the app goes straight to the game, past the launcher (LauncherApp.ShouldSkipLauncher).</summary>
    public const string SkipLauncherKey = Refii.Launcher.LauncherApp.SkipLauncherKey;

    /// <summary>The skip-launcher button's text.</summary>
    public static string SkipLauncherLabel(bool on) => on ? "Skip launcher: On" : "Skip launcher: Off";

    /// <summary>Whether the next start skips the launcher; absent is off.</summary>
    public static bool SkipLauncher(string config) => SkipLauncher(RuntimeConfig.ReadValues(config));

    /// <summary>Whether the next start skips the launcher from pre-read config values; absent is off.</summary>
    public static bool SkipLauncher(IReadOnlyDictionary<string, string> values) =>
        Engine_RefiiConfig.Bool(values, SkipLauncherKey, false);

    /// <summary>Writes <paramref name="on"/> as <c>android_skip_launcher</c>.</summary>
    /// <exception cref="IOException">The file could not be written.</exception>
    public static void SetSkipLauncher(string config, bool on) =>
        Update(config, values => values[SkipLauncherKey] = on ? "true" : "false");

    /// <summary>The rumble's strength, a percentage, shared with the launcher's Controls settings.</summary>
    public const string VibrationStrengthKey = Refii.Game.GameInput.VibrationStrengthKey;

    /// <summary>The rumble's strength until the player picks another: half, which a phone's vibrator plays firmly enough.</summary>
    public const int VibrationStrengthDefault = Refii.Game.GameInput.MobileVibrationStrengthDefault;

    /// <summary>The strengths a tap steps through, in order; 0 is off.</summary>
    public static readonly int[] VibrationLevels = { 100, 75, 50, 25, 0 };

    /// <summary>The vibration button's text.</summary>
    public static string VibrationLabel(int level) => level <= 0 ? "Vibration: Off" : $"Vibration: {level}%";

    /// <summary>The rumble's strength as a percentage, 0 when <c>controller_vibration</c> is off; absent is <see cref="VibrationStrengthDefault"/>, as the launcher's defaults.</summary>
    public static int VibrationLevel(string config) => VibrationLevel(RuntimeConfig.ReadValues(config));

    /// <summary>The rumble's strength as a percentage from pre-read config values.</summary>
    public static int VibrationLevel(IReadOnlyDictionary<string, string> values) =>
        Engine_RefiiConfig.Bool(values, VibrationKey, true)
            ? Math.Clamp(Engine_RefiiConfig.Int(values, VibrationStrengthKey, VibrationStrengthDefault), 1, 100)
            : 0;

    /// <summary>The strength after <paramref name="current"/>; one not in the list steps to the first.</summary>
    public static int NextVibrationLevel(int current)
    {
        int at = Array.IndexOf(VibrationLevels, Math.Max(0, current));
        return VibrationLevels[(at + 1) % VibrationLevels.Length];
    }

    /// <summary>Writes <paramref name="level"/>: 0 turns <c>controller_vibration</c> off and keeps the strength; above 0 turns it on at that strength.</summary>
    /// <exception cref="IOException">The file could not be written.</exception>
    public static void SetVibrationLevel(string config, int level) =>
        Update(config, values =>
        {
            values[VibrationKey] = level > 0 ? "true" : "false";
            if (level > 0) values[VibrationStrengthKey] = Math.Clamp(level, 1, 100).ToString(System.Globalization.CultureInfo.InvariantCulture);
        });

    /// <summary>Writes <paramref name="cap"/> as <c>max_fps</c>.</summary>
    /// <exception cref="IOException">The file could not be written.</exception>
    public static void SetFrameCap(string config, int cap) =>
        Update(config, values => values["max_fps"] = Math.Max(0, cap).ToString(System.Globalization.CultureInfo.InvariantCulture));

    /// <summary>Writes <paramref name="preset"/>'s settings and passes each to <paramref name="live"/>.</summary>
    /// <param name="config">The runtime configuration file.</param>
    /// <param name="preset">A preset name from <see cref="GraphicsPresets"/>.</param>
    /// <param name="live">Receives each written setting for the running game, as name and value.</param>
    /// <exception cref="IOException">The file could not be written.</exception>
    public static void ApplyPreset(string config, string preset, Action<string, string> live)
    {
        IReadOnlyDictionary<string, string>? chosen = null;
        Update(config, values =>
        {
            if (GraphicsPresets.Writes(preset, values) is not { } picked || !GraphicsPresets.Apply(preset, values))
            {
                throw new ArgumentException("Unknown graphics preset: " + preset, nameof(preset));
            }

            chosen = picked;
        });

        foreach ((string key, string value) in chosen!)
        {
            live(key, value);
        }
    }

    /// <summary>A setting's configured value, unquoted; absent is the setting's default.</summary>
    public static string Value(string config, string key) => Value(RuntimeConfig.ReadValues(config), key);

    /// <summary>A setting's configured value from pre-read config values, unquoted; absent is the setting's default.</summary>
    public static string Value(IReadOnlyDictionary<string, string> values, string key) =>
        values.TryGetValue(key, out string? value)
            ? value.Trim().Trim('"')
            : RuntimeCVarSet.DefaultOf(key);

    /// <summary>
    /// Writes one graphics setting and passes it to <paramref name="live"/>. The stored preset becomes the one
    /// the settings now make, "custom" when they match none, as a change in the launcher stores it.
    /// </summary>
    /// <exception cref="IOException">The file could not be written.</exception>
    public static void SetGraphics(string config, string key, string value, Action<string, string> live) =>
        SetGraphics(config, new[] { (key, value) }, live);

    /// <summary>
    /// Writes several graphics settings at once (an Options row and the settings that move with it,
    /// <see cref="Refii.AndroidRuntime.AndroidGraphicsOptions.Writes"/>) and passes each to <paramref name="live"/>.
    /// </summary>
    /// <exception cref="IOException">The file could not be written.</exception>
    public static void SetGraphics(string config, IEnumerable<(string Key, string Value)> settings, Action<string, string> live)
    {
        List<(string Key, string Value)>? written = null;
        Update(config, values =>
        {
            written = settings.ToList();
            foreach ((string key, string value) in written)
            {
                values[key] = value;
            }

            values[GraphicsPresets.Key] = GraphicsPresets.Current(values);
        });

        foreach ((string key, string value) in written!)
        {
            live(key, value);
        }
    }

    /// <summary>Hides gameplay controls while keeping the Options button reachable.</summary>
    public const string HideTouchControlsKey = "hide_touch_controls";

    /// <summary>Reads whether the player chose to hide gameplay controls.</summary>
    public static bool HideTouchControls(string config) =>
        Engine_RefiiConfig.Bool(RuntimeConfig.ReadValues(config), HideTouchControlsKey, false);

    /// <summary>Persists the overlay preference alongside the player's touch layout settings.</summary>
    public static void SetHideTouchControls(string config, bool hidden) =>
        Update(config, values => values[HideTouchControlsKey] = hidden ? "true" : "false");

    /// <summary>The touch controls' opacity key, which they reread every couple of seconds.</summary>
    public const string TouchOpacityKey = "touch_opacity";

    /// <summary>The touch controls' opacity, 0.1 to 1; absent is the launcher's 0.5.</summary>
    public static float TouchOpacity(string config) =>
        Math.Clamp(Engine_RefiiConfig.Float(RuntimeConfig.ReadValues(config), TouchOpacityKey, 0.5f), 0.1f, 1f);

    /// <summary>Writes the touch controls' opacity, stepped to tenths and kept within 0.1 to 1.</summary>
    /// <exception cref="IOException">The file could not be written.</exception>
    public static void SetTouchOpacity(string config, float opacity) =>
        Update(config, values =>
            values[TouchOpacityKey] = Math.Clamp(MathF.Round(opacity, 1), 0.1f, 1f)
                .ToString("0.0", System.Globalization.CultureInfo.InvariantCulture));

    /// <summary>Reads, mutates, writes the active title's file once, and shares changes with sibling titles.</summary>
    private static void Update(string config, Action<SortedDictionary<string, string>> mutate)
    {
        SortedDictionary<string, string> before = RuntimeConfig.ReadValues(config);
        var values = new SortedDictionary<string, string>(before, before.Comparer);
        mutate(values);
        if (!RuntimeConfig.WriteValues(config, values, out string error))
        {
            throw new IOException("Cannot write " + config + ": " + error);
        }

        Engine_RefiiConfig.InvalidateCache();
        RuntimeConfig.ShareWithOtherTitles(config, before, values);
    }
}
