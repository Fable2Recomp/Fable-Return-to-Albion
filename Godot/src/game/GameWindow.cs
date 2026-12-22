using Refii.Ui;
using Refii.Host;
using Godot;
using Refii.Core;

namespace Refii.Game;

/// <summary>
/// The game, occupying its process's MAIN window.
/// </summary>
/// <remarks>
/// THIS USED TO BE A CHILD `Window`, and that is what put two windows on screen. The game runs
/// in a process spawned by the launcher (see <see cref="GameChildProcess"/>), and that process
/// still boots `main.tscn` — so a child window meant the game's window PLUS the launcher shell
/// that hosted it. Blanking and minimising the shell did not help: it is still a window, in the
/// taskbar and in alt-tab.
///
/// So the game configures the MAIN window instead of creating one. One process, one window,
/// and the same arrangement whether the parent is the packaged launcher or the editor — the
/// editor is simply the Godot app taking the child's place.
///
/// The guest creates no window of its own — see the host bridge's REX_EMBED_HEADLESS.
/// </remarks>
public partial class GameWindow : Node
{
	private static GameWindow? _current;

	/// <summary>
	/// Whether a game window is already up. Exposed so an unattended launcher can tell "the
	/// window opened" from "the press did nothing" — <see cref="Open"/> answers null for both a
	/// refusal and an existing window, which had the auto-driver pressing the primary action
	/// ninety-odd times into an already-running game.
	/// </summary>
	public static bool IsOpen => _current is not null && GodotObject.IsInstanceValid(_current);

	private GameSession? _session;
	private Node? _uiNode;
	private IGameTitleUi? _ui;
	private GameWorld? _world;
	private GameVideo? _video;
	private GameStartup? _startup;
	private GameIdlePower? _idlePower;
	private CanvasLayer? _uiLayer;
	private bool? _canvasLeanSetting;
	private bool _uiAttached;

	/// <summary>Optional OS-specific platform glue attached by child nodes in <c>AndroidGame.tscn</c>.</summary>
	internal IGamePlatformHost? PlatformHost { get; set; }

	/// <summary>Boot the guest with the window. Off opens the window and mounts assets only.</summary>
	public bool StartGuest { get; set; } = true;

	/// <summary>The live session, once <see cref="_Ready"/> has run.</summary>
	public GameSession? Session => _session;

	/// <summary>Whether the title UI node has attached.</summary>
	public bool HasUi => _ui is not null;

	/// <summary>Whether any title UI node (including titles without an <see cref="IGameTitleUi"/> wrapper) is live.</summary>
	public bool HasActiveUi => _uiNode is not null && IsInstanceValid(_uiNode);

	/// <summary>True once the front end, a title screen, the world, or an error owns the display.</summary>
	private bool GameHasScreen =>
		_ui?.IsRevealed == true || Engine_TitleGame.Active.Input.TitleScreenUp ||
		_world?.Entities is { ReadyForRelease: true } || _stoppedShown;

	/// <summary>Forces a live reload of runtime window/quality settings (e.g. from in-game Options).</summary>
	public void ReloadSettingsNow() => ReloadWindowSettingsFromConfig();

	/// <summary>Returns the title UI's <c>UiLayer</c> once mounted; null until ready.</summary>
	public CanvasLayer? GetUiLayer()
	{
		if (_uiLayer is not null && IsInstanceValid(_uiLayer))
		{
			return _uiLayer;
		}
		return _uiLayer = _uiNode is not null && IsInstanceValid(_uiNode)
			? _uiNode.GetNodeOrNull<CanvasLayer>("UiLayer")
			: null;
	}

	/// <summary>Reveals the armed title, main menu or in-game UI; title state zero is valid when input-ready.</summary>
	public static bool ShouldRevealFrontEnd(
		bool found, Engine_UiModel.FrontEndScreen screen, bool guiUp, bool canPressA, bool hasInGameUi) =>
		hasInGameUi ||
		(found && guiUp && (screen == Engine_UiModel.FrontEndScreen.MainMenu ||
			(screen == Engine_UiModel.FrontEndScreen.Title && canPressA)));

	/// <summary>Whether UI already on screen stays up until both frontend GUI and in-game UI are gone.</summary>
	public static bool FrontEndStaysRevealed(bool revealed, bool guiUp, bool hasInGameUi) =>
		revealed && (guiUp || hasInGameUi);

	/// <summary>Describes observed frontend readiness for diagnostics without synthesizing any guest action.</summary>
	public static string DescribeFrontEndStatus(
		bool found, Engine_UiModel.FrontEndScreen screen, bool guiUp, bool canPressA)
	{
		if (!found || screen == Engine_UiModel.FrontEndScreen.None)
			return "waiting for native frontend";
		if (!guiUp)
			return "waiting for native frontend GUI";
		if (screen == Engine_UiModel.FrontEndScreen.MainMenu)
			return "main menu — select Load Game with the controller";
		return canPressA ? "title — press controller A" : "waiting for native title input readiness";
	}

	private bool _windowFocused = true;
	private int _appliedMaxFps = -1;

	public override void _Notification(int what)
	{
		if (what == NotificationWMWindowFocusIn || what == NotificationApplicationFocusIn)
		{
			_windowFocused = true;
		}
		else if (what == NotificationWMWindowFocusOut || what == NotificationApplicationFocusOut)
		{
			_windowFocused = false;
			if (DisplayServer.GetName() != "headless" && Input.MouseMode == Input.MouseModeEnum.Captured)
			{
				Input.MouseMode = Input.MouseModeEnum.Visible;
			}
		}
	}

	private void SetMaxFps(int fps)
	{
		if (_appliedMaxFps == fps)
		{
			return;
		}

		_appliedMaxFps = fps;
		Engine.MaxFps = fps;
	}

	/// <summary>
	/// The window's ground while the game is up: what shows where neither a world nor any screen is drawn. Both
	/// guests hand over between their screens with nothing stated for a frame or more: Fable 3's Startup closes
	/// the splash (`sub_82534198` sets F+0x264, TU3 0x823197F4 / disc 0x82312E90), waits for F's own teardown
	/// (F+0x265, TU3 0x823197FC / disc 0x82312E98), ends (S+0x44 = 1, TU3 0x82319A24 / disc 0x82313094) and only
	/// then builds the game component (TU3 0x82319A9C / disc 0x82313108) whose activation creates the kind-1
	/// loading screen (`CGUIGameComponent_p_vf1` `bl sub_8230C120` TU3 0x82534A70 / disc `bl sub_82307750`
	/// 0x8250F130), which then rises from cover 0. Black, as that loading screen's own cover-0 frames are drawn
	/// (Engine_UiLoadingArt.BackdropAlpha); never Godot's project grey, which is no guest's colour.
	/// </summary>
	public static readonly Color Ground = Colors.Black;

