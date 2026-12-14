using System;
using System.Collections.Generic;
using System.Linq;
using Refii.Host;

namespace Refii.Mods;

/// <summary>
/// States the GDB records the running mods ADD to the payload, so the save take-out
/// (Fable2/src/vfs/include/core/entity_save_takeout_rule.h) keeps them out of the game's save files:
/// one mod setting per record, <c>refii.mod_record.&lt;8 lowercase hex&gt;</c> = 1, and their number as
/// <c>refii.mod_records</c>. The guest loads one composite database, so only the compositor knows
/// which records are a mod's (<see cref="Refii.Gdb.GdbPatchCompositor.AddedRecordsByMod"/>).
/// </summary>
public static class ModRecordStatement
{
	public const string CountKey = "refii.mod_records";
	public const string RecordPrefix = "refii.mod_record.";

	private static readonly object Gate = new();
	private static HashSet<uint> _wanted = new();
	private static HashSet<uint> _stated = new();
	private static bool _pushed;

	/// <summary>The setting key a record is stated under.</summary>
	public static string KeyOf(uint record) => RecordPrefix + record.ToString("x8");

	/// <summary>The records every running mod adds (a record two mods add once).</summary>
	public static IReadOnlyCollection<uint> Wanted
	{
		get
		{
			lock (Gate)
			{
				return _wanted.ToArray();
			}
		}
	}

	/// <summary>The mount's record sets: stated at the next <see cref="Pump"/> with the guest up.</summary>
	public static void Set(IReadOnlyDictionary<string, IReadOnlyCollection<uint>> recordsByMod)
	{
		var wanted = new HashSet<uint>();
		foreach (IReadOnlyCollection<uint> records in recordsByMod.Values)
		{
			wanted.UnionWith(records.Where(r => r != 0u));
		}

		lock (Gate)
		{
			_wanted = wanted;
			_pushed = false;
		}
	}

	/// <summary>
	/// States the set once per guest and again after a change; call every frame with whether the guest
	/// is up. A record no longer added is stated 0.
	/// </summary>
	public static void Pump(bool guestUp)
	{
		Pump(guestUp, HostBridge.SetModSetting);
	}

	/// <summary><see cref="Pump(bool)"/> through <paramref name="set"/> (tests).</summary>
	public static void Pump(bool guestUp, Action<string, float> set)
	{
		lock (Gate)
		{
			if (!guestUp)
			{
				_pushed = false;
				_stated = new HashSet<uint>();
				return;
			}

			if (_pushed)
			{
				return;
			}

			foreach (uint record in _stated)
			{
				if (!_wanted.Contains(record))
				{
					set(KeyOf(record), 0f);
				}
			}

			foreach (uint record in _wanted)
			{
				set(KeyOf(record), 1f);
			}

			set(CountKey, _wanted.Count);
			_stated = new HashSet<uint>(_wanted);
			_pushed = true;
		}
	}
}
