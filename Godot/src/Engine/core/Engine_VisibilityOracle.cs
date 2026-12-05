using System;
using System.Runtime.InteropServices;
using Godot;
using Refii.Entities;

namespace Refii.Core;

/// <summary>
/// Unified single-source-of-truth CPU+GPU visibility oracle (DRY across Fable 2 and Fable 3):
/// <list type="bullet">
/// <item><description>Extracts View 0 (+ split-screen View 1) frustums, eyes, and camera velocities once per frame.</description></item>
/// <item><description>Tracks up to 4,096 bounding volumes (characters, cloth, FX, lights, props, volumetrics, water) in a zero-alloc slot pool.</description></item>
/// <item><description>Consumes asynchronous Reversed-Z GPU Hi-Z readbacks from <see cref="Refii.Lighting.Engine_HiZPyramidEffect"/>.</description></item>
/// <item><description>Enforces AAA anti-popping hysteresis: 0-frame instant wake-up, 5-frame conservative sleep, rapid-turn/teleport bypass, near-corner guard, and 8 Hz / 18 m outdoor shadow-bleed permission.</description></item>
/// </list>
/// </summary>
public static class Engine_VisibilityOracle
{
    public const int MaxSlots = 8192;
    public const int MaxAuditSlots = 1024;
    public const int BitWordCount = MaxSlots / 32; // 256 uints = 1024 bytes
    public const int AuditBitWordCount = MaxAuditSlots / 32; // 32 uints = 128 bytes
    public const int SleepAfterFrames = 5;
    public const float RapidTurnDegrees = 12.0f;
    public const float TeleportMetres = 3.0f;
    public const int RapidTurnBypassFrames = 3;
    public const float DefaultNearGuardMetres = 1.5f;
    public const float DefaultFarDistanceMetres = 40.0f;
    public const float DefaultSunShadowBleedRadiusMetres = 18.0f;
    public const float SunShadowBleedRadiusMetres = DefaultSunShadowBleedRadiusMetres;
    public const double SunShadowBleedIntervalSec = 1.0 / 8.0;

    /// <summary>
    /// Diagnostic toggle to force-bypass GPU Hi-Z sleeping while keeping shared frustum culling active.
    /// No user-facing CVar; automatically enabled on Forward+ desktop.
    /// </summary>
    public static bool DebugDisableHiZ { get; set; }

    /// <summary>Freeze Camera Pose for Dev Menu inspection: locks View 0 frustum &amp; Hi-Z pyramid while Free-Cam moves.</summary>
    private static bool _freezeCamera;
    public static bool FreezeCamera
    {
        get => _freezeCamera;
        set
        {
            lock (Sync)
            {
                _freezeCamera = value;
                Views[0].HasFrozenSnapshot = value && Views[0].Active;
            }
        }
    }

    /// <summary>Gated 2 Hz behind-wall leak audit toggle (0.00 ms overhead when false).</summary>
    private static bool _deepAuditEnabled;
    public static bool DeepAuditEnabled
    {
        get => _deepAuditEnabled;
        set
        {
            lock (Sync)
            {
                _deepAuditEnabled = value;
                if (!value)
                {
                    _auditCount = 0;
                    _hasAuditReadback = false;
                }
            }
        }
    }

    /// <summary>Gated 2 Hz Hi-Z depth pyramid PiP texture readback toggle (0.00 ms overhead when false).</summary>
    public static bool HiZPreviewEnabled { get; set; }

    public static bool Enabled => !Engine_AppRoot.IsTestHost;

    public readonly record struct CategoryBreakdown(
        VisibilityCategory Category,
        int Total,
        int VisibleNear,
        int VisibleFar,
        int DistanceCulled,
        int FrustumCulled,
        int HiZOccluded);

    public enum VisibilityCategory : byte
    {
        Character = 0,
        Cloth = 1,
        Fx = 2,
        Light = 3,
        Prop = 4,
        Volumetric = 5,
        Water = 6,
    }

    public enum VisibilityTier : byte
    {
        VisibleNear = 0,
        VisibleFar = 1,
        Occluded = 2,
        FrustumCulled = 3,
    }

    public readonly record struct OracleStats(
        int Registered,
        int HighWaterSlot,
        int OccludedRigs,
        int OccludedLights,
        int OccludedFx,
        bool HiZActive,
        int BypassFrames,
        int OccludedProps = 0,
        int OccludedVolumetrics = 0,
        int OccludedWater = 0);

    private struct ViewState
    {
        public bool Active;
        public Vector3 Eye;
        public Vector3 Forward;
        public Plane[] Planes;
        public bool HasPrevious;
        public bool HasFrozenSnapshot;
        public Transform3D CamTransform;
        public Projection CamProjection;
    }

    private struct SlotEntry
    {
        public bool Active;
        public VisibilityCategory Category;
        public Vector3 Center;
        public Vector3 HalfExtents;
        public float BoundingRadius;
        public float NearGuardMetres;
        public float FarDistanceSq;
        public byte OccludedFrames;
        public bool WasCulled;
        public bool WasOutsideFrustum;
        public VisibilityTier LastTier;
        public double LastShadowPoseSec;
    }

    /// <summary>GPU query layout matching <c>fable_hiz_query.glsl</c> (32 bytes per entry).</summary>
    [StructLayout(LayoutKind.Sequential)]
    public struct GpuQueryBounds
    {
        public float CenterX, CenterY, CenterZ, Radius;
        public float HalfX, HalfY, HalfZ, Pad;
    }

    private static readonly object Sync = new();
    private static readonly SlotEntry[] Slots = new SlotEntry[MaxSlots];
    private static readonly int[] FreeStack = new int[MaxSlots];
    private static int _freeTop = InitFreeStack();
    private static int _activeCount;
    private static int _highWater;

    private static readonly ViewState[] Views =
    {
        new() { Planes = new Plane[6] },
        new() { Planes = new Plane[6] },
    };

    private static readonly uint[][] GpuReadbackBits =
    {
        new uint[BitWordCount],
        new uint[BitWordCount],
    };

    private static readonly bool[] HasReadbackForView = new bool[2];
    private static readonly bool[] HasPendingEvalForView = new bool[2];
    private static ulong _frameCounter;
    private static ulong _lastBeginProcessFrame = ulong.MaxValue;
    private static ulong _lastEvalFrame = ulong.MaxValue;
    private static ulong _lastReadbackFrame;
    private static int _hiZBypassFrames;
    private static double _currentTimeSec;
    private static int _activeViewCount;
    private static GpuQueryBounds[]? _auditBounds;
    private static uint[]? _auditReadbackBits;
    private static int _auditCount;
    private static bool _hasAuditReadback;
    private static ulong _auditGeneration;

    public static int AuditQueryCount => _deepAuditEnabled ? _auditCount : 0;
    public static ulong AuditGeneration => _auditGeneration;

