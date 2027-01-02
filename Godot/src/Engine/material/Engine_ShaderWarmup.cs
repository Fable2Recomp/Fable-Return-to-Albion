using System;
using System.Collections.Generic;
using System.IO;
using Godot;

namespace Refii.Models;

/// <summary>
/// The shader-preparation screen: compiles every pipeline BEFORE the guest boots.
///
/// Editing any .gdshader invalidates the Vulkan pipeline cache, and Godot compiles a
/// pipeline synchronously on the main thread the first time a material is drawn. The host's
/// 30 Hz step pump lives on that thread, so a first run after a shader edit stalls it for
/// seconds at a time — during exactly the boot window where the guest loses wake races it
/// normally wins, which is how "shader edit" became "cannot get in game" five runs straight.
///
/// So the storm is paid up front, behind a visible screen, while the asset mount runs on its
/// worker: every shader in the tree is drawn for real — spatial ones on a full-attribute mesh
/// under a shadow-casting light, canvas ones as a quad, sky ones as the warm viewport's sky —
/// and only when the last one has rendered does <see cref="Done"/> release the guest boot.
/// The pipeline cache still only persists on clean exit, but a killed run no longer matters:
/// the next one warms again behind the same screen instead of starving the pump.
/// </summary>
public partial class Engine_ShaderWarmup : Node
{
	public const string ShaderRoot = "res://src/Engine";

	/// <summary>Shaders drawn per frame. Each first draw compiles; more per frame means a
	/// longer hitch between progress updates, fewer means a longer total wall time.</summary>
	public const int PerFrame = 3;

	/// <summary>Frames the finished set stays alive so every queued draw actually lands.</summary>
	public const int SettleFrames = 3;

	public static bool Done { get; private set; }

	public const string MenuMusicPath = "audio/music/menu_interlude.wav";

	public const string ActiveBreadcrumbFileName = "shader_warmup_active.txt";

	public const string SkipListFileName = "shader_warmup_skip.txt";

	private static bool _begun;

	private static Engine_ShaderWarmup? _instance;

	private readonly List<string> _paths = new();
	private readonly List<Node> _batchNodes = new();
	private int _next;
	private bool _batchShown;
	private int _settle = SettleFrames;
	private ulong _startedMs;
	private string _activeBreadcrumbPath = string.Empty;
	private string _driverFingerprint = string.Empty;

	private AudioStreamPlayer? _musicPlayer;
	private bool _musicRequested;
	private bool _shutDown;
	private string _gameDirectory = string.Empty;
	private System.Threading.CancellationTokenSource? _musicCancel;

	private SubViewport _viewport = null!;
	private SubViewport _figureView = null!;
	private Node3D _spatialRoot = null!;
	private Camera3D _camera = null!;
	private CanvasLayer _screen = null!;
	private Control _canvasRoot = null!;
	private Label _label = null!;
	private SpinnerArc? _spinner;
	private ArrayMesh _mesh = null!;
	private QuadMesh _quadMesh = null!;
	private ArrayMesh _uiIconQuadMesh = null!;
	private ArrayMesh _uiTextMesh = null!;
	private ArrayMesh _uiTextUv2Mesh = null!;
	private ArrayMesh _fxBillboardMesh = null!;

	/// <summary>Fable's gold — the loading screen's lettering and seal tone.</summary>
	private static readonly Color Gold = new(0.78f, 0.63f, 0.35f);

	private static readonly Color GoldDim = new(0.45f, 0.35f, 0.18f);

	public static void Begin(Node parent, string? gameDirectory = null)
	{
		if (Done || _begun)
		{
			return;
		}

		_begun = true;

		bool enabled = true;
		try
		{
			enabled = Refii.Core.Engine_RefiiConfig.Bool(
				Refii.Core.Engine_RefiiConfig.Read(out _), "shader_warmup_enabled", true);
		}
		catch (System.Exception)
		{
		}

		if (!enabled)
		{
			Done = true;
			return;
		}

		_instance = new Engine_ShaderWarmup
		{
			Name = "ShaderWarmup",
			_gameDirectory = gameDirectory ?? string.Empty,
		};
		parent.AddChild(_instance);
	}

	/// <summary>Status line while the guest itself boots, after the compiles are done.</summary>
	public static void SetStatus(string text)
	{
		if (_instance is { } warm && IsInstanceValid(warm) && warm._label is not null)
		{
			warm._label.Text = text;
		}
	}

	/// <summary>Takes the screen down. The caller decides when the boot is far enough along.</summary>
	public static void ReleaseScreen()
	{
		if (_instance is { } warm && IsInstanceValid(warm))
		{
			warm.ShutdownMusic();
			warm.QueueFree();
		}

		_instance = null;
	}

	public override void _Ready()
	{
		_startedMs = Time.GetTicksMsec();
		if (ReadyStartupScreen()) return;
		Collect(ShaderRoot);
		// The mobile lite builds are made in code, not files the scan finds; on Desktop Full we also
		// warm core specialised FullDefines / TerrainFullDefines variants so combat spawns and level
		// transitions do not compile unwarmed D3D12 PSOs on the gameplay thread.
		if (Engine_ShaderVariant.Lite)
		{
			_paths.AddRange(Engine_ShaderVariant.ActiveVariantPaths);
		}
		else if (!Refii.Core.Engine_RendererMode.ClassicActive)
		{
			(bool surfaceWeather, bool cloudShadows) = Engine_ShaderSpecialisation.ReadDynamicWeatherFlags();
			bool modernOnly = Refii.Lighting.Engine_LightingFrame.ModernModel;
			(int maxLayers, double minWeight) = Engine_ShaderSpecialisation.ReadFullTerrainSplatLevers();
			foreach (string entry in BuildDesktopFullVariantEntries(surfaceWeather, cloudShadows, modernOnly, maxLayers, minWeight))
			{
				if (!_paths.Contains(entry))
				{
					_paths.Add(entry);
				}
			}
		}

		_paths.Sort();

		_driverFingerprint = ReadCurrentDriverFingerprint();
		try
		{
			string logsDir = Refii.Core.Engine_Title.Active.LogsDirectory;
			if (!string.IsNullOrEmpty(logsDir))
			{
				_activeBreadcrumbPath = Path.Combine(logsDir, ActiveBreadcrumbFileName);
				string skipPath = Path.Combine(logsDir, SkipListFileName);
				HashSet<string> skips = ConsumeCrashBreadcrumbAndLoadSkips(
					_activeBreadcrumbPath, skipPath, _driverFingerprint, out List<string> newlySkipped);
				if (newlySkipped.Count > 0)
				{
					GD.PushWarning(
						$"[shader-warmup] previous run crashed during warmup on {_driverFingerprint}; " +
						$"skipping: {string.Join(", ", newlySkipped)}");
				}

				if (skips.Count > 0)
				{
					int removed = _paths.RemoveAll(skips.Contains);
					if (removed > 0)
					{
						GD.Print($"[shader-warmup] skipping {removed} shader(s) from {SkipListFileName}");
					}
				}
			}
		}
		catch (Exception)
		{
		}

		if (_paths.Count == 0)
		{
			GD.Print("[shader-warmup] no shaders found; skipping");
			Done = true;
			QueueFree();
			return;
		}

		BuildScreen();
		BuildViewport();
		GD.Print($"[shader-warmup] compiling {_paths.Count} shader(s) before the guest starts");

		TryRequestWarmupMusic();
	}

