using System;
using System.Collections.Generic;
using Godot;
using Refii.Core;
using Refii.Textures;

namespace Refii.Level;

public static class Engine_WaterMaterial
{
    private static readonly StringName BetaMieName = "beta_mie";
    private static readonly StringName BetaRayleighName = "beta_rayleigh";
    private static readonly StringName CoastalSurfName = "coastal_surf";
    private static readonly StringName GuestWaterName = "guest_water";
    private static readonly StringName HasDomeName = "has_dome";
    private static readonly StringName HasNormalMapBName = "has_normal_map_b";
    private static readonly StringName HasWaterMaskName = "has_water_mask";
    private static readonly StringName HorizonDistanceName = "horizon_distance";
    private static readonly StringName NormalMapBName = "normal_map_b";
    private static readonly StringName NormalMapBlendName = "normal_map_blend";
    private static readonly StringName NormalMapName = "normal_map";
    private static readonly StringName WaterQualityTierName = "water_quality_tier";
    private static readonly StringName WBiasName = "w_bias";
    private static readonly StringName WDeepName = "w_deep";
    private static readonly StringName WEdgeName = "w_edge";
    private static readonly StringName WGlitName = "w_glit";
    private static readonly StringName WMaskBoundsName = "w_mask_bounds";
    private static readonly StringName WPhaseName = "w_phase";
    private static readonly StringName WFoamPhaseName = "w_foam_phase";
    private static readonly StringName WFoamTimeName = "w_foam_time";
    private static readonly StringName WReflpName = "w_reflp";
    private static readonly StringName WScaleName = "w_scale";
    private static readonly StringName WSpeedName = "w_speed";
    private static readonly StringName WSurfaceName = "w_surface";
    private static readonly StringName WaterMaskName = "water_mask";
    private static readonly StringName FoamTexName = "foam_tex";
    private static readonly StringName WRipplesAName = "w_ripples_a";
    private static readonly StringName WRipplesBName = "w_ripples_b";
    private static readonly StringName WWader0Name = "w_wader0";
    private static readonly StringName WWader1Name = "w_wader1";
    private static readonly StringName WWader0VelName = "w_wader0_vel";
    private static readonly StringName WWader1VelName = "w_wader1_vel";
    private static readonly StringName WRippleClockName = "w_ripple_clock";
    private static readonly StringName WHasWakesName = "w_has_wakes";
    private static readonly StringName WCelestialName = "w_celestial";
    private static readonly StringName WCelestialDirName = "w_celestial_dir";
    private static readonly StringName VistaOceanName = Engine_LevelScene.VistaOceanNodeName;

    public const string ShaderPath = "res://src/Engine/level/water/water.gdshader";

    private static readonly object StateGate = new();
    private static readonly Dictionary<uint, Texture2D?> ThemeNormals = new();
    private static readonly List<WeakReference<ShaderMaterial>> TrackedMaterials = new();

    /// <summary>Drops region-scoped water material/texture caches without disposing borrowed GPU resources.</summary>
    public static void ClearRegionCaches()
    {
        lock (StateGate)
        {
            ThemeNormals.Clear();
            TrackedMaterials.Clear();
        }
        CachedUniqueEntries.Clear();
        UniqueIndexScratch.Clear();
        Array.Clear(_cachedUniqueMaterials, 0, _cachedUniqueMaterials.Length);
        _cachedUniqueMaterialCount = 0;
        _cachedWaterInstanceId = 0ul;
        _cachedWaterChildCount = -1;
    }
    private static bool _initialized;
    private static int _checkedGeneration = int.MinValue;
    private static WaterQualityTier _currentQuality = WaterQualityTier.Balanced;

    public static WaterQualityTier CurrentQuality
    {
        get
        {
            EnsureInitialized();
            return _currentQuality;
        }
    }

    public static bool GuestMode =>
        OS.GetEnvironment("REFII_WATER").Equals("guest", StringComparison.OrdinalIgnoreCase);

    public delegate byte[]? ReadAsset(string virtualPath);

    public delegate string? FindByName(string fileName);

