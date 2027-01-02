namespace Refii.Titles.Fable2;

/// <summary>
/// The frame of the loading screen's turning cogs, kept going while the guest cannot step it.
///
/// The guest steps its counter once more than 1/15 s has passed since the last step (disc 0x8235b070
/// .. 0x8235b0b0, its 15 at dbl_83497420), on the renderer thread, so on the console the cogs turn for the
/// whole load. Here that thread stands still for seconds while Godot builds the world. Once the counter has
/// stood for <see cref="StallSeconds"/>, the cogs step on at the guest's rate, and those steps stay added
/// when the guest counts again, so they never turn back.
/// </summary>
internal sealed class LoadingCogs
{
	internal const double StepsPerSecond = 15.0;

	/// <summary>Longer than any gap between two of the guest's own steps while it is running.</summary>
	internal const double StallSeconds = 0.25;

	private uint _stated;
	private uint _shown;
	private double _steppedAt;

	/// <summary>The frame to draw at <paramref name="now"/> (seconds) for the guest's counter.</summary>
	internal uint Frame(uint stated, double now)
	{
		if (stated < _stated)
		{
			// A new screen counts from its own start.
			_shown = stated;
			_steppedAt = now;
		}
		else if (stated > _stated)
		{
			_shown += stated - _stated;
			_steppedAt = now;
		}
		else if (now - _steppedAt > StallSeconds)
		{
			uint steps = (uint)((now - _steppedAt - StallSeconds) * StepsPerSecond);
			_shown += steps;
			_steppedAt += steps / StepsPerSecond;
		}

		_stated = stated;
		return _shown;
	}
}
