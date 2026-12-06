using System.Collections.Generic;
using Godot;
using Refii.Core;
using Refii.Host;

namespace Refii.Game;

public partial class GameEntities
{

    /// <summary>
    /// Resolves a weapon's live drawn blade endpoints (<c>Weapon.Weapon.Hold</c> to
    /// <c>Weapon.Weapon.Top</c>) in Godot world space for host-driven double-trail FX.
    /// </summary>
    public bool TryGetWeaponTrailSpan(uint owner, uint attachedTarget, out Vector3 worldEdgeA, out Vector3 worldEdgeB)
    {
        if (attachedTarget != 0u && TryGetEntityWeaponSpan(attachedTarget, allowAabbFallback: true, out worldEdgeA, out worldEdgeB))
        {
            return true;
        }

        if (owner != 0u && TryGetEntityWeaponSpan(owner, allowAabbFallback: _attachments.ParentOf(owner) != 0u, out worldEdgeA, out worldEdgeB))
        {
            return true;
        }

        if (owner != 0u)
        {
            _attachments.ChildrenOfParent(owner, _weaponChildrenScratch);
            for (int i = 0; i < _weaponChildrenScratch.Count; i++)
            {
                uint child = _weaponChildrenScratch[i];
                if (_attachments.TryGetDummyName(child, out string dummy) &&
                    dummy.Contains("Sheath", System.StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                if (TryGetEntityWeaponSpan(child, allowAabbFallback: false, out worldEdgeA, out worldEdgeB))
                {
                    return true;
                }
            }
        }

        worldEdgeA = Vector3.Zero;
        worldEdgeB = Vector3.Zero;
        return false;
    }

    /// <summary>
    /// Matches a guest-stated <c>Mode == 3</c> double-trail endpoint pair (<paramref name="statedWorldA"/>,
    /// <paramref name="statedWorldB"/>) against all currently drawn non-sheath melee weapons so unowned
    /// sword trails still lock to Godot's 60/120 FPS animated weapon pose. Returns false for non-weapon
    /// trails such as spell circles.
    /// </summary>
    public bool TryMatchDrawnWeaponTrailSpan(
        Vector3 statedWorldA,
        Vector3 statedWorldB,
        out uint matchedEntity,
        out bool swapped,
        out Vector3 drawnWorldA,
        out Vector3 drawnWorldB)
    {
        matchedEntity = 0u;
        swapped = false;
        drawnWorldA = Vector3.Zero;
        drawnWorldB = Vector3.Zero;
        float bestErr = float.PositiveInfinity;

        foreach (uint child in _attachments.Children)
        {
            if (_attachments.TryGetDummyName(child, out string dummy) &&
                dummy.Contains("Sheath", System.StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (!_entities.TryGetValue(child, out DynamicEntityRecord? childRec) ||
                childRec.Node is not { } node ||
                !GodotObject.IsInstanceValid(node) ||
                !TryGetStatedAndDrawnTransform(child, out Transform3D stated, out Transform3D drawn) ||
                !TryResolveWeaponLocalSpan(node, out Vector3 holdLocal, out Vector3 topLocal))
            {
                continue;
            }

            Vector3 statedHold = stated * holdLocal;
            Vector3 statedTop = stated * topLocal;
            if (!IsCompatibleWeaponTrailMatch(
                    statedHold, statedTop, statedWorldA, statedWorldB, out bool candidateSwapped, out float err) ||
                err >= bestErr)
            {
                continue;
            }

            Vector3 dHold = drawn * holdLocal;
            Vector3 dTop = drawn * topLocal;
            if (!dHold.IsFinite() || !dTop.IsFinite())
            {
                continue;
            }

            bestErr = err;
            matchedEntity = child;
            swapped = candidateSwapped;
            drawnWorldA = candidateSwapped ? dTop : dHold;
            drawnWorldB = candidateSwapped ? dHold : dTop;
        }

        return matchedEntity != 0u;
    }

    /// <summary>
    /// Host-owned fallback when the guest emits an unowned Mode 3 weapon/flourish trail whose owner and
    /// attached entity were both reported as 0: matches the closest currently drawn non-sheath weapon
    /// near <paramref name="worldPoint"/> so the trail tracks the host weapon blade at display Hz.
    /// </summary>
    public bool TryMatchDrawnWeaponByPoint(
        Vector3 worldPoint,
        out uint matchedEntity,
        out Vector3 drawnWorldA,
        out Vector3 drawnWorldB,
        float maxDistanceMetres = 4.5f)
    {
        matchedEntity = 0u;
        drawnWorldA = Vector3.Zero;
        drawnWorldB = Vector3.Zero;
        if (!worldPoint.IsFinite())
        {
            return false;
        }

        float bestDistSq = maxDistanceMetres * maxDistanceMetres;
        foreach (uint child in _attachments.Children)
        {
            if (_attachments.TryGetDummyName(child, out string dummy) &&
                dummy.Contains("Sheath", System.StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (!TryGetEntityWeaponSpan(child, allowAabbFallback: false, out Vector3 a, out Vector3 b))
            {
                continue;
            }

            Vector3 ab = b - a;
            float abLenSq = ab.LengthSquared();
            float t = abLenSq > 1e-6f ? System.Math.Clamp((worldPoint - a).Dot(ab) / abLenSq, 0f, 1f) : 0f;
            float distSq = worldPoint.DistanceSquaredTo(a + ab * t);
            if (distSq <= bestDistSq)
            {
                bestDistSq = distSq;
                matchedEntity = child;
                drawnWorldA = a;
                drawnWorldB = b;
            }
        }

        return matchedEntity != 0u;
    }

    /// <summary>
    /// Matches an unowned 2..3 point Type 5 weapon spline override (<c>FX_64D9750B</c> when the guest
    /// reports <c>attached == 0</c>) against the best drawn non-sheath melee weapon and latches its
    /// local-space control points.
    /// </summary>
    public bool TryMatchWeaponEntityForSpline(
        System.ReadOnlySpan<Vector3> statedWorldSpline,
        out uint weaponEntity,
        out Vector3[] localPts)
    {
        weaponEntity = 0u;
        localPts = System.Array.Empty<Vector3>();
        if (statedWorldSpline.Length is < 2 or > 3)
        {
            return false;
        }

        Vector3 first = statedWorldSpline[0];
        Vector3 last = statedWorldSpline[statedWorldSpline.Length - 1];
        float bestErr = float.PositiveInfinity;

        foreach (uint child in _attachments.Children)
        {
            if (_attachments.TryGetDummyName(child, out string dummy) &&
                dummy.Contains("Sheath", System.StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (!_entities.TryGetValue(child, out DynamicEntityRecord? childRec) ||
                childRec.Node is not { } node ||
                !GodotObject.IsInstanceValid(node) ||
                !TryGetStatedAndDrawnTransform(child, out Transform3D stated, out _) ||
                !TryResolveWeaponLocalSpan(node, out Vector3 holdLocal, out Vector3 topLocal))
            {
                continue;
            }

            if (!IsCompatibleWeaponTrailMatch(
                    stated * holdLocal, stated * topLocal, first, last, out _, out float err) ||
                err >= bestErr ||
                !GameFx.TryLatchLocalSpline(stated, statedWorldSpline, out Vector3[] candidateLocal))
            {
                continue;
            }

            bestErr = err;
            weaponEntity = child;
            localPts = candidateLocal;
        }

        return weaponEntity != 0u;
    }

    /// <summary>
    /// Reads the live drawn blade endpoints for a previously matched non-sheath weapon entity on
    /// intermediate display frames without rescanning all attachments.
    /// </summary>
    public bool TryGetDrawnWeaponTrailSpanForEntity(
        uint weaponEntity,
        bool swapped,
        out Vector3 drawnWorldA,
        out Vector3 drawnWorldB)
    {
        drawnWorldA = Vector3.Zero;
        drawnWorldB = Vector3.Zero;
        if (weaponEntity == 0u ||
            (_attachments.TryGetDummyName(weaponEntity, out string dummy) &&
             dummy.Contains("Sheath", System.StringComparison.OrdinalIgnoreCase)) ||
            !_entities.TryGetValue(weaponEntity, out DynamicEntityRecord? weaponRec) ||
            weaponRec.Node is not { } node ||
            !GodotObject.IsInstanceValid(node) ||
            !TryGetStatedAndDrawnTransform(weaponEntity, out _, out Transform3D drawn) ||
            !TryResolveWeaponLocalSpan(node, out Vector3 holdLocal, out Vector3 topLocal))
        {
            return false;
        }

        Vector3 dHold = drawn * holdLocal;
        Vector3 dTop = drawn * topLocal;
        if (!dHold.IsFinite() || !dTop.IsFinite())
        {
            return false;
        }

        drawnWorldA = swapped ? dTop : dHold;
        drawnWorldB = swapped ? dHold : dTop;
        return true;
    }

    private bool TryGetEntityWeaponSpan(uint entityAddress, bool allowAabbFallback, out Vector3 worldEdgeA, out Vector3 worldEdgeB)
    {
        worldEdgeA = Vector3.Zero;
        worldEdgeB = Vector3.Zero;
        if (entityAddress == 0u ||
            !_entities.TryGetValue(entityAddress, out DynamicEntityRecord? entityRec) ||
            entityRec.Node is not { } node ||
            !GodotObject.IsInstanceValid(node) ||
            !TryGetStatedAndDrawnTransform(entityAddress, out _, out Transform3D drawn))
        {
            return false;
        }

        if (TryResolveWeaponLocalSpan(node, out Vector3 holdLocal, out Vector3 topLocal))
        {
            worldEdgeA = drawn * holdLocal;
            worldEdgeB = drawn * topLocal;
            return worldEdgeA.IsFinite() && worldEdgeB.IsFinite();
        }

        if (allowAabbFallback && node.Mesh is { } mesh)
        {
            Aabb aabb = mesh.GetAabb();
            Vector3 size = aabb.Size;
            int axis = size.X >= size.Y && size.X >= size.Z ? 0 : (size.Y >= size.Z ? 1 : 2);
            float extent = size[axis];
            if (extent is >= 0.25f and <= 3.0f)
            {
                Vector3 center = aabb.Position + (size * 0.5f);
                Vector3 localA = center;
                Vector3 localB = center;
                localA[axis] = aabb.Position[axis];
                localB[axis] = aabb.Position[axis] + extent;
                worldEdgeA = drawn * localA;
                worldEdgeB = drawn * localB;
                return worldEdgeA.IsFinite() && worldEdgeB.IsFinite();
            }
        }

        return false;
    }

    /// <summary>
    /// A composite's displacement-only parts (GDB DisplacementMeshes, piggybacked on
    /// <see cref="HostBridge.GetEntityMorphParts"/>): the guest draws them only into the
    /// displacement target (flag 0x800, `sub_8220DE88`), so their surfaces leave the body
    /// (<see cref="Refii.Entities.Engine_HiddenClusters.SetDisplacedSurfaces"/>) and draw on the same
    /// skeleton into the displacement layer with their own diffuse: under classic a child on the
    /// classic layer, under modern an instance in the modern layer's world.
    /// </summary>
    private void AttachDisplacementParts(DynamicEntityRecord rec, MeshInstance3D node, Mesh mesh)
    {
        bool classic = Refii.Models.Engine_ClassicMaterial.Active;
        if (classic)
        {
            if (node.GetNodeOrNull<Node>("DisplacementParts") is { } staleChild)
            {
                node.RemoveChild(staleChild);
                staleChild.QueueFree();
            }
        }
        else
        {
            Refii.Fx.Engine_DisplacementMeshes.DetachParts(node);
        }
        Refii.Entities.Engine_HiddenClusters.SetDisplacedSurfaces(node, System.UInt128.Zero);

        if (mesh is not ArrayMesh source ||
            node.Skin is null || node.GetNodeOrNull(node.Skeleton) is not Node skeleton ||
            !source.HasMeta(Refii.Models.Engine_MdlComposite.SurfacePartsMetaName) ||
            !source.HasMeta(Refii.Models.Engine_MdlComposite.PartHashesMetaName))
        {
            return;
        }
        ulong displacedMask = rec.Composite?.DisplacedMask ?? 0ul;
        uint[]? compositeParts = rec.Composite?.Parts;
        if (displacedMask == 0ul || compositeParts is null || compositeParts.Length == 0)
        {
            return;
        }
        int[] surfaceParts = source.GetMeta(Refii.Models.Engine_MdlComposite.SurfacePartsMetaName).AsInt32Array();
        uint[] partHashes = System.Array.ConvertAll(
            source.GetMeta(Refii.Models.Engine_MdlComposite.PartHashesMetaName).AsInt64Array(), v => unchecked((uint)v));
        var subset = new ArrayMesh();
        System.UInt128 mask = System.UInt128.Zero;
        for (int s = 0; s < source.GetSurfaceCount() && s < 128 && s < surfaceParts.Length; s++)
        {
            int part = surfaceParts[s];
            if (part < 0 || part >= partHashes.Length ||
                !IsDisplacedPartHash(compositeParts, displacedMask, partHashes[part]))
            {
                continue;
            }
            mask |= System.UInt128.One << s;
            Godot.Collections.Array arrays = Refii.Models.Engine_MdlSurfaceArrays.Of(source, s);
            if (!classic)
            {
                // The modern layer's stage scales by the vertex colour; a body's is its bake, not an offset.
                arrays[(int)Mesh.ArrayType.Color] = default;
            }
            int added = Refii.Models.Engine_MdlSurfaceArrays.Add(subset, Mesh.PrimitiveType.Triangles, arrays, null);
            subset.SurfaceSetMaterial(added, classic
                ? Refii.Models.Engine_ClassicDisplacement.MeshMaterial(source.SurfaceGetMaterial(s))
                : Refii.Fx.Engine_DisplacementMeshes.PartMaterial(source.SurfaceGetMaterial(s)));
        }
        if (mask == System.UInt128.Zero)
        {
            return;
        }
        if (!classic)
        {
            Refii.Fx.Engine_DisplacementMeshes.AdoptParts(node, subset);
            Refii.Entities.Engine_HiddenClusters.SetDisplacedSurfaces(node, mask);
            return;
        }
        var child = new MeshInstance3D
        {
            Name = "DisplacementParts",
            Mesh = subset,
            Skin = node.Skin,
            Layers = Refii.Models.Engine_ClassicDisplacement.Layer,
            CastShadow = GeometryInstance3D.ShadowCastingSetting.Off,
        };
        node.AddChild(child);
        child.Skeleton = child.GetPathTo(skeleton);
        Refii.Models.Engine_ClassicDisplacement.Track(child);
        Refii.Entities.Engine_HiddenClusters.SetDisplacedSurfaces(node, mask);
    }

    private bool TryRig(DynamicEntityRecord rec, MeshInstance3D node, Mesh mesh, bool syncProxy = true)
    {
        if (Refii.Entities.Engine_EntitySkeleton.TryBuild(
                rec.Address, Refii.Models.Engine_MdlRig.TryFrom(mesh)) is not { } skeleton)
        {
            return false;
        }

        skeleton.IsRigidPieceMesh = Refii.Models.Engine_MdlDisarticulation.GetProfile(mesh).IsRigidPieceMesh;
        node.AddChild(skeleton.Node);

        node.Skeleton = node.GetPathTo(skeleton.Node);
        node.Skin = skeleton.Skin;
        Refii.Entities.Engine_CharacterLevers.Rigged(node);
        SetSkeleton(rec, skeleton);

        if (syncProxy)
        {
            Refii.Entities.Engine_ShadowProxy.Sync(node);
            Refii.Entities.Engine_EntityHighlight.Sync(node);
        }

        if (_alignReports < RigReportLimit)
        {
            ++_alignReports;
            GD.Print($"[rig] '{(mesh as ArrayMesh)?.ResourceName}' " +
                $"model={skeleton.BoneCount} guest={skeleton.GuestBoneCount} " +
                $"mapped={skeleton.Mapped} " +
                $"({skeleton.BoneCount - skeleton.Mapped} model bones unposed, " +
                $"{skeleton.GuestOnly} guest bones unused)" +
                (skeleton.Mapped == 0
                    ? " — no name matches the guest skeleton; the guest's own map leaves it at rest too"
                    : ""));
        }

        _dirtyPlaceHides = true;
        return true;
    }

    /// <summary>
    /// Releases any stale duplicate dynamic node on <paramref name="rec"/> when its static
    /// <c>.save</c> record is still owned by <see cref="Refii.Entities.Engine_StaticWorldRegistry"/>,
    /// without mutating <c>_entities</c> during iteration or promoting static ownership.
    /// </summary>
    private void RetireStaticOwnedDuplicateNode(DynamicEntityRecord rec)
    {
        if (rec.Node is { } node && GodotObject.IsInstanceValid(node))
        {
            Refii.Entities.Engine_EntityAppearance.Forget(node);
            Refii.Lighting.Engine_ShadowReach.Release(node);
            node.QueueFree();
        }

        rec.Node = null;
        rec.NodeMesh = null;
        rec.HasDrawn = false;
        rec.Skeleton = null;

        if (rec.MultiMesh is { } mm)
        {
            if (mm.InteriorNode is { } intNode && GodotObject.IsInstanceValid(intNode))
            {
                Refii.Lighting.Engine_ShadowReach.Release(intNode);
                intNode.QueueFree();
            }
            mm.InteriorNode = null;
            if (mm.InteriorOracleSlot >= 0)
            {
                Refii.Core.Engine_VisibilityOracle.Unregister(mm.InteriorOracleSlot);
                mm.InteriorOracleSlot = -1;
            }
        }

        if (rec.OracleSlot >= 0)
        {
            Refii.Core.Engine_VisibilityOracle.Unregister(rec.OracleSlot);
            rec.OracleSlot = -1;
        }

        DynamicEntityRecord.RemoveMover(_movers, rec);
        DynamicEntityRecord.RemoveRigged(_rigged, rec);
        DynamicEntityRecord.RemoveAnimating(_animating, rec);
        DynamicEntityRecord.RemoveReblending(_reblending, rec);
        DynamicEntityRecord.RemoveAttached(_attached, rec);
        DynamicEntityRecord.RemoveDisarticulated(_disarticulatedList, rec);
        DynamicEntityRecord.RemoveNonSkeletonVis(_nonSkeletonVisList, rec);
    }

    /// <summary>
    /// Frees the node at <paramref name="address"/> and forgets everything kept for the entity
    /// that held it: it left the walk, or the guest made another entity there.
    /// </summary>
    private void RetireAddress(uint address)
    {
        if (!_entities.Remove(address, out DynamicEntityRecord? rec))
        {
            Refii.Entities.Engine_HiddenClusters.Forget(address);
            HostBridge.ForgetEntityTextureLayers(address);
            _attachments.Forget(address);
            return;
        }

        bool adoptedCorpse = TryAdoptRetiredCorpse(rec);
        if (!adoptedCorpse && rec.Node is { } node && GodotObject.IsInstanceValid(node))
        {
            Refii.Entities.Engine_EntityAppearance.Forget(node);
            node.QueueFree();
        }

        if (rec.MultiMesh is { } mm)
        {
            if (mm.InteriorNode is { } intNode && GodotObject.IsInstanceValid(intNode))
            {
                Refii.Lighting.Engine_ShadowReach.Release(intNode);
                if (adoptedCorpse)
                {
                    intNode.QueueFree();
                }
            }
            if (mm.InteriorOracleSlot >= 0)
            {
                Refii.Core.Engine_VisibilityOracle.Unregister(mm.InteriorOracleSlot);
                mm.InteriorOracleSlot = -1;
            }
        }

        if (rec.OracleSlot >= 0)
        {
            Refii.Core.Engine_VisibilityOracle.Unregister(rec.OracleSlot);
            rec.OracleSlot = -1;
        }

        if (rec.HasFlag(EntityStateFlags.OracleMeshCulled))
        {
            rec.SetFlag(EntityStateFlags.OracleMeshCulled, false);
            if (OracleMeshCulledCount > 0) --OracleMeshCulledCount;
        }
        if (rec.HasFlag(EntityStateFlags.OracleShadowCulled))
        {
            rec.SetFlag(EntityStateFlags.OracleShadowCulled, false);
            if (OracleShadowCulledCount > 0) --OracleShadowCulledCount;
        }

        DynamicEntityRecord.RemoveMover(_movers, rec);
        DynamicEntityRecord.RemoveRigged(_rigged, rec);
        DynamicEntityRecord.RemoveAnimating(_animating, rec);
        DynamicEntityRecord.RemoveReblending(_reblending, rec);
        DynamicEntityRecord.RemoveAttached(_attached, rec);
        DynamicEntityRecord.RemoveDisarticulated(_disarticulatedList, rec);
        DynamicEntityRecord.RemoveNonSkeletonVis(_nonSkeletonVisList, rec);
        if (rec.HasFlag(EntityStateFlags.AwaitingRig))
        {
            rec.SetFlag(EntityStateFlags.AwaitingRig, false);
            _awaitingRigList.Remove(rec);
        }
        if (rec.HasFlag(EntityStateFlags.Follower))
        {
            rec.SetFlag(EntityStateFlags.Follower, false);
            _followers.Remove(rec);
        }

        Refii.Entities.Engine_HiddenClusters.Forget(address);
        HostBridge.ForgetEntityTextureLayers(address);
        _attachments.Forget(address);
        rec.ClearDirtyAppearance();
    }

    private void TryStartPendingCrumble(
        DynamicEntityRecord rec,
        MeshInstance3D node,
        Mesh mesh,
        Transform3D toWorld,
        uint modelHash,
        ulong uniqueId)
    {
        if (rec.PendingCrumble is not { } pending)
        {
            return;
        }

        rec.PendingCrumble = null;
        if (pending.UniqueId != 0ul && uniqueId != 0ul && pending.UniqueId != uniqueId)
        {
            return;
        }

        Refii.Models.Engine_MdlDisarticulation.DisarticulatedMeshProfile profile =
            Refii.Models.Engine_MdlDisarticulation.GetProfile(mesh);
        if (modelHash == 0u ||
            Refii.Models.Engine_MdlRig.TryFrom(mesh) is not { } crumbleRig ||
            !Refii.Core.Engine_TitleGame.Active.Rig.IsDisarticulatedCrumble(
                pending.SourceModelHash,
                modelHash,
                Refii.Level.Engine_PropModelIndex.Resolve(modelHash, System.Array.Empty<string>()),
                crumbleRig.Parents,
                profile.IsRigidPieceMesh) ||
            rec.Skeleton is not { } crumbledRig)
        {
            return;
        }

        crumbledRig.IsDisarticulated = true;
        Refii.Entities.Engine_ShadowSkeletons.SetEveryFrame(crumbledRig.Node, true);
        if (_restGlobalsScratch.Length < crumbledRig.BoneCount)
        {
            _restGlobalsScratch = new Transform3D[crumbledRig.BoneCount];
        }

        crumbledRig.CopyRestGlobals(_restGlobalsScratch);
        Transform3D entityWorld = node.IsInsideTree() ? node.GlobalTransform : pending.EntityWorld;
        var shatter = new Refii.Physics.Engine_DisarticulatedRig();
        shatter.Initialize(
            entityWorld,
            crumbledRig.BoneNames,
            new System.ReadOnlySpan<Transform3D>(_restGlobalsScratch, 0, crumbledRig.BoneCount),
            crumbledRig.Parents,
            pending.Bones,
            pending.InheritedVelocity,
            rec.Address ^ (uint)uniqueId,
            profile.Pieces);
        crumbledRig.ApplyModelSpacePoses(shatter.ModelPoses);
        rec.ExtentHeldStreak = 0;
        Refii.Entities.Engine_CorpseManager.SyncDisarticulatedBounds(node, shatter, entityWorld, force: true);
        SetDisarticulated(rec, shatter);
        if (rec.Corpse is { } deadTrack)
        {
            deadTrack.SawDisarticulatedWhileDead = true;
            deadTrack.SawPosedWhileDead = true;
        }
    }

    private bool TryAutoStartRigidPieceCrumble(
        DynamicEntityRecord rec,
        in HostBridge.GuestEntity entity,
        MeshInstance3D node,
        Mesh mesh,
        Refii.Entities.Engine_EntitySkeleton crumbledRig,
        Transform3D toWorld,
        out Refii.Physics.Engine_DisarticulatedRig shatter)
    {
        Refii.Models.Engine_MdlDisarticulation.DisarticulatedMeshProfile profile =
            Refii.Models.Engine_MdlDisarticulation.GetProfile(mesh);
        if (!profile.IsRigidPieceMesh)
        {
            shatter = null!;
            return false;
        }

        crumbledRig.IsDisarticulated = true;
        Refii.Entities.Engine_ShadowSkeletons.SetEveryFrame(crumbledRig.Node, true);
        if (_restGlobalsScratch.Length < crumbledRig.BoneCount)
        {
            _restGlobalsScratch = new Transform3D[crumbledRig.BoneCount];
        }

        crumbledRig.CopyRestGlobals(_restGlobalsScratch);
        Transform3D entityWorld = node.IsInsideTree()
            ? node.GlobalTransform
            : toWorld * ToGodot(entity.Position, entity.Rotation);
        crumbledRig.CaptureWorldBones(entityWorld, _capturedBonesScratch);

        shatter = new Refii.Physics.Engine_DisarticulatedRig();
        shatter.Initialize(
            entityWorld,
            crumbledRig.BoneNames,
            new System.ReadOnlySpan<Transform3D>(_restGlobalsScratch, 0, crumbledRig.BoneCount),
            crumbledRig.Parents,
            _capturedBonesScratch,
            ComputeInheritedVelocity(in entity),
            entity.Address ^ (uint)entity.UniqueId,
            profile.Pieces);
        rec.ExtentHeldStreak = 0;
        Refii.Entities.Engine_CorpseManager.SyncDisarticulatedBounds(node, shatter, entityWorld, force: true);
        SetDisarticulated(rec, shatter);
        if (rec.Corpse is { } deadTrack)
        {
            deadTrack.SawDisarticulatedWhileDead = true;
            deadTrack.SawPosedWhileDead = true;
        }
        return true;
    }

}
