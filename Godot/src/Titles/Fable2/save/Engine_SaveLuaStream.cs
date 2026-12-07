using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Threading;

namespace Refii.Titles.Fable2;

using Refii.Save;

/// <summary>
/// The Lua section of a Fable 2 save: the Pluto stream of <c>GetSaveTable()</c>, read into objects and
/// written back byte for byte.
/// </summary>
/// <remarks>
/// <para>WHERE IT IS. <c>mainsave.bin</c> (and <c>failquestsave.bin</c>) inflate to the Header and
/// EntityManager documents, then other sections, then the <c>LuaManagerData</c> document; the Pluto
/// stream follows its <c>05</c> to the end of the data. Nothing records its size.</para>
/// <para>THE FORMAT, as the disc executable writes and reads it (big-endian words; <c>pluto_persist</c>
/// 0x82BF4688, <c>pluto_unpersist</c> 0x82BF59A0). An object is a word `1`, its reference (a counter,
/// +1 for every new object in the order written) and its type; a word `0` and a reference is one
/// written before (0: nil). Types: 1 boolean, 2 light userdata, 3 number (a float), 4 string
/// (length, bytes), 5 table (a special word; then a closure, or the metatable and key/value pairs to a
/// nil key, 0x82BF4CF8), 6 Lua closure (a byte nups, the proto, nups upvalues, the environment — nil for
/// the globals: <c>pluto_persistfunction</c> 0x82BF3EE0), 7 userdata, 8 thread (the stack, the call
/// infos as five words each — base, func, top, nresults, savedpc — then six words of state and the open
/// upvalues to a nil), 9 proto (constants, protos, the code as words, then nups, numparams, is_vararg,
/// maxstacksize: 0x82BF4038; no debug information), 10 upvalue (its value) and 101 a permanent (its
/// key, looked up in the permanents table on load: 0x82BF5EDC..5EE8).</para>
/// </remarks>
public sealed class Engine_SaveLuaStream
{
	public const int TBoolean = 1, TLight = 2, TNumber = 3, TString = 4, TTable = 5, TClosure = 6, TUserdata = 7,
		TThread = 8, TProto = 9, TUpvalue = 10, TPermanent = 101;

	/// <summary>One value of the stream.</summary>
	public sealed class Value
	{
		/// <summary>0 nil, a back reference (<see cref="IsObject"/> false), or an object's own reference.</summary>
		public int Ref;
		public bool IsObject;
		public int Type;

		/// <summary>The object's bytes and children in stream order (<c>byte[]</c> or <see cref="Value"/>).</summary>
		public List<object> Parts = new();

		/// <summary>For a thread: the indices in <see cref="Parts"/> of its stack slots, and its call infos.</summary>
		public List<int> Stack = new();
		public List<(int Base, int Func, int Top, int Results, int SavedPc)> Calls = new();

		/// <summary>For a table: the indices in <see cref="Parts"/> of each key and value, and the metatable.</summary>
		public List<(int Key, int Value)> Pairs = new();
		public int Metatable = -1;

		/// <summary>For a closure: the proto, the upvalues and the environment; a permanent: its key.</summary>
		public int Proto = -1, Env = -1, Key = -1;
		public List<int> Upvalues = new();

		public static Value Nil() => new() { Ref = 0 };

		public static Value Back(int reference) => new() { Ref = reference };

		public bool IsNil => !IsObject && Ref == 0;

		public Value Child(int index) => (Value)Parts[index];

		/// <summary>A light userdata's value (a permanent's FNV hash).</summary>
		public uint Light => Type == TLight && Parts.Count > 0 && Parts[0] is byte[] b ? ReadU32(b, 0) : 0;

		public string? Text => Type == TString && Parts.Count > 0 && Parts[0] is byte[] b && b.Length >= 4
			? Encoding.Latin1.GetString(b, 4, b.Length - 4) : null;
	}

	public Value Root { get; private set; } = Value.Nil();

	/// <summary>Every object by the reference it was read with.</summary>
	public Dictionary<int, Value> Objects { get; } = new();

	/// <summary>How many back references name each reference.</summary>
	public Dictionary<int, int> BackReferences { get; } = new();

	/// <summary>The object a value is: itself, or the one a back reference names; null for nil.</summary>
	public Value? Resolve(Value value)
	{
		if (value.IsObject)
		{
			return value;
		}

		return value.Ref != 0 && Objects.TryGetValue(value.Ref, out Value? target) ? target : null;
	}

	// ---------------------------------------------------------------- reading

