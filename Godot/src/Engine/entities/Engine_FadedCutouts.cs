using System.Collections.Generic;
using System.Runtime.CompilerServices;
using Godot;
using Refii.Core;
using Refii.Models;

namespace Refii.Entities;

public static class Engine_FadedCutouts
{
    public const int RaisedPriority = StampPriority + 1;

    private const int StampPriority = Engine_MdlMaterial.CutoutRenderPriority + 1;

    private static readonly ConditionalWeakTable<MeshInstance3D, Raised> RaisedNodes = new();

    public static int DepthPriority => Engine_Platform.IsMobileRenderer ? (int)Material.RenderPriorityMin : StampPriority;

    internal readonly record struct RaisedSurface(int Index, ShaderMaterial Source, ShaderMaterial Copy);

    private sealed class Raised
    {
        public required Mesh Mesh;
        public required List<RaisedSurface> Surfaces;
    }

    public static void Set(MeshInstance3D node, bool faded)
    {
        if (!RaisedNodes.TryGetValue(node, out Raised? raised))
        {
            if (faded)
                Raise(node);

            return;
        }

        if (faded && IsCurrent(node, raised))
            return;

        Lower(node, raised);

        if (faded)
            Raise(node);
    }

    public static void Refresh(MeshInstance3D node)
    {
        if (RaisedNodes.TryGetValue(node, out Raised? raised))
        {
            Lower(node, raised);
            Raise(node);
        }
    }

    internal static List<RaisedSurface> CopiesFor(MeshInstance3D node)
    {
        List<RaisedSurface> surfaces = new();
        int count = node.GetSurfaceOverrideMaterialCount();

        for (int index = 0; index < count; index++)
        {
            if (node.GetActiveMaterial(index) is ShaderMaterial { RenderPriority: Engine_MdlMaterial.CutoutRenderPriority } source)
            {
                ShaderMaterial copy = Engine_MaterialCopy.Shallow(source);
                copy.RenderPriority = RaisedPriority;
                surfaces.Add(new RaisedSurface(index, source, copy));
            }
        }

        return surfaces;
    }

    private static void Raise(MeshInstance3D node)
    {
        if (Engine_Platform.IsMobileRenderer || node.Mesh is not { } mesh || node.MaterialOverride is not null)
            return;

        List<RaisedSurface> surfaces = CopiesFor(node);
        Rid instance = node.GetInstance();

        foreach (RaisedSurface surface in surfaces)
        {
            Rid material = surface.Copy.GetRid();
            RenderingServer.InstanceSetSurfaceOverrideMaterial(instance, surface.Index, material);
        }

        RaisedNodes.Add(node, new Raised
        {
            Mesh = mesh,
            Surfaces = surfaces,
        });
    }

    private static void Lower(MeshInstance3D node, Raised raised)
    {
        RaisedNodes.Remove(node);
        int count = node.GetSurfaceOverrideMaterialCount();
        Rid instance = node.GetInstance();

        foreach (RaisedSurface surface in raised.Surfaces)
        {
            if (surface.Index >= count)
                continue;

            Rid material = node.GetSurfaceOverrideMaterial(surface.Index)?.GetRid() ?? default;
            RenderingServer.InstanceSetSurfaceOverrideMaterial(instance, surface.Index, material);
        }
    }

    private static bool IsCurrent(MeshInstance3D node, Raised raised)
    {
        if (!ReferenceEquals(node.Mesh, raised.Mesh))
            return false;

        foreach (RaisedSurface surface in raised.Surfaces)
        {
            if (!ReferenceEquals(node.GetActiveMaterial(surface.Index), surface.Source))
                return false;
        }

        return true;
    }
}
