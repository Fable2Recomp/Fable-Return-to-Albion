using System;
using System.Collections.Generic;
using Godot;
using Refii.Core;
using Refii.Host;
using Refii.Mods;

namespace Refii.Game;

/// <summary>
/// In-game Lua testing &amp; REPL terminal tab in the F6 dev menu: curated per-title Quick Actions
/// (God Mode, healing, gold/XP, time of day, entity spawner) on the left and a full interactive
/// Lua 5.1 terminal running inside the guest game VM on the right.
/// </summary>
public partial class GameDevTabLua : GameDevTab
{
	public override string Title => "Lua";

	public override double RefreshSeconds => 0.5;

	private const double EvalTimeoutSeconds = 3.0;

	private static readonly Font MonoFont = new SystemFont { FontNames = new[] { "monospace" } };

	private sealed record PendingEval(
		long EvalId,
		ulong SeqBefore,
		string Label,
		double Elapsed,
		bool ReceivedConsole);

	private readonly Label _vmStatus = new();
	private readonly RichTextLabel _output = new()
	{
		BbcodeEnabled = true,
		SelectionEnabled = true,
		ScrollFollowing = true,
		SizeFlagsVertical = SizeFlags.ExpandFill,
		SizeFlagsHorizontal = SizeFlags.ExpandFill,
	};
	private readonly TextEdit _input = new()
	{
		PlaceholderText = "Lua expression or chunk (Enter = Run, Shift+Enter = Newline, Up/Down = History)…",
		CustomMinimumSize = new Vector2(0, 72),
		SizeFlagsHorizontal = SizeFlags.ExpandFill,
		WrapMode = TextEdit.LineWrappingMode.Boundary,
	};
	private readonly Button _runBtn = new() { Text = "Run" };

	private readonly GameDevLuaRunner.ConsoleAssembler _assembler = new();
	private readonly GameDevLuaRunner.LuaCommandHistory _history = new(100);
	private readonly List<PendingEval> _pending = new();
	private readonly Dictionary<string, bool> _toggleStates = new(StringComparer.Ordinal);
	private readonly HashSet<string> _collapsedSections = new(StringComparer.Ordinal);
	private readonly List<string> _plainLog = new();

	private long _nextEvalId = 1;
	private bool _subscribed;

	public GameDevTabLua()
	{
		AddThemeConstantOverride("separation", 6);

		var split = new HSplitContainer
		{
			SizeFlagsVertical = SizeFlags.ExpandFill,
			SizeFlagsHorizontal = SizeFlags.ExpandFill,
			SplitOffsets = new[] { 300 },
		};
		AddChild(split);

		split.AddChild(BuildQuickActionsPane());
		split.AddChild(BuildTerminalPane());

		AppendInfo("Game Lua Terminal ready. Runs chunks in the guest game VM (same target as @game).");
	}

	public override void _EnterTree()
	{
		if (!_subscribed)
		{
			ModLuaLane.ConsoleReceived += OnConsoleSignal;
			_subscribed = true;
		}
	}

	public override void _ExitTree()
	{
		if (_subscribed)
		{
			ModLuaLane.ConsoleReceived -= OnConsoleSignal;
			_subscribed = false;
		}
	}

