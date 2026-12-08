using System.Collections.Generic;
using Godot;
using Refii.Core;

namespace Refii.Game;

/// <summary>
/// The dev menu, toggled with F6: the full diagnostic view beside F5's spot-check readout —
/// frame timings and hitches, every measured phase, the GPU passes, host and guest threads,
/// the guest's pacing and UI state, memory, the live logs and the cvars.
/// </summary>
/// <remarks>
/// Read-mostly and in-process: every tab reads the same sources the debug channel serves
/// (`Engine_FramePhases`, `Engine_GpuPasses`, `HostBridge`), so a number here and in an MCP
/// reply are the same number. Nothing is sampled while the menu is closed, and only the tab on
/// screen refreshes; the frame graph samples every frame while the menu is open so it has a
/// history when its tab is picked.
/// </remarks>
public partial class GameDevMenu : CanvasLayer
{
	/// <summary>
	/// True while a dev-menu text field or interactive menu window has the keyboard, so typing or
	/// clicking controls does not walk the hero — <see cref="GameInput"/> drops keyboard buttons while this holds.
	/// </summary>
	public static bool KeyboardCaptured { get; private set; }

	/// <summary>
	/// True while the dev menu is capturing all mouse and keyboard input away from the game
	/// (whenever open and unpinned, or open, pinned, and focused).
	/// </summary>
	public static bool BlocksInput { get; private set; }

	/// <summary>Whether the menu's window is open — the one embedded window, which wants the cursor.</summary>
	public static bool WindowOpen { get; private set; }

	/// <summary>Pure input-blocking policy for headless unit testing.</summary>
	public static bool ShouldBlockGameInput(bool windowOpen, bool pinned, bool windowHasFocus) =>
		ShouldBlockGameInput(windowOpen, pinned, windowHasFocus, popupOpen: false);

	/// <summary>
	/// Pure input-blocking policy including child popup windows (e.g. OptionButton dropdowns):
	/// an open dropdown inside a pinned dev menu keeps input blocked even while the popup holds window focus.
	/// </summary>
	public static bool ShouldBlockGameInput(bool windowOpen, bool pinned, bool windowHasFocus, bool popupOpen) =>
		windowOpen && (!pinned || windowHasFocus || popupOpen);

	/// <summary>Only the primary tab (index 0) is built eagerly on open; remaining tabs materialize lazily on selection.</summary>
	public static bool ShouldEagerlyBuildTab(int tabIndex) => tabIndex == 0;

	private sealed partial class LazyTabHost : VBoxContainer
	{
		private readonly System.Func<GameDevTab> _factory;
		public GameDevTab? Materialized { get; private set; }

		public LazyTabHost(string title, System.Func<GameDevTab> factory)
		{
			Name = title;
			_factory = factory;
			SizeFlagsVertical = SizeFlags.ExpandFill;
			SizeFlagsHorizontal = SizeFlags.ExpandFill;
		}

		public GameDevTab Materialize()
		{
			if (Materialized is not null)
			{
				return Materialized;
			}

			GameDevTab tab = _factory();
			tab.Name = tab.Title;
			tab.SizeFlagsVertical = SizeFlags.ExpandFill;
			tab.SizeFlagsHorizontal = SizeFlags.ExpandFill;
			AddChild(tab);
			Materialized = tab;
			return tab;
		}
	}

	private readonly List<GameDevTab> _tabs = new();
	private readonly Dictionary<GameDevTab, double> _sinceRefresh = new();
	private readonly HashSet<Window> _trackedPopups = new();
	private readonly List<Window> _deadPopups = new();
	private TabContainer? _container;
	private Control? _clickCatcher;
	private CheckBox? _pin;
	private Label? _hint;
	private bool _pinned;
	private ulong _lastPopupHideFrame;
	private bool _treeNodeAddedHooked;

	/// <summary>
	/// A real (embedded) window: dragged by its title bar, resized from any edge or corner,
	/// closed with its button or F6. It keeps its size and place for the session.
	/// </summary>
	private Window? _window;

