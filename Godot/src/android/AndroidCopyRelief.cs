using System;
using System.IO;
using System.Runtime.InteropServices;

namespace Refii.AndroidRuntime;

/// <summary>
/// Keeps a multi-gigabyte copy (the picked ISO into private storage) from building up memory the
/// phone then has to fight for. Every <see cref="EveryBytes"/> written, the copy flushes what it wrote
/// to storage, tells the kernel those pages need not stay cached, and collects the spent read chunks.
/// </summary>
/// <remarks>
/// Issue 182: an 8 GB AYN Thor (Android 13) had the app killed for low memory three times while copying
/// the 7.8 GB Fable II ISO, at 25 to 56%, in the foreground, once with Android's own storage provider
/// dying first. The app itself was about 400 MB. Android 13's low-memory killer acts on memory pressure,
/// and a copy that writes as fast as it reads leaves the kernel to hold gigabytes of written file pages
/// until it gets round to them. Each 1 MiB chunk is also a new array that the runtime's large-object
/// space keeps until a full collection: on a Galaxy S10e the copy swung the app between about 470 and
/// 875 MB from that alone. Releasing both as the copy goes keeps its footprint flat, at the cost of
/// one flush and one collection per <see cref="EveryBytes"/> (a little over a hundred for the ISO).
/// </remarks>
public static class AndroidCopyRelief
{
    /// <summary>How much is copied between releases: 64 MiB, small next to any phone's memory and few enough releases to cost nothing.</summary>
    public const long EveryBytes = 64L * 1024 * 1024;

    /// <summary><c>POSIX_FADV_DONTNEED</c>: the written range need not stay in the page cache.</summary>
    private const int DontNeed = 4;

    /// <summary>Whether a release is due: <paramref name="written"/> has passed <paramref name="released"/> by <see cref="EveryBytes"/> or more.</summary>
    /// <param name="written">Bytes written so far.</param>
    /// <param name="released">Bytes written at the last release (0 before the first).</param>
    public static bool Due(long written, long released) => written - released >= EveryBytes;

    /// <summary>
    /// Flushes <paramref name="output"/> to storage, drops its pages from the page cache where the
    /// platform allows, and collects garbage so the copy's spent chunks are freed now.
    /// </summary>
    /// <param name="output">The file being written; left open and positioned where it was.</param>
    /// <returns>Whether the kernel took the advice to drop the pages; the flush and the collection happen either way.</returns>
    public static bool Release(FileStream output)
    {
        output.Flush(flushToDisk: true);
        bool dropped = DropCached(output);
        GC.Collect();
        return dropped;
    }

    /// <summary>
    /// Advises the kernel that <paramref name="output"/>'s pages need not stay cached. Only on Linux
    /// and Android, and never fatal: advice the platform refuses or cannot take leaves the copy as it was.
    /// </summary>
    private static bool DropCached(FileStream output)
    {
        if (!OperatingSystem.IsAndroid() && !OperatingSystem.IsLinux()) return false;
        try
        {
            int fd = (int)output.SafeFileHandle.DangerousGetHandle();
            return posix_fadvise64(fd, 0, 0, DontNeed) == 0;
        }
        catch (Exception error) when (error is DllNotFoundException or EntryPointNotFoundException)
        {
            return false;
        }
    }

    /// <summary>
    /// The 64-bit-offset form, present in Android's bionic and in glibc, so the offsets are 64-bit on
    /// every ABI; the plain name takes a 32-bit offset on 32-bit Android.
    /// </summary>
    [DllImport("libc.so", EntryPoint = "posix_fadvise64", CallingConvention = CallingConvention.Cdecl)]
    private static extern int posix_fadvise64(int fd, long offset, long length, int advice);
}
