using System;
using System.Collections.Generic;
using Refii.Gdb;

namespace Refii.Level;

public sealed class SkyTheme
{
    public bool HasAny { get; set; }
    public bool HasSkyColour { get; set; }
    public bool HasComplementaryColour { get; set; }
    public bool HasSunsetColour { get; set; }
    public bool HasFogColour { get; set; }
    public bool HasSunIntensity { get; set; }
    public bool HasRayleigh { get; set; }
    public bool HasMie { get; set; }
    public bool HasComplementaryBias { get; set; }
    public bool HasNearFog { get; set; }
    public bool HasFarFog { get; set; }
    public bool HasNearDistance { get; set; }
    public bool HasNearDensity { get; set; }
    public bool HasFarDistance { get; set; }
    public bool HasFarDensity { get; set; }
    public bool HasCloseFogMaxDistance { get; set; }
    public bool HasFoggingStart { get; set; }
    public bool HasSunAxis { get; set; }
    public bool HasMoonAxis { get; set; }
    public bool HasMoonParams { get; set; }
    public bool HasStarBrightness { get; set; }
    public bool HasMainLightColour { get; set; }
    public bool HasSkyOverlayTexture { get; set; }
    public bool HasMoonTexture { get; set; }
    public bool HasMoonGlareTexture { get; set; }
    public bool HasSunDiscTexture { get; set; }
    public bool HasSunBeamsTexture { get; set; }
    public bool HasSunGlareTexture { get; set; }
    public bool HasSunDiscParams { get; set; }
    public bool HasSunDiscColour { get; set; }
    public bool HasSunBeams { get; set; }
    public bool HasSunGlare { get; set; }

    public float[] SkyColour { get; } = { 0.42f, 0.56f, 0.76f };
    public float[] ComplementaryColour { get; } = { 0.72f, 0.64f, 0.54f };
    public float[] SunsetColour { get; } = { 1.0f, 0.47f, 0.22f };
    public float[] FogColour { get; } = { 0.48f, 0.55f, 0.62f };
    public float[] MainLightColour { get; } = { 1.0f, 1.0f, 1.0f };
    public float[] SunDiscColour { get; } = { 1.0f, 1.0f, 1.0f };

    public float SunIntensity { get; set; } = 1.0f;
    public float Rayleigh { get; set; } = 1.0f;
    public float Mie { get; set; } = 1.0f;
    public float ComplementaryBias { get; set; } = 0.35f;
    public float NearDistance { get; set; } = 10f;
    public float NearDensity { get; set; } = 0.3f;
    public float FarDistance { get; set; } = 100f;
    public float FarDensity { get; set; } = 0.3f;
    public float CloseFogMaxDistance { get; set; } = 100f;
    public float FoggingStart { get; set; } = 1000000f;
    public float SunAxisElevation { get; set; } = 26.0f;
    public float SunAxisZOffset { get; set; }
    public float SunAxisXyRotation { get; set; }
    public float MainLightTimeFactor { get; set; } = 1.0f;

    /// <summary>
    /// The main light's elevation at 0, 6, 12 and 18 hours, IN DEGREES.
    ///
    /// The sun's height is authored as four keyframes and cosine-blended between them; it is
    /// not derived from a single axis tilt. `sub_821DF670` reads them at theme+864/880/896/912
    /// and converts with 0.017453292, which is what proves the unit.
    /// </summary>
    /// <remarks>
    /// THE DEFAULTS ARE THE GUEST'S OWN AND THEY ARE NOT ALL THE SAME. <c>sub_82A45DD0</c> states
    /// all four — 50, 20, 70, 20 — at 0x82A46554/64/74/80, and marks them stated, so the guest
    /// always has a real arc: low at midnight, lower at dawn, high at noon, low again at dusk.
    ///
    /// Four copies of 26 was a host invention standing in for values nobody had read, and it makes
    /// the sun hold one elevation all day — no arc at all, which is the one shape a sun never has.
    /// </remarks>
    public float[] MainLightElevation { get; } = { 50.0f, 20.0f, 70.0f, 20.0f };

