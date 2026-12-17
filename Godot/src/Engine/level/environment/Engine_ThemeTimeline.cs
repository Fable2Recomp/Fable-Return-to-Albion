using System;
using System.Collections.Generic;
using Refii.Lighting;

namespace Refii.Level;

public static class Engine_ThemeTimeline
{
    public readonly record struct Bracket(float TimeA, float TimeB, float Weight);

    /// <summary>
    /// The extracted themes for one gdb chain, kept per day-set ENTRY time.
    ///
    /// EXTRACTION, NOT PARSING, IS THE COST. Caching the parsed <c>GdbView</c> removes the record
    /// walk but not the field resolution above it: every read hunts a hash through a record's
    /// parent chain, up to 64 levels, and a theme is a few hundred of those.
    ///
    /// The saving is available because the endpoints are DISCRETE. Time of day moves continuously,
    /// but a blend only ever samples the two day-set entries bracketing it, and a level ships about
    /// seven of those. So each entry is extracted once and every later re-evaluation is just the
    /// lerp between two finished themes.
    ///
    /// KEYED ON THE GDB LIST INSTANCE. Each <c>Engine_SkyEnvironmentNode</c> holds one stable list
    /// for the level it is showing, so the list's identity is the chain's identity — and a weak
    /// table means a level change drops the list and the memo goes with it.
    ///
    /// ONLY BRACKET ENDPOINTS ARE STORED. The fallback path below extracts at the raw target time,
    /// which is continuous, and caching that would grow without bound. It stays uncached.
    /// </summary>
    private sealed class Memo
    {
        public List<float>? Times;

        public readonly Dictionary<float, SkyTheme> Sky = new();
        public readonly Dictionary<float, LightingTheme> Lighting = new();
        public readonly Dictionary<float, CloudTheme> Clouds = new();
        public readonly Dictionary<float, ToneMapTheme> ToneMap = new();
        public readonly Dictionary<float, WaterTheme> Water = new();
        public readonly Dictionary<float, WeatherTheme> Weather = new();

        public readonly Dictionary<uint, List<float>> PaintedTimes = new();

        public readonly Dictionary<(uint Hash, float Time), LightingTheme> PaintedLighting = new();
        public readonly Dictionary<(uint Hash, float Time), SkyTheme> PaintedSky = new();
    }

    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<object, Memo>
        Memos = new();

    private static Memo MemoFor(IReadOnlyList<byte[]> gdbs) => Memos.GetOrCreateValue(gdbs);

    /// <summary>The day-set entry times, resolved once per chain.</summary>
    private static bool CachedTimes(IReadOnlyList<byte[]> gdbs, out List<float> times)
    {
        Memo memo = MemoFor(gdbs);
        if (memo.Times is not null)
        {
            times = memo.Times;
            return times.Count != 0;
        }

        bool ok = Engine_EnvironmentTheme.TryGetDaySetTimes(gdbs, out times!);
        memo.Times = ok && times is not null ? times : new List<float>();
        times = memo.Times;
        return ok && times.Count != 0;
    }

    private static bool CachedSky(IReadOnlyList<byte[]> gdbs, float time, out SkyTheme theme)
    {
        Memo memo = MemoFor(gdbs);
        if (memo.Sky.TryGetValue(time, out theme!))
        {
            return true;
        }

        bool ok = Engine_EnvironmentTheme.TryExtractSky(gdbs, time, out theme);
        if (ok)
        {
            memo.Sky[time] = theme;
        }

        return ok;
    }

    private static bool CachedClouds(IReadOnlyList<byte[]> gdbs, float time, out CloudTheme theme)
    {
        Memo memo = MemoFor(gdbs);
        if (memo.Clouds.TryGetValue(time, out theme!))
        {
            return true;
        }

        bool ok = Engine_EnvironmentTheme.TryExtractClouds(gdbs, time, out theme);
        if (ok)
        {
            memo.Clouds[time] = theme;
        }

        return ok;
    }

    private static bool CachedToneMap(IReadOnlyList<byte[]> gdbs, float time, out ToneMapTheme theme)
    {
        Memo memo = MemoFor(gdbs);
        if (memo.ToneMap.TryGetValue(time, out theme!))
        {
            return true;
        }

        bool ok = Engine_EnvironmentTheme.TryExtractToneMap(gdbs, time, out theme);
        if (ok)
        {
            memo.ToneMap[time] = theme;
        }

        return ok;
    }

    private static bool CachedWater(IReadOnlyList<byte[]> gdbs, float time, out WaterTheme theme)
    {
        Memo memo = MemoFor(gdbs);
        if (memo.Water.TryGetValue(time, out theme!))
        {
            return true;
        }

        bool ok = Engine_WaterTheme.TryExtract(gdbs, time, out theme);
        if (ok)
        {
            memo.Water[time] = theme;
        }

        return ok;
    }

    private static bool CachedLighting(
        IReadOnlyList<byte[]> gdbs, float time, out LightingTheme theme)
    {
        Memo memo = MemoFor(gdbs);
        if (memo.Lighting.TryGetValue(time, out theme!))
        {
            return true;
        }

        bool ok = Engine_LightingTheme.TryExtract(gdbs, time, out theme);
        if (ok)
        {
            memo.Lighting[time] = theme;
        }

        return ok;
    }

