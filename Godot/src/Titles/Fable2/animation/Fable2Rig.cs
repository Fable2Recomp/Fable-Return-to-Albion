using System;
using System.Buffers;
using System.Collections.Generic;

namespace Refii.Titles.Fable2;

using Refii.Animations;
using Refii.Models;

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

	private static readonly HashSet<string> DarkTongueTextureNames = new(StringComparer.OrdinalIgnoreCase)
	{
		"dlc_dalmation_neutral.tex",
		"dlc_dalmation_good.tex",
		"dlc_dalmation_evil.tex",
		"huskey_dlc.tex",
		"huskey_dlc_good.tex",
		"huskey_dlc_evil.tex",
	};

	/// <summary>
	/// Repairs authored back-tongue UVs on <c>DLC_Dalmation.mdl</c> and <c>DLC_Husky_Dog.mdl</c>,
	/// where rear tongue vertices (<c>v &gt; 0.5</c>) were left mapped inside the solid-black
	/// throat void (<c>(0.89..0.95, 0.89..0.91)</c>). Remaps only skin-weighted tongue vertices
	/// onto the base of the dedicated tongue UV island while leaving throat vertices dark.
	/// </summary>
	public override bool SanitizeAuthoredGeometry(MdlInfo info, IReadOnlyList<MdlGeometry> geometries)
	{
		if (info?.Bones is not { Count: > 0 } || geometries is null || geometries.Count == 0)
		{
			return false;
		}

		string rootName = info.Bones[0].Name;
		if (!string.Equals(rootName, "DLC_Dalmation_Rig_Asset", StringComparison.Ordinal) &&
			!string.Equals(rootName, "DLC_Husky_Dog_Rig_Asset", StringComparison.Ordinal))
		{
			return false;
		}

		int boneCount = info.Bones.Count;
		var isTongueBone = new bool[boneCount];
		bool anyTongueBone = false;
		for (int b = 0; b < boneCount; b++)
		{
			string boneName = info.Bones[b].Name;
			if (!string.IsNullOrEmpty(boneName) &&
				boneName.Contains("tongue", StringComparison.OrdinalIgnoreCase))
			{
				isTongueBone[b] = true;
				anyTongueBone = true;
			}
		}

		if (!anyTongueBone)
		{
			return false;
		}

		bool modified = false;
		for (int g = 0; g < geometries.Count; g++)
		{
			MdlGeometry geo = geometries[g];
			int vertexCount = geo.VertexCount;
			if (vertexCount <= 0 ||
				geo.Uvs.Length < vertexCount * 2 ||
				geo.Positions.Length < vertexCount * 3 ||
				geo.BoneIds.Length < vertexCount * 4 ||
				geo.BoneWeights.Length < vertexCount * 4)
			{
				continue;
			}

			float minZ = float.MaxValue;
			float maxZ = float.MinValue;
			int hitCount = 0;
			for (int v = 0; v < vertexCount; v++)
			{
				if (TongueBoneWeight(geo.BoneIds, geo.BoneWeights, v, boneCount, isTongueBone) <= 0.5f ||
					geo.Uvs[v * 2 + 1] <= 0.5f)
				{
					continue;
				}

				float z = geo.Positions[v * 3 + 2];
				if (z < minZ) minZ = z;
				if (z > maxZ) maxZ = z;
				hitCount++;
			}

			if (hitCount == 0)
			{
				continue;
			}

			float zSpan = maxZ - minZ;
			for (int v = 0; v < vertexCount; v++)
			{
				if (TongueBoneWeight(geo.BoneIds, geo.BoneWeights, v, boneCount, isTongueBone) <= 0.5f ||
					geo.Uvs[v * 2 + 1] <= 0.5f)
				{
					continue;
				}

				float x = geo.Positions[v * 3];
				float z = geo.Positions[v * 3 + 2];
				float tFront = zSpan > 1e-5f ? Math.Clamp((maxZ - z) / zSpan, 0f, 1f) : 0.5f;

				geo.Uvs[v * 2] = Math.Clamp(0.812f - x * 2.0f, 0.775f, 0.850f);
				geo.Uvs[v * 2 + 1] = Math.Clamp(0.016f + tFront * 0.024f, 0.016f, 0.040f);
				modified = true;
			}
		}

		return modified;
	}

	private static float TongueBoneWeight(
		int[] boneIds,
		float[] boneWeights,
		int vertexIndex,
		int boneCount,
		bool[] isTongueBone)
	{
		float sum = 0f;
		int bBase = vertexIndex * 4;
		for (int k = 0; k < 4; k++)
		{
			int bid = boneIds[bBase + k];
			if ((uint)bid < (uint)boneCount && isTongueBone[bid])
			{
				sum += boneWeights[bBase + k];
			}
		}

		return sum;
	}

	public override bool NeedsAuthoredTextureSanitization(string virtualPath)
	{
		return DarkTongueTextureNames.Contains(GetTextureFileName(virtualPath));
	}

	/// <summary>
	/// Repairs the crushed black tongue UV island (<c>u in [0.746, 0.874], v in [0.004, 0.135]</c>)
	/// on the six Fable II Dalmatian and Husky DLC diffuse textures while leaving modded bright-pink
	/// tongue textures untouched (<c>avgR &gt;= 105</c>).
	/// </summary>
	public override bool SanitizeAuthoredTextureRgba(
		string virtualPath,
		byte[] rgba,
		int width,
		int height)
	{
		string fileName = GetTextureFileName(virtualPath);
		if (!DarkTongueTextureNames.Contains(fileName) ||
			width < 32 ||
			height < 32 ||
			rgba is null ||
			rgba.Length < width * height * 4)
		{
			return false;
		}

		int x0 = Math.Clamp((int)MathF.Floor(0.746f * width), 0, width - 1);
		int x1 = Math.Clamp((int)MathF.Ceiling(0.874f * width) - 1, 0, width - 1);
		int y0 = Math.Clamp((int)MathF.Floor(0.004f * height), 0, height - 1);
		int y1 = Math.Clamp((int)MathF.Ceiling(0.135f * height) - 1, 0, height - 1);

		long interiorSumR = 0;
		int interiorCount = 0;
		for (int py = y0; py <= y1; py++)
		{
			float v = (py + 0.5f) / height;
			if (v < 0.03f || v > 0.08f)
			{
				continue;
			}

			for (int px = x0; px <= x1; px++)
			{
				float u = (px + 0.5f) / width;
				if (u < 0.78f || u > 0.84f)
				{
					continue;
				}

				interiorSumR += rgba[(py * width + px) * 4];
				interiorCount++;
			}
		}

		// Preserve community texture mods that already painted a natural bright tongue.
		if (interiorCount > 0 && (float)interiorSumR / interiorCount >= 105f)
		{
			return false;
		}

		int boxW = x1 - x0 + 1;
		int boxH = y1 - y0 + 1;
		float[] origLuma = ArrayPool<float>.Shared.Rent(boxW * boxH);
		try
		{
			for (int dy = 0; dy < boxH; dy++)
			{
				int py = y0 + dy;
				for (int dx = 0; dx < boxW; dx++)
				{
					int idx = (py * width + (x0 + dx)) * 4;
					origLuma[dy * boxW + dx] = 0.299f * rgba[idx] + 0.587f * rgba[idx + 1] + 0.114f * rgba[idx + 2];
				}
			}

			bool isEvil = fileName.Contains("_evil", StringComparison.OrdinalIgnoreCase);
			float baseR = isEvil ? 106f : 132f;
			float baseG = isEvil ? 48f : 68f;
			float baseB = isEvil ? 56f : 78f;
			float tipR = isEvil ? 146f : 178f;
			float tipG = isEvil ? 78f : 104f;
			float tipB = isEvil ? 86f : 112f;

			bool modified = false;
			for (int dy = 0; dy < boxH; dy++)
			{
				int py = y0 + dy;
				float v = (py + 0.5f) / height;
				if (v < 0.004f || v > 0.135f)
				{
					continue;
				}

				float tTip = Math.Clamp((v - 0.004f) / (0.135f - 0.004f), 0f, 1f);
				float rowR = baseR + (tipR - baseR) * tTip;
				float rowG = baseG + (tipG - baseG) * tTip;
				float rowB = baseB + (tipB - baseB) * tTip;

				for (int dx = 0; dx < boxW; dx++)
				{
					int px = x0 + dx;
					float u = (px + 0.5f) / width;
					if (u < 0.746f || u > 0.874f)
					{
						continue;
					}

					int idx = (py * width + px) * 4;
					float du = MathF.Abs(u - 0.812f) / 0.038f;
					float centerDip = MathF.Exp(-(du * du) * 3.5f);
					float creaseShade = 1.0f - 0.08f * centerDip;

					float microDetail = 0f;
					if (rgba[idx] > 20)
					{
						float sum = 0f;
						int n = 0;
						for (int oy = -1; oy <= 1; oy++)
						{
							int ny = dy + oy;
							if ((uint)ny >= (uint)boxH) continue;
							for (int ox = -1; ox <= 1; ox++)
							{
								int nx = dx + ox;
								if ((uint)nx >= (uint)boxW) continue;
								sum += origLuma[ny * boxW + nx];
								n++;
							}
						}

						if (n > 0)
						{
							microDetail = Math.Clamp((origLuma[dy * boxW + dx] - sum / n) * 0.5f, -10f, 10f);
						}
					}

					rgba[idx] = (byte)Math.Clamp((int)MathF.Round(rowR * creaseShade + microDetail), 0, 255);
					rgba[idx + 1] = (byte)Math.Clamp((int)MathF.Round(rowG * creaseShade + microDetail * 0.8f), 0, 255);
					rgba[idx + 2] = (byte)Math.Clamp((int)MathF.Round(rowB * creaseShade + microDetail * 0.8f), 0, 255);
					modified = true;
				}
			}

			return modified;
		}
		finally
		{
			ArrayPool<float>.Shared.Return(origLuma);
		}
	}

	private static string GetTextureFileName(string? virtualPath)
	{
		if (string.IsNullOrEmpty(virtualPath))
		{
			return string.Empty;
		}

		int sep = virtualPath.LastIndexOfAny(['/', '\\']);
		return sep >= 0 ? virtualPath[(sep + 1)..] : virtualPath;
	}
}
