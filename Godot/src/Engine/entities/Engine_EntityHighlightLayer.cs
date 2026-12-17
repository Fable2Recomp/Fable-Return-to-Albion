using System;
using Godot;

namespace Refii.Entities;

/// <summary>
/// The guest's targeting-highlight buffer: every highlighted object redrawn into a cleared
/// half-resolution surface, which the post chain resolves, bleeds and composites around it.
/// </summary>
/// <remarks>
/// `sub_82197AE8` runs the pass. `sub_82A6A1D0` allocates the target at `qword_834A5FE8 / 2` in
/// each axis, clears colour, depth and stencil, and binds a half-res depth-stencil of its own, so
/// the hardware z-test only sorts the highlighted objects against each other; occlusion by the
/// scene is the silhouette shader's clip. `sub_82A6A378` redraws each enrolled object with the
/// pass index at `drawCtx + 0x6FC` set to 5, which `sub_822D7530` maps to bucket 9 and the
/// `OUTLINEMATERIAL` shaders. Enrolment IS the colour: `sub_825738F0` reaching `sub_82A79678`
/// sets `*(proxy + 28) |= 0x80`, and the gather `sub_822975F8(scene, sub_82A6A1C8, 2, 0x80, 0)`
/// selects on it.
///
/// The object draws `g_OutliningColour`, built per draw by `sub_82B24BE0` (binding 166):
/// rgb from the renderable's +0x100 — the stated bytes in the order `(+98, +97, +96) / 255`,
/// packed by `sub_82572C18` at 0x82572d8c..0x82572e58 — and alpha
/// `max(1 - 0.02 * distance, 0.1) * lodFade`, the distance from the camera. The stated fourth
/// byte never reaches the shader. Here the proxies draw a SLOT and the colour and alpha travel in
/// <see cref="Target"/>, so nothing about the look depends on Godot's colour pipeline.
///
/// Native shape, the same as <see cref="Refii.Fx.Engine_FxAdditiveLayer"/>: a SubViewport sharing
/// the world at half the host's size, a camera copying the main camera, a render layer only this
/// viewport's camera sees, and the texture published for the post chain on the render thread.
///
/// ONE INSTANCE PER VIEW (<see cref="Refii.Core.Engine_Views"/>). View 0 mirrors the window's
/// camera, or player one's view while the screen is split; view 1 exists only while split and
/// mirrors player two's. Each is half its own view's size, takes its alpha from its own camera's
/// distance, and is read by its own view's post chain
/// (<see cref="TrySnapshot(int, out Rid, out float, Target[])"/>).
/// </remarks>
public partial class Engine_EntityHighlightLayer : Node
{
    /// <summary>18: 19 is the lamp host, 20 displacement, 21 the additive effects layer.</summary>
    public const int Layer = 18;

    public const uint LayerMask = 1u << (Layer - 1);

    /// <summary>Highlighted objects drawn at once. The guest has no cap; two players each
    /// fading one target out while another fades in is four.</summary>
    public const int Slots = 8;

    /// <summary>One highlighted object as the post chain needs it.</summary>
    /// <param name="Colour">rgb and alpha of `g_OutliningColour`, quantised to 1/255.</param>
    /// <param name="Min">World-space box, low corner.</param>
    /// <param name="Max">World-space box, high corner.</param>
    public readonly record struct Target(bool Present, Vector4 Colour, Vector3 Min, Vector3 Max);

    /// <summary>`flt_8209CEC4`: the alpha lost per unit of camera distance.</summary>
    private const float AlphaPerUnit = 0.02f;

    /// <summary>`flt_8209B650`: the alpha floor.</summary>
    private const float AlphaFloor = 0.1f;

    /// <summary>Views a layer can be drawn for: the window or player one's, and player two's.</summary>
    public const int Views = 2;

    private static readonly object Gate = new();
    private static Engine_EntityHighlightLayer? _current;
    private static readonly Rid[] _publishedTex = new Rid[Views];
    private static readonly Vector2I[] _publishedSize = new Vector2I[Views];
    private static readonly ulong[] _publishedGen = new ulong[Views];
    private static readonly Rid[] _resolvedTex = new Rid[Views];
    private static readonly Vector2I[] _resolvedSize = new Vector2I[Views];
    private static readonly ulong[] _resolvedGen = new ulong[Views];
    private static readonly Rid[] _resolvedRd = new Rid[Views];

