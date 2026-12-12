namespace Refii.Titles.Fable2;

using System.Runtime.CompilerServices;
using Refii.Core;
using Refii.Ui;

/// <summary>
/// Fable 2 to the shell: its game-level pieces, installed into the shell's registries when it is the
/// active title (<see cref="Engine_TitleGame"/>).
/// </summary>
public sealed class Fable2Title : Engine_TitleGame
{
	[ModuleInitializer]
	internal static void RegisterTitle() => Register(new Fable2Title());

	public override Engine_Title Title => Engine_Title.Fable2;

	/// <summary>The save stream and the guest's tolerance of unknown records are proven (ModSaveFilter).</summary>
	public override bool FiltersSaveRecords => true;

	/// <summary>The host page book (Engine_UiHostBoxPage) presents the mod save gate's question.</summary>
	public override bool AsksHostQuestions => true;

	/// <summary>The front-end dialog, the page book and the query paper present them.</summary>
	public override bool PresentsHostBoxes => true;

	private static readonly ArchonModManager Archon = new();

	public override Refii.Mods.Engine_ExternalModManager ExternalMods => Archon;

	public override System.Collections.Generic.IReadOnlyList<Refii.Mods.ModGuideCard> ModGuideCards(string page, bool closing) =>
		Fable2ModGuideCards.For(page, closing);

	// ---------------------------------------------------------------- an earlier build's save, loaded

	private static Engine_SaveLuaCheck.Names? _saveNames;
	private static readonly object SaveCheckLock = new();

	private static Engine_SaveLuaCheck.Names SaveNames()
	{
		lock (SaveCheckLock)
		{
			if (_saveNames == null)
			{
				string? mods = null;
				try
				{
					mods = Refii.Mods.ModWorkspace.GetDefaultModsRoot(Refii.Core.Engine_Title.Active.AssetsDirectory);
				}
				catch (System.Exception e) when (e is System.IO.IOException or System.InvalidOperationException
					or System.UnauthorizedAccessException or System.ArgumentException)
				{
				}

				_saveNames = Engine_SaveLuaCheck.RunningNames(mods);
			}

			return _saveNames;
		}
	}

	/// <summary>
	/// Before the guest reads a save (the load gate): what an earlier build left in the game's own files is
	/// converted once (Engine_SaveLuaCheck.ConvertForLoad). A save of this build is not touched; the game's
	/// own code writes every save as it always has.
	/// </summary>
	public override void PrepareSaveForLoad(string directory)
	{
		lock (SaveCheckLock)
		{
			try
			{
				foreach (string line in Engine_SaveLuaCheck.ConvertForLoad(directory, SaveNames()))
				{
					Godot.GD.Print($"[save-compat] {System.IO.Path.GetFileName(directory)}/{line}");
				}
			}
			catch (System.Exception e) when (e is System.IO.IOException or System.IO.InvalidDataException
				or System.UnauthorizedAccessException)
			{
				Godot.GD.PushWarning($"[save-compat] {System.IO.Path.GetFileName(directory)} could not be read before the load: {e.Message}");
			}
		}
	}

	protected override void Install()
	{
		Refii.Host.HostBridge.SetTitleLegacyBridge(Fable2LegacyBridgeImpl.Instance);
		Fable2PageProviders.Register();
		Fable2MenuSources.Register();
		Refii.Ui.Engine_UiVerbs.AddTitleVerbs(Fable2UiVerbs.All);
		Refii.Ui.Engine_UiHostOptionsPage.Register(Engine_UiVibrationOptions.OpenCommand, _ => Engine_UiVibrationOptions.Page);
	}

	public override void RegisterUiVerbs(Refii.Ui.Engine_UiCommandSet set) => Fable2UiVerbs.RegisterHandlers(set);

	public override Godot.Node CreateUi() => new GameUi { Name = "GameUi" };

	/// <summary>
	/// A cutscene draws the couch screen as one view of player one's camera: a scripted shot on it
	/// (<see cref="Refii.Camera.Engine_CutsceneShot"/>, the scenes' SIMPLE cameras) or the game's own full
	/// cutscene (GUI.PlayFullCutscene's game-flow state, <see cref="GameUi.FullCutscenePlaying"/>).
	/// </summary>
	public override bool OneScreen =>
		Refii.Camera.Engine_CutsceneShot.Holds(Refii.Host.HostBridge.IsInGame) ||
		Refii.Host.HostBridge.IsInGame && GameUi.FullCutscenePlaying();

	public override Godot.Control CreateTouchControls() => new AndroidTouchControls { Name = "AndroidTouchControls" };

	public override void ApplyUiTemplates(Refii.Ui.Engine_UiTemplateSet set) => Fable2UiTemplates.Apply(set);

	public override Refii.Ui.Engine_UiCardLayout? CardLayout(uint screenId) => Fable2CardLayouts.For(screenId);

	private GamePubGames? _pubGames;

