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

public static partial class HostBridge
{

	[ThreadStatic]
	private static uint[]? _peekScratch;

	public static int Peek(uint addr, Span<uint> into)
	{
		if (TryGetAbiVersion() is null || !IsGuestUp || into.IsEmpty || into.Length > 64)
		{
			return 0;
		}

		uint[] scratch = _peekScratch ??= new uint[64];
		try
		{
			uint got = RefiiHostPeek(addr, scratch, (uint)into.Length);
			int count = (int)Math.Min(got, (uint)into.Length);
			scratch.AsSpan(0, count).CopyTo(into);
			return count;
		}
		catch (EntryPointNotFoundException)
		{
			return 0;
		}
	}

	public static bool TryPeekWord(uint addr, out uint value)
	{
		Span<uint> one = stackalloc uint[1];
		if (Peek(addr, one) == 1)
		{
			value = one[0];
			return true;
		}

		value = 0u;
		return false;
	}

	public static uint[] Peek(uint addr, uint count)
	{
		if (TryGetAbiVersion() is null || !IsGuestUp || count == 0 || count > 64)
		{
			return System.Array.Empty<uint>();
		}

		var words = new uint[count];
		try
		{
			uint got = RefiiHostPeek(addr, words, count);
			if (got < count)
			{
				System.Array.Resize(ref words, (int)got);
			}
		}
		catch (EntryPointNotFoundException)
		{
			return System.Array.Empty<uint>();
		}

		return words;
	}

	/// <summary>One kernel-registered thread, with the live r1/lr its backtrace starts from.</summary>
	public readonly record struct GuestThreadInfo(
		uint Tid, bool IsGuestThread, bool IsMainThread, bool Running,
		int Priority, uint Cpu, uint R1, uint Lr, string Name);

	private const uint IntrospectStride = 96;

	private const uint IntrospectCapacity = 128;

	private static string SlotString(byte[] buffer, int index, uint stride)
	{
		int start = index * (int)stride;
		int length = 0;
		while (length < stride && buffer[start + length] != 0)
		{
			++length;
		}

		return Encoding.UTF8.GetString(buffer, start, length);
	}

	/// <summary>
	/// Every thread the kernel knows, guest-created and host-side both. r1/lr are read from the
	/// live context without stopping the thread — exact for a parked thread, torn at worst for a
	/// running one, and the parked ones are the ones a freeze asks about.
	/// </summary>
	public static System.Collections.Generic.List<GuestThreadInfo> GetGuestThreads()
	{
		var threads = new System.Collections.Generic.List<GuestThreadInfo>();
		if (TryGetAbiVersion() is null || !IsGuestUp)
		{
			return threads;
		}

		var tids = new uint[IntrospectCapacity];
		var flags = new uint[IntrospectCapacity];
		var priority = new int[IntrospectCapacity];
		var cpu = new uint[IntrospectCapacity];
		var r1 = new uint[IntrospectCapacity];
		var lr = new uint[IntrospectCapacity];
		var names = new byte[IntrospectCapacity * IntrospectStride];
		uint count = RefiiHostGetGuestThreads(
			tids, flags, priority, cpu, r1, lr, names, IntrospectStride, IntrospectCapacity);
		for (int i = 0; i < count; ++i)
		{
			threads.Add(new GuestThreadInfo(
				tids[i], (flags[i] & 1u) != 0, (flags[i] & 2u) != 0, (flags[i] & 4u) != 0,
				priority[i], cpu[i], r1[i], lr[i], SlotString(names, i, IntrospectStride)));
		}

		return threads;
	}

	/// <summary>
	/// Guest return addresses for one thread, innermost first. Frame 0 is the context's LR —
	/// a leaf's return address exists nowhere else — and the rest walk the back chain the
	/// title's own ABI maintains (32-bit back chain at [r1], saved LR at back-chain − 8;
	/// verified in the binary, see RefiiHostGuestBacktrace).
	/// </summary>
	public static uint[] GetGuestBacktrace(uint tid, int max = 48)
	{
		if (TryGetAbiVersion() is null || !IsGuestUp || max < 1)
		{
			return System.Array.Empty<uint>();
		}

		var frames = new uint[max];
		uint count = RefiiHostGuestBacktrace(tid, frames, (uint)max);
		System.Array.Resize(ref frames, (int)count);
		return frames;
	}

