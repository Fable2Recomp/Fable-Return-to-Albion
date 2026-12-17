using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Godot;

namespace Refii.Fx;

public sealed partial class Engine_FxSystem
{

    private readonly float[] _visAlignMatScratch = new float[9];
    private static readonly float[] UnitXAxis = { 1f, 0f, 0f };
    private static readonly float[] UnitYAxis = { 0f, 1f, 0f };

    /// <summary>Emitters that reached BuildVisuals, and those that came back with nothing.</summary>
    public static long VisualsBuilt;

    private void BuildVisuals(FxSystemDef sysd, float sc, float[] placeRot, List<VisualRuntime> outv)
    {
        if (sysd.Visuals.Count == 0) return;
        foreach (FxVisual vis in sysd.Visuals)
        {
            VisualRuntime? v = BuildVisual(vis, sc, placeRot);
            if (v is null) continue;
            (v.BlendMode, v.SatMask, v.SoftDepth) = ResolveVisualRenderState(vis);
            outv.Add(v);
        }
    }

    private static void RefreshAlignedAxes(EmitterRuntime rt)
    {
        for (int i = 0; i < rt.Visuals.Count; i++)
        {
            VisualRuntime v = rt.Visuals[i];
            if (!v.Aligned) continue;
            MatVec(rt.PlaceRot, v.LocalAxisR, v.AxisR);
            MatVec(rt.PlaceRot, v.LocalAxisU, v.AxisU);
        }

        for (int i = 0; i < rt.TrailVisuals.Count; i++)
        {
            VisualRuntime v = rt.TrailVisuals[i];
            if (!v.Aligned) continue;
            MatVec(rt.PlaceRot, v.LocalAxisR, v.AxisR);
            MatVec(rt.PlaceRot, v.LocalAxisU, v.AxisU);
        }
    }

    private VisualRuntime? BuildVisual(FxVisual vis, float sc, float[] placeRot)
    {
        if (vis.Texture.Length == 0 && !vis.HasMesh) return null;
        var v = new VisualRuntime
        {
            Delay = vis.Delay,
            DelayFrames = vis.DelayFrames,
            InvSpan = vis.InvSpan,
            Colour = new[] { vis.ColorSq[0], vis.ColorSq[1], vis.ColorSq[2] },
            Alpha = vis.HasAlpha ? vis.Alpha : 1f,
            SelfIllum = vis.SelfIllum,
        };
        if (vis.HasMesh)
        {
            v.IsMesh = true;
            v.MeshHash = vis.MeshHash;
            v.MeshPath = vis.MeshPath;
            v.MeshScale = (vis.HasTrailWidth ? vis.TrailWidth : 1f) * sc;
            v.HasRandScale = vis.HasRandScale;
            if (vis.HasRandScale)
            {
                v.RsFrames = vis.RsFreq > 1e-4f ? Math.Max(1, (int)((vis.RsFreq * Fps) + 0.5f)) : 0;
                v.RsMin = vis.RsMin;
                v.RsRange = vis.RsRange;
            }

            if (vis.HasOrient)
            {
                v.OrSpeed = vis.OrSpeed;
                v.OrSpread = vis.OrSpread;
                v.OrRandAngle = vis.OrRandAngle;
                v.OrAxis = new[] { vis.OrAxis[0], vis.OrAxis[1], vis.OrAxis[2] };
                v.OrRandAxis = vis.OrRandAxis;
            }

            // EVERY mesh particle is drawn by the guest's contract; a visual stating no rest
            // orientation is born at identity, which is what the guest's own bank gives it.
            float[] q = vis.HasMeshAlign && vis.MeshAlign.Length >= 4
                ? new[] { vis.MeshAlign[0], vis.MeshAlign[1], vis.MeshAlign[2], vis.MeshAlign[3] }
                : new[] { 0f, 0f, 0f, 1f };
            float ql = MathF.Sqrt((q[0] * q[0]) + (q[1] * q[1]) + (q[2] * q[2]) + (q[3] * q[3]));
            if (ql <= 1e-6f)
            {
                q = new[] { 0f, 0f, 0f, 1f };
                ql = 1f;
            }

            for (int k = 0; k < 4; k++) q[k] /= ql;
            v.MeshAlign = new float[9];
            QuatToMat(q, v.MeshAlign);

            return v;
        }

        v.Texture = vis.Texture;
        v.Cols = vis.TexCols; v.Rows = vis.TexRows;
        v.FrameSpeed = vis.FrameSpeed;
        v.RandomFrame = vis.RandomFrame;
        v.HasRotation = vis.HasRotation;
        v.RotSpeed = vis.RotSpeed;
        v.RotSpread = vis.RotSpread;
        v.RotInitialRandom = vis.RotInitialRandom;
        v.HasFlicker = vis.HasFlicker;
        if (vis.HasFlicker)
        {
            v.FlickerFrames = vis.FlickerFrames;
            v.FlickerBaseX = vis.FlickerBaseX;
            v.FlickerBaseY = vis.FlickerBaseY;
            v.FlickerSpreadX = vis.FlickerSpreadX;
            v.FlickerSpreadY = vis.FlickerSpreadY;
            v.FlickerShared = vis.FlickerShared;
        }

        v.TrailWidth = (vis.HasTrailWidth ? vis.TrailWidth : 1f) * sc;
        v.TrailLen = Math.Clamp(vis.HasTrailLen ? vis.TrailLen : 1, 1, 16);
        if (vis.HasAlignQuat)
        {
            QuatToMat(vis.AlignQuat, _visAlignMatScratch);
            MatVec(_visAlignMatScratch, UnitXAxis, v.LocalAxisR);
            MatVec(_visAlignMatScratch, UnitYAxis, v.LocalAxisU);
            MatVec(placeRot, v.LocalAxisR, v.AxisR);
            MatVec(placeRot, v.LocalAxisU, v.AxisU);
            v.Aligned = true;
        }

        float hx = vis.HasSize ? vis.SizeX : 1f;
        float hy = vis.HasSize ? vis.SizeY : 1f;
        if (hx <= 0f) hx = 1f;
        if (hy <= 0f) hy = 1f;
        v.HalfX = hx * 0.5f * sc;
        v.HalfY = hy * 0.5f * sc;
        if (vis.HasGlobalScale) { v.GlobalScaleX = vis.GlobalScale[0]; v.GlobalScaleY = vis.GlobalScale[1]; }
        return v;
    }

