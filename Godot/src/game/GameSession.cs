using System;
using Godot;
using Refii.Assets;
using Refii.Host;
using Refii.Core;
using Refii.Text;
using Refii.Textures;
using Refii.Ui;

namespace Refii.Game;

/// <summary>
/// One running game: mounts the assets, boots the guest, and steps it from <see cref="_Process"/>.
/// The guest simulates and never draws; Godot owns the window and the frame loop. Opened by the
/// launcher on Play, never before.
/// </summary>
public partial class GameSession : Node
{
	/// <summary>Emitted once the guest is up and being driven.</summary>
	[Signal] public delegate void StartedEventHandler();

	/// <summary>Emitted when the guest stops, with the reason.</summary>
	[Signal] public delegate void StoppedEventHandler(string reason);

	/// <summary>Game directory override. Empty resolves by the shared convention.</summary>
	[Export(PropertyHint.GlobalDir)] public string GameDirectory { get; set; } = string.Empty;

	/// <summary>Boot the guest as well as mounting assets; off gives the world half alone.</summary>
	[Export] public bool StartGuest { get; set; } = true;

	/// <summary>
	/// <c>android_guest_real_clock</c>: the guest reads the real clock instead of the driven time base's watchdog.
	/// </summary>
	public const string RealClockKey = "android_guest_real_clock";

	/// <summary>Whether runtime config asks for the real clock; off when unset.</summary>
	public static bool RealClockConfigured(System.Collections.Generic.IReadOnlyDictionary<string, string> values) =>
		Refii.Core.Engine_RefiiConfig.Bool(values, RealClockKey, false);

	/// <summary>Shortest dwell before retiring a startup/ahead native movie request.</summary>
	public const double StartupMovieDwellSeconds = 0.5;

	/// <summary>Run guest initialization and 30 Hz steps on a dedicated worker thread instead of the main thread.</summary>
	public bool AsyncGuestThread { get; set; }

	/// <summary>When true, startup screen release is owned by <see cref="GameStartup"/> rather than boot completion.</summary>
	public bool SkipShaderWarmupRelease { get; set; }

	/// <summary>Extra arguments forwarded to <see cref="HostBridge.Initialize"/>.</summary>
	public string[] ExtraGuestArgs { get; set; } = Array.Empty<string>();

	/// <summary>Optional hook invoked on the initializing thread immediately before native ABI check & init.</summary>
	public Action? BeforeGuestInitialize { get; set; }

	/// <summary>Optional callback invoked on the main thread when guest boot starts.</summary>
	public Action<System.Collections.Generic.IReadOnlyDictionary<string, string>>? OnGuestBootStarted { get; set; }

	/// <summary>Optional gate deferring input/photo/title session node attachment until startup video finishes a beat.</summary>
	public Func<bool>? DeferFrontEndAttach { get; set; }

	/// <summary>Holds an async guest session still while the app is away, independent of <see cref="Paused"/>.</summary>
	public volatile bool Away;

	/// <summary>True while <see cref="GameStartup"/> is playing a guest-requested movie on screen.</summary>
	public volatile bool HostShowsMovie;

	/// <summary>True when startup intro skipping retires every guest-requested startup movie.</summary>
	public volatile bool RetireEveryMovie;

	/// <summary>Payload byte sizes of pre-played startup videos whose native guest requests are retired immediately.</summary>
	public System.Collections.Generic.IReadOnlySet<uint>? AheadVideoSizes
	{
		get => System.Threading.Volatile.Read(ref _aheadSizes);
		set => System.Threading.Volatile.Write(ref _aheadSizes, value);
	}

	private System.Collections.Generic.IReadOnlySet<uint>? _aheadSizes;

	private volatile bool _driving;
	private long _steps;
	private volatile bool _stopping;
	private volatile bool _stoppedByWorker;
	private string _stoppedReason = string.Empty;
	private volatile string _asyncError = string.Empty;
	private System.Threading.Thread? _asyncThread;
	private bool _sessionNodesAttached;
	private GameInput? _input;
	private readonly SinglePlayerControllerMailbox _controllerMailbox = new();
	private bool _movieTracked;
	private bool _movieFinishAttempted;
	private uint _movieGeneration;
	private double _movieRequestedAt;

	/// <summary>High-frequency steps granted to the guest — the host's own simulation position.</summary>
	private long _granted;

	public bool IsDriving => _driving;

	/// <summary>True once native guest initialization completed successfully.</summary>
	public bool IsGuestInitialized => _driving;

	/// <summary>The session's <see cref="GameInput"/> child once attached; null before.</summary>
	public GameInput? InputNode => _input;

	/// <summary>Publishes a coherent controller packet to the async guest mailbox.</summary>
	public void PublishController(GameControllerPacket packet) => _controllerMailbox.Publish(packet);

	/// <summary>Releases all controller state on the async guest mailbox.</summary>
	public void ReleaseController() => PublishController(new(0, false, 0, 0, 0, 0, 0, 0, 0));

	/// <summary>Decides whether a native startup/pre-played movie request should be retired after its dwell.</summary>
	public static bool ShouldRetireStartupMovie(
		bool retireEveryMovie,
		System.Collections.Generic.IReadOnlySet<uint>? aheadSizes,
		bool hostShowsMovie,
		HostBridge.MoviePlayback movieState,
		uint embeddedSize,
		bool hasPayload,
		uint generation,
		double monotonicSeconds,
		ref bool haveRequest,
		ref uint trackedGeneration,
		ref double requestedAt,
		ref bool attempted)
	{
		if (hostShowsMovie || movieState != HostBridge.MoviePlayback.Wanted ||
			!hasPayload || !double.IsFinite(monotonicSeconds))
		{
			return false;
		}

		bool retire = retireEveryMovie || (embeddedSize != 0 && aheadSizes?.Contains(embeddedSize) == true);
		if (!retire)
		{
			return false;
		}

		if (!haveRequest || generation != trackedGeneration)
		{
			haveRequest = true;
			trackedGeneration = generation;
			requestedAt = monotonicSeconds;
			attempted = false;
		}

		if (attempted || monotonicSeconds - requestedAt < StartupMovieDwellSeconds)
		{
			return false;
		}

		attempted = true;
		return true;
	}

