namespace Refii.Tests;

using System;
using System.IO;
using GdUnit4;
using Godot;
using Refii.Core;
using Refii.Fx;
using Refii.Launcher.Core;
using Refii.Level;
using static GdUnit4.Assertions;

/// <summary>
/// Headless P3.4 &amp; P3.5 unit and culling conformance tests:
/// zero <c>GetFrustum()</c> / <c>BoxTouchesFrustum</c> under <c>Godot/src/Engine/fx/</c>,
/// Live CVars <c>fx_freeze_distance</c> &amp; <c>decal_fade_distance</c>,
/// <see cref="Engine_VisibilityOracle.IsAabbInView"/> frustum checks,
/// <see cref="Engine_LevelFx"/> GDB hashes + visibility truth table + <see cref="Refii.Entities.Engine_StaticWorldRegistry"/> hooks,
/// and Freeze View guards across all FX systems.
/// </summary>
[TestSuite]
public sealed class P3CullingAndLevelFxRegistryTests
{
    [AfterTest]
    public void Cleanup()
    {
        Engine_FxSystem.ResetFreezeDistanceCacheForTests();
        Engine_LevelFx.ClearLevelFx();
        Engine_LevelFx.ClearCaches();
        Engine_RendererMode.ResetForTest();
    }

    [TestCase]
    public void EngineFxDirectory_HasZeroCameraGetFrustumOrBoxTouchesFrustumCalls()
    {
        string fxDir = Path.Combine(RepoSourceHelper.RepoRoot, "Godot", "src", "Engine", "fx");
        foreach (string file in Directory.GetFiles(fxDir, "*.cs", SearchOption.AllDirectories))
        {
            string text = File.ReadAllText(file);
            AssertThat(text.Contains(".GetFrustum(", StringComparison.Ordinal))
                .OverrideFailureMessage($"Forbidden camera.GetFrustum() in {file}").IsFalse();
            AssertThat(text.Contains("BoxTouchesFrustum", StringComparison.Ordinal))
                .OverrideFailureMessage($"Forbidden BoxTouchesFrustum in {file}").IsFalse();
        }
    }

    [TestCase]
    public void FxAndDecalDistanceCVars_AreRegisteredLiveWithExpectedDefaults()
    {
        AssertThat(RuntimeCVarSet.TryGet(Engine_FxSystem.FreezeDistanceKey, out RuntimeCVarDefinition? fxDef)).IsTrue();
        AssertThat(fxDef).IsNotNull();
        AssertThat(fxDef!.DefaultValue).IsEqual("50");
        AssertThat(fxDef.ApplyTiming).IsEqual(SettingApplyTiming.Live);

        AssertThat(RuntimeCVarSet.TryGet(Engine_ModernDecals.FadeDistanceKey, out RuntimeCVarDefinition? decalDef)).IsTrue();
        AssertThat(decalDef).IsNotNull();
        AssertThat(decalDef!.DefaultValue).IsEqual("64");
        AssertThat(decalDef.ApplyTiming).IsEqual(SettingApplyTiming.Live);

        AssertThat(Engine_FxSystem.EffectiveFreezeDistance(modernModel: true)).IsEqual(50f);
    }

    [TestCase]
    public void VisibilityOracle_IsAabbInView_TestsInsideMarginAndOutside()
    {
        Plane[] boxPlanes =
        [
            new(Vector3.Right, 5f),
            new(Vector3.Left, 5f),
            new(Vector3.Up, 5f),
            new(Vector3.Down, 5f),
            new(Vector3.Forward, 5f),
            new(Vector3.Back, 5f),
        ];

        var unit = new Aabb(new Vector3(-0.5f, -0.5f, -0.5f), new Vector3(1f, 1f, 1f));
        AssertThat(Engine_VisibilityOracle.IsAabbInView(unit, Transform3D.Identity, boxPlanes, margin: 0f)).IsTrue();

        var justOutside = new Transform3D(Basis.Identity, new Vector3(5.8f, 0f, 0f));
        AssertThat(Engine_VisibilityOracle.IsAabbInView(unit, justOutside, boxPlanes, margin: 0f)).IsFalse();
        AssertThat(Engine_VisibilityOracle.IsAabbInView(unit, justOutside, boxPlanes, margin: 1.0f)).IsTrue();
    }

    [TestCase]
    public void LevelFxRegistry_HashConstantsVisibilityTruthTable_AndFreezeGuardsHold()
    {
        AssertThat(Engine_LevelFx.InitialActiveHash).IsEqual(0xFA11F9CDu);
        AssertThat(Engine_LevelFx.StartActiveHash).IsEqual(0x17C65AE5u);

        AssertThat(Engine_LevelFx.ComputeLevelFxVisible(true, null, false, false)).IsTrue();
        AssertThat(Engine_LevelFx.ComputeLevelFxVisible(false, null, false, false)).IsFalse();
        AssertThat(Engine_LevelFx.ComputeLevelFxVisible(false, true, false, false)).IsTrue();
        AssertThat(Engine_LevelFx.ComputeLevelFxVisible(true, false, false, false)).IsFalse();
        AssertThat(Engine_LevelFx.ComputeLevelFxVisible(true, true, true, false)).IsFalse();
        AssertThat(Engine_LevelFx.ComputeLevelFxVisible(true, true, false, true)).IsFalse();

        string registrySrc = RepoSourceHelper.ReadGodotFile("src/Engine/entities/Engine_StaticWorldRegistry.cs");
        AssertThat(registrySrc.Contains("Engine_LevelFx.MountRegion(", StringComparison.Ordinal)).IsTrue();
        AssertThat(
            registrySrc.Contains("Engine_LevelFx.SyncRecordStaticWorldState(", StringComparison.Ordinal) ||
            registrySrc.Contains("Engine_LevelFx.SyncRecordVisibility(", StringComparison.Ordinal)).IsTrue();
        AssertThat(registrySrc.Contains("Engine_LevelFx.ClearLevelFx(", StringComparison.Ordinal)).IsTrue();

        foreach (string relPath in new[]
        {
            "src/Engine/level/props/Engine_LevelFx.cs",
            "src/Engine/fx/Engine_ModernDecals.cs",
            "src/Engine/fx/Engine_DisplacementMeshes.cs",
            "src/Engine/fx/Engine_RemasterMagicCircle.cs",
        })
        {
            string src = RepoSourceHelper.ReadGodotFile(relPath);
            AssertThat(src.Contains("FreezeFreeCamActive", StringComparison.Ordinal) || src.Contains("IsNodeFrozenHidden", StringComparison.Ordinal))
                .OverrideFailureMessage($"{relPath} missing Freeze View visibility guard").IsTrue();
        }
    }
}
