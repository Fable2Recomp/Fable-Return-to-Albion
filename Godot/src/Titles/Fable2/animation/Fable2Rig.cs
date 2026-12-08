using System;
using System.Collections.Generic;

namespace Refii.Titles.Fable2;

using Refii.Animations;

/// <summary>
/// Fable 2's rigs to the shared code: its skeletons keep the <c>.mdl</c> bone names, so a role is
/// its <c>Shadow_*</c> name; its face is the guest's published pose; its partner is one record.
/// </summary>
public sealed class Fable2Rig : Engine_TitleRig
{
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
		RigRole.FaceRoot => "Shadow_FaceRoot",
		RigRole.LeftHeel => "Shadow_L_Heel",
		RigRole.RightHeel => "Shadow_R_Heel",
		RigRole.LeftFoot => "Shadow_L_Foot",
		RigRole.RightFoot => "Shadow_R_Foot",
		RigRole.LeftToeTip => "Shadow_L_Tip",
		RigRole.RightToeTip => "Shadow_R_Tip",
		RigRole.LeftToe => "Shadow_L_Toe",
		RigRole.RightToe => "Shadow_R_Toe",
		_ => null,
	};

	/// <summary>
	/// In the <c>.mdl</c> rigs (<c>CH_HeroMale_Morph_Body_Rig_Asset</c>) the face root is absent and
	/// the 62 facial bones (<c>Shadow_jaw</c>, <c>Shadow_m_mouth_*</c>, <c>Shadow_L_Eye</c>, ...) hang
	/// directly off <c>Shadow_Head</c>; attachment dummies (<c>Focal_*</c>, <c>Carry_*</c>,
	/// <c>FX_*</c>) and the hair, ponytail and ear chains are not facial.
	/// </summary>
	private static readonly FaceRig FacialBones = new(
		BonePrefix: "Shadow_",
		NonFacialBranches: new[] { "Ponytail", "Hair", "Ear" });

	public override FaceRig Face => FacialBones;

	/// <summary>`sub_82211660`: the top alone at 0.98333, the partner alone at 0.016667.</summary>
	public override float CrossfadeTopAlone => 0.98333f;

	public override float CrossfadePartnerAlone => 0.016667f;

	/// <summary>
	/// Repairs known authored rig export defects in shipped Fable II models after parsing.
	///
	/// Specifically, the shipped 2009 See the Future <c>DLC_Dalmation.mdl</c> exports leaf bone
	/// <c>Shadow_R_earBone2</c> with local rest quaternion <c>(0, +0.7071, 0, +0.7071)</c> (+90° Y)
	/// instead of <c>(0, -0.7071, 0, +0.7071)</c> (-90° Y) used by <c>Shadow_L_earBone2</c>,
	/// <c>NeutralDog.mdl</c>, <c>DLC_Husky_Dog.mdl</c>, <c>DLC_BloodHound.mdl</c>, and the shared
	/// runtime dog animations. Because the vertex skinning mesh is symmetric in rest pose, that 180°
	/// bind-pose sign flip twists the lower right ear upward/backward when any dog animation plays.
	/// </summary>
	public override bool SanitizeAuthoredRig(Refii.Models.MdlInfo info)
	{
		if (!info.HasBoneTransforms ||
			info.Bones.Count == 0 ||
			info.BoneTransforms.Count != info.Bones.Count ||
			!string.Equals(info.Bones[0].Name, "DLC_Dalmation_Rig_Asset", StringComparison.Ordinal))
		{
			return false;
		}

		int leftIdx = -1;
		int rightIdx = -1;
		for (int i = 0; i < info.Bones.Count; i++)
		{
			string name = info.Bones[i].Name;
			if (string.Equals(name, "Shadow_L_earBone2", StringComparison.Ordinal))
			{
				leftIdx = i;
			}
			else if (string.Equals(name, "Shadow_R_earBone2", StringComparison.Ordinal))
			{
				rightIdx = i;
			}
		}

		if (leftIdx < 0 || rightIdx < 0)
		{
			return false;
		}

		for (int i = 0; i < info.Bones.Count; i++)
		{
			if (info.Bones[i].ParentId == rightIdx)
			{
				return false;
			}
		}

		float[] ql = info.BoneTransforms[leftIdx];
		float[] qr = info.BoneTransforms[rightIdx];
		if (ql.Length < 4 || qr.Length < 4)
		{
			return false;
		}

		bool leftIsExpected =
			MathF.Abs(ql[0]) < 0.01f &&
			ql[1] < -0.5f &&
			MathF.Abs(ql[2]) < 0.01f &&
			ql[3] > 0.5f;
		bool rightIsFlipped =
			MathF.Abs(qr[0]) < 0.01f &&
			qr[1] > 0.5f &&
			MathF.Abs(qr[2]) < 0.01f &&
			qr[3] > 0.5f;
		if (!leftIsExpected || !rightIsFlipped)
		{
			return false;
		}

		qr[1] = -qr[1];
		return true;
	}
}
