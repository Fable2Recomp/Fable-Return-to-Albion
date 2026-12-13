using System;
using System.Collections.Generic;
using Refii.Mods;

namespace Refii.Game;

/// <summary>
/// Shared, zero-UI Dev-Menu Lua preset and chunk builders shared across Fable 2 and Fable 3
/// (<c>Fable2Title.DevLuaKit</c>, <c>Fable3Title.DevLuaKit</c>) so camera, time, alignment,
/// spawner, item, and level-teleport scripts remain DRY.
/// </summary>
public static class GameDevLuaShared
{
	public const string ReloadLevelChunk = "Debug.ReloadCurrentLevel(); return 'Reloading current level'";

	public const string ClearSpawnsChunk =
		"local list = _G._RefiiDevSpawns or {}\n" +
		"local n = 0\n" +
		"for _, ent in ipairs(list) do\n" +
		"\tif ent and ent.IsAlive and ent:IsAlive() then pcall(function() ent:Destroy() end); n = n + 1 end\n" +
		"end\n" +
		"_G._RefiiDevSpawns = {}\n" +
		"return 'Despawned ' .. n .. ' dev entity(ies)'";

	public static IEnumerable<GameDevLuaPreset> BuildWorldCameraAndTimePresets(
		bool twoArgWorldSpeed = false,
		bool includeQuestScriptsToggle = false)
	{
		string speedSuffix = twoArgWorldSpeed ? ", false" : string.Empty;

		yield return new GameDevLuaPreset(
			"free_cam", "Camera & Time", "Free Camera",
			"Toggle free camera (mouse looks when dev menu unfocused, WASD + E/Q move, Shift fast, Ctrl slow).",
			"Debug.SetUseFreeCamera(true); return 'Free Camera ON (unfocus dev menu to fly)'",
			"Debug.SetUseFreeCamera(false); return 'Free Camera OFF'",
			Tab: "World");
		yield return new GameDevLuaPreset(
			"time_dawn", "Camera & Time", "Dawn (06:00)",
			"Set world time of day to 06:00.",
			"Refii.set_time_of_day(6); return 'Time set to 06:00'",
			Tab: "World");
		yield return new GameDevLuaPreset(
			"time_noon", "Camera & Time", "Noon (12:00)",
			"Set world time of day to 12:00.",
			"Refii.set_time_of_day(12); return 'Time set to 12:00'",
			Tab: "World");
		yield return new GameDevLuaPreset(
			"time_dusk", "Camera & Time", "Dusk (18:00)",
			"Set world time of day to 18:00.",
			"Refii.set_time_of_day(18); return 'Time set to 18:00'",
			Tab: "World");
		yield return new GameDevLuaPreset(
			"time_night", "Camera & Time", "Midnight (00:00)",
			"Set world time of day to 00:00.",
			"Refii.set_time_of_day(0); return 'Time set to 00:00'",
			Tab: "World");
		yield return new GameDevLuaPreset(
			"speed_pause", "Camera & Time", "Game Speed: Pause (0x)",
			"Freeze the guest simulation via GameGuestHold while host Free Camera keeps flying.",
			"return 'World Simulation PAUSED'",
			"return 'World Simulation RESUMED'",
			Tab: "World");
		yield return new GameDevLuaPreset(
			"bullet_slow", "Camera & Time", "Game Speed: 0.25x (Slow-Mo)",
			"Set world time speed to 0.25x (Timing.SetWorldSecondsPerSecond).",
			$"Timing.SetWorldSecondsPerSecond(0.25{speedSuffix}); return 'World speed set to 0.25x'",
			Tab: "World");
		yield return new GameDevLuaPreset(
			"bullet_normal", "Camera & Time", "Game Speed: 1.0x (Normal)",
			"Restore normal world time speed (1.0x).",
			$"Timing.SetWorldSecondsPerSecond(1.0{speedSuffix}); return 'World speed set to 1.0x'",
			Tab: "World");
		yield return new GameDevLuaPreset(
			"bullet_fast", "Camera & Time", "Game Speed: 2.0x (Fast)",
			"Set world time speed to 2.0x (Timing.SetWorldSecondsPerSecond).",
			$"Timing.SetWorldSecondsPerSecond(2.0{speedSuffix}); return 'World speed set to 2.0x'",
			Tab: "World");
		yield return new GameDevLuaPreset(
			"ai_scripts", "Camera & Time", "AI Scripts",
			"Toggle NPC AI script updates (Debug.SetUpdateAIScripts).",
			"Debug.SetUpdateAIScripts(true); return 'AI Scripts ON'",
			"Debug.SetUpdateAIScripts(false); return 'AI Scripts OFF'",
			DefaultOn: true,
			Tab: "World");
		yield return new GameDevLuaPreset(
			"use_physics", "Camera & Time", "Physics",
			"Toggle physics simulation (Debug.SetUsePhysics).",
			"Debug.SetUsePhysics(true); return 'Physics ON'",
			"Debug.SetUsePhysics(false); return 'Physics OFF'",
			DefaultOn: true,
			Tab: "World");

		if (includeQuestScriptsToggle)
		{
			yield return new GameDevLuaPreset(
				"quest_scripts", "Camera & Time", "Quest Scripts",
				"Toggle quest script updates (Debug.SetUpdateQuestScripts).",
				"Debug.SetUpdateQuestScripts(true); return 'Quest Scripts ON'",
				"Debug.SetUpdateQuestScripts(false); return 'Quest Scripts OFF'",
				DefaultOn: true,
				Tab: "World");
		}
	}

