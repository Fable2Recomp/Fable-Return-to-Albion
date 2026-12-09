using System;
using System.Collections.Generic;
using Godot;
using Refii.Core;
using Refii.Host;
using Refii.Models;

namespace Refii.Entities;

public sealed partial class Engine_EntitySkeleton
{

	/// <summary>Builds a rig for one entity, or null when it carries no animated mesh or bones yet.</summary>
	public static Engine_EntitySkeleton? TryBuild(uint entity, Engine_MdlRig? rig)
	{
		if (rig is not { } model)
		{
			return null;
		}

		ulong skeletonKey = HostBridge.GetEntitySkeletonKey(entity);
		CachedSkeletonTopology topo;
		if (skeletonKey == 0ul || !TopologyCache.TryGetValue(skeletonKey, out topo))
		{
			if (HostBridge.GetEntityBoneNames(entity) is not { Length: > 0 } guestNames)
			{
				return null;
			}

			bool readRest = ShouldReadRestPose(
				Refii.Core.Engine_TitleGame.Active.Rig.ReachIncludesGuestRest,
				RigDiagnosticsEnabled);
			HostBridge.BonePose? guestRest = readRest ? HostBridge.GetEntityRestPose(entity) : null;
			int[]? guestParents = HostBridge.GetEntityBoneParents(entity);
			topo = new CachedSkeletonTopology(guestNames, guestParents, guestRest);
			if (skeletonKey != 0ul)
			{
				TopologyCache[skeletonKey] = topo;
			}
		}

		return Build(model, topo.GuestNames, topo.GuestRest, topo.GuestParents, skeletonKey);
	}