    private static void EnsureInitialized()
    {
        lock (StateGate)
        {
            if (_initialized)
            {
                return;
            }

            _initialized = true;
            _currentQuality = Engine_WaterQuality.ResolveFromValues(
                Engine_RefiiConfig.Read(out _),
                Refii.Core.Engine_Platform.IsMobileRenderer);
            _checkedGeneration = Engine_Switches.Generation;

            Engine_RefiiConfig.OnConfigChanged += static (name, _) =>
            {
                if (string.Equals(name, Engine_WaterQuality.CVarName, StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(name, Refii.Launcher.Core.GraphicsPresets.Key, StringComparison.OrdinalIgnoreCase))
                {
                    lock (StateGate)
                    {
                        _checkedGeneration = int.MinValue;
                    }

                    if (Engine_ServerSyncs.OnMainThread)
                    {
                        SyncConfigIfNeeded();
                    }
                }
            };
        }
    }

    /// <summary>
    /// Refreshes <see cref="CurrentQuality"/> when <c>refii.toml</c> or a live CVar changes, pushing
    /// the updated <c>water_quality_tier</c> to tracked materials and notifying <see cref="Engine_WaterReflection"/>.
    /// </summary>
    public static void SyncConfigIfNeeded()
    {
        EnsureInitialized();
        int gen = Engine_Switches.Generation;
        if (gen == System.Threading.Volatile.Read(ref _checkedGeneration))
        {
            return;
        }

        WaterQualityTier next = Engine_WaterQuality.ResolveFromValues(
            Engine_RefiiConfig.Read(out _),
            Refii.Core.Engine_Platform.IsMobileRenderer);

        bool changed;
        lock (StateGate)
        {
            _checkedGeneration = gen;
            changed = next != _currentQuality;
            _currentQuality = next;
        }

        if (!changed)
        {
            return;
        }

        int tierValue = (int)next;
        bool lowShader = !GuestMode && next == WaterQualityTier.Low;
        Shader? targetShader = Engine_WaterZenith.Load(ShaderPath, lowShader);
        lock (StateGate)
        {
            for (int i = TrackedMaterials.Count - 1; i >= 0; i--)
            {
                if (!TrackedMaterials[i].TryGetTarget(out ShaderMaterial? mat) ||
                    !GodotObject.IsInstanceValid(mat))
                {
                    TrackedMaterials.RemoveAt(i);
                    continue;
                }

                if (targetShader is not null && !ReferenceEquals(mat.Shader, targetShader))
                {
                    mat.Shader = targetShader;
                }

                Phase phase = Phases.GetOrCreateValue(mat);
                if (phase.QualityTier != tierValue)
                {
                    phase.QualityTier = tierValue;
                    mat.SetShaderParameter(WaterQualityTierName, tierValue);
                }
            }
        }

        Engine_WaterReflection.SyncAllQuality();
    }

    public static ShaderMaterial? Build(
        WaterBody body, ReadAsset read, FindByName? findByName, out string error, bool coastalSurf = false)
    {
        error = string.Empty;
        EnsureInitialized();

        bool lowShader = !GuestMode && CurrentQuality == WaterQualityTier.Low;
        var shader = Engine_WaterZenith.Load(ShaderPath, lowShader);
        if (shader is null)
        {
            error = $"water shader missing at {ShaderPath}";
            return null;
        }

        var material = new ShaderMaterial { Shader = shader };

        if (GuestMode)
        {
            material.SetShaderParameter(GuestWaterName, true);
        }

        Texture2D? normalMap = LoadTexture(body.NormalMapPath, read, findByName);
        if (normalMap is not null)
        {
            material.SetShaderParameter(NormalMapName, normalMap);
        }
        else
        {
            // SAY SO. Without the wave normals this shader has nothing left that varies across the
            // surface — the reflection is sampled through an unperturbed normal, the glint's
            // half-vector never moves, and the body renders as a flat sheet of sky colour. That
            // reads as "the water shader is wrong" rather than as one missing texture.
            //
            // The path being EMPTY is the case that was invisible: `LoadTexture` returns null
            // before its own "not found" print when there is nothing to look for, so a body that
            // states no normal map at all produced silence and a flat surface.
            GD.Print(
                body.NormalMapPath is { Length: > 0 } stated
                    ? $"[water] no normal map bound; stated path was '{stated}'"
                    : "[water] no normal map bound; the body states no NormalMapPath at all");
        }

        Phase phase = Phases.GetOrCreateValue(material);
        phase.FallbackNormal = normalMap;
        phase.ReadFallback = read;

        int tierValue = (int)CurrentQuality;
        phase.QualityTier = tierValue;
        material.SetShaderParameter(WaterQualityTierName, tierValue);
        material.SetShaderParameter(CoastalSurfName, coastalSurf);
        if (!GuestMode && Engine_WaterFoamTexture.Get() is { } foamTexture)
        {
            material.SetShaderParameter(FoamTexName, foamTexture);
        }

        Apply(material, WaterTheme.Default);

        // THE SHORELINE. Built once here rather than per frame: the coverage is authored geometry
        // and never moves, so only the ramp that reads it moves with time of day.
        //
        // A body with no usable tiles keeps `has_water_mask` false and stays opaque, which is the
        // guest's own empty-mask behaviour — water everywhere — rather than a fade invented from
        // whatever geometry happens to be nearby.
        Engine_WaterMask.Mask? mask = Engine_WaterMask.TryBuild(body, perTile: true);
        if (mask is { } built)
        {
            material.SetShaderParameter(WaterMaskName, built.Texture);
            material.SetShaderParameter(WMaskBoundsName, built.Bounds);
            material.SetShaderParameter(HasWaterMaskName, true);
        }

        lock (StateGate)
        {
            TrackedMaterials.Add(new WeakReference<ShaderMaterial>(material));
        }

        // NO SUN HERE. It used to be a hardcoded (0.3, 0.7, 0.5) with a colour ramped off its own
        // Y, which fixed the glint in one corner of every lake for the whole day. The main light
        // is stated per frame and arrives as an instance parameter from
        // Engine_LevelBakedLighting.ApplyInstanceLighting, which is the same path the props' bake
        // takes and the same light Engine_LevelLighting.UpdateSun aims — see the shader for the
        // upload that proves the water draw reads that light and no other.
        return material;
    }

    private sealed class Phase
    {
        public Vector4 Speed;
        public Vector4 Value;
        public Vector4 FoamPhase;
        public double FoamTime;
        public bool HasTheme;
        public Vector4 Bias;
        public Vector4 Scale;
        public Vector4 Surface;
        public Vector4 Deep;
        public Vector4 Reflp;
        public Vector4 Glit;
        public Vector4 Edge;
        public Texture2D? FallbackNormal;
        public ReadAsset? ReadFallback;
        public uint ThemeNormalHash;
        public uint ThemeNormalHash1;
        public float ThemeNormalBlend;
        public uint BoundHash0 = uint.MaxValue;
        public uint BoundHash1 = uint.MaxValue;
        public float BoundBlend = -1f;
        public bool BoundHasB;
        public Vector3 BetaRayleigh = new(float.NaN, 0f, 0f);
        public Vector3 BetaMie = new(float.NaN, 0f, 0f);
        public float HorizonDistance = float.NaN;
        public bool HasDome;
        public int QualityTier = -1;
        public readonly WaterWakeRingBuffer Wakes = new();
        public bool HadActiveWakes;
        public Vector4 Celestial = new(float.NaN, 0f, 0f, 0f);
        public Vector3 CelestialDir = new(float.NaN, 0f, 0f);
        public Aabb CombinedLocalBounds;
        public bool HasCombinedLocalBounds;
    }

    private struct UniqueWaterEntry
    {
        public ShaderMaterial Material;
        public MeshInstance3D RepresentativeMesh;
        public Aabb CombinedLocalBounds;
        public bool IsVistaOcean;
    }

    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<ShaderMaterial, Phase> Phases = new();
    private static readonly List<UniqueWaterEntry> CachedUniqueEntries = new(8);
    private static readonly Dictionary<ShaderMaterial, int> UniqueIndexScratch = new(8);
    private static ShaderMaterial[] _cachedUniqueMaterials = new ShaderMaterial[8];
    private static int _cachedUniqueMaterialCount;
    private static ulong _cachedWaterInstanceId;
    private static int _cachedWaterChildCount = -1;

    /// <summary>Records the combined local-space bounds of all chunks sharing <paramref name="material"/>.</summary>
    public static void SetBodyBounds(ShaderMaterial? material, Aabb localBodyBounds)
    {
        if (material is null)
        {
            return;
        }

        Phase phase = Phases.GetOrCreateValue(material);
        phase.CombinedLocalBounds = localBodyBounds;
        phase.HasCombinedLocalBounds = true;
    }

    private static int EnsureUniqueEntries(Node3D? water)
    {
        if (water is null || !GodotObject.IsInstanceValid(water))
        {
            return 0;
        }

        ulong waterId = water.GetInstanceId();
        int childCount = water.GetChildCount();
        bool cacheValid = waterId == _cachedWaterInstanceId && childCount == _cachedWaterChildCount;
        if (cacheValid)
        {
            for (int i = 0; i < CachedUniqueEntries.Count; i++)
            {
                UniqueWaterEntry existing = CachedUniqueEntries[i];
                if (!GodotObject.IsInstanceValid(existing.Material) ||
                    !GodotObject.IsInstanceValid(existing.RepresentativeMesh))
                {
                    cacheValid = false;
                    break;
                }
            }
        }

        if (cacheValid)
        {
            return CachedUniqueEntries.Count;
        }

        CachedUniqueEntries.Clear();
        UniqueIndexScratch.Clear();
        _cachedWaterInstanceId = waterId;
        _cachedWaterChildCount = childCount;

        // By index: GetChildren() allocates a Godot Array handle every call.
        for (int i = 0; i < childCount; i++)
        {
            if (water.GetChild(i) is not MeshInstance3D mesh ||
                mesh.MaterialOverride is not ShaderMaterial material ||
                !Phases.TryGetValue(material, out _))
            {
                continue;
            }

            Aabb chunkBounds = mesh.GetAabb();
            bool isVista = mesh.Name == VistaOceanName;
            if (!UniqueIndexScratch.TryGetValue(material, out int entryIndex))
            {
                entryIndex = CachedUniqueEntries.Count;
                UniqueIndexScratch[material] = entryIndex;
                CachedUniqueEntries.Add(new UniqueWaterEntry
                {
                    Material = material,
                    RepresentativeMesh = mesh,
                    CombinedLocalBounds = chunkBounds,
                    IsVistaOcean = isVista,
                });
            }
            else
            {
                UniqueWaterEntry merged = CachedUniqueEntries[entryIndex];
                merged.CombinedLocalBounds = merged.CombinedLocalBounds.Merge(chunkBounds);
                merged.IsVistaOcean &= isVista;
                CachedUniqueEntries[entryIndex] = merged;
            }
        }

        UniqueIndexScratch.Clear();
        int uniqueCount = CachedUniqueEntries.Count;
        if (uniqueCount > _cachedUniqueMaterials.Length)
        {
            _cachedUniqueMaterials = new ShaderMaterial[uniqueCount];
        }
        else if (uniqueCount < _cachedUniqueMaterialCount)
        {
            Array.Clear(_cachedUniqueMaterials, uniqueCount, _cachedUniqueMaterialCount - uniqueCount);
        }

        for (int i = 0; i < uniqueCount; i++)
        {
            _cachedUniqueMaterials[i] = CachedUniqueEntries[i].Material;
        }

        _cachedUniqueMaterialCount = uniqueCount;
        return uniqueCount;
    }

    /// <summary>
    /// Computes coherent dual-layer foam UV scroll velocities (in <c>v_local.xz</c> UV/s) aligned with
    /// the water body's authored normal-map drift (<paramref name="speed"/> / <paramref name="scale"/>).
    /// </summary>
    public static Vector4 ComputeFoamUvSpeed(Vector4 speed, Vector4 scale)
    {
        float s0 = MathF.Max(MathF.Abs(scale.X), 0.01f);
        float s1 = MathF.Max(MathF.Abs(scale.Z), 0.01f);
        // uv = local_xz * scale + phase => visual surface drift is -speed / scale.
        Vector2 v0 = new(-speed.X / s0, -speed.Y / s0);
        Vector2 v1 = new(-speed.Z / s1, -speed.W / s1);
        Vector2 flow = (v0 * 0.65f) + (v1 * 0.35f);
        float mag = flow.Length();
        if (!float.IsFinite(mag) || mag < 1e-4f)
        {
            flow = new Vector2(0.16f, -0.11f);
        }
        else
        {
            float clampedMag = Math.Clamp(mag, 0.16f, 0.65f);
            flow *= clampedMag / mag;
        }

        // Layer 0: uv0 = local_xz * 0.44 + foam_phase.xy => phase velocity = -flow * 0.44 drifts with +flow.
        Vector2 uvVel0 = -flow * 0.44f;

        // Layer 1: uv1 = (FOAM_ROT * local_xz * 0.93) + foam_phase.zw
        // GLSL mat2(vec2(0.80, 0.60), vec2(-0.60, 0.80)) * p = (0.80*px - 0.60*py, 0.60*px + 0.80*py).
        Vector2 perp = new(-flow.Y, flow.X);
        Vector2 flow1 = (flow * 0.68f) + (perp * 0.24f);
        Vector2 rotFlow1 = new(
            (0.80f * flow1.X) - (0.60f * flow1.Y),
            (0.60f * flow1.X) + (0.80f * flow1.Y));
        Vector2 uvVel1 = -rotFlow1 * 0.93f;
        return new Vector4(uvVel0.X, uvVel0.Y, uvVel1.X, uvVel1.Y);
    }

    /// <summary>
    /// Returns a cached zero-allocation span of unique registered <see cref="ShaderMaterial"/>s
    /// shared across chunks under <paramref name="water"/>.
    /// </summary>
    internal static ReadOnlySpan<ShaderMaterial> GetUniqueMaterials(Node3D? water)
    {
        int count = EnsureUniqueEntries(water);
        return count > 0 ? _cachedUniqueMaterials.AsSpan(0, count) : ReadOnlySpan<ShaderMaterial>.Empty;
    }

    /// <summary>
    /// Advances each unique water material's normal-map scroll by its current speed, syncs live
    /// theme normal maps, updates swimmer wakes across combined body bounds, and checks live
    /// quality switches. Main thread, once a frame.
    /// </summary>
    public static void AdvancePhases(Node3D? water, float delta)
    {
        SyncConfigIfNeeded();
        if (water is null)
        {
            return;
        }

        int uniqueCount = EnsureUniqueEntries(water);
        if (uniqueCount == 0)
        {
            return;
        }

        int tierValue = (int)CurrentQuality;
        bool advance = delta > 0f;
        bool sampleWakes = tierValue >= (int)WaterQualityTier.Balanced && !GuestMode;
        Span<WaderSample> waderCandidates = stackalloc WaderSample[8];
        int waderCandidateCount = 0;
        if (sampleWakes)
        {
            float wakeRadius = 36f * Math.Clamp(Engine_PropStreamer.ReadCullDistanceScale(), 0.25f, 2.0f);
            Camera3D? windowCam = water.GetViewport()?.GetCamera3D();
            IReadOnlyList<Camera3D> cams = Refii.Core.Engine_Views.Cameras(windowCam);
            if (cams.Count > 1)
            {
                waderCandidateCount = Refii.Game.GameEntities.CopyNearbyWaders(cams[0].GlobalPosition, wakeRadius, waderCandidates);
                if (waderCandidateCount < waderCandidates.Length)
                {
                    int added = Refii.Game.GameEntities.CopyNearbyWaders(
                        cams[1].GlobalPosition, wakeRadius, waderCandidates.Slice(waderCandidateCount));
                    waderCandidateCount += added;
                }
            }
            else
            {
                Vector3 eye = (cams.Count > 0 ? cams[0].GlobalPosition : (Vector3?)null)
                    ?? Refii.Game.GameEntities.HeroPosition
                    ?? Vector3.Zero;
                waderCandidateCount = Refii.Game.GameEntities.CopyNearbyWaders(eye, wakeRadius, waderCandidates);
            }
        }

        Span<WaderSample> bodyWaders = stackalloc WaderSample[8];

        for (int i = 0; i < uniqueCount; i++)
        {
            UniqueWaterEntry entry = CachedUniqueEntries[i];
            ShaderMaterial material = entry.Material;
            if (!Phases.TryGetValue(material, out Phase? phase))
            {
                continue;
            }

            if (phase.QualityTier != tierValue)
            {
                phase.QualityTier = tierValue;
                material.SetShaderParameter(WaterQualityTierName, tierValue);
            }

            FollowThemeNormal(material, phase);

            if (advance && phase.Speed != Vector4.Zero)
            {
                Vector4 v = phase.Value + (phase.Speed * delta);
                phase.Value = new Vector4(
                    v.X - Mathf.Floor(v.X),
                    v.Y - Mathf.Floor(v.Y),
                    v.Z - Mathf.Floor(v.Z),
                    v.W - Mathf.Floor(v.W));
                material.SetShaderParameter(WPhaseName, phase.Value);
            }

            if (advance)
            {
                Vector4 foamUvVel = ComputeFoamUvSpeed(phase.Speed, phase.Scale);
                Vector4 fv = phase.FoamPhase + (foamUvVel * delta);
                phase.FoamPhase = new Vector4(
                    fv.X - Mathf.Floor(fv.X),
                    fv.Y - Mathf.Floor(fv.Y),
                    fv.Z - Mathf.Floor(fv.Z),
                    fv.W - Mathf.Floor(fv.W));
                phase.FoamTime += delta;
                material.SetShaderParameter(WFoamPhaseName, phase.FoamPhase);
                material.SetShaderParameter(WFoamTimeName, (float)phase.FoamTime);
            }

            if (sampleWakes && !entry.IsVistaOcean)
            {
                int bodyWaderCount = 0;
                float waterY = 0f;
                if (waderCandidateCount > 0)
                {
                    Aabb localBounds = phase.HasCombinedLocalBounds ? phase.CombinedLocalBounds : entry.CombinedLocalBounds;
                    Aabb worldBounds = entry.RepresentativeMesh.GlobalTransform * localBounds;
                    Vector3 p0 = worldBounds.Position;
                    Vector3 p1 = worldBounds.End;
                    waterY = 0.5f * (p0.Y + p1.Y);
                    float minX = p0.X - 1f;
                    float maxX = p1.X + 1f;
                    float minZ = p0.Z - 1f;
                    float maxZ = p1.Z + 1f;
                    for (int w = 0; w < waderCandidateCount; w++)
                    {
                        WaderSample sample = waderCandidates[w];
                        Vector3 pos = sample.Position;
                        if (pos.X >= minX && pos.X <= maxX &&
                            pos.Z >= minZ && pos.Z <= maxZ &&
                            pos.Y >= (waterY - 2.1f) && pos.Y <= (waterY + 0.12f))
                        {
                            bodyWaders[bodyWaderCount++] = sample;
                        }
                    }
                }

                bool active = phase.Wakes.Step(
                    delta, bodyWaders[..bodyWaderCount], waterY,
                    out Projection ripplesA, out Projection ripplesB,
                    out Vector4 wader0, out Vector4 wader1,
                    out Vector4 wader0Vel, out Vector4 wader1Vel);
                if (active || phase.HadActiveWakes)
                {
                    if (phase.HadActiveWakes != active)
                    {
                        phase.HadActiveWakes = active;
                        material.SetShaderParameter(WHasWakesName, active);
                    }
                    material.SetShaderParameter(WRipplesAName, ripplesA);
                    material.SetShaderParameter(WRipplesBName, ripplesB);
                    material.SetShaderParameter(WWader0Name, wader0);
                    material.SetShaderParameter(WWader1Name, wader1);
                    material.SetShaderParameter(WWader0VelName, wader0Vel);
                    material.SetShaderParameter(WWader1VelName, wader1Vel);
                    material.SetShaderParameter(WRippleClockName, phase.Wakes.Clock);
                }
            }
            else if (phase.HadActiveWakes)
            {
                phase.HadActiveWakes = false;
                material.SetShaderParameter(WHasWakesName, false);
                material.SetShaderParameter(WRipplesAName, default(Projection));
                material.SetShaderParameter(WRipplesBName, default(Projection));
                material.SetShaderParameter(WWader0Name, Vector4.Zero);
                material.SetShaderParameter(WWader1Name, Vector4.Zero);
                material.SetShaderParameter(WWader0VelName, Vector4.Zero);
                material.SetShaderParameter(WWader1VelName, Vector4.Zero);
            }
        }
    }

    /// <summary>
    /// Updates active celestial disc angular sizing and world direction on each unique material under <paramref name="water"/>,
    /// writing shader parameters only when values change beyond a small epsilon.
    /// </summary>
    public static void ApplyCelestialToWater(Node3D? water, Vector4 celestial, Vector3 celestialDir)
    {
        ReadOnlySpan<ShaderMaterial> unique = GetUniqueMaterials(water);
        for (int i = 0; i < unique.Length; i++)
        {
            ApplyCelestial(unique[i], celestial, celestialDir);
        }
    }

    /// <summary>Updates active celestial disc parameters on <paramref name="material"/> only when changed.</summary>
    public static void ApplyCelestial(ShaderMaterial material, Vector4 celestial, Vector3 celestialDir)
    {
        Phase phase = Phases.GetOrCreateValue(material);
        if (float.IsNaN(phase.Celestial.X) || (phase.Celestial - celestial).LengthSquared() > 1e-8f)
        {
            phase.Celestial = celestial;
            material.SetShaderParameter(WCelestialName, celestial);
        }

        if (float.IsNaN(phase.CelestialDir.X) || (phase.CelestialDir - celestialDir).LengthSquared() > 1e-8f)
        {
            phase.CelestialDir = celestialDir;
            material.SetShaderParameter(WCelestialDirName, celestialDir);
        }
    }

    /// <summary>
    /// Updates atmosphere scattering uniforms on <paramref name="material"/> only when values changed.
    /// </summary>
    public static void ApplyAtmosphere(ShaderMaterial material, AtmosphereState state)
    {
        Phase phase = Phases.GetOrCreateValue(material);

        if (!phase.HasDome)
        {
            phase.HasDome = true;
            material.SetShaderParameter(HasDomeName, true);
        }

        var rayleigh = new Vector3(state.BetaRayleigh[0], state.BetaRayleigh[1], state.BetaRayleigh[2]);
        if (phase.BetaRayleigh != rayleigh)
        {
            phase.BetaRayleigh = rayleigh;
            material.SetShaderParameter(BetaRayleighName, rayleigh);
        }

        var mie = new Vector3(state.BetaMie[0], state.BetaMie[1], state.BetaMie[2]);
        if (phase.BetaMie != mie)
        {
            phase.BetaMie = mie;
            material.SetShaderParameter(BetaMieName, mie);
        }

        float horizon = Engine_SkyAtmosphere.HorizonDistance;
        if (phase.HorizonDistance != horizon)
        {
            phase.HorizonDistance = horizon;
            material.SetShaderParameter(HorizonDistanceName, horizon);
        }
    }

    public static void Apply(ShaderMaterial material, WaterTheme theme)
    {
        EnsureInitialized();
        Phase phase = Phases.GetOrCreateValue(material);
        bool first = !phase.HasTheme;

        phase.ThemeNormalHash = theme.HasNormalMap ? theme.NormalMapHash : 0u;
        phase.ThemeNormalHash1 = theme.HasNormalMap ? theme.NormalMapHash1 : 0u;
        phase.ThemeNormalBlend = theme.HasNormalMap ? theme.NormalMapBlend : 0f;
        int tierValue = (int)CurrentQuality;
        if (phase.QualityTier != tierValue)
        {
            phase.QualityTier = tierValue;
            material.SetShaderParameter(WaterQualityTierName, tierValue);
        }

        if (Engine_ServerSyncs.OnMainThread)
        {
            FollowThemeNormal(material, phase);
        }

        var bias = new Vector4(
            theme[WaterThemeParam.FresnelBias],
            theme[WaterThemeParam.ReflectionBias],
            theme[WaterThemeParam.NormalScale],
            theme[WaterThemeParam.MaxRefractionDistance]);
        if (first || phase.Bias != bias)
        {
            phase.Bias = bias;
            material.SetShaderParameter(WBiasName, bias);
        }

        var speed = new Vector4(
            theme[WaterThemeParam.NormalMapSpeed0X],
            theme[WaterThemeParam.NormalMapSpeed0Y],
            theme[WaterThemeParam.NormalMapSpeed1X],
            theme[WaterThemeParam.NormalMapSpeed1Y]);
        if (first || phase.Speed != speed)
        {
            phase.Speed = speed;
            material.SetShaderParameter(WSpeedName, speed);
        }

        float normalScale0 = theme[WaterThemeParam.NormalMapScale0];
        float normalScale1 = theme[WaterThemeParam.NormalMapScale1];
        var scale = new Vector4(normalScale0, normalScale0, normalScale1, normalScale1);
        if (first || phase.Scale != scale)
        {
            phase.Scale = scale;
            material.SetShaderParameter(WScaleName, scale);
        }

        var surface = new Vector4(
            theme[WaterThemeParam.ShallowR],
            theme[WaterThemeParam.ShallowG],
            theme[WaterThemeParam.ShallowB],
            0f);
        if (first || phase.Surface != surface)
        {
            phase.Surface = surface;
            material.SetShaderParameter(WSurfaceName, surface);
        }

        var deep = new Vector4(
            theme[WaterThemeParam.DeepR],
            theme[WaterThemeParam.DeepG],
            theme[WaterThemeParam.DeepB],
            theme[WaterThemeParam.ReflectionStrength]);
        if (first || phase.Deep != deep)
        {
            phase.Deep = deep;
            material.SetShaderParameter(WDeepName, deep);
        }

        var reflp = new Vector4(
            theme[WaterThemeParam.ReflectionScale],
            theme[WaterThemeParam.RefractionScale],
            theme[WaterThemeParam.GlitterBend],
            theme[WaterThemeParam.GlitterStrength]);
        if (first || phase.Reflp != reflp)
        {
            phase.Reflp = reflp;
            material.SetShaderParameter(WReflpName, reflp);
        }

        var glit = new Vector4(
            theme[WaterThemeParam.GlitterPower],
            theme[WaterThemeParam.ShadowScaleBias],
            0f, 0f);
        if (first || phase.Glit != glit)
        {
            phase.Glit = glit;
            material.SetShaderParameter(WGlitName, glit);
        }

        Vector4 edge = Engine_WaterTheme.EdgeBlend(theme);
        if (first || phase.Edge != edge)
        {
            phase.Edge = edge;
            material.SetShaderParameter(WEdgeName, edge);
        }

        phase.HasTheme = true;
    }

    private static void FollowThemeNormal(ShaderMaterial material, Phase phase)
    {
        uint hash0 = 0u;
        uint hash1 = 0u;
        float blend = 0f;

        if (Refii.Core.Engine_RendererMode.ClassicActive && Refii.Models.Engine_ClassicTheme.TexturesLive)
        {
            Span<(float Weight, uint Hash)> pair = stackalloc (float, uint)[2];
            Refii.Models.Engine_ClassicTheme.Pick(Refii.Models.Engine_ClassicTheme.SlotWaterNormal, pair);
            hash0 = pair[0].Hash;
            hash1 = pair[1].Hash;
            blend = pair[1].Weight;
        }
        else if (phase.ThemeNormalHash != 0u)
        {
            hash0 = phase.ThemeNormalHash;
            hash1 = phase.ThemeNormalHash1;
            blend = phase.ThemeNormalBlend;
        }

        if (hash0 != phase.BoundHash0)
        {
            phase.BoundHash0 = hash0;
            Texture2D? tex0 = LoadThemeNormal(hash0, phase.ReadFallback) ?? phase.FallbackNormal;
            if (tex0 is not null)
            {
                material.SetShaderParameter(NormalMapName, tex0);
            }
        }

        bool wantB = hash1 != 0u && hash1 != hash0 && blend > 0.005f;
        Texture2D? tex1 = wantB ? LoadThemeNormal(hash1, phase.ReadFallback) : null;
        bool hasB = tex1 is not null;

        if (hasB && hash1 != phase.BoundHash1)
        {
            phase.BoundHash1 = hash1;
            material.SetShaderParameter(NormalMapBName, tex1!);
        }
        else if (!hasB && phase.BoundHash1 != 0u)
        {
            phase.BoundHash1 = 0u;
        }

        if (hasB != phase.BoundHasB)
        {
            phase.BoundHasB = hasB;
            material.SetShaderParameter(HasNormalMapBName, hasB);
        }

        if (hasB && MathF.Abs(blend - phase.BoundBlend) > 0.002f)
        {
            phase.BoundBlend = blend;
            material.SetShaderParameter(NormalMapBlendName, blend);
        }
    }

    private static Texture2D? LoadThemeNormal(uint hash, ReadAsset? fallbackRead)
    {
        if (hash == 0u)
        {
            return null;
        }

        lock (StateGate)
        {
            if (ThemeNormals.TryGetValue(hash, out Texture2D? cached))
            {
                return cached;
            }
        }

        Texture2D? loaded = null;
        try
        {
            loaded = Engine_EnvironmentTextures.Load(hash, Refii.Models.Engine_BnkMeshLoader.ReadBytes, out string path);
            if (loaded is null && fallbackRead is not null)
            {
                loaded = Engine_EnvironmentTextures.Load(hash, p => fallbackRead(p), out path);
            }

            if (loaded is null && path.Length != 0)
            {
                GD.Print($"[water] theme normal 0x{hash:X8} ('{path}') did not decode");
            }
        }
        catch (Exception exception)
        {
            GD.Print($"[water] theme normal 0x{hash:X8} failed: {exception.Message}");
        }

        lock (StateGate)
        {
            ThemeNormals[hash] = loaded;
        }

        return loaded;
    }

    public static Texture2D? LoadTexture(string path, ReadAsset read, FindByName? findByName)
    {
        if (string.IsNullOrEmpty(path))
        {
            return null;
        }

        string normalized = path.Replace('\\', '/').Trim('/');
        byte[]? bytes = read(normalized) ?? read("data/" + normalized);

        if (bytes is null && findByName is not null)
        {
            int slash = normalized.LastIndexOf('/');
            string name = slash < 0 ? normalized : normalized[(slash + 1)..];
            string? found = findByName(name);
            if (found is not null)
            {
                bytes = read(found);
            }
        }

        if (bytes is null)
        {
            GD.Print($"[water] normal map not found: {normalized}");
            return null;
        }

        ImageTexture? texture = Engine_TexImage.TryCreateTexture(bytes, out string why);
        if (texture is null)
        {
            GD.Print($"[water] {normalized}: {why}");
        }

        return texture;
    }
}
