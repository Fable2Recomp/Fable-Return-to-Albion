using System;
using GdUnit4;
using Refii.Fx;
using static GdUnit4.Assertions;

namespace Refii.Tests;

/// <summary>`android_fx_light_limit` (Engine_FxLightLimit) and `android_interior_no_sun` (Engine_InteriorSun): the pure choices.</summary>
[TestSuite]
public sealed class AndroidFxLightLimitTests
{
    private static bool[] Choose(float[] distance, bool[] lit, int limit, out int kept)
    {
        var keep = new bool[distance.Length];
        kept = Engine_FxLightLimit.Choose(distance, lit, limit, keep);
        return keep;
    }

    /// <summary>Off, or no more lights than the limit: every light keeps its slot.</summary>
    [TestCase]
    public void KeepsEveryLightUnderTheLimitOrOff()
    {
        float[] distance = { 30f, 5f, 12f };
        bool[] lit = { false, false, false };
        AssertThat(Choose(distance, lit, 0, out int off)).ContainsExactly(true, true, true);
        AssertThat(off).IsEqual(3);
        AssertThat(Choose(distance, lit, 3, out int under)).ContainsExactly(true, true, true);
        AssertThat(under).IsEqual(3);
        AssertThat(Choose(Array.Empty<float>(), Array.Empty<bool>(), 2, out int none)).IsEmpty();
        AssertThat(none).IsEqual(0);
    }

    /// <summary>With nothing lit yet the nearest N take the slots.</summary>
    [TestCase]
    public void TheNearestTakeTheSlots()
    {
        float[] distance = { 30f, 5f, 12f, 2f, 40f };
        bool[] lit = new bool[5];
        AssertThat(Choose(distance, lit, 2, out int kept)).ContainsExactly(false, true, false, true, false);
        AssertThat(kept).IsEqual(2);
    }

    /// <summary>A lit light keeps its slot against one only a little nearer: no trading at the boundary.</summary>
    [TestCase]
    public void ALitLightHoldsAgainstOneOnlyALittleNearer()
    {
        // Lit at 10 m ranks as 7 m; an unlit one at 9 m does not take it.
        float[] distance = { 2f, 10f, 9f };
        bool[] lit = { true, true, false };
        AssertThat(Choose(distance, lit, 2, out _)).ContainsExactly(true, true, false);

        // Swapped back the next ranking, the same two stay: the lit one is still held.
        distance = new[] { 2f, 9.5f, 9f };
        AssertThat(Choose(distance, lit, 2, out _)).ContainsExactly(true, true, false);
    }

    /// <summary>One clearly nearer takes the farthest lit light's slot, and a new light by the camera always gets one.</summary>
    [TestCase]
    public void OneClearlyNearerTakesTheSlot()
    {
        // Lit at 20 m ranks as 15 m; an unlit one at 6 m takes the slot.
        float[] distance = { 3f, 20f, 6f };
        bool[] lit = { true, true, false };
        AssertThat(Choose(distance, lit, 2, out _)).ContainsExactly(true, false, true);

        // A spell cast at the hero, every slot held by farther lit lights: it still lights.
        distance = new[] { 8f, 9f, 10f, 0.5f };
        lit = new[] { true, true, true, false };
        AssertThat(Choose(distance, lit, 3, out _)).ContainsExactly(true, true, false, true);
    }

    /// <summary>Ties go to the light already lit; a light at no known distance ranks last.</summary>
    [TestCase]
    public void TiesGoToTheLitLight()
    {
        AssertThat(Engine_FxLightLimit.RankKey(1f, lit: true)).IsEqual(0f);
        float[] distance = { 1f, 0f };
        bool[] lit = { true, false };
        AssertThat(Choose(distance, lit, 1, out _)).ContainsExactly(true, false);
        AssertThat(Engine_FxLightLimit.RankKey(float.NaN, lit: false)).IsEqual(float.MaxValue);
        AssertThat(Choose(new[] { float.NaN, 50f }, new[] { true, false }, 1, out _)).ContainsExactly(false, true);
    }

    /// <summary>The slot fade runs over FadeSeconds each way and stops at the ends.</summary>
    [TestCase]
    public void TheFadeRunsBothWaysAndClamps()
    {
        float half = Engine_FxLightLimit.FadeSeconds / 2f;
        AssertThat(Engine_FxLightLimit.Step(1f, allowed: false, half)).IsEqualApprox(0.5f, 1e-5f);
        AssertThat(Engine_FxLightLimit.Step(0.5f, allowed: false, Engine_FxLightLimit.FadeSeconds)).IsEqual(0f);
        AssertThat(Engine_FxLightLimit.Step(0f, allowed: true, half)).IsEqualApprox(0.5f, 1e-5f);
        AssertThat(Engine_FxLightLimit.Step(0.9f, allowed: true, Engine_FxLightLimit.FadeSeconds)).IsEqual(1f);
    }

    /// <summary>The sun goes only with the key on and a frame stating no main light.</summary>
    [TestCase]
    public void TheSunGoesOnlyWhereNoMainLightIsStated()
    {
        AssertThat(Refii.Lighting.Engine_InteriorSun.Hides(enabled: true, hasSky: false)).IsTrue();
        AssertThat(Refii.Lighting.Engine_InteriorSun.Hides(enabled: true, hasSky: true)).IsFalse();
        AssertThat(Refii.Lighting.Engine_InteriorSun.Hides(enabled: false, hasSky: false)).IsFalse();
    }

    /// <summary>Both keys are listed in tuning, with fx light limit off and interior no sun on by default.</summary>
    [TestCase]
    public void BothKeysAreRegisteredOff()
    {
        foreach ((string key, string off) in new[] { (Engine_FxLightLimit.Key, "0"), (Refii.Lighting.Engine_InteriorSun.Key, "true") })
        {
            Refii.Launcher.Core.RuntimeCVarDefinition? row = null;
            foreach (Refii.Launcher.Core.RuntimeCVarDefinition definition in Refii.Launcher.Core.RuntimeCVarSet.All)
            {
                if (definition.Name == key) row = definition;
            }

            AssertThat(row).OverrideFailureMessage(key + " is not a Tuning row").IsNotNull();
            AssertThat(row!.DefaultValue).IsEqual(off);
        }
    }

    /// <summary>When the limit is 0, effect lights pass straight through; Prune and region release clean up safely.</summary>
    [TestCase]
    [RequireGodotRuntime]
    public void TheDesktopTracksNoEffectLight()
    {
        AssertThat(Engine_FxLightLimit.Limit).IsEqual(0);
        var light = new Godot.OmniLight3D { Visible = true, LightEnergy = 2f };
        try
        {
            Engine_FxLightLimit.Track(light);
            Engine_FxLightLimit.SetShown(light, false);
            Engine_FxLightLimit.SetEnergy(light, 0.5f);
            AssertThat(light.Visible).IsFalse();
            AssertThat(light.LightEnergy).IsEqual(0.5f);
        }
        finally
        {
            light.Free();
        }

        Engine_FxLightLimit.Prune();
        string cachesPath = System.IO.Path.GetFullPath(System.IO.Path.Combine(System.IO.Path.GetDirectoryName(SourcePath())!, "../../src/Engine/core/Engine_LevelCaches.cs"));
        AssertThat(System.IO.File.ReadAllText(cachesPath)).Contains("Engine_FxLightLimit.Prune();");
    }

    private static string SourcePath([System.Runtime.CompilerServices.CallerFilePath] string source = "") => source;
}
