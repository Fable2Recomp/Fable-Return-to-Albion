using System;
using System.Collections.Generic;

namespace Refii.Gdb;

public sealed class GdbPlacement
{
    public uint Hash { get; set; }

    public uint ParentHash { get; set; }

    public string EntityName { get; set; } = string.Empty;

    public float X { get; set; }

    public float Y { get; set; }

    public float Z { get; set; }

    public float Yaw { get; set; }

    public float RotX { get; set; }

    public float RotY { get; set; }

    public float RotZ { get; set; }

    public bool HasRotation { get; set; }

    /// <summary>
    /// Fable 3: the rotation is the quaternion (RotX, RotY, RotZ, RotW), not Fable 2's Euler angles.
    /// </summary>
    public bool RotationIsQuaternion { get; set; }

    public float RotW { get; set; }

    public float Scale { get; set; } = 1f;

    public uint ModelPathHash { get; set; }

    /// <summary>Component hashes stripped on this placement (0x9B41D00A/0xAD0D6E07 or an empty StaticMeshComponent.ModelFile), preserved when consulting supplemental GDBs.</summary>
    internal HashSet<uint>? StrippedComponents { get; set; }

    public bool HasAnimatedMeshComponent { get; set; }

    public uint SkeletonFileHash { get; set; }

    public uint RetargetSkeletonFileHash { get; set; }

    public List<uint> ModelPathHashes { get; set; } = new();

    /// <summary>
    /// This placement declares a mesh component but no model hash came out of it.
    ///
    /// Only ever set when <see cref="ModelPathHashes"/> is empty, and it is what separates a
    /// placement that was never going to draw from one we FAILED to resolve. See
    /// <c>Engine_GdbPlacements.StatesAppearanceComponent</c>.
    /// </summary>
    public bool StatesAppearance { get; set; }

    public GdbPlacement Clone() => new()
    {
        Hash = Hash,
        ParentHash = ParentHash,
        EntityName = EntityName,
        X = X,
        Y = Y,
        Z = Z,
        Yaw = Yaw,
        RotX = RotX,
        RotY = RotY,
        RotZ = RotZ,
        HasRotation = HasRotation,
        RotationIsQuaternion = RotationIsQuaternion,
        RotW = RotW,
        Scale = Scale,
        ModelPathHash = ModelPathHash,
        StrippedComponents = StrippedComponents is { Count: > 0 }
            ? new HashSet<uint>(StrippedComponents)
            : null,
        HasAnimatedMeshComponent = HasAnimatedMeshComponent,
        SkeletonFileHash = SkeletonFileHash,
        RetargetSkeletonFileHash = RetargetSkeletonFileHash,
        ModelPathHashes = new List<uint>(ModelPathHashes),
        StatesAppearance = StatesAppearance,
    };
}

public static class GdbHash
{
    public const uint Null = 0x811C9DC5;
    public const uint Position = 0xBD7C27D4;
    public const uint Rotation = 0x21EBC83B;
    public const uint TransformComponent = 0xF73572C4;
    public const uint SimpleTransformComponent = 0x619F96CF;
    public const uint PhysicsSimulationKeyframedComponent = 0x6B177DD0;
    public const uint PhysicsSimulationStaticComponent = 0x5883C406;
    public const uint PhysicsSimulationDynamicComponent = 0xFC8A57C5;
    public const uint PhysicsSimpleScaledComponent = 0x4A69285D;
    public const uint Scale = 0xF110C125;
    public const uint GraphicAppearanceComponent = 0xA7B6EF56;
    public const uint GraphicAppearanceAnimatedMeshComponent = 0x21D312CA;
    public const uint GraphicAppearancePortalComponent = 0xD2632C58;
    public const uint StaticMeshComponent = 0x29CF50D1;
    public const uint StaticMultipleMeshComponent = 0xCE642A15;
    public const uint StaticMultipleModelList = 0x77679B84;
    public const uint StaticMultipleModelSlotA = 0x03C915A0;
    public const uint StaticMultipleModelSlotD = 0x03C915A3;
    public const uint StaticMultipleModelFile = 0x1372D766;
    public const uint ModelFile = 0x0C17DB4E;
    public const uint ModelFile1 = 0x578E3BFB;
    public const uint ModelFile2 = 0x578E3BF8;
    public const uint SkeletonFile = 0xC3D06E3A;
    public const uint RetargetSkeletonFile = 0x64234AF2;
    public const uint PhysicsFile = 0x92F5FEEE;

    public const uint InlineVec3SchemaRel = 0x00000568;
}

public static class Engine_GdbPlacements
{
    public const float Pi = 3.14159265358979323846f;

    public static List<GdbPlacement> Parse(
        GdbView view, IReadOnlyList<KeyValuePair<uint, string>> saveMap)
    {
        var placements = new List<GdbPlacement>();
        var emitted = new HashSet<uint>();

        void Emit(uint instanceHash, string entityName)
        {
            if (instanceHash == 0 || !emitted.Add(instanceHash))
            {
                return;
            }

            if (!TryLookupPlacement(
                    view, instanceHash, entityName, entityName.Length != 0,
                    out GdbPlacement placement))
            {
                emitted.Remove(instanceHash);
                return;
            }

            if (placement.ModelPathHashes.Count > 1)
            {
                foreach (uint hash in placement.ModelPathHashes)
                {
                    GdbPlacement part = placement.Clone();
                    part.ModelPathHash = hash;
                    part.ModelPathHashes = new List<uint> { hash };
                    placements.Add(part);
                }
            }
            else
            {
                placements.Add(placement);
            }
        }

        if (saveMap.Count != 0)
        {
            foreach (KeyValuePair<uint, string> entry in saveMap)
            {
                Emit(entry.Key, entry.Value);
            }
        }
        else
        {
            for (int i = 0; i < view.RecordCount; i++)
            {
                Emit(view.RecordHash(i), string.Empty);
            }
        }

        return placements;
    }

    /// <summary>
    /// Why a placement lookup failed, split because the two causes need opposite fixes.
    ///
    /// "The record is not in this view" means we are looking in the wrong gdb — the creature is
    /// described by one database and placed by another. "The record is here but carries no
    /// transform we recognise" means the placement is stored in a shape the three readers below
    /// do not cover. A single noTransform count cannot tell those apart, and the two lead to
    /// completely different places.
    /// </summary>
    public static int MissingRecord;

    public static int MissingTransform;