	public static IEnumerable<GameDevLuaPreset> BuildAlignmentAndPhysiquePresets(
		string puritySetter,
		string purityLabel,
		string heroHandleExpr)
	{
		yield return new GameDevLuaPreset(
			"morality_good", "Alignment & Physique", "Morality: Pure Good (+1000)",
			"Set hero morality to +1000 (Pure Good).",
			"Debug.SetHeroMorality(1000); return 'Morality set to +1000 (Pure Good)'",
			Tab: "Hero");
		yield return new GameDevLuaPreset(
			"morality_neutral", "Alignment & Physique", "Morality: Neutral (0)",
			"Set hero morality to 0 (Neutral).",
			"Debug.SetHeroMorality(0); return 'Morality set to 0 (Neutral)'",
			Tab: "Hero");
		yield return new GameDevLuaPreset(
			"morality_evil", "Alignment & Physique", "Morality: Pure Evil (-1000)",
			"Set hero morality to -1000 (Pure Evil).",
			"Debug.SetHeroMorality(-1000); return 'Morality set to -1000 (Pure Evil)'",
			Tab: "Hero");
		yield return new GameDevLuaPreset(
			"purity_pure", "Alignment & Physique", $"{purityLabel}: Pure (+1000)",
			$"Set hero {purityLabel.ToLowerInvariant()} to +1000 (Pure).",
			$"{puritySetter}(1000); return '{purityLabel} set to +1000 (Pure)'",
			Tab: "Hero");
		yield return new GameDevLuaPreset(
			"purity_corrupt", "Alignment & Physique", $"{purityLabel}: Corrupt (-1000)",
			$"Set hero {purityLabel.ToLowerInvariant()} to -1000 (Corrupt).",
			$"{puritySetter}(-1000); return '{purityLabel} set to -1000 (Corrupt)'",
			Tab: "Hero");
		yield return new GameDevLuaPreset(
			"give_renown", "Alignment & Physique", "+10,000 Renown",
			"Add 10,000 renown to the local hero.",
			$"local h = {heroHandleExpr}; assert(h, 'no active hero'); Refii.modify_renown(h, 10000); return 'Added 10,000 Renown'",
			Tab: "Hero");
		yield return new GameDevLuaPreset(
			"fat_thin", "Alignment & Physique", "Body: Thin (0.0)",
			"Set hero fatness to 0.0.",
			"Debug.SetHeroFat(0.0); return 'Hero fatness set to 0.0'",
			Tab: "Hero");
		yield return new GameDevLuaPreset(
			"fat_heavy", "Alignment & Physique", "Body: Heavy (1.0)",
			"Set hero fatness to 1.0.",
			"Debug.SetHeroFat(1.0); return 'Hero fatness set to 1.0'",
			Tab: "Hero");
		yield return new GameDevLuaPreset(
			"age_young", "Alignment & Physique", "Age: Young (18)",
			"Set hero age to 18.",
			"Debug.SetHeroAge(18); return 'Hero age set to 18'",
			Tab: "Hero");
		yield return new GameDevLuaPreset(
			"age_old", "Alignment & Physique", "Age: Old (65)",
			"Set hero age to 65.",
			"Debug.SetHeroAge(65); return 'Hero age set to 65'",
			Tab: "Hero");
	}

