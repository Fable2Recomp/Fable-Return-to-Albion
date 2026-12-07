namespace Refii.Titles.Fable2;

using Refii.Ui;

/// <summary>
/// The options template's page on Fable 2's options book: which page shows and at which values.
/// The open page — a host page or a guest category — at its pending values with the cursor; else
/// the list level's preview of the highlighted row's page at its committed values.
/// </summary>
public static class Engine_UiOptionsPageStand
{
	private static Engine_UiOptionsPageView? _view;

	/// <summary>The view standing on the options book, or null before the first <see cref="Show"/>.</summary>
	public static Engine_UiOptionsPageView? View =>
		_view is not null && Godot.GodotObject.IsInstanceValid(_view) ? _view : null;

	/// <summary>Draws the options screen's page onto <paramref name="book"/> for the highlighted <paramref name="row"/>.</summary>
	public static void Show(
		Engine_UiOwnedBook book, Engine_UiExpandableMenu.Item? row, Refii.Host.HostBridge.OptionSliders sliders)
	{
		Engine_UiOptionsPageModel model = Model(row, sliders, book.Book?.Strings);
		Engine_UiOptionsPageView.Stand(ref _view, book, Fable2OptionsPageLayout.Layout, model.Page)?.Show(model);
	}

	private static Engine_UiOptionsPageModel Model(
		Engine_UiExpandableMenu.Item? row, Refii.Host.HostBridge.OptionSliders sliders,
		Refii.Text.Engine_BabelDatabase? strings)
	{
		bool playerTwo = GameUi.PauseIsPlayerTwos();
		if (Engine_UiHostOptionsPage.Current is { } host)
		{
			return host.Model(Engine_UiOptionsPending.IndexOf, open: true, Engine_UiOptionsPending.Row);
		}

		if (Engine_UiOptionsPending.Open)
		{
			return Engine_UiOptionsPage.Model(Engine_UiOptionsPending.Page, sliders, strings, open: true, playerTwo);
		}

		return Engine_UiHostOptionsPage.For(row?.Command) is { } preview
			? preview.Preview()
			: Engine_UiOptionsPage.Model(Engine_UiOptionsPage.PageFor(row?.Name), sliders, strings, open: false, playerTwo);
	}
}
