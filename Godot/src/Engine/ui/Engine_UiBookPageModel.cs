using System.Collections.Generic;

namespace Refii.Ui;

/// <summary>
/// THE TEMPLATE PAGE ON A GUEST BOOK, as data: a screen record that states both
/// <see cref="Engine_UiScreenTemplate.Pages"/> and <see cref="Engine_UiScreenTemplate.Page"/> has the
/// template page on EVERY one of its book pages. Each piece's art path is then relative to the book
/// page (<c>Contents.Text</c> under <c>Foreground.Book.Pages.Page2</c>), so every page clones its own
/// art and the record's places stand it. Drawn by <see cref="Engine_UiBookPageView"/>. Pure: no node.
/// </summary>
/// <remarks>
/// The page's text is the book's provider channel for the piece's element path, matched by its
/// dotted tail as every book key is (<c>Page2.Contents.Text</c>). A title nobody states keeps its
/// authored text, its `TextID`.
/// </remarks>
public static class Engine_UiBookPageModel
{
	/// <summary>Whether <paramref name="record"/> stands a template page on each of its book pages.</summary>
	public static bool OnEveryPage(Engine_UiScreenTemplate? record) =>
		record is { Page: not null, Pages.Count: > 0 };

	/// <summary>The record's page with every piece's art under <paramref name="page"/>.</summary>
	public static Engine_UiPageLayout For(Engine_UiPageLayout layout, string page)
	{
		Engine_UiPageLayout copy = layout.Clone();
		foreach (Engine_UiPageLayout.Piece piece in copy.Pieces)
		{
			piece.Art = page + "." + piece.Art;
		}

		return copy;
	}

	/// <summary>
	/// What <paramref name="page"/> of <paramref name="layout"/> shows from <paramref name="values"/>,
	/// keyed by role as <see cref="Engine_UiTemplatePage.Fill"/> takes it; the title falls back to
	/// <paramref name="authoredTitle"/>, the body to empty.
	/// </summary>
	public static Dictionary<string, string> Values(
		Engine_UiPageLayout layout, string page, IReadOnlyDictionary<string, string>? values, string authoredTitle)
	{
		var filled = new Dictionary<string, string>(2);
		if (layout.Of(Engine_UiPageLayout.TitleRole) is { } title)
		{
			filled[Engine_UiPageLayout.TitleRole] = TryStated(values, page, title.Art, out string? said) ? said : authoredTitle;
		}

		if (layout.Of(Engine_UiPageLayout.BodyRole) is { } body)
		{
			filled[Engine_UiPageLayout.BodyRole] = TryStated(values, page, body.Art, out string? said) ? said : string.Empty;
		}

		return filled;
	}

	/// <summary>The picture <paramref name="page"/> of <paramref name="layout"/> shows, keyed by role.</summary>
	public static Dictionary<string, uint> Textures(
		Engine_UiPageLayout layout, string page, IReadOnlyDictionary<string, uint>? textures)
	{
		var filled = new Dictionary<string, uint>(1);
		if (layout.Of(Engine_UiPageLayout.IconRole) is { } icon && TryStated(textures, page, icon.Art, out uint key))
		{
			filled[Engine_UiPageLayout.IconRole] = key;
		}

		return filled;
	}

	/// <summary>Whether <paramref name="page"/> is up: as the provider switches it, else as it draws.</summary>
	public static bool Up(IReadOnlyDictionary<string, bool>? active, string page, bool drawn) =>
		active is not null && active.TryGetValue(page, out bool on) ? on : drawn;

	/// <summary>
	/// The value stated for <paramref name="art"/> on <paramref name="page"/>: under the page's whole
	/// path or any dotted tail of it down to the page's own name (<c>Page2.Contents.Text</c>), never a
	/// tail another page shares.
	/// </summary>
	public static bool TryStated<T>(
		IReadOnlyDictionary<string, T>? values, string page, string art, [System.Diagnostics.CodeAnalysis.MaybeNullWhen(false)] out T value)
	{
		value = default;
		if (values is null || values.Count == 0)
		{
			return false;
		}

		string path = page + "." + art;
		int floor = path.Length - (page.Length - page.LastIndexOf('.') - 1) - art.Length - 1;
		for (int at = 0; at <= floor;)
		{
			if (values.TryGetValue(at == 0 ? path : path[at..], out value))
			{
				return true;
			}

			int dot = path.IndexOf('.', at);
			if (dot < 0)
			{
				break;
			}

			at = dot + 1;
		}

		value = default;
		return false;
	}
}
