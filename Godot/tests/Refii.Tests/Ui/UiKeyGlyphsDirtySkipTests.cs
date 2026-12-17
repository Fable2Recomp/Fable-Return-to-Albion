using GdUnit4;
using Refii.Ui;
using static GdUnit4.Assertions;

namespace Refii.Tests.Ui;

/// <summary>
/// Verifies <see cref="Engine_UiKeyGlyphs.ShouldRehashKeyLabels"/> skips redundant per-frame keycap
/// label scans when input mode, binding generation, glyph pack, and pad remap are unchanged.
/// </summary>
[TestSuite]
public sealed class UiKeyGlyphsDirtySkipTests
{
	[TestCase]
	public void SkipsWhenUnchangedAndTriggersOnAnyDirtyChange()
	{
		AssertThat(Engine_UiKeyGlyphs.ShouldRehashKeyLabels(
			drawnOnce: false, bindingGen: 1, lastBindingGen: 1,
			keys: true, lastKeys: true, packGen: 2, lastPackGen: 2, padGen: 3, lastPadGen: 3)).IsTrue();

		AssertThat(Engine_UiKeyGlyphs.ShouldRehashKeyLabels(
			drawnOnce: true, bindingGen: 1, lastBindingGen: 1,
			keys: true, lastKeys: true, packGen: 2, lastPackGen: 2, padGen: 3, lastPadGen: 3)).IsFalse();

		AssertThat(Engine_UiKeyGlyphs.ShouldRehashKeyLabels(
			drawnOnce: true, bindingGen: 2, lastBindingGen: 1,
			keys: true, lastKeys: true, packGen: 2, lastPackGen: 2, padGen: 3, lastPadGen: 3)).IsTrue();

		AssertThat(Engine_UiKeyGlyphs.ShouldRehashKeyLabels(
			drawnOnce: true, bindingGen: 1, lastBindingGen: 1,
			keys: false, lastKeys: true, packGen: 2, lastPackGen: 2, padGen: 3, lastPadGen: 3)).IsTrue();

		AssertThat(Engine_UiKeyGlyphs.ShouldRehashKeyLabels(
			drawnOnce: true, bindingGen: 1, lastBindingGen: 1,
			keys: true, lastKeys: true, packGen: 3, lastPackGen: 2, padGen: 3, lastPadGen: 3)).IsTrue();

		AssertThat(Engine_UiKeyGlyphs.ShouldRehashKeyLabels(
			drawnOnce: true, bindingGen: 1, lastBindingGen: 1,
			keys: true, lastKeys: true, packGen: 2, lastPackGen: 2, padGen: 4, lastPadGen: 3)).IsTrue();
	}
}
