using GdUnit4;
using Refii.Entities;
using static GdUnit4.Assertions;

namespace Refii.Tests;

/// <summary>Each mount source names its own composed exit, so a run log tells them apart.</summary>
[TestSuite]
public sealed class Engine_EntityAttachmentsExitTests
{
    [TestCase]
    public void EveryMountSourceHasItsOwnExit()
    {
        AssertThat(Engine_EntityAttachments.ComposedExit(Engine_EntityAttachments.MountGmdBone))
            .IsEqual(Engine_EntityAttachments.ExitComposedGmdBone);
        AssertThat(Engine_EntityAttachments.ComposedExit(Engine_EntityAttachments.MountGmdRoot))
            .IsEqual(Engine_EntityAttachments.ExitComposedGmdRoot);
        AssertThat(Engine_EntityAttachments.ComposedExit(Engine_EntityAttachments.MountGmdFocal))
            .IsEqual(Engine_EntityAttachments.ExitComposedGmdFocal);
        AssertThat(Engine_EntityAttachments.ComposedExit(Engine_EntityAttachments.MountLevelFx))
            .IsEqual(Engine_EntityAttachments.ExitComposedLevelFx);
        AssertThat(Engine_EntityAttachments.ComposedExit(Engine_EntityAttachments.MountFocalName))
            .IsEqual(Engine_EntityAttachments.ExitComposedFocalName);
        AssertThat(Engine_EntityAttachments.ComposedExit(Engine_EntityAttachments.MountIdentity))
            .IsEqual(Engine_EntityAttachments.ExitComposedIdentity);

        // Never resolved reads as the guest's own last fallback, the identity.
        AssertThat(Engine_EntityAttachments.ComposedExit(string.Empty))
            .IsEqual(Engine_EntityAttachments.ExitComposedIdentity);
    }

    [TestCase]
    public void ExitLinesAreCappedPerMountNotPerRecord()
    {
        var budget = new Engine_EntityAttachments.ExitReportBudget();
        const string sheath = "Character.Carry.SheathWeaponBack";

        // The same exit on a new record of the same mount is not said again.
        AssertThat(budget.TakeExit(1u, 2u, sheath, "composed-gmd-bone")).IsTrue();
        AssertThat(budget.TakeExit(1u, 2u, sheath, "composed-gmd-bone")).IsFalse();

        // A changed exit is said, up to the per-mount cap, however many records come and go.
        int said = 1;
        for (int i = 0; i < 100; ++i)
        {
            if (budget.TakeExit(1u, 2u, sheath, i % 2 == 0 ? "stated-solve-pending" : "composed-gmd-bone"))
            {
                ++said;
            }
        }

        AssertThat(said).IsEqual(Engine_EntityAttachments.ExitReportBudget.PerMount);

        // Another dummy of the same child is its own mount.
        AssertThat(budget.TakeExit(1u, 2u, "Character.Carry.Hand.Right", "composed-gmd-bone")).IsTrue();
    }

    [TestCase]
    public void RestatedMountIsSaidOnceAtItsCount()
    {
        var budget = new Engine_EntityAttachments.ExitReportBudget();
        int lines = 0;
        int count = 0;
        for (int i = 0; i < 500; ++i)
        {
            if (budget.TakeRestated(7u, 8u, "Character.Carry.SheathWeaponBack", out count))
            {
                ++lines;
                AssertThat(count).IsEqual(Engine_EntityAttachments.ExitReportBudget.RestatedSaidAt);
            }
        }

        AssertThat(lines).IsEqual(1);
        AssertThat(count).IsEqual(500);
    }
}