    public bool HasMainLightElevation { get; set; }

    /// <summary>The light rig's Z rotation, in degrees. The ONLY azimuth offset the main
    /// light gets — SunAxisXYRotationOffset belongs to a different vector.</summary>
    public float LightRigXyRotation { get; set; }
    public float MoonIntensity { get; set; } = 1.0f;
    public float MoonSize { get; set; } = 1.0f;
    public float MoonGlareIntensity { get; set; }
    public float MoonGlareSize { get; set; } = 1.0f;
    public float MoonTransparency { get; set; } = 1.0f;
    public float MoonAxisElevation { get; set; } = 26.0f;
    public float MoonAxisZOffset { get; set; }
    public float MoonAxisXyRotation { get; set; }
    public float StarBrightness { get; set; }
    public float SunDiscSize { get; set; } = 1.0f;
    public float SunDiscIntensity { get; set; } = 1.0f;
    public float SunBeamsWidth { get; set; } = 1.0f;
    public float SunBeamsHeight { get; set; } = 1.0f;
    public float SunBeamsIntensity { get; set; }
    public float SunGlareIntensity { get; set; }
    public float SunGlareSize { get; set; } = 1.0f;
    public float SourceTimeOfDay { get; set; } = -1.0f;

    public uint SkyOverlayTextureHash { get; set; }
    public uint SkyOverlayTextureHash1 { get; set; }
    public float SkyOverlayBlend { get; set; }
    public uint MoonTextureHash { get; set; }
    public uint MoonGlareTextureHash { get; set; }
    public uint SunDiscTextureHash { get; set; }
    public uint SunBeamsTextureHash { get; set; }
    public uint SunGlareTextureHash { get; set; }

