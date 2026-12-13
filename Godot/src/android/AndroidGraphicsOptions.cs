using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Refii.Launcher.Core;

namespace Refii.AndroidRuntime;

/// <summary>How much a graphics setting moves the frame rate across its steps, as the panel shows it.</summary>
public enum AndroidGraphicsImpact { Low, Medium, High }

/// <summary>
/// One graphics setting the Options panel steps with its - and + buttons: its <c>refii.toml</c> key, the
/// name it shows, how much it costs, the values the buttons step through (worst picture first) and how a
/// value reads. A row may also move other settings with it (<see cref="Linked"/>), so the player sees one
/// choice where the file keeps several.
/// </summary>
/// <param name="Key">The setting's key in refii.toml: the one the row reads its step from.</param>
/// <param name="Name">The row's name.</param>
/// <param name="Impact">How much the setting moves the frame rate across its steps.</param>
/// <param name="About">What the setting does, for the row's ? button.</param>
/// <param name="Steps">The values in order, as written to the file.</param>
/// <param name="Show">The text for a value; one off the steps reads as written.</param>
public sealed record AndroidGraphicsOption(
    string Key, string Name, AndroidGraphicsImpact Impact, string About, string[] Steps, Func<double, string> Show)
{
    /// <summary>Other settings that take a value of their own at each step: key, then one value per step of <see cref="Steps"/>.</summary>
    public IReadOnlyList<(string Key, string[] Values)> Linked { get; init; } = Array.Empty<(string, string[])>();

    /// <summary>A setting this row only matters while it is on (not 0 or false), or null: the sun shadow's
    /// quality and softness while the Shadow distance is Off change nothing on screen.</summary>
    public string? Needs { get; init; }
}

/// <summary>
/// The graphics settings the in-game Options panel offers besides the preset: those that change the
/// picture and that the running game picks up at once, or at the next loading screen where it says so.
/// The host rereads the render scale and mesh LOD (<see cref="Refii.Game.GameWindow"/>); the rest reach
/// their readers through <see cref="Refii.Core.Engine_RefiiConfig.TrySetGodotCvar"/> (placed lights, the
/// sun shadow's depth and reach, the props' draw ranges, the trees' far reach, hand-over and coarser levels, the
/// ground's coarser levels, the bloom, and the undergrowth at its next build). The host also rereads the
/// sun shadow's map size and edge filter (<see cref="Refii.Game.GameWindowSettings"/>). Settings read only at launch
/// (the characters' draw distance, the trees' shadow reach and thinned crowns) are left to the launcher.
/// </summary>
/// <remarks>
/// The names are a player's words, not the settings' keys: "Resolution", not render scale; "Distant
/// detail", not mesh LOD pixels. Settings the presets always move together are one row with
/// <see cref="AndroidGraphicsOption.Linked"/> steps, each step one of the presets' own combinations, so
/// stepping a row through a preset's value lands on that preset again.
/// </remarks>
public static class AndroidGraphicsOptions
{
    /// <summary>Resolution uses the same reference in the launcher and in play.</summary>
    internal const string ResolutionHelp = "How sharp the world is drawn. The percentage uses 720p unless Scale from screen is on. Lower values are softer and faster.";

