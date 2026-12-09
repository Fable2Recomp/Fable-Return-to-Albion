namespace Refii.Tests.Text;

using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using GdUnit4;
using static GdUnit4.Assertions;
using Refii.Core;
using Refii.Text;
using Refii.Ui;

[TestSuite]
public class BabelDatabaseTests
{
	private const uint SonyaKey = 138977146u; // 0x08489F7A

	[TestCase]
	public void TryGetString_ResolvesTextDecimalHashTag()
	{
		Engine_BabelDatabase db = CreateBabel(new Dictionary<uint, string>
		{
			[SonyaKey] = "Sonya",
		});

		AssertThat(db.TryGetString("TEXT_138977146", out string value)).IsTrue();
		AssertThat(value).IsEqual("Sonya");
		AssertThat(db.ContainsKey("TEXT_138977146")).IsTrue();
	}

	[TestCase]
	public void TryGetString_RejectsMalformedTextDecimalTags()
	{
		Engine_BabelDatabase db = CreateBabel(new Dictionary<uint, string>
		{
			[SonyaKey] = "Sonya",
		});

		AssertThat(db.TryGetString("TEXT_", out _)).IsFalse();
		AssertThat(db.TryGetString("TEXT_-1", out _)).IsFalse();
		AssertThat(db.TryGetString("TEXT_999999999999", out _)).IsFalse();
		AssertThat(db.TryGetString("text_138977146", out _)).IsFalse();
		AssertThat(db.TryGetString("TEXT_138977146_EXTRA", out _)).IsFalse();
	}

	[TestCase]
	public void UiGuiTextResolve_ResolvesTextDecimalAndLeavesBareNumbersLiteral()
	{
		Engine_BabelDatabase db = CreateBabel(new Dictionary<uint, string>
		{
			[SonyaKey] = "Sonya",
			[Engine_GameHash.Fnv1("TEXT_PLAIN_TAG")] = "Plain Value",
		});

		AssertThat(Engine_UiGuiText.Resolve("TEXT_138977146", db)).IsEqual("Sonya");
		AssertThat(Engine_UiGuiText.Resolve("138977146", db)).IsEqual("138977146");
		AssertThat(Engine_UiGuiText.Resolve("PLAIN_TAG", db)).IsEqual("Plain Value");
	}

	[TestCase]
	public void UiModalTextTold_ReplacesInlineTextDecimalHashTag()
	{
		Engine_BabelDatabase db = CreateBabel(new Dictionary<uint, string>
		{
			[SonyaKey] = "Sonya",
		});

		string resolved = Engine_UiModalText.Told(
			"Assassinate TEXT_138977146.",
			tag => db.TryGetString(tag, out string value) ? value : null);

		AssertThat(resolved).IsEqual("Assassinate Sonya.");
	}

