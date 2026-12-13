namespace Refii.Tests.Core;

using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Text;
using GdUnit4;
using Refii.Bnk;
using Refii.Core;
using Refii.Text;
using static GdUnit4.Assertions;

[TestSuite]
public class BnkDlcMountTests
{
	private const int ChunkSize = 0x8000;

	private static string NewTempDir()
	{
		string dir = Path.Combine(Refii.Tests.TestTemp.Root, "refii_bnk_dlc_" + Guid.NewGuid().ToString("N"));
		Directory.CreateDirectory(dir);
		return dir;
	}

	[TestCase]
	public void DiscoverBanksRespectsMountOrderCaseInsensitiveNamesAndSkipsMetadataDirs()
	{
		string dlcRoot = NewTempDir();
		try
		{
			Directory.CreateDirectory(Path.Combine(dlcRoot, "Headers"));
			Directory.CreateDirectory(Path.Combine(dlcRoot, ".staging-temp"));
			File.WriteAllBytes(Path.Combine(dlcRoot, ".staging-temp", "ignored.bnk"), WriteCompressedBank(Array.Empty<(string, byte[])>()));

			string pkgLate = Path.Combine(dlcRoot, "PKG_B");
			Directory.CreateDirectory(pkgLate);
			File.WriteAllText(Path.Combine(pkgLate, "package_collection_info.xmb"),
				"<packageCollection><packages>" +
				"<package><mountOrder>6100</mountOrder><bankName>dlc2Paid.bnk</bankName></package>" +
				"<package><mountOrder>5000</mountOrder><bankName>dogFree.bnk</bankName></package>" +
				"</packages></packageCollection>");
			File.WriteAllBytes(Path.Combine(pkgLate, "dlc2paid.bnk"), WriteCompressedBank(Array.Empty<(string, byte[])>()));
			File.WriteAllBytes(Path.Combine(pkgLate, "dogfree.bnk"), WriteCompressedBank(Array.Empty<(string, byte[])>()));

			string pkgEarly = Path.Combine(dlcRoot, "PKG_A");
			Directory.CreateDirectory(pkgEarly);
			File.WriteAllText(Path.Combine(pkgEarly, "package_collection_info.xml"),
				"<packageCollection><packages>" +
				"<package><mountOrder>100</mountOrder><bankName>retailer1.bnk</bankName></package>" +
				"<package><mountOrder>5500</mountOrder><bankName>midPack.bnk</bankName></package>" +
				"</packages></packageCollection>");
			File.WriteAllBytes(Path.Combine(pkgEarly, "retailer1.bnk"), WriteCompressedBank(Array.Empty<(string, byte[])>()));
			File.WriteAllBytes(Path.Combine(pkgEarly, "midpack.bnk"), WriteCompressedBank(Array.Empty<(string, byte[])>()));

			IReadOnlyList<Engine_DlcCollection.DlcBankEntry> discovered = Engine_DlcCollection.DiscoverBanks(dlcRoot);
			AssertThat(discovered.Count).IsEqual(4);
			AssertThat(discovered[0].MountOrder).IsEqual(100);
			AssertThat(string.Equals(Path.GetFileName(discovered[0].BankPath), "retailer1.bnk", StringComparison.OrdinalIgnoreCase)).IsTrue();
			AssertThat(discovered[1].MountOrder).IsEqual(5000);
			AssertThat(string.Equals(Path.GetFileName(discovered[1].BankPath), "dogfree.bnk", StringComparison.OrdinalIgnoreCase)).IsTrue();
			AssertThat(discovered[2].MountOrder).IsEqual(5500);
			AssertThat(string.Equals(Path.GetFileName(discovered[2].BankPath), "midpack.bnk", StringComparison.OrdinalIgnoreCase)).IsTrue();
			AssertThat(discovered[3].MountOrder).IsEqual(6100);
			AssertThat(string.Equals(Path.GetFileName(discovered[3].BankPath), "dlc2paid.bnk", StringComparison.OrdinalIgnoreCase)).IsTrue();
		}
		finally
		{
			if (Directory.Exists(dlcRoot)) Directory.Delete(dlcRoot, true);
		}
	}

