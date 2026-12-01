using System;
using System.Collections.Generic;
using System.Text.RegularExpressions;
using Godot;
using Refii.Core;
using Refii.Renderer.Mobile;

namespace Refii.Models;

/// <summary>
/// <c>lite_fog_trims</c>: exact trims of lean atmosphere evaluation (<c>fable_atmosphere.gdshaderinc</c>),
/// composed into Lite/UltraLow builds (<see cref="Engine_ShaderVariant"/>).
/// </summary>
public static class Engine_FogTrims
{
    public const string Key = "lite_fog_trims";
    public const string NoVolumetricCancelDefine = "FABLE_LITE_FOG_NO_VOLUMETRIC_CANCEL";
    public const string UnitScaleDefine = "FABLE_LITE_FOG_UNIT_SCALE";

    public static bool Wanted(IReadOnlyDictionary<string, string> values) => Engine_RefiiConfig.Bool(values, Key, true);

    public static bool CancelAlwaysZero(bool modernModel, bool nearFogKept, bool rendererDrawsVolumetricFog) =>
        !modernModel || MobileNearFog.Published(1f, nearFogKept, rendererDrawsVolumetricFog) == 0f;

    public static string[] DefinesFor(bool on, bool modernModel, bool nearFogKept, bool rendererDrawsVolumetricFog, float outdoorFogScale)
    {
        if (!on)
        {
            return Array.Empty<string>();
        }

        var defines = new List<string>(2);
        if (CancelAlwaysZero(modernModel, nearFogKept, rendererDrawsVolumetricFog))
        {
            defines.Add(NoVolumetricCancelDefine);
        }

        if (!modernModel && outdoorFogScale == 1f)
        {
            defines.Add(UnitScaleDefine);
        }

        return defines.ToArray();
    }

    private static readonly Lazy<string[]> Chosen = new(() =>
    {
        if (Engine_AppRoot.IsTestHost)
        {
            return Array.Empty<string>();
        }

        try
        {
            IReadOnlyDictionary<string, string> values = Engine_RefiiConfig.Read(out _);
            string[] defines = DefinesFor(
                Wanted(values),
                Refii.Lighting.Engine_LightingFrame.ModernModel,
                Engine_RefiiConfig.Bool(values, MobileNearFog.Key, true),
                MobileNearFog.DrawsVolumetricFog(RenderingServer.GetCurrentRenderingMethod()),
                Refii.Lighting.Engine_LightingFrame.OutdoorFogScale);
            if (defines.Length != 0)
            {
                GD.Print($"[shader] {Key}: {string.Join(", ", defines)} (relaunch to change)");
            }

            return defines;
        }
        catch (Exception)
        {
            return Array.Empty<string>();
        }
    }, System.Threading.LazyThreadSafetyMode.ExecutionAndPublication);

    public static string[] Defines() => Chosen.Value;
}

/// <summary>
/// Varying trimming, <c>COLOR</c> packing, per-pixel world reconstruction, terrain view-frame
/// reconstruction, and <c>mediump</c> varyings (<c>fable_varyings_lite.gdshaderinc</c>).
/// </summary>
public static class Engine_LeanVaryings
{
    public const string TrimKey = "lite_trim_varyings";
    public const string PackKey = "lite_pack_varyings";
    public const string FragmentWorldKey = "lite_fragment_world";
    public const string TerrainViewFrameKey = "lite_terrain_view_frame";
    public const string MediumpKey = "lite_mediump_varyings";
    public const string PropFragmentWorldKey = "lite_prop_fragment_world";
    public const string PackLightmapUvKey = "lite_pack_lightmap_uv";

    public const string TrimDefine = "FABLE_LITE_TRIM_VARYINGS";
    public const string PackDefine = "FABLE_LITE_PACK_VARYINGS";
    public const string FragmentWorldDefine = "FABLE_LITE_FRAGMENT_WORLD";
    public const string TerrainViewFrameDefine = "FABLE_LITE_TERRAIN_VIEW_FRAME";
    public const string MediumpDefine = "FABLE_LITE_MEDIUMP_VARYINGS";
    public const string PropFragmentWorldDefine = "FABLE_LITE_PROP_FRAGMENT_WORLD";
    public const string PackLightmapUvDefine = "FABLE_LITE_PACK_LIGHTMAP_UV";

