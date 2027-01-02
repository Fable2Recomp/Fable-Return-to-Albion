using System.Collections.Generic;
using GdUnit4;
using Refii.Titles.Fable2;
using Refii.Ui;
using static GdUnit4.Assertions;

namespace Refii.Tests;

/// <summary>
/// Headless unit tests for Screen 16 (Clothing &amp; Dye UI) host-driven layout rules and
/// live-instance tracking in <see cref="Fable2PageProviders"/> and <see cref="Engine_UiItemPage"/>.
/// </summary>
[TestSuite]
public sealed class Fable2ItemBookUiTests
{
    private const uint EquipmentScreenId = 16u;
    private const uint GiftScreenId = 25u;

    [TestCase]
    public void IsEquipmentDyeMode_DetectsSlideAndPrompt()
    {
        var slideFill = new Engine_UiPageFills.Fill();
        slideFill.Slides[Fable2PageProviders.EquipmentFooterPath] = 3;
        AssertThat(Fable2PageProviders.IsEquipmentDyeMode(slideFill)).IsTrue();

        var promptFill = new Engine_UiPageFills.Fill();
        promptFill.Texts[Fable2PageProviders.EquipmentDyePromptPath] = "Apply secondary dye.";
        AssertThat(Fable2PageProviders.IsEquipmentDyeMode(promptFill)).IsTrue();

        var normalFill = new Engine_UiPageFills.Fill();
        normalFill.Slides[Fable2PageProviders.EquipmentFooterPath] = 2;
        normalFill.Texts[Fable2PageProviders.EquipmentDyePromptPath] = string.Empty;
        AssertThat(Fable2PageProviders.IsEquipmentDyeMode(normalFill)).IsFalse();
    }

    [TestCase]
    public void ApplyItemBookRowSwitches_HandlesDyeModeNormalModeAndIconlessRows()
    {
        // Dye mode: hides TypeSpecific.Info while keeping secondary dye prompt/button.
        var dyeFill = new Engine_UiPageFills.Fill();
        dyeFill.Slides[Fable2PageProviders.EquipmentFooterPath] = 3;
        dyeFill.Shown[Fable2PageProviders.EquipmentInfoPath] = true;
        dyeFill.Shown[Fable2PageProviders.EquipmentDyePromptPath] = true;
        dyeFill.Shown[Fable2PageProviders.EquipmentDyeButtonPath] = true;
        dyeFill.Shown[Fable2PageProviders.EquipmentItemImagePath] = true;

        var dyeActive = new Dictionary<string, bool>();
        Fable2PageProviders.ApplyItemBookRowSwitches(dyeActive, EquipmentScreenId, dyeFill, hasIcon: true, isGiftGold: false);
        AssertThat(dyeActive[Fable2PageProviders.EquipmentInfoPath]).IsFalse();
        AssertThat(dyeActive[Fable2PageProviders.EquipmentDyePromptPath]).IsTrue();
        AssertThat(dyeActive[Fable2PageProviders.EquipmentDyeButtonPath]).IsTrue();
        AssertThat(dyeActive[Fable2PageProviders.EquipmentItemImagePath]).IsTrue();

        // Normal mode: preserves TypeSpecific.Info and hides Footer.Select.Dye + icon_button_y ([R]).
        var normalFill = new Engine_UiPageFills.Fill();
        normalFill.Slides[Fable2PageProviders.EquipmentFooterPath] = 2;
        normalFill.Shown[Fable2PageProviders.EquipmentInfoPath] = true;
        normalFill.Shown[Fable2PageProviders.EquipmentDyePromptPath] = true;
        normalFill.Shown[Fable2PageProviders.EquipmentDyeButtonPath] = true;

        var normalActive = new Dictionary<string, bool>();
        Fable2PageProviders.ApplyItemBookRowSwitches(normalActive, EquipmentScreenId, normalFill, hasIcon: true, isGiftGold: false);
        AssertThat(normalActive[Fable2PageProviders.EquipmentInfoPath]).IsTrue();
        AssertThat(normalActive[Fable2PageProviders.EquipmentDyePromptPath]).IsFalse();
        AssertThat(normalActive[Fable2PageProviders.EquipmentDyeButtonPath]).IsFalse();

        // Pre-fill on Screen 16 still suppresses stray [R] prompt/button.
        var preFillActive = new Dictionary<string, bool>();
        Fable2PageProviders.ApplyItemBookRowSwitches(preFillActive, EquipmentScreenId, stated: null, hasIcon: false, isGiftGold: false);
        AssertThat(preFillActive[Fable2PageProviders.EquipmentDyePromptPath]).IsFalse();
        AssertThat(preFillActive[Fable2PageProviders.EquipmentDyeButtonPath]).IsFalse();
        AssertThat(preFillActive[Fable2PageProviders.ItemImagePath]).IsFalse();
        AssertThat(preFillActive[Fable2PageProviders.EquipmentItemImagePath]).IsFalse();

        // Iconless row (e.g. Hair / No Coat): forces ItemImage hidden even if guest stated Shown = true.
        var iconlessActive = new Dictionary<string, bool>();
        Fable2PageProviders.ApplyItemBookRowSwitches(iconlessActive, EquipmentScreenId, dyeFill, hasIcon: false, isGiftGold: false);
        AssertThat(iconlessActive[Fable2PageProviders.ItemImagePath]).IsFalse();
        AssertThat(iconlessActive[Fable2PageProviders.EquipmentItemImagePath]).IsFalse();

        // Gift Gold supplies its own bag icon via ItemBookProvider.Textures -> must not force hide.
        var giftActive = new Dictionary<string, bool>();
        Fable2PageProviders.ApplyItemBookRowSwitches(giftActive, GiftScreenId, stated: null, hasIcon: false, isGiftGold: true);
        AssertThat(giftActive.ContainsKey(Fable2PageProviders.ItemImagePath)).IsFalse();
    }

