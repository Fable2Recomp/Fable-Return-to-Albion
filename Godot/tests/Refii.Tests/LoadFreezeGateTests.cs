using GdUnit4;
using Refii.Game;
using static GdUnit4.Assertions;

namespace Refii.Tests;

/// <summary>The load freeze never stops the guest where the mount gate is still waiting on it.</summary>
[TestSuite]
public sealed class LoadFreezeGateTests
{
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
