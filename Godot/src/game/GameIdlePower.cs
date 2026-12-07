using Godot;
using Refii.Core;
using System;

namespace Refii.Game;

/// <summary>
/// What the app does when nobody is using it: pauses play and drops screen keep-on / menu frame rate
/// when left idle in a menu.
/// </summary>
/// <remarks>
/// <para>THE SCREEN. Godot's <c>keep_screen_on</c> defaults to on, so the OS screen timeout never applies.
/// After <see cref="ScreenMinutes"/> with no input play pauses, as it does on a return
/// (<see cref="PauseNow"/>), and the screen is let go so the device's own screen timeout applies.</para>
/// <para>THE MENU. A menu nobody has touched for <see cref="MenuIdleSeconds"/> draws at
/// <see cref="MenuFrameCap"/> fps: the world behind it stands still. The first input takes the cap
/// off at once. Play, cutscenes and loading screens are never capped, as a load's per-frame work
/// must not wait.</para>
/// <para>IN CO-OP a partner is playing, so neither applies.</para>
/// <para>THE LAUNCHER has nothing to redraw while it waits, so it runs in Godot's low-processor
/// mode, drawing only what changed, and lets the screen go by the device timeout.</para>
/// </remarks>
public partial class GameIdlePower : Node
{
    /// <summary>The refii.toml key: minutes without input until the screen is let go; 0 never.</summary>
    public const string ScreenMinutesKey = "android_idle_screen_minutes";

    /// <summary>The default of <see cref="ScreenMinutesKey"/>: past the longest scene nobody touches.</summary>
    public const int DefaultScreenMinutes = 10;

    /// <summary>Seconds a menu stands untouched before it is capped.</summary>
    public const double MenuIdleSeconds = 30;

    /// <summary>The frame rate of an untouched menu.</summary>
    public const int MenuFrameCap = 10;

    /// <summary>A stick's rest noise: motion under this is nobody's hand.</summary>
    private const float StickNoise = 0.2f;

    private static GameIdlePower? _active;
    private static bool _menuCapped;
    private static int _configuredCap;

    /// <summary>Whether the untouched-menu frame cap is currently active.</summary>
    public static bool MenuCapped => _menuCapped;

    /// <summary>Asks for the pause a return would press, on its own checks.</summary>
    public Action? PauseNow { get; set; }

    /// <summary>Notifies the host window when idle-menu capping changes so it can update <see cref="Engine.MaxFps"/>.</summary>
    public Action? FrameCapChanged { get; set; }

    /// <summary>The value of <see cref="ScreenMinutesKey"/>.</summary>
    public int ScreenMinutes { get; set; } = DefaultScreenMinutes;

    private double _idle, _age;
    private bool _screenLetGo;
    private bool _wasLoadCoverHeld;

    /// <summary>The launcher's power policy: draw on change, the screen on device timeout.</summary>
    public static void EnterLauncher()
    {
        OS.LowProcessorUsageMode = true;
        DisplayServer.ScreenSetKeepOn(false);
    }

    /// <summary>The frame cap to apply, given the one the settings ask for.</summary>
    public static int FrameCap(int configured)
    {
        _configuredCap = configured;
        return Capped(_menuCapped, configured);
    }

    /// <summary>The lower of a configured cap (0 is none) and the idle menu's, while it applies.</summary>
    public static int Capped(bool menuCapped, int configured) =>
        menuCapped && (configured == 0 || configured > MenuFrameCap) ? MenuFrameCap : configured;

    /// <summary>Whether an untouched menu draws at the cap.</summary>
    public static bool CapMenu(double idleSeconds, bool menuUp, bool panelUp, bool coop) =>
        menuUp && !panelUp && !coop && idleSeconds >= MenuIdleSeconds;

    /// <summary>Whether an untouched menu draws at the cap when also accounting for active load cover.</summary>
    public static bool ShouldCapIdleMenu(
        double idleSeconds,
        bool menuUp,
        bool panelUp,
        bool coop,
        bool loadCoverHeld) =>
        !loadCoverHeld && CapMenu(idleSeconds, menuUp, panelUp, coop);

    /// <summary>Signals host/guest user activity so any active idle menu cap drops immediately.</summary>
    public static void NotifyActivity()
    {
        if (_active is { } active)
        {
            active.Touched();
            return;
        }

        _menuCapped = false;
    }

    /// <summary>Whether the screen is left to the device timeout.</summary>
    public static bool LetScreenGo(double idleSeconds, int screenMinutes, bool coop) =>
        screenMinutes > 0 && !coop && idleSeconds >= screenMinutes * 60.0;

    public override void _Ready()
    {
        _active = this;
        ProcessMode = ProcessModeEnum.Always;
        // The game's own policy, whatever scene came before it.
        OS.LowProcessorUsageMode = false;
        DisplayServer.ScreenSetKeepOn(true);
        GetWindow().WindowInput += OnInput;
    }

    public override void _ExitTree()
    {
        if (ReferenceEquals(_active, this))
        {
            _active = null;
        }
        GetWindow().WindowInput -= OnInput;
        _menuCapped = false;
    }

    public override void _Process(double delta)
    {
        bool loadCoverHeld = GameWorld.CoverHeld || !Refii.Models.Engine_ShaderWarmup.Done;
        if (loadCoverHeld || _wasLoadCoverHeld)
        {
            // Loading time never counts toward idle timeout, and releasing load cover starts gameplay fresh.
            _idle = 0;
        }
        else
        {
            _idle += delta;
        }
        _wasLoadCoverHeld = loadCoverHeld;

        bool coop = Coop;
        bool wantCapped = ShouldCapIdleMenu(
            _idle,
            Engine_StatedPause.Latched,
            GamePhotoMode.Active,
            coop,
            loadCoverHeld);
        if (wantCapped != _menuCapped)
        {
            _menuCapped = wantCapped;
            FrameCapChanged?.Invoke();
        }

        _age += delta;
        if (_age < 1) return;
        _age = 0;
        bool letGo = LetScreenGo(_idle, ScreenMinutes, coop);
        if (letGo == _screenLetGo) return;
        _screenLetGo = letGo;
        if (letGo)
        {
            GD.Print($"[power] no input for {ScreenMinutes} min: pausing play and letting the screen go");
            PauseNow?.Invoke();
        }
        DisplayServer.ScreenSetKeepOn(!letGo);
    }

    public override void _Notification(int what)
    {
        if (what == NotificationApplicationResumed) Touched();
    }

    /// <summary>Whether a partner plays on this guest.</summary>
    private static bool Coop => Engine_TitleGame.Active.LocalCoop || Engine_TitleGame.Active.PeerJoined ||
        Engine_TitleGame.Active.OnlineClient;

    /// <summary>Every input the window gets, before anything can mark it handled.</summary>
    private void OnInput(InputEvent input)
    {
        if (input is InputEventJoypadMotion motion && Mathf.Abs(motion.AxisValue) < StickNoise) return;
        Touched();
    }

    /// <summary>Someone is here: the full rate and the screen, at once.</summary>
    private void Touched()
    {
        _idle = 0;
        if (_menuCapped)
        {
            _menuCapped = false;
            if (FrameCapChanged is not null)
            {
                FrameCapChanged();
            }
            else
            {
                Engine.MaxFps = _configuredCap;
            }
        }
        if (_screenLetGo)
        {
            _screenLetGo = false;
            DisplayServer.ScreenSetKeepOn(true);
        }
    }
}