    /// <summary>The rows, top to bottom.</summary>
    /// <remarks>The impacts are from the phone measurements in GraphicsPresets: the render scale is
    /// most of the GPU's work (on the S25+, 60% saved about 6% against 67%, and 30% is the largest part
    /// of Low's 28% off High); the sun shadow off is about 12% alone; eight lit lamps to four
    /// took 8% on an Adreno 640 (2-3% in the 2026-11-07 walks: 24 to 8 at High, 8 to 4 at Medium, so Lamps
    /// reads Low); every lamp that casts renders its own shadow map. Distant detail and
    /// object distance are most of the rest of Ultra's +25-30% over High; trees past 300 m are 7.6% of
    /// the S10e's frame at Bower Lake and half the undergrowth 7.5%; the trees' hand-over at half the distance
    /// 3-7% on the S10e at Low. The lamp range and bloom moved
    /// nothing measurable. Shadow softness Off to High cost the S25+ about 9%; shadow quality 1024 to
    /// 2048 nothing measurable.</remarks>
    public static readonly AndroidGraphicsOption[] All =
    {
        new("render_scale_percent", "Resolution", AndroidGraphicsImpact.High,
            ResolutionHelp,
            new[] { "30", "40", "45", "50", "60", "67", "75", "85", "100" },
            v => Number(v) + "%"),
        // Larger pixels is coarser: a model's simpler versions from nearer. The trees' and the ground's own
        // coarser levels move with it, as every preset sets them.
        new("mesh_lod_pixels", "Distant detail", AndroidGraphicsImpact.Medium,
            "How soon models, trees and the ground switch to their simpler versions as they get further away. Low switches early (plainer distance, faster); Ultra keeps full detail furthest.",
            new[] { "4", "3", "2", "1", "0.75", "0.5" },
            v => v switch { 4 => "Low", 3 => "Medium", 2 => "High", 1 => "Very High", 0.75 => "Ultra", 0.5 => "Max", _ => Number(v) })
        {
            Linked = new[]
            {
                ("tree_lod_bias", new[] { "0.5", "0.5", "0.75", "1", "1", "1" }),
                ("terrain_lod_bias", new[] { "0.5", "0.75", "1", "1", "1", "1" }),
            },
        },
        // 0 lifts the size culling altogether.
        new("prop_cull_distance_scale", "Object distance", AndroidGraphicsImpact.Medium,
            "How far away small objects (crates, barrels, produce, furniture, fences) are still drawn, as a share of the PC version's distances. All draws every object at any distance.",
            new[] { "0.4", "0.5", "0.6", "0.8", "1", "1.25", "1.5", "2", "0" },
            v => v == 0 ? "All" : Number(v * 100) + "%"),
        // 0 keeps every tree's stated reach (up to about a kilometre).
        new("tree_far_reach", "Tree distance", AndroidGraphicsImpact.Medium,
            "How far away trees are still drawn. Distant trees are many small leaves, which an older phone pays for whatever the resolution; a shorter distance thins the far tree line. With far trees drawn as pictures it costs little.",
            new[] { "200", "250", "300", "350", "500", "0" },
            v => v == 0 ? "All" : Number(v) + " m"),
        // A share of each tree's stated hand-over distance, held at 40 m or more (Engine_TreeReach).
        new(Refii.Level.Engine_TreeReach.TreeHandoverKey, "Full-detail tree distance", AndroidGraphicsImpact.Medium,
            "How far away trees keep their full models before the game's simpler far models take over, as a share of the usual distance. Lower is faster in forests; nearby trees look a little plainer.",
            new[] { "0.5", "0.75", "1" },
            v => Number(v * 100) + "%"),
        new(Refii.Level.Engine_LevelProps.FoliageDensityKey, "Plant density", AndroidGraphicsImpact.Medium,
            "How much of the grass, ferns and nettles is drawn, thinned evenly. Trees stay whole. Takes effect at the next loading screen.",
            new[] { "0.25", "0.5", "0.75", "1" },
            v => Number(v * 100) + "%"),
        // The props' shadow reach moves with the distance: the presets give the full reach only from 120 m.
        new("sun_shadow_distance", "Shadow distance", AndroidGraphicsImpact.High,
            "How far from you the sun and moon cast moving shadows; further also lets smaller objects cast them. Off removes them, a large saving.",
            new[] { "0", "50", "80", "100", "120", "160", "200" },
            v => v == 0 ? "Off" : Number(v) + " m")
        {
            Linked = new[] { ("sun_shadow_reach_scale", new[] { "0.5", "0.5", "0.5", "0.75", "1", "1", "1" }) },
        },
        new(Refii.Game.GameWindowSettings.SunShadowMapKey, "Shadow quality", AndroidGraphicsImpact.Low,
            "How finely the sun's shadows are drawn. Higher shows smaller leaf and branch shadows and tighter edges, for a little more memory. Needs Shadow distance on.",
            new[] { "1024", "2048", "4096" },
            v => v switch { 1024 => "Low", 2048 => "Medium", 4096 => "High", _ => Number(v) })
        {
            Needs = "sun_shadow_distance",
        },
        new(Refii.Game.GameWindowSettings.SunShadowFilterKey, "Shadow softness", AndroidGraphicsImpact.Medium,
            "How smooth the edges of the sun's shadows are. Off shows hard, stepped edges; Low is soft but grainy; Medium and High are smoother and cost more. Needs Shadow distance on.",
            new[] { "0", "1", "2", "3" },
            v => v switch { 0 => "Off", 1 => "Low", 2 => "Medium", 3 => "High", _ => Number(v) })
        {
            Needs = "sun_shadow_distance",
        },
        // 0 lights every one within the range. The range moves with the count: the presets reach further
        // only once 32 or more are lit.
        new("placed_light_limit", "Lamps", AndroidGraphicsImpact.Low,
            "How many of the nearest lamps, torches and fires light their surroundings at once, and from how far; the rest fade out until you come near. All lights every one.",
            new[] { "4", "8", "16", "24", "32", "48", "0" },
            v => v == 0 ? "All" : Number(v))
        {
            Linked = new[] { ("placed_light_range", new[] { "45.0", "45.0", "45.0", "45.0", "65.0", "65.0", "85.0" }) },
        },
        new("placed_light_shadows", "Lamp shadows", AndroidGraphicsImpact.High,
            "Lets lamps and torches near you cast moving shadows. Each one draws its own shadow, so it costs a lot.",
            new[] { "false", "true" },
            v => v != 0 ? "On" : "Off"),
        new("bloom_scale", "Bloom", AndroidGraphicsImpact.Low,
            "The soft glow around bright light. The sun, the moon and lamp halos glow either way.",
            new[] { "0", "0.25", "0.5", "1" },
            v => v switch { 0 => "Off", 0.25 => "Low", 0.5 => "Medium", 1 => "High", _ => Number(v) }),
    };

