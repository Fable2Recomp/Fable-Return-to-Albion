using System;
using Godot;
using Refii.Core;

namespace Refii.Textures;

/// <summary>Creates and updates the engine's textures from decoded CPU images.</summary>
/// <remarks>Each call is Godot's own. On a GPU that cannot sample a game format, the image is
/// first prepared into one it can (<see cref="Engine_TexturePrepare"/>, once its policy has been
/// captured); the caller's image is never modified either way.</remarks>
public static class Engine_TextureUpload
{
    /// <summary>The captured upload policy; when disabled every format passes through unchanged.</summary>
    public static Engine_TextureFormatPolicy Policy => Engine_TexturePrepare.Policy;

    private sealed record UploadLayout(int Width, int Height, Image.Format Format, bool Mipmaps);
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<ImageTexture, UploadLayout> Layouts = new();
    private static bool? _isD3D12Driver;
    private static bool? _isSeparateRenderThread;

    /// <summary>Environment marker forwarded by the launcher when <c>--render-thread separate</c> is active.</summary>
    public const string SeparateRenderThreadEnvironmentVariable = "REFII_SEPARATE_RENDER_THREAD";

    /// <summary>True when the active RenderingServer driver is Direct3D 12.</summary>
    public static bool IsD3D12Driver => _isD3D12Driver ??=
        !Refii.Core.Engine_RdHealth.IsTestHost &&
        string.Equals(RenderingServer.GetCurrentRenderingDriverName(), "d3d12", StringComparison.OrdinalIgnoreCase);

