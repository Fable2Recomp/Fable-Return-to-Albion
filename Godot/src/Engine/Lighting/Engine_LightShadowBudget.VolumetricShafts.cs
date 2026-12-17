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
			UpdateVolumetricLightShafts(camera, (float)delta, reuseRanking: true);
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
			int regGen = Engine_LevelLights.LightRegistryGeneration;
			if (regGen != _lastSnapshotRegistryGen)
			{
				_lastSnapshotRegistryGen = regGen;
				Engine_LevelLights.SnapshotLights(_lights);
			}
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
			UpdateVolumetricLightShafts(camera, (float)delta, reuseRanking: false);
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

	private void UpdateVolumetricLightShafts(Camera3D camera, float delta, bool reuseRanking)
	{
		if (Refii.Core.Engine_CullingAudit.FreezeFreeCamActive)
		{
			return;
		}

		bool hasMist = (Refii.Level.Engine_ModernMist.Instance?.Drawn ?? 0) > 0;
		bool fogEnabled = Engine_LightingFrame.VolumetricFogEnabled;
		bool shaftsZero = Engine_PostFxParams.VolumetricShaftScale <= 1e-4f;
		if ((!fogEnabled && !hasMist) || (shaftsZero && !hasMist) || (!Engine_VolumetricLightShafts.HasActiveMedium && !hasMist))
		{
			ResetVolumetricShaftTelemetry(clearMid: true);
			Engine_VolumetricLightShafts.HideVolume();
			return;
		}

		if (!LightsEnabled || (_count == 0 && !hasMist))
		{
			ResetVolumetricShaftTelemetry(clearMid: true);
			Engine_VolumetricLightShafts.HideVolume();
			return;
		}

		float closeRange = Engine_VolumetricLightShafts.ConfiguredCloseRange;
		float midRange = Engine_VolumetricLightShafts.ConfiguredMidRange;
		float farRange = Engine_VolumetricLightShafts.ConfiguredFarRange;
		bool anyRangeEnabled = closeRange > 0.01f || midRange > 0.01f || farRange > 0.01f;

		if (!anyRangeEnabled && !hasMist)
		{
			ResetVolumetricShaftTelemetry(clearMid: true);
			HiZCulledVolumetricShafts = 0;
			_cachedFullHiZCulledVolumetricShafts = 0;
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

		int maxCloseShafts = closeRange > 0.01f
			? Math.Min(
				Engine_VolumetricLightShafts.EffectiveMaxActiveShaftLights(
					Engine_LevelLighting.SunShadowMap,
					Engine_VolumetricLightShafts.ConfiguredShaftLimit),
				Engine_VolumetricLightShafts.MaxCloseLights)
			: 0;
		int maxMidShafts = midRange > (closeRange > 0.01f ? closeRange + 0.01f : 0.01f)
			? Engine_VolumetricLightShafts.MaxMidLights
			: 0;
		bool farTierEnabled = Engine_LevelStaticLighting.HasActiveBakedLights &&
			VolumetricFarShaftLimit > 0 &&
			!Refii.Core.Engine_Platform.IsMobileRenderer &&
			Engine_LevelStaticLighting.Current is not null &&
			farRange > MathF.Max(midRange, closeRange) + 0.01f;
		int maxFarShafts = farTierEnabled
			? Math.Min(VolumetricFarShaftLimit, Engine_VolumetricLightShafts.MaxFarLights)
			: 0;

		if ((maxCloseShafts <= 0 && maxMidShafts <= 0 && maxFarShafts <= 0) || !Engine_VolumetricLightShafts.HasActiveMedium || !LightsEnabled || _count == 0)
		{
			ResetVolumetricShaftTelemetry(clearMid: true);
			Engine_VolumetricLightShafts.HideNearVolume();
			Engine_VolumetricLightShafts.HideMidVolume();
			if (hasMist)
			{
				int onlyMistCount = Refii.Level.Engine_ModernMist.Instance?.SnapshotVolumes(_mistInputs) ?? 0;
				if (onlyMistCount > 0)
				{
					Engine_VolumetricLightShafts.UpdateFar(
						MathF.Max(farRange, Engine_VolumetricLightShafts.DefaultMidRangeMetres),
						ReadOnlySpan<Engine_VolumetricLightShafts.FarVolumetricLightGpu>.Empty,
						_mistInputs.AsSpan(0, onlyMistCount),
						midLightCount: 0);
				}
				else
				{
					Engine_VolumetricLightShafts.HideFarVolume();
				}
			}
			else
			{
				Engine_VolumetricLightShafts.HideFarVolume();
			}
			return;
		}

		bool ultraMidHalfRes = maxMidShafts > 0 &&
			!Refii.Core.Engine_Platform.IsMobileRenderer;

		float maxReachedRange = farTierEnabled
			? farRange
			: (maxMidShafts > 0 ? midRange : closeRange);
		float effectiveMidMax = MathF.Max(midRange, Engine_VolumetricLightShafts.DefaultCloseRangeMetres);
		float effectiveFarMax = MathF.Max(maxReachedRange, effectiveMidMax);

		int metaGen = Engine_LevelLights.LightMetaGeneration;
		int zoneGen = Engine_LightZones.Generation;
		int mediumGen = Engine_VolumetricLightShafts.MediumGeneration;
		int atlasGen = Engine_LevelShadowMaps.AtlasGeneration;

		int mistCount = 0;
		int capsuleCount = 0;
		ReadOnlySpan<Engine_VolumetricLightShafts.VolumetricCapsule> capsuleSpan = default;

		float fadeInStep = delta > 0.0f ? delta / ShaftFadeInSeconds : 1.0f;
		float fadeOutStep = delta > 0.0f ? delta / ShaftFadeOutSeconds : 1.0f;

		if (reuseRanking &&
			_cachedShaftValid &&
			_cachedShaftMax == maxCloseShafts &&
			_cachedShaftFixtureCount == _count &&
			_cachedShaftMetaGen == metaGen &&
			_cachedShaftZoneGen == zoneGen &&
			_shaftMediumGen == mediumGen &&
			_shaftAtlasGen == atlasGen &&
			_cachedShaftInterior == interior &&
			_cachedShaftHeroZone == heroZone &&
			_cachedUltraMidHalfRes == ultraMidHalfRes &&
			MathF.Abs(_cachedCloseRange - closeRange) <= 0.01f &&
			MathF.Abs(_cachedMidRange - midRange) <= 0.01f &&
			MathF.Abs(_cachedFarRange - farRange) <= 0.01f)
		{
			mistCount = hasMist ? (Refii.Level.Engine_ModernMist.Instance?.SnapshotVolumes(_mistInputs) ?? 0) : 0;
			if (_cachedShaftCount > 0)
			{
				capsuleCount = Refii.Game.GameEntities.SnapshotVolumetricCasters(
					eye, MathF.Max(closeRange + 8.0f, 16.0f), _capsuleInputs);
				capsuleSpan = _capsuleInputs.AsSpan(0, capsuleCount);
			}

			int fastOut = 0;
			int fastMidOut = 0;
			int fastFarOut = 0;
			bool cacheStale = false;

			for (int s = 0; s < _cachedShaftCount && fastOut < _shaftInputs.Length; s++)
			{
				int fi = _cachedShaftFixtures[s];
				if ((uint)fi >= (uint)_count)
				{
					cacheStale = true;
					break;
				}

				ref Fixture f = ref _fixtures[fi];
				if (!IsVolumetricFixtureEligible(in f))
				{
					cacheStale = true;
					break;
				}

				Refii.Core.Engine_VisibilityOracle.VisibilityTier volTier = QueryVolumetricTier(in f);
				bool blocked = volTier is Refii.Core.Engine_VisibilityOracle.VisibilityTier.Occluded
					or Refii.Core.Engine_VisibilityOracle.VisibilityTier.FrustumCulled;
				float dist = DistanceToNearestEye(eye, secondEye, hasSecond, f.At);
				Engine_VolumetricLightShafts.ComputeThreeTierWeights(
					dist, f.Range, closeRange, midRange, farRange, out float closeW, out _, out _);

				float targetNearFade = (f.ShaftActive && !blocked && closeW > 0.001f) ? 1.0f : 0.0f;
				f.NearShaftFade = Mathf.MoveToward(
					f.NearShaftFade,
					targetNearFade,
					targetNearFade > f.NearShaftFade ? fadeInStep : fadeOutStep);
				if (f.NearShaftFade <= 0.001f)
				{
					f.ShaftActive = false;
					continue;
				}

				float liveEnergy = ResolveShaftLiveEnergy(in f, closeW, volNorm) * f.NearShaftFade;
				if ((liveEnergy * f.VolumetricFogScale) <= 0.001f)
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

			if (!cacheStale && maxMidShafts > 0)
			{
				for (int s = 0; s < _cachedMidShaftCount && fastMidOut < _midShaftInputs.Length; s++)
				{
					int fi = _cachedMidShaftFixtures[s];
					if ((uint)fi >= (uint)_count)
					{
						cacheStale = true;
						break;
					}

					ref Fixture f = ref _fixtures[fi];
					if (!IsVolumetricFixtureEligible(in f))
					{
						cacheStale = true;
						break;
					}

					Refii.Core.Engine_VisibilityOracle.VisibilityTier volTier = QueryVolumetricTier(in f);
					bool blocked = volTier is Refii.Core.Engine_VisibilityOracle.VisibilityTier.Occluded
						or Refii.Core.Engine_VisibilityOracle.VisibilityTier.FrustumCulled;
					float dist = DistanceToNearestEye(eye, secondEye, hasSecond, f.At);
					Engine_VolumetricLightShafts.ComputeThreeTierWeights(
						dist, f.Range, closeRange, midRange, farRange, out _, out float midW, out _);

					float targetMidFade = (f.MidShaftActive && !blocked && midW > 0.001f) ? 1.0f : 0.0f;
					f.MidShaftFade = Mathf.MoveToward(
						f.MidShaftFade,
						targetMidFade,
						targetMidFade > f.MidShaftFade ? fadeInStep : fadeOutStep);
					if (f.MidShaftFade <= 0.001f)
					{
						f.MidShaftActive = false;
						continue;
					}

					float midEnergy = ResolveShaftLiveEnergy(in f, midW, volNorm) * f.MidShaftFade;
					if ((midEnergy * f.VolumetricFogScale) <= 1e-4f)
					{
						continue;
					}

					Engine_LightTable.TryGetLightShaftData(f.Node, f.Range, out float statedRange, out Vector4 atlasRect);
					bool indoorFromOutside = !interior && !viewerIndoors && f.IndoorBit;
					if (indoorFromOutside && atlasRect.Z <= 0.0f)
					{
						continue;
					}

					_midShaftInputs[fastMidOut++] = new Engine_VolumetricLightShafts.FarVolumetricLightGpu(
						Position: f.At,
						NodeRange: f.Range,
						LinearColor: f.LinearColor,
						Energy: midEnergy,
						FogEnergyScale: f.VolumetricFogScale,
						StatedRange: statedRange,
						AtlasRect: atlasRect,
						SpotDir: f.SpotDir,
						SpotCosHalfAngle: f.SpotCosHalfAngle,
						RaySteps: 0);
				}
			}

			if (!cacheStale && farTierEnabled)
			{
				for (int s = 0; s < _cachedFarShaftCount && fastFarOut < _farShaftInputs.Length; s++)
				{
					int fi = _cachedFarShaftFixtures[s];
					if ((uint)fi >= (uint)_count)
					{
						cacheStale = true;
						break;
					}

					ref Fixture f = ref _fixtures[fi];
					if (!IsVolumetricFixtureEligible(in f))
					{
						cacheStale = true;
						break;
					}

					Refii.Core.Engine_VisibilityOracle.VisibilityTier volTier = QueryVolumetricTier(in f);
					bool blocked = volTier is Refii.Core.Engine_VisibilityOracle.VisibilityTier.Occluded
						or Refii.Core.Engine_VisibilityOracle.VisibilityTier.FrustumCulled;
					float dist = DistanceToNearestEye(eye, secondEye, hasSecond, f.At);
					Engine_VolumetricLightShafts.ComputeThreeTierWeights(
						dist, f.Range, closeRange, midRange, farRange, out _, out _, out float farW);

					float targetFarFade = (f.FarShaftActive && !blocked && farW > 0.001f) ? 1.0f : 0.0f;
					f.FarShaftFade = Mathf.MoveToward(
						f.FarShaftFade,
						targetFarFade,
						targetFarFade > f.FarShaftFade ? fadeInStep : fadeOutStep);
					if (f.FarShaftFade <= 0.001f)
					{
						f.FarShaftActive = false;
						continue;
					}

					float farEnergy = ResolveShaftLiveEnergy(in f, farW, volNorm) * f.FarShaftFade;
					if ((farEnergy * f.VolumetricFogScale) <= 1e-4f)
					{
						continue;
					}

					Engine_LightTable.TryGetLightShaftData(f.Node, f.Range, out float statedRange, out Vector4 atlasRect);
					if (atlasRect.Z <= 0.0f)
					{
						continue;
					}

					_farShaftInputs[fastFarOut++] = new Engine_VolumetricLightShafts.FarVolumetricLightGpu(
						Position: f.At,
						NodeRange: f.Range,
						LinearColor: f.LinearColor,
						Energy: farEnergy,
						FogEnergyScale: f.VolumetricFogScale,
						StatedRange: statedRange,
						AtlasRect: atlasRect,
						SpotDir: f.SpotDir,
						SpotCosHalfAngle: f.SpotCosHalfAngle,
						RaySteps: 0);
				}
			}

			if (!cacheStale)
			{
				ActiveNearShaftCount = fastOut;
				ActiveMidShaftCount = fastMidOut;
				ActiveFarShaftCount = fastFarOut;
				ActiveVolumetricShafts = fastOut + fastMidOut + fastFarOut;
				HiZCulledVolumetricShafts = _cachedFullHiZCulledVolumetricShafts;

				PublishThreeTierSnapshots(
					eye,
					ultraMidHalfRes,
					effectiveMidMax,
					effectiveFarMax,
					fastOut,
					fastMidOut,
					fastFarOut,
					mistCount,
					capsuleSpan);
				return;
			}
		}

		if (Refii.Core.Engine_VisibilityOracle.ViewCount == 0)
		{
			Refii.Core.Engine_VisibilityOracle.BeginFrame(0, camera);
		}

		int candidateCount = 0;
		int midCandidateCount = 0;
		int farCandidateCount = 0;
		int hiZCulled = 0;
		StaticLightingContainer? activeBaked = Engine_LevelStaticLighting.Current;
		for (int i = 0; i < _count; i++)
		{
			ref Fixture f = ref _fixtures[i];
			bool wasShaftActive = f.ShaftActive;
			bool wasMidShaftActive = f.MidShaftActive;
			bool wasFarShaftActive = f.FarShaftActive;
			f.ShaftActive = false;
			f.MidShaftActive = false;
			f.FarShaftActive = false;
			f.VolumetricOccludedTime = 0.0f;

			if (!IsVolumetricFixtureEligible(in f))
			{
				f.NearShaftFade = 0.0f;
				f.MidShaftFade = 0.0f;
				f.FarShaftFade = 0.0f;
				continue;
			}

			Refii.Core.Engine_VisibilityOracle.VisibilityTier volTier = QueryVolumetricTier(in f);
			if (volTier == Refii.Core.Engine_VisibilityOracle.VisibilityTier.Occluded)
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

			Engine_VolumetricLightShafts.ComputeThreeTierWeights(
				dist, f.Range, closeRange, midRange, farRange, out float closeW, out float midW, out float farW);

			if (maxCloseShafts > 0 && closeW > 0.001f)
			{
				float score = Engine_VolumetricLightShafts.ScoreCandidateLight(
					scoreEye,
					f.At,
					f.Range,
					f.LinearColor,
					f.UnscaledBaseEnergy * closeW,
					f.VolumetricFogScale,
					wasShaftActive);
				if (score > 0.0f && candidateCount < _shaftCandidates.Length)
				{
					_shaftCandidates[candidateCount++] = new Candidate { Fixture = i, Key = -score };
				}
			}

			if (maxMidShafts > 0 && midW > 0.001f)
			{
				float midScore = Engine_VolumetricLightShafts.ScoreCandidateLight(
					scoreEye,
					f.At,
					f.Range,
					f.LinearColor,
					f.UnscaledBaseEnergy * midW,
					f.VolumetricFogScale,
					wasMidShaftActive);
				if (midScore > 0.0f && midCandidateCount < _midShaftCandidates.Length)
				{
					_midShaftCandidates[midCandidateCount++] = new Candidate { Fixture = i, Key = -midScore };
				}
			}

			if (maxFarShafts > 0 && farW > 0.001f && f.BakedSlot >= 0 && f.LightKey != 0UL)
			{
				bool openAir = activeBaked is null ||
					!activeBaked.TryGetVolumetricMeta(f.LightKey, out BakedLightVolumetricMeta meta) ||
					meta.OpenAirFraction >= Engine_VolumetricLightShafts.MinOpenAirFraction;
				if (openAir && Engine_LightTable.TryGetAtlasRect(f.Node, out Vector4 farAtlas) && farAtlas.Z > 0.0f)
				{
					float farScore = Engine_VolumetricLightShafts.ScoreCandidateLight(
						scoreEye,
						f.At,
						f.Range,
						f.LinearColor,
						f.UnscaledBaseEnergy * farW,
						f.VolumetricFogScale,
						wasFarShaftActive);
					if (farScore > 0.0f && farCandidateCount < _farShaftCandidates.Length)
					{
						_farShaftCandidates[farCandidateCount++] = new Candidate { Fixture = i, Key = -farScore };
					}
				}
			}
		}

		_shaftMediumGen = mediumGen;
		_shaftAtlasGen = atlasGen;
		_cachedShaftMax = maxCloseShafts;
		_cachedShaftFixtureCount = _count;
		_cachedShaftMetaGen = metaGen;
		_cachedShaftZoneGen = zoneGen;
		_cachedShaftInterior = interior;
		_cachedShaftHeroZone = heroZone;
		_cachedCloseRange = closeRange;
		_cachedMidRange = midRange;
		_cachedFarRange = farRange;
		_cachedUltraMidHalfRes = ultraMidHalfRes;

		int selectedFarCount = 0;
		if (farCandidateCount > 0 && maxFarShafts > 0)
		{
			if (farCandidateCount > 1)
			{
				Array.Sort(_farShaftCandidates, 0, farCandidateCount, CandidateOrder.Instance);
			}

			for (int c = 0; c < farCandidateCount && selectedFarCount < maxFarShafts; c++)
			{
				int fi = _farShaftCandidates[c].Fixture;
				_fixtures[fi].FarShaftActive = true;
				selectedFarCount++;
			}
		}

		int selectedMidCount = 0;
		if (midCandidateCount > 0 && maxMidShafts > 0)
		{
			if (midCandidateCount > 1)
			{
				Array.Sort(_midShaftCandidates, 0, midCandidateCount, CandidateOrder.Instance);
			}

			for (int c = 0; c < midCandidateCount && selectedMidCount < maxMidShafts; c++)
			{
				int fi = _midShaftCandidates[c].Fixture;
				_fixtures[fi].MidShaftActive = true;
				selectedMidCount++;
			}
		}

		int selectedNearCount = 0;
		if (candidateCount > 0 && maxCloseShafts > 0)
		{
			if (candidateCount > 1)
			{
				Array.Sort(_shaftCandidates, 0, candidateCount, CandidateOrder.Instance);
			}

			for (int c = 0; c < candidateCount && selectedNearCount < maxCloseShafts; c++)
			{
				int fi = _shaftCandidates[c].Fixture;
				_fixtures[fi].ShaftActive = true;
				selectedNearCount++;
			}
		}

		mistCount = hasMist ? (Refii.Level.Engine_ModernMist.Instance?.SnapshotVolumes(_mistInputs) ?? 0) : 0;
		if (selectedNearCount > 0 || _cachedShaftCount > 0)
		{
			capsuleCount = Refii.Game.GameEntities.SnapshotVolumetricCasters(
				eye, MathF.Max(closeRange + 8.0f, 16.0f), _capsuleInputs);
			capsuleSpan = _capsuleInputs.AsSpan(0, capsuleCount);
		}

		int outCount = 0;
		int cachedOut = 0;
		int midOut = 0;
		int cachedMidOut = 0;
		int farOut = 0;
		int cachedFarOut = 0;

		for (int i = 0; i < _count; i++)
		{
			ref Fixture f = ref _fixtures[i];
			if (!GodotObject.IsInstanceValid(f.Node))
			{
				continue;
			}

			float targetNear = f.ShaftActive ? 1.0f : 0.0f;
			f.NearShaftFade = Mathf.MoveToward(
				f.NearShaftFade,
				targetNear,
				targetNear > f.NearShaftFade ? fadeInStep : fadeOutStep);

			float targetMid = f.MidShaftActive ? 1.0f : 0.0f;
			f.MidShaftFade = Mathf.MoveToward(
				f.MidShaftFade,
				targetMid,
				targetMid > f.MidShaftFade ? fadeInStep : fadeOutStep);

			float targetFar = f.FarShaftActive ? 1.0f : 0.0f;
			f.FarShaftFade = Mathf.MoveToward(
				f.FarShaftFade,
				targetFar,
				targetFar > f.FarShaftFade ? fadeInStep : fadeOutStep);

			if (f.NearShaftFade <= 0.001f && f.MidShaftFade <= 0.001f && f.FarShaftFade <= 0.001f)
			{
				continue;
			}

			float dist = DistanceToNearestEye(eye, secondEye, hasSecond, f.At);
			Engine_VolumetricLightShafts.ComputeThreeTierWeights(
				dist, f.Range, closeRange, midRange, farRange, out float closeW, out float midW, out float farW);

			if (f.NearShaftFade > 0.001f && closeW > 0.001f && outCount < _shaftInputs.Length)
			{
				float liveEnergy = ResolveShaftLiveEnergy(in f, closeW, volNorm) * f.NearShaftFade;
				if ((liveEnergy * f.VolumetricFogScale) > 0.001f)
				{
					Engine_LightTable.TryGetLightShaftData(f.Node, f.Range, out float statedRange, out Vector4 atlasRect);
					bool indoorFromOutside = !interior && !viewerIndoors && f.IndoorBit;
					if (!indoorFromOutside || atlasRect.Z > 0.0f)
					{
						uint casterMask = capsuleCount > 0
							? Engine_VolumetricLightShafts.ComputeLightCapsuleMask(f.At, statedRange, capsuleSpan, f.FloatingAmbient)
							: 0u;

						if (cachedOut < _cachedShaftFixtures.Length)
						{
							_cachedShaftFixtures[cachedOut++] = i;
						}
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
				}
			}

			if (f.MidShaftFade > 0.001f && midW > 0.001f && midOut < _midShaftInputs.Length)
			{
				float midEnergy = ResolveShaftLiveEnergy(in f, midW, volNorm) * f.MidShaftFade;
				if ((midEnergy * f.VolumetricFogScale) > 1e-4f)
				{
					Engine_LightTable.TryGetLightShaftData(f.Node, f.Range, out float statedRange, out Vector4 atlasRect);
					bool indoorFromOutside = !interior && !viewerIndoors && f.IndoorBit;
					if (!indoorFromOutside || atlasRect.Z > 0.0f)
					{
						if (cachedMidOut < _cachedMidShaftFixtures.Length)
						{
							_cachedMidShaftFixtures[cachedMidOut++] = i;
						}
						_midShaftInputs[midOut++] = new Engine_VolumetricLightShafts.FarVolumetricLightGpu(
							Position: f.At,
							NodeRange: f.Range,
							LinearColor: f.LinearColor,
							Energy: midEnergy,
							FogEnergyScale: f.VolumetricFogScale,
							StatedRange: statedRange,
							AtlasRect: atlasRect,
							SpotDir: f.SpotDir,
							SpotCosHalfAngle: f.SpotCosHalfAngle,
							RaySteps: 0);
					}
				}
			}

			if (farTierEnabled && f.FarShaftFade > 0.001f && farW > 0.001f && farOut < _farShaftInputs.Length)
			{
				float farEnergy = ResolveShaftLiveEnergy(in f, farW, volNorm) * f.FarShaftFade;
				if ((farEnergy * f.VolumetricFogScale) > 1e-4f &&
					Engine_LightTable.TryGetAtlasRect(f.Node, out Vector4 atlasRect) &&
					atlasRect.Z > 0.0f)
				{
					Engine_LightTable.TryGetLightShaftData(f.Node, f.Range, out float statedRange, out _);
					if (cachedFarOut < _cachedFarShaftFixtures.Length)
					{
						_cachedFarShaftFixtures[cachedFarOut++] = i;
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
						SpotCosHalfAngle: f.SpotCosHalfAngle,
						RaySteps: 0);
				}
			}
		}

		_cachedShaftCount = cachedOut;
		_cachedMidShaftCount = cachedMidOut;
		_cachedFarShaftCount = cachedFarOut;
		_cachedFullHiZCulledVolumetricShafts = hiZCulled;
		_cachedShaftValid = true;
		ActiveNearShaftCount = outCount;
		ActiveMidShaftCount = midOut;
		ActiveFarShaftCount = farOut;
		ActiveVolumetricShafts = outCount + midOut + farOut;
		HiZCulledVolumetricShafts = hiZCulled;

		PublishThreeTierSnapshots(
			eye,
			ultraMidHalfRes,
			effectiveMidMax,
			effectiveFarMax,
			outCount,
			midOut,
			farOut,
			mistCount,
			capsuleSpan);
	}

	private static void ResetVolumetricShaftTelemetry(bool clearMid)
	{
		_cachedShaftValid = false;
		ActiveVolumetricShafts = 0;
		ActiveNearShaftCount = 0;
		if (clearMid)
		{
			ActiveMidShaftCount = 0;
		}
		ActiveFarShaftCount = 0;
	}

	private static bool IsVolumetricFixtureEligible(in Fixture f) =>
		GodotObject.IsInstanceValid(f.Node) &&
		f.InTree &&
		f.GuestActive &&
		f.UnscaledBaseEnergy > 0.0001f &&
		f.VolumetricFogScale > 0.0f &&
		!Refii.Core.Engine_CullingAudit.IsNodeFrozenHidden(f.Node.GetInstanceId());

	private static Refii.Core.Engine_VisibilityOracle.VisibilityTier QueryVolumetricTier(in Fixture f) =>
		f.VolumetricSlot >= 0
			? Refii.Core.Engine_VisibilityOracle.Query(f.VolumetricSlot)
			: (f.VisibilitySlot >= 0
				? Refii.Core.Engine_VisibilityOracle.Query(f.VisibilitySlot)
				: Refii.Core.Engine_VisibilityOracle.VisibilityTier.VisibleNear);

	private static float DistanceToNearestEye(Vector3 eye, Vector3 secondEye, bool hasSecond, Vector3 pos)
	{
		float d = eye.DistanceTo(pos);
		return hasSecond ? MathF.Min(d, secondEye.DistanceTo(pos)) : d;
	}

	private static void PublishThreeTierSnapshots(
		Vector3 eye,
		bool ultraMidHalfRes,
		float effectiveMidMax,
		float effectiveFarMax,
		int nearOut,
		int midOut,
		int farOut,
		int mistCount,
		ReadOnlySpan<Engine_VolumetricLightShafts.VolumetricCapsule> capsuleSpan)
	{
		ReadOnlySpan<Engine_VolumetricLightShafts.MistVolumeSnapshot> mistSpan = mistCount > 0
			? _mistInputs.AsSpan(0, mistCount)
			: ReadOnlySpan<Engine_VolumetricLightShafts.MistVolumeSnapshot>.Empty;

		if (nearOut > 0)
		{
			Engine_VolumetricLightShafts.Update(
				eye,
				_shaftInputs.AsSpan(0, nearOut),
				ReadOnlySpan<Engine_VolumetricLightShafts.MistVolumeSnapshot>.Empty,
				capsuleSpan);
		}
		else
		{
			Engine_VolumetricLightShafts.HideNearVolume();
		}

		if (ultraMidHalfRes)
		{
			if (midOut > 0)
			{
				Engine_VolumetricLightShafts.UpdateMid(effectiveMidMax, _midShaftInputs.AsSpan(0, midOut));
			}
			else
			{
				Engine_VolumetricLightShafts.HideMidVolume();
			}

			if (farOut > 0 || mistCount > 0)
			{
				Engine_VolumetricLightShafts.UpdateFar(
					effectiveFarMax,
					_farShaftInputs.AsSpan(0, farOut),
					mistSpan,
					midLightCount: 0);
			}
			else
			{
				Engine_VolumetricLightShafts.HideFarVolume();
			}
			return;
		}

		Engine_VolumetricLightShafts.HideMidVolume();
		int totalCombined = 0;
		int copiedMid = Math.Min(midOut, _combinedFarShaftInputs.Length);
		if (copiedMid > 0)
		{
			_midShaftInputs.AsSpan(0, copiedMid).CopyTo(_combinedFarShaftInputs);
			totalCombined += copiedMid;
		}

		int copiedFar = Math.Min(farOut, _combinedFarShaftInputs.Length - totalCombined);
		if (copiedFar > 0)
		{
			_farShaftInputs.AsSpan(0, copiedFar).CopyTo(_combinedFarShaftInputs.AsSpan(totalCombined));
			totalCombined += copiedFar;
		}

		if (totalCombined > 0 || mistCount > 0)
		{
			Engine_VolumetricLightShafts.UpdateFar(
				effectiveFarMax,
				_combinedFarShaftInputs.AsSpan(0, totalCombined),
				mistSpan,
				midLightCount: copiedMid);
		}
		else
		{
			Engine_VolumetricLightShafts.HideFarVolume();
		}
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

	private static float ResolveShaftLiveEnergy(in Fixture f, float distFade, float volNorm)
	{
		float flickerRatio = Engine_LightFlicker.GetFlickerFactor(f.Node);
		return f.UnscaledBaseEnergy * flickerRatio * distFade * volNorm;
	}

}
