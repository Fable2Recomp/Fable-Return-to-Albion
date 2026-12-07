using System;
using System.Collections.Generic;
using Godot;
using Refii.Core;
using Refii.Fx;
using Refii.Game;
using Refii.Host;

namespace Refii.Models;

/// <summary>
/// Classic-only bone-attached FX root resolver: tracks guest attached effect handles on guest ticks
/// and resolves live entity bone/dummy poses on every display frame so Classic particle groups and
/// weapon/character trails advance at display refresh rather than stuttering at 15/30 Hz.
/// </summary>
public static class Engine_ClassicFxBoneRoots
{
    private readonly record struct TrackedRoot(
        uint Owner,
        uint Attached,
        Transform3D StatedRoot,
        bool Unrotated);

    private static readonly List<HostBridge.ActiveFx> LiveFx = new();
    private static readonly Dictionary<uint, TrackedRoot> RootsByHandle = new();
    private static readonly Dictionary<uint, uint> HandleByInstance = new();
    private static readonly Dictionary<uint, (Transform3D StatedEntityRoot, Transform3D BoneEntityRoot, bool Unrotated)>
        ResolvedByHandle = new();
    private static readonly HashSet<uint> SeenHandles = new();
    private static readonly List<uint> StaleHandles = new();
    private static readonly List<uint> StaleInstances = new();

    public static void Clear()
    {
        LiveFx.Clear();
        RootsByHandle.Clear();
        HandleByInstance.Clear();
        ResolvedByHandle.Clear();
        SeenHandles.Clear();
        StaleHandles.Clear();
        StaleInstances.Clear();
    }

    private static readonly Basis GuestIdentity = new(new Vector3(-1f, 0f, 0f), Vector3.Up, Vector3.Back);

    private static Vector3 ToGodotPoint(Vector3 g) => Refii.Core.Engine_GuestCoords.GuestToGodot(g);

    private static bool IsExactGuestIdentityRows(Vector3[] rows) =>
        rows.Length >= 3 &&
        rows[0] == new Vector3(1f, 0f, 0f) &&
        rows[1] == new Vector3(0f, 1f, 0f) &&
        rows[2] == new Vector3(0f, 0f, 1f);

    private static Transform3D ToGodotTransform(Vector3 position, Vector3[] rows)
    {
        if (rows.Length < 3 || rows[0].IsZeroApprox() || rows[2].IsZeroApprox())
        {
            return new Transform3D(GuestIdentity, ToGodotPoint(position));
        }

        var basis = new Basis(ToGodotPoint(rows[0]), ToGodotPoint(rows[2]), ToGodotPoint(rows[1]));
        float determinant = basis.Determinant();
        if (!float.IsFinite(determinant) || determinant is < 0.01f and > -0.01f)
        {
            return new Transform3D(GuestIdentity, ToGodotPoint(position));
        }

        return new Transform3D(basis, ToGodotPoint(position));
    }

    public static void Pump(bool guestFrame)
    {
        if (!Engine_RendererMode.ClassicActive || !HostBridge.IsGuestUp)
        {
            if (RootsByHandle.Count != 0)
            {
                Clear();
            }
            return;
        }

        if (guestFrame || LiveFx.Count == 0)
        {
            List<HostBridge.ActiveFx> live = HostBridge.GetActiveFx(LiveFx);
            SeenHandles.Clear();
            for (int i = 0; i < live.Count; i++)
            {
                HostBridge.ActiveFx fx = live[i];
                if (fx.Handle == 0u)
                {
                    continue;
                }
                if (fx.Instance != 0u)
                {
                    HandleByInstance[fx.Instance] = fx.Handle;
                }
                if (fx.Owner == 0u && fx.Attached == 0u)
                {
                    continue;
                }
                SeenHandles.Add(fx.Handle);
                bool hasRootTransform = fx.Root &&
                    fx.Position.IsFinite() &&
                    fx.Position.LengthSquared() < 1e10f &&
                    fx.Position != Vector3.Zero;
                if (!hasRootTransform && RootsByHandle.TryGetValue(fx.Handle, out TrackedRoot prev))
                {
                    RootsByHandle[fx.Handle] = prev with
                    {
                        Owner = fx.Owner != 0u ? fx.Owner : prev.Owner,
                        Attached = fx.Attached != 0u ? fx.Attached : prev.Attached,
                    };
                }
                else
                {
                    RootsByHandle[fx.Handle] = new TrackedRoot(
                        fx.Owner,
                        fx.Attached,
                        ToGodotTransform(fx.Position, fx.Rows),
                        IsExactGuestIdentityRows(fx.Rows));
                }
            }

            StaleHandles.Clear();
            foreach (uint key in RootsByHandle.Keys)
            {
                if (!SeenHandles.Contains(key))
                {
                    StaleHandles.Add(key);
                }
            }
            for (int i = 0; i < StaleHandles.Count; i++)
            {
                uint dead = StaleHandles[i];
                RootsByHandle.Remove(dead);
                ResolvedByHandle.Remove(dead);
            }

            StaleInstances.Clear();
            foreach (KeyValuePair<uint, uint> pair in HandleByInstance)
            {
                if (!SeenHandles.Contains(pair.Value))
                {
                    StaleInstances.Add(pair.Key);
                }
            }
            for (int i = 0; i < StaleInstances.Count; i++)
            {
                HandleByInstance.Remove(StaleInstances[i]);
            }
        }

        if (RootsByHandle.Count == 0 || GameEntities.Current is not { } entities)
        {
            ResolvedByHandle.Clear();
            return;
        }

        foreach (KeyValuePair<uint, TrackedRoot> pair in RootsByHandle)
        {
            TrackedRoot root = pair.Value;
            Transform3D statedEntityRoot = Engine_FxSystem.FxToEntityMeshTransform(root.StatedRoot);
            if (entities.TryPlaceAttachedEffect(
                    root.Owner, root.Attached, statedEntityRoot, out Transform3D placedEntityRoot))
            {
                ResolvedByHandle[pair.Key] = (statedEntityRoot, placedEntityRoot, root.Unrotated);
            }
            else
            {
                ResolvedByHandle.Remove(pair.Key);
            }
        }
    }

    public static bool TryResolveBoneAttachedWorld(
        uint ownerInstance,
        Transform3D rawGroupEntityWorld,
        bool rawIdentityBasis,
        bool exactIdentity4x4,
        out Transform3D resolvedEntityWorld)
    {
        resolvedEntityWorld = rawGroupEntityWorld;
        if (!Engine_RendererMode.ClassicActive ||
            exactIdentity4x4 ||
            ownerInstance == 0u ||
            !HandleByInstance.TryGetValue(ownerInstance, out uint rootKey) ||
            !ResolvedByHandle.TryGetValue(
                rootKey,
                out (Transform3D StatedEntityRoot, Transform3D BoneEntityRoot, bool Unrotated) bone))
        {
            return false;
        }

        if (rawGroupEntityWorld.Origin.DistanceSquaredTo(bone.StatedEntityRoot.Origin) > 16f)
        {
            return false;
        }

        resolvedEntityWorld = new Transform3D(
            rawIdentityBasis || bone.Unrotated ? Engine_FxSystem.EntityGuestIdentity : bone.BoneEntityRoot.Basis,
            bone.BoneEntityRoot.Origin);
        return true;
    }
}
