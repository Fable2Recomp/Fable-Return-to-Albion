using Godot;
using Refii.Core;
using Refii.Host;

namespace Refii.Game;

/// <summary>
/// The world, rendered by GODOT through the guest's camera.
///
/// This is the plan's phase 1 in its smallest form: the guest simulates and tells us where
/// it is looking; Godot draws. Proving the camera first is deliberate — it is nearly free,
/// it needs no entity sync, and nothing else in the world feed is visible until something
/// is looking at it.
/// </summary>
public partial class GameWorld : Node3D
{

	/// <summary>Furthest the camera may sit from the origin before its depths can overflow.</summary>
	private const float MaxCameraReach = 1_000_000f;

	/// <summary>Camera snapshots refused as not finite. Run total; a torn read is expected at some rate.</summary>
	public static int NonFiniteCameras;

	/// <summary>Frames the camera was blended between consecutive stated cameras.</summary>
	public static long BlendedCameras;

	/// <summary>Frames it stood on the live camera — a stated snap, or no pair to blend.</summary>
	public static long LiveOnlyCameras;

	/// <summary>The mouse's turn drawn ahead of the guest's camera last frame (posted, not yet taken), degrees rightward.</summary>
	public static double MouseLookOutstanding { get; private set; }

	/// <summary>The pitch drawn ahead last frame (the ranged aim only), degrees upward, after the elevation bound.</summary>
	public static double MouseLookOutstandingPitch { get; private set; }

	/// <summary>How the guest's camera turns for the mouse (an Engine_MouseLook mode), and its pivot as stated.</summary>
	public static int MouseLookMode { get; private set; }

	public static Vector3 MouseLookPivot { get; private set; }

	/// <summary>Everything the guest's camera has turned and pitched for the mouse, degrees. Run totals.</summary>
	public static double MouseLookAbsorbed { get; private set; }

	public static double MouseLookAbsorbedPitch { get; private set; }

	/// <summary>
	/// The ranged aim whose reticule turns with the view (the aim mode), and this frame's turn drawn
	/// ahead of the guest's camera: its pivot (Godot space) and rotation. The reticule's anchor is
	/// turned by it (<see cref="TurnAimAhead"/>), as the guest's next update will turn the aim.
	/// </summary>
	public static uint MouseLookAim { get; private set; }

	/// <summary>True while the host owns ranged aiming orientation at display rate.</summary>
	public static bool HostAimActive { get; private set; }

	/// <summary>Guest ranged aim object currently driven by host aim, or 0 when inactive.</summary>
	public static uint HostAimObject { get; private set; }

	/// <summary>Current vertical FOV during ranged aiming (0 outside aim mode), used for ADS zoom scaling.</summary>
	public static float ActiveAimFov { get; private set; }

	/// <summary>Latest whole read of the guest's mouse-look account.</summary>
	public static HostBridge.MouseLookState? LastMouseLook { get; private set; }

	/// <summary>True when host aim owns <paramref name="aimObject"/> this frame.</summary>
	public static bool IsHostAiming(uint aimObject) =>
		HostAimActive && aimObject != 0u && aimObject == HostAimObject;

	/// <summary>The sequence of the mouse account the camera was last drawn from (a whole read).</summary>
	public static uint MouseLookSequence { get; private set; }

	private static Vector3 _aheadPivot;

	private static Basis _aheadTurn = Basis.Identity;

	/// <summary>A guest-space point of <see cref="MouseLookAim"/> turned by the turn drawn ahead this frame.</summary>
	public static Vector3 TurnAimAhead(Vector3 guest)
	{
		if (MouseLookAim == 0u || _aheadTurn.IsEqualApprox(Basis.Identity))
		{
			return guest;
		}

		Vector3 godot = Engine_GuestCoords.GuestToGodot(guest);
		Vector3 turned = _aheadPivot + (_aheadTurn * (godot - _aheadPivot));
		return Engine_GuestCoords.GodotToGuest(turned);
	}

	/// <summary>Target switches the mouse handed to a target lock, as last read. Run total.</summary>
	public static uint MouseLookFlicks { get; private set; }

