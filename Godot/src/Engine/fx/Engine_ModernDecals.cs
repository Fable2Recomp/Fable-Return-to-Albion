using System;
using System.Collections.Generic;
using Godot;

namespace Refii.Fx;

/// <summary>
/// Pure transform math for parenting owned Modern decals onto Godot entity nodes.
/// Kept off <see cref="Node"/> so headless unit tests never trigger Godot Node native cctor interop.
/// </summary>
public static class Engine_ModernDecalMath
{
    public static Transform3D ComputeLocalDecalTransform(Transform3D worldDecal, Transform3D ownerWorld) =>
        ownerWorld.AffineInverse() * worldDecal;
}

/// <summary>
/// The modern renderer's decals: each decal the guest states (<see cref="Engine_DecalFeed"/>) as
/// a Godot <see cref="Godot.Decal"/>, projected onto whatever the box meets and lit with the
/// surface it lands on. Owned decals are parented directly onto their live Godot entity node
/// whenever possible so per-frame <c>twin+336</c> guest matrix polling is eliminated in Modern mode,
/// and all decals participate in <see cref="Refii.Core.Engine_VisibilityOracle"/> culling +
/// Freeze View inspection + Live CVar <c>decal_fade_distance</c>.
/// </summary>
public partial class Engine_ModernDecals : Node3D
{
    public const string FadeDistanceKey = "decal_fade_distance";
    public const float DefaultFadeDistance = 64f;

    /// <summary>Render layer 10: static world geometry that receives unowned ground/wall decals.</summary>
    public const int StaticDecalReceiverLayer = 10;

    /// <summary>Mask for <see cref="StaticDecalReceiverLayer"/>.</summary>
    public const uint StaticDecalReceiverLayerMask = 1u << (StaticDecalReceiverLayer - 1);

    /// <summary>Max squared distance when matching an owned decal's twin origin to a live entity node.</summary>
    private const float OwnerMatchMaxDistSq = 0.25f * 0.25f;

    private static float? _configuredFadeDistance;
    private static bool _fadeHooked;
    private static bool _fadeDirty;

    public static float ConfiguredFadeDistance
    {
        get
        {
            if (_configuredFadeDistance is { } known)
            {
                return known;
            }
            float dist = DefaultFadeDistance;
            try
            {
                IReadOnlyDictionary<string, string> cfg = Refii.Core.Engine_RefiiConfig.Read(out _);
                if (cfg.TryGetValue(FadeDistanceKey, out string? raw) &&
                    float.TryParse(raw, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out float parsed) &&
                    float.IsFinite(parsed) && parsed > 0f)
                {
                    dist = Math.Clamp(parsed, 8f, 512f);
                }
            }
            catch
            {
                dist = DefaultFadeDistance;
            }
            if (!_fadeHooked)
            {
                _fadeHooked = true;
                Refii.Core.Engine_RefiiConfig.OnConfigChanged += (name, _) =>
                {
                    if (string.Equals(name, FadeDistanceKey, StringComparison.OrdinalIgnoreCase))
                    {
                        _configuredFadeDistance = null;
                        _fadeDirty = true;
                    }
                };
            }
            _configuredFadeDistance = dist;
            return dist;
        }
    }

    internal static void ResetFadeDistanceCacheForTests() => _configuredFadeDistance = null;

    private struct DrawnDecal
    {
        public uint Serial;
        public Godot.Decal? Node;
        public Node3D? OwnerNode;
        public bool Parented;
        public int OracleSlot;
        public Vector3 HalfExtents;
    }

    private readonly Engine_DecalFeed _feed = new();
    private readonly DrawnDecal[] _drawn = new DrawnDecal[Engine_DecalFeed.Slots];
    private readonly Dictionary<uint, (Texture2D? Texture, bool HasAlpha)> _textures = new();

    private bool _pumpedOnce;
    private bool _allOwnedParented;

    public Engine_ModernDecals()
    {
        for (int i = 0; i < _drawn.Length; i++)
        {
            _drawn[i].OracleSlot = -1;
        }
    }

