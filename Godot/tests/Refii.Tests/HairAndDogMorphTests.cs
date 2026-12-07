using System;
using System.Buffers.Binary;
using GdUnit4;
using Godot;
using Refii.Game;
using Refii.Hero;
using Refii.Models;
using Refii.Textures;
using static GdUnit4.Assertions;

namespace Refii.Tests;

/// <summary>Regression tests for Hero hair alignment/dye compositing and Dog fur-composite propagation (#135).</summary>
[TestSuite]
public sealed class HairAndDogMorphTests
{
    [TestCase]
    public void EffectiveLayerModeMapsMode1OnlyWhenIgnoringLayerAlpha()
    {
        AssertThat(Engine_HeroTextureMorph.EffectiveLayerMode(1, ignoreLayerAlpha: true)).IsEqual(3);
        AssertThat(Engine_HeroTextureMorph.EffectiveLayerMode(1, ignoreLayerAlpha: false)).IsEqual(1);
        AssertThat(Engine_HeroTextureMorph.EffectiveLayerMode(0, ignoreLayerAlpha: true)).IsEqual(0);
        AssertThat(Engine_HeroTextureMorph.EffectiveLayerMode(2, ignoreLayerAlpha: true)).IsEqual(2);
    }

    [TestCase]
    public void BlendWithFlatWeightIgnoresLayerAlphaAndPreservesBaseCutoutAlphaAcrossSimdAndScalarTail()
    {
        // 5 pixels: first 4 hit SIMD path, 5th hits scalar tail.
        const int pixels = 5;
        byte[] outputMode1 = new byte[pixels * 4];
        byte[] outputMode3 = new byte[pixels * 4];
        byte[] layer = new byte[pixels * 4];

        for (int p = 0; p < pixels; p++)
        {
            int o = p * 4;
            outputMode1[o] = outputMode3[o] = 20;
            outputMode1[o + 1] = outputMode3[o + 1] = 20;
            outputMode1[o + 2] = outputMode3[o + 2] = 20;
            outputMode1[o + 3] = outputMode3[o + 3] = 64; // base hair strand alpha

            layer[o] = 220;
            layer[o + 1] = 200;
            layer[o + 2] = 100;
            layer[o + 3] = 32; // low alpha in morph layer
        }

        Engine_HeroTextureKernels.Blend(
            outputMode1, layer, layer, pixels,
            Engine_HeroTextureMorph.EffectiveLayerMode(1, ignoreLayerAlpha: false),
            weight: 1.0f);

        Engine_HeroTextureKernels.Blend(
            outputMode3, layer, layer, pixels,
            Engine_HeroTextureMorph.EffectiveLayerMode(1, ignoreLayerAlpha: true),
            weight: 1.0f);

        for (int p = 0; p < pixels; p++)
        {
            int o = p * 4;
            // Normal skin mode multiplies by layer.a (32/255 ~= 0.125): 20 * 0.875 + 220 * 0.125 ~= 45.
            AssertThat(outputMode1[o]).IsLess((byte)60);
            AssertThat(outputMode1[o + 3]).IsEqual((byte)64);

            // Hair mode (TexHeader.Flags & 0x20) uses flat weight 1.0: takes morph RGB directly while preserving base alpha 64.
            AssertThat(outputMode3[o]).IsEqual((byte)220);
            AssertThat(outputMode3[o + 1]).IsEqual((byte)200);
            AssertThat(outputMode3[o + 2]).IsEqual((byte)100);
            AssertThat(outputMode3[o + 3]).IsEqual((byte)64);
        }
    }