	private void RetireStartupMovieIfNeeded()
	{
		if (HostShowsMovie || (!RetireEveryMovie && AheadVideoSizes is null))
		{
			return;
		}

		HostBridge.MoviePlayback state = HostBridge.MovieState();
		if (state != HostBridge.MoviePlayback.Wanted)
		{
			return;
		}

		uint embeddedSize = HostBridge.GetRequestedVideoSize(out uint bufferGeneration);
		string path = HostBridge.GetRequestedVideoName(out uint nameGeneration);
		uint generation = path.Length != 0 ? nameGeneration : bufferGeneration;
		double seconds = System.Diagnostics.Stopwatch.GetTimestamp() / (double)System.Diagnostics.Stopwatch.Frequency;
		if (ShouldRetireStartupMovie(RetireEveryMovie, AheadVideoSizes, HostShowsMovie, state,
			embeddedSize, embeddedSize != 0 || path.Length != 0, generation, seconds,
			ref _movieTracked, ref _movieGeneration, ref _movieRequestedAt, ref _movieFinishAttempted))
		{
			HostBridge.FinishMovie();
		}
	}

	/// <summary>
	/// The running session, so a host surface can reach the simulation clock (static: the UI is
	/// mounted under the window, not the session). Null before start and after leaving the tree.
	/// </summary>
	public static GameSession? Current { get; private set; }

	private bool _booted;
	private string _bootDirectory = string.Empty;

	public override void _Ready()
	{
		Current = this;
		Refii.Core.Engine_RendererMode.Latch();
		Refii.Core.Engine_TitleGame.EnsureInstalled();

		// Frame lifecycle boundaries: FrameStart (priority int.MinValue) samples GPU passes,
		// clocks, and advances FramePhases.FrameIndex; FrameEnd (priority int.MaxValue) marks frame end.
		// These must run every frame unconditionally in all configurations so guest liveness caching,
		// entity bone rigging, animation playheads, and UI carousels operate properly.
		AddChild(new Refii.Core.Engine_FrameStartNode { Name = "FrameStart" });
		AddChild(new Refii.Core.Engine_ClothTickNode { Name = "ClothTick" });
		AddChild(new Refii.Core.Engine_FrameEndNode { Name = "FrameEnd" });

		// The hang watchdog's feed, before anything slow: the bridge's own thread writes a
		// report when the frame stamp above stops for 8 s (GameHangWatchdog, hang_watchdog.cpp).
		GameHangWatchdog.Install();

		// THE GRANT GOES LAST IN THE FRAME, after every reader. A granted step starts on the
		// guest's own thread at once, so granted at the top of the frame it ran under the camera
		// read, the walk and the rig reads, and a read could take the next step's state under
		// this frame's stamp (Engine_TickClock.FrameStamp, read at frame start). The guest
		// finishes a step with the HF pass `sub_821A61B0` and then only publishes the render
		// (`sub_82278DD0`) and spins in SwitchToThread until the next grant (sub_82276D10,
		// 0x822772a4 onward), so a frame that saw a new guest frame now reads a parked guest,
		// and the step computes while Godot renders. Before Engine_FrameEndNode, which closes
		// the frame's measurements.
		ProcessPriority = int.MaxValue - 1;

		// The classic renderer's shadow cascades, up before any level builds its materials
		// so every classic material can bind the maps as it is made.
		Refii.Models.Engine_ClassicPath.Ensure(this);

		// THE GAME'S OWN PROFILER, when `tracy` is on (restart only; see GameTracy). Tracy runs
		// whole inside the process — client and analysis connected in memory, no socket — and a
		// capture is started from the dev menu. Until then the client collects nothing
		// (`TRACY_ON_DEMAND`) and sampling is off.
		//
		// EVERY FRAME PHASE BECOMES A TRACY ZONE, installed once here: the profiler carries the
		// same 28 phases the engine measures for its own report, so a zone cannot drift from the
		// phase it names. Godot's pass timestamps go onto the same timeline as GPU zones while
		// the engine captures them (`gpu_profile = true` passes `--gpu-profile`).
		System.Collections.Generic.IReadOnlyDictionary<string, string> sessionConfig =
			Refii.Core.Engine_RefiiConfig.Read(out _);
		Refii.Core.Engine_GuestIdleWaits.ApplyToCurrentProcess(sessionConfig);
		GameGcStress.Start(sessionConfig);
		GameTracy.Start(sessionConfig);
		if (GameTracy.Enabled)
		{
			GD.Print("[game] Tracy is up — capture from the dev menu" +
				(GameTracy.Advanced ? " (advanced data on)" : string.Empty));
			Refii.Core.Engine_FramePhases.ZoneBegin = Refii.Host.HostBridge.TraceZoneBegin;
			Refii.Core.Engine_FramePhases.ZoneEnd = Refii.Host.HostBridge.TraceZoneEnd;
			Refii.Core.Engine_FramePhases.Plot = Refii.Host.HostBridge.TracePlot;
			Refii.Core.Engine_GpuPasses.Sink = Refii.Host.HostBridge.TraceGpuPasses;
			AddChild(new GameTracyFeed { Name = "GameTracyFeed" });
		}

		// RenderDoc, when the launcher armed its Vulkan layer for this run (`renderdoc = true`):
		// takes the in-application API so the debug channel can trigger captures into user://captures.
		if (Refii.Core.Engine_RenderDoc.Install(
				ProjectSettings.GlobalizePath("user://captures"), out string renderDocNote))
		{
			GD.Print("[renderdoc] " + renderDocNote);
		}
		else if (renderDocNote.Length != 0)
		{
			GD.Print("[renderdoc] " + renderDocNote);
		}

		// THE DEBUG CHANNEL COMES UP FIRST, BEFORE ANYTHING SLOW.
		//
		// It was attached after a successful guest boot, which is precisely when it is least
		// needed: everything before that point — the texture sweep, the shader warm-up, the
		// asset mount, the guest init itself — is a long silent phase with no diagnostic but a
		// CPU counter. On the run that proved it, the game spent fifteen minutes rebuilding an
		// invalidated texture cache while I measured thread CPU and reasoned about whether it
		// had hung; the screen said "Enhancing textures" the whole time and nothing could ask
		// it. A channel that only works once everything works is not a debug channel.
		//
		// It needs no guest: `shot` photographs the window whatever is on it, and `state`
		// reports the bridge as down rather than failing.
		if (GameDebugServer.Wanted)
		{
			AddChild(new GameDebugServer { Name = "GameDebugServer" });
		}

		string directory = Directory(GameDirectory);
		if (directory.Length == 0)
		{
			Fail("no game data found; install the game or set REFII_GAME_DATA.");
			return;
		}

		GD.Print($"[game] assets: {directory}");

		// Before the mount: a backend registered later does not enhance what already resolved.
		// Off unless REFII_TEX_UPSCALE says otherwise.
		Engine_TexEnhance.RegisterDefault();

		// Stale epochs and the size budget, on a worker; overlaps the bank walk.
		Engine_TexCache.Maintain();

		Engine_GameAssets? assets = Engine_GameAssets.Instance;
		if (assets is null)
		{
			Fail("Engine_GameAssets autoload is not present.");
			return;
		}

		if (!assets.IsMounted && !assets.IsMounting)
		{
			assets.Mount(directory);
		}

		if (!StartGuest)
		{
			GD.Print("[game] StartGuest is off — assets only, no guest.");
			return;
		}

		// THE GUEST WAITS FOR THE SHADER WARM-UP. Pipeline compilation happens on the main
		// thread the first time a material draws, and the step pump lives on that thread —
		// letting the storm land while the guest is mid-boot is how a shader edit became five
		// straight failed launches. The warm-up screen renders every shader first, overlapping
		// the asset mount's worker; _Process starts the boot once both are done.
		_bootDirectory = directory;
		HostBridge.ArmEarlyCrashHandlers();
		Refii.Models.Engine_ShaderWarmup.Begin(this, directory);
	}

