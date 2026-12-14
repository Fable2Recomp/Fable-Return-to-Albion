using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Godot;

namespace Refii.Core;

/// <summary>Cross-platform hardware/configured RAM tier for memory-budgeted caches and collectors.</summary>
public enum MemoryTier
{
    Low = 0,
    Medium = 1,
    High = 2,
}

/// <summary>
/// Cross-platform RAM-tier detection and load-time memory release (`low_ram_mode` / `android_memory_release`),
/// giving memory the runtime has finished with back during a level build on Low and Medium RAM systems.
/// </summary>
/// <remarks>
/// The .NET GC keeps a build's decode buffers and the gaps a departed region left until something
/// makes it collect, and the post-load compaction comes only at the END of a build, after its peak.
/// So a build collects as it grows (<see cref="PumpLoad"/>) on Low/Medium RAM devices, while
/// <see cref="Refii.Game.GameWorld"/>'s region retirement compacts in its last pass.
/// </remarks>
public static class Engine_MemoryTier
{
    /// <summary>The setting that turns load-time memory release off.</summary>
    public const string Key = "android_memory_release";

    /// <summary>The managed growth during a level build that asks for a collection.</summary>
    public const long LoadStepBytes = 200L << 20;

    /// <summary>Tighter managed growth step on Low-RAM systems (100 MB).</summary>
    public const long LowRamLoadStepBytes = 100L << 20;

    /// <summary>Managed heap threshold above which Low-RAM level-load collections compact LOH.</summary>
    public const long LowRamCompactHeapThresholdBytes = 384L << 20;

    /// <summary>The least time between two collections during a level build.</summary>
    public const double LoadCollectionGapSeconds = 3;

    /// <summary>The setting that runs a level build's forced collection on its own thread on faster cores.</summary>
    public const string BigCoreThreadKey = "android_gc_big_core_thread";

    /// <summary>The setting that makes a level build's forced collection a background one.</summary>
    public const string NonBlockingKey = "android_gc_nonblocking";

    /// <summary>The setting that holds a level build's forced collection back until the memory asks for it, in MB; 0 is off.</summary>
    public const string CeilingKey = "android_gc_load_ceiling_mb";

    /// <summary>Under this much headroom (MemAvailable + SwapFree, or available GC memory), <see cref="NearLimit"/> collects regardless of heap size.</summary>
    public const long LoadHeadroomFloorBytes = 1200L << 20;

    /// <summary>The thread name used by a dedicated load-time GC collection thread.</summary>
    public const string LoadCollectionThreadName = "refii-load-gc";

    /// <summary>Under this much memory (below typical 8 GB devices' ~7.6 GB) counts as Low hardware RAM on desktop.</summary>
    public const long LowRamKilobytes = 7L * 1024 * 1024;

    /// <summary>Low-RAM threshold in bytes (7 GiB).</summary>
    public const long LowRamThresholdBytes = LowRamKilobytes * 1024L;

    /// <summary>Low-RAM threshold in KiB for unified-memory Android handhelds/phones (8 GiB).</summary>
    public const long AndroidLowRamKilobytes = 8L * 1024 * 1024;

    /// <summary>Low-RAM threshold in bytes for unified-memory Android devices (8 GiB).</summary>
    public const long AndroidLowRamThresholdBytes = AndroidLowRamKilobytes * 1024L;

    /// <summary>High-RAM threshold in bytes (12 GiB).</summary>
    public const long HighRamThresholdBytes = 12L << 30;

    /// <summary>Preferred cross-platform setting key selecting low-memory mode ("auto", "on", or "off").</summary>
    public const string LowRamModeKey = "low_ram_mode";

    /// <summary>Legacy setting key alias preserved for backward config compatibility.</summary>
    public const string LegacyLowRamModeKey = "android_low_ram_mode";

    /// <summary>The decoded hero texture sources kept in the low-memory tier, in MB, when none is set.</summary>
    public const int LowRamHeroSourceMegabytes = 32;

