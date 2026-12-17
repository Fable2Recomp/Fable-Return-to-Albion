using System;
using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Text;
using Refii.Core;

namespace Refii.Lighting;

/// <summary>Quality tier shared across GPU-BVH static bakes and <c>.rfbake</c> distribution packs.</summary>
public enum BakeQualityTier
{
	Off = -1,
	Low = 0,
	Medium = 1,
	High = 2,
	Ultra = 3,
}

/// <summary>Kind of pre-baked lighting asset stored in a cache directory or <c>.rfbake</c> container.</summary>
public enum BakeAssetKind : byte
{
	Shadows = 1,
	AmbientOcclusion = 2,
	StaticLighting = 3,
	ModelSelfAo = 4,
}

/// <summary>Flags persisted in baked headers and <c>.rfbake</c> pack headers.</summary>
[Flags]
public enum BakeHeaderFlags : uint
{
	None = 0u,
	PrebakedPack = 1u << 0,
}

/// <summary>
/// Input descriptor for writing an entry into a native compressed <c>.rfbake</c> master pack.
/// </summary>
public readonly record struct BakePackInput(
	BakeAssetKind Kind,
	string RelativePath,
	byte[] Payload,
	uint Meta0 = 0u,
	uint Meta1 = 0u);

/// <summary>
/// Unified native resolver and reader/writer for pre-baked lighting assets (<c>.shadows</c>, <c>.ao</c>,
/// <c>.lgi</c>, and <c>.selfao</c>). Supports single-file ZLib-compressed <c>&lt;Title&gt;.rfbake</c>
/// archives placed under <c>&lt;app&gt;/prebaked/</c> as well as loose prebaked files, accepting valid
/// prebaked assets unconditionally regardless of the active graphics preset so lower-end devices can
/// drop in highest-quality master packs with zero local bake time.
/// </summary>
public static class Engine_BakePackResolver
{
	public const uint PackMagic = 0x4B424652u; // "RFBK" little-endian
	public const uint PackVersion = 1u;
	public const string PackExtension = ".rfbake";

	private const int PackHeaderBytes = 24;
	private const int PackEntryBytes = 40;
	private const byte CompressionNone = 0;
	private const byte CompressionZLib = 1;

	private sealed record PackEntry(
		BakeAssetKind Kind,
		string NormalizedPath,
		byte Compression,
		long PayloadOffset,
		int CompressedLength,
		int UncompressedLength,
		uint Meta0,
		uint Meta1);

	private sealed class LoadedPackToc
	{
		public required string FilePath { get; init; }
		public required DateTime LastWriteUtc { get; init; }
		public required long FileLength { get; init; }
		public required BakeQualityTier Quality { get; init; }
		public required BakeHeaderFlags Flags { get; init; }
		public required Dictionary<ulong, List<PackEntry>> ByHash { get; init; }
	}

	private static readonly ConcurrentDictionary<string, LoadedPackToc> TocCache = new(StringComparer.OrdinalIgnoreCase);

	private static bool? _preferPrebakedPacks;
	private static BakeQualityTier? _bakedLightingQuality;

	/// <summary>Optional test hook overriding the root <c>prebaked</c> directory.</summary>
	public static string? PrebakedDirectoryOverride { get; set; }

	/// <summary>Root directory where users drop <c>&lt;Title&gt;.rfbake</c> packs or loose prebaked folders.</summary>
	public static string PrebakedRootDirectory
	{
		get
		{
			if (!string.IsNullOrEmpty(PrebakedDirectoryOverride))
			{
				return PrebakedDirectoryOverride;
			}

			string? env = Environment.GetEnvironmentVariable("REFII_PREBAKED_DIR");
			if (!string.IsNullOrEmpty(env))
			{
				return env;
			}

			return Path.Combine(Engine_AppRoot.Path, "prebaked");
		}
	}