    public readonly record struct Levers(bool Trim, bool Pack, bool FragmentWorld, bool TerrainViewFrame, bool Mediump,
        bool PropFragmentWorld = false, bool PackLightmapUv = false);

    public static readonly Levers Defaults = new(true, true, false, false, false, false, false);

    public static Levers Wanted(IReadOnlyDictionary<string, string> values) => new(
        Engine_RefiiConfig.Bool(values, TrimKey, Defaults.Trim),
        Engine_RefiiConfig.Bool(values, PackKey, Defaults.Pack),
        Engine_RefiiConfig.Bool(values, FragmentWorldKey, Defaults.FragmentWorld),
        Engine_RefiiConfig.Bool(values, TerrainViewFrameKey, Defaults.TerrainViewFrame),
        Engine_RefiiConfig.Bool(values, MediumpKey, Defaults.Mediump),
        Engine_RefiiConfig.Bool(values, PropFragmentWorldKey, Defaults.PropFragmentWorld),
        Engine_RefiiConfig.Bool(values, PackLightmapUvKey, Defaults.PackLightmapUv));

    public static string[] DefinesFor(Levers levers)
    {
        var defines = new List<string>(7);
        if (levers.Trim) defines.Add(TrimDefine);
        if (levers.Pack) defines.Add(PackDefine);
        if (levers.FragmentWorld) defines.Add(FragmentWorldDefine);
        if (levers.TerrainViewFrame) defines.Add(TerrainViewFrameDefine);
        if (levers.Mediump) defines.Add(MediumpDefine);
        if (levers.PropFragmentWorld && !levers.FragmentWorld) defines.Add(PropFragmentWorldDefine);
        if (levers.PackLightmapUv && levers.Pack) defines.Add(PackLightmapUvDefine);
        return defines.ToArray();
    }

    private static readonly Lazy<Levers> Chosen = new(() =>
    {
        if (Engine_AppRoot.IsTestHost)
        {
            return default;
        }

        try
        {
            return Wanted(Engine_RefiiConfig.Read(out _));
        }
        catch (Exception)
        {
            return default;
        }
    }, System.Threading.LazyThreadSafetyMode.ExecutionAndPublication);

    public static Levers On => Chosen.Value;

    public static string[] Defines() => DefinesFor(On);
}

/// <summary>
/// <c>lite_ground_ao</c> and <c>lite_ground_ao_gather</c>: how modern lighting's ground-contact
/// shadow is fetched (<c>fable_ground_ao_lite.gdshaderinc</c>).
/// </summary>
public static class Engine_GroundShading
{
    public const string Key = "lite_ground_ao";

    public const string Full = "full";
    public const string Near = "near";
    public const string Fast = "fast";
    public const string Fastest = "fastest";
    public const string Off = "off";
    public const string Default = Near;

    public const string NearDefine = "FABLE_LITE_NEAR_GROUND_AO";
    public const string VertexDefine = "FABLE_LITE_VERTEX_GROUND_AO";
    public const string VertexTerrainDefine = "FABLE_LITE_VERTEX_TERRAIN_AO";
    public const string NoPropDefine = "FABLE_LITE_NO_PROP_GROUND_AO";
    public const string NoTerrainDefine = "FABLE_LITE_NO_TERRAIN_GROUND_AO";

    public const string GatherKey = "lite_ground_ao_gather";
    public const string GatherDefine = "FABLE_LITE_GROUND_AO_GATHER";

    public static string Parse(string value) => value.Trim().Trim('"').ToLowerInvariant() switch
    {
        Full => Full,
        Fast => Fast,
        Fastest => Fastest,
        Off => Off,
        _ => Default,
    };

    public static string Level(IReadOnlyDictionary<string, string> values) =>
        Parse(Engine_RefiiConfig.String(values, Key, Engine_ShaderVariant.UltraLow ? Fastest : Default));

