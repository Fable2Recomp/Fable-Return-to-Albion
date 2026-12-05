namespace Refii.Tests.Ui;

using System;
using System.IO;
using GdUnit4;
using Godot;
using static GdUnit4.Assertions;
using Refii.Tests.Modding;
using Refii.Ui;

/// <summary>
/// Where the HUD stands, for a mod's canvas (<see cref="Engine_HudOccupancy"/>, <c>hud_occupied</c>): only what is drawn
/// occupies (B33: a faded-out objective box pushed the corner map down the right edge); a piece's box
/// in the canvas the HUD views share (centre-origin, +Y up, <see cref="Engine_HudLayout.CanvasExtent"/> across the
/// window) comes out in the window's pixels from its top left; both titles state their views; the corner pieces of
/// the bundled mods (the skate's score, the minimap) are placed by it, not by player number (B31: the joiner's score
/// on the readout's heart, a top hint line under the minimap).
/// </summary>
[TestSuite]
public class HudOccupancyTests
{
	[TestCase]
	public void ACanvasBoxLandsInWindowPixels()
	{
		foreach (Vector2 window in new[] { new Vector2(1920f, 1080f), new Vector2(3440f, 1440f), new Vector2(1280f, 1024f) })
		{
			Vector2 extent = Engine_HudLayout.CanvasExtent(window);

			// The top-left quarter of the canvas is the top-left quarter of the window.
			Rect2 quarter = Engine_HudOccupancy.ToWindow(new Aabb(new Vector3(-extent.X * 0.5f, 0f, 0f), new Vector3(extent.X * 0.5f, extent.Y * 0.5f, 0f)), window);
			AssertThat(Mathf.Abs(quarter.Position.X)).IsLess(0.01f);
			AssertThat(Mathf.Abs(quarter.Position.Y)).IsLess(0.01f);
			AssertThat(Mathf.Abs(quarter.Size.X - (window.X * 0.5f))).IsLess(0.01f);
			AssertThat(Mathf.Abs(quarter.Size.Y - (window.Y * 0.5f))).IsLess(0.01f);

			// A box just under the canvas's top edge, right of centre, stays there: +Y up becomes down from the top.
			Rect2 strip = Engine_HudOccupancy.ToWindow(new Aabb(new Vector3(0f, (extent.Y * 0.5f) - 10f, 0f), new Vector3(20f, 10f, 0f)), window);
			AssertThat(Mathf.Abs(strip.Position.X - (window.X * 0.5f))).IsLess(0.01f);
			AssertThat(Mathf.Abs(strip.Position.Y)).IsLess(0.01f);
			AssertThat(Mathf.Abs(strip.Size.Y - (10f / extent.Y * window.Y))).IsLess(0.01f);
		}
	}

	[TestCase]
	public void OnlyWhatIsDrawnOccupies()
	{
		// A drawn quad or text, its fade stated or not.
		AssertThat(Engine_HudOccupancy.Draws(true, 1u, 1f, 40f, 12f)).IsTrue();
		AssertThat(Engine_HudOccupancy.Draws(true, 1u, float.NaN, 40f, 12f)).IsTrue();
		AssertThat(Engine_HudOccupancy.Draws(true, 1u, 0.2f, 40f, 12f)).IsTrue();
		// B33: the objective box at rest — in the tree, its quads faded out (culled to render layer 0, opacity 0).
		AssertThat(Engine_HudOccupancy.Draws(true, 0u, 0f, 441f, 311f)).IsFalse();
		AssertThat(Engine_HudOccupancy.Draws(true, 0u, float.NaN, 441f, 311f)).IsFalse();
		AssertThat(Engine_HudOccupancy.Draws(true, 1u, 0f, 441f, 311f)).IsFalse();
		AssertThat(Engine_HudOccupancy.Draws(true, 1u, 0.0005f, 441f, 311f)).IsFalse();
		// An empty label keeps no mesh; an empty glyph mesh has no extent.
		AssertThat(Engine_HudOccupancy.Draws(false, 1u, 1f, 441f, 311f)).IsFalse();
		AssertThat(Engine_HudOccupancy.Draws(true, 1u, 1f, 0f, 0f)).IsFalse();
		AssertThat(Engine_HudOccupancy.Draws(true, 1u, 1f, 120f, 0f)).IsFalse();
	}

	[TestCase]
	public void BothTitlesStateTheirViewsAndTheModsPlaceByThem()
	{
		if (GodotModScripts.RepoRoot() is not { } root)
		{
			return;
		}

		string Read(params string[] parts) => File.ReadAllText(Path.Combine(root, Path.Combine(parts)));

		AssertThat(Read("Godot", "src", "Titles", "Fable2", "game", "GameUi.cs")).Contains("Engine_HudOccupancy.State(_hud, split ? _hudTwo : null);");
		AssertThat(Read("Godot", "src", "Titles", "Fable3", "Fable3HudDocument.cs")).Contains("Engine_HudOccupancy.State(View,");
		AssertThat(Read("Godot", "src", "Engine", "mods", "Engine_RefiiHost.cs")).Contains("public Godot.Collections.Array hud_occupied(int player)");

		string skate = Read("Fable2", "mods-src", "skate", "godot", "skate.gd");
		AssertThat(skate).Contains("host.hud_occupied(player)");
		AssertThat(skate).Contains("_below_hud(");
		string minimap = Read("Fable2", "mods-src", "minimap", "godot", "minimap.gd");
		AssertThat(minimap).Contains("host.hud_occupied(p)");
		// Not by player number: neither asks whether it runs on a joiner to place a corner piece.
		AssertThat(skate.Contains("OnlineClient", StringComparison.Ordinal) || minimap.Contains("OnlineClient", StringComparison.Ordinal)).IsFalse();
	}
}