	/// <summary>Whether native prebaked packs override local presets without re-baking (<c>prefer_prebaked_packs</c>, default true).</summary>
	public static bool PreferPrebakedPacks
	{
		get
		{
			if (_preferPrebakedPacks is null)
			{
				try
				{
					_preferPrebakedPacks = Engine_RefiiConfig.Bool(
						Engine_RefiiConfig.Read(out _), "prefer_prebaked_packs", true);
				}
				catch (Exception)
				{
					_preferPrebakedPacks = true;
				}
			}

			return _preferPrebakedPacks.Value;
		}
		set => _preferPrebakedPacks = value;
	}

	/// <summary>Configured quality tier for GPU-BVH static GI (<c>baked_lighting_quality</c>, default Medium).</summary>
	public static BakeQualityTier BakedLightingQuality
	{
		get
		{
			if (_bakedLightingQuality is null)
			{
				try
				{
					string raw = Engine_RefiiConfig.String(
						Engine_RefiiConfig.Read(out _), "baked_lighting_quality", "medium");
				SetQualityTierClamped(ParseQualityTier(raw));
				return _bakedLightingQuality!.Value;
			}
			catch (Exception)
			{
				_bakedLightingQuality = BakeQualityTier.Medium;
			}
		}

		return _bakedLightingQuality.Value;
	}
	set => SetQualityTierClamped(value);
}

private static void SetQualityTierClamped(BakeQualityTier value) =>
	_bakedLightingQuality = (BakeQualityTier)Math.Clamp((int)value, (int)BakeQualityTier.Low, (int)BakeQualityTier.Ultra);

	public static void ReloadConfig()
	{
		_preferPrebakedPacks = null;
		_bakedLightingQuality = null;
	}

	public static void ClearCache() => TocCache.Clear();

	public static BakeQualityTier ParseQualityTier(string? raw)
	{
		string text = (raw ?? string.Empty).Trim().Trim('"').ToLowerInvariant();
		return text switch
		{
			// Baked static lighting is always active in Modern mode; legacy "off" configs clamp to Low.
			"off" or "none" or "false" or "0" or "low" or "ultra_low" => BakeQualityTier.Low,
			"high" => BakeQualityTier.High,
			"ultra" => BakeQualityTier.Ultra,
			_ => BakeQualityTier.Medium,
		};
	}

	/// <summary>Monotonic acceptance check for self-baked local caches: cached quality &gt;= requested.</summary>
	public static bool IsLocalCacheQualitySatisfied(int cachedValue, int requestedValue) =>
		cachedValue >= requestedValue;

	/// <summary>Normalizes asset relative paths into lowercase forward-slash pack keys.</summary>
	public static string NormalizeRelativePath(string relativePath) =>
		(relativePath ?? string.Empty).Replace('\\', '/').Trim().TrimStart('/').ToLowerInvariant();

	public static string KindFolder(BakeAssetKind kind) => kind switch
	{
		BakeAssetKind.Shadows => "shadows",
		BakeAssetKind.AmbientOcclusion => "ao",
		BakeAssetKind.StaticLighting => "lighting",
		BakeAssetKind.ModelSelfAo => "models_ao",
		_ => "other",
	};

	/// <summary>
	/// Attempts to load a pre-baked asset from native <c>&lt;app&gt;/prebaked/</c> (both loose folders and
	/// single-file <c>.rfbake</c> archives) for the active title. Returns true when a valid prebaked payload
	/// was found and <see cref="PreferPrebakedPacks"/> is enabled; accepted regardless of active preset tier.
	/// </summary>
	public static bool TryReadPrebakedBytes(
		BakeAssetKind kind,
		string relativePath,
		out byte[]? payload,
		out string sourceLocation,
		out BakeQualityTier packQuality,
		Engine_Title? title = null)
	{
		payload = null;
		sourceLocation = string.Empty;
		packQuality = BakeQualityTier.Medium;

		if (!PreferPrebakedPacks)
		{
			return false;
		}

		string norm = NormalizeRelativePath(relativePath);
		if (norm.Length == 0)
		{
			return false;
		}

		string root = PrebakedRootDirectory;
		if (!Directory.Exists(root))
		{
			return false;
		}

		Engine_Title active = title ?? Engine_Title.Active;
		string folderKind = KindFolder(kind);

		// 1. Loose files under <prebaked>/<Title.Key>/... or <prebaked>/<Title.Folder>/...
		foreach (string titleDir in EnumerateCandidateTitleNames(active))
		{
			string loosePath = Path.Combine(root, titleDir, folderKind, norm.Replace('/', Path.DirectorySeparatorChar));
			if (File.Exists(loosePath))
			{
				try
				{
					payload = File.ReadAllBytes(loosePath);
					sourceLocation = loosePath;
					packQuality = BakeQualityTier.Ultra;
					return true;
				}
				catch (Exception)
				{
				}
			}
		}

		// 2. Single compressed archive <prebaked>/<Title.Key>.rfbake or <Title.Folder>.rfbake
		foreach (string titleName in EnumerateCandidateTitleNames(active))
		{
			string archivePath = Path.Combine(root, titleName + PackExtension);
			if (TryReadFromArchive(archivePath, kind, norm, out payload, out packQuality))
			{
				sourceLocation = $"{archivePath}!{folderKind}/{norm}";
				return true;
			}
		}

		return false;
	}

