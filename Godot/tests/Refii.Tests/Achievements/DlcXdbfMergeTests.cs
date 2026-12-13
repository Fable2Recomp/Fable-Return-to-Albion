namespace Refii.Tests.Achievements;

using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Text;
using GdUnit4;
using Refii.Achievements;
using static GdUnit4.Assertions;

[TestSuite]
public class DlcXdbfMergeTests
{
	private static string NewTempDir()
	{
		string dir = Path.Combine(Refii.Tests.TestTemp.Root, "refii_dlc_xdbf_" + Guid.NewGuid().ToString("N"));
		Directory.CreateDirectory(dir);
		return dir;
	}

	[TestCase]
	public void LoadDlcDatabasesAndBuildMergedDefinitionsCombinesWithoutDuplicates()
	{
		string dlcRoot = NewTempDir();
		try
		{
			byte[] baseXdbf = BuildXdbf(
				(1, "Base Ach", "Do base thing", "Locked", 10, 100),
				(2, "Overlap", "Base overlap", "Locked", 20, 101));

			string dlcPkg = Path.Combine(dlcRoot, "CAB9067FA9E0D94A0313576B8DDD09A5091FA5C84D");
			Directory.CreateDirectory(dlcPkg);
			byte[] dlcXdbf = BuildXdbf(
				(2, "Should Be Skipped", "Duplicate ID", "Locked", 99, 200),
				(51, "Traitor's Keep Ach", "Solve the mystery", "Hidden", 25, 501));
			File.WriteAllBytes(Path.Combine(dlcPkg, "spa.bin"), dlcXdbf);

			Engine_XdbfDatabase baseDb = Engine_XdbfDatabase.TryParse(baseXdbf)!;
			AssertThat(baseDb).IsNotNull();

			List<Engine_XdbfDatabase> dlcDbs = Engine_Achievements.LoadDlcDatabases(dlcRoot);
			AssertThat(dlcDbs.Count).IsEqual(1);

			List<AchievementDefinition> merged =
				Engine_Achievements.BuildMergedDefinitions(baseDb, dlcDbs);
			AssertThat(merged.Count).IsEqual(3);
			AssertThat(merged[0].Name).IsEqual("Base Ach");
			AssertThat(merged[1].Name).IsEqual("Overlap");
			AssertThat(merged[2].Id).IsEqual(51u);
			AssertThat(merged[2].Name).IsEqual("Traitor's Keep Ach");
			AssertThat(merged[2].Gamerscore).IsEqual(25u);
			AssertThat(dlcDbs[0].Image(501u)).IsNotNull();
		}
		finally
		{
			if (Directory.Exists(dlcRoot)) Directory.Delete(dlcRoot, true);
		}
	}

	private static byte[] BuildXdbf(
		params (ushort Id, string Name, string Desc, string Unach, ushort Score, uint ImageId)[] items)
	{
		var strPayload = new MemoryStream();
		WriteU32(strPayload, 0x58535452u); // XSTR
		WriteU32(strPayload, 1u);
		WriteU32(strPayload, 0u);
		WriteU16(strPayload, (ushort)(items.Length * 3));

		var xachPayload = new MemoryStream();
		WriteU32(xachPayload, 0x58414348u); // XACH
		WriteU32(xachPayload, 1u);
		WriteU32(xachPayload, 0u);
		WriteU16(xachPayload, (ushort)items.Length);

		ushort nextStringId = 1;
		foreach (var item in items)
		{
			ushort labelId = nextStringId++;
			ushort descId = nextStringId++;
			ushort unachId = nextStringId++;
			WriteXstrEntry(strPayload, labelId, item.Name);
			WriteXstrEntry(strPayload, descId, item.Desc);
			WriteXstrEntry(strPayload, unachId, item.Unach);

			WriteU16(xachPayload, item.Id);
			WriteU16(xachPayload, labelId);
			WriteU16(xachPayload, descId);
			WriteU16(xachPayload, unachId);
			WriteU32(xachPayload, item.ImageId);
			WriteU16(xachPayload, item.Score);
			xachPayload.Write(new byte[0x24 - 14]);
		}

		var xstcPayload = new MemoryStream();
		WriteU32(xstcPayload, 0x58535443u); // XSTC
		WriteU32(xstcPayload, 1u);
		WriteU32(xstcPayload, 0u);
		WriteU32(xstcPayload, Engine_XdbfDatabase.LanguageEnglish);

		byte[] xstc = xstcPayload.ToArray();
		byte[] xach = xachPayload.ToArray();
		byte[] xstr = strPayload.ToArray();
		var entries = new List<(ushort Section, ulong Id, byte[] Blob)>
		{
			(1, 0x58535443u, xstc),
			(1, 0x58414348u, xach),
			(3, Engine_XdbfDatabase.LanguageEnglish, xstr),
		};
		foreach (var item in items)
		{
			entries.Add((2, item.ImageId, new byte[] { 0x89, 0x50, 0x4E, 0x47 }));
		}

		var content = new MemoryStream();
		var table = new MemoryStream();
		foreach ((ushort sec, ulong id, byte[] blob) in entries)
		{
			WriteU16(table, sec);
			WriteU64(table, id);
			WriteU32(table, (uint)content.Length);
			WriteU32(table, (uint)blob.Length);
			content.Write(blob);
		}

		var file = new MemoryStream();
		WriteU32(file, 0x58444246u); // XDBF
		WriteU32(file, 1u);
		WriteU32(file, (uint)entries.Count);
		WriteU32(file, (uint)entries.Count);
		WriteU32(file, 0u);
		WriteU32(file, 0u);
		file.Write(table.ToArray());
		file.Write(content.ToArray());
		return file.ToArray();
	}

	private static void WriteXstrEntry(Stream s, ushort id, string value)
	{
		byte[] utf8 = Encoding.UTF8.GetBytes(value);
		WriteU16(s, id);
		WriteU16(s, (ushort)utf8.Length);
		s.Write(utf8);
	}

	private static void WriteU16(Stream s, ushort v)
	{
		Span<byte> b = stackalloc byte[2];
		BinaryPrimitives.WriteUInt16BigEndian(b, v);
		s.Write(b);
	}

	private static void WriteU32(Stream s, uint v)
	{
		Span<byte> b = stackalloc byte[4];
		BinaryPrimitives.WriteUInt32BigEndian(b, v);
		s.Write(b);
	}

	private static void WriteU64(Stream s, ulong v)
	{
		Span<byte> b = stackalloc byte[8];
		BinaryPrimitives.WriteUInt64BigEndian(b, v);
		s.Write(b);
	}
}
