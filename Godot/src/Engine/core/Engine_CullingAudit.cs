using System;
using System.Collections.Generic;
using Godot;
using Refii.Entities;
using Refii.Level;

namespace Refii.Core;

/// <summary>
/// Zero-overhead gated culling auditor and on-demand 3D visualizer controller (DRY across Fable 2 and Fable 3).
/// When all toggles are off (<see cref="AnyActive"/> == false), <see cref="Tick"/> returns immediately with zero work.
/// </summary>
public static partial class Engine_CullingAudit
{
    public readonly record struct LeakEntry(
        string Name,
        string Category,
        float DistanceMetres,
        long EstimatedPrims,
        int Instances,
        string Reason);

    public readonly record struct ClassificationSummary(
        int TotalNodes,
        int HiddenNodes,
        int DistanceCulled,
        int FrustumCulled,
        int PassedToRenderer,
        int AuditedCount,
        int BehindWallLeaks,
        long BehindWallLeakPrims);

    public readonly record struct DebugReport(
        bool DeepAuditEnabled,
        ClassificationSummary Summary,
        LeakEntry[] TopLeaks);

    private struct AuditCandidate
    {
        public ulong InstanceId;
        public string Name;
        public string Category;
        public Aabb WorldBounds;
        public float DistanceMetres;
        public long EstimatedPrims;
        public int Instances;
        public bool IsGuestEntity;
        public bool IsMultiMesh;
        public bool NearOccluder;
    }

    private sealed class AuditCandidateDescComparer : IComparer<AuditCandidate>
    {
        public static readonly AuditCandidateDescComparer Instance = new();

        public int Compare(AuditCandidate a, AuditCandidate b) =>
            b.EstimatedPrims.CompareTo(a.EstimatedPrims);
    }

    private sealed partial class FreeCamMouseCapture : Node
    {
        public Vector2 AccumulatedMotion;

        public override void _Input(InputEvent @event)
        {
            if (@event is InputEventMouseMotion mm && Input.IsMouseButtonPressed(MouseButton.Right))
            {
                AccumulatedMotion += mm.Relative;
            }
        }
    }

    private const double AuditIntervalSec = 0.5;
    private const double VisualizerRefreshSec = 0.1;
    private const int LeakStreakRequired = 3;
    private const float NearLeakGuardMetres = 3.0f;
    private const int MaxAuditVisualizerBoxes = 512;
    private static float _boxRangeMetres = 30.0f;

    private static bool _deepAuditEnabled;
    private static bool _showLeakBoxes;
    private static bool _freezeFreeCamActive;
    private static bool _hiZPreviewEnabled;
    private static bool _showVisibleBoxes = true;
    private static bool _showCulledBoxes = true;
    private static bool _showLeakBoxesFilter = true;
    private static bool _showLightBoxes;

    public static bool ShowVisibleBoxes { get => _showVisibleBoxes; set => _showVisibleBoxes = value; }
    public static bool ShowCulledBoxes { get => _showCulledBoxes; set => _showCulledBoxes = value; }
    public static bool ShowLeakBoxesFilter { get => _showLeakBoxesFilter; set => _showLeakBoxesFilter = value; }
    public static bool ShowLightBoxes { get => _showLightBoxes; set => _showLightBoxes = value; }
    public static float BoxRangeMetres
    {
        get => _boxRangeMetres;
        set
        {
            float clamped = Math.Clamp(float.IsFinite(value) ? value : 30.0f, 5.0f, 300.0f);
            if (MathF.Abs(_boxRangeMetres - clamped) > 0.01f)
            {
                _boxRangeMetres = clamped;
                _lastAuditTicks = 0;
                _lastVisTicks = 0;
            }
        }
    }

    public static bool DeepAuditEnabled
    {
        get => _deepAuditEnabled;
        set
        {
            _deepAuditEnabled = value;
            Engine_VisibilityOracle.DeepAuditEnabled = value;
            Engine_GpuIndirectFoliage.DiagnosticsReadbackEnabled = value;
            if (!value)
            {
                _candidates.Clear();
                _nodeNameCache.Clear();
                _occludedStreaks.Clear();
                _lastKnownOccludedIds.Clear();
                _leakAabbScratch.Clear();
                _visibleAuditAabbScratch.Clear();
                _culledAuditAabbScratch.Clear();
                _topLeaks = Array.Empty<LeakEntry>();
                _summary = default;
                _lastAuditTicks = 0;
            }
            else
            {
                _lastAuditTicks = 0;
            }
        }
    }

    public static bool ShowLeakBoxes
    {
        get => _showLeakBoxes;
        set
        {
            _showLeakBoxes = value;
            if (!value && !_freezeFreeCamActive)
            {
                RetireNode(ref _leakBoxesNode);
            }
        }
    }

