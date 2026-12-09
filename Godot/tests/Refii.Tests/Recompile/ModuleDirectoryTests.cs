using System.IO;
using GdUnit4;
using Refii.Core;
using Refii.Launcher.Recompile;
using Refii.Recompile;
using static GdUnit4.Assertions;

namespace Refii.Tests.Recompile;

/// <summary>
/// Where the game-code build writes (<see cref="GameCodeBuild.GetModuleDirectory"/>): the module,
/// build-info.json and module-inputs.txt follow <see cref="GameCodeBuild.ModuleRootDirectory"/>
/// when a sealed package sets it, and stay beside the shipped natives in bin/&lt;Folder&gt; when
/// it is unset. The shipped instance folder is read from bin/ either way. Also macOS's
/// available-memory arithmetic over a <c>vm_statistics64</c>.
/// </summary>
[TestSuite]
public sealed class ModuleDirectoryTests
{
    [TestCase]
    public void ASealedPackageWritesTheModuleUnderTheWritableRoot()
    {
        string previousBin = GameCodeBuild.BinDirectory;
        string previousModules = GameCodeBuild.ModuleRootDirectory;
        string shipped = Path.Combine(Refii.Tests.TestTemp.Root, "Resources", "bin");
        string writable = Path.Combine(Refii.Tests.TestTemp.Root, "Application Support", "bin");
        try
        {
            GameCodeBuild.BinDirectory = shipped;
            GameCodeBuild.ModuleRootDirectory = writable;

            string modules = Path.Combine(writable, Engine_Title.Fable2.Folder);
            AssertThat(GameCodeBuild.GetModuleDirectory(Engine_Title.Fable2)).IsEqual(modules);
            AssertThat(Path.GetDirectoryName(GameCodeBuild.GetModulePath(Engine_Title.Fable2))).IsEqual(modules);
            AssertThat(GameCodeBuild.GetBuildInfoPath(Engine_Title.Fable2))
                .IsEqual(Path.Combine(modules, "build-info.json"));
            AssertThat(GameCodeBuild.GetModuleInputsPath(Engine_Title.Fable2))
                .IsEqual(Path.Combine(modules, "module-inputs.txt"));
            AssertThat(GameCodeBuild.GetTitleBinDirectory(Engine_Title.Fable2))
                .IsEqual(Path.Combine(shipped, Engine_Title.Fable2.Folder));
        }
        finally
        {
            GameCodeBuild.BinDirectory = previousBin;
            GameCodeBuild.ModuleRootDirectory = previousModules;
        }
    }

    [TestCase]
    public void AnUnsealedInstallWritesTheModuleBesideTheShippedNatives()
    {
        string previousBin = GameCodeBuild.BinDirectory;
        string previousModules = GameCodeBuild.ModuleRootDirectory;
        string bin = Path.Combine(Refii.Tests.TestTemp.Root, "app", "bin");
        try
        {
            GameCodeBuild.BinDirectory = bin;
            GameCodeBuild.ModuleRootDirectory = string.Empty;

            AssertThat(GameCodeBuild.GetModuleDirectory(Engine_Title.Fable3))
                .IsEqual(GameCodeBuild.GetTitleBinDirectory(Engine_Title.Fable3));
            AssertThat(Path.GetDirectoryName(GameCodeBuild.GetModulePath(Engine_Title.Fable3)))
                .IsEqual(Path.Combine(bin, Engine_Title.Fable3.Folder));
        }
        finally
        {
            GameCodeBuild.BinDirectory = previousBin;
            GameCodeBuild.ModuleRootDirectory = previousModules;
        }
    }

    [TestCase]
    public void MacOSAvailableMemoryIsFreePlusInactivePages()
    {
        var words = new int[38];
        words[0] = 1000;      // free_count, speculative included
        words[1] = 7777;      // active_count: in use, not available
        words[2] = 500;       // inactive_count
        words[3] = 9999;      // wire_count
        words[23] = 300;      // speculative_count: already inside free_count
        AssertThat(CompileScheduler.MacOSAvailableBytes(words, 16384)).IsEqual(1500L * 16384);
        AssertThat(CompileScheduler.MacOSAvailableBytes(new int[10], 16384)).IsEqual(-1L);
    }
}
