using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using Refii.Mods;

namespace Refii.Game;

/// <summary>Kind of message emitted by the game VM's F6 Lua console wrapper.</summary>
public enum DevLuaOutputKind
{
	Stdout,
	Return,
	Error,
	Done,
}

/// <summary>One parsed chunk packet sent over <c>Refii.signal("refii.console", ...)</c>.</summary>
public readonly record struct DevLuaConsolePacket(
	long EvalId,
	DevLuaOutputKind Kind,
	int ChunkIndex,
	int ChunkTotal,
	string Text);

/// <summary>One completed logical output line from a Lua evaluation.</summary>
public readonly record struct DevLuaConsoleMessage(
	long EvalId,
	DevLuaOutputKind Kind,
	string Text);

/// <summary>
/// Pure Lua 5.1 REPL wrapper builder, chunked output reassembler, and command history buffer for
/// the F6 Lua tab. Zero Godot UI dependencies so every piece is testable headless.
/// </summary>
public static class GameDevLuaRunner
{
	/// <summary>
	/// Wraps <paramref name="userCode"/> in a Lua 5.1 REPL chunk that captures <c>print(...)</c>,
	/// tries expression evaluation (<c>return ...</c>) before statement compilation, runs inside
	/// <c>pcall</c>, formats returned values (including vectors and shallow tables), and streams
	/// output back via <c>Refii.signal("refii.console", ...)</c>.
	/// </summary>
	public static string BuildEvalChunk(long evalId, string userCode)
	{
		string literal = ModLuaLane.Literal(userCode ?? string.Empty);
		string idStr = evalId.ToString(CultureInfo.InvariantCulture);

		// Strict Lua 5.1: uses loadstring/load, select('#', ...), and two-variable pairs loops
		// so both Fable 2 (Lua 5.1.2) and Fable 3 (Havok Script) execute cleanly.
		return
			"local __id = " + idStr + "\n" +
			"local __src = " + literal + "\n" +
			"local function __emit(kind, txt)\n" +
			"\tif Refii == nil or Refii.signal == nil then return end\n" +
			"\tlocal s = tostring(txt or '')\n" +
			"\tlocal max = 700\n" +
			"\tlocal len = #s\n" +
			"\tif len == 0 then Refii.signal('refii.console', __id .. '|' .. kind .. '|1|1|') return end\n" +
			"\tlocal total = math.ceil(len / max)\n" +
			"\tfor i = 1, total do\n" +
			"\t\tlocal part = string.sub(s, (i - 1) * max + 1, i * max)\n" +
			"\t\tRefii.signal('refii.console', __id .. '|' .. kind .. '|' .. i .. '|' .. total .. '|' .. part)\n" +
			"\tend\n" +
			"end\n" +
			"local function __fmt(v, depth)\n" +
			"\tlocal t = type(v)\n" +
			"\tif t == 'string' then return string.format('%q', v) end\n" +
			"\tif t == 'table' then\n" +
			"\t\tif (depth or 0) >= 1 then return tostring(v) end\n" +
			"\t\tlocal parts, n = {}, 0\n" +
			"\t\tfor k, val in pairs(v) do\n" +
			"\t\t\tn = n + 1\n" +
			"\t\t\tif n > 12 then parts[#parts + 1] = '...' break end\n" +
			"\t\t\tparts[#parts + 1] = tostring(k) .. '=' .. __fmt(val, 1)\n" +
			"\t\tend\n" +
			"\t\treturn '{' .. table.concat(parts, ', ') .. '}'\n" +
			"\tend\n" +
			"\tif t == 'userdata' then\n" +
			"\t\tlocal ok, x, y, z = pcall(function() return v:GetX(), v:GetY(), v:GetZ() end)\n" +
			"\t\tif ok and type(x) == 'number' and type(y) == 'number' and type(z) == 'number' then\n" +
			"\t\t\treturn string.format('CVector3(%.3f, %.3f, %.3f)', x, y, z)\n" +
			"\t\tend\n" +
			"\tend\n" +
			"\treturn tostring(v)\n" +
			"end\n" +
			"local __loader = loadstring or load\n" +
			"local __fn, __cerr = __loader('return ' .. __src, '=console')\n" +
			"if not __fn then __fn, __cerr = __loader(__src, '=console') end\n" +
			"if not __fn then __emit('err', __cerr or 'compile error') __emit('done', '0') return end\n" +
			"local __old_print = _G.print\n" +
			"_G.print = function(...)\n" +
			"\tlocal n = select('#', ...)\n" +
			"\tlocal out = {}\n" +
			"\tfor i = 1, n do out[i] = tostring((select(i, ...))) end\n" +
			"\t__emit('out', table.concat(out, '\\t'))\n" +
			"end\n" +
			"local function __run(...)\n" +
			"\tlocal n = select('#', ...)\n" +
			"\tlocal ok = select(1, ...)\n" +
			"\tif not ok then\n" +
			"\t\t__emit('err', select(2, ...))\n" +
			"\t\t__emit('done', '0')\n" +
			"\t\treturn\n" +
			"\tend\n" +
			"\tif n > 1 then\n" +
			"\t\tlocal vals = {}\n" +
			"\t\tfor i = 2, n do vals[#vals + 1] = __fmt((select(i, ...)), 0) end\n" +
			"\t\t__emit('ret', table.concat(vals, ', '))\n" +
			"\tend\n" +
			"\t__emit('done', '1')\n" +
			"end\n" +
			"local __pcall_ok, __pcall_err = pcall(function() __run(pcall(__fn)) end)\n" +
			"_G.print = __old_print\n" +
			"if not __pcall_ok then __emit('err', __pcall_err) __emit('done', '0') end";
	}