	/// <summary>Frames whose read of the guest's mouse account straddled a camera update. Run total.</summary>
	public static long MouseLookTornReads;

	private readonly Refii.Core.Engine_MouseLook _mouseLook = new();

	private readonly Engine_HostAimCamera _hostAimCamera = new();

	private Viewport? _cachedRootViewport;

	private bool _cameraDirty = true;

	private Transform3D _lastCameraTransform;

	private float _lastCameraFov;

	private Camera3D.KeepAspectEnum _lastKeepAspect = (Camera3D.KeepAspectEnum)(-1);

	/// <summary>The camera timeline's own drawn transform last frame, before the mouse's outstanding turn.</summary>
	private Transform3D _lineDrawn = Transform3D.Identity;

	/// <summary>True when a 3D world region is mounted and active for rendering.</summary>
	public static bool HasActiveWorld { get; private set; }

	/// <summary>True once world streaming and queued worker GPU uploads have finished and settle/warmup frames may render.</summary>
	public static bool ReadyForWarmupAndSettle { get; private set; }

	private static int _activeWorldFrames;

	private static int _settleFrames;

	/// <summary>Frames elapsed since the active 3D world region mounted, read safely from the render thread.</summary>
	public static int ActiveWorldFrames => System.Threading.Volatile.Read(ref _activeWorldFrames);

	/// <summary>Frames elapsed since <see cref="ReadyForWarmupAndSettle"/> became true, read safely from the render thread.</summary>
	public static int SettleFrames => System.Threading.Volatile.Read(ref _settleFrames);

	/// <summary>True when the root 3D viewport should render the 3D world (including behind the loading cover so scene PSOs warm incrementally during streaming).</summary>
	public static bool ShouldEnableSceneRendering(bool hasActiveWorld, bool coverHeld, bool readyForWarmupAndSettle) =>
		hasActiveWorld;

	/// <summary>
	/// Whether the window's own 3D pass draws: the scene renders, and the screen is not split. While
	/// <see cref="GameSplitView.Active"/> the halves are the two players' SubViewports and the window draws no 3D
	/// (GameSplitView.Draw). Asked every frame here, so this frame's write keeps the split's: a write of the scene's
	/// answer alone turned the window's pass back on the frame after every split, and it ran under the halves with
	/// its own compositor, whose view-0 effects (Engine_ScreenSpaceAoEffect, Engine_PostFxEffect,
	/// Engine_FxDepthCaptureEffect) then took the view-0 globals from player one's half each frame: player one's
	/// half sampled the window camera's ambient occlusion, exposure and depth, laid over its own picture at the
	/// window's projection. Pure.
	/// </summary>
	public static bool WindowDraws3D(bool sceneRendering, bool splitDrawn) => sceneRendering && !splitDrawn;

	/// <summary>True when root 3D quality upscaling/AA (FSR2, FXAA, MSAA) should be active for the world.</summary>
	public static bool ShouldEnableWorldQualityAndEffects(bool hasActiveWorld, bool coverHeld, bool readyForWarmupAndSettle) =>
		hasActiveWorld && (!coverHeld || readyForWarmupAndSettle);

	/// <summary>
	/// Decides whether the guest's entities for a newly built destination are activated and safe to mount against.
	/// On ABI &gt;= 50 (<paramref name="worldActiveSupported"/>), <paramref name="worldActive"/> (<c>World+0xA8</c>) is
	/// authoritative because <paramref name="worldReady"/> (<c>game+0x105</c>) remains stale-true throughout State 2
	/// and State 3's blocking load before clearing at the end of State 3.
	/// </summary>
	public static bool AreGuestEntitiesReadyForMount(
		bool worldActive,
		bool worldReady,
		bool worldActiveSupported,
		bool hasFullLoadInFlight,
		int inFlightState,
		int waitFrames,
		int waitLimit)
	{
		if (waitFrames >= waitLimit)
		{
			return true;
		}

		if (hasFullLoadInFlight && inFlightState < 5)
		{
			return false;
		}

		if (worldActiveSupported)
		{
			return worldActive || (hasFullLoadInFlight && inFlightState >= 5);
		}

		return worldActive || worldReady || (hasFullLoadInFlight && inFlightState >= 5);
	}

