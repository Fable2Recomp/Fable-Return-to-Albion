namespace Refii.Tests;

using System.Collections.Generic;
using GdUnit4;
using Godot;
using Refii.Core;
using Refii.Ui;
using static GdUnit4.Assertions;

[TestSuite]
public sealed class Engine_HudLayoutGroupsOnlyTests
{
    private static void AddStringAttr(Engine_BgfDocument doc, int ordinal, string attributeName, string value)
    {
        BgfElement el = doc.Elements[ordinal];
        var attrs = new List<BgfAttribute>(el.Attributes ?? System.Array.Empty<BgfAttribute>())
        {
            new(Engine_GameHash.AttributeId(attributeName), BgfValueType.String,
                unchecked((uint)Engine_BgfEdit.StringIndex(doc, value))),
        };
        el.Attributes = attrs.ToArray();
    }

    private static (Engine_UiScreen Screen, Engine_UiBindings Bindings, Engine_HudLayout.GroupSubtree[] Groups) BuildFixture()
    {
        Engine_BgfDocument doc = Engine_BgfEdit.NewDocument("Scene", 1280, 720, true);
        int weddingPicker = Engine_BgfEdit.AddChild(doc, 0, "WeddingPicker");
        int medium1 = Engine_BgfEdit.AddChild(doc, weddingPicker, "Medium1");
        int titleText = Engine_BgfEdit.AddChild(doc, medium1, "Title");

        doc.Elements[weddingPicker].Type = BgfElementType.Component;
        AddStringAttr(doc, weddingPicker, "SlideToggleName", "WeddingGUI");

        doc.Elements[medium1].Type = BgfElementType.Component;

        doc.Elements[titleText].Type = BgfElementType.Text;
        AddStringAttr(doc, titleText, "TextName", "WeddingTitle");

        Engine_BgfWriter.Recount(doc);
        byte[] bytes = Engine_BgfWriter.Write(doc);
        Engine_UiScreen screen = Engine_UiScreen.Parse("compweddingpicker", bytes, facBytes: null);
        Engine_UiBindings bindings = Engine_UiBindings.Read(screen.Document);

        var groups = new[]
        {
            new Engine_HudLayout.GroupSubtree("Medium1", "Frame_compweddingpicker", null, 0f, false, Parent: "WeddingPicker", AnyNode: true),
        };
        return (screen, bindings, groups);
    }

    [TestCase]
    public void TestGroupsOnlySkipsNonGroupBindingsAndHasNoNestingClashes()
    {
        (Engine_UiScreen screen, Engine_UiBindings bindings, Engine_HudLayout.GroupSubtree[] groups) = BuildFixture();

        Engine_HudLayout layout = Engine_HudLayout.FromBindings(screen, bindings, wide: null, groups: groups, groupsOnly: true);

        AssertThat(layout.Pieces.Count).IsEqual(1);
        AssertThat(layout.Pieces[0].Id).IsEqual("group.Frame_compweddingpicker.Medium1");
        AssertThat(Engine_HudLayout.FindNestingClashes(screen, layout.Pieces).Count).IsEqual(0);
    }

    [TestCase]
    public void TestFindNestingClashesDetectsAncestorBindingOverChildGroup()
    {
        (Engine_UiScreen screen, _, _) = BuildFixture();
        var pieces = new List<Engine_HudLayout.Piece>
        {
            new("slidetoggle.WeddingGUI.WeddingPicker", "WeddingPicker", new Engine_HudLayout.Anchor(0.5f, 0.5f), Vector2.Zero, ElementOrdinal: 1),
            new("group.Frame_compweddingpicker.Medium1", "Medium1", new Engine_HudLayout.Anchor(0.5f, 0.5f), Vector2.Zero, ElementOrdinal: 2),
        };

        List<string> clashes = Engine_HudLayout.FindNestingClashes(screen, pieces);

        AssertThat(clashes.Count).IsEqual(1);
        AssertThat(clashes[0]).IsEqual("slidetoggle.WeddingGUI.WeddingPicker contains group.Frame_compweddingpicker.Medium1");
    }
}
