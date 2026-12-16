using System;
using System.Collections.Generic;
using Godot;

namespace Refii.Core;

/// <summary>
/// Lossless cross-platform memory hygiene helpers: single-clip level entity animators,
/// releasing CPU mesh array copies after a region build completes, and dropping cloth part CPU copies.
/// </summary>
public static class Engine_MemoryHygiene
{
	/// <summary>
	/// Whether a level entity's animator keeps one clip rather than its default. Nothing in play
	/// plays that library (the guest's clips drive the rig), and one clip still binds the skin.
	/// </summary>
	public const bool LevelAnimatorOneClip = true;

	/// <summary>
	/// Once a region has loaded, drops the CPU copies of its scenery's meshes
	/// (<see cref="Refii.Models.Engine_MdlSurfaceArrays"/>).
	/// </summary>
	/// <remarks>
	/// They exist so a later reader need not stall on a GPU readback. A region's readers are its
	/// build (bakes, occluders, caster merges), and until the next region they sit cold. Characters'
	/// meshes are outside the region's tree and keep theirs: they are built from their sources in
	/// play. A reader that does come later, such as equipment sharing a prop's cached mesh, reads
	/// back once and is logged.
	/// </remarks>
	/// <param name="region">The loaded region's root.</param>
	internal static bool ShouldForgetStaticMesh(Mesh mesh)
	{
		if (mesh is not ArrayMesh am)
		{
			return true;
		}

		if (am.GetBlendShapeCount() > 0 || Refii.Models.Engine_MdlRig.TryFrom(am) is not null)
		{
			return false;
		}

		if (Engine_MemoryTier.EffectiveTier == MemoryTier.High)
		{
			string resourceName = am.ResourceName ?? string.Empty;
			string resourcePath = am.ResourcePath ?? string.Empty;
			if (resourceName.Equals("interior.mdl", StringComparison.OrdinalIgnoreCase) ||
				resourceName.Equals("exterior.mdl", StringComparison.OrdinalIgnoreCase) ||
				(resourcePath.Length > 0 && Refii.Level.Engine_LevelProps.IsUniqueEntityShellModel(resourcePath)))
			{
				return false;
			}
		}

		int surfaces = am.GetSurfaceCount();
		for (int s = 0; s < surfaces; s++)
		{
			if (Refii.Models.Engine_MdlSurfaceArrays.Skinned(am, s))
			{
				return false;
			}
		}

		return true;
	}

	/// <summary>
	/// Drops CPU surface arrays for a single static unrigged mesh when memory release is enabled.
	/// </summary>
	internal static bool TryForgetStaticMesh(Mesh mesh)
	{
		if (!Engine_MemoryTier.Wanted() || !ShouldForgetStaticMesh(mesh))
		{
			return false;
		}

		Refii.Models.Engine_MdlSurfaceArrays.Forget(mesh);
		return true;
	}

	/// <summary>
	/// Returns true when static region mesh CPU copies should be released after region load
	/// completes (on all RAM tiers once no during-load GPU bake is pending). Pure.
	/// </summary>
	public static bool ShouldReleaseStaticRegionMeshCopies(bool bakePending) => !bakePending;

	public static void ForgetMeshCopies(Node region)
	{
		if (!ShouldReleaseStaticRegionMeshCopies(Refii.Lighting.Engine_LevelShadowPrebuild.IsLoadBakePending))
		{
			return;
		}

		long started = System.Diagnostics.Stopwatch.GetTimestamp();
		var pending = new Stack<Node>();
		var seen = new HashSet<ulong>();
		pending.Push(region);
		int nodes = 0;
		while (pending.Count > 0)
		{
			Node node = pending.Pop();
			++nodes;
			Mesh? mesh = node switch
			{
				MeshInstance3D single => single.Mesh,
				MultiMeshInstance3D many => many.Multimesh?.Mesh,
				_ => null,
			};
			if (mesh is not null && seen.Add(mesh.GetInstanceId()) && ShouldForgetStaticMesh(mesh))
			{
				Refii.Models.Engine_MdlSurfaceArrays.Forget(mesh);
			}

			int children = node.GetChildCount();
			for (int i = 0; i < children; ++i)
			{
				pending.Push(node.GetChild(i));
			}
		}

		GD.Print($"[memory-release] dropped the CPU copies of {seen.Count} mesh(es) across {nodes} node(s) in " +
			$"{System.Diagnostics.Stopwatch.GetElapsedTime(started).TotalMilliseconds:0} ms");
	}

	/// <summary>
	/// Whether a resolved cloth source part's CPU surface arrays may be discarded after metadata capture.
	/// High-RAM systems and skinned/rigged meshes keep their CPU arrays so disarticulation and variant
	/// builders never stall on GPU readbacks.
	/// </summary>
	public static bool ShouldForgetClothPart(bool lowMemoryWanted, MemoryTier effectiveTier, bool isStaticUnrigged) =>
		lowMemoryWanted && effectiveTier != MemoryTier.High && isStaticUnrigged;

	/// <summary>
	/// A character's cloth part, through the prop cache without retaining its CPU arrays on
	/// low/medium-RAM systems when unrigged: cloth only reads metadata and surface sizes/materials.
	/// </summary>
	public static ArrayMesh? ResolveClothPart(string path)
	{
		ArrayMesh? part = Refii.Level.Engine_PropStreamer.Resolve(path);
		if (part is { } resolved &&
			ShouldForgetClothPart(Engine_MemoryTier.Wanted(), Engine_MemoryTier.EffectiveTier, ShouldForgetStaticMesh(resolved)))
		{
			Refii.Models.Engine_MdlSurfaceArrays.Forget(resolved);
		}

		return part;
	}
}