	private Control BuildQuickActionsPane()
	{
		var pane = new VBoxContainer
		{
			CustomMinimumSize = new Vector2(280, 0),
			SizeFlagsVertical = SizeFlags.ExpandFill,
		};
		pane.AddThemeConstantOverride("separation", 6);

		GameDevLuaTitleKit kit = Engine_TitleGame.Active.DevLuaKit();
		bool hasTeleport = kit.BuildTeleportLevelChunk is not null || !string.IsNullOrEmpty(kit.ReloadLevelChunk);
		bool hasSpawn = kit.BuildSpawnChunk is not null || kit.BuildGiveItemChunk is not null;

		if (kit.Presets.Count == 0 && !hasTeleport && !hasSpawn)
		{
			pane.AddChild(new Label
			{
				Text = "No presets registered for this title.\nUse the Lua terminal on the right.",
				AutowrapMode = TextServer.AutowrapMode.WordSmart,
			});
			return pane;
		}

		// Collect top-level tabs preserving declaration order.
		var tabNames = new List<string>();
		var tabPresets = new Dictionary<string, List<GameDevLuaPreset>>(StringComparer.Ordinal);
		void EnsureTab(string name)
		{
			if (!tabPresets.ContainsKey(name))
			{
				tabPresets[name] = new List<GameDevLuaPreset>();
				tabNames.Add(name);
			}
		}

		foreach (GameDevLuaPreset preset in kit.Presets)
		{
			string tab = string.IsNullOrEmpty(preset.Tab) ? "General" : preset.Tab;
			EnsureTab(tab);
			tabPresets[tab].Add(preset);
		}
		if (hasTeleport)
		{
			EnsureTab("World");
		}
		if (hasSpawn)
		{
			EnsureTab("Spawn");
		}

		var tabBar = new HBoxContainer();
		tabBar.AddThemeConstantOverride("separation", 4);
		var tabButtons = new Dictionary<string, Button>(StringComparer.Ordinal);
		var tabBodies = new Dictionary<string, ScrollContainer>(StringComparer.Ordinal);
		string activeTab = tabNames[0];

		void SelectTab(string selected)
		{
			activeTab = selected;
			foreach (string name in tabNames)
			{
				bool active = string.Equals(name, selected, StringComparison.Ordinal);
				if (tabButtons.TryGetValue(name, out Button? btn))
				{
					btn.ButtonPressed = active;
				}
				if (tabBodies.TryGetValue(name, out ScrollContainer? body))
				{
					body.Visible = active;
				}
			}
		}

		if (tabNames.Count > 1)
		{
			pane.AddChild(tabBar);
		}

		foreach (string tabName in tabNames)
		{
			var tabBtn = new Button
			{
				Text = tabName,
				ToggleMode = true,
				ButtonPressed = string.Equals(tabName, activeTab, StringComparison.Ordinal),
				SizeFlagsHorizontal = SizeFlags.ExpandFill,
			};
			tabBtn.Pressed += () => SelectTab(tabName);
			tabButtons[tabName] = tabBtn;
			tabBar.AddChild(tabBtn);

			var scroll = new ScrollContainer
			{
				SizeFlagsVertical = SizeFlags.ExpandFill,
				SizeFlagsHorizontal = SizeFlags.ExpandFill,
				HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled,
				Visible = string.Equals(tabName, activeTab, StringComparison.Ordinal),
			};
			tabBodies[tabName] = scroll;
			pane.AddChild(scroll);

			var margin = new MarginContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
			margin.AddThemeConstantOverride("margin_right", 6);
			scroll.AddChild(margin);

			var col = new VBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
			col.AddThemeConstantOverride("separation", 6);
			margin.AddChild(col);

			// Group presets by category within this tab.
			var categories = new List<(string Name, List<GameDevLuaPreset> Items)>();
			var byName = new Dictionary<string, List<GameDevLuaPreset>>(StringComparer.Ordinal);
			foreach (GameDevLuaPreset preset in tabPresets[tabName])
			{
				if (!byName.TryGetValue(preset.Category, out List<GameDevLuaPreset>? list))
				{
					list = new List<GameDevLuaPreset>();
					byName[preset.Category] = list;
					categories.Add((preset.Category, list));
				}

				list.Add(preset);
			}

			foreach ((string catName, List<GameDevLuaPreset> items) in categories)
			{
				VBoxContainer sectionBody = AddCollapsibleSection(col, $"{tabName}:{catName}", catName, items.Count);
				foreach (GameDevLuaPreset preset in items)
				{
					if (preset.OffLuaChunk is not null)
					{
						bool state = _toggleStates.TryGetValue(preset.Id, out bool saved)
							? saved
							: preset.DefaultOn;
						_toggleStates[preset.Id] = state;

						var toggle = new Button
						{
							Text = $"{preset.Label}: {(state ? "ON" : "OFF")}",
							TooltipText = preset.Description,
							ToggleMode = true,
							ButtonPressed = state,
							SizeFlagsHorizontal = SizeFlags.ExpandFill,
						};
						toggle.Pressed += () =>
						{
							bool next = toggle.ButtonPressed;
							_toggleStates[preset.Id] = next;
							toggle.Text = $"{preset.Label}: {(next ? "ON" : "OFF")}";
							if (string.Equals(preset.Id, "free_cam", StringComparison.Ordinal))
							{
								Engine_FreeCamera.DevFreeCamActive = next;
							}
							string chunk = next ? preset.LuaChunk : preset.OffLuaChunk;
							ExecuteLua(chunk, $"{preset.Label} -> {(next ? "ON" : "OFF")}", addToHistory: false);
						};
						sectionBody.AddChild(toggle);
					}
					else
					{
						var btn = new Button
						{
							Text = preset.Label,
							TooltipText = preset.Description,
							SizeFlagsHorizontal = SizeFlags.ExpandFill,
						};
						btn.Pressed += () => ExecuteLua(preset.LuaChunk, preset.Label, addToHistory: false);
						sectionBody.AddChild(btn);
					}
				}
			}

			if (string.Equals(tabName, "World", StringComparison.Ordinal) && hasTeleport)
			{
				BuildLevelTeleportSection(col, kit);
			}

			if (string.Equals(tabName, "Spawn", StringComparison.Ordinal))
			{
				if (kit.BuildSpawnChunk is not null)
				{
					BuildEntitySpawnerSection(col, kit);
				}
				if (kit.BuildGiveItemChunk is not null)
				{
					BuildItemSpawnerSection(col, kit);
				}
			}
		}

		return pane;
	}

