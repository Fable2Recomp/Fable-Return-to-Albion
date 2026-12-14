namespace Refii.Tests.Gdb;

using System;
using System.Collections.Generic;
using System.Linq;
using GdUnit4;
using static GdUnit4.Assertions;
using Refii.Core;
using Refii.Gdb;
using Refii.Level;

[TestSuite]
public class GdbMagicTests
{
    private const uint MagicGdb0 = 0x47444200u; // GDB\0
    private const uint MagicGdbFf = 0x474442FFu; // GDB\xff
    private const uint MagicGdcFf = 0x474443FFu; // GDC\xff
    private const uint MagicGddFf = 0x474444FFu; // GDD\xff
    private const uint MagicGdeFf = 0x474445FFu; // GDE\xff

    private static uint H(string name) => Engine_GameHash.Fnv1(name);

    private static GdbPatchDatabase MakeDb(uint entryId, uint propValue, string propName = "TestProp")
    {
        var db = new GdbPatchDatabase();
        var entry = new GdbPatchEntry(entryId);
        uint propHash = H(propName);
        entry.Properties.Add(new GdbPatchProperty(propHash, GdbFieldType.Int, propValue));
        db.Entries.Add(entry);
        db.Names[propHash] = propName;
        return db;
    }

    [TestCase]
    public void AcceptsKnownVersionedHeadersAndRejectsInvalidOnes()
    {
        foreach (uint magic in new[] { MagicGdb0, MagicGdbFf, MagicGdcFf, MagicGddFf, MagicGdeFf })
        {
            byte[] header =
            {
                (byte)(magic >> 24),
                (byte)(magic >> 16),
                (byte)(magic >> 8),
                (byte)magic,
            };
            AssertThat(GdbMagic.IsValidHeader(header)).IsTrue();
            AssertThat(GdbMagic.IsValidVersionWord(magic)).IsTrue();
            AssertThat(GdbMagic.ReadVersionWord(header)).IsEqual(magic);
        }

        AssertThat(GdbMagic.IsValidHeader(new byte[] { (byte)'G', (byte)'D', (byte)'B' })).IsFalse();
        AssertThat(GdbMagic.IsValidHeader(new byte[] { (byte)'X', (byte)'D', (byte)'B', 0 })).IsFalse();
        AssertThat(GdbMagic.IsValidHeader(new byte[] { (byte)'G', (byte)'X', (byte)'B', 0 })).IsFalse();
        AssertThat(GdbMagic.IsValidHeader(new byte[] { (byte)'G', (byte)'D', (byte)'b', 0 })).IsFalse();
        AssertThat(GdbMagic.IsValidHeader(new byte[] { (byte)'G', (byte)'D', (byte)'B', 1 })).IsFalse();
    }

    [TestCase]
    public void RoundTripsAllVersionedMagicsThroughWriterViewAndCheck()
    {
        GdbPatchDatabase source = MakeDb(0x11223344u, 42u);

        foreach (uint magic in new[] { MagicGdb0, MagicGdbFf, MagicGdcFf, MagicGddFf, MagicGdeFf })
        {
            byte[] bytes = GdbWriter.Serialize(source, magic);
            AssertThat(GdbMagic.ReadVersionWord(bytes)).IsEqual(magic);

            AssertThat(GdbView.TryParse(bytes, out GdbView view, out string parseError)).IsTrue();
            AssertThat(parseError).IsEmpty();
            AssertThat(view.MagicWord).IsEqual(magic);

            AssertThat(GdbContainerCheck.TryVerify(bytes, out GdbPatchDatabase readBack, out string verifyError)).IsTrue();
            AssertThat(verifyError).IsEmpty();
            AssertThat(readBack.Entries.Count).IsEqual(1);
            AssertThat(readBack.Entries[0].Properties[0].Value).IsEqual(42u);
        }
    }