    public static bool GatherWanted(IReadOnlyDictionary<string, string> values) =>
        Engine_RefiiConfig.Bool(values, GatherKey, true);

    public static string[] Defines(string level, bool aoCompiled, bool gather = false)
    {
        if (!aoCompiled)
        {
            return Array.Empty<string>();
        }

        var defines = new List<string>();
        switch (Parse(level))
        {
            case Near:
                defines.Add(NearDefine);
                break;
            case Fast:
                defines.Add(VertexDefine);
                break;
            case Fastest:
                defines.Add(VertexDefine);
                defines.Add(VertexTerrainDefine);
                break;
            case Off:
                defines.Add(NoPropDefine);
                defines.Add(NoTerrainDefine);
                break;
        }

        if (gather && defines.Count > 0 && !defines.Contains(NoPropDefine))
        {
            defines.Add(GatherDefine);
        }

        return defines.ToArray();
    }

    private static readonly Lazy<string[]> Chosen = new(() =>
    {
        if (Engine_AppRoot.IsTestHost)
        {
            return Array.Empty<string>();
        }

        try
        {
            IReadOnlyDictionary<string, string> values = Engine_RefiiConfig.Read(out _);
            bool compiled = !Engine_ShaderVariant.NoBakedAoFor(
                Refii.Lighting.Engine_LevelAmbientOcclusion.BakedAoEnabled,
                Refii.Lighting.Engine_LightingFrame.ModernModel,
                Engine_ShaderVariant.FableNoBakedAoOn);
            return Defines(Level(values), compiled, GatherWanted(values));
        }
        catch (Exception)
        {
            return Array.Empty<string>();
        }
    }, System.Threading.LazyThreadSafetyMode.ExecutionAndPublication);

    public static IEnumerable<string> ProcessDefines() => Chosen.Value;
}

/// <summary>Skinned-character lite specialisations (<c>android_character_*</c>).</summary>
public static class Engine_CharacterShading
{
    public const string LiteKey = "android_character_lite";
    public const string NormalMapsKey = "android_character_normal_maps";
    public const string FragmentWorldKey = "android_character_fragment_world";
    public const string GroundAoKey = "android_character_ground_ao";

    public const string Define = "FABLE_SPEC_CHARACTER";
    public const string GroundFromOriginDefine = "FABLE_SPEC_GROUND_FROM_ORIGIN";
    public const string BakeNoneDefine = "FABLE_SPEC_BAKE_NONE";

    public enum GroundAo
    {
        Near,
        Origin,
        Off,
    }

    public readonly record struct Levers(bool Lite, bool FastNormalMaps, bool FragmentWorld, GroundAo Ground)
    {
        public bool Any => Lite || FastNormalMaps || FragmentWorld || Ground != GroundAo.Near;
    }

    public static readonly Levers Defaults = new(false, false, false, GroundAo.Near);

    public readonly record struct Process(bool NoTangentFrame, bool PropFragmentWorld, bool NearGroundAo, bool GroundAoLive);

    public static GroundAo ParseGround(string value) => value.Trim().Trim('"').ToLowerInvariant() switch
    {
        "origin" => GroundAo.Origin,
        "off" => GroundAo.Off,
        _ => GroundAo.Near,
    };

    public static Levers Wanted(IReadOnlyDictionary<string, string> values) => new(
        Engine_RefiiConfig.Bool(values, LiteKey, Defaults.Lite),
        Engine_RefiiConfig.String(values, NormalMapsKey, "full").Trim().Trim('"').Equals("fast", StringComparison.OrdinalIgnoreCase),
        Engine_RefiiConfig.Bool(values, FragmentWorldKey, Defaults.FragmentWorld),
        ParseGround(Engine_RefiiConfig.String(values, GroundAoKey, "near")));

    public static bool Decide(Levers levers, uint skinnedParts) => levers.Any && skinnedParts != 0;

