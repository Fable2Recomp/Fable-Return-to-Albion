namespace Refii.Tests.Modding;

using System.Collections.Generic;
using GdUnit4;
using static GdUnit4.Assertions;
using Refii.Gdb;

/// <summary>
/// A <c>.save.tu</c> upsert of a mod's own record is refused (SaveMapCompositor.RefuseModRecordUpserts): the
/// level's layer map would place an entity the player's save writes with a record a game without the mod lacks.
/// Game records, removals and load states are untouched; one line per mod and file is reported.
/// </summary>
[TestSuite]
public class SaveMapModRecordRefusalTests
{
	private const uint GameRecord = 0x1234ABCDu;
	private const uint ModRecord = 0x00AB12CDu;

	[TestCase]
	public void AnUpsertOfAModRecordIsRefusedAndReported()
	{
		var patch = new SaveMapPatch();
		patch.UpsertEntity("DefaultLayer", GameRecord, "MarketChair_01", "id_5A4CBED4");
		patch.UpsertEntity("DefaultLayer", ModRecord, "ModChest_01", "id_5A4CBED4");
		patch.RemovedEntities.Add(0x77u);
		var refused = new List<string>();

		SaveMapCompositor.RefuseModRecordUpserts(patch, new HashSet<uint> { ModRecord }, "chests", "levels/bowerstone.save", refused);

		AssertThat(patch.Layers[0].UpsertedEntities.Count).IsEqual(1);
		AssertThat(patch.Layers[0].UpsertedEntities[0].RecordHash).IsEqual(GameRecord);
		AssertThat(patch.RemovedEntities.Contains(0x77u)).IsTrue();
		AssertThat(refused.Count).IsEqual(1);
		AssertThat(refused[0]).Contains("'chests'").Contains("0x00AB12CD");
	}

	[TestCase]
	public void NoModRecordsChangesNothing()
	{
		var patch = new SaveMapPatch();
		patch.UpsertEntity("DefaultLayer", GameRecord, "MarketChair_01", "id_5A4CBED4");
		var refused = new List<string>();

		SaveMapCompositor.RefuseModRecordUpserts(patch, new HashSet<uint>(), "chests", "levels/bowerstone.save", refused);
		SaveMapCompositor.RefuseModRecordUpserts(patch, new HashSet<uint> { ModRecord }, "chests", "levels/bowerstone.save", refused);

		AssertThat(patch.Layers[0].UpsertedEntities.Count).IsEqual(1);
		AssertThat(refused.Count).IsEqual(0);
	}
}
