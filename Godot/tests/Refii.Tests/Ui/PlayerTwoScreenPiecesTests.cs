namespace Refii.Tests.Ui;

using System;
using System.IO;
using GdUnit4;
using Godot;
using Refii.Titles.Fable2;
using Refii.Titles.Fable3;
using Refii.Ui;
using static GdUnit4.Assertions;

/// <summary>
/// The HUD's screen pieces on a couch split (Fable2HudLayout, Engine_HudLayout): the corner box and the four pieces the
/// shipped game never states (job multiplier, generic / crucible meter, price widget) stand in both halves; the boss bar
/// once for the window; while a job's worker is stated the job's pieces stand on that player's screen only — online, on
/// the worker's machine only. Piece ids are the ones the game's `[hud-view]` lines name. Pure, plus source pins.
/// </summary>
[TestSuite]
public class PlayerTwoScreenPiecesTests
{
	private static Engine_HudLayout.Piece Piece(string id, string art, string value = "") =>
		new(id, art, new Engine_HudLayout.Anchor(0.5f, 0.5f), Vector2.Zero, value);

	private static readonly Engine_HudLayout.Piece[] CornerBox =
	{
		Piece("slidetoggle.Subtitles.CornerBox", "CornerBox", "Subtitles"),
		Piece("meter.SubtitlesY.CornerBox", "CornerBox", "SubtitlesY"),
		Piece("slidefader2.Corner.CornerBox", "CornerBox", "Corner"),
		Piece("meter.CornerX.CornerBox", "CornerBox", "CornerX"),
		Piece("meter.CornerY.BoxMiddle", "BoxMiddle", "CornerY"),
		Piece("meter.CornerY.topleftcorner", "topleftcorner", "CornerY"),
		Piece("slidetoggle.Counter1.Counter1", "Counter1", "Counter1"),
		Piece("slidetoggle.CounterFlash4.Counter", "Counter", "CounterFlash4"),
		Piece("text.Counter3.Text", "Text", "Counter3"),
	};

	private static readonly Engine_HudLayout.Piece JobMultiplier = Piece("group.JobMultiplier.JobMultiplier", "JobMultiplier");

	private static readonly Engine_HudLayout.Piece[] NeverStated =
	{
		Piece("slidefader2.GenericMeter.GenericMeter", "GenericMeter", "GenericMeter"),
		Piece("meter.GenericMeter.Bar", "Bar", "GenericMeter"),
		Piece("slidefader2.CrucibleMeter.CrucibleMeter", "CrucibleMeter", "CrucibleMeter"),
		Piece("meter.CrucibleMeter.Bar", "Bar", "CrucibleMeter"),
		Piece("slidefader2.PriceWidget.PriceWidget", "PriceWidget", "PriceWidget"),
	};

	private static readonly Engine_HudLayout.Piece[] BossBar =
	{
		Piece("slidefader2.ShardHealth.ShardHealth", "ShardHealth", "ShardHealth"),
		Piece("meter.ShardHealth.Bar", "Bar", "ShardHealth"),
		Piece("text.ShardHealth.Text", "Text", "ShardHealth"),
	};

	private static readonly Engine_HudLayout.Piece TopBox = Piece("group.QuestBox.TopBox", "TopBox");

	[TestCase]
	public void TheCornerBoxIsTheScreensAndTheJobs()
	{
		Fable2HudLayout f2 = Fable2HudLayout.Instance;
		foreach (Engine_HudLayout.Piece piece in CornerBox)
		{
			AssertThat(f2.SharedOnSplit(piece)).OverrideFailureMessage(piece.Id).IsTrue();
			AssertThat(f2.IsJobPiece(piece)).OverrideFailureMessage(piece.Id).IsTrue();
			AssertThat(f2.OnceForTheWindow(piece)).OverrideFailureMessage(piece.Id).IsFalse();
		}

		AssertThat(f2.SharedOnSplit(JobMultiplier)).IsTrue();
		AssertThat(f2.IsJobPiece(JobMultiplier)).IsTrue();
	}

	[TestCase]
	public void TheNeverStatedPiecesAreTheScreensInBothHalves()
	{
		foreach (Engine_HudLayout.Piece piece in NeverStated)
		{
			AssertThat(Fable2HudLayout.Instance.SharedOnSplit(piece)).OverrideFailureMessage(piece.Id).IsTrue();
			AssertThat(Fable2HudLayout.Instance.IsJobPiece(piece)).OverrideFailureMessage(piece.Id).IsFalse();
			AssertThat(Fable2HudLayout.Instance.OnceForTheWindow(piece)).OverrideFailureMessage(piece.Id).IsFalse();
		}
	}

