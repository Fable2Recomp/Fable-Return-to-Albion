namespace Refii.Tests.Ui;

using GdUnit4;
using Godot;
using Refii.Ui;
using static GdUnit4.Assertions;

/// <summary>
/// A text element draws at its element's WORLD translation with no element scale or rotation, its
/// own or its ancestors' (<see cref="Engine_UiTextPlacement"/>): issue #130, the world map family
/// page's want line (`FamilyPage.Contents.Group.Stats.Note`, authored scale (-2, 1, 1)), and the
/// texts under scaled groups (options pickboxes at 0.5, …). Math types only.
/// </summary>
[TestSuite]
public class TextPlacementTests
{
	private static readonly Vector3 Origin = new(-120f, 64f, -0.5f);

	/// <summary>A laid-out glyph quad's corners, in the label's own space (Y up).</summary>
	private static readonly Vector3[] Glyph =
	{
		new(0f, 0f, 0f), new(11f, 0f, 0f), new(11f, -19f, 0f), new(0f, -19f, 0f),
	};

	/// <summary>The element transform the scene builder composes: T(position) · R · S · T(−pivot).</summary>
	private static Transform3D Element(Vector3 scale, float turn, Vector3 position, Vector3 pivot)
	{
		Basis basis = Basis.FromEuler(new Vector3(0f, 0f, turn)).Scaled(scale);
		return new Transform3D(basis, position - (basis * pivot));
	}

	[TestCase]
	public void AScaledTextLaysTheGlyphsOfAnUnscaledOne()
	{
		Transform3D unscaled = Engine_UiTextPlacement.Placed(Element(Vector3.One, 0f, Origin, Vector3.Zero));
		foreach (Vector3 scale in new[] { new Vector3(2f, 1f, 1f), new Vector3(-2f, 1f, 1f), new Vector3(5f, 5f, 1f) })
		{
			Transform3D scaled = Engine_UiTextPlacement.Placed(Element(scale, 0f, Origin, Vector3.Zero));
			AssertThat(scaled).IsEqual(unscaled);
			for (int i = 0; i < Glyph.Length; ++i)
			{
				AssertThat((scaled * Glyph[i]).IsEqualApprox(unscaled * Glyph[i])).IsTrue();
			}

			AssertThat((scaled * Glyph[1]).X - (scaled * Glyph[0]).X).IsEqualApprox(11f, 0.0001f);
			AssertThat((scaled * Glyph[0]).IsEqualApprox(Origin)).IsTrue();
		}
	}

	/// <summary>An unscaled, unturned text is placed exactly as before: Fable 2's result unchanged.</summary>
	[TestCase]
	public void AnUnscaledTextIsUnchanged()
	{
		Transform3D element = Element(Vector3.One, 0f, Origin, new Vector3(35f, 0f, 0f));
		AssertThat(Engine_UiTextPlacement.Placed(element)).IsEqual(element);
	}

	/// <summary>A turned text reads level, and keeps the origin its pivot term gives (position − R·S·pivot).</summary>
	[TestCase]
	public void ATurnedTextKeepsItsOriginAndReadsLevel()
	{
		var pivot = new Vector3(-37f, 0f, 0f);
		Transform3D element = Element(new Vector3(1.5f, 1.5f, 1f), 0.4f, Origin, pivot);
		Transform3D placed = Engine_UiTextPlacement.Placed(element);
		AssertThat(placed.Basis).IsEqual(Basis.Identity);
		AssertThat(placed.Origin).IsEqual(element.Origin);
	}

	/// <summary>A text's glyph quad as drawn under a chain of parent transforms, the text placed to cancel the guest part.</summary>
	private static Vector3[] Drawn(Transform3D host, Transform3D[] guest, Transform3D element)
	{
		Transform3D world = host;
		Basis chain = Basis.Identity;
		foreach (Transform3D parent in guest)
		{
			world *= parent;
			chain *= parent.Basis;
		}

		Transform3D text = world * Engine_UiTextPlacement.Placed(element, chain);
		var corners = new Vector3[Glyph.Length];
		for (int i = 0; i < Glyph.Length; ++i)
		{
			corners[i] = text * Glyph[i];
		}

		return corners;
	}