    public static bool TryLookupPlacement(
        GdbView view,
        uint recordHash,
        string entityName,
        bool lenient,
        out GdbPlacement placement)
    {
        placement = null!;

        if (recordHash == 0 || !view.TryLookup(recordHash, out int record))
        {
            ++MissingRecord;
            return false;
        }

        var transform = new Transform();
        bool found =
            TryComponentTransformRecord(view, record, transform, lenient) ||
            TryTransformRecord(view, record, transform, lenient) ||
            TryIndexedInlineTransform(view, record, transform) ||
            TryAnyComponentTransform(view, record, transform, lenient);

        if (!found)
        {
            ++MissingTransform;
            return false;
        }

        if (MathF.Abs(transform.Scale - 1f) <= 1e-4f &&
            TryReadPhysicsScaledComponentScale(view, record, out float componentScale))
        {
            transform.Scale = componentScale;
        }

        var result = new GdbPlacement
        {
            Hash = recordHash,
            EntityName = entityName,
            X = transform.X,
            Y = transform.Y,
            Z = transform.Z,
            RotX = transform.RotX,
            RotY = transform.RotY,
            RotZ = transform.RotZ,
            HasRotation = transform.HasRotation,
            RotationIsQuaternion = transform.RotationIsQuaternion,
            RotW = transform.RotW,
            Scale = transform.Scale > 0.0001f ? transform.Scale : 1f,
        };

        result.Yaw = !result.HasRotation ? 0f
            : result.RotationIsQuaternion ? GdbTransformMath.QuaternionYaw(result.RotX, result.RotY, result.RotZ, result.RotW)
            : float.IsFinite(result.RotX) ? result.RotX : 0f;

        if (view.TryFindLocalRaw(record, GdbView.HashParent, 6, out uint parent, out _))
        {
            result.ParentHash = parent;
        }

        PlacementAppearanceInfo appearance = CollectPlacementAppearance(
            view, record, extraStrippedComponents: null, out HashSet<uint>? localStripped);

        if (appearance.ModelPathHashes.Count == 0 &&
            view.TryFindLocalRaw(record, GdbHash.StaticMeshComponent, (int)GdbFieldType.Reference, out uint component, out _) &&
            view.TryLookup(component, out int mesh) &&
            view.TryFindLocalRaw(mesh, GdbHash.ModelFile, (int)GdbFieldType.String, out uint model, out _) &&
            model == GdbHash.Null)
        {
            localStripped ??= new HashSet<uint>();
            localStripped.Add(GdbHash.StaticMeshComponent);
        }

        if (appearance.ModelPathHashes.Count == 0 && result.ParentHash != 0 &&
            view.TryLookup(result.ParentHash, out int parentRecord))
        {
            PlacementAppearanceInfo parentAppearance = CollectPlacementAppearance(
                view, parentRecord, localStripped, out localStripped);
            appearance = MergeAppearance(appearance, parentAppearance);
        }

        result.ModelPathHashes = appearance.ModelPathHashes;
        result.HasAnimatedMeshComponent = appearance.HasAnimatedMeshComponent;
        result.SkeletonFileHash = appearance.SkeletonFileHash;
        result.RetargetSkeletonFileHash = appearance.RetargetSkeletonFileHash;

        if (result.ModelPathHashes.Count != 0)
        {
            result.ModelPathHash = result.ModelPathHashes[0];
        }
        else
        {
            result.StrippedComponents = localStripped is { Count: > 0 } ? localStripped : null;
            result.StatesAppearance =
                StatesAppearanceComponent(view, record, result.StrippedComponents) ||
                (result.ParentHash != 0 &&
                    view.TryLookup(result.ParentHash, out int appearanceParent) &&
                    StatesAppearanceComponent(view, appearanceParent, result.StrippedComponents));
        }

        placement = result;
        return true;
    }

    private sealed class Transform
    {
        public float X;
        public float Y;
        public float Z;
        public float RotX;
        public float RotY;
        public float RotZ;
        public bool HasRotation;
        public bool RotationIsQuaternion;
        public float RotW;
        public float Scale = 1f;
    }

    private static bool TryComponentTransformRecord(
        GdbView view, int record, Transform transform, bool lenient)
    {
        return TryComponentTransformField(
                   view, record, GdbHash.TransformComponent, transform, lenient) ||
               TryComponentTransformField(
                   view, record, GdbHash.SimpleTransformComponent, transform, lenient) ||
               TryComponentTransformField(
                   view, record, GdbHash.PhysicsSimulationKeyframedComponent,
                   transform, lenient) ||
               TryComponentTransformField(
                   view, record, GdbHash.PhysicsSimulationStaticComponent,
                   transform, lenient) ||
               TryComponentTransformField(
                   view, record, GdbHash.PhysicsSimulationDynamicComponent,
                   transform, lenient) ||
               TryComponentTransformField(
                   view, record, GdbHash.PhysicsSimpleScaledComponent,
                   transform, lenient);
    }

    /// <summary>
    /// Looks for a transform in ANY component the record references, not just the five we can
    /// name.
    ///
    /// An entity in this database is a bag of component references — every field on a creature
    /// record is a type-6 reference and none of them is a position. Naming the components we
    /// will look inside is a whitelist, and it fails exactly the way whitelists do: BWSSlums's
    /// childhood scenario has 65 creatures and 47 of them carry their transform in a component
    /// outside the list, so they were counted as "no transform" and never placed. Of the five
    /// components a villager carries, only CreatureComponent (0xC3B90D4F) is even identifiable
    /// by name.
    ///
    /// One level deep and no recursion: a component holds the transform, it does not hold
    /// another entity. Going deeper would start finding other entities' positions.
    /// </summary>
    private static bool TryAnyComponentTransform(
        GdbView view, int record, Transform transform, bool lenient)
    {
        foreach (GdbField field in view.Fields(record))
        {
            if ((byte)field.Type != 6 || field.Raw == 0 ||
                !view.TryLookup(field.Raw, out int componentRecord) ||
                componentRecord == record)
            {
                continue;
            }

            if (TryTransformRecord(view, componentRecord, transform, lenient))
            {
                return true;
            }
        }

        return false;
    }

    private static bool TryComponentTransformField(
        GdbView view, int record, uint componentFieldHash, Transform transform, bool lenient)
    {
        if (!view.TryFindLocalRaw(record, componentFieldHash, 6, out uint componentHash, out _) ||
            !view.TryLookup(componentHash, out int componentRecord))
        {
            return false;
        }

        return TryTransformRecord(view, componentRecord, transform, lenient);
    }

