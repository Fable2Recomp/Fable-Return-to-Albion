namespace Refii.Tests.Launcher;

using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Text;
using GdUnit4;
using Refii.Core;
using Refii.Launcher.Core;
using Refii.Launcher.Stfs;
using static GdUnit4.Assertions;

[TestSuite]
public class DlcPackageTests
{
	private static string NewTempDir()
	{
		string dir = Path.Combine(Refii.Tests.TestTemp.Root, "refii_dlc_pkg_" + Guid.NewGuid().ToString("N"));
		Directory.CreateDirectory(dir);
		return dir;
	}

	private static byte[] MakeSyntheticStfsHeader(
		uint contentType,
		uint titleId,
		string contentIdHex = "215DC229DFD34BB053F10EDF6F0A63D024FF8D7A",
		string topHashHex = "FE796E2C730A45A58839E0C0C55529ECEC842900",
		uint descriptorType = 0)
	{
		byte[] buf = new byte[0x600];
		buf[0] = (byte)'L';
		buf[1] = (byte)'I';
		buf[2] = (byte)'V';
		buf[3] = (byte)'E';
		Convert.FromHexString(contentIdHex).CopyTo(buf, 0x32C);
		BinaryPrimitives.WriteUInt32BigEndian(buf.AsSpan(0x340, 4), 0xAD0Eu);
		BinaryPrimitives.WriteUInt32BigEndian(buf.AsSpan(0x344, 4), contentType);
		BinaryPrimitives.WriteUInt32BigEndian(buf.AsSpan(0x360, 4), titleId);
		Convert.FromHexString(topHashHex).CopyTo(buf, 0x382);
		BinaryPrimitives.WriteUInt32BigEndian(buf.AsSpan(0x3A9, 4), descriptorType);
		return buf;
	}

	[TestCase]
	public void AllowlistCoversFable3Only()
	{
		AssertThat(SupportedDlc.HasKnownDlc(Engine_Title.Fable3)).IsTrue();
		AssertThat(SupportedDlc.ForTitle(Engine_Title.Fable3).Count).IsEqual(4);
		AssertThat(SupportedDlc.HasKnownDlc(Engine_Title.Fable2)).IsFalse();
		AssertThat(SupportedDlc.FindByCanonicalId(Engine_Title.Fable3, "CAB9067FA9E0D94A0313576B8DDD09A5091FA5C84D")?.DisplayName)
			.IsEqual("Fable III: Traitor's Keep Quest Pack");
	}

	[TestCase]
	public void TryQuickInspectRejectsCabAvatarTitleUpdateWrongGameAndUnknownStfs()
	{
		string dir = NewTempDir();
		try
		{
			string cabPath = Path.Combine(dir, "pc_dlc.cab");
			File.WriteAllBytes(cabPath, Encoding.ASCII.GetBytes("MSCF\0\0\0\0"));
			AssertThat(SupportedDlc.TryQuickInspect(Engine_Title.Fable3, cabPath, out _, out string cabErr)).IsFalse();
			AssertThat(cabErr).Contains(".cab");

			string avatarPath = Path.Combine(dir, "avatar_item");
			File.WriteAllBytes(avatarPath, MakeSyntheticStfsHeader(StfsPackage.ContentTypeAvatarItem, Engine_Title.Fable3.TitleId));
			AssertThat(SupportedDlc.TryQuickInspect(Engine_Title.Fable3, avatarPath, out _, out string avatarErr)).IsFalse();
			AssertThat(avatarErr).Contains("Avatar");

			string tuPath = Path.Combine(dir, "tu_pkg");
			File.WriteAllBytes(tuPath, MakeSyntheticStfsHeader(StfsPackage.ContentTypeTitleUpdate, Engine_Title.Fable3.TitleId));
			AssertThat(SupportedDlc.TryQuickInspect(Engine_Title.Fable3, tuPath, out _, out string tuErr)).IsFalse();
			AssertThat(tuErr).Contains("Title Update");

			string wrongTitlePath = Path.Combine(dir, "fable2_pkg");
			File.WriteAllBytes(wrongTitlePath, MakeSyntheticStfsHeader(StfsPackage.ContentTypeMarketplace, Engine_Title.Fable2.TitleId));
			AssertThat(SupportedDlc.TryQuickInspect(Engine_Title.Fable3, wrongTitlePath, out _, out string wrongTitleErr)).IsFalse();
			AssertThat(wrongTitleErr).Contains("title ID");

			string unknownHashPath = Path.Combine(dir, "unknown_f3");
			File.WriteAllBytes(unknownHashPath, MakeSyntheticStfsHeader(
				StfsPackage.ContentTypeMarketplace,
				Engine_Title.Fable3.TitleId,
				"00112233445566778899AABBCCDDEEFF00112233",
				"00112233445566778899AABBCCDDEEFF00112233"));
			AssertThat(SupportedDlc.TryQuickInspect(Engine_Title.Fable3, unknownHashPath, out _, out string unknownErr)).IsFalse();
			AssertThat(unknownErr).Contains("Unrecognized");

			string validHeaderPath = Path.Combine(dir, "valid_header_only");
			File.WriteAllBytes(validHeaderPath, MakeSyntheticStfsHeader(StfsPackage.ContentTypeMarketplace, Engine_Title.Fable3.TitleId));
			AssertThat(SupportedDlc.TryQuickInspect(Engine_Title.Fable3, validHeaderPath, out SupportedDlc.KnownDlc? match, out _)).IsTrue();
			AssertThat(match?.CanonicalId).IsEqual("215DC229DFD34BB053F10EDF6F0A63D024FF8D7A4D");
			AssertThat(SupportedDlc.TryVerifyFull(Engine_Title.Fable3, validHeaderPath, out _, out _)).IsFalse();
		}
		finally
		{
			if (Directory.Exists(dir)) Directory.Delete(dir, true);
		}
	}