	/// <summary>One entry of the kernel handle table. Type is rex XObject::Type.</summary>
	public readonly record struct KernelObjectInfo(uint Handle, uint Type, string Name);

	public static System.Collections.Generic.List<KernelObjectInfo> GetKernelObjects(
		out uint total)
	{
		total = 0;
		var objects = new System.Collections.Generic.List<KernelObjectInfo>();
		if (TryGetAbiVersion() is null || !IsGuestUp)
		{
			return objects;
		}

		const uint Capacity = 512;
		var handles = new uint[Capacity];
		var types = new uint[Capacity];
		var names = new byte[Capacity * IntrospectStride];
		uint count = RefiiHostGetKernelObjects(
			handles, types, names, IntrospectStride, Capacity, out total);
		for (int i = 0; i < count; ++i)
		{
			objects.Add(new KernelObjectInfo(
				handles[i], types[i], SlotString(names, i, IntrospectStride)));
		}

		return objects;
	}

	/// <summary>
	/// Every rex::perf counter, LIVE values — run totals or gauges, never per-frame rates:
	/// the snapshot rotation lives in the renderer, which this build compiles out. Rates are
	/// deltas between two reads.
	/// </summary>
	public static System.Collections.Generic.List<(string Name, long Value)> GetPerfCounters()
	{
		var counters = new System.Collections.Generic.List<(string, long)>();
		if (TryGetAbiVersion() is null)
		{
			return counters;
		}

		const uint Capacity = 64;
		var values = new long[Capacity];
		var names = new byte[Capacity * IntrospectStride];
		uint count = RefiiHostGetPerfCounters(values, names, IntrospectStride, Capacity);
		for (int i = 0; i < count; ++i)
		{
			counters.Add((SlotString(names, i, IntrospectStride), values[i]));
		}

		return counters;
	}

	/// <summary>One kernel export, named "module!Name". No call counts: the runtime's
	/// call_count field is dead in recompiled builds.</summary>
	public readonly record struct KernelExportInfo(
		string Name, uint Ordinal, bool Implemented, bool IsVariable);

	public static System.Collections.Generic.List<KernelExportInfo> GetKernelExports(
		uint first, bool onlyUnimplemented, out uint total)
	{
		total = 0;
		var exports = new System.Collections.Generic.List<KernelExportInfo>();
		if (TryGetAbiVersion() is null || !IsGuestUp)
		{
			return exports;
		}

		const uint Capacity = 256;
		var ordinals = new uint[Capacity];
		var flags = new uint[Capacity];
		var names = new byte[Capacity * IntrospectStride];
		uint count = RefiiHostGetKernelExports(
			first, onlyUnimplemented ? 1u : 0u, ordinals, flags, names, IntrospectStride,
			Capacity, out total);
		for (int i = 0; i < count; ++i)
		{
			exports.Add(new KernelExportInfo(
				SlotString(names, i, IntrospectStride), ordinals[i],
				(flags[i] & 1u) != 0, (flags[i] & 2u) != 0));
		}

		return exports;
	}

	/// <summary>One cvar. Type is rex FlagType (Boolean..Command), Lifecycle 0=init-only
	/// 1=hot-reload 2=requires-restart.</summary>
	public readonly record struct CvarInfo(
		string Name, string Value, string Default, string Category,
		uint Type, uint Lifecycle, bool Modified, bool DebugOnly);

	public static int GetCvarCount() =>
		TryGetAbiVersion() is null ? 0 : RefiiHostGetCvarCount();

	public static CvarInfo? GetCvar(int index)
	{
		if (TryGetAbiVersion() is null || index < 0)
		{
			return null;
		}

		var name = new byte[128];
		var value = new byte[256];
		var fallback = new byte[256];
		var category = new byte[64];
		if (RefiiHostGetCvarInfo((uint)index, name, (uint)name.Length, value,
				(uint)value.Length, fallback, (uint)fallback.Length, category,
				(uint)category.Length, out uint type, out uint lifecycle, out uint flags) == 0)
		{
			return null;
		}

		return new CvarInfo(
			Decode(name), Decode(value), Decode(fallback), Decode(category),
			type, lifecycle, (flags & 1u) != 0, (flags & 2u) != 0);
	}

