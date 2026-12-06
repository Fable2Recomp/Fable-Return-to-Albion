using System;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using GdUnit4;
using Godot;
using Refii.Fx;
using Refii.Launcher.Core;
using static GdUnit4.Assertions;

namespace Refii.Tests;

/// <summary>`android_displacement_in_view` (<see cref="Engine_DisplacementGate"/>): the frustum decision, the wake bookkeeping and the setting.</summary>
[TestSuite]
public sealed class DisplacementGateTests
{
    private static string FileText(string repoPath, [CallerFilePath] string source = "") =>
        File.ReadAllText(Path.GetFullPath(Path.Combine(Path.GetDirectoryName(source)!, "../../..", repoPath))).Replace("\r\n", "\n");

    /// <summary>A box frustum, x, y and z in [-10, 10], with outward normals as Camera3D.GetFrustum gives them.</summary>
    private static Plane[] Cube() => new[]
    {
        new Plane(new Vector3(1, 0, 0), 10), new Plane(new Vector3(-1, 0, 0), 10),
        new Plane(new Vector3(0, 1, 0), 10), new Plane(new Vector3(0, -1, 0), 10),
        new Plane(new Vector3(0, 0, 1), 10), new Plane(new Vector3(0, 0, -1), 10),
    };

    private static Aabb At(float x, float size = 1f) => new(new Vector3(x, 0, 0), new Vector3(size, size, size));

    /// <summary>A box inside or across the frustum is seen; one past the slack is not.</summary>
    [TestCase]
    public void BoxesOutsideTheFrustumAreNotSeen()
    {
        Plane[] planes = Cube();
        AssertThat(Engine_DisplacementGate.AnyTouches(new[] { At(0) }, planes)).IsTrue();
        AssertThat(Engine_DisplacementGate.AnyTouches(new[] { At(9.5f) }, planes)).IsTrue();
        // Within Engine_DisplacementMeshes.FrustumSlack (1 m) past the plane: still seen.
        AssertThat(Engine_DisplacementGate.AnyTouches(new[] { At(10.5f) }, planes)).IsTrue();
        AssertThat(Engine_DisplacementGate.AnyTouches(new[] { At(12f) }, planes)).IsFalse();
        AssertThat(Engine_DisplacementGate.AnyTouches(new[] { At(-30f), At(0) }, planes)).IsTrue();
        AssertThat(Engine_DisplacementGate.AnyTouches(ReadOnlySpan<Aabb>.Empty, planes)).IsFalse();
    }

    /// <summary>The effect and body boxes are the local box under the transform, grown by their margins.</summary>
    [TestCase]
    public void BoxesFollowTheTransformAndGrow()
    {
        var placed = new Transform3D(Basis.Identity, new Vector3(20, 0, 0));
        Aabb local = new(Vector3.Zero, Vector3.One);
        Aabb effect = Engine_DisplacementGate.EffectBox(placed, local);
        AssertThat(effect.Position).IsEqual(new Vector3(20 - Engine_DisplacementGate.EffectMargin, -1, -1));
        AssertThat(effect.Size).IsEqual(Vector3.One * (1 + 2 * Engine_DisplacementGate.EffectMargin));
        Aabb body = Engine_DisplacementGate.BodyBox(placed, local);
        AssertThat(body.Size).IsEqual(Vector3.One * (1 + 2 * Engine_DisplacementGate.BodyPad));
        Aabb mesh = Engine_DisplacementGate.MeshParticleBox(placed, new Vector3(1, 0, 0), 0.5f);
        AssertThat(mesh.GetCenter()).IsEqual(new Vector3(21, 0, 0));
        AssertThat(mesh.Size.X).IsEqual(2.5f);

        Aabb minClamped = Engine_DisplacementGate.MeshParticleBox(placed, new Vector3(1, 0, 0), 0.1f);
        AssertThat(minClamped.Size.X).IsEqual(2.0f);

        Aabb large = Engine_DisplacementGate.MeshParticleBox(placed, new Vector3(1, 0, 0), 2.0f);
        AssertThat(large.Size.X).IsEqual(10.0f);
    }

