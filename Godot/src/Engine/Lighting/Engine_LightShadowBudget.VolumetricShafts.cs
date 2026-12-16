using System;
using System.Collections.Generic;
using Godot;

namespace Refii.Lighting;

public partial class Engine_LightShadowBudget
{

	public override void _Process(double delta)
	{
		if (Refii.Core.Engine_RendererMode.ClassicActive)
		{
			return;
		}

		using var _framePhase = Refii.Core.Engine_FramePhases.Measure("lightshadowbudget");

		// One node does a frame's work; the others mounted by other regions walk the same registry.
		ulong frame = Engine.GetProcessFrames();
		if (_passFrame == frame)
		{
			return;
		}

		_passFrame = frame;

		// The light table refreshes every frame, once across however many regions carry a budget node: a
		// flickering torch's range moves every frame and the shader reads it from here.
		if (_tableFrame != frame)
		{
			_tableFrame = frame;
			using (Refii.Core.Engine_FramePhases.Measure("budget.table"))
			{
				Engine_LightTable.Refresh();
			}
		}

		using (Refii.Core.Engine_FramePhases.Measure("budget.fade"))
		{
			Fade((float)delta);
		}

		if (Refii.Core.Engine_CullingAudit.FreezeFreeCamActive)
		{
			return;
		}

		// The world's primary camera: the window's under one view, the first split view's under
		// two; player two's is Engine_Views.Second.
		Camera3D? camera = Refii.Core.Engine_Views.Primary(GetViewport()?.GetCamera3D());

		_since += delta;
		if (camera is null)
		{
			return;
		}

		int views = 0;
		foreach (Camera3D view in Refii.Core.Engine_Views.Cameras(camera))
		{
			if (views < _views.Length)
			{
				_views[views++] = view;
			}
		}

		bool cameraMovedOrTurned = views != _viewsLast;
		if (!cameraMovedOrTurned)
		{
			for (int v = 0; v < views; v++)
			{
				Vector3 pos = _views[v].GlobalPosition;
				Vector3 dir = -_views[v].GlobalBasis.Z;
				if (pos.DistanceSquaredTo(_lastCameraPos[v]) > CameraMoveDistanceSqThreshold ||
					dir.Dot(_lastCameraDir[v]) < CameraTurnCosineThreshold)
				{
					cameraMovedOrTurned = true;
					break;
				}
			}
		}

		if (!cameraMovedOrTurned && _since < Interval)
		{
			if (Engine_LevelStaticLighting.HasActiveBakedLights)
			{
				StepCoupledFadesAndSyncTable((float)delta);
			}
			UpdateVolumetricLightShafts(camera, reuseRanking: true);
			return;
		}

		_since = 0;

		for (int v = views; v < _views.Length; v++)
		{
			_lastCameraPos[v] = new Vector3(float.MaxValue, float.MaxValue, float.MaxValue);
		}

		// A view that went away takes its hold clocks with it, so it never keeps another's lights.
		if (views < _viewsLast)
		{
			for (int i = 0; i < _count; i++)
			{
				_fixtures[i].LightSeen1 = 0;
				_fixtures[i].ShadowSeen1 = 0;
			}
		}

		_viewsLast = views;

		for (int v = 0; v < views; v++)
		{
			_lastCameraPos[v] = _views[v].GlobalPosition;
			_lastCameraDir[v] = -_views[v].GlobalBasis.Z;
		}

		using (Refii.Core.Engine_FramePhases.Measure("budget.rank"))
		{
			Engine_LevelLights.SnapshotLights(_lights);
			if (_lights.Count == 0)
			{
				for (int i = 0; i < _count; i++)
				{
					if (_fixtures[i].VisibilitySlot >= 0)
					{
						Refii.Core.Engine_VisibilityOracle.Unregister(_fixtures[i].VisibilitySlot);
						_fixtures[i].VisibilitySlot = -1;
					}
					if (_fixtures[i].VolumetricSlot >= 0)
					{
						Refii.Core.Engine_VisibilityOracle.Unregister(_fixtures[i].VolumetricSlot);
						_fixtures[i].VolumetricSlot = -1;
					}
				}

				_count = 0;
				_index.Clear();
				Engine_VolumetricLightShafts.HideVolume();
				return;
			}

			SyncFixtures();
			Rank(views);
		}

		using (Refii.Core.Engine_FramePhases.Measure("budget.apply"))
		{
			Apply();
			UpdateVolumetricLightShafts(camera, reuseRanking: false);
		}
	}

