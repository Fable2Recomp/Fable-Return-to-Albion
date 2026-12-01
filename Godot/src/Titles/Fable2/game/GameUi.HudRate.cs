using Godot;
using Refii.Ui;

namespace Refii.Titles.Fable2;

/// <summary>`hud_half_rate` (<see cref="Engine_HudRate"/>): the bare HUD's viewport skips every other frame.</summary>
public partial class GameUi
{
    private bool _hudSkipped;
    private bool _hudRateTouched;
    private Vector3 _hudDrawnForward;
    private long _hudLastWalks = -1;
    private Vector2I _hudLastViewportSize;
    private int _hudWarmFrames = 2;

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

        Vector3 forward = GetViewport()?.GetCamera3D() is { } camera ? -camera.GlobalBasis.Z : Vector3.Zero;
        bool bare = HasInGameUi && !_pauseTreeUp && _modal is not { ScreenId: not 0 and not 0xFFFFFFFFu } &&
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
        if (bare && marks == 0 && !mods && !toastVisible)
        {
            long walks = Engine_HudView.Walks;
            Vector2I vpSize = _viewport.Size;
            bool dirty = _hudWarmFrames > 0 ||
                walks != _hudLastWalks ||
                vpSize != _hudLastViewportSize ||
                Refii.Core.Engine_GuestFrame.Changed;
            if (_hudWarmFrames > 0)
            {
                --_hudWarmFrames;
            }
            _hudLastWalks = walks;
            _hudLastViewportSize = vpSize;

            SubViewport.UpdateMode wantBare = dirty ? SubViewport.UpdateMode.Once : SubViewport.UpdateMode.Disabled;
            if (_viewport.RenderTargetUpdateMode != wantBare)
            {
                _viewport.RenderTargetUpdateMode = wantBare;
            }
            return;
        }

        _hudLastWalks = -1;
        if (_viewport.RenderTargetUpdateMode != SubViewport.UpdateMode.Always)
        {
            _viewport.RenderTargetUpdateMode = SubViewport.UpdateMode.Always;
        }
    }
}
