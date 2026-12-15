namespace Refii.Camera;

/// <summary>
/// A SCRIPTED SHOT HOLDS THE COUCH SCREEN. A scene takes a hero's camera by the game's own
/// <c>Player.SetOverrideCameraMode(player, mode, scope)</c>, which each title's hooks state with its
/// arguments (<c>@Camera.Override(player, mode, scope)</c>). Scope 0 (ALWAYS) and 1 (NORMAL) write the
/// camera the player sees while LT is not held, scope 2 (LOOK_AT) only the held-LT one, and a larger
/// scope writes nothing. While player one's normal camera is a scripted shot — SIMPLE (a placed
/// position and focus), CUTSCENE or NO_UPDATE (a cinematic drives it) — the split view draws player
/// one's camera whole (<see cref="Refii.Core.Engine_TitleGame.OneScreen"/>), and splits again on the
/// call that gives the camera back. A look-at shot (scope 2), a conversation's camera and a mod's
/// camera hold (modes 0, 2 and 8) keep the split.
/// </summary>
public static class Engine_CutsceneShot
{
	/// <summary>ECameraMode, the same numbers in both titles: CAMERA_MODE_SIMPLE.</summary>
	public const int ModeSimple = 1;

	/// <summary>ECameraMode CAMERA_CUTSCENE.</summary>
	public const int ModeCutscene = 11;

	/// <summary>ECameraMode CAMERA_NO_UPDATE: the camera a cinematic's camera animation drives.</summary>
	public const int ModeNoUpdate = 15;

	/// <summary>EInteractiveCutsceneRuleScope: ALWAYS writes both cameras, NORMAL the unheld one, LOOK_AT the held one.</summary>
	public const int ScopeAlways = 0;
	public const int ScopeNormal = 1;
	public const int ScopeLookAt = 2;

	/// <summary>The unheld camera's mode the last stated call left for player 1 and 2 ([0] unused).</summary>
	private static readonly int[] Normal = new int[3];

	/// <summary>Whether a mode on the unheld camera is a scripted shot.</summary>
	public static bool IsShot(int mode) => mode is ModeSimple or ModeCutscene or ModeNoUpdate;

	/// <summary>
	/// One stated call. Returns true when it changed whether player one's camera is a shot (the edge the
	/// caller reports).
	/// </summary>
	public static bool Stated(int player, int mode, int scope)
	{
		if (player is not (1 or 2) || scope is not (ScopeAlways or ScopeNormal))
		{
			return false;
		}

		bool was = IsShot(Normal[1]);
		Normal[player] = mode;
		return IsShot(Normal[1]) != was;
	}

	/// <summary>The unheld camera's mode the last call left for player 1 or 2; 0 before any.</summary>
	public static int NormalMode(int player) => player is 1 or 2 ? Normal[player] : 0;

	/// <summary>
	/// Whether player one's camera is a scripted shot now. Out of a game what was stated is forgotten:
	/// a load restores the component's words without a call.
	/// </summary>
	public static bool Holds(bool inGame)
	{
		if (!inGame)
		{
			Forget();
		}

		return IsShot(Normal[1]);
	}

	/// <summary>Guest game tick on which the most recent cutscene camera snap/cut occurred, or 0.</summary>
	public static uint CutsceneCameraCutTick { get; private set; }

	/// <summary>Records a cinematic camera cut on <paramref name="tick"/> so cutscene actors snap in lockstep.</summary>
	public static void NoteCameraCut(uint tick) => CutsceneCameraCutTick = tick;

	/// <summary>Forgets every stated call.</summary>
	public static void Forget()
	{
		System.Array.Clear(Normal);
		CutsceneCameraCutTick = 0u;
	}

	/// <summary>Routes <c>@Camera.Override(player, mode, scope)</c> on the title's statement router.</summary>
	public static void Register(Refii.Ui.Engine_UiGuiNatives router) =>
		router.Register("@Camera.Override", call =>
		{
			int player = (int)call.Argument(0).Number;
			int mode = (int)call.Argument(1).Number;
			int scope = (int)call.Argument(2).Number;
			if (Stated(player, mode, scope))
			{
				Godot.GD.Print(IsShot(Normal[1])
					? $"[split-view] player one's camera is a scripted shot (mode {mode}, scope {scope}): one view"
					: $"[split-view] player one's camera is given back (mode {mode}, scope {scope}): the layout's views");
			}
		});
}