	/// <summary>
	/// Whether the load freeze may stop the guest's clock. Never while a full level change is below state 5:
	/// the mount gate (<see cref="AreGuestEntitiesReadyForMount"/>) waits for that state, and a frozen guest
	/// cannot reach it. Fable 3's <paramref name="worldActive"/> is up from its blocking load (LevelManager
	/// loaded, command state 4), two states before its entities are placed.
	/// </summary>
	public static bool MayFreezeGuestForLoad(bool worldActive, bool hasFullLoadInFlight, int inFlightState) =>
		worldActive && !(hasFullLoadInFlight && inFlightState < 5);

	/// <summary>
	/// Resolves the normalized scenario name from live guest state.
	/// Only falls back to <paramref name="startScenario"/> on initial boot (<paramref name="allowStartFallback"/>)
	/// so subsequent levels lacking an override default cleanly to <paramref name="defaultScenario"/>.
	/// </summary>
	public static string ResolveEffectiveScenario(
		string? activeScenario,
		string? startScenario,
		bool allowStartFallback,
		string defaultScenario = Refii.Assets.Engine_GameAssets.DefaultScenario)
	{
		if (!string.IsNullOrWhiteSpace(activeScenario))
		{
			return activeScenario.Trim().ToLowerInvariant();
		}

		if (allowStartFallback && !string.IsNullOrWhiteSpace(startScenario))
		{
			return startScenario.Trim().ToLowerInvariant();
		}

		return defaultScenario;
	}

	/// <summary>Returns true when both the FNV-1 world/level key and scenario match.</summary>
	public static bool IsSameRegionIdentity(
		uint keyA, string scenarioA, uint keyB, string scenarioB) =>
		keyA == keyB &&
		string.Equals(scenarioA, scenarioB, System.StringComparison.OrdinalIgnoreCase);

	/// <summary>Returns true when either the world/level or scenario changed from the standing region.</summary>
	public static bool ShouldTearDownStandingRegion(
		string standingLevel, string standingScenario,
		string destinationLevel, string destinationScenario) =>
		!string.Equals(standingLevel, destinationLevel, System.StringComparison.OrdinalIgnoreCase) ||
		!string.Equals(standingScenario, destinationScenario, System.StringComparison.OrdinalIgnoreCase);

	/// <summary>
	/// Bitmask for <c>dx12_skip_3d</c> / <c>REFII_DX12_SKIP_3D</c> isolation bisection
	/// (comma-separated: <c>terrain</c>, <c>props</c>, <c>entities</c>, <c>hero</c>, <c>fx</c>, <c>environment</c>,
	/// <c>water</c>, <c>reflections</c>, <c>ssao</c>, <c>sunshadows</c>, <c>lights</c>,
	/// <c>depthprepass</c>, <c>hud3d</c>, <c>skydome</c>, <c>clouds</c>, <c>all</c>).
	/// </summary>
	[System.Flags]
	public enum Dx12Skip3dMask
	{
		None = 0,
		Terrain = 1 << 0,
		Props = 1 << 1,
		Entities = 1 << 2,
		Fx = 1 << 3,
		Environment = 1 << 4,
		Water = 1 << 5,
		Reflections = 1 << 6,
		Ssao = 1 << 7,
		SunShadows = 1 << 8,
		Lights = 1 << 9,
		DepthPrepass = 1 << 10,
		Hud3d = 1 << 11,
		SkyDome = 1 << 12,
		Clouds = 1 << 13,
		Hero = 1 << 14,
		All = Terrain | Props | Entities | Fx | Environment | Water | Reflections |
		      Ssao | SunShadows | Lights | DepthPrepass | Hud3d | SkyDome | Clouds | Hero,
	}

	private static Dx12Skip3dMask _appliedSkip3dMask;

	/// <summary>Active <c>dx12_skip_3d</c> mask applied on the most recent mount.</summary>
	public static Dx12Skip3dMask ActiveDx12Skip3dMask => _appliedSkip3dMask;

