using Godot;
using Refii.Host;
using Refii.Ui;

namespace Refii.Titles.Fable2;

/// <summary>
/// Per-frame update demand for Fable 2's shared UI <see cref="SubViewport"/> via
/// <see cref="Engine_UiViewportController"/>: front-end and non-HUD overlays run continuously,
/// bare HUD redraws on dirty state (or half-rate when <see cref="Engine_HudRate.Enabled"/>),
/// and empty/concealed UI states disable the viewport cleanly.
/// </summary>
public partial class GameUi
{
    private readonly Engine_UiViewportController _viewportController = new();
    private bool _hudSkipped;
    private bool _hudRateTouched;
    private Vector3 _hudDrawnForward;
    private Vector3 _hudLastOrigin;
    private Vector3 _hudLastMarkForward;
    private float _hudLastFov = -1f;
    private Vector3 _hudLastTwoOrigin;
    private Vector3 _hudLastTwoForward;
    private float _hudLastTwoFov = -1f;
    private int _hudLastMarks = -1;

    /// <summary>
    /// Resolves whether a dirty-tracked HUD <see cref="SubViewport"/> needs a <c>RenderTargetUpdateMode</c>
    /// write this frame. Preserved wrapper around <see cref="Engine_UiViewportController.ShouldAssignOnceMode"/>.
    /// </summary>
    internal static bool ShouldAssignBareUpdateMode(
        SubViewport.UpdateMode current, bool dirty, out SubViewport.UpdateMode next) =>
        Engine_UiViewportController.ShouldAssignOnceMode(current, dirty, out next);

    /// <summary>
    /// True when the pause root or any in-game modal screen is actively open.
    /// Fable 2 keeps the pause presentation tree mounted during normal gameplay with
    /// <c>ScreenId == 31</c> (<see cref="Engine_UiModel.InGameScreen.None"/>) and
    /// <c>RootActive == false</c>, so checking <c>_pauseTreeUp</c> alone falsely treats normal
    /// gameplay as paused.
    /// </summary>
    internal static bool IsPauseOrModalOpen(bool pauseTreeUp, Engine_UiModel.PauseState? modal)
    {
        if (modal is not { } state)
        {
            return false;
        }

        if (state.ModalMode is not (0u or 1u))
        {
            return true;
        }

        if (state.ScreenId == (uint)Engine_UiModel.InGameScreen.None || state.ScreenId == 0xFFFFFFFFu)
        {
            return false;
        }

        return state.ScreenId != (uint)Engine_UiModel.InGameScreen.PauseMenu || pauseTreeUp;
    }

    private static bool IsNodeVisible(Node3D? node) =>
        node is { Visible: true } && GodotObject.IsInstanceValid(node);

    private bool HasAnyNonHudOverlayVisible(bool inGame, bool pauseOrModalOpen, bool toastVisible) =>
        pauseOrModalOpen ||
        ModalPanelUp ||
        GameMorphMirror.OwnsInput ||
        GameDecorate.Active ||
        toastVisible ||
        _books.HasAnyVisibleBook() ||
        _surfaces.AnyUp ||
        OpenListBook is not null ||
        _hostPageBook.IsOpen ||
        IsNodeVisible(_hostMenuView) ||
        _boxes.Any ||
        Engine_UiDisplayBoxes.Open.Count > 0 ||
        _spells.WheelPlayer != 0 ||
        IsNodeVisible(_previewObject) ||
        IsNodeVisible(_rowActionPrompt) ||
        (inGame && (IsNodeVisible(_pauseView) || IsNodeVisible(_pauseBook) || IsNodeVisible(_screenMenuView) || IsNodeVisible(_coopStage)));

