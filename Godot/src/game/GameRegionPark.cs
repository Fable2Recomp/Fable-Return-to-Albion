using System;
using System.Collections.Generic;
using Godot;
using Refii.Core;
using Refii.Level;
using Refii.Lighting;
using Refii.Models;

namespace Refii.Game;

/// <summary>
/// Dual-world region parking for Fable 3: keeps both the active gameplay world and Sanctuary
/// (<c>pvp_gui/gui</c>) detached in memory on Sanctuary toggles so Escape transitions swap in
/// milliseconds instead of tearing down and rebuilding the region from disk.
/// </summary>
public sealed class GameRegionPark
{
	public enum ParkSlot
	{
		Gameplay,
		Sanctuary,
	}

	public sealed class GameParkedRegion
	{
		public required uint Key { get; init; }
		public required string Scenario { get; init; }
		public required string Standing { get; init; }
		public required string LevelName { get; init; }
		public Node3D? Region { get; init; }
		public required bool MeshCopiesForgotten { get; init; }
		public required bool SawNotReadyWhileLoaded { get; init; }
		public LightProbeField? Probes { get; init; }
		public ImageTexture? ObjectAtlas { get; init; }
		public (StaticShadowMapContainer? Container, string ScenarioKey) ShadowMaps { get; init; }
		public (StaticAoContainer? Container, string ScenarioKey) AmbientOcclusion { get; init; }
		public Engine_GpuIndirectFoliage.ParkedBatches? IndirectFoliage { get; init; }
		public Engine_StaticHiZCuller.ParkedEntries? HiZEntries { get; init; }
		public object? RuntimeLights { get; init; }
		public object? LampHosts { get; init; }
		public Engine_BuildingVolumes.Entry[]? BuildingVolumes { get; init; }
		public object? ClassicRoofs { get; init; }
		public List<Engine_ClassicMist.Volume>? MistVolumes { get; init; }
	}

	private GameParkedRegion? _gameplay;
	private GameParkedRegion? _sanctuary;

	/// <summary>True when <paramref name="levelOrStanding"/> names Fable 3's Sanctuary level (<c>pvp_gui/gui</c>).</summary>
	public static bool IsSanctuaryLevel(string? levelOrStanding)
	{
		if (string.IsNullOrEmpty(levelOrStanding))
		{
			return false;
		}

		string normalized = levelOrStanding.Replace('\\', '/');
		return normalized.EndsWith("pvp_gui/gui", StringComparison.OrdinalIgnoreCase) ||
			normalized.Contains("/pvp_gui/gui", StringComparison.OrdinalIgnoreCase);
	}

	/// <summary>Returns <see cref="ParkSlot.Sanctuary"/> for <c>pvp_gui/gui</c> and <see cref="ParkSlot.Gameplay"/> otherwise.</summary>
	public static ParkSlot SlotFor(string? standing) =>
		IsSanctuaryLevel(standing) ? ParkSlot.Sanctuary : ParkSlot.Gameplay;

	/// <summary>
	/// Returns true when switching from <paramref name="standing"/> to <paramref name="destination"/>
	/// is a resident Fable 3 gameplay-world ↔ Sanctuary swap eligible for zero-rebuild region parking.
	/// </summary>
	public static bool ShouldParkForSanctuarySwap(
		bool isFable3,
		MemoryTier effectiveTier,
		bool unloaded,
		bool holdingForProps,
		string? standing,
		string? destination)
	{
		if (!isFable3 || effectiveTier == MemoryTier.Low || unloaded || holdingForProps)
		{
			return false;
		}

		if (string.IsNullOrEmpty(standing) || string.IsNullOrEmpty(destination))
		{
			return false;
		}

		return IsSanctuaryLevel(standing) ^ IsSanctuaryLevel(destination);
	}

	public int ParkedCount => (_gameplay is not null ? 1 : 0) + (_sanctuary is not null ? 1 : 0);

	/// <summary>Retrieves and removes the parked region matching <paramref name="key"/> and <paramref name="scenario"/>.</summary>
	public bool TryTake(uint key, string scenario, out GameParkedRegion? parked)
	{
		if (Matches(_gameplay, key, scenario))
		{
			parked = _gameplay;
			_gameplay = null;
			return true;
		}

		if (Matches(_sanctuary, key, scenario))
		{
			parked = _sanctuary;
			_sanctuary = null;
			return true;
		}

		parked = null;
		return false;
	}

	/// <summary>Stores <paramref name="parked"/> in its role slot, returning any displaced prior resident via <paramref name="evicted"/>.</summary>
	public void Store(GameParkedRegion parked, out GameParkedRegion? evicted)
	{
		ParkSlot slot = SlotFor(parked.Standing);
		if (slot == ParkSlot.Sanctuary)
		{
			evicted = ReferenceEquals(_sanctuary, parked) ? null : _sanctuary;
			_sanctuary = parked;
		}
		else
		{
			evicted = ReferenceEquals(_gameplay, parked) ? null : _gameplay;
			_gameplay = parked;
		}
	}

	/// <summary>Disposes and clears the specified parked slot, if occupied.</summary>
	public void DiscardSlot(ParkSlot slot, Action<GameParkedRegion> dispose)
	{
		if (slot == ParkSlot.Sanctuary)
		{
			if (_sanctuary is { } s)
			{
				_sanctuary = null;
				dispose(s);
			}
		}
		else
		{
			if (_gameplay is { } g)
			{
				_gameplay = null;
				dispose(g);
			}
		}
	}

	/// <summary>Disposes and clears all parked regions.</summary>
	public void DiscardAll(Action<GameParkedRegion> dispose)
	{
		DiscardSlot(ParkSlot.Gameplay, dispose);
		DiscardSlot(ParkSlot.Sanctuary, dispose);
	}

	private static bool Matches(GameParkedRegion? candidate, uint key, string scenario) =>
		candidate is not null &&
		candidate.Key == key &&
		string.Equals(candidate.Scenario, scenario, StringComparison.OrdinalIgnoreCase);
}
