using GdUnit4;
using Refii.Titles.Fable2;
using static GdUnit4.Assertions;

namespace Refii.Tests;

[TestSuite]
public class LoadingCogsTests
{
	private const double PollSeconds = 1.0 / 60.0;

	[TestCase]
	public void TheGuestsOwnStepsAreShownAsStated()
	{
		var cogs = new LoadingCogs();
		for (uint step = 0u; step < 30u; ++step)
		{
			AssertThat(cogs.Frame(step, step * 0.1)).IsEqual(step);
		}
	}

	/// <summary>The guest's renderer stands still while the world is built: the cogs turn on at its rate.</summary>
	[TestCase]
	public void TheCogsKeepTurningWhileTheGuestStandsStill()
	{
		const uint Stated = 35u;
		var cogs = new LoadingCogs();
		cogs.Frame(Stated, 0.0);

		uint shown = Stated;
		for (int poll = 1; poll * PollSeconds < 5.0; ++poll)
		{
			uint next = cogs.Frame(Stated, poll * PollSeconds);
			AssertThat(next - shown <= 1u).IsTrue();
			shown = next;
		}

		AssertThat(shown - Stated >= 70u && shown - Stated <= 72u).IsTrue();
		AssertThat(cogs.Frame(Stated + 1u, 5.0)).IsEqual(shown + 1u);
	}

	[TestCase]
	public void ANewScreenStartsFromItsOwnCount()
	{
		var cogs = new LoadingCogs();
		cogs.Frame(35u, 0.0);
		cogs.Frame(35u, 3.0);
		AssertThat(cogs.Frame(0u, 3.1)).IsEqual(0u);
	}
}
