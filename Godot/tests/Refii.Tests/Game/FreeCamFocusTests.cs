using GdUnit4;
using Godot;
using Refii.Core;
using static GdUnit4.Assertions;

namespace Refii.Tests.Game;

[TestSuite]
public sealed class FreeCamFocusTests
{
	[TestCase]
	public void ShouldPauseInput_PausesWhenWindowUnfocusedOrInputPaused()
	{
		AssertThat(Engine_FreeCamera.ShouldPauseInput(inputPaused: false, windowFocused: true)).IsFalse();
		AssertThat(Engine_FreeCamera.ShouldPauseInput(inputPaused: false, windowFocused: false)).IsTrue();
		AssertThat(Engine_FreeCamera.ShouldPauseInput(inputPaused: true, windowFocused: true)).IsTrue();
		AssertThat(Engine_FreeCamera.ShouldPauseInput(inputPaused: true, windowFocused: false)).IsTrue();
	}

	[TestCase]
	public void ResolveDesiredMouseMode_DevFreeCamReleasesCursorWhenUnfocusedOrPaused()
	{
		bool requireRmb = Engine_FreeCamera.DevController.RequireRightMouseButton;
		AssertThat(requireRmb).IsFalse();

		AssertThat(Engine_FreeCamera.ResolveDesiredMouseMode(
			inputPaused: false, windowFocused: true, requireRightMouseButton: requireRmb, rightMouseButtonPressed: false))
			.IsEqual(Input.MouseModeEnum.Captured);
		AssertThat(Engine_FreeCamera.ResolveDesiredMouseMode(
			inputPaused: false, windowFocused: true, requireRightMouseButton: requireRmb, rightMouseButtonPressed: true))
			.IsEqual(Input.MouseModeEnum.Captured);

		AssertThat(Engine_FreeCamera.ResolveDesiredMouseMode(
			inputPaused: false, windowFocused: false, requireRightMouseButton: requireRmb, rightMouseButtonPressed: false))
			.IsEqual(Input.MouseModeEnum.Visible);
		AssertThat(Engine_FreeCamera.ResolveDesiredMouseMode(
			inputPaused: false, windowFocused: false, requireRightMouseButton: requireRmb, rightMouseButtonPressed: true))
			.IsEqual(Input.MouseModeEnum.Visible);

		AssertThat(Engine_FreeCamera.ResolveDesiredMouseMode(
			inputPaused: true, windowFocused: true, requireRightMouseButton: requireRmb, rightMouseButtonPressed: false))
			.IsEqual(Input.MouseModeEnum.Visible);
		AssertThat(Engine_FreeCamera.ResolveDesiredMouseMode(
			inputPaused: true, windowFocused: false, requireRightMouseButton: requireRmb, rightMouseButtonPressed: true))
			.IsEqual(Input.MouseModeEnum.Visible);
	}

	[TestCase]
	public void ResolveDesiredMouseMode_RightMouseButtonFreeCamReleasesCursorWhenUnfocused()
	{
		AssertThat(Engine_FreeCamera.ResolveDesiredMouseMode(
			inputPaused: false, windowFocused: true, requireRightMouseButton: true, rightMouseButtonPressed: true))
			.IsEqual(Input.MouseModeEnum.Captured);
		AssertThat(Engine_FreeCamera.ResolveDesiredMouseMode(
			inputPaused: false, windowFocused: true, requireRightMouseButton: true, rightMouseButtonPressed: false))
			.IsEqual(Input.MouseModeEnum.Visible);

		AssertThat(Engine_FreeCamera.ResolveDesiredMouseMode(
			inputPaused: false, windowFocused: false, requireRightMouseButton: true, rightMouseButtonPressed: true))
			.IsEqual(Input.MouseModeEnum.Visible);
		AssertThat(Engine_FreeCamera.ResolveDesiredMouseMode(
			inputPaused: true, windowFocused: true, requireRightMouseButton: true, rightMouseButtonPressed: true))
			.IsEqual(Input.MouseModeEnum.Visible);
	}
}
