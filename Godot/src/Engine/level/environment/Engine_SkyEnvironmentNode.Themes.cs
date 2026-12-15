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
    /// Each painted day set's lighting at both ends of the current step, by hash; null when no
    /// loaded gdb states it. Folded every frame at the layer's live weight (<see cref="LightingNow"/>).
    /// </summary>
    private readonly Dictionary<uint, (LightingTheme Start, LightingTheme? End)?> _paintedThemes = new();

    /// <summary>
    /// Each painted day set's sky/fog theme at both ends of the current step, by hash; folded
    /// every frame at the layer's live weight (<see cref="SkyNow"/>).
    /// </summary>
    private readonly Dictionary<uint, (SkyTheme Start, SkyTheme? End)?> _paintedSkyThemes = new();

    /// <summary>
    /// Each painted day set's water theme at both ends of the current step, by hash; folded at
    /// the layer's live weight (<see cref="WaterNow"/>).
    /// </summary>
    private readonly Dictionary<uint, (WaterTheme Start, WaterTheme? End)?> _paintedWaterThemes = new();

    private readonly WaterTheme _waterPaintedBlend = new();
    private readonly WaterTheme _waterPaintedLayerBlend = new();

    private void ProcessClassic(float world)
    {
        FollowGuestClockClassic(world);
        if (Theme is not null && float.IsFinite(_dayFraction))
        {
            SkyFrame frame = Engine_SkyFrame.EvaluateInto(
                Theme, _dayFraction, NextSlot(_frameRing, ref _frameSlot));
            _frame = frame;
            if (ResolveCelestialNode() is { } celestial)
            {
                Engine_CelestialElements.Update(celestial, Theme, frame, null, MoonPhaseNow);
            }
        }

        if (ResolveCloudsNode() is { } clouds && _cloudTheme is { } cloudTheme)
        {
            AdvanceCloudLayers(clouds, cloudTheme, world);
        }

        if (ResolveWaterNode() is { } water)
        {
            Engine_LevelScene.ApplyVistaOceanGate(water, _waterStepStart ?? WaterTheme.Default, ResolveCamera());
        }

        PublishPostFx();
        SyncEditorCompositor();
    }

    private void ProcessModern(double delta, float world, Camera3D? primaryCamera)
    {
        long lap = System.Diagnostics.Stopwatch.GetTimestamp();
        if (Current == this)
        {
            Refii.Lighting.Engine_GiRefresh.Tick(Environment, primaryCamera, delta);
        }

        Refii.Core.Engine_FramePhases.Lap("sky.gi", ref lap);

        Engine_WaterMaterial.AdvancePhases(ResolveWaterNode(), world);
        if (Lighting is null && _attempts <= MountAttempts)
        {
            if (++_attempts > MountAttempts)
            {
                GD.Print($"[lighting] {Name}: no environment theme after {MountAttempts} " +
                    "frames; the region is on shader defaults");
            }
            else
            {
                Reevaluate();
            }
        }

        FollowGuestClock(world);
        Refii.Core.Engine_FramePhases.Lap("sky.clock", ref lap);
        Engine_LevelBakedLighting.PumpRefresh(RelightBudgetMs);
        Refii.Core.Engine_FramePhases.Lap("sky.relight", ref lap);
        TickPainted(world);
        Refii.Core.Engine_FramePhases.Lap("sky.painted", ref lap);
        TrackBodies(world);
        Refii.Core.Engine_FramePhases.Lap("sky.bodies", ref lap);
        AnimateSky(world);
        Engine_WeatherShelter.Tick(world);
        FollowSkyChoice();
        Engine_DynamicWeatherChoice.Tick(world);
        if (Current == this)
        {
            Refii.Models.Engine_SceneWind.Pump(world);
        }
        Refii.Core.Engine_FramePhases.Lap("sky.choice", ref lap);
        if (Engine_DynamicSky.Enabled &&
            Environment?.Sky?.SkyMaterial is ShaderMaterial dynamicMaterial)
        {
            _dynamicSky ??= new Engine_DynamicSkyDriver();
            if (_frame is { } dynamicFrame)
            {
                _dynamicSky.SetDaylight(Engine_DynamicSky.Daylight(dynamicFrame));
            }

            _dynamicSky.SetShelter(Engine_WeatherShelter.Exposure, Engine_WeatherShelter.Falling);
            _dynamicSky.SetNightClock(_dayFraction * 24f, _guestDay,
                Engine_DynamicNightSky.ParseMode(Refii.Core.Engine_Switches.String(Engine_DynamicNightSky.AuroraKey, "auto")));
            if (!Engine.IsEditorHint())
            {
                if (_dynamicThunder is null)
                {
                    _dynamicThunder = new Engine_DynamicThunder { Name = "DynamicThunder" };
                    AddChild(_dynamicThunder);
                }
                _dynamicThunder.Bind(_dynamicSky);
                int switchGen = Refii.Core.Engine_Switches.Generation;
                if (!_optionSlidersPolled || switchGen != _lastOptionSlidersSwitchGen)
                {
                    _optionSlidersPolled = true;
                    _lastOptionSlidersSwitchGen = switchGen;
                    var volume = HostBridge.GetOptionSliders();
                    if (volume.Known) _thunderSfx = volume.Sfx;
                }
                _dynamicThunder.Advance(world, Engine_WeatherShelter.Exposure, _thunderSfx);
            }
            _dynamicSky.Tick(world, dynamicMaterial,
                ResolveChildCached(_frameParent, ref _precipitationNode, Path_Precipitation),
                Environment);
            if (Current == this && !Engine.IsEditorHint())
            {
                if (_surfaceInteractions is null && Engine_DynamicSurfaceWeather.Enabled)
                {
                    _surfaceInteractions = new Engine_DynamicSurfaceInteractions { Name = "DynamicSurfaceInteractions", ProcessPriority = 560 };
                    AddChild(_surfaceInteractions);
                }
                if (_surfaceInteractions is { } interactions)
                {
                    interactions.Ground = InteractionGround;
                    interactions.GroundRoot = _frameParent as Node3D;
                    interactions.QueueAdvance(primaryCamera?.GlobalPosition ?? Vector3.Zero, _dynamicSky.Weather,
                        _dynamicSky.SurfaceState, Engine_DynamicSurfaceWeather.Enabled,
                        _frame is { } contactFrame ? Engine_DynamicSky.Daylight(contactFrame) : 0f);
                }
            }
        }
        else
        {
            _dynamicThunder?.Bind(null);
            _surfaceInteractions?.Disable();
            if (Current == this) Engine_DynamicSurfaceWeather.Reset();
        }

        Refii.Core.Engine_FramePhases.Lap("sky.dynamic", ref lap);
        if (Current == this)
        {
            bool dynLightActive = Engine_DynamicSky.Enabled && Engine_DynamicSky.LightingOverride;
            bool dynSunFollowed = dynLightActive || (Engine_DynamicSky.Enabled && Engine_DynamicSky.CloudShadows);
            if (dynSunFollowed || _dynamicSkyLightingWasActive)
            {
                _dynamicSkyLightingWasActive = dynSunFollowed;
                Engine_DynamicSkyLighting.Update(_dynamicSky?.Weather ?? default,
                    _frame is { } weatherFrame ? Engine_DynamicSky.Daylight(weatherFrame) : 0f,
                    dynLightActive);
                if (_frame is { } sunFrame)
                    Engine_DynamicSkyLighting.ConfigureSun(sunFrame, _dynamicSky?.Weather ?? default,
                        dynLightActive, Engine_DynamicSky.CloudShadows,
                        Lighting?.HasSky ?? false, dynSunFollowed);
                RenderingServer.GlobalShaderParameterSet(Global_dynamic_sun_toward, Engine_DynamicSkyLighting.SunToward);
                RenderingServer.GlobalShaderParameterSet(Global_dynamic_sun_radiance, Engine_DynamicSkyLighting.OverridesSun
                    ? Engine_DynamicSkyLighting.SunColour * Engine_DynamicSkyLighting.SunEnergy : Vector3.Zero);
            }
            if (Lighting is { } weatherLighting)
            {
                if (ResolveSun() is { } weatherSun) Engine_LevelLighting.UpdateSun(weatherSun, weatherLighting);
                Engine_LevelBakedLighting.PublishSunLighting(weatherLighting);
            }
        }

        Engine_DynamicCloudShadows.Sync(this, ref _dynamicCloudShadowCaster,
            Engine_DynamicSky.Enabled ? Environment?.Sky?.SkyMaterial as ShaderMaterial : null,
            Engine_DynamicSky.CloudShadows,
            primaryCamera, ResolveSun());

        if (Current == this)
        {
            Engine_DynamicSunOcclusion.Sync(this, ref _dynamicSunOcclusion,
                Engine_DynamicSky.Enabled ? Environment?.Sky?.SkyMaterial as ShaderMaterial : null,
                primaryCamera, delta);
        }

        Refii.Core.Engine_FramePhases.Lap("sky.anim", ref lap);
        if (!Refii.Core.Engine_RendererMode.ClassicActive && Engine_PostFxParams.SunSourcesRequested)
        {
            Engine_PostFxSunSources.Ensure(this);
        }

        PublishPostFx();
        SyncEditorCompositor();
        Refii.Core.Engine_FramePhases.Lap("sky.postfx", ref lap);
    }

    /// <summary>
    /// Moves the sun, the moon and the light EVERY FRAME.
    ///
    /// <see cref="Reevaluate"/> only runs on a five-game-minute step because the theme extract and
    /// the dome's scatter table are expensive — but that cadence is also what the bodies moved on,
    /// so they stepped instead of travelling. Everything here is arithmetic on the theme already
    /// in hand: the orbit is trigonometry and the light is a basis, so it costs nothing to do per
    /// frame. The scatter LUT is deliberately NOT rebuilt here; it changes slowly and the coarse
    /// pass still owns it.
    /// </summary>
    private void TrackBodies(float delta)
    {
        if (Theme is null || !float.IsFinite(_dayFraction))
        {
            return;
        }

        // Between the step's two themes, by the clock — see _skyStepEnd — with painted layers folded.
        float w = StepWeight();
        if (SkyNow(w) is { } skyNow)
        {
            Theme = skyNow;
        }

        WeatherTheme weatherNow = WeatherNow(w);
        _weatherTheme = weatherNow;
        Engine_ModernMist.SetGroundMistStrength(weatherNow.HasGroundMist ? weatherNow.GroundMistStrength : 1f);
        if (Engine_DynamicSky.Enabled && _dynamicSky is not null)
        {
            _dynamicSky.FollowTheme(weatherNow);
        }

        SkyFrame frame = Engine_SkyFrame.EvaluateInto(
            Theme, _dayFraction, NextSlot(_frameRing, ref _frameSlot));
        _frame = frame;
        TickAtmosphere(delta, w, frame);

        // EVERY SKY-MATERIAL WRITE RE-RENDERS THE SKY'S RADIANCE MAP: Godot marks the material's
        // uniform set updated on any set, the same value or not, and the sky reflection dirty with
        // it (sky.cpp). So the sun is written only when it has moved; under sky_radiance_lean only
        // the atmosphere tick above writes it (ApplyDomeUniforms), at 15 Hz.
        Vector3 dome = Engine_SkyFrame.ToDome(frame.SunDirection);
        if (Environment?.Sky?.SkyMaterial is ShaderMaterial material)
        {
            if (Engine_SkyCosts.RadianceLean || Engine_SkyGlobals.Drives(material))
            {
                _sunEngineMaterial = null;
            }
            else if (!ReferenceEquals(material, _sunEngineMaterial) || dome != _sunEngine)
            {
                material.SetShaderParameter(Param_sun_engine, dome);
                _sunEngineMaterial = material;
                _sunEngine = dome;
            }
        }

        RenderingServer.GlobalShaderParameterSet(Global_atmos_sun, dome);

        if (Engine_DynamicSky.Enabled &&
            Environment?.Sky?.SkyMaterial is ShaderMaterial dynamicMaterial)
        {
            Vector3 moon = Engine_SkyFrame.ToGodot(frame.MoonDirection);
            float moonPhase = MoonPhaseNow / 8f;
            if (!ReferenceEquals(dynamicMaterial, _moonPhaseMaterial) || moonPhase != _moonPhase)
            {
                _moonPhaseMaterial = dynamicMaterial;
                _moonPhase = moonPhase;
                dynamicMaterial.SetShaderParameter(Param_moon_phase, moonPhase);
            }
            if (moon != _lastMoon)
            {
                _lastMoon = moon;
                dynamicMaterial.SetShaderParameter(Param_moon_dir_world, moon);
            }
        }

        if (ResolveCelestialNode() is { } celestial)
        {
            Engine_CelestialElements.Update(celestial, Theme, frame, null, MoonPhaseNow);
        }

        if (ResolveWaterNode() is { } liveWater)
        {
            (Vector4 celParams, Vector3 celDir) = Engine_SkyEnvironment.ComputeWaterCelestial(
                frame, Theme, Engine_DynamicSky.Enabled, Refii.Lighting.Engine_LightingFrame.ModernModel);
            Engine_WaterMaterial.ApplyCelestialToWater(liveWater, celParams, celDir);
        }

        if (LightingNow(w) is { } lightingNow && ResolveSun() is { } sun)
        {
            LightingFrame lighting = Engine_LightingFrame.EvaluateInto(
                Theme, lightingNow, frame, NextSlot(_lightingRing, ref _lightingSlot));
            Lighting = lighting;
            if (Current != this) Engine_LevelLighting.UpdateSun(sun, lighting);
            if (Environment is not null)
            {
                Engine_LevelLighting.ConfigureEnvironment(Environment, lighting);
            }

            RelightIfDialMoved(lighting);
        }

        // After the lighting has said what the environment samples.
        if (Environment is not null)
        {
            Engine_SkyCosts.ApplyRadiance(Environment);
        }
    }

    /// <summary>
    /// The level day set's sky/fog theme at weight <paramref name="w"/> through the step, with every
    /// painted layer folded over it at its live weight — the guest's fold (<c>sub_8218EAF8</c>).
    /// </summary>
    private SkyTheme? SkyNow(float w)
    {
        if (_skyStepStart is not { } start)
        {
            return Theme;
        }

        SkyTheme now = _skyStepEnd is { } end && w > 0f
            ? Engine_ThemeTimeline.BlendSkyInto(start, end, w, NextSlot(_themeRing, ref _themeSlot))
            : start;

        if (Painted is { Any: true } painted)
        {
            foreach (Refii.Lighting.Engine_PaintedDaySets.Layer layer in painted.Layers)
            {
                if (layer.Weight > 0f &&
                    _paintedSkyThemes.TryGetValue(layer.Hash, out var stated) && stated is { } pair)
                {
                    SkyTheme layerNow = pair.End is { } layerEnd && w > 0f
                        ? Engine_ThemeTimeline.BlendSky(pair.Start, layerEnd, w)
                        : pair.Start;
                    now = Engine_EnvironmentTheme.FoldPaintedSky(now, layerNow, layer.Weight);
                }
            }
        }

        return WithGuestSky(now);
    }

    /// <summary>
    /// The level day set's lighting at weight <paramref name="w"/> through the step, with every
    /// painted layer folded over it at its live weight — the guest's fold (`sub_8218EAF8`).
    /// </summary>
    private LightingTheme? LightingNow(float w)
    {
        if (_lightingTheme is not { } start)
        {
            return null;
        }

        LightingTheme now = _lightingStepEnd is { } end && w > 0f
            ? Engine_ThemeTimeline.BlendLightingInto(start, end, w, _lightingBlend)
            : start;

        if (Painted is { Any: true } painted)
        {
            foreach (Refii.Lighting.Engine_PaintedDaySets.Layer layer in painted.Layers)
            {
                if (layer.Weight > 0f &&
                    _paintedThemes.TryGetValue(layer.Hash, out var stated) && stated is { } pair)
                {
                    LightingTheme layerNow = pair.End is { } layerEnd && w > 0f
                        ? Engine_ThemeTimeline.BlendLighting(pair.Start, layerEnd, w)
                        : pair.Start;
                    now = Engine_LightingTheme.FoldPainted(now, layerNow, layer.Weight);
                }
            }
        }

        return WithGuestLighting(now);
    }

    /// <summary>
    /// The guest's painted-day-set blend, at the hero, on real time. The weights are folded every
    /// frame (<see cref="LightingNow"/>); a re-evaluate is needed only to read a day set the hero
    /// has just walked into.
    /// </summary>
    private void TickPainted(float delta)
    {
        if (Painted is null || Lighting is null)
        {
            return;
        }

        // IN THE REGION'S OWN FRAME. The level root is scaled (-1, 1, 1) — the guest's x runs
        // the other way along Godot's X — and the grid was laid out in the frame the terrain
        // was built in, so a world-space hero at X = -135 reads outside a grid that starts at
        // 0 (b176). The parent's inverse takes the hero back into that frame.
        Vector3? hero = Refii.Game.GameEntities.HeroPosition;
        if (hero is { } world && GetParent() is Node3D root)
        {
            hero = root.GlobalTransform.AffineInverse() * world;
        }

        Painted.Tick(hero, delta);
        foreach (Refii.Lighting.Engine_PaintedDaySets.Layer layer in Painted.Layers)
        {
            if (layer.Weight > 0f && !_paintedThemes.ContainsKey(layer.Hash))
            {
                Reevaluate(restartStep: false);
                return;
            }
        }
    }

    /// <param name="restartStep">
    /// Whether this begins a NEW five-minute blend window. True for the clock, which is what the
    /// window measures. FALSE for a painted-weight change, which is a POSITIONAL event: the step
    /// is not over, only its content changed.
    ///
    /// Resetting the phase on a painted trigger would snap the drawn lighting back to the step's
    /// start; holding it keeps the lighting continuous.
    /// </param>
    public void Reevaluate(bool restartStep = true)
    {
        if (!EnsureTheme() || Theme is null)
        {
            return;
        }

        ulong mark = Time.GetTicksUsec();

        _skyStepStart = null;
        _skyStepEnd = null;
        _lightingStepEnd = null;
        _waterStepStart = null;
        _waterStepEnd = null;
        _cloudStepStart = null;
        _cloudStepEnd = null;
        _toneMapStepStart = null;
        _toneMapStepEnd = null;
        _weatherStepStart = null;
        _weatherStepEnd = null;
        if (restartStep || float.IsNaN(_stepStart))
        {
            _stepStart = _dayFraction;
        }

        // BOTH ENDS AT THE STEP'S OWN TIMES, so the per-frame interpolation is exact however far
        // into the step a painted re-evaluate lands.
        float stepStartTime = _stepStart;
        float stepEndTime = (_stepStart + ReevaluateStep) % 1f;

        if (LightingGdbs.Count != 0 &&
            Engine_ThemeTimeline.TryExtractSkyBlended(
                LightingGdbs, stepStartTime, out SkyTheme startTheme))
        {
            Theme = startTheme;
            _skyStepStart = startTheme;
            if (Engine_ThemeTimeline.TryExtractSkyBlended(
                    LightingGdbs, stepEndTime, out SkyTheme endTheme))
            {
                _skyStepEnd = endTheme;
            }
        }

        _paintedSkyThemes.Clear();
        if (LightingGdbs.Count != 0 && Painted is { Any: true } paintedSky)
        {
            foreach (Refii.Lighting.Engine_PaintedDaySets.Layer layer in paintedSky.Layers)
            {
                if (Engine_ThemeTimeline.TryExtractSkyBlended(
                        LightingGdbs, stepStartTime, layer.Hash, out SkyTheme paintedSkyStart))
                {
                    _paintedSkyThemes[layer.Hash] = (paintedSkyStart,
                        Engine_ThemeTimeline.TryExtractSkyBlended(
                            LightingGdbs, stepEndTime, layer.Hash, out SkyTheme paintedSkyEnd)
                            ? paintedSkyEnd
                            : null);
                }
                else
                {
                    _paintedSkyThemes[layer.Hash] = null;
                }
            }
        }

        float w = StepWeight();
        if (SkyNow(w) is { } skyNow)
        {
            Theme = skyNow;
        }

        SkyFrame frame = Engine_SkyFrame.Evaluate(Theme, _dayFraction);

        _paintedWaterThemes.Clear();
        if (LightingGdbs.Count != 0 && Painted is { Any: true } paintedWater)
        {
            foreach (Refii.Lighting.Engine_PaintedDaySets.Layer layer in paintedWater.Layers)
            {
                if (Engine_ThemeTimeline.TryExtractWaterBlended(
                        LightingGdbs, stepStartTime, layer.Hash, out WaterTheme paintedWaterStart))
                {
                    _paintedWaterThemes[layer.Hash] = (paintedWaterStart,
                        Engine_ThemeTimeline.TryExtractWaterBlended(
                            LightingGdbs, stepEndTime, layer.Hash, out WaterTheme paintedWaterEnd)
                            ? paintedWaterEnd
                            : null);
                }
                else
                {
                    _paintedWaterThemes[layer.Hash] = null;
                }
            }
        }

        if (LightingGdbs.Count != 0)
        {
            if (Engine_ThemeTimeline.TryExtractWaterBlended(
                    LightingGdbs, stepStartTime, out WaterTheme waterStart))
            {
                _waterStepStart = waterStart;
                if (Engine_ThemeTimeline.TryExtractWaterBlended(
                        LightingGdbs, stepEndTime, out WaterTheme waterEnd))
                {
                    _waterStepEnd = waterEnd;
                }
            }

            if (Engine_ThemeTimeline.TryExtractCloudsBlended(
                    LightingGdbs, stepStartTime, out CloudTheme cloudStart))
            {
                _cloudStepStart = cloudStart;
                if (Engine_ThemeTimeline.TryExtractCloudsBlended(
                        LightingGdbs, stepEndTime, out CloudTheme cloudEnd))
                {
                    _cloudStepEnd = cloudEnd;
                }
            }

            if (Engine_ThemeTimeline.TryExtractToneMapBlended(
                    LightingGdbs, stepStartTime, out ToneMapTheme toneStart))
            {
                _toneMapStepStart = toneStart;
                if (Engine_ThemeTimeline.TryExtractToneMapBlended(
                        LightingGdbs, stepEndTime, out ToneMapTheme toneEnd))
                {
                    _toneMapStepEnd = toneEnd;
                }
            }

            if (Engine_ThemeTimeline.TryExtractWeatherBlended(
                    LightingGdbs, stepStartTime, out WeatherTheme weatherStart))
            {
                _weatherStepStart = weatherStart;
                _weatherTheme = weatherStart;
                if (Engine_ThemeTimeline.TryExtractWeatherBlended(
                        LightingGdbs, stepEndTime, out WeatherTheme weatherEnd))
                {
                    _weatherStepEnd = weatherEnd;
                }
            }
        }

        _msTheme = SinceMs(ref mark);

        ApplyAtmosphere(frame, w, report: true);
        _atmosphereClock = 0f;
        _msDome = SinceMs(ref mark);

        Node3D? celestial = ResolveCelestialNode();
        if (celestial is not null)
        {
            Engine_CelestialElements.Update(celestial, Theme, frame, null, MoonPhaseNow);
        }

        _msCelestial = SinceMs(ref mark);
        _frame = frame;

        if (Engine_DynamicSky.Enabled &&
            Environment?.Sky?.SkyMaterial is ShaderMaterial dynamicMaterial)
        {
            Engine_DynamicSky.ApplyFrame(dynamicMaterial, frame, Theme);
            dynamicMaterial.SetShaderParameter(Param_moon_phase, MoonPhaseNow / 8f);
            _sunEngineMaterial = null;
            _moonPhaseMaterial = null;
            _dynamicSky ??= new Engine_DynamicSkyDriver();
            if (LightingGdbs.Count != 0 &&
                Engine_EnvironmentTheme.TryExtractWeather(LightingGdbs, out WeatherTheme dynamicWeather))
            {
                _dynamicSky.FollowTheme(dynamicWeather);
            }

            Vector2 wind = Refii.Models.Engine_MdlMaterial.WindDirection;
            Engine_DynamicSky.ApplyWind(dynamicMaterial, new Vector2(-wind.X, wind.Y));
            _dynamicSky.SetWind(new Vector2(-wind.X, wind.Y));
        }

        if (LightingGdbs.Count == 0 ||
            !Engine_ThemeTimeline.TryExtractLightingBlended(
                LightingGdbs, stepStartTime, out LightingTheme lightingTheme))
        {
            return;
        }

        _lightingTheme = lightingTheme;
        if (Engine_ThemeTimeline.TryExtractLightingBlended(
                LightingGdbs, stepEndTime, out LightingTheme lightingEnd))
        {
            _lightingStepEnd = lightingEnd;
        }

        // THE PAINTED LAYERS' OWN DAY SETS, at both ends of the step. Folded over the level day
        // set every frame by weight (LightingNow). A hash the chain cannot resolve is said once
        // and remembered as null, so walking into it does not re-evaluate every frame.
        _paintedThemes.Clear();
        if (Painted is { Any: true } painted)
        {
            bool envThemes = Engine_EnvironmentTheme.CarriesEnvThemes(LightingGdbs);
            foreach (Refii.Lighting.Engine_PaintedDaySets.Layer layer in painted.Layers)
            {
                // A Fable 3 layer fades on its own theme's times (Engine_PaintedDaySets.Layer).
                if (envThemes && layer.BlendInSeconds is null &&
                    Engine_EnvThemeFile.TryMapTheme(layer.Hash, out Engine_EnvThemeFile paintedFile, out string paintedName))
                {
                    layer.BlendInSeconds = paintedFile.FadeInTime;
                    layer.BlendOutSeconds = paintedFile.FadeOutTime;
                    GD.Print($"[painted] day set 0x{layer.Hash:X8} is the map's {paintedName}: fade in/out " +
                        $"{paintedFile.FadeInTime:0.#}/{paintedFile.FadeOutTime:0.#} s");
                }

                if (Engine_ThemeTimeline.TryExtractLightingBlended(
                        LightingGdbs, stepStartTime, layer.Hash, out LightingTheme paintedStart))
                {
                    _paintedThemes[layer.Hash] = (paintedStart,
                        Engine_ThemeTimeline.TryExtractLightingBlended(
                            LightingGdbs, stepEndTime, layer.Hash, out LightingTheme paintedEnd)
                            ? paintedEnd
                            : null);
                }
                else
                {
                    _paintedThemes[layer.Hash] = null;
                    if (_paintedUnresolved.Add(layer.Hash))
                    {
                        GD.Print(envThemes
                            ? $"[painted] day set 0x{layer.Hash:X8} is painted but no EnvironmentThemeMap.txt entry loads for it"
                            : $"[painted] day set 0x{layer.Hash:X8} is painted but no loaded gdb states it");
                    }
                }
            }
        }

        LightingFrame lighting = Engine_LightingFrame.Evaluate(Theme, LightingNow(w) ?? lightingTheme, frame);
        Lighting = lighting;

        if (Environment is not null)
        {
            Engine_LevelLighting.ConfigureEnvironment(Environment, lighting);
        }

        DirectionalLight3D? sun = ResolveSun();
        if (sun is not null)
        {
            Engine_LevelLighting.UpdateSun(sun, lighting);

            // DOES THE LIGHT AGREE WITH THE DISC? Reported once, in WORLD space, because that is
            // the only space where the question is answerable.
            //
            // Both the sun disc and this light derive from the same stated SunDirection but reach
            // the screen through different sign conventions — the celestial elements log +0.44 in X
            // where the sky frame states -0.44 — and each may or may not sit under the level root's
            // Scale(-1, 1, 1). On paper the two cancel; the reported symptom is that they do not.
            // Reading the two nodes' actual global transforms settles it without guessing, and a
            // sign flipped on a hunch is a coin toss that would look like a fix either way.
            //
            // EXPECTED: `travel` is the direction light moves, so it should be the NEGATION of
            // `disc` (the direction toward the sun). A dot near -1 is correct; near +1 means the
            // light arrives from precisely the wrong side.
            if (!_reportedSunAgreement && sun.IsInsideTree())
            {
                Vector3 travel = -sun.GlobalTransform.Basis.Column2;
                Node3D? discOwner = ResolveCelestialNode();
                Node3D? disc = discOwner?.GetNodeOrNull<Node3D>(Path_SunDisc);

                if (disc is not null)
                {
                    _reportedSunAgreement = true;

                    // AGAINST THE RIG, NOT THE DISC. `UpdateSun` consumes the LIGHTING frame's
                    // direction, and the two are deliberately different quantities:
                    //
                    //   - the light rig turns on LightRigXYRotation alone
                    //   - the visible disc adds SunAxisXYRotationOffset and SunAxisZOffset
                    //
                    // Measured across the shipped themes they disagree on 209 of 348 samples, worst
                    // case 156.5 degrees — so a scene lit from almost opposite the visible sun can
                    // be entirely faithful. Comparing against the disc would mean "fixing" the rig
                    // until it matched, destroying a separation the game has on purpose.
                    Vector3 rig = new(
                        lighting.SunDirection[0],
                        lighting.SunDirection[1],
                        lighting.SunDirection[2]);

                    Vector3 discDir = new(
                        frame.SunDirection[0], frame.SunDirection[1], frame.SunDirection[2]);

                    rig = rig.LengthSquared() > 1e-8f ? rig.Normalized() : Vector3.Up;
                    discDir = discDir.LengthSquared() > 1e-8f ? discDir.Normalized() : Vector3.Up;

                    GD.Print(
                        $"[lighting] sun agreement: rig={rig} travel={travel} " +
                        $"rigDot={travel.Dot(rig):0.000} (expect -1.0; anything else is OUR bug) " +
                        $"| disc={discDir} rigVsDisc={Mathf.RadToDeg(rig.AngleTo(discDir)):0.0}deg " +
                        "(expected to differ; the game lights from the rig, not the disc)");
                }
            }
        }

        ulong instanceMark = Time.GetTicksUsec();
        RelightIfDialMoved(lighting);
        _msInstances = SinceMs(ref instanceMark);
    }

    private void FollowSkyChoice()
    {
        if (Theme is null || Environment?.Sky is not { } sky)
        {
            return;
        }

        bool wanted = Engine_DynamicSky.Enabled;
        if (wanted == SkyIsDynamic)
        {
            return;
        }

        SkyFrame frame = Engine_SkyFrame.Evaluate(Theme, _dayFraction);
        var shader = GD.Load<Shader>(
            wanted ? Engine_DynamicSky.ShaderPath : Engine_SkyEnvironment.ShaderPath);
        if (shader is null)
        {
            return;
        }

        if (wanted)
        {
            Engine_DynamicSky.EnsureGlobals();
        }

        var material = new ShaderMaterial { Shader = shader };
        Engine_SkyEnvironment.ApplyFrame(material, frame, Theme);
        if (wanted)
        {
            WeatherTheme weather = new();
            if (LightingGdbs.Count != 0)
            {
                Engine_EnvironmentTheme.TryExtractWeather(LightingGdbs, out weather);
            }

            Engine_DynamicSky.Prime(material, frame, Theme, weather);
        }

        sky.SkyMaterial = material;
        _dynamicSky = null;
        _dynamicThunder?.Bind(null);
        _lastMoon = new Vector3(float.NaN, 0, 0);

        Node? parent = GetParent();
        if (parent is not null)
        {
            if (parent.GetNodeOrNull<Node3D>(Path_Clouds) is { } clouds)
            {
                bool vis = !(wanted && Engine_DynamicSky.HideGameClouds);
                if (clouds.Visible != vis) clouds.Visible = vis;
            }

            if (parent.GetNodeOrNull<Node3D>(Path_Celestial) is { } celestial)
            {
                bool vis = !(wanted && Engine_DynamicSky.HideGameCelestial);
                if (celestial.Visible != vis) celestial.Visible = vis;
            }

            if (parent.GetNodeOrNull<Node3D>(Path_Weather) is { } weatherNode)
            {
                bool vis = !(wanted && Engine_DynamicSky.HideGameWeather);
                if (weatherNode.Visible != vis) weatherNode.Visible = vis;
                weatherNode.SetProcess(vis && !Refii.Models.Engine_ClassicMaterial.Active);
            }

            Engine_DynamicPrecipitation? precipitation =
                parent.GetNodeOrNull<Engine_DynamicPrecipitation>(Path_Precipitation);
            if (wanted && precipitation is null && Engine_DynamicPrecipitation.Build() is { } built)
            {
                parent.AddChild(built);
            }
            else if (!wanted && precipitation is not null && precipitation.Visible)
            {
                precipitation.Visible = false;
            }
        }

        if (!wanted && Environment is not null)
        {
            Environment.FogEnabled = false;
        }

        GD.Print($"[dynamic-sky] live switch: sky is now {(wanted ? "dynamic" : "the Fable dome")}");
        Reevaluate();
    }

    private ToneMapTheme? WithGuestThemes(ToneMapTheme? baseTheme, bool baseIsGuestFolded)
    {
        if (baseTheme is null || baseIsGuestFolded || !GuestOverrideActive)
        {
            if (baseIsGuestFolded || !GuestOverrideActive)
            {
                _hasGuestThemeLayers = false;
                _lastGuestThemeFrame = uint.MaxValue;
            }
            return baseTheme;
        }

        RefreshGuestLayers();
        if (_guestIsEnvThemes)
        {
            _guestBlend ??= new ToneMapTheme();
            return ComposeGuestToneStack(baseTheme, _guestStackLayers, _guestBlend);
        }

        _guestScripted ??= new ToneMapTheme();
        ToneMapTheme composed = ComposeGuestToneLayer(baseTheme, _guestBlendLayers, _guestScripted);
        _guestBlend ??= new ToneMapTheme();
        return ComposeGuestToneLayer(composed, _guestStackLayers, _guestBlend);
    }

    private WaterTheme WaterNow(float w)
    {
        WaterTheme now = _waterStepStart is { } waterStart
            ? (_waterStepEnd is { } waterEnd && w > 0f
                ? Engine_ThemeTimeline.BlendWaterInto(waterStart, waterEnd, w, _waterBlended)
                : waterStart)
            : WaterTheme.Default;

        if (Painted is { Any: true } painted)
        {
            bool anyPainted = false;
            foreach (Refii.Lighting.Engine_PaintedDaySets.Layer layer in painted.Layers)
            {
                if (layer.Weight > 0f &&
                    _paintedWaterThemes.TryGetValue(layer.Hash, out var stated) && stated is { } pair)
                {
                    WaterTheme layerNow = pair.End is { } layerEnd && w > 0f
                        ? Engine_ThemeTimeline.BlendWaterInto(pair.Start, layerEnd, w, _waterPaintedLayerBlend)
                        : pair.Start;
                    if (!anyPainted)
                    {
                        _waterPaintedBlend.CopyFrom(now);
                        anyPainted = true;
                    }
                    Engine_WaterTheme.FoldLayerInto(_waterPaintedBlend, layerNow, layer.Weight);
                }
            }
            if (anyPainted)
            {
                now = _waterPaintedBlend;
            }
        }

        return WithGuestWater(now);
    }

    private WaterTheme WithGuestWater(WaterTheme baseTheme)
    {
        if (!GuestOverrideActive || Refii.Core.Engine_RendererMode.ClassicActive)
        {
            return baseTheme;
        }

        RefreshGuestLayers();
        if (_guestBlendLayers.Count == 0 && _guestStackLayers.Count == 0)
        {
            return baseTheme;
        }

        _guestWaterScripted ??= new WaterTheme();
        _guestWaterBlend ??= new WaterTheme();
        if (_guestIsEnvThemes)
        {
            return FoldGuestWater(baseTheme, _guestStackLayers, envThemes: true, _guestWaterBlend);
        }

        WaterTheme mid = FoldGuestWater(baseTheme, _guestBlendLayers, envThemes: false, _guestWaterScripted);
        return FoldGuestWater(mid, _guestStackLayers, envThemes: false, _guestWaterBlend);
    }

    private WeatherTheme WithGuestWeather(WeatherTheme baseTheme)
    {
        if (!GuestOverrideActive || Refii.Core.Engine_RendererMode.ClassicActive)
        {
            return baseTheme;
        }

        RefreshGuestLayers();
        if (_guestBlendLayers.Count == 0 && _guestStackLayers.Count == 0)
        {
            return baseTheme;
        }

        _guestWeatherScripted ??= new WeatherTheme();
        _guestWeatherBlend ??= new WeatherTheme();
        if (_guestIsEnvThemes)
        {
            return FoldGuestWeather(baseTheme, _guestStackLayers, envThemes: true, _guestWeatherBlend);
        }

        WeatherTheme mid = FoldGuestWeather(baseTheme, _guestBlendLayers, envThemes: false, _guestWeatherScripted);
        return FoldGuestWeather(mid, _guestStackLayers, envThemes: false, _guestWeatherBlend);
    }

    private ToneMapTheme ComposeGuestToneStack(
        ToneMapTheme baseTheme, System.Collections.Generic.List<Refii.Host.HostBridge.GuestThemeLayer> layers,
        ToneMapTheme into)
    {
        bool any = false;
        foreach (Refii.Host.HostBridge.GuestThemeLayer layer in layers)
        {
            if (layer.Weight <= 0f || Engine_EnvThemeFile.IsLevelStackTheme(layer.RecordHash) ||
                GuestBundleFor(layer.RecordHash)?.ToneMap is not { } theme)
            {
                continue;
            }

            if (!any)
            {
                into.CopyFrom(baseTheme);
                any = true;
            }

            float weight = Mathf.Clamp(layer.Weight, 0f, 1f);
            for (int field = 0; field < ToneMapTheme.ParamCount; field++)
            {
                if (!theme.Present[field])
                {
                    continue;
                }

                into.V[field] = Mathf.Lerp(into.V[field], theme.V[field], weight);
                into.Present[field] = true;
            }
        }

        if (!any)
        {
            return baseTheme;
        }

        into.HasAny = true;
        return into;
    }

    private ToneMapTheme ComposeGuestToneLayer(
        ToneMapTheme baseTheme, System.Collections.Generic.List<Refii.Host.HostBridge.GuestThemeLayer> layers,
        ToneMapTheme into)
    {
        NormalizeGuestLayers(layers, envThemes: false, out float sum);
        if (sum <= 1e-4f)
        {
            return baseTheme;
        }

        float layerWeight = Mathf.Clamp(sum, 0f, 1f);
        into.CopyFrom(baseTheme);
        for (int field = 0; field < ToneMapTheme.ParamCount; field++)
        {
            float stated = 0f;
            float value = 0f;
            foreach (Refii.Host.HostBridge.GuestThemeLayer layer in layers)
            {
                if (layer.Weight <= 0f || GuestBundleFor(layer.RecordHash)?.ToneMap is not { } theme || !theme.Present[field])
                {
                    continue;
                }

                float share = layer.Weight / sum;
                stated += share;
                value += share * theme.V[field];
            }

            if (stated > 0f)
            {
                into.V[field] = Mathf.Lerp(baseTheme.V[field], value / stated, layerWeight * stated);
                into.Present[field] = true;
            }
        }

        into.HasAny = true;
        return into;
    }

    private SkyTheme FoldGuestSky(
        SkyTheme baseTheme, System.Collections.Generic.List<Refii.Host.HostBridge.GuestThemeLayer> layers,
        bool envThemes, SkyTheme into)
    {
        bool any = false;
        foreach (Refii.Host.HostBridge.GuestThemeLayer layer in layers)
        {
            if (layer.Weight <= 0f || (envThemes && Engine_EnvThemeFile.IsLevelStackTheme(layer.RecordHash)) ||
                GuestBundleFor(layer.RecordHash)?.Sky is not { HasAny: true } sky)
            {
                continue;
            }

            SkyTheme running = any ? into : baseTheme;
            SkyTheme folded = Engine_EnvironmentTheme.FoldPaintedSky(running, sky, Mathf.Clamp(layer.Weight, 0f, 1f));
            if (!ReferenceEquals(folded, running))
            {
                into.CopyFrom(folded);
                any = true;
            }
        }

        return any ? into : baseTheme;
    }

    private LightingTheme FoldGuestLighting(
        LightingTheme baseTheme, System.Collections.Generic.List<Refii.Host.HostBridge.GuestThemeLayer> layers,
        bool envThemes, LightingTheme into)
    {
        bool any = false;
        foreach (Refii.Host.HostBridge.GuestThemeLayer layer in layers)
        {
            if (layer.Weight <= 0f || (envThemes && Engine_EnvThemeFile.IsLevelStackTheme(layer.RecordHash)) ||
                GuestBundleFor(layer.RecordHash)?.Lighting is not { HasAny: true } lit)
            {
                continue;
            }

            LightingTheme running = any ? into : baseTheme;
            into.CopyFrom(Engine_LightingTheme.FoldPainted(running, lit, Mathf.Clamp(layer.Weight, 0f, 1f)));
            any = true;
        }

        return any ? into : baseTheme;
    }

    private WaterTheme FoldGuestWater(
        WaterTheme baseTheme, System.Collections.Generic.List<Refii.Host.HostBridge.GuestThemeLayer> layers,
        bool envThemes, WaterTheme into)
    {
        bool any = false;
        foreach (Refii.Host.HostBridge.GuestThemeLayer layer in layers)
        {
            if (layer.Weight <= 0f || (envThemes && Engine_EnvThemeFile.IsLevelStackTheme(layer.RecordHash)) ||
                GuestBundleFor(layer.RecordHash)?.Water is not { HasAny: true } water)
            {
                continue;
            }

            if (!any)
            {
                into.CopyFrom(baseTheme);
                any = true;
            }

            Engine_WaterTheme.FoldLayerInto(into, water, layer.Weight);
        }

        return any ? into : baseTheme;
    }

    private CloudTheme FoldGuestClouds(
        CloudTheme baseTheme, System.Collections.Generic.List<Refii.Host.HostBridge.GuestThemeLayer> layers,
        bool envThemes, CloudTheme into)
    {
        bool any = false;
        foreach (Refii.Host.HostBridge.GuestThemeLayer layer in layers)
        {
            if (layer.Weight <= 0f || (envThemes && Engine_EnvThemeFile.IsLevelStackTheme(layer.RecordHash)) ||
                GuestBundleFor(layer.RecordHash)?.Clouds is not { HasAny: true } clouds)
            {
                continue;
            }

            CloudTheme running = any ? into : baseTheme;
            into.CopyFrom(Engine_ThemeTimeline.BlendClouds(running, clouds, Mathf.Clamp(layer.Weight, 0f, 1f)));
            any = true;
        }

        return any ? into : baseTheme;
    }

    private WeatherTheme FoldGuestWeather(
        WeatherTheme baseTheme, System.Collections.Generic.List<Refii.Host.HostBridge.GuestThemeLayer> layers,
        bool envThemes, WeatherTheme into)
    {
        bool any = false;
        foreach (Refii.Host.HostBridge.GuestThemeLayer layer in layers)
        {
            if (layer.Weight <= 0f || (envThemes && Engine_EnvThemeFile.IsLevelStackTheme(layer.RecordHash)) ||
                GuestBundleFor(layer.RecordHash)?.Weather is not { HasAny: true } weather)
            {
                continue;
            }

            if (!any)
            {
                into.CopyFrom(baseTheme);
                any = true;
            }

            float w = Mathf.Clamp(layer.Weight, 0f, 1f);
            if (weather.HasRain)
            {
                into.HasRain = true;
                into.RainDensity = Mathf.Lerp(into.RainDensity, weather.RainDensity, w);
                into.RainSize = Mathf.Lerp(into.RainSize, weather.RainSize, w);
            }
            if (weather.HasSnow)
            {
                into.HasSnow = true;
                into.SnowFallSpeed = Mathf.Lerp(into.SnowFallSpeed, weather.SnowFallSpeed, w);
                into.SnowSize = Mathf.Lerp(into.SnowSize, weather.SnowSize, w);
            }
            if (weather.HasWind)
            {
                into.HasWind = true;
                into.WindStrengthMin = Mathf.Lerp(into.WindStrengthMin, weather.WindStrengthMin, w);
                into.WindStrengthMax = Mathf.Lerp(into.WindStrengthMax, weather.WindStrengthMax, w);
                into.WindStrengthVariation = Mathf.Lerp(into.WindStrengthVariation, weather.WindStrengthVariation, w);
                into.WindXyRotationMin = Mathf.Lerp(into.WindXyRotationMin, weather.WindXyRotationMin, w);
                into.WindXyRotationMax = Mathf.Lerp(into.WindXyRotationMax, weather.WindXyRotationMax, w);
                into.WindElevationMin = Mathf.Lerp(into.WindElevationMin, weather.WindElevationMin, w);
                into.WindElevationMax = Mathf.Lerp(into.WindElevationMax, weather.WindElevationMax, w);
                into.WindChangeFrequency = Mathf.Lerp(into.WindChangeFrequency, weather.WindChangeFrequency, w);
                into.WindChangeDuration = Mathf.Lerp(into.WindChangeDuration, weather.WindChangeDuration, w);
                into.WindDirectionVariation = Mathf.Lerp(into.WindDirectionVariation, weather.WindDirectionVariation, w);
            }
            if (weather.HasGroundMist)
            {
                into.HasGroundMist = true;
                into.GroundMistStrength = Mathf.Lerp(into.GroundMistStrength, weather.GroundMistStrength, w);
            }
            into.HasAny = true;
        }

        return any ? into : baseTheme;
    }

    private GuestThemeBundle? GuestBundleFor(uint recordHash)
    {
        if (Engine_EnvironmentTheme.CarriesEnvThemes(LightingGdbs))
        {
            if (!_guestLayerFiles.TryGetValue(recordHash, out Engine_EnvThemeFile? file))
            {
                file = Engine_EnvThemeFile.TryMapTheme(recordHash, out Engine_EnvThemeFile mapped, out string name)
                    ? mapped
                    : null;
                _guestLayerFiles[recordHash] = file;
                GD.Print(file is null
                    ? $"[postfx] guest pushed theme {recordHash:X8}: no EnvironmentThemeMap.txt entry loads for it, not blended"
                    : $"[postfx] guest pushed theme {recordHash:X8} is the map's {name}: unified themes follow its keys");
            }

            if (file is null)
            {
                return null;
            }

            int dayStep = Math.Clamp((int)(_dayFraction * 288f), 0, 287);
            if (!_guestBundles.TryGetValue(recordHash, out GuestThemeBundle? bundle) || bundle is null)
            {
                bundle = new GuestThemeBundle();
                _guestBundles[recordHash] = bundle;
            }

            if (bundle.DayStep != dayStep)
            {
                bundle.DayStep = dayStep;
                bundle.ToneMap ??= new ToneMapTheme();
                if (!Engine_EnvironmentTheme.TryExtractToneMapEnvTheme(file, _dayFraction, bundle.ToneMap))
                {
                    bundle.ToneMap.HasAny = false;
                }
                bundle.Sky ??= new SkyTheme();
                Engine_EnvironmentTheme.TryExtractSkyEnvTheme(file, _dayFraction, bundle.Sky);
                bundle.Lighting ??= new LightingTheme();
                Engine_LightingTheme.TryExtractEnvTheme(file, _dayFraction, bundle.Lighting);
                bundle.Water ??= new WaterTheme();
                if (!Engine_WaterTheme.TryExtractEnvTheme(file, _dayFraction, bundle.Water))
                {
                    bundle.Water.HasAny = false;
                }
                bundle.Clouds ??= new CloudTheme();
                Engine_EnvironmentTheme.TryExtractCloudsEnvTheme(file, _dayFraction, bundle.Clouds);
                bundle.Weather ??= new WeatherTheme();
                Engine_EnvironmentTheme.TryExtractWeatherEnvTheme(file, _dayFraction, bundle.Weather);
            }

            return bundle;
        }

        if (!_guestBundles.TryGetValue(recordHash, out GuestThemeBundle? cachedBundle))
        {
            cachedBundle = new GuestThemeBundle
            {
                ToneMap = Engine_EnvironmentTheme.TryExtractToneMapRecord(LightingGdbs, recordHash, out ToneMapTheme statedTone)
                    ? statedTone : null,
                Sky = Engine_EnvironmentTheme.TryExtractSkyRecord(LightingGdbs, recordHash, out SkyTheme statedSky)
                    ? statedSky : null,
                Lighting = Engine_LightingTheme.TryExtractRecord(LightingGdbs, recordHash, out LightingTheme statedLit)
                    ? statedLit : null,
                Water = Engine_WaterTheme.TryExtractRecord(LightingGdbs, recordHash, out WaterTheme statedWater)
                    ? statedWater : null,
                Clouds = Engine_EnvironmentTheme.TryExtractCloudsRecord(LightingGdbs, recordHash, out CloudTheme statedClouds)
                    ? statedClouds : null,
                Weather = Engine_EnvironmentTheme.TryExtractWeatherRecord(LightingGdbs, recordHash, out WeatherTheme statedWeather)
                    ? statedWeather : null,
            };
            bool any = cachedBundle.ToneMap is not null || cachedBundle.Sky is not null ||
                       cachedBundle.Lighting is not null || cachedBundle.Water is not null ||
                       cachedBundle.Clouds is not null || cachedBundle.Weather is not null;
            _guestBundles[recordHash] = any ? cachedBundle : null;
            GD.Print(!any
                ? $"[postfx] guest pushed theme {recordHash:X8}: not in the lighting GDBs, not blended"
                : $"[postfx] guest pushed theme {recordHash:X8}: extracted unified overrides");
        }

        return cachedBundle;
    }

    private void SyncEditorCompositor()
    {
        if (!Engine.IsEditorHint())
        {
            return;
        }

        Camera3D? camera = ResolveCamera();
        if (camera is null || !GodotObject.IsInstanceValid(camera))
        {
            return;
        }

        if (_editorCamera is not null && !ReferenceEquals(camera, _editorCamera))
        {
            DetachEditorCompositor();
        }

        _editorCompositor ??= Engine_LevelLighting.BuildCompositor();
        if (_editorCompositor is null)
        {
            return;
        }
        // The editor's view needs its depth pre-pass as the game's does; ownerless, so it is
        // never saved into the scene.
        if (GetParent() is Node3D level)
        {
            Engine_DepthPrepassMarker.Attach(level);
        }

        if (camera.Compositor != _editorCompositor)
        {
            camera.Compositor = _editorCompositor;
        }

        _editorCamera = camera;
    }

    private bool EnsureTheme()
    {
        if (Theme is not null && LightingGdbs.Count != 0)
        {
            return true;
        }

        List<byte[]> chain = Engine_SkyEnvironment.BuildGdbChain(
            LevelGdbPath, Engine_BnkMeshLoader.ReadBytes);
        if (chain.Count == 0)
        {
            return Theme is not null;
        }

        if (Theme is null)
        {
            if (!Engine_EnvironmentTheme.TryExtractSky(chain, out SkyTheme sky))
            {
                return false;
            }

            Theme = sky;
        }

        if (LightingGdbs.Count == 0)
        {
            LightingGdbs.AddRange(chain);
        }

        return true;
    }

}
