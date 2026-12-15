using System.Collections.Generic;
using Godot;
using Refii.Core;
using Refii.Host;

namespace Refii.Game;

public partial class GameEntities
{

    private void PlaceAttached()
    {
        for (int i = 0; i < _attached.Count; ++i)
        {
            DynamicEntityRecord childRec = _attached[i];
            if (childRec.Node is not { } node || !GodotObject.IsInstanceValid(node))
            {
                continue;
            }

            uint child = childRec.Address;
            Transform3D stated = childRec.Follower?.StatedTransform ?? node.Transform;
            uint parent = _attachments.ParentOf(child);
            Transform3D placed = stated;
            (string? childModel, bool isFurniture) = ChildFactsOf(childRec, node);
            DynamicEntityRecord? parentRec = parent != 0u && _entities.TryGetValue(parent, out DynamicEntityRecord? pr) ? pr : null;
            bool onBone = false;
            if (isFurniture)
            {
                _attachments.NoteStated(child, Refii.Entities.Engine_EntityAttachments.ExitStatedFurniture);
            }
            else if (parentRec?.Node is not { } parentNode || !GodotObject.IsInstanceValid(parentNode))
            {
                _attachments.NoteStated(child, Refii.Entities.Engine_EntityAttachments.ExitStatedParentNotDrawn);
            }
            else if (parentRec.Skeleton is not { } rig)
            {
                _attachments.NoteStated(child, Refii.Entities.Engine_EntityAttachments.ExitStatedParentNoRig);
            }
            else
            {
                onBone = PlaceOnParent(child, stated, parent, parentNode, rig, isFurniture, childModel, out placed);
            }
            if (!onBone)
            {
                ++AttachedOnStated;
            }

            bool principalHolder = IsPrincipal(parent);
            bool syncProxy = Refii.Entities.Engine_ShadowProxy.MarkFollower(node, true, principalHolder);
            if (parentRec is not null)
            {
                uint parentLayers = parentRec.EntityLayers;
                uint childLayers = childRec.EntityLayers != 0u ? childRec.EntityLayers : node.Layers;
                bool parentIndoor = (parentLayers & Refii.Lighting.Engine_LightZones.IndoorMask) != 0u;
                bool childIndoor = (childLayers & Refii.Lighting.Engine_LightZones.IndoorMask) != 0u;
                bool stripStaticDecal = (childLayers & Refii.Fx.Engine_ModernDecals.StaticDecalReceiverLayerMask) != 0u;
                if ((parentIndoor != childIndoor || stripStaticDecal) && !Refii.Models.Engine_ClassicMaterial.Active && !Refii.Lighting.Engine_LightingFrame.CurrentInterior)
                {
                    uint cleanedLayers = childLayers & ~Refii.Fx.Engine_ModernDecals.StaticDecalReceiverLayerMask;
                    uint updatedLayers = parentIndoor != childIndoor
                        ? (parentIndoor
                            ? ((cleanedLayers & ~(1u | Refii.Lighting.Engine_LevelLights.EntityCasterLayerMask)) |
                               Refii.Lighting.Engine_LightZones.IndoorMask | Refii.Lighting.Engine_LevelLights.IndoorEntityCasterMask)
                            : ((cleanedLayers & ~(Refii.Lighting.Engine_LightZones.IndoorMask | Refii.Lighting.Engine_LevelLights.IndoorEntityCasterMask)) |
                               1u | Refii.Lighting.Engine_LevelLights.EntityCasterLayerMask))
                        : cleanedLayers;
                    childRec.EntityLayers = updatedLayers;
                    node.Layers = updatedLayers;
                    syncProxy = true;
                }
            }
            if (syncProxy)
            {
                Refii.Entities.Engine_ShadowProxy.Sync(node);
            }

            if (childRec.Skeleton is { } childRig)
            {
                Refii.Entities.Engine_ShadowSkeletons.SetEveryFrame(childRig.Node, principalHolder);
            }
            Refii.Entities.Engine_ShadowSkeletons.SetFollowerEveryFrame(node, principalHolder);

            if (!childRec.HasFlag(EntityStateFlags.Follower))
            {
                childRec.SetFlag(EntityStateFlags.Follower, true);
                _followers.Add(childRec);
            }
            childRec.GetOrCreateFollower().StatedTransform = stated;
            Place(childRec, node, placed);
            childRec.Timeline = null;

            if (!Refii.Core.Engine_CullingAudit.FreezeFreeCamActive)
            {
                bool parentMeshCulled = !principalHolder && !IsPrincipal(child) &&
                    parentRec is { } pRec && pRec.HasFlag(EntityStateFlags.OracleMeshCulled);
                bool parentShadowCulled = parentMeshCulled || (!principalHolder && !IsPrincipal(child) &&
                    parentRec is { } pRecS && pRecS.HasFlag(EntityStateFlags.OracleShadowCulled));
                if ((parentMeshCulled || parentShadowCulled) && node.Mesh is { } attachedMesh)
                {
                    Transform3D worldXform = node.IsInsideTree() ? node.GlobalTransform : placed;
                    Aabb childWb = worldXform * GetCachedMeshAabb(attachedMesh);
                    Vector3 childCenter = childWb.GetCenter();
                    Vector3 childHalf = childWb.Size * 0.5f;
                    int viewCount = Refii.Core.Engine_VisibilityOracle.ViewCount;
                    for (int v = 0; v < viewCount; ++v)
                    {
                        if (Refii.Core.Engine_VisibilityOracle.TryGetViewEye(v, out Vector3 camEye) &&
                            Refii.Core.Engine_VisibilityOracle.AabbSurfaceDistanceSquared(
                                camEye, childCenter, childHalf) <= 2.25f)
                        {
                            parentMeshCulled = false;
                            parentShadowCulled = false;
                            break;
                        }
                    }
                }
                SetOracleCullState(childRec, node, cullMesh: parentMeshCulled, cullShadow: parentShadowCulled);
            }
        }

        _unfollowedRecords.Clear();
        for (int i = _followers.Count - 1; i >= 0; --i)
        {
            DynamicEntityRecord followerRec = _followers[i];
            if (followerRec.Node is not { } node || !GodotObject.IsInstanceValid(node))
            {
                followerRec.SetFlag(EntityStateFlags.Follower, false);
                followerRec.Follower = null;
                _followers.RemoveAt(i);
                continue;
            }

            if (_attachments.ParentOf(followerRec.Address) == 0u)
            {
                _unfollowedRecords.Add(followerRec);
                if (Refii.Entities.Engine_ShadowProxy.MarkFollower(node, false, false))
                {
                    Refii.Entities.Engine_ShadowProxy.Sync(node);
                }
                followerRec.SetFlag(EntityStateFlags.Follower, false);
                followerRec.Follower = null;
                _followers.RemoveAt(i);
            }
        }

        for (int i = 0; i < _unfollowedRecords.Count; ++i)
        {
            DynamicEntityRecord detachedRec = _unfollowedRecords[i];
            detachedRec.HasDrawn = false;
            detachedRec.SetFlag(EntityStateFlags.JustDetached, true);
        }
        _unfollowedRecords.Clear();
    }

