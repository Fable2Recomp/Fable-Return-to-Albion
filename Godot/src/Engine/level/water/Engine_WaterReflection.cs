using System;
using System.Collections.Generic;
using Godot;

namespace Refii.Level;

/// <summary>
/// The planar mirror each water body reflects: a SubViewport over the shared world, rendered from
/// the eye reflected about the body's plane, one mirror per view.
/// </summary>
/// <remarks>
/// A MIRROR PER VIEW. Both water shaders address the mirror by the screen position, so a mirror
/// is only right for the camera it was rendered for. On split screen
/// (<see cref="Refii.Core.Engine_Views"/>) each body gets a second mirror for player two's camera,
/// and player one's follows the camera that actually draws their half (FirstViewport's, at the
/// stated horizontal angle) rather than the window's. A material is shared by both views, so it
/// carries both mirrors and the eyes they were rendered for; water.gdshader takes the mirror of
/// the eye it is drawn from. Each view keeps the full cadence of its own.
/// </remarks>
public sealed partial class Engine_WaterReflection : Node
{
    public const string NodeName = "WaterReflections";

    /// <summary>The guest's own reflection tile size — `XGSurfaceSize(256, 256, ...)`.</summary>
    private const int TileSize = 256;

    /// <summary>
    /// The visual layer the water surfaces live on, so a reflection camera can exclude them.
    ///
    /// Layer 2 (bit 1) is free by inspection: nothing in the project assigns `VisualInstance3D.Layers`
    /// at all, so every other mesh sits on the default layer 1 and no convention can collide with
    /// this one. Water must be excluded or each body reflects itself — and with several bodies in a
    /// region, each other.
    /// </summary>
    public const uint WaterLayer = 2;

    private sealed class MirrorRig
    {
        public SubViewport Viewport = null!;
        public Camera3D Camera = null!;

        /// <summary>The eye and sun direction the mirror was last rendered from, and when.</summary>
        public Transform3D RenderedEye;
        public Vector3 RenderedSun;
        public float RenderedFov = -1f;
        public int RenderedFrame = int.MinValue;
        public double RenderedWallSec = double.NegativeInfinity;
        public int UnseenFrames;
    }

    private sealed class WaterTile
    {
        public MeshInstance3D Surface = null!;
        public Aabb WorldBounds;
        public readonly List<Aabb> QueryBounds = new();
        public readonly List<int> QuerySlots = new();
        public bool LastHiZHidden;
    }

    private sealed class Body
    {
        public MeshInstance3D Surface = null!;

        /// <summary>Surfaces on the same plane, drawn with this body's mirror.</summary>
        public readonly List<MeshInstance3D> Sharers = new();
        public readonly List<Aabb> SharerBounds = new();
        public Aabb SurfaceBounds;

        /// <summary>Every material that reads this body's mirror: its own, its sharers', the vista ocean's.</summary>
        public readonly List<ShaderMaterial> Readers = new();
        public readonly List<bool> ReaderIsClassic = new();

        public void AddReader(ShaderMaterial material, bool isClassicWater)
        {
            if (!Readers.Contains(material))
            {
                Readers.Add(material);
                ReaderIsClassic.Add(isClassicWater);
            }
        }

        /// <summary>The primary view's mirror, then player two's while the screen is split.</summary>
        public readonly MirrorRig?[] Mirrors = new MirrorRig?[2];

        public float Height;
        public float Area;
        public bool IsClassicOrGuest;
        public bool IsOcean;
        public bool EligibleForModernMirror;
        public bool MirrorActiveOnReaders;
        public readonly List<WaterTile> Tiles = new();
    }

    public static int TotalWaterBodies { get; private set; }
    public static int ActivePlanarReflectionPasses { get; private set; }
    public static int HiZCulledWaterBodies { get; private set; }

    private const float MinModernMirrorAreaMetresSq = 64f;

    private static StringName? _planarReflectionName;
    private static StringName PlanarReflectionName => _planarReflectionName ??= "planar_reflection";
    private static StringName? _reflectionTexName;
    private static StringName ReflectionTexName => _reflectionTexName ??= "reflection_tex";
    private static StringName? _secondTextureName;
    private static StringName SecondTextureName => _secondTextureName ??= "reflection_tex_second";
    private static StringName? _secondEnabledName;
    private static StringName SecondEnabledName => _secondEnabledName ??= "second_reflection";
    private static StringName? _firstEyeName;
    private static StringName FirstEyeName => _firstEyeName ??= "first_eye";
    private static StringName? _secondEyeName;
    private static StringName SecondEyeName => _secondEyeName ??= "second_eye";
    private static StringName? _reflectionReprojName;
    private static StringName ReflectionReprojName => _reflectionReprojName ??= "reflection_reproj";
    private static StringName? _reflectionReprojSecondName;
    private static StringName ReflectionReprojSecondName => _reflectionReprojSecondName ??= "reflection_reproj_second";
    private static StringName? _hasReflectionReprojName;
    private static StringName HasReflectionReprojName => _hasReflectionReprojName ??= "has_reflection_reproj";
    private static StringName? _mirrorClip0Global;
    private static StringName MirrorClip0Global => _mirrorClip0Global ??= "fable_mirror_clip0";
    private static StringName? _mirrorClip1Global;
    private static StringName MirrorClip1Global => _mirrorClip1Global ??= "fable_mirror_clip1";
    private static StringName? _mirrorAlphaGlobal;
    private static StringName MirrorAlphaGlobal => _mirrorAlphaGlobal ??= "fable_mirror_alpha";
    private static StringName? _vistaOceanGlobal;
    private static StringName VistaOceanGlobal => _vistaOceanGlobal ??= "fable_vista_ocean";

    private Vector4 _publishedClip0 = new(0f, 0f, 0f, -1e9f);
    private Vector4 _publishedClip1 = new(0f, 0f, 0f, -1e9f);
    private Vector2 _publishedAlpha = Vector2.Zero;
    private Vector2 _publishedVistaOcean = Vector2.Zero;
    private MeshInstance3D? _vistaOcean;
    private float _vistaOceanHeight;

    private static readonly object InstancesGate = new();
    private static readonly List<Engine_WaterReflection> ActiveInstances = new();

    private readonly List<Body> _bodies = new();
    private readonly Plane[] _frustumPlanes = new Plane[6];

    /// <summary>Metres between two water planes that one mirror serves.</summary>
    private const float SharePlaneMetres = 0.25f;

    private int _shared;

    private Camera3D? _view;
    private Godot.Environment? _mirrorEnvironment;

    /// <summary>Beyond this, a mirror is a few pixels of sky: leave its last frame.</summary>
    private const float ReachMetres = 160f;
    private const float MirrorSeenFrustumMarginMetres = 1.5f;

    /// <summary>Mesh LOD threshold in the mirror's own pixels: the guest's switch distances
    /// scaled to 256 lines would be 0.36; this is roughly five times sooner.</summary>
    private const float ReflectionLodPixels = 4f;

    /// <summary>How far a reflection camera sees. Not the main camera's range — see its use.</summary>
    private const float ReflectionFar = 50f;

    /// <summary>
    /// The mirror's far plane. Under classic it is the view's own, as the title's mirror has none
    /// (`sub_82AA2540` builds it from the camera's near/far and culls with the five-plane
    /// `Render_BuildFrustum5_NearSides`): at 50 m a lake's far shore left the reflection and the
    /// horizon sky stood in for it. Classic casts through its own cascade world, so the full
    /// range carries none of Godot's sun-shadow cost the 50 m cut was made for.
    /// </summary>
    private static WaterMirrorSpec SpecFor(bool isClassicOrGuest)
    {
        if (isClassicOrGuest)
        {
            return new WaterMirrorSpec(
                true,
                TileSize,
                4,
                Refii.Models.Engine_ClassicMaterial.Active ? float.PositiveInfinity : ReflectionFar,
                ReflectionLodPixels);
        }

        return Engine_WaterQuality.MirrorFor(Engine_WaterMaterial.CurrentQuality);
    }

