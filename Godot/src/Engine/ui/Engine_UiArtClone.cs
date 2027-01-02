using Godot;

namespace Refii.Ui;

/// <summary>
/// Clone of a piece of UI art (<see cref="Engine_UiTheme.Art"/>): the same tree
/// <c>Duplicate()</c> makes, without listing every property of every node.
/// </summary>
/// <remarks>
/// <c>Duplicate()</c> copies a node by listing its properties, and a mesh's list asks the
/// RenderingServer for its instance shader parameters. With the render thread separate, each ask waits
/// for that thread to catch up: on the S25+ the owned books built behind the
/// loading screen asked 14,363 times, and their frames ran 240 ms to 1.3 s, about 13 s of the main
/// thread in a 39 s load. Nearly all UI art is plain nodes and quads from <see cref="Engine_UiSceneBuilder"/>,
/// which states a handful of properties on each, so those are copied by name: a property the builder
/// starts to state on them belongs here too. Any other kind of node is duplicated, with all below it.
///
/// The clone is the one <c>Duplicate()</c> gives: sub-resources shared (Art gives the clone its own
/// materials after), metadata and groups kept, and no owners, as the art's own nodes have none.
/// </remarks>
public static class Engine_UiArtClone
{
    /// <summary>A clone of <paramref name="source"/> and everything below it.</summary>
    public static Node3D Clone(Node3D source) => (Node3D)CloneNode(source);

    private static Node CloneNode(Node source)
    {
        if (Bare(source) is not { } clone) return source.Duplicate();

        clone.Name = source.Name;
        foreach (StringName meta in source.GetMetaList()) clone.SetMeta(meta, source.GetMeta(meta));
        foreach (StringName group in source.GetGroups()) clone.AddToGroup(group);
        for (int i = 0, count = source.GetChildCount(); i < count; i++) clone.AddChild(CloneNode(source.GetChild(i)));
        return clone;
    }

    /// <summary>A plain node or quad with the state of <paramref name="source"/>; null for any other kind.</summary>
    private static Node3D? Bare(Node source)
    {
        Node3D clone;
        if (source.GetType() == typeof(MeshInstance3D))
        {
            var mesh = (MeshInstance3D)source;
            clone = new MeshInstance3D
            {
                Mesh = mesh.Mesh,
                MaterialOverride = mesh.MaterialOverride,
                CastShadow = mesh.CastShadow,
                Layers = mesh.Layers,
            };
        }
        else if (source.GetType() == typeof(Node3D)) clone = new Node3D();
        else return null;

        var spatial = (Node3D)source;
        clone.Transform = spatial.Transform;
        clone.Visible = spatial.Visible;
        return clone;
    }
}