	private VBoxContainer AddCollapsibleSection(VBoxContainer parent, string sectionKey, string title, int? count = null)
	{
		bool collapsed = _collapsedSections.Contains(sectionKey);
		string suffix = count.HasValue ? $" ({count.Value})" : string.Empty;
		var headerBtn = new Button
		{
			Text = $"{(collapsed ? "\u25B8" : "\u25BE")} {title}{suffix}",
			Alignment = HorizontalAlignment.Left,
			SizeFlagsHorizontal = SizeFlags.ExpandFill,
		};
		headerBtn.AddThemeFontSizeOverride("font_size", 14);
		headerBtn.AddThemeColorOverride("font_color", new Color(0.75f, 0.88f, 1f));
		parent.AddChild(headerBtn);

		var body = new VBoxContainer
		{
			Visible = !collapsed,
			SizeFlagsHorizontal = SizeFlags.ExpandFill,
		};
		body.AddThemeConstantOverride("separation", 5);
		parent.AddChild(body);

		headerBtn.Pressed += () =>
		{
			bool nowCollapsed = _collapsedSections.Add(sectionKey);
			if (!nowCollapsed)
			{
				_collapsedSections.Remove(sectionKey);
			}

			body.Visible = !nowCollapsed;
			headerBtn.Text = $"{(nowCollapsed ? "\u25B8" : "\u25BE")} {title}{suffix}";
		};

		return body;
	}

	private void BuildLevelTeleportSection(VBoxContainer col, GameDevLuaTitleKit kit)
	{
		VBoxContainer body = AddCollapsibleSection(col, "World:Level Teleport", "Level Teleport", kit.Levels?.Count);

		var levelEdit = new LineEdit
		{
			PlaceholderText = "Level key (e.g. BWSMarket)…",
			SizeFlagsHorizontal = SizeFlags.ExpandFill,
		};
		string currentWorld = "Albion";

		if (kit.Levels is { Count: > 0 } levels)
		{
			var levelOpt = new OptionButton
			{
				SizeFlagsHorizontal = SizeFlags.ExpandFill,
				FitToLongestItem = false,
				TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis,
			};
			for (int i = 0; i < levels.Count; ++i)
			{
				levelOpt.AddItem(levels[i].Label, i);
			}

			levelEdit.Text = levels[0].LevelKey;
			currentWorld = levels[0].World;
			levelOpt.ItemSelected += idx =>
			{
				int i = (int)idx;
				if (i >= 0 && i < levels.Count)
				{
					levelEdit.Text = levels[i].LevelKey;
					currentWorld = levels[i].World;
				}
			};
			body.AddChild(levelOpt);
		}

		body.AddChild(levelEdit);

		var row = new HBoxContainer();
		row.AddThemeConstantOverride("separation", 6);

		if (kit.BuildTeleportLevelChunk is not null)
		{
			var tpBtn = new Button
			{
				Text = "Teleport",
				TooltipText = "Load the selected level (Debug.LoadLevel).",
				SizeFlagsHorizontal = SizeFlags.ExpandFill,
			};
			tpBtn.Pressed += () =>
			{
				string key = levelEdit.Text.Trim();
				if (key.Length == 0)
				{
					AppendError("Enter a level key to teleport to.");
					return;
				}

				ExecuteLua(kit.BuildTeleportLevelChunk(currentWorld, key), $"Teleport -> {key}", addToHistory: false);
			};
			row.AddChild(tpBtn);
		}

		if (!string.IsNullOrEmpty(kit.ReloadLevelChunk))
		{
			var reloadBtn = new Button
			{
				Text = "Reload Level",
				TooltipText = "Reload the current level (Debug.ReloadCurrentLevel).",
			};
			reloadBtn.Pressed += () => ExecuteLua(kit.ReloadLevelChunk!, "Reload Current Level", addToHistory: false);
			row.AddChild(reloadBtn);
		}

		body.AddChild(row);
	}