	public override void _ExitTree()
	{
		ShutdownMusic();
	}

	private void TryRequestWarmupMusic()
	{
		if (_musicRequested || _shutDown)
		{
			return;
		}

		bool muted = false;
		try
		{
			muted = Refii.Core.Engine_RefiiConfig.Bool(
				Refii.Core.Engine_RefiiConfig.Read(out _), "audio_mute", false);
		}
		catch (System.Exception)
		{
		}

		if (muted)
		{
			GD.Print("[shader-warmup] audio is muted by config; skipping warmup music");
			_musicRequested = true;
			return;
		}

		string dataRoot = _gameDirectory;
		if (string.IsNullOrEmpty(dataRoot) || !System.IO.Directory.Exists(dataRoot))
		{
			dataRoot = Refii.Core.Engine_GameData.Resolve();
		}

		_musicRequested = true;
		_musicCancel = new System.Threading.CancellationTokenSource();
		var token = _musicCancel.Token;

		System.Threading.Tasks.Task.Run(() =>
		{
			if (token.IsCancellationRequested)
			{
				return;
			}

			byte[]? bytes = null;

			// Direct load from music.bnk: opens in <50ms without waiting 28s for the full game mount.
			if (!string.IsNullOrEmpty(dataRoot) && System.IO.Directory.Exists(dataRoot))
			{
				string musicBnk = System.IO.Path.Combine(dataRoot, "data", "audio", "music.bnk");
				if (!System.IO.File.Exists(musicBnk))
				{
					musicBnk = System.IO.Path.Combine(dataRoot, "audio", "music.bnk");
				}

				if (System.IO.File.Exists(musicBnk))
				{
					GD.Print($"[shader-warmup] opening {musicBnk} directly...");
					if (Refii.Bnk.BnkArchive.TryOpen(musicBnk, out Refii.Bnk.BnkArchive? archive, out string archiveErr) && archive is not null)
					{
						using (archive)
						{
							foreach (var entry in archive.Entries)
							{
								if (entry.RelativePath.Contains("menu_interlude", System.StringComparison.OrdinalIgnoreCase))
								{
									bytes = archive.ReadEntryBytes(entry);
									break;
								}
							}
						}
					}
					else
					{
						GD.PrintErr($"[shader-warmup] failed to open {musicBnk}: {archiveErr}");
					}
				}
			}

			// Fallback: if direct load didn't find it, query Engine_GameAssets if mounted
			if (bytes is null || bytes.Length == 0)
			{
				var assets = Refii.Assets.Engine_GameAssets.Instance;
				if (assets is { IsMounted: true })
				{
					bytes = assets.ReadAllBytes(MenuMusicPath);
				}
			}

			if (bytes is null || bytes.Length == 0 || token.IsCancellationRequested)
			{
				GD.Print($"[shader-warmup] {MenuMusicPath} could not be read or was empty");
				return;
			}

			GD.Print($"[shader-warmup] read {bytes.Length} bytes of {MenuMusicPath}; decoding XMA...");
			if (!Refii.Audio.Engine_XmaDecoder.TryDecode(
				    bytes, out short[] pcm, out int sampleRate, out int channels, out string xmaError))
			{
				GD.PrintErr($"[shader-warmup] could not decode {MenuMusicPath}: {xmaError}");
				return;
			}

			if (token.IsCancellationRequested)
			{
				return;
			}

			Callable.From(() => OnMusicPcmReady(pcm, sampleRate, channels)).CallDeferred();
		}, token).ContinueWith(t =>
		{
			if (t.IsFaulted && t.Exception is { } ex)
			{
				GD.PrintErr($"[shader-warmup] music decode task faulted: {ex.GetBaseException().Message}");
			}
		}, System.Threading.Tasks.TaskScheduler.Default);
	}

	private void OnMusicPcmReady(short[] pcm, int sampleRate, int channels)
	{
		if (_shutDown || !IsInstanceValid(this) || IsQueuedForDeletion() || _musicPlayer is not null)
		{
			return;
		}

		AudioStreamWav? stream = Refii.Audio.Engine_AudioStream.FromPcm16(pcm, sampleRate, channels, out string error);
		if (stream is null)
		{
			GD.PrintErr($"[shader-warmup] failed to build AudioStreamWav: {error}");
			return;
		}

		int sampleCount = pcm.Length / System.Math.Max(1, channels);
		stream.LoopBegin = 0;
		// Inclusive: the mixer decodes the loop-end frame, so the end is the last frame, not the
		// count — one past the data is a click at every repeat.
		stream.LoopEnd = sampleCount - 1;
		stream.LoopMode = AudioStreamWav.LoopModeEnum.Forward;

		try
		{
			int masterIdx = AudioServer.GetBusIndex("Master");
			if (masterIdx >= 0 && AudioServer.IsBusMute(masterIdx))
			{
				AudioServer.SetBusMute(masterIdx, false);
			}
		}
		catch (System.Exception)
		{
		}

		_musicPlayer = new AudioStreamPlayer
		{
			Name = "WarmupMusic",
			Stream = stream,
			Bus = "Master",
			VolumeDb = -10.0f,
		};
		AddChild(_musicPlayer);
		_musicPlayer.Play();
		GD.Print($"[shader-warmup] playing {MenuMusicPath} ({sampleRate} Hz, {channels} ch, {sampleCount} samples, {sampleCount / (float)sampleRate:F1}s)");
	}

	private void ShutdownMusic()
	{
		_shutDown = true;

		_musicCancel?.Cancel();
		_musicCancel?.Dispose();
		_musicCancel = null;

		if (_musicPlayer is { } player && IsInstanceValid(player))
		{
			player.Stop();
			player.Stream = null;
			player.QueueFree();
		}

		_musicPlayer = null;
	}

