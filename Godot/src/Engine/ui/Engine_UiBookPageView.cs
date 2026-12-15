using System.Collections.Generic;
using Godot;

namespace Refii.Ui;

/// <summary>
/// THE TEMPLATE PAGE ON A GUEST BOOK (<see cref="Engine_UiBookPageModel"/>): one
/// <see cref="Engine_UiTemplatePage"/> per book page, each cloned from that page's own art and parented
/// under the book's page element, so the page's slide and switch carry it as they carry the paper the
/// book keeps. The record drops the book's own copies (<see cref="Engine_UiScreenTemplate.OwnedElsewhere"/>).
/// </summary>
/// <remarks>
/// Only the page that is up takes the right stick, the wheel and the bar; a page taken down starts at
/// the top when it comes back.
/// </remarks>
public sealed partial class Engine_UiBookPageView : Node3D
{
	private const string ViewName = "BookPages";

	private Engine_UiOwnedBook _book = null!;

	private Engine_UiPageLayout _layout = null!;

	private readonly List<string> _paths = new();

	private readonly List<Engine_UiTemplatePage?> _pages = new();

	private readonly List<bool> _up = new();

	/// <summary>
	/// Draws the record's template page on every page of <paramref name="book"/> from the statements its
	/// provider filled this frame; a book whose record states no page on its pages is left alone.
	/// </summary>
	public static void Show(Engine_UiOwnedBook book)
	{
		if (book.Template is not { } record || !Engine_UiBookPageModel.OnEveryPage(record) || book.Book is null)
		{
			return;
		}

		if (book.GetNodeOrNull<Engine_UiBookPageView>(ViewName) is not { } view)
		{
			view = new Engine_UiBookPageView { Name = ViewName, _book = book, _layout = record.Page! };
			view._paths.AddRange(record.Pages);
			book.AddChild(view);
		}

		view.Draw(view.GetProcessDeltaTime());
	}

	private void Draw(double delta)
	{
		for (int i = 0; i < _paths.Count; ++i)
		{
			if (i == _pages.Count)
			{
				_pages.Add(null);
				_up.Add(false);
			}

			string path = _paths[i];
			if (_book.NodeFor(path) is not { } leaf)
			{
				continue;
			}

			if (_pages[i] is not { } page || !IsInstanceValid(page.Root) || page.Root.GetParent() != leaf)
			{
				page = Engine_UiTemplatePage.Build(
					_book.Book!, Engine_UiBookPageModel.For(_layout, path), _book.Template?.PageSpan, $"TemplatePage{i + 1}");
				leaf.AddChild(page.Root);
				_pages[i] = page;
			}

			bool up = Engine_UiBookPageModel.Up(_book.HostActive, path, leaf.IsVisibleInTree());
			page.Root.Visible = up;
			if (!up)
			{
				if (_up[i])
				{
					page.Release();
				}

				_up[i] = false;
				continue;
			}

			_up[i] = true;
			page.Fill(
				Engine_UiBookPageModel.Values(_layout, path, _book.HostValues, page.AuthoredTitle),
				Engine_UiBookPageModel.Textures(_layout, path, _book.HostTextures));
			page.Pointer();
			page.Drive(delta);
		}
	}
}