	public static bool IsHexRecordId(string? key)
	{
		if (string.IsNullOrWhiteSpace(key))
		{
			return false;
		}

		ReadOnlySpan<char> span = key.AsSpan().Trim();
		if (span.Length is < 3 or > 10 || span[0] != '0' || (span[1] != 'x' && span[1] != 'X'))
		{
			return false;
		}

		for (int i = 2; i < span.Length; i++)
		{
			if (!Uri.IsHexDigit(span[i]))
			{
				return false;
			}
		}

		return true;
	}

	public static string BuildEntitySpawnChunk(string recordName, string heroExpr, bool isFable3 = false)
	{
		string trimmed = recordName.Trim();
		string literal = ModLuaLane.Literal(trimmed);
		if (!IsHexRecordId(trimmed))
		{
			return
				$"local h = {heroExpr}; assert(h, 'no active hero')\n" +
				"local p = h:GetPosition()\n" +
				"local rec = " + literal + "\n" +
				"_G._RefiiDevSpawns = _G._RefiiDevSpawns or {}\n" +
				"local idx = #_G._RefiiDevSpawns + 1\n" +
				"local ent = Debug.CreateEntityAtPosition(rec, 'RefiiDevSpawn_' .. idx, CVector3(p:GetX() + 3.0, p:GetY() + 2.0, p:GetZ()))\n" +
				"assert(ent, 'spawn failed for ' .. rec)\n" +
				"_G._RefiiDevSpawns[idx] = ent\n" +
				"return 'Spawned ' .. rec .. ' #' .. idx";
		}

		if (isFable3)
		{
			return
				$"local h = {heroExpr}; assert(h, 'no active hero')\n" +
				"local p = h:GetPosition()\n" +
				"local rec = " + literal + "\n" +
				"assert(Refii and Refii._record_id, 'Rebuild Fable 3 native hooks to spawn unnamed GDB records by ID (' .. rec .. ')')\n" +
				"assert(CreateEntityFromIDAtPosition, 'CreateEntityFromIDAtPosition unavailable')\n" +
				"local id = Refii._record_id(rec)\n" +
				"assert(id, 'invalid record ID: ' .. rec)\n" +
				"_G._RefiiDevSpawns = _G._RefiiDevSpawns or {}\n" +
				"local idx = #_G._RefiiDevSpawns + 1\n" +
				"local ent = CreateEntityFromIDAtPosition(id, 'RefiiDevSpawn_' .. idx, CVector3(p:GetX() + 3.0, p:GetY() + 2.0, p:GetZ()))\n" +
				"assert(ent, 'spawn failed for ' .. rec)\n" +
				"_G._RefiiDevSpawns[idx] = ent\n" +
				"return 'Spawned ' .. rec .. ' #' .. idx";
		}

		return
			$"local h = {heroExpr}; assert(h, 'no active hero')\n" +
			"local p = h:GetPosition()\n" +
			"local rec = " + literal + "\n" +
			"assert(Refii and Refii.spawn, 'Refii.spawn unavailable')\n" +
			"_G._RefiiDevSpawns = _G._RefiiDevSpawns or {}\n" +
			"local idx = #_G._RefiiDevSpawns + 1\n" +
			"local handle = Refii.spawn(rec, p:GetX() + 3.0, p:GetY() + 2.0, p:GetZ())\n" +
			"assert(handle, 'spawn failed for ' .. rec)\n" +
			"local ent = Refii.entity and Refii.entity(handle) or nil\n" +
			"if ent then _G._RefiiDevSpawns[idx] = ent end\n" +
			"return 'Spawned ' .. rec .. ' #' .. idx";
	}

