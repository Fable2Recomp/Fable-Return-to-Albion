using System.Collections.Generic;
using Godot;
using Refii.Core;
using Refii.Host;

namespace Refii.Game;

public partial class GameEntities
{

    /// <summary>
    /// Resolves both the display-rate drawn world origin and the newest/previous stated world
    /// origins for <paramref name="address"/>, even when off-screen for partner markers.
    /// </summary>
    public static bool TryEntityAnchorBasis(
        uint address, out Vector3 drawnWorld, out Vector3 statedWorld, out Vector3 prevStatedWorld)
    {
        if (Current is { } current)
        {
            return current.TryEntityAnchorBasisCore(address, out drawnWorld, out statedWorld, out prevStatedWorld);
        }

        drawnWorld = Vector3.Zero;
        statedWorld = Vector3.Zero;
        prevStatedWorld = Vector3.Zero;
        return false;
    }

    private bool TryEntityAnchorBasisCore(
        uint address, out Vector3 drawnWorld, out Vector3 statedWorld, out Vector3 prevStatedWorld)
    {
        Transform3D toWorld = IsInsideTree() ? GlobalTransform : Transform;

        if (_entities.TryGetValue(address, out DynamicEntityRecord? rec))
        {
            if (rec.Follower is null && rec.Timeline is { Empty: false } body)
            {
                Transform3D drawnLocal = body.DrawnTransform;
                drawnWorld = toWorld * drawnLocal.Origin;
                statedWorld = toWorld * body.Newest.Origin;
                prevStatedWorld = toWorld * body.Previous.Origin;
                return true;
            }

            if (rec.HasDrawn)
            {
                drawnWorld = toWorld * rec.DrawnTransform.Origin;
                Transform3D statedLocal = StatedOf(address, rec.DrawnTransform);
                statedWorld = toWorld * statedLocal.Origin;
                prevStatedWorld = statedWorld;
                return true;
            }

            if (rec.Node is { } node && GodotObject.IsInstanceValid(node) && node.IsInsideTree())
            {
                drawnWorld = node.GlobalTransform.Origin;
                Transform3D parentToWorld = node.GetParent() is Node3D parent ? parent.GlobalTransform : toWorld;
                Transform3D statedLocal = StatedOf(address, node.Transform);
                statedWorld = parentToWorld * statedLocal.Origin;
                prevStatedWorld = statedWorld;
                return true;
            }
        }

        if (TryGuestPosition(address, out Vector3 guestPos))
        {
            Vector3 godotPos = GameWorld.GuestToGodot(guestPos);
            drawnWorld = godotPos;
            statedWorld = godotPos;
            prevStatedWorld = godotPos;
            return true;
        }

        drawnWorld = Vector3.Zero;
        statedWorld = Vector3.Zero;
        prevStatedWorld = Vector3.Zero;
        return false;
    }

    /// <summary>
    /// Computes the interpolated world anchor for a HUD marker or title over an entity in world
    /// space without applying entity scale or body rotation to world-up HUD offsets.
    /// </summary>
    public Vector3 WorldAnchorFor(uint address, Vector3 guestAnchor)
    {
        Vector3 godotAnchor = GameWorld.GuestToGodot(guestAnchor);
        if (TryEntityAnchorBasisCore(address, out Vector3 drawnWorld, out Vector3 statedWorld, out Vector3 prevStatedWorld))
        {
            if (TryGuestPosition(address, out Vector3 guestPos))
            {
                return drawnWorld + (godotAnchor - GameWorld.GuestToGodot(guestPos));
            }

            Vector3 matched = Refii.Ui.Engine_HudAnchorTracker.ResolveSkewMatchedOrigin(
                godotAnchor, statedWorld, prevStatedWorld);
            return drawnWorld + (godotAnchor - matched);
        }

        return godotAnchor;
    }

    /// <summary>
    /// A helper point of the entity's drawn model, by its gmd name
    /// (<see cref="Refii.Entities.Engine_EntityAttachments.TryResolveHelper"/>): the skeleton the
    /// bone belongs to when the helper hangs on a live bone (<paramref name="skeleton"/>,
    /// <paramref name="bone"/>), else null and -1; <paramref name="mount"/> the helper relative to
    /// that bone or, with none, in the node's own space; <paramref name="rest"/> its rest transform
    /// in the node's space either way. False with no drawn node, or a name no part gmd has.
    /// </summary>
    public bool TryHelper(uint address, string helper, out Skeleton3D? skeleton, out int bone,
        out Transform3D mount, out Transform3D rest)
    {
        skeleton = null;
        bone = -1;
        mount = Transform3D.Identity;
        rest = Transform3D.Identity;
        if (!_entities.TryGetValue(address, out DynamicEntityRecord? rec) ||
            rec.Node is not { } node || !GodotObject.IsInstanceValid(node))
        {
            return false;
        }

        Refii.Entities.Engine_EntitySkeleton? rig = rec.Skeleton;
        if (!Refii.Entities.Engine_EntityAttachments.TryResolveHelper(helper, rig, PartPaths(node), out bone, out mount, out rest))
        {
            return false;
        }

        if (bone >= 0 && rig is not null && GodotObject.IsInstanceValid(rig.Node) && rig.Node.IsInsideTree())
        {
            skeleton = rig.Node;
        }
        else
        {
            bone = -1;
        }

        return true;
    }

