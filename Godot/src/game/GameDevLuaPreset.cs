using System;
using System.Collections.Generic;

namespace Refii.Game;

/// <summary>
/// One quick-action preset shown in the F6 Lua tab. When <see cref="OffLuaChunk"/> is non-null,
/// the UI presents a toggle button; otherwise a one-shot action button.
/// </summary>
public sealed record GameDevLuaPreset(
	string Id,
	string Category,
	string Label,
	string Description,
	string LuaChunk,
	string? OffLuaChunk = null,
	bool DefaultOn = false,
	string Tab = "General");

/// <summary>One selectable entity or item definition in the F6 Lua tab spawners.</summary>
public sealed record GameDevLuaSpawnOption(string RecordName, string Label);

/// <summary>One selectable level destination in the F6 Lua tab's Level Teleport section.</summary>
public sealed record GameDevLuaLevelOption(
	string LevelKey,
	string Label,
	string World = "Albion",
	string Group = "Albion",
	IReadOnlyList<string>? Scenarios = null);

/// <summary>
/// Title-supplied presets and spawner helpers for the F6 Lua tab so shared code stays free of
/// title-specific globals and record names.
/// </summary>
public sealed record GameDevLuaTitleKit(
	IReadOnlyList<GameDevLuaPreset> Presets,
	IReadOnlyList<GameDevLuaSpawnOption> Spawns,
	Func<string, string>? BuildSpawnChunk,
	string? ClearSpawnsChunk,
	IReadOnlyList<GameDevLuaSpawnOption>? Items = null,
	Func<string, int, string>? BuildGiveItemChunk = null,
	IReadOnlyList<GameDevLuaLevelOption>? Levels = null,
	Func<string, string, string, string>? BuildTeleportLevelChunk = null,
	string? ReloadLevelChunk = null,
	string DefaultWorld = "Albion")
{
	public static readonly GameDevLuaTitleKit Empty = new(
		Array.Empty<GameDevLuaPreset>(),
		Array.Empty<GameDevLuaSpawnOption>(),
		null,
		null);
}