	/// <summary>
	/// Builds a rig from a model and a guest bone-name list, WHEREVER THEY CAME FROM.
	///
	/// Split from <see cref="TryBuild"/> so the editor can stand a character up without a
	/// running guest — pass the model's own names as the guest's and the map is the identity.
	/// The engine is shared between the editor and the game by rule, and a rig that only
	/// existed when the guest was live would be a second implementation waiting to happen.
	/// </summary>
	public static Engine_EntitySkeleton? Build(
		Engine_MdlRig rig, string[] guestNames, HostBridge.BonePose? guestRest = null,
		int[]? guestParents = null, ulong skeletonKey = 0ul)
	{
		// MANUAL MODIFIER PROCESSING: no Godot modifier ever drives these bones (poses are the
		// guest's, ragdolls included), but every Skeleton3D gets an inactive compatibility
		// PhysicalBoneSimulator3D child on entering the tree, and one modifier is enough for Godot
		// to run the whole modifier pass — back up every bone, process, force the dirty bones,
		// restore — on EVERY skeleton EVERY frame. Manual turns that pass off; a bone write still
		// updates the skeleton and its skin exactly as before.
		var skeleton = new Skeleton3D
		{
			Name = "Skeleton",
			ModifierCallbackModeProcess = Skeleton3D.ModifierCallbackModeProcessEnum.Manual,
		};

		// SYNTHETIC NAMES, NOT THE MODEL'S. Godot puts rules on a bone name that a Fable rig
		// has never heard of — it must be non-empty, must not contain ':' or '/', and since
		// 4.3 must be UNIQUE within the skeleton — and `AddBone` answers a name it dislikes by
		// returning -1 and adding nothing.
		//
		// That is silent, and it is not survivable. The skeleton ends up SHORTER than the
		// model's table while the mesh's BLENDINDICES still run to the model's highest bone, so
		// the renderer indexes a skin past its end. Naming them by index instead cannot fail,
		// and Godot never needs the real names anyway: the name is only the key that matches
		// the guest's rig to this one, and that map is built below, in our own dictionary.
		// THE MODEL'S NAMES, MADE LEGAL. The clips (Engine_AnimBuilder) map their tracks to
		// bones BY NAME, and a skeleton named bone_0.. matched only its root — every other bone
		// of every clip-driven rig fell to rest (2026-09-05). A name is sanitised of the
		// characters Godot rejects, given a suffix only when it would repeat, and replaced by
		// the index form only when empty; the count check below still guards the skin.
		var used = new HashSet<string>(rig.BoneCount);
		for (int i = 0; i < rig.BoneCount; ++i)
		{
			string name = i < rig.Names.Length ? rig.Names[i] : string.Empty;
			name = name.Replace(':', '_').Replace('/', '_').Trim();
			if (name.Length == 0)
			{
				name = $"bone_{i}";
			}

			if (!used.Add(name))
			{
				name = $"{name}_{i}";
				used.Add(name);
			}

			skeleton.AddBone(name);
		}

		// Believe nothing — the count is the whole safety property. If it ever disagrees the
		// right answer is no rig at all: an unskinned character draws in bind and looks wrong,
		// where a short skeleton reads out of bounds in the renderer.
		if (skeleton.GetBoneCount() != rig.BoneCount)
		{
			GD.PushError($"[rig] skeleton took {skeleton.GetBoneCount()} of the model's " +
				$"{rig.BoneCount} bones; refusing to bind a skin to it");
			skeleton.QueueFree();
			return null;
		}

		for (int i = 0; i < rig.BoneCount; ++i)
		{
			int parent = rig.Parents[i];
			if (parent >= 0 && parent < rig.BoneCount && parent != i)
			{
				skeleton.SetBoneParent(i, parent);
			}
		}

		// THE MAP, BY NAME, because the name is the only key the two rigs share.
		//
		// First match wins. Names are interned in the guest and a rig may legitimately repeat
		// one, so "the guest bone called X" is not guaranteed unique — taking the first keeps
		// the map a function and keeps it stable between frames, which matters more here than
		// resolving a duplicate cleverly.
		int[] modelToGuest = SelectBoneMap(rig, guestNames, guestParents, out bool fellBackToByName, out int mapped);
		if (fellBackToByName)
		{
			string warn = $"[rig] MapByTree fell back to byName on '{string.Join("/", rig.Names[..Math.Min(3, rig.Names.Length)])}' " +
				$"({rig.BoneCount} bones): hierarchy wrapper mismatch dropped tree matches below 50% of name matches";
			if (ReportedTreeFallbacks.Add(warn))
			{
				GD.PushWarning(warn);
			}
		}

		var unmapped = new List<string>();
		for (int m = 0; m < rig.BoneCount; ++m)
		{
			if (modelToGuest[m] < 0 && rig.Parents[m] >= 0)
			{
				// A model ROOT is not a miss. The guest pins it to its skeleton's root before
				// comparing any name (`sub_82B7F648` → `sub_82B7F4C8`: `stw r8, 8(r29)` stores
				// the skeleton root's index into the model root's node), the root of all 299
				// skeletons in the animation table is `Locator`, so no name ever matches it, and
				// that root's pose is stamped identity (`sub_821F57D0`) —
				// the rest every shipped model root carries (919 of 919 rigged models). Left
				// unmapped it draws at that rest, which is what the guest draws.
				//
				// NAME the miss, and say where it sits in the hierarchy. An unmapped bone keeps
				// its LOCAL rest under its parent and rides with it (`WriteBlended`, as
				// `sub_8222E2B8` composes the guest's own unmapped bones); what tears is geometry
				// weighted to it while mapped neighbours move. The child count is the tell.
				int children = 0;
				for (int c = 0; c < rig.BoneCount; ++c)
				{
					if (rig.Parents[c] == m)
					{
						++children;
					}
				}

				unmapped.Add($"'{rig.Names[m]}'[{m}] parent={rig.Parents[m]} children={children}");
			}
		}

		(float bindGap, string bindGapBone, float guestReach) = SetRest(skeleton, rig, modelToGuest, guestRest);
		(Quaternion[] clipRestRotation, Vector3[] clipRestPosition) =
			BuildClipRestPose(rig, modelToGuest, guestParents, guestRest);

		// ONCE PER DISTINCT FINDING, not once per instance.
		//
		// This is a property of the MODEL, and a street holds a hundred copies of the same
		// lamp — so the run emitted a hundred identical lines and pushed everything after it
		// off the end of the log. A diagnostic that buries the rest of the report is a
		// diagnostic that costs more than it tells, and it hid the entity report three runs
		// running. Keyed on the message so a genuinely different miss still prints.
		if (unmapped.Count != 0)
		{
			string line = $"[rig] {unmapped.Count} model bone(s) with no guest bone of that " +
				$"name keep their local rest under their parent (the guest's unmapped palette " +
				$"entry, sub_8222E2B8): " + string.Join(", ", unmapped);
			if (_reportedUnmapped.Add(line))
			{
				GD.Print(line);
			}
		}

		// NO NAME MATCHED: the guest's own model→skeleton map (`sub_82B7F4C8`, CRC-32 of the
		// full name, `sub_823B0A38`) matches nothing below the root either, so the guest draws
		// this mesh at its rest whatever its skeleton plays. Both tables are printed because
		// that verdict belongs to the data — the mesh was authored on another rig's names.
		if (mapped == 0 && unmapped.Count != 0)
		{
			string line = $"[rig] model names {{{string.Join(", ", rig.Names)}}} share none " +
				$"with the guest skeleton {{{string.Join(", ", guestNames)}}} — the guest leaves " +
				$"this mesh at rest too";
			if (_reportedUnmapped.Add(line))
			{
				GD.Print(line);
			}
		}

		return new Engine_EntitySkeleton(
			skeleton, rig, modelToGuest, guestNames.Length, mapped)
		{
			BindGap = bindGap,
			BindGapBone = bindGapBone,
			GuestRestReach = guestReach,
			SkeletonKey = skeletonKey,
			GuestParents = guestParents,
			ClipRestRotation = clipRestRotation,
			ClipRestPosition = clipRestPosition,
		};
	}

