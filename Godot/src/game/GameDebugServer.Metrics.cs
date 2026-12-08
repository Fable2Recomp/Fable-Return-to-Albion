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
	/// <summary>
	/// The rex::perf counters nothing writes in this build, each with why: the guest never draws (the
	/// renderer is off, Godot renders), and Godot hosts the audio (HostAudioDriver, not the SDL driver).
	/// </summary>
	public static readonly IReadOnlyDictionary<string, string> PerfCounterAbsent = new Dictionary<string, string>
	{
		["frame_time_us"] = "set only by the GPU command processor's swap (XE_SWAP); Godot's frame time is refii_metrics",
		["fps"] = "set only by the GPU command processor's swap (XE_SWAP); Godot's fps is refii_metrics",
		["draw_calls"] = "written only by the D3D12 command processor (the Vulkan backend counts none); the guest never draws",
		["command_buffer_stalls"] = "written only by the D3D12 command processor (the Vulkan backend counts none); the guest never draws",
		["vertices_processed"] = "written only by the D3D12 command processor (the Vulkan backend counts none); the guest never draws",
		["texture_cache_hits"] = "written only by the D3D12 texture cache; the guest never draws",
		["texture_cache_misses"] = "written only by the D3D12 texture cache; the guest never draws",
		["pipeline_cache_hits"] = "written only by the D3D12 pipeline cache; the guest never draws",
		["pipeline_cache_misses"] = "written only by the D3D12 pipeline cache; the guest never draws",
		["buffer_queue_depth"] = "SDL audio driver only; Godot hosts the audio (HostAudioDriver)",
		["audio_frame_latency_us"] = "no writer anywhere in the runtime",
		["critical_region_contentions"] = "no writer anywhere in the runtime",
	};

	public override void _Process(double delta)
	{
		using (Refii.Core.Engine_FramePhases.Measure("gamedebugserver"))
		{
			SampleSimRebase();
			ProcessBody(delta);
			if (ShaderCeiling.IsActive)
			{
				ShaderCeiling.Tick(GetTree().Root);
			}
		}
	}

	/// <summary>The guest's expression meter as the host reads it, plus what the view did with it.</summary>
	private static Dictionary<string, object?> Meter()
	{
		Refii.Host.HostBridge.ExpressionMeter m = Refii.Host.HostBridge.GetExpressionMeter();
		(string Binding, float Degrees)? pip = Refii.Ui.Engine_HudView.Current?.ExpressionPip;
		return new Dictionary<string, object?>
		{
			["known"] = m.Known,
			["on"] = m.On,
			["up"] = m.Up,
			["mode"] = m.Mode,
			["armedA"] = m.ArmedA,
			["armedB"] = m.ArmedB,
			["latched"] = m.Latched,
			["position"] = m.Position,
			["speed"] = m.Speed,
			["band"] = m.Band,
			["pipRunning"] = m.PipRunning,
			["viewPipBinding"] = pip?.Binding,
			["viewPipDegrees"] = pip?.Degrees,
		};
	}

	/// <summary>What the guest states about the UI right now — the reading, not an inference.</summary>
	private static Dictionary<string, object?> State()
	{
		var state = new Dictionary<string, object?> { ["guest"] = HostBridgeUp() };

		// Where the player is, as the guest states it.
		if (GameWhereabouts.Current is { } place)
		{
			state["level"] = new Dictionary<string, object?>
			{
				["name"] = place.DisplayName,
				["key"] = place.LevelKey,
				["world"] = place.World,
				["entrance"] = place.Entrance,
				["hash"] = $"{place.Key:X8}",
			};
		}
		else
		{
			state["level"] = "none (before the first load, or between levels)";
		}
		if (Engine_UiSource.Current.GetInGameScreens() is { } screens)
		{
			state["screen"] = screens.Current.ToString();
			state["screenId"] = (int)screens.Current;

			var owned = new Dictionary<string, object?>();
			foreach (KeyValuePair<uint, int> entry in screens.Owned)
			{
				owned[entry.Value.ToString()] = $"{entry.Key:X8}";
			}

			state["owned"] = owned;
		}
		else if (CurrentScreen() is { } gui)
		{
			state["screen"] = gui.Name;
			state["screenId"] = (int)gui.Id;
			// A title whose screens are boxes, not pause modes (Fable 3's Options), states the front one.
			if (gui.Id == NoScreen &&
				Refii.Core.Engine_TitleGame.Active.DebugRequest("screen", default) is { } boxed &&
				boxed.TryGetValue("box", out object? box) && box is string kind)
			{
				state["screen"] = kind;
				state["screenBox"] = boxed["address"];
			}
		}
		else
		{
			state["screen"] = "no manager";
		}

		if ((Engine_UiSource.Current.GetPauseState() ??
				(HostBridgeUp() ? Refii.Host.HostBridge.GetPauseState() : null)) is { } pause)
		{
			state["pauseScreenId"] = pause.ScreenId;
			state["modalId"] = pause.ModalId;
			state["modalMode"] = pause.ModalMode;
			state["tab"] = pause.CurrentTab;
		}

		state["captureScreen"] = Engine_UiSource.Current.MenuScreenId();
		return state;
	}

	/// <summary>The spawn capture, as the guest last stated it.</summary>
	private static Dictionary<string, object?> Rows()
	{
		var rows = new List<Dictionary<string, object?>>();
		List<Engine_UiModel.MenuRow> captured =
			Engine_UiSource.Current.GetMenuRows(out ulong generation);
		foreach (Engine_UiModel.MenuRow row in captured)
		{
			rows.Add(new Dictionary<string, object?>
			{
				["name"] = row.Name,
				["parent"] = row.Parent,
				["label"] = row.Label,
				["id"] = row.Id,
				["eventType"] = row.EventType,
				["rating"] = row.Rating,
			});
		}

		return new Dictionary<string, object?>
		{
			["generation"] = generation,
			["screen"] = Engine_UiSource.Current.MenuScreenId(),
			["rows"] = rows,
		};
	}

	/// <summary>The filtered tail of ONE file, read shared — its writer is still writing.</summary>
	private static List<string> TailOf(string path, int take, string match)
	{
		var kept = new List<string>();
		try
		{
			using var stream = new System.IO.FileStream(
				path, System.IO.FileMode.Open, System.IO.FileAccess.Read,
				System.IO.FileShare.ReadWrite);
			using var reader = new System.IO.StreamReader(stream);
			while (reader.ReadLine() is { } line)
			{
				if (match.Length != 0 &&
					!line.Contains(match, System.StringComparison.OrdinalIgnoreCase))
				{
					continue;
				}

				kept.Add(line);
				if (kept.Count > 4000)
				{
					kept.RemoveRange(0, 2000);
				}
			}
		}
		catch (System.Exception)
		{
			// A rotating segment can vanish mid-read; the other segments still answer.
		}

		if (kept.Count > take)
		{
			kept.RemoveRange(0, kept.Count - take);
		}

		return kept;
	}

	/// <summary>
	/// The tail of the game's own log, so a question can be asked without leaving the channel.
	/// `match` filters to lines containing it, which is what makes 40 lines enough.
	/// </summary>
	private static Dictionary<string, object?> Tail(int lines, string match)
	{
		string path = GameLogPaths.GodotLog;
		var kept = new List<string>();
		try
		{
			// Read-shared: the engine is writing this file while we read it.
			using var stream = new System.IO.FileStream(
				path, System.IO.FileMode.Open, System.IO.FileAccess.Read,
				System.IO.FileShare.ReadWrite);
			using var reader = new System.IO.StreamReader(stream);
			while (reader.ReadLine() is { } line)
			{
				if (match.Length != 0 &&
					!line.Contains(match, System.StringComparison.OrdinalIgnoreCase))
				{
					continue;
				}

				kept.Add(line);
				if (kept.Count > 4000)
				{
					kept.RemoveRange(0, 2000);
				}
			}
		}
		catch (System.Exception error)
		{
			return new Dictionary<string, object?> { ["error"] = error.Message, ["path"] = path };
		}

		int take = lines < 1 ? 1 : lines;
		if (kept.Count > take)
		{
			kept.RemoveRange(0, kept.Count - take);
		}

		return new Dictionary<string, object?> { ["path"] = path, ["lines"] = kept };
	}

	/// <summary>
	/// The metrics reply's `gc` block: run totals, the last collection, the last 200 frames
	/// folded (bytes per frame, frames with a collection), and the GC's own configuration.
	/// </summary>
	private static Dictionary<string, object?> GcReport()
	{
		System.GCMemoryInfo info = System.GC.GetGCMemoryInfo();
		System.ReadOnlySpan<System.GCGenerationInfo> generations = info.GenerationInfo;
		long latest = Refii.Core.Engine_GcFrames.LatestFrame;
		var recent = new List<object?>();
		List<Refii.Core.Engine_GcFrames.Collection> collections =
			Refii.Core.Engine_GcFrames.CollectionsSince(latest - 200);
		foreach (Refii.Core.Engine_GcFrames.Collection c in collections)
		{
			recent.Add(Refii.Core.Engine_GcFrames.Describe(c));
		}

		return new Dictionary<string, object?>
		{
			["gen0"] = System.GC.CollectionCount(0),
			["gen1"] = System.GC.CollectionCount(1),
			["gen2"] = System.GC.CollectionCount(2),
			["pauseMsTotal"] = System.GC.GetTotalPauseDuration().TotalMilliseconds,
			["allocatedMB"] = System.GC.GetTotalAllocatedBytes() / 1048576.0,
			["steadyAllocMBPerSec"] = System.Math.Round(Refii.Core.Engine_FramePhases.SteadyAllocMBPerSec, 2),
			["steadyGen0PerMin"] = System.Math.Round(Refii.Core.Engine_FramePhases.SteadyGen0PerMin, 1),
			["steadyGen2PerMin"] = System.Math.Round(Refii.Core.Engine_FramePhases.SteadyGen2PerMin, 2),
			["heapMB"] = info.HeapSizeBytes / 1048576.0,
			["gen0MB"] = generations[0].SizeAfterBytes / 1048576.0,
			["gen1MB"] = generations[1].SizeAfterBytes / 1048576.0,
			["gen2MB"] = generations[2].SizeAfterBytes / 1048576.0,
			["lohMB"] = generations[3].SizeAfterBytes / 1048576.0,
			["lastPauseMs"] = info.PauseDurations[0].TotalMilliseconds,
			// Committed, not just live: the gap between this and `heapMB` is large-object
			// fragmentation.
			["committedMB"] = System.Math.Round(info.TotalCommittedBytes / 1048576.0, 1),
			["lastPromotedMB"] = info.PromotedBytes / 1048576.0,
			// The GC's own view of the phone's memory. At or over the high-load threshold (90% of
			// physical by default; GCHighMemPercent moves it) it treats memory as scarce: a
			// collection with enough gen2 fragmentation to reclaim is escalated to a compacting
			// full one. Android keeps MemAvailable low by design, so a phone can sit above it.
			["memoryLoadPercent"] = info.TotalAvailableMemoryBytes > 0
				? System.Math.Round(100.0 * info.MemoryLoadBytes / info.TotalAvailableMemoryBytes, 1) : null,
			["highMemoryLoadPercent"] = info.TotalAvailableMemoryBytes > 0
				? System.Math.Round(100.0 * info.HighMemoryLoadThresholdBytes / info.TotalAvailableMemoryBytes, 1) : null,
			["totalAvailableMB"] = info.TotalAvailableMemoryBytes / 1048576,
			// The last 200 frames (about 7 s at the phone's 30 FPS cap) from the frame ring.
			["recentFrames"] = Refii.Core.Engine_GcFrames.Summarise(
				Refii.Core.Engine_GcFrames.RowsSince(latest - 200)),
			["recentCollections"] = recent,
			["workers"] = Refii.Core.Engine_GcFrames.Workers(),
			["config"] = Refii.Core.Engine_GcFrames.Configuration(),
		};
	}

	/// <summary>The frames that exceeded the hitch threshold, each with its phases.</summary>
	private static List<object?> Hitches()
	{
		var rows = new List<object?>();
		lock (Refii.Core.Engine_FramePhases.Hitches)
		{
			foreach (Refii.Core.Engine_FramePhases.Hitch hitch in Refii.Core.Engine_FramePhases.Hitches)
			{
				rows.Add(new Dictionary<string, object?>
				{
					["totalMs"] = System.Math.Round(hitch.TotalMs, 1),
					["phases"] = hitch.Phases,
					// The widest stretch of that frame no phase accounts for. `process_total`
					// spans the whole _Process pass, so this is where to look when the named
					// phases sum to nothing like the frame's cost.
					["gap"] = hitch.Gap,
				});
			}
		}

		return rows;
	}

	private (double Seconds, uint Tick)? _statedClock;

	private double _rebasePrevSeconds;

	/// <summary>
	/// Counts every step the guest re-based across — the lurch, as it happens.
	/// </summary>
	/// <remarks>
	/// Reads one word, the clock at `game+0x110`: the tick counter at `game+0xFC` is written at
	/// a different instruction, so comparing the two from Godot's thread races.
	///
	/// A step advances the clock by exactly 1/30 s
	/// (`82276f14 fmadd f2, f3, f27, f26`, stored at `82276f18`), so any advance is a whole
	/// number of steps — unless the guest took the branch at `82276fb4` and slammed the clock
	/// to now, which lands off the grid. Drawing at a rate above the step rate means an
	/// occasional advance of exactly two steps, and that is legitimate, so the test is
	/// "integer multiple", not "one step".
	/// </remarks>
	private void SampleSimRebase()
	{
		if (Refii.Host.HostBridge.SimClock() is not { } clock || clock.Seconds <= 0.0)
		{
			return;
		}

		double previous = _rebasePrevSeconds;
		_rebasePrevSeconds = clock.Seconds;
		if (previous <= 0.0 || clock.Seconds <= previous)
		{
			return;  // first sample, or the world restarted its clock
		}

		double steps = (clock.Seconds - previous) * Refii.Core.Engine_TickClock.HighFrequencyStepsPerSecond;
		double off = steps - System.Math.Round(steps);
		++SimStepsSeen;
		if (System.Math.Abs(off) > 0.02)
		{
			++SimRebasedSteps;
			SimSkippedSteps += System.Math.Abs(off);
			if (System.Math.Abs(steps) > SimRebaseWorstSteps)
			{
				SimRebaseWorstSteps = System.Math.Abs(steps);
			}
		}
	}

	/// <summary>
	/// The guest's own sim clock, and how fast it is actually advancing.
	/// </summary>
	/// <remarks>
	/// Measured because it varies: `sub_82276D10` advances the clock by exactly 1/30 s per
	/// high-frequency step, but when it falls more than one step behind it takes ONE step and
	/// re-bases to now, discarding the lost time (0x82276FA4). The rate is 15 a second while the
	/// guest keeps up and lower under load, with discontinuities.
	/// </remarks>
	private void SampleStatedClock()
	{
		_statedClock = Refii.Host.HostBridge.SimClock();
		_timeBase = Refii.Host.HostBridge.TimeBase();
		if (_statedClock is not { } clock)
		{
			return;
		}

		ulong now = Godot.Time.GetTicksUsec();
		if (_statedPrevUsec != 0UL && now > _statedPrevUsec && clock.Tick > _statedPrevTick)
		{
			double seconds = (now - _statedPrevUsec) / 1e6;
			_statedHz = (clock.Tick - _statedPrevTick) / seconds;
		}

		_statedPrevSeconds = clock.Seconds;
		_statedPrevTick = clock.Tick;
		_statedPrevUsec = now;
	}

	private Dictionary<string, object?>? TryAnswerMetricsOp(string op, JsonElement root)
	{
		switch (op)
		{
			case "hang":
			{
				// What the bridge's hang watchdog wrote this run. Answerable only once the main
				// thread is back (this op is served by it); the report itself was written while
				// it was not. `summary` is the report's headline lines; the file has the rest.
				var reply = new Dictionary<string, object?>();
				if (Refii.Host.HostBridge.HangReport() is not { } hang)
				{
					reply["bridge"] = "down";
					return Ok(reply);
				}

				reply["reports"] = hang.Reports;
				reply["stalled"] = hang.Stalled;
				reply["lastStallSeconds"] = hang.LastStallSeconds;
				reply["lastPath"] = hang.LastPath;
				if (hang.Reports > 0 && hang.LastPath.Length != 0 && System.IO.File.Exists(hang.LastPath))
				{
					var summary = new List<string>();
					foreach (string line in System.IO.File.ReadLines(hang.LastPath))
					{
						if (line.StartsWith("=== ") || line.StartsWith("stall:") ||
							line.StartsWith("in phase") || line.StartsWith("memory:") ||
							line.StartsWith("time base:") || line.StartsWith("--- main thread"))
						{
							summary.Add(line);
						}
					}

					reply["summary"] = summary;
				}

				return Ok(reply);
			}

			case "state":
				return Ok(State());

			case "rows":
				return Ok(Refii.Core.Engine_TitleGame.Active.DebugRequest("rows", root) ?? Rows());

			case "peek":
			{
				// Raw guest words. The microscope: a pointer chain's next hop, without another
				// native rebuild. Loopback-only like everything here; read-only by construction.
				uint addr = root.TryGetProperty("addr", out JsonElement a)
					? System.Convert.ToUInt32(a.GetString() ?? "0", 16)
					: 0u;
				uint count = root.TryGetProperty("words", out JsonElement n)
					? (uint)n.GetInt64()
					: 8u;
				uint[] words = Refii.Host.HostBridge.Peek(addr, count);
				var hex = new List<string>(words.Length);
				foreach (uint word in words)
				{
					hex.Add($"{word:X8}");
				}

				return Ok(new Dictionary<string, object?>
				{
					["addr"] = $"{addr:X8}",
					["words"] = hex,
				});
			}

			case "threads":
			{
				// Every kernel-registered thread with a guest backtrace, innermost first —
				// the freeze instrument. Raw addresses, hex: IDA owns naming them.
				bool withBacktrace = !root.TryGetProperty("bt", out JsonElement b) || b.GetBoolean();
				var threads = new List<Dictionary<string, object?>>();
				foreach (Refii.Host.HostBridge.GuestThreadInfo info in
					Refii.Host.HostBridge.GetGuestThreads())
				{
					var entry = new Dictionary<string, object?>
					{
						["tid"] = info.Tid,
						["name"] = info.Name,
						["guest"] = info.IsGuestThread,
						["main"] = info.IsMainThread,
						["running"] = info.Running,
						["priority"] = info.Priority,
						["cpu"] = info.Cpu,
						["r1"] = $"{info.R1:X8}",
						["lr"] = $"{info.Lr:X8}",
					};
					if (withBacktrace && info.IsGuestThread)
					{
						var frames = new List<string>();
						foreach (uint frame in Refii.Host.HostBridge.GetGuestBacktrace(info.Tid))
						{
							frames.Add($"{frame:X8}");
						}

						entry["backtrace"] = frames;
					}

					threads.Add(entry);
				}

				return Ok(new Dictionary<string, object?> { ["threads"] = threads });
			}

			case "objects":
			{
				string match = root.TryGetProperty("match", out JsonElement m)
					? m.GetString() ?? string.Empty
					: string.Empty;
				string wantType = root.TryGetProperty("type", out JsonElement ty)
					? ty.GetString() ?? string.Empty
					: string.Empty;
				var objects = new List<Dictionary<string, object?>>();
				List<Refii.Host.HostBridge.KernelObjectInfo> table =
					Refii.Host.HostBridge.GetKernelObjects(out uint total);
				foreach (Refii.Host.HostBridge.KernelObjectInfo info in table)
				{
					string typeName = info.Type < (uint)KernelObjectTypes.Length
						? KernelObjectTypes[info.Type]
						: info.Type.ToString();
					if (wantType.Length != 0 &&
						!typeName.Equals(wantType, System.StringComparison.OrdinalIgnoreCase))
					{
						continue;
					}

					if (match.Length != 0 &&
						!info.Name.Contains(match, System.StringComparison.OrdinalIgnoreCase))
					{
						continue;
					}

					objects.Add(new Dictionary<string, object?>
					{
						["handle"] = $"{info.Handle:X8}",
						["type"] = typeName,
						["name"] = info.Name,
					});
				}

				return Ok(new Dictionary<string, object?>
				{
					["total"] = total,
					["listed"] = objects.Count,
					["objects"] = objects,
				});
			}

			case "perf":
			{
				// Run totals (accumulators) and live levels (gauges); rates are deltas between
				// reads. lastFrame: the counts of the last host frame (RefiiHostFrameMark).
				// A counter with no writer on this architecture is not offered (PerfCounterAbsent).
				var counters = new Dictionary<string, object?>();
				foreach ((string name, long value) in Refii.Host.HostBridge.GetPerfCounters())
				{
					if (!PerfCounterAbsent.ContainsKey(name))
					{
						counters[name] = value;
					}
				}

				var lastFrame = new Dictionary<string, object?>();
				foreach ((string name, long value) in Refii.Host.HostBridge.GetPerfSnapshots())
				{
					if (!PerfCounterAbsent.ContainsKey(name))
					{
						lastFrame[name] = value;
					}
				}

				return Ok(new Dictionary<string, object?>
				{
					["counters"] = counters,
					["lastFrame"] = lastFrame,
					["absent"] = PerfCounterAbsent,
				});
			}

			case "exports":
			{
				bool unimplemented = root.TryGetProperty("unimplemented", out JsonElement u) &&
					u.GetBoolean();
				string match = root.TryGetProperty("match", out JsonElement m)
					? m.GetString() ?? string.Empty
					: string.Empty;
				int limit = root.TryGetProperty("limit", out JsonElement l) ? l.GetInt32() : 200;
				var exports = new List<Dictionary<string, object?>>();
				uint total = 0;
				for (uint first = 0; exports.Count < limit;)
				{
					List<Refii.Host.HostBridge.KernelExportInfo> page =
						Refii.Host.HostBridge.GetKernelExports(first, unimplemented, out total);
					if (page.Count == 0)
					{
						break;
					}

					foreach (Refii.Host.HostBridge.KernelExportInfo info in page)
					{
						if (exports.Count >= limit)
						{
							break;
						}

						if (match.Length != 0 && !info.Name.Contains(
								match, System.StringComparison.OrdinalIgnoreCase))
						{
							continue;
						}

						exports.Add(new Dictionary<string, object?>
						{
							["name"] = info.Name,
							["ordinal"] = info.Ordinal,
							["implemented"] = info.Implemented,
							["variable"] = info.IsVariable,
						});
					}

					first += (uint)page.Count;
					if (first >= total)
					{
						break;
					}
				}

				return Ok(new Dictionary<string, object?>
				{
					["total"] = total,
					["listed"] = exports.Count,
					["exports"] = exports,
				});
			}

			case "cvars":
			{
				string match = root.TryGetProperty("match", out JsonElement m)
					? m.GetString() ?? string.Empty
					: string.Empty;
				var cvars = new List<Dictionary<string, object?>>();
				var seenNames = new HashSet<string>(System.StringComparer.OrdinalIgnoreCase);
				int count = Refii.Host.HostBridge.GetCvarCount();
				for (int i = 0; i < count; ++i)
				{
					if (Refii.Host.HostBridge.GetCvar(i) is not { } info)
					{
						continue;
					}

					seenNames.Add(info.Name);
					if (match.Length != 0 &&
						!info.Name.Contains(match, System.StringComparison.OrdinalIgnoreCase) &&
						!info.Category.Contains(match, System.StringComparison.OrdinalIgnoreCase))
					{
						continue;
					}

					cvars.Add(new Dictionary<string, object?>
					{
						["name"] = info.Name,
						["value"] = info.Value,
						["default"] = info.Default,
						["category"] = info.Category,
						["type"] = info.Type < (uint)CvarTypes.Length
							? CvarTypes[info.Type]
							: info.Type.ToString(),
						["lifecycle"] = info.Lifecycle < (uint)CvarLifecycles.Length
							? CvarLifecycles[info.Lifecycle]
							: info.Lifecycle.ToString(),
						["modified"] = info.Modified,
						["debugOnly"] = info.DebugOnly,
					});
				}

				foreach ((Refii.Launcher.Core.RuntimeCVarDefinition def, string val, bool modified) in
					Refii.Core.Engine_RefiiConfig.GetGodotCvars())
				{
					if (seenNames.Contains(def.Name))
					{
						continue;
					}

					if (match.Length != 0 &&
						!def.Name.Contains(match, System.StringComparison.OrdinalIgnoreCase) &&
						!def.Category.Contains(match, System.StringComparison.OrdinalIgnoreCase))
					{
						continue;
					}

					cvars.Add(new Dictionary<string, object?>
					{
						["name"] = def.Name,
						["value"] = val,
						["default"] = def.DefaultValue,
						["category"] = def.Category,
						["type"] = def.Type.ToString().ToLowerInvariant(),
						["lifecycle"] = "hot-reload",
						["modified"] = modified,
						["debugOnly"] = false,
					});
				}

				return Ok(new Dictionary<string, object?>
				{
					["count"] = cvars.Count,
					["cvars"] = cvars,
				});
			}

			case "cvar-set":
			{
				string name = root.TryGetProperty("name", out JsonElement n)
					? n.GetString() ?? string.Empty
					: string.Empty;
				string value = root.TryGetProperty("value", out JsonElement v)
					? v.GetString() ?? string.Empty
					: string.Empty;
				if (name.Length == 0)
				{
					return new Dictionary<string, object?>
					{
						["ok"] = false, ["error"] = "cvar-set needs a name",
					};
				}

				// Update both registries when a CVar exists on both sides (e.g. fx_weapon_augment_always_active)
				// so Godot config overrides and OnConfigChanged listeners stay in sync with the native runtime.
				bool nativeAccepted = Refii.Host.HostBridge.SetCvar(name, value);
				bool godotAccepted = Refii.Core.Engine_RefiiConfig.TrySetGodotCvar(name, value);
				bool accepted = nativeAccepted || godotAccepted;
				bool restartRequired = Refii.Core.Engine_RendererMode.IsLatched &&
					string.Equals(name, "lighting_model", System.StringComparison.Ordinal);
				return Ok(new Dictionary<string, object?>
				{
					["name"] = name,
					["accepted"] = accepted,
					["restartRequired"] = restartRequired,
				});
			}

			case "sockets":
			{
				var sockets = new List<Dictionary<string, object?>>();
				foreach ((uint handle, uint port, ulong native) in
					Refii.Host.HostBridge.GetGuestSockets())
				{
					sockets.Add(new Dictionary<string, object?>
					{
						["handle"] = $"{handle:X8}",
						["boundPort"] = port,
						["nativeHandle"] = native,
					});
				}

				return Ok(new Dictionary<string, object?> { ["sockets"] = sockets });
			}

			case "poke":
			{
				uint addr = root.TryGetProperty("addr", out JsonElement a)
					? System.Convert.ToUInt32(a.GetString() ?? "0", 16)
					: 0u;
				uint value = root.TryGetProperty("value", out JsonElement v)
					? System.Convert.ToUInt32(v.GetString() ?? "0", 16)
					: 0u;
				bool wrote = Refii.Host.HostBridge.Poke(addr, value);
				return Ok(new Dictionary<string, object?>
				{
					["addr"] = $"{addr:X8}",
					["wrote"] = wrote,
					["refused"] = wrote ? null : "page is untracked or not writable",
				});
			}

			case "heap":
			{
				uint addr = root.TryGetProperty("addr", out JsonElement a)
					? System.Convert.ToUInt32(a.GetString() ?? "0", 16)
					: 0u;
				if (Refii.Host.HostBridge.HeapLookup(addr) is not { } info)
				{
					return Ok(new Dictionary<string, object?>
					{
						["addr"] = $"{addr:X8}", ["heap"] = false,
					});
				}

				return Ok(new Dictionary<string, object?>
				{
					["addr"] = $"{addr:X8}",
					["heap"] = true,
					["heapBase"] = $"{info.HeapBase:X8}",
					["heapSize"] = info.HeapSize,
					["pageSize"] = info.PageSize,
					["protect"] = info.Protect,
					["writable"] = (info.Protect & 2u) != 0,
				});
			}

			case "heapcensus":
			{
				// The MANAGED heap (`heap` is the guest's): the GC's split by generation and the
				// known caches counted. `{"op":"heapcensus","collect":true}` first runs a blocking
				// compacting gen2 (large objects compacted too, a long pause) and adds the live split.
				bool collect = root.TryGetProperty("collect", out JsonElement collectValue) &&
					collectValue.ValueKind == JsonValueKind.True;
				return Ok(Refii.Core.Engine_HeapCensus.Describe(collect));
			}

			case "probe":
			{
				string what = root.TryGetProperty("do", out JsonElement d)
					? d.GetString() ?? string.Empty
					: string.Empty;
				if (what == "set")
				{
					uint addr = root.TryGetProperty("addr", out JsonElement a)
						? System.Convert.ToUInt32(a.GetString() ?? "0", 16)
						: 0u;
					int slot = Refii.Host.HostBridge.ProbeSet(addr);
					return Ok(new Dictionary<string, object?>
					{
						["slot"] = slot,
						["error"] = slot switch
						{
							-1 => "all 16 slots armed — clear one",
							-2 => "not a recompiled function start",
							-3 => "guest not up",
							_ => null,
						},
					});
				}

				if (what == "snapshot")
				{
					// Arm (`arm`: true) or read the slot's constant snapshot: the guest device's
					// VS and PS shadows as they stood when the probed function last returned.
					int snapSlot = root.TryGetProperty("slot", out JsonElement ss) ? ss.GetInt32() : -1;
					if (root.TryGetProperty("arm", out JsonElement armValue) && armValue.ValueKind == JsonValueKind.True)
					{
						return Ok(new Dictionary<string, object?> { ["armed"] = Refii.Host.HostBridge.ProbeSnapshotArm(snapSlot) });
					}
					float[]? snap = Refii.Host.HostBridge.ProbeSnapshotRead(snapSlot);
					return Ok(new Dictionary<string, object?>
					{
						["ready"] = snap is not null,
						["vs"] = snap?.Take(1024).Select(v => (double)v).ToArray(),
						["ps"] = snap?.Skip(1024).Select(v => (double)v).ToArray(),
					});
				}

				if (what == "clear")
				{
					int slot = root.TryGetProperty("slot", out JsonElement s)
						? s.GetInt32()
						: -1;
					return Ok(new Dictionary<string, object?>
					{
						["cleared"] = Refii.Host.HostBridge.ProbeClear(slot),
					});
				}

				// read / list
				var probes = new List<Dictionary<string, object?>>();
				for (int slot = 0; slot < 16; ++slot)
				{
					if (Refii.Host.HostBridge.ProbeRead(slot) is { } state && state.Addr != 0)
					{
						var argsHex = new List<string>();
						foreach (ulong arg in state.LastArgs)
						{
							argsHex.Add($"{arg:X}");
						}

						probes.Add(new Dictionary<string, object?>
						{
							["slot"] = slot,
							["addr"] = $"{state.Addr:X8}",
							["hits"] = state.Hits,
							["lastLr"] = $"{state.LastLr:X8}",
							["lastArgs"] = argsHex,
						});
					}
				}

				return Ok(new Dictionary<string, object?> { ["probes"] = probes });
			}

			case "guestlog":
			{
				// The EMBEDDED guest's own segmented logs beside the executable — the ones the
				// usual location does not hold. `which` = guest (refii_*.log*) or launcher.
				string which = root.TryGetProperty("which", out JsonElement w)
					? w.GetString() ?? "guest"
					: "guest";
				int lines = root.TryGetProperty("lines", out JsonElement n) ? n.GetInt32() : 40;
				string match = root.TryGetProperty("match", out JsonElement m)
					? m.GetString() ?? string.Empty
					: string.Empty;
				// The launcher's log is read where the launcher writes it; the guest's are the title's own (logs/<Title>).
				string logs = which == "launcher"
					? System.IO.Path.GetDirectoryName(Refii.Launcher.Core.LauncherPaths.GetLauncherLogPath())!
					: Refii.Core.Engine_Title.Active.LogsDirectory;
				string[] files;
				try
				{
					files = which == "launcher"
						? System.IO.Directory.GetFiles(logs, "refii-launcher.log*")
						: System.IO.Directory.GetFiles(logs, Refii.Core.Engine_Title.Active.GuestLogPattern);
				}
				catch (System.Exception error)
				{
					return new Dictionary<string, object?>
					{
						["ok"] = false, ["error"] = error.Message, ["dir"] = logs,
					};
				}

				// Newest FILE first, then its segments oldest-to-newest within the tail.
				System.Array.Sort(files, (x, y) =>
					System.IO.File.GetLastWriteTimeUtc(y)
						.CompareTo(System.IO.File.GetLastWriteTimeUtc(x)));
				var kept = new List<string>();
				foreach (string file in files)
				{
					if (kept.Count >= lines)
					{
						break;
					}

					kept.AddRange(TailOf(file, lines - kept.Count, match));
				}

				return Ok(new Dictionary<string, object?> { ["dir"] = logs, ["lines"] = kept });
			}

			case "tracy":
				return AnswerTracy(root);

			case "mark":
			{
				string text = root.TryGetProperty("text", out JsonElement t)
					? t.GetString() ?? string.Empty
					: string.Empty;
				GD.Print($"[mark] {text}");
				Refii.Host.HostBridge.TraceMessage($"mark: {text}");
				Refii.Ui.Engine_UiStatementRecord.Note('M', text);
				return Ok(new Dictionary<string, object?> { ["marked"] = text });
			}

			case "drawcensus":
			{
				// The main view's surfaces and material passes by owner and family, and the draws
				// left once equal (mesh, surface, material) keys merge: `{"op":"drawcensus"}`.
				Node? world = GameEntities.Current?.GetTree()?.Root;
				Camera3D? camera = GameEntities.Current?.GetViewport()?.GetCamera3D();
				return Ok(world is null || camera is null
					? new Dictionary<string, object?>()
					: Refii.Core.Engine_DrawCensus.Describe(world, camera));
			}

			case "instanceuniforms":
			{
				// The instances holding a slot of Godot's instance-uniform buffer, by owner, against
				// its capacity: `{"op":"instanceuniforms"}`. The whole tree, so a scene without
				// GameEntities (the phone's) is counted too.
				return Ok(Refii.Core.Engine_InstanceUniformCensus.Describe(GetTree().Root));
			}

			case "canvascensus":
			{
				// The 2D pass by viewport and CanvasLayer: visible items, the pixels they cover, their
				// materials and screen reads, and each layer's pass priced: `{"op":"canvascensus"}`.
				return Ok(Refii.Ui.Engine_CanvasCensus.Describe(GetTree()));
			}

			case "lodcensus":
			{
				// The main view's triangles by owner and mesh, at the level Godot picks and at the
				// guest's per-object pick: `{"op":"lodcensus"}`.
				Node? world = GameEntities.Current?.GetTree()?.Root;
				Viewport? view = GameEntities.Current?.GetViewport();
				return Ok(world is null || view is null
					? new Dictionary<string, object?>()
					: Refii.Models.Engine_MdlLodCensus.Describe(world, view));
			}

			case "gpuprofile":
			{
				// Godot's per-pass GPU timings: the split of `renderGpuMs`. Present only while the
				// engine captures timestamps (`gpu_profile = true` in refii.toml).
				return Ok(Refii.Core.Engine_GpuPasses.Report());
			}

			case "gcframes":
			{
				// One row per frame from the GC frame ring (Engine_GcFrames): what the main thread and
				// every thread allocated, which frames held a collection and what it paused. Ask once
				// with no `since` for the newest frame, walk, then ask again with that frame as
				// `since`: the window's rows come back without polling during it.
				long since = root.TryGetProperty("since", out JsonElement sinceValue) &&
					sinceValue.TryGetInt64(out long after) ? after : long.MaxValue;
				bool withRows = root.TryGetProperty("rows", out JsonElement rowsValue) &&
					rowsValue.ValueKind == JsonValueKind.True;
				var reply = new Dictionary<string, object?>
				{
					["frame"] = Refii.Core.Engine_GcFrames.LatestFrame,
					["workers"] = Refii.Core.Engine_GcFrames.Workers(),
				};

				if (since != long.MaxValue)
				{
					List<Refii.Core.Engine_GcFrames.Row> rows = Refii.Core.Engine_GcFrames.RowsSince(since);
					reply["summary"] = Refii.Core.Engine_GcFrames.Summarise(rows);
					var collections = new List<object?>();
					foreach (Refii.Core.Engine_GcFrames.Collection c in Refii.Core.Engine_GcFrames.CollectionsSince(since))
					{
						collections.Add(Refii.Core.Engine_GcFrames.Describe(c));
					}

					reply["collections"] = collections;
					if (withRows)
					{
						// Columns rather than objects: a 40 s walk is 800 rows. All double, the array
						// type the other replies already serialize.
						var frames = new double[rows.Count];
						var ms = new double[rows.Count];
						var mainKB = new double[rows.Count];
						var totalKB = new double[rows.Count];
						var gens = new double[rows.Count];
						var pauseMs = new double[rows.Count];
						for (int i = 0; i < rows.Count; ++i)
						{
							Refii.Core.Engine_GcFrames.Row r = rows[i];
							frames[i] = r.Frame;
							ms[i] = System.Math.Round(r.FrameMs, 2);
							mainKB[i] = System.Math.Round(r.MainBytes / 1024.0, 1);
							totalKB[i] = System.Math.Round(r.TotalBytes / 1024.0, 1);
							gens[i] = r.Gen2 > 0 ? 2 : r.Gen1 > 0 ? 1 : r.Gen0 > 0 ? 0 : -1;
							pauseMs[i] = System.Math.Round(r.PauseMs, 2);
						}

						reply["rows"] = new Dictionary<string, object?>
						{
							["frame"] = frames,
							["ms"] = ms,
							["mainKB"] = mainKB,
							["totalKB"] = totalKB,
							["gen"] = gens,
							["pauseMs"] = pauseMs,
						};
					}
				}

				return Ok(reply);
			}

			case "framephases":
			{
				// Read CPU phases independently: an unavailable number elsewhere in the larger
				// metrics reply must not hide the main-thread evidence needed on Android.
				return Ok(Refii.Core.Engine_FramePhases.Report());
			}

			case "capture":
			{
				// RenderDoc: `{"op":"capture"}` captures the next frame; `{"op":"capture",
				// "list":true}` only lists what has been written. The capture finishes at the end
				// of the frame after the trigger, so a caller polls `list` until `captures` grows
				// and `capturing` is false.
				var reply = new Dictionary<string, object?>
				{
					["armed"] = Refii.Core.Engine_RenderDoc.Armed,
					["version"] = Refii.Core.Engine_RenderDoc.Version,
					["captureDir"] = Refii.Core.Engine_RenderDoc.CaptureDirectory,
					["installRoot"] = Refii.Core.Engine_RenderDoc.InstallRoot,
				};

				if (!Refii.Core.Engine_RenderDoc.Armed)
				{
					reply["note"] = "RenderDoc is not armed for this run: set renderdoc = true in " +
						Refii.Core.Engine_Title.Active.ConfigFileName + " (and renderdoc_path if the install is not on PATH) and relaunch";
					return Ok(reply);
				}

				bool listOnly = root.TryGetProperty("list", out JsonElement listValue) &&
					listValue.ValueKind == JsonValueKind.True;
				if (!listOnly)
				{
					reply["triggered"] = Refii.Core.Engine_RenderDoc.TriggerCapture();
				}

				reply["capturing"] = Refii.Core.Engine_RenderDoc.IsCapturing;
				var captures = new List<Dictionary<string, object?>>();
				foreach ((string path, ulong stamp) in Refii.Core.Engine_RenderDoc.Captures())
				{
					captures.Add(new Dictionary<string, object?> { ["path"] = path, ["timestamp"] = stamp });
				}

				reply["captures"] = captures;
				return Ok(reply);
			}

			case "metrics":
			{
				// The HOST's own cost, which the guest counters cannot see. The viewport's own
				// CPU/GPU render measurement is switched on at the first ask and stays on; the
				// visible/shadow split says whether shadow passes are the multiplier.
				SampleStatedClock();
				Viewport? viewport = GetViewport();
				double renderCpuMs = 0, renderGpuMs = 0;
				double visibleCalls = 0, shadowCalls = 0, visiblePrims = 0, shadowPrims = 0, visibleObjects = 0, shadowObjects = 0;
				if (viewport is not null)
				{
					// The render thread's published sample (Engine_RenderStats): a server getter
					// here would block this thread on the whole render queue. The first ask of a
					// viewport answers zeros; the sample lands a frame later.
					Refii.Core.Engine_RenderStats.Sample render = Refii.Core.Engine_RenderStats.Of(viewport);
					renderCpuMs = render.CpuMs;
					renderGpuMs = render.GpuMs;
					visibleCalls = render.VisibleCalls;
					shadowCalls = render.ShadowCalls;
					visiblePrims = render.VisiblePrims;
					shadowPrims = render.ShadowPrims;
					visibleObjects = render.VisibleObjects;
					shadowObjects = render.ShadowObjects;
				}

				// WHAT ELSE RUNS ON THE MAIN THREAD: node classes with process, physics process or
				// INTERNAL process enabled — Skeleton3D, AnimationPlayer and particles do their
				// per-frame work as internal process, which no callback of ours can time.
				ulong censusNowMs = Time.GetTicksMsec();
				if (_cachedProcessingCensus is null || _cachedSubViewports is null || censusNowMs >= _cachedProcessingCensusUntilMs)
				{
					var freshCensus = new Dictionary<string, int>();
					var freshSubViewports = new List<SubViewport>();
					foreach (Node found in GetTree().Root.FindChildren("*", "", true, false))
					{
						if (found is SubViewport sv)
						{
							freshSubViewports.Add(sv);
						}

						string kind = found.IsProcessingInternal() ? "internal:" : found.IsProcessing() ? "process:" : found.IsPhysicsProcessing() ? "physics:" : string.Empty;
						if (kind.Length == 0)
						{
							continue;
						}

						string key = kind + found.GetType().Name;
						freshCensus[key] = freshCensus.TryGetValue(key, out int have) ? have + 1 : 1;
					}
					_cachedProcessingCensus = freshCensus;
					_cachedSubViewports = freshSubViewports;
					_cachedProcessingCensusUntilMs = censusNowMs + 2000;
				}
				Dictionary<string, int> census = _cachedProcessingCensus;

				// EVERY viewport, because the process total is far more than the main one draws.
				var viewports = new List<object?>();
				foreach (SubViewport sub in _cachedSubViewports)
				{
					if (!GodotObject.IsInstanceValid(sub) || !sub.IsInsideTree())
					{
						continue;
					}

					Refii.Core.Engine_RenderStats.Sample subRender = Refii.Core.Engine_RenderStats.Of(sub);
					viewports.Add(new Dictionary<string, object?>
					{
						["path"] = sub.GetPath().ToString(),
						["size"] = $"{sub.Size.X}x{sub.Size.Y}",
						["update"] = sub.RenderTargetUpdateMode.ToString(),
						["own3d"] = sub.OwnWorld3D,
						["cpuMs"] = subRender.CpuMs,
						["gpuMs"] = subRender.GpuMs,
						["visibleCalls"] = subRender.VisibleCalls,
						["visiblePrims"] = subRender.VisiblePrims,
						["shadowCalls"] = subRender.ShadowCalls,
						["shadowPrims"] = subRender.ShadowPrims,
					});
				}

				var lights = new List<Light3D>();
				Refii.Lighting.Engine_LevelLights.SnapshotLights(lights);
				int visibleLights = 0;
				int shadowLights = 0;
				for (int i = 0; i < lights.Count; i++)
				{
					Light3D light = lights[i];
					if (light.Visible)
					{
						++visibleLights;
					}
					if (light.ShadowEnabled)
					{
						++shadowLights;
					}
				}
				Refii.Host.HostBridge.UnpackTimeBaseWatchdog(
					_timeBase?.Watchdog ?? 0UL,
					out ulong timeBaseWatchdogLapses,
					out ulong timeBasePendingSteps,
					out bool timeBaseStepInFlight);

				return Ok(new Dictionary<string, object?>
				{
					// The level the numbers below belong to, as the guest states it.
					["level"] = GameWhereabouts.Current is { } where
						? $"{where.DisplayName} ({where.LevelKey})"
						: "none",

					// The last load, from leaving the front end: marks (s), frames split into our
					// process time and the engine's (sync/draw), each streamed kind's items and
					// time, and the server syncs our code made meanwhile; `atRelease` holds the
					// same totals at the hold's release (Engine_LoadTimeline).
					["load"] = Refii.Core.Engine_LoadTimeline.Report(),
					// Every value-returning RenderingServer call our code made since start, by
					// site: count and wait, all threads and main (Engine_ServerSyncs).
					["serverSyncs"] = Refii.Core.Engine_ServerSyncs.Report(),
					// ShaderMaterial copies made without the server, and Godot duplicates taken
					// instead (Engine_MaterialCopy; the latter are MaterialDuplicate above), with
					// each fallback's reason, caller (file.member) and the uniform that decided it.
					["materialCopies"] = Refii.Models.Engine_MaterialCopy.Report(),

					// Paths that render a surface white. Run totals; nonzero means the path fired.
					["whitePaths"] = new Dictionary<string, object?>
					{
						["texDecodeFailures"] = Refii.Textures.Engine_TexLibrary.FailedDecodes,
						["materialsMissingAlbedo"] = Refii.Models.Engine_MdlMaterial.MaterialsMissingAlbedo,
						["bakeVerticesWithoutSource"] = Refii.Lighting.Engine_LevelBakedLighting.VertexBakeUnsourced,
					},
					// Placements whose stated distances were unusable and kept the screen-size cull.
					["propRanges"] = new Dictionary<string, object?>
					{
						["unstated"] = Refii.Level.Engine_PropDrawRange.Unstated,
						["treeShadowReach"] = Refii.Level.Engine_PropDrawRange.TreeShadowStated ? "stated" : "full",
					},
					// A readback is a GPU stall on the render thread; this should stay at zero.
					["surfaceArrays"] = new Dictionary<string, object?>
					{
						["gpuReadbacks"] = Refii.Models.Engine_MdlSurfaceArrays.Readbacks,
						["recordedMB"] = System.Math.Round(Refii.Models.Engine_MdlSurfaceArrays.RecordedBytes / 1048576.0, 1),
					},
					["phases"] = Refii.Core.Engine_FramePhases.Report(),
					["processing"] = census,
					["feedFramesSkipped"] = GameEntities.FeedFramesSkipped,
					["fxFrozen"] = Refii.Fx.FableFx.FrozenThisFrame,
					["poses"] = new Dictionary<string, object?>
					{
						["heldLocal"] = Refii.Entities.Engine_EntitySkeleton.LocalPosesHeld,
						["stuckLocalRigs"] = Refii.Entities.Engine_EntitySkeleton.LocalStuckRigs,
						["mixedHeld"] = Refii.Entities.Engine_EntitySkeleton.MixedPosesHeld,
						["flagLocalDataModel"] = Refii.Entities.Engine_EntitySkeleton.FlagLocalDataModel,
						["jumps"] = Refii.Entities.Engine_EntitySkeleton.PoseJumps,
						["changed"] = Refii.Entities.Engine_EntitySkeleton.PoseChanges,
						["applied"] = Refii.Entities.Engine_EntitySkeleton.PoseApplies,
						["implausible"] = Refii.Entities.Engine_EntitySkeleton.ImplausiblePoses,
						["torn"] = Refii.Entities.Engine_EntitySkeleton.TornPoses,
						["countMismatch"] = Refii.Entities.Engine_EntitySkeleton.CountMismatch,
						["neverPosed"] = Refii.Entities.Engine_EntitySkeleton.NeverPosed,
						["mostActive"] = GameEntities.Current?.MostActiveRigs(),
						["highlighted"] = Refii.Entities.Engine_EntityHighlight.HighlightedThisFrame,
						["highlightPassChanges"] = Refii.Entities.Engine_EntityHighlight.PassChanges,
						["highlightRebinds"] = Refii.Entities.Engine_EntityHighlight.Rebinds,

						// Three separate failure causes: the guest states nothing (words stay 000000FF), the
						// layer never resolved a render-device texture (`layerUsable` false, so the post chain has
						// nothing to blur), or the width never arrived (`widthTexels` 0: the Peek of
						// dword_83318558 came back empty).
						["highlightLayerUsable"] = Refii.Entities.Engine_EntityHighlightLayer.Current?.Usable,
						["highlightLayerPresent"] = Refii.Entities.Engine_EntityHighlightLayer.Present,
						["highlightLayerSize"] =
							Refii.Entities.Engine_EntityHighlightLayer.Current is { } hl
								? $"{hl.Size.X}x{hl.Size.Y}"
								: null,
						["highlightWidthTexels"] = Refii.Entities.Engine_EntityHighlightLayer.WidthTexels,
						["highlightWordsSeen"] = string.Join(",",
							System.Linq.Enumerable.Select(
								Refii.Entities.Engine_EntityHighlight.SeenWords, w => w.ToString("X8"))),
						["attachmentsPlaced"] = Refii.Entities.Engine_EntityAttachments.Placed,
						["attachmentsUnresolved"] = Refii.Entities.Engine_EntityAttachments.Unresolved,
						["attachmentsOnStated"] = GameEntities.AttachedOnStated,
						["attachmentsResolves"] = Refii.Entities.Engine_EntityAttachments.Resolves,
						["clipDrivenFrames"] = Refii.Animations.Engine_ClipAnimator.ClipDrivenFrames,
						["runnerFlips"] = Refii.Animations.Engine_ClipAnimator.RunnerFlips,
						["shareSteps"] = Refii.Animations.Engine_ClipAnimator.ShareSteps,
						["largestShareStep"] = Refii.Animations.Engine_ClipAnimator.LargestShareStep,
						// Why a rig is not clip-driven, by cause. `noBit`/`unresolved` climbing means this walk
						// misses controllers the guest has; `empty` climbing means the guest has nothing to play.
						["animNoComponentBit"] = Refii.Host.HostBridge.AnimWalkStats()?.NoBit,
						["animComponentUnresolved"] = Refii.Host.HostBridge.AnimWalkStats()?.Unresolved,
						["animControllerFound"] = Refii.Host.HostBridge.AnimWalkStats()?.Found,
						["animLinked"] = Refii.Host.HostBridge.AnimWalkStats()?.Linked,
						["animControllerEmpty"] = Refii.Host.HostBridge.AnimWalkStats()?.Empty,
						["heldNoPrimary"] = Refii.Animations.Engine_ClipAnimator.HeldNoPrimaryFrames,
						["fallbackUnknownClip"] = Refii.Animations.Engine_ClipAnimator.FallbackUnknownClip,
						["fallbackProcedural"] = Refii.Animations.Engine_ClipAnimator.FallbackProcedural,
						["fallbackRagdoll"] = Refii.Animations.Engine_ClipAnimator.FallbackRagdoll,
						// Where the pose blend's alpha lands. All at zero or one means rigs are stepping between
						// poses; a healthy blend is overwhelmingly `alphaBetween`.
						["alphaAtZero"] = Refii.Entities.Engine_EntitySkeleton.AlphaAtZero,
						["alphaBetween"] = Refii.Entities.Engine_EntitySkeleton.AlphaBetween,
						["alphaAtOne"] = Refii.Entities.Engine_EntitySkeleton.AlphaAtOne,
						["blendedPoses"] = Refii.Entities.Engine_EntitySkeleton.BlendedPoses,
						["heldPoses"] = Refii.Entities.Engine_EntitySkeleton.HeldPoses,
						["fallbackNoLeaves"] = Refii.Animations.Engine_ClipAnimator.FallbackNoLeaves,
					},
					["shadowReach"] = new Dictionary<string, object?>
					{
						["suppressed"] = Refii.Lighting.Engine_ShadowReach.Suppressed,
						["considered"] = Refii.Lighting.Engine_ShadowReach.Considered,
					},
					["skippedBoneWrites"] = Refii.Animations.Engine_ClipAnimator.SkippedBoneWrites,
					["boneWrites"] = Refii.Animations.Engine_ClipAnimator.BoneWrites,
					["skeletonsWritten"] = Refii.Animations.Engine_ClipAnimator.SkeletonsWritten,
					["flickerUpdates"] = Refii.Lighting.Engine_LightFlicker.Updates,
					// Under any vsync mode (mailbox included) the frame rate is the panel's. `vsync` is the
					// mode actually in force: the driver falls back to plain vsync where it has no mailbox.
					["vsync"] = DisplayServer.WindowGetVsyncMode((int)DisplayServer.MainWindowId).ToString(),
					["maxFps"] = Engine.MaxFps,
					["refreshHz"] = DisplayServer.ScreenGetRefreshRate(
						DisplayServer.WindowGetCurrentScreen((int)DisplayServer.MainWindowId)),
					["frameSetupCpuMs"] = RenderingServer.GetFrameSetupTimeCpu(),
					// NaN on the first ask after a restart; JSON has no spelling for it.
					["renderThreadBusy"] = Refii.Core.Engine_RenderStats.RenderThreadBusy() is var busy &&
						double.IsFinite(busy) ? busy : null,
					["viewports"] = viewports,
					["renderCpuMs"] = renderCpuMs,
					["renderGpuMs"] = renderGpuMs,
					["visible"] = new Dictionary<string, object?> { ["drawCalls"] = visibleCalls, ["primitives"] = visiblePrims, ["objects"] = visibleObjects },
					["shadow"] = new Dictionary<string, object?> { ["drawCalls"] = shadowCalls, ["primitives"] = shadowPrims, ["objects"] = shadowObjects },
					["placedLights"] = lights.Count,
					["visibleLights"] = visibleLights,
					["shadowLights"] = shadowLights,
					// Pipelines compiled since launch. A specialization compile means a surface drew with the
					// ubershader for the frames it took; a draw-time compile stalled the frame.
					["pipelines"] = new Dictionary<string, object?>
					{
						["canvas"] = Performance.GetMonitor(Performance.Monitor.PipelineCompilationsCanvas),
						["mesh"] = Performance.GetMonitor(Performance.Monitor.PipelineCompilationsMesh),
						["surface"] = Performance.GetMonitor(Performance.Monitor.PipelineCompilationsSurface),
						["draw"] = Performance.GetMonitor(Performance.Monitor.PipelineCompilationsDraw),
						["specialization"] = Performance.GetMonitor(Performance.Monitor.PipelineCompilationsSpecialization),
					},
					["mdlLods"] = new Dictionary<string, object?>
					{
						["surfacesWithLods"] = Refii.Models.Engine_MdlMesh.SurfacesWithLods,
						["terrainSurfacesWithLods"] = Refii.Level.Engine_LevelMesh.SurfacesWithLods,
						["surfacesWithoutLods"] = Refii.Models.Engine_MdlMesh.SurfacesWithoutLods,
						["surfacesWithGeneratedLods"] = Refii.Models.Engine_MdlAutoLod.Generated,
						["levelsAttached"] = Refii.Models.Engine_MdlMesh.LodLevelsAttached,
						["levelsDropped"] = Refii.Models.Engine_MdlMesh.LodLevelsDropped,
					},
					["meshCompression"] = Refii.Models.Engine_MeshCompression.Stats(),
					["displacement"] = Refii.Fx.Engine_DisplacementGate.Describe((GameEntities.Current?.GetViewport() ?? GetViewport())?.GetCamera3D()),
					["fps"] = Performance.GetMonitor(Performance.Monitor.TimeFps),
					// The frames that froze, each with the phases in it. Per-phase peaks decay independently,
					// so two peaking in one report can be seconds apart; this is one frame, whole.
					["hitches"] = Hitches(),
					// The nested-bank cache: what it holds, and whether it is thrashing.
					// `evictions` near zero with a full `residentMB` means the budget can come
					// down and the heap with it; evictions climbing means it is already too
					// small and lowering it would trade heap for allocation rate.
					["bankCache"] = new Dictionary<string, object?>
					{
						["residentMB"] =
							System.Math.Round(Refii.Bnk.BnkFileSystem.NestedResidentBytes / 1048576.0, 1),
						["loads"] = Refii.Bnk.BnkFileSystem.NestedLoads,
						["evictions"] = Refii.Bnk.BnkFileSystem.NestedEvictions,
					},
					// What we wrote into the scene, by source: every transform / bounds write is a
					// Godot instance update, each of which dirties the paired lights' shadows and may
					// re-pair. `perFrame` is a decaying average; `lastFrame` the frame just closed.
					["instanceUpdates"] = Refii.Core.Engine_InstanceUpdates.Report(),
					// The shadow proxies' own skeletons: how many stand, and how often they are
					// mirrored on guest frames versus every frame (the principals).
					["shadowSkeletons"] = Refii.Entities.Engine_ShadowSkeletons.Report(),
					["gc"] = GcReport(),
					["tickClock"] = new Dictionary<string, object?>
					{
						// World playback rate. The draw point is `(now - origin)/period - latency`, so drift in
						// either term plays the world fast or slow. 1.000 is correct; `worst` is the largest
						// single-frame excursion since it was last reset.
						["playbackRate"] = FiniteOrNull(Refii.Core.Engine_TickClock.PlaybackRate),
						// How far behind the newest stated tick the world is drawn: negative is healthy (near
						// minus the draw latency), positive is starvation.
						["playheadVsNewest"] = FiniteOrNull(Refii.Core.Engine_TickClock.PlayheadVsNewest),
						// The draw points: body and camera at `playhead`, rigs at `posePlayhead`. `statedStep` is
						// the guest's own HF step phase: which half-tick the newest pose represents.
						["playhead"] = FiniteOrNull(Refii.Core.Engine_TickClock.Playhead),
						["pairAlpha"] = FiniteOrNull(Refii.Core.Engine_TickClock.PairAlpha),
						// Drawn passes; should climb at the frame rate (ApplyDrawn runs every frame).
						["drawnFrames"] = Refii.Entities.Engine_DrawnFrame.Frames,
						["drawnAlpha"] = FiniteOrNull(Refii.Entities.Engine_DrawnFrame.Alpha),
						["drawnPeriodTicks"] = FiniteOrNull(Refii.Entities.Engine_DrawnFrame.Playhead.PeriodRatio),
						["pairAlphaAnchored"] = FiniteOrNull(Refii.Core.Engine_TickClock.PairAlphaAnchored),
						["hostPhase"] = Refii.Core.Engine_TickClock.HostPhase,
						["useHostPhase"] = Refii.Core.Engine_TickClock.UseHostPhase,
						["pairExtrapolated"] = Refii.Core.Engine_TickClock.PairExtrapolatedFrames,
						["pairHeld"] = Refii.Core.Engine_TickClock.PairHeldFrames,
						["pairFloored"] = Refii.Core.Engine_TickClock.Pair.Floored,
						["pairWorstEarly"] = FiniteOrNull(Refii.Core.Engine_TickClock.Pair.WorstEarly),
						["swapIntervals"] = string.Join(",", Refii.Entities.Engine_DrawnFrame.SwapIntervals),
						["pairPeriodTicks"] = FiniteOrNull(Refii.Core.Engine_TickClock.PairPeriodTicks),

						["guestGameTick"] = Refii.Core.Engine_TickClock.GuestGameTick,
						["statedStep"] = _statedClock is { } sc
							? Refii.Core.Engine_TickClock.StatedStepPhase(sc.Seconds) : -1,
						["statedTicks"] = _statedClock is { } st
							? Refii.Core.Engine_TickClock.StatedTicks(st.Seconds) : (double?)null,
						["clockFit"] = Refii.Core.Engine_TickClock.Disciplined,
						["clockHost"] = Refii.Core.Engine_TickClock.HostOwnsClock,
						["clockHostLive"] = Refii.Core.Engine_TickClock.HostClockLive,
						// Ties the host's granted-step count (from zero) to the guest's counter, which resets on
						// world teardown. Not settling means the playhead is in the wrong units.
						["clockHostOffset"] = Refii.Core.Engine_TickClock.HostTickOffset,
						// A snap teleports the playhead: past `HostOffsetSnapTicks` the alignment adopts the raw
						// difference outright. Right for a world reset or save load; climbing during play is
						// jitter. (`clockRestarts` counts the guest's counter going backwards, not this.)
						// The sample stamp against the guest's true game tick: both non-zero means the stamp
						// counter is not a tick count and what is drawn is being re-timed by the guest's own gate.
						["stampLostTicks"] = Refii.Core.Engine_TickClock.StampLostTicks,
						["stampAheadTicks"] = Refii.Core.Engine_TickClock.StampAheadTicks,
						["clockOffsetSnaps"] = Refii.Core.Engine_TickClock.HostOffsetSnaps,
						["clockOffsetSnapWorst"] = Refii.Core.Engine_TickClock.HostOffsetSnapWorst,
						// Lead should hover under 1 with `withheld` flicking true at the ceiling.
						// Climbing with nothing withheld means the closed loop is not closing.
						["hostGrantLead"] = Refii.Core.Engine_TickClock.HostGrantLead,
						["hostGrantWithheld"] = Refii.Core.Engine_TickClock.HostGrantWithheld,
						["clockStated"] = Refii.Core.Engine_TickClock.UseStatedClock,
						// `pacedCapped` counts reads held back: ticks the guest would otherwise have discarded.
						// `timeBaseWatchdog` counts lapses where no grant arrived and time resumed on its own; it
						// should stay flat while the game is stepping.
						["timeBase"] = _timeBase?.Mode.ToString(),
						["timeBaseGranted"] = (_timeBase?.Granted ?? 0UL) & 0xFFFFFFFFUL,
						// Share of guest clock reads that took the time-base lock, in parts per thousand. Every
						// `mftb` the guest executes comes through there and its loop spins on it; near zero means
						// the lock-free fast path is carrying it.
						["timeBaseLockedPerMille"] = (_timeBase?.Granted ?? 0UL) >> 32,
						// Packed pairs: the low half is the paced-mode counter, the high half the
						// driven-mode one. `timeBaseDropped` rising means the guest cannot
						// consume the rate it is granted — a performance problem, not a clock
						// one. `timeBasePending` not draining means the same thing earlier.
						["timeBaseCapped"] = (_timeBase?.Capped ?? 0UL) & 0xFFFFFFFFUL,
						["timeBaseDropped"] = (_timeBase?.Capped ?? 0UL) >> 32,
						["timeBaseWatchdog"] = timeBaseWatchdogLapses,
						["timeBasePending"] = timeBasePendingSteps,
						["timeBaseStepInFlight"] = timeBaseStepInFlight,
						["clockStatedLive"] = Refii.Core.Engine_TickClock.StatedLive,
						// The guest's own clock, `game+0x110`, stored at 0x82276F18. `statedHz` is its measured
						// advance: 15 while the guest keeps up, lower under load, because the loop advances one
						// step and re-bases (0x82276FA4) rather than catching up.
						["simStepsSeen"] = SimStepsSeen,
						["simRebasedSteps"] = SimRebasedSteps,
						["simSkippedSteps"] = SimSkippedSteps,
						["simRebaseWorstSteps"] = SimRebaseWorstSteps,
						["statedSeconds"] = _statedClock?.Seconds,
						["statedTick"] = _statedClock?.Tick,
						["statedHz"] = _statedHz,
						["periodUsec"] = Refii.Core.Engine_TickClock.PeriodUsec,
						["fittedHz"] = 1e6 / System.Math.Max(Refii.Core.Engine_TickClock.PeriodUsec, 1.0),
						["playbackRateWorst"] = Refii.Core.Engine_TickClock.PlaybackRateWorst,
						["drawLatencyTicks"] = Refii.Core.Engine_TickClock.DrawLatencyTicks,
						["frameTicks"] = Refii.Core.Engine_TickClock.FrameTicks,
						["slackTicks"] = Refii.Core.Engine_TickClock.SlackMarginTicks,
						["sampled"] = Refii.Core.Engine_TickClock.Sampled,
						["pin"] = Refii.Core.Engine_TickClock.Pin,
						["starved"] = Refii.Core.Engine_TickClock.Starved,
						["samples"] = Refii.Core.Engine_TickClock.Samples,
						["restarts"] = Refii.Core.Engine_TickClock.Restarts,
						["frozenDrawTicks"] = Refii.Entities.Engine_DrawnFrame.FrozenDrawTicks,
						["completedTick"] = Refii.Core.Engine_TickClock.CompletedGameTick,
					},
					["guestFrame"] = new Dictionary<string, object?>
					{
						["frame"] = Refii.Core.Engine_GuestFrame.Frame,
						["unchangedHostFrames"] = Refii.Core.Engine_GuestFrame.Unchanged,
					},
					["entityWalk"] = new Dictionary<string, object?>
					{
						["unchangedSkipped"] = GameEntities.UnchangedSkipped,
						["farRigPoseHz"] = GameEntities.FarRigPoseHz,
						["farRigsWritten"] = GameEntities.FarRigsWritten,
						["farRigsHeld"] = GameEntities.FarRigsHeld,
						["entities"] = GameEntities.LastWalkEntities,
						["posed"] = GameEntities.LastWalkPosed,
						["posedWritten"] = GameEntities.LastWalkPosedWritten,
						["pastPrologue"] = GameEntities.LastWalkPastPrologue,
						["rowsCharacter"] = GameEntities.TimedRowCounts[0],
						["rowsRigProp"] = GameEntities.TimedRowCounts[1],
						["rowsChanged"] = GameEntities.TimedRowCounts[2],
						["rowsStill"] = GameEntities.TimedRowCounts[3],
						["rowsStillDue"] = GameEntities.TimedStillRows[0],
						["rowsStillNodeless"] = GameEntities.TimedStillRows[1],
						["rowsStillBuilding"] = GameEntities.TimedStillRows[2],
						["rowsStillOther"] = GameEntities.TimedStillRows[3],
						["movers"] = GameEntities.LastWalkMovers,
						["rigs"] = GameEntities.LastWalkRigs,
						["nodes"] = GameEntities.LastWalkNodes,
						["attached"] = GameEntities.LastWalkAttached,
						["creationsDeferred"] = GameEntities.CreationsDeferred,
						["lastDeltaCount"] = GameEntities.LastDeltaCount,
						["activeDynamicCount"] = GameEntities.ActiveDynamicCount,
						["deltaResyncCount"] = GameEntities.DeltaResyncCount,
						// `torn`: walks during which the guest advanced a tick, so some entities are one tick
						// ahead of the stamp. `blended`/`liveOnly`: entities drawn from a stated pair versus taken
						// live. Live-only is correct for physics-owned bodies (the guest clears `obj+0xC9` for
						// those); live-only for everything means the pair is not arriving.
						["blended"] = Refii.Game.GameEntities.BlendedEntities,
						["liveOnly"] = Refii.Game.GameEntities.LiveOnlyEntities,
						// `cameraBlended` near zero with `cameraLive` climbing means the camera is not blending
						// and is stepping at the guest's rate.
						["cameraBlended"] = Refii.Game.GameWorld.BlendedCameras,
						// Frames the camera was drawn from its timeline alone because the guest's step was
						// not complete at frame start (its sample is not a statement until it is).
						["cameraCarried"] = Refii.Game.GameWorld.CarriedCameras,
						["cameraLive"] = Refii.Game.GameWorld.LiveOnlyCameras,
						["cameraNonFinite"] = Refii.Game.GameWorld.NonFiniteCameras,
						// The mouse's turn posted and not yet taken by a camera update, drawn ahead of the
						// guest's camera (degrees right; up, bounded, for the ranged aim only); how that
						// camera turns (0 none, 1 orbit, 2 in place, 3 the ranged aim with its reticule) and
						// its pivot (orbit: focus metres in x; aim: the head along level forward, right, up);
						// everything it has turned and pitched for the mouse (degrees, run totals); the aim
						// turned with the view (0 when none); reads that straddled a camera update (run
						// total); whether the mouse is the look device (its camera keeps its heading); and
						// the target switches it flicked a lock to (run total).
						["mouseLookOutstanding"] = Refii.Game.GameWorld.MouseLookOutstanding,
						["mouseLookOutstandingPitch"] = Refii.Game.GameWorld.MouseLookOutstandingPitch,
						["mouseLookMode"] = Refii.Game.GameWorld.MouseLookMode,
						["mouseLookPivot"] = new[]
						{
							Refii.Game.GameWorld.MouseLookPivot.X,
							Refii.Game.GameWorld.MouseLookPivot.Y,
							Refii.Game.GameWorld.MouseLookPivot.Z,
						},
						["mouseLookAbsorbed"] = Refii.Game.GameWorld.MouseLookAbsorbed,
						["mouseLookAbsorbedPitch"] = Refii.Game.GameWorld.MouseLookAbsorbedPitch,
						["mouseLookAim"] = $"0x{Refii.Game.GameWorld.MouseLookAim:X8}",
						["hostAimActive"] = Refii.Game.GameWorld.HostAimActive,
						["hostAimObject"] = $"0x{Refii.Game.GameWorld.HostAimObject:X8}",
						["mouseLookTorn"] = Refii.Game.GameWorld.MouseLookTornReads,
						["mouseLookDevice"] = Refii.Ui.Engine_UiInputMode.KeyboardMouse,
						["mouseLookFlicks"] = Refii.Game.GameWorld.MouseLookFlicks,
						["lastDeltaMs"] = GameEntities.LastDeltaMs,
					},
					["frameMs"] = Performance.GetMonitor(Performance.Monitor.TimeProcess) * 1000.0,
					["physicsMs"] =
						Performance.GetMonitor(Performance.Monitor.TimePhysicsProcess) * 1000.0,
					["drawCalls"] =
						Performance.GetMonitor(Performance.Monitor.RenderTotalDrawCallsInFrame),
					["primitives"] =
						Performance.GetMonitor(Performance.Monitor.RenderTotalPrimitivesInFrame),
					["videoMemMB"] =
						Performance.GetMonitor(Performance.Monitor.RenderVideoMemUsed) / 1048576.0,
					["textureMemMB"] =
						Performance.GetMonitor(Performance.Monitor.RenderTextureMemUsed) / 1048576.0,
					["bufferMemMB"] =
						Performance.GetMonitor(Performance.Monitor.RenderBufferMemUsed) / 1048576.0,
					["nodes"] = Performance.GetMonitor(Performance.Monitor.ObjectNodeCount),
					["staticMemMB"] =
						Performance.GetMonitor(Performance.Monitor.MemoryStatic) / 1048576.0,
				});
			}

			default:
				return null;
		}
	}

	private static double? FiniteOrNull(double value) => double.IsFinite(value) ? value : null;
}
