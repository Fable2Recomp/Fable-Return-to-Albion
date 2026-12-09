using System;
using System.IO;
using System.Runtime.CompilerServices;
using GdUnit4;
using static GdUnit4.Assertions;

namespace Refii.Tests;

/// <summary>Covers the handoff from rendering the tree atlas to drawing the cards that sample it.</summary>
[TestSuite]
public sealed class TreeCardAtlasPublicationTests
{
    /// <summary>The GPU texture is attached before a material that samples it is notified.</summary>
    [TestCase]
    public void ResizeAttachesAtlasBeforePublishingToMaterials()
    {
        string source = File.ReadAllText(AtlasPath());
        int resize = source.IndexOf("if (resizedTarget.IsValid)", StringComparison.Ordinal);
        AssertThat(resize >= 0).IsTrue();
        int bind = source.IndexOf("new Texture2Drd { TextureRdRid = resizedTarget }", resize, StringComparison.Ordinal);
        int dispatch = source.IndexOf("Callable.From(", resize, StringComparison.Ordinal);
        int swap = source.IndexOf("Texture = texture;", resize, StringComparison.Ordinal);
        int publish = source.IndexOf("resized?.Invoke(jobRows);", resize, StringComparison.Ordinal);
        AssertThat(resize < bind && bind < dispatch && dispatch < swap && swap < publish).IsTrue();
    }

    private static string AtlasPath([CallerFilePath] string source = "") =>
        Path.GetFullPath(Path.Combine(Path.GetDirectoryName(source)!, "../..",
            "src/Engine/level/props/Engine_TreeCardAtlas.cs"));
}
