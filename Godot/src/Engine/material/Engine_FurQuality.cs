using System;
using System.Collections.Generic;
using System.Threading;
using Godot;
using Refii.Core;

namespace Refii.Models;

/// <summary>
/// `android_fur_max_shells`: at most this many layers N for shell fur (the dog, wolves), so N - 1
/// shell passes instead of the title's 15 to 29. 0 keeps the title's rule.
/// </summary>
/// <remarks>
/// <para>WHY. The title's N is clamp((L / d) / (2 tan(fovy / 2)) x 142.857 + 1, 16, 30)
/// (Engine_ModernFur, Engine_ClassicFur). For a dog's fur length that only rises above 16 within
/// about half a metre, so a furred body draws its furred surface 15 more times wherever it is: 15
/// full-shader passes (fur_shell.gdshader), each lit by every light, each with a discard, over the whole coat.</para>
/// <para>WHAT CHANGES. Each shell is h = layer / N of the way out (fur_shell.gdshaderinc), so fewer
/// layers keep the coat's length and spread its slices further apart: the fur reads coarser and
/// more stepped where the coat's edge faces the camera. Live.</para>
/// </remarks>
public static class Engine_FurShells
{
    /// <summary>The refii.toml key; 0 (the title's 16 to 30) unless set.</summary>
    public const string Key = "android_fur_max_shells";

    /// <summary>The fewest layers a cap may ask for: one shell pass.</summary>
    public const int MinLayers = 2;

    private static int _cap = -1;
    private static int _hooked;

    /// <summary>The cap's value from the configuration: 0 off, else at least <see cref="MinLayers"/>. Pure.</summary>
    public static int Wanted(IReadOnlyDictionary<string, string> values)
    {
        int cap = Engine_RefiiConfig.Int(values, Key, 0);
        return cap <= 0 ? 0 : Math.Max(cap, MinLayers);
    }

    /// <summary>The title's layer count <paramref name="layers"/> under <paramref name="cap"/> (0: unchanged). Pure.</summary>
    public static int Cap(int layers, int cap) => cap <= 0 ? layers : Math.Min(layers, Math.Max(cap, MinLayers));

    /// <summary>This process's layer count for a furred instance whose title rule gives <paramref name="layers"/>.</summary>
    public static int Cap(int layers) => Cap(layers, Current);

    /// <summary>The cap in force: 0 when unset.</summary>
    public static int Current
    {
        get
        {
            int cap = Volatile.Read(ref _cap);
            if (cap < 0)
            {
                Reload();
                cap = Volatile.Read(ref _cap);
            }

            return cap;
        }
    }

    private static void Reload()
    {
        if (Engine_AppRoot.IsTestHost)
        {
            Volatile.Write(ref _cap, 0);
            return;
        }

        int cap;
        try
        {
            cap = Wanted(Engine_RefiiConfig.Read(out _));
        }
        catch (Exception)
        {
            cap = 0;
        }

        Volatile.Write(ref _cap, cap);
        if (Interlocked.Exchange(ref _hooked, 1) == 0)
        {
            Engine_RefiiConfig.OnConfigChanged += (name, _) =>
            {
                if (string.Equals(name, Key, StringComparison.OrdinalIgnoreCase))
                {
                    Volatile.Write(ref _cap, -1);
                }
            };
            if (cap > 0)
            {
                GD.Print($"[fur] {Key}={cap}: at most {cap} layers ({cap - 1} shell passes)");
            }
        }
    }
}

/// <summary>
/// `android_fur_shell_lods`: a furred body's shell mesh (Engine_ClassicFur) carries the body
/// surface's own coarser levels, cut to its furred triangles, so every shell pass draws the level
/// the body draws. Off by default.
/// </summary>
/// <remarks>
/// <para>HOW. Each of the body surface's levels, keyed the same, keeps the triangles whose three
/// corners are furred, through the shell's own vertex map (the same `Fur` and `Map` the full shell
/// is cut with, so a level's own vertices join the shell's arrays like any other). The shell node
/// is on the same skeleton and takes the body's lod_bias (Engine_CharacterLevers.Shell), so at a
/// given distance it picks the body's level (its box is the coat's, a fur length larger).</para>
/// </remarks>
public static class Engine_FurShellLods
{
    public const string Key = "android_fur_shell_lods";

    private static readonly Lazy<bool> Chosen = new(Read, LazyThreadSafetyMode.ExecutionAndPublication);
    private static int _levels;

    /// <summary>Whether shells carry their body's levels; read once. Always false when <see cref="Engine_ArrayMeshes.StripSurfaceLods"/> is active.</summary>
    public static bool On => !Engine_ArrayMeshes.StripSurfaceLods && Chosen.Value;

    /// <summary>Shell levels added since start-up.</summary>
    public static int LevelsAdded => Volatile.Read(ref _levels);

    /// <summary>Whether the configuration turns it on.</summary>
    public static bool Wanted(IReadOnlyDictionary<string, string> values) => Engine_RefiiConfig.Bool(values, Key, false);

