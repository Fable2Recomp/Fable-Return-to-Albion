using System;
using System.Collections.Generic;
using System.Linq;
using Godot;

namespace Refii.Models;

/// <summary>The mobile lite variant's model shaders (Engine_ShaderVariant, Engine_ShaderSpecialisation).</summary>
public static partial class Engine_MdlMaterial
{
    /// <summary>
    /// What the lite variant needs to know about a built material to pick its shader build — the
    /// specular map, the cube, authored PBR — as bits (1, 2, 4), and for its specialised builds
    /// (Engine_ShaderSpecialisation) the flags it sets once and never again: <see cref="FactNormal"/>,
    /// <see cref="FactEmission"/>, <see cref="FactOrm"/>, <see cref="FactPremultiplied"/>,
    /// <see cref="FactGrassBend"/>, kept per pass. Meta rather than a parameter
    /// read: an unset parameter's read is a round trip to the render thread. Set only under
    /// <c>shader_variant = "lite"</c>, and copied with the material into a translucent second pass.
    /// </summary>
    private static StringName LiteFactsMeta => LiteFactsMetaHolder.Name;

    private static class LiteFactsMetaHolder
    {
        public static readonly StringName Name = "lite_variant_facts";
    }

    private const int FactNormal = 8, FactEmission = 16, FactOrm = 32, FactPremultiplied = 64, FactGrassBend = 128;

    /// <summary>The vegetation flags `lite_vegetation_folds` folds (Engine_ShaderSpecialisation.VegetationDefines).</summary>
    internal const int FactFoliage = 256, FactGrass = 512, FactFoliageNormals = 1024;

    /// <summary>A character's two-sided pass drawn with back faces culled (Engine_CharacterCull).</summary>
    private const int FactCullBack = 2048;

    /// <summary>A character's pass on its own build (Engine_CharacterShading).</summary>
    internal const int FactCharacter = 4096;

    /// <summary>A pass with its alpha scissor on (cut-outs: leaf cards, railings, panes); Engine_VertexLitProps leaves it per-pixel.</summary>
    internal const int FactAlphaCut = 8192;

    /// <summary>A translucent (blended) pass; Engine_FlatCutouts leaves it its own light.</summary>
    internal const int FactBlended = 16384;

    /// <summary>A pass of a model with skinned parts (MdlInfo.SkinnedCount: a character), whatever the character
    /// settings; the props' lighting shortcuts (Engine_VertexLitProps, Engine_FlatCutouts) leave it alone.</summary>
    internal const int FactSkinned = 32768;

    /// <summary>The authored-PBR bit, the third of the shader-build bits above.</summary>
    private const int FactPbr = 4;

    /// <summary>A pass of a model with a glass surface (`is_glass = true`).</summary>
    internal const int FactGlass = 65536;

    /// <summary>Sets or clears fact bits on a pass.</summary>
    private static void SetFacts(ShaderMaterial pass, int bits, bool on)
    {
        if (pass.HasMeta(LiteFactsMeta))
        {
            int facts = pass.GetMeta(LiteFactsMeta).AsInt32();
            pass.SetMeta(LiteFactsMeta, on ? facts | bits : facts & ~bits);
        }
    }

    /// <summary>
    /// Starts a fresh modern material's facts from the maps it binds, for both Full and Lite
    /// variants; the ORM's bits follow through <see cref="SetFacts"/> where one is bound.
    /// </summary>
    private static void CaptureLiteFacts(
        ShaderMaterial result, Texture? specular, Texture? envmap, Texture? normal, Texture? emissive)
    {
        result.SetMeta(LiteFactsMeta,
            (specular is not null ? 1 : 0) | (envmap is not null ? 2 : 0) |
            (normal is not null ? FactNormal : 0) | (emissive is not null ? FactEmission : 0));
    }

