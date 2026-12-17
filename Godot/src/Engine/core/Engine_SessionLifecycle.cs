using System;
using System.Collections.Generic;
using Godot;

namespace Refii.Core;

/// <summary>Defines which session/world lifecycle state activates a registered Godot node's <c>_Process</c> loop.</summary>
public enum SessionNodeScope
{
    InGameOnly,
    ActiveWorldOnly,
}

/// <summary>
/// Shared DRY lifecycle gate (Fable 2 &amp; Fable 3) that keeps gameplay-only nodes disabled on the
/// Front-End / Main Menu and invokes their safe teardown callbacks on the transition out of a game.
/// </summary>
public static class Engine_SessionLifecycle
{
    private readonly struct Entry
    {
        public readonly WeakReference<Node> Node;
        public readonly SessionNodeScope Scope;
        public readonly Action? OnDeactivate;

        public Entry(Node node, SessionNodeScope scope, Action? onDeactivate)
        {
            Node = new WeakReference<Node>(node);
            Scope = scope;
            OnDeactivate = onDeactivate;
        }
    }

    private static readonly List<Entry> Nodes = new();
    private static bool _inGame;
    private static bool _hasActiveWorld;

    /// <summary>Current guest in-game state tracked by <see cref="Sync"/>.</summary>
    public static bool IsInGame => _inGame;

    /// <summary>Current active-world state tracked by <see cref="Sync"/>.</summary>
    public static bool HasActiveWorld => _hasActiveWorld;

    /// <summary>
    /// Returns true when a node in <paramref name="scope"/> should receive <c>_Process</c> callbacks. Pure.
    /// </summary>
    public static bool ShouldNodeProcessForLifecycle(bool inGame, bool hasActiveWorld, SessionNodeScope scope) =>
        scope == SessionNodeScope.ActiveWorldOnly ? (inGame && hasActiveWorld) : inGame;

    /// <summary>
    /// Registers a gameplay-only node with an optional teardown callback invoked when leaving its
    /// active lifecycle scope, and sets its initial <c>_Process</c> state immediately.
    /// </summary>
    public static void Register(
        Node node,
        SessionNodeScope scope = SessionNodeScope.InGameOnly,
        Action? onDeactivate = null)
    {
        Nodes.Add(new Entry(node, scope, onDeactivate));
        if (GodotObject.IsInstanceValid(node))
        {
            node.SetProcess(ShouldNodeProcessForLifecycle(_inGame, _hasActiveWorld, scope));
        }
    }

    /// <summary>
    /// Synchronizes registered nodes on <paramref name="inGame"/> or <paramref name="hasActiveWorld"/>
    /// transitions; zero-cost when state is unchanged.
    /// </summary>
    public static void Sync(bool inGame, bool hasActiveWorld)
    {
        if (inGame == _inGame && hasActiveWorld == _hasActiveWorld)
        {
            return;
        }

        _inGame = inGame;
        _hasActiveWorld = hasActiveWorld;

        for (int i = Nodes.Count - 1; i >= 0; i--)
        {
            Entry entry = Nodes[i];
            if (!entry.Node.TryGetTarget(out Node? node) || !GodotObject.IsInstanceValid(node))
            {
                Nodes.RemoveAt(i);
                continue;
            }

            bool want = ShouldNodeProcessForLifecycle(inGame, hasActiveWorld, entry.Scope);
            if (!want)
            {
                entry.OnDeactivate?.Invoke();
            }

            if (GodotObject.IsInstanceValid(node))
            {
                node.SetProcess(want);
            }
        }
    }

    /// <summary>Clears tracked session nodes and resets cached lifecycle flags on teardown.</summary>
    public static void Reset()
    {
        Nodes.Clear();
        _inGame = false;
        _hasActiveWorld = false;
    }
}
