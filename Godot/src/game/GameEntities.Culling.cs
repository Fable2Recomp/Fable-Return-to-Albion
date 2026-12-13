using System.Collections.Generic;
using Godot;
using Refii.Core;
using Refii.Host;

namespace Refii.Game;

public partial class GameEntities
{

    private void RetryRigs()
    {
        if (_awaitingRigList.Count == 0 || _ticks % RigRetryTicks != 0)
        {
            return;
        }

        for (int i = _awaitingRigList.Count - 1; i >= 0; --i)
        {
            DynamicEntityRecord rec = _awaitingRigList[i];
            if (rec.Node is not { } node || !GodotObject.IsInstanceValid(node) ||
                Refii.Entities.Engine_BodyVariants.SourceMesh(node) is not { } mesh)
            {
                rec.SetFlag(EntityStateFlags.AwaitingRig, false);
                rec.SetFlag(EntityStateFlags.Unrigged, false);
                rec.AwaitingRigAttempts = 0;
                _awaitingRigList.RemoveAt(i);
                continue;
            }

            if (TryRig(rec, node, mesh))
            {
                node.VisibilityRangeEnd = 0f;
                Refii.Level.Engine_PropDrawRange.Apply(node);
                Refii.Lighting.Engine_ShadowReach.Release(node);
                ReleaseNonSkeletonVisibilitySlot(rec, node);
                Refii.Physics.Engine_ClothBody.Of(node)?.RefreshSkeleton(node);

                Refii.Entities.Engine_ShadowProxy.Sync(node);
                Refii.Entities.Engine_EntityHighlight.Sync(node);
                TryStartPendingCrumble(rec, node, mesh, GlobalTransform, rec.LastModelHash, rec.UidOnNode);
                rec.SetFlag(EntityStateFlags.AwaitingRig, false);
                rec.SetFlag(EntityStateFlags.Unrigged, false);
                rec.AwaitingRigAttempts = 0;
                _awaitingRigList.RemoveAt(i);
                continue;
            }

            if (++rec.AwaitingRigAttempts >= MaxRigRetries)
            {
                rec.SetFlag(EntityStateFlags.AwaitingRig, false);
                rec.AwaitingRigAttempts = 0;
                _awaitingRigList.RemoveAt(i);
            }
        }
    }

    private void ReleaseNonSkeletonVisibilitySlot(DynamicEntityRecord rec, MeshInstance3D? node)
    {
        if (rec.NonSkeletonVisIndex < 0)
        {
            return;
        }

        DynamicEntityRecord.RemoveNonSkeletonVis(_nonSkeletonVisList, rec);
        rec.SetFlag(EntityStateFlags.NonSkeletonVis, false);

        if (rec.OracleSlot >= 0)
        {
            Refii.Core.Engine_VisibilityOracle.Unregister(rec.OracleSlot);
            rec.OracleSlot = -1;
        }

        if (node is not null && GodotObject.IsInstanceValid(node))
        {
            SetOracleCullState(rec, node, cullMesh: false, cullShadow: false);
        }
        else
        {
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
        }
    }