	/// <summary>
	/// Attempts to check whether a prebaked asset exists (without reading/decompressing its payload).
	/// </summary>
	public static bool HasPrebakedEntry(
		BakeAssetKind kind,
		string relativePath,
		Engine_Title? title = null)
	{
		if (!PreferPrebakedPacks)
		{
			return false;
		}

		string norm = NormalizeRelativePath(relativePath);
		if (norm.Length == 0)
		{
			return false;
		}

		string root = PrebakedRootDirectory;
		if (!Directory.Exists(root))
		{
			return false;
		}

		Engine_Title active = title ?? Engine_Title.Active;
		string folderKind = KindFolder(kind);
		foreach (string titleDir in EnumerateCandidateTitleNames(active))
		{
			string loosePath = Path.Combine(root, titleDir, folderKind, norm.Replace('/', Path.DirectorySeparatorChar));
			if (File.Exists(loosePath))
			{
				return true;
			}
		}

		foreach (string titleName in EnumerateCandidateTitleNames(active))
		{
			string archivePath = Path.Combine(root, titleName + PackExtension);
			if (TryLookupArchiveEntry(archivePath, kind, norm, out _, out _))
			{
				return true;
			}
		}

		return false;
	}

	/// <summary>Writes a deterministic, ZLib-compressed <c>.rfbake</c> pack atomically.</summary>
	public static void WriteBakePack(
		string outputPath,
		IReadOnlyList<BakePackInput> inputs,
		BakeQualityTier quality,
		bool compress = true)
	{
		string? dir = Path.GetDirectoryName(outputPath);
		if (!string.IsNullOrEmpty(dir))
		{
			Directory.CreateDirectory(dir);
		}

		var entries = new List<(BakePackInput Input, string NormPath, ulong Hash, byte[] StoredBytes, byte Compression)>(inputs.Count);
		var seenKeys = new HashSet<string>(StringComparer.Ordinal);
		for (int i = 0; i < inputs.Count; i++)
		{
			BakePackInput input = inputs[i];
			string norm = NormalizeRelativePath(input.RelativePath);
			if (norm.Length == 0 || !seenKeys.Add($"{(byte)input.Kind}:{norm}"))
			{
				continue;
			}

			byte[] stored = input.Payload;
			byte comp = CompressionNone;
			if (compress && input.Payload.Length >= 64)
			{
				using var ms = new MemoryStream(input.Payload.Length / 2);
				using (var zlib = new ZLibStream(ms, CompressionLevel.Optimal, leaveOpen: true))
				{
					zlib.Write(input.Payload, 0, input.Payload.Length);
				}

				if (ms.Length > 0 && ms.Length < input.Payload.Length)
				{
					stored = ms.ToArray();
					comp = CompressionZLib;
				}
			}

			entries.Add((input, norm, ComputeEntryKeyHash(input.Kind, norm), stored, comp));
		}

		entries.Sort((a, b) =>
		{
			int cmp = a.Hash.CompareTo(b.Hash);
			if (cmp != 0) return cmp;
			cmp = ((byte)a.Input.Kind).CompareTo((byte)b.Input.Kind);
			return cmp != 0 ? cmp : string.CompareOrdinal(a.NormPath, b.NormPath);
		});

		byte[][] nameUtf8 = new byte[entries.Count][];
		int stringTableBytes = 0;
		for (int i = 0; i < entries.Count; i++)
		{
			nameUtf8[i] = Encoding.UTF8.GetBytes(entries[i].NormPath);
			stringTableBytes += nameUtf8[i].Length;
		}

		long dirOffset = PackHeaderBytes;
		long stringOffset = dirOffset + (long)entries.Count * PackEntryBytes;
		long payloadStart = stringOffset + stringTableBytes;

		string tempPath = $"{outputPath}.{Guid.NewGuid():N}.tmp";
		try
		{
			using (var fs = new FileStream(tempPath, FileMode.Create, FileAccess.Write, FileShare.None, 65536))
			{
				Span<byte> header = stackalloc byte[PackHeaderBytes];
				header.Clear();
				BinaryPrimitives.WriteUInt32LittleEndian(header.Slice(0, 4), PackMagic);
				BinaryPrimitives.WriteUInt32LittleEndian(header.Slice(4, 4), PackVersion);
				BinaryPrimitives.WriteInt32LittleEndian(header.Slice(8, 4), (int)quality);
				BinaryPrimitives.WriteUInt32LittleEndian(header.Slice(12, 4), (uint)BakeHeaderFlags.PrebakedPack);
				BinaryPrimitives.WriteInt32LittleEndian(header.Slice(16, 4), entries.Count);
				fs.Write(header);

				long curPayload = payloadStart;
				uint curName = 0u;
				byte[] dirBuf = new byte[entries.Count * PackEntryBytes];
				for (int i = 0; i < entries.Count; i++)
				{
					var e = entries[i];
					Span<byte> rec = dirBuf.AsSpan(i * PackEntryBytes, PackEntryBytes);
					BinaryPrimitives.WriteUInt64LittleEndian(rec.Slice(0, 8), e.Hash);
					rec[8] = (byte)e.Input.Kind;
					rec[9] = e.Compression;
					BinaryPrimitives.WriteUInt16LittleEndian(rec.Slice(10, 2), checked((ushort)nameUtf8[i].Length));
					BinaryPrimitives.WriteUInt32LittleEndian(rec.Slice(12, 4), curName);
					BinaryPrimitives.WriteInt64LittleEndian(rec.Slice(16, 8), curPayload);
					BinaryPrimitives.WriteInt32LittleEndian(rec.Slice(24, 4), e.StoredBytes.Length);
					BinaryPrimitives.WriteInt32LittleEndian(rec.Slice(28, 4), e.Input.Payload.Length);
					BinaryPrimitives.WriteUInt32LittleEndian(rec.Slice(32, 4), e.Input.Meta0);
					BinaryPrimitives.WriteUInt32LittleEndian(rec.Slice(36, 4), e.Input.Meta1);

					curName += (uint)nameUtf8[i].Length;
					curPayload += e.StoredBytes.Length;
				}

				fs.Write(dirBuf);
				for (int i = 0; i < nameUtf8.Length; i++)
				{
					fs.Write(nameUtf8[i]);
				}

				for (int i = 0; i < entries.Count; i++)
				{
					fs.Write(entries[i].StoredBytes);
				}
			}

			File.Move(tempPath, outputPath, overwrite: true);
			TocCache.TryRemove(outputPath, out _);
		}
		catch
		{
			try
			{
				if (File.Exists(tempPath)) File.Delete(tempPath);
			}
			catch
			{
			}

			throw;
		}
	}

