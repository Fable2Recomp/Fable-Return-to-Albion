using GdUnit4;
using Refii.Core;
using Refii.Ui;
using static GdUnit4.Assertions;

namespace Refii.Tests;

/// <summary>A mobile shell's quit rows say they close the game; desktop keeps its words.</summary>
[TestSuite]
public sealed class AndroidMenuWordsTests
{
    [TestCase]
    public void TestAPhoneQuitsTheGameNotToADesktop()
    {
        Engine_Title f2 = Engine_Title.Fable2;
        AssertThat(Engine_UiHostLabels.Resolve("Quit to Desktop", true, f2)).IsEqual("Quit Game");
        AssertThat(Engine_UiHostLabels.Resolve("Save and Quit to Desktop", true, f2)).IsEqual("Save and Quit Game");
        AssertThat(Engine_UiHostLabels.Resolve("Quit to Desktop and Don't Save", true, f2)).IsEqual("Quit Game and Don't Save");
        AssertThat(Engine_UiHostLabels.Resolve("Quit to Desktop", false, f2)).IsEqual("Quit to Desktop");
        AssertThat(Engine_UiHostLabels.Resolve("Quit to Title", true, f2)).IsEqual("Quit to Title");
    }

    [TestCase]
    public void TestFable3KeepsItsOwnLabelsOnAPhone()
    {
        AssertThat(Engine_UiHostLabels.Resolve("Quit to Desktop", true, Engine_Title.Fable3)).IsEqual("Quit to Desktop");
        AssertThat(Engine_TitleGame.For(Engine_Title.Fable3).MobileHostLabels.Count).IsEqual(0);
    }
}
