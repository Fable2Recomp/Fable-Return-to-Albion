using System;
using System.Collections.Generic;
using System.Text.Json;
using GdUnit4;
using Godot;
using Refii.Core;
using Refii.Entities;
using Refii.Models;
using static GdUnit4.Assertions;

namespace Refii.Tests;

/// <summary>
/// The character levers: `android_fur_max_shells` (Engine_FurShells), `android_character_cull_back`
/// (Engine_CharacterCull), the `charcensus` body rule (Engine_CharacterCensus) and the shader
/// ceiling's `characters` category.
/// </summary>
[TestSuite]
public sealed class AndroidCharacterLeversTests
{
    private static string FileText(string repoPath, [System.Runtime.CompilerServices.CallerFilePath] string source = "") =>
        System.IO.File.ReadAllText(System.IO.Path.GetFullPath(System.IO.Path.Combine(System.IO.Path.GetDirectoryName(source)!, "../../..", repoPath))).Replace("\r\n", "\n");

    /// <summary>Unset is the title's rule; a cap below one shell pass is raised to one.</summary>
    [TestCase]
    public void FurCapIsOffUnlessSet()
    {
        AssertThat(Engine_FurShells.Wanted(new Dictionary<string, string>())).IsEqual(0);
        AssertThat(Engine_FurShells.Wanted(new Dictionary<string, string> { [Engine_FurShells.Key] = "8" })).IsEqual(8);
        AssertThat(Engine_FurShells.Wanted(new Dictionary<string, string> { [Engine_FurShells.Key] = "1" })).IsEqual(Engine_FurShells.MinLayers);
        AssertThat(Engine_FurShells.Wanted(new Dictionary<string, string> { [Engine_FurShells.Key] = "-3" })).IsEqual(0);
    }

    /// <summary>The cap only ever lowers the title's count, and never below one shell pass.</summary>
    [TestCase]
    public void FurCapOnlyLowers()
    {
        AssertThat(Engine_FurShells.Cap(16, 0)).IsEqual(16);
        AssertThat(Engine_FurShells.Cap(30, 0)).IsEqual(30);
        AssertThat(Engine_FurShells.Cap(16, 8)).IsEqual(8);
        AssertThat(Engine_FurShells.Cap(5, 8)).IsEqual(5);
        AssertThat(Engine_FurShells.Cap(16, 1)).IsEqual(Engine_FurShells.MinLayers);
    }

    /// <summary>Unset in test host, the title's count stands.</summary>
    [TestCase]
    public void TheDesktopKeepsTheTitlesFur()
    {
        AssertThat(Engine_FurShells.Current).IsEqual(0);
        AssertThat(Engine_FurShells.Cap(16)).IsEqual(16);
    }

    /// <summary>Off by default; only models with skinned parts.</summary>
    [TestCase]
    public void CullBackIsCharactersOnlyAndOffByDefault()
    {
        AssertThat(Engine_CharacterCull.Wanted(new Dictionary<string, string>())).IsFalse();
        AssertThat(Engine_CharacterCull.Wanted(new Dictionary<string, string> { [Engine_CharacterCull.Key] = "true" })).IsTrue();
        AssertThat(Engine_CharacterCull.Decide(true, 3)).IsTrue();
        AssertThat(Engine_CharacterCull.Decide(true, 0)).IsFalse();
        AssertThat(Engine_CharacterCull.Decide(false, 3)).IsFalse();
    }

    /// <summary>Only the render mode's word changes; a comment naming it and a culled shader are left alone.</summary>
    [TestCase]
    public void CullBackSwapsOnlyTheRenderModeWord()
    {
        const string twoSided = "shader_type spatial;\n// Both sides (cull_disabled).\nrender_mode blend_mix, depth_draw_never, cull_disabled;\n#include \"x.gdshaderinc\"\n";
        string culled = Engine_CharacterCull.CullBack(twoSided);
        AssertThat(culled).Contains("render_mode blend_mix, depth_draw_never, cull_back;");
        AssertThat(culled).Contains("// Both sides (cull_disabled).");
        AssertThat(Engine_CharacterCull.IsTwoSided(twoSided)).IsTrue();
        AssertThat(Engine_CharacterCull.IsTwoSided(culled)).IsFalse();

        const string oneSided = "shader_type spatial;\nrender_mode blend_mix, depth_draw_opaque, cull_back;\n";
        AssertThat(Engine_CharacterCull.CullBack(oneSided)).IsEqual(oneSided);
    }

