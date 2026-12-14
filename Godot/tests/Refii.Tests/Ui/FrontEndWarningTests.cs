namespace Refii.Tests.Ui;

using System.Linq;
using GdUnit4;
using static GdUnit4.Assertions;
using Refii.Titles.Fable2;
using Refii.Ui;

/// <summary>
/// THE FRONT END'S STATED WARNINGS (hooks/frontend_warning.cpp): `@FrontEnd.Warning` as Godot keeps it,
/// and the answer lever in the form the pump parses (`FrontEndWarningAnswer:&lt;id&gt;:&lt;code&gt;`).
/// </summary>
[TestSuite]
public class FrontEndWarningTests
{
	private static Engine_UiModel.GuiNativeCall Call(params string[] texts) =>
		new("@FrontEnd.Warning",
			texts.Select(t => new Engine_UiModel.GuiNativeArgument(Engine_UiModel.GuiNativeArgumentKind.String, t)).ToArray());

	[TestCase]
	public void AWarningIsKeptAsStated()
	{
		var stated = new Engine_FrontEndStated();
		stated.RaiseWarning(Call("3", "menu", "OK", "You have reached the limit.", "1", "0", "card", "list"));

		AssertThat(stated.Warnings.Count).IsEqual(1);
		Engine_FrontEndStated.Warning w = stated.Warnings[0];
		AssertThat(w.Id).IsEqual(3);
		AssertThat(w.Title).IsFalse();
		AssertThat(w.Ok).IsEqual("OK");
		AssertThat(w.Body).IsEqual("You have reached the limit.");
		AssertThat(w.Cancel).IsTrue();
		AssertThat(w.Offer).IsFalse();
		AssertThat(w.OnAccept).IsEqual("card");
		AssertThat(w.OnCancel).IsEqual("list");
	}

	[TestCase]
	public void AnAnswerForgetsItExceptTheOffer()
	{
		var stated = new Engine_FrontEndStated();
		stated.RaiseWarning(Call("1", "title", "OK", "Downloadable content", "0", "1", "stay", "stay"));
		stated.Answered(1, 38);
		AssertThat(stated.Warnings.Count).IsEqual(1);
		stated.Answered(1, 36);
		AssertThat(stated.Warnings.Count).IsEqual(0);
	}

	[TestCase]
	public void AWarningWithoutAnIdIsNotKept()
	{
		var stated = new Engine_FrontEndStated();
		stated.RaiseWarning(Call("0", "title", "OK", "x", "0", "0", "stay", "stay"));
		stated.RaiseWarning(Call("x", "title", "OK", "x", "0", "0", "stay", "stay"));
		AssertThat(stated.Warnings.Count).IsEqual(0);
	}

	[TestCase]
	public void TheAnswerLeverCarriesIdAndCode()
	{
		AssertThat(Fable2FrontEndLevers.WarningAnswer(7, 36)).IsEqual("FrontEndWarningAnswer:7:36");
		AssertThat(Fable2FrontEndLevers.WarningAnswer(12, 38)).IsEqual("FrontEndWarningAnswer:12:38");
	}
}
