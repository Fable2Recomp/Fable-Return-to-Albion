using System.Collections.Generic;
using Godot;
using Refii.Core;
using Refii.Host;

namespace Refii.Game;

public partial class GameEntities
{

	private void BeginRowTiming()
	{
		System.Array.Clear(_rowTicks);
		System.Array.Clear(_rowCounts);
		System.Array.Clear(_stillRows);
		_rowOpen = -1;
	}

	/// <summary>Starts timing a row past the skip index, on a timed walk only.</summary>
	private void OpenRow(DynamicEntityRecord rec, in HostBridge.GuestEntity entity, long from)
	{
		if (!_timeSections)
		{
			return;
		}

		int kind;
		if (rec.Skeleton is not null)
		{
			kind = rec.Animator is { } animator && !animator.IsCharacterRig
				? RowRigProp : RowCharacter;
		}
		else
		{
			kind = entity.Changed ? RowChanged : RowStill;
			if (kind == RowStill)
			{
				int still = Due(entity.Address, ReconcileTicks) ? 0
					: rec.Node is null ? 1
					: entity.ModelHash == 0u && _reports < 10 ? 2
					: 3;
				++_stillRows[still];
				OpenDueRow(still == 0, from);
			}
		}

		_rowOpen = kind;
		_rowOpenFrom = from;
		++_rowCounts[kind];
	}

	/// <summary>Ends the open row's timing, if a row is open.</summary>
	private void CloseRow()
	{
		if (_rowOpen < 0)
		{
			return;
		}

		CloseDueRow();
		_rowTicks[_rowOpen] += System.Diagnostics.Stopwatch.GetTimestamp() - _rowOpenFrom;
		_rowOpen = -1;
	}

	/// <summary>A timed walk's sections as frame phases, beside "ent.pose" and "ent.place".</summary>
	private void RecordSections(long prologueTicks, long skipTicks, long clipTicks, long drawnTicks, double restMs, double toMs)
	{
		Refii.Core.Engine_FramePhases.Record("ent.prologue", prologueTicks * toMs, plot: false);
		Refii.Core.Engine_FramePhases.Record("ent.skip", skipTicks * toMs, plot: false);
		Refii.Core.Engine_FramePhases.Record("ent.clip", clipTicks * toMs, plot: false);
		Refii.Core.Engine_FramePhases.Record("ent.drawn", drawnTicks * toMs, plot: false);
		Refii.Core.Engine_FramePhases.Record("ent.rest", System.Math.Max(0.0, restMs), plot: false);
		for (int kind = 0; kind < RowPhaseNames.Length; ++kind)
		{
			Refii.Core.Engine_FramePhases.Record(RowPhaseNames[kind], _rowTicks[kind] * toMs, plot: false);
			TimedRowCounts[kind] = _rowCounts[kind];
		}

		System.Array.Copy(_stillRows, TimedStillRows, _stillRows.Length);
		RecordDuePhases(toMs);
	}

	/// <summary>The last walk's counts, for the metrics' entityWalk.</summary>
	private void PublishRowCounts(int entities, int posed, int posedWritten, int pastPrologue)
	{
		LastWalkEntities = entities;
		LastWalkPosed = posed;
		LastWalkPosedWritten = posedWritten;
		LastWalkPastPrologue = pastPrologue;
		LastWalkMovers = _movers.Count;
		LastWalkRigs = _rigged.Count;
		int nodeCount = 0;
		foreach (DynamicEntityRecord item in _entities.Values)
		{
			if (item.Node is not null) ++nodeCount;
		}
		LastWalkNodes = nodeCount;
		LastWalkAttached = _attached.Count;
	}

	private void OpenDueRow(bool due, long from)
	{
		_dueRow = due;
		_dueAt = from;
	}

	private void DueLap(int phase)
	{
		if (!_dueRow)
		{
			return;
		}

		long now = System.Diagnostics.Stopwatch.GetTimestamp();
		_dueTicks[phase] += now - _dueAt;
		_dueAt = now;
	}

	private void CloseDueRow()
	{
		DueLap(DueTail);
		_dueRow = false;
	}

	private void RecordDuePhases(double toMs)
	{
		for (int phase = 0; phase < DuePhaseNames.Length; ++phase)
		{
			Refii.Core.Engine_FramePhases.Record(DuePhaseNames[phase], _dueTicks[phase] * toMs, plot: false);
		}

		System.Array.Clear(_dueTicks);
	}

    public Dictionary<string, object?> DescribeTwins(string needle, bool apply = false)
    {
        string want = needle.ToLowerInvariant();
        int applied = -1;
        if (apply)
        {
            FillDrawnPlaces();
            applied = Refii.Entities.Engine_StaticWorldRegistry.HideAtPlaces(_drawnPlaces);
        }
        var live = new List<Dictionary<string, object?>>();
        foreach (DynamicEntityRecord rec in _entities.Values)
        {
            if (rec.Node is not { } node || !GodotObject.IsInstanceValid(node))
            {
                continue;
            }
            string? key = rec.ModelHash == 0u ? null : ModelKeyFor(rec.ModelHash);
            if (key is null || !key.Contains(want, System.StringComparison.Ordinal))
            {
                continue;
            }

            Vector3 at = node.GlobalTransform.Origin;
            live.Add(new Dictionary<string, object?>
            {
                ["address"] = $"{rec.Address:X8}",
                ["model"] = key,
                ["modelHash"] = $"{rec.ModelHash:X8}",
                ["record"] = $"{rec.RecordHash:X8}",
                ["at"] = $"{at.X:F2},{at.Y:F2},{at.Z:F2}",
                ["visible"] = node.Visible,
                ["rigged"] = rec.Skeleton is not null,
                ["adopted"] = false,
                ["seen"] = true,
            });
        }

        int drawnKeys = 0;
        FillDrawnPlaces();
        foreach ((string key, Vector3 _) in _drawnPlaces)
        {
            if (key.Contains(want, System.StringComparison.Ordinal))
            {
                ++drawnKeys;
            }
        }

        return new Dictionary<string, object?>
        {
            ["live"] = live,
            ["drawnPlaces"] = drawnKeys,
            ["drawnTotal"] = _drawnPlaces.Count,
            ["applied"] = applied,
            ["ticks"] = _ticks,
            ["everSettled"] = _everSettled,
            ["twins"] = Refii.Entities.Engine_StaticWorldRegistry.DescribeByModel(want, _drawnPlaces),
        };
    }

