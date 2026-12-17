using System;
using System.Collections.Generic;
using Godot;

namespace Refii.Lighting;

public partial class Engine_LightShadowBudget
{
	private static readonly List<Light3D> _dirtyMetaLightsScratch = new();

	private static void RefreshFixtureMeta(ref Fixture fixture)
	{
		Light3D light = fixture.Node;
		fixture.Range = RangeOf(light);
		fixture.FadeEnd = light.DistanceFadeEnabled
			? light.DistanceFadeBegin + light.DistanceFadeLength
			: float.MaxValue;
		fixture.BaseEnergy = ReadBaseEnergy(light);
		fixture.UnscaledBaseEnergy = Engine_LevelLights.ReadUnscaledBaseEnergy(light);
		fixture.GuestActive = !HasMetaCached(light, RuntimeActiveName, ref _runtimeActiveSn) ||
			GetMetaCached(light, RuntimeActiveName, ref _runtimeActiveSn).AsBool();
		fixture.RuntimeActive = !Engine_LevelLights.IsHiddenByBakedGi(light) && fixture.GuestActive;
		Color lin = Engine_LightColour.Linear(light);
		fixture.LinearColor = new Vector3(lin.R, lin.G, lin.B);
		fixture.VolumetricFogScale = HasMetaCached(light, VolumetricFogScaleName, ref _volumetricFogScaleSn)
			? (float)GetMetaCached(light, VolumetricFogScaleName, ref _volumetricFogScaleSn).AsDouble()
			: Engine_LevelLights.DefaultVolumetricFogScale;
	}