	[TestCase]
	public void TheBossBarIsDrawnOnceForTheWindowAndNeverAddressed()
	{
		Fable2HudLayout f2 = Fable2HudLayout.Instance;
		foreach (Engine_HudLayout.Piece piece in BossBar)
		{
			AssertThat(f2.OnceForTheWindow(piece)).OverrideFailureMessage(piece.Id).IsTrue();
			AssertThat(f2.TakesAddressedNotice(piece)).OverrideFailureMessage(piece.Id).IsFalse();
			AssertThat(f2.SharedOnSplit(piece)).OverrideFailureMessage(piece.Id).IsFalse();
			AssertThat(f2.IsJobPiece(piece)).OverrideFailureMessage(piece.Id).IsFalse();
		}

		AssertThat(f2.OnceForTheWindow(TopBox)).IsTrue();
		AssertThat(f2.TakesAddressedNotice(TopBox)).IsTrue();

		// A once-for-the-window piece that takes no addressed notice is player one's view's on a split, always.
		AssertThat(Engine_HudLayout.AdmitsOnce(Engine_UiSeats.Seat.PlayerOne, 0)).IsTrue();
		AssertThat(Engine_HudLayout.AdmitsOnce(Engine_UiSeats.Seat.PlayerTwo, 0)).IsFalse();
		AssertThat(Engine_HudLayout.AdmitsOnce(Engine_UiSeats.Seat.Whole, 0)).IsTrue();
	}

	[TestCase]
	public void PiecesOutsideTheRuleAreUntouched()
	{
		Fable2HudLayout f2 = Fable2HudLayout.Instance;
		foreach (Engine_HudLayout.Piece piece in new[]
		{
			Piece("group.LookAt.LookAt", "LookAt"), Piece("slidetoggle.Subtitles.LookAt", "LookAt", "Subtitles"),
			Piece("slidetoggle.Subtitles.dpad", "dpad", "Subtitles"), Piece("text.Subtitles.Text", "Text", "Subtitles"),
			Piece("slidetoggle.DPadUp.up", "up", "DPadUp"), Piece("group.PlayerHealth.PlayerHealth", "PlayerHealth"),
		})
		{
			AssertThat(f2.IsJobPiece(piece)).OverrideFailureMessage(piece.Id).IsFalse();
			AssertThat(f2.OnceForTheWindow(piece)).OverrideFailureMessage(piece.Id).IsFalse();
		}

		// The look-at prompt stays out of a couch player two's half (the user's decision).
		AssertThat(f2.SharedOnSplit(Piece("group.LookAt.LookAt", "LookAt"))).IsFalse();
		AssertThat(f2.EachPlayerOnSplit(Piece("group.LookAt.LookAt", "LookAt"))).IsFalse();
	}

	[TestCase]
	public void FableThreeStatesNoJobPieces()
	{
		foreach (Engine_HudLayout.Piece piece in CornerBox)
		{
			AssertThat(Fable3HudLayout.Instance.IsJobPiece(piece)).IsFalse();
		}

		AssertThat(Fable3HudLayout.Instance.TakesAddressedNotice(TopBox)).IsEqual(Fable3HudLayout.Instance.OnceForTheWindow(TopBox));
	}

	[TestCase]
	public void TheJobsSeatFollowsTheStatedWorker()
	{
		// Couch (and solo): the worker's half.
		AssertThat(Engine_HudLayout.JobSeat(0, false, false)).IsEqual(0);
		AssertThat(Engine_HudLayout.JobSeat(1, false, false)).IsEqual(1);
		AssertThat(Engine_HudLayout.JobSeat(2, false, false)).IsEqual(2);

		// Online host: its own hero works -> its window; the joiner works -> not on the host's screen.
		AssertThat(Engine_HudLayout.JobSeat(1, true, false)).IsEqual(1);
		AssertThat(Engine_HudLayout.JobSeat(2, true, false)).IsEqual(-1);
		AssertThat(Engine_HudLayout.JobSeat(0, true, false)).IsEqual(0);

		// Online joiner (its guest's player two).
		AssertThat(Engine_HudLayout.JobSeat(2, true, true)).IsEqual(2);
		AssertThat(Engine_HudLayout.JobSeat(1, true, true)).IsEqual(-1);
		AssertThat(Engine_HudLayout.JobSeat(0, true, true)).IsEqual(0);
		// The meter of this machine's own job is its own, online, whichever pip the job arms.
		AssertThat(Engine_HudLayout.OwnJobMeter(2, true, true)).IsTrue();
		AssertThat(Engine_HudLayout.OwnJobMeter(1, true, false)).IsTrue();
		AssertThat(Engine_HudLayout.OwnJobMeter(-1, true, false)).IsFalse();
		AssertThat(Engine_HudLayout.OwnJobMeter(0, true, true)).IsFalse();
		AssertThat(Engine_HudLayout.OwnJobMeter(2, false, false)).IsFalse();
		AssertThat(Engine_HudLayout.JobSeat(7, false, false)).IsEqual(0);
	}