    /// <summary>
    /// The fallback's lite build of <paramref name="family"/>, or null under "full". No textures: no specular colour, so the
    /// lite set's no-specular build draws it exactly.
    /// </summary>
    private static Shader? LiteFallbackShader(string family) =>
        Engine_ShaderVariant.ModelPath(family, false, false, false, false) is { } lite
            ? Engine_ShaderSpecialisation.Load(lite, null, LoadShared(lite))
            : null;

    private static readonly object FullWeatherGate = new();
    private static readonly List<WeakReference<ShaderMaterial>> FullSpecialisedPasses = new();
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<ShaderMaterial, object?> FullTrackedPasses = new();
    private static readonly object FullTrackedMarker = new();
    private static int _fullPruneWatermark = 256;
    private static bool _fullWeatherHooked;
    private static (bool SurfaceWeather, bool CloudShadows) _lastFullWeatherFlags;

    private static void EnsureFullWeatherHook()
    {
        if (Refii.Core.Engine_AppRoot.IsTestHost)
        {
            return;
        }

        lock (FullWeatherGate)
        {
            if (_fullWeatherHooked)
            {
                return;
            }

            _fullWeatherHooked = true;
            _lastFullWeatherFlags = Engine_ShaderSpecialisation.ReadDynamicWeatherFlags();
            Refii.Core.Engine_RefiiConfig.OnConfigChanged += static (name, _) =>
            {
                if (Engine_ShaderSpecialisation.IsDynamicWeatherConfigKey(name))
                {
                    Callable.From(RefreshFullWeatherSpecialisations).CallDeferred();
                }
            };
        }
    }

    private static void TrackFullPass(ShaderMaterial pass)
    {
        lock (FullWeatherGate)
        {
            if (FullTrackedPasses.TryGetValue(pass, out _))
            {
                return;
            }

            FullTrackedPasses.Add(pass, FullTrackedMarker);
            if (FullSpecialisedPasses.Count >= _fullPruneWatermark)
            {
                for (int i = FullSpecialisedPasses.Count - 1; i >= 0; i--)
                {
                    if (!FullSpecialisedPasses[i].TryGetTarget(out _))
                    {
                        FullSpecialisedPasses.RemoveAt(i);
                    }
                }

                _fullPruneWatermark = Math.Max(256, FullSpecialisedPasses.Count * 2);
            }

            FullSpecialisedPasses.Add(new WeakReference<ShaderMaterial>(pass));
        }
    }

    private static void RefreshFullWeatherSpecialisations()
    {
        if (Engine_ShaderVariant.Lite)
        {
            return;
        }

        (bool surfaceWeather, bool cloudShadows) next = Engine_ShaderSpecialisation.ReadDynamicWeatherFlags();
        bool modernOnly = Engine_ShaderSpecialisation.IsModernOnlySession();
        List<ShaderMaterial> live;
        lock (FullWeatherGate)
        {
            if (next == _lastFullWeatherFlags)
            {
                return;
            }

            _lastFullWeatherFlags = next;
            live = new List<ShaderMaterial>(FullSpecialisedPasses.Count);
            for (int i = FullSpecialisedPasses.Count - 1; i >= 0; i--)
            {
                if (FullSpecialisedPasses[i].TryGetTarget(out ShaderMaterial? pass))
                {
                    live.Add(pass);
                }
                else
                {
                    FullSpecialisedPasses.RemoveAt(i);
                }
            }
        }

        foreach (ShaderMaterial pass in live)
        {
            ApplyFullSpecialisationToPass(pass, next.surfaceWeather, next.cloudShadows, modernOnly);
        }
    }

