using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Godot;
using Refii.Core;
using Refii.Entities;
using Refii.Level;
using Refii.Lighting;

namespace Refii.Game;

/// <summary>
/// F6 Dev Menu tab for live culling observability: zero overhead when the Dev Menu is closed
/// and zero heavy work unless opt-in toggles (Deep Audit, Occluder Wireframe, X-Ray Leak Boxes,
/// Freeze Culling Free-Cam, or Hi-Z PiP) are explicitly enabled.
/// </summary>
public partial class GameDevTabCulling : GameDevTab
{
    public override string Title => "Culling";

    private readonly GameDevMenu _menu;
    private readonly Label _summary = Readout();
    private readonly Label _abResult = new() { Modulate = new Color(0.75f, 0.92f, 0.75f) };
    private readonly CheckBox _deepAuditCheck = new() { Text = "Deep Scene Audit & Hi-Z Leak Detector (2 Hz)" };
    private readonly CheckBox _wireframeCheck = new() { Text = "Embree Wireframe" };
    private readonly CheckBox _leakBoxesCheck = new() { Text = "Leak / Occl AABBs" };
    private readonly CheckBox _freezeCamCheck = new() { Text = "Freeze Culling View (WASD+QE+RMB)" };
    private readonly CheckBox _hizPipCheck = new() { Text = "Hi-Z Depth PiP" };
    private readonly Button _abButton = new() { Text = "A/B Embree ON/OFF" };
    private readonly TextureRect _hizPip = new()
    {
        CustomMinimumSize = new Vector2(256, 128),
        StretchMode = TextureRect.StretchModeEnum.KeepAspectCentered,
        Visible = false,
    };

    private readonly GameDevTable _oracleTable = new(
        new[] { "oracle category", "total", "vis near", "vis far", "frustum", "hi-z occl" }, sortColumn: 1);

    private readonly GameDevTable _leakTable = new(
        new[] { "behind-wall leak", "category", "dist m", "est prims", "inst", "reason" }, sortColumn: 3);

    private readonly GameDevTable _foliageTable = new(
        new[] { "indirect foliage", "total inst", "drawn inst", "culled %" }, sortColumn: 1);

    private ImageTexture? _pipTexture;
    private bool _abRunning;

    public GameDevTabCulling(GameDevMenu menu)
    {
        _menu = menu;

        var topRow = new HBoxContainer();
        topRow.AddThemeConstantOverride("separation", 12);
        topRow.AddChild(_summary);
        _summary.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        topRow.AddChild(_hizPip);
        AddChild(topRow);

        var controls = new HFlowContainer();
        controls.AddThemeConstantOverride("h_separation", 10);
        controls.AddThemeConstantOverride("v_separation", 4);
        controls.AddChild(_deepAuditCheck);
        controls.AddChild(_wireframeCheck);
        controls.AddChild(_leakBoxesCheck);
        controls.AddChild(_freezeCamCheck);
        controls.AddChild(_hizPipCheck);
        controls.AddChild(_abButton);
        AddChild(controls);
        AddChild(_abResult);

        _deepAuditCheck.Toggled += on => Engine_CullingAudit.DeepAuditEnabled = on;
        _wireframeCheck.Toggled += on => Engine_CullingAudit.ShowOccluderWireframe = on;
        _leakBoxesCheck.Toggled += on => Engine_CullingAudit.ShowLeakBoxes = on;
        _freezeCamCheck.Toggled += on =>
        {
            if (on)
            {
                _menu.PinForFreeCam();
            }
            Engine_CullingAudit.FreezeFreeCamActive = on;
        };
        _hizPipCheck.Toggled += on =>
        {
            Engine_CullingAudit.HiZPreviewEnabled = on;
            _hizPip.Visible = on;
        };
        _abButton.Pressed += () => _ = RunEmbreeAbAsync();

        Section("VisibilityOracle Breakdown (Characters / Cloth / FX / Lights)");
        _oracleTable.CustomMinimumSize = new Vector2(0, 125);
        AddChild(_oracleTable);

        Section("Gated Deep Audit — Behind-Wall Leaks & Indirect Foliage (enable above)");
        var tablesSplit = new VSplitContainer { SizeFlagsVertical = SizeFlags.ExpandFill };
        _leakTable.CustomMinimumSize = new Vector2(0, 140);
        _foliageTable.CustomMinimumSize = new Vector2(0, 100);
        tablesSplit.AddChild(_leakTable);
        tablesSplit.AddChild(_foliageTable);
        AddChild(tablesSplit);
    }