    private static float MirrorFar(float viewFar, WaterMirrorSpec spec) =>
        float.IsPositiveInfinity(spec.FarPlane) ? viewFar : Mathf.Min(viewFar, spec.FarPlane);

    private readonly int[] _turn = new int[2];
    private int _frame = -1;

    private static bool? _enabledOverride;

    /// <summary>Resolves whether planar water reflections are active from an optional override and the shader variant.</summary>
    internal static bool ResolveEnabled(bool? enabledOverride, bool ultraLow) =>
        enabledOverride ?? !ultraLow;

    /// <summary>
    /// Live levers: off, or one mirror every <see cref="Cadence"/> frames. Follows
    /// <see cref="Refii.Models.Engine_ShaderVariant.UltraLow"/> unless explicitly overridden.
    /// </summary>
    public static bool Enabled
    {
        get => ResolveEnabled(_enabledOverride, Refii.Models.Engine_ShaderVariant.UltraLow);
        set => _enabledOverride = value;
    }

    /// <summary>Clears any explicit debug override so <see cref="Enabled"/> tracks the active preset again.</summary>
    public static void ResetEnabledOverride() => _enabledOverride = null;
    public static int Cadence = 4;
    private bool _lastEnabled = Enabled;

    /// <summary>The process frame a mirror's water was last found in view.</summary>
    private static ulong _seenFrame;

    /// <summary>
    /// Whether a water body was in view at the last mirror turns, so a mirror may render: what
    /// the mirrors draw is not what the window's camera sees, and a sky element hidden because the
    /// window cannot see it (fx_no_depth_reads) could still be reflected. Two turns of slack.
    /// </summary>
    public static bool WaterInView =>
        Enabled && _seenFrame != 0 &&
        Engine.GetProcessFrames() - _seenFrame <= (ulong)(2 * System.Math.Max(Cadence, 1) + 1);

    /// <summary>Notifies every mounted <see cref="Engine_WaterReflection"/> that <c>water_quality</c> changed.</summary>
    public static void SyncAllQuality()
    {
        Engine_WaterReflection[] snapshot;
        lock (InstancesGate)
        {
            snapshot = ActiveInstances.ToArray();
        }

        foreach (Engine_WaterReflection instance in snapshot)
        {
            if (GodotObject.IsInstanceValid(instance) && instance.IsInsideTree())
            {
                instance.SyncQuality();
            }
        }
    }

    /// <summary>
    /// A mirror holds its image while the eye stands still: the reflected world is the static
    /// world and the sky (Engine_ReflectionLayer), so the same eye gives the same picture. It
    /// re-renders when the eye moves or turns by more than these, or after HoldFrames regardless,
    /// so cloud drift and lamp flicker in the reflection stay alive.
    /// </summary>
    private const float MoveMetres = 0.02f;
    private const float TurnCosine = 0.9999985f;
    public static int HoldFrames = 24;

    /// <summary>Mirror renders skipped because the eye had not moved, for the debug channel.</summary>
    public static long Held;

    /// <summary>
    /// Mounts one mirrored viewport per water body. `water` is the container `Engine_LevelScene`
    /// builds; `view` is the camera the frame is drawn from.
    /// </summary>
    public void Mount(Node3D water, Camera3D view)
    {
        _view = view;
        _vistaOcean = null;
        _vistaOceanHeight = 0f;
        Engine_WaterMaterial.SyncConfigIfNeeded();

        if (!Refii.Models.Engine_ClassicMaterial.Active && !Engine_WaterMaterial.GuestMode)
        {
            Cadence = Engine_WaterQuality.MirrorFor(Engine_WaterMaterial.CurrentQuality).Cadence;
        }

        foreach (Node child in water.GetChildren())
        {
            if (child is not MeshInstance3D surface ||
                surface.MaterialOverride is not ShaderMaterial material)
            {
                continue;
            }

            // The surface is flat, so any vertex gives the plane. The mesh is built in region
            // space and the container carries no transform, but the LEVEL ROOT mirrors X — so the
            // height has to be read through the node's own global transform rather than from the
            // authored BaseHeight, or a level whose root flips would place the mirror wrong.
            Aabb bounds = surface.GetAabb();
            Aabb worldBounds = surface.GlobalTransform * bounds;
            float height = surface.GlobalTransform.Origin.Y +
                (bounds.Position.Y + (bounds.Size.Y * 0.5f));
            float footprintArea = System.MathF.Abs(bounds.Size.X * bounds.Size.Z);

            surface.Layers = WaterLayer;

            bool hasClassicWaterMeta = material.HasMeta(Engine_ClassicWater.Meta);
            bool classicOrGuest = hasClassicWaterMeta ||
                material.GetShaderParameter("guest_water").AsBool();
            bool vistaBody = surface.HasMeta(Refii.Level.Engine_LevelScene.VistaWaterBodyMeta);
            WaterMirrorSpec spec = SpecFor(classicOrGuest);

            // ONE MIRROR PER PLANE. A planar reflection depends only on the plane, so a surface
            // within SharePlaneMetres of a mirror already made reads that one — the vista ocean
            // sits 0.1 below the body it extends, and a level's bodies often share a level.
            Body? same = _bodies.Find(b =>
                b.IsClassicOrGuest == classicOrGuest &&
                System.MathF.Abs(b.Height - height) <= SharePlaneMetres);

            // THE VISTA OCEAN NEVER DRIVES A MIRROR. It spans the horizon, so it is always "in
            // view" even where the ground hides all of it — a mirror of its own, or a vote to
            // refresh a shared one, would re-render the scene for water nobody sees. It reads the
            // mirror of a body on its plane as that body last left it, or none at all.
            bool ocean = surface.Name == Refii.Level.Engine_LevelScene.VistaOceanNodeName;
            if (ocean)
            {
                _vistaOcean = surface;
                _vistaOceanHeight = height;
            }
            if (ocean && same is null)
            {
                material.SetShaderParameter(PlanarReflectionName, false);
                continue;
            }

            if (same is not null)
            {
                same.AddReader(material, hasClassicWaterMeta);
                if (!ocean)
                {
                    same.Sharers.Add(surface);
                    same.SharerBounds.Add(worldBounds);
                    if (!vistaBody)
                    {
                        same.Area += footprintArea;
                    }
                }

                if (classicOrGuest && same.Mirrors[0] is { } existing)
                {
                    Texture2D shared = existing.Viewport.GetTexture();
                    material.SetShaderParameter(ReflectionTexName, shared);
                    BindMirror(material, shared);
                    material.SetShaderParameter(PlanarReflectionName, true);
                }
                else
                {
                    material.SetShaderParameter(PlanarReflectionName, false);
                }

                ++_shared;
                continue;
            }

            var body = new Body
            {
                Surface = surface,
                SurfaceBounds = worldBounds,
                Height = height,
                Area = (!ocean && !vistaBody) ? footprintArea : 0f,
                IsClassicOrGuest = classicOrGuest,
                IsOcean = ocean,
                EligibleForModernMirror = false,
            };

            if (classicOrGuest && spec.Enabled)
            {
                MirrorRig mirror = NewMirror(view, spec);
                Texture2D mirrorTex = mirror.Viewport.GetTexture();
                material.SetShaderParameter(ReflectionTexName, mirrorTex);
                BindMirror(material, mirrorTex);
                material.SetShaderParameter(PlanarReflectionName, true);
                body.Mirrors[0] = mirror;
            }
            else
            {
                material.SetShaderParameter(PlanarReflectionName, false);
            }

            body.AddReader(material, hasClassicWaterMeta);
            _bodies.Add(body);
        }

        // In Modern Forward+, allocate at most ONE planar reflection mirror on the dominant
        // non-vista lake plane (>= 64 m^2); smaller ponds and vista bodies rely on SSR + sky dome.
        Body? dominantModern = null;
        foreach (Body candidate in _bodies)
        {
            if (!candidate.IsClassicOrGuest &&
                candidate.Area >= MinModernMirrorAreaMetresSq &&
                (dominantModern is null || candidate.Area > dominantModern.Area))
            {
                dominantModern = candidate;
            }
        }
        if (dominantModern is not null)
        {
            dominantModern.EligibleForModernMirror = true;
        }

        SyncMainCameraCullMask();
        SyncQuality();
        SyncVistaOceanClip();
        foreach (Body body in _bodies)
        {
            RegisterWaterTile(body, body.Surface, body.SurfaceBounds);
            for (int i = 0; i < body.Sharers.Count; i++)
            {
                RegisterWaterTile(body, body.Sharers[i], body.SharerBounds[i]);
            }
        }
        TotalWaterBodies = _bodies.Count;

        if (_bodies.Count != 0)
        {
            bool classicActive = Refii.Models.Engine_ClassicMaterial.Active || Engine_WaterMaterial.GuestMode;
            WaterMirrorSpec activeSpec = SpecFor(classicActive);
            int activeMirrors = classicActive
                ? _bodies.Count
                : (activeSpec.Enabled && dominantModern is not null ? 1 : 0);
            string farDesc = float.IsPositiveInfinity(activeSpec.FarPlane) ? "view far" : $"far {activeSpec.FarPlane:0}m";
            string desc = activeSpec.Enabled && activeMirrors > 0
                ? $"{activeSpec.TileHeight}p (cadence {activeSpec.Cadence}, {farDesc})"
                : "SSR-only (0 SubViewports)";
            GD.Print($"[water] {activeMirrors}/{_bodies.Count} planar reflection body(s), {desc}, {_shared} surface(s) sharing one");
        }
    }

