namespace Refii.Titles.Fable3;

using System.Collections.Generic;
using Refii.Animations;

/// <summary>
/// Fable 3's rigs to the shared code. Its model files name a bone only by the hash of its rig name
/// (<see cref="Refii.Models.Engine_GmdSkeleton.HashedNodeName(string)"/>), so a role is that hash of
/// the <c>Shadow_*</c> name the binary looks up.
/// </summary>
/// <remarks>
/// <para>THE HIP'S CHILDREN STAY PUT here as in Fable 2. `sub_82272918` resolves "Shadow_Hip" and
/// "Shadow_SpineControl" through `sub_8226D318` (crc32 `sub_823F04B8` of the name, compared with
/// each skeleton entry's hash in `sub_8222AAE8`) and keeps up to six hip children but the spine
/// control at +128, as Fable 2's `sub_8229CD30` does at +116; the overlay blend `sub_82206348`
/// (0x8220679C..0x82206B3C) remembers the hip, blends, and rewrites those children as Fable 2's
/// `sub_8220CB18` (0x8220CC08..) does. Both roles are named, so the shared compensation runs.</para>
/// <para>NO FACE MASK. Fable 3's rigs carry another face (`Shadow_L_jaw`, `Shadow_R_jaw`, brows and
/// lids at 0x820C4100..); <see cref="Face"/> stays null, so no facial bone is marked.</para>
/// <para>FOCAL ATTACHMENTS are inherited from <see cref="Engine_TitleRig.FocalBone"/> through
/// <see cref="RoleName"/> and <see cref="BoneName"/>, mapping <c>Focal_Eye</c> and
/// <c>Character.Focal.*</c> onto Fable 3's hashed skeleton bones.</para>
/// </remarks>
public sealed class Fable3Rig : Engine_TitleRig
{
	/// <summary>
	/// The rig names this binary looks up, by role, and the foot bones its character models carry:
	/// of 4773 models in <c>globals_models.bnk</c>, 760 carry the hash of <c>Shadow_L_Heel</c> and
	/// <c>Shadow_R_Heel</c>, 264 of <c>Shadow_L_Tip</c> / <c>Shadow_R_Tip</c>, 4 of
	/// <c>Shadow_L_Toe</c> / <c>Shadow_R_Toe</c>, and none of <c>Shadow_L_Foot</c> /
	/// <c>Shadow_R_Foot</c> or a face root.
	/// </summary>
	public override string? RoleName(RigRole role) => role switch
	{
		RigRole.Hip => "Shadow_Hip",
		RigRole.SpineControl => "Shadow_SpineControl",
		RigRole.Head => "Shadow_Head",
		RigRole.Neck => "Shadow_Neck",
		RigRole.Chest => "Shadow_Chest",
		RigRole.Jaw => "Shadow_jaw",
		RigRole.LeftEye => "Shadow_L_Eye",
		RigRole.RightEye => "Shadow_R_Eye",
		RigRole.LeftHeel => "Shadow_L_Heel",
		RigRole.RightHeel => "Shadow_R_Heel",
		RigRole.LeftToeTip => "Shadow_L_Tip",
		RigRole.RightToeTip => "Shadow_R_Tip",
		RigRole.LeftToe => "Shadow_L_Toe",
		RigRole.RightToe => "Shadow_R_Toe",
		_ => null,
	};

	private static readonly Dictionary<string, string> Hashed = new();

	/// <summary>The Godot bone name, "0x%08X" of the rig name's hash.</summary>
	public override string BoneName(string rigName)
	{
		lock (Hashed)
		{
			if (!Hashed.TryGetValue(rigName, out string? name))
			{
				name = Refii.Models.Engine_GmdSkeleton.HashedNodeName(rigName);
				Hashed[rigName] = name;
			}

			return name;
		}
	}

	/// <summary>
	/// The bridge states the whole pick (Fable3/src/hostbridge/src/anim_feed.cpp): the top, every
	/// member of its partner set (`sub_826BC358`) and each one's share as its weight pair.
	/// </summary>
	public override bool StatesPartnerSet => true;

	/// <summary>
	/// No partner is built when `|w − 1| &lt; 0.05` (`sub_821EB068`) and the crossfade node keeps one
	/// side when `min(w, 1 − w) ≤ 0.05` (`sub_8222AEF8` case 1, 0x8222b4e0).
	/// </summary>
	public override float CrossfadeTopAlone => 0.95f;

	public override float CrossfadePartnerAlone => 0.05f;

	/// <summary>
	/// The skeleton's own rest places bones the model file does not: model 86BC6DE7's bone
	/// 0x4E8B85EC rests at 1.48 m with scale 2^-15 (skel+0x9C) against a model reach of 0.25.
	/// </summary>
	public override bool ReachIncludesGuestRest => true;

