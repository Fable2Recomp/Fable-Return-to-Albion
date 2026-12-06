using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using Godot;
using Refii.Bnk;
using Refii.Core;
using Refii.Host;

namespace Refii.Textures;

/// <summary>Finished character composites on disk, in the form they upload, across levels and launches.</summary>
/// <remarks>
/// A composite is decoded, blended, mipped, block-encoded and (when needed) transcoded on every
/// level load, for the same 80-130 images each time. A stored one is a file read.
///
/// KEYED BY WHAT IT WAS BUILT FROM: the composite's own key (its layers, weights, tints, modes),
/// what every texture it names is (where a shipped entry lies, or a mod's file's bytes), so a
/// modded texture can never answer with the form of the file it replaced, and the upload policy.
/// The folder is the build's, so a build that encodes differently never reads another's files;
/// the sweep deletes them. A composite built short of a layer, or across a remount, is not kept.
/// </remarks>
public static class Engine_CompositeCache
{
    /// <summary>The config key that turns this off.</summary>
    public const string ConfigKey = "android_composite_cache";

    /// <summary>A 512 x 512 composite is about 350 KB, and a level builds 80-130 of them.</summary>
    private const long BudgetBytes = 256L * 1048576;

    /// <summary>Bounded background write queue so main-thread commits never block on disk I/O.</summary>
    private const long MaximumQueuedBytes = 32L * 1024 * 1024;

    private static readonly string BuildStamp =
        typeof(Engine_CompositeCache).Assembly.ManifestModule.ModuleVersionId.ToString("N")[..8];

    private static readonly object Gate = new();
    private static readonly object WriteGate = new();
    private static readonly Func<string, byte[]?> MountRead = Refii.Models.Engine_BnkMeshLoader.ReadBytes;
    private static readonly Queue<PendingWrite> WriteQueue = new();

    private static bool _resolved;
    private static string? _directory;
    private static bool _writing;
    private static long _queuedBytes;

    private sealed record PendingWrite(string Path, int Width, int Height, int Format, bool Mipmaps, byte[] Payload);

    /// <summary>The folder composites are kept in, or null when disabled or on a test host.</summary>
    private static string? Folder
    {
        get
        {
            lock (Gate)
            {
                if (!_resolved)
                {
                    _resolved = true;
                    _directory = ResolveFolder();
                }

                return _directory;
            }
        }
    }

    private static string? ResolveFolder()
    {
        try
        {
            if (Engine_AppRoot.IsAnyTestRunner ||
                !Engine_RefiiConfig.Bool(Engine_RefiiConfig.Read(out _), ConfigKey, true))
            {
                return null;
            }

            string parent = Path.Combine(Engine_Title.Active.CacheDirectory, "composites");
            string folder = Path.Combine(parent, BuildStamp);
            var sweep = new Thread(() => Sweep(parent, folder, BudgetBytes))
            {
                IsBackground = true,
                Name = "refii-composite-sweep",
                Priority = ThreadPriority.Lowest,
            };
            sweep.Start();
            return folder;
        }
        catch (Exception)
        {
            return null;
        }
    }

    /// <summary>Points the cache at a scratch folder, or null to reset resolution.</summary>
    internal static void UseFolderForTests(string? folder)
    {
        FlushForTests();
        lock (Gate)
        {
            _resolved = folder is not null;
            _directory = folder;
        }
    }

    /// <summary>Sources read and hashed to name a composite, run total: the ones not known by where they lie.</summary>
    public static long SourcesHashed => Interlocked.Read(ref _sourcesHashed);

    private static long _sourcesHashed;

    /// <summary>The file name for a composite, or null when disk caching is off.</summary>
    /// <param name="compositeKey">The composite's in-memory key: original, slot, layers and overlays.</param>
    /// <param name="original">The texture a composite with no layers is built on.</param>
    /// <param name="layers">The layers it names.</param>
    /// <param name="overlays">The overlays it names, each with a bump.</param>
    public static string? Name(
        string compositeKey, uint original, HostBridge.GuestTextureLayer[] layers, HostBridge.GuestTextureLayer[] overlays)
    {
        if (Folder is null)
        {
            return null;
        }

        using Engine_Hash.Incremental sha = Engine_Hash.CreateIncrementalSha256();
        Dictionary<uint, byte[]?>? readMemo = null;
        sha.AppendData(Encoding.UTF8.GetBytes(compositeKey));
        sha.AppendData(Encoding.UTF8.GetBytes(Engine_TextureUpload.Policy.ToString()));
        AppendSource(sha, original, ref readMemo);
        foreach (HostBridge.GuestTextureLayer layer in layers)
        {
            AppendSource(sha, layer.Texture, ref readMemo);
        }

        foreach (HostBridge.GuestTextureLayer overlay in overlays)
        {
            AppendSource(sha, overlay.Texture, ref readMemo);
            AppendSource(sha, overlay.Bump, ref readMemo);
        }

        return Convert.ToHexString(sha.GetHashAndReset()).ToLowerInvariant() + ".bin";
    }