    public Dictionary<string, object?> DescribeDoubles(float radius)
    {
        var pairs = new List<Dictionary<string, object?>>();
        var unresolved = new List<Dictionary<string, object?>>();

        var grid = new Dictionary<(int, int, int), List<int>>();
        List<(string Model, Vector3 At, uint Record, bool Adopted, string Node)> drawn =
            Refii.Entities.Engine_StaticWorldRegistry.DrawnStaticNodes();
        for (int i = 0; i < drawn.Count; i++)
        {
            (int, int, int) cell = Cell(drawn[i].At);
            if (!grid.TryGetValue(cell, out List<int>? list))
            {
                list = new List<int>();
                grid[cell] = list;
            }

            list.Add(i);
        }

        float limit = radius * radius;
        int drawnEntityCount = 0;
        var ownNodes = new List<Dictionary<string, object?>>();
        foreach (DynamicEntityRecord rec in _entities.Values)
        {
            if (rec.Node is not { } node || !GodotObject.IsInstanceValid(node))
            {
                continue;
            }
            ++drawnEntityCount;
            if (!node.Visible)
            {
                continue;
            }

            string? key = rec.ModelHash == 0u ? null : ModelKeyFor(rec.ModelHash);
            if (node.IsInsideTree())
            {
                Vector3 at = node.GlobalTransform.Origin;
                if (key is null)
                {
                    unresolved.Add(new Dictionary<string, object?>
                    {
                        ["address"] = $"{rec.Address:X8}",
                        ["modelHash"] = $"{rec.ModelHash:X8}",
                        ["record"] = $"{rec.RecordHash:X8}",
                        ["at"] = $"{at.X:F2},{at.Y:F2},{at.Z:F2}",
                    });
                }

                (int cx, int cy, int cz) = Cell(at);
                for (int dx = -1; dx <= 1; dx++)
                {
                    for (int dy = -1; dy <= 1; dy++)
                    {
                        for (int dz = -1; dz <= 1; dz++)
                        {
                            if (!grid.TryGetValue((cx + dx, cy + dy, cz + dz), out List<int>? list))
                            {
                                continue;
                            }

                            foreach (int i in list)
                            {
                                float d2 = drawn[i].At.DistanceSquaredTo(at);
                                if (d2 > limit)
                                {
                                    continue;
                                }

                                pairs.Add(new Dictionary<string, object?>
                                {
                                    ["address"] = $"{rec.Address:X8}",
                                    ["entityModel"] = key,
                                    ["entityRecord"] = $"{rec.RecordHash:X8}",
                                    ["rigged"] = rec.Skeleton is not null,
                                    ["adopted"] = false,
                                    ["twinModel"] = drawn[i].Model,
                                    ["twinNode"] = drawn[i].Node,
                                    ["twinRecord"] = drawn[i].Record == 0u ? null : $"{drawn[i].Record:X8}",
                                    ["twinAdopted"] = drawn[i].Adopted,
                                    ["distance"] = $"{Mathf.Sqrt(d2):F3}",
                                    ["at"] = $"{at.X:F2},{at.Y:F2},{at.Z:F2}",
                                });
                            }
                        }
                    }
                }
            }

            if (rec.RecordHash != 0u && Refii.Entities.Engine_StaticWorldRegistry.HasRecord(rec.RecordHash))
            {
                Vector3 at = node.GlobalTransform.Origin;
                ownNodes.Add(new Dictionary<string, object?>
                {
                    ["address"] = $"{rec.Address:X8}",
                    ["record"] = $"{rec.RecordHash:X8}",
                    ["entityModel"] = key,
                    ["twinModels"] = Refii.Entities.Engine_StaticWorldRegistry.ModelsOfRecord(rec.RecordHash),
                    ["rigged"] = rec.Skeleton is not null,
                    ["at"] = $"{at.X:F2},{at.Y:F2},{at.Z:F2}",
                });
            }
        }

        return new Dictionary<string, object?>
        {
            ["ticks"] = _ticks,
            ["drawnEntities"] = drawnEntityCount,
            ["drawnTwins"] = drawn.Count,
            ["pairs"] = pairs,
            ["unresolvedModel"] = unresolved,
            ["ownNodesWithRecordTwin"] = ownNodes,
        };
    }