	public override void _Ready()
	{
		// Under F3's readout (128), so the spot check stays readable over the menu.
		Layer = 127;

		// From startup, so the Errors tab has the whole run whenever it is opened.
		GameDevErrorLog.Install();
		ProcessMode = ProcessModeEnum.Always;
		// Update BlocksInput/KeyboardCaptured before GameInput._Process runs each frame.
		ProcessPriority = -100;
	}

	private void EnsureWindow()
	{
		if (_window is not null && GodotObject.IsInstanceValid(_window))
		{
			return;
		}

		Vector2I screen = (Vector2I)GetViewport().GetVisibleRect().Size;

		_clickCatcher = new Control
		{
			AnchorLeft = 0f, AnchorTop = 0f, AnchorRight = 1f, AnchorBottom = 1f,
			MouseFilter = Control.MouseFilterEnum.Stop,
			Visible = false,
		};
		_clickCatcher.GuiInput += @event =>
		{
			if (@event is InputEventMouseButton
				{
					Pressed: true,
					ButtonIndex: MouseButton.Left or MouseButton.Right or MouseButton.Middle,
				})
			{
				if (HasActivePopup() || (_lastPopupHideFrame != 0 && Engine.GetProcessFrames() <= _lastPopupHideFrame + 1))
				{
					_clickCatcher.AcceptEvent();
					return;
				}

				Close();
				_clickCatcher.AcceptEvent();
			}
		};
		AddChild(_clickCatcher);

		_window = new Window
		{
			Title = "Dev menu   ·   F6 close   ·   F5 spot check",
			Visible = false,
			Unresizable = false,
			Transient = false,
			Exclusive = false,
			WrapControls = false,
			MinSize = new Vector2I(520, 320),
			Size = new Vector2I(
				System.Math.Max(900, (int)(screen.X * 0.6f)), System.Math.Max(560, (int)(screen.Y * 0.6f))),
			Position = new Vector2I(40, 60),
		};
		_window.CloseRequested += Close;
		_window.FocusEntered += UpdateInputCaptureState;
		_window.FocusExited += UpdateInputCaptureState;
		_window.WindowInput += @event =>
		{
			if (IsToggle(@event))
			{
				Close();
				_window.SetInputAsHandled();
			}
			else if (@event is InputEventKey { Pressed: true, Echo: false, Keycode: Key.Escape })
			{
				if (HasActivePopup())
				{
					_window.SetInputAsHandled();
					return;
				}
				if (_window.GuiGetFocusOwner() is Control focused && focused is LineEdit or TextEdit or CodeEdit)
				{
					focused.ReleaseFocus();
				}
				else
				{
					Close();
				}

				_window.SetInputAsHandled();
			}
		};
		AddChild(_window);

		if (!_treeNodeAddedHooked && GetTree() is { } tree)
		{
			tree.NodeAdded += OnSceneNodeAdded;
			_treeNodeAddedHooked = true;
		}

		var backdrop = new Panel
		{
			AnchorLeft = 0f, AnchorTop = 0f, AnchorRight = 1f, AnchorBottom = 1f,
		};
		var style = new StyleBoxFlat { BgColor = new Color(0.05f, 0.06f, 0.07f, 0.94f) };
		backdrop.AddThemeStyleboxOverride("panel", style);
		_window.AddChild(backdrop);

		var margin = new MarginContainer
		{
			AnchorLeft = 0f, AnchorTop = 0f, AnchorRight = 1f, AnchorBottom = 1f,
		};
		margin.AddThemeConstantOverride("margin_left", 10);
		margin.AddThemeConstantOverride("margin_right", 10);
		margin.AddThemeConstantOverride("margin_top", 6);
		margin.AddThemeConstantOverride("margin_bottom", 8);
		_window.AddChild(margin);

		var rootCol = new VBoxContainer { SizeFlagsVertical = Control.SizeFlags.ExpandFill };
		rootCol.AddThemeConstantOverride("separation", 4);
		margin.AddChild(rootCol);

		var headerBar = new HBoxContainer();
		headerBar.AddThemeConstantOverride("separation", 8);
		_pin = new CheckBox
		{
			Text = "Pin (keep open while playing)",
			ButtonPressed = _pinned,
		};
		_pin.Toggled += pressed =>
		{
			_pinned = pressed;
			UpdateChromeState();
		};
		headerBar.AddChild(_pin);
		headerBar.AddChild(new Control { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill });
		_hint = new Label
		{
			Modulate = new Color(0.68f, 0.74f, 0.8f),
		};
		_hint.AddThemeFontSizeOverride("font_size", 12);
		headerBar.AddChild(_hint);
		rootCol.AddChild(headerBar);

		_container = new TabContainer { SizeFlagsVertical = Control.SizeFlags.ExpandFill };
		_container.TabChanged += idx => EnsureTabMaterialized((int)idx);
		rootCol.AddChild(_container);
		UpdateChromeState();

		AddLazy("Frame", () => new GameDevTabFrame());
		AddLazy("Phases", () => new GameDevTabPhases());
		AddLazy("GPU", () => new GameDevTabGpu());
		AddLazy("Culling", () => new GameDevTabCulling(this));
		AddLazy("Threads", () => new GameDevTabThreads());
		foreach (GameDevTab tab in Refii.Core.Engine_TitleGame.Active.GuestDevTabs())
		{
			Add(tab);
		}

		AddLazy("Network", () => new GameDevTabNetwork());
		AddLazy("Memory", () => new GameDevTabMemory());
		AddLazy("Monitors", () => new GameDevTabMonitors());
		AddLazy("Scene", () => new GameDevTabScene());
		AddLazy("Errors", () => new GameDevTabErrors());
		AddLazy("Log", () => new GameDevTabLog());
		AddLazy("Settings", () => new GameDevTabSettings());
		AddLazy("Lua", () => new GameDevTabLua());

		// The game's own Tracy capture. With `tracy` off the one tab says how to turn it on;
		// GameSession, an earlier sibling, has already read the setting by now.
		AddLazy("Tracy", () => new GameDevTabTracy());
		if (GameTracy.Enabled)
		{
			AddLazy("Tracy zones", () => new GameDevTabTracyZones());
			AddLazy("Tracy samples", () => new GameDevTabTracySamples());
			AddLazy("Tracy plots", () => new GameDevTabTracyPlots());
			AddLazy("Tracy locks & memory", () => new GameDevTabTracyLocks());
		}

		RegisterSubtreePopups(_window);
	}