    public override void _EnterTree()
    {
        lock (InstancesGate)
        {
            if (!ActiveInstances.Contains(this))
            {
                ActiveInstances.Add(this);
            }
        }
        Refii.Core.Engine_Views.ViewsChanged += SyncViews;
    }

    public override void _ExitTree()
    {
        lock (InstancesGate)
        {
            ActiveInstances.Remove(this);
        }
        Refii.Core.Engine_Views.ViewsChanged -= SyncViews;
        foreach (Body body in _bodies)
        {
            for (int t = 0; t < body.Tiles.Count; t++)
            {
                WaterTile tile = body.Tiles[t];
                for (int q = 0; q < tile.QuerySlots.Count; q++)
                {
                    if (tile.QuerySlots[q] >= 0)
                    {
                        Refii.Core.Engine_VisibilityOracle.Unregister(tile.QuerySlots[q]);
                    }
                }
                tile.QuerySlots.Clear();
                tile.QueryBounds.Clear();
                if (tile.LastHiZHidden && GodotObject.IsInstanceValid(tile.Surface))
                {
                    tile.Surface.Visible = true;
                }
                tile.LastHiZHidden = false;
            }
            body.Tiles.Clear();
            for (int r = 0; r < body.Readers.Count; r++)
            {
                ShaderMaterial reader = body.Readers[r];
                if (!GodotObject.IsInstanceValid(reader))
                {
                    continue;
                }

                if (!body.ReaderIsClassic[r])
                {
                    reader.SetShaderParameter("planar_reflection", false);
                    reader.SetShaderParameter("reflection_tex", default(Variant));
                    reader.SetShaderParameter(SecondEnabledName, false);
                    reader.SetShaderParameter(SecondTextureName, default(Variant));
                    reader.SetShaderParameter(HasReflectionReprojName, false);
                }
                else
                {
                    BindMirror(reader, null);
                    BindMirror(reader, null, Engine_ClassicWater.ReflectionSamplerSecond);
                }
            }

            body.Readers.Clear();
            body.ReaderIsClassic.Clear();
            body.Sharers.Clear();
        }

        ClearMirrorClipGlobals();
        _bodies.Clear();
        TotalWaterBodies = 0;
        ActivePlanarReflectionPasses = 0;
        HiZCulledWaterBodies = 0;
        _vistaOcean = null;
        _vistaOceanHeight = 0f;
        _view = null;
    }

    private void SyncVistaOceanClip()
    {
        bool active = Enabled &&
            _vistaOcean is not null &&
            GodotObject.IsInstanceValid(_vistaOcean) &&
            _vistaOcean.IsVisibleInTree();
        float h = active ? _vistaOceanHeight : 0f;
        var next = active ? new Vector2(1f, h) : Vector2.Zero;
        if (_publishedVistaOcean != next)
        {
            _publishedVistaOcean = next;
            Refii.Lighting.Engine_PostFxParams.SetVistaOcean(active, h);
            RenderingServer.GlobalShaderParameterSet(VistaOceanGlobal, next);
        }
    }

    private void ClearMirrorClipGlobalsOnly()
    {
        var defaultClip = new Vector4(0f, 0f, 0f, -1e9f);
        if (_publishedAlpha != Vector2.Zero)
        {
            _publishedAlpha = Vector2.Zero;
            RenderingServer.GlobalShaderParameterSet(MirrorAlphaGlobal, Vector2.Zero);
        }

        if (_publishedClip0 != defaultClip)
        {
            _publishedClip0 = defaultClip;
            RenderingServer.GlobalShaderParameterSet(MirrorClip0Global, defaultClip);
        }

        if (_publishedClip1 != defaultClip)
        {
            _publishedClip1 = defaultClip;
            RenderingServer.GlobalShaderParameterSet(MirrorClip1Global, defaultClip);
        }
    }

    private void ClearMirrorClipGlobals()
    {
        ClearMirrorClipGlobalsOnly();

        if (_publishedVistaOcean != Vector2.Zero)
        {
            _publishedVistaOcean = Vector2.Zero;
            Refii.Lighting.Engine_PostFxParams.SetVistaOcean(false, 0f);
            RenderingServer.GlobalShaderParameterSet(VistaOceanGlobal, Vector2.Zero);
        }
    }

    private static void DeactivateModernMirror(Body body)
    {
        body.MirrorActiveOnReaders = false;
        foreach (MirrorRig? rig in body.Mirrors)
        {
            if (rig is not null)
            {
                rig.RenderedFrame = int.MinValue;
                rig.UnseenFrames = 0;
                if (GodotObject.IsInstanceValid(rig.Viewport))
                {
                    rig.Viewport.RenderTargetUpdateMode = SubViewport.UpdateMode.Disabled;
                }
            }
        }

        for (int r = 0; r < body.Readers.Count; r++)
        {
            ShaderMaterial reader = body.Readers[r];
            if (GodotObject.IsInstanceValid(reader) && !body.ReaderIsClassic[r])
            {
                reader.SetShaderParameter(PlanarReflectionName, false);
                reader.SetShaderParameter(SecondEnabledName, false);
                reader.SetShaderParameter(HasReflectionReprojName, false);
            }
        }
    }

    private static Vector2I MirrorSizeFor(Vector2 screen, int tileH) =>
        new(Mathf.Clamp(Mathf.RoundToInt(tileH * screen.X / Mathf.Max(screen.Y, 1f)), 1, 4 * tileH), tileH);

