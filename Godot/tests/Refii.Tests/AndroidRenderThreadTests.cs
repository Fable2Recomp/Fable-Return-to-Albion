using GdUnit4;
using Refii.AndroidRuntime;
using Refii.Launcher.Core;
using System.Collections.Generic;
using System.Linq;
using static GdUnit4.Assertions;

namespace Refii.Tests;

/// <summary>refii.toml's android_render_thread mirrored into the project-settings override, without Godot.</summary>
[TestSuite]
public sealed class AndroidRenderThreadTests
{
    /// <summary>Lossless separate render thread defaults on unless explicitly turned off, and is not owned by presets.</summary>
    [TestCase]
    public void OnUnlessTheTomlSaysFalse()
    {
        AssertThat(AndroidRenderThread.Configured(new Dictionary<string, string>())).IsTrue();
        AssertThat(AndroidRenderThread.Configured(new Dictionary<string, string> { ["android_render_thread"] = "false" })).IsFalse();
        AssertThat(AndroidRenderThread.Configured(new Dictionary<string, string> { ["android_render_thread"] = "true" })).IsTrue();
        AssertThat(AndroidRenderThread.Configured(new Dictionary<string, string> { ["android_render_thread"] = "\"true\"" })).IsTrue();
        // The desktop key is ignored by AndroidRenderThread.
        AssertThat(AndroidRenderThread.Configured(new Dictionary<string, string> { ["render_thread"] = "false" })).IsTrue();
    }

    /// <summary>Presets leave the lossless render-thread flag out so the CVar default governs it across the board.</summary>
    [TestCase]
    public void PresetsOmitLosslessRenderThreadFlag()
    {
        AssertThat(RuntimeCVarSet.All.First(d => d.Name == AndroidRenderThread.Key).DefaultValue).IsEqual("true");
        foreach (string preset in GraphicsPresets.Order)
        {
            AssertThat(GraphicsPresets.Values(preset, SettingMetadata.MobilePhone)!.ContainsKey(AndroidRenderThread.Key)).IsFalse();
            AssertThat(GraphicsPresets.Values(preset, SettingMetadata.DesktopForwardPlus)!.ContainsKey(AndroidRenderThread.Key)).IsFalse();
        }
    }

    /// <summary>
    /// The package renders on its own thread before any override exists, so a fresh install's first launch
    /// is as fast as every later one, and the desktop default is left alone.
    /// </summary>
    [TestCase]
    public void AFreshInstallStartsOnTheSeparateThread()
    {
        string project = Source("../project.godot").Replace("\r\n", "\n");
        string rendering = project[project.IndexOf("[rendering]\n", System.StringComparison.Ordinal)..];
        AssertThat(rendering).Contains("\ndriver/threads/thread_model.android=2\n");
        AssertThat(project).NotContains("driver/threads/thread_model=");
        AssertThat(Source("android/AndroidRenderThread.cs")).Contains("ProjectSettings.GetSettingWithOverride(");
    }

    /// <summary>No file states the setting either way: a missing line would mean the packaged default, on.</summary>
    [TestCase]
    public void AnEmptyOverrideGainsOnlyTheThreadModel()
    {
        AssertThat(AndroidRenderThread.Rewrite(null, false))
            .IsEqual("[rendering]\n\ndriver/threads/thread_model.android=1\n");
        AssertThat(AndroidRenderThread.Rewrite(null, true))
            .IsEqual("[rendering]\n\ndriver/threads/thread_model.android=2\n");
    }

    /// <summary>Off is stated over the plain key an earlier version wrote, which the package outranks.</summary>
    [TestCase]
    public void OffReplacesTheEarlierPlainKey()
    {
        AssertThat(AndroidRenderThread.Rewrite("[rendering]\n\ndriver/threads/thread_model=2\n", false))
            .IsEqual("[rendering]\n\ndriver/threads/thread_model.android=1\n");
    }

    /// <summary>A hand-written thread model is replaced and every other key is kept.</summary>
    [TestCase]
    public void OtherKeysAreKeptAndAHandWrittenModelReplaced()
    {
        const string existing = "[rendering]\r\n\r\ndriver/depth_prepass/enable=false\r\ndriver/threads/thread_model = 1\r\n";
        AssertThat(AndroidRenderThread.Rewrite(existing, true))
            .IsEqual("[rendering]\n\ndriver/depth_prepass/enable=false\ndriver/threads/thread_model.android=2\n");
        AssertThat(AndroidRenderThread.Rewrite(existing, false))
            .IsEqual("[rendering]\n\ndriver/depth_prepass/enable=false\ndriver/threads/thread_model.android=1\n");
    }

    /// <summary>The same key in another section is not the thread model.</summary>
    [TestCase]
    public void OnlyTheRenderingSectionsKeyIsTouched()
    {
        const string existing = "[display]\n\ndriver/threads/thread_model=7\n";
        AssertThat(AndroidRenderThread.Rewrite(existing, false))
            .IsEqual("[display]\n\ndriver/threads/thread_model=7\n\n[rendering]\n\ndriver/threads/thread_model.android=1\n");
        AssertThat(AndroidRenderThread.Rewrite(existing, true))
            .IsEqual("[display]\n\ndriver/threads/thread_model=7\n\n[rendering]\n\ndriver/threads/thread_model.android=2\n");
    }

    /// <summary>A file already as wanted comes back unchanged, so nothing is rewritten each launch.</summary>
    [TestCase]
    public void AStatedFileIsStable()
    {
        string once = AndroidRenderThread.Rewrite(null, true)!;
        AssertThat(AndroidRenderThread.Rewrite(once, true)).IsEqual(once);
        string kept = AndroidRenderThread.Rewrite("[rendering]\n\ndriver/depth_prepass/enable=false\n", true)!;
        AssertThat(kept).IsEqual("[rendering]\n\ndriver/depth_prepass/enable=false\ndriver/threads/thread_model.android=2\n");
        AssertThat(AndroidRenderThread.Rewrite(kept, true)).IsEqual(kept);
    }

    /// <summary>A bare section gets the key after its blank line, and repeats collapse into one.</summary>
    [TestCase]
    public void ABareSectionAndRepeats()
    {
        AssertThat(AndroidRenderThread.Rewrite("[rendering]\n", true))
            .IsEqual("[rendering]\n\ndriver/threads/thread_model.android=2\n");
        AssertThat(AndroidRenderThread.Rewrite("[rendering]\ndriver/threads/thread_model=1\ndriver/threads/thread_model=2\n", true))
            .IsEqual("[rendering]\ndriver/threads/thread_model.android=2\n");
    }

    private static string Source(string relative, [System.Runtime.CompilerServices.CallerFilePath] string here = "") =>
        System.IO.File.ReadAllText(System.IO.Path.GetFullPath(
            System.IO.Path.Combine(System.IO.Path.GetDirectoryName(here)!, "../../src", relative)));
}
