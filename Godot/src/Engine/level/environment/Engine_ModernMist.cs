using System.Collections.Generic;
using Godot;

namespace Refii.Level;

/// <summary>
/// The modern renderer's mist: every mist object the guest holds this frame (level mists and the
/// ones Lua spawns, with the scene's global strength) as a Godot <see cref="FogVolume"/> running
/// modern_mist.gdshader, so Godot's volumetric fog integrates and lights it.
/// </summary>
/// <remarks>
/// The title's mist (Engine_ClassicMist): a layer inside the volume's box below a top at
/// floor + height (c76.y + c76.x, the default full-height texture), with density
/// density * ((strength - 1) * weight + 1) shaped by the evolving 2D noise. While the guest states
/// any, the load-time bake of the level's .mist files (Engine_LevelScene) stands aside: the
/// guest's set already holds those volumes, and drawing both would double them.
/// </remarks>
public partial class Engine_ModernMist : Node3D
{
    private const string ShaderPath = "res://src/Engine/level/environment/modern_mist.gdshader";
    private const int MaxVolumes = 16;

    private static readonly StringName AlbedoName = "albedo";
    private static readonly StringName ExtinctionName = "extinction";
    private static readonly StringName RemapName = "remap";
    private static readonly StringName MotionName = "motion";
    private static readonly StringName NoisePhaseName = "noise_phase";
    private static readonly StringName FlattenName = "flatten";

    private sealed class DrawnMist
    {
        public required FogVolume Node;
        public required ShaderMaterial Material;
        public bool Applied;
        public bool Visible;
        public Vector3 Size;
        public Vector3 Position;
        public Vector3 Albedo;
        public float Extinction;
        public Vector4 Remap;
        public Vector3 Motion;
        public float Flatten;
        public double NoisePhase;
        public float PublishedNoisePhase = float.NaN;
        public int VisibilitySlot = -1;
        public bool HiZHidden;
    }

    private readonly List<DrawnMist> _drawn = new();
    private Shader? _shader;

    private static readonly List<Refii.Models.Engine_ClassicMist.Volume> _levelVolumes = new();
    private static int _levelVolumesVersion;
    private static float _groundMistStrength = 1f;
    private static int _strengthVersion;
    private int _appliedVolumesVersion = -1;
    private int _appliedStrengthVersion = -1;

    /// <summary>The live instance.</summary>
    public static Engine_ModernMist? Instance { get; private set; }

    /// <summary>Volumes drawn at the last pump.</summary>
    public int Drawn { get; private set; }

    /// <summary>True when at least one Modern mist volume is active (single fog-writer authority input).</summary>
    public static bool HasActiveVolumes => (Instance?.Drawn ?? 0) > 0;

    /// <summary>Currently active non-culled mist volumes (telemetry).</summary>
    public static int ActiveMistVolumes { get; private set; }

    /// <summary>Mist volumes currently Hi-Z or frustum culled (telemetry).</summary>
    public static int HiZCulledMistVolumes { get; private set; }

    /// <summary>
    /// Copies up to <see cref="MaxVolumes"/> currently visible mist volumes into <paramref name="dst"/>
    /// with live time-scrolled procedural noise UV parameters for the volumetric light-shaft compute pass.
    /// </summary>
    public int SnapshotVolumes(System.Span<Refii.Lighting.Engine_VolumetricLightShafts.MistVolumeSnapshot> dst)
    {
        if (Drawn <= 0 || dst.IsEmpty)
        {
            return 0;
        }

        int limit = System.Math.Min(Drawn, _drawn.Count);
        int outCount = 0;
        for (int i = 0; i < limit && outCount < dst.Length; i++)
        {
            DrawnMist d = _drawn[i];
            if (!d.Visible || d.HiZHidden || d.Extinction <= 1e-5f)
            {
                continue;
            }

            Vector3 half = d.Size * 0.5f;
            Vector3 min = d.Position - half;
            Vector3 max = d.Position + half;
            float phase = (float)d.NoisePhase;
            var scaleOffset = new Vector4(
                d.Remap.X * d.Motion.X,
                d.Remap.Y * d.Motion.Y,
                (d.Remap.Z * d.Motion.X) + phase,
                (d.Remap.W * d.Motion.Y) + phase);

            dst[outCount++] = new Refii.Lighting.Engine_VolumetricLightShafts.MistVolumeSnapshot(
                Min: min,
                Extinction: d.Extinction,
                Max: max,
                Flatten: d.Flatten,
                LinearAlbedo: new Vector3(
                    System.MathF.Max(d.Albedo.X, 0f),
                    System.MathF.Max(d.Albedo.Y, 0f),
                    System.MathF.Max(d.Albedo.Z, 0f)),
                NoiseScaleOffset: scaleOffset);
        }

        return outCount;
    }

