using GdUnit4;
using Refii.Lighting;
using static GdUnit4.Assertions;

namespace Refii.Tests;

/// <summary>
/// Headless tests for TDR-safe adaptive GPU BVH bake probe sizing, scale-down to 1-unit slices,
/// fast-GPU ramp-up, and dynamic AO column chunking.
/// </summary>
[TestSuite]
public sealed class GpuBakeTdrPacingTests
{
    [TestCase]
    public void InitialAoStripRows_ScalesConservativelyAcrossResolutions()
    {
        // Load-cover probes target InitialLoadAoProbeTexels (65536) clamped to [1, maxStripH].
        AssertThat(Engine_GpuBvhBaker.ComputeInitialAoStripRows(2048, 512, paceLive: false)).IsEqual(32);
        AssertThat(Engine_GpuBvhBaker.ComputeInitialAoStripRows(4096, 512, paceLive: false)).IsEqual(16);
        AssertThat(Engine_GpuBvhBaker.ComputeInitialAoStripRows(8192, 256, paceLive: false)).IsEqual(8);

        // Live gameplay probes target InitialLiveAoProbeTexels (16384).
        AssertThat(Engine_GpuBvhBaker.ComputeInitialAoStripRows(2048, 512, paceLive: true)).IsEqual(8);
        AssertThat(Engine_GpuBvhBaker.ComputeInitialAoStripRows(4096, 512, paceLive: true)).IsEqual(4);
        AssertThat(Engine_GpuBvhBaker.ComputeInitialAoStripRows(8192, 256, paceLive: true)).IsEqual(2);

        // Respects smaller maxStripH caps and never returns less than 1 row.
        AssertThat(Engine_GpuBvhBaker.ComputeInitialAoStripRows(4096, 6, paceLive: false)).IsEqual(6);
        AssertThat(Engine_GpuBvhBaker.ComputeInitialAoStripRows(131072, 256, paceLive: true)).IsEqual(1);
    }

    [TestCase]
    public void InitialShadowBatchLights_IsTdrSafeAndClamped()
    {
        AssertThat(Engine_GpuBvhBaker.ComputeInitialShadowBatchLights(64, paceLive: false)).IsEqual(2);
        AssertThat(Engine_GpuBvhBaker.ComputeInitialShadowBatchLights(64, paceLive: true)).IsEqual(1);
        AssertThat(Engine_GpuBvhBaker.ComputeInitialShadowBatchLights(1, paceLive: false)).IsEqual(1);
    }

    [TestCase]
    public void DynamicAoColumnChunking_EngagesOnlyOnSlowMinimalStrips()
    {
        // Fast or tall strips stay whole-width.
        AssertThat(Engine_GpuBvhBaker.ShouldEngageDynamicAoColumnChunking(
            stripH: 16, sliceElapsedMs: 50.0, targetSliceMs: 160.0, activeTraceColumns: 4096, terrainW: 4096)).IsFalse();
        AssertThat(Engine_GpuBvhBaker.ShouldEngageDynamicAoColumnChunking(
            stripH: 2, sliceElapsedMs: 250.0, targetSliceMs: 160.0, activeTraceColumns: 4096, terrainW: 4096)).IsFalse();

        // Already chunking does not re-trigger.
        AssertThat(Engine_GpuBvhBaker.ShouldEngageDynamicAoColumnChunking(
            stripH: 2, sliceElapsedMs: 400.0, targetSliceMs: 160.0, activeTraceColumns: 680, terrainW: 4096)).IsFalse();

        // Strip <= 2 rows taking > 2x targetSliceMs at full width triggers dynamic column chunking.
        AssertThat(Engine_GpuBvhBaker.ShouldEngageDynamicAoColumnChunking(
            stripH: 2, sliceElapsedMs: 325.0, targetSliceMs: 160.0, activeTraceColumns: 4096, terrainW: 4096)).IsTrue();
        AssertThat(Engine_GpuBvhBaker.ShouldEngageDynamicAoColumnChunking(
            stripH: 1, sliceElapsedMs: 15.0, targetSliceMs: 6.0, activeTraceColumns: 4096, terrainW: 4096)).IsTrue();
    }

    [TestCase]
    public void ComputeNextSliceUnits_RampsFastGpusUpAndSlowGpusDownToOne()
    {
        // Fast desktop GPU starting at 16 rows doubles each quick slice cleanly up to 512.
        int units = Engine_GpuBvhBaker.ComputeInitialAoStripRows(4096, 512, paceLive: false);
        for (int step = 0; step < 5; step++)
        {
            units = Engine_GpuBvhBaker.ComputeNextSliceUnits(units, elapsedMs: 10.0, targetSliceMs: 160.0, minUnits: 1, maxUnits: 512);
        }
        AssertThat(units).IsEqual(512);

        // Slow/heavy GPU scales all the way down to 1 row or 1 light instead of stalling at 64 rows / 8 lights.
        int slow = Engine_GpuBvhBaker.ComputeNextSliceUnits(2, elapsedMs: 640.0, targetSliceMs: 160.0, minUnits: 1, maxUnits: 512);
        AssertThat(slow).IsEqual(1);
    }
}
