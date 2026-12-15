using System;
using System.Collections.Generic;
using Godot;
using Refii.Gdb;
using Refii.Host;
using Refii.Level;

namespace Refii.Lighting;

public static partial class Engine_LevelLights
{

	/// <summary>
	/// The light an entity states, or none.
	/// </summary>
	/// <remarks>
	/// Read through the cross-file parent walk for the same reason the FX walk uses it: a level's
	/// placements inherit from shared templates that live in other .gdb files, and a component
	/// def states only what it overrides. A light that states nothing but a Colour inherits its
	/// Range, Intensity and type from the template it descends from.
	/// </remarks>
	public static bool TryRead(uint entity, List<GdbView> views, out LightPlacement light)
	{
		light = default;

		if (Engine_LevelFx.Inherited(views, entity, GraphicAppearanceLightComponent,
				GdbFieldType.Reference) is not { Raw: not 0 and not Engine_LevelFx.Null } hop)
		{
			return false;
		}

		uint component = hop.Raw;

		// LIGHTTYPE FIRST, because it is the gate. `sub_825C2108` builds nothing for type 0, and
		// type 0 is the constructor default — so an entity carrying a light component that never
		// states a type carries no light, and emitting one anyway would put a stray point light
		// at the origin of every such entity.
		int type = ReadInt(views, component, LightType, 0);
		if (type != LightTypePoint && type != LightTypeSpot)
		{
			return false;
		}

		// Fable 3 SpriteOnly lights draw a halo/sprite without emitting scene illumination.
		if (ReadBool(views, component, SpriteOnly, false))
		{
			return false;
		}

		float range = ReadFloat(views, component, Range, 0.0f);
		if (!float.IsFinite(range) || range <= 0.0f)
		{
			return false;
		}

		// The three channels are INTS here, not the floats every theme colour uses. The guest
		// reads them with `sub_823BF820` — the same getter it uses for LightType — at
		// 825c0d08/0d1c/0d30, and the shipped records agree: a light colour reads
		// `Red int 255, Green int 199, Blue int 63`. Asking for a float would find nothing and
		// leave every fixture white.
		var colour = new Vector3(1.0f, 1.0f, 1.0f);
		if (Engine_LevelFx.Inherited(views, component, Colour, GdbFieldType.Reference) is
			{ Raw: not 0 and not Engine_LevelFx.Null } colourRef)
		{
			colour = new Vector3(
				ReadInt(views, colourRef.Raw, Red, 255) * (1.0f / 255.0f),
				ReadInt(views, colourRef.Raw, Green, 255) * (1.0f / 255.0f),
				ReadInt(views, colourRef.Raw, Blue, 255) * (1.0f / 255.0f));
		}

		// A light that names no dummy still has a home: the entity's own origin. That is the
		// AttachToEntityPosition branch of `sub_821E44F0` — `if (*(_BYTE *)(result + 120))`,
		// which is component+132 measured from the component base, since that function's argument
		// is comp+12.
		bool atEntity = ReadBool(views, component, AttachToEntityPosition, false);

		float fallbackIntensity = Engine_LightingFrame.ModernModel ? DefaultModernIntensity : DefaultIntensity;
		light = new LightPlacement(
			colour,
			ReadFloat(views, component, Intensity, fallbackIntensity),
			range,
			type,
			ReadFloat(views, component, HalfAngleDegrees, 0.0f) * (MathF.PI / 180.0f),
			ReadFloat(views, component, FadeDistance, 0.0f),
			ReadFloat(views, component, FadeRange, 0.0f),

			// CastShadows is read ONLY for a spot in `sub_825C0CC0` — the `825C1168` branch gates
			// it, SpotLightTexture and UseScreenSpaceShadowmap together on LightType == 1 — so a
			// point light's stated CastShadows is a field the guest never looks at.
			type == LightTypeSpot && ReadBool(views, component, CastShadows, false),

			// InitialActive defaults TRUE (`sub_826310D0` stores 1), and `sub_825C2108` builds
			// nothing while it is clear: `if (!*(_BYTE *)(result + 124))` in the driver.
			ReadBool(views, component, InitialActive, true),
			atEntity ? string.Empty : LightDummy,

			// All three default to 0.0 in the component constructor (`sub_826310D0` at
			// 0x8263117C/80/84), so a light that states none of them simply does not flicker.
			ReadFloat(views, component, FlickeringRate, 0.0f),
			ReadFloat(views, component, FlickeringBrightnessRange, 0.0f),
			ReadFloat(views, component, FlickeringRadiusRange, 0.0f),
			ReadBool(views, component, IgnoreZoning, false),
			LightPoint1: ReadString(views, component, LightPoint1),
			LightPoint2: ReadString(views, component, LightPoint2));

		return true;
	}

