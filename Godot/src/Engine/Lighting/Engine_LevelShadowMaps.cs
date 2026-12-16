using System;
using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using Godot;
using Refii.Level;
using Refii.Models;
using Refii.Textures;

namespace Refii.Lighting;

/// <summary>
/// Deserialized static octahedral shadow depth atlas for one level scenario.
/// </summary>
public sealed class StaticShadowMapContainer
{
	public required int AtlasSize { get; init; }

	/// <summary>Number of slices/layers in the octahedral shadow depth atlas array.</summary>
	public int SliceCount { get; init; } = 1;

	/// <summary>Max lights packed per map slice.</summary>
	public int LightsPerMap { get; init; } = 16;

	/// <summary>The <c>placed_light_reach_scale</c> CVar multiplier used during baking.</summary>
	public float PlacedReachScale { get; init; } = 1.0f;

	/// <summary>The <c>building_interior_reach_scale</c> CVar multiplier used during baking.</summary>
	public float BuildingInteriorReachScale { get; init; } = 1.0f;

	/// <summary>Maps 64-bit light key ((entity &lt;&lt; 32) | index) to (AtlasU, AtlasV, AtlasScale, SliceIndex).</summary>
	public required Dictionary<ulong, Vector4> LightRects { get; init; }

	/// <summary>IEEE 754 binary16 (half-float) depth texels, row-major (SliceCount * AtlasSize * AtlasSize).</summary>
	public required ushort[] Texels { get; set; }

	public Texture2DArray? RuntimeTextureArray { get; set; }
}

/// <summary>
/// Offline octahedral static shadow map baker, binary <c>.shadows</c> serializer, and runtime
/// global shader atlas binder (<c>fable_static_shadow_atlas</c>).
/// </summary>
public static partial class Engine_LevelShadowMaps
{
	public const uint Magic = 0x4D534652u; // "RFSM" little-endian
	public const uint Version = 2u;
	public const int DefaultAtlasResolution = 2048;
	public const int DefaultLightsPerMap = 36;

	private static int? _configuredAtlasResolution;
	private static int? _configuredLightsPerMap;

	/// <summary>
	/// Automatically selects the optimal number of static fixture lights packed per shadow map
	/// slice for a given <paramref name="atlasResolution"/> preset (2K -> 36 [6x6], 4K -> 64 [8x8], 8K -> 121 [11x11]).
	/// </summary>
	public static int GetLightsPerMapForResolution(int atlasResolution)
	{
		if (atlasResolution >= 8192)
		{
			return 121; // 11x11 grid: 744x744 per light at 8K (halves slice count & VRAM vs 8x8 while keeping >2.1x linear res over 2K)
		}

		if (atlasResolution >= 4096)
		{
			return 64; // 8x8 grid: 512x512 per light at 4K
		}

		if (atlasResolution >= 2048)
		{
			return 36; // 6x6 grid: 341x341 per light at 2K
		}

		return 16; // 4x4 grid for sub-2K test atlases
	}

	/// <summary>
	/// Returns the effective lights-per-map for <paramref name="atlasResolution"/>, honouring the
	/// optional <c>REFII_SHADOW_LIGHTS_PER_MAP</c> environment override when present.
	/// </summary>
	public static int GetConfiguredLightsPerMapForResolution(int atlasResolution)
	{
		try
		{
			string? env = System.Environment.GetEnvironmentVariable("REFII_SHADOW_LIGHTS_PER_MAP");
			if (!string.IsNullOrEmpty(env) &&
			    int.TryParse(env, System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out int envLpm) &&
			    envLpm >= 1)
			{
				return Math.Clamp(envLpm, 1, 256);
			}
		}
		catch (Exception)
		{
		}

		return GetLightsPerMapForResolution(atlasResolution);
	}

	/// <summary>
	/// Configured static shadow map resolution read from <c>static_shadow_resolution</c> CVar (defaults to 2048).
	/// </summary>
	public static int ConfiguredAtlasResolution
	{
		get
		{
			if (_configuredAtlasResolution is null)
			{
				try
				{
					string? env = System.Environment.GetEnvironmentVariable("REFII_SHADOW_RES");
					if (!string.IsNullOrEmpty(env) &&
					    int.TryParse(env, System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out int envRes) &&
					    envRes >= 64)
					{
						_configuredAtlasResolution = Math.Clamp(envRes, 64, 16384);
						return _configuredAtlasResolution.Value;
					}

					int res = Refii.Core.Engine_RefiiConfig.Int(
						Refii.Core.Engine_RefiiConfig.Read(out _),
						"static_shadow_resolution",
						DefaultAtlasResolution);
					_configuredAtlasResolution = Math.Clamp(res, 64, 16384);
				}
				catch (Exception)
				{
					_configuredAtlasResolution = DefaultAtlasResolution;
				}
			}

			return _configuredAtlasResolution.Value;
		}
	}

	/// <summary>
	/// Automatically selected max static shadow lights packed per map slice for <see cref="ConfiguredAtlasResolution"/>.
	/// </summary>
	public static int ConfiguredLightsPerMap
	{
		get
		{
			_configuredLightsPerMap ??= GetConfiguredLightsPerMapForResolution(ConfiguredAtlasResolution);
			return _configuredLightsPerMap.Value;
		}
	}

	public static void ReloadConfig()
	{
		_configuredAtlasResolution = null;
		_configuredLightsPerMap = null;
	}
	public const float MaxHalfDepth = 65504.0f;
	private const ushort MaxHalfDepthBits = 0x7BFF; // 65504.0 in IEEE 754 half-float

	private static Texture2DArray? _fallbackTextureArray;

	public static StaticShadowMapContainer? Current { get; private set; }