    public static int ActiveCount => _activeCount;
    public static int ViewCount => _activeViewCount;
    public static int ActiveViewMask
    {
        get
        {
            int mask = 0;
            if (Views[0].Active) mask |= 1;
            if (Views[1].Active) mask |= 2;
            return mask;
        }
    }

    public static bool IsHiZBypassed => _hiZBypassFrames > 0 || DebugDisableHiZ;
    public static double CurrentTimeSeconds => _currentTimeSec;

    private static int InitFreeStack()
    {
        for (int i = 0; i < MaxSlots; i++)
        {
            FreeStack[i] = MaxSlots - 1 - i;
        }

        return MaxSlots;
    }

    /// <summary>Conservative Reversed-Z tile reduction helper (near = 1.0, far = 0.0). Pure.</summary>
    public static float ConservativeMinDepth(float d00, float d01, float d10, float d11) =>
        MathF.Min(MathF.Min(d00, d01), MathF.Min(d10, d11));

    /// <summary>Reversed-Z Hi-Z visibility test helper (near = 1.0, far = 0.0). Pure.</summary>
    public static bool IsReversedZVisible(float zNearest, float hizFarthest, float epsilon = 1e-4f) =>
        zNearest >= hizFarthest - epsilon;

    /// <summary>
    /// Pure hysteresis evaluation helper: returns next occluded streak and visibility tier.
    /// Zero-frame instant wake when <paramref name="gpuVisible"/> or <paramref name="withinNearGuard"/>
    /// or <paramref name="bypassHiZ"/>; sleeps only after <paramref name="sleepAfterFrames"/> consecutive occluded frames.
    /// </summary>
    public static (byte NextStreak, bool IsOccluded) EvaluateHysteresisStep(
        byte currentStreak,
        bool gpuVisible,
        bool withinNearGuard,
        bool bypassHiZ,
        int sleepAfterFrames = SleepAfterFrames)
    {
        if (gpuVisible || withinNearGuard || bypassHiZ)
        {
            return (0, false);
        }

        byte next = currentStreak < byte.MaxValue ? (byte)(currentStreak + 1) : byte.MaxValue;
        return (next, next >= sleepAfterFrames);
    }

    /// <summary>Extracts active camera eyes, forwards, velocity bypasses, and 6 frustum planes once per frame.</summary>
    public static void BeginFrame(double deltaSec, Camera3D? fallbackCamera = null)
    {
        if (Engine_AppRoot.IsTestHost)
        {
            if (!_freezeCamera)
            {
                _frameCounter++;
                _currentTimeSec += Math.Max(0.0, deltaSec);
                if (_hiZBypassFrames > 0)
                {
                    _hiZBypassFrames--;
                }
            }

            return;
        }

        if (_freezeCamera && Views[0].HasFrozenSnapshot)
        {
            return;
        }

        ulong procFrame = Engine.GetProcessFrames();
        if (procFrame != _lastBeginProcessFrame)
        {
            _lastBeginProcessFrame = procFrame;
            _frameCounter++;
            _currentTimeSec += Math.Max(0.0, deltaSec);
            if (_hiZBypassFrames > 0)
            {
                _hiZBypassFrames--;
            }
        }

        System.Collections.Generic.IReadOnlyList<Camera3D> cameras = Engine_Views.Cameras(fallbackCamera);
        Camera3D? cam0 = cameras.Count > 0 ? cameras[0] : Engine_Views.FirstViewport?.GetCamera3D();
        if (cam0 is not null || fallbackCamera is not null || !Views[0].Active)
        {
            UpdateCameraView(0, cam0);
        }

        Camera3D? cam1 = cameras.Count > 1 ? cameras[1] : Engine_Views.SecondViewport?.GetCamera3D();
        UpdateCameraView(1, cam1);
        _activeViewCount = (Views[0].Active ? 1 : 0) + (Views[1].Active ? 1 : 0);
    }

    private static void UpdateCameraView(int index, Camera3D? camera)
    {
        ref ViewState view = ref Views[index];
        if (index == 0 && _freezeCamera && view.HasFrozenSnapshot)
        {
            return;
        }

        if (camera is null || !GodotObject.IsInstanceValid(camera) || !camera.IsInsideTree())
        {
            view.Active = false;
            view.HasPrevious = false;
            return;
        }

        Vector3 eye = camera.GlobalPosition;
        Vector3 forward = (-camera.GlobalTransform.Basis.Z).Normalized();
        if (view.HasPrevious)
        {
            float distSq = view.Eye.DistanceSquaredTo(eye);
            float turnDeg = Mathf.RadToDeg(view.Forward.AngleTo(forward));
            if (distSq > TeleportMetres * TeleportMetres || turnDeg > RapidTurnDegrees)
            {
                _hiZBypassFrames = RapidTurnBypassFrames;
            }
        }

        view.Active = true;
        view.Eye = eye;
        view.Forward = forward;
        view.HasPrevious = true;

        // Zero-alloc outward frustum plane extraction (matching GameEntities.CapturePoseViews).
        Projection projection = camera.GetCameraProjection();
        Transform3D camTransform = camera.GetCameraTransform();
        view.CamTransform = camTransform;
        view.CamProjection = projection;
        if (index == 0 && _freezeCamera)
        {
            view.HasFrozenSnapshot = true;
        }
        Plane[] planes = view.Planes;
        ExtractFrustumPlanes(camera, planes);
    }

    /// <summary>Extracts 6 outward-facing frustum planes from <paramref name="camera"/> with zero allocations.</summary>
    public static bool ExtractFrustumPlanes(Camera3D? camera, Plane[] into)
    {
        if (camera is null || !GodotObject.IsInstanceValid(camera) || into.Length < 6)
        {
            return false;
        }

        Projection projection = camera.GetCameraProjection();
        Transform3D camTransform = camera.GetCameraTransform();
        into[0] = camTransform * projection.GetProjectionPlane(Projection.Planes.Near);
        into[1] = camTransform * projection.GetProjectionPlane(Projection.Planes.Far);
        into[2] = camTransform * projection.GetProjectionPlane(Projection.Planes.Left);
        into[3] = camTransform * projection.GetProjectionPlane(Projection.Planes.Top);
        into[4] = camTransform * projection.GetProjectionPlane(Projection.Planes.Right);
        into[5] = camTransform * projection.GetProjectionPlane(Projection.Planes.Bottom);
        return true;
    }