	/// <summary>
	/// Builds the per-model-bone local rest pose for clip evaluation (<c>sub_822351B0</c>), taking
	/// the guest runtime skeleton's reference pose (<c>skel+0x90</c>) for every mapped non-root bone
	/// whose parent hierarchy agrees with the guest skeleton, and preserving the <c>.mdl</c> local
	/// rest for unmapped bones, parent-mismatched flat-name fallbacks, or non-finite values.
	/// </summary>
	internal static (Quaternion[] Rotation, Vector3[] Position) BuildClipRestPose(
		Engine_MdlRig rig,
		int[] modelToGuest,
		int[]? guestParents,
		HostBridge.BonePose? guestRest)
	{
		int count = rig.BoneCount;
		var rotations = new Quaternion[count];
		var positions = new Vector3[count];

		int[]? parents = guestParents ?? guestRest?.Parents;
		int guestRoot = parents is not null ? System.Array.IndexOf(parents, -1) : -1;

		for (int m = 0; m < count; ++m)
		{
			int pm = rig.Parents[m];
			if (pm < 0 || pm >= count || pm == m)
			{
				rotations[m] = Quaternion.Identity;
				positions[m] = Vector3.Zero;
				continue;
			}

			Transform3D modelLocal = ToGodot(rig.Rotation(m), rig.Translation(m), rig.Scale(m));
			Quaternion rot = modelLocal.Basis.GetRotationQuaternion();
			Vector3 pos = modelLocal.Origin;

			int g = m < modelToGuest.Length ? modelToGuest[m] : -1;
			if (guestRest is { } rest && g >= 0 && g < rest.BoneCount)
			{
				int mappedParent = pm < modelToGuest.Length ? modelToGuest[pm] : -1;
				bool parentAligned = parents is not null && g < parents.Length &&
					((mappedParent >= 0 && parents[g] == mappedParent) ||
					 (rig.Parents[pm] < 0 && guestRoot >= 0 && parents[g] == guestRoot));

				if (parentAligned)
				{
					Quaternion rawRot = rest.Rotation(g);
					Vector3 guestPos = Swizzle(rest.Translation(g));
					if (rawRot.IsFinite() && rawRot.LengthSquared() > 1e-8f && guestPos.IsFinite())
					{
						rot = GuestRotation(rawRot).Normalized();
						pos = guestPos;
					}
				}
			}

			rotations[m] = rot;
			positions[m] = pos;
		}

		return (rotations, positions);
	}