	public override void _Process(double delta)
	{
		using var _framePhase = Refii.Core.Engine_FramePhases.Measure("shaderwarmup");
		if (!_musicRequested && !_shutDown)
		{
			TryRequestWarmupMusic();
		}

		if (Done)
		{
			_spinner?.QueueRedraw();
			return;
		}

		if (_next < _paths.Count)
		{
			// THE COUNT GOES UP FIRST AND COMPILES ON THE NEXT FRAME. A compile stalls
			// presentation, so a count written after its batch is always one stall stale —
			// the screen reads "18/23" while 19..23 compile and the whole thing looks like it
			// bailed early. Showing the batch, presenting a frame, THEN compiling it keeps the
			// number on screen true for the stall it labels.
			int until = SelectBatchEnd(_paths, _next, PerFrame);
			if (!_batchShown)
			{
				_label.Text = $"Preparing shaders   {until} / {_paths.Count}";
				_batchShown = true;
				return;
			}

			RetirePreviousBatchNodes();
			var batchPaths = new List<string>(until - _next);
			for (int i = _next; i < until; i++)
			{
				batchPaths.Add(_paths[i]);
			}

			Refii.Host.HostBridge.NoteEngineState(
				$"shader-warmup {until}/{_paths.Count}: {string.Join(", ", batchPaths)}");
			WriteActiveBreadcrumb(_activeBreadcrumbPath, _driverFingerprint, batchPaths);

			for (; _next < until; _next++)
			{
				Warm(_paths[_next]);
			}

			_batchShown = false;
			_spinner?.QueueRedraw();
			return;
		}

		if (--_settle > 0)
		{
			return;
		}

		RetirePreviousBatchNodes();
		ClearActiveBreadcrumb(_activeBreadcrumbPath);
		GD.Print($"[shader-warmup] {_paths.Count} shader(s) compiled in " +
			$"{Time.GetTicksMsec() - _startedMs} ms");
		if (_viewport is not null && IsInstanceValid(_viewport))
		{
			_viewport.RenderTargetUpdateMode = SubViewport.UpdateMode.Disabled;
			_viewport.QueueFree();
		}

		_figureView.QueueFree();
		_figureView = null!;
		_mesh = null!;
		_quadMesh = null!;
		_uiIconQuadMesh = null!;
		_uiTextMesh = null!;
		_uiTextUv2Mesh = null!;
		_fxBillboardMesh = null!;
		_label.Text = "Preparing Albion...";
		Done = true;
	}

	/// <summary>
	/// One shader, drawn by its own processor type. The material carries default uniforms —
	/// pipelines key on the shader and pass state, never on uniform values, so defaults warm
	/// the same pipelines the real materials use. Instance-uniform branches (foliage, the
	/// debug views) are runtime branches inside one pipeline, not variants.
	/// </summary>
	private void Warm(string entry)
	{
		string path = SplitWarmupEntry(entry, out string[] defines);
		Shader? shader = defines.Length > 0
			? Engine_ShaderSpecialisation.Load(path, defines)
			: Engine_ShaderSpecialisation.LoadFile(path);
		if (shader is null)
		{
			GD.PrintErr($"[shader-warmup] could not load {entry}");
			return;
		}

		Engine_MaterialCopy.WarmShader(shader);

		var material = new ShaderMaterial { Shader = shader };
		string code = shader.Code;
		int at = code.IndexOf("shader_type", System.StringComparison.Ordinal);
		string type = at >= 0 ? code.Substring(at, System.Math.Min(40, code.Length - at)) : "";

		if (type.Contains("canvas_item"))
		{
			var rect = new ColorRect
			{
				Material = material,
				Size = new Vector2(8, 8),
			};
			_canvasRoot.AddChild(rect);
			_batchNodes.Add(rect);
		}
		else if (type.Contains("sky"))
		{
			_camera.Environment = new Godot.Environment
			{
				BackgroundMode = Godot.Environment.BGMode.Sky,
				Sky = new Sky { SkyMaterial = material },
			};
		}
		else
		{
			bool noShadows = code.Contains("shadows_disabled", StringComparison.Ordinal) ||
				code.Contains("depth_draw_never", StringComparison.Ordinal);
			var spatial = new MeshInstance3D
			{
				Mesh = _mesh,
				MaterialOverride = material,
				CastShadow = noShadows
					? GeometryInstance3D.ShadowCastingSetting.Off
					: GeometryInstance3D.ShadowCastingSetting.On,
			};
			_spatialRoot.AddChild(spatial);
			_batchNodes.Add(spatial);

			// 3D UI shaders (`ui_quad.gdshader`, `ui_text.gdshader`, `ui_world_marker.gdshader`)
			// draw on `QuadMesh`, `IconQuad` `(Vertex, Normal, TexUV)`, Fable 2 glyph meshes
			// `(Vertex, Normal, Color, TexUV)`, and Fable 3 run-mode glyph meshes with `TexUV2`.
			// Warming all exact UI vertex formats prevents draw-time PSO compilation spikes when
			// `frontendstartupscreen` or `frontendmainmenu` first renders in D3D12/Vulkan.
			if (path.Contains("/ui/", System.StringComparison.Ordinal))
			{
				var quad = new MeshInstance3D
				{
					Mesh = _quadMesh,
					MaterialOverride = material,
					CastShadow = GeometryInstance3D.ShadowCastingSetting.Off,
				};
				var iconQuad = new MeshInstance3D
				{
					Mesh = _uiIconQuadMesh,
					MaterialOverride = material,
					CastShadow = GeometryInstance3D.ShadowCastingSetting.Off,
				};
				var uiText = new MeshInstance3D
				{
					Mesh = _uiTextMesh,
					MaterialOverride = material,
					CastShadow = GeometryInstance3D.ShadowCastingSetting.Off,
				};
				var uiTextUv2 = new MeshInstance3D
				{
					Mesh = _uiTextUv2Mesh,
					MaterialOverride = material,
					CastShadow = GeometryInstance3D.ShadowCastingSetting.Off,
				};
				_spatialRoot.AddChild(quad);
				_spatialRoot.AddChild(iconQuad);
				_spatialRoot.AddChild(uiText);
				_spatialRoot.AddChild(uiTextUv2);
				_batchNodes.Add(quad);
				_batchNodes.Add(iconQuad);
				_batchNodes.Add(uiText);
				_batchNodes.Add(uiTextUv2);
			}
			else if (path.Contains("/fx/fx_particle", System.StringComparison.Ordinal))
			{
				// Billboard/ribbon FX emit (Vertex, TexUV, TexUV2, Custom0=RgbaFloat, Custom1=RgbaFloat)
				// without Normal or Color arrays; warm that exact vertex layout to prevent first-combat PSO hitches.
				var fxBillboard = new MeshInstance3D
				{
					Mesh = _fxBillboardMesh,
					MaterialOverride = material,
					CastShadow = GeometryInstance3D.ShadowCastingSetting.Off,
				};
				_spatialRoot.AddChild(fxBillboard);
				_batchNodes.Add(fxBillboard);
			}
		}
	}

