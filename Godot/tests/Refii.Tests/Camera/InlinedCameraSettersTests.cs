namespace Refii.Tests.Camera;

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using GdUnit4;
using Godot;
using Refii.Camera;
using static GdUnit4.Assertions;
using static Refii.Camera.Engine_CameraStatements;

/// <summary>
/// Fable 3's inlined camera setters (Fable3/src/hooks/src/camera_statements.cpp, THE INLINED SETTERS): the
/// cutscene camera and its sibling action, the combat finisher and the co-op arrival store into the camera component with a setter's
/// body inlined, and each store is stated as that setter. Each hook binds on both builds with the registers
/// its C++ signature names, and the statements put the drawn camera where the cutscene's camera is.
/// </summary>
[TestSuite]
public class InlinedCameraSettersTests
{
	private static readonly string[] Hooks =
	{
		"RefiiF3CutsceneCameraPlaceCut", "RefiiF3CutsceneCameraPlace", "RefiiF3CutsceneCameraFovCut",
		"RefiiF3CutsceneCameraLocator", "RefiiF3CutsceneCameraLocatorFov", "RefiiF3CutsceneCameraEndFov",
		"RefiiF3CameraActionPlace", "RefiiF3FinisherCameraFov", "RefiiF3ArrivalCameraPlaceCut",
	};

	private const uint Comp = 0x40001000u;
	private const uint Entity = 0x40002000u;
	private const uint Manager = 0x40003000u;
	private uint _sequence;

	private static string? RepoRoot()
	{
		string? at = AppContext.BaseDirectory;
		for (int i = 0; i < 12 && at != null; i++)
		{
			if (File.Exists(Path.Combine(at, "Fable3", "versions", "Fable3TU3", "refiii_config.toml")))
			{
				return at;
			}

			at = Path.GetDirectoryName(at);
		}

		return null;
	}

	/// <summary>name → registers, for every midasm row of a config.</summary>
	private static Dictionary<string, string> MidasmRows(string config)
	{
		var rows = new Dictionary<string, string>();
		foreach (Match m in Regex.Matches(config,
			@"\[\[midasm_hook\]\]\s*name\s*=\s*""(\w+)""\s*address\s*=\s*0x[0-9A-Fa-f]+\s*registers\s*=\s*\[([^\]]*)\]"))
		{
			rows[m.Groups[1].Value] = Regex.Replace(m.Groups[2].Value, @"[\s""]", "");
		}

		return rows;
	}

	[TestCase]
	public void EveryInlinedSetterBindsOnBothBuildsWithTheRegistersItTakes()
	{
		if (RepoRoot() is not { } root)
		{
			AssertThat(false).OverrideFailureMessage("repo root not found").IsTrue();
			return;
		}

		string source = File.ReadAllText(Path.Combine(root, "Fable3", "src", "hooks", "src", "camera_statements.cpp"));
		Dictionary<string, string> tu3 = MidasmRows(File.ReadAllText(
			Path.Combine(root, "Fable3", "versions", "Fable3TU3", "refiii_config.toml")));
		Dictionary<string, string> disc = MidasmRows(File.ReadAllText(
			Path.Combine(root, "Fable3", "versions", "Fable3", "refiii_config.toml")));
		foreach (string hook in Hooks)
		{
			Match signature = Regex.Match(source, @"\bvoid " + hook + @"\(([^)]*)\)\s*\{");
			AssertThat(signature.Success).OverrideFailureMessage($"{hook} is not defined").IsTrue();
			string registers = string.Join(",", Regex.Matches(signature.Groups[1].Value, @"PPCV?Register&\s*(\w+)")
				.Select(m => m.Groups[1].Value));
			AssertThat(tu3.TryGetValue(hook, out string? named) ? named : null)
				.OverrideFailureMessage($"{hook}: TU3 row").IsEqual(registers);
			AssertThat(disc.TryGetValue(hook, out string? onDisc) ? onDisc : null)
				.OverrideFailureMessage($"{hook}: disc row").IsEqual(registers);
		}
	}

	[TestCase]
	public void TheFinishersFovIsSixtyFiveDegreesToTheBit()
	{
		// flt_82074944 (TU3) / flt_82074824 (disc), stated as itself over the factor.
		float stored = BitConverter.UInt32BitsToSingle(0x3F91361Eu);
		float degrees = stored / Engine_CameraRig.DegreesToRadians;
		AssertThat(degrees).IsEqual(65f);
		AssertThat(BitConverter.SingleToUInt32Bits(degrees * Engine_CameraRig.DegreesToRadians)).IsEqual(0x3F91361Eu);
	}

	private Statement S(Call call, uint word = 0, params float[] values)
	{
		var s = new Statement { Sequence = ++_sequence, Call = call, Component = Comp, Word = word };
		for (int i = 0; i < values.Length; i++)
		{
			s.Values[i] = values[i];
		}

		return s;
	}

	private Statement Ease(bool cut) => new Statement
	{
		Sequence = ++_sequence, Call = Call.EaseBegin, Component = Comp, Entity = Entity, Word = 1u,
	}.With(0, 1f).With(3, cut ? 1f : 0f);

	private Statement Push() => new()
	{
		Sequence = ++_sequence, Call = Call.Push, Manager = Manager, Player = 1, Flags = FlagDrawn,
	};

	[TestCase]
	public void ACutsceneShotIsDrawnWhereItsCameraIs()
	{
		var rig = new Engine_CameraRig();
		var gameplay = new Vector3(100f, 50f, 10f);
		var shot = new Vector3(120f, 40f, 12f);
		var next = new Vector3(121f, 40.5f, 12.1f);
		var direction = new Vector3(0f, 1f, -0.1f);

		// NoUpdateCamera.Activate: the previous camera's pose, cut.
		foreach (Statement s in new[]
		{
			S(Call.SetAnglesCut, 0, 0f, 0f, 0f), S(Call.MoveToCut, 0, gameplay.X, gameplay.Y, gameplay.Z),
			Ease(cut: false), S(Call.EaseEnd), Push(),
		})
		{
			rig.Apply(s);
		}

		// The cutscene's cut frame: the inlined MoveToCut, the hooked direction body, the inlined FOV; then
		// a following frame: the inlined MoveTo and FOV.
		foreach (Statement s in new[]
		{
			S(Call.MoveToCut, 0, shot.X, shot.Y, shot.Z), S(Call.SetDirectionCut, 0, direction.X, direction.Y, direction.Z),
			S(Call.SetFovCut, 0, 40f), Ease(cut: true), S(Call.EaseEnd), Push(),
		})
		{
			rig.Apply(s);
		}

		Engine_CameraRig.Block live = rig.Managers[Manager].Live!.Value;
		AssertThat(live.Known).IsTrue();
		AssertThat(live.Position).IsEqual(shot);
		AssertThat(live.HorizontalFov).IsEqual(40f * Engine_CameraRig.DegreesToRadians);
		AssertThat(live.Cut).IsTrue();

		foreach (Statement s in new[]
		{
			S(Call.MoveTo, 0, next.X, next.Y, next.Z), S(Call.SetDirection, 0, direction.X, direction.Y, direction.Z),
			S(Call.SetFov, 0, 42f), Ease(cut: false), S(Call.EaseEnd), Push(),
		})
		{
			rig.Apply(s);
		}

		live = rig.Managers[Manager].Live!.Value;
		AssertThat(live.Position).IsEqual(next);
		AssertThat(live.HorizontalFov).IsEqual(42f * Engine_CameraRig.DegreesToRadians);
		AssertThat(live.Cut).IsFalse();
	}
}
