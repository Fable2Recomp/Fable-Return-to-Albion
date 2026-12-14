using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;

namespace Refii.Titles.Fable2;

using Refii.Save;
using Value = Engine_SaveLuaStream.Value;

/// <summary>
/// What of Refii's a Fable 2 save's Lua section holds. The game's own code writes the save exactly as it
/// always has; ours stays out of it (every key, scope and function of ours lives beside the save,
/// Engine_SaveCompatLua; no frame of ours is on a coroutine the game persists, CoopHeroLua), so a stock
/// Fable 2 (Xbox 360, Xenia, another recompilation; disc or TU1) loads it as one it wrote itself. The
/// running game never uses this class and nothing here writes a file: it is a developer tool (the
/// tests, a real file named to them). An earlier build's save is read by the game as it is; our load
/// resolves that build's names (they are never retired) and starts its parked threads again in memory
/// (CoopHeroLua C.RestartOldFrames).
/// </summary>
/// <remarks>
/// <para>WHAT A STOCK GAME DOES WITH OURS. A permanent (type 101) is looked up by its key in the stock
/// permanents table and comes back nil for a name of ours (disc 0x82BF5EE8 `bl lua_gettable`, no test).
/// As a frame's function that is the crash of issue #120: <c>pluto_unpersistthread</c> rebuilds the
/// frame's pc from nil (0x82BF561C `lwz r9,0(r11)`, 0x82BF5620 `lwz r8,0x10(r9)`). As a table's key it
/// ends that table early (0x82BF4CF8: the pair loop stops at a nil key) and the rest of the stream is
/// misread. Both are <see cref="Severity.Hard"/>. As a value — a table's, a frame's local, an upvalue —
/// the stock scripts find nil there (<see cref="Severity.Soft"/>). A key of the save table that is not
/// the game's is ignored by a stock load and dropped by its next save (<see cref="Severity.RootKey"/>). A
/// save holding any of them breaks the contract; only saves of earlier builds do.</para>
/// <para>OUR NAMES. This class knows a hash as ours when it is FNV-1 of a name our Lua registers
/// literally (<c>C.Permanent(..., "Name")</c> in the core chunk: "Refii.Name"), of a fixed name
/// (<see cref="FixedNames"/>), or "RefiiPatch." + a dotted path our Lua or a mod's assigns. Names built
/// at run time ("Refii.Serve.&lt;class&gt;.&lt;method&gt;") are not known here. A hash it cannot name is
/// taken as the game's.</para>
/// </remarks>
public static class Engine_SaveLuaCheck
{
	public enum Severity
	{
		/// <summary>A frame's function or a table key of ours: a stock game cannot load the save.</summary>
		Hard,
		/// <summary>A value of ours (a table's, a frame's local, an upvalue, a metatable): a stock game reads nil.</summary>
		Soft,
		/// <summary>A key of the save table that is not the game's.</summary>
		RootKey,
	}

	public sealed record Finding(Severity Kind, string What, string Name, string Where);

	public sealed class Report
	{
		public List<Finding> Findings { get; } = new();
		public int Threads;
		public int Permanents;

		public int Hard => Findings.Count(f => f.Kind == Severity.Hard);
		public int Soft => Findings.Count(f => f.Kind == Severity.Soft);
		public int RootKeys => Findings.Count(f => f.Kind == Severity.RootKey);

		/// <summary>No frame or table key of ours a stock game cannot resolve.</summary>
		public bool StockLoads => Hard == 0;

		/// <summary>Nothing of ours at all.</summary>
		public bool Clean => Findings.Count == 0;

		public string Summary() =>
			$"{Threads} threads, {Permanents} permanents: {Hard} a stock game cannot load, {Soft} values of ours, {RootKeys} keys not the game's";
	}