	private void Boot()
	{
		string directory = _bootDirectory;
		Engine_GameAssets? assets = Engine_GameAssets.Instance;
		if (assets is null)
		{
			return;
		}

		// The mount must finish before the guest starts, or its first asset lookups miss.
		// `Mount`'s worker publishes under the mount lock, so blocking here without pumping a
		// frame is safe.
		if (assets.IsMounting)
		{
			GD.Print("[game] waiting for the asset mount before starting the guest...");
			var waited = System.Diagnostics.Stopwatch.StartNew();
			while (assets.IsMounting && waited.Elapsed < System.TimeSpan.FromSeconds(120))
			{
				System.Threading.Thread.Sleep(10);
			}

			GD.Print(assets.IsMounted
				? $"[game] assets mounted in {waited.ElapsedMilliseconds} ms — starting the guest"
				: $"[game] the mount did not finish in {waited.ElapsedMilliseconds} ms; " +
				  "starting the guest anyway, and its early asset lookups will miss");
		}

		// Runs BEFORE ABI/Initialize so platform hosts can validate paths, import saves, and set the module path.
		BeforeGuestInitialize?.Invoke();

		int? abi = HostBridge.TryGetRawAbiVersion();
		if (abi != HostBridge.ExpectedAbiVersion)
		{
			Fail($"host bridge ABI {abi?.ToString() ?? "unavailable"}, " +
				$"expected {HostBridge.ExpectedAbiVersion} — rebuild refii_hostbridge.");
			return;
		}

		Refii.Core.Engine_RendererMode.Latch();
		HostBridge.SetRendererMode(Refii.Core.Engine_RendererMode.ClassicActive);

		// Synchronous (loads the XEX, runs guest init) and on the main thread: SDL requires it.
		GD.Print("[game] initialising guest...");
		HostBridge.ProbeResult init = ExtraGuestArgs.Length > 0
			? HostBridge.Initialize(directory, ExtraGuestArgs)
			: HostBridge.Initialize(directory);
		GD.Print($"[game] {init.Message}");

		if (!init.Success)
		{
			Fail(init.Message);
			return;
		}

		_driving = true;
		OnGuestBootStarted?.Invoke(Refii.Core.Engine_RefiiConfig.Read(out _));
		AttachSessionNodes();
	}

	private void AttachSessionNodes()
	{
		if (_sessionNodesAttached)
		{
			return;
		}

		_sessionNodesAttached = true;

		// Input starts only once the guest is running.
		_input = new GameInput
		{
			Name = "GameInput",
			ControllerStateSink = AsyncGuestThread ? PublishController : null,
		};
		AddChild(_input);
		var photoMode = new GamePhotoMode
		{
			Name = "PhotoMode",
			HoldGuest = AsyncGuestThread ? held => Paused = held : null,
		};
		AddChild(photoMode);
		Refii.Core.Engine_SessionLifecycle.Register(
			photoMode, Refii.Core.SessionNodeScope.InGameOnly, photoMode.Close);

		// Only after a successful boot: a failed init leaves the title's UI on its authored
		// stand-in.
		Engine_TitleGame.Active.AddSessionNodes(this, AsyncGuestThread ? held => Paused = held : null);

		EmitSignal(SignalName.Started);
	}

	/// <summary>
	/// Whether a load keeps the guest from stepping: its level's entities stand behind the loading cover, or
	/// the classic light shapes are being built there. One rule for both ways the guest is driven, the main
	/// thread's steps and the phone's own guest thread, because the thread once had no such rule and ran the
	/// story unseen until the cover lifted.
	/// </summary>
	/// <param name="worldBuild"><see cref="GameWorld.FreezeGuestForLoad"/>.</param>
	/// <param name="classicSettle"><see cref="Refii.Models.Engine_ClassicLoad.FreezeGuest"/>.</param>
	public static bool LoadHoldsGuest(bool worldBuild, bool classicSettle) => worldBuild || classicSettle;