	/// <summary>
	/// Resolves all placed light instances and lamp-host placement hashes for a level scenario using the
	/// exact 5-step dummy fallback chain and synthetic flame-FX light synthesis.
	/// </summary>
	public static List<ResolvedLightInstance> ResolvePlacements(
		GdbView levelView,
		List<GdbView> supplementalViews,
		List<GdbPlacement> placements,
		Dictionary<uint, string>? modelPaths,
		HashSet<uint> hosts,
		out int duplicate,
		out int duplicateElsewhere,
		IReadOnlySet<uint>? zeroDrawDistanceRecords = null)
	{
		var views = new List<GdbView>(supplementalViews.Count + 1) { levelView };
		views.AddRange(supplementalViews);

		var resolved = new List<ResolvedLightInstance>();
		var emitted = new Dictionary<(uint Entity, int Index), Vector3>();
		var synthIndices = new Dictionary<uint, int>();
		List<SyntheticFlameCandidate>? flameCandidates = null;
		int dup = 0;
		int dupElsewhere = 0;

		bool Emit(uint entity, in LightPlacement placement, Transform3D at, string? name, int index)
		{
			var key = (entity, index);
			if (!emitted.TryAdd(key, at.Origin))
			{
				dup++;
				if (emitted[key].DistanceSquaredTo(at.Origin) > 0.01f)
				{
					dupElsewhere++;
				}

				return false;
			}

			resolved.Add(new ResolvedLightInstance(
				entity,
				index,
				ComposeLightKey(entity, index),
				placement,
				at,
				name));
			return true;
		}

		static bool TryResolveDummy(string model, string dummy, out Transform3D bone)
		{
			if (Engine_LevelFx.TryDummyTransform(model, dummy, out bone))
			{
				return true;
			}

			if (Engine_LevelProps.CompanionPath(model) is { Length: > 0 } companion &&
			    Engine_LevelFx.TryDummyTransform(companion, dummy, out bone))
			{
				return true;
			}

			bone = Transform3D.Identity;
			return false;
		}

		bool classic = Refii.Core.Engine_RendererMode.ClassicActive;
		foreach (GdbPlacement placement in placements)
		{
			bool foundPlacementLight = TryRead(placement.Hash, views, out LightPlacement light);
			bool hasAuthored = foundPlacementLight && (light.Active || !classic);
			if (!hasAuthored)
			{
				// Placements that lack GraphicAppearanceLightComponent in GDB (or are inactive under
				// Classic) may still carry visual flame particle attachments.
				if (foundPlacementLight && classic)
				{
					continue;
				}
				List<Engine_LevelFx.FxAttachment> fxList = Engine_LevelFx.HuntFxAttachments(placement.Hash, views);
				if (fxList.Count == 0)
				{
					continue;
				}

				string? propModel = null;
				modelPaths?.TryGetValue(placement.Hash, out propModel);
				if (propModel is null || propModel.Length == 0)
				{
					continue;
				}

				Transform3D placedXform = Engine_LevelProps.BuildTransform(placement);
				var usedBones = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

				for (int f = 0; f < fxList.Count; f++)
				{
					Engine_LevelFx.FxAttachment fx = fxList[f];
					if (!fx.InitialActive || !IsFlameDummy(fx.Dummy))
					{
						continue;
					}

					string fxBone = Engine_LevelFx.DummyBoneName(fx.Dummy);
					string trackKey = fxBone.Length != 0 ? fxBone : fx.Dummy;
					if (!usedBones.Add(trackKey))
					{
						continue;
					}

					if (!TryResolveDummy(propModel, fx.Dummy, out Transform3D at) &&
					    (fxBone.Length == 0 || !TryResolveDummy(propModel, fxBone, out at)))
					{
						continue;
					}

					Transform3D xform = placedXform * at;
					if (fx.Offset != Vector3.Zero)
					{
						xform *= new Transform3D(Basis.Identity, -fx.Offset);
					}

					bool isLantern = fx.Dummy.Contains("Lamp", StringComparison.OrdinalIgnoreCase) ||
					                 fx.Dummy.Contains("Lantern", StringComparison.OrdinalIgnoreCase);
					Vector3 col = isLantern
						? new Vector3(1.0f, 0.36f, 0.11f)
						: new Vector3(1.0f, 0.34f, 0.06f);
					float intensity = isLantern ? 1.00f : 0.85f;
					float range = isLantern ? 8.0f : 7.0f;

					var synthetic = new LightPlacement(
						ColourLinear: col,
						Intensity: intensity,
						Range: range,
						Type: LightTypePoint,
						HalfAngleRadians: 0f,
						FadeDistance: 0.0f,
						FadeRange: 0.0f,
						CastShadows: false,
						Active: true,
						Dummy: fx.Dummy,
						FlickerRate: 0.1f,
						FlickerBrightnessRange: 0.23f,
						FlickerRadiusRange: 0.21f,
						IgnoreZoning: false,
						IsSyntheticFlame: true
					);

					flameCandidates ??= new List<SyntheticFlameCandidate>();
					flameCandidates.Add(new SyntheticFlameCandidate(placement.Hash, placement.EntityName, synthetic, xform));
				}

				continue;
			}

			Transform3D placed = Engine_LevelProps.BuildTransform(placement);

			string? model = null;
			modelPaths?.TryGetValue(placement.Hash, out model);
			bool hasModel = model is { Length: > 0 };
			bool isBuildingRoomModel = IsBuildingRoomModelPath(model);
			bool isZeroDrawDistance = zeroDrawDistanceRecords is not null
				? zeroDrawDistanceRecords.Contains(placement.Hash)
				: Refii.Gdb.Engine_GdbDrawSettings.IsZeroDrawDistance(views, placement.Hash);

			if (hasModel && !isBuildingRoomModel && !isZeroDrawDistance)
			{
				hosts.Add(placement.Hash);
			}

			List<Engine_LevelFx.FxAttachment> modelFxList = Engine_LevelFx.HuntFxAttachments(placement.Hash, views);
			bool hasActiveVisualFx = false;
			for (int f = 0; f < modelFxList.Count; f++)
			{
				if (modelFxList[f].InitialActive)
				{
					hasActiveVisualFx = true;
					break;
				}
			}

			// The entity's own origin, which is what AttachToEntityPosition asks for and also the
			// only thing left when the placement resolved to no model at all.
			bool isSpot = light.Type == LightTypeSpot;
			if (light.Dummy.Length == 0 || !hasModel)
			{
				bool floating = IsFloatingAmbientPlacement(
					hasModel, isBuildingRoomModel, hasActiveVisualFx, matchedRigAttachment: false, placement.EntityName, model, isZeroDrawDistance, isSpot);
				Emit(placement.Hash, floating ? light with { IsFloatingAmbient = true } : light, placed, placement.EntityName, 0);
				continue;
			}

			// EVERY dummy of that name.
			var flameOrigins = new List<Vector3>();
			for (int f = 0; f < modelFxList.Count; f++)
			{
				Engine_LevelFx.FxAttachment fx = modelFxList[f];
				if (!fx.InitialActive || !IsFlameDummy(fx.Dummy))
				{
					continue;
				}

				if (TryResolveDummy(model!, fx.Dummy, out Transform3D fxAt))
				{
					flameOrigins.Add(fxAt.Origin - fx.Offset);
				}

				string fxBone = Engine_LevelFx.DummyBoneName(fx.Dummy);
				if (fxBone.Length != 0 && TryResolveDummy(model!, fxBone, out Transform3D boneAt))
				{
					flameOrigins.Add(boneAt.Origin - fx.Offset);
				}
			}

			for (int pIdx = 0; pIdx < DummyScanLimit; pIdx++)
			{
				string pNamed = pIdx == 0 ? "FX_Particle_DummyObject" : "FX_Particle_DummyObject" + pIdx;
				if (TryResolveDummy(model!, pNamed, out Transform3D pAt))
				{
					flameOrigins.Add(pAt.Origin);
				}
			}

			bool rigFloating = IsFloatingAmbientPlacement(
				hasModel: true, isBuildingRoomModel, hasActiveVisualFx, matchedRigAttachment: true, placement.EntityName, model, isZeroDrawDistance, isSpot);
			LightPlacement rigLight = rigFloating ? light with { IsFloatingAmbient = true } : light;

			int index = 0;

			// Fable 3 LightPoint1 / LightPoint2 explicit dummy names take priority before generic Prop.Layout.Light scan.
			foreach (string? namedPoint in new[] { light.LightPoint1, light.LightPoint2 })
			{
				if (string.IsNullOrEmpty(namedPoint))
				{
					continue;
				}

				string pointBone = Engine_LevelFx.DummyBoneName(namedPoint);
				if (!TryResolveDummy(model!, namedPoint, out Transform3D ptAt) &&
				    (pointBone.Length == 0 || !TryResolveDummy(model!, pointBone, out ptAt)))
				{
					continue;
				}

				if (flameOrigins.Count != 0)
				{
					ptAt = AlignLightDummyToFlame(ptAt, flameOrigins);
				}

				Emit(placement.Hash, rigLight with { Dummy = namedPoint }, placed * ptAt, placement.EntityName, index);
				index++;
			}

			if (index == 0)
			{
				string bone = Engine_LevelFx.DummyBoneName(LightDummy);
				for (; index < DummyScanLimit; index++)
				{
					string dotted = index == 0 ? LightDummy : LightDummy + index;
					string named = index == 0 ? bone : bone + index;
					if (!TryResolveDummy(model!, dotted, out Transform3D at) &&
					    !TryResolveDummy(model!, named, out at))
					{
						break;
					}

					if (flameOrigins.Count != 0)
					{
						at = AlignLightDummyToFlame(at, flameOrigins);
					}

					Emit(placement.Hash, rigLight, placed * at, placement.EntityName, index);
				}
			}

			// Fallback 1: Authored FX attachments.
			if (index == 0 && modelFxList.Count != 0)
			{
				var usedBones = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
				for (int f = 0; f < modelFxList.Count; f++)
				{
					Engine_LevelFx.FxAttachment fx = modelFxList[f];
					if (fx.Dummy.Length == 0)
					{
						continue;
					}

					string fxBone = Engine_LevelFx.DummyBoneName(fx.Dummy);
					string trackKey = fxBone.Length != 0 ? fxBone : fx.Dummy;
					if (!usedBones.Add(trackKey))
					{
						continue;
					}

					if (!TryResolveDummy(model!, fx.Dummy, out Transform3D at) &&
					    (fxBone.Length == 0 || !TryResolveDummy(model!, fxBone, out at)))
					{
						continue;
					}

					Transform3D xform = placed * at;
					if (fx.Offset != Vector3.Zero)
					{
						xform *= new Transform3D(Basis.Identity, -fx.Offset);
					}

					bool fallbackFloating = !isSpot && !fx.InitialActive && isZeroDrawDistance;
					Emit(placement.Hash, light with { Dummy = fx.Dummy, IsFloatingAmbient = fallbackFloating }, xform, placement.EntityName, index);
					index++;
				}
			}

			// Fallback 2: Generic particle dummy objects on the model rig or sidecar
			if (index == 0)
			{
				const string particleDotted = "Prop.FX.Particle";
				const string particleDummy = "FX_Particle_DummyObject";
				for (int pIdx = 0; pIdx < DummyScanLimit; pIdx++)
				{
					string dotted = pIdx == 0 ? particleDotted : particleDotted + pIdx;
					string named = pIdx == 0 ? particleDummy : particleDummy + pIdx;
					if (!TryResolveDummy(model!, dotted, out Transform3D at) &&
					    !TryResolveDummy(model!, named, out at))
					{
						break;
					}

					Emit(placement.Hash, rigLight with { Dummy = dotted }, placed * at, placement.EntityName, index);
					index++;
				}
			}

			// Fallback 3: Prop.Layout.Position
			if (index == 0)
			{
				const string posDotted = "Prop.Layout.Position";
				string posBone = Engine_LevelFx.DummyBoneName(posDotted);
				if (TryResolveDummy(model!, posDotted, out Transform3D at) ||
				    (posBone.Length != 0 && TryResolveDummy(model!, posBone, out at)))
				{
					Emit(placement.Hash, rigLight, placed * at, placement.EntityName, index);
					index++;
				}
			}

			// Fallback 4: Entity origin
			if (index == 0)
			{
				bool originFloating = IsFloatingAmbientPlacement(
					hasModel: true, isBuildingRoomModel, hasActiveVisualFx, matchedRigAttachment: false, placement.EntityName, model, isZeroDrawDistance, isSpot);
				Emit(placement.Hash, originFloating ? light with { IsFloatingAmbient = true } : light, placed, placement.EntityName, 0);
			}
		}

		if (flameCandidates is { Count: > 0 })
		{
			for (int i = 0; i < flameCandidates.Count; i++)
			{
				SyntheticFlameCandidate cand = flameCandidates[i];
				hosts.Add(cand.PlacementHash);
				int synthIndex = synthIndices.TryGetValue(cand.PlacementHash, out int existing) ? existing : 0;
				Emit(cand.PlacementHash, cand.Light, cand.Transform, cand.EntityName, synthIndex);
				synthIndices[cand.PlacementHash] = synthIndex + 1;
			}
		}

		ClusterCompatiblePointLights(resolved, modelPaths);

		duplicate = dup;
		duplicateElsewhere = dupElsewhere;
		return resolved;
	}

