namespace Refii.Titles.Fable3;

using Godot;
using Refii.Ui;

/// <summary>
/// Fable 3's own Join Options, as its game states them, are the join rule's mode
/// (<see cref="Engine_UiJoinRequests.StatedMode"/>): `@Net.JoinMode(mode)` is the guest's setter
/// sub_82431AB0 / disc sub_82413D78 called with r4 = mode (session_boxes.cpp) — by the Join Options
/// box's answer and by every save load (CECPlayer_vf11). `@Game.Starts` is the main game's start
/// builder (mod_events_hooks.cpp), before the load it pushes: a new game states no mode, and the
/// CECPlayer ctor's own is Invite Only (`li r29,1` / `stw r29,0x6C(r31)` TU3 0x8242D180, disc
/// 0x8240F9C0), so a start puts it back to Invite Only and a save's load restates its own after.
/// </summary>
public static class Fable3JoinMode
{
	/// <summary>The mode before the game states one: the CECPlayer ctor's 1, Invite Only.</summary>
	public const Engine_UiJoinRequests.JoinMode Default = Engine_UiJoinRequests.JoinMode.InvitesOnly;

	public static System.Action<string> Log { get; set; } = message => GD.Print(message);

	/// <summary>
	/// The guest's mode as our level: 0 Open to Everyone = <c>Anyone</c>, 1 Invite Only =
	/// <c>InvitesOnly</c>, 2 Off = <c>NoOne</c>. Any other value is read as the guest's own box reads
	/// it (sub_829BFAC0: anything else is row 1, Open to Everyone; the setter's joinable byte is
	/// mode != 2).
	/// </summary>
	public static Engine_UiJoinRequests.JoinMode FromGuest(int mode) => mode switch
	{
		1 => Engine_UiJoinRequests.JoinMode.InvitesOnly,
		2 => Engine_UiJoinRequests.JoinMode.NoOne,
		_ => Engine_UiJoinRequests.JoinMode.Anyone,
	};

	/// <summary>Fable 3 is running: its mode is Invite Only until its game states one.</summary>
	public static void Register(Engine_UiGuiNatives router)
	{
		Engine_UiJoinRequests.StatedMode = Default;
		router.Register("@Net.JoinMode", call => Take(call));
		router.Register("@Game.Starts", call => Take(call));
	}

	/// <summary>Takes one statement as the router would (the tests' entry); false when it is not this one's.</summary>
	public static bool Take(Engine_UiModel.GuiNativeCall call)
	{
		switch (call.Name)
		{
			case "@Net.JoinMode":
				State(FromGuest((int)call.Argument(0).Number), "stated");
				return true;
			case "@Game.Starts":
				State(Default, "a game starts");
				return true;
			default:
				return false;
		}
	}

	/// <summary>Fable 3 is gone: the join rule reads the kept option again.</summary>
	public static void Forget() => Engine_UiJoinRequests.StatedMode = null;

	private static void State(Engine_UiJoinRequests.JoinMode mode, string why)
	{
		if (Engine_UiJoinRequests.StatedMode != mode)
		{
			Log($"[fable3-join] join mode {mode} ({why})");
		}

		Engine_UiJoinRequests.StatedMode = mode;
	}
}