    public static bool FreezeFreeCamActive
    {
        get => _freezeFreeCamActive;
        set
        {
            if (_freezeFreeCamActive == value)
            {
                return;
            }

            _freezeFreeCamActive = value;
            Engine_VisibilityOracle.FreezeCamera = value;
            if (!value)
            {
                Engine_Views.FrozenPrimaryOverride = null;
                RestoreFrozenVisibilitySnapshot();
                if (_boundCamera is not null && GodotObject.IsInstanceValid(_boundCamera))
                {
                    _boundCamera.Current = true;
                }
                if (_freezeFreeCam is not null && GodotObject.IsInstanceValid(_freezeFreeCam))
                {
                    _freezeFreeCam.Compositor = null;
                }
                RetireNode(ref _freezeFreeCam);
                RetireNode(ref _mouseCaptureNode);
                Input.MouseMode = Input.MouseModeEnum.Visible;
                if (!_showLeakBoxes)
                {
                    RetireNode(ref _leakBoxesNode);
                }
            }
            else
            {
                _freeCamNeedsCapture = true;
                _needsFreezeSnapshot = true;
            }
        }
    }

    public static bool HiZPreviewEnabled
    {
        get => _hiZPreviewEnabled;
        set
        {
            _hiZPreviewEnabled = value;
            Engine_VisibilityOracle.HiZPreviewEnabled = value;
        }
    }

    public static bool AnyActive =>
        _deepAuditEnabled || _showLeakBoxes || _freezeFreeCamActive || _hiZPreviewEnabled;

    private readonly record struct FrozenNodeSnapshot(
        GeometryInstance3D Node,
        bool OriginalVisible,
        GeometryInstance3D.ShadowCastingSetting OriginalCastShadow,
        float OriginalVisRangeEnd,
        float OriginalVisRangeMargin);

    private static readonly List<AuditCandidate> _candidates = new(1024);
    private static readonly Dictionary<ulong, string> _nodeNameCache = new(4096);
    private static readonly Dictionary<ulong, int> _occludedStreaks = new();
    private static readonly HashSet<ulong> _lastKnownOccludedIds = new();
    private static readonly List<LeakEntry> _leaksScratch = new(25);
    private static readonly List<Engine_VisibilityOracle.SlotVisualBox> _oracleSlotBoxesScratch = new(128);
    private static readonly List<Aabb> _leakAabbScratch = new(64);
    private static readonly List<(Aabb Box, float DistSq)> _visibleAuditAabbScratch = new(256);
    private static readonly List<(Aabb Box, float DistSq)> _culledAuditAabbScratch = new(256);
    private static readonly List<FrozenNodeSnapshot> _frozenSnapshots = new(2048);
    private static readonly Vector3[] _frustumCornersScratch = new Vector3[8];
    private static Engine_VisibilityOracle.GpuQueryBounds[]? _queryScratch;
    private static readonly HashSet<ulong> _frozenHiddenIds = new();
    private static bool _needsFreezeSnapshot;

    /// <summary>True while Freeze Free-Cam is active and <paramref name="instanceId"/> was hidden at freeze capture.</summary>
    public static bool IsNodeFrozenHidden(ulong instanceId) =>
        _freezeFreeCamActive && instanceId != 0ul && _frozenHiddenIds.Contains(instanceId);

    /// <summary>True when <paramref name="name"/> belongs to a Culling Audit debug visualizer node.</summary>
    internal static bool IsDebugOverlayNodeName(string name) =>
        name is "DebugCullingLeakBoxes" or "CullingAuditFreeCamInput" or "DebugFreezeFrustum" or "DebugFreezeFreeCam";

    /// <summary>True when <paramref name="name"/> is a debug overlay or celestial sky billboard exempt from wall-leak audits.</summary>
    internal static bool IsAuditExemptNodeName(string name) =>
        IsDebugOverlayNodeName(name) ||
        name is "SunDisc" or "SunBeams" ||
        name.StartsWith("Moon", StringComparison.OrdinalIgnoreCase) ||
        name.StartsWith("SkyDome", StringComparison.OrdinalIgnoreCase) ||
        name.StartsWith("SkyMesh", StringComparison.OrdinalIgnoreCase);

    private static ClassificationSummary _summary;
    private static LeakEntry[] _topLeaks = Array.Empty<LeakEntry>();
    private static long _lastAuditTicks;
    private static long _lastVisTicks;
    private static ulong _lastProcessedAuditGen;

    private static MeshInstance3D? _leakBoxesNode;
    private static ImmediateMesh? _leakImmediateMesh;
    private static FreeCamMouseCapture? _mouseCaptureNode;

    private static Camera3D? _boundCamera;
    private static Camera3D? _freezeFreeCam;
    private static bool _freeCamNeedsCapture;
    private static Vector3 _freeCamPos;
    private static float _freeCamYaw;
    private static float _freeCamPitch;

    /// <summary>
    /// Pure renderable distance and frustum classifier (unit-testable without Godot scene nodes).
    /// Returns: 0 = PassedToRenderer, 1 = DistanceCulled, 2 = FrustumCulled.
    /// </summary>
    public static int ClassifyDistanceAndFrustum(
        Vector3 worldCenter,
        float boundingRadius,
        float distToEye,
        float visibilityRangeEnd,
        float visibilityRangeMargin,
        Plane[]? frustumPlanes)
    {
        if (visibilityRangeEnd > 0f && distToEye - boundingRadius > visibilityRangeEnd + MathF.Max(0f, visibilityRangeMargin))
        {
            return 1;
        }

        if (frustumPlanes is { Length: >= 6 } &&
            !Engine_ViewSphere.InsideAll(frustumPlanes, worldCenter, boundingRadius, 0.25f))
        {
            return 2;
        }

        return 0;
    }