    private void ObserveCorpseLiveness(DynamicEntityRecord rec, in HostBridge.GuestEntity entity, float walkDelta)
    {
        if (!entity.Appearance.IsDeadCreature)
        {
            if (Refii.Entities.Engine_CorpsePolicy.IsEtherealAppearance(entity.Appearance))
            {
                rec.SetFlag(EntityStateFlags.SawEtherealAlive, true);
            }
            else if (Refii.Entities.Engine_CorpsePolicy.IsSolidLivingAppearance(entity.Appearance))
            {
                rec.SetFlag(EntityStateFlags.SawEtherealAlive, false);
            }
            rec.Corpse = null;
            return;
        }

        DynamicEntityRecord.CorpseData track = rec.Corpse ??= new DynamicEntityRecord.CorpseData
        {
            RecordHash = entity.RecordHash,
        };
        if (track.RecordHash != entity.RecordHash)
        {
            track.RecordHash = entity.RecordHash;
            track.ModelPath = null;
            track.RecordClassified = false;
            track.ClassifiedFromGdb = false;
        }

        track.DeathAge += walkDelta;

        if (!track.RecordClassified || (!track.ClassifiedFromGdb && track.ModelPath is null))
        {
            if (track.ModelPath is null)
            {
                string? resolved = entity.ModelHash != 0u
                    ? Refii.Level.Engine_PropModelIndex.Resolve(entity.ModelHash, System.Array.Empty<string>())
                    : null;
                if (string.IsNullOrEmpty(resolved) && rec.NodeMesh is { } existingMesh)
                {
                    resolved = FirstExcludedCompositeModelPath(existingMesh);
                }

                if (!string.IsNullOrEmpty(resolved))
                {
                    track.ModelPath = resolved;
                }
            }

            track.DeathMode = Refii.Entities.Engine_CorpsePolicy.ClassifyRecord(
                entity.RecordHash,
                track.ModelPath,
                out bool fromGdb);
            track.ClassifiedFromGdb = fromGdb;
            track.RecordClassified = true;
        }

        if (entity.Appearance.IsGuestCorpse)
        {
            track.GuestCorpse = true;
        }

        if (entity.Appearance.Drawn(false) && entity.Appearance.Scale > 0.05f)
        {
            track.SawVisibleWhileDead = true;
            track.LastDeadLook = entity.Appearance.VisualOnly;
        }
    }

    /// <summary>
    /// DOES A CHARACTER FACE THE WAY IT WALKS?
    ///
    /// The conversion chain cannot answer whether the facing is RIGHT, only whether it is
    /// applied consistently — and it is: the rendered forward works out to
    /// <c>N·R·M⁻¹ · M(0,1,0) = N(guest forward)</c> algebraically, so the maths will always
    /// agree with itself no matter how wrong the input is. Settling it needs a reference the
    /// pipeline does not produce.
    ///
    /// Walking is that reference. People walk forwards, so over any distance the direction of
    /// travel IS the facing, and it is measured from positions alone — no rotation, no basis,
    /// no convention. If the two agree the facing is right and the fault is elsewhere; if they
    /// sit at a constant offset, that offset is the bug and its VALUE names the fix: 180° is a
    /// forward/back flip, ±90° is an axis convention, and a uniform spread is the facing not
    /// tracking at all.
    ///
    /// The model's own forward is +Y, measured from the `.mdl` rather than assumed:
    /// `Carry_SheathWeaponFront_DummyObject` sits at y=+0.1116 and `...Back...` at y=-0.1023 on
    /// the same spine bone. In mesh space that is <c>M(0,1,0) = (0, 0, -1)</c>.
    /// </summary>
    private void SampleFacing(DynamicEntityRecord rec, MeshInstance3D node, Quaternion rotation)
    {
        Vector3 here = node.Transform.Origin;
        if (!rec.HasLastObservedPosition)
        {
            rec.LastObservedPosition = here;
            rec.HasLastObservedPosition = true;
            return;
        }

        Vector3 last = rec.LastObservedPosition;
        rec.LastObservedPosition = here;

        // DID THIS ENTITY TELEPORT? The measurement that separates a torn read from a rate.
        //
        // We sample guest memory from Godot's thread while the guest simulates on its own,
        // unlocked, so a read can splice bytes from either side of a write. A torn float is
        // usually enormous, which puts the character out of the frustum for one frame and reads
        // as it VANISHING — the same symptom the culling box also produces, from a completely
        // different cause, which is why guessing between them was never going to work.
        //
        // A walking character covers ~0.025 per frame. Anything past this is a teleport: either
        // a genuine one (a door, a cutscene — rare, and they exist) or a torn read. If the count
        // is zero the reads are coherent and the jitter is purely the two clocks beating against
        // each other, which needs interpolation and NOT locking. If it is large, the reads
        // themselves are the fault and interpolating them would only smear the garbage.
        float jump = (here - last).Length();
        if (jump > TeleportThreshold)
        {
            ++_positionJumps;
            if (jump > _worstJump)
            {
                _worstJump = jump;
            }
        }

        ++_positionSamples;

        // ONLY A CHARACTER THAT IS ACTUALLY WALKING CAN TESTIFY, and the threshold decides
        // whether that is true. The first version used 0.004 per frame; a person walking at
        // ~1.4 m/s at 60fps covers 0.023, so that admitted samples six times smaller than a
        // stride — standing jitter, turning on the spot, physics settling — and every one of
        // those has a travel direction that means nothing. Half the first run's samples landed
        // off-axis and it was impossible to say whether that was a real defect or the noise
        // floor. A walker moves at least this far.
        Vector3 travel = here - last;
        travel.Y = 0f;
        if (travel.Length() < 0.015f)
        {
            return;
        }

        // KEPT RAW as well as flattened. Zeroing Y before printing would hide the one case the
        // numbers most need to distinguish — a basis that sends the model's forward somewhere
        // VERTICAL, whose horizontal remainder is then whatever noise is left over.
        Vector3 rawForward = node.Transform.Basis * new Vector3(0f, 0f, -1f);
        Vector3 forward = rawForward;
        forward.Y = 0f;
        if (forward.Length() < 1e-4f)
        {
            return;
        }

        float degrees = Mathf.RadToDeg(
            travel.Normalized().SignedAngleTo(forward.Normalized(), Vector3.Up));

        ++_facingSamples;
        _facingSum += degrees;

        // Bucketed as well as averaged, because a mean of zero is produced BOTH by a facing
        // that is correct and by one that is uniformly wrong in both directions. The buckets
        // tell those apart.
        int bucket = (int)Mathf.Round(Mathf.PosMod(degrees, 360f) / 90f) % 4;
        ++_facingBuckets[bucket];

        // SPLIT BY KIND, because the guest has more than one orientation source and a mixture
        // averages into nonsense. `sub_82211110` tries the Havok phantom first, then the
        // component's own cache at +0xE0, then the delegate chain — and a previous defect in
        // exactly this area had chickens turning correctly while every human faced one way. If
        // one kind is clean and the other is not, that names the source; if both look the same,
        // the fault is common to all of them and the source is not the question.
        //
        // Composite characters are the ones assembled from morph parts and carry no mesh
        // resource name, which is the cheapest discriminator available here and happens to
        // separate the humans from the animals and props almost exactly.
        bool composite = Refii.Entities.Engine_BodyVariants.SourceMesh(node) is not ArrayMesh named || named.ResourceName.Length == 0;
        int[] buckets = composite ? _facingBucketsComposite : _facingBucketsNamed;
        ++buckets[bucket];

        // THE RAW PAIRS, because a histogram cannot name a RELATIONSHIP.
        //
        // 21% on target with 43% at 180° and 28% at 90° is not a fixed convention error — a
        // constant offset would pile into one bucket. A spread like that is what an
        // input-DEPENDENT error looks like, and the candidates are distinguishable only by
        // seeing the two angles side by side:
        //
        //   facing ==  travel          -> right
        //   facing == -travel          -> the rotation is INVERTED (a transposed basis)
        //   facing ==  travel + k*90   -> an axis convention, and k names it
        //   facing ==  2*travel        -> the rotation is applied twice
        //   no relation at all         -> we are reading something that is not the facing
        //
        // A dozen pairs settle which. Capped, because this is a work-list and not telemetry.
        if (_facingPairs < FacingPairLimit)
        {
            ++_facingPairs;
            float travelYaw = Mathf.RadToDeg(
                Vector3.Forward.SignedAngleTo(travel.Normalized(), Vector3.Up));
            float facingYaw = Mathf.RadToDeg(
                Vector3.Forward.SignedAngleTo(forward.Normalized(), Vector3.Up));
            // THE INPUT AS WELL AS THE OUTPUT. `facing` came back as exactly 0.0° on every
            // sample, which no real rotation can produce through this basis — even identity
            // renders 180° — so either the quaternion is degenerate or my reading of the basis
            // is wrong. Printing the quaternion, its length and the forward vector settles
            // which without another round of algebra: a zero/near-zero |q| is the degenerate
            // branch, a unit |q| with a constant forward means the basis is at fault.
            float length = Mathf.Sqrt((rotation.X * rotation.X) + (rotation.Y * rotation.Y) +
                (rotation.Z * rotation.Z) + (rotation.W * rotation.W));

            GD.Print($"    [facing] 0x{rec.Address:X8} travel={travelYaw,7:0.#}°  " +
                $"facing={facingYaw,7:0.#}°  diff={degrees,7:0.#}°  " +
                $"q=({rotation.X:0.###},{rotation.Y:0.###},{rotation.Z:0.###},{rotation.W:0.###}) " +
                $"|q|={length:0.###}  " +
                $"fwd=({rawForward.X:0.##},{rawForward.Y:0.##},{rawForward.Z:0.##})  " +
                $"{(composite ? "composite" : "single")}");
        }
    }

