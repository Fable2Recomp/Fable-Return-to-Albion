using System;
using System.Collections.Generic;
using System.Text.Json;
using Godot;

namespace Refii.Renderer.Mobile;

/// <summary>
/// <c>stable_light_counts</c>: every mesh in the world paired with at least two omni and two spot
/// lights, so Godot Mobile's per-draw pipeline never changes with the lamps in reach.
/// </summary>
/// <remarks>
/// WHAT IT STOPS. Mobile specialises each draw's pipeline on how many omni and spot lights the
/// instance is paired with (<c>ShaderSpecialization::omni_lights</c> / <c>spot_lights</c>, filled from
/// <c>inst-&gt;omni_light_count</c> in render_forward_mobile.cpp), folded to none, one or several
/// (<c>shader_count_for</c>). Where ubershaders are unavailable (e.g. Adreno 640) each new (material,
/// counts) pair is a synchronous compile, and placed lights come and go with the player — the
/// shadow budget shows and hides them, which pairs and unpairs them — so walking through
/// Bowerstone Market moves materials between nine count combinations and compiles each one it
/// reaches. With two of each type always paired, every instance sits at "several" for both, and a
/// material has one combination instead of nine.
///
/// Mobile only: Forward+ culls by cluster and has no per-instance count. The fillers are server
/// objects, not nodes, so no tree walk over Light3D ever sees them.
/// </remarks>
public partial class MobileStableLightCounts : Node
{
	public const string Key = "stable_light_counts";

	public const string SentinelKey = "stable_light_counts_sentinel";

	public const string NodeName = "StableLightCounts";

	/// <summary>Reaches every instance of any level: the fillers' range, and their AABB's half size.</summary>
	public const float Reach = 100000f;

	/// <summary>Where the fillers stand: below any level, never within a centimetre of a camera.</summary>
	public static readonly Vector3 Origin = new(0f, -10000f, 0f);

	/// <summary>Fillers per light type: two puts every instance at Godot's "several".</summary>
	public const int PerType = 2;

	private static readonly List<MobileStableLightCounts> Mounted = new();

	private static bool _enabled;
	private static bool _sentinel;
	private static bool _hooked;

	private readonly List<Rid> _lights = new();
	private readonly List<Rid> _instances = new();
	private Rid _scenario;

	/// <summary>Whether the fillers stand in every mounted world. Main thread; applies at once.</summary>
	public static bool Enabled
	{
		get => _enabled;
		set
		{
			if (_enabled == value) return;
			_enabled = value;
			RefreshAll();
		}
	}

	/// <summary>One filler of each type lit (in the light buffer) so slot 0 is always defined.</summary>
	public static bool Sentinel
	{
		get => _sentinel;
		set
		{
			if (_sentinel == value) return;
			_sentinel = value;
			RefreshAll();
		}
	}

	/// <summary>Whether this renderer specialises on per-instance light counts at all.</summary>
	public static bool Applies => Refii.Core.Engine_Platform.IsMobileRenderer;

	/// <summary>Applies the settings at launch and subscribes to live config changes.</summary>
	public static void Configure(IReadOnlyDictionary<string, string> config)
	{
		if (!_hooked && !Refii.Core.Engine_AppRoot.IsTestHost)
		{
			_hooked = true;
			Refii.Core.Engine_RefiiConfig.OnConfigChanged += (name, _) =>
			{
				if (name.Equals(Key, StringComparison.OrdinalIgnoreCase))
				{
					Enabled = Refii.Core.Engine_RefiiConfig.Bool(Refii.Core.Engine_RefiiConfig.Read(out _), Key, true);
				}
				else if (name.Equals(SentinelKey, StringComparison.OrdinalIgnoreCase))
				{
					Sentinel = Refii.Core.Engine_RefiiConfig.Bool(Refii.Core.Engine_RefiiConfig.Read(out _), SentinelKey, false);
				}
			};
		}

		_enabled = Refii.Core.Engine_RefiiConfig.Bool(config, Key, true);
		_sentinel = Refii.Core.Engine_RefiiConfig.Bool(config, SentinelKey, false);
		RefreshAll();
	}