    /// <summary>Loads the common lossless Full specialised shaders on startup to avoid mid-play stalls.</summary>
    private static void WarmFullShaders()
    {
        if (Engine_ShaderVariant.Lite)
        {
            return;
        }

        EnsureFullWeatherHook();
        (bool surfaceWeather, bool cloudShadows) = Engine_ShaderSpecialisation.ReadDynamicWeatherFlags();
        bool modernOnly = Engine_ShaderSpecialisation.IsModernOnlySession();
        bool ormEnabled = Refii.Textures.Engine_TexSettings.OrmEnabled;

        ReadOnlySpan<(string Path, bool Normal, bool Specular, bool Orm, bool Emission, bool Envmap, bool Glass, bool FoliageNormals)> common =
        [
            (Engine_ShaderFamily.StandardCulledPath, true, true, ormEnabled, false, false, false, false),
            (Engine_ShaderFamily.StandardCulledPath, true, true, ormEnabled, false, true, false, false),
            (Engine_ShaderFamily.StandardCulledPath, true, true, ormEnabled, true, false, false, false),
            (Engine_ShaderFamily.StandardCulledPath, true, true, ormEnabled, true, true, false, false),
            (Engine_ShaderFamily.StandardCulledPath, true, false, ormEnabled, false, false, false, false),
            (Engine_ShaderFamily.StandardCulledPath, false, true, ormEnabled, false, false, false, false),
            (Engine_ShaderFamily.StandardCulledPath, false, false, false, false, false, false, false),
            (Engine_ShaderFamily.StandardPath, true, true, ormEnabled, false, false, false, false),
            (Engine_ShaderFamily.StandardPath, true, true, ormEnabled, false, true, false, false),
            (Engine_ShaderFamily.StandardPath, true, true, ormEnabled, true, true, false, false),
            (Engine_ShaderFamily.StandardPath, false, false, false, false, false, false, false),
            (Engine_ShaderFamily.StandardCutoutCulledPath, true, true, ormEnabled, false, false, false, false),
            (Engine_ShaderFamily.StandardCutoutCulledPath, true, true, ormEnabled, false, false, false, true),
            (Engine_ShaderFamily.StandardTranslucentPath, true, true, ormEnabled, false, false, false, false),
            (Engine_ShaderFamily.StandardTranslucentPath, true, true, ormEnabled, false, true, true, false),
            (Engine_ShaderFamily.StandardTranslucentCulledPath, true, true, ormEnabled, false, true, true, false),
            (Engine_ShaderFamily.StandardTreePath, true, false, false, false, false, false, false),
            (Engine_ShaderFamily.StandardTreePath, true, false, false, false, false, false, true),
            (Engine_ShaderFamily.StandardWindPath, true, false, false, false, false, false, false),
        ];

        foreach ((string path, bool normal, bool specular, bool orm, bool emission, bool envmap, bool glass, bool foliageNormals) in common)
        {
            bool tree = path == Engine_ShaderFamily.StandardTreePath;
            bool grass = path == Engine_ShaderFamily.StandardWindPath;
            bool foliage = tree || path == Engine_ShaderFamily.StandardCutoutCulledPath;
            var facts = new Engine_ShaderSpecialisation.FullMaterialFacts(
                Pbr: false,
                Orm: orm,
                Emission: emission,
                Premultiplied: false,
                NormalMap: normal,
                GrassBend: false,
                Specular: specular,
                Envmap: envmap,
                Glass: glass,
                Foliage: foliage && !grass,
                Grass: grass,
                FoliageNormals: foliageNormals,
                Tree: tree);
            _ = Engine_ShaderSpecialisation.Load(
                path,
                Engine_ShaderSpecialisation.FullDefines(facts, surfaceWeather, cloudShadows, modernOnly),
                LoadShared(path));
        }
    }

    /// <summary>Loads the lite model shaders this process can use (WarmShaders); nothing under "full".</summary>
    private static void WarmLiteShaders()
    {
        if (Engine_ShaderVariant.Lite)
        {
            foreach (string lite in Engine_ShaderVariant.ActiveVariantPaths)
            {
                if (!Engine_ShaderVariant.IsTerrainSplat(lite))
                {
                    LoadShared(lite);
                }
            }
        }
    }

