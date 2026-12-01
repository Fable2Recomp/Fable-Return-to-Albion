using GdUnit4;
using Refii.Core;
using Refii.Game;
using System.Collections.Generic;
using static GdUnit4.Assertions;

namespace Refii.Tests;

/// <summary>`android_gc_big_core_thread`, `android_gc_nonblocking` and `android_gc_load_ceiling_mb`: the keys and the trigger.</summary>
[TestSuite]
public sealed class AndroidLoadCollectionTests
{
    /// <summary>Every arm is off unless refii.toml says otherwise, and the presets leave them alone.</summary>
    [TestCase]
    public void EveryArmIsOffUnlessConfigured()
    {
        var none = new Dictionary<string, string>();
        AssertThat(Engine_MemoryTier.LoadPlanFrom(none)).IsEqual(default(Engine_MemoryTier.LoadPlan));
        AssertThat(Engine_MemoryTier.LoadPlanFrom(none).Any).IsFalse();
        foreach (string key in new[] { Engine_MemoryTier.BigCoreThreadKey, Engine_MemoryTier.NonBlockingKey, Engine_MemoryTier.CeilingKey })
        {
            foreach (string preset in Refii.Launcher.Core.GraphicsPresets.Order)
            {
                AssertThat(Refii.Launcher.Core.GraphicsPresets.Values(preset, Refii.Launcher.Core.SettingMetadata.MobilePhone)!.ContainsKey(key)).IsFalse();
            }
        }
    }

    /// <summary>One line each.</summary>
    [TestCase]
    public void EachArmHasItsOwnKey()
    {
        AssertThat(Engine_MemoryTier.LoadPlanFrom(new Dictionary<string, string> { [Engine_MemoryTier.BigCoreThreadKey] = "true" }))
            .IsEqual(new Engine_MemoryTier.LoadPlan(true, false, 0));
        AssertThat(Engine_MemoryTier.LoadPlanFrom(new Dictionary<string, string> { [Engine_MemoryTier.NonBlockingKey] = "true" }))
            .IsEqual(new Engine_MemoryTier.LoadPlan(false, true, 0));
        AssertThat(Engine_MemoryTier.LoadPlanFrom(new Dictionary<string, string> { [Engine_MemoryTier.CeilingKey] = "1536" }))
            .IsEqual(new Engine_MemoryTier.LoadPlan(false, false, 1536L << 20));
        AssertThat(Engine_MemoryTier.LoadPlanFrom(new Dictionary<string, string> { [Engine_MemoryTier.CeilingKey] = "-5" }).Any).IsFalse();
    }

    /// <summary>The ceiling and the floor: collects at either, and when memory cannot be read.</summary>
    [TestCase]
    public void TheCeilingWaitsForTheHeapOrThePhone()
    {
        long ceiling = 1536L << 20;
        long floor = Engine_MemoryTier.LoadHeadroomFloorBytes;
        AssertThat(Engine_MemoryTier.NearLimit(ceiling - 1, ceiling, floor)).IsFalse();
        AssertThat(Engine_MemoryTier.NearLimit(ceiling, ceiling, floor + (1L << 30))).IsTrue();
        AssertThat(Engine_MemoryTier.NearLimit(1L << 28, ceiling, floor - 1)).IsTrue();
        AssertThat(Engine_MemoryTier.NearLimit(1L << 28, ceiling, -1)).IsTrue();
    }

    /// <summary>Headroom is available memory and free swap; no MemAvailable is unreadable, no swap is none.</summary>
    [TestCase]
    public void HeadroomIsAvailableAndSwap()
    {
        AssertThat(Engine_MemoryTier.HeadroomBytes("MemTotal: 9 kB\nMemAvailable:    1000 kB\nSwapTotal: 5 kB\nSwapFree:   24 kB\n")).IsEqual(1024L * 1024);
        AssertThat(Engine_MemoryTier.HeadroomBytes("MemAvailable:    1000 kB\n")).IsEqual(1000L * 1024);
        AssertThat(Engine_MemoryTier.HeadroomBytes("MemTotal: 9 kB\nSwapFree: 24 kB\n")).IsEqual(-1L);
        AssertThat(Engine_MemoryTier.HeadroomBytes("MemAvailable: lots\n")).IsEqual(-1L);
    }
}