    public bool TryPlaceAttachedEntity(uint child, Transform3D childStated, out Transform3D placed)
    {
        placed = childStated;
        if (child == 0u)
        {
            return false;
        }

        uint parent = _attachments.ParentOf(child);
        if (parent == 0u ||
            !_entities.TryGetValue(parent, out DynamicEntityRecord? parentRec) ||
            parentRec.Node is not { } parentNode ||
            !GodotObject.IsInstanceValid(parentNode))
        {
            return false;
        }

        return _attachments.TryPlace(
            child,
            childStated,
            StatedOf(parent, parentNode.Transform),
            parentNode.Transform,
            parentRec.Skeleton,
            PartPaths(parentNode),
            out placed,
            isFurniture: false,
            childModelPath: null);
    }

    private bool TryResolveWeaponLocalSpan(MeshInstance3D node, out Vector3 holdLocal, out Vector3 topLocal)
    {
        foreach (string part in PartPaths(node))
        {
            if (Refii.Entities.Engine_EntityAttachments.TryResolveWeaponBladeSpan(part, out holdLocal, out topLocal))
            {
                return true;
            }
        }

        holdLocal = Vector3.Zero;
        topLocal = Vector3.Zero;
        return false;
    }

    /// <summary>
    /// A child's model path and furniture verdict, as <see cref="ChildModelPathOf"/> and
    /// <see cref="IsFurnitureEntity"/> answer them, kept while the node, the mesh it shows and the
    /// model index are the ones they were read from.
    /// </summary>
    /// <remarks>
    /// Both answers are made of the node's entity metadata (written once, at creation), the model
    /// index and the mesh, and <see cref="PlaceAttached"/> asked them on every drawn frame for
    /// every attached child: four metadata crossings and two index lookups a child a frame, to
    /// read the same two values. The shown mesh is read to validate (one crossing); a different
    /// mesh, node or index version asks again.
    /// </remarks>
    private (string? Model, bool Furniture) ChildFactsOf(DynamicEntityRecord rec, MeshInstance3D node)
    {
        Mesh? shown = node.Mesh;
        int version = Refii.Level.Engine_PropModelIndex.Version;
        DynamicEntityRecord.FollowerData follower = rec.GetOrCreateFollower();
        if (follower.FactsResolved &&
            ReferenceEquals(follower.FactsNode, node) && ReferenceEquals(follower.FactsShown, shown) &&
            follower.FactsIndexVersion == version)
        {
            return (follower.ChildModel, follower.IsFurniture);
        }

        string? model = ChildModelPathOf(node);
        bool furniture = IsFurnitureEntity(node);
        follower.FactsNode = node;
        follower.FactsShown = shown;
        follower.FactsIndexVersion = version;
        follower.ChildModel = model;
        follower.IsFurniture = furniture;
        follower.FactsResolved = true;
        return (model, furniture);
    }

    /// <summary>The child on its parent's bone; the parent's transform read once (a crossing).</summary>
    private bool PlaceOnParent(uint child, Transform3D stated, uint parent, MeshInstance3D parentNode,
        Refii.Entities.Engine_EntitySkeleton rig, bool isFurniture, string? childModel, out Transform3D placed)
    {
        Transform3D parentPlacement = parentNode.Transform;
        return _attachments.TryPlace(child, stated, StatedOf(parent, parentPlacement),
            parentPlacement, rig, PartPaths(parentNode), out placed, isFurniture, childModel);
    }

    /// <summary><see cref="PartPaths"/> per mesh, computed once.</summary>
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Mesh, string[]> _partPathsByMesh = new();

    /// <summary>
    /// The model paths behind a node's mesh — every part of a composite, or the one model. The
    /// dummy an attachment names is a record in one of their `.mdl.gmd` sidecars.
    /// </summary>
    private static string[] PartPaths(MeshInstance3D node)
    {
        if (Refii.Entities.Engine_BodyVariants.SourceMesh(node) is { } mesh)
        {
            if (!_partPathsByMesh.TryGetValue(mesh, out string[]? known))
            {
                known = PartPathsOf(mesh);
                _partPathsByMesh.AddOrUpdate(mesh, known);
            }

            if (known.Length != 0)
            {
                return known;
            }
        }

        if (node.HasMeta(MetaEntityModel))
        {
            uint modelHash = (uint)node.GetMeta(MetaEntityModel).AsInt64();
            if (modelHash != 0u)
            {
                lock (_partPathsByModelHash)
                {
                    if (_partPathsByModelHash.TryGetValue(modelHash, out string[]? byHash))
                    {
                        return byHash;
                    }
                }

                string? resolved = Refii.Level.Engine_PropModelIndex.Resolve(modelHash, System.Array.Empty<string>());
                string[] byModel = !string.IsNullOrEmpty(resolved) ? new[] { resolved } : System.Array.Empty<string>();
                if (byModel.Length != 0)
                {
                    lock (_partPathsByModelHash)
                    {
                        _partPathsByModelHash[modelHash] = byModel;
                    }
                }
                return byModel;
            }
        }

        return System.Array.Empty<string>();
    }