    /// <summary>Exact 6-plane AABB-vs-frustum and distance classifier for scene snapshots and deep audits.</summary>
    public static int ClassifyDistanceAndFrustum(
        Aabb worldBounds,
        float distToEye,
        float visibilityRangeEnd,
        float visibilityRangeMargin,
        Plane[]? frustumPlanes)
    {
        Vector3 center = worldBounds.GetCenter();
        float boundingRadius = worldBounds.Size.Length() * 0.5f;
        if (visibilityRangeEnd > 0f && distToEye - boundingRadius > visibilityRangeEnd + MathF.Max(0f, visibilityRangeMargin))
        {
            return 1;
        }

        if (frustumPlanes is { Length: >= 6 } &&
            !Engine_VisibilityOracle.AabbIntersectsFrustum(frustumPlanes, center, worldBounds.Size * 0.5f, 0.15f))
        {
            return 2;
        }

        return 0;
    }

    /// <summary>Pure diagnostic reason classifier for objects whose AABB is hidden behind Hi-Z walls.</summary>
    public static string InferLeakReason(bool isGuestEntity, bool isMultiMesh, float boxDiagonalMetres, bool nearOccluder)
    {
        if (isGuestEntity)
        {
            return "Dynamic guest entity";
        }

        if (isMultiMesh && boxDiagonalMetres > 28f)
        {
            return "Coarse MultiMesh bounds";
        }

        return nearOccluder ? "Occluder gap / hole" : "No nearby occluder";
    }

    public static DebugReport GetReport() =>
        new(_deepAuditEnabled, _summary, _topLeaks);

    /// <summary>Main-frame hook from GameWorld; single branch no-op when all toggles are OFF.</summary>
    public static void Tick(double delta, Camera3D? camera, Node3D? regionRoot, Node? entitiesRoot = null)
    {
        if (!AnyActive || Engine_AppRoot.IsTestHost)
        {
            return;
        }

        if (camera is not null && GodotObject.IsInstanceValid(camera))
        {
            _boundCamera = camera;
        }

        if (_freezeFreeCamActive)
        {
            StepFreezeFreeCam((float)delta, camera);
            if (_needsFreezeSnapshot && Engine_VisibilityOracle.TryGetViewEye(0, out Vector3 frozenEye))
            {
                _needsFreezeSnapshot = false;
                CaptureFrozenVisibilitySnapshot(regionRoot, entitiesRoot, frozenEye, Engine_VisibilityOracle.GetViewPlanes(0));
            }
        }

        long now = System.Diagnostics.Stopwatch.GetTimestamp();

        if (_deepAuditEnabled &&
            (_lastAuditTicks == 0 ||
             System.Diagnostics.Stopwatch.GetElapsedTime(_lastAuditTicks, now).TotalSeconds >= AuditIntervalSec))
        {
            _lastAuditTicks = now;
            RunDeepSceneAudit(regionRoot, entitiesRoot);
        }
        else if (_deepAuditEnabled)
        {
            ConsumeAuditReadback();
        }

        if ((_showLeakBoxes || _freezeFreeCamActive) &&
            (_lastVisTicks == 0 ||
             System.Diagnostics.Stopwatch.GetElapsedTime(_lastVisTicks, now).TotalSeconds >= VisualizerRefreshSec))
        {
            _lastVisTicks = now;
            RedrawLeakBoxes(regionRoot ?? (Node?)camera?.GetTree()?.Root);
        }
    }

