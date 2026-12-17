using System;
using Godot;

namespace Refii.Lighting;

/// <summary>
/// Thread-safe, zero-allocation snapshot publisher for the scene-referred <c>RGBA16F</c>
/// ray-marched volumetric light-shaft compute pass in <see cref="Engine_PostFxEffect"/>.
/// Pairs placed &amp; synthetic omni/spot lights (with baked <c>fable_static_shadow_atlas</c>
/// <see cref="Texture2DArray"/> tiles) with live moving character capsules and ground mist volumes.
/// </summary>
public static class Engine_VolumetricLightShafts
{
	public const int MaxShaftLights = 64;
	public const int MaxCloseLights = 16;
	public const int MaxMidLights = 32;
	public const int MaxFarLights = 64;
	public const int MaxMistVolumes = 16;
	public const int MaxCapsules = 32;
	public const float MaxFogRangeMetres = 90.0f;
	public const float DefaultCloseRangeMetres = 0.0f;
	public const float DefaultMidRangeMetres = 15.0f;
	public const float DefaultFarRangeMetres = 30.0f;
	public const float DefaultNearVolumetricRange = 45.0f;
	public const float MaxFarVolumetricRangeMetres = 160.0f;
	public const float TierCrossfadeBandMetres = 10.0f;
	public const float CloseCrossfadeBandMetres = 4.0f;
	public const float MidCrossfadeBandMetres = 8.0f;
	public const float FarFadeOutBandMetres = 12.0f;
	public const float MinOpenAirFraction = 0.04f;

	/// <summary>
	/// Returns default <c>(Close, Mid, Far)</c> range cutoffs in metres for a named
	/// <c>volumetric_fog_quality</c> preset. Pure.
	/// </summary>
	public static (float CloseRange, float MidRange, float FarRange) ResolvePresetRangeDefaults(string? quality) =>
		(quality ?? "balanced").Trim().ToLowerInvariant() switch
		{
			"ultra_low" => (0.0f, 0.0f, 0.0f),
			"low" => (0.0f, 0.0f, 25.0f),
			"high" => (5.0f, 30.0f, 60.0f),
			"ultra" => (10.0f, 60.0f, 150.0f),
			_ => (DefaultCloseRangeMetres, DefaultMidRangeMetres, DefaultFarRangeMetres),
		};

	/// <summary>
	/// Computes energy-conserving weights (<c>closeWeight + midWeight + farWeight == 1.0</c> across
	/// active interior bands, tapering smoothly to <c>0</c> at max reach) for the 3-tier
	/// range-based volumetric light-shaft system. Pure.
	/// </summary>
	public static void ComputeThreeTierWeights(
		float distanceToEye,
		float lightRange,
		float closeRange,
		float midRange,
		float farRange,
		out float closeWeight,
		out float midWeight,
		out float farWeight)
	{
		closeWeight = 0.0f;
		midWeight = 0.0f;
		farWeight = 0.0f;

		float safeLightRange = MathF.Max(lightRange, 0.0f);
		float d = MathF.Max(distanceToEye, 0.0f);

		bool hasClose = closeRange > 0.01f;
		bool hasMid = midRange > (hasClose ? closeRange : 0.01f);
		bool hasFar = farRange > (hasMid ? midRange : (hasClose ? closeRange : 0.01f));

		if (!hasClose && !hasMid && !hasFar)
		{
			return;
		}

		// Determine smooth end fade over the outermost active tier.
		float maxActiveRange = hasFar ? farRange : (hasMid ? midRange : closeRange);
		float totalFade = Math.Clamp((maxActiveRange + safeLightRange - d) / FarFadeOutBandMetres, 0.0f, 1.0f);
		if (totalFade <= 0.0f)
		{
			return;
		}

		if (hasClose)
		{
			if (!hasMid && !hasFar)
			{
				closeWeight = totalFade;
				return;
			}

			float nextRange = hasMid ? midRange : farRange;
			float bandClose = MathF.Min(CloseCrossfadeBandMetres, MathF.Max(closeRange, 0.01f));
			float wAfterClose;
			if (nextRange > closeRange)
			{
				ComputeTierCrossfadeWeights(d, closeRange, bandClose, out closeWeight, out wAfterClose);
			}
			else
			{
				closeWeight = 0.0f;
				wAfterClose = 1.0f;
			}

			if (hasMid)
			{
				if (!hasFar)
				{
					midWeight = wAfterClose * totalFade;
					closeWeight *= totalFade;
					return;
				}

				float bandMid = MathF.Min(MidCrossfadeBandMetres, MathF.Max(midRange - closeRange, 0.01f));
				ComputeTierCrossfadeWeights(d, midRange, bandMid, out float beforeMid, out float afterMid);
				closeWeight *= totalFade;
				midWeight = wAfterClose * beforeMid * totalFade;
				farWeight = afterMid * totalFade;
				return;
			}

			closeWeight *= totalFade;
			farWeight = wAfterClose * totalFade;
			return;
		}

		if (hasMid)
		{
			if (!hasFar)
			{
				midWeight = totalFade;
				return;
			}

			float bandMid = MathF.Min(MidCrossfadeBandMetres, MathF.Max(midRange, 0.01f));
			ComputeTierCrossfadeWeights(d, midRange, bandMid, out midWeight, out float afterMid);
			midWeight *= totalFade;
			farWeight = afterMid * totalFade;
			return;
		}

		farWeight = totalFade;
	}

