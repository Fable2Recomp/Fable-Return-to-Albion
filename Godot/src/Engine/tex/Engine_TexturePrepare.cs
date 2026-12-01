using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using Godot;
using Refii.Core;

namespace Refii.Textures;

/// <summary>Immutable sampled/update GPU format capabilities, captured once before texture workers start.</summary>
/// <param name="Enabled">Whether capability adaptation is enabled.</param>
/// <param name="Bc1">BC1 RGB can be sampled and updated.</param>
/// <param name="Bc2">BC2 can be sampled and updated.</param>
/// <param name="Bc3">BC3 can be sampled and updated.</param>
/// <param name="Bc4">BC4 can be sampled and updated.</param>
/// <param name="Bc5">BC5 can be sampled and updated.</param>
/// <param name="Rgb8">Three-channel uncompressed RGB8 can be sampled and updated.</param>
/// <param name="Astc4x4">ASTC4x4 UNORM can be sampled and updated without renderer fallback.</param>
/// <param name="TranscodeAstc">BC1/BC3 without hardware support go to ASTC4x4 rather than RGBA8
/// (`android_astc_textures`, on by default; only meaningful with <paramref name="Astc4x4"/>).</param>
/// <param name="ReduceNormalMaps">Normal maps the GPU cannot sample as BC5, and large colour maps
/// it cannot sample as BC1 or BC3, upload one size down (the low-memory tier,
/// <see cref="Refii.Core.Engine_MemoryTier.IsLowRam"/>).</param>
public sealed record Engine_TextureFormatPolicy(bool Enabled, bool Bc1, bool Bc2,
    bool Bc3, bool Bc4, bool Bc5, bool Rgb8, bool Astc4x4 = false, bool TranscodeAstc = true,
    bool ReduceNormalMaps = false, bool EacNormals = false)
{
    /// <summary>The smallest edge that gives up its top level; below it a normal map is cheap and already coarse.</summary>
    public const int ReducedNormalMapMinimumEdge = 256;

    /// <summary>The same for colour maps, which show the difference sooner than normal maps do.</summary>
    public const int ReducedColorMapMinimumEdge = 512;

    /// <summary>True when at least one game texture format lacks native GPU support and requires CPU preparation.</summary>
    public bool RequiresPreparation => Enabled && (!Bc1 || !Bc2 || !Bc3 || !Bc4 || !Bc5 || !Rgb8);

    /// <summary>True when BC1/BC3/BC5 world textures lack native GPU support and benefit from upload-form disk caching.</summary>
    public bool RequiresBcPreparation => Enabled && (!Bc1 || !Bc3 || !Bc5);

    /// <summary>Whether this image uploads without its top mip level.</summary>
    /// <param name="source">The decoded image's format.</param>
    /// <param name="width">Its width.</param>
    /// <param name="height">Its height.</param>
    /// <param name="mipmaps">Whether it has a mip chain to fall back on.</param>
    /// <param name="world">A world material's texture, sampled in normalised coordinates. Colour maps
    /// only shrink when this is set: a terrain bake derives its UVs from its own size.</param>
    public bool DropsTopMip(Image.Format source, int width, int height, bool mipmaps, bool world = true) =>
        Enabled && ReduceNormalMaps && mipmaps && Math.Min(width, height) >= source switch
        {
            Image.Format.RgtcRg when !Bc5 => ReducedNormalMapMinimumEdge,
            Image.Format.Dxt1 when !Bc1 && world => ReducedColorMapMinimumEdge,
            Image.Format.Dxt5 when !Bc3 && world => ReducedColorMapMinimumEdge,
            _ => int.MaxValue,
        };

    /// <summary>Captures each required format once; disabled policies never invoke a device query.</summary>
    /// <param name="enabled">Enables capability-dependent texture preparation.</param>
    /// <param name="supported">Tests the renderer's sampled/update usage for one data format.</param>
    /// <param name="transcodeAstc">Whether unsupported BC1/BC3 may become ASTC4x4.</param>
    /// <param name="reduceNormalMaps">Whether unsupported BC5 uploads one size down.</param>
    /// <param name="transcodeEac">Whether unsupported BC5 may become EAC RG11.</param>
    /// <returns>A thread-safe immutable policy, with no retained renderer object.</returns>
    public static Engine_TextureFormatPolicy Capture(bool enabled,
        Func<RenderingDevice.DataFormat, bool> supported, bool transcodeAstc = true,
        bool reduceNormalMaps = false, bool transcodeEac = false) => enabled
        ? new(true, supported(RenderingDevice.DataFormat.Bc1RgbUnormBlock),
            supported(RenderingDevice.DataFormat.Bc2UnormBlock),
            supported(RenderingDevice.DataFormat.Bc3UnormBlock),
            supported(RenderingDevice.DataFormat.Bc4UnormBlock),
            supported(RenderingDevice.DataFormat.Bc5UnormBlock),
            supported(RenderingDevice.DataFormat.R8G8B8Unorm),
            supported(RenderingDevice.DataFormat.Astc4X4UnormBlock), transcodeAstc, reduceNormalMaps,
            transcodeEac && supported(RenderingDevice.DataFormat.EacR11G11UnormBlock))
        : new(false, true, true, true, true, true, true);

    /// <summary>Chooses precisely Godot's fallback storage channels for unsupported game formats.</summary>
    /// <param name="source">Decoded or cache-loaded CPU image format.</param>
    /// <returns>The same format for supported/disabled paths, otherwise ASTC4x4 for BC1/BC3 where
    /// it is sampled (<see cref="Engine_AstcTranscode"/>), else EAC RG11 / RGBA8 / R8 / RG8.</returns>
    public Image.Format Target(Image.Format source) => !Enabled ? source : source switch
    {
        Image.Format.Dxt1 when !Bc1 => Astc ? Image.Format.Astc4X4 : Image.Format.Rgba8,
        Image.Format.Dxt3 when !Bc2 => Image.Format.Rgba8,
        Image.Format.Dxt5 when !Bc3 => Astc ? Image.Format.Astc4X4 : Image.Format.Rgba8,
        Image.Format.RgtcR when !Bc4 => Image.Format.R8,
        Image.Format.RgtcRg when !Bc5 => EacNormals ? Image.Format.Etc2Rg11 : Image.Format.Rg8,
        Image.Format.Rgb8 when !Rgb8 => Image.Format.Rgba8,
        _ => source,
    };

    private bool Astc => Astc4x4 && TranscodeAstc;
}

