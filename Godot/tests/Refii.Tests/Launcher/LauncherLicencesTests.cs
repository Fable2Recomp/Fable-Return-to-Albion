namespace Refii.Tests.Launcher;

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using GdUnit4;
using static GdUnit4.Assertions;
using Refii.Core;
using Refii.Launcher;
using Refii.Launcher.Core;

/// <summary>Verifies how the launcher's Licences page cuts up the shipped notices.</summary>
[TestSuite]
public class LauncherLicencesTests
{
    [TestCase]
    public void TestTheFableTwoScreenHasALicencesTab()
    {
        AssertThat(LauncherTitleScreen.For(Engine_Title.Fable2).InfoTabs.Any(t => t.Source == LauncherInfoSource.Licences)).IsTrue();
    }

    [TestCase]
    public void TestSectionsAndComponentsAreCutAtTheirRulers()
    {
        string section = new('=', 100);
        string rule = new('-', 100);
        string notices = $"Introduction\n\n{section}\n1. LIBRARIES\n{section}\n\n{rule}\nOne <url> -- MIT\nTwo -- MIT\n\nText A\n\nText B\n" +
            $"\n\n{section}\n2. ENGINE\n{section}\n\nOverview\n{rule}\nLicense: Zlib\n\nText C\n";

        IReadOnlyList<LauncherLicences.Page> pages = LauncherLicences.Split(notices, out string introduction);

        AssertThat(introduction).IsEqual("Introduction");
        AssertThat(pages.Count).IsEqual(4);
        AssertThat(pages[0]).IsEqual(new LauncherLicences.Page("1. LIBRARIES", string.Empty, true));
        AssertThat(pages[1]).IsEqual(new LauncherLicences.Page("One <url> -- MIT\nTwo -- MIT", "Text A\n\nText B", false));
        AssertThat(pages[2]).IsEqual(new LauncherLicences.Page("2. ENGINE", "Overview", true));
        AssertThat(pages[3]).IsEqual(new LauncherLicences.Page("License: Zlib", "Text C", false));
    }

    [TestCase]
    public void TestTheShippedNoticesKeepEveryLine()
    {
        string notices = File.ReadAllText(Path.Combine(RepoSourceHelper.RepoRoot, "THIRD_PARTY_NOTICES.txt"));

        IReadOnlyList<LauncherLicences.Page> pages = LauncherLicences.Split(notices, out string introduction);

        AssertThat(introduction).Contains("This product includes software developed by in <in@fishtank.com>.");
        AssertThat(pages.Count(p => p.IsSection)).IsEqual(5);
        AssertThat(pages.All(p => p.Title.Length != 0 && (p.IsSection || p.Text.Length != 0))).IsTrue();
        string shown = introduction + string.Concat(pages.Select(p => p.Title + p.Text));
        AssertThat(Letters(shown)).IsEqual(Letters(notices.Replace(new string('=', 100), string.Empty, StringComparison.Ordinal)
            .Replace(new string('-', 100), string.Empty, StringComparison.Ordinal)));
    }

    private static string Letters(string text) => string.Concat(text.Where(c => !char.IsWhiteSpace(c)));
}
