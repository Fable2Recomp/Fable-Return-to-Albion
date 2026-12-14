namespace Refii.Tests.Save;

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.RegularExpressions;
using GdUnit4;
using static GdUnit4.Assertions;
using Refii.Save;
using Refii.Titles.Fable2;

/// <summary>
/// NO CODE OF OURS OPENS A GAME SAVE FILE FOR WRITING (user, 2026-11-30: "anything Refii belongs in our own
/// files, anything original belongs in the original files"). The game's own code writes mainsave.bin,
/// failquestsave.bin, herosave.bin and the rest; ours writes refii_player.txt, refii_blob_*.bin and
/// refii_save.json beside them. Pinned from the sources: the readers of the game's format have no writer,
/// and no source that names a game file writes a file, but the two that move or copy whole files the game
/// wrote and never change a byte of them.
/// </summary>
[TestSuite]
public class SaveFilesNeverWrittenTests
{
	/// <summary>The game's own files in a save folder (the names its save manager builds: g_SaveName_*).</summary>
	private static readonly string[] GameFiles = { "mainsave", "failquestsave", "herosave", "texturemorphs", "saveuid" };

	/// <summary>A game file by its name, or by the constants our code keeps it in.</summary>
	private static readonly Regex NamesAGameFile = new(
		@"""(" + string.Join("|", GameFiles) + @")\.bin""", RegexOptions.IgnoreCase | RegexOptions.Compiled);

	private static readonly Regex NamesAGameFileConstant = new(@"\b(MainSave|FailQuestSave|HeroSave)\b", RegexOptions.Compiled);

	private static readonly Regex WritesAFile = new(
		@"File\.(WriteAll|AppendAll|Copy|Move|Create|Open\b|OpenWrite|Replace)|FileMode\.(Create|CreateNew|OpenOrCreate|Append|Truncate)|FileAccess\.(Write|ReadWrite)|new\s+StreamWriter\s*\(|\.WriteFile\s*\(",
		RegexOptions.Compiled);

	/// <summary>
	/// The sources that name a game file and write files, each with why it never changes a byte the game
	/// wrote. Anything else that does both fails this test.
	/// </summary>
	private static readonly Dictionary<string, string> WholeFileOnly = new(StringComparer.Ordinal)
	{
		// A mod's snapshot (quicksave) is every file of the save folder copied as the game wrote it; its
		// quickload puts those copies in place for the game's own fail-quest reload and puts the folder's
		// own files back after.
		["Godot/src/Engine/save/Engine_SaveSnapshots.cs"] = "whole-file copies of the game's own bytes",
		// Saves of older app layouts are moved, folder and all, into the one save root.
		["Godot/src/Engine/save/Engine_SaveMigration.cs"] = "whole save folders moved between layouts",
	};

	[TestCase]
	public void TheGamesSaveFormatHasNoWriterOfOurs()
	{
		const BindingFlags all = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.Instance;
		string[] stream = typeof(SaveStream).GetMethods(all).Select(m => m.Name).ToArray();
		foreach (string writer in new[] { "WriteFile", "Serialize", "Deflate" })
		{
			AssertThat(stream.Contains(writer)).OverrideFailureMessage("SaveStream." + writer).IsFalse();
		}

		AssertThat(typeof(SaveStream).GetNestedTypes(all).Any(t => t.Name == "Writer")).IsFalse();
		AssertThat(typeof(Engine_SaveLuaStream).GetMethods(all).Any(m => m.Name == "Write")).IsFalse();
		AssertThat(typeof(Engine_SaveLuaCheck).GetMethods(all).Any(m => m.Name.StartsWith("Convert", StringComparison.Ordinal) || m.Name == "Unwind"))
			.IsFalse();
	}

	[TestCase]
	public void NoSourceThatNamesAGameFileWritesOne()
	{
		string? root = RepoRoot();
		if (root == null)
		{
			return;
		}

		var offenders = new List<string>();
		var seen = new HashSet<string>(StringComparer.Ordinal);
		foreach (string path in Directory.EnumerateFiles(Path.Combine(root, "Godot", "src"), "*.cs", SearchOption.AllDirectories))
		{
			string relative = Path.GetRelativePath(root, path).Replace('\\', '/');
			if (relative.Contains("/obj/", StringComparison.Ordinal) || relative.Contains("/bin/", StringComparison.Ordinal))
			{
				continue;
			}

			string code = StripComments(File.ReadAllText(path));
			if (!(NamesAGameFile.IsMatch(code) || NamesAGameFileConstant.IsMatch(code)) || !WritesAFile.IsMatch(code))
			{
				continue;
			}

			seen.Add(relative);
			if (!WholeFileOnly.ContainsKey(relative))
			{
				offenders.Add(relative);
			}
		}

		AssertThat(offenders).OverrideFailureMessage("names a game save file and writes a file: " + string.Join(", ", offenders)).IsEmpty();
		// The list stays true: each entry still exists and still does both.
		foreach (string listed in WholeFileOnly.Keys)
		{
			AssertThat(seen.Contains(listed)).OverrideFailureMessage(listed + " no longer needs to be listed").IsTrue();
		}
	}

	/// <summary>The save gate and the stamp only write our files: the sidecar and the player store.</summary>
	[TestCase]
	public void TheModSaveGateWritesOnlyOurFiles()
	{
		string? root = RepoRoot();
		if (root == null)
		{
			return;
		}

		string gate = StripComments(File.ReadAllText(Path.Combine(root, "Godot", "src", "Engine", "mods", "Engine_ModSaveGate.cs")));
		foreach (Match write in Regex.Matches(gate, @"File\.WriteAll\w+\((\w+)"))
		{
			AssertThat(write.Groups[1].Value).IsEqual("store");
		}

		AssertThat(gate.Contains("SaveStream", StringComparison.Ordinal)).IsFalse();
		AssertThat(gate.Contains("File.Copy", StringComparison.Ordinal)).IsFalse();
		AssertThat(gate.Contains("PrepareSaveForLoad", StringComparison.Ordinal)).IsFalse();
	}

	private static string StripComments(string code) =>
		Regex.Replace(code, @"//[^\n]*|/\*.*?\*/", string.Empty, RegexOptions.Singleline);

	private static string? RepoRoot()
	{
		string? at = AppContext.BaseDirectory;
		for (int i = 0; i < 12 && at != null; i++)
		{
			if (File.Exists(Path.Combine(at, "Godot", "src", "Engine", "save", "Engine_SaveStream.cs")))
			{
				return at;
			}

			at = Path.GetDirectoryName(at);
		}

		return null;
	}
}
