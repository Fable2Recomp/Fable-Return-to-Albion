using System.Collections.Generic;

using Refii.Ui;

namespace Refii.Titles.Fable2;

using Refii.Host;

/// <summary>
/// <see cref="Engine_UiSource"/> and Fable 2's own reads (<see cref="Fable2UiSource"/>) answered by the live guest through <see cref="HostBridge"/>.
/// Pure pass-through: no caching, no gating.
/// </summary>
public sealed class HostUiSource : Fable2UiSource
{
	/// <summary>Makes the live guest the UI's source for the rest of the session.</summary>
	public static void Install() => Current = new HostUiSource();

	public override bool IsLive => true;

	public override List<Engine_UiModel.Presentation> GetPresentations() =>
		HostBridge.GetPresentations();

	public override Engine_UiModel.ScreenFade GetScreenFade() => HostBridge.GetScreenFade();

	public override Engine_UiModel.InGameScreens? GetInGameScreens() =>
		HostBridge.GetInGameScreens();

	public override List<Engine_UiModel.MenuRow> GetMenuRows(out ulong generation) =>
		HostBridge.GetMenuRows(out generation);

	public override uint MenuScreenId() => Fable2Bridge.GetMenuScreenId();

	public override Engine_UiModel.MenuBoxState? GetMenuBox() => HostBridge.GetMenuBox();

	/// <summary>
	/// `F = *(*(*(0x83496AC0)+8)+0x50)` (0x8230FF44..0x8230FF64, gated on `byte_83496AC4`); the
	/// main-menu root `*(F+0xB8)` (vt 0x820D0934) and the title `*(F+0xB4)` (vt 0x820D09C4).
	/// Either sets `+57` when it raises the dialog (`sub_826E1C50`, `sub_826E3580`); the root takes
	/// the answer in mode `+24 == 6` (set on DIALOG_ACTIVE, `sub_826E1040`), the title in mode 12.
	/// </summary>
	private static readonly (uint Offset, uint Vtable, uint Accepting)[] DialogOwners =
		{ (0xB8u, 0x820D0934u, 6u), (0xB4u, 0x820D09C4u, 12u) };

	private uint _frontEndDialogGuestFrame;
	private FrontEndDialogState? _frontEndDialogCached;

	public override FrontEndDialogState? GetFrontEndDialog()
	{
		if (HostBridge.IsInGame)
		{
			return null;
		}

		uint guestFrame = Refii.Core.Engine_GuestFrame.Frame;
		if (guestFrame != 0u && guestFrame == _frontEndDialogGuestFrame)
		{
			return _frontEndDialogCached;
		}

		// The pointer and its gate byte are read SEPARATELY. In TU1 the gate (`byte_83496AC4`)
		// follows the pointer; without the title update it sits three bytes BEFORE it
		// (`byte_83496925`, pointer at 0x83496928), so one two-word read is only right in TU1.
		uint[] app = HostBridge.Peek(HostBridge.GuestAddress(0x83496AC0u), 1);
		uint[] gate = HostBridge.Peek(HostBridge.GuestAddress(0x83496AC4u), 1);
		if (app.Length != 1 || gate.Length != 1 || app[0] < 0x10000u || (gate[0] >> 24) == 0u)
		{
			_frontEndDialogGuestFrame = guestFrame;
			_frontEndDialogCached = null;
			return null;
		}

		uint[] shell = HostBridge.Peek(app[0] + 8u, 1);
		uint[] front = shell.Length == 1 && shell[0] >= 0x10000u
			? HostBridge.Peek(shell[0] + 0x50u, 1)
			: System.Array.Empty<uint>();
		if (front.Length != 1 || front[0] < 0x10000u)
		{
			_frontEndDialogGuestFrame = guestFrame;
			_frontEndDialogCached = null;
			return null;
		}

		foreach ((uint offset, uint vtable, uint accepting) in DialogOwners)
		{
			uint[] owner = HostBridge.Peek(front[0] + offset, 1);
			if (owner.Length != 1 || owner[0] < 0x10000u)
			{
				continue;
			}

			// +0 vtable, +24 mode, +56..+59 holds the +57 flag.
			uint[] words = HostBridge.Peek(owner[0], 15);
			if (words.Length != 15 || HostBridge.GuestAddressToTu1(words[0]) != vtable || ((words[14] >> 16) & 0xFFu) == 0u)
			{
				continue;
			}

			FrontEndDialogState found = new(owner[0], words[6] == accepting);
			_frontEndDialogGuestFrame = guestFrame;
			_frontEndDialogCached = found;
			return found;
		}

		_frontEndDialogGuestFrame = guestFrame;
		_frontEndDialogCached = null;
		return null;
	}

	/// <summary>
	/// The screen the showing box stands on, by the guest's own mapping — the class's type (vtable
	/// slot 7, `li r3,N`, the kind its Open stated) through `sub_823D0B90`: 0 → 3, 2 → 19, 3 → 4,
	/// 4 → 5, 5 → 6, 6..8 → 7. Screen 7 (`displaybox.bgf`, the `infocard` book) stands only for the
	/// hold-to-accept card (8): the acceptance and button boxes (6, 7) are the display-box panel's
	/// (Engine_UiStatedSurface.DisplayBox), and standing the book for them too drew them twice.
	/// </summary>
	public override uint DisplayBoxScreen() => ScreenOfBox(Engine_UiDisplayBoxes.Showing?.Kind ?? -1);

