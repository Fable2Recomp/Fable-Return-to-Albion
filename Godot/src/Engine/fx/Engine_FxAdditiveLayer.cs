using System;
using Godot;

namespace Refii.Fx;

/// <summary>
/// The guest's ADDITIVE EFFECTS surface, <c>off_8331AA14</c>: every ONE/ONE particle draws
/// into this half-res layer instead of the scene, and the layer joins the scene once, clamped
/// to [0,1] per channel, before the bloom extract and the tonemap.
/// </summary>
/// <remarks>
/// The guest's particle submit (<c>sub_822749E0</c>, 0x82274b88) routes a material whose
/// SrcBlend and DestBlend are both ONE to registry bucket 5; <c>Render_ResolveGlobalTargetPass</c>
/// (0x822C4290) binds the surface <c>sub_8227A440</c> allocated at half size in format code 2 —
/// D3DFMT_A8R8G8B8, UNORM — clears it to (0,0,0,0) each frame and drains the bucket into it
/// with ZEnable on and ZWrite off. The UNORM target saturates, so stacked quads cap at 1.0
/// rather than accumulating. Everything else (mix, SRCALPHA:ONE, the displacement pass) draws
/// into the FP16 scene.
///
/// Native shape, the same as <see cref="Engine_FxDisplacement"/>: a SubViewport sharing the
/// world, a camera that copies the main camera each frame, a render layer only this viewport's
/// camera sees, and the scene depth from <see cref="Engine_FxDepthCaptureEffect"/> for the
/// z-test. The post-FX chain reads the viewport's texture on the render thread
/// (<see cref="TrySnapshot"/>) and adds it into the colour buffer with
/// <c>fable_postfx_addlayer.glsl</c>. Without the post chain the layer would never reach the
/// screen, so <see cref="Present"/> is false then and FableFx draws ONE/ONE particles into
/// the scene. That includes a chain that is attached and enabled but refuses the colour layer,
/// as it always does on the Mobile renderer without MSAA (<see cref="Refii.Lighting.Engine_PostFxRoute"/>);
/// the viewport then stays Disabled.
///
/// ONE INSTANCE PER VIEW (<see cref="Refii.Core.Engine_Views"/>). View 0 mirrors the window's
/// camera, or player one's view while the screen is split; view 1 exists only while split and
/// mirrors player two's. Both draw the one layer world — the FX instances live in view 0's
/// scenario — each through its own camera at half its own view's size, and each view's post
/// chain reads its own texture (<see cref="TrySnapshot(int, out Rid)"/>).
/// </remarks>
public partial class Engine_FxAdditiveLayer : Node
{
    public const int Layer = 21;
    public const uint LayerMask = 1u << (Layer - 1);

    /// <summary>The scalar the layer joins the scene with (`fx_additive_gain`). 1.0: the layer
    /// is radiance, like a mix-blended particle in the scene; see the addlayer shader.</summary>
    public static float Gain = 1f;

    public const string GainSettingKey = "fx_additive_gain";

    /// <summary>Views a layer can be drawn for: the window or player one's, and player two's.</summary>
    public const int Views = 2;

    private static readonly object Gate = new();
    private static Engine_FxAdditiveLayer? _current;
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
    private static readonly bool[] _renderingThisFrame = new bool[Views];
    private static ulong _activeFrame;
    private static ulong _dirtyFrame;

    private SubViewport _viewport = null!;
    private Camera3D _camera = null!;
    private Viewport? _host;

    /// <summary>The viewport Ensure was called from; view 0's host whenever the screen is whole.</summary>
    private Viewport? _windowHost;

    /// <summary>Which view this instance draws for.</summary>
    private int _view;

    /// <summary>View 1's layer world: view 0's, so both views draw the same instances.</summary>
    private World3D? _world;

