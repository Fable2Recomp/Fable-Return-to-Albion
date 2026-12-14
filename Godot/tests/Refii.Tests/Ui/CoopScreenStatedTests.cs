namespace Refii.Tests.Ui;

using System.Collections.Generic;
using GdUnit4;
using static GdUnit4.Assertions;
using Refii.Titles.Fable2;
using Refii.Ui;

/// <summary>
/// The ported co-op screen's statements (gui_screen_stub_coop.cpp) as Godot takes them, and the pages
/// composed from them (<see cref="Engine_UiCoopPage"/>): no value comes from a sample of the guest.
/// </summary>
[TestSuite]
public class CoopScreenStatedTests
{
	private static Engine_UiModel.GuiNativeCall Call(string name, params string[] arguments)
	{
		var list = new List<Engine_UiModel.GuiNativeArgument>();
		foreach (string argument in arguments)
		{
			list.Add(new Engine_UiModel.GuiNativeArgument(Engine_UiModel.GuiNativeArgumentKind.String, argument));
		}

		return new Engine_UiModel.GuiNativeCall(name, list);
	}

	private static Engine_UiCoopStated.State Enter(string screen = "40001000", string hero = "0")
	{
		Engine_UiCoopStated.Enter(Call("@Coop.Enter", screen, "0", "1", hero, "0", "0", "0", "0", "1"));
		return Engine_UiCoopStated.Current!.Value;
	}

	private static Engine_UiCoopPage.Statements Page() =>
		Engine_UiCoopPage.Compute(Engine_UiCoopStated.Current!.Value, null, "Pat", false);

	[TestCase]
	public void ThePromptsAreTheWritersFourAnswers()
	{
		Enter();
		Engine_UiCoopStated.Prompt(Call("@Coop.Prompts", "40001000", "2", "0", "1", "0"));
		Engine_UiCoopStated.Prompts prompt = Engine_UiCoopStated.Current!.Value.Prompt;
		AssertThat(prompt.Source).IsEqual(2);
		AssertThat(prompt.SaveChosen).IsFalse();
		AssertThat(prompt.SignedIn).IsTrue();
		AssertThat(prompt.AskSignIn).IsFalse();
	}

	[TestCase]
	public void TheEnterKeepsThePromptsItsOwnWriterStatedBeforeIt()
	{
		Engine_UiCoopStated.Prompt(Call("@Coop.Prompts", "40002000", "1", "1", "0", "1"));
		Engine_UiCoopStated.Connecting(Call("@Coop.Connecting", "40002000", "1"));
		Engine_UiCoopStated.State state = Enter("40002000");
		AssertThat(state.Prompt.Source).IsEqual(1);
		AssertThat(state.Prompt.AskSignIn).IsTrue();
		AssertThat(state.Connecting).IsTrue();
		Engine_UiCoopStated.Connecting(Call("@Coop.Connecting", "40002000", "0"));
		AssertThat(Engine_UiCoopStated.Current!.Value.Connecting).IsFalse();
	}

	[TestCase]
	public void ASignedInPlayerTwoWithNoSaveChosenIsAskedForOne()
	{
		Enter();
		Engine_UiCoopStated.Prompt(Call("@Coop.Prompts", "40001000", "2", "0", "1", "0"));
		Engine_UiCoopPage.Statements page = Page();
		AssertThat(page.Slides["Foreground.RightPage.buttons"]).IsEqual(2);
		AssertThat(page.Slides["Foreground.RightPage.ProfileSelector"]).IsEqual(2);
		AssertThat(page.Values["Foreground.RightPage.buttons.LoadGroup.LoadText"]).IsEqual("GUI_BUTTONS_SELECT_SAVE");

		Engine_UiCoopStated.Accepted(Call("@Coop.Accepted", "40001090", "Foreground.RightPage.", "1"));
		AssertThat(Page().Slides["Foreground.RightPage.buttons"]).IsEqual(3);
		AssertThat(Page().Opacities["Foreground.RightPage.buttons.AcceptGroup"]).IsEqual(0.5f);
	}

