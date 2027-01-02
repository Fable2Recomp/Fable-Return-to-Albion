using System;

namespace Refii.Ui;

/// <summary>
/// Which owned books are built ahead of their first open, behind the loading screen
/// (<see cref="Engine_UiBookSet.PrebuildOne"/>). Every platform prebuilds only the pause book,
/// the Items book and the world map's, and every other screen's book is built the first time it
/// opens; on the
/// low-memory tier even those wait until first opened.
/// </summary>
/// <remarks>
/// Prebuilding every book with chrome (24 in Fable 2) whether or not the player ever opens its
/// screen cost ~1 GB of native/managed heap on devices that are short of memory. Built on demand,
/// pause, Items and the world map open immediately everywhere except in the low-memory tier, where
/// even their first open waits to save memory during world loads.
/// </remarks>
public static class Engine_UiBookPrebuild
{
    private static readonly string[] CoreBooks = { "pause", "items", "worldmap" };

    /// <summary>True when the book of the screen template <paramref name="name"/> is built behind the loading screen.</summary>
    public static bool Wants(string name) => Wants(name, Refii.Core.Engine_MemoryTier.IsLowRam);

    internal static bool Wants(string name, bool lowRam) =>
        !lowRam && Array.IndexOf(CoreBooks, name) >= 0;
}