    /// <summary>View 1's instance while the screen is split; held by view 0's.</summary>
    private Engine_FxAdditiveLayer? _second;
    private Vector2I _size;
    private Viewport? _sizedHost;
    private bool _sizeDirty = true;
    private float _lastScale3D = -1f;
    private bool _enabled = true;
    private bool _wasActive;
    private int _warmFrames;
    private bool _needsClearFrame;
    private Vector2I _lastRenderedSize;
    private Transform3D _lastCamTransform;
    private bool _hasLastCam;
    private Camera3D.ProjectionType _lastCamProjection = (Camera3D.ProjectionType)(-1);
    private float _lastCamFov = float.NaN;
    private float _lastCamSize = float.NaN;
    private float _lastCamNear = float.NaN;
    private float _lastCamFar = float.NaN;
    private Camera3D.KeepAspectEnum _lastCamKeepAspect = (Camera3D.KeepAspectEnum)(-1);
    private float _lastCamHOffset = float.NaN;
    private float _lastCamVOffset = float.NaN;

    /// <summary>Whether the viewport's texture resolved to a render-device texture the post
    /// chain can sample; without it nothing routed here would ever reach the screen.</summary>
    private bool _usable;

    private bool HostAlive => _host is not null && GodotObject.IsInstanceValid(_host);

    public static Engine_FxAdditiveLayer? Current => _current;

    /// <summary>The layer world's scenario for its instances; invalid until the layer is up.</summary>
    public static Rid Scenario =>
        _current is not null && GodotObject.IsInstanceValid(_current) && _current._viewport is not null
            ? _current._viewport.World3D.Scenario
            : default;

    /// <summary>Whether the viewport texture resolved for the post chain.</summary>
    public bool Usable => _usable;

    public Vector2I Size => _size;

    /// <summary>
    /// The layer's pixels as an image (main thread; a GPU readback), for the debug channel —
    /// mean and peak tell whether the particles reach the layer at the values expected.
    /// </summary>
    public Image? Capture() => _viewport?.GetTexture()?.GetImage();

    /// <summary>Whether ONE/ONE particles should be drawn on the layer this frame: the layer is up
    /// and the post chain both runs and can reach the colour layer to add it in.</summary>
    public static bool Present =>
        !Refii.Models.Engine_ShaderVariant.UltraLow &&
        _current is not null && GodotObject.IsInstanceValid(_current) && _current.IsInsideTree() &&
        _current._enabled && _current._usable && Refii.Lighting.Engine_PostFxParams.Enabled &&
        Refii.Lighting.Engine_PostFxRoute.LayersReachScreen &&
        RenderingServer.GetRenderingDevice() is not null;

    /// <summary>Called by a system that put ONE/ONE geometry on the layer this frame.</summary>
    public static void NotifyActive() => _activeFrame = Engine.GetProcessFrames();

    /// <summary>Called when additive FX geometry stepped, emitted, rebased, or cleared this frame.</summary>
    public static void NotifyDirty() => _dirtyFrame = Engine.GetProcessFrames();

    /// <summary>Whether <paramref name="view"/>'s additive FX SubViewport is actively re-rendering this frame.</summary>
    public static bool IsViewRenderingThisFrame(int view) =>
        (uint)view < Views && System.Threading.Volatile.Read(ref _renderingThisFrame[view]);

    /// <summary>Whether <paramref name="view"/>'s additive FX layer is actively rendering this frame.</summary>
    public static bool IsViewActive(int view)
    {
        if (view is < 0 or >= Views) return false;
        lock (Gate)
        {
            return _publishedActive[view] &&
                   _publishedTex[view].IsValid &&
                   _publishedSize[view].X > 0 &&
                   _publishedSize[view].Y > 0;
        }
    }

    /// <summary>
    /// The layer texture for the post chain, valid only when something was drawn on it this
    /// frame. Render-thread safe: plain values under a lock.
    /// </summary>
    public static bool TrySnapshot(out Rid layer) => TrySnapshot(0, null, out layer);

