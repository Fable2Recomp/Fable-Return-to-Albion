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
public partial class GameDebugServer : Node
{

	/// <summary>Host-owned profiling uniforms; retained across level reloads and reset by process startup.</summary>
	private static readonly Refii.Core.Engine_ShaderZeroWorkControls ShaderZeroWork = new();

	private static readonly Refii.Core.Engine_ShaderCostDiagnostic ShaderCostDiagnostic = new();

	/// <summary>
	/// Whether the debug channel should listen for connections. On mobile OSes the environment
	/// variable alone never opens the socket — <c>debug_channel = true</c> in the private runtime
	/// TOML is required.
	/// </summary>
	public static bool IsWanted(bool isMobileOs, string? envPort, bool configWants) =>
		(!isMobileOs && !string.IsNullOrEmpty(envPort)) || configWants;

	/// <summary>
	/// `REFII_DEBUG_PORT=1` (or a port number) turns the channel on; so does `debug_channel =
	/// true` in the package config, which is how a launch from the launcher gets one.
	/// </summary>
	public static bool Wanted => IsWanted(
		Refii.Core.Engine_Platform.IsMobileOs,
		System.Environment.GetEnvironmentVariable("REFII_DEBUG_PORT"),
		ConfigWants());

	private Dictionary<string, int>? _cachedProcessingCensus;

	private List<SubViewport>? _cachedSubViewports;

	private ulong _cachedProcessingCensusUntilMs;

	private static bool ConfigWants()
	{
		try
		{
			return Refii.Core.Engine_RefiiConfig.Read(out _).TryGetValue("debug_channel", out string? v) &&
				v.Trim().Equals("true", System.StringComparison.OrdinalIgnoreCase);
		}
		catch (System.Exception)
		{
			return false;
		}
	}

	/// <summary>
	/// The first port to try. A FIXED port was the original design and it was wrong — see
	/// <see cref="HandshakePath"/>.
	///
	/// THE VARIABLE MEANS TWO THINGS AND ONLY ONE OF THEM IS A PORT. `REFII_DEBUG_PORT=1` is
	/// how a run says "on" — and parsing that as a port number asked to bind port 1, which is
	/// privileged, so the scan walked 1..16 and gave up: `no free port in 1..16`. Anything
	/// below the unprivileged floor is a flag, not a port.
	/// </summary>
	private const int DefaultPort = 8787;

	private const int FirstUnprivilegedPort = 1024;

	private static int FirstPort =>
		int.TryParse(System.Environment.GetEnvironmentVariable("REFII_DEBUG_PORT"), out int port)
		&& port >= FirstUnprivilegedPort && port < 65536
			? port
			: DefaultPort;

	/// <summary>
	/// Where this process publishes {pid, port, boot} so a client can find THIS game and no
	/// other.
	///
	/// A FIXED PORT PLUS A RESTARTING GAME IS A STALENESS BUG WAITING TO HAPPEN, and this
	/// project has already paid for that class of mistake twice: months-old logs read as "the
	/// guest logged nothing", and — this session — a `pkill` whose pattern matched its own
	/// command line, leaving a game running for twenty minutes while I believed it dead. On a
	/// fixed port that zombie keeps the socket, the NEW game fails to bind and silently has no
	/// channel, and every question I ask is answered by the corpse. Screenshots of a dead run,
	/// button presses into a dead run, and a completely coherent wrong conclusion.
	///
	/// So the port is not fixed and not assumed: each process takes the first free one, writes
	/// its identity here, and removes the file on the way out. A client reads the file, checks
	/// the pid is alive, and compares the boot id it saw last — so "the game restarted under
	/// you" is a thing it can SAY rather than something it cannot notice.
	/// </summary>
	public static string ResolveHandshakePath(
		bool isMobileOs, string? envHandshake, string appRootPath, string userProfile) =>
		!isMobileOs && !string.IsNullOrEmpty(envHandshake)
			? envHandshake
			: isMobileOs
				? System.IO.Path.Combine(appRootPath, "debug", "refii-debug.json")
				: System.IO.Path.Combine(userProfile, ".cache", "refii-scratch", "refii-debug.json");

	public static string HandshakePath => ResolveHandshakePath(
		Refii.Core.Engine_Platform.IsMobileOs,
		System.Environment.GetEnvironmentVariable("REFII_DEBUG_HANDSHAKE"),
		Refii.Core.Engine_AppRoot.Path,
		System.Environment.GetFolderPath(System.Environment.SpecialFolder.UserProfile));