    private static bool CachedWeather(
        IReadOnlyList<byte[]> gdbs, float time, out WeatherTheme theme)
    {
        Memo memo = MemoFor(gdbs);
        if (memo.Weather.TryGetValue(time, out theme!))
        {
            return true;
        }

        bool ok = Engine_EnvironmentTheme.TryExtractWeather(gdbs, time, out theme);
        if (ok)
        {
            memo.Weather[time] = theme;
        }

        return ok;
    }

    public static Bracket Resolve(IReadOnlyList<float> sortedTimes, float target)
    {
        if (sortedTimes.Count == 0)
        {
            return new Bracket(target, target, 0f);
        }

        if (sortedTimes.Count == 1)
        {
            return new Bracket(sortedTimes[0], sortedTimes[0], 0f);
        }

        float t = target - MathF.Floor(target);

        int after = 0;
        while (after < sortedTimes.Count && sortedTimes[after] <= t)
        {
            after++;
        }

        int ia = after - 1;
        int ib = after;
        if (ia < 0 || ib >= sortedTimes.Count)
        {
            float wrapA = sortedTimes[^1];
            float wrapB = sortedTimes[0];
            float wrapSpan = (1f - wrapA) + wrapB;
            float progressed = ia < 0 ? t + (1f - wrapA) : t - wrapA;
            float weight = wrapSpan > 1e-5f
                ? Math.Clamp(progressed / wrapSpan, 0f, 1f)
                : 0f;
            return new Bracket(wrapA, wrapB, weight);
        }

        float ta = sortedTimes[ia];
        float tb = sortedTimes[ib];
        float span = tb - ta;
        return new Bracket(ta, tb,
            span > 1e-5f ? Math.Clamp((t - ta) / span, 0f, 1f) : 0f);
    }

    public static bool TryExtractSkyBlended(
        IReadOnlyList<byte[]> gdbs, float targetTime, out SkyTheme theme)
    {
        if (!CachedTimes(gdbs, out List<float> times) ||
            times.Count < 2)
        {
            return Engine_EnvironmentTheme.TryExtractSky(gdbs, targetTime, out theme);
        }

        Bracket bracket = Resolve(times, targetTime);
        bool okA = CachedSky(gdbs, bracket.TimeA, out SkyTheme a);
        bool okB = CachedSky(gdbs, bracket.TimeB, out SkyTheme b);
        if (!okA || !okB)
        {
            theme = okA ? a : b;
            return okA || okB;
        }

        theme = BlendSky(a, b, bracket.Weight);
        theme.SourceTimeOfDay = targetTime - MathF.Floor(targetTime);
        return true;
    }

    public static bool TryExtractCloudsBlended(
        IReadOnlyList<byte[]> gdbs, float targetTime, out CloudTheme theme)
    {
        if (!CachedTimes(gdbs, out List<float> times) ||
            times.Count < 2)
        {
            return Engine_EnvironmentTheme.TryExtractClouds(gdbs, targetTime, out theme);
        }

        Bracket bracket = Resolve(times, targetTime);
        bool okA = CachedClouds(gdbs, bracket.TimeA, out CloudTheme a);
        bool okB = CachedClouds(gdbs, bracket.TimeB, out CloudTheme b);
        if (!okA || !okB)
        {
            theme = okA ? a : b;
            return okA || okB;
        }

        theme = BlendClouds(a, b, bracket.Weight);
        theme.SourceTimeOfDay = targetTime - MathF.Floor(targetTime);
        return true;
    }

    public static bool TryExtractLightingBlended(
        IReadOnlyList<byte[]> gdbs, float targetTime, out LightingTheme theme)
    {
        if (!CachedTimes(gdbs, out List<float> times) ||
            times.Count < 2)
        {
            return Engine_LightingTheme.TryExtract(gdbs, targetTime, out theme);
        }

        Bracket bracket = Resolve(times, targetTime);
        bool okA = CachedLighting(gdbs, bracket.TimeA, out LightingTheme a);
        bool okB = CachedLighting(gdbs, bracket.TimeB, out LightingTheme b);
        if (!okA || !okB)
        {
            theme = okA ? a : b;
            return okA || okB;
        }

        theme = BlendLighting(a, b, bracket.Weight);
        theme.SourceTimeOfDay = targetTime - MathF.Floor(targetTime);
        return true;
    }

