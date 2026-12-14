namespace Refii.Tests.Titles;

using System.Collections.Generic;
using System.Linq;
using GdUnit4;
using static GdUnit4.Assertions;
using Refii.Core;
using Refii.Gdb;
using Refii.Titles.Fable3;

/// <summary>
/// The save room's paging layer on a synthetic globals database shaped like the shipped one: three
/// records re-declared whole (parent first, shipped order, new fields appended), the page group's
/// index by the guest's sub-record order, refusals, and layering over a mounted <c>.tu</c>.
/// </summary>
[TestSuite]
public class Fable3SaveRoomPagingTests
{
	private const uint Room = 0x11A10449u;
	private const uint Groups = 0xFB1C6515u;
	private const uint GroupsBase = 0x0000A001u;
	private const uint Butler = 0x112911C8u;
	private const uint SaveList = 0x3B125356u;
	private const uint SaveListBase = 0x6A6387C3u;
	private const uint Actions = 0x04163AEBu;
	private const uint ActionsBase = 0x0000A002u;
	private const uint Results = 0x6D073721u;
	private const uint ResultsBase = 0xAA5A4E62u;
	private const uint BarBase = 0xFE384B88u;
	private const uint PageGroupBase = 0x7AD66F21u;

	private static uint H(string name) => Engine_GameHash.Fnv1(name);

	private static GdbPatchEntry Entry(GdbPatchDatabase db, uint id, params (string Name, GdbFieldType Type, uint Value)[] fields)
	{
		var entry = new GdbPatchEntry(id);
		foreach ((string name, GdbFieldType type, uint value) in fields)
		{
			entry.Properties.Add(new GdbPatchProperty(name == "parent" ? GdbView.HashParent : H(name), type, value));
			db.Names[H(name)] = name;
		}

		db.Entries.Add(entry);
		return entry;
	}

	private const GdbFieldType Ref = GdbFieldType.Reference;

	private static GdbPatchDatabase Shipped(uint groupIndex = 2u, bool paged = false)
	{
		var db = new GdbPatchDatabase();
		Entry(db, Room, ("RoomItemGroups", Ref, Groups), ("CommonStateActions", Ref, Actions), ("RoomEntryResults", Ref, Results));
		db.Aliases.Add((H(Fable3SaveRoomPaging.RoomName), Room));
		Entry(db, GroupsBase, ("Butler", Ref, 0x0000B001u));
		Entry(db, Groups, ("parent", Ref, GroupsBase), ("Butler", Ref, Butler), ("SaveNewList", Ref, SaveList));
		Entry(db, Butler, ("DisplayItemType", GdbFieldType.Enum, 1u));
		Entry(db, SaveListBase, ("Paged", GdbFieldType.Bool, paged ? 1u : 0u), ("DisplayItemType", GdbFieldType.Enum, 0u));
		Entry(db, SaveList, ("parent", Ref, SaveListBase), ("RoomItems", Ref, 0x9428F334u), ("DisplayItemType", GdbFieldType.Enum, 55u));
		Entry(db, ActionsBase, ("Common", Ref, 0x0000B002u));
		Entry(db, Actions, ("parent", Ref, ActionsBase), ("EnterExitTrigger", Ref, 0x0000B003u), ("ApproachNewButler", Ref, 0x0000B004u));
		Entry(db, Results, ("parent", Ref, ResultsBase), ("RR_ShowSpotHighLightAsNeeded", Ref, 0x5BF67464u));
		Entry(db, ResultsBase, ("Placeholder", GdbFieldType.Bool, 0u));
		Entry(db, Fable3SaveRoomPaging.PageLeftAction, ("ButtonInputType", GdbFieldType.Enum, 5u));
		Entry(db, Fable3SaveRoomPaging.PageRightAction, ("ButtonInputType", GdbFieldType.Enum, 6u));
		Entry(db, BarBase, ("ResultType", GdbFieldType.Enum, 95u), ("CanChangeSelection", GdbFieldType.Bool, 1u), ("SingleItemMode", GdbFieldType.Bool, 0u));
		Entry(db, Fable3SaveRoomPaging.BumperBarResult, ("parent", Ref, BarBase), ("Enabled", GdbFieldType.Bool, 1u));
		Entry(db, PageGroupBase, ("ResultType", GdbFieldType.Enum, 68u));
		Entry(db, Fable3SaveRoomPaging.ActivePageGroupResult, ("parent", Ref, PageGroupBase), ("GroupIndex", GdbFieldType.Int, groupIndex));
		return db;
	}