	/// <summary>Random per process: what tells one run from the next on the same port.</summary>
	private static readonly string BootId = System.Guid.NewGuid().ToString("N")[..12];

	private static readonly System.Diagnostics.Stopwatch Uptime =
		System.Diagnostics.Stopwatch.StartNew();

	private int _port;

	private TcpServer? _server;

	private readonly List<StreamPeerTcp> _clients = new();

	/// <summary>Buttons a `press` asked for, held for a few frames; OR'd in by <see cref="GameInput"/>.</summary>
	private static uint _pressed;

	private static int _pressFrames;

	/// <summary>The guest pad a `press` is aimed at — 0 unless it names one. Player two's
	/// drop-in is a START on a pad that is not player one's.</summary>
	private static int _pressPad;

	/// <summary>Stick and trigger values a `press` asked for, XInput-scaled, held like the
	/// buttons; merged by <see cref="GameInput"/> against the real devices.</summary>
	private static int _stickLX, _stickLY, _stickRX, _stickRY;

	private static uint _trigL, _trigR;

	private static int _stickFrames;

	// ---- flight recorder ----

	/// <summary>
	/// Once a second, one compact line into user://logs/refii_flight.jsonl: what the run was
	/// doing. After a freeze or a silent death the LAST LINE says where it stood, and the
	/// thread r1/lr snapshot lets the arena reader walk guest stacks with no channel — the one
	/// gap frozen-run backtraces had. Rotates once at ~2 MB; a run that lives for hours keeps
	/// its most recent history.
	/// </summary>
	private double _flightDue;

	/// <summary>The flight recorder's file, published in the handshake so a client reads THIS run's
	/// recorder and not another install's.</summary>
	private static string FlightLogPath => ProjectSettings.GlobalizePath("user://logs/refii_flight.jsonl");

	private string? _flightLogPath;

	private int _flightWritesSinceSizeCheck;

	/// <summary>Plain Godot lights spawned by `render testLights=` — see its use.</summary>
	private readonly List<OmniLight3D> _testLights = new();

	/// <summary>The positional shadow filter last set through `render`; null is the project's.</summary>
	private int? _positionalFilter;

	/// <summary>The shader debug view last set through `render`; 0 is off.</summary>
	private int _lightDebug;

	/// <summary>Installs any owned samplers before attempting the opt-in loopback listener.</summary>
	public override void _Ready()
	{
		if (!Wanted)
		{
			return;
		}

		// The first FREE port, not a fixed one. A port already in use almost always means a
		// previous instance is still alive — which is worth saying, because that instance is
		// exactly what a client would otherwise be talking to.
		_server = new TcpServer();
		int first = FirstPort;
		for (int port = first; port < first + 16; ++port)
		{
			if (_server.Listen((ushort)port, "127.0.0.1") == Error.Ok)
			{
				_port = port;
				break;
			}
		}

		if (_port == 0)
		{
			_server = null;
			GD.Print($"[debug-server] no free port in {first}..{first + 15} — no debug channel " +
				"this run (is an older instance still running?)");
			return;
		}

		if (_port != first)
		{
			GD.Print($"[debug-server] port {first} was taken — using {_port}. Something else is " +
				"holding it; if that is an older game, it is still answering questions.");
		}

		Publish();
		GD.Print($"[debug-server] listening on 127.0.0.1:{_port} (pid {OS.GetProcessId()}, " +
			$"boot {BootId}) — handshake at {HandshakePath}");
	}

	/// <summary>
	/// Writes {pid, port, boot} so a client can find THIS process — plus, once the guest is up,
	/// the arena identity (see HostBridge.GetGuestArenaInfo). The arena goes in the FILE, not
	/// only in channel replies, because its consumer is the out-of-process reader whose whole
	/// purpose is the frozen run this thread can no longer answer for.
	/// </summary>
	private void Publish()
	{
		try
		{
			var handshake = new Dictionary<string, object?>
			{
				["pid"] = OS.GetProcessId(),
				["port"] = _port,
				["boot"] = BootId,
				["started"] = _started,
				["title"] = Refii.Core.Engine_Title.Active.Folder,
				["userDir"] = OS.GetUserDataDir(),
				["logDir"] = Refii.Core.Engine_Title.Active.LogsDirectory,
				["flight"] = FlightLogPath,
			};
			if (Refii.Host.HostBridge.GetGuestArenaInfo() is { } arena)
			{
				handshake["arena"] = arena.Name;
				handshake["membase"] = arena.Membase;
				handshake["build"] = Refii.Host.HostBridge.GuestBuildName;
				_arenaPublished = true;
			}

			System.IO.Directory.CreateDirectory(System.IO.Path.GetDirectoryName(HandshakePath)!);
			System.IO.File.WriteAllText(HandshakePath, Refii.Core.Engine_Json.Serialize(handshake));
		}
		catch (System.Exception error)
		{
			GD.Print($"[debug-server] could not write {HandshakePath}: {error.Message}");
		}
	}