    /// <summary>
    /// The lighting of ONE PAINTED day set at a time, blended between its own keyframes
    /// exactly as the level day set is; keyed by the day-set record hash the grid holds.
    /// </summary>
    public static bool TryExtractLightingBlended(
        IReadOnlyList<byte[]> gdbs, float targetTime, uint daySetHash, out LightingTheme theme)
    {
        // A Fable 3 painted layer is an .envtheme, whose timelines are continuous in the time:
        // no keyframe bracket to blend between.
        if (Engine_EnvironmentTheme.CarriesEnvThemes(gdbs))
        {
            return Engine_LightingTheme.TryExtract(gdbs, targetTime, daySetHash, out theme);
        }

        Memo memo = MemoFor(gdbs);
        if (!memo.PaintedTimes.TryGetValue(daySetHash, out List<float>? times))
        {
            times = Engine_LightingTheme.DaySetTimes(gdbs, daySetHash);
            memo.PaintedTimes[daySetHash] = times;
        }

        if (times.Count == 0)
        {
            theme = new LightingTheme();
            return false;
        }

        if (times.Count < 2)
        {
            return CachedPainted(gdbs, daySetHash, times[0], out theme);
        }

        Bracket bracket = Resolve(times, targetTime);
        bool okA = CachedPainted(gdbs, daySetHash, bracket.TimeA, out LightingTheme a);
        bool okB = CachedPainted(gdbs, daySetHash, bracket.TimeB, out LightingTheme b);
        if (!okA || !okB)
        {
            theme = okA ? a : b;
            return okA || okB;
        }

        theme = BlendLighting(a, b, bracket.Weight);
        theme.SourceTimeOfDay = targetTime - MathF.Floor(targetTime);
        return true;
    }

    private static bool CachedPainted(
        IReadOnlyList<byte[]> gdbs, uint daySetHash, float time, out LightingTheme theme)
    {
        Memo memo = MemoFor(gdbs);
        if (memo.PaintedLighting.TryGetValue((daySetHash, time), out theme!))
        {
            return true;
        }

        bool ok = Engine_LightingTheme.TryExtract(gdbs, time, daySetHash, out theme);
        if (ok)
        {
            memo.PaintedLighting[(daySetHash, time)] = theme;
        }

        return ok;
    }

    /// <summary>
    /// The sky/fog theme of ONE PAINTED day set at a time, blended between its own keyframes
    /// exactly as the level day set is (or evaluated from its Fable 3 <c>.envtheme</c>); keyed by
    /// the day-set record hash the grid holds.
    /// </summary>
    public static bool TryExtractSkyBlended(
        IReadOnlyList<byte[]> gdbs, float targetTime, uint daySetHash, out SkyTheme theme)
    {
        if (Engine_EnvironmentTheme.CarriesEnvThemes(gdbs))
        {
            theme = new SkyTheme();
            if (!Engine_EnvThemeFile.TryMapTheme(daySetHash, out Engine_EnvThemeFile painted, out _))
            {
                return false;
            }

            float at = float.IsFinite(targetTime) && targetTime >= 0f ? targetTime : 0.5f;
            return Engine_EnvironmentTheme.TryExtractSkyEnvTheme(painted, at, theme);
        }

        Memo memo = MemoFor(gdbs);
        if (!memo.PaintedTimes.TryGetValue(daySetHash, out List<float>? times))
        {
            times = Engine_LightingTheme.DaySetTimes(gdbs, daySetHash);
            memo.PaintedTimes[daySetHash] = times;
        }

        if (times.Count == 0)
        {
            theme = new SkyTheme();
            return false;
        }

        if (times.Count < 2)
        {
            return CachedPaintedSky(gdbs, daySetHash, times[0], out theme);
        }

        Bracket bracket = Resolve(times, targetTime);
        bool okA = CachedPaintedSky(gdbs, daySetHash, bracket.TimeA, out SkyTheme a);
        bool okB = CachedPaintedSky(gdbs, daySetHash, bracket.TimeB, out SkyTheme b);
        if (!okA || !okB)
        {
            theme = okA ? a : b;
            return okA || okB;
        }

        theme = BlendSky(a, b, bracket.Weight);
        theme.SourceTimeOfDay = targetTime - MathF.Floor(targetTime);
        return true;
    }

    private static bool CachedPaintedSky(
        IReadOnlyList<byte[]> gdbs, uint daySetHash, float time, out SkyTheme theme)
    {
        Memo memo = MemoFor(gdbs);
        if (memo.PaintedSky.TryGetValue((daySetHash, time), out theme!))
        {
            return true;
        }

        bool ok = Engine_EnvironmentTheme.TryExtractSky(gdbs, time, daySetHash, out theme);
        if (ok)
        {
            memo.PaintedSky[(daySetHash, time)] = theme;
        }

        return ok;
    }

    public static bool TryExtractToneMapBlended(
        IReadOnlyList<byte[]> gdbs, float targetTime, out ToneMapTheme theme)
    {
        if (!CachedTimes(gdbs, out List<float> times) ||
            times.Count < 2)
        {
            return Engine_EnvironmentTheme.TryExtractToneMap(gdbs, targetTime, out theme);
        }

        Bracket bracket = Resolve(times, targetTime);
        bool okA = CachedToneMap(gdbs, bracket.TimeA, out ToneMapTheme a);
        bool okB = CachedToneMap(gdbs, bracket.TimeB, out ToneMapTheme b);
        if (!okA || !okB)
        {
            theme = okA ? a : b;
            return okA || okB;
        }

        theme = BlendToneMap(a, b, bracket.Weight);
        theme.SourceTimeOfDay = targetTime - MathF.Floor(targetTime);
        return true;
    }