    public override void _ExitTree()
    {
        for (int i = 0; i < _drawn.Count; i++)
        {
            if (_drawn[i].VisibilitySlot >= 0)
            {
                Refii.Core.Engine_VisibilityOracle.Unregister(_drawn[i].VisibilitySlot);
                _drawn[i].VisibilitySlot = -1;
            }
        }
        ActiveMistVolumes = 0;
        HiZCulledMistVolumes = 0;
        if (ReferenceEquals(Instance, this))
        {
            Instance = null;
        }
    }

    /// <summary>The modern mist under <paramref name="host"/>, made on first use.</summary>
    public static Engine_ModernMist Ensure(Node host)
    {
        if (Instance is { } cached && IsInstanceValid(cached) && cached.GetParent() == host)
        {
            return cached;
        }
        if (host.GetNodeOrNull<Engine_ModernMist>(nameof(Engine_ModernMist)) is { } existing)
        {
            Instance = existing;
            return existing;
        }
        var mist = new Engine_ModernMist { Name = nameof(Engine_ModernMist) };
        host.AddChild(mist);
        Instance = mist;
        return mist;
    }

    /// <summary>Captures converted region mist volumes so a parked region can restore them on remount.</summary>
    public static List<Refii.Models.Engine_ClassicMist.Volume>? SnapshotLevelVolumes() =>
        _levelVolumes.Count == 0 ? null : new List<Refii.Models.Engine_ClassicMist.Volume>(_levelVolumes);

    /// <summary>Restores previously captured region mist volumes when a parked region remounts.</summary>
    public static void SetLevelVolumesRaw(IReadOnlyList<Refii.Models.Engine_ClassicMist.Volume>? volumes)
    {
        _levelVolumes.Clear();
        if (volumes is not null)
        {
            int limit = System.Math.Min(volumes.Count, MaxVolumes);
            for (int i = 0; i < limit; i++)
            {
                _levelVolumes.Add(volumes[i]);
            }
        }
        _levelVolumesVersion++;
    }

    /// <summary>
    /// Replaces runtime VFS mist volumes for the loaded region (displacing Classic <c>GetClassicMists</c>).
    /// </summary>
    public static void SetLevelVolumes(IReadOnlyList<MistVolume>? volumes)
    {
        _levelVolumes.Clear();
        if (volumes is not null)
        {
            int limit = System.Math.Min(volumes.Count, MaxVolumes);
            for (int i = 0; i < limit; i++)
            {
                MistVolume src = volumes[i];
                _levelVolumes.Add(FromMistFileVolume(src));
            }
        }
        _levelVolumesVersion++;
    }

    internal static Refii.Models.Engine_ClassicMist.Volume FromMistFileVolume(MistVolume src)
    {
        float x0 = src.BoxMin[0];
        float y0 = src.BoxMin[1];
        float z0 = src.BoxMin[2];
        float x1 = x0 + src.BoxSize[0];
        float y1 = y0 + src.BoxSize[1];
        float z1 = z0 + src.BoxSize[2];
        float minX = Mathf.Min(x0, x1);
        float maxX = Mathf.Max(x0, x1);
        float minY = Mathf.Min(y0, y1);
        float maxY = Mathf.Max(y0, y1);
        float minZ = Mathf.Min(z0, z1);
        float maxZ = Mathf.Max(z0, z1);
        float extX = Mathf.Abs(src.BoxSize[0]);
        float extY = Mathf.Abs(src.BoxSize[1]);
        float extZ = Mathf.Abs(src.BoxSize[2]);
        float speed = Mathf.Abs(src.GenScalar2) > 1e-6f
            ? src.GenScalar2
            : Mathf.Sqrt((src.ScrollU * src.ScrollU) + (src.ScrollV * src.ScrollV));
        return new Refii.Models.Engine_ClassicMist.Volume
        {
            Min = new Vector3(minX, minY, minZ),
            Max = new Vector3(maxX, maxY, maxZ),
            Origin = new Vector3(minX, minY, minZ),
            Extents = new Vector3(extX, extY, extZ),
            Colour = new Vector3(src.Colour[0], src.Colour[1], src.Colour[2]),
            Density = src.Density,
            NoiseOffset = Mathf.Clamp(src.GenScalar1, 0f, 1f),
            Speed = speed,
            TilingX = src.PackedX > 0f ? src.PackedX : 1f,
            TilingY = src.PackedY > 0f ? src.PackedY : 1f,
            Weight = 1f,
            Inv316 = src.Reciprocal,
            Remap352 = new Vector4(
                extX > 1e-3f ? 1f / extX : 1f,
                extY > 1e-3f ? 1f / extY : 1f,
                extX > 1e-3f ? -minX / extX : 0f,
                extY > 1e-3f ? -minY / extY : 0f),
        };
    }