	/// <summary>
	/// Brings <see cref="_fixtures"/> up to the registry: rebuilt when the set, a stated light
	/// value (<see cref="Engine_LevelLights.LightMetaGeneration"/>) or a zone
	/// (<see cref="Engine_LightZones.Generation"/>) changed; the hold clocks survive a rebuild.
	/// Then reads what moves every pass — in-tree, position, visibility, map — once per fixture.
	/// </summary>
	private static void SyncFixtures()
	{
		int registryGeneration = Engine_LevelLights.LightRegistryGeneration;
		int metaGeneration = Engine_LevelLights.LightMetaGeneration;
		int zoneGeneration = Engine_LightZones.Generation;
		bool rebuild = _count != _lights.Count || _registryGeneration != registryGeneration || _zoneGeneration != zoneGeneration;
		if (!rebuild)
		{
			for (int i = 0; i < _count; i++)
			{
				if (!ReferenceEquals(_fixtures[i].Node, _lights[i]))
				{
					rebuild = true;
					break;
				}
			}
		}

		if (rebuild)
		{
			_registryGeneration = registryGeneration;
			_metaGeneration = metaGeneration;
			_zoneGeneration = zoneGeneration;
			Engine_LevelLights.DrainDirtyLightMeta(_dirtyMetaLightsScratch);

			// Built beside the old array, which the carry-over reads: a light streamed in lands
			// at the front of the snapshot and shifts every slot, so building in place would
			// read a slot already overwritten.
			Fixture[] was = _fixtures;
			Fixture[] next = _spare.Length >= _lights.Count
				? _spare
				: new Fixture[Math.Max(_lights.Count, was.Length * 2)];
			if (_candidates.Length < next.Length)
			{
				_candidates = new Candidate[next.Length];
			}

			for (int i = 0; i < _lights.Count; i++)
			{
				Light3D light = _lights[i];
				var fixture = new Fixture { Node = light, VisibilitySlot = -1, VolumetricSlot = -1, BakedSlot = -1, TableSlot = -1 };
				if (_index.TryGetValue(light, out int slot) && slot < _count && ReferenceEquals(was[slot].Node, light))
				{
					fixture.LightSeen0 = was[slot].LightSeen0;
					fixture.LightSeen1 = was[slot].LightSeen1;
					fixture.ShadowSeen0 = was[slot].ShadowSeen0;
					fixture.ShadowSeen1 = was[slot].ShadowSeen1;
					fixture.ShaftActive = was[slot].ShaftActive;
					fixture.VisibilitySlot = was[slot].VisibilitySlot;
					fixture.VolumetricSlot = was[slot].VolumetricSlot;
					fixture.TableSlot = was[slot].TableSlot;
					fixture.DynamicProgress = was[slot].DynamicProgress;
					fixture.DynamicShare = was[slot].DynamicShare;
					fixture.DynamicTarget = was[slot].DynamicTarget;
					fixture.BakedVisible = was[slot].BakedVisible;
					fixture.EyeDist = was[slot].EyeDist;
					fixture.LastLightOracleFar = was[slot].LastLightOracleFar;
					fixture.LastBakedEnergy = was[slot].LastBakedEnergy;
					fixture.LastBakedShadowFade = was[slot].LastBakedShadowFade;
					fixture.LastAtlasRect = was[slot].LastAtlasRect;
					fixture.LastStatedRange = was[slot].LastStatedRange;
					fixture.LastGodotEnergy = was[slot].LastGodotEnergy;
					fixture.LastGodotShadowOpacity = was[slot].LastGodotShadowOpacity;
					fixture.MidShaftActive = was[slot].MidShaftActive;
					fixture.FarShaftActive = was[slot].FarShaftActive;
					fixture.NearShaftFade = was[slot].NearShaftFade;
					fixture.MidShaftFade = was[slot].MidShaftFade;
					fixture.FarShaftFade = was[slot].FarShaftFade;
					fixture.VolumetricOccludedTime = was[slot].VolumetricOccludedTime;
					was[slot].VisibilitySlot = -1;
					was[slot].VolumetricSlot = -1;
				}

				fixture.Omni = light is OmniLight3D;
				fixture.Range = RangeOf(light);
				fixture.FadeEnd = light.DistanceFadeEnabled
					? light.DistanceFadeBegin + light.DistanceFadeLength
					: float.MaxValue;
				fixture.BaseEnergy = ReadBaseEnergy(light);
				fixture.UnscaledBaseEnergy = Engine_LevelLights.ReadUnscaledBaseEnergy(light);
				fixture.Authored = HasMetaCached(light, AuthoredShadowName, ref _authoredShadowSn) &&
					GetMetaCached(light, AuthoredShadowName, ref _authoredShadowSn).AsBool();
				fixture.GuestActive = !HasMetaCached(light, RuntimeActiveName, ref _runtimeActiveSn) ||
					GetMetaCached(light, RuntimeActiveName, ref _runtimeActiveSn).AsBool();
				fixture.RuntimeActive = !Engine_LevelLights.IsHiddenByBakedGi(light) && fixture.GuestActive;
				fixture.Zone = Engine_LightZones.ZoneOf(light);
				fixture.IndoorBit = Engine_LightZones.IsIndoorLight(light);
				fixture.OutdoorBit = !fixture.IndoorBit && Engine_LightZones.IsOutdoorLight(light);
				fixture.ShadowMask = light.ShadowCasterMask;
				Color lin = Engine_LightColour.Linear(light);
				fixture.LinearColor = new Vector3(lin.R, lin.G, lin.B);
				fixture.VolumetricFogScale = HasMetaCached(light, VolumetricFogScaleName, ref _volumetricFogScaleSn)
					? (float)GetMetaCached(light, VolumetricFogScaleName, ref _volumetricFogScaleSn).AsDouble()
					: Engine_LevelLights.DefaultVolumetricFogScale;
				fixture.FloatingAmbient = Engine_LevelLights.IsFloatingAmbient(light);
				fixture.VolumetricSoftCore = Engine_LevelLights.VolumetricSoftCoreOf(light);
				fixture.SoftCoreRadius = Engine_LevelLights.SurfaceSoftCoreOf(light);
				fixture.LightKey = Engine_LightTable.GetKey(light);
				fixture.BakedSlot = Engine_BakedLightTable.TryGetSlot(fixture.LightKey, out int bakedSlot) ? bakedSlot : -1;
				fixture.TableSlot = Engine_LightTable.SlotOf(light);
				fixture.ZoneMaskFloat = (fixture.IndoorBit && !fixture.OutdoorBit)
					? 2.0f
					: ((fixture.OutdoorBit && !fixture.IndoorBit) ? 1.0f : 0.0f);
				if (light is SpotLight3D spot)
				{
					fixture.SpotCosHalfAngle = MathF.Cos(Mathf.DegToRad(Math.Clamp(spot.SpotAngle, 1.0f, 89.0f)));
					fixture.SpotDir = light.IsInsideTree()
						? (-light.GlobalBasis.Z).Normalized()
						: (-light.Transform.Basis.Z).Normalized();
				}
				else
				{
					fixture.SpotCosHalfAngle = -2.0f;
					fixture.SpotDir = Vector3.Zero;
				}
				next[i] = fixture;
			}

			for (int old = 0; old < _count; old++)
			{
				if (was[old].VisibilitySlot >= 0)
				{
					Refii.Core.Engine_VisibilityOracle.Unregister(was[old].VisibilitySlot);
					was[old].VisibilitySlot = -1;
				}
				if (was[old].VolumetricSlot >= 0)
				{
					Refii.Core.Engine_VisibilityOracle.Unregister(was[old].VolumetricSlot);
					was[old].VolumetricSlot = -1;
				}
			}

			_fixtures = next;
			_spare = was;
			Array.Clear(_spare, 0, _spare.Length);
			_count = _lights.Count;
			_index.Clear();
			for (int i = 0; i < _count; i++)
			{
				_index[_fixtures[i].Node] = i;
			}
		}
		else if (_metaGeneration != metaGeneration)
		{
			// In-place update when only LightMetaGeneration bumped (bulk range / baked GI toggle):
			// avoids rebuilding _fixtures[] and rehashing _index.
			_metaGeneration = metaGeneration;
			Engine_LevelLights.DrainDirtyLightMeta(_dirtyMetaLightsScratch);
			for (int i = 0; i < _count; i++)
			{
				RefreshFixtureMeta(ref _fixtures[i]);
			}
		}
		else
		{
			Engine_LevelLights.DrainDirtyLightMeta(_dirtyMetaLightsScratch);
			for (int i = 0; i < _dirtyMetaLightsScratch.Count; i++)
			{
				if (_index.TryGetValue(_dirtyMetaLightsScratch[i], out int idx) && idx < _count)
				{
					RefreshFixtureMeta(ref _fixtures[idx]);
				}
			}
		}

		StaticLightingContainer? activeBaked = Engine_LevelStaticLighting.Current;
		int mappedCount = Engine_BakedLightTable.MappedSlotCount;
		bool bakedMappingChanged = !ReferenceEquals(_lastBakedContainer, activeBaked) || _lastBakedTableCount != mappedCount;
		if (bakedMappingChanged)
		{
			_lastBakedContainer = activeBaked;
			_lastBakedTableCount = mappedCount;
		}

		float activeLightFarCap = MathF.Max(MaxLightDistance, Engine_LevelStaticLighting.HasActiveBakedLights ? MaxBakedLightDistance : 0.0f);
		for (int i = 0; i < _count; i++)
		{
			ref Fixture f = ref _fixtures[i];
			if (bakedMappingChanged)
			{
				f.LightKey = Engine_LightTable.GetKey(f.Node);
				f.BakedSlot = Engine_BakedLightTable.TryGetSlot(f.LightKey, out int bs) ? bs : -1;
				if (f.TableSlot < 0)
				{
					f.TableSlot = Engine_LightTable.SlotOf(f.Node);
				}
			}
			bool wasInTree = f.InTree;
			f.InTree = f.Node.IsInsideTree();
			if (f.InTree)
			{
				Vector3 pos = f.Node.GlobalPosition;
				bool wantVol = f.VolumetricFogScale > 0.0f && f.UnscaledBaseEnergy > 0.0001f;
				float configuredVolMax = MathF.Max(
					Engine_VolumetricLightShafts.MaxFogRangeMetres,
					MathF.Max(
						Engine_VolumetricLightShafts.ConfiguredMidRange,
						Engine_VolumetricLightShafts.ConfiguredFarRange));
				float fogCap = MaxLightDistance > 0f
					? MathF.Min(configuredVolMax, MathF.Max(MaxLightDistance, Engine_VolumetricLightShafts.ConfiguredMidRange))
					: configuredVolMax;
				if (Engine_LevelStaticLighting.HasActiveBakedLights && VolumetricFarShaftLimit > 0 && !Refii.Core.Engine_Platform.IsMobileRenderer)
				{
					fogCap = MathF.Max(fogCap, MathF.Min(MaxBakedLightDistance, configuredVolMax));
				}
				float volFar = fogCap + f.Range;
				float lightFar = activeLightFarCap + f.Range;
				bool needBounds = !f.OracleSynced || !wasInTree ||
					f.VisibilitySlot < 0 ||
					MathF.Abs(f.LastLightOracleFar - lightFar) > 0.01f ||
					f.At.DistanceSquaredTo(pos) > 0.0625f ||
					(wantVol && (f.VolumetricSlot < 0 || MathF.Abs(f.LastFogFar - volFar) > 0.01f)) ||
					(!wantVol && f.VolumetricSlot >= 0);

				f.At = pos;
				if (needBounds)
				{
					(float probeHalf, float nearGuard) = ComputeLightHiZProbe(f.Range);
					var halfExt = new Vector3(probeHalf, probeHalf, probeHalf);
					if (f.VisibilitySlot < 0)
					{
						f.VisibilitySlot = Refii.Core.Engine_VisibilityOracle.Register(
							Refii.Core.Engine_VisibilityOracle.VisibilityCategory.Light,
							pos,
							halfExt,
							nearGuardMetres: nearGuard,
							farDistanceMetres: lightFar);
					}
					else
					{
						Refii.Core.Engine_VisibilityOracle.UpdateBounds(f.VisibilitySlot, pos, halfExt, nearGuard, lightFar);
					}

					f.LastLightOracleFar = lightFar;

					if (wantVol)
					{
						(float volHalf, float volGuard) = ComputeVolumetricHiZProbe(f.Range);
						var volExt = new Vector3(volHalf, volHalf, volHalf);
						if (f.VolumetricSlot < 0)
						{
							f.VolumetricSlot = Refii.Core.Engine_VisibilityOracle.Register(
								Refii.Core.Engine_VisibilityOracle.VisibilityCategory.Volumetric,
								pos,
								volExt,
								nearGuardMetres: volGuard,
								farDistanceMetres: volFar);
						}
						else
						{
							Refii.Core.Engine_VisibilityOracle.UpdateBounds(
								f.VolumetricSlot, pos, volExt, volGuard, volFar);
						}

						f.LastFogFar = volFar;
					}
					else if (f.VolumetricSlot >= 0)
					{
						Refii.Core.Engine_VisibilityOracle.Unregister(f.VolumetricSlot);
						f.VolumetricSlot = -1;
					}

					f.OracleSynced = true;
				}

				// Treat a light whose budget eviction fade target is 0 as not currently held on, so
				// looking back at it triggers `Apply` to immediately ramp it back up to 1.
				f.Shown = f.Node.Visible &&
					(!_visibilityTarget.TryGetValue(f.Node, out float visTarget) || visTarget > 0.0f);
				f.Casting = f.Node.ShadowEnabled;
				if (!f.Omni && f.SpotDir.LengthSquared() < 0.5f)
				{
					f.SpotDir = (-f.Node.GlobalBasis.Z).Normalized();
				}
			}

			f.InFrustumBy = 0;
			f.VisibleBy = 0;
			f.WantedBy = 0;
			f.ScoredBy = 0;
		}
	}

