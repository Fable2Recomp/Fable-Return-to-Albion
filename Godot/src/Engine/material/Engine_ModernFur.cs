using System;
using System.Collections.Generic;
using Godot;

namespace Refii.Models;

/// <summary>
/// The modern renderer's shell fur (the dog and the wolves): the furred surface drawn again once
/// per shell on our modernized groom shader (fur_shell.gdshader), lit by Godot's lights with
/// Marschner dual-lobe hair specular, deep scattering, tuft clumping, spring inertia, and <c>fur_quality</c> scaling.
/// </summary>
/// <remarks>
/// The shell mesh topology and per-vertex fur attributes (<c>COLOR.a</c> length share, <c>CUSTOM0</c>
/// root UV + comb drift) come from <see cref="Engine_ClassicFur.Shells"/>, while Modern mode binds
/// <see cref="Engine_ModernFurTexture"/> and <see cref="Engine_FurQuality"/> independently of
/// <see cref="Engine_ClassicFur"/> so Classic mode stays 100% untouched.
///
/// THE SHELLS FADE WITH THE BODY, A REMASTER CHOICE (the title's never do: Engine_EntityAppearance,
/// "THE FUR SHELLS FADE WITH THE BODY"). The shell node takes the body's Transparency, while the body
/// keeps its depth the chain also draws each shell's depth first (fur_shell_depth.gdshader, render
/// priority after the world's cutouts), so only the nearest surviving texel blends. At rest neither exists.
/// </remarks>
public static class Engine_ModernFur
{
    private const string ShaderPath = "res://src/Engine/material/fur_shell.gdshader";
    private const string DepthShaderPath = "res://src/Engine/material/fur_shell_depth.gdshader";
    private const int MaxCardShells = 10;

    private static readonly StringName ShellsName = "fur_shells";
    private static readonly StringName LengthName = "fur_length";
    private static readonly StringName LayerName = "fur_layer";
    private static readonly StringName OcclusionName = "fur_occlusion";
    private static readonly StringName FalloffName = "fur_falloff";
    private static readonly StringName CoatTexName = "fur_coat_tex";
    private static readonly StringName QualityTierName = "fur_quality_tier";
    private static readonly StringName CardModeName = "fur_card_mode";
    private static readonly StringName DisplacementName = "fur_displacement";
    private static readonly StringName AlbedoName = "albedo_tex";
    private static readonly StringName NormalName = "normal_tex";
    private static readonly StringName HasNormalName = "has_normal";
    private static readonly StringName OrmName = "orm_tex";
    private static readonly StringName HasOrmName = "has_orm";
    private static readonly StringName PbrName = "is_pbr";
    private static readonly StringName ProbeRName = "probe_r";
    private static readonly StringName ProbeGName = "probe_g";
    private static readonly StringName ProbeBName = "probe_b";
    private static readonly StringName LightmapColourName = "lightmap_colour";
    private static readonly StringName EntityTintName = "entity_tint";
    private static readonly StringName AmbientScaleName = "fable_ambient_scale";

    /// <summary>Frames between copies of the source's lighting uniforms.</summary>
    private const int ShareFrames = 15;

    private sealed class Furred
    {
        public required MeshInstance3D Source;
        public required MeshInstance3D Shell;
        public required ShaderMaterial[] Passes;
        public required ArrayMesh ShellMesh;
        public ArrayMesh? LastSourceMesh;
        public ShaderMaterial? LastSkin;
        public required float Length;
        public float Occlusion;
        public float Falloff;
        public bool HasFurMesh = true;
        public int Linked = -1;
        public int Stagger;
        public int LastShells = -1;
        public float LastLength = -1f;
        public bool SharedOnce;
        public bool LastHasProbe;
        public Vector4 LastProbeR;
        public Vector4 LastProbeG;
        public Vector4 LastProbeB;
        public Vector4 LastLightmapColour;
        public Vector4 LastEntityTint = Vector4.One;
        public float LastAmbientScale = -1f;
        /// <summary>Spring inertia state for world-space tip lag/bounce.</summary>
        public bool HasLastCenter;
        public Vector3 LastCenter;
        public Vector3 SmoothedVelocity;
        public Vector3 SpringOffset;
        public Vector3 LastDisplacement;
        /// <summary>The shell node's visibility: the source's colour pass is built (Engine_EntityAppearance.IsSubmitted).</summary>
        public bool Shown = true;
        /// <summary>The body's fade on the shell node (Engine_EntityAppearance.FadeOf).</summary>
        public float Transparency;
        /// <summary>Cached local AABB of Source so hot Pump avoids re-fetching mesh AABB.</summary>
        public Aabb LocalBounds;
        /// <summary>The body keeps its depth while faded: the chain draws the shells' depth first.</summary>
        public bool Depth;
        public bool LinkedDepth;
        /// <summary>The depth-only passes, one per shell; made at the first faded frame.</summary>
        public ShaderMaterial[]? DepthPasses;