	[TestCase]
	public void HostText_ResolvesKeysTagsSuffixesAndLiveSwaps()
	{
		Engine_BabelDatabase? priorDb = Engine_HostText.Current;
		string priorSuffix = Engine_BabelDatabase.HeroTextSuffix;
		try
		{
			Engine_BabelDatabase.HeroTextSuffix = string.Empty;
			Engine_HostText.Adopt(null);
			AssertThat(Engine_HostText.HasDatabase).IsFalse();
			AssertThat(Engine_HostText.TryLookupKey(SonyaKey, out _)).IsFalse();
			AssertThat(Engine_HostText.TryLookupTag("TEXT_138977146", out _)).IsFalse();

			Engine_BabelDatabase db1 = CreateBabel(new Dictionary<uint, string>
			{
				[SonyaKey] = "Sonya",
				[Engine_GameHash.Fnv1("TEXT_QUEST_REFII_MURGOS_MIRROR_NAME")] = "Murgo's Mirror",
				[Engine_GameHash.Fnv1("GENDER_TAG_HM")] = "Hero Male",
			});

			Engine_HostText.Adopt(db1);
			AssertThat(Engine_HostText.HasDatabase).IsTrue();

			AssertThat(Engine_HostText.TryLookupKey(SonyaKey, out string keyVal)).IsTrue();
			AssertThat(keyVal).IsEqual("Sonya");

			AssertThat(Engine_HostText.TryLookupTag("TEXT_138977146", out string decVal)).IsTrue();
			AssertThat(decVal).IsEqual("Sonya");

			AssertThat(Engine_HostText.TryLookupTag($"0x{SonyaKey:X8}", out string hexVal)).IsTrue();
			AssertThat(hexVal).IsEqual("Sonya");

			AssertThat(Engine_HostText.TryLookupTag("TEXT_QUEST_REFII_MURGOS_MIRROR_NAME", out string questVal)).IsTrue();
			AssertThat(questVal).IsEqual("Murgo's Mirror");

			Engine_BabelDatabase.HeroTextSuffix = "_HM";
			AssertThat(Engine_HostText.TryLookupTag("GENDER_TAG", out string genderVal)).IsTrue();
			AssertThat(genderVal).IsEqual("Hero Male");

			AssertThat(Engine_HostText.TryLookupKey(0xDEADBEEFu, out _)).IsFalse();
			AssertThat(Engine_HostText.TryLookupTag("MISSING_TAG", out _)).IsFalse();

			Engine_BabelDatabase db2 = CreateBabel(new Dictionary<uint, string>
			{
				[Engine_GameHash.Fnv1("TEXT_QUEST_REFII_MURGOS_MIRROR_NAME")] = "Le Miroir de Murgo",
			});
			Engine_HostText.Adopt(db2);
			AssertThat(Engine_HostText.TryLookupTag("TEXT_QUEST_REFII_MURGOS_MIRROR_NAME", out string frVal)).IsTrue();
			AssertThat(frVal).IsEqual("Le Miroir de Murgo");
		}
		finally
		{
			Engine_HostText.Adopt(priorDb);
			Engine_BabelDatabase.HeroTextSuffix = priorSuffix;
		}
	}

	private static Engine_BabelDatabase CreateBabel(IDictionary<uint, string> entries)
	{
		var sorted = new SortedDictionary<uint, string>(entries);
		var records = new List<(uint Key, uint Block, uint Offset)>(sorted.Count);
		using var blockStream = new MemoryStream();
		foreach ((uint key, string value) in sorted)
		{
			byte[] bytes = new byte[4 + ((value.Length + 1) * 2)];
			BinaryPrimitives.WriteUInt32BigEndian(bytes, (uint)(value.Length + 1));
			for (int i = 0; i < value.Length; i++)
			{
				BinaryPrimitives.WriteUInt16BigEndian(bytes.AsSpan(4 + (i * 2)), value[i]);
			}

			records.Add((key, 0u, (uint)blockStream.Length));
			blockStream.Write(bytes);
		}

		byte[] rawBlock = blockStream.ToArray();
		byte[] compressed;
		using (var comp = new MemoryStream())
		{
			using (var zlib = new ZLibStream(comp, CompressionLevel.Optimal, leaveOpen: true))
			{
				zlib.Write(rawBlock);
			}
			compressed = comp.ToArray();
		}

		using var file = new MemoryStream();
		void WriteU32(uint val)
		{
			Span<byte> buf = stackalloc byte[4];
			BinaryPrimitives.WriteUInt32BigEndian(buf, val);
			file.Write(buf);
		}

		WriteU32(0x5B010000u);
		WriteU32((uint)records.Count);
		foreach ((uint key, uint block, uint offset) in records)
		{
			WriteU32(key);
			WriteU32(block);
			WriteU32(offset);
		}

		WriteU32(1u);
		WriteU32(0u);
		WriteU32((uint)compressed.Length);
		WriteU32((uint)rawBlock.Length);
		file.Write(compressed);

		WriteU32(1024u);
		WriteU32(0u);
		WriteU32(0u);
		WriteU32(0u);

		return Engine_BabelDatabase.Parse(file.ToArray());
	}
}