	/// <summary>Every view's visible set and shadow set, as flags on the fixtures.</summary>
	private static void Rank(int views)
	{
		// VISIBILITY FIRST: a light whose fade has ended before the eye lights nothing on
		// screen and still costs its cull and cluster work. Keep the nearest LightBudget of
		// those that can reach; hide the rest until the eye comes back.
		ulong nowMs = Time.GetTicksMsec();

		if (Refii.Core.Engine_VisibilityOracle.ViewCount == 0 && views > 0)
		{
			Refii.Core.Engine_VisibilityOracle.BeginFrame(0, _views[0]);
		}

		if (Engine_LevelStaticLighting.HasActiveBakedLights)
		{
			ChooseCoupledDynamicAndBaked(views, nowMs);
			return;
		}

		for (int v = 0; v < views; v++)
		{
			uint zone = ZoneOfView(v);
			bool viewerIndoors = Engine_LightingFrame.CurrentInterior || Engine_LightZones.IsIndoors(zone);
			Plane[] frustum = Refii.Core.Engine_VisibilityOracle.GetViewPlanes(v) ?? _emptyFrustum;
			ChooseVisible(v, _views[v].GlobalPosition, frustum, viewerIndoors, zone, nowMs);
		}

		// Shadows: range and view-frustum governed. Placed lights cast dynamic entities only (static world is baked).
		// Lights with no characters/entities in their pool cannot cast dynamic shadows and are culled.
		// Each view ranks from its own player — player one's from the hero, player two's from player
		// two — and takes the whole budget; the union casts.
		int maxShadows = Budget > 0 ? Budget : (MaxDynamicEntityShadowLights > 0 ? MaxDynamicEntityShadowLights : int.MaxValue);
		for (int v = 0; v < views; v++)
		{
			Vector3 eye = _views[v].GlobalPosition;
			Vector3 refPos = (v == 0 ? Refii.Game.GameEntities.HeroPosition : Refii.Game.GameEntities.PlayerTwoPosition) ?? eye;
			uint zone = ZoneOfView(v);
			Plane[] frustum = Refii.Core.Engine_VisibilityOracle.GetViewPlanes(v) ?? _emptyFrustum;
			ChooseShadowed(v, eye, refPos, frustum, Engine_LightingFrame.CurrentInterior || Engine_LightZones.IsIndoors(zone),
				zone, nowMs, maxShadows);
		}

		int eligible = 0;
		for (int i = 0; i < _count; i++)
		{
			if (_fixtures[i].ScoredBy != 0)
			{
				eligible++;
			}
		}

		Eligible = eligible;
	}

	/// <summary>Writes the visible set and the shadow set to the nodes, starting each fade.</summary>
	private static void Apply()
	{
		if (Engine_LevelStaticLighting.HasActiveBakedLights)
		{
			ApplyCoupledMasksAndAtlas();
			return;
		}
		int casting = 0;
		int wanted = 0;
		for (int i = 0; i < _count; i++)
		{
			ref Fixture f = ref _fixtures[i];
			Light3D light = f.Node;
			bool show = f.VisibleBy != 0 && f.RuntimeActive;
			if (!f.RuntimeActive)
			{
				if (f.Shown || light.Visible)
				{
					light.Visible = false;
					f.Shown = false;
				}
				if (f.Casting || light.ShadowEnabled)
				{
					light.ShadowOpacity = 0.0f;
					light.ShadowEnabled = false;
					f.Casting = false;
				}

				_visibilityTarget.Remove(light);
				VisibilityLevel.Remove(light);
				continue;
			}
			else if (f.InFrustumBy == 0)
			{
				// Strict off-camera culling: any placed light outside every active camera frustum
				// is turned off immediately (`Visible = false`, `LightEnergy = 0`) with zero hold or fade linger.
				if (f.Shown || light.Visible)
				{
					light.LightEnergy = 0.0f;
					light.Visible = false;
					f.Shown = false;
				}

				_visibilityTarget.Remove(light);
				VisibilityLevel.Remove(light);

				if (f.Casting || light.ShadowEnabled)
				{
					light.ShadowOpacity = 0.0f;
					light.ShadowEnabled = false;
					f.Casting = false;
				}

				_fading.Remove(light);
				continue;
			}
			else if (show)
			{
				if (!f.Shown)
				{
					float startLevel = light.Visible && VisibilityLevel.TryGetValue(light, out float existing)
						? existing
						: 0.0f;
					VisibilityLevel[light] = startLevel;
					light.LightEnergy = f.BaseEnergy * startLevel;
					if (!light.Visible)
					{
						light.Visible = true;
					}
					f.Shown = true;
					_visibilityTarget[light] = 1.0f;
				}
				else if (VisibilityLevel.TryGetValue(light, out float cur) && cur < 1.0f)
				{
					_visibilityTarget[light] = 1.0f;
				}
			}
			else if (f.Shown)
			{
				if (!VisibilityLevel.ContainsKey(light))
				{
					VisibilityLevel[light] = 1.0f;
				}

				_visibilityTarget[light] = 0.0f;
			}

			if (f.WantedBy != 0)
			{
				wanted++;
				casting++;
				uint desiredMask = Engine_LevelLights.CasterMaskOf(
					includeDynamicEntities: !f.FloatingAmbient || f.Authored,
					isIndoorLight: f.IndoorBit,
					includeStaticWorld: !f.Omni && f.Authored,
					isOutdoorLight: f.OutdoorBit);

				if (f.ShadowMask != desiredMask)
				{
					light.ShadowCasterMask = desiredMask;
					f.ShadowMask = desiredMask;
				}

				// Its map is about to render, unless the lite shaders are built without shadow sampling (lite_shadowless).
				if (!f.Casting && Refii.Models.Engine_ShaderSpecialisation.ShadowCast("a placed light"))
				{
					light.ShadowOpacity = 0.0f;
					light.ShadowEnabled = true;
					f.Casting = true;
				}

				ApplyMode(light, f.Omni);
				_fading[light] = 1.0f;
			}
			else if (f.Casting)
			{
				_fading[light] = 0.0f;
			}
		}

		Casting = casting;
		_wantedCount = wanted;
		if (casting > 0)
		{
			EnsurePositionalAtlasAllocated(Engine.GetMainLoop() is SceneTree tree ? tree.Root : null);
			EnsurePositionalAtlasAllocated(Refii.Core.Engine_Views.FirstViewport);
			EnsurePositionalAtlasAllocated(Refii.Core.Engine_Views.SecondViewport);
		}
	}