    public static string[] DefinesFor(Levers levers, bool modernBuild, Process process)
    {
        var defines = new List<string>(5);
        if (levers.Lite)
        {
            defines.Add(Define);
            if (modernBuild) defines.Add(BakeNoneDefine);
        }

        if (levers.FastNormalMaps && !process.NoTangentFrame) defines.Add("FABLE_LITE_NM_DERIV");
        if (levers.FragmentWorld && !process.PropFragmentWorld) defines.Add(Engine_LeanVaryings.PropFragmentWorldDefine);
        if (levers.Ground == GroundAo.Origin && process.NearGroundAo) defines.Add(GroundFromOriginDefine);
        if (levers.Ground == GroundAo.Off && process.GroundAoLive) defines.Add(Engine_GroundShading.NoPropDefine);
        return defines.ToArray();
    }

    public static Engine_ShaderSpecialisation.FoldScope FoldScopeFor(
        Engine_ShaderSpecialisation.FoldScope process, Levers levers) =>
        levers.Lite && process == Engine_ShaderSpecialisation.FoldScope.Off
            ? Engine_ShaderSpecialisation.FoldScope.Const
            : process;

    private static readonly Lazy<Levers> Chosen = new(Read, System.Threading.LazyThreadSafetyMode.ExecutionAndPublication);

    public static Levers On => Chosen.Value;

    public static bool For(MdlInfo? info) => Decide(On, info?.SkinnedCount ?? 0);

    public static string[] Defines(string path) =>
        DefinesFor(On, Engine_ShaderVariant.FoldsAmbient(path), ProcessNow());

    private static Process ProcessNow()
    {
        var ground = new HashSet<string>(Engine_GroundShading.ProcessDefines(), StringComparer.Ordinal);
        Engine_LeanVaryings.Levers varyings = Engine_LeanVaryings.On;
        return new Process(
            NoTangentFrame: Engine_ShaderVariant.NormalMapsOn != Engine_ShaderVariant.NormalMapPath.Full &&
                Engine_ShaderVariant.NormalMapsOn != Engine_ShaderVariant.NormalMapPath.Direct,
            PropFragmentWorld: varyings.PropFragmentWorld || varyings.FragmentWorld,
            NearGroundAo: ground.Contains(Engine_GroundShading.NearDefine),
            GroundAoLive: (ground.Contains(Engine_GroundShading.NearDefine) || ground.Contains(Engine_GroundShading.VertexDefine)) &&
                !ground.Contains(Engine_GroundShading.NoPropDefine));
    }

    private static Levers Read()
    {
        if (Engine_AppRoot.IsTestHost || !Engine_ShaderVariant.Lite)
        {
            return Defaults;
        }

        Levers levers;
        try
        {
            levers = Wanted(Engine_RefiiConfig.Read(out _));
        }
        catch (Exception)
        {
            levers = Defaults;
        }

        if (levers.Any)
        {
            GD.Print($"[material] character builds: {LiteKey}={levers.Lite}, {NormalMapsKey}={(levers.FastNormalMaps ? "fast" : "full")}, " +
                $"{FragmentWorldKey}={levers.FragmentWorld}, {GroundAoKey}={levers.Ground.ToString().ToLowerInvariant()} (relaunch to change)");
        }

        return levers;
    }
}

/// <summary><c>android_character_cull_back</c>: skinned character cutout/translucent back-face culling.</summary>
public static class Engine_CharacterCull
{
    public const string Key = "android_character_cull_back";
    public const string Define = "FABLE_SPEC_CULL_BACK";

    private static readonly Regex RenderMode = new(@"(?m)^(\s*render_mode\s+[^;]*);", RegexOptions.CultureInvariant);
    private static readonly Regex TwoSided = new(@"\bcull_disabled\b", RegexOptions.CultureInvariant);

    public static bool Wanted(IReadOnlyDictionary<string, string> values) => Engine_RefiiConfig.Bool(values, Key, false);

    public static bool Decide(bool on, uint skinnedParts) => on && skinnedParts != 0;

