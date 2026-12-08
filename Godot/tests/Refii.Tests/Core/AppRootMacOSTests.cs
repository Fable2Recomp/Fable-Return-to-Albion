namespace Refii.Tests.Core;

using System;
using System.IO;
using GdUnit4;
using static GdUnit4.Assertions;
using Refii.Core;

/// <summary>
/// The exported macOS app's two roots: the shipped files are read from the bundle's
/// Contents/Resources beside Contents/MacOS, the writable root is the user-data directory, and an
/// unsealed install (every other platform, the editor, this test host) keeps one root for both,
/// so the module is still written beside the shipped natives.
/// </summary>
[TestSuite]
public class AppRootMacOSTests
{
    [TestCase]
    public void TheShippedRootIsTheBundleResourcesBesideTheExecutable()
    {
        string bundle = Path.Combine(Refii.Tests.TestTemp.Root, "Fable Return to Albion.app");
        string executable = Path.Combine(bundle, "Contents", "MacOS", "Fable Return to Albion");

        AssertThat(Engine_AppRoot.MacOSBundleResources(executable))
            .IsEqual(Path.GetFullPath(Path.Combine(bundle, "Contents", "Resources")));
    }

    [TestCase]
    public void TheWritableRootIsTheUserDataDirectoryNormalized()
    {
        string user = Path.Combine(Refii.Tests.TestTemp.Root, "Application Support", "Fable Return to Albion");

        AssertThat(Engine_AppRoot.MacOSUserRoot(user + Path.DirectorySeparatorChar))
            .IsEqual(Path.GetFullPath(user));
        AssertThrown(() => Engine_AppRoot.MacOSUserRoot(" ")).IsInstanceOf<ArgumentException>();
    }

    [TestCase]
    public void AnUnsealedInstallWritesTheModuleBesideTheShippedNatives()
    {
        AssertThat(Engine_AppRoot.HasSeparateShippedRoot).IsFalse();
        AssertThat(Engine_AppRoot.ShippedRoot).IsEqual(Engine_AppRoot.Path);
        AssertThat(Engine_AppRoot.ModuleBinDirectory).IsEqual(Engine_AppRoot.BinDirectory);
        AssertThat(Engine_Title.Fable2.ModuleDirectory).IsEqual(Engine_Title.Fable2.BinDirectory);
        AssertThat(Engine_Title.Fable3.ModuleDirectory).IsEqual(Engine_Title.Fable3.BinDirectory);
    }
}