	public static string BuildGiveItemChunk(string recordName, int count, string heroExpr, bool isFable3 = false)
	{
		string trimmed = recordName.Trim();
		string literal = ModLuaLane.Literal(trimmed);
		int qty = Math.Clamp(count, 1, 999);
		if (!IsHexRecordId(trimmed))
		{
			return
				$"local h = {heroExpr}; assert(h, 'no active hero')\n" +
				"local rec = " + literal + "\n" +
				"local r = GDB.GetRecord(rec)\n" +
				"assert(r and not r:IsNull(), 'item record not found: ' .. rec)\n" +
				"for i = 1, " + qty + " do Inventory.AddItemOfType(h, rec) end\n" +
				"return 'Added " + qty + "x ' .. rec";
		}

		if (isFable3)
		{
			return
				$"local h = {heroExpr}; assert(h, 'no active hero')\n" +
				"local rec = " + literal + "\n" +
				"assert(Refii and Refii._record_id, 'Rebuild Fable 3 native hooks to give unnamed GDB items by ID (' .. rec .. ')')\n" +
				"local id = Refii._record_id(rec)\n" +
				"assert(id, 'invalid record ID: ' .. rec)\n" +
				"local r = GDB.GetRecord(id)\n" +
				"assert(r and not r:IsNull(), 'item record not found: ' .. rec)\n" +
				"for i = 1, " + qty + " do Inventory.AddItemOfType(h, id) end\n" +
				"return 'Added " + qty + "x ' .. rec";
		}

		return
			$"local h = {heroExpr}; assert(h, 'no active hero')\n" +
			"local rec = " + literal + "\n" +
			"assert(Refii and Refii.add_item and Refii.handle, 'Refii.add_item unavailable')\n" +
			"local hh = Refii.handle(h); assert(hh, 'hero handle unavailable')\n" +
			$"local left, added = {qty}, 0\n" +
			"while left > 0 do\n" +
			"\tlocal batch = left > 100 and 100 or left\n" +
			"\tlocal _, n = Refii.add_item(hh, rec, batch)\n" +
			"\tadded = added + (n or 0)\n" +
			"\tif not n or n <= 0 then break end\n" +
			"\tleft = left - batch\n" +
			"end\n" +
			"assert(added > 0, 'item record not found or could not be added: ' .. rec)\n" +
			"return 'Added ' .. added .. 'x ' .. rec";
	}

	public static string BuildLevelTeleportChunk(
		string defaultWorld,
		string world,
		string levelKey,
		string scenario,
		string? preambleLua = null)
	{
		string resolvedWorld = string.IsNullOrWhiteSpace(world) ? defaultWorld : world.Trim();
		string worldLit = ModLuaLane.Literal(resolvedWorld);
		string levelLit = ModLuaLane.Literal(levelKey.Trim());
		string scenarioLit = ModLuaLane.Literal(scenario?.Trim() ?? string.Empty);
		string preamble = string.IsNullOrEmpty(preambleLua) ? string.Empty : preambleLua.TrimEnd() + "\n";
		return
			"local world, level, scenario = " + worldLit + ", " + levelLit + ", " + scenarioLit + "\n" +
			preamble +
			"if scenario ~= '' and Layers and Layers.ActivateScenario then\n" +
			"\tLayers.ActivateScenario(world, level, scenario)\n" +
			"end\n" +
			"Debug.LoadLevel(world, level, '')\n" +
			"return 'Loading ' .. world .. '/' .. level .. (scenario ~= '' and (' [' .. scenario .. ']') or '')";
	}
}