    [TestCase]
    public void TexHeaderDetectsIgnoreLayerAlphaBitOnHairVsSkin()
    {
        static byte[] MakeFable2Header(int flags)
        {
            var data = new byte[TexHeader.Size];
            BinaryPrimitives.WriteInt32BigEndian(data.AsSpan(0x00, 4), -2);
            BinaryPrimitives.WriteInt32BigEndian(data.AsSpan(0x0C, 4), flags);
            BinaryPrimitives.WriteInt32BigEndian(data.AsSpan(0x10, 4), 256);
            BinaryPrimitives.WriteInt32BigEndian(data.AsSpan(0x14, 4), 256);
            BinaryPrimitives.WriteInt32BigEndian(data.AsSpan(0x18, 4), (int)TexPixelFormat.Dxt5);
            BinaryPrimitives.WriteInt32BigEndian(data.AsSpan(0x1C, 4), 1);
            return data;
        }

        AssertThat(TexHeader.TryParse(MakeFable2Header(0xF0), out TexHeader hair, out _)).IsTrue();
        AssertThat((hair.Flags & 0x20) != 0).IsTrue();

        AssertThat(TexHeader.TryParse(MakeFable2Header(0x10), out TexHeader skin, out _)).IsTrue();
        AssertThat((skin.Flags & 0x20) != 0).IsFalse();
    }

    [TestCase]
    public void SliceShiftedSourceMapShiftsNonNegativeIndicesAndPreservesNegativeSentinels()
    {
        int[] src = { 0, -1, 4, 7 };
        int[]? shifted = Engine_MdlComposite.SliceShiftedSourceMap(src, offset: 1, count: 3, vertexBase: 100);
        AssertThat(shifted).IsNotNull();
        AssertThat(shifted!).IsEqual(new[] { -1, 104, 107 });
    }

    [TestCase]
    public void DynamicEntityRecordAwaitingCompositeFlagIsIndependent()
    {
        var rec = new DynamicEntityRecord();
        rec.SetFlag(EntityStateFlags.Drawable, true);
        rec.SetFlag(EntityStateFlags.AwaitingComposite, true);
        AssertThat(rec.HasFlag(EntityStateFlags.Drawable)).IsTrue();
        AssertThat(rec.HasFlag(EntityStateFlags.AwaitingComposite)).IsTrue();

        rec.SetFlag(EntityStateFlags.AwaitingComposite, false);
        AssertThat(rec.HasFlag(EntityStateFlags.Drawable)).IsTrue();
        AssertThat(rec.HasFlag(EntityStateFlags.AwaitingComposite)).IsFalse();
    }

    [TestCase, RequireGodotRuntime]
    public void SetOnAllPassesUpdatesModernRootAndTranslucentNextPass()
    {
        var shader = new Shader
        {
            Code = """
                shader_type spatial;
                uniform sampler2D albedo_tex : source_color;
                uniform sampler2D orm_tex;
                uniform bool has_height = false;
                void fragment() { ALBEDO = texture(albedo_tex, UV).rgb + texture(orm_tex, UV).rgb * (has_height ? 1.0 : 0.0); }
                """
        };
        var basePass = new ShaderMaterial { Shader = shader };
        var translucentPass = new ShaderMaterial { Shader = shader };
        basePass.NextPass = translucentPass;

        var copy = Engine_MaterialCopy.Shallow(basePass);
        AssertThat(copy.NextPass).IsNotNull();
        AssertThat(ReferenceEquals(copy.NextPass, translucentPass)).IsFalse();

        using var img = Image.CreateEmpty(4, 4, false, Image.Format.Rgba8);
        var tex = ImageTexture.CreateFromImage(img);
        var ormTex = ImageTexture.CreateFromImage(img);

        Engine_HeroTextureMorph.SetOnAllPasses(copy, "albedo_tex", tex);
        Engine_HeroTextureMorph.SetOnAllPasses(copy, "orm_tex", ormTex);
        Engine_HeroTextureMorph.SetOnAllPasses(copy, "has_height", true);

        AssertThat(copy.GetShaderParameter("albedo_tex").As<Texture2D>()).IsSame(tex);
        AssertThat(((ShaderMaterial)copy.NextPass).GetShaderParameter("albedo_tex").As<Texture2D>()).IsSame(tex);
        AssertThat(((ShaderMaterial)copy.NextPass).GetShaderParameter("orm_tex").As<Texture2D>()).IsSame(ormTex);
        AssertThat(((ShaderMaterial)copy.NextPass).GetShaderParameter("has_height").AsBool()).IsTrue();
        AssertThat(translucentPass.GetShaderParameter("albedo_tex").VariantType).IsEqual(Variant.Type.Nil);
    }