	public override void _Ready()
	{
		_current = this;
		RenderingServer.SetDefaultClearColor(Ground);
		_windowFocused = GetWindow()?.HasFocus() ?? true;
		ProcessPriority = -100;
		Refii.Launcher.Core.CrashReporting.Install();
		Engine_TitleGame.EnsureInstalled();

		if (PlatformHost is { StartupFailure.Length: > 0 } failedHost)
		{
			AddChild(new GamePerfOverlay { Name = "GamePerfOverlay" });
			AddChild(new GameDevMenu { Name = "GameDevMenu" });
			PlatformHost.AttachOverlays(this);
			ShowStopped(failedHost.StartupFailure);
			return;
		}

		// EVERY SETTING GOES TO THE MAIN WINDOW, through DisplayServer rather than Window
		// properties — this node no longer owns a window of its own.
		const int Main = (int)DisplayServer.MainWindowId;
		bool managesNativeWindow = PlatformHost?.ManagesNativeWindow == true;

		// refii.toml owns the window, as it does for the other renderers.
		GameWindowSettings settings = GameWindowSettings.Load();
		GD.Print($"[game] window: {settings}");

		Window root = GetTree().Root;
		Vector2I initialWindowSize;
		if (!managesNativeWindow)
		{
			DisplayServer.WindowSetTitle(Engine_Title.Active.RemakeName, Main);
			Engine_TitleIcon.Apply();
			Vector2I screen = ApplyWindowShape(root, settings);
			DisplayServer.WindowMoveToForeground(Main);
			initialWindowSize = settings.Fullscreen && screen.Y > settings.Size.Y ? screen : root.Size;
		}
		else
		{
			initialWindowSize = root.Size;
			if (initialWindowSize.X > 0 && initialWindowSize.Y > 0)
			{
				Refii.Textures.Engine_TexSemantic.UpdateUiMaxEdgeForResolution(initialWindowSize.X, initialWindowSize.Y);
			}
		}

		// THE FRAME CAP IS THE DRAWING RATE, NOT THE SIM. `GameSession` advances the guest on
		// its own fixed step with a catch-up ceiling, so capping frames here changes how often
		// the world is DRAWN and nothing about how often it is simulated.
		SetMaxFps(settings.MaxFps);
		Refii.Level.Engine_TreeSwayFar.Apply();

		// 3D SCALING LEAVES THE UI ALONE. Godot renders the 3D world at this fraction and
		// upscales it into a full-resolution frame, so the HUD, the books and every glyph stay
		// native — which is the whole reason to prefer this over resizing the window.
		Viewport view = GetViewport();
		Engine_RenderStats.Track(view);
		_windowSettings = settings;
		ApplyViewportQualityAndVsync(root, view, settings, initialWindowSize, scheduleMailboxSettle: true);
		_onRootSizeChanged = () =>
		{
			if (IsInstanceValid(root) && IsInstanceValid(view))
			{
				SyncViewportQuality(root, view);
			}
		};
		root.SizeChanged += _onRootSizeChanged;
		_onConfigChanged = (key, _) =>
		{
			if (IsRelevantWindowConfigKey(key))
			{
				CallDeferred(MethodName.ReloadWindowSettingsFromConfig);
			}
		};
		Engine_RefiiConfig.OnConfigChanged += _onConfigChanged;

		// Godot renders this window; the guest never draws into it.
		IGamePlatformHost? platform = PlatformHost;
		bool useStartup = platform?.UseStartupOverlay == true;
		_session = new GameSession
		{
			Name = "GameSession",
			StartGuest = StartGuest,
			GameDirectory = platform?.GameDirectoryOverride ?? string.Empty,
			AsyncGuestThread = platform?.AsyncGuestThread ?? false,
			SkipShaderWarmupRelease = useStartup,
			ExtraGuestArgs = platform?.ExtraGuestArgs ?? System.Array.Empty<string>(),
			BeforeGuestInitialize = platform is null ? null : platform.BeforeGuestInitialize,
			OnGuestBootStarted = platform is null ? null : platform.OnGuestBootStarted,
			DeferFrontEndAttach = useStartup ? () => _startup is { HoldsFrontEnd: true } : null,
		};
		AddChild(_session);

		// Beside the session, not inside it: the guest's audio worker stalls if nothing drains
		// its output, so this must be up for the whole life of the session.
		AddChild(new GameAudio { Name = "GameAudio" });

		_video = new GameVideo { Name = "GameVideo" };

		if (useStartup)
		{
			AddChild(_video);
			Refii.Models.Engine_ShaderWarmup.BeginStartupScreen(this, "Loading Albion...");
			_startup = new GameStartup
			{
				Name = "GameStartup",
				Video = _video,
				Finished = () => GameHasScreen,
				InWorld = () => _world is not null,
				FrontEndPending = () => _session is { IsGuestInitialized: true } && !_uiAttached,
			};
			AddChild(_startup);
			_startup.AttachSession(_session);
		}
		else
		{
			// Alongside the session, not inside it: the UI stands up from the shipped assets and
			// needs no running guest, so a failed boot still shows a screen.
			AttachTitleUi();

			// The world, drawn through the guest's camera. Added before the video so the video
			// composes over it.
			AddChild(_world = new GameWorld { Name = "GameWorld" });

			// Above the UI: the startup logos play over everything.
			AddChild(_video);
		}

		// Last, so it draws over the video too. Hidden until F5 or `perf_overlay = true`.
		AddChild(new GamePerfOverlay { Name = "GamePerfOverlay" });
		AddChild(new GameFpsCounter { Name = "GameFpsCounter" });
		_idlePower = new GameIdlePower
		{
			Name = "GameIdlePower",
			ScreenMinutes = Engine_RefiiConfig.Int(
				Engine_RefiiConfig.Read(out _), GameIdlePower.ScreenMinutesKey, GameIdlePower.DefaultScreenMinutes),
			FrameCapChanged = UpdateEffectiveMaxFps,
			PauseNow = PauseIfIdleInWorld,
		};
		AddChild(_idlePower);

		// F6: the dev menu — the full diagnostic view behind F5's spot check.
		AddChild(new GameDevMenu { Name = "GameDevMenu" });

		// Discord: what the player is playing and the level they are in (desktop builds).
		if (!Engine_Platform.IsMobileOs)
		{
			AddChild(new GamePresence { Name = "GamePresence" });
		}

		// Video over UI: a movie covers the front end and hands it back when it ends.
		_video.MovieStarted += _ =>
		{
			_movieConcealPending = true;
			_movieConcealWaited = 0;
			ResolveMovieConceal();
		};

		_session.Stopped += OnSessionStopped;
		platform?.AttachOverlays(this);

		if (!managesNativeWindow)
		{
			GetTree().Root.CloseRequested += () =>
			{
				GD.Print("[window] close_requested from the window manager");
				GetTree().Quit();
			};
		}
	}

	private void AttachTitleUi()
	{
		if (_uiAttached)
		{
			return;
		}

		_uiAttached = true;
		_uiNode = Engine_TitleGame.Active.CreateUi();
		if (_uiNode is not null)
		{
			AddChild(_uiNode);
			_ui = _uiNode as IGameTitleUi;
			if (_ui is not null && _video is not null)
			{
				_ui.Video = _video;
			}
		}
	}

	private bool _movieConcealPending;
	private int _movieConcealWaited;

	/// <summary>Frames a conceal decision waits for a live player's rect before taking the default.</summary>
	private const int MovieRectWaitFrames = 30;

	/// <summary>
	/// Conceals the UI under a movie the guest stated FULLSCREEN — decided once per movie, and
	/// only once the guest has stated the rect.
	/// </summary>
	/// <remarks>
	/// The guest states the rect in a second call after the open (`sub_82A41E30`), so it may
	/// not be known on the frame the movie starts; an ability preview states its own small
	/// frame and must not conceal. The video's EmbedOrdinal is checked as well as the slot map:
	/// `PlayEmbedded` sets it before the signal fires, where the slot registration once lost
	/// the race and a preview concealed the whole UI viewport for the rest of the session.
	/// Every successful open is followed by a statement; the wait is bounded for one that is
	/// not, and says so.
	/// </remarks>
	private void ResolveMovieConceal()
	{
		if (!_movieConcealPending || _ui is null || _video is null)
		{
			return;
		}

		if (!_video.IsPlaying || _video.EmbedOrdinal >= 0 || _ui.HasEmbeddedMovie)
		{
			_movieConcealPending = false;
			return;
		}

		bool? fullscreen = _video.StatedFullscreenIfKnown();
		if (fullscreen is null)
		{
			if (++_movieConcealWaited < MovieRectWaitFrames)
			{
				return;
			}

			GD.Print($"[game-video] the guest has a live movie player and stated no rect for it " +
				$"in {MovieRectWaitFrames} frames — treating the movie as fullscreen");
		}

		_movieConcealPending = false;
		if (fullscreen ?? true)
		{
			_ui.Conceal("a full-screen movie started over it");
		}
	}

	/// <summary>Diff mask between two applied viewport/shadow/HDR snapshots. Pure.</summary>
	public readonly record struct ViewportQualityChangeMask(
		bool SunShadowAtlasChanged,
		bool SunShadowFilterChanged,
		bool AnisotropicChanged,
		bool DebandingChanged,
		bool FsrSharpnessChanged,
		bool HdrChanged,
		bool VsyncChanged);