	/// <summary>
	/// One view's visible lights: strictly those within <see cref="MaxLightDistance"/> whose light
	/// sphere <c>(f.At, f.Range)</c> intersects the camera frustum (<see cref="SphereInView"/>).
	/// Off-camera lights are never eligible. With a <see cref="LightBudget"/>, the nearest in-frustum
	/// lights fill it, keeping already-visible on-screen lights within <see cref="LightSlack"/>.
	/// </summary>
	/// <summary>
	/// Ascending sort key weighting squared distance inversely against fixture energy and reach
	/// so bright nearby lights win budget slots over dim closer-by accents. Pure.
	/// </summary>
	public static float ComputePerceptualLightSortKey(float distanceMetres, float baseEnergy, float range) =>
		MathF.Max(distanceMetres * distanceMetres, 1.0f) / MathF.Max(baseEnergy * MathF.Max(range, 0.5f), 1e-4f);

	/// <summary>
	/// Conservative outdoor daylight cull for far (&gt; 35 m) weak fixtures whose attenuated
	/// contribution falls below 0.8% of direct midday sun. Never touches night, dusk, interiors,
	/// or indoor fixtures. Pure.
	/// </summary>
	public static bool IsLightPerceptuallyNegligibleInDaylight(
		float distanceMetres,
		float baseEnergy,
		float range,
		bool isIndoorLight,
		bool levelInterior,
		float sunEnergy)
	{
		if (levelInterior || isIndoorLight || sunEnergy < 1.5f || distanceMetres <= 35.0f)
		{
			return false;
		}

		float effective = (baseEnergy * MathF.Max(range, 0.5f)) / MathF.Max(distanceMetres * distanceMetres, 1.0f);
		return effective < (sunEnergy * 0.008f);
	}

	private static void ChooseVisible(int view, Vector3 eye, Plane[] frustum, bool viewerIndoors, uint heroZone, ulong nowMs)
	{
		byte bit = (byte)(1 << view);
		bool interior = Engine_LightingFrame.CurrentInterior;
		float sunEnergy = Engine_LightingFrame.CurrentSunEnergy;
		int n = 0;
		for (int i = 0; i < _count; i++)
		{
			ref Fixture f = ref _fixtures[i];
			if (!f.InTree || !f.RuntimeActive)
			{
				continue;
			}

			bool isIndoorLight = f.IndoorBit;
			if (ShouldCullForBuildingZone(viewerIndoors, interior, isIndoorLight, f.Zone, heroZone))
			{
				continue;
			}

			float distance = eye.DistanceTo(f.At);
			float maxDist = f.FadeEnd < float.MaxValue ? f.FadeEnd : MaxLightDistance + f.Range;
			if (distance > maxDist)
			{
				continue;
			}

			if (IsLightPerceptuallyNegligibleInDaylight(distance, f.BaseEnergy, f.Range, isIndoorLight, interior, sunEnergy))
			{
				continue;
			}

			if (ShouldCullLightByHiZ(distance, f.Range, IsFixtureOccludedByOracle(f.VisibilitySlot)))
			{
				continue;
			}

			if (frustum.Length >= 6 && !IsPlacedLightEligibleForView(frustum, frustum.Length, f.At, f.Range))
			{
				continue;
			}

			f.InFrustumBy |= bit;
			LightSeenOf(ref f, view) = nowMs;

			if (LightsEnabled && f.BaseEnergy > 0.0001f && Refii.Renderer.Mobile.MobileNoSpotLights.Shown(f.Omni, Refii.Renderer.Mobile.MobileNoSpotLights.Active))
			{
				_candidates[n++] = new Candidate
				{
					Fixture = i,
					Key = ComputePerceptualLightSortKey(distance, f.BaseEnergy, f.Range),
				};
			}
		}

		if (LightBudget <= 0 || n <= LightBudget)
		{
			for (int c = 0; c < n; c++)
			{
				_fixtures[_candidates[c].Fixture].VisibleBy |= bit;
			}

			return;
		}

		Array.Sort(_candidates, 0, n, CandidateOrder.Instance);
		int taken = 0;
		int reach = Math.Min(n, LightBudget + LightSlack);
		for (int c = 0; c < reach && taken < LightBudget; c++)
		{
			ref Fixture f = ref _fixtures[_candidates[c].Fixture];
			if (f.Shown && (f.VisibleBy & bit) == 0)
			{
				f.VisibleBy |= bit;
				taken++;
			}
		}

		for (int c = 0; c < n && taken < LightBudget; c++)
		{
			ref Fixture f = ref _fixtures[_candidates[c].Fixture];
			if ((f.VisibleBy & bit) == 0)
			{
				f.VisibleBy |= bit;
				taken++;
			}
		}
	}