	private void AddLazy(string title, System.Func<GameDevTab> factory)
	{
		if (_container is null)
		{
			return;
		}

		if (ShouldEagerlyBuildTab(_container.GetTabCount()))
		{
			Add(factory());
			return;
		}

		_container.AddChild(new LazyTabHost(title, factory));
	}

	private GameDevTab? EnsureTabMaterialized(int tabIndex)
	{
		if (_container is null || tabIndex < 0 || tabIndex >= _container.GetTabCount())
		{
			return null;
		}

		return EnsureTabMaterialized(_container.GetTabControl(tabIndex));
	}

	private GameDevTab? EnsureTabMaterialized(Control? control)
	{
		if (control is GameDevTab direct)
		{
			return direct;
		}

		if (control is LazyTabHost host)
		{
			bool fresh = host.Materialized is null;
			GameDevTab built = host.Materialize();
			if (fresh)
			{
				_tabs.Add(built);
				_sinceRefresh[built] = double.MaxValue;
				RegisterSubtreePopups(built);
			}
			return built;
		}

		return null;
	}

	private void Add(GameDevTab tab)
	{
		tab.Name = tab.Title;
		_tabs.Add(tab);
		_sinceRefresh[tab] = double.MaxValue;
		_container!.AddChild(tab);
	}

	private static bool IsToggle(InputEvent @event) =>
		@event is InputEventKey { Pressed: true, Echo: false, Keycode: Key.F6 };

	/// <summary>Whether the diagnostic window is currently visible.</summary>
	public bool IsOpen => _window is { Visible: true };

	/// <summary>Automatically pins the dev menu when Freeze Culling Free-Cam starts so flying around keeps the panel usable.</summary>
	public void PinForFreeCam()
	{
		if (!_pinned)
		{
			_pinned = true;
			if (_pin is not null)
			{
				_pin.SetPressedNoSignal(true);
			}
			UpdateChromeState();
		}
	}