	/// <summary>Parses a raw <c>refii.console</c> signal payload into a <see cref="DevLuaConsolePacket"/>.</summary>
	public static bool TryParseConsolePayload(string payload, out DevLuaConsolePacket packet)
	{
		packet = default;
		if (string.IsNullOrEmpty(payload))
		{
			return false;
		}

		int p1 = payload.IndexOf('|');
		if (p1 <= 0) return false;
		int p2 = payload.IndexOf('|', p1 + 1);
		if (p2 <= p1 + 1) return false;
		int p3 = payload.IndexOf('|', p2 + 1);
		if (p3 <= p2 + 1) return false;
		int p4 = payload.IndexOf('|', p3 + 1);
		if (p4 <= p3 + 1) return false;

		if (!long.TryParse(payload.AsSpan(0, p1), NumberStyles.Integer, CultureInfo.InvariantCulture, out long evalId))
		{
			return false;
		}

		DevLuaOutputKind kind;
		switch (payload.Substring(p1 + 1, p2 - p1 - 1))
		{
			case "out": kind = DevLuaOutputKind.Stdout; break;
			case "ret": kind = DevLuaOutputKind.Return; break;
			case "err": kind = DevLuaOutputKind.Error; break;
			case "done": kind = DevLuaOutputKind.Done; break;
			default: return false;
		}

		if (!int.TryParse(payload.AsSpan(p2 + 1, p3 - p2 - 1), NumberStyles.Integer, CultureInfo.InvariantCulture, out int index) ||
			!int.TryParse(payload.AsSpan(p3 + 1, p4 - p3 - 1), NumberStyles.Integer, CultureInfo.InvariantCulture, out int total) ||
			index < 1 || total < 1 || index > total)
		{
			return false;
		}

		packet = new DevLuaConsolePacket(evalId, kind, index, total, payload[(p4 + 1)..]);
		return true;
	}

	/// <summary>Reassembles multi-chunk <c>refii.console</c> packets into complete messages.</summary>
	public sealed class ConsoleAssembler
	{
		private readonly Dictionary<(long EvalId, DevLuaOutputKind Kind), (int ExpectedTotal, StringBuilder Buffer)> _partial = new();

		public DevLuaConsoleMessage? Push(string payload)
		{
			if (!TryParseConsolePayload(payload, out DevLuaConsolePacket packet))
			{
				return null;
			}

			if (packet.ChunkTotal == 1)
			{
				_partial.Remove((packet.EvalId, packet.Kind));
				return new DevLuaConsoleMessage(packet.EvalId, packet.Kind, packet.Text);
			}

			var key = (packet.EvalId, packet.Kind);
			if (packet.ChunkIndex == 1 || !_partial.TryGetValue(key, out var acc) || acc.ExpectedTotal != packet.ChunkTotal)
			{
				acc = (packet.ChunkTotal, new StringBuilder());
				_partial[key] = acc;
			}

			acc.Buffer.Append(packet.Text);
			if (packet.ChunkIndex < packet.ChunkTotal)
			{
				return null;
			}

			_partial.Remove(key);
			return new DevLuaConsoleMessage(packet.EvalId, packet.Kind, acc.Buffer.ToString());
		}

		public void ClearFor(long evalId)
		{
			var keys = new List<(long, DevLuaOutputKind)>();
			foreach (var k in _partial.Keys)
			{
				if (k.EvalId == evalId)
				{
					keys.Add(k);
				}
			}

			foreach (var k in keys)
			{
				_partial.Remove(k);
			}
		}
	}

	/// <summary>Command history ring buffer supporting Up/Down navigation with in-progress draft preservation.</summary>
	public sealed class LuaCommandHistory
	{
		private readonly int _capacity;
		private readonly List<string> _entries = new();
		private int _cursor = -1;
		private string _draft = string.Empty;

		public LuaCommandHistory(int capacity = 100)
		{
			_capacity = Math.Max(1, capacity);
		}

		public int Count => _entries.Count;

		public void Add(string command)
		{
			string trimmed = command?.Trim() ?? string.Empty;
			if (trimmed.Length == 0)
			{
				ResetNavigation();
				return;
			}

			if (_entries.Count == 0 || !string.Equals(_entries[^1], trimmed, StringComparison.Ordinal))
			{
				_entries.Add(trimmed);
				if (_entries.Count > _capacity)
				{
					_entries.RemoveAt(0);
				}
			}

			ResetNavigation();
		}

		public void ResetNavigation()
		{
			_cursor = -1;
			_draft = string.Empty;
		}

		public string? Previous(string currentText)
		{
			if (_entries.Count == 0)
			{
				return null;
			}

			if (_cursor < 0)
			{
				_draft = currentText;
				_cursor = _entries.Count - 1;
			}
			else if (_cursor > 0)
			{
				_cursor--;
			}

			return _entries[_cursor];
		}

		public string? Next()
		{
			if (_cursor < 0)
			{
				return null;
			}

			if (_cursor < _entries.Count - 1)
			{
				_cursor++;
				return _entries[_cursor];
			}

			_cursor = -1;
			return _draft;
		}
	}
}