    /// <summary>Per view: the post chain found the published texture is no longer a device
    /// texture, so the next publish re-queries the viewport texture RID.</summary>
    private static readonly bool[] _stale = new bool[Views];
    private static readonly bool[] _publishedActive = new bool[Views];
    private static readonly float[] _publishedScale = { 1f, 1f };
    private static readonly Target[][] _published = { new Target[Slots], new Target[Slots] };
    private readonly Target[] _targets = new Target[Slots];

    /// <summary>The guest's blur width this frame, in half-res texels; 0 until it has stated
    /// one. Reported on the debug channel beside the silhouette counts.</summary>
    public static int WidthTexels { get; private set; }

    private SubViewport _viewport = null!;
    private Camera3D _camera = null!;
    private Viewport? _host;
    private Viewport? _boundSizeHost;
    private bool _sizeDirty = true;
    private float _lastScale3D = -1f;

    /// <summary>The viewport Ensure was called from; view 0's host whenever the screen is whole.</summary>
    private Viewport? _windowHost;

    /// <summary>Which view this instance draws for.</summary>
    private int _view;

    /// <summary>View 1's instance while the screen is split; held by view 0's.</summary>
    private Engine_EntityHighlightLayer? _second;

    private Vector2I _size;
    private bool _enabled = true;
    private bool _usable;

    private readonly Refii.Core.Engine_ViewportRidRefresh<Rid> _ridRefresh = new(static r => r.IsValid);
    private readonly Target[] _lastRenderedTargets = new Target[Slots];
    private Transform3D _lastRenderedTransform;
    private float _lastRenderedFov = -1f;
    private Vector2I _lastRenderedSize;
    private bool _wasActive;
    private int _warmFrames;

    private bool HostAlive => _host is not null && GodotObject.IsInstanceValid(_host);

    public static Engine_EntityHighlightLayer? Current => _current;

    /// <summary>Whether the viewport texture resolved for the post chain.</summary>
    public bool Usable => _usable;

    public Vector2I Size => _size;

    /// <summary>The layer's pixels, for the debug channel — a GPU readback, main thread.</summary>
    public Image? Capture() => _viewport?.GetTexture()?.GetImage();

    /// <summary>
    /// Whether silhouettes should be built on the layer this frame: the layer is up and the post
    /// chain, its only reader, both runs and can reach the colour layer. On the Mobile renderer it
    /// cannot (<see cref="Refii.Lighting.Engine_PostFxRoute"/>), so without the fallback path no
    /// proxy is built and the viewport stays Disabled. When Mobile fallback compositing is active
    /// (<see cref="Engine_MobileHighlight"/>), silhouettes are drawn directly without PostFx.
    /// </summary>
    public static bool Present =>
        _current is not null && GodotObject.IsInstanceValid(_current) && _current.IsInsideTree() &&
        _current._enabled && _current._usable && (Refii.Lighting.Engine_PostFxParams.Enabled &&
        Refii.Lighting.Engine_PostFxRoute.LayersReachScreen || FallbackComposites) &&
        RenderingServer.GetRenderingDevice() is not null;

    /// <summary>Whether the Mobile/fallback renderer draws the highlight itself where the post chain cannot (<see cref="Engine_MobileHighlight"/>).</summary>
    private static bool FallbackComposites =>
        (Refii.Core.Engine_Platform.IsMobileRenderer ||
         Refii.Lighting.Engine_PostFxRoute.Current == Refii.Lighting.Engine_PostFxRoute.State.Unusable) &&
        Engine_MobileHighlight.Composites;


    /// <summary>Whether <paramref name="view"/>'s targeting highlight layer is actively rendering this frame.</summary>
    public static bool IsViewActive(int view)
    {
        if (view is < 0 or >= Views) return false;
        lock (Gate)
        {
            return _publishedActive[view];
        }
    }

    /// <summary>
    /// The layer texture for the post chain, valid only when something was drawn on it this
    /// frame. Render-thread safe: plain values under a lock.
    /// </summary>
    public static bool TrySnapshot(out Rid layer, out float scale, Target[] targets) =>
        TrySnapshot(0, null, out layer, out scale, targets);

    /// <summary>
    /// <paramref name="view"/>'s layer for that view's post chain: 0 the window or player one's
    /// view, 1 player two's. Render-thread safe.
    /// </summary>
    public static bool TrySnapshot(int view, out Rid layer, out float scale, Target[] targets) =>
        TrySnapshot(view, null, out layer, out scale, targets);

