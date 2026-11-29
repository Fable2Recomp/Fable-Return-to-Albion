using GdUnit4;
using Refii.Titles.Fable2;
using static GdUnit4.Assertions;

namespace Refii.Tests;

/// <summary>The kept co-op pick is read back from the per-player store the way the payload writes it.</summary>
[TestSuite]
public sealed class CoopKeptPickTests
{
    [TestCase]
    public void StoredHashTextReadsBack()
    {
        // refii_mod_player_save_hash stores the text "0x%08x" as t:<base64>.
        string stored = "t:" + System.Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes("0x74314858"));
        AssertThat(CoopHeroKit.ParseKept(stored)).IsEqual(0x74314858u);
        AssertThat(CoopHeroKit.ParseKept("t:" + System.Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes("0x00000000"))))
            .IsEqual(0u);
        AssertThat(CoopHeroKit.ParseKept("12345")).IsEqual(12345u);
        AssertThat(CoopHeroKit.ParseKept("t:%%%")).IsEqual(0u);
    }

    [TestCase]
    public void KeptPickComesFromTheSavesStore()
    {
        string dir = System.IO.Path.Combine(System.AppContext.BaseDirectory, "refii-kept-pick-" + System.Guid.NewGuid().ToString("N"));
        System.IO.Directory.CreateDirectory(dir);
        try
        {
            string hex(string t) => "t:" + System.Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes(t));
            System.IO.File.WriteAllLines(System.IO.Path.Combine(dir, "refii_player.txt"), new[]
            {
                "# Refii: this save's hero's mod values",
                "equip.melee=" + hex("0x3966741d"),
                "equip.ranged=" + hex("0x74314858"),
                "other.key=7",
            });
            (uint melee, uint ranged) = CoopHeroKit.KeptPick(dir);
            AssertThat(melee).IsEqual(0x3966741Du);
            AssertThat(ranged).IsEqual(0x74314858u);
            AssertThat(CoopHeroKit.KeptPick(System.IO.Path.Combine(dir, "missing")).Melee).IsEqual(0u);
        }
        finally
        {
            System.IO.Directory.Delete(dir, true);
        }
    }
}
