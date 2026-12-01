using System;
using System.Collections.Generic;
using GdUnit4;
using Refii.Core;
using Refii.Ui;
using static GdUnit4.Assertions;

namespace Refii.Tests;

/// <summary>Verifies cross-platform RAM tier classification, config override precedence, and low-RAM book prebuild gating.</summary>
[TestSuite]
public sealed class EngineMemoryTierTests
{
    [TestCase]
    public void ClassifiesTotalMemoryBytesIntoLowMediumAndHigh()
    {
        AssertThat(Engine_MemoryTier.ClassifyTotalMemoryBytes(0)).IsEqual(MemoryTier.High);
        AssertThat(Engine_MemoryTier.ClassifyTotalMemoryBytes(-1)).IsEqual(MemoryTier.High);
        AssertThat(Engine_MemoryTier.ClassifyTotalMemoryBytes(6L << 30)).IsEqual(MemoryTier.Low);
        AssertThat(Engine_MemoryTier.ClassifyTotalMemoryBytes(Engine_MemoryTier.LowRamThresholdBytes - 1)).IsEqual(MemoryTier.Low);
        AssertThat(Engine_MemoryTier.ClassifyTotalMemoryBytes(Engine_MemoryTier.LowRamThresholdBytes)).IsEqual(MemoryTier.Medium);
        AssertThat(Engine_MemoryTier.ClassifyTotalMemoryBytes(8L << 30)).IsEqual(MemoryTier.Medium);
        AssertThat(Engine_MemoryTier.ClassifyTotalMemoryBytes(Engine_MemoryTier.HighRamThresholdBytes - 1)).IsEqual(MemoryTier.Medium);
        AssertThat(Engine_MemoryTier.ClassifyTotalMemoryBytes(Engine_MemoryTier.HighRamThresholdBytes)).IsEqual(MemoryTier.High);
        AssertThat(Engine_MemoryTier.ClassifyTotalMemoryBytes(16L << 30)).IsEqual(MemoryTier.High);
    }

    [TestCase]
    public void ResolvesLowRamModeWithLegacyFallbackAndPrecedence()
    {
        var empty = new Dictionary<string, string>();
        AssertThat(Engine_MemoryTier.ResolveLowRamMode(empty, lowRamHardware: true)).IsTrue();
        AssertThat(Engine_MemoryTier.ResolveLowRamMode(empty, lowRamHardware: false)).IsFalse();

        var legacyOnly = new Dictionary<string, string> { [Engine_MemoryTier.LegacyLowRamModeKey] = "on" };
        AssertThat(Engine_MemoryTier.ResolveLowRamMode(legacyOnly, lowRamHardware: false)).IsTrue();

        var preferredWins = new Dictionary<string, string>
        {
            [Engine_MemoryTier.LowRamModeKey] = "off",
            [Engine_MemoryTier.LegacyLowRamModeKey] = "on",
        };
        AssertThat(Engine_MemoryTier.ResolveLowRamMode(preferredWins, lowRamHardware: true)).IsFalse();

        var autoFallsBackToHardware = new Dictionary<string, string>
        {
            [Engine_MemoryTier.LowRamModeKey] = "auto",
            [Engine_MemoryTier.LegacyLowRamModeKey] = "off",
        };
        AssertThat(Engine_MemoryTier.ResolveLowRamMode(autoFallsBackToHardware, lowRamHardware: true)).IsTrue();
    }

    [TestCase]
    public void ResolvesEffectiveTierFromHardwareAndLowRamToggle()
    {
        AssertThat(Engine_MemoryTier.ResolveEffectiveTier(MemoryTier.High, isLowRam: true)).IsEqual(MemoryTier.Low);
        AssertThat(Engine_MemoryTier.ResolveEffectiveTier(MemoryTier.Medium, isLowRam: true)).IsEqual(MemoryTier.Low);
        AssertThat(Engine_MemoryTier.ResolveEffectiveTier(MemoryTier.Low, isLowRam: false)).IsEqual(MemoryTier.Medium);
        AssertThat(Engine_MemoryTier.ResolveEffectiveTier(MemoryTier.Medium, isLowRam: false)).IsEqual(MemoryTier.Medium);
        AssertThat(Engine_MemoryTier.ResolveEffectiveTier(MemoryTier.High, isLowRam: false)).IsEqual(MemoryTier.High);
    }

    [TestCase]
    public void UiBookPrebuildHonorsCoreBooksAndLowRamGate()
    {
        AssertThat(Engine_UiBookPrebuild.Wants("pause", lowRam: false)).IsTrue();
        AssertThat(Engine_UiBookPrebuild.Wants("items", lowRam: false)).IsTrue();
        AssertThat(Engine_UiBookPrebuild.Wants("abilities", lowRam: false)).IsFalse();
        AssertThat(Engine_UiBookPrebuild.Wants("pause", lowRam: true)).IsFalse();
        AssertThat(Engine_UiBookPrebuild.Wants("items", lowRam: true)).IsFalse();
    }
}
