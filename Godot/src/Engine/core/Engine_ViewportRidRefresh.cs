using System;
using Godot;

namespace Refii.Core;

/// <summary>
/// Thread-safe asynchronous viewport texture RID refresh coordinator shared by offscreen half-res
/// layers (<c>Engine_EntityHighlightLayer</c>, <c>Engine_FxAdditiveLayer</c>).
/// </summary>
/// <typeparam name="TTexture">Viewport texture handle type (typically <see cref="Rid"/>).</typeparam>
public sealed class Engine_ViewportRidRefresh<TTexture> where TTexture : struct
{
    private readonly object _gate = new();
    private readonly Func<TTexture, bool> _isValid;

    private ulong _generation = 1UL;
    private bool _queued;
    private bool _stale;
    private Vector2I _targetSize;
    private TTexture _pendingRid;
    private Vector2I _pendingSize;
    private bool _hasPending;
    private TTexture _readyRid;
    private Vector2I _readySize;

    public Engine_ViewportRidRefresh(Func<TTexture, bool> isValid)
    {
        _isValid = isValid ?? throw new ArgumentNullException(nameof(isValid));
    }

    public ulong Generation
    {
        get { lock (_gate) return _generation; }
    }

    public bool IsQueued
    {
        get { lock (_gate) return _queued; }
    }

    public TTexture ReadyRid
    {
        get { lock (_gate) return _readyRid; }
    }

    public Vector2I ReadySize
    {
        get { lock (_gate) return _readySize; }
    }

    /// <summary>
    /// Invalidates cached and pending RIDs when the viewport resizes, bumping the generation so
    /// in-flight render-thread callbacks for superseded sizes are discarded cleanly.
    /// </summary>
    public void InvalidateForResize(Vector2I newSize)
    {
        lock (_gate)
        {
            ++_generation;
            _targetSize = newSize;
            _stale = false;
            _hasPending = false;
            _pendingRid = default;
            _pendingSize = default;
            _readyRid = default;
            _readySize = default;
        }
    }

    /// <summary>Marks the currently held device texture stale so the next drain re-queries it.</summary>
    public void MarkStale()
    {
        lock (_gate)
        {
            _stale = true;
        }
    }

    /// <summary>
    /// Claims an async render-thread RID refresh slot for the current <see cref="Generation"/> and
    /// target size. Returns false when a refresh is already queued or the size is empty.
    /// </summary>
    public bool TryBeginRefresh(out ulong generation, out Vector2I capturedSize)
    {
        lock (_gate)
        {
            if (_queued || _targetSize.X <= 0 || _targetSize.Y <= 0)
            {
                generation = 0UL;
                capturedSize = default;
                return false;
            }

            _queued = true;
            generation = _generation;
            capturedSize = _targetSize;
            return true;
        }
    }

    /// <summary>
    /// Completes an async render-thread RID query. Returns true only when <paramref name="generation"/>
    /// and <paramref name="size"/> still match the active target and <paramref name="valid"/> holds.
    /// </summary>
    public bool CompleteOnRenderThread(
        ulong generation,
        TTexture texRid,
        Vector2I size,
        bool valid,
        out bool needsRequeue)
    {
        lock (_gate)
        {
            _queued = false;
            bool hasTarget = _targetSize.X > 0 && _targetSize.Y > 0;
            if (generation == _generation && valid && size == _targetSize && _isValid(texRid))
            {
                _pendingRid = texRid;
                _pendingSize = size;
                _hasPending = true;
                needsRequeue = false;
                return true;
            }

            needsRequeue = hasTarget && (!valid || generation != _generation);
            return false;
        }
    }

    /// <summary>
    /// Adopts any completed pending RID unconditionally on every main-thread frame (even while the
    /// layer is inactive) so <c>Present</c> / <c>_usable</c> can never deadlock after resize or stale invalidation.
    /// </summary>
    /// <returns>True when <paramref name="readyRid"/> is valid and matches <paramref name="currentSize"/>.</returns>
    public bool DrainOnMainThread(
        Vector2I currentSize,
        out TTexture readyRid,
        out Vector2I readySize,
        out bool changed,
        out bool needsRefresh)
    {
        lock (_gate)
        {
            changed = false;
            if (currentSize != _targetSize && currentSize.X > 0 && currentSize.Y > 0)
            {
                ++_generation;
                _targetSize = currentSize;
                _hasPending = false;
                _pendingRid = default;
                _pendingSize = default;
                _readyRid = default;
                _readySize = default;
            }

            if (_stale)
            {
                _stale = false;
                if (_isValid(_readyRid) || _hasPending)
                {
                    changed = true;
                }

                _readyRid = default;
                _readySize = default;
                _hasPending = false;
                _pendingRid = default;
                _pendingSize = default;
            }

            if (_hasPending && _pendingSize == currentSize && _isValid(_pendingRid))
            {
                _readyRid = _pendingRid;
                _readySize = _pendingSize;
                _hasPending = false;
                _pendingRid = default;
                _pendingSize = default;
                changed = true;
            }

            bool ready = currentSize.X > 0 && currentSize.Y > 0 && _isValid(_readyRid) && _readySize == currentSize;
            readyRid = ready ? _readyRid : default;
            readySize = ready ? _readySize : default;
            needsRefresh = !_queued && !ready && currentSize.X > 0 && currentSize.Y > 0;
            return ready;
        }
    }
}