	private void StartAsyncBoot(string directory)
	{
		if (_asyncThread is not null)
		{
			return;
		}

		System.Collections.Generic.IReadOnlyDictionary<string, string> config =
			Refii.Core.Engine_RefiiConfig.Read(out _);
		bool realClock = RealClockConfigured(config);
		string[] extraArgs = ExtraGuestArgs;
		_asyncThread = new System.Threading.Thread(() => RunAsyncWorker(directory, realClock, extraArgs))
		{
			IsBackground = true,
			Name = "RefiiGuestWorker",
		};
		_asyncThread.Start();
		OnGuestBootStarted?.Invoke(config);
	}

	private void RunAsyncWorker(string directory, bool realClock, string[] extraArgs)
	{
		try
		{
			BeforeGuestInitialize?.Invoke();
			int? abi = HostBridge.TryGetRawAbiVersion();
			if (abi != HostBridge.ExpectedAbiVersion)
			{
				throw new InvalidOperationException(
					$"Host bridge ABI {abi?.ToString() ?? "unavailable"}, expected {HostBridge.ExpectedAbiVersion}");
			}

			Refii.Core.Engine_RendererMode.Latch();
			HostBridge.SetRendererMode(Refii.Core.Engine_RendererMode.ClassicActive);

			Engine_TickClock.HostOwnsClock = false;
			Engine_TickClock.UseStatedClock = true;
			if (realClock)
			{
				var timeBase = HostBridge.TimeBase(HostBridge.TimeBaseMode.Off);
				GD.Print($"[game] guest time base: {timeBase?.Mode.ToString() ?? "unavailable"} ({RealClockKey})");
			}

			HostBridge.ProbeResult result = extraArgs.Length > 0
				? HostBridge.Initialize(directory, extraArgs)
				: HostBridge.Initialize(directory);
			if (!result.Success)
			{
				throw new InvalidOperationException(result.Message);
			}

			// The main thread will look for this guest's loads. Said before the first step and not at the
			// first look: on a first launch the main thread was still busy building the HUD, and had not
			// even made the world that looks, when the guest asked whether its first level was loading.
			HostBridge.NoteWorldLook(true);
			_driving = true;
			var clock = System.Diagnostics.Stopwatch.StartNew();
			double deadline = 0.0;
			bool clockHeld = false;
			while (!_stopping)
			{
				// The load cover holds this thread as it holds the main thread's steps in _Process. Without
				// it the story ran on behind the loading screen, and a fresh install's long first load hid
				// the whole scene after the intro movie. The clock stops and starts here, between steps, so
				// a step is never left waiting on a time that does not come.
				bool loadHeld = LoadHoldsGuest(GameWorld.FreezeGuestForLoad, Refii.Models.Engine_ClassicLoad.FreezeGuest);
				if (loadHeld != clockHeld)
				{
					clockHeld = loadHeld;
					HostBridge.SetTimeBaseFrozen(loadHeld);
				}

				if (Paused || Away || loadHeld)
				{
					System.Threading.Thread.Sleep(10);
					deadline = clock.Elapsed.TotalMilliseconds;
					continue;
				}

				ulong receipt = HostBridge.GetControllerReadReceipt(0);
				GameControllerPacket packet = _controllerMailbox.SelectAcknowledged(
					System.Threading.Interlocked.Read(ref _steps) + 1, receipt, out ulong token);
				HostBridge.SetControllerStateTracked(0, packet.Connected, packet.Buttons,
					packet.LeftTrigger, packet.RightTrigger,
					packet.LeftX, packet.LeftY, packet.RightX, packet.RightY, token);

				bool running = HostBridge.Step();
				System.Threading.Interlocked.Increment(ref _steps);
				if (!running)
				{
					_driving = false;
					string reason = HostBridge.HostedStatus;
					_stoppedReason = string.IsNullOrEmpty(reason) ? "native guest stopped" : reason;
					_stoppedByWorker = true;
					break;
				}

				RetireStartupMovieIfNeeded();
				deadline += 1000.0 / StepsPerSecond;
				double remaining = deadline - clock.Elapsed.TotalMilliseconds;
				if (remaining > 1.0)
				{
					System.Threading.Thread.Sleep((int)Math.Min(remaining, 34.0));
				}
				else if (remaining < -100.0)
				{
					deadline = clock.Elapsed.TotalMilliseconds;
				}
			}

			// Leaving during a load: the guest's own threads need their clock to finish.
			if (clockHeld)
			{
				HostBridge.SetTimeBaseFrozen(false);
			}
		}
		catch (Exception error)
		{
			_asyncError = error.ToString();
		}
		finally
		{
			ReleaseController();
			if (_driving)
			{
				HostBridge.SetControllerState(0, false, 0, 0, 0, 0, 0, 0, 0);
			}
		}
	}

	/// <summary>
	/// The guest's simulation rate in steps per second: bone poses at 30 Hz, game tick at 15.
	/// Independent of the display rate.
	/// </summary>
	public const double StepsPerSecond = Refii.Core.Engine_GuestPacer.StepsPerSecond;

	/// <summary>How long the pace is averaged over before it is judged.</summary>
	private const double PaceWindowSeconds = 5.0;

	private double _paceSeconds;

	private int _paceSteps;

	private int _paceFrames;

	/// <summary>
	/// Halts the simulation without stopping it: the UI still draws and the bridge still reads.
	/// </summary>
	public bool Paused { get; set; }

	private Refii.Core.Engine_GuestPacer _guestPacer;

	/// <summary>Seconds since the display's refresh rate was last read; the first frame reads it.</summary>
	private double _refreshRateAge = double.MaxValue;

	private const double RefreshRateSeconds = 1.0;

	/// <summary>Set once the ORM sweep's worker has been started.</summary>
	private bool _ormStarted;

	/// <summary>Written by the sweep's worker thread when it finishes; read from _Process.</summary>
	private volatile bool _ormDone;

	/// <summary>The sweep's latest status line. Reference assignment, so no lock.</summary>
	private volatile string _ormStatus = "Preparing materials...";

	public override void _Process(double delta)
	{
		using (Refii.Core.Engine_FramePhases.Measure("session_process"))
		{
			session_processBody(delta);
		}
	}

	private double _classicStatusTimer;
	private int _p2ConfigGen = -1;
	private float _lastViewportAspect = -1f;
	private bool _weaponHookAttempted;