    private static bool TryTransformRecord(
        GdbView view, int record, Transform transform, bool lenient)
    {
        if (!view.TryFindFieldOwner(
                record, GdbHash.Position, 6, out GdbField position, out int owner))
        {
            return false;
        }

        if (!view.TryReadVec3Ref(position.Raw, out float x, out float y, out float z))
        {
            return false;
        }

        if (lenient)
        {
            if (!Finite3(x, y, z))
            {
                return false;
            }
        }
        else if (!PlausiblePosition(x, y, z))
        {
            return false;
        }

        transform.X = x;
        transform.Y = y;
        transform.Z = z;

        if (view.TryFindLocalRaw(owner, GdbHash.Rotation, 6, out uint rotationHash, out _) &&
            view.TryReadVec3Ref(rotationHash, out float rx, out float ry, out float rz) &&
            Finite3(rx, ry, rz))
        {
            transform.RotX = rx;
            transform.RotY = ry;
            transform.RotZ = rz;
            transform.HasRotation = true;

            // FABLE 3'S Rotation IS A QUATERNION: `sub_82512D00` reads its X, Y, Z and W, and
            // `sub_82B12A60` takes the four as a quaternion while |W| <= 1.003, converting X/Y/Z as
            // Euler angles only beyond it. Fable 2's record has no W.
            if (Refii.Core.Engine_Title.Active == Refii.Core.Engine_Title.Fable3 &&
                view.TryReadVecWRef(rotationHash, out float rw) && MathF.Abs(rw) <= 1.003f)
            {
                transform.RotW = rw;
                transform.RotationIsQuaternion = true;
            }
        }
        else if (view.TryFindLocalRaw(owner, GdbHash.Rotation, (int)GdbFieldType.Float, out uint rawYaw, out _))
        {
            float yaw = BitConverter.Int32BitsToSingle(unchecked((int)rawYaw));
            if (float.IsFinite(yaw))
            {
                transform.RotX = yaw;
                transform.RotY = 0f;
                transform.RotZ = 0f;
                transform.HasRotation = true;
            }
        }

        const uint HashScale = 0xEC462524;
        if (view.TryFindLocalRaw(owner, HashScale, (int)GdbFieldType.Float, out uint rawScale, out _) ||
            view.TryFindLocalRaw(record, HashScale, (int)GdbFieldType.Float, out rawScale, out _))
        {
            float s = BitConverter.Int32BitsToSingle(unchecked((int)rawScale));
            if (float.IsFinite(s) && s > 0.0001f && s <= 100f)
            {
                transform.Scale = s;
            }
        }
        else if (TryReadScaleVec3(view, record, out float vecScale) ||
                 (owner != record && TryReadScaleVec3(view, owner, out vecScale)))
        {
            transform.Scale = vecScale;
        }

        return true;
    }

    private static bool TryIndexedInlineTransform(
        GdbView view, int record, Transform transform)
    {
        if (!view.TryPayloadRange(record, out int start, out int end))
        {
            return false;
        }

        int shim = start >= 4 ? start - 4 : start;
        return TryInlineTransform(view, shim, end, transform);
    }

    private static bool TryInlineTransform(
        GdbView view, int rangeStart, int rangeEnd, Transform transform)
    {
        var candidates = new List<Transform>();

        for (int q = rangeStart + 4; q + 16 <= rangeEnd; q += 4)
        {
            if (!TryReadInlineVec3(view, q, rangeEnd, out float x, out float y, out float z))
            {
                continue;
            }

            if (!PlausiblePosition(x, y, z) || LooksLikeRotationTriplet(x, y, z))
            {
                continue;
            }

            var candidate = new Transform { X = x, Y = y, Z = z };
            candidate.HasRotation = TryFindNearbyInlineRotation(
                view, rangeStart, rangeEnd, q, candidate);

            bool duplicate = false;
            foreach (Transform existing in candidates)
            {
                float dx = existing.X - candidate.X;
                float dy = existing.Y - candidate.Y;
                float dz = existing.Z - candidate.Z;
                if (((dx * dx) + (dy * dy) + (dz * dz)) < 0.01f)
                {
                    duplicate = true;
                    break;
                }
            }

            if (!duplicate)
            {
                candidates.Add(candidate);
            }
        }

        if (candidates.Count == 0)
        {
            return false;
        }

        Transform first = candidates[0];
        transform.X = first.X;
        transform.Y = first.Y;
        transform.Z = first.Z;
        transform.RotX = first.RotX;
        transform.RotY = first.RotY;
        transform.RotZ = first.RotZ;
        transform.HasRotation = first.HasRotation;
        return true;
    }

    private static bool TryFindNearbyInlineRotation(
        GdbView view, int rangeStart, int rangeEnd, int positionOffset, Transform transform)
    {
        int backBegin = positionOffset > rangeStart + 0x60
            ? positionOffset - 0x60
            : rangeStart;

        for (int q = positionOffset; q >= backBegin + 4;)
        {
            q -= 4;
            if (TryReadInlineVec3(view, q, rangeEnd, out float x, out float y, out float z) &&
                LooksLikeRotationTriplet(x, y, z))
            {
                transform.RotX = x;
                transform.RotY = y;
                transform.RotZ = z;
                return true;
            }

            if (q == 0)
            {
                break;
            }
        }

        int forwardEnd = Math.Min(rangeEnd, positionOffset + 0x60);
        for (int q = positionOffset + 4; q + 16 <= forwardEnd; q += 4)
        {
            if (TryReadInlineVec3(view, q, rangeEnd, out float x, out float y, out float z) &&
                LooksLikeRotationTriplet(x, y, z))
            {
                transform.RotX = x;
                transform.RotY = y;
                transform.RotZ = z;
                return true;
            }
        }

        return false;
    }

    private static bool TryReadInlineVec3(
        GdbView view, int at, int rangeEnd, out float x, out float y, out float z)
    {
        x = 0f;
        y = 0f;
        z = 0f;

        if (at + 16 > rangeEnd)
        {
            return false;
        }

        if (view.ReadU32At(at) != GdbHash.InlineVec3SchemaRel)
        {
            return false;
        }

        z = view.ReadF32At(at + 4);
        y = view.ReadF32At(at + 8);
        x = view.ReadF32At(at + 12);
        return Finite3(x, y, z);
    }

    internal readonly record struct PlacementAppearanceInfo(
        List<uint> ModelPathHashes,
        bool HasAnimatedMeshComponent,
        uint SkeletonFileHash,
        uint RetargetSkeletonFileHash);

    /// <summary>
    /// Resolves a record's model path hashes across an ordered list of GDB views (<c>[levelView, ...supplemental]</c>),
    /// walking entity <c>Parent</c> and component <c>Parent</c> chains seamlessly across view boundaries while
    /// honouring <c>RemoveComponent</c> stripping and explicit <c>ModelFile = Null</c> overrides.
    /// </summary>
    public static bool TryLookupModelPathHashes(
        IReadOnlyList<GdbView> views, uint recordHash, out List<uint> hashes, out uint parentHash)
    {
        bool found = TryLookupModelPathHashes(
            views, recordHash, null, out PlacementAppearanceInfo info, out parentHash);
        hashes = info.ModelPathHashes;
        return found;
    }