    [TestCase]
    public void StatedItemInstanceAndValues_UseLiveRecordAndBlankDyeInfo()
    {
        Engine_UiPageFills.Reset();
        try
        {
            var args = new List<Engine_UiModel.GuiNativeArgument>
            {
                new(Engine_UiModel.GuiNativeArgumentKind.String, "16"),
                new(Engine_UiModel.GuiNativeArgumentKind.String, "row"),
                new(Engine_UiModel.GuiNativeArgumentKind.String, "43"),
                new(Engine_UiModel.GuiNativeArgumentKind.String, "record"),
                new(Engine_UiModel.GuiNativeArgumentKind.String, "item"),
                new(Engine_UiModel.GuiNativeArgumentKind.String, "42AABBCC"),
                new(Engine_UiModel.GuiNativeArgumentKind.String, "slide"),
                new(Engine_UiModel.GuiNativeArgumentKind.String, Fable2PageProviders.EquipmentFooterPath),
                new(Engine_UiModel.GuiNativeArgumentKind.String, "3"),
                new(Engine_UiModel.GuiNativeArgumentKind.String, "text"),
                new(Engine_UiModel.GuiNativeArgumentKind.String, Fable2PageProviders.EquipmentInfoPath),
                new(Engine_UiModel.GuiNativeArgumentKind.String, "Attractiveness: 15.0%"),
            };
            Engine_UiPageFills.Filled(new Engine_UiModel.GuiNativeCall("@PageFill", args));

            var splitRow = new Engine_UiExpandableMenu.Item
            {
                Name = "INV_ITEM_CLOTHES_POSH_MALE_COAT_NAME",
                EventType = 84,
                IdLow = 43,
                IdHigh = 0,
                Instance = 0x42000001u,
            };
            AssertThat(Engine_UiItemPage.StatedItemInstance(EquipmentScreenId, splitRow)).IsEqual(0x42AABBCCu);

            IReadOnlyDictionary<string, string> values = Engine_UiItemPage.StatedValues(EquipmentScreenId, splitRow);
            AssertThat(values[Fable2PageProviders.EquipmentInfoPath]).IsEqual(string.Empty);

            var unstatedRow = new Engine_UiExpandableMenu.Item
            {
                Name = "INV_ITEM_CLOTHES_ASSASSIN_COAT_NAME",
                EventType = 84,
                IdLow = 99,
                IdHigh = 0,
                Instance = 0x42000077u,
            };
            AssertThat(Engine_UiItemPage.StatedItemInstance(EquipmentScreenId, unstatedRow)).IsEqual(0x42000077u);
        }
        finally
        {
            Engine_UiPageFills.Reset();
        }
    }

    [TestCase]
    public void ClothingHeading_KeepsThePageForTheMannequinWithoutItsFooter()
    {
        IReadOnlyDictionary<string, bool> clothing = HeadingPage(EquipmentScreenId);
        AssertThat(clothing["Foreground.Book.Pages.Page1"]).IsTrue();
        AssertThat(clothing[Fable2PageProviders.EquipmentFooterPath]).IsFalse();

        AssertThat(HeadingPage(GiftScreenId)["Foreground.Book.Pages.Page1"]).IsFalse();
    }

    private static IReadOnlyDictionary<string, bool> HeadingPage(uint screenId)
    {
        Fable2PageProviders.Register();
        Fable2PageProviders.BookPage = 0;
        var heading = new Engine_UiExpandableMenu.Item
        {
            Name = "Outfits",
            EventType = (int)Engine_UiMenuConstants.EventType.Submenu,
        };

        return Engine_UiPageProviders.Find(Fable2PageProviders.ItemBook)!.Active(new Engine_UiPageContext
        {
            ScreenId = screenId,
            Row = heading,
            Vitals = default,
            Hero = default,
            Crime = default,
            Sliders = default,
            Strings = null,
        });
    }
}