    /// <summary>
    /// <paramref name="view"/>'s layer for that view's post chain, validating cached
    /// device texture lifetimes against <paramref name="rd"/> and publication generations.
    /// </summary>
    public static bool TrySnapshot(
        int view, RenderingDevice? rd, out Rid layer, out float scale, Target[] targets)
    {
        Rid texRid;
        Vector2I size;
        ulong gen;
        lock (Gate)
        {
            if (view < 0 || view >= Views || !_publishedActive[view])
            {
                layer = default;
                scale = 1f;
                System.Array.Clear(targets, 0, Slots);
                return false;
            }

            texRid = _publishedTex[view];
            size = _publishedSize[view];
            gen = _publishedGen[view];
            scale = _publishedScale[view];
            if (!texRid.IsValid || size.X <= 0 || size.Y <= 0)
            {
                layer = default;
                scale = 1f;
                System.Array.Clear(targets, 0, Slots);
                return false;
            }

            System.Array.Copy(_published[view], targets, Slots);
        }

        layer = Refii.Core.Engine_RdHealth.ResolveRdOnRenderThread(
            texRid,
            size,
            gen,
            ref _resolvedTex[view],
            ref _resolvedSize[view],
            ref _resolvedGen[view],
            ref _resolvedRd[view],
            rd);
        if (!layer.IsValid)
        {
            System.Array.Clear(targets, 0, Slots);
            return false;
        }

        return true;
    }

    public void SetEnabled(bool on)
    {
        _enabled = on;
        if (_viewport is not null && !on)
        {
            _viewport.RenderTargetUpdateMode = SubViewport.UpdateMode.Disabled;
        }

        if (_second is not null && GodotObject.IsInstanceValid(_second))
        {
            _second.SetEnabled(on);
        }
    }

    public static void Ensure(Node context)
    {
        if (_current is not null && GodotObject.IsInstanceValid(_current)) return;
        if (RenderingServer.GetRenderingDevice() is null) return;
        SceneTree? tree = context.GetTree();
        if (tree is null) return;
        Viewport host = context.GetViewport() ?? tree.Root;
        var node = new Engine_EntityHighlightLayer { Name = "EntityHighlightLayer", _host = host, _windowHost = host };
        _current = node;
        tree.Root.CallDeferred(Node.MethodName.AddChild, node);
    }

    public override void _Ready()
    {
        _host ??= GetViewport();
        _windowHost ??= _host;
        Engine_EntityHighlight.WarmShader();

        // Cleared to zero, the guest's own clear (`sub_82A6A1D0`, 0x82a6a28c..0x82a6a2a4). Only
        // R and G are read — the slot and the silhouette — so the alpha channel never matters.
        _viewport = new SubViewport
        {
            Name = "HighlightViewport",
            TransparentBg = false,
            RenderTargetUpdateMode = SubViewport.UpdateMode.Disabled,
            RenderTargetClearMode = SubViewport.ClearMode.Always,
            Msaa3D = Viewport.Msaa.Disabled,
            UseDebanding = false,
            // Linear FP16 target: entity_highlight_silhouette.gdshader encodes linear slot/8.0 and
            // -VERTEX.z/256.0 for fable_postfx_highlightprep.glsl (OcclusionTolerance = 0.15 m).
            UseHdr2D = true,
            UseOcclusionCulling = false,
            PositionalShadowAtlasSize = 0,
            World3D = _host!.World3D,
        };

        // Linear and unexposed: the slot is an index, and any grading would move it.
        var env = new Godot.Environment
        {
            BackgroundMode = Godot.Environment.BGMode.Color,
            BackgroundColor = new Color(0f, 0f, 0f, 1f),
            TonemapMode = Godot.Environment.ToneMapper.Linear,
            TonemapExposure = 1f,
            AmbientLightSource = Godot.Environment.AmbientSource.Disabled,
            GlowEnabled = false,
        };

        _camera = new Camera3D { Name = "HighlightCamera", CullMask = LayerMask | (_view == 1 ? Refii.Models.Engine_ClassicViews.SecondViewLayer : 0u), Environment = env };
        _viewport.AddChild(_camera);
        AddChild(_viewport);
        _camera.Current = true;

        // After the entity walk has placed and posed (GameEntities runs at default priority) and
        // before the FX layers at 900/1000: the texture published here must be this frame's.
        ProcessPriority = 850;
        Resize();
        _usable = RenderingServer.GetRenderingDevice() is not null;
        if (!_usable)
        {
            GD.Print("[highlight] layer: the viewport texture has no render-device texture; " +
                "the targeting glow stays off");
        }

        if (_view == 0)
        {
            Refii.Core.Engine_Views.ViewsChanged += FollowViews;
            FollowViews();
        }
    }

