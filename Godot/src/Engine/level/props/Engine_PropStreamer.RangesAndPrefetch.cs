using System;
using System.Collections.Generic;
using System.Diagnostics;
using Godot;
using Refii.Models;

namespace Refii.Level;

public partial class Engine_PropStreamer
{

    /// <summary>
    /// Drops wind-swaying meshes (whose material wind bends track region weather) and trims
    /// remaining rigid prop meshes down to <paramref name="maxRigidMeshes"/> on an LRU basis so
    /// desktop level swaps retain shared architecture/prop meshes and shadow casters in memory.
    /// </summary>
    public static void TrimCacheForRegionSwap(int maxRigidMeshes = 512)
    {
        if (Refii.Models.Engine_ClassicMaterial.Active || maxRigidMeshes <= 0)
        {
            ClearCache();
            return;
        }

        lock (Cache)
        {
            _cacheGeneration++;
            Failed.Clear();

            var windOrInvalid = new List<string>();
            foreach ((string path, ArrayMesh mesh) in Cache)
            {
                if (!GodotObject.IsInstanceValid(mesh) || SwaysInWind(mesh))
                {
                    windOrInvalid.Add(path);
                }
            }

            for (int i = 0; i < windOrInvalid.Count; i++)
            {
                string key = windOrInvalid[i];
                if (Cache.Remove(key, out ArrayMesh? removedMesh) &&
                    removedMesh is not null && GodotObject.IsInstanceValid(removedMesh))
                {
                    Refii.Models.Engine_MdlSurfaceArrays.Forget(removedMesh);
                }
                CacheAccess.Remove(key);
            }

            if (Cache.Count <= maxRigidMeshes)
            {
                return;
            }

            var ordered = new List<(string Path, long Access)>(Cache.Count);
            foreach (string path in Cache.Keys)
            {
                CacheAccess.TryGetValue(path, out long access);
                ordered.Add((path, access));
            }

            ordered.Sort(static (a, b) => a.Access.CompareTo(b.Access));
            int removeCount = ordered.Count - maxRigidMeshes;
            for (int i = 0; i < removeCount; i++)
            {
                string key = ordered[i].Path;
                if (Cache.Remove(key, out ArrayMesh? evictedMesh) &&
                    evictedMesh is not null && GodotObject.IsInstanceValid(evictedMesh))
                {
                    Refii.Models.Engine_MdlSurfaceArrays.Forget(evictedMesh);
                }
                CacheAccess.Remove(key);
            }
        }
    }

    public override void _Ready()
    {
        if (!Live.Contains(this))
        {
            Live.Add(this);
        }

        _pending.Clear();
        _remaining.Clear();
        _remainingPaths.Clear();
        _remainingModelRefs.Clear();
        _scan = 0;
        _done = 0;
        _loaded = 0;
        _failed = 0;
        _reported = false;

        Engine_MdlMaterial.WarmShaders();
        Refii.Entities.Engine_ShadowProxy.WarmShader();

        CollectPendingInstances(this, _pending, recursive: Engine.IsEditorHint() || Engine_LevelScene.ForceEditorMode);

        _pending.Sort((a, b) => InstanceCount(b).CompareTo(InstanceCount(a)));
        _remaining.AddRange(_pending);
        foreach (GeometryInstance3D queued in _pending)
        {
            string queuedPath = queued.GetMeta(ModelPathMeta).AsString();
            _remainingPaths.Add(queuedPath);
            IncrementModelRef(queuedPath);
        }

        StartPrefetch();

        SetProcess(_pending.Count != 0);
        PublishProgress();
    }

    /// <summary>
    /// Starts decoding this container's models while the region is still building. Off the main
    /// thread; the pass <see cref="StartPrefetch"/> finds still running is not started twice.
    /// </summary>
    public void PrefetchAhead() => _prefetch = PrefetchModels(PendingModelPaths(this), () => _prefetchStop);