    /// <summary>Assembles and submits effect geometry; narrow timings accumulate across the driver frame.</summary>
    public void EmitGeometry(
        ArrayMesh mesh,
        Func<string, VisualBatchMaterial?> materialLookup,
        Vector3 cameraPosition,
        Vector3 cameraRight,
        Vector3 cameraUp,
        Dictionary<string, MeshInstanceData> meshOut,
        ArrayMesh? dispMesh = null,
        ArrayMesh? addMesh = null,
        bool sceneQuads = true,
        Engine_FxGroundConform.GroundContext? groundConform = null)
    {
        long workAt = System.Diagnostics.Stopwatch.GetTimestamp();
        // One reading for the whole emit: the debug channel can flip it between frames.
        bool fast = Engine_FxFastPaths.Enabled;
        _emitFast = fast;
        BeginSurfaces(mesh);
        if (dispMesh is not null) BeginSurfaces(dispMesh);
        if (addMesh is not null) BeginSurfaces(addMesh);
        Assemble(cameraPosition, cameraRight, cameraUp, meshOut, sceneQuads, fast, groundConform);
        Dictionary<DrawKey, List<(Vector3 Pos, Vector2 Uv, Color Col, Vector2 Off, Vector4 Motion)>> batches = _batches;

        FableFx.FrameWork.Lap(6, ref workAt);
        List<DrawKey> keys = _keys;
        keys.Clear();
        foreach (DrawKey k in batches.Keys) keys.Add(k);
        keys.Sort(ByZOrder);
        foreach (DrawKey key in keys)
        {
            List<(Vector3 Pos, Vector2 Uv, Color Col, Vector2 Off, Vector4 Motion)> list = batches[key];
            if (list.Count == 0) continue;
            long sortAt = System.Diagnostics.Stopwatch.GetTimestamp();
            if (!fast)
            {
                if (!Engine_FxFastPaths.OrderIndependent(key.Mode))
                {
                    SortQuadsBackToFront(list, cameraPosition);
                }
            }
            else
            {
                list = FastSorted(list, key.Mode, cameraPosition, sceneQuads);
            }

            FableFx.FrameWork.Lap(10, ref sortAt);
            if (DebugEmit && list.Count > 0) GD.Print($"[fx-emit] {key.Texture} mode={key.Mode} sat={key.Sat} soft={key.Soft} z={key.ZOrder} verts={list.Count} v0={list[0].Pos} uv0={list[0].Uv} c0={list[0].Col} v1={list[1].Pos} v2={list[2].Pos}");
            if (key.Mode == "disp")
            {
                if (dispMesh is null) continue;
                VisualBatchMaterial? dispMaterial = BatchMaterial(materialLookup, key, "disp");
                if (dispMaterial is null) continue;
                Flush(dispMesh, dispMaterial.Material, list);
                continue;
            }

            // The guest draws this effect's quads and trails itself: only displacement stays here.
            if (!sceneQuads) continue;

            // ONE/ONE goes to the additive layer when one is up: the guest's submit
            // (`sub_822749E0` 0x82274b88) sends SrcBlend==ONE && DestBlend==ONE to bucket 5,
            // the half-res A8R8G8B8 surface, and every other blend into the scene.
            if (key.Mode == "addone" && addMesh is not null)
            {
                VisualBatchMaterial? layerMaterial = BatchMaterial(materialLookup, key, "addlayer");
                if (layerMaterial is null) continue;
                Flush(addMesh, layerMaterial.Material, list);
                continue;
            }

            if (key.Mode == "revsub")
            {
                EmitPass(mesh, materialLookup, key, "darken", list);
                EmitPass(mesh, materialLookup, key, "sub", list);
            }
            else
            {
                EmitPass(mesh, materialLookup, key, key.Mode, list);
            }
        }

        EndSurfaces(mesh);
        if (dispMesh is not null) EndSurfaces(dispMesh);
        if (addMesh is not null) EndSurfaces(addMesh);
        FableFx.FrameWork.Lap(7, ref workAt);
    }

    private void EmitPass(ArrayMesh mesh, Func<string, VisualBatchMaterial?> materialLookup, DrawKey key, string pass, List<(Vector3 Pos, Vector2 Uv, Color Col, Vector2 Off, Vector4 Motion)> list)
    {
        VisualBatchMaterial? material = BatchMaterial(materialLookup, key, pass);
        if (material is not null) Flush(mesh, material.Material, list);
    }

    /// <summary>Batches dropped because no material could be built — each one is lost geometry.</summary>
    public static long BatchMaterialMisses;

    public static long BatchMaterialHits;

    private static long _textureReadyGeneration;

