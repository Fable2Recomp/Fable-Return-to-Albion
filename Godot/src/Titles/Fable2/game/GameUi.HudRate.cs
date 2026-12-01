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
    private int _hudLastMarks = -1;
    private long _hudLastWalks = -1;
    private Vector2I _hudLastViewportSize;
    private int _hudWarmFrames = 2;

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

        Camera3D? camera = GetViewport()?.GetCamera3D();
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
            bool marksMoved = marks > 0 && (
                origin.DistanceSquaredTo(_hudLastOrigin) > 1e-6f ||
                forward.Dot(_hudLastMarkForward) < 0.999998f ||
                System.MathF.Abs(fov - _hudLastFov) > 1e-3f);
            bool dirty = _hudWarmFrames > 0 ||
                marks != _hudLastMarks ||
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
            if (marks > 0)
            {
                _hudLastOrigin = origin;
                _hudLastMarkForward = forward;
                _hudLastFov = fov;
            }

            SubViewport.UpdateMode wantBare = dirty ? SubViewport.UpdateMode.Once : SubViewport.UpdateMode.Disabled;
            if (_viewport.RenderTargetUpdateMode != wantBare)
            {
                _viewport.RenderTargetUpdateMode = wantBare;
            }
            return;
        }

        _hudLastWalks = -1;
        _hudLastMarks = -1;
        if (_viewport.RenderTargetUpdateMode != SubViewport.UpdateMode.Always)
        {
            _viewport.RenderTargetUpdateMode = SubViewport.UpdateMode.Always;
        }
    }
}
