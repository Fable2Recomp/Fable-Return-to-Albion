using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Godot;
using Refii.Assets;
using Refii.Core;
using Refii.Gdb;
using Refii.Host;
using Refii.Level;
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

	private static GameGuestHold? _worldPauseHold;
	public static bool WorldPaused => _worldPauseHold is not null;

	public static void ReleaseWorldPause()
	{
		if (_worldPauseHold is not null)
		{
			_worldPauseHold.Release();
			_worldPauseHold = null;
		}

		Engine_StatedPause.HostHold = false;
	}

	private long _nextEvalId = 1;
	private bool _subscribed;
	private Button? _worldPauseToggle;
	private int _catalogMountGen = -1;
	private bool _gdbRecordsLoaded;
	private Action? _refreshLevelCatalog;
	private Action? _refreshEntitySpawner;
	private Action? _refreshItemSpawner;
	private List<SpawnerCatalogEntry>? _cachedCreatures;
	private List<SpawnerCatalogEntry>? _cachedItems;
	private int _cachedSpawnerMountGen = -1;
	private bool _cachedSpawnerFable3;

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
						bool isPausePreset = string.Equals(preset.Id, "speed_pause", StringComparison.Ordinal);
						bool state = isPausePreset
							? WorldPaused
							: _toggleStates.TryGetValue(preset.Id, out bool saved)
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
						if (isPausePreset)
						{
							_worldPauseToggle = toggle;
						}
						toggle.Pressed += () =>
						{
							bool next = toggle.ButtonPressed;
							if (isPausePreset)
							{
								if (next)
								{
									_worldPauseHold ??= GameGuestHold.Take(null, GameSession.Current);
									if (_worldPauseHold is null)
									{
										toggle.ButtonPressed = false;
										toggle.Text = $"{preset.Label}: OFF";
										_toggleStates[preset.Id] = false;
										AppendError("No active game session to pause.");
										return;
									}
									Engine_StatedPause.HostHold = true;
									AppendInfo("World simulation PAUSED (Free Camera remains active).");
								}
								else
								{
									ReleaseWorldPause();
									AppendInfo("World simulation RESUMED.");
								}
								_toggleStates[preset.Id] = next;
								toggle.Text = $"{preset.Label}: {(next ? "ON" : "OFF")}";
								return;
							}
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
						btn.Pressed += () =>
						{
							if (preset.Id is "bullet_slow" or "bullet_normal" or "bullet_fast")
							{
								EnsureWorldUnpausedForLua();
							}
							if (string.Equals(preset.Id, "hero_pos", StringComparison.Ordinal) &&
								GameWhereabouts.Current is { } loc)
							{
								string? scen = HostBridge.GetActiveScenario() ?? HostBridge.GetStartScenario();
								AppendInfo(GamePerfOverlay.FormatLocationLine(
									loc.DisplayName, loc.World, loc.LevelKey, scen, GameEntities.HeroGuestPosition));
							}
							ExecuteLua(preset.LuaChunk, preset.Label, addToHistory: false);
						};
						sectionBody.AddChild(btn);
					}
				}

				if (string.Equals(tabName, "World", StringComparison.Ordinal) &&
					string.Equals(catName, "Camera & Time", StringComparison.Ordinal))
				{
					var tpHeroBtn = new Button
					{
						Text = "Teleport Hero to Free Cam",
						TooltipText = "Teleport the hero to the current Dev Free Camera position.",
						SizeFlagsHorizontal = SizeFlags.ExpandFill,
					};
					tpHeroBtn.Pressed += TeleportHeroToFreeCam;
					sectionBody.AddChild(tpHeroBtn);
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

	private VBoxContainer AddCollapsibleSection(VBoxContainer parent, string sectionKey, string title, int? count = null) =>
		AddCollapsibleSectionWithCounter(parent, sectionKey, title, count).Body;

	private (VBoxContainer Body, Action<int?> UpdateCount) AddCollapsibleSectionWithCounter(
		VBoxContainer parent, string sectionKey, string title, int? count = null)
	{
		bool collapsed = _collapsedSections.Contains(sectionKey);
		int? currentCount = count;
		string FormatHeader(bool isCollapsed)
		{
			string suffix = currentCount.HasValue ? $" ({currentCount.Value})" : string.Empty;
			return $"{(isCollapsed ? "\u25B8" : "\u25BE")} {title}{suffix}";
		}

		var headerBtn = new Button
		{
			Text = FormatHeader(collapsed),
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
			headerBtn.Text = FormatHeader(nowCollapsed);
		};

		void UpdateCount(int? nextCount)
		{
			currentCount = nextCount;
			if (GodotObject.IsInstanceValid(headerBtn))
			{
				headerBtn.Text = FormatHeader(_collapsedSections.Contains(sectionKey));
			}
		}

		return (body, UpdateCount);
	}

	private void EnsureWorldUnpausedForLua()
	{
		if (!WorldPaused)
		{
			return;
		}

		ReleaseWorldPause();
		_toggleStates["speed_pause"] = false;
		if (_worldPauseToggle is not null && GodotObject.IsInstanceValid(_worldPauseToggle))
		{
			_worldPauseToggle.ButtonPressed = false;
			_worldPauseToggle.Text = "Game Speed: Pause (0x): OFF";
		}
	}

	private void TeleportHeroToFreeCam()
	{
		if (!Engine_FreeCamera.DevFreeCamActive || !Engine_FreeCamera.DevController.HasCaptured)
		{
			AppendError("Enable Free Camera and fly to a position first.");
			return;
		}

		EnsureWorldUnpausedForLua();
		Vector3 guest = Engine_GuestCoords.GodotToGuest(Engine_FreeCamera.DevController.Position);
		string chunk = string.Format(
			CultureInfo.InvariantCulture,
			"local h = (GetLocalHero and GetLocalHero()) or (QuestManager and QuestManager.HeroEntity); assert(h, 'no active hero'); Physics.TeleportToPosition(h, CVector3({0:0.###}, {1:0.###}, {2:0.###})); return 'Teleported hero to ({0:0.##}, {1:0.##}, {2:0.##})'",
			guest.X, guest.Y, guest.Z);
		ExecuteLua(chunk, "Teleport Hero to Free Cam", addToHistory: false);
	}

	private (List<SpawnerCatalogEntry> Creatures, List<SpawnerCatalogEntry> Items) EnsureDynamicCatalogs(GameDevLuaTitleKit kit)
	{
		int mountGen = Engine_GameAssets.Instance?.MountGeneration ?? -1;
		bool isFable3 = Engine_Title.Active == Engine_Title.Fable3;
		if (_cachedCreatures is not null &&
			_cachedItems is not null &&
			_cachedSpawnerMountGen == mountGen &&
			_cachedSpawnerFable3 == isFable3)
		{
			return (_cachedCreatures, _cachedItems);
		}

		List<GdbView> views = Engine_GameGdb.GetSupplementalViews();
		if (views.Count > 0)
		{
			GdbMulti multi = GdbMulti.Build(views);
			_cachedCreatures = GameDevSpawnerCatalog.BuildCreatureCatalog(multi);
			_cachedItems = GameDevSpawnerCatalog.BuildItemCatalog(multi, isFable3);
		}
		else
		{
			_cachedCreatures = FallbackCatalogEntries(kit.Spawns, "Creatures", "Curated");
			_cachedItems = FallbackCatalogEntries(kit.Items, "Items", "Curated");
		}

		_cachedSpawnerMountGen = mountGen;
		_cachedSpawnerFable3 = isFable3;
		return (_cachedCreatures, _cachedItems);
	}

	private static List<SpawnerCatalogEntry> FallbackCatalogEntries(
		IReadOnlyList<GameDevLuaSpawnOption>? options,
		string category,
		string subcategory)
	{
		var list = new List<SpawnerCatalogEntry>();
		if (options is null)
		{
			return list;
		}

		foreach (GameDevLuaSpawnOption opt in options)
		{
			if (string.IsNullOrWhiteSpace(opt.RecordName))
			{
				continue;
			}

			string key = opt.RecordName.Trim();
			uint hash = Engine_GameHash.Fnv1(key);
			string label = string.IsNullOrWhiteSpace(opt.Label) ? key : opt.Label.Trim();
			string search = string.Concat(label, " ", key, " ", category, " ", subcategory).ToLowerInvariant();
			list.Add(new SpawnerCatalogEntry(hash, key, key, label, category, subcategory, string.Empty, search, false));
		}

		return list;
	}

	private static string NormalizeWorldName(string raw)
	{
		if (string.IsNullOrWhiteSpace(raw))
		{
			return "Albion";
		}
		if (string.Equals(raw, "albion", StringComparison.OrdinalIgnoreCase))
		{
			return "Albion";
		}
		if (string.Equals(raw, "fable3", StringComparison.OrdinalIgnoreCase))
		{
			return "Fable3";
		}
		return char.ToUpperInvariant(raw[0]) + raw[1..];
	}

	private static string NormalizeGroupLabel(string raw)
	{
		if (string.IsNullOrWhiteSpace(raw))
		{
			return "Albion";
		}
		if (string.Equals(raw, "cavesandtombs", StringComparison.OrdinalIgnoreCase))
		{
			return "Caves & Tombs";
		}
		if (string.Equals(raw, "demondoors", StringComparison.OrdinalIgnoreCase))
		{
			return "Demon Doors";
		}
		if (string.Equals(raw, "pvp_gui", StringComparison.OrdinalIgnoreCase))
		{
			return "Sanctuary / GUI";
		}
		return NormalizeWorldName(raw);
	}

	public static IReadOnlyList<(string Group, List<GameDevLuaLevelOption> Levels)> BuildLevelCatalog(
		IReadOnlyList<LevelEntry> discovered,
		IReadOnlyList<GameDevLuaLevelOption>? fallback)
	{
		var merged = new Dictionary<string, (string LevelKey, string Label, string World, string Group, List<string> Scenarios)>(
			StringComparer.OrdinalIgnoreCase);

		if (discovered.Count > 0)
		{
			foreach (LevelEntry entry in discovered)
			{
				string world = NormalizeWorldName(entry.World);
				string group = NormalizeGroupLabel(string.IsNullOrWhiteSpace(entry.Group) ? entry.World : entry.Group);
				string key = entry.LevelPath.Replace('/', '\\');
				string dedupKey = world + "|" + key;

				if (!merged.TryGetValue(dedupKey, out var item))
				{
					string label = string.IsNullOrWhiteSpace(entry.Name) ? key : entry.Name;
					item = (key, label, world, group, new List<string>());
					merged[dedupKey] = item;
				}

				foreach (string s in entry.Scenarios)
				{
					if (!string.IsNullOrWhiteSpace(s) && !item.Scenarios.Contains(s, StringComparer.OrdinalIgnoreCase))
					{
						item.Scenarios.Add(s);
					}
				}
			}
		}
		else if (fallback is not null)
		{
			foreach (GameDevLuaLevelOption opt in fallback)
			{
				string world = NormalizeWorldName(opt.World);
				string group = NormalizeGroupLabel(opt.Group);
				string dedupKey = world + "|" + opt.LevelKey;
				if (!merged.ContainsKey(dedupKey))
				{
					var scenarios = opt.Scenarios is not null ? new List<string>(opt.Scenarios) : new List<string>();
					merged[dedupKey] = (opt.LevelKey, opt.Label, world, group, scenarios);
				}
			}
		}

		var byGroup = new Dictionary<string, List<GameDevLuaLevelOption>>(StringComparer.OrdinalIgnoreCase);
		foreach (var item in merged.Values)
		{
			if (!item.Scenarios.Contains("DefaultScenario", StringComparer.OrdinalIgnoreCase))
			{
				item.Scenarios.Insert(0, "DefaultScenario");
			}
			if (!byGroup.TryGetValue(item.Group, out List<GameDevLuaLevelOption>? list))
			{
				list = new List<GameDevLuaLevelOption>();
				byGroup[item.Group] = list;
			}
			list.Add(new GameDevLuaLevelOption(item.LevelKey, item.Label, item.World, item.Group, item.Scenarios));
		}

		var groups = new List<(string Group, List<GameDevLuaLevelOption> Levels)>();
		foreach (KeyValuePair<string, List<GameDevLuaLevelOption>> kv in byGroup)
		{
			kv.Value.Sort((a, b) => string.Compare(a.Label, b.Label, StringComparison.OrdinalIgnoreCase));
			groups.Add((kv.Key, kv.Value));
		}

		groups.Sort((a, b) =>
		{
			if (string.Equals(a.Group, "Albion", StringComparison.OrdinalIgnoreCase) &&
				!string.Equals(b.Group, "Albion", StringComparison.OrdinalIgnoreCase))
			{
				return -1;
			}
			if (!string.Equals(a.Group, "Albion", StringComparison.OrdinalIgnoreCase) &&
				string.Equals(b.Group, "Albion", StringComparison.OrdinalIgnoreCase))
			{
				return 1;
			}
			return string.Compare(a.Group, b.Group, StringComparison.OrdinalIgnoreCase);
		});

		return groups;
	}

	private void BuildLevelTeleportSection(VBoxContainer col, GameDevLuaTitleKit kit)
	{
		_catalogMountGen = Engine_GameAssets.Instance?.MountGeneration ?? -1;
		IReadOnlyList<LevelEntry> discovered = Engine_GameAssets.Instance?.DiscoveredLevels() ?? Array.Empty<LevelEntry>();
		IReadOnlyList<(string Group, List<GameDevLuaLevelOption> Levels)> catalog = BuildLevelCatalog(discovered, kit.Levels);
		int totalLevels = catalog.Sum(g => g.Levels.Count);

		(VBoxContainer body, Action<int?> updateCount) = AddCollapsibleSectionWithCounter(
			col, "World:Level Teleport", "Level Teleport", totalLevels > 0 ? totalLevels : null);

		var filterEdit = new LineEdit
		{
			PlaceholderText = "Filter levels…",
			ClearButtonEnabled = true,
			SizeFlagsHorizontal = SizeFlags.ExpandFill,
		};
		body.AddChild(filterEdit);

		var areasScroll = new ScrollContainer
		{
			CustomMinimumSize = new Vector2(0, 175),
			SizeFlagsHorizontal = SizeFlags.ExpandFill,
			HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled,
		};
		var areasBox = new VBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
		areasBox.AddThemeConstantOverride("separation", 3);
		areasScroll.AddChild(areasBox);
		body.AddChild(areasScroll);

		var levelEdit = new LineEdit
		{
			PlaceholderText = string.Equals(kit.DefaultWorld, "Fable3", StringComparison.OrdinalIgnoreCase)
				? "Level key (e.g. Albion\\BrightwallVillage or Aurora\\TheDesert)…"
				: "Level key (e.g. BWSMarket or Caves\\GargoylesCave)…",
			SizeFlagsHorizontal = SizeFlags.ExpandFill,
		};
		var scenarioOpt = new OptionButton
		{
			SizeFlagsHorizontal = SizeFlags.ExpandFill,
			FitToLongestItem = false,
			TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis,
		};
		string currentWorld = kit.DefaultWorld;
		var currentScenarios = new List<string>();

		void PopulateScenarios(IReadOnlyList<string>? scenarios)
		{
			scenarioOpt.Clear();
			currentScenarios.Clear();
			scenarioOpt.AddItem("(Keep Current / Default)", 0);
			currentScenarios.Add(string.Empty);

			int defaultIdx = 0;
			if (scenarios is not null)
			{
				foreach (string s in scenarios)
				{
					if (string.IsNullOrWhiteSpace(s))
					{
						continue;
					}
					int idx = currentScenarios.Count;
					currentScenarios.Add(s);
					scenarioOpt.AddItem(s, idx);
					if (string.Equals(s, "DefaultScenario", StringComparison.OrdinalIgnoreCase))
					{
						defaultIdx = idx;
					}
				}
			}

			scenarioOpt.Selected = defaultIdx;
		}

		void SelectLevel(GameDevLuaLevelOption opt)
		{
			levelEdit.Text = opt.LevelKey;
			currentWorld = opt.World;
			PopulateScenarios(opt.Scenarios);
		}

		if (catalog.Count > 0 && catalog[0].Levels.Count > 0)
		{
			SelectLevel(catalog[0].Levels[0]);
		}
		else
		{
			PopulateScenarios(null);
		}

		var expandedAreas = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

		void RebuildAreas()
		{
			foreach (Node child in areasBox.GetChildren())
			{
				child.QueueFree();
			}

			string q = filterEdit.Text.Trim();
			bool searching = q.Length > 0;

			foreach ((string groupName, List<GameDevLuaLevelOption> groupLevels) in catalog)
			{
				List<GameDevLuaLevelOption> matching = searching
					? groupLevels.Where(l =>
						l.Label.Contains(q, StringComparison.OrdinalIgnoreCase) ||
						l.LevelKey.Contains(q, StringComparison.OrdinalIgnoreCase)).ToList()
					: groupLevels;

				if (matching.Count == 0)
				{
					continue;
				}

				bool expanded = searching || expandedAreas.Contains(groupName);
				var areaHeader = new Button
				{
					Text = $"{(expanded ? "\u25BE" : "\u25B8")} {groupName} ({matching.Count})",
					Alignment = HorizontalAlignment.Left,
					SizeFlagsHorizontal = SizeFlags.ExpandFill,
				};
				areaHeader.AddThemeFontSizeOverride("font_size", 13);
				areasBox.AddChild(areaHeader);

				var areaBody = new VBoxContainer
				{
					Visible = expanded,
					SizeFlagsHorizontal = SizeFlags.ExpandFill,
				};
				areaBody.AddThemeConstantOverride("separation", 2);
				areasBox.AddChild(areaBody);

				areaHeader.Pressed += () =>
				{
					bool nowExpanded = !areaBody.Visible;
					if (nowExpanded)
					{
						expandedAreas.Add(groupName);
					}
					else
					{
						expandedAreas.Remove(groupName);
					}
					areaBody.Visible = nowExpanded;
					areaHeader.Text = $"{(nowExpanded ? "\u25BE" : "\u25B8")} {groupName} ({matching.Count})";
				};

				foreach (GameDevLuaLevelOption opt in matching)
				{
					string display = string.Equals(opt.Label, opt.LevelKey, StringComparison.OrdinalIgnoreCase)
						? opt.Label
						: $"{opt.Label}  [{opt.LevelKey}]";
					var lvlBtn = new Button
					{
						Text = "  " + display,
						Alignment = HorizontalAlignment.Left,
						TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis,
						SizeFlagsHorizontal = SizeFlags.ExpandFill,
						TooltipText = $"{opt.World}/{opt.LevelKey}",
					};
					lvlBtn.AddThemeFontSizeOverride("font_size", 12);
					lvlBtn.Pressed += () => SelectLevel(opt);
					areaBody.AddChild(lvlBtn);
				}
			}
		}

		filterEdit.TextChanged += _ => RebuildAreas();
		RebuildAreas();

		_refreshLevelCatalog = () =>
		{
			IReadOnlyList<LevelEntry> latest = Engine_GameAssets.Instance?.DiscoveredLevels() ?? Array.Empty<LevelEntry>();
			catalog = BuildLevelCatalog(latest, kit.Levels);
			int nextTotal = catalog.Sum(g => g.Levels.Count);
			updateCount(nextTotal > 0 ? nextTotal : null);
			if (string.IsNullOrEmpty(levelEdit.Text) && catalog.Count > 0 && catalog[0].Levels.Count > 0)
			{
				SelectLevel(catalog[0].Levels[0]);
			}
			RebuildAreas();
		};

		body.AddChild(levelEdit);
		body.AddChild(scenarioOpt);

		var row = new HBoxContainer();
		row.AddThemeConstantOverride("separation", 6);

		if (kit.BuildTeleportLevelChunk is not null)
		{
			var tpBtn = new Button
			{
				Text = "Load Level",
				TooltipText = "Activate selected scenario (if any) and load level (Debug.LoadLevel).",
				SizeFlagsHorizontal = SizeFlags.ExpandFill,
			};
			tpBtn.Pressed += () =>
			{
				string key = levelEdit.Text.Trim();
				if (key.Length == 0)
				{
					AppendError("Enter a level key to load.");
					return;
				}

				int sel = scenarioOpt.Selected;
				string scenario = sel >= 0 && sel < currentScenarios.Count ? currentScenarios[sel] : string.Empty;
				EnsureWorldUnpausedForLua();
				ExecuteLua(kit.BuildTeleportLevelChunk(currentWorld, key, scenario), $"LoadLevel {key}", addToHistory: false);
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
			reloadBtn.Pressed += () =>
			{
				EnsureWorldUnpausedForLua();
				ExecuteLua(kit.ReloadLevelChunk!, "Reload Current Level", addToHistory: false);
			};
			row.AddChild(reloadBtn);
		}

		body.AddChild(row);
	}

	private void BuildEntitySpawnerSection(VBoxContainer col, GameDevLuaTitleKit kit)
	{
		(List<SpawnerCatalogEntry> records, _) = EnsureDynamicCatalogs(kit);
		int initialVisible = records.Count(r => !r.IsAbstractOrPlaceholder);
		(VBoxContainer body, Action<int?> updateCount) = AddCollapsibleSectionWithCounter(
			col, "Spawn:Entity Spawner", "Entity Spawner", initialVisible);

		(LineEdit recordEdit, Action<List<SpawnerCatalogEntry>> reloadRecords) = BuildGdbRecordBrowser(
			body,
			records,
			placeholder: "Entity record name or 0xXXXXXXXX…",
			actionLabel: "Spawn",
			onActivate: rec => ExecuteLua(kit.BuildSpawnChunk!(rec), $"Spawn {rec}", addToHistory: false));

		_refreshEntitySpawner = () =>
		{
			(List<SpawnerCatalogEntry> latest, _) = EnsureDynamicCatalogs(kit);
			updateCount(latest.Count(r => !r.IsAbstractOrPlaceholder));
			reloadRecords(latest);
		};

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
				AppendError("Enter an entity record name or 0xID to spawn.");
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
		(_, List<SpawnerCatalogEntry> records) = EnsureDynamicCatalogs(kit);
		int initialVisible = records.Count(r => !r.IsAbstractOrPlaceholder);
		(VBoxContainer body, Action<int?> updateCount) = AddCollapsibleSectionWithCounter(
			col, "Spawn:Item Spawner", "Item Spawner", initialVisible);

		var qty = new SpinBox
		{
			MinValue = 1,
			MaxValue = 999,
			Step = 1,
			Value = 1,
			Prefix = "Qty: ",
			CustomMinimumSize = new Vector2(96, 0),
		};

		(LineEdit itemEdit, Action<List<SpawnerCatalogEntry>> reloadRecords) = BuildGdbRecordBrowser(
			body,
			records,
			placeholder: "Item record name or 0xXXXXXXXX…",
			actionLabel: "Give",
			onActivate: rec =>
			{
				int count = Math.Clamp((int)qty.Value, 1, 999);
				ExecuteLua(kit.BuildGiveItemChunk!(rec, count), $"Give {rec} x{count}", addToHistory: false);
			});

		_refreshItemSpawner = () =>
		{
			(_, List<SpawnerCatalogEntry> latest) = EnsureDynamicCatalogs(kit);
			updateCount(latest.Count(r => !r.IsAbstractOrPlaceholder));
			reloadRecords(latest);
		};

		var row = new HBoxContainer();
		row.AddThemeConstantOverride("separation", 6);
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
				AppendError("Enter an item record name or 0xID to give.");
				return;
			}

			int count = Math.Clamp((int)qty.Value, 1, 999);
			ExecuteLua(kit.BuildGiveItemChunk!(rec, count), $"Give {rec} x{count}", addToHistory: false);
		};
		row.AddChild(giveBtn);

		body.AddChild(row);
	}

	private static (LineEdit Edit, Action<List<SpawnerCatalogEntry>> Reload) BuildGdbRecordBrowser(
		VBoxContainer body,
		List<SpawnerCatalogEntry> records,
		string placeholder,
		string actionLabel,
		Action<string> onActivate)
	{
		const int InitialGroupCap = 100;

		var dropdownRow = new HBoxContainer();
		dropdownRow.AddThemeConstantOverride("separation", 4);

		var catOpt = new OptionButton
		{
			SizeFlagsHorizontal = SizeFlags.ExpandFill,
			FitToLongestItem = false,
			TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis,
		};
		var subOpt = new OptionButton
		{
			SizeFlagsHorizontal = SizeFlags.ExpandFill,
			FitToLongestItem = false,
			TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis,
		};
		dropdownRow.AddChild(catOpt);
		dropdownRow.AddChild(subOpt);
		body.AddChild(dropdownRow);

		var searchRow = new HBoxContainer();
		searchRow.AddThemeConstantOverride("separation", 4);

		var searchEdit = new LineEdit
		{
			PlaceholderText = "Search name, group, or 0xID…",
			ClearButtonEnabled = true,
			SizeFlagsHorizontal = SizeFlags.ExpandFill,
		};
		searchRow.AddChild(searchEdit);

		var rawToggle = new CheckBox
		{
			Text = "Raw",
			TooltipText = "Include abstract base records and placeholder entries (GUI_NEEDS_TEXT / no appearance).",
			ButtonPressed = false,
		};
		searchRow.AddChild(rawToggle);
		body.AddChild(searchRow);

		var scroll = new ScrollContainer
		{
			CustomMinimumSize = new Vector2(0, 190),
			SizeFlagsHorizontal = SizeFlags.ExpandFill,
			HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled,
		};
		var groupsBox = new VBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
		groupsBox.AddThemeConstantOverride("separation", 3);
		scroll.AddChild(groupsBox);
		body.AddChild(scroll);

		var recordEdit = new LineEdit
		{
			PlaceholderText = placeholder,
			SizeFlagsHorizontal = SizeFlags.ExpandFill,
		};
		SpawnerCatalogEntry? firstConcrete = records.FirstOrDefault(r => !r.IsAbstractOrPlaceholder) ?? records.FirstOrDefault();
		if (firstConcrete is not null)
		{
			recordEdit.Text = firstConcrete.SpawnKey;
		}
		body.AddChild(recordEdit);

		string selectedCat = "All";
		string selectedSub = "All";
		var catKeys = new List<string>();
		var subKeys = new List<string>();
		var expandedGroups = new HashSet<string>(StringComparer.Ordinal);
		var groupCaps = new Dictionary<string, int>(StringComparer.Ordinal);
		bool suppressingSignals = false;

		void SyncDropdown(
			OptionButton opt,
			List<string> keys,
			IReadOnlyList<(string Name, int Count)> items,
			ref string selectedKey,
			string allLabel)
		{
			opt.Clear();
			keys.Clear();
			int restoreIdx = 0;

			foreach ((string name, int count) in items)
			{
				int idx = keys.Count;
				keys.Add(name);
				string label = string.Equals(name, "All", StringComparison.Ordinal)
					? $"{allLabel} ({count})"
					: $"{name} ({count})";
				opt.AddItem(label, idx);
				if (string.Equals(name, selectedKey, StringComparison.Ordinal))
				{
					restoreIdx = idx;
				}
			}

			if (keys.Count == 0)
			{
				keys.Add("All");
				opt.AddItem($"{allLabel} (0)", 0);
				selectedKey = "All";
				opt.Selected = 0;
				return;
			}

			if (!string.Equals(keys[restoreIdx], selectedKey, StringComparison.Ordinal))
			{
				selectedKey = keys[0];
				restoreIdx = 0;
			}

			opt.Selected = restoreIdx;
		}

		void PopulateGroupRows(VBoxContainer groupBody, SpawnerCatalogGroup group, string groupKey)
		{
			foreach (Node child in groupBody.GetChildren())
			{
				child.QueueFree();
			}

			int cap = groupCaps.TryGetValue(groupKey, out int savedCap) ? savedCap : InitialGroupCap;
			int take = Math.Min(cap, group.Entries.Count);

			for (int i = 0; i < take; i++)
			{
				SpawnerCatalogEntry entry = group.Entries[i];
				var row = new HBoxContainer();
				row.AddThemeConstantOverride("separation", 4);

				string badge = entry.MetaBadge.Length > 0 ? $"  [{entry.MetaBadge}]" : string.Empty;
				string idHint = entry.AuthoredName.Length > 0 ? entry.AuthoredName : GameDevSpawnerCatalog.FormatHexHash(entry.RecordHash);

				var selectBtn = new Button
				{
					Text = "  " + entry.Label + badge,
					Alignment = HorizontalAlignment.Left,
					TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis,
					SizeFlagsHorizontal = SizeFlags.ExpandFill,
					TooltipText = $"{entry.Label}\n{entry.Category} > {entry.Subcategory}\nKey: {entry.SpawnKey}\nRecord: {idHint} (0x{entry.RecordHash:X8})",
				};
				selectBtn.AddThemeFontSizeOverride("font_size", 12);
				selectBtn.Pressed += () => recordEdit.Text = entry.SpawnKey;
				row.AddChild(selectBtn);

				var actBtn = new Button
				{
					Text = actionLabel,
					CustomMinimumSize = new Vector2(54, 0),
					TooltipText = $"{actionLabel} {entry.Label} ({entry.SpawnKey})",
				};
				actBtn.AddThemeFontSizeOverride("font_size", 12);
				actBtn.Pressed += () =>
				{
					recordEdit.Text = entry.SpawnKey;
					onActivate(entry.SpawnKey);
				};
				row.AddChild(actBtn);

				groupBody.AddChild(row);
			}

			int remaining = group.Entries.Count - take;
			if (remaining > 0)
			{
				int nextBatch = Math.Min(InitialGroupCap, remaining);
				var moreBtn = new Button
				{
					Text = $"  Show {nextBatch} more ({remaining} remaining)…",
					Alignment = HorizontalAlignment.Left,
					SizeFlagsHorizontal = SizeFlags.ExpandFill,
				};
				moreBtn.AddThemeFontSizeOverride("font_size", 12);
				moreBtn.Pressed += () =>
				{
					groupCaps[groupKey] = cap + InitialGroupCap;
					PopulateGroupRows(groupBody, group, groupKey);
				};
				groupBody.AddChild(moreBtn);
			}
		}

		void RebuildBrowser()
		{
			foreach (Node child in groupsBox.GetChildren())
			{
				child.QueueFree();
			}

			string q = searchEdit.Text.Trim();
			bool includeRaw = rawToggle.ButtonPressed;
			SpawnerFilterResult result = GameDevSpawnerCatalog.FilterAndGroup(
				records, selectedCat, selectedSub, q, includeRaw);

			suppressingSignals = true;
			SyncDropdown(catOpt, catKeys, result.Categories, ref selectedCat, "All Categories");
			// Recompute if selectedCat fell back to All so Subcategories match it
			if (selectedCat == "All" && selectedSub != "All" && !result.Subcategories.Any(s => s.Name == selectedSub))
			{
				selectedSub = "All";
			}
			SyncDropdown(subOpt, subKeys, result.Subcategories, ref selectedSub, "All Groups");
			suppressingSignals = false;

			if (result.Groups.Count == 0)
			{
				string msg = records.Count == 0
					? "Mount game assets to browse all GDB records (or type a name / 0xID below)."
					: q.Length > 0
						? $"No matches for \"{q}\" in the selected filter."
						: "No entries in this filter.";
				var emptyLbl = new Label
				{
					Text = msg,
					AutowrapMode = TextServer.AutowrapMode.WordSmart,
					Modulate = new Color(0.75f, 0.78f, 0.82f),
				};
				emptyLbl.AddThemeFontSizeOverride("font_size", 12);
				groupsBox.AddChild(emptyLbl);

				if (selectedCat != "All" && q.Length > 0)
				{
					var resetBtn = new Button
					{
						Text = "Search across All Categories",
						Alignment = HorizontalAlignment.Left,
					};
					resetBtn.AddThemeFontSizeOverride("font_size", 12);
					resetBtn.Pressed += () =>
					{
						selectedCat = "All";
						selectedSub = "All";
						RebuildBrowser();
					};
					groupsBox.AddChild(resetBtn);
				}

				return;
			}

			bool autoExpand = q.Length > 0 || result.Groups.Count <= 2;
			bool showCatPrefix = string.Equals(selectedCat, "All", StringComparison.Ordinal);

			foreach (SpawnerCatalogGroup group in result.Groups)
			{
				string groupKey = group.Category + "|" + group.Subcategory;
				string title = showCatPrefix
					? $"{group.Category} \u203A {group.Subcategory}"
					: group.Subcategory;
				bool expanded = autoExpand || expandedGroups.Contains(groupKey);

				var headerBtn = new Button
				{
					Text = $"{(expanded ? "\u25BE" : "\u25B8")} {title} ({group.Entries.Count})",
					Alignment = HorizontalAlignment.Left,
					SizeFlagsHorizontal = SizeFlags.ExpandFill,
				};
				headerBtn.AddThemeFontSizeOverride("font_size", 13);
				groupsBox.AddChild(headerBtn);

				var groupBody = new VBoxContainer
				{
					Visible = expanded,
					SizeFlagsHorizontal = SizeFlags.ExpandFill,
				};
				groupBody.AddThemeConstantOverride("separation", 2);
				groupsBox.AddChild(groupBody);

				bool populated = false;
				if (expanded)
				{
					PopulateGroupRows(groupBody, group, groupKey);
					populated = true;
				}

				headerBtn.Pressed += () =>
				{
					bool nowExpanded = !groupBody.Visible;
					if (nowExpanded)
					{
						expandedGroups.Add(groupKey);
						if (!populated)
						{
							PopulateGroupRows(groupBody, group, groupKey);
							populated = true;
						}
					}
					else
					{
						expandedGroups.Remove(groupKey);
					}

					groupBody.Visible = nowExpanded;
					headerBtn.Text = $"{(nowExpanded ? "\u25BE" : "\u25B8")} {title} ({group.Entries.Count})";
				};
			}
		}

		catOpt.ItemSelected += idx =>
		{
			if (suppressingSignals) return;
			int i = (int)idx;
			selectedCat = i >= 0 && i < catKeys.Count ? catKeys[i] : "All";
			selectedSub = "All";
			RebuildBrowser();
		};
		subOpt.ItemSelected += idx =>
		{
			if (suppressingSignals) return;
			int i = (int)idx;
			selectedSub = i >= 0 && i < subKeys.Count ? subKeys[i] : "All";
			RebuildBrowser();
		};
		searchEdit.TextChanged += _ => RebuildBrowser();
		rawToggle.Toggled += _ => RebuildBrowser();
		RebuildBrowser();

		void Reload(List<SpawnerCatalogEntry> nextRecords)
		{
			records = nextRecords;
			if (string.IsNullOrEmpty(recordEdit.Text) && records.Count > 0)
			{
				SpawnerCatalogEntry? first = records.FirstOrDefault(r => !r.IsAbstractOrPlaceholder) ?? records[0];
				recordEdit.Text = first.SpawnKey;
			}
			RebuildBrowser();
		}

		return (recordEdit, Reload);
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
		int mountGen = Engine_GameAssets.Instance?.MountGeneration ?? -1;
		bool hasGdb = Engine_GameGdb.GetSupplementalViews().Count > 0;
		if (mountGen != _catalogMountGen || (!_gdbRecordsLoaded && hasGdb))
		{
			_catalogMountGen = mountGen;
			_gdbRecordsLoaded = hasGdb;
			_cachedSpawnerMountGen = -1;
			_refreshLevelCatalog?.Invoke();
			_refreshEntitySpawner?.Invoke();
			_refreshItemSpawner?.Invoke();
		}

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