	private void SyncNativeVisibilityConeAndKeepAnimatedInView()
	{
		if (!Refii.Host.HostBridge.IsGuestUp)
		{
			return;
		}
		if (!_weaponHookAttempted)
		{
			_weaponHookAttempted = true;
			if (Refii.Core.Engine_TitleGame.Active.HasWeaponAugmentHook)
			{
				Refii.Host.HostBridge.InstallWeaponAugmentHook();
			}
		}

		Vector2 vpSize = GetViewport()?.GetVisibleRect().Size ?? Vector2.Zero;
		if (vpSize.Y > 0f && vpSize.X > 0f)
		{
			float aspect = vpSize.X / vpSize.Y;
			if (Mathf.Abs(aspect - _lastViewportAspect) > 0.005f)
			{
				_lastViewportAspect = aspect;
				Refii.Host.HostBridge.SetViewportAspect(aspect);
			}
		}

		int gen = Refii.Core.Engine_Switches.Generation;
		if (gen != _p2ConfigGen)
		{
			_p2ConfigGen = gen;
			System.Collections.Generic.IReadOnlyDictionary<string, string> cfg =
				Refii.Core.Engine_RefiiConfig.Read(out _);
			bool keepInView = Refii.Core.Engine_RefiiConfig.Bool(
				cfg, "f2_keep_animated_in_view", false);
			Refii.Host.HostBridge.SetKeepAnimatedInView(keepInView);
		}
	}