    private void ResampleAnimation()
    {
        ReadPoseViews();
        Transform3D toWorld = GlobalTransform;

        _arrivedRecords.Clear();
        for (int i = 0; i < _reblending.Count; ++i)
        {
            DynamicEntityRecord rec = _reblending[i];
            if (rec.Skeleton is not { } rig ||
                rig.IsSettled ||
                rec.Disarticulated is not null ||
                rec.PendingCrumble is not null)
            {
                _arrivedRecords.Add(rec);
                continue;
            }

            if (InViewForRepose(rec, toWorld))
            {
                rig.Reblend();
                if (rig.IsSettled)
                {
                    _arrivedRecords.Add(rec);
                }
            }
        }

        for (int i = 0; i < _arrivedRecords.Count; ++i)
        {
            DynamicEntityRecord.RemoveReblending(_reblending, _arrivedRecords[i]);
        }

        _arrivedRecords.Clear();
        for (int i = 0; i < _animating.Count; ++i)
        {
            DynamicEntityRecord rec = _animating[i];
            if (rec.Skeleton is not { } rig ||
                !InViewForRepose(rec, toWorld))
            {
                continue;
            }

            Refii.Animations.Engine_ClipAnimator animator = ClipAnimatorFor(rec, rig);
            if (animator.WroteThisFrame)
            {
                continue;
            }

            if (animator.Begin(rec.Address, writeBones: true, out bool fold))
            {
                if (animator.IsSettled)
                {
                    _arrivedRecords.Add(rec);
                }
                else if (fold)
                {
                    _poseBatch.Add(animator);
                }
            }
        }

        for (int i = 0; i < _arrivedRecords.Count; ++i)
        {
            DynamicEntityRecord.RemoveAnimating(_animating, _arrivedRecords[i]);
        }

        _poseBatch.Finish();

        if (_disarticulatedList.Count > 0)
        {
            _arrivedRecords.Clear();
            ulong currentFrame = Refii.Core.Engine_ProcessFrame.Current;
            for (int i = 0; i < _disarticulatedList.Count; ++i)
            {
                DynamicEntityRecord rec = _disarticulatedList[i];
                if (rec.Disarticulated is not { } shatter ||
                    rec.Node is not { } node ||
                    rec.Skeleton is not { } rig ||
                    !GodotObject.IsInstanceValid(node))
                {
                    _arrivedRecords.Add(rec);
                    continue;
                }

                if (shatter.ReassemblyFinished)
                {
                    continue;
                }

                if (shatter.LastSteppedFrame != currentFrame)
                {
                    Transform3D entityWorld = node.IsInsideTree() ? node.GlobalTransform : toWorld * node.Transform;
                    shatter.Step(_lastFrameDelta, entityWorld, SampleActiveGround, default, 0);
                    shatter.LastSteppedFrame = currentFrame;
                    rig.ApplyModelSpacePoses(shatter.ModelPoses);
                    Refii.Entities.Engine_CorpseManager.SyncDisarticulatedBounds(node, shatter, entityWorld);
                }
            }

            for (int i = 0; i < _arrivedRecords.Count; ++i)
            {
                ReleaseDisarticulated(_arrivedRecords[i]);
            }
        }
    }