    /// <summary>Copies all values from <paramref name="src"/> into this instance in place (zero allocations).</summary>
    public void CopyFrom(SkyTheme src)
    {
        HasAny = src.HasAny;
        HasSkyColour = src.HasSkyColour;
        HasComplementaryColour = src.HasComplementaryColour;
        HasSunsetColour = src.HasSunsetColour;
        HasFogColour = src.HasFogColour;
        HasSunIntensity = src.HasSunIntensity;
        HasRayleigh = src.HasRayleigh;
        HasMie = src.HasMie;
        HasComplementaryBias = src.HasComplementaryBias;
        HasNearFog = src.HasNearFog;
        HasFarFog = src.HasFarFog;
        HasNearDistance = src.HasNearDistance;
        HasNearDensity = src.HasNearDensity;
        HasFarDistance = src.HasFarDistance;
        HasFarDensity = src.HasFarDensity;
        HasCloseFogMaxDistance = src.HasCloseFogMaxDistance;
        HasFoggingStart = src.HasFoggingStart;
        HasSunAxis = src.HasSunAxis;
        HasMoonAxis = src.HasMoonAxis;
        HasMoonParams = src.HasMoonParams;
        HasStarBrightness = src.HasStarBrightness;
        HasMainLightColour = src.HasMainLightColour;
        HasSkyOverlayTexture = src.HasSkyOverlayTexture;
        HasMoonTexture = src.HasMoonTexture;
        HasMoonGlareTexture = src.HasMoonGlareTexture;
        HasSunDiscTexture = src.HasSunDiscTexture;
        HasSunBeamsTexture = src.HasSunBeamsTexture;
        HasSunGlareTexture = src.HasSunGlareTexture;
        HasSunDiscParams = src.HasSunDiscParams;
        HasSunDiscColour = src.HasSunDiscColour;
        HasSunBeams = src.HasSunBeams;
        HasSunGlare = src.HasSunGlare;
        HasMainLightElevation = src.HasMainLightElevation;

        Array.Copy(src.SkyColour, SkyColour, 3);
        Array.Copy(src.ComplementaryColour, ComplementaryColour, 3);
        Array.Copy(src.SunsetColour, SunsetColour, 3);
        Array.Copy(src.FogColour, FogColour, 3);
        Array.Copy(src.MainLightColour, MainLightColour, 3);
        Array.Copy(src.SunDiscColour, SunDiscColour, 3);
        Array.Copy(src.MainLightElevation, MainLightElevation, 4);

        SunIntensity = src.SunIntensity;
        Rayleigh = src.Rayleigh;
        Mie = src.Mie;
        ComplementaryBias = src.ComplementaryBias;
        NearDistance = src.NearDistance;
        NearDensity = src.NearDensity;
        FarDistance = src.FarDistance;
        FarDensity = src.FarDensity;
        CloseFogMaxDistance = src.CloseFogMaxDistance;
        FoggingStart = src.FoggingStart;
        SunAxisElevation = src.SunAxisElevation;
        SunAxisZOffset = src.SunAxisZOffset;
        SunAxisXyRotation = src.SunAxisXyRotation;
        MainLightTimeFactor = src.MainLightTimeFactor;
        LightRigXyRotation = src.LightRigXyRotation;
        MoonIntensity = src.MoonIntensity;
        MoonSize = src.MoonSize;
        MoonGlareIntensity = src.MoonGlareIntensity;
        MoonGlareSize = src.MoonGlareSize;
        MoonTransparency = src.MoonTransparency;
        MoonAxisElevation = src.MoonAxisElevation;
        MoonAxisZOffset = src.MoonAxisZOffset;
        MoonAxisXyRotation = src.MoonAxisXyRotation;
        StarBrightness = src.StarBrightness;
        SunDiscSize = src.SunDiscSize;
        SunDiscIntensity = src.SunDiscIntensity;
        SunBeamsWidth = src.SunBeamsWidth;
        SunBeamsHeight = src.SunBeamsHeight;
        SunBeamsIntensity = src.SunBeamsIntensity;
        SunGlareIntensity = src.SunGlareIntensity;
        SunGlareSize = src.SunGlareSize;
        SourceTimeOfDay = src.SourceTimeOfDay;

        SkyOverlayTextureHash = src.SkyOverlayTextureHash;
        SkyOverlayTextureHash1 = src.SkyOverlayTextureHash1;
        SkyOverlayBlend = src.SkyOverlayBlend;
        MoonTextureHash = src.MoonTextureHash;
        MoonGlareTextureHash = src.MoonGlareTextureHash;
        SunDiscTextureHash = src.SunDiscTextureHash;
        SunBeamsTextureHash = src.SunBeamsTextureHash;
        SunGlareTextureHash = src.SunGlareTextureHash;
        Revision++;
    }

    /// <summary>
    /// Bumped each time a kept instance is blended over in place
    /// (<see cref="Engine_ThemeTimeline.BlendSkyInto"/>). With the reference, what says two reads
    /// saw the same theme: a cache keyed on the reference alone would take a rewritten one for
    /// the one it saw.
    /// </summary>
    public int Revision { get; set; }
}

public sealed class WeatherTheme
{
    public bool HasAny { get; set; }
    public bool HasRain { get; set; }
    public bool HasSnow { get; set; }
    public bool HasWind { get; set; }
    public bool HasGroundMist { get; set; }

    public float RainDensity { get; set; }
    public float RainSize { get; set; }
    public float SnowFallSpeed { get; set; }
    public float SnowSize { get; set; }

    public float WindStrengthMin { get; set; }
    public float WindStrengthMax { get; set; }
    public float WindStrengthVariation { get; set; }
    public float WindXyRotationMin { get; set; }
    public float WindXyRotationMax { get; set; }
    public float WindElevationMin { get; set; }
    public float WindElevationMax { get; set; }
    public float WindChangeFrequency { get; set; }
    public float WindChangeDuration { get; set; }
    public float WindDirectionVariation { get; set; }