    /// <summary>
    /// Monotonic generation bumped whenever an async FX texture finishes loading, prefetch offers a
    /// decoded image, or a prior frame's 1 ms build budget defers an upload to the next frame.
    /// Hosted on <see cref="Engine_FxSystem"/> so headless tests can query it without initializing Godot types.
    /// </summary>
    public static long TextureReadyGeneration => System.Threading.Volatile.Read(ref _textureReadyGeneration);

    /// <summary>Bumps <see cref="TextureReadyGeneration"/> so cached pending-async misses retry.</summary>
    public static void NotifyTextureReady() => System.Threading.Interlocked.Increment(ref _textureReadyGeneration);

    /// <summary>Returns true while a cached async material miss belongs to the current texture-ready generation. Pure.</summary>
    public static bool IsPendingAsyncMissCached(long failedGen, long currentGen) => failedGen == currentGen;

    /// <summary>The material for a batch and pass, looked up once: the name is built from the
    /// key ("texture|pass[|sat][|softN]", "|disp", "|addlayer[|sat][|softN]") and a hit is kept;
    /// misses caused by in-flight async texture loads stay cached until <see cref="TextureReadyGeneration"/> advances.</summary>
    private VisualBatchMaterial? BatchMaterial(Func<string, VisualBatchMaterial?> lookup, DrawKey key, string pass)
    {
        if (_materials.TryGetValue((key, pass), out VisualBatchMaterial? hit)) return hit;
        long texGen = TextureReadyGeneration;
        if (_pendingMissGen.TryGetValue((key, pass), out long failedGen) &&
            IsPendingAsyncMissCached(failedGen, texGen))
        {
            return null;
        }

        string suffix = (key.Sat ? "|sat" : string.Empty) + (key.Soft > 0f ? "|soft" + key.Soft.ToString("R", System.Globalization.CultureInfo.InvariantCulture) : string.Empty);
        string name = pass == "disp" ? key.Texture + "|disp" : key.Texture + "|" + pass + suffix;
        VisualBatchMaterial? found = lookup(name);
        if (found is null)
        {
            // Count only the initial miss per (key, pass) so unrelated async texture completions do
            // not re-increment the geometry-loss counter for the same waiting batch.
            if (!_pendingMissGen.ContainsKey((key, pass)))
            {
                ++BatchMaterialMisses;
                if (MissedNames.Count < 24)
                {
                    MissedNames.Add(name);
                }
            }

            _pendingMissGen[(key, pass)] = texGen;
            return null;
        }

        _pendingMissGen.Remove((key, pass));
        ++BatchMaterialHits;
        _materials[(key, pass)] = found;
        return found;
    }

    private readonly Dictionary<(DrawKey Key, string Pass), VisualBatchMaterial> _materials = new();
    private readonly Dictionary<(DrawKey Key, string Pass), long> _pendingMissGen = new();

    private void BeginSurfaces(ArrayMesh mesh)
    {
        // The bounds are tracked on both build paths: the rebuilt surface's own box covers only
        // the particle CENTRES (the corners are added in the shader), so it is stated either way.
        SurfaceSlots slots = SlotsOf(mesh);
        slots.HasBounds = false;
        slots.MaxOffset = 0f;
        slots.Motion = _emitFast ? 0 : 3;
        if (!InPlaceLayout.Supported)
        {
            mesh.ClearSurfaces();
            return;
        }

        slots.Used = 0;

        // Anyone else may have cleared the mesh (FableFx drops the additive one when the layer
        // goes away): the slot table follows the surfaces that actually exist.
        int existing = mesh.GetSurfaceCount();
        if (slots.Capacity.Count > existing)
        {
            int removeCount = slots.Capacity.Count - existing;
            slots.Capacity.RemoveRange(existing, removeCount);
            slots.LastWritten.RemoveRange(existing, removeCount);
            slots.Uploaded.RemoveRange(existing, removeCount);
            slots.Material.RemoveRange(existing, removeCount);
        }
        else if (slots.Capacity.Count < existing)
        {
            mesh.ClearSurfaces();
            slots.Capacity.Clear();
            slots.LastWritten.Clear();
            slots.Uploaded.Clear();
            slots.Material.Clear();
        }
    }

    private void EndSurfaces(ArrayMesh mesh)
    {
        SurfaceSlots slots = SlotsOf(mesh);
        if (slots.Used == 0 && slots.Capacity.Count == 0 && slots.StatedBox is null)
        {
            return;
        }

        if (InPlaceLayout.Supported)
        {
            if (slots.Used < slots.Capacity.Count)
            {
                for (int i = slots.Used; i < slots.Capacity.Count; i++)
                {
                    if (NeedsSlotClear(slots.LastWritten[i], slots.Uploaded[i]))
                    {
                        UploadInPlaceSpan(mesh, slots, i, slots.Capacity[i],
                            ReadOnlySpan<(Vector3 Pos, Vector2 Uv, Color Col, Vector2 Off, Vector4 Motion)>.Empty);
                    }
                }

                if (++slots.ExcessFrames >= TrimHysteresisFrames)
                {
                    TrimSurfaces(mesh, slots, slots.Used);
                }
            }
            else
            {
                slots.ExcessFrames = 0;
            }
        }

        if (_emitFast) EndFastBounds(slots);

        // The whole quad, stated. Surfaces written in place keep the bounds they were built with,
        // and a rebuilt surface's box covers only the particle centres, so the mesh states this
        // frame's: the centres grown by the largest corner offset. A cull margin wide enough to
        // cover the corners instead puts every FX leaf in every light's and shadow pass's reach.
        //
        // Written only when it changed: every write is an instance update to the renderer (a BVH
        // move and a re-pair) and most effects are frozen most frames.
        Aabb box = slots.HasBounds ? slots.Bounds.Grow(slots.MaxOffset) : default;
        if (slots.StatedBox is { } stated)
        {
            if (!slots.HasBounds)
            {
                if (stated == default)
                {
                    return;
                }
            }
            else if (stated != default && stated.Encloses(box))
            {
                return;
            }
        }

        Aabb nextBox = slots.HasBounds ? box.Grow(0.5f) : default;
        slots.StatedBox = nextBox;
        Refii.Core.Engine_InstanceUpdates.Note(Refii.Core.Engine_InstanceUpdates.Source.Fx);
        mesh.CustomAabb = nextBox;
    }