    /// <summary>
    /// Reads active shared primary view eye positions from <see cref="Refii.Core.Engine_VisibilityOracle"/>
    /// into <see cref="_poseViews"/> without bypassing <see cref="Refii.Core.Engine_Views.Primary"/>.
    /// </summary>
    private int ReadPoseViews()
    {
        if (Refii.Core.Engine_VisibilityOracle.ViewCount == 0)
        {
            Refii.Core.Engine_VisibilityOracle.BeginFrame(
                0, Refii.Core.Engine_Views.Primary(GetViewport()?.GetCamera3D()));
        }

        int count = 0;
        for (int i = 0; i < _poseViews.Length; ++i)
        {
            if (!Refii.Core.Engine_VisibilityOracle.TryGetViewEye(i, out Vector3 eye))
            {
                continue;
            }

            _poseViews[count++].Eye = eye;
        }

        _poseViewCount = count;
        return count;
    }

    /// <summary>
    /// Skips idle <see cref="HostBridge.GetDirtyAnimStates"/> polling on dormant non-character rigProps
    /// (zero active leaves across 3+ reads and unchanged guest state) until an entity delta/wake
    /// arrives or the slow reconcile cadence elapses. Pure.
    /// </summary>
    public static bool ShouldPollRigPropAnimState(
        bool isCharacterRig,
        int emptyLeafStreak,
        bool guestStateChanged,
        bool wakeRefresh,
        bool needsBatchRefresh,
        ref int dormantCountdown,
        int reconcileCadence = 15)
    {
        if (isCharacterRig || guestStateChanged || wakeRefresh || needsBatchRefresh || emptyLeafStreak < 3)
        {
            dormantCountdown = 0;
            return true;
        }

        if (dormantCountdown > 0)
        {
            --dormantCountdown;
            return false;
        }

        dormantCountdown = System.Math.Max(0, reconcileCadence - 1);
        return true;
    }

