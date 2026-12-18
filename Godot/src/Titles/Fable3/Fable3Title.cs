namespace Refii.Titles.Fable3;

using System.Runtime.CompilerServices;
using Refii.Core;
using Refii.Host;
using Refii.Ui;

/// <summary>
/// Fable 3 to the shell: its native screens, which its hooks state on the host-only bus.
/// </summary>
public sealed class Fable3Title : Engine_TitleGame
{
	[ModuleInitializer]
	internal static void RegisterTitle()
	{
		Register(new Fable3Title());
		Fable3Rig.RegisterDogFurBones();
	}

	public override Engine_Title Title => Engine_Title.Fable3;

	protected override void Install() => Refii.Host.HostBridge.SetTitleLegacyBridge(null);

	/// <summary>
	/// The phone's touch pad, the same overlay Fable 2 plays from: Fable 3 has no pad of its own,
	/// and without one a phone with no controller can't get past the title screen.
	/// </summary>
	public override Godot.Control? CreateTouchControls() => SharedTouchControls();

	/// <summary>
	/// Measured 2026-11-09 (Mistpeak camp, the guest's own cloth publish): the guest simulated and
	/// drew the morphed hero's hat and both coat pieces as cloth (3 pieces stated and drawn for the
	/// hero entity), so its morphed garments keep their cloth.
	/// </summary>
	public override bool MorphedModelsKeepCloth => true;

	/// <summary>An online joiner, as the payload states it from the game's own Network.IsClient each tick.</summary>
	public override bool OnlineClient => Refii.Host.HostBridge.PlayerOwned() == 2u;

	/// <summary>Online, as the game answers it (Network.IsInLiveGame, stated by the payload each tick).</summary>
	public override bool PeerJoined => Refii.Host.HostBridge.PlayerOwned() is 1u or 2u;

	/// <summary>
	/// A couch game with player two: the session's shared-screen mode with a key-2 Player, stated by the
	/// payload each camera tick (Fable3/src/hooks/src/coop_camera_hooks.cpp), both players played here.
	/// </summary>
	public override bool LocalCoop =>
		Refii.Host.HostBridge.Stated(Refii.Host.HostBridge.StatedValue.CoopLocalPartner) == 1u &&
		Refii.Host.HostBridge.PlayerOwned() == 3u;

	private int _coopSplitStated = -1;

	/// <summary>Posts <c>CoopSplitScreen:&lt;0|1&gt;</c> to the payload when it changes (coop_camera_hooks.cpp).</summary>
	public override void StateCoopSplit(bool split)
	{
		int want = split && LocalCoop ? 1 : 0;
		if (want == _coopSplitStated)
		{
			return;
		}

		_coopSplitStated = want;
		Refii.Host.HostBridge.PostFrontEndAction("CoopSplitScreen:" + want);
		Godot.GD.Print($"[coop-camera] couch screen stated to the game: {(want == 1 ? "split" : "shared")}");
	}

	/// <summary>
	/// The Sanctuary is one screen: the game's one current component is the GUI's for both local players
	/// (<see cref="Fable3GuiWorld.InSanctuary"/>), so the split view draws the window's view of it whole, as
	/// the Sanctuary's own menus are drawn. So is a scripted shot on player one's camera
	/// (<see cref="Refii.Camera.Engine_CutsceneShot"/>): a cinematic's camera animation
	/// (Cinematic.StartCinematic with CAMERA_NO_UPDATE) or a placed SIMPLE shot.
	/// </summary>
	public override bool OneScreen =>
		Fable3GuiWorld.InSanctuary || Refii.Camera.Engine_CutsceneShot.Holds(Refii.Host.HostBridge.IsInGame);

	/// <summary>Fable3Boxes presents the host's questions and notices and a mod's menu box in Fable 3's own box look.</summary>
	public override bool PresentsHostBoxes => true;

	public override int TargetedBy(uint entity) => Fable3Targeting.TargetedBy(entity);

	/// <summary>Whose menu a host menu or box is: this machine's player, 2 on an online joiner, else 1.</summary>
	public override int MenuPlayer => Refii.Host.HostBridge.PlayerOwned() == 2u ? 2 : 1;

	/// <summary>A mod marker's icon names to this game's own world-icon art.</summary>
	public override System.Collections.Generic.IReadOnlyDictionary<string, string>? MarkerIconAliases => Fable3IconArt.MarkerAliases;

	/// <summary>Fable 3's progression is bought in guild seals: a mod ability's price is its <c>seals</c> list.</summary>
	public override bool PricesAbilitiesInSeals => true;

	/// <summary>
	/// The mod abilities, declared to the payload's Lua engine (Fable3CoreLua: Refii._ability_declare), which
	/// lives in the game VM and so is emptied when a load rebuilds it: the engine publishes how many it holds
	/// (<c>refii.abilities</c>), and a count short of the declared ones declares them again.
	/// </summary>
	public override void PumpMods(bool guestUp)
	{
		DriveModScreen(guestUp);
		// The mods' own morphs (Engine_ModMorphs) for the morph hook to answer, as Fable 2's GameCharacterMorphs
		// publishes them: again after each mount.
		if (_morphRegistry != Refii.Hero.Engine_ModMorphs.Generation)
		{
			_morphRegistry = Refii.Hero.Engine_ModMorphs.Generation;
			foreach (string problem in Refii.Hero.Engine_ModMorphs.Problems)
			{
				Godot.GD.PushWarning("[mods] morphs " + problem);
			}

			Refii.Hero.Engine_ModMorphs.Publish(Refii.Hero.Engine_ModMorphs.All, Refii.Host.HostBridge.SetModSetting, ++_morphsPublished);
		}

		Refii.Ui.Engine_UiModAbilities.Pump(guestUp);
		if (!guestUp || !Refii.Host.HostBridge.IsInGame)
		{
			return;
		}

		int declared = 0;
		foreach (Refii.Ui.Engine_UiModAbilities.Ability ability in Refii.Ui.Engine_UiModAbilities.All)
		{
			declared += ability.Seals is { Count: > 0 } ? 1 : 0;
		}

		if (declared == 0)
		{
			return;
		}

		ulong now = Godot.Time.GetTicksMsec();
		if (now - _lastAbilityCheck < 2000)
		{
			return;
		}

		_lastAbilityCheck = now;
		float held = Refii.Host.HostBridge.TryGetModValue("refii.abilities", out float value) ? value : 0f;
		if (held < declared)
		{
			Refii.Ui.Engine_UiModAbilities.Redeclare();
		}
	}

