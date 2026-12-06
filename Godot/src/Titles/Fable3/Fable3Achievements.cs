namespace Refii.Titles.Fable3;

using Godot;
using Refii.Ui;

/// <summary>
/// Fable 3's achievements: the shared system driven from this title's UI, and the shared toast
/// standing on a canvas of its own. <see cref="Refii.Achievements.Engine_Achievements.Drive"/>
/// parses the title's XDBF (<see cref="Fable3UiSource.GetTitleXdbf"/>), ingests the guest's
/// `XUserWriteAchievements` writes (<see cref="Fable3UiSource.GetAchievementUnlocks"/>), persists
/// them to the per-title store and states the unlocked set back to the guest's enumerator — all
/// as Fable 2's GameUi does, so unlocks pop and persist the same way.
/// </summary>
/// <remarks>
/// THE TOAST WORKS IN DISPLAY PIXELS and the canvas in 720-high units: the mount under it scales
/// pixels to units every frame and the toast is handed the window as its canvas, exactly the
/// arrangement of Fable 2's BuildAchievementToast. The toast is alone on this canvas, so its depth
/// only has to lie inside the canvas camera's range (<see cref="Fable3Canvas.InView"/>): Fable 2's
/// Z 9000 sits in front of its UI camera at 10000, but behind this one at 100.
/// </remarks>
public partial class Fable3Achievements : Fable3Canvas
{
	/// <summary>The toast's depth on this canvas; the toast itself spans this and one unit nearer (its text).</summary>
	public const float ToastDepth = 0f;

	private Engine_AchievementToast _toast = null!;
	private readonly Engine_UiViewportIdle _idle = new();
	private Node3D _mount = null!;
	private double _netClock;

	/// <summary>Whether a network notice is on the toast now: Back then opens the Invitations (<see cref="Fable3Input"/>).</summary>
	public static bool NoticeUp { get; private set; }

	protected override void Build()
	{
		// An ask or invitation points at Fable 3's Invitations page: Back while the toast is up, or the Settings hub.
		Engine_UiNetworkSource.AnswerKey = "REFII_MP_TOAST_ANSWER_F3";
		// An invitation is told once, in Fable 3's box (Fable3PlayerPages), not also on the shared toast.
		Engine_UiNetworkSource.TitleTellsInvites = true;
		_toast = new Engine_AchievementToast { Name = "AchievementToast", Theme = Theme };
		_mount = new Node3D { Name = "ToastMount", Position = new Vector3(0f, 0f, ToastDepth) };
		_mount.AddChild(_toast);
		Root.AddChild(_mount);
	}

	protected override void ThemeChanged() => _toast.Theme = Theme;

	protected override void Frame(double delta)
	{
		Refii.Achievements.Engine_Achievements.Drive();
		int requests = Refii.Achievements.Engine_Achievements.TakeUiRequests();
		if (requests > 0)
		{
			// The guest's `XamShowAchievementsUI` opens the console's guide blade, which on this
			// platform opens nothing; logged so a request is seen, as Fable 2's is.
			GD.Print($"[achievements] the guest asked for the achievements UI ({requests}x)");
		}

		// THE NODE'S NEWS, the shared reader Fable 2 runs: asks to join this game, the answers to ours, new
		// invitations. On a half-second clock; each is toasted here.
		_netClock -= delta;
		if (_netClock <= 0d)
		{
			_netClock = 0.5d;
			Engine_UiNetworkSource.PollNode(Time.GetTicksMsec());
			foreach ((string headline, string detail) in Engine_UiNetworkSource.TakeToasts())
			{
				GD.Print($"[fable3-net] toast: {headline}");
				_toast.Notify(headline, detail);
			}
		}

		// Held while the loading screen, on its own layer over this canvas, covers it (Fable3LoadingScreen draws while its
		// stated fade is above 0): a toast that arrives just before a load is seen after it.
		_toast.Held = Refii.Host.HostBridge.GetLoadingScreen() is { Screen: not 0u } loading && loading.Fade > 0f;
		NoticeUp = _toast.ShowingNotice;
		Vector2 window = GetViewportRect().Size;
		if (window.Y > 0f)
		{
			float unitsPerPixel = UnitsPerPixel;
			_mount.Scale = new Vector3(unitsPerPixel, unitsPerPixel, 1f);
			_toast.Canvas = window;
		}

		// Idle the full-window 3D toast SubViewport whenever no achievement toast is visible — after
		// one frame without it: the toast's last visible frame still has some of its fade left.
		Engine_UiSceneBuilder.SetViewportActive(CanvasViewport, _idle.Renders(Refii.Game.GameWorld.CoverHeld, _toast.Visible));
	}
}