    private void PrepareGuestFrameAnimBatches(in Transform3D toWorld)
    {
        if (_rigged.Count == 0)
        {
            return;
        }

        Refii.Animations.Engine_TitleRig activeRig = Refii.Core.Engine_TitleGame.Active.Rig;
        bool wantPostOpsCap = activeRig.StatesPostOps;
        bool titleHasFacialRig = activeRig.Face is not null;
        _batchAnimEntities.Clear();
        _batchAnimReqFlags.Clear();
        _batchAnimators.Clear();
        _batchAnimRecords.Clear();
        ulong nowMs = Time.GetTicksMsec();
        bool cutsceneActive = Refii.Camera.Engine_CutsceneShot.Holds(HostBridge.IsInGame);

        for (int i = 0; i < _rigged.Count; ++i)
        {
            DynamicEntityRecord rec = _rigged[i];
            rec.CachedPoseGate = 2;
            uint addr = rec.Address;
            if (addr == 0u || rec.Disarticulated is not null)
            {
                continue;
            }

            Refii.Animations.Engine_ClipAnimator? animator = rec.Animator;
            bool isPrincipal = IsPrincipal(addr) || rec.HasFlag(EntityStateFlags.Principal);
            bool wakeRefresh = rec.HasFlag(EntityStateFlags.NeedsAnimWakeRefresh);
            if (!wakeRefresh &&
                !isPrincipal &&
                rec.HasDrawn &&
                _poseViewCount > 0 &&
                animator is not null &&
                !animator.NeedsBatchAnimRefresh(addr) &&
                !rec.HasFlag(EntityStateFlags.Highlighted) &&
                !rec.HasFlag(EntityStateFlags.AwaitingRig) &&
                rec.AnimatingIndex < 0 &&
                rec.ReblendingIndex < 0 &&
                _attachments.ParentOf(addr) == 0u)
            {
                Transform3D rigWorld = toWorld * rec.DrawnTransform;
                float minEyeDistSq = MinRigEyeDistanceSq(rec, rigWorld);
                if (!IsCutsceneStageRig(cutsceneActive, minEyeDistSq, true))
                {
                    if (rec.OracleSlot >= 0)
                    {
                        Refii.Core.Engine_VisibilityOracle.VisibilityTier visTier =
                            Refii.Core.Engine_VisibilityOracle.Query(rec.OracleSlot);
                        if (visTier == Refii.Core.Engine_VisibilityOracle.VisibilityTier.FrustumCulled ||
                            (visTier == Refii.Core.Engine_VisibilityOracle.VisibilityTier.Occluded &&
                             rec.HasFlag(EntityStateFlags.OracleShadowCulled)))
                        {
                            continue;
                        }

                        if (visTier == Refii.Core.Engine_VisibilityOracle.VisibilityTier.Occluded &&
                            rec.BoneWriteAskedMs != 0ul &&
                            nowMs - rec.BoneWriteAskedMs < 125ul)
                        {
                            continue;
                        }
                    }

                    float reach = DrawnReach(addr) + ReachSlackMetres;
                    bool reaching = ViewsReaching(rec, rigWorld.Origin, reach) != 0 ||
                        (rec.HasLiveBoundsCenter && ViewsReaching(rec, ResolveRigBoundsCenter(rec, rigWorld), reach) != 0);
                    if (!reaching)
                    {
                        continue;
                    }

                    if (rec.BoneWriteAskedMs != 0ul &&
                        minEyeDistSq > PoseFullRateRadius * PoseFullRateRadius &&
                        !FarRigPosesThisStep(addr, nowMs - rec.BoneWriteAskedMs))
                    {
                        continue;
                    }
                }
            }

            bool needsBatchRefresh = animator is null || animator.NeedsBatchAnimRefresh(addr);
            bool guestDeltaThisWalk = rec.LastDeltaSeq == _deltaWalkSeq && rec.LastDeltaChanged;
            bool isCharRig = isPrincipal || animator is null || animator.IsCharacterRig;
            if (!ShouldPollRigPropAnimState(
                    isCharRig,
                    rec.EmptyAnimLeafStreak,
                    guestDeltaThisWalk || rec.DirtyMask != HostBridge.AppearanceDirtyMask.None,
                    wakeRefresh,
                    needsBatchRefresh,
                    ref rec.DormantAnimPollCountdown))
            {
                continue;
            }

            bool wantPostOps = wantPostOpsCap && (animator is null || animator.IsCharacterRig);
            uint reqFlags = (wantPostOps ? HostBridge.AnimBatchHeader.RequestWantPostOps : 0u) |
                ((wakeRefresh || needsBatchRefresh)
                    ? HostBridge.AnimBatchHeader.RequestForceRefresh
                    : 0u);
            _batchAnimEntities.Add(addr);
            _batchAnimReqFlags.Add(reqFlags);
            _batchAnimators.Add(animator);
            _batchAnimRecords.Add(rec);
        }

        int count = _batchAnimEntities.Count;
        if (count == 0)
        {
            return;
        }

        float facialDist = Refii.Animations.Engine_ClipAnimator.ReadFacialDistance();

        _poseDeltaRequests.Clear();
        _poseDeltaAnimators.Clear();
        _poseDeltaWithinFaceDist.Clear();

        if (_batchAnimHeaders.Length < count)
        {
            _batchAnimHeaders = new HostBridge.AnimBatchHeader[System.Math.Max(count, _batchAnimHeaders.Length * 2)];
        }

        int remaining = count;
        for (int attempt = 0; attempt < 5 && remaining > 0; ++attempt)
        {
            System.Span<uint> entitiesSpan =
                System.Runtime.InteropServices.CollectionsMarshal.AsSpan(_batchAnimEntities).Slice(0, remaining);
            System.Span<uint> reqSpan =
                System.Runtime.InteropServices.CollectionsMarshal.AsSpan(_batchAnimReqFlags).Slice(0, remaining);
            System.Span<HostBridge.AnimBatchHeader> headersSpan =
                new System.Span<HostBridge.AnimBatchHeader>(_batchAnimHeaders, 0, remaining);

            uint polled = HostBridge.GetDirtyAnimStates(entitiesSpan, reqSpan, headersSpan, _batchLeafWords, _batchPostOpWords);
            if (polled == 0u)
            {
                break;
            }

            bool anyLeavesTrunc = false;
            bool anyPostsTrunc = false;
            int nextRemaining = 0;

            for (int i = 0; i < (int)polled; ++i)
            {
                ref readonly HostBridge.AnimBatchHeader hdr = ref headersSpan[i];
                byte st = hdr.Status;
                bool lTrunc = (st & HostBridge.AnimBatchHeader.StatusLeavesTruncated) != 0;
                bool pTrunc = (st & HostBridge.AnimBatchHeader.StatusPostOpsTruncated) != 0;
                if (lTrunc || pTrunc)
                {
                    anyLeavesTrunc |= lTrunc;
                    anyPostsTrunc |= pTrunc;
                    _batchAnimEntities[nextRemaining] = _batchAnimEntities[i];
                    _batchAnimReqFlags[nextRemaining] = _batchAnimReqFlags[i] | HostBridge.AnimBatchHeader.RequestForceRefresh;
                    _batchAnimators[nextRemaining] = _batchAnimators[i];
                    _batchAnimRecords[nextRemaining] = _batchAnimRecords[i];
                    ++nextRemaining;
                    continue;
                }

                uint entity = _batchAnimEntities[i];
                DynamicEntityRecord rec = _batchAnimRecords[i];
                bool wakeRefresh = rec.HasFlag(EntityStateFlags.NeedsAnimWakeRefresh);
                if (wakeRefresh)
                {
                    rec.SetFlag(EntityStateFlags.NeedsAnimWakeRefresh, false);
                }
                rec.CachedPoseGate = hdr.PoseGate;

                Refii.Animations.Engine_ClipAnimator? animator = _batchAnimators[i];
                if (animator is null)
                {
                    continue;
                }

                int leafWords = (int)hdr.LeafCount * 12;
                if (hdr.LeafCount == 0u && !animator.IsCharacterRig)
                {
                    if (rec.EmptyAnimLeafStreak < int.MaxValue)
                    {
                        ++rec.EmptyAnimLeafStreak;
                    }
                }
                else
                {
                    rec.EmptyAnimLeafStreak = 0;
                    rec.DormantAnimPollCountdown = 0;
                }
                System.ReadOnlySpan<uint> leafSlice = leafWords > 0 && (int)hdr.LeafOffset + leafWords <= _batchLeafWords.Length
                    ? new System.ReadOnlySpan<uint>(_batchLeafWords, (int)hdr.LeafOffset, leafWords)
                    : System.ReadOnlySpan<uint>.Empty;
                int postSliceLen = ((hdr.Status & HostBridge.AnimBatchHeader.StatusHasPostOpHeader) != 0 &&
                    (hdr.Status & HostBridge.AnimBatchHeader.StatusPostOpsUnchanged) == 0 &&
                    (int)hdr.PostOpOffset < _batchPostOpWords.Length)
                    ? _batchPostOpWords.Length - (int)hdr.PostOpOffset
                    : 0;
                System.ReadOnlySpan<uint> postSlice = postSliceLen > 0
                    ? new System.ReadOnlySpan<uint>(_batchPostOpWords, (int)hdr.PostOpOffset, postSliceLen)
                    : System.ReadOnlySpan<uint>.Empty;
                animator.ApplyBatchAnimState(entity, in hdr, leafSlice, postSlice);

                if ((hdr.AnimFlags & 8u) != 0u)
                {
                    continue;
                }

                bool withinFacialDist = false;
                if (titleHasFacialRig && animator.HasFacialRig)
                {
                    float distSq = rec.HasDrawn
                        ? NearestEyeDistanceSq((toWorld * rec.DrawnTransform).Origin)
                        : 0f;
                    withinFacialDist = Refii.Animations.Engine_ClipAnimator.ShouldStreamFacialQuats(true, distSq, facialDist);
                }

                bool isPrincipal = IsPrincipal(entity) || rec.HasFlag(EntityStateFlags.Principal);
                bool wantSparseScales = isPrincipal ||
                    animator.IsCharacterRig ||
                    (animator.Rig?.HasNonUnitStatedLanes == true) ||
                    animator.NeedsPoseDeltaRefresh(entity);
                if (wantSparseScales || withinFacialDist)
                {
                    uint deltaReq = (wantSparseScales ? HostBridge.PoseDeltaRequest.RequestSparseScales : 0u) |
                        (withinFacialDist ? HostBridge.PoseDeltaRequest.RequestFacialQuats : 0u) |
                        ((wakeRefresh || animator.NeedsPoseDeltaRefresh(entity)) ? HostBridge.PoseDeltaRequest.RequestForceRefresh : 0u);
                    _poseDeltaRequests.Add(new HostBridge.PoseDeltaRequest { Entity = entity, RequestFlags = deltaReq });
                    // Index alignment invariant: _poseDeltaAnimators and _poseDeltaWithinFaceDist
                    // must remain 1:1 with _poseDeltaRequests so deltas apply to the exact requester.
                    _poseDeltaAnimators.Add(animator);
                    _poseDeltaWithinFaceDist.Add(withinFacialDist);
                }
            }

            if (anyLeavesTrunc)
            {
                _batchLeafWords = new uint[_batchLeafWords.Length * 2];
            }
            if (anyPostsTrunc)
            {
                _batchPostOpWords = new uint[_batchPostOpWords.Length * 2];
            }
            remaining = nextRemaining;
        }

        int deltaCount = _poseDeltaRequests.Count;
        if (deltaCount == 0)
        {
            return;
        }

        if (_poseDeltaHeaders.Length < deltaCount)
        {
            _poseDeltaHeaders = new HostBridge.PoseDeltaHeader[System.Math.Max(deltaCount, _poseDeltaHeaders.Length * 2)];
        }

        int deltaRemaining = deltaCount;
        for (int attempt = 0; attempt < 5 && deltaRemaining > 0; ++attempt)
        {
            System.Span<HostBridge.PoseDeltaRequest> deltaReqSpan =
                System.Runtime.InteropServices.CollectionsMarshal.AsSpan(_poseDeltaRequests).Slice(0, deltaRemaining);
            System.Span<HostBridge.PoseDeltaHeader> deltaHdrSpan =
                new System.Span<HostBridge.PoseDeltaHeader>(_poseDeltaHeaders, 0, deltaRemaining);

            uint polled = HostBridge.GetPoseDeltas(deltaReqSpan, deltaHdrSpan, _poseDeltaScales, _poseDeltaFacial);
            if (polled == 0u)
            {
                break;
            }

            bool scalesTrunc = false;
            bool facialTrunc = false;
            int nextDeltaRemaining = 0;

            for (int i = 0; i < (int)polled; ++i)
            {
                ref readonly HostBridge.PoseDeltaHeader dh = ref deltaHdrSpan[i];
                byte st = dh.Status;
                bool sT = (st & HostBridge.PoseDeltaHeader.StatusScalesTruncated) != 0;
                bool fT = (st & HostBridge.PoseDeltaHeader.StatusFacialTruncated) != 0;
                if (sT || fT)
                {
                    scalesTrunc |= sT;
                    facialTrunc |= fT;
                    HostBridge.PoseDeltaRequest retryReq = deltaReqSpan[i];
                    retryReq.RequestFlags |= HostBridge.PoseDeltaRequest.RequestForceRefresh;
                    deltaReqSpan[nextDeltaRemaining] = retryReq;
                    _poseDeltaAnimators[nextDeltaRemaining] = _poseDeltaAnimators[i];
                    _poseDeltaWithinFaceDist[nextDeltaRemaining] = _poseDeltaWithinFaceDist[i];
                    ++nextDeltaRemaining;
                    continue;
                }

                System.ReadOnlySpan<HostBridge.SparseScale> scaleSlice =
                    dh.ScaleCount > 0 && (int)dh.ScaleOffset + dh.ScaleCount <= _poseDeltaScales.Length
                        ? new System.ReadOnlySpan<HostBridge.SparseScale>(_poseDeltaScales, (int)dh.ScaleOffset, dh.ScaleCount)
                        : System.ReadOnlySpan<HostBridge.SparseScale>.Empty;
                System.ReadOnlySpan<HostBridge.FacialQuat> faceSlice =
                    dh.FacialCount > 0 && (int)dh.FacialOffset + dh.FacialCount <= _poseDeltaFacial.Length
                        ? new System.ReadOnlySpan<HostBridge.FacialQuat>(_poseDeltaFacial, (int)dh.FacialOffset, dh.FacialCount)
                        : System.ReadOnlySpan<HostBridge.FacialQuat>.Empty;

                _poseDeltaAnimators[i].ApplyBatchPoseDelta(
                    dh.Entity, in dh, scaleSlice, faceSlice, _poseDeltaWithinFaceDist[i]);
            }

            if (scalesTrunc)
            {
                _poseDeltaScales = new HostBridge.SparseScale[_poseDeltaScales.Length * 2];
            }
            if (facialTrunc)
            {
                _poseDeltaFacial = new HostBridge.FacialQuat[_poseDeltaFacial.Length * 2];
            }
            deltaRemaining = nextDeltaRemaining;
        }
    }