	/// <summary>Mounts the fillers' owner under <paramref name="parent"/>, for its world.</summary>
	public static void Mount(Node parent) => parent.AddChild(new MobileStableLightCounts { Name = NodeName });

	/// <summary>Validates the optional levers before the debug endpoint mutates rendering state.</summary>
	/// <returns>The requested flags, each null when absent, without changing process state.</returns>
	internal static (bool? Enabled, bool? Sentinel) ReadRequest(JsonElement request) =>
		(ReadBool(request, "stableLightCounts"), ReadBool(request, "stableLightSentinel"));

	private static bool? ReadBool(JsonElement request, string name)
	{
		if (!request.TryGetProperty(name, out JsonElement value)) return null;
		if (value.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
			throw new ArgumentException($"{name} must be a boolean.");
		return value.GetBoolean();
	}

	/// <summary>
	/// Whether the fillers stand in this scenario, so every instance in it sits at "several" for
	/// both light types whatever else reaches it (Engine_PipelineWarmup).
	/// </summary>
	public static bool StandsIn(Rid scenario)
	{
		foreach (MobileStableLightCounts node in Mounted)
		{
			if (node._scenario == scenario && node._instances.Count != 0) return true;
		}

		return false;
	}

	/// <summary>Fillers standing across every mounted world.</summary>
	public static int Standing
	{
		get
		{
			int n = 0;
			foreach (MobileStableLightCounts node in Mounted) n += node._instances.Count;
			return n;
		}
	}

	private static void RefreshAll()
	{
		foreach (MobileStableLightCounts node in Mounted) node.Refresh();
	}

	public override void _EnterTree()
	{
		Mounted.Add(this);
		Refresh();
	}

	public override void _ExitTree()
	{
		Mounted.Remove(this);
		Clear();
	}

	private void Refresh()
	{
		Clear();
		if (!_enabled || !Applies) return;

		World3D? world = GetViewport()?.FindWorld3D();
		if (world is null) return;

		Rid scenario = world.Scenario;
		_scenario = scenario;
		var at = new Transform3D(Basis.Identity, Origin);
		for (int i = 0; i < PerType; i++)
		{
			bool lit = _sentinel && i == 0;
			Add(RenderingServer.OmniLightCreate(), scenario, at, lit);
			if (!MobileNoSpotLights.Active) Add(RenderingServer.SpotLightCreate(), scenario, at, lit);
		}
	}

	private void Add(Rid light, Rid scenario, Transform3D at, bool lit)
	{
		RenderingServer.LightSetColor(light, Colors.Black);
		RenderingServer.LightSetParam(light, RenderingServer.LightParam.Energy, 0f);
		RenderingServer.LightSetParam(light, RenderingServer.LightParam.IndirectEnergy, 0f);
		RenderingServer.LightSetParam(light, RenderingServer.LightParam.VolumetricFogEnergy, 0f);
		// Below 2 x 2: no light-table record (fable_lighting's slot is SPECULAR_AMOUNT / 2 - 2).
		RenderingServer.LightSetParam(light, RenderingServer.LightParam.Specular, 0f);
		RenderingServer.LightSetParam(light, RenderingServer.LightParam.Range, Reach);
		RenderingServer.LightSetParam(light, RenderingServer.LightParam.Attenuation, 0f);
		// Past 90 degrees a spot's AABB is the whole cube, as an omni's.
		RenderingServer.LightSetParam(light, RenderingServer.LightParam.SpotAngle, 179f);
		RenderingServer.LightSetShadow(light, false);
		RenderingServer.LightSetBakeMode(light, RenderingServer.LightBakeMode.Disabled);
		// Parked: out of the light buffer beyond a centimetre from the camera, so never shaded.
		RenderingServer.LightSetDistanceFade(light, !lit, 0f, 0f, 0.01f);

		Rid instance = RenderingServer.InstanceCreate2(light, scenario);
		RenderingServer.InstanceSetTransform(instance, at);
		_lights.Add(light);
		_instances.Add(instance);
	}

	private void Clear()
	{
		foreach (Rid instance in _instances) RenderingServer.FreeRid(instance);
		foreach (Rid light in _lights) RenderingServer.FreeRid(light);
		_instances.Clear();
		_lights.Clear();
	}
}
