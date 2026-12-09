using System;
using System.Threading;
using Godot;
using Refii.Core;

namespace Refii.Level;

/// <summary>
/// The tree cards' atlas (<see cref="Engine_TreeCards"/>): a texture of its own, 8 cells across, with four
/// box mips, written a few cells at a time. It runs on the capture camera's compositor: at the end of
/// each capture render it copies each of that render's cells into its own cell of the atlas and makes
/// that cell's mips (tree_card_atlas.glsl). Cells not in the job keep their picture.
/// </summary>
/// <remarks>
/// A job is handed over on the render thread's queue, ahead of the frame's draw, and the callback marks
/// it done (<see cref="Done"/>), so the main thread sees which cells hold their new picture. When the
/// atlas needs more rows, a new texture is made, the old rows copied in, and the texture and the
/// material's row count are re-pointed together on the main thread (<see cref="Resized"/>), so no frame
/// samples one with the other. The capture's colour must be RGBA16F (a transparent HDR viewport).
/// </remarks>
public partial class Engine_TreeCardAtlas : CompositorEffect
{
    public const string ShaderPath = "res://src/Engine/material/tree_card_atlas.glsl";

    /// <summary>What the cards sample; empty until the first job lands.</summary>
    public Texture2Drd Texture { get; private set; } = new();

    /// <summary>Called on the main thread with the rows of the atlas just bound to <see cref="Texture"/>.</summary>
    public Action<int>? Resized;

    private sealed record Job(long Id, int Rows, int BatchColumns, int[] Cells);

    private RenderingDevice? _rd;
    private Rid _shader, _pipeline, _nearest, _target;
    private int _rows;
    private readonly Rid[] _views = new Rid[Engine_TreeCardMaths.Mips];
    private readonly Engine_UniformSetKey?[] _sets = new Engine_UniformSetKey?[Engine_TreeCardMaths.Mips];
    private readonly byte[] _push = new byte[32];
    private bool _ready;
    private Job? _job;
    private Action<Image?>? _dump;
    private long _done;

    /// <summary>The last job the render thread finished. Any thread.</summary>
    public long Done => Interlocked.Read(ref _done);

    public Engine_TreeCardAtlas()
    {
        EffectCallbackType = EffectCallbackTypeEnum.PostTransparent;
        RDShaderSpirV? spirv = GD.Load<RDShaderFile>(ShaderPath)?.GetSpirV();
        RenderingServer.CallOnRenderThread(Callable.From(() => Initialise(spirv)));
    }

    /// <summary>
    /// The next capture render's job: its cell <c>i</c> (in a grid <paramref name="batchColumns"/> cells
    /// across) goes to atlas cell <c>cells[i]</c> of an atlas <paramref name="rows"/> rows high. Main thread.
    /// </summary>
    public void Submit(long id, int rows, int batchColumns, int[] cells)
    {
        // A statement body: an assignment expression would make this a Func whose Job result Godot converts.
        RenderingServer.CallOnRenderThread(Callable.From(() => { _job = new Job(id, rows, batchColumns, cells); }));
    }

    /// <summary>The atlas's mip 0 as an RGBAH image, handed to <paramref name="done"/> on the main thread (debug).</summary>
    public void Dump(Action<Image?> done) => RenderingServer.CallOnRenderThread(Callable.From(() => { _dump = done; }));

    private void Initialise(RDShaderSpirV? spirv)
    {
        _rd = RenderingServer.GetRenderingDevice();
        if (_rd is null || spirv is null)
        {
            GD.PushError("[tree-cards] the atlas did not initialise (" + ShaderPath + ")");
            return;
        }

        _shader = _rd.Shader(spirv);
        if (!_shader.IsValid)
        {
            return;
        }

        _pipeline = _rd.ComputePipeline(_shader);
        _nearest = _rd.Sampler(new RDSamplerState
        {
            MinFilter = RenderingDevice.SamplerFilter.Nearest, MagFilter = RenderingDevice.SamplerFilter.Nearest,
            RepeatU = RenderingDevice.SamplerRepeatMode.ClampToEdge, RepeatV = RenderingDevice.SamplerRepeatMode.ClampToEdge,
        });
        _ready = _pipeline.IsValid && _nearest.IsValid;
    }

