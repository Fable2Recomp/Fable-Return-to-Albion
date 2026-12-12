using System.Collections.Generic;
using Godot;
using Refii.Core;
using Refii.Host;

namespace Refii.Game;

public partial class GameEntities
{

    /// <summary>When true (set via <c>dx12_skip_3d=hero</c>), keeps the principal hero hidden for D3D12 bisection.</summary>
    public static bool SkipHeroRendering { get; set; }

    /// <summary>The head of player <paramref name="player"/>'s hero (2: player two's, else the principal hero).</summary>
    public bool TryHeroHeadPosition(out Vector3 position, int player = 1)
    {
        position = default;
        uint hero = player == 2 ? _principals.Two : _principals.Hero;
        if (hero == 0u || !_entities.TryGetValue(hero, out DynamicEntityRecord? rec) ||
            rec.Skeleton is not { } rig ||
            rec.Node is not { } node || !GodotObject.IsInstanceValid(node) || !GodotObject.IsInstanceValid(rig.Node)) return false;
        if (_headPositionRig != rig)
        {
            _headPositionRig = rig;
            rig.TryBone(Refii.Animations.Engine_TitleRig.RigRole.Head, out _headPositionBone);
        }
        if (_headPositionBone < 0) return false;
        position = (node.GlobalTransform * rig.Node.GetBoneGlobalPose(_headPositionBone)).Origin;
        return position.IsFinite();
    }

    /// <summary>
    /// Gives one entity a skeleton, if the guest has a rig for it. False means "not yet or not
    /// ever" — the two are indistinguishable from here, which is why <see cref="RetryRigs"/>
    /// exists.
    /// </summary>
    private Refii.Animations.Engine_ClipAnimator ClipAnimatorFor(
        DynamicEntityRecord rec, Refii.Entities.Engine_EntitySkeleton rig)
    {
        if (rec.Animator is not { } animator || !animator.Drives(rig.Node))
        {
            animator = new Refii.Animations.Engine_ClipAnimator(
                rig.Node, rig.Node.Name, rig.ModelToGuest, rig.ClipRestRotation, rig.ClipRestPosition);
            rec.Animator = animator;
        }

        animator.Rig = rig;
        animator.Address = rec.Address;
        if ((rec.DirtyMask & HostBridge.AppearanceDirtyMask.MorphState) != 0)
        {
            rec.DirtyMask &= ~HostBridge.AppearanceDirtyMask.MorphState;
            animator.InvalidateMorph();
        }
        if (rec.Address == _morphPreviewHero) animator.InvalidateMorph();
        return animator;
    }

    private uint _lastHeroZoneAddress;

    private Vector3 _lastHeroZonePos = new(float.NaN, float.NaN, float.NaN);

    /// <summary>
    /// Attempts to place an effect that is attached either to an entity directly (as a
    /// <c>CECObjectAttachment</c> child via <paramref name="owner"/>) or to a target entity
    /// (<paramref name="attachedTarget"/>, such as a character or weapon). Maps the effect from
    /// the target's stated placement to its live drawn placement while preserving its local offset.
    /// </summary>
    public bool TryPlaceAttachedEffect(uint owner, uint attachedTarget, Transform3D effectStated, out Transform3D placed)
    {
        if (owner != 0u && TryPlaceAttachedEntity(owner, effectStated, out placed))
        {
            return true;
        }

        if (attachedTarget != 0u)
        {
            // Map the effect's offset relative to `attachedTarget`'s stated placement onto its
            // live drawn placement (e.g. weapon sparkles on a Weapon entity, or foot/water FX
            // offset relative to the Hero).
            if (TryGetStatedAndDrawnTransform(attachedTarget, out Transform3D targetStated, out Transform3D targetDrawn))
            {
                placed = MapAttachedTargetTransform(targetStated, targetDrawn, effectStated);
                return true;
            }
        }

        placed = effectStated;
        return false;
    }

    private bool StateDrawRange(DynamicEntityRecord rec, GeometryInstance3D node)
    {
        if (IsPrincipal(rec.Address) || rec.DrawRange is not { } stated)
        {
            return false;
        }

        Refii.Level.Engine_PropDrawRange.StampEntity(node, stated);
        if (Refii.Models.Engine_ClassicMaterial.Active)
        {
            Refii.Models.Engine_ClassicCasters.Mark(node, CastingOf(rec, node),
                Refii.Level.Engine_PropDrawRange.Reach(stated));
            Refii.Models.Engine_ClassicCasters.Register(node, dynamic: true);
        }
        return true;
    }

