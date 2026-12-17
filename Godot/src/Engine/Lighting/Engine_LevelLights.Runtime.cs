using System;
using System.Collections.Generic;
using Godot;
using Refii.Gdb;
using Refii.Host;
using Refii.Level;

namespace Refii.Lighting;

public static partial class Engine_LevelLights
{

	/// <summary>Puts every placed fixture at its authored reach times <see cref="RangeScale"/>.</summary>
	public static void ApplyRangeScale()
	{
		BumpLightMetaGeneration();
		lock (FxRegistry)
		{
			foreach (Light3D node in FxRegistry)
			{
				if (!GodotObject.IsInstanceValid(node) || !node.HasMeta(AuthoredRangeMeta))
				{
					continue;
				}

				float authored = (float)node.GetMeta(AuthoredRangeMeta);
				float scaledRange = authored * RangeScale;
				if (node is OmniLight3D omni)
				{
					omni.OmniRange = scaledRange;
				}
				else if (node is SpotLight3D spot)
				{
					spot.SpotRange = scaledRange;
				}

				UpdateSoftCoreMetas(node, scaledRange);
			}
		}
	}

	public static void ComputeEffectiveLightValues(
		float rawIntensity,
		float rawRange,
		bool isIndoorLight,
		out float baseEnergy,
		out float authoredRange) =>
		ComputeEffectiveLightValuesCore(
			rawIntensity,
			rawRange,
			isIndoorLight,
			Refii.Core.Engine_Title.Active == Refii.Core.Engine_Title.Fable3,
			Engine_LightingFrame.ModernModel,
			Engine_LightingFrame.ModernModel ? Engine_LeanModern.LampReach(ModernBaseReachScale) : 1.0f,
			out baseEnergy,
			out authoredRange);

	public static void ComputeEffectiveLightValues(
		float rawIntensity,
		float rawRange,
		bool isIndoorLight,
		bool isFable3,
		bool modernModel,
		out float baseEnergy,
		out float authoredRange) =>
		ComputeEffectiveLightValuesCore(
			rawIntensity,
			rawRange,
			isIndoorLight,
			isFable3,
			modernModel,
			modernModel ? Engine_LeanModern.LampReach(ModernBaseReachScale) : 1.0f,
			out baseEnergy,
			out authoredRange);

	private static void ComputeEffectiveLightValuesCore(
		float rawIntensity,
		float rawRange,
		bool isIndoorLight,
		bool isFable3,
		bool modernModel,
		float modernBaseReach,
		out float baseEnergy,
		out float authoredRange)
	{
		bool isCaveLevel = Engine_LightingFrame.CurrentInterior;
		bool isBuildingInterior = !isCaveLevel && isIndoorLight;

		float effectiveRawIntensity = NormalizeRawIntensityForTitle(rawIntensity, isFable3, modernModel);
		float modernBaseEnergy = modernModel
			? ModernBaseEnergyScale * ComputeTitleModernEnergyMultiplier(isFable3)
			: 1.0f;
		float titleReachMul = modernModel ? ComputeTitleModernReachMultiplier(isFable3) : 1.0f;
		float energyScale = modernBaseEnergy * PlacedScale * (isBuildingInterior ? BuildingInteriorLightScale : 1.0f);
		float reachScale = modernBaseReach * titleReachMul * PlacedRange * (isBuildingInterior ? BuildingInteriorReachScale : 1.0f);

		baseEnergy = effectiveRawIntensity * energyScale;
		authoredRange = rawRange * reachScale;
	}