	/// <summary>Set one cvar through the registry's own validator; false means it refused.</summary>
	public static bool SetCvar(string name, string value) =>
		TryGetAbiVersion() is not null && RefiiHostSetCvar(name, value) != 0;

	/// <summary>Where one guest path actually lands in the live VFS.</summary>
	public readonly record struct VfsResolution(
		bool Found, bool RootIsLink, string AbsolutePath, string LinkTarget,
		ulong Size, uint Attributes);

	public static VfsResolution? VfsResolve(string guestPath)
	{
		if (TryGetAbiVersion() is null || !IsGuestUp || string.IsNullOrEmpty(guestPath))
		{
			return null;
		}

		var absolute = new byte[1024];
		var link = new byte[256];
		uint result = RefiiHostVfsResolve(
			guestPath, absolute, (uint)absolute.Length, link, (uint)link.Length,
			out ulong size, out uint attributes);
		return new VfsResolution(
			(result & 1u) != 0, (result & 2u) != 0, Decode(absolute), Decode(link),
			size, attributes);
	}

	/// <summary>Every socket in the kernel handle table.</summary>
	public static System.Collections.Generic.List<(uint Handle, uint Port, ulong NativeHandle)>
		GetGuestSockets()
	{
		var sockets = new System.Collections.Generic.List<(uint, uint, ulong)>();
		if (TryGetAbiVersion() is null || !IsGuestUp)
		{
			return sockets;
		}

		const uint Capacity = 64;
		var handles = new uint[Capacity];
		var ports = new uint[Capacity];
		var native = new ulong[Capacity];
		uint count = RefiiHostGetGuestSockets(handles, ports, native, Capacity);
		for (int i = 0; i < count; ++i)
		{
			sockets.Add((handles[i], ports[i], native[i]));
		}

		return sockets;
	}

	/// <summary>One Tracy FrameMark + perf counter flip per presented frame. Also rotates the
	/// per-frame counter snapshots and feeds the perf_log_csv writer when that cvar is set.</summary>
	public static void FrameMark()
	{
		if (TryGetAbiVersion() is not null)
		{
			RefiiHostFrameMark();
		}
	}

	/// <summary>Per-frame counter snapshots — the LAST frame's accumulators and gauges.
	/// Meaningful only while FrameMark runs each frame.</summary>
	public static System.Collections.Generic.List<(string Name, long Value)> GetPerfSnapshots()
	{
		var counters = new System.Collections.Generic.List<(string, long)>();
		if (TryGetAbiVersion() is null)
		{
			return counters;
		}

		const uint Capacity = 64;
		var values = new long[Capacity];
		var names = new byte[Capacity * IntrospectStride];
		uint count = RefiiHostGetPerfSnapshots(values, names, IntrospectStride, Capacity);
		for (int i = 0; i < count; ++i)
		{
			counters.Add((SlotString(names, i, IntrospectStride), values[i]));
		}

		return counters;
	}

	/// <summary>A message on the Tracy timeline. No-op in unprofiled builds.</summary>
	public static void TraceMessage(string text)
	{
		if (TryGetAbiVersion() is not null && !string.IsNullOrEmpty(text))
		{
			RefiiHostTraceMessage(text);
		}
	}

	/// <summary>A named Tracy zone; dispose ends it. Zero-cost when no profiler is attached.</summary>
	public readonly struct TraceZone : System.IDisposable
	{
		private readonly ulong _zone;
		public TraceZone(string name) =>
			_zone = TryGetAbiVersion() is not null ? RefiiHostTraceZoneBegin(name) : 0;
		public void Dispose()
		{
			if (_zone != 0)
			{
				RefiiHostTraceZoneEnd(_zone);
			}
		}
	}

	/// <summary>
	/// Brings the profiler up. True when it is running and a profiler may connect.
	/// </summary>
	/// <remarks>
	/// REQUIRED BEFORE ANY ZONE MEANS ANYTHING: the runtime is built with
	/// `TRACY_MANUAL_LIFETIME`, so the client is inert until it is started explicitly. With
	/// `TRACY_ON_DEMAND` also set it collects nothing until the game's own in-process capture
	/// connects, so starting it costs its idle threads and no more.
	/// </remarks>
	public static bool TraceStartup() =>
		TryGetAbiVersion() is not null && RefiiHostTraceStartup() != 0;