	private void session_processBody(double delta)
	{
		GameCrashContext.Tick(this, delta);
		SyncNativeVisibilityConeAndKeepAnimatedInView();

		// The mods' settings, abilities and errors, and their godot/*.gd scripts under this node.
		Refii.Mods.ModFrame.Pump(this, Refii.Host.HostBridge.IsGuestUp, _driving);

		// A system message box the guest waits on (XamShowMessageBoxUI), asked of the player.
		Refii.Ui.Engine_UiSystemBoxes.Pump(Refii.Host.HostBridge.IsGuestUp);

		// Canonical primary view respecting Freeze View (refii-culling / Engine_Views.Primary).
		Camera3D? primaryCamera = Refii.Core.Engine_Views.Primary(GetViewport()?.GetCamera3D());
		Refii.Models.Engine_ClassicViews.Begin(primaryCamera);

		// The modern renderer's state: decals, VFS mist, light zones/toggles, host sky overlays, roofs, and FX.
		if (!Refii.Core.Engine_RendererMode.ClassicActive && Refii.Host.HostBridge.IsGuestUp)
		{
			using (Refii.Core.Engine_FramePhases.Measure("session.modern"))
			{
				bool guestFrame = Refii.Core.Engine_GuestFrame.Changed;
				Refii.Fx.Engine_ModernDecals.Ensure(this).Pump();
				Refii.Level.Engine_ModernMist.Ensure(this).Pump(Refii.Core.Engine_DrawAdvance.Seconds(delta));
				Refii.Lighting.Engine_LightZones.Pump();
				if (guestFrame)
				{
					Refii.Lighting.Engine_LevelLights.PumpRuntimeLightStates();
					Refii.Level.Engine_SkyOverlay.Pump();
				}
				if (primaryCamera is { } modernEye)
				{
					// The roofs around every view's eye: a drop under any of them is dry in either view.
					Refii.Level.Engine_RoofCut.Pump(modernEye.GlobalPosition,
						Refii.Models.Engine_ClassicViews.Count > 1 ? (Vector3?)Refii.Models.Engine_ClassicViews.Eye(1) : null);
					if (Refii.Level.Engine_DynamicSky.Enabled)
					{
						Refii.Level.Engine_SnowPushes.Pump(
							Refii.Core.Engine_DrawAdvance.Seconds(delta), drainEvents: guestFrame);
					}
					// SEPARATION OF CONCERNS BETWEEN MODERN AND CLASSIC PARTICLE SYSTEMS:
					// - Modern mode (!ClassicActive) uses FableFx + Engine_FxSystem exclusively
					//   across the entire 0..200m range (simulated at 30 Hz with GPU sub-step interpolation and
					//   unclamped linear HDR colours), including mesh particles directly via FableFx.
					// - Classic mode (ClassicActive) uses Engine_ClassicParticles + Engine_FxMeshTwins,
					//   pumped via Engine_ClassicPath.Pump.
					// Keeping the two runtime systems separate by launch-locked renderer mode prevents cross-pipeline bleed
					// while sharing pure static math/table helpers on Engine_FxSystem.
					Refii.Models.Engine_ModernFur.Pump(modernEye);
					if (guestFrame)
					{
						Refii.Fx.Engine_ModernDrunk.Pump(this);
					}
					else if (Refii.Fx.Engine_ModernDrunk.Drawn > 0)
					{
						Refii.Fx.Engine_DisplacementGate.WakeDrunk();
					}
					Refii.Fx.Engine_DisplacementMeshes.Pump();
					Refii.Fx.Engine_DisplacementGate.AfterPump();
				}
			}
		}

		// The classic renderer's frame constants: registered once, pushed when they changed.
		if (Refii.Core.Engine_RendererMode.ClassicActive)
		{
			Refii.Models.Engine_ClassicPath.Pump(this, primaryCamera, GetViewport()?.GetVisibleRect().Size ?? new Vector2(1920f, 1080f));

			// The path's liveness, every ten seconds: which feeds ran and what they drew.
			_classicStatusTimer += delta;
			if (_classicStatusTimer >= 10.0)
			{
				_classicStatusTimer = 0.0;
				GD.Print(Refii.Models.Engine_ClassicPath.Status());
			}
		}

		if (!_booted)
		{
			if (_bootDirectory.Length == 0 || !Refii.Models.Engine_ShaderWarmup.Done)
			{
				return;
			}

			if (AsyncGuestThread)
			{
				Engine_GameAssets? asyncAssets = Engine_GameAssets.Instance;
				if (asyncAssets is { IsMounting: true })
				{
					return;
				}
				if (asyncAssets is null || !asyncAssets.IsMounted)
				{
					_booted = true;
					Fail("asset mount failed.");
					return;
				}

				_booted = true;
				Refii.Models.Engine_ShaderWarmup.SetStatus("Preparing Albion...");
				StartAsyncBoot(_bootDirectory);
				return;
			}

			// THE ORM SWEEP RUNS BEHIND THE WARM-UP SCREEN, NOT DURING PLAY. Built on demand,
			// an ORM is a Poisson solve on a streaming worker, and a cache-version bump makes a
			// region's first load pay hundreds of them in one burst — which looks like the game
			// freezing. Behind this screen the same cost is a progress line; on a warm cache the
			// sweep is enumerate-and-hit and adds seconds.
			if (!_ormStarted)
			{
				_ormStarted = true;
				string directory = _bootDirectory;
				var worker = new System.Threading.Thread(() =>
				{
					// One mount for the sweeps, opened by the first that has work.
					Refii.Bnk.BnkFileSystem? sharedBanks = null;
					var mount = new Lazy<Refii.Bnk.BnkFileSystem>(() =>
					{
						sharedBanks = Engine_GameAssets.Instance?.WaitForArchives();
						return sharedBanks ?? Refii.Bnk.BnkFileSystem.Mount(directory);
					});
					try
					{
						Refii.Textures.Engine_TexPrebuild.Progress result =
							Refii.Textures.Engine_TexPrebuild.RunOrm(directory, progress =>
								_ormStatus = progress.Total == 0
									? "Preparing materials..."
									: $"Preparing materials... {progress.Done:N0} of " +
									  $"{progress.Total:N0}", mount: mount);
						GD.Print($"[game] orm sweep: {result.Built} built, " +
							$"{result.Failed} failed of {result.Total}");

						// Static shadow maps (.shadows) and cropped ground contact AO (.ao) now bake
						// on-demand on the GPU via Engine_LevelShadowPrebuild.EnsureScenarioBuilt when
						// entering a level, eliminating the multi-minute upfront 78-scenario sweep.

						// THE UPSCALE SWEEPS, when `texture_upscaling_when` says boot: every
						// material texture, then every terrain layer, into the shared cache
						// behind this same screen — so play never pays an enhancement and the
						// terrain's synchronous build is enumerate-and-hit. "play" defers both
						// to their live paths; "off" makes both no-ops.
						if (Refii.Textures.Engine_TexSettings.UpscaleWhen == "boot")
						{
							Refii.Textures.Engine_TexPrebuild.Progress sharp =
								Refii.Textures.Engine_TexPrebuild.RunTextures(directory, progress =>
									_ormStatus = progress.Total == 0
										? "Enhancing textures..."
										: $"Enhancing textures... {progress.Done:N0} of " +
										  $"{progress.Total:N0}", mount: mount);
							GD.Print($"[game] texture sweep: {sharp.Built} prepared, " +
								$"{sharp.Failed} failed of {sharp.Total}");

							Refii.Level.Engine_TerrainPrebuild.Progress ground =
								Refii.Level.Engine_TerrainPrebuild.Run(directory, progress =>
									_ormStatus = progress.Total == 0
										? "Preparing terrain..."
										: $"Preparing terrain... {progress.Done:N0} of " +
										  $"{progress.Total:N0}", mount: mount);
							GD.Print($"[game] terrain sweep: {ground.Built} enhanced, " +
								$"{ground.Failed} unreadable of {ground.Total}");
						}
					}
					catch (Exception e)
					{
						// The sweep is an optimisation; a failure means the live path pays
						// per-texture instead, never that the boot stops.
						GD.Print($"[game] orm sweep failed: {e.Message}");
					}
					finally
					{
						if (mount.IsValueCreated && !ReferenceEquals(mount.Value, sharedBanks))
						{
							mount.Value.Dispose();
						}

						System.Runtime.GCSettings.LargeObjectHeapCompactionMode =
							System.Runtime.GCLargeObjectHeapCompactionMode.CompactOnce;
						GC.Collect(2, GCCollectionMode.Aggressive, blocking: true, compacting: true);
						_ormDone = true;
					}
				})
				{
					IsBackground = true,
					Name = "orm-prebuild",
				};
				worker.Start();
				return;
			}

			if (!_ormDone)
			{
				Refii.Models.Engine_ShaderWarmup.SetStatus(_ormStatus);
				return;
			}

			_booted = true;
			Refii.Models.Engine_ShaderWarmup.SetStatus("Preparing Albion...");
			Boot();
			// Only now: the guest is initialised (or Fail said why), so the videos that follow
			// have something real behind them instead of a grey gap.
			if (!SkipShaderWarmupRelease)
			{
				Refii.Models.Engine_ShaderWarmup.ReleaseScreen();
			}
			System.Runtime.GCSettings.LargeObjectHeapCompactionMode =
				System.Runtime.GCLargeObjectHeapCompactionMode.CompactOnce;
			GC.Collect(2, GCCollectionMode.Aggressive, blocking: true, compacting: true);
			return;
		}

		if (_asyncError.Length > 0)
		{
			string error = _asyncError;
			_asyncError = string.Empty;
			Fail(error);
			return;
		}

		if (_stoppedByWorker)
		{
			_stoppedByWorker = false;
			string reason = _stoppedReason;
			GD.Print($"[game] guest stopped after {System.Threading.Interlocked.Read(ref _steps):N0} steps: {reason}");
			HostBridge.MarkUnusable($"the guest stopped: {reason}");
			EmitSignal(SignalName.Stopped, reason);
			return;
		}

		if (_driving && !_sessionNodesAttached && DeferFrontEndAttach?.Invoke() != true)
		{
			AttachSessionNodes();
		}

		if (!_driving)
			return;

		Refii.Core.Engine_SessionLifecycle.Sync(HostBridge.IsInGame, GameWorld.HasActiveWorld);

		if (AsyncGuestThread)
		{
			if (HostBridge.SimClock() is { } asyncClock)
			{
				Refii.Core.Engine_TickClock.PublishGuestGameTick(asyncClock.Tick);
				Refii.Core.Engine_TickClock.ObserveCounterPair(HostBridge.SimTick, asyncClock.Tick);
			}
			Refii.Host.HostBridge.FrameMark();
			Engine_TexLibrary.Pump();
			if (Engine.GetProcessFrames() % 600 == 0)
			{
				Engine_TexLibrary.ReportIfChanged();
				Refii.Models.Engine_MdlMaterial.ReportIfChanged();
			}
			Engine_TitleGame.Active.Step();
			TraceCamera();
			return;
		}

		long lap = System.Diagnostics.Stopwatch.GetTimestamp();

		// Hold guest simulation steps while the world build cover or classic light-shape settle freezes the guest,
		// while still draining enhanced texture completions so workers never pile up behind a load hold.
		bool freezeClock = Paused || LoadHoldsGuest(GameWorld.FreezeGuestForLoad, Refii.Models.Engine_ClassicLoad.FreezeGuest);
		HostBridge.SetTimeBaseFrozen(freezeClock);
		if (freezeClock)
		{
			_guestPacer.ClearAccumulated();
			if (GameWorld.WorldBuildHeld)
			{
				HostBridge.SetWorldBuildPending(true);
			}
			Engine_TexLibrary.Pump();
			Refii.Core.Engine_FramePhases.Lap("session.tex", ref lap);
			return;
		}

		// Godot's pacing is the guest's clock: the guest's loop takes at most one step per
		// frame and never banks multi-step catch-up bursts (matching 0x82276FA4 in sub_82276D10).
		//
		// Closed loop: backpressure reads the native driven time-base's authoritative unconsumed
		// HF step depth (`pending + in_flight`) right here at grant time rather than subtracting
		// drifting cumulative counters against a start-of-frame `Engine_GuestFrame` latch.
		//
		// `guestTick` (`game+0xFC`, incremented once per game tick at 0x821C9044 with no gate) is
		// used for counter-pair drift monitoring and stall detection (`GuestStalled`).
		uint guestTick = HostBridge.LastSampledSimClock is { } clock ? clock.Tick : 0u;

		// `dword_83319650` is gated (`821d46e8` branches past its own increment) and has a
		// second increment path (`823d9904`); `guestTick` is the ungated once-per-game-tick
		// counter. Engine_FramePhases already sampled LastSampledSimClock at frame start.
		if (guestTick != 0u)
		{
			// The draw point's terms are the display's: `sub_82388380` sizes its draw time from
			// the refresh rate and present interval (`XGetVideoMode`), never a measured frame
			// time. Re-read once a second, because the window can move to another screen — not
			// per frame: on X11 the query is XRRGetScreenResourcesCurrent plus a CRTC query per
			// output, round trips to the X server on the main thread.
			_refreshRateAge += delta;
			if (_refreshRateAge >= RefreshRateSeconds)
			{
				_refreshRateAge = 0.0;
				float hz = Godot.DisplayServer.ScreenGetRefreshRate(
					Godot.DisplayServer.WindowGetCurrentScreen((int)Godot.DisplayServer.MainWindowId));
				if (hz > 1.0f)
				{
					Refii.Core.Engine_TickClock.RefreshHz = hz;
				}
			}
		}

		ulong unconsumedSteps = guestTick != 0u && HostBridge.TryGetUnconsumedTimeBaseSteps(out ulong liveUnconsumed)
			? liveUnconsumed
			: 0UL;
		int steps = _guestPacer.Advance(delta, unconsumedSteps, out double lead, out bool withholdGrant);
		if (guestTick != 0u)
		{
			Refii.Core.Engine_TickClock.HostGrantLead = lead;
			Refii.Core.Engine_TickClock.HostGrantWithheld = withholdGrant;
		}

		Refii.Core.Engine_FramePhases.Lap("session.clock", ref lap);
		if (steps > 0)
		{
			HostBridge.AdvanceTimeBase((uint)steps);
			_granted += steps;
		}

		// The same accumulator is the draw clock: `_guestPacer.Phase` is how far this frame
		// lies between two guest steps, so the playback rate is 1.0 by construction.
		Refii.Core.Engine_TickClock.PublishHostTicks(_granted, _guestPacer.Phase);

		// One Tracy frame boundary and perf-counter flip per host frame. The renderer that
		// used to own Profiler::Flip() is compiled out, so without this the timeline has no
		// frames and the per-frame counter snapshots never rotate.
		Refii.Host.HostBridge.FrameMark();

		// TWO INSTRUMENTS ON THE SAME LOOP, and they answer different questions. The Tracy zone
		// is for a profiler attached to the native side, where the guest's own zones say what a
		// step is doing; the frame phase is ours and rides the debug channel, so `refii_perf`
		// answers "what does a step COST" with nothing attached. The pace line above says
		// whether we are keeping up; this says why not.
		using (Refii.Core.Engine_FramePhases.Measure("guest-step"))
		using (new Refii.Host.HostBridge.TraceZone("guest-steps"))
		{
			for (int i = 0; i < steps; ++i)
			{
				if (!StepGuest())
				{
					return;
				}
			}

			// THE HOST'S CHORES RUN EVERY FRAME, granted time or not. `RefiiHostStep` does not
			// advance the guest (`AdvanceTimeBase` above grants time); it services it — frame
			// completions, stream retirement, the world-build hold, and the in-game loading
			// screen's take-down event (`FinishStuckInGameLoadingScreenFromHost`). A guest whose
			// game thread is blocked on one of those never advances its tick, so the lead cap
			// above withheld every step from it for good: a co-op joiner sat on "Loading
			// Bowerstone Market" with its game thread in `sub_82361458`'s infinite wait and the
			// pace line at 0.0 steps/s (2026-10-19). Only for a STALLED guest — no time granted and
			// its tick still for half a second — so ordinary play keeps one service per step.
			if (steps == 0 && GuestStalled(guestTick, delta) && !StepGuest())
			{
				return;
			}
		}

		// SWAP IN ENHANCED TEXTURES BEFORE THE STEP GATE, NOT AFTER IT. Each queued completion
		// captures a whole mip chain — megabytes of native Image data sitting in the anonymous
		// heap until it is applied — and the queue is bounded only by the number of jobs. Behind
		// the gate it drained only while the guest was stepping, which is precisely NOT the case
		// during a loading screen or a level transition: the moment four workers are producing
		// fastest was the moment nothing consumed them. Budgeted still, so a warm cache cannot
		// trade a background cost for a visible hitch.
		Refii.Core.Engine_FramePhases.Lap("session.steps", ref lap);
		Engine_TexLibrary.Pump();
		Refii.Core.Engine_FramePhases.Lap("session.tex", ref lap);

		// THE PACE IT ACTUALLY GOT. The accumulator ASKS for StepsPerSecond; whether it gets it
		// is a fact about how long a step costs, and nothing above can assert it. A guest that
		// advances slower than real time moves the hero and his animation in slow motion while
		// the camera still runs at frame rate — which reads as the model detaching and then
		// snapping back, not as a frame-rate problem.
		//
		// Printed ONLY when it is behind, so a healthy run stays silent.
		_paceSeconds += delta;
		_paceSteps += steps;
		++_paceFrames;
		if (_paceSeconds >= PaceWindowSeconds)
		{
			double perSecond = _paceSteps / _paceSeconds;
			if (perSecond < StepsPerSecond * 0.9)
			{
				GD.Print($"[game-pace] the guest advanced {perSecond:0.0} step(s)/s against a " +
					$"{StepsPerSecond:0} Hz target while Godot drew " +
					$"{_paceFrames / _paceSeconds:0.0} frame(s)/s — the world is running at " +
					$"{perSecond / StepsPerSecond:P0} of real time");
			}

			_paceSeconds = 0.0;
			_paceSteps = 0;
			_paceFrames = 0;
		}

		if (steps == 0)
		{
			return;
		}

		// Periodic report; prints only when the counters have moved.
		if (_steps % 600 == 0)
		{
			Engine_TexLibrary.ReportIfChanged();
			Refii.Models.Engine_MdlMaterial.ReportIfChanged();
		}

		// After the step: what the title reads is written by this frame's guest tick.
		Engine_TitleGame.Active.Step();

		TraceCamera();
	}