    public static string CullBack(string code)
    {
        Match mode = RenderMode.Match(code);
        if (!mode.Success || !TwoSided.IsMatch(mode.Groups[1].Value))
        {
            return code;
        }

        string culled = TwoSided.Replace(mode.Groups[1].Value, "cull_back", 1);
        return code.Remove(mode.Index, mode.Length).Insert(mode.Index, culled + ";");
    }

    public static bool IsTwoSided(string code)
    {
        Match mode = RenderMode.Match(code);
        return mode.Success && TwoSided.IsMatch(mode.Groups[1].Value);
    }

    private static readonly Lazy<bool> Chosen = new(Read, System.Threading.LazyThreadSafetyMode.ExecutionAndPublication);

    public static bool On => Chosen.Value;

    public static bool For(MdlInfo? info) => Decide(On, info?.SkinnedCount ?? 0);

    private static bool Read()
    {
        if (Engine_AppRoot.IsTestHost || !Engine_ShaderVariant.Lite)
        {
            return false;
        }

        bool on;
        try
        {
            on = Wanted(Engine_RefiiConfig.Read(out _));
        }
        catch (Exception)
        {
            on = false;
        }

        GD.Print($"[material] {Key}={on}: characters' cutout and translucent surfaces draw " +
            (on ? "front faces only (relaunch to change)" : "both sides"));
        return on;
    }
}

/// <summary><c>lite_flat_leaves</c>: lite tree builds drawn <c>unshaded</c> with flat sun lighting.</summary>
public static class Engine_FlatLeaves
{
    public const string Key = "lite_flat_leaves";
    public const string Define = "FABLE_LITE_FLAT_LEAVES";

    private static readonly Regex RenderMode = new(@"(?m)^(\s*render_mode\s+)([^;]*);", RegexOptions.CultureInvariant);

    private static readonly Lazy<bool> Chosen = new(() =>
    {
        if (Engine_AppRoot.IsTestHost || !Engine_ShaderVariant.Lite)
        {
            return false;
        }

        try
        {
            return Engine_RefiiConfig.Bool(Engine_RefiiConfig.Read(out _), Key, Engine_ShaderVariant.UltraLow);
        }
        catch (Exception)
        {
            return false;
        }
    });

    public static bool On => Chosen.Value;

    public static bool IsTreeBuild(string path) =>
        path.Contains("/standard_material_tree_lite", StringComparison.Ordinal);

    public static string Compose(string code, string path) => Compose(code, path, On);

    public static string Compose(string code, string path, bool on)
    {
        if (!on || !IsTreeBuild(path) || code.Contains("#define " + Define + "\n", StringComparison.Ordinal))
        {
            return code;
        }

        string text = Refii.Fx.Engine_FxDepthReads.Compose(code, Define);
        Match mode = RenderMode.Match(text);
        if (!mode.Success)
        {
            return text;
        }

        string words = mode.Groups[2].Value.TrimEnd();
        return text.Remove(mode.Index, mode.Length).Insert(mode.Index, mode.Groups[1].Value + words + ", unshaded;");
    }
}

/// <summary><c>lite_flat_cutouts</c>, <c>lite_flat_swaying_plants</c>, and <c>debug_cutouts</c>.</summary>
public static class Engine_FlatCutouts
{
    public const string Key = "lite_flat_cutouts";
    public const string Define = "FABLE_LITE_FLAT_CUTOUT";
    public const string SwayingKey = "lite_flat_swaying_plants";
    public const string DebugKey = "debug_cutouts";

    private static readonly Lazy<bool> Chosen = new(() =>
    {
        if (Engine_AppRoot.IsTestHost || !Engine_ShaderVariant.Lite)
        {
            return false;
        }

        try
        {
            return Engine_RefiiConfig.Bool(Engine_RefiiConfig.Read(out _), Key, Engine_ShaderVariant.UltraLow);
        }
        catch (Exception)
        {
            return false;
        }
    });

    public static bool On => Chosen.Value;

    public static bool Marks(string path, bool cutout, bool blended, bool grass, bool character) =>
        Marks(path, cutout, blended, grass, character, On);

    public static bool Marks(string path, bool cutout, bool blended, bool grass, bool character, bool on) =>
        on && cutout && !blended && !grass && !character && Engine_VertexLitProps.IsPropBuild(path);