    /// <summary>Multi-view <see cref="TryLookupModelPathHashes(GdbView, uint, IReadOnlyCollection{uint}?, out PlacementAppearanceInfo, out uint)"/>.</summary>
    internal static bool TryLookupModelPathHashes(
        IReadOnlyList<GdbView> views,
        uint recordHash,
        IReadOnlyCollection<uint>? strippedComponents,
        out PlacementAppearanceInfo info,
        out uint parentHash)
    {
        info = new PlacementAppearanceInfo(new List<uint>(), false, 0, 0);
        parentHash = 0;

        if (views.Count == 0 || recordHash == 0)
        {
            return false;
        }

        var hashes = new List<uint>();
        var strippedSlots = strippedComponents is { Count: > 0 }
            ? new HashSet<uint>(strippedComponents)
            : new HashSet<uint>();
        bool hasAnimatedMesh = false;
        uint skeletonHash = 0;
        uint retargetHash = 0;
        bool blockedStaticMesh = false;
        bool blockedModelFile = false;

        for (int startViewIdx = 0; startViewIdx < views.Count; startViewIdx++)
        {
            GdbView rootView = views[startViewIdx];
            if (!rootView.TryLookup(recordHash, out int rootRecord))
            {
                continue;
            }

            var seen = new HashSet<uint>();
            uint currentHash = recordHash;
            for (int depth = 0; depth < 64; depth++)
            {
                GdbView view;
                int current;
                if (depth == 0)
                {
                    view = rootView;
                    current = rootRecord;
                    seen.Add(currentHash);
                }
                else if (!seen.Add(currentHash) || !TryFindRecordInViews(views, currentHash, out view, out current))
                {
                    break;
                }

                if (startViewIdx == 0 && depth == 0 &&
                    view.TryFindLocalRaw(current, GdbView.HashParent, 6, out uint directParent, out _))
                {
                    parentHash = directParent;
                }

                foreach (GdbField field in view.Fields(current))
                {
                    if ((field.Hash == 0x9B41D00A || field.Hash == 0xAD0D6E07) && field.Raw != 0)
                    {
                        strippedSlots.Add(field.Raw);
                    }
                }

                if (skeletonHash == 0 && TryReadModelPathHashOrRefLocal(view, current, GdbHash.SkeletonFile, out uint recSkel))
                {
                    skeletonHash = recSkel;
                }

                if (retargetHash == 0 && TryReadModelPathHashOrRefLocal(view, current, GdbHash.RetargetSkeletonFile, out uint recRetarget))
                {
                    retargetHash = recRetarget;
                }

                if (!strippedSlots.Contains(GdbHash.GraphicAppearanceAnimatedMeshComponent) &&
                    view.TryFindLocalRaw(current, GdbHash.GraphicAppearanceAnimatedMeshComponent, 6, out uint animCompRaw, out _) &&
                    animCompRaw != 0)
                {
                    int before = hashes.Count;
                    CollectModelFileFieldsAndParentsMulti(views, animCompRaw, hashes, out _);
                    uint compSkel = 0;
                    uint compRetarget = 0;
                    if (skeletonHash == 0 && TryReadInheritedHashMulti(views, animCompRaw, GdbHash.SkeletonFile, out compSkel))
                    {
                        skeletonHash = compSkel;
                    }
                    if (retargetHash == 0 && TryReadInheritedHashMulti(views, animCompRaw, GdbHash.RetargetSkeletonFile, out compRetarget))
                    {
                        retargetHash = compRetarget;
                    }
                    if (hashes.Count != before || compSkel != 0 || compRetarget != 0)
                    {
                        hasAnimatedMesh = true;
                    }
                }

                if (hashes.Count == 0 && !blockedStaticMesh &&
                    !strippedSlots.Contains(GdbHash.StaticMeshComponent) &&
                    view.TryFindLocalRaw(current, GdbHash.StaticMeshComponent, 6, out uint staticCompRaw, out _) &&
                    staticCompRaw != 0)
                {
                    CollectModelFileFieldsAndParentsMulti(views, staticCompRaw, hashes, out bool explicitNull);
                    if (explicitNull)
                    {
                        blockedStaticMesh = true;
                    }
                }

                if (hashes.Count == 0 &&
                    !strippedSlots.Contains(GdbHash.StaticMultipleMeshComponent) &&
                    view.TryFindLocalRaw(current, GdbHash.StaticMultipleMeshComponent, 6, out uint multiCompRaw, out _) &&
                    multiCompRaw != 0)
                {
                    CollectStaticMultipleComponentModelPathHashesMulti(views, multiCompRaw, hashes);
                }

                if (hashes.Count == 0 && !blockedModelFile)
                {
                    int before = hashes.Count;
                    bool hasDirectField = HasAnyModelFileField(view, current);
                    CollectModelFileFields(view, current, hashes);
                    if (hasDirectField && hashes.Count == before)
                    {
                        blockedModelFile = true;
                    }
                }

                if (!strippedSlots.Contains(GdbHash.GraphicAppearancePortalComponent) &&
                    view.TryFindLocalRaw(current, GdbHash.GraphicAppearancePortalComponent, 6, out uint portalCompRaw, out _) &&
                    portalCompRaw != 0)
                {
                    CollectModelFileFieldsAndParentsMulti(views, portalCompRaw, hashes, out _);
                }

                if (hashes.Count > 0)
                {
                    break;
                }

                if (!view.TryFindLocalRaw(current, GdbView.HashParent, 6, out uint nextParent, out _) || nextParent == 0)
                {
                    break;
                }

                currentHash = nextParent;
            }

            if (hashes.Count > 0)
            {
                break;
            }
        }

        info = new PlacementAppearanceInfo(hashes, hasAnimatedMesh, skeletonHash, retargetHash);
        return hashes.Count != 0;
    }

    private static bool TryFindRecordInViews(
        IReadOnlyList<GdbView> views, uint hash, out GdbView foundView, out int foundRecord)
    {
        if (hash != 0 && hash != GdbHash.Null)
        {
            for (int i = 0; i < views.Count; i++)
            {
                GdbView candidate = views[i];
                if (candidate.TryLookup(hash, out foundRecord))
                {
                    foundView = candidate;
                    return true;
                }
            }
        }

        foundView = null!;
        foundRecord = -1;
        return false;
    }

    private static bool TryReadModelPathHashOrRefLocal(
        GdbView view, int record, uint fieldHash, out uint hash)
    {
        hash = 0;
        if (!view.TryFindLocalRaw(record, fieldHash, -1, out uint raw, out GdbFieldType type))
        {
            return false;
        }

        if (type is not (GdbFieldType.Float or GdbFieldType.String or GdbFieldType.Reference))
        {
            return false;
        }

        hash = raw;
        return hash != 0 && hash != GdbHash.Null;
    }