	public override void AddSessionNodes(Godot.Node session, System.Action<bool>? holdGuest = null)
	{
		HostUiSource.Install();
		Godot.GD.Print("[game] the UI reads the live guest now (Engine_UiSource -> HostUiSource)");

		session.AddChild(new GameDecorate { Name = "DecorateMode" });
		session.AddChild(new GameCharacterMorphs { Name = "CharacterMorphs" });
		session.AddChild(new GameMorphMirror { Name = "MorphMirrorInteraction" });
		// Its dialog holds the host's guest where the host asks (the Android host's own thread).
		session.AddChild(new GameGoldenCock { Name = "GoldenCockInteraction", HoldGuest = holdGuest });
		session.AddChild(new GameGoldenCockCollision { Name = "GoldenCockCollision" });

		// The pub games watch the guest's published table state; they are not launched from here.
		_pubGames = new GamePubGames { Name = "GamePubGames" };
		session.AddChild(_pubGames);
	}

	public override void Step() => _pubGames?.Poll();

	public override System.Collections.Generic.Dictionary<string, object?>? DebugRequest(
		string op, System.Text.Json.JsonElement request) => Fable2Debug.Request(op, request);

	public override System.Collections.Generic.IReadOnlyList<string> DebugOps => Fable2Debug.Ops;

	/// <summary>The row pressed as a player's A on the Godot list that holds it (GameUi.RequestRow) — the
	/// ported screens' OnMenuEvent stubs answer nothing a posted event says.</summary>
	public override System.Collections.Generic.Dictionary<string, object?>? DebugMenuEvent(string name, int type, uint id) =>
		GameUi.RequestRow(name, type, id);

	public override bool? GuestVibrationEnabled => Engine_UiVibrationOptions.GuestEnabled();

	public override bool LocalCoop => CoopSession.LocalCoop;

	public override bool OnlineClient => CoopSession.IsClient;

	public override bool PeerJoined => CoopSession.PeerStanding;

	public override bool InteractionOwnsPad => GameGoldenCock.OwnsInput || GameMorphMirror.OwnsInput || GameDecorate.Active;

	public override bool InteractionOwnsDevices => GameMorphMirror.OwnsInput || GameDecorate.Active;

	public override string? KeyLabel(string button) =>
		GameDecorate.Active ? GameDecorate.KeyLabel(button) : GameMorphMirror.KeyLabel(button);

	public override bool WorldInteractionAllowed =>
		GameUi.WorldInteractionAllowed && !GameGoldenCock.OwnsInput && !GameMorphMirror.OwnsInput && !GameDecorate.Active &&
		GameGoldenCock.SessionAllowsInteraction(CoopSession.State, CoopSession.Side, CoopSession.LocalCoop);

	// Decorating owns the camera too: it places it itself while it is up.
	public override bool ApplyCamera(Godot.Camera3D camera) => GameMorphMirror.ApplyCamera(camera) || GameDecorate.Active;

	public override bool ApplySecondCamera(Godot.Camera3D camera) => GameMorphMirror.ApplySecondCamera(camera);

	public override bool InteractionBoardUp => GamePubGames.Showing.Length != 0;

	public override string? UseItemAction(uint record) => $"{Engine_UiInventorySource.InventoryAction}use:{record}";

	public override string? FindSaveDirectory(string saveRoot, string save) => Engine_SaveHero.FindSaveDirectory(saveRoot, save);

	public override Refii.Text.Engine_BabelDatabase? Strings => Engine_UiInventorySource.Strings;

	public override bool InteractionDialogUp => GamePubGames.DialogUp;

	public override void RequestBack()
	{
		if (GameDecorate.Active) GameDecorate.RequestBack();
		else GameMorphMirror.RequestBack();
	}

	public override Refii.Host.HostBridge.GuestEntity Appearance(Refii.Host.HostBridge.GuestEntity entity) =>
		GameDecorate.Appearance(entity);

	public override bool RestatesEntities => GameDecorate.RestatesEntities;

	public override bool WantsOwnNode(Refii.Host.HostBridge.GuestEntity entity) => GameDecorate.Targeted(entity.UniqueId);

	public override uint CompanionEntityAddress => Fable2Bridge.GetCompanionEntity();

	/// <summary>The bridge reports CECCreature_FinishDeath (TU1 0x823A4290, disc 0x82432848).</summary>
	public override bool StatesCorpses => true;

	public override Godot.Collections.Dictionary ModMinimap(uint hero) => Engine_UiMinimapMod.State(hero);

	public override Godot.Vector2? ModMinimapPoint(Godot.Vector3 world) => Engine_UiMinimapMod.Point(world);

	public override Godot.Collections.Array ModInventoryItems(int player) => Engine_UiInventorySource.ModItems(player);

	public override string? ModInventoryAction(string operation, uint record, int category, int player) =>
		Engine_UiInventorySource.ModAction(operation, record, category, player);


	public override int HeroMorphPreviewGeneration => GameCharacterMorphs.PreviewGeneration;

	public override bool HeroMorphPreviewHeld => GameMorphMirror.OwnsInput;

	public override int HeroMorphPreviewPlayer => GameCharacterMorphs.PreviewPlayer;

	public override float ManualTan(int player) => GameCharacterMorphs.ManualTanOf(player);