    private readonly System.Collections.Generic.List<uint> _shadowChildScratch = new();

    private void SetOracleCullState(DynamicEntityRecord rec, MeshInstance3D node, bool cullMesh, bool cullShadow, bool propagateToChildren = true)
    {
        bool noShadowFlag = rec.CasterFlags != 0xFFFFFFFFu && (rec.CasterFlags & 0x40u) != 0u;
        MeshInstance3D? proxy = Refii.Entities.Engine_ShadowProxy.ProxyOf(node);
        bool childProxy = proxy is not null && ReferenceEquals(proxy.GetParent(), node);
        bool wantShadowOnlyMode = cullMesh && !cullShadow &&
            (childProxy || (proxy is null && !noShadowFlag && !Refii.Entities.Engine_ShadowProxy.IsProxied(node.GetInstanceId())));

        if (cullMesh == rec.HasFlag(EntityStateFlags.OracleMeshCulled) &&
            cullShadow == rec.HasFlag(EntityStateFlags.OracleShadowCulled) &&
            wantShadowOnlyMode == rec.HasFlag(EntityStateFlags.OracleRidHidden))
        {
            return;
        }

        if (wantShadowOnlyMode)
        {
            if (!rec.HasFlag(EntityStateFlags.OracleMeshCulled))
            {
                rec.SetFlag(EntityStateFlags.OracleMeshCulled, true);
                ++OracleMeshCulledCount;
            }

            bool guestDrawn = rec.LastLook.VisualOnly.Drawn(IsPrincipal(rec.Address));
            bool heroHidden = SkipHeroRendering && IsHero(rec.Address);
            bool wantNodeVisible = guestDrawn && !heroHidden;
            if (node.Visible != wantNodeVisible)
            {
                node.Visible = wantNodeVisible;
            }

            if (childProxy)
            {
                RenderingServer.InstanceSetVisible(node.GetInstance(), false);
            }
            else if (node.CastShadow != GeometryInstance3D.ShadowCastingSetting.ShadowsOnly)
            {
                node.CastShadow = GeometryInstance3D.ShadowCastingSetting.ShadowsOnly;
            }
            rec.SetFlag(EntityStateFlags.OracleRidHidden, true);
        }
        else
        {
            if (rec.HasFlag(EntityStateFlags.OracleRidHidden))
            {
                rec.SetFlag(EntityStateFlags.OracleRidHidden, false);
                if (childProxy && !cullMesh && node.Visible)
                {
                    RenderingServer.InstanceSetVisible(node.GetInstance(), true);
                }
                else if (node.CastShadow == GeometryInstance3D.ShadowCastingSetting.ShadowsOnly &&
                    !noShadowFlag && !Refii.Entities.Engine_ShadowProxy.IsProxied(node.GetInstanceId()))
                {
                    node.CastShadow = GeometryInstance3D.ShadowCastingSetting.On;
                }
            }

            if (cullMesh)
            {
                if (!rec.HasFlag(EntityStateFlags.OracleMeshCulled))
                {
                    rec.SetFlag(EntityStateFlags.OracleMeshCulled, true);
                    ++OracleMeshCulledCount;
                }
                if (node.Visible)
                {
                    node.Visible = false;
                }
            }
            else if (rec.HasFlag(EntityStateFlags.OracleMeshCulled))
            {
                rec.SetFlag(EntityStateFlags.OracleMeshCulled, false);
                if (OracleMeshCulledCount > 0) --OracleMeshCulledCount;
                bool guestDrawn = rec.LastLook.VisualOnly.Drawn(IsPrincipal(rec.Address));
                bool heroHidden = SkipHeroRendering && IsHero(rec.Address);
                bool wantVisible = guestDrawn && !heroHidden;
                if (node.Visible != wantVisible)
                {
                    node.Visible = wantVisible;
                }
            }
        }

        Refii.Entities.Engine_ShadowSkeletons.SetOracleCullVisibility(node, cullShadow, cullMesh);
        if (Refii.Core.Engine_RendererMode.ClassicActive)
        {
            Refii.Models.Engine_ClassicCasters.SetHiZSuppressed(node, cullMesh && !cullShadow);
        }

        if (cullShadow)
        {
            if (!rec.HasFlag(EntityStateFlags.OracleShadowCulled))
            {
                rec.SetFlag(EntityStateFlags.OracleShadowCulled, true);
                ++OracleShadowCulledCount;
                if (proxy is not null)
                {
                    proxy.Visible = false;
                }
                else if (node.CastShadow != GeometryInstance3D.ShadowCastingSetting.Off)
                {
                    node.CastShadow = GeometryInstance3D.ShadowCastingSetting.Off;
                }
            }
        }
        else
        {
            bool removedShadowCull = rec.HasFlag(EntityStateFlags.OracleShadowCulled);
            if (removedShadowCull)
            {
                rec.SetFlag(EntityStateFlags.OracleShadowCulled, false);
                if (OracleShadowCulledCount > 0) --OracleShadowCulledCount;
            }
            if (proxy is not null)
            {
                proxy.Visible = Refii.Entities.Engine_ShadowSkeletons.IsProxyVisible(node);
            }
            else if (removedShadowCull && node.Visible && !noShadowFlag && !wantShadowOnlyMode &&
                !Refii.Entities.Engine_ShadowProxy.IsProxied(node.GetInstanceId()))
            {
                node.CastShadow = GeometryInstance3D.ShadowCastingSetting.On;
            }
        }

        if (propagateToChildren && rec.Address != 0u && !IsPrincipal(rec.Address))
        {
            _attachments.ChildrenOfParent(rec.Address, _shadowChildScratch);
            for (int c = 0; c < _shadowChildScratch.Count; ++c)
            {
                uint childAddr = _shadowChildScratch[c];
                if (childAddr == 0u || IsPrincipal(childAddr) ||
                    !_entities.TryGetValue(childAddr, out DynamicEntityRecord? childRec) ||
                    childRec.Node is not { } childNode || !GodotObject.IsInstanceValid(childNode))
                {
                    continue;
                }

                SetOracleCullState(childRec, childNode, cullMesh: cullMesh, cullShadow: cullShadow, propagateToChildren: false);
            }
        }
    }