    /// <summary>Accumulates unchanged bounds and submits each particle batch through a retained surface.</summary>
    private void Flush(ArrayMesh mesh, Material material, List<(Vector3 Pos, Vector2 Uv, Color Col, Vector2 Off, Vector4 Motion)> list)
    {
        int n = list.Count;
        SurfaceSlots slots = SlotsOf(mesh);
        long boundsAt = System.Diagnostics.Stopwatch.GetTimestamp();
        bool bounded = _emitFast && FastBounds(slots, list);
        bounded = bounded || Engine_FxGeometryWork.TryBounds(list, ref slots.Bounds, ref slots.HasBounds, ref slots.MaxOffset);
        for (int i = 0; !bounded && i < n; i++)
        {
            (Vector3 p, _, _, Vector2 off, _) = list[i];
            if (!slots.HasBounds)
            {
                slots.Bounds = new Aabb(p, Vector3.Zero);
                slots.HasBounds = true;
            }
            else
            {
                slots.Bounds = slots.Bounds.Expand(p);
            }

            // The corner offset is added along the camera's unit axes in the vertex shader
            // (fx_billboard.gdshaderinc), so a vertex lies within |off| of its centre whatever
            // the camera does; an axis-aligned quad is pre-expanded and carries a zero offset.
            float reach = off.Length();
            if (reach > slots.MaxOffset)
            {
                slots.MaxOffset = reach;
            }
        }

        FableFx.FrameWork.Lap(11, ref boundsAt);

        if (!InPlaceLayout.Supported)
        {
            FlushBuild(mesh, material, list, n % 3 == 0 ? (n + FlushBucket - 1) / FlushBucket * FlushBucket : n);
            return;
        }

        if (n == 0)
        {
            return;
        }

        int slot = slots.Used++;

        if (slot < slots.Capacity.Count && slots.Capacity[slot] >= n)
        {
            WriteInPlace(mesh, slots, slot, slots.Capacity[slot], list);
            if (!ReferenceEquals(slots.Material[slot], material))
            {
                mesh.SurfaceSetMaterial(slot, material);
                slots.Material[slot] = material;
            }
            return;
        }

        // Outgrown or new: every surface from this slot on is rebuilt, since surfaces cannot be
        // replaced in the middle of a mesh.
        TrimSurfaces(mesh, slots, slot);
        int capacity = FlushBucket;
        while (capacity < n)
        {
            capacity *= 2;
        }

        FlushBuild(mesh, material, list, capacity);
        slots.Capacity.Add(capacity);
        slots.LastWritten.Add(0);
        slots.Uploaded.Add(false);
        slots.Material.Add(material);
        InPlaceLayout.Learn(mesh, slot, capacity);
    }

    internal static int PrepareInPlaceScratch(
        ReadOnlySpan<(Vector3 Pos, Vector2 Uv, Color Col, Vector2 Off, Vector4 Motion)> batch,
        int capacity,
        int prevWritten,
        bool uploaded,
        int stride,
        int uvAt,
        int uv2At,
        int motionAt,
        int colourAt,
        ref byte[]? vertexScratch,
        ref byte[]? attributeScratch)
    {
        int n = batch.Length;
        int sent = InPlaceUploadVertices(n, prevWritten, capacity, uploaded);
        int vertexBytes = sent * 12;
        int attributeBytes = sent * stride;
        if (vertexScratch is null || vertexScratch.Length < vertexBytes)
        {
            vertexScratch = new byte[(int)System.Numerics.BitOperations.RoundUpToPowerOf2((uint)Math.Max(vertexBytes, 4096))];
        }

        if (attributeScratch is null || attributeScratch.Length < attributeBytes)
        {
            attributeScratch = new byte[(int)System.Numerics.BitOperations.RoundUpToPowerOf2((uint)Math.Max(attributeBytes, 4096))];
        }

        Span<byte> vertices = vertexScratch.AsSpan(0, vertexBytes);
        Span<byte> attributes = attributeScratch.AsSpan(0, attributeBytes);
        PackInPlace(batch, vertices, attributes, stride, uvAt, uv2At, motionAt, colourAt);

        // Zero any vertices in the shared scratch between n and sent so shrinking batches and
        // un-uploaded surfaces send degenerate zeroed tails instead of prior surface bytes.
        if (sent > n)
        {
            vertices.Slice(n * 12, (sent - n) * 12).Clear();
            attributes.Slice(n * stride, (sent - n) * stride).Clear();
        }

        return sent;
    }

    /// <summary>Packs and uploads a reusable surface, timing CPU packing separately from engine submission.</summary>
    private static void WriteInPlace(
        ArrayMesh mesh,
        SurfaceSlots slots,
        int surface,
        int capacity,
        List<(Vector3 Pos, Vector2 Uv, Color Col, Vector2 Off, Vector4 Motion)> list) =>
        UploadInPlaceSpan(mesh, slots, surface, capacity, CollectionsMarshal.AsSpan(list));

