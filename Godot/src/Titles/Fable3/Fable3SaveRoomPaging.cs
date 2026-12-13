namespace Refii.Titles.Fable3;

using System;
using System.Collections.Generic;
using Refii.Bnk;
using Refii.Core;
using Refii.Gdb;

/// <summary>
/// The Sanctuary save room (<c>GUIRoomSaveManagement</c>) pages its five save plinths with LB / RB,
/// so every save up to Fable 3's ten has a plinth. The room's own Lua already pages any group whose
/// record says <c>Paged</c> (guildroomssingle.lua: <c>GetNumberOfPagesForGroupAndList</c>,
/// <c>Result_NextPage</c> / <c>Result_PrevPage</c>); the shipped data never turned it on for this
/// room. This builds, at mount, from the player's own <c>globals.gdb</c> (and any <c>.tu</c> already
/// mounted), a <c>globals/globals.gdb.tu</c> layer that re-declares three shipped records and points
/// only at shipped records:
/// <list type="bullet">
/// <item>the save list group (<c>SaveNewList</c>) gains <c>Paged = 1</c>;</item>
/// <item>the room's <c>CommonStateActions</c> gain the Multiplayer room's LB / RB page actions
/// (<see cref="PageLeftAction"/>, <see cref="PageRightAction"/>: page, refresh, highlight, no FX);</item>
/// <item>the room's <c>RoomEntryResults</c> gain the plain "sets" bumper bar (<see cref="BumperBarResult"/>)
/// and the active page group (<see cref="ActivePageGroupResult"/>), without which the page actions
/// do nothing (<c>Result_NextPage</c> needs <c>ActivePageGroupRecord</c>).</item>
/// </list>
///
/// THE GUEST'S CONTRACT (IDA, TU3 / disc):
/// <list type="bullet">
/// <item>Every database loads <c>&lt;db&gt;.tu</c> beside it into the same id map (TU3
/// <c>sub_82D334E0</c> / disc <c>sub_82D00A50</c>), and the map insert overwrites a repeated id
/// (TU3 <c>sub_82D33270</c> / disc <c>sub_82D007E0</c>: probe until the key matches, then
/// <c>stdx r4</c> over the pair). So a record here REPLACES the base record whole: each one is
/// re-declared as the full leaf (its own fields, in their shipped order, new fields appended), never
/// as a sparse edit. TU3's parser refuses a <c>.tu</c> whose first header word is below the base's
/// (<c>sub_82D342A8</c>: <c>if (v28 &lt; a3) return -1</c>); the writer's magic is the base's.</item>
/// <item>A record's sub-record k (Lua, 1-based) is the k-th field of its parent chain, root-most
/// first, a redefined field at its first position, <c>parent</c> (descriptor 0) skipped
/// (<c>Lua_RecordPtrMetatable_GetSubRecordAtIndex</c> TU3 0x82540940 / disc 0x82511448 →
/// <c>sub_821CAE70</c> → <c>sub_821CAC38</c>). The page group's <c>GroupIndex</c> is that k for the
/// save list in the room's <c>RoomItemGroups</c> (<see cref="SubRecordIndex"/>); appending keeps
/// every existing k.</item>
/// </list>
///
/// Nothing is built when the room already pages (a mod, or data that does it, wins) or when any
/// record is missing or not the shape named here.
/// </summary>
public static class Fable3SaveRoomPaging
{
	public const string GlobalsPath = "globals/globals.gdb";
	public const string LayerPath = GlobalsPath + ".tu";

	public const string RoomName = "GUIRoomSaveManagement";
	public const string GroupName = "SaveNewList";

	/// <summary>The Multiplayer room's LB action (ButtonInputType 5 → RR_PageLeft under IsBumperBarEnabled).</summary>
	public const uint PageLeftAction = 0xEB711F41u;

	/// <summary>The Multiplayer room's RB action (ButtonInputType 6 → RR_PageRight under IsBumperBarEnabled).</summary>
	public const uint PageRightAction = 0x1673C732u;

	/// <summary>The plain "sets" bumper bar: ResultType GUI_RESULT_SET_BUMPER_BAR (95), Enabled, CanChangeSelection.</summary>
	public const uint BumperBarResult = 0x87D3041Au;

	/// <summary>GUI_RESULT_SET_ACTIVE_PAGE_GROUP (68) with GroupIndex 2.</summary>
	public const uint ActivePageGroupResult = 0x06C04FD2u;

	private const uint SetBumperBar = 95u;
	private const uint SetActivePageGroup = 68u;
	private const uint LeftBumper = 5u;
	private const uint RightBumper = 6u;

