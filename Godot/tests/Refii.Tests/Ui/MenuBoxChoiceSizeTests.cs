namespace Refii.Tests.Ui;

using System;
using System.IO;
using System.Linq;
using GdUnit4;
using Godot;
using Refii.Bnk;
using Refii.Ui;
using static GdUnit4.Assertions;

/// <summary>
/// The Fable 2 menu box's option labels (`Choices.Multiplayer_Button{n}.Choice1.Frame.Choice1`, under
/// the `Choice1` group's 0.4 and the frame's 1.2) draw at the question's size: both are authored 18pt,
/// the box's populate (TU1 sub_823DC400) writes only their string and opacity, and the guest chain
/// above a text never reaches its glyphs (<see cref="Engine_UiTextPlacement"/>). Godot types are math
/// structs only; the shipped file is read when a package is present.
/// </summary>
[TestSuite]
public sealed class MenuBoxChoiceSizeTests
{
	private static string? Bank()
	{
		string data = Path.Combine("assets", "Fable2", "game", "data", "guiscripts.bnk");
		for (string? at = AppContext.BaseDirectory; at is not null; at = Path.GetDirectoryName(at))
		{
			if (File.Exists(Path.Combine(at, data)))
			{
				return Path.Combine(at, data);
			}

			string packages = Path.Combine(at, "out", "package");
			if (Directory.Exists(packages))
			{
				foreach (string package in Directory.EnumerateDirectories(packages))
				{
					if (File.Exists(Path.Combine(package, data)))
					{
						return Path.Combine(package, data);
					}
				}
			}
		}

		return null;
	}

	private static Engine_UiScreen? MenuBox()
	{
		string? bank = Bank();
		if (bank is null || !BnkArchive.TryOpen(bank, out BnkArchive? archive, out _))
		{
			return null;
		}

		using (archive)
		{
			BnkEntry? Entry(string file) => archive!.Entries.FirstOrDefault(entry =>
				string.Equals(Path.GetFileName(entry.RelativePath.Replace('\\', '/')), file, StringComparison.OrdinalIgnoreCase));

			// The .fac carries the texts' face and size.
			return Entry("menubox.bgf") is { } bgf && Entry("menubox.fac") is { } fac
				? Engine_UiScreen.Parse("menubox", archive!.ReadEntryBytes(bgf), archive.ReadEntryBytes(fac))
				: null;
		}
	}

	/// <summary>The guest basis above a node: its ancestors' scales, outermost first.</summary>
	private static Basis ChainAbove(UiNode node)
	{
		Basis chain = Basis.Identity;
		for (UiNode? up = node.Parent; up is not null; up = up.Parent)
		{
			chain = Basis.Identity.Scaled(new Vector3(up.ScaleX, up.ScaleY, up.ScaleZ)) * chain;
		}

		return chain;
	}

	/// <summary>The glyph scale a text ends up with: its chain times the basis its node is placed with.</summary>
	private static Vector3 Drawn(UiNode text)
	{
		Basis chain = ChainAbove(text);
		return (chain * Engine_UiTextPlacement.Placed(Transform3D.Identity, chain).Basis).Scale;
	}

	private static UiNode Named(Engine_UiScreen screen, string parent, string name) =>
		screen.Nodes.First(n => n.Type == BgfElementType.Text && n.Name == name && n.Parent?.Name == parent);

	[TestCase]
	public void TheOptionLabelsDrawAtTheQuestionsSize()
	{
		if (MenuBox() is not { } screen)
		{
			return;
		}

		UiNode title = Named(screen, "Group", "Title");
		UiNode[] labels = screen.Nodes
			.Where(n => n.Type == BgfElementType.Text && n.Name == "Choice1" && n.Parent?.Name == "Frame")
			.ToArray();
		AssertThat(labels.Length).IsEqual(Engine_UiMenuBox.MaxOptions);

		foreach (UiNode label in labels)
		{
			// Authored under (0.4, 0.48): the chain the 360 never applies to the glyphs.
			Vector3 chain = ChainAbove(label).Scale;
			AssertThat(chain.X).IsEqualApprox(0.4f, 1e-4f);
			AssertThat(chain.Y).IsEqualApprox(0.48f, 1e-4f);

			AssertThat(label.Text!.Size).IsEqual(18);
			AssertThat(label.Text.Size).IsEqual(title.Text!.Size);
			Vector3 drawn = Drawn(label);
			AssertThat(drawn.X).IsEqualApprox(1f, 1e-4f);
			AssertThat(drawn.Y).IsEqualApprox(1f, 1e-4f);
		}
	}

	[TestCase]
	public void TheQuestionKeepsItsSize()
	{
		if (MenuBox() is not { } screen)
		{
			return;
		}

		UiNode title = Named(screen, "Group", "Title");
		AssertThat(ChainAbove(title)).IsEqual(Basis.Identity);
		AssertThat(title.Text!.Size).IsEqual(18);
		AssertThat(Drawn(title)).IsEqual(Vector3.One);
	}
}
