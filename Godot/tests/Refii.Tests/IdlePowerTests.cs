using GdUnit4;
using Godot;
using Refii.Game;
using static GdUnit4.Assertions;

namespace Refii.Tests;

/// <summary>Idle power and HUD FPS counter corner behavior.</summary>
[TestSuite]
public sealed class IdlePowerTests
{
    [TestCase]
    public void UntouchedMenuIsCappedAndNothingElseIs()
    {
        AssertThat(GameIdlePower.CapMenu(GameIdlePower.MenuIdleSeconds, true, false, false)).IsTrue();
        AssertThat(GameIdlePower.CapMenu(GameIdlePower.MenuIdleSeconds - 1, true, false, false)).IsFalse();
        // Play, cutscenes and loading screens state no menu.
        AssertThat(GameIdlePower.CapMenu(3600, false, false, false)).IsFalse();
        AssertThat(GameIdlePower.CapMenu(3600, true, true, false)).IsFalse();
        AssertThat(GameIdlePower.CapMenu(3600, true, false, true)).IsFalse();
    }

    [TestCase]
    public void CapNeverRaisesTheConfiguredOne()
    {
        AssertThat(GameIdlePower.Capped(false, 0)).IsEqual(0);
        AssertThat(GameIdlePower.Capped(false, 30)).IsEqual(30);
        AssertThat(GameIdlePower.Capped(true, 0)).IsEqual(GameIdlePower.MenuFrameCap);
        AssertThat(GameIdlePower.Capped(true, 30)).IsEqual(GameIdlePower.MenuFrameCap);
        AssertThat(GameIdlePower.Capped(true, 5)).IsEqual(5);
    }

    [TestCase]
    public void ScreenIsLetGoAfterTheLimitButNotInCoopOrWhenOff()
    {
        AssertThat(GameIdlePower.LetScreenGo(599, 10, false)).IsFalse();
        AssertThat(GameIdlePower.LetScreenGo(600, 10, false)).IsTrue();
        AssertThat(GameIdlePower.LetScreenGo(600, 10, true)).IsFalse();
        AssertThat(GameIdlePower.LetScreenGo(86400, 0, false)).IsFalse();
    }

    [TestCase]
    public void EffectiveMaxFpsHonoursIdleMenuAndLoadingAndFpsSafeArea()
    {
        AssertThat(GameWindow.ResolveEffectiveMaxFps(120, focused: true, loadCoverHeld: false, idleMenuCapped: true))
            .IsEqual(GameIdlePower.MenuFrameCap);
        AssertThat(GameWindow.ResolveEffectiveMaxFps(120, focused: false, loadCoverHeld: false, idleMenuCapped: true))
            .IsEqual(GameIdlePower.MenuFrameCap);
        AssertThat(GameWindow.ResolveEffectiveMaxFps(120, focused: false, loadCoverHeld: false, idleMenuCapped: true, unfocusedMaxFps: 30))
            .IsEqual(GameIdlePower.MenuFrameCap);
        AssertThat(GameWindow.ResolveEffectiveMaxFps(120, focused: true, loadCoverHeld: true, idleMenuCapped: true))
            .IsEqual(120);

        Vector2 normalCorner = GameFpsCounter.ResolveCorner(
            new Vector2(1560f, 720f), Vector2I.Zero, new Vector2I(1560, 720), new Rect2I(0, 0, 1560, 720));
        AssertThat(normalCorner.Y).IsEqual(6f);

        Vector2 notchCorner = GameFpsCounter.ResolveCorner(
            new Vector2(1560f, 720f), Vector2I.Zero, new Vector2I(2280, 1080), new Rect2I(90, 30, 2100, 1050));
        AssertThat(notchCorner.X).IsGreater(1560f * 0.0235f);
        AssertThat(notchCorner.Y).IsGreater(6f);
    }
}