    /// <summary>Computes the 8 world-space corners of View 0's camera frustum (useful when frozen for wireframe visualization).</summary>
    public static bool TryGetViewFrustumCorners(Vector3[] corners8)
    {
        if (corners8.Length < 8)
        {
            return false;
        }

        lock (Sync)
        {
            ref readonly ViewState view = ref Views[0];
            if (!view.Active)
            {
                return false;
            }

            float zNear = MathF.Max(0.05f, view.CamProjection.GetZNear());
            float zFar = MathF.Min(MathF.Max(zNear + 1f, view.CamProjection.GetZFar()), 160f);
            float halfFovY = Mathf.DegToRad(Math.Clamp(view.CamProjection.GetFov() * 0.5f, 1f, 89f));
            float aspect = MathF.Max(0.1f, view.CamProjection.GetAspect());
            float tanY = MathF.Tan(halfFovY);

            float nh = zNear * tanY;
            float nw = nh * aspect;
            float fh = zFar * tanY;
            float fw = fh * aspect;

            Transform3D xform = view.CamTransform;
            corners8[0] = xform * new Vector3(-nw, -nh, -zNear);
            corners8[1] = xform * new Vector3(nw, -nh, -zNear);
            corners8[2] = xform * new Vector3(nw, nh, -zNear);
            corners8[3] = xform * new Vector3(-nw, nh, -zNear);
            corners8[4] = xform * new Vector3(-fw, -fh, -zFar);
            corners8[5] = xform * new Vector3(fw, -fh, -zFar);
            corners8[6] = xform * new Vector3(fw, fh, -zFar);
            corners8[7] = xform * new Vector3(-fw, fh, -zFar);
            return true;
        }
    }

    /// <summary>Test seam: sets camera state and 6 outward-facing frustum planes without Godot nodes.</summary>
    internal static void SetTestView(int index, bool active, Vector3 eye, Vector3 forward, Plane[]? planes, double timeStepSec = 1.0 / 60.0)
    {
        if (index is < 0 or >= 2)
        {
            return;
        }

        if (_freezeCamera && Views[0].HasFrozenSnapshot)
        {
            return;
        }

        if (index == 0)
        {
            _frameCounter++;
            _currentTimeSec += Math.Max(0.0, timeStepSec);
            if (_hiZBypassFrames > 0)
            {
                _hiZBypassFrames--;
            }
        }

        ref ViewState view = ref Views[index];
        if (!active)
        {
            view.Active = false;
            view.HasPrevious = false;
            _activeViewCount = (Views[0].Active ? 1 : 0) + (Views[1].Active ? 1 : 0);
            return;
        }

        Vector3 normFwd = forward.LengthSquared() > 1e-6f ? forward.Normalized() : Vector3.Forward;
        if (view.HasPrevious)
        {
            float distSq = view.Eye.DistanceSquaredTo(eye);
            float turnDeg = Mathf.RadToDeg(view.Forward.AngleTo(normFwd));
            if (distSq > TeleportMetres * TeleportMetres || turnDeg > RapidTurnDegrees)
            {
                _hiZBypassFrames = RapidTurnBypassFrames;
            }
        }

        view.Active = true;
        view.Eye = eye;
        view.Forward = normFwd;
        view.HasPrevious = true;
        if (planes is not null)
        {
            int count = Math.Min(6, planes.Length);
            for (int p = 0; p < count; p++)
            {
                view.Planes[p] = planes[p];
            }
        }

        _activeViewCount = (Views[0].Active ? 1 : 0) + (Views[1].Active ? 1 : 0);
    }

    public static bool TryGetViewEye(int viewIndex, out Vector3 eye)
    {
        if (viewIndex is >= 0 and < 2 && Views[viewIndex].Active)
        {
            eye = Views[viewIndex].Eye;
            return true;
        }

        eye = Vector3.Zero;
        return false;
    }

    public static Plane[]? GetViewPlanes(int viewIndex) =>
        viewIndex is >= 0 and < 2 && Views[viewIndex].Active ? Views[viewIndex].Planes : null;

    public static bool TryGetViewPlanes(int viewIndex, out Plane[] planes)
    {
        if (viewIndex is >= 0 and < 2 && Views[viewIndex].Active)
        {
            planes = Views[viewIndex].Planes;
            return true;
        }

        planes = Array.Empty<Plane>();
        return false;
    }

    public static bool IsAabbInView(Aabb worldBox, Plane[] planes, float margin = 0f) =>
        AabbIntersectsFrustum(planes, worldBox.GetCenter(), worldBox.Size * 0.5f, margin);

    public static bool IsAabbInView(Aabb localBox, Transform3D placed, Plane[] planes, float margin = 0f) =>
        IsAabbInView(placed * localBox, planes, margin);

    /// <summary>Tests a world bounding sphere against a frustum plane slice ( planes face outward ).</summary>
    public static bool IsSphereInFrustum(Plane[] frustum, int planeCount, Vector3 center, float radius)
    {
        int count = Math.Min(planeCount, frustum.Length);
        for (int i = 0; i < count; i++)
        {
            if (frustum[i].DistanceTo(center) > radius)
            {
                return false;
            }
        }

        return true;
    }

    public static bool IsSphereInFrustum(Plane[] frustum, Vector3 center, float radius) =>
        IsSphereInFrustum(frustum, frustum.Length, center, radius);

    /// <summary>Tests a world bounding sphere against all active shared frustums (no duplicate plane extraction).</summary>
    public static bool IsSphereInAnyView(Vector3 center, float radius, float margin = 0.25f)
    {
        bool anyActive = false;
        for (int v = 0; v < Views.Length; v++)
        {
            if (!Views[v].Active)
            {
                continue;
            }

            anyActive = true;
            if (Engine_ViewSphere.InsideAll(Views[v].Planes, center, radius, margin))
            {
                return true;
            }
        }

        return !anyActive;
    }

    public static int Register(
        VisibilityCategory category,
        Vector3 center,
        Vector3 halfExtents,
        float nearGuardMetres = DefaultNearGuardMetres,
        float farDistanceMetres = DefaultFarDistanceMetres)
    {
        lock (Sync)
        {
            if (_freeTop <= 0)
            {
                return -1;
            }

            int slot = FreeStack[--_freeTop];
            Vector3 clampedHalf = new(
                MathF.Max(0.1f, halfExtents.X),
                MathF.Max(0.1f, halfExtents.Y),
                MathF.Max(0.1f, halfExtents.Z));
            Slots[slot] = new SlotEntry
            {
                Active = true,
                Category = category,
                Center = center,
                HalfExtents = clampedHalf,
                BoundingRadius = clampedHalf.Length(),
                NearGuardMetres = MathF.Max(0f, nearGuardMetres),
                FarDistanceSq = farDistanceMetres > 0f ? farDistanceMetres * farDistanceMetres : float.PositiveInfinity,
                OccludedFrames = 0,
                WasCulled = false,
                WasOutsideFrustum = false,
                LastShadowPoseSec = -10.0,
            };
            _activeCount++;
            if (slot + 1 > _highWater)
            {
                _highWater = slot + 1;
            }

            return slot;
        }
    }