	private void RetirePreviousBatchNodes()
	{
		for (int i = 0; i < _batchNodes.Count; i++)
		{
			Node node = _batchNodes[i];
			if (IsInstanceValid(node))
			{
				node.QueueFree();
			}
		}
		_batchNodes.Clear();
	}

	private static string ReadCurrentDriverFingerprint()
	{
		try
		{
			string adapter = RenderingServer.GetVideoAdapterName() ?? string.Empty;
			string[] info = OS.GetVideoAdapterDriverInfo();
			string api = $"{RenderingServer.GetCurrentRenderingDriverName()} {RenderingServer.GetVideoAdapterApiVersion()}";
			string driverInfo = info is { Length: > 0 } ? $"{string.Join(" ", info)} {api}" : api;
			return BuildDriverFingerprint(adapter, driverInfo);
		}
		catch (Exception)
		{
			return BuildDriverFingerprint(string.Empty, string.Empty);
		}
	}

	/// <summary>Builds a single-line adapter+driver fingerprint for crash-breadcrumb matching.</summary>
	public static string BuildDriverFingerprint(string? adapter, string? driverInfo)
	{
		static string Clean(string? value) =>
			string.IsNullOrEmpty(value)
				? string.Empty
				: value.Replace('\r', ' ').Replace('\n', ' ').Trim();
		return $"{Clean(adapter)}|{Clean(driverInfo)}";
	}

	private static string SplitWarmupEntry(string entry, out string[] defines)
	{
		int sep = entry.IndexOf('|');
		if (sep < 0)
		{
			defines = Array.Empty<string>();
			return entry;
		}

		string path = entry.Substring(0, sep);
		string tail = entry.Substring(sep + 1);
		defines = tail.Length == 0 ? Array.Empty<string>() : tail.Split(',', StringSplitOptions.RemoveEmptyEntries);
		return path;
	}

	/// <summary>
	/// Returns virtual warmup entries (<c>path|DEF1,DEF2</c>) for the 4 collapsed Desktop Full
	/// <see cref="Engine_ShaderSpecialisation.FullDefines"/> structural archetypes and
	/// <see cref="Engine_ShaderSpecialisation.TerrainFullDefines"/> variants across real on-disk
	/// shaders exercised during combat spawns and level loads. Pure.
	/// </summary>
	public static IReadOnlyList<string> BuildDesktopFullVariantEntries(
		bool surfaceWeather,
		bool cloudShadows,
		bool modernOnly,
		int terrainMaxLayers = 3,
		double terrainMinWeight = 0.04)
	{
		const string StdPath = "res://src/Engine/material/standard_material.gdshader";
		const string StdCulledPath = "res://src/Engine/material/standard_material_culled.gdshader";
		const string CutoutCulledPath = "res://src/Engine/material/standard_material_cutout_culled.gdshader";
		const string TranslucentPath = "res://src/Engine/material/standard_material_translucent.gdshader";
		const string TranslucentCulledPath = "res://src/Engine/material/standard_material_translucent_culled.gdshader";
		const string TerrainPath = "res://src/Engine/level/terrain/terrain_splat.gdshader";

		static Engine_ShaderSpecialisation.FullMaterialFacts Facts(
			bool normalMap = true,
			bool specular = true,
			bool glass = false,
			bool foliage = false,
			bool grass = false,
			bool tree = false) =>
			new(
				Pbr: false, Orm: false, Emission: false, Premultiplied: false,
				NormalMap: normalMap, GrassBend: grass, Specular: specular,
				Envmap: glass, Glass: glass, Foliage: foliage, Grass: grass,
				FoliageNormals: foliage, Tree: tree);

		static string FormatEntry(string path, string[] defs) =>
			defs.Length == 0 ? path : $"{path}|{string.Join(',', defs)}";

		string[] standardDefs = Engine_ShaderSpecialisation.FullDefines(Facts(normalMap: true, specular: true), surfaceWeather, cloudShadows, modernOnly);
		string[] standardMatteDefs = Engine_ShaderSpecialisation.FullDefines(Facts(normalMap: true, specular: false), surfaceWeather, cloudShadows, modernOnly);
		string[] standardNoNormalDefs = Engine_ShaderSpecialisation.FullDefines(Facts(normalMap: false, specular: true), surfaceWeather, cloudShadows, modernOnly);
		string[] standardNoNormalMatteDefs = Engine_ShaderSpecialisation.FullDefines(Facts(normalMap: false, specular: false), surfaceWeather, cloudShadows, modernOnly);
		string[] foliageDefs = Engine_ShaderSpecialisation.FullDefines(Facts(foliage: true, tree: true), surfaceWeather, cloudShadows, modernOnly);
		string[] grassDefs = Engine_ShaderSpecialisation.FullDefines(Facts(foliage: true, grass: true), surfaceWeather, cloudShadows, modernOnly);
		string[] glassDefs = Engine_ShaderSpecialisation.FullDefines(Facts(glass: true), surfaceWeather, cloudShadows, modernOnly);

		return new[]
		{
			FormatEntry(StdPath, standardDefs),
			FormatEntry(StdPath, standardMatteDefs),
			FormatEntry(StdPath, standardNoNormalDefs),
			FormatEntry(StdPath, standardNoNormalMatteDefs),
			FormatEntry(StdPath, foliageDefs),
			FormatEntry(StdPath, grassDefs),
			FormatEntry(StdPath, glassDefs),
			FormatEntry(StdCulledPath, standardDefs),
			FormatEntry(StdCulledPath, standardMatteDefs),
			FormatEntry(StdCulledPath, standardNoNormalDefs),
			FormatEntry(StdCulledPath, standardNoNormalMatteDefs),
			FormatEntry(CutoutCulledPath, standardDefs),
			FormatEntry(CutoutCulledPath, foliageDefs),
			FormatEntry(TranslucentPath, glassDefs),
			FormatEntry(TranslucentCulledPath, glassDefs),
			FormatEntry(TerrainPath, Engine_ShaderSpecialisation.TerrainFullDefines(
				surfaceWeather, cloudShadows, noCliff: false, terrainMaxLayers, terrainMinWeight, modernOnly, notPage: true)),
			FormatEntry(TerrainPath, Engine_ShaderSpecialisation.TerrainFullDefines(
				surfaceWeather, cloudShadows, noCliff: true, terrainMaxLayers, terrainMinWeight, modernOnly, notPage: true)),
		};
	}

