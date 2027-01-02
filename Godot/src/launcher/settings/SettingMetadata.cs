using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace Refii.Launcher.Core;

/// <summary>Top-level sub-tabs in the launcher settings panel.</summary>
public enum SettingsTab
{
    /// <summary>Window mode, resolution, frame rate, upscaling, and anti-aliasing.</summary>
    Display,

    /// <summary>Lighting, shadows, global illumination, textures, weather, and world draw detail.</summary>
    Graphics,

    /// <summary>Gameplay features, cutscene skipping, Discord Rich Presence, and co-op/online play.</summary>
    Gameplay,

    /// <summary>Mouse look, camera inversion, controller vibration, button glyphs, and pad remapping.</summary>
    Controls,

    /// <summary>Interactive click-to-bind keyboard &amp; mouse actions plus mod input bindings.</summary>
    Keybindings,

    /// <summary>Developer overlays, GPU/Tracy/RenderDoc profilers, engine streaming, and VFS diagnostics.</summary>
    Developer,
}

/// <summary>Progressive disclosure tier for a setting inside its tab.</summary>
public enum SettingTier
{
    /// <summary>Shown immediately in the tab's main sections.</summary>
    Essential,

    /// <summary>Tucked inside the tab's collapsible <c>Advanced</c> accordion (and always findable via Search).</summary>
    Advanced,

    /// <summary>Shown only in the <see cref="SettingsTab.Developer"/> tab when Developer settings are enabled.</summary>
    Developer,
}

/// <summary>Bounded slider/spin range and unit suffix for numeric settings.</summary>
public readonly record struct NumericRange(
    double Min,
    double Max,
    double Step,
    string Suffix = "",
    string? ZeroLabel = null,
    bool AllowGreater = false);

/// <summary>Classification and presentation metadata for a runtime CVar in the launcher settings panel.</summary>
public sealed record SettingPresentation(
    SettingsTab Tab,
    string Section,
    SettingTier Tier,
    string Label,
    string? Summary = null,
    NumericRange? Range = null,
    int Order = 1000,
    bool HandledByHeroOrComposite = false,
    bool HandledByLightingModal = false,
    string? ContextualParentKey = null);

/// <summary>
/// Unified capability-driven classification, friendly naming, slider ranges, contextual rules,
/// and apply-timing / restart notes for every runtime CVar.
/// </summary>
public static class SettingMetadata
{
    /// <summary>Calm note shown beneath a setting whose change waits for the next launch.</summary>
    public const string RestartSettingNote = "Applies the next time you start the game.";

    /// <summary>Calm note shown when applying a preset changes a next-launch setting.</summary>
    public const string RestartPresetNote = "Some of this applies the next time you start the game.";

    /// <summary>Advanced section grouping shader, mobile, and performance tuning switches.</summary>
    public const string PerformanceTuningSection = "Performance & Shader Tuning";

    /// <summary>Desktop Forward+ capability set.</summary>
    public const SettingCapabilities DesktopForwardPlus =
        SettingCapabilities.DesktopWindow | SettingCapabilities.ForwardPlus;

    /// <summary>Touch-first mobile phone OS + Mobile renderer capability set.</summary>
    public const SettingCapabilities MobilePhone =
        SettingCapabilities.MobileRenderer | SettingCapabilities.Touch | SettingCapabilities.AndroidOs;

    /// <summary>Optional test/tooling override for active <see cref="SettingCapabilities"/>.</summary>
    public static SettingCapabilities? CapabilitiesOverride { get; set; }

    /// <summary>Active capabilities resolved for the current host, renderer, and layout mode.</summary>
    public static SettingCapabilities ActiveCapabilities
    {
        get
        {
            if (CapabilitiesOverride is { } explicitCaps)
            {
                return explicitCaps;
            }

            if (Refii.Core.Engine_Platform.IsMobileOs)
            {
                return MobilePhone;
            }

            return SettingCapabilities.DesktopWindow
                | (Refii.Core.Engine_Platform.IsMobileRenderer
                    ? SettingCapabilities.MobileRenderer
                    : SettingCapabilities.ForwardPlus);
        }
    }

    /// <summary>True when touch controls and handheld progressive disclosure are active.</summary>
    public static bool IsTouchLayout => (ActiveCapabilities & SettingCapabilities.Touch) != 0;

    /// <summary>True when running under Mobile renderer capabilities.</summary>
    public static bool IsMobileRenderer => (ActiveCapabilities & SettingCapabilities.MobileRenderer) != 0;

    /// <summary>Whether the Look selector is shown on the hero preset card.</summary>
    public static bool ShowsLook => !IsTouchLayout;

    /// <summary>Display label for each <see cref="SettingsTab"/>.</summary>
    public static string TabTitle(SettingsTab tab) => tab switch
    {
        SettingsTab.Display => "Display",
        SettingsTab.Graphics => "Graphics",
        SettingsTab.Gameplay => "Gameplay",
        SettingsTab.Controls => "Controls",
        SettingsTab.Keybindings => "Keys",
        SettingsTab.Developer => "Debug",
        _ => tab.ToString(),
    };

    /// <summary>Full descriptive title for each <see cref="SettingsTab"/> (used in headers and search).</summary>
    public static string TabFullName(SettingsTab tab) => tab switch
    {
        SettingsTab.Display => "Display",
        SettingsTab.Graphics => "Graphics",
        SettingsTab.Gameplay => "Gameplay",
        SettingsTab.Controls => "Controls",
        SettingsTab.Keybindings => "Keybindings",
        SettingsTab.Developer => "Debug & Profiling",
        _ => tab.ToString(),
    };

    /// <summary>Whether the current layout hides <paramref name="tab"/> from the launcher tab bar.</summary>
    public static bool HidesTab(SettingsTab tab) =>
        IsTouchLayout && tab is SettingsTab.Keybindings or SettingsTab.Developer;

    /// <summary>Returns the friendly UI label for <paramref name="definition"/> in the active layout.</summary>
    public static string Label(RuntimeCVarDefinition definition) =>
        Classify(definition).Label;

    /// <summary>Returns the friendly UI label for <paramref name="key"/> when explicitly named, else null.</summary>
    public static string? Label(string key) =>
        PlainLanguageMetadata.TryGetValue(key, out var plain) ? plain.Label
        : Explicit.TryGetValue(key, out SettingPresentation? known) ? known.Label
        : null;

    /// <summary>Returns the plain-language explanation for <paramref name="key"/> when curated, else null.</summary>
    public static string? About(string key) =>
        key == "render_scale_percent" && Refii.AndroidRuntime.AndroidGraphicsPresets.Supports(ActiveCapabilities) ? Refii.AndroidRuntime.AndroidGraphicsOptions.ResolutionHelp :
        PlainLanguageMetadata.TryGetValue(key, out var plain) ? plain.About
        : Explicit.TryGetValue(key, out SettingPresentation? known) ? known.Summary
        : null;

    /// <summary>Whether <paramref name="key"/> has an explicit plain-language or explicit layout entry.</summary>
    public static bool HasExplicit(string key) =>
        PlainLanguageMetadata.ContainsKey(key) || Explicit.ContainsKey(key);

    /// <summary>Whether <paramref name="name"/> is surfaced in the essential tier on touch layouts.</summary>
    public static bool IsTouchEssential(string name) => TouchEssentialKeys.Contains(name);

    /// <summary>Contextual line shown beneath a setting row whose choices carry storage/time trade-offs.</summary>
    public static string? ValueNote(string key, string value)
    {
        if (!IsMobileRenderer)
        {
            return null;
        }

        return key == Refii.Lighting.Engine_BakePolicy.Key
            ? Refii.Lighting.Engine_BakePolicy.Note(Refii.Lighting.Engine_BakePolicy.Parse(value))
            : null;
    }

    /// <summary>Baseline reset value for <paramref name="name"/> under active preset rules, or null to use CVar default.</summary>
    public static string? Baseline(string name)
    {
        if (IsTouchLayout && name == "max_fps")
        {
            return GraphicsPresets.TouchFrameCap;
        }

        return GraphicsPresets.Values(GraphicsPresets.InitialPreset)?.TryGetValue(name, out string? presetVal) == true
            ? presetVal
            : Refii.AndroidRuntime.AndroidPhoneLauncher.InstallDefault(name);
    }

    /// <summary>Bulk tab-reset overrides for the given preset (or active capability profile's default preset).</summary>
    public static IReadOnlyDictionary<string, string>? TabDefaults(string? activePreset = null)
    {
        IReadOnlyDictionary<string, string>? baseline = null;
        if (!string.IsNullOrEmpty(activePreset) && activePreset != GraphicsPresets.Custom)
        {
            baseline = GraphicsPresets.Values(activePreset);
        }

        baseline ??= GraphicsPresets.Values(GraphicsPresets.InitialPreset);
        if (baseline is null)
        {
            return null;
        }

        var defaults = new Dictionary<string, string>(baseline, StringComparer.Ordinal);
        Refii.AndroidRuntime.AndroidPhoneLauncher.ApplyInstallDefaults(defaults);
        if (IsTouchLayout)
        {
            defaults["max_fps"] = GraphicsPresets.TouchFrameCap;
        }

        return defaults;
    }

    /// <summary>Short line summarizing what <paramref name="preset"/> sets on the active capability profile.</summary>
    public static string PresetSummary(string preset) => GraphicsPresets.Summary(preset);

    /// <summary>Returns the apply timing for <paramref name="key"/> from <see cref="RuntimeCVarSet.All"/> or <paramref name="definitions"/>.</summary>
    public static SettingApplyTiming ApplyTimingOf(string key, IEnumerable<RuntimeCVarDefinition>? definitions = null) =>
        definitions is null
            ? (RuntimeCVarSet.TryGet(key, out RuntimeCVarDefinition? cached) ? cached!.ApplyTiming : SettingApplyTiming.Live)
            : (definitions.FirstOrDefault(d => d.Name == key)?.ApplyTiming ?? SettingApplyTiming.Live);

    /// <summary>Whether changing <paramref name="key"/> waits until the next launch.</summary>
    public static bool NeedsRestart(string key) => ApplyTimingOf(key) == SettingApplyTiming.NextLaunch;

    /// <summary>Whether changing <paramref name="key"/> waits until the next launch in <paramref name="definitions"/>.</summary>
    public static bool NeedsRestart(string key, IEnumerable<RuntimeCVarDefinition> definitions) =>
        ApplyTimingOf(key, definitions) == SettingApplyTiming.NextLaunch;

