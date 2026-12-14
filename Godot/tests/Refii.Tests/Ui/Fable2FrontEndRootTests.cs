namespace Refii.Tests.Ui;

using GdUnit4;
using static GdUnit4.Assertions;
using Refii.Titles.Fable2;
using Refii.Ui;

/// <summary>
/// The main menu's entries from the guest's own population (`sub_826E2220` / `sub_826E1C98` spawns):
/// "Load Game" and "Language" exist when spawned, the language rows are the spawned ones with the
/// guest's mark, and New Game is a plain row whose lever runs the guest's guards.
/// </summary>
[TestSuite]
public class Fable2FrontEndRootTests
{
	private static Engine_UiModel.MenuRow Root(string name) => new(name, "Root", 0, 2, 0, name);

	private static Engine_FrontEndMenu Menu()
	{
		var menu = new Engine_FrontEndMenu();
		menu.Add(new Engine_UiExpandableMenu.Item("New Game", "New Game"));
		menu.Add(new Engine_UiExpandableMenu.Item("Load Game", "Load Game"));
		menu.Add(new Engine_UiExpandableMenu.Item("Language", "Language"));
		return menu;
	}

	[TestCase]
	public void AnEmptyPopulationOffersNeitherGuardedEntry()
	{
		Engine_FrontEndMenu menu = Menu();
		Fable2FrontEndRoot.ApplySpawned(menu, System.Array.Empty<Engine_UiModel.MenuRow>());
		AssertThat(menu.Find("Load Game")!.Available).IsFalse();
		AssertThat(menu.Find("Language")!.Available).IsFalse();
		AssertThat(menu.Find("New Game")!.Available).IsTrue();
	}

	[TestCase]
	public void SpawnedRootsAreOffered()
	{
		Engine_FrontEndMenu menu = Menu();
		Fable2FrontEndRoot.ApplySpawned(menu, new[] { Root("New Game"), Root("Load Game") });
		AssertThat(menu.Find("Load Game")!.Available).IsTrue();
		AssertThat(menu.Find("Language")!.Available).IsFalse();
	}

	[TestCase]
	public void LanguagesAreTheSpawnedRowsWithTheGuestsMark()
	{
		var spawned = new[]
		{
			Root("Language"),
			new Engine_UiModel.MenuRow("English", "Language", 0, 302, 0, "English"),
			new Engine_UiModel.MenuRow("Deutsch", "Language", 1, 302, 0, "") { Emphasis = 1 },
		};
		System.Collections.Generic.List<Engine_UiModel.Language> languages = Fable2FrontEndRoot.Languages(spawned);
		AssertThat(languages.Count).IsEqual(2);
		AssertThat(languages[0]).IsEqual(new Engine_UiModel.Language(0, "English", false));
		AssertThat(languages[1]).IsEqual(new Engine_UiModel.Language(1, "Deutsch", true));

		Engine_FrontEndMenu menu = Menu();
		Fable2FrontEndRoot.ApplySpawned(menu, spawned);
		Engine_UiExpandableMenu.Item language = menu.Find("Language")!;
		AssertThat(language.Available).IsTrue();
		AssertThat(language.Children.Count).IsEqual(2);
		AssertThat(language.Children[1].Command).IsEqual("Language:1");
		AssertThat(language.Children[1].Emphasised).IsTrue();
	}