	/// <summary>
	/// Maps a unit direction vector to octahedral UV coordinates in [0, 1]^2.
	/// Matches <c>fable_octahedral_uv(vec3 dir)</c> in <c>fable_lighting.gdshaderinc</c>.
	/// </summary>
	[MethodImpl(MethodImplOptions.AggressiveInlining)]
	public static Vector2 OctahedralUvFromDirection(Vector3 dir)
	{
		float l1 = MathF.Abs(dir.X) + MathF.Abs(dir.Y) + MathF.Abs(dir.Z);
		if (l1 < 1e-8f)
		{
			return new Vector2(0.5f, 0.5f);
		}

		float nx = dir.X / l1;
		float ny = dir.Y / l1;
		float nz = dir.Z / l1;

		if (nz < 0.0f)
		{
			float ox = (1.0f - MathF.Abs(ny)) * (nx >= 0.0f ? 1.0f : -1.0f);
			float oy = (1.0f - MathF.Abs(nx)) * (ny >= 0.0f ? 1.0f : -1.0f);
			nx = ox;
			ny = oy;
		}

		return new Vector2(nx * 0.5f + 0.5f, ny * 0.5f + 0.5f);
	}

	/// <summary>
	/// Inverse mapping from octahedral UV in [0, 1]^2 to a unit 3D direction vector.
	/// </summary>
	[MethodImpl(MethodImplOptions.AggressiveInlining)]
	public static Vector3 DirectionFromOctahedralUv(Vector2 uv)
	{
		float ox = uv.X * 2.0f - 1.0f;
		float oy = uv.Y * 2.0f - 1.0f;
		float oz = 1.0f - MathF.Abs(ox) - MathF.Abs(oy);

		if (oz < 0.0f)
		{
			float oldX = ox;
			ox = (1.0f - MathF.Abs(oy)) * (oldX >= 0.0f ? 1.0f : -1.0f);
			oy = (1.0f - MathF.Abs(oldX)) * (oy >= 0.0f ? 1.0f : -1.0f);
		}

		return new Vector3(ox, oy, oz).Normalized();
	}

	/// <summary>
	/// Wraps octahedral UV coordinates outside [0, 1]^2 across octahedral fold edges.
	/// Used to populate the 1-texel border gutter around each light tile for seamless PCF.
	/// </summary>
	[MethodImpl(MethodImplOptions.AggressiveInlining)]
	public static Vector2 WrapOctahedralUv(Vector2 uv)
	{
		float u = uv.X;
		float v = uv.Y;

		if (u < 0.0f)
		{
			u = -u;
			v = 1.0f - v;
		}
		else if (u > 1.0f)
		{
			u = 2.0f - u;
			v = 1.0f - v;
		}

		if (v < 0.0f)
		{
			v = -v;
			u = 1.0f - u;
		}
		else if (v > 1.0f)
		{
			v = 2.0f - v;
			u = 1.0f - u;
		}

		return new Vector2(Mathf.Clamp(u, 0.0f, 1.0f), Mathf.Clamp(v, 0.0f, 1.0f));
	}

	/// <summary>
	/// Directory under which generated static shadow depth atlases are cached.
	/// Located under <c>&lt;app&gt;/cache/&lt;Title&gt;/shadows</c> (same derived cache container as textures).
	/// </summary>
	public static string CacheShadowsDirectory =>
		Path.Combine(Refii.Core.Engine_Title.Active.CacheDirectory, "shadows");

	/// <summary>
	/// Computes the relative path segment for a level and scenario (e.g. <c>albion/bwsmarket/defaultscenario.shadows</c>).
	/// </summary>
	public static string GetShadowMapRelativePath(LevelEntry level, string gdbPath = "")
	{
		string world = SanitizeSegment(level.World.Length != 0 ? level.World : "albion");
		// Old Fable III shadows and ground AO used inverted prop rotations.
		if (world == "fable3")
		{
			world += "/placement-v2";
		}

		string levelPath = level.LevelPath.Replace('\\', '/').Trim('/');
		if (levelPath.Length == 0)
		{
			levelPath = SanitizeSegment(level.Name);
		}

		string scenario = SanitizeSegment(level.Scenario.Length != 0 ? level.Scenario : "default");
		if (gdbPath.Length != 0)
		{
			string stem = SanitizeSegment(Path.GetFileNameWithoutExtension(gdbPath));
			string leaf = SanitizeSegment(Path.GetFileName(levelPath));
			if (stem.Length != 0 &&
			    !stem.Equals(leaf, StringComparison.OrdinalIgnoreCase) &&
			    !stem.Equals(scenario, StringComparison.OrdinalIgnoreCase))
			{
				scenario = $"{scenario}_{stem}";
			}
		}

		return $"{world}/{levelPath}/{scenario}.shadows";
	}

	/// <summary>
	/// Computes the disk path for a cached static shadow map under <see cref="CacheShadowsDirectory"/>.
	/// </summary>
	public static string GetShadowMapDiskPath(LevelEntry level, string gdbPath = "")
	{
		string rel = GetShadowMapRelativePath(level, gdbPath).Replace('/', Path.DirectorySeparatorChar);
		return Path.Combine(CacheShadowsDirectory, rel);
	}

	/// <summary>
	/// Computes the legacy canonical <c>res://assets/ShadowMaps/...</c> path for a level and scenario.
	/// </summary>
	public static string GetShadowMapResourcePath(LevelEntry level, string gdbPath = "")
	{
		return $"res://assets/ShadowMaps/{GetShadowMapRelativePath(level, gdbPath)}";
	}

	private static string SanitizeSegment(string value)
	{
		if (string.IsNullOrWhiteSpace(value))
		{
			return "default";
		}

		char[] chars = value.Trim().ToLowerInvariant().ToCharArray();
		for (int i = 0; i < chars.Length; i++)
		{
			char c = chars[i];
			if (!char.IsLetterOrDigit(c) && c != '_' && c != '-' && c != '/')
			{
				chars[i] = '_';
			}
		}

		return new string(chars);
	}