	/// <summary>Opens a profiler zone by name, or 0 when the bridge is not up.</summary>
	/// <remarks>
	/// The loose pair behind <see cref="Refii.Core.Engine_FramePhases.ZoneBegin"/>. `TraceZone`
	/// stays for a call site that wants a `using` and nothing else.
	/// </remarks>
	public static ulong TraceZoneBegin(string name) =>
		TryGetAbiVersion() is not null ? RefiiHostTraceZoneBegin(name) : 0UL;

	/// <summary>
	/// False once a watchdog export proved missing from the loaded bridge: the feeds go quiet for
	/// the rest of the run instead of throwing every frame. A diagnostic never takes the game down.
	/// </summary>
	private static bool _watchdogUsable = true;

	/// <remarks>
	/// On the library's own version, not <see cref="TryGetAbiVersion"/>: that refuses once the
	/// session gives up on the guest, and the main thread is still drawing frames then. Gated on it,
	/// the stamp stopped with a failed boot and the watchdog reported a stall every 30 s over a
	/// game that was showing its reason for stopping.
	/// </remarks>
	private static bool WatchdogReady =>
		_watchdogUsable && TryGetRawAbiVersion() is { } version && version == ExpectedAbiVersion;

	private static void WatchdogMissing(EntryPointNotFoundException e)
	{
		_watchdogUsable = false;
		GD.PushWarning($"[hang-watchdog] off for this run: the bridge lacks its exports ({e.Message})");
	}

	/// <summary>The main thread's per-frame stamp; the first call starts the watchdog.</summary>
	public static void FrameAlive(long frame)
	{
		if (!WatchdogReady)
		{
			return;
		}

		try
		{
			RefiiHostFrameAlive((ulong)frame);
		}
		catch (EntryPointNotFoundException e)
		{
			WatchdogMissing(e);
		}
	}

	/// <summary>Registers a frame-phase name; its index (1-based), or 0 when the table is full or the bridge is down.</summary>
	public static uint RegisterFramePhase(string name)
	{
		if (!WatchdogReady)
		{
			return 0u;
		}

		try
		{
			return RefiiHostRegisterFramePhase(name);
		}
		catch (EntryPointNotFoundException e)
		{
			WatchdogMissing(e);
			return 0u;
		}
	}

	/// <summary>The main thread entered the phase with this registered index.</summary>
	public static void SetFramePhase(uint index)
	{
		if (index == 0u || !WatchdogReady)
		{
			return;
		}

		try
		{
			RefiiHostSetFramePhase(index);
		}
		catch (EntryPointNotFoundException e)
		{
			WatchdogMissing(e);
		}
	}

	/// <summary>
	/// The host's log file, stated once so a hang report can name it. The watchdog never takes
	/// a per-print feed: Godot's logger chain dispatches into a managed Logger through the C#
	/// glue, which looks StringNames up — a hang vector on the StringName mutex.
	/// </summary>
	public static void SetHostLogPath(string path)
	{
		if (!WatchdogReady)
		{
			return;
		}

		try
		{
			RefiiHostSetHostLogPath(path);
		}
		catch (EntryPointNotFoundException e)
		{
			WatchdogMissing(e);
		}
	}

	/// <summary>What the watchdog has written this run, or null when the bridge is down.</summary>
	public static (uint Reports, string LastPath, double LastStallSeconds, bool Stalled)? HangReport()
	{
		if (!WatchdogReady)
		{
			return null;
		}

		var path = new byte[4096];
		try
		{
			uint reports = RefiiHostHangReport(path, (uint)path.Length, out double seconds, out int stalled);
			return (reports, Decode(path), seconds, stalled != 0);
		}
		catch (EntryPointNotFoundException e)
		{
			WatchdogMissing(e);
			return null;
		}
	}

	public static void TraceZoneEnd(ulong zone)
	{
		if (zone != 0UL)
		{
			RefiiHostTraceZoneEnd(zone);
		}
	}

	public static void TracePlot(string name, double value)
	{
		if (TryGetAbiVersion() is not null)
		{
			RefiiHostTracePlot(name, value);
		}
	}

