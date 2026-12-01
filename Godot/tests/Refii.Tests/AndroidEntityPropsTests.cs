using System.Collections.Generic;
using System.Linq;
using GdUnit4;
using Godot;
using Refii.AndroidRuntime;
using Refii.Core;
using Refii.Entities;
using Refii.Launcher.Core;
using static GdUnit4.Assertions;

namespace Refii.Tests;

/// <summary>
/// The rigid entity props' levers (Engine_EntityPropLevers): `android_entity_batches`,
/// `android_entity_batch_cell_metres`, `android_entity_prop_lod_bias`, `android_entity_prop_distance_scale`,
/// and the shared range rule's reach scale they ride on.
/// </summary>
[TestSuite]
public sealed class AndroidEntityPropsTests
{
    private static string FileText(string repoPath, [System.Runtime.CompilerServices.CallerFilePath] string source = "") =>
        System.IO.File.ReadAllText(System.IO.Path.GetFullPath(System.IO.Path.Combine(System.IO.Path.GetDirectoryName(source)!, "../../..", repoPath))).Replace("\r\n", "\n");

    private static Dictionary<string, string> With(string key, string value) => new() { [key] = value };

    /// <summary>Unset or unknown is auto; the three stated modes read as themselves, in any case.</summary>
    [TestCase]
    public void ModeIsAutoUnlessStated()
    {
        AssertThat(Engine_EntityPropLevers.Mode(new Dictionary<string, string>())).IsEqual(Engine_EntityPropLevers.Auto);
        AssertThat(Engine_EntityPropLevers.Mode(With(Engine_EntityPropLevers.BatchesKey, "\"cells\""))).IsEqual(Engine_EntityPropLevers.Cells);
        AssertThat(Engine_EntityPropLevers.Mode(With(Engine_EntityPropLevers.BatchesKey, "ON"))).IsEqual(Engine_EntityPropLevers.On);
        AssertThat(Engine_EntityPropLevers.Mode(With(Engine_EntityPropLevers.BatchesKey, "off"))).IsEqual(Engine_EntityPropLevers.Off);
        AssertThat(Engine_EntityPropLevers.Mode(With(Engine_EntityPropLevers.BatchesKey, "sometimes"))).IsEqual(Engine_EntityPropLevers.Auto);
    }

    /// <summary>Auto tracks lean modern: off under lean modern, upstream's 64 m batching otherwise.</summary>
    [TestCase]
    public void AutoKeepsThePhonesFormerBatching()
    {
        AssertThat(Engine_EntityPropLevers.Batching(Engine_EntityPropLevers.Auto, true, 8f) == (false, 64f)).IsTrue();
        AssertThat(Engine_EntityPropLevers.Batching(Engine_EntityPropLevers.Auto, false, 8f) == (true, 64f)).IsTrue();
        AssertThat(Engine_EntityPropLevers.Batching(Engine_EntityPropLevers.On, true, 8f) == (true, 64f)).IsTrue();
        AssertThat(Engine_EntityPropLevers.Batching(Engine_EntityPropLevers.Off, false, 8f) == (false, 64f)).IsTrue();
        AssertThat(Engine_EntityPropLevers.Batching(Engine_EntityPropLevers.Cells, true, 8f) == (true, 8f)).IsTrue();
        AssertThat(Engine_EntityPropLevers.MaxCellMetres).IsEqual(Refii.Level.Engine_LevelProps.BatchCellMetres * 2f);
    }

    /// <summary>The cell defaults to 8 m and is held to 4..64; the bias to 0.1..4 and the distance to 0.25..2, 1 unless set.</summary>
    [TestCase]
    public void ValuesAreClamped()
    {
        AssertThat(Engine_EntityPropLevers.WantedCell(new Dictionary<string, string>())).IsEqual(8f);
        AssertThat(Engine_EntityPropLevers.WantedCell(With(Engine_EntityPropLevers.CellKey, "1"))).IsEqual(4f);
        AssertThat(Engine_EntityPropLevers.WantedCell(With(Engine_EntityPropLevers.CellKey, "500"))).IsEqual(64f);
        AssertThat(Engine_EntityPropLevers.WantedCell(With(Engine_EntityPropLevers.CellKey, "-2"))).IsEqual(8f);
        AssertThat(Engine_EntityPropLevers.WantedBias(new Dictionary<string, string>())).IsEqual(1f);
        AssertThat(Engine_EntityPropLevers.WantedBias(With(Engine_EntityPropLevers.LodBiasKey, "0.5"))).IsEqual(0.5f);
        AssertThat(Engine_EntityPropLevers.WantedBias(With(Engine_EntityPropLevers.LodBiasKey, "0"))).IsEqual(1f);
        AssertThat(Engine_EntityPropLevers.WantedBias(With(Engine_EntityPropLevers.LodBiasKey, "9"))).IsEqual(4f);
        AssertThat(Engine_EntityPropLevers.WantedDistance(new Dictionary<string, string>())).IsEqual(1f);
        AssertThat(Engine_EntityPropLevers.WantedDistance(With(Engine_EntityPropLevers.DistanceKey, "0.75"))).IsEqual(0.75f);
        AssertThat(Engine_EntityPropLevers.WantedDistance(With(Engine_EntityPropLevers.DistanceKey, "0.1"))).IsEqual(0.25f);
        AssertThat(Engine_EntityPropLevers.WantedDistance(With(Engine_EntityPropLevers.DistanceKey, "5"))).IsEqual(2f);
    }