	/// <summary>
	/// Determines whether two point lights have compatible type, normalized linear color (chromaticity),
	/// fixture category, shadow state, and range to be collapsed when placed within the cluster envelope.
	/// </summary>
	public static bool AreLightsClusterCompatible(
		in LightPlacement a,
		string? entityNameA,
		string? modelPathA,
		in LightPlacement b,
		string? entityNameB,
		string? modelPathB)
	{
		if (a.Type != LightTypePoint || b.Type != LightTypePoint)
		{
			return false;
		}

		if (a.IsFloatingAmbient != b.IsFloatingAmbient)
		{
			return false;
		}

		if (a.CastShadows != b.CastShadows || a.IgnoreZoning != b.IgnoreZoning || a.Active != b.Active)
		{
			return false;
		}

		// Keep lanterns/streetlamps distinct from open candle/flame clusters.
		if (IsLanternFixture(a, entityNameA, modelPathA) != IsLanternFixture(b, entityNameB, modelPathB))
		{
			return false;
		}

		// Range compatibility: prevent small candle lights from merging with large room fill lights.
		float minRange = MathF.Min(a.Range, b.Range);
		float maxRange = MathF.Max(a.Range, b.Range);
		if (minRange <= 0.0f || maxRange > minRange * 1.35f)
		{
			return false;
		}

		// Normalized chromaticity check: warm candles (e.g. (1.0, 0.34, 0.06)) must NEVER merge with
		// differently colored lights such as the blue ritual flame ((0.2, 0.5, 1.0)) in the Hall of Light.
		float lenA = a.ColourLinear.Length();
		float lenB = b.ColourLinear.Length();
		if (lenA <= 1e-5f || lenB <= 1e-5f)
		{
			return false;
		}

		Vector3 normA = a.ColourLinear / lenA;
		Vector3 normB = b.ColourLinear / lenB;
		if (normA.Dot(normB) < 0.985f)
		{
			return false;
		}

		float maxChannelDelta = MathF.Max(
			MathF.Abs(normA.X - normB.X),
			MathF.Max(MathF.Abs(normA.Y - normB.Y), MathF.Abs(normA.Z - normB.Z)));
		return maxChannelDelta <= 0.12f;
	}

