using System.Linq;
using System.Collections.Generic;
using System.Text;
using System.Text.Json;
using Godot;
using Refii.Ui;

namespace Refii.Game;

/// <summary>
/// A local debug channel into the RUNNING game — one newline-delimited JSON request per line,
/// one response per line, on 127.0.0.1.
///
/// WHY. Every diagnostic in this project is a `GD.Print` decided before the run: a question
/// nobody anticipated costs an edit, a package build, a codegen and a load — ten minutes to ask
/// one thing, which is why so much of the logging is speculative and so much of it is noise.
/// And nothing here could SEE: every visual defect on these screens was found by a person
/// looking at the game and describing it, while the logs said `slide=1 contents.x=0` and left
/// the geometry to be inferred.
///
/// This makes the running game answerable instead. `shot` writes a PNG of the window, `state`
/// says which screen the guest has up and what the owned list holds, `press` drives the pad,
/// and `elements` dumps a presentation's tree with the positions and opacities that a page bug
/// actually lives in.
///
/// The `threads`, `objects`, `perf`, `exports`, `cvars`, `cvar-set`, `vfs` and `sockets` ops
/// reach through the host bridge into the ReXGlue runtime itself — guest backtraces, the kernel
/// handle table, live counters, the export tables, the cvar registry and the VFS — so a frozen
/// run names its own stuck thread instead of needing gdb as a parent.
///
/// OFF UNLESS ASKED, AND LOOPBACK ONLY. `REFII_DEBUG_PORT` turns it on; it binds 127.0.0.1 and
/// nothing else, so it is not reachable from another machine. A shipped run never sets it.
///
/// The socket is served from `_Process`, on Godot's own thread, because everything it reads —
/// the scene tree, the viewport, the UI model — belongs to that thread. There is no locking
/// here and there must not need to be.
/// </summary>
public partial class GameDebugServer
{

	private void RecordFlight(double delta)
	{
		_flightDue -= delta;
		if (_flightDue > 0)
		{
			return;
		}

		_flightDue = 1.0;
		try
		{
			string path = _flightLogPath ??= FlightLogPath;
			if (++_flightWritesSinceSizeCheck >= 60)
			{
				_flightWritesSinceSizeCheck = 0;
				if (System.IO.File.Exists(path) &&
					new System.IO.FileInfo(path).Length > 2_000_000)
				{
					System.IO.File.Move(path, path + ".1", overwrite: true);
				}
			}

			var line = new Dictionary<string, object?>
			{
				["t"] = System.DateTime.UtcNow.ToString("HH:mm:ss"),
				["up"] = (int)Uptime.Elapsed.TotalSeconds,
				["boot"] = BootId,
				["guest"] = HostBridgeUp(),
			};
			if (Engine_UiSource.Current.GetInGameScreens() is { } screens)
			{
				line["screen"] = screens.Current.ToString();
			}

			var threads = new List<string>();
			foreach (Refii.Host.HostBridge.GuestThreadInfo info in
				Refii.Host.HostBridge.GetGuestThreads())
			{
				if (info.IsGuestThread)
				{
					threads.Add($"{info.Tid}:{info.R1:X8}:{info.Lr:X8}");
				}
			}

			if (threads.Count > 0)
			{
				line["threads"] = threads;
			}

			System.IO.File.AppendAllText(path, Refii.Core.Engine_Json.Serialize(line) + "\n");
		}
		catch (System.Exception)
		{
			// The recorder must never take the game down; a missed beat is a missed beat.
		}
	}

	/// <summary>
	/// Brings the plain-light population to <paramref name="want"/>.
	/// </summary>
	/// <remarks>
	/// Only position and range are set; every other property stays at Godot's default, so the
	/// comparison against a placed fixture isolates what we do to a light. The range matches the
	/// fixtures' own scale (`placed_light_range` 1.5 over a shipped 5-6 m torch).
	/// </remarks>
	private void SetTestLights(int want)
	{
		for (int i = _testLights.Count - 1; i >= want; --i)
		{
			if (GodotObject.IsInstanceValid(_testLights[i]))
			{
				_testLights[i].QueueFree();
			}

			_testLights.RemoveAt(i);
		}

		if (want == 0 || _testLights.Count >= want)
		{
			return;
		}

		// Parented to the camera's parent, not the camera, so the lights stay static like the
		// fixtures they are compared against.
		Camera3D? camera = GetViewport()?.GetCamera3D();
		Node3D? host = camera?.GetParent() as Node3D ?? camera;
		if (camera is null || host is null)
		{
			return;
		}

		Vector3 eye = camera.GlobalPosition;
		for (int i = _testLights.Count; i < want; ++i)
		{
			float angle = i * 2.399963f;          // the golden angle, so a ring does not stripe
			float radius = 3.0f + ((i % 7) * 1.5f);
			var light = new OmniLight3D
			{
				Name = $"TestLight{i}",
				OmniRange = 9.0f,
			};

			// In the tree first: `Position` is local, and the level root mirrors X.
			host.AddChild(light);
			light.GlobalPosition = eye + new Vector3(
				Mathf.Cos(angle) * radius, 1.5f + ((i % 3) * 0.75f), Mathf.Sin(angle) * radius);
			_testLights.Add(light);
		}
	}

	private void ProcessBody(double delta)
	{
		ReleaseHeldKey();
		TickDebugIdleQuit();
		ReleaseHeldMouse();
		GameDebugJoypad.Tick();
		if (_server is null)
		{
			return;
		}

		while (_server.IsConnectionAvailable())
		{
			_clients.Add(_server.TakeConnection());
		}

		if (!_arenaPublished)
		{
			Publish();
		}

		RecordFlight(delta);

		ServeWaits();

		for (int i = _clients.Count - 1; i >= 0; --i)
		{
			StreamPeerTcp client = _clients[i];
			client.Poll();
			if (client.GetStatus() != StreamPeerTcp.Status.Connected)
			{
				_clients.RemoveAt(i);
				continue;
			}

			int available = client.GetAvailableBytes();
			if (available <= 0)
			{
				continue;
			}

			string text = Encoding.UTF8.GetString(client.GetData(available)[1].AsByteArray());
			foreach (string line in text.Split('\n'))
			{
				string request = line.Trim();
				if (request.Length != 0)
				{
					NoteDebugIdleQuitActivity();
					Respond(client, request);
				}
			}
		}
	}

	/// <summary>Reads the active drawn camera on the main thread, without camera or input setters.</summary>
	/// <returns>Finite global axes and available active-region/guest mappings, or null without a valid camera.</returns>
	private Dictionary<string, object?>? CaptureCameraTelemetry()
	{
		Camera3D? camera = GetViewport().GetCamera3D();
		if (camera is null || !GodotObject.IsInstanceValid(camera) || !camera.IsInsideTree()) return null;
		Node3D? region = null;
		var sky = Refii.Level.Engine_SkyEnvironmentNode.Current;
		if (sky is not null && GodotObject.IsInstanceValid(sky) && sky.IsInsideTree() &&
			sky.GetParent() is Node3D candidate && GodotObject.IsInstanceValid(candidate) &&
			candidate.IsInsideTree() && candidate.GetParent() is GameWorld world &&
			ReferenceEquals(camera.GetParent(), world)) region = candidate;
		return GameCameraTelemetry.Describe(camera.GlobalTransform, camera.Fov,
			region?.GlobalTransform, usesGuestWorldMap: region is not null);
	}

	/// <summary>The mod command that sets the game clock to <paramref name="hours"/> (clamped 0..24); null when not finite.</summary>
	internal static string? TimeOfDayCommand(double hours) => double.IsFinite(hours)
		? "set_time_of_day " + System.Math.Clamp(hours, 0d, 24d).ToString("R", System.Globalization.CultureInfo.InvariantCulture)
		: null;

	/// <summary>Copies render telemetry and represents unavailable floating-point fields as JSON null.</summary>
	/// <remarks>The clock fit is NaN before its first sample and OS-dependent measurements may be
	/// unavailable. Strict JSON rejects NaN and infinity; reporting null preserves that distinction
	/// from a measured zero, although most replies now send them as named literals (ReplyOptions).
	/// Render's fields have scalar values or separately validated finite camera objects, so only
	/// its top-level floats need adaptation here.</remarks>
	/// <param name="source">Borrowed render fields; its values and dictionary remain unchanged.</param>
	/// <returns>A detached scalar dictionary retaining finite values, their types and explicit nulls.</returns>
	internal static Dictionary<string, object?> FiniteRenderTelemetry(
		IReadOnlyDictionary<string, object?> source)
	{
		System.ArgumentNullException.ThrowIfNull(source);
		var snapshot = new Dictionary<string, object?>(source.Count, System.StringComparer.Ordinal);
		foreach ((string key, object? value) in source)
		{
			snapshot[key] = value switch
			{
				double number when !double.IsFinite(number) => null,
				float number when !float.IsFinite(number) => null,
				_ => value,
			};
		}
		return snapshot;
	}

	/// <summary>
	/// Every response carries WHO ANSWERED IT. Without this a client cannot tell a fresh game
	/// from the previous one on the same port, and a stale answer looks exactly like a current
	/// one — the failure this whole handshake exists to prevent.
	/// </summary>
	private static Dictionary<string, object?> SkyReadout()
	{
		Vector3 sun = Refii.Models.Engine_ClassicTheme.SunDirection;
		Vector3 colour = Refii.Models.Engine_ClassicTheme.SunColour;
		Camera3D? camera = ((SceneTree)Engine.GetMainLoop()).Root.GetViewport().GetCamera3D();
		// The guest's axes to Godot's: (-x, z, y).
		float facing = camera is null ? -2f : (-camera.GlobalBasis.Z).Dot(Refii.Core.Engine_GuestCoords.GuestToGodot(sun));
		float[] visibility = { -1f, -1f };
		if (Refii.Lighting.Engine_ClassicSkyLayers.Visibility?.GetImage() is { } image && image.GetWidth() >= 2)
		{
			visibility[0] = image.GetPixel(0, 0).R;
			visibility[1] = image.GetPixel(1, 0).R;
		}
		float Param(int index) => Refii.Models.Engine_ClassicTheme.Param(index);
		return new Dictionary<string, object?>
		{
			["sunIntensity"] = Param(7),
			["glareIntensity"] = Param(100),
			["glareSize"] = Param(101),
			["discSize"] = Param(92),
			["discIntensity"] = Param(94),
			["sunColour"] = new[] { colour.X, colour.Y, colour.Z },
			["sunDirection"] = new[] { sun.X, sun.Y, sun.Z },
			["facing"] = facing,
			["sunVisibility"] = visibility[0],
			["moonVisibility"] = visibility[1],
			["glareColour"] = new[]
			{
				colour.X * Param(100) * facing * facing * System.MathF.Max(visibility[0], 0f) * System.MathF.Max(visibility[0], 0f),
				colour.Y * Param(100) * facing * facing * System.MathF.Max(visibility[0], 0f) * System.MathF.Max(visibility[0], 0f),
				colour.Z * Param(100) * facing * facing * System.MathF.Max(visibility[0], 0f) * System.MathF.Max(visibility[0], 0f),
			},
			["glareTexture"] = $"{Refii.Models.Engine_ClassicTheme.TopHash(Refii.Models.Engine_ClassicTheme.SlotSunGlare):X8}",
			// Where the camera says the sun is (sign-free, as the halo layer projects) against
			// where the post chain's sprites put it, and the projection those sprites read.
			["sunScreenCamera"] = camera is not null && Refii.Lighting.Engine_PostFxParams.ProjectSun(Refii.Core.Engine_GuestCoords.GuestToGodot(sun), camera, out Vector2 uv, out _)
				? new[] { uv.X, uv.Y } : null,
			["sunScreenSprites"] = new[] { Refii.Lighting.Engine_PostFxEffect.LastSunDisc.X, Refii.Lighting.Engine_PostFxEffect.LastSunDisc.Y },
			["spriteProjection"] = new[] { Refii.Lighting.Engine_PostFxEffect.LastProjection.X, Refii.Lighting.Engine_PostFxEffect.LastProjection.Y,
				Refii.Lighting.Engine_PostFxEffect.LastProjection.Z, Refii.Lighting.Engine_PostFxEffect.LastProjection.W },
			["cameraFov"] = camera?.Fov ?? -1f,
		};
	}