    /// <summary>
    /// Checks that the MESH's bone indices and the GUEST's skeleton are the same numbering.
    ///
    /// They may well not be, and that is the leading explanation for characters rendering as
    /// a collapsed fan of triangles. The guest does not hand vertex bone indices straight to
    /// the skeleton: `sub_8222E2B8` builds a per-LOD bone PALETTE and remaps through it
    /// (`v23 = *(v19 + *(v11 + 20))`, a per-LOD table) before concatenating matrices. If the
    /// mesh indices address that palette rather than the skeleton, then binding them to a
    /// Skeleton3D built in skeleton order attaches every vertex to the wrong bone — which
    /// looks exactly like broken weights or a broken rig, and is neither.
    ///
    /// Reported rather than worked around, because the fix depends on which it is: equal
    /// counts and an in-range maximum means the numbering agrees and the fault is elsewhere;
    /// a maximum at or above the skeleton's bone count proves a remap is missing.
    /// </summary>
    /// <summary>
    /// How much geometry is weighted to a bone the guest never drives — ACROSS EVERY SURFACE.
    ///
    /// With the bone bounds now matching the bind pose, the skeleton is right and whatever is
    /// left is about which vertices attach where. A bone the guest does not name keeps its bind
    /// transform for ever while its parent moves, so any vertex weighted to it is anchored in
    /// place while the rest of the body walks away — which on screen is a flat sheet of
    /// triangles fanning between the character and where that bone used to be. That is the
    /// shape actually on screen, and it is a different fault from a rig that explodes.
    ///
    /// EVERY SURFACE, not surface 0. A composite character is a body plus a head plus garments,
    /// concatenated as separate surfaces, and the body is usually first — so a garment left
    /// behind is invisible to a probe that only ever looks at surface 0. The pale sheets hang
    /// off forearms and chests, which is where garments are.
    ///
    /// Weight-bearing only: an index with a zero weight influences nothing and is common
    /// padding, so counting it would report tearing on meshes that are perfectly fine.
    /// </summary>
    private static void ReportUndrivenWeights(
        ArrayMesh array, Refii.Entities.Engine_EntitySkeleton skeleton)
    {
        var byBone = new Dictionary<int, int>();
        int affected = 0;
        int total = 0;

        for (int s = 0; s < array.GetSurfaceCount(); ++s)
        {
            if (!Refii.Models.Engine_MdlSurfaceArrays.TryGetRecorded(array, s, out Godot.Collections.Array arrays))
            {
                return;
            }
            if (arrays.Count <= (int)Mesh.ArrayType.Weights ||
                arrays[(int)Mesh.ArrayType.Bones].VariantType == Variant.Type.Nil ||
                arrays[(int)Mesh.ArrayType.Weights].VariantType == Variant.Type.Nil)
            {
                continue;
            }

            int[] bones = arrays[(int)Mesh.ArrayType.Bones].AsInt32Array();
            float[] weights = arrays[(int)Mesh.ArrayType.Weights].AsFloat32Array();

            for (int v = 0; v + 3 < bones.Length && v + 3 < weights.Length; v += 4)
            {
                ++total;
                bool torn = false;
                for (int k = 0; k < 4; ++k)
                {
                    if (weights[v + k] <= 0.0001f || skeleton.IsPosed(bones[v + k]))
                    {
                        continue;
                    }

                    torn = true;
                    byBone.TryGetValue(bones[v + k], out int count);
                    byBone[bones[v + k]] = count + 1;
                }

                if (torn)
                {
                    ++affected;
                }
            }
        }

        if (affected == 0)
        {
            GD.Print($"    every weighted vertex of {total} attaches to a bone the guest " +
                "drives — nothing is anchored in bind");
            return;
        }

        var worst = new List<KeyValuePair<int, int>>(byBone);
        worst.Sort((a, b) => b.Value.CompareTo(a.Value));

        var named = new List<string>();
        for (int i = 0; i < worst.Count && i < 5; ++i)
        {
            named.Add($"'{skeleton.BoneName(worst[i].Key)}'[{worst[i].Key}] x{worst[i].Value}");
        }

        GD.Print($"    ANCHORED IN BIND: {affected} of {total} vertices carry weight on a bone " +
            $"the guest never drives, across {byBone.Count} such bone(s) — " +
            string.Join(", ", named) +
            " — those vertices stay put while their parents move, which is the sheet of " +
            "triangles on screen");
    }

    private void ReportRig(Mesh mesh, Refii.Entities.Engine_EntitySkeleton skeleton)
    {
        if (_rigReports >= RigReportLimit || mesh is not ArrayMesh array || array.GetSurfaceCount() == 0 ||
            !Refii.Models.Engine_MdlSurfaceArrays.TryGetRecorded(array, 0, out Godot.Collections.Array surface))
        {
            return;
        }
        if (surface.Count <= (int)Mesh.ArrayType.Bones ||
            surface[(int)Mesh.ArrayType.Bones].VariantType == Variant.Type.Nil)
        {
            ++_rigReports;
            GD.Print($"[rig] '{array.ResourceName}' has NO bone array — it is rigged in the " +
                "guest but our mesh reader produced no weights, so it can only draw in bind pose");
            return;
        }

        // ONLY REPORT THINGS THAT ARE ACTUALLY SKINNED, and spend the report budget on them.
        //
        // The first run of this burned all three reports on a lamp post and a cemetery gate —
        // props that carry a skeleton but weight every vertex to bone 0, so they exercise none
        // of the skinning and answer none of the question. The characters, which are the whole
        // reason this exists, never got a line. A cap that fires before the interesting case is
        // not a diagnostic; it is a way of not looking.
        int[] probe = surface[(int)Mesh.ArrayType.Bones].AsInt32Array();
        int probeHighest = 0;
        foreach (int id in probe)
        {
            if (id > probeHighest)
            {
                probeHighest = id;
            }
        }

        if (probeHighest == 0)
        {
            return;  // single-bone prop, not a rig
        }

        ++_rigReports;

        int[] bones = surface[(int)Mesh.ArrayType.Bones].AsInt32Array();
        float[] weights = surface[(int)Mesh.ArrayType.Weights].AsFloat32Array();

        int highest = -1;
        foreach (int bone in bones)
        {
            if (bone > highest)
            {
                highest = bone;
            }
        }

        // Weight sums, because Godot expects them normalised and a mesh whose weights sum to
        // something else collapses toward the origin in its own right.
        int unnormalised = 0;
        for (int v = 0; v + 3 < weights.Length; v += 4)
        {
            float sum = weights[v] + weights[v + 1] + weights[v + 2] + weights[v + 3];
            if (Mathf.Abs(sum - 1f) > 0.01f)
            {
                ++unnormalised;
            }
        }

        // Now that the skeleton IS the model's table this should never be out of range, and
        // that is exactly why it is still checked: it is the assertion that the numbering the
        // skin binds through and the numbering the vertices index are the same one.
        GD.Print($"[rig] '{array.ResourceName}': mesh highest bone index={highest}, " +
            $"skeleton bones={skeleton.BoneCount} (guest rig {skeleton.GuestBoneCount}, " +
            $"{skeleton.Mapped} mapped by name), " +
            $"{unnormalised} of {weights.Length / 4} vertices have weights that do not sum to 1" +
            (highest >= skeleton.BoneCount
                ? " — OUT OF RANGE, the skeleton is not the model's table"
                : " — in range"));

        // The bind is the MODEL's, because that is the space the vertices are authored in. This
        // line is how far the GUEST's own bind sits from it — informative, deliberately unused.
        // The child hero is the reason: its guest bind is the adult rig, 1.85 against a 1.38
        // mesh, so "same rig as the pose" is the wrong rule and this number is the proof.
        GD.Print($"    bind: from the MODEL" +
            (skeleton.BindGap > 0.0005f
                ? $"; the guest's own bind differs by up to {skeleton.BindGap:0.####} at " +
                  $"'{skeleton.BindGapBone}' — measured, not used"
                : "; the guest's bind agrees with it"));

        ReportUndrivenWeights(array, skeleton);

        // The decisive comparison, and the one that needs no camera. If the bind bounds do not
        // resemble the mesh the rig is wrong before the guest's pose is even applied; if they
        // do and the live bounds do not, the pose feed is what breaks it. Screenshots could not
        // separate those — four runs in a row put no character in frame at all.
        Aabb mesh3d = array.GetAabb();
        Aabb bind = skeleton.Bounds(rest: true);
        Aabb live = skeleton.Bounds(rest: false);

        GD.Print($"    mesh aabb pos={mesh3d.Position} size={mesh3d.Size}");
        GD.Print($"    bind bones pos={bind.Position} size={bind.Size}");
        GD.Print($"    live bones pos={live.Position} size={live.Size}");

        // WHICH bone, when the live bounds do not resemble the mesh. A rig whose live extent is
        // several times its bind extent has one chain flying off, and the name plus the parent's
        // position says whether the composition is at fault or that single bone's transform is.
        if (live.Size.Length() > bind.Size.Length() * 2f)
        {
            GD.Print($"    EXPLODED — live extent is {live.Size.Length() / bind.Size.Length():0.#}x " +
                $"the bind extent{skeleton.DescribeOutlier()}");
        }
    }