	[TestCase]
	public void WriteHeaderFileWritesExactAggregateDataLayoutWithFullLicenseUnlock()
	{
		string dir = NewTempDir();
		try
		{
			SupportedDlc.KnownDlc dlc = SupportedDlc.ForTitle(Engine_Title.Fable3)[3]; // Traitor's Keep
			DlcPackage.WriteHeaderFile(dir, dlc);

			string headerPath = Path.Combine(dir, DlcPackage.HeadersDirectoryName, dlc.CanonicalId + ".header");
			AssertThat(File.Exists(headerPath)).IsTrue();

			byte[] bytes = File.ReadAllBytes(headerPath);
			AssertThat(bytes.Length).IsEqual(DlcPackage.TotalHeaderFileSize);
			AssertThat(BinaryPrimitives.ReadUInt32BigEndian(bytes.AsSpan(0x000, 4))).IsEqual(1u);
			AssertThat(BinaryPrimitives.ReadUInt32BigEndian(bytes.AsSpan(0x004, 4))).IsEqual(2u);

			string displayName = Encoding.BigEndianUnicode.GetString(bytes, 0x008, 256).Split('\0')[0];
			AssertThat(displayName).IsEqual(dlc.DisplayName);

			string fileName = Encoding.ASCII.GetString(bytes, 0x108, 42).TrimEnd('\0');
			AssertThat(fileName).IsEqual(dlc.CanonicalId);

			AssertThat(BinaryPrimitives.ReadUInt64BigEndian(bytes.AsSpan(0x138, 8))).IsEqual(0UL);
			AssertThat(BinaryPrimitives.ReadUInt32BigEndian(bytes.AsSpan(0x140, 4))).IsEqual(0x4D5308D6u);
			AssertThat(BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(0x148, 4))).IsEqual(0xFFFFFFFFu);
		}
		finally
		{
			if (Directory.Exists(dir)) Directory.Delete(dir, true);
		}
	}

	[TestCase]
	public void ListInstalledRemoveAndCleanupStagingWorkCleanly()
	{
		string dir = NewTempDir();
		try
		{
			SupportedDlc.KnownDlc dlc = SupportedDlc.ForTitle(Engine_Title.Fable3)[0];
			Directory.CreateDirectory(Path.Combine(dir, dlc.CanonicalId));
			Directory.CreateDirectory(Path.Combine(dir, DlcPackage.HeadersDirectoryName));
			Directory.CreateDirectory(Path.Combine(dir, DlcPackage.StagingPrefix + "partial"));
			DlcPackage.WriteHeaderFile(dir, dlc);

			DlcPackage.CleanupOrphanedStaging(dir);
			AssertThat(Directory.Exists(Path.Combine(dir, DlcPackage.StagingPrefix + "partial"))).IsFalse();

			List<DlcPackage.InstalledDlc> listed = DlcPackage.ListInstalled(Engine_Title.Fable3, dir);
			AssertThat(listed.Count).IsEqual(1);
			AssertThat(listed[0].CanonicalId).IsEqual(dlc.CanonicalId);
			AssertThat(listed[0].DisplayName).IsEqual(dlc.DisplayName);
			AssertThat(listed[0].IsKnown).IsTrue();

			AssertThat(DlcPackage.TryRemove(dir, dlc.CanonicalId, out string removeErr))
				.OverrideFailureMessage(string.IsNullOrEmpty(removeErr) ? "TryRemove returned false" : removeErr)
				.IsTrue();
			AssertThat(Directory.Exists(Path.Combine(dir, dlc.CanonicalId))).IsFalse();
			AssertThat(File.Exists(Path.Combine(dir, DlcPackage.HeadersDirectoryName, dlc.CanonicalId + ".header"))).IsFalse();
			AssertThat(DlcPackage.ListInstalled(Engine_Title.Fable3, dir).Count).IsEqual(0);
		}
		finally
		{
			if (Directory.Exists(dir)) Directory.Delete(dir, true);
		}
	}

	[TestCase]
	public void RealXboxDlcFolderQuickInspectAcceptsAllFourAndRejectsPcCab()
	{
		const string xboxDlcDir = @"E:\Games\Fable\Roms\Fable3\xbox DLC";
		if (Directory.Exists(xboxDlcDir))
		{
			DlcPackage.DiscoveryResult discovery = DlcPackage.DiscoverInDirectory(Engine_Title.Fable3, xboxDlcDir);
			AssertThat(discovery.Valid.Count).IsEqual(4);
		}

		const string pcCab = @"E:\Games\Fable\Roms\Fable3\PC DLC\4d53090a0ecf0000.cab";
		if (File.Exists(pcCab))
		{
			AssertThat(SupportedDlc.TryQuickInspect(Engine_Title.Fable3, pcCab, out _, out string cabErr)).IsFalse();
			AssertThat(cabErr).Contains(".cab");
		}

		const string userResignedDay1 = @"F:\Downloads\A5383E1D894E91886D9AC2A4AB66FE168665501D4D";
		if (File.Exists(userResignedDay1))
		{
			AssertThat(SupportedDlc.TryVerifyFull(Engine_Title.Fable3, userResignedDay1, out SupportedDlc.KnownDlc? match, out string err))
				.OverrideFailureMessage(string.IsNullOrEmpty(err) ? "TryVerifyFull returned false" : err)
				.IsTrue();
			AssertThat(match?.CanonicalId).IsEqual("A5383E1D894E91886D9AC2A4AB66FE168665501D4D");
		}
	}

	[TestCase]
	public void TryQuickInspectMatchesAllDlcsByTopHashEvenWhenHeaderContentIdDiffers()
	{
		string dir = NewTempDir();
		try
		{
			foreach (SupportedDlc.KnownDlc known in SupportedDlc.ForTitle(Engine_Title.Fable3))
			{
				string resignedPath = Path.Combine(dir, known.CanonicalId + "_resigned");
				File.WriteAllBytes(resignedPath, MakeSyntheticStfsHeader(
					StfsPackage.ContentTypeMarketplace,
					Engine_Title.Fable3.TitleId,
					"C339732B625ABA6E389299D77C5F1F7CEBD06F30",
					known.TopHashHex));
				AssertThat(SupportedDlc.TryQuickInspect(Engine_Title.Fable3, resignedPath, out SupportedDlc.KnownDlc? match, out string err))
					.OverrideFailureMessage(string.IsNullOrEmpty(err) ? "TryQuickInspect returned false" : err)
					.IsTrue();
				AssertThat(match?.CanonicalId).IsEqual(known.CanonicalId);
			}

			string badTopHashPath = Path.Combine(dir, "matching_cid_bad_tophash");
			File.WriteAllBytes(badTopHashPath, MakeSyntheticStfsHeader(
				StfsPackage.ContentTypeMarketplace,
				Engine_Title.Fable3.TitleId,
				"215DC229DFD34BB053F10EDF6F0A63D024FF8D7A",
				"00112233445566778899AABBCCDDEEFF00112233"));
			AssertThat(SupportedDlc.TryQuickInspect(Engine_Title.Fable3, badTopHashPath, out _, out string badErr)).IsFalse();
			AssertThat(badErr).Contains("Unrecognized");
		}
		finally
		{
			if (Directory.Exists(dir)) Directory.Delete(dir, true);
		}
	}
}