	/// <summary>
	/// Computes energy-conserving crossfade weights (<c>nearWeight + farWeight == 1.0</c>) across the
	/// Tier-1 (near dynamic) / Tier-2 (far static) transition band. Pure.
	/// </summary>
	public static void ComputeTierCrossfadeWeights(
		float distanceToEye,
		float nearRange,
		float bandWidth,
		out float nearWeight,
		out float farWeight)
	{
		if (nearRange <= 0.0f)
		{
			nearWeight = 0.0f;
			farWeight = 1.0f;
			return;
		}

		float safeBand = MathF.Max(bandWidth, 0.01f);
		if (distanceToEye <= nearRange - safeBand)
		{
			nearWeight = 1.0f;
			farWeight = 0.0f;
			return;
		}

		if (distanceToEye >= nearRange)
		{
			nearWeight = 0.0f;
			farWeight = 1.0f;
			return;
		}

		nearWeight = Math.Clamp((nearRange - distanceToEye) / safeBand, 0.0f, 1.0f);
		farWeight = 1.0f - nearWeight;
	}

	/// <summary>
	/// Maximum local volumetric shaft lights uploaded per frame (scored by camera-apparent flux with
	/// hysteresis so distant low-energy background lights do not inflate tile raymarching).
	/// </summary>
	public static int MaxActiveShaftLights = 16;

	private static int? _configuredShaftLimit;
	private static float? _configuredCloseRange;
	private static float? _configuredMidRange;
	private static float? _configuredFarRange;

	/// <summary>Clears cached volumetric limits and range cutoffs so preset/CVar changes take effect immediately.</summary>
	public static void ReloadConfig()
	{
		_configuredShaftLimit = null;
		_configuredCloseRange = null;
		_configuredMidRange = null;
		_configuredFarRange = null;
	}

	private static float ReadRangeSetting(string key, ref float? cache, int tierIndex)
	{
		if (cache is null)
		{
			(float defClose, float defMid, float defFar) = ResolvePresetRangeDefaults(Engine_LevelLighting.VolumetricFogQuality);
			float fallback = tierIndex == 0 ? defClose : (tierIndex == 1 ? defMid : defFar);
			try
			{
				float v = Refii.Core.Engine_RefiiConfig.Float(
					Refii.Core.Engine_RefiiConfig.Read(out _), key, fallback);
				cache = float.IsFinite(v) ? Math.Clamp(v, 0.0f, 250.0f) : fallback;
			}
			catch (Exception)
			{
				cache = fallback;
			}
		}

		return cache.Value;
	}

	/// <summary>Tier-1 Close volumetric range in metres (<c>volumetric_close_range</c>).</summary>
	public static float ConfiguredCloseRange => ReadRangeSetting("volumetric_close_range", ref _configuredCloseRange, 0);

	/// <summary>Tier-2 Mid volumetric range in metres (<c>volumetric_mid_range</c>).</summary>
	public static float ConfiguredMidRange => ReadRangeSetting("volumetric_mid_range", ref _configuredMidRange, 1);

	/// <summary>Tier-3 Far volumetric range in metres (<c>volumetric_far_range</c>).</summary>
	public static float ConfiguredFarRange => ReadRangeSetting("volumetric_far_range", ref _configuredFarRange, 2);

	/// <summary>Configured local volumetric shaft cap from <c>volumetric_shaft_limit</c> (default 16).</summary>
	public static int ConfiguredShaftLimit
	{
		get
		{
			if (_configuredShaftLimit is null)
			{
				try
				{
					_configuredShaftLimit = Refii.Core.Engine_RefiiConfig.Int(
						Refii.Core.Engine_RefiiConfig.Read(out _), "volumetric_shaft_limit", MaxCloseLights);
				}
				catch (Exception)
				{
					_configuredShaftLimit = MaxCloseLights;
				}
			}

			return _configuredShaftLimit.Value;
		}
	}

	/// <summary>Caps active volumetric shaft lights on Balanced/Low tiers (&lt; 4096 shadow atlas).</summary>
	public static int EffectiveMaxActiveShaftLights(int sunShadowMap) =>
		EffectiveMaxActiveShaftLights(sunShadowMap, configuredLimit: null);

	/// <summary>Caps active volumetric shaft lights by <paramref name="configuredLimit"/> (when specified) or tier fallback. Pure.</summary>
	public static int EffectiveMaxActiveShaftLights(int sunShadowMap, int? configuredLimit)
	{
		if (configuredLimit.HasValue)
		{
			return Math.Clamp(configuredLimit.Value, 0, MaxShaftLights);
		}

		return Math.Clamp(sunShadowMap < 4096 ? Math.Min(MaxActiveShaftLights, 8) : MaxActiveShaftLights, 0, MaxShaftLights);
	}

	/// <summary>
	/// Sticky score multiplier granted to a fixture that already emitted volumetric shafts on the
	/// previous pass so near-tied lights never flicker in and out across frames.
	/// </summary>
	public const float ActiveHysteresisMultiplier = 1.25f;

	/// <summary>
	/// Energy-preserving volumetric normalization gain for soft-core floating ambient lights.
	/// </summary>
	public const float AmbientVolumeGain = 1.65f;