    /// <summary>The live instance.</summary>
    public static Engine_ModernDecals? Instance { get; private set; }

    /// <summary>Decals placed at the last pump.</summary>
    public int Drawn { get; private set; }

    /// <summary>Drops cached decal textures on region unload without disposing borrowed resources.</summary>
    public static void ClearTextures() => Instance?._textures.Clear();

    public override void _ExitTree()
    {
        for (int i = 0; i < _drawn.Length; i++)
        {
            if (_drawn[i].OracleSlot >= 0)
            {
                Refii.Core.Engine_VisibilityOracle.Unregister(_drawn[i].OracleSlot);
                _drawn[i].OracleSlot = -1;
            }
        }
        if (ReferenceEquals(Instance, this))
        {
            Instance = null;
        }
    }

    /// <summary>The modern decals under <paramref name="host"/>, made on first use.</summary>
    public static Engine_ModernDecals Ensure(Node host)
    {
        if (Instance is { } cached && IsInstanceValid(cached) && cached.GetParent() == host)
        {
            return cached;
        }
        if (host.GetNodeOrNull<Engine_ModernDecals>(nameof(Engine_ModernDecals)) is { } existing)
        {
            Instance = existing;
            return existing;
        }
        var decals = new Engine_ModernDecals { Name = nameof(Engine_ModernDecals) };
        host.AddChild(decals);
        Instance = decals;
        return decals;
    }