    public static void UpdateBounds(
        int slot,
        Vector3 center,
        Vector3 halfExtents,
        float nearGuardMetres = -1f,
        float farDistanceMetres = -1f)
    {
        if ((uint)slot >= MaxSlots)
        {
            return;
        }

        lock (Sync)
        {
            ref SlotEntry entry = ref Slots[slot];
            if (!entry.Active)
            {
                return;
            }

            if (entry.Center.DistanceSquaredTo(center) > 0.0625f || // > 0.25 m
                entry.HalfExtents.DistanceSquaredTo(halfExtents) > 0.0625f)
            {
                Vector3 clampedHalf = new(
                    MathF.Max(0.1f, halfExtents.X),
                    MathF.Max(0.1f, halfExtents.Y),
                    MathF.Max(0.1f, halfExtents.Z));
                entry.Center = center;
                entry.HalfExtents = clampedHalf;
                entry.BoundingRadius = clampedHalf.Length();
            }

            if (nearGuardMetres >= 0f)
            {
                entry.NearGuardMetres = nearGuardMetres;
            }

            if (farDistanceMetres >= 0f)
            {
                entry.FarDistanceSq = farDistanceMetres > 0f
                    ? farDistanceMetres * farDistanceMetres
                    : float.PositiveInfinity;
            }
        }
    }

    public static void Unregister(int slot)
    {
        if ((uint)slot >= MaxSlots)
        {
            return;
        }

        lock (Sync)
        {
            if (!Slots[slot].Active)
            {
                return;
            }

            Slots[slot] = default;
            FreeStack[_freeTop++] = slot;
            _activeCount--;
            while (_highWater > 0 && !Slots[_highWater - 1].Active)
            {
                _highWater--;
            }
        }
    }

    /// <summary>Copies active slot AABBs into the GPU query staging span; returns active high-water count.</summary>
    public static int CopyQueryBuffer(Span<GpuQueryBounds> destination)
    {
        lock (Sync)
        {
            int count = Math.Min(_highWater, destination.Length);
            for (int i = 0; i < count; i++)
            {
                ref readonly SlotEntry s = ref Slots[i];
                if (!s.Active)
                {
                    destination[i] = default;
                    continue;
                }

                destination[i] = new GpuQueryBounds
                {
                    CenterX = s.Center.X,
                    CenterY = s.Center.Y,
                    CenterZ = s.Center.Z,
                    Radius = s.BoundingRadius,
                    HalfX = s.HalfExtents.X,
                    HalfY = s.HalfExtents.Y,
                    HalfZ = s.HalfExtents.Z,
                    Pad = 1.0f,
                };
            }

            return count;
        }
    }

    /// <summary>Consumes async GPU Hi-Z bitmask readback (`uint[64]`) and updates asymmetric sleep/wake streaks.</summary>
    public static void PublishGpuReadback(int viewIndex, ReadOnlySpan<uint> visibleBits, int activeViewCount)
    {
        if (viewIndex is < 0 or >= 2 || _freezeCamera)
        {
            return;
        }

        lock (Sync)
        {
            int words = Math.Min(BitWordCount, visibleBits.Length);
            visibleBits.Slice(0, words).CopyTo(GpuReadbackBits[viewIndex]);
            HasReadbackForView[viewIndex] = true;
            HasPendingEvalForView[viewIndex] = true;
            _lastReadbackFrame = _frameCounter;

            // Advance hysteresis streak at most once per frame even in split-screen (two views).
            bool splitExpected = activeViewCount > 1;
            if (splitExpected && (!HasPendingEvalForView[0] || !HasPendingEvalForView[1]))
            {
                return;
            }

            if (_lastEvalFrame == _frameCounter)
            {
                return;
            }

            HasPendingEvalForView[0] = false;
            HasPendingEvalForView[1] = false;
            _lastEvalFrame = _frameCounter;
            bool splitView = activeViewCount > 1 && HasReadbackForView[1];
            bool bypassHiZ = IsHiZBypassed;

            for (int i = 0; i < _highWater; i++)
            {
                ref SlotEntry s = ref Slots[i];
                if (!s.Active)
                {
                    continue;
                }

                uint wordBits = GpuReadbackBits[0][i >> 5];
                if (splitView)
                {
                    wordBits |= GpuReadbackBits[1][i >> 5];
                }

                bool gpuVisible = (wordBits & (1u << (i & 31))) != 0u;
                bool nearGuard = IsWithinNearGuard(s.Center, s.HalfExtents, s.NearGuardMetres);
                (s.OccludedFrames, _) = EvaluateHysteresisStep(
                    s.OccludedFrames, gpuVisible, nearGuard, bypassHiZ, SleepAfterFrames);
            }
        }
    }

    /// <summary>Squared distance from <paramref name="point"/> to the closest point on an axis-aligned box (0 when inside). Pure.</summary>
    public static float AabbSurfaceDistanceSquared(Vector3 point, Vector3 center, Vector3 halfExtents)
    {
        Vector3 closest = point.Clamp(center - halfExtents, center + halfExtents);
        return point.DistanceSquaredTo(closest);
    }