    private static bool HasAnyModelFileField(GdbView view, int record) =>
        view.TryFindLocalRaw(record, GdbHash.ModelFile, -1, out _, out _) ||
        view.TryFindLocalRaw(record, GdbHash.ModelFile1, -1, out _, out _) ||
        view.TryFindLocalRaw(record, GdbHash.ModelFile2, -1, out _, out _);

    private static bool TryFindFieldOwnerMulti(
        IReadOnlyList<GdbView> views, uint startHash, uint fieldHash, int expectedType,
        out uint raw, out GdbFieldType type)
    {
        var seen = new HashSet<uint>();
        uint currentHash = startHash;
        for (int depth = 0; depth < 64; depth++)
        {
            if (!seen.Add(currentHash) || !TryFindRecordInViews(views, currentHash, out GdbView v, out int rec))
            {
                break;
            }

            if (v.TryFindLocalRaw(rec, fieldHash, expectedType, out raw, out type))
            {
                return true;
            }

            if (!v.TryFindLocalRaw(rec, GdbView.HashParent, 6, out uint nextParent, out _) || nextParent == 0)
            {
                break;
            }

            currentHash = nextParent;
        }

        raw = 0;
        type = default;
        return false;
    }

    private static bool TryReadInheritedHashMulti(
        IReadOnlyList<GdbView> views, uint startHash, uint fieldHash, out uint hash)
    {
        hash = 0;
        if (!TryFindFieldOwnerMulti(views, startHash, fieldHash, -1, out uint raw, out GdbFieldType type))
        {
            return false;
        }

        if (type is not (GdbFieldType.Float or GdbFieldType.String or GdbFieldType.Reference))
        {
            return false;
        }

        hash = raw;
        return hash != 0 && hash != GdbHash.Null;
    }

    private static void CollectModelFileFieldsAndParentsMulti(
        IReadOnlyList<GdbView> views, uint startHash, List<uint> hashes, out bool explicitNull)
    {
        explicitNull = false;
        var seen = new HashSet<uint>();
        uint currentHash = startHash;

        for (int depth = 0; depth < 64; depth++)
        {
            if (!seen.Add(currentHash) || !TryFindRecordInViews(views, currentHash, out GdbView v, out int rec))
            {
                return;
            }

            int before = hashes.Count;
            bool hasModelFileField = HasAnyModelFileField(v, rec);
            CollectModelFileFields(v, rec, hashes);
            if (hasModelFileField || hashes.Count != before)
            {
                if (hashes.Count == before)
                {
                    explicitNull = true;
                }
                return;
            }

            if (!v.TryFindLocalRaw(rec, GdbView.HashParent, 6, out uint nextParent, out _) || nextParent == 0)
            {
                return;
            }

            currentHash = nextParent;
        }
    }

    private static void CollectStaticMultipleComponentModelPathHashesMulti(
        IReadOnlyList<GdbView> views, uint componentHash, List<uint> hashes)
    {
        if (!TryFindFieldOwnerMulti(
                views, componentHash, GdbHash.StaticMultipleModelList, 6,
                out uint listRaw, out _) ||
            !TryFindRecordInViews(views, listRaw, out GdbView listView, out int listRecord))
        {
            return;
        }

        void CollectSlot(uint slotHash, bool fallback)
        {
            foreach (GdbField field in listView.Fields(listRecord))
            {
                bool match = fallback
                    ? (field.Hash != GdbView.HashParent && field.Type == GdbFieldType.Reference && field.Raw != 0)
                    : (field.Hash == slotHash && field.Type == GdbFieldType.Reference && field.Raw != 0);
                if (!match)
                {
                    continue;
                }

                CollectModelFileFieldsAndParentsMulti(views, field.Raw, hashes, out _);
                if (TryFindFieldOwnerMulti(views, field.Raw, GdbHash.StaticMultipleModelFile, -1, out uint meshRaw, out GdbFieldType meshType) &&
                    meshRaw != 0)
                {
                    if (meshType == GdbFieldType.Reference)
                    {
                        CollectModelFileFieldsAndParentsMulti(views, meshRaw, hashes, out _);
                        AppendUnique(hashes, meshRaw);
                    }
                    else if (meshType is GdbFieldType.Float or GdbFieldType.String)
                    {
                        AppendUnique(hashes, meshRaw);
                    }
                }
            }
        }

        CollectSlot(GdbHash.StaticMultipleModelSlotA, fallback: false);
        CollectSlot(GdbHash.StaticMultipleModelSlotD, fallback: false);
        CollectSlot(0u, fallback: true);
    }

    public static bool TryLookupModelPathHashes(
        GdbView view, uint recordHash, out List<uint> hashes, out uint parentHash)
    {
        bool found = TryLookupModelPathHashes(view, recordHash, null, out PlacementAppearanceInfo info, out parentHash);
        hashes = info.ModelPathHashes;
        return found;
    }

    /// <summary>Carry a level's stripped components and animated/skeletal metadata into a supplemental database.</summary>
    internal static bool TryLookupModelPathHashes(
        GdbView view,
        uint recordHash,
        IReadOnlyCollection<uint>? strippedComponents,
        out PlacementAppearanceInfo info,
        out uint parentHash)
    {
        info = new PlacementAppearanceInfo(new List<uint>(), false, 0, 0);
        parentHash = 0;

        if (recordHash == 0 || !view.TryLookup(recordHash, out int record))
        {
            return false;
        }

        if (view.TryFindLocalRaw(record, GdbView.HashParent, 6, out uint parent, out _))
        {
            parentHash = parent;
        }

        info = CollectPlacementAppearance(view, record, strippedComponents, out HashSet<uint>? recordStripped);
        if (info.ModelPathHashes.Count == 0 && parentHash != 0 &&
            view.TryLookup(parentHash, out int parentRecord))
        {
            PlacementAppearanceInfo parentInfo = CollectPlacementAppearance(
                view, parentRecord, recordStripped ?? strippedComponents, out _);
            info = MergeAppearance(info, parentInfo);
        }

        return info.ModelPathHashes.Count != 0;
    }

    public static List<uint> CollectModelPathHashes(GdbView view, int record) =>
        CollectModelPathHashes(view, record, null, out _, out _, out _, out _);

    private static PlacementAppearanceInfo CollectPlacementAppearance(
        GdbView view,
        int record,
        IReadOnlyCollection<uint>? extraStrippedComponents,
        out HashSet<uint>? encounteredStripped)
    {
        List<uint> hashes = CollectModelPathHashes(
            view, record, extraStrippedComponents,
            out encounteredStripped, out bool hasAnimatedMesh, out uint compSkeleton, out uint compRetarget);
        uint skeleton = TryReadInheritedHash(view, record, GdbHash.SkeletonFile, out uint recSkeleton)
            ? recSkeleton
            : compSkeleton;
        uint retarget = TryReadInheritedHash(view, record, GdbHash.RetargetSkeletonFile, out uint recRetarget)
            ? recRetarget
            : compRetarget;
        return new PlacementAppearanceInfo(hashes, hasAnimatedMesh, skeleton, retarget);
    }