	private static bool IsLanternFixture(in LightPlacement light, string? entityName, string? modelPath)
	{
		if (light.Dummy.Length != 0 &&
		    (light.Dummy.Contains("Lamp", StringComparison.OrdinalIgnoreCase) ||
		     light.Dummy.Contains("Lantern", StringComparison.OrdinalIgnoreCase)))
		{
			return true;
		}

		if (entityName is { Length: > 0 } &&
		    (entityName.Contains("Lantern", StringComparison.OrdinalIgnoreCase) ||
		     entityName.Contains("Streetlight", StringComparison.OrdinalIgnoreCase) ||
		     entityName.Contains("LampPost", StringComparison.OrdinalIgnoreCase)))
		{
			return true;
		}

		if (modelPath is { Length: > 0 } &&
		    (modelPath.Contains("Lantern", StringComparison.OrdinalIgnoreCase) ||
		     modelPath.Contains("Lights_Town", StringComparison.OrdinalIgnoreCase)))
		{
			return true;
		}

		return false;
	}

	private static void ClusterCompatiblePointLights(
		List<ResolvedLightInstance> resolved,
		Dictionary<uint, string>? modelPaths)
	{
		if (resolved.Count <= 1)
		{
			return;
		}

		var used = new bool[resolved.Count];
		var compacted = new List<ResolvedLightInstance>(resolved.Count);
		var clusterIndices = new List<int>(8);

		for (int i = 0; i < resolved.Count; i++)
		{
			if (used[i])
			{
				continue;
			}

			used[i] = true;
			ResolvedLightInstance seedInst = resolved[i];
			if (seedInst.Light.Type != LightTypePoint)
			{
				compacted.Add(seedInst);
				continue;
			}

			clusterIndices.Clear();
			clusterIndices.Add(i);

			Vector3 seedPos = seedInst.Transform.Origin;
			string? seedModel = null;
			modelPaths?.TryGetValue(seedInst.Entity, out seedModel);

			for (int j = i + 1; j < resolved.Count; j++)
			{
				if (used[j])
				{
					continue;
				}

				ResolvedLightInstance otherInst = resolved[j];
				string? otherModel = null;
				modelPaths?.TryGetValue(otherInst.Entity, out otherModel);

				if (!AreLightsClusterCompatible(
					seedInst.Light, seedInst.EntityName, seedModel,
					otherInst.Light, otherInst.EntityName, otherModel))
				{
					continue;
				}

				bool sameEntityFlame = otherInst.Entity == seedInst.Entity &&
				                       (seedInst.Light.IsSyntheticFlame || otherInst.Light.IsSyntheticFlame ||
				                        !seedInst.Light.Dummy.Equals(LightDummy, StringComparison.OrdinalIgnoreCase));

				Vector3 otherPos = otherInst.Transform.Origin;
				float dx = otherPos.X - seedPos.X;
				float dz = otherPos.Z - seedPos.Z;
				float dy = MathF.Abs(otherPos.Y - seedPos.Y);

				if (sameEntityFlame || ((dx * dx + dz * dz) <= FlameClusterRadiusSq && dy <= FlameClusterMaxVertical))
				{
					used[j] = true;
					clusterIndices.Add(j);
				}
			}

			if (clusterIndices.Count == 1)
			{
				compacted.Add(seedInst);
				continue;
			}

			Vector3 centroid = Vector3.Zero;
			var memberEntities = new uint[clusterIndices.Count];
			for (int k = 0; k < clusterIndices.Count; k++)
			{
				ResolvedLightInstance member = resolved[clusterIndices[k]];
				centroid += member.Transform.Origin;
				memberEntities[k] = member.Entity;
			}
			centroid /= clusterIndices.Count;

			Transform3D clusterXform = new Transform3D(seedInst.Transform.Basis, centroid);
			compacted.Add(seedInst with { Transform = clusterXform, MemberEntities = memberEntities });
		}

		resolved.Clear();
		resolved.AddRange(compacted);
	}