	/// <summary>Snapshot of viewport/shadow/HDR settings last pushed to Godot's RenderingServer/DisplayServer.</summary>
	public readonly record struct AppliedViewportState(
		int SunShadowMap,
		int SunShadowFilter,
		int Anisotropic,
		bool Debanding,
		float FsrSharpness,
		bool Hdr,
		float HdrReferenceNits,
		float HdrPeakNits,
		DisplayServer.VSyncMode VsyncMode);

	/// <summary>Computes which RenderingServer/DisplayServer state actually changed since <paramref name="previous"/>. Pure.</summary>
	public static ViewportQualityChangeMask ComputeViewportChangeMask(
		in AppliedViewportState? previous,
		in AppliedViewportState next)
	{
		if (previous is not { } prev)
		{
			return new ViewportQualityChangeMask(
				SunShadowAtlasChanged: true,
				SunShadowFilterChanged: true,
				AnisotropicChanged: true,
				DebandingChanged: true,
				FsrSharpnessChanged: true,
				HdrChanged: true,
				VsyncChanged: true);
		}

		return new ViewportQualityChangeMask(
			SunShadowAtlasChanged: prev.SunShadowMap != next.SunShadowMap,
			SunShadowFilterChanged: prev.SunShadowFilter != next.SunShadowFilter,
			AnisotropicChanged: prev.Anisotropic != next.Anisotropic,
			DebandingChanged: prev.Debanding != next.Debanding,
			FsrSharpnessChanged: System.MathF.Abs(prev.FsrSharpness - next.FsrSharpness) > 1e-4f,
			HdrChanged: prev.Hdr != next.Hdr ||
				System.MathF.Abs(prev.HdrReferenceNits - next.HdrReferenceNits) > 0.5f ||
				System.MathF.Abs(prev.HdrPeakNits - next.HdrPeakNits) > 0.5f,
			VsyncChanged: prev.VsyncMode != next.VsyncMode);
	}

	private Window? _hdrWindow;
	private Window.OutputMaxLinearValueChangedEventHandler? _hdrChangedHandler;
	private AppliedViewportState? _appliedViewportState;

	/// <summary>
	/// `hdr_output`: requests HDR on the main window, and keeps the post-FX ceiling on the
	/// window's headroom, which moves when the window changes screens or the OS setting changes.
	/// The luminances are only set when the player gave one; -1 leaves them to the OS.
	/// </summary>
	private void ApplyHdr(Window root, GameWindowSettings settings)
	{
		const int Main = (int)DisplayServer.MainWindowId;
		if (!settings.Hdr)
		{
			Refii.Lighting.Engine_PostFxParams.OutputHeadroom = 1.0f;
			if (_hdrWindow is not null && IsInstanceValid(_hdrWindow) && _hdrChangedHandler is not null)
			{
				_hdrWindow.OutputMaxLinearValueChanged -= _hdrChangedHandler;
			}
			_hdrWindow = null;
			_hdrChangedHandler = null;
			if (DisplayServer.HasFeature(DisplayServer.Feature.HdrOutput) && root.HdrOutputRequested)
			{
				root.HdrOutputRequested = false;
			}
			Refii.Lighting.Engine_PostFxParams.EmissionBoost = 1.0f;
			try
			{
				RenderingServer.GlobalShaderParameterSet("fable_emission_boost", 1.0f);
			}
			catch
			{
			}
			return;
		}

		if (!DisplayServer.HasFeature(DisplayServer.Feature.HdrOutput))
		{
			Refii.Lighting.Engine_PostFxParams.OutputHeadroom = 1.0f;
			GD.Print("[game] hdr: this display server has no HDR output; drawing SDR");
			return;
		}

		if (settings.HdrReferenceNits > 0f)
		{
			DisplayServer.WindowSetHdrOutputReferenceLuminance(settings.HdrReferenceNits, Main);
		}

		if (settings.HdrPeakNits > 0f)
		{
			DisplayServer.WindowSetHdrOutputMaxLuminance(settings.HdrPeakNits, Main);
		}

		if (!root.HdrOutputRequested)
		{
			root.HdrOutputRequested = true;
		}
		if (_hdrWindow is not null && IsInstanceValid(_hdrWindow) && _hdrChangedHandler is not null)
		{
			_hdrWindow.OutputMaxLinearValueChanged -= _hdrChangedHandler;
		}
		_hdrWindow = root;
		_hdrChangedHandler = _ => FollowHeadroom(root, settings);
		root.OutputMaxLinearValueChanged += _hdrChangedHandler;
		FollowHeadroom(root, settings);
	}

	private static void FollowHeadroom(Window root, GameWindowSettings settings)
	{
		const int Main = (int)DisplayServer.MainWindowId;
		float headroom = Mathf.Max(root.GetOutputMaxLinearValue(), 1.0f);
		Refii.Lighting.Engine_PostFxParams.OutputHeadroom = headroom;
		bool wantHdr2D = GameWindowSettings.ResolveEffectiveHdr2D(settings.Hdr2D, settings.Hdr, headroom);
		if (root.UseHdr2D != wantHdr2D)
		{
			root.UseHdr2D = wantHdr2D;
		}
		bool hdrActive = DisplayServer.WindowIsHdrOutputEnabled(Main) && headroom > 1.001f;
		float boost = hdrActive ? Refii.Lighting.Engine_PostFxModel.ComputeEmissionBoost(headroom) : 1.0f;
		Refii.Lighting.Engine_PostFxParams.EmissionBoost = boost;

		try
		{
			RenderingServer.GlobalShaderParameterSet("fable_emission_boost", boost);
		}
		catch
		{
		}

		bool wcgScRgb = Refii.Lighting.Engine_PostFxParams.HdrWcgScRgb;
		string wcgMode = Refii.Lighting.Engine_PostFxParams.HdrWcgScRgbMode;
		GD.Print(hdrActive
			? $"[game] hdr: on, white {DisplayServer.WindowGetHdrOutputCurrentReferenceLuminance(Main):0} nits, " +
				$"peak {DisplayServer.WindowGetHdrOutputCurrentMaxLuminance(Main):0} nits, headroom {headroom:0.00}x, emission boost {boost:0.00}x, " +
				$"scrgb-wcg={(wcgScRgb ? "on" : "off")} ({wcgMode})"
			: "[game] hdr: requested, but HDR output is not active (screen is SDR, or rendering driver does not support HDR output on this platform)");
	}

	/// <summary>
	/// A second after mailbox was asked for: where the driver fell back to plain vsync, asks for
	/// adaptive instead, and logs what the swap chain settled on.
	/// </summary>
	private void SettleVsync()
	{
		int window = (int)DisplayServer.MainWindowId;
		DisplayServer.VSyncMode settled = DisplayServer.WindowGetVsyncMode(window);
		if (settled == DisplayServer.VSyncMode.Mailbox)
		{
			return;
		}

		if (settled == DisplayServer.VSyncMode.Enabled && !_triedAdaptive)
		{
			_triedAdaptive = true;
			DisplayServer.WindowSetVsyncMode(DisplayServer.VSyncMode.Adaptive, window);
			GetTree().CreateTimer(1.0).Timeout += SettleVsync;
			return;
		}

		GD.Print($"[game] vsync: mailbox is not available on this driver; using {settled.ToString().ToLowerInvariant()}" +
			(settled == DisplayServer.VSyncMode.Enabled ? " (adaptive is not available either)" : string.Empty));
	}

	private bool _triedAdaptive;

	private uint _frontEndCheckGuestFrame;

	/// <summary>Returns true when world-only per-frame helper ticks should run. Pure.</summary>
	public static bool ShouldRunWorldTicks(bool hasActiveWorld) => hasActiveWorld;

