namespace Refii.Tests.Ui;

using System;
using System.IO;
using System.Linq;
using GdUnit4;
using static GdUnit4.Assertions;
using Refii.Bnk;
using Refii.Tests.Modding;
using Refii.Titles.Fable2;
using Refii.Ui;

/// <summary>
/// A mods' wheel wedge the guest disabled is drawn (B31: player two's south-west wedge, the Safety item's, an empty
/// orb). Against the shipped <c>hud.bgf</c>: each ring slot's wedge element (<see cref="Engine_UiWheelItems.ItemOrdinal"/>)
/// owns the slides the guest's state setter (TU1 <c>sub_826ACBF8</c>) goes to — 1 'empty' switches its
/// <c>Title</c> and <c>expressions</c> off, 2 'normal' on — so releasing slide 2 shows them; and the HUD feed states
/// that slide for every wedge holding an entry before the resolve.
/// </summary>
[TestSuite]
public class ModWheelWedgeSlideTests
{
	/// <summary>The bank holding the presentations, beside the tree's packaged install; null without one.</summary>
	private static string? ShippedBank()
	{
		for (string? at = AppContext.BaseDirectory; at is not null; at = Path.GetDirectoryName(at))
		{
			string direct = Path.Combine(at, "assets", "Fable2", "game", "data", "guiscripts.bnk");
			if (File.Exists(direct))
			{
				return direct;
			}

			string packaged = Path.Combine(at, "out", "package", "Fable Return to Albion", "assets", "Fable2", "game", "data", "guiscripts.bnk");
			if (File.Exists(packaged))
			{
				return packaged;
			}
		}

		return null;
	}

	private static Engine_UiScreen? Hud()
	{
		string? bank = ShippedBank();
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

	[TestCase]
	public void ADisabledWedgeIsShownAgainBySlideTwo()
	{
		if (Hud() is not { Document: { } file } screen)
		{
			Console.WriteLine("[wheel-wedges] no packaged install beside the tree; the shipped wheel is not read here");
			return;
		}

		var items = new Engine_UiWheelItems(_ => { });
		int count = screen.Nodes.Length;
		for (int slot = 0; slot < 8; ++slot)
		{
			int wedge = items.ItemOrdinal(file, Engine_UiWheelItems.RingPath, slot);
			(int title, int icon) = items.OrdinalsOf(file, new Engine_UiWheelItems.Item(Engine_UiWheelItems.RingPath, slot, "", 0u, ""));
			AssertThat(wedge >= 0).IsTrue();
			AssertThat(screen.Nodes[wedge].Name).IsEqual("item" + slot);
			AssertThat(file.Elements[title].ParentOrdinal).IsEqual(wedge);
			AssertThat(file.Elements[icon].ParentOrdinal).IsEqual(wedge);

			BgfSlide? empty = Engine_UiElementResolve.SlideOf(file, wedge, 1);
			BgfSlide? normal = Engine_UiElementResolve.SlideOf(file, wedge, 2);
			AssertThat(empty?.Name).IsEqual("empty");
			AssertThat(normal?.Name).IsEqual("normal");

			var active = Enumerable.Repeat(true, count).ToArray();
			var stated = new float?[count];
			Engine_UiElementResolve.ReleaseSlideEntries(file, empty!, active, stated);
			AssertThat(active[title]).IsFalse();
			AssertThat(active[icon]).IsFalse();
			Engine_UiElementResolve.ReleaseSlideEntries(file, normal!, active, stated);
			AssertThat(active[title]).IsTrue();
			AssertThat(active[icon]).IsTrue();
		}
	}

	[TestCase]
	public void TheFeedShowsEveryHeldWedgeBeforeTheResolve()
	{
		if (GodotModScripts.RepoRoot() is not { } root)
		{
			return;
		}

		string feed = File.ReadAllText(Path.Combine(root, "Godot", "src", "Titles", "Fable2", "game", "GameUi.cs"));
		int shown = feed.IndexOf("ShowModWheelWedges(doc, slides, active, statedOpacity);", StringComparison.Ordinal);
		int resolve = feed.IndexOf("_hudResolve.Apply(slides, active, statedOpacity", StringComparison.Ordinal);
		AssertThat(shown > 0 && resolve > shown).IsTrue();

		string wheel = File.ReadAllText(Path.Combine(root, "Godot", "src", "Titles", "Fable2", "game", "GameUi.ModWheel.cs"));
		int body = wheel.IndexOf("private void ShowModWheelWedges", StringComparison.Ordinal);
		AssertThat(body > 0).IsTrue();
		string method = wheel[body..wheel.IndexOf("\n\t}\n", body, StringComparison.Ordinal)];
		// Every wedge a core or mod entry holds, for whichever seat's wheel stands, not one sector.
		AssertThat(method).Contains("ModWheel.CoreAt(player, sector)");
		AssertThat(method).Contains("ModWheel.EntryAt(ModWheel.PageOf(player), sector, entries.Count, core)");
		AssertThat(method).Contains("ReleaseHudOwnerSlide(doc, wedge, wanted, active, stated)");
		AssertThat(method.Contains("sector == 6")).IsFalse();
	}
}