	/// <summary>
	/// One view's shadow set: strictly in-frustum and visible in this view, allowed to cast, within
	/// <see cref="MaxShadowDistance"/> of its eye, with a dynamic caster in reach, scored from its
	/// player's position.
	/// </summary>
	private static void ChooseShadowed(int view, Vector3 eye, Vector3 refPos, Plane[] frustum, bool viewerIndoors,
		uint heroZone, ulong nowMs, int maxShadows)
	{
		_ = frustum;
		byte bit = (byte)(1 << view);
		bool remaster = Engine_LevelLights.PlacedShadowsEnabled;
		bool interior = Engine_LightingFrame.CurrentInterior;
		int n = 0;
		for (int i = 0; i < _count; i++)
		{
			ref Fixture f = ref _fixtures[i];
			if (!f.InTree || (f.VisibleBy & bit) == 0 || (f.InFrustumBy & bit) == 0)
			{
				continue;
			}

			if (!remaster && !f.Authored)
			{
				continue;
			}

			// Floating ambient fill volumes have no physical source, so dynamic casters (hero/NPCs/dog)
			// must not cast live cubemap shadows or black out the room when running through them.
			// Static architecture, windows, and doorways remain shadowed via `fable_static_shadow_atlas`.
			if (f.FloatingAmbient && !f.Authored)
			{
				continue;
			}

			bool isIndoorLight = f.IndoorBit;
			if (ShouldCullForBuildingZone(viewerIndoors, interior, isIndoorLight, f.Zone, heroZone))
			{
				continue;
			}

			float eyeDist = eye.DistanceTo(f.At);
			if (eyeDist > MaxShadowDistance)
			{
				continue;
			}

			if (ShouldCullLightByHiZ(eyeDist, f.Range, IsFixtureOccludedByOracle(f.VisibilitySlot)))
			{
				continue;
			}

			ShadowSeenOf(ref f, view) = nowMs;

			// Dynamic entity presence gating: static world shadows and volumetric shafts for both omni
			// and spot lights are served by `fable_static_shadow_atlas`, so placed lights only need live
			// Godot shadow maps when a dynamic character/entity caster is inside their radius.
			float casterRadius = f.Casting ? f.Range + 1.5f : f.Range;
			if (!Refii.Game.GameEntities.HasDynamicCasterNear(f.At, casterRadius))
			{
				continue;
			}

			float score = ScoreDynamicEntityShadowLight(
				f.At,
				refPos,
				f.Range,
				f.BaseEnergy,
				viewerIndoors,
				interior,
				isIndoorLight,
				f.Zone,
				heroZone,
				f.Casting,
				f.FloatingAmbient && !f.Authored);
			if (score >= float.MaxValue)
			{
				continue;
			}

			f.ScoredBy |= bit;
			_candidates[n++] = new Candidate { Fixture = i, Key = score };
		}

		if (n == 0)
		{
			return;
		}

		Array.Sort(_candidates, 0, n, CandidateOrder.Instance);

		// STICKY: a fixture holding a map keeps it while it ranks within the budget plus Slack.
		int taken = 0;
		int reach = Math.Min(n, SaturatingAdd(maxShadows, Slack));
		for (int c = 0; c < reach && taken < maxShadows; c++)
		{
			ref Fixture f = ref _fixtures[_candidates[c].Fixture];
			if (f.Casting && TargetOf(f.Node) > 0.5f && (f.WantedBy & bit) == 0)
			{
				f.WantedBy |= bit;
				taken++;
			}
		}

		for (int c = 0; c < n && taken < maxShadows; c++)
		{
			ref Fixture f = ref _fixtures[_candidates[c].Fixture];
			if ((f.WantedBy & bit) == 0)
			{
				f.WantedBy |= bit;
				taken++;
			}
		}
	}

	/// <summary>Steps every map and light visibility transition toward its target opacity/energy.</summary>
	private static void Fade(float delta)
	{
		if (Engine_LevelStaticLighting.HasActiveBakedLights)
		{
			StepCoupledFadesAndSyncTable(delta);
			return;
		}

		float step = delta / FadeSeconds;
		float fadeInStep = delta / FadeInSeconds;
		if (_visibilityTarget.Count != 0)
		{
			_settled.Clear();
			foreach (KeyValuePair<Light3D, float> pair in _visibilityTarget)
			{
				Light3D light = pair.Key;
				if (!GodotObject.IsInstanceValid(light))
				{
					_settled.Add(light);
					VisibilityLevel.Remove(light);
					continue;
				}

				float cur = VisibilityLevel.TryGetValue(light, out float v) ? v : (light.Visible ? 1.0f : 0.0f);
				float next = Mathf.MoveToward(cur, pair.Value, pair.Value > cur ? fadeInStep : step);
				VisibilityLevel[light] = next;
				light.LightEnergy = BaseEnergyOf(light) * next;
				if (next == pair.Value)
				{
					if (pair.Value <= 0.0f)
					{
						light.Visible = false;
					}

					VisibilityLevel.Remove(light);
					_settled.Add(light);
				}
			}

			foreach (Light3D light in _settled)
			{
				_visibilityTarget.Remove(light);
			}
		}

		if (_fading.Count == 0)
		{
			return;
		}

		_settled.Clear();
		foreach (KeyValuePair<Light3D, float> pair in _fading)
		{
			Light3D light = pair.Key;
			if (!GodotObject.IsInstanceValid(light))
			{
				_settled.Add(light);
				continue;
			}

			float next = Mathf.MoveToward(light.ShadowOpacity, pair.Value, step);
			if (next != light.ShadowOpacity)
			{
				light.ShadowOpacity = next;
			}

			if (next == pair.Value)
			{
				if (pair.Value <= 0.0f && light.ShadowEnabled)
				{
					light.ShadowEnabled = false;
				}

				_settled.Add(light);
			}
		}

		foreach (Light3D light in _settled)
		{
			_fading.Remove(light);
		}
	}

	/// <summary>Result of a single frame's energy-conserving coupled dynamic/baked lighting evaluation. Pure.</summary>
	public readonly record struct CoupledLightStepResult(
		float NextDynamicShare,
		bool GodotVisible,
		float GodotEnergy,
		bool GodotShadowEnabled,
		float GodotShadowOpacity,
		float BakedEnergy,
		float BakedShadowFade,
		float BakedAtlasScale,
		float NextDynamicProgress = 0.0f);