    [TestCase]
    public void ApplyOverlayToBaseGdbEnforcesMonotonicVersionOrder()
    {
        byte[] gdcTu = GdbWriter.Serialize(MakeDb(0x10000001u, 111u), MagicGdcFf);
        byte[] gdeBase = GdbWriter.Serialize(MakeDb(0x10000001u, 222u), MagicGdeFf);

        // Stale TU3 GDC\xff overlay must NOT overwrite Traitor's Keep GDE\xff base.
        byte[] kept = GdbPatchBuilder.ApplyOverlayToBaseGdb(gdeBase, gdcTu);
        AssertThat(GdbMagic.ReadVersionWord(kept)).IsEqual(MagicGdeFf);
        AssertThat(GdbView.TryParse(kept, out GdbView keptView, out _)).IsTrue();
        AssertThat(keptView.TryFindLocalRaw(0, H("TestProp"), -1, out uint keptValue, out _)).IsTrue();
        AssertThat(keptValue).IsEqual(222u);

        // Higher or equal magic overlay applies and emits max magic.
        byte[] gdcBase = GdbWriter.Serialize(MakeDb(0x10000001u, 333u), MagicGdcFf);
        byte[] gdeTu = GdbWriter.Serialize(MakeDb(0x10000001u, 444u), MagicGdeFf);
        byte[] upgraded = GdbPatchBuilder.ApplyOverlayToBaseGdb(gdcBase, gdeTu);
        AssertThat(GdbMagic.ReadVersionWord(upgraded)).IsEqual(MagicGdeFf);
        AssertThat(GdbView.TryParse(upgraded, out GdbView upgradedView, out _)).IsTrue();
        AssertThat(upgradedView.TryFindLocalRaw(0, H("TestProp"), -1, out uint upgradedValue, out _)).IsTrue();
        AssertThat(upgradedValue).IsEqual(444u);

        // Standard GDC\xff TU over GDB\0 disc base emits GDC\xff.
        byte[] gdb0Base = GdbWriter.Serialize(MakeDb(0x10000001u, 555u), MagicGdb0);
        byte[] patchedFromDisc = GdbPatchBuilder.ApplyOverlayToBaseGdb(gdb0Base, gdcTu);
        AssertThat(GdbMagic.ReadVersionWord(patchedFromDisc)).IsEqual(MagicGdcFf);
    }

    [TestCase]
    public void LoadSupplementalBlobsSkipsStaleTuBelowDlcBaseMagic()
    {
        string targetPath = Engine_LevelProps.SupplementalGdbPaths[0];
        byte[] dlcBase = GdbWriter.Serialize(MakeDb(0x20000001u, 10u), MagicGdeFf);
        byte[] staleTu = GdbWriter.Serialize(MakeDb(0x20000001u, 20u), MagicGdcFf);

        List<byte[]?> skipped = Engine_GameGdb.LoadSupplementalBlobs(path =>
        {
            if (string.Equals(path, targetPath, StringComparison.OrdinalIgnoreCase))
            {
                return dlcBase;
            }

            if (string.Equals(path, targetPath + ".tu", StringComparison.OrdinalIgnoreCase))
            {
                return staleTu;
            }

            return null;
        });

        AssertThat(skipped.Where(b => b is not null).ToList()).IsEqual(new List<byte[]?> { dlcBase });

        byte[] newerTu = GdbWriter.Serialize(MakeDb(0x20000001u, 30u), MagicGdeFf);
        List<byte[]?> applied = Engine_GameGdb.LoadSupplementalBlobs(path =>
        {
            if (string.Equals(path, targetPath, StringComparison.OrdinalIgnoreCase))
            {
                return dlcBase;
            }

            if (string.Equals(path, targetPath + ".tu", StringComparison.OrdinalIgnoreCase))
            {
                return newerTu;
            }

            return null;
        });

        AssertThat(applied.Where(b => b is not null).ToList()).IsEqual(new List<byte[]?> { dlcBase, newerTu });
    }
}