    public override void _RenderCallback(int effectCallbackType, RenderData renderData)
    {
        if (_rd is not null)
        {
            Engine_RdRetire.Pump(_rd);
        }

        if (!_ready || _rd is null)
        {
            return;
        }

        // Released here, on the render thread: a wrapper left to the GC holds a freed viewport's buffers
        // until the finalizer thread destroys them, where RenderingDevice.free_rid is refused.
        using RenderSceneBuffers? sceneBuffers = _job is not null ? renderData.GetRenderSceneBuffers() : null;
        if (_job is { } job && sceneBuffers is RenderSceneBuffersRD buffers)
        {
            _job = null;
            Rid source = buffers.GetColorLayer(0, false);
            if (source.IsValid && _rd.TextureGetFormat(source) is { Format: RenderingDevice.DataFormat.R16G16B16A16Sfloat })
            {
                if (EnsureTarget(job.Rows, out Rid resizedTarget))
                {
                    Write(source, job);
                    if (resizedTarget.IsValid)
                    {
                        // Attach the RID before a material can ask the wrapper for a placeholder.
                        // A new wrapper keeps the old texture paired with its old row count until
                        // the main thread switches both parameters.
                        var texture = new Texture2Drd { TextureRdRid = resizedTarget };
                        Action<int>? resized = Resized;
                        long jobId = job.Id;
                        int jobRows = job.Rows;
                        Callable.From(() =>
                        {
                            Texture = texture;
                            resized?.Invoke(jobRows);
                            Interlocked.Exchange(ref _done, jobId);
                        }).CallDeferred();
                    }
                    else
                    {
                        Interlocked.Exchange(ref _done, job.Id);
                    }
                }
            }
        }

        if (_dump is { } dump)
        {
            _dump = null;
            Image? image = null;
            int width = Engine_TreeCardMaths.Columns * Engine_TreeCardMaths.CellPixels;
            int height = _rows * Engine_TreeCardMaths.CellPixels;
            int top = width * height * Engine_TreeCardMaths.BytesPerTexel;
            // The layer's data holds every mip; the image takes the first.
            if (_target.IsValid && _rd.TextureGetData(_target, 0) is { } bytes && bytes.Length >= top)
            {
                image = Image.CreateFromData(width, height, false, Image.Format.Rgbah, bytes[..top]);
            }

            Callable.From(() => dump(image)).CallDeferred();
        }
    }

    /// <summary>An atlas <paramref name="rows"/> rows high, the old one's rows copied in when it grows.</summary>
    private bool EnsureTarget(int rows, out Rid resizedTarget)
    {
        if (_target.IsValid && rows <= _rows)
        {
            resizedTarget = default;
            return true;
        }

        resizedTarget = default;
        if (_rd is not { } rd || Engine_RdHealth.IsDeviceLost)
        {
            return false;
        }

        int cell = Engine_TreeCardMaths.CellPixels;
        int width = Engine_TreeCardMaths.Columns * cell;
        Rid target = rd.Texture(new RDTextureFormat
        {
            Width = (uint)width, Height = (uint)(rows * cell), Mipmaps = Engine_TreeCardMaths.Mips,
            Format = RenderingDevice.DataFormat.R16G16B16A16Sfloat,
            UsageBits = RenderingDevice.TextureUsageBits.SamplingBit | RenderingDevice.TextureUsageBits.StorageBit |
                RenderingDevice.TextureUsageBits.CanCopyFromBit | RenderingDevice.TextureUsageBits.CanCopyToBit,
        }, new RDTextureView());
        if (!target.IsValid)
        {
            return false;
        }

        var views = new Rid[Engine_TreeCardMaths.Mips];
        for (int mip = 0; mip < views.Length; mip++)
        {
            views[mip] = rd.TextureSharedFromSlice(new RDTextureView(), target, 0, (uint)mip, 1,
                RenderingDevice.TextureSliceType.Slice2D);
            if (!views[mip].IsValid)
            {
                for (int i = 0; i < mip; i++)
                {
                    if (views[i].IsValid)
                    {
                        rd.FreeRid(views[i]);
                    }
                }

                rd.FreeRid(target);
                return false;
            }
        }

        rd.TextureClear(target, new Color(0f, 0f, 0f, 0f), 0, Engine_TreeCardMaths.Mips, 0, 1);
        Engine_TracedMemory.Alloc(Engine_RdRetire.TracedPool, target.Id, (ulong)Engine_TreeCardMaths.AtlasBytes(rows * Engine_TreeCardMaths.Columns));

        if (_target.IsValid)
        {
            // The cells already captured keep their place: the atlas only grows downwards.
            for (int mip = 0; mip < views.Length; mip++)
            {
                var size = new Vector2I(Math.Max(1, width >> mip), Math.Max(1, (_rows * cell) >> mip));
                Rid set = Engine_RdCalls.CachedUniformSet(_shader, 0, Sampled(_views[mip]), Stored(views[mip]));
                long list = rd.ComputeListBegin();
                rd.ComputeListBindComputePipeline(list, _pipeline);
                rd.ComputeListBindUniformSet(list, set, 0);
                Dispatch(list, Vector2I.Zero, Vector2I.Zero, size, false);
                rd.ComputeListEnd();
            }

            for (int mip = 0; mip < _views.Length; mip++)
            {
                Engine_RdRetire.Retire(_views[mip]);
            }

            Engine_RdRetire.Retire(_target);
        }

        _target = target;
        Array.Copy(views, _views, views.Length);
        _rows = rows;
        resizedTarget = target;
        return true;
    }

