using GdUnit4;
using Refii.Lighting;
using static GdUnit4.Assertions;

namespace Refii.Tests;

/// <summary>Verifies perceptual placed-light sort ranking and conservative daylight culling.</summary>
[TestSuite]
public sealed class LightBudgetPerceptualTests
{
    [TestCase]
    public void BrightLargeLampRanksAheadOfDimSlightlyCloserAccent()
    {
        float brightFarKey = Engine_LightShadowBudget.ComputePerceptualLightSortKey(distanceMetres: 12f, baseEnergy: 3.5f, range: 14f);
        float dimCloserKey = Engine_LightShadowBudget.ComputePerceptualLightSortKey(distanceMetres: 10f, baseEnergy: 0.4f, range: 4f);

        AssertThat(brightFarKey < dimCloserKey).IsTrue();
    }

    [TestCase]
    public void FarWeakOutdoorLampInMiddaySunIsSkippedWhileNightAndInteriorsArePreserved()
    {
        AssertThat(Engine_LightShadowBudget.IsLightPerceptuallyNegligibleInDaylight(
            distanceMetres: 48f, baseEnergy: 1.0f, range: 8f, isIndoorLight: false, levelInterior: false, sunEnergy: 3.0f)).IsTrue();

        // Dusk / night preserves all distant outdoor fixtures.
        AssertThat(Engine_LightShadowBudget.IsLightPerceptuallyNegligibleInDaylight(
            distanceMetres: 48f, baseEnergy: 1.0f, range: 8f, isIndoorLight: false, levelInterior: false, sunEnergy: 0.6f)).IsFalse();

        // Interiors and indoor-tagged window/hearth lights are never culled by outdoor daylight.
        AssertThat(Engine_LightShadowBudget.IsLightPerceptuallyNegligibleInDaylight(
            distanceMetres: 48f, baseEnergy: 1.0f, range: 8f, isIndoorLight: true, levelInterior: false, sunEnergy: 3.0f)).IsFalse();
        AssertThat(Engine_LightShadowBudget.IsLightPerceptuallyNegligibleInDaylight(
            distanceMetres: 48f, baseEnergy: 1.0f, range: 8f, isIndoorLight: false, levelInterior: true, sunEnergy: 3.0f)).IsFalse();

        // Close outdoor lights (<= 35 m) and bright bonfires remain active in midday sun.
        AssertThat(Engine_LightShadowBudget.IsLightPerceptuallyNegligibleInDaylight(
            distanceMetres: 28f, baseEnergy: 1.0f, range: 8f, isIndoorLight: false, levelInterior: false, sunEnergy: 3.0f)).IsFalse();
        AssertThat(Engine_LightShadowBudget.IsLightPerceptuallyNegligibleInDaylight(
            distanceMetres: 42f, baseEnergy: 6.0f, range: 16f, isIndoorLight: false, levelInterior: false, sunEnergy: 3.0f)).IsFalse();
    }
}
