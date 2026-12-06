using System;
using System.Collections.Generic;
using Godot;
using Refii.Lighting;
using Refii.Models;
using Refii.Host;

namespace Refii.Level;

public partial class Engine_SkyEnvironmentNode
{

    /// <summary>
    /// The dome, fog, water, clouds and tone curve, between the step's two themes, at
    /// <see cref="AtmosphereHz"/>.
    /// </summary>
    private void TickAtmosphere(float delta, float w, SkyFrame frame)
    {
        _atmosphereClock += delta;
        if (_atmosphereClock < 1f / AtmosphereHz || Theme is null)
        {
            return;
        }

        _atmosphereClock = 0f;
        ApplyAtmosphere(frame, w, report: false);
    }

    private void ApplyAtmosphere(SkyFrame frame, float w, bool report)
    {
        if (Theme is null)
        {
            return;
        }

        // The dome uniforms write the sun too: the per-frame write must not trust its record.
        _sunEngineMaterial = null;

        (AtmosphereState domeState, ImageTexture domeLut) =
            Engine_SkyEnvironment.ComputeDome(frame, Theme, _domeLut);
        _domeLut = domeLut;

        if (Environment?.Sky?.SkyMaterial is ShaderMaterial material)
        {
            Engine_SkyEnvironment.ApplyDomeUniforms(material, frame, domeState, domeLut);
        }

        // OUTSIDE the sky-material guard. The world is fogged whether or not this region drew a
        // dome, and a level whose sky material failed to build would otherwise lose its fog too —
        // which is the harder of the two failures to spot.
        Engine_SkyEnvironment.ApplyAtmosphereGlobals(frame, Theme, domeState, domeLut, report);

        Node3D? water = ResolveWaterNode();
        if (water is not null)
        {
            WaterTheme baseWater = _waterStepStart is { } waterStart
                ? (_waterStepEnd is { } waterEnd && w > 0f
                    ? Engine_ThemeTimeline.BlendWaterInto(waterStart, waterEnd, w, _waterBlended)
                    : waterStart)
                : WaterTheme.Default;
            WaterTheme waterTheme = WithGuestWater(baseWater);

            ReadOnlySpan<ShaderMaterial> uniqueWaterMats = Engine_WaterMaterial.GetUniqueMaterials(water);
            for (int i = 0; i < uniqueWaterMats.Length; i++)
            {
                ShaderMaterial waterMaterial = uniqueWaterMats[i];
                Engine_SkyEnvironment.ApplyWaterFrame(
                    waterMaterial, frame, Theme, domeState, domeLut);
                Engine_WaterMaterial.Apply(waterMaterial, waterTheme);
            }

            Engine_LevelScene.ApplyVistaOceanGate(water, waterTheme);
        }

        if (_cloudStepStart is { } cloudStart)
        {
            CloudTheme baseCloud = _cloudStepEnd is { } cloudEnd && w > 0f
                ? Engine_ThemeTimeline.BlendClouds(cloudStart, cloudEnd, w)
                : cloudStart;
            CloudTheme cloudTheme = WithGuestClouds(baseCloud);
            if (ResolveCloudsNode() is { } clouds)
            {
                Engine_Clouds.Update(clouds, cloudTheme, frame.MainLightDirection, frame.MainLightColour);
            }

            _cloudTheme = cloudTheme;
        }

        if (_toneMapStepStart is { } toneStart)
        {
            _toneMapTheme = _toneMapStepEnd is { } toneEnd && w > 0f
                ? Engine_ThemeTimeline.BlendToneMap(toneStart, toneEnd, w)
                : toneStart;
        }
    }

    private void FollowGuestClockClassic(float worldDelta)
    {
        if (!_hasGuestClock || Refii.Core.Engine_GuestFrame.Changed)
        {
            if (HostBridge.TimeOfDay() is { } current)
            {
                _hasGuestClock = true;
                _statedDayFraction = current.Fraction;
                _guestClockFrozen = current.Frozen;
                _guestDay = current.DayCount;
                if (current.MoonPhase is >= 0 and <= 7)
                {
                    _moonPhaseIndex = current.MoonPhase;
                }
            }
        }

        if (_hasGuestClock)
        {
            _guestDayFraction = _sunClock.Step(_statedDayFraction, _guestClockFrozen, worldDelta);
            _dayFraction = _guestDayFraction;
        }
    }