	public override bool ObserveEntity(in Refii.Host.HostBridge.GuestEntity entity) =>
		GameGoldenCock.ObserveGuest(entity) || GameMorphMirror.ObserveGuest(entity);

	public override void ObserveHero(Refii.Host.HostBridge.GuestEntity hero, uint frame) =>
		GameGoldenCockCollision.ObserveHero(hero, frame);

	public override bool WheelClaimsFaceButtons => Engine_UiSpellAssign.Secondary is not null;

	/// <summary>
	/// The game's own world hold: the pump pushes a <c>CGameModePause</c> GameFlow command, as
	/// <c>lhGuiManager_EnterGuiMode</c> does under a screen, and pops it again (guest_tick_pump.cpp,
	/// <c>WorldHold:</c>). The game keeps its steps, so the GUI, audio and timed waits run on.
	/// </summary>
	public override bool HoldWorld(bool held)
	{
		Refii.Host.HostBridge.PostFrontEndAction(held ? "WorldHold:on" : "WorldHold:off");
		return true;
	}

	public override void PumpMods(bool guestUp)
	{
		Engine_UiModAbilities.Pump(guestUp);
		Engine_UiSpellPicks.Pump(guestUp);
	}

	public override void OnAssetsMounted(Refii.Bnk.BnkFileSystem mounted)
	{
		CoopHeroLua.Attach(mounted);
		Engine_SaveCompatLua.Attach(mounted, CoopHeroLua.Key);
		CoopText.Attach(mounted);
		try { Engine_GoldenCockRuntime.Attach(mounted, Engine_GoldenCockPlacements.Load()); }
		catch (System.Exception exception) { Godot.GD.PushError("[golden-cock] " + exception.Message); }
		try { Engine_MorphMirrorRuntime.Attach(mounted, Engine_MorphMirrorPlacements.Load()); }
		catch (System.Exception exception) { Godot.GD.PushError("[morph-mirror] " + exception.Message); }
		try { Engine_DecorateCatalog.Attach(mounted); }
		catch (System.Exception exception) { Godot.GD.PushError("[decorate] " + exception.Message); }
		try { Engine_NewGameRuntime.Attach(mounted); }
		catch (System.Exception exception) { Godot.GD.PushError("[new-game] " + exception.Message); }
	}

	public override void DressLevel(Godot.Node3D root, Refii.Level.LevelEntry level)
	{
		Engine_GoldenCockPlacements.AddToLevel(root, level);
		Engine_MorphMirrorPlacements.AddToLevel(root, level);
	}

	public override void CaptureLevelPlacements(Godot.Node3D levelRoot)
	{
		if (Engine_GoldenCockPlacements.Capture(levelRoot))
			Godot.GD.Print("[golden-cock] Saved level placement for the installed game.");
		if (Engine_MorphMirrorPlacements.Capture(levelRoot))
			Godot.GD.Print("[morph-mirror] Saved the marked mirror and its set for the installed game.");
	}

	private static readonly Fable2Rig Rigs = new();

	public override Refii.Animations.Engine_TitleRig Rig => Rigs;

	private static readonly Fable2Props Buildings = new();

	public override Refii.Level.Engine_TitleProps Props => Buildings;

	public override bool IsTitleRecord(uint record) => record == Engine_MorphMirrorRuntime.Record;

	public override bool? AllowsVistaOcean(Refii.Level.LevelEntry level) => Fable2LevelRules.AllowsVistaOcean(level);

	public override bool? AllowsCoastalSurf(Refii.Level.LevelEntry level) => Fable2LevelRules.AllowsCoastalSurf(level);

	public override Refii.Level.DynamicWeatherRule? WeatherRule(Refii.Level.LevelEntry level) => Fable2LevelRules.WeatherRule(level);

	public override bool HandleBusLine(int kind, string fields)
	{
		if (kind != CoopHeroKit.PickKind)
		{
			return false;
		}

		CoopHeroKit.HandlePick(fields);
		return true;
	}

	public override Refii.Ui.Engine_UiPopulationTable? PopulationTable(string script) => Engine_UiMenuPopulation.For(script);

	public override bool IsModAbilityRow(string command) =>
		command.StartsWith(Engine_UiModAbilities.BuyAction, System.StringComparison.Ordinal);

	private static readonly System.Collections.Generic.HashSet<string> OwnedHud = new(System.StringComparer.Ordinal)
	{
		Engine_UiSpellAssign.ElementName,
		Engine_UiSpellAssign.ElementName + "2",
	};

	public override System.Collections.Generic.IReadOnlyCollection<string> HudOwnedSubtrees => OwnedHud;

	public override Refii.Ui.Engine_HudTitleLayout HudLayout => Fable2HudLayout.Instance;

	private static readonly System.Collections.Generic.IReadOnlyDictionary<string, string> Fable2MobileHostLabels =
		new System.Collections.Generic.Dictionary<string, string>(System.StringComparer.Ordinal)
		{
			["REFII_QUIT_TO_DESKTOP"] = "REFII_F2_QUIT_GAME",
			["REFII_F2_SAVE_QUIT_DESKTOP"] = "REFII_F2_SAVE_QUIT_GAME",
			["REFII_F2_QUIT_DESKTOP_NO_SAVE"] = "REFII_F2_QUIT_GAME_NO_SAVE",
		};