	public override void _Process(double delta)
	{
		using var _framePhase = Refii.Core.Engine_FramePhases.Measure("gamewindow");
		PlatformHost?.OnWindowProcess(delta);
		UpdateEffectiveMaxFps();
		SyncRoot3DQualityWithWorldState();
		if (ShouldRunWorldTicks(GameWorld.HasActiveWorld))
		{
			Refii.Level.Engine_PropFarShading.Tick(this);
			Refii.Level.Engine_TreeCards.Tick(this);
			Refii.Entities.Engine_CharacterLevers.Tick(this);
			Refii.Entities.Engine_EntityPropLevers.Tick();
		}

		// The guest frame is sampled at frame start by Engine_FrameStartNode (int.MinValue);
		// on a new guest frame the entity walk runs on its worker while the UI and the world
		// process, and GameEntities takes it later in this same frame.
		if (Refii.Core.Engine_GuestFrame.Frame == 0u)
		{
			HostBridge.SampleGuestFrame();
		}
		if (PlatformHost?.UseStartupOverlay == true && _session is { IsGuestInitialized: true })
		{
			if (!_uiAttached && _startup is not { HoldsFrontEnd: true })
			{
				AttachTitleUi();
			}
			if (_world is null && GetCachedInGame())
			{
				AddChild(_world = new GameWorld { Name = "GameWorld" });
			}
			else if (_world is null && _session.AsyncGuestThread && !HostBridge.IsInGame)
			{
				// Until the world stands, this is the look at whether the guest is loading one, and there is
				// none outside the game: an ask from the front end must not wait for a world that never comes.
				// Read afresh, because the flag above is kept for a guest frame and a load may pass none.
				HostBridge.NoteWorldLook(true);
			}
		}
		TraceFrontEnd();
		StepShots();
		ResolveMovieConceal();

		if (_ui is null || _video is null || _video.IsPlaying)
		{
			return;
		}

		if (HostBridge.TryGetAbiVersion() is null)
		{
			return;
		}

		uint guestFrame = Refii.Core.Engine_GuestFrame.Frame;
		if (guestFrame != 0u && guestFrame == _frontEndCheckGuestFrame)
		{
			return;
		}
		_frontEndCheckGuestFrame = guestFrame;

		bool useStartup = PlatformHost?.UseStartupOverlay == true;
		Engine_UiModel.FrontEndScreen screen = Engine_UiModel.FrontEndScreen.None;
		bool found = useStartup && HostBridge.TryGetFrontEnd(out screen, out _, out _);
		bool canPressA = Engine_TitleGame.Active.FrontEndTitleReady;
		bool guiUp = GetCachedFrontEndGuiUp();

		if (_ui.IsRevealed)
		{
			if (!FrontEndStaysRevealed(_ui.IsRevealed, guiUp, _ui.HasInGameUi))
			{
				GD.Print("[game-ui] the guest has no live UI; hiding the layer");
				_ui.Conceal("the guest has no live UI left");
			}

			return;
		}

		if (useStartup
			? ShouldRevealFrontEnd(found, screen, guiUp, canPressA, _ui.HasInGameUi)
			: (HostBridge.FrontEndState() != 0 || _ui.HasInGameUi))
		{
			_ui.Reveal();
		}
	}

	/// <summary>
	/// Writes periodic screenshots of the real window when <c>REFII_SHOT_DIR</c> asks for it.
	/// Interval is <c>REFII_SHOT_EVERY</c> in frames (default 600, ~10s at 60fps).
	/// </summary>
	private void StepShots()
	{
		if (_shotDirectory is null)
		{
			_shotDirectory = OS.GetEnvironment("REFII_SHOT_DIR");
			if (_shotDirectory.Length == 0)
			{
				return;
			}

			if (int.TryParse(OS.GetEnvironment("REFII_SHOT_EVERY"), out int every) && every > 0)
			{
				_shotEvery = every;
			}

			DirAccess.MakeDirRecursiveAbsolute(_shotDirectory);
			GD.Print($"[game-shot] writing a shot every {_shotEvery} frames to {_shotDirectory}");
		}

		if (_shotDirectory.Length == 0 || ++_shotFrames % _shotEvery != 0)
		{
			return;
		}

		// Never during a movie: the frame covers everything and says nothing about what Godot
		// rendered.
		if (_video is { IsPlaying: true })
		{
			// Try again next frame rather than waiting out another whole interval.
			--_shotFrames;
			return;
		}

		// The ROOT viewport's texture. This used to be a separate Window with a viewport of its
		// own; the game now occupies the main window, so the root is what the player sees.
		Image image = GetViewport().GetTexture().GetImage();
		if (GetWindow() is not { } win || !win.UseHdr2D || win.GetOutputMaxLinearValue() <= 1.001f)
		{
			if (image.GetFormat() is Image.Format.Rgbah or Image.Format.Rgbaf or Image.Format.Rgba8)
			{
				image.LinearToSrgb();
			}
		}

		string path = $"{_shotDirectory}/shot_{_shotFrames:D6}.png";
		GD.Print(image.SavePng(path) == Error.Ok
			? $"[game-shot] {path} (frontEnd={HostBridge.FrontEndGuiIsUp} inGame={HostBridge.IsInGame})"
			: $"[game-shot] could not write {path}");
	}

	private uint _cachedSessionFlagsFrame;
	private bool _cachedInGame;
	private bool _cachedFrontEndGuiUp;

	private void RefreshSessionFlagsIfNeeded()
	{
		uint frame = Refii.Core.Engine_GuestFrame.Frame;
		if (frame == 0u || frame != _cachedSessionFlagsFrame)
		{
			_cachedInGame = HostBridge.IsInGame;
			_cachedFrontEndGuiUp = HostBridge.FrontEndGuiIsUp;
			_cachedSessionFlagsFrame = frame;
		}
	}

	private bool GetCachedInGame()
	{
		RefreshSessionFlagsIfNeeded();
		return _cachedInGame;
	}

	private bool GetCachedFrontEndGuiUp()
	{
		RefreshSessionFlagsIfNeeded();
		return _cachedFrontEndGuiUp;
	}

	private string? _shotDirectory;

	private int _shotEvery = 600;

	private int _shotFrames;

