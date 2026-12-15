using System;
using System.Text.Json;
using Godot;

namespace Refii.Level;

/// <summary>
/// The sky's GPU shortcuts, each its own refii.toml key and debug lever, each read at first use.
/// </summary>
/// <remarks>
/// `sky_radiance_lean`: the sky's radiance map at Godot's smallest size while nothing in the frame
/// samples it, and the dome's sun written on the atmosphere tick only. Godot re-renders and
/// re-filters that map whenever the sky material's uniforms are set (sky.cpp: any set marks the
/// uniform set updated, whatever the value), and the sun was set every frame. Under the fable
/// lighting model the ambient is off and reflections are off, and Mobile has no SDFGI, so nothing
/// reads the map (<see cref="RadianceUnread"/>); it cannot be turned off while the background is
/// the sky, so it is made 32 texels, Godot's floor. The dome's sun then moves at the atmosphere's
/// 15 Hz, a step of well under a hundredth of a degree. Live (`skyRadianceLean`): the size is
/// checked every frame and goes back to what it was when the map is read again or the key is off.
/// </remarks>
public static class Engine_SkyCosts
{
    public const string RadianceLeanKey = "sky_radiance_lean";

    public const string RadianceLeanRequestKey = "skyRadianceLean";

    private static bool? _radianceLean;
    private static bool _hooked;

    /// <summary>Main thread. The setting at first use; the debug channel and live config changes may update it.</summary>
    public static bool RadianceLean
    {
        get
        {
            EnsureHook();
            return _radianceLean ??= Configured(RadianceLeanKey);
        }
        set => _radianceLean = value;
    }

    private static void EnsureHook()
    {
        if (_hooked || Refii.Core.Engine_AppRoot.IsTestHost)
        {
            return;
        }

        _hooked = true;
        Refii.Core.Engine_RefiiConfig.OnConfigChanged += (name, _) =>
        {
            if (name.Equals(RadianceLeanKey, StringComparison.OrdinalIgnoreCase))
            {
                _radianceLean = null;
            }
        };
    }

    /// <summary>The size the lean map is held at: Godot's smallest.</summary>
    public const Sky.RadianceSizeEnum LeanRadianceSize = Sky.RadianceSizeEnum.Size32;

    /// <summary>
    /// Whether SDFGI reads the sky's radiance: it is on, and the renderer runs it. SDFGI is Forward+ only;
    /// Godot's Mobile renderer ignores the Environment's flag, so on a phone it reads nothing. Pure.
    /// </summary>
    public static bool SdfgiReads(bool enabled, string renderingMethod) =>
        enabled && string.Equals(renderingMethod, "forward_plus", StringComparison.Ordinal);

    private static string? _renderer;

    private static (Godot.Environment.ReflectionSource Reflect, Godot.Environment.AmbientSource Ambient,
        Godot.Environment.BGMode Background, bool Sdfgi, bool VolumetricFog, Sky.RadianceSizeEnum? Size, bool Unread)? _last;

    /// <summary>Whether <see cref="ApplyRadiance"/> last found the radiance map unread (false before it has looked).</summary>
    public static bool RadianceKnownUnread => _last is { Unread: true };

    /// <summary>Debug: what <see cref="ApplyRadiance"/> last saw (the `render` op's skyRadianceInputs); built only when asked.</summary>
    public static string? LastInputs => _last is { } l
        ? $"reflect={l.Reflect} ambient={l.Ambient} bg={l.Background} sdfgi={l.Sdfgi} vfog={l.VolumetricFog} " +
          $"renderer={_renderer} size={(l.Size?.ToString() ?? "no sky")} unread={l.Unread}"
        : null;

    /// <summary>
    /// Whether the volumetric fog reads the sky's radiance: it is on, and the renderer draws it. Godot's
    /// Mobile renderer has no volumetric fog pass (<see cref="Refii.Renderer.Mobile.MobileNearFog"/>), so a modern-lighting
    /// Environment with <c>volumetric_fog</c> on read nothing there, yet held the map at full size and had it
    /// re-filtered on the sky-update tick. Pure.
    /// </summary>
    public static bool VolumetricFogReads(bool enabled, string renderingMethod) =>
        enabled && Refii.Renderer.Mobile.MobileNearFog.DrawsVolumetricFog(renderingMethod);

    /// <summary>
    /// Whether nothing Godot draws samples the sky's radiance under these environment settings:
    /// no sky reflection or ambient (directly, or through a sky background), no SDFGI (its probes
    /// take the sky's light from it) and no volumetric fog injecting ambient (Forward+ samples the
    /// map for it, by the ambient energy). Pure.
    /// </summary>
    public static bool RadianceUnread(
        Godot.Environment.ReflectionSource reflection, Godot.Environment.AmbientSource ambient,
        Godot.Environment.BGMode background, bool sdfgi, bool volumetricFog, float fogAmbient)
    {
        bool skyBackground = background == Godot.Environment.BGMode.Sky;
        bool reflects = reflection == Godot.Environment.ReflectionSource.Sky ||
            (reflection == Godot.Environment.ReflectionSource.Bg && skyBackground);
        bool lights = ambient == Godot.Environment.AmbientSource.Sky ||
            (ambient == Godot.Environment.AmbientSource.Bg && skyBackground);
        return !reflects && !lights && !sdfgi && !(volumetricFog && fogAmbient > 0f);
    }

