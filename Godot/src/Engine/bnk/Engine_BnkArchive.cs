using System;
using System.Buffers;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Threading;

namespace Refii.Bnk;

public sealed class BnkArchive : IDisposable
{
	private const int ChunkHeaderSize = 8;
	private const int V3HeaderSize = 9;
	private const int CompressedChunkSize = 0x8000;

	/// <summary>
	/// Fable 3's bank. The header file is the table alone and the entries' bytes are a second
	/// file, <c>&lt;bank&gt;.dat</c>, at offsets from its start. The table carries no terminator
	/// chunk, keys each record by <see cref="Refii.Core.Engine_GameHash.ResourcePath"/>, and
	/// follows the records with the names in record order.
	/// </summary>
	private const uint FormatSeparateData = 4;

	/// <summary>
	/// After each format-4 name: a 16-byte digest, two u32 sizes and a u32 kind. Nothing here
	/// reads them.
	/// </summary>
	private const int SeparateDataNameTrailer = 28;

	private Stream _stream;
	private readonly uint _dataBaseOffset;
	private readonly bool _offsetsAreAbsolute;

	/// <summary>
	/// The bank's bytes as a memory map when it was opened from a file or from an uncompressed
	/// entry of a mapped bank; null when it was opened from a managed copy. Reads through the map
	/// take no lock and copy nothing but the entry the caller asked for.
	/// </summary>
	private BnkMappedRange? _range;
	private bool _ownsRange;
	private bool _hasData;

	private BnkArchive(
		string archivePath,
		Stream stream,
		int formatVersion,
		bool fileDataCompressed,
		uint dataBaseOffset,
		bool offsetsAreAbsolute,
		IReadOnlyList<BnkEntry> entries,
		BnkMappedRange? range,
		bool ownsRange)
	{
		ArchivePath = archivePath;
		_stream = stream;
		_range = range;
		_ownsRange = ownsRange;
		FormatVersion = formatVersion;
		FileDataCompressed = fileDataCompressed;
		_dataBaseOffset = dataBaseOffset;
		_offsetsAreAbsolute = offsetsAreAbsolute;
		Entries = entries;
		DataIsSeparate = formatVersion == FormatSeparateData;
		_hasData = !DataIsSeparate;
	}

	public string ArchivePath { get; }

	public string ArchiveName => Path.GetFileNameWithoutExtension(ArchivePath);

	public int FormatVersion { get; }

	public bool FileDataCompressed { get; }

	public IReadOnlyList<BnkEntry> Entries { get; }

	/// <summary>True when entries are read out of a memory map rather than a stream or a copy.</summary>
	public bool IsMapped => _range is not null;

	/// <summary>
	/// The entries' bytes are not in this file but in <c>&lt;bank&gt;.dat</c> (format 4). Until
	/// <see cref="AttachData"/> supplies them, only the table can be read.
	/// </summary>
	public bool DataIsSeparate { get; }

	/// <summary>False only for a separate-data bank whose <c>.dat</c> has not been attached.</summary>
	public bool HasData => _hasData;