	/// <summary>
	/// Reports the guest crossing into the game, and the fence its level load waits on —
	/// CmdLevelChange_Update's gates are silent, so a stalled load looks like an idle guest.
	/// </summary>
	private void TraceLevelLoad()
	{
		if (HostBridge.TryGetAbiVersion() is null)
		{
			return;
		}

		bool inGame = GetCachedInGame();
		if (inGame != _wasInGame)
		{
			_wasInGame = inGame;
			_loadTraceSettled = false;
			GD.Print($"[guest-game] byte_83496A5E={(inGame ? 1 : 0)} — the guest says it is " +
				$"{(inGame ? "IN GAME" : "out of the game")}");
		}

		if (_loadTraceSettled)
		{
			return;
		}

		// Every 60th tick: this is a poll, and the interesting thing is whether it MOVES.
		if (++_fenceTicks % 60 != 0)
		{
			return;
		}

		// Not gated on the in-game flag: it is set at 0x82311648, after the level change is
		// queued at 0x823115D0, so gating on it would hide the fence during the wait.
		if (HostBridge.GetRenderFence() is not { } fence)
		{
			return;
		}

		// Change-gated on a signature that quantises the values which legitimately jitter
		// (the fence's submitted counter), so only a real state change re-reports.
		var loading = HostBridge.GetLoadingScreen();
		string loadingKey = loading is { } ls
			? $"{ls.Manager:X8}/{ls.Screen:X8}/{ls.Fade:F1}/{ls.Requested}/{ls.Done}"
			: "none";
		var streams = HostBridge.GetSceneStreams();
		string ringKey = string.Empty;
		foreach (HostBridge.SceneStream s in streams)
		{
			ringKey += $"{s.WriteCursor:X}:{s.ReaderConsumed:X};";
		}
		HostBridge.InitMarkers markers = HostBridge.GetInitMarkers();

		// Sim time and submitted climb every second in steady gameplay: include them only while
		// out of game or while a level load or loading screen is active so steady gameplay does
		// not re-log every 60 frames.
		HostBridge.GameLoopPacer pacer = HostBridge.GetGameLoopPacer();
		bool steadyInGame = inGame && !fence.BlocksLevelLoad && !fence.Busy && loadingKey == "none";
		if (steadyInGame && (!pacer.Known || !pacer.WorldGate || pacer.GuiRegisteredPlayers > 0) && HostBridge.WorldIsReady())
		{
			_loadTraceSettled = true;
		}
		string fenceProgress = steadyInGame ? "steady" : $"{fence.Submitted:F1}";
		string simProgress = steadyInGame ? "steady" : $"{(int)pacer.SimTime}";
		string signature = $"{fence.Busy}/{fence.BlocksLevelLoad}/{fenceProgress}|{loadingKey}|{ringKey}|" +
			$"{markers.GdbManager:X8}/{markers.InGame}/{markers.GameMode:X8}/{markers.FrontEndMode:X8}|" +
			$"{pacer.Known}/{simProgress}/{pacer.SimulationGate}/{pacer.WorldGate}";
		if (signature == _lastLoadTrace)
		{
			return;
		}
		_lastLoadTrace = signature;

		// +176 is a render deadline barrier (writers: the ctor and sub_82388B48); it standing
		// still while submitted climbs past it is the resting state, not a stall. The busy
		// byte carries no state of its own, so the holder is the part worth reading.
		GD.Print($"[guest-fence] mgr=0x{fence.Manager:X8} preloading={fence.Busy} " +
			$"holder={fence.Holder} " +
			$"(submitted={fence.Submitted:F2} deadline={fence.Deadline:F2}) " +
			$"{(fence.BlocksLevelLoad ? "BLOCKS the level load" : "clear")}");

		// The loading screen's take-down handshake: the game thread's one unbounded wait sits
		// on this, and only the render thread's fade tick releases it.
		if (loading is { } lsValue)
		{
			// `obj != 0` only means a loading screen is wanted; the art names which one.
			string art = HostBridge.GetLoadingScreenArt() is { } picked
				? $" type={picked.Type} art='{picked.Name}' body=0x{picked.Body:X8}"
				: " art=UNREADABLE";

			GD.Print($"[guest-loadscreen] mgr=0x{lsValue.Manager:X8} obj=0x{lsValue.Screen:X8} " +
				$"fade={lsValue.Fade} requested={lsValue.Requested} done={lsValue.Done}" +
				$"{art} worldReady={HostBridge.WorldIsReady()}");
		}

		// `WouldBlock` is sub_8222ABE0's own condition for the 4-byte reserve it makes twice
		// per message.
		foreach (HostBridge.SceneStream stream in streams)
		{
			GD.Print($"[guest-ring] obj=0x{stream.Object:X8} cap=0x{stream.Capacity:X} " +
				$"write=0x{stream.WriteCursor:X} consumed=0x{stream.WriteConsumed:X} " +
				$"reader=0x{stream.ReaderConsumed:X} lastRead=0x{stream.LastRead:X}" +
				$"{(stream.WouldBlock(4u) ? "  WOULD BLOCK" : string.Empty)}");
		}

		// Whether the guest is ticking at all. `sim` is `game+0x110`, rewritten every game-loop
		// iteration including the ones where no tick is due, so a sim time standing still is a
		// blocked tick thread, not a paced one. `inFlight` is presented minus completed, read
		// from the record the frame-sync index names; it is the term `sub_82B6FCE8` adds to the
		// render deadline, and while it grows the command-stream drain burns a full present
		// period per call holding the global GPU-access lock.
		if (pacer.Known)
		{
			GD.Print($"[guest-pacer] game=0x{pacer.Game:X8} sim={pacer.SimTime:F2}s " +
				$"gates sim={pacer.SimulationGate} world={pacer.WorldGate} quit={pacer.QuitByte} " +
				$"| presented={pacer.Presented} completed={pacer.Completed} " +
				$"inFlight={pacer.InFlight} slot={pacer.SyncSlot} lock={pacer.ReaderLock} " +
				$"| timebase epoch={pacer.TimebaseEpoch:F0} hz={pacer.TimebaseTicksPerSecond:F0} " +
				$"| gui players={pacer.GuiRegisteredPlayers} update={pacer.GuiUpdateEnabled} " +
				$"window={pacer.GuiDoStringWindow} hudT={pacer.HudPresentationTime:F0} " +
				$"screenT={pacer.ScreenPresentationTime:F0}");

			// No registered player means no Gameface update at all. Posted through the guest's
			// own routine (sub_82371860), once per sample while the count stays 0.
			//
			// IN GAME ONLY. `game+0x105` stays set through the game holder's shutdown, and the
			// GUI it counts players on is the one `dword_83496B08` names — which by then is the
			// front end's, freshly constructed with no players. Registering one there is not a
			// thing the guest ever does; `byte_83496A5E` is the guest's own statement that the
			// in-game GUI exists. Also wait until level load has finished before registering.
			if (ShouldRequestPlayerRegistration(
				pacer.WorldGate, HostBridge.IsInGame, loading is not null, fence.BlocksLevelLoad,
				pacer.GuiRegisteredPlayers, pacer.GuiUpdateEnabled))
			{
				GD.Print("[guest-pacer] the in-game GUI reports 0 registered players — asking the " +
					"guest to register the first one (sub_82371860)");
				HostBridge.PostFrontEndAction("RegisterPlayer");
			}
		}

		// How far into starting a game the guest has got: Game_InitDatabases says nothing
		// until its last statement.
		GD.Print($"[guest-init] gdbManager=0x{markers.GdbManager:X8} inGame={markers.InGame} " +
			$"gameMode=0x{markers.GameMode:X8} frontEndMode=0x{markers.FrontEndMode:X8}");
	}

	internal static bool ShouldRequestPlayerRegistration(
		bool worldGate,
		bool isInGame,
		bool hasLoadingScreen,
		bool blocksLevelLoad,
		uint registeredPlayers,
		uint guiUpdateEnabled) =>
		worldGate && isInGame && !hasLoadingScreen && !blocksLevelLoad &&
		registeredPlayers == 0 && guiUpdateEnabled != 0;

	private bool _wasInGame;
	private bool _loadTraceSettled;
	private int _fenceTicks;
	private string _lastLoadTrace = string.Empty;

	private ulong _traceFrontEndGuestFrame = ulong.MaxValue;

	private void TraceFrontEnd()
	{
		if (HostBridge.TryGetAbiVersion() is null)
		{
			return;
		}

		ulong gf = Refii.Core.Engine_GuestFrame.Frame;
		if (!Refii.Core.Engine_GuestFrame.Changed && gf == _traceFrontEndGuestFrame)
		{
			return;
		}

		_traceFrontEndGuestFrame = gf;
		TraceLevelLoad();

		bool up = HostBridge.TryGetFrontEnd(out Engine_UiModel.FrontEndScreen screen,
			out uint state, out uint cursor);
		bool canPressA = Engine_TitleGame.Active.FrontEndTitleReady;

		// Every frame, up or not: with the front end gone the screen is None and FollowGuest takes
		// the built front end down.
		_ui?.FollowGuest(screen);

		var now = (up, screen, state, canPressA, cursor);
		if (now == _lastFrontEnd)
		{
			return;
		}

		_lastFrontEnd = now;
		GD.Print(!up
			? "[guest-ui] no front end"
			: $"[guest-ui] {screen} state={state}" +
				(screen == Engine_UiModel.FrontEndScreen.Title ? $" canPressA={canPressA}" : $" cursor={cursor}"));
	}

	private (bool, Engine_UiModel.FrontEndScreen, uint, bool, uint) _lastFrontEnd;

	private static readonly System.Collections.Generic.HashSet<string> RelevantWindowConfigKeys =
		new(System.StringComparer.OrdinalIgnoreCase)
		{
			"graphics_preset",
			"display_resolution",
			"window_width",
			"window_height",
			"video_mode_width",
			"video_mode_height",
			"fullscreen",
			"borderless",
			"monitor",
			"vsync",
			"vsync_mode",
			"max_fps",
			"unfocused_max_fps",
			"draw_latency_ticks",
			"mesh_lod_pixels",
			GameWindowSettings.SunShadowMapKey,
			"sun_shadow_filter",
			"placed_light_shadows",
			"render_scale_percent",
			"msaa",
			"render_scaler",
			"fsr_quality",
			"fsr_sharpness",
			"texture_mipmap_bias",
			"screen_space_aa",
			"taa",
			"anisotropic_filtering",
			"debanding",
			"hdr_output",
			"hdr_reference_nits",
			"hdr_peak_nits",
			"hdr_2d",
			Refii.Ui.Engine_CanvasLean.Key,
			GameIdlePower.ScreenMinutesKey,
			GameCanvasResolution.Key,
			Refii.AndroidRuntime.AndroidGraphicsPresets.ScreenScaleKey,
			Refii.Models.Engine_MobileOpaqueOrder.FrontToBackKey,
		};