	/// <summary>
	/// Mirrors the per-step distance attenuation and Henyey-Greenstein phase evaluation in
	/// <c>fable_postfx_volumetric_shafts.glsl</c> for headless mathematical verification.
	/// </summary>
	public static void EvaluateSampleKernel(
		float d2,
		float invStatedR2,
		float softCoreRadius,
		float cosTheta,
		float anisotropy,
		out float distAtten,
		out float phase)
	{
		const float invFourPi = 0.07957747154f;
		float u2 = d2 * invStatedR2;
		if (u2 >= 1.0f)
		{
			distAtten = 0.0f;
			phase = 0.0f;
			return;
		}

		float nd = MathF.Max(1.0f - (u2 * u2), 0.0f);
		float window = nd * nd;
		float g = anisotropy;

		if (softCoreRadius > 0.0f)
		{
			float invSoftD = 1.0f / MathF.Sqrt(d2 + (softCoreRadius * softCoreRadius));
			distAtten = window * invSoftD * AmbientVolumeGain;
			float d = MathF.Sqrt(MathF.Max(d2, 0.0f));
			float wDir = d * invSoftD;
			g = anisotropy * (wDir * wDir);
		}
		else
		{
			distAtten = window / MathF.Sqrt(d2 + 0.35f);
		}

		float g2 = g * g;
		float denom = MathF.Max(1.0f + g2 - (2.0f * g * cosTheta), 1e-4f);
		float hg = (1.0f - g2) / (denom * MathF.Sqrt(denom));
		phase = invFourPi * (1.0f + ((hg - 1.0f) * 0.64f));
	}

	/// <summary>
	/// Candidate light descriptor used for pure, allocation-free camera-apparent flux ranking.
	/// </summary>
	public readonly record struct ShaftCandidateSpec(
		Vector3 Position,
		float Range,
		Vector3 LinearColor,
		float Energy,
		float FogEnergyScale,
		bool WasActive);

	/// <summary>
	/// Computes the camera-apparent volumetric scattering priority score for a candidate local light.
	/// Higher score wins; <c>0</c> indicates the light contributes no visible shaft energy.
	/// </summary>
	public static float ScoreCandidateLight(
		Vector3 eye,
		Vector3 lightPos,
		float range,
		Vector3 linearColor,
		float energy,
		float fogEnergyScale,
		bool wasActive)
	{
		if (range <= 1e-3f || energy <= 1e-4f || fogEnergyScale <= 1e-4f)
		{
			return 0.0f;
		}

		float r = MathF.Max(linearColor.X, 0.0f);
		float g = MathF.Max(linearColor.Y, 0.0f);
		float b = MathF.Max(linearColor.Z, 0.0f);
		float lum = (0.2126f * r) + (0.7152f * g) + (0.0722f * b);
		if (lum <= 1e-5f)
		{
			return 0.0f;
		}

		float distSq = MathF.Max(eye.DistanceSquaredTo(lightPos), 4.0f);
		float reachWeight = MathF.Min(range, 16.0f);
		float flux = (lum * energy * fogEnergyScale * reachWeight) / distSq;
		return wasActive ? flux * ActiveHysteresisMultiplier : flux;
	}

	/// <summary>
	/// Ranks <paramref name="candidates"/> by camera-apparent flux (with hysteresis) into
	/// <paramref name="selectedIndices"/> up to <paramref name="maxSelected"/> without heap allocation.
	/// Returns the number of selected indices written in descending score order.
	/// </summary>
	public static int SelectTopCandidates(
		Vector3 eye,
		ReadOnlySpan<ShaftCandidateSpec> candidates,
		int maxSelected,
		Span<int> selectedIndices)
	{
		int cap = Math.Min(Math.Max(0, maxSelected), selectedIndices.Length);
		if (cap == 0 || candidates.IsEmpty)
		{
			return 0;
		}

		Span<float> bestScores = stackalloc float[Math.Min(cap, MaxShaftLights)];
		cap = bestScores.Length;
		int count = 0;

		for (int i = 0; i < candidates.Length; i++)
		{
			ref readonly ShaftCandidateSpec c = ref candidates[i];
			float score = ScoreCandidateLight(
				eye, c.Position, c.Range, c.LinearColor, c.Energy, c.FogEnergyScale, c.WasActive);
			if (score <= 0.0f)
			{
				continue;
			}

			if (count < cap)
			{
				int pos = count++;
				while (pos > 0 && score > bestScores[pos - 1])
				{
					bestScores[pos] = bestScores[pos - 1];
					selectedIndices[pos] = selectedIndices[pos - 1];
					pos--;
				}
				bestScores[pos] = score;
				selectedIndices[pos] = i;
			}
			else if (score > bestScores[cap - 1])
			{
				int pos = cap - 1;
				while (pos > 0 && score > bestScores[pos - 1])
				{
					bestScores[pos] = bestScores[pos - 1];
					selectedIndices[pos] = selectedIndices[pos - 1];
					pos--;
				}
				bestScores[pos] = score;
				selectedIndices[pos] = i;
			}
		}

		return count;
	}

	public readonly record struct ShaftLightInput(
		Vector3 Position,
		float StatedRange,
		float NodeRange,
		Vector3 LinearColor,
		float Energy,
		float FogEnergyScale,
		Vector4 AtlasRect,
		bool IndoorFromOutside,
		Vector3 SpotDir = default,
		float SpotCosHalfAngle = -2.0f,
		uint CasterMask = 0u,
		float SoftCoreRadius = 0.0f,
		bool HasPrecomputedMask = false);

	public readonly record struct VolumetricCapsule(
		Vector3 SegA,
		float Radius,
		Vector3 SegB,
		float Feather);