    /// <summary>
    /// Every setting a step to <paramref name="value"/> writes: the row's own key, then each linked setting's
    /// value at that step. A value off the steps (set by hand) writes only the row's key.
    /// </summary>
    public static IReadOnlyList<(string Key, string Value)> Writes(AndroidGraphicsOption option, string value)
    {
        var writes = new List<(string, string)> { (option.Key, value) };
        int at = Index(option, value);
        if (Parse(option.Steps[at]) == Parse(value))
        {
            foreach ((string key, string[] values) in option.Linked)
            {
                writes.Add((key, values[at]));
            }
        }

        return writes;
    }

    /// <summary>Whether a row changes anything with the settings as they are: false while the setting it
    /// <see cref="AndroidGraphicsOption.Needs"/> is off, so the panel can grey its buttons.</summary>
    public static bool Applies(AndroidGraphicsOption option, Func<string, string> valueOf) =>
        option.Needs is not { } needed || Parse(valueOf(needed)) != 0;

    /// <summary>
    /// The value one step from <paramref name="current"/> (<paramref name="direction"/> -1 or +1), stopping at
    /// either end; one off the steps moves from the step nearest it.
    /// </summary>
    public static string Step(AndroidGraphicsOption option, string current, int direction)
    {
        int at = Index(option, current);
        return option.Steps[Math.Clamp(at + Math.Sign(direction), 0, option.Steps.Length - 1)];
    }

    /// <summary>Whether a step in <paramref name="direction"/> would change <paramref name="current"/>.</summary>
    public static bool CanStep(AndroidGraphicsOption option, string current, int direction)
    {
        int at = Index(option, current);
        bool exact = Parse(option.Steps[at]) == Parse(current);
        int to = at + Math.Sign(direction);
        return to >= 0 && to < option.Steps.Length || !exact;
    }

    /// <summary>The impact line under a row's name.</summary>
    public static string ImpactLabel(AndroidGraphicsImpact impact) => "Perf impact: " + impact;

    /// <summary>The value's text: the row's own wording for a step, the number for anything else.</summary>
    public static string Label(AndroidGraphicsOption option, string value) => option.Show(Parse(value));