	/// <summary>
	/// Whether the guest's tick has not moved for <see cref="StallSeconds"/> — a game thread
	/// blocked, not merely between ticks (it ticks at 15 Hz). Fed once per frame.
	/// </summary>
	private bool GuestStalled(uint guestTick, double delta)
	{
		if (guestTick != _stallTick)
		{
			_stallTick = guestTick;
			_stallSeconds = 0.0;
			return false;
		}

		_stallSeconds += delta;
		return _stallSeconds >= StallSeconds;
	}

	private const double StallSeconds = 0.5;
	private uint _stallTick;
	private double _stallSeconds;

	/// <summary>One slice of the guest's loop. False once it has stopped.</summary>
	private bool StepGuest()
	{
		if (!HostBridge.Step())
		{
			_driving = false;
			string reason = HostBridge.HostedStatus;
			GD.Print($"[game] guest stopped after {_steps:N0} steps: {reason}");

			// Latch after the status is read: it makes the bridge refuse, which is what stops
			// every polling node other than `GameWindow`.
			HostBridge.MarkUnusable($"the guest stopped: {reason}");
			EmitSignal(SignalName.Stopped, reason);
			return false;
		}

		_steps++;
		RetireStartupMovieIfNeeded();
		return true;
	}

	/// <summary>
	/// Logs the drawn camera when it moves: the block rebuilt from the guest's camera statements for
	/// the manager this machine draws (Refii.Camera.Engine_CameraFeed).
	/// </summary>
	private void TraceCamera()
	{
		if (_cameraReports >= 20)
		{
			return;
		}
		if (Refii.Camera.Engine_CameraFeed.AsGuestCamera(Refii.Camera.Engine_CameraFeed.Drawn?.Live) is not { } camera)
		{
			return;
		}

		bool moved = _lastCamera is not { } previous ||
			previous.Position.DistanceTo(camera.Position) > 0.01f ||
			previous.Forward.DistanceTo(camera.Forward) > 0.001f;
		if (!moved)
		{
			return;
		}

		_lastCamera = camera;
		if (++_cameraReports <= 20)
		{
			GD.Print($"[guest-camera] pos={camera.Position} fwd={camera.Forward} " +
				$"up={camera.Up} vfov={camera.VerticalFovDegrees:F1}deg " +
				$"{(camera.IsDefault ? "DEFAULT (no live camera)" : "live")}");
		}
	}