	/// <summary>
	/// Registers canonical dog and wolf skeleton bone names with
	/// <see cref="Refii.Models.Engine_ModernFurSynthesizer"/> so v47 CRC-32 bone hashes resolve
	/// back to anatomical regions for Modern fur weight synthesis.
	/// </summary>
	internal static void RegisterDogFurBones() =>
		Refii.Models.Engine_ModernFurSynthesizer.RegisterCanonicalBoneNames(
		[
			"Dog_Rig_Asset",
			"Shadow_Root",
			"Shadow_Chest",
			"Shadow_F_front",
			"Shadow_F_jawBone",
			"Shadow_F_mouth_low_mid",
			"Shadow_F_mouth_up_mid",
			"Shadow_F_nose",
			"Shadow_F_tongue_m1",
			"Shadow_F_tongue_m2Bone",
			"Shadow_F_tongue_m2Bone1",
			"Shadow_Head",
			"Shadow_Hip",
			"Shadow_L_Bpaw_innerBone",
			"Shadow_L_Bpaw_outerBone",
			"Shadow_L_F_brow",
			"Shadow_L_F_eyelid_botBone",
			"Shadow_L_F_eyelid_topBone",
			"Shadow_L_F_mouth_corner",
			"Shadow_L_F_mouth_low_inner",
			"Shadow_L_F_mouth_low_outer",
			"Shadow_L_F_mouth_up_inner",
			"Shadow_L_F_mouth_up_outer",
			"Shadow_L_F_pupil",
			"Shadow_L_F_snarl",
			"Shadow_L_F_tongue1Bone",
			"Shadow_L_F_tongue1Bone1",
			"Shadow_L_F_tongue1Bone2",
			"Shadow_L_Fpaw_innerBone",
			"Shadow_L_Fpaw_outerBone",
			"Shadow_L_FrontHeelBone",
			"Shadow_L_FrontShinBone",
			"Shadow_L_FrontShoulder",
			"Shadow_L_FrontThighBone",
			"Shadow_L_FrontTipBone",
			"Shadow_L_RearFemurBone",
			"Shadow_L_RearHeelBone",
			"Shadow_L_RearMetarsalBone",
			"Shadow_L_RearTibiaBone",
			"Shadow_L_RearTipBone",
			"Shadow_L_ShoulderPos",
			"Shadow_L_earBone",
			"Shadow_L_earBone1",
			"Shadow_L_earBone2",
			"Shadow_Neck",
			"Shadow_Neck1",
			"Shadow_R_Bpaw_innerBone",
			"Shadow_R_Bpaw_outerBone",
			"Shadow_R_F_brow",
			"Shadow_R_F_eyelid_botBone",
			"Shadow_R_F_eyelid_topBone",
			"Shadow_R_F_mouth_corner",
			"Shadow_R_F_mouth_low_inner",
			"Shadow_R_F_mouth_low_outer",
			"Shadow_R_F_mouth_up_inner",
			"Shadow_R_F_mouth_up_outer",
			"Shadow_R_F_pupil",
			"Shadow_R_F_snarl",
			"Shadow_R_F_tongue1Bone",
			"Shadow_R_F_tongue1Bone1",
			"Shadow_R_F_tongue1Bone2",
			"Shadow_R_Fpaw_innerBone",
			"Shadow_R_Fpaw_outerBone",
			"Shadow_R_FrontHeelBone",
			"Shadow_R_FrontShinBone",
			"Shadow_R_FrontShoulder",
			"Shadow_R_FrontThighBone",
			"Shadow_R_FrontTipBone",
			"Shadow_R_RearFemurBone",
			"Shadow_R_RearHeelBone",
			"Shadow_R_RearMetarsalBone",
			"Shadow_R_RearTibiaBone",
			"Shadow_R_RearTipBone",
			"Shadow_R_ShoulderPos",
			"Shadow_R_earBone",
			"Shadow_R_earBone1",
			"Shadow_R_earBone2",
			"Shadow_SpineControl",
			"Shadow_tailBone",
			"Shadow_tailBone1",
			"Shadow_tailBone2",
			"Shadow_tailBone3",
			"Shadow_tailBone4",
			"Shadow_tummyBoneBone",
			"Shadow_L_Eye", "Shadow_R_Eye",
			"Shadow_nose", "Shadow_jaw", "Shadow_belly",
			"Shadow_Tail", "Shadow_Spine",
			"Shadow_tongue1", "Shadow_tongue2", "Shadow_tongue3",
			"Shadow_top_teeth", "Shadow_bottom_teeth",
		]);
}
