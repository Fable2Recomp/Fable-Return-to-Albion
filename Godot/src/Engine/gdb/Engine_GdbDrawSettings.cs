using System;
using System.Collections.Generic;

namespace Refii.Gdb;

/// <summary>
/// What an entity definition states about drawing its static mesh, as the guest reads it.
/// </summary>
/// <remarks>
/// The distances are properties of the definition's GraphicAppearanceComponent record, read by
/// `sub_82572438` into the drawable's ten-float block: MaxDrawDistance (times a class multiplier
/// that is 1.0 for every class), DrawDistanceFadeRangeFactor, BillboardDistance, LodDistance,
/// FadeInDistance, FadeInRangeFactor. The guest clamps a non-positive MaxDrawDistance to 0 and
/// BillboardDistance to at most MaxDrawDistance. A property the record chain does not carry
/// reads 0 (`sub_82196B80` answers 0.0 for an absent property). The LOD and shadow models are
/// the StaticMeshComponent's LodModel and ShadowModel (`sub_828E7798`), as model path hashes.
/// </remarks>
public readonly record struct GdbDrawSettings(
    float MaxDrawDistance,
    float FadeRangeFactor,
    float LodDistance,
    float BillboardDistance,
    float FadeInDistance,
    float FadeInRangeFactor,
    uint LodModelHash,
    uint ShadowModelHash,
    bool HasMaxDrawDistance = false);

public static class Engine_GdbDrawSettings
{
    public const uint MaxDrawDistance = 0x171E1806;
    public const uint DrawDistanceFadeRangeFactor = 0x5DC9317E;
    public const uint LodDistance = 0x5B077413;
    public const uint BillboardDistance = 0xBFFC8DDB;
    public const uint FadeInDistance = 0x74D853D3;
    public const uint FadeInRangeFactor = 0x5EAEA400;
    public const uint LodModel = 0x43E4F945;
    public const uint ShadowModel = 0xAA3B436C;

    private const int MaxParentHops = 64;

    /// <summary>
    /// The settings of the record <paramref name="recordHash"/> names (a placement or a
    /// definition), through its parents. False when no record in the chain carries a
    /// GraphicAppearanceComponent, which is not a statement of 0 but of no appearance here.
    /// </summary>
    public static bool TryRead(GdbView view, uint recordHash, out GdbDrawSettings settings)
    {
        settings = default;
        if (recordHash == 0 || recordHash == GdbHash.Null || !view.TryLookup(recordHash, out int record))
        {
            return false;
        }

        int appearance = -1;
        Walk(view, record, r =>
        {
            if (appearance < 0 &&
                view.TryFindLocalRaw(r, GdbHash.GraphicAppearanceComponent, 6, out uint reference, out _) &&
                view.TryLookup(reference, out int appearanceRecord))
            {
                appearance = appearanceRecord;
            }
        });
        if (appearance < 0)
        {
            return false;
        }

        bool hasMaxDraw = TryFloat(view, appearance, MaxDrawDistance, out float maxDraw);
        float billboard = Float(view, appearance, BillboardDistance);
        if (maxDraw <= 0f)
        {
            maxDraw = 0f;
        }

        if (maxDraw < billboard)
        {
            billboard = maxDraw;
        }

        uint lodModel = 0;
        uint shadowModel = 0;
        Walk(view, appearance, r =>
        {
            if (!view.TryFindLocalRaw(r, GdbHash.StaticMeshComponent, 6, out uint reference, out _) ||
                !view.TryLookup(reference, out int mesh))
            {
                return;
            }

            if (lodModel == 0)
            {
                lodModel = PathHash(view, mesh, LodModel);
            }

            if (shadowModel == 0)
            {
                shadowModel = PathHash(view, mesh, ShadowModel);
            }
        });

        settings = new GdbDrawSettings(
            maxDraw,
            Float(view, appearance, DrawDistanceFadeRangeFactor),
            Float(view, appearance, LodDistance),
            billboard,
            Float(view, appearance, FadeInDistance),
            Float(view, appearance, FadeInRangeFactor),
            lodModel,
            shadowModel,
            hasMaxDraw);
        return true;
    }