    /// <summary>One mirror's viewport and camera, parented here; <paramref name="view"/> seeds its range.</summary>
    private MirrorRig NewMirror(Camera3D view, WaterMirrorSpec spec)
    {
        Vector2 initialScreen = view.GetViewport()?.GetVisibleRect().Size ?? new Vector2(16f, 9f);
        var viewport = new SubViewport
        {
            Size = MirrorSizeFor(initialScreen, spec.TileHeight),

            // SHARED WORLD, which is the opposite of what the front end's viewport wants. The
            // UI sets OwnWorld3D so its cameras cannot see the world; a reflection is nothing
            // BUT the world, so it must render into the same World3D the main camera does.
            RenderTargetUpdateMode = SubViewport.UpdateMode.Disabled,
            RenderTargetClearMode = SubViewport.ClearMode.Always,
            TransparentBg = false,

            // NO POSITIONAL SHADOWS IN A REFLECTION. Each viewport re-renders the region's
            // eight shadowed lamps for a 256-pixel mirror; measured 2026-09-04 in the
            // market at night, three reflections drew 230M of the frame's 328M primitives
            // and held the game at 8 fps with no water on screen.
            PositionalShadowAtlasSize = 0,
            GuiDisableInput = true,
            HandleInputLocally = false,
            Msaa3D = Viewport.Msaa.Disabled,
            UseOcclusionCulling = false,

            // LINEAR, NOT DISPLAY-ENCODED. An LDR viewport's 3D output is clamped to 1 and
            // sRGB-encoded into RGBA8; the water samples it as the linear colour the title's
            // reflection tile holds, so every reflected mid-tone read about 2.4x too bright and
            // the classic water's `oC0 *= c20.w` took it to white.
            UseHdr2D = true,

            // Coarser LOD of anything whose detail is under spec.LodPixels in the mirror.
            MeshLodThreshold = spec.LodPixels,
        };

        var camera = new Camera3D
        {
            // ONLY THE REFLECTED LAYER (Engine_ReflectionLayer): terrain, vista, props, lamps,
            // clouds and the celestial elements opt in; entities, FX, HUD sprites and the
            // water itself never do, and no light's caster mask includes the bit, so a mirror
            // renders no sun cascades. The A/B lever restores "everything except the water".
            CullMask = Engine_ReflectionLayer.MirrorCullMask,
            Near = view.Near,
            Far = MirrorFar(view.Far, spec),
            KeepAspect = Camera3D.KeepAspectEnum.Height,
            Environment = SyncMirrorEnvironment(view),
            Current = true,

            // No Compositor and no Attributes on purpose — see the class comment. This camera
            // renders linear HDR for the water shader to compose; the main camera's exposure
            // pass tone-maps the result once, with the frame it lands in.
        };

        viewport.AddChild(camera);
        AddChild(viewport);
        return new MirrorRig { Viewport = viewport, Camera = camera };
    }

    private Godot.Environment? _mirrorEnvSource;
    private int _mirrorEnvGen = -1;

    private Godot.Environment? SyncMirrorEnvironment(Camera3D source)
    {
        Godot.Environment? worldEnv = source.GetViewport()?.World3D?.Environment
            ?? source.Environment
            ?? GetViewport()?.World3D?.Environment;
        if (worldEnv is null)
        {
            return null;
        }

        int envGen = Refii.Lighting.Engine_EnvironmentWrites.Generation;
        if (_mirrorEnvironment is not null &&
            ReferenceEquals(worldEnv, _mirrorEnvSource) &&
            _mirrorEnvGen == envGen)
        {
            return _mirrorEnvironment;
        }

        _mirrorEnvSource = worldEnv;
        _mirrorEnvGen = envGen;
        _mirrorEnvironment ??= new Godot.Environment();
        if (_mirrorEnvironment.BackgroundMode != worldEnv.BackgroundMode)
            _mirrorEnvironment.BackgroundMode = worldEnv.BackgroundMode;
        if (!ReferenceEquals(_mirrorEnvironment.Sky, worldEnv.Sky))
            _mirrorEnvironment.Sky = worldEnv.Sky;
        if (_mirrorEnvironment.BackgroundColor != worldEnv.BackgroundColor)
            _mirrorEnvironment.BackgroundColor = worldEnv.BackgroundColor;
        if (MathF.Abs(_mirrorEnvironment.BackgroundEnergyMultiplier - worldEnv.BackgroundEnergyMultiplier) > 1e-4f)
            _mirrorEnvironment.BackgroundEnergyMultiplier = worldEnv.BackgroundEnergyMultiplier;
        if (_mirrorEnvironment.AmbientLightSource != worldEnv.AmbientLightSource)
            _mirrorEnvironment.AmbientLightSource = worldEnv.AmbientLightSource;
        if (_mirrorEnvironment.AmbientLightColor != worldEnv.AmbientLightColor)
            _mirrorEnvironment.AmbientLightColor = worldEnv.AmbientLightColor;
        if (MathF.Abs(_mirrorEnvironment.AmbientLightEnergy - worldEnv.AmbientLightEnergy) > 1e-4f)
            _mirrorEnvironment.AmbientLightEnergy = worldEnv.AmbientLightEnergy;
        if (MathF.Abs(_mirrorEnvironment.AmbientLightSkyContribution - worldEnv.AmbientLightSkyContribution) > 1e-4f)
            _mirrorEnvironment.AmbientLightSkyContribution = worldEnv.AmbientLightSkyContribution;
        if (_mirrorEnvironment.TonemapMode != worldEnv.TonemapMode)
            _mirrorEnvironment.TonemapMode = worldEnv.TonemapMode;
        if (MathF.Abs(_mirrorEnvironment.TonemapExposure - worldEnv.TonemapExposure) > 1e-4f)
            _mirrorEnvironment.TonemapExposure = worldEnv.TonemapExposure;
        if (_mirrorEnvironment.FogEnabled != worldEnv.FogEnabled)
            _mirrorEnvironment.FogEnabled = worldEnv.FogEnabled;
        if (_mirrorEnvironment.FogEnabled)
        {
            if (_mirrorEnvironment.FogMode != worldEnv.FogMode)
                _mirrorEnvironment.FogMode = worldEnv.FogMode;
            if (_mirrorEnvironment.FogLightColor != worldEnv.FogLightColor)
                _mirrorEnvironment.FogLightColor = worldEnv.FogLightColor;
            if (MathF.Abs(_mirrorEnvironment.FogLightEnergy - worldEnv.FogLightEnergy) > 1e-4f)
                _mirrorEnvironment.FogLightEnergy = worldEnv.FogLightEnergy;
            if (MathF.Abs(_mirrorEnvironment.FogDensity - worldEnv.FogDensity) > 1e-6f)
                _mirrorEnvironment.FogDensity = worldEnv.FogDensity;
            if (MathF.Abs(_mirrorEnvironment.FogAerialPerspective - worldEnv.FogAerialPerspective) > 1e-4f)
                _mirrorEnvironment.FogAerialPerspective = worldEnv.FogAerialPerspective;
            if (MathF.Abs(_mirrorEnvironment.FogSkyAffect - worldEnv.FogSkyAffect) > 1e-4f)
                _mirrorEnvironment.FogSkyAffect = worldEnv.FogSkyAffect;
        }

        // Mirrors never run froxel volumetric fog, SDFGI, SSAO, SSIL, or glow passes.
        if (_mirrorEnvironment.VolumetricFogEnabled) _mirrorEnvironment.VolumetricFogEnabled = false;
        if (_mirrorEnvironment.SdfgiEnabled) _mirrorEnvironment.SdfgiEnabled = false;
        if (_mirrorEnvironment.SsaoEnabled) _mirrorEnvironment.SsaoEnabled = false;
        if (_mirrorEnvironment.SsilEnabled) _mirrorEnvironment.SsilEnabled = false;
        if (_mirrorEnvironment.GlowEnabled) _mirrorEnvironment.GlowEnabled = false;
        return _mirrorEnvironment;
    }

