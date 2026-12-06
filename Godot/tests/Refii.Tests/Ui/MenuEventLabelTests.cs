namespace Refii.Tests.Ui;

using GdUnit4;
using static GdUnit4.Assertions;
using Refii.Ui;

/// <summary>
/// The debug channel's `menu event` lookup (Engine_UiExpandableMenu.VisibleNamed): the row's name
/// first, then its stated label, then the label a player sees, case-insensitive.
/// </summary>
[TestSuite]
public class MenuEventLabelTests
{
	private static Engine_UiExpandableMenu Pause()
	{
		var menu = new Engine_UiExpandableMenu();
		menu.Add("SaveAndQuit").TextTag = "TEXT_SAVE_AND_QUIT";
		Engine_UiExpandableMenu.Item options = menu.Add("Options");
		options.TextTag = "TEXT_OPTIONS";
		options.StatedLabel = "Options";
		menu.Add("Save and Quit").TextTag = "TEXT_OTHER";
		return menu;
	}

	private static string Book(string tag) => tag switch
	{
		"TEXT_SAVE_AND_QUIT" => "Save and Quit",
		"TEXT_OTHER" => "Something Else",
		_ => tag,
	};

	[TestCase]
	public void TheOnScreenLabelFindsARowWithOnlyATag()
	{
		Engine_UiExpandableMenu menu = Pause();
		AssertThat(menu.VisibleNamed("save AND quit", 0, 0, Book)?.Name).IsEqual("SaveAndQuit");
		AssertThat(menu.VisibleNamed("TEXT_SAVE_AND_QUIT", 0, 0)?.Name).IsEqual("SaveAndQuit");
		AssertThat(menu.VisibleNamed("options", 0, 0, Book)?.Name).IsEqual("Options");
	}

	[TestCase]
	public void TheNameStillWinsOverALabel()
	{
		Engine_UiExpandableMenu menu = Pause();
		AssertThat(menu.VisibleNamed("SaveAndQuit", 0, 0, Book)?.Name).IsEqual("SaveAndQuit");
		AssertThat(menu.VisibleNamed("Save and Quit", 0, 0, Book)?.Name).IsEqual("Save and Quit");
		AssertThat(menu.VisibleNamed("Nowhere", 0, 0, Book)).IsNull();
	}
}
