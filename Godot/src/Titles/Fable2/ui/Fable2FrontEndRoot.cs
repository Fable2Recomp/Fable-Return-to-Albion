namespace Refii.Titles.Fable2;

using Refii.Ui;
using Item = Refii.Ui.Engine_UiExpandableMenu.Item;

/// <summary>
/// Fable 2's front-end root list on the shared <see cref="Engine_FrontEndMenu"/>: its template, and the
/// rows the guest's own population spawned (`sub_826E2220` / `sub_826E1C98`, captured from
/// `lhGui_Frontend_SpawnButton`), which decide which entries exist. New Game's guards are the guest's,
/// run by its row lever (gui_screen_stub_frontend_root.cpp); their outcome arrives as `@FrontEnd.Row`.
/// </summary>
public static class Fable2FrontEndRoot
{
	/// <summary>
	/// Builds the root menu from its TEMPLATE — `sub_826E2220`'s spawn order as data; each guest row
	/// posts its <see cref="Fable2FrontEndLevers.Row"/> lever. A `user://ui/templates.json` override
	/// replaces the record whole, which is how a mod extends the front end without code.
	/// </summary>
	public static Engine_FrontEndMenu BuildRoot() =>
		Engine_UiTemplates.Menu(RootTemplate)?.Build() ?? new Engine_FrontEndMenu();

	/// <summary>
	/// The main menu made active: its list spawned afresh into the model the view is bound to. Every
	/// activation is the guest's `PopulateMainMenu` (the screen's +28, called by SetActiveScreen
	/// `lwz r10,0x1C(r11); bctrl` TU1 0x823794E0 / disc 0x82379F80), which first runs
	/// `g_Menu:DeleteAllSpawnedMenuItems()` (TU1 0x826E1FF8..0x826E2004 / disc 0x826CA400..0x826CA40C) and then
	/// spawns every row: no folder open, the cursor on the first row. The spawned rows are applied after
	/// (<see cref="ApplySpawned"/>).
	/// </summary>
	public static void Respawn(Engine_FrontEndMenu menu) => Respawn(menu, Engine_UiTemplates.Menu(RootTemplate));

	/// <summary><see cref="Respawn(Engine_FrontEndMenu)"/> from a given template (null: an empty list).</summary>
	public static void Respawn(Engine_FrontEndMenu menu, Engine_UiMenuTemplate? template)
	{
		if (template is not null)
		{
			template.BuildInto(menu, committable: false);
		}
		else
		{
			menu.Clear();
		}
	}

	/// <summary>The template the front end's root list is built from.</summary>
	public const string RootTemplate = "frontend-root";

	/// <summary>
	/// The gender card New Game's lever opens when its guards pass — <see cref="Engine_FrontEndCardChoice"/>. A name
	/// rather than a reference: the menu is the model and knows nothing about node trees.
	/// </summary>
	public const string HeroCardScreen = "HeroCard";

	/// <summary>
	/// The saved-game slot cap, for a caller with no guest to read it from: the title's
	/// <see cref="Refii.Core.Engine_Title.SaveSlots"/>, 10 — the value our post-hook on `sub_82378618`
	/// (front-end enter, vtable slot 0x820A9260) stores over the game's 6 at `dword_83319620`.
	/// </summary>
	public static int DefaultSaveLimit => Refii.Core.Engine_Title.Fable2.SaveSlots;

	/// <summary>The guest's own text tag for a New Game with every save slot used (Godot's box shows it).</summary>
	public const string SaveLimitWarning = "GUI_REACHED_SAVE_GAME_LIMIT_WARNING";