    /// <summary>
    /// Cross-view version of <see cref="TryRead(GdbView, uint, out GdbDrawSettings)"/> that walks
    /// parent references across <paramref name="views"/> (level GDB followed by supplemental GDBs
    /// such as <c>globals.gdb</c>). Distinguishes an explicit <c>MaxDrawDistance = 0</c> from an
    /// absent property via <see cref="GdbDrawSettings.HasMaxDrawDistance"/>.
    /// </summary>
    public static bool TryRead(IReadOnlyList<GdbView> views, uint recordHash, out GdbDrawSettings settings)
    {
        settings = default;
        if (views is null || views.Count == 0 || recordHash == 0 || recordHash == GdbHash.Null)
        {
            return false;
        }

        uint appearanceHash = 0;
        Walk(views, recordHash, (v, r) =>
        {
            if (appearanceHash == 0 &&
                v.TryFindLocalRaw(r, GdbHash.GraphicAppearanceComponent, (int)GdbFieldType.Reference, out uint reference, out _) &&
                reference != 0 && reference != GdbHash.Null)
            {
                appearanceHash = reference;
            }
        });
        if (appearanceHash == 0)
        {
            return false;
        }

        bool hasMaxDraw = TryFloat(views, appearanceHash, MaxDrawDistance, out float maxDraw);
        float billboard = TryFloat(views, appearanceHash, BillboardDistance, out float rawBillboard) ? rawBillboard : 0f;
        if (maxDraw <= 0f)
        {
            maxDraw = 0f;
        }

        if (maxDraw < billboard)
        {
            billboard = maxDraw;
        }

        uint lodModel = 0;
        uint shadowModel = 0;
        Walk(views, appearanceHash, (v, r) =>
        {
            if (!v.TryFindLocalRaw(r, GdbHash.StaticMeshComponent, (int)GdbFieldType.Reference, out uint reference, out _) ||
                reference == 0 || reference == GdbHash.Null)
            {
                return;
            }

            if (lodModel == 0)
            {
                lodModel = PathHash(views, reference, LodModel);
            }

            if (shadowModel == 0)
            {
                shadowModel = PathHash(views, reference, ShadowModel);
            }
        });

        settings = new GdbDrawSettings(
            maxDraw,
            TryFloat(views, appearanceHash, DrawDistanceFadeRangeFactor, out float fadeRange) ? fadeRange : 0f,
            TryFloat(views, appearanceHash, LodDistance, out float lodDist) ? lodDist : 0f,
            billboard,
            TryFloat(views, appearanceHash, FadeInDistance, out float fadeIn) ? fadeIn : 0f,
            TryFloat(views, appearanceHash, FadeInRangeFactor, out float fadeInRange) ? fadeInRange : 0f,
            lodModel,
            shadowModel,
            hasMaxDraw);
        return true;
    }

    /// <summary>
    /// Fast, allocation-free check for whether <paramref name="recordHash"/> explicitly inherits
    /// or states <c>GraphicAppearanceComponent.MaxDrawDistance &lt;= 0</c> across <paramref name="views"/>.
    /// Returns <see langword="false"/> when no <c>GraphicAppearanceComponent</c> or no
    /// <c>MaxDrawDistance</c> property exists in the inheritance chain.
    /// </summary>
    public static bool IsZeroDrawDistance(IReadOnlyList<GdbView> views, uint recordHash)
    {
        if (views is null || views.Count == 0 || recordHash == 0 || recordHash == GdbHash.Null)
        {
            return false;
        }

        if (!TryFindInheritedRawZeroAlloc(views, recordHash, GdbHash.GraphicAppearanceComponent,
                (int)GdbFieldType.Reference, out uint appearanceHash) ||
            appearanceHash == 0 || appearanceHash == GdbHash.Null)
        {
            return false;
        }

        if (!TryFindInheritedRawZeroAlloc(views, appearanceHash, MaxDrawDistance,
                (int)GdbFieldType.Float, out uint maxDrawBits))
        {
            return false;
        }

        float maxDraw = BitConverter.Int32BitsToSingle(unchecked((int)maxDrawBits));
        return float.IsFinite(maxDraw) && maxDraw <= 0f;
    }