    private void FollowGuestClock(float worldDelta)
    {
        if (!_hasGuestClock || Refii.Core.Engine_GuestFrame.Changed)
        {
            if (HostBridge.TimeOfDay() is { } current)
            {
                _hasGuestClock = true;
                _statedDayFraction = current.Fraction;
                _guestClockFrozen = current.Frozen;
                _guestDay = current.DayCount;
                if (current.MoonPhase is >= 0 and <= 7)
                {
                    _moonPhaseIndex = current.MoonPhase;
                }
            }
        }

        if (_hasGuestClock)
        {
            _guestDayFraction = _sunClock.Step(_statedDayFraction, _guestClockFrozen, worldDelta);
        }
        _dayFraction = Engine_DynamicNightSky.ResolveTime(_guestDayFraction, Engine_DynamicSky.Enabled,
            Refii.Core.Engine_Switches.String(Engine_DynamicNightSky.TimeKey, "auto"));

        // Wrapped distance, so midnight is not a jump. Crossing 0.999 -> 0.001 is two minutes of
        // game time, and comparing the raw difference would read it as most of a day and force a
        // rebuild every midnight.
        float moved = MathF.Abs(_dayFraction - _lastEvaluated);
        moved = MathF.Min(moved, 1.0f - moved);

        if (float.IsFinite(_lastEvaluated) && moved < ReevaluateStep)
        {
            return;
        }

        _lastEvaluated = _dayFraction;
        GD.Print($"[sky-clock] tod={_dayFraction * 24f:0.00}h (fraction {_dayFraction:0.000}) " +
            $"day {_guestDay}{(_guestClockFrozen ? ", FROZEN" : string.Empty)}");

        // WHERE THE SUN IS, in world space — the one direction every consumer takes.
        //
        // The celestial billboards read it through `VIEW_MATRIX` (world, no MODEL_MATRIX, so the
        // region root's mirror does not apply); the post-FX projects the same vector through the
        // camera; the light is the only node-parented consumer and pre-compensates the mirror
        // itself. Measuring the disc mesh's GlobalPosition here was wrong — it is placed in the
        // shader and its node never moves.
        if (Theme is { } probeTheme)
        {
            SkyFrame probe = Engine_SkyFrame.Evaluate(probeTheme, _dayFraction);
            Vector3 world = Engine_SkyFrame.ToGodot(probe.SunDirection).Normalized();
            GD.Print($"[sky-sun] world ({world.X:0.00},{world.Y:0.00},{world.Z:0.00}) " +
                $"elevation {Mathf.RadToDeg(MathF.Asin(Mathf.Clamp(world.Y, -1f, 1f))):0.0}deg");
        }

        // TIMED, because "it stutters about once a second" and "Reevaluate is expensive" are two
        // different claims and only one of them is measured. If this is not the cost, the number
        // says so and the search moves elsewhere instead of the interval being tuned on a hunch.
        ulong began = Time.GetTicksUsec();
        Reevaluate();
        double ms = (Time.GetTicksUsec() - began) / 1000.0;

        if (ms > ReevaluateWarnMs)
        {
            // BROKEN DOWN BY PHASE. A single total cannot distinguish the theme extract from the
            // dome LUT upload from the instance walk, and those want completely different fixes.
            GD.Print(
                $"[lighting] re-evaluate took {ms:0.0} ms at tod={_dayFraction:0.0000} " +
                $"(theme {_msTheme:0.0}, atmosphere {_msDome:0.0}, " +
                $"celestial {_msCelestial:0.0}, instances {_msInstances:0.0})");
        }
    }

