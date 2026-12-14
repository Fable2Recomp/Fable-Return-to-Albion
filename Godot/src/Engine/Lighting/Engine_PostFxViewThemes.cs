using System;
using System.Collections.Generic;

namespace Refii.Lighting;

/// <summary>
/// A LOOK THAT IS ONE PLAYER'S IS DRAWN IN THAT PLAYER'S VIEW ONLY. The guest composes one environment
/// theme per world tick: its script blends (<c>EnvironmentTheme.BlendToEnvironmentTheme(name, weight,
/// seconds)</c>, no entity) and its stack fold into one record, and the host draws that record in every
/// view. Two statements make a theme layer one view's while the views are split:
/// <list type="bullet">
/// <item><see cref="OwnGuestLayer"/>: a record of the guest's script-blend list is composed into one view
/// only, at the weight the guest gives it.</item>
/// <item><see cref="State"/>: a layer of the host's own, for one view, moving to a target weight over a
/// time, as the guest's own blend does; never written into the guest's list, so the other view and
/// the save never see it.</item>
/// </list>
/// Nothing stated, or not split: one theme for every view, exactly as before. Pure and thread-safe;
/// the composer (Engine_SkyEnvironmentNode) asks it on the main thread.
/// </summary>
public static class Engine_PostFxViewThemes
{
    public const int Views = 2;

    private static readonly object Gate = new();

    private static readonly Dictionary<uint, int> Owners = new();

    private sealed class Layer
    {
        public float Weight;
        public float Target;
        public float PerSecond;
    }

    private static readonly Dictionary<uint, Layer>[] Own = { new(), new() };

    private static double _now = double.NaN;

    /// <summary>The guest's script-blend record <paramref name="record"/> (its name's FNV-1) is
    /// <paramref name="view"/>'s own while the views are split.</summary>
    public static void OwnGuestLayer(uint record, int view)
    {
        if (view is < 0 or >= Views)
        {
            return;
        }

        lock (Gate)
        {
            Owners[record] = view;
        }
    }

    /// <summary>Which view owns the guest's script-blend record <paramref name="record"/>, or -1.</summary>
    public static int OwnerOf(uint record)
    {
        lock (Gate)
        {
            return Owners.TryGetValue(record, out int view) ? view : -1;
        }
    }

    /// <summary>Whether <paramref name="view"/> composes the guest's script-blend record
    /// <paramref name="record"/>: every view does, except where another view owns it.</summary>
    public static bool Composes(int view, uint record)
    {
        int owner = OwnerOf(record);
        return owner < 0 || owner == view;
    }

    /// <summary>
    /// <paramref name="view"/>'s own layer of <paramref name="record"/> moves to
    /// <paramref name="target"/> (0..1) over <paramref name="seconds"/> (0 or less: at once). A layer
    /// already moving to the same target keeps its pace.
    /// </summary>
    public static void State(int view, uint record, float target, float seconds)
    {
        if (view is < 0 or >= Views || !float.IsFinite(target))
        {
            return;
        }

        target = Math.Clamp(target, 0f, 1f);
        lock (Gate)
        {
            Dictionary<uint, Layer> layers = Own[view];
            if (!layers.TryGetValue(record, out Layer? layer))
            {
                if (target <= 0f)
                {
                    return;
                }

                layer = new Layer();
                layers[record] = layer;
            }

            if (layer.Target == target && layer.PerSecond > 0f)
            {
                return;
            }

            layer.Target = target;
            float distance = MathF.Abs(target - layer.Weight);
            layer.PerSecond = seconds > 0f && float.IsFinite(seconds) ? distance / seconds : float.PositiveInfinity;
        }
    }

    /// <summary>Moves every stated layer to the time <paramref name="seconds"/> (any monotonic clock); a
    /// layer back at zero is dropped.</summary>
    public static void Advance(double seconds)
    {
        lock (Gate)
        {
            float dt = double.IsNaN(_now) || seconds < _now ? 0f : (float)(seconds - _now);
            _now = seconds;
            foreach (Dictionary<uint, Layer> layers in Own)
            {
                List<uint>? gone = null;
                foreach ((uint record, Layer layer) in layers)
                {
                    float step = float.IsPositiveInfinity(layer.PerSecond) ? float.PositiveInfinity : layer.PerSecond * dt;
                    layer.Weight = layer.Weight < layer.Target
                        ? MathF.Min(layer.Weight + step, layer.Target)
                        : MathF.Max(layer.Weight - step, layer.Target);
                    if (layer.Weight <= 0f && layer.Target <= 0f)
                    {
                        (gone ??= new List<uint>()).Add(record);
                    }
                }

                if (gone is not null)
                {
                    foreach (uint record in gone)
                    {
                        layers.Remove(record);
                    }
                }
            }
        }
    }

    /// <summary>Whether <paramref name="view"/> has a layer of its own above zero now.</summary>
    public static bool HasLayers(int view)
    {
        if (view is < 0 or >= Views)
        {
            return false;
        }

        lock (Gate)
        {
            foreach (Layer layer in Own[view].Values)
            {
                if (layer.Weight > 0f)
                {
                    return true;
                }
            }

            return false;
        }
    }

    /// <summary><paramref name="view"/>'s own layers above zero, as (record, weight), into
    /// <paramref name="into"/> (cleared first).</summary>
    public static void Layers(int view, List<(uint Record, float Weight)> into)
    {
        into.Clear();
        if (view is < 0 or >= Views)
        {
            return;
        }

        lock (Gate)
        {
            foreach ((uint record, Layer layer) in Own[view])
            {
                if (layer.Weight > 0f)
                {
                    into.Add((record, layer.Weight));
                }
            }
        }
    }

    /// <summary>Forgets every statement (a title leaving, tests).</summary>
    public static void Reset()
    {
        lock (Gate)
        {
            Owners.Clear();
            foreach (Dictionary<uint, Layer> layers in Own)
            {
                layers.Clear();
            }

            _now = double.NaN;
        }
    }
}