    public float GroundMistStrength { get; set; }
    public float SourceTimeOfDay { get; set; } = -1.0f;

    public void CopyFrom(WeatherTheme src)
    {
        HasAny = src.HasAny;
        HasRain = src.HasRain;
        HasSnow = src.HasSnow;
        HasWind = src.HasWind;
        HasGroundMist = src.HasGroundMist;
        RainDensity = src.RainDensity;
        RainSize = src.RainSize;
        SnowFallSpeed = src.SnowFallSpeed;
        SnowSize = src.SnowSize;
        WindStrengthMin = src.WindStrengthMin;
        WindStrengthMax = src.WindStrengthMax;
        WindStrengthVariation = src.WindStrengthVariation;
        WindXyRotationMin = src.WindXyRotationMin;
        WindXyRotationMax = src.WindXyRotationMax;
        WindElevationMin = src.WindElevationMin;
        WindElevationMax = src.WindElevationMax;
        WindChangeFrequency = src.WindChangeFrequency;
        WindChangeDuration = src.WindChangeDuration;
        WindDirectionVariation = src.WindDirectionVariation;
        GroundMistStrength = src.GroundMistStrength;
        SourceTimeOfDay = src.SourceTimeOfDay;
    }
}

public sealed class CloudLayerTheme
{
    public bool Enabled { get; set; }
    public bool HasDensityMap { get; set; }
    public bool HasPosition { get; set; }
    public bool HasSize { get; set; }
    public bool HasTextureScale { get; set; }
    public bool HasVelocity { get; set; }
    public bool HasHeight { get; set; }
    public bool HasTransparency { get; set; }
    public bool HasBrightness { get; set; }
    public bool HasAmbient { get; set; }
    public bool HasNormalStrength { get; set; }
    public bool HasTranslucencyStrength { get; set; }

    public uint DensityMapHash { get; set; }
    public float PositionX { get; set; }
    public float PositionY { get; set; }
    public float SizeX { get; set; }
    public float SizeY { get; set; }
    public float TextureScaleX { get; set; } = 0.001f;
    public float TextureScaleY { get; set; } = 0.001f;
    public float VelocityX { get; set; }
    public float VelocityY { get; set; }
    public float Height { get; set; }
    public float Transparency { get; set; }
    public float Brightness { get; set; }
    public float AmbientLight { get; set; }
    public float NormalStrength { get; set; }
    public float TranslucencyStrength { get; set; }

    public CloudLayerTheme Clone() => (CloudLayerTheme)MemberwiseClone();

    public void CopyFrom(CloudLayerTheme src)
    {
        Enabled = src.Enabled;
        HasDensityMap = src.HasDensityMap;
        HasPosition = src.HasPosition;
        HasSize = src.HasSize;
        HasTextureScale = src.HasTextureScale;
        HasVelocity = src.HasVelocity;
        HasHeight = src.HasHeight;
        HasTransparency = src.HasTransparency;
        HasBrightness = src.HasBrightness;
        HasAmbient = src.HasAmbient;
        HasNormalStrength = src.HasNormalStrength;
        HasTranslucencyStrength = src.HasTranslucencyStrength;
        DensityMapHash = src.DensityMapHash;
        PositionX = src.PositionX;
        PositionY = src.PositionY;
        SizeX = src.SizeX;
        SizeY = src.SizeY;
        TextureScaleX = src.TextureScaleX;
        TextureScaleY = src.TextureScaleY;
        VelocityX = src.VelocityX;
        VelocityY = src.VelocityY;
        Height = src.Height;
        Transparency = src.Transparency;
        Brightness = src.Brightness;
        AmbientLight = src.AmbientLight;
        NormalStrength = src.NormalStrength;
        TranslucencyStrength = src.TranslucencyStrength;
    }
}