    /// <summary>The hero as the feed has it, for the release line: does it have a node, and is it shown.</summary>
    public string DescribeHero()
    {
        uint hero = HostBridge.HeroEntityAddress();
        if (hero == 0u)
        {
            return "hero: the guest names none";
        }

        return _entities.TryGetValue(hero, out DynamicEntityRecord? rec) &&
            rec.Node is { } node && GodotObject.IsInstanceValid(node)
            ? $"hero {hero:X8}: node built, {(node.IsVisibleInTree() ? "visible" : "HIDDEN")}"
            : $"hero {hero:X8}: NO NODE yet";
    }

    private Vector3 CurrentEyePosition() =>
        _poseViewCount > 0 ? _poseViews[0].Eye : (HeroPosition ?? Vector3.Zero);

    private bool TryAdoptRetiredCorpse(DynamicEntityRecord rec)
    {
        if (_shuttingDown ||
            !Refii.Entities.Engine_CorpsePolicy.Enabled ||
            (HostBridge.IsInGame && !HostBridge.WorldIsActive()) ||
            rec.Corpse is not { } track ||
            rec.Node is not { } node ||
            !GodotObject.IsInstanceValid(node))
        {
            return false;
        }

        bool hasSkeleton = rec.Skeleton is { } rig &&
            GodotObject.IsInstanceValid(rig.Node);
        Refii.Physics.Engine_DisarticulatedRig? shatter = rec.Disarticulated;

        var candidate = new Refii.Entities.Engine_CorpsePolicy.CorpseCandidate(
            IsDeadCreature: true,
            GuestLeftCorpse: LeavesCorpse(track),
            HasSkeleton: hasSkeleton,
            SawVisibleWhileDead: track.SawVisibleWhileDead,
            SawEtherealWhileAlive: rec.HasFlag(EntityStateFlags.SawEtherealAlive),
            IsPrincipal: IsPrincipal(rec.Address),
            IsCompanion: IsCompanionEntity(rec.Address, Refii.Core.Engine_TitleGame.Active),
            RecordHash: track.RecordHash,
            ModelPath: track.ModelPath,
            DeathMode: track.DeathMode,
            ClassifiedFromGdb: track.ClassifiedFromGdb,
            SawPosedWhileDead: track.SawPosedWhileDead,
            SawRagdollWhileDead: track.SawRagdollWhileDead,
            SawDisarticulatedWhileDead: track.SawDisarticulatedWhileDead || shatter is not null,
            SawCollapsedPoseWhileDead: track.SawCollapsedPoseWhileDead);

        if (!Refii.Entities.Engine_CorpsePolicy.IsEligibleCorpse(in candidate))
        {
            return false;
        }

        _corpses.Adopt(node, rec.Skeleton, shatter, track.LastDeadLook, track.DeathAge);
        return true;
    }

    private HostBridge.GuestPartMorph[] PartMorphsOf(DynamicEntityRecord rec)
    {
        DynamicEntityRecord.CompositeData comp = rec.GetOrCreateComposite();
        bool force = rec.Address == _morphPreviewHero;
        if (!force &&
            (rec.DirtyMask & HostBridge.AppearanceDirtyMask.PartMorphs) == 0 &&
            rec.PartMorphsGen != HostBridge.StatedUnchangedSentinel)
        {
            return comp.PartMorphs;
        }

        uint? knownGen = !force && rec.PartMorphsGen != HostBridge.StatedUnchangedSentinel ? rec.PartMorphsGen : null;
        HostBridge.GuestPartMorph[] parts = HostBridge.GetEntityPartMorphs(
            rec.Address, out uint generation, knownGen, comp.PartMorphs);
        if (rec.PartMorphsGen != generation || comp.PartMorphs.Length != parts.Length)
        {
            rec.PartMorphsGen = generation;
            comp.PartMorphs = parts;
        }
        rec.DirtyMask &= ~HostBridge.AppearanceDirtyMask.PartMorphs;
        return comp.PartMorphs;
    }

    private uint _morphPreviewHero;

    private HostBridge.GuestTextureComposite[] TextureLayersOf(DynamicEntityRecord rec)
    {
        rec.GetOrCreateComposite();
        return TryTextureLayersOf(rec);
    }

    private HostBridge.GuestTextureComposite[] TryTextureLayersOf(DynamicEntityRecord rec)
    {
        bool force = rec.Address == _morphPreviewHero;
        bool texDirty = (rec.DirtyMask & HostBridge.AppearanceDirtyMask.TextureLayers) != 0;
        bool dyeDirty = (rec.DirtyMask & HostBridge.AppearanceDirtyMask.WornDyes) != 0;
        if (!force && !texDirty && !dyeDirty &&
            rec.TextureLayersGen != HostBridge.StatedUnchangedSentinel)
        {
            return rec.Composite?.TextureLayers ?? System.Array.Empty<HostBridge.GuestTextureComposite>();
        }

        HostBridge.GuestTextureComposite[] composites =
            HostBridge.GetEntityTextureLayers(rec.Address, out uint generation);
        HostBridge.GuestTextureComposite[] merged =
            Refii.Core.Engine_TitleGame.Active.MergeHostWornDyes(rec.Address, composites);
        rec.DirtyMask &= ~(HostBridge.AppearanceDirtyMask.TextureLayers | HostBridge.AppearanceDirtyMask.WornDyes);
        if (merged.Length == 0 && rec.Composite is null)
        {
            rec.TextureLayersGen = generation;
            return System.Array.Empty<HostBridge.GuestTextureComposite>();
        }

        DynamicEntityRecord.CompositeData comp = rec.GetOrCreateComposite();
        if (rec.TextureLayersGen != generation || dyeDirty || comp.TextureLayers.Length != merged.Length)
        {
            rec.TextureLayersGen = generation;
            comp.TextureLayers = merged;
        }
        return comp.TextureLayers;
    }