    /// <summary>With defaults both prop levers are neutral and the batches keep upstream's cell.</summary>
    [TestCase]
    public void TheDesktopKeepsTheSharedRule()
    {
        AssertThat(Engine_EntityPropLevers.LodBias).IsEqual(1f);
        AssertThat(Engine_EntityPropLevers.DistanceScale).IsEqual(1f);
        AssertThat(Engine_EntityBatches.CellMetres).IsEqual(Refii.Level.Engine_LevelProps.BatchCellMetres * 2f);
    }

    /// <summary>The reach scale multiplies a stated range and its margin; 1 leaves the shared rule exactly as it was.</summary>
    [TestCase]
    [RequireGodotRuntime]
    public void ReachScaleMultipliesTheStatedRange()
    {
        var mesh = new BoxMesh { Size = new Vector3(3f, 3f, 3f) };
        var node = new MeshInstance3D { Mesh = mesh };
        try
        {
            node.SetMeta(Refii.Level.Engine_PropDrawRange.Meta, new[] { 0f, 0f, 40f, 4f, 1f });
            Refii.Level.Engine_PropStreamer.ApplyVisibilityRange(node, mesh);
            float end = node.VisibilityRangeEnd, margin = node.VisibilityRangeEndMargin;
            Refii.Level.Engine_PropStreamer.ApplyVisibilityRange(node, mesh, 1f);
            AssertThat(node.VisibilityRangeEnd).IsEqual(end);
            AssertThat(node.VisibilityRangeEndMargin).IsEqual(margin);
            Refii.Level.Engine_PropStreamer.ApplyVisibilityRange(node, mesh, 0.5f);
            AssertThat(node.VisibilityRangeEnd).IsEqual(end * 0.5f);
            AssertThat(node.VisibilityRangeEndMargin).IsEqual(margin * 0.5f);
            // Read again from the stamp, never compounded.
            Refii.Level.Engine_PropStreamer.ApplyVisibilityRange(node, mesh, 0.5f);
            AssertThat(node.VisibilityRangeEnd).IsEqual(end * 0.5f);
        }
        finally
        {
            node.Free();
        }
    }

    /// <summary>A small prop's size tier moves with the scale too.</summary>
    [TestCase]
    [RequireGodotRuntime]
    public void ReachScaleMultipliesTheSizeTier()
    {
        var mesh = new BoxMesh { Size = new Vector3(0.4f, 0.4f, 0.4f) };
        var node = new MeshInstance3D { Mesh = mesh };
        try
        {
            Refii.Level.Engine_PropStreamer.ApplyVisibilityRange(node, mesh);
            float end = node.VisibilityRangeEnd;
            if (end <= 0f)
            {
                return; // prop_cull_distance_scale 0 in this configuration: no tier to scale.
            }

            Refii.Level.Engine_PropStreamer.ApplyVisibilityRange(node, mesh, 0.5f);
            AssertThat(node.VisibilityRangeEnd).IsEqualApprox(end * 0.5f, 1e-4f);
        }
        finally
        {
            node.Free();
        }
    }

    /// <summary>Every key is registered with its default and has a player's name.</summary>
    [TestCase]
    public void EveryKeyIsRegisteredWithItsDefaultAndAPlayersName()
    {
        var expected = new Dictionary<string, string>
        {
            [Engine_EntityPropLevers.BatchesKey] = "auto",
            [Engine_EntityPropLevers.CellKey] = "8",
            [Engine_EntityPropLevers.LodBiasKey] = "1",
            [Engine_EntityPropLevers.DistanceKey] = "1",
        };
        foreach ((string key, string value) in expected)
        {
            RuntimeCVarDefinition? row = RuntimeCVarSet.All.SingleOrDefault(d => d.Name == key);
            AssertThat(row).OverrideFailureMessage(key).IsNotNull();
            AssertThat(row!.DefaultValue).OverrideFailureMessage(key).IsEqual(value);
            AssertThat(SettingMetadata.HasExplicit(key)).OverrideFailureMessage(key).IsTrue();
        }
    }

    /// <summary>
    /// The hooks: both hosts wire the batching and tick through Engine_EntityPropLevers,
    /// the feed's rigid props and the batches take their range through it, interiors keep the shared one.
    /// </summary>
    [TestCase]
    public void TheHooksAreInPlace()
    {
        string window = FileText("Godot/src/game/GameWindow.cs");
        AssertThat(window).Contains("Refii.Entities.Engine_EntityPropLevers.ApplyBatching();");
        AssertThat(window).Contains("Refii.Entities.Engine_EntityPropLevers.Tick();");

        string feed = FileText("Godot/src/game/GameEntities.cs");
        AssertThat(feed).NotContains("Refii.Level.Engine_PropStreamer.ApplyVisibilityRange(node,");
        AssertThat(feed).Contains("Refii.Level.Engine_PropStreamer.ApplyVisibilityRange(intNode, intMesh);");

        string batches = FileText("Godot/src/Engine/entities/Engine_EntityBatches.cs");
        AssertThat(batches).Contains("float cellMetres = CellMetres;");
        AssertThat(batches).Contains("Engine_EntityPropLevers.ApplyVisibilityRange(batch.Node, batch.Mesh.Mesh);");
        AssertThat(batches).Contains("Cover(batch, ranges: true);");
    }
}
