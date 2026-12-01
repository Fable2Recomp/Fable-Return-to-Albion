using System.Collections.Generic;
using System.Linq;
using GdUnit4;
using Refii.Game;
using Refii.Launcher.Core;
using static GdUnit4.Assertions;

namespace Refii.Tests;

/// <summary>Covers developer GC stress instrument configuration (<c>debug_gc_stress_ms</c>).</summary>
[TestSuite]
public sealed class GcStressTests
{
    [TestCase]
    public void StartReturnsFalseWhenUnsetOrNonPositiveWithoutStartingThread()
    {
        AssertThat(GameGcStress.Key).IsEqual("debug_gc_stress_ms");
        AssertThat(GameGcStress.Collections).IsGreaterEqual(0);
        AssertThat(GameGcStress.Start(new Dictionary<string, string>())).IsFalse();
        AssertThat(GameGcStress.Start(new Dictionary<string, string> { [GameGcStress.Key] = "0" })).IsFalse();
        AssertThat(GameGcStress.Start(new Dictionary<string, string> { [GameGcStress.Key] = "-50" })).IsFalse();
    }

    [TestCase]
    public void CVarIsRegisteredHiddenOffByDefault()
    {
        RuntimeCVarDefinition? def = RuntimeCVarSet.All.FirstOrDefault(d => d.Name == GameGcStress.Key);
        AssertThat(def).IsNotNull();
        AssertThat(def!.DefaultValue).IsEqual("0");
    }
}
