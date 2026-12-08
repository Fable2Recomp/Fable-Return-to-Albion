using System;
using System.IO;
using System.Security.Cryptography;
using GdUnit4;
using Refii.AndroidRuntime;
using static GdUnit4.Assertions;

namespace Refii.Tests;

/// <summary>
/// The phone's update (AndroidSelfUpdate): the installed APK is told by its hash, taken once per
/// install; a download is the published build only at its stated size and digest; and every
/// install status reads as the player needs it.
/// </summary>
[TestSuite]
public sealed class AndroidSelfUpdateTests
{
    private static string Scratch()
    {
        string root = Path.Combine(Refii.Tests.TestTemp.Root, "refii-android-update-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        return root;
    }

    private static string Hex(byte[] data) => Convert.ToHexString(SHA256.HashData(data)).ToLowerInvariant();

    [TestCase]
    public void TheInstalledApkIsHashedOncePerInstall()
    {
        string root = Scratch();
        try
        {
            string apk = Path.Combine(root, "base.apk"), cache = Path.Combine(root, "hash.txt");
            byte[] first = { 1, 2, 3, 4 };
            File.WriteAllBytes(apk, first);
            AssertThat(AndroidSelfUpdate.CachedSha256(apk, cache)).IsEqual(Hex(first));

            // A cache for this size and time is believed without reading the APK again.
            string key = File.ReadAllText(cache)[..^64];
            File.WriteAllText(cache, key + new string('a', 64));
            AssertThat(AndroidSelfUpdate.CachedSha256(apk, cache)).IsEqual(new string('a', 64));

            // A new install is another file: hashed again.
            byte[] second = { 9, 9, 9, 9, 9 };
            File.WriteAllBytes(apk, second);
            AssertThat(AndroidSelfUpdate.CachedSha256(apk, cache)).IsEqual(Hex(second));
            AssertThat(AndroidSelfUpdate.CachedSha256(Path.Combine(root, "missing.apk"), cache)).IsNull();
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [TestCase]
    public void ADownloadIsTheBuildOnlyAtItsStatedSizeAndDigest()
    {
        string root = Scratch();
        try
        {
            string file = Path.Combine(root, "update.apk");
            byte[] apk = { 5, 6, 7, 8 };
            File.WriteAllBytes(file, apk);
            AssertThat(AndroidSelfUpdate.VerifyDownload(file, apk.Length, Hex(apk))).IsEqual(string.Empty);
            AssertThat(File.Exists(file)).IsTrue();

            AssertThat(AndroidSelfUpdate.VerifyDownload(file, apk.Length + 1, Hex(apk))).Contains("ended early");
            AssertThat(File.Exists(file)).IsFalse();

            File.WriteAllBytes(file, apk);
            AssertThat(AndroidSelfUpdate.VerifyDownload(file, apk.Length, new string('0', 64))).Contains("does not match");
            AssertThat(File.Exists(file)).IsFalse();
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [TestCase]
    public void EveryInstallStatusReadsForThePlayer()
    {
        AssertThat(AndroidSelfUpdate.DescribeStatus("confirm").Finished).IsFalse();
        AssertThat(AndroidSelfUpdate.DescribeStatus("copying").Stage).IsNotEmpty();
        (bool finished, _, string error) = AndroidSelfUpdate.DescribeStatus("installed");
        AssertThat(finished).IsTrue();
        AssertThat(error).IsEmpty();
        AssertThat(AndroidSelfUpdate.DescribeStatus("aborted").Error).Contains("cancelled");
        AssertThat(AndroidSelfUpdate.DescribeStatus("incompatible").Error).Contains("Export your saves");
        AssertThat(AndroidSelfUpdate.DescribeStatus("storage").Error).Contains("space");
        AssertThat(AndroidSelfUpdate.DescribeStatus("failed:-1:disk").Error).EndsWith("-1:disk");
    }

    [TestCase]
    public void TheUpdaterNeverUsesDotNetHttp()
    {
        // NativeAOT on the phone has no TLS library for HttpClient (docs/android.md).
        string source = RepoSourceHelper.ReadGodotFile("src/android/AndroidSelfUpdate.cs");
        AssertThat(source).NotContains("HttpClient");
        AssertThat(source).NotContains("System.Net.Http");
    }
}