	private ulong _lastAbilityCheck;
	private Godot.CanvasItem? _hud;
	private Godot.CanvasItem? _statedScreen;
	private bool _modScreenUp;
	private bool _wasInGame;
	private int _morphRegistry = -1;
	private int _morphsPublished;

	/// <summary>
	/// A MOD'S SCREEN (<see cref="Refii.Mods.ModScreen"/>: a Godot script's <c>own_screen</c>) stands where
	/// the game's own screens would, as on Fable 2: they and the HUD draw nothing, and only Start reaches the
	/// game (<see cref="Fable3Input"/>), so the script's screen has the pad, the mouse and the keys. Released
	/// when the game is left.
	/// </summary>
	private void DriveModScreen(bool guestUp)
	{
		bool inGame = guestUp && Refii.Host.HostBridge.IsInGame;
		// A mod's HUD overrides go when the game is left, as on Fable 2 (GameUi's leave).
		if (_wasInGame && !inGame)
		{
			Refii.Ui.Engine_UiHudOverrides.Clear();
		}

		_wasInGame = inGame;
		if (Refii.Mods.ModScreen.Owned && !inGame)
		{
			Refii.Mods.ModScreen.Release();
		}

		bool up = Refii.Mods.ModScreen.Owned && inGame;
		if (up == _modScreenUp)
		{
			return;
		}

		_modScreenUp = up;
		foreach (Godot.CanvasItem? item in new[] { _hud, _statedScreen })
		{
			if (item is not null && Godot.GodotObject.IsInstanceValid(item))
			{
				item.Visible = !up;
			}
		}
	}

	/// <summary>Fable 3's shader banks are entries of levels.bnk, not loose files.</summary>
	public override (string Named, string Release)? PackedShaderBanks =>
		("shaders/shaders.sbk", "shaders/shadersrelease.sbk");

	/// <summary>Fable 3's helper calls for mods' Lua (<see cref="Fable3CoreLua"/>), run before any mod's,
	/// and the save room's paging layer (<see cref="Fable3SaveRoomPaging"/>).</summary>
	public override void OnAssetsMounted(Refii.Bnk.BnkFileSystem mounted)
	{
		Fable3CoreLua.Attach(mounted);
		try { Fable3SaveRoomPaging.Attach(mounted); }
		catch (System.Exception exception) { Godot.GD.PushError("[save-room] " + exception.Message); }
	}

	private Fable3Splash? _splash;

	/// <summary>The loading screen's layer: over the screen fade (7), as Fable 2's is.</summary>
	private const int LoadingLayer = 8;

