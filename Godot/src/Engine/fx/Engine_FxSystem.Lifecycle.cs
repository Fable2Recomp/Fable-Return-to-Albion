using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Godot;

namespace Refii.Fx;

public sealed partial class Engine_FxSystem
{

    /// <summary>
    /// Returns whether an active particle should expire on this step, ensuring infinite-loop
    /// (<c>LoopCount == -1</c>) emitters drain cleanly once <paramref name="emitting"/> turns false.
    /// </summary>
    public static bool ShouldParticleExpire(
        bool emitting,
        int loopCount,
        bool useLife,
        float emitterLifetimeFrames,
        float particleAge,
        float particleLife,
        float loopEndFrames,
        int loopIter)
    {
        if (loopCount != -1)
        {
            return particleAge >= particleLife;
        }

        bool lifeExpired = useLife && emitterLifetimeFrames <= (loopIter + 1) * particleAge;
        if (emitting)
        {
            return lifeExpired;
        }

        float drainEnd = particleLife > 0f
            ? particleLife
            : (loopEndFrames > 0f
                ? loopEndFrames
                : (useLife && emitterLifetimeFrames > 0f ? emitterLifetimeFrames : 1f));
        return particleAge >= drainEnd || lifeExpired;
    }

    /// <summary>
    /// The saturation mask on every standard emitter's (type 0) visuals, as Fable 3's opcode 10
    /// turns ApplySaturationMask on for the effect (sub_831B5B00).
    /// </summary>
    public void ForceSaturationMask()
    {
        foreach (InstanceState inst in _instances)
        {
            foreach (EmitterRuntime rt in inst.Emitters)
            {
                if (rt.Def is not { TypeId: 0 })
                {
                    continue;
                }

                foreach (VisualRuntime v in rt.Visuals)
                {
                    if (!v.SatMask)
                    {
                        v.SatMask = true;
                        v.Sink = null;
                    }
                }

                foreach (VisualRuntime v in rt.TrailVisuals)
                {
                    if (!v.SatMask)
                    {
                        v.SatMask = true;
                        v.Sink = null;
                    }
                }
            }
        }
    }

    /// <summary>
    /// Per emitter, for the offline tools: live particles, their height span (the guest's z) and
    /// their radius span about the emitter's origin, in the guest's units.
    /// </summary>
    public string DebugEmitterSpread()
    {
        var parts = new List<string>();
        foreach (InstanceState inst in _instances)
        {
            for (int i = 0; i < inst.Emitters.Count; i++)
            {
                EmitterRuntime rt = inst.Emitters[i];
                if (rt.Particles.Count == 0)
                {
                    parts.Add($"#{i}: none");
                    continue;
                }

                float zMin = float.MaxValue, zMax = float.MinValue, rMin = float.MaxValue, rMax = 0f;
                foreach (ParticleState pt in rt.Particles)
                {
                    float dx = pt.Pos[0] - rt.PosW[0], dy = pt.Pos[1] - rt.PosW[1];
                    float r = MathF.Sqrt((dx * dx) + (dy * dy));
                    zMin = MathF.Min(zMin, pt.Pos[2] - rt.PosW[2]); zMax = MathF.Max(zMax, pt.Pos[2] - rt.PosW[2]);
                    rMin = MathF.Min(rMin, r); rMax = MathF.Max(rMax, r);
                }

                string mesh = string.Empty;
                if (rt.Particles[0] is { HasBase: true, Base: { } b } p0)
                {
                    mesh = $" base [{string.Join(",", System.Linq.Enumerable.Select(b, x => x.ToString("0.00")))}] rot {p0.Rot - p0.Rot0:0.00} axis ({p0.Axis[0]:0.00},{p0.Axis[1]:0.00},{p0.Axis[2]:0.00})";
                }

                parts.Add($"#{i}: {rt.Particles.Count} z {zMin:0.00}..{zMax:0.00} r {rMin:0.00}..{rMax:0.00}{mesh}");
            }
        }

        return string.Join(" | ", parts);
    }