	/// <summary>
	/// FE-B5-2: a language change respawns the rows under the new book's labels with the Language
	/// folder open. The open folder's rows take the new labels in place — the same entries, the cursor
	/// on the same language — and a menu event names a row by its new label.
	/// </summary>
	[TestCase]
	public void ARespawnUnderANewLanguageRelabelsTheOpenFolderInPlace()
	{
		Engine_UiModel.MenuRow[] Spawned(string uk, string pl, int current) => new[]
		{
			Root("Language"),
			new Engine_UiModel.MenuRow("GUI_SCREEN_OPTIONS_LANGUAGE_PL_PL", "Language", 4, 302, 0, pl) { Emphasis = current == 4 ? 1 : 0 },
			new Engine_UiModel.MenuRow("GUI_SCREEN_OPTIONS_LANGUAGE_EN_UK", "Language", 6, 302, 0, uk) { Emphasis = current == 6 ? 1 : 0 },
		};

		Engine_FrontEndMenu menu = Menu();
		Fable2FrontEndRoot.ApplySpawned(menu, Spawned("English (United Kingdom)", "Polish (Poland)", 6));
		menu.Highlight("Language");
		AssertThat(menu.Activate()).IsNull();
		menu.Highlight("Polish (Poland)");
		Engine_UiExpandableMenu.Item picked = menu.Highlighted!;
		AssertThat(picked.Command).IsEqual("Language:4");

		Fable2FrontEndRoot.ApplySpawned(menu, Spawned("angielski (Wielka Brytania)", "polski (Polska)", 4));
		AssertThat(ReferenceEquals(menu.Highlighted, picked)).IsTrue();
		AssertThat(picked.Name).IsEqual("polski (Polska)");
		AssertThat(picked.TextTag).IsEqual("polski (Polska)");
		AssertThat(picked.Emphasised).IsTrue();
		Engine_UiExpandableMenu.Item uk = menu.Find("Language")!.Children[1];
		AssertThat(uk.Emphasised).IsFalse();
		AssertThat(ReferenceEquals(menu.Model.VisibleNamed("angielski (Wielka Brytania)", 0, 0), uk)).IsTrue();
		AssertThat(menu.Model.VisibleNamed("English (United Kingdom)", 0, 0)).IsNull();
	}

	/// <summary>A population with other languages replaces the folder's rows.</summary>
	[TestCase]
	public void OtherLanguagesReplaceTheFolder()
	{
		Engine_FrontEndMenu menu = Menu();
		Fable2FrontEndRoot.ApplySpawned(menu, new[]
		{
			Root("Language"),
			new Engine_UiModel.MenuRow("A", "Language", 0, 302, 0, "A"),
		});
		Engine_UiExpandableMenu.Item first = menu.Find("Language")!.Children[0];
		Fable2FrontEndRoot.ApplySpawned(menu, new[]
		{
			Root("Language"),
			new Engine_UiModel.MenuRow("B", "Language", 1, 302, 0, "B"),
			new Engine_UiModel.MenuRow("C", "Language", 2, 302, 0, "C"),
		});
		AssertThat(menu.Find("Language")!.Children.Count).IsEqual(2);
		AssertThat(ReferenceEquals(menu.Find("Language")!.Children[0], first)).IsFalse();
		AssertThat(menu.Find("Language")!.Children[1].Command).IsEqual("Language:2");
	}

	/// <summary>
	/// FE-B5-3: the main menu made active is the guest's `PopulateMainMenu` — DeleteAllSpawnedMenuItems,
	/// then every row spawned. A folder the player left open (Language, cursor on a language) is shut on
	/// the next activation and the cursor stands on the first row; the spawned languages come back.
	/// </summary>
	[TestCase]
	public void AnActivationSpawnsTheListAfreshWithEveryFolderShut()
	{
		var template = new Engine_UiMenuTemplate { Name = Fable2FrontEndRoot.RootTemplate };
		template.Entries.Add(new Engine_UiMenuEntry { Name = "New Game", Tag = "New Game" });
		template.Entries.Add(new Engine_UiMenuEntry { Name = "Language", Tag = "Language" });
		var spawned = new[]
		{
			Root("New Game"),
			Root("Language"),
			new Engine_UiModel.MenuRow("GUI_SCREEN_OPTIONS_LANGUAGE_HU_HU", "Language", 0, 302, 0, "Hungarian (Hungary)"),
			new Engine_UiModel.MenuRow("GUI_SCREEN_OPTIONS_LANGUAGE_EN_UK", "Language", 6, 302, 0, "English (United Kingdom)"),
		};

		var menu = new Engine_FrontEndMenu();
		Fable2FrontEndRoot.Respawn(menu, template);
		Fable2FrontEndRoot.ApplySpawned(menu, spawned);
		menu.Highlight("Language");
		menu.Activate();
		menu.Highlight("English (United Kingdom)");
		AssertThat(menu.Find("Language")!.IsOpen).IsTrue();
		AssertThat(menu.Visible.Count).IsEqual(4);

		Fable2FrontEndRoot.Respawn(menu, template);
		Fable2FrontEndRoot.ApplySpawned(menu, spawned);
		AssertThat(menu.Find("Language")!.IsOpen).IsFalse();
		AssertThat(menu.Find("Language")!.Children.Count).IsEqual(2);
		AssertThat(menu.Visible.Count).IsEqual(2);
		AssertThat(menu.Highlighted!.Name).IsEqual("New Game");
	}
}