    private static string[] PartPathsOf(Mesh mesh) =>
        Refii.Models.Engine_MdlComposite.ModelPathsOf(mesh);

    private static string? ChildModelPathOf(MeshInstance3D node)
    {
        if (node.HasMeta(MetaEntityModel))
        {
            uint modelHash = (uint)node.GetMeta(MetaEntityModel).AsInt64();
            string? path = Refii.Level.Engine_PropModelIndex.Resolve(modelHash, System.Array.Empty<string>());
            if (!string.IsNullOrEmpty(path))
            {
                return path;
            }
        }

        string[] parts = PartPaths(node);
        if (parts.Length > 0 && !string.IsNullOrEmpty(parts[0]))
        {
            return parts[0];
        }

        if (node.Mesh is not null)
        {
            if (!string.IsNullOrEmpty(node.Mesh.ResourcePath))
            {
                return node.Mesh.ResourcePath;
            }
            if (!string.IsNullOrEmpty(node.Mesh.ResourceName))
            {
                return node.Mesh.ResourceName;
            }
        }

        return null;
    }

    private static bool IsFurnitureEntity(MeshInstance3D node)
    {
        if (node.HasMeta(MetaEntityRecord))
        {
            uint recordHash = (uint)node.GetMeta(MetaEntityRecord).AsInt64();
            if (recordHash == Refii.Equipment.Engine_RecordNameCatalog.FurnitureBaseHash)
            {
                return true;
            }
        }

        string? path = ChildModelPathOf(node);
        return path is not null && IsFurnitureModelPath(path);
    }

    /// <summary>The guest leaves this dead creature lying (Engine_CorpsePolicy.LeavesCorpse).</summary>
    private static bool LeavesCorpse(DynamicEntityRecord.CorpseData track) =>
        Refii.Entities.Engine_CorpsePolicy.LeavesCorpse(
            Refii.Core.Engine_TitleGame.Active.StatesCorpses,
            track.GuestCorpse,
            track.DeathMode,
            unstatedExcluded: track.DeathMode == Refii.Entities.Engine_CorpsePolicy.CorpseDeathMode.Excluded ||
                (!track.ClassifiedFromGdb && Refii.Entities.Engine_CorpsePolicy.HasExcludedName(track.ModelPath)));

    private HostBridge.EntityAppearance ResolveEffectiveAppearance(
        DynamicEntityRecord rec,
        in HostBridge.GuestEntity entity,
        Refii.Core.Engine_TitleGame title,
        out DynamicEntityRecord.CorpseData? corpseTrack)
    {
        corpseTrack = null;
        if (!Refii.Entities.Engine_CorpsePolicy.Enabled ||
            !entity.Appearance.IsDeadCreature ||
            IsPrincipal(entity.Address) ||
            IsCompanionEntity(entity.Address, title) ||
            rec.HasFlag(EntityStateFlags.SawEtherealAlive) ||
            (rec.Skeleton is null && !rec.HasFlag(EntityStateFlags.AwaitingRig)) ||
            rec.Corpse is not { } track ||
            !track.SawVisibleWhileDead ||
            !LeavesCorpse(track) ||
            !Refii.Entities.Engine_CorpsePolicy.HasValidDeathPose(
                track.DeathMode,
                track.SawPosedWhileDead,
                track.SawRagdollWhileDead,
                track.SawDisarticulatedWhileDead || rec.Disarticulated is not null,
                track.SawCollapsedPoseWhileDead))
        {
            return entity.Appearance;
        }

        if (!track.FadePinned && entity.Appearance.Alpha >= 0.98f && entity.Appearance.Drawable)
        {
            return entity.Appearance;
        }

        track.FadePinned = true;
        corpseTrack = track;
        HostBridge.EntityAppearance clean = track.LastDeadLook.VisualOnly;
        Vector4 tint = clean.TintLanes;
        if (!tint.IsFinite() || (tint.X == 0f && tint.Y == 0f && tint.Z == 0f && tint.W == 0f))
        {
            tint = Vector4.One;
        }

        float scale = float.IsFinite(clean.Scale) && clean.Scale > 0.05f ? clean.Scale : 1f;
        return clean with
        {
            Alpha = 1f,
            CameraAlpha = 1f,
            Scale = scale,
            TintLanes = tint,
            Flags = clean.Flags | HostBridge.EntityAppearance.DrawableFlag,
        };
    }

    /// <summary>
    /// The mesh for a model hash, or null when it does not resolve or will not decode.
    ///
    /// Cached including the failures — a hash that resolves to nothing resolves to nothing
    /// every frame, and 1049 entities re-attempting a bank lookup per frame is not free.
    /// </summary>
    /// <summary>
    /// The assembled mesh for a composite character, or null when the entity is not one.
    ///
    /// Cached by the PART LIST, not by the entity, because a crowd is built from a small pool
    /// of heads and torsos — two villagers wearing the same three models share one mesh, and
    /// re-assembling per entity would rebuild the same surfaces dozens of times.
    ///
    /// The guest's SOURCE list is what the bridge returns. The component's other, built list is
    /// populated in its draw virtual, and this guest never draws; the count comes back only so
    /// the report can say whether that assumption held.
    /// </summary>
    /// <summary>
    /// Component 7's eye models for a SINGLE-MODEL entity, or empty. The bridge answers the
    /// eyes alone when there are no morph parts. Re-read on the reconcile cadence when the
    /// entity actually carries eyes; a static prop with no eye component keeps its empty array
    /// for the life of its unique id.
    /// </summary>
    private uint[] EyesOf(DynamicEntityRecord rec)
    {
        DynamicEntityRecord.CompositeData comp = rec.GetOrCreateComposite();
        if (comp.Eyes is not null &&
            comp.EyesUid == rec.UniqueId &&
            (rec.DirtyMask & HostBridge.AppearanceDirtyMask.MorphParts) == 0 &&
            rec.MorphPartsGen != HostBridge.StatedUnchangedSentinel)
        {
            return comp.Eyes;
        }

        if (HostBridge.TryGetEntityMorphPartsIfChanged(
                rec.Address, rec.MorphPartsGen, out uint newGen, out uint[] eyes, out _, out _))
        {
            comp.Eyes = eyes;
            comp.EyesUid = rec.UniqueId;
            rec.MorphPartsGen = newGen;
        }

        rec.DirtyMask &= ~HostBridge.AppearanceDirtyMask.MorphParts;
        return comp.Eyes ?? System.Array.Empty<uint>();
    }