	/// <summary>
	/// Serializes a <see cref="StaticShadowMapContainer"/> into the compact <c>.shadows</c> binary format (Version 2).
	/// </summary>
	public static byte[] Serialize(StaticShadowMapContainer container)
	{
		int lightCount = container.LightRects.Count;
		int sliceCount = Math.Max(1, container.SliceCount);
		int texelBytes = sliceCount * container.AtlasSize * container.AtlasSize * sizeof(ushort);
		int totalBytes = 32 + lightCount * 24 + texelBytes;
		byte[] buffer = new byte[totalBytes];
		using var ms = new MemoryStream(buffer, writable: true);
		WriteToStream(ms, container);
		return buffer;
	}

	/// <summary>
	/// Streams a <see cref="StaticShadowMapContainer"/> in compact <c>.shadows</c> Version 2 format directly
	/// to <paramref name="stream"/> without allocating a duplicate multi-megabyte Large Object Heap byte array.
	/// </summary>
	public static void WriteToStream(Stream stream, StaticShadowMapContainer container)
	{
		int lightCount = container.LightRects.Count;
		int sliceCount = Math.Max(1, container.SliceCount);
		int texelCount = sliceCount * container.AtlasSize * container.AtlasSize;
		int headerAndTableBytes = 32 + lightCount * 24;
		byte[] headerBuffer = new byte[headerAndTableBytes];
		Span<byte> span = headerBuffer.AsSpan();

		BinaryPrimitives.WriteUInt32LittleEndian(span.Slice(0, 4), Magic);
		BinaryPrimitives.WriteUInt32LittleEndian(span.Slice(4, 4), Version);
		BinaryPrimitives.WriteUInt32LittleEndian(span.Slice(8, 4), (uint)container.AtlasSize);
		BinaryPrimitives.WriteUInt32LittleEndian(span.Slice(12, 4), (uint)sliceCount);
		BinaryPrimitives.WriteUInt32LittleEndian(span.Slice(16, 4), (uint)lightCount);
		BinaryPrimitives.WriteUInt32LittleEndian(span.Slice(20, 4), (uint)container.LightsPerMap);
		BinaryPrimitives.WriteSingleLittleEndian(span.Slice(24, 4), container.PlacedReachScale);
		BinaryPrimitives.WriteSingleLittleEndian(span.Slice(28, 4), container.BuildingInteriorReachScale);

		var sortedKeys = new List<ulong>(container.LightRects.Keys);
		sortedKeys.Sort();

		int offset = 32;
		foreach (ulong key in sortedKeys)
		{
			Vector4 rect = container.LightRects[key];
			BinaryPrimitives.WriteUInt64LittleEndian(span.Slice(offset, 8), key);
			BinaryPrimitives.WriteSingleLittleEndian(span.Slice(offset + 8, 4), rect.X);
			BinaryPrimitives.WriteSingleLittleEndian(span.Slice(offset + 12, 4), rect.Y);
			BinaryPrimitives.WriteSingleLittleEndian(span.Slice(offset + 16, 4), rect.Z);
			BinaryPrimitives.WriteSingleLittleEndian(span.Slice(offset + 20, 4), rect.W);
			offset += 24;
		}

		stream.Write(span);
		ReadOnlySpan<ushort> texelSpan = container.Texels.AsSpan(0, Math.Min(container.Texels.Length, texelCount));
		ReadOnlySpan<byte> rawTexels = MemoryMarshal.AsBytes(texelSpan);
		const int chunkSize = 256 * 1024;
		int pos = 0;
		while (pos < rawTexels.Length)
		{
			int len = Math.Min(chunkSize, rawTexels.Length - pos);
			stream.Write(rawTexels.Slice(pos, len));
			pos += len;
		}
	}

	/// <summary>
	/// Streams <paramref name="container"/> to a temporary sibling file and atomically renames it onto
	/// <paramref name="diskPath"/> so readers never observe truncated <c>.shadows</c> files and no LOH copy is allocated.
	/// </summary>
	public static void WriteToFileAtomic(string diskPath, StaticShadowMapContainer container)
	{
		string? dir = Path.GetDirectoryName(diskPath);
		if (!string.IsNullOrEmpty(dir))
		{
			Directory.CreateDirectory(dir);
		}

		string tempPath = $"{diskPath}.{Guid.NewGuid():N}.tmp";
		try
		{
			using (var fs = new FileStream(tempPath, FileMode.Create, System.IO.FileAccess.Write, System.IO.FileShare.None, bufferSize: 65536))
			{
				WriteToStream(fs, container);
			}

			File.Move(tempPath, diskPath, overwrite: true);
		}
		catch
		{
			try
			{
				if (File.Exists(tempPath))
				{
					File.Delete(tempPath);
				}
			}
			catch
			{
			}

			throw;
		}
	}