    /// <summary>The step equal to <paramref name="value"/>, or the one nearest it by number.</summary>
    private static int Index(AndroidGraphicsOption option, string value)
    {
        double wanted = Parse(value);
        return Enumerable.Range(0, option.Steps.Length).MinBy(i => Math.Abs(Parse(option.Steps[i]) - wanted));
    }

    /// <summary>A value as a number: true is 1, false 0, anything unreadable 0.</summary>
    private static double Parse(string value)
    {
        value = value.Trim().Trim('"');
        if (bool.TryParse(value, out bool on)) return on ? 1 : 0;
        return double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out double number) ? number : 0;
    }

    private static string Number(double value) => Math.Round(value, 2).ToString("0.##", CultureInfo.InvariantCulture);
}

/// <summary>Quality choices for Android phones using the shared Mobile renderer.</summary>
internal static class AndroidGraphicsPresets
{
    /// <summary>Scale the 3D world from the physical display instead of the 720p reference.</summary>
    internal const string ScreenScaleKey = "android_scale_from_screen";

    /// <summary>Register the phone controls. Desktop already accepts a manual region budget as an unlisted engine key.</summary>
    /// <param name="android">Whether to expose the Android cache default on this host.</param>
    internal static IEnumerable<RuntimeCVarDefinition> Settings(bool? android = null)
    {
        if (OperatingSystem.IsIOS()) yield break;
        yield return new(ScreenScaleKey, RuntimeCVarsGodot.DisplayCategory, RuntimeCVarType.Bool, "false",
            "Use the phone's screen resolution as the base for 3D resolution scaling.",
            Capabilities: SettingMetadata.MobilePhone);

        if (android ?? Refii.Core.Engine_Platform.IsAndroid)
        {
            yield return new("region_cache_budget_mb", RuntimeCVarsGodot.DisplayCategory, RuntimeCVarType.Int, "0",
                "Texture memory kept between regions in MiB. Zero releases the previous region's cached textures.",
                Capabilities: SettingMetadata.MobilePhone, ApplyTiming: SettingApplyTiming.NextLevelLoad);
        }
    }

    private static readonly Dictionary<string, string> UltraLow = new();
    private static readonly Dictionary<string, string> Low = new();
    private static readonly Dictionary<string, string> Balanced = new();
    private static readonly Dictionary<string, string> High = new();
    private static readonly Dictionary<string, string> Ultra = new();

