namespace Refii.Tests.Modding;

using System;
using System.Collections.Generic;
using GdUnit4;
using static GdUnit4.Assertions;
using Refii.Mods;

/// <summary>
/// The mod records stated to the payload's save take-out: one key per record in the form the native
/// rule reads (core/entity_save_takeout_rule.h RecordKey), the count, once per guest, and a record a
/// mod no longer adds stated 0.
/// </summary>
[TestSuite]
public class ModRecordStatementTests
{
	private static Dictionary<string, IReadOnlyCollection<uint>> Mods(params (string Name, uint[] Records)[] mods)
	{
		var byMod = new Dictionary<string, IReadOnlyCollection<uint>>(StringComparer.OrdinalIgnoreCase);
		foreach ((string name, uint[] records) in mods)
		{
			byMod[name] = records;
		}

		return byMod;
	}

	[TestCase]
	public void TheRecordsAreStatedOncePerGuestAndARemovedOneIsStatedZero()
	{
		var said = new Dictionary<string, float>();
		void Set(string key, float value) => said[key] = value;

		ModRecordStatement.Pump(false, Set);
		ModRecordStatement.Set(Mods(("portal_gun", new[] { 0x00AB12CDu, 0x5u }), ("other", new[] { 0x5u })));
		ModRecordStatement.Pump(true, Set);
		AssertThat(said["refii.mod_record.00ab12cd"]).IsEqual(1f);
		AssertThat(said["refii.mod_record.00000005"]).IsEqual(1f);
		AssertThat(said[ModRecordStatement.CountKey]).IsEqual(2f);

		said.Clear();
		ModRecordStatement.Pump(true, Set);
		AssertThat(said.Count).IsEqual(0);

		ModRecordStatement.Set(Mods(("other", new[] { 0x5u })));
		ModRecordStatement.Pump(true, Set);
		AssertThat(said["refii.mod_record.00ab12cd"]).IsEqual(0f);
		AssertThat(said[ModRecordStatement.CountKey]).IsEqual(1f);

		said.Clear();
		ModRecordStatement.Pump(false, Set);
		ModRecordStatement.Pump(true, Set);
		AssertThat(said.ContainsKey("refii.mod_record.00ab12cd")).IsFalse();
		AssertThat(said["refii.mod_record.00000005"]).IsEqual(1f);
		ModRecordStatement.Set(Mods());
		ModRecordStatement.Pump(false, Set);
	}

	[TestCase]
	public void TheStampsRecordSetsAreWhatIsStated()
	{
		ModRecordStatement.Pump(false, (_, _) => { });
		ModSaveStamp.RecordsByMod = Mods(("portal_gun", new[] { 0x77u }));
		AssertThat(ModRecordStatement.Wanted).ContainsExactly(0x77u);
		ModSaveStamp.RecordsByMod = Mods();
		AssertThat(ModRecordStatement.Wanted.Count).IsEqual(0);
	}
}
