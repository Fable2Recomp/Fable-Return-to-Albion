using System.Collections.Generic;
using Godot;
using Refii.Core;
using Refii.Host;

namespace Refii.Game;

public partial class GameEntities
{

    /// <summary>
    /// Emits up to <paramref name="dst"/>.Length world-space soft volumetric shadow capsules for
    /// visible dynamic characters within <paramref name="maxDistance"/> of <paramref name="eye"/>,
    /// reading display-rate interpolated transforms from <c>_written</c> with zero per-entity C++ interop.
    /// </summary>
    public static int SnapshotVolumetricCasters(
        Vector3 eye,
        float maxDistance,
        System.Span<Refii.Lighting.Engine_VolumetricLightShafts.VolumetricCapsule> dst)
    {
        if (dst.IsEmpty || maxDistance <= 0f)
        {
            return 0;
        }

        GameEntities? self = Current;
        if (self is null || !GodotObject.IsInstanceValid(self) || !self.Visible)
        {
            if (HeroPosition.HasValue && HeroPosition.Value.DistanceSquaredTo(eye) <= maxDistance * maxDistance)
            {
                Vector3 h = HeroPosition.Value;
                dst[0] = new Refii.Lighting.Engine_VolumetricLightShafts.VolumetricCapsule(
                    SegA: h + new Vector3(0f, 0.30f, 0f),
                    Radius: 0.28f,
                    SegB: h + new Vector3(0f, 1.65f, 0f),
                    Feather: 0.14f);
                return 1;
            }

            return 0;
        }

        return self.SnapshotVolumetricCastersCore(eye, maxDistance, dst);
    }