	/// <summary>
	/// Computes the maximum world-space ray distance for baking static shadow maps for <paramref name="item"/>,
	/// honouring the <c>placed_light_reach_scale</c> (<see cref="PlacedRange"/>),
	/// <c>building_interior_reach_scale</c> (<see cref="BuildingInteriorReachScale"/>), and
	/// <see cref="ModernBaseReachScale"/> via <see cref="ComputeEffectiveLightValues(float, float, bool, out float, out float)"/>,
	/// plus the light's flicker radius envelope and <see cref="RangeScale"/>.
	/// </summary>
	public static float ComputeMaxBakeRange(ResolvedLightInstance item)
	{
		ComputeEffectiveLightValues(
			item.Light.Intensity,
			item.Light.Range,
			isIndoorLight: false,
			out _,
			out float outdoorReach);
		ComputeEffectiveLightValues(
			item.Light.Intensity,
			item.Light.Range,
			isIndoorLight: true,
			out _,
			out float indoorReach);

		float authoredReach = MathF.Max(outdoorReach, indoorReach);
		if (!Engine_LightingFrame.ModernModel)
		{
			authoredReach *= ModernBaseReachScale;
		}
		authoredReach *= Engine_LeanModern.BakeReachLift(Engine_LightingFrame.ModernModel, ModernBaseReachScale);

		float flickerEnvelope = 1.0f + MathF.Max(0.0f, item.Light.FlickerRadiusRange);
		return authoredReach * flickerEnvelope * MathF.Max(1.0f, RangeScale);
	}

	public static void RefreshLightScales(Light3D node)
	{
		if (!GodotObject.IsInstanceValid(node) || !node.HasMeta(RawIntensityMeta))
		{
			return;
		}

		ComputeEffectiveLightValues(node, out float unscaledBaseEnergy, out float baseEnergy, out float authoredRange);
		node.SetMeta(UnscaledBaseEnergyMeta, unscaledBaseEnergy);
		node.SetMeta(BaseEnergyMeta, baseEnergy);
		node.SetMeta(AuthoredRangeMeta, authoredRange);
		MarkLightMetaDirty(node);

		float fade = Engine_LightShadowBudget.VisibilityFactorOf(node);
		node.LightEnergy = baseEnergy * fade;

		float scaledRange = authoredRange * RangeScale;
		if (node is OmniLight3D omni)
		{
			if (MathF.Abs(omni.OmniRange - scaledRange) > 1e-4f)
			{
				omni.OmniRange = scaledRange;
			}
		}
		else if (node is SpotLight3D spot)
		{
			if (MathF.Abs(spot.SpotRange - scaledRange) > 1e-4f)
			{
				spot.SpotRange = scaledRange;
			}
		}

		UpdateSoftCoreMetas(node, scaledRange);
		ApplyShadowTuning(node);

		float rawFadeDist = node.HasMeta(RawFadeDistanceMeta)
			? (float)node.GetMeta(RawFadeDistanceMeta).AsDouble()
			: 0.0f;
		float rawFadeRange = node.HasMeta(RawFadeRangeMeta)
			? (float)node.GetMeta(RawFadeRangeMeta).AsDouble()
			: 0.0f;
		ApplyDistanceFade(node, rawFadeDist, rawFadeRange);
	}

	private static void ApplyDistanceFade(Light3D node, float rawFadeDistance, float rawFadeRange)
	{
		if (!Engine_LightingFrame.ModernModel || PlacedFadeEnabled)
		{
			bool authored = rawFadeDistance > 0.0f;
			if (authored || (Engine_LightingFrame.ModernModel && PlacedFadeEnabled))
			{
				float rangePresetScale = PlacedLightRange() / 60.0f;
				float cutoff = !authored
					? PlacedLightRange()
					: (Engine_LightingFrame.ModernModel
						? rawFadeDistance * 2.0f * PlacedRange * rangePresetScale
						: rawFadeDistance);
				cutoff = Engine_LeanModern.LampFadeCutoff(cutoff, authored);
				float ramp = authored ? MathF.Max(rawFadeRange, 0.01f) : 15.0f;
				if (Engine_LightingFrame.ModernModel)
				{
					ramp = MathF.Max(ramp * 2.0f, cutoff * 0.5f);
				}

				ramp = Engine_LeanModern.LampFadeRamp(cutoff, ramp);

				node.DistanceFadeEnabled = true;
				node.DistanceFadeBegin = MathF.Max(cutoff - ramp, 0.0f);
				node.DistanceFadeLength = ramp;
				node.DistanceFadeShadow = Engine_LightingFrame.ModernModel
					? MathF.Min(cutoff, PlacedShadowRange())
					: cutoff;
				return;
			}
		}

		node.DistanceFadeEnabled = false;
	}

