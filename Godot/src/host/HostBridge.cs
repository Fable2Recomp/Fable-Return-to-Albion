using Godot;
using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Text;
using Refii.Core;
using Refii.Text;
using Refii.Ui;

using static Refii.Ui.Engine_UiModel;

namespace Refii.Host;

/// <summary>
/// P/Invoke over <c>refii_hostbridge</c>, the C ABI that hosts the recompiled guest in
/// Godot's own process: Godot renders, the guest is a simulation server behind a null D3D9 device.
/// </summary>
public static partial class HostBridge
{
	internal const string Library = "refii_hostbridge";

	/// <summary>
	/// ABI this binding expects; bump together with the native `RefiiHostBridgeAbiVersion`.
	/// The check is exact and `GameSession` treats a mismatch as fatal before the guest initialises.
	/// </summary>
	public const int ExpectedAbiVersion = 290;

	/// <summary>Generation sentinel meaning "always read" / returned by C++ when unchanged.</summary>
	public const uint StatedUnchangedSentinel = 0xFFFFFFFFu;

	[DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
	private static extern uint RefiiHostGetSaveRoot(byte[] output, uint capacity);

	public static string? GetSaveRoot()
	{
		if (TryGetAbiVersion() is null || !IsGuestUp) return null;
		var buffer = new byte[32768];
		return RefiiHostGetSaveRoot(buffer, (uint)buffer.Length) != 0 ? Decode(buffer) : null;
	}

	private const int MessageCapacity = 512;

	static HostBridge() => Engine_NativeLibraries.Install();

	/// <summary>
	/// The bridge's version if it is usable, null otherwise (library missing, wrong ABI, or
	/// <see cref="MarkUnusable"/> latched). Guards use this; <see cref="TryGetRawAbiVersion"/> reports.
	/// </summary>
	public static int? TryGetAbiVersion() =>
		!Unusable &&
		TryGetRawAbiVersion() is { } version && version == ExpectedAbiVersion ? version : null;

	/// <summary>
	/// Why the bridge was given up on, or empty while it is usable. A matching ABI is not a
	/// running guest: a failed boot leaves the version answering correctly, so this latch exists.
	/// </summary>
	private static string UnusableReason { get; set; } = string.Empty;

	private static bool Unusable => UnusableReason.Length != 0;

	/// <summary>
	/// Gives up on the bridge so every accessor guarded on <see cref="TryGetAbiVersion"/> refuses at
	/// once. Called by <c>GameSession</c> on an abandoned boot; cleared by a successful <see cref="Initialize"/>.
	/// </summary>
	public static void MarkUnusable(string reason)
	{
		if (Unusable)
		{
			return;
		}

		UnusableReason = reason.Length != 0 ? reason : "the session gave up on the guest";
		GD.PrintErr($"[host] the bridge is now REFUSING every read: {UnusableReason}. " +
			"Anything that polls the guest will behave as though there is none, which is the " +
			"honest answer.");
	}

	internal static T TryNative<T>(Func<T> call, T fallback = default!)
	{
		try
		{
			return call();
		}
		catch (EntryPointNotFoundException)
		{
			return fallback;
		}
		catch (DllNotFoundException)
		{
			return fallback;
		}
	}

	internal static void TryNative(Action call)
	{
		try
		{
			call();
		}
		catch (EntryPointNotFoundException)
		{
		}
		catch (DllNotFoundException)
		{
		}
	}

	internal static T TryNative<TArg, T>(ref bool missing, TArg arg, Func<TArg, T> call, T fallback = default!)
	{
		if (missing || TryGetAbiVersion() is null)
		{
			return fallback;
		}
		try
		{
			return call(arg);
		}
		catch (EntryPointNotFoundException)
		{
			missing = true;
			return fallback;
		}
		catch (DllNotFoundException)
		{
			return fallback;
		}
	}

	/// <summary>
	/// The loaded library's ABI version whatever it is, or null when it could not be loaded.
	/// For diagnostics only; guards use <see cref="TryGetAbiVersion"/>.
	/// </summary>
	public static int? TryGetRawAbiVersion()
	{
		// The loaded library cannot change under a running process: the first answer stands.
		// Every guarded accessor asks, thousands of times a frame.
		if (_rawAbiVersion is { } known)
		{
			return known;
		}
		try
		{
			_rawAbiVersion = RefiiHostBridgeAbiVersion();
			return _rawAbiVersion;
		}
		catch (DllNotFoundException)
		{
			return null;
		}
		catch (EntryPointNotFoundException)
		{
			return null;
		}
	}

	private static int? _rawAbiVersion;

	/// <summary>
	/// Hands one error Godot reported to the bridge, which writes the last of them into a crash
	/// record. Any thread; a no-op while the bridge is missing or of another ABI.
	/// </summary>
	public static void NoteEngineError(string text)
	{
		if (TryGetRawAbiVersion() != ExpectedAbiVersion)
		{
			return;
		}

		RefiiHostNoteEngineError(text);
	}

	/// <summary>
	/// States Godot's own condition to the bridge in one line, replacing the last; a crash
	/// record carries it. A no-op while the bridge is missing or of another ABI.
	/// </summary>
	public static void NoteEngineState(string text)
	{
		if (TryGetRawAbiVersion() != ExpectedAbiVersion)
		{
			return;
		}

		RefiiHostNoteEngineState(text);
	}

	/// <summary>
	/// Publishes app/config/log paths to the native bridge and arms native crash/abort/terminate
	/// handlers before shader warmup and guest initialization. Safe to call in test hosts or
	/// when the native library is absent.
	/// </summary>
	public static void ArmEarlyCrashHandlers()
	{
		if (Engine_AppRoot.IsTestHost)
		{
			return;
		}

		TryNative(() =>
		{
			RefiiHostSetAppRoot(Engine_AppRoot.Path);
			RefiiHostSetConfigPath(Engine_AppRoot.ConfigPath);
			RefiiHostSetLogDirectory(Engine_Title.Active.LogsDirectory);
			RefiiHostArmCrashHandlers();
		});
	}

	/// <summary>Outcome of <see cref="ProbeGuestMemory"/>.</summary>
	public readonly struct ProbeResult
	{
		public readonly bool Success;
		public readonly string Message;

		public ProbeResult(bool success, string message)
		{
			Success = success;
			Message = message;
		}
	}

	/// <summary>
	/// Reserves the guest address space inside this process, reports where it landed, and releases it.
	/// </summary>
	public static ProbeResult ProbeGuestMemory()
	{
		var message = new byte[MessageCapacity];

		try
		{
			int ok = RefiiHostProbeGuestMemory(message, (nuint)message.Length);
			return new ProbeResult(ok == 1, Decode(message));
		}
		catch (DllNotFoundException)
		{
			return new ProbeResult(false,
				$"{Engine_NativeLibraries.FileNameFor(Library)} not found. Build it with " +
				"REFII_BUILD_HOST_BRIDGE=ON, or set REFII_NATIVE_DIR to its output directory.");
		}
		catch (EntryPointNotFoundException exception)
		{
			return new ProbeResult(false, $"stale host bridge: {exception.Message}");
		}
	}

	/// <summary>
	/// Boots the guest on its own thread in this process and returns immediately. True means the
	/// thread started, not that the guest is up; poll <see cref="IsRunning"/> and <see cref="Status"/>.
	/// One boot per process.
	/// </summary>
	/// <param name="arguments">Passed to the guest, joined with newlines (an argument may contain spaces).</param>
	public static ProbeResult Start(string gameDirectory, params string[] arguments)
	{
		var message = new byte[MessageCapacity];
		string packed = arguments is { Length: > 0 } ? string.Join('\n', arguments) : string.Empty;

		try
		{
			int ok = RefiiHostStart(gameDirectory, packed, message, (nuint)message.Length);
			return new ProbeResult(ok == 1, Decode(message));
		}
		catch (DllNotFoundException)
		{
			return new ProbeResult(false,
				$"{Engine_NativeLibraries.FileNameFor(Library)} not found. Build it with " +
				"REFII_BUILD_HOST_BRIDGE=ON, or set REFII_NATIVE_DIR to its output directory.");
		}
		catch (EntryPointNotFoundException exception)
		{
			return new ProbeResult(false, $"stale host bridge: {exception.Message}");
		}
	}

	/// <summary>
	/// True while the guest thread is alive — the <see cref="Start"/> path only; false throughout a
	/// normal session. Accessors use <see cref="IsGuestUp"/>.
	/// </summary>
	public static bool IsRunning => RefiiHostIsRunning() == 1;

	/// <summary>
	/// True while a guest is up by either boot path; the test every guest-memory accessor uses.
	/// Falls back to <see cref="IsRunning"/> against an older native library.
	/// </summary>
	public static bool IsGuestUp
	{
		get
		{
			// Probed once: this guards per-entity accessors that run thousands of times a frame,
			// and against an older library the P/Invoke throws.
			if (_hasGuestUpProbe is null)
			{
				try
				{
					_ = RefiiHostIsGuestUp();
					_hasGuestUpProbe = true;
				}
				catch (EntryPointNotFoundException)
				{
					_hasGuestUpProbe = false;
				}
			}

			// Once a frame: thousands of guarded accessors ask, and the answer moves only when the
			// guest starts or stops.
			long frame = Refii.Core.Engine_FramePhases.FrameIndex;
			if (frame == _guestUpFrame && _guestUp)
			{
				return _guestUp;
			}
			_guestUp = _hasGuestUpProbe == true ? RefiiHostIsGuestUp() == 1 : IsRunning;
			_guestUpFrame = frame;
			return _guestUp;
		}
	}

	private static long _guestUpFrame = -1;

	private static bool _guestUp;

	/// <summary>Whether the native library exports the liveness probe. Asked once — see above.</summary>
	private static bool? _hasGuestUpProbe;

	/// <summary>The guest's exit code, or -1 while running or never started.</summary>
	public static int ExitCode => RefiiHostExitCode();

	/// <summary>A human-readable status line from the bridge.</summary>
	public static string Status
	{
		get
		{
			var message = new byte[MessageCapacity];
			RefiiHostStatus(message, (nuint)message.Length);
			return Decode(message);
		}
	}

	/// <summary>Joins the guest thread once it has finished. False while still running.</summary>
	public static ProbeResult Join()
	{
		var message = new byte[MessageCapacity];
		int ok = RefiiHostJoin(message, (nuint)message.Length);
		return new ProbeResult(ok == 1, Decode(message));
	}

	/// <summary>
	/// Initialises the guest on this thread and returns once it is up; Godot then drives it with
	/// <see cref="Step"/>. Synchronous, takes seconds, must run on the main thread (SDL).
	/// </summary>
	public static ProbeResult Initialize(string gameDirectory, params string[] arguments)
	{
		var message = new byte[MessageCapacity];

		// THE SAVES, stated: the active profile's folder is the guest's user_data_root, and the
		// content manager is told each title's folder in it (Refii.Save.Engine_SaveLayout), so both
		// titles share one identity and Fable 3 enumerates Fable 2's saves as its alternate title.
		// The cache is the app's own container, never under the profile. A command-line value
		// outranks the config, so the guest writes there whatever its file says.
		var stated = new List<string>(arguments ?? Array.Empty<string>())
		{
			"--user_data_root=" + Refii.Core.Engine_AppRoot.SaveDirectory,
			"--content_title_folders=" + Refii.Save.Engine_SaveLayout.TitleFoldersArgument(),
			"--cache_root=" + Refii.Core.Engine_AppRoot.CacheDirectory,
		};
		string dlcRoot = Refii.Core.Engine_GameData.DlcRootFor(gameDirectory);
		if (!string.IsNullOrEmpty(dlcRoot))
		{
			stated.Add("--dlc_data_root=" + dlcRoot);
		}
		string packed = string.Join('\n', stated);

		try
		{
			// Before the guest comes up: paths are resolved once during its startup, and the
			// guest would otherwise read a config beside the Godot binary. The config is the
			// running title's own (Engine_Title.ConfigFileName), never another title's.
			RefiiHostSetAppRoot(Refii.Core.Engine_AppRoot.Path);
			RefiiHostSetConfigPath(Refii.Core.Engine_AppRoot.ConfigPath);
			RefiiHostSetLogDirectory(Refii.Core.Engine_Title.Active.LogsDirectory);

			// A SEALED PACKAGE (macOS) writes the module under the writable root, not beside this
			// bridge where the loader looks by default, so its path is stated. Unsealed, the
			// loader's own search is left as it is. The runtime refuses a path stated after its
			// first load attempt and keeps the one it was given, so a second boot's refusal is
			// not an error; a missing module is reported by the load itself, with this path.
			if (Refii.Core.Engine_AppRoot.HasSeparateShippedRoot)
			{
				Engine_Title title = Engine_Title.Active;
				RefiiHostSetGameModulePath(
					System.IO.Path.Combine(title.ModuleDirectory, Engine_NativeLibraries.FileNameFor(title.ModuleName)),
					message, (nuint)message.Length);
			}

			int ok = RefiiHostInitialize(gameDirectory, packed, message, (nuint)message.Length);
			if (ok == 1)
			{
				// Cleared on success only; a second failed boot must not un-refuse the first.
				UnusableReason = string.Empty;
			}

			return new ProbeResult(ok == 1, Decode(message));
		}
		catch (DllNotFoundException)
		{
			return new ProbeResult(false,
				$"{Engine_NativeLibraries.FileNameFor(Library)} not found. Build it with " +
				"REFII_BUILD_HOST_BRIDGE=ON, or set REFII_NATIVE_DIR to its output directory.");
		}
		catch (EntryPointNotFoundException exception)
		{
			return new ProbeResult(false, $"stale host bridge: {exception.Message}");
		}
	}

	/// <summary>
	/// Advances the guest by one frame. False once it has stopped.
	/// Call from <c>_Process</c>.
	/// </summary>
	public static bool Step() => RefiiHostStep() == 1;

	/// <summary>Status of the hosted guest.</summary>
	public static string HostedStatus
	{
		get
		{
			var message = new byte[MessageCapacity];
			RefiiHostHostedStatus(message, (nuint)message.Length);
			return Decode(message);
		}
	}

	private static readonly ByteStrings SharedUtf8Strings = new(Encoding.UTF8);

	internal static string InternUtf8(byte[] buffer, int at, int length) => SharedUtf8Strings.Get(buffer, at, length);

	/// <summary>
	/// Strings decoded from a host byte buffer, kept across reads. The same bone name or sprite
	/// title arrives every frame, and a fresh string per row per frame was among the largest
	/// allocators in a live trace. One instance per caller: not thread-safe.
	/// </summary>
	private sealed class ByteStrings
	{
		private const int Capacity = 4096;

		private readonly Encoding _encoding;
		private readonly Dictionary<ulong, (byte[] Bytes, string Text)> _known = new();

		public ByteStrings(Encoding encoding) => _encoding = encoding;

		public string Get(byte[] buffer, int at, int length) =>
			length == 0 ? string.Empty : Get(buffer.AsSpan(at, length));

		public string Get(ReadOnlySpan<byte> bytes)
		{
			if (bytes.IsEmpty)
			{
				return string.Empty;
			}

			ulong hash = 14695981039346656037UL;
			foreach (byte value in bytes)
			{
				hash = (hash ^ value) * 1099511628211UL;
			}

			if (_known.TryGetValue(hash, out (byte[] Bytes, string Text) known) &&
				bytes.SequenceEqual(known.Bytes))
			{
				return known.Text;
			}

			if (_known.Count >= Capacity)
			{
				_known.Clear();
			}

			string text = _encoding.GetString(bytes);
			_known[hash] = (bytes.ToArray(), text);
			return text;
		}
	}

	/// <summary>
	/// Cache key for guest-frame-scoped HostBridge reads: positive guest render-frame counter
	/// while in-game (<c>Frame &gt; 0</c>), or negative host frame index (<c>-(FrameIndex + 2)</c>)
	/// while out-of-game (<c>Frame == 0</c>) so reads coalesce within a single host frame while
	/// refreshing on every host frame during boot, videos, front end, and Quit to Title.
	/// Never returns <c>0</c> or <c>-1</c>.
	/// </summary>
	internal static long CacheFrameKey()
	{
		uint guestFrame = Refii.Core.Engine_GuestFrame.Frame;
		return guestFrame != 0u
			? (long)guestFrame
			: -(Refii.Core.Engine_FramePhases.FrameIndex + 2L);
	}

	public static ProbeResult Shutdown()
	{
		_guestUpFrame = -1;
		_isInGameFrame = -1;
		_worldIsActiveFrame = -1;
		_playerOwnedFrame = -1;
		_heroEntityFrame = -1L;
		System.Array.Clear(_statedCacheFrames);
		var message = new byte[MessageCapacity];
		try
		{
			int ok = RefiiHostShutdown(message, (nuint)message.Length);
			return new ProbeResult(ok == 1, Decode(message));
		}
		catch (DllNotFoundException)
		{
			return new ProbeResult(false, "host bridge not loaded");
		}
	}

	private static string Decode(byte[] buffer)
	{
		int end = Array.IndexOf(buffer, (byte)0);
		return Encoding.UTF8.GetString(buffer, 0, end < 0 ? buffer.Length : end);
	}

	/// <summary>Reads one NUL-terminated UTF-8 string out of a packed buffer.</summary>
	internal static string ReadUtf8(byte[] buffer, int start, out int next)
	{
		if (start < 0 || start >= buffer.Length)
		{
			next = buffer.Length;
			return string.Empty;
		}

		int end = start;
		while (end < buffer.Length && buffer[end] != 0)
		{
			++end;
		}

		next = end + 1;
		return end > start
			? System.Text.Encoding.UTF8.GetString(buffer, start, end - start)
			: string.Empty;
	}

	/// <summary>
	/// Whether the guest is in game, as the guest states it — <c>byte_83496A5E</c>, set by
	/// Game_InitDatabases (0x82311648) and cleared by the game mode's shutdown (0x82311860).
	/// Use this rather than inferring it from the front end disappearing.
	/// </summary>
	public static bool IsInGame
	{
		get
		{
			if (TryGetAbiVersion() is null || !IsGuestUp)
			{
				return false;
			}

			long frame = Refii.Core.Engine_FramePhases.FrameIndex;
			if (frame == _isInGameFrame)
			{
				return _isInGameCached;
			}

			_isInGameCached = RefiiHostIsInGame() != 0;
			_isInGameFrame = frame;
			return _isInGameCached;
		}
	}

	private static long _isInGameFrame = -1;

	private static bool _isInGameCached;

	/// <summary>
	/// The guest's simulation tick — <c>dword_83319650</c>, incremented by the world update.
	/// Compare successive values for INEQUALITY only; the difference is not a count of ticks.
	/// </summary>
	public static uint SimTick => RefiiHostGetSimTick();

	/// <summary>
	/// Sets how the guest's time base is driven, and reads the counters back.
	/// </summary>
	/// <remarks>
	/// The guest's in-game loop runs its own wall-clock accumulator and, when it falls behind,
	/// advances ONE step and re-bases — discarding the backlog (0x82276FA4). Godot does not gate
	/// that loop. <see cref="TimeBaseMode.Driven"/> steps the guest at the host's rate,
	/// deterministically.
	///
	/// `Watchdog` counts lapses where no grant arrived and time resumed on its own so guest
	/// threads on timed waits did not freeze. It should stay flat while the game is stepping.
	/// </remarks>
	public static (TimeBaseMode Mode, ulong Capped, ulong Granted, ulong Watchdog)? TimeBase(
		TimeBaseMode? set = null)
	{
		try
		{
			int mode = RefiiHostSetTimeBaseMode(
				set is { } wanted ? (int)wanted : -1,
				out ulong capped, out ulong granted, out ulong watchdog);
			return ((TimeBaseMode)mode, capped, granted, watchdog);
		}
		catch (System.DllNotFoundException)
		{
			return null;
		}
		catch (System.EntryPointNotFoundException)
		{
			return null;
		}
	}

	/// <summary>How the guest's time base is driven.</summary>
	public enum TimeBaseMode
	{
		/// <summary>The real host clock. Original behaviour, and it tears under load.</summary>
		Off = 0,

		/// <summary>Cap the advance between reads on a thread, so the guest never falls behind.</summary>
		Paced = 1,

		/// <summary>Time advances only when Godot grants it. The guest's rate becomes Godot's.</summary>
		Driven = 2,
	}

	private static bool TryQueryTimeBaseMode(int queryMode, out int activeMode, out ulong watchdog)
	{
		if (TryGetAbiVersion() is not null)
		{
			try
			{
				activeMode = RefiiHostSetTimeBaseMode(queryMode, out _, out _, out watchdog);
				return true;
			}
			catch (System.DllNotFoundException)
			{
			}
			catch (System.EntryPointNotFoundException)
			{
			}
		}

		activeMode = 0;
		watchdog = 0UL;
		return false;
	}

	/// <summary>
	/// Unpacks the packed 64-bit <c>out_watchdog</c> word returned by <c>RefiiHostSetTimeBaseMode</c>:
	/// bits [31:0] hold watchdog lapses, bits [62:32] hold unconsumed HF steps (<c>pending + in_flight</c>),
	/// and bit [63] indicates whether an HF step is currently executing on the guest thread.
	/// </summary>
	/// <param name="watchdog">Raw packed 64-bit watchdog telemetry word.</param>
	/// <param name="lapses">Watchdog lapse count.</param>
	/// <param name="unconsumedSteps">Authoritative queued plus in-flight HF step count.</param>
	/// <param name="stepInFlight">True when a released HF step has not yet finished its pass.</param>
	public static void UnpackTimeBaseWatchdog(
		ulong watchdog,
		out ulong lapses,
		out ulong unconsumedSteps,
		out bool stepInFlight)
	{
		lapses = watchdog & 0xFFFFFFFFUL;
		unconsumedSteps = (watchdog >> 32) & 0x7FFFFFFFUL;
		stepInFlight = (watchdog & (1UL << 63)) != 0UL;
	}

	/// <summary>
	/// Reads the native driven time-base's authoritative unconsumed high-frequency step depth
	/// (<c>pending + in_flight</c>) without allocating or boxing on the hot per-frame pacing path.
	/// </summary>
	/// <param name="unconsumedSteps">Current queued plus in-flight HF steps when Driven mode is active.</param>
	/// <returns>True when native Driven time-base telemetry is active and readable; otherwise false.</returns>
	public static bool TryGetUnconsumedTimeBaseSteps(out ulong unconsumedSteps)
	{
		if (TryQueryTimeBaseMode(-1, out int mode, out ulong watchdog) && mode == (int)TimeBaseMode.Driven)
		{
			UnpackTimeBaseWatchdog(watchdog, out _, out unconsumedSteps, out _);
			return true;
		}

		unconsumedSteps = 0UL;
		return false;
	}

	/// <summary>
	/// Enters the host per-frame guest-memory read window (<c>mode == -2</c>), preventing the
	/// native driven time base from popping queued multi-step grants during <c>_Process</c>, and
	/// reports whether an HF step is already executing on the guest thread.
	/// </summary>
	/// <param name="stepInFlight">True when a released HF step has not yet completed its pass.</param>
	/// <returns>True when native Driven time-base telemetry is active and readable; otherwise false.</returns>
	private static bool TryBeginTimeBaseReadWindow(out bool stepInFlight)
	{
		if (TryQueryTimeBaseMode(-2, out int mode, out ulong watchdog) && mode == (int)TimeBaseMode.Driven)
		{
			UnpackTimeBaseWatchdog(watchdog, out _, out _, out stepInFlight);
			return true;
		}

		stepInFlight = false;
		return false;
	}

	/// <summary>
	/// Exits the host per-frame guest-memory read window (<c>mode == -3</c>) so any queued HF
	/// steps held back across <c>_Process</c> can resume releasing cleanly.
	/// </summary>
	public static void EndTimeBaseReadWindow() => _ = TryQueryTimeBaseMode(-3, out _, out _);

	/// <summary>
	/// Grants the guest one or more high-frequency steps of time. Driven mode only.
	/// </summary>
	/// <remarks>
	/// The guest's loop takes exactly one step per grant and then yields, so this IS its tick.
	/// Called from the session's fixed-step accumulator.
	/// </remarks>
	public static void AdvanceTimeBase(uint steps)
	{
		TryNative(() => RefiiHostAdvanceTimeBase(steps));
	}

	private static int _timeBaseFrozenState = -1;

	/// <summary>
	/// Keeps the native call and <see cref="_timeBaseFrozenState"/> together: a phone's guest thread and the
	/// main thread both set the freeze, and a state that disagreed with the clock would leave it stopped.
	/// </summary>
	private static readonly object TimeBaseFrozenGate = new();

	/// <summary>
	/// Freezes or unfreezes the driven guest time base during intentional host holds (pause, load cover)
	/// so the native grant-silence watchdog does not resume real-rate simulation ticks.
	/// </summary>
	public static void SetTimeBaseFrozen(bool frozen)
	{
		int wanted = frozen ? 1 : 0;
		lock (TimeBaseFrozenGate)
		{
			if (_timeBaseFrozenState == wanted)
			{
				return;
			}

			try
			{
				RefiiHostSetTimeBaseFrozen((uint)wanted);
				_timeBaseFrozenState = wanted;
			}
			catch (System.DllNotFoundException)
			{
			}
			catch (System.EntryPointNotFoundException)
			{
			}
		}
	}

	/// <summary>
	/// The guest's OWN simulation clock in seconds, and its per-tick counter — or null when the
	/// world is not up.
	/// </summary>
	/// <remarks>
	/// `sub_82276D10` runs a wall-clock accumulator and stores its clock at `game+0x110`
	/// (0x82276F18). It does NOT catch up: more than one step behind, it advances ONE step and
	/// re-bases to now, discarding the lost time (0x82276FA4..0x82276FC0). So the tick rate is
	/// 15/s while the guest keeps up, lower under load, and it resets discontinuously.
	/// </remarks>
	public static (double Seconds, uint Tick)? SimClock()
	{
		try
		{
			return RefiiHostGetSimClock(out double seconds, out uint tick) != 0u
				? (seconds, tick)
				: null;
		}
		catch (System.DllNotFoundException)
		{
			return null;
		}
		catch (System.EntryPointNotFoundException)
		{
			return null;
		}
	}

	/// <summary>
	/// The most recent simulation clock snapshot read during <see cref="SampleGuestFrame"/>,
	/// avoiding redundant P/Invoke crossings in the same frame-start pass.
	/// </summary>
	public static (double Seconds, uint Tick)? LastSampledSimClock { get; private set; }

	/// <summary>
	/// Maximum duration (in microseconds) a guest-frame sample may be deferred from the first
	/// in-flight observation while an HF step completes before falling back to a live read.
	/// Aligned with native <c>StepInFlightAt</c>'s 2-step (<c>66.7 ms</c>) expiry ceiling.
	/// </summary>
	public const ulong MaxInFlightSampleDeferUsec = 70_000UL;

	internal struct GuestSampleState
	{
		public ulong InFlightDeferStartUsec;
		public uint LastRawGuestFrame;
		public uint LastQuiescentRawFrame;
		public uint LastQuiescentTick;
		public bool HaveQuiescentSkew;
	}

	internal readonly record struct GuestSampleDecision(
		bool Deferred,
		uint RawFrame,
		(double Seconds, uint Tick)? SimClock,
		bool KeepPreviousSimClock);

	private static GuestSampleState _guestSampleState;

	private static readonly System.Func<uint> CachedReadRawGuestFrame = ReadRawGuestFrameForSample;

	private static readonly System.Func<uint> CachedZeroRawGuestFrame = static () => 0u;

	private static readonly System.Func<(double Seconds, uint Tick)?> CachedReadSimClock = SimClock;

	private static uint ReadRawGuestFrameForSample()
	{
		if (_guestFrameExportMissing)
		{
			return 0u;
		}

		try
		{
			return RefiiHostGetGuestFrame();
		}
		catch (EntryPointNotFoundException)
		{
			_guestFrameExportMissing = true;
			return 0u;
		}
	}

	/// <summary>
	/// Returns true when <see cref="SampleGuestFrame"/> should defer reading guest RAM for this
	/// host frame because a guest HF step is actively mutating placements mid-step in game,
	/// preserving the last quiescent snapshot until the step finishes.
	/// </summary>
	/// <param name="isInGame">True when the guest has an active in-game world.</param>
	/// <param name="stepInFlight">True when bit 63 indicates an HF step is currently executing.</param>
	/// <param name="publishedGuestFrame">Current published <see cref="Engine_GuestFrame.Frame"/>.</param>
	/// <param name="nowUsec">Current host monotonic timestamp in microseconds.</param>
	/// <param name="deferStartUsec">Timestamp when the current in-flight deferral streak began (0 until first in-flight observation).</param>
	/// <param name="maxDeferUsec">Safety ceiling in microseconds before sampling anyway.</param>
	/// <returns>True if sampling should be deferred so readers interpolate smoothly on existing state.</returns>
	public static bool ShouldDeferInFlightGuestSample(
		bool isInGame,
		bool stepInFlight,
		uint publishedGuestFrame,
		ulong nowUsec,
		ulong deferStartUsec,
		ulong maxDeferUsec = MaxInFlightSampleDeferUsec) =>
		isInGame &&
		stepInFlight &&
		publishedGuestFrame != 0u &&
		deferStartUsec != 0UL &&
		nowUsec >= deferStartUsec &&
		(nowUsec - deferStartUsec) < maxDeferUsec;

	/// <summary>
	/// Evaluates whether the current frame should defer mid-step guest sampling or read/clamp
	/// guest frame &amp; simulation clock consistently against the last quiescent snapshot.
	/// </summary>
	internal static GuestSampleDecision EvaluateGuestSample(
		ref GuestSampleState state,
		bool inGame,
		bool stepInFlight,
		uint publishedGuestFrame,
		ulong nowUsec,
		System.Func<uint> readRawFrame,
		System.Func<(double Seconds, uint Tick)?> readSimClock,
		ulong maxDeferUsec = MaxInFlightSampleDeferUsec)
	{
		if (!inGame || !stepInFlight)
		{
			state.InFlightDeferStartUsec = 0UL;
		}
		else if (publishedGuestFrame != 0u)
		{
			if (state.InFlightDeferStartUsec == 0UL)
			{
				state.InFlightDeferStartUsec = nowUsec;
			}

			if (ShouldDeferInFlightGuestSample(
				inGame, stepInFlight, publishedGuestFrame, nowUsec, state.InFlightDeferStartUsec, maxDeferUsec))
			{
				return new GuestSampleDecision(Deferred: true, 0u, null, KeepPreviousSimClock: true);
			}
		}

		uint rawFrame = readRawFrame();
		(double Seconds, uint Tick)? simClock = readSimClock();

		if (!inGame)
		{
			state.LastRawGuestFrame = rawFrame;
			state.LastQuiescentRawFrame = 0u;
			state.LastQuiescentTick = 0u;
			state.HaveQuiescentSkew = false;
			return new GuestSampleDecision(Deferred: false, rawFrame, simClock, KeepPreviousSimClock: false);
		}

		if (!stepInFlight)
		{
			state.LastRawGuestFrame = rawFrame;
			if (rawFrame != 0u && simClock is { Tick: > 0u } q)
			{
				state.LastQuiescentRawFrame = rawFrame;
				state.LastQuiescentTick = q.Tick;
				state.HaveQuiescentSkew = true;
			}

			return new GuestSampleDecision(Deferred: false, rawFrame, simClock, KeepPreviousSimClock: false);
		}

		// Emergency fallback while inGame && stepInFlight past maxDeferUsec: never overwrite the
		// quiescent skew baseline, suppress raw game+0xFC tick bumps when rawFrame did not advance,
		// and clamp an early 0x821c9044 tick bump when liveSkew outruns completed rawFrame.
		if (rawFrame != 0u && rawFrame == state.LastRawGuestFrame)
		{
			return new GuestSampleDecision(Deferred: false, rawFrame, null, KeepPreviousSimClock: true);
		}

		if (rawFrame != 0u)
		{
			state.LastRawGuestFrame = rawFrame;
		}

		if (state.HaveQuiescentSkew && rawFrame != 0u && simClock is { Tick: > 0u } live)
		{
			long liveSkew = (2L * live.Tick) - rawFrame;
			long baseSkew = (2L * state.LastQuiescentTick) - state.LastQuiescentRawFrame;
			if (liveSkew >= baseSkew + 2L)
			{
				uint completedTick = live.Tick - 1u;
				double completedSeconds = System.Math.Max(
					0.0, live.Seconds - (1.0 / Engine_TickClock.GameTicksPerSecond));
				simClock = (completedSeconds, completedTick);
			}
		}

		return new GuestSampleDecision(Deferred: false, rawFrame, simClock, KeepPreviousSimClock: false);
	}

	/// <summary>
	/// Samples the guest's render-frame counter into <see cref="Engine_GuestFrame"/>. Once per
	/// host frame, first thing. Without the export (an older native) the frame is synthesised
	/// from the game tick: the tick's change, then a second frame half a tick later, which is
	/// where the guest's second HF iteration falls.
	/// </summary>
	public static void SampleGuestFrame()
	{
		bool hasAbi = TryGetAbiVersion() is not null;
		ulong nowUsec = (ulong)((System.Diagnostics.Stopwatch.GetTimestamp() * 1_000_000.0) /
			System.Diagnostics.Stopwatch.Frequency);
		_ = TryBeginTimeBaseReadWindow(out bool stepInFlight);
		bool inGame = hasAbi && IsInGame;

		GuestSampleDecision decision = EvaluateGuestSample(
			ref _guestSampleState,
			inGame,
			stepInFlight,
			Engine_GuestFrame.Frame,
			nowUsec,
			hasAbi ? CachedReadRawGuestFrame : CachedZeroRawGuestFrame,
			CachedReadSimClock);

		if (decision.Deferred)
		{
			// An HF step is mid-mutation on the guest thread: keep the last quiescent tick/pose
			// pair and re-publish Changed = false so timelines advance smoothly at display rate.
			Engine_GuestFrame.Publish(Engine_GuestFrame.Frame);
			return;
		}

		uint frame = decision.RawFrame;
		if (!decision.KeepPreviousSimClock)
		{
			(double Seconds, uint Tick)? simClock = decision.SimClock;
			LastSampledSimClock = simClock;
			uint tick = simClock is { } clock ? clock.Tick : 0u;
			Engine_TickClock.PublishGuestGameTick(tick);
			if (!_guestFrameExportMissing)
			{
				Engine_TickClock.PublishGuestFrame(frame, tick);
			}
		}

		if (_guestFrameExportMissing)
		{
			frame = SyntheticGuestFrame();
		}

		// REBASED TO ZERO WHILE THE GUEST IS OUT OF THE GAME. The counter is advanced by one
		// hook only — the 30 Hz HF pass `sub_821A61B0` of the in-game loop — and the front end
		// has no HF pass, so on a front end reached from a game it holds its last value forever
		// and `Changed` never fires again: every guest-frame-gated drive (the presentation
		// sampler and the backdrop with it, the owned books, the menu capture, the predicates)
		// stopped after Quit to Title. First boot only worked because the counter was still
		// zero, which Publish treats as "no guest state to wait for". Latching the base while
		// `byte_83496A5E` is clear gives the second front end exactly the first one's contract:
		// zero until the first HF pass of the next game, counting from there.
		if (!inGame)
		{
			_guestFrameBase = frame;
		}

		Engine_GuestFrame.Publish(unchecked(frame - _guestFrameBase));
	}

	private static bool _guestFrameExportMissing;

	private static uint _guestFrameBase;

	private static uint _syntheticTick;

	private static double _syntheticTickUsec;

	private static bool _syntheticHalf;

	private static uint SyntheticGuestFrame()
	{
		uint tick = SimTick;
		if (tick == 0u)
		{
			return 0u;
		}

		double now = Godot.Time.GetTicksUsec();
		if (tick != _syntheticTick)
		{
			_syntheticTick = tick;
			_syntheticTickUsec = now;
			_syntheticHalf = false;
		}
		else if (!_syntheticHalf && now - _syntheticTickUsec >= Engine_TickClock.TickUsec * 0.5)
		{
			_syntheticHalf = true;
		}

		return (tick * 2u) + (_syntheticHalf ? 1u : 0u);
	}


	public readonly record struct InitMarkers(
		uint GdbManager, bool InGame, uint GameMode, uint FrontEndMode);

	public static InitMarkers GetInitMarkers()
	{
		uint[] words = new uint[4];
		LegacyBridge?.GetInitMarkers(words);
		return new InitMarkers(words[0], words[1] != 0, words[2], words[3]);
	}

	private static long _worldIsActiveFrame = -1;

	private static bool _worldIsActiveCached;

	/// <summary>Raw guest words — the debug channel's microscope. Empty when unreadable.</summary>
	/// <summary>
	/// The running build's address for one this source names by its TU1 value.
	/// </summary>
	/// <remarks>
	/// TWO EXECUTABLES ARE SUPPORTED and no guest address is shared between them. Source keeps
	/// the TU1 address as the name; the table for the other build is the native side's
	/// (Fable2/versions/Fable2/guest_addresses.inc). Apply this to LITERALS only: a pointer read from
	/// the guest is already the running build's.
	/// </remarks>
	public static uint GuestAddress(uint tu1Address)
	{
		if (TryGetAbiVersion() is null)
		{
			return tu1Address;
		}

		return TryNative(() => RefiiHostGuestAddress(tu1Address), tu1Address);
	}

	/// <summary>
	/// The TU1 address for a value READ from the guest, so it can be matched against the TU1
	/// constants this source holds — a vtable, a handler.
	/// </summary>
	public static uint GuestAddressToTu1(uint liveAddress)
	{
		if (TryGetAbiVersion() is null)
		{
			return liveAddress;
		}

		return TryNative(() => RefiiHostGuestAddressToTu1(liveAddress), liveAddress);
	}

	/// <summary>True when the running game was installed without the title update.</summary>
	private static bool IsUnpatchedBuild
	{
		get
		{
			if (TryGetAbiVersion() is null)
			{
				return false;
			}

			return TryNative(() => RefiiHostGuestBuild() == 1, false);
		}
	}

	/// <summary>A value that is not an address and differs between the two builds.</summary>
	public static T PickByBuild<T>(T tu1, T unpatched) => IsUnpatchedBuild ? unpatched : tu1;

	/// <summary>The running executable as RefiiHostGuestBuild states it: "tu" (Fable 2 TU1, Fable 3 TU3),
	/// "disc" (no title update), or null while no bridge is loaded.</summary>
	public static string? GuestBuildName =>
		TryGetAbiVersion() is null ? null : IsUnpatchedBuild ? "disc" : "tu";

	/// <summary>The used prefix of a fixed buffer — the bridge reports how many it filled.</summary>
	internal static uint[] Trim(uint[] buffer, uint count)
	{
		uint used = count < (uint)buffer.Length ? count : (uint)buffer.Length;
		var trimmed = new uint[used];
		System.Array.Copy(buffer, trimmed, (int)used);
		return trimmed;
	}

	/// <summary>A NUL-terminated buffer from the bridge as a string.</summary>
	internal static string Utf8(byte[] buffer)
	{
		int length = System.Array.IndexOf(buffer, (byte)0);
		return length <= 0
			? string.Empty
			: System.Text.Encoding.UTF8.GetString(buffer, 0, length);
	}

	/// <summary>
	/// Pump health. Three numbers because they fail differently: zero ticks is a hook that
	/// never landed, ticks climbing with a non-empty queue is the guest not yet ready, and
	/// ticks climbing with nothing drained is nobody posting.
	/// </summary>
	public static (ulong Ticks, ulong Drained, uint Queued) GuestTickPump()
	{
		RefiiHostGuestTickPump(out ulong ticks, out ulong drained, out uint queued);
		return (ticks, drained, queued);
	}

	[DllImport(Library)]
	private static extern uint RefiiHostIsInGame();

	[DllImport(Library)]
	private static extern int RefiiNetSyncConnect();

	[DllImport(Library)]
	private static extern int RefiiNetSyncState();

	[DllImport(Library)]
	private static extern int RefiiNetSyncSend(byte[] data, uint length);

	[DllImport(Library)]
	private static extern uint RefiiNetSyncReceive(byte[] outBytes, uint capacity);

	[DllImport(Library)]
	private static extern void RefiiNetSyncClose();

	[DllImport(Library)]
	private static extern uint RefiiHostGetSimTick();

	[System.Runtime.InteropServices.DllImport(Library, CallingConvention = System.Runtime.InteropServices.CallingConvention.Cdecl)]
	private static extern uint RefiiHostGetSimClock(out double seconds, out uint tick);

	[System.Runtime.InteropServices.DllImport(Library, CallingConvention = System.Runtime.InteropServices.CallingConvention.Cdecl)]
	private static extern void RefiiHostAdvanceTimeBase(uint steps);

	[System.Runtime.InteropServices.DllImport(Library, CallingConvention = System.Runtime.InteropServices.CallingConvention.Cdecl)]
	private static extern void RefiiHostSetTimeBaseFrozen(uint frozen);

	[DllImport(Library)]
	private static extern uint RefiiHostGetGuestFrame();

	[System.Runtime.InteropServices.DllImport(Library, CallingConvention = System.Runtime.InteropServices.CallingConvention.Cdecl)]
	private static extern int RefiiHostSetTimeBaseMode(int mode, out ulong capped, out ulong granted, out ulong watchdog);


	[DllImport(Library)]
	private static extern void RefiiHostGuestTickPump(
		out ulong ticks, out ulong drained, out uint queued);


	[DllImport(Library)]
	private static extern int RefiiHostGuestBuild();

	[DllImport(Library)]
	private static extern uint RefiiHostGuestAddress(uint tu1Address);

	[DllImport(Library)]
	private static extern uint RefiiHostGuestAddressToTu1(uint liveAddress);

	internal static string Ascii(byte[] buffer)
	{
		int length = System.Array.IndexOf(buffer, (byte)0);
		return length <= 0
			? string.Empty
			: System.Text.Encoding.ASCII.GetString(buffer, 0, length);
	}

	[DllImport(Library)]

	private static extern int RefiiHostBridgeAbiVersion();

	[DllImport(Library)]
	private static extern int RefiiHostProbeGuestMemory(byte[] message, nuint capacity);

	[DllImport(Library)]
	private static extern int RefiiHostStart(
		[MarshalAs(UnmanagedType.LPUTF8Str)] string gameDirectory,
		[MarshalAs(UnmanagedType.LPUTF8Str)] string arguments,
		byte[] message, nuint capacity);

	[DllImport(Library)]
	private static extern int RefiiHostIsRunning();

	[DllImport(Library)]
	private static extern int RefiiHostExitCode();

	[DllImport(Library)]
	private static extern int RefiiHostStatus(byte[] message, nuint capacity);

	[DllImport(Library)]
	private static extern int RefiiHostJoin(byte[] message, nuint capacity);

	[DllImport(Library)]
	private static extern void RefiiHostSetAppRoot(
		[MarshalAs(UnmanagedType.LPUTF8Str)] string root);

	[DllImport(Library)]
	private static extern void RefiiHostSetConfigPath(
		[MarshalAs(UnmanagedType.LPUTF8Str)] string path);

	[DllImport(Library)]
	private static extern void RefiiHostSetLogDirectory(
		[MarshalAs(UnmanagedType.LPUTF8Str)] string path);

	[DllImport(Library)]
	private static extern void RefiiHostArmCrashHandlers();

	[DllImport(Library)]
	private static extern void RefiiHostNoteEngineError(
		[MarshalAs(UnmanagedType.LPUTF8Str)] string text);

	[DllImport(Library)]
	private static extern void RefiiHostNoteEngineState(
		[MarshalAs(UnmanagedType.LPUTF8Str)] string text);

	[DllImport(Library)]
	private static extern int RefiiHostInitialize(
		[MarshalAs(UnmanagedType.LPUTF8Str)] string gameDirectory,
		[MarshalAs(UnmanagedType.LPUTF8Str)] string arguments,
		byte[] message, nuint capacity);

	[DllImport(Library)]
	private static extern int RefiiHostStep();

	[DllImport(Library)]
	private static extern int RefiiHostHostedStatus(byte[] message, nuint capacity);

	[DllImport(Library)]
	private static extern int RefiiHostShutdown(byte[] message, nuint capacity);


		[DllImport("refii_hostbridge")]
		private static extern int RefiiHostIsGuestUp();

}
