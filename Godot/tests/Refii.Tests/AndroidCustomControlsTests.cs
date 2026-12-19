namespace Refii.Tests;

using System;
using System.IO;
using System.Linq;
using GdUnit4;
using Godot;
using static GdUnit4.Assertions;
using Refii.AndroidRuntime;
using Refii.Game;

[TestSuite]
public class AndroidCustomControlsTests
{
    [AfterTest]
    public void BackToDefaults()
    {
        AndroidTouchCustomLayout.Load(Path.Combine(Refii.Tests.TestTemp.Root, "refii-none-" + Guid.NewGuid().ToString("N") + ".json"));
    }

    private static string Temp(string name) => Path.Combine(Refii.Tests.TestTemp.Root, "refii-" + name + "-" + Guid.NewGuid().ToString("N") + ".json");

    private static TouchControl Button(string id, Rect2 bounds) =>
        new(id, TouchControlKind.Button, bounds, true, 0u, TouchTrigger.None, id, "", Colors.White);

    [TestCase]
    public void TestAMovedAndResizedControlKeepsItsCentreOnScreen()
    {
        string path = Temp("layouts");
        try
        {
            AndroidTouchCustomLayout.Load(path);
            var size = new Vector2(1000, 500);
            var controls = new[] { Button("A", new Rect2(800, 300, 100, 100)), Button("B", new Rect2(100, 100, 100, 100)) };
            const TouchContext world = TouchContext.World;
            AndroidTouchCustomLayout.Move(world, "A", new Vector2(-100, -50), size);
            AndroidTouchCustomLayout.Resize(world, "A", 5);
            TouchControl a = AndroidTouchCustomLayout.Apply(controls, size, world).First(c => c.Id == "A");
            AssertThat(a.Bounds.GetCenter()).IsEqual(new Vector2(750, 300));
            AssertThat(a.Bounds.Size).IsEqual(new Vector2(150, 150));
            // B was never touched.
            AssertThat(AndroidTouchCustomLayout.Apply(controls, size, world).First(c => c.Id == "B").Bounds).IsEqual(controls[1].Bounds);
            // Dragged off the edge, it stops with its centre half its size in.
            AndroidTouchCustomLayout.Move(world, "A", new Vector2(2000, 0), size);
            AssertThat(AndroidTouchCustomLayout.Apply(controls, size, world).First(c => c.Id == "A").Bounds.End.X).IsEqual(1000f);
            // The size stops at its range.
            AndroidTouchCustomLayout.Resize(world, "A", 100);
            AssertThat(AndroidTouchCustomLayout.Of(world, "A").Size).IsEqual(AndroidTouchCustomLayout.MaxSize);
        }
        finally { File.Delete(path); }
    }

    [TestCase]
    public void TestEachKindOfScreenKeepsItsOwnLayout()
    {
        string path = Temp("layouts");
        try
        {
            AndroidTouchCustomLayout.Load(path);
            var size = new Vector2(1000, 500);
            var controls = new[] { Button("A", new Rect2(800, 300, 100, 100)) };
            AndroidTouchCustomLayout.Move(TouchContext.World, "A", new Vector2(-100, 0), size);
            AndroidTouchCustomLayout.Resize(TouchContext.Menu, "A", -3);
            // A moved in the world stays where it was built in a menu, and the menu's smaller A stays out of the world.
            AssertThat(AndroidTouchCustomLayout.Apply(controls, size, TouchContext.World).First().Bounds)
                .IsEqual(new Rect2(700, 300, 100, 100));
            AssertThat(AndroidTouchCustomLayout.Apply(controls, size, TouchContext.Menu).First().Bounds)
                .IsEqual(new Rect2(815, 315, 70, 70));
            // Resetting the menus leaves the world's layout.
            AndroidTouchCustomLayout.ResetScreen(TouchContext.Menu);
            AssertThat(AndroidTouchCustomLayout.Current(TouchContext.Menu).Count).IsEqual(0);
            AssertThat(AndroidTouchCustomLayout.Current(TouchContext.World).Count).IsEqual(1);
        }
        finally { File.Delete(path); }
    }