    private Mesh? ResolveComposite(DynamicEntityRecord rec, out bool hasParts)
    {
        DynamicEntityRecord.CompositeData comp = rec.GetOrCreateComposite();
        int built = 0;
        bool force = rec.Address == _morphPreviewHero;
        if (comp.Parts is null ||
            force ||
            (rec.DirtyMask & HostBridge.AppearanceDirtyMask.MorphParts) != 0)
        {
            uint knownGen = force ? HostBridge.StatedUnchangedSentinel : rec.MorphPartsGen;
            if (HostBridge.TryGetEntityMorphPartsIfChanged(
                    rec.Address, knownGen, out uint newGen, out uint[] parts, out built, out ulong displacedMask))
            {
                comp.Parts = parts;
                comp.DisplacedMask = displacedMask;
                rec.MorphPartsGen = newGen;
            }
            rec.DirtyMask &= ~HostBridge.AppearanceDirtyMask.MorphParts;
        }

        uint[] resolvedParts = comp.Parts ?? System.Array.Empty<uint>();
        if (resolvedParts.Length == 0)
        {
            hasParts = false;
            return null;
        }

        rec.SetFlag(EntityStateFlags.Composite, true);
        hasParts = true;
        _builtParts += built;
        return ComposeParts(resolvedParts, TextureLayersOf(rec), PartMorphsOf(rec),
            rec.Address == _principals.One ? Engine_TitleGame.Active.ManualTan(1) :
            rec.Address == _principals.Two ? Engine_TitleGame.Active.ManualTan(2) : 0.5f) ??
            rec.NodeMesh;
    }

    private Mesh? ResolveMultiMesh(DynamicEntityRecord rec, out bool hasParts)
    {
        if (!rec.HasFlag(EntityStateFlags.MultiMesh))
        {
            if (rec.MultiMesh is { } prevMm)
            {
                prevMm.InteriorPending = null;
                prevMm.HasSplit = true;
                prevMm.ExteriorParts = System.Array.Empty<uint>();
                prevMm.InteriorParts = System.Array.Empty<uint>();
                prevMm.MeshParts = System.Array.Empty<uint>();
            }
            hasParts = false;
            return null;
        }

        DynamicEntityRecord.MultiMeshData mm = rec.GetOrCreateMultiMesh();
        uint[] extParts;
        uint[] intParts;
        int total = 0;
        if (mm.HasSplit)
        {
            extParts = mm.ExteriorParts;
            intParts = mm.InteriorParts;
            total = extParts.Length + intParts.Length;
        }
        else
        {
            uint[] parts = HostBridge.GetEntityMeshParts(rec.Address, out total);
            uint[] interiors = parts.Length > 0 && rec.HasFlag(EntityStateFlags.HasInteriorMesh)
                ? HostBridge.GetEntityInteriorMeshes(rec.Address)
                : System.Array.Empty<uint>();
            if (interiors.Length == 0)
            {
                extParts = parts;
                intParts = System.Array.Empty<uint>();
            }
            else
            {
                var extList = new List<uint>(parts.Length);
                var intList = new List<uint>(interiors.Length);
                for (int i = 0; i < parts.Length; i++)
                {
                    uint p = parts[i];
                    if (System.Array.IndexOf(interiors, p) >= 0)
                    {
                        intList.Add(p);
                    }
                    else
                    {
                        extList.Add(p);
                    }
                }
                extParts = extList.ToArray();
                intParts = intList.ToArray();
            }
            mm.MeshParts = parts;
            mm.ExteriorParts = extParts;
            mm.InteriorParts = intParts;
            mm.HasSplit = true;
        }

        if (extParts.Length == 0 && intParts.Length == 0)
        {
            mm.InteriorPending = null;
            hasParts = false;
            return null;
        }

        hasParts = true;
        _multiMeshParts += total;

        if (extParts.Length == 0)
        {
            mm.InteriorPending = null;
            return ComposeParts(intParts);
        }

        Mesh? extMesh = ComposeParts(extParts);
        if (intParts.Length == 0)
        {
            mm.InteriorPending = null;
            return extMesh;
        }

        Mesh? intMesh = ComposeParts(intParts);
        if (extMesh is null || intMesh is null)
        {
            return null;
        }

        mm.InteriorPending = intMesh;
        return extMesh;
    }

