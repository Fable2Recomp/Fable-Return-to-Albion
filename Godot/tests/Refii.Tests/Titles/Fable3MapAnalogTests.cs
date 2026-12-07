namespace Refii.Tests.Titles;

using GdUnit4;
using static GdUnit4.Assertions;
using Refii.Titles.Fable3;

/// <summary>The world map's trigger and sticks as its owner's levers (Fable3MapInput, map_input.cpp).</summary>
[TestSuite]
public class Fable3MapAnalogTests
{
	[TestCase]
	public void TheMapsTriggerAndSticksAreItsOwnersLevers()
	{
		// LT is XboxButton 15 once the pad read's (v - 5) * 256 / 251 is non-zero: past 5.
		AssertThat(Fable3MapInput.Levers(0u, Fable3MapInput.WithTrigger(0u, 6u), 1, 1)).ContainsExactly("map:1:125");
		AssertThat(Fable3MapInput.Levers(0u, Fable3MapInput.WithTrigger(0u, 5u), 1, 1)).IsEmpty();
		uint held = Fable3MapInput.WithTrigger(0u, 255u);
		AssertThat(Fable3MapInput.Levers(held, held, 2, 2)).IsEmpty();
		// A stick is stated when its value changes, at rest too; the cursor is 3, the orbit 122.
		AssertThat(Fable3MapInput.StickLever(1, Fable3MapInput.CursorStick, (0f, 0f), (0.5f, -1f))).IsEqual("map:1:3:0.5:-1");
		AssertThat(Fable3MapInput.StickLever(2, Fable3MapInput.OrbitStick, (0.25f, 0f), (0f, 0f))).IsEqual("map:2:122:0:0");
		AssertThat(Fable3MapInput.StickLever(1, Fable3MapInput.CursorStick, (0.5f, 0.5f), (0.5f, 0.5f))).IsNull();
	}
}