    /// <summary>Follows the guest's decals. Main thread, once a frame.</summary>
    public void Pump()
    {
        float fadeTotal = ConfiguredFadeDistance;
        float fadeBegin = fadeTotal * 0.7f;
        float fadeLength = fadeTotal * 0.3f;

        if (_fadeDirty)
        {
            _fadeDirty = false;
            for (int s = 0; s < _drawn.Length; s++)
            {
                if (_drawn[s].Node is { } d && IsInstanceValid(d))
                {
                    d.DistanceFadeBegin = fadeBegin;
                    d.DistanceFadeLength = fadeLength;
                }
            }
        }

        if (!_pumpedOnce || Refii.Core.Engine_GuestFrame.Changed)
        {
            _pumpedOnce = true;

            if (_allOwnedParented)
            {
                for (int s = 0; s < _drawn.Length; s++)
                {
                    ref DrawnDecal check = ref _drawn[s];
                    if (check.Parented &&
                        (check.OwnerNode is null || !IsInstanceValid(check.OwnerNode) || !check.OwnerNode.IsInsideTree()))
                    {
                        _allOwnedParented = false;
                        break;
                    }
                }
            }

            _feed.Pump(skipOwnedFollow: _allOwnedParented);
            ReadOnlySpan<Engine_DecalFeed.Decal?> ring = _feed.Ring;
            int drawn = 0;
            bool allOwnedParented = true;

            for (int s = 0; s < ring.Length; s++)
            {
                Engine_DecalFeed.Decal? decal = ring[s];
                ref DrawnDecal slot = ref _drawn[s];
                if (slot.Node is { } old && (decal is null || slot.Serial != decal.Serial || !IsInstanceValid(old)))
                {
                    if (slot.OracleSlot >= 0)
                    {
                        Refii.Core.Engine_VisibilityOracle.Unregister(slot.OracleSlot);
                        slot.OracleSlot = -1;
                    }
                    if (IsInstanceValid(old))
                    {
                        old.QueueFree();
                    }
                    slot = new DrawnDecal { OracleSlot = -1 };
                }
                if (decal is null)
                {
                    continue;
                }
                if (slot.Node is null)
                {
                    if (Make(decal, fadeBegin, fadeLength) is not { } made)
                    {
                        if (decal.Owner != 0u)
                        {
                            allOwnedParented = false;
                        }
                        continue;
                    }
                    Transform3D world = BuildWorldTransform(decal, out Vector3 size);
                    made.Size = size;
                    Vector3 halfExtents = size * 0.5f;

                    Node3D? ownerNode = null;
                    if (decal.Owner != 0u &&
                        Refii.Game.GameEntities.Current is { } entities &&
                        ((decal.OwnerEntity != 0u && entities.TryGetEntityNode(decal.OwnerEntity, out ownerNode)) ||
                         entities.TryFindEntityNodeNear(ToGodot(decal.OwnerGuestPosition), OwnerMatchMaxDistSq, out ownerNode)) &&
                        ownerNode is not null)
                    {
                        made.TopLevel = false;
                        ownerNode.AddChild(made);
                        made.Transform = Engine_ModernDecalMath.ComputeLocalDecalTransform(world, ownerNode.GlobalTransform);
                        slot = new DrawnDecal
                        {
                            Serial = decal.Serial,
                            Node = made,
                            OwnerNode = ownerNode,
                            Parented = true,
                            OracleSlot = Refii.Core.Engine_VisibilityOracle.Register(
                                Refii.Core.Engine_VisibilityOracle.VisibilityCategory.Fx,
                                world.Origin,
                                halfExtents,
                                nearGuardMetres: 1.5f,
                                farDistanceMetres: fadeTotal),
                            HalfExtents = halfExtents,
                        };
                    }
                    else
                    {
                        made.TopLevel = true;
                        AddChild(made);
                        made.GlobalTransform = world;
                        slot = new DrawnDecal
                        {
                            Serial = decal.Serial,
                            Node = made,
                            OwnerNode = null,
                            Parented = false,
                            OracleSlot = Refii.Core.Engine_VisibilityOracle.Register(
                                Refii.Core.Engine_VisibilityOracle.VisibilityCategory.Fx,
                                world.Origin,
                                halfExtents,
                                nearGuardMetres: 1.5f,
                                farDistanceMetres: fadeTotal),
                            HalfExtents = halfExtents,
                        };
                        if (decal.Owner != 0u)
                        {
                            allOwnedParented = false;
                        }
                    }
                }
                else if (decal.Owner != 0u)
                {
                    if (slot.Parented)
                    {
                        if (slot.OwnerNode is null || !IsInstanceValid(slot.OwnerNode) || !slot.OwnerNode.IsInsideTree())
                        {
                            if (IsInstanceValid(slot.Node))
                            {
                                if (slot.Node.GetParent() is { } prevParent)
                                {
                                    prevParent.RemoveChild(slot.Node);
                                }
                                slot.Node.TopLevel = true;
                                AddChild(slot.Node);
                            }
                            slot.OwnerNode = null;
                            slot.Parented = false;
                            allOwnedParented = false;
                            Place(slot.Node, decal);
                            if (slot.OracleSlot >= 0)
                            {
                                Refii.Core.Engine_VisibilityOracle.UpdateBounds(
                                    slot.OracleSlot, slot.Node.GlobalPosition, slot.HalfExtents, 1.5f, fadeTotal);
                            }
                        }
                        else if (slot.OracleSlot >= 0)
                        {
                            Refii.Core.Engine_VisibilityOracle.UpdateBounds(
                                slot.OracleSlot, slot.Node.GlobalPosition, slot.HalfExtents, 1.5f, fadeTotal);
                        }
                    }
                    else
                    {
                        allOwnedParented = false;
                        Place(slot.Node, decal);
                        if (slot.OracleSlot >= 0)
                        {
                            Refii.Core.Engine_VisibilityOracle.UpdateBounds(
                                slot.OracleSlot, slot.Node.GlobalPosition, slot.HalfExtents, 1.5f, fadeTotal);
                        }
                    }
                }
                ++drawn;
            }
            _allOwnedParented = allOwnedParented;
            Drawn = drawn;
        }

        ApplyOracleVisibility(fadeTotal);
    }