	public static bool IsHiddenByBakedGi(Light3D node) =>
		!Engine_LevelStaticLighting.HasActiveBakedLights &&
		Engine_LevelStaticLighting.HasActiveVolume &&
		node.HasMeta(StaticBakedMeta) &&
		node.GetMeta(StaticBakedMeta).AsBool();

	/// <summary>
	/// Shows or hides runtime <see cref="Light3D"/> nodes covered 100% by baked static GI (<c>.lgi</c>)
	/// when baked GI activates or is cleared/disabled.
	/// </summary>
	public static void ApplyBakedGiLightVisibility(bool bakedGiActive)
	{
		var snapshot = new List<Light3D>();
		SnapshotLights(snapshot);
		bool changed = false;
		foreach (Light3D node in snapshot)
		{
			if (!node.HasMeta(StaticBakedMeta) || !node.GetMeta(StaticBakedMeta).AsBool())
			{
				continue;
			}

			bool runtimeActive = !node.HasMeta(RuntimeActiveMeta) || node.GetMeta(RuntimeActiveMeta).AsBool();
			bool desiredVisible = runtimeActive && !bakedGiActive;
			if (!Refii.Core.Engine_CullingAudit.IsNodeFrozenHidden(node.GetInstanceId()) &&
			    node.Visible != desiredVisible)
			{
				node.Visible = desiredVisible;
				changed = true;
			}
			if (bakedGiActive && node.ShadowEnabled)
			{
				node.ShadowEnabled = false;
				node.ShadowOpacity = 0.0f;
			}
		}

		if (changed)
		{
			BumpLightMetaGeneration();
		}
	}

	public static void RefreshAllLightScales()
	{
		Engine_LightZones.RefreshMasks();
		ApplyBakedGiLightVisibility(Engine_LevelStaticLighting.HasActiveVolume);
		var snapshot = new List<Light3D>();
		SnapshotLights(snapshot);
		foreach (Light3D node in snapshot)
		{
			RefreshLightScales(node);
		}

		lock (FxRegistry)
		{
			_fxLightCacheFrame = ulong.MaxValue;
			_outdoorRatioCacheFrame = ulong.MaxValue;
		}

		Engine_LightFlicker.RefreshAllBaseValues();
		Engine_LightTable.Refresh();
	}

	private static StringName? _syntheticFlameMetaName;
	private static StringName? _runtimeActiveMetaName;
	private static StringName SyntheticFlameMetaName => _syntheticFlameMetaName ??= new StringName(SyntheticFlameMeta);
	private static StringName RuntimeActiveMetaName => _runtimeActiveMetaName ??= new StringName(RuntimeActiveMeta);
	private static ulong _outdoorRatioCacheFrame = ulong.MaxValue;
	private static float _cachedOutdoorRatio;

	/// <summary>
	/// Returns the fraction [0, 1] of placed outdoor non-flame fixtures that are currently active
	/// according to the guest, so baked Night GI tracks dusk/overcast lamp activation accurately.
	/// </summary>
	public static float ComputeLiveOutdoorLightRatio()
	{
		if (Refii.Core.Engine_AppRoot.IsTestHost)
		{
			return 0f;
		}

		ulong frame = Engine.GetProcessFrames();
		lock (FxRegistry)
		{
			if (_outdoorRatioCacheFrame != ulong.MaxValue && frame - _outdoorRatioCacheFrame < 8)
			{
				return _cachedOutdoorRatio;
			}

			int totalOutdoor = 0;
			int activeOutdoor = 0;
			for (int i = 0; i < FxRegistry.Count; i++)
			{
				Light3D node = FxRegistry[i];
				if (!GodotObject.IsInstanceValid(node) || !Engine_LightZones.IsOutdoorLight(node))
				{
					continue;
				}

				if (node.HasMeta(SyntheticFlameMetaName) && node.GetMeta(SyntheticFlameMetaName).AsBool())
				{
					continue;
				}

				totalOutdoor++;
				bool active = !node.HasMeta(RuntimeActiveMetaName) || node.GetMeta(RuntimeActiveMetaName).AsBool();
				if (active)
				{
					activeOutdoor++;
				}
			}

			_cachedOutdoorRatio = totalOutdoor > 0 ? (float)activeOutdoor / totalOutdoor : 0f;
			_outdoorRatioCacheFrame = frame;
			return _cachedOutdoorRatio;
		}
	}

