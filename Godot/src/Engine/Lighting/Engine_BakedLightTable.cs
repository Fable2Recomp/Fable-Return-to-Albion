using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using Godot;

namespace Refii.Lighting;

/// <summary>
/// Live unbounded linear HDR per-light parameter table (<c>fable_baked_light_table</c>,
/// <c>Capacity x 5</c> <c>RGBA32F</c> <see cref="ImageTexture"/>) backing per-pixel baked direct
/// light evaluation in surface shaders.
/// </summary>
/// <remarks>
/// Indexed by the integer slot <c>[0, Capacity)</c> stored (+1) inside the 3D spatial light-index
/// grid (<see cref="Engine_LevelStaticLighting"/>).
/// Row layout per slot <c>s</c>:
/// <list type="bullet">
///   <item><description>Row 0: <c>(world_x, world_y, world_z, node_range)</c></description></item>
///   <item><description>Row 1: <c>(linear_r * baked_energy, linear_g * baked_energy, linear_b * baked_energy, stated_range)</c> (unbounded linear HDR)</description></item>
///   <item><description>Row 2: <c>(atlas_u, atlas_v, atlas_scale_or_neg, atlas_layer)</c> (<c>atlas_scale &lt; 0</c> skips static shadow fetches)</description></item>
///   <item><description>Row 3: <c>(spot_dir_x, spot_dir_y, spot_dir_z, spot_cos_or_neg2)</c></description></item>
///   <item><description>Row 4: <c>(soft_core_radius, zone_mask_float, shadow_fade, 0.0)</c></description></item>
/// </list>
/// </remarks>
public static class Engine_BakedLightTable
{
	public const string GlobalName = "fable_baked_light_table";
	public const int Capacity = Engine_LightTable.Capacity;
	public const int Rows = 5;

	private static StringName? _paramTable;
	private static StringName ParamTable => _paramTable ??= new StringName(GlobalName);

	private static readonly object Gate = new();
	private static readonly float[] Data = new float[Capacity * Rows * 4];
	private static readonly byte[] Bytes = new byte[Capacity * Rows * 16];
	private static readonly Dictionary<ulong, int> KeyToSlot = new(Capacity);

	private static ImageTexture? _texture;
	private static ImageTexture? _fallback;
	private static int _activeCount;
	private static bool _dirty;

	/// <summary>Number of baked light slots currently mapped in the active <c>.lgi</c> container.</summary>
	public static int MappedSlotCount
	{
		get
		{
			lock (Gate)
			{
				return _activeCount;
			}
		}
	}

	/// <summary>Rebuilds the <c>LightKey -&gt; slot</c> lookup table from <paramref name="container"/> and zeros live radiance until the next budget update.</summary>
	public static void BindBakedContainer(StaticLightingContainer? container)
	{
		lock (Gate)
		{
			KeyToSlot.Clear();
			Array.Clear(Data, 0, Data.Length);
			_activeCount = 0;
			if (container is not null && container.LightKeys.Length > 0)
			{
				int count = Math.Min(container.LightKeys.Length, Capacity);
				for (int i = 0; i < count; i++)
				{
					ulong key = container.LightKeys[i];
					if (key != 0UL)
					{
						KeyToSlot[key] = i;
					}
				}

				_activeCount = count;
			}

			_dirty = true;
		}
	}

	/// <summary>Resolves the deterministic <c>.lgi</c> baked light slot for <paramref name="lightKey"/> in O(1).</summary>
	public static bool TryGetSlot(ulong lightKey, out int slot)
	{
		if (lightKey == 0UL)
		{
			slot = -1;
			return false;
		}

		lock (Gate)
		{
			return KeyToSlot.TryGetValue(lightKey, out slot);
		}
	}

	/// <summary>Zeros all live radiance rows when clearing the active level lighting.</summary>
	public static void Clear()
	{
		BindBakedContainer(null);
		if (!Refii.Core.Engine_AppRoot.IsTestHost)
		{
			FlushIfDirty();
		}
	}

