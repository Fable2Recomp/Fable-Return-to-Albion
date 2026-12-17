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
public static partial class Engine_VisibilityOracle
{

    public const int MaxSlots = 8192;

    public const int MaxAuditSlots = 1024;

    public const int BitWordCount = MaxSlots / 32; // 256 uints = 1024 bytes
    public const int ShadowBitWordOffset = BitWordCount; // 256
    public const int TotalReadbackWordCount = BitWordCount * 2; // 512 uints = 2048 bytes
    public const int AuditBitWordCount = MaxAuditSlots / 32; // 32 uints = 128 bytes
    public const int SleepAfterFrames = 5;

    public const float RapidTurnSnapDegrees = 35.0f;

    public const float RapidTurnDegrees = RapidTurnSnapDegrees;

    public const float RapidTurnAngularDegPerSec = 720.0f;

    public const float TeleportMetres = 3.0f;

    public const int RapidTurnBypassFrames = 3;

    public const float SwingPreWakeDegPerSec = 420.0f;

    public const float SwingPreWakeLagDegrees = 18.0f;

    public const float SwingPreWakeLagMetres = 1.25f;

    public const float ExtremeLagTurnDegrees = 40.0f;

    /// <summary>
    /// Returns true only for true camera snaps/teleports or extreme spin rates so normal
    /// running and smooth turning at 25–45 FPS never continuously disarm GPU Hi-Z sleeping. Pure.
    /// </summary>
    public static bool ShouldTriggerRapidTurnBypass(
        float distSq,
        float turnDeg,
        float angularSpeedDegPerSec,
        float readbackLagDeg) =>
        distSq > TeleportMetres * TeleportMetres ||
        turnDeg > RapidTurnSnapDegrees ||
        angularSpeedDegPerSec >= RapidTurnAngularDegPerSec ||
        readbackLagDeg >= ExtremeLagTurnDegrees;

    public const float SwingLargeRadiusMetres = 3.0f;

    public const float SwingNearDistMetres = 20.0f;

    public const float DefaultNearGuardMetres = 1.5f;

    public const float DefaultFarDistanceMetres = 40.0f;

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

    private struct ViewState
    {
        public bool Active;
        public Vector3 Eye;
        public Vector3 Forward;
        public Plane[] Planes;
        public Plane[] ShadowHullPlanes;
        public int ShadowHullPlaneCount;
        public ulong ShadowHullCamGen;
        public Vector3 ShadowHullLightTravel;
        public float ShadowHullSunFarDepth;
        public float FrustumMinY;
        public float AngularSpeedDegPerSec;
        public float LinearSpeedMetresPerSec;
        public ulong LastReadbackDispatchFrame;
        public Vector3 LastReadbackEye;
        public Vector3 LastReadbackForward;
        public bool HasReadbackPose;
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
        public float BaseShadowReach;
        public bool IsInterior;
        public byte OccludedFrames;
        public byte ShadowOccludedFrames;
        public bool WasCulled;
        public bool WasOutsideFrustum;
        public bool WasOutsideShadowHull;
        public ulong FrustumEnterFrame;
        public ulong ShadowHullEnterFrame;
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

    private static readonly uint[] SlotBoundsGen = new uint[MaxSlots];

    private static uint _boundsGeneration = 1;

    private static uint _boundsClearGeneration = 1;

    private static ulong _cameraViewGeneration = 1;

    private static int _freeTop = InitFreeStack();

    private static int _activeCount;

    private static int _highWater;

    private static readonly ViewState[] Views =
    {
        new() { Planes = new Plane[6], ShadowHullPlanes = new Plane[12] },
        new() { Planes = new Plane[6], ShadowHullPlanes = new Plane[12] },
    };

    private static readonly uint[][] GpuReadbackBits =
    {
        new uint[BitWordCount],
        new uint[BitWordCount],
    };

    private static readonly uint[][] GpuShadowReadbackBits =
    {
        new uint[BitWordCount],
        new uint[BitWordCount],
    };

    private static readonly bool[] HasReadbackForView = new bool[2];

    private static readonly bool[] HasShadowReadbackForView = new bool[2];

    private static readonly bool[] HasPendingEvalForView = new bool[2];

    private static ulong _frameCounter;

    private static double _lastDeltaSec = 1.0 / 60.0;

