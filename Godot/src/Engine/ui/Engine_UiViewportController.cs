using Godot;

namespace Refii.Ui;

/// <summary>
/// Render demand for a UI <see cref="SubViewport"/> across both Fable 2 (shared viewport) and
/// Fable 3 (per-screen/HUD viewports). Front-end screens and active menus/overlays resolve to
/// <see cref="Continuous"/> ahead of any bare-HUD optimization.
/// </summary>
public enum UiViewportDemand
{
    Concealed,
    Continuous,
    DirtyTracked,
    EmptyInGame,
}

/// <summary>
/// Shared DRY controller for <see cref="SubViewport.RenderTargetUpdateMode"/> transitions across
/// Fable 2 (<c>GameUi</c>) and Fable 3 (<c>Fable3Hud</c>, <c>Fable3ListScreen</c>). Keeps
/// front-end and menu/overlay responsiveness structurally decoupled from bare-HUD update throttling.
/// </summary>
public sealed class Engine_UiViewportController
{
    private int _warmFrames = 2;
    private Vector2I _lastSize;
    private ulong _lastVisualGen;
    private bool _hasLastVisualGen;

    /// <summary>
    /// Classifies how a UI viewport should update this frame. Pure.
    /// Front-end screens and active menus/overlays always win (<see cref="UiViewportDemand.Continuous"/>)
    /// before bare-HUD dirty tracking or empty-HUD disabling are ever considered.
    /// </summary>
    public static UiViewportDemand ResolveDemand(
        bool concealedOrCovered,
        bool inGame,
        bool frontEndActive,
        bool anyOverlayOrMenuVisible,
        bool hasBareHudVisible,
        bool hasWorldMarks,
        bool hasModPieces)
    {
        if (concealedOrCovered)
        {
            return UiViewportDemand.Concealed;
        }

        if (!inGame || frontEndActive || anyOverlayOrMenuVisible || hasModPieces)
        {
            return UiViewportDemand.Continuous;
        }

        if (hasBareHudVisible || hasWorldMarks)
        {
            return UiViewportDemand.DirtyTracked;
        }

        return UiViewportDemand.EmptyInGame;
    }

    /// <summary>
    /// Resolves whether a <see cref="UiViewportDemand.DirtyTracked"/> viewport needs a
    /// <see cref="SubViewport.UpdateMode"/> write this frame. Godot leaves <see cref="SubViewport.UpdateMode.Once"/>
    /// latched after consuming the one-shot render, so consecutive dirty frames must re-assign
    /// <see cref="SubViewport.UpdateMode.Once"/> even when <paramref name="current"/> is already <c>Once</c>. Pure.
    /// </summary>
    public static bool ShouldAssignOnceMode(
        SubViewport.UpdateMode current,
        bool dirty,
        out SubViewport.UpdateMode next)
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
    /// Forces the next <paramref name="frames"/> tracked frames to redraw and invalidates the
    /// cached visual generation (used when a closed viewport re-opens or is re-revealed).
    /// </summary>
    public void ResetWarmFrames(int frames = 2)
    {
        _warmFrames = frames > 0 ? frames : 0;
        _hasLastVisualGen = false;
    }

    /// <summary>
    /// Evaluates whether a <see cref="UiViewportDemand.DirtyTracked"/> viewport needs a frame redraw
    /// due to warm-up frames, viewport resize, visual generation change, or caller-supplied extra dirt. Pure.
    /// </summary>
    public bool EvaluateDirtyTracked(Vector2I size, ulong visualGen, bool extraDirty)
    {
        if (size != _lastSize)
        {
            _lastSize = size;
            _warmFrames = 2;
        }

        bool genChanged = !_hasLastVisualGen || visualGen != _lastVisualGen;
        _lastVisualGen = visualGen;
        _hasLastVisualGen = true;

        bool dirty = _warmFrames > 0 || genChanged || extraDirty;
        if (_warmFrames > 0)
        {
            --_warmFrames;
        }

        return dirty;
    }

    /// <summary>Applies <paramref name="demand"/> to <paramref name="viewport"/> cleanly.</summary>
    public void Apply(
        SubViewport viewport,
        UiViewportDemand demand,
        ulong visualGen = 0ul,
        bool extraDirty = false)
    {
        switch (demand)
        {
            case UiViewportDemand.Concealed:
                ResetWarmFrames(2);
                if (viewport.RenderTargetUpdateMode != SubViewport.UpdateMode.Disabled)
                {
                    viewport.RenderTargetUpdateMode = SubViewport.UpdateMode.Disabled;
                }
                break;

            case UiViewportDemand.EmptyInGame:
                _hasLastVisualGen = false;
                if (viewport.RenderTargetUpdateMode != SubViewport.UpdateMode.Disabled)
                {
                    viewport.RenderTargetUpdateMode = SubViewport.UpdateMode.Disabled;
                }
                break;

            case UiViewportDemand.Continuous:
                _hasLastVisualGen = false;
                if (viewport.RenderTargetUpdateMode != SubViewport.UpdateMode.Always)
                {
                    viewport.RenderTargetUpdateMode = SubViewport.UpdateMode.Always;
                }
                break;

            case UiViewportDemand.DirtyTracked:
                bool dirty = EvaluateDirtyTracked(viewport.Size, visualGen, extraDirty);
                if (ShouldAssignOnceMode(viewport.RenderTargetUpdateMode, dirty, out SubViewport.UpdateMode next))
                {
                    viewport.RenderTargetUpdateMode = next;
                }
                break;
        }
    }
}
