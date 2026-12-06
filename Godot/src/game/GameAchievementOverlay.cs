using Godot;
using Refii.Achievements;
using Refii.Ui;

namespace Refii.Game;

/// <summary>
/// Shared achievement pump and 3D toast overlay mounted on a 720-high viewport canvas.
/// </summary>
public partial class GameAchievementOverlay : Engine_UiCanvasContainer
{
	private Engine_AchievementToast _toast = null!;
	private Node3D _mount = null!;

	protected override void Build()
	{
		_toast = new Engine_AchievementToast { Name = "AchievementToast", Theme = Theme };
		_mount = new Node3D { Name = "ToastMount", Position = new Vector3(0f, 0f, 9000f) };
		_mount.AddChild(_toast);
		Root.AddChild(_mount);
	}

	protected override void ThemeChanged() => _toast.Theme = Theme;

	protected override void Frame(double delta)
	{
		Engine_Achievements.Drive();
		int requests = Engine_Achievements.TakeUiRequests();
		if (requests > 0)
		{
			GD.Print($"[achievements] the guest asked for the achievements UI ({requests}x)");
		}

		Vector2 window = GetViewportRect().Size;
		if (window.Y > 0f)
		{
			float unitsPerPixel = UnitsPerPixel;
			_mount.Scale = new Vector3(unitsPerPixel, unitsPerPixel, 1f);
			_toast.Canvas = window;
		}

		Engine_UiSceneBuilder.SetViewportActive(CanvasViewport, _toast.Visible && !GameWorld.CoverHeld);
	}
}