    /// <summary>
    /// Resolves a 2-slot texture crossfade pair from two candidate textures at blend weight <paramref name="w"/>.
    /// </summary>
    public static void ResolveTexturePair(
        uint hashA, bool hasA, uint hashB, bool hasB, float w,
        out uint hash0, out uint hash1, out float blend)
    {
        if (!hasA && !hasB)
        {
            hash0 = 0u;
            hash1 = 0u;
            blend = 0f;
            return;
        }
        if (hasA && !hasB)
        {
            hash0 = hashA;
            hash1 = 0u;
            blend = 0f;
            return;
        }
        if (!hasA)
        {
            hash0 = hashB;
            hash1 = 0u;
            blend = 0f;
            return;
        }
        if (hashA == hashB)
        {
            hash0 = hashA;
            hash1 = 0u;
            blend = 0f;
            return;
        }

        float clamped = Math.Clamp(w, 0f, 1f);
        if (clamped < 0.5f)
        {
            hash0 = hashA;
            hash1 = hashB;
            blend = clamped;
        }
        else
        {
            hash0 = hashB;
            hash1 = hashA;
            blend = 1f - clamped;
        }
    }

    public static bool TryExtractWeatherBlended(
        IReadOnlyList<byte[]> gdbs, float targetTime, out WeatherTheme theme)
    {
        if (!CachedTimes(gdbs, out List<float> times) ||
            times.Count < 2)
        {
            return Engine_EnvironmentTheme.TryExtractWeather(gdbs, targetTime, out theme);
        }

        Bracket bracket = Resolve(times, targetTime);
        bool okA = CachedWeather(gdbs, bracket.TimeA, out WeatherTheme a);
        bool okB = CachedWeather(gdbs, bracket.TimeB, out WeatherTheme b);
        if (!okA || !okB)
        {
            theme = okA ? a : b;
            return okA || okB;
        }

        theme = BlendWeatherInto(a, b, bracket.Weight, new WeatherTheme());
        theme.SourceTimeOfDay = targetTime - MathF.Floor(targetTime);
        return true;
    }

    public static WeatherTheme BlendWeatherInto(WeatherTheme a, WeatherTheme b, float w, WeatherTheme o)
    {
        o.HasAny = a.HasAny || b.HasAny;
        o.HasRain = a.HasRain || b.HasRain;
        o.HasSnow = a.HasSnow || b.HasSnow;
        o.HasWind = a.HasWind || b.HasWind;
        o.HasGroundMist = a.HasGroundMist || b.HasGroundMist;
        o.RainDensity = LerpStated(a.HasRain, a.RainDensity, b.HasRain, b.RainDensity, w);
        o.RainSize = LerpStated(a.HasRain, a.RainSize, b.HasRain, b.RainSize, w);
        o.SnowFallSpeed = LerpStated(a.HasSnow, a.SnowFallSpeed, b.HasSnow, b.SnowFallSpeed, w);
        o.SnowSize = LerpStated(a.HasSnow, a.SnowSize, b.HasSnow, b.SnowSize, w);
        o.WindStrengthMin = LerpStated(a.HasWind, a.WindStrengthMin, b.HasWind, b.WindStrengthMin, w);
        o.WindStrengthMax = LerpStated(a.HasWind, a.WindStrengthMax, b.HasWind, b.WindStrengthMax, w);
        o.WindStrengthVariation = LerpStated(a.HasWind, a.WindStrengthVariation, b.HasWind, b.WindStrengthVariation, w);
        o.WindXyRotationMin = LerpStated(a.HasWind, a.WindXyRotationMin, b.HasWind, b.WindXyRotationMin, w);
        o.WindXyRotationMax = LerpStated(a.HasWind, a.WindXyRotationMax, b.HasWind, b.WindXyRotationMax, w);
        o.WindElevationMin = LerpStated(a.HasWind, a.WindElevationMin, b.HasWind, b.WindElevationMin, w);
        o.WindElevationMax = LerpStated(a.HasWind, a.WindElevationMax, b.HasWind, b.WindElevationMax, w);
        o.WindChangeFrequency = LerpStated(a.HasWind, a.WindChangeFrequency, b.HasWind, b.WindChangeFrequency, w);
        o.WindChangeDuration = LerpStated(a.HasWind, a.WindChangeDuration, b.HasWind, b.WindChangeDuration, w);
        o.WindDirectionVariation = LerpStated(a.HasWind, a.WindDirectionVariation, b.HasWind, b.WindDirectionVariation, w);
        o.GroundMistStrength = LerpStated(a.HasGroundMist, a.GroundMistStrength, b.HasGroundMist, b.GroundMistStrength, w);
        o.SourceTimeOfDay = -1.0f;
        return o;
    }