	/// <summary>Parses a comma/whitespace-separated <c>dx12_skip_3d</c> subsystem specification.</summary>
	public static Dx12Skip3dMask ParseDx12Skip3d(string? raw)
	{
		if (string.IsNullOrWhiteSpace(raw))
		{
			return Dx12Skip3dMask.None;
		}

		Dx12Skip3dMask mask = Dx12Skip3dMask.None;
		string[] tokens = raw.Split(new[] { ',', ';', '|', ' ', '\t' }, System.StringSplitOptions.RemoveEmptyEntries);
		foreach (string token in tokens)
		{
			switch (token.Trim().ToLowerInvariant())
			{
				case "terrain":
					mask |= Dx12Skip3dMask.Terrain;
					break;
				case "props":
					mask |= Dx12Skip3dMask.Props;
					break;
				case "entities":
					mask |= Dx12Skip3dMask.Entities;
					break;
				case "hero":
					mask |= Dx12Skip3dMask.Hero;
					break;
				case "fx":
					mask |= Dx12Skip3dMask.Fx;
					break;
				case "environment":
				case "env":
				case "sky":
					mask |= Dx12Skip3dMask.Environment;
					break;
				case "skydome":
					mask |= Dx12Skip3dMask.SkyDome;
					break;
				case "clouds":
					mask |= Dx12Skip3dMask.Clouds;
					break;
				case "water":
					mask |= Dx12Skip3dMask.Water;
					break;
				case "reflections":
				case "reflection":
					mask |= Dx12Skip3dMask.Reflections;
					break;
				case "ssao":
					mask |= Dx12Skip3dMask.Ssao;
					break;
				case "sunshadows":
				case "sun_shadows":
				case "sunshadow":
					mask |= Dx12Skip3dMask.SunShadows;
					break;
				case "lights":
				case "placedlights":
				case "placed_lights":
					mask |= Dx12Skip3dMask.Lights;
					break;
				case "depthprepass":
				case "depth_prepass":
				case "prepass":
					mask |= Dx12Skip3dMask.DepthPrepass;
					break;
				case "hud3d":
				case "hud":
					mask |= Dx12Skip3dMask.Hud3d;
					break;
				case "all":
					mask |= Dx12Skip3dMask.All;
					break;
			}
		}

		return mask;
	}

	private static Dx12Skip3dMask ResolveDx12Skip3d()
	{
		string? env = System.Environment.GetEnvironmentVariable("REFII_DX12_SKIP_3D");
		if (!string.IsNullOrWhiteSpace(env))
		{
			return ParseDx12Skip3d(env);
		}

		System.Collections.Generic.IReadOnlyDictionary<string, string> cfg = Refii.Core.Engine_RefiiConfig.Read(out _);
		string configured = Refii.Core.Engine_RefiiConfig.String(cfg, "dx12_skip_3d", string.Empty);
		return ParseDx12Skip3d(configured);
	}