    /// <summary>
    /// Frames one entity's head (or its whole body) in a private viewport that shares the
    /// world, so the debug channel can look at a face without moving the player's camera. One
    /// render is queued; the image is ready on the following frame.
    /// </summary>
    public bool ArmCloseup(uint address, string bone, float distance, int size)
    {
        if (!_entities.TryGetValue(address, out DynamicEntityRecord? rec) ||
            rec.Node is not { } node || !GodotObject.IsInstanceValid(node))
        {
            return false;
        }

        if (_closeup is null)
        {
            _closeup = new SubViewport
            {
                Size = new Vector2I(size, size),
                RenderTargetUpdateMode = SubViewport.UpdateMode.Disabled,
                RenderTargetClearMode = SubViewport.ClearMode.Always,
                World3D = GetViewport().World3D,
                Msaa3D = Viewport.Msaa.Msaa4X,
            };
            _closeupCamera = new Camera3D { Current = true, Near = 0.02f, Far = 50f, Fov = 30f };
            _closeup.AddChild(_closeupCamera);
            AddChild(_closeup);
        }

        _closeup.Size = new Vector2I(size, size);
        Vector3 target = node.GlobalTransform.Origin + Vector3.Up;
        Vector3 forward = -node.GlobalTransform.Basis.Z;
        if (rec.Skeleton is { } rig &&
            bone.Length != 0 && rig.TryBone(bone, out int index))
        {
            Transform3D boneGlobal = node.GlobalTransform * rig.Node.GetBoneGlobalPose(index);
            target = boneGlobal.Origin;
        }

        // In front of the face: the character's forward is its -Z the way the placement
        // conversion builds it, and a camera looks down its own -Z.
        Vector3 eye = target + forward.Normalized() * distance;
        _closeupCamera!.GlobalTransform = new Transform3D(Basis.Identity, eye).LookingAt(target, Vector3.Up);
        _closeup.RenderTargetUpdateMode = SubViewport.UpdateMode.Once;
        return true;
    }

    /// <summary>Every clip-driven rig, for the debug channel: address, driven frames, fallback.</summary>
    public List<Dictionary<string, object?>> DescribeAnimators()
    {
        var rows = new List<Dictionary<string, object?>>();
        ulong nowMs = Time.GetTicksMsec();
        for (int i = 0; i < _rigged.Count; ++i)
        {
            DynamicEntityRecord rec = _rigged[i];
            if (rec.Animator is not { } animator || !animator.Alive)
            {
                continue;
            }

            rows.Add(new Dictionary<string, object?>
            {
                ["address"] = $"{rec.Address:X8}",
                ["seenMsAgo"] = rec.OracleSlot >= 0 &&
                    Refii.Core.Engine_VisibilityOracle.Query(rec.OracleSlot) is
                        Refii.Core.Engine_VisibilityOracle.VisibilityTier.VisibleNear or
                        Refii.Core.Engine_VisibilityOracle.VisibilityTier.VisibleFar
                    ? 0L
                    : -1L,
                ["writeAskedMsAgo"] = rec.BoneWriteAskedMs != 0ul
                    ? (long)(nowMs - rec.BoneWriteAskedMs)
                    : -1L,
                ["driven"] = animator.Driven,
                ["lastFallback"] = animator.LastFallback,
                ["bones"] = animator.BoneCount,
                ["restBones"] = animator.LastRestBones,
                ["mostlyRestFrames"] = animator.MostlyRestFrames,
                ["topClip"] = $"{animator.LastTopKey:X8}",
                ["topShare"] = animator.LastTopShare,
                ["postOps"] = animator.PostOpsApplied,
                ["channels"] = animator.LastChannels,
                ["overlays"] = animator.LastOverlays,
                ["clips"] = animator.DescribeClips(),
            });
        }

        return rows;
    }