    /// <summary>
    /// TELLS THE RENDERER HOW BIG THE CHARACTER ACTUALLY IS, so it stops culling live ones.
    ///
    /// A skinned <see cref="MeshInstance3D"/> is culled against its MESH's bounding box, and
    /// that box is the BIND pose — the extent of the character standing still in the shape the
    /// artist authored. Bones driven from outside, as these are, move the skin without the mesh
    /// resource ever hearing about it, so a character whose arm leaves the bind box has geometry
    /// outside the volume the renderer is testing. When the whole box leaves the frustum the
    /// character is dropped even though it is plainly on screen: it VANISHES.
    ///
    /// Nothing in our own bookkeeping can see that happen — the entity is still live, still
    /// drawn, still rigged, still posed, and every counter says so. That is why the vanishing
    /// showed up in the run and in none of the numbers.
    ///
    /// So state the extent rather than let it be inferred. The union of the mesh's own box and
    /// the live bone cloud is a real measurement of where this character is, not a guess, and it
    /// is only ever larger than what Godot would have assumed — a custom box that was too small
    /// would cull MORE, so the margin matters.
    /// </summary>
    private void StateVisibleExtent(
        DynamicEntityRecord rec,
        MeshInstance3D node,
        Refii.Entities.Engine_EntitySkeleton rig,
        in Transform3D toWorld,
        bool forceImmediate = false)
    {
        if (rec.Disarticulated is not null)
        {
            return;
        }

        int streak = rec.ExtentHeldStreak;
        int cadence = VisibleExtentCadence(streak, Refii.Entities.Engine_EntityHighlight.IsLit(node));
        bool hasHeldExtent = node.CustomAabb.Size.LengthSquared() > 1e-4f;
        if ((!forceImmediate && hasHeldExtent && !Due(rec.Address, cadence)) ||
            Refii.Entities.Engine_BodyVariants.SourceMesh(node) is not { } mesh)
        {
            return;
        }

        Aabb meshLocal = GetCachedMeshAabb(mesh);
        Aabb live = rig.Bounds(false);
        Aabb box = meshLocal.Merge(live).Grow(BoneSkinMargin);

        if (!box.Position.IsFinite() || !box.Size.IsFinite() || box.Size.Length() < 1e-3f)
        {
            return;
        }

        if (!meshLocal.Encloses(live))
        {
            ++_extentOverflow;
        }

        Aabb held = node.CustomAabb;
        if (held.Size.Length() > 1e-3f && held.Encloses(box) && box.Volume >= held.Volume * ExtentShrinkAt)
        {
            ++_extentHeld;
            rec.ExtentHeldStreak = streak + 1;
            return;
        }

        rec.ExtentHeldStreak = 0;
        Aabb stated = box.Grow(ExtentHysteresis);
        ++_extentStated;
        Refii.Core.Engine_InstanceUpdates.Note(Refii.Core.Engine_InstanceUpdates.Source.EntityExtent);
        node.CustomAabb = stated;

        if (rec.OracleSlot >= 0)
        {
            Transform3D rigWorld = toWorld * (rec.HasDrawn ? rec.DrawnTransform : node.Transform);
            bool isCharacterRig = rec.Animator is { IsCharacterRig: true } ||
                (rec.Animator is null && rig.BoneCount >= 40);
            (Vector3 boundsCenter, Vector3 boundsHalf) =
                Refii.Core.Engine_VisibilityOracle.ComputeSkinnedEntityWorldBounds(
                    rigWorld, stated, isCharacterRig, isLiveExtent: true);
            Refii.Core.Engine_VisibilityOracle.UpdateBounds(rec.OracleSlot, boundsCenter, boundsHalf);
        }

        if (Refii.Entities.Engine_ShadowProxy.ProxyOf(node) is { } proxy)
        {
            Refii.Core.Engine_InstanceUpdates.Note(Refii.Core.Engine_InstanceUpdates.Source.EntityExtent);
            proxy.CustomAabb = stated;
        }
        Refii.Entities.Engine_EntityHighlight.SyncBounds(node, stated);
    }

    /// <summary>Restates answered by the box already stated; see StateVisibleExtent.</summary>
    private int _extentHeld;