    private static readonly Lazy<bool> SwayingChosen = new(() =>
    {
        if (Engine_AppRoot.IsTestHost || !Engine_ShaderVariant.Lite)
        {
            return false;
        }

        try
        {
            return Engine_RefiiConfig.Bool(Engine_RefiiConfig.Read(out _), SwayingKey, false);
        }
        catch (Exception)
        {
            return false;
        }
    });

    public static bool SwayingOn => SwayingChosen.Value;

    public static bool MarksSwaying(string path, bool cutout, bool blended, bool grass, bool character, bool on) =>
        on && (cutout || grass) && !blended && !character && IsWindBuild(path);

    public static bool IsWindBuild(string path) =>
        Engine_ShaderVariant.IsBuild(path) &&
        Engine_ShaderVariant.FullPathOf(path) == Engine_ShaderFamily.StandardWindPath;

    public enum DebugMode
    {
        Off,
        Opaque,
        DepthOnly,
        Hidden,
    }

    public static string[] DebugDefines(DebugMode mode) => mode switch
    {
        DebugMode.Opaque => new[] { "FABLE_DEBUG_CUTOUTS_OPAQUE" },
        DebugMode.DepthOnly => new[] { "FABLE_DEBUG_CUTOUTS_DEPTH_ONLY" },
        DebugMode.Hidden => new[] { "FABLE_DEBUG_CUTOUTS_HIDDEN" },
        _ => Array.Empty<string>(),
    };

    public static DebugMode DebugWanted(IReadOnlyDictionary<string, string> values) =>
        Engine_RefiiConfig.String(values, DebugKey, "off").Trim().Trim('"').ToLowerInvariant() switch
        {
            "opaque" => DebugMode.Opaque,
            "depth_only" => DebugMode.DepthOnly,
            "hidden" => DebugMode.Hidden,
            _ => DebugMode.Off,
        };

    private static readonly Lazy<DebugMode> DebugChosen = new(() =>
    {
        if (Engine_AppRoot.IsTestHost)
        {
            return DebugMode.Off;
        }

        try
        {
            DebugMode mode = DebugWanted(Engine_RefiiConfig.Read(out _));
            if (mode != DebugMode.Off)
            {
                GD.Print($"[material] {DebugKey}={mode}: cut-out builds changed for testing (relaunch to change)");
            }

            return mode;
        }
        catch (Exception)
        {
            return DebugMode.Off;
        }
    }, System.Threading.LazyThreadSafetyMode.ExecutionAndPublication);

    public static DebugMode DebugOn => DebugChosen.Value;

    public static string ComposeDebug(string code, string path, DebugMode mode) =>
        mode == DebugMode.DepthOnly && Engine_MobileOpaqueOrder.Discards(Engine_ShaderVariant.FullPathOf(path))
            ? Engine_ShaderSpecialisation.WithRenderMode(code, "unshaded")
            : code;

    public static string Compose(string code, IReadOnlyList<string> defines)
    {
        foreach (string define in defines)
        {
            if (define == Define)
            {
                string text = code.Contains("#define " + Engine_FlatLeaves.Define + "\n", StringComparison.Ordinal)
                    ? code
                    : Refii.Fx.Engine_FxDepthReads.Compose(code, Engine_FlatLeaves.Define);
                return Engine_ShaderSpecialisation.WithRenderMode(text, "unshaded");
            }
        }

        return code;
    }
}

/// <summary><c>lite_vertex_lit_props</c> and <c>lite_vertex_lit_no_specular</c>.</summary>
public static class Engine_VertexLitProps
{
    public const string Key = "lite_vertex_lit_props";
    public const string RenderModeWord = "vertex_lighting";
    public const string Define = "FABLE_LITE_VERTEX_LIT_PROP";

    private static readonly Lazy<bool> Chosen = new(() =>
    {
        if (Engine_AppRoot.IsTestHost || !Engine_ShaderVariant.Lite || !Engine_ShaderVariant.NoStaticShadowsOn)
        {
            return false;
        }

        try
        {
            return Engine_RefiiConfig.Bool(Engine_RefiiConfig.Read(out _), Key, Engine_ShaderVariant.UltraLow);
        }
        catch (Exception)
        {
            return false;
        }
    });