    /// <summary>Updates Modern water bodies when <c>water_quality</c> changes live at runtime.</summary>
    public void SyncQuality()
    {
        if (_view is null || !GodotObject.IsInstanceValid(_view))
        {
            return;
        }

        WaterMirrorSpec modernSpec = Engine_WaterQuality.MirrorFor(Engine_WaterMaterial.CurrentQuality);
        if (!Refii.Models.Engine_ClassicMaterial.Active && !Engine_WaterMaterial.GuestMode)
        {
            Cadence = modernSpec.Cadence;
            _frame = -1;
        }

        foreach (Body body in _bodies)
        {
            if (body.IsClassicOrGuest)
            {
                continue;
            }

            if (!Enabled || !modernSpec.Enabled || !body.EligibleForModernMirror)
            {
                DeactivateModernMirror(body);
                continue;
            }

            MirrorRig primary = body.Mirrors[0] ??= NewMirror(_view, modernSpec);
            Vector2I targetSize = MirrorSizeFor(_view.GetViewport()?.GetVisibleRect().Size ?? new Vector2(16f, 9f), modernSpec.TileHeight);
            if (primary.Viewport.Size != targetSize)
            {
                primary.Viewport.Size = targetSize;
            }
            primary.Viewport.MeshLodThreshold = modernSpec.LodPixels;
            primary.Viewport.UseOcclusionCulling = false;
            primary.Camera.Far = MirrorFar(_view.Far, modernSpec);
            primary.RenderedFrame = int.MinValue;
            primary.UnseenFrames = 0;
            body.MirrorActiveOnReaders = false;
            Texture2D tex = primary.Viewport.GetTexture();

            foreach (ShaderMaterial reader in body.Readers)
            {
                if (GodotObject.IsInstanceValid(reader))
                {
                    reader.SetShaderParameter(ReflectionTexName, tex);
                    reader.SetShaderParameter(PlanarReflectionName, false);
                    reader.SetShaderParameter(HasReflectionReprojName, false);
                }
            }
        }

        if (!modernSpec.Enabled)
        {
            ClearMirrorClipGlobalsOnly();
        }

        SyncViews();
    }

    /// <summary>
    /// Builds player two's mirror on every body while the two views are open (Engine_Views.Open)
    /// and frees it when they close; binds it while they are drawn and unbinds it while the window
    /// draws, so a split or rejoin builds nothing. A water.gdshader material takes it as its second
    /// mirror and picks by eye; a classic water material takes it as its reflection sampler's
    /// second-view twin, which its composition fetches in player two's view (Engine_ClassicWater).
    /// </summary>
    private void SyncViews()
    {
        bool open = Refii.Core.Engine_Views.Open && _view is not null && GodotObject.IsInstanceValid(_view);
        bool split = open && Refii.Core.Engine_Views.Split;
        foreach (Body body in _bodies)
        {
            WaterMirrorSpec spec = SpecFor(body.IsClassicOrGuest);
            bool allowMirror = spec.Enabled && (body.IsClassicOrGuest || body.EligibleForModernMirror);
            MirrorRig? second = body.Mirrors[1];
            if (open && allowMirror && second is null)
            {
                second = NewMirror(_view!, spec);
                body.Mirrors[1] = second;
            }

            if (split && allowMirror && second is not null)
            {
                for (int r = 0; r < body.Readers.Count; r++)
                {
                    ShaderMaterial reader = body.Readers[r];
                    if (!GodotObject.IsInstanceValid(reader))
                    {
                        continue;
                    }
                    if (!body.ReaderIsClassic[r])
                    {
                        reader.SetShaderParameter(SecondTextureName, second.Viewport.GetTexture());
                        reader.SetShaderParameter(SecondEnabledName, true);
                    }
                    else
                    {
                        BindMirror(reader, second.Viewport.GetTexture(), Engine_ClassicWater.ReflectionSamplerSecond);
                    }
                }
            }
            else if (second is not null)
            {
                for (int r = 0; r < body.Readers.Count; r++)
                {
                    ShaderMaterial reader = body.Readers[r];
                    if (!GodotObject.IsInstanceValid(reader))
                    {
                        continue;
                    }
                    if (!body.ReaderIsClassic[r])
                    {
                        reader.SetShaderParameter(SecondEnabledName, false);
                        reader.SetShaderParameter(SecondTextureName, default(Variant));
                    }
                    else
                    {
                        BindMirror(reader, null, Engine_ClassicWater.ReflectionSamplerSecond);
                    }
                }

                if (!open || !allowMirror)
                {
                    if (GodotObject.IsInstanceValid(second.Viewport))
                    {
                        second.Viewport.QueueFree();
                    }

                    body.Mirrors[1] = null;
                }
            }
        }

        SyncMainCameraCullMask();
    }

    private void SyncMainCameraCullMask()
    {
        Engine_ReflectionLayer.SyncMainCameraCullMask(_view);
        Engine_ReflectionLayer.SyncMainCameraCullMask(Refii.Core.Engine_Views.FirstViewport?.GetCamera3D());
        Engine_ReflectionLayer.SyncMainCameraCullMask(Refii.Core.Engine_Views.Second);
    }

    /// <summary>Re-applies the mirror cameras' cull mask after the lever moved.</summary>
    public void ApplyCullMask()
    {
        SyncMainCameraCullMask();
        foreach (Body body in _bodies)
        {
            foreach (MirrorRig? mirror in body.Mirrors)
            {
                if (mirror is not null && GodotObject.IsInstanceValid(mirror.Camera))
                {
                    mirror.Camera.CullMask = Engine_ReflectionLayer.MirrorCullMask;
                }
            }
        }
    }

    /// <summary>Number of reflection bodies currently mounted for the active region.</summary>
    public int BodyCount => _bodies.Count;

    /// <summary>Stops every planar reflection viewport cleanly (e.g., on RD device loss or skip_3d=reflections).</summary>
    public void DisableAll()
    {
        ClearMirrorClipGlobals();
        foreach (Body body in _bodies)
        {
            foreach (MirrorRig? mirror in body.Mirrors)
            {
                if (mirror is not null && GodotObject.IsInstanceValid(mirror.Viewport))
                {
                    mirror.Viewport.RenderTargetUpdateMode = SubViewport.UpdateMode.Disabled;
                }
            }
        }
    }

    public override void _Process(double delta)
    {
    	using var _framePhase = Refii.Core.Engine_FramePhases.Measure("waterreflection");
        if (Refii.Core.Engine_RdHealth.IsDeviceLost)
        {
            DisableAll();
            return;
        }
        Engine_WaterMaterial.SyncConfigIfNeeded();
        SyncVistaOceanClip();
        if (_view is null || _bodies.Count == 0)
        {
            return;
        }

        bool split = Refii.Core.Engine_Views.Split;
        if (split)
        {
            PublishEyes();
        }

        if (_lastEnabled != Enabled)
        {
            _lastEnabled = Enabled;
            SyncQuality();
        }

        UpdateWaterTileHiZVisibility();

        if (!Enabled)
        {
            return;
        }

        ++_frame;

        for (int view = 0; view < (split ? 2 : 1); ++view)
        {
            if (TrySource(view, out Camera3D camera, out Vector2 screen))
            {
                RenderTurn(view, camera, screen);
            }
        }
    }

    private const float WaterSubTileMetres = 32f;
    private const int WaterMaxGridDim = 8;

