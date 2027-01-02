namespace Refii.Core;

/// <summary>
/// Releases the caches that are scoped to a region but outlive it.
/// </summary>
/// <remarks>
/// EVERY ONE OF THESE WAS PROCESS-LIFETIME. Measured 2026-09-08 on a live session: 6.1 GB
/// resident with a further 3.5 GB in swap, of which roughly half was texture payload, and
/// 1,914 of the game's 1,935 packed material maps were resident at once — the whole game's
/// set, because nothing ever dropped the previous region's.
///
/// Each of these dictionaries is keyed by an asset path and holds the decoded or built result.
/// That is the right shape for a cache and the wrong shape for an owner, and none of them had
/// a caller for the clear they already defined.
///
/// Clearing removes cache references; it does not deterministically release native/GPU storage.
/// Materials and active callers retain borrowed resources. Region retirement waits for producers
/// and queued node deletion before clearing, then measures bounded collection and finalizer passes.
/// Never Dispose borrowed entries.
/// </remarks>
public static class Engine_LevelCaches
{
	/// <summary>Default cross-region texture cache budget in MB when <c>region_cache_budget_mb</c> is unset.</summary>
	public static int ResolveDefaultRegionCacheBudgetMb(bool isD3d12) => isD3d12 ? 256 : 512;

	/// <summary>
	/// The texture bytes to keep for the next region: at most <paramref name="budgetMb"/>, and no more
	/// than what the standing region left free of the graphics memory the system grants this process
	/// (<paramref name="videoMemoryFree"/>, null where it does not say). Past that grant the system moves
	/// memory to RAM, and what it picks can be the screen's own buffers, which are then drawn from
	/// there until something rebuilds them.
	/// </summary>
	public static long ResolveRegionCacheBudgetBytes(int budgetMb, long? videoMemoryFree) =>
		System.Math.Min(System.Math.Max(0, budgetMb) * 1024L * 1024L, videoMemoryFree ?? long.MaxValue);

	/// <summary>Drops every region-scoped cache. Idempotent.</summary>
	/// <param name="videoMemoryFree">The graphics memory still free while the region stood, null if unknown.</param>
	public static void ReleaseRegion(long? videoMemoryFree = null) => ReleaseRegion(Engine_MemoryTier.IsLowRam, videoMemoryFree);