    /// <summary>Updates the host WeatherTheme <c>GroundMistStrength</c> multiplier cleanly.</summary>
    public static void SetGroundMistStrength(float strength)
    {
        float clamped = float.IsFinite(strength) ? Mathf.Max(strength, 0f) : 1f;
        if (Mathf.Abs(clamped - _groundMistStrength) > 1e-4f)
        {
            _groundMistStrength = clamped;
            _strengthVersion++;
        }
    }

    internal static float CurrentFarDistanceMetres() =>
        Mathf.Max(
            Refii.Lighting.Engine_LevelLighting.VolumetricFogEndMetres,
            Mathf.Max(
                Refii.Lighting.Engine_VolumetricLightShafts.MaxFogRangeMetres,
                Refii.Lighting.Engine_LightShadowBudget.MaxLightDistance));

    /// <summary>Applies VFS mist volumes and advances host noise phases. Main thread, once a frame.</summary>
    public void Pump(double worldDelta = 0.0)
    {
        if (_appliedVolumesVersion != _levelVolumesVersion ||
            _appliedStrengthVersion != _strengthVersion)
        {
            _appliedVolumesVersion = _levelVolumesVersion;
            _appliedStrengthVersion = _strengthVersion;

            int count = System.Math.Min(_levelVolumes.Count, MaxVolumes);
            if (count > 0)
            {
                _shader ??= GD.Load<Shader>(ShaderPath);
            }
            float strength = _groundMistStrength;
            for (int i = 0; i < count; i++)
            {
                if (i >= _drawn.Count)
                {
                    var material = new ShaderMaterial { Shader = _shader };
                    var node = new FogVolume
                    {
                        Name = $"LiveMist{i}",
                        Shape = RenderingServer.FogVolumeShape.Box,
                        Material = material,
                        TopLevel = true,
                    };
                    AddChild(node);
                    _drawn.Add(new DrawnMist { Node = node, Material = material });
                }
                Place(_drawn[i], _levelVolumes[i], strength);
            }
            for (int i = count; i < _drawn.Count; i++)
            {
                DrawnMist excess = _drawn[i];
                if (excess.VisibilitySlot >= 0)
                {
                    Refii.Core.Engine_VisibilityOracle.Unregister(excess.VisibilitySlot);
                    excess.VisibilitySlot = -1;
                }
                if (!excess.Applied || excess.Visible)
                {
                    if (!Refii.Core.Engine_CullingAudit.IsNodeFrozenHidden(excess.Node.GetInstanceId()))
                    {
                        excess.Node.Visible = false;
                    }
                    excess.Visible = false;
                    excess.HiZHidden = false;
                    excess.Applied = true;
                }
            }

            if (count != Drawn)
            {
                int prevDrawn = Drawn;
                Drawn = count;
                if ((prevDrawn == 0) != (count == 0))
                {
                    Engine_SkyEnvironmentNode.Current?.RefreshFogState();
                }
            }
        }

        if (Drawn <= 0)
        {
            ActiveMistVolumes = 0;
            HiZCulledMistVolumes = 0;
            return;
        }

        double dt = Engine_PhaseIntegrator.SanitizeDelta(worldDelta);
        bool frozen = Refii.Core.Engine_CullingAudit.FreezeFreeCamActive;
        int activeMist = 0;
        int culledMist = 0;
        for (int i = 0, limit = System.Math.Min(Drawn, _drawn.Count); i < limit; i++)
        {
            DrawnMist d = _drawn[i];
            if (!d.Visible)
            {
                continue;
            }

            if (!frozen && d.VisibilitySlot >= 0)
            {
                Refii.Core.Engine_VisibilityOracle.VisibilityTier tier =
                    Refii.Core.Engine_VisibilityOracle.Query(d.VisibilitySlot);
                bool hide = tier is Refii.Core.Engine_VisibilityOracle.VisibilityTier.Occluded
                    or Refii.Core.Engine_VisibilityOracle.VisibilityTier.FrustumCulled;
                if (hide != d.HiZHidden)
                {
                    d.HiZHidden = hide;
                    d.Node.Visible = !hide;
                }
            }

            if (d.HiZHidden)
            {
                culledMist++;
                continue;
            }

            activeMist++;
            if (dt > 0.0 && d.Motion.Z != 0f)
            {
                d.NoisePhase = Engine_PhaseIntegrator.AdvanceLinear(d.NoisePhase, d.Motion.Z, dt);
            }

            float phaseF = (float)d.NoisePhase;
            if (float.IsNaN(d.PublishedNoisePhase) || phaseF != d.PublishedNoisePhase)
            {
                d.PublishedNoisePhase = phaseF;
                d.Material.SetShaderParameter(NoisePhaseName, phaseF);
            }
        }

        ActiveMistVolumes = activeMist;
        HiZCulledMistVolumes = culledMist;
    }