    private static bool IsWithinNearGuard(Vector3 center, Vector3 halfExtents, float nearGuardMetres)
    {
        if (nearGuardMetres <= 0f)
        {
            return false;
        }

        float guardSq = nearGuardMetres * nearGuardMetres;
        for (int v = 0; v < Views.Length; v++)
        {
            if (Views[v].Active && AabbSurfaceDistanceSquared(Views[v].Eye, center, halfExtents) <= guardSq)
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>Tests a world <see cref="Aabb"/> against all active shared frustums.</summary>
    public static bool IsAabbInAnyView(in Aabb worldBounds, float margin = 0.25f) =>
        IsAabbInAnyView(worldBounds.GetCenter(), worldBounds.Size * 0.5f, margin);

    /// <summary>Tests a world AABB against all active shared frustums.</summary>
    public static bool IsAabbInAnyView(Vector3 center, Vector3 halfExtents, float margin = 0.25f)
    {
        bool anyActive = false;
        for (int v = 0; v < Views.Length; v++)
        {
            if (!Views[v].Active)
            {
                continue;
            }

            anyActive = true;
            if (AabbIntersectsFrustum(Views[v].Planes, center, halfExtents, margin))
            {
                return true;
            }
        }

        return !anyActive;
    }

    /// <summary>Tests an axis-aligned world box against outward-facing frustum planes (exact positive-vertex projection).</summary>
    public static bool AabbIntersectsFrustum(ReadOnlySpan<Plane> planes, Vector3 center, Vector3 halfExtents, float margin = 0.15f)
    {
        for (int i = 0; i < planes.Length; i++)
        {
            Plane plane = planes[i];
            Vector3 n = plane.Normal;
            float r = (MathF.Abs(n.X) * halfExtents.X) +
                      (MathF.Abs(n.Y) * halfExtents.Y) +
                      (MathF.Abs(n.Z) * halfExtents.Z);
            if (plane.DistanceTo(center) > r + margin)
            {
                return false;
            }
        }

        return true;
    }

    public static VisibilityTier Query(int slot) => Query(slot, out _);

    /// <summary>Returns current visibility tier and signals <paramref name="justWokeUp"/> on 0-frame wake transitions.</summary>
    public static VisibilityTier Query(int slot, out bool justWokeUp)
    {
        if ((uint)slot >= MaxSlots)
        {
            justWokeUp = false;
            return VisibilityTier.VisibleNear;
        }

        lock (Sync)
        {
            ref SlotEntry s = ref Slots[slot];
            if (!s.Active)
            {
                justWokeUp = false;
                return VisibilityTier.VisibleNear;
            }

            if (_freezeCamera)
            {
                justWokeUp = false;
                return s.LastTier;
            }

            bool anyView = false;
            bool inFrustum = false;
            float minCenterDistSq = float.PositiveInfinity;
            float minSurfaceDistSq = float.PositiveInfinity;
            for (int v = 0; v < Views.Length; v++)
            {
                ref readonly ViewState view = ref Views[v];
                if (!view.Active)
                {
                    continue;
                }

                anyView = true;
                float centerDistSq = view.Eye.DistanceSquaredTo(s.Center);
                if (centerDistSq < minCenterDistSq)
                {
                    minCenterDistSq = centerDistSq;
                }

                float surfaceDistSq = AabbSurfaceDistanceSquared(view.Eye, s.Center, s.HalfExtents);
                if (surfaceDistSq < minSurfaceDistSq)
                {
                    minSurfaceDistSq = surfaceDistSq;
                }

                if (AabbIntersectsFrustum(view.Planes, s.Center, s.HalfExtents, 0.35f))
                {
                    inFrustum = true;
                }
            }

            if (!anyView)
            {
                s.OccludedFrames = 0;
                justWokeUp = s.WasCulled;
                s.WasCulled = false;
                s.WasOutsideFrustum = false;
                s.LastTier = VisibilityTier.VisibleNear;
                return VisibilityTier.VisibleNear;
            }

            if (!inFrustum)
            {
                s.WasOutsideFrustum = true;
                s.WasCulled = true;
                justWokeUp = false;
                s.LastTier = VisibilityTier.FrustumCulled;
                return VisibilityTier.FrustumCulled;
            }

            if (s.WasOutsideFrustum)
            {
                s.WasOutsideFrustum = false;
                if (s.OccludedFrames >= SleepAfterFrames)
                {
                    s.OccludedFrames = SleepAfterFrames - 1;
                }
            }

            bool nearGuard = s.NearGuardMetres > 0f && minSurfaceDistSq <= s.NearGuardMetres * s.NearGuardMetres;
            if (nearGuard)
            {
                s.OccludedFrames = 0;
            }

            bool hasFreshHiZ = (HasReadbackForView[0] || HasReadbackForView[1]) &&
                               (_frameCounter - _lastReadbackFrame) <= 12UL;

            if (!nearGuard && !IsHiZBypassed && hasFreshHiZ && s.OccludedFrames >= SleepAfterFrames)
            {
                s.WasCulled = true;
                justWokeUp = false;
                s.LastTier = VisibilityTier.Occluded;
                return VisibilityTier.Occluded;
            }

            justWokeUp = s.WasCulled;
            s.WasCulled = false;
            VisibilityTier resolved = minCenterDistSq > s.FarDistanceSq ? VisibilityTier.VisibleFar : VisibilityTier.VisibleNear;
            s.LastTier = resolved;
            return resolved;
        }
    }

    /// <summary>
    /// Computes the dynamic shadow-bleed radius around the camera from the user's shadow CVars
    /// (<c>sun_shadow_reach_scale</c> and <c>sun_shadow_distance</c>) instead of using a fixed cutoff. Pure.
    /// </summary>
    public static float ComputeEffectiveShadowBleedRadius(float shadowReachScale, float sunFarDepth)
    {
        if (sunFarDepth <= 0f)
        {
            return 0f;
        }

        float scale = Math.Clamp(float.IsFinite(shadowReachScale) ? shadowReachScale : 1f, 0.1f, 5f);
        return MathF.Min(sunFarDepth, Math.Clamp(DefaultSunShadowBleedRadiusMetres * scale, 10f, 90f));
    }

    /// <summary>Returns true when <paramref name="slot"/> sits within <paramref name="radiusMetres"/> of any active view eye.</summary>
    public static bool IsWithinShadowBleedRadius(int slot, float radiusMetres)
    {
        if (radiusMetres <= 0f || (uint)slot >= MaxSlots)
        {
            return false;
        }

        lock (Sync)
        {
            ref readonly SlotEntry s = ref Slots[slot];
            if (!s.Active)
            {
                return false;
            }

            float maxDistSq = radiusMetres * radiusMetres;
            for (int v = 0; v < Views.Length; v++)
            {
                if (Views[v].Active && AabbSurfaceDistanceSquared(Views[v].Eye, s.Center, s.HalfExtents) <= maxDistSq)
                {
                    return true;
                }
            }

            return false;
        }
    }

    /// <summary>
    /// Computes the world AABB of an object's cast directional shadow extruded along <paramref name="lightTravelWorld"/>
    /// (normalized direction from sun/moon toward ground; Y &lt; 0 when the light is above the horizon). Pure.
    /// </summary>
    public static Aabb ComputeSunSweptShadowAabb(
        Vector3 center,
        Vector3 halfExtents,
        Vector3 lightTravelWorld,
        float maxShadowLengthMetres)
    {
        Vector3 min = center - halfExtents;
        Vector3 max = center + halfExtents;
        Aabb baseBox = new(min, max - min);
        if (maxShadowLengthMetres <= 0f || lightTravelWorld.LengthSquared() < 1e-6f)
        {
            return baseBox;
        }

        Vector3 dir = lightTravelWorld.Normalized();
        float boxHeight = MathF.Max(halfExtents.Y * 2.0f, 1.0f);
        float sinElev = MathF.Max(-dir.Y, 0.20f);
        float castLen = MathF.Min(maxShadowLengthMetres, MathF.Max(boxHeight / sinElev, boxHeight * 1.5f));
        Vector3 offset = dir * castLen;
        return baseBox.Merge(new Aabb(min + offset, max - min));
    }

    /// <summary>
    /// Exact 16-vertex convex swept-prism frustum test along <paramref name="lightTravelWorld"/>:
    /// projects both the base box and extruded <c>baseBox + dir * castLen</c> directly against
    /// each outward frustum plane, avoiding oblique axis-aligned AABB diagonal bloat. Pure.
    /// </summary>
    public static bool IsSunSweptPrismInFrustum(
        ReadOnlySpan<Plane> planes,
        Vector3 center,
        Vector3 halfExtents,
        Vector3 lightTravelWorld,
        float maxShadowLengthMetres,
        float margin = 0.25f)
    {
        Vector3 dir = lightTravelWorld.LengthSquared() >= 1e-6f ? lightTravelWorld.Normalized() : Vector3.Down;
        float boxHeight = MathF.Max(halfExtents.Y * 2.0f, 1.0f);
        float sinElev = MathF.Max(-dir.Y, 0.20f);
        float castLen = maxShadowLengthMetres > 0f
            ? MathF.Min(maxShadowLengthMetres, MathF.Max(boxHeight / sinElev, boxHeight * 1.5f))
            : 0f;
        Vector3 extrudedCenter = center + (dir * castLen);

        for (int i = 0; i < planes.Length; i++)
        {
            Plane plane = planes[i];
            Vector3 n = plane.Normal;
            float r = (MathF.Abs(n.X) * halfExtents.X) +
                      (MathF.Abs(n.Y) * halfExtents.Y) +
                      (MathF.Abs(n.Z) * halfExtents.Z);
            float minDist = MathF.Min(plane.DistanceTo(center), plane.DistanceTo(extrudedCenter));
            if (minDist > r + margin)
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>
    /// Pure test of whether a directional shadow cast by an AABB can reach a camera frustum
    /// within <paramref name="sunFarDepth"/>.
    /// </summary>
    public static bool IsSunShadowPotentiallyVisibleForFrustum(
        ReadOnlySpan<Plane> frustumPlanes,
        Vector3 eye,
        Vector3 center,
        Vector3 halfExtents,
        Vector3 lightTravelWorld,
        float sunFarDepth,
        float localBleedMetres)
    {
        if (sunFarDepth <= 0f)
        {
            return false;
        }

        float surfaceDistSq = AabbSurfaceDistanceSquared(eye, center, halfExtents);
        if (surfaceDistSq > sunFarDepth * sunFarDepth)
        {
            return false;
        }

        if (localBleedMetres > 0f && surfaceDistSq <= localBleedMetres * localBleedMetres)
        {
            return true;
        }

        float maxExtent = MathF.Max(halfExtents.X, MathF.Max(halfExtents.Y, halfExtents.Z));
        float maxCast = MathF.Min(sunFarDepth, MathF.Max(20f, maxExtent * 10.0f));
        return IsSunSweptPrismInFrustum(frustumPlanes, center, halfExtents, lightTravelWorld, maxCast, 0.5f);
    }

    /// <summary>
    /// Single-source-of-truth DRY directional sun/moon shadow visibility decision combining
    /// indoor zone filtering, CVar size-tiered reach, compact occluded corner bleed, and the exact
    /// 16-vertex swept-prism frustum test. Pure.
    /// </summary>
    public static bool EvaluateSunShadowVisibilityForBounds(
        ReadOnlySpan<Plane> frustumPlanes,
        Vector3 eye,
        Vector3 center,
        Vector3 halfExtents,
        Vector3 lightTravelWorld,
        float sunFarDepth,
        float reachScale,
        float itemLongestExtent,
        bool casterIndoors,
        bool outdoorsInSunlight,
        VisibilityTier tier)
    {
        if (!outdoorsInSunlight || sunFarDepth <= 0f || casterIndoors)
        {
            return false;
        }

        float tieredReach = Refii.Lighting.Engine_ShadowReach.CalculateShadowReach(itemLongestExtent, reachScale);
        float effectiveReach = float.IsFinite(tieredReach) ? MathF.Min(sunFarDepth, tieredReach) : sunFarDepth;
        float surfaceDistSq = AabbSurfaceDistanceSquared(eye, center, halfExtents);
        if (surfaceDistSq > effectiveReach * effectiveReach)
        {
            return false;
        }

        if (tier is VisibilityTier.VisibleNear or VisibilityTier.VisibleFar)
        {
            return true;
        }

        float bleedRadius = ComputeEffectiveShadowBleedRadius(reachScale, sunFarDepth);
        float maxCast = MathF.Min(
            effectiveReach,
            MathF.Max(12f, MathF.Max(halfExtents.X, MathF.Max(halfExtents.Y, halfExtents.Z)) * 8.0f));

        if (tier == VisibilityTier.Occluded)
        {
            if (itemLongestExtent < 0.6f)
            {
                return false;
            }

            float occludedBleed = itemLongestExtent >= 8.0f
                ? MathF.Min(bleedRadius, 16.0f)
                : MathF.Min(bleedRadius * 0.45f, 8.0f);
            if (surfaceDistSq > occludedBleed * occludedBleed)
            {
                return false;
            }

            return IsSunSweptPrismInFrustum(frustumPlanes, center, halfExtents, lightTravelWorld, maxCast, 0.25f);
        }

        return IsSunSweptPrismInFrustum(frustumPlanes, center, halfExtents, lightTravelWorld, maxCast, 0.25f);
    }

    /// <summary>
    /// Evaluates <see cref="EvaluateSunShadowVisibilityForBounds(ReadOnlySpan{Plane}, Vector3, Vector3, Vector3, Vector3, float, float, float, bool, bool, VisibilityTier)"/>
    /// across all active camera views (preserving split-screen support).
    /// </summary>
    public static bool EvaluateSunShadowVisibilityForBounds(
        Vector3 center,
        Vector3 halfExtents,
        Vector3 lightTravelWorld,
        float sunFarDepth,
        float reachScale,
        float itemLongestExtent,
        bool casterIndoors,
        bool outdoorsInSunlight,
        VisibilityTier tier)
    {
        if (!outdoorsInSunlight || sunFarDepth <= 0f || casterIndoors)
        {
            return false;
        }

        lock (Sync)
        {
            bool anyView = false;
            for (int v = 0; v < Views.Length; v++)
            {
                if (!Views[v].Active)
                {
                    continue;
                }

                anyView = true;
                if (EvaluateSunShadowVisibilityForBounds(
                        Views[v].Planes,
                        Views[v].Eye,
                        center,
                        halfExtents,
                        lightTravelWorld,
                        sunFarDepth,
                        reachScale,
                        itemLongestExtent,
                        casterIndoors,
                        outdoorsInSunlight,
                        tier))
                {
                    return true;
                }
            }

            return !anyView;
        }
    }

    /// <summary>
    /// Evaluates directional sun/moon shadow visibility for registered Oracle <paramref name="slot"/>
    /// across all active camera views.
    /// </summary>
    public static bool EvaluateSunShadowVisibility(
        int slot,
        Vector3 lightTravelWorld,
        float sunFarDepth,
        float reachScale,
        float itemLongestExtent,
        bool casterIndoors,
        bool outdoorsInSunlight,
        VisibilityTier tier)
    {
        if (!outdoorsInSunlight || sunFarDepth <= 0f || casterIndoors || (uint)slot >= MaxSlots)
        {
            return false;
        }

        lock (Sync)
        {
            ref readonly SlotEntry s = ref Slots[slot];
            if (!s.Active)
            {
                return false;
            }

            bool anyView = false;
            for (int v = 0; v < Views.Length; v++)
            {
                if (!Views[v].Active)
                {
                    continue;
                }

                anyView = true;
                if (EvaluateSunShadowVisibilityForBounds(
                        Views[v].Planes,
                        Views[v].Eye,
                        s.Center,
                        s.HalfExtents,
                        lightTravelWorld,
                        sunFarDepth,
                        reachScale,
                        itemLongestExtent,
                        casterIndoors,
                        outdoorsInSunlight,
                        tier))
                {
                    return true;
                }
            }

            return !anyView;
        }
    }

    /// <summary>
    /// Returns true if the directional shadow cast by <paramref name="slot"/> can possibly reach any
    /// active camera view within CVar <paramref name="sunFarDepth"/>.
    /// </summary>
    public static bool IsSunShadowPotentiallyVisible(
        int slot,
        Vector3 lightTravelWorld,
        float sunFarDepth,
        float localBleedMetres)
    {
        if (sunFarDepth <= 0f || (uint)slot >= MaxSlots)
        {
            return false;
        }

        lock (Sync)
        {
            ref readonly SlotEntry s = ref Slots[slot];
            if (!s.Active)
            {
                return false;
            }

            bool anyView = false;
            for (int v = 0; v < Views.Length; v++)
            {
                if (!Views[v].Active)
                {
                    continue;
                }

                anyView = true;
                if (IsSunShadowPotentiallyVisibleForFrustum(
                        Views[v].Planes,
                        Views[v].Eye,
                        s.Center,
                        s.HalfExtents,
                        lightTravelWorld,
                        sunFarDepth,
                        localBleedMetres))
                {
                    return true;
                }
            }

            return !anyView;
        }
    }

    /// <summary>
    /// AAA shadow-bleed gate: returns true when an occluded NPC standing within
    /// <paramref name="bleedRadiusMetres"/> (scaled from shadow CVars) outdoors in sunlight should update its
    /// <c>ShadowBones</c> at 8 Hz so cast shadows around corners stay coherent without full rig/cloth cost.
    /// </summary>
    public static bool ShouldUpdateOccludedShadow(
        int slot,
        bool outdoorsInSunlight,
        double nowSec = -1.0,
        float bleedRadiusMetres = -1.0f)
    {
        if (!outdoorsInSunlight || (uint)slot >= MaxSlots)
        {
            return false;
        }

        float effectiveRadius = bleedRadiusMetres >= 0f ? bleedRadiusMetres : DefaultSunShadowBleedRadiusMetres;
        if (effectiveRadius <= 0f)
        {
            return false;
        }

        double t = nowSec >= 0.0 ? nowSec : _currentTimeSec;
        lock (Sync)
        {
            ref SlotEntry s = ref Slots[slot];
            if (!s.Active)
            {
                return false;
            }

            float maxDistSq = effectiveRadius * effectiveRadius;
            bool inRadius = false;
            for (int v = 0; v < Views.Length; v++)
            {
                if (Views[v].Active && Views[v].Eye.DistanceSquaredTo(s.Center) <= maxDistSq)
                {
                    inRadius = true;
                    break;
                }
            }

            if (!inRadius)
            {
                return false;
            }

            if (t - s.LastShadowPoseSec < SunShadowBleedIntervalSec)
            {
                return false;
            }

            s.LastShadowPoseSec = t;
            return true;
        }
    }

    public static OracleStats GetStats()
    {
        lock (Sync)
        {
            int occludedRigs = 0;
            int occludedLights = 0;
            int occludedFx = 0;
            int occludedProps = 0;
            int occludedVolumetrics = 0;
            int occludedWater = 0;
            bool hasFreshHiZ = (HasReadbackForView[0] || HasReadbackForView[1]) &&
                               (_frameCounter - _lastReadbackFrame) <= 12UL;
            bool checkOcc = !IsHiZBypassed && hasFreshHiZ;

            for (int i = 0; i < _highWater; i++)
            {
                ref readonly SlotEntry s = ref Slots[i];
                if (!s.Active || !checkOcc || s.OccludedFrames < SleepAfterFrames)
                {
                    continue;
                }

                switch (s.Category)
                {
                    case VisibilityCategory.Character:
                        occludedRigs++;
                        break;
                    case VisibilityCategory.Light:
                        occludedLights++;
                        break;
                    case VisibilityCategory.Fx:
                        occludedFx++;
                        break;
                    case VisibilityCategory.Prop:
                        occludedProps++;
                        break;
                    case VisibilityCategory.Volumetric:
                        occludedVolumetrics++;
                        break;
                    case VisibilityCategory.Water:
                        occludedWater++;
                        break;
                }
            }

            return new OracleStats(
                _activeCount,
                _highWater,
                occludedRigs,
                occludedLights,
                occludedFx,
                hasFreshHiZ && !IsHiZBypassed,
                _hiZBypassFrames,
                occludedProps,
                occludedVolumetrics,
                occludedWater);
        }
    }

    /// <summary>
    /// Computes per-category VisibilityOracle breakdowns strictly on demand (for Dev Menu / debug server).
    /// Zero per-frame cost when closed.
    /// </summary>
    public static CategoryBreakdown[] GetCategoryBreakdowns()
    {
        lock (Sync)
        {
            int catCount = 7;
            Span<int> total = stackalloc int[catCount];
            Span<int> visNear = stackalloc int[catCount];
            Span<int> visFar = stackalloc int[catCount];
            Span<int> frustum = stackalloc int[catCount];
            Span<int> hiZ = stackalloc int[catCount];

            for (int i = 0; i < _highWater; i++)
            {
                ref readonly SlotEntry s = ref Slots[i];
                if (!s.Active)
                {
                    continue;
                }

                int ci = (int)s.Category;
                if ((uint)ci >= (uint)catCount)
                {
                    continue;
                }

                total[ci]++;
                switch (s.LastTier)
                {
                    case VisibilityTier.VisibleNear:
                        visNear[ci]++;
                        break;
                    case VisibilityTier.VisibleFar:
                        visFar[ci]++;
                        break;
                    case VisibilityTier.FrustumCulled:
                        frustum[ci]++;
                        break;
                    case VisibilityTier.Occluded:
                        hiZ[ci]++;
                        break;
                }
            }

            var result = new CategoryBreakdown[catCount];
            for (int c = 0; c < catCount; c++)
            {
                result[c] = new CategoryBreakdown(
                    (VisibilityCategory)c,
                    total[c],
                    visNear[c],
                    visFar[c],
                    0,
                    frustum[c],
                    hiZ[c]);
            }

            return result;
        }
    }

    public readonly record struct SlotVisualBox(Aabb Bounds, VisibilityCategory Category, VisibilityTier Tier);

    /// <summary>On-demand copy of world AABBs for slots currently Hi-Z occluded (used only by X-Ray visualizer).</summary>
    public static void CopyOccludedSlotBoxes(System.Collections.Generic.List<Aabb> destination)
    {
        destination.Clear();
        lock (Sync)
        {
            for (int i = 0; i < _highWater; i++)
            {
                ref readonly SlotEntry s = ref Slots[i];
                if (!s.Active || s.LastTier != VisibilityTier.Occluded)
                {
                    continue;
                }

                destination.Add(new Aabb(s.Center - s.HalfExtents, s.HalfExtents * 2f));
            }
        }
    }

    /// <summary>
    /// On-demand copy of categorized world AABBs within <paramref name="maxRangeMetres"/> of
    /// <paramref name="referenceEye"/> for Culling tab box filters (visible vs culled vs lights).
    /// </summary>
    public static void CopySlotBoxes(
        System.Collections.Generic.List<SlotVisualBox> destination,
        Vector3 referenceEye,
        float maxRangeMetres)
    {
        destination.Clear();
        float maxRangeSq = maxRangeMetres > 0f ? maxRangeMetres * maxRangeMetres : float.PositiveInfinity;
        lock (Sync)
        {
            for (int i = 0; i < _highWater; i++)
            {
                ref readonly SlotEntry s = ref Slots[i];
                if (!s.Active)
                {
                    continue;
                }

                if (float.IsFinite(maxRangeSq) && referenceEye.DistanceSquaredTo(s.Center) > maxRangeSq)
                {
                    continue;
                }

                destination.Add(new SlotVisualBox(
                    new Aabb(s.Center - s.HalfExtents, s.HalfExtents * 2f),
                    s.Category,
                    s.LastTier));
            }
        }
    }

    /// <summary>Submits gated Deep-Audit AABBs (allocated &amp; run only while <see cref="DeepAuditEnabled"/> is true).</summary>
    public static void SetAuditQueries(ReadOnlySpan<GpuQueryBounds> bounds)
    {
        lock (Sync)
        {
            if (!_deepAuditEnabled)
            {
                _auditCount = 0;
                return;
            }

            _auditBounds ??= new GpuQueryBounds[MaxAuditSlots];
            int count = Math.Min(bounds.Length, MaxAuditSlots);
            bounds.Slice(0, count).CopyTo(_auditBounds);
            _auditCount = count;
            _hasAuditReadback = false;
            _auditGeneration++;
        }
    }

    public static int CopyAuditQueryBuffer(Span<GpuQueryBounds> destination)
    {
        lock (Sync)
        {
            if (!_deepAuditEnabled || _auditCount <= 0 || _auditBounds is null)
            {
                return 0;
            }

            int count = Math.Min(_auditCount, destination.Length);
            _auditBounds.AsSpan(0, count).CopyTo(destination);
            return count;
        }
    }

    public static void SubmitAuditReadback(ReadOnlySpan<byte> data)
    {
        lock (Sync)
        {
            if (!_deepAuditEnabled)
            {
                return;
            }

            _auditReadbackBits ??= new uint[AuditBitWordCount];
            int copyBytes = Math.Min(data.Length, AuditBitWordCount * sizeof(uint));
            Array.Clear(_auditReadbackBits, 0, AuditBitWordCount);
            MemoryMarshal.Cast<byte, uint>(data.Slice(0, copyBytes)).CopyTo(_auditReadbackBits);
            _hasAuditReadback = true;
        }
    }

    public static bool TryIsAuditSlotOccluded(int index, out bool isOccluded)
    {
        lock (Sync)
        {
            if (!_deepAuditEnabled || !_hasAuditReadback || _auditReadbackBits is null || (uint)index >= (uint)_auditCount)
            {
                isOccluded = false;
                return false;
            }

            bool visible = (_auditReadbackBits[index >> 5] & (1u << (index & 31))) != 0u;
            isOccluded = !visible;
            return true;
        }
    }

    public static void Clear()
    {
        lock (Sync)
        {
            Array.Clear(Slots, 0, Slots.Length);
            _freeTop = InitFreeStack();
            _activeCount = 0;
            _highWater = 0;
            Array.Clear(GpuReadbackBits[0], 0, BitWordCount);
            Array.Clear(GpuReadbackBits[1], 0, BitWordCount);
            HasReadbackForView[0] = false;
            HasReadbackForView[1] = false;
            HasPendingEvalForView[0] = false;
            HasPendingEvalForView[1] = false;
            _hiZBypassFrames = 0;
            _lastBeginProcessFrame = ulong.MaxValue;
            _lastEvalFrame = ulong.MaxValue;
            _lastReadbackFrame = 0;
            Views[0].Active = false;
            Views[0].HasPrevious = false;
            Views[0].HasFrozenSnapshot = false;
            Views[1].Active = false;
            Views[1].HasPrevious = false;
            _activeViewCount = 0;
            _freezeCamera = false;
            _auditCount = 0;
            _hasAuditReadback = false;
        }
    }

    /// <summary>
    /// Computes tight world-space bounds for a skinned entity from its mesh AABB, trimming
    /// outstretched T-pose bind-pose arm width on upright humanoids while padding rigid props
    /// minimally (+0.06 m). Pure managed helper (safe in headless unit tests).
    /// </summary>
    public static (Vector3 Center, Vector3 HalfExtents) ComputeSkinnedEntityWorldBounds(
        Transform3D rigWorld,
        Aabb? meshLocalAabb,
        bool isCharacterRig)
    {
        Vector3 rigAt = rigWorld.Origin;
        Aabb? worldBox = null;
        if (meshLocalAabb is { } local && local.Size.LengthSquared() > 1e-6f)
        {
            Aabb wb = rigWorld * local;
            if (float.IsFinite(wb.Position.X) && float.IsFinite(wb.Size.X) && wb.Size.LengthSquared() < 1e6f)
            {
                worldBox = wb;
            }
        }

        if (isCharacterRig)
        {
            if (worldBox is { } box)
            {
                Vector3 center = box.GetCenter();
                if (box.Size.Y < 0.6f)
                {
                    center.Y = MathF.Max(center.Y, rigAt.Y + 0.75f);
                }

                Vector3 half = box.Size * 0.5f;
                // Trim outstretched T-pose bind-pose arm width on upright humanoids so wall-adjacent
                // indoor NPCs do not poke ~0.8 m through masonry walls into visible street views.
                if (box.Size.Y >= 1.1f && box.Size.Y <= 2.3f)
                {
                    float maxXZ = MathF.Max(half.X, half.Z);
                    if (maxXZ > 0.48f && maxXZ <= 1.25f && (maxXZ * 2f) / box.Size.Y < 1.35f)
                    {
                        half.X = MathF.Min(half.X, 0.48f);
                        half.Z = MathF.Min(half.Z, 0.48f);
                    }
                }

                half = half.Max(new Vector3(0.38f, 0.65f, 0.38f));
                return (center, half);
            }

            return (rigAt + new Vector3(0f, 0.90f, 0f), new Vector3(0.48f, 0.95f, 0.48f));
        }

        if (worldBox.HasValue)
        {
            Aabb padded = worldBox.Value.Grow(0.06f);
            return (padded.GetCenter(), (padded.Size * 0.5f).Max(new Vector3(0.15f, 0.15f, 0.15f)));
        }

        return (rigAt + new Vector3(0f, 0.90f, 0f), new Vector3(0.55f, 0.95f, 0.55f));
    }
}