    private static void RegisterWaterTile(Body body, MeshInstance3D surface, Aabb worldBounds)
    {
        if (!GodotObject.IsInstanceValid(surface))
        {
            return;
        }

        float farDist = ResolveWaterHiZFarDistance();
        var tile = new WaterTile
        {
            Surface = surface,
            WorldBounds = worldBounds,
            LastHiZHidden = false,
        };

        int nx = worldBounds.Size.X > WaterSubTileMetres
            ? Math.Clamp((int)MathF.Ceiling(worldBounds.Size.X / WaterSubTileMetres), 1, WaterMaxGridDim)
            : 1;
        int nz = worldBounds.Size.Z > WaterSubTileMetres
            ? Math.Clamp((int)MathF.Ceiling(worldBounds.Size.Z / WaterSubTileMetres), 1, WaterMaxGridDim)
            : 1;

        float stepX = worldBounds.Size.X / nx;
        float stepZ = worldBounds.Size.Z / nz;
        for (int ix = 0; ix < nx; ix++)
        {
            for (int iz = 0; iz < nz; iz++)
            {
                var cellPos = new Vector3(
                    worldBounds.Position.X + (ix * stepX),
                    worldBounds.Position.Y,
                    worldBounds.Position.Z + (iz * stepZ));
                var cellSize = new Vector3(stepX, MathF.Max(worldBounds.Size.Y, 0.2f), stepZ);
                var cellBounds = new Aabb(cellPos, cellSize);
                Vector3 halfExt = (cellBounds.Size * 0.5f) + new Vector3(0.25f, 0.20f, 0.25f);
                int slot = Refii.Core.Engine_VisibilityOracle.Register(
                    Refii.Core.Engine_VisibilityOracle.VisibilityCategory.Water,
                    cellBounds.GetCenter(),
                    halfExt,
                    nearGuardMetres: 1.5f,
                    farDistanceMetres: farDist);
                tile.QueryBounds.Add(cellBounds);
                tile.QuerySlots.Add(slot);
            }
        }

        body.Tiles.Add(tile);
    }

    internal static float ResolveWaterHiZFarDistance()
    {
        float scaled = 400.0f * Math.Clamp(Engine_PropStreamer.ReadCullDistanceScale(), 0.25f, 2.0f);
        return Math.Clamp(scaled, 80.0f, 1200.0f);
    }

    private void UpdateWaterTileHiZVisibility()
    {
        if (Refii.Core.Engine_CullingAudit.FreezeFreeCamActive)
        {
            return;
        }

        int hiddenCount = 0;
        for (int b = 0; b < _bodies.Count; b++)
        {
            Body body = _bodies[b];
            for (int t = 0; t < body.Tiles.Count; t++)
            {
                WaterTile tile = body.Tiles[t];
                if (tile.QuerySlots.Count == 0)
                {
                    continue;
                }

                bool allCulled = true;
                for (int q = 0; q < tile.QuerySlots.Count; q++)
                {
                    int slot = tile.QuerySlots[q];
                    if (slot < 0)
                    {
                        allCulled = false;
                        break;
                    }

                    Refii.Core.Engine_VisibilityOracle.VisibilityTier tier =
                        Refii.Core.Engine_VisibilityOracle.Query(slot);
                    if (tier != Refii.Core.Engine_VisibilityOracle.VisibilityTier.Occluded)
                    {
                        allCulled = false;
                        break;
                    }
                }

                bool shouldHide = allCulled;
                if (shouldHide)
                {
                    hiddenCount++;
                }

                if (shouldHide == tile.LastHiZHidden)
                {
                    continue;
                }

                tile.LastHiZHidden = shouldHide;
                if (GodotObject.IsInstanceValid(tile.Surface))
                {
                    tile.Surface.Visible = !shouldHide;
                }
            }
        }

        HiZCulledWaterBodies = hiddenCount;
    }

    /// <summary>
    /// The camera a view is drawn through and its screen size: the window's camera and visible
    /// rect, or on split screen each player's own camera and half.
    /// </summary>
    private bool TrySource(int view, out Camera3D camera, out Vector2 screen)
    {
        camera = null!;
        screen = new Vector2(TileSize, TileSize);
        if (view == 0)
        {
            if (Refii.Core.Engine_Views.FrozenPrimaryOverride is { } frozen &&
                GodotObject.IsInstanceValid(frozen))
            {
                camera = frozen;
                screen = frozen.GetViewport()?.GetVisibleRect().Size ?? screen;
                return true;
            }

            if (Refii.Core.Engine_Views.Split && Refii.Core.Engine_Views.FirstViewport is { } first &&
                first.GetCamera3D() is { } own)
            {
                camera = own;
                screen = first.Size;
                return true;
            }

            camera = _view!;
            screen = _view!.GetViewport()?.GetVisibleRect().Size ?? screen;
            return true;
        }

        if (!Refii.Core.Engine_Views.Split ||
            Refii.Core.Engine_Views.Second is not { } second || !GodotObject.IsInstanceValid(second) ||
            Refii.Core.Engine_Views.SecondViewport is not { } secondView)
        {
            return false;
        }

        camera = second;
        screen = secondView.Size;
        return true;
    }

    /// <summary>The eyes the two mirrors are rendered for, which water.gdshader chooses between per draw.</summary>
    private void PublishEyes()
    {
        if (!TrySource(0, out Camera3D first, out _) || !TrySource(1, out Camera3D second, out _))
        {
            return;
        }

        Vector3 firstEye = first.GlobalPosition;
        Vector3 secondEye = second.GlobalPosition;
        foreach (Body body in _bodies)
        {
            if (body.Mirrors[1] is null)
            {
                continue;
            }

            for (int r = 0; r < body.Readers.Count; r++)
            {
                ShaderMaterial reader = body.Readers[r];
                if (!body.ReaderIsClassic[r])
                {
                    reader.SetShaderParameter(FirstEyeName, firstEye);
                    reader.SetShaderParameter(SecondEyeName, secondEye);
                }
            }
        }
    }