    private static void StepFreezeFreeCam(float delta, Camera3D? camera)
    {
        if (camera is null || !GodotObject.IsInstanceValid(camera) || !camera.IsInsideTree())
        {
            return;
        }

        Engine_Views.FrozenPrimaryOverride = camera;

        if (_mouseCaptureNode is null || !GodotObject.IsInstanceValid(_mouseCaptureNode))
        {
            _mouseCaptureNode = new FreeCamMouseCapture { Name = "CullingAuditFreeCamInput" };
            camera.GetTree().Root.AddChild(_mouseCaptureNode);
        }

        if (_freezeFreeCam is null || !GodotObject.IsInstanceValid(_freezeFreeCam))
        {
            _freezeFreeCam = new Camera3D
            {
                Name = "DebugFreezeFreeCam",
                TopLevel = true,
                Fov = camera.Fov,
                Near = camera.Near,
                Far = camera.Far,
                CullMask = camera.CullMask,
                Environment = camera.Environment,
                Attributes = camera.Attributes,
                Compositor = camera.Compositor,
                KeepAspect = camera.KeepAspect,
                GlobalTransform = camera.GlobalTransform,
            };
            Node parent = camera.GetParent() ?? camera.GetTree().Root;
            parent.AddChild(_freezeFreeCam);
            _freezeFreeCam.Current = true;
            _freeCamNeedsCapture = true;
        }
        else
        {
            if (!_freezeFreeCam.Current)
            {
                _freezeFreeCam.Current = true;
            }
            if (!ReferenceEquals(_freezeFreeCam.Compositor, camera.Compositor))
            {
                _freezeFreeCam.Compositor = camera.Compositor;
            }
            if (!ReferenceEquals(_freezeFreeCam.Environment, camera.Environment))
            {
                _freezeFreeCam.Environment = camera.Environment;
            }
            if (!ReferenceEquals(_freezeFreeCam.Attributes, camera.Attributes))
            {
                _freezeFreeCam.Attributes = camera.Attributes;
            }
        }

        if (_freeCamNeedsCapture)
        {
            _freeCamNeedsCapture = false;
            Transform3D startXform = camera.GlobalTransform;
            _freeCamPos = startXform.Origin;
            Vector3 euler = startXform.Basis.GetEuler();
            _freeCamYaw = euler.Y;
            _freeCamPitch = Math.Clamp(euler.X, -1.55f, 1.55f);
        }

        bool looking = Input.IsMouseButtonPressed(MouseButton.Right);
        Input.MouseModeEnum wanted = looking ? Input.MouseModeEnum.Captured : Input.MouseModeEnum.Visible;
        if (Input.MouseMode != wanted)
        {
            Input.MouseMode = wanted;
        }

        float moveX = (Input.IsKeyPressed(Key.D) ? 1f : 0f) - (Input.IsKeyPressed(Key.A) ? 1f : 0f);
        float moveY = (Input.IsKeyPressed(Key.E) ? 1f : 0f) - (Input.IsKeyPressed(Key.Q) ? 1f : 0f);
        float moveZ = (Input.IsKeyPressed(Key.S) ? 1f : 0f) - (Input.IsKeyPressed(Key.W) ? 1f : 0f);
        float speed = 18f * (Input.IsKeyPressed(Key.Shift) ? 3f : Input.IsKeyPressed(Key.Ctrl) ? 0.25f : 1f);
        Vector2 mouseDelta = _mouseCaptureNode.AccumulatedMotion;
        _mouseCaptureNode.AccumulatedMotion = Vector2.Zero;

        _freezeFreeCam.GlobalTransform = Engine_FreeCamera.Step(
            ref _freeCamPos, ref _freeCamYaw, ref _freeCamPitch,
            new Vector3(moveX, moveY, moveZ), Vector2.Zero, mouseDelta, delta, speed);
    }

    private static void RunDeepSceneAudit(Node3D? regionRoot, Node? entitiesRoot)
    {
        ConsumeAuditReadback();

        if (!Engine_VisibilityOracle.TryGetViewEye(0, out Vector3 eye))
        {
            return;
        }

        Plane[]? planes = Engine_VisibilityOracle.GetViewPlanes(0);
        bool hizActive = Engine_VisibilityOracle.GetStats().HiZActive;

        int total = 0, hidden = 0, distCulled = 0, frustumCulled = 0, passed = 0;
        _candidates.Clear();
        _culledAuditAabbScratch.Clear();
        _visibleAuditAabbScratch.Clear();

        if (regionRoot is not null && GodotObject.IsInstanceValid(regionRoot))
        {
            ScanSubtree(regionRoot, isGuestEntity: false, hizActive, in eye, planes, ref total, ref hidden, ref distCulled, ref frustumCulled, ref passed);
        }

        if (entitiesRoot is not null && GodotObject.IsInstanceValid(entitiesRoot))
        {
            ScanSubtree(entitiesRoot, isGuestEntity: true, hizActive, in eye, planes, ref total, ref hidden, ref distCulled, ref frustumCulled, ref passed);
        }

        // Audit the heaviest passed renderables first within the 1,024-slot GPU query slice.
        _candidates.Sort(AuditCandidateDescComparer.Instance);
        int auditCount = Math.Min(_candidates.Count, Engine_VisibilityOracle.MaxAuditSlots);
        if (_candidates.Count > auditCount)
        {
            _candidates.RemoveRange(auditCount, _candidates.Count - auditCount);
        }

        _queryScratch ??= new Engine_VisibilityOracle.GpuQueryBounds[Engine_VisibilityOracle.MaxAuditSlots];
        for (int i = 0; i < auditCount; i++)
        {
            Aabb wb = _candidates[i].WorldBounds;
            Vector3 center = wb.GetCenter();
            Vector3 half = (wb.Size * 0.5f).Max(new Vector3(0.15f, 0.15f, 0.15f));
            _queryScratch[i] = new Engine_VisibilityOracle.GpuQueryBounds
            {
                CenterX = center.X,
                CenterY = center.Y,
                CenterZ = center.Z,
                Radius = half.Length(),
                HalfX = half.X,
                HalfY = half.Y,
                HalfZ = half.Z,
                Pad = 1f,
            };
        }

        _lastProcessedAuditGen = 0;
        Engine_VisibilityOracle.SetAuditQueries(_queryScratch.AsSpan(0, auditCount));

        _summary = new ClassificationSummary(
            total,
            hidden,
            distCulled,
            frustumCulled,
            passed,
            auditCount,
            _summary.BehindWallLeaks,
            _summary.BehindWallLeakPrims);
    }

    private static string GetCachedNodeName(Node node)
    {
        ulong id = node.GetInstanceId();
        if (_nodeNameCache.TryGetValue(id, out string? cached))
        {
            return cached;
        }

        string name = node.Name.ToString();
        if (_nodeNameCache.Count > 16384)
        {
            _nodeNameCache.Clear();
        }
        _nodeNameCache[id] = name;
        return name;
    }