	public readonly record struct MistVolumeSnapshot(
		Vector3 Min,
		float Extinction,
		Vector3 Max,
		float Flatten,
		Vector3 LinearAlbedo,
		Vector4 NoiseScaleOffset);

	public readonly record struct FarVolumetricLightGpu(
		Vector3 Position,
		float NodeRange,
		Vector3 LinearColor,
		float Energy,
		float FogEnergyScale,
		float StatedRange,
		Vector4 AtlasRect,
		Vector3 SpotDir,
		float SpotCosHalfAngle,
		int RaySteps = 0);

	private static readonly object SyncRoot = new();

	private static bool _midActive;
	private static int _midLightCount;
	private static int _midCapsuleCount;
	private static float _midMaxRange = DefaultMidRangeMetres;
	private static Vector3 _midScattering;
	private static float _midExtinction;
	private static float _midAnisotropy = 0.65f;
	private static float _midFogStart;
	private static readonly ShaftLightInput[] SnapshotMidLights = new ShaftLightInput[MaxMidLights];
	private static readonly VolumetricCapsule[] SnapshotMidCapsules = new VolumetricCapsule[MaxCapsules];

	private static bool _farActive;
	private static int _farLightCount;
	private static int _farMidLightCount;
	private static int _farMistCount;
	private static float _farMaxRange = MaxFarVolumetricRangeMetres;
	private static Vector3 _farScattering;
	private static float _farExtinction;
	private static float _farAnisotropy = 0.65f;
	private static float _farFogStart;
	private static readonly FarVolumetricLightGpu[] SnapshotFarLights = new FarVolumetricLightGpu[MaxFarLights];
	private static readonly MistVolumeSnapshot[] SnapshotFarMists = new MistVolumeSnapshot[MaxMistVolumes];

	private static Vector3 _mediumScattering;
	private static float _mediumExtinction;
	private static float _mediumAnisotropy = 0.65f;
	private static float _fogStart;
	private static int _mediumGeneration;

	private static bool _active;
	private static int _lightCount;
	private static int _mistCount;
	private static int _capsuleCount;
	private static Vector3 _snapshotScattering;
	private static float _snapshotExtinction;
	private static float _snapshotAnisotropy = 0.65f;
	private static float _snapshotFogStart;

	private static readonly ShaftLightInput[] SnapshotLights = new ShaftLightInput[MaxShaftLights];
	private static readonly MistVolumeSnapshot[] SnapshotMists = new MistVolumeSnapshot[MaxMistVolumes];
	private static readonly VolumetricCapsule[] SnapshotCapsules = new VolumetricCapsule[MaxCapsules];

	private static Vector3 _mistAmbientColor = new(0.35f, 0.38f, 0.42f);

	/// <summary>Updates the ambient + sun mist illumination tint consumed by custom ground mist raymarching.</summary>
	public static void SetMistAmbientColor(Vector3 linearColor)
	{
		lock (SyncRoot)
		{
			_mistAmbientColor = new Vector3(
				MathF.Max(linearColor.X, 0.0f),
				MathF.Max(linearColor.Y, 0.0f),
				MathF.Max(linearColor.Z, 0.0f));
		}
	}

	/// <summary>Current ambient + sun mist illumination tint for custom mist raymarching.</summary>
	public static Vector3 MistAmbientColor
	{
		get
		{
			lock (SyncRoot)
			{
				return _mistAmbientColor;
			}
		}
	}

	/// <summary>
	/// Builds a seamless periodic 256x256 R8 2-octave gradient-noise LUT matching
	/// <c>0.5 + noise(p) / 3.0 + noise(p * 2.0 + 17.0) / 6.0</c> over period 16.0
	/// so <c>fable_postfx_volumetric_shafts.glsl</c> replaces 24 trig calls/step with 1 texture fetch. Pure.
	/// </summary>
	public static byte[] BuildMistNoiseLut256()
	{
		const int size = 256;
		const int period = 16;
		byte[] pixels = new byte[size * size];

		static (float Gx, float Gy) Gradient(int ix, int iy, int p)
		{
			int wx = ((ix % p) + p) % p;
			int wy = ((iy % p) + p) % p;
			double d = (wx * 127.1) + (wy * 311.7);
			double raw = Math.Sin(d) * 43758.5453;
			double frac = raw - Math.Floor(raw);
			double a = frac * (2.0 * Math.PI);
			return ((float)Math.Cos(a), (float)Math.Sin(a));
		}

		static float NoisePeriodic(float px, float py, int p)
		{
			int i0x = (int)MathF.Floor(px);
			int i0y = (int)MathF.Floor(py);
			float fx = px - i0x;
			float fy = py - i0y;
			float ux = fx * fx * fx * (fx * (fx * 6.0f - 15.0f) + 10.0f);
			float uy = fy * fy * fy * (fy * (fy * 6.0f - 15.0f) + 10.0f);

			(float ax, float ay) = Gradient(i0x, i0y, p);
			(float bx, float by) = Gradient(i0x + 1, i0y, p);
			(float cx, float cy) = Gradient(i0x, i0y + 1, p);
			(float dx, float dy) = Gradient(i0x + 1, i0y + 1, p);

			float va = (ax * fx) + (ay * fy);
			float vb = (bx * (fx - 1.0f)) + (by * fy);
			float vc = (cx * fx) + (cy * (fy - 1.0f));
			float vd = (dx * (fx - 1.0f)) + (dy * (fy - 1.0f));
			float ab = va + ((vb - va) * ux);
			float cd = vc + ((vd - vc) * ux);
			return 1.41421356f * (ab + ((cd - ab) * uy));
		}

		for (int y = 0; y < size; y++)
		{
			float py = (y + 0.5f) * ((float)period / size);
			for (int x = 0; x < size; x++)
			{
				float px = (x + 0.5f) * ((float)period / size);
				float n = 0.5f
					+ (NoisePeriodic(px, py, period) / 3.0f)
					+ (NoisePeriodic((px * 2.0f) + 17.0f, (py * 2.0f) + 17.0f, period * 2) / 6.0f);
				int v = Math.Clamp((int)MathF.Round(Math.Clamp(n, 0.0f, 1.0f) * 255.0f), 0, 255);
				pixels[(y * size) + x] = (byte)v;
			}
		}

		return pixels;
	}