	/// <summary>
	/// Applies the guest's own spawn decisions to the list. "Load Game" is spawned only when signed in
	/// with a save (`beq` past its SpawnButton, TU1 0x826E2338), "Language" only above one installed
	/// language (`cmplwi r11,1; ble` TU1 0x826E24EC..0x826E24F0); the language rows are the ones
	/// `sub_826E1C98` spawned under "Language" (<see cref="Languages"/>). <paramref name="spawned"/> is the
	/// main menu's population; an empty one (the menu not built yet) offers neither entry.
	/// </summary>
	public static void ApplySpawned(Engine_FrontEndMenu menu,
		System.Collections.Generic.IReadOnlyList<Engine_UiModel.MenuRow> spawned)
	{
		foreach (Item item in menu.Roots)
		{
			if (item.Name is "Load Game" or "Language")
			{
				item.Available = SpawnedRoot(spawned, item.Name);
			}
		}

		PopulateLanguages(menu, Languages(spawned));
		menu.Relayout();
	}

	/// <summary>Whether the population spawned a top-level row named <paramref name="name"/>.</summary>
	private static bool SpawnedRoot(System.Collections.Generic.IReadOnlyList<Engine_UiModel.MenuRow> spawned, string name)
	{
		foreach (Engine_UiModel.MenuRow row in spawned)
		{
			if (row.IsRoot && row.Name == name)
			{
				return true;
			}
		}

		return false;
	}

	/// <summary>
	/// The installed languages as `sub_826E1C98` spawned them: per row i one
	/// `lhGui_Frontend_SpawnButton(owner, name, label, "", "Language", i, 302, …)` (TU1 0x826E1E88), the
	/// current one marked by SetItemEmphasis(1) (`sub_826E4A08` TU1 0x826E1EFC). The index is the row id
	/// (the 302 dispatch takes it as `a2+8`); the name is the guest's display label when it stated one.
	/// </summary>
	public static System.Collections.Generic.List<Engine_UiModel.Language> Languages(
		System.Collections.Generic.IReadOnlyList<Engine_UiModel.MenuRow> spawned)
	{
		var languages = new System.Collections.Generic.List<Engine_UiModel.Language>();
		foreach (Engine_UiModel.MenuRow row in spawned)
		{
			if (row.Parent == "Language" && row.Name.Length != 0)
			{
				languages.Add(new Engine_UiModel.Language((int)row.Id,
					row.Label.Length != 0 ? row.Label : row.Name, row.Emphasis != 0));
			}
		}

		return languages;
	}

	/// <summary>
	/// Fills "Language" with one child per spawned language (<see cref="Languages"/>), each dispatching
	/// `Language:&lt;index&gt;` and marked when the guest marked it. The same languages in the same order
	/// are RESTATED in place — a language change respawns every row under the new book's labels
	/// (`Language:&lt;id&gt;` ends in the population, gui_screen_stub_frontend_root.cpp), and the folder
	/// standing open keeps its rows and its cursor while their text changes.
	/// </summary>
	private static void PopulateLanguages(Engine_FrontEndMenu menu,
		System.Collections.Generic.IReadOnlyList<Engine_UiModel.Language> languages)
	{
		if (menu.Find("Language") is not { } language)
		{
			return;
		}

		if (SameLanguages(language.Children, languages))
		{
			for (int i = 0; i < languages.Count; ++i)
			{
				Item row = language.Children[i];
				row.Name = languages[i].Name;
				row.TextTag = languages[i].Name;
				row.Emphasised = languages[i].IsCurrent;
			}

			return;
		}

		language.Children.Clear();

		foreach (Engine_UiModel.Language installed in languages)
		{
			language.Children.Add(new Item(installed.Name, installed.Name, "Language")
			{
				Command = $"Language:{installed.Index}",
				Emphasised = installed.IsCurrent,
			});
		}
	}

	/// <summary>Whether the folder already holds these languages, in order, by their row ids.</summary>
	private static bool SameLanguages(System.Collections.Generic.List<Item> rows,
		System.Collections.Generic.IReadOnlyList<Engine_UiModel.Language> languages)
	{
		if (rows.Count != languages.Count)
		{
			return false;
		}

		for (int i = 0; i < rows.Count; ++i)
		{
			if (!string.Equals(rows[i].Command, $"Language:{languages[i].Index}", System.StringComparison.Ordinal))
			{
				return false;
			}
		}

		return true;
	}
}
