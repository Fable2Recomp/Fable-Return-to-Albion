using System;
using System.Collections.Generic;
using GdUnit4;
using Godot;
using Refii.Core;
using Refii.Entities;
using Refii.Game;
using Refii.Gdb;
using Refii.Host;
using Refii.Level;
using Refii.Lighting;
using Refii.Models;
using static GdUnit4.Assertions;

namespace Refii.Tests;

/// <summary>
/// Headless unit tests verifying cross-view <c>MaxDrawDistance &lt;= 0</c> resolution,
/// dynamic entity zero-draw gating, the 4 invisible-light archetypes, nodeless static
/// world ownership, and suppression of leaked guest flames on <c>MaxDrawDistance &lt;= 0</c>
/// + <c>ParticleAttacherComponent.InitialActive = 0</c> fixtures.
/// </summary>
[TestSuite]
public sealed class ZeroDrawDistancePropTests
{
    private static uint FloatBits(float v) => unchecked((uint)BitConverter.SingleToInt32Bits(v));

    [TestCase]
    public void GdbDrawSettings_CrossViewResolutionDistinguishesZeroFromInherited()
    {
        var baseDb = new GdbPatchDatabase();
        const uint baseGac = 0x10000001u;
        var baseGacRec = new GdbPatchEntry(baseGac, 0x01);
        baseGacRec.Properties.Add(new GdbPatchProperty(
            Engine_GdbDrawSettings.MaxDrawDistance, GdbFieldType.Float, FloatBits(64.0f)));
        baseDb.Entries.Add(baseGacRec);

        const uint zeroGacTemplate = 0x10000002u;
        var zeroGacTemplateRec = new GdbPatchEntry(zeroGacTemplate, 0x01);
        zeroGacTemplateRec.Properties.Add(new GdbPatchProperty(
            Engine_GdbDrawSettings.MaxDrawDistance, GdbFieldType.Float, FloatBits(0.0f)));
        baseDb.Entries.Add(zeroGacTemplateRec);

        const uint bridgeTemplate = 0x10000003u;
        var bridgeTemplateRec = new GdbPatchEntry(bridgeTemplate, 0x01);
        bridgeTemplateRec.Properties.Add(new GdbPatchProperty(
            GdbHash.GraphicAppearanceComponent, GdbFieldType.Reference, zeroGacTemplate));
        baseDb.Entries.Add(bridgeTemplateRec);

        var levelDb = new GdbPatchDatabase();

        // 1. Candle with local MaxDrawDistance = 0.0 overriding base 64.0.
        const uint candleGac = 0x20000001u;
        var candleGacRec = new GdbPatchEntry(candleGac, 0x01);
        candleGacRec.Properties.Add(new GdbPatchProperty(GdbView.HashParent, GdbFieldType.Reference, baseGac));
        candleGacRec.Properties.Add(new GdbPatchProperty(
            Engine_GdbDrawSettings.MaxDrawDistance, GdbFieldType.Float, FloatBits(0.0f)));
        levelDb.Entries.Add(candleGacRec);

        const uint candleEnt = 0x20000010u;
        var candleEntRec = new GdbPatchEntry(candleEnt, 0x01);
        candleEntRec.Properties.Add(new GdbPatchProperty(
            GdbHash.GraphicAppearanceComponent, GdbFieldType.Reference, candleGac));
        levelDb.Entries.Add(candleEntRec);

        // 2. Visible prop whose local GAC omits MaxDrawDistance and inherits 64.0 from globals.gdb.
        const uint lampGac = 0x20000002u;
        var lampGacRec = new GdbPatchEntry(lampGac, 0x01);
        lampGacRec.Properties.Add(new GdbPatchProperty(GdbView.HashParent, GdbFieldType.Reference, baseGac));
        levelDb.Entries.Add(lampGacRec);

        const uint lampEnt = 0x20000020u;
        var lampEntRec = new GdbPatchEntry(lampEnt, 0x01);
        lampEntRec.Properties.Add(new GdbPatchProperty(
            GdbHash.GraphicAppearanceComponent, GdbFieldType.Reference, lampGac));
        levelDb.Entries.Add(lampEntRec);

        // 3. InvisibleBridge_Simple inheriting GAC with MaxDrawDistance = 0.0 via parent chain.
        const uint bridgeEnt = 0x20000030u;
        var bridgeEntRec = new GdbPatchEntry(bridgeEnt, 0x01);
        bridgeEntRec.Properties.Add(new GdbPatchProperty(GdbView.HashParent, GdbFieldType.Reference, bridgeTemplate));
        levelDb.Entries.Add(bridgeEntRec);

        // 4. Marker/trigger with no GraphicAppearanceComponent.
        const uint triggerEnt = 0x20000040u;
        levelDb.Entries.Add(new GdbPatchEntry(triggerEnt, 0x01));

        byte[] baseBytes = GdbWriter.Serialize(baseDb);
        byte[] levelBytes = GdbWriter.Serialize(levelDb);
        AssertThat(GdbView.TryParse(baseBytes, out GdbView baseView, out _)).IsTrue();
        AssertThat(GdbView.TryParse(levelBytes, out GdbView levelView, out _)).IsTrue();
        var views = new[] { levelView, baseView };

        AssertThat(Engine_GdbDrawSettings.IsZeroDrawDistance(views, candleEnt)).IsTrue();
        AssertThat(Engine_GdbDrawSettings.TryRead(views, candleEnt, out GdbDrawSettings candleSettings)).IsTrue();
        AssertThat(candleSettings.HasMaxDrawDistance).IsTrue();
        AssertThat(candleSettings.MaxDrawDistance).IsEqual(0.0f);

        AssertThat(Engine_GdbDrawSettings.IsZeroDrawDistance(views, lampEnt)).IsFalse();
        AssertThat(Engine_GdbDrawSettings.TryRead(views, lampEnt, out GdbDrawSettings lampSettings)).IsTrue();
        AssertThat(lampSettings.HasMaxDrawDistance).IsTrue();
        AssertThat(lampSettings.MaxDrawDistance).IsEqual(64.0f);

        AssertThat(Engine_GdbDrawSettings.IsZeroDrawDistance(views, bridgeEnt)).IsTrue();
        AssertThat(Engine_GdbDrawSettings.IsZeroDrawDistance(views, triggerEnt)).IsFalse();
    }