	/// <summary>
	/// Resolves and attaches placed region lights to <paramref name="container"/>, returning the spawned count.
	/// </summary>
	public static int Spawn(
		Node3D container,
		GdbView levelView,
		List<GdbView> supplementalViews,
		List<GdbPlacement> placements,
		Dictionary<uint, string>? modelPaths = null) =>
		Spawn(container, levelView, supplementalViews, placements, modelPaths, out _, out _);

	/// <summary>
	/// Resolves and attaches placed region lights to <paramref name="container"/>, also returning the resolved
	/// <paramref name="resolvedLights"/> and <paramref name="resolvedLightHosts"/> so during-load static lighting
	/// bakes can reuse them without re-parsing GDB placements.
	/// </summary>
	public static int Spawn(
		Node3D container,
		GdbView levelView,
		List<GdbView> supplementalViews,
		List<GdbPlacement> placements,
		Dictionary<uint, string>? modelPaths,
		out List<ResolvedLightInstance> resolvedLights,
		out HashSet<uint> resolvedLightHosts,
		IReadOnlySet<uint>? zeroDrawDistanceRecords = null)
	{
		var hosts = new HashSet<uint>();
		List<ResolvedLightInstance> resolved = ResolvePlacements(
			levelView,
			supplementalViews,
			placements,
			modelPaths,
			hosts,
			out int duplicate,
			out int duplicateElsewhere,
			zeroDrawDistanceRecords);
		resolvedLights = resolved;
		resolvedLightHosts = hosts;

		if (Refii.Core.Engine_RendererMode.ClassicActive)
		{
			return 0;
		}

		var flicker = new Engine_LightFlicker { Name = Engine_LightFlicker.NodeName };
		int spawned = 0;
		foreach (ResolvedLightInstance item in resolved)
		{
			Light3D node = Build(item.Light, item.Transform, item.EntityName, item.Index, item.Entity);
			bool runtimeActive = item.Light.Active;
			node.SetMeta(RuntimeActiveMeta, runtimeActive);
			node.SetMeta(InitialActiveMeta, runtimeActive);
			if (!runtimeActive)
			{
				node.Visible = false;
			}
			container.AddChild(node);
			RegisterRuntimeLightTarget(item, node);
			Engine_LightZones.AddLight(node, item.Entity, item.Light.IgnoreZoning);
			flicker.Add(node, item.Light);
			lock (FxRegistry)
			{
				FxRegistry.Add(node);
				_fxLightCacheFrame = ulong.MaxValue;
			}

			spawned++;
		}

		// The updater only earns its place if something actually flickers. Mounting an empty one
		// costs a `_Process` call per frame for an empty list.
		if (flicker.Count != 0)
		{
			container.AddChild(flicker);
		}
		else
		{
			flicker.QueueFree();
		}

		// The fixtures' own models leave every placed light's casters: see LampHostLayer.
		if (hosts.Count != 0)
		{
			MarkHosts(container, hosts);
			lock (HostRecords)
			{
				HostRecords.UnionWith(hosts);
			}
		}

		// The shadow budget rides along whenever any light spawned — it is what turns
		// ShadowEnabled on, so without it no fixture would ever cast.
		if (spawned != 0)
		{
			container.AddChild(new Engine_LightShadowBudget { Name = Engine_LightShadowBudget.NodeName });
		}

		// `duplicateElsewhere` nonzero means the key collapsed fixtures that stood apart.
		if (duplicate != 0)
		{
			GD.Print(
				$"[lights] {spawned} placed, {duplicate} duplicate placement(s) rejected " +
				$"({duplicateElsewhere} of them somewhere else)");
		}

		return spawned;
	}

