using Godot;
using System;
using System.Collections.Generic;
using System.Threading;

namespace Refii.Game;

/// <summary>
/// <c>debug_gc_stress_ms</c> (0, off): a background thread forces a blocking, compacting
/// collection of the young generations every that many milliseconds. A test instrument, not a
/// setting for players.
/// </summary>
public static class GameGcStress
{
    public const string Key = "debug_gc_stress_ms";

    private static int _collections;
    private static int _started;

    /// <summary>Collections forced since start-up.</summary>
    public static int Collections => Volatile.Read(ref _collections);

    /// <summary>Starts the thread when refii.toml sets a positive interval; false otherwise or if already started.</summary>
    public static bool Start(IReadOnlyDictionary<string, string> values)
    {
        int milliseconds = Refii.Core.Engine_RefiiConfig.Int(values, Key, 0);
        if (milliseconds <= 0)
            return false;
        if (Interlocked.CompareExchange(ref _started, 1, 0) != 0)
            return false;
        milliseconds = Math.Clamp(milliseconds, 1, 60_000);
        new Thread(() => Run(milliseconds)) { IsBackground = true, Name = "refii-gc-stress" }.Start();
        GD.Print($"[gc-stress] a compacting collection of generations 0-1 every {milliseconds} ms ({Key})");
        return true;
    }

    private static void Run(int milliseconds)
    {
        while (true)
        {
            Thread.Sleep(milliseconds);
            GC.Collect(1, GCCollectionMode.Forced, blocking: true, compacting: true);
            Interlocked.Increment(ref _collections);
        }
    }
}
