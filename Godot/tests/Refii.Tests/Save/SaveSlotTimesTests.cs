namespace Refii.Tests.Save;

using System;
using System.IO;
using GdUnit4;
using Refii.Save;
using static GdUnit4.Assertions;

/// <summary>
/// A load that rewrites a slot's files (the mods' save gate) keeps the slot's times, so the slot keeps its place
/// in the load list (B29: loading Hero002 moved it).
/// </summary>
[TestSuite]
public class SaveSlotTimesTests
{
    [TestCase]
    public void ARewriteKeepsTheSlotsTimes()
    {
        string slot = Path.Combine(Path.GetTempPath(), "refii-slot-times-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(slot);
        try
        {
            var then = new DateTime(2026, 11, 1, 12, 0, 0, DateTimeKind.Utc);
            string store = Path.Combine(slot, "refii_player.txt");
            string sidecar = Path.Combine(slot, "refii_save.json");
            File.WriteAllText(store, "a=1");
            File.WriteAllText(sidecar, "{}");
            File.SetLastWriteTimeUtc(store, then);
            File.SetLastWriteTimeUtc(sidecar, then.AddMinutes(1));
            Directory.SetLastWriteTimeUtc(slot, then.AddMinutes(2));

            Engine_SaveSlotTimes? times = Engine_SaveSlotTimes.Capture(slot);
            AssertThat(times is not null).IsTrue();
            File.WriteAllText(store, "a=1\nb=2");
            File.WriteAllText(sidecar + ".tmp", "{\"x\":1}");
            File.Move(sidecar + ".tmp", sidecar, true);
            File.WriteAllText(Path.Combine(slot, "mainsave.unfiltered"), "held");
            times!.Restore();

            AssertThat(File.GetLastWriteTimeUtc(store)).IsEqual(then);
            AssertThat(File.GetLastWriteTimeUtc(sidecar)).IsEqual(then.AddMinutes(1));
            AssertThat(File.GetLastWriteTimeUtc(Path.Combine(slot, "mainsave.unfiltered"))).IsEqual(then.AddMinutes(2));
            AssertThat(Directory.GetLastWriteTimeUtc(slot)).IsEqual(then.AddMinutes(2));
            AssertThat(File.ReadAllText(store)).IsEqual("a=1\nb=2");
        }
        finally
        {
            Directory.Delete(slot, true);
        }
    }
}