    private static ulong _lastBeginProcessFrame = ulong.MaxValue;

    private static ulong _lastEvalFrame = ulong.MaxValue;

    private static ulong _lastReadbackFrame;

    private static ulong _readbackContentGeneration;

    private static bool _hasPendingContentDelta;

    private static bool _lastEvalBypassHiZ;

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

    public static uint BoundsGeneration => _boundsGeneration;

    public static ulong LastReadbackFrame => _lastReadbackFrame;

    /// <summary>
    /// Increments only when incoming GPU Hi-Z readback bitmasks change, hysteresis crosses a sleep/wake
    /// threshold, or bypass state toggles so downstream cullers skip identical idle readbacks.
    /// </summary>
    public static ulong ReadbackContentGeneration => System.Threading.Volatile.Read(ref _readbackContentGeneration);

    /// <summary>Pure decision helper for bumping <see cref="ReadbackContentGeneration"/>. Pure.</summary>
    public static bool ShouldBumpReadbackContentGeneration(
        bool bitsChanged,
        bool shadowBitsChanged,
        bool hysteresisFlipped,
        bool bypassStateChanged) =>
        bitsChanged || shadowBitsChanged || hysteresisFlipped || bypassStateChanged;

    public static bool IsReadbackFresh
    {
        get
        {
            lock (Sync)
            {
                return (HasReadbackForView[0] || HasReadbackForView[1]) &&
                       (_frameCounter - _lastReadbackFrame) <= 12UL;
            }
        }
    }

    public static ulong CameraViewGeneration => _cameraViewGeneration;

    public static ulong CurrentFrame => _frameCounter;

    /// <summary>True when either active camera view is rotating/translating fast enough to pre-wake large exterior occludees.</summary>
    public static bool IsSwingPreWakeActive
    {
        get
        {
            lock (Sync)
            {
                return IsSwingPreWakeActiveLocked();
            }
        }
    }

    /// <summary>Computes velocity-adaptive Hi-Z padding (zero when camera is stationary). Pure.</summary>
    public static (float WorldPadMetres, float UvPadX, float UvPadY) ComputeMotionHiZPadding(
        float angularSpeedDegPerSec,
        float linearSpeedMetresPerSec)
    {
        if (angularSpeedDegPerSec < 15.0f && linearSpeedMetresPerSec < 0.8f)
        {
            return (0f, 0f, 0f);
        }

        float worldPad = Math.Clamp(linearSpeedMetresPerSec * 0.055f, 0f, 1.25f);
        float uvPadX = Math.Clamp((angularSpeedDegPerSec / 360.0f) * 0.14f + (linearSpeedMetresPerSec / 12.0f) * 0.04f, 0f, 0.075f);
        float uvPadY = Math.Clamp((angularSpeedDegPerSec / 360.0f) * 0.10f + (linearSpeedMetresPerSec / 12.0f) * 0.03f, 0f, 0.055f);
        return (worldPad, uvPadX, uvPadY);
    }

    public static (float WorldPadMetres, float UvPadX, float UvPadY) GetCurrentMotionHiZPadding(int viewIndex)
    {
        if (viewIndex is < 0 or >= 2)
        {
            return (0f, 0f, 0f);
        }

        lock (Sync)
        {
            ref readonly ViewState v = ref Views[viewIndex];
            if (!v.Active)
            {
                return (0f, 0f, 0f);
            }

            return ComputeMotionHiZPadding(v.AngularSpeedDegPerSec, v.LinearSpeedMetresPerSec);
        }
    }

    public static bool TryGetViewPose(int viewIndex, out Vector3 eye, out Vector3 forward, out float frustumMinY)
    {
        if (viewIndex is >= 0 and < 2)
        {
            lock (Sync)
            {
                ref readonly ViewState v = ref Views[viewIndex];
                if (v.Active)
                {
                    eye = v.Eye;
                    forward = v.Forward;
                    frustumMinY = v.FrustumMinY;
                    return true;
                }
            }
        }

        eye = Vector3.Zero;
        forward = Vector3.Forward;
        frustumMinY = -200f;
        return false;
    }