	private static Light3D Build(
		LightPlacement light, Transform3D at, string? entityName, int index, uint entity = 0u)
	{
		// THE COLOUR AND THE INTENSITY STAY SEPARATE, which is what lets this reach our shader
		// unchanged. The guest premultiplies them — `825c2180 fmuls f0, f0, f13` — but Godot
		// multiplies LightColor by LightEnergy on its way into LIGHT_COLOR, so handing the tint to
		// one and the scalar to the other reproduces the same product. `fable_direct` then divides
		// LIGHT_COLOR by PI to undo Godot's own multiply, exactly as it already does for the sun,
		// so a placed light and the main light travel identical arithmetic from here.
		// THE TINT GOES IN ENCODED (Engine_LightColour): LightColor is nonlinear sRGB to Godot and
		// the renderer decodes it. Assigned raw, a warm lamp (1, 0.47, 0.06) shaded as
		// (1, 0.19, 0.005) — every candle-lit wall deep red, and bright enough to bloom.
		var colour = new Color(light.ColourLinear.X, light.ColourLinear.Y, light.ColourLinear.Z);

		// Godot's native falloff exponent (1.0: `((1 - (d/R)^4)^2) / d`, clamped at <= 1.0 for d < 1m
		// in `fable_attenuation`) gives natural physical distance decay while reaching smoothly to
		// the authored range R.
		Light3D node = light.Type == LightTypeSpot
			? new SpotLight3D
			{
				// Godot's SpotAngle IS the half angle, in degrees — the same quantity the field
				// names, which is why this converts back out of the radians the component stores.
				SpotAngle = Mathf.RadToDeg(light.HalfAngleRadians),
				SpotRange = light.Range * PlacedRange,
				SpotAttenuation = 1.0f,

				// ONE, because at exactly one Godot's cone ramp IS the guest's. Godot computes
				// `1 - ((1 - cos)/(1 - K))^p`, which for p = 1 rearranges to `(cos - K)/(1 - K)`
				// — the guest's `saturate((cos - K) * M)` with the M its spot fill computes as
				// `1/(1 - cos(HalfAngle))` at 0x82A6CFB0. Any other exponent bends a curve that
				// currently matches exactly.
				SpotAngleAttenuation = 1.0f,
				// Zero on the Godot node: `Engine_PostFxEffect` evaluates volumetric light shafts
				// against `fable_static_shadow_atlas` and dynamic character capsules so cones never
				// bleed through solid walls or pillars.
				LightVolumetricFogEnergy = 0.0f,
			}
			: new OmniLight3D
			{
				OmniRange = light.Range * PlacedRange,
				OmniAttenuation = 1.0f,
				OmniShadowMode = OmniLight3D.ShadowMode.Cube,
				// Zero on the Godot node: Godot's built-in omni volumetric loop does not sample
				// `fable_static_shadow_atlas` and would bleed a 360-degree sphere through solid walls.
				// `Engine_PostFxEffect` evaluates omni volumetric scattering and static-shadow
				// light shafts directly against `fable_static_shadow_atlas`.
				LightVolumetricFogEnergy = 0.0f,
			};

		string label = string.IsNullOrEmpty(entityName)
			? (entity != 0u ? $"{entity:X8}" : "?")
			: (entity != 0u ? $"{entityName}_{entity:X8}" : entityName);
		node.Name = $"Light_{label}_{index}";
		node.SetMeta(RawIntensityMeta, light.Intensity);
		node.SetMeta(RawRangeMeta, light.Range);
		node.SetMeta(RawFadeDistanceMeta, light.FadeDistance);
		node.SetMeta(RawFadeRangeMeta, light.FadeRange);
		node.SetMeta(FloatingAmbientMeta, light.IsFloatingAmbient);
		bool hasFlicker = IsProminentFlicker(light.FlickerBrightnessRange, light.FlickerRadiusRange, light.FlickerRate);
		LightBakeRole bakeRole = ClassifyLightBakeRole(
			light.Active,
			hasFlicker,
			light.CastShadows,
			light.Type == LightTypeSpot,
			light.IsFloatingAmbient,
			isDynamicTarget: false);
		node.SetMeta(StaticBakedMeta, bakeRole == LightBakeRole.StaticBaked);
		node.SetMeta(StationaryHeroMeta, bakeRole == LightBakeRole.StationaryHero);
		node.SetMeta(VolumetricFogScaleMeta, DefaultVolumetricFogScale);
		ComputeEffectiveLightValues(node, out float initialEnergy, out float initialRange);
		node.SetMeta(AuthoredRangeMeta, initialRange);
		float scaledInitialRange = initialRange * RangeScale;
		if (node is OmniLight3D omniInit)
		{
			omniInit.OmniRange = scaledInitialRange;
		}
		else if (node is SpotLight3D spotInit)
		{
			spotInit.SpotRange = scaledInitialRange;
		}
		UpdateSoftCoreMetas(node, scaledInitialRange);
		// The component as authored, for the classic light list where no guest states one.
		if (Refii.Core.Engine_RendererMode.ClassicActive)
		{
			Refii.Models.Engine_ClassicPlacedLights.Stamp(node, light.ColourLinear, light.Intensity, light.Range,
				light.Type == LightTypeSpot, light.HalfAngleRadians, light.FadeDistance, light.FadeRange,
				light.FlickerBrightnessRange, light.FlickerRadiusRange, light.FlickerRate, light.CastShadows);
		}
		Engine_LightColour.Apply(node, colour);

		// The remaster's `placed_light_scale` (and `building_interior_light_scale`).
		node.LightEnergy = initialEnergy;
		node.SetMeta(BaseEnergyMeta, initialEnergy);
		if (bakeRole == LightBakeRole.StaticBaked && Engine_LevelStaticLighting.HasActiveVolume)
		{
			node.Visible = false;
		}

		// SHADOWS ARE A BUDGET, NOT A FLAG. Enabling every fixture's shadow blew past Godot's
		// positional shadow atlas — with ~190 shadow-enabled omnis in a town the atlas serves a
		// few dozen and silently drops the rest, exactly where the lamps are densest. The
		// authored flag is recorded here; Engine_LightShadowBudget hands live shadow maps to
		// the nearest few fixtures each frame instead.
		node.ShadowEnabled = false;
		node.ShadowOpacity = 0.0f;
		node.SetMeta(AuthoredShadowMeta, light.CastShadows);
		node.ShadowCasterMask = CasterMaskOf(
			includeDynamicEntities: !Refii.Core.Engine_RendererMode.ClassicActive && (!light.IsFloatingAmbient || light.CastShadows),
			includeStaticWorld: Refii.Core.Engine_RendererMode.ClassicActive);
		ApplyShadowTuning(node);

		// Dynamic GI injection avoids Godot 4's SDFGI static-light scroll accumulation bug
		// (where MODE_PROCESS_STATIC additively overwrites process_voxels[].light on every cascade
		// scroll) and ensures flicker, time-of-day, and zone fades update GI live.
		node.LightBakeMode = PlacedLightBakeMode;
		node.Transform = at;

		// Registered in the light table, so the shader measures the distance and takes the shadow
		// on its own instead of inverting an attenuation the shadow is multiplied into.
		if (!Refii.Core.Engine_RendererMode.ClassicActive)
		{
			Engine_LightTable.Register(node, ComposeLightKey(entity, index), fixedPlacement: true);
		}

		// FADEDISTANCE IS THE CAMERA'S, NOT THE LIGHT'S, and reading it as a second radius is the
		// mistake the numbers themselves rule out: the shipped fixtures state Range 8 with
		// FadeDistance 40 and FadeRange 20, so a "falloff" starting at 40 would never begin inside
		// a light that ends at 8. It is the distance at which the light stops being drawn at all —
		// `sub_82A49D08` takes Range, FadeDistance and FadeRange as three separate arguments — and
		// Godot's distance fade is the same control.
		// THE GUEST REACHES ZERO AT FadeDistance, NOT AT FadeDistance + FadeRange. Its live
		// update computes clamp((min(FadeDistance, 1000) − dist) / FadeRange, 0, 1) × intensity
		// (`sub_821F0A50`, fdivs at 0x821f0d38), so the ramp STARTS at FadeDistance − FadeRange
		// and the draw-skip (`sub_821FFB30`) cuts at the same FadeDistance. Godot's begin+length
		// therefore maps as begin = FadeDistance − FadeRange, length = FadeRange. Godot also
		// CULLS entirely past begin+length, so a zero FadeRange is a hard pop — authentic in
		// fable mode.
		//
		// The modern model doubles the cutoff and ramps over at least half of it: the authored
		// reach was balanced for the 360, where the BAKES carried lamplight at distance; we run
		// the bakes at a residual weight and hand that job to the live light.
		// ALL LIGHTS ON, ALL THE TIME, in the modern model unless `placed_light_fade` asks for
		// the cutoff: a fixture switching off as the camera walks away reads as a fault on a
		// machine that can afford every fixture in the region.
		ApplyDistanceFade(node, light.FadeDistance, light.FadeRange);

		return node;
	}