    /// <summary>The specialisation composes the swap only for a build carrying the marker.</summary>
    [TestCase]
    public void SpecialisationComposesTheCullOnlyWithItsMarker()
    {
        const string wrapper = "shader_type spatial;\nrender_mode blend_mix, depth_draw_opaque, cull_disabled;\n#include \"res://src/Engine/material/standard_material_body.gdshaderinc\"\n";
        string marked = Engine_ShaderSpecialisation.Compose(wrapper, new[] { Engine_CharacterCull.Define }, false);
        AssertThat(marked).Contains("cull_back;");
        AssertThat(marked).Contains("#define " + Engine_CharacterCull.Define);
        AssertThat(Engine_CharacterCull.IsTwoSided(marked)).IsFalse();

        string plain = Engine_ShaderSpecialisation.Compose(wrapper, new[] { "FABLE_SPEC_NO_NORMAL_MAP" }, false);
        AssertThat(Engine_CharacterCull.IsTwoSided(plain)).IsTrue();
    }

    /// <summary>With defaults nothing culls and the shared material keys are as they were.</summary>
    [TestCase]
    public void TheDesktopKeepsBothSides()
    {
        AssertThat(Engine_CharacterCull.On).IsFalse();
        AssertThat(Engine_CharacterCull.For(new MdlInfo { SkinnedCount = 2 })).IsFalse();
        AssertThat(Engine_TranslucentPass.KeyPart(new MdlInfo { SkinnedCount = 2 })).IsEqual(string.Empty);
    }

    /// <summary>A character's body is a mesh on a rig of at least twelve binds; a rigged door is not.</summary>
    [TestCase]
    [RequireGodotRuntime]
    public void CharacterBodiesAreMeshesOnFullRigs()
    {
        var rig = new Skin();
        for (int i = 0; i < Engine_CharacterCensus.CharacterBones; i++)
        {
            rig.AddBind(i, Transform3D.Identity);
        }

        var door = new Skin();
        door.AddBind(0, Transform3D.Identity);
        var body = new MeshInstance3D { Skin = rig };
        var hinge = new MeshInstance3D { Skin = door };
        var plain = new MeshInstance3D();
        var other = new Node3D();
        try
        {
            AssertThat(Engine_CharacterCensus.IsCharacterBody(body)).IsTrue();
            AssertThat(Engine_CharacterCensus.IsCharacterBody(hinge)).IsFalse();
            AssertThat(Engine_CharacterCensus.IsCharacterBody(plain)).IsFalse();
            AssertThat(Engine_CharacterCensus.IsCharacterBody(other)).IsFalse();
        }
        finally
        {
            body.Free();
            hinge.Free();
            plain.Free();
            other.Free();
        }
    }

    /// <summary>The census's distance bands: 0-5, 5-15, 15-30, 30-60 and past 60 m.</summary>
    [TestCase]
    public void DistanceBands()
    {
        AssertThat(Engine_CharacterCensus.BandOf(0f)).IsEqual(0);
        AssertThat(Engine_CharacterCensus.BandOf(4.9f)).IsEqual(0);
        AssertThat(Engine_CharacterCensus.BandOf(5f)).IsEqual(1);
        AssertThat(Engine_CharacterCensus.BandOf(29f)).IsEqual(2);
        AssertThat(Engine_CharacterCensus.BandOf(45f)).IsEqual(3);
        AssertThat(Engine_CharacterCensus.BandOf(500f)).IsEqual(4);
    }

    private static Engine_ShaderCeiling.Request Ceiling(string json)
    {
        using JsonDocument document = JsonDocument.Parse(json);
        return Engine_ShaderCeiling.Parse(document.RootElement)!.Value;
    }