    private static void ScanSubtree(
        Node root,
        bool isGuestEntity,
        bool hizActive,
        in Vector3 eye,
        Plane[]? planes,
        ref int total,
        ref int hidden,
        ref int distCulled,
        ref int frustumCulled,
        ref int passed)
    {
        string nodeName = GetCachedNodeName(root);
        if (IsAuditExemptNodeName(nodeName))
        {
            return;
        }

        bool guestSubtree = isGuestEntity || nodeName.Equals("GameEntities", StringComparison.OrdinalIgnoreCase);

        if (root is MultiMeshInstance3D mmi && mmi.Multimesh is { } mm && mm.InstanceCount > 0)
        {
            if (mmi.CastShadow == GeometryInstance3D.ShadowCastingSetting.ShadowsOnly)
            {
                return;
            }

            if (mmi.HasMeta(Engine_LevelProps.IndirectFoliageEligibleMeta))
            {
                // GPU indirect foliage culls per-plant on GPU rather than CPU VisibilityRange/Frustum.
                return;
            }

            total++;
            if (!mmi.IsVisibleInTree() ||
                Engine_StaticHiZCuller.IsHiddenByHiZ(mmi.GetInstanceId()) ||
                (mmi.Layers & (1u | Refii.Lighting.Engine_LightZones.IndoorMask)) == 0u)
            {
                hidden++;
                return;
            }

            Aabb local = mm.CustomAabb.Size.LengthSquared() > 1e-4f
                ? mm.CustomAabb
                : (mm.Mesh?.GetAabb() ?? new Aabb(Vector3.Zero, Vector3.One));
            Aabb wb = mmi.GlobalTransform * local;
            Vector3 center = wb.GetCenter();
            float dist = eye.DistanceTo(center);
            int cls = ClassifyDistanceAndFrustum(wb, dist, mmi.VisibilityRangeEnd, mmi.VisibilityRangeEndMargin, planes);
            if (cls == 1) { distCulled++; RecordAuditBox(_culledAuditAabbScratch, wb, dist); return; }
            if (cls == 2) { frustumCulled++; RecordAuditBox(_culledAuditAabbScratch, wb, dist); return; }

            passed++;
            long primsPerInst = EstimateMeshPrims(mm.Mesh);
            _candidates.Add(new AuditCandidate
            {
                InstanceId = mmi.GetInstanceId(),
                Name = nodeName,
                Category = guestSubtree ? "EntityBatch" : "PropBatch",
                WorldBounds = wb,
                DistanceMetres = dist,
                EstimatedPrims = primsPerInst * mm.InstanceCount,
                Instances = mm.InstanceCount,
                IsGuestEntity = guestSubtree,
                IsMultiMesh = true,
                NearOccluder = hizActive,
            });
            return;
        }

        if (root is MeshInstance3D mi && mi.Mesh is { } mesh)
        {
            if (mi.CastShadow == GeometryInstance3D.ShadowCastingSetting.ShadowsOnly)
            {
                return;
            }

            total++;
            if (!mi.IsVisibleInTree() ||
                Engine_StaticHiZCuller.IsHiddenByHiZ(mi.GetInstanceId()) ||
                (mi.Layers & (1u | Refii.Lighting.Engine_LightZones.IndoorMask)) == 0u)
            {
                hidden++;
                return;
            }

            Aabb wb = mi.GlobalTransform * mesh.GetAabb();
            Vector3 center = wb.GetCenter();
            float dist = eye.DistanceTo(center);
            int cls = ClassifyDistanceAndFrustum(wb, dist, mi.VisibilityRangeEnd, mi.VisibilityRangeEndMargin, planes);
            if (cls == 1) { distCulled++; RecordAuditBox(_culledAuditAabbScratch, wb, dist); return; }
            if (cls == 2) { frustumCulled++; RecordAuditBox(_culledAuditAabbScratch, wb, dist); return; }

            passed++;
            _candidates.Add(new AuditCandidate
            {
                InstanceId = mi.GetInstanceId(),
                Name = nodeName,
                Category = guestSubtree ? "Entity" : "Prop",
                WorldBounds = wb,
                DistanceMetres = dist,
                EstimatedPrims = EstimateMeshPrims(mesh),
                Instances = 1,
                IsGuestEntity = guestSubtree,
                IsMultiMesh = false,
                NearOccluder = hizActive,
            });
            return;
        }

        int childCount = root.GetChildCount();
        for (int i = 0; i < childCount; i++)
        {
            ScanSubtree(root.GetChild(i), guestSubtree, hizActive, in eye, planes, ref total, ref hidden, ref distCulled, ref frustumCulled, ref passed);
        }
    }

    private static long EstimateMeshPrims(Mesh? mesh)
    {
        if (mesh is null)
        {
            return 0;
        }

        if (mesh is ArrayMesh arr)
        {
            long tris = 0;
            int surfaces = arr.GetSurfaceCount();
            for (int s = 0; s < surfaces; s++)
            {
                int idx = arr.SurfaceGetArrayIndexLen(s);
                if (idx > 0)
                {
                    tris += idx / 3;
                }
                else
                {
                    tris += arr.SurfaceGetArrayLen(s) / 3;
                }
            }

            return Math.Max(1L, tris);
        }

        return Math.Max(1L, mesh.GetSurfaceCount() * 64L);
    }