	/// <summary>
	/// Normalizes volumetric shaft light energy against surface-albedo Modern intensity calibration
	/// (<c>ModernBaseEnergyScale</c> and <c>ComputeTitleModernEnergyMultiplier</c>) so volumetric light
	/// shafts stay crisp at <c>1.0x</c> across both Fable 2 and Fable 3 without requiring manual 0.5x scaling.
	/// </summary>
	public static float ComputeVolumetricEnergyNormalization(bool modernModel, bool isFable3) =>
		modernModel
			? 2.0f / MathF.Max(
				Engine_LevelLights.ModernBaseEnergyScale * Engine_LevelLights.ComputeTitleModernEnergyMultiplier(isFable3),
				1e-4f)
			: 1.0f;

	private void UpdateVolumetricLightShafts(Camera3D camera, bool reuseRanking)
	{
		if (Refii.Core.Engine_CullingAudit.FreezeFreeCamActive)
		{
			return;
		}
		bool hasMist = (Refii.Level.Engine_ModernMist.Instance?.Drawn ?? 0) > 0;
		if (!Engine_VolumetricLightShafts.HasActiveMedium && !hasMist)
		{
			_cachedShaftValid = false;
			Engine_VolumetricLightShafts.HideVolume();
			return;
		}

		if (!LightsEnabled || _count == 0)
		{
			_cachedShaftValid = false;
			Engine_VolumetricLightShafts.HideVolume();
			return;
		}

		Vector3 eye = camera.GlobalPosition;
		Camera3D? secondCam = Refii.Core.Engine_Views.Split ? Refii.Core.Engine_Views.Second : null;
		bool hasSecond = secondCam is not null && GodotObject.IsInstanceValid(secondCam);
		Vector3 secondEye = hasSecond ? secondCam!.GlobalPosition : eye;
		uint heroZone = ZoneOfView(0);
		uint secondZone = hasSecond ? ZoneOfView(1) : heroZone;
		bool interior = Engine_LightingFrame.CurrentInterior;
		bool viewerIndoors = interior || Engine_LightZones.IsIndoors(heroZone);
		bool secondViewerIndoors = interior || Engine_LightZones.IsIndoors(secondZone);
		float volNorm = ComputeVolumetricEnergyNormalization(
			Engine_LightingFrame.ModernModel,
			Refii.Core.Engine_Title.Active == Refii.Core.Engine_Title.Fable3);

		int maxShafts = Engine_VolumetricLightShafts.EffectiveMaxActiveShaftLights(
			Engine_LevelLighting.SunShadowMap,
			Engine_VolumetricLightShafts.ConfiguredShaftLimit);
		if (maxShafts <= 0)
		{
			_cachedShaftValid = false;
			ActiveVolumetricShafts = 0;
			ActiveNearShaftCount = 0;
			ActiveFarShaftCount = 0;
			HiZCulledVolumetricShafts = 0;
			Engine_VolumetricLightShafts.HideVolume();
			return;
		}

		int metaGen = Engine_LevelLights.LightMetaGeneration;
		int zoneGen = Engine_LightZones.Generation;
		int mediumGen = Engine_VolumetricLightShafts.MediumGeneration;
		int atlasGen = Engine_LevelShadowMaps.AtlasGeneration;

		int mistCount = 0;
		int capsuleCount = 0;
		ReadOnlySpan<Engine_VolumetricLightShafts.VolumetricCapsule> capsuleSpan = default;

		float fogRangeCap = MaxLightDistance > 0f
			? MathF.Min(Engine_VolumetricLightShafts.MaxFogRangeMetres, MaxLightDistance)
			: Engine_VolumetricLightShafts.MaxFogRangeMetres;
		bool farEnabled = Engine_LevelStaticLighting.HasActiveBakedLights &&
			VolumetricFarShaftLimit > 0 &&
			!Refii.Core.Engine_Platform.IsMobileRenderer &&
			Engine_LevelStaticLighting.Current is not null;
		float nearRange = farEnabled
			? MathF.Min(Engine_VolumetricLightShafts.DefaultNearVolumetricRange, fogRangeCap)
			: fogRangeCap;
		float farRange = farEnabled
			? MathF.Min(MaxBakedLightDistance, Engine_VolumetricLightShafts.MaxFarVolumetricRangeMetres)
			: 0.0f;

		if (reuseRanking &&
			_cachedShaftValid &&
			_cachedShaftMax == maxShafts &&
			_cachedShaftFixtureCount == _count &&
			_cachedShaftMetaGen == metaGen &&
			_cachedShaftZoneGen == zoneGen &&
			_shaftMediumGen == mediumGen &&
			_shaftAtlasGen == atlasGen &&
			_cachedShaftInterior == interior &&
			_cachedShaftHeroZone == heroZone)
		{
			if (_cachedShaftCount == 0)
			{
				ActiveVolumetricShafts = 0;
				HiZCulledVolumetricShafts = 0;
				Engine_VolumetricLightShafts.HideVolume();
				return;
			}

			mistCount = Refii.Level.Engine_ModernMist.Instance?.SnapshotVolumes(_mistInputs) ?? 0;
			capsuleCount = Refii.Game.GameEntities.SnapshotVolumetricCasters(
				eye, Engine_VolumetricLightShafts.MaxFogRangeMetres, _capsuleInputs);
			capsuleSpan = _capsuleInputs.AsSpan(0, capsuleCount);

			int fastOut = 0;
			int fastHiZCulled = 0;
			bool cacheStale = false;
			for (int s = 0; s < _cachedShaftCount; s++)
			{
				int fi = _cachedShaftFixtures[s];
				if ((uint)fi >= (uint)_count)
				{
					cacheStale = true;
					break;
				}

				ref Fixture f = ref _fixtures[fi];
				f.ShaftActive = false;
				if (!GodotObject.IsInstanceValid(f.Node) || !f.InTree || !f.GuestActive ||
					f.UnscaledBaseEnergy <= 0.0001f || f.VolumetricFogScale <= 0.0f ||
					Refii.Core.Engine_CullingAudit.IsNodeFrozenHidden(f.Node.GetInstanceId()))
				{
					cacheStale = true;
					break;
				}

				Refii.Core.Engine_VisibilityOracle.VisibilityTier volTier = f.VolumetricSlot >= 0
					? Refii.Core.Engine_VisibilityOracle.Query(f.VolumetricSlot)
					: (f.VisibilitySlot >= 0
						? Refii.Core.Engine_VisibilityOracle.Query(f.VisibilitySlot)
						: Refii.Core.Engine_VisibilityOracle.VisibilityTier.VisibleNear);
				if (volTier == Refii.Core.Engine_VisibilityOracle.VisibilityTier.Occluded ||
					IsFixtureOccludedByOracle(f.VisibilitySlot))
				{
					fastHiZCulled++;
					continue;
				}

				if (volTier is Refii.Core.Engine_VisibilityOracle.VisibilityTier.FrustumCulled
					or Refii.Core.Engine_VisibilityOracle.VisibilityTier.VisibleFar)
				{
					continue;
				}

				float dist = eye.DistanceTo(f.At);
				if (hasSecond)
				{
					dist = MathF.Min(dist, secondEye.DistanceTo(f.At));
				}
				float maxDist = nearRange + f.Range;
				float distFade = Mathf.Clamp((maxDist - dist) / 8.0f, 0.0f, 1.0f);
				float nearW = 1.0f;
				if (farEnabled)
				{
					Engine_VolumetricLightShafts.ComputeTierCrossfadeWeights(
						dist, nearRange, Engine_VolumetricLightShafts.TierCrossfadeBandMetres, out nearW, out _);
					distFade = nearW;
				}
				float liveEnergy = ResolveShaftLiveEnergy(in f, distFade, volNorm);
				if (liveEnergy <= 0.0001f)
				{
					continue;
				}

				Engine_LightTable.TryGetLightShaftData(f.Node, f.Range, out float statedRange, out Vector4 atlasRect);
				bool indoorFromOutside = !interior && !viewerIndoors && f.IndoorBit;
				if (indoorFromOutside && atlasRect.Z <= 0.0f)
				{
					continue;
				}

				uint casterMask = capsuleCount > 0
					? Engine_VolumetricLightShafts.ComputeLightCapsuleMask(f.At, statedRange, capsuleSpan, f.FloatingAmbient)
					: 0u;

				f.ShaftActive = true;
				_shaftInputs[fastOut++] = new Engine_VolumetricLightShafts.ShaftLightInput(
					Position: f.At,
					StatedRange: statedRange,
					NodeRange: f.Range,
					LinearColor: f.LinearColor,
					Energy: liveEnergy,
					FogEnergyScale: f.VolumetricFogScale,
					AtlasRect: atlasRect,
					IndoorFromOutside: indoorFromOutside,
					SpotDir: f.SpotDir,
					SpotCosHalfAngle: f.SpotCosHalfAngle,
					CasterMask: casterMask,
					SoftCoreRadius: f.VolumetricSoftCore,
					HasPrecomputedMask: true);
			}

			if (!cacheStale)
			{
				ActiveVolumetricShafts = fastOut;
				HiZCulledVolumetricShafts = fastHiZCulled;
				if (fastOut == 0)
				{
					Engine_VolumetricLightShafts.HideVolume();
					return;
				}

				Engine_VolumetricLightShafts.Update(
					eye,
					_shaftInputs.AsSpan(0, fastOut),
					_mistInputs.AsSpan(0, mistCount),
					capsuleSpan);
				return;
			}
		}

		if (Refii.Core.Engine_VisibilityOracle.ViewCount == 0)
		{
			Refii.Core.Engine_VisibilityOracle.BeginFrame(0, camera);
		}

		int candidateCount = 0;
		int farCandidateCount = 0;
		int hiZCulled = 0;
		StaticLightingContainer? activeBaked = Engine_LevelStaticLighting.Current;
		for (int i = 0; i < _count; i++)
		{
			ref Fixture f = ref _fixtures[i];
			bool wasShaftActive = f.ShaftActive;
			f.ShaftActive = false;

			if (!f.InTree || !f.GuestActive || f.UnscaledBaseEnergy <= 0.0001f || f.VolumetricFogScale <= 0.0f ||
				Refii.Core.Engine_CullingAudit.IsNodeFrozenHidden(f.Node.GetInstanceId()))
			{
				continue;
			}

			Refii.Core.Engine_VisibilityOracle.VisibilityTier volTier = f.VolumetricSlot >= 0
				? Refii.Core.Engine_VisibilityOracle.Query(f.VolumetricSlot)
				: (f.VisibilitySlot >= 0
					? Refii.Core.Engine_VisibilityOracle.Query(f.VisibilitySlot)
					: Refii.Core.Engine_VisibilityOracle.VisibilityTier.VisibleNear);
			if (volTier == Refii.Core.Engine_VisibilityOracle.VisibilityTier.Occluded ||
				IsFixtureOccludedByOracle(f.VisibilitySlot))
			{
				hiZCulled++;
				continue;
			}

			if (volTier == Refii.Core.Engine_VisibilityOracle.VisibilityTier.FrustumCulled)
			{
				continue;
			}

			bool isIndoorLight = f.IndoorBit;
			bool culledView0 = ShouldCullForBuildingZone(viewerIndoors, interior, isIndoorLight, f.Zone, heroZone);
			bool culledView1 = !hasSecond || ShouldCullForBuildingZone(secondViewerIndoors, interior, isIndoorLight, f.Zone, secondZone);
			if (culledView0 && culledView1)
			{
				continue;
			}

			float dist0 = eye.DistanceTo(f.At);
			float dist1 = hasSecond ? secondEye.DistanceTo(f.At) : float.MaxValue;
			bool useSecondEye = hasSecond && !culledView1 && (culledView0 || dist1 < dist0);
			float dist = useSecondEye ? dist1 : dist0;
			Vector3 scoreEye = useSecondEye ? secondEye : eye;

			float maxDist = nearRange + f.Range;
			bool eligibleNear = dist <= maxDist && volTier != Refii.Core.Engine_VisibilityOracle.VisibilityTier.VisibleFar;
			if (eligibleNear)
			{
				float distFade = Mathf.Clamp((maxDist - dist) / 8.0f, 0.0f, 1.0f);
				if (farEnabled)
				{
					Engine_VolumetricLightShafts.ComputeTierCrossfadeWeights(
						dist, nearRange, Engine_VolumetricLightShafts.TierCrossfadeBandMetres, out distFade, out _);
				}

				if (distFade > 0.001f)
				{
					float score = Engine_VolumetricLightShafts.ScoreCandidateLight(
						scoreEye,
						f.At,
						f.Range,
						f.LinearColor,
						f.UnscaledBaseEnergy * distFade,
						f.VolumetricFogScale,
						wasShaftActive);
					if (score > 0.0f && candidateCount < _shaftCandidates.Length)
					{
						_shaftCandidates[candidateCount++] = new Candidate { Fixture = i, Key = -score };
					}
				}
			}

			if (farEnabled && f.BakedSlot >= 0 && f.LightKey != 0UL &&
				dist > nearRange - Engine_VolumetricLightShafts.TierCrossfadeBandMetres &&
				dist <= farRange + f.Range)
			{
				Engine_VolumetricLightShafts.ComputeTierCrossfadeWeights(
					dist, nearRange, Engine_VolumetricLightShafts.TierCrossfadeBandMetres, out _, out float farW);
				if (farW > 0.001f)
				{
					bool openAir = activeBaked is null ||
						!activeBaked.TryGetVolumetricMeta(f.LightKey, out BakedLightVolumetricMeta meta) ||
						meta.OpenAirFraction >= Engine_VolumetricLightShafts.MinOpenAirFraction;
					if (openAir && Engine_LightTable.TryGetAtlasRect(f.Node, out Vector4 farAtlas) && farAtlas.Z > 0.0f)
					{
						float farFade = Mathf.Clamp((farRange + f.Range - dist) / 12.0f, 0.0f, 1.0f);
						float farScore = Engine_VolumetricLightShafts.ScoreCandidateLight(
							scoreEye,
							f.At,
							f.Range,
							f.LinearColor,
							f.UnscaledBaseEnergy * farW * farFade,
							f.VolumetricFogScale,
							wasActive: false);
						if (farScore > 0.0f && farCandidateCount < _farShaftCandidates.Length)
						{
							_farShaftCandidates[farCandidateCount++] = new Candidate { Fixture = i, Key = -farScore };
						}
					}
				}
			}
		}

		_shaftMediumGen = mediumGen;
		_shaftAtlasGen = atlasGen;
		_cachedShaftMax = maxShafts;
		_cachedShaftFixtureCount = _count;
		_cachedShaftMetaGen = metaGen;
		_cachedShaftZoneGen = zoneGen;
		_cachedShaftInterior = interior;
		_cachedShaftHeroZone = heroZone;

		int farOut = 0;
		if (farCandidateCount > 0 && farEnabled)
		{
			if (farCandidateCount > 1)
			{
				Array.Sort(_farShaftCandidates, 0, farCandidateCount, CandidateOrder.Instance);
			}

			int maxFar = Math.Min(VolumetricFarShaftLimit, Engine_VolumetricLightShafts.MaxFarLights);
			for (int c = 0; c < farCandidateCount && farOut < maxFar; c++)
			{
				int fi = _farShaftCandidates[c].Fixture;
				ref Fixture f = ref _fixtures[fi];
				if (!GodotObject.IsInstanceValid(f.Node))
				{
					continue;
				}

				float dist = eye.DistanceTo(f.At);
				if (hasSecond)
				{
					dist = MathF.Min(dist, secondEye.DistanceTo(f.At));
				}

				Engine_VolumetricLightShafts.ComputeTierCrossfadeWeights(
					dist, nearRange, Engine_VolumetricLightShafts.TierCrossfadeBandMetres, out _, out float farW);
				float farFade = Mathf.Clamp((farRange + f.Range - dist) / 12.0f, 0.0f, 1.0f);
				float flicker = Engine_LightFlicker.GetFlickerFactor(f.Node);
				float farEnergy = f.UnscaledBaseEnergy * flicker * farW * farFade * volNorm;
				if (farEnergy <= 1e-4f)
				{
					continue;
				}

				Engine_LightTable.TryGetLightShaftData(f.Node, f.Range, out float statedRange, out Vector4 atlasRect);
				if (atlasRect.Z <= 0.0f)
				{
					continue;
				}

				_farShaftInputs[farOut++] = new Engine_VolumetricLightShafts.FarVolumetricLightGpu(
					Position: f.At,
					NodeRange: f.Range,
					LinearColor: f.LinearColor,
					Energy: farEnergy,
					FogEnergyScale: f.VolumetricFogScale,
					StatedRange: statedRange,
					AtlasRect: atlasRect,
					SpotDir: f.SpotDir,
					SpotCosHalfAngle: f.SpotCosHalfAngle);
			}
		}

		ActiveFarShaftCount = farOut;
		if (farOut > 0)
		{
			Engine_VolumetricLightShafts.UpdateFar(farRange, _farShaftInputs.AsSpan(0, farOut));
		}
		else
		{
			Engine_VolumetricLightShafts.HideFarVolume();
		}

		if (candidateCount == 0)
		{
			_cachedShaftCount = 0;
			_cachedShaftValid = true;
			ActiveVolumetricShafts = 0;
			ActiveNearShaftCount = 0;
			HiZCulledVolumetricShafts = hiZCulled;
			if (farOut == 0)
			{
				Engine_VolumetricLightShafts.HideVolume();
			}
			return;
		}

		if (candidateCount > 1)
		{
			Array.Sort(_shaftCandidates, 0, candidateCount, CandidateOrder.Instance);
		}

		mistCount = Refii.Level.Engine_ModernMist.Instance?.SnapshotVolumes(_mistInputs) ?? 0;
		capsuleCount = Refii.Game.GameEntities.SnapshotVolumetricCasters(
			eye, Engine_VolumetricLightShafts.MaxFogRangeMetres, _capsuleInputs);
		capsuleSpan = _capsuleInputs.AsSpan(0, capsuleCount);

		int outCount = 0;
		int cachedOut = 0;
		for (int c = 0; c < candidateCount && outCount < maxShafts; c++)
		{
			int fi = _shaftCandidates[c].Fixture;
			ref Fixture f = ref _fixtures[fi];
			if (!GodotObject.IsInstanceValid(f.Node))
			{
				continue;
			}

			float dist = eye.DistanceTo(f.At);
			if (hasSecond)
			{
				dist = MathF.Min(dist, secondEye.DistanceTo(f.At));
			}
			float maxDist = nearRange + f.Range;
			float distFade = Mathf.Clamp((maxDist - dist) / 8.0f, 0.0f, 1.0f);
			if (farEnabled)
			{
				Engine_VolumetricLightShafts.ComputeTierCrossfadeWeights(
					dist, nearRange, Engine_VolumetricLightShafts.TierCrossfadeBandMetres, out distFade, out _);
			}
			float liveEnergy = ResolveShaftLiveEnergy(in f, distFade, volNorm);
			if (liveEnergy <= 0.0001f)
			{
				continue;
			}

			Engine_LightTable.TryGetLightShaftData(f.Node, f.Range, out float statedRange, out Vector4 atlasRect);
			bool indoorFromOutside = !interior && !viewerIndoors && f.IndoorBit;
			if (indoorFromOutside && atlasRect.Z <= 0.0f)
			{
				continue;
			}

			uint casterMask = capsuleCount > 0
				? Engine_VolumetricLightShafts.ComputeLightCapsuleMask(f.At, statedRange, capsuleSpan, f.FloatingAmbient)
				: 0u;

			f.ShaftActive = true;
			_cachedShaftFixtures[cachedOut++] = fi;
			_shaftInputs[outCount++] = new Engine_VolumetricLightShafts.ShaftLightInput(
				Position: f.At,
				StatedRange: statedRange,
				NodeRange: f.Range,
				LinearColor: f.LinearColor,
				Energy: liveEnergy,
				FogEnergyScale: f.VolumetricFogScale,
				AtlasRect: atlasRect,
				IndoorFromOutside: indoorFromOutside,
				SpotDir: f.SpotDir,
				SpotCosHalfAngle: f.SpotCosHalfAngle,
				CasterMask: casterMask,
				SoftCoreRadius: f.VolumetricSoftCore,
				HasPrecomputedMask: true);
		}

		_cachedShaftCount = cachedOut;
		_cachedShaftValid = true;
		ActiveVolumetricShafts = outCount + farOut;
		ActiveNearShaftCount = outCount;
		HiZCulledVolumetricShafts = hiZCulled;

		if (outCount == 0)
		{
			if (farOut == 0)
			{
				Engine_VolumetricLightShafts.HideVolume();
			}
			return;
		}

		Engine_VolumetricLightShafts.Update(
			eye,
			_shaftInputs.AsSpan(0, outCount),
			_mistInputs.AsSpan(0, mistCount),
			capsuleSpan);
	}

	/// <summary>
	/// Computes unscaled (1.0x) volumetric shaft energy for both visible hero lights (preserving live flicker)
	/// and baked/budget-evicted lights whose dynamic <see cref="Light3D"/> is hidden or scaled down.
	/// </summary>
	public static float ComputeShaftLiveEnergy(
		float unscaledBaseEnergy,
		float scaledBaseEnergy,
		float nodeLiveEnergy,
		bool nodeShown,
		float distFade,
		float volNorm)
	{
		float flickerRatio = (nodeShown && scaledBaseEnergy > 0.0001f)
			? Math.Clamp(nodeLiveEnergy / scaledBaseEnergy, 0.0f, 3.0f)
			: 1.0f;
		return unscaledBaseEnergy * flickerRatio * distFade * volNorm;
	}

	private static float ResolveShaftLiveEnergy(in Fixture f, float distFade, float volNorm) =>
		ComputeShaftLiveEnergy(f.UnscaledBaseEnergy, f.BaseEnergy, f.Node.LightEnergy, f.Shown, distFade, volNorm);

}