    private void TryRegisterNonSkeletonVisibility(
        DynamicEntityRecord rec,
        MeshInstance3D node,
        in Transform3D toWorld)
    {
        if (rec.Skeleton is not null ||
            _attachments.ParentOf(rec.Address) != 0u ||
            IsPrincipal(rec.Address) ||
            rec.OracleSlot >= 0 ||
            node.Mesh is not { } staticPropMesh ||
            node.CastShadow == GeometryInstance3D.ShadowCastingSetting.ShadowsOnly)
        {
            return;
        }

        Transform3D propWorld = node.IsInsideTree() ? node.GlobalTransform : (toWorld * node.Transform);
        Aabb wb = propWorld * GetCachedMeshAabb(staticPropMesh);
        rec.CachedScaledAabb = wb;
        rec.HasCachedScaledAabb = true;
        float maxExt = System.MathF.Max(wb.Size.X, System.MathF.Max(wb.Size.Y, wb.Size.Z));
        if (!float.IsFinite(maxExt) || maxExt < Refii.Level.Engine_StaticHiZCuller.MinCullableExtentMetres)
        {
            return;
        }

        Refii.Core.Engine_VisibilityOracle.VisibilityCategory category =
            Refii.Level.Engine_StaticHiZCuller.IsClothPropPath(ModelKeyFor(rec.ModelHash))
                ? Refii.Core.Engine_VisibilityOracle.VisibilityCategory.Cloth
                : Refii.Core.Engine_VisibilityOracle.VisibilityCategory.Prop;

        int dynSlot = Refii.Core.Engine_VisibilityOracle.Register(
            category,
            wb.GetCenter(),
            wb.Size * 0.5f,
            nearGuardMetres: 0.20f,
            farDistanceMetres: 10_000.0f);
        if (dynSlot >= 0)
        {
            rec.OracleSlot = dynSlot;
            rec.SetFlag(EntityStateFlags.NonSkeletonVis, true);
            DynamicEntityRecord.HotAdd(_nonSkeletonVisList, rec, ref rec.NonSkeletonVisIndex);
            bool propIndoors = IsEntityIndoors(rec);
            bool canCastShadow = rec.CasterFlags == 0xFFFFFFFFu || (rec.CasterFlags & 0x40u) == 0u;
            float baseReach = (!propIndoors && canCastShadow)
                ? (maxExt >= 8.0f ? 1000.0f : Refii.Lighting.Engine_ShadowReach.CalculateShadowReach(maxExt, 1.0f))
                : 0f;
            Refii.Core.Engine_VisibilityOracle.SetShadowMetadata(dynSlot, baseReach, propIndoors);
        }
    }

    private ulong _nonSkelLastCamGen;
    private ulong _nonSkelLastReadback;
    private uint _nonSkelLastBoundsGen;
    private int _nonSkelLastZoneGen;
    private bool _nonSkelLastBypass;
    private int _nonSkelLastCount;
    private bool _nonSkelLastOutdoorsSun;
    private float _nonSkelLastReachScale;
    private Vector3 _nonSkelLastLightTravel;
    private float _nonSkelLastSunDepth;
    private bool _nonSkelHasState;