	/// <summary>
	/// Evaluates one frame of the perceptually smooth, energy-conserving crossfade (<see cref="CoupledFadeInSeconds"/> = 0.75s in,
	/// <see cref="CoupledFadeOutSeconds"/> = 0.45s out) between a coupled live Godot <see cref="Light3D"/> (casting dynamic
	/// entity shadows) and its <see cref="Engine_BakedLightTable"/> slot, keeping <c>GodotEnergy + BakedEnergy == BaseEnergy * flicker</c>. Pure.
	/// </summary>
	public static CoupledLightStepResult EvaluateCoupledBudgetStep(
		float currentDynamicProgress,
		bool selectedDynamic,
		bool isBakedLight,
		bool guestActive,
		bool bakedVisible,
		float baseEnergy,
		float flickerRatio,
		float eyeDist,
		float lightRange,
		float maxBakedLightRange,
		float maxBakedShadowRange,
		float rawAtlasScale,
		float deltaSeconds)
	{
		float safeBase = MathF.Max(baseEnergy, 0.0f);
		float safeFlicker = MathF.Max(flickerRatio, 0.0f);
		float targetShare = (guestActive && selectedDynamic) ? 1.0f : 0.0f;
		float clampedProgress = Math.Clamp(currentDynamicProgress, 0.0f, 1.0f);
		float duration = targetShare > clampedProgress ? CoupledFadeInSeconds : CoupledFadeOutSeconds;
		float step = deltaSeconds > 0.0f ? deltaSeconds / duration : 1.0f;
		float nextProgress = Mathf.MoveToward(clampedProgress, targetShare, step);

		if (!isBakedLight)
		{
			bool dynVis = guestActive && (bakedVisible || nextProgress > 0.001f);
			return new CoupledLightStepResult(
				NextDynamicShare: nextProgress,
				GodotVisible: dynVis,
				GodotEnergy: dynVis ? safeBase * (bakedVisible ? 1.0f : nextProgress) * safeFlicker : 0.0f,
				GodotShadowEnabled: guestActive && nextProgress > 0.001f,
				GodotShadowOpacity: guestActive && nextProgress > 0.001f ? nextProgress : 0.0f,
				BakedEnergy: 0.0f,
				BakedShadowFade: 0.0f,
				BakedAtlasScale: -1.0f,
				NextDynamicProgress: nextProgress);
		}

		// Perceptual curve: keep ShadowOpacity = 1.0 so unshadowed baked energy (1 - share) + dynamic energy (share)
		// sums to 1.000 everywhere, while shadowed regions darken smoothly without quadratic slam.
		float smooth = nextProgress * nextProgress * (3.0f - (2.0f * nextProgress));
		float inv = 1.0f - smooth;
		float dynamicShare = Math.Clamp(1.0f - (inv * inv), 0.0f, 1.0f);

		bool godotVisible = guestActive && dynamicShare > 0.001f;
		float godotEnergy = godotVisible ? safeBase * dynamicShare * safeFlicker : 0.0f;
		bool godotShadow = godotVisible;
		float godotShadowOpacity = godotShadow ? 1.0f : 0.0f;

		float bakedDistFade = bakedVisible
			? Math.Clamp((maxBakedLightRange + lightRange - eyeDist) / 12.0f, 0.0f, 1.0f)
			: 0.0f;
		float bakedShadowFade = (bakedVisible && maxBakedShadowRange > 0.01f)
			? Math.Clamp((maxBakedShadowRange + lightRange - eyeDist) / 10.0f, 0.0f, 1.0f)
			: 0.0f;
		float bakedEnergy = bakedVisible
			? safeBase * (1.0f - dynamicShare) * bakedDistFade * safeFlicker
			: 0.0f;
		float bakedAtlasScale = (rawAtlasScale > 0.0f && bakedShadowFade > 0.001f) ? rawAtlasScale : -1.0f;

		return new CoupledLightStepResult(
			NextDynamicShare: dynamicShare,
			GodotVisible: godotVisible,
			GodotEnergy: godotEnergy,
			GodotShadowEnabled: godotShadow,
			GodotShadowOpacity: godotShadowOpacity,
			BakedEnergy: bakedEnergy,
			BakedShadowFade: bakedShadowFade,
			BakedAtlasScale: bakedAtlasScale,
			NextDynamicProgress: nextProgress);
	}

	/// <summary>
	/// Single coupled dynamic + baked selection pass when `.lgi` v5 baked lights are active:
	/// top <c>N = MaxDynamicEntityShadowLights</c> lights with nearby dynamic casters win both
	/// live Godot illumination and live cubemap shadows (<see cref="OmniLight3D.ShadowMode.Cube"/>),
	/// while all remaining lights execute in <see cref="Engine_BakedLightTable"/>.
	/// </summary>
	private static void ChooseCoupledDynamicAndBaked(int views, ulong nowMs)
	{
		bool interior = Engine_LightingFrame.CurrentInterior;
		int maxDynamic = Budget > 0 ? Budget : MaxDynamicEntityShadowLights;
		bool remasterShadows = Engine_LevelLights.PlacedShadowsEnabled;

		int dynCandCount = 0;
		for (int i = 0; i < _count; i++)
		{
			ref Fixture f = ref _fixtures[i];
			f.BakedVisible = false;
			f.DynamicTarget = 0.0f;
			f.EyeDist = float.MaxValue;
			if (!f.InTree || !f.GuestActive || f.BaseEnergy <= 1e-5f ||
			    Refii.Core.Engine_CullingAudit.IsNodeFrozenHidden(f.Node.GetInstanceId()))
			{
				continue;
			}

			if (!LightsEnabled || !Refii.Renderer.Mobile.MobileNoSpotLights.Shown(f.Omni, Refii.Renderer.Mobile.MobileNoSpotLights.Active))
			{
				continue;
			}

			float minEyeDist = float.MaxValue;
			bool anyViewZoneValid = false;
			for (int v = 0; v < views; v++)
			{
				uint viewZone = ZoneOfView(v);
				bool viewerIndoors = interior || Engine_LightZones.IsIndoors(viewZone);
				if (!ShouldCullForBuildingZone(viewerIndoors, interior, f.IndoorBit, f.Zone, viewZone))
				{
					anyViewZoneValid = true;
					float d = _views[v].GlobalPosition.DistanceTo(f.At);
					if (d < minEyeDist)
					{
						minEyeDist = d;
					}
				}
			}

			if (!anyViewZoneValid)
			{
				continue;
			}

			f.EyeDist = minEyeDist;
			Refii.Core.Engine_VisibilityOracle.VisibilityTier visTier = f.VisibilitySlot >= 0
				? Refii.Core.Engine_VisibilityOracle.Query(f.VisibilitySlot)
				: Refii.Core.Engine_VisibilityOracle.VisibilityTier.VisibleNear;

			bool nearEye = NearEligible(minEyeDist, f.Range);
			if (visTier == Refii.Core.Engine_VisibilityOracle.VisibilityTier.FrustumCulled && !nearEye)
			{
				continue;
			}

			if (ShouldCullLightByHiZ(minEyeDist, f.Range, visTier == Refii.Core.Engine_VisibilityOracle.VisibilityTier.Occluded))
			{
				continue;
			}

			bool isBaked = f.BakedSlot >= 0;
			float maxReach = isBaked
				? (MaxBakedLightDistance + f.Range)
				: (f.FadeEnd < float.MaxValue ? f.FadeEnd : MaxLightDistance + f.Range);
			if (minEyeDist > maxReach)
			{
				continue;
			}

			f.BakedVisible = true;
			f.InFrustumBy = 1;
			f.VisibleBy = 1;
			LightSeenOf(ref f, 0) = nowMs;

			if (!isBaked)
			{
				// FullyDynamic lights (spells, unbaked movers) remain active outside the baked limit.
				f.DynamicTarget = 1.0f;
			}

			if (maxDynamic <= 0 || (!remasterShadows && !f.Authored) || (f.FloatingAmbient && !f.Authored))
			{
				continue;
			}

			if (minEyeDist > MaxShadowDistance + f.Range)
			{
				continue;
			}

			bool hadDynHold = f.DynamicTarget > 0.5f || f.DynamicShare > 0.25f;
			float casterRadius = hadDynHold ? f.Range + 1.5f : f.Range;
			if (!Refii.Game.GameEntities.HasDynamicCasterNear(f.At, casterRadius))
			{
				continue;
			}

			float bestScore = float.MaxValue;
			for (int v = 0; v < views; v++)
			{
				Vector3 eye = _views[v].GlobalPosition;
				Vector3 refPos = (v == 0 ? Refii.Game.GameEntities.HeroPosition : Refii.Game.GameEntities.PlayerTwoPosition) ?? eye;
				uint viewZone = ZoneOfView(v);
				bool viewerIndoors = interior || Engine_LightZones.IsIndoors(viewZone);
				float score = ScoreDynamicEntityShadowLight(
					f.At,
					refPos,
					f.Range,
					f.BaseEnergy,
					viewerIndoors,
					interior,
					f.IndoorBit,
					f.Zone,
					viewZone,
					hadDynHold,
					isFloatingAmbient: false);
				if (score < bestScore)
				{
					bestScore = score;
				}
			}

			if (bestScore >= float.MaxValue)
			{
				continue;
			}

			f.ScoredBy = 1;
			if (dynCandCount < _candidates.Length)
			{
				_candidates[dynCandCount++] = new Candidate { Fixture = i, Key = bestScore };
			}
		}

		Eligible = dynCandCount;
		if (dynCandCount > 0 && maxDynamic > 0)
		{
			if (dynCandCount > 1)
			{
				Array.Sort(_candidates, 0, dynCandCount, CandidateOrder.Instance);
			}

			int taken = 0;
			int slackReach = Math.Min(dynCandCount, SaturatingAdd(maxDynamic, 2));
			for (int c = 0; c < slackReach && taken < maxDynamic; c++)
			{
				ref Fixture f = ref _fixtures[_candidates[c].Fixture];
				if ((f.DynamicTarget > 0.5f || f.DynamicShare > 0.25f) && f.WantedBy == 0)
				{
					f.WantedBy = 1;
					f.DynamicTarget = 1.0f;
					taken++;
				}
			}

			for (int c = 0; c < dynCandCount && taken < maxDynamic; c++)
			{
				ref Fixture f = ref _fixtures[_candidates[c].Fixture];
				if (f.WantedBy == 0)
				{
					f.WantedBy = 1;
					f.DynamicTarget = 1.0f;
					taken++;
				}
			}
		}
	}