    private void StartPrefetch()
    {
        _prefetchStop = false;

        // A second pool over the list of one still running only waits on its gates, on pool
        // threads the entity builds are queued behind. What the first pass leaves out, the
        // requeue in _Process picks up when it ends.
        if (_prefetch is { IsComplete: false })
        {
            return;
        }

        var paths = new List<string>(_pending.Count);
        var hiddenPaths = new List<string>();
        foreach (GeometryInstance3D instance in _pending)
        {
            string path = instance.GetMeta(ModelPathMeta).AsString();
            if (TryPeek(path, out _, out _))
            {
                continue;
            }

            if (instance.Visible)
            {
                paths.Add(path);
            }
            else
            {
                hiddenPaths.Add(path);
            }
        }

        if (hiddenPaths.Count != 0)
        {
            paths.AddRange(hiddenPaths);
        }

        _prefetchStop = false;
        _prefetch = paths.Count != 0 ? PrefetchModels(paths, () => _prefetchStop) : PrefetchJob.Empty;
    }

    public static float ReadCullDistanceScale()
    {
        int gen = Refii.Core.Engine_Switches.Generation;
        if (_cullScaleGen == gen)
        {
            return _cullScale;
        }

        float resolved = 1f;
        try
        {
            if (Refii.Core.Engine_RefiiConfig.Read(out _).TryGetValue("prop_cull_distance_scale", out string? v) &&
                float.TryParse(v.Trim(), System.Globalization.NumberStyles.Float,
                    System.Globalization.CultureInfo.InvariantCulture, out float scale) && float.IsFinite(scale))
            {
                resolved = scale;
            }
        }
        catch (Exception)
        {
            resolved = 1f;
        }

        _cullScale = resolved;
        _cullScaleGen = gen;
        return resolved;
    }