    private static bool Read()
    {
        if (Engine_AppRoot.IsTestHost)
        {
            return false;
        }

        try
        {
            return Wanted(Engine_RefiiConfig.Read(out _));
        }
        catch (Exception)
        {
            return false;
        }
    }

    /// <summary>
    /// The shell surface's levels, or null when it is off, surface LODs are stripped, or the body surface has none.
    /// Called before the shell's arrays are packed: <paramref name="map"/> may add vertices to them.
    /// </summary>
    public static Godot.Collections.Dictionary? For(
        ArrayMesh source, int surface, Func<int, bool> fur, Func<int, int> map, int shellIndices) =>
        On ? Cut(Engine_MdlMesh.SurfaceLods(source, surface), fur, map, shellIndices) : null;

    /// <summary><see cref="For"/> without the setting. Pure but for what <paramref name="map"/> does.</summary>
    public static Godot.Collections.Dictionary? Cut(
        Godot.Collections.Dictionary? levels, Func<int, bool> fur, Func<int, int> map, int shellIndices)
    {
        if (levels is null || levels.Count == 0)
        {
            return null;
        }

        Godot.Collections.Dictionary? result = null;
        var cut = new List<int>();
        foreach (KeyValuePair<Variant, Variant> level in levels)
        {
            cut.Clear();
            int[] indices = level.Value.AsInt32Array();
            for (int i = 0; i + 2 < indices.Length; i += 3)
            {
                int a = indices[i], b = indices[i + 1], c = indices[i + 2];
                if (!fur(a) || !fur(b) || !fur(c))
                {
                    continue;
                }

                cut.Add(map(a));
                cut.Add(map(b));
                cut.Add(map(c));
            }

            // Godot refuses a level that is not smaller than the surface (mesh_add_surface).
            if (cut.Count < 3 || cut.Count >= shellIndices)
            {
                continue;
            }

            result ??= new Godot.Collections.Dictionary();
            result[level.Key] = cut.ToArray();
            Interlocked.Increment(ref _levels);
        }

        return result;
    }
}

/// <summary>Modern fur rendering quality tiers controlled by the <c>fur_quality</c> CVar.</summary>
public enum FurQualityTier
{
    Low = 0,
    Balanced = 1,
    High = 2,
    Ultra = 3,
}

/// <summary>Shell budget and feature flags for a <see cref="FurQualityTier"/>.</summary>
public readonly record struct FurQualitySpec(
    int MinShells,
    int MaxShells,
    float DensityMultiplier,
    bool EnableClumping,
    bool EnableTuftNormals,
    bool EnableSpringMotion,
    bool EnableWeather,
    bool EnableSelfShadow);

/// <summary>
/// Pure-managed quality tier policy, shell density budgeting, bounded coat reach, and spring
/// inertia math for Modern fur (<see cref="Engine_ModernFur"/>). Safe to exercise headlessly.
/// </summary>
public static class Engine_FurQuality
{
    public const string CVarName = "fur_quality";

    /// <summary>Maximum layer count at <see cref="FurQualityTier.Ultra"/> (37 shell passes).</summary>
    public const int MaxUltraShells = 38;

    /// <summary>Stylized coat plushness multiplier applied to authored <c>.mdl</c> fur length.</summary>
    public const float PlushScale = 1.35f;