	private static bool IsRelevantWindowConfigKey(string key) =>
		string.IsNullOrEmpty(key) || RelevantWindowConfigKeys.Contains(key);

	private GameWindowSettings _windowSettings;
	private System.Action? _onRootSizeChanged;
	private System.Action<string, string>? _onConfigChanged;

	/// <summary>
	/// Resolves the desired <see cref="DisplayServer.VSyncMode"/> from <paramref name="settings"/>
	/// and the active rendering driver. Explicitly honours <see cref="DisplayServer.VSyncMode.Disabled"/>
	/// whenever <c>!settings.Vsync</c> (<c>vsync_mode = "off"</c>) on both Vulkan and D3D12.
	/// </summary>
	public static DisplayServer.VSyncMode ResolveVsyncMode(GameWindowSettings settings, bool isD3d12) =>
		!settings.Vsync
			? DisplayServer.VSyncMode.Disabled
			: settings.VsyncMode switch
			{
				"on" => DisplayServer.VSyncMode.Enabled,
				"adaptive" => isD3d12 ? DisplayServer.VSyncMode.Enabled : DisplayServer.VSyncMode.Adaptive,
				_ => isD3d12 ? DisplayServer.VSyncMode.Enabled : DisplayServer.VSyncMode.Mailbox,
			};

	private void ApplyViewportQualityAndVsync(
		Window root,
		Viewport view,
		GameWindowSettings settings,
		Vector2I actualWindowSize,
		bool scheduleMailboxSettle)
	{
		System.Collections.Generic.IReadOnlyDictionary<string, string> config = Engine_RefiiConfig.Read(out _);
		Refii.Core.Engine_TickClock.Pin = settings.DrawLatencyTicks;
		GameEntities.ApplyPoseFullRateRadius();
		Refii.Physics.Engine_ClothLand.Apply(config);
		if (_idlePower is not null && IsInstanceValid(_idlePower))
		{
			_idlePower.ScreenMinutes = Engine_RefiiConfig.Int(
				config, GameIdlePower.ScreenMinutesKey, GameIdlePower.DefaultScreenMinutes);
		}
		Refii.Textures.Engine_TexturePrepare.InitializeOnMainThread();
		Refii.Renderer.Mobile.MobileEnginePatchSwitches.Apply(config);
		int sunShadowMap = settings.SunShadowMap > 0
			? settings.SunShadowMap
			: GameWindowSettings.ResolveDefaultSunShadowMap(Engine_Platform.IsMobileRenderer);
		bool isD3d12 = RenderingServer.GetCurrentRenderingDriverName()
			.Contains("d3d12", System.StringComparison.OrdinalIgnoreCase);
		DisplayServer.VSyncMode wantedVsync = ResolveVsyncMode(settings, isD3d12);
		var nextState = new AppliedViewportState(
			SunShadowMap: sunShadowMap,
			SunShadowFilter: settings.SunShadowFilter,
			Anisotropic: settings.Anisotropic,
			Debanding: settings.Debanding,
			FsrSharpness: settings.FsrSharpness,
			Hdr: settings.Hdr,
			HdrReferenceNits: settings.HdrReferenceNits,
			HdrPeakNits: settings.HdrPeakNits,
			VsyncMode: wantedVsync);
		ViewportQualityChangeMask changes = ComputeViewportChangeMask(_appliedViewportState, in nextState);

		if (changes.SunShadowAtlasChanged)
		{
			RenderingServer.DirectionalShadowAtlasSetSize(sunShadowMap, true);
		}
		if (changes.SunShadowFilterChanged)
		{
			RenderingServer.DirectionalSoftShadowFilterSetQuality((RenderingServer.ShadowQuality)settings.SunShadowFilter);
		}
		if (changes.SunShadowAtlasChanged || changes.SunShadowFilterChanged)
		{
			Refii.Lighting.Engine_LevelLighting.SunShadowMap = sunShadowMap;
			Refii.Lighting.Engine_LevelLighting.ReloadConfig();
			if (root.FindChild(Refii.Lighting.Engine_LevelLighting.SunNodeName, true, false) is DirectionalLight3D activeSun)
			{
				float targetBias = Refii.Lighting.Engine_LevelLighting.SunBiasFor(sunShadowMap);
				if (System.MathF.Abs(activeSun.ShadowBias - targetBias) > 1e-6f)
				{
					activeSun.ShadowBias = targetBias;
				}
			}
		}
		int positionalAtlasSize = GameWindowSettings.ResolvePositionalShadowAtlasSize(
			settings.PlacedLightShadows, Refii.Lighting.Engine_LightShadowBudget.Budget);
		if (view.PositionalShadowAtlasSize != positionalAtlasSize)
		{
			view.PositionalShadowAtlasSize = positionalAtlasSize;
		}

		if (_canvasLeanSetting != settings.CanvasLean)
		{
			_canvasLeanSetting = settings.CanvasLean;
			Engine_CanvasLean.Enabled = settings.CanvasLean;
			GD.Print($"[game] canvas_lean {(settings.CanvasLean ? "on" : "off")}");
		}
		Refii.Models.Engine_MobileOpaqueOrder.ApplyFrontToBack(
			Engine_RefiiConfig.Bool(config, Refii.Models.Engine_MobileOpaqueOrder.FrontToBackKey, true));

		bool canvasLayout = GameCanvasResolution.Apply(
			root,
			Refii.Launcher.Core.SettingMetadata.IsTouchLayout &&
				Engine_RefiiConfig.Bool(config, GameCanvasResolution.Key, false),
			out float stretch,
			out Vector2I renderedSize);
		Vector2I physicalSize = canvasLayout ? renderedSize : actualWindowSize;

		bool activeWorld = GameWorld.ShouldEnableWorldQualityAndEffects(
			GameWorld.HasActiveWorld, GameWorld.CoverHeld, GameWorld.ReadyForWarmupAndSettle);
		ApplyRoot3DQuality(view, settings, physicalSize, activeWorld, canvasLayout, stretch);
		_appliedActiveWorld = activeWorld;

		if (changes.FsrSharpnessChanged || System.MathF.Abs(view.FsrSharpness - settings.FsrSharpness) > 1e-4f)
		{
			view.FsrSharpness = settings.FsrSharpness;
		}
		if (changes.AnisotropicChanged)
		{
			Viewport.AnisotropicFiltering aniso = settings.Anisotropic switch
			{
				>= 16 => Viewport.AnisotropicFiltering.Anisotropy16X,
				>= 8 => Viewport.AnisotropicFiltering.Anisotropy8X,
				>= 4 => Viewport.AnisotropicFiltering.Anisotropy4X,
				>= 2 => Viewport.AnisotropicFiltering.Anisotropy2X,
				_ => Viewport.AnisotropicFiltering.Disabled,
			};
			if (view.AnisotropicFilteringLevel != aniso)
			{
				view.AnisotropicFilteringLevel = aniso;
			}
		}
		if (changes.DebandingChanged && view.UseDebanding != settings.Debanding)
		{
			view.UseDebanding = settings.Debanding;
		}

		if (changes.HdrChanged)
		{
			ApplyHdr(root, settings);
		}

		bool wantHdr2D = GameWindowSettings.ResolveEffectiveHdr2D(
			settings.Hdr2D, settings.Hdr, root.GetOutputMaxLinearValue());
		if (view.UseHdr2D != wantHdr2D)
		{
			view.UseHdr2D = wantHdr2D;
			GD.Print($"[game] world colour buffer {(wantHdr2D ? "RGBA16F" : "RGB10A2, canvas RGBA8")}");
		}

		if (PlatformHost?.ManagesNativeWindow == true)
		{
			Engine_PresentationPolicy.ApplyManagedWindow(
				settings.MaxFps,
				value => SetMaxFps(value),
				value => DisplayServer.WindowSetVsyncMode(value, (int)DisplayServer.MainWindowId));
		}
		else
		{
			if (changes.VsyncChanged)
			{
				DisplayServer.WindowSetVsyncMode(wantedVsync, (int)DisplayServer.MainWindowId);
			}

			if (scheduleMailboxSettle && !isD3d12 && wantedVsync == DisplayServer.VSyncMode.Mailbox && changes.VsyncChanged)
			{
				_triedAdaptive = false;
				GetTree().CreateTimer(1.0).Timeout += SettleVsync;
			}
		}

		_appliedViewportState = nextState;
		UpdateEffectiveMaxFps();
	}