	public override Godot.Node CreateUi()
	{
		LiveHostUiSource.Install();
		Engine_BabelBookWatcher.OnBookLoaded = static s => Refii.Game.GameWhereabouts.Strings = s;

		var layer = new Godot.CanvasLayer { Name = "Fable3Ui", Layer = 5 };
		layer.AddChild(new Engine_BabelBookWatcher { Name = "Strings" });
		// The map table the guest presents in place of the world, under every UI surface.
		layer.AddChild(new Fable3MapTable { Name = "MapTable" });
		// The HUD on the shared view, under every other surface as the guest's HUD layer is; its
		// screen fade stands on its own canvas layer over all of them.
		var hud = new Fable3Hud { Name = "Hud" };
		_hud = hud;
		layer.AddChild(hud);
		var natives = new Fable3GuiNatives { Name = "GuiNatives" };
		layer.AddChild(natives);
		// The world icons sit under the boxes and screens, as the guest's HUD layer does.
		layer.AddChild(new Fable3WorldIcons { Name = "WorldIcons" });
		layer.AddChild(new Fable3Options { Name = "Options" });
		layer.AddChild(new Fable3HostOptions { Name = "HostOptions" });
		var statedScreen = new Fable3StatedScreen { Name = "StatedScreen" };
		_statedScreen = statedScreen;
		layer.AddChild(statedScreen);
		// Under the boxes and every host surface after them: a system box the guest waits on at its splash is answerable.
		_splash = new Fable3Splash { Name = "Splash" };
		layer.AddChild(_splash);
		layer.AddChild(new Fable3Boxes(natives) { Name = "Boxes" });
		// The console's keyboard, over every screen that asks for it.
		layer.AddChild(new Fable3Keyboard { Name = "Keyboard" });
		// The joining player's choice of the save their hero comes from, over everything the guest drew
		// before its join began to wait on it.
		layer.AddChild(new Fable3HeroSavePicker { Name = "HeroSavePicker" });
		// Another player's card, wherever the guest shows one (XamShowGamerCardUIForXUID).
		layer.AddChild(new Fable3GamerCard { Name = "GamerCard" });
		// The guide's player pages the friends channel asks for (XamShowGameInviteUI, XamShowCommunitySessionsUI,
		// XamShowPartyUI): invite a friend, join a game or accept an invitation, through RexNet.
		layer.AddChild(new Fable3PlayerPages { Name = "PlayerPages" });
		// The host's achievements page, over the Options (its host row) and the card it is opened from.
		layer.AddChild(new Fable3AchievementsPage { Name = "AchievementsPage" });
		// Asks to join, invitations and friend requests, answered (Back on a network toast, or the Settings hub).
		layer.AddChild(new Fable3Invitations { Name = "Invitations" });
		// Over the HUD, as Fable 2's toast stands above every presentation.
		Engine_UiNetworkSource.AnswerKey = "REFII_MP_TOAST_ANSWER_F3";
		Engine_UiNetworkSource.TitleTellsInvites = true;
		layer.AddChild(new Refii.Game.GameAchievementOverlay
		{
			Name = "Achievements",
			CanvasLogTag = "fable3-canvas",
			EnableNetworkToasts = true,
			StringsProvider = static () => Engine_BabelBookWatcher.Current,
			ThemeFactory = static culture => new Engine_UiTheme
			{
				Fonts = Fable3Fonts.For(culture),
				Strings = Engine_BabelBookWatcher.Current,
				Textures = Fable3Art.Load,
			},
		});
		// A mod's notices, as the game's own TopBox messages.
		layer.AddChild(new Engine_UiNoticeDriver { Name = "Notices" });
		// Refii's own co-op channel: the players' values, the relayed events and the route (partner messages).
		layer.AddChild(new Refii.Game.GameCoopChannelPump { Name = "CoopChannel" });
		layer.AddChild(new Refii.Text.Engine_GameCultureWatcher { Name = "Culture", LogTag = "fable3-culture" });
		// The interaction list in the PC arrangement, Godot's own drawing of the guest's stated rows.
		layer.AddChild(new Fable3InteractionList { Name = "InteractionList" });
		// The shop's page beside it, from the shop's stated state and panel texts.
		layer.AddChild(new Fable3ShopPage { Name = "ShopPage" });
		// After every screen has read the pointer: its leftovers are the pad's.
		layer.AddChild(new Fable3PointerLeftovers { Name = "PointerLeftovers" });
		// The PC's lite pause: the host's own, with its notice.
		layer.AddChild(new Fable3LitePause { Name = "LitePause" });
		// The menu pointer's picture: the game's own cursor.
		layer.AddChild(new Fable3MenuCursor { Name = "MenuCursor" });

		var menuPillarboxLayer = new Godot.CanvasLayer { Name = "MenuPillarboxLayer", Layer = 6 };
		var menuPillarbox = new Engine_UiMenuPillarbox
		{
			Name = "MenuPillarbox",
			ActiveWhen = static () =>
				!Engine_UiLoadingScreen.Up &&
				!Refii.Game.GameVideo.PlayedWithin(2) &&
				(Fable3Splash.Showing || Fable3ListScreen.AnyOpen()),
		};
		menuPillarboxLayer.AddChild(menuPillarbox);
		layer.AddChild(menuPillarboxLayer);

		var loading = new Godot.CanvasLayer { Name = "Fable3Loading", Layer = LoadingLayer };
		loading.AddChild(new Fable3LoadingScreen { Name = "LoadingScreen", OutOfTheStill = new[] { layer, loading } });
		layer.AddChild(loading);
		return layer;
	}

	public override Refii.Text.Engine_BabelDatabase? Strings => Engine_BabelBookWatcher.Current;

	public override Refii.Game.GameTitleInput Input => Fable3Input.Instance;

	public override Refii.Ui.Engine_UiKeyGlyphs.GlyphArt? GlyphArtFor(string path) => Fable3Glyphs.ArtFor(path);

	/// <summary>Player one's dog, as the game binds it to its hero (Fable3Bridge.GetHeroDogs: EntityManager+0xB8 / +0xC0, set by sub_82399CB8, read by sub_821E8250).</summary>
	public override uint CompanionEntityAddress =>
		Fable3Bridge.GetHeroDogs(out uint one, out _) == 0u ? 0u : one;

	/// <summary>
	/// What each game button does, for the Controls page's remap rows: the shipped scheme the guest
	/// loads (`GameControlsCombatOnRelease`, GDB 0x8c1585e4: sub_8294BD08 from sub_8250E798 at boot).
	/// </summary>
	public override string? PadButtonRole(Refii.Core.PadInput button) => button switch
	{
		Refii.Core.PadInput.A => "Interact, run, accept, choice 1",
		Refii.Core.PadInput.B => "Magic, back",
		Refii.Core.PadInput.X => "Melee, block, choice 2",
		Refii.Core.PadInput.Y => "Ranged, aim, choice 3",
		Refii.Core.PadInput.LB => "First person, choice 5",
		Refii.Core.PadInput.RB => "Quick menu, choice 4",
		Refii.Core.PadInput.LT => "Target lock, zoom aim",
		Refii.Core.PadInput.RT => "Look at (hold)",
		Refii.Core.PadInput.L3 => "Photo mode (with R3)",
		Refii.Core.PadInput.R3 => "Camera mode",
		Refii.Core.PadInput.Start => "The Sanctuary",
		Refii.Core.PadInput.Back => "Nickname",
		Refii.Core.PadInput.DpadUp => "Shortcut up",
		Refii.Core.PadInput.DpadDown => "Shortcut down",
		Refii.Core.PadInput.DpadLeft => "Shortcut left",
		Refii.Core.PadInput.DpadRight => "Shortcut right",
		_ => null,
	};

	/// <summary>The host options page (the Controls page) on Fable 3's own driver (<see cref="Fable3HostOptions"/>).</summary>
	public override void EnterHostOptions(Refii.Ui.Engine_UiHostOptionsPage page) => Fable3HostOptions.Enter(page);

	public override void SetOptionsCursorIndex(int row, int index) => Fable3HostOptions.SetIndex(row, index);

	public override int OptionsCursorRow => Fable3HostOptions.Cursor;

	public override int OptionsCursorIndex(int row) => Fable3HostOptions.IndexOf(row);