    /// <summary>One view's turn: re-renders at most one of its mirrors that is in view, in reach and stale.</summary>
    private void RenderTurn(int view, Camera3D source, Vector2 screen)
    {
        Transform3D eye = source.GlobalTransform;
        float fov = source.Fov;
        if (!Refii.Core.Engine_VisibilityOracle.TryGetViewPlanes(view, out Plane[] oraclePlanes) || oraclePlanes.Length == 0)
        {
            return;
        }
        int frustumCount = System.Math.Min(oraclePlanes.Length, _frustumPlanes.Length);
        oraclePlanes.AsSpan(0, frustumCount).CopyTo(_frustumPlanes);
        float maxMirrorReach = ReachMetres * System.Math.Clamp(Engine_PropStreamer.ReadCullDistanceScale(), 0.25f, 2.0f);
        Vector3 rawSun = Refii.Lighting.Engine_PostFxParams.SunDirection;
        Vector3 currentSun = rawSun.LengthSquared() > 1e-6f ? rawSun.Normalized() : Vector3.Up;

        // ONE MIRROR PER FRAME, and only one that is in view and in reach. Each is a full
        // scene traversal with the sun's cascades; a region carries several bodies, and
        // rendering them all every frame cost more than the frame itself. `Once` renders on
        // the next frame and keeps the texture, so the others show their last mirror.
        int effectiveCadence = System.Math.Max(Cadence, 1);
        int candidates = 0;
        MirrorRig? chosen = null;
        Body? chosenBody = null;
        for (int i = 0; i < _bodies.Count; ++i)
        {
            Body body = _bodies[(_turn[view] + i) % _bodies.Count];
            WaterMirrorSpec bodySpec = SpecFor(body.IsClassicOrGuest);
            if (!bodySpec.Enabled || (!body.IsClassicOrGuest && !body.EligibleForModernMirror) ||
                body.Mirrors[view] is not { } mirror)
            {
                continue;
            }

            bool seen = false;
            if (body.Tiles.Count > 0)
            {
                for (int t = 0; t < body.Tiles.Count && !seen; t++)
                {
                    WaterTile tile = body.Tiles[t];
                    if (!GodotObject.IsInstanceValid(tile.Surface) || !tile.Surface.IsVisibleInTree())
                    {
                        continue;
                    }

                    for (int q = 0; q < tile.QueryBounds.Count; q++)
                    {
                        if (!InView(tile.QueryBounds[q], _frustumPlanes, eye.Origin, maxMirrorReach))
                        {
                            continue;
                        }

                        int slot = tile.QuerySlots[q];
                        if (view == 0 && slot >= 0 &&
                            Refii.Core.Engine_VisibilityOracle.Query(slot) ==
                                Refii.Core.Engine_VisibilityOracle.VisibilityTier.Occluded)
                        {
                            continue;
                        }

                        seen = true;
                        break;
                    }
                }
            }
            else if (body.IsOcean)
            {
                seen = Seen(body.Surface, body.SurfaceBounds, _frustumPlanes, eye.Origin, maxMirrorReach);
                if (!seen)
                {
                    for (int s = 0; s < body.Sharers.Count; ++s)
                    {
                        if (Seen(body.Sharers[s], body.SharerBounds[s], _frustumPlanes, eye.Origin, maxMirrorReach))
                        {
                            seen = true;
                            break;
                        }
                    }
                }
            }
            if (!seen)
            {
                mirror.UnseenFrames++;
                if (!body.IsClassicOrGuest && mirror.UnseenFrames >= Engine_WaterQuality.MirrorDeactivateUnseenFrames)
                {
                    if (view == 0 && body.MirrorActiveOnReaders)
                    {
                        DeactivateModernMirror(body);
                        ClearMirrorClipGlobalsOnly();
                    }
                    else if (view == 1)
                    {
                        mirror.RenderedFrame = int.MinValue;
                        mirror.UnseenFrames = 0;
                        if (GodotObject.IsInstanceValid(mirror.Viewport))
                        {
                            mirror.Viewport.RenderTargetUpdateMode = SubViewport.UpdateMode.Disabled;
                        }
                        for (int r = 0; r < body.Readers.Count; r++)
                        {
                            ShaderMaterial reader = body.Readers[r];
                            if (GodotObject.IsInstanceValid(reader) && !body.ReaderIsClassic[r])
                            {
                                reader.SetShaderParameter(SecondEnabledName, false);
                            }
                        }
                    }
                }
                continue;
            }

            mirror.UnseenFrames = 0;
            ++candidates;
            if (chosen is null && ShouldRender(body, mirror, eye, fov, currentSun, effectiveCadence, view))
            {
                chosen = mirror;
                chosenBody = body;
            }
        }

        if (candidates != 0)
        {
            _seenFrame = Engine.GetProcessFrames();
        }

        _turn[view] = candidates == 0 ? _turn[view] : (_turn[view] + 1) % _bodies.Count;
        if (view == 0)
        {
            TotalWaterBodies = _bodies.Count;
            ActivePlanarReflectionPasses = chosen is not null ? 1 : 0;
        }
        if (chosen is null || chosenBody is null)
        {
            return;
        }

        WaterMirrorSpec spec = SpecFor(chosenBody.IsClassicOrGuest);
        float mirrorFov = chosenBody.IsClassicOrGuest ? fov : Engine_WaterQuality.ComputeOverscanFov(fov);

        // THE VIEW'S OWN PROJECTION: its angle (with overscan margin on Modern mirrors), axis, and range.
        if (MathF.Abs(chosen.Camera.Fov - mirrorFov) > 1e-4f)
        {
            chosen.Camera.Fov = mirrorFov;
        }
        if (chosen.Camera.KeepAspect != source.KeepAspect)
        {
            chosen.Camera.KeepAspect = source.KeepAspect;
        }

        float far = MirrorFar(source.Far, spec);
        Transform3D mirroredTransform = Mirror(eye, chosenBody.Height);

        if (chosen.Camera.Near != source.Near)
        {
            chosen.Camera.Near = source.Near;
        }

        if (!chosenBody.IsClassicOrGuest)
        {
            float aspect = screen.X / Mathf.Max(screen.Y, 1f);
            bool keepWidth = source.KeepAspect == Camera3D.KeepAspectEnum.Width;
            Engine_WaterQuality.ComputeObliqueMirrorParams(
                eye.Origin,
                -mirroredTransform.Basis.Column2,
                mirroredTransform.Basis.Column1,
                mirroredTransform.Basis.Column0,
                chosenBody.Height,
                mirrorFov,
                aspect,
                keepWidth,
                out float clipY,
                out float alpha);

            var clipVec = new Vector4(mirroredTransform.Origin.X, mirroredTransform.Origin.Y, mirroredTransform.Origin.Z, clipY);
            if (view == 0)
            {
                if (_publishedClip0 != clipVec)
                {
                    _publishedClip0 = clipVec;
                    RenderingServer.GlobalShaderParameterSet(MirrorClip0Global, clipVec);
                }
                Vector2 nextAlpha = Refii.Core.Engine_Views.Split
                    ? new Vector2(alpha, _publishedAlpha.Y)
                    : new Vector2(alpha, 0f);
                if (_publishedAlpha != nextAlpha)
                {
                    _publishedAlpha = nextAlpha;
                    RenderingServer.GlobalShaderParameterSet(MirrorAlphaGlobal, nextAlpha);
                }
            }
            else
            {
                if (_publishedClip1 != clipVec)
                {
                    _publishedClip1 = clipVec;
                    RenderingServer.GlobalShaderParameterSet(MirrorClip1Global, clipVec);
                }
                var nextAlpha = new Vector2(_publishedAlpha.X, alpha);
                if (_publishedAlpha != nextAlpha)
                {
                    _publishedAlpha = nextAlpha;
                    RenderingServer.GlobalShaderParameterSet(MirrorAlphaGlobal, nextAlpha);
                }
            }

            Projection reproj = Engine_WaterQuality.BuildMainScreenReprojection(eye, mirrorFov, aspect, keepWidth);
            StringName reprojParam = view == 0 ? ReflectionReprojName : ReflectionReprojSecondName;
            StringName eyeParam = view == 0 ? FirstEyeName : SecondEyeName;
            bool splitNow = Refii.Core.Engine_Views.Split;
            for (int r = 0; r < chosenBody.Readers.Count; r++)
            {
                ShaderMaterial reader = chosenBody.Readers[r];
                if (!GodotObject.IsInstanceValid(reader) || chosenBody.ReaderIsClassic[r])
                {
                    continue;
                }

                reader.SetShaderParameter(reprojParam, reproj);
                reader.SetShaderParameter(eyeParam, eye.Origin);
                reader.SetShaderParameter(PlanarReflectionName, true);
                if (splitNow && chosenBody.Mirrors[1] is not null)
                {
                    reader.SetShaderParameter(SecondEnabledName, true);
                }
                if (view == 0)
                {
                    reader.SetShaderParameter(HasReflectionReprojName, true);
                }
            }
            chosenBody.MirrorActiveOnReaders = true;
        }

        if (chosen.Camera.Far != far)
        {
            chosen.Camera.Far = far;
        }

        if (chosen.Viewport.MeshLodThreshold != spec.LodPixels)
        {
            chosen.Viewport.MeshLodThreshold = spec.LodPixels;
        }
        if (chosen.Viewport.UseOcclusionCulling)
        {
            chosen.Viewport.UseOcclusionCulling = false;
        }

        Godot.Environment? mirrorEnv = SyncMirrorEnvironment(source);
        if (chosen.Camera.Environment != mirrorEnv)
        {
            chosen.Camera.Environment = mirrorEnv;
        }

        // THE SCREEN'S ASPECT. Both water shaders address the mirror by the screen position, so
        // it has to cover what the screen covers: square, it held only the middle of a 16:9 view
        // stretched across the whole width.
        Vector2I size = MirrorSizeFor(screen, spec.TileHeight);
        if (chosen.Viewport.Size != size)
        {
            chosen.Viewport.Size = size;
        }
        chosen.Camera.GlobalTransform = mirroredTransform;
        chosen.Viewport.RenderTargetUpdateMode = SubViewport.UpdateMode.Once;
        chosen.RenderedEye = eye;
        chosen.RenderedSun = currentSun;
        chosen.RenderedFov = fov;
        chosen.RenderedFrame = _frame;
        chosen.RenderedWallSec = Time.GetTicksUsec() * 1e-6;
    }

