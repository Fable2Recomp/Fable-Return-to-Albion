using System;
using System.Collections.Generic;
using Godot;
using Refii.Core;

namespace Refii.Level;

/// <summary>
/// <c>lite_fog</c> extinction lookup table (<c>FABLE_LITE_FOG_TABLE</c>): builds and updates the 1D
/// <c>atmos_extinction</c> texture whenever atmosphere or level fog parameters change, and ensures
/// <c>atmos_extinction</c> always binds a valid 1x1 white <see cref="ImageTexture"/> at startup so
/// D3D12 never samples a null SRV.
/// </summary>
/// <remarks>
/// Lean atmosphere evaluation (<c>fable_atmosphere.gdshaderinc</c>) and exact closed-form normal-map
/// darkening (<c>fable_lean_darken</c> in <c>fable_lighting.gdshaderinc</c>) are always on for both
/// Full and Lite builds. Setting <c>lite_fog = "table"</c> under the Modern lighting model switches
/// transmittance lookup to <c>atmos_extinction</c> instead of evaluating <c>pow</c> and <c>exp</c>
/// per pixel; under the Fable model it falls back to exact lean evaluation.
/// </remarks>
public static class Engine_AtmosphereExtinctionLut
{
    /// <summary>The fog's refii.toml setting.</summary>
    public const string FogKey = "lite_fog";

    /// <summary>The define of <c>lite_fog = "table"</c>.</summary>
    public const string FogTableDefine = "FABLE_LITE_FOG_TABLE";

    /// <summary>The table's global (declared in project.godot), set once and then updated in place.</summary>
    public const string TableGlobal = "atmos_extinction";

    /// <summary>The fog curve's knot, the guest's LUT step (Engine_NearFogKnots.Spacing).</summary>
    public const float Knot = 7.8125f;

    /// <summary>Texels per knot: FABLE_FOG_TABLE_PER_KNOT in the include.</summary>
    public const int PerKnot = 4;

    /// <summary>The table's width: 256 knots (Engine_SkyAtmosphere.MaxFogDistance) at <see cref="PerKnot"/>, and the end texel. FABLE_FOG_TABLE_TEXELS.</summary>
    public const int TableTexels = (256 * PerKnot) + 1;

    /// <summary>How far the volumetric cancel reaches (fable_atmosphere's 128 m froxel range).</summary>
    public const float VolumetricRange = 128.0f;

    /// <summary>The values of <see cref="FogKey"/> (preserved for refii.toml &amp; preset compatibility).</summary>
    public enum FogPath
    {
        Full,
        Lean,
        Table,
    }

    /// <summary>The key's value; anything unknown is <see cref="FogPath.Full"/>. Pure.</summary>
    public static FogPath ParseFog(string value) => value.Trim().Trim('"').ToLowerInvariant() switch
    {
        "lean" => FogPath.Lean,
        "table" => FogPath.Table,
        _ => FogPath.Full,
    };

    /// <summary>The key's default, lean.</summary>
    public const string FogDefault = "lean";

    /// <summary>The fog path the values ask for; unset is lean. Pure.</summary>
    public static FogPath FogWanted(IReadOnlyDictionary<string, string> values) =>
        ParseFog(Engine_RefiiConfig.String(values, FogKey, FogDefault));

    /// <summary>
    /// The fog path a process under the given lighting model draws for <paramref name="wanted"/>: the
    /// table only under the modern model; under the fable model a process asking for table draws lean. Pure.
    /// </summary>
    public static FogPath FogFor(FogPath wanted, bool modernModel) =>
        wanted == FogPath.Table && !modernModel ? ParseFog(FogDefault) : wanted;

    /// <summary>The defines a build takes for <paramref name="fog"/> (empty unless <see cref="FogPath.Table"/>). Pure.</summary>
    public static string[] DefinesFor(FogPath fog) =>
        fog == FogPath.Table ? new[] { FogTableDefine } : Array.Empty<string>();