	[TestCase]
	public void BabelMergerCombinesBaseAndDlcStringsAcrossLayers()
	{
		uint keyBaseOnly = Engine_GameHash.Fnv1("STR_BASE_ONLY");
		uint keyShared = Engine_GameHash.Fnv1("STR_SHARED");
		uint keyDlcOne = Engine_GameHash.Fnv1("STR_DLC_ONE");
		uint keyDlcTwo = Engine_GameHash.Fnv1("STR_DLC_TWO");

		byte[] baseBytes = BuildBabelBytes((keyBaseOnly, "Base value"), (keyShared, "Base shared"));
		byte[] dlc1Bytes = BuildBabelBytes((keyShared, "DLC1 shared"), (keyDlcOne, "DLC1 new"));
		byte[] dlc2Bytes = BuildBabelBytes((keyDlcTwo, "DLC2 new"));

		AssertThat(Engine_BabelMerger.TryMergeLayers(
			new[] { baseBytes, dlc1Bytes, dlc2Bytes },
			out byte[] mergedBytes,
			out string error))
			.OverrideFailureMessage(string.IsNullOrEmpty(error) ? "TryMergeLayers returned false" : error)
			.IsTrue();

		Engine_BabelDatabase merged = Engine_BabelDatabase.Parse(mergedBytes);
		AssertThat(merged.TryGetString(keyBaseOnly, out string vBase) && vBase == "Base value").IsTrue();
		AssertThat(merged.TryGetString(keyShared, out string vShared) && vShared == "DLC1 shared").IsTrue();
		AssertThat(merged.TryGetString(keyDlcOne, out string v1) && v1 == "DLC1 new").IsTrue();
		AssertThat(merged.TryGetString(keyDlcTwo, out string v2) && v2 == "DLC2 new").IsTrue();
	}

	[TestCase]
	public void MountLayersBaseTuDlcInMountOrderMergesBabelAndFixesReadBaseBytes()
	{
		string root = NewTempDir();
		try
		{
			string gameDir = Path.Combine(root, "game");
			string updateDir = Path.Combine(root, "update");
			string dlcDir = Path.Combine(root, "dlc");
			string modDir = Path.Combine(root, "mod");
			Directory.CreateDirectory(gameDir);
			Directory.CreateDirectory(updateDir);
			Directory.CreateDirectory(dlcDir);
			Directory.CreateDirectory(modDir);

			byte[] nestedBase = WriteCompressedBank(new[]
			{
				("shared_model.mdl", Encoding.ASCII.GetBytes("BASE_MDL")),
				("base_only_model.mdl", Encoding.ASCII.GetBytes("BASE_ONLY_MDL")),
			});
			byte[] nestedDlc = WriteCompressedBank(new[]
			{
				("shared_model.mdl", Encoding.ASCII.GetBytes("DLC_MDL")),
				("dlc_only_model.mdl", Encoding.ASCII.GetBytes("DLC_ONLY_MDL")),
			});

			uint keyBase = Engine_GameHash.Fnv1("GUI_BASE");
			uint keyDlc = Engine_GameHash.Fnv1("GUI_DLC");
			byte[] baseBabel = BuildBabelBytes((keyBase, "Hello Albion"));
			byte[] dlcBabel = BuildBabelBytes((keyDlc, "Traitors Keep"));

			File.WriteAllBytes(Path.Combine(gameDir, "globals.bnk"), WriteCompressedBank(new[]
			{
				("globals/globals.gdb", Encoding.ASCII.GetBytes("GDB_BASE")),
				("globals_models.bnk", nestedBase),
				("data/language/en-uk/text/book.babel", baseBabel),
			}));

			File.WriteAllBytes(Path.Combine(updateDir, "tu1.bnk"), WriteCompressedBank(new[]
			{
				("globals/globals.gdb", Encoding.ASCII.GetBytes("GDB_TU")),
			}));

			string dlcEarly = Path.Combine(dlcDir, "DLC_100");
			Directory.CreateDirectory(dlcEarly);
			File.WriteAllText(Path.Combine(dlcEarly, "package_collection_info.xmb"),
				"<packageCollection><packages><package><mountOrder>100</mountOrder><bankName>early.bnk</bankName></package></packages></packageCollection>");
			File.WriteAllBytes(Path.Combine(dlcEarly, "early.bnk"), WriteCompressedBank(new[]
			{
				("globals/globals.gdb", Encoding.ASCII.GetBytes("GDB_DLC_EARLY")),
			}));

			string dlcLate = Path.Combine(dlcDir, "DLC_6000");
			Directory.CreateDirectory(dlcLate);
			File.WriteAllText(Path.Combine(dlcLate, "package_collection_info.xmb"),
				"<packageCollection><packages><package><mountOrder>6000</mountOrder><bankName>late.bnk</bankName></package></packages></packageCollection>");
			File.WriteAllBytes(Path.Combine(dlcLate, "late.bnk"), WriteCompressedBank(new[]
			{
				("globals/globals.gdb", Encoding.ASCII.GetBytes("GDB_DLC_LATE")),
				("globals_models.bnk", nestedDlc),
				("data/language/en-uk/text/book.babel", dlcBabel),
			}));

			Directory.CreateDirectory(Path.Combine(modDir, "globals"));
			File.WriteAllBytes(Path.Combine(modDir, "globals", "globals.gdb"), Encoding.ASCII.GetBytes("GDB_MOD"));

			using BnkFileSystem fs = BnkFileSystem.Mount(
				gameDir,
				expandNested: true,
				overlays: new[] { ("TestMod", modDir) },
				updateRoot: updateDir,
				dlcRoot: dlcDir);

			AssertThat(fs.TryGetFile("globals/globals.gdb", out BnkFile modWinner)).IsTrue();
			AssertThat(Encoding.ASCII.GetString(modWinner.ReadAllBytes())).IsEqual("GDB_MOD");

			// ReadBaseBytes must return the topmost non-mod layer (DLC_6000), not base disc!
			byte[]? readBase = fs.ReadBaseBytes("globals/globals.gdb");
			AssertThat(readBase).IsNotNull();
			AssertThat(Encoding.ASCII.GetString(readBase!)).IsEqual("GDB_DLC_LATE");

			// Nested bank entries: DLC overrides overlapping base model and keeps non-overlapping base model.
			AssertThat(fs.TryGetFile("shared_model.mdl", out BnkFile sharedModel)).IsTrue();
			AssertThat(Encoding.ASCII.GetString(sharedModel.ReadAllBytes())).IsEqual("DLC_MDL");
			AssertThat(fs.TryGetFile("base_only_model.mdl", out BnkFile baseOnlyModel)).IsTrue();
			AssertThat(Encoding.ASCII.GetString(baseOnlyModel.ReadAllBytes())).IsEqual("BASE_ONLY_MDL");
			AssertThat(fs.TryGetFile("dlc_only_model.mdl", out BnkFile dlcOnlyModel)).IsTrue();
			AssertThat(Encoding.ASCII.GetString(dlcOnlyModel.ReadAllBytes())).IsEqual("DLC_ONLY_MDL");

			// Merged Babel book must carry both base and DLC string keys.
			AssertThat(fs.TryGetFile("data/language/en-uk/text/book.babel", out BnkFile babelFile)).IsTrue();
			Engine_BabelDatabase mergedBabel = Engine_BabelDatabase.Parse(babelFile.ReadAllBytes());
			AssertThat(mergedBabel.TryGetString(keyBase, out string bText) && bText == "Hello Albion").IsTrue();
			AssertThat(mergedBabel.TryGetString(keyDlc, out string dText) && dText == "Traitors Keep").IsTrue();
		}
		finally
		{
			if (Directory.Exists(root)) Directory.Delete(root, true);
		}
	}