	/// <summary>
	/// `f3ui` (match, doc, limit): per standing presentation document, each element whose path holds
	/// the match — stated, fed and resolved (<see cref="Fable3HudDocument.Describe"/>).
	/// </summary>
	public override System.Collections.Generic.Dictionary<string, object?>? DebugRequest(
		string op, System.Text.Json.JsonElement request)
	{
		switch (op)
		{
			case "frontend":
				return DebugFrontEnd();
			case "rows":
				return DebugRows();
			case "screen":
				return DebugScreen();
			case "prompts":
				return DebugPrompts();
			case "f3ui":
				break;
			default:
				return null;
		}

		string match = request.TryGetProperty("match", out System.Text.Json.JsonElement m) ? m.GetString() ?? string.Empty : string.Empty;
		string doc = request.TryGetProperty("doc", out System.Text.Json.JsonElement d) ? d.GetString() ?? string.Empty : string.Empty;
		int limit = request.TryGetProperty("limit", out System.Text.Json.JsonElement l) ? l.GetInt32() : 60;
		var documents = new System.Collections.Generic.List<System.Collections.Generic.Dictionary<string, object?>>();
		foreach (Fable3HudDocument document in Fable3HudDocument.Live)
		{
			if (doc.Length == 0 || document.Document == doc)
			{
				documents.Add(document.Describe(match, limit));
			}
		}

		return new System.Collections.Generic.Dictionary<string, object?> { ["ok"] = true, ["documents"] = documents };
	}

	public override System.Collections.Generic.IReadOnlyList<string> DebugOps => new[] { "f3ui", "prompts", "screen" };

	/// <summary>
	/// `screen`: the front box-manager screen as the hooks stated it (`@Box.Show screen:…`,
	/// <see cref="Fable3ScreenBoxes"/>) — Options and the other screens are boxes, not GUI pause modes.
	/// </summary>
	private static System.Collections.Generic.Dictionary<string, object?> DebugScreen() => new()
	{
		["ok"] = true,
		["box"] = Fable3ScreenBoxes.ScreenKind,
		["address"] = $"{Fable3ScreenBoxes.ScreenBox:X8}",
		["showing"] = Fable3ScreenBoxes.Showing,
	};

	/// <summary>
	/// `prompts`: the emotion choices drawn at the last refresh (RefiiHostGetFable3EmotionChoices) —
	/// the labelled prompts (Interact, Hold Hands, …) are these records, not world-icon titles.
	/// </summary>
	private static System.Collections.Generic.Dictionary<string, object?> DebugPrompts()
	{
		var choices = new System.Collections.Generic.List<System.Collections.Generic.Dictionary<string, object?>>();
		foreach (Fable3WorldIcons.EmotionChoice choice in Fable3WorldIcons.ChoicesDrawn)
		{
			choices.Add(new System.Collections.Generic.Dictionary<string, object?>
			{
				["text"] = choice.Text,
				["name"] = choice.Name,
				["record"] = choice.RecordName,
				["action"] = choice.Action,
				["entity"] = $"{choice.Entity:X8}",
				["icon"] = $"{choice.Icon:X8}",
				["iconType"] = choice.IconType,
				["owner"] = $"{choice.Player:X}",
				["holdable"] = choice.Holdable,
				["held"] = choice.Held,
				["ringOn"] = choice.RingOn,
				["progress"] = choice.Progress,
				["complete"] = choice.Complete,
				["drawn"] = choice.Drawn,
			});
		}

		return new System.Collections.Generic.Dictionary<string, object?> { ["ok"] = true, ["choices"] = choices };
	}

	/// <summary>
	/// The front end for the debug channel: Fable 3's is the "Press START" splash, as the guest states it
	/// (<see cref="Fable3Splash"/>, bus kind 1007). START is taken while the prompt pulses (state 2).
	/// </summary>
	private static System.Collections.Generic.Dictionary<string, object?> DebugFrontEnd() => new()
	{
		["up"] = Fable3Splash.Showing,
		["screen"] = Fable3Splash.Showing ? "Splash" : "None",
		["state"] = Fable3Splash.StatedState,
		["canPressA"] = Fable3Splash.Showing && Fable3Splash.StatedState == 2,
		["press"] = "start",
	};

	/// <summary>The rows of every list screen up now, as each composed its page (<see cref="Fable3ListScreen.OpenScreens"/>).</summary>
	private static System.Collections.Generic.Dictionary<string, object?> DebugRows()
	{
		var screens = new System.Collections.Generic.List<System.Collections.Generic.Dictionary<string, object?>>();
		var rows = new System.Collections.Generic.List<System.Collections.Generic.Dictionary<string, object?>>();
		foreach (Fable3ListScreen screen in Fable3ListScreen.OpenScreens())
		{
			Fable3ScreenPage page = screen.ShownPage;
			screens.Add(new System.Collections.Generic.Dictionary<string, object?>
			{
				["screen"] = screen.Name.ToString(),
				["title"] = page.Title,
				["selected"] = page.Selected,
				["tab"] = page.Tab,
				["query"] = page.Query?.Text,
			});
			for (int i = 0; i < page.Rows.Count; ++i)
			{
				Fable3ScreenPage.Row row = page.Rows[i];
				rows.Add(new System.Collections.Generic.Dictionary<string, object?>
				{
					["screen"] = screen.Name.ToString(),
					["index"] = i,
					["name"] = row.Name,
					["label"] = row.Line,
					["ghosted"] = row.Ghosted,
					["selected"] = i == page.Selected,
				});
			}
		}

		return new System.Collections.Generic.Dictionary<string, object?> { ["screens"] = screens, ["rows"] = rows };
	}

