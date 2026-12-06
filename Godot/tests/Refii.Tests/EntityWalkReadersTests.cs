using System;
using System.Collections.Generic;
using System.IO;
using System.Text.RegularExpressions;
using GdUnit4;
using static GdUnit4.Assertions;

namespace Refii.Tests;

/// <summary>
/// Guards the single-consumer entity feed rule: only <c>GameEntities.cs</c> may consume the P4.2
/// seqlocked entity delta ring (<c>HostBridge.DrainEntityDeltas</c>), and legacy polling methods
/// (<c>GetEntities</c> / <c>GetEntitiesWithAttachments</c>) remain retired.
/// </summary>
[TestSuite]
public sealed class EntityWalkReadersTests
{
	private static readonly HashSet<string> Feed = new(StringComparer.Ordinal)
	{
		"src/game/GameEntities.cs",
	};

	private static string FindGodotRoot()
	{
		string? dir = AppContext.BaseDirectory;
		while (!string.IsNullOrEmpty(dir))
		{
			if (File.Exists(Path.Combine(dir, "src", "host", "HostBridge.cs")))
			{
				return dir;
			}
			string candidate = Path.Combine(dir, "Godot");
			if (File.Exists(Path.Combine(candidate, "src", "host", "HostBridge.cs")))
			{
				return candidate;
			}
			dir = Path.GetDirectoryName(dir);
		}
		throw new DirectoryNotFoundException("Could not locate Godot/src/host/HostBridge.cs from the test directory.");
	}

	[TestCase]
	public void OnlyTheEntityFeedTakesTheChangeEdge()
	{
		string root = FindGodotRoot();
		var deltaCall = new Regex(@"\bDrainEntityDeltas\s*\(", RegexOptions.CultureInvariant);
		var retiredCall = new Regex(@"\bGetEntities(?:WithAttachments)?\s*\(", RegexOptions.CultureInvariant);
		var offenders = new List<string>();
		foreach (string file in Directory.EnumerateFiles(Path.Combine(root, "src"), "*.cs", SearchOption.AllDirectories))
		{
			string rel = Path.GetRelativePath(root, file).Replace('\\', '/');
			if (rel.StartsWith("src/host/HostBridge", StringComparison.Ordinal) &&
				rel.EndsWith(".cs", StringComparison.Ordinal))
			{
				continue;
			}
			string[] lines = File.ReadAllLines(file);
			for (int i = 0; i < lines.Length; ++i)
			{
				string line = lines[i].TrimStart();
				if (line.StartsWith("//", StringComparison.Ordinal) || line.StartsWith("*", StringComparison.Ordinal))
				{
					continue;
				}
				if (retiredCall.IsMatch(line) || (!Feed.Contains(rel) && deltaCall.IsMatch(line)))
				{
					offenders.Add($"{rel}:{i + 1}");
				}
			}
		}

		AssertThat(offenders.Count == 0)
			.OverrideFailureMessage("Only GameEntities.cs may drain EntityDeltas, and legacy GetEntities* walks must stay retired: "
				+ string.Join(", ", offenders))
			.IsTrue();
	}

	[TestCase]
	public void TheFeedFilesStillCallIt()
	{
		string root = FindGodotRoot();
		foreach (string rel in Feed)
		{
			string path = Path.Combine(root, rel);
			AssertThat(File.Exists(path)).OverrideFailureMessage($"{rel} is gone: update the feed list").IsTrue();
			string text = File.ReadAllText(path);
			bool callsDelta = text.Contains("HostBridge.DrainEntityDeltas(", StringComparison.Ordinal);
			AssertThat(callsDelta)
				.OverrideFailureMessage($"{rel} no longer calls HostBridge.DrainEntityDeltas: update the feed list")
				.IsTrue();
		}
		AssertThat(File.Exists(Path.Combine(root, "src", "host", "HostEntityWalk.cs"))).IsFalse();
	}
}