    private void ApplyDrawn(bool fromWalk = false)
    {
        ++Refii.Entities.Engine_DrawnFrame.Frames;
        long lap = System.Diagnostics.Stopwatch.GetTimestamp();
        if (!fromWalk)
        {
            ResampleMovers();
            Refii.Core.Engine_FramePhases.Lap("ent.drawn.movers", ref lap);
            ResampleAnimation();
            Refii.Core.Engine_FramePhases.Lap("ent.drawn.animation", ref lap);
        }
        PlaceAttached();
        Refii.Core.Engine_FramePhases.Lap("ent.drawn.attached", ref lap);
        Refii.Entities.Engine_ShadowSkeletons.EndWalk();
        Refii.Core.Engine_FramePhases.Lap("ent.drawn.shadows", ref lap);

        if (_traceRemaining > 0 &&
            _entities.TryGetValue(_traceAddress, out DynamicEntityRecord? traceRec) &&
            traceRec.Node is { } traced &&
            IsInstanceValid(traced))
        {
            SampleTrace(_traceAddress, traced, StatedOf(_traceAddress, traced.Transform), traceRec.Skeleton);
        }
    }

    private void ResampleMovers()
    {
        if (_movers.Count == 0)
        {
            return;
        }

        ReadPoseViews();
        Transform3D toWorld = GlobalTransform;

        _arrivedRecords.Clear();
        double drawTick = Refii.Entities.Engine_DrawnFrame.DrawTick;
        bool cutsceneActive = Refii.Camera.Engine_CutsceneShot.Holds(HostBridge.IsInGame);
        for (int i = 0; i < _movers.Count; ++i)
        {
            DynamicEntityRecord rec = _movers[i];
            if (rec.Timeline is not { } body ||
                rec.Node is not { } node ||
                !IsInstanceValid(node) ||
                body.Settled)
            {
                _arrivedRecords.Add(rec);
                continue;
            }

            double? sharedHeroDelay = rec.Address == _principals.Hero ? GameWorld.CameraDelayUsec : null;
            Transform3D advanced = cutsceneActive
                ? body.AdvanceTickLocked(drawTick)
                : body.Advance(Refii.Entities.Engine_DrawnFrame.NowUsec, drawTick, sharedHeroDelay);
            if (InViewForRepose(rec, toWorld))
            {
                advanced = Refii.Entities.Engine_EntityAppearance.Scaled(advanced, rec.LastLook);
                Place(rec, node, advanced);
            }
            if (body.Settled)
            {
                _arrivedRecords.Add(rec);
            }
        }

        for (int i = 0; i < _arrivedRecords.Count; ++i)
        {
            DynamicEntityRecord.RemoveMover(_movers, _arrivedRecords[i]);
        }
    }