    private void AnimateSky(float delta)
    {
        Node3D? clouds = ResolveCloudsNode();
        CloudTheme? cloudTheme = _cloudTheme;
        if (clouds is not null && cloudTheme is not null)
        {
            AdvanceCloudLayers(clouds, cloudTheme, delta);
        }

        SkyFrame? frame = _frame;
        Node3D? celestial = ResolveCelestialNode();
        if (celestial is null || frame is null)
        {
            return;
        }

        Camera3D? camera = ResolveCamera();

        Basis view = camera?.GlobalTransform.Basis ?? Basis.Identity;
        Vector3 right = camera is not null ? view.X : Vector3.Right;
        Vector3 up = camera is not null ? view.Y : Vector3.Up;

        double glareNow = Time.GetTicksMsec() * 0.001;
        bool sampleGlare = _lastGlareSampleSec < 0.0 ||
            (glareNow - _lastGlareSampleSec) >= 0.1 ||
            right.DistanceSquaredTo(_lastGlareRight) > 0.01f ||
            up.DistanceSquaredTo(_lastGlareUp) > 0.01f;
        if (sampleGlare)
        {
            _lastGlareSampleSec = glareNow;
            _lastGlareRight = right;
            _lastGlareUp = up;

            // Written only when it changes (it is 1 under a clear sky): every material write
            // queues the material's update for the renderer, the same value or not.
            if (ResolveChildCached(celestial, ref _moonGlareMesh, Path_MoonGlare) is
                    { MaterialOverride: ShaderMaterial moonGlare })
            {
                // The moon glare is a scene draw (celestial_overlay); the cloud term is its vis.
                Vector3 moonDir = Engine_SkyFrame.ToGodot(frame.MoonDirection);
                float vis = CloudVisibility(clouds, cloudTheme, moonDir, right, up);
                if (!ReferenceEquals(moonGlare, _moonGlareVisMaterial) || vis != _moonGlareVis)
                {
                    moonGlare.SetShaderParameter(Param_element_vis, vis);
                    _moonGlareVisMaterial = moonGlare;
                    _moonGlareVis = vis;
                }
            }

            if (ResolveChildCached(celestial, ref _sunGlareMesh, Path_SunGlare) is
                    { MaterialOverride: ShaderMaterial sunGlare })
            {
                Vector3 sunDir = Engine_SkyFrame.ToGodot(frame.SunDirection);
                float vis = CloudVisibility(clouds, cloudTheme, sunDir, right, up);
                if (!ReferenceEquals(sunGlare, _sunGlareVisMaterial) || vis != _sunGlareVis)
                {
                    sunGlare.SetShaderParameter(Param_element_vis, vis);
                    _sunGlareVisMaterial = sunGlare;
                    _sunGlareVis = vis;
                }
            }
        }
    }

    private double _lastGlareSampleSec = -1.0;
    private Vector3 _lastGlareRight;
    private Vector3 _lastGlareUp;
    private readonly Vector4[] _lastCloudUv = new Vector4[4];

    /// <summary>The glare materials' last written <c>element_vis</c> (AnimateSky), so an unchanged one is not written again.</summary>
    private ShaderMaterial? _moonGlareVisMaterial;

    private void RebuildCloudLayerCache(Node3D clouds, int count)
    {
        var entries = new List<CloudLayerEntry>(count);
        for (int i = 0; i < count; i++)
        {
            Node child = clouds.GetChild(i);
            if (child is not MeshInstance3D mesh ||
                mesh.MaterialOverride is not ShaderMaterial material)
            {
                continue;
            }

            string name = Refii.Core.Engine_NodeNames.Of(child);
            if (!name.StartsWith("CloudLayer", System.StringComparison.Ordinal) ||
                !int.TryParse(name.AsSpan("CloudLayer".Length), out int index) ||
                index < 0 || index >= _cloudUvX.Length)
            {
                continue;
            }

            Vector4 current = material.GetShaderParameter(Param_uv_scale_offset).AsVector4();
            entries.Add(new CloudLayerEntry
            {
                Mesh = mesh,
                Material = material,
                UvScaleX = current.X,
                UvScaleY = current.Y,
                LayerIndex = index,
                IsClassic = material.HasMeta(Engine_ClassicClouds.ClassicCloudMeta),
            });
        }

        _cloudLayerCache = entries.ToArray();
        _cloudCacheOwner = clouds;
        _cloudCacheChildCount = count;
    }

