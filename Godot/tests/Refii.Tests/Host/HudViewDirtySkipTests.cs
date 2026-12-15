using System.Collections.Generic;
using GdUnit4;
using Refii.Ui;
using static GdUnit4.Assertions;

namespace Refii.Tests;

/// <summary>Verifies zero-allocation HUD channel change detection and walk-skip predicates.</summary>
[TestSuite]
public sealed class HudViewDirtySkipTests
{
    private sealed class StubHudSource : Engine_UiSource
    {
        public Dictionary<uint, float> Meters { get; } = new();
        public Dictionary<uint, string> Texts { get; } = new();
        public Dictionary<uint, HudPulser> Pulsers { get; } = new();

        public override bool FillHud(
            Dictionary<uint, float> meters,
            Dictionary<uint, HudPulser> pulsers,
            Dictionary<uint, string> texts,
            Dictionary<uint, float> scriptMeters,
            Dictionary<uint, uint> scriptTexts)
        {
            meters.Clear();
            foreach (var kv in Meters) meters[kv.Key] = kv.Value;
            pulsers.Clear();
            foreach (var kv in Pulsers) pulsers[kv.Key] = kv.Value;
            texts.Clear();
            foreach (var kv in Texts) texts[kv.Key] = kv.Value;
            scriptMeters.Clear();
            scriptTexts.Clear();
            return true;
        }
    }

    [TestCase]
    public void ReadGenerationAdvancesOnlyWhenChannelValuesActuallyChange()
    {
        var source = new StubHudSource();
        source.Meters[100u] = 75f;
        source.Texts[200u] = "Health";

        var values = new Engine_HudValues();
        Engine_UiSource? previous = Engine_UiSource.Current;
        Engine_UiSource.Current = source;
        try
        {
            values.Read();
            ulong gen1 = values.EffectiveReadGeneration;
            AssertThat(gen1 > 0ul).IsTrue();

            // Repeating Read() with identical values must NOT advance generation.
            values.Read();
            AssertThat(values.EffectiveReadGeneration).IsEqual(gen1);

            // Mutating a meter starts a polled glide (`Seeking == true`); Advance + Read moves Current and bumps generation.
            source.Meters[100u] = 50f;
            values.Read();
            AssertThat(values.Seeking).IsTrue();
            values.Advance(0.25f);
            values.Read();
            ulong gen2 = values.EffectiveReadGeneration;
            AssertThat(gen2 > gen1).IsTrue();

            // Mutating a text string bumps generation immediately on Read().
            source.Texts[200u] = "Gold";
            values.Read();
            ulong gen3 = values.EffectiveReadGeneration;
            AssertThat(gen3 > gen2).IsTrue();

            // Repeating Read() with identical settled values must NOT advance generation.
            values.Advance(0.5f);
            values.Read();
            ulong settled = values.EffectiveReadGeneration;
            values.Read();
            AssertThat(values.EffectiveReadGeneration).IsEqual(settled);
        }
        finally
        {
            Engine_UiSource.Current = previous!;
        }
    }

    [TestCase]
    public void ShouldSkipHudWalkRequiresAllDynamicInputsUnchanged()
    {
        AssertThat(Engine_HudView.ShouldSkipHudWalk(
            refreshed: true,
            valuesSeeking: false,
            lifting: false,
            valuesChanged: false,
            statedVersionChanged: false,
            liveFeedChanged: false,
            pipChanged: false,
            layoutChanged: false,
            splitStateChanged: false,
            hasModPieces: false)).IsTrue();

        AssertThat(Engine_HudView.ShouldSkipHudWalk(true, false, false, true, false, false, false, false, false, false)).IsFalse();
        AssertThat(Engine_HudView.ShouldSkipHudWalk(true, true, false, false, false, false, false, false, false, false)).IsFalse();
        AssertThat(Engine_HudView.ShouldSkipHudWalk(true, false, false, false, false, true, false, false, false, false)).IsFalse();
        AssertThat(Engine_HudView.ShouldSkipHudWalk(false, false, false, false, false, false, false, false, false, false)).IsFalse();
    }
}
