using GdUnit4;
using Refii.Ui;
using static GdUnit4.Assertions;

namespace Refii.Tests;

/// <summary>`hud_half_rate` (<see cref="Engine_HudRate"/>): when the bare HUD may skip a frame.</summary>
[TestSuite]
public sealed class AndroidHudRateTests
{
    /// <summary>Only the bare HUD, nothing from the world, no mod piece, a still camera, and never twice running.</summary>
    [TestCase]
    public void SkipsOnlyTheStillBareHudEveryOtherFrame()
    {
        AssertThat(Engine_HudRate.Skip(true, 0, false, 1f, skippedLast: false)).IsTrue();
        AssertThat(Engine_HudRate.Skip(true, 0, false, 1f, skippedLast: true)).IsFalse();
        AssertThat(Engine_HudRate.Skip(false, 0, false, 1f, false)).IsFalse();
        AssertThat(Engine_HudRate.Skip(true, 1, false, 1f, false)).IsFalse();
        AssertThat(Engine_HudRate.Skip(true, 0, true, 1f, false)).IsFalse();
        AssertThat(Engine_HudRate.Skip(true, 0, false, 0.9999f, false)).IsFalse();
    }
}