    private static readonly Lazy<MemoryTier> _hardwareTier = new(() =>
        ClassifyTotalMemoryBytes(ReadTotalMemoryBytes(), Engine_Platform.IsAndroid));
    private static readonly Lazy<bool> _isLowRam = new(ReadLowRamMode);

    private static long _loadBaseline = -1;
    private static long _loadChecked;
    private static long _loadCollected;
    private static bool _loadWanted;
    private static LoadPlan _loadPlan;
    private static int _loadStepsPassed;
    private static long _loadLowestHeadroom;
    private static Task? _loadCollection;

    /// <summary>
    /// Optional platform delegate (e.g. Android CPU affinity/nice placement) invoked on the dedicated
    /// load-time GC thread. Parameter is <c>background</c>; return value describes placement for logs.
    /// </summary>
    public static Func<bool, string>? PlaceLoadCollectionThread { get; set; }

    /// <summary>How a level build runs its forced collection: all off is the default.</summary>
    /// <param name="BigCoreThread"><see cref="BigCoreThreadKey"/>.</param>
    /// <param name="NonBlocking"><see cref="NonBlockingKey"/>.</param>
    /// <param name="CeilingBytes"><see cref="CeilingKey"/>, in bytes.</param>
    public readonly record struct LoadPlan(bool BigCoreThread, bool NonBlocking, long CeilingBytes)
    {
        /// <summary>Whether anything differs from the default.</summary>
        public bool Any => BigCoreThread || NonBlocking || CeilingBytes > 0;
    }

    /// <summary>The hardware memory tier classified from detected system RAM.</summary>
    public static MemoryTier HardwareTier => _hardwareTier.Value;

    /// <summary>
    /// Whether low-memory behavior is active for this launch (reduced decoded caches, on-demand non-core
    /// UI books, reduced normal maps, compact corpse cap, and disk-backed FX prefetch).
    /// </summary>
    public static bool IsLowRam => _isLowRam.Value;

    /// <summary>Effective memory tier after applying the user's <c>low_ram_mode</c> override.</summary>
    public static MemoryTier EffectiveTier => ResolveEffectiveTier(HardwareTier, IsLowRam);

    /// <summary>Classifies a physical memory byte count into Low (&lt;7 GiB), Medium (&lt;12 GiB), or High.</summary>
    public static MemoryTier ClassifyTotalMemoryBytes(long totalBytes) =>
        ClassifyTotalMemoryBytes(totalBytes, unifiedMemoryPlatform: false);

    /// <summary>
    /// Classifies a physical memory byte count into Low, Medium, or High, using an 8 GiB cutoff
    /// on unified-memory platforms (Android) and 7 GiB on discrete desktop platforms.
    /// </summary>
    public static MemoryTier ClassifyTotalMemoryBytes(long totalBytes, bool unifiedMemoryPlatform)
    {
        if (totalBytes <= 0)
        {
            return MemoryTier.High;
        }

        long lowThreshold = unifiedMemoryPlatform ? AndroidLowRamThresholdBytes : LowRamThresholdBytes;
        if (totalBytes < lowThreshold)
        {
            return MemoryTier.Low;
        }

        return totalBytes < HighRamThresholdBytes ? MemoryTier.Medium : MemoryTier.High;
    }

    /// <summary>Resolves the effective tier from detected hardware tier and the active low-RAM toggle.</summary>
    public static MemoryTier ResolveEffectiveTier(MemoryTier hardwareTier, bool isLowRam) =>
        isLowRam ? MemoryTier.Low : (hardwareTier == MemoryTier.Low ? MemoryTier.Medium : hardwareTier);

    /// <summary>Reads total physical memory across platforms via .NET GC memory info, falling back to <c>/proc/meminfo</c>.</summary>
    public static long ReadTotalMemoryBytes()
    {
        long bytes = GC.GetGCMemoryInfo().TotalAvailableMemoryBytes;
        if (bytes > 0)
        {
            return bytes;
        }

        long kb = ReadProcMeminfoKilobytes("MemTotal:");
        return kb > 0 ? kb * 1024L : 0;
    }

