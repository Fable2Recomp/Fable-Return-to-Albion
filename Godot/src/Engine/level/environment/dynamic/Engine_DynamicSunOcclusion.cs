using System;
using System.Threading;
using Godot;

namespace Refii.Level;

[Tool]
public partial class Engine_DynamicSunOcclusion : Node
{
    public const string NodeName = "DynamicSunOcclusion";
    public const string ShaderPath = "res://src/Engine/level/environment/dynamic/dynamic_sun_occlusion.gdshader";
    public const string SunHaloKey = "SunDisc";
    public const int ProbeSize = 8;
    public const float DiscRadius = 0.034f;
    public const float FadeRate = 8f;
    public const int ParameterCount = 15;
    public const int ShaftProbeSize = 64;
    public const float ShaftRadius = 0.9f;
    private const ulong RefreshIntervalUsec = 50_000;
    private const ulong ReadbackTimeoutUsec = 1_000_000;

    private static class Native
    {
        public static readonly StringName[] Parameters =
        {
            "volumetric_clouds", "cloud_volume_shape", "cloud_volume_detail", "cloud_shape", "cloud_detail",
            "cloud_coverage", "cloud_density", "cloud_softness", "cloud_scale", "cloud_height",
            "cloud_offset", "cirrus_amount", "overcast", "storm", "sun_engine",
        };

        public static readonly StringName ViewOrigin = "view_origin";
        public static readonly StringName DiscRadius = "disc_radius";
        public static readonly StringName SunEngine = "sun_engine";
        public static readonly Callable ReadbackDone = Callable.From<byte[]>(OnReadback);
    }

    private static float _measured = 1f;
    private static float _visibility = 1f;
    private static int _pending;
    private static readonly object ShaftGate = new();
    private static Rid _shaftMask;
    private static Vector3 _shaftSun = Vector3.Up;
    private static bool _shaftValid;

    private SubViewport? _viewport;
    private ShaderMaterial? _material;
    private SubViewport? _shaftViewport;
    private ShaderMaterial? _shaftMaterial;
    private Vector3 _shaftPendingSun = Vector3.Up;
    private bool _shaftRendered;
    private ShaderMaterial? _source;
    private Callable _requestReadback;
    private Rid _textureRid;
    private ulong? _lastRefresh;
    private ulong _requestedAt;
    private bool _disabled = true;
    private bool _rendered;
    private bool _active;
    private readonly Variant[] _values = new Variant[ParameterCount];

    public static float SunVisibility => Volatile.Read(ref _visibility);

    public static bool TryShaftMask(out Rid texture, out Vector3 sun, out float radius)
    {
        lock (ShaftGate)
        {
            texture = _shaftMask;
            sun = _shaftSun;
            radius = _shaftValid ? ShaftRadius : 0f;
            return _shaftValid && texture.IsValid;
        }
    }

    public static float DiscVisibility(float transmission)
    {
        if (!float.IsFinite(transmission))
        {
            return 1f;
        }

        float t = Math.Clamp(transmission, 0f, 1f);
        return t * t * t;
    }

    public static Vector3 SunWorld(Vector3 sunEngine)
    {
        var toward = new Vector3(sunEngine.X, sunEngine.Z, sunEngine.Y);
        return toward.LengthSquared() > 1e-12f ? toward.Normalized() : Vector3.Up;
    }

    public static void Sync(Node owner, ref Engine_DynamicSunOcclusion? probe, ShaderMaterial? sky,
        Camera3D? camera, double delta)
    {
        if (sky is null || RenderingServer.GetRenderingDevice() is null)
        {
            probe?.Disable();
            return;
        }

        if (probe is null)
        {
            probe = new Engine_DynamicSunOcclusion { Name = NodeName };
            owner.AddChild(probe);
            probe.Build();
        }

        probe.Tick(sky, Refii.Core.Engine_Views.Primary(camera), delta);
    }