    /// <summary>True when command-line arguments request <c>--render-thread separate</c>.</summary>
    public static bool HasSeparateRenderThreadArgs(System.Collections.Generic.IReadOnlyList<string>? args)
    {
        if (args is null)
        {
            return false;
        }

        for (int i = 0; i < args.Count - 1; i++)
        {
            if (string.Equals(args[i], "--render-thread", StringComparison.OrdinalIgnoreCase) &&
                string.Equals(args[i + 1], "separate", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Resolves whether Godot's separate render thread is active across the launcher environment
    /// marker, raw OS process argv (since Godot strips <c>--render-thread</c> before
    /// <c>OS.GetCmdlineArgs()</c>), Godot cmdline args, and <c>ProjectSettings</c>.
    /// </summary>
    /// <param name="envMarker">Value of <see cref="SeparateRenderThreadEnvironmentVariable"/>.</param>
    /// <param name="processArgs">Raw process arguments from <c>Environment.GetCommandLineArgs()</c>.</param>
    /// <param name="godotCmdlineArgs">Parsed user/engine arguments from <c>OS.GetCmdlineArgs()</c>.</param>
    /// <param name="projectThreadModel">Configured <c>rendering/driver/threads/thread_model</c> value.</param>
    /// <returns>True when separate-render-thread mode is enabled.</returns>
    public static bool ResolveIsSeparateRenderThread(
        string? envMarker,
        System.Collections.Generic.IReadOnlyList<string>? processArgs,
        System.Collections.Generic.IReadOnlyList<string>? godotCmdlineArgs,
        int projectThreadModel) =>
        string.Equals(envMarker, "1", StringComparison.Ordinal) ||
        string.Equals(envMarker, "separate", StringComparison.OrdinalIgnoreCase) ||
        HasSeparateRenderThreadArgs(processArgs) ||
        HasSeparateRenderThreadArgs(godotCmdlineArgs) ||
        projectThreadModel == 2;

    /// <summary>
    /// Controls whether <see cref="SetImage"/> verifies the RD texture backing after upload.
    /// In-place <c>texture.Update</c> calls reuse an already validated backing texture and skip
    /// redundant <c>TextureGetRdTexture</c> round-trips.
    /// </summary>
    /// <param name="updatedInPlace">True when <c>texture.Update</c> reused existing storage.</param>
    /// <param name="verifyOnCallerThread">True when synchronous verification is enabled on this thread.</param>
    /// <returns>True only when storage was freshly allocated/replaced and verification is wanted.</returns>
    public static bool ShouldVerifyRdBackingOnSetImage(bool updatedInPlace, bool verifyOnCallerThread) =>
        !updatedInPlace && verifyOnCallerThread;

    /// <summary>True when Godot is running with a dedicated separate render thread.</summary>
    public static bool IsSeparateRenderThread => _isSeparateRenderThread ??=
        !Refii.Core.Engine_RdHealth.IsTestHost &&
        ResolveIsSeparateRenderThread(
            System.Environment.GetEnvironmentVariable(SeparateRenderThreadEnvironmentVariable),
            System.Environment.GetCommandLineArgs(),
            OS.GetCmdlineArgs(),
            // Godot 4.8 does not register the setting when --render-thread decided; reading it then warns.
            ProjectSettings.HasSetting(ThreadModelSetting)
                ? ProjectSettings.GetSettingWithOverride(ThreadModelSetting).AsInt32()
                : 0);

    private const string ThreadModelSetting = "rendering/driver/threads/thread_model";

    /// <summary>
    /// Pure helper controlling synchronous <c>TextureGetRdTexture</c> verification: enabled on
    /// D3D12 only when running single-threaded or already on the render thread (avoiding
    /// <c>push_and_ret</c> round-trips across threads when <c>--render-thread separate</c> is active).
    /// </summary>
    public static bool ShouldVerifyRdBackingSynchronously(bool isD3D12, bool isSeparateRenderThread, bool isOnRenderThread) =>
        isD3D12 && (!isSeparateRenderThread || isOnRenderThread);

    /// <summary>Whether the caller thread should synchronously probe RD texture backing after upload.</summary>
    public static bool VerifyRdBackingOnCallerThread =>
        !Refii.Core.Engine_RdHealth.IsTestHost &&
        ShouldVerifyRdBackingSynchronously(IsD3D12Driver, IsSeparateRenderThread, RenderingServer.IsOnRenderThread());

    /// <summary>
    /// Pure helper verifying exact storage parity (<c>width, height, format, mipmaps</c>) required
    /// for an in-place <c>RS::texture_2d_update</c> without reallocating/replacing an <c>RD::Texture</c>.
    /// </summary>
    public static bool MatchesStorageLayout(
        int currentWidth, int currentHeight, Image.Format currentFormat, bool currentMipmaps,
        int newWidth, int newHeight, Image.Format newFormat, bool newMipmaps) =>
        currentWidth == newWidth &&
        currentHeight == newHeight &&
        currentFormat == newFormat &&
        currentMipmaps == newMipmaps;

    /// <summary>
    /// True when <paramref name="image"/> matches <paramref name="texture"/>'s uploaded dimensions,
    /// format, and mipmap state without performing any GPU readback.
    /// </summary>
    public static bool CanUpdateInPlace(ImageTexture texture, Image image)
    {
        if (texture is null || !GodotObject.IsInstanceValid(texture) || image is null || image.IsEmpty())
        {
            return false;
        }

        int newWidth = image.GetWidth();
        int newHeight = image.GetHeight();
        Image.Format newFormat = image.GetFormat();
        bool newMipmaps = image.HasMipmaps();

        if (Layouts.TryGetValue(texture, out UploadLayout? layout))
        {
            return MatchesStorageLayout(
                layout.Width, layout.Height, layout.Format, layout.Mipmaps,
                newWidth, newHeight, newFormat, newMipmaps);
        }

        int currentWidth = texture.GetWidth();
        int currentHeight = texture.GetHeight();
        if (currentWidth <= 0 || currentHeight <= 0)
        {
            return false;
        }

        if (MatchesStorageLayout(
                currentWidth, currentHeight, texture.GetFormat(), texture.HasMipmaps(),
                newWidth, newHeight, newFormat, newMipmaps))
        {
            Layouts.AddOrUpdate(texture, new UploadLayout(newWidth, newHeight, newFormat, newMipmaps));
            return true;
        }

        return false;
    }

    private static bool IsValidUploadImage(Image? image) =>
        image is not null &&
        GodotObject.IsInstanceValid(image) &&
        !image.IsEmpty() &&
        image.GetWidth() > 0 &&
        image.GetHeight() > 0 &&
        image.GetDataSize() > 0;

    /// <summary>
    /// Creates an <see cref="ImageTexture"/> from a non-empty <paramref name="image"/> and pins it
    /// against premature GC disposal while <c>CommandQueueMT</c> drains on the render thread.
    /// </summary>
    public static ImageTexture CreateFromImageSafe(Image? image)
    {
        if (Refii.Core.Engine_RdHealth.IsDeviceLost || !IsValidUploadImage(image))
        {
            return new ImageTexture();
        }

        ImageTexture created = ImageTexture.CreateFromImage(image!);
        PinUploadedImage(image);
        return created;
    }

    /// <summary>Creates a 2D texture from a caller-owned image.</summary>
    /// <param name="image">Caller-owned decoded image, which is never modified.</param>
    /// <returns>The ordinary Godot texture with capability-compatible storage.</returns>
    /// <param name="world">A world material's texture, which the low-memory tier may upload a size
    /// down; nothing that reads its own size to place itself may set this.</param>
    public static ImageTexture CreateTexture(Image image, bool world = false)
    {
        if (Refii.Core.Engine_RdHealth.IsDeviceLost || !IsValidUploadImage(image))
        {
            return new ImageTexture();
        }

        return Engine_ServerSyncs.RunGpuUpload(
            image.GetDataSize(),
            () => CreateTextureOnMainThread(image, world));
    }

    /// <summary>
    /// Creates an <see cref="ImageTexture"/> directly on the main thread inside an active
    /// batched <see cref="Engine_ServerSyncs.RunGpuUpload"/> scope without double-counting bytes.
    /// </summary>
    internal static ImageTexture CreateTextureOnMainThread(Image image, bool world = false)
    {
        if (Refii.Core.Engine_RdHealth.IsDeviceLost || !IsValidUploadImage(image))
        {
            return new ImageTexture();
        }

        Image prepared = Engine_TexturePrepare.PrepareForUpload(image, world, out bool converted);
        try
        {
            // A transcode or expand that came back empty would raise Godot's
            // `p_image.is_null() || p_image->is_empty()` with no name attached; upload the
            // decoded image as it is and say which one it was.
            if (prepared.IsEmpty())
            {
                GD.PushWarning($"[tex] upload prepared an EMPTY image from {image.GetWidth()}x{image.GetHeight()} " +
                    $"{image.GetFormat()} (mips {image.HasMipmaps()}); uploading the decoded image instead");
                if (converted)
                {
                    prepared.Dispose();
                    converted = false;
                }

                prepared = image;
            }

            if (!IsValidUploadImage(prepared))
            {
                return new ImageTexture();
            }

            ImageTexture created = ImageTexture.CreateFromImage(prepared);
            PinUploadedImage(prepared);
            Engine_TexturePrepare.RecordUpload(TextureUploadKind.Create2D, image, prepared);
            if (!Refii.Core.Engine_RdHealth.CheckTextureValid(
                    created.GetRid(), "Engine_TextureUpload.CreateTexture", verifyRdBacking: VerifyRdBackingOnCallerThread))
            {
                return created;
            }

            Layouts.AddOrUpdate(created, new UploadLayout(
                prepared.GetWidth(), prepared.GetHeight(), prepared.GetFormat(), prepared.HasMipmaps()));
            return created;
        }
        finally
        {
            if (converted)
            {
                RetireTransientImage(prepared);
            }
        }
    }

    /// <summary>
    /// The image in the form <see cref="CreateTexture"/> would upload it, for a worker that makes
    /// the image ahead of its texture; anything already uploadable comes back as itself.
    /// </summary>
    /// <remarks>CPU work on a private image only, safe on any thread. The caller owns both images
    /// and disposes the source when a new one comes back.</remarks>
    public static Image PrepareAhead(Image image, bool world = false) => Engine_TexturePrepare.PrepareAhead(image, world);

    /// <summary>Whether an image refresh may update existing storage in place instead of replacing it.</summary>
    public static bool CanUpdatePreparedInPlace(bool unconverted,
        int currentWidth, int currentHeight, Image.Format currentFormat, bool currentMipmaps,
        int newWidth, int newHeight, Image.Format newFormat, bool newMipmaps) =>
        unconverted && currentWidth > 0 && currentHeight > 0 &&
        MatchesStorageLayout(
            currentWidth, currentHeight, currentFormat, currentMipmaps,
            newWidth, newHeight, newFormat, newMipmaps);

    private static int _emptyWriteWarnings;

    private static void NoteEmptyWriteWarning(ImageTexture? texture, Image? prepared)
    {
        if (System.Threading.Interlocked.Increment(ref _emptyWriteWarnings) > 8)
        {
            return;
        }

        string name = texture is null || !GodotObject.IsInstanceValid(texture)
            ? "<invalid texture>"
            : (string.IsNullOrEmpty(texture.ResourcePath) ? texture.ResourceName : texture.ResourcePath);
        string state = prepared is null ? "null" : !GodotObject.IsInstanceValid(prepared) ? "disposed" : "empty";
        int w = texture is not null && GodotObject.IsInstanceValid(texture) ? texture.GetWidth() : 0;
        int h = texture is not null && GodotObject.IsInstanceValid(texture) ? texture.GetHeight() : 0;
        GD.PushWarning($"[tex] skipped {state} image write on '{name}' ({w}x{h})");
    }

    /// <summary>
    /// Writes <paramref name="prepared"/> into <paramref name="texture"/> inside an active
    /// <see cref="Engine_ServerSyncs.RunGpuUpload"/> scope, updating in place when allowed or replacing
    /// storage and recording its layout in <see cref="Layouts"/>.
    /// </summary>
    internal static bool WriteImage(ImageTexture texture, Image prepared, bool unconverted, bool allowD3D12Replace = true)
    {
        _ = unconverted;
        if (texture is null || !GodotObject.IsInstanceValid(texture) || !IsValidUploadImage(prepared))
        {
            NoteEmptyWriteWarning(texture, prepared);
            return false;
        }
        bool updatedInPlace = false;
        if (CanUpdateInPlace(texture, prepared))
        {
            texture.Update(prepared);
            PinUploadedImage(prepared);
            updatedInPlace = true;
        }
        else if (!allowD3D12Replace && IsD3D12Driver && texture.GetWidth() > 0 && texture.GetHeight() > 0)
        {
            return false;
        }
        else
        {
            texture.SetImage(prepared);
            PinUploadedImage(prepared);
            Layouts.AddOrUpdate(texture, new UploadLayout(
                prepared.GetWidth(), prepared.GetHeight(), prepared.GetFormat(), prepared.HasMipmaps()));
        }

        _ = Refii.Core.Engine_RdHealth.CheckTextureValid(
            texture.GetRid(), "Engine_TextureUpload.SetImage",
            verifyRdBacking: ShouldVerifyRdBackingOnSetImage(updatedInPlace, VerifyRdBackingOnCallerThread));
        return true;
    }

    /// <summary>Replaces or updates a 2D image using the same policy as its initial upload.</summary>
    /// <param name="texture">Caller-owned GPU texture.</param>
    /// <param name="image">Caller-owned replacement CPU image.</param>
    /// <param name="world">As <see cref="CreateTexture"/>.</param>
    /// <param name="allowD3D12Replace">
    /// When false on Direct3D 12, skips layout-changing <c>RS::texture_replace</c> on already
    /// initialized textures so live descriptor tables never reference a freed <c>ID3D12Resource</c>.
    /// </param>
    public static void SetImage(ImageTexture texture, Image image, bool world = false, bool allowD3D12Replace = true)
    {
        if (Refii.Core.Engine_RdHealth.IsDeviceLost ||
            texture is null || !GodotObject.IsInstanceValid(texture) ||
            !IsValidUploadImage(image))
        {
            return;
        }

        Engine_ServerSyncs.RunGpuUpload(image.GetDataSize(), () =>
        {
            if (Refii.Core.Engine_RdHealth.IsDeviceLost ||
                !GodotObject.IsInstanceValid(texture) ||
                !IsValidUploadImage(image))
            {
                return;
            }

            Image prepared = Engine_TexturePrepare.PrepareForUpload(image, world, out bool converted);
            bool uploaded = false;
            try
            {
                // As in CreateTexture: an empty prepared image is named here, never handed to
                // the server (`_texture_2d_update` refuses it without saying which texture).
                if (prepared.IsEmpty())
                {
                    GD.PushWarning($"[tex] replace prepared an EMPTY image from {image.GetWidth()}x{image.GetHeight()} " +
                        $"{image.GetFormat()} (mips {image.HasMipmaps()}); the texture keeps its previous image");
                    if (image.IsEmpty())
                    {
                        return;
                    }

                    if (converted)
                    {
                        prepared.Dispose();
                        converted = false;
                    }

                    prepared = image;
                }

                uploaded = WriteImage(texture, prepared, unconverted: !converted, allowD3D12Replace);
                if (uploaded)
                {
                    Engine_TexturePrepare.RecordUpload(TextureUploadKind.Replace2D, image, prepared);
                }
            }
            finally
            {
                if (converted)
                {
                    if (uploaded)
                    {
                        RetireTransientImage(prepared);
                    }
                    else
                    {
                        prepared.Dispose();
                    }
                }
            }
        });
    }

    /// <summary>Frames a transient <see cref="Image"/> passed to <c>texture.Update</c> is held before disposal.</summary>
    private const ulong TransientImageHoldFrames = 64;

    private static readonly object RetiredTransientImagesLock = new();
    private static readonly System.Collections.Generic.Queue<(Image Image, ulong After, ulong Epoch)> RetiredTransientImages = new();
    private static readonly System.Collections.Generic.Queue<(Image Image, ulong After, ulong Epoch)> PinnedUploadedImages = new();
    private static ulong _retireSubmitEpoch;
    private static long _renderAckEpoch;
    private static bool _barrierPending;

    /// <summary>True when a render-thread barrier completed with newer queued uploads and must re-arm via main-thread deferred dispatch. Pure.</summary>
    public static bool ShouldDeferBarrierRearmToMainThread(ulong retireSubmitEpoch, ulong completedEpoch) =>
        retireSubmitEpoch > completedEpoch;

    private static ulong AdvanceRenderBarrierLocked()
    {
        ulong epoch = ++_retireSubmitEpoch;
        if (!IsSeparateRenderThread || _barrierPending)
        {
            return epoch;
        }

        _barrierPending = true;
        ulong capturedEpoch = epoch;
        RenderingServer.CallOnRenderThread(Callable.From(() => CompleteRenderBarrier(capturedEpoch)));
        return epoch;
    }

    private static void RearmRenderBarrierFromMainThread()
    {
        ulong nextEpoch = 0;
        lock (RetiredTransientImagesLock)
        {
            if (_barrierPending)
            {
                return;
            }

            long ack = System.Threading.Interlocked.Read(ref _renderAckEpoch);
            if ((long)_retireSubmitEpoch > ack)
            {
                _barrierPending = true;
                nextEpoch = _retireSubmitEpoch;
            }
        }

        if (nextEpoch != 0)
        {
            RenderingServer.CallOnRenderThread(Callable.From(() => CompleteRenderBarrier(nextEpoch)));
        }
    }

    private static void CompleteRenderBarrier(ulong completedEpoch)
    {
        bool rearm;
        lock (RetiredTransientImagesLock)
        {
            long cur = System.Threading.Interlocked.Read(ref _renderAckEpoch);
            if ((long)completedEpoch > cur)
            {
                System.Threading.Interlocked.Exchange(ref _renderAckEpoch, (long)completedEpoch);
            }

            // Never call CallOnRenderThread directly from the render thread: RenderingServerWrapMT
            // executes same-thread calls synchronously without queueing behind pending CommandQueueMT
            // main-thread uploads. Bounce the re-arm onto the main thread instead.
            rearm = ShouldDeferBarrierRearmToMainThread(_retireSubmitEpoch, completedEpoch);
            _barrierPending = false;
        }

        if (rearm)
        {
            Callable.From(RearmRenderBarrierFromMainThread).CallDeferred();
        }
    }

    /// <summary>
    /// Keeps a strong managed reference to an uploaded <see cref="Image"/> alive for
    /// <see cref="TransientImageHoldFrames"/> drawn frames without disposing it, preventing the
    /// .NET finalizer from freeing fire-and-forget wrappers before Godot's separate render thread
    /// executes <c>_texture_2d_update</c>.
    /// </summary>
    internal static void PinUploadedImage(Image? image)
    {
        if (image is null || Refii.Core.Engine_RdHealth.IsTestHost)
        {
            return;
        }

        ulong now = (ulong)System.Math.Max(0, Engine.GetFramesDrawn());
        bool separate = IsSeparateRenderThread;
        long ack = separate ? System.Threading.Interlocked.Read(ref _renderAckEpoch) : long.MaxValue;
        lock (RetiredTransientImagesLock)
        {
            while (PinnedUploadedImages.Count > 0)
            {
                (_, ulong after, ulong epoch) = PinnedUploadedImages.Peek();
                if (after > now || (separate && (long)epoch > ack))
                {
                    break;
                }
                PinnedUploadedImages.Dequeue();
            }

            ulong submitEpoch = separate ? AdvanceRenderBarrierLocked() : 0UL;
            PinnedUploadedImages.Enqueue((image, now + TransientImageHoldFrames, submitEpoch));
        }
    }

    /// <summary>
    /// Deterministically retires a transient <see cref="Image"/> wrapper after both
    /// <see cref="TransientImageHoldFrames"/> rendered frames and a render-thread barrier epoch
    /// advance (under <c>--render-thread separate</c>), eliminating premature disposal races.
    /// </summary>
    /// <param name="image">Transient CPU image whose upload has already been submitted.</param>
    public static void RetireTransientImage(Image? image)
    {
        if (image is null || Refii.Core.Engine_RdHealth.IsTestHost)
        {
            return;
        }

        ulong now = (ulong)System.Math.Max(0, Engine.GetFramesDrawn());
        bool separate = IsSeparateRenderThread;
        long ack = separate ? System.Threading.Interlocked.Read(ref _renderAckEpoch) : long.MaxValue;
        System.Collections.Generic.List<Image>? matured = null;
        lock (RetiredTransientImagesLock)
        {
            while (RetiredTransientImages.Count > 0)
            {
                (_, ulong after, ulong epoch) = RetiredTransientImages.Peek();
                if (after > now || (separate && (long)epoch > ack))
                {
                    break;
                }
                matured ??= new System.Collections.Generic.List<Image>();
                matured.Add(RetiredTransientImages.Dequeue().Image);
            }

            ulong submitEpoch = separate ? AdvanceRenderBarrierLocked() : 0UL;
            RetiredTransientImages.Enqueue((image, now + TransientImageHoldFrames, submitEpoch));
        }

        if (matured is not null)
        {
            foreach (Image old in matured)
            {
                old.Dispose();
            }
        }
    }

    private const int MaxPooledImagesPerLayout = 8;

    private readonly record struct PooledImageKey(int Width, int Height, bool UseMipmaps, Image.Format Format);

    private static readonly System.Collections.Generic.Queue<(PooledImageKey Key, Image Image, ulong After, ulong Epoch)> PendingPoolImages = new();
    private static readonly System.Collections.Generic.Dictionary<PooledImageKey, System.Collections.Generic.Stack<Image>> FreePoolImages = new();

    /// <summary>
    /// True once both <see cref="TransientImageHoldFrames"/> and any separate-render-thread barrier
    /// epoch have passed so a previously uploaded pooled <see cref="Image"/> can be safely mutated. Pure.
    /// </summary>
    public static bool IsBarrierMatured(
        ulong afterFrame,
        ulong nowFrame,
        bool isSeparateRenderThread,
        ulong submitEpoch,
        long ackEpoch) =>
        afterFrame <= nowFrame && (!isSeparateRenderThread || (long)submitEpoch <= ackEpoch);

    private static Image AcquirePooledImage(int width, int height, bool useMipmaps, Image.Format format, byte[] data)
    {
        if (Refii.Core.Engine_RdHealth.IsTestHost)
        {
            return Image.CreateFromData(width, height, useMipmaps, format, data);
        }

        ulong now = (ulong)System.Math.Max(0, Engine.GetFramesDrawn());
        bool separate = IsSeparateRenderThread;
        long ack = separate ? System.Threading.Interlocked.Read(ref _renderAckEpoch) : long.MaxValue;
        var key = new PooledImageKey(width, height, useMipmaps, format);
        System.Collections.Generic.List<Image>? overflow = null;
        Image? reused = null;

        lock (RetiredTransientImagesLock)
        {
            while (PendingPoolImages.Count > 0)
            {
                (PooledImageKey pKey, Image pImg, ulong after, ulong epoch) = PendingPoolImages.Peek();
                if (!IsBarrierMatured(after, now, separate, epoch, ack))
                {
                    break;
                }

                PendingPoolImages.Dequeue();
                if (!FreePoolImages.TryGetValue(pKey, out var stack))
                {
                    stack = new System.Collections.Generic.Stack<Image>(MaxPooledImagesPerLayout);
                    FreePoolImages[pKey] = stack;
                }

                if (stack.Count < MaxPooledImagesPerLayout)
                {
                    stack.Push(pImg);
                }
                else
                {
                    overflow ??= new System.Collections.Generic.List<Image>();
                    overflow.Add(pImg);
                }
            }

            if (FreePoolImages.TryGetValue(key, out var free) && free.Count > 0)
            {
                reused = free.Pop();
            }
        }

        if (overflow is not null)
        {
            foreach (Image extra in overflow)
            {
                extra.Dispose();
            }
        }

        if (reused is not null && GodotObject.IsInstanceValid(reused))
        {
            reused.SetData(width, height, useMipmaps, format, data);
            if (IsValidUploadImage(reused))
            {
                return reused;
            }
            reused.Dispose();
        }

        return Image.CreateFromData(width, height, useMipmaps, format, data);
    }

    private static void ReturnPooledImage(int width, int height, bool useMipmaps, Image.Format format, Image image)
    {
        if (Refii.Core.Engine_RdHealth.IsTestHost)
        {
            return;
        }

        ulong now = (ulong)System.Math.Max(0, Engine.GetFramesDrawn());
        bool separate = IsSeparateRenderThread;
        var key = new PooledImageKey(width, height, useMipmaps, format);
        lock (RetiredTransientImagesLock)
        {
            ulong submitEpoch = separate ? AdvanceRenderBarrierLocked() : 0UL;
            PendingPoolImages.Enqueue((key, image, now + TransientImageHoldFrames, submitEpoch));
        }
    }

    /// <summary>
    /// Updates an existing <see cref="ImageTexture"/> using a render-barrier-safe pooled <see cref="Image"/>.
    /// </summary>
    /// <remarks>
    /// `--render-thread separate` / D3D12 safety: pooled images are NEVER popped and mutated via
    /// <c>image.SetData(...)</c> until both <see cref="TransientImageHoldFrames"/> and the render-thread
    /// barrier epoch confirm <c>CommandQueueMT</c> has finished reading the prior upload.
    /// </remarks>
    public static void UpdateFromData(
        ImageTexture? texture, int width, int height, bool useMipmaps, Image.Format format, byte[] data)
    {
        if (Refii.Core.Engine_RdHealth.IsDeviceLost ||
            texture is null || !GodotObject.IsInstanceValid(texture) ||
            width <= 0 || height <= 0 || data is null || data.Length == 0)
        {
            return;
        }

        Image image = AcquirePooledImage(width, height, useMipmaps, format, data);
        if (image is null || image.IsEmpty())
        {
            return;
        }

        SetImage(texture, image, allowD3D12Replace: false);
        ReturnPooledImage(width, height, useMipmaps, format, image);
    }

    /// <summary>Uploads cube/array layers, leaving the source images intact.</summary>
    /// <param name="texture">A cubemap or 2D array owned by the caller.</param>
    /// <param name="images">Uniform source layers, left intact after upload.</param>
    /// <returns>Godot's normal layered creation result.</returns>
    /// <param name="world">As <see cref="CreateTexture"/>.</param>
    public static Error CreateLayered(ImageTextureLayered texture, Godot.Collections.Array<Image> images, bool world = false)
    {
        if (Refii.Core.Engine_RdHealth.IsDeviceLost)
        {
            return Error.Failed;
        }

        if (images is null || images.Count == 0)
        {
            return Error.InvalidParameter;
        }

        long bytes = 0;
        for (int i = 0; i < images.Count; i++)
        {
            if (images[i] is not { } layer || !GodotObject.IsInstanceValid(layer) || layer.IsEmpty())
            {
                return Error.InvalidParameter;
            }

            bytes += layer.GetDataSize();
        }

        return Engine_ServerSyncs.RunGpuUpload(bytes, () =>
        {
            if (Refii.Core.Engine_RdHealth.IsDeviceLost)
            {
                return Error.Failed;
            }

            Engine_TextureFormatPolicy policy = Policy;
            if (!policy.RequiresPreparation)
            {
                Error direct = texture.CreateFromImages(images);
                if (direct == Error.Ok)
                {
                    for (int i = 0; i < images.Count; i++)
                    {
                        PinUploadedImage(images[i]);
                    }

                    _ = Refii.Core.Engine_RdHealth.CheckTextureValid(
                        texture.GetRid(), "Engine_TextureUpload.CreateLayered", verifyRdBacking: VerifyRdBackingOnCallerThread);
                    if (policy.Enabled)
                    {
                        for (int i = 0; i < images.Count; i++)
                        {
                            Engine_TexturePrepare.RecordUpload(TextureUploadKind.Layer, images[i], images[i]);
                        }
                    }
                }

                GC.KeepAlive(images);
                return direct;
            }

            Engine_TexturePrepare.PrepareLayered(images, world,
                out Godot.Collections.Array<Image> prepared,
                out Godot.Collections.Array preparedStorage,
                out System.Collections.Generic.List<Image> ownedCopies);
            bool uploaded = false;
            try
            {
                Error created = texture.CreateFromImages(prepared);
                uploaded = created == Error.Ok;
                if (uploaded)
                {
                    for (int i = 0; i < prepared.Count; i++)
                    {
                        PinUploadedImage(prepared[i]);
                    }

                    _ = Refii.Core.Engine_RdHealth.CheckTextureValid(
                        texture.GetRid(), "Engine_TextureUpload.CreateLayered", verifyRdBacking: VerifyRdBackingOnCallerThread);
                    for (int i = 0; i < images.Count; i++)
                    {
                        Engine_TexturePrepare.RecordUpload(TextureUploadKind.Layer, images[i], prepared[i]);
                    }
                }

                GC.KeepAlive(images);
                return created;
            }
            finally
            {
                foreach (Image copy in ownedCopies)
                {
                    if (uploaded)
                    {
                        RetireTransientImage(copy);
                    }
                    else
                    {
                        copy.Dispose();
                    }
                }

                preparedStorage.Dispose();
            }
        });
    }
}