    private static readonly Lazy<FogPath> Chosen = new(() =>
    {
        if (Engine_AppRoot.IsTestHost)
        {
            return FogPath.Full;
        }

        try
        {
            IReadOnlyDictionary<string, string> values = Engine_RefiiConfig.Read(out _);
            return FogFor(FogWanted(values), Refii.Lighting.Engine_LightingFrame.ModernModel);
        }
        catch (Exception)
        {
            return FogPath.Full;
        }
    }, System.Threading.LazyThreadSafetyMode.ExecutionAndPublication);

    /// <summary>This process's fog path (read once, under this process's lighting model).</summary>
    public static FogPath FogOn => Chosen.Value;

    /// <summary>This process's defines, for Engine_ShaderVariant's process-wide list.</summary>
    public static string[] Defines() => DefinesFor(FogOn);

    /// <summary>The atmosphere's inputs to the table, as fable_atmosphere's globals carry them.</summary>
    public readonly record struct FogInputs(
        bool HasFog, Vector3 Beta, float DepthAtFar, float RecipFar, float Exponent, float MaxDistance, float Start,
        bool NearReady, Vector3 Knot0, Vector3 Knot1, Vector3 Knot2, Vector3 Knot3, Vector3 Knot4,
        float FogScale, float VolumetricDensity)
    {
        /// <summary>Knot <paramref name="index"/> (0..4); the shader's fable_atmosphere_near_knot.</summary>
        public Vector3 KnotAt(int index) => index switch
        {
            0 => Knot0, 1 => Knot1, 2 => Knot2, 3 => Knot3, _ => Knot4,
        };
    }

    /// <summary>
    /// The table: texel j holds the transmittance before the volumetric cancel's clamp at
    /// dl = j * Knot / PerKnot past FoggingStart. RGBA32F, alpha 1. Pure.
    /// </summary>
    public static float[] FogTable(in FogInputs fog)
    {
        var rgba = new float[TableTexels * 4];
        FogTableInto(fog, rgba);
        return rgba;
    }

    /// <summary>
    /// Fills <paramref name="rgba"/> with the transmittance table (<c>TableTexels * 4</c> floats)
    /// without allocating a new array.
    /// </summary>
    public static void FogTableInto(in FogInputs fog, float[] rgba)
    {
        const float step = Knot / PerKnot;
        bool rescale = MathF.Abs(fog.FogScale - 1.0f) > 1e-4f;
        for (int j = 0; j < TableTexels; j++)
        {
            float dl = j * step;
            Vector3 raw;
            if (dl < Knot * 4.0f && fog.NearReady)
            {
                int index = (int)MathF.Floor(dl / Knot);
                float below = index * Knot;
                raw = fog.KnotAt(index).Lerp(fog.KnotAt(index + 1), (dl - below) / Knot);
                if (rescale)
                {
                    raw = new Vector3(
                        MathF.Pow(MathF.Max(raw.X, 1e-6f), fog.FogScale),
                        MathF.Pow(MathF.Max(raw.Y, 1e-6f), fog.FogScale),
                        MathF.Pow(MathF.Max(raw.Z, 1e-6f), fog.FogScale));
                }
            }
            else
            {
                float t = MathF.Min(dl, fog.MaxDistance) * fog.RecipFar;
                float depth = fog.DepthAtFar * MathF.Pow(MathF.Max(t, 0.0f), fog.Exponent) * fog.FogScale;
                raw = new Vector3(MathF.Exp(-fog.Beta.X * depth), MathF.Exp(-fog.Beta.Y * depth), MathF.Exp(-fog.Beta.Z * depth));
            }

            if (fog.VolumetricDensity > 0.0f)
            {
                float radial = dl + (0.5f * Knot) + fog.Start;
                raw *= MathF.Exp(fog.VolumetricDensity * Math.Clamp(radial, 0.0f, VolumetricRange));
            }

            rgba[(j * 4) + 0] = raw.X;
            rgba[(j * 4) + 1] = raw.Y;
            rgba[(j * 4) + 2] = raw.Z;
            rgba[(j * 4) + 3] = 1.0f;
        }
    }

    private static readonly object Gate = new();
    private static FogInputs _inputs = new(false, Vector3.Zero, 0f, 0f, 1f, 2000f, 0f, false,
        Vector3.One, Vector3.One, Vector3.One, Vector3.One, Vector3.One, 1.0f, 0.0f);
    private static FogInputs? _built;
    private static float[]? _rgbaScratch;
    private static byte[]? _bytes;
    private static ImageTexture? _texture;