    /// <summary>Off, every wake is outright; on, a wake with a box is gated, the drunk warp never.</summary>
    [TestCase]
    public void OnlyBoxedWakesAreGatedAndOnlyWhenOn()
    {
        Engine_DisplacementGate.Reset();
        var a = new object();
        AssertThat(Engine_DisplacementGate.Note(Engine_DisplacementGate.Kind.Effect, a, null, At(0), true, enabled: false, 10)).IsFalse();
        AssertThat(Engine_DisplacementGate.Note(Engine_DisplacementGate.Kind.Effect, new object(), null, At(0), true, enabled: true, 10)).IsTrue();
        AssertThat(Engine_DisplacementGate.Note(Engine_DisplacementGate.Kind.Body, new object(), null, At(0), true, enabled: true, 10)).IsTrue();
        AssertThat(Engine_DisplacementGate.Note(Engine_DisplacementGate.Kind.FxMesh, new object(), null, default, false, enabled: true, 10)).IsFalse();
        AssertThat(Engine_DisplacementGate.Note(Engine_DisplacementGate.Kind.Drunk, null, null, At(0), true, enabled: true, 10)).IsFalse();
        Engine_DisplacementGate.Reset();
    }

    /// <summary>The take-back test sees this frame's and last frame's boxes, not older ones.</summary>
    [TestCase]
    public void SeesThisAndLastFramesBoxesOnly()
    {
        Engine_DisplacementGate.Reset();
        Plane[] planes = Cube();
        Engine_DisplacementGate.Note(Engine_DisplacementGate.Kind.Effect, new object(), null, At(50), true, true, 10);
        AssertThat(Engine_DisplacementGate.SeenIn(planes, 10)).IsFalse();
        Engine_DisplacementGate.Note(Engine_DisplacementGate.Kind.Body, new object(), null, At(0), true, true, 10);
        AssertThat(Engine_DisplacementGate.SeenIn(planes, 10)).IsTrue();
        AssertThat(Engine_DisplacementGate.SeenIn(planes, 11)).IsTrue();
        Engine_DisplacementGate.Note(Engine_DisplacementGate.Kind.Effect, new object(), null, At(50), true, true, 11);
        AssertThat(Engine_DisplacementGate.SeenIn(planes, 11)).IsTrue();
        Engine_DisplacementGate.Note(Engine_DisplacementGate.Kind.Effect, new object(), null, At(50), true, true, 12);
        AssertThat(Engine_DisplacementGate.SeenIn(planes, 12)).IsFalse();
        Engine_DisplacementGate.Reset();
    }

    /// <summary>One owner's boxes in a row merge into one; past the capacity a wake is outright.</summary>
    [TestCase]
    public void MergesAnOwnersBoxesAndOverflowsOutright()
    {
        Engine_DisplacementGate.Reset();
        Plane[] planes = Cube();
        var system = new object();
        Engine_DisplacementGate.Note(Engine_DisplacementGate.Kind.FxMesh, system, "smoke", At(-50), true, true, 20);
        Engine_DisplacementGate.Note(Engine_DisplacementGate.Kind.FxMesh, system, "smoke", At(50), true, true, 20);
        // The merged box spans -50 to 51 across the frustum.
        AssertThat(Engine_DisplacementGate.SeenIn(planes, 20)).IsTrue();

        Engine_DisplacementGate.Reset();
        for (int i = 0; i < Engine_DisplacementGate.Capacity; i++)
        {
            AssertThat(Engine_DisplacementGate.Note(Engine_DisplacementGate.Kind.Effect, new object(), null, At(50), true, true, 30)).IsTrue();
        }
        AssertThat(Engine_DisplacementGate.Note(Engine_DisplacementGate.Kind.Effect, new object(), null, At(50), true, true, 30)).IsFalse();
        Engine_DisplacementGate.Reset();
    }

