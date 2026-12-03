using Godot;
using Refii.Core;
using Refii.Game;
using Refii.Host;
using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;

namespace Refii.AndroidRuntime;

/// <summary>
/// Strictly Android OS, APK service, Back-key, pause-on-away, runtime manifest, and touch-overlay
/// glue mounted under <see cref="GameWindow"/> in <c>AndroidGame.tscn</c>. All scene, viewport,
/// session, video, audio, and game-world orchestration lives in <see cref="GameWindow"/> and
/// <see cref="GameSession"/>.
/// </summary>
public partial class AndroidPlatformHost : Node, IGamePlatformHost
{
	private GameWindow? _window;
	private AndroidRuntimeOptions? _options;
	private AndroidGuestPlacement? _placement;
	private AndroidLoadPlacement? _loadPlacement;
	private AndroidDiagnosticButtons? _diagnostics;
	private Action<List<Rect2>>? _hostUiRectsDelegate;
	private IAndroidTouchControls? _touch;
	private string _userDirectory = string.Empty;
	private string _runtimeConfig = string.Empty;
	private string _startupFailure = string.Empty;
	private string _renderThreadError = string.Empty;
	private bool _focused = true;
	private double _pauseOnReturn = -1;

	/// <summary>How long the world runs again before pause-on-return is pressed.</summary>
	private const double PauseOnReturnDelay = 0.3;

	public string StartupFailure => _startupFailure;
	public string GameDirectoryOverride => _options?.GameRoot ?? string.Empty;
	public bool ManagesNativeWindow => true;
	public bool AsyncGuestThread => true;
	public bool UseStartupOverlay => true;
	public string[] ExtraGuestArgs => _runtimeConfig.Length != 0
		? new[] { "--log_file=" + Path.Combine(Engine_AppRoot.Path, "logs", "refii.log") }
		: Array.Empty<string>();

	[DllImport("libc", CallingConvention = CallingConvention.Cdecl)]
	private static extern int setenv(string name, string value, int overwrite);

	public override void _Ready()
	{
		AndroidNativeLog.StartPump();
		AndroidLastExit.RecordOnce();
		GD.Print($"[thread-pool] idle spin {AndroidPoolSpin.Outcome}");
		KeepInMemoryWhileAway();
		GetTree().QuitOnGoBack = false;
		_userDirectory = OS.GetUserDataDir();
		_window = GetParent() as GameWindow;

		try
		{
			string configPath = Path.Combine(AndroidRuntimeOptions.TitleDirectory(_userDirectory), AndroidRuntimeOptions.FileName);
			if (!File.Exists(configPath))
				throw new FileNotFoundException("Supply private android-runtime.json before booting; see docs/android-runtime.md", configPath);

			_options = AndroidRuntimeOptions.Parse(File.ReadAllText(configPath), _userDirectory);
			string root = Path.Combine(_userDirectory, "runtime");
			SetEnvironment(Engine_AppRoot.EnvironmentVariable, root);
			Engine_AppRoot.Invalidate();
			Engine_AppRoot.EnsureLayout();
			SetEnvironment(Engine_GameData.EnvironmentVariable, _options.GameRoot);

			string runtimeConfig = Path.Combine(root, Engine_Title.Active.ConfigFileName);
			AndroidPhoneLauncher.EnsureConfigSeeded(runtimeConfig);

			var seeded = Refii.Launcher.Core.RuntimeConfig.ReadValues(runtimeConfig);
			bool addedTextureDefault = AndroidPhoneLauncher.SeedTextureUpscaling(seeded);
			var unseeded = new Dictionary<string, string>(seeded, StringComparer.Ordinal);
			if ((addedTextureDefault | AndroidPhoneLauncher.ApplyPresetOnce(seeded) | Refii.Launcher.Core.GraphicsPresets.Upgrade(seeded)) &&
				Refii.Launcher.Core.RuntimeConfig.WriteValues(runtimeConfig, seeded, out _))
			{
				Refii.Launcher.Core.RuntimeConfig.ShareWithOtherTitles(runtimeConfig, unseeded, seeded);
			}

			_runtimeConfig = runtimeConfig;
			string renderThreadError = AndroidRenderThread.Apply(seeded);
			if (renderThreadError.Length > 0)
				GD.PushWarning("[android] render thread switch note: " + renderThreadError);

			SetEnvironment(Refii.Lighting.Engine_PostFxParams.ModeEnvironment,
				Engine_PresentationPolicy.PostFxMode(seeded));
		}
		catch (Exception error)
		{
			_startupFailure = error.ToString();
			GD.PrintErr("[android] " + error);
		}

		if (_window is not null)
		{
			_window.PlatformHost = this;
		}
	}

	public override void _ExitTree()
	{
		_placement?.Stop();
		_loadPlacement?.Stop();
		if (_hostUiRectsDelegate is not null && ReferenceEquals(GameInput.HostUiRects, _hostUiRectsDelegate))
		{
			GameInput.HostUiRects = null;
		}
		_hostUiRectsDelegate = null;
	}

	public void BeforeGuestInitialize()
	{
		if (_options is null)
			throw new InvalidOperationException("Android runtime configuration was not loaded");
		if (!Directory.Exists(_options.GameRoot) || !File.Exists(Path.Combine(_options.GameRoot, "default.xex")))
			throw new InvalidDataException("game_root must contain the user's prepared default.xex and data directory");
		if (!File.Exists(_options.ModulePath))
			throw new FileNotFoundException("Android ARM64 game module is missing", _options.ModulePath);

		AndroidSaveTransfer.GameStarted = true;
		AndroidSaveImporter.ImportIfEmpty(_options.SaveImportRoot, Engine_AppRoot.SavesDirectory);
		if (!HostBridge.SetGameModulePath(_options.ModulePath, out string message))
			throw new InvalidDataException("Game module path refused: " + message);
	}