	private HostBridge.GuestCamera? _lastCamera;
	private int _cameraReports;

	public override void _ExitTree()
	{
		_stopping = true;
		Refii.Core.Engine_SessionLifecycle.Reset();
		ReleaseController();
		if (ReferenceEquals(Current, this))
		{
			Current = null;
		}

		Engine_TexLibrary.Report();
		Refii.Models.Engine_MdlMaterial.ReportIfChanged();

		// The mod scripts and their singleton go before the guest does.
		Refii.Mods.ModFrame.Stop();

		// Guest threads left live at process exit abort the process. Raw version, not
		// `TryGetAbiVersion`: that one reports the refusal latch, set exactly when the guest
		// stopped. Only a missing or wrong-version library excuses skipping teardown (or mobile
		// OSes where remote-thread termination is unsupported).
		if (!Engine_Platform.IsMobileOs && HostBridge.TryGetRawAbiVersion() == HostBridge.ExpectedAbiVersion)
		{
			GD.Print($"[game] shutdown: {HostBridge.Shutdown().Message}");
		}
	}

	/// <summary>The export wins; otherwise the one shared convention.</summary>
	private static string Directory(string configured) =>
		System.IO.Directory.Exists(configured) ? configured : Engine_GameData.Resolve();

	/// <summary>
	/// Abandons the boot. `Stopped` only reaches `GameWindow`; latching the bridge is what stops
	/// every other node polling the guest.
	/// </summary>
	private void Fail(string reason)
	{
		GD.PrintErr($"[game] {reason}");
		HostBridge.MarkUnusable(reason);
		EmitSignal(SignalName.Stopped, reason);
	}
}