	private static List<uint> Declared(GdbPatchEntry entry) => entry.Properties.Select(p => p.NameHash).ToList();

	[TestCase]
	public void ReDeclaresExactlyTheThreeRecordsWhole()
	{
		byte[] layer = Fable3SaveRoomPaging.Build(GdbWriter.Serialize(Shipped()), null, out string outcome)!;
		AssertThat(layer).IsNotNull();
		AssertThat(outcome).Contains("GroupIndex 2");

		GdbPatchDatabase read = GdbPatchBuilder.LoadOrCreatePatchDatabase(layer);
		AssertThat(read.Entries.Select(e => e.Id).OrderBy(id => id).ToList())
			.IsEqual(new List<uint> { Actions, SaveList, Results });

		GdbPatchEntry list = read.Entries.Single(e => e.Id == SaveList);
		AssertThat(Declared(list)).IsEqual(new List<uint> { GdbView.HashParent, H("RoomItems"), H("DisplayItemType"), H("Paged") });
		AssertThat(list.Properties[3].Type).IsEqual(GdbFieldType.Bool);
		AssertThat(list.Properties[3].Value).IsEqual(1u);

		GdbPatchEntry actions = read.Entries.Single(e => e.Id == Actions);
		AssertThat(Declared(actions)).IsEqual(new List<uint>
			{ GdbView.HashParent, H("EnterExitTrigger"), H("ApproachNewButler"), H("LeftBumperPageLeft"), H("RightBumperPageRight") });
		AssertThat(actions.Properties[3].Value).IsEqual(Fable3SaveRoomPaging.PageLeftAction);
		AssertThat(actions.Properties[4].Value).IsEqual(Fable3SaveRoomPaging.PageRightAction);

		GdbPatchEntry results = read.Entries.Single(e => e.Id == Results);
		AssertThat(Declared(results)).IsEqual(new List<uint>
			{ GdbView.HashParent, H("RR_ShowSpotHighLightAsNeeded"), H("RR_SetBumperBar"), H("RR_SetActivePageGroup") });
		AssertThat(results.Properties[2].Value).IsEqual(Fable3SaveRoomPaging.BumperBarResult);
		AssertThat(results.Properties[3].Value).IsEqual(Fable3SaveRoomPaging.ActivePageGroupResult);
	}

	[TestCase]
	public void TheLayerKeepsTheBaseMagicAndPagesOverTheBase()
	{
		byte[] globals = GdbWriter.Serialize(Shipped());
		byte[] layer = Fable3SaveRoomPaging.Build(globals, null, out _)!;
		// TU3 sub_82D342A8 refuses a .tu whose first header word is below the base's.
		AssertThat(layer.Take(4).ToArray()).IsEqual(globals.Take(4).ToArray());

		var multi = GdbMulti.Build(new[] { globals, layer });
		AssertThat(multi.TryLookup(SaveList, out GdbCursor list)).IsTrue();
		AssertThat(list.View.TryFindLocalRaw(list.Record, H("Paged"), -1, out uint paged, out _)).IsTrue();
		AssertThat(paged).IsEqual(1u);
	}