	/// <summary>Incremented whenever <see cref="SetMedium"/> updates the volumetric medium.</summary>
	public static int MediumGeneration => _mediumGeneration;

	/// <summary>
	/// Updates the current volumetric medium scattering coefficient, extinction, anisotropy, and fog start distance
	/// from <see cref="Engine_LevelLighting.ConfigureEnvironment"/>.
	/// </summary>
	public static void SetMedium(float density, Color linearTint, float anisotropy = 0.65f, float fogStart = 0.0f)
	{
		lock (SyncRoot)
		{
			if (density <= 1e-5f)
			{
				if (_mediumExtinction != 0.0f || _mediumScattering != Vector3.Zero)
				{
					_mediumGeneration++;
				}

				_mediumScattering = Vector3.Zero;
				_mediumExtinction = 0.0f;
				_mediumAnisotropy = anisotropy;
				_fogStart = 0.0f;
				_active = false;
				_lightCount = 0;
				return;
			}

			// Calibrated scattering coefficient for scene-referred HDR raymarching so both subtle
			// town hazes (density ~ 0.0014) and dense cave/swamp fogs (density ~ 0.015..0.030)
			// produce visible, physically balanced volumetric shafts without washing out contrast.
			float shaftDensity = MathF.Max(density * 2.2f, MathF.Sqrt(density) * 0.14f);
			float r = MathF.Max(linearTint.R, 0.0f);
			float g = MathF.Max(linearTint.G, 0.0f);
			float b = MathF.Max(linearTint.B, 0.0f);
			float peak = MathF.Max(r, MathF.Max(g, b));
			Vector3 tint = peak > 1e-4f
				? new Vector3(
					Mathf.Lerp(1.0f, r / peak, 0.25f),
					Mathf.Lerp(1.0f, g / peak, 0.25f),
					Mathf.Lerp(1.0f, b / peak, 0.25f))
				: Vector3.One;

			Vector3 nextScattering = tint * shaftDensity;
			float nextStart = MathF.Max(fogStart, 0.0f);
			if (_mediumScattering.DistanceSquaredTo(nextScattering) > 1e-8f ||
			    MathF.Abs(_mediumExtinction - density) > 1e-6f ||
			    MathF.Abs(_mediumAnisotropy - anisotropy) > 1e-4f ||
			    MathF.Abs(_fogStart - nextStart) > 1e-3f)
			{
				_mediumGeneration++;
			}

			_mediumScattering = nextScattering;
			_mediumExtinction = density;
			_mediumAnisotropy = anisotropy;
			_fogStart = nextStart;
		}
	}

	/// <summary>Whether the active level currently has a visible volumetric medium for light shafts.</summary>
	public static bool HasActiveMedium
	{
		get
		{
			lock (SyncRoot)
			{
				return _mediumScattering.X > 1e-6f || _mediumScattering.Y > 1e-6f || _mediumScattering.Z > 1e-6f;
			}
		}
	}

	/// <summary>
	/// Computes the 32-bit bitmask of dynamic character capsules in <paramref name="capsules"/> whose
	/// bounding volume intersects the sphere <c>(lightPos, lightRange)</c>.
	/// </summary>
	public static uint ComputeLightCapsuleMask(
		Vector3 lightPos,
		float lightRange,
		ReadOnlySpan<VolumetricCapsule> capsules,
		bool isFloatingAmbient = false)
	{
		if (isFloatingAmbient || lightRange <= 1e-3f || capsules.IsEmpty)
		{
			return 0u;
		}

		int count = Math.Min(capsules.Length, MaxCapsules);
		uint mask = 0u;
		for (int c = 0; c < count; c++)
		{
			ref readonly VolumetricCapsule cap = ref capsules[c];
			float pad = lightRange + cap.Radius + MathF.Max(cap.Feather, 0.0f);
			if (PointSegmentDistanceSquared(lightPos, cap.SegA, cap.SegB) <= pad * pad)
			{
				mask |= 1u << c;
			}
		}

		return mask;
	}

	private static float PointSegmentDistanceSquared(Vector3 p, Vector3 a, Vector3 b)
	{
		Vector3 ab = b - a;
		float lenSq = ab.LengthSquared();
		if (lenSq <= 1e-6f)
		{
			return p.DistanceSquaredTo(a);
		}

		float t = Math.Clamp((p - a).Dot(ab) / lenSq, 0.0f, 1.0f);
		Vector3 closest = a + (ab * t);
		return p.DistanceSquaredTo(closest);
	}