    private void SyncInteriorMesh(DynamicEntityRecord rec, in HostBridge.GuestEntity entity, MeshInstance3D node)
    {
        DynamicEntityRecord.MultiMeshData? mm = rec.MultiMesh;
        Mesh? intMesh = mm?.InteriorPending;
        if (mm is null || intMesh is null)
        {
            if (mm is not null)
            {
                if (mm.InteriorOracleSlot >= 0)
                {
                    Refii.Core.Engine_VisibilityOracle.Unregister(mm.InteriorOracleSlot);
                    mm.InteriorOracleSlot = -1;
                }
                if (mm.InteriorNode is { } stale && GodotObject.IsInstanceValid(stale))
                {
                    Refii.Lighting.Engine_ShadowReach.Release(stale);
                    stale.QueueFree();
                }
                mm.InteriorNode = null;
            }
            return;
        }

        uint intLayers = InteriorEntityLayers(rec, in entity);
        if (mm.InteriorNode is not { } intNode || !GodotObject.IsInstanceValid(intNode))
        {
            intNode = new MeshInstance3D
            {
                Name = InteriorChildName,
                Mesh = intMesh,
                Layers = intLayers,
                GIMode = GeometryInstance3D.GIModeEnum.Dynamic,
            };
            node.AddChild(intNode);
            mm.InteriorNode = intNode;
            LightEntity(intNode);
            Refii.Level.Engine_PropStreamer.ApplyVisibilityRange(intNode, intMesh);
            Refii.Lighting.Engine_ShadowReach.Adopt(intNode);
            Refii.Entities.Engine_HiddenClusters.Apply(intNode, entity.Address);
            Refii.Entities.Engine_ShadowProxy.Sync(intNode);

            if (mm.InteriorOracleSlot < 0 && !IsPrincipal(entity.Address))
            {
                Transform3D worldXform = node.IsInsideTree() ? node.GlobalTransform : node.Transform;
                Aabb wb = worldXform * GetCachedMeshAabb(intMesh);
                float maxExt = System.MathF.Max(wb.Size.X, System.MathF.Max(wb.Size.Y, wb.Size.Z));
                if (float.IsFinite(maxExt) && maxExt >= Refii.Level.Engine_StaticHiZCuller.MinCullableExtentMetres)
                {
                    mm.InteriorOracleSlot = Refii.Core.Engine_VisibilityOracle.Register(
                        Refii.Core.Engine_VisibilityOracle.VisibilityCategory.Prop,
                        wb.GetCenter(),
                        wb.Size * 0.5f,
                        nearGuardMetres: 0.25f,
                        farDistanceMetres: 10_000.0f);
                }
            }
            return;
        }

        if (intNode.Layers != intLayers)
        {
            intNode.Layers = intLayers;
            Refii.Entities.Engine_ShadowProxy.Sync(intNode);
        }

        if (!ReferenceEquals(intNode.Mesh, intMesh))
        {
            intNode.Mesh = intMesh;
            LightEntity(intNode);
            intNode.VisibilityRangeEnd = 0f;
            Refii.Level.Engine_PropStreamer.ApplyVisibilityRange(intNode, intMesh);
            Refii.Lighting.Engine_ShadowReach.Release(intNode);
            Refii.Lighting.Engine_ShadowReach.Adopt(intNode);
            Refii.Entities.Engine_HiddenClusters.Apply(intNode, entity.Address);
            Refii.Entities.Engine_ShadowProxy.Sync(intNode);
            if (mm.InteriorOracleSlot >= 0)
            {
                Transform3D worldXform = intNode.IsInsideTree() ? intNode.GlobalTransform : node.Transform;
                Aabb wb = worldXform * GetCachedMeshAabb(intMesh);
                Refii.Core.Engine_VisibilityOracle.UpdateBounds(
                    mm.InteriorOracleSlot, wb.GetCenter(), wb.Size * 0.5f, 0.25f);
            }
        }
        else if ((rec.DirtyMask & HostBridge.AppearanceDirtyMask.PartHides) != 0)
        {
            Refii.Entities.Engine_HiddenClusters.Apply(intNode, entity.Address);
            Refii.Entities.Engine_ShadowProxy.SyncHidden(intNode);
        }
    }

