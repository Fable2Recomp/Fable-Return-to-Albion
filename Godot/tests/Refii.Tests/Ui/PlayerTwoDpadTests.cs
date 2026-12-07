namespace Refii.Tests.Ui;

using System;
using System.IO;
using System.Linq;
using GdUnit4;
using Refii.Bnk;
using Refii.Core;
using Refii.Titles.Fable2;
using Refii.Ui;
using static GdUnit4.Assertions;

/// <summary>
/// Player two's d-pad in their split half (Fable2PlayerTwoDpad, GameUiPlayerTwoHud.DriveDpadTwo): each slot
/// draws the icon the guest's fill states for hero two, and its toggle — the slot's highlight, hud.bgf's
/// `On` slide with the pulsing glow — stands `Off`, because nothing states a highlight for hero two. Before
/// this the toggle was set `On` whenever the fill gave art, which every slot always has (an empty slot
/// is `expressions.tex`), so all four slots pulsed. Pure: no Godot object is built.
/// </summary>
[TestSuite]
public class PlayerTwoDpadTests
{
	[TestCase]
	public void TheTogglesAreTheSlotsInTheGuestsOrder()
	{
		// sub_823D34B8: up, left, down, right — the order the fill's icons come in.
		AssertThat(string.Join(",", Fable2PlayerTwoDpad.Toggles)).IsEqual("DPadUp,DPadLeft,DPadDown,DPadRight");
		AssertThat(Fable2PlayerTwoDpad.Off).IsEqual(1);
		AssertThat(Fable2PlayerTwoDpad.On).IsEqual(2);
	}

	[TestCase]
	public void ASlotDrawsTheStatedIconOrItsAuthoredArt()
	{
		const uint authored = 0x1234ABCDu;
		uint empty = Fable2PlayerTwoDpad.Texture("Art\\GUI\\WheelIcons\\expressions.tex", authored);
		AssertThat(empty).IsEqual(Engine_GameHash.ResourcePath("art\\gui\\wheelicons\\expressions.tex"));
		// The engine hashes the lowercased path: any casing the definition states draws the same art.
		AssertThat(Fable2PlayerTwoDpad.Texture("ART\\gui\\WheelIcons\\Expressions.TEX", authored)).IsEqual(empty);
		// Nothing stated (the half before its first statement): the slot element's own texture.
		AssertThat(Fable2PlayerTwoDpad.Texture(string.Empty, authored)).IsEqual(authored);
	}

	[TestCase]
	public void TheDriverStatesNoHighlightForPlayerTwo()
	{
		if (RepoRoot() is not { } root)
		{
			return;
		}

		string source = File.ReadAllText(Path.Combine(root, "Godot", "src", "Titles", "Fable2", "game", "GameUiPlayerTwoHud.cs"));
		AssertThat(source.Contains("_hudTwoDpadSlides[ordinal] = Fable2PlayerTwoDpad.Off;", StringComparison.Ordinal)).IsTrue();
		AssertThat(source.Contains("icons[i].Length != 0 ? 2 : 1", StringComparison.Ordinal)).IsFalse();
		// A mod's own statement for player two is still laid over it, after the fill.
		int fill = source.IndexOf("Fable2PlayerTwoDpad.Off;", StringComparison.Ordinal);
		int mods = source.IndexOf("ApplyHudOverridesTwo(bindings);", StringComparison.Ordinal);
		AssertThat(mods).IsGreater(fill);
	}

	/// <summary>hud.bgf itself: each slot's toggle `Off` draws its icon with the sparkles out, `On` turns the glow on.</summary>
	[TestCase]
	public void TheSlotsOnSlideIsTheGlow()
	{
		if (Hud() is not { } screen)
		{
			Console.WriteLine("[p2-dpad] no packaged install beside the tree (REFII_GAME_DATA); hud.bgf's d-pad slides not read here");
			return;
		}

		uint opacity = Engine_GameHash.AttributeId("opacity");
		foreach (string slot in new[] { "up", "left", "down", "right" })
		{
			UiNode comp = screen.Nodes.First(n => n.Name == slot && n.Parent?.Name == "group" && n.Parent.Parent?.Name == "dpadmenu");
			UiNode icon = comp.Children.First(c => c.Name == slot);
			UiNode sparkles = comp.Children.First(c => c.Name == "sparkles");
			BgfSlide[] owned = screen.Document.Slides.Where(s => s.OwnerElement == comp.Ordinal).ToArray();
			AssertThat(owned.Length).IsGreaterEqual(3);
			BgfSlide off = owned[Fable2PlayerTwoDpad.Off];
			BgfSlide on = owned[Fable2PlayerTwoDpad.On];
			AssertThat(off.Name).IsEqual("Off");
			AssertThat(on.Name).IsEqual("On");

			foreach (BgfSlide slide in new[] { off, on })
			{
				AssertThat(slide.Entries.Single(e => e.ElementOrdinal == icon.Ordinal).Active).IsTrue();
			}

			BgfSlideEntry glowOff = off.Entries.Single(e => e.ElementOrdinal == sparkles.Ordinal);
			BgfSlideEntry glowOn = on.Entries.Single(e => e.ElementOrdinal == sparkles.Ordinal);
			float? hidden = OpacityOf(glowOff, opacity);
			bool offDrawn = glowOff.Active && !(hidden is <= 0f);
			AssertThat(offDrawn).OverrideFailureMessage($"{slot}: 'Off' should hide the sparkles").IsFalse();
			AssertThat(glowOn.Active).IsTrue();
			AssertThat(OpacityOf(glowOn, opacity) is null or >= 100f).OverrideFailureMessage($"{slot}: 'On' should draw them").IsTrue();
		}
	}

	private static float? OpacityOf(BgfSlideEntry entry, uint id)
	{
		foreach (BgfAttribute command in entry.Commands ?? Array.Empty<BgfAttribute>())
		{
			if ((command.Id & Engine_GameHash.AttributeIdMask) == id && command.Type == BgfValueType.Float)
			{
				return command.AsFloat();
			}
		}

		return null;
	}

	private static Engine_UiScreen? Hud()
	{
		string? env = Environment.GetEnvironmentVariable(Engine_GameData.EnvironmentVariable);
		string? bank = !string.IsNullOrEmpty(env) && File.Exists(Path.Combine(env, "data", "guiscripts.bnk"))
			? Path.Combine(env, "data", "guiscripts.bnk")
			: null;
		for (string? at = AppContext.BaseDirectory; bank is null && at is not null; at = Path.GetDirectoryName(at))
		{
			string direct = Path.Combine(at, "assets", "Fable2", "game", "data", "guiscripts.bnk");
			bank = File.Exists(direct) ? direct : null;
		}

		if (bank is null || !BnkArchive.TryOpen(bank, out BnkArchive? archive, out _))
		{
			return null;
		}

		using (archive)
		{
			foreach (BnkEntry entry in archive!.Entries)
			{
				if (string.Equals(Path.GetFileName(entry.RelativePath.Replace('\\', '/')), "hud.bgf", StringComparison.OrdinalIgnoreCase))
				{
					return Engine_UiScreen.Parse("hud", archive.ReadEntryBytes(entry), null);
				}
			}
		}

		return null;
	}

	private static string? RepoRoot()
	{
		string? at = AppContext.BaseDirectory;
		for (int i = 0; i < 12 && at != null; i++)
		{
			if (File.Exists(Path.Combine(at, "Fable2", "versions", "Fable2TU1", "refii_config.toml")))
			{
				return at;
			}

			at = Path.GetDirectoryName(at);
		}

		return null;
	}
}