	private static void AssertSameShape(Vector3[] drawn, Vector3[] expected, Vector3 origin)
	{
		for (int i = 0; i < drawn.Length; ++i)
		{
			Vector3 a = drawn[i] - drawn[0];
			Vector3 b = expected[i] - expected[0];
			AssertThat(a.IsEqualApprox(b)).IsTrue();
		}

		AssertThat(drawn[0].IsEqualApprox(origin)).IsTrue();
	}

	/// <summary>Under a parent scaled (0.5, 0.5) the glyphs keep their unscaled extents, at the parent-scaled world origin.</summary>
	[TestCase]
	public void AScaledParentDoesNotScaleTheGlyphs()
	{
		Transform3D element = Element(Vector3.One, 0f, Origin, Vector3.Zero);
		var parent = new Transform3D(Basis.FromScale(new Vector3(0.5f, 0.5f, 1f)), new Vector3(30f, -12f, 0f));
		Vector3[] unscaled = Drawn(Transform3D.Identity, System.Array.Empty<Transform3D>(), element);
		Vector3[] drawn = Drawn(Transform3D.Identity, new[] { parent }, element);
		AssertSameShape(drawn, unscaled, parent * Origin);
		AssertThat((drawn[1] - drawn[0]).X).IsEqualApprox(11f, 0.0001f);
	}

	/// <summary>Under a turned and scaled chain the glyphs read level at full size, at the chain's world origin.</summary>
	[TestCase]
	public void ATurnedParentDoesNotTurnTheGlyphs()
	{
		Transform3D element = Element(Vector3.One, 0f, Origin, new Vector3(0f, 0f, 0f));
		var group = Element(new Vector3(0.8f, 0.6f, 1f), 0.35f, new Vector3(-40f, 20f, 0f), new Vector3(12f, 4f, 0f));
		var inner = Element(new Vector3(1.3f, 1.3f, 1f), -0.9f, new Vector3(5f, 7f, 0f), Vector3.Zero);
		Vector3[] unscaled = Drawn(Transform3D.Identity, System.Array.Empty<Transform3D>(), element);
		Vector3[] drawn = Drawn(Transform3D.Identity, new[] { group, inner }, element);
		AssertSameShape(drawn, unscaled, group * inner * Origin);
	}

	/// <summary>A HOST transform above the guest chain (a seat, the HUD canvas factor) still scales the text.</summary>
	[TestCase]
	public void AHostScaleStillScalesTheText()
	{
		Transform3D element = Element(Vector3.One, 0f, Origin, Vector3.Zero);
		var host = new Transform3D(Basis.FromScale(new Vector3(1.5f, 1.5f, 1f)), new Vector3(100f, 0f, 0f));
		var parent = new Transform3D(Basis.FromScale(new Vector3(0.5f, 0.5f, 1f)), Vector3.Zero);
		Vector3[] drawn = Drawn(host, new[] { parent }, element);
		AssertThat((drawn[1] - drawn[0]).X).IsEqualApprox(11f * 1.5f, 0.0001f);
		AssertThat((drawn[2] - drawn[1]).Y).IsEqualApprox(-19f * 1.5f, 0.0001f);
		AssertThat(drawn[0].IsEqualApprox(host * parent * Origin)).IsTrue();
	}

	/// <summary>An unscaled, unturned chain places a text exactly as before: both titles' current result, bit for bit.</summary>
	[TestCase]
	public void AnUnscaledChainIsUnchanged()
	{
		foreach (Transform3D element in new[]
		{
			Element(Vector3.One, 0f, Origin, new Vector3(35f, 0f, 0f)),
			Element(new Vector3(-2f, 1f, 1f), 0f, Origin, Vector3.Zero),
		})
		{
			AssertThat(Engine_UiTextPlacement.Placed(element, Basis.Identity)).IsEqual(Engine_UiTextPlacement.Placed(element));
		}

		AssertThat(Engine_UiTextPlacement.Cancelling(Basis.Identity)).IsEqual(Basis.Identity);
		var fitted = Basis.FromScale(new Vector3(0.8f, 0.8f, 1f));
		AssertThat(Engine_UiTextPlacement.Restated(fitted, Basis.Identity, Basis.Identity)).IsEqual(fitted);
	}