    private static PlacementAppearanceInfo MergeAppearance(
        PlacementAppearanceInfo primary, PlacementAppearanceInfo fallback) =>
        new(
            primary.ModelPathHashes.Count != 0 ? primary.ModelPathHashes : fallback.ModelPathHashes,
            primary.HasAnimatedMeshComponent || fallback.HasAnimatedMeshComponent,
            primary.SkeletonFileHash != 0 ? primary.SkeletonFileHash : fallback.SkeletonFileHash,
            primary.RetargetSkeletonFileHash != 0 ? primary.RetargetSkeletonFileHash : fallback.RetargetSkeletonFileHash);

    private static List<uint> CollectModelPathHashes(
        GdbView view,
        int record,
        IReadOnlyCollection<uint>? extraStrippedComponents,
        out HashSet<uint>? encounteredStripped,
        out bool hasAnimatedMeshComponent,
        out uint animatedSkeletonHash,
        out uint animatedRetargetHash)
    {
        var hashes = new List<uint>();
        var seen = new HashSet<int>();
        var strippedSlots = extraStrippedComponents is { Count: > 0 }
            ? new HashSet<uint>(extraStrippedComponents)
            : new HashSet<uint>();
        hasAnimatedMeshComponent = false;
        animatedSkeletonHash = 0;
        animatedRetargetHash = 0;

        int current = record;

        for (int depth = 0; depth < 64; depth++)
        {
            if (!seen.Add(current))
            {
                break;
            }

            // Track any components stripped by this node or its descendants
            foreach (GdbField field in view.Fields(current))
            {
                if ((field.Hash == 0x9B41D00A || field.Hash == 0xAD0D6E07) && field.Raw != 0)
                {
                    strippedSlots.Add(field.Raw);
                }
            }

            // Check if current record declares an appearance component directly:
            // 1. Animated mesh component
            if (!strippedSlots.Contains(GdbHash.GraphicAppearanceAnimatedMeshComponent) &&
                CollectAnimatedMeshModelPathHashes(
                    view, current, hashes, out uint compSkel, out uint compRetarget))
            {
                hasAnimatedMeshComponent = true;
                if (animatedSkeletonHash == 0) animatedSkeletonHash = compSkel;
                if (animatedRetargetHash == 0) animatedRetargetHash = compRetarget;
            }

            // 2. Static mesh component
            if (hashes.Count == 0 && !strippedSlots.Contains(GdbHash.StaticMeshComponent))
            {
                CollectStaticMeshModelPathHashes(view, current, hashes);
            }

            // 3. Static multiple mesh component
            if (hashes.Count == 0 && !strippedSlots.Contains(GdbHash.StaticMultipleMeshComponent))
            {
                CollectStaticMultipleModelPathHashes(view, current, hashes);
            }

            // 4. Direct ModelFile on the record itself
            if (hashes.Count == 0)
            {
                CollectModelFileFields(view, current, hashes);
            }

            // 5. Portal appearance component (Fable 3: mounts alongside or instead of StaticMeshComponent)
            if (!strippedSlots.Contains(GdbHash.GraphicAppearancePortalComponent))
            {
                CollectPortalModelPathHashes(view, current, hashes);
            }

            // Once a record provides an appearance that resolves models, we stop!
            // Descendants override ancestral appearances.
            if (hashes.Count > 0)
            {
                break;
            }

            if (!view.TryFindLocalRaw(current, GdbView.HashParent, 6, out uint parent, out _) ||
                parent == 0 || !view.TryLookup(parent, out int parentRecord))
            {
                break;
            }

            current = parentRecord;
        }

        encounteredStripped = strippedSlots.Count > 0 ? strippedSlots : null;
        return hashes;
    }

    /// <summary>
    /// Does this record, or any ancestor, STATE an appearance component at all?
    ///
    /// THE DENOMINATOR FOR "no model hash", which conflated two different facts and so could
    /// not be acted on. A placement with no `ModelFile` is either a trigger, a marker, a sound
    /// emitter or a region volume — content that was never going to draw and whose absence is
    /// correct — or an entity that DOES declare a mesh component whose hash the walk above
    /// failed to reach, which is our defect and a genuinely missing model. Ravenscar reported
    /// 462 of them as one number, so there was no way to tell how many were real.
    ///
    /// The test is the presence of the FIELD, not of anything it resolves to: the four
    /// collectors each begin by looking one of these up, so a record carrying none of them
    /// gives them nothing to do and its empty result is the honest answer rather than a
    /// dead end. Run only when the collection came back empty, so the common path is unchanged.
    /// </summary>
    public static bool StatesAppearanceComponent(
        GdbView view, int record, IReadOnlyCollection<uint>? extraStrippedComponents = null)
    {
        var seen = new HashSet<int>();
        var strippedSlots = extraStrippedComponents is { Count: > 0 }
            ? new HashSet<uint>(extraStrippedComponents)
            : new HashSet<uint>();
        int current = record;

        for (int depth = 0; depth < 64; depth++)
        {
            if (!seen.Add(current))
            {
                return false;
            }

            foreach (GdbField field in view.Fields(current))
            {
                if ((field.Hash == 0x9B41D00A || field.Hash == 0xAD0D6E07) && field.Raw != 0)
                {
                    strippedSlots.Add(field.Raw);
                }
            }

            if ((!strippedSlots.Contains(GdbHash.StaticMeshComponent) &&
                    view.TryFindLocalRaw(current, GdbHash.StaticMeshComponent, 6, out _, out _)) ||
                (!strippedSlots.Contains(GdbHash.GraphicAppearanceAnimatedMeshComponent) &&
                    view.TryFindLocalRaw(current, GdbHash.GraphicAppearanceAnimatedMeshComponent, 6, out _, out _)) ||
                (!strippedSlots.Contains(GdbHash.StaticMultipleMeshComponent) &&
                    view.TryFindLocalRaw(current, GdbHash.StaticMultipleMeshComponent, 6, out _, out _)) ||
                (!strippedSlots.Contains(GdbHash.GraphicAppearancePortalComponent) &&
                    view.TryFindLocalRaw(current, GdbHash.GraphicAppearancePortalComponent, 6, out _, out _)) ||
                (!strippedSlots.Contains(GdbHash.GraphicAppearanceComponent) &&
                    view.TryFindLocalRaw(current, GdbHash.GraphicAppearanceComponent, 6, out _, out _)))
            {
                return true;
            }

            if (!view.TryFindLocalRaw(current, GdbView.HashParent, 6, out uint parent, out _) ||
                parent == 0 || !view.TryLookup(parent, out int parentRecord))
            {
                return false;
            }

            current = parentRecord;
        }

        return false;
    }

