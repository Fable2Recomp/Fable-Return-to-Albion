using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using Refii.Save;

namespace Refii.Mods;

/// <summary>
/// A missing mod's player-store keys held out and put back, and its <c>RefiiModSave</c> keys dropped in
/// the game VM. Pure: works on a store's text; the files are <see cref="ModSaveGate"/>'s, and they are
/// ours (<c>refii_player.txt</c>, <c>refii_save.json</c>). Nothing here reads or writes a game save file:
/// the game's own code writes its files as it always has.
/// </summary>
public static class ModSaveFilter
{
	// ---------------------------------------------------------------- the player store

	/// <summary>
	/// The store's text without the lines under <paramref name="prefixes"/>; the removed lines come
	/// back as key → value. Unchanged text when nothing matches.
	/// </summary>
	public static (string Text, Dictionary<string, string> Held) FilterPlayerStore(string text, IReadOnlyList<string> prefixes)
	{
		var held = new Dictionary<string, string>(StringComparer.Ordinal);
		var kept = new List<(string, string)>();
		foreach ((string key, string value) in SaveSidecar.ParsePlayerStore(text))
		{
			if (prefixes.Any(p => p.Length != 0 && key.StartsWith(p, StringComparison.OrdinalIgnoreCase)))
			{
				held[key] = value;
			}
			else
			{
				kept.Add((key, value));
			}
		}

		return (held.Count == 0 ? text : SaveSidecar.PlayerStoreText(kept), held);
	}

	/// <summary>The store's text with <paramref name="held"/> back in (a key present keeps its value).</summary>
	public static string RestorePlayerStore(string text, IReadOnlyDictionary<string, string> held)
	{
		var lines = SaveSidecar.ParsePlayerStore(text);
		var present = new HashSet<string>(lines.Select(l => l.Key), StringComparer.Ordinal);
		foreach ((string key, string value) in held)
		{
			if (!present.Contains(key))
			{
				lines.Add((key, value));
			}
		}

		return SaveSidecar.PlayerStoreText(lines);
	}

	// ---------------------------------------------------------------- RefiiModSave

	/// <summary>
	/// The game-VM chunk that drops <c>RefiiModSave</c> keys under <paramref name="prefixes"/>: run
	/// once the save's Lua table is loaded (<c>save_loaded</c>), so a missing mod's values never
	/// sit in the next save.
	/// </summary>
	public static string LuaClearKeys(IReadOnlyList<string> prefixes)
	{
		if (prefixes.Count == 0)
		{
			return string.Empty;
		}

		var chunk = new StringBuilder("if type(RefiiModSave)=='table' then local p={");
		foreach (string prefix in prefixes)
		{
			chunk.Append('"').Append(prefix.Replace("\\", "\\\\").Replace("\"", "\\\"")).Append("\",");
		}

		chunk.Append("} local gone={} for k in pairs(RefiiModSave) do if type(k)=='string' then for _,q in ipairs(p) do " +
			"if k:sub(1,#q)==q then gone[#gone+1]=k break end end end end for _,k in ipairs(gone) do RefiiModSave[k]=nil end end");
		return chunk.ToString();
	}

	// ---------------------------------------------------------------- helpers

	/// <summary>FNV-1 of <paramref name="text"/>, the hash the game names a save's component by.</summary>
	public static uint Fnv1(string text)
	{
		uint hash = 0x811C9DC5u;
		foreach (byte b in Encoding.ASCII.GetBytes(text))
		{
			hash = unchecked(hash * 0x01000193u) ^ b;
		}

		return hash;
	}
}