	public static Engine_SaveLuaStream Parse(byte[] bytes)
	{
		var stream = new Engine_SaveLuaStream();
		var reader = new Reader(bytes, stream);
		Exception? failure = null;
		// Pluto recurses per nesting level (the quest lists are linked lists hundreds deep).
		var thread = new Thread(() =>
		{
			try
			{
				stream.Root = reader.Read();
				if (reader.Position != bytes.Length)
				{
					throw new InvalidDataException($"the Lua section ends at {reader.Position} of {bytes.Length}");
				}
			}
			catch (Exception e) when (e is InvalidDataException or IndexOutOfRangeException or ArgumentException)
			{
				failure = e is InvalidDataException ? e : new InvalidDataException("the Lua section is truncated: " + e.Message);
			}
		}, 256 * 1024 * 1024);
		thread.Start();
		thread.Join();
		if (failure != null)
		{
			throw failure;
		}

		return stream;
	}

	private sealed class Reader
	{
		private readonly byte[] _b;
		private readonly Engine_SaveLuaStream _stream;
		public int Position;

		public Reader(byte[] bytes, Engine_SaveLuaStream stream)
		{
			_b = bytes;
			_stream = stream;
		}

		private int I32()
		{
			int v = (int)ReadU32(_b, Position);
			Position += 4;
			return v;
		}

		private byte[] Raw(int count)
		{
			if (count < 0 || Position + count > _b.Length)
			{
				throw new InvalidDataException($"the Lua section is truncated at {Position}");
			}

			var raw = new byte[count];
			Buffer.BlockCopy(_b, Position, raw, 0, count);
			Position += count;
			return raw;
		}

		private int Peek(int at) => (int)ReadU32(_b, at);

		public Value Read()
		{
			int flag = I32();
			if (flag == 0)
			{
				int back = I32();
				if (back != 0)
				{
					_stream.BackReferences[back] = _stream.BackReferences.GetValueOrDefault(back) + 1;
				}

				return Value.Back(back);
			}

			var o = new Value { IsObject = true, Ref = I32(), Type = I32() };
			_stream.Objects[o.Ref] = o;
			switch (o.Type)
			{
				case TBoolean:
				case TLight:
				case TNumber:
					o.Parts.Add(Raw(4));
					break;
				case TString:
					o.Parts.Add(Raw(4 + Peek(Position)));
					break;
				case TTable:
				{
					int special = Peek(Position);
					o.Parts.Add(Raw(4));
					if (special != 0)
					{
						o.Parts.Add(Read());
						break;
					}

					o.Metatable = o.Parts.Count;
					o.Parts.Add(Read());
					while (true)
					{
						Value key = Read();
						o.Parts.Add(key);
						if (key.IsNil)
						{
							break;
						}

						o.Parts.Add(Read());
						o.Pairs.Add((o.Parts.Count - 2, o.Parts.Count - 1));
					}

					break;
				}
				case TClosure:
				{
					int nups = _b[Position];
					o.Parts.Add(Raw(1));
					o.Proto = o.Parts.Count;
					o.Parts.Add(Read());
					for (int i = 0; i < nups; i++)
					{
						o.Upvalues.Add(o.Parts.Count);
						o.Parts.Add(Read());
					}

					o.Env = o.Parts.Count;
					o.Parts.Add(Read());
					break;
				}
				case TUserdata:
				{
					int special = Peek(Position);
					o.Parts.Add(Raw(4));
					if (special != 0)
					{
						o.Parts.Add(Read());
						break;
					}

					o.Parts.Add(Raw(4 + Peek(Position)));
					o.Metatable = o.Parts.Count;
					o.Parts.Add(Read());
					break;
				}
				case TThread:
				{
					int size = Peek(Position);
					o.Parts.Add(Raw(4));
					for (int i = 0; i < size; i++)
					{
						o.Stack.Add(o.Parts.Count);
						o.Parts.Add(Read());
					}

					int calls = Peek(Position);
					byte[] info = Raw(4 + 20 * calls);
					o.Parts.Add(info);
					for (int i = 0; i < calls; i++)
					{
						int at = 4 + 20 * i;
						o.Calls.Add(((int)ReadU32(info, at), (int)ReadU32(info, at + 4), (int)ReadU32(info, at + 8),
							(int)ReadU32(info, at + 12), (int)ReadU32(info, at + 16)));
					}

					o.Parts.Add(Raw(21));
					while (true)
					{
						Value upvalue = Read();
						o.Parts.Add(upvalue);
						if (upvalue.IsNil)
						{
							break;
						}

						o.Parts.Add(Raw(4));
					}

					break;
				}
				case TProto:
				{
					int constants = Peek(Position);
					o.Parts.Add(Raw(4));
					for (int i = 0; i < constants; i++)
					{
						o.Parts.Add(Read());
					}

					int protos = Peek(Position);
					o.Parts.Add(Raw(4));
					for (int i = 0; i < protos; i++)
					{
						o.Parts.Add(Read());
					}

					o.Parts.Add(Raw(4 + 4 * Peek(Position) + 4));
					break;
				}
				case TUpvalue:
					o.Parts.Add(Read());
					break;
				case TPermanent:
					o.Key = o.Parts.Count;
					o.Parts.Add(Read());
					break;
				default:
					throw new InvalidDataException($"unknown Pluto type {o.Type} at {Position - 4}");
			}

			return o;
		}
	}