	[TestCase]
	public void BnkArchiveParsesFable3HashedFormat3DlcBank()
	{
		byte[] payload = Encoding.UTF8.GetBytes("<package><bankName>retailer1.bnk</bankName></package>");
		byte[] compressedPayload = Deflate(payload, 0, payload.Length);

		var table = new MemoryStream();
		WriteWord(table, 1u);
		WriteWord(table, Engine_GameHash.ResourcePath("package_info.xml"));
		WriteWord(table, 0u);
		WriteWord(table, (uint)payload.Length);
		WriteWord(table, (uint)compressedPayload.Length);
		WriteWord(table, 1u);
		WriteWord(table, (uint)payload.Length);
		byte[] nameBytes = Encoding.UTF8.GetBytes("package_info.xml\0");
		WriteWord(table, (uint)nameBytes.Length);
		table.Write(nameBytes);

		byte[] rawTable = table.ToArray();
		byte[] compressedTable = Deflate(rawTable, 0, rawTable.Length);
		uint headerPointer = (uint)(9 + 8 + compressedTable.Length + 8);

		var bank = new MemoryStream();
		WriteWord(bank, headerPointer);
		WriteWord(bank, 3u);
		bank.WriteByte(1);
		WriteWord(bank, (uint)compressedTable.Length);
		WriteWord(bank, (uint)rawTable.Length);
		bank.Write(compressedTable);
		WriteWord(bank, 0u);
		WriteWord(bank, 0u);
		bank.Write(compressedPayload);

		AssertThat(BnkArchive.TryOpenBytes("retailer1.bnk", bank.ToArray(), out BnkArchive? archive, out string err))
			.OverrideFailureMessage(string.IsNullOrEmpty(err) ? "TryOpenBytes returned false" : err)
			.IsTrue();
		using (archive!)
		{
			AssertThat(archive!.Entries.Count).IsEqual(1);
			AssertThat(archive.Entries[0].RelativePath).IsEqual("package_info.xml");
			AssertThat(Encoding.UTF8.GetString(archive.ReadEntryBytes(archive.Entries[0])))
				.IsEqual(Encoding.UTF8.GetString(payload));
		}
	}