	public static readonly string[] FixedNames =
	{
		"Refii.Call1", "Refii.Wait1", "RefiiSaveGuard.GetSaveTable", "RefiiSaveGuard.LoadScriptSave", "RefiiApi",
		"RefiiDecorateGetSave", "RefiiDecorateLoadSave", "RefiiGoldenCockQuestUpdate", "RefiiMorphMirrorQuestUpdate",
		// B37 named shipped functions it reached through its own stock table (fixed in SAVE3): its saves hold them.
		"RefiiPatch.RefiiSaveCompat.stock_by_hash.Lua_Globals.Timing.Wait",
		"RefiiPatch.RefiiSaveCompat.stock_by_hash.Lua_Globals.CTypesSerialiseFunctions.EntityPersist",
		"RefiiPatch.RefiiSaveCompat.stock_by_hash.Lua_Globals.CTypesSerialiseFunctions.CVector3Persist",
		"RefiiPatch.RefiiSaveCompat.stock_by_hash.Lua_Globals.CTypesSerialiseFunctions.InventoryItemPtrPersist",
		"RefiiPatch.RefiiSaveCompat.stock_by_hash.Lua_Globals.CTypesSerialiseFunctions.RecordPtrPersist",
		"RefiiPatch.RefiiSaveCompat.stock_by_hash.Lua_Globals.CTypesSerialiseFunctions.MessageEventPersist",
	};

	// The first segment of a dotted literal name that is one of our own namespaces, not a shipped table.
	private static readonly HashSet<string> OurSegments = new(StringComparer.Ordinal)
	{
		"Api", "Forward", "JoinerUse", "PlayerView", "MessageView", "BashMessage", "Serve", "Near", "Job", "Sign",
		"Route", "Trader",
	};

	/// <summary>The keys of the table the shipped GetSaveTable returns (saveloadsystem.lua:81).</summary>
	public static readonly HashSet<string> ShippedRootKeys = new(StringComparer.Ordinal)
	{
		"QuestSave", "AISave", "GeneralScriptSave", "CameraSave",
	};

	public static readonly uint Call1Hash = Engine_SaveLuaStream.Fnv("Refii.Call1");
	public static readonly uint Wait1Hash = Engine_SaveLuaStream.Fnv("Refii.Wait1");


	/// <summary>Our names by hash, and for the ones that replace a shipped function the shipped name.</summary>
	public sealed class Names
	{
		public Dictionary<uint, string> Ours { get; } = new();
		public Dictionary<uint, string> Shipped { get; } = new();

		public void Add(string name, string? shipped = null)
		{
			uint hash = Engine_SaveLuaStream.Fnv(name);
			Ours[hash] = name;
			if (shipped != null)
			{
				Shipped[hash] = shipped;
			}
		}
	}

	private static readonly Regex PermanentName =
		new(@"(?:\bend|C\.Permanent\([A-Za-z_.]+)\s*,\s*""([A-Za-z0-9_.]+)""\s*(?:,\s*[A-Za-z_.]+\s*)?\)", RegexOptions.Compiled);
	private static readonly Regex Assigned =
		new(@"(?m)^\s*(?:function\s+([A-Z][A-Za-z0-9_]*(?:[.:][A-Za-z_][A-Za-z0-9_]*)+)\s*\(|([A-Z][A-Za-z0-9_]*(?:\.[A-Za-z_][A-Za-z0-9_]*)+)\s*=\s*function\b)",
			RegexOptions.Compiled);

