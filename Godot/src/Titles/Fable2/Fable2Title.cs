namespace Refii.Titles.Fable2;

using System.Linq;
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

	// ---------------------------------------------------------------- a stock game loads every save

	/// <summary>The two guest files that carry the Lua section (Engine_SaveLuaCheck).</summary>
	public override System.Collections.Generic.IReadOnlyList<string> SaveFilesChecked { get; } =
		new[] { "mainsave.bin", "failquestsave.bin" };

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

	private static void Tell(string file, Engine_SaveLuaCheck.Report report)
	{
		if (report.Clean)
		{
			Godot.GD.Print($"[save-compat] {file}: holds nothing of ours ({report.Summary()})");
			return;
		}

		Godot.GD.PushError($"[save-compat] STOCK-INCOMPATIBLE {file}: {report.Summary()}");
		foreach (Engine_SaveLuaCheck.Finding f in System.Linq.Enumerable.Take(report.Findings, 12))
		{
			Godot.GD.PushError($"[save-compat]   {f.Kind}: {f.What} {f.Name} at {f.Where}");
		}
	}

	/// <summary>
	/// The stock names for the save in <paramref name="directory"/>: the list the game wrote beside it, and
	/// every list read before (kept in the title's cache, the union: a name never stops being stock).
	/// </summary>
	private static Engine_SaveLuaCheck.StockNames StockNamesFor(string directory)
	{
		var names = new Engine_SaveLuaCheck.StockNames();
		string cache = System.IO.Path.Combine(Refii.Core.Engine_Title.Active.CacheDirectory, "save-compat", "stock_permanents.txt");
		names.Merge(Engine_SaveLuaCheck.StockNames.FromFile(cache));
		Engine_SaveLuaCheck.StockNames? slot = Engine_SaveLuaCheck.StockNames.ForSlot(directory);
		if (slot != null)
		{
			int before = names.Hashes.Count + names.Strings.Count;
			names.Merge(slot);
			if (names.Hashes.Count + names.Strings.Count != before)
			{
				try
				{
					System.IO.Directory.CreateDirectory(System.IO.Path.GetDirectoryName(cache)!);
					System.IO.File.WriteAllText(cache + ".tmp", names.Text());
					System.IO.File.Move(cache + ".tmp", cache, overwrite: true);
				}
				catch (System.Exception e) when (e is System.IO.IOException or System.UnauthorizedAccessException)
				{
					Godot.GD.PushWarning($"[save-compat] the stock names could not be kept: {e.Message}");
				}
			}
		}

		return names;
	}

	public override string? PrepareForStock(Refii.Save.SaveStream save, string directory, string file, out bool changed)
	{
		changed = false;
		if (Engine_SaveLuaStream.FindIn(save) < 0)
		{
			return null;
		}

		Engine_SaveLuaCheck.Report? report;
		try
		{
			lock (SaveCheckLock)
			{
				Engine_SaveLuaCheck.ConvertSave(save, SaveNames(), Engine_SaveLuaCheck.ConvertMode.Full, out changed);
				report = Engine_SaveLuaCheck.CheckSave(save, SaveNames(), StockNamesFor(directory));
			}
		}
		catch (System.IO.InvalidDataException e)
		{
			return "its script data could not be read (" + e.Message + ")";
		}

		if (report == null)
		{
			return null;
		}

		if (changed)
		{
			Godot.GD.Print($"[save-compat] copy for a console: {file} from an earlier build converted");
		}

		Tell("copy for a console, " + file, report);
		if (report.Clean)
		{
			return null;
		}

		return report.Findings.Any(f => f.What == "no stock names")
			? "Refii does not know the game's own script names yet, so it cannot prove a console can load it. Play and save once in Refii, then copy it again"
			: "it holds script state a stock game cannot load (an earlier Refii build's, or a game this version of Refii has not saved yet). Load it in this version of Refii and save once, then copy it again";
	}

	/// <summary>
	/// Before the guest reads a save (the load gate): our frames an earlier build left in its files are
	/// unwound (Engine_SaveLuaCheck ConvertMode.Load), the file before it kept once beside it
	/// (<c>refii_&lt;file&gt;_earlier_build</c>, a file the game never reads). The rest of an earlier build's
	/// state (its keys, its names) our load moves and our next save writes as this build does.
	/// </summary>
	public override void PrepareSaveForLoad(string directory)
	{
		lock (SaveCheckLock)
		{
			foreach (string file in SaveFilesChecked)
			{
				string path = System.IO.Path.Combine(directory, file);
				if (!System.IO.File.Exists(path))
				{
					continue;
				}

				try
				{
					Refii.Save.SaveStream save = Refii.Save.SaveStream.ReadFile(path);
					if (Engine_SaveLuaStream.FindIn(save) < 0)
					{
						continue;
					}

					Engine_SaveLuaCheck.Report? report = Engine_SaveLuaCheck.ConvertSave(save, SaveNames(),
						Engine_SaveLuaCheck.ConvertMode.Load, out bool changed);
					if (!changed || report == null)
					{
						continue;
					}

					string kept = System.IO.Path.Combine(directory, "refii_" + System.IO.Path.GetFileNameWithoutExtension(file) + "_earlier_build.bin");
					if (!System.IO.File.Exists(kept))
					{
						System.IO.File.Copy(path, kept);
					}

					save.WriteFile(path);
					Godot.GD.Print($"[save-compat] {System.IO.Path.GetFileName(directory)}/{file}: an earlier build's frames unwound before the load ({report.Summary()})");
				}
				catch (System.Exception e) when (e is System.IO.IOException or System.IO.InvalidDataException
					or System.UnauthorizedAccessException)
				{
					Godot.GD.PushWarning($"[save-compat] {System.IO.Path.GetFileName(directory)}/{file} could not be read before the load: {e.Message}");
				}
			}
		}
	}

	/// <summary>
	/// After the guest wrote a save: each file with a Lua section is read back and held to the strict
	/// check (every name a stock permanent). An earlier build's file in the slot (a <c>failquestsave.bin</c>
	/// the game writes again only at a quest start), or — the backstop — anything of ours the save still
	/// carried, is converted at once (Engine_SaveLuaCheck.ConvertSave); what is still not clean is a
	/// defect, logged as one (<c>STOCK-INCOMPATIBLE</c>). Off the frame: the files are megabytes; a file
	/// the game rewrote meanwhile is left to the next check.
	/// </summary>
	public override void CheckWrittenSave(string directory)
	{
		System.Threading.Tasks.Task.Run(() =>
		{
			lock (SaveCheckLock)
			{
				Engine_SaveLuaCheck.StockNames stock = StockNamesFor(directory);
				foreach (string file in SaveFilesChecked)
				{
					string path = System.IO.Path.Combine(directory, file);
					string label = System.IO.Path.GetFileName(directory) + "/" + file;
					if (!System.IO.File.Exists(path))
					{
						continue;
					}

					try
					{
						System.DateTime written = System.IO.File.GetLastWriteTimeUtc(path);
						Refii.Save.SaveStream save = Refii.Save.SaveStream.ReadFile(path);
						Engine_SaveLuaCheck.ConvertSave(save, SaveNames(), Engine_SaveLuaCheck.ConvertMode.Full, out bool changed);
						Engine_SaveLuaCheck.Report? report = Engine_SaveLuaCheck.CheckSave(save, SaveNames(), stock);
						if (report == null)
						{
							continue;
						}

						if (changed)
						{
							if (System.IO.File.GetLastWriteTimeUtc(path) != written)
							{
								continue;
							}

							save.WriteFile(path);
							Godot.GD.Print($"[save-compat] {label} from an earlier build converted");
						}

						Tell(label, report);
					}
					catch (System.Exception e) when (e is System.IO.IOException or System.IO.InvalidDataException
						or System.UnauthorizedAccessException)
					{
						Godot.GD.PushWarning($"[save-compat] {label} could not be checked: {e.Message}");
					}
				}
			}
		});
	}

	protected override void Install()
	{
		Fable2PageProviders.Register();
		Fable2MenuSources.Register();
		Refii.Ui.Engine_UiVerbs.AddTitleVerbs(Fable2UiVerbs.All);
		Refii.Ui.Engine_UiHostOptionsPage.Register(Engine_UiVibrationOptions.OpenCommand, _ => Engine_UiVibrationOptions.Page);
	}

	public override void RegisterUiVerbs(Refii.Ui.Engine_UiCommandSet set) => Fable2UiVerbs.RegisterHandlers(set);

	public override Godot.Node CreateUi() => new GameUi { Name = "GameUi" };

	public override Godot.Control CreateTouchControls() => new AndroidTouchControls { Name = "AndroidTouchControls" };

	public override void ApplyUiTemplates(Refii.Ui.Engine_UiTemplateSet set) => Fable2UiTemplates.Apply(set);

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

	public override bool InteractionBoardUp => GamePubGames.Showing.Length != 0;

	public override string? UseItemAction(uint record) => $"{Engine_UiInventorySource.InventoryAction}use:{record}";

	public override string? FindSaveDirectory(string saveRoot, string save) => Engine_SaveHero.FindSaveDirectory(saveRoot, save);

	/// <summary>
	/// A Fable 2 save's own files, the ones a 360 writes inside its STFS package: what a console or
	/// Xenia reads, and all a copy for one carries.
	/// </summary>
	private static readonly string[] GuestSaveFiles =
	{
		"mainsave.bin", "herosave.bin", "chaptersave.bin", "saveuid.bin", "texturemorphs.bin",
		"failquestsave.bin", "Fable2PubInfo.xml",
	};

	public override System.Collections.Generic.IReadOnlyList<string> SaveGuestFiles => GuestSaveFiles;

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

	public override uint CompanionEntityAddress => Fable2Bridge.GetMinimapLive().Dog;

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

	public override void ReloadModData()
	{
		Engine_UiSpellAssign.ReloadSecondary();
		Engine_UiModAbilities.Reload();
	}

	public override Refii.Game.GameTitleInput Input => Fable2Input.Instance;

	public override System.Collections.Generic.IEnumerable<Refii.Game.GameDevTab> GuestDevTabs()
	{
		yield return new GameDevTabGuest();
	}

	public override Refii.Game.GameDevLuaTitleKit DevLuaKit() => DevKit;

	private static readonly Refii.Game.GameDevLuaTitleKit DevKit = new(
		Presets: new Refii.Game.GameDevLuaPreset[]
		{
			new(
				"god_mode", "Hero & Combat", "God Mode",
				"Toggle invulnerability on the hero (Debug.SetHeroGodMode).",
				"Debug.SetHeroGodMode(true); return 'Hero God Mode ON'",
				"Debug.SetHeroGodMode(false); return 'Hero God Mode OFF'"),
			new(
				"full_heal", "Hero & Combat", "Full Heal",
				"Restore hero health to maximum.",
				"local h = Refii.player_hero(1) or (QuestManager and QuestManager.HeroEntity and Refii.handle(QuestManager.HeroEntity))\n" +
				"assert(h, 'no active hero')\n" +
				"local _, max = Refii.health(h)\n" +
				"assert(max, 'health unavailable')\n" +
				"Refii.set_health(h, max)\n" +
				"return 'Healed to ' .. tostring(max)"),
			new(
				"give_gold", "Hero & Combat", "+10,000 Gold",
				"Add 10,000 gold to player 1's hero.",
				"local h = Refii.player_hero(1); assert(h, 'no active hero'); Refii.give_gold(h, 10000); return 'Gold: ' .. tostring(Refii.gold(h))"),
			new(
				"give_xp", "Hero & Combat", "+10,000 All XP",
				"Add 10,000 General, Strength, Skill, and Will experience.",
				"local h = Refii.player_hero(1); assert(h, 'no active hero')\n" +
				"for pool = 0, 3 do Refii.give_experience(h, pool, 10000) end\n" +
				"return 'Added 10,000 XP to all 4 pools'"),
			new(
				"hero_pos", "Hero & Combat", "Print Hero Position",
				"Print the hero entity address and current coordinates.",
				"local h = QuestManager.HeroEntity; assert(h, 'no QuestManager.HeroEntity')\n" +
				"local p = h:GetPosition()\n" +
				"print(string.format('hero=0x%X pos=(%.3f, %.3f, %.3f)', Refii.handle(h) or 0, p:GetX(), p:GetY(), p:GetZ()))"),
			new(
				"time_dawn", "World & Time", "Dawn (06:00)",
				"Set world time of day to 06:00.",
				"Refii.set_time_of_day(6); return 'Time set to 06:00'"),
			new(
				"time_noon", "World & Time", "Noon (12:00)",
				"Set world time of day to 12:00.",
				"Refii.set_time_of_day(12); return 'Time set to 12:00'"),
			new(
				"time_dusk", "World & Time", "Dusk (18:00)",
				"Set world time of day to 18:00.",
				"Refii.set_time_of_day(18); return 'Time set to 18:00'"),
			new(
				"time_night", "World & Time", "Midnight (00:00)",
				"Set world time of day to 00:00.",
				"Refii.set_time_of_day(0); return 'Time set to 00:00'"),
			new(
				"free_cam", "World & Time", "Free Camera",
				"Toggle debug free camera (Debug.SetUseFreeCamera).",
				"Debug.SetUseFreeCamera(true); return 'Free Camera ON'",
				"Debug.SetUseFreeCamera(false); return 'Free Camera OFF'"),
			new(
				"ai_scripts", "World & Time", "AI Scripts",
				"Toggle NPC AI script updates (Debug.SetUpdateAIScripts).",
				"Debug.SetUpdateAIScripts(true); return 'AI Scripts ON'",
				"Debug.SetUpdateAIScripts(false); return 'AI Scripts OFF'",
				DefaultOn: true),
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
			"return 'Despawned ' .. n .. ' dev entity(ies)'");

	public override uint? PlayerBuilding(int player) =>
		player == 2 ? Fable2Bridge.PlayerTwoBuilding() : Fable2Bridge.HeroBuilding();

	public override int HighlightWidthTexels => Fable2Bridge.HighlightWidthTexels();

	public override void ClearStatedHighlights() => Fable2Bridge.ClearStatedHighlights();

	public override int TargetedBy(uint entity) => Fable2Bridge.TargetedBy(entity);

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
