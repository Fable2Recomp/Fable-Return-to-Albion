using GdUnit4;
using Refii.Game;
using static GdUnit4.Assertions;

namespace Refii.Tests.Game;

[TestSuite]
public sealed class PointerCaptureTests
{
	[TestCase]
	public void AnOverlayFreesThePointerForTheMouseOnly()
	{
		AssertThat(GameInput.OverlayFreesPointer(inOverlay: true, keyboardMouse: true)).IsTrue();
		AssertThat(GameInput.OverlayFreesPointer(inOverlay: true, keyboardMouse: false)).IsFalse();
		AssertThat(GameInput.OverlayFreesPointer(inOverlay: false, keyboardMouse: true)).IsFalse();
		AssertThat(GameInput.OverlayFreesPointer(inOverlay: false, keyboardMouse: false)).IsFalse();
	}
}
