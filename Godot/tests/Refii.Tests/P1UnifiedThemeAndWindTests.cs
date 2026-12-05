namespace Refii.Tests;

using System;
using System.Collections.Generic;
using System.Text;
using GdUnit4;
using Godot;
using Refii.Core;
using Refii.Gdb;
using Refii.Level;
using Refii.Models;
using static GdUnit4.Assertions;

/// <summary>
/// Headless unit tests for P1.1 &amp; P1.2: F2 painted sky overlay override fix,
/// F3 <c>CarriesEnvThemes</c> painted sky timeline resolution, 2-slot crossfade pairs
/// on <see cref="SkyTheme"/> &amp; <see cref="WaterTheme"/>, <see cref="WeatherTheme"/> blending,
/// and deterministic <see cref="Engine_HostWind"/> progression.
/// </summary>
[TestSuite]
public sealed class P1UnifiedThemeAndWindTests
{
    private static uint FloatBits(float v) => unchecked((uint)BitConverter.SingleToInt32Bits(v));

    [AfterTest]
    public void ResetWind() => Engine_HostWind.Reset();

    [TestCase]
    public void ApplySkyRecord_OverridesOnly_ExtractsSkyOverlayTextureHash()
    {
        var db = new GdbPatchDatabase();
        const uint baseTexHash = 0x5A110001u;
        const uint overlayTexHash = 0x5A112233u;
        const uint moonTexHash = 0x5A114455u;
        db.Names[baseTexHash] = "art/textures/sky/base_overlay.tex";
        db.Names[overlayTexHash] = "art/textures/sky/painted_overlay.tex";
        db.Names[moonTexHash] = "art/textures/sky/base_moon.tex";

        // Base template sky record states both SkyOverlayTexture and MoonTexture.
        const uint baseSkyHash = 0x41000000u;
        var baseSkyRec = new GdbPatchEntry(baseSkyHash, 0x01);
        baseSkyRec.Properties.Add(new GdbPatchProperty(EnvHash.SkyOverlayTexture, GdbFieldType.String, baseTexHash));
        baseSkyRec.Properties.Add(new GdbPatchProperty(EnvHash.MoonTexture, GdbFieldType.String, moonTexHash));
        db.Entries.Add(baseSkyRec);

        // Child sky record overrides ONLY SkyOverlayTexture (CountField == 2 for overlay, 1 for moon).
        const uint skyRecordHash = 0x41000001u;
        var skyRec = new GdbPatchEntry(skyRecordHash, 0x01);
        skyRec.Properties.Add(new GdbPatchProperty(GdbView.HashParent, GdbFieldType.Reference, baseSkyHash));
        skyRec.Properties.Add(new GdbPatchProperty(EnvHash.SkyOverlayTexture, GdbFieldType.String, overlayTexHash));
        db.Entries.Add(skyRec);

        // DaySet containing Keyframe[0] referencing ThemeRecord -> Sky -> skyRecordHash.
        const uint themeHash = 0x41000002u;
        var themeRec = new GdbPatchEntry(themeHash, 0x01);
        themeRec.Properties.Add(new GdbPatchProperty(EnvHash.Sky, GdbFieldType.Reference, skyRecordHash));
        db.Entries.Add(themeRec);

        const uint keyframeHash = 0x41000003u;
        var keyRec = new GdbPatchEntry(keyframeHash, 0x01);
        keyRec.Properties.Add(new GdbPatchProperty(EnvHash.TimeOfDay, GdbFieldType.Float, FloatBits(12.0f)));
        keyRec.Properties.Add(new GdbPatchProperty(EnvHash.Theme, GdbFieldType.Reference, themeHash));
        db.Entries.Add(keyRec);

        const uint daySetHash = 0x41000004u;
        var dsRec = new GdbPatchEntry(daySetHash, 0x01);
        dsRec.Properties.Add(new GdbPatchProperty(0x41000099u, GdbFieldType.Reference, keyframeHash));
        db.Entries.Add(dsRec);

        byte[] gdbBytes = GdbWriter.Serialize(db);
        bool ok = Engine_EnvironmentTheme.TryExtractSky(new[] { gdbBytes }, 0.5f, daySetHash, out SkyTheme painted);

        AssertThat(ok).IsTrue();
        AssertThat(painted.HasSkyOverlayTexture).IsTrue();
        AssertThat(painted.SkyOverlayTextureHash).IsNotEqual(0u);
        AssertThat(painted.HasMoonTexture).IsFalse();
    }