	/// <summary>
	/// One frame of Godot's GPU pass timestamps onto the Tracy timeline, as GPU zones and
	/// per-pass plots. The sink behind <see cref="Refii.Core.Engine_GpuPasses.Sink"/>;
	/// <paramref name="packedNames"/> is <paramref name="count"/> entries of
	/// <paramref name="nameStride"/> bytes; the GPU times are nanoseconds.
	/// </summary>
	public static void TraceGpuPasses(byte[] packedNames, uint nameStride, long[] cpuTimes, long[] gpuNs, int count)
	{
		if (count >= 2 && TryGetAbiVersion() is not null)
		{
			RefiiHostTraceGpuPasses(packedNames, nameStride, cpuTimes, gpuNs, (uint)count);
		}
	}

	/// <summary>Which heap owns an address and its protection — the pointer-validity check.</summary>
	public static (uint HeapBase, uint HeapSize, uint PageSize, uint Protect)? HeapLookup(uint addr)
	{
		if (TryGetAbiVersion() is null || !IsGuestUp)
		{
			return null;
		}

		if (RefiiHostHeapLookup(addr, out uint heapBase, out uint heapSize, out uint page,
				out uint protect) == 0)
		{
			return null;
		}

		return (heapBase, heapSize, page, protect);
	}

	/// <summary>One deliberate guest word write. Refused on unwritable or untracked pages.</summary>
	public static bool Poke(uint addr, uint value) =>
		TryGetAbiVersion() is not null && IsGuestUp && RefiiHostPoke(addr, value) != 0;

	/// <summary>Installs the remaster hook on guest <c>CAugmentationComponent</c> locomotion check (<c>sub_825A0098</c>)
	/// so weapon sparkles and augmentation effects remain active while walking and running.</summary>
	public static bool InstallWeaponAugmentHook() =>
		TryGetAbiVersion() is not null && IsGuestUp && (LegacyBridge?.InstallWeaponAugmentHook() ?? 0u) != 0;

	/// <summary>Arms a recording probe on a guest function start. Slot, or a negative refusal:
	/// -1 all slots used, -2 not a recompiled function start, -3 no runtime.</summary>
	public static int ProbeSet(uint addr) =>
		TryGetAbiVersion() is null || !IsGuestUp ? -3 : RefiiHostProbeSet(addr);

	public static bool ProbeClear(int slot) =>
		TryGetAbiVersion() is not null && RefiiHostProbeClear(slot) != 0;

	public readonly record struct ProbeState(
		uint Addr, ulong Hits, uint LastLr, ulong[] LastArgs);

	public static ProbeState? ProbeRead(int slot)
	{
		if (TryGetAbiVersion() is null)
		{
			return null;
		}

		var args = new ulong[6];
		if (RefiiHostProbeRead(slot, out uint addr, out ulong hits, out uint lastLr, args,
				(uint)args.Length) == 0)
		{
			return null;
		}

		return new ProbeState(addr, hits, lastLr, args);
	}

	/// <summary>Arms a one-shot snapshot of the device constant shadows on a probe's next return.</summary>
	public static bool ProbeSnapshotArm(int slot)
	{
		return TryNative(() => TryGetAbiVersion() is not null && RefiiHostProbeSnapshotArm(slot) != 0, false);
	}

	/// <summary>The snapshot: VS c0..c255 then PS c0..c255 (2048 floats), or null before one is taken.</summary>
	public static float[]? ProbeSnapshotRead(int slot)
	{
		var values = new float[2048];
		try
		{
			return TryGetAbiVersion() is not null && RefiiHostProbeSnapshotRead(slot, values, (uint)values.Length) != 0
				? values
				: null;
		}
		catch (EntryPointNotFoundException)
		{
			return null;
		}
	}

	/// <summary>The last debug-call/debug-lua outcome the tick pump recorded, with the
	/// sequence number a poster compares to know its own call finished.</summary>
	public static (ulong Seq, uint Addr, ulong R3, string Note)? DebugCallResult()
	{
		if (TryGetAbiVersion() is null)
		{
			return null;
		}

		var note = new byte[192];
		RefiiHostGetDebugCallResult(out ulong seq, out uint addr, out ulong r3, note,
			(uint)note.Length);
		return (seq, addr, r3, Decode(note));
	}

