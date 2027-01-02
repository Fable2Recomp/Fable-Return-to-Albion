using System;
using System.Diagnostics;
using GdUnit4;
using Refii.Launcher.Recompile;
using static GdUnit4.Assertions;

namespace Refii.Tests.Recompile;

/// <summary>What <see cref="BuildControl"/> does to the compiler processes put under it.</summary>
[TestSuite]
public sealed class BuildControlTests
{
    /// <summary>A build that leaves the PC usable runs its compilers below normal priority; one on all cores does not.</summary>
    [TestCase(true, ProcessPriorityClass.BelowNormal)]
    [TestCase(false, ProcessPriorityClass.Normal)]
    public void CompilersRunAtTheChosenPriority(bool belowNormal, ProcessPriorityClass expected)
    {
        using var control = new BuildControl();
        using var process = new Process { StartInfo = Waiting() };
        process.Start();
        try
        {
            control.Attach(process, belowNormal);
            process.Refresh();
            AssertThat(process.PriorityClass).IsEqual(expected);
        }
        finally
        {
            control.Detach(process);
            process.Kill(entireProcessTree: true);
        }
    }

    private static ProcessStartInfo Waiting()
    {
        var info = OperatingSystem.IsWindows()
            ? new ProcessStartInfo("ping", "-n 30 127.0.0.1")
            : new ProcessStartInfo("sleep", "30");
        info.UseShellExecute = false;
        info.CreateNoWindow = true;
        info.RedirectStandardOutput = true;
        return info;
    }
}