    /// <summary>The job's cells copied from the capture into the atlas, then each cell's mips from the one above.</summary>
    private void Write(Rid source, Job job)
    {
        int cell = Engine_TreeCardMaths.CellPixels;
        Span<Rid> rids = stackalloc Rid[2];
        for (int mip = 0; mip < Engine_TreeCardMaths.Mips; mip++)
        {
            Rid read = mip == 0 ? source : _views[mip - 1];
            Engine_UniformSetKey key = _sets[mip] ??= new Engine_UniformSetKey(2);
            rids[0] = read;
            rids[1] = _views[mip];
            Rid set = key.For(_rd!, rids);
            if (!set.IsValid)
            {
                set = key.Hold(Engine_RdCalls.CachedUniformSet(_shader, 0, Sampled(read), Stored(_views[mip])));
            }

            int side = Math.Max(1, cell >> mip);
            long list = _rd!.ComputeListBegin();
            _rd.ComputeListBindComputePipeline(list, _pipeline);
            _rd.ComputeListBindUniformSet(list, set, 0);
            for (int i = 0; i < job.Cells.Length; i++)
            {
                Vector2I at = Engine_TreeCardMaths.CellPixel(job.Cells[i]);
                Vector2I to = new(at.X >> mip, at.Y >> mip);
                Vector2I from = mip == 0
                    ? Engine_TreeCardMaths.CellPixel(i, job.BatchColumns)
                    : new Vector2I(at.X >> (mip - 1), at.Y >> (mip - 1));
                Dispatch(list, from, to, new Vector2I(side, side), mip > 0);
            }

            _rd.ComputeListEnd();
        }
    }

    private void Dispatch(long list, Vector2I from, Vector2I to, Vector2I size, bool box)
    {
        Span<int> words = stackalloc int[8] { from.X, from.Y, to.X, to.Y, size.X, size.Y, box ? 1 : 0, 0 };
        System.Runtime.InteropServices.MemoryMarshal.AsBytes(words).CopyTo(_push);
        _rd!.ComputeListSetPushConstant(list, _push, (uint)_push.Length);
        _rd.ComputeListDispatch(list, (uint)((size.X + 7) / 8), (uint)((size.Y + 7) / 8), 1);
    }

    private RDUniform Sampled(Rid texture)
    {
        var uniform = new RDUniform { UniformType = RenderingDevice.UniformType.SamplerWithTexture, Binding = 0 };
        uniform.AddId(_nearest);
        uniform.AddId(texture);
        return uniform;
    }

    private static RDUniform Stored(Rid texture)
    {
        var uniform = new RDUniform { UniformType = RenderingDevice.UniformType.Image, Binding = 1 };
        uniform.AddId(texture);
        return uniform;
    }

    public override void _Notification(int what)
    {
        if (what != NotificationPredelete)
        {
            return;
        }

        Texture.TextureRdRid = default;
        Resized = null;
        Engine_RdRetire.OnRenderThread(() =>
        {
            _ready = false;
            if (RenderingServer.GetRenderingDevice() is not { } rd)
            {
                return;
            }

            for (int i = 0; i < _views.Length; i++)
            {
                if (_views[i].IsValid)
                {
                    Engine_RdRetire.Retire(_views[i]);
                    _views[i] = default;
                }
            }

            if (_target.IsValid)
            {
                Engine_RdRetire.Retire(_target);
                _target = default;
            }

            if (_nearest.IsValid)
            {
                rd.FreeRid(_nearest);
                _nearest = default;
            }

            if (_pipeline.IsValid)
            {
                rd.FreeRid(_pipeline);
                _pipeline = default;
            }

            if (_shader.IsValid)
            {
                rd.FreeRid(_shader);
                _shader = default;
            }
        });
    }
}
