using System;
using System.Collections.Generic;
using System.Linq;
using Refii.Host;

namespace Refii.Mods;

/// <summary>
/// States the GDB records the running mods ADD to the payload, so the save take-out
/// (Fable2/src/vfs/include/core/entity_save_takeout_rule.h) keeps them out of the game's save files:
/// one mod setting per record, <c>refii.mod_record.&lt;8 lowercase hex&gt;</c>, and their number as
/// <c>refii.mod_records</c>. The guest loads one composite database, so only the compositor knows
/// which records are a mod's (<see cref="Refii.Gdb.GdbPatchCompositor.AddedRecordsByMod"/>).
/// </summary>
/// <remarks>
/// A record is stated 1 while a mounted mod adds it: taken out of the save and given back at load.
/// The payload's setting table outlives a guest. Within one guest the stated set only grows: a mod
/// switched off by a remount still has its items in the live world, so its records are stated 0.5,
/// taken out of the save but kept, not given back, at load (the composite no longer holds them).
/// A new guest starts from the mount's set, and a record no longer added is stated 0 then.
/// </remarks>
public static class ModRecordStatement
{
	public const string CountKey = "refii.mod_records";
	public const string RecordPrefix = "refii.mod_record.";

	private static readonly object Gate = new();
	private static HashSet<uint> _mounted = new();
	private static HashSet<uint> _wanted = new();
	private static HashSet<uint> _stated = new();
	private static bool _guestUp;
	private static bool _pushed;

	/// <summary>The setting key a record is stated under.</summary>
	public static string KeyOf(uint record) => RecordPrefix + record.ToString("x8");

	/// <summary>The records stated for this guest (the mount's set, plus any a remount dropped while it ran).</summary>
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

	/// <summary>The mount's record sets. With a guest up they are stated at once, before any save can run.</summary>
	public static void Set(IReadOnlyDictionary<string, IReadOnlyCollection<uint>> recordsByMod)
	{
		Set(recordsByMod, HostBridge.SetModSetting);
	}

	/// <summary><see cref="Set(IReadOnlyDictionary{string, IReadOnlyCollection{uint}})"/> through <paramref name="set"/> (tests).</summary>
	public static void Set(IReadOnlyDictionary<string, IReadOnlyCollection<uint>> recordsByMod, Action<string, float> set)
	{
		var mounted = new HashSet<uint>();
		foreach (IReadOnlyCollection<uint> records in recordsByMod.Values)
		{
			mounted.UnionWith(records.Where(r => r != 0u));
		}

		lock (Gate)
		{
			_mounted = mounted;
			if (_guestUp)
			{
				_wanted.UnionWith(mounted);
				StateLocked(set);
			}
			else
			{
				_wanted = new HashSet<uint>(mounted);
				_pushed = false;
			}
		}
	}

	/// <summary>States the set once per guest; call every frame with whether the guest is up.</summary>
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
				if (_guestUp)
				{
					_guestUp = false;
					_wanted = new HashSet<uint>(_mounted);
					_pushed = false;
				}

				return;
			}

			_guestUp = true;
			if (!_pushed)
			{
				StateLocked(set);
			}
		}
	}

	/// <summary>States <c>_wanted</c> (1 mounted, 0.5 dropped while live) and every other record stated before 0. Holds <c>Gate</c>.</summary>
	private static void StateLocked(Action<string, float> set)
	{
		foreach (uint record in _stated)
		{
			if (!_wanted.Contains(record))
			{
				set(KeyOf(record), 0f);
			}
		}

		foreach (uint record in _wanted)
		{
			set(KeyOf(record), _mounted.Contains(record) ? 1f : 0.5f);
		}

		set(CountKey, _wanted.Count);
		_stated = new HashSet<uint>(_wanted);
		_pushed = true;
	}
}
