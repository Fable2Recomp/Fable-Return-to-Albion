using System;
using System.Collections.Generic;
using Godot;
using Refii.Level;

namespace Refii.Lighting;

[Tool]
public partial class Engine_PostFxSunSources : Node
{
    public const string NodeName = "PostFxSunSources";
    public const int DiscMode = 1;

    public struct Source
    {
        /// <summary>
        /// RenderingServer texture RID (<c>Texture2D.GetRid()</c>), resolved to a low-level
        /// <see cref="RenderingDevice"/> texture RID lazily on the render thread inside
        /// <see cref="Engine_PostFxEffect"/> so the main thread never stalls on
        /// <c>RenderingServer.TextureGetRdTexture</c> during level loads.
        /// </summary>
        public Rid TextureRid;
        public Vector3 Colour;
        public Vector2 Half;
        public float Distance;
        public int Mode;
        public bool Active;
        public float Visibility;
    }

    public struct Sources
    {
        public Vector3 SunDirection;
        public Source Disc;
    }

    private static readonly object Gate = new();
    private static Engine_PostFxSunSources? _current;
    private static Sources _published = new() { SunDirection = Vector3.Up };

    private static readonly AtmosphereState _frameAtmosphere = new();

    public static void Snapshot(out Sources sources)
    {
        lock (Gate)
        {
            sources = _published;
        }
    }

    public static void Ensure(Node context)
    {
        if (RenderingServer.GetRenderingDevice() is null)
        {
            return;
        }

        if (_current is not null && GodotObject.IsInstanceValid(_current))
        {
            return;
        }

        SceneTree? tree = context.GetTree();
        if (tree is null)
        {
            return;
        }

        var node = new Engine_PostFxSunSources { Name = NodeName };
        _current = node;
        tree.Root.CallDeferred(Node.MethodName.AddChild, node);
    }

    private SkyTheme? _lastSky;
    private SkyFrame? _lastFrame;

    // With the references: the sky node rewrites a kept theme and frame in place (SkyTheme.Revision).
    private int _lastSkyRevision;
    private int _lastFrameRevision;
    private Vector3 _sunDirection = Vector3.Up;
    private Source _disc;
    private bool _discEnabled;
    private bool? _lastPublishedActive;
    private float _lastPublishedVisibility = 1f;
    private readonly Dictionary<uint, Texture2D?> _textures = new();
    private readonly HashSet<uint> _reported = new();

    public override void _ExitTree()
    {
        if (_current == this)
        {
            _current = null;
        }

        lock (Gate)
        {
            _published = new Sources { SunDirection = Vector3.Up };
        }
    }

    public override void _Process(double delta)
    {
        using var _framePhase = Refii.Core.Engine_FramePhases.Measure("postfxsunsources");
        if (Engine_PostFxUnseen.Now) return; // no chain to draw them: the textures stay unloaded
        SkyTheme? sky = Engine_PostFxParams.Sky;
        SkyFrame? frame = Engine_PostFxParams.Frame;
        bool dirty = false;
        if (sky is not null && frame is not null)
        {
            bool skyChanged = !ReferenceEquals(sky, _lastSky) || sky.Revision != _lastSkyRevision;
            bool changed = skyChanged ||
                !ReferenceEquals(frame, _lastFrame) || frame.Revision != _lastFrameRevision;
            bool pending = _attempts < TextureAttempts && Refii.Core.Engine_GuestFrame.HalfRate &&
                (sky.HasSunDiscTexture && !_disc.TextureRid.IsValid);

            if (skyChanged)
            {
                _attempts = 0;
            }
            else if (pending)
            {
                _attempts++;
            }

            if (changed || pending)
            {
                Apply(sky, frame);
                _lastSky = sky;
                _lastFrame = frame;
                _lastSkyRevision = sky.Revision;
                _lastFrameRevision = frame.Revision;
                dirty = true;
            }
        }

        bool active = Engine_PostFxParams.Enabled && _discEnabled && Engine_PostFxParams.Bloom;
        float visibility = Engine_DynamicSunOcclusion.SunVisibility;
        if (!dirty && _lastPublishedActive == active && visibility == _lastPublishedVisibility)
        {
            return;
        }
        _lastPublishedActive = active;
        _lastPublishedVisibility = visibility;

        Source disc = _disc;
        disc.Active = active;
        disc.Visibility = visibility;

        lock (Gate)
        {
            _published = new Sources { SunDirection = _sunDirection, Disc = disc };
        }
    }