    public Dictionary<string, object?>? DescribeSkinning(uint address, string anchor)
    {
        if (!_entities.TryGetValue(address, out DynamicEntityRecord? rec) ||
            rec.Node is not { } node || !GodotObject.IsInstanceValid(node) ||
            rec.Skeleton is not { } rig)
        {
            return null;
        }

        Skeleton3D sk = rig.Node;
        int bones = sk.GetBoneCount();
        var result = new Dictionary<string, object?>
        {
            ["node"] = node.GetPath().ToString(),
            ["skeletonPath"] = node.Skeleton.ToString(),
            ["bones"] = bones,
            ["skinIsRigs"] = ReferenceEquals(node.Skin, rig.Skin),
        };

        var tree = new List<string>();
        void Walk(Node at, int depth)
        {
            if (tree.Count >= 64)
            {
                return;
            }

            string shown = at is Node3D spatial ? $" visible={spatial.Visible}" : string.Empty;
            string mesh = at is MeshInstance3D instance
                ? $" mesh={instance.Mesh?.GetSurfaceCount() ?? 0} surfaces skin={(instance.Skin is null ? "none" : instance.Skin.GetBindCount().ToString())} layers={instance.Layers:X}"
                : string.Empty;
            tree.Add($"{new string(' ', depth * 2)}{at.Name} [{at.GetType().Name}]{shown}{mesh}");
            foreach (Node child in at.GetChildren())
            {
                Walk(child, depth + 1);
            }
        }

        Walk(node, 0);
        result["tree"] = tree;

        Skin? skin = node.Skin;
        if (skin is null || node.Mesh is not ArrayMesh mesh)
        {
            result["error"] = "no skin or not an ArrayMesh";
            return result;
        }

        int binds = skin.GetBindCount();
        var palette = new Transform3D[binds];
        var badBinds = new List<string>();
        for (int i = 0; i < binds; ++i)
        {
            int bone = skin.GetBindBone(i);
            string named = skin.GetBindName(i).ToString();
            if (bone < 0 && named.Length != 0)
            {
                bone = sk.FindBone(named);
            }

            if (bone < 0 || bone >= bones)
            {
                badBinds.Add($"bind {i}: no bone (bone={bone} name='{named}')");
                palette[i] = Transform3D.Identity;
                continue;
            }

            Transform3D bind = skin.GetBindPose(i);
            Transform3D atRest = sk.GetBoneGlobalRest(bone) * bind;
            float offOrigin = atRest.Origin.Length();
            Vector3 scale = atRest.Basis.Scale;
            float offBasis = (atRest.Basis.X - Vector3.Right).Length() + (atRest.Basis.Y - Vector3.Up).Length() +
                (atRest.Basis.Z - Vector3.Back).Length();
            if (bone != i || offOrigin > 1e-3f || offBasis > 1e-3f)
            {
                badBinds.Add($"bind {i} -> bone {bone} '{sk.GetBoneName(bone)}': rest*bind origin={offOrigin:0.0000} basisOff={offBasis:0.0000} scale=({scale.X:0.000},{scale.Y:0.000},{scale.Z:0.000})");
            }

            palette[i] = sk.GetBoneGlobalPose(bone) * bind;
        }

        result["binds"] = binds;
        result["bindsNotInverseRest"] = badBinds;

        var scaled = new List<string>();
        for (int b = 0; b < bones; ++b)
        {
            Vector3 poseScale = sk.GetBonePoseScale(b);
            Vector3 globalScale = sk.GetBoneGlobalPose(b).Basis.Scale;
            if ((poseScale - Vector3.One).Length() > 1e-3f || (globalScale - Vector3.One).Length() > 1e-3f)
            {
                scaled.Add($"{b} '{sk.GetBoneName(b)}' pose=({poseScale.X:0.000},{poseScale.Y:0.000},{poseScale.Z:0.000}) global=({globalScale.X:0.000},{globalScale.Y:0.000},{globalScale.Z:0.000})");
            }
        }

        result["scaledBones"] = scaled;

        int anchorBone = sk.FindBone(anchor);
        result["anchor"] = anchorBone < 0 ? "none: displacement is from the bind position" : sk.GetBoneName(anchorBone);
        Transform3D rigid = anchorBone >= 0 && anchorBone < binds ? palette[anchorBone] : Transform3D.Identity;

        var surfaces = new List<object?>();
        for (int surface = 0; surface < mesh.GetSurfaceCount(); ++surface)
        {
            Godot.Collections.Array arrays = Refii.Models.Engine_MdlSurfaceArrays.Of(mesh, surface);
            Vector3[] positions = arrays[(int)Mesh.ArrayType.Vertex].AsVector3Array();
            int[] ids = arrays[(int)Mesh.ArrayType.Bones].AsInt32Array();
            float[] weights = arrays[(int)Mesh.ArrayType.Weights].AsFloat32Array();
            int per = positions.Length == 0 ? 0 : ids.Length / positions.Length;
            var worst = new List<(float Distance, int Vertex)>();
            int outOfRange = 0;
            int badSum = 0;
            for (int v = 0; v < positions.Length && per > 0; ++v)
            {
                Vector3 skinned = Vector3.Zero;
                float sum = 0f;
                for (int k = 0; k < per; ++k)
                {
                    float w = weights[(v * per) + k];
                    int id = ids[(v * per) + k];
                    if (w <= 0f)
                    {
                        continue;
                    }

                    if (id < 0 || id >= binds)
                    {
                        ++outOfRange;
                        continue;
                    }

                    skinned += (palette[id] * positions[v]) * w;
                    sum += w;
                }

                if (Mathf.Abs(sum - 1f) > 0.02f)
                {
                    ++badSum;
                }

                float distance = sum > 0f ? ((skinned / sum) - (rigid * positions[v])).Length() : 0f;
                worst.Add((distance, v));
            }

            worst.Sort((a, b) => b.Distance.CompareTo(a.Distance));
            var top = new List<string>();
            for (int i = 0; i < System.Math.Min(12, worst.Count); ++i)
            {
                int v = worst[i].Vertex;
                var influences = new List<string>();
                for (int k = 0; k < per; ++k)
                {
                    float w = weights[(v * per) + k];
                    int id = ids[(v * per) + k];
                    if (w > 0f)
                    {
                        influences.Add($"{(id >= 0 && id < bones ? sk.GetBoneName(id) : "?" + id)}@{w:0.00}");
                    }
                }

                top.Add($"v{v} moved {worst[i].Distance:0.000} at ({positions[v].X:0.00},{positions[v].Y:0.00},{positions[v].Z:0.00}) {string.Join(' ', influences)}");
            }

            int over = 0;
            foreach ((float distance, int _) in worst)
            {
                if (distance > 0.5f)
                {
                    ++over;
                }
            }

            surfaces.Add(new Dictionary<string, object?>
            {
                ["surface"] = surface,
                ["vertices"] = positions.Length,
                ["influencesPerVertex"] = per,
                ["idsOutOfRange"] = outOfRange,
                ["weightSumsOff"] = badSum,
                ["movedOverHalfUnit"] = over,
                ["furthest"] = top,
            });
        }

        result["surfaces"] = surfaces;
        return result;
    }