    /// <summary>
    /// Moves a finished modern material, and its next passes, onto the lite build of the shader it
    /// ended up with (after the wind, tree and vegetation swaps). A no-op under "full".
    /// </summary>
    private static void ApplyShaderVariant(Material built, Refii.Models.MdlInfo info)
    {
        if (!Engine_ShaderVariant.Lite)
        {
            return;
        }

        bool vegetation = IsVegetationDrawPath(info);
        bool foliage = vegetation && info.MeshKind == 1;
        bool grass = vegetation && info.MeshKind == 4;
        for (Material? pass = built; pass is ShaderMaterial shaded; pass = shaded.NextPass)
        {
            if (shaded.Shader is not { } current || !shaded.HasMeta(LiteFactsMeta))
            {
                continue;
            }

            int facts = shaded.GetMeta(LiteFactsMeta).AsInt32();
            SetFacts(shaded, FactSkinned, info.SkinnedCount != 0);
            string currentPath = Engine_ShaderSpecialisation.PathOf(current);
            if (currentPath == Engine_ShaderFamily.StandardCutoutCulledPath)
            {
                SetFacts(shaded, FactCullBack, true);
                currentPath = Engine_ShaderFamily.StandardPath;
            }
            else if (currentPath == Engine_ShaderFamily.StandardTranslucentCulledPath)
            {
                SetFacts(shaded, FactCullBack, true);
                currentPath = Engine_ShaderFamily.StandardTranslucentPath;
            }
            else if (Engine_CharacterCull.For(info) &&
                currentPath is Engine_ShaderFamily.StandardPath or Engine_ShaderFamily.StandardTranslucentPath)
            {
                SetFacts(shaded, FactCullBack, true);
            }

            if (Engine_CharacterShading.For(info) &&
                currentPath is Engine_ShaderFamily.StandardPath or Engine_ShaderFamily.StandardCulledPath
                    or Engine_ShaderFamily.StandardTranslucentPath)
            {
                SetFacts(shaded, FactCharacter, true);
            }

            if (Engine_ShaderVariant.ModelPath(
                    currentPath,
                    specularMap: (facts & 1) != 0 && !grass,
                    envmap: (facts & 2) != 0,
                    pbr: (facts & 4) != 0,
                    foliage) is { } path &&
                LoadShared(path) is { } lite)
            {
                shaded.Shader = lite;
            }
        }
    }