    [TestCase]
    public void TestPresetsKeepEveryScreenAndDefaultClearsThem()
    {
        string path = Temp("layouts");
        try
        {
            AndroidTouchCustomLayout.Load(path);
            var size = new Vector2(1000, 500);
            AndroidTouchCustomLayout.Move(TouchContext.World, "A", new Vector2(100, 0), size);
            AndroidTouchCustomLayout.Move(TouchContext.Menu, "B", new Vector2(0, 50), size);
            AndroidTouchCustomLayout.SavePreset("Thumbs");
            AndroidTouchCustomLayout.LoadPreset(AndroidTouchCustomLayout.DefaultName);
            AssertThat(AndroidTouchCustomLayout.Current(TouchContext.World).Count + AndroidTouchCustomLayout.Current(TouchContext.Menu).Count).IsEqual(0);
            // Every change is saved, so a fresh load has the preset, with both screens.
            AndroidTouchCustomLayout.Load(path);
            AssertThat(AndroidTouchCustomLayout.Presets.ToArray()).IsEqual(new[] { "Thumbs" });
            AndroidTouchCustomLayout.LoadPreset("Thumbs");
            AssertThat(AndroidTouchCustomLayout.Of(TouchContext.World, "A").Dx).IsEqual(0.1f);
            AssertThat(AndroidTouchCustomLayout.Of(TouchContext.Menu, "B").Dy).IsEqual(0.1f);
            // Default is the built layouts, never a saved name; a deleted preset is gone.
            AndroidTouchCustomLayout.SavePreset("default");
            AssertThat(AndroidTouchCustomLayout.Presets.Count()).IsEqual(1);
            AndroidTouchCustomLayout.DeletePreset("Thumbs");
            AssertThat(AndroidTouchCustomLayout.Presets.Count()).IsEqual(0);
        }
        finally { File.Delete(path); }
    }

    [TestCase]
    public void TestAFirstFilesOneLayoutIsTheWorlds()
    {
        string path = Temp("layouts");
        try
        {
            File.WriteAllText(path, "{\"Current\":{\"A\":{\"Dx\":0.1,\"Dy\":0,\"Size\":1.2}},"
                + "\"Presets\":{\"Old\":{\"B\":{\"Dx\":0,\"Dy\":0.2,\"Size\":1}}}}");
            AndroidTouchCustomLayout.Load(path);
            AssertThat(AndroidTouchCustomLayout.Of(TouchContext.World, "A").Size).IsEqual(1.2f);
            AssertThat(AndroidTouchCustomLayout.Current(TouchContext.Menu).Count).IsEqual(0);
            AndroidTouchCustomLayout.LoadPreset("Old");
            AssertThat(AndroidTouchCustomLayout.Of(TouchContext.World, "B").Dy).IsEqual(0.2f);
        }
        finally { File.Delete(path); }
    }

    [TestCase]
    public void TestTheStickTheCameraAndTheItemRingStayPut()
    {
        AssertThat(AndroidTouchCustomLayout.Editable(Button("A", new Rect2(0, 0, 10, 10)))).IsTrue();
        AssertThat(AndroidTouchCustomLayout.Editable(new TouchControl("Stick", TouchControlKind.Stick, new Rect2(0, 0, 10, 10),
            false, 0u, TouchTrigger.None, "", "", Colors.White))).IsFalse();
        AssertThat(AndroidTouchCustomLayout.Editable(new TouchControl("DPad", TouchControlKind.DPad, new Rect2(0, 0, 10, 10),
            false, 0u, TouchTrigger.None, "", "", Colors.White, OverHud: true))).IsFalse();
    }

    private static TouchControl StickZone(Rect2 bounds) =>
        new(AndroidTouchCustomLayout.StickId, TouchControlKind.Stick, bounds, false, 0u, TouchTrigger.None, "", "", Colors.White);

    /// <summary>
    /// The move stick takes a size like a button, per screen and within the same range, but its zone never
    /// moves or grows: the stick floats under the thumb, so only its own size is the player's.
    /// </summary>
    [TestCase]
    public void TestTheStickCanBeResizedButItsZoneStaysPut()
    {
        string path = Temp("layouts");
        try
        {
            AndroidTouchCustomLayout.Load(path);
            AssertThat(AndroidTouchCustomLayout.StickScale(TouchContext.World)).IsEqual(1f);
            AndroidTouchCustomLayout.Resize(TouchContext.World, AndroidTouchCustomLayout.StickId, 3);
            AssertThat(AndroidTouchCustomLayout.StickScale(TouchContext.World)).IsEqual(1.3f);
            // Each screen keeps its own: the menus' stick is untouched.
            AssertThat(AndroidTouchCustomLayout.StickScale(TouchContext.Menu)).IsEqual(1f);
            // The zone the stick floats in is laid out as built.
            TouchControl zone = StickZone(new Rect2(0, 75, 450, 425));
            AssertThat(AndroidTouchCustomLayout.Apply(new[] { zone }, new Vector2(1000, 500), TouchContext.World)[0].Bounds)
                .IsEqual(zone.Bounds);
            // Kept across a reload, held to the range, and reset like a button.
            AndroidTouchCustomLayout.Load(path);
            AssertThat(AndroidTouchCustomLayout.StickScale(TouchContext.World)).IsEqual(1.3f);
            AndroidTouchCustomLayout.Resize(TouchContext.World, AndroidTouchCustomLayout.StickId, -100);
            AssertThat(AndroidTouchCustomLayout.StickScale(TouchContext.World)).IsEqual(AndroidTouchCustomLayout.MinSize);
            AndroidTouchCustomLayout.ResetControl(TouchContext.World, AndroidTouchCustomLayout.StickId);
            AssertThat(AndroidTouchCustomLayout.StickScale(TouchContext.World)).IsEqual(1f);
        }
        finally { File.Delete(path); }
    }

