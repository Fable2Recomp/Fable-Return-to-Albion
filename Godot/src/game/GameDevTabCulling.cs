using System;
using System.Collections.Generic;
using Godot;
using Refii.Core;
using Refii.Entities;
using Refii.Level;
using Refii.Lighting;

namespace Refii.Game;

/// <summary>
/// F6 Dev Menu tab for live culling observability: zero overhead when the Dev Menu is closed
/// and zero heavy work unless opt-in toggles (Deep Audit, 3D Boxes, Freeze Culling Free-Cam,
/// or Hi-Z PiP) are explicitly enabled.
/// </summary>
public partial class GameDevTabCulling : GameDevTab
{
    public override string Title => "Culling";

    private readonly GameDevMenu _menu;
    private readonly Label _healthBanner = new()
    {
        Modulate = new Color(0.75f, 0.92f, 0.75f),
        AutowrapMode = TextServer.AutowrapMode.WordSmart,
        CustomMinimumSize = new Vector2(180, 0),
        SizeFlagsHorizontal = SizeFlags.ExpandFill,
    };
    private readonly Label _summary = Readout();
    private readonly CheckBox _deepAuditCheck = new() { Text = "Deep Audit (2 Hz)" };
    private readonly CheckBox _leakBoxesCheck = new() { Text = "3D Boxes" };
    private readonly CheckBox _freezeCamCheck = new() { Text = "Freeze View (Free-Cam)" };
    private readonly CheckBox _hizPipCheck = new() { Text = "Hi-Z PiP" };
    private readonly CheckBox _staticHiZCheck = new() { Text = "Static Hi-Z", ButtonPressed = true };
    private readonly CheckBox _bypassHiZCheck = new() { Text = "Bypass Hi-Z", ButtonPressed = false };
    private readonly CheckBox _visBoxCheck = new() { Text = "Visible (Blue)", ButtonPressed = true };
    private readonly CheckBox _culledBoxCheck = new() { Text = "Culled (Green)", ButtonPressed = true };
    private readonly CheckBox _leakFilterCheck = new() { Text = "Leaks (Red)", ButtonPressed = true };
    private readonly CheckBox _lightBoxCheck = new() { Text = "Lights (Purple)", ButtonPressed = false };
    private readonly SpinBox _boxRangeSpin = new()
    {
        MinValue = 5,
        MaxValue = 300,
        Step = 5,
        Value = 30,
        Suffix = " m",
        CustomMinimumSize = new Vector2(86, 0),
    };
    private readonly Label _legend = new()
    {
        Modulate = new Color(0.78f, 0.82f, 0.88f),
        AutowrapMode = TextServer.AutowrapMode.WordSmart,
        CustomMinimumSize = new Vector2(180, 0),
        SizeFlagsHorizontal = SizeFlags.ExpandFill,
        Text = "BLUE = Visible | GREEN = Culled | RED = Behind-wall leak | PURPLE = Light | YELLOW = Frozen camera",
    };
    private readonly TextureRect _hizPip = new()
    {
        CustomMinimumSize = new Vector2(192, 96),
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
    private Image? _lastPipImage;

    public GameDevTabCulling(GameDevMenu menu)
    {
        _menu = menu;
        _summary.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        _summary.CustomMinimumSize = new Vector2(180, 0);
        _summary.SizeFlagsHorizontal = SizeFlags.ExpandFill;

        AddChild(_healthBanner);

        var topRow = new HBoxContainer();
        topRow.AddThemeConstantOverride("separation", 10);
        topRow.AddChild(_summary);
        topRow.AddChild(_hizPip);
        AddChild(topRow);

        var controls = new HFlowContainer();
        controls.AddThemeConstantOverride("h_separation", 8);
        controls.AddThemeConstantOverride("v_separation", 4);
        controls.AddChild(_deepAuditCheck);
        controls.AddChild(_leakBoxesCheck);
        controls.AddChild(_freezeCamCheck);
        controls.AddChild(_hizPipCheck);
        controls.AddChild(_staticHiZCheck);
        controls.AddChild(_bypassHiZCheck);
        AddChild(controls);

        var boxFilters = new HFlowContainer();
        boxFilters.AddThemeConstantOverride("h_separation", 8);
        boxFilters.AddThemeConstantOverride("v_separation", 4);
        boxFilters.AddChild(new Label { Text = "Boxes:" });
        boxFilters.AddChild(_visBoxCheck);
        boxFilters.AddChild(_culledBoxCheck);
        boxFilters.AddChild(_leakFilterCheck);
        boxFilters.AddChild(_lightBoxCheck);
        boxFilters.AddChild(new Label { Text = "Range:" });
        boxFilters.AddChild(_boxRangeSpin);
        AddChild(boxFilters);
        AddChild(_legend);

        _deepAuditCheck.Toggled += on => Engine_CullingAudit.DeepAuditEnabled = on;
        _leakBoxesCheck.Toggled += on => Engine_CullingAudit.ShowLeakBoxes = on;
        _staticHiZCheck.Toggled += on => Engine_StaticHiZCuller.Enabled = on;
        _bypassHiZCheck.Toggled += on => Engine_VisibilityOracle.DebugDisableHiZ = on;
        _visBoxCheck.Toggled += on => Engine_CullingAudit.ShowVisibleBoxes = on;
        _culledBoxCheck.Toggled += on => Engine_CullingAudit.ShowCulledBoxes = on;
        _leakFilterCheck.Toggled += on => Engine_CullingAudit.ShowLeakBoxesFilter = on;
        _lightBoxCheck.Toggled += on => Engine_CullingAudit.ShowLightBoxes = on;
        _boxRangeSpin.ValueChanged += v => Engine_CullingAudit.BoxRangeMetres = (float)v;
        _freezeCamCheck.Toggled += on =>
        {
            if (on)
            {
                GameInput.ReleaseForPhotoMode();
                _menu.PinForFreeCam();
            }
            Engine_CullingAudit.FreezeFreeCamActive = on;
        };
        _hizPipCheck.Toggled += on =>
        {
            Engine_CullingAudit.HiZPreviewEnabled = on;
            _hizPip.Visible = on;
        };

        Section("Unified GPU Hi-Z Oracle (All 7 Categories)");
        _oracleTable.CustomMinimumSize = new Vector2(0, 145);
        AddChild(_oracleTable);

        Section("Gated Deep Audit — Behind-Wall Leaks & Indirect Foliage");
        var tablesSplit = new VSplitContainer { SizeFlagsVertical = SizeFlags.ExpandFill };
        _leakTable.CustomMinimumSize = new Vector2(0, 120);
        _foliageTable.CustomMinimumSize = new Vector2(0, 95);
        tablesSplit.AddChild(_leakTable);
        tablesSplit.AddChild(_foliageTable);
        AddChild(tablesSplit);
    }

    public override void _Notification(int what)
    {
        base._Notification(what);
        if ((long)what == NotificationVisibilityChanged && !IsVisibleInTree() && Engine_CullingAudit.DeepAuditEnabled)
        {
            Engine_CullingAudit.DeepAuditEnabled = false;
            _deepAuditCheck.SetPressedNoSignal(false);
        }
    }

    public override void _ExitTree()
    {
        base._ExitTree();
        if (Engine_CullingAudit.DeepAuditEnabled)
        {
            Engine_CullingAudit.DeepAuditEnabled = false;
        }
    }

    public override void Refresh()
    {
        if (_deepAuditCheck.ButtonPressed != Engine_CullingAudit.DeepAuditEnabled)
            _deepAuditCheck.SetPressedNoSignal(Engine_CullingAudit.DeepAuditEnabled);
        if (_leakBoxesCheck.ButtonPressed != Engine_CullingAudit.ShowLeakBoxes)
            _leakBoxesCheck.SetPressedNoSignal(Engine_CullingAudit.ShowLeakBoxes);
        if (_freezeCamCheck.ButtonPressed != Engine_CullingAudit.FreezeFreeCamActive)
            _freezeCamCheck.SetPressedNoSignal(Engine_CullingAudit.FreezeFreeCamActive);
        if (_staticHiZCheck.ButtonPressed != Engine_StaticHiZCuller.Enabled)
            _staticHiZCheck.SetPressedNoSignal(Engine_StaticHiZCuller.Enabled);
        if (_bypassHiZCheck.ButtonPressed != Engine_VisibilityOracle.DebugDisableHiZ)
            _bypassHiZCheck.SetPressedNoSignal(Engine_VisibilityOracle.DebugDisableHiZ);
        if (_hizPipCheck.ButtonPressed != Engine_CullingAudit.HiZPreviewEnabled)
        {
            _hizPipCheck.SetPressedNoSignal(Engine_CullingAudit.HiZPreviewEnabled);
            _hizPip.Visible = Engine_CullingAudit.HiZPreviewEnabled;
        }
        if (_visBoxCheck.ButtonPressed != Engine_CullingAudit.ShowVisibleBoxes)
            _visBoxCheck.SetPressedNoSignal(Engine_CullingAudit.ShowVisibleBoxes);
        if (_culledBoxCheck.ButtonPressed != Engine_CullingAudit.ShowCulledBoxes)
            _culledBoxCheck.SetPressedNoSignal(Engine_CullingAudit.ShowCulledBoxes);
        if (_leakFilterCheck.ButtonPressed != Engine_CullingAudit.ShowLeakBoxesFilter)
            _leakFilterCheck.SetPressedNoSignal(Engine_CullingAudit.ShowLeakBoxesFilter);
        if (_lightBoxCheck.ButtonPressed != Engine_CullingAudit.ShowLightBoxes)
            _lightBoxCheck.SetPressedNoSignal(Engine_CullingAudit.ShowLightBoxes);
        if (Math.Abs(_boxRangeSpin.Value - Engine_CullingAudit.BoxRangeMetres) > 0.5)
            _boxRangeSpin.SetValueNoSignal(Engine_CullingAudit.BoxRangeMetres);

        Viewport vp = GameViewportNode;
        Engine_RenderStats.Sample render = Engine_RenderStats.Of(vp);
        Engine_VisibilityOracle.OracleStats oracle = Engine_VisibilityOracle.GetStats();
        Engine_StaticHiZCuller.StaticHiZStats staticHiZ = Engine_StaticHiZCuller.GetStats();
        Engine_StaticWorldRegistry.Stats p4a = Engine_StaticWorldRegistry.GetStats();
        Engine_CullingAudit.DebugReport audit = Engine_CullingAudit.GetReport();

        UpdateHealthBanner(render, oracle, staticHiZ, audit);

        string hizMode = Engine_VisibilityOracle.DebugDisableHiZ
            ? "BYPASSED"
            : RenderingServer.GetRenderingDevice() is null
                ? "NO RD"
                : oracle.HiZActive
                    ? "ACTIVE"
                    : oracle.BypassFrames > 0
                        ? $"TURN-BYPASS({oracle.BypassFrames})"
                        : "WARMING";
        string renderer = RenderingServer.GetCurrentRenderingMethod();

        _summary.Text =
            $"render  vis {render.VisibleCalls}d / {render.VisiblePrims / 1000}k / {render.VisibleObjects}o   " +
            $"shd {render.ShadowCalls}d / {render.ShadowPrims / 1000}k / {render.ShadowObjects}o   gpu {render.GpuMs:0.0} ms\n" +
            $"hi-z    {hizMode} ({renderer})   slots {oracle.Registered}/{Engine_VisibilityOracle.MaxSlots}   " +
            $"static {staticHiZ.HiddenCount}/{staticHiZ.TrackedTotal} (props {staticHiZ.TrackedProps}, batch {staticHiZ.TrackedBatches}, terr {staticHiZ.TrackedTerrain})\n" +
            $"foliage {Engine_GpuIndirectFoliage.ActiveBatchCount} batches ({Engine_GpuIndirectFoliage.TotalIndirectInstances} inst)   " +
            $"vol {Engine_LightShadowBudget.ActiveVolumetricShafts} shafts ({Engine_LightShadowBudget.HiZCulledVolumetricShafts} culled), " +
            $"mist {Engine_ModernMist.ActiveMistVolumes} ({Engine_ModernMist.HiZCulledMistVolumes} culled)\n" +
            $"water   {Engine_WaterReflection.ActivePlanarReflectionPasses}/{Engine_WaterReflection.TotalWaterBodies} planar ({Engine_WaterReflection.HiZCulledWaterBodies} culled)   " +
            $"shd-cull {GameEntities.OracleShadowCulledCount} npcs / {Engine_StaticHiZCuller.ShadowSuppressedCount} static / {Engine_ShadowReach.Suppressed} reach   " +
            $"p4a vfs={p4a.TrackedRecords}" +
            (audit.DeepAuditEnabled
                ? $"\naudit   nodes {audit.Summary.TotalNodes} (hidden {audit.Summary.HiddenNodes}, dist {audit.Summary.DistanceCulled}, frustum {audit.Summary.FrustumCulled}, passed {audit.Summary.PassedToRenderer})   " +
                  $"leaks {audit.Summary.BehindWallLeaks} ({audit.Summary.BehindWallLeakPrims / 1000}k prims)"
                : string.Empty);

        Engine_VisibilityOracle.CategoryBreakdown[] cats = Engine_VisibilityOracle.GetCategoryBreakdowns();
        var oracleRows = new List<string[]>(cats.Length);
        foreach (Engine_VisibilityOracle.CategoryBreakdown c in cats)
        {
            oracleRows.Add(new[]
            {
                c.Category.ToString(),
                c.Total.ToString(),
                c.VisibleNear.ToString(),
                (c.VisibleFar + c.DistanceCulled).ToString(),
                c.FrustumCulled.ToString(),
                c.HiZOccluded.ToString(),
            });
        }
        _oracleTable.Show(oracleRows);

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

        if (Engine_CullingAudit.HiZPreviewEnabled &&
            Engine_HiZPyramidEffect.GetLatestPreviewImage() is { } img &&
            !ReferenceEquals(img, _lastPipImage) &&
            GodotObject.IsInstanceValid(img) &&
            !img.IsEmpty() && img.GetWidth() > 0 && img.GetHeight() > 0)
        {
            _lastPipImage = img;
            if (_pipTexture is null || _pipTexture.GetWidth() != img.GetWidth() ||
                _pipTexture.GetHeight() != img.GetHeight() ||
                _pipTexture.GetImage()?.GetFormat() != img.GetFormat())
            {
                _pipTexture = Refii.Textures.Engine_TextureUpload.CreateFromImageSafe(img);
            }
            else
            {
                Refii.Textures.Engine_TextureUpload.SetImage(_pipTexture, img, allowD3D12Replace: false);
            }
            _hizPip.Texture = _pipTexture;
        }
    }

    private void UpdateHealthBanner(
        in Engine_RenderStats.Sample render,
        in Engine_VisibilityOracle.OracleStats oracle,
        in Engine_StaticHiZCuller.StaticHiZStats staticHiZ,
        in Engine_CullingAudit.DebugReport audit)
    {
        if (Engine_VisibilityOracle.DebugDisableHiZ)
        {
            _healthBanner.Modulate = new Color(1.0f, 0.72f, 0.30f);
            _healthBanner.Text = "BYPASSED — GPU Hi-Z sleeping manually disabled via debug toggle";
            return;
        }

        if (audit.DeepAuditEnabled && audit.Summary.BehindWallLeakPrims > 50_000)
        {
            _healthBanner.Modulate = new Color(1.0f, 0.55f, 0.45f);
            _healthBanner.Text = $"LEAKS — {audit.Summary.BehindWallLeaks} objects ({audit.Summary.BehindWallLeakPrims / 1000}k prims) drawn behind Hi-Z walls";
            return;
        }

        if (Engine_GpuIndirectFoliage.ActiveBatchCount > 0 && audit.DeepAuditEnabled)
        {
            List<Engine_GpuIndirectFoliage.BatchDiagnostic> diags = Engine_GpuIndirectFoliage.GetBatchDiagnostics();
            int total = 0, drawn = 0;
            for (int i = 0; i < diags.Count; i++)
            {
                total += diags[i].TotalInstances;
                drawn += diags[i].DrawnInstances;
            }
            if (total > 0 && drawn == 0)
            {
                _healthBanner.Modulate = new Color(1.0f, 0.55f, 0.45f);
                _healthBanner.Text = $"ALERT — Indirect Foliage drew 0 / {total} instances (shader/command fault)";
                return;
            }
        }

        long totalPrims = render.VisiblePrims + render.ShadowPrims;
        if (render.ShadowPrims > 0 && totalPrims > 0 && render.ShadowPrims * 100 > totalPrims * 65)
        {
            long pct = render.ShadowPrims * 100 / totalPrims;
            _healthBanner.Modulate = new Color(1.0f, 0.72f, 0.30f);
            _healthBanner.Text = $"WATCH — Shadow pass uses {pct}% of triangles ({render.ShadowPrims / 1000}k shd vs {render.VisiblePrims / 1000}k vis)";
            return;
        }

        int occludedDynamic = oracle.OccludedRigs + oracle.OccludedLights + oracle.OccludedFx +
                              oracle.OccludedVolumetrics + oracle.OccludedWater;
        _healthBanner.Modulate = new Color(0.55f, 0.95f, 0.62f);
        _healthBanner.Text = $"HEALTHY — Unified GPU Hi-Z culling {staticHiZ.HiddenCount} static + {occludedDynamic} dynamic/fx/water";
    }
}