	private void ApplyDx12Skip3d(Node3D region, Dx12Skip3dMask mask)
	{
		Dx12Skip3dMask previous = _appliedSkip3dMask;
		_appliedSkip3dMask = mask;

		if ((mask & Dx12Skip3dMask.Ssao) != 0)
		{
			Refii.Lighting.Engine_LevelLighting.SsaoOverride = false;
		}
		else if ((previous & Dx12Skip3dMask.Ssao) != 0)
		{
			Refii.Lighting.Engine_LevelLighting.SsaoOverride = null;
		}

		if ((mask & Dx12Skip3dMask.SunShadows) != 0)
		{
			Refii.Lighting.Engine_LevelLighting.SunShadowOverride = false;
		}
		else if ((previous & Dx12Skip3dMask.SunShadows) != 0)
		{
			Refii.Lighting.Engine_LevelLighting.SunShadowOverride = null;
		}

		if ((mask & Dx12Skip3dMask.Lights) != 0)
		{
			Refii.Lighting.Engine_LightShadowBudget.LightsEnabled = false;
		}
		else if ((previous & Dx12Skip3dMask.Lights) != 0)
		{
			Refii.Lighting.Engine_LightShadowBudget.LightsEnabled = true;
		}

		if ((mask & Dx12Skip3dMask.DepthPrepass) != 0)
		{
			Refii.Lighting.Engine_DepthPrepassMarker.Enabled = false;
		}
		else if ((previous & Dx12Skip3dMask.DepthPrepass) != 0)
		{
			Refii.Lighting.Engine_DepthPrepassMarker.Enabled = true;
		}

		if ((mask & Dx12Skip3dMask.Hud3d) != 0)
		{
			Refii.Ui.Engine_HudView.Enabled = false;
			Refii.Ui.Engine_HudWorldSprites.Suppressed = true;
		}
		else if ((previous & Dx12Skip3dMask.Hud3d) != 0)
		{
			Refii.Ui.Engine_HudView.Enabled = true;
			Refii.Ui.Engine_HudWorldSprites.Suppressed = false;
		}

		if ((mask & Dx12Skip3dMask.Reflections) != 0 && _reflections is not null)
		{
			_reflections.DisableAll();
		}

		GameEntities.SkipHeroRendering = (mask & Dx12Skip3dMask.Hero) != 0;
		if ((mask & Dx12Skip3dMask.Fx) != 0)
		{
			Refii.Fx.Engine_FxDisplacement.Current?.SetEnabled(false);
		}
		else if ((previous & Dx12Skip3dMask.Fx) != 0)
		{
			Refii.Fx.Engine_FxDisplacement.Current?.SetEnabled(true);
		}
		if (_entities is not null)
		{
			_entities.Visible = (mask & Dx12Skip3dMask.Entities) == 0;
		}
		if (_fx is not null)
		{
			_fx.Visible = (mask & Dx12Skip3dMask.Fx) == 0;
		}

		if (mask == Dx12Skip3dMask.None)
		{
			return;
		}

		ApplySkipToSubtree(region, mask);
		GD.Print($"[game-world] dx12_skip_3d active: {mask}");
	}

	private static void ApplySkipToSubtree(Node root, Dx12Skip3dMask mask)
	{
		foreach (Node child in root.GetChildren())
		{
			string name = child.Name.ToString();
			bool skipSky = (mask & (Dx12Skip3dMask.Environment | Dx12Skip3dMask.SkyDome)) != 0;
			bool skipClouds = (mask & (Dx12Skip3dMask.Environment | Dx12Skip3dMask.Clouds)) != 0;
			bool hide =
				((mask & Dx12Skip3dMask.Terrain) != 0 &&
					(name == Refii.Level.Engine_LevelScene.TerrainNodeName ||
					 name.StartsWith(Refii.Level.Engine_LevelScene.TerrainNodeName + "_", System.StringComparison.Ordinal) ||
					 name.StartsWith(Refii.Level.Engine_LevelScene.AdjacentNodeName, System.StringComparison.Ordinal))) ||
				((mask & Dx12Skip3dMask.Props) != 0 && name == Refii.Level.Engine_LevelProps.NodeName) ||
				((mask & Dx12Skip3dMask.Entities) != 0 && name == Refii.Entities.Engine_LevelEntities.NodeName) ||
				((mask & Dx12Skip3dMask.Water) != 0 && name == Refii.Level.Engine_LevelScene.WaterNodeName) ||
				((mask & Dx12Skip3dMask.Fx) != 0 && name == "Mist") ||
				((mask & Dx12Skip3dMask.SunShadows) != 0 && child is DirectionalLight3D) ||
				((mask & Dx12Skip3dMask.Lights) != 0 && child is OmniLight3D or SpotLight3D) ||
				(skipSky &&
					(name == Refii.Level.Engine_SkyEnvironment.NodeName ||
					 name == Refii.Level.Engine_CelestialElements.NodeName)) ||
				(skipClouds && name == "Clouds") ||
				((mask & Dx12Skip3dMask.Environment) != 0 &&
					(child is WorldEnvironment ||
					 child is DirectionalLight3D ||
					 name == Refii.Level.Engine_DynamicPrecipitation.NodeName ||
					 name == Refii.Level.Engine_DynamicCloudShadows.NodeName ||
					 name == "Weather"));

			if (hide && child is DirectionalLight3D dirLight && (mask & Dx12Skip3dMask.Environment) == 0)
			{
				dirLight.ShadowEnabled = false;
			}
			else if (hide && child is Node3D n3d)
			{
				n3d.Visible = false;
			}
			else if (hide && child is WorldEnvironment envNode)
			{
				envNode.Environment = null;
			}

			if (child.GetChildCount() > 0 &&
			    (mask & (Dx12Skip3dMask.Lights | Dx12Skip3dMask.SunShadows | Dx12Skip3dMask.SkyDome | Dx12Skip3dMask.Clouds)) != 0)
			{
				ApplySkipToSubtree(child, mask);
			}
		}
	}