    public Dictionary<string, object?>? DescribeBones(uint address)
    {
        if (!_entities.TryGetValue(address, out DynamicEntityRecord? rec) ||
            rec.Node is not { } node || !GodotObject.IsInstanceValid(node))
        {
            return null;
        }

        var result = new Dictionary<string, object?>
        {
            ["visible"] = node.Visible && node.IsVisibleInTree(),
            ["surfaces"] = node.Mesh?.GetSurfaceCount() ?? 0,
            ["skinned"] = node.Skin is not null && !node.Skeleton.IsEmpty,
            ["twinHidden"] = Refii.Entities.Engine_StaticWorldRegistry.IsRecordHidden(node.GetMeta("entity_record", 0u).AsUInt32()),
            ["position"] = $"({node.GlobalPosition.X:0.00},{node.GlobalPosition.Y:0.00},{node.GlobalPosition.Z:0.00})",
        };

        if (rec.Skeleton is { } skeleton)
        {
            Skeleton3D sk = skeleton.Node;
            var bones = new List<string>();
            for (int b = 0; b < sk.GetBoneCount(); b++)
            {
                Transform3D pose = sk.GetBonePose(b);
                Vector3 e = pose.Basis.GetEuler() * (180f / Mathf.Pi);
                Vector3 g = (sk.GlobalTransform * sk.GetBoneGlobalPose(b)).Origin;
                Vector3 sc = sk.GetBonePoseScale(b);
                string scale = (sc - Vector3.One).LengthSquared() > 1e-6f ? $" scale=({sc.X:0.000},{sc.Y:0.000},{sc.Z:0.000})" : string.Empty;
                bones.Add($"{b} '{sk.GetBoneName(b)}' parent={sk.GetBoneParent(b)} rot=({e.X:0.0},{e.Y:0.0},{e.Z:0.0}) " +
                    $"local=({pose.Origin.X:0.00},{pose.Origin.Y:0.00},{pose.Origin.Z:0.00}) global=({g.X:0.00},{g.Y:0.00},{g.Z:0.00}){scale}");
            }

            result["bones"] = bones;
        }

        // THE GUEST'S OWN MORPH RECORD for this entity, as exported: what the rig applies.
        var morph = new List<string>();
        foreach (HostBridge.GuestBoneMorph m in HostBridge.GetBoneMorph(address))
        {
            morph.Add($"bone {m.Bone} off=({m.Offset.X:0.000},{m.Offset.Y:0.000},{m.Offset.Z:0.000}) sc=({m.Scale.X:0.000},{m.Scale.Y:0.000},{m.Scale.Z:0.000})");
        }

        result["morph"] = morph;

        // What the guest stated to its composite submit for this entity.
        var partMorphs = new List<string>();
        HostBridge.GuestPartMorph[] statedParts = HostBridge.GetEntityPartMorphs(address, out uint partGeneration);
        foreach (HostBridge.GuestPartMorph part in statedParts)
        {
            var targets = new List<string>();
            foreach ((uint model, float weight) in part.Targets)
            {
                targets.Add($"{model:X8}@{weight:0.000}");
            }

            partMorphs.Add($"{part.BaseModel:X8} <- {string.Join(' ', targets)}");
        }

        result["partMorphs"] = partMorphs;
        result["partMorphGeneration"] = partGeneration;
        result["partMorphStatements"] = HostBridge.PartMorphStatements;
        result["partMorphsMorphed"] = HostBridge.PartMorphsMorphed;

        var textureLayers = new List<string>();
        foreach (HostBridge.GuestTextureComposite composite in HostBridge.GetEntityTextureLayers(address, out _))
        {
            var layers = new List<string>();
            foreach (HostBridge.GuestTextureLayer layer in composite.Layers)
            {
                layers.Add($"{layer.Texture:X8} mode={layer.Mode} w={layer.Weight:0.000}" +
                    (layer.HasTint ? $" tint={layer.Tint:X8} b={layer.Brightness:0.00}" : string.Empty) +
                    $" '{Refii.Textures.Engine_TexPathIndex.Resolve(layer.Texture) ?? "?"}'");
            }

            textureLayers.Add($"{(composite.Overlay ? "OVERLAY " : string.Empty)}{composite.Original:X8} '{Refii.Textures.Engine_TexPathIndex.Resolve(composite.Original) ?? "?"}': {string.Join(" | ", layers)}");
        }

        result["textureLayers"] = textureLayers;
        List<HostBridge.GuestWornItem> worn = HostBridge.GetEntityWornItems(address);
        var wornLines = new List<string>();
        foreach (HostBridge.GuestWornItem item in worn)
        {
            string name = Refii.Gdb.Engine_GdbCatalog.All?.NameOf(item.Hash) ?? "?";
            Refii.Equipment.ItemDetail? detail = Refii.Entities.Engine_HiddenClusters.DetailFor(item.Hash);
            wornLines.Add($"{item.Hash:X8} '{name}'{(item.Female ? " female" : "")}{(item.Open ? " open" : "")} clusters=[{(detail is null ? "-" : string.Join(",", detail.ClustersCovered))}]");
        }

        result["worn"] = wornLines;
        var partLines = new List<string>();
        List<HostBridge.GuestPartHides> builtParts = HostBridge.GetEntityPartHides(address);
        Dictionary<uint, HashSet<string>> hiddenPerPart = Refii.Entities.Engine_HiddenClusters.HiddenPerPart(builtParts);
        foreach (HostBridge.GuestPartHides part in builtParts)
        {
            string hides = hiddenPerPart.TryGetValue(part.Hash, out HashSet<string>? set) ? string.Join(";", set) : "";
            partLines.Add($"{part.Hash:X8} layer {part.Layer}{(part.Body ? " body" : "")} covers=[{string.Join(";", part.Covers)}] hidden=[{hides}]");
        }

        result["parts"] = partLines;
        if (HostBridge.GetAnimPostOps(address) is { } post)
        {
            var opLines = new List<string>();
            foreach (HostBridge.GuestPostOp op in post.Ops)
            {
                opLines.Add($"{(op.Kind == 0 ? "aim" : "look")} uid {op.RecordUid:X8} mode {op.Mode} w {op.Weight:0.000} rw {op.RecordWeight:0.000} q0=({op.Targets[0].X:0.00},{op.Targets[0].Y:0.00},{op.Targets[0].Z:0.00},{op.Targets[0].W:0.00})");
            }

            result["postOps"] = new Dictionary<string, object?>
            {
                ["aimOn"] = post.AimOn,
                ["lookOn"] = post.LookOn,
                ["aimBones"] = post.AimBones,
                ["lookBones"] = post.LookBones,
                ["ops"] = opLines,
            };
        }
        if (rec.Node is { } owner && GodotObject.IsInstanceValid(owner) &&
            Refii.Entities.Engine_BodyVariants.SourceMesh(owner) is ArrayMesh ownerMesh)
        {
            string[] regions = Refii.Models.Engine_MdlMesh.SurfaceRegions(ownerMesh);
            var surfaceRegions = new List<string>();
            for (int s = 0; s < ownerMesh.GetSurfaceCount(); s++)
            {
                string region = s < regions.Length ? regions[s] : string.Empty;
                bool hidden = (Refii.Entities.Engine_HiddenClusters.CollapsedMask(owner) & (System.UInt128.One << s)) != System.UInt128.Zero;
                surfaceRegions.Add($"{s} '{ownerMesh.SurfaceGetName(s)}' region='{region}'{(hidden ? " HIDDEN" : "")}");
            }

            result["surfaceRegions"] = surfaceRegions;
        }

        return result;
    }

