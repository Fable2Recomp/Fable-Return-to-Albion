using System;
using System.Collections.Generic;
using System.Linq;
using Godot;
using GdUnit4;
using Refii.Fx;
using static GdUnit4.Assertions;

namespace Refii.Tests.Fx;

[TestSuite]
public sealed class FxAlignedQuatTests
{
	private static FxBank MakeAlignedBank(float[] emitterQuat, float[] alignQuat)
	{
		var emitter = new FxEmitter
		{
			TypeId = 0,
			SubType = 0,
			MaxActive = -1,
			InitialNum = 1f,
			AttachToRoot = true,
			Quat = emitterQuat,
			Pos = new[] { 0f, 0f, 0f },
			Fades = new[] { 0f, 0f, 100f, 120f },
		};
		for (int i = 0; i < 28; i++)
		{
			emitter.Generic[i] = Engine_FxBank.MakeTimeline(i, i switch
			{
				2 => new[] { (0f, 1f) },
				11 => new[] { (0f, 1f) },
				_ => Array.Empty<(float, float)>(),
			});
		}
		emitter.Vec0 = Engine_FxBank.MakeVecTimeline(0, Array.Empty<(float, float, float, float)>());
		emitter.Vec1 = Engine_FxBank.MakeVecTimeline(1, new[] { (0f, 1f, 1f, 1f) });
		emitter.Vec2 = Engine_FxBank.MakeVecTimeline(2, Array.Empty<(float, float, float, float)>());
		emitter.LightColour = Engine_FxBank.MakeVecTimeline(3, Array.Empty<(float, float, float, float)>());
		Engine_FxBank.LinkParameters(emitter);

		var system = new FxSystemDef
		{
			Mode = 1u,
			ChildCount = 2,
			LoopCount = 0,
			LastStartFrames = 30,
		};
		system.Visuals.Add(new FxVisual
		{
			HasTexture = true,
			Texture = "test.tex",
			Delay = 0f,
			DelayFrames = 0,
			InvSpan = 0f,
			HasColor = true,
			Color = new[] { 1f, 1f, 1f },
			ColorSq = new[] { 1f, 1f, 1f },
			HasAlpha = true,
			Alpha = 1f,
			SrcBlend = 1,
			DstBlend = 1,
			BlendOp = 0,
			HasAlignQuat = true,
			AlignQuat = alignQuat,
			HasSize = true,
			SizeX = 4f,
			SizeY = 16f,
		});

		var effect = new FxEffect
		{
			NameHash = FxBank.Fnv1Lower("test_aligned"),
			Name = "test_aligned",
			UpdateFrequency = 1u,
		};
		effect.Parts.Add(new FxEffectPart(0, 0, 1u, 0));

		var bank = new FxBank { Ok = true };
		bank.Emitters.Add(emitter);
		bank.Systems.Add(system);
		bank.Effects.Add(effect);
		return bank;
	}

	private static Engine_FxSystem Build(FxBank bank)
	{
		var sys = new Engine_FxSystem();
		sys.Build(bank, new[]
		{
			new FxPlacement
			{
				EffectName = bank.Effects[0].Name,
				Pos = new[] { 0f, 0f, 0f },
				HasRot = true,
				Rot = new[] { 1f, 0f, 0f, 0f, 1f, 0f, 0f, 0f, 1f },
			},
		});
		return sys;
	}

	private static (float SpanX, float SpanY, float SpanZ) MeasureQuadSpan(Engine_FxSystem sys)
	{
		sys.Assemble(new Vector3(0f, 2f, 10f), Vector3.Right, Vector3.Up,
			new Dictionary<string, Engine_FxSystem.MeshInstanceData>(), sceneQuads: true, fast: false);
		var batch = sys.AssembledBatches().Single();
		AssertThat(batch.Vertices.Count).IsGreater(0);
		float minX = batch.Vertices.Min(v => v.Pos.X), maxX = batch.Vertices.Max(v => v.Pos.X);
		float minY = batch.Vertices.Min(v => v.Pos.Y), maxY = batch.Vertices.Max(v => v.Pos.Y);
		float minZ = batch.Vertices.Min(v => v.Pos.Z), maxZ = batch.Vertices.Max(v => v.Pos.Z);
		return (maxX - minX, maxY - minY, maxZ - minZ);
	}

	[TestCase]
	public void AlignedQuad_UsesRootPlaceRot_NotEmitterQuat()
	{
		float s = MathF.Sqrt(0.5f);
		// Emitter rotated -90 deg X, AlignQuat +90 deg X (matches fxenv_lightbeams_med).
		// Previously em.Quat and AlignQuat cancelled out and laid the quad flat in the floor (SpanY ~ 0).
		FxBank bank = MakeAlignedBank(
			emitterQuat: new[] { -s, 0f, 0f, s },
			alignQuat: new[] { s, 0f, 0f, s });
		Engine_FxSystem sys = Build(bank);

		sys.Update(1f / 30f, Transform3D.Identity);
		(float spanX, float spanY, float spanZ) = MeasureQuadSpan(sys);
		AssertThat(spanX).IsEqualApprox(4f, 0.1f);
		AssertThat(spanY).IsEqualApprox(16f, 0.1f);
		AssertThat(spanZ).IsEqualApprox(0f, 0.1f);
	}

	[TestCase]
	public void SetChainRoots_RefreshesAlignedQuadAxes()
	{
		float s = MathF.Sqrt(0.5f);
		FxBank bank = MakeAlignedBank(
			emitterQuat: new[] { -s, 0f, 0f, s },
			alignQuat: new[] { s, 0f, 0f, s });
		Engine_FxSystem sys = Build(bank);

		// Rotate root 90 deg around Z in Godot space (maps vertical Godot Y -> horizontal Godot X).
		var rotZ90 = new Transform3D(new Basis(Vector3.Forward, MathF.PI * 0.5f), Vector3.Zero);
		sys.SetChainRoots(new[] { rotZ90 });
		sys.Update(1f / 30f, Transform3D.Identity);

		(float spanX, float spanY, float spanZ) = MeasureQuadSpan(sys);
		AssertThat(spanX).IsEqualApprox(16f, 0.1f);
		AssertThat(spanY).IsEqualApprox(4f, 0.1f);
		AssertThat(spanZ).IsEqualApprox(0f, 0.1f);

		// Resetting chain roots must restore the quad back to inst.PlaceRot orientation.
		sys.SetChainRoots(ReadOnlySpan<Transform3D>.Empty);
		sys.Update(1f / 30f, Transform3D.Identity);
		(spanX, spanY, spanZ) = MeasureQuadSpan(sys);
		AssertThat(spanX).IsEqualApprox(4f, 0.1f);
		AssertThat(spanY).IsEqualApprox(16f, 0.1f);
		AssertThat(spanZ).IsEqualApprox(0f, 0.1f);
	}
}
