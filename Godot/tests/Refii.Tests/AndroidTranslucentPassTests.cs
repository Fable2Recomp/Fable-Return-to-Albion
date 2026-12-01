using System.Collections.Generic;
using System.Linq;
using GdUnit4;
using Refii.AndroidRuntime;
using Refii.Launcher.Core;
using Refii.Models;
using static GdUnit4.Assertions;

namespace Refii.Tests;

/// <summary>`android_translucent_single_pass` (Engine_TranslucentPass): which translucent surfaces draw one pass.</summary>
[TestSuite]
public sealed class AndroidTranslucentPassTests
{
    /// <summary>Off unless the configuration turns it on.</summary>
    [TestCase]
    public void OffByDefault()
    {
        AssertThat(Engine_TranslucentPass.Wanted(new Dictionary<string, string>())).IsFalse();
        AssertThat(Engine_TranslucentPass.Wanted(new Dictionary<string, string> { [Engine_TranslucentPass.Key] = "true" })).IsTrue();
        AssertThat(Engine_TranslucentPass.Wanted(new Dictionary<string, string> { [Engine_TranslucentPass.Key] = "false" })).IsFalse();
    }

    /// <summary>Only a translucent surface of a model with skinned parts, and only with the key on.</summary>
    [TestCase]
    public void OnlyCharactersTranslucentSurfaces()
    {
        AssertThat(Engine_TranslucentPass.Decide(on: true, translucent: true, skinnedParts: 4)).IsTrue();
        AssertThat(Engine_TranslucentPass.Decide(on: false, translucent: true, skinnedParts: 4)).IsFalse();
        AssertThat(Engine_TranslucentPass.Decide(on: true, translucent: false, skinnedParts: 4)).IsFalse();
        // World glass: a rigid model keeps both passes.
        AssertThat(Engine_TranslucentPass.Decide(on: true, translucent: true, skinnedParts: 0)).IsFalse();
    }

    /// <summary>Off, the shared material keys are as they were; on, a body's and the world's copy of one record differ.</summary>
    [TestCase]
    public void KeyPartSeparatesBodiesFromTheWorldOnlyWhenOn()
    {
        AssertThat(Engine_TranslucentPass.KeyPart(false, 4)).IsEqual(string.Empty);
        AssertThat(Engine_TranslucentPass.KeyPart(false, 0)).IsEqual(string.Empty);
        AssertThat(Engine_TranslucentPass.KeyPart(true, 4)).IsNotEqual(Engine_TranslucentPass.KeyPart(true, 0));
        AssertThat(Engine_TranslucentPass.KeyPart(true, 0)).IsNotEqual(string.Empty);
    }

    /// <summary>Unset nothing changes, whatever the model.</summary>
    [TestCase]
    public void TheDesktopKeepsBothPasses()
    {
        if (Refii.Core.Engine_Platform.IsAndroid)
        {
            return;
        }

        var body = new MdlInfo { SkinnedCount = 3 };
        AssertThat(Engine_TranslucentPass.SinglePass(true, body)).IsFalse();
        AssertThat(Engine_TranslucentPass.KeyPart(body)).IsEqual(string.Empty);
    }

    /// <summary>The pass that stays, the two-sided standard shader, has lite builds to map to.</summary>
    [TestCase]
    public void TheRemainingPassHasLiteBuilds() =>
        AssertThat(Engine_ShaderVariant.AllVariantPaths.Any(path =>
            Engine_ShaderVariant.FullPathOf(path) == Engine_ShaderFamily.StandardPath)).IsTrue();

    /// <summary>A launcher row, off by default, with a player name.</summary>
    [TestCase]
    public void RegisteredOffWithAPhoneName()
    {
        RuntimeCVarDefinition row = RuntimeCVarSet.All.First(d => d.Name == Engine_TranslucentPass.Key);
        AssertThat(row.DefaultValue).IsEqual("false");
        SettingMetadata.CapabilitiesOverride = SettingMetadata.MobilePhone;
        try
        {
            AssertThat(SettingMetadata.Label(Engine_TranslucentPass.Key)).IsNotNull();
        }
        finally { SettingMetadata.CapabilitiesOverride = null; }
    }
}