    private static bool Seen(MeshInstance3D surface, in Aabb bounds, Plane[] frustum, Vector3 eye, float maxReach) =>
        GodotObject.IsInstanceValid(surface) && surface.IsVisibleInTree() && InView(bounds, frustum, eye, maxReach);

    internal const float SunCosineThreshold = 0.99985f;
    internal const float FovChangeThresholdDegrees = 0.1f;

    internal static bool IsMirrorStaleInputs(
        in Transform3D lastEye,
        in Transform3D currentEye,
        float lastFov,
        float currentFov,
        in Vector3 lastSun,
        in Vector3 currentSun) =>
        lastEye.Origin.DistanceSquaredTo(currentEye.Origin) > MoveMetres * MoveMetres ||
        lastEye.Basis.Column2.Dot(currentEye.Basis.Column2) < TurnCosine ||
        lastEye.Basis.Column1.Dot(currentEye.Basis.Column1) < TurnCosine ||
        (lastFov > 0f && MathF.Abs(lastFov - currentFov) > FovChangeThresholdDegrees) ||
        lastSun.LengthSquared() < 0.5f ||
        lastSun.Dot(currentSun) < SunCosineThreshold;

    private bool ShouldRender(Body body, MirrorRig mirror, in Transform3D eye, float fov, in Vector3 currentSun, int cadence, int view)
    {
        bool hasRendered = mirror.RenderedFrame >= 0;
        int framesSince = hasRendered ? (_frame - mirror.RenderedFrame) : int.MaxValue;
        bool activeOnReaders = body.IsClassicOrGuest || (view == 0 ? body.MirrorActiveOnReaders : hasRendered);
        bool staleInputs = !hasRendered || IsMirrorStaleInputs(mirror.RenderedEye, eye, mirror.RenderedFov, fov, mirror.RenderedSun, currentSun);
        WaterQualityTier quality = Engine_WaterMaterial.CurrentQuality;
        bool modernThrottled = !body.IsClassicOrGuest && quality <= WaterQualityTier.Balanced;
        bool immediate = hasRendered && (body.IsClassicOrGuest
            ? Engine_WaterQuality.NeedsImmediateMirrorRefresh(mirror.RenderedEye, eye, mirror.RenderedFov, fov)
            : Engine_WaterQuality.ShouldAllowImmediateMirrorRefresh(quality, mirror.RenderedEye, eye, mirror.RenderedFov, fov));
        if (modernThrottled && hasRendered && !immediate)
        {
            double nowSec = Time.GetTicksUsec() * 1e-6;
            if ((nowSec - mirror.RenderedWallSec) < Engine_WaterQuality.MirrorMinIntervalSeconds(quality))
            {
                ++Held;
                return false;
            }
        }
        bool render = Engine_WaterQuality.ShouldRenderMirrorFrame(
            framesSince,
            cadence,
            HoldFrames,
            hasRendered,
            activeOnReaders,
            staleInputs,
            immediate);
        if (!render && framesSince >= cadence && !staleInputs)
        {
            ++Held;
        }

        return render;
    }

    /// <summary>Whether a surface's cached world bounds touch the frustum and lie within reach.</summary>
    private static bool InView(in Aabb bounds, Plane[] frustum, Vector3 eye, float maxReach)
    {
        Vector3 nearest = eye.Clamp(bounds.Position, bounds.End);
        if (nearest.DistanceTo(eye) > maxReach)
        {
            return false;
        }

        return Refii.Core.Engine_VisibilityOracle.IsAabbInView(bounds, frustum, MirrorSeenFrustumMarginMetres);
    }

    /// <summary>
    /// The Householder reflection of a camera about the horizontal plane `y = height`.
    ///
    /// `sub_82AA22B0` builds `row_i = e_i - 2 * n_i * n`, which for a horizontal plane leaves X and
    /// Z alone and negates Y. The origin flips to `2h - y`.
    ///
    /// THE BASIS IS REBUILT, NOT NEGATED. Applying the mirror to the basis directly gives an
    /// IMPROPER basis — determinant -1 — because a reflection reverses handedness, and Godot
    /// derives the view matrix from that transform: triangle winding reverses, every backface
    /// becomes a front face, and the reflection renders inside-out. The guest flips its cull mode
    /// for the pass instead.
    ///
    /// Reflecting the FORWARD and UP vectors and rebuilding through LookingAt gives the identical
    /// mirrored view with a proper rotation, because `cross(mirror(a), mirror(b))` is
    /// `-mirror(cross(a, b))` — the two sign flips cancel and the frame comes back right-handed.
    /// Winding is then untouched and no cull state has to change. The image is therefore
    /// horizontally flipped against the guest's improper-basis render, and the shader samples the
    /// tile at 1-u to undo it.
    /// </summary>
    private static Transform3D Mirror(Transform3D eye, float height)
    {
        Vector3 origin = eye.Origin;
        origin.Y = (2f * height) - origin.Y;

        // Godot cameras look down their own -Z.
        Vector3 forward = -eye.Basis.Column2;
        Vector3 up = eye.Basis.Column1;

        forward.Y = -forward.Y;
        up.Y = -up.Y;

        // Degenerate when the camera looks straight down the mirror normal; hold the eye's own up.
        if (Mathf.Abs(forward.Normalized().Dot(up.Normalized())) > 0.999f)
        {
            up = Vector3.Up;
        }

        return new Transform3D(Basis.LookingAt(forward, up), origin);
    }

    /// <summary>
    /// The mirror as g_ReflectionSampler on every pass of a classic water material: the core
    /// and the blended fringe it chains (Engine_ClassicWater) both sample it.
    /// </summary>
    private static void BindMirror(ShaderMaterial material, Texture2D? mirror) =>
        BindMirror(material, mirror, Engine_ClassicWater.ReflectionSampler);

    /// <summary>The same for a named sampler: the reflection's second-view twin takes player two's mirror.</summary>
    private static void BindMirror(ShaderMaterial material, Texture2D? mirror, string sampler)
    {
        for (Material? pass = material; pass is ShaderMaterial shader; pass = shader.NextPass)
        {
            shader.SetShaderParameter(sampler, mirror is null ? default(Variant) : mirror);
        }
        // The body's other pair (plain or MISTED): a node switched into a mist volume must not
        // draw with its reflection unbound.
        if (material.HasMeta(Engine_ClassicWater.MistedPairMeta) &&
            material.GetMeta(Engine_ClassicWater.MistedPairMeta).Obj is ShaderMaterial twin)
        {
            for (Material? pass = twin; pass is ShaderMaterial shader; pass = shader.NextPass)
            {
                shader.SetShaderParameter(sampler, mirror is null ? default(Variant) : mirror);
            }
        }
    }
}