    /// <summary>
    /// View 0's: builds view 1's while the two views are open (Engine_Views.Open) and frees it when they
    /// close; hosts this instance on player one's view while they are drawn and on the window while it
    /// draws, so a split or rejoin re-hosts and builds nothing.
    /// </summary>
    private void FollowViews()
    {
        if (!GodotObject.IsInstanceValid(this) || !IsInsideTree())
        {
            return;
        }

        if (Refii.Core.Engine_Views.Open &&
            Refii.Core.Engine_Views.FirstViewport is { } first && GodotObject.IsInstanceValid(first) &&
            Refii.Core.Engine_Views.SecondViewport is { } second && GodotObject.IsInstanceValid(second))
        {
            _host = Refii.Core.Engine_Views.Split ? first : _windowHost;
            if (_second is null || !GodotObject.IsInstanceValid(_second))
            {
                _second = new Engine_EntityHighlightLayer
                {
                    Name = "EntityHighlightLayerSecondView",
                    _view = 1,
                    _host = second,
                    _enabled = _enabled,
                };
                AddChild(_second);
            }
            else
            {
                _second._host = second;
            }

            return;
        }

        _host = _windowHost;
        if (_second is not null && GodotObject.IsInstanceValid(_second))
        {
            _second.QueueFree();
        }

        _second = null;
        lock (Gate)
        {
            _publishedTex[1] = default;
            _publishedSize[1] = default;
            _publishedActive[1] = false;
            ++_publishedGen[1];
        }
    }

    private void QueueViewportRidRefresh()
    {
        if (_viewport is null || !GodotObject.IsInstanceValid(_viewport) ||
            !_ridRefresh.TryBeginRefresh(out ulong generation, out Vector2I capturedSize))
        {
            return;
        }

        Rid vpRid = _viewport.GetViewportRid();
        int viewIndex = _view;
        RenderingServer.CallOnRenderThread(Callable.From(() =>
        {
            Rid texRid = RenderingServer.ViewportGetTexture(vpRid);
            bool valid = texRid.IsValid && RenderingServer.TextureGetRdTexture(texRid).IsValid;
            bool accepted = _ridRefresh.CompleteOnRenderThread(generation, texRid, capturedSize, valid, out _);
            if (accepted)
            {
                lock (Gate)
                {
                    _publishedTex[viewIndex] = texRid;
                    _publishedSize[viewIndex] = capturedSize;
                    ++_publishedGen[viewIndex];
                }
            }
        }));
    }

    /// <summary>
    /// Render thread: <paramref name="view"/>'s published texture is no longer a device texture.
    /// Invalidate the published publication generation so the next publish refreshes on the main thread
    /// without mutating render-thread cache fields from another thread.
    /// </summary>
    public static void MarkStale(int view)
    {
        if (view is < 0 or >= Views) return;
        lock (Gate)
        {
            _stale[view] = true;
            _publishedTex[view] = default;
            _publishedActive[view] = false;
            ++_publishedGen[view];
        }
    }

    private void OnHostSizeChanged() => _sizeDirty = true;

    private void BindHostSizeSignal()
    {
        if (ReferenceEquals(_boundSizeHost, _host))
        {
            return;
        }

        if (_boundSizeHost is not null && GodotObject.IsInstanceValid(_boundSizeHost))
        {
            _boundSizeHost.SizeChanged -= OnHostSizeChanged;
        }

        _boundSizeHost = _host;
        if (_boundSizeHost is not null && GodotObject.IsInstanceValid(_boundSizeHost))
        {
            _boundSizeHost.SizeChanged += OnHostSizeChanged;
        }

        _sizeDirty = true;
    }

    public override void _ExitTree()
    {
        if (_boundSizeHost is not null && GodotObject.IsInstanceValid(_boundSizeHost))
        {
            _boundSizeHost.SizeChanged -= OnHostSizeChanged;
        }
        _boundSizeHost = null;

        if (_current == this)
        {
            _current = null;
        }

        if (_view == 0)
        {
            Refii.Core.Engine_Views.ViewsChanged -= FollowViews;
        }

        lock (Gate)
        {
            _publishedTex[_view] = default;
            _publishedSize[_view] = default;
            _publishedActive[_view] = false;
            ++_publishedGen[_view];
        }
    }