public sealed class CloudTheme
{
    public bool HasAny { get; set; }

    public int LayerCount { get; set; }

    public CloudLayerTheme[] Layers { get; } =
    {
        new(), new(), new(), new(),
    };

    public float SourceTimeOfDay { get; set; } = -1.0f;

    public void CopyFrom(CloudTheme src)
    {
        HasAny = src.HasAny;
        LayerCount = src.LayerCount;
        SourceTimeOfDay = src.SourceTimeOfDay;
        for (int i = 0; i < 4; i++)
        {
            Layers[i].CopyFrom(src.Layers[i]);
        }
    }
}

public static class EnvHash
{
    public const uint Null = 0x811C9DC5;
    public const uint Clouds = 0x7439046F;
    public const uint Layer1 = 0x6A570941;
    public const uint Layer2 = 0x6A570942;
    public const uint Layer3 = 0x6A570943;
    public const uint Layer4 = 0x6A570944;
    public const uint DensityMap = 0x13821B7F;
    public const uint PositionX = 0x1E72B2E4;
    public const uint PositionY = 0x1E72B2E5;
    public const uint SizeX = 0x9C014CCE;
    public const uint SizeY = 0x9C014CCF;
    public const uint TextureScaleX = 0x0A8BA024;
    public const uint TextureScaleY = 0x0A8BA025;
    public const uint VelocityX = 0x5CE30740;
    public const uint VelocityY = 0x5CE30741;
    public const uint Height = 0xF47DB020;
    public const uint Transparency = 0x383FDB33;
    public const uint NormalStrength = 0xB5B0AE93;
    public const uint TranslucencyStrength = 0x114E67B1;
    public const uint Brightness = 0xC452018C;
    public const uint AmbientLight = 0x15DD1091;
    public const uint LevelData = 0x123F8AFD;
    public const uint EnvThemeGlobal = 0xAE17B958;
    public const uint EnvironmentThemeDaySet = 0x0843AB41;
    public const uint Theme = 0xB57E3290;
    public const uint TimeOfDay = 0x9723C2C9;
    public const uint Sky = 0x2420BFA4;
    public const uint Lighting = 0x0B152C5D;
    public const uint Fogging = 0xDDF56C9A;
    public const uint Wind = 0xBE284853;
    public const uint GroundMist = 0x65AA790F;
    public const uint SunRecord = 0x2620C36D;
    public const uint ToneMappingRecord = 0xE35DE525;
    public const uint DepthOfFieldRecord = 0x745C80F1;

    public const uint Red = 0x3A232172;
    public const uint Green = 0x608C9792;
    public const uint Blue = 0xB1911CC9;
    public const uint Factor = 0xBF21DA70;

    public const uint SunIntensity = 0xC868C0DC;
    public const uint SkyBetaRayleighMultiplier = 0x59837340;
    public const uint SkyBetaMieMultiplier = 0xD7FC122C;
    public const uint SkyColour = 0xD78A6E40;
    public const uint SkyComplementaryColour = 0x5CBE1462;
    public const uint SkyComplementaryColourBias = 0x2DA0C989;
    public const uint SunsetColour = 0x897262B7;
    public const uint SkyOverlayTexture = 0xF8C0DD95;
    public const uint MoonTexture = 0x20D88F43;
    public const uint MoonGlareTexture = 0xF2C7518C;
    public const uint DiscTexture = 0x6B29E8A3;