    private static void AppendUnique(List<uint> hashes, uint hash)
    {
        if (hash == 0 || hash == GdbHash.Null || hashes.Contains(hash))
        {
            return;
        }

        hashes.Add(hash);
    }

    private static bool TryReadModelPathHashField(
        GdbView view, int record, uint fieldHash, out uint hash)
    {
        hash = 0;
        if (!view.TryFindLocalRaw(record, fieldHash, -1, out uint raw, out GdbFieldType type))
        {
            return false;
        }

        if (type is not (GdbFieldType.String or GdbFieldType.Float))
        {
            return false;
        }

        hash = raw;
        return hash != 0 && hash != GdbHash.Null;
    }

    private static bool TryReadInheritedHash(
        GdbView view, int record, uint fieldHash, out uint hash)
    {
        hash = 0;
        if (!view.TryFindFieldOwner(record, fieldHash, -1, out GdbField field, out _))
        {
            return false;
        }

        if (field.Type is not (GdbFieldType.Float or GdbFieldType.String or GdbFieldType.Reference))
        {
            return false;
        }

        hash = field.Raw;
        return hash != 0 && hash != GdbHash.Null;
    }

    private static void CollectModelFileFields(GdbView view, int record, List<uint> hashes)
    {
        if (TryReadModelPathHashField(view, record, GdbHash.ModelFile, out uint a))
        {
            AppendUnique(hashes, a);
        }

        if (TryReadModelPathHashField(view, record, GdbHash.ModelFile1, out uint b))
        {
            AppendUnique(hashes, b);
        }

        if (TryReadModelPathHashField(view, record, GdbHash.ModelFile2, out uint c))
        {
            AppendUnique(hashes, c);
        }
    }

    private static void CollectModelFileFieldsAndParents(
        GdbView view, int record, List<uint> hashes)
    {
        var seen = new HashSet<int>();
        int current = record;

        for (int depth = 0; depth < 64; depth++)
        {
            if (!seen.Add(current))
            {
                return;
            }

            int before = hashes.Count;
            bool hasModelFileField =
                view.TryFindLocalRaw(current, GdbHash.ModelFile, -1, out _, out _) ||
                view.TryFindLocalRaw(current, GdbHash.ModelFile1, -1, out _, out _) ||
                view.TryFindLocalRaw(current, GdbHash.ModelFile2, -1, out _, out _);

            CollectModelFileFields(view, current, hashes);
            if (hasModelFileField || hashes.Count != before)
            {
                return;
            }

            if (!view.TryFindLocalRaw(current, GdbView.HashParent, 6, out uint parent, out _) ||
                parent == 0 || !view.TryLookup(parent, out int parentRecord))
            {
                return;
            }

            current = parentRecord;
        }
    }

    private static void CollectMeshRecordModelPathHashes(
        GdbView view, int meshRecord, List<uint> hashes)
    {
        CollectModelFileFieldsAndParents(view, meshRecord, hashes);

        if (!view.TryFindFieldOwner(
                meshRecord, GdbHash.StaticMultipleModelFile, -1,
                out GdbField mesh, out _))
        {
            return;
        }

        if (mesh.Raw == 0)
        {
            return;
        }

        if (mesh.Type == GdbFieldType.Reference)
        {
            if (view.TryLookup(mesh.Raw, out int modelRecord))
            {
                CollectModelFileFieldsAndParents(view, modelRecord, hashes);
            }

            AppendUnique(hashes, mesh.Raw);
        }
        else if (mesh.Type is GdbFieldType.Float or GdbFieldType.String)
        {
            AppendUnique(hashes, mesh.Raw);
        }
    }

    private static void CollectStaticMultipleSlotModelPathHashes(
        GdbView view, int listRecord, uint slotHash, List<uint> hashes)
    {
        foreach (GdbField field in view.Fields(listRecord))
        {
            if (field.Hash != slotHash || field.Type != GdbFieldType.Reference ||
                field.Raw == 0)
            {
                continue;
            }

            if (view.TryLookup(field.Raw, out int itemRecord))
            {
                CollectMeshRecordModelPathHashes(view, itemRecord, hashes);
            }
        }
    }

    private static void CollectStaticMultipleFallbackModelPathHashes(
        GdbView view, int listRecord, List<uint> hashes)
    {
        foreach (GdbField field in view.Fields(listRecord))
        {
            if (field.Hash == GdbView.HashParent ||
                field.Type != GdbFieldType.Reference || field.Raw == 0)
            {
                continue;
            }

            if (view.TryLookup(field.Raw, out int itemRecord))
            {
                CollectMeshRecordModelPathHashes(view, itemRecord, hashes);
            }
        }
    }

    private static void CollectStaticMeshModelPathHashes(
        GdbView view, int record, List<uint> hashes)
    {
        if (!view.TryFindLocalRaw(
                record, GdbHash.StaticMeshComponent, 6, out uint modelRaw, out _) ||
            !view.TryLookup(modelRaw, out int modelRecord))
        {
            return;
        }

        CollectModelFileFieldsAndParents(view, modelRecord, hashes);
    }

    private static void CollectPortalModelPathHashes(
        GdbView view, int record, List<uint> hashes)
    {
        if (!view.TryFindLocalRaw(
                record, GdbHash.GraphicAppearancePortalComponent, 6, out uint portalRaw, out _) ||
            !view.TryLookup(portalRaw, out int portalRecord))
        {
            return;
        }

        CollectModelFileFieldsAndParents(view, portalRecord, hashes);
    }

    private static bool TryReadScaleVec3(GdbView view, int record, out float scale)
    {
        scale = 1f;
        if (!view.TryFindFieldOwner(record, GdbHash.Scale, 6, out GdbField scaleField, out _) ||
            !view.TryReadVec3Ref(scaleField.Raw, out float sx, out _, out _) ||
            !float.IsFinite(sx) || sx <= 0.0001f || sx > 100f)
        {
            return false;
        }

        scale = sx;
        return true;
    }

    private static bool TryReadPhysicsScaledComponentScale(GdbView view, int record, out float scale)
    {
        scale = 1f;
        if (!view.TryFindFieldOwner(
                record, GdbHash.PhysicsSimpleScaledComponent, 6, out GdbField componentField, out _) ||
            !view.TryLookup(componentField.Raw, out int componentRecord))
        {
            return false;
        }

        return TryReadScaleVec3(view, componentRecord, out scale);
    }

    private static readonly uint UseDisplacementHash = Refii.Core.Engine_GameHash.Fnv1("UseDisplacement");
    private static readonly uint InteriorHash = Refii.Core.Engine_GameHash.Fnv1("Interior");

