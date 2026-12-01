namespace Refii.Bnk;

/// <summary>Measurements of the nested-bank cache in <see cref="BnkFileSystem"/>, for diagnostics reports.</summary>
/// <param name="BudgetBytes">The budget that bounds inflated (compressed-in-outer-bank) containers.</param>
/// <param name="ResidentBytes">Inflated container bytes currently retained.</param>
/// <param name="MappedBytes">Container bytes served from the outer banks' memory maps; outside the budget.</param>
/// <param name="Loads">Container loads, including reloads after eviction.</param>
/// <param name="Evictions">Inflated containers dropped to enforce the budget.</param>
public sealed record BnkNestedCacheSnapshot(long BudgetBytes, long ResidentBytes, long MappedBytes,
    long Loads, long Evictions)
{
    /// <summary>Reads the process-wide counters <see cref="BnkFileSystem"/> keeps for its nested cache.</summary>
    public static BnkNestedCacheSnapshot Current() => new(
        BnkNestedCachePolicy.DefaultBytes(Refii.Core.Engine_MemoryTier.EffectiveTier),
        System.Threading.Interlocked.Read(ref BnkFileSystem.NestedResidentBytes),
        System.Threading.Interlocked.Read(ref BnkFileSystem.NestedMappedBytes),
        System.Threading.Interlocked.Read(ref BnkFileSystem.NestedLoads),
        System.Threading.Interlocked.Read(ref BnkFileSystem.NestedEvictions));
}

/// <summary>Memory-tier defaults for managed nested-bank storage, independent of GPU and decoded asset caches.</summary>
public static class BnkNestedCachePolicy
{
    /// <summary>Low-RAM systems trade some repeated bank inflation for a smaller managed live heap.</summary>
    public const long LowRamBudgetBytes = 256L << 20;
    /// <summary>Mid-RAM systems (8–12 GB) keep a balanced nested-container budget.</summary>
    public const long MediumRamBudgetBytes = 512L << 20;
    /// <summary>High-RAM systems keep the full 1 GiB budget.</summary>
    public const long HighRamBudgetBytes = 1024L << 20;

    /// <summary>Selects a RAM-tier default without querying native Godot APIs.</summary>
    /// <param name="tier">Resolved effective RAM tier.</param>
    /// <returns>The retained nested-container budget in bytes.</returns>
    public static long DefaultBytes(Refii.Core.MemoryTier tier) => tier switch
    {
        Refii.Core.MemoryTier.Low => LowRamBudgetBytes,
        Refii.Core.MemoryTier.Medium => MediumRamBudgetBytes,
        _ => HighRamBudgetBytes,
    };
}