    public static bool TryExtractWaterBlended(
        IReadOnlyList<byte[]> gdbs, float targetTime, out WaterTheme theme)
    {
        if (Engine_EnvironmentTheme.CarriesEnvThemes(gdbs))
        {
            return Engine_WaterTheme.TryExtract(gdbs, targetTime, out theme);
        }

        if (!CachedTimes(gdbs, out List<float> times) ||
            times.Count < 2)
        {
            return Engine_WaterTheme.TryExtract(gdbs, targetTime, out theme);
        }

        Bracket bracket = Resolve(times, targetTime);
        bool okA = CachedWater(gdbs, bracket.TimeA, out WaterTheme a);
        bool okB = CachedWater(gdbs, bracket.TimeB, out WaterTheme b);
        if (!okA || !okB)
        {
            theme = okA ? a : b;
            return okA || okB;
        }

        theme = BlendWater(a, b, bracket.Weight);
        theme.SourceTimeOfDay = targetTime - MathF.Floor(targetTime);
        return true;
    }

    public static bool TryExtractWaterBlended(
        IReadOnlyList<byte[]> gdbs, float targetTime, uint daySetHash, out WaterTheme theme) =>
        Engine_WaterTheme.TryExtract(gdbs, targetTime, daySetHash, out theme);

    public static WaterTheme BlendWater(WaterTheme a, WaterTheme b, float w) =>
        BlendWaterInto(a, b, w, new WaterTheme());

    /// <summary>
    /// <see cref="BlendWater"/> written into <paramref name="o"/> in place to avoid per-frame managed
    /// allocations during continuous atmosphere ticks.
    /// </summary>
    public static WaterTheme BlendWaterInto(WaterTheme a, WaterTheme b, float w, WaterTheme o)
    {
        o.HasAny = a.HasAny || b.HasAny;

        for (int i = 0; i < WaterThemeParam.Count; i++)
        {
            o.Stated[i] = a.Stated[i] || b.Stated[i];
            o.Values[i] = o.Stated[i]
                ? LerpStated(a.Stated[i], a.Values[i], b.Stated[i], b.Values[i], w)
                : WaterTheme.Defaults[i];
        }

        ResolveTexturePair(
            a.NormalMapHash, a.HasNormalMap,
            b.NormalMapHash, b.HasNormalMap,
            w, out uint normal0, out uint normal1, out float normalBlend);
        o.HasNormalMap = normal0 != 0u;
        o.NormalMapHash = normal0;
        o.NormalMapHash1 = normal1;
        o.NormalMapBlend = normalBlend;

        o.SourceTimeOfDay = -1.0f;
        return o;
    }

    public static ToneMapTheme BlendToneMap(ToneMapTheme a, ToneMapTheme b, float w) =>
        BlendToneMapInto(a, b, w, new ToneMapTheme());

    /// <summary>
    /// <see cref="BlendToneMap"/> written into <paramref name="o"/>, every field of it, so a kept
    /// instance comes out as a new one would.
    /// </summary>
    public static ToneMapTheme BlendToneMapInto(ToneMapTheme a, ToneMapTheme b, float w, ToneMapTheme o)
    {
        o.HasAny = a.HasAny || b.HasAny;

        for (int i = 0; i < ToneMapTheme.ParamCount; i++)
        {
            o.V[i] = Lerp(a.V[i], b.V[i], w);
            o.Present[i] = a.Present[i] || b.Present[i];
        }

        return o;
    }

    public static SkyTheme BlendSky(SkyTheme a, SkyTheme b, float w) =>
        BlendSkyInto(a, b, w, new SkyTheme());