	[TestCase]
	public void GroupIndexIsTheGuestsSubRecordOrderNotTheSortedOrder()
	{
		// Modelled on the Gifting room's groups (#a55b7a47): declared parent, Butler, StatueList,
		// Furniture, PlinthList, Gold; the guest's k follows the declaration, whatever the hashes sort to.
		var db = new GdbPatchDatabase();
		Entry(db, 0x0000C000u, ("Root", GdbFieldType.Bool, 0u));
		Entry(db, 0x0000C001u, ("parent", Ref, 0x0000C000u), ("Butler", Ref, 1u), ("StatueList", Ref, 2u),
			("Furniture", Ref, 3u), ("PlinthList", Ref, 4u), ("Gold", Ref, 5u));
		var multi = GdbMulti.Build(new[] { GdbWriter.Serialize(db) });
		AssertThat(multi.TryLookup(0x0000C001u, out GdbCursor groups)).IsTrue();

		string[] declared = { "Root", "Butler", "StatueList", "Furniture", "PlinthList", "Gold" };
		AssertThat(declared.Skip(1).Select(H).SequenceEqual(declared.Skip(1).Select(H).OrderBy(h => h))).IsFalse();
		for (int k = 0; k < declared.Length; k++)
			AssertThat(Fable3SaveRoomPaging.SubRecordIndex(multi, groups, H(declared[k]))).IsEqual(k + 1);
		AssertThat(Fable3SaveRoomPaging.SubRecordIndex(multi, groups, H("Missing"))).IsEqual(0);
	}

	[TestCase]
	public void ARedefinedFieldCountsOnceAtItsRootPosition()
	{
		var multi = GdbMulti.Build(new[] { GdbWriter.Serialize(Shipped()) });
		AssertThat(multi.TryLookup(Groups, out GdbCursor groups)).IsTrue();
		AssertThat(Fable3SaveRoomPaging.SubRecordIndex(multi, groups, H("Butler"))).IsEqual(1);
		AssertThat(Fable3SaveRoomPaging.SubRecordIndex(multi, groups, H("SaveNewList"))).IsEqual(2);
	}

	[TestCase]
	public void RefusesWhenARecordIsMissingOrNotTheShapeReused()
	{
		var noRoom = Shipped();
		noRoom.Aliases.Clear();
		AssertThat(Fable3SaveRoomPaging.Build(GdbWriter.Serialize(noRoom), null, out string why)).IsNull();
		AssertThat(why).Contains(Fable3SaveRoomPaging.RoomName);

		AssertThat(Fable3SaveRoomPaging.Build(GdbWriter.Serialize(Shipped(groupIndex: 3u)), null, out why)).IsNull();
		AssertThat(why).Contains("not the ones");

		var noBar = Shipped();
		noBar.Entries.RemoveAll(e => e.Id == Fable3SaveRoomPaging.BumperBarResult);
		AssertThat(Fable3SaveRoomPaging.Build(GdbWriter.Serialize(noBar), null, out why)).IsNull();
		AssertThat(why).Contains("not the ones");
	}

	[TestCase]
	public void ARoomThatAlreadyPagesIsLeftAlone()
	{
		AssertThat(Fable3SaveRoomPaging.Build(GdbWriter.Serialize(Shipped(paged: true)), null, out string why)).IsNull();
		AssertThat(why).Contains("already pages");
	}

	[TestCase]
	public void LayersOverAMountedTu()
	{
		// A mod's layer: an unrelated record, and the room's actions re-declared with one more field.
		var mod = new GdbPatchDatabase();
		Entry(mod, 0x0000D001u, ("ModValue", GdbFieldType.Int, 7u));
		Entry(mod, Actions, ("parent", Ref, ActionsBase), ("EnterExitTrigger", Ref, 0x0000B003u),
			("ApproachNewButler", Ref, 0x0000B004u), ("ModAction", Ref, 0x0000D002u));
		byte[] update = GdbWriter.Serialize(mod);

		byte[] layer = Fable3SaveRoomPaging.Build(GdbWriter.Serialize(Shipped()), update, out string outcome)!;
		AssertThat(layer).IsNotNull();
		AssertThat(outcome).Contains("over the mounted");

		GdbPatchDatabase read = GdbPatchBuilder.LoadOrCreatePatchDatabase(layer);
		AssertThat(read.Entries.Select(e => e.Id).OrderBy(id => id).ToList())
			.IsEqual(new List<uint> { 0x0000D001u, Actions, SaveList, Results });
		AssertThat(Declared(read.Entries.Single(e => e.Id == Actions))).IsEqual(new List<uint>
		{
			GdbView.HashParent, H("EnterExitTrigger"), H("ApproachNewButler"), H("ModAction"),
			H("LeftBumperPageLeft"), H("RightBumperPageRight"),
		});
	}