    /// <summary>Resolves part hashes to paths and returns the cached assembly, queueing it once.</summary>
    private Mesh? ComposeParts(
        uint[] parts, HostBridge.GuestTextureComposite[]? layers = null,
        HostBridge.GuestPartMorph[]? stated = null, float tan = 0.5f)
    {
        ulong signature = 14695981039346656037UL;
        foreach (uint part in parts)
        {
            signature = (signature ^ part) * 1099511628211UL;
        }

        ulong statedHash = 14695981039346656037UL;
        if (stated is not null)
        {
            foreach (HostBridge.GuestPartMorph morph in stated)
            {
                statedHash = (statedHash ^ morph.BaseModel) * 1099511628211UL;
                foreach ((uint model, float weight) in morph.Targets)
                {
                    statedHash = (statedHash ^ model) * 1099511628211UL;
                    statedHash = (statedHash ^ System.BitConverter.SingleToUInt32Bits(weight)) * 1099511628211UL;
                }
            }

            signature = (signature ^ statedHash) * 1099511628211UL;
        }

        ulong layerHash = 14695981039346656037UL;
        if (layers is not null)
        {
            foreach (HostBridge.GuestTextureComposite composite in layers)
            {
                layerHash = (layerHash ^ composite.Original ^ (composite.Overlay ? 1u : 0u) ^ (composite.Wildcard ? 2u : 0u)) * 1099511628211UL;
                foreach (HostBridge.GuestTextureLayer layer in composite.Layers)
                {
                    layerHash = (layerHash ^ layer.Texture) * 1099511628211UL;
                    layerHash = (layerHash ^ (uint)layer.Mode) * 1099511628211UL;
                    layerHash = (layerHash ^ System.BitConverter.SingleToUInt32Bits(layer.Weight)) * 1099511628211UL;
                    layerHash = (layerHash ^ (layer.HasTint ? layer.Tint : 0u)) * 1099511628211UL;
                    layerHash = (layerHash ^ System.BitConverter.SingleToUInt32Bits(layer.Brightness)) * 1099511628211UL;
                    layerHash = (layerHash ^ layer.Bump) * 1099511628211UL;
                    layerHash = (layerHash ^ layer.Spec) * 1099511628211UL;
                }
            }

            signature = (signature ^ layerHash) * 1099511628211UL;
        }

        if (tan != 0.5f)
            signature = (signature ^ System.BitConverter.SingleToUInt32Bits(tan)) * 1099511628211UL;

        int indexVersion = Refii.Level.Engine_PropModelIndex.Version;
        if (indexVersion != _compositeIndexVersion)
        {
            _compositeIndexVersion = indexVersion;
            _compositeStubReturns.Clear();
            var staleSignatures = new List<ulong>();
            foreach (KeyValuePair<ulong, string> kvp in _composedKeyBySignature)
            {
                if (!_composed.ContainsKey(kvp.Value))
                {
                    staleSignatures.Add(kvp.Key);
                }
            }

            foreach (ulong stale in staleSignatures)
            {
                _composedKeyBySignature.Remove(stale);
            }
        }

        if (_composedBySignature.TryGetValue(signature, out Mesh? known))
        {
            return known;
        }

        if (_composedKeyBySignature.TryGetValue(signature, out string? existingKey))
        {
            if (_composed.TryGetValue(existingKey, out Mesh? finished))
            {
                _composedBySignature[signature] = finished;
                return finished;
            }
            if (_compositeJobs.Contains(existingKey))
            {
                ++_awaitingBuild;
                return null;
            }
        }

        var paths = new List<string>(parts.Length);
        var hashes = new List<long>(parts.Length);
        bool hasUnresolved = false;
        foreach (uint part in parts)
        {
            if (Refii.Level.Engine_PropModelIndex.Resolve(
                    part, System.Array.Empty<string>()) is string path)
            {
                paths.Add(path);
                hashes.Add(part);
            }
            else
            {
                hasUnresolved = true;
                ++_compositePartsUnresolved;
            }
        }

        if (paths.Count == 0)
        {
            return null;
        }

        var key = new System.Text.StringBuilder(string.Join('|', paths));
        if (tan != 0.5f) key.Append("|tan").Append(System.BitConverter.SingleToUInt32Bits(tan).ToString("x8"));
        if (layers is not null && layers.Length != 0)
        {
            key.Append("|t").Append(layerHash.ToString("x16"));
        }

        Dictionary<uint, List<(string Path, float Weight)>>? targets = null;
        if (stated is not null && stated.Length != 0)
        {
            key.Append("|s").Append(statedHash.ToString("x16"));
            targets = new Dictionary<uint, List<(string Path, float Weight)>>();
            foreach (HostBridge.GuestPartMorph morph in stated)
            {
                var listed = new List<(string Path, float Weight)>(morph.Targets.Length);
                foreach ((uint model, float weight) in morph.Targets)
                {
                    if (Refii.Level.Engine_PropModelIndex.Resolve(
                            model, System.Array.Empty<string>()) is string target)
                    {
                        listed.Add((target, weight));
                    }
                    else
                    {
                        hasUnresolved = true;
                        ++_compositePartsUnresolved;
                    }
                }

                targets[morph.BaseModel] = listed;
            }
        }

        string composedKey = key.ToString();
        if (!hasUnresolved)
        {
            _composedKeyBySignature[signature] = composedKey;
        }

        if (_composed.TryGetValue(composedKey, out Mesh? cached))
        {
            _composedBySignature[signature] = cached;
            return cached;
        }

        if (_compositeStubReturns.TryGetValue(composedKey, out int stubCount) &&
            Refii.Models.Engine_CompositePolicy.ShouldPromoteProvisionalComposite(stubCount, StubGiveUp))
        {
            if ((_ticks % StubRetryTicks) == 0)
            {
                QueueCompositeBuild(composedKey, paths, hashes, layers, targets, tan, hasUnresolved);
            }

            if (_composedProvisional.TryGetValue(composedKey, out Mesh? provisional))
            {
                return provisional;
            }

            ++_awaitingStub;
            return null;
        }

        // Not built yet. Queue it and draw nothing this frame; the completion stores it and the
        // next frame is a cache hit.
        ++_awaitingBuild;
        QueueCompositeBuild(composedKey, paths, hashes, layers, targets, tan, hasUnresolved);
        return null;
    }

    /// <summary>
    /// Resolves a model directly through <see cref="Refii.Level.Engine_PropStreamer.Resolve(string, out bool)"/>
    /// first so background entity workers share decoded meshes with the prop streamer and never hold
    /// Godot's internal <c>ResourceLoader</c> mutex while waiting on main-thread GPU uploads, falling
    /// back to <see cref="WorkerMeshLoads"/> when the bank loader must be queried directly.
    /// </summary>
    private static Mesh? LoadMesh(string path)
    {
        ArrayMesh? mesh = Refii.Level.Engine_PropStreamer.Resolve(path, out bool present);
        if (mesh is not null)
        {
            string fullPath = Refii.Models.Engine_BnkMeshLoader.PathPrefix + path;
            if (mesh.ResourcePath.Length == 0 && !ResourceLoader.HasCached(fullPath))
            {
                mesh.ResourcePath = fullPath;
            }
            return mesh;
        }

        if (present && Refii.Level.Engine_PropStreamer.IsHeaderOnly(path))
        {
            // Do NOT assign `ResourcePath` to transient empty stub meshes: multiple background entity
            // workers resolving the same header-only path (e.g. ESA_Rug_Worn_Large_V2.mdl) would
            // collide in Godot's global ResourceCache::set_path and log false cyclic-inclusion errors.
            return new ArrayMesh
            {
                ResourceName = path[(path.LastIndexOf('/') + 1)..],
            };
        }

        return null;
    }

    /// <summary>
    /// Returns a mesh guaranteed to carry CPU surface arrays when used as a composite or morph
    /// source: if <see cref="Refii.Core.Engine_MemoryHygiene.ForgetMeshCopies"/> evicted the cached
    /// mesh's arrays on a low/medium-RAM tier, re-decodes an uncached CPU-backed copy on the worker
    /// thread rather than stalling the render thread on a synchronous GPU readback.
    /// </summary>
    private static Mesh? LoadMeshWithCpuArrays(string path)
    {
        Mesh? part = LoadMesh(path);
        if (part is ArrayMesh am && am.GetSurfaceCount() > 0 &&
            !Refii.Models.Engine_MdlSurfaceArrays.HasRecorded(am))
        {
            byte[]? bytes = Refii.Models.Engine_BnkMeshLoader.ReadBytes(path);
            if (bytes is not null)
            {
                ArrayMesh? fresh = Refii.Models.Engine_MdlMesh.TryCreateMesh(bytes, path, out _, out _);
                if (fresh is not null)
                {
                    fresh.ResourceName = Refii.Level.Engine_LevelProps.LeafOf(path);
                    fresh.SetMeta(Refii.Models.Engine_MdlComposite.PartPathsMeta, new[] { path });
                    return fresh;
                }
            }
        }

        return part;
    }