	private void BuildEntitySpawnerSection(VBoxContainer col, GameDevLuaTitleKit kit)
	{
		VBoxContainer body = AddCollapsibleSection(col, "Spawn:Entity Spawner", "Entity Spawner");

		var recordEdit = new LineEdit
		{
			PlaceholderText = "Entity record name…",
			SizeFlagsHorizontal = SizeFlags.ExpandFill,
		};

		if (kit.Spawns.Count > 0)
		{
			var spawnOpt = new OptionButton
			{
				SizeFlagsHorizontal = SizeFlags.ExpandFill,
				FitToLongestItem = false,
				TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis,
			};
			for (int i = 0; i < kit.Spawns.Count; ++i)
			{
				spawnOpt.AddItem(kit.Spawns[i].Label, i);
			}

			recordEdit.Text = kit.Spawns[0].RecordName;
			spawnOpt.ItemSelected += idx =>
			{
				int i = (int)idx;
				if (i >= 0 && i < kit.Spawns.Count)
				{
					recordEdit.Text = kit.Spawns[i].RecordName;
				}
			};
			body.AddChild(spawnOpt);
		}

		body.AddChild(recordEdit);

		var spawnRow = new HBoxContainer();
		spawnRow.AddThemeConstantOverride("separation", 6);

		var spawnBtn = new Button
		{
			Text = "Spawn",
			SizeFlagsHorizontal = SizeFlags.ExpandFill,
		};
		spawnBtn.Pressed += () =>
		{
			string rec = recordEdit.Text.Trim();
			if (rec.Length == 0)
			{
				AppendError("Enter an entity record name to spawn.");
				return;
			}

			ExecuteLua(kit.BuildSpawnChunk!(rec), $"Spawn {rec}", addToHistory: false);
		};
		spawnRow.AddChild(spawnBtn);

		if (!string.IsNullOrEmpty(kit.ClearSpawnsChunk))
		{
			var clearBtn = new Button { Text = "Despawn All" };
			clearBtn.TooltipText = "Destroy all entities spawned from this menu.";
			clearBtn.Pressed += () => ExecuteLua(kit.ClearSpawnsChunk!, "Despawn All", addToHistory: false);
			spawnRow.AddChild(clearBtn);
		}

		body.AddChild(spawnRow);
	}

	private void BuildItemSpawnerSection(VBoxContainer col, GameDevLuaTitleKit kit)
	{
		VBoxContainer body = AddCollapsibleSection(col, "Spawn:Item Spawner", "Item Spawner", kit.Items?.Count);

		var itemEdit = new LineEdit
		{
			PlaceholderText = "Item record name…",
			SizeFlagsHorizontal = SizeFlags.ExpandFill,
		};

		if (kit.Items is { Count: > 0 } items)
		{
			var itemOpt = new OptionButton
			{
				SizeFlagsHorizontal = SizeFlags.ExpandFill,
				FitToLongestItem = false,
				TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis,
			};
			for (int i = 0; i < items.Count; ++i)
			{
				itemOpt.AddItem(items[i].Label, i);
			}

			itemEdit.Text = items[0].RecordName;
			itemOpt.ItemSelected += idx =>
			{
				int i = (int)idx;
				if (i >= 0 && i < items.Count)
				{
					itemEdit.Text = items[i].RecordName;
				}
			};
			body.AddChild(itemOpt);
		}

		body.AddChild(itemEdit);

		var row = new HBoxContainer();
		row.AddThemeConstantOverride("separation", 6);

		var qty = new SpinBox
		{
			MinValue = 1,
			MaxValue = 999,
			Step = 1,
			Value = 1,
			Prefix = "Qty: ",
			CustomMinimumSize = new Vector2(96, 0),
		};
		row.AddChild(qty);

		var giveBtn = new Button
		{
			Text = "Give Item",
			TooltipText = "Add the specified item to player 1's hero inventory.",
			SizeFlagsHorizontal = SizeFlags.ExpandFill,
		};
		giveBtn.Pressed += () =>
		{
			string rec = itemEdit.Text.Trim();
			if (rec.Length == 0)
			{
				AppendError("Enter an item record name to give.");
				return;
			}

			int count = Math.Clamp((int)qty.Value, 1, 999);
			ExecuteLua(kit.BuildGiveItemChunk!(rec, count), $"Give {rec} x{count}", addToHistory: false);
		};
		row.AddChild(giveBtn);

		body.AddChild(row);
	}

