using System;
using System.Collections.Generic;
using Godot;
using Refii.Core;

namespace Refii.Level;

/// <summary>
/// `sky_dome_globals`: the sky dome (sky.gdshader, FABLE_SKY_GLOBALS) reads the sun and the two
/// scattering betas from global uniforms, and the atmosphere tick no longer writes them to the sky
/// material. Off by default; read once per process.
/// </summary>
/// <remarks>
/// <para>WHY. Any write to a sky material's uniforms marks the sky dirty (sky.cpp,
/// <c>uniform_set_updated</c>), and Godot then re-renders and re-filters its radiance map. Under
/// `sky_radiance_lean` the map is held at 32 texels but the dome's four writes still dirtied it at the
/// atmosphere's 15 Hz. A scalar global write only updates the global buffer, so with this on the map
/// is filtered when the sky is built and when its table texture changes, not every tick.</para>
/// <para>THE SAME PICTURE, except that the dome's sun follows <c>atmos_sun</c>, which is published
/// every frame, instead of the material's copy written at 15 Hz: a step of well under a hundredth of
/// a degree. While something reads the radiance map (<see cref="Engine_SkyCosts"/>)
/// the tick still writes one value so the map keeps following the sky.</para>
/// </remarks>
public static class Engine_SkyGlobals
{
    /// <summary>The refii.toml setting.</summary>
    public const string Key = "sky_dome_globals";

    /// <summary>The sky shader's define.</summary>
    public const string Define = "FABLE_SKY_GLOBALS";

    /// <summary>The two new globals (atmos_sun is declared in project.godot already).</summary>
    public const string BetaRayleighGlobal = "fable_sky_beta_rayleigh";

    /// <summary>See <see cref="BetaRayleighGlobal"/>.</summary>
    public const string BetaMieGlobal = "fable_sky_beta_mie";

    private static readonly StringName HorizonDistanceName = "horizon_distance";

    public const float RadianceSunDotThreshold = 0.9999905f; // ~0.25 degrees
    public const double RadianceRefreshMaxIntervalSec = 1.0;

    private sealed class PublishedSkyState
    {
        public bool Initialized;
        public float LastHorizon;
        public Vector3 LastSunDir;
        public long LastRefreshTicks;
    }

    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<ShaderMaterial, PublishedSkyState> PublishedMaterials = new();

    /// <summary>
    /// Returns true when the sky material uniform <c>horizon_distance</c> should be dirtied to trigger a
    /// Godot radiance cubemap rebuild: on first publish, horizon change, or while radiance is read and the
    /// sun moved &gt;= 0.25 degrees or 1.0 s elapsed. Pure.
    /// </summary>
    public static bool ShouldRefreshRadiance(
        bool initialized,
        float lastHorizon,
        float horizon,
        Vector3 lastSun,
        Vector3 sun,
        double elapsedSec,
        bool radianceKnownUnread)
    {
        if (!initialized || lastHorizon != horizon)
        {
            return true;
        }

        if (radianceKnownUnread)
        {
            return false;
        }

        return lastSun.Dot(sun) < RadianceSunDotThreshold || elapsedSec >= RadianceRefreshMaxIntervalSec;
    }

    /// <summary>Whether the values ask for it; on when unset. Pure.</summary>
    public static bool Wanted(IReadOnlyDictionary<string, string> values) => Engine_RefiiConfig.Bool(values, Key, true);

    /// <summary>The sky shader's text with the define. Pure.</summary>
    public static string Compose(string code) => Refii.Fx.Engine_FxDepthReads.Compose(code, Define);

    /// <summary>Whether the tick must still dirty the material: while the radiance map may be read. Pure.</summary>
    public static bool KeepsRefreshing(bool radianceKnownUnread) => !radianceKnownUnread;

    private static readonly Lazy<bool> Chosen = new(() =>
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
            return true;
        }
    }, System.Threading.LazyThreadSafetyMode.ExecutionAndPublication);

    private static readonly object Gate = new();
    private static Shader? _built;

    /// <summary>
    /// The sky shader at <paramref name="path"/>: the file, or with the key on and the plain dome
    /// (not the dynamic sky), one shared build with <see cref="Define"/>, its globals declared first.
    /// </summary>
    public static Shader? Load(string path)
    {
        Shader? file = GD.Load<Shader>(path);
        if (file is null || !Chosen.Value || path != Refii.Level.Engine_SkyEnvironment.ShaderPath)
        {
            return file;
        }

        lock (Gate)
        {
            if (_built is null)
            {
                _built = new Shader { Code = Compose(file.Code) };
            }

            return _built;
        }
    }

    /// <summary>Whether <paramref name="material"/> draws this class's build.</summary>
    public static bool Drives(ShaderMaterial? material) => _built is not null && material is not null && ReferenceEquals(material.Shader, _built);

    /// <summary>
    /// The dome's hook (Engine_SkyEnvironment.ApplyDomeUniforms): for this class's build, publishes the
    /// betas as globals and writes the material only when needed; true when it did the dome's writes.
    /// </summary>
    public static bool Publish(ShaderMaterial material, float[] betaRayleigh, float[] betaMie) =>
        Publish(material, betaRayleigh, betaMie, Vector3.Up);

    /// <inheritdoc cref="Publish(ShaderMaterial, float[], float[])"/>
    public static bool Publish(ShaderMaterial material, float[] betaRayleigh, float[] betaMie, Vector3 sunDirection)
    {
        if (!Drives(material))
        {
            return false;
        }

        RenderingServer.GlobalShaderParameterSet(BetaRayleighGlobal, new Vector3(betaRayleigh[0], betaRayleigh[1], betaRayleigh[2]));
        RenderingServer.GlobalShaderParameterSet(BetaMieGlobal, new Vector3(betaMie[0], betaMie[1], betaMie[2]));
        float horizon = Refii.Level.Engine_SkyAtmosphere.HorizonDistance;
        Vector3 normSun = sunDirection.LengthSquared() > 1e-6f ? sunDirection.Normalized() : Vector3.Up;
        PublishedSkyState state = PublishedMaterials.GetOrCreateValue(material);
        long nowTicks = System.Diagnostics.Stopwatch.GetTimestamp();
        double elapsedSec = state.Initialized && state.LastRefreshTicks > 0
            ? System.Diagnostics.Stopwatch.GetElapsedTime(state.LastRefreshTicks, nowTicks).TotalSeconds
            : double.PositiveInfinity;

        if (ShouldRefreshRadiance(
                state.Initialized,
                state.LastHorizon,
                horizon,
                state.LastSunDir,
                normSun,
                elapsedSec,
                Refii.Level.Engine_SkyCosts.RadianceKnownUnread))
        {
            state.Initialized = true;
            state.LastHorizon = horizon;
            state.LastSunDir = normSun;
            state.LastRefreshTicks = nowTicks;
            material.SetShaderParameter(HorizonDistanceName, horizon);
        }

        return true;
    }
}