    [TestCase]
    public void DogEvilWeightReconstructionMatchesPureMoralityAcrossAllQuadrants()
    {
        static float ReconstructDogEvilWeight(float m, float p)
        {
            var stats = new HeroMorphStats { Age = 25f, Morality = m, Purity = p };
            float w12 = Engine_HeroMorphState.Weight(stats, 12u);
            float w14 = Engine_HeroMorphState.Weight(stats, 14u);
            if (w12 > 0.0f) return w12;
            if (w14 > 0.0f) return Math.Clamp((p + w14 - 0.5f) * 2.0f, 0.0f, 1.0f);
            return 0.0f;
        }

        float[] samples = { 0.0f, 0.2f, 0.25f, 0.49f, 0.5f, 0.51f, 0.75f, 1.0f };
        foreach (float m in samples)
        {
            foreach (float p in samples)
            {
                var stats = new HeroMorphStats { Age = 25f, Morality = m, Purity = p };
                float expectedGood = m > 0.5f ? (m - 0.5f) * 2.0f : 0.0f;
                float expectedEvil = m < 0.5f ? (0.5f - m) * 2.0f : 0.0f;

                AssertThat(Math.Abs(Engine_HeroMorphState.Weight(stats, 9u) - expectedGood))
                    .IsLess(1e-5f);
                AssertThat(Math.Abs(ReconstructDogEvilWeight(m, p) - expectedEvil))
                    .IsLess(1e-5f);
            }
        }
    }