    private int SnapshotVolumetricCastersCore(
        Vector3 eye,
        float maxDistance,
        System.Span<Refii.Lighting.Engine_VolumetricLightShafts.VolumetricCapsule> dst)
    {
        Transform3D toWorld = IsInsideTree() ? GlobalTransform : Transform;
        float maxDistSq = maxDistance * maxDistance;
        int outCount = 0;

        // Pass 0: Principals first (Hero, PlayerTwo, Dog) so they always claim capsule slots.
        // Pass 1: Remaining visible NPCs/creatures from _dynamicCasterAddresses.
        for (int pass = 0; pass < 2 && outCount < dst.Length; pass++)
        {
            for (int i = 0; i < _dynamicCasterAddresses.Count && outCount < dst.Length; i++)
            {
                uint addr = _dynamicCasterAddresses[i];
                bool isHeroOrP2 = addr != 0u && (addr == _principals.Hero || addr == _principals.One || addr == _principals.Two);
                bool isDog = addr != 0u && addr == _principals.Dog;
                bool isPrincipal = isHeroOrP2 || isDog;
                if ((pass == 0) != isPrincipal)
                {
                    continue;
                }

                if (!isPrincipal &&
                    _entities.TryGetValue(addr, out DynamicEntityRecord? visRec) &&
                    visRec.OracleSlot >= 0 &&
                    Refii.Core.Engine_VisibilityOracle.Query(visRec.OracleSlot) == Refii.Core.Engine_VisibilityOracle.VisibilityTier.Occluded)
                {
                    continue;
                }

                if (!_entities.TryGetValue(addr, out DynamicEntityRecord? rec) ||
                    !rec.HasDrawn ||
                    rec.Node is not { } drawnNode)
                {
                    continue;
                }

                Transform3D world = toWorld * rec.DrawnTransform;
                Vector3 origin = world.Origin;
                if (!origin.IsFinite() || origin.DistanceSquaredTo(eye) > maxDistSq)
                {
                    continue;
                }

                Vector3 scale = rec.DrawnTransform.Basis.Scale.Abs();
                Aabb localBox;
                if (rec.HasCachedLocalAabb)
                {
                    localBox = rec.CachedLocalAabb;
                }
                else
                {
                    localBox = new Aabb(new Vector3(-0.3f, 0f, -0.3f), new Vector3(0.6f, 1.8f, 0.6f));
                    if (GodotObject.IsInstanceValid(drawnNode) && drawnNode.Mesh is { } mesh)
                    {
                        localBox = GetCachedMeshAabb(mesh);
                        if (!localBox.Position.IsFinite() || !localBox.Size.IsFinite() || localBox.Size.LengthSquared() < 1e-4f)
                        {
                            localBox = new Aabb(new Vector3(-0.3f, 0f, -0.3f), new Vector3(0.6f, 1.8f, 0.6f));
                        }
                    }

                    rec.CachedLocalAabb = localBox;
                    rec.HasCachedLocalAabb = true;
                }

                Vector3 size = (localBox.Size * scale).Abs();
                float height = System.Math.Clamp(localBox.End.Y * scale.Y, 0.35f, 5.5f);
                Vector3 up = world.Basis.Y.Normalized();
                Vector3 right = world.Basis.X.Normalized();
                Vector3 forward = world.Basis.Z.Normalized();

                if (isHeroOrP2)
                {
                    // Articulated torso+head capsule plus lower-body stride volume.
                    float rTorso = System.Math.Clamp(System.MathF.Min(size.X, size.Z) * 0.28f, 0.22f, 0.38f);
                    dst[outCount++] = new Refii.Lighting.Engine_VolumetricLightShafts.VolumetricCapsule(
                        SegA: origin + (up * (height * 0.36f)),
                        Radius: rTorso,
                        SegB: origin + (up * System.MathF.Max(height - 0.14f, 0.75f)),
                        Feather: rTorso * 0.48f);

                    if (outCount + 1 < dst.Length)
                    {
                        float rLeg = rTorso * 0.58f;
                        Vector3 hipOffset = right * (rTorso * 0.42f);
                        dst[outCount++] = new Refii.Lighting.Engine_VolumetricLightShafts.VolumetricCapsule(
                            SegA: origin + hipOffset + (up * 0.12f),
                            Radius: rLeg,
                            SegB: origin + hipOffset + (up * (height * 0.48f)),
                            Feather: rLeg * 0.50f);
                        dst[outCount++] = new Refii.Lighting.Engine_VolumetricLightShafts.VolumetricCapsule(
                            SegA: origin - hipOffset + (up * 0.12f),
                            Radius: rLeg,
                            SegB: origin - hipOffset + (up * (height * 0.48f)),
                            Feather: rLeg * 0.50f);
                    }
                }
                else if (isDog || size.Z > size.Y * 1.18f)
                {
                    // Quadruped horizontal spine capsule.
                    float bodyRadius = System.Math.Clamp(height * 0.32f, 0.16f, 0.48f);
                    float halfLen = System.Math.Clamp(size.Z * 0.34f, 0.20f, 1.20f);
                    Vector3 center = origin + (up * (height * 0.55f));
                    dst[outCount++] = new Refii.Lighting.Engine_VolumetricLightShafts.VolumetricCapsule(
                        SegA: center - (forward * halfLen),
                        Radius: bodyRadius,
                        SegB: center + (forward * halfLen),
                        Feather: bodyRadius * 0.50f);
                }
                else
                {
                    // Biped NPC / creature vertical body capsule.
                    float rBody = System.Math.Clamp(System.MathF.Min(size.X, size.Z) * 0.30f, 0.20f, 0.65f);
                    dst[outCount++] = new Refii.Lighting.Engine_VolumetricLightShafts.VolumetricCapsule(
                        SegA: origin + (up * (rBody * 0.85f)),
                        Radius: rBody,
                        SegB: origin + (up * System.MathF.Max(height - (rBody * 0.50f), rBody + 0.20f)),
                        Feather: rBody * 0.48f);
                }
            }
        }

        if (outCount == 0 && HeroPosition.HasValue && HeroPosition.Value.DistanceSquaredTo(eye) <= maxDistSq)
        {
            Vector3 h = HeroPosition.Value;
            dst[outCount++] = new Refii.Lighting.Engine_VolumetricLightShafts.VolumetricCapsule(
                SegA: h + new Vector3(0f, 0.30f, 0f),
                Radius: 0.28f,
                SegB: h + new Vector3(0f, 1.65f, 0f),
                Feather: 0.14f);
        }

        return outCount;
    }