	/// <summary>
	/// The names of our core Lua (<paramref name="coreLua"/>, CoopHeroLua's chunks) and of each text in
	/// <paramref name="modLua"/> (mods' Lua: the shipped paths they assign become "RefiiPatch.&lt;path&gt;").
	/// </summary>
	public static Names NamesFrom(string coreLua, IEnumerable<string>? modLua = null)
	{
		var names = new Names();
		foreach (string name in FixedNames)
		{
			names.Add(name);
		}

		foreach (Match m in PermanentName.Matches(coreLua))
		{
			string name = m.Groups[1].Value;
			string? shipped = null;
			int dot = name.IndexOf('.');
			if (dot > 0 && char.IsUpper(name[0]) && !OurSegments.Contains(name[..dot]))
			{
				shipped = "Lua_F2S." + name;
			}
			else if (dot < 0 && Regex.IsMatch(coreLua, @"(?m)^\s*" + Regex.Escape(name) + @"\s*=\s*C\.Permanent\("))
			{
				shipped = "Lua_F2S." + name;
			}

			names.Add("Refii." + name, shipped);
			if (dot > 0)
			{
				names.Add("RefiiPatch." + name, shipped);
			}
		}

		// The wrappers our helpers name from literal arguments ("Refii.<tag>.<table>.<method>"), each over the
		// shipped function at "<table>.<method>".
		void Wrapped(string tag, string table, string method) =>
			names.Add("Refii." + tag + "." + table + "." + method, "Lua_F2S." + table + "." + method);
		foreach (Match m in Regex.Matches(coreLua, @"C\.Wrap\(""(\w+)"", ""(\w+)"", ""(\w+)"""))
		{
			Wrapped(m.Groups[3].Value, m.Groups[1].Value, m.Groups[2].Value);
		}

		foreach (Match m in Regex.Matches(coreLua, @"C\.(WrapAs|LatchAs)\(""(\w+)"", \{([^}]*)\}, ""(\w+)"""))
		{
			string tag = m.Groups[1].Value == "LatchAs" ? "Latch" : m.Groups[4].Value;
			foreach (Match method in Regex.Matches(m.Groups[3].Value, @"""(\w+)"""))
			{
				Wrapped(tag, m.Groups[2].Value, method.Groups[1].Value);
			}
		}

		foreach (Match m in Regex.Matches(coreLua, @"C\.JoinerShows\((\w+), ""(\w+)"", ""(\w+)"""))
		{
			names.Add("Refii.JoinerUse." + m.Groups[2].Value + "." + m.Groups[3].Value, "Lua_F2S." + m.Groups[1].Value + "." + m.Groups[3].Value);
		}

		foreach (Match m in Regex.Matches(coreLua, @"ServePlayerTwo\(""(\w+)"", ""(\w+)""\)"))
		{
			Wrapped("Serve", m.Groups[1].Value, m.Groups[2].Value);
		}

		foreach (Match m in Regex.Matches(coreLua, @"\[""(\w+)\.(\w+)""\] = \{"))
		{
			Wrapped("Route", m.Groups[1].Value, m.Groups[2].Value);
		}

		foreach (string text in (modLua ?? Array.Empty<string>()).Prepend(coreLua))
		{
			foreach (Match m in Assigned.Matches(text))
			{
				string path = (m.Groups[1].Success ? m.Groups[1].Value : m.Groups[2].Value).Replace(':', '.');
				if (!path.StartsWith("Refii", StringComparison.Ordinal) && !names.Ours.ContainsKey(Engine_SaveLuaStream.Fnv("RefiiPatch." + path)))
				{
					names.Add("RefiiPatch." + path, "Lua_F2S." + path);
				}
			}
		}

		return names;
	}

	/// <summary>The names our running core knows (CoopHeroLua) and the mods' Lua in <paramref name="modsRoot"/>.</summary>
	public static Names RunningNames(string? modsRoot)
	{
		var mods = new List<string>();
		if (modsRoot != null && Directory.Exists(modsRoot))
		{
			foreach (string file in Directory.EnumerateFiles(modsRoot, "*.lua", SearchOption.AllDirectories).Take(2000))
			{
				try
				{
					if (new FileInfo(file).Length < 2 * 1024 * 1024)
					{
						mods.Add(File.ReadAllText(file));
					}
				}
				catch (IOException)
				{
				}
				catch (UnauthorizedAccessException)
				{
				}
			}
		}

		return NamesFrom(CoopHeroLua.LuaText, mods);
	}

	// ---------------------------------------------------------------- the check