	/// <summary>
	/// The row `name` pressed as a player's pick on the list screen up now that holds it (its name, else its
	/// line, case-insensitive): that screen's own pointer path walks the guest's cursor there and presses A
	/// (<see cref="Fable3PointerSteps"/>; Options and the save menu reach the row natively). Never the guest's
	/// MenuEvent, which Fable 3's pump drops.
	/// </summary>
	public override System.Collections.Generic.Dictionary<string, object?>? DebugMenuEvent(string name, int type, uint id)
	{
		var seen = new System.Collections.Generic.List<string>();
		foreach (bool byLine in new[] { false, true })
		{
			foreach (Fable3ListScreen screen in Fable3ListScreen.OpenScreens())
			{
				System.Collections.Generic.IReadOnlyList<Fable3ScreenPage.Row> rows = screen.ShownPage.Rows;
				for (int i = 0; i < rows.Count; ++i)
				{
					string key = byLine ? rows[i].Line : rows[i].Name;
					if (!byLine)
					{
						seen.Add(rows[i].Name);
					}

					if (string.Equals(key, name, System.StringComparison.OrdinalIgnoreCase))
					{
						screen.Pick(i);
						return new System.Collections.Generic.Dictionary<string, object?>
						{
							["result"] = "queued",
							["screen"] = screen.Name.ToString(),
							["row"] = rows[i].Name,
							["index"] = i,
							["ghosted"] = rows[i].Ghosted,
						};
					}
				}
			}
		}

		return new System.Collections.Generic.Dictionary<string, object?>
		{
			["ok"] = false,
			["error"] = seen.Count == 0 ? "no Fable 3 list screen is up" : $"no row named '{name}' on the screens up",
			["rows"] = seen,
		};
	}

	private static readonly Fable3Rig Rigs = new();

	public override Refii.Animations.Engine_TitleRig Rig => Rigs;

	public override bool TraceModellessRemainder => true;

	public override byte MorphComponentId => 20;

	/// <summary>The `hud.bgf` widgets Fable 3's own surfaces draw rather than the shared HUD view (<see cref="Fable3Hud.Owned"/>).</summary>
	public override System.Collections.Generic.IReadOnlyCollection<string> HudOwnedSubtrees => Fable3Hud.Owned;

	/// <summary>`hud.bgf`'s seat rules: whose each widget is on a split couch screen (<see cref="Fable3HudLayout"/>).</summary>
	public override Refii.Ui.Engine_HudTitleLayout HudLayout => Fable3HudLayout.Instance;

	/// <summary>
	/// Fable 3 rolls no weather. Precipitation is four floats of the evaluated theme block
	/// (Snow Size, Snow Fall Speed, Rain Size, Rain Density at T'+0xD4..+0xE0; the rain builder
	/// sub_82C8FFE8 reads scene+236/240, the snow builder sub_82C91F28 scene+228/232) and a
	/// scripted change of weather is a scripted THEME (Lua BlendToEnvironmentTheme, sub_8248FEA8).
	/// RefiiHostGetWeather states the block, so every level follows the theme.
	/// </summary>
	public override Refii.Level.DynamicWeatherRule? WeatherRule(Refii.Level.LevelEntry level) =>
		Refii.Level.DynamicWeatherRule.Theme with { Reason = "fable 3 states precipitation in its theme block" };

	public override Refii.Game.GameDevLuaTitleKit DevLuaKit() => DevKit;

	private static string BuildDogBreedChunk(string characterRecordName, string label, string? requiredDlc = null)
	{
		string recLiteral = Refii.Mods.ModLuaLane.Literal(characterRecordName);
		string labelLiteral = Refii.Mods.ModLuaLane.Literal(label);
		string missingMsg = string.IsNullOrEmpty(requiredDlc)
			? $"{label} breed record not found ({characterRecordName})"
			: $"{label} requires the {requiredDlc} DLC (GDB record '{characterRecordName}' is not installed)";
		string missingLiteral = Refii.Mods.ModLuaLane.Literal(missingMsg);

		return
			"local h = (GetLocalHero and GetLocalHero()) or (QuestManager and QuestManager.HeroEntity)\n" +
			"assert(h, 'no active hero')\n" +
			"local dog = (GetLocalHeroDog and GetLocalHeroDog()) or (GetDog and GetDog(h))\n" +
			"assert(dog and dog:IsAlive(), 'no active dog')\n" +
			"assert(GraphicAppearanceMorph and GraphicAppearanceMorph.IsAvailable and GraphicAppearanceMorph.IsAvailable(dog), 'GraphicAppearanceMorph unavailable on dog')\n" +
			"local rec = GDB.GetRecord(" + recLiteral + ")\n" +
			"if not rec or rec:IsNull() then error(" + missingLiteral + ") end\n" +
			"if GraphicAppearanceMorph.IsUsingCharacterRecordWithName and GraphicAppearanceMorph.IsUsingCharacterRecordWithName(dog, " + recLiteral + ") then\n" +
			"\treturn 'Dog is already ' .. " + labelLiteral + "\n" +
			"end\n" +
			"GraphicAppearanceMorph.SetCharacterRecord(dog, " + recLiteral + ")\n" +
			"if GraphicAppearanceMorph.IsUsingCharacterRecordWithName and not GraphicAppearanceMorph.IsUsingCharacterRecordWithName(dog, " + recLiteral + ") then\n" +
			"\terror('Failed to apply ' .. " + labelLiteral + " .. ' - ' .. " + missingLiteral + ")\n" +
			"end\n" +
			"return 'Dog breed swapped to ' .. " + labelLiteral;
	}

	private static readonly Refii.Game.GameDevLuaTitleKit DevKit = BuildDevKit();

