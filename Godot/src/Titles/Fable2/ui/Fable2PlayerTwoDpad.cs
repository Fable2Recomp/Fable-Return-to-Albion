namespace Refii.Titles.Fable2;

/// <summary>
/// PLAYER TWO'S D-PAD SLOTS: what each slot of player two's half draws. Pure: no guest, no Godot.
/// </summary>
/// <remarks>
/// <para>CONTENT is stated: the guest's own fill, called for hero two in hero two's player update
/// (p2_hud_stated.cpp: `sub_823E51A0` on hero two's component 33, then each slot's `IconGraphic`, or
/// `Art\GUI\WheelIcons\expressions.tex` for an empty slot, as `sub_823D2C98` gives hero one's slot
/// elements through `sub_8286DDC0`).</para>
/// <para>THE TOGGLE IS A HIGHLIGHT, not "the slot has content". hud.bgf's slot components
/// (`dpad.dpad.dpadmenu.group.{up,left,down,right}`, SlideToggle `DPadUp`..`DPadRight`) own two
/// slides: 1 `Off` draws the slot's icon with its `sparkles` hidden (left) or at opacity 0, and
/// 2 `On` the same icon with `sparkles` at opacity 100, whose `glow` pulses 0..100..0 over 1.4 s
/// (tracks 589..595). No guest code names the toggles (the names exist only as Lua strings): the
/// shipped quest scripts state them, for the hero, beside a HUD suggestion for
/// `QuestManager.HeroEntity` (qc060_newbeginning `GUI.ToggleElement("DPadUp", true)` with
/// `Player.AddHUDSuggestionOfType(QuestManager.HeroEntity, "HUDSuggestionLevelUp", …)`, and false
/// when it is removed; qd070 / qo870's costume statues). Nothing states a highlight for hero two,
/// so player two's slots stand at `Off`; a mod's own statement for player two (`hud_slide`) is
/// still applied over it.</para>
/// </remarks>
public static class Fable2PlayerTwoDpad
{
	/// <summary>The slots' toggles in the guest's slot order: up, left, down, right (`sub_823D34B8`).</summary>
	public static readonly string[] Toggles = { "DPadUp", "DPadLeft", "DPadDown", "DPadRight" };

	/// <summary>The toggle's slide with no highlight stated: `Off`, the icon alone. Player two's slots stand here.</summary>
	public const int Off = 1;

	/// <summary>The toggle's highlight slide: `On`, the icon under the pulsing glow.</summary>
	public const int On = 2;

	/// <summary>
	/// The texture a slot of player two's half draws: the icon the fill stated (the engine's hash of its
	/// lowercased path), else the slot element's authored texture.
	/// </summary>
	public static uint Texture(string icon, uint authored) =>
		icon.Length != 0 ? Refii.Core.Engine_GameHash.ResourcePath(icon.ToLowerInvariant()) : authored;
}