	/// <summary>
	/// Deserializes a <see cref="StaticShadowMapContainer"/> from raw <c>.shadows</c> bytes.
	/// Supports both Version 2 (32-byte header with multi-slice) and Version 1 (16-byte header legacy).
	/// </summary>
	public static bool TryDeserialize(
		ReadOnlySpan<byte> bytes,
		out StaticShadowMapContainer container,
		out string error)
	{
		container = null!;
		error = string.Empty;

		if (bytes.Length < 16)
		{
			error = "file truncated (< 16-byte header)";
			return false;
		}

		uint magic = BinaryPrimitives.ReadUInt32LittleEndian(bytes.Slice(0, 4));
		if (magic != Magic)
		{
			error = $"invalid magic 0x{magic:X8}";
			return false;
		}

		uint version = BinaryPrimitives.ReadUInt32LittleEndian(bytes.Slice(4, 4));
		if (version != 1u && version != 2u)
		{
			error = $"unsupported version {version}";
			return false;
		}

		if (version == 2u)
		{
			if (bytes.Length < 32)
			{
				error = "file truncated (< 32-byte header v2)";
				return false;
			}

			int atlasSize = (int)BinaryPrimitives.ReadUInt32LittleEndian(bytes.Slice(8, 4));
			int sliceCount = (int)BinaryPrimitives.ReadUInt32LittleEndian(bytes.Slice(12, 4));
			int lightCount = (int)BinaryPrimitives.ReadUInt32LittleEndian(bytes.Slice(16, 4));
			int lightsPerMap = (int)BinaryPrimitives.ReadUInt32LittleEndian(bytes.Slice(20, 4));
			float placedReach = BinaryPrimitives.ReadSingleLittleEndian(bytes.Slice(24, 4));
			float interiorReach = BinaryPrimitives.ReadSingleLittleEndian(bytes.Slice(28, 4));

			if (atlasSize <= 0 || atlasSize > 16384 || sliceCount <= 0 || sliceCount > 256 || lightCount < 0 || lightCount > 65536)
			{
				error = $"invalid header dimensions (atlas={atlasSize}, slices={sliceCount}, lights={lightCount})";
				return false;
			}

			long expectedBytes = 32L + lightCount * 24L + (long)sliceCount * atlasSize * atlasSize * sizeof(ushort);
			if (bytes.Length < expectedBytes)
			{
				error = $"truncated payload (got {bytes.Length} bytes, expected {expectedBytes})";
				return false;
			}

			var rects = new Dictionary<ulong, Vector4>(lightCount);
			int offset = 32;
			for (int i = 0; i < lightCount; i++)
			{
				ulong key = BinaryPrimitives.ReadUInt64LittleEndian(bytes.Slice(offset, 8));
				float u = BinaryPrimitives.ReadSingleLittleEndian(bytes.Slice(offset + 8, 4));
				float v = BinaryPrimitives.ReadSingleLittleEndian(bytes.Slice(offset + 12, 4));
				float scale = BinaryPrimitives.ReadSingleLittleEndian(bytes.Slice(offset + 16, 4));
				float layer = BinaryPrimitives.ReadSingleLittleEndian(bytes.Slice(offset + 20, 4));
				rects[key] = new Vector4(u, v, scale, layer);
				offset += 24;
			}

			int totalTexels = sliceCount * atlasSize * atlasSize;
			var texels = new ushort[totalTexels];
			bytes.Slice(offset, totalTexels * sizeof(ushort)).CopyTo(MemoryMarshal.AsBytes(texels.AsSpan()));

			container = new StaticShadowMapContainer
			{
				AtlasSize = atlasSize,
				SliceCount = sliceCount,
				LightsPerMap = lightsPerMap,
				PlacedReachScale = placedReach,
				BuildingInteriorReachScale = interiorReach,
				LightRects = rects,
				Texels = texels,
			};
			return true;
		}
		else
		{
			// Version 1 legacy format
			int atlasSize = (int)BinaryPrimitives.ReadUInt32LittleEndian(bytes.Slice(8, 4));
			int lightCount = (int)BinaryPrimitives.ReadUInt32LittleEndian(bytes.Slice(12, 4));
			if (atlasSize <= 0 || atlasSize > 16384 || lightCount < 0 || lightCount > 65536)
			{
				error = $"invalid header dimensions (atlas={atlasSize}, lights={lightCount})";
				return false;
			}

			long expectedBytes = 16L + lightCount * 20L + (long)atlasSize * atlasSize * sizeof(ushort);
			if (bytes.Length < expectedBytes)
			{
				error = $"truncated payload (got {bytes.Length} bytes, expected {expectedBytes})";
				return false;
			}

			var rects = new Dictionary<ulong, Vector4>(lightCount);
			int offset = 16;
			for (int i = 0; i < lightCount; i++)
			{
				ulong key = BinaryPrimitives.ReadUInt64LittleEndian(bytes.Slice(offset, 8));
				float u = BinaryPrimitives.ReadSingleLittleEndian(bytes.Slice(offset + 8, 4));
				float v = BinaryPrimitives.ReadSingleLittleEndian(bytes.Slice(offset + 12, 4));
				float scale = BinaryPrimitives.ReadSingleLittleEndian(bytes.Slice(offset + 16, 4));
				rects[key] = new Vector4(u, v, scale, 0.0f);
				offset += 20;
			}

			int texelCount = atlasSize * atlasSize;
			var texels = new ushort[texelCount];
			bytes.Slice(offset, texelCount * sizeof(ushort)).CopyTo(MemoryMarshal.AsBytes(texels.AsSpan()));

			container = new StaticShadowMapContainer
			{
				AtlasSize = atlasSize,
				SliceCount = 1,
				LightsPerMap = Math.Max(1, lightCount),
				PlacedReachScale = 1.0f,
				BuildingInteriorReachScale = 1.0f,
				LightRects = rects,
				Texels = texels,
			};
			return true;
		}
	}

	/// <summary>
	/// Reads the binary header from a <c>.shadows</c> file on disk without allocating or loading texels.
	/// </summary>
	public static bool TryReadHeader(
		string filePath,
		out uint magic,
		out uint version,
		out int atlasSize,
		out int sliceCount,
		out int lightCount,
		out int lightsPerMap,
		out float placedReach,
		out float interiorReach)
	{
		magic = 0;
		version = 0;
		atlasSize = 0;
		sliceCount = 0;
		lightCount = 0;
		lightsPerMap = 0;
		placedReach = 0f;
		interiorReach = 0f;

		if (string.IsNullOrEmpty(filePath) || !File.Exists(filePath))
		{
			return false;
		}

		try
		{
			using var fs = new FileStream(filePath, FileMode.Open, System.IO.FileAccess.Read, System.IO.FileShare.Read);
			if (fs.Length < 16)
			{
				return false;
			}

			Span<byte> header = stackalloc byte[32];
			int bytesRead = fs.Read(header);
			if (bytesRead < 16)
			{
				return false;
			}

			magic = BinaryPrimitives.ReadUInt32LittleEndian(header.Slice(0, 4));
			version = BinaryPrimitives.ReadUInt32LittleEndian(header.Slice(4, 4));
			atlasSize = (int)BinaryPrimitives.ReadUInt32LittleEndian(header.Slice(8, 4));

			if (version == 1u)
			{
				sliceCount = 1;
				lightCount = (int)BinaryPrimitives.ReadUInt32LittleEndian(header.Slice(12, 4));
				lightsPerMap = Math.Max(1, lightCount);
				placedReach = 1.0f;
				interiorReach = 1.0f;
				return true;
			}

			if (bytesRead < 32)
			{
				return false;
			}

			sliceCount = (int)BinaryPrimitives.ReadUInt32LittleEndian(header.Slice(12, 4));
			lightCount = (int)BinaryPrimitives.ReadUInt32LittleEndian(header.Slice(16, 4));
			lightsPerMap = (int)BinaryPrimitives.ReadUInt32LittleEndian(header.Slice(20, 4));
			placedReach = BinaryPrimitives.ReadSingleLittleEndian(header.Slice(24, 4));
			interiorReach = BinaryPrimitives.ReadSingleLittleEndian(header.Slice(28, 4));
			return true;
		}
		catch (Exception)
		{
			return false;
		}
	}