    /// <summary>
    /// Collects every model path hash referenced by interior mesh items inside a placement's
    /// <c>StaticMultipleMeshComponent</c> (items whose inherited <c>Interior</c> bool is true).
    /// </summary>
    public static void CollectInteriorModelPathHashes(
        GdbView view, uint recordHash, HashSet<uint> into)
    {
        if (!view.TryLookup(recordHash, out int record) ||
            !view.TryFindFieldOwner(
                record, GdbHash.StaticMultipleMeshComponent, 6,
                out GdbField component, out _) ||
            !view.TryLookup(component.Raw, out int componentRecord) ||
            !view.TryFindFieldOwner(
                componentRecord, GdbHash.StaticMultipleModelList, 6,
                out GdbField list, out _) ||
            !view.TryLookup(list.Raw, out int listRecord))
        {
            return;
        }

        var itemHashes = new List<uint>();
        var visitedItems = new HashSet<int>();
        foreach (GdbField field in view.Fields(listRecord))
        {
            if (field.Hash == GdbView.HashParent ||
                field.Type != GdbFieldType.Reference || field.Raw == 0 ||
                !view.TryLookup(field.Raw, out int itemRecord) ||
                !visitedItems.Add(itemRecord))
            {
                continue;
            }

            bool? isInterior = null;
            VisitRecordAndParents(view, itemRecord, r =>
            {
                if (isInterior is null &&
                    view.TryFindLocalRaw(r, InteriorHash, (int)GdbFieldType.Bool, out uint raw, out _))
                {
                    isInterior = raw != 0;
                }
            });
            if (isInterior != true)
            {
                continue;
            }

            itemHashes.Clear();
            CollectMeshRecordModelPathHashes(view, itemRecord, itemHashes);
            for (int i = 0; i < itemHashes.Count; i++)
            {
                into.Add(itemHashes[i]);
            }
        }
    }

    /// <summary>
    /// Whether a placement's static-mesh component states UseDisplacement (inherited): the guest
    /// then makes its mesh a displacement mesh (`sub_822370A8` 0x8223722C ORs 0x800), drawn only
    /// into the displacement target. Within <paramref name="view"/>.
    /// </summary>
    public static bool UsesDisplacement(GdbView view, uint recordHash)
    {
        if (!view.TryLookup(recordHash, out int record) ||
            !view.TryFindFieldOwner(record, GdbHash.StaticMeshComponent, 6, out GdbField component, out _) ||
            !view.TryLookup(component.Raw, out int componentRecord))
        {
            return false;
        }
        bool? stated = null;
        VisitRecordAndParents(view, componentRecord, r =>
        {
            if (stated is null && view.TryFindLocalRaw(r, UseDisplacementHash, (int)GdbFieldType.Bool, out uint raw, out _))
            {
                stated = raw != 0;
            }
        });
        return stated == true;
    }

    private static void VisitRecordAndParents(GdbView view, int record, Action<int> visit)
    {
        var seen = new HashSet<int>();
        int current = record;

        for (int depth = 0; depth < 64; depth++)
        {
            if (!seen.Add(current))
            {
                return;
            }

            visit(current);

            if (!view.TryFindLocalRaw(current, GdbView.HashParent, 6, out uint parent, out _) ||
                parent == 0 || !view.TryLookup(parent, out int parentRecord))
            {
                return;
            }

            current = parentRecord;
        }
    }

    private static bool CollectAnimatedMeshModelPathHashes(
        GdbView view, int record, List<uint> hashes, out uint skeletonHash, out uint retargetHash)
    {
        skeletonHash = 0;
        retargetHash = 0;
        if (!view.TryFindLocalRaw(
                record, GdbHash.GraphicAppearanceAnimatedMeshComponent, 6,
                out uint modelRaw, out _) ||
            !view.TryLookup(modelRaw, out int modelRecord))
        {
            return false;
        }

        int before = hashes.Count;
        CollectModelFileFieldsAndParents(view, modelRecord, hashes);
        TryReadInheritedHash(view, modelRecord, GdbHash.SkeletonFile, out skeletonHash);
        TryReadInheritedHash(view, modelRecord, GdbHash.RetargetSkeletonFile, out retargetHash);
        return hashes.Count != before || skeletonHash != 0 || retargetHash != 0;
    }

    private static void CollectStaticMultipleComponentModelPathHashes(
        GdbView view, int componentRecord, List<uint> hashes)
    {
        if (!view.TryFindFieldOwner(
                componentRecord, GdbHash.StaticMultipleModelList, 6,
                out GdbField list, out _) ||
            !view.TryLookup(list.Raw, out int listRecord))
        {
            return;
        }

        CollectStaticMultipleSlotModelPathHashes(
            view, listRecord, GdbHash.StaticMultipleModelSlotA, hashes);
        CollectStaticMultipleSlotModelPathHashes(
            view, listRecord, GdbHash.StaticMultipleModelSlotD, hashes);
        CollectStaticMultipleFallbackModelPathHashes(view, listRecord, hashes);
    }

    private static void CollectStaticMultipleModelPathHashes(
        GdbView view, int record, List<uint> hashes)
    {
        if (!view.TryFindLocalRaw(
                record, GdbHash.StaticMultipleMeshComponent, 6,
                out uint componentRaw, out _) ||
            !view.TryLookup(componentRaw, out int componentRecord))
        {
            return;
        }

        CollectStaticMultipleComponentModelPathHashes(view, componentRecord, hashes);
    }

    public static bool Finite3(float x, float y, float z) =>
        float.IsFinite(x) && float.IsFinite(y) && float.IsFinite(z);

    public static bool PlausiblePosition(float x, float y, float z) =>
        Finite3(x, y, z) &&
        x >= -2048f && x <= 2048f &&
        y >= -2048f && y <= 2048f &&
        z >= -512f && z <= 1024f &&
        (MathF.Abs(x) + MathF.Abs(y) + MathF.Abs(z)) > 1f;

    public static bool LooksLikeRotationTriplet(float x, float y, float z)
    {
        if (!Finite3(x, y, z))
        {
            return false;
        }

        if (MathF.Abs(x) > Pi + 0.25f ||
            MathF.Abs(y) > Pi + 0.25f ||
            MathF.Abs(z) > Pi + 0.25f)
        {
            return false;
        }

        if ((MathF.Abs(x) + MathF.Abs(y) + MathF.Abs(z)) < 1.0e-5f)
        {
            return true;
        }

        return (MathF.Abs(y) < 0.02f && MathF.Abs(z) < 0.02f) ||
               (MathF.Abs(y + Pi) < 0.02f && MathF.Abs(z + Pi) < 0.02f) ||
               (MathF.Abs(y - Pi) < 0.02f && MathF.Abs(z - Pi) < 0.02f);
    }
}
