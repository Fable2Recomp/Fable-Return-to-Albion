namespace Refii.Tests.Camera;

using GdUnit4;
using Refii.Camera;
using static GdUnit4.Assertions;

[TestSuite]
public class CameraFovTests
{
	[TestCase]
	public void ZeroOffsetLeavesBaseFovUnchanged()
	{
		AssertThat(Engine_CameraFov.ApplyVerticalFov(55.41f, 0f, isAiming: false, isFullCutscene: false))
			.IsEqualApprox(55.41f, 0.001f);
	}

	[TestCase]
	public void PositiveAndNegativeOffsetsAdjustGameplayFovAndClamp()
	{
		AssertThat(Engine_CameraFov.ApplyVerticalFov(55f, 15f, isAiming: false, isFullCutscene: false))
			.IsEqualApprox(70f, 0.001f);
		AssertThat(Engine_CameraFov.ApplyVerticalFov(55f, -10f, isAiming: false, isFullCutscene: false))
			.IsEqualApprox(45f, 0.001f);
		AssertThat(Engine_CameraFov.ApplyVerticalFov(110f, 35f, isAiming: false, isFullCutscene: false))
			.IsEqualApprox(130f, 0.001f);
		AssertThat(Engine_CameraFov.ApplyVerticalFov(20f, -15f, isAiming: false, isFullCutscene: false))
			.IsEqualApprox(15f, 0.001f);
	}

	[TestCase]
	public void AimingScalesOffsetProportionallyAndCutscenesBypassOffset()
	{
		// Zoomed aiming (~half reference FOV) should receive roughly half the offset so zoom stays tight.
		float zoomed = Engine_CameraFov.ApplyVerticalFov(27.705f, 20f, isAiming: true, isFullCutscene: false);
		AssertThat(zoomed).IsEqualApprox(37.705f, 0.05f);

		// Full letterboxed cutscenes ignore the user FOV offset completely.
		float cutscene = Engine_CameraFov.ApplyVerticalFov(42f, 25f, isAiming: false, isFullCutscene: true);
		AssertThat(cutscene).IsEqualApprox(42f, 0.001f);
	}

	[TestCase]
	public void PreviewOverridesConfiguredUntilCleared()
	{
		Engine_CameraFov.ClearPreview();
		float configured = Engine_CameraFov.ConfiguredOffsetDegrees;
		AssertThat(Engine_CameraFov.EffectiveOffsetDegrees).IsEqualApprox(configured, 0.001f);

		Engine_CameraFov.SetPreviewOffset(18f);
		AssertThat(Engine_CameraFov.EffectiveOffsetDegrees).IsEqualApprox(18f, 0.001f);

		Engine_CameraFov.ClearPreview();
		AssertThat(Engine_CameraFov.EffectiveOffsetDegrees).IsEqualApprox(configured, 0.001f);
	}
}