	/// <summary>
	/// Backward-compatible 4-field header reader.
	/// </summary>
	public static bool TryReadHeader(
		string filePath,
		out uint magic,
		out uint version,
		out int atlasSize,
		out int lightCount)
	{
		bool ok = TryReadHeader(
			filePath,
			out magic,
			out version,
			out atlasSize,
			out _,
			out lightCount,
			out _,
			out _,
			out _);
		return ok;
	}

	/// <summary>
	/// Checks whether a <c>.shadows</c> file exists and was baked with the exact specified settings.
	/// Inspects the header and verifies exact file length to guarantee payload integrity.
	/// </summary>
	public static bool IsFileValid(
		string filePath,
		int expectedResolution,
		int expectedLightsPerMap,
		float expectedPlacedReach,
		float expectedInteriorReach,
		uint expectedVersion = Version)
	{
		if (string.IsNullOrEmpty(filePath) || !File.Exists(filePath))
		{
			return false;
		}

		try
		{
			var fi = new FileInfo(filePath);
			if (fi.Length < 32)
			{
				return false;
			}

			if (!TryReadHeader(
				filePath,
				out uint magic,
				out uint version,
				out int atlasSize,
				out int sliceCount,
				out int lightCount,
				out int lightsPerMap,
				out float placedReach,
				out float interiorReach))
			{
				return false;
			}

			bool lpmOk = atlasSize == expectedResolution
				? lightsPerMap == expectedLightsPerMap
				: lightsPerMap == GetConfiguredLightsPerMapForResolution(atlasSize);
			if (magic != Magic || version != expectedVersion ||
			    atlasSize < expectedResolution ||
			    !lpmOk ||
			    sliceCount <= 0 ||
			    MathF.Abs(placedReach - expectedPlacedReach) >= 1e-3f ||
			    MathF.Abs(interiorReach - expectedInteriorReach) >= 1e-3f)
			{
				return false;
			}

			long expectedBytes = 32L + lightCount * 24L + (long)sliceCount * atlasSize * atlasSize * sizeof(ushort);
			return fi.Length == expectedBytes;
		}
		catch (Exception)
		{
			return false;
		}
	}

	/// <summary>
	/// Checks whether a <c>.shadows</c> file exists and matches current CVar settings.
	/// </summary>
	public static bool IsFileValid(string filePath, int expectedResolution, uint expectedVersion = Version)
		=> IsFileValid(
			filePath,
			expectedResolution,
			GetConfiguredLightsPerMapForResolution(expectedResolution),
			Engine_LevelLights.PlacedRange,
			Engine_LevelLights.BuildingInteriorReachScale,
			expectedVersion);

	private static readonly object ActiveScenarioGate = new();
	private static string _activeScenarioKey = string.Empty;
	private static string _loadedScenarioKey = string.Empty;
	private static int _loadedResolution;
	private static int _loadedLightsPerMap;
	private static float _loadedPlacedRange;
	private static float _loadedInteriorReachScale;
	private static bool _loadedFromPrebaked;
	private static bool _loadedUpToDate;

