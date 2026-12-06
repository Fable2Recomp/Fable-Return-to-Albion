namespace Refii.Tests.Titles;

using System.Collections.Generic;
using GdUnit4;
using static GdUnit4.Assertions;
using Refii.Titles.Fable3;
using Refii.Ui;
using JoinMode = Refii.Ui.Engine_UiJoinRequests.JoinMode;

/// <summary>
/// Fable 3's own Join Options feed the join rule: the guest's setter's mode (`@Net.JoinMode`, sub_82431AB0 /
/// disc sub_82413D78 r4) becomes the stated mode, a game's start (`@Game.Starts`) puts back the ctor's
/// Invite Only, and the stated mode is what <see cref="Engine_UiJoinRequests.Mode"/> answers without the
/// kept file being read or written.
/// </summary>
[TestSuite]
public class Fable3JoinModeTests
{
	private static Engine_UiModel.GuiNativeCall Call(string name, params float[] numbers)
	{
		var arguments = new List<Engine_UiModel.GuiNativeArgument>();
		foreach (float number in numbers)
		{
			arguments.Add(new Engine_UiModel.GuiNativeArgument(Engine_UiModel.GuiNativeArgumentKind.Number,
				number.ToString(System.Globalization.CultureInfo.InvariantCulture)));
		}

		return new Engine_UiModel.GuiNativeCall(name, arguments);
	}

	private static void Quietly(System.Action body)
	{
		System.Action<string> log = Fable3JoinMode.Log;
		JoinMode? stated = Engine_UiJoinRequests.StatedMode;
		Fable3JoinMode.Log = _ => { };
		try
		{
			body();
		}
		finally
		{
			Fable3JoinMode.Log = log;
			Engine_UiJoinRequests.StatedMode = stated;
		}
	}

	[TestCase]
	public void TheGuestsThreeModesAreOurThreeLevels()
	{
		AssertThat(Fable3JoinMode.FromGuest(0)).IsEqual(JoinMode.Anyone);
		AssertThat(Fable3JoinMode.FromGuest(1)).IsEqual(JoinMode.InvitesOnly);
		AssertThat(Fable3JoinMode.FromGuest(2)).IsEqual(JoinMode.NoOne);
		// The guest's own box reads any other value as row 1, Open to Everyone (sub_829BFAC0).
		AssertThat(Fable3JoinMode.FromGuest(3)).IsEqual(JoinMode.Anyone);
		AssertThat(Fable3JoinMode.FromGuest(-1)).IsEqual(JoinMode.Anyone);
	}

	[TestCase]
	public void BeforeTheGameStatesOneTheModeIsInviteOnly() =>
		AssertThat(Fable3JoinMode.Default).IsEqual(JoinMode.InvitesOnly);

	[TestCase]
	public void TheStatedModeIsTheRulesMode() => Quietly(() =>
	{
		AssertThat(Fable3JoinMode.Take(Call("@Net.JoinMode", 2f))).IsTrue();
		AssertThat(Engine_UiJoinRequests.StatedMode).IsEqual(JoinMode.NoOne);
		AssertThat(Engine_UiJoinRequests.Mode).IsEqual(JoinMode.NoOne);

		AssertThat(Fable3JoinMode.Take(Call("@Net.JoinMode", 0f))).IsTrue();
		AssertThat(Engine_UiJoinRequests.Mode).IsEqual(JoinMode.Anyone);

		AssertThat(Fable3JoinMode.Take(Call("@Net.JoinMode", 1f))).IsTrue();
		AssertThat(Engine_UiJoinRequests.Mode).IsEqual(JoinMode.InvitesOnly);
	});

	[TestCase]
	public void AGameStartPutsBackInviteOnlyAndASavesLoadRestatesItsOwn() => Quietly(() =>
	{
		Fable3JoinMode.Take(Call("@Net.JoinMode", 2f));
		AssertThat(Fable3JoinMode.Take(Call("@Game.Starts"))).IsTrue();
		AssertThat(Engine_UiJoinRequests.Mode).IsEqual(JoinMode.InvitesOnly);

		// The save's load (CECPlayer_vf11) states its kept mode after the start.
		Fable3JoinMode.Take(Call("@Net.JoinMode", 2f));
		AssertThat(Engine_UiJoinRequests.Mode).IsEqual(JoinMode.NoOne);
	});

	[TestCase]
	public void ForgettingLeavesNoStatedMode() => Quietly(() =>
	{
		Fable3JoinMode.Take(Call("@Net.JoinMode", 2f));
		Fable3JoinMode.Forget();
		AssertThat(Engine_UiJoinRequests.StatedMode.HasValue).IsFalse();
	});

	[TestCase]
	public void OtherStatementsAreNotTaken() =>
		AssertThat(Fable3JoinMode.Take(Call("@Screen.Online", 1f))).IsFalse();

	/// <summary>Off declines every ask on arrival; Invite Only lets friends ask; Open to Everyone lets anyone ask.</summary>
	[TestCase]
	public void EachGuestModeSaysWhoMayAsk()
	{
		AssertThat(Engine_UiJoinAsks.MayAsk(Fable3JoinMode.FromGuest(2), friend: true)).IsFalse();
		AssertThat(Engine_UiJoinAsks.MayAsk(Fable3JoinMode.FromGuest(2), friend: false)).IsFalse();
		AssertThat(Engine_UiJoinAsks.MayAsk(Fable3JoinMode.FromGuest(1), friend: true)).IsTrue();
		AssertThat(Engine_UiJoinAsks.MayAsk(Fable3JoinMode.FromGuest(1), friend: false)).IsFalse();
		AssertThat(Engine_UiJoinAsks.MayAsk(Fable3JoinMode.FromGuest(0), friend: true)).IsTrue();
		AssertThat(Engine_UiJoinAsks.MayAsk(Fable3JoinMode.FromGuest(0), friend: false)).IsTrue();
	}
}