    public static float MeanTransmission(ReadOnlySpan<byte> data, int pixels)
    {
        if (pixels <= 0)
        {
            return -1f;
        }

        float sum = 0f;
        if (data.Length == pixels * 4)
        {
            for (int i = 0; i < pixels; i++)
            {
                sum += data[i * 4] / 255f;
            }
        }
        else if (data.Length == pixels * 8)
        {
            for (int i = 0; i < pixels; i++)
            {
                sum += (float)BitConverter.ToHalf(data.Slice(i * 8, 2));
            }
        }
        else if (data.Length == pixels * 16)
        {
            for (int i = 0; i < pixels; i++)
            {
                sum += BitConverter.ToSingle(data.Slice(i * 16, 4));
            }
        }
        else
        {
            return -1f;
        }

        float mean = sum / pixels;
        return float.IsFinite(mean) ? Math.Clamp(mean, 0f, 1f) : -1f;
    }

    public static float Approach(float current, float target, double delta, float rate)
    {
        if (!float.IsFinite(target))
        {
            return current;
        }

        if (!float.IsFinite(current))
        {
            return target;
        }

        float dt = double.IsFinite(delta) ? (float)Math.Max(delta, 0.0) : 0f;
        float blend = 1f - MathF.Exp(-MathF.Max(rate, 0f) * dt);
        return current + ((target - current) * blend);
    }

    public static bool RefreshDue(ulong nowUsec, ulong? lastUsec) =>
        lastUsec is not { } last || nowUsec < last || nowUsec - last >= RefreshIntervalUsec;

    public static bool ReadbackStale(ulong nowUsec, ulong requestedUsec) =>
        nowUsec < requestedUsec || nowUsec - requestedUsec >= ReadbackTimeoutUsec;

    public static bool SunAboveHorizon(Vector3 sunEngine) =>
        float.IsFinite(sunEngine.Z) && sunEngine.Z > -DiscRadius;

    private static void OnReadback(byte[] data)
    {
        float mean = MeanTransmission(data, ProbeSize * ProbeSize);
        if (mean >= 0f)
        {
            Volatile.Write(ref _measured, mean);
        }

        Interlocked.Exchange(ref _pending, 0);
    }

    public static float Settle(float visibility) =>
        !float.IsFinite(visibility) ? 1f : visibility >= 0.999f ? 1f : visibility <= 0.001f ? 0f : visibility;

    private static void PublishShaft(Rid texture, Vector3 sun, bool valid)
    {
        lock (ShaftGate)
        {
            _shaftMask = texture;
            _shaftSun = sun;
            _shaftValid = valid;
        }
    }

    private static void Publish(float visibility)
    {
        Volatile.Write(ref _visibility, Settle(visibility));
        Refii.Fx.Engine_PostFxHalos.SetSkyVisibility(SunHaloKey, _visibility);
    }

    private void Build()
    {
        _material = new ShaderMaterial { Shader = GD.Load<Shader>(ShaderPath) };
        _material.SetShaderParameter(Native.DiscRadius, DiscRadius);
        _viewport = new SubViewport
        {
            Name = "SunOcclusionProbe",
            Size = new Vector2I(ProbeSize, ProbeSize),
            Disable3D = true,
            World2D = new World2D(),
            RenderTargetUpdateMode = SubViewport.UpdateMode.Disabled,
        };
        AddChild(_viewport);
        _viewport.AddChild(new ColorRect { Size = new Vector2(ProbeSize, ProbeSize), Material = _material });
        _textureRid = _viewport.GetTexture().GetRid();
        _requestReadback = Callable.From(RequestReadback);

        _shaftMaterial = new ShaderMaterial { Shader = _material.Shader };
        _shaftMaterial.SetShaderParameter(Native.DiscRadius, ShaftRadius);
        _shaftViewport = new SubViewport
        {
            Name = "SunShaftProbe",
            Size = new Vector2I(ShaftProbeSize, ShaftProbeSize),
            Disable3D = true,
            World2D = new World2D(),
            RenderTargetUpdateMode = SubViewport.UpdateMode.Disabled,
        };
        AddChild(_shaftViewport);
        _shaftViewport.AddChild(new ColorRect { Size = new Vector2(ShaftProbeSize, ShaftProbeSize), Material = _shaftMaterial });
    }