	/// <summary>Binds a valid 1x5 zeroed <c>RGBA32F</c> fallback texture so shader warmup never binds an empty texture.</summary>
	public static void EnsureFallbackBound()
	{
		if (Refii.Core.Engine_AppRoot.IsTestHost || OS.GetThreadCallerId() != OS.GetMainThreadId())
		{
			return;
		}

		if (_fallback is null)
		{
			byte[] empty = new byte[Rows * 16];
			Image img = Image.CreateFromData(1, Rows, false, Image.Format.Rgbaf, empty);
			_fallback = Refii.Textures.Engine_TextureUpload.CreateFromImageSafe(img);
			Refii.Textures.Engine_TextureUpload.RetireTransientImage(img);
		}

		if (_texture is null)
		{
			RenderingServer.GlobalShaderParameterSet(ParamTable, _fallback);
		}
	}

	/// <summary>
	/// Writes all 5 rows for baked <paramref name="slot"/> directly into a backing RGBA32F float buffer,
	/// preserving unbounded linear HDR radiance without [0, 1] clamping. Pure.
	/// </summary>
	public static bool WriteSlotData(
		float[] data,
		int slot,
		Vector3 worldPosition,
		float nodeRange,
		Vector3 linearColor,
		float bakedEnergy,
		float statedRange,
		Vector4 atlasRect,
		bool isSpot,
		Vector3 spotForward,
		float spotCosLimit,
		float softCoreRadius,
		float zoneMaskFloat,
		float shadowFade)
	{
		if ((uint)slot >= Capacity || data.Length < Capacity * Rows * 4)
		{
			return false;
		}

		float clampedEnergy = MathF.Max(bakedEnergy, 0.0f);
		float r = MathF.Max(linearColor.X, 0.0f) * clampedEnergy;
		float g = MathF.Max(linearColor.Y, 0.0f) * clampedEnergy;
		float b = MathF.Max(linearColor.Z, 0.0f) * clampedEnergy;
		float safeRange = MathF.Max(nodeRange, 0.0f);
		float safeStated = statedRange > 0.0f ? statedRange : safeRange;
		float safeShadowFade = Math.Clamp(shadowFade, 0.0f, 1.0f);
		float safeSoftCore = MathF.Max(softCoreRadius, 0.0f);
		bool hasShadow = atlasRect.Z > 0.0f && safeShadowFade > 0.001f;
		float atlasScaleOrNeg = hasShadow ? atlasRect.Z : -1.0f;
		float spotCosOrNeg2 = isSpot ? spotCosLimit : -2.0f;
		float activeStated = (clampedEnergy > 1e-5f && safeStated > 1e-3f) ? safeStated : 0.0f;
		int zoneInt = Math.Clamp((int)MathF.Round(zoneMaskFloat), 0, 3);
		bool hasDiffRange = MathF.Abs(safeStated - safeRange) > 1e-3f;
		float packedFlags = zoneInt
			| (isSpot ? 4 : 0)
			| (safeSoftCore > 0.0f ? 8 : 0)
			| (hasShadow ? 16 : 0)
			| (hasDiffRange ? 32 : 0);
		float packedLayerFade = hasShadow
			? (MathF.Floor(MathF.Max(atlasRect.W, 0.0f)) + (safeShadowFade * 0.995f))
			: atlasRect.W;

		int s0 = (0 * Capacity + slot) * 4;
		int s1 = (1 * Capacity + slot) * 4;
		int s2 = (2 * Capacity + slot) * 4;
		int s3 = (3 * Capacity + slot) * 4;
		int s4 = (4 * Capacity + slot) * 4;

		bool changed = false;
		changed |= WriteVec4(data, s0, worldPosition.X, worldPosition.Y, worldPosition.Z, activeStated);
		changed |= WriteVec4(data, s1, r, g, b, packedFlags);
		changed |= WriteVec4(data, s2, atlasRect.X, atlasRect.Y, atlasScaleOrNeg, packedLayerFade);
		changed |= WriteVec4(data, s3, spotForward.X, spotForward.Y, spotForward.Z, spotCosOrNeg2);
		changed |= WriteVec4(data, s4, safeSoftCore, safeRange, zoneMaskFloat, safeShadowFade);
		return changed;
	}

