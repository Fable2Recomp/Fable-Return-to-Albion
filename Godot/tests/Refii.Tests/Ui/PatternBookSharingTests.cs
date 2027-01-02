using GdUnit4;
using Godot;
using Refii.Ui;
using static GdUnit4.Assertions;

namespace Refii.Tests.Ui;

/// <summary>
/// The materials and glyph meshes of a pattern book, the hidden copy of a screen the menus take their art from:
/// elements that look alike share one, as each holds 64 KB buffers on Direct3D 12, and a write to one element's
/// look never reaches the book or another element. A drawn screen shares nothing.
/// </summary>
[TestSuite]
public sealed class PatternBookSharingTests
{
	private static readonly Color Red = new(1f, 0f, 0f);

	private static UiNode Quad(int ordinal, float opacity = 100f) => new()
	{
		Ordinal = ordinal,
		Name = $"quad{ordinal}",
		Type = BgfElementType.Node,
		Opacity = opacity,
		Quad = new UiQuad { UMax = 1f, VMax = 1f, Source = new FacUvRecord() },
	};

	private static UiNode Label(int ordinal, string display) => new()
	{
		Ordinal = ordinal,
		Name = $"label{ordinal}",
		Type = BgfElementType.Text,
		Text = new UiText { Display = display, Size = 18, Source = new FacTextRecord() },
	};

	private static Node3D Build(bool book)
	{
		UiNode[] nodes = { Quad(0), Quad(1), Quad(2, opacity: 50f), Label(3, "\0"), Label(4, "\0"), Label(5, "\0\0") };
		var screen = new Engine_UiScreen { Name = "screen", Nodes = nodes, Roots = nodes };
		var font = new UiFont(BitmapGlyphRectTests.Fable2Font(512, 256, lineHeight: 27,
			u0: 0f, v0: 0f, u1: 9f / 511, v1: 27f / 255, drawWidth: 10), new PlaceholderTexture2D());
		return new Engine_UiSceneBuilder { KeepInactiveForCatalogue = book, FontResolver = _ => (font, 1f) }.Build(screen);
	}

	private static MeshInstance3D Mesh(Node3D root, int ordinal) => root.GetNode<MeshInstance3D>($"quad{ordinal}");

	private static Mesh Glyphs(Node3D root, int ordinal) => root.GetNode<MeshInstance3D>($"label{ordinal}").Mesh;

	private static float TintOf(MeshInstance3D mesh) =>
		((ShaderMaterial)mesh.MaterialOverride).GetShaderParameter("tint_amount").AsSingle();

	[TestCase]
	[RequireGodotRuntime]
	public void ElementsOfABookThatLookAlikeShareOneMaterial()
	{
		Node3D book = AutoFree(Build(book: true))!;

		AssertThat(Mesh(book, 0).MaterialOverride).IsSame(Mesh(book, 1).MaterialOverride);
		AssertThat(Mesh(book, 2).MaterialOverride).IsNotSame(Mesh(book, 0).MaterialOverride);
	}

	[TestCase]
	[RequireGodotRuntime]
	public void LabelsOfABookThatReadAlikeShareOneMesh()
	{
		Node3D book = AutoFree(Build(book: true))!;

		AssertThat(Glyphs(book, 3)).IsNotNull();
		AssertThat(Glyphs(book, 3)).IsSame(Glyphs(book, 4));
		AssertThat(Glyphs(book, 5)).IsNotSame(Glyphs(book, 3));
	}

	[TestCase]
	[RequireGodotRuntime]
	public void AWriteToOneElementReachesNoOther()
	{
		Node3D book = AutoFree(Build(book: true))!;
		Node3D clone = AutoFree((Node3D)book.Duplicate())!;

		Engine_UiSceneBuilder.SetQuadTint(Mesh(clone, 0), Red, 1f);
		Engine_UiElementTint.Tint(Mesh(clone, 1), new Color(1f, 0f, 0f, 0.5f));
		Engine_UiSceneBuilder.RestateOpacity(Mesh(book, 1), 0.25f);

		AssertThat(TintOf(Mesh(clone, 0))).IsEqual(1f);
		AssertThat(TintOf(Mesh(clone, 1))).IsEqual(0.5f);
		AssertThat(TintOf(Mesh(book, 0))).IsEqual(0f);
		AssertThat(TintOf(Mesh(book, 1))).IsEqual(0f);
		AssertThat(Engine_UiSceneBuilder.QuadOpacity(Mesh(book, 0))).IsEqual(1f);
		AssertThat(Engine_UiSceneBuilder.QuadOpacity(Mesh(book, 1))).IsEqual(0.25f);
	}

	[TestCase]
	[RequireGodotRuntime]
	public void ADrawnScreenSharesNothing()
	{
		Node3D screen = AutoFree(Build(book: false))!;

		AssertThat(Mesh(screen, 0).MaterialOverride).IsNotSame(Mesh(screen, 1).MaterialOverride);
		AssertThat(Glyphs(screen, 3)).IsNotSame(Glyphs(screen, 4));
	}
}