	private Control BuildTerminalPane()
	{
		var col = new VBoxContainer
		{
			SizeFlagsVertical = SizeFlags.ExpandFill,
			SizeFlagsHorizontal = SizeFlags.ExpandFill,
		};
		col.AddThemeConstantOverride("separation", 6);

		// Top bar
		var bar = new HBoxContainer();
		bar.AddThemeConstantOverride("separation", 6);

		_vmStatus.SizeFlagsHorizontal = SizeFlags.ExpandFill;
		_vmStatus.AddThemeFontSizeOverride("font_size", 13);
		bar.AddChild(_vmStatus);

		var copyBtn = new Button { Text = "Copy Output" };
		copyBtn.Pressed += () => DisplayServer.ClipboardSet(string.Join('\n', _plainLog));
		bar.AddChild(copyBtn);

		var clearBtn = new Button { Text = "Clear" };
		clearBtn.Pressed += () =>
		{
			_output.Clear();
			_plainLog.Clear();
		};
		bar.AddChild(clearBtn);
		col.AddChild(bar);

		// Output panel
		var outputPanel = new PanelContainer
		{
			SizeFlagsVertical = SizeFlags.ExpandFill,
			SizeFlagsHorizontal = SizeFlags.ExpandFill,
		};
		var outStyle = new StyleBoxFlat
		{
			BgColor = new Color(0.03f, 0.035f, 0.045f, 0.95f),
			BorderColor = new Color(0.2f, 0.25f, 0.32f, 0.8f),
			ContentMarginLeft = 8,
			ContentMarginRight = 8,
			ContentMarginTop = 6,
			ContentMarginBottom = 6,
		};
		outStyle.SetBorderWidthAll(1);
		outputPanel.AddThemeStyleboxOverride("panel", outStyle);

		_output.AddThemeFontOverride("normal_font", MonoFont);
		_output.AddThemeFontOverride("bold_font", MonoFont);
		_output.AddThemeFontSizeOverride("normal_font_size", 13);
		outputPanel.AddChild(_output);
		col.AddChild(outputPanel);

		// Input row
		var inputRow = new HBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
		inputRow.AddThemeConstantOverride("separation", 6);

		_input.AddThemeFontOverride("font", MonoFont);
		_input.AddThemeFontSizeOverride("font_size", 13);
		_input.GuiInput += OnInputGuiEvent;
		inputRow.AddChild(_input);

		_runBtn.CustomMinimumSize = new Vector2(72, 0);
		_runBtn.Pressed += SubmitInput;
		inputRow.AddChild(_runBtn);
		col.AddChild(inputRow);

		return col;
	}

	private void OnInputGuiEvent(InputEvent @event)
	{
		if (@event is not InputEventKey { Pressed: true } key)
		{
			return;
		}

		bool isEnter = key.Keycode is Key.Enter or Key.KpEnter;
		if (isEnter && (key.CtrlPressed || !key.ShiftPressed))
		{
			SubmitInput();
			_input.AcceptEvent();
			return;
		}

		if (key.Keycode == Key.Up && _input.GetCaretLine() == 0)
		{
			if (_history.Previous(_input.Text) is { } prev)
			{
				_input.Text = prev;
				_input.SetCaretLine(_input.GetLineCount() - 1);
				_input.SetCaretColumn(_input.GetLine(_input.GetLineCount() - 1).Length);
				_input.AcceptEvent();
			}
		}
		else if (key.Keycode == Key.Down && _input.GetCaretLine() >= _input.GetLineCount() - 1)
		{
			if (_history.Next() is { } next)
			{
				_input.Text = next;
				_input.SetCaretLine(_input.GetLineCount() - 1);
				_input.SetCaretColumn(_input.GetLine(_input.GetLineCount() - 1).Length);
				_input.AcceptEvent();
			}
		}
	}

	private void SubmitInput()
	{
		string code = _input.Text.Trim();
		if (code.Length == 0)
		{
			return;
		}

		_input.Text = string.Empty;
		ExecuteLua(code, code, addToHistory: true);
	}