	/// <summary>The screen a box of <paramref name="kind"/> stands on, <see cref="uint.MaxValue"/> for none.</summary>
	public static uint ScreenOfBox(int kind) => kind switch
	{
		Engine_UiDisplayBoxes.Message => 3u,
		Engine_UiDisplayBoxes.Query => 19u,
		Engine_UiDisplayBoxes.Adjuster => 4u,
		Engine_UiDisplayBoxes.Quest => 5u,
		Engine_UiDisplayBoxes.Intermission => 6u,
		Engine_UiDisplayBoxes.AcceptHold => 7u,
		_ => uint.MaxValue,
	};

	public override Engine_UiModel.PauseState? GetPauseState() => HostBridge.GetPauseState();

	public override List<Engine_UiModel.MapMarker> GetMapMarkers() => HostBridge.GetMapMarkers();

	public override Engine_UiModel.SpellAssignState GetSpellAssign() => HostBridge.GetSpellAssign();

	public override Engine_UiModel.SpellWheelState GetSpellWheel(int player) => HostBridge.GetSpellWheel(player);

	public override Engine_UiModel.SpellWheelState GetSpellBlade() => Fable2Bridge.GetSpellBlade();

	public override Dictionary<uint, float> GetHudMeters() => HostBridge.GetHudMeters();

	public override Dictionary<uint, Refii.Ui.Engine_UiSource.HudPulser> GetHudPulsers() => HostBridge.GetHudPulsers();

	public override Dictionary<uint, string> GetHudTexts() => HostBridge.GetHudTexts();

	public override Dictionary<uint, uint> GetHudScriptTexts() => Fable2Bridge.GetHudScriptTexts();

	public override Dictionary<uint, float> GetHudScriptMeters() =>
		Fable2Bridge.GetHudScriptMeters();

	public override bool FillHud(Dictionary<uint, float> meters,
		Dictionary<uint, Refii.Ui.Engine_UiSource.HudPulser> pulsers, Dictionary<uint, string> texts,
		Dictionary<uint, float> scriptMeters, Dictionary<uint, uint> scriptTexts)
	{
		HostBridge.FillHudMeters(meters);
		HostBridge.FillHudPulsers(pulsers);
		HostBridge.FillHudTexts(texts);
		Fable2Bridge.FillHudScriptMeters(scriptMeters);
		Fable2Bridge.FillHudScriptTexts(scriptTexts);
		return true;
	}

	public override Engine_UiModel.SaveState GetSaveState() => HostBridge.GetSaveState();

	public override List<Engine_UiModel.Language> GetLanguages() => HostBridge.GetLanguages();

	public override Engine_UiModel.AchievementUnlock[] GetAchievementUnlocks(
		ulong afterSequence, int max = 16) =>
		HostBridge.GetAchievementUnlocks(afterSequence, max);

	public override byte[]? GetTitleXdbf() => HostBridge.GetTitleXdbf();

	public override void SetAchievementUnlocks(uint[] ids, ulong[] unlockFiletimes) =>
		HostBridge.SetAchievementUnlocks(ids, unlockFiletimes);

	public override uint GetAchievementsUiRequests() => HostBridge.GetAchievementsUiRequests();

	public override List<Engine_UiModel.GuiNativeCall> TakeGuiNativeCalls() =>
		HostBridge.TakeGuiNativeCalls();

	public override (ulong Intercepted, uint Pending, uint Named) GuiNativeCounters() =>
		HostBridge.GuiNativeCounters();

	public override List<Engine_UiModel.MenuChunk> TakeMenuChunks() =>
		Fable2Bridge.TakeMenuChunks();

	public override bool MenuPopulating() => HostBridge.MenuPopulating();

	public override void SetPredicate(string name, bool value) =>
		HostBridge.SetGuiPredicate(name, value);

	public override void SetPredicate(string name, float value) =>
		HostBridge.SetGuiPredicate(name, value);

	public override void SuppressNative(string name) => HostBridge.SuppressGuiNative(name);

	public override uint PostFrontEndAction(string name) => HostBridge.PostFrontEndAction(name);

	public override uint ScreenAction(uint code) => HostBridge.ScreenAction(code);

	public override uint MenuEvent(string name, int eventType, uint id) =>
		HostBridge.MenuEvent(name, eventType, id);

	public override void StateHighlightedRow(uint screen, int eventType, int id, string name, string label) =>
		HostBridge.SetHighlightedRow(screen, eventType, id, name, label);

	public override void StateListFoldDepth(uint screen, uint depth) =>
		Fable2Bridge.SetListFoldDepth(screen, depth);


	public override bool PauseTabSelect(uint tab) => HostBridge.PauseTabSelect(tab);

	public override uint AssignSpell(int slot, int spell, int player = 1) => HostBridge.AssignSpell(slot, spell, player);
}