    private static void ConsumeAuditReadback()
    {
        if (_candidates.Count == 0 || Engine_VisibilityOracle.AuditGeneration == _lastProcessedAuditGen)
        {
            return;
        }

        if (!Engine_VisibilityOracle.TryIsAuditSlotOccluded(0, out _))
        {
            return;
        }

        _lastProcessedAuditGen = Engine_VisibilityOracle.AuditGeneration;
        _leaksScratch.Clear();
        _leakAabbScratch.Clear();
        _visibleAuditAabbScratch.Clear();
        _lastKnownOccludedIds.Clear();
        int leakCount = 0;
        long leakPrims = 0;

        for (int i = 0; i < _candidates.Count; i++)
        {
            AuditCandidate c = _candidates[i];
            if (!Engine_VisibilityOracle.TryIsAuditSlotOccluded(i, out bool occluded))
            {
                continue;
            }

            if (!occluded || c.DistanceMetres < NearLeakGuardMetres)
            {
                _occludedStreaks[c.InstanceId] = 0;
                RecordAuditBox(_visibleAuditAabbScratch, c.WorldBounds, c.DistanceMetres);
                continue;
            }

            int streak = _occludedStreaks.TryGetValue(c.InstanceId, out int prev) ? prev + 1 : 1;
            _occludedStreaks[c.InstanceId] = streak;
            if (streak < LeakStreakRequired)
            {
                RecordAuditBox(_visibleAuditAabbScratch, c.WorldBounds, c.DistanceMetres);
                continue;
            }

            _lastKnownOccludedIds.Add(c.InstanceId);
            leakCount++;
            leakPrims += c.EstimatedPrims;
            if (_showLeakBoxes)
            {
                _leakAabbScratch.Add(c.WorldBounds);
            }

            if (_leaksScratch.Count < 25)
            {
                _leaksScratch.Add(new LeakEntry(
                    c.Name,
                    c.Category,
                    c.DistanceMetres,
                    c.EstimatedPrims,
                    c.Instances,
                    InferLeakReason(c.IsGuestEntity, c.IsMultiMesh, c.WorldBounds.Size.Length(), c.NearOccluder)));
            }
        }

        _topLeaks = _leaksScratch.Count == 0 ? Array.Empty<LeakEntry>() : _leaksScratch.ToArray();
        _summary = _summary with
        {
            BehindWallLeaks = leakCount,
            BehindWallLeakPrims = leakPrims,
        };
    }

    private static void RedrawLeakBoxes(Node? parent)
    {
        if (parent is null || !GodotObject.IsInstanceValid(parent))
        {
            return;
        }

        if (_leakBoxesNode is null || !GodotObject.IsInstanceValid(_leakBoxesNode) || _leakImmediateMesh is null)
        {
            _leakImmediateMesh = new ImmediateMesh();
            var mat = new StandardMaterial3D
            {
                ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded,
                VertexColorUseAsAlbedo = true,
                NoDepthTest = true,
            };
            _leakBoxesNode = new MeshInstance3D
            {
                Name = "DebugCullingLeakBoxes",
                TopLevel = true,
                Mesh = _leakImmediateMesh,
                MaterialOverride = mat,
                CastShadow = GeometryInstance3D.ShadowCastingSetting.Off,
            };
            parent.AddChild(_leakBoxesNode);
        }

        _leakImmediateMesh.ClearSurfaces();
        _leakImmediateMesh.SurfaceBegin(Mesh.PrimitiveType.Lines);

        Vector3 refEye = (_freezeFreeCamActive && _freezeFreeCam is not null && GodotObject.IsInstanceValid(_freezeFreeCam))
            ? _freezeFreeCam.GlobalPosition
            : (Engine_VisibilityOracle.TryGetViewEye(0, out Vector3 eye)
                ? eye
                : (_boundCamera is not null && GodotObject.IsInstanceValid(_boundCamera) ? _boundCamera.GlobalPosition : Vector3.Zero));
        float maxRangeSq = _boxRangeMetres * _boxRangeMetres;

        if (_showLeakBoxes)
        {
            // Blue = Should be visible, Green = Culled, Purple = Lights (category-filtered)
            Engine_VisibilityOracle.CopySlotBoxes(_oracleSlotBoxesScratch, refEye, _boxRangeMetres);
            var blue = new Color(0.20f, 0.60f, 1.0f, 1.0f);
            var green = new Color(0.25f, 0.95f, 0.45f, 1.0f);
            var purpleCulled = new Color(0.70f, 0.40f, 1.0f, 1.0f);
            var purpleVisible = new Color(0.55f, 0.30f, 0.85f, 0.7f);

            for (int i = 0; i < _oracleSlotBoxesScratch.Count; i++)
            {
                Engine_VisibilityOracle.SlotVisualBox slot = _oracleSlotBoxesScratch[i];
                bool isLight = slot.Category == Engine_VisibilityOracle.VisibilityCategory.Light;
                if (isLight)
                {
                    if (!_showLightBoxes)
                    {
                        continue;
                    }

                    bool isVis = slot.Tier is Engine_VisibilityOracle.VisibilityTier.VisibleNear or Engine_VisibilityOracle.VisibilityTier.VisibleFar;
                    DrawAabbLines(_leakImmediateMesh, slot.Bounds, isVis ? purpleVisible : purpleCulled);
                    continue;
                }

                bool visible = slot.Tier is Engine_VisibilityOracle.VisibilityTier.VisibleNear or Engine_VisibilityOracle.VisibilityTier.VisibleFar;
                if (visible && _showVisibleBoxes)
                {
                    DrawAabbLines(_leakImmediateMesh, slot.Bounds, blue);
                }
                else if (!visible && _showCulledBoxes)
                {
                    DrawAabbLines(_leakImmediateMesh, slot.Bounds, green);
                }
            }

            if (_deepAuditEnabled)
            {
                if (_showVisibleBoxes)
                {
                    DrawFilteredAuditBoxes(_leakImmediateMesh, _visibleAuditAabbScratch, refEye, maxRangeSq, blue);
                }
                if (_showCulledBoxes)
                {
                    DrawFilteredAuditBoxes(_leakImmediateMesh, _culledAuditAabbScratch, refEye, maxRangeSq, green);
                }
                if (_showLeakBoxesFilter)
                {
                    var red = new Color(1f, 0.22f, 0.22f, 1f);
                    for (int i = 0; i < _leakAabbScratch.Count; i++)
                    {
                        Aabb box = _leakAabbScratch[i];
                        if (refEye.DistanceSquaredTo(box.GetCenter()) <= maxRangeSq)
                        {
                            DrawAabbLines(_leakImmediateMesh, box, red);
                        }
                    }
                }
            }
        }

        // Yellow = frozen camera frustum when Freeze Free-Cam is active
        if (_freezeFreeCamActive && Engine_VisibilityOracle.TryGetViewFrustumCorners(_frustumCornersScratch))
        {
            DrawFrustumLines(_leakImmediateMesh, _frustumCornersScratch, new Color(1f, 0.9f, 0.2f, 1f));
        }

        _leakImmediateMesh.SurfaceEnd();
    }