	public override System.Collections.Generic.IReadOnlyDictionary<string, string> MobileHostLabels => Fable2MobileHostLabels;

	public override Refii.Ui.Engine_UiStatedBoxes StatedBoxes => Engine_UiDisplayBoxes.Statements;

	private static readonly string[] Pips =
	{
		Engine_UiHudExpressionMeter.HeroPip, Engine_UiHudExpressionMeter.HenchmanPip,
		Engine_UiHudExpressionMeter.BothPip,
	};

	public override System.Collections.Generic.IReadOnlyList<string> HudPipBindings => Pips;

	public override bool IsFrontEndPresentation(string presentation) => Engine_UiFrontEndScreens.Is(presentation);

	public override (bool Guards, string? Refusal) FrontEndOpenGuard(Refii.Ui.Engine_FrontEndMenu menu,
		Refii.Ui.Engine_UiExpandableMenu.Item item) => Fable2FrontEndRoot.OpenGuard(menu, item);

	public override string ScreenMovie(uint screenId, Refii.Ui.Engine_UiExpandableMenu.Item? row,
		Refii.Host.HostBridge.HeroVitals vitals) =>
		Refii.Ui.Engine_UiTemplates.Screen(screenId)?.Provider == Fable2PageProviders.Abilities
			? Engine_UiAbilityPage.MovieFor(row, vitals.AbilityLevels)
			: string.Empty;

	public override int MenuPlayer => Engine_UiPropertySource.MenuPlayer();

	/// <summary>The owner of what is up now (GameUi.StatedMenuOwner: consent, boxes, the spells wheel, the pause), 0 for none.</summary>
	public override int OpenMenuPlayer => Fable2Input.MenuOwner;

	public override int OptionsCursorRow => Engine_UiOptionsPending.Row;

	public override int OptionsCursorIndex(int row) => Engine_UiOptionsPending.IndexOf(row);

	public override void SetOptionsCursorIndex(int row, int index) => Engine_UiOptionsPending.SetIndex(row, index);

	/// <summary>
	/// The shipped scheme's buttons (<c>GameControlsCombatOnRelease</c> over <c>GameControlsBase</c>,
	/// as GameInput.KeyboardMouse.cs's table states them): each does several things by context.
	/// </summary>
	public override string? PadButtonRole(Refii.Core.PadInput button) => button switch
	{
		Refii.Core.PadInput.A => "Interact, sprint, accept",
		Refii.Core.PadInput.B => "Magic, back",
		Refii.Core.PadInput.X => "Melee, block, flourish",
		Refii.Core.PadInput.Y => "Ranged, aim",
		Refii.Core.PadInput.LB => "First person, tab left",
		Refii.Core.PadInput.RB => "Tab right",
		Refii.Core.PadInput.LT => "Target lock",
		Refii.Core.PadInput.RT => "Spells",
		Refii.Core.PadInput.L3 => "Photo mode (with R3)",
		Refii.Core.PadInput.R3 => "Camera mode",
		Refii.Core.PadInput.Start => "Pause",
		Refii.Core.PadInput.Back => "Expressions",
		Refii.Core.PadInput.DpadUp => "Item up",
		Refii.Core.PadInput.DpadDown => "Item down",
		Refii.Core.PadInput.DpadLeft => "Item left",
		Refii.Core.PadInput.DpadRight => "Item right",
		_ => null,
	};

	public override void EnterHostOptions(Refii.Ui.Engine_UiHostOptionsPage page) => Engine_UiOptionsPending.EnterHost(page);

	public override Refii.Ui.Engine_UiOptionsPageLayout? OptionsPageLayout => Fable2OptionsPageLayout.Layout;

	public override void ReloadModData()
	{
		Engine_UiSpellAssign.ReloadSecondary();
		Engine_UiModAbilities.Reload();
	}

	public override Refii.Game.GameTitleInput Input => Fable2Input.Instance;

	public override bool HasWeaponAugmentHook => true;

	public override System.Collections.Generic.IEnumerable<Refii.Game.GameDevTab> GuestDevTabs()
	{
		yield return new GameDevTabGuest();
	}

	public override Refii.Game.GameDevLuaTitleKit DevLuaKit() => DevKit;

	private static string BuildDogBreedChunk(string recordName, string label)
	{
		string recLiteral = Refii.Mods.ModLuaLane.Literal(recordName);
		string labelLiteral = Refii.Mods.ModLuaLane.Literal(label);
		return
			"local dog = GetDog()\n" +
			"assert(dog and dog:IsAlive(), 'no active dog')\n" +
			"assert(OnCarriedActionUseBase and OnCarriedActionUseBase.ApplyDogChange, 'ApplyDogChange unavailable')\n" +
			"local rec = GDB.GetRecord(" + recLiteral + ")\n" +
			"assert(rec and not rec:IsNull(), 'breed record not found: ' .. " + recLiteral + ")\n" +
			"local cur = dog:GetRecord()\n" +
			"if cur and not cur:IsNull() and cur:GetID() == rec:GetID() then\n" +
			"\treturn 'Dog is already ' .. " + labelLiteral + "\n" +
			"end\n" +
			"OnCarriedActionUseBase:ApplyDogChange(dog, rec)\n" +
			"return 'Dog breed swapped to ' .. " + labelLiteral;
	}

