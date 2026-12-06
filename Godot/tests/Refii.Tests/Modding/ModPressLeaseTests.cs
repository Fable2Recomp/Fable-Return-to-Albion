namespace Refii.Tests.Modding;

using GdUnit4;
using static GdUnit4.Assertions;
using Refii.Game;
using Refii.Mods;

/// <summary>
/// The debug channel's LEASED holds (<see cref="ModInputPresses.Lease"/>): down until the lease runs out
/// unless leased again, let go when a person uses that player's devices; a mod's hold
/// (<see cref="ModInputPresses.Press"/>, both titles' mods) keeps its old rule: down until released.
/// No Godot runtime.
/// </summary>
[TestSuite]
public class ModPressLeaseTests
{
    private static (uint Buttons, uint Lt) Apply(int player, ulong nowMs)
    {
        uint buttons = 0, lt = 0, rt = 0;
        ModInputPresses.Apply(player, ref buttons, ref lt, ref rt, 0, false, nowMs);
        return (buttons, lt);
    }

    [TestCase]
    public void ALeaseLapsesUnlessLeasedAgain()
    {
        ModInputPresses.Clear();
        AssertThat(ModInputPresses.Lease(1, "LT", 1, 1000, 3000)).IsTrue();
        AssertThat(Apply(1, 1000).Lt).IsEqual(255u);
        AssertThat(Apply(1, 3999).Lt).IsEqual(255u);

        // Renewed before it lapses: the deadline moves.
        AssertThat(ModInputPresses.Lease(1, "LT", 1, 3500, 3000)).IsTrue();
        AssertThat(Apply(1, 6499).Lt).IsEqual(255u);
        AssertThat(Apply(1, 6500).Lt).IsEqual(0u);
        AssertThat(ModInputPresses.Any).IsFalse();

        // Released by held 0, as a press is.
        ModInputPresses.Lease(2, "X", 1, 0, 3000);
        AssertThat(ModInputPresses.Lease(2, "X", 0, 10, 3000)).IsTrue();
        AssertThat(Apply(2, 20).Buttons).IsEqual(0u);
        AssertThat(ModInputPresses.Lease(3, "X", 1, 0, 3000)).IsFalse();
        ModInputPresses.Clear();
    }

    [TestCase]
    public void NoLeaseOutlastsTheCeiling()
    {
        ModInputPresses.Clear();
        ModInputPresses.Lease(1, "A", 1, 0, ulong.MaxValue / 2);
        AssertThat(Apply(1, ModInputPresses.MaxLeaseMs - 1).Buttons).IsEqual(ModInputClaims.ButtonA);
        AssertThat(Apply(1, ModInputPresses.MaxLeaseMs).Buttons).IsEqual(0u);
        ModInputPresses.Clear();
    }

    [TestCase]
    public void APersonLetsGoOfTheirPlayersLeasesOnly()
    {
        ModInputPresses.Clear();
        ModInputPresses.Lease(1, "LT", 1, 0, 60_000);
        ModInputPresses.Lease(1, "X", 1, 0, 60_000);
        ModInputPresses.Lease(2, "LT", 1, 0, 60_000);
        ModInputPresses.Press(1, "Y", 1);  // a mod's hold (portal_gun's Y)

        AssertThat(string.Join(",", ModInputPresses.ReleaseLeases(1))).IsEqual("LT,X");
        (uint buttons, uint lt) = Apply(1, 10);
        AssertThat(buttons).IsEqual(ModInputClaims.ButtonY);
        AssertThat(lt).IsEqual(0u);
        AssertThat(Apply(2, 10).Lt).IsEqual(255u);  // player two's lease stands
        AssertThat(ModInputPresses.ReleaseLeases(1).Count).IsEqual(0);
        ModInputPresses.Clear();
    }

    [TestCase]
    public void AModsHoldIsUnchangedByTheClock()
    {
        ModInputPresses.Clear();
        ModInputPresses.Press(1, "Y", 1);
        AssertThat(Apply(1, 0).Buttons).IsEqual(ModInputClaims.ButtonY);
        AssertThat(Apply(1, ulong.MaxValue - 1).Buttons).IsEqual(ModInputClaims.ButtonY);
        ModInputPresses.Clear();
    }

    /// <summary>
    /// Folding each device's own sample in publishes what merging them in place did (both titles' pad 0 and
    /// pads 1-3): buttons OR'd, the harder trigger, the stronger stick push, the earlier on a tie.
    /// </summary>
    [TestCase]
    public void FoldingASampleIsMergingItInPlace()
    {
        var state = new GameInput.PadState { Buttons = ModInputClaims.ButtonB, OtherButtons = ModInputClaims.ButtonB };
        var keys = new GameInput.PadState { Buttons = ModInputClaims.ButtonA, LeftTrigger = 255, LeftY = 32767, RightX = -100 };
        var pad = new GameInput.PadState
        {
            Buttons = ModInputClaims.ButtonX, PhysicalButtons = ModInputClaims.ButtonX, LeftTrigger = 40, RightTrigger = 90,
            LeftY = -32767, LeftX = 5000, RightX = 100,
        };

        state.Fold(keys);
        state.Fold(pad);
        AssertThat(state.Buttons).IsEqual(ModInputClaims.ButtonA | ModInputClaims.ButtonB | ModInputClaims.ButtonX);
        AssertThat(state.PhysicalButtons).IsEqual(ModInputClaims.ButtonX);
        AssertThat(state.OtherButtons).IsEqual(ModInputClaims.ButtonB);  // set before the devices, untouched by them
        AssertThat(state.LeftTrigger).IsEqual(255u);
        AssertThat(state.RightTrigger).IsEqual(90u);
        AssertThat(state.LeftY).IsEqual(32767);  // a tie keeps the earlier push
        AssertThat(state.LeftX).IsEqual(5000);
        AssertThat(state.RightX).IsEqual(-100);
        AssertThat(keys.Active).IsTrue();
        AssertThat(new GameInput.PadState { LeftX = 2000, LeftTrigger = 10 }.Active).IsFalse();
    }

    [TestCase]
    public void APersonIsAButtonATriggerOrAStickPastXInputsRest()
    {
        AssertThat(ModInputPresses.Active(0, 0, 0, 0, 0, 0, 0)).IsFalse();
        AssertThat(ModInputPresses.Active(0, 30, 30, 7849, -7849, 8689, -8689)).IsFalse();  // resting drift
        AssertThat(ModInputPresses.Active(ModInputClaims.ButtonA, 0, 0, 0, 0, 0, 0)).IsTrue();
        AssertThat(ModInputPresses.Active(0, 31, 0, 0, 0, 0, 0)).IsTrue();
        AssertThat(ModInputPresses.Active(0, 0, 0, 0, 7850, 0, 0)).IsTrue();
        AssertThat(ModInputPresses.Active(0, 0, 0, 0, 0, -8690, 0)).IsTrue();
    }
}