    private void ApplyNonSkeletonOracleVisibility()
    {
        if (Refii.Core.Engine_CullingAudit.FreezeFreeCamActive || _nonSkeletonVisList.Count == 0)
        {
            return;
        }

        bool outdoorsInSunlight = IsAnyViewOutdoorsInSunlight();
        float reachScale = Refii.Lighting.Engine_ShadowReach.ReadShadowReachScale();
        Vector3 lightTravel = Refii.Lighting.Engine_LevelLighting.ActiveDirectionalLightTravelWorld;
        float sunFarDepth = Refii.Lighting.Engine_LevelLighting.ActiveSunShadowDistance;
        ulong camGen = Refii.Core.Engine_VisibilityOracle.CameraViewGeneration;
        ulong readback = Refii.Core.Engine_VisibilityOracle.LastReadbackFrame;
        uint boundsGen = Refii.Core.Engine_VisibilityOracle.BoundsGeneration;
        int zoneGen = Refii.Lighting.Engine_LightZones.Generation;
        bool bypass = Refii.Core.Engine_VisibilityOracle.IsHiZBypassed;
        int listCount = _nonSkeletonVisList.Count;
        if (_nonSkelHasState &&
            camGen == _nonSkelLastCamGen &&
            readback == _nonSkelLastReadback &&
            boundsGen == _nonSkelLastBoundsGen &&
            zoneGen == _nonSkelLastZoneGen &&
            bypass == _nonSkelLastBypass &&
            listCount == _nonSkelLastCount &&
            outdoorsInSunlight == _nonSkelLastOutdoorsSun &&
            reachScale == _nonSkelLastReachScale &&
            lightTravel == _nonSkelLastLightTravel &&
            sunFarDepth == _nonSkelLastSunDepth)
        {
            return;
        }

        _nonSkelHasState = true;
        _nonSkelLastCamGen = camGen;
        _nonSkelLastReadback = readback;
        _nonSkelLastBoundsGen = boundsGen;
        _nonSkelLastZoneGen = zoneGen;
        _nonSkelLastBypass = bypass;
        _nonSkelLastCount = listCount;
        _nonSkelLastOutdoorsSun = outdoorsInSunlight;
        _nonSkelLastReachScale = reachScale;
        _nonSkelLastLightTravel = lightTravel;
        _nonSkelLastSunDepth = sunFarDepth;

        _staleVisRecords.Clear();
        for (int i = 0; i < _nonSkeletonVisList.Count; ++i)
        {
            DynamicEntityRecord rec = _nonSkeletonVisList[i];
            int slot = rec.OracleSlot;
            if (slot < 0 || rec.Node is not { } node || !GodotObject.IsInstanceValid(node))
            {
                _staleVisRecords.Add(rec);
                continue;
            }

            if (IsPrincipal(rec.Address) || _attachments.ParentOf(rec.Address) != 0u || rec.Skeleton is not null)
            {
                continue;
            }

            Refii.Core.Engine_VisibilityOracle.VisibilityTier tier = Refii.Core.Engine_VisibilityOracle.Query(slot);
            bool hideMesh = tier == Refii.Core.Engine_VisibilityOracle.VisibilityTier.Occluded;
            bool propIndoors = IsEntityIndoors(rec);
            Vector3 meshSize = rec.HasCachedScaledAabb
                ? rec.CachedScaledAabb.Size
                : (node.Mesh is { } propMesh ? GetCachedMeshAabb(propMesh).Size : Vector3.One);
            float itemExtent = System.MathF.Max(meshSize.X, System.MathF.Max(meshSize.Y, meshSize.Z));
            bool canCastShadow = rec.CasterFlags == 0xFFFFFFFFu || (rec.CasterFlags & 0x40u) == 0u;
            float baseReach = (!propIndoors && canCastShadow)
                ? (itemExtent >= 8.0f ? 1000.0f : Refii.Lighting.Engine_ShadowReach.CalculateShadowReach(itemExtent, 1.0f))
                : 0f;
            Refii.Core.Engine_VisibilityOracle.SetShadowMetadata(slot, baseReach, propIndoors);
            bool sunShadowVisible = Refii.Core.Engine_VisibilityOracle.EvaluateSunShadowVisibility(
                slot, lightTravel, sunFarDepth, reachScale, itemExtent, propIndoors, outdoorsInSunlight, tier);
            bool hideShadow = ((tier is Refii.Core.Engine_VisibilityOracle.VisibilityTier.Occluded
                or Refii.Core.Engine_VisibilityOracle.VisibilityTier.FrustumCulled) && !sunShadowVisible) ||
                (!propIndoors && outdoorsInSunlight && !sunShadowVisible);
            SetOracleCullState(rec, node, hideMesh, hideShadow);

            if (rec.MultiMesh is { InteriorOracleSlot: >= 0, InteriorNode: { } intNode } mm &&
                GodotObject.IsInstanceValid(intNode))
            {
                Refii.Core.Engine_VisibilityOracle.VisibilityTier intTier =
                    Refii.Core.Engine_VisibilityOracle.Query(mm.InteriorOracleSlot);
                bool intOccluded = intTier == Refii.Core.Engine_VisibilityOracle.VisibilityTier.Occluded;
                bool intWantVisible = !intOccluded;
                if (intNode.Visible != intWantVisible)
                {
                    intNode.Visible = intWantVisible;
                }
            }
        }

        for (int i = 0; i < _staleVisRecords.Count; i++)
        {
            DynamicEntityRecord dead = _staleVisRecords[i];
            DynamicEntityRecord.RemoveNonSkeletonVis(_nonSkeletonVisList, dead);
            dead.SetFlag(EntityStateFlags.NonSkeletonVis, false);
            if (dead.OracleSlot >= 0)
            {
                Refii.Core.Engine_VisibilityOracle.Unregister(dead.OracleSlot);
                dead.OracleSlot = -1;
            }
            if (dead.HasFlag(EntityStateFlags.OracleMeshCulled))
            {
                dead.SetFlag(EntityStateFlags.OracleMeshCulled, false);
                if (OracleMeshCulledCount > 0) --OracleMeshCulledCount;
            }
            if (dead.HasFlag(EntityStateFlags.OracleShadowCulled))
            {
                dead.SetFlag(EntityStateFlags.OracleShadowCulled, false);
                if (OracleShadowCulledCount > 0) --OracleShadowCulledCount;
            }
        }
    }

}