    /// <summary>Half the host, truncated, which is the size the guest allocates:
    /// `qword_834A5FE8 / 2` in both axes at 0x82a6a214 and 0x82a6a220. The bleed is counted in
    /// texels of THIS buffer, so its size is part of the contract rather than a quality dial.</summary>
    private void Resize()
    {
        if (!HostAlive) return;
        BindHostSizeSignal();
        float scale3D = _host!.Scaling3DScale > 0f ? _host.Scaling3DScale : 1f;
        if (!_sizeDirty && Mathf.IsEqualApprox(scale3D, _lastScale3D))
        {
            return;
        }

        _sizeDirty = false;
        _lastScale3D = scale3D;
        Vector2 v = _host.GetVisibleRect().Size;
        var size = new Vector2I(
            Math.Max((int)(v.X * scale3D) / 2, 1),
            Math.Max((int)(v.Y * scale3D) / 2, 1));
        if (size == _size) return;
        _size = size;
        _widthPollCountdown = 0;
        _viewport.Size = size;
        _ridRefresh.InvalidateForResize(size);
        lock (Gate)
        {
            _publishedTex[_view] = default;
            _publishedSize[_view] = size;
            _publishedActive[_view] = false;
            ++_publishedGen[_view];
        }
        QueueViewportRidRefresh();
    }

    public override void _Process(double delta)
    {
        using var _framePhase = Refii.Core.Engine_FramePhases.Measure("entityhighlightlayer");
        if (!HostAlive) return;
        Resize();
        Camera3D? main = _host!.GetCamera3D();
        if (main is null)
        {
            return;
        }

        if ((main.CullMask & LayerMask) != 0) main.CullMask &= ~LayerMask;

        // Active while any slot has a target, not while the walk last touched one: the walk
        // need not run every frame, and a highlight lasts until the guest clears it.
        Array.Clear(_targets, 0, Slots);
        bool hasSkinnedTarget = false;
        bool active = _enabled && (Refii.Lighting.Engine_PostFxRoute.LayersReachScreen || FallbackComposites) &&
            Gather(_view, main, main.GlobalPosition, _targets, out hasSkinnedTarget);
        if (!active)
        {
            _wasActive = false;
            _warmFrames = 0;
            if (_viewport.RenderTargetUpdateMode != SubViewport.UpdateMode.Disabled)
            {
                _viewport.RenderTargetUpdateMode = SubViewport.UpdateMode.Disabled;
            }
        }
        else
        {
            Vector2I currentSize = _viewport.Size;
            bool targetsChanged = !_wasActive || TargetsDiffer(_targets, _lastRenderedTargets);
            if (targetsChanged)
            {
                _warmFrames = 2;
            }

            bool dirty = _warmFrames > 0 ||
                targetsChanged ||
                (hasSkinnedTarget && Refii.Core.Engine_GuestFrame.Changed) ||
                currentSize != _lastRenderedSize ||
                !_lastRenderedTransform.IsEqualApprox(main.GlobalTransform) ||
                System.MathF.Abs(_lastRenderedFov - main.Fov) > 1e-4f;
            if (dirty)
            {
                _viewport.RenderTargetUpdateMode = SubViewport.UpdateMode.Once;
                _lastRenderedTransform = main.GlobalTransform;
                _lastRenderedFov = main.Fov;
                _lastRenderedSize = currentSize;
                System.Array.Copy(_targets, _lastRenderedTargets, Slots);
                _wasActive = true;
                if (_warmFrames > 0)
                {
                    --_warmFrames;
                }
            }
            else if (_viewport.RenderTargetUpdateMode == SubViewport.UpdateMode.Always)
            {
                _viewport.RenderTargetUpdateMode = SubViewport.UpdateMode.Disabled;
            }
        }

        // The stated width, read here because this is the main thread; the post chain runs on
        // the render thread and must not reach into the guest. Once read, refresh periodically or
        // on viewport resize to avoid P/Invoking every highlighted frame.
        if (active)
        {
            if (WidthTexels <= 0 || _widthPollCountdown <= 0)
            {
                int texels = Refii.Core.Engine_TitleGame.Active.HighlightWidthTexels;
                if (texels > 0)
                {
                    WidthTexels = texels;
                }
                _widthPollCountdown = WidthPollIntervalFrames;
            }
            else
            {
                --_widthPollCountdown;
            }
        }

        float scale = WidthScale(WidthTexels > 0 ? WidthTexels : 1);

        bool stale;
        lock (Gate)
        {
            stale = _stale[_view];
            _stale[_view] = false;
        }
        if (stale)
        {
            _ridRefresh.MarkStale();
        }

        // Always drain and refresh the viewport RID unconditionally (even when active == false)
        // so an inactive frame cannot strand _usable or _publishedTex after Resize/MarkStale.
        bool ready = _ridRefresh.DrainOnMainThread(
            _viewport.Size, out Rid readyRid, out Vector2I readySize, out bool refreshed, out bool needsRefresh);
        if (needsRefresh)
        {
            QueueViewportRidRefresh();
        }

        if (active)
        {
            _camera.GlobalTransform = main.GlobalTransform;
            _camera.Projection = main.Projection;
            _camera.Fov = main.Fov;
            _camera.Size = main.Size;
            _camera.Near = main.Near;
            _camera.Far = main.Far;
            _camera.KeepAspect = main.KeepAspect;
            _camera.HOffset = main.HOffset;
            _camera.VOffset = main.VOffset;
        }

        lock (Gate)
        {
            _publishedTex[_view] = ready ? readyRid : default;
            _publishedSize[_view] = ready ? readySize : _size;
            _publishedScale[_view] = scale;
            System.Array.Copy(_targets, _published[_view], Slots);
            _publishedActive[_view] = active && ready;
            if (refreshed)
            {
                ++_publishedGen[_view];
            }
        }

        Engine_MobileHighlight.Follow(this, _viewport, main, _targets, active, scale, _view == 1);
    }