    /// <summary>Whether detected system memory falls in <see cref="MemoryTier.Low"/>; unreadable counts as false.</summary>
    public static bool IsLowRamHardware() => HardwareTier == MemoryTier.Low;

    /// <summary>Whether detected system memory is strictly below 7 GiB (4–6 GB devices).</summary>
    public static bool IsUltraLowRamHardware() => ReadTotalMemoryBytes() is > 0 and < LowRamThresholdBytes;

    /// <summary>The tier a setting asks for: "on" and "off" as written, anything else by the hardware RAM.</summary>
    /// <param name="mode">The setting's value, lower case.</param>
    /// <param name="lowRamHardware">Whether hardware RAM is below <see cref="LowRamThresholdBytes"/>.</param>
    public static bool ResolveLowRamMode(string mode, bool lowRamHardware) =>
        mode == "on" || (mode != "off" && lowRamHardware);

    /// <summary>Resolves low-RAM mode from config values, checking <see cref="LowRamModeKey"/> then <see cref="LegacyLowRamModeKey"/>.</summary>
    public static bool ResolveLowRamMode(IReadOnlyDictionary<string, string> values, bool lowRamHardware)
    {
        string mode = "auto";
        if (values.TryGetValue(LowRamModeKey, out string? preferred) && !string.IsNullOrWhiteSpace(preferred))
        {
            mode = preferred.Trim().ToLowerInvariant();
        }
        else if (values.TryGetValue(LegacyLowRamModeKey, out string? legacy) && !string.IsNullOrWhiteSpace(legacy))
        {
            mode = legacy.Trim().ToLowerInvariant();
        }

        return ResolveLowRamMode(mode, lowRamHardware);
    }

    private static bool ReadLowRamMode()
    {
        IReadOnlyDictionary<string, string>? values = null;
        string rawMode = "auto";
        try
        {
            values = Engine_RefiiConfig.Read(out _);
            if (values.TryGetValue(LowRamModeKey, out string? preferred) && !string.IsNullOrWhiteSpace(preferred))
            {
                rawMode = preferred.Trim().ToLowerInvariant();
            }
            else if (values.TryGetValue(LegacyLowRamModeKey, out string? legacy) && !string.IsNullOrWhiteSpace(legacy))
            {
                rawMode = legacy.Trim().ToLowerInvariant();
            }
        }
        catch (Exception)
        {
        }

        bool low = ResolveLowRamMode(rawMode, IsLowRamHardware());
        Log($"[memory-tier] hardware={HardwareTier}, low-memory={(low ? "on" : "off")} (setting={rawMode})");
        return low;
    }

    private static void Log(string message)
    {
        if (!Engine_AppRoot.IsTestHost)
        {
            GD.Print(message);
        }
    }

    /// <summary>The load collection plan requested by config.</summary>
    public static LoadPlan LoadPlanFrom(IReadOnlyDictionary<string, string> values) => new(
        Engine_RefiiConfig.Bool(values, BigCoreThreadKey, false),
        Engine_RefiiConfig.Bool(values, NonBlockingKey, false),
        Math.Max(0L, Engine_RefiiConfig.Int(values, CeilingKey, 0)) << 20);

    private static LoadPlan ReadLoadPlan()
    {
        try
        {
            return LoadPlanFrom(Engine_RefiiConfig.Read(out _));
        }
        catch (Exception)
        {
            return default;
        }
    }

