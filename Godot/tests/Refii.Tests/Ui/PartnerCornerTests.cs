namespace Refii.Tests.Ui;

using System;
using System.IO;
using GdUnit4;
using Godot;
using Refii.Core;
using Refii.Ui;
using static GdUnit4.Assertions;

/// <summary>
/// THE PARTNER CORNER (Engine_HudLayout.PartnerSide): on the shared couch screen a hero player two's own pieces — the
/// d-pad, the experience counter, the targeted readout — stand where player two's half of a side-by-side split places
/// them, at the whole window's scale. Pure, plus the lines that seat the view and gate the guest's statement.
/// </summary>
[TestSuite]
public class PartnerCornerTests
{
	private static Engine_HudLayout.Piece Piece(string id, float anchorX, float anchorY, float offsetX) =>
		new(id, id, new Engine_HudLayout.Anchor(anchorX, anchorY), new Vector2(offsetX, 0f));

	[TestCase]
	public void TheSideIsTheRightHalfAtTheWindowsHeight()
	{
		Vector2 window = Engine_HudLayout.CanvasExtent(new Vector2(1920f, 1080f));
		Vector2 side = Engine_HudLayout.PartnerSide(window);
		AssertThat(side.X).IsEqualApprox(window.X * 0.5f, 0.001f);
		AssertThat(side.Y).IsEqualApprox(window.Y, 0.001f);
		AssertThat(Engine_HudLayout.PartnerSideCentre(window)).IsEqualApprox(window.X * 0.25f, 0.001f);

		// The same scale as player one's pieces: the side keeps the window's height.
		AssertThat(Engine_HudLayout.Scale(side)).IsEqualApprox(Engine_HudLayout.Scale(window), 0.0001f);
	}

	[TestCase]
	public void ALeftAnchoredPieceEndsAsFarFromTheRightEdgeAsPlayerOnesStartsFromTheLeft()
	{
		foreach (Vector2 pixels in new[] { new Vector2(1920f, 1080f), new Vector2(2560f, 1080f), new Vector2(1280f, 1024f) })
		{
			Vector2 window = Engine_HudLayout.CanvasExtent(pixels);
			Engine_HudLayout.Piece dpad = Piece("slidetoggle.DPadUp.up", 0f, 1f, 128f);
			float one = Engine_HudLayout.Place(dpad, window).X + (window.X * 0.5f);
			float laid = Engine_HudLayout.Place(dpad, Engine_HudLayout.PartnerSide(window)).X;
			float two = Engine_HudLayout.Reflect(laid, 0f) + Engine_HudLayout.PartnerSideCentre(window);
			AssertThat((window.X * 0.5f) - two).IsEqualApprox(one, 0.01f);
		}
	}

	[TestCase]
	public void ACentredPieceStandsAtTheCentreOfPlayerTwosSide()
	{
		Vector2 window = Engine_HudLayout.CanvasExtent(new Vector2(1920f, 1080f));
		Engine_HudLayout.Piece readout = Piece("group.TargetedQuery.TargetedQuery", 0.5f, 0f, 0f);
		float two = Engine_HudLayout.Place(readout, Engine_HudLayout.PartnerSide(window)).X +
			Engine_HudLayout.PartnerSideCentre(window);
		AssertThat(two).IsEqualApprox(window.X * 0.25f, 0.01f);
		AssertThat(two > Engine_HudLayout.Place(readout, window).X).IsTrue();
	}

	[TestCase]
	public void OnlyEachPlayersOwnPiecesStandInTheCorner()
	{
		Engine_Title previous = Engine_Title.Active;
		try
		{
			Engine_Title.Active = Engine_Title.Fable2;
			foreach (string id in new[]
			{
				"slidetoggle.DPadUp.up", "meter.SubtitlesY.dpad", "group.TargetedQuery.TargetedQuery",
				"text.GenericExpText.GeneralExperience", "slidefader2.ExpAmounts.ExperienceAmounts",
			})
			{
				AssertThat(Engine_HudLayout.AdmitsPartnerCorner(Piece(id, 0.5f, 0.5f, 0f))).OverrideFailureMessage(id).IsTrue();
			}

			foreach (string id in new[]
			{
				"group.CoopHealth.CoopHealth", "group.SpellCharging2.SpellCharging2", "group.PlayerHealth.PlayerHealth",
				"group.QuestBox.TopBox", "slidefader2.Subtitles.Subtitles",
			})
			{
				AssertThat(Engine_HudLayout.AdmitsPartnerCorner(Piece(id, 0.5f, 0.5f, 0f))).OverrideFailureMessage(id).IsFalse();
			}

			AssertThat(Engine_HudLayout.MirrorsPartnerCorner).IsTrue();
		}
		finally
		{
			Engine_Title.Active = previous;
		}
	}

	[TestCase]
	public void TheViewTheShellAndTheGuestStatementFollowTheCorner()
	{
		if (Refii.Tests.Modding.GodotModScripts.RepoRoot() is not { } root)
		{
			return;
		}

		string view = File.ReadAllText(Path.Combine(root, "Godot", "src", "Engine", "ui", "Engine_HudView.cs"));
		int admits = view.IndexOf("private bool Admits(Engine_HudLayout.Piece piece)", StringComparison.Ordinal);
		int job = view.IndexOf("if (JobPlayer != 0 && Engine_HudLayout.IsJobPiece(piece))", admits, StringComparison.Ordinal);
		AssertThat(admits > 0 && job > admits).IsTrue();
		AssertThat(view[admits..job]).Contains("return Engine_HudLayout.AdmitsPartnerCorner(piece);");
		AssertThat(view).Contains("Engine_UiSeats.Of(Window, PartnerCorner ? Engine_UiSeats.Seat.Whole : Seat);");
		AssertThat(view).Contains("Vector2 extent = PartnerCorner ? Engine_HudLayout.PartnerSide(frame.Extent) : frame.Extent;");
		AssertThat(view).Contains("at.X += Engine_HudLayout.PartnerSideCentre(frame.Extent);");
		AssertThat(view).Contains("_modMeters.Visible = !PartnerCorner;");

		string ui = File.ReadAllText(Path.Combine(root, "Godot", "src", "Titles", "Fable2", "game", "GameUi.cs"));
		AssertThat(ui).Contains("_hudTwo.PartnerCorner = PartnerCornerDrawn;");
		string two = File.ReadAllText(Path.Combine(root, "Godot", "src", "Titles", "Fable2", "game", "GameUiPlayerTwoHud.cs"));
		AssertThat(two).Contains("!Refii.Core.Engine_Views.Split && CoopSession.LocalCoop && Fable2PageProviders.CoopOwnHero;");

		string twoHud = File.ReadAllText(Path.Combine(root, "Fable2", "src", "vfs", "src", "hooks", "p2_hud_stated.cpp"));
		AssertThat(twoHud).Contains(
			"RefiiCoopSplitScreen() != 0 || (RefiiCoopIsLocalGame(base) != 0 && refii_bridge_two_is_hero() != 0);");
	}
}
