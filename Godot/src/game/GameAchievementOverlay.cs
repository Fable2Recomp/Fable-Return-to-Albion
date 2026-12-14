using Godot;
using Refii.Achievements;
using Refii.Ui;

namespace Refii.Game;

/// <summary>
/// Shared achievement pump and 3D toast overlay mounted on a 720-high viewport canvas.
/// </summary>
public partial class GameAchievementOverlay : Engine_UiCanvasContainer
{
	/// <summary>The toast's depth on this canvas; the toast itself spans this and one unit nearer (its text).</summary>
	public const float ToastDepth = 0f;

	private Engine_AchievementToast _toast = null!;
	private readonly Engine_UiViewportIdle _idle = new();
	private Node3D _mount = null!;
	private double _netClock;
	private double _driveClock;

	/// <summary>Enables the shared network-notice toast loop (host-owned join/invite notifications).</summary>
	public bool EnableNetworkToasts { get; set; }

	/// <summary>Whether a network notice is currently shown on the toast (for Back-to-Invitations routing).</summary>
	public static bool NoticeUp { get; private set; }

	protected override void Build()
	{
		_toast = new Engine_AchievementToast { Name = "AchievementToast", Theme = Theme };
		_mount = new Node3D { Name = "ToastMount", Position = new Vector3(0f, 0f, ToastDepth) };
		_mount.AddChild(_toast);
		Root.AddChild(_mount);
	}

	protected override void ThemeChanged() => _toast.Theme = Theme;

	protected override void Frame(double delta)
	{
		_driveClock -= delta;
		if (Refii.Core.Engine_GuestFrame.Changed || _driveClock <= 0d)
		{
			_driveClock = 0.25d;
			Engine_Achievements.Drive();
			int requests = Engine_Achievements.TakeUiRequests();
			if (requests > 0)
			{
				GD.Print($"[achievements] the guest asked for the achievements UI ({requests}x)");
			}
		}

		if (EnableNetworkToasts)
		{
			_netClock -= delta;
			if (_netClock <= 0d)
			{
				_netClock = 0.5d;
				Engine_UiNetworkSource.PollNode(Time.GetTicksMsec());
				foreach ((string headline, string detail) in Engine_UiNetworkSource.TakeToasts())
				{
					GD.Print($"[achievements-net] toast: {headline}");
					_toast.Notify(headline, detail);
				}
			}

			NoticeUp = _toast.ShowingNotice;
		}
		else
		{
			NoticeUp = false;
		}

		// Held while a loading screen covers this canvas: Engine_UiLoadingScreen.Up is already maintained
		// by Fable3LoadingScreen / GameLoadingScreen without adding a redundant per-frame bridge poll.
		_toast.Held = Engine_UiLoadingScreen.Up;

		Vector2 window = GetViewportRect().Size;
		if (window.Y > 0f)
		{
			float unitsPerPixel = UnitsPerPixel;
			_mount.Scale = new Vector3(unitsPerPixel, unitsPerPixel, 1f);
			_toast.Canvas = window;
		}

		Engine_UiSceneBuilder.SetViewportActive(
			CanvasViewport,
			_idle.Renders(
				GameWorld.CoverHeld || Refii.Core.Engine_RdHealth.IsDeviceLost,
				_toast.Visible,
				CanvasViewport.Size));
	}
}