	/// <summary>True when render-thread compositor effects (DepthCapture / PostFX) should execute this frame.</summary>
	public static bool ShouldRunRenderEffects(
		bool hasActiveWorld, bool coverHeld, bool readyForWarmupAndSettle, int settleFrames, int requiredSettleFrames) =>
		hasActiveWorld && (!coverHeld || (readyForWarmupAndSettle && settleFrames >= requiredSettleFrames));

	private Camera3D _camera = null!;

	private GameSplitView _split = null!;

	private System.Func<string>? _preDrawDetailProvider;

	private bool _reported;

	private void OnDeviceLost()
	{
		if (_reflections is not null && GodotObject.IsInstanceValid(_reflections))
		{
			_reflections.DisableAll();
		}
	}

	public override void _Process(double delta)
	{
		using (Refii.Core.Engine_FramePhases.Measure("world_process"))
		{
			world_processBody(delta);
		}
	}

	/// <summary>
	/// True while the world build holds the guest's level change. The loading screen reads it:
	/// the guest can take its own screen down (resource preload, state 4) while the change is
	/// still parked behind the hold.
	/// </summary>
	public static bool WorldBuildHeld { get; private set; }

	/// <summary>The loading cover stays up: the build holds, or classic settles the stated lights' shapes.</summary>
	public static bool CoverHeld => WorldBuildHeld || Refii.Models.Engine_ClassicLoad.Settling;

	/// <summary>
	/// True while Godot's world build or prop/entity streaming holds the loading cover and the guest
	/// has already activated the level's entities and settled their initial bone poses, halting
	/// guest simulation steps so NPCs, income notices and HUD transitions do not run behind the cover.
	/// </summary>
	/// <remarks>Volatile: a phone's guest thread reads it (<see cref="GameSession.AsyncGuestThread"/>), the main thread sets it.</remarks>
	public static bool FreezeGuestForLoad
	{
		get => _freezeGuestForLoad;
		private set => _freezeGuestForLoad = value;
	}

	private static volatile bool _freezeGuestForLoad;

	/// <summary>
	/// Whether the guest runs beside this thread (a phone) and can ask about a load before this thread
	/// has seen it, so that it is told of each look (<see cref="HostBridge.NoteWorldLook"/>). Where the
	/// guest is stepped on this thread, waiting for a look would wait for ever.
	/// </summary>
	private static bool GuestHasItsOwnThread => GameSession.Current is { AsyncGuestThread: true };

	private static int _activeHoldGuestSteps;

	/// <summary>When the current hold began, for the load's wall time on the release line.</summary>
	private static long _heldSince;

	/// <summary>Frames the pause root stands before the owed compaction runs under it.</summary>
	private const int CompactionPauseFrames = 3;

	/// <summary>When the owed compaction runs at the latest, as a Stopwatch timestamp; 0 for none owed.</summary>
	private static long _compactionDue;

	private static int _compactionPauseFrames;

	private const int LohCheckIntervalFrames = 300;

	private const long LohGrowthThresholdBytes = 1024L * 1024L * 1024L;

	private static long _lohBaselineBytes = -1L;

	private static int _lohCheckFrameCounter;

	private static bool _lohWatermarkLogged;