	private bool _appliedActiveWorld;

	private void SyncViewportQuality(Window root, Viewport view)
	{
		System.Collections.Generic.IReadOnlyDictionary<string, string> config = Engine_RefiiConfig.Read(out _);
		bool canvasLayout = GameCanvasResolution.Apply(
			root,
			Refii.Launcher.Core.SettingMetadata.IsTouchLayout &&
				Engine_RefiiConfig.Bool(config, GameCanvasResolution.Key, false),
			out float stretch,
			out Vector2I renderedSize);
		Vector2I physicalSize = canvasLayout ? renderedSize : root.Size;
		bool activeWorld = GameWorld.ShouldEnableWorldQualityAndEffects(
			GameWorld.HasActiveWorld, GameWorld.CoverHeld, GameWorld.ReadyForWarmupAndSettle);
		_appliedActiveWorld = activeWorld;
		ApplyRoot3DQuality(view, _windowSettings, physicalSize, activeWorld, canvasLayout, stretch);
	}

	private void SyncRoot3DQualityWithWorldState()
	{
		bool activeWorld = GameWorld.ShouldEnableWorldQualityAndEffects(
			GameWorld.HasActiveWorld, GameWorld.CoverHeld, GameWorld.ReadyForWarmupAndSettle);
		if (activeWorld == _appliedActiveWorld || !IsInsideTree() ||
			GetTree()?.Root is not { } root || !IsInstanceValid(root))
		{
			return;
		}

		Viewport view = GetViewport();
		if (!IsInstanceValid(view))
		{
			return;
		}

		SyncViewportQuality(root, view);
	}

	private static void ApplyRoot3DQuality(
		Viewport view,
		GameWindowSettings settings,
		Vector2I actualWindowSize,
		bool activeWorld,
		bool canvasLayout = false,
		float canvasStretch = 1f)
	{
		(Viewport.Scaling3DModeEnum scalingMode,
			float scaling3D,
			float lodThreshold,
			Viewport.Msaa msaaMode,
			Viewport.ScreenSpaceAAEnum ssaaMode,
			bool useTaa) = settings.ResolveRoot3DQuality(actualWindowSize, activeWorld);

		scaling3D = GameCanvasResolution.WorldScale(scaling3D, canvasStretch, canvasLayout);

		// Guard every Viewport quality setter against its live value so toggling unrelated settings
		// (like hdr_output) never invalidates Godot's Forward+ pipeline specializations unnecessarily.
		// Set Scaling3DMode BEFORE Scaling3DScale when either changes.
		if (view.Msaa3D != msaaMode)
		{
			view.Msaa3D = msaaMode;
		}
		bool scalingModeChanged = view.Scaling3DMode != scalingMode;
		if (scalingModeChanged)
		{
			view.Scaling3DMode = scalingMode;
		}
		if (scalingModeChanged || System.MathF.Abs(view.Scaling3DScale - scaling3D) > 1e-4f)
		{
			view.Scaling3DScale = scaling3D;
		}
		if (System.MathF.Abs(view.MeshLodThreshold - lodThreshold) > 1e-4f)
		{
			view.MeshLodThreshold = lodThreshold;
		}
		if (view.ScreenSpaceAA != ssaaMode)
		{
			view.ScreenSpaceAA = ssaaMode;
		}
		if (view.UseTaa != useTaa)
		{
			view.UseTaa = useTaa;
		}
		float targetMipBias = GameWindowSettings.ResolveTextureMipmapBias(
			settings.MipmapBias, scaling3D, scalingMode, useTaa);
		if (System.MathF.Abs(view.TextureMipmapBias - targetMipBias) > 1e-4f)
		{
			view.TextureMipmapBias = targetMipBias;
		}
		if (actualWindowSize.X > 0 && actualWindowSize.Y > 0)
		{
			Refii.Textures.Engine_TexSemantic.UpdateUiMaxEdgeForResolution(actualWindowSize.X, actualWindowSize.Y);
		}
	}

	internal const int UnfocusedMaxFps = 0;

	public static int ResolveEffectiveMaxFps(int configuredMaxFps, bool focused, bool loadCoverHeld) =>
		ResolveEffectiveMaxFps(configuredMaxFps, focused, loadCoverHeld, idleMenuCapped: false, unfocusedMaxFps: UnfocusedMaxFps);

	public static int ResolveEffectiveMaxFps(
		int configuredMaxFps,
		bool focused,
		bool loadCoverHeld,
		bool idleMenuCapped,
		int unfocusedMaxFps = 0)
	{
		int cap = focused || loadCoverHeld || unfocusedMaxFps <= 0
			? configuredMaxFps
			: (configuredMaxFps > 0 ? System.Math.Min(configuredMaxFps, unfocusedMaxFps) : unfocusedMaxFps);
		return loadCoverHeld ? cap : GameIdlePower.Capped(idleMenuCapped, cap);
	}

	/// <summary>
	/// THE WINDOW'S SHAPE from the config: its size, centred on the configured monitor (an
	/// out-of-range index falls back to the primary), fullscreen or windowed, the root viewport drawn
	/// 1:1 at the size, the borderless flag. The opening and the in-game Display rows
	/// (<see cref="ApplyDisplaySettings"/>) both shape it here. Answers the monitor's size.
	/// </summary>
	private static Vector2I ApplyWindowShape(Window root, GameWindowSettings settings)
	{
		const int Main = (int)DisplayServer.MainWindowId;
		DisplayServer.WindowSetSize(settings.Size, Main);

		// Centre on the configured monitor; an out-of-range index falls back to the primary.
		int monitor = settings.Monitor < DisplayServer.GetScreenCount() ? settings.Monitor : 0;
		Vector2I screen = DisplayServer.ScreenGetSize(monitor);
		Vector2I effectiveUiSize = settings.Fullscreen && screen.X > 0 && screen.Y > 0 ? screen : settings.Size;
		Refii.Textures.Engine_TexSemantic.UpdateUiMaxEdgeForResolution(effectiveUiSize.X, effectiveUiSize.Y);
		DisplayServer.WindowSetPosition(
			((screen - settings.Size) / 2) + DisplayServer.ScreenGetPosition(monitor), Main);

		if (settings.Fullscreen)
		{
			DisplayServer.WindowSetMode(DisplayServer.WindowMode.Fullscreen, Main);
		}
		else
		{
			// The shell came up minimised so the launcher's blank scene never flashed; the
			// game's window has to undo that.
			DisplayServer.WindowSetMode(DisplayServer.WindowMode.Windowed, Main);
		}

		// AND THE ROOT VIEWPORT DRAWS 1:1, which a child Window gave us for free and the main
		// window does not.
		//
		// `project.godot` sets the base viewport to 1280x760 with `stretch/mode=canvas_items`
		// — sized for the LAUNCHER, whose chrome needs the extra forty pixels. The game asks
		// for 1280x720, so the moment it draws into the root instead of its own window that
		// mismatch is stretched across the frame and everything sits low. Disabling the stretch
		// makes the viewport match the window exactly, which is what the child window did.
		// THE BASE SIZE HAS TO MOVE TOO, not just the scale mode.
		//
		// `project.godot` sets the base viewport to 1280x760 for the LAUNCHER's chrome. Turning
		// the stretch off was not enough on its own: the root viewport kept reporting 760 while
		// the OS window was 720, so the frame was composed 40 rows taller than the window and
		// everything sat low with the bottom cropped. The run said so plainly — the UI logged
		// `window=(1280, 760)` against a 720-tall window.
		//
		// Set through the root WINDOW rather than DisplayServer: the node's `Size` moves the
		// viewport and the OS window together, where `DisplayServer.WindowSetSize` moves only
		// the latter and leaves the viewport on the project's base.
		root.ContentScaleMode = Window.ContentScaleModeEnum.Disabled;
		root.ContentScaleAspect = Window.ContentScaleAspectEnum.Ignore;
		root.ContentScaleSize = settings.Size;
		root.Size = settings.Size;

		DisplayServer.WindowSetFlag(
			DisplayServer.WindowFlags.Borderless, settings.Borderless, Main);
		return screen;
	}