	private sealed class Graph
	{
		public readonly Dictionary<Value, (Value Parent, int Part)> DefinedAt = new(ReferenceEqualityComparer.Instance);
		public readonly Dictionary<Value, string> Path = new(ReferenceEqualityComparer.Instance);
		public readonly HashSet<Value> Shipped = new(ReferenceEqualityComparer.Instance);
		public readonly List<Value> Threads = new();
		public readonly List<Value> Tables = new();
		public readonly List<Value> Permanents = new();
	}

	private static Graph Walk(Engine_SaveLuaStream stream)
	{
		var g = new Graph();
		// Every object, where it is defined, a path to it, and which the shipped keys reach.
		var stack = new Stack<(Value Node, Value? Parent, int Part, string Path)>();
		stack.Push((stream.Root, null, -1, "save"));
		while (stack.Count > 0)
		{
			(Value node, Value? parent, int part, string path) = stack.Pop();
			if (!node.IsObject || g.Path.ContainsKey(node))
			{
				continue;
			}

			g.Path[node] = path;
			if (parent != null)
			{
				g.DefinedAt[node] = (parent, part);
			}

			switch (node.Type)
			{
				case Engine_SaveLuaStream.TThread:
					g.Threads.Add(node);
					break;
				case Engine_SaveLuaStream.TTable:
					g.Tables.Add(node);
					break;
				case Engine_SaveLuaStream.TPermanent:
					g.Permanents.Add(node);
					break;
			}

			for (int i = node.Parts.Count - 1; i >= 0; i--)
			{
				if (node.Parts[i] is Value child && child.IsObject)
				{
					stack.Push((child, node, i, path + "." + Label(stream, node, i)));
				}
			}
		}

		// The shipped scripts' part: from the root's keys that are not ours, not through a permanent.
		var queue = new Queue<Value>();
		Value root = stream.Root;
		foreach ((int key, int value) in root.Pairs)
		{
			string? name = stream.Resolve(root.Child(key))?.Text;
			if (name == null || !name.StartsWith("Refii", StringComparison.Ordinal))
			{
				Value? target = stream.Resolve(root.Child(value));
				if (target != null && g.Shipped.Add(target))
				{
					queue.Enqueue(target);
				}
			}
		}

		while (queue.Count > 0)
		{
			Value node = queue.Dequeue();
			if (node.Type == Engine_SaveLuaStream.TPermanent)
			{
				continue;
			}

			foreach (object part in node.Parts)
			{
				if (part is Value child && stream.Resolve(child) is { } target && g.Shipped.Add(target))
				{
					queue.Enqueue(target);
				}
			}
		}

		return g;
	}

	private static string Label(Engine_SaveLuaStream stream, Value node, int part)
	{
		if (node.Type == Engine_SaveLuaStream.TTable)
		{
			if (part == node.Metatable)
			{
				return "<mt>";
			}

			foreach ((int key, int value) in node.Pairs)
			{
				if (part == value)
				{
					Value? k = stream.Resolve(node.Child(key));
					return k?.Text ?? (k?.Type == Engine_SaveLuaStream.TLight ? $"lud:{k.Light:x8}" : $"#{key}");
				}

				if (part == key)
				{
					return "{key}";
				}
			}
		}
		else if (node.Type == Engine_SaveLuaStream.TThread)
		{
			int slot = node.Stack.IndexOf(part);
			if (slot >= 0)
			{
				return "stk" + slot;
			}
		}

		return "<" + part + ">";
	}

	private static uint KeyOf(Engine_SaveLuaStream stream, Value permanent)
	{
		Value? key = permanent.Key >= 0 ? stream.Resolve(permanent.Child(permanent.Key)) : null;
		return key?.Type == Engine_SaveLuaStream.TLight ? key.Light : 0;
	}