    /// <summary>
    /// What lights one entity, as numbers: the instance terms the shader was handed (probe SH,
    /// lightmap factor and bake mode, flat ambient) and every placed light whose range reaches
    /// it. An address of 0 is the hero.
    /// </summary>
    /// <summary>
    /// Bones whose global pose has a NEGATIVE determinant. Godot takes a skinned instance's facing
    /// from the NODE transform alone, so triangles skinned to a mirrored bone rasterise as back
    /// faces, and the material negates a back face's normal: that body region lights inside out.
    /// </summary>
    private static List<string> MirroredBones(MeshInstance3D node)
    {
        var found = new List<string>();
        if (node.Skeleton.IsEmpty || node.GetNodeOrNull<Skeleton3D>(node.Skeleton) is not Skeleton3D skeleton)
        {
            found.Add("(no skeleton)");
            return found;
        }

        int bones = skeleton.GetBoneCount();
        for (int bone = 0; bone < bones; bone++)
        {
            float determinant = skeleton.GetBoneGlobalPose(bone).Basis.Determinant();
            if (determinant < 0f)
            {
                found.Add($"{skeleton.GetBoneName(bone)} det={determinant:0.###}");
            }
        }

        found.Insert(0, $"{found.Count} of {bones} bones mirrored");
        return found;
    }

    public List<string> DescribeLooks(Vector3 eye, int take)
    {
        var rows = new List<(float Distance, uint Address, MeshInstance3D Node)>();
        foreach (DynamicEntityRecord rec in _entities.Values)
        {
            if (rec.Node is { } node && GodotObject.IsInstanceValid(node) && node.IsInsideTree() && node.IsVisibleInTree())
            {
                rows.Add((eye.DistanceTo(node.GlobalPosition), rec.Address, node));
            }
        }
        rows.Sort((a, b) => a.Distance.CompareTo(b.Distance));
        var described = new List<string>();
        foreach ((float distance, uint address, MeshInstance3D node) in rows.GetRange(0, System.Math.Min(take, rows.Count)))
        {
            string look = _entities.TryGetValue(address, out DynamicEntityRecord? rec)
                ? $"alpha={rec.LastLook.Alpha:0.00} cam={rec.LastLook.CameraAlpha:0.00} scale={rec.LastLook.Scale:0.00} tint=({rec.LastLook.TintLanes.X:0.00},{rec.LastLook.TintLanes.Y:0.00},{rec.LastLook.TintLanes.Z:0.00},{rec.LastLook.TintLanes.W:0.00}) flags=0x{rec.LastLook.Flags:X}"
                : "look=?";
            var composites = new List<string>();
            foreach (HostBridge.GuestTextureComposite c in HostBridge.GetEntityTextureLayers(address, out _))
            {
                var modes = string.Join("", System.Array.ConvertAll(c.Layers, l =>
                    $"{l.Mode}{(l.HasTint ? $"t{l.Tint:X8}" : "")}{(l.Brightness != 1f ? $"b{l.Brightness:0.00}" : "")}"));
                composites.Add($"0x{c.Original:X8}{(c.Wildcard ? "W" : "")}{(c.Overlay ? "O" : "")}[{modes}]");
            }
            string model = node.HasMeta(MetaEntityModel) ? $"0x{(uint)node.GetMeta(MetaEntityModel).AsInt64():X8}" : "?";
            described.Add($"{address:X8} d={distance:0.0} model={model} mesh='{node.Mesh?.ResourceName}' {look} " +
                $"transparency={node.Transparency:0.00} layers=0x{node.Layers:X} composites={composites.Count} {string.Join(" ", composites)}");
        }
        return described;
    }

    public Dictionary<string, object?>? DescribeLighting(uint address)
    {
        if (address == 0u)
        {
            address = HostBridge.HeroEntityAddress();
        }

        if (!_entities.TryGetValue(address, out DynamicEntityRecord? rec) ||
            rec.Node is not { } node || !GodotObject.IsInstanceValid(node) || !node.IsInsideTree())
        {
            return null;
        }

        Vector3 at = node.GlobalPosition;
        var result = new Dictionary<string, object?>
        {
            ["address"] = $"{address:X8}",
            ["at"] = $"({at.X:0.0},{at.Y:0.0},{at.Z:0.0})",
            ["layers"] = $"0x{node.Layers:X}",
            ["nodeDeterminant"] = node.GlobalTransform.Basis.Determinant(),
            ["mirroredBones"] = MirroredBones(node),
            ["castShadow"] = node.CastShadow.ToString(),
        };

        foreach (string parameter in new[]
            { "probe_r", "probe_g", "probe_b", "lightmap_colour", "ambient_colour", "darkening_colour" })
        {
            Variant value = node.GetInstanceShaderParameter(parameter);
            result[parameter] = value.VariantType == Variant.Type.Nil ? "unset" : value.ToString();
        }

        var lights = new List<Light3D>();
        Refii.Lighting.Engine_LevelLights.SnapshotLights(lights);
        var reaching = new List<(float Distance, string Row)>();
        foreach (Light3D light in lights)
        {
            if (!light.IsInsideTree() || !light.Visible)
            {
                continue;
            }

            float range = light is OmniLight3D omni ? omni.OmniRange
                : light is SpotLight3D spot ? spot.SpotRange : 0f;
            float distance = at.DistanceTo(light.GlobalPosition);
            if (distance > range)
            {
                continue;
            }

            Color c = Refii.Lighting.Engine_LightColour.Linear(light);
            reaching.Add((distance,
                $"{light.Name} {light.GetType().Name} d={distance:0.0} range={range:0.0} " +
                $"energy={light.LightEnergy:0.00} colour=({c.R:0.00},{c.G:0.00},{c.B:0.00}) " +
                $"shadow={light.ShadowEnabled} casters=0x{light.ShadowCasterMask:X}"));
        }

        reaching.Sort((a, b) => a.Distance.CompareTo(b.Distance));
        result["reaching"] = reaching.ConvertAll(row => row.Row);
        return result;
    }