    /// <summary>
    /// Fills the 20-entry shader keyframe tables from the up-to-19 keyframes in the material header,
    /// padding trailing slots with the final keyframe (`sub_821CA108` at `0x821CA250..0x821CA264`).
    /// </summary>
    public static void FillGuestKeyframeTables(
        ReadOnlySpan<float> buffer,
        int baseOffset,
        int keys,
        float scale,
        Span<Vector4> colours,
        Span<Vector4> scales,
        Span<Vector4> globalScales)
    {
        keys = Math.Clamp(keys, 0, 19);
        int count = Math.Min(20, Math.Min(colours.Length, Math.Min(scales.Length, globalScales.Length)));
        for (int k = 0; k < count; k++)
        {
            if (k < keys)
            {
                int o = baseOffset + k * 10;
                colours[k] = new Vector4(buffer[o], buffer[o + 1], buffer[o + 2], buffer[o + 3]);
                scales[k] = new Vector4(buffer[o + 4], buffer[o + 5], buffer[o + 8], buffer[o + 9]);
                globalScales[k] = new Vector4(buffer[o + 6] * scale, buffer[o + 7] * scale, 0f, 0f);
            }
            else if (keys > 0)
            {
                colours[k] = colours[keys - 1];
                scales[k] = scales[keys - 1];
                globalScales[k] = globalScales[keys - 1];
            }
            else
            {
                colours[k] = Vector4.Zero;
                scales[k] = Vector4.Zero;
                globalScales[k] = Vector4.Zero;
            }
        }
    }

    /// <summary>Cached distance cutoff from Live CVar <see cref="FreezeDistanceKey"/> (default 50 m).</summary>
    public static float ConfiguredFreezeDistance
    {
        get
        {
            if (_configuredFreezeDistance is { } known)
            {
                return known;
            }
            float dist = ClassicFreezeDistance;
            try
            {
                IReadOnlyDictionary<string, string> cfg = Refii.Core.Engine_RefiiConfig.Read(out _);
                if (cfg.TryGetValue(FreezeDistanceKey, out string? raw) &&
                    float.TryParse(raw, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out float parsed) &&
                    float.IsFinite(parsed) && parsed > 0f)
                {
                    dist = Math.Clamp(parsed, 5f, 1000f);
                }
            }
            catch
            {
                dist = ClassicFreezeDistance;
            }
            if (!_freezeDistanceHooked)
            {
                _freezeDistanceHooked = true;
                Refii.Core.Engine_RefiiConfig.OnConfigChanged += (name, _) =>
                {
                    if (string.Equals(name, FreezeDistanceKey, StringComparison.OrdinalIgnoreCase))
                    {
                        _configuredFreezeDistance = null;
                    }
                };
            }
            _configuredFreezeDistance = dist;
            return dist;
        }
    }

    /// <summary>Active in-frustum simulation distance for <see cref="FableFx"/>.</summary>
    public static float EffectiveFreezeDistance(bool modernModel)
    {
        _ = modernModel;
        return ConfiguredFreezeDistance;
    }