    /// <summary>
    /// <see cref="BlendSky"/> written into <paramref name="o"/>, every field of it, so a kept
    /// instance comes out as a new one would. Bumps its <see cref="SkyTheme.Revision"/>.
    /// </summary>
    public static SkyTheme BlendSkyInto(SkyTheme a, SkyTheme b, float w, SkyTheme o)
    {
        SkyTheme near = w < 0.5f ? a : b;
        o.HasAny = a.HasAny || b.HasAny;
        o.HasSkyColour = a.HasSkyColour || b.HasSkyColour;
        o.HasComplementaryColour = a.HasComplementaryColour || b.HasComplementaryColour;
        o.HasSunsetColour = a.HasSunsetColour || b.HasSunsetColour;
        o.HasFogColour = a.HasFogColour || b.HasFogColour;
        o.HasSunIntensity = a.HasSunIntensity || b.HasSunIntensity;
        o.HasRayleigh = a.HasRayleigh || b.HasRayleigh;
        o.HasMie = a.HasMie || b.HasMie;
        o.HasComplementaryBias = a.HasComplementaryBias || b.HasComplementaryBias;
        o.HasNearFog = a.HasNearFog || b.HasNearFog;
        o.HasFarFog = a.HasFarFog || b.HasFarFog;
        o.HasNearDistance = a.HasNearDistance || b.HasNearDistance;
        o.HasNearDensity = a.HasNearDensity || b.HasNearDensity;
        o.HasFarDistance = a.HasFarDistance || b.HasFarDistance;
        o.HasFarDensity = a.HasFarDensity || b.HasFarDensity;
        o.HasCloseFogMaxDistance = a.HasCloseFogMaxDistance || b.HasCloseFogMaxDistance;
        o.HasFoggingStart = a.HasFoggingStart || b.HasFoggingStart;
        o.HasSunAxis = a.HasSunAxis || b.HasSunAxis;
        o.HasMoonAxis = a.HasMoonAxis || b.HasMoonAxis;
        o.HasMoonParams = a.HasMoonParams || b.HasMoonParams;
        o.HasStarBrightness = a.HasStarBrightness || b.HasStarBrightness;
        o.HasMainLightColour = a.HasMainLightColour || b.HasMainLightColour;
        o.HasSkyOverlayTexture = near.HasSkyOverlayTexture;
        o.HasMoonTexture = near.HasMoonTexture;
        o.HasMoonGlareTexture = near.HasMoonGlareTexture;
        o.HasSunDiscTexture = near.HasSunDiscTexture;
        o.HasSunBeamsTexture = near.HasSunBeamsTexture;
        o.HasSunGlareTexture = near.HasSunGlareTexture;
        o.HasSunDiscParams = a.HasSunDiscParams || b.HasSunDiscParams;
        o.HasSunDiscColour = a.HasSunDiscColour || b.HasSunDiscColour;
        o.HasSunBeams = a.HasSunBeams || b.HasSunBeams;
        o.HasSunGlare = a.HasSunGlare || b.HasSunGlare;
        o.HasMainLightElevation = a.HasMainLightElevation || b.HasMainLightElevation;

        o.SunIntensity = Lerp(a.SunIntensity, b.SunIntensity, w);
        o.Rayleigh = Lerp(a.Rayleigh, b.Rayleigh, w);
        o.Mie = Lerp(a.Mie, b.Mie, w);
        o.ComplementaryBias = Lerp(a.ComplementaryBias, b.ComplementaryBias, w);
        // PRESENCE-WEIGHTED, unlike the plain lerps around them. See LerpStated.
        o.NearDistance = LerpStated(a.HasNearDistance, a.NearDistance, b.HasNearDistance, b.NearDistance, w);
        o.NearDensity = LerpStated(a.HasNearDensity, a.NearDensity, b.HasNearDensity, b.NearDensity, w);
        o.FarDistance = LerpStated(a.HasFarDistance, a.FarDistance, b.HasFarDistance, b.FarDistance, w);
        o.FarDensity = LerpStated(a.HasFarDensity, a.FarDensity, b.HasFarDensity, b.FarDensity, w);
        o.CloseFogMaxDistance = LerpStated(
            a.HasCloseFogMaxDistance, a.CloseFogMaxDistance,
            b.HasCloseFogMaxDistance, b.CloseFogMaxDistance, w);
        o.FoggingStart = LerpStated(
            a.HasFoggingStart, a.FoggingStart, b.HasFoggingStart, b.FoggingStart, w);
        o.SunAxisElevation = Lerp(a.SunAxisElevation, b.SunAxisElevation, w);
        o.SunAxisZOffset = Lerp(a.SunAxisZOffset, b.SunAxisZOffset, w);
        o.SunAxisXyRotation = Lerp(a.SunAxisXyRotation, b.SunAxisXyRotation, w);
        o.MainLightTimeFactor = Lerp(a.MainLightTimeFactor, b.MainLightTimeFactor, w);
        o.MoonIntensity = Lerp(a.MoonIntensity, b.MoonIntensity, w);
        o.MoonSize = Lerp(a.MoonSize, b.MoonSize, w);
        o.MoonGlareIntensity = Lerp(a.MoonGlareIntensity, b.MoonGlareIntensity, w);
        o.MoonGlareSize = Lerp(a.MoonGlareSize, b.MoonGlareSize, w);
        o.MoonTransparency = Lerp(a.MoonTransparency, b.MoonTransparency, w);
        o.MoonAxisElevation = Lerp(a.MoonAxisElevation, b.MoonAxisElevation, w);
        o.MoonAxisZOffset = Lerp(a.MoonAxisZOffset, b.MoonAxisZOffset, w);
        o.MoonAxisXyRotation = Lerp(a.MoonAxisXyRotation, b.MoonAxisXyRotation, w);
        o.StarBrightness = Lerp(a.StarBrightness, b.StarBrightness, w);
        o.SunDiscSize = Lerp(a.SunDiscSize, b.SunDiscSize, w);
        o.SunDiscIntensity = Lerp(a.SunDiscIntensity, b.SunDiscIntensity, w);
        o.SunBeamsWidth = Lerp(a.SunBeamsWidth, b.SunBeamsWidth, w);
        o.SunBeamsHeight = Lerp(a.SunBeamsHeight, b.SunBeamsHeight, w);
        o.SunBeamsIntensity = Lerp(a.SunBeamsIntensity, b.SunBeamsIntensity, w);
        o.SunGlareIntensity = Lerp(a.SunGlareIntensity, b.SunGlareIntensity, w);
        o.SunGlareSize = Lerp(a.SunGlareSize, b.SunGlareSize, w);
        o.LightRigXyRotation = Lerp(a.LightRigXyRotation, b.LightRigXyRotation, w);

        ResolveTexturePair(
            a.SkyOverlayTextureHash, a.HasSkyOverlayTexture,
            b.SkyOverlayTextureHash, b.HasSkyOverlayTexture,
            w, out uint overlay0, out uint overlay1, out float overlayBlend);
        o.HasSkyOverlayTexture = overlay0 != 0u;
        o.SkyOverlayTextureHash = overlay0;
        o.SkyOverlayTextureHash1 = overlay1;
        o.SkyOverlayBlend = overlayBlend;
        o.MoonTextureHash = near.MoonTextureHash;
        o.MoonGlareTextureHash = near.MoonGlareTextureHash;
        o.SunDiscTextureHash = near.SunDiscTextureHash;
        o.SunBeamsTextureHash = near.SunBeamsTextureHash;
        o.SunGlareTextureHash = near.SunGlareTextureHash;
        o.SourceTimeOfDay = -1.0f;
        o.Revision++;

        LerpInto(a.SkyColour, b.SkyColour, w, o.SkyColour);
        LerpInto(a.ComplementaryColour, b.ComplementaryColour, w, o.ComplementaryColour);
        LerpInto(a.SunsetColour, b.SunsetColour, w, o.SunsetColour);
        LerpInto(a.FogColour, b.FogColour, w, o.FogColour);
        LerpInto(a.MainLightColour, b.MainLightColour, w, o.MainLightColour);
        LerpInto(a.SunDiscColour, b.SunDiscColour, w, o.SunDiscColour);
        for (int i = 0; i < 4; i++)
        {
            o.MainLightElevation[i] =
                Lerp(a.MainLightElevation[i], b.MainLightElevation[i], w);
        }

        return o;
    }