	/// <summary>A chain that changes keeps the host's own write on the text (a line fitted to its page).</summary>
	[TestCase]
	public void ARestatedChainKeepsTheHostFit()
	{
		var fit = Basis.FromScale(new Vector3(0.8f, 0.8f, 1f));
		Basis was = Basis.FromScale(new Vector3(0.5f, 0.5f, 1f));
		Basis now = Basis.FromScale(new Vector3(1.2f, 1.2f, 1f));
		Basis current = Engine_UiTextPlacement.Cancelling(was) * fit;
		Basis restated = Engine_UiTextPlacement.Restated(current, was, now);
		AssertThat((now * restated).IsEqualApprox(fit)).IsTrue();
	}

	/// <summary>A collapsed chain (an ancestor at scale 0) has no inverse: the text takes no basis of its own.</summary>
	[TestCase]
	public void ACollapsedChainCancelsNothing()
	{
		Basis collapsed = Basis.FromScale(new Vector3(0f, 1f, 1f));
		AssertThat(Engine_UiTextPlacement.Cancelling(collapsed)).IsEqual(Basis.Identity);
		AssertThat(Engine_UiTextPlacement.Restated(Basis.Identity, collapsed, Basis.Identity)).IsEqual(Basis.Identity);
	}

	/// <summary>
	/// A negative stated scale no longer flips on every write: the column keeps the rotation's axis
	/// over the sign last stated (issue #130's flicker, Q2). Without the previous sign it alternates.
	/// </summary>
	[TestCase]
	public void ANegativeScaleNoLongerFlips()
	{
		var stated = new Vector3(-2f, 1f, 1f);
		Basis basis = Basis.FromScale(stated);
		for (int write = 0; write < 4; ++write)
		{
			basis = Engine_UiBasisScale.WithAxis(basis, 0, -2f, stated);
			AssertThat(basis.X.IsEqualApprox(new Vector3(-2f, 0f, 0f))).IsTrue();
		}

		Basis turned = Basis.FromEuler(new Vector3(0f, 0f, 0.6f)) * Basis.FromScale(stated);
		Basis again = Engine_UiBasisScale.WithAxis(turned, 0, -2f, stated);
		AssertThat(again.IsEqualApprox(turned)).IsTrue();

		// From negative to positive and back: the sign stated last decides.
		Basis positive = Engine_UiBasisScale.WithAxis(basis, 0, 3f, stated);
		AssertThat(positive.X.IsEqualApprox(new Vector3(3f, 0f, 0f))).IsTrue();
		Basis back = Engine_UiBasisScale.WithAxis(positive, 0, -2f, new Vector3(3f, 1f, 1f));
		AssertThat(back.X.IsEqualApprox(new Vector3(-2f, 0f, 0f))).IsTrue();

		// A positive scale is rescaled exactly as before.
		Basis plain = Basis.FromEuler(new Vector3(0f, 0f, 0.3f)) * Basis.FromScale(new Vector3(0.5f, 2f, 1f));
		AssertThat(Engine_UiBasisScale.WithAxis(plain, 1, 0.7f, Vector3.One)).IsEqual(Engine_UiBasisScale.WithAxis(plain, 1, 0.7f));
		Vector3 column = plain.Y;
		AssertThat(Engine_UiBasisScale.WithAxis(plain, 1, 0.7f).Y).IsEqual(column.Normalized() * 0.7f);
	}

	/// <summary>A zero column with a negative neighbour is rebuilt on the rotation's axis, not mirrored.</summary>
	[TestCase]
	public void AZeroColumnUnderANegativeAxisIsNotMirrored()
	{
		var stated = new Vector3(0f, -1f, 1f);
		Basis bar = Basis.FromScale(stated);
		Basis filled = Engine_UiBasisScale.WithAxis(bar, 0, 0.5f, stated);
		AssertThat(filled.X.IsEqualApprox(new Vector3(0.5f, 0f, 0f))).IsTrue();
	}
}