    private static bool TargetsDiffer(Target[] a, Target[] b)
    {
        for (int i = 0; i < Slots; ++i)
        {
            if (a[i] != b[i])
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// `g_OutlineScaleFactor`, the gain both bleed passes apply, from the stated width.
    /// </summary>
    /// <remarks>
    /// 0x82197c08..0x82197c90: `n = min(width, 16)`, `t = (1 - n/16) * 7`, then
    /// `kernel[7] / lerp(kernel[trunc t], kernel[trunc t + 1], frac t)` over the unnormalised
    /// kernel `1 / exp((i - 7)^2 / 49)` — the normalisation cancels in the ratio. Width 4 gives
    /// 1.068, width 16 gives e.
    /// </remarks>
    public static float WidthScale(int width)
    {
        float n = Math.Min(width, 16);
        float t = (1f - n * 0.0625f) * 7f;
        int i = (int)t;
        float frac = t - i;
        float a = Kernel(i);
        float lerp = a + (Kernel(i + 1) - a) * frac;
        return 1f / lerp;
    }

    private static float Kernel(int i) => 1f / MathF.Exp((i - 7) * (i - 7) / 49f);

    private static float Quantise(float v) => MathF.Round(Math.Clamp(v, 0f, 1f) * 255f) / 255f;

    /// <summary>Each lit slot's colour, alpha and world box, for this frame's camera. False
    /// when no slot is lit or visible inside the camera frustum. Split, a view gathers only its own
    /// player's targets (<see cref="Engine_EntityHighlight.DrawnInView"/>).</summary>
    private static bool Gather(int view, Camera3D? cam, Vector3 camera, Target[] targets, out bool hasSkinnedTarget)
    {
        bool any = false;
        bool split = Refii.Core.Engine_Views.Split;
        hasSkinnedTarget = false;
        Transform3D invView = cam is not null ? cam.GlobalTransform.AffineInverse() : Transform3D.Identity;
        Projection proj = cam is not null ? cam.GetCameraProjection() : default;
        float near = cam?.Near ?? 0f;
        float far = cam?.Far ?? 0f;

        Engine_EntityHighlight.CopyActive(ActiveScratch);
        for (int i = 0; i < ActiveScratch.Count; ++i)
        {
            Engine_EntityHighlight.Lit lit = ActiveScratch[i];
            if (lit.Slot < 1 || lit.Slot > Slots ||
                split && lit.Entity != 0u &&
                !Engine_EntityHighlight.DrawnInView(view, split, Refii.Core.Engine_TitleGame.Active.TargetedBy(lit.Entity)) ||
                !TryBounds(lit.Node, out Aabb box, out bool skinned) ||
                (cam is not null && !IsBoxVisibleInFrustum(invView, proj, near, far, box)))
            {
                continue;
            }

            hasSkinnedTarget |= skinned;
            uint w = lit.Word;
            float alpha = MathF.Max(1f - AlphaPerUnit * lit.Node.GlobalPosition.DistanceTo(camera), AlphaFloor);
            var colour = new Vector4(
                ((w >> 8) & 0xFF) / 255f,
                ((w >> 16) & 0xFF) / 255f,
                (w >> 24) / 255f,
                Quantise(alpha));
            targets[lit.Slot - 1] = new Target(true, colour, box.Position, box.End);
            any = true;
        }

        return any;
    }

    private static bool IsBoxVisibleInFrustum(
        in Transform3D invView, in Projection proj, float near, float far, Aabb box)
    {
        Aabb grown = Engine_EntityHighlight.GrowHighlightBounds(box);
        Vector3 min = grown.Position;
        Vector3 max = grown.End;

        int outLeft = 0, outRight = 0, outBottom = 0, outTop = 0, outNear = 0, outFar = 0;
        for (int c = 0; c < 8; c++)
        {
            var corner = new Vector3(
                (c & 1) != 0 ? max.X : min.X,
                (c & 2) != 0 ? max.Y : min.Y,
                (c & 4) != 0 ? max.Z : min.Z);
            Vector3 v = invView * corner;
            float depth = -v.Z;
            Vector4 clip = proj * new Vector4(v.X, v.Y, v.Z, 1f);
            if (clip.X + clip.W < 0f) outLeft++;
            if (clip.W - clip.X < 0f) outRight++;
            if (clip.Y + clip.W < 0f) outBottom++;
            if (clip.W - clip.Y < 0f) outTop++;
            if (depth < near) outNear++;
            if (depth > far) outFar++;
        }

        return outLeft < 8 && outRight < 8 && outBottom < 8 && outTop < 8 && outNear < 8 && outFar < 8;
    }

    private const int WidthPollIntervalFrames = 30;
    private int _widthPollCountdown;
    private static readonly System.Collections.Generic.List<Engine_EntityHighlight.Lit> ActiveScratch = new(Slots);

    /// <summary>
    /// The world box of every visible body mesh under <paramref name="node"/> — the host's
    /// equivalent of the owner box `sub_82A69D40` projects (owner+80 min, +96 max).
    /// </summary>
    private static bool TryBounds(Node3D node, out Aabb box, out bool hasSkinned)
    {
        box = default;
        bool any = false;
        hasSkinned = false;
        System.Collections.Generic.Stack<Node> stack = BoundsStack;
        stack.Clear();
        stack.Push(node);
        while (stack.Count > 0)
        {
            Node n = stack.Pop();
            if (n is MeshInstance3D mesh && mesh.Mesh is not null && mesh.IsVisibleInTree() &&
                mesh.CastShadow != GeometryInstance3D.ShadowCastingSetting.ShadowsOnly &&
                (mesh.Layers & LayerMask) == 0)
            {
                if (mesh.Skin is not null || !mesh.Skeleton.IsEmpty)
                {
                    hasSkinned = true;
                }
                Mesh meshRes = mesh.Mesh;
                ulong meshId = meshRes.GetInstanceId();
                if (!MeshBoundsCache.TryGetValue(meshId, out Aabb localAabb))
                {
                    localAabb = meshRes.GetAabb();
                    MeshBoundsCache[meshId] = localAabb;
                }
                Aabb world = mesh.GlobalTransform * localAabb;
                box = any ? box.Merge(world) : world;
                any = true;
            }

            // By index: GetChildren builds a Godot array, per node, per lit entity, per frame.
            int children = n.GetChildCount();
            for (int i = 0; i < children; i++)
            {
                stack.Push(n.GetChild(i));
            }
        }

        if (any)
        {
            box = Engine_EntityHighlight.GrowHighlightBounds(box);
        }

        return any;
    }

    /// <summary>The walk's stack, kept: the layer runs on the main thread only.</summary>
    private static readonly System.Collections.Generic.Stack<Node> BoundsStack = new();
    private static readonly System.Collections.Generic.Dictionary<ulong, Aabb> MeshBoundsCache = new();

    public static void ClearRegionCaches() => MeshBoundsCache.Clear();
}