    private static bool IsSwingPreWakeActiveLocked()
    {
        for (int v = 0; v < Views.Length; v++)
        {
            ref readonly ViewState view = ref Views[v];
            if (!view.Active)
            {
                continue;
            }

            if (view.AngularSpeedDegPerSec >= SwingPreWakeDegPerSec)
            {
                return true;
            }

            if (view.HasReadbackPose)
            {
                float lagDeg = Mathf.RadToDeg(view.Forward.AngleTo(view.LastReadbackForward));
                if (lagDeg >= SwingPreWakeLagDegrees ||
                    view.Eye.DistanceSquaredTo(view.LastReadbackEye) >= SwingPreWakeLagMetres * SwingPreWakeLagMetres)
                {
                    return true;
                }
            }
        }

        return false;
    }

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
                _lastDeltaSec = Math.Clamp(deltaSec > 0.0 ? deltaSec : (1.0 / 60.0), 1.0 / 240.0, 0.1);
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
            _lastDeltaSec = Math.Clamp(deltaSec > 0.0 ? deltaSec : (1.0 / 60.0), 1.0 / 240.0, 0.1);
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

        Camera3D? cam1 = Engine_Views.Split
            ? (cameras.Count > 1 ? cameras[1] : Engine_Views.SecondViewport?.GetCamera3D())
            : null;
        UpdateCameraView(1, cam1);
        if (!Views[1].Active)
        {
            lock (Sync)
            {
                HasReadbackForView[1] = false;
                HasPendingEvalForView[1] = false;
            }
        }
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
            if (view.Active)
            {
                _cameraViewGeneration++;
            }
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
            float dt = (float)_lastDeltaSec;
            float instAng = turnDeg / dt;
            float instLin = MathF.Sqrt(distSq) / dt;
            view.AngularSpeedDegPerSec = instAng > view.AngularSpeedDegPerSec
                ? Mathf.Lerp(view.AngularSpeedDegPerSec, instAng, 0.55f)
                : view.AngularSpeedDegPerSec * 0.70f;
            view.LinearSpeedMetresPerSec = instLin > view.LinearSpeedMetresPerSec
                ? Mathf.Lerp(view.LinearSpeedMetresPerSec, instLin, 0.55f)
                : view.LinearSpeedMetresPerSec * 0.70f;

            float readbackLagDeg = view.HasReadbackPose
                ? Mathf.RadToDeg(forward.AngleTo(view.LastReadbackForward))
                : 0.0f;
            if (ShouldTriggerRapidTurnBypass(distSq, turnDeg, view.AngularSpeedDegPerSec, readbackLagDeg))
            {
                _hiZBypassFrames = RapidTurnBypassFrames;
            }
        }
        else
        {
            view.AngularSpeedDegPerSec = 0f;
            view.LinearSpeedMetresPerSec = 0f;
        }

        Projection projection = camera.GetCameraProjection();
        Transform3D camTransform = camera.GetCameraTransform();
        if (!view.Active || view.CamTransform != camTransform || view.CamProjection != projection)
        {
            _cameraViewGeneration++;
        }

        view.Active = true;
        view.Eye = eye;
        view.Forward = forward;
        view.HasPrevious = true;