	/// <summary>The last two cameras the guest stated; the playhead is shared.</summary>
	/// <summary>The camera's stated history, on the bodies' clock and rule.</summary>
	private readonly Refii.Core.Engine_TickTimeline _cameraLine = new();

	private int _cameraTraceRemaining;

	/// <summary>How the frame's camera was produced; `how` in the trace rows.</summary>
	public const int CameraCarried = 0;

	public const int CameraObserved = 1;

	public const int CameraReset = 2;

	/// <summary>Frames drawn from the timeline alone because the guest's step was not complete at frame start.</summary>
	public static long CarriedCameras;

	private readonly System.Collections.Generic.List<Vector3> _cameraTracePositions = new();

	private const double HeldStreamMsPerFrame = 14.0;

	/// <summary>True between mounting a region and its props finishing streaming.</summary>
	private bool _holdingForProps;

	private int _propHoldFrames;

	/// <summary>Frames in a row with the world in place; the release waits for ReleaseSettleFrames of them.</summary>
	private int _readyFrames;

	/// <summary>Frames drawn with everything in place before the guest is released.</summary>
	private const int ReleaseSettleFrames = 10;

	private int _entityWaitFrames;

	/// <summary>Every ~5s at 60fps, so a stall keeps saying what it is waiting for.</summary>
	private const int EntityWaitReportFrames = 300;

	/// <summary>
	/// About 30s. The guest's own load is blocking and finishes long before this; anything
	/// longer means we are misreading it, and a late mount beats a world nobody can enter.
	/// </summary>
	private const int EntityWaitFrameLimit = 1800;

	/// <summary>Roughly every 5s at 60fps, so a stall says what it is waiting for.</summary>
	private const int PropHoldReportFrames = 300;

	/// <summary>
	/// About a minute. Long enough for a big region to page in honestly, short enough that a
	/// hold which will never release does not read as a hang with no explanation.
	/// </summary>
	private const int PropHoldFrameLimit = 3600;

	/// <summary>
	/// The region build, running off the main thread. Null until one has been started.
	/// </summary>
	private System.Threading.Tasks.Task? _build;

	/// <summary>
	/// What the worker produced. Written by the worker BEFORE the task completes and read by
	/// the main thread only AFTER <see cref="System.Threading.Tasks.Task.IsCompleted"/>, which
	/// is the ordering that makes these safe without a lock of their own — completing a task
	/// publishes everything the task wrote.
	/// </summary>
	private Node3D? _builtRegion;

	private string _buildError = string.Empty;

	/// <summary>"World/Level" the in-flight build was started for, so its completion cannot be
	/// reported against a level the guest moved to in the meantime.</summary>
	private string _buildingLevel = string.Empty;

	/// <summary>Normalized scenario the in-flight build was started for.</summary>
	private string _buildingScenario = string.Empty;

	private System.Diagnostics.Stopwatch? _buildClock;

	private int _entityTicks;

	private int _entityReports;

	private bool _loaded;

	/// <summary>
	/// "World/Level" of the region currently standing, empty when none is. Compared against
	/// what the guest names so a level change is noticed rather than assumed never to happen.
	/// </summary>
	private string _standing = string.Empty;

	/// <summary>Normalized scenario of the region currently standing.</summary>
	private string _standingScenario = string.Empty;

	/// <summary>
	/// The guest's own key for the standing region — Level+0xB4, its FNV-1 of lowercase
	/// "world/level". This is what the level-change edge compares; <see cref="_standing"/> is
	/// carried alongside it only so the log can name what moved.
	/// </summary>
	private uint _standingKey;

	/// <summary>
	/// The key of the region most recently torn down, held until the guest names a different
	/// one. Zero when nothing is pending. This is what stops a transition from rebuilding the
	/// level it just left, and unlike the level-change command it is always available.
	/// </summary>
	private uint _torndownKey;

	/// <summary>Normalized scenario recorded at teardown alongside <see cref="_torndownKey"/>.</summary>
	private string _torndownScenario = string.Empty;