    /// <summary>
    /// What a texture's bytes are, as of now. A shipped bank entry is named by where it lies in banks
    /// unchanged since they were stated (<see cref="TexSourceIdentity"/>), with no read; anything
    /// else, a mod's file above all, is read and hashed each time, as a remount can change it under
    /// the same name. Nothing is remembered between calls, so nothing can go stale.
    /// </summary>
    private static void AppendSource(Engine_Hash.Incremental sha, uint texture, ref Dictionary<uint, byte[]?>? readMemo)
    {
        string? path = Engine_TexPathIndex.Resolve(texture);
        if (path is null)
        {
            sha.AppendData([0]);
            return;
        }

        if (Engine_TexSourceKeys.Lookup(path, MountRead, out BnkFileSystem? mount, out BnkFile? file) &&
            mount is not null && file is not null &&
            TexSourceIdentity.TryCompute(file, out TexSourceId id) &&
            Engine_TexSourceKeys.GenerationOf(mount) is { } generation)
        {
            sha.AppendData([1]);
            sha.AppendData(MemoryMarshal.AsBytes(new ReadOnlySpan<TexSourceId>(in id)));
            sha.AppendData(MemoryMarshal.AsBytes(new ReadOnlySpan<TexSourceId>(in generation)));
            return;
        }

        byte[]? bytes;
        if (readMemo is not null && readMemo.TryGetValue(texture, out bytes))
        {
            // Reuse within this single Name() call without changing per-slot hash framing.
        }
        else
        {
            Interlocked.Increment(ref _sourcesHashed);
            bytes = MountRead(path);
            readMemo ??= new Dictionary<uint, byte[]?>();
            readMemo[texture] = bytes;
        }
        sha.AppendData([bytes is null ? (byte)2 : (byte)3]);
        if (bytes is not null)
        {
            sha.AppendData(Engine_Hash.Sha256(bytes));
        }
    }

    /// <summary>
    /// Reads a stored composite from disk as a CPU <see cref="Image"/> without touching Godot's
    /// RenderingServer; safe to call on worker threads. Returns null if missing or corrupt.
    /// </summary>
    public static Image? TryLoadImage(string name)
    {
        string? folder = Folder;
        if (folder is null)
        {
            return null;
        }

        string path = Path.Combine(folder, name);
        if (!Engine_PreparedImageFile.TryReadPooled(path, out int width, out int height, out int format,
                out bool mipmaps, out byte[] payload, out int length))
        {
            return null;
        }

        try
        {
            var image = new Image();
            image.SetData(width, height, mipmaps, (Image.Format)format, new ReadOnlySpan<byte>(payload, 0, length));
            if (image.IsEmpty())
            {
                image.Dispose();
                return null;
            }

            // The sweep goes by this: what is used stays.
            try { File.SetLastWriteTimeUtc(path, DateTime.UtcNow); } catch (Exception) { }
            return image;
        }
        finally
        {
            System.Buffers.ArrayPool<byte>.Shared.Return(payload);
        }
    }

    /// <summary>The stored composite as a new texture, or null if there is none to use.</summary>
    public static ImageTexture? TryLoad(string name)
    {
        Image? image = TryLoadImage(name);
        if (image is null)
        {
            return null;
        }

        ImageTexture texture = Engine_TextureUpload.CreateTexture(image);
        Engine_TexLibrary.RegisterCpuImage(texture, image);
        return texture;
    }

    /// <summary>As <see cref="Engine_TextureUpload.CreateTexture"/> for a world material, keeping what it uploads under <paramref name="name"/>.</summary>
    /// <param name="image">The finished composite, left unchanged.</param>
    /// <param name="name">From <see cref="Name"/>.</param>
    public static ImageTexture UploadAndStore(Image image, string name)
    {
        Image prepared = Engine_TextureUpload.PrepareAhead(image, world: true);
        bool uploadedPrepared = false;
        try
        {
            if (prepared.IsEmpty() || Folder is not { } folder)
            {
                return Engine_TextureUpload.CreateTexture(image, world: true);
            }

            EnqueueStore(folder, name, prepared);
            ImageTexture texture = Engine_TextureUpload.CreateTexture(prepared);
            uploadedPrepared = true;
            return texture;
        }
        finally
        {
            if (!ReferenceEquals(prepared, image))
            {
                if (uploadedPrepared)
                {
                    Engine_TextureUpload.RetireTransientImage(prepared);
                }
                else
                {
                    prepared.Dispose();
                }
            }
        }
    }