    [TestCase]
    public void LevelLights_ClassifiesFourZeroDrawLightArchetypesCorrectly()
    {
        string? prevEnv = System.Environment.GetEnvironmentVariable("REFII_LIGHTING_MODEL");
        System.Environment.SetEnvironmentVariable("REFII_LIGHTING_MODEL", "modern");
        Engine_LevelFx.ClearCaches();
        try
        {
            var db = new GdbPatchDatabase();

            const uint zeroGac = 0x30000001u;
            var zeroGacRec = new GdbPatchEntry(zeroGac, 0x01);
            zeroGacRec.Properties.Add(new GdbPatchProperty(
                Engine_GdbDrawSettings.MaxDrawDistance, GdbFieldType.Float, FloatBits(0.0f)));
            db.Entries.Add(zeroGacRec);

            const uint visibleGac = 0x30000002u;
            var visibleGacRec = new GdbPatchEntry(visibleGac, 0x01);
            visibleGacRec.Properties.Add(new GdbPatchProperty(
                Engine_GdbDrawSettings.MaxDrawDistance, GdbFieldType.Float, FloatBits(30.0f)));
            db.Entries.Add(visibleGacRec);

            const string candleModel = "Art/Environment/Shared assets/Lights/Candle_with_LightComp.mdl";
            Engine_LevelFx.InjectGmdForTesting(candleModel, Engine_GmdSkeleton.CreateForTesting(
                names: Array.Empty<string>(),
                parents: Array.Empty<int>(),
                locals: Array.Empty<Transform3D>(),
                attachments: new[]
                {
                    new GmdAttachment(Engine_LevelLights.LightDummy, new Transform3D(Basis.Identity, new Vector3(0f, 0.3f, 0f)), -1),
                    new GmdAttachment("Prop.FX.Particle.FX_Candle_Flame_01.par", new Transform3D(Basis.Identity, new Vector3(0f, 0.3f, 0f)), -1),
                }));

            const uint pacInactive = 0x30000003u;
            var pacInactiveRec = new GdbPatchEntry(pacInactive, 0x01);
            pacInactiveRec.Properties.Add(new GdbPatchProperty(Engine_LevelFx.InitialActiveHash, GdbFieldType.Bool, 0u));
            pacInactiveRec.Properties.Add(new GdbPatchProperty(Engine_LevelFx.ParticleEmitter, GdbFieldType.String, 0x6E4BB265u));
            db.Entries.Add(pacInactiveRec);

            const uint pacActive = 0x30000004u;
            var pacActiveRec = new GdbPatchEntry(pacActive, 0x01);
            pacActiveRec.Properties.Add(new GdbPatchProperty(Engine_LevelFx.InitialActiveHash, GdbFieldType.Bool, 1u));
            pacActiveRec.Properties.Add(new GdbPatchProperty(Engine_LevelFx.ParticleEmitter, GdbFieldType.String, 0x6E4BB265u));
            db.Entries.Add(pacActiveRec);

            const uint pointLightComp = 0x30000005u;
            var pointLightRec = new GdbPatchEntry(pointLightComp, 0x01);
            pointLightRec.Properties.Add(new GdbPatchProperty(Engine_LevelLights.LightType, GdbFieldType.Enum, Engine_LevelLights.LightTypePoint));
            pointLightRec.Properties.Add(new GdbPatchProperty(Engine_LevelLights.Range, GdbFieldType.Float, FloatBits(11.7f)));
            pointLightRec.Properties.Add(new GdbPatchProperty(Engine_LevelLights.Intensity, GdbFieldType.Float, FloatBits(0.8f)));
            db.Entries.Add(pointLightRec);

            const uint spotNoShadowComp = 0x30000006u;
            var spotNoShadowRec = new GdbPatchEntry(spotNoShadowComp, 0x01);
            spotNoShadowRec.Properties.Add(new GdbPatchProperty(Engine_LevelLights.LightType, GdbFieldType.Enum, Engine_LevelLights.LightTypeSpot));
            spotNoShadowRec.Properties.Add(new GdbPatchProperty(Engine_LevelLights.Range, GdbFieldType.Float, FloatBits(18.0f)));
            spotNoShadowRec.Properties.Add(new GdbPatchProperty(Engine_LevelLights.Intensity, GdbFieldType.Float, FloatBits(1.2f)));
            spotNoShadowRec.Properties.Add(new GdbPatchProperty(Engine_LevelLights.HalfAngleDegrees, GdbFieldType.Float, FloatBits(35.0f)));
            spotNoShadowRec.Properties.Add(new GdbPatchProperty(Engine_LevelLights.CastShadows, GdbFieldType.Bool, 0u));
            db.Entries.Add(spotNoShadowRec);

            const uint spotShadowComp = 0x30000007u;
            var spotShadowRec = new GdbPatchEntry(spotShadowComp, 0x01);
            spotShadowRec.Properties.Add(new GdbPatchProperty(Engine_LevelLights.LightType, GdbFieldType.Enum, Engine_LevelLights.LightTypeSpot));
            spotShadowRec.Properties.Add(new GdbPatchProperty(Engine_LevelLights.Range, GdbFieldType.Float, FloatBits(12.0f)));
            spotShadowRec.Properties.Add(new GdbPatchProperty(Engine_LevelLights.Intensity, GdbFieldType.Float, FloatBits(4.0f)));
            spotShadowRec.Properties.Add(new GdbPatchProperty(Engine_LevelLights.HalfAngleDegrees, GdbFieldType.Float, FloatBits(55.0f)));
            spotShadowRec.Properties.Add(new GdbPatchProperty(Engine_LevelLights.CastShadows, GdbFieldType.Bool, 1u));
            db.Entries.Add(spotShadowRec);

            const uint arch1MoonCandle = 0x40000001u;
            const uint arch2FlameBowl = 0x40000002u;
            const uint arch3SpotSoft = 0x40000003u;
            const uint arch4SpotShadow = 0x40000004u;
            const uint visibleCandle = 0x40000005u;

            void AddEntity(uint hash, uint gac, uint lightComp, uint pac)
            {
                var e = new GdbPatchEntry(hash, 0x01);
                e.Properties.Add(new GdbPatchProperty(GdbHash.GraphicAppearanceComponent, GdbFieldType.Reference, gac));
                e.Properties.Add(new GdbPatchProperty(Engine_LevelLights.GraphicAppearanceLightComponent, GdbFieldType.Reference, lightComp));
                if (pac != 0u)
                {
                    e.Properties.Add(new GdbPatchProperty(Engine_LevelFx.ParticleAttacherComponent, GdbFieldType.Reference, pac));
                }
                db.Entries.Add(e);
            }

            AddEntity(arch1MoonCandle, zeroGac, pointLightComp, pacInactive);
            AddEntity(arch2FlameBowl, zeroGac, pointLightComp, pacActive);
            AddEntity(arch3SpotSoft, zeroGac, spotNoShadowComp, pacInactive);
            AddEntity(arch4SpotShadow, zeroGac, spotShadowComp, pacInactive);
            AddEntity(visibleCandle, visibleGac, pointLightComp, pacActive);

            byte[] bytes = GdbWriter.Serialize(db);
            AssertThat(GdbView.TryParse(bytes, out GdbView view, out _)).IsTrue();

            var placements = new List<GdbPlacement>
            {
                new() { Hash = arch1MoonCandle, EntityName = "Candle_with_LightComp", X = 10f, Y = 10f, Z = 10f },
                new() { Hash = arch2FlameBowl, EntityName = "RITCAVBrazierWall_34", X = 20f, Y = 10f, Z = 10f },
                new() { Hash = arch3SpotSoft, EntityName = "InvisibleSpotLight", X = 30f, Y = 10f, Z = 10f },
                new() { Hash = arch4SpotShadow, EntityName = "BrazierWall1_Spotlight_Yellow_2", X = 40f, Y = 10f, Z = 10f },
                new() { Hash = visibleCandle, EntityName = "Candle_with_LightComp", X = 50f, Y = 10f, Z = 10f },
            };
            var modelPaths = new Dictionary<uint, string>
            {
                [arch1MoonCandle] = candleModel,
                [arch2FlameBowl] = candleModel,
                [arch3SpotSoft] = candleModel,
                [arch4SpotShadow] = candleModel,
                [visibleCandle] = candleModel,
            };

            var hosts = new HashSet<uint>();
            List<Engine_LevelLights.ResolvedLightInstance> resolved = Engine_LevelLights.ResolvePlacements(
                view, new List<GdbView>(), placements, modelPaths, hosts, out _, out _);
            AssertThat(resolved.Count).IsEqual(5);

            // Archetype 1: invisible candle mood point light -> floating ambient, no host entry, soft-core active.
            var r1 = resolved.Find(r => r.Entity == arch1MoonCandle);
            AssertThat(r1.Light.IsFloatingAmbient).IsTrue();
            AssertThat(r1.Light.CastShadows).IsFalse();
            AssertThat(hosts.Contains(arch1MoonCandle)).IsFalse();
            Engine_LevelLights.ComputeSoftCoreRadii(r1.Light.Range, isSpot: false, r1.Light.IsFloatingAmbient, 1.0f, out float s1, out float v1);
            AssertThat(s1 > 0f && v1 > 0f).IsTrue();

            // Archetype 2: invisible-mesh active fire bowl -> physical flame-backed light, zero soft-core, no mesh host.
            var r2 = resolved.Find(r => r.Entity == arch2FlameBowl);
            AssertThat(r2.Light.IsFloatingAmbient).IsFalse();
            AssertThat(hosts.Contains(arch2FlameBowl)).IsFalse();
            Engine_LevelLights.ComputeSoftCoreRadii(r2.Light.Range, isSpot: false, r2.Light.IsFloatingAmbient, 1.0f, out float s2, out float v2);
            AssertThat(s2).IsEqual(0f);
            AssertThat(v2).IsEqual(0f);

            // Archetype 3: invisible non-shadow spotlight -> Spot + floating ambient soft-core.
            var r3 = resolved.Find(r => r.Entity == arch3SpotSoft);
            AssertThat(r3.Light.Type).IsEqual(Engine_LevelLights.LightTypeSpot);
            AssertThat(r3.Light.IsFloatingAmbient).IsTrue();
            AssertThat(r3.Light.CastShadows).IsFalse();
            AssertThat(hosts.Contains(arch3SpotSoft)).IsFalse();
            Engine_LevelLights.ComputeSoftCoreRadii(r3.Light.Range, isSpot: true, r3.Light.IsFloatingAmbient, 1.0f, out float s3, out float v3);
            AssertThat(s3 > 0f && v3 > 0f).IsTrue();

            // Archetype 4: invisible shadow-casting spotlight -> Spot + floating soft-core AND dynamic entity shadow mask preserved.
            var r4 = resolved.Find(r => r.Entity == arch4SpotShadow);
            AssertThat(r4.Light.Type).IsEqual(Engine_LevelLights.LightTypeSpot);
            AssertThat(r4.Light.IsFloatingAmbient).IsTrue();
            AssertThat(r4.Light.CastShadows).IsTrue();
            AssertThat(hosts.Contains(arch4SpotShadow)).IsFalse();
            uint mask4 = Engine_LevelLights.CasterMaskOf(includeDynamicEntities: !r4.Light.IsFloatingAmbient || r4.Light.CastShadows);
            AssertThat((mask4 & Engine_LevelLights.EntityCasterLayerMask) != 0u).IsTrue();

            // Normal visible candle -> physical light AND stays in hosts.
            var r5 = resolved.Find(r => r.Entity == visibleCandle);
            AssertThat(r5.Light.IsFloatingAmbient).IsFalse();
            AssertThat(hosts.Contains(visibleCandle)).IsTrue();
        }
        finally
        {
            Engine_LevelFx.ClearCaches();
            System.Environment.SetEnvironmentVariable("REFII_LIGHTING_MODEL", prevEnv);
        }
    }