	/// <summary>Zeros row 1 radiance for baked <paramref name="slot"/> in <paramref name="data"/>. Pure.</summary>
	public static bool ZeroSlotData(float[] data, int slot)
	{
		if ((uint)slot >= Capacity || data.Length < Capacity * Rows * 4)
		{
			return false;
		}

		int s0 = (0 * Capacity + slot) * 4;
		int s1 = (1 * Capacity + slot) * 4;
		if (data[s0 + 3] == 0.0f &&
			data[s1] == 0.0f && data[s1 + 1] == 0.0f && data[s1 + 2] == 0.0f && data[s1 + 3] == 0.0f)
		{
			return false;
		}

		data[s0 + 3] = 0.0f;
		data[s1] = 0.0f;
		data[s1 + 1] = 0.0f;
		data[s1 + 2] = 0.0f;
		data[s1 + 3] = 0.0f;
		return true;
	}

	private static bool WriteVec4(float[] data, int idx, float x, float y, float z, float w)
	{
		if (data[idx] == x && data[idx + 1] == y && data[idx + 2] == z && data[idx + 3] == w)
		{
			return false;
		}

		data[idx] = x;
		data[idx + 1] = y;
		data[idx + 2] = z;
		data[idx + 3] = w;
		return true;
	}

	/// <summary>Updates all shader rows for <paramref name="slot"/> and marks the table dirty when any value changed.</summary>
	public static void UpdateSlot(
		int slot,
		Vector3 worldPosition,
		float nodeRange,
		Vector3 linearColor,
		float bakedEnergy,
		float statedRange,
		Vector4 atlasRect,
		bool isSpot,
		Vector3 spotForward,
		float spotCosLimit,
		float softCoreRadius,
		float zoneMaskFloat,
		float shadowFade)
	{
		lock (Gate)
		{
			if (WriteSlotData(
				    Data,
				    slot,
				    worldPosition,
				    nodeRange,
				    linearColor,
				    bakedEnergy,
				    statedRange,
				    atlasRect,
				    isSpot,
				    spotForward,
				    spotCosLimit,
				    softCoreRadius,
				    zoneMaskFloat,
				    shadowFade))
			{
				_dirty = true;
			}
		}
	}

	/// <summary>Disables baked illumination for <paramref name="slot"/> (Hi-Z occluded, distance-culled, or 100% dynamic).</summary>
	public static void ZeroSlot(int slot)
	{
		lock (Gate)
		{
			if (ZeroSlotData(Data, slot))
			{
				_dirty = true;
			}
		}
	}

	/// <summary>Uploads <c>fable_baked_light_table</c> to the GPU once if any slot changed this frame. Main thread.</summary>
	public static void FlushIfDirty()
	{
		if (Refii.Core.Engine_AppRoot.IsTestHost || OS.GetThreadCallerId() != OS.GetMainThreadId())
		{
			return;
		}

		lock (Gate)
		{
			if (!_dirty && _texture is not null)
			{
				return;
			}

			MemoryMarshal.AsBytes(Data.AsSpan()).CopyTo(Bytes);
			_dirty = false;
		}

		if (_texture is null)
		{
			var image = Image.CreateFromData(Capacity, Rows, false, Image.Format.Rgbaf, Bytes);
			_texture = Refii.Textures.Engine_TextureUpload.CreateTexture(image);
			Refii.Textures.Engine_TextureUpload.RetireTransientImage(image);
			RenderingServer.GlobalShaderParameterSet(ParamTable, _texture);
		}
		else
		{
			Refii.Textures.Engine_TextureUpload.UpdateFromData(
				_texture, Capacity, Rows, false, Image.Format.Rgbaf, Bytes);
		}
	}
}