    /// <summary>
    /// One part, blended with the targets the guest listed for it (<c>sub_82A48B90</c>).
    /// </summary>
    private static Mesh? LoadPart(string path, List<(string Path, float Weight)>? stated)
    {
        Mesh? part = LoadMeshWithCpuArrays(path);

        if (stated is null || part is not ArrayMesh own)
        {
            return part;
        }

        var listed = new List<(ArrayMesh Target, float Weight)>(stated.Count);
        foreach ((string target, float weight) in stated)
        {
            if (LoadMeshWithCpuArrays(target) is ArrayMesh mesh)
            {
                listed.Add((mesh, weight));
            }
        }

        return Refii.Hero.Engine_HeroMorph.Blend(own, listed);
    }

    /// <summary>
    /// Every distinct part of one composite through <see cref="LoadPart"/>, side by side. The
    /// loads are independent (per-path locks in <see cref="LoadMesh"/>, the resource cache, a pure
    /// blend), so each result is the one the assembly's own serial ask would get; the assembly
    /// still consumes them in its own order. A throw is kept and rethrown where that ask was.
    /// </summary>
    private static Dictionary<string, PreloadedPart> PreloadParts(
        List<string> paths, System.Func<string, List<(string Path, float Weight)>?> stated)
    {
        var distinct = new List<string>(paths.Count);
        var seen = new HashSet<string>(System.StringComparer.Ordinal);
        foreach (string path in paths)
        {
            if (path.Length != 0 && seen.Add(path))
            {
                distinct.Add(path);
            }
        }

        var loaded = new PreloadedPart[distinct.Count];
        System.Threading.Tasks.Parallel.For(0, distinct.Count, i =>
        {
            try
            {
                loaded[i] = new PreloadedPart(LoadPart(distinct[i], stated(distinct[i])), null);
            }
            catch (System.Exception e)
            {
                loaded[i] = new PreloadedPart(null, System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(e));
            }
        });

        var byPath = new Dictionary<string, PreloadedPart>(distinct.Count, System.StringComparer.Ordinal);
        for (int i = 0; i < distinct.Count; i++)
        {
            byPath[distinct[i]] = loaded[i];
        }

        return byPath;
    }

    /// <summary>Builds one composite off this thread, once.</summary>
    private void QueueCompositeBuild(
        string key, List<string> paths, List<long> hashes,
        HostBridge.GuestTextureComposite[]? layers,
        Dictionary<uint, List<(string Path, float Weight)>>? targets, float tan,
        bool hasUnresolved)
    {
        // Already building, or the pipe is full and this retries next frame. NOT added to the
        // job set in the full case: leaving it out is what makes the retry possible.
        if (Refii.Core.Engine_RdHealth.IsDeviceLost || _retirementWorkers.Retired || _compositeJobs.Contains(key) || _inFlight >= InFlightLimit)
        {
            return;
        }

        _compositeJobs.Add(key);
        ++_inFlight;

        _retirementWorkers.TryQueue(() =>
        {
            ArrayMesh? assembled = null;
            int resolved = 0;
            int missing = 0;
            bool hasHeaderOnlyStub = false;
            string? error = null;

            try
            {
                long assembleFrom = System.Diagnostics.Stopwatch.GetTimestamp();
                List<(string Path, float Weight)>? Stated(string path)
                {
                    int at = paths.IndexOf(path);
                    List<(string Path, float Weight)>? stated = null;
                    if (targets is not null && at >= 0)
                    {
                        targets.TryGetValue((uint)hashes[at], out stated);
                    }

                    return stated;
                }

                Dictionary<string, PreloadedPart> preloaded = PreloadParts(paths, Stated);
                assembled = Refii.Models.Engine_MdlComposite.Build(
                    paths,
                    path =>
                    {
                        // A path's first ask takes its preload; any later ask of the same path
                        // loads again, as every ask did before.
                        if (preloaded.Remove(path, out PreloadedPart part))
                        {
                            part.Error?.Throw();
                            return part.Mesh;
                        }

                        return LoadPart(path, Stated(path));
                    },
                    out resolved,
                    out missing);
                if (missing > 0)
                {
                    foreach (string p in paths)
                    {
                        if (Refii.Level.Engine_PropStreamer.IsHeaderOnly(p))
                        {
                            hasHeaderOnlyStub = true;
                            break;
                        }
                    }
                }
                long textureFrom = System.Diagnostics.Stopwatch.GetTimestamp();

                if (assembled is not null && (tan != 0.5f || layers is { Length: > 0 }))
                {
                    Refii.Hero.Engine_HeroTextureMorph.ApplyTo(assembled,
                        layers ?? System.Array.Empty<HostBridge.GuestTextureComposite>(), tan);
                }

                Refii.Entities.Engine_LoadEntityBuilds.NoteComposite(
                    System.IO.Path.GetFileNameWithoutExtension(paths[0]) + "+" + (paths.Count - 1),
                    textureFrom - assembleFrom, System.Diagnostics.Stopwatch.GetTimestamp() - textureFrom);
            }
            catch (System.Exception e)
            {
                // CARRIED BACK, never left to the Task. An exception here does not stop the game:
                // it is stored in the Task and discarded unobserved, so the character would simply
                // never appear with nothing in the log to say why.
                // With where it was thrown: the message alone has named a fault and not its site.
                string[] trace = (e.StackTrace ?? string.Empty).Split('\n', System.StringSplitOptions.RemoveEmptyEntries);
                error = $"{e.GetType().Name}: {e.Message}" +
                    (trace.Length != 0 ? $" {trace[0].Trim()}" : string.Empty);
            }

            _retirementWorkers.TryPublish(() => _completions.Enqueue(() =>
            {
                _compositeJobs.Remove(key);
                --_inFlight;

                if (error is not null)
                {
                    GD.PushWarning($"[game-entities] composite build failed ({error}): {key}");

                    // A THROWN build is not an answer about the part list — the one seen was two
                    // workers racing on a shared table — so it is asked again, a bounded number of
                    // times; only then is the null cached like a list that does not assemble.
                    int failures = _compositeFailures.GetValueOrDefault(key) + 1;
                    _compositeFailures[key] = failures;
                    if (failures < CompositeBuildRetries)
                    {
                        return;
                    }
                }
                else if (!Refii.Models.Engine_CompositePolicy.ShouldCacheCompositeBuild(
                             hasError: false, missing, hasHeaderOnlyStub, hasUnresolved))
                {
                    _compositeStubReturns[key] = _compositeStubReturns.GetValueOrDefault(key) + 1;
                    if (assembled is not null)
                    {
                        assembled.SetMeta(Refii.Models.Engine_MdlComposite.PartHashesMeta, hashes.ToArray());
                        _composedProvisional[key] = assembled;
                    }

                    _compositePartsDrawn += resolved;
                    _compositePartsMissing += missing;
                    return;
                }

                _compositeStubReturns.Remove(key);
                _composedProvisional.Remove(key);

                // Cached even when null, exactly as the synchronous path did: a part list whose
                // models do not assemble will not assemble on the next frame either.
                // The part hashes, aligned with the paths the assembly walked, so a surface's
                // part index resolves to the guest's built record (Engine_HiddenClusters).
                assembled?.SetMeta(Refii.Models.Engine_MdlComposite.PartHashesMeta, hashes.ToArray());
                _composed[key] = assembled;
                if (targets is not null)
                {
                    ++_compositesMorphed;
                }

                _compositePartsDrawn += resolved;
                _compositePartsMissing += missing;
            }));
        });
    }