	// ---------------------------------------------------------------- writing

	/// <summary>The stream with every object numbered in the order written, as Pluto numbers them.</summary>
	public byte[] Write()
	{
		var output = new MemoryStream();
		var renumbered = new Dictionary<int, int>();
		int counter = 0;
		Exception? failure = null;
		var thread = new Thread(() =>
		{
			try
			{
				Emit(Root);
			}
			catch (InvalidDataException e)
			{
				failure = e;
			}
		}, 256 * 1024 * 1024);
		thread.Start();
		thread.Join();
		if (failure != null)
		{
			throw failure;
		}

		return output.ToArray();

		void Word(int value)
		{
			Span<byte> b = stackalloc byte[4];
			WriteU32(b, (uint)value);
			output.Write(b);
		}

		void Emit(Value value)
		{
			if (!value.IsObject)
			{
				Word(0);
				if (value.Ref == 0)
				{
					Word(0);
					return;
				}

				if (!renumbered.TryGetValue(value.Ref, out int to))
				{
					throw new InvalidDataException($"a back reference to {value.Ref} comes before the object");
				}

				Word(to);
				return;
			}

			Word(1);
			counter++;
			if (value.Ref != 0)
			{
				renumbered[value.Ref] = counter;
			}

			Word(counter);
			Word(value.Type);
			foreach (object part in value.Parts)
			{
				if (part is byte[] bytes)
				{
					output.Write(bytes);
				}
				else
				{
					Emit((Value)part);
				}
			}
		}
	}

	/// <summary>A light userdata object (a permanent's key).</summary>
	public static Value LightUserdata(uint value)
	{
		var bytes = new byte[4];
		WriteU32(bytes, value);
		return new Value { IsObject = true, Type = TLight, Parts = { bytes } };
	}

	// ---------------------------------------------------------------- the section in a save

	/// <summary>
	/// The offset in <paramref name="save"/>'s tail where the Pluto stream begins (after the
	/// <c>LuaManagerData</c> document), or -1 when the save has no Lua section.
	/// </summary>
	public static int FindIn(SaveStream save)
	{
		byte[] tail = save.Tail;
		byte[] name = Encoding.ASCII.GetBytes("LuaManagerData");
		int at = tail.AsSpan().IndexOf(name);
		if (at < 0)
		{
			return -1;
		}

		for (int start = at - 1; start >= Math.Max(0, at - 16); start--)
		{
			byte[] rest = tail[start..];
			SaveStream document;
			try
			{
				document = SaveStream.Parse(rest);
			}
			catch (Exception e) when (e is InvalidDataException or IndexOutOfRangeException or ArgumentException)
			{
				continue;
			}

			if (document.Documents.Count == 1 && document.Documents[0].Name == "LuaManagerData")
			{
				return start + rest.Length - document.Tail.Length;
			}
		}

		return -1;
	}

	/// <summary>FNV-1 (32-bit), the game's <c>FNVHash</c>: a permanent's key.</summary>
	public static uint Fnv(string name)
	{
		uint hash = 0x811C9DC5;
		foreach (byte b in Encoding.UTF8.GetBytes(name))
		{
			hash = unchecked(hash * 0x01000193) ^ b;
		}

		return hash;
	}

	private static uint ReadU32(byte[] b, int at) =>
		(uint)((b[at] << 24) | (b[at + 1] << 16) | (b[at + 2] << 8) | b[at + 3]);

	private static void WriteU32(Span<byte> at, uint value)
	{
		at[0] = (byte)(value >> 24);
		at[1] = (byte)(value >> 16);
		at[2] = (byte)(value >> 8);
		at[3] = (byte)value;
	}
}