	/// <summary>Drops every region-scoped cache, also permitting an actual desktop Godot lifecycle fixture.</summary>
	internal static void ReleaseRegion(bool lowRamClear, long? videoMemoryFree = null)
	{
		// Materials and prop meshes pin underlying textures and hold 64 KB-aligned D3D12 buffers,
		// so clear them unconditionally while retaining only hot raw textures within budget.
		Refii.Models.Engine_MdlMaterial.ClearSharedCache();
		Refii.Level.Engine_PropStreamer.ClearCache();
		Refii.Level.Engine_LevelProps.ClearTranslucentModelCache();
		Refii.Level.Engine_TranslucentSurfaceSplit.ClearCache();

		bool fullTextureClear;
		if (lowRamClear || Refii.Models.Engine_ClassicMaterial.Active)
		{
			fullTextureClear = true;
			Refii.Textures.Engine_TexLibrary.Clear();
		}
		else
		{
			int defaultBudgetMb = Engine_MemoryTier.EffectiveTier == MemoryTier.Medium
				? 256
				: ResolveDefaultRegionCacheBudgetMb(Refii.Textures.Engine_TextureUpload.IsD3D12Driver);
			int budgetMb = defaultBudgetMb;
			try
			{
				budgetMb = Refii.Core.Engine_RefiiConfig.Int(
					Refii.Core.Engine_RefiiConfig.Read(out _), "region_cache_budget_mb", defaultBudgetMb);
			}
			catch (System.Exception)
			{
				budgetMb = defaultBudgetMb;
			}

			long budgetBytes = ResolveRegionCacheBudgetBytes(budgetMb, videoMemoryFree);
			if (budgetBytes <= 0)
			{
				fullTextureClear = true;
				Refii.Textures.Engine_TexLibrary.Clear();
			}
			else
			{
				fullTextureClear = false;
				Refii.Textures.Engine_TexLibrary.TrimToBudget(budgetBytes);
			}
		}
		Refii.Level.Engine_LevelFx.ClearCaches();
		Refii.Level.Engine_TerrainSplatMaterial.ClearSharedCache();
		Refii.Lighting.Engine_LevelBakedLighting.ClearContainerCache();
		Refii.Lighting.Engine_LevelShadowMaps.Clear();
		Refii.Lighting.Engine_LevelAmbientOcclusion.Clear();
		Refii.Lighting.Engine_LevelStaticLighting.Clear();
		Refii.Models.Engine_ModelSelfAo.ClearMemoryCache();
		Refii.Fx.FableFx.ClearRegionCaches();
		Refii.Fx.Engine_FxMeshTwins.ClearRegionCaches();
		Refii.Entities.Engine_EntityHighlight.Forget();
		Refii.Entities.Engine_EntityAppearance.ForgetAll();
		Refii.Entities.Engine_EntitySkeleton.ClearTopologyCache();
		Refii.Entities.Engine_ShadowProxy.Forget();
		Refii.Level.Engine_PropShadow.Forget();
		Refii.Level.Engine_PropFarShading.Forget();
		Refii.Entities.Engine_CharacterLevers.Forget();
		Refii.Fx.Engine_FxLightLimit.Prune();
		Refii.Level.Engine_StaticHiZCuller.Clear();
		Refii.Level.Engine_GpuIndirectFoliage.Clear();
		Refii.Entities.Engine_StaticWorldRegistry.Clear();
		Refii.Core.Engine_CullingAudit.Clear();
		Refii.Core.Engine_VisibilityOracle.Clear();
		Refii.Entities.Engine_EntityAttachments.ClearCaches();
		if (fullTextureClear)
		{
			Refii.Hero.Engine_HeroTextureMorph.ReleaseRegionTextures();
		}
		else
		{
			Refii.Hero.Engine_HeroTextureMorph.TrimRegionTextures(retainCap: 32);
		}
		Refii.Ui.Engine_UiPresentationHost.ReleaseRegionTextures();
		Refii.Physics.Engine_ClothPieces.Invalidate();
		Refii.Lighting.Engine_LevelBakedLighting.ReleaseRegionReferences();
		Refii.Level.Engine_TreeCards.Forget();
		Refii.Host.HostBridge.ClearEntityTextureLayers();
		Refii.Lighting.Engine_ShadowReach.ClearCaches();
		Refii.Models.Engine_ClassicZones.Clear();
		Refii.Lighting.Engine_LightZones.Clear();
		Refii.Entities.Engine_HiddenClusters.Clear();
		Refii.Models.Engine_HostWind.Reset();
		Refii.Models.Engine_SceneWind.Reset();
		Refii.Models.Engine_ClassicFur.Clear();
		Refii.Fx.Engine_DisplacementMeshes.Clear();
		Refii.Level.Engine_CelestialElements.ClearTextures();
		Refii.Level.Engine_SkyOverlay.Clear();
		Refii.Level.Engine_ClassicSkyDome.Clear();
		Refii.Level.Engine_ClassicSkyElements.Clear();
		Refii.Level.Engine_Clouds.ClearDensityAlpha();
		Refii.Level.Engine_WaterMaterial.ClearRegionCaches();
		if (lowRamClear)
		{
			// Keep global spell recipe textures/meshes warm across desktop region swaps so first-cast VFX don't stall.
			Refii.Fx.Engine_FxRecipePieces.Clear();
		}
		Refii.Fx.Engine_ModernDecals.ClearTextures();
		Engine_NodeNames.Clear();
		Refii.Lighting.Engine_LevelLights.ClearHostRecords();
		Refii.Models.Engine_ClassicFxBoneRoots.Clear();
		Refii.Models.Engine_ClassicMaterial.ClearRegionCaches();
		Refii.Models.Engine_ClassicDisplacement.ClearRegionCaches();
		Refii.Lighting.Engine_DepthPrepassMarker.ClearRegionCaches();
		Refii.Fx.Engine_PostFxHalos.ClearRegionCaches();
		Refii.Models.Engine_ClassicTransfer.ClearRegionCaches();
		Refii.Fx.Engine_FxDepthReads.ClearRegionCaches();
		Refii.Level.Engine_ClassicRoofs.ClearRegionCaches();
		Refii.Lighting.Engine_LightShadowBudget.ClearRegionCaches();
		Refii.Fx.Engine_DisplacementGate.ClearRegionCaches();
		Refii.Models.Engine_ModernFur.ClearRegionCaches();
		Refii.Level.Engine_PropFade.ClearRegionCaches();
		Refii.Models.Engine_ClassicLitInstances.ClearRegionCaches();
		Refii.Models.Engine_ClassicCasters.Clear();
		Refii.Entities.Engine_ShadowSkeletons.ClearRegionCaches();
		Refii.Fx.Engine_FxPlayer.StopAll();
		Refii.Level.Engine_ClassicVistaMist.ClearRegionCaches();
		Refii.Level.Engine_ClassicVistaShadow.ClearRegionCaches();
		Refii.Level.Engine_ClassicWater.ClearRegionCaches();
		Refii.Entities.Engine_EntityHighlightLayer.ClearRegionCaches();
	}
}