    private const int TextureAttempts = 60;

    private int _attempts;

    private void Apply(SkyTheme sky, SkyFrame frame)
    {
        float[] element = Engine_CelestialElements.ElementParams(sky);
        // Reused: thirteen arrays behind that class, and this runs every frame.
        AtmosphereState state = _frameAtmosphere;
        Engine_SkyAtmosphere.Compute(Engine_SkyAtmosphere.FromFrameScratch(frame, sky), state);
        float[] tint = state.SunElementColour;

        Vector3 sun = Refii.Level.Engine_SkyFrame.ToGodot(frame.SunDirection);
        _sunDirection = sun.LengthSquared() > 1e-12f ? sun.Normalized() : Vector3.Up;
        bool sunActive = frame.SkyParams[0] >= Engine_CelestialElements.IntensityGate;

        // Note: `Sources.Beams` is unused by the modern post-fx pipeline (classic sky draws beams via
        // `Engine_ClassicSkyLayers`), so we only decode and publish the sun disc texture here.
        Rid discTextureRid = sky.HasSunDiscTexture ? LoadTextureRid(sky.SunDiscTextureHash) : default;
        float discR = element[8] * element[7] * tint[0];
        float discG = element[9] * element[7] * tint[1];
        float discB = element[10] * element[7] * tint[2];
        _discEnabled = discTextureRid.IsValid && sunActive &&
            element[7] >= Engine_CelestialElements.IntensityGate &&
            (discR + discG + discB) > 1e-5f;
        _disc = new Source
        {
            TextureRid = discTextureRid,
            Colour = new Vector3(discR, discG, discB),
            Half = new Vector2(
                element[6] * Engine_CelestialElements.SunDiscSizeScale,
                element[6] * Engine_CelestialElements.SunDiscSizeScale),
            Distance = Engine_CelestialElements.SunDiscDistance,
            Mode = DiscMode,
        };
    }

    private readonly object _readyGate = new();
    private readonly System.Collections.Generic.HashSet<ulong> _readyRidIds = new();

    private Rid LoadTextureRid(uint hash)
    {
        if (_textures.TryGetValue(hash, out Texture2D? cached))
        {
            if (cached is null)
            {
                return default;
            }
            Rid cachedRid = cached.GetRid();
            lock (_readyGate)
            {
                return _readyRidIds.Contains(cachedRid.Id) ? cachedRid : default;
            }
        }

        Texture2D? texture = Engine_EnvironmentTextures.Load(
            hash, Refii.Models.Engine_BnkMeshLoader.ReadBytes, out string path);
        if (texture is not null)
        {
            _textures[hash] = texture;
            Rid rid = texture.GetRid();
            // Wait until CommandQueueMT drains texture_2d_initialize on the render thread
            // so PostFx never queries TextureGetRdTexture on an uninitialized RID.
            RenderingServer.CallOnRenderThread(Callable.From(() =>
            {
                lock (_readyGate)
                {
                    _readyRidIds.Add(rid.Id);
                }
            }));
            return default;
        }

        if ((path.Length != 0 || _attempts >= TextureAttempts - 1) && _reported.Add(hash))
        {
            _textures[hash] = null;
            GD.Print(path.Length == 0
                ? $"[postfx] sun source texture 0x{hash:X8} unresolved after {TextureAttempts} attempt(s)"
                : $"[postfx] sun source texture '{path}' did not decode");
        }

        return default;
    }
}
