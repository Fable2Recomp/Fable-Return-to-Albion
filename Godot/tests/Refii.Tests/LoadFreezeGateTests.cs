using GdUnit4;
using Refii.Game;
using static GdUnit4.Assertions;

namespace Refii.Tests;

/// <summary>The load freeze never stops the guest where the mount gate is still waiting on it.</summary>
[TestSuite]
public sealed class LoadFreezeGateTests
{
	/// <summary>Either hold stops the guest, and neither lets it run.</summary>
	[TestCase]
	public void EitherLoadHoldStopsTheGuest()
	{
		AssertThat(GameSession.LoadHoldsGuest(worldBuild: false, classicSettle: false)).IsFalse();
		AssertThat(GameSession.LoadHoldsGuest(worldBuild: true, classicSettle: false)).IsTrue();
		AssertThat(GameSession.LoadHoldsGuest(worldBuild: false, classicSettle: true)).IsTrue();
		AssertThat(GameSession.LoadHoldsGuest(worldBuild: true, classicSettle: true)).IsTrue();
	}

	/// <summary>
	/// A phone's guest thread takes the hold before every step, as the main thread's steps do. Without it the
	/// story played on behind the loading screen. The clock is let go when the thread leaves.
	/// </summary>
	[TestCase]
	public void ThePhonesGuestThreadIsHeldDuringALoad()
	{
		string source = Source("game/GameSession.cs");
		int worker = source.IndexOf("private void RunAsyncWorker(", System.StringComparison.Ordinal);
		int step = source.IndexOf("HostBridge.Step()", worker, System.StringComparison.Ordinal);
		string beforeStep = source[worker..step];
		AssertThat(beforeStep).Contains(
			"bool loadHeld = LoadHoldsGuest(GameWorld.FreezeGuestForLoad, Refii.Models.Engine_ClassicLoad.FreezeGuest);");
		AssertThat(beforeStep).Contains("HostBridge.SetTimeBaseFrozen(loadHeld);");
		AssertThat(beforeStep).Contains("if (Paused || Away || loadHeld)");

		int leaving = source.IndexOf("if (clockHeld)", step, System.StringComparison.Ordinal);
		AssertThat(leaving).IsGreater(step);
		AssertThat(source.IndexOf("HostBridge.SetTimeBaseFrozen(false);", leaving, System.StringComparison.Ordinal))
			.IsGreater(leaving);
	}

	/// <summary>
	/// The guest asks once whether a level is still loading. On a phone the main thread can be too busy to
	/// have seen the load by then, so it says when it has looked, after the look that puts the hold up and
	/// only where the guest has a thread of its own.
	/// </summary>
	[TestCase]
	public void ThePhonesMainThreadSaysWhenItHasLookedForALoad()
	{
		string source = Source("game/GameWorld.Streaming.cs");
		int look = source.IndexOf("\t\tFollowGuestIntoTheWorld();", System.StringComparison.Ordinal);
		int asked = source.IndexOf("if (GuestHasItsOwnThread)", look, System.StringComparison.Ordinal);
		int said = source.IndexOf("HostBridge.NoteWorldLook(true);", asked, System.StringComparison.Ordinal);
		AssertThat(look).IsGreater(0);
		AssertThat(asked).IsGreater(look);
		AssertThat(said).IsGreater(asked);
		AssertThat(Source("game/GameWorld.CameraAndClock.cs")).Contains("HostBridge.NoteWorldLook(false);");
	}

	/// <summary>
	/// A phone makes its world only once it sees the guest in the game, which on a first launch was after the
	/// guest had asked. So the guest thread says that looks will come before its first step, and the window
	/// looks until the world stands: without that an ask from the front end would wait out the limit.
	/// </summary>
	[TestCase]
	public void TheLooksArePromisedBeforeTheGuestsFirstStep()
	{
		string session = Source("game/GameSession.cs");
		int worker = session.IndexOf("private void RunAsyncWorker(", System.StringComparison.Ordinal);
		int promised = session.IndexOf("HostBridge.NoteWorldLook(true);", worker, System.StringComparison.Ordinal);
		int step = session.IndexOf("HostBridge.Step()", worker, System.StringComparison.Ordinal);
		AssertThat(promised).IsGreater(worker);
		AssertThat(step).IsGreater(promised);

		string window = Source("game/GameWindow.cs");
		int inGame = window.IndexOf("if (_world is null && GetCachedInGame())", System.StringComparison.Ordinal);
		int before = window.IndexOf("else if (_world is null && _session.AsyncGuestThread && !HostBridge.IsInGame)", inGame, System.StringComparison.Ordinal);
		AssertThat(inGame).IsGreater(0);
		AssertThat(before).IsGreater(inGame);
		AssertThat(window.IndexOf("HostBridge.NoteWorldLook(true);", before, System.StringComparison.Ordinal))
			.IsGreater(before);
	}

	/// <summary>Both titles answer their preload gate with the shared rule, not with the bare hold.</summary>
	[TestCase]
	public void BothTitlesWaitForTheLook()
	{
		foreach (string gate in new[]
		{
			"Fable2/src/vfs/src/hooks/engine_preload_gate.cpp",
			"Fable3/src/hooks/src/view_feed.cpp",
		})
		{
			string source = RepoSourceHelper.ReadRepoFile(gate);
			AssertThat(source).Contains("refii_bridge_world_build_holds_guest() != 0");
			AssertThat(source).NotContains("refii_bridge_world_build_pending()");
		}
	}

	private static string Source(string relative, [System.Runtime.CompilerServices.CallerFilePath] string here = "") =>
		System.IO.File.ReadAllText(System.IO.Path.GetFullPath(
			System.IO.Path.Combine(System.IO.Path.GetDirectoryName(here)!, "../../src", relative)));

	[TestCase]
	public void AFullLevelChangeBelowStateFiveIsNeverFrozen()
	{
		// Fable 3: the level manager is loaded (worldActive) at shell state 2..4, entities placed at 5.
		for (int state = 0; state < 5; state++)
		{
			AssertThat(GameWorld.MayFreezeGuestForLoad(worldActive: true, hasFullLoadInFlight: true, state)).IsFalse();
		}

		AssertThat(GameWorld.MayFreezeGuestForLoad(worldActive: true, hasFullLoadInFlight: true, 5)).IsTrue();
		AssertThat(GameWorld.MayFreezeGuestForLoad(worldActive: true, hasFullLoadInFlight: false, 0)).IsTrue();
		AssertThat(GameWorld.MayFreezeGuestForLoad(worldActive: false, hasFullLoadInFlight: true, 7)).IsFalse();
	}

	[TestCase]
	public void AFreezeIsOnlyAllowedWhereTheMountGateIsSatisfied()
	{
		foreach (bool active in new[] { false, true })
		{
			foreach (bool ready in new[] { false, true })
			{
				foreach (bool full in new[] { false, true })
				{
					for (int state = 0; state <= 9; state++)
					{
						if (!GameWorld.MayFreezeGuestForLoad(active, full, state))
						{
							continue;
						}

						AssertThat(GameWorld.AreGuestEntitiesReadyForMount(
							active, ready, worldActiveSupported: true, full, state, waitFrames: 0, waitLimit: 1)).IsTrue();
					}
				}
			}
		}
	}
}
