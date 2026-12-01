using System;
using System.Collections.Generic;
using System.IO;
using GdUnit4;
using Godot;
using Refii.AndroidRuntime;
using Refii.Titles.Fable2;
using static GdUnit4.Assertions;

namespace Refii.Tests;

/// <summary>
/// What the phone's main thread leaves undone each frame: refii.toml read only when it moved, the status
/// file written every few seconds off the thread, and a hidden touch layer with nothing held skipping its frame.
/// </summary>
[TestSuite]
public sealed class AndroidFrameCostTests
{
    [TestCase]
    public void AHiddenFrameRestsOnlyWithNothingHeldOrToLayOut()
    {
        static bool Rests(TouchContext context = TouchContext.Hidden, bool rested = true, TouchContext laidOut = TouchContext.Hidden,
            bool layoutSame = true, bool padIdle = true, bool pointerIdle = true, bool hidingWheel = false) =>
            AndroidTouchControls.RestsHidden(context, rested, laidOut, layoutSame, padIdle, pointerIdle, hidingWheel);

        AssertThat(Rests()).IsTrue();
        // The first hidden frame runs whole: it lays out and tells the game nothing is held.
        AssertThat(Rests(rested: false)).IsFalse();
        AssertThat(Rests(laidOut: TouchContext.World)).IsFalse();
        AssertThat(Rests(context: TouchContext.Menu)).IsFalse();
        AssertThat(Rests(context: TouchContext.World, laidOut: TouchContext.World)).IsFalse();
        // A turned phone or a new scale still lays Options out again.
        AssertThat(Rests(layoutSame: false)).IsFalse();
        // A finger, a tap waiting, a pointer gesture or a wheel held hidden.
        AssertThat(Rests(padIdle: false)).IsFalse();
        AssertThat(Rests(pointerIdle: false)).IsFalse();
        AssertThat(Rests(hidingWheel: true)).IsFalse();
    }

    [TestCase]
    public void APadAndPointerAtRestHoldNothing()
    {
        var size = new Vector2(1560f, 720f);
        var pad = new AndroidTouchPad();
        AssertThat(pad.Idle).IsTrue();
        pad.SetLayout(TouchContext.Hidden, AndroidTouchLayout.Build(size, 1f, TouchContext.Hidden), Array.Empty<Rect2>());
        AssertThat(pad.Idle).IsTrue();
        // A finger off Options is the pointer's: down, the pad holds it; up, its events wait to be taken.
        pad.Down(0, new Vector2(800f, 300f), 0.0);
        AssertThat(pad.Idle).IsFalse();
        pad.Up(0, new Vector2(800f, 300f), 0.05);
        AssertThat(pad.Idle).IsFalse();
        var pointer = new AndroidTouchPointer();
        AssertThat(pointer.Idle).IsTrue();
        foreach (TouchPointerEvent touch in pad.TakePointerEvents())
            pointer.Feed(touch, 0.05);
        AssertThat(pad.Idle).IsTrue();
        AssertThat(pad.Sample(0.1)).IsEqual(TouchPadOutput.Neutral);
        // The click still plays out over the next frames.
        AssertThat(pointer.Idle).IsFalse();
        for (int frame = 0; frame < 4; ++frame)
        {
            pointer.Tick(0.06 + frame * 0.016);
            pointer.Take();
        }

        AssertThat(pointer.Idle).IsTrue();
    }

    [TestCase]
    public void AnOfferWithoutPillsOrAreasLaysNoModControl()
    {
        AssertThat(AndroidTouchModControls.HasControls(AndroidTouchModControls.Offer.None)).IsFalse();
        var captions = new AndroidTouchModControls.Offer(Array.Empty<(string, string, bool)>(), Array.Empty<(string, Rect2)>(),
            new Dictionary<string, string> { ["A"] = "Hop" });
        AssertThat(AndroidTouchModControls.HasControls(captions)).IsFalse();
        var pill = new AndroidTouchModControls.Offer(new[] { ("skate.go", "Skate", false) }, Array.Empty<(string, Rect2)>(),
            new Dictionary<string, string>());
        AssertThat(AndroidTouchModControls.HasControls(pill)).IsTrue();
        var area = new AndroidTouchModControls.Offer(Array.Empty<(string, string, bool)>(),
            new[] { ("map.open", new Rect2(0f, 0f, 10f, 10f)) }, new Dictionary<string, string>());
        AssertThat(AndroidTouchModControls.HasControls(area)).IsTrue();
    }
}