    /// <summary>
    /// Whether writing <paramref name="writes"/> over <paramref name="current"/> changes any next-launch setting.
    /// Absent entries in <paramref name="current"/> are treated as their default value.
    /// </summary>
    public static bool ChangesNeedRestart(
        IReadOnlyDictionary<string, string> current,
        IEnumerable<(string Key, string Value)> writes)
    {
        foreach ((string key, string value) in writes)
        {
            if (!RuntimeConfig.SameValue(ValueOf(current, key), value) && NeedsRestart(key))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>Whether applying <paramref name="preset"/> over <paramref name="current"/> changes any next-launch setting.</summary>
    public static bool PresetNeedsRestart(IReadOnlyDictionary<string, string> current, string preset)
    {
        var copy = new Dictionary<string, string>(current, StringComparer.Ordinal);
        return GraphicsPresets.Writes(preset, copy) is { } writes &&
            ChangesNeedRestart(current, writes.Select(write => (write.Key, write.Value)));
    }

    private static string ValueOf(IReadOnlyDictionary<string, string> current, string key) =>
        current.TryGetValue(key, out string? value) ? value : RuntimeCVarSet.DefaultOf(key);

    /// <summary>Returns the complete <see cref="SettingPresentation"/> for <paramref name="definition"/>.</summary>
    public static SettingPresentation Classify(RuntimeCVarDefinition definition)
    {
        SettingPresentation presentation = ClassifyShared(definition);
        if (!IsTouchLayout)
        {
            return presentation;
        }

        string name = definition.Name;
        if (name == "region_cache_budget_mb") presentation = presentation with { Range = new NumericRange(0, 512, 16, " MiB", AllowGreater: true) };
        if (PlainLanguageMetadata.TryGetValue(name, out var plain))
        {
            presentation = presentation with
            {
                Label = plain.Label,
                Summary = plain.About is null ? presentation.Summary : null,
            };
        }

        if (TouchPlaces.TryGetValue(name, out var place))
        {
            presentation = presentation with
            {
                Tab = place.Tab,
                Section = place.Section,
                Order = place.Order,
                HandledByLightingModal = false,
            };
        }
        else if (TouchTuningSectionKeys.Contains(name) && presentation.Tab != SettingsTab.Developer)
        {
            presentation = presentation with
            {
                Section = PerformanceTuningSection,
                HandledByLightingModal = false,
            };
        }

        if (presentation.Tab is not (SettingsTab.Developer or SettingsTab.Keybindings) && !presentation.HandledByHeroOrComposite)
        {
            presentation = presentation with
            {
                Tier = TouchEssentialKeys.Contains(name) ? SettingTier.Essential : SettingTier.Advanced,
            };
        }

        return presentation;
    }

    private static SettingPresentation ClassifyShared(RuntimeCVarDefinition definition)
    {
        if (Explicit.TryGetValue(definition.Name, out SettingPresentation? known))
        {
            return known;
        }

        // Keybindings: key_<action> and mod key_<mod>.<action>
        if (definition.Name.StartsWith("key_", StringComparison.Ordinal))
        {
            if (definition.Category.StartsWith(RuntimeCVarsGodot.ControlsCategory + ": ", StringComparison.Ordinal))
            {
                string modTitle = definition.Category[(RuntimeCVarsGodot.ControlsCategory.Length + 2)..];
                return new SettingPresentation(
                    SettingsTab.Keybindings,
                    "Mod: " + modTitle,
                    SettingTier.Essential,
                    FormatModActionLabel(definition),
                    Order: 500);
            }

            (string section, string label, int order) = ClassifyKeyAction(definition.Name[4..]);
            return new SettingPresentation(
                SettingsTab.Keybindings,
                section,
                SettingTier.Essential,
                label,
                Order: order);
        }

        // Controller button remapping: padmap_* (P1), padmap2_* (P2), and mod pad_<mod>.<action>
        if (definition.Name.StartsWith(Refii.Core.Engine_PadRemap.PlayerTwoPrefix, StringComparison.Ordinal))
        {
            return new SettingPresentation(
                SettingsTab.Controls,
                "Player 2 Controller Remap",
                SettingTier.Advanced,
                "P2 " + definition.Name[Refii.Core.Engine_PadRemap.PlayerTwoPrefix.Length..].ToUpperInvariant(),
                Order: 500);
        }

        if (definition.Name.StartsWith(Refii.Core.Engine_PadRemap.PlayerOnePrefix, StringComparison.Ordinal))
        {
            return new SettingPresentation(
                SettingsTab.Controls,
                "Player 1 Controller Remap",
                SettingTier.Advanced,
                "P1 " + definition.Name[Refii.Core.Engine_PadRemap.PlayerOnePrefix.Length..].ToUpperInvariant(),
                Order: 400);
        }

        if (definition.Name.StartsWith("pad_", StringComparison.Ordinal) &&
            definition.Category.StartsWith(RuntimeCVarsGodot.ControlsCategory + ": ", StringComparison.Ordinal))
        {
            string modTitle = definition.Category[(RuntimeCVarsGodot.ControlsCategory.Length + 2)..];
            return new SettingPresentation(
                SettingsTab.Controls,
                modTitle + " (Controller)",
                SettingTier.Advanced,
                FormatModActionLabel(definition),
                Order: 600);
        }

        // Remaining Lighting category dials live inside LightingSettingsDialog and remain searchable under Graphics.
        if (definition.Category == RuntimeCVarsGodot.LightingCategory)
        {
            return new SettingPresentation(
                SettingsTab.Graphics,
                "Lighting & Shadows (Fine-Tuning)",
                SettingTier.Advanced,
                RuntimeSettingsModel.FormatDisplayName(definition),
                Order: 850,
                HandledByLightingModal: true);
        }

        // Remaining RexNet multiplayer knobs
        if (definition.Category is "RexNet" or RuntimeCVarsGodot.MultiplayerCategory)
        {
            return new SettingPresentation(
                SettingsTab.Gameplay,
                "Online Network Tuning",
                SettingTier.Advanced,
                RuntimeSettingsModel.FormatDisplayName(definition),
                Order: 700);
        }

        // Developer & native runtime diagnostics
        if (definition.Category == RuntimeCVarsGodot.DeveloperCategory ||
            !GodotDefinedKeys.Contains(definition.Name))
        {
            return new SettingPresentation(
                SettingsTab.Developer,
                definition.Category == RuntimeCVarsGodot.DeveloperCategory
                    ? "Additional Diagnostics"
                    : "Native Runtime & VFS (" + definition.Category + ")",
                SettingTier.Advanced,
                RuntimeSettingsModel.FormatDisplayName(definition),
                Order: 900);
        }

        // Fallback for any newly added Godot CVar so nothing ever disappears silently.
        return definition.Category switch
        {
            RuntimeCVarsGodot.DisplayCategory => new SettingPresentation(
                SettingsTab.Display,
                "Advanced Display",
                SettingTier.Advanced,
                RuntimeSettingsModel.FormatDisplayName(definition)),
            RuntimeCVarsGodot.Category or RuntimeCVarsGodot.VideoCategory => new SettingPresentation(
                SettingsTab.Graphics,
                "Advanced Graphics",
                SettingTier.Advanced,
                RuntimeSettingsModel.FormatDisplayName(definition)),
            RuntimeCVarsGodot.ControlsCategory => new SettingPresentation(
                SettingsTab.Controls,
                "Additional Controls",
                SettingTier.Advanced,
                RuntimeSettingsModel.FormatDisplayName(definition)),
            _ => new SettingPresentation(
                SettingsTab.Gameplay,
                "Additional Options",
                SettingTier.Advanced,
                RuntimeSettingsModel.FormatDisplayName(definition)),
        };
    }

    /// <summary>
    /// Whether a contextual setting should be shown right now given <paramref name="values"/>.
    /// In search results, contextual children are always shown.
    /// </summary>
    public static bool IsContextuallyVisible(
        RuntimeCVarDefinition definition,
        IReadOnlyDictionary<string, string> values)
    {
        SettingPresentation meta = Classify(definition);
        if (meta.ContextualParentKey is null)
        {
            return true;
        }

        if (meta.ContextualParentKey == "display_aspect")
        {
            string aspect = values.TryGetValue("display_aspect", out string? a)
                ? a.Trim().Trim('"')
                : "16:9";
            return aspect is "21:9" or "32:9";
        }

        if (meta.ContextualParentKey == "render_scaler")
        {
            string scaler = values.TryGetValue("render_scaler", out string? s) ? s.Trim().Trim('"') : "bilinear";
            return scaler is "fsr" or "fsr2";
        }

        if (meta.ContextualParentKey == "dynamic_sky_and_weather")
        {
            string enabled = values.TryGetValue("dynamic_sky_and_weather", out string? d) ? d : "false";
            return RuntimeConfig.NormalizeBoolValue(enabled) == "true";
        }

        if (meta.ContextualParentKey == "placed_light_shadows")
        {
            string enabled = values.TryGetValue("placed_light_shadows", out string? p) ? p : "true";
            return RuntimeConfig.NormalizeBoolValue(enabled) == "true";
        }

        return true;
    }

    private static string FormatModActionLabel(RuntimeCVarDefinition definition)
    {
        int colon = definition.Description.IndexOf(" on the ", StringComparison.Ordinal);
        if (colon > 0)
        {
            return definition.Description[..colon];
        }

        int dot = definition.Name.IndexOf('.');
        return dot >= 0 && dot + 1 < definition.Name.Length
            ? RuntimeSettingsModel.FormatDisplayName(definition with { Name = definition.Name[(dot + 1)..] })
            : RuntimeSettingsModel.FormatDisplayName(definition);
    }

    private static (string Section, string Label, int Order) ClassifyKeyAction(string actionName) =>
        actionName switch
        {
            "move_forward" => ("Movement", "Move Forward", 10),
            "move_back" => ("Movement", "Move Back", 20),
            "move_left" => ("Movement", "Strafe Left", 30),
            "move_right" => ("Movement", "Strafe Right", 40),
            "sprint" => ("Movement", "Sprint (Hold)", 50),
            "walk" => ("Movement", "Walk (Hold)", 60),

            "attack" => ("Combat & Modes", "Primary Attack / Charge", 110),
            "melee_mode" => ("Combat & Modes", "Switch to Melee Mode", 120),
            "magic_mode" => ("Combat & Modes", "Switch to Magic Mode", 130),
            "ranged_mode" => ("Combat & Modes", "Switch to Ranged Mode", 140),
            "melee" => ("Combat & Modes", "Direct Melee Attack", 150),
            "ranged" => ("Combat & Modes", "Direct Ranged Attack", 160),
            "magic" => ("Combat & Modes", "Direct Magic Cast", 170),
            "target_lock" => ("Combat & Modes", "Lock Target (Hold)", 180),
            "spells_menu" => ("Combat & Modes", "Spell Selection (Hold)", 190),

            "interact" => ("Camera & Interaction", "Interact / Confirm", 210),
            "expression_wheel" => ("Camera & Interaction", "Expression Wheel (Hold)", 220),
            "first_person" => ("Camera & Interaction", "First-Person View (Hold)", 230),
            "camera_mode" => ("Camera & Interaction", "Toggle Camera Distance", 240),
            "photo_mode" => ("Camera & Interaction", "Photo Mode", 250),
            "go_to_partner" => ("Camera & Interaction", "Go to Partner (Co-op)", 255),

            "pause" => ("Menus & Item Slots", "Pause / Sanctuary Book", 310),
            "back" => ("Menus & Item Slots", "Menu Back", 320),
            "item_up" => ("Menus & Item Slots", "Item Slot Up (D-Pad Up)", 330),
            "item_down" => ("Menus & Item Slots", "Item Slot Down (D-Pad Down)", 340),
            "item_left" => ("Menus & Item Slots", "Item Slot Left (D-Pad Left)", 350),
            "item_right" => ("Menus & Item Slots", "Item Slot Right (D-Pad Right)", 360),
            "tab_prev" => ("Menus & Item Slots", "Previous Menu Tab", 370),
            "tab_next" => ("Menus & Item Slots", "Next Menu Tab", 380),

            _ => ("Other Actions", PrettifyWords(actionName), 400),
        };

    private static string PrettifyWords(string snake)
    {
        string[] parts = snake.Split('_', StringSplitOptions.RemoveEmptyEntries);
        for (int i = 0; i < parts.Length; i++)
        {
            parts[i] = char.ToUpperInvariant(parts[i][0]) + parts[i][1..];
        }

        return string.Join(' ', parts);
    }

    private static readonly HashSet<string> GodotDefinedKeys = BuildGodotDefinedKeys();

    private static HashSet<string> BuildGodotDefinedKeys()
    {
        var set = new HashSet<string>(StringComparer.Ordinal);
        foreach (RuntimeCVarDefinition def in RuntimeCVarsGodot.Definitions)
        {
            set.Add(def.Name);
        }

        return set;
    }

    private static readonly HashSet<string> TouchEssentialKeys = new(StringComparer.Ordinal)
    {
        GraphicsPresets.Key,
        "max_fps",
        Refii.Game.GameFpsCounter.Key,
        "render_scale_percent",
        Refii.Lighting.Engine_BakePolicy.Key,
        Refii.Game.GameStartup.SkipVideosKey,
        "camera_invert_x",
        "controller_vibration",
        Refii.Game.GameInput.VibrationStrengthKey,
        Refii.AndroidRuntime.AndroidQuickSettings.TouchOpacityKey,
        Refii.AndroidRuntime.AndroidQuickSettings.HideTouchControlsKey,
        "rexnet",
        "rexnet_display_name",
        Refii.Camera.Engine_CameraScreens.ModeKey,
        Refii.Game.GameSplitView.OrientationKey,
    };

    private static readonly Dictionary<string, (SettingsTab Tab, string Section, int Order)> TouchPlaces = new(StringComparer.Ordinal)
    {
        [Refii.Game.GameFpsCounter.Key] = (SettingsTab.Display, "Frame Rate & Sync", 61),
        [Refii.Lighting.Engine_BakePolicy.Key] = (SettingsTab.Graphics, "Lighting & Shadows", 51),
        [Refii.Game.GameStartup.SkipVideosKey] = (SettingsTab.Gameplay, "Features & Media", 21),
        [Refii.Game.GameInput.VibrationStrengthKey] = (SettingsTab.Controls, "Controller & Prompts", 111),
        [Refii.Game.GameSplitView.OrientationKey] = (SettingsTab.Gameplay, "Co-op & Online Multiplayer", 111),
    };

    /// <summary>Settings filed in <see cref="PerformanceTuningSection"/> when displayed in the touch layout.</summary>
    private static readonly HashSet<string> TouchTuningSectionKeys = new(StringComparer.Ordinal)
    {
        "sun_shadow_filter",
        "android_tex_upload_cache", "android_eac_normals", "android_render_thread", "region_cache_budget_mb",
        "shader_variant", Refii.Models.Engine_MdlIndexOrder.Key, "lite_shadowless", "lite_bake_variants",
        "lite_material_folds", "lite_material_folds_low_ram",
        Refii.Models.Engine_ShaderSpecialisation.VegetationFoldsKey, "lite_terrain_single_fetch",
        Refii.Models.Engine_ShaderSpecialisation.TerrainBitLoopKey,
        Refii.Models.Engine_ShaderSpecialisation.TerrainMaxLayersKey,
        Refii.Models.Engine_ShaderSpecialisation.TerrainMinWeightKey,
        Refii.Models.Engine_ShaderSpecialisation.TerrainCliffSharpnessKey,
        Refii.Models.Engine_ShaderSpecialisation.TerrainTrilinearKey,
        Refii.Models.Engine_ShaderSpecialisation.TerrainVertexFogKey,
        Refii.Models.Engine_ShaderVariant.SkipBlackLightsKey,
        Refii.Models.Engine_GroundShading.Key, Refii.Models.Engine_GroundShading.GatherKey,
        Refii.Models.Engine_ShaderVariant.FableNoBakedAoKey, Refii.Models.Engine_ShaderVariant.FoldFableModelKey,
        Refii.Models.Engine_ShaderVariant.NormalMapsKey, Refii.Models.Engine_ShaderVariant.HalfPrecisionLightingKey,
        Refii.Models.Engine_ShaderVariant.FoldModernModelKey,
        Refii.Level.Engine_AtmosphereExtinctionLut.FogKey, Refii.Models.Engine_FogTrims.Key,
        Refii.Lighting.Engine_FableAmbientOff.Key, Refii.Entities.Engine_ShadowTwinDither.Key,
        Refii.Level.Engine_WaterZenith.Key, Refii.Level.Engine_SkyGlobals.Key,
        Refii.Level.Engine_LevelProps.FoliageOwnCellsKey,
        Refii.Models.Engine_LeanVaryings.TrimKey, Refii.Models.Engine_LeanVaryings.PackKey,
        Refii.Models.Engine_LeanVaryings.FragmentWorldKey, Refii.Models.Engine_LeanVaryings.TerrainViewFrameKey,
        Refii.Models.Engine_LeanVaryings.MediumpKey, Refii.Models.Engine_LeanVaryings.PropFragmentWorldKey,
        Refii.Models.Engine_LeanVaryings.PackLightmapUvKey,
        Refii.Models.Engine_ShaderVariant.WorldVertexKey, Refii.Lighting.Engine_ModernAmbientFold.Key,
        Refii.Lighting.Engine_LightTable.OneRowKey,
        Refii.Renderer.Mobile.MobileNoSpotLights.Key, Refii.Models.Engine_TranslucentPass.Key,
        Refii.Models.Engine_MobileOpaqueOrder.DiscardKey, Refii.Models.Engine_MobileOpaqueOrder.FrontToBackKey,
        Refii.Models.Engine_MobileOpaqueOrder.TerrainKey,
        Refii.Renderer.Mobile.MobileEnginePatchSwitches.FrontToBackReachKey,
        Refii.Renderer.Mobile.MobileEnginePatchSwitches.SunShadowBeyondFadeKey,
        Refii.Renderer.Mobile.MobileEnginePatchSwitches.SunShadowFacingAwayKey,
        Refii.Renderer.Mobile.MobileEnginePatchSwitches.LampOutOfRangeKey,
        Refii.Renderer.Mobile.MobileEnginePatchSwitches.LampBufferSkipsUnlitKey,
        Refii.Renderer.Mobile.MobileEnginePatchSwitches.DepthNotStoredKey,
        Refii.Models.Engine_CharacterCull.Key, Refii.Models.Engine_FurShells.Key,
        Refii.Models.Engine_MdlAutoLod.SkinnedKey, Refii.Models.Engine_CharacterFarLods.Key,
        Refii.Entities.Engine_CharacterLevers.LodBiasKey, Refii.Entities.Engine_CharacterLevers.FarShadingKey,
        Refii.Entities.Engine_CharacterLevers.FarSinglePassKey,
        Refii.Entities.Engine_EntityPropLevers.LodBiasKey, Refii.Entities.Engine_EntityPropLevers.DistanceKey,
        Refii.Models.Engine_CharacterShading.LiteKey, Refii.Models.Engine_CharacterShading.NormalMapsKey,
        Refii.Models.Engine_CharacterShading.FragmentWorldKey, Refii.Models.Engine_CharacterShading.GroundAoKey,
        Refii.Models.Engine_FurShellLods.Key, Refii.Entities.Engine_BodyMerge.Key,
        Refii.Models.Engine_MdlTreeStreams.LeanKey,
        Refii.Models.Engine_TreeCardLods.ClusterKey, Refii.Models.Engine_TreeCardLods.TrunkKey,
        Refii.Level.Engine_TreeReach.TreeHandoverKey,
        Refii.Ui.Engine_HudRate.Key,
        Refii.Entities.Engine_MobileHighlight.Key, Refii.Entities.Engine_MobileHighlight.DepthTestKey,
        Refii.Fx.Engine_DisplacementGate.Key, Refii.Fx.Engine_DisplacementGate.LogKey, Refii.Fx.Engine_DisplacementRect.Key,
        Refii.Game.GameEntities.PoseFullRateRadiusKey,
        Refii.Level.Engine_TreeSwayFar.Key, "prop_far_shading_metres",
        Refii.Models.Engine_MdlAutoLod.FarKey, Refii.Level.Engine_LevelProps.PropCellKey,
        Refii.Fx.Engine_FxLightLimit.Key, Refii.Renderer.Mobile.MobileNearFog.Key,
        Refii.Lighting.Engine_LeanModern.Key, Refii.Lighting.Engine_LeanModern.LampReachKey, Refii.Lighting.Engine_LeanModern.LampFadeKey,
        Refii.Lighting.Engine_InteriorSun.Key, Refii.Models.Engine_PipelineWarmup.ConfigKey,
        Refii.Models.Engine_MeshCompression.Key,
        "android_guest_prime_core", "android_dotnet_gc", Refii.AndroidRuntime.AndroidPoolSpin.Key,
        "android_host_off_prime", Refii.AndroidRuntime.AndroidGuestPlacement.FollowCeilingKey,
        Refii.Core.Engine_GuestIdleWaits.YieldBackoffKey, Refii.AndroidRuntime.AndroidLoadPlacement.Key,
        "foliage_density", Refii.Level.Engine_LevelProps.FoliageThinFixKey,
        "android_guest_real_clock",
        Refii.Core.Engine_GuestIdleWaits.ShortSleepsKey, Refii.Core.Engine_GuestIdleWaits.TickWaitKey,
        Refii.Core.Engine_GuestIdleWaits.RexNetIdleKey,
        Refii.Core.Engine_GuestIdleWaits.WaitCheckKey,
        Refii.Physics.Engine_ClothLand.Key, Refii.Game.GameIdlePower.ScreenMinutesKey,
        "hdr_2d", Refii.Game.GameCanvasResolution.Key, Refii.AndroidRuntime.AndroidGraphicsPresets.ScreenScaleKey,
        "loh_compaction", Refii.Core.Engine_MemoryTier.Key,
        Refii.Core.Engine_MemoryTier.BigCoreThreadKey, Refii.Core.Engine_MemoryTier.NonBlockingKey, Refii.Core.Engine_MemoryTier.CeilingKey,
        Refii.Core.Engine_MemoryTier.LowRamModeKey,
        "fx_prefetch_prepare", "canvas_lean",
        Refii.Fx.Engine_FxDepthReads.HardAllKey,
        Refii.Models.Engine_FlatLeaves.Key,
        Refii.Level.Engine_TreeCards.Key, Refii.Level.Engine_TreeCards.StartKey,
        Refii.Level.Engine_TreeCards.PerFrameKey, Refii.Level.Engine_TreeCards.TurnKey,
        Refii.Models.Engine_FlatCutouts.Key, Refii.Models.Engine_FlatCutouts.SwayingKey,
        Refii.Models.Engine_MobileCutoutPrepass.Key,
        Refii.Models.Engine_VertexLitProps.NoSpecularKey, Refii.Models.Engine_VertexLitProps.Key,
        "stable_light_counts", "stable_light_counts_sentinel",
    };

    /// <summary>Player-friendly labels and plain descriptions used on touch layouts and in shared queries.</summary>
    private static readonly Dictionary<string, (string Label, string? About)> PlainLanguageMetadata = new(StringComparer.Ordinal)
    {
        [GraphicsPresets.Key] = ("Graphics preset",
            "The picture's settings as one choice across Ultra Low, Low, Balanced, High, and Ultra. Lower tiers "
            + "trade shadows, detail, and draw distance for higher frame rate; Ultra Low, Low, and Balanced render "
            + "distant trees as flat cards on desktop, while High and Ultra keep full 3D trees farther out. "
            + "Changing an individual setting afterwards reads as Custom."),
        ["max_fps"] = ("Frame limit",
            "The most frames a second the game draws; 0 is no limit. An even 30 keeps a device cooler and "
            + "steadier than an uneven higher rate."),
        ["unfocused_max_fps"] = ("Background frame limit",
            "Caps the frame rate while the window is unfocused. 0 leaves it uncapped in the background."),
        [Refii.Game.GameFpsCounter.Key] = ("FPS counter", "Shows the frame rate, small, in the top left corner of the screen."),
        ["render_scale_percent"] = ("Resolution",
            "How sharp the world is drawn, as a percentage of the screen's own resolution. Menus and text "
            + "stay sharp either way. The biggest single cost: lower is softer and faster."),
        [Refii.AndroidRuntime.AndroidGraphicsPresets.ScreenScaleKey] = ("Scale from screen",
            "Apply the resolution percentage to the screen instead of 720p. Sharper on large displays, but slower."),
        [Refii.Game.GameStartup.SkipVideosKey] = ("Skip intro videos",
            "Goes straight past the logo videos when the game starts."),
        [Refii.Launcher.LauncherApp.SkipLauncherKey] = ("Skip launcher on startup",
            "Skips the launcher window and opens directly into the game when an installation is ready."),
        [Refii.Lighting.Engine_BakePolicy.Key] = ("Baked lamp shadows",
            "Shadows from lamps and torches, worked out ahead of time and stored on the device so they cost little "
            + "while you play. Before playing: Play bakes every area first. It can take hours the first time and "
            + "needs about 2.5 GB of space; you can cancel and carry on later. While playing: each area bakes the "
            + "first time you enter it, with up to a minute of stutter, and the soft shadow where objects meet the "
            + "ground is left out. Off: no baking and no space used. Applies the next time you start the game."),
        ["camera_invert_x"] = ("Invert left/right", "Turns the camera the other way when you drag or push the stick sideways."),
        ["controller_vibration"] = ("Vibration", "Rumble on the handheld vibrator, or on a controller."),
        [Refii.Game.GameInput.VibrationStrengthKey] = ("Vibration strength", "How strong the rumble is, as a percentage of what the game asks for."),
        [Refii.AndroidRuntime.AndroidQuickSettings.TouchOpacityKey] = ("Touch controls opacity", "How transparent the on-screen touch controls are."),
        [Refii.AndroidRuntime.AndroidQuickSettings.HideTouchControlsKey] = ("Hide touch controls", "Hides the on-screen touch controls overlay."),
        ["rexnet"] = ("Online play (RexNet)", "Lets you play with friends over the internet and see them online."),
        ["rexnet_display_name"] = ("Online name", "The name your friends see. Up to 32 letters."),
        [Refii.Camera.Engine_CameraScreens.ModeKey] = ("Co-op screen", "Shared, split, or split when the players move apart."),
        [Refii.Game.GameSplitView.OrientationKey] = ("Split-screen layout", "Side by side or one above the other."),
        ["entity_draw_distance_scale"] = ("Character distance", "How far away people and creatures are still drawn, against the original game's distances."),
        ["corpse_lifetime_seconds"] = ("Corpse persistence time", "How long fallen physical enemy and creature corpses remain visible before fading out, in seconds. 0 restores the original quick despawn."),
        ["corpse_max_count"] = ("Max persistent corpses", "Maximum fallen corpses kept active in the region before the oldest distant corpse fades early. 0 picks an automatic limit."),
        ["tree_shadow_reach"] = ("Tree shadow distance", "How far away trees cast their shadows."),
        ["mesh_lod_pixels"] = ("Distant detail",
            "How soon models switch to their simpler versions as they get further away. Larger numbers switch sooner: plainer distance, faster."),
        ["prop_cull_distance_scale"] = ("Object distance",
            "How far away small objects (crates, barrels, furniture, fences) are still drawn, against the PC version's distances. 0 draws them all."),
        ["sun_shadows"] = ("Sun shadows everywhere", "Off: the sun casts moving shadows only where the area's lighting asks for them, as on the Xbox 360."),
        ["sun_shadow_distance"] = ("Shadow distance", "How far from you, in metres, the sun and moon cast moving shadows. 0 turns them off."),
        ["sun_shadow_reach_scale"] = ("Small object shadows", "How far small and medium objects cast the sun's shadow, as a share of their full distance."),
        ["sun_shadow_map"] = ("Shadow quality", "How finely the sun's shadows are drawn: 1024, 2048 or 4096."),
        ["sun_shadow_filter"] = ("Shadow softness", "How smooth the edges of the sun's shadows are: 0 is hard, 1 soft but grainy, 2 and 3 smoother."),
        ["placed_light_limit"] = ("Lamps", "How many of the nearest lamps, torches and fires light their surroundings at once. 0 lights all."),
        ["placed_light_range"] = ("Lamp distance", "How far away, in metres, a lamp or torch still lights its surroundings."),
        ["placed_light_shadows"] = ("Lamp shadows", "Lets lamps and torches near you cast moving shadows. Costs a lot."),
        ["placed_shadow_limit"] = ("Shadowing lamps", "How many of the nearest lamps and torches cast coupled live lights and moving shadows at once (0..4)."),
        ["placed_shadow_range"] = ("Lamp shadow distance", "How far away, in metres, a lamp's dynamic shadows are drawn."),
        ["baked_light_range"] = ("Baked lamp distance", "How far away, in metres, pre-baked static lamps remain visible."),
        ["baked_shadow_range"] = ("Baked shadow distance", "How far away, in metres, pre-baked static lamp shadows are sampled."),
        ["baked_lighting_quality"] = ("Baked indirect light", "How finely bounced lamp and sky light is pre-baked for offline speed and quality."),
        ["volumetric_fog_quality"] = ("Fog detail", "Resolution and step density for 3-tier volumetric light shafts."),
        ["volumetric_close_range"] = ("Close shaft range", "Metres from you for full-detail Close volumetric shafts with character shadows."),
        ["volumetric_mid_range"] = ("Mid shaft range", "Metres from you for Mid-range volumetric shafts."),
        ["volumetric_far_range"] = ("Far shaft range", "Metres from you for distant static volumetric shafts."),
        ["volumetric_shaft_limit"] = ("Close shaft cap", "Maximum simultaneous Close volumetric shafts (safety ceiling)."),
        ["volumetric_far_shaft_limit"] = ("Mid/Far shaft cap", "Maximum simultaneous Mid and Far volumetric shafts (safety ceiling)."),
        ["ssao_quality"] = ("Crevice shadow quality", "Resolution and sample density for GTAO screen-space ambient occlusion."),
        ["tree_far_reach"] = ("Tree distance", "How far away, in metres, trees are still drawn. 0 draws them as far as the area does."),
        ["tree_lod_bias"] = ("Distant tree detail", "When distant trees switch to their simpler versions: lower switches nearer."),
        ["terrain_lod_bias"] = ("Distant ground detail", "When the distant ground switches to its simpler versions: lower switches nearer."),
        ["terrain_normal_maps"] = ("Ground surface detail", "The small bumps drawn on paths, grass and rock. Off saves memory."),
        ["foliage_density"] = ("Plant density", "How much of the grass, ferns and nettles is drawn, thinned evenly. Applies at the next loading screen."),
        [Refii.Level.Engine_LevelProps.FoliageThinFixKey] = ("Keep hedges and trees whole", "Plant density thins only small plants: hedges, dead trees, large brambles and ivy stay. Applies at the next loading screen."),
        [Refii.Level.Engine_TreeSwayFar.Key] = ("Distant tree sway", "Trees farther than this many metres stand still in the wind, where their sway is about a pixel. 0 lets every tree sway."),
        ["tree_card_lod"] = ("Thinner far trees", "Distant trees drawn with fewer leaves. They look the same from that far."),
        ["bloom_scale"] = ("Bloom", "The soft glow around bright light."),
        [Refii.Core.Engine_MemoryTier.LowRamModeKey] = ("Low-memory mode",
            "Saves memory for devices that have little: slightly softer ground and models, and some menus built the first time they open. Auto turns it on under 7 GB. Applies the next time you start the game."),
        ["hdr_2d"] = ("High-precision colour", "A finer colour buffer. Off halves colour bandwidth and is faster."),
        [Refii.Game.GameCanvasResolution.Key] = ("Screen drawn at layout size",
            "The menus, HUD and the finished picture drawn at the game's layout size and stretched to the screen. Faster; text and on-screen controls look a little uneven."),
        ["shader_variant"] = ("Shader set", "Lite leaves out expensive shader paths for speed; Ultra Low simplifies leaf and prop lighting further. Applies at the next start."),
        ["lite_shadowless"] = ("Shadowless shaders", "While no shadows are drawn, shaders without shadow work. Applies at the next start."),
        ["lite_bake_variants"] = ("Baked-light shaders", "Shaders built for each kind of baked lighting. The same picture."),
        ["lite_material_folds"] = ("Prebuilt material shaders", "Each material's fixed choices built into its shader. The same picture, faster."),
        ["lite_terrain_single_fetch"] = ("Lighter ground shader", "A smaller shader for unpainted ground. The same picture."),
        [Refii.Models.Engine_ShaderVariant.SkipBlackLightsKey] = ("Skip unlit lights", "Shaders skip lights that add nothing. The same picture, faster."),
        [Refii.Models.Engine_GroundShading.Key] = ("Ground contact shading",
            "The soft shadow where objects meet the ground, under the modern lighting. Near the ground is the same picture, faster; Fast is softer along long walls; Fastest also softer on the ground at their foot; Off removes it. Applies at the next start."),
        [Refii.Models.Engine_GroundShading.GatherKey] = ("Grouped ground-shadow reads",
            "The ground-contact shadow read in fewer, grouped texture reads. The same picture. Applies at the next start."),
        [Refii.Models.Engine_ShaderSpecialisation.TerrainBitLoopKey] = ("Lighter ground layers",
            "The ground's shader looks only at the surfaces painted nearby. The same picture. Applies at the next start."),
        [Refii.Models.Engine_ShaderSpecialisation.TerrainMaxLayersKey] = ("Ground layers per spot",
            "At most this many ground surfaces blended at one spot, the strongest; 0 blends them all. Applies at the next start."),
        [Refii.Models.Engine_ShaderSpecialisation.TerrainMinWeightKey] = ("Skip faint ground layers",
            "Ground surfaces fainter than this at a spot are left out; 0 keeps them all. Applies at the next start."),
        [Refii.Models.Engine_ShaderSpecialisation.TerrainCliffSharpnessKey] = ("Simpler rock faces",
            "Rock faces drawn from one direction more often instead of blending two; 0 blends as the original. Applies at the next start."),
        [Refii.Models.Engine_ShaderSpecialisation.TerrainTrilinearKey] = ("Softer distant ground",
            "The ground's textures filtered more simply. Faster; the ground far away looks softer. Applies at the next start."),
        [Refii.Models.Engine_ShaderSpecialisation.TerrainVertexFogKey] = ("Lighter ground fog",
            "The distance fog on the ground worked out at fewer points. Faster; looks the same. Applies at the next start."),
        [Refii.Models.Engine_ShaderVariant.FableNoBakedAoKey] = ("Fable-model AO compiled out", "The fable lighting model's unused baked ambient-occlusion lookups are left out of the shaders. The same picture. Applies at the next start."),
        [Refii.Models.Engine_ShaderVariant.FoldFableModelKey] = ("Fixed lighting in shaders", "Lighting values that never change are built into the shaders. The same picture. Applies at the next start."),
        [Refii.Models.Engine_ShaderVariant.NormalMapsKey] = ("Surface bumps",
            "How the small bumps on walls, clothes and objects are drawn. Full as before; Direct the same picture, a little faster; "
            + "Fast nearly the same picture, faster; Off flat. Applies at the next start."),
        [Refii.Models.Engine_ShaderVariant.HalfPrecisionLightingKey] = ("Half-precision lighting",
            "Works out light and shade in less precise, faster arithmetic. Nearly the same picture; the darkest soft shading may show faint steps. Applies at the next start."),
        [Refii.Models.Engine_ShaderVariant.FoldModernModelKey] = ("Fixed modern lighting in shaders",
            "Under the modern lighting, values that never change are built into the shaders. The same picture; changes to the baked ambient occlusion settings then wait for the next start."),
        [Refii.Level.Engine_AtmosphereExtinctionLut.FogKey] = ("Lighter fog maths",
            "How the shaders work out the distance haze. Full/Lean evaluate the exact formula; "
            + "Table reads a lookup table nearly the same picture, faster under the modern lighting only, and Lean otherwise. Applies at the next start."),
        [Refii.Models.Engine_LeanVaryings.TrimKey] = ("Trim shader hand-offs",
            "Values no pixel uses are no longer passed along by every corner of every model. The same picture. Applies at the next start."),
        [Refii.Models.Engine_LeanVaryings.PackKey] = ("Pack shader hand-offs",
            "Under the modern lighting, a few small values share the corners' colour slot instead of taking their own. The same picture. Applies at the next start."),
        [Refii.Models.Engine_LeanVaryings.FragmentWorldKey] = ("Positions worked out per pixel",
            "Each pixel works out where it is in the world instead of the corners passing it along. The same picture; trades a little pixel work for less memory. Applies at the next start."),
        [Refii.Models.Engine_LeanVaryings.TerrainViewFrameKey] = ("Ground worked out per pixel",
            "The ground's pixels work out its shape themselves instead of its corners passing it along. Nearly the same picture. Applies at the next start."),
        [Refii.Models.Engine_LeanVaryings.MediumpKey] = ("Half-precision hand-offs",
            "Small values passed from the corners to the pixels kept at half precision. Nearly the same picture. Applies at the next start."),
        [Refii.Models.Engine_LeanVaryings.PropFragmentWorldKey] = ("Object positions worked out per pixel",
            "Objects' pixels work out where they are in the world instead of the corners passing it along; the ground keeps its own. The same picture. Applies at the next start."),
        [Refii.Models.Engine_LeanVaryings.PackLightmapUvKey] = ("Pack indoor light maps",
            "Under the modern lighting, solid objects pass their indoor light map's position in the corners' colour slot. Nearly the same picture. Applies at the next start."),
        [Refii.Models.Engine_ShaderVariant.WorldVertexKey] = ("Lighter vertex shaders", "Models' corners placed with less maths each. The same picture. Applies at the next start."),
        [Refii.Lighting.Engine_ModernAmbientFold.Key] = ("Built-in ambient light",
            "Under the modern lighting, the shaders work out the ambient light themselves instead of the engine. Nearly the same picture. Applies at the next start."),
        ["stable_light_counts"] = ("Steady lamp shaders", "Avoids pauses when walking past lamps. The same picture."),
        ["canvas_lean"] = ("Lighter on-screen controls", "The touch controls drawn more cheaply. The same picture."),
        ["sky_radiance_lean"] = ("Lighter sky reflections", "The sky's reflection kept small, where nothing shows it. The same picture."),
        [Refii.Level.Engine_SkyGlobals.Key] = ("Steady sky reflections", "The sky's hidden reflection is no longer redrawn many times a second. The same picture. Applies the next time you start the game."),
        [Refii.Models.Engine_FogTrims.Key] = ("Leaner fog", "The fog is worked out with a few steps fewer on every surface. The same picture. Applies the next time you start the game."),
        [Refii.Lighting.Engine_FableAmbientOff.Key] = ("No unused ambient", "Under the original lighting, surfaces skip an ambient light that is always off. Fable 2 only. The same picture. Applies the next time you start the game."),
        [Refii.Entities.Engine_ShadowTwinDither.Key] = ("Simpler prop shadows", "Shadows of scenery that is not fading are drawn a little more cheaply. The same picture. Applies the next time you start the game."),
        [Refii.Level.Engine_WaterZenith.Key] = ("Lighter water foam", "The sky colour in the water's foam is worked out once instead of at every pixel. The same picture. Applies the next time you start the game."),
        ["fx_no_depth_reads"] = ("Lighter effects", "Effects that need no soft edges drawn more cheaply."),
        [Refii.Fx.Engine_FxDepthReads.HardAllKey] = ("Hard-edged effects",
            "Smoke, steam and dust drawn without their soft edge where they meet walls and the ground. Faster; those edges show."),
        [Refii.Models.Engine_PipelineWarmup.ConfigKey] = ("Prepare shaders while loading", "Avoids pauses the first time things are seen, for a slightly longer loading screen."),
        ["android_guest_prime_core"] = ("Fastest core for the game", "Keeps the game's own work on the phone's fastest processor core."),
        ["android_dotnet_gc"] = ("Memory manager tuning", "Settings for the memory manager. Leave as the preset sets it."),
        ["loh_compaction"] = ("Tidy memory after loading", "Packs memory together after each loading screen, which frees some."),
        ["anim_collapse_constant_tracks"] = ("Lighter animations", "Animation data that never changes is stored once. The same motion."),
        ["fx_prefetch_prepare"] = ("Prepare effects in the background", "Effect images are readied ahead instead of when first seen."),
        ["region_cache_budget_mb"] = ("Texture memory between regions", "How many MiB of textures to keep for the next area at most. Less is kept when the graphics memory is full. Zero frees the cache on travel."),
        ["android_render_thread"] = ("Separate render thread", "Draws on a thread of its own. Takes effect at the next start."),
        [Refii.Models.Engine_MeshCompression.Key] = ("Compact scenery models", "Scenery models take less graphics memory, in a slightly coarser form. Takes effect at the next start."),
        ["lite_material_folds_low_ram"] = ("Prebuilt shaders (low memory)", "Which prebuilt material choices the low-memory mode keeps: all of them by default, as without it. The same picture."),
        [Refii.Models.Engine_ShaderSpecialisation.VegetationFoldsKey] = ("Prebuilt plant shaders", "Plants' fixed choices built into their shaders. The same picture."),
        [Refii.Models.Engine_TranslucentPass.Key] = ("Simpler hair", "Hair and lace drawn once, with hard edges, instead of twice. Faster."),
        [Refii.Models.Engine_MobileOpaqueOrder.DiscardKey] = ("Cut-out drawing order", "When leaves, grass and cut-out surfaces draw against solid ones. The same picture."),
        [Refii.Models.Engine_MobileOpaqueOrder.FrontToBackKey] = ("Nearest surfaces first", "Solid surfaces draw nearest first, so less of what is hidden gets drawn. The same picture."),
        [Refii.Renderer.Mobile.MobileEnginePatchSwitches.FrontToBackReachKey] = ("Nearest-first distance", "Only surfaces within this many metres draw nearest first; farther ones stay grouped. 0 sorts every distance. The same picture."),
        [Refii.Renderer.Mobile.MobileEnginePatchSwitches.SunShadowBeyondFadeKey] = ("Skip shadow past its reach", "Far surfaces skip looking up a sun shadow that has already faded out. The same picture."),
        [Refii.Renderer.Mobile.MobileEnginePatchSwitches.SunShadowFacingAwayKey] = ("Skip shadow on unlit sides", "Sides turned away from the sun skip looking up its shadow. The same picture."),
        [Refii.Renderer.Mobile.MobileEnginePatchSwitches.LampOutOfRangeKey] = ("Lamps stop at their range", "A lamp's lighting is not worked out where it cannot reach. The same picture."),
        [Refii.Renderer.Mobile.MobileEnginePatchSwitches.LampBufferSkipsUnlitKey] = ("Skip dark lamps", "Lamps at zero brightness are left out of the frame. The same picture."),
        [Refii.Renderer.Mobile.MobileEnginePatchSwitches.DepthNotStoredKey] = ("Lighter depth buffer", "The depth buffer is not saved after the 3D picture when nothing reads it. The same picture."),
        [Refii.Models.Engine_MobileOpaqueOrder.TerrainKey] = ("Ground drawing order", "When the ground draws against buildings and objects. The same picture."),
        [Refii.Models.Engine_CharacterCull.Key] = ("One-sided hair and lace", "People's cut-out and see-through surfaces drawn from the front only, as the original game draws them. Applies at the next start."),
        [Refii.Models.Engine_MdlAutoLod.SkinnedKey] = ("Simpler people's clothes", "Generated simpler versions for the hero's clothes, hair and body and for creatures that ship none. Takes effect at the next start."),
        [Refii.Models.Engine_CharacterFarLods.Key] = ("Distant people's shapes", "Two much simpler shapes for people and creatures far away, made on a grid of this many centimetres. Lumpier far away, faster. 0 is off. Takes effect at the next start."),
        [Refii.Entities.Engine_CharacterLevers.LodBiasKey] = ("People's detail distance", "When people and creatures switch to their simpler versions: lower switches nearer. 1 keeps the shared rule."),
        [Refii.Entities.Engine_CharacterLevers.FarShadingKey] = ("Distant people's bumps", "Past this many metres, people and creatures drop the small bumps on their clothes and skin. 0 keeps them everywhere."),
        [Refii.Entities.Engine_CharacterLevers.FarSinglePassKey] = ("Distant people's hair", "Past this many metres, people's hair and lace are drawn once, with hard edges, instead of twice. 0 draws them twice everywhere."),
        [Refii.Entities.Engine_EntityPropLevers.LodBiasKey] = ("Objects' detail distance", "When crates, stalls and other placed objects switch to their simpler versions: lower switches nearer. 1 keeps the shared rule."),
        [Refii.Entities.Engine_EntityPropLevers.DistanceKey] = ("Objects' draw distance", "How far crates, stalls and other placed objects are drawn, against their usual distance. People keep theirs."),
        [Refii.Models.Engine_CharacterShading.LiteKey] = ("Lean people's shaders", "People and creatures drawn by shaders without what they never use. The same picture. Takes effect at the next start."),
        [Refii.Models.Engine_CharacterShading.NormalMapsKey] = ("People's fast bumps", "Fast works out the bumps on people's clothes and skin per pixel, flat across each triangle, instead of carrying them from every corner. Takes effect at the next start."),
        [Refii.Models.Engine_CharacterShading.FragmentWorldKey] = ("People's positions per pixel", "People and creatures work out where each pixel is instead of carrying it from every corner. The same picture. Takes effect at the next start."),
        [Refii.Models.Engine_CharacterShading.GroundAoKey] = ("People's contact shadow", "The ground's shadow at people's feet. From the feet decides where to look it up from their height, the same picture except beside high ledges; Off drops it. Takes effect at the next start."),
        [Refii.Models.Engine_FurShellLods.Key] = ("Simpler far fur", "Fur layers follow the simpler versions of the body under them. Takes effect at the next start."),
        [Refii.Entities.Engine_BodyMerge.Key] = ("Fewer draws for people", "Draws the pieces of a person that share a look as one. The same picture. Takes effect at the next start."),
        [Refii.Models.Engine_FurShells.Key] = ("Fur layers", "At most this many fur layers on the dog and wolves. Fewer is faster and looks coarser up close. 0 keeps the original 16 to 30."),
        [Refii.Lighting.Engine_LightTable.OneRowKey] = ("Packed light table", "Each lamp's data is read in one go. The same picture. Applies at the next start."),
        [Refii.Renderer.Mobile.MobileNoSpotLights.Key] = ("No spot lights", "Spot lights are not drawn. Faster; spot-lit areas lose that light. Applies at the next start."),
        [Refii.Models.Engine_MdlTreeStreams.LeanKey] = ("Lean tree data", "Stores trees' wind data in a quarter of the memory. The same picture."),
        [Refii.Level.Engine_TreeCards.Key] = ("Far tree pictures", "Draws distant trees as flat pictures of themselves, as the original game did: much faster in forests. Applies the next time you start the game."),
        [Refii.Level.Engine_TreeCards.StartKey] = ("Tree pictures start", "How far away the tree pictures take over, as a multiple of the original game's distance. Higher keeps real trees further out and costs more. Applies the next time you start the game."),
        [Refii.Level.Engine_TreeCards.PerFrameKey] = ("Tree pictures a frame", "How many kinds of tree are pictured a frame when the pictures are redrawn. 0 does them all at once; a few at a time avoids a slow frame. Applies the next time you start the game."),
        [Refii.Level.Engine_TreeCards.TurnKey] = ("Tree pictures follow the view", "Degrees you turn before the tree pictures are redrawn from your new direction, so their sunlit side stays right; the redraw shows while you pan. 0 never. Applies the next time you start the game."),
        [Refii.Models.Engine_FlatLeaves.Key] = ("Flat-lit tree leaves", "Leaves take one light level from the sun instead of their own facing. Faster in forests; tree crowns look a little flatter. Applies the next time you start the game."),
        [Refii.Models.Engine_FlatCutouts.Key] = ("Flat-lit bushes", "Hedges, bushes, railings and other cut-out objects are lit evenly instead of at every pixel. Faster where they fill the view. Applies the next time you start the game."),
        [Refii.Models.Engine_FlatCutouts.SwayingKey] = ("Flat-lit swaying plants", "Nettles, ferns, flowers and grass that sway are lit evenly instead of at every pixel. Faster where undergrowth fills the view; they look flatter, without a lit and a shaded side, and lamps no longer light them. Applies the next time you start the game."),
        [Refii.Models.Engine_MobileCutoutPrepass.Key] = ("Hedges drawn depth first", "Hedges and bushes are drawn depth first, so what is hidden behind them is not lit for nothing. The same picture; faster where hedges line the road. Applies the next time you start the game."),
        [Refii.Models.Engine_VertexLitProps.NoSpecularKey] = ("Corner lighting without highlights", "Objects lit at their corners lose their highlights: no shine from lamps or the sun on props. Applies the next time you start the game."),
        [Refii.Models.Engine_VertexLitProps.Key] = ("Simpler object lighting", "Buildings and objects are lit at their corners instead of at every pixel. A little faster; lamp light on walls looks softer. Applies the next time you start the game."),
        [Refii.Fx.Engine_FxLightLimit.Key] = ("Flame and spell lights", "How many of the nearest fires, torches and spells light their surroundings at once. 0 lights all."),
        [Refii.Renderer.Mobile.MobileNearFog.Key] = ("Near haze",
            "Under the modern lighting, keeps the haze close to you, which the mobile renderer would otherwise lose."),
        [Refii.Lighting.Engine_LeanModern.Key] = ("Lean modern lighting",
            "Under the modern lighting, effects, crowds and lamps cost about what they do under the original lighting. Nearly the same picture. Applies at the next start."),
        [Refii.Lighting.Engine_LeanModern.LampReachKey] = ("Modern lamp reach",
            "Under the modern lighting, how far lamps, torches and fires light, against the original game's reach (1). Shorter is faster; 1.5 is desktop modern reach."),
        [Refii.Lighting.Engine_LeanModern.LampFadeKey] = ("Modern lamp fade",
            "Under the modern lighting, the share of its distance a lamp fades out over. 0 fades normally; a small share such as 0.33 keeps lamps across a square brighter. The same speed."),
        [Refii.Lighting.Engine_InteriorSun.Key] = ("No sun in caves", "Caves and crypts drop the sun they never show. The same picture."),
        [Refii.Ui.Engine_HudRate.Key] = ("Half-rate HUD", "Draws the still parts of the HUD every other frame."),
        [Refii.Entities.Engine_MobileHighlight.Key] = ("Target outline",
            "The coloured glow around the person or object you face. Off is faster while one would show; you lose the outline."),
        [Refii.Entities.Engine_MobileHighlight.DepthTestKey] = ("Lighter target outline",
            "The target outline hidden behind walls more cheaply. The same picture."),
        [Refii.Fx.Engine_DisplacementGate.Key] = ("Heat haze only in view",
            "Heat haze from fires and spells is worked out only while it can be on screen. The same picture."),
        [Refii.Fx.Engine_DisplacementRect.Key] = ("Heat haze only where it is",
            "Heat haze redraws only the part of the screen around fires and spells. The same picture."),
        ["prop_far_shading_metres"] = ("Distant object bumps", "Past this many metres, objects drop the small bumps on their surfaces. 0 keeps them everywhere."),
        ["android_host_off_prime"] = ("Keep the fastest core free", "Moves the app's own work off the fastest processor core."),
        [Refii.Core.Engine_GuestIdleWaits.YieldBackoffKey] = ("Waiting threads sleep", "A guest thread that keeps waiting sleeps between checks instead of staying busy."),
        [Refii.AndroidRuntime.AndroidGuestPlacement.FollowCeilingKey] = ("Game on the fastest core now", "Moves the game's own work to the cores the phone lets run fastest at the moment."),
        [Refii.Models.Engine_MdlIndexOrder.Key] = ("Faster model drawing order", "Reorders each solid model's triangles so the graphics chip reuses more of its work. The same picture; a little longer loading."),
        [Refii.AndroidRuntime.AndroidLoadPlacement.Key] = ("Load on the big cores", "Loading screens use only the phone's faster cores."),
        [Refii.AndroidRuntime.AndroidPoolSpin.Key] = ("Worker spin", "How long idle worker threads wait for more work before sleeping."),
        ["android_guest_real_clock"] = ("Real-time game clock", "The game reads the real clock directly, with less waiting between its threads. The same game. Applies the next time you start the game."),
        [Refii.Core.Engine_GuestIdleWaits.ShortSleepsKey] = ("Short game sleeps", "The game's sleeps under a millisecond last as long as it asked instead of none. Less spinning; its timing changes slightly. Applies the next time you start the game."),
        [Refii.Core.Engine_GuestIdleWaits.TickWaitKey] = ("Game tick wait", "Microseconds the game's main thread sleeps between checks while it waits for its next tick. Higher wakes it less often; a tick may start that much later. Applies the next time you start the game."),
        [Refii.Core.Engine_GuestIdleWaits.RexNetIdleKey] = ("Online idle wait", "Milliseconds the online service sleeps between checks when no other player is sending. Anything that arrives still wakes it at once. Applies the next time you start the game."),
        [Refii.Core.Engine_GuestIdleWaits.WaitCheckKey] = ("Game wait check", "Milliseconds a waiting game thread goes between checks. 1 checks every millisecond, as before; higher lets waiting threads sleep until they are woken, checking only that often. Applies the next time you start the game."),
        [Refii.Physics.Engine_ClothLand.Key] = ("Later cloth collection", "Cloth is collected just before the frame is drawn, so its work overlaps more of the frame. The same picture. Applies the next time you start the game."),
        [Refii.Game.GameIdlePower.ScreenMinutesKey] = ("Screen timeout while idle", "Minutes before the screen may turn off when nothing is touched."),
        [Refii.Core.Engine_MemoryTier.Key] = ("Release memory while loading", "Hands memory back during loading screens."),
        [Refii.Core.Engine_MemoryTier.BigCoreThreadKey] = ("Memory manager on a big core", "Runs the memory manager on one of the faster cores."),
        [Refii.Core.Engine_MemoryTier.NonBlockingKey] = ("Background memory clean-up", "Cleans up memory without pausing the game where it can."),
        [Refii.Core.Engine_MemoryTier.CeilingKey] = ("Loading memory ceiling", "Megabytes the memory manager may hold during a load before it cleans up."),
        ["stable_light_counts_sentinel"] = ("Steady lamp shaders (check)", "A check for the steady lamp shaders. Leave as it is."),
        ["prop_draw_distance_scale"] = ("Scenery draw distance", "How far placed scenery is drawn, against the original game's distances."),
        ["prop_fade_fraction"] = ("Scenery fade", "The last share of a scenery object's distance over which it fades out instead of popping."),
        ["prop_cull_min_pixels"] = ("Smallest object drawn", "Objects smaller than this many pixels tall stop drawing. 0 draws them all. Takes effect at the next start."),
        ["foliage_cell_metres"] = ("Plant patch size", "The size, in metres, of the patches undergrowth is drawn in. 0 keeps 32. Applies at the next loading screen."),
        [Refii.Level.Engine_LevelProps.FoliageOwnCellsKey] = ("Plants stop at their distance", "Lone plants are not grouped into wider patches, so they stop drawing nearer their own distance. Where the game gives a plant a shorter distance it now reaches it instead of fading early. Applies at the next loading screen."),
        [Refii.Models.Engine_MdlAutoLod.FarKey] = ("Simplest far models", "Two simpler versions of objects for far away. Takes effect at the next start."),
        [Refii.Level.Engine_LevelProps.PropCellKey] = ("Object patch size", "The size, in metres, of the patches objects and trees are drawn in; smaller lets more of them simplify with distance. 0 keeps 32."),
        [Refii.Models.Engine_TreeCardLods.ClusterKey] = ("Thinner leafy trees", "Trees with clustered leaves also thin with distance. Faster in forests; distant crowns are a little sparser. Applies the next time you start the game."),
        [Refii.Level.Engine_TreeReach.TreeHandoverKey] = ("Full-detail tree distance", "How far away trees keep their full models before the simpler far models take over: lower is faster in forests."),
        [Refii.Models.Engine_TreeCardLods.TrunkKey] = ("Simpler far trunks", "Distant trees' trunks and branches are drawn with fewer triangles. Applies the next time you start the game."),
        ["tree_card_far_levels"] = ("Thinnest far trees", "Two more, thinner versions for the most distant trees. Takes effect at the next start."),
        ["far_rig_pose_spread"] = ("Spread distant animation", "Spreads distant people's pose updates over several frames."),
        ["far_rig_pose_hz"] = ("Distant animation rate", "How often distant people update their pose; 0 follows the game."),
        [Refii.Game.GameEntities.PoseFullRateRadiusKey] = ("Full-rate animation distance", "People nearer than this many metres move every frame; farther ones at the distant rate. 0 keeps 55."),
        ["anim_facial_distance"] = ("Facial animation distance", "How far away characters and townsfolk keep full expressive facial animation."),
        [Refii.Textures.Engine_CompositeCache.ConfigKey] = ("Disk composite texture cache", "Keeps prepared composite textures on disk so level loads skip rebuilding them. Applies at the next start."),
        ["android_tex_upload_cache"] = ("GPU texture upload cache", "Keeps each texture's GPU-ready form on disk so later loads skip conversion."),
        ["android_eac_normals"] = ("EAC RG11 normal compression", "Stores normal maps as EAC RG11 instead of RG8 on mobile GPUs without BC, using half the memory."),
        ["lite_extra_defines"] = ("Extra lite shader defines", "Comma-separated preprocessor defines added to lite shader builds. Applies at the next start."),
        ["water_quality"] = ("Water quality", "Controls lake and ocean reflections, wave detail, and shoreline clarity. Applies immediately."),
        ["fur_quality"] = ("Fur quality", "Controls dog and creature fur fluffiness, tuft clumping, lighting, and movement. Applies immediately."),
        ["glass_quality"] = ("Glass quality", "Controls architectural window & glass Fresnel reflections, antique wave normals, clearcoat glints, dual-layer echoes, and rim sheen. Applies immediately."),
        ["anisotropic_filtering"] = ("Texture sharpness at angles", "Keeps roads, cobbles, and floors sharp when viewed at shallow angles."),
        ["fx_freeze_distance"] = ("Particle simulation distance", "How far away particle effects keep simulating before freezing."),
        ["decal_fade_distance"] = ("Decal fade distance", "How far away world decals fade out completely."),
    };

    /// <summary>The names <see cref="Explicit"/> presents; each must be a cvar's own name to match it.</summary>
    internal static IEnumerable<string> ExplicitNames => Explicit.Keys;

    private static readonly Dictionary<string, SettingPresentation> Explicit =
        new(StringComparer.Ordinal)
        {
            // ==================== HERO / COMPOSITE ====================
            [GraphicsPresets.Key] = new(
                SettingsTab.Graphics, "Presets", SettingTier.Essential, "Graphics Preset",
                "Overall rendering performance tier across shaders, resolution scaling, GI, shadows, fog, and LOD.",
                Order: 1, HandledByHeroOrComposite: true),
            ["lighting_model"] = new(
                SettingsTab.Graphics, "Presets", SettingTier.Advanced, "Lighting Pipeline",
                "Modern PBR lighting or Classic 2008 shader lighting (set together by Look; requires restart).",
                Order: 705),

            // ==================== DISPLAY TAB ====================
            ["fullscreen"] = new(
                SettingsTab.Display, "Window & Monitor", SettingTier.Essential, "Exclusive Fullscreen",
                Order: 10, HandledByHeroOrComposite: true),
            ["borderless"] = new(
                SettingsTab.Display, "Window & Monitor", SettingTier.Essential, "Borderless Window",
                Order: 11, HandledByHeroOrComposite: true),
            ["display_aspect"] = new(
                SettingsTab.Display, "Window & Monitor", SettingTier.Essential, "Aspect Ratio",
                "Filters the resolution list to match your display shape.",
                Order: 20),
            ["hud_aspect_lock"] = new(
                SettingsTab.Display, "Window & Monitor", SettingTier.Essential, "HUD Aspect Lock",
                "Constrains HUD elements to a centered aspect box on ultrawide displays while the 3D world fills the screen.",
                Order: 21, ContextualParentKey: "display_aspect"),
            ["menu_aspect_lock"] = new(
                SettingsTab.Display, "Window & Monitor", SettingTier.Essential, "Menu Aspect Lock",
                "Constrains menus, books, backgrounds, and loading screens to the chosen aspect ratio on ultrawide displays.",
                Order: 22, ContextualParentKey: "display_aspect"),
            ["display_resolution"] = new(
                SettingsTab.Display, "Window & Monitor", SettingTier.Essential, "Resolution",
                "Windowed size, or Match Window to render natively at whatever size you resize the window to.",
                Order: 30),
            ["monitor"] = new(
                SettingsTab.Display, "Window & Monitor", SettingTier.Essential, "Display Monitor",
                "Which monitor fullscreen opens on (0 = primary display).",
                new NumericRange(0, 7, 1), Order: 40),

            ["vsync_mode"] = new(
                SettingsTab.Display, "Frame Rate & Sync", SettingTier.Essential, "Vertical Sync (VSync)",
                "Mailbox eliminates tearing without adding input latency; On locks to refresh rate.",
                Order: 50),
            ["max_fps"] = new(
                SettingsTab.Display, "Frame Rate & Sync", SettingTier.Essential, "Frame Rate Limit",
                "Caps rendered FPS to save power and heat; simulation always runs at full speed.",
                new NumericRange(0, 240, 5, " FPS", "Uncapped"), Order: 60),
            ["unfocused_max_fps"] = new(
                SettingsTab.Display, "Frame Rate & Sync", SettingTier.Essential, "Background Frame Rate Limit",
                "Caps rendered FPS while the game window is unfocused (0 = Uncapped).",
                new NumericRange(0, 120, 5, " FPS", "Uncapped"), Order: 61),
            [Refii.Game.GameFpsCounter.Key] = new(
                SettingsTab.Display, "Frame Rate & Sync", SettingTier.Essential, "FPS Counter",
                "Shows the frame rate, small, in the top left corner of the screen.",
                Order: 62),

            ["render_scaler"] = new(
                SettingsTab.Display, "Upscaling & Anti-Aliasing", SettingTier.Essential, "Upscaler",
                "FSR 1.0 & FSR 2.2 boost frame rate on high-DPI displays while keeping UI razor-sharp.",
                Order: 70),
            ["fsr_quality"] = new(
                SettingsTab.Display, "Upscaling & Anti-Aliasing", SettingTier.Essential, "FSR Quality Mode",
                "Internal 3D resolution used by FSR before sharpening up to your window.",
                Order: 75, ContextualParentKey: "render_scaler"),
            ["fsr_sharpness"] = new(
                SettingsTab.Display, "Upscaling & Anti-Aliasing", SettingTier.Essential, "FSR Sharpness",
                "0.0 is sharpest; 0.2 is the balanced default; higher values soften sharpening.",
                new NumericRange(0.0, 2.0, 0.05), Order: 76, ContextualParentKey: "render_scaler"),
            ["render_scale_percent"] = new(
                SettingsTab.Display, "Upscaling & Anti-Aliasing", SettingTier.Essential, "3D Render Scale",
                "Internal 3D resolution percentage (UI & HUD remain native 100%).",
                new NumericRange(30, 200, 1, "%"), Order: 80),
            ["screen_space_aa"] = new(
                SettingsTab.Display, "Upscaling & Anti-Aliasing", SettingTier.Essential, "Post-Process Anti-Aliasing",
                "FXAA is fast and light; SMAA preserves sharper surface detail.",
                Order: 90),
            ["msaa"] = new(
                SettingsTab.Display, "Upscaling & Anti-Aliasing", SettingTier.Essential, "Multisample AA (MSAA)",
                "Hardware geometry edge anti-aliasing.",
                Order: 100),
            ["taa"] = new(
                SettingsTab.Display, "Upscaling & Anti-Aliasing", SettingTier.Essential, "Temporal AA (TAA)",
                "Smooths shimmering edges across frames (not needed when FSR 2.2 is active).",
                Order: 110),

            ["camera_fov_offset"] = new(
                SettingsTab.Display, "Interface", SettingTier.Essential, "Field of View Offset",
                "Adjusts gameplay camera vertical FOV in degrees (0 keeps the original FOV; updates live in game).",
                new NumericRange(-15, 35, 1, "°", "Default"), Order: 115),
            ["ui_text_style"] = new(
                SettingsTab.Display, "Interface", SettingTier.Essential, "HUD & Menu Font Style",
                "Crisp original Xbox 360 pixel alignment or smooth modern font antialiasing.",
                Order: 120),

            // Display — Advanced
            ["perf_overlay"] = new(
                SettingsTab.Display, "Advanced Display", SettingTier.Advanced, "Performance Overlay on Startup (F3)",
                "Shows live FPS, CPU/GPU frame time, draw calls, and VRAM (toggle anytime with F3).",
                Order: 510),
            ["rendering_driver"] = new(
                SettingsTab.Display, "Advanced Display", SettingTier.Advanced, "Graphics API",
                "Direct3D 12 (required for Windows HDR) or Vulkan; Metal on macOS. Applies on next launch.",
                Order: 520),
            ["render_thread"] = new(
                SettingsTab.Display, "Advanced Display", SettingTier.Advanced, "Multi-Threaded Renderer",
                "Runs Godot rendering on a dedicated thread. Applies on next launch.",
                Order: 530),
            ["debanding"] = new(
                SettingsTab.Display, "Advanced Display", SettingTier.Advanced, "Gradient Debanding",
                "Subtle dithering to smooth sky and dark cave gradients.",
                Order: 540),
            ["draw_latency_ticks"] = new(
                SettingsTab.Display, "Advanced Display", SettingTier.Advanced, "Simulation Interpolation Latency",
                "0 automatically tracks frame time; raise only if motion stutters.",
                new NumericRange(0.0, 2.0, 0.05, " ticks", "Auto"), Order: 550),

            // ==================== GRAPHICS TAB ====================
            ["sdfgi_enabled"] = new(
                SettingsTab.Graphics, "Lighting & Shadows", SettingTier.Essential, "Global Illumination (SDFGI)",
                "Real-time bounced sky and surface light. Turn off for a major FPS boost on integrated GPUs.",
                Order: 20),
            ["volumetric_fog"] = new(
                SettingsTab.Graphics, "Lighting & Shadows", SettingTier.Essential, "3D Volumetric Fog & Light Rays",
                "Atmospheric light shafts through mist, trees, and cave openings.",
                Order: 30),
            ["volumetric_fog_quality"] = new(
                SettingsTab.Graphics, "Lighting & Shadows (Fine-Tuning)", SettingTier.Advanced, "Volumetric Shaft Quality",
                "Resolution and raymarch step quality for 3-tier volumetric shafts (Low: 1/4x, Balanced/High: 1/2x Close + 1/4x Mid/Far, Ultra: 1:1 Close + 1/2x Mid + 1/4x Far).",
                Order: 842, ContextualParentKey: "volumetric_fog"),
            ["volumetric_close_range"] = new(
                SettingsTab.Graphics, "Lighting & Shadows (Fine-Tuning)", SettingTier.Advanced, "Close Shaft Range",
                "Distance in metres for high-resolution Close volumetric shafts with dynamic character capsule shadows.",
                new NumericRange(0.0, 50.0, 2.0, " m", "Off"), Order: 843, ContextualParentKey: "volumetric_fog"),
            ["volumetric_mid_range"] = new(
                SettingsTab.Graphics, "Lighting & Shadows (Fine-Tuning)", SettingTier.Advanced, "Mid Shaft Range",
                "Distance in metres for Mid-range volumetric shafts.",
                new NumericRange(0.0, 120.0, 5.0, " m", "Off"), Order: 844, ContextualParentKey: "volumetric_fog"),
            ["volumetric_far_range"] = new(
                SettingsTab.Graphics, "Lighting & Shadows (Fine-Tuning)", SettingTier.Advanced, "Far Shaft Range",
                "Distance in metres for distant static volumetric shafts.",
                new NumericRange(0.0, 200.0, 5.0, " m", "Off"), Order: 845, ContextualParentKey: "volumetric_fog"),
            ["volumetric_shaft_limit"] = new(
                SettingsTab.Graphics, "Lighting & Shadows (Fine-Tuning)", SettingTier.Advanced, "Close Shaft Safety Cap",
                "Safety ceiling on simultaneous Close volumetric light shafts.",
                Order: 846, ContextualParentKey: "volumetric_fog"),
            ["volumetric_far_shaft_limit"] = new(
                SettingsTab.Graphics, "Lighting & Shadows (Fine-Tuning)", SettingTier.Advanced, "Mid/Far Shaft Safety Cap",
                "Safety ceiling on simultaneous Mid and Far volumetric shafts.",
                Order: 847, ContextualParentKey: "volumetric_fog"),
            ["sun_shadows"] = new(
                SettingsTab.Graphics, "Lighting & Shadows", SettingTier.Essential, "Directional Sun & Moon Shadows",
                "Real-time cascading shadows from the sun and moon.",
                Order: 40),
            ["placed_light_shadows"] = new(
                SettingsTab.Graphics, "Lighting & Shadows", SettingTier.Essential, "Dynamic Torch & Lamp Shadows",
                "Characters and creatures cast live shadows from nearby torches and street lamps.",
                Order: 50),
            [Refii.Lighting.Engine_BakePolicy.Key] = new(
                SettingsTab.Graphics, "Lighting & Shadows", SettingTier.Essential, "Baked Lamp Shadows",
                "Stores pre-baked lamp shadows on disk for faster play on mobile renderers. Applies the next time you start the game.",
                Order: 51),
            ["placed_shadow_limit"] = new(
                SettingsTab.Graphics, "Lighting & Shadows", SettingTier.Essential, "Dynamic Shadowing & Light Lamps",
                "Maximum nearby torches and lamps casting coupled live lights and cubemap shadows at once (UltraLow: 0, Low: 1, Balanced: 2, High: 3, Ultra: 4).",
                new NumericRange(0, 4, 1, " lamps"), Order: 52, ContextualParentKey: "placed_light_shadows"),
            ["baked_light_range"] = new(
                SettingsTab.Graphics, "Lighting & Shadows (Fine-Tuning)", SettingTier.Advanced, "Baked Lamp Distance",
                "Maximum distance from the eye in metres beyond which baked static lights cull.",
                new NumericRange(20.0, 500.0, 5.0, " m", AllowGreater: true), Order: 845),
            ["baked_shadow_range"] = new(
                SettingsTab.Graphics, "Lighting & Shadows (Fine-Tuning)", SettingTier.Advanced, "Baked Shadow Distance",
                "Maximum distance from the eye in metres beyond which baked static light shadows are sampled.",
                new NumericRange(0.0, 300.0, 5.0, " m", "Off", AllowGreater: true), Order: 846),
            ["hdr_output"] = new(
                SettingsTab.Graphics, "Lighting & Shadows", SettingTier.Essential, "HDR Display Output",
                "Outputs unclamped high-dynamic-range highlights on supported HDR monitors.",
                Order: 60),
            ["bloom_scale"] = new(
                SettingsTab.Graphics, "Lighting & Shadows", SettingTier.Essential, "Bloom Intensity",
                "Dreamy Fable highlight glow strength (0.25 is calibrated default; 0 turns scene bloom off).",
                new NumericRange(0.0, 2.0, 0.05), Order: 70),
            ["sun_shafts"] = new(
                SettingsTab.Graphics, "Lighting & Shadows", SettingTier.Essential, "Sun Shafts",
                "Light streaming from the sun through gaps in clouds, trees and buildings (0 turns it off, 1 is the calibrated look).",
                new NumericRange(0.0, 2.0, 0.05), Order: 71),

            ["texture_upscaling_enabled"] = new(
                SettingsTab.Graphics, "Textures & Materials", SettingTier.Essential, "HD Enhanced Textures",
                "Enhances world, character, and UI textures at runtime while keeping disk cache.",
                Order: 110),
            ["texture_orm_enabled"] = new(
                SettingsTab.Graphics, "Textures & Materials", SettingTier.Essential, "Modern PBR Surface Detail",
                "Derives cavity occlusion, roughness, and metallic reflections from shipped maps.",
                Order: 120),
            ["anisotropic_filtering"] = new(
                SettingsTab.Graphics, "Textures & Materials", SettingTier.Essential, "Anisotropic Filtering",
                "Keeps cobblestones, roads, and floors crisp at oblique camera angles.",
                Order: 130),

            ["entity_draw_distance_scale"] = new(
                SettingsTab.Graphics, "World Detail & Atmosphere", SettingTier.Essential, "Character & NPC Draw Distance",
                "Multiplier on how far townsfolk, enemies, and carried props stay visible (1x = Xbox 360).",
                new NumericRange(0.25, 3.0, 0.05, "x"), Order: 210),
            ["prop_draw_distance_scale"] = new(
                SettingsTab.Graphics, "World Detail & Atmosphere", SettingTier.Essential, "Scenery Draw Distance",
                "Multiplier on foliage, rocks, and distant scenery draw distances (1x = Xbox 360).",
                new NumericRange(0.25, 3.0, 0.05, "x"), Order: 220),
            [Refii.Physics.Engine_ClothBody.DistanceScaleKey] = new(
                SettingsTab.Graphics, "World Detail & Atmosphere", SettingTier.Essential, "Cloth & Banner Wind Distance",
                "Multiplier on how far banners, flags, and garments blow in the wind (1x = Xbox 360; 0 = Off).",
                new NumericRange(0.0, 4.0, 0.25, "x", ZeroLabel: "Off", AllowGreater: true), Order: 222),
            ["corpse_lifetime_seconds"] = new(
                SettingsTab.Graphics, "World Detail & Atmosphere", SettingTier.Essential, "Corpse Persistence Time",
                "How long fallen enemy and creature corpses remain visible before fading out (0 = original game; no upper cap in config).",
                new NumericRange(0, 3600, 5, "s", ZeroLabel: "Default", AllowGreater: true), Order: 225),
            ["anim_facial_distance"] = new(
                SettingsTab.Graphics, "World Detail & Atmosphere", SettingTier.Advanced, "Facial Animation Distance",
                "Distance in metres where townsfolk and creature facial expressions stay animated.",
                new NumericRange(4.0, 48.0, 1.0, " m"), Order: 226),
            ["fx_freeze_distance"] = new(
                SettingsTab.Graphics, "World Detail & Atmosphere", SettingTier.Advanced, "Particle Freeze Distance",
                "Distance in metres at which distant particle effects freeze simulation.",
                new NumericRange(10, 200, 5, " m", AllowGreater: true), Order: 227),
            ["decal_fade_distance"] = new(
                SettingsTab.Graphics, "World Detail & Atmosphere", SettingTier.Advanced, "Decal Fade Distance",
                "Distance in metres where Modern world decals finish fading out.",
                new NumericRange(16, 256, 2, " m", AllowGreater: true), Order: 228),
            [Refii.Fx.Engine_FxLightLimit.Key] = new(
                SettingsTab.Graphics, "World Detail & Atmosphere", SettingTier.Advanced, "FX Particle Light Limit",
                "Maximum simultaneous spell, fire, and torch particle lights (0 = Unlimited).",
                new NumericRange(0, 64, 1, "", "Unlimited", AllowGreater: true), Order: 229),
            ["fx_weapon_augment_always_active"] = new(
                SettingsTab.Graphics, "World Detail & Atmosphere", SettingTier.Essential, "Continuous Weapon Augment Glow",
                "Keeps elemental weapon augment particles active while walking and running.",
                Order: 230),
            ["water_quality"] = new(
                SettingsTab.Graphics, "World Detail & Atmosphere", SettingTier.Essential, "Water Quality",
                "Controls lake and ocean reflections, underwater clarity, wave detail, and shoreline foam (applies immediately).",
                Order: 235),
            ["fur_quality"] = new(
                SettingsTab.Graphics, "World Detail & Atmosphere", SettingTier.Essential, "Fur Quality",
                "Controls dog and creature fur shell density, tuft clumping, Marschner hair highlights, and motion bounce (applies immediately).",
                Order: 236),
            ["glass_quality"] = new(
                SettingsTab.Graphics, "World Detail & Atmosphere", SettingTier.Essential, "Glass Quality",
                "Controls facade & translucent window reflections, antique wave ripples, GGX clearcoat glints, ghost echoes, and backlit jewel glow (applies immediately).",
                Order: 237),
            ["dynamic_sky_and_weather"] = new(
                SettingsTab.Graphics, "World Detail & Atmosphere", SettingTier.Essential, "Dynamic Procedural Sky & Weather",
                "Optional procedural sky dome with moving clouds, storms, and surface wetness.",
                Order: 240),
            ["dynamic_sky_weather"] = new(
                SettingsTab.Graphics, "World Detail & Atmosphere", SettingTier.Essential, "Weather Override",
                Order: 241, ContextualParentKey: "dynamic_sky_and_weather"),
            ["dynamic_sky_time_of_day"] = new(
                SettingsTab.Graphics, "World Detail & Atmosphere", SettingTier.Essential, "Time of Day Override",
                Order: 242, ContextualParentKey: "dynamic_sky_and_weather"),
            ["dynamic_sky_surface_weather"] = new(
                SettingsTab.Graphics, "World Detail & Atmosphere", SettingTier.Essential, "Rain Puddles & Snow Accumulation",
                Order: 243, ContextualParentKey: "dynamic_sky_and_weather"),
            ["dynamic_sky_volumetric_clouds"] = new(
                SettingsTab.Graphics, "World Detail & Atmosphere", SettingTier.Essential, "3D Raymarched Clouds",
                Order: 244, ContextualParentKey: "dynamic_sky_and_weather"),
            ["dynamic_sky_lighting_override"] = new(
                SettingsTab.Graphics, "World Detail & Atmosphere", SettingTier.Essential, "Procedural Sunlight Override",
                Order: 245, ContextualParentKey: "dynamic_sky_and_weather"),
            ["dynamic_sky_cloud_shadows"] = new(
                SettingsTab.Graphics, "World Detail & Atmosphere", SettingTier.Essential, "Dynamic Shadows",
                Order: 246, ContextualParentKey: "dynamic_sky_and_weather"),
            ["dynamic_sky_aurora"] = new(
                SettingsTab.Graphics, "World Detail & Atmosphere", SettingTier.Essential, "Night Aurora",
                Order: 247, ContextualParentKey: "dynamic_sky_and_weather"),

            ["ao_light_affect"] = new(
                SettingsTab.Graphics, "Lighting & Shadows (Fine-Tuning)", SettingTier.Advanced, "AO Direct Light Attenuation",
                "How strongly ambient occlusion (GTAO / SSAO and baked AO) attenuates direct lights in crevices.",
                new NumericRange(0.0, 1.0, 0.05), Order: 846, HandledByLightingModal: true),
            ["baked_ao_enabled"] = new(
                SettingsTab.Graphics, "Lighting & Shadows (Fine-Tuning)", SettingTier.Advanced, "Baked Ambient Occlusion",
                "Pre-baked model self-AO and terrain ground contact AO.",
                Order: 847, HandledByLightingModal: true),
            ["baked_ao_strength"] = new(
                SettingsTab.Graphics, "Lighting & Shadows (Fine-Tuning)", SettingTier.Advanced, "Ambient Occlusion Strength",
                "Multiplier on GTAO (SSAO) and baked ambient occlusion darkening.",
                new NumericRange(0.0, 2.0, 0.05), Order: 848, HandledByLightingModal: true),
            ["screen_space_ao"] = new(
                SettingsTab.Graphics, "Lighting & Shadows (Fine-Tuning)", SettingTier.Advanced, "GTAO (Screen-Space AO / SSAO)",
                "Real-time screen-space horizon GTAO crevice darkening in Modern mode.",
                Order: 849, HandledByLightingModal: true),
            ["ssao_quality"] = new(
                SettingsTab.Graphics, "Lighting & Shadows (Fine-Tuning)", SettingTier.Advanced, "GTAO Quality",
                "Resolution and horizon direction count for screen-space ambient occlusion.",
                Order: 849, ContextualParentKey: "screen_space_ao"),
            ["baked_lighting_quality"] = new(
                SettingsTab.Graphics, "Lighting & Shadows", SettingTier.Essential, "Baked GI Lighting Quality",
                "Probe spacing and ray bounces for multi-bounce baked lamp and sky GI (.lgi).",
                Order: 53),
            ["prefer_prebaked_packs"] = new(
                SettingsTab.Graphics, "Lighting & Shadows (Fine-Tuning)", SettingTier.Advanced, "Prefer Prebaked Packs",
                "Accept native prebaked .rfbake packs unconditionally at their full resolution regardless of preset.",
                Order: 850),
            ["hdr_wcg_scrgb"] = new(
                SettingsTab.Graphics, "Lighting & Shadows (Fine-Tuning)", SettingTier.Advanced, "HDR Negative scRGB Wide Gamut",
                "Auto-enables negative linear scRGB primaries for true Rec.2020 HDR on patched Godot builds (safe on stock builds).",
                Order: 851),

            // Graphics — Advanced
            ["texture_orm_height_enabled"] = new(
                SettingsTab.Graphics, "Advanced Texture & Material Tuning", SettingTier.Advanced, "Surface Parallax Height Maps",
                "Solves normal-map height for close-up cobblestone and brickwork depth.",
                Order: 610),
            ["texture_orm_ao_strength_percent"] = new(
                SettingsTab.Graphics, "Advanced Texture & Material Tuning", SettingTier.Advanced, "Material Cavity AO Strength",
                null, new NumericRange(0, 100, 5, "%"), Order: 620),
            ["texture_orm_metallic_strength_percent"] = new(
                SettingsTab.Graphics, "Advanced Texture & Material Tuning", SettingTier.Advanced, "Material Metallic Strength",
                null, new NumericRange(0, 100, 5, "%"), Order: 630),
            ["texture_upscaling_model"] = new(
                SettingsTab.Graphics, "Advanced Texture & Material Tuning", SettingTier.Advanced, "Texture Upscaler Filter",
                Order: 640),
            ["texture_upscaling_when"] = new(
                SettingsTab.Graphics, "Advanced Texture & Material Tuning", SettingTier.Advanced, "Texture Enhancement Timing",
                Order: 650),
            ["texture_upscaling_workers"] = new(
                SettingsTab.Graphics, "Advanced Texture & Material Tuning", SettingTier.Advanced, "Texture Upscaler Worker Threads",
                null, new NumericRange(0, 4, 1, "", "Auto"), Order: 660),
            ["texture_upscaling_weights"] = new(
                SettingsTab.Graphics, "Advanced Texture & Material Tuning", SettingTier.Advanced, "Neural Upscaler Weights Name",
                Order: 670),
            ["texture_cache_enabled"] = new(
                SettingsTab.Graphics, "Advanced Texture & Material Tuning", SettingTier.Advanced, "Disk Texture Cache",
                Order: 680),
            [Refii.Textures.Engine_CompositeCache.ConfigKey] = new(
                SettingsTab.Graphics, "Advanced Texture & Material Tuning", SettingTier.Advanced, "Disk Composite Texture Cache",
                "Keeps prepared multi-layer composite textures on disk so level loads skip rebuilding them.",
                Order: 682),
            ["corpse_max_count"] = new(
                SettingsTab.Graphics, "Advanced Graphics", SettingTier.Advanced, "Max Persistent Corpses",
                "Maximum fallen corpses kept in the active region before the oldest distant corpse fades early (0 = Auto; -1 = Unlimited).",
                new NumericRange(0, 256, 4, "", ZeroLabel: "Auto", AllowGreater: true), Order: 685),
            ["fx_remaster_magic_circle"] = new(
                SettingsTab.Graphics, "Advanced Graphics", SettingTier.Advanced, "Remaster Will Magic Circle",
                "Adds layered arcane Will rings, rising perimeter motes, and dynamic cyan ground light to spell circles.",
                Order: 686),
            ["texture_cache_max_mb"] = new(
                SettingsTab.Graphics, "Advanced Texture & Material Tuning", SettingTier.Advanced, "Texture Cache Disk Limit",
                null, new NumericRange(0, 32768, 512, " MB", "Auto"), Order: 690),
            ["texture_mipmap_bias"] = new(
                SettingsTab.Graphics, "Advanced Texture & Material Tuning", SettingTier.Advanced, "Texture Mipmap Bias",
                null, new NumericRange(-1.0, 1.0, 0.05), Order: 700),

            ["mesh_lod_pixels"] = new(
                SettingsTab.Graphics, "Advanced Geometry & Culling", SettingTier.Advanced, "Mesh LOD Switch Threshold",
                "Higher switches distant models to simpler meshes sooner (1.0 = Xbox 360).",
                new NumericRange(0.25, 4.0, 0.05), Order: 720),
            ["prop_cull_distance_scale"] = new(
                SettingsTab.Graphics, "Advanced Geometry & Culling", SettingTier.Advanced, "Small Clutter Cull Scale",
                null, new NumericRange(0.0, 2.0, 0.05, "x", "Off"), Order: 730),
            ["prop_cull_min_pixels"] = new(
                SettingsTab.Graphics, "Advanced Geometry & Culling", SettingTier.Advanced, "Minimum Prop Screen Height",
                null, new NumericRange(0, 16, 1, " px", "Off"), Order: 740),
            ["prop_fade_fraction"] = new(
                SettingsTab.Graphics, "Advanced Geometry & Culling", SettingTier.Advanced, "Scenery Distance Fade Range",
                null, new NumericRange(0.0, 0.5, 0.05), Order: 750),
            ["tree_card_lod"] = new(
                SettingsTab.Graphics, "Advanced Geometry & Culling", SettingTier.Advanced, "Thin Distant Tree Leaf Cards",
                Order: 760),
            ["tree_card_far_levels"] = new(
                SettingsTab.Graphics, "Advanced Geometry & Culling", SettingTier.Advanced, "Extra-Far Tree Crown Thinning",
                Order: 765),
            [Refii.Level.Engine_TreeReach.TreeHandoverKey] = new(
                SettingsTab.Graphics, "Advanced Geometry & Culling", SettingTier.Advanced, "Tree 3D-to-LOD1 Handover Scale",
                "Multiplier on where full-detail trees simplify to LOD1 (1.0x = original game; higher keeps full 3D trees farther out).",
                new NumericRange(0.25, 2.5, 0.05, "x"), Order: 766),
            ["tree_far_reach"] = new(
                SettingsTab.Graphics, "Advanced Geometry & Culling", SettingTier.Advanced, "Maximum Tree Draw Distance",
                null, new NumericRange(0, 1500, 50, " m", "Level Default"), Order: 770),
            ["tree_lod_bias"] = new(
                SettingsTab.Graphics, "Advanced Geometry & Culling", SettingTier.Advanced, "Distant Tree LOD Bias",
                null, new NumericRange(0.25, 2.0, 0.05), Order: 780),
            ["prop_far_shading_metres"] = new(
                SettingsTab.Graphics, "Advanced Geometry & Culling", SettingTier.Advanced, "Prop Normal-Map Cutoff",
                "Distance in metres beyond which distant props drop bump/normal maps to save shading cost (0 = Keep Everywhere).",
                new NumericRange(0.0, 120.0, 5.0, " m", "Everywhere", AllowGreater: true), Order: 785),
            ["terrain_lod_bias"] = new(
                SettingsTab.Graphics, "Advanced Geometry & Culling", SettingTier.Advanced, "Terrain Geometry LOD Bias",
                null, new NumericRange(0.25, 2.0, 0.05), Order: 790),
            ["terrain_normal_maps"] = new(
                SettingsTab.Graphics, "Advanced Geometry & Culling", SettingTier.Advanced, "Terrain Bump & Cavity Maps",
                Order: 800),
            ["foliage_density"] = new(
                SettingsTab.Graphics, "Advanced Geometry & Culling", SettingTier.Advanced, "Plant Density",
                "How much of the grass, ferns and nettles is drawn, thinned evenly.",
                new NumericRange(0.25, 1.0, 0.05), Order: 805),
            ["foliage_cell_metres"] = new(
                SettingsTab.Graphics, "Advanced Geometry & Culling", SettingTier.Advanced, "Ground Foliage Cell Size",
                null, new NumericRange(0, 64, 4, " m", "Default (32 m)"), Order: 810),
            ["cull_back_faces"] = new(
                SettingsTab.Graphics, "Advanced Geometry & Culling", SettingTier.Advanced, "Solid Surface Back-Face Culling",
                Order: 820),
            ["fx_live_effects"] = new(
                SettingsTab.Graphics, "Advanced Geometry & Culling", SettingTier.Advanced, "Dynamic Combat & Spell Particle FX",
                Order: 840),

            // Shader & Performance Tuning (cross-platform Advanced section under Display/Graphics)
            ["shader_variant"] = new(
                SettingsTab.Display, PerformanceTuningSection, SettingTier.Advanced, "Surface Shader Variant",
                "Select Full, Lite, Lite (Flat Ground), or Ultra Low surface shaders. Applies at the next launch.",
                Order: 600),
            [Refii.Level.Engine_TreeCards.Key] = new(
                SettingsTab.Graphics, PerformanceTuningSection, SettingTier.Advanced, "Far Tree Billboards",
                "Draws distant trees as flat cards matching the original game's far silhouette. Applies the next time you start the game.",
                Order: 860),
            ["lite_extra_defines"] = new(
                SettingsTab.Developer, "Engine & Streaming Internals", SettingTier.Advanced, "Extra Lite Shader Defines",
                Order: 330),

            // ==================== GAMEPLAY TAB ====================
            ["decorate_mode_enabled"] = new(
                SettingsTab.Gameplay, "Features & Media", SettingTier.Essential, "Home Redecorate Free Placement",
                "Allows free furniture placement inside owned homes via the Redecorate option.",
                Order: 10),
            ["video_skip"] = new(
                SettingsTab.Gameplay, "Features & Media", SettingTier.Essential, "Skip Cutscene Videos on Click / A",
                "Lets left click or the controller A button skip skippable fullscreen movies.",
                Order: 20),
            [Refii.Game.GameStartup.SkipVideosKey] = new(
                SettingsTab.Gameplay, "Features & Media", SettingTier.Essential, "Skip Intro Videos",
                "Goes straight past the logo videos when the game starts.",
                Order: 21),
            ["pubgame_vector_shapes"] = new(
                SettingsTab.Gameplay, "Features & Media", SettingTier.Essential, "Sharp Vector Pub Games Artwork",
                "Renders Keystone, Spinnerbox, and Fortune's Tower cleanly at any resolution.",
                Order: 30),
            ["discord_presence"] = new(
                SettingsTab.Gameplay, "Features & Media", SettingTier.Essential, "Discord Rich Presence",
                "Displays the current game and region on your Discord profile.",
                Order: 40),

            [Refii.Camera.Engine_CameraScreens.ModeKey] = new(
                SettingsTab.Gameplay, "Co-op & Online Multiplayer", SettingTier.Essential, "Local Co-op Screen",
                "Shared screen, split screen, or shared until the players move apart.",
                Order: 110),
            [Refii.Game.GameSplitView.OrientationKey] = new(
                SettingsTab.Gameplay, "Co-op & Online Multiplayer", SettingTier.Essential, "Split-Screen Orientation",
                Order: 120),
            ["rexnet"] = new(
                SettingsTab.Gameplay, "Co-op & Online Multiplayer", SettingTier.Essential, "RexNet Online Orbs & Co-op",
                "Enables peer-to-peer online multiplayer and friend orbs.",
                Order: 130),
            ["rexnet_display_name"] = new(
                SettingsTab.Gameplay, "Co-op & Online Multiplayer", SettingTier.Essential, "Online Display Name",
                "Name shown to friends in RexNet multiplayer.",
                Order: 140),

            // Gameplay — Advanced
            [Refii.Launcher.LauncherApp.SkipLauncherKey] = new(
                SettingsTab.Gameplay, "Advanced Gameplay & Network", SettingTier.Advanced, "Skip Launcher on Startup",
                "Skips the launcher window and opens directly into the game when an installation is ready.",
                Order: 505),
            ["video_skip_after"] = new(
                SettingsTab.Gameplay, "Advanced Gameplay & Network", SettingTier.Advanced, "Movie Skip Safety Delay",
                null, new NumericRange(0.0, 3.0, 0.05, " s"), Order: 510),
            ["pubgame_raster_scale_percent"] = new(
                SettingsTab.Gameplay, "Advanced Gameplay & Network", SettingTier.Advanced, "Pub Games Bitmap Scale (Fallback)",
                null, new NumericRange(0, 250, 25, "%", "Match Window"), Order: 520),
            ["rexnet_bootstrap"] = new(
                SettingsTab.Gameplay, "Advanced Gameplay & Network", SettingTier.Advanced, "RexNet DHT Bootstrap Nodes",
                Order: 530),

            // ==================== CONTROLS TAB ====================
            ["mouse_sensitivity"] = new(
                SettingsTab.Controls, "Mouse & Camera", SettingTier.Essential, "Mouse Look Sensitivity",
                "Camera rotation speed with the mouse (1.0x = default).",
                new NumericRange(0.1, 4.0, 0.05, "x"), Order: 10),
            ["mouse_zoom_sensitivity"] = new(
                SettingsTab.Controls, "Mouse & Camera", SettingTier.Essential, "Zoom-Scaled Aim Sensitivity",
                "Scales mouse look speed proportionally to FOV when aiming down zoomed sights.",
                Order: 15),
            ["mouse_input"] = new(
                SettingsTab.Controls, "Mouse & Camera", SettingTier.Essential, "Enable Mouse Camera & Menu Input",
                "Turn off to play purely on controller or keyboard without mouse capture.",
                Order: 20),
            ["mouse_lock"] = new(
                SettingsTab.Controls, "Mouse & Camera", SettingTier.Essential, "Confine Mouse Cursor to Window",
                "Locks the cursor inside the game window during active gameplay.",
                Order: 30),
            ["camera_invert_x"] = new(
                SettingsTab.Controls, "Mouse & Camera", SettingTier.Essential, "Invert Camera Horizontal (X-Axis)",
                Order: 50),

            ["controller_vibration"] = new(
                SettingsTab.Controls, "Controller & Prompts", SettingTier.Essential, "Controller Rumble / Vibration",
                Order: 110),
            [Refii.Game.GameInput.VibrationStrengthKey] = new(
                SettingsTab.Controls, "Controller & Prompts", SettingTier.Essential, "Vibration Strength",
                "Vibration intensity percentage on a controller or handheld device.",
                new NumericRange(0, 100, 5, "%"), Order: 111),
            ["glyph_style"] = new(
                SettingsTab.Controls, "Controller & Prompts", SettingTier.Essential, "Button Prompt Style",
                "Auto-detects Xbox, PlayStation, or Switch controllers, or locks one icon set.",
                Order: 120),

            [Refii.AndroidRuntime.AndroidQuickSettings.TouchOpacityKey] = new(
                SettingsTab.Controls, "Touch Controls", SettingTier.Essential, "Touch Controls Opacity",
                "How transparent the on-screen touch controls appear.",
                new NumericRange(0.1, 1.0, 0.1), Order: 150),
            [Refii.AndroidRuntime.AndroidQuickSettings.HideTouchControlsKey] = new(
                SettingsTab.Controls, "Touch Controls", SettingTier.Essential, "Hide Touch Controls",
                "Hides the on-screen touch controls overlay.",
                Order: 155),

            // Controls — Advanced
            ["glyph_pack"] = new(
                SettingsTab.Controls, "Custom Prompts", SettingTier.Advanced, "Custom Button Glyph Pack Folder",
                Order: 350),

            // ==================== DEBUG & PROFILING TAB ====================
            ["tracy"] = new(
                SettingsTab.Developer, "Profiling & Frame Capture", SettingTier.Essential, "Tracy Frame Profiler",
                "Enables live CPU/GPU telemetry zones for attachment with the Tracy profiler.",
                Order: 10),
            ["tracy_advanced"] = new(
                SettingsTab.Developer, "Profiling & Frame Capture", SettingTier.Essential, "Tracy Call-Stack Sampling",
                "Enables high-detail call-stack sampling inside Tracy captures.",
                Order: 15),
            ["gpu_profile"] = new(
                SettingsTab.Developer, "Profiling & Frame Capture", SettingTier.Essential, "Log Per-Pass GPU Timings",
                Order: 20),
            ["hitch_log_ms"] = new(
                SettingsTab.Developer, "Profiling & Frame Capture", SettingTier.Essential, "Frame Hitch Warning Threshold",
                null, new NumericRange(0, 500, 10, " ms", "Off"), Order: 25),
            ["renderdoc"] = new(
                SettingsTab.Developer, "Profiling & Frame Capture", SettingTier.Essential, "Arm RenderDoc Capture Layer (F12)",
                Order: 30),
            ["renderdoc_path"] = new(
                SettingsTab.Developer, "Profiling & Frame Capture", SettingTier.Essential, "RenderDoc Installation Path",
                Order: 35),

            ["developer_menu_enabled"] = new(
                SettingsTab.Developer, "Debug Overlays & Inspection", SettingTier.Essential, "In-Game Developer Menu (F6)",
                Order: 50),
            ["lighting_debug_view"] = new(
                SettingsTab.Developer, "Debug Overlays & Inspection", SettingTier.Essential, "Lighting Term Debug View",
                Order: 55),
            ["debug_channel"] = new(
                SettingsTab.Developer, "Debug Overlays & Inspection", SettingTier.Essential, "Loopback Debug Channel",
                Order: 60),
            ["postfx_dump_period"] = new(
                SettingsTab.Developer, "Debug Overlays & Inspection", SettingTier.Essential, "Post-FX Histogram Log Interval",
                Order: 65),
            ["postfx_flicker_trap"] = new(
                SettingsTab.Developer, "Debug Overlays & Inspection", SettingTier.Essential, "Luminance Jump Flicker Trap",
                Order: 70),
            ["fx_live_report"] = new(
                SettingsTab.Developer, "Debug Overlays & Inspection", SettingTier.Essential, "Periodic Live Particle Census Log",
                Order: 75),

            ["log_level"] = new(
                SettingsTab.Developer, "Logging & Trace Diagnostics", SettingTier.Essential, "Runtime Log Verbosity",
                Order: 110),
            ["log_verbose"] = new(
                SettingsTab.Developer, "Logging & Trace Diagnostics", SettingTier.Essential, "Verbose Trace Logging",
                Order: 115),
            ["log_noisy"] = new(
                SettingsTab.Developer, "Logging & Trace Diagnostics", SettingTier.Essential, "High-Frequency Noisy Logs",
                Order: 120),
            ["lua_trace_script_loads"] = new(
                SettingsTab.Developer, "Logging & Trace Diagnostics", SettingTier.Essential, "Trace Lua Script Loads",
                Order: 125),
            ["vfs_trace_loose_assets"] = new(
                SettingsTab.Developer, "Logging & Trace Diagnostics", SettingTier.Essential, "Trace Loose Asset Overrides",
                Order: 130),
            ["vfs_trace_vfs"] = new(
                SettingsTab.Developer, "Logging & Trace Diagnostics", SettingTier.Essential, "Trace VFS & Bank Streams",
                Order: 135),
            ["xam_trace_msgs"] = new(
                SettingsTab.Developer, "Logging & Trace Diagnostics", SettingTier.Essential, "Trace XAM App Messages",
                Order: 140),

            // Debug — Advanced
            ["log_file"] = new(
                SettingsTab.Developer, "Log File & Rotation", SettingTier.Advanced, "Custom Log File Path",
                Order: 180),
            ["log_flush_interval"] = new(
                SettingsTab.Developer, "Log File & Rotation", SettingTier.Advanced, "Periodic Log Flush Interval",
                null, new NumericRange(0, 60, 1, " s", "Default"), Order: 185),
            ["log_max_file_size_mb"] = new(
                SettingsTab.Developer, "Log File & Rotation", SettingTier.Advanced, "Max Log File Size",
                null, new NumericRange(1, 100, 1, " MB"), Order: 190),
            ["log_max_files"] = new(
                SettingsTab.Developer, "Log File & Rotation", SettingTier.Advanced, "Rotated Log Files Kept",
                null, new NumericRange(1, 100, 1), Order: 195),

            ["shader_warmup_enabled"] = new(
                SettingsTab.Developer, "Engine & Streaming Internals", SettingTier.Advanced, "Startup Shader Pipeline Warmup",
                Order: 210),
            ["gc_heaps"] = new(
                SettingsTab.Developer, "Engine & Streaming Internals", SettingTier.Advanced, ".NET GC Worker Heaps",
                null, new NumericRange(0, 16, 1, "", "Single-Threaded"), Order: 220),
            ["far_rig_pose_hz"] = new(
                SettingsTab.Developer, "Engine & Streaming Internals", SettingTier.Advanced, "Distant Character Pose Rate",
                null, new NumericRange(0, 30, 0.5, " Hz", "Default"), Order: 260),
            ["far_rig_pose_spread"] = new(
                SettingsTab.Developer, "Engine & Streaming Internals", SettingTier.Advanced, "Stagger Distant Character Poses",
                Order: 265),
            ["loh_compaction_defer_seconds"] = new(
                SettingsTab.Developer, "Engine & Streaming Internals", SettingTier.Advanced, "Deferred LOH Compaction Delay",
                null, new NumericRange(0, 120, 5, " s", "Immediate on Load"), Order: 270),
            ["hero_texture_sources_mb"] = new(
                SettingsTab.Developer, "Engine & Streaming Internals", SettingTier.Advanced, "Hero Morph Texture Cache Cap",
                null, new NumericRange(0, 2048, 64, " MB", "Unlimited"), Order: 280),
            ["anim_collapse_constant_tracks"] = new(
                SettingsTab.Developer, "Engine & Streaming Internals", SettingTier.Advanced, "Collapse Constant Animation Tracks",
                Order: 290),
            ["fx_no_depth_reads"] = new(
                SettingsTab.Developer, "Engine & Streaming Internals", SettingTier.Advanced, "Skip Soft-Edge Depth Reads in FX",
                Order: 310),
            ["sky_radiance_lean"] = new(
                SettingsTab.Developer, "Engine & Streaming Internals", SettingTier.Advanced, "Lean Sky Radiance Reflection Map",
                Order: 320),
        };

    private static readonly Dictionary<string, NumericRange> LightingRanges =
        new(StringComparer.Ordinal)
        {
            ["placed_light_range"] = new(20.0, 150.0, 5.0, " m", AllowGreater: true),
            ["placed_shadow_range"] = new(2.0, 100.0, 5.0, " m", AllowGreater: true),
            ["baked_light_range"] = new(20.0, 500.0, 5.0, " m", AllowGreater: true),
            ["baked_shadow_range"] = new(0.0, 300.0, 5.0, " m", "Off", AllowGreater: true),
            ["sun_shadow_distance"] = new(0.0, 600.0, 25.0, " m", "Off", AllowGreater: true),
            ["sun_shadow_reach_scale"] = new(0.2, 3.0, 0.05, "x"),
            ["placed_light_limit"] = new(0, 64, 1, "", "All", AllowGreater: true),
            ["placed_light_scale"] = new(0.2, 3.0, 0.05, "x"),
            ["placed_light_reach_scale"] = new(0.25, 3.0, 0.05, "x"),
            ["building_interior_ambient_scale"] = new(0.0, 2.0, 0.05, "x"),
            ["building_interior_light_scale"] = new(0.0, 3.0, 0.05, "x"),
            ["building_interior_reach_scale"] = new(0.25, 3.0, 0.05, "x"),
            ["floating_light_softness"] = new(0.0, 2.0, 0.05),
            ["ambient_light_scale"] = new(0.2, 3.0, 0.1, "x"),
            ["modern_dark_lift"] = new(1.0, 16.0, 0.5),
            ["interior_ambient_scale"] = new(0.1, 4.0, 0.1, "x"),
            ["interior_ambient_neutral"] = new(0.0, 1.0, 0.05),
            ["interior_dark_lift"] = new(0.25, 8.0, 0.05),
            ["fx_additive_gain"] = new(0.2, 3.0, 0.1, "x"),
            ["baked_light_weight"] = new(0.0, 1.5, 0.05),
            ["baked_ao_strength"] = new(0.0, 2.0, 0.05),
            ["ao_light_affect"] = new(0.0, 1.0, 0.05),
            ["outdoor_fog_scale"] = new(0.0, 4.0, 0.05, "", "Off"),
            ["volumetric_close_range"] = new(0.0, 50.0, 2.0, " m", "Off"),
            ["volumetric_mid_range"] = new(0.0, 120.0, 5.0, " m", "Off"),
            ["volumetric_far_range"] = new(0.0, 200.0, 5.0, " m", "Off"),
            ["volumetric_shaft_limit"] = new(0, 16, 1, "", "Off"),
            ["volumetric_far_shaft_limit"] = new(0, 64, 4, "", "Off"),
            ["interior_fog_scale"] = new(0.0, 4.0, 0.05, "", "Off"),
            ["outdoor_volumetric_shaft_scale"] = new(0.0, 4.0, 0.05, "", "Off"),
            ["interior_volumetric_shaft_scale"] = new(0.0, 4.0, 0.05, "", "Off"),
            ["hdr_reference_nits"] = new(0, 500, 10, " nits", "OS Default"),
            ["hdr_peak_nits"] = new(0, 4000, 50, " nits", "Auto"),
        };

    /// <summary>
    /// Returns the bounded numeric slider range for <paramref name="definition"/>, including
    /// lighting modal dials surfaced in the in-game F6 Settings tab.
    /// </summary>
    public static NumericRange? NumericRangeOf(RuntimeCVarDefinition definition) =>
        Classify(definition).Range ??
        (LightingRanges.TryGetValue(definition.Name, out NumericRange range) ? range : null);
}