    private static void UploadInPlaceSpan(
        ArrayMesh mesh,
        SurfaceSlots slots,
        int surface,
        int capacity,
        ReadOnlySpan<(Vector3 Pos, Vector2 Uv, Color Col, Vector2 Off, Vector4 Motion)> batch)
    {
        long workAt = System.Diagnostics.Stopwatch.GetTimestamp();
        int n = batch.Length;
        int stride = InPlaceLayout.AttributeStride;
        int sent = PrepareInPlaceScratch(
            batch,
            capacity,
            slots.LastWritten[surface],
            slots.Uploaded[surface],
            stride,
            InPlaceLayout.UvOffset,
            InPlaceLayout.Uv2Offset,
            InPlaceLayout.Custom0Offset,
            InPlaceLayout.Custom1Offset,
            ref s_writeVertexScratch,
            ref s_writeAttributeScratch);
        slots.LastWritten[surface] = n;
        slots.Uploaded[surface] = true;
        FableFx.FrameWork.Lap(8, ref workAt);
        Rid rid = mesh.GetRid();
        RenderingServer.MeshSurfaceUpdateVertexRegion(rid, surface, 0, (ReadOnlySpan<byte>)s_writeVertexScratch.AsSpan(0, sent * 12));
        RenderingServer.MeshSurfaceUpdateAttributeRegion(rid, surface, 0, (ReadOnlySpan<byte>)s_writeAttributeScratch.AsSpan(0, sent * stride));
        Refii.Core.Engine_SpikeNotes.Upload((sent * 12) + (sent * stride));
        FableFx.FrameWork.Lap(9, ref workAt);
    }

    /// <summary>
    /// How many vertices of a surface an in-place write sends, from its start: those of this batch
    /// and of the last, the rest being the zeros the server already holds. The first write to a
    /// surface goes whole, over the tail it was built with.
    /// </summary>
    internal static int InPlaceUploadVertices(int written, int lastWritten, int capacity, bool uploaded) =>
        !uploaded ? capacity : System.Math.Min(System.Math.Max(written, lastWritten), capacity);

    /// <summary>
    /// A batch into the vertex and attribute streams, with the batch's size checked once rather
    /// than by five slices a vertex. The offsets are <see cref="InPlaceLayout"/>'s, which holds
    /// the four attributes inside the stride.
    /// </summary>
    internal static void PackInPlace(
        ReadOnlySpan<(Vector3 Pos, Vector2 Uv, Color Col, Vector2 Off, Vector4 Motion)> batch,
        Span<byte> vertices,
        Span<byte> attributes,
        int stride,
        int uvAt,
        int uv2At,
        int motionAt,
        int colourAt)
    {
        ref byte vertexAt = ref MemoryMarshal.GetReference(vertices.Slice(0, batch.Length * 12));
        ref byte attributeAt = ref MemoryMarshal.GetReference(attributes.Slice(0, batch.Length * stride));
        for (int i = 0; i < batch.Length; i++)
        {
            ref readonly (Vector3 Pos, Vector2 Uv, Color Col, Vector2 Off, Vector4 Motion) v = ref batch[i];
            Unsafe.WriteUnaligned(ref Unsafe.Add(ref vertexAt, i * 12), v.Pos);
            ref byte a = ref Unsafe.Add(ref attributeAt, i * stride);
            Unsafe.WriteUnaligned(ref Unsafe.Add(ref a, uvAt), v.Uv);
            Unsafe.WriteUnaligned(ref Unsafe.Add(ref a, uv2At), v.Off);
            Unsafe.WriteUnaligned(ref Unsafe.Add(ref a, motionAt), v.Motion);
            // Direct 16-byte IEEE float write into CUSTOM1: preserves unclamped linear HDR colours.
            Unsafe.WriteUnaligned(ref Unsafe.Add(ref a, colourAt), v.Col);
        }
    }

    /// <summary>Builds one surface of <paramref name="padded"/> vertices from the batch.</summary>
    private void FlushBuild(ArrayMesh mesh, Material material, List<(Vector3 Pos, Vector2 Uv, Color Col, Vector2 Off, Vector4 Motion)> list, int padded)
    {
        long builtFrom = System.Diagnostics.Stopwatch.GetTimestamp();
        int n = list.Count;
        if (!FlushPool.TryGetValue(padded, out FlushArrays? arraysFor))
        {
            arraysFor = new FlushArrays
            {
                Positions = new Vector3[padded],
                Uvs = new Vector2[padded],
                Colours = new float[padded * 4],
                Offsets = new Vector2[padded],
                Motion = new float[padded * 4],
            };
            FlushPool[padded] = arraysFor;
        }

        Vector3[] positions = arraysFor.Positions;
        Vector2[] uvs = arraysFor.Uvs;
        float[] colours = arraysFor.Colours;
        Vector2[] offsets = arraysFor.Offsets;
        float[] motions = arraysFor.Motion;
        PackSurfaceBatch(list, padded, positions, uvs, colours, offsets, motions);

        // Each packed-array Variant carries a finalizable Disposer registered in GodotSharp's
        // DisposablesTracker; left to the finalizer, all four survive their first GC. Disposed
        // here they die in gen0; the Array holds its own reference to the packed data.
        Variant vPositions = positions, vUvs = uvs, vColours = colours, vOffsets = offsets, vMotion = motions;
        Godot.Collections.Array arrays = _surfaceArrays ??= MakeSurfaceArrays();
        arrays[(int)Mesh.ArrayType.Vertex] = vPositions;
        arrays[(int)Mesh.ArrayType.TexUV] = vUvs;
        arrays[(int)Mesh.ArrayType.TexUV2] = vOffsets;
        arrays[(int)Mesh.ArrayType.Custom0] = vMotion;
        arrays[(int)Mesh.ArrayType.Custom1] = vColours;
        vPositions.Dispose();
        vUvs.Dispose();
        vColours.Dispose();
        vOffsets.Dispose();
        vMotion.Dispose();
        long estimatedBytes = (positions.Length * 12L) + (uvs.Length * 8L) +
            (offsets.Length * 8L) + (motions.Length * 4L) + (colours.Length * 4L);
        Refii.Core.Engine_ArrayMeshes.AddSurface(
            mesh, Mesh.PrimitiveType.Triangles, arrays, null, null, SurfaceCustomFormat, estimatedBytes);
        if (mesh.GetSurfaceCount() > 0)
        {
            mesh.SurfaceSetMaterial(mesh.GetSurfaceCount() - 1, material);
        }
        Refii.Core.Engine_SpikeNotes.Since(Refii.Core.Engine_SpikeNotes.Kind.FxSurfaceBuild, builtFrom);
    }