    private void ApplyOracleVisibility(float fadeTotal)
    {
        bool freezeCam = Refii.Core.Engine_CullingAudit.FreezeFreeCamActive;
        for (int s = 0; s < _drawn.Length; s++)
        {
            ref DrawnDecal slot = ref _drawn[s];
            if (slot.Node is not { } node || !IsInstanceValid(node) || !node.IsInsideTree())
            {
                continue;
            }
            if (slot.Parented && slot.OracleSlot >= 0)
            {
                Refii.Core.Engine_VisibilityOracle.UpdateBounds(
                    slot.OracleSlot, node.GlobalPosition, slot.HalfExtents, 1.5f, fadeTotal);
            }

            bool hidden = Refii.Core.Engine_CullingAudit.IsNodeFrozenHidden(node.GetInstanceId());
            if (!freezeCam && !hidden && slot.OracleSlot >= 0)
            {
                Refii.Core.Engine_VisibilityOracle.VisibilityTier tier =
                    Refii.Core.Engine_VisibilityOracle.Query(slot.OracleSlot);
                if (tier is Refii.Core.Engine_VisibilityOracle.VisibilityTier.Occluded
                    or Refii.Core.Engine_VisibilityOracle.VisibilityTier.FrustumCulled)
                {
                    hidden = true;
                }
            }
            if (node.Visible == hidden)
            {
                node.Visible = !hidden;
            }
        }
    }

    private Godot.Decal? Make(Engine_DecalFeed.Decal decal, float fadeBegin, float fadeLength)
    {
        if (!_textures.TryGetValue(decal.Texture, out (Texture2D? Texture, bool HasAlpha) cached))
        {
            Texture2D? loaded = Refii.Level.Engine_EnvironmentTextures.Load(
                decal.Texture, Refii.Models.Engine_BnkMeshLoader.ReadBytes, out _, out bool loadedAlpha);
            cached = (loaded, loadedAlpha);
            _textures[decal.Texture] = cached;
        }
        if (cached.Texture is null)
        {
            return null;
        }
        bool hasAlpha = cached.HasAlpha;
        return new Godot.Decal
        {
            TopLevel = true,
            TextureAlbedo = hasAlpha ? cached.Texture : null,
            TextureEmission = hasAlpha ? null : cached.Texture,
            AlbedoMix = hasAlpha ? 1f : 0f,
            EmissionEnergy = hasAlpha ? 1f : 1.5f,
            NormalFade = 0f,
            DistanceFadeEnabled = true,
            DistanceFadeBegin = fadeBegin,
            DistanceFadeLength = fadeLength,
            CullMask = decal.Owner != 0u
                ? uint.MaxValue & ~Engine_FxSystem.ClassicParticleLayer
                : StaticDecalReceiverLayerMask,
        };
    }

    private static Transform3D BuildWorldTransform(Engine_DecalFeed.Decal decal, out Vector3 size)
    {
        Vector3 dir = decal.Direction.Normalized();
        Vector3 right = dir.Cross(new Vector3(0f, 0f, 1f));
        right = right.LengthSquared() < 1e-8f ? new Vector3(1f, 0f, 0f) : right.Normalized();
        Vector3 up = right.Cross(dir).Normalized();
        var basis = new Basis(ToGodot(right), ToGodot(-dir), ToGodot(-up));
        float width = 2f * MathF.Max(decal.Half.X, 0.01f), height = 2f * MathF.Max(decal.Half.Y, 0.01f);
        size = new Vector3(width, MathF.Max(MathF.Max(width, height), 0.5f), height);
        return new Transform3D(basis, ToGodot(decal.Position));
    }

    /// <summary>The box onto the decal's grid: X = Right, Z = -Up, projecting along dir.</summary>
    private static void Place(Godot.Decal node, Engine_DecalFeed.Decal decal)
    {
        Transform3D world = BuildWorldTransform(decal, out Vector3 size);
        if (node.Size != size)
        {
            node.Size = size;
        }
        if (node.GlobalTransform != world)
        {
            node.GlobalTransform = world;
        }
    }

    private static Vector3 ToGodot(Vector3 guest) => Refii.Core.Engine_GuestCoords.GuestToGodot(guest);
}