    public static bool On => Chosen.Value;

    public const string NoSpecularKey = "lite_vertex_lit_no_specular";
    public const string NoSpecularDefine = "FABLE_LITE_VERTEX_LIT_NO_SPEC";

    private static readonly Lazy<bool> NoSpecularChosen = new(() =>
    {
        if (Engine_AppRoot.IsTestHost || !Engine_ShaderVariant.Lite || !Engine_ShaderVariant.NoStaticShadowsOn)
        {
            return false;
        }

        try
        {
            return Engine_RefiiConfig.Bool(Engine_RefiiConfig.Read(out _), NoSpecularKey, Engine_ShaderVariant.UltraLow);
        }
        catch (Exception)
        {
            return false;
        }
    });

    public static bool NoSpecularOn => NoSpecularChosen.Value;

    public static bool IsPropBuild(string path)
    {
        int slash = path.LastIndexOf('/');
        string name = slash < 0 ? path : path[(slash + 1)..];
        return path.Contains("/material/lite/", StringComparison.Ordinal)
            && (name.StartsWith("standard_material_lite", StringComparison.Ordinal)
                || name.StartsWith("standard_material_culled_lite", StringComparison.Ordinal));
    }

    public static bool Marks(string path, bool foliage, bool grass, bool character) =>
        Marks(path, foliage, grass, character, On);

    public static bool Marks(string path, bool foliage, bool grass, bool character, bool on) =>
        on && !foliage && !grass && !character && IsPropBuild(path);

    public static string Compose(string code, IReadOnlyList<string> defines)
    {
        bool lit = false, noSpecular = false;
        foreach (string define in defines)
        {
            lit |= define == Define;
            noSpecular |= define == NoSpecularDefine;
        }

        if (lit)
        {
            code = Engine_ShaderSpecialisation.WithRenderMode(code, RenderModeWord);
            if (noSpecular)
            {
                code = Engine_ShaderSpecialisation.WithRenderMode(code, "specular_disabled");
            }
        }

        return code;
    }
}

/// <summary>
/// <c>android_translucent_single_pass</c>: a character's translucent surface (diffuse header flag 0x80:
/// hair cards, lace, veils) drawn in one alpha-tested pass instead of the title's two.
/// </summary>
public static class Engine_TranslucentPass
{
    public const string Key = "android_translucent_single_pass";

    public static bool Wanted(IReadOnlyDictionary<string, string> values) => Engine_RefiiConfig.Bool(values, Key, false);

    public static bool Decide(bool on, bool translucent, uint skinnedParts) => on && translucent && skinnedParts != 0;

    public static string KeyPart(bool on, uint skinnedParts) => !on ? string.Empty : skinnedParts != 0 ? "c" : "w";

    private static readonly Lazy<bool> On = new(Read, System.Threading.LazyThreadSafetyMode.ExecutionAndPublication);

    private static bool Read()
    {
        if (Engine_AppRoot.IsTestHost)
        {
            return false;
        }

        bool on;
        try
        {
            on = Wanted(Engine_RefiiConfig.Read(out _));
        }
        catch (Exception)
        {
            on = false;
        }

        if (on)
        {
            GD.Print($"[material] {Key}=true: characters' translucent surfaces draw one alpha-tested pass (relaunch to change)");
        }

        return on;
    }

    public static bool SinglePass(bool translucent, MdlInfo? info) =>
        translucent && Decide(On.Value, translucent, info?.SkinnedCount ?? 0);

    public static string KeyPart(MdlInfo info) =>
        KeyPart(On.Value || Engine_CharacterCull.On || Engine_CharacterShading.On.Any ||
            Engine_VertexLitProps.On || Engine_FlatCutouts.On || Engine_FlatCutouts.SwayingOn ||
            Engine_MobileCutoutPrepass.On, info.SkinnedCount);
}