    private void RequestReadback()
    {
        RenderingDevice? rd = RenderingServer.GetRenderingDevice();
        Rid texture = rd is null ? default : RenderingServer.TextureGetRdTexture(_textureRid);
        if (rd is null || !texture.IsValid || rd.TextureGetDataAsync(texture, 0u, Native.ReadbackDone) != Error.Ok)
        {
            Interlocked.Exchange(ref _pending, 0);
        }
    }

    private void Tick(ShaderMaterial sky, Camera3D? camera, double delta)
    {
        _disabled = false;
        ulong now = Time.GetTicksUsec();
        if (_source != sky || RefreshDue(now, _lastRefresh))
        {
            Refresh(sky, camera, now);
        }

        float target = _active ? DiscVisibility(Volatile.Read(ref _measured)) : 1f;
        Publish(Approach(_visibility, target, delta, FadeRate));
    }

    private void Refresh(ShaderMaterial sky, Camera3D? camera, ulong now)
    {
        bool first = _source != sky;
        _source = sky;
        _lastRefresh = now;
        Vector3 sunEngine = sky.GetShaderParameter(Native.SunEngine).AsVector3();
        if (!SunAboveHorizon(sunEngine) || camera is null || !camera.IsInsideTree())
        {
            Pause();
            return;
        }

        if (Volatile.Read(ref _pending) != 0 && ReadbackStale(now, _requestedAt))
        {
            Interlocked.Exchange(ref _pending, 0);
        }

        if (_rendered && Interlocked.CompareExchange(ref _pending, 1, 0) == 0)
        {
            _requestedAt = now;
            RenderingServer.CallOnRenderThread(_requestReadback);
        }

        for (int i = 0; i < ParameterCount; i++)
        {
            Variant value = sky.GetShaderParameter(Native.Parameters[i]);
            if (!first && Engine_DynamicCloudShadows.SameParameter(value, _values[i]))
            {
                value.Dispose();
                continue;
            }

            _values[i].Dispose();
            _values[i] = value;
            _material!.SetShaderParameter(Native.Parameters[i], value);
            _shaftMaterial!.SetShaderParameter(Native.Parameters[i], value);
        }

        Vector3 origin = camera.GlobalPosition;
        _material!.SetShaderParameter(Native.ViewOrigin, origin);
        _viewport!.RenderTargetUpdateMode = SubViewport.UpdateMode.Once;
        _rendered = true;
        _active = true;
        RefreshShafts(origin, SunWorld(sunEngine));
    }

    private void RefreshShafts(Vector3 origin, Vector3 sun)
    {
        if (Refii.Lighting.Engine_PostFxParams.SunShafts <= 0f)
        {
            StopShafts();
            return;
        }

        if (_shaftRendered)
        {
            PublishShaft(_shaftViewport!.GetTexture().GetRid(), _shaftPendingSun, true);
        }

        _shaftMaterial!.SetShaderParameter(Native.ViewOrigin, origin);
        _shaftViewport!.RenderTargetUpdateMode = SubViewport.UpdateMode.Once;
        _shaftPendingSun = sun;
        _shaftRendered = true;
    }

    private void StopShafts()
    {
        _shaftRendered = false;
        PublishShaft(default, Vector3.Up, false);
    }

    private void Pause()
    {
        _active = false;
        _rendered = false;
        StopShafts();
        Volatile.Write(ref _measured, 1f);
    }

    private void Disable()
    {
        if (_disabled)
        {
            return;
        }

        _disabled = true;
        Pause();
        _source = null;
        _lastRefresh = null;
        if (_viewport is not null)
        {
            _viewport.RenderTargetUpdateMode = SubViewport.UpdateMode.Disabled;
        }

        if (_shaftViewport is not null)
        {
            _shaftViewport.RenderTargetUpdateMode = SubViewport.UpdateMode.Disabled;
        }

        Publish(1f);
    }

    public override void _ExitTree()
    {
        Disable();
        _source = null;
        for (int i = 0; i < _values.Length; i++)
        {
            _values[i].Dispose();
            _values[i] = default;
        }
    }
}