	public static bool TryReadBakePackHeader(
		string archivePath,
		out BakeQualityTier quality,
		out BakeHeaderFlags flags,
		out int entryCount)
	{
		quality = BakeQualityTier.Medium;
		flags = BakeHeaderFlags.None;
		entryCount = 0;
		if (!TryGetLoadedToc(archivePath, out LoadedPackToc? toc) || toc is null)
		{
			return false;
		}

		quality = toc.Quality;
		flags = toc.Flags;
		entryCount = 0;
		foreach (List<PackEntry> list in toc.ByHash.Values)
		{
			entryCount += list.Count;
		}

		return true;
	}

	private static IEnumerable<string> EnumerateCandidateTitleNames(Engine_Title active)
	{
		yield return active.Key;
		if (!string.Equals(active.Folder, active.Key, StringComparison.OrdinalIgnoreCase))
		{
			yield return active.Folder;
		}
	}

	private static bool TryReadFromArchive(
		string archivePath,
		BakeAssetKind kind,
		string normPath,
		out byte[]? payload,
		out BakeQualityTier quality)
	{
		payload = null;
		quality = BakeQualityTier.Medium;
		if (!TryLookupArchiveEntry(archivePath, kind, normPath, out PackEntry? entry, out LoadedPackToc? toc) ||
		    entry is null || toc is null)
		{
			return false;
		}

		quality = toc.Quality;
		try
		{
			using var fs = new FileStream(archivePath, FileMode.Open, FileAccess.Read, FileShare.Read);
			if (entry.PayloadOffset < 0 || entry.PayloadOffset + entry.CompressedLength > fs.Length)
			{
				return false;
			}

			fs.Seek(entry.PayloadOffset, SeekOrigin.Begin);
			byte[] compressed = new byte[entry.CompressedLength];
			fs.ReadExactly(compressed);
			if (entry.Compression == CompressionNone)
			{
				payload = compressed;
				return true;
			}

			if (entry.Compression == CompressionZLib)
			{
				byte[] output = new byte[entry.UncompressedLength];
				using var ms = new MemoryStream(compressed, writable: false);
				using var zlib = new ZLibStream(ms, CompressionMode.Decompress);
				zlib.ReadExactly(output);
				payload = output;
				return true;
			}

			return false;
		}
		catch (Exception)
		{
			return false;
		}
	}

