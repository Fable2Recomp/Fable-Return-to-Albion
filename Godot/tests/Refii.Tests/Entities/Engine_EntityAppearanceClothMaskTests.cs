namespace Refii.Tests.Entities;

using GdUnit4;
using Godot;
using Refii.Entities;
using Refii.Host;
using static GdUnit4.Assertions;

/// <summary>
/// The body's saturation mask on its cloth (issue #62). The cloth node draws the body's
/// cloth-driven surfaces in the body's place, so a masked hero's coat tails need the mask too.
/// </summary>
[TestSuite]
public class Engine_EntityAppearanceClothMaskTests
{
    private const uint Masked = HostBridge.EntityAppearance.DrawableFlag | HostBridge.EntityAppearance.SaturationFlag;

    private static HostBridge.EntityAppearance Look(float alpha, uint flags) =>
        new(alpha, 1f, 1f, Vector4.One, flags);

    private static MeshInstance3D AddCloth(MeshInstance3D body)
    {
        var cloth = new MeshInstance3D { Name = Refii.Physics.Engine_ClothBody.NodeName };
        body.AddChild(cloth);
        return cloth;
    }

    private static void SetMaskActive(bool active)
    {
        Engine_EntityAppearance.SaturationMaskActiveForTests = active;
        Engine_EntityAppearance.SyncSaturationMaskState();
    }

    private static void Release(MeshInstance3D body)
    {
        Engine_EntityAppearance.Forget(body);
        Engine_EntityAppearance.SaturationMaskActiveForTests = null;
        Engine_EntityAppearance.SyncSaturationMaskState();
        body.Free();
    }

    /// <summary>The cloth carries the mask while the body does, and loses it with the body.</summary>
    [TestCase]
    [RequireGodotRuntime]
    public void TheClothTakesTheBodysMaskAndLosesItWithTheBody()
    {
        var body = new MeshInstance3D();
        MeshInstance3D cloth = AddCloth(body);
        try
        {
            SetMaskActive(true);
            Engine_EntityAppearance.Apply(body, Look(1f, Masked), principal: true);
            AssertThat(body.MaterialOverlay).IsNotNull();
            AssertThat(cloth.MaterialOverlay).IsSame(body.MaterialOverlay);

            // The theme stops masking (SyncSaturationMaskState), then masks again.
            SetMaskActive(false);
            AssertThat(body.MaterialOverlay).IsNull();
            AssertThat(cloth.MaterialOverlay).IsNull();
            SetMaskActive(true);
            AssertThat(cloth.MaterialOverlay).IsNotNull();
            AssertThat(cloth.MaterialOverlay).IsSame(body.MaterialOverlay);

            // The game takes the mask off the entity.
            Engine_EntityAppearance.Apply(body, Look(1f, HostBridge.EntityAppearance.DrawableFlag), principal: true);
            AssertThat(body.MaterialOverlay).IsNull();
            AssertThat(cloth.MaterialOverlay).IsNull();
        }
        finally
        {
            Release(body);
        }
    }

    /// <summary>A faded body's kept depth stays on the body: the cloth takes the mask alone, or nothing.</summary>
    [TestCase]
    [RequireGodotRuntime]
    public void TheClothTakesOnlyTheMaskOfAFadedBody()
    {
        var opaque = new MeshInstance3D();
        MeshInstance3D opaqueCloth = AddCloth(opaque);
        var faded = new MeshInstance3D();
        MeshInstance3D fadedCloth = AddCloth(faded);
        try
        {
            SetMaskActive(true);
            Engine_EntityAppearance.Apply(opaque, Look(1f, Masked), principal: true);
            Engine_EntityAppearance.Apply(faded, Look(0.5f, Masked), principal: true);
            AssertThat(faded.Transparency).IsEqual(0.5f);
            AssertThat(faded.MaterialOverlay).IsNotNull();
            AssertThat(faded.MaterialOverlay).IsNotSame(opaque.MaterialOverlay);
            AssertThat(fadedCloth.MaterialOverlay).IsSame(opaqueCloth.MaterialOverlay);
            AssertThat(fadedCloth.MaterialOverlay).IsSame(opaque.MaterialOverlay);

            // Faded without the mask: the body keeps its depth overlay, the cloth has none.
            Engine_EntityAppearance.Apply(faded, Look(0.5f, HostBridge.EntityAppearance.DrawableFlag), principal: true);
            AssertThat(faded.MaterialOverlay).IsNotNull();
            AssertThat(fadedCloth.MaterialOverlay).IsNull();
        }
        finally
        {
            Release(opaque);
            Release(faded);
        }
    }

    /// <summary>A cloth made after the body took its mask takes it when the look is mirrored.</summary>
    [TestCase]
    [RequireGodotRuntime]
    public void AClothMadeLaterTakesTheMask()
    {
        var body = new MeshInstance3D();
        try
        {
            SetMaskActive(true);
            Engine_EntityAppearance.Apply(body, Look(1f, Masked), principal: true);
            AssertThat(body.MaterialOverlay).IsNotNull();

            MeshInstance3D cloth = AddCloth(body);
            AssertThat(cloth.MaterialOverlay).IsNull();
            Engine_EntityAppearance.MirrorToCloth(body);
            AssertThat(cloth.MaterialOverlay).IsSame(body.MaterialOverlay);
        }
        finally
        {
            Release(body);
        }
    }
}
