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
}