	/// <summary>
	/// A whole-number field in any of the three spellings the shipped data uses for one.
	/// </summary>
	/// <remarks>
	/// <b>ENUM IS NOT OPTIONAL HERE, and leaving it out silently deletes every light in the game.</b>
	/// The guest reads <c>LightType</c> and the three colour channels through the SAME getter
	/// (<c>sub_823BF820</c>, called at 825c0d08/0d1c/0d30 for Red/Green/Blue and at 825c0d58 for
	/// LightType), so as far as the engine is concerned they are one kind of field. The data does
	/// not agree about how to write them: the colour channels are stored as GDB ints, and
	/// <c>LightType</c> is stored as an <b>enum</b> — the shipped template
	/// <c>GraphicAppearanceLightComponent</c> (0xF6F2F75F) states <c>LightType[Enum]=2</c>.
	///
	/// Asking only for Int found nothing, every light read back as type 0, and type 0 is the value
	/// that means "build no primitive" — so a walk that was reaching 125 of BWSSlums' 2500
	/// placements correctly reported zero lights. The count was right and the answer was empty,
	/// which is exactly the failure a survey exists to catch before it reaches the screen.
	///
	/// The float spelling is kept as a third try for the colour channels, so a value authored as
	/// 255.0 does not read as absent and quietly default to white.
	/// </remarks>
	private static int ReadInt(List<GdbView> views, uint record, uint field, int fallback)
	{
		foreach (GdbFieldType spelling in
			new[] { GdbFieldType.Int, GdbFieldType.Enum, GdbFieldType.Float })
		{
			if (Engine_LevelFx.Inherited(views, record, field, spelling) is not { } found)
			{
				continue;
			}

			return spelling == GdbFieldType.Float
				? float.IsFinite(found.AsFloat) ? (int)found.AsFloat : fallback
				: (int)found.Raw;
		}

		return fallback;
	}

}
