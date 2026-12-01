using System.Collections.Generic;
using System.Threading.Tasks;
using Godot;
using GdUnit4;
using Refii.Textures;
using static GdUnit4.Assertions;

namespace Refii.Tests;

/// <summary>Verifies device-policy selection and immutable worker use without native Godot bindings.</summary>
[TestSuite]
public sealed class AndroidTextureUploadPolicyTests
{
    /// <summary>Disabled or desktop BC policies retain all source formats without consulting a renderer.</summary>
    [TestCase]
    public void DesktopDoesNotQueryOrChangeImageStorage()
    {
        int queries = 0;
        var policy = Engine_TextureFormatPolicy.Capture(false, _ => { queries++; return false; });
        foreach (Image.Format format in new[] { Image.Format.Dxt1, Image.Format.Dxt3,
            Image.Format.Dxt5, Image.Format.RgtcR, Image.Format.RgtcRg, Image.Format.Rgb8 })
            AssertThat(policy.Target(format)).IsEqual(format);
        AssertThat(queries).IsEqual(0);
    }

    /// <summary>Only a large normal map the GPU cannot sample, with a chain to fall back on, gives up its top level.</summary>
    [TestCase]
    public void OnlyLargeExpandedNormalMapsDropTheirTopMip()
    {
        int edge = Engine_TextureFormatPolicy.ReducedNormalMapMinimumEdge;
        var low = Engine_TextureFormatPolicy.Capture(true, _ => false, reduceNormalMaps: true);
        AssertThat(low.DropsTopMip(Image.Format.RgtcRg, edge, edge, true)).IsTrue();
        AssertThat(low.DropsTopMip(Image.Format.RgtcRg, edge, edge / 2, true)).IsFalse();
        AssertThat(low.DropsTopMip(Image.Format.RgtcRg, edge, edge, false)).IsFalse();
        AssertThat(low.DropsTopMip(Image.Format.Dxt5, edge, edge, true)).IsFalse();
        int colour = Engine_TextureFormatPolicy.ReducedColorMapMinimumEdge;
        AssertThat(low.DropsTopMip(Image.Format.Dxt5, colour, colour, true)).IsTrue();
        AssertThat(low.DropsTopMip(Image.Format.Dxt1, colour, colour, true)).IsTrue();
        AssertThat(low.DropsTopMip(Image.Format.Dxt1, colour, colour, false)).IsFalse();
        AssertThat(low.DropsTopMip(Image.Format.Dxt3, colour, colour, true)).IsFalse();
        var withBc5 = Engine_TextureFormatPolicy.Capture(true, _ => true, reduceNormalMaps: true);
        AssertThat(withBc5.DropsTopMip(Image.Format.RgtcRg, edge, edge, true)).IsFalse();
        var plenty = Engine_TextureFormatPolicy.Capture(true, _ => false);
        AssertThat(plenty.DropsTopMip(Image.Format.RgtcRg, edge, edge, true)).IsFalse();
        var desktop = Engine_TextureFormatPolicy.Capture(false, _ => false, reduceNormalMaps: true);
        AssertThat(desktop.DropsTopMip(Image.Format.RgtcRg, edge, edge, true)).IsFalse();
    }

    /// <summary>MemTotal reads as kB, and a missing or malformed one as nothing.</summary>
    [TestCase]
    public void TotalMemoryReadsFromMeminfo()
    {
        AssertThat(Refii.Core.Engine_MemoryTier.MemTotalKilobytes("MemFree: 12 kB\nMemTotal:     5593256 kB\n")).IsEqual(5593256L);
        AssertThat(Refii.Core.Engine_MemoryTier.MemTotalKilobytes("MemTotal: lots\n")).IsEqual(0L);
        AssertThat(Refii.Core.Engine_MemoryTier.MemTotalKilobytes("MemFree: 12 kB\n")).IsEqual(0L);
    }

    /// <summary>Each unsupported BC family uses precisely the renderer's color/channel fallback.</summary>
    [TestCase]
    public void UnsupportedFormatsMatchGodotFallbackChannels()
    {
        var policy = Engine_TextureFormatPolicy.Capture(true, _ => false);
        AssertThat(policy.Target(Image.Format.Dxt1)).IsEqual(Image.Format.Rgba8);
        AssertThat(policy.Target(Image.Format.Dxt3)).IsEqual(Image.Format.Rgba8);
        AssertThat(policy.Target(Image.Format.Dxt5)).IsEqual(Image.Format.Rgba8);
        AssertThat(policy.Target(Image.Format.RgtcR)).IsEqual(Image.Format.R8);
        AssertThat(policy.Target(Image.Format.RgtcRg)).IsEqual(Image.Format.Rg8);
        AssertThat(policy.Target(Image.Format.Rgb8)).IsEqual(Image.Format.Rgba8);
        foreach (Image.Format format in new[] { Image.Format.R8, Image.Format.Rg8,
            Image.Format.Rgba8, Image.Format.Rf, Image.Format.Rgbah })
            AssertThat(policy.Target(format)).IsEqual(format);
    }