	/// <summary>Stable across republishes: the handshake must not look like a new run.</summary>
	private readonly string _started = System.DateTime.UtcNow.ToString("O");

	/// <summary>The arena exists only once the guest is up, which is after _Ready — so each
	/// frame until it is published, Publish() is retried from _Process.</summary>
	private bool _arenaPublished;

	public override void _ExitTree()
	{
		// The dummy controller is the channel's: it does not outlive it.
		GameDebugDummyPad.Disconnect();
		foreach (StreamPeerTcp client in _clients)
		{
			client.DisconnectFromHost();
		}

		_clients.Clear();
		_server?.Stop();
		_server = null;

		// Take the handshake with it, but ONLY if it is still ours — another game may have
		// started and published over it, and removing that one would strand a live channel.
		try
		{
			if (System.IO.File.Exists(HandshakePath) &&
				System.IO.File.ReadAllText(HandshakePath).Contains(BootId, System.StringComparison.Ordinal))
			{
				System.IO.File.Delete(HandshakePath);
			}
		}
		catch (System.Exception)
		{
			// A stale handshake is survivable: the client checks the pid is alive.
		}
	}

	/// <summary>
	/// `android_debug_idle_quit_minutes` (0, off by default): ends the game if no debug-channel
	/// request arrives for the configured number of minutes after the first request arms it.
	/// </summary>
	public const string IdleQuitMinutesKey = "android_debug_idle_quit_minutes";

	private static long _idleQuitLastHeardMs = -1;

	private static double? _idleQuitMinutes;

	/// <summary>Records debug-channel request activity for idle auto-quit tracking.</summary>
	public static void NoteDebugIdleQuitActivity() => _idleQuitLastHeardMs = (long)Time.GetTicksMsec();

	/// <summary>Whether <paramref name="minutes"/> have elapsed since the last armed request. Pure.</summary>
	public static bool IsIdleQuitDue(double minutes, long lastHeardMs, long nowMs) =>
		minutes > 0 && lastHeardMs >= 0 && nowMs - lastHeardMs >= minutes * 60_000;

	/// <summary>Ends the game process once the configured debug-channel idle timeout elapses.</summary>
	public static void TickDebugIdleQuit()
	{
		double minutes = _idleQuitMinutes ??= ReadIdleQuitMinutes();
		long now = (long)Time.GetTicksMsec();
		if (!IsIdleQuitDue(minutes, _idleQuitLastHeardMs, now))
		{
			return;
		}

		GD.Print($"[debug] no debug-channel request for {minutes:0.#} min ({IdleQuitMinutesKey}): ending the game");
		OS.Kill(OS.GetProcessId());
	}

	private static double ReadIdleQuitMinutes()
	{
		if (Refii.Core.Engine_AppRoot.IsTestHost)
		{
			return 0;
		}

		try
		{
			return System.Math.Max(0, Refii.Core.Engine_RefiiConfig.Int(
				Refii.Core.Engine_RefiiConfig.Read(out _), IdleQuitMinutesKey, 0));
		}
		catch (System.Exception)
		{
			return 0;
		}
	}

	/// <summary>rex XObject::Type, by value — the names the `objects` op renders.</summary>
	private static readonly string[] KernelObjectTypes =
	{
		"Undefined", "Enumerator", "Event", "File", "IOCompletion", "Module", "Mutant",
		"NotifyListener", "Semaphore", "Session", "Socket", "SymbolicLink", "Thread", "Timer",
	};

	/// <summary>rex cvar FlagType and Lifecycle, by value.</summary>
	private static readonly string[] CvarTypes =
	{
		"bool", "int32", "int64", "uint32", "uint64", "double", "string", "command",
	};

	private static readonly string[] CvarLifecycles = { "init-only", "hot-reload", "requires-restart" };

	/// <summary>
	/// A reply's numbers as they are: a measure with nothing to divide by yet reads as its named
	/// literal ("Infinity", "NaN") instead of failing the whole reply, as metrics did on the S10e.
	/// </summary>
	private static readonly JsonSerializerOptions ReplyOptions = new()
	{
		NumberHandling = System.Text.Json.Serialization.JsonNumberHandling.AllowNamedFloatingPointLiterals,
	};