    public const uint SkyColourRed = 0x86B2D6AD;
    public const uint SkyColourGreen = 0x0E4C7541;
    public const uint SkyColourBlue = 0xFDCC27B4;
    public const uint SkyColourFactor = 0x1273DB31;
    public const uint SkyComplementaryColourRed = 0x507FFA3F;
    public const uint SkyComplementaryColourGreen = 0xDA12836B;
    public const uint SkyComplementaryColourBlue = 0x0593BF6A;
    public const uint SkyComplementaryColourFactor = 0xD433126B;
    public const uint SunsetColourRed = 0x896E8E84;
    public const uint SunsetColourGreen = 0x8FC37AA4;
    public const uint SunsetColourBlue = 0xCFED8B8F;
    public const uint SunsetColourFactor = 0xB2447252;
    public const uint CloseFogColour = 0x66353755;
    public const uint CloseFogColourRed = 0x2229E682;
    public const uint CloseFogColourGreen = 0x4D9D5A22;
    public const uint CloseFogColourBlue = 0x876515F9;
    public const uint CloseFogColourFactor = 0x010020C0;
    public const uint MainLightColour = 0x40A12D92;
    public const uint MainLightColourRed = 0x9F76036F;
    public const uint MainLightColourGreen = 0xE3D88F9B;
    public const uint MainLightColourBlue = 0x3E7D387A;
    public const uint MainLightColourFactor = 0xE67DD6DB;

    public const uint SunAxisElevation = 0x2682515B;
    public const uint SunAxisZOffset = 0x2EF474B9;
    public const uint SunAxisXyRotationOffset = 0x2E4D729C;
    public const uint TimeFactor = 0x703AEFF3;

    // Lighting group. FNV-1 of the property names the guest registers at 0x83289A7C onward.
    public const uint MainLightElevation0 = 0xFFC79021;
    public const uint MainLightElevation6 = 0xFFC79027;
    public const uint MainLightElevation12 = 0xC727E252;
    public const uint MainLightElevation18 = 0xC727E258;
    public const uint LightRigXyRotation = 0x3E2D0280;

    public const uint NearDistance = 0xDA3F7AAA;
    public const uint NearDensity = 0x91F00AC5;
    public const uint FarDistance = 0xFF154645;
    public const uint FarDensity = 0xE1DF20B4;
    public const uint CloseFogMaxDistance = 0xCC4BDF70;
    public const uint FoggingStart = 0x754D898A;

    public const uint MoonIntensity = 0x8DA685FD;
    public const uint MoonSize = 0x771E440D;
    public const uint MoonGlareIntensity = 0x326BAB3E;
    public const uint MoonGlareSize = 0x593E77C4;
    public const uint MoonTransparency = 0xAF2DDBD4;
    public const uint MoonAxisElevation = 0xF32010F6;
    public const uint MoonAxisZOffset = 0x425F14D0;
    public const uint MoonAxisXyRotationOffset = 0x695E86AB;
    public const uint StarBrightness = 0xE52870D8;

    public const uint DiscSize = 0x9C3FDEED;
    public const uint DiscIntensity = 0x7269BF5D;
    public const uint DiscColour = 0x40EBF67E;
    public const uint DiscColourRed = 0x33E4BA23;
    public const uint DiscColourGreen = 0x36D9C5CF;
    public const uint DiscColourBlue = 0xBC29377E;
    public const uint DiscColourFactor = 0x4BFBB0BF;
    public const uint SunBeamsWidth = 0x23777251;
    public const uint SunBeamsHeight = 0x7FA6150A;
    public const uint SunBeamsIntensity = 0x057D3A8A;
    public const uint SunBeamsTexture = 0xC5C32228;
    public const uint GlareIntensity = 0x7ADC8EE5;
    public const uint GlareSize = 0x57AF2EF5;
    public const uint GlareTexture = 0x495DCD2B;

    public const uint Strength = 0x6CC36A2E;
    public const uint RainDensity = 0x0043FE91;
    public const uint RainSize = 0xF2494D2C;
    public const uint SnowFallSpeed = 0x1C33AED8;
    public const uint SnowSize = 0xC5487977;
    public const uint WindStrengthMin = 0x467F5320;
    public const uint WindStrengthMax = 0x3E7F46CE;
    public const uint WindStrengthVariation = 0xEC5CF413;
    public const uint WindXyRotationMin = 0x8724E1D8;
    public const uint WindXyRotationMax = 0x8F24EE36;
    public const uint WindElevationMin = 0xD6C55ADC;
    public const uint WindElevationMax = 0xDEC56732;
    public const uint WindChangeFrequency = 0xA1C12827;
    public const uint WindChangeDuration = 0x5B45F873;
    public const uint WindDirectionVariation = 0x5B71ED9D;
}