	/// <summary>True for heavyweight shaders that should compile alone (1 per batch) during warmup.</summary>
	public static bool IsHeavyShader(string path)
	{
		string p = SplitWarmupEntry(path, out _).Replace('\\', '/');
		return p.EndsWith("/terrain/terrain_splat.gdshader", StringComparison.Ordinal) ||
			p.EndsWith("/water/water.gdshader", StringComparison.Ordinal) ||
			p.Contains("/material/standard_material", StringComparison.Ordinal) ||
			p.Contains("/material/fur_shell", StringComparison.Ordinal) ||
			p.EndsWith("/material/families/tree_canopy.gdshader", StringComparison.Ordinal);
	}

	/// <summary>Computes the exclusive batch end index, isolating heavy shaders into 1-shader batches.</summary>
	public static int SelectBatchEnd(IReadOnlyList<string> paths, int startIndex, int defaultPerFrame = PerFrame)
	{
		if (startIndex >= paths.Count)
		{
			return paths.Count;
		}

		if (IsHeavyShader(paths[startIndex]))
		{
			return startIndex + 1;
		}

		int limit = Math.Min(startIndex + Math.Max(1, defaultPerFrame), paths.Count);
		int end = startIndex + 1;
		while (end < limit && !IsHeavyShader(paths[end]))
		{
			end++;
		}
		return end;
	}

	/// <summary>
	/// Loads any per-driver warmup skip list, promotes an un-cleared crash breadcrumb matching
	/// <paramref name="driverFingerprint"/> into the skip list, and deletes stale/consumed breadcrumbs.
	/// </summary>
	public static HashSet<string> ConsumeCrashBreadcrumbAndLoadSkips(
		string activeFilePath,
		string skipFilePath,
		string driverFingerprint,
		out List<string> newlySkipped)
	{
		var skips = new HashSet<string>(StringComparer.Ordinal);
		newlySkipped = new List<string>();
		bool persistSkips = false;

		try
		{
			if (!string.IsNullOrEmpty(skipFilePath) && File.Exists(skipFilePath))
			{
				string[] lines = File.ReadAllLines(skipFilePath);
				if (lines.Length > 0 && string.Equals(lines[0].Trim(), driverFingerprint, StringComparison.Ordinal))
				{
					for (int i = 1; i < lines.Length; i++)
					{
						string entry = lines[i].Trim();
						if (entry.Length > 0)
						{
							skips.Add(entry);
						}
					}
				}
				else
				{
					File.Delete(skipFilePath);
				}
			}

			if (!string.IsNullOrEmpty(activeFilePath) && File.Exists(activeFilePath))
			{
				string[] lines = File.ReadAllLines(activeFilePath);
				if (lines.Length > 0 && string.Equals(lines[0].Trim(), driverFingerprint, StringComparison.Ordinal))
				{
					for (int i = 1; i < lines.Length; i++)
					{
						string entry = lines[i].Trim();
						if (entry.Length > 0 && skips.Add(entry))
						{
							newlySkipped.Add(entry);
							persistSkips = true;
						}
						else if (entry.Length > 0 && !newlySkipped.Contains(entry))
						{
							newlySkipped.Add(entry);
						}
					}
				}
				File.Delete(activeFilePath);
			}

			if (persistSkips && !string.IsNullOrEmpty(skipFilePath))
			{
				string? dir = Path.GetDirectoryName(skipFilePath);
				if (!string.IsNullOrEmpty(dir))
				{
					Directory.CreateDirectory(dir);
				}
				var sorted = new List<string>(skips);
				sorted.Sort(StringComparer.Ordinal);
				var output = new List<string>(1 + sorted.Count) { driverFingerprint };
				output.AddRange(sorted);
				File.WriteAllLines(skipFilePath, output);
			}
		}
		catch (Exception)
		{
		}

		return skips;
	}

	/// <summary>Writes and flushes the current warmup batch breadcrumb so a driver fault names its shaders.</summary>
	public static void WriteActiveBreadcrumb(string activeFilePath, string driverFingerprint, IReadOnlyList<string> batchPaths)
	{
		if (string.IsNullOrEmpty(activeFilePath))
		{
			return;
		}

		try
		{
			string? dir = Path.GetDirectoryName(activeFilePath);
			if (!string.IsNullOrEmpty(dir))
			{
				Directory.CreateDirectory(dir);
			}

			using var fs = new FileStream(activeFilePath, FileMode.Create, System.IO.FileAccess.Write, FileShare.Read, 4096, FileOptions.WriteThrough);
			using var writer = new StreamWriter(fs);
			writer.WriteLine(driverFingerprint);
			for (int i = 0; i < batchPaths.Count; i++)
			{
				writer.WriteLine(batchPaths[i]);
			}
			writer.Flush();
			fs.Flush(flushToDisk: true);
		}
		catch (Exception)
		{
		}
	}

	/// <summary>Deletes the active warmup breadcrumb after warmup completes cleanly.</summary>
	public static void ClearActiveBreadcrumb(string activeFilePath)
	{
		if (string.IsNullOrEmpty(activeFilePath))
		{
			return;
		}

		try
		{
			if (File.Exists(activeFilePath))
			{
				File.Delete(activeFilePath);
			}
		}
		catch (Exception)
		{
		}
	}

	private void Collect(string dir)
	{
		using DirAccess access = DirAccess.Open(dir);
		if (access is null)
		{
			return;
		}

		access.ListDirBegin();
		for (string name = access.GetNext(); name.Length != 0; name = access.GetNext())
		{
			string full = $"{dir}/{name}";
			if (access.CurrentIsDir())
			{
				if (!name.StartsWith('.'))
				{
					Collect(full);
				}

				continue;
			}

			// Exported PCKs list text resources with a .remap suffix; the load path is the
			// original name.
			if (name.EndsWith(".remap", System.StringComparison.Ordinal))
			{
				full = full.Substring(0, full.Length - ".remap".Length);
			}

			// Only the surface shader set this process draws (and dynamic weather shaders only when
			// dynamic weather is enabled in Modern mode).
			if (ShouldWarmShader(full, Refii.Level.Engine_DynamicSky.Enabled, Refii.Core.Engine_RendererMode.ClassicActive))
			{
				_paths.Add(full);
			}
		}

		access.ListDirEnd();
	}