    /// <summary>
    /// Computes tight world-space bounds for an FX system from its emitted geometry meshes (main,
    /// additive, displacement) plus any off-root trails/beams/chains (<paramref name="activeBoundRadius"/>).
    /// Falls back to a compact 0.75 m half-extent before first emit instead of inflating candles/ripples to 28 m cubes. Pure.
    /// </summary>
    public static (Vector3 Center, Vector3 HalfExtents) ComputeFxOracleWorldBounds(
        Transform3D worldTransform,
        Aabb? mainLocalAabb,
        Aabb? addLocalAabb,
        Aabb? dispLocalAabb,
        float activeBoundRadius,
        Aabb? meshParticleWorldBox = null)
    {
        Vector3 origin = worldTransform.Origin;
        Aabb? merged = null;
        MergeFxLocalBox(ref merged, worldTransform, mainLocalAabb);
        MergeFxLocalBox(ref merged, worldTransform, addLocalAabb);
        MergeFxLocalBox(ref merged, worldTransform, dispLocalAabb);

        if (meshParticleWorldBox is { } mpBox && mpBox.Size.IsFinite() && mpBox.Size.LengthSquared() > 1e-6f)
        {
            merged = merged.HasValue ? merged.Value.Merge(mpBox) : mpBox;
        }

        if (activeBoundRadius > 0.05f && float.IsFinite(activeBoundRadius))
        {
            float r = MathF.Min(activeBoundRadius + 0.5f, 16.0f);
            var chainBox = new Aabb(origin - new Vector3(r, r, r), new Vector3(r * 2f, r * 2f, r * 2f));
            merged = merged.HasValue ? merged.Value.Merge(chainBox) : chainBox;
        }

        if (merged is { } worldBox)
        {
            Vector3 half = (worldBox.Size * 0.5f) + new Vector3(0.20f, 0.20f, 0.20f);
            var clampedHalf = new Vector3(
                Math.Clamp(half.X, 0.45f, 14.0f),
                Math.Clamp(half.Y, 0.45f, 14.0f),
                Math.Clamp(half.Z, 0.45f, 14.0f));
            return (worldBox.GetCenter(), clampedHalf);
        }

        return (origin, new Vector3(0.75f, 0.75f, 0.75f));
    }

    /// <summary>
    /// Decomposes a guest row-major 4x4 world matrix (<c>R+320</c>) into an orthonormal right-handed
    /// (<c>det = +1</c>) entity-mesh <see cref="Transform3D"/> suitable for <see cref="Refii.Core.Engine_TickTimeline"/>
    /// plus per-row guest scale <c>(sx, sy, sz)</c>.
    /// </summary>
    public static bool TryDecomposeGuestWorldMatrix(
        ReadOnlySpan<float> m,
        out Transform3D entityWorld,
        out Vector3 guestScale,
        out bool identityBasis)
    {
        entityWorld = Transform3D.Identity;
        guestScale = Vector3.One;
        identityBasis = false;
        if (m.Length < 16)
        {
            return false;
        }

        var r0 = new Vector3(m[0], m[1], m[2]);
        var r1 = new Vector3(m[4], m[5], m[6]);
        var r2 = new Vector3(m[8], m[9], m[10]);
        var pos = new Vector3(m[12], m[13], m[14]);
        if (!r0.IsFinite() || !r1.IsFinite() || !r2.IsFinite() || !pos.IsFinite() || pos.LengthSquared() >= 1e12f)
        {
            return false;
        }

        identityBasis = r0 == new Vector3(1f, 0f, 0f) &&
                        r1 == new Vector3(0f, 1f, 0f) &&
                        r2 == new Vector3(0f, 0f, 1f);
        if (identityBasis)
        {
            entityWorld = new Transform3D(EntityGuestIdentity, SwapGuestGodot(pos));
            return true;
        }

        float sx = r0.Length();
        float sy = r1.Length();
        float sz = r2.Length();
        if (sx < 1e-5f || sy < 1e-5f || sz < 1e-5f)
        {
            return false;
        }

        Vector3 u0 = r0 / sx;
        Vector3 u1 = r1 / sy;
        Vector3 u2 = r2 / sz;
        float det = u0.Cross(u1).Dot(u2);
        if (!float.IsFinite(det) || MathF.Abs(det) < 0.01f)
        {
            return false;
        }

        if (det < 0f)
        {
            sz = -sz;
            u2 = -u2;
        }

        var basis = new Basis(SwapGuestGodot(u0), SwapGuestGodot(u2), -SwapGuestGodot(u1)).Orthonormalized();
        guestScale = new Vector3(sx, sy, sz);
        entityWorld = new Transform3D(basis, SwapGuestGodot(pos));
        return true;
    }

}