    /// <summary>
    /// Whether any dynamic character caster (hero, companion dog, moving/visible NPC) is within
    /// reach (<paramref name="radius"/> + 1.5m) of the given position. Used by the shadow budget to avoid
    /// allocating dynamic shadow passes for lights illuminating empty areas.
    /// </summary>
    public static bool HasDynamicCasterNear(Vector3 position, float radius)
    {
        float reach = radius + 1.5f;
        float reachSq = reach * reach;
        if (HeroPosition.HasValue && position.DistanceSquaredTo(HeroPosition.Value) <= reachSq)
        {
            return true;
        }

        // Fallback if no entities walked yet (e.g. headless tests)
        if (_dynamicCasterPositions.Count == 0 && !HeroPosition.HasValue)
        {
            return true;
        }

        for (int i = 0; i < _dynamicCasterPositions.Count; i++)
        {
            if (position.DistanceSquaredTo(_dynamicCasterPositions[i]) <= reachSq)
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Copies up to <paramref name="dst"/>.Length world-space character samples (stable guest entity ID,
    /// world position, and drawn horizontal forward vector) within <paramref name="maxDistance"/> of
    /// <paramref name="eye"/> for interactive water wakes with zero heap allocations or C++ interop.
    /// </summary>
    public static int CopyNearbyWaders(Vector3 eye, float maxDistance, System.Span<Refii.Level.WaderSample> dst)
    {
        if (dst.IsEmpty || maxDistance <= 0f)
        {
            return 0;
        }

        float maxSq = maxDistance * maxDistance;
        int count = 0;

        static void TryAdd(
            Refii.Level.WaderSample candidate,
            Vector3 eyePos,
            float maxDistSq,
            System.Span<Refii.Level.WaderSample> outSpan,
            ref int outCount,
            float minXzSepSq)
        {
            Vector3 pos = candidate.Position;
            if (outCount >= outSpan.Length || !pos.IsFinite() || pos.DistanceSquaredTo(eyePos) > maxDistSq)
            {
                return;
            }

            for (int k = 0; k < outCount; k++)
            {
                if (candidate.Id != 0u && outSpan[k].Id == candidate.Id)
                {
                    return;
                }

                float dx = outSpan[k].Position.X - pos.X;
                float dz = outSpan[k].Position.Z - pos.Z;
                if (((dx * dx) + (dz * dz)) < minXzSepSq)
                {
                    return;
                }
            }

            outSpan[outCount++] = candidate;
        }

        GameEntities? self = Current;
        if (self is not null && GodotObject.IsInstanceValid(self) && self.Visible && self._entities.Count > 0)
        {
            Transform3D toWorld = self.IsInsideTree() ? self.GlobalTransform : self.Transform;

            static void TryAddWritten(
                uint addr,
                GameEntities entities,
                in Transform3D worldXform,
                Vector3 eyePos,
                float maxDistSq,
                System.Span<Refii.Level.WaderSample> outSpan,
                ref int outCount)
            {
                if (addr != 0u &&
                    entities._entities.TryGetValue(addr, out DynamicEntityRecord? rec) &&
                    rec.HasDrawn)
                {
                    Transform3D world = worldXform * rec.DrawnTransform;
                    Vector3 fwd3 = -world.Basis.Column2;
                    var fwdXz = new Vector2(fwd3.X, fwd3.Z);
                    if (!fwdXz.IsFinite() || fwdXz.LengthSquared() < 1e-6f)
                    {
                        fwdXz = Vector2.Zero;
                    }
                    else
                    {
                        fwdXz = fwdXz.Normalized();
                    }

                    TryAdd(new Refii.Level.WaderSample(addr, world.Origin, fwdXz), eyePos, maxDistSq, outSpan, ref outCount, 0.09f);
                }
            }

            TryAddWritten(self._principals.Hero, self, toWorld, eye, maxSq, dst, ref count);
            TryAddWritten(self._principals.One, self, toWorld, eye, maxSq, dst, ref count);
            TryAddWritten(self._principals.Two, self, toWorld, eye, maxSq, dst, ref count);
            TryAddWritten(self._principals.Dog, self, toWorld, eye, maxSq, dst, ref count);

            for (int i = 0; i < _dynamicCasterAddresses.Count && count < dst.Length; i++)
            {
                TryAddWritten(_dynamicCasterAddresses[i], self, toWorld, eye, maxSq, dst, ref count);
            }
        }

        if (HeroPosition is { } hero)
        {
            Vector2 heroFwd = Vector2.Zero;
            if (HeroGuestRotation is { } q)
            {
                Vector3 fwd3 = -ToGodot(Vector3.Zero, q).Basis.Column2;
                var rawXz = new Vector2(fwd3.X, fwd3.Z);
                if (rawXz.IsFinite() && rawXz.LengthSquared() > 1e-6f)
                {
                    heroFwd = rawXz.Normalized();
                }
            }

            uint heroId = self?._principals.Hero ?? 1u;
            TryAdd(new Refii.Level.WaderSample(heroId, hero, heroFwd), eye, maxSq, dst, ref count, 0.36f);
        }

        if (PlayerTwoPosition is { } p2)
        {
            uint p2Id = self?._principals.Two ?? 2u;
            TryAdd(new Refii.Level.WaderSample(p2Id, p2, Vector2.Zero), eye, maxSq, dst, ref count, 0.36f);
        }

        return count;
    }

    /// <summary>
    /// Copies up to <paramref name="dst"/>.Length world-space character origins within
    /// <paramref name="maxDistance"/> of <paramref name="eye"/> (hero, player two, dog, and active NPCs)
    /// for interactive water wake ripples with zero heap allocations or C++ interop.
    /// </summary>
    public static int CopyNearbyWaderPositions(Vector3 eye, float maxDistance, System.Span<Vector3> dst)
    {
        if (dst.IsEmpty || maxDistance <= 0f)
        {
            return 0;
        }

        float maxSq = maxDistance * maxDistance;
        int count = 0;

        static void TryAdd(Vector3 candidate, Vector3 eyePos, float maxDistSq, System.Span<Vector3> outSpan, ref int outCount, float minSepSq)
        {
            if (outCount >= outSpan.Length || !candidate.IsFinite() || candidate.DistanceSquaredTo(eyePos) > maxDistSq)
            {
                return;
            }

            for (int k = 0; k < outCount; k++)
            {
                if (outSpan[k].DistanceSquaredTo(candidate) < minSepSq)
                {
                    return;
                }
            }

            outSpan[outCount++] = candidate;
        }

        GameEntities? self = Current;
        if (self is not null && GodotObject.IsInstanceValid(self) && self.Visible && self._entities.Count > 0)
        {
            Transform3D toWorld = self.IsInsideTree() ? self.GlobalTransform : self.Transform;

            static void TryAddWritten(
                uint addr,
                GameEntities entities,
                in Transform3D worldXform,
                Vector3 eyePos,
                float maxDistSq,
                System.Span<Vector3> outSpan,
                ref int outCount)
            {
                if (addr != 0u &&
                    entities._entities.TryGetValue(addr, out DynamicEntityRecord? rec) &&
                    rec.HasDrawn)
                {
                    Vector3 worldPos = (worldXform * rec.DrawnTransform).Origin;
                    TryAdd(worldPos, eyePos, maxDistSq, outSpan, ref outCount, 0.09f);
                }
            }

            TryAddWritten(self._principals.Hero, self, toWorld, eye, maxSq, dst, ref count);
            TryAddWritten(self._principals.One, self, toWorld, eye, maxSq, dst, ref count);
            TryAddWritten(self._principals.Two, self, toWorld, eye, maxSq, dst, ref count);
            TryAddWritten(self._principals.Dog, self, toWorld, eye, maxSq, dst, ref count);

            for (int i = 0; i < _dynamicCasterAddresses.Count && count < dst.Length; i++)
            {
                TryAddWritten(_dynamicCasterAddresses[i], self, toWorld, eye, maxSq, dst, ref count);
            }
        }

        if (HeroPosition is { } hero)
        {
            TryAdd(hero, eye, maxSq, dst, ref count, 0.25f);
        }

        if (PlayerTwoPosition is { } p2)
        {
            TryAdd(p2, eye, maxSq, dst, ref count, 0.25f);
        }

        for (int i = 0; i < _dynamicCasterPositions.Count && count < dst.Length; i++)
        {
            TryAdd(_dynamicCasterPositions[i], eye, maxSq, dst, ref count, 0.25f);
        }

        return count;
    }

    private static bool SampleActiveGround(Vector3 worldPos, out Vector3 contactPos, out Vector3 contactNormal)
    {
        Refii.Level.Engine_SkyEnvironmentNode? sky = Refii.Level.Engine_SkyEnvironmentNode.Current;
        if (sky?.InteractionGround is not { } ground || sky.GetParent() is not Node3D regionRoot)
        {
            contactPos = default;
            contactNormal = Vector3.Up;
            return false;
        }

        Transform3D worldFromGround = regionRoot.GlobalTransform;
        Vector3 local = worldFromGround.AffineInverse() * worldPos;
        if (!ground.TryHeight(local.X, local.Z, out float h))
        {
            contactPos = default;
            contactNormal = Vector3.Up;
            return false;
        }

        contactPos = worldFromGround * new Vector3(local.X, h, local.Z);
        const float eps = 0.25f;
        if (ground.TryHeight(local.X - eps, local.Z, out float hx0) &&
            ground.TryHeight(local.X + eps, local.Z, out float hx1) &&
            ground.TryHeight(local.X, local.Z - eps, out float hz0) &&
            ground.TryHeight(local.X, local.Z + eps, out float hz1))
        {
            var localNormal = new Vector3(hx0 - hx1, 2f * eps, hz0 - hz1);
            Vector3 worldNormal = worldFromGround.Basis * localNormal;
            contactNormal = worldNormal.IsFinite() && worldNormal.LengthSquared() > 1e-6f
                ? worldNormal.Normalized()
                : Vector3.Up;
        }
        else
        {
            contactNormal = Vector3.Up;
        }

        return true;
    }

    private uint EntityLightZoneOf(DynamicEntityRecord rec, bool refresh = false)
    {
        uint root = rec.Address;
        DynamicEntityRecord rootRec = rec;
        for (int hops = 0; hops < 4; hops++)
        {
            uint parent = _attachments.ParentOf(root);
            if (parent == 0u || parent == root)
            {
                break;
            }

            root = parent;
            if (_entities.TryGetValue(parent, out DynamicEntityRecord? parentRec))
            {
                rootRec = parentRec;
            }
        }

        if (!refresh && rootRec.LightZone != 0u)
        {
            return rootRec.LightZone;
        }

        return rootRec.LightZone != 0u ? rootRec.LightZone : rec.OwnLightZone;
    }

    private uint RefreshEntityLightZone(DynamicEntityRecord rec, out uint previous)
    {
        previous = rec.LightZone;
        uint zone = EntityLightZoneOf(rec, refresh: true);
        rec.LightZone = zone;
        return zone;
    }

    private bool IsEntityIndoors(DynamicEntityRecord rec)
    {
        uint zone = EntityLightZoneOf(rec);
        return zone != 0u && zone != Refii.Models.Engine_ClassicZones.Outdoors;
    }

    private readonly Dictionary<uint, bool> _windowPortalByModel = new();

    private bool IsWindowPortalModel(uint modelHash)
    {
        if (modelHash == 0u)
        {
            return false;
        }

        if (_windowPortalByModel.TryGetValue(modelHash, out bool cached))
        {
            return cached;
        }

        string? path = Refii.Level.Engine_PropModelIndex.Resolve(modelHash, System.Array.Empty<string>());
        bool isPortal = Refii.Models.Engine_GlassQuality.IsWindowPortalPath(path);
        _windowPortalByModel[modelHash] = isPortal;
        return isPortal;
    }

    private uint ZonedEntityLayers(DynamicEntityRecord rec, in HostBridge.GuestEntity entity, bool isDynamic)
    {
        uint layers = Refii.Lighting.Engine_LevelLights.EntityLayersOf(
            entity.RecordHash,
            includeDynamicCaster: isDynamic || Refii.Models.Engine_ClassicMaterial.Active);
        if (!Refii.Lighting.Engine_LightZones.Active || Refii.Lighting.Engine_LightingFrame.CurrentInterior)
        {
            return layers;
        }

        uint portalModelHash = entity.ModelHash != 0u ? entity.ModelHash : rec.ModelHash;
        if (IsWindowPortalModel(portalModelHash))
        {
            return Refii.Lighting.Engine_LightZones.ZonedWindowPortal(layers);
        }

        uint zone = EntityLightZoneOf(rec);
        if (zone == (entity.RecordHash & 0x7FFFFFFFu))
        {
            if (rec.MultiMesh is not { HasSplit: true } split ||
                split.ExteriorParts.Length > 0 || split.InteriorParts.Length == 0)
            {
                zone = Refii.Models.Engine_ClassicZones.Outdoors;
            }
        }

        return Refii.Lighting.Engine_LightZones.Zoned(layers, zone);
    }

    private uint InteriorEntityLayers(DynamicEntityRecord rec, in HostBridge.GuestEntity entity)
    {
        uint layers = Refii.Lighting.Engine_LevelLights.EntityLayersOf(
            entity.RecordHash,
            includeDynamicCaster: Refii.Models.Engine_ClassicMaterial.Active);
        if (!Refii.Lighting.Engine_LightZones.Active)
        {
            return layers;
        }

        uint zone = EntityLightZoneOf(rec);
        if (zone == 0u || zone == Refii.Models.Engine_ClassicZones.Outdoors)
        {
            zone = entity.RecordHash & 0x7FFFFFFFu;
        }

        return Refii.Lighting.Engine_LightZones.Zoned(layers, zone);
    }

}
