namespace Refii.Tests.Ui;

using System;
using System.IO;
using GdUnit4;
using Refii.Core;
using Refii.Gdb;
using Refii.Titles.Fable2;
using static GdUnit4.Assertions;

/// <summary>The spell stats rows read the power of the hero's own spell set.</summary>
[TestSuite]
public sealed class SpellPowerRecordTests
{
	private const uint SpellManagerRecord = 0x1001u;
	private const uint SpellSetRecord = 0x1002u;
	private const uint LightningRecord = 0x1003u;
	private const uint TargetedRecord = 0x1004u;
	private const uint PowerRecord = 0x1005u;
	private const float Damage = 42f;

	private static void Add(GdbPatchDatabase database, uint record, string property, GdbFieldType type, uint value)
	{
		var entry = new GdbPatchEntry(record);
		uint name = Engine_GameHash.Fnv1(property);
		entry.Properties.Add(new GdbPatchProperty(name, type, value));
		database.Entries.Add(entry);
	}

	private static byte[] HeroWithLightning()
	{
		var database = new GdbPatchDatabase();
		uint hero = Engine_GameHash.Fnv1("CreatureHero");
		uint damage = BitConverter.SingleToUInt32Bits(Damage);
		Add(database, hero, "SpellManagerComponent", GdbFieldType.Reference, SpellManagerRecord);
		Add(database, SpellManagerRecord, "SpellBalanceRecordRef", GdbFieldType.ResourceReference, SpellSetRecord);
		Add(database, SpellSetRecord, "Lightning", GdbFieldType.Reference, LightningRecord);
		Add(database, LightningRecord, "LightningTargeted", GdbFieldType.Reference, TargetedRecord);
		Add(database, TargetedRecord, "Power2", GdbFieldType.Reference, PowerRecord);
		Add(database, PowerRecord, "TotalDamage", GdbFieldType.Float, damage);
		return GdbWriter.Serialize(database);
	}

	[TestCase]
	[RequireGodotRuntime]
	public void APowerIsFoundThroughTheHerosSpellManager()
	{
		byte[] hero = HeroWithLightning();
		byte[] empty = GdbWriter.Serialize(new GdbPatchDatabase());
		Engine_GameGdb.SetResolver(path => path switch
		{
			"entity/entity.gdb" => hero,
			_ when Path.GetExtension(path) == ".gdb" => empty,
			_ => null,
		});

		try
		{
			bool found = Engine_AbilityRecords.TryPowerEntry("Lightning", area: false, level: 2, out GdbCursor power);
			AssertThat(found).IsTrue();
			AssertThat(Engine_AbilityRecords.FloatOn(power, "TotalDamage")).IsEqual(Damage);

			bool missing = Engine_AbilityRecords.TryPowerEntry("Lightning", area: false, level: 3, out _);
			AssertThat(missing).IsFalse();
		}
		finally
		{
			Engine_GameGdb.SetResolver(null);
		}
	}
}