    private static void Place(DrawnMist entry, Refii.Models.Engine_ClassicMist.Volume v, float strength)
    {
        // Guest (x, y, z) is Godot (-x, z, y); the layer's top is floor + height when stated.
        float top = v.Extents.Z > 0f ? Mathf.Min(v.Max.Z, v.Origin.Z + v.Extents.Z) : v.Max.Z;
        var min = new Vector3(-v.Max.X, v.Min.Z, v.Min.Y);
        var max = new Vector3(-v.Min.X, top, v.Max.Y);
        Vector3 size = (max - min).Abs();
        bool shown = size.X > 0.01f && size.Y > 0.01f && size.Z > 0.01f && v.Density > 0f;
        if (!entry.Applied || entry.Visible != shown)
        {
            if (!Refii.Core.Engine_CullingAudit.IsNodeFrozenHidden(entry.Node.GetInstanceId()))
            {
                entry.Node.Visible = shown;
            }
            entry.Visible = shown;
        }
        if (!shown)
        {
            if (entry.VisibilitySlot >= 0)
            {
                Refii.Core.Engine_VisibilityOracle.Unregister(entry.VisibilitySlot);
                entry.VisibilitySlot = -1;
            }
            entry.HiZHidden = false;
            entry.Applied = true;
            return;
        }

        Vector3 pos = (min + max) * 0.5f;
        Vector3 padHalf = (size * 0.5f) + Vector3.One;
        bool boundsDirty = !entry.Applied ||
                           entry.Position.DistanceSquaredTo(pos) > 1e-4f ||
                           entry.Size.DistanceSquaredTo(size) > 1e-4f;
        if (entry.VisibilitySlot < 0)
        {
            entry.VisibilitySlot = Refii.Core.Engine_VisibilityOracle.Register(
                Refii.Core.Engine_VisibilityOracle.VisibilityCategory.Volumetric,
                pos,
                padHalf,
                nearGuardMetres: 10.0f,
                farDistanceMetres: CurrentFarDistanceMetres());
        }
        else if (boundsDirty)
        {
            Refii.Core.Engine_VisibilityOracle.UpdateBounds(entry.VisibilitySlot, pos, padHalf, 10.0f);
        }
        if (!entry.Applied || entry.Size.DistanceSquaredTo(size) > 1e-4f)
        {
            entry.Node.Size = size;
            entry.Size = size;
        }
        if (!entry.Applied || entry.Position.DistanceSquaredTo(pos) > 1e-4f)
        {
            entry.Node.GlobalPosition = pos;
            entry.Position = pos;
        }

        Vector3 albedo = v.Colour;
        float factor = (strength - 1f) * v.Weight + 1f;
        float extinction = v.Density * Mathf.Max(factor, 0f);
        var motion = new Vector3(v.TilingX, v.TilingY, v.Speed);

        if (!entry.Applied || entry.Albedo != albedo)
        {
            entry.Material.SetShaderParameter(AlbedoName, albedo);
            entry.Albedo = albedo;
        }
        if (!entry.Applied || Mathf.Abs(entry.Extinction - extinction) > 1e-5f)
        {
            entry.Material.SetShaderParameter(ExtinctionName, extinction);
            entry.Extinction = extinction;
        }
        if (!entry.Applied || entry.Remap != v.Remap352)
        {
            entry.Material.SetShaderParameter(RemapName, v.Remap352);
            entry.Remap = v.Remap352;
        }
        if (!entry.Applied || entry.Motion != motion)
        {
            entry.Material.SetShaderParameter(MotionName, motion);
            entry.Motion = motion;
        }
        if (!entry.Applied || entry.Flatten != v.NoiseOffset)
        {
            entry.Material.SetShaderParameter(FlattenName, v.NoiseOffset);
            entry.Flatten = v.NoiseOffset;
        }
        entry.Applied = true;
    }
}