	/// <summary>Sum of nearby placed lights at a WORLD position, linear falloff, into `lit`.</summary>
	public static void AddLightsAt(Vector3 world, float[] lit)
	{
		ulong frame = Refii.Core.Engine_AppRoot.IsTestHost ? ulong.MaxValue : Engine.GetProcessFrames();
		lock (FxRegistry)
		{
			if (frame == ulong.MaxValue || _fxLightCacheFrame == ulong.MaxValue || frame - _fxLightCacheFrame >= 4)
			{
				if (FxRegistry.Count > _fxLightSamples.Length)
				{
					_fxLightSamples = new FxLightSample[Math.Max(FxRegistry.Count, _fxLightSamples.Length * 2)];
				}

				int count = 0;
				for (int i = FxRegistry.Count - 1; i >= 0; i--)
				{
					Light3D node = FxRegistry[i];
					if (!GodotObject.IsInstanceValid(node))
					{
						FxRegistry.RemoveAt(i);
						LightRegistryGeneration++;
						continue;
					}

					if (!Engine_LightTable.TryGetCachedLightSample(node, out Vector3 pos, out float range))
					{
						if (!node.IsInsideTree())
						{
							FxRegistry.RemoveAt(i);
							LightRegistryGeneration++;
							continue;
						}

						range = node is SpotLight3D spot ? spot.SpotRange
							: node is OmniLight3D omni ? omni.OmniRange : 0f;
						if (range <= 0f)
						{
							continue;
						}

						// A flickering light's node holds its envelope; its falloff is the stated radius.
						range = Engine_LightTable.StatedRangeOf(node, range);
						pos = node.GlobalPosition;
					}

					float energy = node.LightEnergy;
					if (range <= 0f || energy <= 0f)
					{
						continue;
					}

					Color c = Engine_LightColour.Linear(node);
					float softCore = SurfaceSoftCoreOf(node);
					_fxLightSamples[count++] = new FxLightSample(
						pos,
						range,
						range * range,
						softCore,
						new Vector3(c.R * energy, c.G * energy, c.B * energy));
				}

				_fxLightCacheCount = count;
				_fxLightCacheFrame = frame;
			}

			for (int i = 0; i < _fxLightCacheCount; i++)
			{
				ref readonly FxLightSample s = ref _fxLightSamples[i];
				float dx = s.Position.X - world.X;
				float dy = s.Position.Y - world.Y;
				float dz = s.Position.Z - world.Z;
				float d2 = dx * dx + dy * dy + dz * dz;
				if (d2 >= s.RangeSq)
				{
					continue;
				}

				float r2 = Math.Clamp(d2 / s.RangeSq, 0f, 1f);
				float r4 = r2 * r2;
				float oneMinusR4 = 1f - r4;
				float window = oneMinusR4 * oneMinusR4;
				float atten = s.SurfaceSoftCore > 0f
					? window * (FloatingSurfaceCoreGain / MathF.Sqrt(d2 + (s.SurfaceSoftCore * s.SurfaceSoftCore)))
					: Math.Min(window / MathF.Max(MathF.Sqrt(d2), 1f), 1f);
				if (atten <= 0f)
				{
					continue;
				}

				lit[0] += s.ColorTimesEnergy.X * atten;
				lit[1] += s.ColorTimesEnergy.Y * atten;
				lit[2] += s.ColorTimesEnergy.Z * atten;
			}
		}
	}