	private static void ApplyCoupledMasksAndAtlas()
	{
		int casting = 0;
		for (int i = 0; i < _count; i++)
		{
			ref Fixture f = ref _fixtures[i];
			if (f.WantedBy == 0)
			{
				continue;
			}

			casting++;
			uint desiredMask = Engine_LevelLights.CasterMaskOf(
				includeDynamicEntities: !f.FloatingAmbient || f.Authored,
				isIndoorLight: f.IndoorBit,
				includeStaticWorld: !f.Omni && f.Authored,
				isOutdoorLight: f.OutdoorBit);
			if (f.ShadowMask != desiredMask)
			{
				f.Node.ShadowCasterMask = desiredMask;
				f.ShadowMask = desiredMask;
			}

			ApplyMode(f.Node, f.Omni);
		}

		Casting = casting;
		_wantedCount = casting;
		CoupledDynamicLightCount = casting;
		if (casting > 0)
		{
			EnsurePositionalAtlasAllocated(Engine.GetMainLoop() is SceneTree tree ? tree.Root : null);
			EnsurePositionalAtlasAllocated(Refii.Core.Engine_Views.FirstViewport);
			EnsurePositionalAtlasAllocated(Refii.Core.Engine_Views.SecondViewport);
		}
	}

	/// <summary>
	/// Returns true when a coupled fixture is dark, culled, and completely settled so per-frame fade sync
	/// can skip native interop and light-table locks cleanly. Pure.
	/// </summary>
	public static bool ShouldFastSkipSettledFixture(
		bool bakedVisible,
		float dynamicTarget,
		float dynamicProgress,
		bool shown,
		bool casting,
		float lastBakedEnergy) =>
		!bakedVisible &&
		dynamicTarget <= 0.5f &&
		dynamicProgress <= 0.0f &&
		!shown &&
		!casting &&
		lastBakedEnergy <= 0.0f;

	private static void StepCoupledFadesAndSyncTable(float delta)
	{
		int activeBaked = 0;
		bool outdoorActive = false;
		bool indoorActive = false;
		int shadowSkipped = 0;
		int coupledDynamic = 0;

		for (int i = 0; i < _count; i++)
		{
			ref Fixture f = ref _fixtures[i];
			if (ShouldFastSkipSettledFixture(
				    f.BakedVisible, f.DynamicTarget, f.DynamicProgress, f.Shown, f.Casting, f.LastBakedEnergy))
			{
				continue;
			}

			if (!GodotObject.IsInstanceValid(f.Node))
			{
				continue;
			}

			bool isBaked = f.BakedSlot >= 0;
			float flicker = Engine_LightFlicker.GetFlickerFactor(f.Node);
			if (f.TableSlot < 0)
			{
				f.TableSlot = Engine_LightTable.SlotOf(f.Node);
			}

			Vector4 atlasRect;
			float statedRange;
			if (!Engine_LightTable.TryGetSlotData(f.TableSlot, f.Node, f.Range, out statedRange, out atlasRect))
			{
				statedRange = f.Range;
				atlasRect = Vector4.Zero;
			}

			CoupledLightStepResult step = EvaluateCoupledBudgetStep(
				f.DynamicProgress,
				selectedDynamic: f.DynamicTarget > 0.5f,
				isBakedLight: isBaked,
				f.GuestActive,
				f.BakedVisible,
				f.BaseEnergy,
				flicker,
				f.EyeDist,
				f.Range,
				MaxBakedLightDistance,
				MaxBakedShadowDistance,
				atlasRect.Z,
				delta);

			f.DynamicProgress = step.NextDynamicProgress;
			f.DynamicShare = step.NextDynamicShare;
			if (f.Shown != step.GodotVisible)
			{
				if (f.Node.Visible != step.GodotVisible)
				{
					f.Node.Visible = step.GodotVisible;
				}
				f.Shown = step.GodotVisible;
				if (!step.GodotVisible)
				{
					f.LastGodotEnergy = -1f;
				}
			}

			if (step.GodotVisible && MathF.Abs(f.LastGodotEnergy - step.GodotEnergy) > 1e-4f)
			{
				f.Node.LightEnergy = step.GodotEnergy;
				f.LastGodotEnergy = step.GodotEnergy;
			}

			bool allowShadows = step.GodotShadowEnabled && Refii.Models.Engine_ShaderSpecialisation.ShadowCast("a placed light");
			if (f.Casting != allowShadows)
			{
				if (f.Node.ShadowEnabled != allowShadows)
				{
					f.Node.ShadowEnabled = allowShadows;
				}
				f.Casting = allowShadows;
				if (!allowShadows)
				{
					f.LastGodotShadowOpacity = -1f;
				}
			}

			if (allowShadows && MathF.Abs(f.LastGodotShadowOpacity - step.GodotShadowOpacity) > 1e-4f)
			{
				f.Node.ShadowOpacity = step.GodotShadowOpacity;
				f.LastGodotShadowOpacity = step.GodotShadowOpacity;
			}

			if (step.GodotVisible && step.GodotShadowEnabled)
			{
				coupledDynamic++;
			}

			if (isBaked)
			{
				if (step.BakedEnergy > 1e-5f)
				{
					activeBaked++;
					int zoneInt = Math.Clamp((int)MathF.Round(f.ZoneMaskFloat), 0, 3);
					if (zoneInt != 2) outdoorActive = true;
					if (zoneInt != 1) indoorActive = true;
					if (step.BakedAtlasScale <= 0.0f)
					{
						shadowSkipped++;
					}

					if (MathF.Abs(f.LastBakedEnergy - step.BakedEnergy) > 1e-5f ||
					    MathF.Abs(f.LastBakedShadowFade - step.BakedShadowFade) > 1e-4f ||
					    MathF.Abs(f.LastStatedRange - statedRange) > 1e-3f ||
					    f.LastAtlasRect != atlasRect)
					{
						f.LastBakedEnergy = step.BakedEnergy;
						f.LastBakedShadowFade = step.BakedShadowFade;
						f.LastStatedRange = statedRange;
						f.LastAtlasRect = atlasRect;
						Engine_BakedLightTable.UpdateSlot(
							f.BakedSlot,
							f.At,
							f.Range,
							f.LinearColor,
							step.BakedEnergy,
							statedRange,
							atlasRect,
							!f.Omni,
							f.SpotDir,
							f.SpotCosHalfAngle,
							f.SoftCoreRadius,
							f.ZoneMaskFloat,
							step.BakedShadowFade);
					}
				}
				else if (f.LastBakedEnergy > 0.0f)
				{
					f.LastBakedEnergy = 0.0f;
					f.LastBakedShadowFade = 0.0f;
					Engine_BakedLightTable.ZeroSlot(f.BakedSlot);
				}
			}
		}

		ActiveBakedLightCount = activeBaked;
		ShadowSkippedBakedLightCount = shadowSkipped;
		CoupledDynamicLightCount = coupledDynamic;
		Engine_BakedLightTable.FlushIfDirty();
		int activeZoneMask = (outdoorActive ? 1 : 0) | (indoorActive ? 2 : 0);
		Engine_LevelStaticLighting.SetBakedLightGridActive(activeBaked > 0, activeZoneMask);
	}