    private static void RecordAuditBox(List<(Aabb Box, float DistSq)> list, Aabb wb, float dist)
    {
        float radius = wb.Size.Length() * 0.5f;
        if (list.Count < MaxAuditVisualizerBoxes && dist - radius <= _boxRangeMetres + 5.0f)
        {
            list.Add((wb, dist * dist));
        }
    }

    private static void DrawFilteredAuditBoxes(
        ImmediateMesh mesh,
        List<(Aabb Box, float DistSq)> boxes,
        in Vector3 eye,
        float maxRangeSq,
        Color col)
    {
        for (int i = 0; i < boxes.Count; i++)
        {
            Aabb box = boxes[i].Box;
            if (eye.DistanceSquaredTo(box.GetCenter()) <= maxRangeSq)
            {
                DrawAabbLines(mesh, box, col);
            }
        }
    }

    private static void CaptureFrozenVisibilitySnapshot(
        Node3D? regionRoot,
        Node? entitiesRoot,
        in Vector3 frozenEye,
        Plane[]? frozenPlanes)
    {
        RestoreFrozenVisibilitySnapshot();

        if (regionRoot is not null && GodotObject.IsInstanceValid(regionRoot))
        {
            SnapshotSubtree(regionRoot, in frozenEye, frozenPlanes);
        }
        if (entitiesRoot is not null && GodotObject.IsInstanceValid(entitiesRoot))
        {
            SnapshotSubtree(entitiesRoot, in frozenEye, frozenPlanes);
        }
        Refii.Fx.Engine_FxDriver.EnforceFrozenVisibilityAll();
    }

    private static void SnapshotSubtree(
        Node root,
        in Vector3 frozenEye,
        Plane[]? frozenPlanes)
    {
        string name = root.Name.ToString();
        if (IsDebugOverlayNodeName(name))
        {
            return;
        }

        if (root is MultiMeshInstance3D mmi && mmi.Multimesh is { } mm && mm.InstanceCount > 0)
        {
            if (mmi.CastShadow != GeometryInstance3D.ShadowCastingSetting.ShadowsOnly)
            {
                ulong id = mmi.GetInstanceId();
                if (!mmi.Visible || Engine_StaticHiZCuller.IsHiddenByHiZ(id))
                {
                    _frozenHiddenIds.Add(id);
                }
                else
                {
                    Aabb local = mm.CustomAabb.Size.LengthSquared() > 1e-4f
                        ? mm.CustomAabb
                        : (mm.Mesh?.GetAabb() ?? new Aabb(Vector3.Zero, Vector3.One));
                    ApplyNodeFrozenSnapshot(mmi, mmi.GlobalTransform * local, in frozenEye, frozenPlanes);
                }
            }
            return;
        }

        if (root is MeshInstance3D mi && mi.Mesh is { } mesh)
        {
            if (mi.CastShadow != GeometryInstance3D.ShadowCastingSetting.ShadowsOnly)
            {
                ulong id = mi.GetInstanceId();
                if (!mi.Visible || Engine_StaticHiZCuller.IsHiddenByHiZ(id))
                {
                    _frozenHiddenIds.Add(id);
                }
                else
                {
                    ApplyNodeFrozenSnapshot(mi, mi.GlobalTransform * mesh.GetAabb(), in frozenEye, frozenPlanes);
                }
            }
        }

        int childCount = root.GetChildCount();
        for (int i = 0; i < childCount; i++)
        {
            SnapshotSubtree(root.GetChild(i), in frozenEye, frozenPlanes);
        }
    }