	/// <summary>
	/// Loads and binds the scenario's <c>.shadows</c> file if present on disk, or binds a neutral
	/// unoccluded fallback atlas when absent. Safe to call from any thread (defers GPU upload if
	/// called off the main thread).
	/// Returns <c>true</c> when no background bake is needed (disabled or an up-to-date cache hit was bound).
	/// </summary>
	public static bool LoadOrClear(LevelEntry level, string gdbPath)
	{
		if (Refii.Core.Engine_AppRoot.IsTestHost)
		{
			return true;
		}

		if (Refii.Core.Engine_RendererMode.ClassicActive || Engine_BakePolicy.LevelsIgnoreBakes)
		{
			if (Current is not null)
			{
				Clear();
			}
			else
			{
				lock (ActiveScenarioGate)
				{
					_activeScenarioKey = string.Empty;
					_loadedScenarioKey = string.Empty;
				}
			}
			return true;
		}

		// 1. Check native prebaked pack (<app>/prebaked/<Title>.rfbake or <Title>/shadows/...) first:
		// valid prebaked assets are accepted unconditionally regardless of preset resolution.
		string relPath = GetShadowMapRelativePath(level, gdbPath);
		string diskPath = GetShadowMapDiskPath(level, gdbPath);
		int reqRes = ConfiguredAtlasResolution;
		int reqLights = ConfiguredLightsPerMap;
		float reqPlacedRange = Engine_LevelLights.PlacedRange;
		float reqInteriorReach = Engine_LevelLights.BuildingInteriorReachScale;
		lock (ActiveScenarioGate)
		{
			_activeScenarioKey = diskPath;
			if (Current is not null &&
			    string.Equals(_loadedScenarioKey, diskPath, StringComparison.OrdinalIgnoreCase) &&
			    (_loadedFromPrebaked ||
			     (_loadedResolution == reqRes &&
			      _loadedLightsPerMap == reqLights &&
			      MathF.Abs(_loadedPlacedRange - reqPlacedRange) < 1e-4f &&
			      MathF.Abs(_loadedInteriorReachScale - reqInteriorReach) < 1e-4f)))
			{
				return _loadedFromPrebaked || _loadedUpToDate;
			}
		}

		byte[]? raw = null;
		string resolvedLocation = diskPath;
		bool upToDate = false;

		if (Engine_BakePackResolver.TryReadPrebakedBytes(BakeAssetKind.Shadows, relPath, out byte[]? packRaw, out string packLoc, out _) &&
		    packRaw is not null)
		{
			raw = packRaw;
			resolvedLocation = packLoc;
			upToDate = true;
		}
		else if (gdbPath.Length != 0)
		{
			string fallbackRel = GetShadowMapRelativePath(level, string.Empty);
			if (!fallbackRel.Equals(relPath, StringComparison.OrdinalIgnoreCase) &&
			    Engine_BakePackResolver.TryReadPrebakedBytes(BakeAssetKind.Shadows, fallbackRel, out packRaw, out packLoc, out _) &&
			    packRaw is not null)
			{
				raw = packRaw;
				resolvedLocation = packLoc;
				upToDate = true;
			}
		}

		// 2. Otherwise check local user cache directory (<app>/cache/shadows/...)
		if (raw is null)
		{
			upToDate = IsFileValid(
				diskPath,
				ConfiguredAtlasResolution,
				ConfiguredLightsPerMap,
				Engine_LevelLights.PlacedRange,
				Engine_LevelLights.BuildingInteriorReachScale);
			raw = File.Exists(diskPath) ? File.ReadAllBytes(diskPath) : null;

			if (raw is null && gdbPath.Length != 0)
			{
				string fallbackDiskPath = GetShadowMapDiskPath(level, string.Empty);
				if (!fallbackDiskPath.Equals(diskPath, StringComparison.OrdinalIgnoreCase) && File.Exists(fallbackDiskPath))
				{
					raw = File.ReadAllBytes(fallbackDiskPath);
					resolvedLocation = fallbackDiskPath;
				}
			}
		}

		// 2. Fallback to shipped/project res://assets/ShadowMaps/...
		if (raw is null)
		{
			string resPath = GetShadowMapResourcePath(level, gdbPath);
			raw = TryReadShadowMapBytes(resPath);
			resolvedLocation = resPath;

			if (raw is null && gdbPath.Length != 0)
			{
				string fallbackResPath = GetShadowMapResourcePath(level, string.Empty);
				if (!fallbackResPath.Equals(resPath, StringComparison.OrdinalIgnoreCase))
				{
					raw = TryReadShadowMapBytes(fallbackResPath);
					if (raw is not null)
					{
						resolvedLocation = fallbackResPath;
					}
				}
			}
		}

		if (raw is null)
		{
			Clear(preserveActiveScenario: true);
			GD.Print($"[shadow-map] {level}: no baked static shadow map at {resolvedLocation} (queuing background GPU bake)");
			return false;
		}

		if (!TryDeserialize(raw, out StaticShadowMapContainer container, out string error))
		{
			Clear(preserveActiveScenario: true);
			GD.Print($"[shadow-map] {level}: failed to read {resolvedLocation} ({error})");
			return false;
		}

		StaticShadowMapContainer? previous = Current;
		Current = container;
		if (previous is not null && !ReferenceEquals(previous, container))
		{
			previous.Texels = Array.Empty<ushort>();
			previous.RuntimeTextureArray = null;
		}

		lock (ActiveScenarioGate)
		{
			_loadedScenarioKey = diskPath;
			_loadedResolution = reqRes;
			_loadedLightsPerMap = reqLights;
			_loadedPlacedRange = reqPlacedRange;
			_loadedInteriorReachScale = reqInteriorReach;
			_loadedFromPrebaked = Engine_BakePackResolver.TryReadPrebakedBytes(BakeAssetKind.Shadows, relPath, out _, out _, out _);
			_loadedUpToDate = upToDate;
		}
		BindAtlasTexture(container);
		Engine_LightTable.RebindShadowMap(container);
		GD.Print(
			$"[shadow-map] {level}: loaded {container.AtlasSize}x{container.AtlasSize} static shadow atlas " +
			$"({container.LightRects.Count} lights) from {resolvedLocation}");
		return upToDate;
	}

	/// <summary>
	/// Hot-binds a freshly baked <paramref name="container"/> into the live scene if <paramref name="level"/>
	/// and <paramref name="gdbPath"/> are still the active loaded scenario.
	/// </summary>
	public static void HotBindIfActive(LevelEntry level, string gdbPath, StaticShadowMapContainer container)
	{
		string expectedKey = GetShadowMapDiskPath(level, gdbPath);
		bool stillActive;
		lock (ActiveScenarioGate)
		{
			stillActive = !Engine_BakePolicy.LevelsIgnoreBakes &&
				string.Equals(_activeScenarioKey, expectedKey, StringComparison.OrdinalIgnoreCase);
		}

		if (!stillActive || Refii.Core.Engine_AppRoot.IsTestHost)
		{
			container.Texels = Array.Empty<ushort>();
			return;
		}

		StaticShadowMapContainer? previous = Current;
		Current = container;
		if (previous is not null && !ReferenceEquals(previous, container))
		{
			previous.Texels = Array.Empty<ushort>();
			previous.RuntimeTextureArray = null;
		}

		lock (ActiveScenarioGate)
		{
			_loadedScenarioKey = expectedKey;
			_loadedResolution = container.AtlasSize;
			_loadedLightsPerMap = ConfiguredLightsPerMap;
			_loadedPlacedRange = Engine_LevelLights.PlacedRange;
			_loadedInteriorReachScale = Engine_LevelLights.BuildingInteriorReachScale;
			_loadedFromPrebaked = false;
			_loadedUpToDate = true;
		}

		int atlasSize = container.AtlasSize;
		int lightCount = container.LightRects.Count;
		BindAtlasTexture(container);
		Engine_LightTable.RebindShadowMap(container);
		GD.Print($"[shadow-map] {level}: hot-bound background GPU static shadow atlas ({atlasSize}x{atlasSize}, {lightCount} lights)");
	}