	private static readonly Refii.Game.GameDevLuaTitleKit DevKit = new(
		Presets: new Refii.Game.GameDevLuaPreset[]
		{
			// Hero -> Combat & Vitals
			new(
				"god_mode", "Combat & Vitals", "God Mode",
				"Toggle invulnerability on the hero (Debug.SetHeroGodMode).",
				"Debug.SetHeroGodMode(true); return 'Hero God Mode ON'",
				"Debug.SetHeroGodMode(false); return 'Hero God Mode OFF'",
				Tab: "Hero"),
			new(
				"inf_mana", "Combat & Vitals", "Infinite Mana",
				"Toggle infinite Will/mana on the hero (Debug.SetHeroManaInfinite).",
				"Debug.SetHeroManaInfinite(true); return 'Infinite Mana ON'",
				"Debug.SetHeroManaInfinite(false); return 'Infinite Mana OFF'",
				Tab: "Hero"),
			new(
				"full_heal", "Combat & Vitals", "Full Heal",
				"Restore hero health to maximum.",
				"local h = Refii.player_hero(1) or (QuestManager and QuestManager.HeroEntity and Refii.handle(QuestManager.HeroEntity))\n" +
				"assert(h, 'no active hero')\n" +
				"local _, max = Refii.health(h)\n" +
				"assert(max, 'health unavailable')\n" +
				"Refii.set_health(h, max)\n" +
				"return 'Healed to ' .. tostring(max)",
				Tab: "Hero"),
			new(
				"max_abilities", "Combat & Vitals", "Max All Abilities",
				"Set all hero Strength, Skill, and Will abilities to maximum level.",
				"Debug.SetHeroAbilityLevelsToMax(); return 'All hero abilities set to max'",
				Tab: "Hero"),
			new(
				"give_gold", "Combat & Vitals", "+10,000 Gold",
				"Add 10,000 gold to player 1's hero.",
				"local h = Refii.player_hero(1); assert(h, 'no active hero'); Refii.give_gold(h, 10000); return 'Gold: ' .. tostring(Refii.gold(h))",
				Tab: "Hero"),
			new(
				"give_xp", "Combat & Vitals", "+10,000 All XP",
				"Add 10,000 General, Strength, Skill, and Will experience.",
				"local h = Refii.player_hero(1); assert(h, 'no active hero')\n" +
				"for pool = 0, 3 do Refii.give_experience(h, pool, 10000) end\n" +
				"return 'Added 10,000 XP to all 4 pools'",
				Tab: "Hero"),
			new(
				"hero_pos", "Combat & Vitals", "Print Hero Position",
				"Print the current level, scenario, hero handle, and world coordinates.",
				"local h = QuestManager.HeroEntity; assert(h, 'no QuestManager.HeroEntity')\n" +
				"local p = h:GetPosition()\n" +
				"local lvl = (GetGameflowLevelName and GetGameflowLevelName()) or 'unknown'\n" +
				"local scen = (Layers and Layers.GetActiveScenarioForLevel and Layers.GetActiveScenarioForLevel('Albion', lvl)) or 'DefaultScenario'\n" +
				"print(string.format('level=%s scenario=%s hero=0x%X pos=(%.3f, %.3f, %.3f)', tostring(lvl), tostring(scen), Refii.handle(h) or 0, p:GetX(), p:GetY(), p:GetZ()))",
				Tab: "Hero"),
			// Hero -> Alignment & Physique
			new(
				"morality_good", "Alignment & Physique", "Morality: Pure Good (+1000)",
				"Set hero morality to +1000 (Pure Good).",
				"Debug.SetHeroMorality(1000); return 'Morality set to +1000 (Pure Good)'",
				Tab: "Hero"),
			new(
				"morality_neutral", "Alignment & Physique", "Morality: Neutral (0)",
				"Set hero morality to 0 (Neutral).",
				"Debug.SetHeroMorality(0); return 'Morality set to 0 (Neutral)'",
				Tab: "Hero"),
			new(
				"morality_evil", "Alignment & Physique", "Morality: Pure Evil (-1000)",
				"Set hero morality to -1000 (Pure Evil).",
				"Debug.SetHeroMorality(-1000); return 'Morality set to -1000 (Pure Evil)'",
				Tab: "Hero"),
			new(
				"purity_pure", "Alignment & Physique", "Purity: Pure (+1000)",
				"Set hero purity to +1000 (Pure).",
				"Debug.SetHeroPurity(1000); return 'Purity set to +1000 (Pure)'",
				Tab: "Hero"),
			new(
				"purity_corrupt", "Alignment & Physique", "Purity: Corrupt (-1000)",
				"Set hero purity to -1000 (Corrupt).",
				"Debug.SetHeroPurity(-1000); return 'Purity set to -1000 (Corrupt)'",
				Tab: "Hero"),
			new(
				"give_renown", "Alignment & Physique", "+10,000 Renown",
				"Add 10,000 renown to player 1's hero.",
				"local h = Refii.player_hero(1); assert(h, 'no active hero'); Refii.modify_renown(h, 10000); return 'Added 10,000 Renown'",
				Tab: "Hero"),
			new(
				"fat_thin", "Alignment & Physique", "Body: Thin (0.0)",
				"Set hero fatness to 0.0.",
				"Debug.SetHeroFat(0.0); return 'Hero fatness set to 0.0'",
				Tab: "Hero"),
			new(
				"fat_heavy", "Alignment & Physique", "Body: Heavy (1.0)",
				"Set hero fatness to 1.0.",
				"Debug.SetHeroFat(1.0); return 'Hero fatness set to 1.0'",
				Tab: "Hero"),
			new(
				"age_young", "Alignment & Physique", "Age: Young (18)",
				"Set hero age to 18.",
				"Debug.SetHeroAge(18); return 'Hero age set to 18'",
				Tab: "Hero"),
			new(
				"age_old", "Alignment & Physique", "Age: Old (65)",
				"Set hero age to 65.",
				"Debug.SetHeroAge(65); return 'Hero age set to 65'",
				Tab: "Hero"),
			// Hero -> Dog
			new(
				"dog_breed_default", "Dog", "Default Dog",
				"Swap your dog to the classic default breed (CreatureDogHero), preserving collars, levels, and tricks.",
				BuildDogBreedChunk("CreatureDogHero", "Default Dog"),
				Tab: "Hero"),
			new(
				"dog_breed_husky", "Dog", "Husky",
				"Swap your dog to the Husky breed (CreatureDogHeroHusky), preserving collars, levels, and tricks.",
				BuildDogBreedChunk("CreatureDogHeroHusky", "Husky"),
				Tab: "Hero"),
			new(
				"dog_breed_bloodhound", "Dog", "Bloodhound",
				"Swap your dog to the Bloodhound breed (CreatureDogHeroBloodhound), preserving collars, levels, and tricks.",
				BuildDogBreedChunk("CreatureDogHeroBloodhound", "Bloodhound"),
				Tab: "Hero"),
			new(
				"dog_breed_dalmatian", "Dog", "Dalmatian",
				"Swap your dog to the Dalmatian breed (CreatureDogHeroDalmation), preserving collars, levels, and tricks.",
				BuildDogBreedChunk("CreatureDogHeroDalmation", "Dalmatian"),
				Tab: "Hero"),
			new(
				"dog_teleport", "Dog", "Teleport Dog to Hero",
				"Teleport your dog near the hero.",
				"local d = GetDog(); assert(d and d:IsAlive(), 'no active dog'); Dog.TeleportNearMasterOffScreen(d); return 'Teleported dog near hero'",
				Tab: "Hero"),
			// World -> Camera & Time
			new(
				"free_cam", "Camera & Time", "Free Camera",
				"Toggle free camera (mouse looks when dev menu unfocused, WASD + E/Q move, Shift fast, Ctrl slow).",
				"Debug.SetUseFreeCamera(true); return 'Free Camera ON (unfocus dev menu to fly)'",
				"Debug.SetUseFreeCamera(false); return 'Free Camera OFF'",
				Tab: "World"),
			new(
				"time_dawn", "Camera & Time", "Dawn (06:00)",
				"Set world time of day to 06:00.",
				"Refii.set_time_of_day(6); return 'Time set to 06:00'",
				Tab: "World"),
			new(
				"time_noon", "Camera & Time", "Noon (12:00)",
				"Set world time of day to 12:00.",
				"Refii.set_time_of_day(12); return 'Time set to 12:00'",
				Tab: "World"),
			new(
				"time_dusk", "Camera & Time", "Dusk (18:00)",
				"Set world time of day to 18:00.",
				"Refii.set_time_of_day(18); return 'Time set to 18:00'",
				Tab: "World"),
			new(
				"time_night", "Camera & Time", "Midnight (00:00)",
				"Set world time of day to 00:00.",
				"Refii.set_time_of_day(0); return 'Time set to 00:00'",
				Tab: "World"),
			new(
				"speed_pause", "Camera & Time", "Game Speed: Pause (0x)",
				"Freeze the guest simulation via GameGuestHold while host Free Camera keeps flying.",
				"return 'World Simulation PAUSED'",
				"return 'World Simulation RESUMED'",
				Tab: "World"),
			new(
				"bullet_slow", "Camera & Time", "Game Speed: 0.25x (Slow-Mo)",
				"Set world time speed to 0.25x (Timing.SetWorldSecondsPerSecond).",
				"Timing.SetWorldSecondsPerSecond(0.25); return 'World speed set to 0.25x'",
				Tab: "World"),
			new(
				"bullet_normal", "Camera & Time", "Game Speed: 1.0x (Normal)",
				"Restore normal world time speed (1.0x).",
				"Timing.SetWorldSecondsPerSecond(1.0); return 'World speed set to 1.0x'",
				Tab: "World"),
			new(
				"bullet_fast", "Camera & Time", "Game Speed: 2.0x (Fast)",
				"Set world time speed to 2.0x (Timing.SetWorldSecondsPerSecond).",
				"Timing.SetWorldSecondsPerSecond(2.0); return 'World speed set to 2.0x'",
				Tab: "World"),
			new(
				"ai_scripts", "Camera & Time", "AI Scripts",
				"Toggle NPC AI script updates (Debug.SetUpdateAIScripts).",
				"Debug.SetUpdateAIScripts(true); return 'AI Scripts ON'",
				"Debug.SetUpdateAIScripts(false); return 'AI Scripts OFF'",
				DefaultOn: true,
				Tab: "World"),
			new(
				"use_physics", "Camera & Time", "Physics",
				"Toggle physics simulation (Debug.SetUsePhysics).",
				"Debug.SetUsePhysics(true); return 'Physics ON'",
				"Debug.SetUsePhysics(false); return 'Physics OFF'",
				DefaultOn: true,
				Tab: "World"),
		},
		Spawns: new Refii.Game.GameDevLuaSpawnOption[]
		{
			new("CreatureBalverine", "Balverine"),
			new("CreatureBandit", "Bandit"),
			new("CreatureHobbe", "Hobbe"),
			new("CreatureLuciensGuard", "Lucien's Guard"),
			new("CreatureHollowMan", "Hollow Man"),
			new("CreatureBeetle", "Beetle"),
			new("CreatureTroll", "Troll"),
			new("CreatureBanshee", "Banshee"),
		},
		BuildSpawnChunk: recordName =>
		{
			string literal = Refii.Mods.ModLuaLane.Literal(recordName.Trim());
			return
				"local h = QuestManager.HeroEntity; assert(h, 'no QuestManager.HeroEntity')\n" +
				"local p = h:GetPosition()\n" +
				"local rec = " + literal + "\n" +
				"_G._RefiiDevSpawns = _G._RefiiDevSpawns or {}\n" +
				"local idx = #_G._RefiiDevSpawns + 1\n" +
				"local ent = Debug.CreateEntityAtPosition(rec, 'RefiiDevSpawn_' .. idx, CVector3(p:GetX() + 3.0, p:GetY() + 2.0, p:GetZ()))\n" +
				"assert(ent, 'spawn failed for ' .. rec)\n" +
				"_G._RefiiDevSpawns[idx] = ent\n" +
				"return 'Spawned ' .. rec .. ' #' .. idx";
		},
		ClearSpawnsChunk:
			"local list = _G._RefiiDevSpawns or {}\n" +
			"local n = 0\n" +
			"for _, ent in ipairs(list) do\n" +
			"\tif ent and ent:IsAlive() then ent:Destroy(); n = n + 1 end\n" +
			"end\n" +
			"_G._RefiiDevSpawns = {}\n" +
			"return 'Despawned ' .. n .. ' dev entity(ies)'",
		Items: new Refii.Game.GameDevLuaSpawnOption[]
		{
			new("ObjectInventoryPotionHealth_5", "Health Potion (5-Star)"),
			new("ObjectInventoryPotionResurrection", "Resurrection Phial"),
			new("ObjectInventoryPotionExperienceGeneral_5", "General XP Potion (5-Star)"),
			new("ObjectInventoryPotionExperienceStrength_5", "Strength XP Potion (5-Star)"),
			new("ObjectInventoryPotionExperienceSkill_5", "Skill XP Potion (5-Star)"),
			new("ObjectInventoryPotionExperienceWill_5", "Will XP Potion (5-Star)"),
			new("ObjectInventoryPotionYouth", "Potion of Youth"),
			new("ObjectInventoryPotionScarReduction_5", "Scar Reduction Potion"),
			new("ObjectInventoryPotionFatReduction_5", "Fat Reduction Potion"),
			new("ObjectInventoryPotionAttractiveness", "Attractiveness Potion"),
			new("ObjectInventoryFoodAndDrinkCrunchyChick", "Crunchy Chick"),
			new("ObjectInventorySilverKey", "Silver Key"),
			new("ObjectInventoryLantern", "Lantern"),
			new("ObjectInventory_L_Longsword_Spartan", "Hal's Sword"),
			new("ObjectInventory_Legend_Axe", "The Chopper"),
		},
		BuildGiveItemChunk: (recordName, count) =>
		{
			string literal = Refii.Mods.ModLuaLane.Literal(recordName.Trim());
			int qty = System.Math.Clamp(count, 1, 999);
			return
				"local h = QuestManager.HeroEntity; assert(h, 'no QuestManager.HeroEntity')\n" +
				"local rec = " + literal + "\n" +
				"local r = GDB.GetRecord(rec)\n" +
				"assert(r and not r:IsNull(), 'item record not found: ' .. rec)\n" +
				"for i = 1, " + qty + " do Inventory.AddItemOfType(h, rec) end\n" +
				"return 'Added " + qty + "x ' .. rec";
		},
		Levels: new Refii.Game.GameDevLuaLevelOption[]
		{
			new("BWSMarket", "Bowerstone Market"),
			new("BWSSlums", "Bowerstone Old Town"),
			new("BWSCastle", "Bowerstone Castle"),
			new("BWSCemetery", "Bowerstone Cemetery"),
			new("BowerLake", "Bower Lake"),
			new("GuildCave", "Guild Cave"),
			new("Oakfield", "Oakfield"),
			new("Rookridge", "Rookridge"),
			new("Brightwood", "Brightwood"),
			new("Westcliff", "Westcliff"),
			new("Wraithmarsh", "Wraithmarsh"),
			new("Bloodstone", "Bloodstone"),
			new("FairfaxGardens", "Fairfax Gardens"),
			new("TatteredSpire", "The Tattered Spire"),
			new("Ravenscar", "Ravenscar Keep"),
		},
		BuildTeleportLevelChunk: (world, levelKey, scenario) =>
		{
			string worldLit = Refii.Mods.ModLuaLane.Literal(string.IsNullOrWhiteSpace(world) ? "Albion" : world.Trim());
			string levelLit = Refii.Mods.ModLuaLane.Literal(levelKey.Trim());
			string scenarioLit = Refii.Mods.ModLuaLane.Literal(scenario?.Trim() ?? string.Empty);
			return
				"local world, level, scenario = " + worldLit + ", " + levelLit + ", " + scenarioLit + "\n" +
				"if scenario ~= '' and Layers and Layers.ActivateScenario then\n" +
				"\tLayers.ActivateScenario(world, level, scenario)\n" +
				"end\n" +
				"Debug.LoadLevel(world, level, '')\n" +
				"return 'Loading ' .. world .. '/' .. level .. (scenario ~= '' and (' [' .. scenario .. ']') or '')";
		},
		ReloadLevelChunk:
			"Debug.ReloadCurrentLevel(); return 'Reloading current level'");