        /// <summary>Optional secondary volumetric fur-card child (<c>Skin1</c> / <c>Fur1</c> / <c>wolf_fur3</c>).</summary>
        public MeshInstance3D? CardShell;
        public ShaderMaterial[]? CardPasses;
        public ShaderMaterial[]? CardDepthPasses;
        public ArrayMesh? CardShellMesh;
        public ShaderMaterial? LastCardSkin;
        public int CardSourceSurface = -1;
        public bool HasCardMesh;
        public int CardLinked = -1;
        public bool CardLinkedDepth;
        public int LastCardShells = -1;
        public float LastCardLength = -1f;
        public Vector3 LastCardDisplacement;
        public bool CardSharedOnce;
    }

    private static readonly object StateGate = new();
    private static readonly System.Collections.Concurrent.ConcurrentQueue<MeshInstance3D> Pending = new();
    private static readonly Dictionary<ulong, Furred> FurredById = new();
    private static readonly List<ulong> Gone = new();
    private static Shader? _shader;
    private static Shader? _depthShader;
    private static bool _depthTried;
    private static long _frame;
    private static ulong _lastTickUsec;
    private static bool _initialized;
    private static int _checkedGeneration = int.MinValue;
    private static FurQualityTier _currentQuality = FurQualityTier.Balanced;

    /// <summary>Active Modern fur quality tier resolved from <c>fur_quality</c>.</summary>
    public static FurQualityTier CurrentQuality
    {
        get
        {
            EnsureInitialized();
            return _currentQuality;
        }
    }