	/// <summary>
	/// The sticky pick over a ranked list, best first: a holder within <paramref name="budget"/> +
	/// <paramref name="slack"/> keeps its place, the rest of the budget fills from the top.
	/// Returns how many were chosen; <paramref name="chosen"/> is written for every rank.
	/// </summary>
	public static int SelectSticky(ReadOnlySpan<bool> holding, int budget, int slack, Span<bool> chosen)
	{
		int n = holding.Length;
		chosen.Slice(0, n).Clear();
		int taken = 0;
		int reach = Math.Min(n, SaturatingAdd(budget, slack));
		for (int i = 0; i < reach && taken < budget; i++)
		{
			if (holding[i])
			{
				chosen[i] = true;
				taken++;
			}
		}

		for (int i = 0; i < n && taken < budget; i++)
		{
			if (!chosen[i])
			{
				chosen[i] = true;
				taken++;
			}
		}

		return taken;
	}

	/// <summary>
	/// Whether a placed light should be culled because of building-zone boundaries:
	/// Only culls indoor lights belonging to a DIFFERENT enclosed building when the viewer is inside
	/// a town building (<c>viewerIndoors &amp;&amp; !isInteriorLevel</c>), because all town building
	/// interiors share <see cref="Engine_LightZones.IndoorMask"/>. Never culls outdoor lights when
	/// indoors (visible through windows/doors) or indoor lights by height/distance hacks.
	/// </summary>
	public static bool ShouldCullForBuildingZone(
		bool viewerIndoors,
		bool isInteriorLevel,
		bool isIndoorLight,
		uint lightZone,
		uint heroZone)
	{
		if (isInteriorLevel || !viewerIndoors || !isIndoorLight)
		{
			return false;
		}

		if (lightZone != 0u && lightZone != Refii.Models.Engine_ClassicZones.Outdoors &&
			heroZone != 0u && heroZone != Refii.Models.Engine_ClassicZones.Outdoors &&
			lightZone != heroZone)
		{
			return true;
		}

		return false;
	}

	/// <summary>
	/// Scores a placed light for the dynamic moving entity shadow budget (<see cref="MaxDynamicEntityShadowLights"/>).
	/// Lower score is better; <see cref="float.MaxValue"/> means the light cannot cast a shadow from the player.
	/// Accounts for indoor/outdoor zone isolation and vertical floor separation so lights on the player's own
	/// floor and room always win over lights on an upper/lower floor or behind building walls.
	/// </summary>
	public static float ScoreDynamicEntityShadowLight(
		Vector3 lightPosition,
		Vector3 referencePosition,
		float range,
		float baseEnergy,
		bool viewerIndoors,
		bool isInteriorLevel,
		bool isIndoorLight,
		uint lightZone,
		uint heroZone,
		bool alreadyDynamic = false,
		bool isFloatingAmbient = false)
	{
		if (!isInteriorLevel)
		{
			if (viewerIndoors && !isIndoorLight && lightZone == Refii.Models.Engine_ClassicZones.Outdoors)
			{
				return float.MaxValue;
			}

			if (!viewerIndoors && isIndoorLight)
			{
				return float.MaxValue;
			}

			if (viewerIndoors &&
				lightZone != 0u && lightZone != Refii.Models.Engine_ClassicZones.Outdoors &&
				heroZone != 0u && heroZone != Refii.Models.Engine_ClassicZones.Outdoors &&
				lightZone != heroZone)
			{
				return float.MaxValue;
			}
		}

		float refDist = referencePosition.DistanceTo(lightPosition);
		float effectiveDist = refDist;

		// Lights whose reach does not even reach the player cannot cast a strong player shadow.
		if (refDist > range + 1.5f)
		{
			effectiveDist += (refDist - range) * 6.0f;
		}

		// Floor separation guard: a player's feet sit at referencePosition.Y and lights on the same
		// floor hang between -0.5m and +4.2m relative to the floor. Lights below the floor (dy < -0.5m)
		// or on an upper story (dy > +4.2m) are separated by a ceiling/floor slab and receive a strong
		// penalty so same-floor lights always win the dynamic shadow slots.
		float dy = lightPosition.Y - referencePosition.Y;
		if (dy < -0.5f)
		{
			effectiveDist += (-0.5f - dy) * 25.0f;
		}
		else if (dy > 4.2f)
		{
			effectiveDist += (dy - 4.2f) * 25.0f;
		}

		if (isFloatingAmbient)
		{
			// Floating ambient fill volumes never cast dynamic character shadows; static walls,
			// windows, and doorways remain shadowed via `fable_static_shadow_atlas`.
			return float.MaxValue;
		}

		float clampedEnergy = Mathf.Clamp(baseEnergy, 0.5f, 3.0f);
		float clampedRange = Mathf.Clamp(range, 2.0f, 8.0f);
		float weight = Mathf.Pow(clampedEnergy * clampedRange, 0.25f);
		float score = effectiveDist / weight;
		if (alreadyDynamic)
		{
			score -= 0.75f;
		}

		return score;
	}

}