    /// <summary>
    /// Packs a batch of emitted vertices into the float streams uploaded to <c>VERTEX</c>,
    /// <c>UV</c>, <c>UV2</c>, <c>CUSTOM0</c> (motion), and <c>CUSTOM1</c> (unclamped linear HDR
    /// RGBA colour). Exposed for headless unit testing without <see cref="RenderingServer"/>.
    /// </summary>
    public static void PackSurfaceBatch(
        IReadOnlyList<(Vector3 Pos, Vector2 Uv, Color Col, Vector2 Off, Vector4 Motion)> list,
        int padded,
        Span<Vector3> positions,
        Span<Vector2> uvs,
        Span<float> colours,
        Span<Vector2> offsets,
        Span<float> motions)
    {
        int n = list.Count;
        for (int i = 0; i < n; i++)
        {
            (Vector3 pos, Vector2 uv, Color col, Vector2 off, Vector4 motion) = list[i];
            positions[i] = pos;
            uvs[i] = uv;
            colours[(i * 4) + 0] = col.R;
            colours[(i * 4) + 1] = col.G;
            colours[(i * 4) + 2] = col.B;
            colours[(i * 4) + 3] = col.A;
            offsets[i] = off;
            motions[(i * 4) + 0] = motion.X;
            motions[(i * 4) + 1] = motion.Y;
            motions[(i * 4) + 2] = motion.Z;
            motions[(i * 4) + 3] = motion.W;
        }

        if (padded > n && n > 0)
        {
            Vector3 lastPos = positions[n - 1];
            Vector2 lastUv = uvs[n - 1];
            for (int i = n; i < padded; i++)
            {
                positions[i] = lastPos;
                uvs[i] = lastUv;
                colours[(i * 4) + 0] = 0f;
                colours[(i * 4) + 1] = 0f;
                colours[(i * 4) + 2] = 0f;
                colours[(i * 4) + 3] = 0f;
                offsets[i] = Vector2.Zero;
                motions[(i * 4) + 0] = 0f;
                motions[(i * 4) + 1] = 0f;
                motions[(i * 4) + 2] = 0f;
                motions[(i * 4) + 3] = 0f;
            }
        }
    }

    /// <summary>
    /// Sub-step interpolates a mesh particle transform (translation, orthonormalized rotation slerp, and
    /// signed per-column scale) while preserving negative-determinant <see cref="FableFx"/> Column 2 mirroring.
    /// </summary>
    public static Transform3D InterpolateMeshParticleTransform(
        in Transform3D prevTransform,
        in Transform3D currTransform,
        float alpha)
    {
        alpha = Math.Clamp(alpha, 0f, 1f);
        if (alpha >= 0.9999f || prevTransform == currTransform)
        {
            return currTransform;
        }
        if (alpha <= 0.0001f)
        {
            return prevTransform;
        }

        Vector3 origin = prevTransform.Origin.Lerp(currTransform.Origin, alpha);

        static void Decompose(in Basis b, out Quaternion rot, out Vector3 scale, out bool negDet)
        {
            float sx = b.Column0.Length();
            float sy = b.Column1.Length();
            float sz = b.Column2.Length();
            if (sx < 1e-5f || sy < 1e-5f || sz < 1e-5f)
            {
                rot = Quaternion.Identity;
                scale = new Vector3(sx, sy, sz);
                negDet = false;
                return;
            }
            Vector3 c0 = b.Column0 / sx;
            Vector3 c1 = b.Column1 / sy;
            Vector3 c2 = b.Column2 / sz;
            negDet = c0.Cross(c1).Dot(c2) < 0f;
            if (negDet)
            {
                c2 = -c2;
            }
            Basis ortho = new Basis(c0, c1, c2).Orthonormalized();
            rot = ortho.GetRotationQuaternion();
            scale = new Vector3(sx, sy, sz);
        }

        Decompose(prevTransform.Basis, out Quaternion q0, out Vector3 s0, out _);
        Decompose(currTransform.Basis, out Quaternion q1, out Vector3 s1, out bool negDet);
        if (s1.X < 1e-5f || s1.Y < 1e-5f || s1.Z < 1e-5f)
        {
            return new Transform3D(currTransform.Basis, origin);
        }

        Vector3 s = s0.Lerp(s1, alpha);
        if (q0.Dot(q1) < 0f)
        {
            q1 = -q1;
        }
        Basis interp = new Basis(q0.Slerp(q1, alpha)).Scaled(new Vector3(s.X, s.Y, negDet ? -s.Z : s.Z));
        return new Transform3D(interp, origin);
    }