	/// <summary>True once at least one region has mounted in the current session.</summary>
	private bool _hasMountedAnyRegion;

	/// <summary>Latched when <c>WorldIsReady</c> drops while loaded, enabling a one-time scenario check on non-command loads.</summary>
	private bool _sawNotReadyWhileLoaded;

	/// <summary>The standing region and its entity feed, held so they can be taken down.</summary>
	private Node3D? _region;

	private Refii.Level.Engine_WaterReflection? _reflections;

	private GameEntities? _entities;

	/// <summary>The live entity feed, for a sibling that needs one entity's node (the co-op mannequin).</summary>
	public GameEntities? Entities => _entities;

	private GameFx? _fx;

	/// <summary>The destination has been reported. Separate from <see cref="_loaded"/>, which
	/// only becomes true once the region is actually standing.</summary>
	private bool _announced;

	/// <summary>Frames to wait before retrying a failed build. Zero means retry at once.</summary>
	private int _retryDelay;

	/// <summary>Said once per transition, so "we are ahead of the guest" is visible without
	/// writing it every frame — which is the mistake that made the last log unreadable.</summary>
	private bool _waitingForGuest;

	/// <summary>Roughly two seconds at 60 fps — often enough to catch a late bank mount, rare
	/// enough that an unresolvable level does not flood the log or the thread pool.</summary>
	private const int RetryFrames = 120;

	/// <summary>The destination whose failure has already been reported, so the same one is not
	/// said twice while a different one still is.</summary>
	private string _reportedFailure = string.Empty;
	private string _latchedFailedTarget = string.Empty;

	private bool _scenarioReported;

	/// <summary>
	/// Fable world space to Godot world space.
	///
	/// THE NET MAP THE WORLD IS BUILT WITH, which takes TWO steps to read off and is wrong
	/// if you stop after the first.
	///
	/// Step one is per placement: <see cref="Refii.Level.Engine_LevelProps.BuildTransform"/>
	/// puts a prop at <c>(X, Z, Y)</c>, which on its own is a MIRROR — determinant -1. Step two is the level root:
	/// <c>Engine_LevelScene.TryBuild</c> gives it <c>Scale = (-1, 1, 1)</c>, a second mirror.
	/// The two compose to <c>(x, y, z) -> (-x, z, y)</c>, determinant +1 — a proper
	/// rotation. THE WORLD IS NOT MIRRORED; it just gets there in two moves.
	///
	/// This camera is a SIBLING of the mounted region, not a child of it, so it does not
	/// inherit that root scale and has to carry the whole net map itself. That is the trap:
	/// matching only the per-placement half puts the camera in the region's INTERNAL space,
	/// which is the level reflected through X, and it is off by a mirror even though the
	/// props and the camera now "agree".
	///
	/// The guest side is settled and verified from the binary: Fable's world is right-handed
	/// with X right, Y FORWARD, Z UP — sub_821B0068 builds [cross(fwd,up), fwd, up] as a
	/// proper rotation, and sub_821DD3B0's no-camera defaults are forward = (0,1,0) at
	/// snapshot+0x20 and up = (0,0,1) at +0x10, masked out of the lane constants at
	/// 0x82099140 = (0,ffffffff,0,0) and 0x82099150 = (0,0,ffffffff,0).
	///
	/// Because the net map is a rotation and not a mirror, rebuilding the basis below as
	/// X = Y x Z lands on the correct right-handed camera rather than a reflected one.
	/// </summary>
	private static Vector3 ToGodot(Vector3 fable) => GuestToGodot(fable);

	/// <summary>
	/// THE ONE WORLD CONVERSION: a guest world point (Z up, X mirrored against Godot) to this
	/// world's space — the same map the entities, the camera and the sun take. Every host path
	/// that turns a guest world position into a Godot one goes through here; the world sprites
	/// used the MODEL handedness `(x, y, -z)` instead and sent the guest's up-lift into depth,
	/// which is why a prompt floated off its target as the camera moved.
	/// </summary>
	public static Vector3 GuestToGodot(Vector3 fable) => Engine_GuestCoords.GuestToGodot(fable);

}