	/// <summary>
	/// Computes the tight world-space AABB (center and size) enclosing the union of active light spheres
	/// clamped to the camera's <paramref name="maxFogDistance"/> box. Returns <c>false</c> when empty.
	/// </summary>
	public static bool ComputeTightLightBounds(
		Vector3 eye,
		float maxFogDistance,
		ReadOnlySpan<ShaftLightInput> lights,
		out Vector3 center,
		out Vector3 size)
	{
		center = Vector3.Zero;
		size = Vector3.Zero;
		if (lights.IsEmpty || maxFogDistance <= 0f)
		{
			return false;
		}

		Vector3 clampMin = eye - new Vector3(maxFogDistance, maxFogDistance, maxFogDistance);
		Vector3 clampMax = eye + new Vector3(maxFogDistance, maxFogDistance, maxFogDistance);

		var bMin = new Vector3(float.PositiveInfinity, float.PositiveInfinity, float.PositiveInfinity);
		var bMax = new Vector3(float.NegativeInfinity, float.NegativeInfinity, float.NegativeInfinity);
		bool any = false;

		for (int i = 0; i < lights.Length; i++)
		{
			ref readonly ShaftLightInput l = ref lights[i];
			if (l.StatedRange <= 1e-3f || l.Energy <= 1e-4f)
			{
				continue;
			}

			var r = new Vector3(l.StatedRange, l.StatedRange, l.StatedRange);
			Vector3 lMin = (l.Position - r).Max(clampMin);
			Vector3 lMax = (l.Position + r).Min(clampMax);
			if (lMax.X <= lMin.X || lMax.Y <= lMin.Y || lMax.Z <= lMin.Z)
			{
				continue;
			}

			bMin = bMin.Min(lMin);
			bMax = bMax.Max(lMax);
			any = true;
		}

		if (!any)
		{
			return false;
		}

		size = bMax - bMin;
		if (size.X <= 0.05f || size.Y <= 0.05f || size.Z <= 0.05f)
		{
			return false;
		}

		center = (bMin + bMax) * 0.5f;
		return true;
	}

	/// <summary>Clears the active shaft snapshot across all tiers when fog is off or no lights are in range.</summary>
	public static void HideVolume()
	{
		lock (SyncRoot)
		{
			_active = false;
			_lightCount = 0;
			_mistCount = 0;
			_capsuleCount = 0;
			_midActive = false;
			_midLightCount = 0;
			_farActive = false;
			_farLightCount = 0;
			_farMidLightCount = 0;
			_farMistCount = 0;
		}
	}

	/// <summary>Clears ONLY the Tier-1 Close volumetric shaft snapshot while keeping Mid/Far tiers active.</summary>
	public static void HideNearVolume()
	{
		lock (SyncRoot)
		{
			_active = false;
			_lightCount = 0;
			_mistCount = 0;
			_capsuleCount = 0;
		}
	}

	/// <summary>Clears only the optional Half-Res Tier-2 Mid volumetric shaft snapshot.</summary>
	public static void HideMidVolume()
	{
		lock (SyncRoot)
		{
			_midActive = false;
			_midLightCount = 0;
			_midCapsuleCount = 0;
		}
	}

	/// <summary>Clears only the Quarter-Res Tier-2/Tier-3 + mist volumetric snapshot.</summary>
	public static void HideFarVolume()
	{
		lock (SyncRoot)
		{
			_farActive = false;
			_farLightCount = 0;
			_farMidLightCount = 0;
			_farMistCount = 0;
		}
	}

	/// <summary>Publishes the Half-Res Tier-2 Mid volumetric lights together with dynamic character capsules.</summary>
	public static void UpdateMid(
		float midMaxRange,
		ReadOnlySpan<ShaftLightInput> midLights,
		ReadOnlySpan<VolumetricCapsule> capsules = default)
	{
		lock (SyncRoot)
		{
			bool hasMed = _mediumScattering.X > 1e-6f || _mediumScattering.Y > 1e-6f || _mediumScattering.Z > 1e-6f;
			if (!hasMed || midLights.IsEmpty)
			{
				_midActive = false;
				_midLightCount = 0;
				_midCapsuleCount = 0;
				return;
			}

			int count = Math.Min(midLights.Length, MaxMidLights);
			midLights.Slice(0, count).CopyTo(SnapshotMidLights);
			int cCount = Math.Min(capsules.Length, MaxCapsules);
			if (cCount > 0)
			{
				capsules.Slice(0, cCount).CopyTo(SnapshotMidCapsules);
			}
			_midLightCount = count;
			_midCapsuleCount = cCount;
			_midMaxRange = MathF.Max(midMaxRange, DefaultCloseRangeMetres);
			_midScattering = _mediumScattering;
			_midExtinction = _mediumExtinction;
			_midAnisotropy = _mediumAnisotropy;
			_midFogStart = _fogStart;
			_midActive = true;
		}
	}