	/// <summary>
	/// Detaches the active static shadow map container for region parking without releasing its GPU texture array.
	/// </summary>
	public static (StaticShadowMapContainer? Container, string ScenarioKey) DetachCurrentForPark()
	{
		string scenarioKey;
		lock (ActiveScenarioGate)
		{
			scenarioKey = _activeScenarioKey;
			_activeScenarioKey = string.Empty;
		}

		StaticShadowMapContainer? detached = Current;
		Current = null;
		Engine_LightTable.RebindShadowMap(null);
		if (!Refii.Core.Engine_AppRoot.IsTestHost)
		{
			BindFallbackAtlasForPark(disposePrevious: false);
		}

		return (detached, scenarioKey);
	}

	/// <summary>Restores a previously parked <see cref="StaticShadowMapContainer"/> without re-uploading texels.</summary>
	public static void RestoreParked(StaticShadowMapContainer? container, string scenarioKey)
	{
		lock (ActiveScenarioGate)
		{
			_activeScenarioKey = scenarioKey ?? string.Empty;
		}

		Current = container;
		Engine_LightTable.RebindShadowMap(container);
		if (Refii.Core.Engine_AppRoot.IsTestHost)
		{
			return;
		}

		if (container?.RuntimeTextureArray is { } existing && GodotObject.IsInstanceValid(existing))
		{
			RenderingServer.GlobalShaderParameterSet(Engine_LightTable.ShadowAtlasGlobalName, existing);
			ReleasePreviousBoundAtlas(existing, existing.GetRid(), Math.Max(1, container.AtlasSize), disposePrevious: false);
		}
		else
		{
			BindFallbackAtlasForPark(disposePrevious: false);
		}
	}

	/// <summary>Frees a parked shadow container whose region was discarded rather than remounted.</summary>
	public static void ReleaseParkedContainer(StaticShadowMapContainer? container)
	{
		if (container is null)
		{
			return;
		}

		container.Texels = Array.Empty<ushort>();
		Texture2DArray? tex = container.RuntimeTextureArray;
		container.RuntimeTextureArray = null;
		if (tex is null || Refii.Core.Engine_AppRoot.IsTestHost ||
			ReferenceEquals(tex, _boundAtlasTextureArray) || ReferenceEquals(tex, _fallbackTextureArray))
		{
			return;
		}

		RenderingServer.CallOnRenderThread(Callable.From(() =>
		{
			Callable.From(() =>
			{
				if (GodotObject.IsInstanceValid(tex))
				{
					tex.Dispose();
				}
			}).CallDeferred();
		}));
	}

	private static void BindFallbackAtlasForPark(bool disposePrevious)
	{
		Refii.Core.Engine_ServerSyncs.RunGpuUpload(4096L, () =>
		{
			Texture2DArray fallback = EnsureFallbackAtlasTextureArray();
			RenderingServer.GlobalShaderParameterSet(Engine_LightTable.ShadowAtlasGlobalName, fallback);
			ReleasePreviousBoundAtlas(null, fallback.GetRid(), 4, disposePrevious);
		});
	}

	private static Texture2DArray EnsureFallbackAtlasTextureArray()
	{
		if (_fallbackTextureArray is { } existing && GodotObject.IsInstanceValid(existing))
		{
			return existing;
		}

		ushort[] fill = new ushort[16];
		Array.Fill(fill, MaxHalfDepthBits);
		byte[] bytes = new byte[32];
		MemoryMarshal.AsBytes(fill.AsSpan()).CopyTo(bytes);
		var img = Image.CreateFromData(4, 4, false, Image.Format.Rh, bytes);
		var array = new Texture2DArray();
		var images = new Godot.Collections.Array<Image> { img };
		Refii.Textures.Engine_TextureUpload.CreateLayered(array, images);
		Refii.Textures.Engine_TextureUpload.RetireTransientImage(img);
		images.Clear();
		_fallbackTextureArray = array;
		return array;
	}

	/// <summary>
	/// Ensures <c>fable_static_shadow_atlas</c> is bound to a valid <see cref="Texture2DArray"/>
	/// before shaders compile or draw during startup warmup. No-op in test hosts or when an atlas
	/// is already bound.
	/// </summary>
	public static void EnsureFallbackAtlasBound()
	{
		if (Refii.Core.Engine_AppRoot.IsTestHost)
		{
			return;
		}

		if (_boundAtlasTextureArray is { } bound && GodotObject.IsInstanceValid(bound))
		{
			return;
		}

		Texture2DArray fallback = EnsureFallbackAtlasTextureArray();
		RenderingServer.GlobalShaderParameterSet(Engine_LightTable.ShadowAtlasGlobalName, fallback);
		RenderingServer.GlobalShaderParameterSet(
			Engine_LightTable.ShadowAtlasInvSizeGlobalName,
			new Vector4(4.0f, 4.0f, 0.25f, 0.0f));
	}

	/// <summary>
	/// Releases the active static shadow map container, unbinds its GPU texture array in favour of
	/// the 4x4 fallback atlas, and clears cached model triangles.
	/// </summary>
	public static void Clear() => Clear(preserveActiveScenario: false);

	private static void Clear(bool preserveActiveScenario)
	{
		lock (ActiveScenarioGate)
		{
			_loadedScenarioKey = string.Empty;
			if (!preserveActiveScenario)
			{
				_activeScenarioKey = string.Empty;
			}
		}

		ModelTriangleCache.Clear();
		StaticShadowMapContainer? previous = Current;
		Current = null;
		if (previous is not null)
		{
			previous.Texels = Array.Empty<ushort>();
			previous.RuntimeTextureArray = null;
		}

		Engine_LightTable.RebindShadowMap(null);
		if (!Refii.Core.Engine_AppRoot.IsTestHost)
		{
			BindAtlasTexture(null);
		}
	}