    /// <summary>
    /// A layer put to sleep for a box behind the camera wakes once the live camera turns to it:
    /// the test reads the camera as it is now, every frame, asleep or not.
    /// </summary>
    [TestCase]
    [RequireGodotRuntime]
    public void ASleepingLayerWakesWhenTheCameraTurnsToTheBox()
    {
        var tree = (SceneTree)Engine.GetMainLoop();
        var viewport = new SubViewport { Size = new Vector2I(160, 90), RenderTargetUpdateMode = SubViewport.UpdateMode.Disabled };
        var camera = new Camera3D { Fov = 60f, Near = 0.1f, Far = 500f };
        viewport.AddChild(camera);
        tree.Root.AddChild(viewport);
        try
        {
            Engine_DisplacementGate.Reset();
            // Looking down -Z; the haze 30 m behind, along +Z.
            camera.GlobalTransform = Transform3D.Identity;
            Engine_DisplacementGate.Note(Engine_DisplacementGate.Kind.Effect, new object(), "haze", new Aabb(new Vector3(-0.5f, -0.5f, 29.5f), Vector3.One), true, true, 40);
            AssertThat(Engine_DisplacementGate.SeenFrom(camera, 40)).IsFalse();

            // The next frames: the effect keeps waking it, the camera turns round.
            Engine_DisplacementGate.Note(Engine_DisplacementGate.Kind.Effect, new object(), "haze", new Aabb(new Vector3(-0.5f, -0.5f, 29.5f), Vector3.One), true, true, 41);
            camera.GlobalTransform = new Transform3D(new Basis(Vector3.Up, Mathf.Pi / 2f), Vector3.Zero);
            AssertThat(Engine_DisplacementGate.SeenFrom(camera, 41)).IsFalse();
            Engine_DisplacementGate.Note(Engine_DisplacementGate.Kind.Effect, new object(), "haze", new Aabb(new Vector3(-0.5f, -0.5f, 29.5f), Vector3.One), true, true, 42);
            camera.GlobalTransform = new Transform3D(new Basis(Vector3.Up, Mathf.Pi), Vector3.Zero);
            AssertThat(Engine_DisplacementGate.SeenFrom(camera, 42)).IsTrue();

            // And it sleeps again once the camera has turned away.
            Engine_DisplacementGate.Note(Engine_DisplacementGate.Kind.Effect, new object(), "haze", new Aabb(new Vector3(-0.5f, -0.5f, 29.5f), Vector3.One), true, true, 43);
            Engine_DisplacementGate.Note(Engine_DisplacementGate.Kind.Effect, new object(), "haze", new Aabb(new Vector3(-0.5f, -0.5f, 29.5f), Vector3.One), true, true, 44);
            camera.GlobalTransform = Transform3D.Identity;
            AssertThat(Engine_DisplacementGate.SeenFrom(camera, 44)).IsFalse();
        }
        finally
        {
            Engine_DisplacementGate.Reset();
            viewport.QueueFree();
        }
    }

    /// <summary>The gate is on by default on all platforms while the log remains opt-in.</summary>
    [TestCase]
    public void TheGateDefaultsOnAndLogDefaultsOff()
    {
        RuntimeCVarDefinition? gateRow = RuntimeCVarSet.All.SingleOrDefault(d => d.Name == Engine_DisplacementGate.Key);
        AssertThat(gateRow).OverrideFailureMessage(Engine_DisplacementGate.Key).IsNotNull();
        AssertThat(gateRow!.DefaultValue).OverrideFailureMessage(Engine_DisplacementGate.Key).IsEqual("true");
        RuntimeCVarDefinition? logRow = RuntimeCVarSet.All.SingleOrDefault(d => d.Name == Engine_DisplacementGate.LogKey);
        AssertThat(logRow).OverrideFailureMessage(Engine_DisplacementGate.LogKey).IsNotNull();
        AssertThat(logRow!.DefaultValue).OverrideFailureMessage(Engine_DisplacementGate.LogKey).IsEqual("false");
        AssertThat(SettingMetadata.HasExplicit(Engine_DisplacementGate.Key)).IsTrue();
        AssertThat(GraphicsPresets.Members.Contains(Engine_DisplacementGate.LogKey)).IsFalse();
        Engine_DisplacementGate.Force(null);
        AssertThat(Engine_DisplacementGate.Enabled).IsTrue();
        AssertThat(Engine_DisplacementGate.Logging).IsFalse();
    }