    /// <summary>Parses a <c>fur_quality</c> value, returning <paramref name="fallback"/> on unknown tokens.</summary>
    public static FurQualityTier Parse(string? raw, FurQualityTier fallback = FurQualityTier.Balanced)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return fallback;
        }

        return raw.Trim().Trim('"').ToLowerInvariant() switch
        {
            "low" or "0" => FurQualityTier.Low,
            "balanced" or "medium" or "1" => FurQualityTier.Balanced,
            "high" or "2" => FurQualityTier.High,
            "ultra" or "3" => FurQualityTier.Ultra,
            _ => fallback,
        };
    }

    /// <summary>Formats a <see cref="FurQualityTier"/> to its canonical <c>refii.toml</c> string.</summary>
    public static string ToConfigString(FurQualityTier tier) => tier switch
    {
        FurQualityTier.Low => "low",
        FurQualityTier.Balanced => "balanced",
        FurQualityTier.High => "high",
        FurQualityTier.Ultra => "ultra",
        _ => "balanced",
    };

    /// <summary>Resolves the effective fur quality tier from parsed config values and renderer capability.</summary>
    public static FurQualityTier ResolveFromValues(
        IReadOnlyDictionary<string, string>? values,
        bool isMobileRenderer)
    {
        FurQualityTier fallback = isMobileRenderer ? FurQualityTier.Low : FurQualityTier.Balanced;
        return values is not null && values.TryGetValue(CVarName, out string? raw) && raw.Length != 0
            ? Parse(raw, fallback)
            : fallback;
    }

    /// <summary>Returns the shell budget and feature switches for <paramref name="tier"/>.</summary>
    public static FurQualitySpec SpecFor(FurQualityTier tier) => tier switch
    {
        FurQualityTier.Low => new(
            MinShells: 6, MaxShells: 12, DensityMultiplier: 1.50f,
            EnableClumping: false, EnableTuftNormals: false, EnableSpringMotion: false,
            EnableWeather: false, EnableSelfShadow: false),
        FurQualityTier.Balanced => new(
            MinShells: 8, MaxShells: 20, DensityMultiplier: 2.40f,
            EnableClumping: true, EnableTuftNormals: false, EnableSpringMotion: true,
            EnableWeather: false, EnableSelfShadow: false),
        FurQualityTier.High => new(
            MinShells: 10, MaxShells: 28, DensityMultiplier: 3.30f,
            EnableClumping: true, EnableTuftNormals: true, EnableSpringMotion: true,
            EnableWeather: true, EnableSelfShadow: false),
        FurQualityTier.Ultra => new(
            MinShells: 12, MaxShells: MaxUltraShells, DensityMultiplier: 4.50f,
            EnableClumping: true, EnableTuftNormals: true, EnableSpringMotion: true,
            EnableWeather: true, EnableSelfShadow: true),
        _ => SpecFor(FurQualityTier.Balanced),
    };

    /// <summary>
    /// Computes the active shell layer count <c>N</c> (representing <c>N - 1</c> shell passes) for a
    /// furred mesh at <paramref name="distance"/> metres and camera <paramref name="halfTan"/>.
    /// Ramps up to <see cref="FurQualitySpec.MaxShells"/> up close and smoothly thins beyond 12 m.
    /// </summary>
    public static int ShellCountFor(
        FurQualityTier tier,
        float authoredLength,
        float distance,
        float halfTan)
    {
        FurQualitySpec spec = SpecFor(tier);
        float safeDist = MathF.Max(distance, 0.15f);
        float safeTan = MathF.Max(halfTan, 0.05f);
        float safeLen = MathF.Max(authoredLength, 0.001f);

        int raw = (int)(((safeLen * PlushScale / safeDist) / safeTan) * 142.85713f * spec.DensityMultiplier + 1f);
        float farT = Math.Clamp((safeDist - 12f) / 16f, 0f, 1f);
        int floor = Math.Max(4, (int)MathF.Round(spec.MinShells - (farT * Math.Max(spec.MinShells - 4, 0) * 0.65f)));
        return Math.Clamp(raw, floor, spec.MaxShells);
    }

    /// <summary>
    /// Computes bounded physical coat thickness in model units: scales authored length by
    /// <see cref="PlushScale"/> with at most a 8% distant anti-alias margin (eliminating the
    /// legacy <c>1 + 0.1 * d</c> marshmallow inflation).
    /// </summary>
    public static float ComputeCoatReach(float authoredLength, float distance)
    {
        float safeLen = MathF.Max(authoredLength, 0f);
        float safeDist = MathF.Max(distance, 0f);
        return safeLen * PlushScale * (1f + (0.08f * Math.Clamp(safeDist / 20f, 0f, 1f)));
    }

    /// <summary>
    /// Advances a critically-damped world-space lag/bounce spring from entity bounding-box center
    /// motion, clamping displacement tightly to coat reach so strands never clip inside skin.
    /// </summary>
    public static Vector3 StepInertia(
        Vector3 prevCenter,
        Vector3 currentCenter,
        float dt,
        float coatReach,
        ref Vector3 smoothedVelocity,
        ref Vector3 currentOffset)
    {
        if (!prevCenter.IsFinite() || !currentCenter.IsFinite() || !(dt > 1e-5f) || !(coatReach > 1e-5f))
        {
            smoothedVelocity = Vector3.Zero;
            currentOffset = Vector3.Zero;
            return Vector3.Zero;
        }

        Vector3 delta = currentCenter - prevCenter;
        if (delta.LengthSquared() > 9.0f)
        {
            smoothedVelocity = Vector3.Zero;
            currentOffset = Vector3.Zero;
            return Vector3.Zero;
        }

        float safeDt = MathF.Min(dt, 0.05f);
        Vector3 instVel = delta / safeDt;
        float velAlpha = 1f - MathF.Exp(-safeDt * 12f);
        smoothedVelocity += (instVel - smoothedVelocity) * velAlpha;

        Vector3 targetOffset = -smoothedVelocity * 0.022f;
        float springAlpha = 1f - MathF.Exp(-safeDt * 16f);
        currentOffset += (targetOffset - currentOffset) * springAlpha;

        float maxDisp = MathF.Min(coatReach * 0.65f, 0.045f);
        float lenSq = currentOffset.LengthSquared();
        if (lenSq > maxDisp * maxDisp)
        {
            currentOffset *= maxDisp / MathF.Sqrt(lenSq);
        }

        return currentOffset;
    }
}
