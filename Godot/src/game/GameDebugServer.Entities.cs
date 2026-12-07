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

	/// <summary>The fx op's level-double census as a reply object.</summary>
	private static Dictionary<string, object?> DoublesReply((int Doubles, int LevelNodes, List<string> Rows) d) => new()
	{
		["count"] = d.Doubles,
		["levelNodes"] = d.LevelNodes,
		["rows"] = d.Rows,
	};

	private Dictionary<string, object?>? TryAnswerEntitiesOp(string op, JsonElement root)
	{
		switch (op)
		{
			case "looks":
			{
				// The drawn entities nearest the eye and what the guest states for their look.
				int take = root.TryGetProperty("count", out JsonElement lk) && lk.ValueKind == JsonValueKind.Number
					? System.Math.Clamp(lk.GetInt32(), 1, 64) : 12;
				Vector3 eye = GetViewport()?.GetCamera3D()?.GlobalPosition ?? Vector3.Zero;
				return Ok(new Dictionary<string, object?>
				{
					["looks"] = GameEntities.Current?.DescribeLooks(eye, take),
				});
			}

			case "entity":
			{
				// One drawn entity, as the feed sees it: stated parts with their model names, the
				// rig's bone mapping, and the skeleton's current hold state.
				uint address = root.TryGetProperty("addr", out JsonElement ad) && ad.ValueKind == JsonValueKind.String
					? System.Convert.ToUInt32(ad.GetString(), 16)
					: 0u;
				if (root.TryGetProperty("lighting", out JsonElement wantLighting) &&
					wantLighting.ValueKind == JsonValueKind.True)
				{
					// No address is the hero.
					return Ok(new Dictionary<string, object?>
					{
						["lighting"] = GameEntities.Current?.DescribeLighting(address),
					});
				}

				if (address == 0u)
				{
					return Ok(new Dictionary<string, object?> { ["animators"] = GameEntities.Current?.DescribeAnimators() });
				}
				uint[] morph = Refii.Host.HostBridge.GetEntityMorphParts(address, out int built);
				uint[] meshes = Refii.Host.HostBridge.GetEntityMeshParts(address, out int total);
				var parts = new List<object?>();
				foreach (uint part in morph.Concat(meshes))
				{
					parts.Add(new Dictionary<string, object?>
					{
						["hash"] = $"{part:X8}",
						["path"] = Refii.Level.Engine_PropModelIndex.Resolve(part, System.Array.Empty<string>()),
					});
				}

				if (root.TryGetProperty("trace", out JsonElement traceFrames) &&
					traceFrames.ValueKind == JsonValueKind.Number)
				{
					GameEntities.Current?.BeginTrace(address, traceFrames.GetInt32());
					return Ok(new Dictionary<string, object?> { ["tracing"] = $"{address:X8}" });
				}

				if (root.TryGetProperty("traceReport", out JsonElement wantTrace) &&
					wantTrace.ValueKind == JsonValueKind.True)
				{
					return Ok(new Dictionary<string, object?>
					{
						["address"] = $"{address:X8}",
						["trace"] = GameEntities.Current?.TraceReport(),
					});
				}

				if (root.TryGetProperty("sources", out JsonElement wantSources) &&
					wantSources.ValueKind == JsonValueKind.String)
				{
					return Ok(new Dictionary<string, object?>
					{
						["address"] = $"{address:X8}",
						["sources"] = GameEntities.Current?.DescribeLocalSources(address, wantSources.GetString() ?? string.Empty),
					});
				}

				if (root.TryGetProperty("skinning", out JsonElement wantSkinning) &&
					wantSkinning.ValueKind == JsonValueKind.String)
				{
					// `{"op":"entity","addr":"...","skinning":"<bone>"}`: the rig skinned from Godot's own
					// arrays against that bone carrying the mesh rigidly ("" for the bind position).
					return Ok(new Dictionary<string, object?>
					{
						["address"] = $"{address:X8}",
						["skinning"] = GameEntities.Current?.DescribeSkinning(address, wantSkinning.GetString() ?? string.Empty),
					});
				}

				if (root.TryGetProperty("bones", out JsonElement wantBones) &&
					wantBones.ValueKind == JsonValueKind.True)
				{
					return Ok(new Dictionary<string, object?>
					{
						["address"] = $"{address:X8}",
						["rig"] = GameEntities.Current?.DescribeBones(address),
					});
				}

				if (root.TryGetProperty("surfaces", out JsonElement wantSurfaces) &&
					wantSurfaces.ValueKind == JsonValueKind.True)
				{
					return Ok(new Dictionary<string, object?>
					{
						["address"] = $"{address:X8}",
						["surfaces"] = GameEntities.Current?.DescribeSurfaces(address),
					});
				}

				Refii.Host.HostBridge.BonePose? pose = Refii.Host.HostBridge.GetEntityPose(address);
				return Ok(new Dictionary<string, object?>
				{
					["address"] = $"{address:X8}",
					["morphBuilt"] = built,
					["meshTotal"] = total,
					["parts"] = parts,
					["attachments"] = GameEntities.Current?.DescribeAttachments(address),
					["poseBones"] = pose?.BoneCount,
					["poseSpace"] = pose?.Space,
					["poseTorn"] = pose?.Torn,
					["rig"] = GameEntities.Current?.DescribeRig(address),
					["leaves"] = GameEntities.Current?.DescribeLeaves(address),
				});
			}

			case "cloth":
			{
				// Every live cloth body: what it stands in for, its cost and its state.
				return Ok(Refii.Physics.Engine_ClothBody.Describe());
			}

			case "twins":
			{
				// The live entities and the static twins of one model family, with the hide
				// state of each: `{"op":"twins","model":"door"}`.
				string needle = root.TryGetProperty("model", out JsonElement wantModel) &&
					wantModel.ValueKind == JsonValueKind.String
					? wantModel.GetString() ?? string.Empty
					: string.Empty;
				bool apply = root.TryGetProperty("apply", out JsonElement wantApply) &&
					wantApply.ValueKind == JsonValueKind.True;
				return Ok(GameEntities.Current?.DescribeTwins(needle, apply) ?? new Dictionary<string, object?>());
			}

			case "casters":
			{
				// What the shadow passes draw, by owning node: `{"op":"casters"}`. With
				// `"moving":true`, what moved since the previous such call instead.
				Node? world = GameEntities.Current?.GetTree()?.Root;
				bool moving = root.TryGetProperty("moving", out JsonElement wantMoving) &&
					wantMoving.ValueKind == JsonValueKind.True;
				// `"dirtiers":N` samples N frames for casters moving on host-only frames; 0 reads the report.
				if (root.TryGetProperty("dirtiers", out JsonElement wantDirtiers) && wantDirtiers.ValueKind == JsonValueKind.Number)
				{
					int frames = wantDirtiers.GetInt32();
					if (frames > 0 && world is not null)
					{
						Refii.Lighting.Engine_ShadowDirtiers.Start(world, frames);
					}

					return Ok(Refii.Lighting.Engine_ShadowDirtiers.Report());
				}

				if (world is not null && root.TryGetProperty("materials", out JsonElement wantMaterials) &&
					wantMaterials.ValueKind == JsonValueKind.True)
				{
					return Ok(Refii.Lighting.Engine_CasterCensus.Materials(world));
				}

				return Ok(world is null
					? new Dictionary<string, object?>()
					: moving
						? Refii.Lighting.Engine_CasterCensus.Moving(world)
						: Refii.Lighting.Engine_CasterCensus.Describe(world));
			}

			case "doubles":
			{
				// Every drawn entity with a drawn static twin within `radius` metres (default
				// 0.5), any model: `{"op":"doubles","radius":0.5}`.
				float radius = root.TryGetProperty("radius", out JsonElement wantRadius) &&
					wantRadius.ValueKind == JsonValueKind.Number
					? (float)wantRadius.GetDouble()
					: 0.5f;
				return Ok(GameEntities.Current?.DescribeDoubles(radius) ?? new Dictionary<string, object?>());
			}

			case "charcensus":
			{
				// Characters in view against the other entities: surfaces, passes, LOD-0 triangles,
				// skinned vertices and shader builds (Engine_CharacterCensus): `{"op":"charcensus"}`.
				Camera3D? camera = GameEntities.Current?.GetViewport()?.GetCamera3D();
				return Ok(GameEntities.Current is not { } entities || camera is null
					? new Dictionary<string, object?>()
					: Refii.Entities.Engine_CharacterCensus.Describe(entities, camera));
			}

			default:
				return null;
		}
	}
}