    private void EmitMeshParticle(VisualRuntime va, VisualRuntime? vb, float w, ParticleState pt, float alpha, float[] col, Dictionary<string, MeshInstanceData> meshOut, Vector4 motion)
    {
        bool disp = va.BlendMode == "disp";
        string baseKey = va.MeshPath.Length != 0 ? va.MeshPath : $"hash:{va.MeshHash:X8}";
        string meshKey = va.MeshKey ??= disp ? baseKey + "|disp" : baseKey;
        if (!meshOut.TryGetValue(meshKey, out MeshInstanceData? data))
        {
            data = new MeshInstanceData { MeshHash = va.MeshHash, MeshPath = va.MeshPath, Displacement = disp };
            meshOut[meshKey] = data;
        }
        if (disp) Engine_DisplacementGate.WakeMeshParticle(this, baseKey, _previousGlobal, ToGodot(pt.Pos), va.MeshScale * _sizeScale);

        float ms = vb is not null && vb.IsMesh ? va.MeshScale + ((vb.MeshScale - va.MeshScale) * w) : va.MeshScale;
        float s = ms * pt.FlickX * _sizeScale;
        if (s <= 1e-5f) return;

        Basis currBasis;
        Basis prevBasis;
        float prevS = MathF.Max(1e-5f, ms * pt.PrevFlickX * _sizeScale);
        if (pt.HasBase && pt.Base is not null)
        {
            // The guest's draw (FxVisual.MeshAlign): spin(axis, Σrate) × birth × angle(axis, initial),
            // in the guest's axes, then into Godot's by the same y/z swap the mesh and positions take.
            float[] spin = _meshSpin, initial = _meshInitial, drawn = _meshDrawn;
            AxisAngleMat(pt.Axis, pt.Rot - pt.Rot0, spin);
            AxisAngleMat(pt.AxisBody, pt.Rot0, initial);
            MatMul(spin, pt.Base, drawn);
            MatMul(drawn, initial, drawn);
            currBasis = BuildMeshParticleBasis(drawn, s);

            if (pt.HasPrev && MathF.Abs(pt.PrevRot - pt.Rot) > 1e-5f)
            {
                AxisAngleMat(pt.Axis, pt.PrevRot - pt.Rot0, spin);
                MatMul(spin, pt.Base, drawn);
                MatMul(drawn, initial, drawn);
                prevBasis = BuildMeshParticleBasis(drawn, prevS);
            }
            else if (pt.HasPrev && MathF.Abs(prevS - s) > 1e-5f)
            {
                prevBasis = BuildMeshParticleBasis(drawn, prevS);
            }
            else
            {
                prevBasis = currBasis;
            }
        }
        else
        {
            // Born under a sprite visual and drawn as a mesh by a later segment: it has no birth
            // orientation, so it turns about its axis alone.
            Vector3 axis = ToGodot(pt.Axis);
            currBasis = BuildMeshParticleAxisBasis(axis, pt.Rot, s);
            prevBasis = pt.HasPrev
                ? BuildMeshParticleAxisBasis(axis, pt.PrevRot, prevS)
                : currBasis;
        }

        Vector3 currPos = ToGodot(pt.Pos);
        Vector3 prevPos = pt.HasPrev ? ToGodot(pt.PrevPos) : currPos;
        var currTf = new Transform3D(currBasis, currPos);
        var prevTf = new Transform3D(prevBasis, prevPos);
        data.Instances.Add((currTf, new Color(col[0], col[1], col[2], alpha), motion));
        data.PrevTransforms.Add(prevTf);
    }

    private static void EmitGroundConformingAlignedQuad(
        List<(Vector3, Vector2, Color, Vector2, Vector4)> sink,
        Vector3 centre, Vector3 right, Vector3 up, float hx, float hy,
        float u0, float v0, float u1, float v1, Color colr, Vector4 motion,
        in Engine_FxGroundConform.GroundContext gc)
    {
        int grid = Math.Clamp((int)MathF.Ceiling(MathF.Max(hx, hy) * 2f), 4, 16);
        int stride = grid + 1;
        int vertCount = stride * stride;
        Span<Vector3> verts = stackalloc Vector3[vertCount];
        Span<Vector2> uvs = stackalloc Vector2[vertCount];

        float invGrid = 1f / grid;
        for (int iz = 0; iz <= grid; iz++)
        {
            float tz = iz * invGrid;
            float fz = -1f + (2f * tz);
            float v = v1 + ((v0 - v1) * tz);
            Vector3 rowOff = up * (fz * hy);
            int rowBase = iz * stride;
            for (int ix = 0; ix <= grid; ix++)
            {
                float tx = ix * invGrid;
                float fx = -1f + (2f * tx);
                float u = u0 + ((u1 - u0) * tx);
                Vector3 p = centre + (right * (fx * hx)) + rowOff;
                float deltaY = gc.ComputeTerrainDeltaY(p);
                float conformedY = MathF.Max(p.Y + deltaY, deltaY + Engine_FxGroundConform.LiftMeters);
                verts[rowBase + ix] = new Vector3(p.X, conformedY, p.Z);
                uvs[rowBase + ix] = new Vector2(u, v);
            }
        }

        for (int iz = 0; iz < grid; iz++)
        {
            int row0 = iz * stride;
            int row1 = row0 + stride;
            for (int ix = 0; ix < grid; ix++)
            {
                int i00 = row0 + ix;
                int i10 = i00 + 1;
                int i01 = row1 + ix;
                int i11 = i01 + 1;
                sink.Add((verts[i00], uvs[i00], colr, Vector2.Zero, motion));
                sink.Add((verts[i11], uvs[i11], colr, Vector2.Zero, motion));
                sink.Add((verts[i10], uvs[i10], colr, Vector2.Zero, motion));
                sink.Add((verts[i00], uvs[i00], colr, Vector2.Zero, motion));
                sink.Add((verts[i01], uvs[i01], colr, Vector2.Zero, motion));
                sink.Add((verts[i11], uvs[i11], colr, Vector2.Zero, motion));
            }
        }
    }