	private const string UnlockIntroLocksBodyLua =
		"local __h = (GetLocalHero and GetLocalHero()) or (QuestManager and QuestManager.HeroEntity)\n" +
		"if Gameflow then\n" +
		"\tif Gameflow.PauseMenuKey and Player and Player.ReEnableFullPauseMenu then pcall(Player.ReEnableFullPauseMenu, __h, Gameflow.PauseMenuKey); Gameflow.PauseMenuKey = nil end\n" +
		"\tif Gameflow.TimeStoppedKey and Timing and Timing.SetTimeAsStopped then pcall(Timing.SetTimeAsStopped, false, Gameflow.TimeStoppedKey); Gameflow.TimeStoppedKey = nil end\n" +
		"\tif Gameflow.OrbsDisabledKey and Player and Player.SetOrbsEnabled then pcall(Player.SetOrbsEnabled, __h, Gameflow.OrbsDisabledKey); Gameflow.OrbsDisabledKey = nil end\n" +
		"\tGameflow.QC010_ExperienceOrbsDisabled = false\n" +
		"\tGameflow.QC010_OptionalQuestsSuspended = false\n" +
		"\tGameflow.OptionalRulingsLocked = false\n" +
		"\tif Gameflow.SetOptionalQuestsSuspended then pcall(Gameflow.SetOptionalQuestsSuspended, Gameflow, false) else Gameflow.OptionalQuestsSuspended = false end\n" +
		"end\n" +
		"if __h and Player then\n" +
		"\tif Player.SetInventoryScreenAsEnabled then pcall(Player.SetInventoryScreenAsEnabled, __h, true) end\n" +
		"\tif Player.SetMapScreenAsEnabled then pcall(Player.SetMapScreenAsEnabled, __h, true) end\n" +
		"\tif Player.SetExperienceBarAsEnabled then pcall(Player.SetExperienceBarAsEnabled, __h, true) end\n" +
		"\tif Player.SetExperienceSpendingAsEnabled then pcall(Player.SetExperienceSpendingAsEnabled, __h, true) end\n" +
		"\tif Player.SetSheathingUnsheathingEnabled then pcall(Player.SetSheathingUnsheathingEnabled, __h, true) end\n" +
		"\tif Player.SetFastTravelStopActivationAsEnabled then pcall(Player.SetFastTravelStopActivationAsEnabled, __h, true) end\n" +
		"\tif Player.SetSanctuaryEnabled then pcall(Player.SetSanctuaryEnabled, __h, true) end\n" +
		"end\n" +
		"if GUI and GUI.SetDPadEnabled then pcall(GUI.SetDPadEnabled, true) end\n" +
		"if FastTravel then\n" +
		"\tif FastTravel.SetAsEnabled then pcall(FastTravel.SetAsEnabled, true) end\n" +
		"\tif FastTravel.SetAllStopsAsActive then pcall(FastTravel.SetAllStopsAsActive, true) end\n" +
		"end\n" +
		"if ScriptFunction and ScriptFunction.SetDefaultCamera then pcall(ScriptFunction.SetDefaultCamera) end\n" +
		"if QuestManager and QuestManager.UnloadQuestModuleWithName then pcall(QuestManager.UnloadQuestModuleWithName, 'QC010_Opening') end";

	private static readonly string TeleportIntroUnlockPreambleLua =
		"if not string.find(string.lower(level), 'bowerstonecastle', 1, true) then\n" +
		"\tlocal __needsUnlock = (Gameflow and (Gameflow.PauseMenuKey ~= nil or Gameflow.TimeStoppedKey ~= nil or Gameflow.QC010_OptionalQuestsSuspended or Gameflow.InitialQuestState == 'ACS_QC010_GAME_INTRO')) or\n" +
		"\t\t(QuestManager and QuestManager.GetQuestInstanceWithName and QuestManager.GetQuestInstanceWithName('QC010_Opening') ~= nil)\n" +
		"\tif __needsUnlock then\n" +
		"\t\t" + UnlockIntroLocksBodyLua.Replace("\n", "\n\t\t") + "\n" +
		"\tend\n" +
		"end";