	public void OnGuestBootStarted(IReadOnlyDictionary<string, string> config)
	{
		Engine_MemoryTier.PlaceLoadCollectionThread = AndroidGuestPlacement.PlaceLoadCollectionThread;
		_placement = AndroidGuestPlacement.Start(config);
		_loadPlacement = AndroidLoadPlacement.Start(config, static () => GameWorld.WorldBuildHeld);
	}

	public void AttachOverlays(GameWindow window)
	{
		_window = window;
		Control? touchNode = Engine_TitleGame.Active.CreateTouchControls();
		if (touchNode is not null)
		{
			touchNode.LayoutMode = 3;
			touchNode.SetAnchorsPreset(Control.LayoutPreset.FullRect);
			touchNode.MouseFilter = Control.MouseFilterEnum.Ignore;
			var layer = new CanvasLayer { Name = "AndroidTouchLayer", Layer = 140 };
			layer.AddChild(touchNode);
			window.AddChild(layer);
			_touch = touchNode as IAndroidTouchControls;
		}

		_diagnostics = new AndroidDiagnosticButtons { Name = "AndroidDiagnosticButtons" };
		window.AddChild(_diagnostics);
		_diagnostics.ConfigPath = () => _runtimeConfig;
		_diagnostics.SettingsWritten = window.ReloadSettingsNow;

		if (_touch is not null && touchNode is not null)
		{
			_hostUiRectsDelegate = _diagnostics.AddRects;
			_touch.PassThrough = _hostUiRectsDelegate;
			_touch.OptionsPressed = _diagnostics.Toggle;
			_diagnostics.Touch = _touch;
			GameInput.HostUiRects = _hostUiRectsDelegate;
			window.AddChild(new AndroidCanvasLean { Name = "CanvasLean", Touch = touchNode, Target = window.GetUiLayer });
		}
	}

	public void OnWindowProcess(double delta) => PauseOnReturn(delta);

	public string? FormatFailure(string reason) => AndroidFailureText.For(reason, Engine_Title.Active.Name);

	public override void _Notification(int what)
	{
		GameSession? session = _window?.Session;
		if (what == NotificationApplicationFocusOut || what == NotificationApplicationPaused)
		{
			_focused = false;
			if (session?.InputNode is { } input) input.DevicesEnabled = false;
			session?.ReleaseController();
			if (session is not null) session.Away = true;
			_pauseOnReturn = -1;
		}
		else if (what == NotificationApplicationFocusIn || what == NotificationApplicationResumed)
		{
			_focused = true;
			if (session?.InputNode is { } input) input.DevicesEnabled = true;
			bool wasAway = session?.Away == true;
			if (session is not null) session.Away = false;
			if (_window?.HasActiveUi == true && AndroidSystemKeys.PauseOnReturn(wasAway, HostPanelUp, GameInput.Playing, GameInput.InOverlay,
					BoardUp, Engine_TitleGame.Active.InteractionDialogUp))
			{
				_pauseOnReturn = PauseOnReturnDelay;
			}
		}
		else if (what == NotificationWMGoBackRequest)
		{
			if (_diagnostics is not null && GodotObject.IsInstanceValid(_diagnostics) && _diagnostics.CloseTop())
				return;

			switch (AndroidSystemKeys.Back(_window?.HasActiveUi == true, HostPanelUp, GameInput.Playing, GameInput.InOverlay,
				BoardUp, Engine_TitleGame.Active.InteractionDialogUp))
			{
				case AndroidBack.Pause: GameInput.PressOnce(GameInput.PadStart); break;
				case AndroidBack.BackOut: GameInput.PressOnce(GameInput.PadB); break;
				case AndroidBack.ClosePanel:
					if (GamePhotoMode.Active) GamePhotoMode.RequestBack();
					else Engine_TitleGame.Active.RequestBack();
					break;
			}
		}
	}

	private void PauseOnReturn(double delta)
	{
		if (_pauseOnReturn < 0 || !_focused || !GetWindow().HasFocus()) return;
		_pauseOnReturn -= delta;
		if (_pauseOnReturn >= 0) return;
		if (AndroidSystemKeys.PauseOnReturn(true, HostPanelUp, GameInput.Playing, GameInput.InOverlay,
				BoardUp, Engine_TitleGame.Active.InteractionDialogUp))
		{
			GameInput.PressOnce(GameInput.PadStart);
		}
	}

	private static bool HostPanelUp => GamePhotoMode.Active || Engine_TitleGame.Active.InteractionOwnsDevices;
	private static bool BoardUp => Engine_TitleGame.Active.InteractionBoardUp;

	private static void KeepInMemoryWhileAway()
	{
		if (!Engine.HasSingleton("RefiiInstall")) return;
		string error = Engine.GetSingleton("RefiiInstall").Call("play", Engine_Title.Active.Name).AsString();
		if (error.Length > 0) GD.PushWarning("[android] the game is not kept in memory in the background: " + error);
	}

	private static void SetEnvironment(string name, string value)
	{
		System.Environment.SetEnvironmentVariable(name, value);
		if (Engine_Platform.IsAndroid && setenv(name, value, 1) != 0)
			throw new InvalidOperationException("Android setenv failed for " + name);
	}
}