    static AndroidGraphicsPresets()
    {
        // Each row assigns Ultra Low, Low, Balanced, High and Ultra in menu order.
        Set("render_scale_percent", "40", "45", "50", "67", "75");
        Set(ScreenScaleKey, "false", "false", "false", "true", "true");
        // Changing the canvas also changes the size used to compute the world's render scale.
        All(Refii.Game.GameCanvasResolution.Key, "false");
        All("hdr_2d", "false");
        Set(Refii.Models.Engine_ShaderVariant.Key, "ultra_low", "lite", "lite", "lite", "lite");
        Set("water_quality", "low", "low", "low", "balanced", "high");
        Set("fur_quality", "low", "low", "low", "balanced", "high");
        Set("glass_quality", "low", "low", "low", "balanced", "high");
        Set("anisotropic_filtering", "2", "2", "4", "8", "16");

        All("entity_draw_distance_scale", "1");
        Set("corpse_lifetime_seconds", "10", "15", "25", "45", "120");
        All("tree_shadow_reach", "stated");
        Set("mesh_lod_pixels", "4", "3", "2", "1", "0.75");
        Set("tree_lod_bias", "0.5", "0.5", "0.75", "1", "1");
        Set("terrain_lod_bias", "0.5", "0.75", "1", "1", "1");
        Set(Refii.Level.Engine_TreeSwayFar.Key, "150", "150", "150", "0", "0");
        Set("prop_cull_distance_scale", "0.5", "0.6", "0.8", "1", "1");
        Set(Refii.Level.Engine_LevelProps.FoliageDensityKey, "0.75", "0.75", "0.75", "1", "1");
        Set(Refii.Level.Engine_LevelProps.FoliageCellKey, "16", "16", "0", "0", "0");
        Set("terrain_normal_maps", "false", "false", "false", "true", "true");

        Set("sun_shadows", "false", "false", "false", "false", "true");
        Set("sun_shadow_distance", "0", "0", "50", "100", "100");
        Set("sun_shadow_reach_scale", "0.5", "0.5", "0.5", "0.75", "0.75");
        Set("sun_shadow_map", "1024", "1024", "1024", "2048", "2048");
        Set("sun_shadow_filter", "0", "0", "1", "2", "2");
        Set(Refii.Models.Engine_ShaderSpecialisation.ShadowlessKey, "true", "true", "false", "false", "false");
        Set("placed_light_limit", "4", "8", "24", "32", "32");
        All("placed_light_shadows", "false");
        Set("placed_light_range", "45.0", "45.0", "45.0", "65.0", "65.0");
        All("placed_shadow_limit", "2");
        All("placed_shadow_range", "30.0");

        All("tree_card_lod", "true");
        All(Refii.Models.Engine_TreeCardLods.ClusterKey, "true");
        All(Refii.Models.Engine_TreeCardLods.TrunkKey, "true");
        Set(Refii.Level.Engine_TreeReach.TreeHandoverKey, "0.5", "0.75", "1", "1", "1");
        All(Refii.Level.Engine_TreeCards.Key, "true");
        Set(Refii.Level.Engine_TreeCards.StartKey, "1", "1", "1", "1.5", "1.5");

        Set(Refii.Models.Engine_ShaderVariant.WorldVertexKey, "true", "false", "false", "false", "false");
        Set(Refii.Models.Engine_ShaderVariant.NormalMapsKey, "off", "fast", "full", "full", "full");
        Set(Refii.Models.Engine_FlatLeaves.Key, "true", "true", "false", "false", "false");
        Set(Refii.Models.Engine_VertexLitProps.Key, "true", "true", "false", "false", "false");
        Set(Refii.Models.Engine_VertexLitProps.NoSpecularKey, "true", "false", "false", "false", "false");
        Set(Refii.Models.Engine_FlatCutouts.Key, "true", "true", "false", "false", "false");
        Set(Refii.Models.Engine_MobileCutoutPrepass.Key, "false", "true", "false", "false", "false");
        All(Refii.Lighting.Engine_LeanModern.Key, "true");
        Set(Refii.Fx.Engine_FxDepthReads.HardAllKey, "true", "false", "false", "false", "false");
        Set(Refii.Models.Engine_ShaderSpecialisation.TerrainMaxLayersKey, "2", "3", "0", "0", "0");
        Set(Refii.Models.Engine_ShaderSpecialisation.TerrainMinWeightKey, "0.12", "0.06", "0", "0", "0");
        Set(Refii.Models.Engine_ShaderSpecialisation.TerrainCliffSharpnessKey, "0.25", "0", "0", "0", "0");
        Set(Refii.Models.Engine_ShaderSpecialisation.TerrainTrilinearKey, "true", "false", "false", "false", "false");
        Set(Refii.Models.Engine_ShaderSpecialisation.TerrainVertexFogKey, "true", "true", "false", "false", "false");
        const string fog = Refii.Level.Engine_AtmosphereExtinctionLut.FogDefault;
        Set(Refii.Level.Engine_AtmosphereExtinctionLut.FogKey, "table", fog, fog, fog, fog);
        All(Refii.Models.Engine_GroundShading.Key, Refii.Models.Engine_GroundShading.Default);
        Set(Refii.Models.Engine_LeanVaryings.PropFragmentWorldKey, "true", "false", "false", "false", "false");
        Set(Refii.Models.Engine_LeanVaryings.PackLightmapUvKey, "true", "false", "false", "false", "false");
        Set(Refii.Models.Engine_ShaderVariant.FoldModernModelKey, "true", "false", "false", "false", "false");

        Set(Refii.Entities.Engine_CharacterLevers.LodBiasKey, "0.5", "0.75", "1", "1", "1");
        Set(Refii.Entities.Engine_CharacterLevers.FarShadingKey, "12", "18", "0", "0", "0");
        Set(Refii.Entities.Engine_CharacterLevers.FarSinglePassKey, "15", "20", "25", "40", "0");
    }

