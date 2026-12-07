using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Godot;

namespace Refii.Fx;

public sealed partial class Engine_FxSystem
{

    /// <summary>The guest's full lit term: theme ambient plus nearby placed lights.</summary>
    public static void BindAmbientToScene()
    {
        // Game (x, y, z) to Godot world (-x, z, y) — the region root's mirror composed with
        // the axis swap, the same mapping every placement takes.
        AmbientProvider = static (pos, lit) =>
            SceneLightAt(new Godot.Vector3(-pos[0], pos[2], pos[1]), lit);
    }

    /// <summary>
    /// The scene light at a Godot world position — theme ambient plus every registered light
    /// in range, the `g_GlobalAmbient + point lights` the guest's particle vertex shader
    /// lerps from. False, with <paramref name="lit"/> untouched, while no sky ambient is up.
    /// </summary>
    public static bool SceneLightAt(Godot.Vector3 world, float[] lit)
    {
        Refii.Lighting.LightingFrame? frame =
            Refii.Level.Engine_SkyEnvironmentNode.Current?.Lighting;
        if (frame is null || !frame.HasAmbient)
        {
            return false;
        }

        lit[0] = frame.AmbientColour[0] * frame.AmbientEnergy;
        lit[1] = frame.AmbientColour[1] * frame.AmbientEnergy;
        lit[2] = frame.AmbientColour[2] * frame.AmbientEnergy;
        Refii.Lighting.Engine_LevelLights.AddLightsAt(world, lit);
        return true;
    }

    private void UpdateChain(List<ChainNode> chain, InstanceState inst, float[] placePos, float[] placeRot, float scale, float[] outPos, float[] outRot)
    {
        // Scratch is per system, and a system steps on one thread at a time.
        float[] R = _chainR;
        Array.Copy(placeRot, R, 9);
        float[] t = _chainT;
        t[0] = placePos[0]; t[1] = placePos[1]; t[2] = placePos[2];
        float[] lp = _chainLp;
        float[] lps = _chainLps;
        float[] w = _chainW;
        foreach (ChainNode node in chain)
        {
            FxEmitter? d = node.Def;
            lp[0] = lp[1] = lp[2] = 0f;
            if (d is not null)
            {
                switch (d.TypeId)
                {
                    case 3:
                    {
                        node.Angle += inst.Step * d.AngularRotationRate;
                        if (node.Angle >= TwoPi) node.Angle -= TwoPi;
                        if (node.Angle <= -TwoPi) node.Angle += TwoPi;
                        float[] zax = _chainZax;
                        float[] yax = _chainYax;
                        MatVec(node.LocalRot, UnitZ, zax);
                        MatVec(node.LocalRot, UnitY, yax);
                        float radius = d.Generic[25].EvalFrame(inst.Frame);
                        float[] basePt = _chainBase;
                        basePt[0] = node.Pos[0] + (yax[0] * radius);
                        basePt[1] = node.Pos[1] + (yax[1] * radius);
                        basePt[2] = node.Pos[2] + (yax[2] * radius);
                        float[] Ra = _chainRa;
                        AxisAngleMat(zax, node.Angle, Ra);
                        MatVec(Ra, basePt, lp);
                        break;
                    }

                    case 5:
                    {
                        if (node.T < 0f) node.T = d.SplineRandomStart && inst.SharedRand >= 0f ? inst.SharedRand : 0f;
                        float tt = node.T;
                        if (d.SplineRandomGenerator) tt = Frand();
                        float[][] splinePoints = _splineOverride ?? d.SplinePoints;
                        bool looped = _splineOverride is null && d.SplineLooped;
                        bool straight = _splineOverride is not null || d.SplineStraight;
                        SplineEval(splinePoints, looped, straight, tt, lp);
                        node.T += inst.Step * d.SplineRate * node.Dir;
                        if (node.T < 0f || node.T > 1f)
                        {
                            if (d.SplineReverseFlow) node.Dir = -node.Dir; else node.T = 0f;
                        }

                        node.T = Math.Clamp(node.T, 0f, 1f);
                        break;
                    }

                    default:
                        lp[0] = node.Pos[0]; lp[1] = node.Pos[1]; lp[2] = node.Pos[2];
                        break;
                }
            }

            float nodeScale = inst.ScaleCarriesMotion ? scale * _sizeScale : scale;
            lps[0] = lp[0] * nodeScale; lps[1] = lp[1] * nodeScale; lps[2] = lp[2] * nodeScale;
            MatVec(R, lps, w);
            t[0] += w[0]; t[1] += w[1]; t[2] += w[2];
            MatMul(R, node.LocalRot, R);
        }

        outPos[0] = t[0]; outPos[1] = t[1]; outPos[2] = t[2];
        Array.Copy(R, outRot, 9);
    }