    private async Task RunEmbreeAbAsync()
    {
        if (_abRunning)
        {
            return;
        }

        _abRunning = true;
        _abButton.Disabled = true;
        _abResult.Text = "A/B: measuring Embree OFF...";
        try
        {
            Viewport vp = GameViewportNode;
            bool? prevOverride = Engine_BuildingOccluders.ManualOverride;

            Engine_BuildingOccluders.ManualOverride = false;
            vp.UseOcclusionCulling = false;
            await ToSignal(GetTree().CreateTimer(0.45), SceneTreeTimer.SignalName.Timeout);
            Engine_RenderStats.Sample off = Engine_RenderStats.Of(vp);

            _abResult.Text = "A/B: measuring Embree ON...";
            Engine_BuildingOccluders.ManualOverride = true;
            vp.UseOcclusionCulling = true;
            await ToSignal(GetTree().CreateTimer(0.45), SceneTreeTimer.SignalName.Timeout);
            Engine_RenderStats.Sample on = Engine_RenderStats.Of(vp);

            Engine_BuildingOccluders.ManualOverride = prevOverride;
            int dObj = on.VisibleObjects - off.VisibleObjects;
            int dCalls = on.VisibleCalls - off.VisibleCalls;
            long dPrims = on.VisiblePrims - off.VisiblePrims;
            double dGpu = on.GpuMs - off.GpuMs;
            _abResult.Text =
                $"A/B (OFF -> ON): obj {off.VisibleObjects} -> {on.VisibleObjects} ({dObj:+#;-#;0})   " +
                $"draws {off.VisibleCalls} -> {on.VisibleCalls} ({dCalls:+#;-#;0})   " +
                $"prims {off.VisiblePrims / 1000}k -> {on.VisiblePrims / 1000}k ({dPrims / 1000:+#;-#;0}k)   " +
                $"gpu {off.GpuMs:0.0} -> {on.GpuMs:0.0} ms ({dGpu:+0.0;-0.0;0.0})";
        }
        finally
        {
            _abRunning = false;
            if (IsInstanceValid(_abButton))
            {
                _abButton.Disabled = false;
            }
        }
    }