	private static Refii.Game.GameDevLuaTitleKit BuildDevKit()
	{
		const string f3HeroEntityExpr = "(GetLocalHero and GetLocalHero()) or (QuestManager and QuestManager.HeroEntity)";

		var presets = new System.Collections.Generic.List<Refii.Game.GameDevLuaPreset>
		{
			// Hero -> Combat & Vitals
			new(
				"god_mode", "Combat & Vitals", "God Mode",
				"Toggle invulnerability on the local hero (Debug.SetHeroGodMode + Refii.set_invulnerable).",
				"if Debug and Debug.SetHeroGodMode then Debug.SetHeroGodMode(true) end; local h = Refii.local_hero(); if h then Refii.set_invulnerable(h, true) end; return 'God Mode ON'",
				"if Debug and Debug.SetHeroGodMode then Debug.SetHeroGodMode(false) end; local h = Refii.local_hero(); if h then Refii.set_invulnerable(h, false) end; return 'God Mode OFF'",
				Tab: "Hero"),
			new(
				"full_heal", "Combat & Vitals", "Full Heal",
				"Restore local hero health to maximum.",
				"local h = Refii.local_hero(); assert(h, 'no local hero'); local _, max = Refii.health(h); Refii.set_health(h, max); return 'Healed to ' .. tostring(max)",
				Tab: "Hero"),
			new(
				"max_abilities", "Combat & Vitals", "Max All Abilities",
				"Set all hero combat and spell abilities to maximum level (Debug.SetHeroAbilityLevelsToMax).",
				"Debug.SetHeroAbilityLevelsToMax(); return 'All hero abilities set to max'",
				Tab: "Hero"),
			new(
				"give_gold", "Combat & Vitals", "+10,000 Gold",
				"Add 10,000 gold to the local hero.",
				"local h = Refii.local_hero(); assert(h, 'no local hero'); Refii.give_gold(h, 10000); return 'Gold: ' .. tostring(Refii.gold(h))",
				Tab: "Hero"),
			new(
				"give_seals", "Combat & Vitals", "+100 Guild Seals",
				"Add 100 Guild Seals to the local hero.",
				"local h = Refii.local_hero(); assert(h, 'no local hero'); Refii.give_guild_seals(h, 100); return 'Guild Seals: ' .. tostring(Refii.guild_seals(h))",
				Tab: "Hero"),
			new(
				"give_all_gear", "Combat & Vitals", "Give All Weapons & Spells",
				"Grant all melee, ranged, and spell gauntlet items (Debug.GiveAllWeapons + Debug.AddAllSpellGauntlets).",
				"if Debug.GiveAllWeapons then Debug.GiveAllWeapons() end; if Debug.AddAllSpellGauntlets then Debug.AddAllSpellGauntlets() end; return 'Granted all weapons and spell gauntlets'",
				Tab: "Hero"),
			new(
				"hero_pos", "Combat & Vitals", "Print Hero Position",
				"Print the current world, level, scenario, hero handle, and coordinates.",
				"local h = Refii.local_hero(); assert(h, 'no local hero'); local x, y, z = Refii.position(h)\n" +
				"local world, lvl = GetLevelLoaded()\n" +
				"local scen = (Layers and Layers.GetActiveScenarioForLevel and world and lvl and Layers.GetActiveScenarioForLevel(world, lvl)) or 'DefaultScenario'\n" +
				"print(string.format('world=%s level=%s scenario=%s hero=%s pos=(%.3f, %.3f, %.3f)', tostring(world), tostring(lvl), tostring(scen), tostring(h), x, y, z))",
				Tab: "Hero"),
		};

		presets.AddRange(Refii.Game.GameDevLuaShared.BuildAlignmentAndPhysiquePresets(
			"Debug.SetHeroPrimal", "Primal", "Refii.local_hero()"));

		// Hero -> Dog
		presets.AddRange(new Refii.Game.GameDevLuaPreset[]
		{
			new(
				"dog_breed_collie", "Dog", "Border Collie (Default)",
				"Swap your companion dog to the default Fable III Border Collie.",
				BuildDogBreedChunk("DogCollet", "Border Collie"),
				Tab: "Hero"),
			new(
				"dog_breed_boxer", "Dog", "Boxer",
				"Swap your companion dog to the Collector's Edition Boxer breed.",
				BuildDogBreedChunk("DogBoxer", "Boxer", "Collector's Edition"),
				Tab: "Hero"),
			new(
				"dog_breed_setter", "Dog", "Red Setter",
				"Swap your companion dog to the Red Setter breed.",
				BuildDogBreedChunk("DogSetter", "Red Setter", "Red Setter"),
				Tab: "Hero"),
			new(
				"dog_breed_alsatian", "Dog", "Alsatian",
				"Swap your companion dog to the Dog Breed Set DLC Alsatian breed.",
				BuildDogBreedChunk("DogAlsatian", "Alsatian", "Dog Breed Set"),
				Tab: "Hero"),
			new(
				"dog_breed_doberman", "Dog", "Doberman",
				"Swap your companion dog to the Dog Breed Set DLC Doberman breed.",
				BuildDogBreedChunk("DogDoberman", "Doberman", "Dog Breed Set"),
				Tab: "Hero"),
			new(
				"dog_breed_poodle_white", "Dog", "Poodle (White)",
				"Swap your companion dog to the Dog Breed Set DLC White Poodle breed.",
				BuildDogBreedChunk("DogPoodleWhite", "Poodle (White)", "Dog Breed Set"),
				Tab: "Hero"),
			new(
				"dog_breed_poodle_pink", "Dog", "Poodle (Pink)",
				"Swap your companion dog to the Dog Breed Set DLC Pink Poodle breed.",
				BuildDogBreedChunk("DogPoodlePink", "Poodle (Pink)", "Dog Breed Set"),
				Tab: "Hero"),
			new(
				"dog_breed_clockwork", "Dog", "Clockwork Dog",
				"Swap your companion dog to the Traitor's Keep DLC Clockwork Dog.",
				BuildDogBreedChunk("DogClockwork", "Clockwork Dog", "Traitor's Keep"),
				Tab: "Hero"),
			new(
				"dog_teleport", "Dog", "Teleport Dog to Hero",
				"Teleport your dog near the hero.",
				"if Debug and Debug.TeleportDogToHero then Debug.TeleportDogToHero(); return 'Teleported dog to hero' end\n" +
				"local h = " + f3HeroEntityExpr + "; local d = GetDog and h and GetDog(h); assert(d and d:IsAlive(), 'no active dog'); Dog.TeleportNearMasterOffScreen(d); return 'Teleported dog near hero'",
				Tab: "Hero"),
		});

		// World -> Camera & Time (shared Free Camera, Time of Day, Pause/Speed, AI/Physics/Quest toggles)
		presets.AddRange(Refii.Game.GameDevLuaShared.BuildWorldCameraAndTimePresets(
			twoArgWorldSpeed: true,
			includeQuestScriptsToggle: true));

		// World -> Story & Free Roam
		presets.AddRange(new Refii.Game.GameDevLuaPreset[]
		{
			new(
				"unlock_free_roam", "Story & Free Roam", "Unlock Free Roam (Bypass Intro Locks)",
				"Release QC010_Opening pause, time-stop, orb, map, fast-travel, and camera locks for unrestricted testing.",
				UnlockIntroLocksBodyLua + "\nreturn 'Unlocked free roam (QC010 intro locks cleared)'",
				Tab: "World"),
			new(
				"story_escape_cave", "Story & Free Roam", "Jump Story: Escape Cave",
				"Advance primary story to Escape Cave - Take The Seal.",
				"assert(Gameflow and Gameflow.RestartPrimaryQuest, 'Gameflow unavailable'); Gameflow:RestartPrimaryQuest('ESCAPE_CAVE_TAKE_THE_SEAL'); return 'Jumped story to Escape Cave'",
				Tab: "World"),
			new(
				"story_brightwall", "Story & Free Roam", "Jump Story: Brightwall (Hero Test)",
				"Advance primary story to Brightwall / Hero Test.",
				"assert(Gameflow and Gameflow.RestartPrimaryQuest, 'Gameflow unavailable'); Gameflow:RestartPrimaryQuest('HERO_TEST_MUSIC_BOX'); return 'Jumped story to Brightwall'",
				Tab: "World"),
			new(
				"story_bowerstone", "Story & Free Roam", "Jump Story: Bowerstone",
				"Advance primary story to Bowerstone - Page Intro.",
				"assert(Gameflow and Gameflow.RestartPrimaryQuest, 'Gameflow unavailable'); Gameflow:RestartPrimaryQuest('BOWERSTONE_RENOWN_BREAK'); return 'Jumped story to Bowerstone'",
				Tab: "World"),
			new(
				"story_aurora", "Story & Free Roam", "Jump Story: Aurora",
				"Advance primary story to Aurora - Kalin Promise.",
				"assert(Gameflow and Gameflow.RestartPrimaryQuest, 'Gameflow unavailable'); Gameflow:RestartPrimaryQuest('AURORA_KALIN_PROMISE'); return 'Jumped story to Aurora'",
				Tab: "World"),
			new(
				"story_coronation", "Story & Free Roam", "Jump Story: Coronation",
				"Advance primary story to Castle - Coronation.",
				"assert(Gameflow and Gameflow.RestartPrimaryQuest, 'Gameflow unavailable'); Gameflow:RestartPrimaryQuest('CASTLE_CORONATION'); return 'Jumped story to Coronation'",
				Tab: "World"),
		});

		return new Refii.Game.GameDevLuaTitleKit(
			Presets: presets,
			Spawns: System.Array.Empty<Refii.Game.GameDevLuaSpawnOption>(),
			BuildSpawnChunk: recordName =>
				Refii.Game.GameDevLuaShared.BuildEntitySpawnChunk(recordName, f3HeroEntityExpr, isFable3: true),
			ClearSpawnsChunk: Refii.Game.GameDevLuaShared.ClearSpawnsChunk,
			Items: System.Array.Empty<Refii.Game.GameDevLuaSpawnOption>(),
			BuildGiveItemChunk: (recordName, count) =>
				Refii.Game.GameDevLuaShared.BuildGiveItemChunk(recordName, count, f3HeroEntityExpr, isFable3: true),
			Levels: new Refii.Game.GameDevLuaLevelOption[]
			{
				new("Albion\\BowerstoneCastle", "Bowerstone Castle", "Fable3", "Albion", new[] { "DefaultScenario", "Good", "Evil" }),
				new("Albion\\EscapeCave", "Escape Cave", "Fable3", "Albion"),
				new("Albion\\BrightwallVillage", "Brightwall Village", "Fable3", "Albion"),
				new("Albion\\MistPeakValley", "Mistpeak Valley", "Fable3", "Albion", new[] { "DefaultScenario", "Logging_Judgement" }),
				new("Albion\\MistPeak_GypsyCamp", "Dweller Camp (Mistpeak)", "Fable3", "Albion"),
				new("Albion\\MistPeak_RenegadeCamp", "Mercenary Camp (Mistpeak)", "Fable3", "Albion"),
				new("Albion\\BWSMarket", "Bowerstone Market", "Fable3", "Albion", new[] { "DefaultScenario", "EndBattleScenario" }),
				new("Albion\\BowerstoneIndustrial", "Bowerstone Industrial", "Fable3", "Albion", new[] { "DefaultScenario", "PoshPoorhouseScenario", "PoshPoorhouseSewageScenario" }),
				new("Albion\\NewMillFields", "Millfields", "Fable3", "Albion", new[] { "DefaultScenario", "Scenario_LakeDrainedPinesCut" }),
				new("Albion\\Mangroves", "Mourningwood", "Fable3", "Albion", new[] { "DefaultScenario", "Flooded" }),
				new("Albion\\ShadeLight", "Shadelight", "Fable3", "Albion"),
				new("Aurora\\BloodWeShare", "City of Aurora", "Fable3", "Aurora", new[] { "DefaultScenario", "SlaveMine", "Wrecked" }),
				new("Aurora\\TheDesert", "Shifting Sands", "Fable3", "Aurora", new[] { "DefaultScenario", "SettlementScenario" }),
				new("Aurora\\AuroranCanyon", "Auroran Canyon", "Fable3", "Aurora"),
				new("Optional\\Driftwood", "Driftwood", "Fable3", "Optional", new[] { "DefaultScenario", "PopulatedScenario" }),
				new("Optional\\Sunset House", "Sunset House", "Fable3", "Optional"),
				new("Optional\\Cursewood", "Silverpines", "Fable3", "Optional"),
				new("DemonDoors\\RoadToRule", "Road to Rule", "Fable3", "Demon Doors"),
			},
			BuildTeleportLevelChunk: (world, levelKey, scenario) =>
				Refii.Game.GameDevLuaShared.BuildLevelTeleportChunk(
					"Fable3", world, levelKey, scenario, TeleportIntroUnlockPreambleLua),
			ReloadLevelChunk: Refii.Game.GameDevLuaShared.ReloadLevelChunk,
			DefaultWorld: "Fable3");
	}

