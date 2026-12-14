namespace Refii.Tests.Save;

using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Text;
using Refii.Save;

/// <summary>
/// A synthetic game save for the tests: a <see cref="SaveStream"/> tokenised and chunked the way the guest
/// writes one, so the readers can be fed a file. Test-only — the app never writes a game save file
/// (SaveFilesNeverWrittenTests); this lives beside the tests that need fixtures.
/// </summary>
public static class SaveStreamFixture
{
	/// <summary>The raw bytes a chunk inflates to — the guest's own chunking.</summary>
	public const int ChunkRaw = 8192;

	/// <summary>The stream as a fixture file at <paramref name="path"/> (a test's own temporary folder).</summary>
	public static void WriteFixtureFile(this SaveStream stream, string path) =>
		File.WriteAllBytes(path, Deflate(stream.Serialize()));

	/// <summary>The documents tokenised, then the tail.</summary>
	public static byte[] Serialize(this SaveStream stream)
	{
		var writer = new Writer();
		foreach (SaveNode document in stream.Documents)
		{
			writer.Document(document);
		}

		writer.Append(stream.Tail);
		return writer.ToArray();
	}

	/// <summary>
	/// <paramref name="raw"/> as the guest's chunked stream: one zlib stream, a sync flush every
	/// <paramref name="chunkRaw"/> bytes, each flushed run prefixed by its compressed and raw
	/// sizes, no final block.
	/// </summary>
	public static byte[] Deflate(byte[] raw, int chunkRaw = ChunkRaw)
	{
		if (chunkRaw <= 0)
			throw new ArgumentOutOfRangeException(nameof(chunkRaw));
		var compressed = new MemoryStream();
		var file = new MemoryStream();
		// Never disposed: disposing writes the final block and the checksum, which the guest's
		// own writer never emits. The stream holds no native handle on .NET 8+.
		// SmallestSize is zlib level 9: the header reads 78 DA, the guest's own. inflate takes any
		// level (FLEVEL is informational), so this is sameness, not a dependency.
		var deflater = new ZLibStream(compressed, CompressionLevel.SmallestSize, leaveOpen: true);
		long taken = 0;
		Span<byte> header = stackalloc byte[8];
		for (int pos = 0; pos < raw.Length || (pos == 0 && raw.Length == 0); pos += chunkRaw)
		{
			int size = Math.Min(chunkRaw, raw.Length - pos);
			deflater.Write(raw, pos, size);
			deflater.Flush();  // a Z_SYNC_FLUSH: the chunk's bytes inflate on their own
			long produced = compressed.Length - taken;
			WriteU32(header, (uint)produced);
			WriteU32(header[4..], (uint)size);
			file.Write(header);
			file.Write(compressed.GetBuffer(), (int)taken, (int)produced);
			taken = compressed.Length;
			if (raw.Length == 0)
			{
				break;
			}
		}

		return file.ToArray();
	}

	private static void WriteU32(Span<byte> at, uint value)
	{
		at[0] = (byte)(value >> 24);
		at[1] = (byte)(value >> 16);
		at[2] = (byte)(value >> 8);
		at[3] = (byte)value;
	}

	private sealed class Writer
	{
		private readonly MemoryStream _out = new();
		private readonly Dictionary<string, int> _strings = new(StringComparer.Ordinal);

		public byte[] ToArray() => _out.ToArray();

		public void Append(byte[] bytes) => _out.Write(bytes, 0, bytes.Length);

		private void U8(byte v) => _out.WriteByte(v);
		private void U16(ushort v) { _out.WriteByte((byte)(v >> 8)); _out.WriteByte((byte)v); }
		private void U32(uint v) { _out.WriteByte((byte)(v >> 24)); _out.WriteByte((byte)(v >> 16)); _out.WriteByte((byte)(v >> 8)); _out.WriteByte((byte)v); }

		private void Name(string text)
		{
			if (_strings.TryGetValue(text, out int index))
			{
				U16((ushort)index);
				return;
			}

			index = _strings.Count;
			if (index > ushort.MaxValue) throw new InvalidDataException("save string table is full");
			_strings[text] = index;
			U16((ushort)index);
			byte[] bytes = Encoding.Latin1.GetBytes(text);
			U32((uint)(bytes.Length + 1));
			_out.Write(bytes, 0, bytes.Length);
			U8(0);
		}

		private void Value(object value)
		{
			switch (value)
			{
				case string s: U8(1); Name(s); break;
				case uint u: U8(2); U32(u); break;
				case int i: U8(3); U32(unchecked((uint)i)); break;
				case float f: U8(4); U32(unchecked((uint)BitConverter.SingleToInt32Bits(f))); break;
				case bool b: U8(5); U8(b ? (byte)1 : (byte)0); break;
				default: throw new InvalidDataException($"save value of type {value.GetType().Name} cannot be written");
			}
		}

		public void Document(SaveNode root)
		{
			_strings.Clear();
			Element(root, 0);
			U8(5);
		}

		private void Element(SaveNode node, int depth)
		{
			if (depth >= 128) throw new InvalidDataException("save nesting limit exceeded");
			U8(0);
			Name(node.Name);
			foreach ((string key, object value) in node.Attributes)
			{
				U8(3);
				Name(key);
				Value(value);
			}

			int textAt = node.Text is null ? -1 : Math.Clamp(node.TextAt, 0, node.Children.Count);
			for (int i = 0; i <= node.Children.Count; ++i)
			{
				if (i == textAt)
				{
					U8(2);
					Value(node.Text!);
				}

				if (i < node.Children.Count)
				{
					Element(node.Children[i], depth + 1);
				}
			}

			U8(1);
		}
	}
}
