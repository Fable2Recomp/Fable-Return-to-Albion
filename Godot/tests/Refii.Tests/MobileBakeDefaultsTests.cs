using GdUnit4;
using Refii.Lighting;
using static GdUnit4.Assertions;

namespace Refii.Tests;

/// <summary>Default lighting bake behavior on memory-constrained mobile hardware.</summary>
[TestSuite]
public sealed class MobileBakeDefaultsTests
{
    /// <summary>Eight-GiB and unknown-memory mobile devices start with on-device baking off.</summary>
    [TestCase]
    public void ConstrainedMobileHardwareDefaultsToOff()
    {
        AssertThat(Engine_BakePolicy.DefaultForHardware(true, 8L << 30)).IsEqual(Engine_BakePolicy.OffValue);
        AssertThat(Engine_BakePolicy.DefaultForHardware(true, 7640612L << 10)).IsEqual(Engine_BakePolicy.OffValue);
        AssertThat(Engine_BakePolicy.DefaultForHardware(true, 0)).IsEqual(Engine_BakePolicy.OffValue);
    }

    /// <summary>Higher-memory mobile hardware and desktop keep the on-demand bake default.</summary>
    [TestCase]
    public void OtherHardwareKeepsTheOnDemandDefault()
    {
        AssertThat(Engine_BakePolicy.DefaultForHardware(true, (8L << 30) + 1)).IsEqual(Engine_BakePolicy.WhilePlayingValue);
        AssertThat(Engine_BakePolicy.DefaultForHardware(false, 4L << 30)).IsEqual(Engine_BakePolicy.WhilePlayingValue);
    }
}