    private void ComputeDir(EmitterRuntime rt, float[] o)
    {
        FxEmitter d = rt.Def!;
        int f = (int)rt.Age;
        float phi = Frand() * TwoPi;
        float[] dir = _dirScratch;
        dir[0] = d.Generic[9].EvalFrame(f) * MathF.Cos(phi);
        dir[1] = d.Generic[10].EvalFrame(f) * MathF.Sin(phi);
        dir[2] = d.Generic[11].EvalFrame(f);
        float l2 = (dir[0] * dir[0]) + (dir[1] * dir[1]) + (dir[2] * dir[2]);
        if (l2 >= 1.19209290e-7f) VNorm(dir, 1e-4f);
        else { dir[0] = 0; dir[1] = 0; dir[2] = 1; }
        float r = Frand();
        if (dir[2] <= 0.9995f)
        {
            float z = Math.Clamp(dir[2], -1f, 1f);
            float theta = MathF.Acos(z) * r;
            float[] perp = _perpScratch;
            perp[0] = -dir[0] * z;
            perp[1] = -dir[1] * z;
            perp[2] = 1f - (z * z);
            VNorm(perp, 1e-4f);
            float sn = MathF.Sin(theta), cs = MathF.Cos(theta);
            for (int k = 0; k < 3; k++) dir[k] = (dir[k] * cs) + (perp[k] * sn);
        }
        else
        {
            dir[0] = ((0f - dir[0]) * r) + dir[0];
            dir[1] = ((0f - dir[1]) * r) + dir[1];
            dir[2] = ((1f - dir[2]) * r) + dir[2];
            VNorm(dir, 1e-4f);
        }

        MatVec(rt.RotW, dir, o);
    }

    private void StepParticle(InstanceState inst, EmitterRuntime rt, ParticleState pt, bool hasAttractors, bool hasP14, bool hasVec0)
    {
        float step = inst.Step;
        float dts = inst.DtSec;
        float[] vel = pt.Vel, pos = pt.Pos, wind = rt.WindDisp, velMul = rt.VelMul;
        vel[0] += wind[0]; vel[1] += wind[1]; vel[2] += wind[2];
        if (hasAttractors)
        {
            foreach (int ai in rt.Attractors)
            {
                AttractorRuntime at = inst.Attractors[ai];
                FxEmitter ad = at.Def!;
                int af = (int)at.Age;
                float rad = ad.Generic[26].EvalFrame(af);
                float[] dv = _attractDelta;
                dv[0] = pt.Pos[0] - at.WorldPos[0];
                dv[1] = pt.Pos[1] - at.WorldPos[1];
                dv[2] = pt.Pos[2] - at.WorldPos[2];
                float d2 = (dv[0] * dv[0]) + (dv[1] * dv[1]) + (dv[2] * dv[2]);
                if (rad > 0f && d2 <= rad * rad)
                {
                    float dist = MathF.Sqrt(d2);
                    float s = ad.Generic[27].EvalFrame(af) * (1f - (dist / rad));
                    if (dist < 1e-8f) { dv[0] = Srand2(); dv[1] = Srand2(); dv[2] = Srand2(); }
                    if (VNorm(dv, 1e-4f))
                    {
                        float k = -s * dts * dts;
                        pt.Vel[0] += dv[0] * k; pt.Vel[1] += dv[1] * k; pt.Vel[2] += dv[2] * k;
                    }
                }
            }
        }

        vel[0] *= velMul[0]; vel[1] *= velMul[1]; vel[2] *= velMul[2];
        float vpx = vel[0], vpy = vel[1], vpz = vel[2];
        if (hasP14)
        {
            FxEmitter d = rt.Def!;
            int pf = (int)pt.Age;
            float k = 1f - ((1f - d.Generic[14].EvalFrame(pf)) * (1f / inst.AuthoredStep));
            if (hasVec0) k *= k;
            (float v1x, float v1y, float v1z) = d.Vec1.EvalFrame(pf);
            float invStep = 1f / step;
            vpx = pt.Vel[0] * invStep; vpy = pt.Vel[1] * invStep; vpz = pt.Vel[2] * invStep;
            float mx = v1x * k, my = v1y * k, mz = v1z * k;
            if (inst.AuthoredStep > 1f && step == 1f)
            {
                mx = rt.VelMul[0] != 0f ? MathF.CopySign(MathF.Sqrt(MathF.Abs(rt.VelMul[0] * mx)), mx) / rt.VelMul[0] : 0f;
                my = rt.VelMul[1] != 0f ? MathF.CopySign(MathF.Sqrt(MathF.Abs(rt.VelMul[1] * my)), my) / rt.VelMul[1] : 0f;
                mz = rt.VelMul[2] != 0f ? MathF.CopySign(MathF.Sqrt(MathF.Abs(rt.VelMul[2] * mz)), mz) / rt.VelMul[2] : 0f;
            }
            pt.Vel[0] *= mx; pt.Vel[1] *= my; pt.Vel[2] *= mz;
        }

        pos[0] += vpx; pos[1] += vpy; pos[2] += vpz;
        if (pt.HasDoubleEdge)
        {
            pt.EdgeB[0] += vpx; pt.EdgeB[1] += vpy; pt.EdgeB[2] += vpz;
        }
        if (rt.Def!.Spin != 0f) Spin(rt, pt, rt.Def.Spin / Fps * step);
    }