    [TestCase, RequireGodotRuntime]
    public void HuskyStyleEyeFirstThenFurredBodyPreservesFurOnSurfaceOne()
    {
        // DLC_Husky_Dog.mdl orders eye (surface 0, no fur) before furred body (surface 1).
        int eyeVertCount = 3;
        int bodyVertCount = 3;
        var st = new SurfaceTool();

        // Surface 0: Eye (sourceMap = [-1, -1, -1])
        int[] eyeSourceMap = { -1, -1, -1 };
        // Surface 1: Furred body (sourceMap = [0, 1, 2])
        int[] bodySourceMap = { 0, 1, 2 };
        int[]? eyeSlice = Engine_MdlComposite.SliceShiftedSourceMap(eyeSourceMap, 0, eyeVertCount, vertexBase: 0);
        int[]? bodySlice = Engine_MdlComposite.SliceShiftedSourceMap(bodySourceMap, 0, bodyVertCount, vertexBase: 100);
        AssertThat(eyeSlice).IsEqual(new[] { -1, -1, -1 });
        AssertThat(bodySlice).IsEqual(new[] { 100, 101, 102 });

        var composite = new ArrayMesh();
        var eyeArrays = new Godot.Collections.Array();
        eyeArrays.Resize((int)Mesh.ArrayType.Max);
        eyeArrays[(int)Mesh.ArrayType.Vertex] = new[] { Vector3.Zero, Vector3.Right, Vector3.Up };
        eyeArrays[(int)Mesh.ArrayType.Normal] = new[] { Vector3.Back, Vector3.Back, Vector3.Back };
        eyeArrays[(int)Mesh.ArrayType.TexUV] = new[] { Vector2.Zero, Vector2.Right, Vector2.Down };
        eyeArrays[(int)Mesh.ArrayType.Index] = new[] { 0, 1, 2 };
        composite.AddSurfaceFromArrays(Mesh.PrimitiveType.Triangles, eyeArrays);
        composite.SurfaceSetMaterial(0, new ShaderMaterial());

        var bodyArrays = new Godot.Collections.Array();
        bodyArrays.Resize((int)Mesh.ArrayType.Max);
        bodyArrays[(int)Mesh.ArrayType.Vertex] = new[] { Vector3.Zero, Vector3.Right, Vector3.Forward };
        bodyArrays[(int)Mesh.ArrayType.Normal] = new[] { Vector3.Up, Vector3.Up, Vector3.Up };
        bodyArrays[(int)Mesh.ArrayType.TexUV] = new[] { Vector2.Zero, Vector2.Right, Vector2.Down };
        bodyArrays[(int)Mesh.ArrayType.Index] = new[] { 0, 1, 2 };
        composite.AddSurfaceFromArrays(Mesh.PrimitiveType.Triangles, bodyArrays);
        var bodyMat = new ShaderMaterial();
        bodyMat.SetMeta("classic", true);
        composite.SurfaceSetMaterial(1, bodyMat);

        int[] combinedMap = new int[eyeVertCount + bodyVertCount];
        Array.Copy(eyeSlice!, 0, combinedMap, 0, eyeVertCount);
        Array.Copy(bodySlice!, 0, combinedMap, eyeVertCount, bodyVertCount);
        composite.SetMeta(Engine_MdlMesh.SourceVertexMapMeta, combinedMap);

        var furValues = new float[17];
        furValues[8] = 0.02f;
        furValues[9] = 0.5f;
        furValues[16] = 4f;
        var furBlock = new Godot.Collections.Dictionary
        {
            ["base"] = 100,
            ["count"] = 3,
            ["fur"] = furValues,
            ["colour"] = new[] { Colors.White, Colors.White, Colors.White },
            ["lanes"] = new float[3 * 4],
        };
        composite.SetMeta(Engine_MdlMesh.FurMeta, new Godot.Collections.Array { furBlock });

        ArrayMesh? shells = Engine_ClassicFur.Shells(composite);
        AssertThat(shells).IsNotNull();
        AssertThat(shells!.HasMeta(Engine_ClassicFur.SourceSurfacesMeta)).IsTrue();
        int[] usedSurfaces = shells.GetMeta(Engine_ClassicFur.SourceSurfacesMeta).AsInt32Array();
        AssertThat(usedSurfaces).IsEqual(new[] { 1 });
        st.Free();
    }

    [TestCase]
    public void GuestHooksCoverMurgosMirrorDogAndMoralityInvalidation()
    {
        string morphHooks = RepoSourceHelper.ReadRepoFile("Fable2/src/hooks/src/character_morph_hooks.cpp");
        AssertThat(morphHooks.Contains("RefiiCoopPlayerDog", StringComparison.Ordinal)).IsTrue();
        AssertThat(morphHooks.Contains("LookOfDog", StringComparison.Ordinal)).IsTrue();
        AssertThat(morphHooks.Contains("DogEvilWeight", StringComparison.Ordinal)).IsTrue();
        AssertThat(morphHooks.Contains("type == 9u || type == 12u", StringComparison.Ordinal)).IsTrue();

        string modEvents = RepoSourceHelper.ReadRepoFile("Fable2/src/vfs/src/hooks/mod_events.cpp");
        AssertThat(modEvents.Contains("ShouldFlushDogMorality", StringComparison.Ordinal)).IsTrue();
        AssertThat(modEvents.Contains("kUpdateTextureMorphs", StringComparison.Ordinal)).IsTrue();
        AssertThat(modEvents.Contains("0x825B60F8u", StringComparison.Ordinal)).IsTrue();

        string modApi = RepoSourceHelper.ReadRepoFile("Fable2/src/vfs/src/hooks/mod_api.cpp");
        AssertThat(modApi.Contains("FlushHeroAppearance", StringComparison.Ordinal)).IsTrue();
        AssertThat(modApi.Contains("rex_CECStats_FlushAppearance", StringComparison.Ordinal)).IsTrue();
    }
}