    /// <summary>Partial GPU support preserves compressed families independently of unsupported ones.</summary>
    [TestCase]
    public void SupportedCompressedFormatsArePreservedIndividually()
    {
        var policy = Engine_TextureFormatPolicy.Capture(true, format =>
            format is RenderingDevice.DataFormat.Bc1RgbUnormBlock or
                RenderingDevice.DataFormat.Bc5UnormBlock or RenderingDevice.DataFormat.R8G8B8Unorm);
        AssertThat(policy.Target(Image.Format.Dxt1)).IsEqual(Image.Format.Dxt1);
        AssertThat(policy.Target(Image.Format.RgtcRg)).IsEqual(Image.Format.RgtcRg);
        AssertThat(policy.Target(Image.Format.Rgb8)).IsEqual(Image.Format.Rgb8);
        AssertThat(policy.Target(Image.Format.Dxt5)).IsEqual(Image.Format.Rgba8);
        AssertThat(policy.Target(Image.Format.RgtcR)).IsEqual(Image.Format.R8);
    }

    /// <summary>Worker and layered decisions reuse the captured snapshot without further device calls.</summary>
    [TestCase]
    public void SnapshotSurvivesParallelWorkersAndUniformArraySlices()
    {
        var queried = new HashSet<RenderingDevice.DataFormat>();
        var policy = Engine_TextureFormatPolicy.Capture(true, format => { queried.Add(format); return false; });
        AssertThat(queried.Count).IsEqual(7);
        var targets = new Image.Format[32];
        Parallel.For(0, targets.Length, slice =>
        {
            for (int use = 0; use < 100; use++) targets[slice] = policy.Target(Image.Format.RgtcRg);
        });
        foreach (Image.Format target in targets) AssertThat(target).IsEqual(Image.Format.Rg8);
        AssertThat(queried.Count).IsEqual(7);
    }

    [TestCase]
    public void CapabilityProbeOnlyRunsOnMobileRendererOrArmOutsideTestHost()
    {
        AssertThat(Engine_TexturePrepare.ShouldProbeDeviceCapabilities(
            isTestHost: true, isMobileRenderer: true, System.Runtime.InteropServices.Architecture.Arm64)).IsFalse();
        AssertThat(Engine_TexturePrepare.ShouldProbeDeviceCapabilities(
            isTestHost: false, isMobileRenderer: false, System.Runtime.InteropServices.Architecture.X64)).IsFalse();
        AssertThat(Engine_TexturePrepare.ShouldProbeDeviceCapabilities(
            isTestHost: false, isMobileRenderer: true, System.Runtime.InteropServices.Architecture.X64)).IsTrue();
        AssertThat(Engine_TexturePrepare.ShouldProbeDeviceCapabilities(
            isTestHost: false, isMobileRenderer: false, System.Runtime.InteropServices.Architecture.Arm64)).IsTrue();
    }

    [TestCase]
    public void RequiresPreparationReflectsSupportedFormats()
    {
        var desktopDefault = Engine_TextureFormatPolicy.Capture(false, _ => false);
        AssertThat(desktopDefault.RequiresPreparation).IsFalse();
        AssertThat(desktopDefault.RequiresBcPreparation).IsFalse();

        var allSupported = Engine_TextureFormatPolicy.Capture(true, _ => true);
        AssertThat(allSupported.RequiresPreparation).IsFalse();
        AssertThat(allSupported.RequiresBcPreparation).IsFalse();

        var noRgb8Only = new Engine_TextureFormatPolicy(true, Bc1: true, Bc2: true, Bc3: true, Bc4: true, Bc5: true, Rgb8: false);
        AssertThat(noRgb8Only.RequiresPreparation).IsTrue();
        AssertThat(noRgb8Only.RequiresBcPreparation).IsFalse();

        var mobileNoBc5 = new Engine_TextureFormatPolicy(true, Bc1: true, Bc2: true, Bc3: true, Bc4: true, Bc5: false, Rgb8: true);
        AssertThat(mobileNoBc5.RequiresPreparation).IsTrue();
        AssertThat(mobileNoBc5.RequiresBcPreparation).IsTrue();
    }
}
