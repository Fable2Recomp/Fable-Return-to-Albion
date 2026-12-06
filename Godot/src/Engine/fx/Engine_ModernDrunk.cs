using System;
using Godot;

namespace Refii.Fx;

/// <summary>
/// Pure helper for building the fullscreen Modern drunk displacement quad without touching Godot Nodes.
/// </summary>
public static class Engine_ModernDrunkMath
{
    public static void BuildFullscreenQuad(
        Vector2 viewportSize,
        Vector2 texSize,
        Span<Vector2> outPoints,
        Span<Vector2> outUv)
    {
        float w = MathF.Max(viewportSize.X, 1f);
        float h = MathF.Max(viewportSize.Y, 1f);
        float tw = MathF.Max(texSize.X, 1f);
        float th = MathF.Max(texSize.Y, 1f);

        outPoints[0] = new Vector2(0f, 0f);
        outPoints[1] = new Vector2(0f, h);
        outPoints[2] = new Vector2(w, h);
        outPoints[3] = new Vector2(w, 0f);

        outUv[0] = new Vector2(0f, 0f);
        outUv[1] = new Vector2(0f, th);
        outUv[2] = new Vector2(tw, th);
        outUv[3] = new Vector2(tw, 0f);
    }
}

/// <summary>
/// 100% host-owned Modern drunk warp driven by 8-byte <see cref="Refii.Host.HostBridge.GetDrunkState"/>
/// (zero guest quad polling): draws a fullscreen <c>FXT_Fullscreen_Drunk.tex</c> <see cref="Polygon2D"/>
/// per active drunk hero view in <see cref="Engine_FxDisplacement"/>.
/// </summary>
public static class Engine_ModernDrunk
{
    private const string DrunkTexture = "Art/GUI/HUD/FXT_Fullscreen_Drunk.tex";
    private const string ShaderPath = "res://src/Engine/fx/fx_displacement_quad.gdshader";
    private const int ViewCount = 2;

    private static readonly Polygon2D?[] _nodes = new Polygon2D?[ViewCount];
    private static readonly Vector2[][] _points = { new Vector2[4], new Vector2[4] };
    private static readonly Vector2[][] _uvs = { new Vector2[4], new Vector2[4] };
    private static readonly Vector2[] _lastViewportSize = new Vector2[ViewCount];
    private static Texture2D? _texture;
    private static ShaderMaterial? _material;
    private static bool _tried;

    /// <summary>Quads drawn at the last pump, over both views.</summary>
    public static int Drawn { get; private set; }

    public static void Pump(Node context)
    {
        Refii.Host.HostBridge.GetDrunkState(out _, out uint drunkMask);
        if (drunkMask != 0u)
        {
            Engine_FxDisplacement.Ensure(context);
            if (!Ensure())
            {
                drunkMask = 0u;
            }
        }

        Engine_FxDisplacement? second = Engine_FxDisplacement.SecondView;
        bool split = Refii.Core.Engine_Views.Split && second is not null;
        bool view0Drunk = (drunkMask & 1u) != 0u;
        bool view1Drunk = split && (drunkMask & 2u) != 0u;

        int drawn = 0;
        if (DrawView(0, Engine_FxDisplacement.Current?.Target, view0Drunk))
        {
            ++drawn;
        }
        if (DrawView(1, split ? second!.Target : null, view1Drunk))
        {
            ++drawn;
        }
        if (drawn > 0)
        {
            Engine_DisplacementGate.WakeDrunk();
        }
        Drawn = drawn;
    }

    private static bool DrawView(int view, SubViewport? target, bool active)
    {
        Polygon2D? node = _nodes[view];
        bool targetValid = target is not null && GodotObject.IsInstanceValid(target);
        if (node is not null && (!GodotObject.IsInstanceValid(node) || !targetValid || node.GetParent() != target))
        {
            if (GodotObject.IsInstanceValid(node))
            {
                node.QueueFree();
            }
            node = _nodes[view] = null;
            _lastViewportSize[view] = Vector2.Zero;
        }

        if (!active || !targetValid)
        {
            if (node is not null && node.Visible)
            {
                node.Visible = false;
            }
            return false;
        }

        Vector2 size = target!.Size;
        if (size.X <= 0f || size.Y <= 0f)
        {
            if (node is not null && node.Visible)
            {
                node.Visible = false;
            }
            return false;
        }

        bool created = false;
        if (node is null)
        {
            node = new Polygon2D { Name = $"DrunkQuad{view}", Texture = _texture, Material = _material };
            target.AddChild(node);
            _nodes[view] = node;
            created = true;
        }

        if (created || _lastViewportSize[view] != size)
        {
            Engine_ModernDrunkMath.BuildFullscreenQuad(size, _texture!.GetSize(), _points[view], _uvs[view]);
            node.Polygon = _points[view];
            node.UV = _uvs[view];
            _lastViewportSize[view] = size;
        }

        if (!node.Visible)
        {
            node.Visible = true;
        }
        return true;
    }

    private static bool Ensure()
    {
        if (_material is not null)
        {
            return true;
        }
        if (_tried)
        {
            return false;
        }
        _tried = true;
        _texture = Refii.Textures.Engine_TexLibrary.Get(DrunkTexture, Refii.Textures.TexSemantic.Unknown,
            Refii.Models.Engine_BnkMeshLoader.ReadBytes, out _);
        if (_texture is null)
        {
            GD.Print("[fx] the drunk displacement texture did not load; the warp stays off");
            return false;
        }
        _material = new ShaderMaterial { Shader = GD.Load<Shader>(ShaderPath) };
        return true;
    }
}