	public override uint? PlayerBuilding(int player) =>
		player == 2 ? Fable2Bridge.PlayerTwoBuilding() : Fable2Bridge.HeroBuilding();

	public override int HighlightWidthTexels => Fable2Bridge.HighlightWidthTexels();

	public override int TargetedBy(uint entity) => Fable2Bridge.TargetedBy(entity);

	/// <summary>Merges Fable 2 host-computed worn clothing dye composites on dirty updates.</summary>
	public override Refii.Host.HostBridge.GuestTextureComposite[] MergeHostWornDyes(
		uint entityAddress, Refii.Host.HostBridge.GuestTextureComposite[] guestLayers)
	{
		var worn = Fable2Bridge.GetEntityWornDyes(entityAddress, out bool isOpen);
		if (worn.Count == 0)
		{
			return guestLayers;
		}

		var states = new Refii.Hero.ClothingDyeState[worn.Count];
		for (int i = 0; i < worn.Count; ++i)
		{
			Fable2Bridge.WornDye w = worn[i];
			states[i] = new Refii.Hero.ClothingDyeState(
				w.Record,
				w.Primary is { } p ? new Refii.Hero.ClothingSlotDye(p.Red, p.Green, p.Blue, p.Brightness) : null,
				w.Secondary is { } s ? new Refii.Hero.ClothingSlotDye(s.Red, s.Green, s.Blue, s.Brightness) : null);
		}

		return Refii.Hero.Engine_ClothingDyeLayers.MergeWornDyes(guestLayers, states, isOpen);
	}
	// The pub games' SWF assets: bitmaps, shapes and fonts under game://FlashGames/.