    [TestCase]
    public void TryExtractSkyBlended_F3EnvThemes_ResolvesPaintedDaySetById()
    {
        const uint paintedId = 0x00A1B2C3u;
        const string levelXml = """
            <EnvironmentTheme version="1">
              <ThemeParams>
                <ThemeParam Name="Sky Colour" param_type="rgbcolour">
                  <TimelineItem><Time>0</Time><Value><X>0.2</X><Y>0.3</Y><Z>0.4</Z></Value></TimelineItem>
                </ThemeParam>
              </ThemeParams>
            </EnvironmentTheme>
            """;
        const string paintedXml = """
            <EnvironmentTheme version="1">
              <ThemeParams>
                <ThemeParam Name="Sky Colour" param_type="rgbcolour">
                  <TimelineItem><Time>0</Time><Value><X>0.9</X><Y>0.1</Y><Z>0.05</Z></Value></TimelineItem>
                </ThemeParam>
              </ThemeParams>
            </EnvironmentTheme>
            """;
        const string mapTxt = """
            version=1
            00A1B2C3
            PaintedBloodstone
            data\newenvironmentthemes\paintedbloodstone.envtheme
            false
            """;

        byte[] levelXmlBytes = Encoding.UTF8.GetBytes(levelXml);
        byte[] paintedXmlBytes = Encoding.UTF8.GetBytes(paintedXml);
        byte[] mapBytes = Encoding.Latin1.GetBytes(mapTxt);

        byte[]? ReadFile(string path)
        {
            string p = path.Replace('\\', '/').ToLowerInvariant();
            if (p.EndsWith("environmentthememap.txt", StringComparison.Ordinal)) return mapBytes;
            if (p.EndsWith("paintedbloodstone.envtheme", StringComparison.Ordinal)) return paintedXmlBytes;
            return null;
        }

        var chain = new List<byte[]> { levelXmlBytes };
        Engine_EnvThemeFile.AppendLevelThemes(null, ReadFile, chain);

        AssertThat(Engine_EnvironmentTheme.CarriesEnvThemes(chain)).IsTrue();
        AssertThat(Engine_ThemeTimeline.TryExtractSkyBlended(chain, 0.5f, paintedId, out SkyTheme resolved)).IsTrue();
        AssertThat(resolved.HasSkyColour).IsTrue();
        AssertThat(resolved.SkyColour[0]).IsGreater(0.8f);
        AssertThat(resolved.SkyColour[1]).IsLess(0.2f);
    }

    [TestCase]
    public void TexturePairCrossfade_And_WeatherBlend_InterpolateCleanly()
    {
        var skyA = new SkyTheme { HasAny = true, HasSkyOverlayTexture = true, SkyOverlayTextureHash = 0x11111111u };
        var skyB = new SkyTheme { HasAny = true, HasSkyOverlayTexture = true, SkyOverlayTextureHash = 0x22222222u };

        SkyTheme blendedLow = Engine_ThemeTimeline.BlendSky(skyA, skyB, 0.25f);
        AssertThat(blendedLow.SkyOverlayTextureHash).IsEqual(0x11111111u);
        AssertThat(blendedLow.SkyOverlayTextureHash1).IsEqual(0x22222222u);
        AssertThat(Math.Abs(blendedLow.SkyOverlayBlend - 0.25f)).IsLess(1e-5f);

        SkyTheme blendedHigh = Engine_ThemeTimeline.BlendSky(skyA, skyB, 0.75f);
        AssertThat(blendedHigh.SkyOverlayTextureHash).IsEqual(0x22222222u);
        AssertThat(blendedHigh.SkyOverlayTextureHash1).IsEqual(0x11111111u);
        AssertThat(Math.Abs(blendedHigh.SkyOverlayBlend - 0.25f)).IsLess(1e-5f);

        var wA = new WeatherTheme
        {
            HasAny = true,
            HasWind = true,
            HasGroundMist = true,
            WindStrengthMin = 2f,
            WindStrengthMax = 4f,
            GroundMistStrength = 0.5f,
        };
        var wB = new WeatherTheme
        {
            HasAny = true,
            HasWind = true,
            HasGroundMist = true,
            WindStrengthMin = 6f,
            WindStrengthMax = 8f,
            GroundMistStrength = 1.5f,
        };
        WeatherTheme wOut = Engine_ThemeTimeline.BlendWeatherInto(wA, wB, 0.5f, new WeatherTheme());
        AssertThat(wOut.HasWind).IsTrue();
        AssertThat(Math.Abs(wOut.WindStrengthMin - 4f)).IsLess(1e-5f);
        AssertThat(Math.Abs(wOut.WindStrengthMax - 6f)).IsLess(1e-5f);
        AssertThat(Math.Abs(wOut.GroundMistStrength - 1.0f)).IsLess(1e-5f);
    }

    [TestCase]
    public void HostWind_DeterministicSimulationStepAndZeroDeltaInvariant()
    {
        var weather = new WeatherTheme
        {
            HasAny = true,
            HasWind = true,
            WindStrengthMin = 3f,
            WindStrengthMax = 6f,
            WindStrengthVariation = 1f,
            WindXyRotationMin = 15f,
            WindXyRotationMax = 45f,
            WindElevationMin = -5f,
            WindElevationMax = 10f,
            WindChangeFrequency = 1.0f,
            WindChangeDuration = 0.5f,
            WindDirectionVariation = 12f,
        };

        Engine_HostWind.Reset();
        Engine_HostWind.Step(0.0f, weather, out Vector3 d0, out float s0, out _, out float c0, out float p0);
        AssertThat(MathF.Abs(d0.Length() - 1f)).IsLess(1e-4f);
        AssertThat(c0).IsEqual(0f);
        AssertThat(p0).IsEqual(0f);

        Engine_HostWind.Step(0.25f, weather, out Vector3 d1, out float s1, out float ts1, out float c1, out float p1);
        AssertThat(MathF.Abs(d1.Length() - 1f)).IsLess(1e-4f);
        AssertThat(s1 >= 2f && s1 <= 7f).IsTrue();
        AssertThat(ts1).IsEqual(s1);
        AssertThat(c1).IsGreater(0f);
        AssertThat(p1).IsGreater(0f);

        // Zero delta freezes tree clocks.
        Engine_HostWind.Step(0.0f, weather, out _, out _, out _, out float cFreeze, out float pFreeze);
        AssertThat(cFreeze).IsEqual(c1);
        AssertThat(pFreeze).IsEqual(p1);
    }
}
