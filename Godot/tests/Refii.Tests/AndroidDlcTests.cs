using System;
using System.Buffers.Binary;
using System.IO;
using System.Linq;
using System.Threading;
using GdUnit4;
using Refii.AndroidRuntime;
using Refii.Core;
using Refii.Launcher.Core;
using Refii.Launcher.Stfs;
using static GdUnit4.Assertions;

namespace Refii.Tests;

/// <summary>
/// Fable III DLC on a phone (<see cref="AndroidDlc"/>): where packages go, the private copy's limit and
/// cleanup, refusal of files that aren't recognised packages, and keeping installed DLC across a reinstall.
/// </summary>
/// <remarks>A successful install needs a real Marketplace package (the allowlist checks its payload hash),
/// so that path is covered on a device; these tests cover everything around it.</remarks>
[TestSuite]
public class AndroidDlcTests
{
    private const string TraitorsKeep = "CAB9067FA9E0D94A0313576B8DDD09A5091FA5C84D";

    private static string NewTempDir()
    {
        string dir = Path.Combine(TestTemp.Root, "refii_android_dlc_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        return dir;
    }

    /// <summary>A phone install's data folder, as <c>AndroidGameInstaller.Prepare</c> lays it out.</summary>
    private static string GameRoot(string user, string install)
    {
        string root = Path.Combine(user, "phone-installs", install, "game");
        Directory.CreateDirectory(root);
        return root;
    }

    /// <summary>An extracted package as <see cref="DlcPackage.TryInstall"/> leaves it: its folder and its header.</summary>
    private static void PlaceInstalled(string gameRoot, string canonicalId)
    {
        string dlcRoot = AndroidDlc.Root(gameRoot);
        string package = Path.Combine(dlcRoot, canonicalId);
        Directory.CreateDirectory(package);
        File.WriteAllBytes(Path.Combine(package, "content.bnk"), new byte[] { 1, 2, 3 });
        DlcPackage.WriteHeaderFile(dlcRoot, SupportedDlc.FindByCanonicalId(Engine_Title.Fable3, canonicalId)!);
    }

    /// <summary>The start of an STFS package naming Traitor's Keep, without its payload.</summary>
    private static byte[] TraitorsKeepHeaderOnly()
    {
        SupportedDlc.KnownDlc known = SupportedDlc.FindByCanonicalId(Engine_Title.Fable3, TraitorsKeep)!;
        byte[] buf = new byte[0x600];
        "LIVE"u8.CopyTo(buf);
        Convert.FromHexString(known.ContentIdHex).CopyTo(buf, 0x32C);
        BinaryPrimitives.WriteUInt32BigEndian(buf.AsSpan(0x340, 4), 0xAD0Eu);
        BinaryPrimitives.WriteUInt32BigEndian(buf.AsSpan(0x344, 4), StfsPackage.ContentTypeMarketplace);
        BinaryPrimitives.WriteUInt32BigEndian(buf.AsSpan(0x360, 4), Engine_Title.Fable3.TitleId);
        Convert.FromHexString(known.TopHashHex).CopyTo(buf, 0x382);
        return buf;
    }

    [TestCase]
    public void OnlyFable3OffersDlc()
    {
        AssertThat(AndroidDlc.Offered(Engine_Title.Fable3)).IsTrue();
        AssertThat(AndroidDlc.Offered(Engine_Title.Fable2)).IsFalse();
    }

    [TestCase]
    public void TheDlcFolderSitsBesideThePhoneInstallsGameFolder()
    {
        string root = Path.Combine("data", "files", "Fable3", "phone-installs", "install-abc", "game");
        AssertThat(AndroidDlc.Root(root)).IsEqual(Path.Combine("data", "files", "Fable3", "phone-installs", "install-abc", "dlc"));
    }

    [TestCase]
    public void TheCopyLimitIsTheLargestKnownPackage()
    {
        long largest = SupportedDlc.ForTitle(Engine_Title.Fable3).Max(dlc => dlc.ExpectedFileSize);
        AssertThat(AndroidDlc.CopyLimit(Engine_Title.Fable3)).IsEqual((ulong)largest);
        AssertThat(AndroidDlc.CopyLimit(Engine_Title.Fable3)).IsGreater(64UL * 1024 * 1024);
        AssertThat(AndroidDlc.CopyLimit(Engine_Title.Fable2)).IsEqual(0UL);
    }

    /// <summary>Progress names the package, not the private copy, and the count sits before the percentage.</summary>
    [TestCase]
    public void ProgressReadsAsThePackageWithItsCountBeforeThePercentage()
    {
        string copy = AndroidDlc.IncomingPrefix + "d7667f0a7c934ab487abf7f6bbd8dbc6";
        string line = AndroidDlc.ProgressLine("Verifying " + copy, copy, 0.125f);
        AssertString(line).IsEqual("Verifying DLC package: 12%");
        AssertString(AndroidDlc.ProgressLine("Extracting Fable III: Traitor's Keep Quest Pack", copy, 0.5f))
            .IsEqual("Extracting Fable III: Traitor's Keep Quest Pack: 50%");
        AssertString(AndroidDlc.WithCount(line, " 2 of 4")).IsEqual("Verifying DLC package 2 of 4: 12%");
        AssertString(AndroidDlc.WithCount("Extracting Fable III: Traitor's Keep Quest Pack: 50%", " 4 of 4"))
            .IsEqual("Extracting Fable III: Traitor's Keep Quest Pack 4 of 4: 50%");
        AssertString(AndroidDlc.WithCount(line, "")).IsEqual(line);
        AssertString(AndroidDlc.WithCount("Removing", " 1 of 2")).IsEqual("Removing 1 of 2");
    }

    [TestCase]
    public void AFileThatIsntAPackageIsRefusedAndItsCopyDeleted()
    {
        string user = NewTempDir();
        try
        {
            string game = GameRoot(user, "install-a");
            Action install = () => AndroidDlc.Install(Engine_Title.Fable3, game, user,
                target => File.WriteAllBytes(target, new byte[4096]), _ => { }, CancellationToken.None);
            AssertThrown(install).IsInstanceOf<InvalidDataException>();
            AssertThat(Directory.EnumerateFiles(user, AndroidDlc.IncomingPrefix + "*").Any()).IsFalse();
            AssertThat(AndroidDlc.Installed(Engine_Title.Fable3, game).Count).IsEqual(0);
        }
        finally
        {
            Directory.Delete(user, true);
        }
    }

    [TestCase]
    public void AKnownPackageWithoutItsPayloadIsRefusedAndNothingIsLeft()
    {
        string user = NewTempDir();
        try
        {
            string game = GameRoot(user, "install-a");
            string message = string.Empty;
            try
            {
                AndroidDlc.Install(Engine_Title.Fable3, game, user,
                    target => File.WriteAllBytes(target, TraitorsKeepHeaderOnly()), _ => { }, CancellationToken.None);
            }
            catch (InvalidDataException error)
            {
                message = error.Message;
            }

            // Recognised as Traitor's Keep, then refused on its size: the allowlist's full check ran.
            AssertThat(message).Contains("Traitor's Keep");
            AssertThat(message).Contains("unexpected size");
            AssertThat(Directory.EnumerateFiles(user, AndroidDlc.IncomingPrefix + "*").Any()).IsFalse();
            string dlcRoot = AndroidDlc.Root(game);
            AssertThat(Directory.Exists(dlcRoot) && Directory.EnumerateDirectories(dlcRoot).Any()).IsFalse();
        }
        finally
        {
            Directory.Delete(user, true);
        }
    }

    [TestCase]
    public void AFailedCopyLeavesNoTemporaryFile()
    {
        string user = NewTempDir();
        try
        {
            string game = GameRoot(user, "install-a");
            Action install = () => AndroidDlc.Install(Engine_Title.Fable3, game, user, target =>
            {
                File.WriteAllBytes(target, new byte[16]);
                throw new IOException("The picked file ended early");
            }, _ => { }, CancellationToken.None);
            AssertThrown(install).IsInstanceOf<IOException>();
            AssertThat(Directory.EnumerateFiles(user, AndroidDlc.IncomingPrefix + "*").Any()).IsFalse();
        }
        finally
        {
            Directory.Delete(user, true);
        }
    }

    [TestCase]
    public void LeftoverCopiesAreCleanedUpAndNothingElse()
    {
        string user = NewTempDir();
        try
        {
            File.WriteAllBytes(Path.Combine(user, AndroidDlc.IncomingPrefix + "1"), new byte[8]);
            File.WriteAllBytes(Path.Combine(user, AndroidDlc.IncomingPrefix + "2"), new byte[8]);
            File.WriteAllText(Path.Combine(user, "phone-installer-state.json"), "{}");
            AssertThat(AndroidDlc.CleanupIncoming(user)).IsEqual(2);
            AssertThat(File.Exists(Path.Combine(user, "phone-installer-state.json"))).IsTrue();
            AssertThat(AndroidDlc.CleanupIncoming(Path.Combine(user, "missing"))).IsEqual(0);
        }
        finally
        {
            Directory.Delete(user, true);
        }
    }

    [TestCase]
    public void CarryOverLeavesEverythingAloneWhenThereIsNothingToMove()
    {
        string user = NewTempDir();
        try
        {
            string oldGame = GameRoot(user, "install-old"), newGame = GameRoot(user, "install-new");
            AssertThat(AndroidDlc.CarryOver(null, newGame)).IsFalse();
            AssertThat(AndroidDlc.CarryOver(oldGame, newGame)).IsFalse();  // no DLC yet
            PlaceInstalled(oldGame, TraitorsKeep);
            AssertThat(AndroidDlc.CarryOver(oldGame, oldGame)).IsFalse();  // same install
            PlaceInstalled(newGame, TraitorsKeep);
            AssertThat(AndroidDlc.CarryOver(oldGame, newGame)).IsFalse();  // the new install has its own
            AssertThat(Directory.Exists(AndroidDlc.Root(oldGame))).IsTrue();
        }
        finally
        {
            Directory.Delete(user, true);
        }
    }

    /// <summary>
    /// DLC added to a fresh install before its first Play stays as it is, and the replaced install's other
    /// packages join it with their headers.
    /// </summary>
    [TestCase]
    public void CarryOverMergesIntoAnInstallThatAlreadyHasDlc()
    {
        const string DogBreeds = "23FFEE6BF75389EE3CFC645BB6234ECA1FC76A6D4D";
        string user = NewTempDir();
        try
        {
            string oldGame = GameRoot(user, "install-old"), newGame = GameRoot(user, "install-new");
            PlaceInstalled(oldGame, TraitorsKeep);
            PlaceInstalled(oldGame, DogBreeds);
            PlaceInstalled(newGame, DogBreeds);
            string newDogBreeds = Path.Combine(AndroidDlc.Root(newGame), DogBreeds, "content.bnk");
            File.WriteAllBytes(newDogBreeds, new byte[] { 9 });
            Directory.CreateDirectory(Path.Combine(AndroidDlc.Root(oldGame), DlcPackage.StagingPrefix + "unfinished"));

            AssertThat(AndroidDlc.CarryOver(oldGame, newGame)).IsTrue();

            var after = AndroidDlc.Installed(Engine_Title.Fable3, newGame).Select(dlc => dlc.CanonicalId).ToArray();
            AssertThat(after).ContainsExactlyInAnyOrder(TraitorsKeep, DogBreeds);
            AssertThat(File.ReadAllBytes(newDogBreeds)).ContainsExactly(new byte[] { 9 });  // the new install's own copy kept
            AssertThat(File.Exists(Path.Combine(AndroidDlc.Root(newGame), DlcPackage.HeadersDirectoryName, TraitorsKeep + ".header"))).IsTrue();
            AssertThat(Directory.Exists(Path.Combine(AndroidDlc.Root(newGame), DlcPackage.StagingPrefix + "unfinished"))).IsFalse();
            AssertThat(AndroidDlc.CarryOver(oldGame, newGame)).IsFalse();  // nothing left to move
        }
        finally
        {
            Directory.Delete(user, true);
        }
    }

    /// <summary>
    /// The lifecycle the Install tab drives: a package installed for one install is listed, survives a
    /// reinstall that replaces the install folder (carried over before the old folder is pruned), and is
    /// removed with its header.
    /// </summary>
    [TestCase]
    public void InstalledDlcSurvivesAReinstallAndCanBeRemoved()
    {
        string user = NewTempDir();
        try
        {
            string oldGame = GameRoot(user, "install-old");
            PlaceInstalled(oldGame, TraitorsKeep);
            var before = AndroidDlc.Installed(Engine_Title.Fable3, oldGame);
            AssertThat(before.Count).IsEqual(1);
            AssertThat(before[0].IsKnown).IsTrue();
            AssertThat(before[0].DisplayName).IsEqual("Fable III: Traitor's Keep Quest Pack");

            string newGame = GameRoot(user, "install-new");
            AssertThat(AndroidDlc.CarryOver(oldGame, newGame)).IsTrue();
            AssertThat(Directory.Exists(AndroidDlc.Root(oldGame))).IsFalse();
            var after = AndroidDlc.Installed(Engine_Title.Fable3, newGame);
            AssertThat(after.Count).IsEqual(1);
            AssertThat(after[0].CanonicalId).IsEqual(TraitorsKeep);
            string header = Path.Combine(AndroidDlc.Root(newGame), DlcPackage.HeadersDirectoryName, TraitorsKeep + ".header");
            AssertThat(File.Exists(header)).IsTrue();
            AssertThat(new FileInfo(header).Length).IsEqual(DlcPackage.TotalHeaderFileSize);

            AssertThat(AndroidDlc.Remove(newGame, TraitorsKeep, out string error)).IsTrue();
            AssertThat(error).IsEmpty();
            AssertThat(AndroidDlc.Installed(Engine_Title.Fable3, newGame).Count).IsEqual(0);
            AssertThat(File.Exists(header)).IsFalse();
        }
        finally
        {
            Directory.Delete(user, true);
        }
    }
}