	/// <summary>
	/// The stated effect transforms beside what the walk placed for the same instance, so the
	/// two can be compared on one screen. `walk` is our drawn position; `p0..p3` are the raw
	/// lanes the guest handed `sub_832325A8`. Whichever three lanes track `walk` on the effects
	/// the walk gets RIGHT are x, y and z.
	/// </summary>
	private static List<Dictionary<string, object?>> StatedFxRows()
	{
		var rows = new List<Dictionary<string, object?>>();
		var stated = new List<Refii.Host.HostBridge.GuestStatedFx>();
		if (Refii.Host.HostBridge.GetStatedFx(stated) == 0)
		{
			return rows;
		}

		for (int i = 0; i < stated.Count && i < 24; ++i)
		{
			Refii.Host.HostBridge.GuestStatedFx fx = stated[i];
			rows.Add(new Dictionary<string, object?>
			{
				["instance"] = $"{fx.Instance:X8}",
				["seq"] = fx.Sequence,
				["p"] = new[] { fx.P0, fx.P1, fx.P2, fx.P3 },
				["q"] = new[] { fx.Q0, fx.Q1, fx.Q2, fx.Q3 },
				["walk"] = GameFx.Current?.DescribePlacement(fx.Instance),
			});
		}

		return rows;
	}