    private static bool TryFindInheritedRawZeroAlloc(
        IReadOnlyList<GdbView> views,
        uint startHash,
        uint field,
        int expectedType,
        out uint raw)
    {
        raw = 0;
        Span<uint> seen = stackalloc uint[MaxParentHops];
        int seenCount = 0;
        uint current = startHash;

        for (int depth = 0; depth < MaxParentHops; depth++)
        {
            if (current == 0 || current == GdbHash.Null)
            {
                return false;
            }

            for (int s = 0; s < seenCount; s++)
            {
                if (seen[s] == current)
                {
                    return false;
                }
            }

            seen[seenCount++] = current;
            uint nextParent = 0;

            for (int v = 0; v < views.Count; v++)
            {
                GdbView view = views[v];
                if (!view.TryLookup(current, out int record))
                {
                    continue;
                }

                if (view.TryFindLocalRaw(record, field, expectedType, out raw, out _))
                {
                    return true;
                }

                if (view.TryFindLocalRaw(record, GdbView.HashParent, (int)GdbFieldType.Reference, out uint parent, out _))
                {
                    nextParent = parent;
                }

                break;
            }

            current = nextParent;
        }

        return false;
    }

    /// <summary>The first float the record or its parents state for the field; 0 when none does.</summary>
    private static float Float(GdbView view, int record, uint field) =>
        TryFloat(view, record, field, out float value) ? value : 0f;

    private static bool TryFloat(GdbView view, int record, uint field, out float value)
    {
        float rawValue = 0f;
        bool found = false;
        Walk(view, record, r =>
        {
            if (!found && view.TryFindLocalRaw(r, field, (int)GdbFieldType.Float, out uint raw, out _))
            {
                rawValue = BitConverter.Int32BitsToSingle(unchecked((int)raw));
                found = true;
            }
        });
        if (found && float.IsFinite(rawValue))
        {
            value = rawValue;
            return true;
        }

        value = 0f;
        return false;
    }

    private static bool TryFloat(IReadOnlyList<GdbView> views, uint recordHash, uint field, out float value)
    {
        if (TryFindInheritedRawZeroAlloc(views, recordHash, field, (int)GdbFieldType.Float, out uint raw))
        {
            float parsed = BitConverter.Int32BitsToSingle(unchecked((int)raw));
            if (float.IsFinite(parsed))
            {
                value = parsed;
                return true;
            }
        }

        value = 0f;
        return false;
    }

    /// <summary>The first model path hash the record or its parents state for a string field; 0 when none does.</summary>
    private static uint PathHash(GdbView view, int record, uint field)
    {
        uint hash = 0;
        Walk(view, record, r =>
        {
            if (hash == 0 &&
                view.TryFindLocalRaw(r, field, -1, out uint raw, out GdbFieldType type) &&
                type is GdbFieldType.String or GdbFieldType.Float &&
                raw != 0 && raw != GdbHash.Null)
            {
                hash = raw;
            }
        });
        return hash;
    }

    private static uint PathHash(IReadOnlyList<GdbView> views, uint recordHash, uint field)
    {
        uint hash = 0;
        Walk(views, recordHash, (v, r) =>
        {
            if (hash == 0 &&
                v.TryFindLocalRaw(r, field, -1, out uint raw, out GdbFieldType type) &&
                type is GdbFieldType.String or GdbFieldType.Float &&
                raw != 0 && raw != GdbHash.Null)
            {
                hash = raw;
            }
        });
        return hash;
    }

    private static void Walk(GdbView view, int record, Action<int> visit)
    {
        var seen = new HashSet<int>();
        int current = record;
        for (int depth = 0; depth < MaxParentHops && seen.Add(current); depth++)
        {
            visit(current);
            if (!view.TryFindLocalRaw(current, GdbView.HashParent, 6, out uint parent, out _) ||
                parent == 0 || parent == GdbHash.Null || !view.TryLookup(parent, out current))
            {
                return;
            }
        }
    }

    private static void Walk(IReadOnlyList<GdbView> views, uint startHash, Action<GdbView, int> visit)
    {
        var seen = new HashSet<uint>();
        uint current = startHash;
        for (int depth = 0; depth < MaxParentHops && current != 0 && current != GdbHash.Null && seen.Add(current); depth++)
        {
            uint nextParent = 0;
            for (int v = 0; v < views.Count; v++)
            {
                GdbView view = views[v];
                if (!view.TryLookup(current, out int record))
                {
                    continue;
                }

                visit(view, record);
                if (view.TryFindLocalRaw(record, GdbView.HashParent, (int)GdbFieldType.Reference, out uint parent, out _))
                {
                    nextParent = parent;
                }

                break;
            }

            current = nextParent;
        }
    }
}
