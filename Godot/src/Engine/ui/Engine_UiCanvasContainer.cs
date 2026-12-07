using System;
using Godot;
using Refii.Text;

namespace Refii.Ui;

/// <summary>
/// Shared 720-high SubViewport UI canvas base with camera sizing and automatic theme rebuild on
/// culture or string-book changes.
/// </summary>
public abstract partial class Engine_UiCanvasContainer : SubViewportContainer
{
	public const float CanvasHeight = Engine_UiSceneBuilder.CanvasHeight;
	public const float PixelsPerUnit = Engine_UiSceneBuilder.PixelsPerUnit;

	/// <summary>The canvas camera's depth: it looks down -Z, so a widget is drawn only between
	/// <see cref="CameraZ"/> - <see cref="CameraFar"/> and <see cref="CameraZ"/> - <see cref="CameraNear"/>.</summary>
	public const float CameraZ = 100f;
	public const float CameraNear = 0.1f;
	public const float CameraFar = 500f;

	/// <summary>Whether a widget at depth <paramref name="z"/> under <see cref="Root"/> is inside the canvas camera's clip range.</summary>
	public static bool InView(float z) => z < CameraZ - CameraNear && z > CameraZ - CameraFar;

	protected SubViewport CanvasViewport { get; private set; } = null!;
	protected Node3D Root { get; private set; } = null!;
	protected Camera3D CanvasCamera { get; private set; } = null!;

	public new Engine_UiTheme? Theme { get; private set; }

	public Func<string, Engine_UiTheme>? ThemeFactory { get; init; }
	public Func<Engine_BabelDatabase?>? StringsProvider { get; init; }
	public string CanvasLogTag { get; init; } = "ui-canvas";

	private Vector2 _fittedTo;
	private int _cameraReports;
	private string _culture = string.Empty;

	public override void _Ready()
	{
		SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
		MouseFilter = MouseFilterEnum.Ignore;
		Stretch = true;

		CanvasViewport = Engine_UiSceneBuilder.CreateCanvasViewport("Canvas", SubViewport.UpdateMode.Once);
		CanvasViewport.SizeChanged += () => CanvasViewport.RenderTargetUpdateMode = SubViewport.UpdateMode.Once;
		AddChild(CanvasViewport);

		Root = new Node3D { Name = "Root" };
		CanvasViewport.AddChild(Root);

		CanvasCamera = Engine_UiSceneBuilder.CreateCanvasCamera("CanvasCamera", near: CameraNear, far: CameraFar, z: CameraZ);
		Root.AddChild(CanvasCamera);
		Build();
	}

	protected abstract void Build();

	protected abstract void Frame(double delta);

	protected new virtual void ThemeChanged()
	{
	}

	protected float UnitsPerPixel
	{
		get
		{
			Vector2 size = GetViewportRect().Size;
			return size.Y > 0f ? CanvasHeight / PixelsPerUnit / size.Y : 1f;
		}
	}

	public override void _Process(double delta)
	{
		if (CanvasViewport.GetCamera3D() != CanvasCamera)
		{
			if (_cameraReports++ < 3)
			{
				GD.Print($"[{CanvasLogTag}] {Name}: the canvas camera was '{CanvasViewport.GetCamera3D()?.Name ?? "none"}' — made current");
			}

			CanvasCamera.MakeCurrent();
		}

		Vector2 window = GetViewportRect().Size;
		if (Size != window && window.X > 0f && window.Y > 0f)
		{
			Position = Vector2.Zero;
			Size = window;
		}

		Vector2 size = CanvasViewport.Size;
		if (size != _fittedTo && size.X > 0f && size.Y > 0f)
		{
			_fittedTo = size;
			Engine_UiSceneBuilder.FitCanvasCamera(CanvasCamera, size);
		}

		Engine_BabelDatabase? strings = StringsProvider?.Invoke();
		if (ThemeFactory is not null &&
			(Theme is null || _culture != Engine_GameCulture.Current || (strings is not null && !ReferenceEquals(Theme.Strings, strings))))
		{
			_culture = Engine_GameCulture.Current;
			Theme = ThemeFactory(_culture);
			ThemeChanged();
		}

		Frame(delta);
	}
}