    private Mesh? Resolve(uint modelHash)
    {
        if (_meshes.TryGetValue(modelHash, out Mesh? cached))
        {
            return cached;
        }

        // The index lookup stays here: it is a dictionary hit, and a hash that names no path is
        // an answer, not work. Cached as null so it is asked once.
        if (Refii.Level.Engine_PropModelIndex.Resolve(
                modelHash, System.Array.Empty<string>()) is not string path)
        {
            _meshes[modelHash] = null;
            return null;
        }

        // Fast-path: if the region's prop streamer already built and cached this model off-thread,
        // adopt the immutable ArrayMesh immediately on the main walk without spawning another job.
        if (Refii.Level.Engine_PropStreamer.TryPeek(path, out ArrayMesh? readyProp, out bool knownPropFailure) &&
            !knownPropFailure &&
            readyProp is not null &&
            readyProp.GetSurfaceCount() > 0 &&
            Refii.Models.Engine_ClassicMaterial.MeshSettled(readyProp))
        {
            string fullPath = Refii.Models.Engine_BnkMeshLoader.PathPrefix + path;
            if (readyProp.ResourcePath.Length == 0 && !ResourceLoader.HasCached(fullPath))
            {
                readyProp.ResourcePath = fullPath;
            }
            _meshes[modelHash] = readyProp;
            return readyProp;
        }

        QueueMeshBuild(modelHash, path);
        return null;
    }

    /// <summary>Loads one model off this thread, once.</summary>
    private void QueueMeshBuild(uint modelHash, string path)
    {
        if (Refii.Core.Engine_RdHealth.IsDeviceLost || _retirementWorkers.Retired || _meshJobs.Contains(modelHash) || _inFlight >= InFlightLimit)
        {
            return;
        }

        _meshJobs.Add(modelHash);
        ++_inFlight;

        _retirementWorkers.TryQueue(() =>
        {
            Mesh? mesh = null;
            string? error = null;

            try
            {
                long loadFrom = System.Diagnostics.Stopwatch.GetTimestamp();
                mesh = LoadMesh(path);
                Refii.Entities.Engine_LoadEntityBuilds.NoteMesh(
                    System.IO.Path.GetFileNameWithoutExtension(path), System.Diagnostics.Stopwatch.GetTimestamp() - loadFrom);
            }
            catch (System.Exception e)
            {
                error = $"{e.GetType().Name}: {e.Message}";
            }

            _retirementWorkers.TryPublish(() => _completions.Enqueue(() =>
            {
                _meshJobs.Remove(modelHash);
                --_inFlight;

                if (Refii.Core.Engine_RdHealth.IsDeviceLost)
                {
                    return;
                }

                if (error is not null)
                {
                    GD.PushWarning($"[game-entities] mesh load failed ({error}): {path}");
                    // A failed load is an answer: recorded so the entity is not re-queued every
                    // tick for the rest of the region, and so the release gate sees it settled.
                    _meshes[modelHash] = null;
                    return;
                }

                // A MESH WITH NO SURFACES IS NOT A MESH, and it is not null either.
                //
                // `Engine_BnkMeshLoader` hands back an empty `ArrayMesh` when a model is a stub —
                // a header whose body is in no mounted bank — because a loader that returns an
                // error makes Godot log a resource failure for something that is expected mid
                // level-change. The cost was paid here: the null check at the call site passed, a
                // node was created, and `Twins.Claim` hid the region's own copy for an entity
                // that draws nothing.
                //
                // NOT CACHED as a failure, and so not marked done either: the body pages in from
                // a streaming bank, so a later frame's ask can legitimately succeed. Only a
                // resolved, surfaced mesh is kept.
                if (mesh is not null && mesh.GetSurfaceCount() == 0)
                {
                    // Counted, so a stub that keeps coming back stops holding the level's
                    // release and re-asks on a slow cadence instead of every tick.
                    _stubReturns[modelHash] = _stubReturns.TryGetValue(modelHash, out int seen) ? seen + 1 : 1;
                    return;
                }

                _meshes[modelHash] = mesh;
            }));
        });
    }

}