	private bool Open => IsOpen;

	private void OnSceneNodeAdded(Node node)
	{
		if (_window is null || !GodotObject.IsInstanceValid(_window) || !GodotObject.IsInstanceValid(node))
		{
			return;
		}

		if (ReferenceEquals(node, _window) || _window.IsAncestorOf(node))
		{
			RegisterControlPopups(node);
		}
	}

	private void RegisterSubtreePopups(Node root)
	{
		if (!GodotObject.IsInstanceValid(root))
		{
			return;
		}

		RegisterControlPopups(root);
		foreach (Node child in root.GetChildren())
		{
			RegisterSubtreePopups(child);
		}
	}

	private void RegisterControlPopups(Node node)
	{
		if (node is OptionButton opt && opt.GetPopup() is { } optPopup)
		{
			TrackPopup(optPopup);
		}
		if (node is MenuButton menu && menu.GetPopup() is { } menuPopup)
		{
			TrackPopup(menuPopup);
		}
		if (node is Popup popup)
		{
			TrackPopup(popup);
		}
	}

	private void TrackPopup(Popup popup)
	{
		if (!GodotObject.IsInstanceValid(popup) || !_trackedPopups.Add(popup))
		{
			return;
		}

		popup.AboutToPopup += () => OnPopupOpened(popup);
		popup.VisibilityChanged += () =>
		{
			if (popup.Visible)
			{
				OnPopupOpened(popup);
			}
			else
			{
				OnPopupClosed();
			}
		};
		popup.PopupHide += OnPopupClosed;
		popup.TreeExiting += () =>
		{
			_trackedPopups.Remove(popup);
			UpdateInputCaptureState();
		};
	}

	private void OnPopupOpened(Popup popup)
	{
		if (!IsOpen || !GodotObject.IsInstanceValid(popup))
		{
			return;
		}

		BlocksInput = true;
		KeyboardCaptured = true;
		GameInput.ReleasePlayButtons();
		UpdateInputCaptureState();
	}

	private void OnPopupClosed()
	{
		_lastPopupHideFrame = Engine.GetProcessFrames();
		UpdateInputCaptureState();
		if (IsOpen)
		{
			Callable.From(RestoreFocusAfterPopup).CallDeferred();
		}
	}

	private void RestoreFocusAfterPopup()
	{
		if (IsOpen && _window is not null && GodotObject.IsInstanceValid(_window) && !HasActivePopup())
		{
			_window.GrabFocus();
			UpdateInputCaptureState();
		}
	}

	private bool HasActivePopup()
	{
		if (_trackedPopups.Count == 0)
		{
			return false;
		}

		bool active = false;
		_deadPopups.Clear();
		foreach (Window popup in _trackedPopups)
		{
			if (!GodotObject.IsInstanceValid(popup))
			{
				_deadPopups.Add(popup);
				continue;
			}

			if (popup.Visible || popup.HasFocus())
			{
				active = true;
			}
		}

		if (_deadPopups.Count > 0)
		{
			foreach (Window dead in _deadPopups)
			{
				_trackedPopups.Remove(dead);
			}
			_deadPopups.Clear();
		}

		return active;
	}

	private void UpdateInputCaptureState()
	{
		bool open = IsOpen;
		bool popupOpen = open && HasActivePopup();
		bool justClosedPopup = open && _lastPopupHideFrame != 0 && Engine.GetProcessFrames() <= _lastPopupHideFrame + 1;
		bool hasFocus = open && _window is not null && _window.HasFocus();
		BlocksInput = ShouldBlockGameInput(open, _pinned, hasFocus, popupOpen || justClosedPopup);
		KeyboardCaptured = BlocksInput ||
			(open && hasFocus && _window!.GuiGetFocusOwner() is LineEdit or TextEdit or CodeEdit);
	}

	private void UpdateChromeState()
	{
		if (_clickCatcher is not null)
		{
			_clickCatcher.Visible = IsOpen && !_pinned;
		}

		if (_hint is not null)
		{
			_hint.Text = _pinned
				? "Pinned — click game to play, F6 to close"
				: "Click outside, Esc, or F6 to close";
		}

		UpdateInputCaptureState();
	}