	private void Respond(StreamPeerTcp client, string request)
	{
		string reply;
		try
		{
			Dictionary<string, object?> answered = Answer(client, request);
			if (ReferenceEquals(answered, Deferred))
			{
				return;
			}

			reply = Refii.Core.Engine_Json.Serialize(answered, ReplyOptions);
		}
		catch (System.Exception error)
		{
			// A bad request must never take the game down with it — this is a debug channel.
			reply = Refii.Core.Engine_Json.Serialize(new Dictionary<string, object?>
			{
				["ok"] = false,
				["error"] = error.Message,
			});
		}

		client.PutData(Encoding.UTF8.GetBytes(reply + "\n"));
	}

	/// <summary>The hours the last "timeofday" ask was answered with.</summary>
	private static double? _lastTimeOfDay;

	private static Dictionary<string, object?> Ok(Dictionary<string, object?> body)
	{
		body["ok"] = true;
		body["pid"] = OS.GetProcessId();
		body["boot"] = BootId;
		body["uptime"] = (int)Uptime.Elapsed.TotalSeconds;
		return body;
	}

	private static bool HostBridgeUp() => Refii.Host.HostBridge.TryGetAbiVersion() is not null;

	private (Refii.Host.HostBridge.TimeBaseMode Mode, ulong Capped, ulong Granted, ulong Watchdog)? _timeBase;

	/// <summary>Sim-clock advances observed, and how many landed off the 1/30 s grid.</summary>
	public static long SimStepsSeen;

	public static long SimRebasedSteps;

	/// <summary>World time thrown away by re-bases, in HF steps — the lurch, summed.</summary>
	public static double SimSkippedSteps;

	/// <summary>The largest single off-grid advance, in HF steps.</summary>
	public static double SimRebaseWorstSteps;

	private double _statedHz;

	private double _statedPrevSeconds;

	private uint _statedPrevTick;

	private ulong _statedPrevUsec;

	/// <summary>One request: `{"op": "...", ...}`. Unknown ops list what there is.</summary>
	private Dictionary<string, object?> Answer(StreamPeerTcp client, string request)
	{
		using JsonDocument document = JsonDocument.Parse(request);
		JsonElement root = document.RootElement;
		string op = root.TryGetProperty("op", out JsonElement opValue)
			? opValue.GetString() ?? string.Empty
			: string.Empty;

		switch (op)
		{
			case "ping":
			{
				var pong = new Dictionary<string, object?>
				{
					["guest"] = HostBridgeUp(),
					["title"] = Refii.Core.Engine_Title.Active.Folder,
					["build"] = Refii.Host.HostBridge.GuestBuildName,
				};
				if (Refii.Host.HostBridge.GetGuestArenaInfo() is { } arena)
				{
					pong["arena"] = arena.Name;
					pong["membase"] = arena.Membase;
				}

				return Ok(pong);
			}

		}

		if (TryAnswerEntitiesOp(op, root) is { } entitiesReply) return entitiesReply;
		if (TryAnswerWorldAndCullingOp(op, root) is { } worldReply) return worldReply;
		if (TryAnswerUiAndInputOp(op, client, root) is { } uiReply) return uiReply;
		if (TryAnswerMetricsOp(op, root) is { } metricsReply) return metricsReply;

				// THE TITLE'S OWN OPS: what only that game has (its co-op stack, its pub).
				if (Refii.Core.Engine_TitleGame.Active.DebugRequest(op, root) is { } titled)
				{
					return Ok(titled);
				}

				return new Dictionary<string, object?>
				{
					["ok"] = false,
					["error"] = $"unknown op '{op}'",
					["titleOps"] = Refii.Core.Engine_TitleGame.Active.DebugOps,
					["ops"] = new[]
					{
						"ping", "state", "rows", "frontend", "elements", "peek", "threads",
						"objects", "perf", "exports", "cvars", "cvar-set", "vfs", "sockets",
						"menu", "action", "call", "lua", "call-result", "poke", "heap", "heapcensus",
						"probe", "guestlog", "mark", "uirecord", "metrics", "input-record", "input-replay",
						"wait", "log", "shot", "flicker", "press", "hold", "key", "mouse", "input", "pads", "gdb", "achievements",
						"gpuprofile", "capture", "hang", "worldicons",
					},
				};
	}
}