    private static void EnsureInitialized()
    {
        lock (StateGate)
        {
            if (_initialized)
            {
                return;
            }

            _initialized = true;
            _currentQuality = Engine_FurQuality.ResolveFromValues(
                Refii.Core.Engine_RefiiConfig.Read(out _),
                Refii.Core.Engine_Platform.IsMobileRenderer);
            _checkedGeneration = Refii.Core.Engine_Switches.Generation;

            Refii.Core.Engine_RefiiConfig.OnConfigChanged += static (name, _) =>
            {
                if (string.Equals(name, Engine_FurQuality.CVarName, StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(name, Refii.Launcher.Core.GraphicsPresets.Key, StringComparison.OrdinalIgnoreCase))
                {
                    lock (StateGate)
                    {
                        _checkedGeneration = int.MinValue;
                    }
                }
            };
        }
    }

    /// <summary>Refreshes <see cref="CurrentQuality"/> when <c>refii.toml</c> or a live CVar changes.</summary>
    public static void SyncConfigIfNeeded()
    {
        EnsureInitialized();
        int gen = Refii.Core.Engine_Switches.Generation;
        if (gen == System.Threading.Volatile.Read(ref _checkedGeneration))
        {
            return;
        }

        FurQualityTier next = Engine_FurQuality.ResolveFromValues(
            Refii.Core.Engine_RefiiConfig.Read(out _),
            Refii.Core.Engine_Platform.IsMobileRenderer);

        bool changed;
        lock (StateGate)
        {
            _checkedGeneration = gen;
            changed = next != _currentQuality;
            _currentQuality = next;
        }

        if (!changed)
        {
            return;
        }

        int tierValue = (int)next;
        foreach (Furred furred in FurredById.Values)
        {
            SetQualityTierOnPasses(furred.Passes, tierValue);
            SetQualityTierOnPasses(furred.DepthPasses, tierValue);
            SetQualityTierOnPasses(furred.CardPasses, tierValue);
            SetQualityTierOnPasses(furred.CardDepthPasses, tierValue);
        }
    }

    private static void SetQualityTierOnPasses(ShaderMaterial[]? passes, int tierValue)
    {
        if (passes is null)
        {
            return;
        }
        for (int i = 0; i < passes.Length; i++)
        {
            passes[i].SetShaderParameter(QualityTierName, tierValue);
        }
    }

    /// <summary>Furred instances, and the shells drawn on the last frame.</summary>
    public static (int Instances, int Shells) Counts
    {
        get
        {
            int shells = 0;
            foreach (Furred f in FurredById.Values)
            {
                shells += (f.Shown && f.HasFurMesh) ? Math.Max(f.Linked, 0) : 0;
                shells += (f.Shown && f.HasCardMesh) ? Math.Max(f.CardLinked, 0) : 0;
            }
            return (FurredById.Count, shells);
        }
    }

    private static ArrayMesh? SourceArrayMesh(MeshInstance3D mesh) =>
        Refii.Entities.Engine_BodyVariants.SourceMesh(mesh) as ArrayMesh;

    private static bool HasFurSource(ArrayMesh source) =>
        source.HasMeta(Engine_MdlMesh.FurMeta) || Engine_ModernFurSynthesizer.IsEligible(source);

    private static bool TryResolveShells(
        ArrayMesh source,
        out ArrayMesh shellMesh,
        out float length,
        out float occlusion,
        out float falloff,
        out ArrayMesh? cardShellMesh,
        out int cardSourceSurface)
    {
        if (source.HasMeta(Engine_MdlMesh.FurMeta) &&
            Engine_ClassicFur.Shells(source) is { } authoredShell &&
            source.GetMeta(Engine_MdlMesh.FurMeta).AsGodotArray() is { Count: > 0 } blocks &&
            blocks[0].AsGodotDictionary()["fur"].AsFloat32Array() is { Length: >= 17 } fur)
        {
            shellMesh = authoredShell;
            length = fur[8];
            occlusion = fur[9];
            falloff = fur[16];
            cardShellMesh = null;
            cardSourceSurface = -1;
            return true;
        }

        return Engine_ModernFurSynthesizer.TryGetOrBuild(
            source, out shellMesh, out length, out occlusion, out falloff, out cardShellMesh, out cardSourceSurface);
    }

    /// <summary>A lit instance; one whose mesh carries fur gets its shells at the next pump. Any thread.</summary>
    public static void Attach(GeometryInstance3D node)
    {
        if (!Engine_ClassicMaterial.Active && node is MeshInstance3D mesh && SourceArrayMesh(mesh) is { } source &&
            HasFurSource(source))
        {
            // Before the lighting this call precedes is written: Share reads it back (Engine_InstanceParams).
            Refii.Core.Engine_InstanceParams.Watch(mesh);
            Pending.Enqueue(mesh);
        }
    }

    /// <summary>Sets every furred instance's shells for the frame. Main thread, once a frame.</summary>
    public static void Pump(Camera3D camera)
    {
        SyncConfigIfNeeded();
        ++_frame;
        ulong nowUsec = Time.GetTicksUsec();
        float dt = _lastTickUsec == 0 ? 0f : Math.Clamp((nowUsec - _lastTickUsec) * 1e-6f, 0f, 0.05f);
        _lastTickUsec = nowUsec;

        while (Pending.TryDequeue(out MeshInstance3D? mesh))
        {
            AttachNow(mesh);
        }
        Gone.Clear();
        if (!GodotObject.IsInstanceValid(camera) || !camera.IsInsideTree())
        {
            return;
        }
        FurQualityTier quality = CurrentQuality;
        bool springEnabled = Engine_FurQuality.SpecFor(quality).EnableSpringMotion;
        float halfTan = MathF.Tan(Mathf.DegToRad(camera.Fov) * 0.5f);
        Vector3 eye = camera.GlobalPosition;
        foreach ((ulong id, Furred furred) in FurredById)
        {
            if (!GodotObject.IsInstanceValid(furred.Source) || !GodotObject.IsInstanceValid(furred.Shell))
            {
                Gone.Add(id);
                continue;
            }
            if (!furred.Source.IsInsideTree() || !furred.Source.IsVisibleInTree())
            {
                continue;
            }
            // Drawn while its colour pass is built, else not at all (the title's gate) — and never unhidden while frozen.
            bool shown = furred.HasFurMesh &&
                Refii.Entities.Engine_EntityAppearance.IsSubmitted(furred.Source) &&
                !Refii.Core.Engine_CullingAudit.IsNodeFrozenHidden(id);
            if (furred.Shown != shown || furred.Shell.Visible != shown)
            {
                furred.Shown = shown;
                furred.Shell.Visible = shown;
            }
            bool cardShown = shown && furred.HasCardMesh;
            if (furred.CardShell is { } cardToggle && GodotObject.IsInstanceValid(cardToggle) &&
                cardToggle.Visible != cardShown)
            {
                cardToggle.Visible = cardShown;
            }
            if (!shown)
            {
                furred.HasLastCenter = false;
                continue;
            }
            (float fade, bool depth) = Refii.Entities.Engine_EntityAppearance.FadeOf(furred.Source);
            if (furred.Transparency != fade)
            {
                furred.Transparency = fade;
                furred.Shell.Transparency = fade;
            }
            furred.Depth = depth && fade > 0f;
            if (furred.Shell.Layers != furred.Source.Layers)
            {
                furred.Shell.Layers = furred.Source.Layers;
            }
            Aabb localBox = furred.Source.CustomAabb.Size != Vector3.Zero
                ? furred.Source.CustomAabb
                : furred.LocalBounds;
            Aabb box = furred.Source.GlobalTransform * localBox;
            Vector3 center = box.GetCenter();
            float radius = box.Size.Length() * 0.5f;
            float d = MathF.Max((eye - center).Length() - radius, camera.Near);
            int n = Engine_FurQuality.ShellCountFor(quality, furred.Length, d, halfTan);
            // The shells are the node's: on split screen the nearer view's (the finer) count and length.
            for (int v = 0; v < Engine_ClassicViews.Count && Engine_ClassicViews.Count > 1; v++)
            {
                if (Engine_ClassicViews.Camera(v) is not { } view ||
                    !GodotObject.IsInstanceValid(view) ||
                    !view.IsInsideTree())
                {
                    continue;
                }
                float dv = MathF.Max((view.GlobalPosition - center).Length() - radius, view.Near);
                float tv = MathF.Tan(Mathf.DegToRad(view.Fov) * 0.5f);
                n = Math.Max(n, Engine_FurQuality.ShellCountFor(quality, furred.Length, dv, tv));
                d = MathF.Min(d, dv);
            }
            n = Math.Clamp(Engine_FurShells.Cap(n), 2, furred.Passes.Length + 1);
            if (furred.LastShells != n)
            {
                furred.LastShells = n;
                furred.Shell.SetInstanceShaderParameter(ShellsName, (float)n);
            }
            float reach = Engine_FurQuality.ComputeCoatReach(furred.Length, d);
            if (MathF.Abs(furred.LastLength - reach) > 1e-4f)
            {
                furred.LastLength = reach;
                furred.Shell.SetInstanceShaderParameter(LengthName, reach);
            }
            Vector3 disp = Vector3.Zero;
            if (springEnabled)
            {
                if (furred.HasLastCenter && dt > 0f)
                {
                    disp = Engine_FurQuality.StepInertia(
                        furred.LastCenter,
                        center,
                        dt,
                        reach,
                        ref furred.SmoothedVelocity,
                        ref furred.SpringOffset);
                }
                furred.LastCenter = center;
                furred.HasLastCenter = true;
            }
            else
            {
                furred.SmoothedVelocity = Vector3.Zero;
                furred.SpringOffset = Vector3.Zero;
                furred.HasLastCenter = false;
            }
            if ((disp - furred.LastDisplacement).LengthSquared() > 1e-8f)
            {
                furred.LastDisplacement = disp;
                furred.Shell.SetInstanceShaderParameter(DisplacementName, disp);
            }
            Link(furred, n - 1);
            if (furred.HasCardMesh && furred.CardShell is { } cardShell && GodotObject.IsInstanceValid(cardShell))
            {
                if (furred.CardShell.Transparency != fade)
                {
                    cardShell.Transparency = fade;
                }
                if (cardShell.Layers != furred.Source.Layers)
                {
                    cardShell.Layers = furred.Source.Layers;
                }
                int cn = Math.Clamp((n + 1) / 2, 3, MaxCardShells);
                if (furred.LastCardShells != cn)
                {
                    furred.LastCardShells = cn;
                    cardShell.SetInstanceShaderParameter(ShellsName, (float)cn);
                }
                if (MathF.Abs(furred.LastCardLength - reach) > 1e-4f)
                {
                    furred.LastCardLength = reach;
                    cardShell.SetInstanceShaderParameter(LengthName, reach);
                }
                if ((disp - furred.LastCardDisplacement).LengthSquared() > 1e-8f)
                {
                    furred.LastCardDisplacement = disp;
                    cardShell.SetInstanceShaderParameter(DisplacementName, disp);
                }
                LinkCard(furred, cn);
            }
            if ((_frame + furred.Stagger) % ShareFrames == 0)
            {
                Share(furred);
            }
        }
        foreach (ulong id in Gone)
        {
            FurredById.Remove(id);
        }
    }

    private static void AttachNow(MeshInstance3D mesh)
    {
        if (!GodotObject.IsInstanceValid(mesh) || SourceArrayMesh(mesh) is not { } source ||
            FurredById.ContainsKey(mesh.GetInstanceId()))
        {
            return;
        }
        if (!TryResolveShells(source, out ArrayMesh shellMesh, out float furLength, out float furOcclusion, out float furFalloff,
            out ArrayMesh? cardShellMesh, out int cardSourceSurface))
        {
            return;
        }
        _shader ??= Engine_ShaderVariant.UltraLow
            ? Engine_ShaderSpecialisation.Load(ShaderPath, new[] { "FABLE_LITE" }, GD.Load<Shader>(ShaderPath))
            : GD.Load<Shader>(ShaderPath);
        if (_shader is null)
        {
            return;
        }

        ShaderMaterial? skin = SkinOf(mesh, source, shellMesh);
        ShaderMaterial[] passes = CreateShellPasses(
            Engine_FurQuality.MaxUltraShells - 1,
            layerOffset: 1,
            cardMode: false,
            furOcclusion,
            furFalloff,
            skin);
        var shell = new MeshInstance3D
        {
            Name = "FurShells",
            Mesh = shellMesh,
            Skin = mesh.Skin,
            CastShadow = GeometryInstance3D.ShadowCastingSetting.Off,
            GIMode = mesh.GIMode,
            Layers = mesh.Layers,
            MaterialOverride = passes[0],
        };
        mesh.AddChild(shell);
        Refii.Entities.Engine_CharacterLevers.Shell(mesh, shell);
        if (mesh.GetNodeOrNull(mesh.Skeleton) is { } skeleton)
        {
            shell.Skeleton = shell.GetPathTo(skeleton);
        }
        var furred = new Furred
        {
            Source = mesh,
            Shell = shell,
            Passes = passes,
            ShellMesh = shellMesh,
            LastSourceMesh = source,
            LastSkin = skin,
            Length = furLength,
            Occlusion = furOcclusion,
            Falloff = furFalloff,
            LocalBounds = source.GetAabb(),
            Stagger = FurredById.Count % ShareFrames,
        };
        if (cardShellMesh is not null && cardSourceSurface >= 0)
        {
            EnsureCardShell(furred, source, cardShellMesh, cardSourceSurface);
        }
        Share(furred);
        FurredById[mesh.GetInstanceId()] = furred;
    }

    private static ShaderMaterial[] CreateShellPasses(
        int passCount,
        int layerOffset,
        bool cardMode,
        float occlusion,
        float falloff,
        ShaderMaterial? skin)
    {
        ImageTexture coatTex = Engine_ModernFurTexture.Get();
        int qualityTier = (int)CurrentQuality;
        var passes = new ShaderMaterial[passCount];
        for (int i = 0; i < passes.Length; i++)
        {
            var pass = new ShaderMaterial
            {
                Shader = _shader,
                RenderPriority = Engine_MdlMaterial.CutoutRenderPriority,
            };
            pass.SetShaderParameter(LayerName, i + layerOffset);
            pass.SetShaderParameter(CardModeName, cardMode);
            pass.SetShaderParameter(OcclusionName, occlusion);
            pass.SetShaderParameter(FalloffName, falloff);
            pass.SetShaderParameter(CoatTexName, coatTex);
            pass.SetShaderParameter(QualityTierName, qualityTier);
            if (skin is not null)
            {
                CopySkinParameters(pass, skin);
            }
            passes[i] = pass;
        }
        return passes;
    }

    private static void EnsureCardShell(Furred furred, ArrayMesh source, ArrayMesh cardShellMesh, int cardSourceSurface)
    {
        ShaderMaterial? cardSkin = SkinOf(furred.Source, source, cardShellMesh);
        if (furred.CardShell is null || !GodotObject.IsInstanceValid(furred.CardShell))
        {
            ShaderMaterial[] cardPasses = CreateShellPasses(
                MaxCardShells,
                layerOffset: 0,
                cardMode: true,
                furred.Occlusion,
                furred.Falloff,
                cardSkin);
            var cardShell = new MeshInstance3D
            {
                Name = "FurCardShells",
                Mesh = cardShellMesh,
                Skin = furred.Source.Skin,
                CastShadow = GeometryInstance3D.ShadowCastingSetting.Off,
                GIMode = furred.Source.GIMode,
                Layers = furred.Source.Layers,
                MaterialOverride = cardPasses[0],
            };
            furred.Source.AddChild(cardShell);
            Refii.Entities.Engine_CharacterLevers.Shell(furred.Source, cardShell);
            if (furred.Source.GetNodeOrNull(furred.Source.Skeleton) is { } skeleton)
            {
                cardShell.Skeleton = cardShell.GetPathTo(skeleton);
            }
            furred.CardShell = cardShell;
            furred.CardPasses = cardPasses;
        }
        else
        {
            furred.CardShell.Mesh = cardShellMesh;
            furred.CardShell.Skin = furred.Source.Skin;
            furred.CardShell.Skeleton = furred.Source.GetNodeOrNull(furred.Source.Skeleton) is { } skeleton
                ? furred.CardShell.GetPathTo(skeleton)
                : new NodePath();
            if (furred.CardPasses is not null)
            {
                for (int i = 0; i < furred.CardPasses.Length; i++)
                {
                    furred.CardPasses[i].SetShaderParameter(OcclusionName, furred.Occlusion);
                    furred.CardPasses[i].SetShaderParameter(FalloffName, furred.Falloff);
                }
            }
            SetDepthFalloff(furred.CardDepthPasses, furred.Falloff);
        }

        furred.HasCardMesh = true;
        furred.CardShellMesh = cardShellMesh;
        furred.CardSourceSurface = cardSourceSurface;
        furred.LastCardSkin = cardSkin;
        furred.LastCardShells = -1;
        furred.LastCardLength = -1f;
        furred.CardSharedOnce = false;
        Refii.Entities.Engine_HiddenClusters.SetFurCardSurfaces(furred.Source, UInt128.One << cardSourceSurface);
    }

    private static void ClearCardShell(Furred furred)
    {
        if (furred.CardSourceSurface >= 0)
        {
            Refii.Entities.Engine_HiddenClusters.SetFurCardSurfaces(furred.Source, UInt128.Zero);
        }
        furred.HasCardMesh = false;
        furred.CardSourceSurface = -1;
        furred.CardShellMesh = null;
        furred.LastCardSkin = null;
        if (furred.CardShell is { } cardShell && GodotObject.IsInstanceValid(cardShell))
        {
            cardShell.Visible = false;
        }
    }

    /// <summary>The skin material: the one the furred primitive's source surface draws with.</summary>
    private static ShaderMaterial? SkinOf(MeshInstance3D mesh, ArrayMesh source, ArrayMesh shellMesh)
    {
        if (!shellMesh.HasMeta(Engine_ClassicFur.SourceSurfacesMeta) ||
            shellMesh.GetMeta(Engine_ClassicFur.SourceSurfacesMeta).AsInt32Array() is not { Length: > 0 } surfaces)
        {
            return null;
        }
        int s = surfaces[0];
        Material? overrideMat = mesh.MaterialOverride;
        if (overrideMat is null && ReferenceEquals(mesh.Mesh, source))
        {
            overrideMat = mesh.GetSurfaceOverrideMaterial(s);
        }
        return (overrideMat ?? source.SurfaceGetMaterial(s)) as ShaderMaterial;
    }

    /// <summary>
    /// Chains the first <paramref name="count"/> shell passes, then, while the body keeps its
    /// depth, the same shells' depth passes.
    /// </summary>
    private static void Link(Furred furred, int count)
    {
        ShaderMaterial[]? depth = furred.Depth ? DepthPassesOf(furred) : null;
        if (furred.Linked == count && furred.LinkedDepth == (depth is not null))
        {
            return;
        }
        furred.Linked = count;
        furred.LinkedDepth = depth is not null;
        LinkPassChain(furred.Passes, depth, count);
    }

    private static void LinkCard(Furred furred, int count)
    {
        if (furred.CardPasses is null)
        {
            return;
        }
        ShaderMaterial[]? depth = furred.Depth ? CardDepthPassesOf(furred) : null;
        if (furred.CardLinked == count && furred.CardLinkedDepth == (depth is not null))
        {
            return;
        }
        furred.CardLinked = count;
        furred.CardLinkedDepth = depth is not null;
        LinkPassChain(furred.CardPasses, depth, count);
    }

    private static void LinkPassChain(ShaderMaterial[] passes, ShaderMaterial[]? depth, int count)
    {
        int priority = depth is null || Refii.Core.Engine_Platform.IsMobileRenderer
            ? Engine_MdlMaterial.CutoutRenderPriority
            : Refii.Entities.Engine_FadedCutouts.RaisedPriority;
        for (int i = 0; i < passes.Length; i++)
        {
            passes[i].RenderPriority = priority;
            passes[i].NextPass = i + 1 < count ? passes[i + 1]
                : i + 1 == count && depth is not null ? depth[0] : null;
            if (depth is not null)
            {
                depth[i].NextPass = i + 1 < count ? depth[i + 1] : null;
            }
        }
    }

    /// <summary>The shells' depth passes, each on its colour pass's layer and coat parameters.</summary>
    private static ShaderMaterial[]? DepthPassesOf(Furred furred) =>
        furred.DepthPasses ??= CreateDepthPasses(furred.Passes.Length, layerOffset: 1, cardMode: false, furred.Falloff, skin: null);

    private static ShaderMaterial[]? CardDepthPassesOf(Furred furred) =>
        furred.CardPasses is null
            ? null
            : furred.CardDepthPasses ??= CreateDepthPasses(
                furred.CardPasses.Length, layerOffset: 0, cardMode: true, furred.Falloff, furred.LastCardSkin);

    private static ShaderMaterial[]? CreateDepthPasses(
        int count, int layerOffset, bool cardMode, float falloff, ShaderMaterial? skin)
    {
        if (_depthShader is null && !_depthTried)
        {
            _depthTried = true;
            _depthShader = GD.Load<Shader>(DepthShaderPath);
        }
        if (_depthShader is null)
        {
            return null;
        }
        ImageTexture coatTex = Engine_ModernFurTexture.Get();
        int qualityTier = (int)CurrentQuality;
        var passes = new ShaderMaterial[count];
        for (int i = 0; i < passes.Length; i++)
        {
            var pass = new ShaderMaterial { Shader = _depthShader, RenderPriority = Refii.Entities.Engine_FadedCutouts.DepthPriority };
            pass.SetShaderParameter(LayerName, i + layerOffset);
            pass.SetShaderParameter(CardModeName, cardMode);
            pass.SetShaderParameter(FalloffName, falloff);
            pass.SetShaderParameter(CoatTexName, coatTex);
            pass.SetShaderParameter(QualityTierName, qualityTier);
            if (cardMode && skin is not null)
            {
                pass.SetShaderParameter(AlbedoName, skin.GetShaderParameter(AlbedoName));
            }
            passes[i] = pass;
        }
        return passes;
    }

    private static void SetDepthFalloff(ShaderMaterial[]? depthPasses, float falloff)
    {
        if (depthPasses is null)
        {
            return;
        }
        for (int i = 0; i < depthPasses.Length; i++)
        {
            depthPasses[i].SetShaderParameter(FalloffName, falloff);
        }
    }

    /// <summary>Copies albedo, normal, ORM, and PBR flags from the underlying skin surface onto a fur shell pass.</summary>
    private static void CopySkinParameters(ShaderMaterial pass, ShaderMaterial skin)
    {
        pass.SetShaderParameter(AlbedoName, skin.GetShaderParameter(AlbedoName));
        pass.SetShaderParameter(NormalName, skin.GetShaderParameter(NormalName));
        pass.SetShaderParameter(HasNormalName, skin.GetShaderParameter(HasNormalName));
        pass.SetShaderParameter(OrmName, skin.GetShaderParameter(OrmName));
        pass.SetShaderParameter(HasOrmName, skin.GetShaderParameter(HasOrmName));
        pass.SetShaderParameter(PbrName, skin.GetShaderParameter(PbrName));
        pass.SetShaderParameter(Engine_MdlMaterial.SurfaceWeatherResponseName, skin.GetShaderParameter(Engine_MdlMaterial.SurfaceWeatherResponseName));
    }

    /// <summary>Immediately synchronizes a furred instance's shells when its mesh, skeleton, or skin material morphs.</summary>
    public static void Refresh(MeshInstance3D? node)
    {
        if (Engine_ClassicMaterial.Active || node is null || !GodotObject.IsInstanceValid(node))
        {
            return;
        }

        if (FurredById.TryGetValue(node.GetInstanceId(), out Furred? furred))
        {
            if (GodotObject.IsInstanceValid(furred.Shell))
            {
                Share(furred, forceCopySkin: true);
            }
            return;
        }

        if (SourceArrayMesh(node) is { } source && HasFurSource(source))
        {
            Attach(node);
        }
    }

    /// <summary>The source's ambient probe, bake mode, skin maps and tint, onto the shells without calling GetInstanceShaderParameter.</summary>
    private static void Share(Furred furred, bool forceCopySkin = false)
    {
        ArrayMesh? currentSource = SourceArrayMesh(furred.Source);
        if (currentSource is not null && !ReferenceEquals(furred.LastSourceMesh, currentSource))
        {
            furred.LastSourceMesh = currentSource;
            if (TryResolveShells(currentSource, out ArrayMesh newShell, out float newLength, out float newOcclusion, out float newFalloff,
                out ArrayMesh? newCardShell, out int newCardSurface))
            {
                furred.HasFurMesh = true;
                furred.ShellMesh = newShell;
                furred.Shell.Mesh = newShell;
                furred.Shell.Skin = furred.Source.Skin;
                furred.Shell.Skeleton = furred.Source.GetNodeOrNull(furred.Source.Skeleton) is { } skeleton
                    ? furred.Shell.GetPathTo(skeleton)
                    : new NodePath();
                furred.Length = newLength;
                furred.Occlusion = newOcclusion;
                furred.Falloff = newFalloff;
                for (int i = 0; i < furred.Passes.Length; i++)
                {
                    furred.Passes[i].SetShaderParameter(OcclusionName, furred.Occlusion);
                    furred.Passes[i].SetShaderParameter(FalloffName, furred.Falloff);
                }
                SetDepthFalloff(furred.DepthPasses, furred.Falloff);
                furred.LastLength = -1f;
                if (newCardShell is not null && newCardSurface >= 0)
                {
                    EnsureCardShell(furred, currentSource, newCardShell, newCardSurface);
                }
                else
                {
                    ClearCardShell(furred);
                }
            }
            else
            {
                furred.HasFurMesh = false;
                furred.Shown = false;
                furred.Shell.Visible = false;
                ClearCardShell(furred);
            }
            furred.HasLastCenter = false;
            furred.SmoothedVelocity = Vector3.Zero;
            furred.SpringOffset = Vector3.Zero;
            furred.LocalBounds = currentSource.GetAabb();
            forceCopySkin = true;
        }

        if (furred.HasFurMesh && !ReferenceEquals(furred.Shell.Skin, furred.Source.Skin))
        {
            furred.Shell.Skin = furred.Source.Skin;
            furred.Shell.Skeleton = furred.Source.GetNodeOrNull(furred.Source.Skeleton) is { } skeleton
                ? furred.Shell.GetPathTo(skeleton)
                : new NodePath();
        }

        if (currentSource is not null)
        {
            ShaderMaterial? currentSkin = SkinOf(furred.Source, currentSource, furred.ShellMesh);
            if (currentSkin is not null && (forceCopySkin || !ReferenceEquals(currentSkin, furred.LastSkin)))
            {
                furred.LastSkin = currentSkin;
                for (int i = 0; i < furred.Passes.Length; i++)
                {
                    CopySkinParameters(furred.Passes[i], currentSkin);
                }
            }
        }

        if (furred.Shell.GIMode != furred.Source.GIMode)
        {
            furred.Shell.GIMode = furred.Source.GIMode;
        }

        MeshInstance3D? cardShell = furred.HasCardMesh && furred.CardShell is { } cs && GodotObject.IsInstanceValid(cs) ? cs : null;
        if (cardShell is not null)
        {
            if (!ReferenceEquals(cardShell.Skin, furred.Source.Skin))
            {
                cardShell.Skin = furred.Source.Skin;
                cardShell.Skeleton = furred.Source.GetNodeOrNull(furred.Source.Skeleton) is { } skeleton
                    ? cardShell.GetPathTo(skeleton)
                    : new NodePath();
            }
            if (currentSource is not null && furred.CardShellMesh is not null && furred.CardPasses is not null)
            {
                ShaderMaterial? currentCardSkin = SkinOf(furred.Source, currentSource, furred.CardShellMesh);
                if (currentCardSkin is not null && (forceCopySkin || !ReferenceEquals(currentCardSkin, furred.LastCardSkin)))
                {
                    furred.LastCardSkin = currentCardSkin;
                    for (int i = 0; i < furred.CardPasses.Length; i++)
                    {
                        CopySkinParameters(furred.CardPasses[i], currentCardSkin);
                    }
                    if (furred.CardDepthPasses is not null)
                    {
                        Variant cardAlbedo = currentCardSkin.GetShaderParameter(AlbedoName);
                        for (int i = 0; i < furred.CardDepthPasses.Length; i++)
                        {
                            furred.CardDepthPasses[i].SetShaderParameter(AlbedoName, cardAlbedo);
                        }
                    }
                }
            }
            if (cardShell.GIMode != furred.Source.GIMode)
            {
                cardShell.GIMode = furred.Source.GIMode;
            }
        }

        Refii.Lighting.Engine_LevelBakedLighting.ReadInstanceLighting(
            furred.Source,
            staticProp: false,
            out bool hasProbe,
            out Vector4 probeR,
            out Vector4 probeG,
            out Vector4 probeB,
            out Vector4 lightmapColour,
            out float ambientScale);

        bool needCardSync = cardShell is not null && !furred.CardSharedOnce;
        if (hasProbe && (!furred.LastHasProbe ||
            needCardSync ||
            furred.LastProbeR != probeR ||
            furred.LastProbeG != probeG ||
            furred.LastProbeB != probeB))
        {
            furred.LastHasProbe = true;
            furred.LastProbeR = probeR;
            furred.LastProbeG = probeG;
            furred.LastProbeB = probeB;
            SetProbeUniforms(furred.Shell, probeR, probeG, probeB);
            if (cardShell is not null)
            {
                SetProbeUniforms(cardShell, probeR, probeG, probeB);
            }
        }

        if (!furred.SharedOnce || needCardSync || furred.LastLightmapColour != lightmapColour)
        {
            furred.LastLightmapColour = lightmapColour;
            furred.Shell.SetInstanceShaderParameter(LightmapColourName, lightmapColour);
            cardShell?.SetInstanceShaderParameter(LightmapColourName, lightmapColour);
        }

        if (!furred.SharedOnce || needCardSync || MathF.Abs(furred.LastAmbientScale - ambientScale) > 1e-4f)
        {
            furred.LastAmbientScale = ambientScale;
            furred.Shell.SetInstanceShaderParameter(AmbientScaleName, ambientScale);
            cardShell?.SetInstanceShaderParameter(AmbientScaleName, ambientScale);
        }

        Vector4 tint = Refii.Entities.Engine_EntityAppearance.GetModernTint(furred.Source);
        if (!furred.SharedOnce || needCardSync || furred.LastEntityTint != tint)
        {
            furred.LastEntityTint = tint;
            furred.Shell.SetInstanceShaderParameter(EntityTintName, tint);
            cardShell?.SetInstanceShaderParameter(EntityTintName, tint);
        }

        furred.SharedOnce = true;
        if (cardShell is not null)
        {
            furred.CardSharedOnce = true;
        }
    }

    private static void SetProbeUniforms(MeshInstance3D target, Vector4 probeR, Vector4 probeG, Vector4 probeB)
    {
        target.SetInstanceShaderParameter(ProbeRName, probeR);
        target.SetInstanceShaderParameter(ProbeGName, probeG);
        target.SetInstanceShaderParameter(ProbeBName, probeB);
    }

    /// <summary>Drops all region-scoped Modern fur instances and queues on unload.</summary>
    public static void ClearRegionCaches()
    {
        FurredById.Clear();
        Engine_ModernFurSynthesizer.Clear();
        while (Pending.TryDequeue(out _)) { }
        Gone.Clear();
        _frame = 0;
        _lastTickUsec = 0;
    }
}