    /// <summary>The radiance size a sky is held at when lean: the lean size while the map is
    /// unread and lean is asked for, else the size it had before. Pure.</summary>
    public static Sky.RadianceSizeEnum RadianceSizeFor(bool lean, bool unread, Sky.RadianceSizeEnum before) =>
        lean && unread ? LeanRadianceSize : before;

    private static Sky? _leanSky;
    private static Sky.RadianceSizeEnum _leanBefore;
    private static Godot.Environment? _lastEnv;
    private static int _lastEnvGeneration = int.MinValue;
    private static bool _lastRadianceLean;

    /// <summary>
    /// Main thread, once a frame after the lighting has configured <paramref name="environment"/>:
    /// holds its sky's radiance map lean while <see cref="RadianceLean"/> is on and nothing reads
    /// it, and gives it back its own size otherwise. Touches the sky only when the size changes.
    /// </summary>
    public static void ApplyRadiance(Godot.Environment environment)
    {
        Refii.Lighting.Engine_FableAmbientOff.Watch(environment);
        bool radianceLean = RadianceLean;
        if (_leanSky is null && !radianceLean)
        {
            return;
        }

        int generation = Refii.Lighting.Engine_EnvironmentWrites.Generation;
        if (ReferenceEquals(environment, _lastEnv) &&
            _lastEnvGeneration == generation &&
            _lastRadianceLean == radianceLean &&
            (_leanSky is null || GodotObject.IsInstanceValid(_leanSky)))
        {
            return;
        }

        Sky? sky = environment.Sky;
        if (_leanSky is not null && (!GodotObject.IsInstanceValid(_leanSky) || !ReferenceEquals(_leanSky, sky)))
        {
            if (GodotObject.IsInstanceValid(_leanSky))
            {
                _leanSky.RadianceSize = _leanBefore;
            }

            _leanSky = null;
        }

        var reflected = environment.ReflectedLightSource;
        var ambient = environment.AmbientLightSource;
        var background = environment.BackgroundMode;
        bool sdfgi = environment.SdfgiEnabled;
        bool volumetricFog = environment.VolumetricFogEnabled;

        if (sky is null)
        {
            _last = (reflected, ambient, background, sdfgi, volumetricFog, null, false);
            _lastEnv = environment;
            _lastEnvGeneration = generation;
            _lastRadianceLean = radianceLean;
            return;
        }

        _renderer ??= RenderingServer.GetCurrentRenderingMethod();
        float fogInject = environment.VolumetricFogAmbientInject * environment.AmbientLightEnergy;
        bool unread = RadianceUnread(
            reflected, ambient, background,
            SdfgiReads(sdfgi, _renderer),
            VolumetricFogReads(volumetricFog, _renderer),
            fogInject);
        Sky.RadianceSizeEnum skySize = sky.RadianceSize;
        _last = (reflected, ambient, background, sdfgi, volumetricFog, skySize, unread);
        bool lean = radianceLean && unread;
        if (lean && _leanSky is null)
        {
            _leanSky = sky;
            _leanBefore = skySize;
        }

        if (_leanSky is not null)
        {
            Sky.RadianceSizeEnum want = RadianceSizeFor(lean, unread, _leanBefore);
            if (skySize != want)
            {
                sky.RadianceSize = want;
                GD.Print($"[sky] {RadianceLeanKey}: radiance {(lean ? "held at 32" : "back to " + want)}");
            }

            if (!lean)
            {
                _leanSky = null;
            }
        }

        _lastEnv = environment;
        _lastEnvGeneration = generation;
        _lastRadianceLean = radianceLean;
    }

    /// <summary>The lean map's sky and its own size, for the debug channel; null when none is held.</summary>
    public static string? LeanRadianceState =>
        _leanSky is not null && GodotObject.IsInstanceValid(_leanSky) ? $"{_leanSky.RadianceSize} (own {_leanBefore})" : null;

    private static bool Configured(string key)
    {
        try
        {
            bool on = Refii.Core.Engine_RefiiConfig.Bool(Refii.Core.Engine_RefiiConfig.Read(out _), key, true);
            if (on)
            {
                GD.Print($"[sky] {key} on");
            }

            return on;
        }
        catch (Exception)
        {
            return true;
        }
    }

    /// <summary>Validates an optional boolean lever before the debug endpoint mutates rendering state.</summary>
    /// <returns>The requested flag or null without changing process state.</returns>
    internal static bool? ReadRequest(JsonElement request, string key)
    {
        if (!request.TryGetProperty(key, out JsonElement value)) return null;
        if (value.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
            throw new ArgumentException(key + " must be a boolean.");
        return value.GetBoolean();
    }
}