    /// <summary>
    /// <paramref name="view"/>'s layer texture for that view's post chain: 0 the window or player
    /// one's view, 1 player two's. Render-thread safe.
    /// </summary>
    public static bool TrySnapshot(int view, out Rid layer) => TrySnapshot(view, null, out layer);

    /// <summary>
    /// <paramref name="view"/>'s layer texture for that view's post chain, validating cached
    /// device texture lifetimes against <paramref name="rd"/> and publication generations.
    /// </summary>
    public static bool TrySnapshot(int view, RenderingDevice? rd, out Rid layer)
    {
        Rid texRid;
        Vector2I size;
        ulong gen;
        lock (Gate)
        {
            if (view < 0 || view >= Views || !_publishedActive[view])
            {
                layer = default;
                return false;
            }

            texRid = _publishedTex[view];
            size = _publishedSize[view];
            gen = _publishedGen[view];
            if (!texRid.IsValid || size.X <= 0 || size.Y <= 0)
            {
                layer = default;
                return false;
            }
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
        return layer.IsValid;
    }

    public void SetEnabled(bool on)
    {
        _enabled = on;
        _wasActive = false;
        _needsClearFrame = !on;
        if (_viewport is not null && !on && _viewport.RenderTargetUpdateMode != SubViewport.UpdateMode.Disabled)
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
        var node = new Engine_FxAdditiveLayer { Name = "FxAdditiveLayer", _host = host, _windowHost = host };
        _current = node;
        tree.Root.CallDeferred(Node.MethodName.AddChild, node);
    }

    public override void _Ready()
    {
        _host ??= GetViewport();
        _windowHost ??= _host;
        // Opaque black, not transparent: only colour is read (the guest clears to (0,0,0,0) and
        // adds into it), and blend_add never writes alpha, so a transparent viewport would only
        // bring in Godot's alpha handling of the 3D-to-texture copy.
        _viewport = new SubViewport
        {
            Name = "AdditiveViewport",
            TransparentBg = false,
            RenderTargetUpdateMode = SubViewport.UpdateMode.Disabled,
            RenderTargetClearMode = SubViewport.ClearMode.Always,
            Msaa3D = Viewport.Msaa.Disabled,
            UseDebanding = false,
            UseHdr2D = true,
            PositionalShadowAtlasSize = 0,
            // ITS OWN WORLD. The layer's surfaces are rendering-server instances in this world
            // (Engine_FxLayerInstance), so the main scene's index never holds them and this
            // viewport culls only them; the scene depth arrives through the depth-capture global.
            // View 1 draws view 0's world.
            World3D = _world ?? new World3D(),
        };
        if (_view == 0)
        {
            Gain = Math.Clamp(
                Refii.Core.Engine_RefiiConfig.Float(Refii.Core.Engine_RefiiConfig.Read(out _), GainSettingKey, 1f),
                0f, 64f);
        }

        var env = new Godot.Environment
        {
            BackgroundMode = Godot.Environment.BGMode.Color,
            BackgroundColor = new Color(0f, 0f, 0f, 1f),
            TonemapMode = Godot.Environment.ToneMapper.Linear,
            TonemapExposure = 1f,
            AmbientLightSource = Godot.Environment.AmbientSource.Disabled,
            GlowEnabled = false,
        };
        _camera = new Camera3D { Name = "AdditiveCamera", CullMask = LayerMask | (_view == 1 ? Refii.Models.Engine_ClassicViews.SecondViewLayer : 0u), Environment = env };
        _viewport.AddChild(_camera);
        AddChild(_viewport);
        _camera.Current = true;

        // After the systems have emitted (default priority under GameFx) and before the
        // displacement pass at 1000: the published texture must be this frame's.
        ProcessPriority = 900;
        BindHostSizeSignal();
        Resize();
        _usable = RenderingServer.GetRenderingDevice() is not null;
        if (!_usable)
        {
            GD.Print("[fx] additive layer: the viewport texture has no render-device texture; ONE/ONE particles stay in the scene");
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
            BindHostSizeSignal();
            if (_second is null || !GodotObject.IsInstanceValid(_second))
            {
                _second = new Engine_FxAdditiveLayer
                {
                    Name = "FxAdditiveLayerSecondView",
                    _view = 1,
                    _host = second,
                    _world = _viewport.World3D,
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
        BindHostSizeSignal();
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
    /// The viewport's render target can be recreated at an unchanged size, which frees the
    /// texture the size-keyed cache still holds; the next publish asks again.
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

    private readonly Refii.Core.Engine_ViewportRidRefresh<Rid> _ridRefresh = new(static r => r.IsValid);
    public override void _ExitTree()
    {
        if (_current == this)
        {
            _current = null;
        }

        if (_view == 0)
        {
            Refii.Core.Engine_Views.ViewsChanged -= FollowViews;
        }

        if (_sizedHost is not null && GodotObject.IsInstanceValid(_sizedHost))
        {
            _sizedHost.SizeChanged -= OnHostSizeChanged;
        }
        _sizedHost = null;

        lock (Gate)
        {
            _publishedTex[_view] = default;
            _publishedSize[_view] = default;
            _publishedActive[_view] = false;
            ++_publishedGen[_view];
        }
    }

    private void OnHostSizeChanged() => _sizeDirty = true;

    private void BindHostSizeSignal()
    {
        if (ReferenceEquals(_sizedHost, _host))
        {
            return;
        }

        if (_sizedHost is not null && GodotObject.IsInstanceValid(_sizedHost))
        {
            _sizedHost.SizeChanged -= OnHostSizeChanged;
        }

        _sizedHost = HostAlive ? _host : null;
        if (_sizedHost is not null)
        {
            _sizedHost.SizeChanged += OnHostSizeChanged;
        }

        _sizeDirty = true;
    }

    private void Resize()
    {
        if (!HostAlive) return;
        BindHostSizeSignal();
        float scale3D = _host!.Scaling3DScale > 0f ? _host.Scaling3DScale : 1f;
        if (!_sizeDirty && scale3D == _lastScale3D && _size != Vector2I.Zero)
        {
            return;
        }

        _sizeDirty = false;
        _lastScale3D = scale3D;
        Vector2 v = _host.GetVisibleRect().Size;
        var size = new Vector2I(
            Math.Max((int)MathF.Ceiling(v.X * scale3D * 0.5f), 1),
            Math.Max((int)MathF.Ceiling(v.Y * scale3D * 0.5f), 1));
        if (size == _size) return;
        _size = size;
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
        using var _framePhase = Refii.Core.Engine_FramePhases.Measure("fxadditivelayer");
        if (!HostAlive) return;
        Resize();
        Camera3D? main = _host!.GetCamera3D();
        if (main is null)
        {
            return;
        }

        if ((main.CullMask & LayerMask) != 0) main.CullMask &= ~LayerMask;

        // Nothing routes here while the chain cannot composite the layer, but a particle notified
        // on the frame the route closed must not keep it rendering.
        ulong frame = Engine.GetProcessFrames();
        bool active = _enabled && Refii.Lighting.Engine_PostFxRoute.LayersReachScreen &&
            frame - _activeFrame <= 1;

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

        bool renderThisFrame = false;
        if (active)
        {
            if (!_wasActive)
            {
                _warmFrames = 2;
                _wasActive = true;
            }

            Transform3D camTransform = main.GlobalTransform;
            Camera3D.ProjectionType camProj = main.Projection;
            float camFov = main.Fov;
            Engine_FxDepthCaptureEffect.PublishPrevViewForDepth(_view, camTransform, camFov, frame);
            float camSize = main.Size;
            float camNear = main.Near;
            float camFar = main.Far;
            Camera3D.KeepAspectEnum camKeepAspect = main.KeepAspect;
            float camHOffset = main.HOffset;
            float camVOffset = main.VOffset;

            bool camChanged = !_hasLastCam ||
                !_lastCamTransform.IsEqualApprox(camTransform) ||
                _lastCamProjection != camProj ||
                MathF.Abs(_lastCamFov - camFov) > 1e-4f ||
                MathF.Abs(_lastCamSize - camSize) > 1e-4f ||
                MathF.Abs(_lastCamNear - camNear) > 1e-4f ||
                MathF.Abs(_lastCamFar - camFar) > 1e-4f ||
                _lastCamKeepAspect != camKeepAspect ||
                MathF.Abs(_lastCamHOffset - camHOffset) > 1e-5f ||
                MathF.Abs(_lastCamVOffset - camVOffset) > 1e-5f;

            Vector2I currentSize = _viewport.Size;
            bool dirty = _warmFrames > 0 ||
                refreshed ||
                stale ||
                currentSize != _lastRenderedSize ||
                (frame - _dirtyFrame <= 1) ||
                camChanged;

            if (camChanged)
            {
                if (!_hasLastCam || !_lastCamTransform.IsEqualApprox(camTransform)) _camera.GlobalTransform = camTransform;
                if (_lastCamProjection != camProj) _camera.Projection = camProj;
                if (MathF.Abs(_lastCamFov - camFov) > 1e-4f || float.IsNaN(_lastCamFov)) _camera.Fov = camFov;
                if (MathF.Abs(_lastCamSize - camSize) > 1e-4f || float.IsNaN(_lastCamSize)) _camera.Size = camSize;
                if (MathF.Abs(_lastCamNear - camNear) > 1e-4f || float.IsNaN(_lastCamNear)) _camera.Near = camNear;
                if (MathF.Abs(_lastCamFar - camFar) > 1e-4f || float.IsNaN(_lastCamFar)) _camera.Far = camFar;
                if (_lastCamKeepAspect != camKeepAspect) _camera.KeepAspect = camKeepAspect;
                if (MathF.Abs(_lastCamHOffset - camHOffset) > 1e-5f || float.IsNaN(_lastCamHOffset)) _camera.HOffset = camHOffset;
                if (MathF.Abs(_lastCamVOffset - camVOffset) > 1e-5f || float.IsNaN(_lastCamVOffset)) _camera.VOffset = camVOffset;

                _lastCamTransform = camTransform;
                _lastCamProjection = camProj;
                _lastCamFov = camFov;
                _lastCamSize = camSize;
                _lastCamNear = camNear;
                _lastCamFar = camFar;
                _lastCamKeepAspect = camKeepAspect;
                _lastCamHOffset = camHOffset;
                _lastCamVOffset = camVOffset;
                _hasLastCam = true;
            }

            if (dirty)
            {
                _viewport.RenderTargetUpdateMode = SubViewport.UpdateMode.Once;
                _lastRenderedSize = currentSize;
                if (_warmFrames > 0) --_warmFrames;
                renderThisFrame = true;
            }
            else if (_viewport.RenderTargetUpdateMode != SubViewport.UpdateMode.Disabled)
            {
                _viewport.RenderTargetUpdateMode = SubViewport.UpdateMode.Disabled;
            }
            _needsClearFrame = true;
        }
        else
        {
            _wasActive = false;
            _warmFrames = 0;
            if (_needsClearFrame)
            {
                _viewport.RenderTargetUpdateMode = SubViewport.UpdateMode.Once;
                _needsClearFrame = false;
                renderThisFrame = true;
            }
            else if (_viewport.RenderTargetUpdateMode != SubViewport.UpdateMode.Disabled)
            {
                _viewport.RenderTargetUpdateMode = SubViewport.UpdateMode.Disabled;
            }
        }

        if ((uint)_view < Views)
        {
            System.Threading.Volatile.Write(ref _renderingThisFrame[_view], renderThisFrame);
        }

        lock (Gate)
        {
            _publishedTex[_view] = ready ? readyRid : default;
            _publishedSize[_view] = ready ? readySize : _size;
            _publishedActive[_view] = active && ready;
            if (refreshed)
            {
                ++_publishedGen[_view];
            }
        }
    }
}