    public static CloudTheme BlendClouds(CloudTheme a, CloudTheme b, float w) =>
        BlendCloudsInto(a, b, w, new CloudTheme());

    /// <summary>
    /// <see cref="BlendClouds"/> written into <paramref name="o"/>, every field of it, so a kept
    /// instance comes out as a new one would.
    /// </summary>
    public static CloudTheme BlendCloudsInto(CloudTheme a, CloudTheme b, float w, CloudTheme o)
    {
        CloudTheme near = w < 0.5f ? a : b;
        o.HasAny = a.HasAny || b.HasAny;

        int count = 0;
        for (int i = 0; i < 4; i++)
        {
            CloudLayerTheme la = a.Layers[i];
            CloudLayerTheme lb = b.Layers[i];
            CloudLayerTheme lo = o.Layers[i];
            CloudLayerTheme ln = near.Layers[i];

            lo.Enabled = la.Enabled || lb.Enabled;
            lo.HasDensityMap = ln.HasDensityMap;
            lo.DensityMapHash = ln.DensityMapHash;
            if (!ln.HasDensityMap)
            {
                CloudLayerTheme other = near == a ? lb : la;
                lo.HasDensityMap = other.HasDensityMap;
                lo.DensityMapHash = other.DensityMapHash;
            }

            lo.HasPosition = la.HasPosition || lb.HasPosition;
            lo.HasSize = la.HasSize || lb.HasSize;
            lo.HasTextureScale = la.HasTextureScale || lb.HasTextureScale;
            lo.HasVelocity = la.HasVelocity || lb.HasVelocity;
            lo.HasHeight = la.HasHeight || lb.HasHeight;
            lo.HasTransparency = la.HasTransparency || lb.HasTransparency;
            lo.HasBrightness = la.HasBrightness || lb.HasBrightness;
            lo.HasAmbient = la.HasAmbient || lb.HasAmbient;
            lo.HasNormalStrength = la.HasNormalStrength || lb.HasNormalStrength;
            lo.HasTranslucencyStrength =
                la.HasTranslucencyStrength || lb.HasTranslucencyStrength;

            float ta = la.Enabled ? la.Transparency : 0f;
            float tb = lb.Enabled ? lb.Transparency : 0f;
            lo.Transparency = Lerp(ta, tb, w);

            lo.PositionX = LerpGeom(
                la.PositionX, lb.PositionX, la.Enabled, lb.Enabled, w);
            lo.PositionY = LerpGeom(
                la.PositionY, lb.PositionY, la.Enabled, lb.Enabled, w);
            lo.SizeX = LerpGeom(la.SizeX, lb.SizeX, la.Enabled, lb.Enabled, w);
            lo.SizeY = LerpGeom(la.SizeY, lb.SizeY, la.Enabled, lb.Enabled, w);
            lo.TextureScaleX = LerpGeom(
                la.TextureScaleX, lb.TextureScaleX, la.Enabled, lb.Enabled, w);
            lo.TextureScaleY = LerpGeom(
                la.TextureScaleY, lb.TextureScaleY, la.Enabled, lb.Enabled, w);
            lo.VelocityX = LerpGeom(la.VelocityX, lb.VelocityX, la.Enabled, lb.Enabled, w);
            lo.VelocityY = LerpGeom(la.VelocityY, lb.VelocityY, la.Enabled, lb.Enabled, w);
            lo.Height = LerpGeom(la.Height, lb.Height, la.Enabled, lb.Enabled, w);
            lo.Brightness = LerpGeom(la.Brightness, lb.Brightness, la.Enabled, lb.Enabled, w);
            lo.AmbientLight = LerpGeom(
                la.AmbientLight, lb.AmbientLight, la.Enabled, lb.Enabled, w);
            lo.NormalStrength = LerpGeom(
                la.NormalStrength, lb.NormalStrength, la.Enabled, lb.Enabled, w);
            lo.TranslucencyStrength = LerpGeom(
                la.TranslucencyStrength, lb.TranslucencyStrength,
                la.Enabled, lb.Enabled, w);

            if (lo.Enabled)
            {
                count++;
            }
        }

        o.LayerCount = count;
        return o;
    }

