using GdUnit4;
using Refii.Ui;
using static GdUnit4.Assertions;

namespace Refii.Tests;

/// <summary>
/// The loading screens' game-frame picture (<see cref="Engine_UiLoadingStill"/>): one mechanism for Fable 2's save
/// picture and Fable 3's screenshot kinds, each taken with the title's UI layer and the loading layer out of the frame.
/// </summary>
[TestSuite]
public sealed class LoadingStillTests
{
	[TestCase]
	public void OnlyTheLatestStillLands()
	{
		AssertThat(Engine_UiLoadingStill.Lands(3, 3)).IsTrue();
		// A newer still, or a drop when the screen went, moved the count on: the frame-end callback takes nothing.
		AssertThat(Engine_UiLoadingStill.Lands(3, 4)).IsFalse();
	}

	[TestCase]
	public void BothTitlesTakeTheirPictureThroughTheSharedStill()
	{
		string fable2 = RepoSourceHelper.ReadGodotFile("src/Titles/Fable2/game/GameLoadingScreen.cs");
		AssertThat(fable2).Contains("Engine_UiLoadingStill.Take(this, new[] { _layer }");
		AssertThat(fable2.Contains("GetTexture()?.GetImage()")).IsFalse();
		string fable2Ui = RepoSourceHelper.ReadGodotFile("src/Titles/Fable2/game/GameUi.cs");
		AssertThat(fable2Ui).Contains("bool wantUiVisible = !Refii.Ui.Engine_UiLoadingStill.Taking;");

		string fable3 = RepoSourceHelper.ReadGodotFile("src/Titles/Fable3/Fable3LoadingScreen.cs");
		AssertThat(fable3).Contains("Engine_UiLoadingStill.Take(this, OutOfTheStill");
		AssertThat(fable3.Contains("GetTexture()?.GetImage()")).IsFalse();
		string fable3Title = RepoSourceHelper.ReadGodotFile("src/Titles/Fable3/Fable3Title.cs");
		AssertThat(fable3Title).Contains("OutOfTheStill = new[] { layer, loading }");
	}
}
