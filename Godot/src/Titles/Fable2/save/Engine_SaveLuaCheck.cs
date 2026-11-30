using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;

namespace Refii.Titles.Fable2;

using Refii.Save;
using Value = Engine_SaveLuaStream.Value;

/// <summary>
/// Whether a Fable 2 save's Lua section holds anything of Refii's: the contract is that it holds nothing
/// (every key, scope and function of ours lives beside the save, Engine_SaveCompatLua), so a stock Fable 2
/// (Xbox 360, Xenia, another recompilation; disc or TU1) loads it as one it wrote itself.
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
/// at run time ("Refii.Serve.&lt;class&gt;.&lt;method&gt;") are not known here; the game's own check
/// (Engine_SaveCompatLua, at every save) knows every name. A hash it cannot name is taken as the game's.</para>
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
		/// <summary>A name the stock permanents do not hold: a stock game resolves it to nil (the strict check).</summary>
		Unknown,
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
		public int Unknown => Findings.Count(f => f.Kind == Severity.Unknown);

		/// <summary>No frame or table key a stock game cannot resolve, and every name a stock name.</summary>
		public bool StockLoads => Hard == 0 && Unknown == 0;

		/// <summary>Nothing of ours at all: the contract every save Refii writes keeps.</summary>
		public bool Clean => Findings.Count == 0;

		public string Summary() =>
			$"{Threads} threads, {Permanents} permanents: {Hard} a stock game cannot load, {Soft} values of ours, {RootKeys} keys not the game's, {Unknown} names not stock";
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


	/// <summary>
	/// THE STOCK PERMANENTS: every name the game's own scripts register, as the game itself has them.
	/// The running game writes them beside each save it writes (player one's store blob
	/// <see cref="StockBlobFile"/>: the stock set of Engine_SaveCompatLua's prologue — what
	/// <c>PlutoPermanentsSaveTable</c> held before any Lua of ours ran, and every later registration under a
	/// name that is not ours, the quest modules among them — merged with the list already there), and the
	/// host keeps the union of every list it has read (<see cref="Merge"/>). One line a name: eight hex
	/// digits for an FNV-1 key, "s:" and the text for a string key.
	/// </summary>
	public sealed class StockNames
	{
		public HashSet<uint> Hashes { get; } = new();
		public HashSet<string> Strings { get; } = new(StringComparer.Ordinal);

		public bool Empty => Hashes.Count == 0 && Strings.Count == 0;

		public void Read(string text)
		{
			foreach (string raw in text.Split('\n'))
			{
				string line = raw.Trim();
				if (line.StartsWith("s:", StringComparison.Ordinal))
				{
					Strings.Add(line[2..]);
				}
				else if (line.Length == 8 && uint.TryParse(line, System.Globalization.NumberStyles.HexNumber, null, out uint hash))
				{
					Hashes.Add(hash);
				}
			}
		}

		public void Merge(StockNames other)
		{
			Hashes.UnionWith(other.Hashes);
			Strings.UnionWith(other.Strings);
		}

		public string Text() => string.Join("\n", Hashes.Select(h => h.ToString("x8")).Concat(Strings.Select(t => "s:" + t))
			.OrderBy(l => l, StringComparer.Ordinal));

		/// <summary>The list beside the save in <paramref name="directory"/>, if there is one.</summary>
		public static StockNames? ForSlot(string directory)
		{
			string path = Path.Combine(directory, StockBlobFile);
			if (!File.Exists(path))
			{
				return null;
			}

			var names = new StockNames();
			names.Read(File.ReadAllText(path));
			return names.Empty ? null : names;
		}

		public static StockNames FromFile(string path)
		{
			var names = new StockNames();
			if (File.Exists(path))
			{
				names.Read(File.ReadAllText(path));
			}

			return names;
		}
	}

	/// <summary>The player store's file for the blob "refii.lua.stock" (player_state.cpp kBlobPrefix).</summary>
	public const string StockBlobFile = "refii_blob_refii.lua.stock.bin";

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

	/// <summary>
	/// The check. With <paramref name="stock"/> it is STRICT: every name the stream holds must be a stock
	/// permanent (an empty or missing list is itself a failure: nothing can be said to load), and one that
	/// is not is <see cref="Severity.Unknown"/> whether or not it is one of our known names.
	/// </summary>
	public static Report Check(Engine_SaveLuaStream stream, Names names, StockNames? stock)
	{
		Report report = Check(stream, names);
		if (stock == null || stock.Empty)
		{
			report.Findings.Add(new Finding(Severity.Unknown, "no stock names", "the stock permanents are not known here", "save"));
			return report;
		}

		var named = new HashSet<Value>(ReferenceEqualityComparer.Instance);
		foreach (Value p in Walk(stream).Permanents)
		{
			Value? key = p.Key >= 0 ? stream.Resolve(p.Child(p.Key)) : null;
			bool known = key?.Type == Engine_SaveLuaStream.TLight ? stock.Hashes.Contains(key.Light)
				: key?.Text is { } text && stock.Strings.Contains(text);
			if (!known && named.Add(p))
			{
				string label = key?.Type == Engine_SaveLuaStream.TLight
					? (names.Ours.TryGetValue(key.Light, out string? ours) ? ours : $"{key.Light:x8}")
					: key?.Text ?? "?";
				report.Findings.Add(new Finding(Severity.Unknown, "name", label, "a permanent"));
			}
		}

		return report;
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

	// ---------------------------------------------------------------- an earlier build's file, converted once

	public enum ConvertMode
	{
		/// <summary>Before the game reads the file: our frames unwound, nothing else (our load moves the rest).</summary>
		Load,
		/// <summary>A file the game will not write again (or a copy for a stock game): nothing of ours left.</summary>
		Full,
	}

	/// <summary>
	/// <paramref name="save"/> as this build writes it, when an earlier build (or, as a backstop, anything)
	/// left something of ours in its Lua section. Nothing of ours is added; only what this build itself does
	/// to such a save on a load is done here:
	/// <list type="bullet">
	/// <item>OUR FRAMES UNWOUND. A thread whose bottom frames are ours (the old trampolines under a job sign's
	/// CustomUpdate or a use script's Update, issue #120) loses those frames: the shipped frame above them
	/// becomes the thread's first, at the pc it was saved at, and the slots only they used are cleared — the
	/// shipped code resumes exactly where it was, and when it returns the thread ends, as it would have
	/// (our frame's after only put a scope of ours back). See <see cref="Unwind"/>.</item>
	/// <item><see cref="ConvertMode.Full"/> also: a quest entity's custom_update that still has a frame of
	/// ours goes (our load starts it again, CoopHeroLua C.RestartOldFrames; a stock game once its level is
	/// entered again), the save table's keys that are not the game's go (their state lives in the sidecar),
	/// a function of ours in a shipped table is written under the shipped name it replaces (else nil).</item>
	/// </list>
	/// A removal that would drop an object something else in the stream still refers to is not made. The
	/// section is replaced only by a stream that reads back, and in Full mode only by one that holds nothing
	/// of ours. Returns the check of the result (null: no Lua section) and sets <paramref name="changed"/>.
	/// </summary>
	public static Report? ConvertSave(SaveStream save, Names names, out bool changed) =>
		ConvertSave(save, names, ConvertMode.Full, out changed);

	public static Report? ConvertSave(SaveStream save, Names names, ConvertMode mode, out bool changed)
	{
		changed = false;
		Engine_SaveLuaStream? section = Section(save, out int offset);
		if (section == null)
		{
			return null;
		}

		Report before = Check(section, names);
		if (before.Clean || (mode == ConvertMode.Load && before.Hard == 0))
		{
			return before;
		}

		byte[]? converted = null;
		Report? after = null;
		Exception? failure = null;
		var worker = new System.Threading.Thread(() =>
		{
			try
			{
				int unwound = Unwind(section, names);
				byte[] bytes = section.Write();
				if (mode == ConvertMode.Full)
				{
					bytes = Convert(Engine_SaveLuaStream.Parse(bytes), names);
					Engine_SaveLuaStream again = Engine_SaveLuaStream.Parse(bytes);
					if (ClearDeadSlots(again, names) > 0)
					{
						bytes = again.Write();
					}
				}
				else if (unwound == 0)
				{
					return;
				}

				after = Check(Engine_SaveLuaStream.Parse(bytes), names);
				converted = bytes;
			}
			catch (InvalidDataException e)
			{
				failure = e;
			}
		}, 256 * 1024 * 1024);
		worker.Start();
		worker.Join();
		if (failure != null || converted == null || after == null || (mode == ConvertMode.Full && !after.Clean)
			|| after.Hard > before.Hard)
		{
			return before;
		}

		save.Tail = save.Tail.Take(offset).Concat(converted).ToArray();
		changed = true;
		return after;
	}

	/// <summary>
	/// Every thread whose bottom frames (just above its base frame) are ours loses them, in place; the
	/// count of threads so unwound. Lua 5.1 resumes a suspended thread from its call infos alone (the
	/// innermost's pc, each frame's base, func, top and wanted results), and a frame's return copies its
	/// results to its own func slot and steps down to the frame below — here the base frame, which ends
	/// the thread as the shipped body's own return would (the resume's extra values are read by no shipped
	/// manager: questmanager.lua:1256, generalscriptmanager.lua:35 test only the first). Pluto writes the
	/// call infos as (base, func, top, nresults, savedpc) and then the index of the frame the current pc
	/// is in (disc pluto_persistthread 0x82BF41F8: 0x82BF433C .. 0x82BF4454, 0x82BF4544); a thread whose
	/// current frame is ours, or whose frame above ours is not a Lua frame, is left as it is.
	/// </summary>
	public static int Unwind(Engine_SaveLuaStream stream, Names names)
	{
		bool Ours(Value? v) => v != null && v.Type == Engine_SaveLuaStream.TPermanent && names.Ours.ContainsKey(KeyOf(stream, v));
		Graph g = Walk(stream);
		int unwound = 0;
		foreach (Value thread in g.Threads)
		{
			int count = thread.Calls.Count;
			int run = 0;
			while (1 + run < count && thread.Calls[1 + run].Func < thread.Stack.Count
				&& Ours(stream.Resolve(thread.Child(thread.Stack[thread.Calls[1 + run].Func]))))
			{
				run++;
			}

			if (run == 0 || 1 + run >= count)
			{
				continue;
			}

			var first = thread.Calls[1 + run];
			Value? above = stream.Resolve(thread.Child(thread.Stack[first.Func]));
			bool lua = above != null && (above.Type == Engine_SaveLuaStream.TClosure
				|| (above.Type == Engine_SaveLuaStream.TPermanent && stream.Resolve(above.Child(above.Key))?.Type == Engine_SaveLuaStream.TLight));
			int callsPart = (thread.Stack.Count > 0 ? thread.Stack[^1] : 0) + 1;
			if (!lua || thread.Parts[callsPart] is not byte[] calls || thread.Parts[callsPart + 1] is not byte[] state)
			{
				continue;
			}

			int current = (int)U32(state, 0);
			if (current >= 1 && current <= run)
			{
				continue;
			}

			// The slots only our frames used: from the first one's func to the shipped frame's func.
			int from = thread.Calls[1].Func, to = first.Func;
			var dead = new Dictionary<Value, HashSet<int>>(ReferenceEqualityComparer.Instance) { [thread] = new HashSet<int>() };
			for (int slot = from; slot < to; slot++)
			{
				dead[thread].Add(thread.Stack[slot]);
			}

			var outside = new HashSet<int>();
			Backs(stream.Root, dead, outside);
			for (int slot = from; slot < to; slot++)
			{
				Value held = thread.Child(thread.Stack[slot]);
				Value? target = stream.Resolve(held);
				if (target == null || target.Type != Engine_SaveLuaStream.TPermanent)
				{
					continue;
				}

				var defs = new HashSet<int>();
				Defs(held, defs);
				if (!defs.Overlaps(outside))
				{
					thread.Parts[thread.Stack[slot]] = Value.Nil();
				}
			}

			var rebuilt = new byte[4 + 20 * (count - run)];
			WriteU32(rebuilt, 0, (uint)(count - run));
			Buffer.BlockCopy(calls, 4, rebuilt, 4, 20);
			Buffer.BlockCopy(calls, 4 + 20 * (1 + run), rebuilt, 24, 20 * (count - 1 - run));
			thread.Parts[callsPart] = rebuilt;
			var newState = (byte[])state.Clone();
			if (current > run)
			{
				WriteU32(newState, 0, (uint)(current - run));
			}

			thread.Parts[callsPart + 1] = newState;
			unwound++;
		}

		return unwound;
	}

	/// <summary>
	/// Our values in the slots below a thread's first frame (no frame reads them: the slots of frames that
	/// were unwound) are cleared where nothing else in the stream refers to them.
	/// </summary>
	private static int ClearDeadSlots(Engine_SaveLuaStream stream, Names names)
	{
		bool Ours(Value? v) => v != null && v.Type == Engine_SaveLuaStream.TPermanent && names.Ours.ContainsKey(KeyOf(stream, v));
		Graph g = Walk(stream);
		var dead = new Dictionary<Value, HashSet<int>>(ReferenceEqualityComparer.Instance);
		foreach (Value thread in g.Threads)
		{
			int end = thread.Calls.Count > 1 ? Math.Min(thread.Calls[1].Func, thread.Stack.Count) : 0;
			var set = new HashSet<int>();
			for (int slot = 1; slot < end; slot++)
			{
				if (Ours(stream.Resolve(thread.Child(thread.Stack[slot]))))
				{
					set.Add(thread.Stack[slot]);
				}
			}

			if (set.Count > 0)
			{
				dead[thread] = set;
			}
		}

		if (dead.Count == 0)
		{
			return 0;
		}

		var outside = new HashSet<int>();
		Backs(stream.Root, dead, outside);
		int cleared = 0;
		foreach ((Value thread, HashSet<int> parts) in dead)
		{
			foreach (int part in parts)
			{
				var defs = new HashSet<int>();
				Defs(thread.Child(part), defs);
				if (!defs.Overlaps(outside))
				{
					thread.Parts[part] = Value.Nil();
					cleared++;
				}
			}
		}

		return cleared;
	}

	private static uint U32(byte[] b, int at) => (uint)((b[at] << 24) | (b[at + 1] << 16) | (b[at + 2] << 8) | b[at + 3]);

	private static void WriteU32(byte[] b, int at, uint value)
	{
		b[at] = (byte)(value >> 24);
		b[at + 1] = (byte)(value >> 16);
		b[at + 2] = (byte)(value >> 8);
		b[at + 3] = (byte)value;
	}

	private static byte[] Convert(Engine_SaveLuaStream stream, Names names)
	{
		bool Ours(Value? v) => v != null && v.Type == Engine_SaveLuaStream.TPermanent && names.Ours.ContainsKey(KeyOf(stream, v));
		Graph g = Walk(stream);

		// What goes: (parent, part) → replaced by nil, or removed with the part after it (a root key's value).
		var drops = new List<(Value Parent, int Part, bool Pair, string Why)>();
		Value root = stream.Root;
		foreach ((int key, int value) in root.Pairs)
		{
			string? name = stream.Resolve(root.Child(key))?.Text;
			if (name == null || !ShippedRootKeys.Contains(name))
			{
				drops.Add((root, key, true, "root key " + name));
			}
		}

		var parked = new HashSet<Value>(ReferenceEqualityComparer.Instance);
		foreach (Value thread in g.Threads)
		{
			foreach (var call in thread.Calls.Skip(1))
			{
				if (call.Func >= 0 && call.Func < thread.Stack.Count && Ours(stream.Resolve(thread.Child(thread.Stack[call.Func]))))
				{
					parked.Add(thread);
				}
			}
		}

		foreach (Value table in g.Tables)
		{
			foreach ((int key, int value) in table.Pairs)
			{
				Value? v = stream.Resolve(table.Child(value));
				if (v != null && parked.Contains(v) && stream.Resolve(table.Child(key))?.Text == "custom_update")
				{
					drops.Add((table, value, false, "a parked custom_update"));
				}
			}
		}

		// Keep only drops whose definitions nothing outside the drops refers to.
		while (true)
		{
			var skip = new Dictionary<Value, HashSet<int>>(ReferenceEqualityComparer.Instance);
			foreach (var d in drops)
			{
				if (!skip.TryGetValue(d.Parent, out var set))
				{
					skip[d.Parent] = set = new HashSet<int>();
				}

				set.Add(d.Part);
				if (d.Pair)
				{
					set.Add(d.Part + 1);
				}
			}

			var outside = new HashSet<int>();
			Backs(root, skip, outside);
			int conflict = drops.FindIndex(d =>
			{
				var defs = new HashSet<int>();
				Defs(d.Parent.Child(d.Part), defs);
				if (d.Pair)
				{
					Defs(d.Parent.Child(d.Part + 1), defs);
				}

				return defs.Overlaps(outside);
			});
			if (conflict < 0)
			{
				break;
			}

			drops.RemoveAt(conflict);
		}

		// Functions of ours in shipped tables (never a frame's): the shipped name, else nil (a reference only).
		var frames = new HashSet<Value>(ReferenceEqualityComparer.Instance);
		foreach (Value thread in g.Threads)
		{
			foreach (var call in thread.Calls.Skip(1))
			{
				if (call.Func >= 0 && call.Func < thread.Stack.Count && stream.Resolve(thread.Child(thread.Stack[call.Func])) is { } f)
				{
					frames.Add(f);
				}
			}
		}

		foreach (Value p in g.Permanents)
		{
			uint hash = KeyOf(stream, p);
			if (frames.Contains(p) || !names.Ours.ContainsKey(hash) || !names.Shipped.TryGetValue(hash, out string? shipped))
			{
				continue;
			}

			Value key = p.Child(p.Key);
			if (!key.IsObject || stream.BackReferences.GetValueOrDefault(key.Ref) == 0)
			{
				p.Parts[p.Key] = Engine_SaveLuaStream.LightUserdata(Engine_SaveLuaStream.Fnv(shipped));
			}
		}

		foreach (Value table in g.Tables)
		{
			foreach ((int key, int value) in table.Pairs)
			{
				Value slot = table.Child(value);
				if (!slot.IsObject && Ours(stream.Resolve(slot)) && !names.Shipped.ContainsKey(KeyOf(stream, stream.Resolve(slot)!)))
				{
					table.Parts[value] = Value.Nil();
				}
			}
		}

		foreach (var group in drops.GroupBy(d => d.Parent, ReferenceEqualityComparer.Instance))
		{
			foreach (var d in group.OrderByDescending(d => d.Part))
			{
				if (d.Pair)
				{
					d.Parent.Parts.RemoveRange(d.Part, 2);
				}
				else
				{
					d.Parent.Parts[d.Part] = Value.Nil();
				}
			}
		}

		return stream.Write();
	}

	private static void Defs(Value v, HashSet<int> into)
	{
		if (!v.IsObject)
		{
			return;
		}

		if (v.Ref != 0)
		{
			into.Add(v.Ref);
		}

		foreach (object part in v.Parts)
		{
			if (part is Value child)
			{
				Defs(child, into);
			}
		}
	}

	private static void Backs(Value v, Dictionary<Value, HashSet<int>> skip, HashSet<int> into)
	{
		if (!v.IsObject)
		{
			if (v.Ref != 0)
			{
				into.Add(v.Ref);
			}

			return;
		}

		skip.TryGetValue(v, out var skipped);
		for (int i = 0; i < v.Parts.Count; i++)
		{
			if (v.Parts[i] is Value child && (skipped == null || !skipped.Contains(i)))
			{
				Backs(child, skip, into);
			}
		}
	}

	/// <summary>The check of <paramref name="save"/>'s Lua section; null when it has none.</summary>
	public static Report? CheckSave(SaveStream save, Names names, StockNames? stock)
	{
		Engine_SaveLuaStream? section = Section(save, out _);
		return section == null ? null : Check(section, names, stock);
	}

	public static Report? CheckSave(SaveStream save, Names names)
	{
		Engine_SaveLuaStream? section = Section(save, out _);
		return section == null ? null : Check(section, names);
	}
}
