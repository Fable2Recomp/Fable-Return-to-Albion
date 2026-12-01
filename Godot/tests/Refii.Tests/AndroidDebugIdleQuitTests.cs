namespace Refii.Tests;

using GdUnit4;
using static GdUnit4.Assertions;
using Refii.Game;

[TestSuite]
public class AndroidDebugIdleQuitTests
{
    [TestCase]
    public void OffUntilArmedAndUntilTheMinutesPass()
    {
        AssertThat(GameDebugServer.IsIdleQuitDue(5, -1, 10_000_000)).IsFalse();      // no request yet
        AssertThat(GameDebugServer.IsIdleQuitDue(0, 1_000, 10_000_000)).IsFalse();    // setting off
        AssertThat(GameDebugServer.IsIdleQuitDue(5, 1_000, 1_000 + 299_999)).IsFalse();
        AssertThat(GameDebugServer.IsIdleQuitDue(5, 1_000, 1_000 + 300_000)).IsTrue();
    }
}