	/// <summary>
	/// Selects between <see cref="MapByTree"/> and flat name matching. Falls back to flat name matching
	/// when an `.mdl` intermediate wrapper bone drops <see cref="MapByTree"/> matches below 50% of flat
	/// name matches. Pure helper for headless unit tests.
	/// </summary>
	internal static int[] SelectBoneMap(
		Engine_MdlRig rig,
		string[] guestNames,
		int[]? guestParents,
		out bool fellBackToByName,
		out int mapped)
	{
		var byName = new Dictionary<string, int>(guestNames.Length);
		for (int g = 0; g < guestNames.Length; ++g)
		{
			if (guestNames[g].Length != 0)
			{
				byName.TryAdd(guestNames[g], g);
			}
		}

		var nameMap = new int[rig.BoneCount];
		int nameMapped = 0;
		for (int m = 0; m < rig.BoneCount; ++m)
		{
			int g = byName.TryGetValue(rig.Names[m], out int found) ? found : -1;
			nameMap[m] = g;
			if (g >= 0)
			{
				++nameMapped;
			}
		}

		if (guestParents is { } parents && parents.Length == guestNames.Length)
		{
			int[] treeMap = MapByTree(rig, guestNames, parents);
			int treeMapped = 0;
			for (int m = 0; m < treeMap.Length; ++m)
			{
				if (treeMap[m] >= 0)
				{
					++treeMapped;
				}
			}

			if (treeMapped < nameMapped && treeMapped * 2 < nameMapped)
			{
				fellBackToByName = true;
				mapped = nameMapped;
				return nameMap;
			}

			fellBackToByName = false;
			mapped = treeMapped;
			return treeMap;
		}

		fellBackToByName = false;
		mapped = nameMapped;
		return nameMap;
	}

	/// <summary>
	/// The guest's own model→skeleton map (`sub_82B7F648`): both bone tables become trees
	/// (`sub_82B7F348`, the skeleton's from each entry's parent word), the model's root is paired
	/// with the skeleton's FIRST root whatever either is called, and below a paired node only its
	/// children are compared, by the CRC-32 of the full name (`sub_82B7F4C8`, `sub_823B0A38`). A
	/// bone whose parent did not pair is not paired, even when the skeleton has a bone of its
	/// name elsewhere — a held lantern's `FX_Particle_DummyObject` never takes the carrier's.
	/// A model root pairs only where its name is the skeleton root's (an identity either way:
	/// the guest stamps that root identity, `sub_821F57D0`).
	/// </summary>
	private static int[] MapByTree(Engine_MdlRig rig, string[] guestNames, int[] guestParents)
	{
		int guestRoot = System.Array.IndexOf(guestParents, -1);
		var children = new Dictionary<(int Parent, string Name), int>(guestNames.Length);
		for (int g = 0; g < guestNames.Length; ++g)
		{
			if (guestParents[g] >= 0 && guestNames[g].Length != 0)
			{
				children.TryAdd((guestParents[g], guestNames[g]), g);
			}
		}

		const int Unresolved = -2;
		var map = new int[rig.BoneCount];
		System.Array.Fill(map, Unresolved);

		int Resolve(int m, int depth)
		{
			if (map[m] != Unresolved)
			{
				return map[m];
			}

			int parent = rig.Parents[m];
			if (parent < 0 || parent >= rig.BoneCount || parent == m || depth > rig.BoneCount)
			{
				map[m] = guestRoot >= 0 && rig.Names[m] == guestNames[guestRoot] ? guestRoot : -1;
				return map[m];
			}

			int anchor = rig.Parents[parent] < 0 ? guestRoot : Resolve(parent, depth + 1);
			map[m] = anchor >= 0 && children.TryGetValue((anchor, rig.Names[m]), out int g) ? g : -1;
			return map[m];
		}

		for (int m = 0; m < rig.BoneCount; ++m)
		{
			Resolve(m, 0);
		}

		return map;
	}