	[TestCase]
	public void TheWriterDeclaresParentFirstAndKeepsTheRestInOrder()
	{
		var db = new GdbPatchDatabase();
		Entry(db, 0x0000E001u, ("Zeta", GdbFieldType.Int, 1u), ("parent", Ref, 0x0000E000u), ("Alpha", GdbFieldType.Int, 2u), ("Mid", GdbFieldType.Int, 3u));
		Entry(db, 0x0000E000u, ("Root", GdbFieldType.Int, 0u));
		GdbPatchEntry read = GdbPatchBuilder.LoadOrCreatePatchDatabase(GdbWriter.Serialize(db)).Entries.Single(e => e.Id == 0x0000E001u);
		AssertThat(Declared(read)).IsEqual(new List<uint> { GdbView.HashParent, H("Zeta"), H("Alpha"), H("Mid") });
	}

	[TestCase]
	public void IgnoresStaleTuBelowDlcGlobalsAndEmitsMatchingMagic()
	{
		const uint gdeMagic = 0x474445FFu; // GDE\xff (Traitor's Keep)
		const uint gdcMagic = 0x474443FFu; // GDC\xff (Title Update 3)

		byte[] globalsGde = GdbWriter.Serialize(Shipped(), gdeMagic);
		var staleMod = new GdbPatchDatabase();
		Entry(staleMod, 0x0000D001u, ("ModValue", GdbFieldType.Int, 7u));
		byte[] staleUpdate = GdbWriter.Serialize(staleMod, gdcMagic);

		byte[] layer = Fable3SaveRoomPaging.Build(globalsGde, staleUpdate, out string outcome)!;
		AssertThat(layer).IsNotNull();
		AssertThat(GdbMagic.ReadVersionWord(layer)).IsEqual(gdeMagic);
		AssertThat(outcome).NotContains("over the mounted");

		GdbPatchDatabase read = GdbPatchBuilder.LoadOrCreatePatchDatabase(layer);
		AssertThat(read.Entries.Any(e => e.Id == 0x0000D001u)).IsFalse();
		AssertThat(read.Entries.Select(e => e.Id).OrderBy(id => id).ToList())
			.IsEqual(new List<uint> { Actions, SaveList, Results });
	}

	[TestCase]
	public void PreservesVersionedUpdateOverDlcGlobals()
	{
		const uint gdeMagic = 0x474445FFu; // GDE\xff

		byte[] globalsGde = GdbWriter.Serialize(Shipped(), gdeMagic);
		var validMod = new GdbPatchDatabase();
		Entry(validMod, 0x0000D001u, ("ModValue", GdbFieldType.Int, 9u));
		byte[] validUpdate = GdbWriter.Serialize(validMod, gdeMagic);

		byte[] layer = Fable3SaveRoomPaging.Build(globalsGde, validUpdate, out string outcome)!;
		AssertThat(layer).IsNotNull();
		AssertThat(GdbMagic.ReadVersionWord(layer)).IsEqual(gdeMagic);
		AssertThat(outcome).Contains("over the mounted");

		GdbPatchDatabase read = GdbPatchBuilder.LoadOrCreatePatchDatabase(layer);
		AssertThat(read.Entries.Select(e => e.Id).OrderBy(id => id).ToList())
			.IsEqual(new List<uint> { 0x0000D001u, Actions, SaveList, Results });
	}
}