    private ParticleState RentParticle()
    {
        ParticleState pt = _particlePool.Count != 0 ? _particlePool.Pop() : new ParticleState();
        pt.HasPrev = false;
        pt.Age = 0f;
        pt.KeyAge = 0f;
        pt.Life = 0f;
        pt.Intensity = _intensity;
        pt.Seg = 1;
        pt.LoopIter = 0;
        pt.Rot = 0f;
        pt.Spin = 0f;
        pt.SpinNext = 0f;
        pt.Seed = 0f;
        pt.HueShift = 0f;
        pt.IntensityScale = 1f;
        pt.FlickX = 1f;
        pt.FlickY = 1f;
        pt.HistCount = 0;
        pt.HasDoubleEdge = false;
        Array.Clear(pt.Pos);
        Array.Clear(pt.EdgeB);
        Array.Clear(pt.PrevEdgeB);
        Array.Clear(pt.Vel);
        Array.Clear(pt.TexFrame);
        Array.Clear(pt.Axis);
        return pt;
    }

    /// <summary>
    /// Range is the falloff radius (param 15); Cutoff the camera distance at which the guest's
    /// intensity reaches zero (param 17, capped 1000); Ramp the width of that fade inside the
    /// cutoff (param 18); ConeAngle the spot half-angle in radians (param 24, spots only —
    /// zero means no cone); BaseRange is the un-flickered keyframe range so the host node's AABB
    /// remains stable across flicker steps.
    /// </summary>
    public readonly record struct FxLightState(Vector3 Position, Color Colour, float Range, float Energy, float Cutoff, float Ramp, float ConeAngle, float BaseRange = 0f);

    public FxLightState LightAt(int index)
    {
        foreach (InstanceState inst in _instances)
        {
            foreach (LightRuntime light in inst.Lights)
            {
                if (index-- != 0) continue;
                FxEmitter? d = light.Def;
                if (d is null || (d.UseLife && light.Age > d.LifetimeFrames)) return default;
                FxLightState now = LightState(d, light.Age, light.Phase, light.WorldPos, ref light.NowCurves);
                if (!light.HasPrev)
                {
                    return now;
                }

                // Between the last two steps, as the particles are drawn: on Godot's clock, at the
                // effect's sub-step fraction for this instance's rate.
                FxLightState before = LightState(d, light.PrevAge, light.PrevPhase, light.PrevWorldPos, ref light.PrevCurves);
                float a = inst.Step > 1 ? StepAlphaHalf : StepAlpha;
                return new FxLightState(
                    before.Position.Lerp(now.Position, a),
                    before.Colour.Lerp(now.Colour, a),
                    before.Range + ((now.Range - before.Range) * a),
                    before.Energy + ((now.Energy - before.Energy) * a),
                    now.Cutoff,
                    now.Ramp,
                    now.ConeAngle,
                    before.BaseRange + ((now.BaseRange - before.BaseRange) * a));
            }
        }

        return default;
    }

    private static FxLightState LightState(FxEmitter d, float age, float phase, float[] worldPos, ref LightCurves c)
    {
        if (d.UseLife && age > d.LifetimeFrames)
        {
            return default;
        }

        int f = (int)age;
        if (!c.Valid || c.Frame != f || c.Phase != phase)
        {
            (float r, float g, float b) = d.LightColour.EvalFrame(f);

            // Brightness = 1 + phase × p20, clamped to [0, 2] (0x821f0c4c, 0x821f0ca8);
            // radius = 1 + phase × p19 (0x821f0c84), taken by a point light outright and by
            // a spot only past two flags whose meaning is not established, so point only —
            // the same reading the placed fixtures take.
            float brightness = Math.Clamp(1f + (phase * d.Generic[20].EvalFrame(f)), 0f, 2f);
            float radius = d.TypeId == 7 ? 1f + (phase * d.Generic[19].EvalFrame(f)) : 1f;
            float baseRange = MathF.Max(0f, d.LightRange.EvalFrame(f));
            c.Valid = true;
            c.Frame = f;
            c.Phase = phase;
            c.Colour = new Color(r, g, b);
            c.Energy = d.LightIntensity.EvalFrame(f) * brightness;
            c.BaseRange = baseRange;
            c.Range = MathF.Max(0f, baseRange * radius);
            c.Cutoff = d.LightCutoff.EvalFrame(f);
            c.Ramp = d.LightFadeRamp.EvalFrame(f);
            c.Cone = d.LightConeAngle.EvalFrame(f);
        }

        // Not scaled by the effect's scale: `sub_8323FA50` hands param 15 to the proxy
        // unmultiplied (`fmr f1, f30` → `stfs f31, 0x90`), and the colour path is
        // colour × intensity × kill-fade only. Only the position takes the transform.
        return new FxLightState(ToGodot(worldPos), c.Colour, c.Range, c.Energy, c.Cutoff, c.Ramp, c.Cone, c.BaseRange);
    }

}