	/// <summary>True for shader files belonging to the opt-in dynamic sky/weather subsystem.</summary>
	public static bool IsDynamicWeatherShader(string path) =>
		path.Replace('\\', '/').Contains("/level/environment/dynamic/", System.StringComparison.Ordinal);

	/// <summary>True for shaders exclusive to the Modern pipeline.</summary>
	public static bool IsModernPipelineShader(string path)
	{
		string p = path.Replace('\\', '/');
		return p.Contains("/material/standard_material", System.StringComparison.Ordinal) ||
			p.EndsWith("/material/families/tree_canopy.gdshader", System.StringComparison.Ordinal) ||
			p.Contains("/material/fur_shell", System.StringComparison.Ordinal) ||
			p.EndsWith("/material/tree_cards.gdshader", System.StringComparison.Ordinal) ||
			p.EndsWith("/level/environment/modern_mist.gdshader", System.StringComparison.Ordinal) ||
			p.EndsWith("/level/environment/sky.gdshader", System.StringComparison.Ordinal) ||
			p.EndsWith("/level/environment/weather.gdshader", System.StringComparison.Ordinal) ||
			p.EndsWith("/level/water/water.gdshader", System.StringComparison.Ordinal) ||
			p.Contains("/fx/fx_particle", System.StringComparison.Ordinal) ||
			p.EndsWith("/fx/fx_mesh_disp.gdshader", System.StringComparison.Ordinal) ||
			p.EndsWith("/fx/fx_magic_circle_remaster.gdshader", System.StringComparison.Ordinal);
	}

	/// <summary>True for shaders exclusive to the Classic pipeline.</summary>
	public static bool IsClassicPipelineShader(string path)
	{
		string p = path.Replace('\\', '/');
		return p.Contains("/material/classic_caster_depth", StringComparison.Ordinal) ||
			p.EndsWith("/Lighting/depth_prepass_marker.gdshader", StringComparison.Ordinal);
	}

	/// <summary>
	/// Returns whether <paramref name="path"/> should be pre-warmed at startup for this process.
	/// Dynamic sky/weather shaders are skipped whenever dynamic weather is disabled, and
	/// Modern/Classic pipeline-exclusive shaders are filtered by launch-locked mode.
	/// </summary>
	public static bool ShouldWarmShader(string path, bool dynamicWeatherEnabled, bool classicActive = false)
	{
		if (!path.EndsWith(".gdshader", System.StringComparison.Ordinal) ||
		    Engine_ShaderVariant.SkipWarm(path))
		{
			return false;
		}
		if (!dynamicWeatherEnabled && IsDynamicWeatherShader(path))
		{
			return false;
		}
		if (classicActive && IsModernPipelineShader(path))
		{
			return false;
		}
		if (!classicActive && IsClassicPipelineShader(path))
		{
			return false;
		}
		return true;
	}

	/// <summary>The backdrop behind the preparation text — the seal art, our own, shipped with
	/// the app rather than read from the banks, which are still mounting while this is up.</summary>
	public const string BackdropPath = "res://assets/ui/preparation_seal.png";

	public const string SmokeShaderPath = "res://src/Engine/material/preparation_smoke.gdshader";

	public const string SmokeNoisePath = "res://src/Engine/material/preparation_smoke_noise.tres";

	public const string MedallionShaderPath = "res://src/Engine/material/preparation_medallion.gdshader";

	/// <summary>
	/// STYLED LIKE THE GAME'S OWN LOAD SCREENS, but code-drawn: the real one draws bank art
	/// with the guest's fonts, and during warm-up the banks are still mounting and the guest
	/// does not exist. The seal backdrop over black ground, the gold the loading seal uses, a
	/// drawn spinner arc in the lower right where the game puts its own, and the text beside
	/// it. The picture covers the window keeping its aspect, so a wide or tall window crops
	/// the seal rather than letterboxing it; black shows only if the art is missing.
	/// </summary>
	private void BuildScreen()
	{
		_screen = new CanvasLayer { Layer = 120 };
		AddChild(_screen);

		// The canvas warm quads draw first, the opaque backdrop covers them.
		_canvasRoot = new Control();
		_screen.AddChild(_canvasRoot);

		_screen.AddChild(BuildSmokeBackground());

		if (ResourceLoader.Exists(BackdropPath) &&
			ResourceLoader.Load<Texture2D>(BackdropPath) is { } seal)
		{
			var medallionLayer = new Control
			{
				Name = "MedallionLayer",
				AnchorRight = 1.0f,
				AnchorBottom = 1.0f,
				MouseFilter = Control.MouseFilterEnum.Ignore,
			};
			_screen.AddChild(medallionLayer);

			var medallion = new TextureRect
			{
				Name = "Medallion",
				Texture = seal,
				AnchorRight = 1.0f,
				AnchorBottom = 1.0f,
				ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize,
				StretchMode = TextureRect.StretchModeEnum.KeepAspectCentered,
				TextureFilter = CanvasItem.TextureFilterEnum.LinearWithMipmaps,
			};

			if (ResourceLoader.Exists(MedallionShaderPath) &&
				ResourceLoader.Load<Shader>(MedallionShaderPath) is { } medallionShader)
			{
				medallion.Material = new ShaderMaterial { Shader = medallionShader };
			}

			medallionLayer.AddChild(medallion);
		}
		else
		{
			GD.Print($"[shader-warmup] no backdrop at {BackdropPath}; smoke ground only");
		}

		_spinner = new SpinnerArc
		{
			AnchorLeft = 1.0f,
			AnchorTop = 1.0f,
			AnchorRight = 1.0f,
			AnchorBottom = 1.0f,
			OffsetLeft = -96,
			OffsetTop = -96,
			OffsetRight = -40,
			OffsetBottom = -40,
		};
		_screen.AddChild(_spinner);

		_label = new Label
		{
			Text = "Preparing shaders",
			HorizontalAlignment = HorizontalAlignment.Right,
			VerticalAlignment = VerticalAlignment.Center,
			AnchorLeft = 0.0f,
			AnchorTop = 1.0f,
			AnchorRight = 1.0f,
			AnchorBottom = 1.0f,
			OffsetLeft = 40,
			OffsetTop = -96,
			OffsetRight = -112,
			OffsetBottom = -40,
		};
		_label.AddThemeColorOverride("font_color", Gold);
		_label.AddThemeFontSizeOverride("font_size", 22);
		_screen.AddChild(_label);
	}