    /// <summary>The shared files call the gate where they woke the layer.</summary>
    [TestCase]
    public void TheHooksAreInPlace()
    {
        string fx = FileText("Godot/src/Engine/fx/FableFx.cs");
        AssertThat(fx.Split("Engine_DisplacementGate.WakeEffect(this, CachedGlobalTransform, _dispMesh)").Length - 1).IsEqual(2);
        AssertThat(RepoSourceHelper.ReadGodotPartials("src/Engine/fx", "Engine_FxSystem")).Contains("Engine_DisplacementGate.WakeMeshParticle(");
        string meshes = FileText("Godot/src/Engine/fx/Engine_DisplacementMeshes.cs");
        AssertThat(meshes).Contains("if (held.Skinned && Engine_DisplacementGate.TakesBody(held.Node, held.Mesh, held.Placed)) continue;\n                    if (held.Skinned) shownSkinned++;");
        AssertThat(meshes).Contains("Engine_DisplacementGate.HoldIfSeen();\n        Engine_FxDisplacement.SleepUnseen(SeenBy);");
        AssertThat(FileText("Godot/src/Engine/fx/Engine_ModernDrunk.cs")).Contains("Engine_DisplacementGate.WakeDrunk();");
        string session = FileText("Godot/src/game/GameSession.cs");
        AssertThat(session).Contains("Engine_DisplacementGate.WakeDrunk();");
        AssertThat(session).Contains("Engine_DisplacementMeshes.Pump();\n\t\t\t\t\tRefii.Fx.Engine_DisplacementGate.AfterPump();");
        AssertThat(RepoSourceHelper.ReadGodotPartials("src/game", "GameDebugServer")).Contains("[\"displacement\"] = Refii.Fx.Engine_DisplacementGate.Describe(");
    }

    /// <summary>When inactive (settings off), hooks short-circuit without touching Godot node state and the frame-end node stays inside process_total.</summary>
    [TestCase]
    public void InactiveGateSkipsPerFrameInteropAndKeepsFrameEndBeforeMarkFrameEnd()
    {
        Engine_DisplacementGate.Reset();
        Engine_DisplacementGate.Force(false);
        Engine_DisplacementRect.Force(false);
        try
        {
            AssertThat(Engine_DisplacementGate.TakesBody(null!, null!, Transform3D.Identity)).IsFalse();
            Engine_DisplacementGate.HoldIfSeen();
            Engine_DisplacementGate.NoteStatic(3);
            Engine_DisplacementGate.AfterPump();

            string gateSource = FileText("Godot/src/Engine/fx/Engine_DisplacementGate.cs");
            AssertThat(gateSource).Contains("private static bool Active => Enabled || Engine_DisplacementRect.Enabled || Logging;");
            AssertThat(gateSource).Contains("if (Active) EnsureFrameEnd();");
            AssertThat(gateSource).Contains("public override void _Ready() => ProcessPriority = int.MaxValue - 1;");
            AssertThat(gateSource).NotContains("System.Reflection");
            AssertThat(gateSource).NotContains("GetField(");
        }
        finally
        {
            Engine_DisplacementGate.Force(null);
            Engine_DisplacementRect.Force(null);
            Engine_DisplacementGate.Reset();
        }
    }
}
