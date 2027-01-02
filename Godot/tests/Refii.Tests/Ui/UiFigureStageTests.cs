namespace Refii.Tests.Ui;

using System.Collections.Generic;
using System.Linq;
using GdUnit4;
using static GdUnit4.Assertions;
using Godot;
using Refii.Models;
using Refii.Ui;

/// <summary>The view a previewed model is drawn in, and the start-up pass that builds its pipelines.</summary>
[TestSuite]
[RequireGodotRuntime]
public class UiFigureStageTests
{
	private static readonly Vector2I Screen = new(3840, 2160);

	private Node3D _root = null!;
	private Engine_UiFigureStage _stage = null!;

	[BeforeTest]
	public void Setup()
	{
		_root = new Node3D();
		((SceneTree)Engine.GetMainLoop()).Root.AddChild(_root);
		_stage = new Engine_UiFigureStage();
		_root.AddChild(_stage);
	}

	[AfterTest]
	public void Teardown() => _root.Free();

	/// <summary>An item card's model gets a view of its own size: a full 4K one held about 875 MB.</summary>
	[TestCase]
	public void AnItemIsDrawnInAViewOfItsOwnSize()
	{
		ShowItem();

		Vector2I size = View.Size;
		AssertThat(size.X * size.Y * 6L).IsLess((long)Screen.X * Screen.Y);
		AssertThat(size.X > 2 && size.Y > 2).IsTrue();
		AssertThat(View.RenderTargetUpdateMode).IsEqual(SubViewport.UpdateMode.Always);
	}

	/// <summary>A closed menu gives the view's memory back after a while, and the next item gets a view again.</summary>
	[TestCase]
	public void TheViewIsLetGoTenSecondsAfterTheLastItem()
	{
		ShowItem();
		Vector2I shown = View.Size;

		_stage._Process(60.0);
		AssertThat(View.Size).IsEqual(shown);

		_stage.HideAll();
		_stage._Process(9.5);
		AssertThat(View.Size).IsEqual(shown);
		_stage._Process(1.0);
		AssertThat(View.Size.X * View.Size.Y).IsLess(16);

		ShowItem();
		AssertThat(View.Size).IsEqual(shown);
	}

	/// <summary>Every kind of material an item can be dressed in is drawn at start-up, in a view like the stage's.</summary>
	[TestCase]
	public void EveryItemMaterialIsBuiltAtStartUp()
	{
		var mesh = new BoxMesh();
		SubViewport warmup = Engine_UiFigureStage.WarmupView(mesh);
		_root.AddChild(warmup);
		AssertThat(warmup.Msaa3D).IsEqual(View.Msaa3D);
		AssertThat(warmup.TransparentBg).IsEqual(View.TransparentBg);
		AssertThat(warmup.RenderTargetUpdateMode).IsEqual(SubViewport.UpdateMode.Always);

		List<MeshInstance3D> drawn = warmup.GetChildren().OfType<MeshInstance3D>().ToList();
		AssertThat(drawn.All(body => body.Mesh == mesh)).IsTrue();
		HashSet<string> built = drawn.Select(body => Kind((StandardMaterial3D)body.MaterialOverride)).ToHashSet();

		var dressed = new HashSet<string>();
		foreach (string cover in new[] { "solid", "cutout", "translucent" })
		{
			foreach (bool normal in new[] { false, true })
			{
				foreach (bool emission in new[] { false, true })
				{
					string kind = Kind(Dressed(cover, normal, emission));
					dressed.Add(kind);
					AssertThat(built).Contains(kind);
				}
			}
		}

		AssertThat(dressed.Count).IsEqual(12);
	}

	private SubViewport View => _stage.GetNode<SubViewport>("FigureView");

	private void ShowItem()
	{
		var item = new MeshInstance3D { Mesh = new BoxMesh { Size = new Vector3(120f, 80f, 40f) } };
		_root.AddChild(item);
		_stage.Frame(640f, 720f, Screen);
		_stage.Mirror(0, item, Transform3D.Identity);
	}

	/// <summary>The stage material of an item whose world material states these features.</summary>
	private static StandardMaterial3D Dressed(string cover, bool normal, bool emission)
	{
		var world = new ShaderMaterial { Shader = new Shader() };
		if (normal)
		{
			world.SetShaderParameter(Engine_ClassicMaterial.TextureParameter(world, 1), new PlaceholderTexture2D());
		}

		if (emission)
		{
			world.SetShaderParameter(Engine_ClassicMaterial.TextureParameter(world, 3), new PlaceholderTexture2D());
		}

		if (cover == "cutout")
		{
			world.SetShaderParameter("alpha_scissor_on", true);
		}
		else if (cover == "translucent")
		{
			world.NextPass = new ShaderMaterial();
		}

		var body = new MeshInstance3D { Mesh = new BoxMesh { Material = world } };
		try
		{
			Engine_UiStageMaterial.Dress(body, body.Mesh);
			return (StandardMaterial3D)body.GetSurfaceOverrideMaterial(0);
		}
		finally
		{
			body.Free();
		}
	}

	/// <summary>What of a stage material picks its shader.</summary>
	private static string Kind(StandardMaterial3D material) =>
		$"{material.Transparency} {material.DepthDrawMode} {material.CullMode} " +
		$"normal={material.NormalEnabled} emission={material.EmissionEnabled}";
}