    private void AdvanceCloudLayers(Node3D clouds, CloudTheme theme, float delta)
    {
        int count = clouds.GetChildCount();
        bool cacheValid = ReferenceEquals(clouds, _cloudCacheOwner) && _cloudCacheChildCount == count;
        if (cacheValid)
        {
            for (int i = 0; i < _cloudLayerCache.Length; i++)
            {
                ref readonly CloudLayerEntry cached = ref _cloudLayerCache[i];
                if (!IsInstanceValid(cached.Mesh) ||
                    !IsInstanceValid(cached.Material) ||
                    !ReferenceEquals(cached.Mesh.MaterialOverride, cached.Material))
                {
                    cacheValid = false;
                    break;
                }
            }
        }

        if (!cacheValid)
        {
            RebuildCloudLayerCache(clouds, count);
        }

        bool stated = Refii.Models.Engine_ClassicMaterial.Active && Refii.Models.Engine_ClassicTheme.Live;
        for (int i = 0; i < _cloudLayerCache.Length; i++)
        {
            ref readonly CloudLayerEntry entry = ref _cloudLayerCache[i];
            int index = entry.LayerIndex;
            if (index < 0 || index >= theme.Layers.Length)
            {
                continue;
            }

            CloudLayerTheme layer = theme.Layers[index];
            // Under classic, the guest's own blended velocities: CLOUDS_LAYERn_VELOCITY_X/Y at
            // theme 145/146 + 14n, which `sub_82267610` scales by 0.001 per second.
            float velocityX = stated ? Refii.Models.Engine_ClassicTheme.Param(145 + 14 * index) : layer.VelocityX;
            float velocityY = stated ? Refii.Models.Engine_ClassicTheme.Param(146 + 14 * index) : layer.VelocityY;
            _cloudUvX[index] = WrapUnit(
                _cloudUvX[index] +
                (velocityX * Engine_Clouds.VelocityScale * delta));
            _cloudUvY[index] = WrapUnit(
                _cloudUvY[index] +
                (velocityY * Engine_Clouds.VelocityScale * delta));

            var nextUv = new Vector4(entry.UvScaleX, entry.UvScaleY, _cloudUvX[index], _cloudUvY[index]);
            if (index >= _lastCloudUv.Length || _lastCloudUv[index] != nextUv)
            {
                if (index < _lastCloudUv.Length)
                {
                    _lastCloudUv[index] = nextUv;
                }
                entry.Material.SetShaderParameter(Param_uv_scale_offset, nextUv);
            }
            if (entry.IsClassic)
            {
                Engine_ClassicClouds.SetScroll(entry.Material, _cloudUvX[index], _cloudUvY[index]);
            }
        }
    }

    private float CloudVisibility(
        Node3D? clouds, CloudTheme? theme, Vector3 direction, Vector3 right, Vector3 up)
    {
        if (clouds is null || theme is null || direction.Y <= 0.02f)
        {
            return 1.0f;
        }

        Span<Vector2> offsets = stackalloc Vector2[]
        {
            new Vector2(0f, 0f), new Vector2(0.03f, 0f), new Vector2(-0.03f, 0f),
            new Vector2(0f, 0.03f), new Vector2(0f, -0.03f),
        };

        float visSum = 0f;
        foreach (Vector2 offset in offsets)
        {
            Vector3 d = direction + (right * offset.X) + (up * offset.Y);
            float vis = 1f;
            for (int i = 0; i < theme.Layers.Length && i < 4; i++)
            {
                CloudLayerTheme cfg = theme.Layers[i];
                if (cfg.Transparency <= 0.001f || cfg.SizeX <= 1f || cfg.SizeY <= 1f ||
                    d.Y <= 0.02f)
                {
                    continue;
                }

                if (!TryCloudAlpha(clouds, i, out (byte[] Alpha, int W, int H) map))
                {
                    continue;
                }

                float s = cfg.Height / d.Y;
                if (s <= 0f)
                {
                    continue;
                }

                float hx = d.X * s;
                float hz = d.Z * s;
                float dist = Mathf.Sqrt((hx * hx) + (hz * hz));
                float fade = 1f - Mathf.Clamp((dist - 1000f) * 0.001f, 0f, 1f);
                if (fade <= 0f)
                {
                    continue;
                }

                float u = (((hx + cfg.SizeX) / (2f * cfg.SizeX)) * cfg.TextureScaleX) +
                          _cloudUvX[i];
                float v = (((hz + cfg.SizeY) / (2f * cfg.SizeY)) * cfg.TextureScaleY) +
                          _cloudUvY[i];
                float a = SampleAlphaBilinear(map.Alpha, map.W, map.H, u, v);
                float coverage = Mathf.Clamp(a * cfg.Transparency * fade, 0f, 1f);
                vis *= 1f - coverage;
            }

            visSum += vis;
        }

        return Mathf.Clamp(visSum / 5f, 0f, 1f);
    }

