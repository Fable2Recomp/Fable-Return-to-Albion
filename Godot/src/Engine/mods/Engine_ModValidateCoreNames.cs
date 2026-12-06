using System;
using System.Collections.Generic;
using System.Text.RegularExpressions;

namespace Refii.Mods;

/// <summary>
/// THE CORE'S OWN NAMES. Every mod's Lua shares the one <c>Refii</c> table with the core: the preamble's
/// helpers and the core co-op Lua's natives (<c>Refii._two_is_hero</c>, <c>Refii._received_card_owner</c>,
/// <c>Refii._fire</c> …) live there under names that begin with <c>_</c>, are documented nowhere and change
/// without notice. A mod that calls one leans on the core's internals; a mod that assigns one replaces it
/// for the core and every other mod. Both are WARNED, once per name and file, for a mod's Lua
/// (<c>mod/*.lua</c>) and its Godot scripts (<c>godot/*.gd</c>, whose <c>run_lua</c> text reaches the same
/// table).
/// </summary>
public static partial class ModValidate
{
	/// <summary><c>Refii._name</c> or <c>Refii["_name"]</c>: group 1 or 2 the name, group 3 an assignment's <c>=</c>.</summary>
	private static readonly Regex CoreName =
		new(@"\bRefii\s*(?:\.\s*(_\w+)|\[\s*[""'](_\w+)[""']\s*\])\s*(=(?!=))?", RegexOptions.Compiled);

	/// <summary>A Godot script comment, to the end of its line.</summary>
	private static readonly Regex GodotComment = new(@"#[^\n]*", RegexOptions.Compiled);

	/// <summary>The warnings for every core-only <c>Refii._</c> name a mod's Lua or Godot script uses; empty for any other file.</summary>
	public static IReadOnlyList<ModIssue> CoreNameIssues(string path, Func<string>? text)
	{
		string normalized = Normalize(path);
		bool lua = ModLua.IsModLuaPath(normalized);
		bool godot = normalized.StartsWith("godot/", StringComparison.Ordinal) && normalized.EndsWith(".gd", StringComparison.Ordinal);
		if ((!lua && !godot) || text is null)
		{
			return Array.Empty<ModIssue>();
		}

		string source = (lua ? LuaComment : GodotComment).Replace(text(), string.Empty);
		var issues = new List<ModIssue>();
		var said = new HashSet<string>(StringComparer.Ordinal);
		foreach (Match m in CoreName.Matches(source))
		{
			string name = m.Groups[1].Success ? m.Groups[1].Value : m.Groups[2].Value;
			bool assigns = m.Groups[3].Success;
			if (!said.Add((assigns ? "=" : string.Empty) + name))
			{
				continue;
			}

			issues.Add(new ModIssue(normalized, "Refii." + name, false, assigns
				? $"assigns Refii.{name}, a name of the core's own: every mod's Lua shares the one Refii table, so this replaces it for the core and every other mod; keep your state in your own table or the player store"
				: $"calls Refii.{name}, a name of the core's own (undocumented, and changed without notice): use the public call the guide lists instead"));
		}

		return issues;
	}
}
