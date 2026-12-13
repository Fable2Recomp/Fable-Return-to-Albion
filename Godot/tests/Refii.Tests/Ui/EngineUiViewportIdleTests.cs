namespace Refii.Tests.Ui;

using Godot;
using GdUnit4;
using static GdUnit4.Assertions;
using Refii.Ui;

/// <summary>
/// When an idling UI viewport renders (Engine_UiViewportIdle): an idle viewport keeps its last
/// picture, so it clears once at startup and after any resize, and renders once after content leaves.
/// </summary>
[TestSuite]
public class EngineUiViewportIdleTests
{
	/// <summary>Runs frames of (held, content) through one viewport's rule; a letter a frame: R rendered, - idle.</summary>
	private static string Run(params (bool Held, bool Content)[] frames)
	{
		var idle = new Engine_UiViewportIdle();
		var rendered = new System.Text.StringBuilder();
		foreach ((bool held, bool content) in frames)
		{
			rendered.Append(idle.Renders(held, content) ? 'R' : '-');
		}

		return rendered.ToString();
	}

	private static string RunSized(params (bool Held, bool Content, Vector2I Size)[] frames)
	{
		var idle = new Engine_UiViewportIdle();
		var rendered = new System.Text.StringBuilder();
		foreach ((bool held, bool content, Vector2I size) in frames)
		{
			rendered.Append(idle.Renders(held, content, size) ? 'R' : '-');
		}

		return rendered.ToString();
	}

	[TestCase]
	public void ContentRendersEveryFrame()
	{
		AssertThat(Run((false, true), (false, true))).IsEqual("RR");
	}

	[TestCase]
	public void TheFrameAfterTheContentWentStillRendersThenTheViewportIdles()
	{
		AssertThat(Run((false, true), (false, false), (false, false), (false, false))).IsEqual("RR--");
	}

	[TestCase]
	public void InitialEmptyViewportClearsOnceThenIdles()
	{
		AssertThat(Run((false, false), (false, false), (false, false))).IsEqual("R--");
	}

	[TestCase]
	public void HoldDefersInitialClearUntilReleased()
	{
		AssertThat(Run((true, false), (true, false), (false, false), (false, false))).IsEqual("--R-");
	}

	[TestCase]
	public void ZeroSizedViewportDefersInitialClearUntilSized()
	{
		var sized = new Vector2I(1280, 720);
		AssertThat(RunSized((false, false, Vector2I.Zero), (false, false, sized), (false, false, sized))).IsEqual("-R-");
	}

	[TestCase]
	public void ResizeTriggersSingleClearPassEvenWhileEmpty()
	{
		var first = new Vector2I(1280, 720);
		var second = new Vector2I(2560, 1440);
		AssertThat(RunSized(
			(false, false, first),
			(false, false, first),
			(false, false, second),
			(false, false, second))).IsEqual("R-R-");
	}

	[TestCase]
	public void ResizeWhileHeldDefersClearUntilReleased()
	{
		var first = new Vector2I(1280, 720);
		var second = new Vector2I(2560, 1440);
		AssertThat(RunSized(
			(false, false, first),
			(false, false, first),
			(true, false, second),
			(true, false, second),
			(false, false, second),
			(false, false, second))).IsEqual("R---R-");
	}

	[TestCase]
	public void InvalidateTriggersOneClearPass()
	{
		var size = new Vector2I(1280, 720);
		var idle = new Engine_UiViewportIdle();
		AssertThat(idle.Renders(false, false, size)).IsTrue();
		AssertThat(idle.Renders(false, false, size)).IsFalse();
		idle.Invalidate();
		AssertThat(idle.Renders(false, false, size)).IsTrue();
		AssertThat(idle.Renders(false, false, size)).IsFalse();
	}

	[TestCase]
	public void AHoldKeepsTheViewportIdleAndTheEmptyFrameIsOwedAfterIt()
	{
		// Content, then a level change under the loading cover empties it: the first frame after
		// the cover renders the emptiness, the next idles.
		AssertThat(Run((false, true), (true, false), (true, false), (false, false), (false, false))).IsEqual("R--R-");
	}

	[TestCase]
	public void ContentUnderAHoldDoesNotRender()
	{
		AssertThat(Run((true, true), (true, true), (false, true))).IsEqual("--R");
	}

	[TestCase]
	public void ContentComingBackRendersAtOnce()
	{
		AssertThat(Run((false, true), (false, false), (false, false), (false, true))).IsEqual("RR-R");
	}
}