	[TestCase]
	public void LocalPlayerTwoWithNoProfileIsOfferedPlayerOnesSavesOrTheSignIn()
	{
		Enter();
		Engine_UiCoopStated.Prompt(Call("@Coop.Prompts", "40001000", "1", "0", "0", "1"));
		Engine_UiCoopPage.Statements page = Page();
		AssertThat(page.Slides["Foreground.RightPage.buttons"]).IsEqual(1);
		AssertThat(page.Slides["Foreground.RightPage.ProfileSelector"]).IsEqual(3);
		AssertThat(page.Active["Foreground.RightPage.buttons.LoadGroup.LoadButton"]).IsTrue();

		Engine_UiCoopStated.Prompt(Call("@Coop.Prompts", "40001000", "0", "0", "0", "1"));
		AssertThat(Page().Slides["Foreground.RightPage.ProfileSelector"]).IsEqual(4);
		Engine_UiCoopStated.Prompt(Call("@Coop.Prompts", "40001000", "0", "0", "0", "0"));
		AssertThat(Page().Slides["Foreground.RightPage.ProfileSelector"]).IsEqual(5);
	}

	[TestCase]
	public void TheConnectingLineHidesTheRightPageAndNamesThePartner()
	{
		Enter();
		Engine_UiCoopStated.Connecting(Call("@Coop.Connecting", "40001000", "1"));
		Engine_UiCoopPage.Statements page = Page();
		AssertThat(page.Slides["Foreground.Connecting.Text"]).IsEqual(2);
		AssertThat(page.Values["Foreground.Connecting.Text.Connecting"]).IsEqual("GUI_SCREEN_COOP_CONNECTING_TO_X");
		AssertThat(page.Active["Foreground.RightPage.buttons"]).IsFalse();
		Engine_UiCoopStated.Connecting(Call("@Coop.Connecting", "40001000", "0"));
		AssertThat(Page().Slides["Foreground.Connecting.Text"]).IsEqual(1);
	}

	[TestCase]
	public void TheEnterStatesTheRoleThePlayersAndTheirUsers()
	{
		Engine_UiCoopStated.Enter(Call("@Coop.Enter", "40003000", "2", "1", "0", "1", "1", "0", "-1", "0"));
		Engine_UiCoopStated.Entered entered = Engine_UiCoopStated.Current!.Value.Enter;
		AssertThat(entered.Role).IsEqual(2);
		AssertThat(entered.PlayerTwo).IsTrue();
		AssertThat(entered.Hero).IsFalse();
		AssertThat(entered.Child).IsTrue();
		AssertThat(entered.ChildLevel).IsTrue();
		AssertThat(entered.UserOne).IsEqual(-1);
		AssertThat(entered.UserTwo).IsEqual(0);
	}

	[TestCase]
	public void ThePeerAndTheExitAreStated()
	{
		Enter();
		AssertThat(Engine_UiCoopStated.Current!.Value.Peer).IsFalse();
		Engine_UiCoopStated.Peer(Call("@Coop.Peer", "40001000", "1"));
		AssertThat(Engine_UiCoopStated.Current!.Value.Peer).IsTrue();
		Engine_UiCoopStated.PickerShown(Call("@CoopPicker.Shown", "40001000", "1"));
		Engine_UiCoopStated.Exit(Call("@Coop.Exit", "40001000"));
		AssertThat(Engine_UiCoopStated.Current!.Value.PickerOpen).IsFalse();
	}

	[TestCase]
	public void AChildAwayFromItsLevelHasTheWeaponRowsOff()
	{
		Engine_UiCoopStated.Enter(Call("@Coop.Enter", "40004000", "0", "1", "0", "1", "1", "0", "0", "1"));
		Engine_UiCoopPage.Statements page = Page();
		AssertThat(page.Slides["Foreground.RightPage.Pickbox.pickbox2"]).IsEqual(3);
		AssertThat(page.Slides["Foreground.RightPage.Pickbox.pickbox3"]).IsEqual(3);
		AssertThat(page.Slides["Foreground.RightPage.Pickbox.pickbox1"]).IsNotEqual(3);
		Enter();
		AssertThat(Page().Slides["Foreground.RightPage.Pickbox.pickbox2"]).IsNotEqual(3);
	}

	[TestCase]
	public void TheCancelGroupsLightOnlyForAHeroPlayerTwo()
	{
		Enter();
		AssertThat(Page().Opacities.ContainsKey("Foreground.LeftPage.buttons.CancelGroup")).IsFalse();
		Enter(hero: "1");
		Engine_UiCoopStated.Accepted(Call("@Coop.Accepted", "40001020", "Foreground.LeftPage.", "1"));
		AssertThat(Page().Opacities["Foreground.LeftPage.buttons.CancelGroup"]).IsEqual(1f);
		AssertThat(Page().Opacities["Foreground.RightPage.buttons.CancelGroup"]).IsEqual(0.5f);
	}
}