    /// <summary>
    /// One frame of a level build on Low/Medium RAM systems: a full collection once the managed heap has grown a step.
    /// </summary>
    /// <param name="loading">Whether a world build holds the game.</param>
    public static void PumpLoad(bool loading)
    {
        if (EffectiveTier == MemoryTier.High)
        {
            return;
        }

        if (!loading)
        {
            if (_loadBaseline >= 0 && _loadPlan.CeilingBytes > 0)
            {
                Log($"[memory-release] level build: {_loadStepsPassed} step(s) under the {_loadPlan.CeilingBytes >> 20} MB ceiling passed without a collection, " +
                    $"lowest headroom read {(_loadLowestHeadroom == long.MaxValue ? "none" : $"{_loadLowestHeadroom >> 20} MB")}");
            }

            _loadBaseline = -1;
            return;
        }

        long now = Stopwatch.GetTimestamp();
        if (_loadBaseline < 0)
        {
            _loadBaseline = GC.GetTotalMemory(false);
            _loadCollected = _loadChecked = now;
            _loadWanted = Wanted();
            _loadPlan = ReadLoadPlan();
            _loadStepsPassed = 0;
            _loadLowestHeadroom = long.MaxValue;
            if (_loadPlan.Any)
            {
                Log($"[memory-release] level build plan: {_loadPlan}");
            }

            return;
        }

        if (!_loadWanted || _loadCollection is { IsCompleted: false }) return;
        if (now - _loadChecked < Stopwatch.Frequency) return;
        _loadChecked = now;
        long managed = GC.GetTotalMemory(false);
        double sinceCollection = (now - _loadCollected) / (double)Stopwatch.Frequency;
        if (managed < _loadBaseline) _loadBaseline = managed;
        bool isLowRam = EffectiveTier == MemoryTier.Low;
        long headroom = (isLowRam || _loadPlan.CeilingBytes > 0) ? ReadHeadroomBytes() : -1;
        if (headroom >= 0) _loadLowestHeadroom = Math.Min(_loadLowestHeadroom, headroom);
        if (!ShouldCollectForLoad(managed, _loadBaseline, sinceCollection, isLowRam, headroom)) return;
        if (_loadPlan.CeilingBytes > 0 && !NearLimit(managed, _loadPlan.CeilingBytes, headroom))
        {
            ++_loadStepsPassed;
            return;
        }

        bool compact = isLowRam && (managed >= LowRamCompactHeapThresholdBytes ||
            (headroom >= 0 && headroom < LoadHeadroomFloorBytes));
        _loadCollected = now;
        LoadPlan plan = _loadPlan;
        _loadCollection = plan.BigCoreThread
            ? RunOnDedicatedThread(plan, managed, compact)
            : Task.Run(() => CollectForLoad(plan, managed, compact, string.Empty));
    }

    private static void CollectForLoad(LoadPlan plan, long managed, bool compact, string placed)
    {
        long started = Stopwatch.GetTimestamp();
        if (plan.NonBlocking)
        {
            GC.Collect(2, GCCollectionMode.Forced, blocking: false, compacting: false);
            Volatile.Write(ref _loadBaseline, managed);
            Log($"[memory-release] level build: background collection asked for at {managed / 1048576} MB, call took " +
                $"{Stopwatch.GetElapsedTime(started).TotalMilliseconds:0} ms{placed}");
            return;
        }

        if (compact)
        {
            System.Runtime.GCSettings.LargeObjectHeapCompactionMode =
                System.Runtime.GCLargeObjectHeapCompactionMode.CompactOnce;
        }
        GC.Collect(2, GCCollectionMode.Forced, blocking: true, compacting: compact);
        long after = GC.GetTotalMemory(false);
        Volatile.Write(ref _loadBaseline, after);
        string compactNote = compact ? " (compacting)" : string.Empty;
        Log($"[memory-release] level build: collected {managed / 1048576} -> {after / 1048576} MB live in " +
            $"{Stopwatch.GetElapsedTime(started).TotalMilliseconds:0} ms{compactNote}{placed}");
    }

    private static Task RunOnDedicatedThread(LoadPlan plan, long managed, bool compact)
    {
        var done = new TaskCompletionSource();
        new Thread(() =>
        {
            try
            {
                Func<bool, string>? place = PlaceLoadCollectionThread;
                string placed = place is not null
                    ? $" ({place(plan.NonBlocking)}, began on cpu{Thread.GetCurrentProcessorId()})"
                    : string.Empty;
                CollectForLoad(plan, managed, compact, placed);
            }
            catch (Exception error)
            {
                Log($"[memory-release] level build: the collection thread failed: {error.Message}");
            }
            finally
            {
                done.SetResult();
            }
        }) { IsBackground = true, Name = LoadCollectionThreadName }.Start();
        return done.Task;
    }