	private static readonly (string Name, uint Record)[] Actions =
	{
		("LeftBumperPageLeft", PageLeftAction),
		("RightBumperPageRight", PageRightAction),
	};

	private static readonly (string Name, uint Record)[] EntryResults =
	{
		("RR_SetBumperBar", BumperBarResult),
		("RR_SetActivePageGroup", ActivePageGroupResult),
	};

	/// <summary>Adds the layer to <paramref name="mounted"/> over any <c>.tu</c> already there.</summary>
	public static void Attach(BnkFileSystem mounted)
	{
		if (!mounted.TryGetFile(GlobalsPath, out var globals))
			throw new InvalidOperationException("The installed game has no " + GlobalsPath + ".");
		byte[]? update = mounted.TryGetFile(LayerPath, out var tu) ? tu.ReadAllBytes() : null;
		byte[]? layer = Build(globals.ReadAllBytes(), update, out string outcome);
		if (layer is null)
		{
			Godot.GD.Print("[save-room] not paged: " + outcome);
			return;
		}

		mounted.AddVirtualFile(LayerPath, LayerPath, layer.Length, () => layer, "Refii");
		Godot.GD.Print("[save-room] " + outcome);
	}

	/// <summary>
	/// The <c>globals.gdb.tu</c> to mount: <paramref name="update"/> (the <c>.tu</c> already mounted,
	/// or none) with the three records re-declared over it; null, with the reason in
	/// <paramref name="outcome"/>, when nothing is to change.
	/// </summary>
	public static byte[]? Build(byte[] globals, byte[]? update, out string outcome)
	{
		byte[]? effectiveUpdate = update is not null && GdbMagic.ShouldApplyOverlay(globals, update)
			? update
			: null;
		var multi = GdbMulti.Build(new[] { globals, effectiveUpdate });
		if (!multi.TryLookup(Engine_GameHash.Fnv1(RoomName), out GdbCursor room))
			return Refuse("the game has no " + RoomName, out outcome);

		if (!TryReference(multi, room, "RoomItemGroups", out GdbCursor groups) ||
			!TryReference(multi, room, "CommonStateActions", out GdbCursor actions) ||
			!TryReference(multi, room, "RoomEntryResults", out GdbCursor results))
			return Refuse(RoomName + " lacks its item groups, actions or entry results", out outcome);

		uint groupField = Engine_GameHash.Fnv1(GroupName);
		int groupIndex = SubRecordIndex(multi, groups, groupField);
		if (groupIndex <= 0 || !TryReference(multi, groups, GroupName, out GdbCursor group))
			return Refuse(RoomName + " has no " + GroupName + " group", out outcome);

		if (Inherited(multi, group, "Paged") is { } paged && paged != 0)
			return Refuse("the save list already pages", out outcome);

		if (!HasShape(multi, PageLeftAction, "ButtonInputType", LeftBumper) ||
			!HasShape(multi, PageRightAction, "ButtonInputType", RightBumper) ||
			!HasShape(multi, BumperBarResult, "ResultType", SetBumperBar) ||
			Inherited(multi, Lookup(multi, BumperBarResult), "Enabled") != 1u ||
			Inherited(multi, Lookup(multi, BumperBarResult), "CanChangeSelection") != 1u ||
			!HasShape(multi, ActivePageGroupResult, "ResultType", SetActivePageGroup) ||
			Inherited(multi, Lookup(multi, ActivePageGroupResult), "GroupIndex") != (uint)groupIndex)
			return Refuse("the shipped page records are not the ones this layer reuses", out outcome);

		var patch = new GdbPatchDatabase();
		GdbPatchEntry pagedGroup = Redeclare(patch, group);
		uint pagedHash = Engine_GameHash.Fnv1("Paged");
		if (pagedGroup.Properties.Find(p => p.NameHash == pagedHash) is { } own)
			own.Value = 1u;
		else
			Append(patch, pagedGroup, "Paged", GdbFieldType.Bool, 1u);
		if (!AppendAll(patch, Redeclare(patch, actions), Actions) ||
			!AppendAll(patch, Redeclare(patch, results), EntryResults))
			return Refuse("a record already declares a field this layer adds", out outcome);

		uint outputMagic = GdbMagic.SelectOutputMagic(
			GdbMagic.ReadVersionWordOrDefault(globals),
			effectiveUpdate is not null ? GdbMagic.ReadVersionWordOrDefault(effectiveUpdate) : 0u);
		byte[] patchBytes = GdbWriter.Serialize(patch, outputMagic);
		byte[] layer = effectiveUpdate is null
			? patchBytes
			: GdbPatchBuilder.ApplyOverlayToBaseGdb(effectiveUpdate, patchBytes);
		outcome = $"paged: group #{group.View.RecordHash(group.Record):x8} (GroupIndex {groupIndex}), " +
			$"actions #{actions.View.RecordHash(actions.Record):x8}, entry results #{results.View.RecordHash(results.Record):x8}" +
			(effectiveUpdate is null ? string.Empty : ", over the mounted " + LayerPath);
		return layer;
	}