	private static bool TryLookupArchiveEntry(
		string archivePath,
		BakeAssetKind kind,
		string normPath,
		out PackEntry? entry,
		out LoadedPackToc? toc)
	{
		entry = null;
		toc = null;
		if (!TryGetLoadedToc(archivePath, out toc) || toc is null)
		{
			return false;
		}

		ulong hash = ComputeEntryKeyHash(kind, normPath);
		if (!toc.ByHash.TryGetValue(hash, out List<PackEntry>? bucket))
		{
			return false;
		}

		for (int i = 0; i < bucket.Count; i++)
		{
			PackEntry candidate = bucket[i];
			if (candidate.Kind == kind && string.Equals(candidate.NormalizedPath, normPath, StringComparison.Ordinal))
			{
				entry = candidate;
				return true;
			}
		}

		return false;
	}

	private static bool TryGetLoadedToc(string archivePath, out LoadedPackToc? toc)
	{
		toc = null;
		if (string.IsNullOrEmpty(archivePath) || !File.Exists(archivePath))
		{
			return false;
		}

		DateTime mtime;
		long length;
		try
		{
			var fi = new FileInfo(archivePath);
			mtime = fi.LastWriteTimeUtc;
			length = fi.Length;
		}
		catch (Exception)
		{
			return false;
		}

		if (TocCache.TryGetValue(archivePath, out LoadedPackToc? cached) &&
		    cached.LastWriteUtc == mtime &&
		    cached.FileLength == length)
		{
			toc = cached;
			return true;
		}

		try
		{
			using var fs = new FileStream(archivePath, FileMode.Open, FileAccess.Read, FileShare.Read);
			if (fs.Length < PackHeaderBytes)
			{
				return false;
			}

			Span<byte> header = stackalloc byte[PackHeaderBytes];
			fs.ReadExactly(header);
			uint magic = BinaryPrimitives.ReadUInt32LittleEndian(header.Slice(0, 4));
			uint version = BinaryPrimitives.ReadUInt32LittleEndian(header.Slice(4, 4));
			int quality = BinaryPrimitives.ReadInt32LittleEndian(header.Slice(8, 4));
			uint flags = BinaryPrimitives.ReadUInt32LittleEndian(header.Slice(12, 4));
			int count = BinaryPrimitives.ReadInt32LittleEndian(header.Slice(16, 4));
			if (magic != PackMagic || version != PackVersion || count < 0 || count > 500_000)
			{
				return false;
			}

			long dirBytesLen = (long)count * PackEntryBytes;
			if (PackHeaderBytes + dirBytesLen > fs.Length)
			{
				return false;
			}

			byte[] dirBytes = new byte[dirBytesLen];
			fs.ReadExactly(dirBytes);

			int maxNameEnd = 0;
			for (int i = 0; i < count; i++)
			{
				ReadOnlySpan<byte> rec = dirBytes.AsSpan(i * PackEntryBytes, PackEntryBytes);
				ushort nameLen = BinaryPrimitives.ReadUInt16LittleEndian(rec.Slice(10, 2));
				uint nameOff = BinaryPrimitives.ReadUInt32LittleEndian(rec.Slice(12, 4));
				int end = checked((int)(nameOff + nameLen));
				if (end > maxNameEnd)
				{
					maxNameEnd = end;
				}
			}

			if (PackHeaderBytes + dirBytesLen + maxNameEnd > fs.Length)
			{
				return false;
			}

			byte[] names = new byte[maxNameEnd];
			fs.ReadExactly(names);

			var byHash = new Dictionary<ulong, List<PackEntry>>(count);
			for (int i = 0; i < count; i++)
			{
				ReadOnlySpan<byte> rec = dirBytes.AsSpan(i * PackEntryBytes, PackEntryBytes);
				ulong hash = BinaryPrimitives.ReadUInt64LittleEndian(rec.Slice(0, 8));
				var kind = (BakeAssetKind)rec[8];
				byte comp = rec[9];
				ushort nameLen = BinaryPrimitives.ReadUInt16LittleEndian(rec.Slice(10, 2));
				uint nameOff = BinaryPrimitives.ReadUInt32LittleEndian(rec.Slice(12, 4));
				long offset = BinaryPrimitives.ReadInt64LittleEndian(rec.Slice(16, 8));
				int compLen = BinaryPrimitives.ReadInt32LittleEndian(rec.Slice(24, 4));
				int uncompLen = BinaryPrimitives.ReadInt32LittleEndian(rec.Slice(28, 4));
				uint meta0 = BinaryPrimitives.ReadUInt32LittleEndian(rec.Slice(32, 4));
				uint meta1 = BinaryPrimitives.ReadUInt32LittleEndian(rec.Slice(36, 4));
				if (offset < 0 || compLen < 0 || uncompLen < 0 || offset + compLen > fs.Length)
				{
					return false;
				}

				string name = Encoding.UTF8.GetString(names, (int)nameOff, nameLen);
				var entry = new PackEntry(kind, name, comp, offset, compLen, uncompLen, meta0, meta1);
				if (!byHash.TryGetValue(hash, out List<PackEntry>? list))
				{
					list = new List<PackEntry>(1);
					byHash[hash] = list;
				}

				list.Add(entry);
			}

			toc = new LoadedPackToc
			{
				FilePath = archivePath,
				LastWriteUtc = mtime,
				FileLength = length,
				Quality = (BakeQualityTier)Math.Clamp(quality, (int)BakeQualityTier.Low, (int)BakeQualityTier.Ultra),
				Flags = (BakeHeaderFlags)flags,
				ByHash = byHash,
			};
			TocCache[archivePath] = toc;
			return true;
		}
		catch (Exception)
		{
			return false;
		}
	}

	private static ulong ComputeEntryKeyHash(BakeAssetKind kind, string normalizedPath)
	{
		const ulong offset = 14695981039346656037UL;
		const ulong prime = 1099511628211UL;
		ulong h = offset;
		h ^= (byte)kind;
		h *= prime;
		for (int i = 0; i < normalizedPath.Length; i++)
		{
			h ^= normalizedPath[i];
			h *= prime;
		}

		return h;
	}
}