    /// <summary>Once a frame, after the UI's own process: draws or skips the UI viewport this frame.</summary>
    private void DriveHudRate()
    {
        if (_viewport is null)
        {
            _hudSkipped = false;
            return;
        }

        bool concealed = !IsRevealed || Refii.Game.GameWorld.CoverHeld || Refii.Core.Engine_RdHealth.IsDeviceLost;
        bool inGame = HostBridge.IsInGame;
        bool hudVisible = inGame && IsNodeVisible(_hud);
        bool hudTwoVisible = inGame && IsNodeVisible(_hudTwo);
        bool pauseOrModalOpen = inGame && IsPauseOrModalOpen(_pauseTreeUp, _modal);
        bool toastVisible = _toast is not null && GodotObject.IsInstanceValid(_toast) && _toast.Visible;
        bool anyOverlayVisible = HasAnyNonHudOverlayVisible(inGame, pauseOrModalOpen, toastVisible);

        int marks = inGame
            ? (_worldIcons?.Lit ?? 0) + (_worldIconsTwo is { Visible: true } ? _worldIconsTwo.Lit : 0) +
              (_worldSprites?.Shown ?? 0) + (_worldSpritesTwo is { Visible: true } ? _worldSpritesTwo.Shown : 0)
            : 0;
        bool mods = inGame && _hud?.ModPieces is { Pieces.Count: > 0 };

        UiViewportDemand demand = Engine_UiViewportController.ResolveDemand(
            concealedOrCovered: concealed,
            inGame: inGame,
            frontEndActive: _frontendUp,
            anyOverlayOrMenuVisible: anyOverlayVisible,
            hasBareHudVisible: hudVisible || hudTwoVisible,
            hasWorldMarks: marks > 0,
            hasModPieces: mods);

        Camera3D? camera = (_spriteViews[0].Camera is { } viewCam && GodotObject.IsInstanceValid(viewCam) ? viewCam : null)
            ?? GetViewport()?.GetCamera3D();
        Vector3 forward = camera is not null ? -camera.GlobalBasis.Z : Vector3.Zero;

        if (Engine_HudRate.Enabled && demand == UiViewportDemand.DirtyTracked)
        {
            _hudRateTouched = true;
            bool skip = Engine_HudRate.Skip(true, marks, mods, forward.Dot(_hudDrawnForward), _hudSkipped);
            _hudSkipped = skip;
            if (!skip)
            {
                _hudDrawnForward = forward;
            }

            SubViewport.UpdateMode rateWant = skip ? SubViewport.UpdateMode.Disabled : SubViewport.UpdateMode.Always;
            if (_viewport.RenderTargetUpdateMode != rateWant)
            {
                _viewport.RenderTargetUpdateMode = rateWant;
            }
            return;
        }

        _hudRateTouched = false;
        _hudSkipped = false;

        if (demand != UiViewportDemand.DirtyTracked)
        {
            _hudLastMarks = -1;
            _viewportController.Apply(_viewport, demand);
            return;
        }

        Vector3 origin = camera is not null ? camera.GlobalPosition : Vector3.Zero;
        float fov = camera?.Fov ?? 0f;
        ulong visualGen = unchecked(
            (_worldIcons?.VisualGeneration ?? 0ul) +
            ((_worldIconsTwo is { Visible: true } ? _worldIconsTwo.VisualGeneration : 0ul) * 31ul) +
            ((_worldSprites?.VisualGeneration ?? 0ul) * 131ul) +
            ((_worldSpritesTwo is { Visible: true } ? _worldSpritesTwo.VisualGeneration : 0ul) * 521ul) +
            ((_reticule?.VisualGeneration ?? 0ul) * 2053ul) +
            ((_reticuleTwo is { Visible: true } ? _reticuleTwo.VisualGeneration : 0ul) * 4099ul) +
            ((_slowTimeDial?.VisualGeneration ?? 0ul) * 8209ul) +
            ((_slowTimeDialTwo is { Visible: true } ? _slowTimeDialTwo.VisualGeneration : 0ul) * 16411ul) +
            ((_hud?.VisualGeneration ?? 0ul) * 32771ul) +
            ((_hudTwo is { Visible: true } ? _hudTwo.VisualGeneration : 0ul) * 65537ul) +
            ((_hud?.GlintDriver?.RenderGeneration ?? 0ul) * 131071ul) +
            ((_hudTwo is { Visible: true } ? _hudTwo.GlintDriver?.RenderGeneration ?? 0ul : 0ul) * 262147ul));
        Camera3D? twoCam = Refii.Core.Engine_Views.Split
            ? Refii.Core.Engine_Views.SecondViewport?.GetCamera3D()
            : null;
        Vector3 twoForward = twoCam is not null ? -twoCam.GlobalBasis.Z : Vector3.Zero;
        Vector3 twoOrigin = twoCam is not null ? twoCam.GlobalPosition : Vector3.Zero;
        float twoFov = twoCam?.Fov ?? 0f;
        bool marksMoved = marks > 0 && (
            origin.DistanceSquaredTo(_hudLastOrigin) > 1e-6f ||
            forward.Dot(_hudLastMarkForward) < 0.999998f ||
            System.MathF.Abs(fov - _hudLastFov) > 1e-3f ||
            (twoCam is not null && (
                twoOrigin.DistanceSquaredTo(_hudLastTwoOrigin) > 1e-6f ||
                twoForward.Dot(_hudLastTwoForward) < 0.999998f ||
                System.MathF.Abs(twoFov - _hudLastTwoFov) > 1e-3f)));
        // The world cuts the sprites per pixel, so whoever walks past one changes it while both the
        // sprite and the camera stand still.
        bool marksCut = (_worldSprites?.Shown ?? 0) > 0 || _worldSpritesTwo is { Visible: true, Shown: > 0 };
        bool extraDirty = marks != _hudLastMarks || marksMoved || marksCut;
        _hudLastMarks = marks;
        if (marks > 0)
        {
            _hudLastOrigin = origin;
            _hudLastMarkForward = forward;
            _hudLastFov = fov;
            if (twoCam is not null)
            {
                _hudLastTwoOrigin = twoOrigin;
                _hudLastTwoForward = twoForward;
                _hudLastTwoFov = twoFov;
            }
        }

        _viewportController.Apply(_viewport, demand, visualGen, extraDirty);
    }
}