    /// <summary>Whether a level build's managed growth asks for a collection now.</summary>
    public static bool ShouldCollect(long managed, long baseline, double sinceCollection) =>
        ShouldCollectForLoad(managed, baseline, sinceCollection, isLowRam: false, headroomBytes: -1);

    /// <summary>
    /// Whether a level build should trigger a GC collection now, factoring in tighter Low-RAM
    /// growth steps (100 MB) and OS available-memory headroom on Low-RAM systems.
    /// </summary>
    public static bool ShouldCollectForLoad(
        long managed,
        long baseline,
        double sinceCollection,
        bool isLowRam,
        long headroomBytes)
    {
        if (sinceCollection < LoadCollectionGapSeconds)
        {
            return false;
        }

        long step = isLowRam ? LowRamLoadStepBytes : LoadStepBytes;
        if (managed - baseline >= step)
        {
            return true;
        }

        return isLowRam && headroomBytes >= 0 && headroomBytes < LoadHeadroomFloorBytes;
    }

    /// <summary>Whether a growth step is worth collecting given the heap ceiling and system headroom.</summary>
    public static bool NearLimit(long managed, long ceiling, long headroom) =>
        managed >= ceiling || headroom < LoadHeadroomFloorBytes;

    /// <summary>/proc/meminfo's MemAvailable plus SwapFree in bytes, or -1 when MemAvailable is absent or malformed.</summary>
    public static long HeadroomBytes(string meminfo)
    {
        long available = MeminfoKilobytes(meminfo, "MemAvailable:");
        return available <= 0 ? -1 : (available + MeminfoKilobytes(meminfo, "SwapFree:")) * 1024;
    }

    private static long ReadHeadroomBytes()
    {
        try
        {
            if (File.Exists("/proc/meminfo"))
            {
                return HeadroomBytes(File.ReadAllText("/proc/meminfo"));
            }
        }
        catch (Exception)
        {
        }

        GCMemoryInfo info = GC.GetGCMemoryInfo();
        return info.TotalAvailableMemoryBytes > 0
            ? Math.Max(0L, info.TotalAvailableMemoryBytes - info.MemoryLoadBytes)
            : -1;
    }

    /// <summary>Reads a single kilobyte field (for example <c>MemTotal:</c> or <c>MemAvailable:</c>) from <c>/proc/meminfo</c>, or <c>-1</c> when unavailable.</summary>
    internal static long ReadProcMeminfoKilobytes(string field)
    {
        try
        {
            if (File.Exists("/proc/meminfo"))
            {
                foreach (string line in File.ReadLines("/proc/meminfo"))
                {
                    if (!line.StartsWith(field, StringComparison.Ordinal))
                    {
                        continue;
                    }

                    long kb = ParseMeminfoLineKilobytes(line);
                    return kb > 0 ? kb : -1;
                }
            }
        }
        catch (Exception)
        {
        }

        return -1;
    }

    /// <summary>/proc/meminfo's MemTotal in kB, or 0 when it is absent or malformed.</summary>
    public static long MemTotalKilobytes(string meminfo) => MeminfoKilobytes(meminfo, "MemTotal:");

    private static long MeminfoKilobytes(string meminfo, string field)
    {
        foreach (string line in meminfo.Split('\n'))
        {
            if (line.StartsWith(field, StringComparison.Ordinal))
            {
                return ParseMeminfoLineKilobytes(line);
            }
        }
        return 0;
    }

    private static long ParseMeminfoLineKilobytes(string line)
    {
        string[] parts = line.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        return parts.Length > 1 && long.TryParse(parts[1], out long kb) ? kb : 0;
    }

    /// <summary>Whether the release is on; a config that cannot be read leaves it on.</summary>
    public static bool Wanted()
    {
        try
        {
            return Engine_RefiiConfig.Bool(Engine_RefiiConfig.Read(out _), Key, true);
        }
        catch (Exception)
        {
            return true;
        }
    }
}