	/// <summary>
	/// Gives the skeleton its BIND POSE, from THE MODEL FILE, and measures how far the guest's
	/// own bind sits from it.
	///
	/// THE BIND MUST MATCH THE SPACE THE VERTICES ARE AUTHORED IN, WHICH IS THE MODEL'S.
	/// Skinning is <c>Σ wᵢ · pose_i · bind_i⁻¹ · v</c>, and <c>v</c> comes out of the `.mdl`, so
	/// <c>bind</c> has to be the `.mdl`'s. A previous pass took the bind from the guest instead,
	/// reasoning that the pose and the bind should come from the same rig — which sounds right
	/// and is wrong, because the vertex is the third term and it does not move.
	///
	/// The run that refuted it: the child hero's mesh is 1.3839 tall, its model bind 1.3797, and
	/// the guest's bind for the same entity **1.8542** — an ADULT skeleton, its X matching the
	/// adult composite's to seven digits. The hero's runtime rig is the grown-up one and the
	/// child's proportions live in the LIVE pose, not the reference pose. Binding a child mesh
	/// through an adult bind is what left that one character in shards after every other
	/// character had come good.
	///
	/// So the guest's rest is read only to be MEASURED against the model's. A large gap is worth
	/// knowing about — it is real, and it is why the idea was tempting — but it is not a licence
	/// to use it.
	/// </summary>
	private static (float Gap, string Bone, float GuestReach) SetRest(
		Skeleton3D skeleton, Engine_MdlRig rig, int[] modelToGuest, HostBridge.BonePose? guestRest)
	{
		float gap = 0f;
		string gapBone = string.Empty;

		// The guest's rest is LOCAL and needs the same parent walk its live pose does NOT — see
		// `RefiiHostGetEntityRestPose`, which reads skeleton+0x90 and states as much, and
		// `sub_82B734B0`, the guest's own converter for it. Composed here in the GUEST's
		// numbering, because that is the numbering its parents are expressed in.
		Transform3D[]? guestGlobal = null;
		if (guestRest is { } bind && bind.BoneCount > 0)
		{
			guestGlobal = new Transform3D[bind.BoneCount];
			var rotation = new Quaternion[bind.BoneCount];
			var translation = new Vector3[bind.BoneCount];

			for (int g = 0; g < bind.BoneCount; ++g)
			{
				Quaternion r = GuestRotation(bind.Rotation(g));
				Vector3 t = Swizzle(bind.Translation(g));
				Vector3 guestScale = bind.Scale(g);
				var s = new Vector3(guestScale.X, guestScale.Z, guestScale.Y);

				int parent = bind.Parents[g];

				// THE SAME COMPOSITION THE LIVE POSE USES, because it is the same contract:
				// `sub_82B734B0` converts the rest through `sub_821F58D8` exactly as
				// `sub_821F57D0` converts the pose — a quaternion product and
				// `t_parent + rotate(q_parent, t_child)`, with the scale lane never read. A
				// Transform3D multiply would fold scale into the basis and shear every child of
				// a scaled bone. Element 0 is stamped identity by the converter, as it is there.
				if (g == 0)
				{
					rotation[0] = Quaternion.Identity;
					translation[0] = Vector3.Zero;
					s = Vector3.One;
				}
				else if (parent >= 0 && parent < g)
				{
					translation[g] = translation[parent] + (rotation[parent] * t);
					rotation[g] = rotation[parent] * r;
				}
				else
				{
					translation[g] = t;
					rotation[g] = r;
				}

				guestGlobal[g] = new Transform3D(
					new Basis(rotation[g]).ScaledLocal(s), translation[g]);
			}
		}

		// Walked parent-before-child — guaranteed, measured across all 919 rigged models — so a
		// parent's global rest is final before a child needs it to convert back to local.
		var global = new Transform3D[rig.BoneCount];
		for (int m = 0; m < rig.BoneCount; ++m)
		{
			Transform3D modelLocal =
				ToGodot(rig.Rotation(m), rig.Translation(m), rig.Scale(m));

			int parent = rig.Parents[m];
			Transform3D parentGlobal = parent >= 0 && parent < m
				? global[parent]
				: Transform3D.Identity;

			global[m] = parentGlobal * modelLocal;

			// MEASURED, NOT USED — see the note above on why the guest's bind is the wrong one.
			int g = modelToGuest[m];
			if (guestGlobal is not null && g >= 0 && g < guestGlobal.Length)
			{
				float apart = guestGlobal[g].Origin.DistanceTo(global[m].Origin);
				if (apart > gap)
				{
					gap = apart;
					gapBone = rig.Names[m];
				}
			}

			skeleton.SetBoneRest(m, modelLocal);

			// Seed the pose from the rest too, so a character drawn before its first live pose
			// arrives stands in bind rather than collapsing to the origin.
			skeleton.SetBonePosePosition(m, modelLocal.Origin);
			skeleton.SetBonePoseRotation(m, modelLocal.Basis.GetRotationQuaternion());
			skeleton.SetBonePoseScale(m, modelLocal.Basis.Scale);
		}

		float guestReach = 0f;
		if (guestGlobal is not null)
		{
			foreach (Transform3D bone in guestGlobal)
			{
				guestReach = Mathf.Max(guestReach, bone.Origin.Length());
			}
		}

		return (gap, gapBone, guestReach);
	}

}