    [TestCase]
    public void GameEntities_IsZeroDrawDistanceHiddenHandlesRuntimeTransitions()
    {
        AssertThat(GameEntities.IsZeroDrawDistanceHidden(isPrincipal: false, hasDrawRange: true, drawDistance: 0.0f)).IsTrue();
        AssertThat(GameEntities.IsZeroDrawDistanceHidden(isPrincipal: false, hasDrawRange: true, drawDistance: -5.0f)).IsTrue();
        AssertThat(GameEntities.IsZeroDrawDistanceHidden(isPrincipal: true, hasDrawRange: true, drawDistance: 0.0f)).IsFalse();
        AssertThat(GameEntities.IsZeroDrawDistanceHidden(isPrincipal: false, hasDrawRange: false, drawDistance: 0.0f)).IsFalse();
        AssertThat(GameEntities.IsZeroDrawDistanceHidden(isPrincipal: false, hasDrawRange: true, drawDistance: 30.0f)).IsFalse();
        AssertThat(GameEntities.IsZeroDrawDistanceHidden(isPrincipal: false, hasDrawRange: true, drawDistance: float.NaN)).IsFalse();
    }

    [TestCase]
    public void LevelFx_SuppressesLeakedGuestFlameOnlyForZeroDrawInactiveLights()
    {
        const uint zeroDrawCandleHash = 0x67227D85u;
        const uint visibleQuestBrazierHash = 0x55667788u;
        const uint flameHash = 0x6E4BB265u;
        var candlePos = new Vector3(-371.236f, 42.900f, 270.682f);
        var brazierPos = new Vector3(10.0f, 2.0f, 10.0f);

        Engine_LevelFx.ClearLevelFx();
        try
        {
            Engine_LevelFx.RegisterHostOwnedPlacementForTest(
                zeroDrawCandleHash, flameHash, candlePos, initialActive: false, suppressGuestWhenInactive: true);
            Engine_LevelFx.RegisterHostOwnedPlacementForTest(
                visibleQuestBrazierHash, flameHash, brazierPos, initialActive: false, suppressGuestWhenInactive: false);

            // Leaked guest flame on static zero-draw candle -> suppressed.
            AssertThat(GameFx.ShouldSuppressAsHostOwnedLevelFx(
                flameHash, attachedEntity: 0x42001000u, ownerRecordHash: 0x99999999u,
                hasWorldOrigin: true, candlePos, attachedIsDynamic: false, ownerIsDynamic: false)).IsTrue();

            // Carried torch near that same spot -> preserved.
            AssertThat(GameFx.ShouldSuppressAsHostOwnedLevelFx(
                flameHash, attachedEntity: 0x42002000u, ownerRecordHash: 0x99999999u,
                hasWorldOrigin: true, candlePos, attachedIsDynamic: true, ownerIsDynamic: false)).IsFalse();

            // If script activates the record later, still suppressed (handled by host node).
            Engine_LevelFx.SetRecordFxActive(zeroDrawCandleHash, true);
            AssertThat(GameFx.ShouldSuppressAsHostOwnedLevelFx(
                flameHash, attachedEntity: 0x42001000u, ownerRecordHash: 0x99999999u,
                hasWorldOrigin: true, candlePos, attachedIsDynamic: false, ownerIsDynamic: false)).IsTrue();

            // Visible quest brazier with InitialActive=false -> guest flame preserved until script lights it.
            AssertThat(GameFx.ShouldSuppressAsHostOwnedLevelFx(
                flameHash, attachedEntity: 0x42003000u, ownerRecordHash: 0x99999999u,
                hasWorldOrigin: true, brazierPos, attachedIsDynamic: false, ownerIsDynamic: false)).IsFalse();
        }
        finally
        {
            Engine_LevelFx.ClearLevelFx();
        }
    }