	private static byte[]? TryReadShadowMapBytes(string resPath)
	{
		try
		{
			string diskPath = ProjectSettings.GlobalizePath(resPath);
			if (File.Exists(diskPath))
			{
				return File.ReadAllBytes(diskPath);
			}
		}
		catch (Exception)
		{
			// Fall back to Godot FileAccess for packed .pck exports.
		}

		if (Godot.FileAccess.FileExists(resPath))
		{
			return Godot.FileAccess.GetFileAsBytes(resPath);
		}

		return null;
	}

	private static Texture2DArray? _boundAtlasTextureArray;

	private static void ReleasePreviousBoundAtlas(Texture2DArray? replacement, Rid texRid, int atlasSize, bool disposePrevious = true)
	{
		Texture2DArray? previous = _boundAtlasTextureArray;
		_boundAtlasTextureArray = replacement;
		ActiveAtlasSize = atlasSize;
		AtlasGeneration++;
		RenderingServer.CallOnRenderThread(Callable.From(() =>
		{
			ActiveAtlasRdRid = texRid.IsValid ? RenderingServer.TextureGetRdTexture(texRid) : default;
			if (disposePrevious &&
			    previous is not null &&
			    !ReferenceEquals(previous, replacement) &&
			    !ReferenceEquals(previous, _fallbackTextureArray))
			{
				Callable.From(() =>
				{
					if (GodotObject.IsInstanceValid(previous))
					{
						previous.Dispose();
					}
				}).CallDeferred();
			}
		}));
	}

	private static void BindAtlasTexture(StaticShadowMapContainer? container)
	{
		if (container is null)
		{
			Refii.Core.Engine_ServerSyncs.RunGpuUpload(4096L, () => BindAtlasTextureOnMainThread(null, null));
			return;
		}

		int sliceCount = Math.Max(1, container.SliceCount);
		int sliceTexelCount = container.AtlasSize * container.AtlasSize;
		int sliceByteCount = sliceTexelCount * sizeof(ushort);
		if (container.Texels.Length < sliceCount * sliceTexelCount)
		{
			return;
		}

		// Construct temporary Image slices on the calling worker thread before marshaling the final
		// Texture2DArray upload onto the main thread, minimizing main-thread time.
		var preparedSlices = new Image[sliceCount];
		long uploadBytes = System.Math.Max(4096L, (long)sliceCount * sliceByteCount);
		try
		{
			byte[] rawBytes = new byte[sliceByteCount];
			for (int s = 0; s < sliceCount; s++)
			{
				MemoryMarshal.AsBytes(container.Texels.AsSpan(s * sliceTexelCount, sliceTexelCount)).CopyTo(rawBytes);
				preparedSlices[s] = Image.CreateFromData(
					container.AtlasSize, container.AtlasSize, false, Image.Format.Rh, rawBytes);
			}

			// Free the CPU half-float array (up to 256+ MB at 4K) before waiting on main-thread GPU upload.
			container.Texels = Array.Empty<ushort>();
			Refii.Core.Engine_ServerSyncs.RunGpuUpload(uploadBytes, () => BindAtlasTextureOnMainThread(container, preparedSlices));
		}
		finally
		{
			for (int i = 0; i < preparedSlices.Length; i++)
			{
				preparedSlices[i]?.Dispose();
			}
		}
	}

	private static void BindAtlasTextureOnMainThread(StaticShadowMapContainer? container, Image[]? preparedSlices)
	{
		if (container is null || preparedSlices is null || preparedSlices.Length == 0)
		{
			Texture2DArray fallback = EnsureFallbackAtlasTextureArray();
			RenderingServer.GlobalShaderParameterSet(
				Engine_LightTable.ShadowAtlasGlobalName, fallback);
			RenderingServer.GlobalShaderParameterSet(
				Engine_LightTable.ShadowAtlasInvSizeGlobalName,
				new Vector4(4.0f, 4.0f, 0.25f, 0.0f));
			ReleasePreviousBoundAtlas(null, fallback.GetRid(), 4);
			return;
		}

		var sliceImages = new Godot.Collections.Array<Image>();
		var textureArray = new Texture2DArray();
		Error err;
		try
		{
			for (int s = 0; s < preparedSlices.Length; s++)
			{
				sliceImages.Add(preparedSlices[s]);
			}

			err = textureArray.CreateFromImages(sliceImages);
		}
		finally
		{
			sliceImages.Clear();
		}

		if (err == Error.Ok)
		{
			container.RuntimeTextureArray = textureArray;
			int atlasSize = Math.Max(1, container.AtlasSize);
			int maxSlice = Math.Max(preparedSlices.Length - 1, 0);
			RenderingServer.GlobalShaderParameterSet(Engine_LightTable.ShadowAtlasGlobalName, textureArray);
			RenderingServer.GlobalShaderParameterSet(
				Engine_LightTable.ShadowAtlasInvSizeGlobalName,
				new Vector4(atlasSize, atlasSize, 1.0f / atlasSize, maxSlice));
			ReleasePreviousBoundAtlas(textureArray, textureArray.GetRid(), atlasSize);
		}
		else
		{
			textureArray.Dispose();
			GD.PrintErr($"[shadow-map] failed to create Texture2DArray from {preparedSlices.Length} slices: {err}");
		}
	}

	/// <summary>RenderingDevice texture RID of the currently bound <c>fable_static_shadow_atlas</c> <see cref="Texture2DArray"/>.</summary>
	public static Rid ActiveAtlasRdRid { get; private set; }

	/// <summary>Width/height in texels of the currently bound <c>fable_static_shadow_atlas</c> <see cref="Texture2DArray"/>.</summary>
	public static int ActiveAtlasSize { get; private set; } = 4;

	/// <summary>Incremented whenever the bound static shadow atlas changes.</summary>
	public static int AtlasGeneration { get; private set; }

}