	private static byte[] BuildBabelBytes(params (uint Key, string Text)[] entries)
	{
		var sorted = new List<(uint Key, string Text)>(entries);
		sorted.Sort((a, b) => a.Key.CompareTo(b.Key));

		var rawBlock = new MemoryStream();
		var records = new List<(uint Key, uint Block, uint Offset)>(sorted.Count);
		Span<byte> ch = stackalloc byte[2];
		foreach ((uint key, string text) in sorted)
		{
			uint offset = (uint)rawBlock.Position;
			records.Add((key, 0u, offset));
			WriteWord(rawBlock, (uint)(text.Length + 1));
			foreach (char c in text)
			{
				BinaryPrimitives.WriteUInt16BigEndian(ch, c);
				rawBlock.Write(ch);
			}
			rawBlock.WriteByte(0);
			rawBlock.WriteByte(0);
		}

		byte[] uncompressed = rawBlock.ToArray();
		byte[] compressed = Deflate(uncompressed, 0, uncompressed.Length);

		var file = new MemoryStream();
		WriteWord(file, 0x5B010000u);
		WriteWord(file, (uint)records.Count);
		foreach ((uint key, uint block, uint offset) in records)
		{
			WriteWord(file, key);
			WriteWord(file, block);
			WriteWord(file, offset);
		}
		WriteWord(file, 1u);
		WriteWord(file, 0u);
		WriteWord(file, (uint)compressed.Length);
		WriteWord(file, (uint)uncompressed.Length);
		file.Write(compressed);
		WriteWord(file, 1024u);
		WriteWord(file, 0u);
		WriteWord(file, 0u);
		WriteWord(file, 0u);
		return file.ToArray();
	}

	private static byte[] WriteCompressedBank(IReadOnlyList<(string Path, byte[] Bytes)> entries)
	{
		var data = new MemoryStream();
		var table = new MemoryStream();
		WriteWord(table, (uint)entries.Count);

		foreach ((string path, byte[] bytes) in entries)
		{
			int chunkCount = Math.Max(1, (bytes.Length + ChunkSize - 1) / ChunkSize);
			var chunkSizes = new uint[chunkCount];
			var stored = new MemoryStream();
			for (int i = 0; i < chunkCount; i++)
			{
				int start = i * ChunkSize;
				int length = Math.Min(ChunkSize, bytes.Length - start);
				chunkSizes[i] = (uint)length;
				byte[] compressed = Deflate(bytes, start, length);
				stored.Write(compressed, 0, compressed.Length);
				if (i != chunkCount - 1)
				{
					stored.Write(new byte[ChunkSize - compressed.Length], 0, ChunkSize - compressed.Length);
				}
			}

			uint offset = (uint)data.Length;
			stored.Position = 0;
			stored.CopyTo(data);

			byte[] name = Encoding.UTF8.GetBytes(path.Replace('/', '\\'));
			WriteWord(table, (uint)name.Length);
			table.Write(name, 0, name.Length);
			table.WriteByte(0);
			WriteWord(table, offset);
			WriteWord(table, (uint)bytes.Length);
			WriteWord(table, (uint)stored.Length);
			WriteWord(table, (uint)chunkCount);
			foreach (uint size in chunkSizes)
			{
				WriteWord(table, size);
			}
		}

		byte[] rawTable = table.ToArray();
		byte[] compressedTable = Deflate(rawTable, 0, rawTable.Length);
		uint tablePointer = (uint)(9 + 8 + compressedTable.Length + 8);

		var bank = new MemoryStream();
		WriteWord(bank, tablePointer);
		WriteWord(bank, 3);
		bank.WriteByte(1);
		WriteWord(bank, (uint)compressedTable.Length);
		WriteWord(bank, (uint)rawTable.Length);
		bank.Write(compressedTable, 0, compressedTable.Length);
		WriteWord(bank, 0);
		WriteWord(bank, 0);
		data.Position = 0;
		data.CopyTo(bank);
		return bank.ToArray();
	}

	private static byte[] Deflate(byte[] source, int offset, int count)
	{
		var output = new MemoryStream();
		using (var compressor = new ZLibStream(output, CompressionLevel.Optimal, true))
		{
			compressor.Write(source, offset, count);
		}
		return output.ToArray();
	}

	private static void WriteWord(Stream stream, uint value)
	{
		Span<byte> word = stackalloc byte[4];
		BinaryPrimitives.WriteUInt32BigEndian(word, value);
		stream.Write(word);
	}
}