	private static Control BuildSmokeBackground()
	{
		var smokeRect = new ColorRect
		{
			Name = "SmokeBackground",
			AnchorRight = 1.0f,
			AnchorBottom = 1.0f,
			Color = Colors.Black,
		};

		if (ResourceLoader.Exists(SmokeShaderPath) &&
			ResourceLoader.Load<Shader>(SmokeShaderPath) is { } shader)
		{
			var mat = new ShaderMaterial { Shader = shader };
			if (ResourceLoader.Exists(SmokeNoisePath) &&
				ResourceLoader.Load<Texture2D>(SmokeNoisePath) is { } noiseTex)
			{
				mat.SetShaderParameter("noise_texture", noiseTex);
			}
			else
			{
				var noise = new FastNoiseLite
				{
					NoiseType = FastNoiseLite.NoiseTypeEnum.Simplex,
					Frequency = 0.008f,
					FractalType = FastNoiseLite.FractalTypeEnum.Fbm,
					FractalOctaves = 4,
				};
				mat.SetShaderParameter("noise_texture", new NoiseTexture2D
				{
					Width = 512,
					Height = 512,
					Seamless = true,
					Noise = noise,
				});
			}

			smokeRect.Material = mat;
		}

		return smokeRect;
	}

	/// <summary>
	/// The loading spinner's shape without its art: a golden arc sweeping a dim ring. The
	/// game's own is a bank texture the mount has not produced yet.
	/// </summary>
	private sealed partial class SpinnerArc : Control
	{
		private float _angle;

		public override void _Draw()
		{
			_angle += 0.35f;
			Vector2 centre = Size * 0.5f;
			float radius = Mathf.Min(centre.X, centre.Y) - 4.0f;
			DrawArc(centre, radius, 0, Mathf.Tau, 48, GoldDim, 3.0f, true);
			DrawArc(centre, radius, _angle, _angle + Mathf.Tau * 0.28f, 24, Gold, 3.0f, true);
		}
	}

	private void BuildViewport()
	{
		// Its own world so nothing leaks into the game's; UpdateAlways so it renders during
		// the warm-up even though nothing else looks at it.
		_viewport = new SubViewport
		{
			Size = new Vector2I(128, 128),
			OwnWorld3D = true,
			World3D = new World3D(),
			RenderTargetUpdateMode = SubViewport.UpdateMode.Always,
		};
		AddChild(_viewport);

		_spatialRoot = new Node3D();
		_viewport.AddChild(_spatialRoot);

		_camera = new Camera3D { Position = new Vector3(0, 0, 4) };
		_viewport.AddChild(_camera);

		// Shadows on, so the depth and shadow pass pipelines warm alongside the colour ones.
		_viewport.AddChild(new DirectionalLight3D
		{
			ShadowEnabled = true,
			Rotation = new Vector3(-0.9f, 0.4f, 0.0f),
		});

		// Under `stable_light_counts` the game's draws all pair with several omni and spot
		// lights; the same fillers here warm that pipeline instead of the lightless one.
		Refii.Renderer.Mobile.MobileStableLightCounts.Configure(Refii.Core.Engine_RefiiConfig.Read(out _));
		Refii.Renderer.Mobile.MobileStableLightCounts.Mount(_viewport);
		Refii.Lighting.Engine_LevelAmbientOcclusion.EnsureFallbackTextureBound();
		Refii.Lighting.Engine_LevelShadowMaps.EnsureFallbackAtlasBound();
		Refii.Lighting.Engine_LevelStaticLighting.EnsureFallbackTexturesBound();
		Refii.Lighting.Engine_BakedLightTable.EnsureFallbackBound();
		Refii.Lighting.Engine_LightTable.EnsureFallbackBound();
		Refii.Ui.Engine_UiParticles.WarmQuadShader();

		_mesh = FullAttributeMesh();
		_figureView = Refii.Ui.Engine_UiFigureStage.WarmupView(ItemAttributeMesh());
		AddChild(_figureView);
		_quadMesh = new QuadMesh { Size = Vector2.One };
		_uiIconQuadMesh = UiIconQuadAttributeMesh();
		_uiTextMesh = UiTextAttributeMesh(includeUv2: false);
		_uiTextUv2Mesh = UiTextAttributeMesh(includeUv2: true);
		_fxBillboardMesh = FxBillboardAttributeMesh();
	}

	/// <summary>
	/// Matches the exact billboard/ribbon vertex layout emitted by <see cref="Refii.Fx.Engine_FxSystem"/>:
	/// Vertex, TexUV, TexUV2, Custom0 (RgbaFloat motion), and Custom1 (RgbaFloat HDR colour), with no Normal or Color stream.
	/// </summary>
	private static ArrayMesh FxBillboardAttributeMesh()
	{
		var arrays = new Godot.Collections.Array();
		arrays.Resize((int)Mesh.ArrayType.Max);
		arrays[(int)Mesh.ArrayType.Vertex] = new Vector3[]
		{
			new(-1, -1, 0), new(1, -1, 0), new(0, 1, 0),
		};
		arrays[(int)Mesh.ArrayType.TexUV] = new Vector2[]
		{
			new(0, 0), new(1, 0), new(0.5f, 1),
		};
		arrays[(int)Mesh.ArrayType.TexUV2] = new Vector2[]
		{
			Vector2.Zero, Vector2.Zero, Vector2.Zero,
		};
		arrays[(int)Mesh.ArrayType.Custom0] = new float[]
		{
			0, 0, 0, 0,
			0, 0, 0, 0,
			0, 0, 0, 0,
		};
		arrays[(int)Mesh.ArrayType.Custom1] = new float[]
		{
			1, 1, 1, 1,
			1, 1, 1, 1,
			1, 1, 1, 1,
		};

		var customFormat = (Mesh.ArrayFormat)(
			((long)Mesh.ArrayCustomFormat.RgbaFloat << (int)Mesh.ArrayFormat.FormatCustom0Shift) |
			((long)Mesh.ArrayCustomFormat.RgbaFloat << (int)Mesh.ArrayFormat.FormatCustom1Shift));
		var mesh = new ArrayMesh();
		Refii.Core.Engine_ArrayMeshes.AddSurface(mesh, Mesh.PrimitiveType.Triangles, arrays, null, null, customFormat);
		return mesh;
	}