public static partial class Engine_EnvironmentTheme
{

    private readonly record struct RecordRef(int Db, int Index, bool Valid);

        private static float FoldScalar(float a, float b, bool stated, float w) =>
            stated ? a + ((b - a) * w) : a;

        private static void FoldColour(float[] a, float[] b, bool stated, float w, float[] target)
        {
            for (int i = 0; i < 3; i++)
            {
                target[i] = stated ? a[i] + ((b[i] - a[i]) * w) : a[i];
            }
        }

    /// <summary>
    /// Every record in the chain that carries an <c>EnvironmentThemeDaySet</c>, with its name,
    /// its record type hash and the day set's entry times. The sweep prints it; the runtime
    /// selects the loaded level's own record rather than the first one found.
    /// </summary>
    public static List<(string Owner, uint Type, List<float> Times)> ListDaySetOwners(IReadOnlyList<byte[]> gdbs)
    {
        var rows = new List<(string, uint, List<float>)>();
        var extractor = Extractor.Create(gdbs);
        extractor?.CollectDaySetOwners(rows);
        return rows;
    }

    public static bool TryGetDaySetTimes(
        IReadOnlyList<byte[]> gdbs, out List<float> times)
    {
        times = new List<float>();
        var extractor = Extractor.Create(gdbs);
        if (extractor is null)
        {
            return false;
        }

        extractor.CollectDaySetTimes(times);
        times.Sort();
        return times.Count > 0;
    }

    /// <summary>
    /// The title's blended theme block at a time of day, for the classic look where no guest
    /// runs: 194 float4s (<see cref="Engine_ClassicThemeParams"/>) in <paramref name="values"/>.
    /// </summary>
    /// <remarks>
    /// THE TITLE'S OWN EVALUATION, verified in IDA. EnvThemeGlobal is loaded over the defaults
    /// (`sub_82A45DD0`, `sub_82A44D08`); the level's day set (`sub_82A46BD0`) is evaluated at the
    /// time by `sub_8218E2F0` — the entries either side of it, wrapping the day, at 1-f and f —
    /// and overlaid on the global per parameter by `sub_821D8588`: out = out * (1 - flag) + day,
    /// the flag being how much of the day set states that parameter. A loaded float is (v, 0, 0,
    /// 0); a colour (R, G, B) / 255 with w = 1, times Factor for type 2; a parameter whose group
    /// record is present but whose field is not is zero with flag 0; one whose group is missing
    /// is left as it was. Painted, weather and pushed themes are runtime layers and not here.
    /// </remarks>
    public static bool TryEvaluateClassic(IReadOnlyList<byte[]> gdbs, float dayFraction, float[] values)
    {
        if (values.Length < Engine_ClassicThemeParams.Count * 4)
        {
            return false;
        }
        Extractor? extractor = Extractor.Create(gdbs);
        return extractor is not null && extractor.EvaluateClassic(dayFraction, values);
    }

    public static bool TryEvaluateEnvThemes(
        IReadOnlyList<byte[]> gdbs, float time, out Engine_EnvThemeFile.Block block)
    {
        block = null!;
        var layers = new List<Engine_EnvThemeFile>();
        foreach (byte[] bytes in gdbs)
        {
            if (bytes is not null && Engine_EnvThemeFile.TryGet(bytes, out Engine_EnvThemeFile file))
            {
                layers.Add(file);
            }
        }

        if (layers.Count == 0)
        {
            return false;
        }

        block = Engine_EnvThemeFile.Evaluate(layers, time);
        return true;
    }

}