	/// <summary>Copies the active Half-Res Tier-2 Mid volumetric snapshot onto the render thread.</summary>
	public static bool TrySnapshotMid(
		Span<ShaftLightInput> lightsDst,
		out int lightCount,
		Span<VolumetricCapsule> capsulesDst,
		out int capsuleCount,
		out float midMaxRange,
		out Vector3 mediumScattering,
		out float mediumExtinction,
		out float mediumAnisotropy,
		out float fogStart)
	{
		lightCount = 0;
		capsuleCount = 0;
		midMaxRange = DefaultMidRangeMetres;
		mediumScattering = Vector3.Zero;
		mediumExtinction = 0.0f;
		mediumAnisotropy = 0.65f;
		fogStart = 0.0f;

		if (Refii.Models.Engine_ClassicMaterial.Active || !Engine_LightingFrame.VolumetricFogEnabled)
		{
			return false;
		}

		lock (SyncRoot)
		{
			if (!_midActive || _midLightCount <= 0)
			{
				return false;
			}

			lightCount = Math.Min(_midLightCount, lightsDst.Length);
			SnapshotMidLights.AsSpan(0, lightCount).CopyTo(lightsDst);
			capsuleCount = Math.Min(_midCapsuleCount, capsulesDst.Length);
			if (capsuleCount > 0)
			{
				SnapshotMidCapsules.AsSpan(0, capsuleCount).CopyTo(capsulesDst);
			}
			midMaxRange = _midMaxRange;
			mediumScattering = _midScattering;
			mediumExtinction = _midExtinction;
			mediumAnisotropy = _midAnisotropy;
			fogStart = _midFogStart;
			return true;
		}
	}

	/// <summary>Publishes Quarter-Res Mid+Far static volumetric lights (backward-compatible overload without mist volumes).</summary>
	public static void UpdateFar(
		float farMaxRange,
		ReadOnlySpan<FarVolumetricLightGpu> farLights) =>
		UpdateFar(farMaxRange, farLights, ReadOnlySpan<MistVolumeSnapshot>.Empty, midLightCount: 0);

	/// <summary>
	/// Publishes Quarter-Res volumetric lights (first <paramref name="midLightCount"/> entries use Mid
	/// ray steps, remaining use Far ray steps) together with decoupled ground mist volumes.
	/// </summary>
	public static void UpdateFar(
		float farMaxRange,
		ReadOnlySpan<FarVolumetricLightGpu> farLights,
		ReadOnlySpan<MistVolumeSnapshot> mists,
		int midLightCount = 0)
	{
		lock (SyncRoot)
		{
			bool hasMed = _mediumScattering.X > 1e-6f || _mediumScattering.Y > 1e-6f || _mediumScattering.Z > 1e-6f;
			bool hasMist = !mists.IsEmpty;
			if ((!hasMed && !hasMist) || (farLights.IsEmpty && !hasMist))
			{
				_farActive = false;
				_farLightCount = 0;
				_farMidLightCount = 0;
				_farMistCount = 0;
				return;
			}

			int count = hasMed ? Math.Min(farLights.Length, MaxFarLights) : 0;
			if (count > 0)
			{
				farLights.Slice(0, count).CopyTo(SnapshotFarLights);
			}
			int mCount = Math.Min(mists.Length, MaxMistVolumes);
			for (int m = 0; m < mCount; m++)
			{
				SnapshotFarMists[m] = mists[m];
			}

			_farLightCount = count;
			_farMidLightCount = Math.Clamp(midLightCount, 0, count);
			_farMistCount = mCount;
			_farMaxRange = MathF.Max(farMaxRange, DefaultNearVolumetricRange);
			_farScattering = hasMed ? _mediumScattering : Vector3.Zero;
			_farExtinction = hasMed ? _mediumExtinction : 0.0f;
			_farAnisotropy = _mediumAnisotropy;
			_farFogStart = _fogStart;
			_farActive = true;
		}
	}

	/// <summary>Copies the active Quarter-Res volumetric light + mist snapshot onto the render thread.</summary>
	public static bool TrySnapshotFar(
		Span<FarVolumetricLightGpu> lightsDst,
		out int lightCount,
		out float farMaxRange,
		out Vector3 mediumScattering,
		out float mediumExtinction,
		out float mediumAnisotropy,
		out float fogStart) =>
		TrySnapshotFar(
			lightsDst,
			out lightCount,
			out _,
			Span<MistVolumeSnapshot>.Empty,
			out _,
			out farMaxRange,
			out mediumScattering,
			out mediumExtinction,
			out mediumAnisotropy,
			out fogStart);

	/// <summary>Copies the active Quarter-Res Mid+Far light + decoupled mist snapshot onto the render thread.</summary>
	public static bool TrySnapshotFar(
		Span<FarVolumetricLightGpu> lightsDst,
		out int lightCount,
		out int midLightCount,
		Span<MistVolumeSnapshot> mistsDst,
		out int mistCount,
		out float farMaxRange,
		out Vector3 mediumScattering,
		out float mediumExtinction,
		out float mediumAnisotropy,
		out float fogStart)
	{
		lightCount = 0;
		midLightCount = 0;
		mistCount = 0;
		farMaxRange = MaxFarVolumetricRangeMetres;
		mediumScattering = Vector3.Zero;
		mediumExtinction = 0.0f;
		mediumAnisotropy = 0.65f;
		fogStart = 0.0f;

		if (Refii.Models.Engine_ClassicMaterial.Active || !Engine_LightingFrame.VolumetricFogEnabled)
		{
			return false;
		}

		lock (SyncRoot)
		{
			if (!_farActive || (_farLightCount <= 0 && _farMistCount <= 0))
			{
				return false;
			}

			lightCount = Math.Min(_farLightCount, lightsDst.Length);
			if (lightCount > 0)
			{
				SnapshotFarLights.AsSpan(0, lightCount).CopyTo(lightsDst);
			}
			midLightCount = Math.Clamp(_farMidLightCount, 0, lightCount);
			mistCount = Math.Min(_farMistCount, mistsDst.Length);
			if (mistCount > 0)
			{
				SnapshotFarMists.AsSpan(0, mistCount).CopyTo(mistsDst);
			}
			farMaxRange = _farMaxRange;
			mediumScattering = _farScattering;
			mediumExtinction = _farExtinction;
			mediumAnisotropy = _farAnisotropy;
			fogStart = _farFogStart;
			return true;
		}
	}