	public override void IndexLooseData(Refii.Bnk.BnkFileSystem? filesystem, string gameDirectory) =>
		PubGames.Engine_SwfAssets.Index(filesystem, gameDirectory);

	public override void AddResourceLoaders() => PubGames.Engine_SwfAssets.EnsureLoaders();

	public override void RemoveResourceLoaders() => PubGames.Engine_SwfAssets.RemoveLoaders();

	public override void PrepareEditor()
	{
		try
		{
			PubGames.Engine_SwfAssets.EnsureLoaders();
			PubGames.Engine_SwfAssets.EnsureIndexed();
		}
		catch (System.Exception exception)
		{
			Godot.GD.PushWarning($"[swf] pub games not indexed: {exception.Message}");
		}
	}

	public override TitleAssetKind AssetKind(string virtualPath) =>
		PubGames.Engine_SwfAssets.RecognisesTexture(virtualPath) ? TitleAssetKind.Texture
		: PubGames.Engine_SwfAssets.RecognisesMesh(virtualPath) ? TitleAssetKind.Mesh
		: PubGames.Engine_SwfAssets.RecognisesFont(virtualPath) ? TitleAssetKind.Font
		: TitleAssetKind.None;

	public override Godot.Image? AssetImage(string virtualPath) => PubGames.Engine_SwfAssets.TryGetImage(virtualPath);
}