	private void Close()
	{
		if (_window is null)
		{
			return;
		}

		foreach (Window popup in _trackedPopups)
		{
			if (GodotObject.IsInstanceValid(popup) && popup.Visible)
			{
				popup.Hide();
			}
		}

		_lastPopupHideFrame = 0;
		_window.Hide();
		if (_clickCatcher is not null)
		{
			_clickCatcher.Visible = false;
		}

		WindowOpen = false;
		BlocksInput = false;
		KeyboardCaptured = false;
		GameInput.ReleasePlayButtons();
	}

	public override void _Input(InputEvent @event)
	{
		if (!IsToggle(@event))
		{
			return;
		}

		Toggle();
		GetViewport().SetInputAsHandled();
	}

	/// <summary>Uses the same open, refresh and keyboard-release lifecycle for keyboard and touch.</summary>
	public void Toggle()
	{
		EnsureWindow();
		if (_window is null) return;
		if (Open)
		{
			Close();
		}
		else
		{
			_window.Show();
			_window.GrabFocus();
			WindowOpen = true;
			if (_clickCatcher is not null)
			{
				_clickCatcher.Visible = !_pinned;
			}

			BlocksInput = ShouldBlockGameInput(true, _pinned, true);
			KeyboardCaptured = BlocksInput;
			GameInput.ReleasePlayButtons();
			UpdateChromeState();
			foreach (GameDevTab tab in _tabs)
			{
				_sinceRefresh[tab] = double.MaxValue;
			}
		}

	}

	/// <summary>Releases keyboard capture when the scene owning the diagnostic window ends.</summary>
	public override void _ExitTree()
	{
		if (_treeNodeAddedHooked && GetTree() is { } tree)
		{
			tree.NodeAdded -= OnSceneNodeAdded;
			_treeNodeAddedHooked = false;
		}

		_trackedPopups.Clear();
		_deadPopups.Clear();
		_lastPopupHideFrame = 0;
		WindowOpen = false;
		BlocksInput = false;
		KeyboardCaptured = false;
	}

	public override void _Process(double delta)
	{
		if (!Open || _container is null)
		{
			return;
		}

		UpdateInputCaptureState();

		foreach (GameDevTab tab in _tabs)
		{
			tab.Tick(delta);
		}

		if (EnsureTabMaterialized(_container.GetCurrentTabControl()) is GameDevTab current)
		{
			double since = _sinceRefresh[current] + delta;
			if (since >= current.RefreshSeconds)
			{
				since = 0.0;
				current.Refresh();
			}

			_sinceRefresh[current] = since;
		}
	}
}

/// <summary>One page of the dev menu.</summary>
public abstract partial class GameDevTab : VBoxContainer
{
	/// <summary>The tab's caption.</summary>
	public abstract string Title { get; }

	/// <summary>How often <see cref="Refresh"/> runs while this tab is on screen.</summary>
	public virtual double RefreshSeconds => 0.5;

	/// <summary>Re-reads the tab's sources. Only while the tab is the one showing.</summary>
	public abstract void Refresh();

	/// <summary>
	/// The game's viewport — the root, where the world draws. A tab's own
	/// <see cref="Node.GetViewport"/> is the menu's embedded window, which draws only the menu.
	/// </summary>
	protected Viewport GameViewportNode => GetTree().Root;

	/// <summary>Every frame the menu is open, whichever tab shows — for sampled history.</summary>
	public virtual void Tick(double delta)
	{
	}

	/// <summary>A dimmed caption above a section.</summary>
	protected Label Section(string text)
	{
		var label = new Label { Text = text, Modulate = new Color(0.7f, 0.85f, 1f) };
		label.AddThemeFontSizeOverride("font_size", 15);
		AddChild(label);
		return label;
	}

	/// <summary>A monospaced multi-line readout.</summary>
	protected static Label Readout()
	{
		var label = new Label();
		label.AddThemeFontOverride("font", new SystemFont { FontNames = new[] { "monospace" } });
		label.AddThemeFontSizeOverride("font_size", 14);
		return label;
	}
}