	/// <summary>
	/// Computes the surface and volumetric soft-core radii for a placed light. Pure helper for headless tests.
	/// Physical fixtures (<paramref name="isFloatingAmbient"/> == false) always return 0.
	/// </summary>
	public static void ComputeSoftCoreRadii(
		float effectiveRange,
		bool isSpot,
		bool isFloatingAmbient,
		float softnessScale,
		out float surfaceSoftCore,
		out float volumetricSoftCore)
	{
		if (!isFloatingAmbient || !Engine_LightingFrame.ModernModel || effectiveRange <= 0.05f || softnessScale <= 1e-4f)
		{
			surfaceSoftCore = 0.0f;
			volumetricSoftCore = 0.0f;
			return;
		}

		float maxAllowed = effectiveRange * 0.80f;
		if (isSpot)
		{
			volumetricSoftCore = MathF.Min(Math.Clamp(effectiveRange * FloatingSpotCoreFraction, 1.5f, 6.5f) * softnessScale, maxAllowed);
			surfaceSoftCore = MathF.Min(Math.Clamp(effectiveRange * (FloatingSpotCoreFraction * 0.75f), 1.2f, 5.0f) * softnessScale, maxAllowed);
		}
		else
		{
			volumetricSoftCore = MathF.Min(Math.Clamp(effectiveRange * FloatingVolumetricCoreFraction, 2.2f, 10.0f) * softnessScale, maxAllowed);
			surfaceSoftCore = MathF.Min(Math.Clamp(effectiveRange * FloatingSurfaceCoreFraction, 1.6f, 7.5f) * softnessScale, maxAllowed);
		}
	}

	private static void UpdateSoftCoreMetas(Light3D node, float effectiveRange)
	{
		ComputeSoftCoreRadii(
			effectiveRange,
			node is SpotLight3D,
			IsFloatingAmbient(node),
			FloatingLightSoftness,
			out float surfaceSoftCore,
			out float volumetricSoftCore);
		node.SetMeta(SurfaceSoftCoreMeta, surfaceSoftCore);
		node.SetMeta(VolumetricSoftCoreMeta, volumetricSoftCore);
	}

	/// <summary>
	/// The remaster's `placed_light_range`: a multiplier on every fixture's authored reach. The
	/// shipped torches light 5–6 m with a linear falloff, balanced for a 360 whose vertex bakes
	/// carried the glow between them; those bakes decode to ~0.016 here, so a cave floor between
	/// two braziers was black. 1.0 is the shipped data; the falloff shape is untouched.
	/// </summary>
	public static float PlacedRange
	{
		get
		{
			if (_placedRange is null)
			{
				try
				{
					float configured = Refii.Core.Engine_RefiiConfig.Float(
						Refii.Core.Engine_RefiiConfig.Read(out _), "placed_light_reach_scale", 1.0f);
					_placedRange = Math.Clamp(configured, 0.25f, 4.0f);
				}
				catch (Exception)
				{
					_placedRange = 1.0f;
				}
			}

			return _placedRange.Value;
		}
	}

	/// <summary>
	/// Drains sparse light state change events published by guest hooks (Modern mode only).
	/// Zero native calls when guest is not running or Modern mode is inactive.
	/// </summary>
	public static void PumpRuntimeLightStates()
	{
		if (Refii.Core.Engine_RendererMode.ClassicActive || RuntimeLightsByRecord.Count == 0)
		{
			return;
		}

		int drained;
		while ((drained = HostBridge.DrainLightStateChanges(LightDrainBuffer)) > 0)
		{
			for (int i = 0; i < drained; i++)
			{
				ApplyLightStateChange(in LightDrainBuffer[i]);
			}
			if (drained < LightDrainBuffer.Length)
			{
				break;
			}
		}
	}