    /// <summary>The editor's resting stick sits bottom-left in its zone, where a thumb lands, and always whole inside it.</summary>
    [TestCase]
    public void TestTheStickPreviewRestsWholeInsideItsZone()
    {
        var zone = new Rect2(0, 75, 450, 425);
        AssertThat(AndroidTouchCustomLayout.StickPreview(zone, 100f)).IsEqual(new Vector2(150, 350));
        foreach (float radius in new[] { 64f, 128f, 192f })
        {
            Vector2 centre = AndroidTouchCustomLayout.StickPreview(zone, radius);
            AssertThat(centre.X - radius >= zone.Position.X - 0.01f).IsTrue();
            AssertThat(centre.Y + radius <= zone.End.Y + 0.01f).IsTrue();
        }

        // A zone too small for the stick still gives a point, at its edge, rather than none.
        Vector2 cramped = AndroidTouchCustomLayout.StickPreview(new Rect2(0, 0, 100, 100), 128f);
        AssertThat(cramped).IsEqual(new Vector2(128, 128));
    }

    /// <summary>
    /// A bigger stick in play: the pad given the scaled radius lets the knob travel that far, so the stick's
    /// full tilt and sprint come at the longer push, and a smaller one at a shorter.
    /// </summary>
    [TestCase]
    public void TestAResizedStickTravelsItsOwnRadius()
    {
        foreach (float scale in new[] { 0.5f, 1f, 1.5f })
        {
            float radius = AndroidTouchLayout.StickRadius * scale;
            var pad = new AndroidTouchPad();
            pad.SetLayout(TouchContext.World, new[] { StickZone(new Rect2(0, 0, 1000, 1000)) }, Array.Empty<Rect2>(), radius);
            var down = new Vector2(500, 500);
            pad.Down(0, down, 0.0);
            pad.Move(0, down + new Vector2(900, 0), new Vector2(900, 0));
            AssertThat(Mathf.IsEqualApprox(pad.StickKnob.Length(), radius)).IsTrue();
            AssertThat(pad.Sprinting).IsTrue();
        }
    }

    /// <summary>
    /// The pieces are joined up: the touch controls lay the stick out at the player's size for the screen,
    /// and the editor shows and picks the stick, resizes it, but never drags it.
    /// </summary>
    [TestCase]
    public void TestTheTouchControlsAndTheEditorUseTheStickSize()
    {
        string controls = Source("Titles/Fable2/android/AndroidTouchControls.cs");
        AssertThat(controls).Contains("AndroidTouchLayout.StickRadius * AndroidTouchLayout.Unit(size, _scale) * AndroidTouchCustomLayout.StickScale(context)");
        string editor = Source("android/AndroidTouchEditor.cs");
        AssertThat(editor).Contains("Picked = AndroidTouchCustomLayout.StickId;");
        AssertThat(editor).Contains("id != AndroidTouchCustomLayout.StickId:");
        AssertThat(editor).Contains("button.Disabled = picked is null && !stick;");
        AssertThat(Source("android/AndroidTouchEditorSurface.cs")).Contains("Editor.Stick() is { } stick");
        AssertThat(Source("android/AndroidDiagnosticButtons.cs")).Contains("StickRadius = () => Touch?.StickRadius");
    }

    private static string Source(string relative, [System.Runtime.CompilerServices.CallerFilePath] string here = "") =>
        File.ReadAllText(Path.GetFullPath(Path.Combine(Path.GetDirectoryName(here)!, "../../src", relative)));
}