/// <summary>
/// Pure CPU preparation of GPU-unsupported texture formats before entering renderer validation.
/// All RenderingServer / ImageTexture GPU uploads live in <see cref="Engine_TextureUpload"/>.
/// </summary>
/// <remarks>Godot 4.7.1's automatic BC fallback emits a warning that synchronously captures C#
/// backtraces while holding its global script-language mutex. Preparing the same pixels and
/// channels avoids those repeated worker warning callbacks under memory pressure. Errors remain
/// enabled. Supported BC images retain their compressed upload with zero device queries on
/// BC-native desktop GPUs. Only temporary duplicates change, preserving source/cache images and
/// existing alpha metadata.</remarks>
public static class Engine_TexturePrepare
{
    private static Engine_TextureFormatPolicy _policy = new(false, true, true, true, true, true, true);
    private static int _initialized;
    private static long _prepared;
    private static readonly Engine_TextureUploadCensus Census = new();

    /// <summary>Cumulative successful upload payloads; these are not resident GPU allocations.</summary>
    public static TextureUploadTotals[] Uploads => Census.Snapshot();

    /// <summary>The immutable captured texture format policy.</summary>
    public static Engine_TextureFormatPolicy Policy => Volatile.Read(ref _policy);

    /// <summary>Number of unsupported images prepared, including layered texture slices.</summary>
    public static long PreparedImages => Interlocked.Read(ref _prepared);

    /// <summary>
    /// Whether this process should probe local RenderingDevice format capabilities rather than
    /// assuming native BC1–BC5 support (true on Mobile renderer or ARM/ARM64 devices; skipped on test hosts).
    /// </summary>
    internal static bool ShouldProbeDeviceCapabilities(
        bool isTestHost, bool isMobileRenderer, Architecture arch) =>
        !isTestHost && (isMobileRenderer || arch is Architecture.Arm64 or Architecture.Arm);