	/// <summary>
	/// The guest's 1-based sub-record index of <paramref name="field"/> on <paramref name="record"/>
	/// (<c>sub_821CAE70</c>): the parent chain root-most first, each record's declared fields with
	/// <c>parent</c> skipped, a field already met nearer the root not counted again. 0 when absent.
	/// </summary>
	public static int SubRecordIndex(GdbMulti multi, GdbCursor record, uint field)
	{
		var chain = new List<GdbCursor>();
		var seen = new HashSet<uint>();
		for (GdbCursor at = record; at.Valid && chain.Count < 64;)
		{
			chain.Add(at);
			if (!at.View.TryFindLocalRaw(at.Record, GdbView.HashParent, (int)GdbFieldType.Reference, out uint parent, out _) ||
				!seen.Add(parent) || !multi.TryLookup(parent, out at))
				break;
		}

		var met = new HashSet<uint>();
		int index = 0;
		for (int c = chain.Count - 1; c >= 0; c--)
		{
			var mine = new HashSet<uint>();
			foreach ((uint hash, _, _) in chain[c].View.DeclaredFields(chain[c].Record))
			{
				if (hash == GdbView.HashParent || met.Contains(hash))
					continue;
				mine.Add(hash);
				index++;
				if (hash == field)
					return index;
			}

			met.UnionWith(mine);
		}

		return 0;
	}

	private static byte[]? Refuse(string reason, out string outcome)
	{
		outcome = reason;
		return null;
	}

	private static GdbCursor Lookup(GdbMulti multi, uint record) =>
		multi.TryLookup(record, out GdbCursor cursor) ? cursor : default;

	private static bool TryReference(GdbMulti multi, GdbCursor from, string field, out GdbCursor target)
	{
		target = default;
		return Inherited(multi, from, field, GdbFieldType.Reference) is { } id && multi.TryLookup(id, out target);
	}

	/// <summary>The value the record states for <paramref name="field"/>, its own or its nearest ancestor's.</summary>
	private static uint? Inherited(GdbMulti multi, GdbCursor from, string field, GdbFieldType? type = null)
	{
		if (!from.Valid)
			return null;
		uint hash = Engine_GameHash.Fnv1(field);
		var seen = new HashSet<uint>();
		for (GdbCursor at = from; at.Valid && seen.Count < 64;)
		{
			if (at.View.TryFindLocalRaw(at.Record, hash, -1, out uint raw, out GdbFieldType found))
				return type is null || found == type ? raw : null;
			if (!at.View.TryFindLocalRaw(at.Record, GdbView.HashParent, (int)GdbFieldType.Reference, out uint parent, out _) ||
				!seen.Add(parent) || !multi.TryLookup(parent, out at))
				break;
		}

		return null;
	}

	private static bool HasShape(GdbMulti multi, uint record, string field, uint value) =>
		multi.TryLookup(record, out GdbCursor cursor) && Inherited(multi, cursor, field) == value;

	/// <summary>The record as the guest holds it, re-declared whole: its own fields in their order.</summary>
	private static GdbPatchEntry Redeclare(GdbPatchDatabase patch, GdbCursor record)
	{
		var entry = new GdbPatchEntry(record.View.RecordHash(record.Record), record.View.RecordSchemaFlags(record.Record));
		foreach ((uint hash, GdbFieldType type, uint raw) in record.View.DeclaredFields(record.Record))
			entry.Properties.Add(new GdbPatchProperty(hash, type, raw));
		patch.Entries.Add(entry);
		return entry;
	}

	private static bool Append(GdbPatchDatabase patch, GdbPatchEntry entry, string name, GdbFieldType type, uint value)
	{
		uint hash = Engine_GameHash.Fnv1(name);
		if (entry.Properties.Exists(p => p.NameHash == hash))
			return false;
		entry.Properties.Add(new GdbPatchProperty(hash, type, value));
		patch.Names[hash] = name;
		return true;
	}

	private static bool AppendAll(GdbPatchDatabase patch, GdbPatchEntry entry, (string Name, uint Record)[] fields)
	{
		foreach ((string name, uint record) in fields)
		{
			if (!Append(patch, entry, name, GdbFieldType.Reference, record))
				return false;
		}

		return true;
	}
}