	/// <summary>
	/// The guest arena's identity for OUT-OF-PROCESS readers: the shared-memory object backing
	/// all of guest memory (bare name — /dev/shm/&lt;name&gt; on Linux, Local\&lt;name&gt; on
	/// Windows) and the host virtual base its views are mapped at (what ReadProcessMemory
	/// needs). Published into the handshake so a FROZEN run — the one state the debug channel
	/// cannot answer from — can still be read.
	/// </summary>
	public static (string Name, ulong Membase)? GetGuestArenaInfo()
	{
		if (TryGetAbiVersion() is null || !IsGuestUp)
		{
			return null;
		}

		var name = new byte[256];
		if (RefiiHostGetGuestArenaInfo(name, (uint)name.Length, out ulong membase) == 0)
		{
			return null;
		}

		return (Decode(name), membase);
	}

	/// <summary>
	/// The guest game loop's own fixed-step arithmetic — whether it is ticking, and if not, why.
	/// A spin sample at <c>0x82277348</c> is the ordinary "no tick is due yet" yield of a 15 Hz
	/// pacer and says nothing about health; <see cref="SimTime"/> is what separates the cases,
	/// because `rex_lhGameLoop_Tick` rewrites <c>game+0x110</c> on EVERY iteration including the
	/// yielding arm, so a live thread with a frozen sim time means the clock stopped.
	/// <see cref="Completed"/> is read from the record the frame-sync index names; the word at
	/// 0x83497124 is a 0/1 slot selector, not a completion count.
	/// </summary>
	public readonly record struct GameLoopPacer(
		uint Game, bool SimulationGate, bool WorldGate, uint QuitByte,
		uint Presented, uint Completed, uint SyncSlot, uint ReaderLock,
		double SimTime, double TimebaseEpoch, double TimebaseTicksPerSecond,
		uint GuiRegisteredPlayers = 0, uint GuiUpdateEnabled = 0, uint GuiDoStringWindow = 0,
		double HudPresentationTime = 0.0, double ScreenPresentationTime = 0.0)
	{
		/// <summary>True once the walk found a game object at all.</summary>
		public bool Known => Game != 0;

		/// <summary>Frames presented and not yet completed — the term the render deadline grows by.</summary>
		public int InFlight => (int)(Presented - Completed);
	}

	/// <summary>Reads the game loop's pacer. See <see cref="GameLoopPacer"/>.</summary>
	public static GameLoopPacer GetGameLoopPacer()
	{
		if (TryGetAbiVersion() is null || !IsGuestUp)
		{
			return default;
		}

		var words = new uint[11];
		var values = new double[5];
		uint game;
		try
		{
			game = LegacyBridge?.GetGameLoopPacer(
				words, (uint)words.Length, values, (uint)values.Length) ?? 0u;
		}
		catch (EntryPointNotFoundException)
		{
			return default;
		}

		return new GameLoopPacer(
			game, words[1] != 0u, words[2] != 0u, words[7],
			words[3], words[5], words[4], words[6],
			values[0], values[1], values[2],
			words[8], words[9], words[10], values[3], values[4]);
	}


	[DllImport(Library)]
	private static extern uint RefiiHostPeek(uint addr, [Out] uint[] outWords, uint count);

	[DllImport(Library)]
	private static extern uint RefiiHostGetGuestThreads(
		[Out] uint[] outTids, [Out] uint[] outFlags, [Out] int[] outPriority, [Out] uint[] outCpu,
		[Out] uint[] outR1, [Out] uint[] outLr, [Out] byte[] outNames, uint nameStride,
		uint capacity);

	[DllImport(Library)]
	private static extern uint RefiiHostGuestBacktrace(uint tid, [Out] uint[] outFrames,
		uint capacity);

	[DllImport(Library)]
	private static extern uint RefiiHostGetKernelObjects(
		[Out] uint[] outHandles, [Out] uint[] outTypes, [Out] byte[] outNames, uint nameStride,
		uint capacity, out uint total);

	[DllImport(Library)]
	private static extern uint RefiiHostGetPerfCounters(
		[Out] long[] outValues, [Out] byte[] outNames, uint nameStride, uint capacity);

	[DllImport(Library)]
	private static extern uint RefiiHostGetKernelExports(
		uint first, uint onlyUnimplemented, [Out] uint[] outOrdinals, [Out] uint[] outFlags,
		[Out] byte[] outNames, uint nameStride, uint capacity, out uint total);