    private bool TryCloudAlpha(
        Node3D clouds, int index, out (byte[] Alpha, int W, int H) map)
    {
        if (_cloudAlpha.TryGetValue(index, out map))
        {
            return map.Alpha.Length != 0;
        }

        map = (System.Array.Empty<byte>(), 0, 0);
        if (clouds.GetNodeOrNull<MeshInstance3D>($"CloudLayer{index}") is not
                { MaterialOverride: ShaderMaterial material } layerNode)
        {
            _cloudAlpha[index] = map;
            return false;
        }

        if (layerNode.HasMeta(Engine_Clouds.CloudAlphaMeta) &&
            layerNode.HasMeta(Engine_Clouds.CloudAlphaSizeMeta))
        {
            byte[] predecoded = layerNode.GetMeta(Engine_Clouds.CloudAlphaMeta).AsByteArray();
            Vector2I size = layerNode.GetMeta(Engine_Clouds.CloudAlphaSizeMeta).AsVector2I();
            if (size.X > 0 && size.Y > 0 && predecoded.Length >= size.X * size.Y)
            {
                map = (predecoded, size.X, size.Y);
                _cloudAlpha[index] = map;
                return true;
            }
        }

        var texture = material.GetShaderParameter(Param_cloud_density).As<Texture2D>();

        // The alpha the cloud build kept from the decoded image; a readback only for a texture
        // made elsewhere.
        if (Refii.Level.Engine_Clouds.TakeDensityAlpha(texture, out map))
        {
            _cloudAlpha[index] = map;
            return map.Alpha.Length != 0;
        }

        using Image? image = Refii.Core.Engine_ServerSyncs.Image(texture);
        if (image is null)
        {
            _cloudAlpha[index] = map;
            return false;
        }

        map = Refii.Level.Engine_Clouds.AlphaOf(image);
        _cloudAlpha[index] = map;
        return true;
    }

    private static float SampleAlphaBilinear(byte[] alpha, int w, int h, float u, float v)
    {
        if (alpha.Length == 0 || w <= 0 || h <= 0)
        {
            return 0f;
        }

        u -= Mathf.Floor(u);
        v -= Mathf.Floor(v);
        float fx = (u * w) - 0.5f;
        float fy = (v * h) - 0.5f;
        int x0 = Mathf.FloorToInt(fx);
        int y0 = Mathf.FloorToInt(fy);
        float tx = fx - x0;
        float ty = fy - y0;

        float Tap(int x, int y)
        {
            x %= w;
            if (x < 0)
            {
                x += w;
            }

            y %= h;
            if (y < 0)
            {
                y += h;
            }

            return alpha[(y * w) + x] / 255f;
        }

        float a00 = Tap(x0, y0);
        float a10 = Tap(x0 + 1, y0);
        float a01 = Tap(x0, y0 + 1);
        float a11 = Tap(x0 + 1, y0 + 1);
        return (((a00 * (1f - tx)) + (a10 * tx)) * (1f - ty)) +
               (((a01 * (1f - tx)) + (a11 * tx)) * ty);
    }

}
