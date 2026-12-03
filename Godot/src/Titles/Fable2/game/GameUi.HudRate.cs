using Godot;
using Refii.Ui;

namespace Refii.Titles.Fable2;

/// <summary>`hud_half_rate` (<see cref="Engine_HudRate"/>): the bare HUD's viewport skips every other frame.</summary>
public partial class GameUi
{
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
    private ulong _hudLastVisualGen;
    private long _hudLastWalks = -1;
    private Vector2I _hudLastViewportSize;
    private int _hudWarmFrames = 2;

    /// <summary>
    /// Resolves whether the bare HUD <see cref="SubViewport"/> needs a <c>RenderTargetUpdateMode</c>
    /// write this frame. Godot leaves <see cref="SubViewport.UpdateMode.Once"/> latched after consuming
    /// the one-shot render, so consecutive dirty frames must re-assign <see cref="SubViewport.UpdateMode.Once"/>
    /// unconditionally rather than comparing against the latched value.
    /// </summary>
    internal static bool ShouldAssignBareUpdateMode(
        SubViewport.UpdateMode current, bool dirty, out SubViewport.UpdateMode next)
    {
        if (dirty)
        {
            next = SubViewport.UpdateMode.Once;
            return true;
        }

        next = SubViewport.UpdateMode.Disabled;
        return current != SubViewport.UpdateMode.Disabled;
    }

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

    /// <summary>Once a frame, after the UI's own process: draws or skips the UI viewport this frame.</summary>
    private void DriveHudRate()
    {
        if (_viewport is null)
        {
            _hudSkipped = false;
            return;
        }

        if (!IsRevealed || Refii.Game.GameWorld.CoverHeld || Refii.Core.Engine_RdHealth.IsDeviceLost)
        {
            _hudSkipped = false;
            _hudWarmFrames = 2;
            if (_viewport.RenderTargetUpdateMode != SubViewport.UpdateMode.Disabled)
            {
                _viewport.RenderTargetUpdateMode = SubViewport.UpdateMode.Disabled;
            }
            return;
        }

        Camera3D? camera = (_spriteViews[0].Camera is { } viewCam && GodotObject.IsInstanceValid(viewCam) ? viewCam : null)
            ?? GetViewport()?.GetCamera3D();
        Vector3 forward = camera is not null ? -camera.GlobalBasis.Z : Vector3.Zero;
        Vector3 origin = camera is not null ? camera.GlobalPosition : Vector3.Zero;
        float fov = camera?.Fov ?? 0f;
        bool bare = HasInGameUi && !IsPauseOrModalOpen(_pauseTreeUp, _modal) &&
            _hud is { Visible: true } && GodotObject.IsInstanceValid(_hud) &&
            !ModalPanelUp && !GameMorphMirror.OwnsInput && !GameDecorate.Active;
        int marks = (_worldIcons?.Lit ?? 0) + (_worldIconsTwo is { Visible: true } ? _worldIconsTwo.Lit : 0) +
            (_worldSprites?.Shown ?? 0) + (_worldSpritesTwo is { Visible: true } ? _worldSpritesTwo.Shown : 0);
        bool mods = _hud?.ModPieces is { Pieces.Count: > 0 };

        if (Engine_HudRate.Enabled)
        {
            _hudRateTouched = true;
            bool skip = Engine_HudRate.Skip(bare, marks, mods, forward.Dot(_hudDrawnForward), _hudSkipped);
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

        bool toastVisible = _toast is not null && GodotObject.IsInstanceValid(_toast) && _toast.Visible;
        if (bare && !mods && !toastVisible)
        {
            long walks = Engine_HudView.Walks;
            Vector2I vpSize = _viewport.Size;
            ulong visualGen = unchecked(
                (_worldIcons?.VisualGeneration ?? 0ul) +
                ((_worldIconsTwo is { Visible: true } ? _worldIconsTwo.VisualGeneration : 0ul) * 31ul) +
                ((_worldSprites?.VisualGeneration ?? 0ul) * 131ul) +
                ((_worldSpritesTwo is { Visible: true } ? _worldSpritesTwo.VisualGeneration : 0ul) * 521ul) +
                ((_reticule?.VisualGeneration ?? 0ul) * 2053ul) +
                ((_reticuleTwo is { Visible: true } ? _reticuleTwo.VisualGeneration : 0ul) * 4099ul) +
                ((_slowTimeDial?.VisualGeneration ?? 0ul) * 8209ul) +
                ((_slowTimeDialTwo is { Visible: true } ? _slowTimeDialTwo.VisualGeneration : 0ul) * 16411ul));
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
            bool dirty = _hudWarmFrames > 0 ||
                marks != _hudLastMarks ||
                visualGen != _hudLastVisualGen ||
                marksMoved ||
                walks != _hudLastWalks ||
                vpSize != _hudLastViewportSize ||
                Refii.Core.Engine_GuestFrame.Changed;
            if (_hudWarmFrames > 0)
            {
                --_hudWarmFrames;
            }
            _hudLastWalks = walks;
            _hudLastViewportSize = vpSize;
            _hudLastMarks = marks;
            _hudLastVisualGen = visualGen;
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

            if (ShouldAssignBareUpdateMode(_viewport.RenderTargetUpdateMode, dirty, out SubViewport.UpdateMode nextMode))
            {
                _viewport.RenderTargetUpdateMode = nextMode;
            }
            return;
        }

        _hudLastWalks = -1;
        _hudLastMarks = -1;
        _hudLastVisualGen = 0;
        if (_viewport.RenderTargetUpdateMode != SubViewport.UpdateMode.Always)
        {
            _viewport.RenderTargetUpdateMode = SubViewport.UpdateMode.Always;
        }
    }
}