    /// <summary>
    /// Checks whether a model path represents a building or primary architectural structure.
    /// </summary>
    public static bool IsBuildingPath(string modelPath, float extent = 0f)
    {
        if (string.IsNullOrEmpty(modelPath))
        {
            return false;
        }

        // Small dressing models (<2.5m) are NEVER exempt as buildings
        if (extent > 0f && extent < 2.5f)
        {
            return false;
        }

        string p = modelPath.Replace('\\', '/').ToLowerInvariant();

        // Building shells and major structures
        if (p.EndsWith("/exterior.mdl", StringComparison.Ordinal) ||
            p.Contains("townhouse", StringComparison.Ordinal) ||
            p.Contains("clocktower", StringComparison.Ordinal) ||
            p.Contains("gatehouse", StringComparison.Ordinal) ||
            p.Contains("bridge", StringComparison.Ordinal) ||
            p.Contains("castle", StringComparison.Ordinal))
        {
            return true;
        }

        // Large regional structures (walls, arches, platforms, towers) >= 4m
        if (extent >= 4.0f &&
            (p.Contains("/buildings/", StringComparison.Ordinal) ||
             p.Contains("/structures/", StringComparison.Ordinal) ||
             p.Contains("wall", StringComparison.Ordinal) ||
             p.Contains("arch", StringComparison.Ordinal) ||
             p.Contains("platform", StringComparison.Ordinal)))
        {
            if (!p.Contains("stall", StringComparison.Ordinal) &&
                !p.Contains("cart", StringComparison.Ordinal) &&
                !p.Contains("crate", StringComparison.Ordinal) &&
                !p.Contains("barrel", StringComparison.Ordinal) &&
                !p.Contains("fence", StringComparison.Ordinal) &&
                !p.Contains("railing", StringComparison.Ordinal) &&
                !p.Contains("sign", StringComparison.Ordinal) &&
                !p.Contains("tree", StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Checks whether an instance represents a building or primary architectural structure.
    /// Buildings are exempt from size-based prop distance culling so town silhouettes remain visible.
    /// </summary>
    public static bool IsBuilding(GeometryInstance3D instance, string? modelPath = null, float extent = 0f)
    {
        if (extent > 0f && extent < 2.5f)
        {
            return false;
        }

        if (string.IsNullOrEmpty(modelPath) && instance.HasMeta(ModelPathMeta))
        {
            modelPath = instance.GetMeta(ModelPathMeta, string.Empty).AsString();
        }

        if (IsBuildingPath(modelPath ?? string.Empty, extent))
        {
            return true;
        }

        string name = instance.Name.ToString().ToLowerInvariant();
        if (name.Contains("townhouse", StringComparison.Ordinal) ||
            name.Contains("clocktower", StringComparison.Ordinal) ||
            name.Contains("gatehouse", StringComparison.Ordinal) ||
            name.Contains("bridge", StringComparison.Ordinal) ||
            name.Contains("exterior", StringComparison.Ordinal))
        {
            return true;
        }

        return false;
    }

    /// <summary>
    /// Applies draw distance and fade range to a prop instance. First checks guest stated range,
    /// then applies size-tiered distance culling for non-building dressing props scaled by
    /// <c>prop_cull_distance_scale</c>:
    /// &lt;0.5m: 15m * scale, &lt;1.0m: 20m * scale, &lt;1.5m: 30m * scale, &lt;2.5m: 40m * scale.
    /// Buildings and objects &gt;=2.5m keep their stated distances.
    ///
    /// The tiered cull is one test per node, so its edge is dithered per copy by
    /// <see cref="Engine_PropFade"/> at the same radius; a tree keeps its own stated band.
    /// <paramref name="reachScale"/> multiplies every distance this sets (the stated range, the
    /// tiers, the pixel cull); 1, the default, is the rule above unchanged. Rigid entity
    /// props pass `android_entity_prop_distance_scale` (Engine_EntityPropLevers).
    /// </summary>
    public static void ApplyVisibilityRange(GeometryInstance3D instance, Mesh mesh, float reachScale = 1f) =>
        ApplyVisibilityRange(instance, mesh, reachScale, out _);

    public static void ApplyVisibilityRange(
        GeometryInstance3D instance,
        Mesh mesh,
        float reachScale,
        out float perPlantDrawDist)
    {
        float radius = ApplyRange(instance, mesh, reachScale, out perPlantDrawDist);
        if (!instance.HasMeta(Engine_PropDrawRange.TreeBandMeta))
        {
            Engine_PropFade.SetRadius(instance, mesh, radius);
        }
        else
        {
            Engine_TreeReach.ApplyLodBias(instance);
        }
    }

    /// <summary>
    /// Computes the per-instance max draw distance passed to the indirect foliage GPU cull shader
    /// without widening by batch bounding-sphere spread.
    /// </summary>
    public static float ComputeIndirectFoliageMaxDrawDist(
        float extent,
        float cullScale,
        float reachScale,
        float statedPerInstanceEnd = 0f)
    {
        if (!float.IsFinite(extent) || extent <= 0f || !float.IsFinite(reachScale) || reachScale <= 0f)
        {
            return 0f;
        }

        float clampedStated = statedPerInstanceEnd > 0f && float.IsFinite(statedPerInstanceEnd)
            ? statedPerInstanceEnd * reachScale
            : 0f;

        float tieredEnd = CalculateTieredCullDistance(extent, cullScale) * reachScale;
        if (tieredEnd > 0f)
        {
            return clampedStated > 0f ? MathF.Min(clampedStated, tieredEnd) : tieredEnd;
        }

        if (cullScale > 0f && cullScale < 0.99f && extent >= 2.5f)
        {
            float baseEnd = clampedStated > 0f
                ? clampedStated
                : MathF.Min(extent * PixelsPerMetreAtOneMetre / MathF.Max(CullMinPixels, 1f) * reachScale, CullFarthestMetres);
            float scaledEnd = MathF.Max(MathF.Min(baseEnd * cullScale, MathF.Max(65f, extent * 36f * cullScale)), MathF.Max(extent * 16f, 60f));
            return clampedStated > 0f ? MathF.Min(clampedStated, scaledEnd) : scaledEnd;
        }

        if (clampedStated > 0f)
        {
            return clampedStated;
        }

        if (CullMinPixels <= 0f)
        {
            return 0f;
        }

        float legacyEnd = extent * PixelsPerMetreAtOneMetre / CullMinPixels * reachScale;
        return legacyEnd >= CullFarthestMetres ? 0f : legacyEnd;
    }

    /// <summary>
    /// How close the eye must come to a building interior's nearest wall before it draws, at
    /// <c>prop_cull_distance_scale</c> 1. The interior is only seen through its doorways and windows,
    /// so past this it is left to the exterior shell.
    /// </summary>
    public const float InteriorDoorReachMetres = 45f;

    /// <summary>
    /// The visibility range end for a building interior: <see cref="InteriorDoorReachMetres"/>
    /// (times the object-distance scale, held to 0.7..2, and the caller's reach scale) from the
    /// interior's NEAREST point, stated as Godot measures it, from the centre of its box.
    /// </summary>
    /// <remarks>
    /// Godot tests a visibility range against the distance to the instance's box CENTRE. The reach
    /// used to be set as that end directly, which is fine for a room but not for a long interior:
    /// Castle Fairfax's Lucien's tower bridge interior is about 78 m long, and the childhood arrival
    /// shot looks down it from the castle doors 45.1 m from its centre, so the whole hallway was culled
    /// while the props standing in it drew (issues 179, 190, 192). Walking closer brought it back, and
    /// the 2 m end margin kept it after. Half the box's diagonal is added: no point of the box is
    /// further than that from its centre, so an eye within the reach of the nearest wall is always
    /// within the end. The diagonal is rotation-free, so the box's own axes are enough.
    /// </remarks>
    /// <param name="meshSize">The mesh's own box size, before the instance's scale.</param>
    /// <param name="scale">The instance's scale per axis; a negative (mirrored) axis counts by its size.</param>
    /// <param name="effectiveCullScale">The object-distance scale; zero or less counts as 1.</param>
    /// <param name="reachScale">The caller's reach multiplier (1 for level props).</param>
    /// <returns>The range end in metres, or the reach alone when the size is not usable.</returns>
    public static float InteriorDrawRange(Vector3 meshSize, Vector3 scale, float effectiveCullScale, float reachScale)
    {
        float cullScale = effectiveCullScale > 0f && float.IsFinite(effectiveCullScale) ? effectiveCullScale : 1f;
        float reach = InteriorDoorReachMetres * Math.Clamp(cullScale, 0.7f, 2.0f) * reachScale;
        Vector3 size = new(
            MathF.Abs(meshSize.X * scale.X),
            MathF.Abs(meshSize.Y * scale.Y),
            MathF.Abs(meshSize.Z * scale.Z));
        float halfDiagonal = size.Length() * 0.5f;
        return float.IsFinite(halfDiagonal) ? reach + halfDiagonal : reach;
    }

    public static bool ShouldExcludeFromPlanarReflection(float extent, bool swaysInWind, bool isBuilding) =>
        !isBuilding && (swaysInWind || (extent > 0f && extent < 3.2f));

    /// <summary>
    /// The range above; returns the radius each copy is drawn to under the tiered cull (the node's
    /// end less the batch's spread), or zero when the node is not tier-culled.
    /// </summary>
    private static float ApplyRange(GeometryInstance3D instance, Mesh mesh, float reachScale, out float perPlantDrawDist)
    {
        perPlantDrawDist = 0f;

        // First apply what the guest states (draw range, tree instance uniforms, billboard meta)
        bool hasStated = Engine_PropDrawRange.Apply(instance, mesh);
        if (hasStated && reachScale != 1f && instance.VisibilityRangeEnd > 0f)
        {
            instance.VisibilityRangeEnd *= reachScale;
            instance.VisibilityRangeEndMargin *= reachScale;
        }

        Vector3 size = mesh.GetAabb().Size;
        float extent = MathF.Max(size.X, MathF.Max(size.Y, size.Z));
        Vector3 scale = instance.Transform.Basis.Scale;
        extent *= MathF.Max(MathF.Abs(scale.X), MathF.Max(MathF.Abs(scale.Y), MathF.Abs(scale.Z)));
        if (!float.IsFinite(extent) || extent <= 0f)
        {
            return 0f;
        }

        float cullScale = ReadCullDistanceScale();
        float propDrawScale = Engine_PropDrawRange.DistanceScale;
        float effectiveCullScale = cullScale > 0f ? cullScale * propDrawScale : 0f;
        string modelPath = instance.HasMeta(ModelPathMeta)
            ? instance.GetMeta(ModelPathMeta, string.Empty).AsString()
            : mesh.ResourceName;
        if (IsInteriorMeshPath(modelPath))
        {
            instance.Layers &= ~Refii.Level.Engine_ReflectionLayer.Mask;
            float doorRange = InteriorDrawRange(mesh.GetAabb().Size, instance.Transform.Basis.Scale, effectiveCullScale, reachScale);
            if (instance.VisibilityRangeEnd > 0f)
            {
                doorRange = MathF.Min(instance.VisibilityRangeEnd, doorRange);
            }

            instance.VisibilityRangeEnd = doorRange;
            instance.VisibilityRangeEndMargin = 2f;
            instance.VisibilityRangeFadeMode = GeometryInstance3D.VisibilityRangeFadeModeEnum.Disabled;
            perPlantDrawDist = doorRange;
            return 0f;
        }

        bool isBuilding = IsBuilding(instance, modelPath, extent);
        bool swaysInWind = mesh is ArrayMesh arrayMesh && SwaysInWind(arrayMesh);
        if (ShouldExcludeFromPlanarReflection(extent, swaysInWind, isBuilding))
        {
            instance.Layers &= ~Refii.Level.Engine_ReflectionLayer.Mask;
        }

        // Buildings are exempt from size-based distance culling
        if (isBuilding)
        {
            return 0f;
        }

        float spread = 0f;
        if (instance is MultiMeshInstance3D batch)
        {
            if (batch.Multimesh is not { } mm)
            {
                return 0f;
            }

            if (!batch.HasMeta(ExactBoundsMeta) && batch.HasMeta(BatchBoundsMeta))
            {
                Aabb rawBounds = (Aabb)batch.GetMeta(BatchBoundsMeta);
                float meshRadius = extent * 0.5f;
                mm.CustomAabb = rawBounds.Grow(MathF.Max(meshRadius, 0.5f));
            }

            if (batch.HasMeta(BatchSpreadMeta))
            {
                spread = batch.GetMeta(BatchSpreadMeta).AsSingle();
            }
            else
            {
                Vector3 span = mm.CustomAabb.Size;
                spread = span.Length() * 0.5f;
            }
        }

        float statedPerInstanceEnd = instance.HasMeta(Engine_PropDrawRange.PerInstanceEndMeta)
            ? instance.GetMeta(Engine_PropDrawRange.PerInstanceEndMeta).AsSingle()
            : instance.HasMeta(Engine_PropDrawRange.Meta) &&
              instance.GetMeta(Engine_PropDrawRange.Meta).AsFloat32Array() is { Length: >= 3 } unspreadMeta &&
              unspreadMeta[2] > 0f
                ? unspreadMeta[2]
                : 0f;
        perPlantDrawDist = ComputeIndirectFoliageMaxDrawDist(extent, effectiveCullScale, reachScale, statedPerInstanceEnd);

        float cappedSpread = MathF.Min(spread, 24f);
        float tieredEnd = CalculateTieredCullDistance(extent, effectiveCullScale) * reachScale;
        if (tieredEnd > 0f)
        {
            float end = tieredEnd + cappedSpread;

            // If the node carried a stated range, clamp it so small objects cull earlier,
            // but never push it further than the stated range.
            if (instance.HasMeta(Engine_PropDrawRange.Meta) &&
                instance.GetMeta(Engine_PropDrawRange.Meta).AsFloat32Array() is { Length: >= 3 } statedMeta &&
                statedMeta[2] > 0f)
            {
                end = MathF.Min(statedMeta[2] * reachScale, end);
            }

            if (instance.VisibilityRangeBegin > 0f)
            {
                end = MathF.Max(end, instance.VisibilityRangeBegin + 1f);
            }

            instance.VisibilityRangeEnd = end;
            instance.VisibilityRangeEndMargin = 0f;
            instance.VisibilityRangeFadeMode = GeometryInstance3D.VisibilityRangeFadeModeEnum.Disabled;
            // The node cuts at end = radius + spread; each copy dithers to the radius itself.
            return MathF.Max(end - cappedSpread, 0f);
        }

        // Non-building props >= 2.5 m (stalls, carts, fences, mid-facades): when effectiveCullScale reduces reach
        // (< 1.0), scale/cap stated or legacy distances instead of drawing them out to 550-850 m.
        if (effectiveCullScale > 0f && effectiveCullScale < 0.99f && extent >= 2.5f)
        {
            float baseEnd = hasStated && instance.VisibilityRangeEnd > 0f
                ? instance.VisibilityRangeEnd
                : MathF.Min(extent * PixelsPerMetreAtOneMetre / MathF.Max(CullMinPixels, 1f) * reachScale, CullFarthestMetres);
            float scaledEnd = MathF.Max(MathF.Min(baseEnd * effectiveCullScale, MathF.Max(65f, extent * 36f * effectiveCullScale)), MathF.Max(extent * 16f, 60f)) + cappedSpread;
            if (instance.VisibilityRangeEnd > 0f)
            {
                scaledEnd = MathF.Min(instance.VisibilityRangeEnd, scaledEnd);
            }
            if (instance.VisibilityRangeBegin > 0f)
            {
                scaledEnd = MathF.Max(scaledEnd, instance.VisibilityRangeBegin + 1f);
            }

            instance.VisibilityRangeEnd = scaledEnd;
            instance.VisibilityRangeEndMargin = 0f;
            instance.VisibilityRangeFadeMode = GeometryInstance3D.VisibilityRangeFadeModeEnum.Disabled;
            return MathF.Max(scaledEnd - cappedSpread, 0f);
        }

        // When effectiveCullScale >= 1.0 or disabled, keep stated range for >= 2.5 m props.
        if (hasStated || CullMinPixels <= 0f)
        {
            return 0f;
        }

        float legacyEnd = extent * PixelsPerMetreAtOneMetre / CullMinPixels * reachScale;
        if (legacyEnd >= CullFarthestMetres)
        {
            return 0f;
        }

        instance.VisibilityRangeEnd = legacyEnd;
        instance.VisibilityRangeEndMargin = 0f;
        instance.VisibilityRangeFadeMode = GeometryInstance3D.VisibilityRangeFadeModeEnum.Disabled;
        return 0f;
    }

    /// <summary>
    /// Re-evaluates visibility ranges on all streamed props across all live streamers, tree cards,
    /// dynamic entities, and cast-only shadow twins after live draw-distance or cull CVar changes.
    /// </summary>
    public static void UpdateAllVisibilityRanges()
    {
        lock (Live)
        {
            for (int i = Live.Count - 1; i >= 0; i--)
            {
                Engine_PropStreamer streamer = Live[i];
                if (!GodotObject.IsInstanceValid(streamer))
                {
                    Live.RemoveAt(i);
                    continue;
                }
                UpdateContainerVisibilityRanges(streamer);
            }
        }

        Engine_TreeCards.ReapplyLiveStamps();
        Refii.Game.GameEntities.Current?.UpdateAllVisibilityRanges();
        Engine_PropShadow.RefreshNativeShadowRanges();
        Refii.Entities.Engine_ShadowProxy.RefreshStaticNativeShadowRanges();
    }

    private static void UpdateContainerVisibilityRanges(Node container)
    {
        foreach (Node child in container.GetChildren())
        {
            if (child is MeshInstance3D single && single.Mesh is not null)
            {
                Engine_PropDrawRange.RestampLive(single);
                ApplyVisibilityRange(single, single.Mesh);
            }
            else if (child is MultiMeshInstance3D multi && multi.Multimesh?.Mesh is not null)
            {
                Engine_PropDrawRange.RestampLive(multi);
                ApplyVisibilityRange(multi, multi.Multimesh.Mesh, 1f, out float perPlantDrawDist);
                if (Engine_GpuIndirectFoliage.UpdateBatchMaxDrawDist(multi, perPlantDrawDist))
                {
                    multi.VisibilityRangeEnd = 0f;
                    multi.VisibilityRangeEndMargin = 0f;
                }
                foreach (Node sub in multi.GetChildren())
                {
                    if (sub is GeometryInstance3D gi)
                    {
                        gi.VisibilityRangeEnd = multi.VisibilityRangeEnd;
                        gi.VisibilityRangeEndMargin = multi.VisibilityRangeEndMargin;
                        gi.VisibilityRangeFadeMode = multi.VisibilityRangeFadeMode;
                        Engine_PropFade.Copy(multi, gi);
                    }
                }
            }

            if (child.GetChildCount() > 0)
            {
                UpdateContainerVisibilityRanges(child);
            }
        }
    }

    public static PrefetchJob PrefetchModels(IReadOnlyList<string> paths, Func<bool>? stop = null)
    {
        var distinct = new List<string>(paths.Count);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (string path in paths)
        {
            if (path.Length != 0 && seen.Add(path) && !TryPeek(path, out _, out _))
            {
                distinct.Add(path);
            }
        }

        if (distinct.Count == 0)
        {
            return PrefetchJob.Empty;
        }

        Engine_MdlMaterial.WarmShaders();
        Refii.Entities.Engine_ShadowProxy.WarmShader();

        var job = new PrefetchJob(distinct.Count);

        int workers = ResolvePrefetchWorkerCount(
            System.Environment.ProcessorCount,
            PreferLowPrefetchConcurrency,
            distinct.Count);

        int cursor = -1;
        var trackedWorkers = new Refii.Core.Engine_RegionWorkers();
        for (int w = 0; w < workers; ++w)
        {
            trackedWorkers.TryQueue(() =>
            {
                for (;;)
                {
                    int i = System.Threading.Interlocked.Increment(ref cursor);
                    if (i >= distinct.Count)
                    {
                        return;
                    }

                    if (stop is not null && stop())
                    {
                        job.MarkRest(distinct.Count - i);
                        return;
                    }

                    try
                    {
                        // Resolve() builds both the mesh and its rigid shadow caster before
                        // publishing into Cache so TryPeek on the main thread never meets an
                        // unbuilt caster.
                        _ = Resolve(distinct[i]);
                    }
                    catch (Exception)
                    {
                    }
                    finally
                    {
                        job.MarkOne();
                    }
                }
            });
        }

        return job;
    }

    public static List<string> PendingModelPaths(Node container)
    {
        var paths = new List<string>();
        var hiddenPaths = new List<string>();
        bool recursive = Engine.IsEditorHint() || Engine_LevelScene.ForceEditorMode;
        CollectPaths(container, paths, hiddenPaths, recursive);
        if (hiddenPaths.Count != 0)
        {
            paths.AddRange(hiddenPaths);
        }
        return paths;

        static void CollectPaths(Node parent, List<string> visible, List<string> hidden, bool recurse)
        {
            foreach (Node child in parent.GetChildren())
            {
                if (child is MultiMeshInstance3D multi &&
                    multi.Multimesh is not null &&
                    multi.Multimesh.Mesh is null &&
                    multi.HasMeta(ModelPathMeta))
                {
                    (multi.Visible ? visible : hidden).Add(multi.GetMeta(ModelPathMeta).AsString());
                }
                else if (child is MeshInstance3D single &&
                    single.Mesh is null &&
                    single.HasMeta(ModelPathMeta))
                {
                    (single.Visible ? visible : hidden).Add(single.GetMeta(ModelPathMeta).AsString());
                }

                if (recurse && child.GetChildCount() > 0)
                {
                    CollectPaths(child, visible, hidden, recurse: true);
                }
            }
        }
    }

}