	/// <summary>
	/// Applies one guest light state change to matching placed Godot <see cref="Light3D"/> node(s),
	/// handling clustered point lights and Freeze View locks safely.
	/// </summary>
	public static bool ApplyLightStateChange(in HostBridge.LightStateChangeEvent ev)
	{
		if (ev.RecordHash == 0u)
		{
			return false;
		}

		// Sync visible host-owned level FX (e.g. Bowerstone oil lamps / market stalls at dusk/dawn)
		// alongside their Light3D state without touching zero-draw-distance suppressed fixtures.
		Refii.Level.Engine_LevelFx.SetRecordLightActive(ev.RecordHash, ev.Active != 0);

		if (!RuntimeLightsByRecord.TryGetValue(ev.RecordHash, out List<RuntimeLightTarget>? targets))
		{
			return false;
		}

		bool reqActive = ev.Active != 0;
		bool hasColor = (ev.Flags & HostBridge.LightStateChangeEvent.HasColorFlag) != 0;
		bool hasRadius = (ev.Flags & HostBridge.LightStateChangeEvent.HasRadiusFlag) != 0 &&
		                 float.IsFinite(ev.Radius) && ev.Radius > 0.01f;
		bool anyApplied = false;
		bool metaChanged = false;

		for (int i = targets.Count - 1; i >= 0; i--)
		{
			RuntimeLightTarget target = targets[i];
			Light3D node = target.Node;
			if (!GodotObject.IsInstanceValid(node))
			{
				targets.RemoveAt(i);
				continue;
			}

			bool effectiveActive = reqActive;
			if (target.Cluster is { } cluster)
			{
				effectiveActive = cluster.SetMemberActive(target.MemberRecordHash, reqActive);
			}

			bool prevActive = !node.HasMeta(RuntimeActiveMeta) || node.GetMeta(RuntimeActiveMeta).AsBool();
			if (prevActive != effectiveActive)
			{
				node.SetMeta(RuntimeActiveMeta, effectiveActive);
				metaChanged = true;
			}

			if (!Refii.Core.Engine_CullingAudit.IsNodeFrozenHidden(node.GetInstanceId()))
			{
				bool desiredVisible = effectiveActive && !IsHiddenByBakedGi(node);
				if (node.Visible != desiredVisible)
				{
					node.Visible = desiredVisible;
				}
				if (!desiredVisible && node.ShadowEnabled)
				{
					node.ShadowEnabled = false;
					node.ShadowOpacity = 0.0f;
				}
			}

			if (hasColor)
			{
				Engine_LightColour.Apply(node, new Color(ev.ColorR, ev.ColorG, ev.ColorB));
			}

			if (hasRadius)
			{
				node.SetMeta(RawRangeMeta, ev.Radius);
				ComputeEffectiveLightValues(node, out float newEnergy, out float newAuthoredRange);
				float scaled = newAuthoredRange * RangeScale;
				if (node is OmniLight3D omni)
				{
					omni.OmniRange = scaled;
				}
				else if (node is SpotLight3D spot)
				{
					spot.SpotRange = scaled;
				}
				Engine_LightTable.SetStatedRange(node, scaled);
				UpdateSoftCoreMetas(node, scaled);
				node.LightEnergy = newEnergy;
				metaChanged = true;
			}

			anyApplied = true;
		}

		if (targets.Count == 0)
		{
			RuntimeLightsByRecord.Remove(ev.RecordHash);
		}
		if (metaChanged)
		{
			for (int i = 0; i < targets.Count; i++)
			{
				MarkLightMetaDirty(targets[i].Node);
			}
		}
		return anyApplied;
	}

	/// <summary>
	/// What a placed light draws into its shadow map: all static walls, floors, ceilings and rigid
	/// props (<see cref="StaticCasterMask"/>, or <see cref="Engine_LightZones.IndoorMask"/> alone
	/// for indoor building lights in outdoor levels so they never cull/draw outdoor street geometry)
	/// when <paramref name="includeStaticWorld"/> is true, plus dynamic moving character proxies
	/// (<see cref="EntityCasterLayerMask"/>) when <paramref name="includeDynamicEntities"/> is true.
	/// Never includes lamp-host layers so lights never cast shadows on themselves.
	/// </summary>
	public static uint CasterMaskOf(
		bool includeDynamicEntities = true,
		bool isIndoorLight = false,
		bool includeStaticWorld = true,
		bool isOutdoorLight = false)
	{
		uint mask = 0u;
		if (includeStaticWorld)
		{
			mask |= (isIndoorLight && !Engine_LightingFrame.CurrentInterior)
				? Engine_LightZones.IndoorMask
				: StaticCasterMask;
		}

		if (includeDynamicEntities)
		{
			if (isIndoorLight && !Engine_LightingFrame.CurrentInterior)
			{
				mask |= IndoorEntityCasterMask;
			}
			else if (isOutdoorLight && !Engine_LightingFrame.CurrentInterior)
			{
				mask |= EntityCasterLayerMask;
			}
			else
			{
				mask |= EntityCasterLayerMask | IndoorEntityCasterMask;
			}
		}

		return Refii.Level.Engine_ReflectionLayer.CasterMask(mask);
	}

}