    private Transform3D Drawn(DynamicEntityRecord rec, HostBridge.GuestEntity entity, Transform3D stated)
    {
        bool canInterpolate = entity.Interpolate || rec.Skeleton is not null;
        if (!canInterpolate)
        {
            rec.Timeline = null;
            DynamicEntityRecord.RemoveMover(_movers, rec);
            ++LiveOnlyEntities;
            return stated;
        }

        uint tick = Refii.Core.Engine_TickClock.GuestGameTick;
        if (rec.Timeline is not { } body)
        {
            body = new Refii.Core.Engine_TickTimeline();
            body.Reset(tick, stated);
            rec.Timeline = body;
            ++LiveOnlyEntities;
            return stated;
        }

        bool cutsceneActive = Refii.Camera.Engine_CutsceneShot.Holds(HostBridge.IsInGame);
        double? sharedHeroDelay = rec.Address == _principals.Hero ? GameWorld.CameraDelayUsec : null;
        if (_walkTornThisFrame && !body.Empty)
        {
            Transform3D carried = cutsceneActive
                ? body.AdvanceTickLocked(Refii.Entities.Engine_DrawnFrame.DrawTick)
                : body.Advance(Refii.Entities.Engine_DrawnFrame.NowUsec,
                    Refii.Entities.Engine_DrawnFrame.DrawTick, sharedHeroDelay);
            if (body.Settled)
            {
                DynamicEntityRecord.RemoveMover(_movers, rec);
                ++LiveOnlyEntities;
                return stated;
            }

            DynamicEntityRecord.HotAdd(_movers, rec, ref rec.MoverIndex);
            ++BlendedEntities;
            return carried;
        }

        bool moved = !stated.Origin.IsEqualApprox(body.Newest.Origin) ||
            !stated.Basis.IsEqualApprox(body.Newest.Basis);
        bool cutsceneCutSnap = cutsceneActive &&
            Refii.Camera.Engine_CutsceneShot.CutsceneCameraCutTick == tick;

        if (moved && (cutsceneCutSnap || body.Newest.Origin.DistanceSquaredTo(stated.Origin) >
            Refii.Core.Engine_TickTimeline.TeleportMetres * Refii.Core.Engine_TickTimeline.TeleportMetres))
        {
            body.Reset(tick, stated);
            DynamicEntityRecord.RemoveMover(_movers, rec);
            ++LiveOnlyEntities;
            return stated;
        }

        if (moved)
        {
            body.Observe(tick, stated);
            DynamicEntityRecord.HotAdd(_movers, rec, ref rec.MoverIndex);
            Refii.Entities.Engine_DrawnFrame.NoteRestated();
        }
        else if (!body.Settled)
        {
            // Explicitly observe unchanged positions while an active mover slows down so
            // Engine_ArrivalFit collapses at StillUsec (125 ms) instead of AutoStillUsec (210 ms).
            body.Observe(tick, stated);
        }

        Transform3D drawn = cutsceneActive
            ? body.AdvanceTickLocked(Refii.Entities.Engine_DrawnFrame.DrawTick)
            : body.Advance(Refii.Entities.Engine_DrawnFrame.NowUsec,
                Refii.Entities.Engine_DrawnFrame.DrawTick, sharedHeroDelay);
        if (body.Settled)
        {
            DynamicEntityRecord.RemoveMover(_movers, rec);
            ++LiveOnlyEntities;
            return stated;
        }

        DynamicEntityRecord.HotAdd(_movers, rec, ref rec.MoverIndex);
        ++BlendedEntities;
        return drawn;
    }

}