    public List<Dictionary<string, object?>>? DescribeSurfaces(uint address)
    {
        if (!_entities.TryGetValue(address, out DynamicEntityRecord? rec) ||
            rec.Node is not { } node || !GodotObject.IsInstanceValid(node) ||
            Refii.Entities.Engine_BodyVariants.SourceMesh(node) is not { } mesh)
        {
            return null;
        }

        var rows = new List<Dictionary<string, object?>>();
        for (int surface = 0; surface < mesh.GetSurfaceCount(); ++surface)
        {
            var row = new Dictionary<string, object?>
            {
                ["surface"] = surface,
                ["name"] = mesh is ArrayMesh named ? named.SurfaceGetName(surface) : string.Empty,
            };

            if (mesh.SurfaceGetMaterial(surface) is ShaderMaterial material)
            {
                row["shader"] = Refii.Models.Engine_ShaderSpecialisation.PathOf(material.Shader);
                foreach (string parameter in new[]
                    { "albedo_tex", "normal_tex", "specular_tex", "emission_tex", "orm_tex" })
                {
                    if (material.GetShaderParameter(parameter).As<Texture2D>() is { } texture)
                    {
                        row[parameter] = texture.ResourcePath.Length != 0
                            ? texture.ResourcePath
                            : texture.ResourceName;
                    }
                }

                row["scissor"] = material.GetShaderParameter("alpha_scissor_on").AsBool();
            }
            else
            {
                row["material"] = mesh.SurfaceGetMaterial(surface)?.GetType().Name ?? "none";
            }

            rows.Add(row);
        }

        return rows;
    }

    public Dictionary<string, object?>? DescribeRig(uint address)
    {
        if (!_entities.TryGetValue(address, out DynamicEntityRecord? rec) || rec.Skeleton is not { } rig)
        {
            return null;
        }

        (int changes, int applies) = rig.ChangeCounts;
        Refii.Animations.Engine_ClipAnimator? fold = rec.Animator;
        return new Dictionary<string, object?>
        {
            ["bones"] = rig.BoneCount,
            ["guestBones"] = rig.GuestBoneCount,
            ["mapped"] = rig.Mapped,
            ["guestOnly"] = rig.GuestOnly,
            ["changed"] = changes,
            ["applied"] = applies,
            ["localReads"] = rig.LocalReads,
            ["channels"] = fold is not null ? fold.LastChannels : -1,
            ["runnerFlips"] = fold?.RigRunnerFlips ?? -1,
            ["topUid"] = fold?.LastTopUid ?? 0u,
            ["runnerUid"] = fold?.LastRunnerUid ?? 0u,
            ["topShare"] = fold?.LastTopShare ?? -1f,
            ["topKey"] = fold?.LastTopKey ?? 0u,
            ["shareSteps"] = fold?.RigShareSteps ?? -1,
        };
    }

    private void SampleSimClock()
    {
        if (_reports >= 10)
        {
            return;
        }
        uint tick = HostBridge.LastSampledSimClock is { } clock ? clock.Tick : HostBridge.SimTick;
        ++_renderFrames;

        if (_simClockStartMsec == 0)
        {
            _simClockStartMsec = Godot.Time.GetTicksMsec();
            _simTickLast = tick;
            return;
        }

        // INEQUALITY, not subtraction. The counter's reset behaviour across a level load is
        // not settled, so a difference is not a trustworthy count of ticks — but "it changed"
        // is trustworthy whatever the counter did.
        if (tick == _simTickLast)
        {
            ++_framesOnThisState;
            return;
        }

        // SKIPPED STATES, counted separately and defensively. A difference is only meaningful
        // while the counter is monotonic, and whether a level load resets it is unproven — so
        // an implausible step is DISCARDED rather than reported as a thousand lost frames. What
        // survives is the case that matters: the guest ticking faster than we draw, where we
        // never see some of the states it produced.
        uint delta = tick - _simTickLast;
        if (delta > 1u && delta < 1000u)
        {
            _simStatesSkipped += (int)(delta - 1u);
        }

        _simTickLast = tick;
        ++_simAdvances;

        // Bucket how long the state we just finished was on screen for. Index 0 is one frame.
        int shown = _framesOnThisState + 1;
        _framesOnThisState = 0;
        _stateRepeats[Mathf.Min(shown - 1, _stateRepeats.Length - 1)]++;
    }

    /// <summary>
    /// Renders the two clocks and the beat between them.
    ///
    /// Reports both rates because either one alone is unfalsifiable: a sim rate with no render
    /// rate beside it cannot say whether the mismatch is the guest running slow or Godot
    /// running fast, and those call for opposite responses.
    /// </summary>
    private string SimClockReport()
    {
        if (_simClockStartMsec == 0 || _simAdvances == 0)
        {
            return "\n    game tick: the guest has not advanced a tick yet";
        }

        float seconds = (Godot.Time.GetTicksMsec() - _simClockStartMsec) / 1000f;
        if (seconds < 1f)
        {
            return "\n    game tick: too little wall time to state a rate";
        }

        int settled = _stateRepeats[0] + _stateRepeats[1] + _stateRepeats[2] + _stateRepeats[3];
        int dominant = 0;
        for (int i = 1; i < _stateRepeats.Length; ++i)
        {
            if (_stateRepeats[i] > _stateRepeats[dominant])
            {
                dominant = i;
            }
        }

        bool locked = settled != 0 && _stateRepeats[dominant] >= (int)(0.95f * settled);

        return $"\n    game tick: the guest advanced {_simAdvances / seconds:0.#} time(s)/s, " +
            $"Godot drew {_renderFrames / seconds:0.#} frame(s)/s over {seconds:0.#}s" +
            $"\n    each game tick was shown for: " +
            $"1 frame x{_stateRepeats[0]}, 2 x{_stateRepeats[1]}, 3 x{_stateRepeats[2]}, " +
            $"4+ x{_stateRepeats[3]}" +
            (locked
                ? $" — {dominant + 1} frame(s) every time, so these two clocks are IN STEP"
                : " — an UNEVEN spread, which is two clocks beating; that shows as stutter " +
                  "however correct each sample is, and the answer to it is interpolation, " +
                  "never locking") +
            (_simStatesSkipped == 0
                ? ""
                : $"\n    game ticks we never sampled: {_simStatesSkipped} — the guest is " +
                  "ticking faster than we look at it");
    }

}