	/// <summary>Backward-compatible overload for callers passing only lights.</summary>
	public static void Update(Node hostNode, Vector3 eye, ReadOnlySpan<ShaftLightInput> lights)
	{
		_ = hostNode;
		Update(eye, lights, ReadOnlySpan<MistVolumeSnapshot>.Empty, ReadOnlySpan<VolumetricCapsule>.Empty);
	}

	/// <summary>
	/// Publishes the active omni/spot light shaft records, mist volumes, and dynamic character capsules
	/// for the render thread's <see cref="Engine_PostFxEffect"/> volumetric shaft pass.
	/// </summary>
	public static void Update(
		Vector3 eye,
		ReadOnlySpan<ShaftLightInput> lights,
		ReadOnlySpan<MistVolumeSnapshot> mists,
		ReadOnlySpan<VolumetricCapsule> capsules)
	{
		lock (SyncRoot)
		{
			bool hasMed = _mediumScattering.X > 1e-6f || _mediumScattering.Y > 1e-6f || _mediumScattering.Z > 1e-6f;
			bool hasMist = !mists.IsEmpty;
			if ((!hasMed && !hasMist) || (lights.IsEmpty && !hasMist))
			{
				_active = false;
				_lightCount = 0;
				_mistCount = 0;
				_capsuleCount = 0;
				return;
			}

			int lCount = Math.Min(lights.Length, MaxShaftLights);
			ReadOnlySpan<ShaftLightInput> lSlice = lights.Slice(0, lCount);
			if (!hasMist && !ComputeTightLightBounds(eye, MaxFogRangeMetres, lSlice, out _, out _))
			{
				_active = false;
				_lightCount = 0;
				_mistCount = 0;
				_capsuleCount = 0;
				return;
			}
			if (hasMist && lCount > 0 && !ComputeTightLightBounds(eye, MaxFogRangeMetres, lSlice, out _, out _))
			{
				lCount = 0;
				lSlice = ReadOnlySpan<ShaftLightInput>.Empty;
			}

			int mCount = Math.Min(mists.Length, MaxMistVolumes);
			int cCount = Math.Min(capsules.Length, MaxCapsules);
			ReadOnlySpan<VolumetricCapsule> cSlice = capsules.Slice(0, cCount);

			for (int m = 0; m < mCount; m++)
			{
				SnapshotMists[m] = mists[m];
			}

			for (int c = 0; c < cCount; c++)
			{
				SnapshotCapsules[c] = cSlice[c];
			}

			for (int i = 0; i < lCount; i++)
			{
				ref readonly ShaftLightInput src = ref lSlice[i];
				uint mask = src.HasPrecomputedMask || src.CasterMask != 0u || cCount == 0
					? src.CasterMask
					: ComputeLightCapsuleMask(src.Position, src.StatedRange, cSlice);
				SnapshotLights[i] = src with { CasterMask = mask, HasPrecomputedMask = true };
			}

			_lightCount = lCount;
			_mistCount = mCount;
			_capsuleCount = cCount;
			_snapshotScattering = hasMed ? _mediumScattering : Vector3.Zero;
			_snapshotExtinction = hasMed ? _mediumExtinction : 0.0f;
			_snapshotAnisotropy = _mediumAnisotropy;
			_snapshotFogStart = _fogStart;
			_active = true;
		}
	}

	/// <summary>
	/// Copies the latest published volumetric shaft data on the render thread.
	/// Returns <c>false</c> when inactive or when Classic mode is active.
	/// </summary>
	public static bool TrySnapshot(
		Span<ShaftLightInput> lightsDst,
		out int lightCount,
		Span<MistVolumeSnapshot> mistsDst,
		out int mistCount,
		Span<VolumetricCapsule> capsulesDst,
		out int capsuleCount,
		out Vector3 mediumScattering,
		out float mediumExtinction,
		out float mediumAnisotropy,
		out float fogStart)
	{
		lightCount = 0;
		mistCount = 0;
		capsuleCount = 0;
		mediumScattering = Vector3.Zero;
		mediumExtinction = 0.0f;
		mediumAnisotropy = 0.65f;
		fogStart = 0.0f;

		if (Refii.Models.Engine_ClassicMaterial.Active || !Engine_LightingFrame.VolumetricFogEnabled)
		{
			return false;
		}

		lock (SyncRoot)
		{
			if (!_active || (_lightCount <= 0 && _mistCount <= 0))
			{
				return false;
			}

			lightCount = Math.Min(_lightCount, lightsDst.Length);
			mistCount = Math.Min(_mistCount, mistsDst.Length);
			capsuleCount = Math.Min(_capsuleCount, capsulesDst.Length);

			SnapshotLights.AsSpan(0, lightCount).CopyTo(lightsDst);
			SnapshotMists.AsSpan(0, mistCount).CopyTo(mistsDst);
			SnapshotCapsules.AsSpan(0, capsuleCount).CopyTo(capsulesDst);

			mediumScattering = _snapshotScattering;
			mediumExtinction = _snapshotExtinction;
			mediumAnisotropy = _snapshotAnisotropy;
			fogStart = _snapshotFogStart;
			return true;
		}
	}
}
