using System;
using System.IO;
using System.Linq;
using GdUnit4;
using Refii.AndroidRuntime;
using static GdUnit4.Assertions;

namespace Refii.Tests;

/// <summary>
/// The installer's copy releasing memory as it goes (<see cref="AndroidCopyRelief"/>): issue 182, an
/// 8 GB AYN Thor killed for low memory while copying the Fable II ISO.
/// </summary>
[TestSuite]
public sealed class AndroidCopyReliefTests
{
    /// <summary>A release falls due every 64 MiB written, counted from the last one, and not before.</summary>
    [TestCase]
    public void ReleasesFallDueEverySixtyFourMebibytes()
    {
        long every = AndroidCopyRelief.EveryBytes;
        AssertThat(every).IsEqual(64L * 1024 * 1024);
        AssertThat(AndroidCopyRelief.Due(0, 0)).IsFalse();
        AssertThat(AndroidCopyRelief.Due(every - 1, 0)).IsFalse();
        AssertThat(AndroidCopyRelief.Due(every, 0)).IsTrue();
        AssertThat(AndroidCopyRelief.Due(every + every / 2, every)).IsFalse();
        AssertThat(AndroidCopyRelief.Due(3 * every + 1, 2 * every)).IsTrue();
    }

    /// <summary>The 7.84 GB Fable II ISO releases about a hundred and twenty times: often enough to stay flat, few enough to cost nothing.</summary>
    [TestCase]
    public void TheIsoCopyReleasesAboutAHundredAndTwentyTimes()
    {
        const long iso = 7_840_000_000L;
        const long chunk = 1024 * 1024;
        int releases = 0;
        long released = 0;
        for (long written = chunk; written <= iso; written += chunk)
        {
            if (!AndroidCopyRelief.Due(written, released)) continue;
            releases++;
            released = written;
        }

        AssertThat(releases).IsBetween(110, 120);
    }

    /// <summary>
    /// A release leaves the file whole and writable where it was: everything written before it is on
    /// storage, and what follows lands after it. The copy goes on as if nothing happened.
    /// </summary>
    [TestCase]
    public void AReleaseLeavesTheCopyWholeAndWritable()
    {
        string path = Path.Combine(TestTemp.Root, "refii-copy-relief-" + Guid.NewGuid().ToString("N") + ".bin");
        try
        {
            byte[] first = Enumerable.Range(0, 300_000).Select(i => (byte)(i * 7)).ToArray();
            byte[] second = Enumerable.Range(0, 200_000).Select(i => (byte)(i * 13 + 1)).ToArray();
            using (var output = new FileStream(path, FileMode.CreateNew, FileAccess.Write))
            {
                output.Write(first);
                AndroidCopyRelief.Release(output);
                AssertThat(output.Position).IsEqual(first.Length);
                output.Write(second);
                AndroidCopyRelief.Release(output);
            }

            byte[] read = File.ReadAllBytes(path);
            AssertThat(read.Length).IsEqual(first.Length + second.Length);
            AssertThat(read.AsSpan(0, first.Length).SequenceEqual(first)).IsTrue();
            AssertThat(read.AsSpan(first.Length).SequenceEqual(second)).IsTrue();
        }
        finally { File.Delete(path); }
    }

    /// <summary>The installer's document copy releases as it goes, measured from the bytes it has written.</summary>
    [TestCase]
    public void TheInstallerCopyReleasesAsItGoes()
    {
        string source = Source("android/AndroidInstallState.cs");
        int copy = source.IndexOf("internal static void CopyDocument(", StringComparison.Ordinal);
        AssertThat(copy).IsGreater(0);
        string body = source.Substring(copy, 1800);
        AssertThat(body).Contains("if (AndroidCopyRelief.Due(output.Position, released))");
        AssertThat(body).Contains("AndroidCopyRelief.Release(output);");
        AssertThat(body).Contains("released = output.Position;");
    }

    private static string Source(string relative, [System.Runtime.CompilerServices.CallerFilePath] string here = "") =>
        File.ReadAllText(Path.GetFullPath(Path.Combine(Path.GetDirectoryName(here)!, "../../src", relative)));
}