    /// <summary>
    /// Rotates fixed-axis particle quad basis vectors (<paramref name="right"/>, <paramref name="up"/>)
    /// by per-particle roll <paramref name="rot"/> (radians), matching <c>fx_guest_particle.gdshaderinc</c>.
    /// </summary>
    public static void RotateAlignedAxes(
        Vector3 right, Vector3 up, float rot, out Vector3 rotRight, out Vector3 rotUp)
    {
        if (rot == 0f)
        {
            rotRight = right;
            rotUp = up;
            return;
        }

        float c = MathF.Cos(rot);
        float s = MathF.Sin(rot);
        rotRight = (right * c) + (up * s);
        rotUp = (up * c) - (right * s);
    }

    private static void EmitBillboard(
        List<(Vector3, Vector2, Color, Vector2, Vector4)> sink, VisualRuntime vis, Vector3 centre, ParticleState pt, float hx, float hy,
        float[] col, float alpha, float tLife, Vector3 cameraRight, Vector3 cameraUp, Vector4 motion,
        Engine_FxGroundConform.GroundContext? groundConform = null)
    {
        if (vis.Texture.Length == 0 || alpha <= 0.003f) return;

        int cols = Math.Max(1, vis.Cols), rows = Math.Max(1, vis.Rows), frames = cols * rows;
        float u0 = 0f, v0 = 0f, u1 = 1f, v1 = 1f;
        if (frames > 1)
        {
            int f = (int)pt.TexFrame[Math.Clamp(vis.TexSlot, 0, 3)];
            f = ((f % frames) + frames) % frames;
            int fx = f % cols, fy = f / cols;
            u0 = (float)fx / cols; u1 = (float)(fx + 1) / cols;
            v0 = (float)fy / rows; v1 = (float)(fy + 1) / rows;
        }

        var colr = new Color(col[0], col[1], col[2], alpha);

        // A camera-facing quad is emitted as its centre plus corner offsets, and the vertex
        // shader (`fx_billboard.gdshaderinc`) does the facing. Particle roll is folded in here
        // because it does not depend on the camera.
        //
        // An axis-aligned visual is not camera-facing: its quad is built out here and carries a
        // zero offset.
        if (vis.Aligned)
        {
            RotateAlignedAxes(ToGodot(vis.AxisR), ToGodot(vis.AxisU), pt.Rot, out Vector3 right, out Vector3 up);
            if (groundConform is { } gc && MathF.Abs(right.Y) < 0.25f && MathF.Abs(up.Y) < 0.25f)
            {
                EmitGroundConformingAlignedQuad(sink, centre, right, up, hx, hy, u0, v0, u1, v1, colr, motion, gc);
                return;
            }

            Vector3 arx = right * hx, auy = up * hy;
            Vector3 aa = centre - arx - auy, ab = centre + arx - auy;
            Vector3 ac = centre - arx + auy, ad = centre + arx + auy;
            sink.Add((aa, new Vector2(u0, v1), colr, Vector2.Zero, motion));
            sink.Add((ad, new Vector2(u1, v0), colr, Vector2.Zero, motion));
            sink.Add((ab, new Vector2(u1, v1), colr, Vector2.Zero, motion));
            sink.Add((aa, new Vector2(u0, v1), colr, Vector2.Zero, motion));
            sink.Add((ac, new Vector2(u0, v0), colr, Vector2.Zero, motion));
            sink.Add((ad, new Vector2(u1, v0), colr, Vector2.Zero, motion));
            return;
        }

        // The same four corners, expressed in the rotated right/up frame: (±hx, ±hy) turned by
        // the particle's own roll.
        Vector2 oA, oB, oC, oD;
        if (pt.Rot == 0f)
        {
            oA = new Vector2(-hx, -hy);
            oB = new Vector2(hx, -hy);
            oC = new Vector2(-hx, hy);
            oD = new Vector2(hx, hy);
        }
        else
        {
            float c = MathF.Cos(pt.Rot), s = MathF.Sin(pt.Rot);
            oA = new Vector2((-hx * c) + (hy * s), (-hx * s) - (hy * c));
            oB = new Vector2((hx * c) + (hy * s), (hx * s) - (hy * c));
            oC = new Vector2((-hx * c) - (hy * s), (-hx * s) + (hy * c));
            oD = new Vector2((hx * c) - (hy * s), (hx * s) + (hy * c));
        }
        sink.Add((centre, new Vector2(u0, v1), colr, oA, motion));
        sink.Add((centre, new Vector2(u1, v0), colr, oD, motion));
        sink.Add((centre, new Vector2(u1, v1), colr, oB, motion));
        sink.Add((centre, new Vector2(u0, v1), colr, oA, motion));
        sink.Add((centre, new Vector2(u0, v0), colr, oC, motion));
        sink.Add((centre, new Vector2(u1, v0), colr, oD, motion));
    }

}