    /// <summary>The atmosphere's hook (<c>Engine_SkyEnvironment.ApplyAtmosphereGlobals</c>). No-op unless <see cref="FogPath.Table"/>.</summary>
    internal static void Atmosphere(bool hasFog, Vector3 beta, Vector3 curve, Vector4 range, NearFogSnapshot near)
    {
        if (FogOn != FogPath.Table)
        {
            return;
        }

        lock (Gate)
        {
            NearFogRgb k0 = near.At(0), k1 = near.At(1), k2 = near.At(2), k3 = near.At(3), k4 = near.At(4);
            _inputs = _inputs with
            {
                HasFog = hasFog, Beta = beta, DepthAtFar = curve.X, RecipFar = curve.Y, Exponent = curve.Z,
                MaxDistance = range.Y, Start = range.X, NearReady = near.Ready,
                Knot0 = new(k0.Red, k0.Green, k0.Blue), Knot1 = new(k1.Red, k1.Green, k1.Blue),
                Knot2 = new(k2.Red, k2.Green, k2.Blue), Knot3 = new(k3.Red, k3.Green, k3.Blue),
                Knot4 = new(k4.Red, k4.Green, k4.Blue),
            };
            Rebuild();
        }
    }

    /// <summary>The lighting's hook (<c>Engine_LevelLighting</c>). No-op unless <see cref="FogPath.Table"/>.</summary>
    public static void LevelFog(float fogScale, float volumetricDensity)
    {
        if (FogOn != FogPath.Table)
        {
            return;
        }

        lock (Gate)
        {
            _inputs = _inputs with { FogScale = MathF.Max(fogScale, 0.0f), VolumetricDensity = volumetricDensity };
            Rebuild();
        }
    }

    /// <summary>
    /// Ensures <see cref="TableGlobal"/> is bound to a valid 1x1 white <see cref="ImageTexture"/>
    /// before any shader referencing <c>atmos_extinction</c> draws, preventing a D3D12 null SRV.
    /// </summary>
    public static void EnsureDefaultTexture()
    {
        if (Engine_AppRoot.IsTestHost)
        {
            return;
        }

        lock (Gate)
        {
            if (_texture is not null)
            {
                return;
            }

            byte[] white = BitConverter.GetBytes(1.0f);
            byte[] rgba = new byte[16];
            Buffer.BlockCopy(white, 0, rgba, 0, 4);
            Buffer.BlockCopy(white, 0, rgba, 4, 4);
            Buffer.BlockCopy(white, 0, rgba, 8, 4);
            Buffer.BlockCopy(white, 0, rgba, 12, 4);
            Image initial = Image.CreateFromData(1, 1, false, Image.Format.Rgbaf, rgba);
            _texture = Refii.Textures.Engine_TextureUpload.CreateTexture(initial);
            Refii.Textures.Engine_TextureUpload.RetireTransientImage(initial);
            RenderingServer.GlobalShaderParameterSet(TableGlobal, _texture);
        }
    }

    private static void Rebuild()
    {
        if (!_inputs.HasFog || _built == _inputs)
        {
            return;
        }

        _built = _inputs;
        _rgbaScratch ??= new float[TableTexels * 4];
        FogTableInto(_inputs, _rgbaScratch);
        _bytes ??= new byte[_rgbaScratch.Length * sizeof(float)];
        Buffer.BlockCopy(_rgbaScratch, 0, _bytes, 0, _bytes.Length);
        if (_texture is null || _texture.GetWidth() != TableTexels)
        {
            Image initial = Image.CreateFromData(TableTexels, 1, false, Image.Format.Rgbaf, _bytes);
            _texture = Refii.Textures.Engine_TextureUpload.CreateTexture(initial);
            Refii.Textures.Engine_TextureUpload.RetireTransientImage(initial);
            RenderingServer.GlobalShaderParameterSet(TableGlobal, _texture);
        }
        else
        {
            Refii.Textures.Engine_TextureUpload.UpdateFromData(
                _texture, TableTexels, 1, false, Image.Format.Rgbaf, _bytes);
        }
    }
}