    public static LightingTheme BlendLighting(LightingTheme a, LightingTheme b, float w) =>
        BlendLightingInto(a, b, w, new LightingTheme());

    /// <summary>
    /// <see cref="BlendLighting"/> written into <paramref name="o"/>, every field of it, so a kept
    /// instance comes out as a new one would.
    /// </summary>
    public static LightingTheme BlendLightingInto(LightingTheme a, LightingTheme b, float w, LightingTheme o)
    {
        o.HasAny = a.HasAny || b.HasAny;
        o.HasMainLightColour = a.HasMainLightColour || b.HasMainLightColour;
        o.HasMainLightShadowed = a.HasMainLightShadowed || b.HasMainLightShadowed;
        o.HasAmbientColour = a.HasAmbientColour || b.HasAmbientColour;
        o.HasLightmapColour = a.HasLightmapColour || b.HasLightmapColour;
        o.HasDarkeningColour = a.HasDarkeningColour || b.HasDarkeningColour;

        // SunIntensity is NOT blended here — it is registered against the Sky group, not
        // Lighting, so it rides on SkyTheme and BlendSky already interpolates it.
        o.MainLightShadowed = Lerp(a.MainLightShadowed, b.MainLightShadowed, w);

        // The painted weight rides along. Both ends of a step are folded with the same
        // painted layers (Reevaluate folds the start AND the end theme), and the frame
        // evaluation reads PaintedWeight for the authored-ambient take-over and the sky
        // tether (SkylightWeight = 1 − PaintedWeight); dropped here, every frame between
        // two re-evaluations would run unpainted.
        o.PaintedWeight = Lerp(a.PaintedWeight, b.PaintedWeight, w);
        o.SourceTimeOfDay = a.SourceTimeOfDay;

        LerpInto(a.MainLightColour, b.MainLightColour, w, o.MainLightColour);
        LerpInto(a.AmbientColour, b.AmbientColour, w, o.AmbientColour);
        LerpInto(a.LightmapColour, b.LightmapColour, w, o.LightmapColour);
        LerpInto(a.DarkeningColour, b.DarkeningColour, w, o.DarkeningColour);
        return o;
    }

    private static float LerpGeom(float a, float b, bool hasA, bool hasB, float w)
    {
        if (hasA && hasB)
        {
            return Lerp(a, b, w);
        }

        return hasA ? a : b;
    }

    /// <summary>
    /// Blends two day-set entries for a field ONE OF THEM MAY NOT STATE.
    /// </summary>
    /// <remarks>
    /// THE GUEST DOES NOT LERP UNSTATED FIELDS TOWARD ZERO, and a plain lerp does. Its blend
    /// carries a presence flag per slot and weights the source by it (<c>sub_821D8588</c>):
    ///
    ///     821d8608  lfsx    f0, r10, r28        ; the SOURCE's presence flag
    ///     821d860c  fnmsubs f13, f0, f30, f31   ; 1 - srcFlag*weight
    ///     821d862c  vmulfp128 v8, v0, v11       ; src * weight
    ///     821d8630  vmaddfp   v7, v13, v8, v9
    ///
    /// so a source that does not state the slot contributes nothing AND does not scale the
    /// destination down — the value from the entry that does state it survives intact. With both
    /// flags set this reduces to exactly the lerp below, which is why the difference only shows on
    /// a partially-stated day set.
    ///
    /// It bites hardest on fog. `FarDistance` sits in the denominator of the optical-depth power
    /// law and inside the logarithm that solves its exponent, so dragging it from a stated 2000
    /// toward an unstated 0 does not thin the fog proportionally — it collapses the far range and
    /// the depth runs away. That reads as a wall of fog with a curve that is arithmetically
    /// correct.
    ///
    /// APPLIED TO THE FOG FIELDS ONLY, so far. The other three dozen fields here have the same
    /// defect and want the same treatment; they are left alone in this pass because none of them
    /// has been shown to misbehave and changing the sky and light blend on suspicion is how a fix
    /// for one thing becomes a regression in another.
    /// </remarks>
    private static float LerpStated(bool aHas, float a, bool bHas, float b, float w)
    {
        if (aHas && bHas)
        {
            return Lerp(a, b, w);
        }

        if (aHas)
        {
            return a;
        }

        return bHas ? b : 0f;
    }

    private static float Lerp(float a, float b, float w)
    {
        if (!float.IsFinite(a))
        {
            return b;
        }

        if (!float.IsFinite(b))
        {
            return a;
        }

        return a + ((b - a) * w);
    }

    private static void LerpInto(float[] a, float[] b, float w, float[] target)
    {
        for (int i = 0; i < target.Length && i < a.Length && i < b.Length; i++)
        {
            target[i] = Lerp(a[i], b[i], w);
        }
    }
}