    /// <summary>
    /// Main-thread upload equivalent of <see cref="UploadAndStore"/> for callers already inside an
    /// active <see cref="Engine_ServerSyncs.RunGpuUpload"/> scope (avoids re-entering GPU upload tracking).
    /// </summary>
    public static ImageTexture UploadAndStoreOnMainThread(Image image, string name)
    {
        Image prepared = Engine_TextureUpload.PrepareAhead(image, world: true);
        bool uploadedPrepared = false;
        try
        {
            if (prepared.IsEmpty() || Folder is not { } folder)
            {
                return Engine_TextureUpload.CreateTextureOnMainThread(image, world: true);
            }

            EnqueueStore(folder, name, prepared);
            ImageTexture texture = Engine_TextureUpload.CreateTextureOnMainThread(prepared);
            uploadedPrepared = true;
            return texture;
        }
        finally
        {
            if (!ReferenceEquals(prepared, image))
            {
                if (uploadedPrepared)
                {
                    Engine_TextureUpload.RetireTransientImage(prepared);
                }
                else
                {
                    prepared.Dispose();
                }
            }
        }
    }

    private static void EnqueueStore(string folder, string name, Image prepared)
    {
        using var bytes = new Engine_ImageBytes(prepared);
        byte[] copy = bytes.Span.ToArray();
        if (copy.Length == 0)
        {
            return;
        }

        var item = new PendingWrite(
            Path.Combine(folder, name),
            prepared.GetWidth(),
            prepared.GetHeight(),
            (int)prepared.GetFormat(),
            prepared.HasMipmaps(),
            copy);

        lock (WriteGate)
        {
            if (WriteQueue.Count > 0 && _queuedBytes + copy.Length > MaximumQueuedBytes)
            {
                return;
            }

            WriteQueue.Enqueue(item);
            _queuedBytes += copy.Length;
            if (!_writing)
            {
                _writing = true;
                var worker = new Thread(DrainWrites)
                {
                    IsBackground = true,
                    Name = "refii-composite-writer",
                    Priority = ThreadPriority.BelowNormal,
                };
                worker.Start();
            }
        }
    }

    private static void DrainWrites()
    {
        while (true)
        {
            PendingWrite item;
            lock (WriteGate)
            {
                if (WriteQueue.Count == 0)
                {
                    _writing = false;
                    Monitor.PulseAll(WriteGate);
                    return;
                }

                item = WriteQueue.Dequeue();
                _queuedBytes -= item.Payload.Length;
            }

            Engine_PreparedImageFile.TryWrite(
                item.Path, item.Width, item.Height, item.Format, item.Mipmaps, item.Payload);
        }
    }

    /// <summary>Waits until all queued composite disk writes have finished.</summary>
    internal static void FlushForTests()
    {
        lock (WriteGate)
        {
            while (WriteQueue.Count > 0 || _writing)
            {
                Monitor.Wait(WriteGate, 100);
            }
        }
    }

    /// <summary>Deletes other builds' folders and the longest unused files past the budget.</summary>
    internal static void Sweep(string parent, string current, long budget)
    {
        try
        {
            if (!Directory.Exists(parent))
            {
                return;
            }

            string keep = Path.GetFullPath(current);
            foreach (string directory in Directory.EnumerateDirectories(parent))
            {
                if (!string.Equals(Path.GetFullPath(directory), keep, StringComparison.Ordinal))
                {
                    try { Directory.Delete(directory, recursive: true); } catch (Exception) { }
                }
            }

            if (!Directory.Exists(current))
            {
                return;
            }

            var files = new List<FileInfo>(new DirectoryInfo(current).EnumerateFiles());
            long total = 0;
            foreach (FileInfo file in files)
            {
                total += file.Length;
            }

            if (total <= budget)
            {
                return;
            }

            files.Sort((a, b) => a.LastWriteTimeUtc.CompareTo(b.LastWriteTimeUtc));
            foreach (FileInfo file in files)
            {
                if (total <= budget)
                {
                    return;
                }

                long length = file.Length;
                try
                {
                    file.Delete();
                    total -= length;
                }
                catch (Exception) { }
            }
        }
        catch (Exception) { }
    }
}