    private static bool HasExplicitCullBackFact(Material built)
    {
        for (Material? pass = built; pass is ShaderMaterial shaded; pass = shaded.NextPass)
        {
            if (shaded.HasMeta(LiteFactsMeta) && (shaded.GetMeta(LiteFactsMeta).AsInt32() & FactCullBack) != 0)
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Moves a finished lite material's passes onto their specialised builds
    /// (Engine_ShaderSpecialisation): the same wrapper with code compiled out that this material,
    /// or this process's settings, prove dead. A no-op unless a specialisation key is on.
    /// </summary>
    private static void ApplySpecialisation(Material built)
    {
        // The opaque pass's draw order class (Engine_MobileOpaqueOrder); a no-op outside Mobile renderer or while its key is 0.
        Engine_MobileOpaqueOrder.Model(built);
        if (!Engine_ShaderVariant.Lite)
        {
            EnsureFullWeatherHook();
            (bool surfaceWeather, bool cloudShadows) = Engine_ShaderSpecialisation.ReadDynamicWeatherFlags();
            bool modernOnly = Engine_ShaderSpecialisation.IsModernOnlySession();
            for (Material? pass = built; pass is ShaderMaterial shaded; pass = shaded.NextPass)
            {
                if (ApplyFullSpecialisationToPass(shaded, surfaceWeather, cloudShadows, modernOnly))
                {
                    TrackFullPass(shaded);
                }
            }

            return;
        }

        if (!Engine_ShaderSpecialisation.Any && !HasExplicitCullBackFact(built))
        {
            return;
        }

        for (Material? pass = built; pass is ShaderMaterial shaded; pass = shaded.NextPass)
        {
            if (shaded.Shader is not { } current || !shaded.HasMeta(LiteFactsMeta))
            {
                continue;
            }

            string path = Engine_ShaderSpecialisation.PathOf(current);
            if (Engine_ShaderVariant.FullPathOf(path) == path)
            {
                continue;
            }

            if (Engine_ShaderSpecialisation.Load(path, SpecialisationDefines(shaded, path), LoadShared(path)) is { } special)
            {
                shaded.Shader = special;
            }
        }
    }

    private static bool ApplyFullSpecialisationToPass(ShaderMaterial shaded, bool surfaceWeather, bool cloudShadows, bool modernOnly)
    {
        if (shaded.Shader is not { } current || !shaded.HasMeta(LiteFactsMeta))
        {
            return false;
        }

        string path = Engine_ShaderSpecialisation.PathOf(current);
        if (!Engine_ShaderVariant.IsFullModelPath(path))
        {
            return false;
        }

        int facts = shaded.GetMeta(LiteFactsMeta).AsInt32();
        var fullFacts = new Engine_ShaderSpecialisation.FullMaterialFacts(
            Pbr: (facts & FactPbr) != 0,
            Orm: (facts & FactOrm) != 0,
            Emission: (facts & FactEmission) != 0,
            Premultiplied: (facts & FactPremultiplied) != 0,
            NormalMap: (facts & FactNormal) != 0,
            GrassBend: (facts & FactGrassBend) != 0,
            Specular: (facts & 1) != 0,
            Envmap: (facts & 2) != 0,
            Glass: (facts & FactGlass) != 0,
            Foliage: (facts & FactFoliage) != 0,
            Grass: (facts & FactGrass) != 0,
            FoliageNormals: (facts & FactFoliageNormals) != 0,
            Tree: path == Engine_ShaderFamily.StandardTreePath);
        string[] defines = Engine_ShaderSpecialisation.FullDefines(fullFacts, surfaceWeather, cloudShadows, modernOnly);
        if (Engine_ShaderSpecialisation.Load(path, defines, LoadShared(path)) is { } special)
        {
            shaded.Shader = special;
        }

        return true;
    }

    /// <summary>
    /// The props' lighting shortcuts a pass with these facts takes: `lite_vertex_lit_props` for a prop that is not
    /// foliage, cut out, grass or a character's, `lite_flat_cutouts` for a prop's foliage or cut-out pass that is not
    /// blended, grass or a character's. A character is any skinned model's pass, whatever its own settings. Also
    /// `android_cutout_depth_prepass`'s marker (Engine_MobileCutoutPrepass.Marks). Pure.
    /// </summary>
    private static string[] PropLightingDefines(string path, int facts, bool vertexLitOn, bool flatCutoutsOn, bool cutoutPrepassOn,
        Engine_MobileCutoutPrepass.Scope cutoutPrepassScope)
    {
        bool cutout = (facts & (FactFoliage | FactAlphaCut)) != 0;
        bool grass = (facts & FactGrass) != 0;
        bool character = (facts & (FactCharacter | FactSkinned)) != 0;
        var defines = new List<string>(1);
        if (Engine_VertexLitProps.Marks(path, foliage: cutout, grass: grass, character: character, on: vertexLitOn))
        {
            defines.Add(Engine_VertexLitProps.Define);
        }

        if (Engine_VertexLitProps.Marks(
                path,
                foliage: cutout,
                grass: grass,
                character: character && !Engine_ShaderVariant.UltraLow,
                on: Engine_VertexLitProps.NoSpecularOn) &&
            (facts & FactPbr) == 0)
        {
            defines.Add(Engine_VertexLitProps.NoSpecularDefine);
        }

        if (Engine_FlatCutouts.Marks(path, cutout: cutout, blended: (facts & FactBlended) != 0, grass: grass, character: character, on: flatCutoutsOn) ||
            Engine_FlatCutouts.MarksSwaying(path, cutout: cutout, blended: (facts & FactBlended) != 0, grass: grass, character: character, on: Engine_FlatCutouts.SwayingOn))
        {
            defines.Add(Engine_FlatCutouts.Define);
        }

        if (Engine_MobileCutoutPrepass.Marks(path, cutout: cutout, grass: grass, blended: (facts & FactBlended) != 0, character: character,
                on: cutoutPrepassOn, scope: cutoutPrepassScope))
        {
            defines.Add(Engine_MobileCutoutPrepass.Define);
        }

        return defines.ToArray();
    }

    /// <summary>The defines this material's own facts allow (Engine_ShaderSpecialisation.FoldDefines).</summary>
    private static IEnumerable<string> SpecialisationDefines(ShaderMaterial pass, string path)
    {
        int facts = pass.GetMeta(LiteFactsMeta).AsInt32();

        // `android_cutout_depth_prepass`'s census of what its marking reached (logcat; nothing while the key is off).
        Engine_MobileCutoutPrepass.Note(path, cutout: (facts & (FactFoliage | FactAlphaCut)) != 0,
            grass: (facts & FactGrass) != 0, blended: (facts & FactBlended) != 0,
            character: (facts & (FactCharacter | FactSkinned)) != 0);
        return SpecialisationDefines(facts, path,
            Engine_VertexLitProps.On, Engine_FlatCutouts.On,
            Engine_MobileCutoutPrepass.On, Engine_MobileCutoutPrepass.ChosenScope);
    }

    /// <summary>The defines a pass with these facts allows, with the props' lighting shortcuts and the cut-out pre-pass as given.</summary>
    internal static IEnumerable<string> SpecialisationDefines(int facts, string path, bool vertexLitOn, bool flatCutoutsOn, bool cutoutPrepassOn = false,
        Engine_MobileCutoutPrepass.Scope cutoutPrepassScope = Engine_MobileCutoutPrepass.Scope.All)
    {
        string[] vegetation = Engine_ShaderSpecialisation.VegetationFolds
            ? Engine_ShaderSpecialisation.VegetationDefines(
                foliage: (facts & FactFoliage) != 0,
                grass: (facts & FactGrass) != 0,
                foliageNormals: (facts & FactFoliageNormals) != 0,
                tree: Engine_ShaderVariant.FullPathOf(path) == Engine_ShaderFamily.StandardTreePath)
            : Array.Empty<string>();
        if ((facts & FactCullBack) != 0)
        {
            vegetation = [.. vegetation, Engine_CharacterCull.Define];
        }

        // `lite_vertex_lit_props`, `lite_flat_cutouts` and `android_cutout_depth_prepass`.
        vegetation = [.. vegetation, .. PropLightingDefines(path, facts, vertexLitOn, flatCutoutsOn, cutoutPrepassOn, cutoutPrepassScope)];

        // A character's build (`android_character_lite` and its neighbours), and with the exact set at least the
        // folds that split no build: a character's builds are its own already.
        Engine_ShaderSpecialisation.FoldScope scope = Engine_ShaderSpecialisation.MaterialFoldScope;
        if ((facts & FactCharacter) != 0)
        {
            vegetation = [.. vegetation, .. Engine_CharacterShading.Defines(path)];
            scope = Engine_CharacterShading.FoldScopeFor(scope, Engine_CharacterShading.On);
        }

        if (scope == Engine_ShaderSpecialisation.FoldScope.Off)
        {
            return vegetation;
        }

        return vegetation.Concat(Engine_ShaderSpecialisation.ScopeFolds(scope, path, Engine_ShaderSpecialisation.FoldDefines(
            pbr: (facts & 4) != 0,
            orm: (facts & FactOrm) != 0,
            emission: (facts & FactEmission) != 0,
            premultiplied: (facts & FactPremultiplied) != 0,
            normalMap: (facts & FactNormal) != 0,
            grassBend: (facts & FactGrassBend) != 0)));
    }
}