	/// <summary>
	/// Matches the exact vertex format emitted by <see cref="Refii.Ui.Engine_UiTheme.IconQuad"/>:
	/// indexed triangles with Vertex, Normal, and TexUV1 (no Tangent, Color, or TexUV2).
	/// </summary>
	private static ArrayMesh UiIconQuadAttributeMesh()
	{
		var arrays = new Godot.Collections.Array();
		arrays.Resize((int)Mesh.ArrayType.Max);
		arrays[(int)Mesh.ArrayType.Vertex] = new Vector3[]
		{
			new(0, 0, 0), new(0, -1, 0), new(1, -1, 0), new(1, 0, 0),
		};
		arrays[(int)Mesh.ArrayType.Normal] = new Vector3[]
		{
			Vector3.Back, Vector3.Back, Vector3.Back, Vector3.Back,
		};
		arrays[(int)Mesh.ArrayType.TexUV] = new Vector2[]
		{
			new(0, 0), new(0, 1), new(1, 1), new(1, 0),
		};
		arrays[(int)Mesh.ArrayType.Index] = new int[] { 0, 1, 2, 0, 2, 3 };

		var mesh = new ArrayMesh();
		Refii.Core.Engine_ArrayMeshes.AddSurface(mesh, Mesh.PrimitiveType.Triangles, arrays);
		return mesh;
	}

	/// <summary>
	/// Matches the exact vertex formats emitted by <see cref="Refii.Ui.Engine_UiTextMesh"/>:
	/// indexed triangles with Vertex, Normal, Color, TexUV1, and optional TexUV2 (no Tangent).
	/// </summary>
	private static ArrayMesh UiTextAttributeMesh(bool includeUv2)
	{
		var arrays = new Godot.Collections.Array();
		arrays.Resize((int)Mesh.ArrayType.Max);
		arrays[(int)Mesh.ArrayType.Vertex] = new Vector3[]
		{
			new(-1, -1, 0), new(1, -1, 0), new(1, 1, 0), new(-1, 1, 0),
		};
		arrays[(int)Mesh.ArrayType.Normal] = new Vector3[]
		{
			new(0, 0, 1), new(0, 0, 1), new(0, 0, 1), new(0, 0, 1),
		};
		arrays[(int)Mesh.ArrayType.Color] = new Color[]
		{
			Colors.White, Colors.White, Colors.White, Colors.White,
		};
		arrays[(int)Mesh.ArrayType.TexUV] = new Vector2[]
		{
			new(0, 0), new(1, 0), new(1, 1), new(0, 1),
		};
		if (includeUv2)
		{
			arrays[(int)Mesh.ArrayType.TexUV2] = new Vector2[]
			{
				Vector2.Zero, Vector2.Zero, Vector2.Zero, Vector2.Zero,
			};
		}
		arrays[(int)Mesh.ArrayType.Index] = new int[] { 0, 1, 2, 0, 2, 3 };

		var mesh = new ArrayMesh();
		Refii.Core.Engine_ArrayMeshes.AddSurface(mesh, Mesh.PrimitiveType.Triangles, arrays);
		return mesh;
	}

	/// <summary>
	/// A triangle carrying every attribute our real meshes use — position, normal, tangent,
	/// colour, two UV channels. Pipelines key on the vertex format, so warming with a plain
	/// quad would leave the formats the .mdl meshes actually use cold.
	/// </summary>
	private static ArrayMesh FullAttributeMesh()
	{
		var mesh = new ArrayMesh();
		Refii.Core.Engine_ArrayMeshes.AddSurface(mesh, Mesh.PrimitiveType.Triangles, FullAttributes());
		return mesh;
	}

	/// <summary>The vertex layout of an item model: <see cref="FullAttributeMesh"/>'s without TexUV2, indexed.</summary>
	private static ArrayMesh ItemAttributeMesh()
	{
		Godot.Collections.Array arrays = FullAttributes();
		arrays[(int)Mesh.ArrayType.TexUV2] = default;
		arrays[(int)Mesh.ArrayType.Index] = new int[] { 0, 1, 2 };
		var mesh = new ArrayMesh();
		Refii.Core.Engine_ArrayMeshes.AddSurface(mesh, Mesh.PrimitiveType.Triangles, arrays);
		return mesh;
	}

	private static Godot.Collections.Array FullAttributes()
	{
		var arrays = new Godot.Collections.Array();
		arrays.Resize((int)Mesh.ArrayType.Max);
		arrays[(int)Mesh.ArrayType.Vertex] = new Vector3[]
		{
			new(-1, -1, 0), new(1, -1, 0), new(0, 1, 0),
		};
		arrays[(int)Mesh.ArrayType.Normal] = new Vector3[]
		{
			new(0, 0, 1), new(0, 0, 1), new(0, 0, 1),
		};
		arrays[(int)Mesh.ArrayType.Tangent] = new float[]
		{
			1, 0, 0, 1, 1, 0, 0, 1, 1, 0, 0, 1,
		};
		arrays[(int)Mesh.ArrayType.Color] = new Color[]
		{
			new(1, 1, 1), new(1, 1, 1), new(1, 1, 1),
		};
		arrays[(int)Mesh.ArrayType.TexUV] = new Vector2[]
		{
			new(0, 0), new(1, 0), new(0.5f, 1),
		};
		arrays[(int)Mesh.ArrayType.TexUV2] = new Vector2[]
		{
			new(0, 0), new(1, 0), new(0.5f, 1),
		};

		return arrays;
	}

	/// <summary>Above touch controls (140) and below Options (150): blocks stray taps during boot.</summary>
	private const int StartupScreenLayer = 145;

	private bool _screenOnly;
	private string _startupStatus = string.Empty;

	/// <summary>Shows the startup screen with <paramref name="status"/> beside the spinner unless warm-up already owns it.</summary>
	public static void BeginStartupScreen(Node parent, string status)
	{
		if (_instance is { } live && IsInstanceValid(live))
		{
			return;
		}

		_instance = new Engine_ShaderWarmup
		{
			Name = "StartupScreen",
			_screenOnly = true,
			_startupStatus = status,
		};
		parent.AddChild(_instance);
	}

	/// <summary>Hides the startup screen and pauses its music while a video covers the viewport.</summary>
	public static void ShowStartupScreen(bool shown, bool music)
	{
		if (_instance is not { _screenOnly: true } screen || !IsInstanceValid(screen) || screen._screen is null)
		{
			return;
		}

		screen._screen.Visible = shown;
		if (screen._musicPlayer is { } player && IsInstanceValid(player))
		{
			player.StreamPaused = !(shown && music);
		}
	}

	/// <summary>Builds the startup screen and its music without compiling pipelines; marks warm-up done.</summary>
	private bool ReadyStartupScreen()
	{
		if (!_screenOnly)
		{
			return false;
		}

		Done = true;
		BuildScreen();
		_screen.Layer = StartupScreenLayer;
		_label.Text = _startupStatus;
		TryRequestWarmupMusic();
		return true;
	}
}