    [TestCase]
    public void StaticWorldRegistry_NodelessZeroDrawRecordOwnsAndHandlesEventsSafely()
    {
        const uint zeroDrawHash = 0x67227D85u;
        Engine_StaticWorldRegistry.Clear();
        try
        {
            Engine_StaticWorldRegistry.BeginRegion("Wraithmarsh");
            Engine_StaticWorldRegistry.RegisterStaticSingle(
                zeroDrawHash, node: null, layerHash: 0x67E6B60Fu, standing: Transform3D.Identity);

            AssertThat(Engine_StaticWorldRegistry.HasRecord(zeroDrawHash)).IsTrue();
            AssertThat(Engine_StaticWorldRegistry.IsOwnedByStaticWorld(zeroDrawHash)).IsTrue();
            AssertThat(Engine_StaticWorldRegistry.ShouldDeferDynamicCreation(zeroDrawHash, isPrincipal: false)).IsTrue();
            AssertThat(Engine_StaticWorldRegistry.ShouldDeferDynamicCreation(zeroDrawHash, isPrincipal: true)).IsFalse();

            Engine_StaticWorldRegistry.PackOwnedRecordsAndPositions(out uint[] keys, out float[] xyz);
            AssertThat(keys.Length).IsEqual(1);
            AssertThat(keys[0]).IsEqual(zeroDrawHash);
            AssertThat(float.IsNaN(xyz[0])).IsTrue();
            AssertThat(float.IsNaN(xyz[1])).IsTrue();
            AssertThat(float.IsNaN(xyz[2])).IsTrue();

            var events = new HostBridge.StaticWorldEvent[]
            {
                new()
                {
                    Kind = (byte)HostBridge.StaticWorldEventKind.StaticAppearanceChanged,
                    RecordHash = zeroDrawHash,
                    Param0 = 0x112233FFu,
                    Param1 = FloatBits(1.0f),
                    Param2 = FloatBits(1.0f),
                    Param3 = FloatBits(1.0f),
                    Param4 = 0xFFFFFFFFu,
                },
                new()
                {
                    Kind = (byte)HostBridge.StaticWorldEventKind.EntityBecameDynamic,
                    RecordHash = zeroDrawHash,
                },
            };
            int applied = Engine_StaticWorldRegistry.ApplyEvents(events);
            AssertThat(applied).IsEqual(2);
            AssertThat(Engine_StaticWorldRegistry.IsOwnedByStaticWorld(zeroDrawHash)).IsFalse();
        }
        finally
        {
            Engine_StaticWorldRegistry.Clear();
        }
    }
}