	[TestCase]
	public void AJobPieceStandsOnTheWorkersScreenOnly()
	{
		Engine_UiSeats.Seat one = Engine_UiSeats.Seat.PlayerOne, two = Engine_UiSeats.Seat.PlayerTwo, whole = Engine_UiSeats.Seat.Whole;
		AssertThat(Engine_HudLayout.AdmitsJob(one, 1)).IsTrue();
		AssertThat(Engine_HudLayout.AdmitsJob(two, 1)).IsFalse();
		AssertThat(Engine_HudLayout.AdmitsJob(one, 2)).IsFalse();
		AssertThat(Engine_HudLayout.AdmitsJob(two, 2)).IsTrue();
		AssertThat(Engine_HudLayout.AdmitsJob(whole, 1)).IsTrue();
		AssertThat(Engine_HudLayout.AdmitsJob(whole, 2)).IsTrue();
		AssertThat(Engine_HudLayout.AdmitsJob(whole, -1)).IsFalse();
		AssertThat(Engine_HudLayout.AdmitsJob(one, -1)).IsFalse();
		AssertThat(Engine_HudLayout.AdmitsJob(two, -1)).IsFalse();
	}

	[TestCase]
	public void TheViewTheShellAndTheCoreLuaStateIt()
	{
		if (Refii.Tests.Modding.GodotModScripts.RepoRoot() is not { } root)
		{
			return;
		}

		string view = File.ReadAllText(Path.Combine(root, "Godot", "src", "Engine", "ui", "Engine_HudView.cs"));
		int admits = view.IndexOf("private bool Admits(Engine_HudLayout.Piece piece)", StringComparison.Ordinal);
		int whole = view.IndexOf("if (Seat == Engine_UiSeats.Seat.Whole)", admits, StringComparison.Ordinal);
		AssertThat(admits > 0 && whole > admits).IsTrue();
		AssertThat(view[admits..whole]).Contains("return Engine_HudLayout.AdmitsJob(Seat, JobPlayer);");
		AssertThat(view).Contains("return Engine_HudLayout.AdmitsOnce(Seat, OnceSeat(piece));");
		AssertThat(view).Contains("bool onWindow = Engine_HudLayout.PlacedOnWindow(frame.IsWhole, once, once ? OnceSeat(built.Rules) : 0);");
		AssertThat(view).Contains("corner.X = Engine_HudLayout.Reflect(corner.X, blockWidth);");

		string ui = File.ReadAllText(Path.Combine(root, "Godot", "src", "Titles", "Fable2", "game", "GameUi.cs"));
		AssertThat(ui).Contains("HostBridge.Stated(HostBridge.StatedValue.JobWorker)");
		AssertThat(ui).Contains("_hud.ExpressionPlayers = jobSeat is 1 or 2 && meter.Mode != 0 ? jobSeat : armed != 0 ? armed : jobSeat == 2 ? 2 : 1;");

		string lua = File.ReadAllText(Path.Combine(root, "Godot", "src", "Titles", "Fable2", "host", "CoopHeroLua.cs"));
		AssertThat(lua).Contains("C.CoSet(co, \"acting\", { RefiiResolve = C.JobWorker, RefiiArg = sign })");
		AssertThat(lua).Contains("C.RunMethodNear(class, \"CustomUpdate\", \"Entity\", key)");
		AssertThat(lua).Contains("key == \"QD020_Item\"");

		string natives = Path.Combine(root, "Fable2", "src", "vfs", "src", "hooks", "mod_lua_natives.cpp");
		if (File.Exists(natives))
		{
			AssertThat(File.ReadAllText(natives)).Contains("refii_bridge_stated_value(26u,");
		}
	}
}