	private Dictionary<string, object?>? TryAnswerWorldAndCullingOp(string op, JsonElement root)
	{
		switch (op)
		{
			case "gdb":
			{
				// A GDB record by hash, named and with its fields, from every database the
				// equipment indexes hold. What a guest-stated hash IS, without a rebuild.
				uint hash = root.TryGetProperty("hash", out JsonElement h)
					? System.Convert.ToUInt32(h.GetString() ?? "0", 16)
					: 0u;
				// `name` searches every database's record names (case-insensitive substring)
				// and answers with the matches, hash and name, instead of one record's fields.
				if (root.TryGetProperty("name", out JsonElement nm) && nm.ValueKind == JsonValueKind.String)
				{
					string wanted = nm.GetString() ?? string.Empty;
					var matches = new List<string>();
					if (Refii.Gdb.Engine_GdbCatalog.All is { } catalog)
					{
						foreach (Refii.Gdb.GdbView view in catalog.Views)
						{
							foreach ((uint recordHash, string recordName) in view.RecordNames)
							{
								if (recordName.Contains(wanted, System.StringComparison.OrdinalIgnoreCase) && matches.Count < 200)
								{
									matches.Add($"{recordHash:X8} {recordName}");
								}
							}
						}
					}

					return Ok(new Dictionary<string, object?> { ["name"] = wanted, ["matches"] = matches });
				}

				var found = new List<object?>();
				var databases = new List<(string, Refii.Gdb.GdbMulti?)>
				{
					("all", Refii.Gdb.Engine_GdbCatalog.All),
					("clothing", Refii.Equipment.Engine_ClothingIndex.Database),
					("items", Refii.Equipment.Engine_ItemIndex.Database),
				};
				foreach ((string label, Refii.Gdb.GdbMulti? multi) in databases)
				{
					if (multi is null || !multi.TryLookup(hash, out Refii.Gdb.GdbCursor cursor))
					{
						continue;
					}

					var fields = new List<string>();
					foreach ((uint fieldHash, Refii.Gdb.GdbFieldType type, uint raw) in multi.InheritedFields(cursor))
					{
						string fieldName = multi.NameOf(fieldHash);
						string value = type is Refii.Gdb.GdbFieldType.Reference or Refii.Gdb.GdbFieldType.ResourceReference
							? $"{raw:X8} '{multi.NameOf(raw)}'"
							: $"{raw:X8}";
						fields.Add($"{(fieldName.Length != 0 ? fieldName : fieldHash.ToString("X8"))} [{type}] = {value}");
					}

					found.Add(new Dictionary<string, object?>
					{
						["database"] = label,
						["name"] = multi.NameOf(hash),
						["fields"] = fields,
					});
				}

				Refii.Equipment.ItemDetail? detail = Refii.Entities.Engine_HiddenClusters.DetailFor(hash);
				return Ok(new Dictionary<string, object?>
				{
					["hash"] = $"{hash:X8}",
					["records"] = found,
					["clustersCovered"] = detail?.ClustersCovered,
					["femaleClustersCovered"] = detail?.FemaleClustersCovered,
					["openClustersCovered"] = detail?.OpenClustersCovered,
					["bodyAreasCovered"] = detail is null ? null : $"{detail.BodyAreasCovered:X8}",
					["wornModel"] = detail?.WornModelPath,
				});
			}

			case "vfs":
			{
				string path = root.TryGetProperty("path", out JsonElement p)
					? p.GetString() ?? string.Empty
					: string.Empty;
				if (path.Length == 0)
				{
					return new Dictionary<string, object?>
					{
						["ok"] = false, ["error"] = "vfs needs a path",
					};
				}

				if (Refii.Host.HostBridge.VfsResolve(path) is not { } resolved)
				{
					return new Dictionary<string, object?>
					{
						["ok"] = false, ["error"] = "no VFS — the guest is not up",
					};
				}

				return Ok(new Dictionary<string, object?>
				{
					["path"] = path,
					["found"] = resolved.Found,
					["rootIsLink"] = resolved.RootIsLink,
					["absolute"] = resolved.AbsolutePath,
					["linkTarget"] = resolved.LinkTarget,
					["size"] = resolved.Size,
					["attributes"] = $"{resolved.Attributes:X}",
				});
			}

			case "timeofday":
			{
				// {"op":"timeofday","hours":0.83}: the mod API's set_time_of_day command (the guest's own
				// clock setter; runs with no mod mounted, needs the world up). No "hours": asks the clock, and
				// answers the hours the last ask returned (null until one has; send it twice).
				if (root.TryGetProperty("hours", out JsonElement th))
				{
					string? command = TimeOfDayCommand(th.ValueKind == JsonValueKind.Number ? th.GetDouble() : double.NaN);
					if (command is null)
					{
						return new Dictionary<string, object?>
						{
							["ok"] = false, ["error"] = "timeofday needs finite hours",
						};
					}

					Refii.Host.HostBridge.PostModCommand(command);
					return Ok(new Dictionary<string, object?> { ["posted"] = command });
				}

				Refii.Mods.ModHostQueries.Ask("time_of_day", string.Empty, fields =>
				{
					if (fields.TryGetValue("hours", out object? h) && h is System.IConvertible c)
					{
						_lastTimeOfDay = c.ToDouble(System.Globalization.CultureInfo.InvariantCulture);
					}
				});
				return Ok(new Dictionary<string, object?> { ["hours"] = _lastTimeOfDay });
			}

			case "lights":
			{
				// THE NEAREST PLACED LIGHTS, as Godot holds them: what a fixture states and
				// whether it is visible, so "the lamp lights nothing" is answered by its numbers
				// (range, energy, fade) rather than by a screenshot.
				int take = root.TryGetProperty("count", out JsonElement lc) && lc.ValueKind == JsonValueKind.Number
					? System.Math.Clamp(lc.GetInt32(), 1, 64) : 12;
				var snapshot = new List<Light3D>();
				Refii.Lighting.Engine_LevelLights.SnapshotLights(snapshot);
				Vector3 eye = GetViewport()?.GetCamera3D()?.GlobalPosition ?? Vector3.Zero;
				var rows = new List<(float Distance, Light3D Light)>();
				foreach (Light3D light in snapshot)
				{
					if (light.IsInsideTree())
					{
						rows.Add((eye.DistanceTo(light.GlobalPosition), light));
					}
				}

				rows.Sort((a, b) => a.Distance.CompareTo(b.Distance));
				var described = new List<string>();
				foreach ((float distance, Light3D light) in rows.GetRange(0, System.Math.Min(take, rows.Count)))
				{
					float range = light is OmniLight3D omni ? omni.OmniRange : light is SpotLight3D spot ? spot.SpotRange : 0f;
					float softCore = Refii.Lighting.Engine_LevelLights.VolumetricSoftCoreOf(light);
					Vector3 p = light.GlobalPosition;
					described.Add(
						$"{light.Name} d={distance:0.0} at=({p.X:0.0},{p.Y:0.0},{p.Z:0.0}) range={range:0.0} " +
						$"energy={light.LightEnergy:0.00} colour=({light.LightColor.R:0.00},{light.LightColor.G:0.00},{light.LightColor.B:0.00}) " +
						$"fade={(light.DistanceFadeEnabled ? $"{light.DistanceFadeBegin:0}+{light.DistanceFadeLength:0}" : "off")} " +
						$"visible={light.Visible} shadow={light.ShadowEnabled} cull=0x{light.LightCullMask:X8} " +
						$"host={(light.HasMeta(Refii.Lighting.Engine_LightZones.HostRecordMeta) ? $"0x{(uint)light.GetMeta(Refii.Lighting.Engine_LightZones.HostRecordMeta).AsInt64():X8}" : "-")}" +
						(softCore > 0f ? $" softCore={softCore:0.0}" : string.Empty));
				}

				return Ok(new Dictionary<string, object?>
				{
					["total"] = snapshot.Count,
					["visible"] = snapshot.Count(l => l.Visible),
					["fading"] = snapshot.Count(l => l.DistanceFadeEnabled),
					["eye"] = $"({eye.X:0.0},{eye.Y:0.0},{eye.Z:0.0})",
					["lights"] = described,
					["fxLights"] = Refii.Game.GameFx.Current?.DescribeLights(eye, take) ?? new List<string>(),
				});
			}

			case "hdr_stats":
			{
				Viewport? vp = GetViewport();
				Window? win = vp as Window ?? GetWindow();
				Image? img = vp?.GetTexture()?.GetImage();
				if (img is null || img.IsEmpty())
				{
					return new Dictionary<string, object?> { ["ok"] = false, ["error"] = "no viewport image available" };
				}

				const int Main = (int)DisplayServer.MainWindowId;
				bool hdrEnabled = DisplayServer.WindowIsHdrOutputEnabled(Main);
				float refNits = DisplayServer.WindowGetHdrOutputCurrentReferenceLuminance(Main);
				float peakNits = DisplayServer.WindowGetHdrOutputCurrentMaxLuminance(Main);
				float headroom = Refii.Lighting.Engine_PostFxParams.OutputHeadroom;
				float emissionBoost = Refii.Lighting.Engine_PostFxParams.EmissionBoost;
				int toneCurveMode = Refii.Lighting.Engine_PostFxParams.ToneCurveMode;
				bool wideGamut = Refii.Lighting.Engine_PostFxParams.HdrWideGamut;

				Image.Format fmt = img.GetFormat();
				bool isLinear = fmt is Image.Format.Rgbah or Image.Format.Rgbaf || (win?.UseHdr2D ?? false);
				int w = img.GetWidth();
				int h = img.GetHeight();
				int stride = root.TryGetProperty("stride", out JsonElement st) && st.ValueKind == JsonValueKind.Number
					? System.Math.Clamp(st.GetInt32(), 1, 16) : 4;

				int estCap = ((w / stride) + 1) * ((h / stride) + 1);
				var lums = new List<float>(estCap);
				var peaks = new List<float>(estCap);
				float minChan = float.MaxValue;
				float minR = float.MaxValue;
				float minG = float.MaxValue;
				float minB = float.MaxValue;
				float maxChan = 0.0f;
				int above1 = 0;
				int above2 = 0;
				int negScRgbCount = 0;
				int outOfRec2020Count = 0;

				for (int y = 0; y < h; y += stride)
				{
					for (int x = 0; x < w; x += stride)
					{
						Color c = img.GetPixel(x, y);
						float lo = System.MathF.Min(c.R, System.MathF.Min(c.G, c.B));
						float hi = System.MathF.Max(c.R, System.MathF.Max(c.G, c.B));
						float lum = Refii.Lighting.Engine_PostFxModel.Luminance(c.R, c.G, c.B);
						if (lo < minChan) minChan = lo;
						if (c.R < minR) minR = c.R;
						if (c.G < minG) minG = c.G;
						if (c.B < minB) minB = c.B;
						if (hi > maxChan) maxChan = hi;
						if (hi > 1.001f) above1++;
						if (hi > 2.0f) above2++;
						if (lo < -0.001f)
						{
							negScRgbCount++;
							Vector3 rec2020 = Refii.Lighting.Engine_PostFxModel.Rec709ToRec2020(new Vector3(c.R, c.G, c.B));
							if (System.MathF.Min(rec2020.X, System.MathF.Min(rec2020.Y, rec2020.Z)) < -0.002f)
							{
								outOfRec2020Count++;
							}
						}
						lums.Add(lum);
						peaks.Add(hi);
					}
				}

				lums.Sort();
				peaks.Sort();
				int n = peaks.Count;
				float P(List<float> list, float q) => n == 0 ? 0f : list[System.Math.Clamp((int)(q * (n - 1)), 0, n - 1)];

				return Ok(new Dictionary<string, object?>
				{
					["hdrEnabled"] = hdrEnabled,
					["useHdr2D"] = win?.UseHdr2D ?? false,
					["imageFormat"] = fmt.ToString(),
					["isLinear"] = isLinear,
					["size"] = $"{w}x{h}",
					["samples"] = n,
					["referenceNits"] = refNits,
					["peakNits"] = peakNits,
					["headroom"] = headroom,
					["emissionBoost"] = emissionBoost,
					["toneCurveMode"] = toneCurveMode,
					["wideGamut"] = wideGamut,
					["minChannel"] = n == 0 ? 0f : minChan,
					["minChannelRGB"] = new Dictionary<string, object?>
					{
						["r"] = n == 0 ? 0f : minR,
						["g"] = n == 0 ? 0f : minG,
						["b"] = n == 0 ? 0f : minB,
					},
					["pctNegativeScRgb"] = n > 0 ? (100.0 * negScRgbCount / n) : 0.0,
					["pctOutOfRec2020"] = n > 0 ? (100.0 * outOfRec2020Count / n) : 0.0,
					["max"] = maxChan,
					["estimatedPeakNits"] = maxChan * (refNits > 0f ? refNits : 200f),
					["pctAbove1_0"] = n > 0 ? (100.0 * above1 / n) : 0.0,
					["pctAbove2_0"] = n > 0 ? (100.0 * above2 / n) : 0.0,
					["maxChannelPercentiles"] = new Dictionary<string, object?>
					{
						["p50"] = P(peaks, 0.50f),
						["p90"] = P(peaks, 0.90f),
						["p99"] = P(peaks, 0.99f),
						["p99_9"] = P(peaks, 0.999f),
					},
					["lumaPercentiles"] = new Dictionary<string, object?>
					{
						["p50"] = P(lums, 0.50f),
						["p90"] = P(lums, 0.90f),
						["p99"] = P(lums, 0.99f),
						["p99_9"] = P(lums, 0.999f),
					},
				});
			}

			case "fx":
			{
				// The drawn live effects nearest the eye: which effect each guest handle resolved to,
				// where we placed it, the intensity the guest states for it, and what our simulation holds.
				int take = root.TryGetProperty("count", out JsonElement fc) && fc.ValueKind == JsonValueKind.Number
					? System.Math.Clamp(fc.GetInt32(), 1, 128) : 16;
				Vector3 eye = GetViewport()?.GetCamera3D()?.GlobalPosition ?? Vector3.Zero;
				GameFx? feed = GameFx.Current;
				return Ok(new Dictionary<string, object?>
				{
					["drawn"] = feed?.DrawnCount ?? 0,
					["mutedByHost"] = feed?.MutedByHostCount ?? 0,
					["recipesActive"] = Refii.Fx.Engine_FxRecipes.ActiveCount,
					["recipesLoaded"] = Refii.Fx.Engine_FxRecipes.All.Count,

					// The walk's saturation. The guest appends new nodes at the end of its vector, so a full
					// buffer means the NEWEST effects were cut.
					["nodesRead"] = feed?.NodesRead ?? 0,
					["nodesSaturated"] = Refii.Host.HostBridge.ActiveFxSaturated,

					// The hook against the walk: both key on the particle instance pointer, so the rows line
					// up. `statedCount` of 0 means the hook is not in this build.
					["statedCount"] = Refii.Host.HostBridge.StatedFxCount(),
					["placedFromStated"] = GameFx.StatedPlacements,
					["placedFromWalk"] = GameFx.WalkedPlacements,
					["visualsBuilt"] = Refii.Fx.Engine_FxSystem.VisualsBuilt,
					["visualsChainedAway"] = Refii.Fx.Engine_FxSystem.ChainedNoVisuals,
					["visualsChainedButDrawable"] = Refii.Fx.Engine_FxSystem.ChainedButDrawable,
					["visualsBuiltEmpty"] = Refii.Fx.Engine_FxSystem.BuiltButEmpty,
					["emitZeroSize"] = Refii.Fx.Engine_FxSystem.SkipZeroSize,
					["emitZeroAlpha"] = Refii.Fx.Engine_FxSystem.SkipZeroAlpha,
					["emitEarlyReject"] = Refii.Fx.Engine_FxSystem.SkipEarly,
					["emitEmitterRejects"] = Refii.Fx.Engine_FxSystem.SkipEmitters,
					["emitBillboards"] = Refii.Fx.Engine_FxSystem.EmittedBillboards,
					["batchMaterialHits"] = Refii.Fx.Engine_FxSystem.BatchMaterialHits,
					["batchMaterialMisses"] = Refii.Fx.Engine_FxSystem.BatchMaterialMisses,
					["batchMissedNames"] = string.Join(" ", Refii.Fx.Engine_FxSystem.MissedNames),
					["stated"] = StatedFxRows(),
					["frozenSinceLastRead"] = Refii.Fx.FableFx.FrozenThisFrame,
					["eye"] = $"({eye.X:0.0},{eye.Y:0.0},{eye.Z:0.0})",
					["effects"] = feed?.Describe(eye, take) ?? new List<string>(),
					// `doubles`: a level-spawned node of the same effect within 0.5 m of a live one.
					["levelDoubles"] = feed is null ? null : DoublesReply(feed.DescribeLevelDoubles(0.5f, take)),
				});
			}

			case "fxlayer":
			{
				// The additive layer: whether the viewport is up and resolvable, whether anything drew on
				// it this frame, its pixel statistics, and `gain`, the scalar it joins the scene with
				// (settable live). `dump` writes the layer as a PNG under the scratch directory (never the
				// tree).
				Refii.Fx.Engine_FxAdditiveLayer? layer = Refii.Fx.Engine_FxAdditiveLayer.Current;
				if (root.TryGetProperty("gain", out JsonElement gainElement) && gainElement.ValueKind == JsonValueKind.Number)
				{
					Refii.Fx.Engine_FxAdditiveLayer.Gain = System.Math.Clamp((float)gainElement.GetDouble(), 0f, 64f);
				}

				var reply = new Dictionary<string, object?>
				{
					["present"] = Refii.Fx.Engine_FxAdditiveLayer.Present,
					["usable"] = layer?.Usable ?? false,
					["activeThisFrame"] = Refii.Fx.Engine_FxAdditiveLayer.IsViewActive(0),
					["size"] = layer is null ? "none" : $"{layer.Size.X}x{layer.Size.Y}",
					["gain"] = Refii.Fx.Engine_FxAdditiveLayer.Gain,
					["postfxEnabled"] = Refii.Lighting.Engine_PostFxParams.Enabled,
					["postFxRoute"] = Refii.Lighting.Engine_PostFxRoute.Current.ToString(),
					["fxLegacyLayers"] = Refii.Lighting.Engine_PostFxRoute.LegacyLayers,
				};

				if (layer is not null && layer.Capture() is { } image && !image.IsEmpty())
				{
					int w = image.GetWidth(), h = image.GetHeight();
					double sum = 0; float peak = 0f; int lit = 0;
					for (int y = 0; y < h; y++)
					{
						for (int x = 0; x < w; x++)
						{
							Color c = image.GetPixel(x, y);
							float m = System.Math.Max(c.R, System.Math.Max(c.G, c.B));
							sum += m;
							if (m > peak) peak = m;
							if (m > 0.004f) lit++;
						}
					}

					reply["format"] = image.GetFormat().ToString();
					reply["meanMax"] = sum / System.Math.Max(1, w * h);
					reply["peak"] = peak;
					reply["litPixels"] = lit;
					if (root.TryGetProperty("dump", out JsonElement dumpElement) && dumpElement.ValueKind == JsonValueKind.True)
					{
						string dir = System.IO.Path.Combine(
							System.Environment.GetEnvironmentVariable("HOME") ?? ".", ".cache", "refii-scratch", "fxlayer");
						System.IO.Directory.CreateDirectory(dir);
						string path = System.IO.Path.Combine(dir, $"layer_{Time.GetTicksMsec()}.png");
						Image png = (Image)image.Duplicate();
						png.Convert(Image.Format.Rgba8);
						reply["dumped"] = png.SavePng(path) == Error.Ok ? path : "failed";
					}
				}

				return Ok(reply);
			}

			case "render":
			{
				// Validate before changing any render lever; zero requests full mesh detail.
				float? meshLodThreshold = Refii.Models.Engine_MeshLodPolicy.ReadProfilerThreshold(root);
				bool? fxPackedWrites = Refii.Fx.Engine_FxSurfacePacker.ReadRequest(root);
				bool? fxBulkGeometry = Refii.Fx.Engine_FxGeometryWork.ReadRequest(root);
				bool? fxFastPaths = Refii.Fx.Engine_FxFastPaths.ReadRequest(root);
				(bool? stableLightCounts, bool? stableLightSentinel) = Refii.Renderer.Mobile.MobileStableLightCounts.ReadRequest(root);
				bool? canvasLean = Refii.Ui.Engine_CanvasLean.ReadRequest(root);
				bool? postFxEnabled = Refii.Core.Engine_PresentationPolicy.ReadPostFxRequest(root);
				bool? fxLegacyLayers = Refii.Lighting.Engine_PostFxRoute.ReadRequest(root);
				bool? fxNoDepthReads = Refii.Fx.Engine_FxDepthReads.ReadRequest(root);
				bool? skyRadianceLean = Refii.Level.Engine_SkyCosts.ReadRequest(root, Refii.Level.Engine_SkyCosts.RadianceLeanRequestKey);
				Refii.Core.Engine_ShaderCeiling.Request? shaderCeiling = Refii.Core.Engine_ShaderCeiling.Parse(root);
				ShaderCostDiagnostic.ApplyRequest(root, (name, value) => RenderingServer.GlobalShaderParameterSet(name, value));
				ApplyTreeDistanceDiagnostic(root);
				// A category drawn flat, flat with its cutouts, or hidden, to split its cost into
				// geometry and pixels: `"shaderCeiling":{"props":"flat","trees":"flatcut"}`.
				if (shaderCeiling is { } ceiling) ApplyShaderCeiling(ceiling);
				if (fxPackedWrites is { } packedWrites) Refii.Fx.Engine_FxSurfacePacker.Enabled = packedWrites;
				if (fxBulkGeometry is { } bulkGeometry) Refii.Fx.Engine_FxGeometryWork.Enabled = bulkGeometry;
				if (fxFastPaths is { } fastPaths) Refii.Fx.Engine_FxFastPaths.Enabled = fastPaths;
				// Re-pairs every instance: each material on screen compiles its new combination once.
				if (stableLightSentinel is { } sentinel) Refii.Renderer.Mobile.MobileStableLightCounts.Sentinel = sentinel;
				if (stableLightCounts is { } stableCounts) Refii.Renderer.Mobile.MobileStableLightCounts.Enabled = stableCounts;
				if (canvasLean is { } lean) Refii.Ui.Engine_CanvasLean.Enabled = lean;
				if (postFxEnabled is { } postFx) Refii.Lighting.Engine_PostFxParams.Enabled = postFx;
				if (fxLegacyLayers is { } legacyLayers) Refii.Lighting.Engine_PostFxRoute.LegacyLayers = legacyLayers;
				if (fxNoDepthReads is { } noDepthReads) Refii.Fx.Engine_FxDepthReads.Enabled = noDepthReads;
				if (skyRadianceLean is { } radianceLean) Refii.Level.Engine_SkyCosts.RadianceLean = radianceLean;
				ShaderZeroWork.ApplyRequest(root, (name, value) => RenderingServer.GlobalShaderParameterSet(name, value));
				if (meshLodThreshold is { } requestedLod)
					GetViewport().MeshLodThreshold = requestedLod;
				// LIVE LEVERS for bisecting a frame: each is optional; the reply is the state.
				if (root.TryGetProperty("shadowBudget", out JsonElement sb) && sb.ValueKind == JsonValueKind.Number)
				{
					Refii.Lighting.Engine_LightShadowBudget.Budget = sb.GetInt32();
				}

				if (root.TryGetProperty("lightBudget", out JsonElement lb) && lb.ValueKind == JsonValueKind.Number)
				{
					Refii.Lighting.Engine_LightShadowBudget.LightBudget = lb.GetInt32();
				}

				// The shader's own views of one lighting term: 1 bake, 2 direct, 3 raw albedo, 4 the
				// normal-map darken, 5 bake mode, 8 view normal, 9 summed light on white, 10 facing, 11 combined AO; 0 is off.
				if (root.TryGetProperty("lightDebug", out JsonElement ld) && ld.ValueKind == JsonValueKind.Number)
				{
					_lightDebug = System.Math.Clamp(ld.GetInt32(), 0, 11);
					if (_lightDebug != 0)
					{
						Refii.Models.Engine_ShaderSpecialisation.EnableDebugViews();
					}
					RenderingServer.GlobalShaderParameterSet("fable_light_debug", _lightDebug);
				}

				// GI toggle for A/B cost comparison.
				if (root.TryGetProperty("gi", out JsonElement giLever) &&
					(giLever.ValueKind == JsonValueKind.True || giLever.ValueKind == JsonValueKind.False))
				{
					Refii.Lighting.Engine_GiRefresh.ForcedOff = giLever.ValueKind == JsonValueKind.False;
				}

				if (root.TryGetProperty("fxVisible", out JsonElement fxVisibleLever) &&
					(fxVisibleLever.ValueKind == JsonValueKind.True || fxVisibleLever.ValueKind == JsonValueKind.False))
				{
					Refii.Fx.Engine_FxDriver.SetAllVisible(fxVisibleLever.ValueKind == JsonValueKind.True);
				}

				// Takes effect on the reconcile cadence, which re-presents every dressed body.
				if (root.TryGetProperty("bodyVariants", out JsonElement bodyVariantLever) &&
					(bodyVariantLever.ValueKind == JsonValueKind.True || bodyVariantLever.ValueKind == JsonValueKind.False))
				{
					Refii.Entities.Engine_BodyVariants.Enabled = bodyVariantLever.ValueKind == JsonValueKind.True;
				}

				// The guest's reflection contract (Engine_ReflectionLayer): false makes the mirrors see
				// everything but the water again, cascades included, as before. Caster masks never
				// change; only what the mirror cameras see.
				if (root.TryGetProperty("reflectContract", out JsonElement reflectLever) &&
					(reflectLever.ValueKind == JsonValueKind.True || reflectLever.ValueKind == JsonValueKind.False))
				{
					Refii.Level.Engine_ReflectionLayer.FollowGuest = reflectLever.ValueKind == JsonValueKind.True;
					foreach (Node found in GetTree().Root.FindChildren("*", "Engine_WaterReflection", true, false))
					{
						(found as Refii.Level.Engine_WaterReflection)?.ApplyCullMask();
					}
				}

				if (root.TryGetProperty("propShadow", out JsonElement propShadowLever) &&
					(propShadowLever.ValueKind == JsonValueKind.True || propShadowLever.ValueKind == JsonValueKind.False))
				{
					Refii.Level.Engine_PropShadow.Enabled = propShadowLever.ValueKind == JsonValueKind.True;
				}

				// Takes effect on the entity feed's reconcile cadence, not at once.
				if (root.TryGetProperty("shadowProxy", out JsonElement proxyLever) &&
					(proxyLever.ValueKind == JsonValueKind.True || proxyLever.ValueKind == JsonValueKind.False))
				{
					Refii.Entities.Engine_ShadowProxy.Enabled = proxyLever.ValueKind == JsonValueKind.True;
				}

				if (root.TryGetProperty("fillFloor", out JsonElement fillFloorLever) && fillFloorLever.ValueKind == JsonValueKind.Number)
				{
					Refii.Lighting.Engine_LightingFrame.ModernFloorShare = System.Math.Clamp(fillFloorLever.GetSingle(), 0f, 1f);
				}

				if (root.TryGetProperty("giHalf", out JsonElement giHalfLever) &&
					(giHalfLever.ValueKind == JsonValueKind.True || giHalfLever.ValueKind == JsonValueKind.False))
				{
					Refii.Lighting.Engine_LevelLighting.GiHalfResolution = giHalfLever.ValueKind == JsonValueKind.True;
				}

				// Pins the exposure gain so a term can be compared across shots; null hands it back.
				if (root.TryGetProperty("exposureLock", out JsonElement el))
				{
					if (el.ValueKind == JsonValueKind.Number)
					{
						Refii.Lighting.Engine_PostFxParams.ExposureLockValue = el.GetSingle();
						Refii.Lighting.Engine_PostFxParams.ExposureLock = true;
					}
					else if (el.ValueKind == JsonValueKind.Null)
					{
						Refii.Lighting.Engine_PostFxParams.ExposureLock = false;
					}
				}

				// The placed lights' shadow filter, written to every live fixture at once. A null
				// bias hands it back to the per-type default.
				bool retune = false;
				if (root.TryGetProperty("placedShadowBlur", out JsonElement psb) && psb.ValueKind == JsonValueKind.Number)
				{
					Refii.Lighting.Engine_LevelLights.PlacedShadowBlur = psb.GetSingle();
					retune = true;
				}

				if (root.TryGetProperty("placedShadowNormalBias", out JsonElement psn) && psn.ValueKind == JsonValueKind.Number)
				{
					Refii.Lighting.Engine_LevelLights.PlacedShadowNormalBias = psn.GetSingle();
					retune = true;
				}

				if (root.TryGetProperty("placedShadowBias", out JsonElement psd))
				{
					if (psd.ValueKind == JsonValueKind.Number)
					{
						Refii.Lighting.Engine_LevelLights.PlacedShadowBias = psd.GetSingle();
						retune = true;
					}
					else if (psd.ValueKind == JsonValueKind.Null)
					{
						Refii.Lighting.Engine_LevelLights.PlacedShadowBias = float.NaN;
						retune = true;
					}
				}

				if (retune)
				{
					Refii.Lighting.Engine_LevelLights.RetuneShadows();
				}

				// Project-wide, not per light: 0 hard .. 5 ultra. The project setting is only the
				// boot value, so the last write is what the reply reports.
				if (root.TryGetProperty("positionalFilter", out JsonElement pf) && pf.ValueKind == JsonValueKind.Number)
				{
					_positionalFilter = System.Math.Clamp(pf.GetInt32(), 0, 5);
					RenderingServer.PositionalSoftShadowFilterSetQuality(
						(RenderingServer.ShadowQuality)_positionalFilter.Value);
				}

				if (root.TryGetProperty("positionalAtlas", out JsonElement pa) && pa.ValueKind == JsonValueKind.Number
					&& GetViewport() is Viewport atlasViewport)
				{
					atlasViewport.PositionalShadowAtlasSize = System.Math.Clamp(pa.GetInt32(), 256, 16384);
				}

				// How far the radius walk must move before the write reaches the node; 0 is the guest.
				// `OmniRange` is the one light property that changes the AABB, and every change costs a
				// full `PairInstances::pair` re-pair against everything in reach.
				if (root.TryGetProperty("lightFlickerRadius", out JsonElement lfr)
					&& lfr.ValueKind == JsonValueKind.Number)
				{
					Refii.Lighting.Engine_LightFlicker.RadiusEpsilon = (float)lfr.GetDouble();
				}

				// Every fixture's reach, live. Pairing tracks the volume a light covers, so the cost goes
				// with the cube: 0.667 undoes the 1.5 remaster default. One re-pair storm, then settles.
				if (root.TryGetProperty("lightRangeScale", out JsonElement lrs)
					&& lrs.ValueKind == JsonValueKind.Number)
				{
					Refii.Lighting.Engine_LevelLights.RangeScale = (float)lrs.GetDouble();
					Refii.Lighting.Engine_LevelLights.ApplyRangeScale();
				}

				// The radius inside which a rig poses every step (the guest's BoneLODDistance, default 10,
				// floor 8); beyond it the rate halves to 15 Hz. A huge value puts every visible rig on 30 Hz.
				if (root.TryGetProperty("poseFullRate", out JsonElement pfr)
					&& pfr.ValueKind == JsonValueKind.Number)
				{
					GameEntities.PoseFullRateRadius = (float)pfr.GetDouble();
				}

				// The far rigs' write rate in real time (`far_rig_pose_hz`, clamped to 4-30; 0 leaves them
				// on the guest's tick step, which is every walk under 30 fps), and whether each far rig
				// keeps its own phase (`far_rig_pose_spread`) or all share one.
				if (root.TryGetProperty("farRigPoseHz", out JsonElement farHz) && farHz.ValueKind == JsonValueKind.Number)
				{
					GameEntities.FarRigPoseHz = Refii.Entities.Engine_FarRigPoseRate.Clamp((float)farHz.GetDouble());
				}

				if (root.TryGetProperty("farRigPoseSpread", out JsonElement farSpread) &&
					(farSpread.ValueKind == JsonValueKind.True || farSpread.ValueKind == JsonValueKind.False))
				{
					GameEntities.FarRigPoseSpread = farSpread.ValueKind == JsonValueKind.True;
				}

				if (root.TryGetProperty("managedClips", out JsonElement mc)
					&& mc.ValueKind != JsonValueKind.Null)
				{
					Refii.Animations.Engine_ClipAnimator.ManagedClipSampling = mc.GetBoolean();
				}

				if (root.TryGetProperty("sunSplits", out JsonElement sp))
				{
					Refii.Lighting.Engine_LevelLighting.SunSplitsOverride = sp.ValueKind == JsonValueKind.Number ? sp.GetInt32() : null;
				}

				// Variable rate shading over the whole view, to price it: `"vrs":0` off, 1 for 2x2, 2 for 4x4,
				// 3 for 1x1 in the middle third and 2x2 around it. Adreno prefers a fragment density map.
				if (root.TryGetProperty("vrs", out JsonElement vrsLever) && vrsLever.ValueKind == JsonValueKind.Number)
				{
					int vrs = vrsLever.GetInt32();
					Viewport view = GetViewport();
					if (vrs <= 0)
					{
						view.VrsMode = Viewport.VrsModeEnum.Disabled;
					}
					else
					{
						var rates = Image.CreateEmpty(48, 27, false, Image.Format.Rgb8);
						Color coarse = vrs == 2 ? Color.Color8(170, 170, 0) : Color.Color8(85, 85, 0);
						rates.Fill(coarse);
						if (vrs == 3)
						{
							rates.FillRect(new Rect2I(16, 9, 16, 9), Color.Color8(0, 0, 0));
						}
						view.VrsTexture = ImageTexture.CreateFromImage(rates);
						view.VrsUpdateMode = Viewport.VrsUpdateModeEnum.Once;
						view.VrsMode = Viewport.VrsModeEnum.Texture;
					}
				}

				// The 2D canvas in HDR, which also makes Mobile's 3D buffer RGBA16F: `"hdr2d":false`.
				if (root.TryGetProperty("hdr2d", out JsonElement hdr2dLever) &&
					hdr2dLever.ValueKind is JsonValueKind.True or JsonValueKind.False)
				{
					GetViewport().UseHdr2D = hdr2dLever.ValueKind == JsonValueKind.True;
				}

				if (root.TryGetProperty("sunBlend", out JsonElement sunBlendLever))
				{
					Refii.Lighting.Engine_LevelLighting.SunBlendOverride = sunBlendLever.ValueKind == JsonValueKind.Null ? null : sunBlendLever.GetBoolean();
				}

				// The regions' grid terrain as a sun caster, to price it: `"terrainShadow":false`.
				if (root.TryGetProperty("terrainShadow", out JsonElement ts) &&
					ts.ValueKind is JsonValueKind.True or JsonValueKind.False)
				{
					var cast = ts.ValueKind == JsonValueKind.True
						? GeometryInstance3D.ShadowCastingSetting.On
						: GeometryInstance3D.ShadowCastingSetting.Off;
					foreach (Node terrain in GetTree().Root.FindChildren(
						Refii.Level.Engine_LevelScene.TerrainNodeName, "Node3D", true, false))
					{
						foreach (MeshInstance3D chunk in Refii.Level.Engine_LevelScene.TerrainChunksOf(terrain.GetParent()))
						{
							chunk.CastShadow = cast;
						}
					}
				}

				if (root.TryGetProperty("sunShadow", out JsonElement ss))
				{
					Refii.Lighting.Engine_LevelLighting.SunShadowOverride = ss.ValueKind == JsonValueKind.Null ? null : ss.GetBoolean();
				}

				// The world's texture sampling, to price it: mip bias and anisotropic level (0, 2, 4, 8, 16).
				if (root.TryGetProperty("mipBias", out JsonElement mb) && mb.ValueKind == JsonValueKind.Number)
				{
					GetViewport().TextureMipmapBias = mb.GetSingle();
				}
				if (root.TryGetProperty("aniso", out JsonElement an) && an.ValueKind == JsonValueKind.Number)
				{
					GetViewport().AnisotropicFilteringLevel = an.GetInt32() switch
					{
						>= 16 => Viewport.AnisotropicFiltering.Anisotropy16X,
						>= 8 => Viewport.AnisotropicFiltering.Anisotropy8X,
						>= 4 => Viewport.AnisotropicFiltering.Anisotropy4X,
						>= 2 => Viewport.AnisotropicFiltering.Anisotropy2X,
						_ => Viewport.AnisotropicFiltering.Disabled,
					};
				}

				if (root.TryGetProperty("deepAudit", out JsonElement da) && da.ValueKind != JsonValueKind.Null)
				{
					Refii.Core.Engine_CullingAudit.DeepAuditEnabled = da.GetBoolean();
				}

				if (root.TryGetProperty("staticHiZ", out JsonElement shz) && shz.ValueKind != JsonValueKind.Null)
				{
					Refii.Level.Engine_StaticHiZCuller.Enabled = shz.GetBoolean();
				}

				if (root.TryGetProperty("reflections", out JsonElement rf) && rf.ValueKind != JsonValueKind.Null)
				{
					Refii.Level.Engine_WaterReflection.Enabled = rf.GetBoolean();
				}

				if (root.TryGetProperty("reflectionCadence", out JsonElement rc) && rc.ValueKind == JsonValueKind.Number)
				{
					Refii.Level.Engine_WaterReflection.Cadence = rc.GetInt32();
				}

				if (root.TryGetProperty("fx", out JsonElement fx) && fx.ValueKind != JsonValueKind.Null)
				{
					Refii.Fx.Engine_FxDisplacement.Current?.SetEnabled(fx.GetBoolean());
				}

				// A/B only: false puts the principals' shadows on the guest's rate too.
				if (root.TryGetProperty("shadowPrincipal", out JsonElement shadowPrincipal) && shadowPrincipal.ValueKind != JsonValueKind.Null)
				{
					Refii.Entities.Engine_ShadowSkeletons.PrincipalEveryFrame = shadowPrincipal.GetBoolean();
				}

				if (root.TryGetProperty("feedEveryFrame", out JsonElement fe) && fe.ValueKind != JsonValueKind.Null)
				{
					GameEntities.FeedEveryFrame = fe.GetBoolean();
				}

				if (root.TryGetProperty("entities", out JsonElement en) && en.ValueKind != JsonValueKind.Null)
				{
					if (GameEntities.Current is { } entities)
					{
						entities.Visible = en.GetBoolean();
					}
				}

				if (root.TryGetProperty("hud", out JsonElement hd) && hd.ValueKind != JsonValueKind.Null)
				{
					Refii.Ui.Engine_HudView.Enabled = hd.GetBoolean();
				}

				// The present mode, switchable live. Under any vsync mode (mailbox included) the frame
				// rate is capped at the refresh rate, so fps measures the display, not the machine.
				if (root.TryGetProperty("vsync", out JsonElement vs) && vs.ValueKind != JsonValueKind.Null)
				{
					DisplayServer.VSyncMode wanted = vs.ValueKind == JsonValueKind.False
						? DisplayServer.VSyncMode.Disabled
						: vs.ValueKind == JsonValueKind.True
							? DisplayServer.VSyncMode.Mailbox
							: vs.GetString() switch
							{
								"off" or "disabled" or "false" => DisplayServer.VSyncMode.Disabled,
								"on" or "fifo" => DisplayServer.VSyncMode.Enabled,
								"adaptive" => DisplayServer.VSyncMode.Adaptive,
								_ => DisplayServer.VSyncMode.Mailbox,
							};

					DisplayServer.WindowSetVsyncMode(wanted, (int)DisplayServer.MainWindowId);
				}

				if (root.TryGetProperty("maxFps", out JsonElement mf) && mf.ValueKind == JsonValueKind.Number)
				{
					Engine.MaxFps = System.Math.Max(0, mf.GetInt32());
				}

				// Clock estimators, switchable live: the per-sample estimator pins the playhead to the
				// tick counter (15 Hz stepping); the fitted clock advances smoothly. Compare with
				// `playheadVsNewest`.
				if (root.TryGetProperty("hostPhase", out JsonElement hp) &&
					hp.ValueKind is JsonValueKind.True or JsonValueKind.False)
				{
					Refii.Core.Engine_TickClock.UseHostPhase = hp.GetBoolean();
				}

				if (root.TryGetProperty("clockFit", out JsonElement cf) && cf.ValueKind != JsonValueKind.Null)
				{
					Refii.Core.Engine_TickClock.Disciplined = cf.GetBoolean();
				}

				// The guest's own clock, switchable live. Off falls back to the estimators, kept only for
				// comparison.
				if (root.TryGetProperty("clockHost", out JsonElement ch) && ch.ValueKind != JsonValueKind.Null)
				{
					Refii.Core.Engine_TickClock.HostOwnsClock = ch.GetBoolean();
				}

				if (root.TryGetProperty("clockStated", out JsonElement cs) && cs.ValueKind != JsonValueKind.Null)
				{
					Refii.Core.Engine_TickClock.UseStatedClock = cs.GetBoolean();
				}

				// Guest time base: 0 real clock, 1 paced, 2 driven (the guest stepped at Godot's rate,
				// deterministically).
				if (root.TryGetProperty("timeBase", out JsonElement tb) && tb.ValueKind == JsonValueKind.Number)
				{
					_timeBase = Refii.Host.HostBridge.TimeBase(
						(Refii.Host.HostBridge.TimeBaseMode)tb.GetInt32());
				}

				// Spawns N plain OmniLight3D, every property at Godot's default, to price a light against
				// a placed fixture: the same cost means the price is Godot's; far less means it is
				// something we set (LightSpecular carrying the table slot, OmniAttenuation pinned to 0, the
				// per-tick OmniRange writes). Placed on a ring around the camera at the fixtures' scale, so
				// they are in view and processed rather than culled.
				if (root.TryGetProperty("testLights", out JsonElement tl) && tl.ValueKind == JsonValueKind.Number)
				{
					SetTestLights(System.Math.Clamp(tl.GetInt32(), 0, 512));
				}

				return Ok(FiniteRenderTelemetry(new Dictionary<string, object?>
				{
					["testLights"] = _testLights.Count,
					["shaderZeroSpecular"] = ShaderZeroWork.Specular,
					["shaderCostDiagnostic"] = ShaderCostDiagnostic.Mask,
					["treeDiagnosticDistance"] = _treeDistanceDiagnostic.Metres,
					["treeDiagnosticHiddenNodes"] = _treeDistanceDiagnostic.Hidden,
					["shaderCeiling"] = ShaderCeiling.Describe(),
					["shaderZeroCliff"] = ShaderZeroWork.Cliff,
					["shaderNearFog"] = ShaderZeroWork.NearFog,
					["shaderSparseTerrain"] = ShaderZeroWork.SparseTerrain,
					["fxPackedWrites"] = Refii.Fx.Engine_FxSurfacePacker.Enabled,
					["fxBulkGeometry"] = Refii.Fx.Engine_FxGeometryWork.Enabled,
					["fxFastPaths"] = Refii.Fx.Engine_FxFastPaths.Enabled,
					["stableLightCounts"] = Refii.Renderer.Mobile.MobileStableLightCounts.Enabled,
					["stableLightSentinel"] = Refii.Renderer.Mobile.MobileStableLightCounts.Sentinel,
					["stableLightFillers"] = Refii.Renderer.Mobile.MobileStableLightCounts.Standing,
					// The share takes effect at the next frame's draw; canvascensus shows it.
					["canvasLean"] = Refii.Ui.Engine_CanvasLean.Enabled,
					["canvasLeanSharedInto"] = Refii.Ui.Engine_CanvasLean.SharedInto,
					["canvasLeanBlocker"] = Refii.Ui.Engine_CanvasLean.Blocker,
					["postFxEnabled"] = Refii.Lighting.Engine_PostFxParams.Enabled,
					["postFxChainRequested"] = Refii.Lighting.Engine_PostFxParams.ChainRequested,
					// Whether the chain can reach the colour layer (Unknown / Usable / Unusable): the
					// additive and highlight layers draw only when Usable, unless fxLegacyLayers.
					["postFxRoute"] = Refii.Lighting.Engine_PostFxRoute.Current.ToString(),
					["fxLegacyLayers"] = Refii.Lighting.Engine_PostFxRoute.LegacyLayers,
					["fxAdditiveLayerPresent"] = Refii.Fx.Engine_FxAdditiveLayer.Present,
					["fxNoDepthReads"] = Refii.Fx.Engine_FxDepthReads.Enabled,
					["fxHardCapableMaterials"] = Refii.Fx.Engine_FxDepthReads.AdoptedCount,
					["skyRadianceLean"] = Refii.Level.Engine_SkyCosts.RadianceLean,
					// The held sky's radiance size and its own, applied on the next frame; null when none is held.
					["skyRadianceHeld"] = Refii.Level.Engine_SkyCosts.LeanRadianceState,
					["skyRadianceInputs"] = Refii.Level.Engine_SkyCosts.LastInputs,
					["meshLodThreshold"] = GetViewport().MeshLodThreshold,
					["scaling3dMode"] = GetViewport().Scaling3DMode.ToString(),
					["scaling3dScale"] = GetViewport().Scaling3DScale,
					["internal3dSize"] = new
					{
						width = System.Math.Max(1, (int)System.MathF.Round(GetTree().Root.Size.X * GetViewport().Scaling3DScale)),
						height = System.Math.Max(1, (int)System.MathF.Round(GetTree().Root.Size.Y * GetViewport().Scaling3DScale)),
					},
					["viewportPhysicalSize"] = new { width = GetTree().Root.Size.X, height = GetTree().Root.Size.Y },
					// Window's ViewportTexture accessor includes canvas stretch; not the RS or internal 3D extent.
					["viewportTextureAccessorSize"] = new { width = GetViewport().GetTexture().GetWidth(), height = GetViewport().GetTexture().GetHeight() },
					["viewportTextureAccessorScope"] = "raw Window ViewportTexture accessor, may include canvas stretch; not internal3D or RenderingServer extent",
					["project3dScale"] = ProjectSettings.GetSetting("rendering/scaling_3d/scale", 1f).AsSingle(),
					["cameraPose"] = CaptureCameraTelemetry(),
					["shadowReach"] = Refii.Lighting.Engine_ShadowReach.Enabled,
					["shadowSuppressed"] = Refii.Lighting.Engine_ShadowReach.Suppressed,
					["shadowConsidered"] = Refii.Lighting.Engine_ShadowReach.Considered,
					["shadowBudget"] = Refii.Lighting.Engine_LightShadowBudget.Budget,
					["shadowLimit"] = Refii.Lighting.Engine_LightShadowBudget.MaxDynamicEntityShadowLights,
					["shadowCasting"] = Refii.Lighting.Engine_LightShadowBudget.Casting,
					["shadowEligible"] = Refii.Lighting.Engine_LightShadowBudget.Eligible,
					["gi"] = !Refii.Lighting.Engine_GiRefresh.ForcedOff,
					["sdfgiConfigured"] = Refii.Lighting.Engine_LevelLighting.SdfgiEnabled,
					["sdfgiLive"] = GetViewport().World3D?.Environment?.SdfgiEnabled ?? false,
					["giHalf"] = Refii.Lighting.Engine_LevelLighting.GiHalfResolution,
					["fillFloor"] = Refii.Lighting.Engine_LightingFrame.ModernFloorShare,
					["giRebuilds"] = Refii.Lighting.Engine_GiRefresh.Rebuilds,
					["shadowProxy"] = Refii.Entities.Engine_ShadowProxy.Enabled,
					["staticWorld"] = new Dictionary<string, object?>
					{
						["mode"] = "HostVfsOwned",
						["trackedRecords"] = Refii.Entities.Engine_StaticWorldRegistry.GetStats().TrackedRecords,
						["dynamicPromotions"] = Refii.Entities.Engine_StaticWorldRegistry.GetStats().DynamicPromotions,
						["hiddenByGuest"] = Refii.Entities.Engine_StaticWorldRegistry.GetStats().HiddenByGuest,
						["hiddenByLayer"] = Refii.Entities.Engine_StaticWorldRegistry.GetStats().HiddenByLayer,
						["hiddenByAppearance"] = Refii.Entities.Engine_StaticWorldRegistry.GetStats().HiddenByAppearance,
						["eventsApplied"] = Refii.Entities.Engine_StaticWorldRegistry.GetStats().EventsApplied,
					},
					["bodyVariants"] = Refii.Entities.Engine_BodyVariants.Enabled,
					["bodyVariantsBuilt"] = Refii.Entities.Engine_BodyVariants.Built,
					["bodyVariantSurfacesRemoved"] = Refii.Entities.Engine_BodyVariants.SurfacesRemoved,
					["propShadow"] = Refii.Level.Engine_PropShadow.Enabled,
					["reflectContract"] = Refii.Level.Engine_ReflectionLayer.FollowGuest,
					["propShadowBatches"] = Refii.Level.Engine_PropShadow.Batches,
					["propShadowSurfacesMerged"] = Refii.Level.Engine_PropShadow.SurfacesMerged,
					["shadowProxies"] = Refii.Entities.Engine_ShadowProxy.Active,
					["shadowProxySurfacesMerged"] = Refii.Entities.Engine_ShadowProxy.SurfacesMerged,
					["lightDebug"] = _lightDebug,
					["exposureLock"] = Refii.Lighting.Engine_PostFxParams.ExposureLock
						? Refii.Lighting.Engine_PostFxParams.ExposureLockValue : null,
					["placedShadowBlur"] = Refii.Lighting.Engine_LevelLights.PlacedShadowBlur,
					["placedShadowNormalBias"] = Refii.Lighting.Engine_LevelLights.PlacedShadowNormalBias,
					["placedShadowBias"] = float.IsNaN(Refii.Lighting.Engine_LevelLights.PlacedShadowBias)
						? null : Refii.Lighting.Engine_LevelLights.PlacedShadowBias,
					["positionalFilter"] = _positionalFilter ?? ProjectSettings.GetSetting(
						"rendering/lights_and_shadows/positional_shadow/soft_shadow_filter_quality").AsInt32(),
					["positionalAtlas"] = GetViewport()?.PositionalShadowAtlasSize,
					// The atmosphere, and the one inference that scales it: "interior" is not a stated flag
					// (the guest has none); it is derived as `ModernModel && !HasSky`. These numbers say
					// whether that gate trips where the player is standing.
					["interior"] = Refii.Lighting.Engine_LightingFrame.CurrentInterior,
					["paintedWeight"] =
						Refii.Level.Engine_SkyEnvironmentNode.Current?.Lighting?.PaintedWeight,
					["skylightWeight"] =
						Refii.Level.Engine_SkyEnvironmentNode.Current?.Lighting?.SkylightWeight,
					["interiorFogScale"] = Refii.Lighting.Engine_LightingFrame.InteriorFogScale,
					["outdoorFogScale"] = Refii.Lighting.Engine_LightingFrame.OutdoorFogScale,
					["interiorVolumetricShaftScale"] = Refii.Lighting.Engine_PostFxParams.InteriorVolumetricShaftScale,
					["outdoorVolumetricShaftScale"] = Refii.Lighting.Engine_PostFxParams.OutdoorVolumetricShaftScale,
					["volumetricShaftScale"] = Refii.Lighting.Engine_PostFxParams.VolumetricShaftScale,
					["bakeWeight"] = Refii.Lighting.Engine_LevelBakedLighting.BakeWeight,
					["lightTable"] = Refii.Lighting.Engine_LightTable.Live,
					["lightBudget"] = Refii.Lighting.Engine_LightShadowBudget.LightBudget,
					["lightFlickerRadius"] = Refii.Lighting.Engine_LightFlicker.RadiusEpsilon,
					["lightRangeScale"] = Refii.Lighting.Engine_LevelLights.RangeScale,
					["poseFullRate"] = GameEntities.PoseFullRateRadius,
					["farRigPoseHz"] = GameEntities.FarRigPoseHz,
					["farRigPoseSpread"] = GameEntities.FarRigPoseSpread,
					["farRigsWritten"] = GameEntities.FarRigsWritten,
					["farRigsHeld"] = GameEntities.FarRigsHeld,
					["managedClips"] = Refii.Animations.Engine_ClipAnimator.ManagedClipSampling,
					["activeDynamicCount"] = GameEntities.ActiveDynamicCount,
					["lastDeltaCount"] = GameEntities.LastDeltaCount,
					["deltaResyncCount"] = GameEntities.DeltaResyncCount,
					["lastDeltaMs"] = GameEntities.LastDeltaMs,
					["flickerRadiusWrites"] = Refii.Lighting.Engine_LightFlicker.RadiusWrites,
					["flickerRadiusCandidates"] = Refii.Lighting.Engine_LightFlicker.RadiusCandidates,
					["hero"] = GameEntities.HeroPosition is { } hero
						? $"({hero.X:0.0}, {hero.Y:0.0}, {hero.Z:0.0})" : null,
					["heroLocal"] = GameEntities.HeroPosition is { } heroWorld &&
						Refii.Level.Engine_SkyEnvironmentNode.Current?.GetParent() is Node3D region
						? region.GlobalTransform.AffineInverse() * heroWorld is { } local
							? $"({local.X:0.0}, {local.Y:0.0}, {local.Z:0.0})" : null
						: null,
					["painted"] = Refii.Level.Engine_SkyEnvironmentNode.Current?.Painted?.Describe(),
					["sunShadow"] = Refii.Lighting.Engine_LevelLighting.SunShadowOverride,
					["sunSplits"] = Refii.Lighting.Engine_LevelLighting.SunSplitsOverride,
					["sunBlend"] = Refii.Lighting.Engine_LevelLighting.SunBlendOverride,
					["vrs"] = GetViewport().VrsMode.ToString(),
					["hdr2d"] = GetViewport().UseHdr2D,
					["reflections"] = Refii.Level.Engine_WaterReflection.Enabled,
					["mipBias"] = GetViewport().TextureMipmapBias,
					["aniso"] = GetViewport().AnisotropicFilteringLevel.ToString(),
					["staticHiZ"] = Refii.Level.Engine_StaticHiZCuller.GetStats(),
					["deepAudit"] = Refii.Core.Engine_CullingAudit.DeepAuditEnabled,
					["indirectFoliageBatches"] = Refii.Level.Engine_GpuIndirectFoliage.ActiveBatchCount,
					["indirectFoliageInstances"] = Refii.Level.Engine_GpuIndirectFoliage.TotalIndirectInstances,
					["indirectFoliageDiagnostics"] = Refii.Level.Engine_GpuIndirectFoliage.DiagnosticsReadbackEnabled
						? Refii.Level.Engine_GpuIndirectFoliage.GetBatchDiagnostics() : null,
					["visibilityOracle"] = Refii.Core.Engine_VisibilityOracle.GetStats(),
					["visibilityOracleCategories"] = Refii.Core.Engine_VisibilityOracle.GetCategoryBreakdowns(),
					["cullingAudit"] = Refii.Core.Engine_CullingAudit.GetReport(),
					["reflectionCadence"] = Refii.Level.Engine_WaterReflection.Cadence,
					["vsync"] = DisplayServer.WindowGetVsyncMode((int)DisplayServer.MainWindowId).ToString(),
					["maxFps"] = Engine.MaxFps,
					["clockFit"] = Refii.Core.Engine_TickClock.Disciplined,
					["playheadVsNewest"] = Refii.Core.Engine_TickClock.PlayheadVsNewest,
					["refreshHz"] = DisplayServer.ScreenGetRefreshRate(
						DisplayServer.WindowGetCurrentScreen((int)DisplayServer.MainWindowId)),
				}));
			}

			case "culling":
			{
				if (root.TryGetProperty("deepAudit", out JsonElement daEl) && daEl.ValueKind != JsonValueKind.Null)
					Refii.Core.Engine_CullingAudit.DeepAuditEnabled = daEl.GetBoolean();
				if (root.TryGetProperty("freezeFreeCam", out JsonElement ffEl) && ffEl.ValueKind != JsonValueKind.Null)
					Refii.Core.Engine_CullingAudit.FreezeFreeCamActive = ffEl.GetBoolean();
				if (root.TryGetProperty("showBoxes", out JsonElement sbEl) && sbEl.ValueKind != JsonValueKind.Null)
					Refii.Core.Engine_CullingAudit.ShowLeakBoxes = sbEl.GetBoolean();
				if (root.TryGetProperty("showVisible", out JsonElement svEl) && svEl.ValueKind != JsonValueKind.Null)
					Refii.Core.Engine_CullingAudit.ShowVisibleBoxes = svEl.GetBoolean();
				if (root.TryGetProperty("showCulled", out JsonElement scEl) && scEl.ValueKind != JsonValueKind.Null)
					Refii.Core.Engine_CullingAudit.ShowCulledBoxes = scEl.GetBoolean();
				if (root.TryGetProperty("showLeaks", out JsonElement slEl) && slEl.ValueKind != JsonValueKind.Null)
					Refii.Core.Engine_CullingAudit.ShowLeakBoxesFilter = slEl.GetBoolean();
				if (root.TryGetProperty("showLights", out JsonElement sltEl) && sltEl.ValueKind != JsonValueKind.Null)
					Refii.Core.Engine_CullingAudit.ShowLightBoxes = sltEl.GetBoolean();
				if (root.TryGetProperty("boxRangeMetres", out JsonElement brEl) && brEl.ValueKind == JsonValueKind.Number)
					Refii.Core.Engine_CullingAudit.BoxRangeMetres = (float)brEl.GetDouble();
				if (root.TryGetProperty("staticHiZ", out JsonElement stEl) && stEl.ValueKind != JsonValueKind.Null)
					Refii.Level.Engine_StaticHiZCuller.Enabled = stEl.GetBoolean();
				if (root.TryGetProperty("indirectFoliage", out JsonElement ifEl) && ifEl.ValueKind != JsonValueKind.Null)
					Refii.Level.Engine_GpuIndirectFoliage.Enabled = ifEl.GetBoolean();
				if (root.TryGetProperty("hiZDisable", out JsonElement hzEl) && hzEl.ValueKind != JsonValueKind.Null)
					Refii.Core.Engine_VisibilityOracle.DebugDisableHiZ = hzEl.GetBoolean();

				Viewport vp = GetViewport();
				Refii.Core.Engine_RenderStats.Sample renderStats = Refii.Core.Engine_RenderStats.Of(vp);

				Refii.Core.Engine_VisibilityOracle.OracleStats oracle = Refii.Core.Engine_VisibilityOracle.GetStats();
				Refii.Core.Engine_VisibilityOracle.CategoryBreakdown[] categories = Refii.Core.Engine_VisibilityOracle.GetCategoryBreakdowns();
				Refii.Level.Engine_StaticHiZCuller.StaticHiZStats staticHiZ = Refii.Level.Engine_StaticHiZCuller.GetStats();
				Refii.Core.Engine_CullingAudit.DebugReport audit = Refii.Core.Engine_CullingAudit.GetReport();
				List<Refii.Level.Engine_GpuIndirectFoliage.BatchDiagnostic> foliageBatches =
					Refii.Level.Engine_GpuIndirectFoliage.DiagnosticsReadbackEnabled
						? Refii.Level.Engine_GpuIndirectFoliage.GetBatchDiagnostics()
						: new List<Refii.Level.Engine_GpuIndirectFoliage.BatchDiagnostic>();

				int folTotal = 0, folDrawn = 0;
				for (int i = 0; i < foliageBatches.Count; i++)
				{
					folTotal += foliageBatches[i].TotalInstances;
					folDrawn += foliageBatches[i].DrawnInstances;
				}
				float folCulledPct = folTotal > 0 ? System.MathF.Max(0f, (folTotal - folDrawn) * 100f / folTotal) : 0f;

				var topLeaks = new List<Dictionary<string, object?>>(System.Math.Min(audit.TopLeaks.Length, 10));
				for (int i = 0; i < audit.TopLeaks.Length && i < 10; i++)
				{
					Refii.Core.Engine_CullingAudit.LeakEntry l = audit.TopLeaks[i];
					topLeaks.Add(new Dictionary<string, object?>
					{
						["name"] = l.Name,
						["category"] = l.Category,
						["distanceMetres"] = l.DistanceMetres,
						["estimatedPrims"] = l.EstimatedPrims,
						["instances"] = l.Instances,
						["reason"] = l.Reason,
					});
				}

				return Ok(new Dictionary<string, object?>
				{
					["cullingMode"] = "unified_gpu_hiz",
					["renderer"] = RenderingServer.GetCurrentRenderingMethod(),
					["render"] = new Dictionary<string, object?>
					{
						["drawCalls"] = renderStats.VisibleCalls,
						["primitives"] = renderStats.VisiblePrims,
						["objectsInFrame"] = renderStats.VisibleObjects,
						["shadowCalls"] = renderStats.ShadowCalls,
						["shadowPrimitives"] = renderStats.ShadowPrims,
						["shadowObjects"] = renderStats.ShadowObjects,
						["gpuMs"] = renderStats.GpuMs,
					},
					["hiZ"] = new Dictionary<string, object?>
					{
						["enabled"] = Refii.Core.Engine_VisibilityOracle.Enabled,
						["active"] = oracle.HiZActive,
						["bypassFrames"] = oracle.BypassFrames,
						["swingPreWakeActive"] = Refii.Core.Engine_VisibilityOracle.IsSwingPreWakeActive,
						["debugDisabled"] = Refii.Core.Engine_VisibilityOracle.DebugDisableHiZ,
						["registered"] = oracle.Registered,
						["highWater"] = oracle.HighWaterSlot,
						["maxSlots"] = Refii.Core.Engine_VisibilityOracle.MaxSlots,
						["categories"] = categories,
					},
					["staticHiZ"] = new Dictionary<string, object?>
					{
						["enabled"] = staticHiZ.Enabled,
						["trackedTotal"] = staticHiZ.TrackedTotal,
						["trackedProps"] = staticHiZ.TrackedProps,
						["trackedBatches"] = staticHiZ.TrackedBatches,
						["trackedTerrain"] = staticHiZ.TrackedTerrain,
						["hiddenCount"] = staticHiZ.HiddenCount,
						["shadowOnlyCount"] = Refii.Level.Engine_StaticHiZCuller.ShadowOnlyCount,
					},
					["indirectFoliage"] = new Dictionary<string, object?>
					{
						["enabled"] = Refii.Level.Engine_GpuIndirectFoliage.Enabled,
						["supported"] = Refii.Level.Engine_GpuIndirectFoliage.IsRuntimeSupported,
						["activeBatches"] = Refii.Level.Engine_GpuIndirectFoliage.ActiveBatchCount,
						["totalInstances"] = Refii.Level.Engine_GpuIndirectFoliage.TotalIndirectInstances,
						["drawnInstances"] = folDrawn,
						["culledPercent"] = folCulledPct,
						["batches"] = foliageBatches,
					},
					["volumetrics"] = new Dictionary<string, object?>
					{
						["activeShafts"] = Refii.Lighting.Engine_LightShadowBudget.ActiveVolumetricShafts,
						["activeNearShafts"] = Refii.Lighting.Engine_LightShadowBudget.ActiveNearShaftCount,
						["activeFarShafts"] = Refii.Lighting.Engine_LightShadowBudget.ActiveFarShaftCount,
						["hiZCulledShafts"] = Refii.Lighting.Engine_LightShadowBudget.HiZCulledVolumetricShafts,
						["activeMist"] = Refii.Level.Engine_ModernMist.ActiveMistVolumes,
						["hiZCulledMist"] = Refii.Level.Engine_ModernMist.HiZCulledMistVolumes,
					},
					["bakedLighting"] = new Dictionary<string, object?>
					{
						["hasActiveVolume"] = Refii.Lighting.Engine_LevelStaticLighting.HasActiveVolume,
						["hasActiveBakedLights"] = Refii.Lighting.Engine_LevelStaticLighting.HasActiveBakedLights,
						["activeBakedLights"] = Refii.Lighting.Engine_LightShadowBudget.ActiveBakedLightCount,
						["shadowSkippedBakedLights"] = Refii.Lighting.Engine_LightShadowBudget.ShadowSkippedBakedLightCount,
						["coupledDynamicLights"] = Refii.Lighting.Engine_LightShadowBudget.CoupledDynamicLightCount,
						["lgiBoundsSize"] = Refii.Lighting.Engine_LevelStaticLighting.Current is { } lgiCur
							? new[] { lgiCur.BoundsSize.X, lgiCur.BoundsSize.Y, lgiCur.BoundsSize.Z }
							: null,
						["bakedGridDims"] = Refii.Lighting.Engine_LevelStaticLighting.Current is { } lgiGrid
							? new[] { lgiGrid.LightGridCellsX, lgiGrid.LightGridCellsY, lgiGrid.LightGridCellsZ }
							: null,
					},
					["waterReflections"] = new Dictionary<string, object?>
					{
						["totalBodies"] = Refii.Level.Engine_WaterReflection.TotalWaterBodies,
						["activePasses"] = Refii.Level.Engine_WaterReflection.ActivePlanarReflectionPasses,
						["hiZCulledBodies"] = Refii.Level.Engine_WaterReflection.HiZCulledWaterBodies,
					},
					["shadows"] = new Dictionary<string, object?>
					{
						["oracleShadowCulled"] = GameEntities.OracleShadowCulledCount,
						["staticShadowSuppressed"] = Refii.Level.Engine_StaticHiZCuller.ShadowSuppressedCount,
						["activeSunShadowDistance"] = Refii.Lighting.Engine_LevelLighting.ActiveSunShadowDistance,
						["casterReachSuppressed"] = Refii.Lighting.Engine_ShadowReach.Suppressed,
						["casterReachConsidered"] = Refii.Lighting.Engine_ShadowReach.Considered,
					},
					["deepAudit"] = new Dictionary<string, object?>
					{
						["enabled"] = audit.DeepAuditEnabled,
						["trackedCount"] = audit.Summary.AuditedCount,
						["totalNodes"] = audit.Summary.TotalNodes,
						["leakCount"] = audit.Summary.BehindWallLeaks,
						["leakPrimitives"] = audit.Summary.BehindWallLeakPrims,
						["topLeaks"] = topLeaks,
					},
					["visualizers"] = new Dictionary<string, object?>
					{
						["freezeFreeCam"] = Refii.Core.Engine_CullingAudit.FreezeFreeCamActive,
						["showBoxes"] = Refii.Core.Engine_CullingAudit.ShowLeakBoxes,
						["showVisible"] = Refii.Core.Engine_CullingAudit.ShowVisibleBoxes,
						["showCulled"] = Refii.Core.Engine_CullingAudit.ShowCulledBoxes,
						["showLeaks"] = Refii.Core.Engine_CullingAudit.ShowLeakBoxesFilter,
						["showLights"] = Refii.Core.Engine_CullingAudit.ShowLightBoxes,
						["boxRangeMetres"] = Refii.Core.Engine_CullingAudit.BoxRangeMetres,
						["hiZPreview"] = Refii.Core.Engine_CullingAudit.HiZPreviewEnabled,
					},
				});
			}

			case "guestrender":
			{
				// The guest's own scene draw on or off (diagnostic): with it on, the title's
				// constant setters fill the device shadow the classic feed is checked against.
				bool? on = root.TryGetProperty("on", out JsonElement onValue)
					? onValue.ValueKind switch { JsonValueKind.True => true, JsonValueKind.False => false, _ => null }
					: null;
				return Ok(new Dictionary<string, object?> { ["applied"] = Refii.Host.HostBridge.SetGuestRender(on), ["on"] = on });
			}

			case "classic":
			{
				// THE CLASSIC RENDERER'S FEED, read back: the frame row's registers by name, the
				// lights the manager stated, the counts of every feed. `shadowMaps` is a lever:
				// "capture" (the light's depth), "black" or "white" (a constant map) to tell the
				// cascade lookup's two outcomes apart on screen.
				// `cullHide` / `cullShow`: a render layer (1-based, as the inspector numbers them) off
				// or back on for the drawn camera, to tell which layer draws something on screen.
				if (GetViewport().GetCamera3D() is { } cullCamera)
				{
					if (root.TryGetProperty("cullHide", out JsonElement ch) && ch.ValueKind == JsonValueKind.Number)
					{
						cullCamera.SetCullMaskValue(ch.GetInt32(), false);
					}
					if (root.TryGetProperty("cullShow", out JsonElement cs) && cs.ValueKind == JsonValueKind.Number)
					{
						cullCamera.SetCullMaskValue(cs.GetInt32(), true);
					}
				}
				// `hideNode` / `showNode`: one node by path off or back on, to find what draws a thing.
				if (root.TryGetProperty("hideNode", out JsonElement hn) && hn.ValueKind == JsonValueKind.String &&
					hn.GetString() is { } hidePath && GetTree().Root.GetNodeOrNull(hidePath) is Node3D hideTarget)
				{
					hideTarget.Visible = false;
				}
				if (root.TryGetProperty("showNode", out JsonElement sn) && sn.ValueKind == JsonValueKind.String &&
					sn.GetString() is { } showPath && GetTree().Root.GetNodeOrNull(showPath) is Node3D showTarget)
				{
					showTarget.Visible = true;
				}
				if (root.TryGetProperty("shadowMaps", out JsonElement sm) && sm.ValueKind == JsonValueKind.String)
				{
					string mode = sm.GetString() ?? "capture";
					if (mode is "capture" or "black" or "white")
					{
						Refii.Models.Engine_ClassicShadows.MapMode = mode;
					}
				}

				static Dictionary<string, object?> Registers(bool pixel, (string Name, int Register, int Count)[] list)
				{
					var block = new Dictionary<string, object?>();
					foreach ((string name, int register, int count) in list)
					{
						float[] values = Refii.Models.Engine_ClassicConstants.ReadFrame(pixel, register, count);
						block[$"c{register} {name}"] = values.Select(v => (double)v).ToArray();
					}
					return block;
				}

				var lights = new List<Dictionary<string, object?>>();
				foreach (Refii.Models.Engine_ClassicLights.Light light in Refii.Models.Engine_ClassicLights.Lights.Take(12))
				{
					lights.Add(new Dictionary<string, object?>
					{
						["index"] = light.Index,
						["type"] = light.Type,
						["position"] = new[] { light.Position.X, light.Position.Y, light.Position.Z },
						["radius"] = light.Radius,
						["colour"] = new[] { light.Colour.X, light.Colour.Y, light.Colour.Z },
						["intensity"] = light.Intensity,
						["direction"] = new[] { light.Direction.X, light.Direction.Y, light.Direction.Z },
						["range"] = light.Range,
						["flags"] = light.Flags,
						["zone"] = $"{light.Zone:X8}",
					});
				}
				bool haveSun = Refii.Models.Engine_ClassicFeed.TrySun(out Vector3 sunColour, out Vector3 sunDirection, out float sunIntensity);
				(long feedFrames, long fed) = Refii.Models.Engine_ClassicFeed.Counts;
				(int attached, int lit) = Refii.Models.Engine_ClassicLitInstances.Counts;
				(int built, int fellBack) = Refii.Models.Engine_ClassicMaterial.Counts;
				var particles = Refii.Models.Engine_ClassicParticles.Instance?.Counts ?? (0, 0, 0);
				return Ok(new Dictionary<string, object?>
				{
					["active"] = Refii.Models.Engine_ClassicMaterial.Active,
					// The raw exports, so a run's frame can be saved and replayed in the level viewer
					// (Engine_ClassicPath.LoadReplay).
					["frame"] = Refii.Models.Engine_ClassicFeed.RawFrame.Select(v => (double)v).ToArray(),
					// Our whole frame row, both stages, for a register-by-register diff against
					// the device shadow of a `guestrender` run.
					["psRow"] = Refii.Models.Engine_ClassicConstants.ReadFrame(true, 0, 256).Select(v => (double)v).ToArray(),
					["vsRow"] = Refii.Models.Engine_ClassicConstants.ReadFrame(false, 0, 256).Select(v => (double)v).ToArray(),
					["lightsRaw"] = Refii.Models.Engine_ClassicLights.RawLights().Select(v => (double)v).ToArray(),
					["mistsRaw"] = Refii.Models.Engine_ClassicMist.RawMists().Select(v => (double)v).ToArray(),
					["feedFrames"] = feedFrames,
					["fed"] = fed,
					["seconds"] = Refii.Models.Engine_ClassicFeed.Seconds,
					["lights"] = lights,
					["lightCount"] = Refii.Models.Engine_ClassicLights.Lights.Count,
					["litInstances"] = lit,
					["attachedInstances"] = attached,
					["liveRows"] = Refii.Models.Engine_ClassicConstants.LiveRows,
					["sharedLightRows"] = Refii.Models.Engine_ClassicLitInstances.SharedRows,
					["mists"] = Refii.Models.Engine_ClassicMist.Volumes.Count,
					["particles"] = particles.Item2,
					["particleGroups"] = particles.Item1,
					["waterSurfaces"] = Refii.Level.Engine_ClassicWater.Count,
					["materialsBuilt"] = built,
					["materialsFellBack"] = fellBack,
					["shadowMaps"] = Refii.Models.Engine_ClassicShadows.MapMode,
					["shadowsUp"] = Refii.Models.Engine_ClassicShadows.Instance is not null,
					["sun"] = haveSun ? new Dictionary<string, object?>
					{
						["colour"] = new[] { sunColour.X, sunColour.Y, sunColour.Z },
						["direction"] = new[] { sunDirection.X, sunDirection.Y, sunDirection.Z },
						["intensity"] = sunIntensity,
					} : null,
					// The sky elements' inputs as the title reads them (Engine_ClassicSkyElements):
					// SUN_INTENSITY p7 gates, SUN_GLARE_INTENSITY p100 x facing^2 x visibility^2
					// scales the sky object's colour, SUN_GLARE_SIZE p101 sizes; the visibilities are
					// the sun disc's and moon bloom's counted pixels (GPU readback).
					["sky"] = Refii.Level.Engine_ClassicSkyElements.Active ? SkyReadout() : null,
					["water"] = Refii.Level.Engine_ClassicWater.Describe(),
					["particleGroups"] = Refii.Models.Engine_ClassicParticles.Instance?.Describe(),
					["casters"] = Refii.Models.Engine_ClassicCasters.Census(),
					["litAssigned"] = Refii.Models.Engine_ClassicLitInstances.LastAssigned,
					["litSkipped"] = Refii.Models.Engine_ClassicLitInstances.LastSkipped,
					["ambient"] = new[]
					{
						Refii.Models.Engine_ClassicFeed.GlobalAmbient.X,
						Refii.Models.Engine_ClassicFeed.GlobalAmbient.Y,
						Refii.Models.Engine_ClassicFeed.GlobalAmbient.Z,
					},
					["ps"] = Registers(true, new[]
					{
						("ShadowRangeConstants", 12, 1), ("ShadowMapResolution", 13, 2), ("FadeBeginDistanceAndRange", 15, 1),
						("SimulationTime", 17, 1), ("PerspectiveConstants", 18, 1), ("EyePosition", 19, 1),
						("GlobalAmbientAndBrightness", 20, 1), ("LightmapFactorAndGamma", 21, 1),
						("AmbientNormalMapDarkeningColour", 22, 1), ("NormalMapLightAngleConstants", 23, 1),
						("AtmosphericFactors", 28, 1), ("GlobalTextureGammaRamp", 30, 1),
						("DirectionalLightShadowTransform0", 36, 4), ("DirectionalLightShadowTransform1", 40, 4),
						("Atmosphere", 64, 5), ("Mist", 72, 5),
						("LightPositions", 80, 2), ("LightColors", 87, 2), ("LightType", 94, 1), ("LightInvRadii", 96, 1),
						("LightSpotDirections", 98, 1), ("LightSpotParameters", 105, 1), ("LightPrimaryDirection", 109, 1),
						("LightScreenSpaceShadowMask", 112, 1), ("LightSpotShadowMask", 114, 1),
					}),
					["vs"] = Registers(false, new[]
					{
						("AtmosphericAdditiveFactor", 8, 1), ("EyePosition", 9, 1), ("SimulationTime", 10, 1),
						("TreeConstants", 15, 3), ("LightmapFactorAndGamma", 18, 1), ("AmbientLightReferenceDirection", 19, 1),
						("GlobalAmbientAndBrightness", 54, 1), ("LightPositions", 76, 2), ("LightColors", 83, 2),
						("LightType", 90, 1), ("LightPrimaryDirection", 105, 1), ("Atmosphere", 108, 5),
					}),
				});
			}

			case "lightpairs":
				// Omni/spot lights paired per instance in view, Mobile's way (MobileLightPairCensus): `{"op":"lightpairs"}`.
				return Ok((GameEntities.Current?.GetViewport() ?? GetViewport())?.GetCamera3D() is { } pairCamera ? Refii.Renderer.Mobile.MobileLightPairCensus.Describe(GetTree().Root, pairCamera) : new Dictionary<string, object?>());

			case "camera":
			{
				GameWorld? world = GetTree().Root.FindChild("GameWorld", true, false) as GameWorld;
				if (root.TryGetProperty("trace", out JsonElement ct) && ct.ValueKind == JsonValueKind.Number)
				{
					world?.BeginCameraTrace(ct.GetInt32());
					Refii.Camera.Engine_CameraFeed.ArmGate();
					return Ok(new Dictionary<string, object?> { ["tracing"] = world is not null, ["gateArmed"] = true });
				}

				// The camera, bodies and live effects share one timeline type (Engine_TickTimeline):
				// how often any of them re-placed past the snap bounds, and how often a correction
				// ran at its speed limit. Both should stay near zero while things move normally.
				Camera3D? drawn = GetViewport().GetCamera3D();
				return Ok(new Dictionary<string, object?>
				{
					["position"] = drawn is null ? null : new[] { drawn.GlobalPosition.X, drawn.GlobalPosition.Y, drawn.GlobalPosition.Z },
					["forward"] = drawn is null ? null : new[] { -drawn.GlobalBasis.Z.X, -drawn.GlobalBasis.Z.Y, -drawn.GlobalBasis.Z.Z },
					["up"] = drawn is null ? null : new[] { drawn.GlobalBasis.Y.X, drawn.GlobalBasis.Y.Y, drawn.GlobalBasis.Y.Z },
					["fov"] = drawn?.Fov,
					["trace"] = world?.CameraTraceReport(),
					["timelineSnaps"] = Refii.Core.Engine_TickTimeline.Snaps,
					["timelineSaturated"] = Refii.Core.Engine_TickTimeline.Saturated,
					["pace"] = Refii.Core.Engine_DrawAdvance.Pace,
					// Moving bodies (and camera) smoothed now and stops settled.
					["arrivalFits"] = Refii.Core.Engine_ArrivalFit.Live,
					["arrivalStops"] = Refii.Core.Engine_ArrivalFit.Stops,
					// The guest's stated pause: whether the drawn world is held this frame, how
					// many frames this hold has lasted, and the run totals.
					["guestPaused"] = Refii.Core.Engine_StatedPause.Latched,
					["pausedFrames"] = Refii.Core.Engine_StatedPause.HeldFrames,
					["pausedFramesTotal"] = Refii.Core.Engine_StatedPause.HeldFramesTotal,
					["pauses"] = Refii.Core.Engine_StatedPause.Pauses,
					// The draw point's latency margin, in ticks: the measured arrival lateness the
					// shared playhead sits behind, and the lateness it is steered toward.
					["marginTicks"] = Refii.Entities.Engine_DrawnFrame.Playhead.MarginTicks,
					["latenessTicks"] = Refii.Entities.Engine_DrawnFrame.Playhead.LatenessTicks,
					["frozenDrawTicks"] = Refii.Entities.Engine_DrawnFrame.FrozenDrawTicks,
					["cameraCarried"] = GameWorld.CarriedCameras,
					["cameraShaped"] = GameWorld.ShapedCameras,
					// THE C1 GATE: every block the guest's getter built beside the camera rebuilt from
					// the statements at that point (Engine_CameraGate); the kept rows go to
					// camera_gate.csv in the title's log folder. Armed with `trace` like the drawn trace.
					["stated"] = Refii.Camera.Engine_CameraFeed.Report(Refii.Core.Engine_Title.Active.LogsDirectory),
					// THE LOCAL CO-OP SCREEN: mode, drawn / told split, hybrid's state and swap, the tether as
					// stated now (values 21 distance, 22 separation, 23 serial) and hybrid's last decision.
					["coopScreen"] = GameSplitView.Report(),
				});
			}

			case "flicker":
			{
				// Write the post-fx flicker trap's frame ring now. Armed by `postfx_flicker_trap`
				// at launch; the write happens on the next rendered frame, so `lastDump` is the
				// PREVIOUS dump on this call and the new one on the next.
				bool armed = Refii.Lighting.Engine_PostFxEffect.TrapArmed;
				if (armed)
				{
					Refii.Lighting.Engine_PostFxEffect.RequestTrapDump();
				}

				return Ok(new Dictionary<string, object?>
				{
					["armed"] = armed,
					["lastDump"] = Refii.Lighting.Engine_PostFxEffect.TrapLastDump,
					["note"] = armed
						? "ring written on the next rendered frame; call again for its path"
						: "not armed: set postfx_flicker_trap to a ratio above 1 and relaunch",
				});
			}

			default:
				return null;
		}
	}
}