	/// <summary>
	/// Opens a bank file. A separate-data bank takes its <c>.dat</c> from beside it when that
	/// file exists; otherwise the caller attaches it.
	/// </summary>
	public static bool TryOpen(string path, out BnkArchive? archive, out string error)
	{
		archive = null;
		error = string.Empty;

		FileStream? stream = null;
		BnkMappedRange? range = null;
		try
		{
			stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
			BnkMappedRange.TryMapFile(stream, out range);
			archive = Parse(path, stream, range, ownsRange: true);
			stream = null;
			range = null;

			string dataPath = path + ".dat";
			if (archive.DataIsSeparate && File.Exists(dataPath))
			{
				stream = new FileStream(
					dataPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
				BnkMappedRange.TryMapFile(stream, out range);
				archive.AttachData(stream, range, ownsRange: true);
			}

			return true;
		}
		catch (Exception exception)
		{
			range?.Dispose();
			stream?.Dispose();
			archive?.Dispose();
			archive = null;
			error = exception.Message;
			return false;
		}
	}

	/// <summary>
	/// Gives a separate-data bank its <c>.dat</c>: <paramref name="stream"/> over the data file's
	/// bytes, and <paramref name="range"/> mapping the same bytes when they are mapped. The
	/// archive disposes the stream, and the range when <paramref name="ownsRange"/>.
	/// </summary>
	public void AttachData(Stream stream, BnkMappedRange? range, bool ownsRange)
	{
		if (!DataIsSeparate)
		{
			throw new InvalidOperationException($"{ArchivePath} keeps its data in the bank itself");
		}

		if (_hasData)
		{
			throw new InvalidOperationException($"{ArchivePath} already has its data attached");
		}

		_stream = stream;
		_range = range;
		_ownsRange = ownsRange;
		_hasData = true;
		AttachedHeapBytes = range is null && stream is MemoryStream ? stream.Length : 0;
	}

	/// <summary>
	/// How much of the attached <c>.dat</c> sits on the managed heap: the whole of it when it was
	/// copied out of a compressed outer entry, nothing when it is mapped.
	/// </summary>
	public long AttachedHeapBytes { get; private set; }

	/// <summary>
	/// Opens a bank that lives inside a mapped range — a nested container stored uncompressed in
	/// a mapped outer bank. The range is borrowed: the outer archive owns the map.
	/// </summary>
	public static bool TryOpenMapped(
		string virtualName, BnkMappedRange range, out BnkArchive? archive, out string error)
	{
		archive = null;
		error = string.Empty;
		try
		{
			archive = Parse(virtualName, range.OpenStream(), range, ownsRange: false);
			return true;
		}
		catch (Exception exception)
		{
			error = exception.Message;
			return false;
		}
	}

	/// <summary>
	/// The mapped bytes of an entry stored uncompressed in a mapped bank, as a range the caller
	/// may open another archive over. False for a compressed entry or an unmapped bank.
	/// </summary>
	public bool TryMapEntry(BnkEntry entry, out BnkMappedRange? range)
	{
		range = null;
		if (_range is null || entry.IsCompressed)
		{
			return false;
		}

		long offset = GetEntryDataOffset(entry);
		if (offset < 0 || entry.Size > _range.Length - offset)
		{
			return false;
		}

		range = _range.Slice(offset, entry.Size);
		return true;
	}

	public static bool TryOpenBytes(
		string virtualName, byte[] bytes, out BnkArchive? archive, out string error)
	{
		archive = null;
		error = string.Empty;
		try
		{
			archive = Parse(virtualName, new MemoryStream(bytes, false));
			return true;
		}
		catch (Exception exception)
		{
			error = exception.Message;
			return false;
		}
	}

	private static BnkArchive Parse(
		string path, Stream stream, BnkMappedRange? range = null, bool ownsRange = false)
	{
		long fileSize = stream.Length;
		if (fileSize < V3HeaderSize + ChunkHeaderSize)
		{
			throw new InvalidDataException($"{path} is too small to contain a valid BNK header");
		}

		Span<byte> header = stackalloc byte[16];
		stream.Position = 0;
		ReadExact(stream, header);

		uint headerPointer = BinaryPrimitives.ReadUInt32BigEndian(header);
		uint formatWord = BinaryPrimitives.ReadUInt32BigEndian(header[4..]);
		bool fileDataCompressed = header[8] != 0;

		if (formatWord != 2 && formatWord != 3 && formatWord != FormatSeparateData)
		{
			throw new InvalidDataException(
				$"unsupported BNK format word 0x{formatWord:x8} in {path}");
		}

		if (headerPointer > fileSize)
		{
			throw new InvalidDataException($"BNK table offset exceeds bank size in {path}");
		}

		byte[] tableBytes;
		uint dataBaseOffset;
		bool offsetsAreAbsolute;

		if (formatWord == 2)
		{
			tableBytes = ReadCompressedTableChunks(stream, headerPointer, (ulong)fileSize, false);
			dataBaseOffset = 0;
			offsetsAreAbsolute = true;
		}
		else if (formatWord == FormatSeparateData)
		{
			tableBytes = ReadCompressedTableChunks(stream, V3HeaderSize, headerPointer, false);
			dataBaseOffset = 0;
			offsetsAreAbsolute = true;
		}
		else
		{
			tableBytes = ReadCompressedTableChunks(stream, V3HeaderSize, headerPointer, true);
			dataBaseOffset = headerPointer;
			offsetsAreAbsolute = false;
		}

		List<BnkEntry> entries;
		if (formatWord == FormatSeparateData)
		{
			entries = ParseSeparateDataEntryTable(tableBytes, fileDataCompressed, path);
		}
		else
		{
			try
			{
				entries = ParseEntryTable(tableBytes, fileDataCompressed, path);
			}
			catch (InvalidDataException) when (formatWord == 3 &&
				TryParseHashedEntryTable(tableBytes, fileDataCompressed, out List<BnkEntry>? hashedEntries))
			{
				entries = hashedEntries!;
			}
		}

		if (formatWord == FormatSeparateData)
		{
			// The file was the table and nothing else; the data comes from AttachData.
			stream.Dispose();
			if (ownsRange)
			{
				range?.Dispose();
			}

			stream = Stream.Null;
			range = null;
			ownsRange = false;
		}

		return new BnkArchive(
			path,
			stream,
			(int)formatWord,
			fileDataCompressed,
			dataBaseOffset,
			offsetsAreAbsolute,
			entries,
			range,
			ownsRange);
	}

	private static byte[] ReadCompressedTableChunks(
		Stream stream, ulong chunkOffset, ulong chunkLimit, bool hasZeroTerminator)
	{
		var compressed = new List<byte[]>();
		bool sawZeroTerminator = false;
		Span<byte> chunkHeader = stackalloc byte[ChunkHeaderSize];

		while (chunkOffset + ChunkHeaderSize <= chunkLimit)
		{
			stream.Position = (long)chunkOffset;
			ReadExact(stream, chunkHeader);

			uint compressedSize = BinaryPrimitives.ReadUInt32BigEndian(chunkHeader);
			if (compressedSize == 0)
			{
				sawZeroTerminator = true;
				break;
			}

			ulong dataOffset = chunkOffset + ChunkHeaderSize;
			ulong nextChunkOffset = dataOffset + compressedSize;
			if (nextChunkOffset > chunkLimit)
			{
				throw new InvalidDataException("compressed file-table chunk exceeds bank bounds");
			}

			var payload = new byte[compressedSize];
			ReadExact(stream, payload);
			compressed.Add(payload);
			chunkOffset = nextChunkOffset;
		}

		if (hasZeroTerminator && !sawZeroTerminator)
		{
			throw new InvalidDataException("missing compressed file-table terminator");
		}

		if (compressed.Count == 0)
		{
			return new byte[4];
		}

		if (compressed.Count == 1)
		{
			return InflateAll(compressed[0])
				   ?? throw new InvalidDataException("failed to decompress file-table stream");
		}

		int total = 0;
		foreach (byte[] chunk in compressed)
		{
			total += chunk.Length;
		}

		var joined = new byte[total];
		int written = 0;
		foreach (byte[] chunk in compressed)
		{
			Buffer.BlockCopy(chunk, 0, joined, written, chunk.Length);
			written += chunk.Length;
		}

		return InflateAll(joined)
			   ?? throw new InvalidDataException("failed to decompress file-table stream");
	}

	private static byte[]? InflateAll(byte[] source)
	{
		for (int wrapper = 0; wrapper < 3; wrapper++)
		{
			try
			{
				using var input = new MemoryStream(source, 0, source.Length, false);
				Stream decompressor = wrapper switch
				{
					0 => new ZLibStream(input, CompressionMode.Decompress, true),
					1 => new DeflateStream(input, CompressionMode.Decompress, true),
					_ => new GZipStream(input, CompressionMode.Decompress, true),
				};

				using (decompressor)
				{
					return ReadToEnd(decompressor, source.Length * 4);
				}
			}
			catch (InvalidDataException)
			{
			}
		}

		return null;
	}

	/// <summary>A stream's bytes, grown in a pooled buffer so only the exact-size result is garbage.</summary>
	private static byte[] ReadToEnd(Stream stream, int sizeHint)
	{
		byte[] buffer = System.Buffers.ArrayPool<byte>.Shared.Rent(Math.Max(sizeHint, 4096));
		try
		{
			int length = 0;
			while (true)
			{
				int read = stream.Read(buffer, length, buffer.Length - length);
				if (read == 0)
				{
					return buffer.AsSpan(0, length).ToArray();
				}

				length += read;
				if (length == buffer.Length)
				{
					byte[] larger = System.Buffers.ArrayPool<byte>.Shared.Rent(checked(buffer.Length * 2));
					Buffer.BlockCopy(buffer, 0, larger, 0, length);
					System.Buffers.ArrayPool<byte>.Shared.Return(buffer);
					buffer = larger;
				}
			}
		}
		finally
		{
			System.Buffers.ArrayPool<byte>.Shared.Return(buffer);
		}
	}

	/// <summary>An entry name as the mount spells it, forward slashes, in one string.</summary>
	private static string ReadEntryPath(byte[] table, int start, int length)
	{
		// UTF-8 never decodes to more chars than bytes.
		Span<char> chars = length <= 512 ? stackalloc char[512] : new char[length];
		int count = System.Text.Encoding.UTF8.GetChars(table.AsSpan(start, length), chars);
		chars = chars[..count];
		chars.Replace('\\', '/');
		return new string(chars);
	}

	private static List<BnkEntry> ParseEntryTable(
		byte[] table, bool fileDataCompressed, string path)
	{
		if (table.Length < 4)
		{
			throw new InvalidDataException($"decompressed file table is too small for {path}");
		}

		uint fileCount = BinaryPrimitives.ReadUInt32BigEndian(table);
		int position = 4;
		var entries = new List<BnkEntry>((int)Math.Min(fileCount, 1u << 20));

		for (uint index = 0; index < fileCount; ++index)
		{
			if (position + 4 > table.Length)
			{
				throw new InvalidDataException(
					$"unexpected end of file table while reading name length in {path}");
			}

			uint storedNameLength = BinaryPrimitives.ReadUInt32BigEndian(table.AsSpan(position));
			position += 4;
			if (storedNameLength == 0)
			{
				throw new InvalidDataException($"encountered zero-length entry name in {path}");
			}

			int maxNameEnd = (int)Math.Min(
				(long)table.Length, (long)position + storedNameLength + 1);
			int nullPosition = Array.IndexOf(table, (byte)0, position, maxNameEnd - position);
			if (nullPosition < 0)
			{
				throw new InvalidDataException(
					$"failed to locate a null terminator for a bank entry in {path}");
			}

			string relativePath = ReadEntryPath(table, position, nullPosition - position);
			position = nullPosition + 1;

			uint offset;
			uint size;
			uint storedSize;
			bool isCompressed;
			uint[] chunkSizes = Array.Empty<uint>();

			if (!fileDataCompressed)
			{
				if (position + 8 > table.Length)
				{
					throw new InvalidDataException(
						$"unexpected end of file table while reading entry metadata in {path}");
				}

				offset = BinaryPrimitives.ReadUInt32BigEndian(table.AsSpan(position));
				position += 4;
				size = BinaryPrimitives.ReadUInt32BigEndian(table.AsSpan(position));
				position += 4;
				storedSize = size;
				isCompressed = false;
			}
			else
			{
				if (position + 16 > table.Length)
				{
					throw new InvalidDataException(
						$"unexpected end of compressed file table in {path}");
				}

				offset = BinaryPrimitives.ReadUInt32BigEndian(table.AsSpan(position));
				position += 4;
				size = BinaryPrimitives.ReadUInt32BigEndian(table.AsSpan(position));
				position += 4;
				storedSize = BinaryPrimitives.ReadUInt32BigEndian(table.AsSpan(position));
				position += 4;
				uint chunkCount = BinaryPrimitives.ReadUInt32BigEndian(table.AsSpan(position));
				position += 4;

				if ((long)position + (long)chunkCount * 4 > table.Length)
				{
					throw new InvalidDataException(
						$"compressed entry chunk table exceeds file table in {path}");
				}

				chunkSizes = new uint[chunkCount];
				for (uint chunkIndex = 0; chunkIndex < chunkCount; ++chunkIndex)
				{
					chunkSizes[chunkIndex] =
						BinaryPrimitives.ReadUInt32BigEndian(table.AsSpan(position));
					position += 4;
				}

				isCompressed = true;
			}

			entries.Add(new BnkEntry
			{
				RelativePath = relativePath,
				Offset = offset,
				Size = size,
				StoredSize = storedSize,
				IsCompressed = isCompressed,
				ChunkSizes = chunkSizes,
			});
		}

		return entries;
	}

	/// <summary>
	/// The format-4 table:
	/// <code>
	/// u32 0, u32 count
	/// count records: u32 hash, u32 offset, u32 size
	///                (compressed: + u32 storedSize, u32 chunkCount, chunkCount × u32)
	/// count names:   u32 length (with the NUL), name, NUL, 28-byte trailer
	/// </code>
	/// Name i belongs to record i, and each name is checked against its record's hash, so a
	/// misaligned table is an error here, not a wrong file later.
	/// </summary>
	private static List<BnkEntry> ParseSeparateDataEntryTable(
		byte[] table, bool fileDataCompressed, string path)
	{
		if (table.Length < 8)
		{
			throw new InvalidDataException($"decompressed file table is too small for {path}");
		}

		uint fileCount = BinaryPrimitives.ReadUInt32BigEndian(table.AsSpan(4));
		int position = 8;
		if (!TryParseHashedTableBody(
				table, position, fileCount, fileDataCompressed, SeparateDataNameTrailer, path,
				out List<BnkEntry>? entries, out string error))
		{
			throw new InvalidDataException(error);
		}

		return entries!;
	}

	/// <summary>
	/// Fable 3 format-3 DLC banks (such as <c>retailer1..8.bnk</c>) store <c>u32 count</c>, then
	/// hashed records (<c>u32 hash, offset, size, ...</c>), then <c>count</c> names with no trailer.
	/// </summary>
	private static bool TryParseHashedEntryTable(
		byte[] table, bool fileDataCompressed, out List<BnkEntry>? entries)
	{
		entries = null;
		if (table.Length < 4)
		{
			return false;
		}

		uint fileCount = BinaryPrimitives.ReadUInt32BigEndian(table);
		return TryParseHashedTableBody(
			table, 4, fileCount, fileDataCompressed, 0, string.Empty, out entries, out _);
	}

	private static bool TryParseHashedTableBody(
		byte[] table,
		int position,
		uint fileCount,
		bool fileDataCompressed,
		int nameTrailerBytes,
		string path,
		out List<BnkEntry>? entries,
		out string error)
	{
		entries = null;
		error = string.Empty;

		var records = new List<(uint Hash, BnkEntry Entry)>((int)Math.Min(fileCount, 1u << 20));
		for (uint index = 0; index < fileCount; ++index)
		{
			int recordSize = fileDataCompressed ? 20 : 12;
			if (position + recordSize > table.Length)
			{
				error = $"unexpected end of file table in {path}";
				return false;
			}

			ReadOnlySpan<byte> record = table.AsSpan(position);
			uint hash = BinaryPrimitives.ReadUInt32BigEndian(record);
			uint offset = BinaryPrimitives.ReadUInt32BigEndian(record[4..]);
			uint size = BinaryPrimitives.ReadUInt32BigEndian(record[8..]);
			uint storedSize = size;
			uint[] chunkSizes = Array.Empty<uint>();
			position += recordSize;

			if (fileDataCompressed)
			{
				storedSize = BinaryPrimitives.ReadUInt32BigEndian(record[12..]);
				uint chunkCount = BinaryPrimitives.ReadUInt32BigEndian(record[16..]);
				if (chunkCount > 1u << 20 || (long)position + (long)chunkCount * 4 > table.Length)
				{
					error = $"compressed entry chunk table exceeds file table in {path}";
					return false;
				}

				chunkSizes = new uint[chunkCount];
				for (uint chunkIndex = 0; chunkIndex < chunkCount; ++chunkIndex)
				{
					chunkSizes[chunkIndex] =
						BinaryPrimitives.ReadUInt32BigEndian(table.AsSpan(position));
					position += 4;
				}
			}

			records.Add((hash, new BnkEntry
			{
				Offset = offset,
				Size = size,
				StoredSize = storedSize,
				IsCompressed = fileDataCompressed,
				ChunkSizes = chunkSizes,
			}));
		}

		var parsed = new List<BnkEntry>(records.Count);
		foreach ((uint hash, BnkEntry record) in records)
		{
			if (position + 4 > table.Length)
			{
				error = $"file table ends before its names in {path}";
				return false;
			}

			int storedLength = checked((int)BinaryPrimitives.ReadUInt32BigEndian(table.AsSpan(position)));
			position += 4;
			if (storedLength <= 0 || (long)position + storedLength + nameTrailerBytes > table.Length)
			{
				error = $"bank entry name exceeds file table in {path}";
				return false;
			}

			int nameLength = Array.IndexOf(table, (byte)0, position, storedLength) is int nul and >= 0
				? nul - position
				: storedLength;
			string name = System.Text.Encoding.UTF8.GetString(table, position, nameLength);
			position += storedLength + nameTrailerBytes;

			if (Refii.Core.Engine_GameHash.ResourcePath(name) != hash)
			{
				error = $"bank entry '{name}' does not match its record's hash 0x{hash:x8} in {path}";
				return false;
			}

			parsed.Add(new BnkEntry
			{
				RelativePath = name.Replace('\\', '/'),
				Offset = record.Offset,
				Size = record.Size,
				StoredSize = record.StoredSize,
				IsCompressed = record.IsCompressed,
				ChunkSizes = record.ChunkSizes,
			});
		}

		entries = parsed;
		return true;
	}

	public long GetEntryDataOffset(BnkEntry entry) =>
		_offsetsAreAbsolute ? entry.Offset : (long)_dataBaseOffset + entry.Offset;

	/// <summary>
	/// A SEEK AND A READ ARE ONE OPERATION, and the stream's position is shared state.
	///
	/// Every subsystem reads banks through this one archive object, so once anything reads off
	/// the main thread — the region build does — two readers interleaving `Position = x` and
	/// `ReadExact` hand each other the wrong bytes. It would not throw: it would decompress
	/// whatever happened to be at the other reader's offset and surface as a corrupt mesh or a
	/// texture from a different file, which is a bug that looks like a format problem.
	///
	/// Held for the I/O only. Inflation is pure CPU work on a private buffer and is the
	/// expensive half, so it stays outside and two threads can decompress at once.
	///
	/// A mapped bank never takes it: every read opens its own view of the map, so the region
	/// build's workers read the same bank at once.
	/// </summary>
	private readonly object _streamLock = new();

	public byte[] ReadEntryBytes(BnkEntry entry)
	{
		// Every byte of the range is written, inflated or zero-filled, so the array starts uncleared.
		byte[] output = GC.AllocateUninitializedArray<byte>(checked((int)entry.Size));
		ReadEntryRange(entry, output);
		return output;
	}

	/// <summary>
	/// Writes the entry's <see cref="BnkEntry.Size"/> bytes into <paramref name="destination"/> at
	/// <paramref name="offset"/>, for a caller that joins entries and wants no array of their own.
	/// </summary>
	public void ReadEntryInto(BnkEntry entry, byte[] destination, int offset) =>
		ReadEntryRange(entry, destination.AsMemory(offset, checked((int)entry.Size)));

	/// <summary>
	/// The first <paramref name="count"/> bytes of the entry, or all of it when it is shorter. A
	/// compressed entry inflates only as far as that, so a header or magic costs almost nothing.
	/// </summary>
	public byte[] ReadEntryHead(BnkEntry entry, int count)
	{
		byte[] head = GC.AllocateUninitializedArray<byte>((int)Math.Min((uint)count, entry.Size));
		ReadEntryRange(entry, head);
		return head;
	}

	/// <summary>
	/// The entry's first <c>output.Length</c> bytes, written into <paramref name="output"/>, which
	/// may be any memory — the guest's own read buffer among them. Every byte of it is written: a
	/// compressed entry whose chunks end short of it leaves zeros, so it need not start cleared. A
	/// compressed entry inflates only the chunks the range covers.
	/// </summary>
	public void ReadEntryRange(BnkEntry entry, Memory<byte> output)
	{
		if ((uint)output.Length > entry.Size)
		{
			throw new ArgumentOutOfRangeException(
				nameof(output), $"{entry.RelativePath} is {entry.Size} bytes; {output.Length} were asked");
		}

		if (!_hasData)
		{
			throw new InvalidDataException(
				$"{entry.RelativePath}: {ArchivePath} keeps its data in {ArchiveName}.bnk.dat, which is not mounted");
		}

		long dataOffset = GetEntryDataOffset(entry);

		if (!entry.IsCompressed)
		{
			Span<byte> raw = output.Span;
			if (_range is not null)
			{
				_range.CopyTo(dataOffset, raw);
				return;
			}

			lock (_streamLock)
			{
				_stream.Position = dataOffset;
				ReadExact(_stream, raw);
			}

			return;
		}

		int storedLength = checked((int)entry.StoredSize);

		if (_range is not null)
		{
			// Each chunk inflates straight out of the map: no copy of the stored bytes, no lock.
			InflateChunks(entry, output, storedLength, new StoredBytes(_range, dataOffset, null));
			return;
		}

		// THE STORED BYTES ARE SCRATCH. They are read once and inflated once, so they come from
		// the pool rather than the large-object heap, where every multi-megabyte entry read was
		// leaving a dead array for the next gen2 to find.
		byte[] stored = ArrayPool<byte>.Shared.Rent(storedLength);
		try
		{
			lock (_streamLock)
			{
				_stream.Position = dataOffset;
				ReadExact(_stream, stored.AsSpan(0, storedLength));
			}

			InflateChunks(entry, output, storedLength, new StoredBytes(null, 0, stored));
		}
		finally
		{
			ArrayPool<byte>.Shared.Return(stored);
		}
	}

	/// <summary>Where a compressed entry's stored region is: in the map or in a scratch array.</summary>
	private readonly record struct StoredBytes(BnkMappedRange? Range, long DataOffset, byte[]? Array)
	{
		public Stream Open(int offset, int count) => Range is not null
			? Range.OpenStream(DataOffset + offset, count)
			: new MemoryStream(Array!, offset, count, false);
	}

	/// <summary>
	/// Inflates the first <c>output.Length</c> bytes of a compressed entry into
	/// <paramref name="output"/>. Chunk i's compressed bytes sit at <c>i * 0x8000</c> of the stored
	/// region. Output past the last chunk's end is zero-filled.
	/// </summary>
	private static void InflateChunks(BnkEntry entry, Memory<byte> output, int storedLength, StoredBytes stored)
	{
		int chunkCount = entry.ChunkSizes.Count;
		int length = output.Length;

		// Nested parallel dispatch inside an existing thread-pool worker can saturate
		// the thread pool and cause work starvation; only parallelize on dedicated threads.
		if (chunkCount >= ParallelInflateChunks && !Thread.CurrentThread.IsThreadPoolThread)
		{
			InflateChunksParallel(entry, output, storedLength, stored);
			return;
		}

		int start = 0;
		for (int i = 0; i < chunkCount && start < length; ++i)
		{
			int end = (int)Math.Min((long)start + entry.ChunkSizes[i], length);
			InflateChunk(entry, i, output[start..end], storedLength, stored);
			start = end;
		}

		output.Span[start..].Clear();
	}

	private static void InflateChunksParallel(
		BnkEntry entry, Memory<byte> output, int storedLength, StoredBytes stored)
	{
		int chunkCount = entry.ChunkSizes.Count;
		var starts = new int[chunkCount + 1];
		for (int i = 0; i < chunkCount; ++i)
		{
			starts[i + 1] = (int)Math.Min((long)starts[i] + entry.ChunkSizes[i], output.Length);
		}

		try
		{
			System.Threading.Tasks.Parallel.For(0, chunkCount, i => InflateChunk(
				entry, i, output[starts[i]..starts[i + 1]], storedLength, stored));
		}
		catch (AggregateException aggregate) when (aggregate.InnerException is not null)
		{
			throw aggregate.InnerException;
		}

		output.Span[starts[chunkCount]..].Clear();
	}

	private static void InflateChunk(
		BnkEntry entry, int i, Memory<byte> output, int storedLength, StoredBytes stored)
	{
		if (output.IsEmpty)
		{
			return;
		}

		int compressedOffset = i * CompressedChunkSize;
		if (compressedOffset >= storedLength)
		{
			throw new InvalidDataException(
				$"invalid chunk offset in {entry.RelativePath}");
		}

		int compressedSize = Math.Min(CompressedChunkSize, storedLength - compressedOffset);
		if (!InflateInto(stored, compressedOffset, compressedSize, output))
		{
			throw new InvalidDataException(
				$"failed to inflate chunk {i} of {entry.RelativePath}");
		}
	}

	private const int ParallelInflateChunks = 64;

	/// <summary>
	/// One chunk inflated into <paramref name="output"/>; a chunk that inflates short of it leaves
	/// the rest zero.
	/// </summary>
	private static bool InflateInto(
		StoredBytes stored, int compressedOffset, int compressedSize, Memory<byte> output)
	{
		for (int wrapper = 0; wrapper < 3; ++wrapper)
		{
			try
			{
				using Stream input = stored.Open(compressedOffset, compressedSize);
				Stream decompressor = wrapper switch
				{
					0 => new ZLibStream(input, CompressionMode.Decompress, true),
					1 => new DeflateStream(input, CompressionMode.Decompress, true),
					_ => new GZipStream(input, CompressionMode.Decompress, true),
				};

				using (decompressor)
				{
					Span<byte> target = output.Span;
					int read = 0;
					while (read < target.Length)
					{
						int got = decompressor.Read(target[read..]);
						if (got <= 0)
						{
							break;
						}

						read += got;
					}

					if (read == 0 && !target.IsEmpty)
					{
						continue;
					}

					target[read..].Clear();
					return true;
				}
			}
			catch (InvalidDataException)
			{
			}
		}

		return false;
	}

	private static void ReadExact(Stream stream, Span<byte> buffer)
	{
		int read = 0;
		while (read < buffer.Length)
		{
			int got = stream.Read(buffer[read..]);
			if (got <= 0)
			{
				throw new EndOfStreamException("unexpected end of BNK stream");
			}

			read += got;
		}
	}

	public void Dispose()
	{
		_stream.Dispose();
		if (_ownsRange)
		{
			_range?.Dispose();
		}
	}
}