	private void ExecuteLua(string userCode, string displayLabel, bool addToHistory)
	{
		if (addToHistory)
		{
			_history.Add(userCode);
		}

		AppendCommand(displayLabel);

		if (HostBridge.TryGetAbiVersion() is null || !HostBridge.IsGuestUp)
		{
			AppendError("Guest is not running.");
			return;
		}

		long evalId = _nextEvalId++;
		string wrapped = GameDevLuaRunner.BuildEvalChunk(evalId, userCode);
		ulong seqBefore = HostBridge.DebugCallResult()?.Seq ?? 0;
		uint queued = HostBridge.PostFrontEndAction("debug-gamelua:" + wrapped);
		if (queued == 0)
		{
			AppendError("Could not queue Lua action to guest tick pump.");
			return;
		}

		_pending.Add(new PendingEval(evalId, seqBefore, displayLabel, 0.0, false));
	}

	private void OnConsoleSignal(string payload)
	{
		if (_assembler.Push(payload) is not { } msg)
		{
			return;
		}

		for (int i = _pending.Count - 1; i >= 0; --i)
		{
			if (_pending[i].EvalId == msg.EvalId)
			{
				_pending[i] = _pending[i] with { ReceivedConsole = true };
				break;
			}
		}

		switch (msg.Kind)
		{
			case DevLuaOutputKind.Stdout:
				AppendLine(msg.Text, "#e6edf3");
				break;
			case DevLuaOutputKind.Return:
				AppendLine("=> " + msg.Text, "#8be9a8");
				break;
			case DevLuaOutputKind.Error:
				AppendError(msg.Text);
				break;
			case DevLuaOutputKind.Done:
				RemovePending(msg.EvalId);
				break;
		}
	}

	public override void Tick(double delta)
	{
		if (_pending.Count == 0)
		{
			return;
		}

		var result = HostBridge.DebugCallResult();
		for (int i = _pending.Count - 1; i >= 0; --i)
		{
			PendingEval p = _pending[i];
			double elapsed = p.Elapsed + delta;

			if (result is { } r && r.Seq > p.SeqBefore)
			{
				if (r.R3 == 0 && !p.ReceivedConsole)
				{
					AppendError(string.IsNullOrEmpty(r.Note) ? "No active game Lua VM (load into a save first)." : r.Note);
					_assembler.ClearFor(p.EvalId);
					_pending.RemoveAt(i);
					continue;
				}

				if (elapsed >= 0.5 && p.ReceivedConsole)
				{
					_pending.RemoveAt(i);
					continue;
				}
			}

			if (elapsed >= EvalTimeoutSeconds)
			{
				if (!p.ReceivedConsole)
				{
					AppendError("Timed out waiting for game Lua VM response.");
				}

				_assembler.ClearFor(p.EvalId);
				_pending.RemoveAt(i);
				continue;
			}

			_pending[i] = p with { Elapsed = elapsed };
		}
	}

	public override void Refresh()
	{
		if (HostBridge.TryGetAbiVersion() is null || !HostBridge.IsGuestUp)
		{
			_vmStatus.Text = "Game VM: Guest offline";
			_vmStatus.Modulate = new Color(0.95f, 0.55f, 0.5f);
		}
		else if (!HostBridge.IsInGame)
		{
			_vmStatus.Text = "Game VM: Front end (load a save to run gameplay Lua)";
			_vmStatus.Modulate = new Color(0.95f, 0.8f, 0.45f);
		}
		else
		{
			_vmStatus.Text = "Game VM: Ready (in game)";
			_vmStatus.Modulate = new Color(0.55f, 0.92f, 0.65f);
		}
	}

	private void RemovePending(long evalId)
	{
		for (int i = _pending.Count - 1; i >= 0; --i)
		{
			if (_pending[i].EvalId == evalId)
			{
				_pending.RemoveAt(i);
			}
		}
	}

	private void AppendCommand(string text) => AppendLine("> " + text, "#79c0ff");
	private void AppendInfo(string text) => AppendLine(text, "#8b949e");
	private void AppendError(string text) => AppendLine("[error] " + text, "#ff7b72");

	private void AppendLine(string text, string hexColor)
	{
		_plainLog.Add(text);
		if (_plainLog.Count > 500)
		{
			_plainLog.RemoveRange(0, _plainLog.Count - 400);
		}

		string escaped = text.Replace("[", "[lb]");
		_output.AppendText($"[color={hexColor}]{escaped}[/color]\n");
	}
}