        // Zero-alloc outward frustum plane extraction (matching GameEntities.CapturePoseViews).
        view.CamTransform = camTransform;
        view.CamProjection = projection;
        view.FrustumMinY = ComputeFrustumMinY(in camTransform, in projection, Refii.Lighting.Engine_LevelLighting.ActiveSunShadowDistance);
        if (index == 0 && _freezeCamera)
        {
            view.HasFrozenSnapshot = true;
        }
        Plane[] planes = view.Planes;
        ExtractFrustumPlanes(camera, planes);
    }

    private static float ComputeFrustumMinY(in Transform3D xform, in Projection proj, float sunFarDepth)
    {
        float zNear = MathF.Max(0.05f, proj.GetZNear());
        float farCap = sunFarDepth > 0f ? sunFarDepth : 200f;
        float zFar = MathF.Min(MathF.Max(zNear + 1f, proj.GetZFar()), farCap);
        float halfFovY = Mathf.DegToRad(Math.Clamp(proj.GetFov() * 0.5f, 1f, 89f));
        float aspect = MathF.Max(0.1f, proj.GetAspect());
        float tanY = MathF.Tan(halfFovY);
        float nh = zNear * tanY;
        float nw = nh * aspect;
        float fh = zFar * tanY;
        float fw = fh * aspect;

        float minY = float.PositiveInfinity;
        minY = MathF.Min(minY, (xform * new Vector3(-nw, -nh, -zNear)).Y);
        minY = MathF.Min(minY, (xform * new Vector3(nw, -nh, -zNear)).Y);
        minY = MathF.Min(minY, (xform * new Vector3(nw, nh, -zNear)).Y);
        minY = MathF.Min(minY, (xform * new Vector3(-nw, nh, -zNear)).Y);
        minY = MathF.Min(minY, (xform * new Vector3(-fw, -fh, -zFar)).Y);
        minY = MathF.Min(minY, (xform * new Vector3(fw, -fh, -zFar)).Y);
        minY = MathF.Min(minY, (xform * new Vector3(fw, fh, -zFar)).Y);
        minY = MathF.Min(minY, (xform * new Vector3(-fw, fh, -zFar)).Y);
        return float.IsFinite(minY) ? minY : xform.Origin.Y - 60f;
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
            _lastDeltaSec = Math.Clamp(timeStepSec > 0.0 ? timeStepSec : (1.0 / 60.0), 1.0 / 240.0, 0.1);
            _frameCounter++;
            _currentTimeSec += Math.Max(0.0, timeStepSec);
            if (_hiZBypassFrames > 0)
            {
                _hiZBypassFrames--;
            }
        }

        ref ViewState view = ref Views[index];
        _cameraViewGeneration++;
        if (!active)
        {
            view.Active = false;
            view.HasPrevious = false;
            view.HasReadbackPose = false;
            view.AngularSpeedDegPerSec = 0f;
            view.LinearSpeedMetresPerSec = 0f;
            _activeViewCount = (Views[0].Active ? 1 : 0) + (Views[1].Active ? 1 : 0);
            return;
        }

        Vector3 normFwd = forward.LengthSquared() > 1e-6f ? forward.Normalized() : Vector3.Forward;
        if (view.HasPrevious)
        {
            float distSq = view.Eye.DistanceSquaredTo(eye);
            float turnDeg = Mathf.RadToDeg(view.Forward.AngleTo(normFwd));
            float dt = (float)_lastDeltaSec;
            float instAng = turnDeg / dt;
            float instLin = MathF.Sqrt(distSq) / dt;
            view.AngularSpeedDegPerSec = instAng > view.AngularSpeedDegPerSec
                ? Mathf.Lerp(view.AngularSpeedDegPerSec, instAng, 0.55f)
                : view.AngularSpeedDegPerSec * 0.70f;
            view.LinearSpeedMetresPerSec = instLin > view.LinearSpeedMetresPerSec
                ? Mathf.Lerp(view.LinearSpeedMetresPerSec, instLin, 0.55f)
                : view.LinearSpeedMetresPerSec * 0.70f;

            float readbackLagDeg = view.HasReadbackPose
                ? Mathf.RadToDeg(normFwd.AngleTo(view.LastReadbackForward))
                : 0.0f;
            if (ShouldTriggerRapidTurnBypass(distSq, turnDeg, view.AngularSpeedDegPerSec, readbackLagDeg))
            {
                _hiZBypassFrames = RapidTurnBypassFrames;
            }
        }
        else
        {
            view.AngularSpeedDegPerSec = 0f;
            view.LinearSpeedMetresPerSec = 0f;
        }

        view.Active = true;
        view.Eye = eye;
        view.Forward = normFwd;
        view.FrustumMinY = eye.Y - 60f;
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

            SlotBoundsGen[slot] = ++_boundsGeneration;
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
                SlotBoundsGen[slot] = ++_boundsGeneration;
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

    /// <summary>Updates GPU swept-shadow reach metadata and interior classification for <paramref name="slot"/>.</summary>
    public static void SetShadowMetadata(int slot, float baseShadowReach, bool isInterior)
    {
        if ((uint)slot >= MaxSlots)
        {
            return;
        }

        float clampedReach = float.IsFinite(baseShadowReach) && baseShadowReach > 0f
            ? MathF.Min(baseShadowReach, 1000f)
            : 0f;

        lock (Sync)
        {
            ref SlotEntry entry = ref Slots[slot];
            if (!entry.Active)
            {
                return;
            }

            if (MathF.Abs(entry.BaseShadowReach - clampedReach) > 1e-3f)
            {
                entry.BaseShadowReach = clampedReach;
                SlotBoundsGen[slot] = ++_boundsGeneration;
            }

            entry.IsInterior = isInterior;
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
            SlotBoundsGen[slot] = ++_boundsGeneration;
            while (_highWater > 0 && !Slots[_highWater - 1].Active)
            {
                _highWater--;
            }
        }
    }

    /// <summary>Copies active slot AABBs into the GPU query staging span; returns active high-water count.</summary>
    public static int CopyQueryBuffer(Span<GpuQueryBounds> destination)
    {
        uint boundsGen = 0u;
        uint clearGen = 0u;
        int prevHigh = 0;
        return CopyQueryBufferDelta(destination, ref boundsGen, ref clearGen, ref prevHigh, out _, out _);
    }

    /// <summary>
    /// Copies only slots whose bounds changed since <paramref name="seenBoundsGen"/> into
    /// <paramref name="destination"/>, returning the active high-water count and inclusive
    /// <paramref name="dirtyMin"/>..<paramref name="dirtyMax"/> slot range to upload.
    /// </summary>
    public static int CopyQueryBufferDelta(
        Span<GpuQueryBounds> destination,
        ref uint seenBoundsGen,
        ref uint seenClearGen,
        ref int prevHighWater,
        out int dirtyMin,
        out int dirtyMax)
    {
        dirtyMin = int.MaxValue;
        dirtyMax = -1;
        lock (Sync)
        {
            int count = Math.Min(_highWater, destination.Length);
            if (count == 0)
            {
                seenClearGen = _boundsClearGeneration;
                seenBoundsGen = _boundsGeneration;
                prevHighWater = 0;
                return 0;
            }

            bool full = seenClearGen != _boundsClearGeneration || seenBoundsGen == 0u;
            if (!full && seenBoundsGen == _boundsGeneration && count == prevHighWater)
            {
                return count;
            }

            int limit = full ? count : Math.Min(destination.Length, Math.Max(count, prevHighWater));
            for (int i = 0; i < limit; i++)
            {
                if (!full && SlotBoundsGen[i] <= seenBoundsGen && !(i >= prevHighWater && i < count))
                {
                    continue;
                }

                ref readonly SlotEntry s = ref Slots[i];
                destination[i] = !s.Active
                    ? default
                    : new GpuQueryBounds
                    {
                        CenterX = s.Center.X,
                        CenterY = s.Center.Y,
                        CenterZ = s.Center.Z,
                        Radius = s.BoundingRadius,
                        HalfX = s.HalfExtents.X,
                        HalfY = s.HalfExtents.Y,
                        HalfZ = s.HalfExtents.Z,
                        Pad = s.BaseShadowReach,
                    };
                if (i < dirtyMin) dirtyMin = i;
                if (i > dirtyMax) dirtyMax = i;
            }

            seenClearGen = _boundsClearGeneration;
            seenBoundsGen = _boundsGeneration;
            prevHighWater = count;
            return count;
        }
    }

    /// <summary>Consumes async GPU Hi-Z bitmask readback (`uint[256]`) and updates asymmetric sleep/wake streaks.</summary>
    public static void PublishGpuReadback(int viewIndex, ReadOnlySpan<uint> visibleBits, int activeViewCount) =>
        PublishGpuReadback(
            viewIndex,
            visibleBits,
            ReadOnlySpan<uint>.Empty,
            activeViewCount,
            _frameCounter,
            Vector3.Zero,
            Vector3.Forward,
            hasDispatchPose: false);

    /// <summary>
    /// Consumes async GPU Hi-Z dual bitmask readback (mesh visibility + swept-shadow visibility)
    /// tagged with the dispatch frame and camera pose so stale pre-entry readbacks never flicker
    /// newly visible geometry.
    /// </summary>
    public static void PublishGpuReadback(
        int viewIndex,
        ReadOnlySpan<uint> visibleBits,
        ReadOnlySpan<uint> shadowVisibleBits,
        int activeViewCount,
        ulong dispatchFrame,
        Vector3 dispatchEye,
        Vector3 dispatchForward,
        bool hasDispatchPose)
    {
        if (viewIndex is < 0 or >= 2 || _freezeCamera)
        {
            return;
        }

        lock (Sync)
        {
            int words = Math.Min(BitWordCount, visibleBits.Length);
            ReadOnlySpan<uint> visSlice = visibleBits.Slice(0, words);
            bool bitsChanged = !HasReadbackForView[viewIndex] ||
                !visSlice.SequenceEqual(GpuReadbackBits[viewIndex].AsSpan(0, words));
            visSlice.CopyTo(GpuReadbackBits[viewIndex]);
            HasReadbackForView[viewIndex] = true;

            bool suppliedShadow = shadowVisibleBits.Length > 0;
            bool shadowBitsChanged = false;
            if (suppliedShadow)
            {
                int shadWords = Math.Min(BitWordCount, shadowVisibleBits.Length);
                ReadOnlySpan<uint> shadSlice = shadowVisibleBits.Slice(0, shadWords);
                shadowBitsChanged = !HasShadowReadbackForView[viewIndex] ||
                    !shadSlice.SequenceEqual(GpuShadowReadbackBits[viewIndex].AsSpan(0, shadWords));
                shadSlice.CopyTo(GpuShadowReadbackBits[viewIndex]);
                HasShadowReadbackForView[viewIndex] = true;
            }

            _hasPendingContentDelta |= bitsChanged || shadowBitsChanged;

            if (hasDispatchPose)
            {
                ref ViewState view = ref Views[viewIndex];
                view.LastReadbackDispatchFrame = dispatchFrame;
                view.LastReadbackEye = dispatchEye;
                view.LastReadbackForward = dispatchForward;
                view.HasReadbackPose = true;
            }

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
            bool hasShadowBits = HasShadowReadbackForView[0] || (splitView && HasShadowReadbackForView[1]);
            bool splitShadow = splitView && HasShadowReadbackForView[1];
            bool bypassHiZ = IsHiZBypassed;
            bool bypassChanged = bypassHiZ != _lastEvalBypassHiZ;
            _lastEvalBypassHiZ = bypassHiZ;
            bool pendingDelta = _hasPendingContentDelta;
            _hasPendingContentDelta = false;
            bool hysteresisFlipped = false;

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
                bool wasOccluded = s.OccludedFrames >= SleepAfterFrames;

                if (s.WasOutsideFrustum)
                {
                    s.OccludedFrames = 0;
                }
                else if (gpuVisible || dispatchFrame >= s.FrustumEnterFrame)
                {
                    (s.OccludedFrames, _) = EvaluateHysteresisStep(
                        s.OccludedFrames, gpuVisible, nearGuard, bypassHiZ, SleepAfterFrames);
                }

                if ((s.OccludedFrames >= SleepAfterFrames) != wasOccluded)
                {
                    hysteresisFlipped = true;
                }

                if (hasShadowBits)
                {
                    uint shadBits = GpuShadowReadbackBits[0][i >> 5];
                    if (splitShadow)
                    {
                        shadBits |= GpuShadowReadbackBits[1][i >> 5];
                    }

                    bool gpuShadowVisible = (shadBits & (1u << (i & 31))) != 0u;
                    bool wasShadowOccluded = s.ShadowOccludedFrames >= SleepAfterFrames;
                    if (s.WasOutsideShadowHull)
                    {
                        s.ShadowOccludedFrames = 0;
                    }
                    else if (gpuShadowVisible || dispatchFrame >= s.ShadowHullEnterFrame)
                    {
                        (s.ShadowOccludedFrames, _) = EvaluateHysteresisStep(
                            s.ShadowOccludedFrames, gpuShadowVisible, nearGuard, bypassHiZ, SleepAfterFrames);
                    }

                    if ((s.ShadowOccludedFrames >= SleepAfterFrames) != wasShadowOccluded)
                    {
                        hysteresisFlipped = true;
                    }
                }
            }

            if (ShouldBumpReadbackContentGeneration(pendingDelta, false, hysteresisFlipped, bypassChanged))
            {
                _readbackContentGeneration++;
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
            return QuerySlotLocked(slot, out justWokeUp);
        }
    }

    private static VisibilityTier QuerySlotLocked(int slot, out bool justWokeUp)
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
            s.OccludedFrames = 0;
            s.WasCulled = true;
            justWokeUp = false;
            s.LastTier = VisibilityTier.FrustumCulled;
            return VisibilityTier.FrustumCulled;
        }

        if (s.WasOutsideFrustum)
        {
            s.WasOutsideFrustum = false;
            s.OccludedFrames = 0;
            s.FrustumEnterFrame = _frameCounter;
        }

        bool nearGuard = s.NearGuardMetres > 0f && minSurfaceDistSq <= s.NearGuardMetres * s.NearGuardMetres;
        if (nearGuard)
        {
            s.OccludedFrames = 0;
        }

        bool swingWake = IsSwingPreWakeActiveLocked() &&
            !s.IsInterior &&
            (s.BoundingRadius >= SwingLargeRadiusMetres ||
             minSurfaceDistSq <= SwingNearDistMetres * SwingNearDistMetres);

        bool hasFreshHiZ = (HasReadbackForView[0] || HasReadbackForView[1]) &&
                           (_frameCounter - _lastReadbackFrame) <= 12UL;

        if (!nearGuard && !IsHiZBypassed && !swingWake && hasFreshHiZ && s.OccludedFrames >= SleepAfterFrames)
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
            Array.Clear(GpuShadowReadbackBits[0], 0, BitWordCount);
            Array.Clear(GpuShadowReadbackBits[1], 0, BitWordCount);
            HasReadbackForView[0] = false;
            HasReadbackForView[1] = false;
            HasShadowReadbackForView[0] = false;
            HasShadowReadbackForView[1] = false;
            HasPendingEvalForView[0] = false;
            HasPendingEvalForView[1] = false;
            _hiZBypassFrames = 0;
            _lastBeginProcessFrame = ulong.MaxValue;
            _lastEvalFrame = ulong.MaxValue;
            _lastReadbackFrame = 0;
            _hasPendingContentDelta = false;
            _lastEvalBypassHiZ = false;
            _readbackContentGeneration++;
            _lastDeltaSec = 1.0 / 60.0;
            Views[0].Active = false;
            Views[0].HasPrevious = false;
            Views[0].HasFrozenSnapshot = false;
            Views[0].HasReadbackPose = false;
            Views[0].ShadowHullPlaneCount = 0;
            Views[0].AngularSpeedDegPerSec = 0f;
            Views[0].LinearSpeedMetresPerSec = 0f;
            Views[1].Active = false;
            Views[1].HasPrevious = false;
            Views[1].HasReadbackPose = false;
            Views[1].ShadowHullPlaneCount = 0;
            Views[1].AngularSpeedDegPerSec = 0f;
            Views[1].LinearSpeedMetresPerSec = 0f;
            _activeViewCount = 0;
            _freezeCamera = false;
            _auditCount = 0;
            _hasAuditReadback = false;
            Array.Clear(SlotBoundsGen, 0, SlotBoundsGen.Length);
            _boundsClearGeneration++;
            _boundsGeneration++;
            _cameraViewGeneration++;
        }
    }

    /// <summary>
    /// Computes tight world-space bounds for a skinned entity from its mesh AABB, trimming
    /// outstretched T-pose bind-pose arm width on upright humanoids while padding rigid props
    /// minimally (+0.06 m). When <paramref name="isLiveExtent"/> is true (bounds already reflect
    /// live bone poses via <see cref="Node3D"/> <c>CustomAabb</c>), T-pose arm trimming is skipped.
    /// Pure managed helper (safe in headless unit tests).
    /// </summary>
    public static (Vector3 Center, Vector3 HalfExtents) ComputeSkinnedEntityWorldBounds(
        Transform3D rigWorld,
        Aabb? meshLocalAabb,
        bool isCharacterRig,
        bool isLiveExtent = false)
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
                if (!isLiveExtent && box.Size.Y < 0.6f)
                {
                    center.Y = MathF.Max(center.Y, rigAt.Y + 0.75f);
                }

                Vector3 half = box.Size * 0.5f;
                // Trim outstretched T-pose bind-pose arm width on upright humanoids so wall-adjacent
                // indoor NPCs do not poke ~0.8 m through masonry walls into visible street views.
                if (!isLiveExtent && box.Size.Y >= 1.1f && box.Size.Y <= 2.3f)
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