    /// <summary>Unnamed, the characters take the entities' mode, so an entities request means what it did before the split.</summary>
    [TestCase]
    public void CeilingCharactersFollowTheEntitiesUnlessNamed()
    {
        int entities = (int)Engine_ShaderCeiling.Category.Entities;
        int characters = (int)Engine_ShaderCeiling.Category.Characters;

        Engine_ShaderCeiling.Request all = Ceiling("{\"shaderCeiling\":{\"entities\":\"hide\"}}");
        AssertThat(all.Modes[characters] == Engine_ShaderCeiling.Mode.Hide).IsTrue();

        Engine_ShaderCeiling.Request only = Ceiling("{\"shaderCeiling\":{\"characters\":\"hide\"}}");
        AssertThat(only.Modes[characters] == Engine_ShaderCeiling.Mode.Hide).IsTrue();
        AssertThat(only.Modes[entities] == Engine_ShaderCeiling.Mode.Off).IsTrue();

        Engine_ShaderCeiling.Request rest = Ceiling("{\"shaderCeiling\":{\"entities\":\"flat\",\"characters\":\"off\"}}");
        AssertThat(rest.Modes[entities] == Engine_ShaderCeiling.Mode.Flat).IsTrue();
        AssertThat(rest.Modes[characters] == Engine_ShaderCeiling.Mode.Off).IsTrue();

        Engine_ShaderCeiling.Request words = Ceiling("{\"shaderCeiling\":{\"entities\":\"+shadows_disabled\"}}");
        AssertThat(string.Join(",", words.Words[characters]!)).IsEqual("shadows_disabled");

        Engine_ShaderCeiling.Request hidden = Ceiling("{\"shaderCeiling\":\"hide\"}");
        AssertThat(hidden.Modes[characters] == Engine_ShaderCeiling.Mode.Hide).IsTrue();
        AssertThat(hidden.Modes[(int)Engine_ShaderCeiling.Category.Attachments] == Engine_ShaderCeiling.Mode.Hide).IsTrue();
    }

    /// <summary>The census counts by the shader ceiling's own body rule, which lives in the shared debug server.</summary>
    [TestCase]
    [RequireGodotRuntime]
    public void TheCensusAndTheCeilingShareOneBodyRule()
    {
        AssertThat(Engine_CharacterCensus.CharacterBones).IsEqual(Refii.Game.GameDebugServer.CharacterBones);
        var full = new Skin();
        for (int i = 0; i < Refii.Game.GameDebugServer.CharacterBones; i++)
        {
            full.AddBind(i, Transform3D.Identity);
        }
        var nearly = new Skin();
        for (int i = 0; i < Refii.Game.GameDebugServer.CharacterBones - 1; i++)
        {
            nearly.AddBind(i, Transform3D.Identity);
        }
        var body = new MeshInstance3D { Skin = full };
        var prop = new MeshInstance3D { Skin = nearly };
        try
        {
            AssertThat(Refii.Game.GameDebugServer.IsCharacterBody(body)).IsTrue();
            AssertThat(Refii.Game.GameDebugServer.IsCharacterBody(prop)).IsFalse();
            AssertThat(Engine_CharacterCensus.IsCharacterBody(body)).IsTrue();
            AssertThat(Engine_CharacterCensus.IsCharacterBody(prop)).IsFalse();
        }
        finally
        {
            body.Free();
            prop.Free();
        }
        string ceiling = FileText("Godot/src/game/GameDebugServer.ShaderCeiling.cs");
        AssertThat(ceiling).NotContains("AndroidRuntime");
        AssertThat(ceiling).Contains("new(CeilingRoots, IsTreeProp, IsCharacterBody, CeilingSwitch)");
    }

    /// <summary>When no body is tracked, a mesh swap does no override work, has no platform guard, and retires on region release.</summary>
    [TestCase]
    public void TheDesktopMeshSwapDoesNothing()
    {
        string levers = FileText("Godot/src/Engine/entities/Engine_CharacterLevers.cs");
        AssertThat(levers).Contains("if (Bodies.Count == 0 || !ById.TryGetValue(node.GetInstanceId(), out Body? body))");
        AssertThat(levers).NotContains("IsAndroid");
        AssertThat(levers).Contains("public static void Forget()");
        AssertThat(FileText("Godot/src/Engine/core/Engine_LevelCaches.cs")).Contains("Engine_CharacterLevers.Forget();");
    }
}