    private static void ApplyNodeFrozenSnapshot(
        GeometryInstance3D node,
        Aabb worldBounds,
        in Vector3 frozenEye,
        Plane[]? frozenPlanes)
    {
        Vector3 center = worldBounds.GetCenter();
        float dist = frozenEye.DistanceTo(center);
        int cls = ClassifyDistanceAndFrustum(worldBounds, dist, node.VisibilityRangeEnd, node.VisibilityRangeEndMargin, frozenPlanes);

        _frozenSnapshots.Add(new FrozenNodeSnapshot(node, node.Visible, node.CastShadow, node.VisibilityRangeEnd, node.VisibilityRangeEndMargin));
        if (cls != 0)
        {
            node.Visible = false;
            _frozenHiddenIds.Add(node.GetInstanceId());
        }
        else if (node.VisibilityRangeEnd > 0f)
        {
            node.VisibilityRangeEnd = 0f;
            node.VisibilityRangeEndMargin = 0f;
        }
    }

    private static void RestoreFrozenVisibilitySnapshot()
    {
        for (int i = 0; i < _frozenSnapshots.Count; i++)
        {
            FrozenNodeSnapshot snap = _frozenSnapshots[i];
            if (GodotObject.IsInstanceValid(snap.Node))
            {
                snap.Node.Visible = snap.OriginalVisible;
                snap.Node.CastShadow = snap.OriginalCastShadow;
                snap.Node.VisibilityRangeEnd = snap.OriginalVisRangeEnd;
                snap.Node.VisibilityRangeEndMargin = snap.OriginalVisRangeMargin;
            }
        }
        _frozenSnapshots.Clear();
        _frozenHiddenIds.Clear();
    }

    private static void DrawAabbLines(ImmediateMesh mesh, Aabb box, Color col)
    {
        Vector3 p = box.Position;
        Vector3 e = box.End;
        Span<Vector3> c = stackalloc Vector3[8];
        c[0] = new(p.X, p.Y, p.Z); c[1] = new(e.X, p.Y, p.Z);
        c[2] = new(e.X, e.Y, p.Z); c[3] = new(p.X, e.Y, p.Z);
        c[4] = new(p.X, p.Y, e.Z); c[5] = new(e.X, p.Y, e.Z);
        c[6] = new(e.X, e.Y, e.Z); c[7] = new(p.X, e.Y, e.Z);
        mesh.SurfaceSetColor(col);
        for (int i = 0; i < 4; i++)
        {
            AddSeg(mesh, c[i], c[(i + 1) & 3]);
            AddSeg(mesh, c[4 + i], c[4 + ((i + 1) & 3)]);
            AddSeg(mesh, c[i], c[4 + i]);
        }
    }

    private static void DrawFrustumLines(ImmediateMesh mesh, Vector3[] c, Color col)
    {
        mesh.SurfaceSetColor(col);
        for (int i = 0; i < 4; i++)
        {
            AddSeg(mesh, c[i], c[(i + 1) & 3]);
            AddSeg(mesh, c[4 + i], c[4 + ((i + 1) & 3)]);
            AddSeg(mesh, c[i], c[4 + i]);
        }
    }

    private static void AddSeg(ImmediateMesh mesh, Vector3 a, Vector3 b)
    {
        mesh.SurfaceAddVertex(a);
        mesh.SurfaceAddVertex(b);
    }

    private static void RetireNode<T>(ref T? node) where T : Node
    {
        if (node is not null && GodotObject.IsInstanceValid(node))
        {
            node.QueueFree();
        }
        node = null;
    }

    public static void Clear()
    {
        DeepAuditEnabled = false;
        ShowLeakBoxes = false;
        FreezeFreeCamActive = false;
        HiZPreviewEnabled = false;
        Engine_Views.FrozenPrimaryOverride = null;
        if (_boundCamera is not null && GodotObject.IsInstanceValid(_boundCamera))
        {
            _boundCamera.Current = true;
        }
        if (_freezeFreeCam is not null && GodotObject.IsInstanceValid(_freezeFreeCam))
        {
            _freezeFreeCam.Compositor = null;
        }
        RetireNode(ref _freezeFreeCam);
        RetireNode(ref _mouseCaptureNode);
        _boundCamera = null;
        _lastAuditTicks = 0;
        _lastVisTicks = 0;
        _needsFreezeSnapshot = false;
        RestoreFrozenVisibilitySnapshot();
        _occludedStreaks.Clear();
        _nodeNameCache.Clear();
        _leaksScratch.Clear();
        _lastKnownOccludedIds.Clear();
        _frozenHiddenIds.Clear();
        _leakAabbScratch.Clear();
        _visibleAuditAabbScratch.Clear();
        _culledAuditAabbScratch.Clear();
        _oracleSlotBoxesScratch.Clear();
    }
}