    private static uint[] SinglePartOf(DynamicEntityRecord rec, uint modelHash)
    {
        DynamicEntityRecord.CompositeData comp = rec.GetOrCreateComposite();
        if (comp.SinglePart is { Length: 1 } cached && cached[0] == modelHash)
        {
            return cached;
        }

        var parts = new[] { modelHash };
        comp.SinglePart = parts;
        return parts;
    }

    /// <summary>
    /// The players' heroes as the guest states them: the hero the vitals resolve, and keys 1 and 2
    /// of its player map. A PRINCIPAL is never given less for being far from the eye — full pose
    /// rate, re-posed every drawn frame, posed when off screen — and both players are principals
    /// alike: the co-op partner is as much the centre of attention as the local hero.
    /// </summary>
    private (uint Hero, uint One, uint Two, uint Dog) _principals;

    private (bool Valid, uint One, uint Two) _headerDogs;

    private bool IsCompanionEntity(uint address, Refii.Core.Engine_TitleGame title) =>
        address != 0u && (_headerDogs.Valid
            ? (address == _headerDogs.One || address == _headerDogs.Two)
            : address == title.CompanionEntityAddress);

    private bool IsHero(uint address) =>
        address != 0u && (address == _principals.Hero || address == _principals.One || address == _principals.Two);

    private bool IsPrincipal(uint address) =>
        address != 0u && (address == _principals.Hero || address == _principals.One || address == _principals.Two || address == _principals.Dog);

    /// <summary>The hero's newest stated position in Godot space; null before the first walk.</summary>
    public static Vector3? HeroPosition { get; private set; }

    /// <summary>
    /// Player two's newest stated position in Godot space (the co-op partner, local or online);
    /// null without one. The other principal's counterpart of <see cref="HeroPosition"/>.
    /// </summary>
    public static Vector3? PlayerTwoPosition { get; private set; }

    /// <summary>The same position in the GUEST's own space, for readers that reproduce the guest's
    /// arithmetic on it — the world map's minimap among them.</summary>
    public static Vector3? HeroGuestPosition { get; private set; }

    /// <summary>The hero's stated rotation in the guest's space, beside the position.</summary>
    public static Quaternion? HeroGuestRotation { get; private set; }

    private bool IsDynamicShadowEntity(DynamicEntityRecord rec) =>
        IsPrincipal(rec.Address) ||
        rec.MoverIndex >= 0 ||
        rec.AnimatingIndex >= 0 ||
        rec.ReblendingIndex >= 0 ||
        rec.HasFlag(EntityStateFlags.AwaitingRig) ||
        _attachments.ParentOf(rec.Address) != 0u ||
        rec.Composite?.Parts is not null ||
        (rec.Animator is { IsCharacterRig: true }) ||
        (rec.Skeleton is { Mapped: > 8 }) ||
        (rec.NodeMesh is { } m && Refii.Models.Engine_MdlRig.TryFrom(m) is { } mdlRig && mdlRig.BoneCount > 8);

    /// <summary>
    /// A ONE-TIME COLLECTABLE IS SHOWN ONLY TO WHOEVER STILL NEEDS IT (Fable 3's ghosting): on split
    /// screen the key a player has taken is drawn in the other player's view alone; online each
    /// machine hides what its own player has; a shared screen hides it only once both have it
    /// (Fable 3's DoNotGhostInCouchUnlessBothCollected).
    /// </summary>
    private static uint CollectedLayers(uint layers, uint taken)
    {
        if (Refii.Core.Engine_Views.Split)
        {
            return taken switch
            {
                1u => Refii.Models.Engine_ClassicViews.SecondViewOnlyLayer,
                2u => Refii.Models.Engine_ClassicViews.FirstViewOnlyLayer,
                _ => 0u,
            };
        }

        bool hidden = Engine_TitleGame.Active.LocalCoop
            ? taken == 3u
            : (taken & (Engine_TitleGame.Active.OnlineClient ? 2u : 1u)) != 0u;
        return hidden ? 0u : layers;
    }

}