    private static void All(string key, string value) => Set(key, value, value, value, value, value);

    private static void Set(string key, string ultraLow, string low, string balanced, string high, string ultra)
    {
        UltraLow.Add(key, ultraLow);
        Low.Add(key, low);
        Balanced.Add(key, balanced);
        High.Add(key, high);
        Ultra.Add(key, ultra);
    }

    /// <summary>Check the OS as well as the renderer. Desktop can also run the Mobile renderer.</summary>
    /// <param name="capabilities">Capabilities of the settings screen.</param>
    internal static bool Supports(SettingCapabilities capabilities) =>
        (capabilities & SettingMetadata.MobilePhone) == SettingMetadata.MobilePhone && !System.OperatingSystem.IsIOS();

    /// <summary>Resolve the phone's scaling reference independently of imported desktop window settings.</summary>
    /// <param name="values">Current game settings.</param>
    /// <param name="configured">Existing window resolution for other platforms and older configurations.</param>
    internal static string ReferenceResolution(IReadOnlyDictionary<string, string> values, string configured)
    {
        if (!values.ContainsKey(ScreenScaleKey) || !Supports(SettingMetadata.ActiveCapabilities)) return configured;
        return Refii.Core.Engine_RefiiConfig.Bool(values, ScreenScaleKey, false) ? "native" : "1280x720";
    }

    /// <summary>Update stock revision 33 profiles once. Leave edits to newly managed settings alone.</summary>
    /// <param name="values">Settings read from disk.</param>
    /// <param name="capabilities">Target platform and renderer.</param>
    internal static bool UpgradeSharedPreset(IDictionary<string, string> values, SettingCapabilities capabilities)
    {
        if (!Supports(capabilities)) return false;
        string name = GraphicsPresets.Canonical(values[GraphicsPresets.Key]);
        if (Values(name) is not { } target) return false;

        var previous = capabilities & ~SettingCapabilities.AndroidOs;
        var saved = values as IReadOnlyDictionary<string, string> ?? new Dictionary<string, string>(values);
        if (GraphicsPresets.Current(saved, previous) != name) return false;

        var old = GraphicsPresets.Values(name, previous)!;
        foreach (string key in target.Keys)
        {
            if (!old.ContainsKey(key) && values.TryGetValue(key, out string? value) &&
                !GraphicsPresets.SameValue(value, RuntimeCVarSet.DefaultOf(key))) return false;
        }

        AndroidPhoneLauncher.UpgradeLightingDefaults(values, capabilities);
        return GraphicsPresets.Apply(name, values, capabilities);
    }

    /// <summary>Return the Android values or null for an unknown or custom selection.</summary>
    /// <param name="preset">Canonical preset name.</param>
    internal static IReadOnlyDictionary<string, string>? Values(string preset) => preset switch
    {
        GraphicsPresets.UltraLow => UltraLow,
        GraphicsPresets.Low => Low,
        GraphicsPresets.Balanced => Balanced,
        GraphicsPresets.High => High,
        GraphicsPresets.Ultra => Ultra,
        _ => null,
    };

    /// <summary>Describe the visible differences in the phone launcher.</summary>
    /// <param name="preset">Canonical preset name.</param>
    internal static string? Summary(string preset) => preset switch
    {
        GraphicsPresets.UltraLow => "40% of 720p, simple surfaces and leaves, 4 lamps and no moving sun shadows.",
        GraphicsPresets.Low => "45% of 720p, surface detail, 8 lamps and no moving sun shadows.",
        GraphicsPresets.Balanced => "50% of 720p, 24 lamps and up to 50 m of sun shadows.",
        GraphicsPresets.High => "67% of screen resolution, full foliage, detailed terrain, 32 lamps and up to 100 m of sun shadows.",
        GraphicsPresets.Ultra => "75% of screen resolution, finer meshes, high-quality water, fur and glass, 16× filtering and 100 m of sun shadows.",
        _ => null,
    };
}