	/// <summary>
	/// Fable 3 builds a vista ocean on every playable level with .water bodies and gates visibility
	/// data-driven via each level's .envtheme `Disable Vista Water` parameter (0x82189B08).
	/// Sanctuary map-table dioramas under `maps/` carry no LevelSpecificData and never use an ocean sheet.
	/// </summary>
	public override bool? AllowsVistaOcean(Refii.Level.LevelEntry level)
	{
		string path = (level.LevelPath ?? string.Empty).ToLowerInvariant().Replace('\\', '/');
		string world = (level.World ?? string.Empty).ToLowerInvariant();
		if (world == "maps" || path.StartsWith("maps/") || path.Contains("/maps/"))
		{
			return false;
		}

		return true;
	}

	/// <summary>
	/// Keep Fable 3 vista oceans calm without breaking coastal rollers so lakes, harbors, and inland vistas
	/// never get ocean beach surf.
	/// </summary>
	public override bool? AllowsCoastalSurf(Refii.Level.LevelEntry level) => false;

	public override bool HandleBusLine(int kind, string fields)
	{
		if (kind != Fable3Splash.StateKind)
		{
			return false;
		}

		if (_splash is not null && Godot.GodotObject.IsInstanceValid(_splash))
		{
			_splash.Stated(fields);
		}

		return true;
	}
}