	[DllImport(Library)]
	private static extern int RefiiHostGetCvarCount();

	[DllImport(Library)]
	private static extern uint RefiiHostGetCvarInfo(
		uint index, [Out] byte[] outName, uint nameCapacity, [Out] byte[] outValue,
		uint valueCapacity, [Out] byte[] outDefault, uint defaultCapacity,
		[Out] byte[] outCategory, uint categoryCapacity, out uint type, out uint lifecycle,
		out uint flags);

	[DllImport(Library)]
	private static extern uint RefiiHostSetCvar([MarshalAs(UnmanagedType.LPUTF8Str)] string name, [MarshalAs(UnmanagedType.LPUTF8Str)] string value);

	[DllImport(Library)]
	private static extern uint RefiiHostVfsResolve(
		string guestPath, [Out] byte[] outAbsolute, uint absoluteCapacity, [Out] byte[] outLink,
		uint linkCapacity, out ulong size, out uint attributes);

	[DllImport(Library)]
	private static extern uint RefiiHostGetGuestSockets(
		[Out] uint[] outHandles, [Out] uint[] outPorts, [Out] ulong[] outNative, uint capacity);

	[DllImport(Library)]
	private static extern uint RefiiHostGetGuestArenaInfo(
		[Out] byte[] outName, uint nameCapacity, out ulong membase);

	[DllImport(Library)]
	private static extern void RefiiHostFrameMark();

	[DllImport(Library)]
	private static extern uint RefiiHostGetPerfSnapshots(
		[Out] long[] outValues, [Out] byte[] outNames, uint nameStride, uint capacity);

	[DllImport(Library)]
	private static extern void RefiiHostTraceMessage([MarshalAs(UnmanagedType.LPUTF8Str)] string text);

	[DllImport(Library)]
	private static extern int RefiiHostTraceStartup();

	[DllImport(Library)]
	private static extern ulong RefiiHostTraceZoneBegin([MarshalAs(UnmanagedType.LPUTF8Str)] string name);

	[DllImport(Library)]
	private static extern void RefiiHostTraceZoneEnd(ulong zone);

	[DllImport(Library)]
	private static extern void RefiiHostTracePlot([MarshalAs(UnmanagedType.LPUTF8Str)] string name, double value);

	[DllImport(Library)]
	private static extern void RefiiHostTraceGpuPasses(
		byte[] names, uint nameStride, long[] cpuUs, long[] gpuUs, uint count);

	[DllImport(Library)]
	private static extern void RefiiHostFrameAlive(ulong frame);

	[DllImport(Library)]
	private static extern uint RefiiHostRegisterFramePhase([MarshalAs(UnmanagedType.LPUTF8Str)] string name);

	[DllImport(Library)]
	private static extern void RefiiHostSetFramePhase(uint index);

	[DllImport(Library)]
	private static extern void RefiiHostSetHostLogPath([MarshalAs(UnmanagedType.LPUTF8Str)] string path);

	[DllImport(Library)]
	private static extern uint RefiiHostHangReport(
		[Out] byte[] outPath, uint pathCapacity, out double lastStallSeconds, out int stalled);

	[DllImport(Library)]
	private static extern uint RefiiHostHeapLookup(
		uint addr, out uint heapBase, out uint heapSize, out uint pageSize, out uint protect);

	[DllImport(Library)]
	private static extern uint RefiiHostPoke(uint addr, uint value);

	[DllImport(Library)]
	private static extern int RefiiHostProbeSet(uint addr);

	[DllImport(Library)]
	private static extern uint RefiiHostProbeClear(int slot);

	[DllImport(Library)]
	private static extern uint RefiiHostProbeSnapshotArm(int slot);

	[DllImport(Library)]
	private static extern uint RefiiHostProbeSnapshotRead(int slot, [Out] float[] outValues, uint capacity);

	[DllImport(Library)]
	private static extern uint RefiiHostProbeRead(
		int slot, out uint addr, out ulong hits, out uint lastLr, [Out] ulong[] outArgs,
		uint argsCapacity);

	[DllImport(Library)]
	private static extern uint RefiiHostGetDebugCallResult(
		out ulong seq, out uint addr, out ulong r3, [Out] byte[] outNote, uint noteCapacity);

}