	/// <summary>
	/// The Display rows' commit in game (<see cref="Refii.Ui.Engine_UiDisplayOptions"/>): the config
	/// the launcher's own model just wrote, taken by the open window at once — its shape, then the
	/// frame cap, vsync and the 3D scale for the new size — as the opening took it.
	/// </summary>
	public static void ApplyDisplaySettings()
	{
		if (_current is not { } window || !IsInstanceValid(window) || !window.IsInsideTree() ||
			window.GetTree()?.Root is not { } root || !IsInstanceValid(root))
		{
			return;
		}

		GameWindowSettings settings = GameWindowSettings.Load();
		GD.Print($"[game] window from the Display rows: {settings}");
		window._windowSettings = settings;
		if (window.PlatformHost?.ManagesNativeWindow != true)
		{
			ApplyWindowShape(root, settings);
		}

		Viewport view = window.GetViewport();
		if (IsInstanceValid(view))
		{
			window.ApplyViewportQualityAndVsync(root, view, settings, root.Size, scheduleMailboxSettle: true);
		}
	}

	private void UpdateEffectiveMaxFps()
	{
		bool focused = PlatformHost?.ManagesNativeWindow == true || _windowFocused;
		bool loadCoverHeld = GameWorld.CoverHeld || !Refii.Models.Engine_ShaderWarmup.Done;
		int want = ResolveEffectiveMaxFps(_windowSettings.MaxFps, focused, loadCoverHeld, GameIdlePower.MenuCapped, _windowSettings.UnfocusedMaxFps);
		SetMaxFps(want);
	}

	private static void PauseIfIdleInWorld()
	{
		if (GameInput.Playing && !GameInput.InOverlay && !GamePhotoMode.Active &&
			!Engine_TitleGame.Active.InteractionOwnsDevices &&
			!Engine_TitleGame.Active.InteractionBoardUp &&
			!Engine_TitleGame.Active.InteractionDialogUp &&
			!Engine_StatedPause.Latched)
		{
			GameInput.PressOnce(GameInput.PadStart);
		}
	}

	private void ReloadWindowSettingsFromConfig()
	{
		if (!IsInsideTree() || GetTree()?.Root is not { } root || !IsInstanceValid(root))
		{
			return;
		}

		Viewport view = GetViewport();
		if (!IsInstanceValid(view))
		{
			return;
		}

		_windowSettings = GameWindowSettings.Load();
		ApplyViewportQualityAndVsync(root, view, _windowSettings, root.Size, scheduleMailboxSettle: true);
	}

	public override void _ExitTree()
	{
		RenderingServer.SetDefaultClearColor(
			ProjectSettings.GetSetting("rendering/environment/defaults/default_clear_color").AsColor());
		if (_onConfigChanged is not null)
		{
			Engine_RefiiConfig.OnConfigChanged -= _onConfigChanged;
			_onConfigChanged = null;
		}
		if (_onRootSizeChanged is not null && GetTree()?.Root is { } root && IsInstanceValid(root))
		{
			root.SizeChanged -= _onRootSizeChanged;
		}
		_onRootSizeChanged = null;
		if (_hdrWindow is not null && IsInstanceValid(_hdrWindow) && _hdrChangedHandler is not null)
		{
			_hdrWindow.OutputMaxLinearValueChanged -= _hdrChangedHandler;
		}
		_hdrWindow = null;
		_hdrChangedHandler = null;

		// The orphan count names what the tree's teardown will NOT free: a node outside the
		// tree keeps its rendering-server instance, and Godot's own exit then destroys that
		// instance after the storage it depends on — the SIGSEGV in ~RendererSceneCull that
		// closed every session until 2026-10-11 (15 leaked instances in the core).
		GD.Print($"[window] leaving the tree after {Engine.GetProcessFrames()} frames " +
			$"(inTree={IsInsideTree()}); nodes " +
			$"{Performance.GetMonitor(Performance.Monitor.ObjectNodeCount):0}, orphan nodes " +
			$"{Performance.GetMonitor(Performance.Monitor.ObjectOrphanNodeCount):0}");

		if (_current == this)
		{
			_current = null;
		}
	}

	private void OnSessionStopped(string reason)
	{
		GD.Print($"[game] session stopped: {reason}");

		// Leave the window up on failure so the reason is readable; the user closes it.
		DisplayServer.WindowSetTitle(
			$"{Engine_Title.Active.RemakeName} — stopped ({reason})", (int)DisplayServer.MainWindowId);
		ShowStopped(reason);
	}

	/// <summary>True once the session has stopped and its reason is on screen; any confirm or back then closes the game.</summary>
	private bool _stoppedShown;

	/// <summary>
	/// The reason the session stopped, ON SCREEN. The title bar alone is not readable: a
	/// borderless or fullscreen window has none, and the player was left on an empty dark window
	/// that read as a hang. Above every game layer; text sized from the window so it stays legible.
	/// </summary>
	private void ShowStopped(string reason)
	{
		if (_stoppedShown || GameExit.Quitting)
		{
			return;
		}

		_stoppedShown = true;
		var layer = new CanvasLayer { Name = "StoppedLayer", Layer = 126 };
		var shade = new ColorRect { Color = new Color(0f, 0f, 0f, 0.82f), MouseFilter = Control.MouseFilterEnum.Ignore };
		shade.SetAnchorsPreset(Control.LayoutPreset.FullRect);
		layer.AddChild(shade);

		float height = GetTree().Root.GetVisibleRect().Size.Y;
		int body = Mathf.Max(18, Mathf.RoundToInt(height / 40f));
		string? formatted = PlatformHost?.FormatFailure(reason);
		var text = new Label
		{
			Text = formatted ?? ($"{Engine_Title.Active.RemakeName} stopped\n\n{reason}\n\n" +
				$"The logs are in:\n{System.IO.Path.GetDirectoryName(GameLogPaths.GodotLog)}\n\n" +
				"Press Esc, Enter or any pad button to close and return to the launcher."),
			HorizontalAlignment = HorizontalAlignment.Center,
			VerticalAlignment = VerticalAlignment.Center,
			AutowrapMode = TextServer.AutowrapMode.WordSmart,
			MouseFilter = Control.MouseFilterEnum.Ignore,
		};
		text.AddThemeFontSizeOverride("font_size", body);
		text.SetAnchorsPreset(Control.LayoutPreset.FullRect);
		text.OffsetLeft = 48f;
		text.OffsetRight = -48f;
		layer.AddChild(text);
		AddChild(layer);
	}

	public override void _Input(InputEvent @event)
	{
		if (!_stoppedShown || !@event.IsPressed() || @event.IsEcho())
		{
			return;
		}

		if (@event is InputEventJoypadButton ||
			@event is InputEventKey { Keycode: Key.Escape or Key.Enter or Key.KpEnter or Key.Space })
		{
			GetViewport().SetInputAsHandled();
			GameExit.ToDesktop(GetTree());
		}
	}

	/// <summary>
	/// Opens a game window as a child of <paramref name="parent"/>. One at a time: the guest
	/// runtime holds process-global state (memory map, kernel, MMIO handler).
	/// </summary>
	public static GameWindow? Open(Node parent, bool startGuest = true)
	{
		// A field rather than a scan of the root's children: the add below is deferred, so a
		// window asked for but not yet attached is invisible to a scan.
		if (_current is not null && IsInstanceValid(_current))
		{
			return null;
		}

		Viewport root = parent.GetTree().Root;
		var window = new GameWindow { Name = "GameWindow", StartGuest = startGuest };
		_current = window;

		// Deferred: add_child fails while the tree is busy setting up children (the state
		// during a _Ready), and it fails by printing rather than throwing.
		root.CallDeferred(Node.MethodName.AddChild, window);
		return window;
	}
}