    /// <summary>Queries a local renderer once on its creating main thread, then releases it.</summary>
    /// <remarks>A local device permits main-thread capability queries without using the global
    /// renderer's thread-affine device. Its GPU and driver match the active Vulkan/D3D12 renderer.
    /// An unavailable local device conservatively falls back cleanly.</remarks>
    public static void InitializeOnMainThread()
    {
        if (Interlocked.Exchange(ref _initialized, 1) != 0) return;
        if (!ShouldProbeDeviceCapabilities(Engine_AppRoot.IsTestHost, Engine_Platform.IsMobileRenderer,
            RuntimeInformation.ProcessArchitecture))
        {
            return;
        }

        // Freed below, not disposed: a local device is an Object, and Dispose would leave it (and its memory) behind.
        RenderingDevice? device = RenderingServer.CreateLocalRenderingDevice();
        if (device is null)
        {
            GD.PushWarning("[tex] could not create local RenderingDevice for format probe; assuming native texture formats");
            return;
        }
        const RenderingDevice.TextureUsageBits usage =
            RenderingDevice.TextureUsageBits.SamplingBit | RenderingDevice.TextureUsageBits.CanUpdateBit;
        bool transcode = true, reduceNormalMaps = false, eacNormals = false;
        try
        {
            var settings = Engine_RefiiConfig.Read(out _);
            transcode = Engine_RefiiConfig.Bool(settings, "android_astc_textures", true);
            eacNormals = Engine_RefiiConfig.Bool(settings, "android_eac_normals", false);
            reduceNormalMaps = Engine_MemoryTier.IsLowRam;
        }
        catch (Exception) { }
        try
        {
            Volatile.Write(ref _policy, Engine_TextureFormatPolicy.Capture(true,
                format => device.TextureIsFormatSupportedForUsage(format, usage), transcode, reduceNormalMaps, eacNormals));
        }
        finally
        {
            device.Free();
        }
    }

    /// <summary>
    /// The image in the form <see cref="Engine_TextureUpload.CreateTexture"/> would upload it, for
    /// a worker preparing an image ahead of upload. Returns <paramref name="image"/> unchanged when
    /// no conversion is needed; otherwise returns a newly created caller-owned image.
    /// </summary>
    public static Image PrepareAhead(Image image, bool world = false) => Prepare(image, world);

    /// <summary>Prepares <paramref name="image"/> on the CPU for upload, indicating whether a new copy was allocated.</summary>
    internal static Image PrepareForUpload(Image image, bool world, out bool converted)
    {
        Image prepared = Prepare(image, world);
        converted = !ReferenceEquals(prepared, image);
        return prepared;
    }

    /// <summary>
    /// Prepares unique layers in parallel for <see cref="Engine_TextureUpload.CreateLayered"/>,
    /// returning the ordered array for upload and every newly allocated copy for caller disposal.
    /// </summary>
    internal static void PrepareLayered(
        Godot.Collections.Array<Image> images,
        bool world,
        out Godot.Collections.Array<Image> prepared,
        out Godot.Collections.Array preparedStorage,
        out List<Image> ownedCopies)
    {
        var unique = new List<Image>();
        var preparedOf = new Dictionary<Image, Image>();
        foreach (Image image in images)
        {
            if (preparedOf.TryAdd(image, image)) unique.Add(image);
        }

        var results = new Image?[unique.Count];
        ownedCopies = new List<Image>();
        prepared = new Godot.Collections.Array<Image>();
        // Array<T> exposes its same underlying native Array through this conversion;
        // only the untyped owner implements IDisposable in Godot 4.7.1.
        preparedStorage = (Godot.Collections.Array)prepared;
        try
        {
            // Side by side, and once for a layer that repeats an image: each is a transcode of its whole mip chain on a private image.
            Parallel.For(0, unique.Count, i => results[i] = Prepare(unique[i], world));
            for (int i = 0; i < results.Length; i++)
            {
                Image ready = results[i]!;
                preparedOf[unique[i]] = ready;
                if (!ReferenceEquals(ready, unique[i])) ownedCopies.Add(ready);
            }

            foreach (Image image in images) prepared.Add(preparedOf[image]);
        }
        catch
        {
            for (int i = 0; i < results.Length; i++)
            {
                if (results[i] is { } made && !ReferenceEquals(made, unique[i]) && !ownedCopies.Contains(made))
                {
                    made.Dispose();
                }
            }

            foreach (Image copy in ownedCopies) copy.Dispose();
            ownedCopies.Clear();
            preparedStorage.Dispose();
            throw;
        }
    }

    /// <summary>Overrides the captured format policy in unit tests.</summary>
    internal static void SetPolicyForTests(Engine_TextureFormatPolicy policy) => Volatile.Write(ref _policy, policy);

    /// <summary>Captures scalar upload metrics when capability adaptation is enabled.</summary>
    internal static void RecordUpload(TextureUploadKind kind, Image source, Image prepared)
    {
        if (!Policy.Enabled) return;
        Census.Record(kind, source.GetFormat(), prepared.GetFormat(), source.GetDataSize(),
            prepared.GetDataSize(), prepared.GetWidth(), prepared.GetHeight());
    }