    public override void Refresh()
    {
        // Keep checkboxes synchronized in case region change auto-cleared audit toggles.
        if (_deepAuditCheck.ButtonPressed != Engine_CullingAudit.DeepAuditEnabled)
            _deepAuditCheck.SetPressedNoSignal(Engine_CullingAudit.DeepAuditEnabled);
        if (_wireframeCheck.ButtonPressed != Engine_CullingAudit.ShowOccluderWireframe)
            _wireframeCheck.SetPressedNoSignal(Engine_CullingAudit.ShowOccluderWireframe);
        if (_leakBoxesCheck.ButtonPressed != Engine_CullingAudit.ShowLeakBoxes)
            _leakBoxesCheck.SetPressedNoSignal(Engine_CullingAudit.ShowLeakBoxes);
        if (_freezeCamCheck.ButtonPressed != Engine_CullingAudit.FreezeFreeCamActive)
            _freezeCamCheck.SetPressedNoSignal(Engine_CullingAudit.FreezeFreeCamActive);
        if (_hizPipCheck.ButtonPressed != Engine_CullingAudit.HiZPreviewEnabled)
        {
            _hizPipCheck.SetPressedNoSignal(Engine_CullingAudit.HiZPreviewEnabled);
            _hizPip.Visible = Engine_CullingAudit.HiZPreviewEnabled;
        }

        Viewport vp = GameViewportNode;
        Engine_RenderStats.Sample render = Engine_RenderStats.Of(vp);
        Engine_VisibilityOracle.OracleStats oracle = Engine_VisibilityOracle.GetStats();
        Engine_StaticWorldRegistry.Stats p4a = Engine_StaticWorldRegistry.GetStats();
        Engine_CullingAudit.DebugReport audit = Engine_CullingAudit.GetReport();

        string occlState = vp.UseOcclusionCulling ? "ON" : "OFF";
        string nearStr = float.IsFinite(Engine_BuildingOccluders.NearestOccluderMetres)
            ? $"{Engine_BuildingOccluders.NearestOccluderMetres:0} m"
            : "n/a";

        _summary.Text =
            $"render  vis {render.VisibleCalls}d / {render.VisiblePrims / 1000}k / {render.VisibleObjects}o   " +
            $"shd {render.ShadowCalls}d / {render.ShadowPrims / 1000}k / {render.ShadowObjects}o   gpu {render.GpuMs:0.0} ms\n" +
            $"embree  {occlState} (cfg {(Engine_BuildingOccluders.Auto ? "auto" : Engine_BuildingOccluders.Enabled ? "on" : "off")}, nearest {nearStr})   " +
            $"chunks {Engine_BuildingOccluders.MergedChunkCount}   arch {Engine_BuildingOccluders.ArchitectureTriangles / 1000}k/{Engine_BuildingOccluders.MaxArchitectureOccluderTriangles / 1000}k   " +
            $"terrain {Engine_BuildingOccluders.TerrainTriangles / 1000}k/{Engine_BuildingOccluders.MaxTerrainOccluderTriangles / 1000}k   dropped {Engine_BuildingOccluders.DroppedByBudget}\n" +
            $"hi-z    {(oracle.HiZActive ? "Active" : oracle.BypassFrames > 0 ? $"Bypass({oracle.BypassFrames})" : "Off")}   " +
            $"indirect foliage {Engine_GpuIndirectFoliage.ActiveBatchCount} batches ({Engine_GpuIndirectFoliage.TotalIndirectInstances} inst)   " +
            $"p4a {p4a.Mode} (vfs={p4a.TrackedRecords}, dyn={p4a.DynamicPromotions}, dead={p4a.HiddenByGuest})" +
            (audit.DeepAuditEnabled
                ? $"\naudit   nodes {audit.Summary.TotalNodes} (hidden {audit.Summary.HiddenNodes}, dist {audit.Summary.DistanceCulled}, frustum {audit.Summary.FrustumCulled}, passed {audit.Summary.PassedToRenderer})   " +
                  $"leaks {audit.Summary.BehindWallLeaks} ({audit.Summary.BehindWallLeakPrims / 1000}k prims)"
                : string.Empty);

        // Always-cheap Oracle breakdown table
        Engine_VisibilityOracle.CategoryBreakdown[] cats = Engine_VisibilityOracle.GetCategoryBreakdowns();
        var oracleRows = new List<string[]>(cats.Length);
        foreach (Engine_VisibilityOracle.CategoryBreakdown c in cats)
        {
            if (c.Total == 0 && c.Category == Engine_VisibilityOracle.VisibilityCategory.Prop)
            {
                continue;
            }

            oracleRows.Add(new[]
            {
                c.Category.ToString(),
                c.Total.ToString(),
                c.VisibleNear.ToString(),
                c.VisibleFar.ToString(),
                c.FrustumCulled.ToString(),
                c.HiZOccluded.ToString(),
            });
        }
        _oracleTable.Show(oracleRows);

        // Opt-in Deep Audit tables
        if (audit.DeepAuditEnabled)
        {
            var leakRows = new List<string[]>(audit.TopLeaks.Length);
            foreach (Engine_CullingAudit.LeakEntry l in audit.TopLeaks)
            {
                leakRows.Add(new[]
                {
                    l.Name,
                    l.Category,
                    $"{l.DistanceMetres:0.0}",
                    l.EstimatedPrims.ToString(),
                    l.Instances.ToString(),
                    l.Reason,
                });
            }
            _leakTable.Show(leakRows);

            List<Engine_GpuIndirectFoliage.BatchDiagnostic> diags = Engine_GpuIndirectFoliage.GetBatchDiagnostics();
            var foliageRows = new List<string[]>(diags.Count);
            foreach (Engine_GpuIndirectFoliage.BatchDiagnostic d in diags)
            {
                foliageRows.Add(new[]
                {
                    d.Label,
                    d.TotalInstances.ToString(),
                    d.DrawnInstances.ToString(),
                    $"{d.CulledPercent:0.0}%",
                });
            }
            _foliageTable.Show(foliageRows);
        }
        else
        {
            _leakTable.Show(Array.Empty<string[]>());
            _foliageTable.Show(Array.Empty<string[]>());
        }

        if (Engine_CullingAudit.HiZPreviewEnabled && Engine_HiZPyramidEffect.GetLatestPreviewImage() is { } img)
        {
            if (_pipTexture is null || _pipTexture.GetSize() != img.GetSize())
            {
                _pipTexture = ImageTexture.CreateFromImage(img);
            }
            else
            {
                _pipTexture.Update(img);
            }
            _hizPip.Texture = _pipTexture;
        }
    }
}