	/// <summary>The thread's frame (index of its call info) that owns stack slot <paramref name="slot"/>, or -1.</summary>
	private static int OwnerOf(Value thread, int slot)
	{
		int owner = -1;
		for (int c = 1; c < thread.Calls.Count; c++)
		{
			if (thread.Calls[c].Func <= slot)
			{
				owner = c;
			}
		}

		return owner;
	}

	public static Report Check(Engine_SaveLuaStream stream, Names names)
	{
		Graph g = Walk(stream);
		var report = new Report { Threads = g.Threads.Count, Permanents = g.Permanents.Count };
		string NameOf(uint hash) => names.Ours.TryGetValue(hash, out string? n) ? n : $"{hash:x8}";
		bool Ours(Value? v) => v != null && v.Type == Engine_SaveLuaStream.TPermanent && names.Ours.ContainsKey(KeyOf(stream, v));

		foreach (Value thread in g.Threads)
		{
			string path = g.Path.GetValueOrDefault(thread, "?");
			for (int c = 1; c < thread.Calls.Count; c++)
			{
				int func = thread.Calls[c].Func;
				if (func < 0 || func >= thread.Stack.Count)
				{
					continue;
				}

				Value? fn = stream.Resolve(thread.Child(thread.Stack[func]));
				if (Ours(fn))
				{
					report.Findings.Add(new Finding(Severity.Hard, "frame", NameOf(KeyOf(stream, fn!)), $"{path} ci{c}"));
				}
			}

			for (int slot = 0; slot < thread.Stack.Count; slot++)
			{
				Value? held = stream.Resolve(thread.Child(thread.Stack[slot]));
				if (!Ours(held) || thread.Calls.Any(call => call.Func == slot))
				{
					continue;
				}

				report.Findings.Add(new Finding(Severity.Soft, "stack slot", NameOf(KeyOf(stream, held!)),
					$"{path} stk{slot} (ci{OwnerOf(thread, slot)})"));
			}
		}

		// The save table's own keys: the game's four (saveloadsystem.lua:81), nothing else.
		foreach ((int key, _) in stream.Root.Pairs)
		{
			string? name = stream.Resolve(stream.Root.Child(key))?.Text;
			if (name == null || !ShippedRootKeys.Contains(name))
			{
				report.Findings.Add(new Finding(Severity.RootKey, "root key", name ?? "?", "save"));
			}
		}

		foreach (Value table in g.Tables)
		{
			string path = g.Path.GetValueOrDefault(table, "?");
			foreach ((int key, int value) in table.Pairs)
			{
				Value? k = stream.Resolve(table.Child(key));
				if (Ours(k))
				{
					report.Findings.Add(new Finding(Severity.Hard, "table key", NameOf(KeyOf(stream, k!)), path));
				}

				Value? v = stream.Resolve(table.Child(value));
				if (Ours(v) && !ReferenceEquals(table, stream.Root))
				{
					report.Findings.Add(new Finding(Severity.Soft, "table value", NameOf(KeyOf(stream, v!)),
						path + "." + Label(stream, table, value)));
				}
			}

			if (table.Metatable >= 0 && Ours(stream.Resolve(table.Child(table.Metatable))))
			{
				report.Findings.Add(new Finding(Severity.Soft, "metatable", NameOf(KeyOf(stream, stream.Resolve(table.Child(table.Metatable))!)), path));
			}
		}

		return report;
	}

	// ---------------------------------------------------------------- files

	/// <summary>The save's Lua section, or null when it has none.</summary>
	public static Engine_SaveLuaStream? Section(SaveStream save, out int offset)
	{
		offset = Engine_SaveLuaStream.FindIn(save);
		return offset < 0 ? null : Engine_SaveLuaStream.Parse(save.Tail[offset..]);
	}

	/// <summary>The check of <paramref name="save"/>'s Lua section; null when it has none.</summary>
	public static Report? CheckSave(SaveStream save, Names names)
	{
		Engine_SaveLuaStream? section = Section(save, out _);
		return section == null ? null : Check(section, names);
	}
}