    /// <summary>Duplicates only unsupported inputs and performs the renderer's equivalent conversion.</summary>
    /// <param name="image">An image with its original decoded/cache representation.</param>
    /// <param name="world">See <see cref="Engine_TextureFormatPolicy.DropsTopMip"/>.</param>
    /// <returns>The input itself if supported; otherwise a new caller-disposed compatible image.</returns>
    private static Image Prepare(Image image, bool world)
    {
        Engine_TextureFormatPolicy policy = Policy;
        if (!policy.Enabled) return image;
        Image.Format source = image.GetFormat();
        Image.Format target = policy.Target(source);
        if (source == target) return image;
        bool dropTopMip = policy.DropsTopMip(source, image.GetWidth(), image.GetHeight(), image.HasMipmaps(), world);
        if (target == Image.Format.Astc4X4)
        {
            using Image? smaller = dropTopMip ? WithoutTopMip(image) : null;
            Image? astc = Transcode(smaller ?? image, source == Image.Format.Dxt5);
            if (astc is not null) { Interlocked.Increment(ref _prepared); return astc; }
            target = Image.Format.Rgba8;
        }
        if (target == Image.Format.Etc2Rg11)
        {
            using Image? smaller = dropTopMip ? WithoutTopMip(image) : null;
            Image? eac = TranscodeEac(smaller ?? image);
            if (eac is not null) { Interlocked.Increment(ref _prepared); return eac; }
            target = Image.Format.Rg8;
        }
        Image copy = (dropTopMip ? WithoutTopMip(image) : null) ?? (Image)image.Duplicate();
        try
        {
            if (copy.IsCompressed())
            {
                Error result = copy.Decompress();
                if (result != Error.Ok)
                    throw new InvalidOperationException($"Texture decompression failed: {source}, {result}");
            }
            copy.Convert(target);
            Interlocked.Increment(ref _prepared);
            return copy;
        }
        catch { copy.Dispose(); throw; }
    }

    /// <summary>A new image from the second mip level down, or null if the chain does not fit that size.</summary>
    private static Image? WithoutTopMip(Image image)
    {
        using var levels = new Engine_ImageBytes(image);
        int offset = (int)image.GetMipmapOffset(1);
        var result = new Image();
        result.SetData(image.GetWidth() / 2, image.GetHeight() / 2, true, image.GetFormat(), levels.Span[offset..]);
        if (!result.IsEmpty()) return result;
        result.Dispose();
        return null;
    }

    /// <summary>A new EAC RG11 image of the same size and mip chain, or null if the payload is not whole blocks.</summary>
    private static Image? TranscodeEac(Image image)
    {
        using var bytes = new Engine_ImageBytes(image);
        ReadOnlySpan<byte> blocks = bytes.Span;
        byte[] eac = System.Buffers.ArrayPool<byte>.Shared.Rent(Math.Max(blocks.Length, 1));
        try
        {
            if (!Engine_EacTranscode.Transcode(blocks, eac.AsSpan(0, blocks.Length))) return null;
            var result = new Image();
            result.SetData(image.GetWidth(), image.GetHeight(), image.HasMipmaps(), Image.Format.Etc2Rg11,
                new ReadOnlySpan<byte>(eac, 0, blocks.Length));
            if (!result.IsEmpty()) return result;
            result.Dispose();
            return null;
        }
        finally { System.Buffers.ArrayPool<byte>.Shared.Return(eac); }
    }

    /// <summary>A new ASTC4x4 image of the same size and mip chain, or null if the payload is not
    /// whole blocks (the caller then falls back to RGBA8).</summary>
    private static Image? Transcode(Image image, bool bc3)
    {
        using var bytes = new Engine_ImageBytes(image);
        ReadOnlySpan<byte> blocks = bytes.Span;
        int length = blocks.Length / (bc3 ? 16 : 8) * 16;
        // Pooled: SetData copies it, and a fresh array per texture is large-object garbage that
        // only a gen2 collection returns.
        byte[] astc = System.Buffers.ArrayPool<byte>.Shared.Rent(Math.Max(length, 1));
        try
        {
            if (!Engine_AstcTranscode.Transcode(blocks, bc3, astc.AsSpan(0, length))) return null;
            var result = new Image();
            result.SetData(image.GetWidth(), image.GetHeight(), image.HasMipmaps(), Image.Format.Astc4X4,
                new ReadOnlySpan<byte>(astc, 0, length));
            if (!result.IsEmpty()) return result;
            result.Dispose();
            return null;
        }
        finally { System.Buffers.ArrayPool<byte>.Shared.Return(astc); }
    }
}
