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
	private static readonly ByteStrings LevelNames = new(Encoding.UTF8);

	/// <summary>Sparse P4A/P4.1 lifecycle event emitted by C++ <c>StaticWorldState</c>.</summary>
	public enum StaticWorldEventKind : byte
	{
		LayerStateChanged = 1,
		DeadEntityChanged = 2,
		EntityBecameDynamic = 3,
		StaticAppearanceChanged = 4,
		StaticZoneResolved = 5,
		ResyncBegin = 6,
		ResyncDone = 7,
	}

	/// <summary>Compact 48-byte native static world event struct (ABI 254+).</summary>
	[StructLayout(LayoutKind.Sequential)]
	public struct StaticWorldEvent
	{
		public byte Kind;
		public byte Flags;
		public ushort Reserved;
		public uint EntityAddr;
		public ulong RecordUid;
		public uint RecordHash;
		public uint Param0;
		public uint Param1;
		public uint Param2;
		public uint Param3;
		public uint Param4;
		public ulong Reserved64;
	}

	/// <summary>Drains queued sparse P4A static world events into <paramref name="scratch"/>.</summary>
	public static int DrainStaticWorldEvents(StaticWorldEvent[] scratch)
	{
		if (scratch is null || scratch.Length == 0 || TryGetAbiVersion() is null)
		{
			return 0;
		}

		return (int)RefiiHostDrainStaticWorldEvents(scratch, (uint)scratch.Length);
	}

	/// <summary>Clears native P4A static world tracking state during region teardown.</summary>
	public static void ClearStaticWorldState()
	{
		if (TryGetAbiVersion() is null)
		{
			return;
		}

		RefiiHostClearStaticWorldState();
	}

	/// <summary>The guest's camera, in guest world space.</summary>
	public readonly record struct GuestCamera(
		Vector3 Position, Vector3 Up, Vector3 Forward, float HorizontalFov, bool Flag)
	{
		/// <summary>
		/// True when this is the engine's "no camera" default rather than a live one. There is
		/// no validity bit; the tell is the exact signature the guest writes when it has no
		/// camera — position zero, up +Z, forward +Y, 1.2217305 rad (70°).
		/// </summary>
		public bool IsDefault =>
			Position == Vector3.Zero && Up == new Vector3(0f, 0f, 1f) &&
			Forward == new Vector3(0f, 1f, 0f) && Mathf.IsEqualApprox(HorizontalFov, 1.2217305f);

		/// <summary>
		/// The VERTICAL field of view in degrees, for Godot. The guest stores a HORIZONTAL fov,
		/// and both of its aspect branches collapse to the same vertical angle, so widescreen
		/// widens horizontally only and this needs no aspect input.
		/// </summary>
		public float VerticalFovDegrees =>
			Mathf.RadToDeg(2f * Mathf.Atan(0.75f * Mathf.Tan(HorizontalFov * 0.5f)));
	}

	private static readonly float[] _statedCamera = new float[11];

	/// <summary>
	/// States the camera the shell draws back to the title's bridge, in the guest's block layout,
	/// for the hooks that read it natively (Fable 3's mouse look and <c>Refii.fov</c>).
	/// </summary>
	public static void StateCamera(GuestCamera camera)
	{
		if (TryGetAbiVersion() is null)
		{
			return;
		}

		float[] v = _statedCamera;
		(v[0], v[1], v[2]) = (camera.Position.X, camera.Position.Y, camera.Position.Z);
		(v[3], v[4], v[5]) = (camera.Up.X, camera.Up.Y, camera.Up.Z);
		(v[6], v[7], v[8]) = (camera.Forward.X, camera.Forward.Y, camera.Forward.Z);
		v[9] = camera.HorizontalFov;
		v[10] = camera.Flag ? 1f : 0f;
		RefiiHostStateCamera(v);
	}

	/// <summary>
	/// States the screen and the views drawn this frame to the title's bridge
	/// (<see cref="Refii.Camera.Engine_CameraViews.Words"/>, src/runtime/include/core/camera_views.h), for the
	/// camera mod API's read calls on the guest thread.
	/// </summary>
	public static void StateCameraViews(float[] words)
	{
		if (TryGetAbiVersion() is null)
		{
			return;
		}

		RefiiHostStateCameraViews(words, (uint)words.Length);
	}

	private static readonly float[] _cameraOffset = new float[7];

	/// <summary>
	/// The display offset a mod stated for <paramref name="player"/> (camera_offset): right, up, back in
	/// metres along the drawn camera's axes, then yaw, pitch, roll and fov in degrees; null with none.
	/// </summary>
	public static float[]? GetCameraOffset(int player)
	{
		if (TryGetAbiVersion() is null || RefiiHostGetCameraOffset(player, _cameraOffset) == 0)
		{
			return null;
		}

		return _cameraOffset;
	}

	/// <summary>
	/// The camera statements after sequence <paramref name="after"/>, oldest first, into
	/// <paramref name="words"/> (<see cref="Refii.Camera.Engine_CameraStatements.RecordWords"/> words
	/// each); returns how many records were written. 0 without a bridge.
	/// </summary>
	public static uint GetCameraStatements(uint after, uint[] words)
	{
		uint capacity = (uint)(words.Length / Refii.Camera.Engine_CameraStatements.RecordWords);
		if (capacity == 0u || TryGetAbiVersion() is null)
		{
			return 0u;
		}

		return RefiiHostGetCameraStatements(after, words, capacity);
	}

	/// <summary>
	/// The two players' live entity addresses (key 1 and key 2: the entity manager's own slots first, the player map second), 0 for
	/// a slot that has no entity. ABI 133 — so the entity feed can name player two's rig.
	/// </summary>
	public static (uint One, uint Two) CoopPlayerEntities()
	{
		if (TryGetAbiVersion() is null || !IsGuestUp)
		{
			return (0u, 0u);
		}

		RefiiHostGetCoopPlayerEntities(out uint one, out uint two);
		return (one, two);
	}

	/// <summary>The engine-preloading gate state 7 of CmdLevelChange_Update polls.</summary>
	public readonly record struct RenderFence(
		uint Manager, double Submitted, double Deadline, bool Busy,
		uint ViewCursor, uint ViewSubmitted, uint PreloadState, uint TextureResidency,
		uint PreloadFlag)
	{
		/// <summary>
		/// What <c>sub_82387B38</c> (the guest's own <c>IsEnginePreLoading</c>) answers. The
		/// level load only advances past state 7 when this is false.
		/// </summary>
		public bool BlocksLevelLoad => Submitted <= Deadline || Busy;

		/// <summary>
		/// Which producer is holding the flag, in words. The flag itself carries no state — it
		/// is <c>byte_83496E20</c> re-copied every render-thread iteration — so "busy" alone
		/// names nothing.
		/// </summary>
		public string Holder =>
			ViewCursor == 0xFFFFFFFFu && ViewSubmitted == 0xFFFFFFFFu
				? "STALE — no view submitted, so nothing is recomputing the flag"
				: PreloadState is >= 1 and <= 4
					? $"resource preload (state {PreloadState})"
					: TextureResidency != 0
						? "streamed-texture residency"
						: PreloadFlag != 0
							? "scene walk (self-limiting) or a producer we cannot see"
							: "nothing — the mirror at +600 disagrees with 0x83496E20";
	}

	/// <summary>One command-stream ring: the four numbers that decide whether a reserve blocks.</summary>
	public readonly record struct SceneStream(
		uint Object, uint Capacity, uint WriteCursor, uint WriteConsumed,
		uint ReaderConsumed, uint LastRead)
	{
		/// <summary>
		/// sub_8222ABE0's own condition: it spins while the reader is at or ahead of the
		/// writer AND the write would cross it.
		/// </summary>
		public bool WouldBlock(uint bytes) =>
			ReaderConsumed >= WriteCursor && WriteCursor + bytes > ReaderConsumed;
	}

	/// <summary>
	/// The level the guest is standing in. <see cref="Key"/> is the guest's FNV-1 hash of
	/// lowercase "world/level" at Level+0xB4 — one aligned dword, the value to compare frame to
	/// frame, changing on exactly the transitions that reload a level.
	/// </summary>
	public readonly record struct CurrentLevel(
		string World, string Level, string Entrance, uint Key);

	/// <summary>
	/// <c>GetCurrentLevel</c> — where the guest actually is, or null when no level is standing
	/// (also before the first load, and during a transition). Use this, not
	/// <see cref="GetStartLevel"/>, to notice a level change: the start globals are written only
	/// by game-START paths, while a door, a teleporter, fast travel and `World.LoadLevel` all
	/// put their destination on the CmdLevelChange command object and touch no global.
	/// </summary>
	/// <summary>
	/// A level change the guest has queued, as its own command describes it.
	/// <see cref="State"/> is the command's state word (1..9, never 0); the entity teardown
	/// happens at state 2, so state >= 2 is the moment a host may free its scene. When
	/// <see cref="FullLoad"/> is false the guest tears NOTHING down — it is a reposition inside
	/// the resident level — so freeing a scene on it rebuilds a region still loaded.
	/// </summary>
	public readonly record struct LevelChange(
		string World, string Level, string Entrance, uint State, uint TravelType, bool FullLoad);

	/// <summary>
	/// <c>GetLevelChange</c> — the level change in flight, or null when none is. Prefer it to
	/// the falling edge of <see cref="WorldIsReady"/> for deciding when to take a world down:
	/// that byte is not cleared until state 3, after the blocking load has returned, while the
	/// entities were freed back in state 2.
	/// </summary>
	/// <summary>
	/// Holds the guest in its own loading screen while Godot builds a region, by answering its
	/// renderer's "IsEnginePreLoading" from state 7 of the level-change command. MUST BE CLEARED
	/// on every path that leaves a build, success or failure, or the guest parks at state 7.
	/// </summary>
	public static void SetWorldBuildPending(bool pending)
	{
		if (TryGetAbiVersion() is null)
		{
			return;
		}

		RefiiHostSetWorldBuildPending(pending ? 1u : 0u);
	}

	/// <summary>
	/// Says that the main thread has looked for a load the guest states, or, with
	/// <paramref name="looking"/> false, that it will not look again. A guest on its own thread asks
	/// "IsEnginePreLoading" once and goes on when the answer is 0, so it must not be answered before
	/// the look that would have raised <see cref="SetWorldBuildPending"/>. While such an ask waits,
	/// the level reads kept for this guest frame are dropped: they may be older than the ask.
	/// Never called where the guest is stepped on the main thread, which cannot look while it waits.
	/// </summary>
	public static void NoteWorldLook(bool looking)
	{
		if (TryGetAbiVersion() is null)
		{
			return;
		}

		if (RefiiHostNoteWorldLook(looking ? 1u : 0u) != 0u)
		{
			_levelChangeFrame = 0u;
			_currentLevelFrame = 0u;
		}
	}

	/// <summary>
	/// Whether the guest's world is activated and populated — `World+0xA8`, set by the entity
	/// activator and cleared by the world teardown, and the one signal both load paths write
	/// (travel from level-change state 5, load-from-save from its own state 2). Prefer this to
	/// <see cref="WorldIsReady"/>, which boots as true and is only set at the terminal state,
	/// behind render-fence and loading-screen gates a headless host may never satisfy.
	/// </summary>
	public static bool WorldIsActive()
	{
		if (TryGetAbiVersion() is null || !IsGuestUp)
		{
			return false;
		}

		long frame = Refii.Core.Engine_FramePhases.FrameIndex;
		if (frame == _worldIsActiveFrame)
		{
			return _worldIsActiveCached;
		}

		_worldIsActiveCached = RefiiHostWorldIsActive() != 0;
		_worldIsActiveFrame = frame;
		return _worldIsActiveCached;
	}

	/// <summary>
	/// The gameflow command queue as text — what is actually in it, for when a walk of it comes
	/// back empty and the alternative is another guess at the layout.
	/// </summary>
	public static string DescribeGameFlowQueue()
	{
		if (TryGetAbiVersion() is null)
		{
			return "bridge unavailable";
		}

		var text = new byte[512];
		return RefiiHostDescribeGameFlowQueue(text, (uint)text.Length) == 0
			? "unreadable"
			: Decode(text);
	}

	/// <summary>
	/// Name scratch for the per-frame level polls below: three 128-byte names each, kept rather
	/// than allocated per call (the trace put them near the top of the host's steady churn).
	/// Cleared before each call so a shorter name never reads a stale tail. Main thread only,
	/// like every other kept buffer in this file.
	/// </summary>
	private static uint _levelChangeFrame;
	private static LevelChange? _cachedLevelChange;
	private static uint _currentLevelFrame;
	private static CurrentLevel? _cachedCurrentLevel;

	public static LevelChange? GetLevelChange()
	{
		if (TryGetAbiVersion() is null)
		{
			return null;
		}

		uint frame = Engine_GuestFrame.Frame;
		if (frame != 0u && frame == _levelChangeFrame)
		{
			return _cachedLevelChange;
		}

		byte[] world = _levelWorld ??= new byte[128];
		byte[] level = _levelLevel ??= new byte[128];
		byte[] entrance = _levelEntrance ??= new byte[128];
		System.Array.Clear(world);
		System.Array.Clear(level);
		System.Array.Clear(entrance);
		if (RefiiHostGetLevelChange(world, level, entrance, (uint)level.Length,
				out uint state, out uint travel, out uint fullLoad) == 0)
		{
			_cachedLevelChange = null;
			_levelChangeFrame = frame;
			return null;
		}

		_cachedLevelChange = new LevelChange(
			DecodeLevelName(world), DecodeLevelName(level), DecodeLevelName(entrance), state, travel, fullLoad != 0);
		_levelChangeFrame = frame;
		return _cachedLevelChange;
	}

	private static string DecodeLevelName(byte[] buffer)
	{
		int length = System.Array.IndexOf(buffer, (byte)0);
		return LevelNames.Get(buffer, 0, length < 0 ? buffer.Length : length);
	}

	private static byte[]? _levelWorld;

	private static byte[]? _levelLevel;

	private static byte[]? _levelEntrance;

	private static byte[]? _currentWorld;

	private static byte[]? _currentLevel;

	private static byte[]? _currentEntrance;

	public static CurrentLevel? GetCurrentLevel()
	{
		if (TryGetAbiVersion() is null)
		{
			return null;
		}

		uint frame = Engine_GuestFrame.Frame;
		if (frame != 0u && frame == _currentLevelFrame)
		{
			return _cachedCurrentLevel;
		}

		byte[] world = _currentWorld ??= new byte[128];
		byte[] level = _currentLevel ??= new byte[128];
		byte[] entrance = _currentEntrance ??= new byte[128];
		System.Array.Clear(world);
		System.Array.Clear(level);
		System.Array.Clear(entrance);
		if (RefiiHostGetCurrentLevel(world, level, entrance, (uint)level.Length, out uint key) == 0)
		{
			_cachedCurrentLevel = null;
			_currentLevelFrame = frame;
			return null;
		}

		_cachedCurrentLevel = new CurrentLevel(
			DecodeLevelName(world), DecodeLevelName(level), DecodeLevelName(entrance), key);
		_currentLevelFrame = frame;
		return _cachedCurrentLevel;
	}

	private static readonly byte[] _startScenarioScratch = new byte[128];
	private static readonly byte[] _activeScenarioScratch = new byte[128];

	/// <summary>
	/// The scenario the guest starts in, or null when it has not stated one yet — this is what
	/// picks the map. The guest builds
	/// <c>Data\Worlds\&lt;World&gt;\&lt;Level&gt;\&lt;Scenario&gt;\&lt;Scenario&gt;.list</c> and loads every
	/// heightfield it names, so the level name alone cannot choose between scenarios.
	/// </summary>
	public static string? GetStartScenario()
	{
		System.Array.Clear(_startScenarioScratch, 0, _startScenarioScratch.Length);
		return RefiiHostGetStartScenario(_startScenarioScratch, (uint)_startScenarioScratch.Length) == 0
			? null
			: Decode(_startScenarioScratch);
	}

	/// <summary>
	/// The scenario the guest is ACTUALLY in, or null when no level is loaded.
	///
	/// Prefer this over <see cref="GetStartScenario"/>: `Layers.ActivateScenario` rewrites it
	/// and reloads the level, so the start value goes stale the moment a quest advances.
	/// </summary>
	public static string? GetActiveScenario()
	{
		System.Array.Clear(_activeScenarioScratch, 0, _activeScenarioScratch.Length);
		return RefiiHostGetActiveScenario(_activeScenarioScratch, (uint)_activeScenarioScratch.Length) == 0
			? null
			: Decode(_activeScenarioScratch);
	}

	/// <summary>
	/// FNV-1 hashes of the layers the guest has explicitly DEACTIVATED — worldMgr+72. This is
	/// the gate, NOT <see cref="GetActiveLayers"/>: `sub_823662C8` reads a container per the
	/// layer's `load` attribute — `AlwaysOn` consults neither list, `InitiallyOn` spawns iff
	/// ABSENT from +72, anything else spawns iff PRESENT in +60 — and the props build emits only
	/// the first two. Both lists are empty on a new game, so gating on the activated list would
	/// hide every `InitiallyOn` layer. Returns null, not empty, when the native library predates
	/// ABI 55; empty is a real answer meaning nothing is deactivated.
	/// </summary>
	/// <summary>
	/// FNV-1 hashes of the layers the guest has explicitly ACTIVATED — worldMgr+60. Diagnostic
	/// only; the gate is <see cref="GetDeactivatedLayers"/>. The hash is over the layer name's
	/// EXACT bytes: no lowercasing, no separator normalisation, unlike the world+level key.
	/// </summary>
	private static uint[]? _layerScratch;

	public static uint[] GetActiveLayers()
	{
		if (TryGetAbiVersion() is null)
		{
			return System.Array.Empty<uint>();
		}

		uint[] hashes = _layerScratch ??= new uint[256];
		uint count = RefiiHostGetActiveLayers(hashes, (uint)hashes.Length);
		if (count == 0)
		{
			return System.Array.Empty<uint>();
		}

		int exact = (int)System.Math.Min(count, (uint)hashes.Length);
		var result = new uint[exact];
		System.Array.Copy(hashes, result, exact);
		return result;
	}

	/// <summary>
	/// Adds the mouse's camera turn since the last post — degrees at the profile's middle camera
	/// sensitivity, right and up positive. The guest hands all of it to the local player's active
	/// camera, through that camera's own ProcessGameAction, and the camera turns it whole in its
	/// next update.
	/// </summary>
	public static void PostMouseLook(float yawDegrees, float pitchDegrees)
	{
		if (TryGetAbiVersion() is null || !IsGuestUp)
		{
			return;
		}

		RefiiHostPostMouseLook(yawDegrees, pitchDegrees);
	}

	/// <summary>
	/// States whether the mouse is the player's look device (the device switch). While it is, the
	/// guest's camera it drives keeps its heading as the hero moves and a target lock takes the mouse
	/// as flicks between targets; a pad keeps the shipped camera. Once per frame.
	/// </summary>
	public static void SetMouseLookDevice(bool mouse)
	{
		if (TryGetAbiVersion() is null || !IsGuestUp)
		{
			return;
		}

		RefiiHostSetMouseLookDevice(mouse ? 1 : 0);
	}

	private static bool _lastHostAimActive;

	/// <summary>
	/// States or clears the host-authoritative ranged aim forward vector (unit vector in guest world
	/// space). Redundant inactive writes are suppressed once cleared.
	/// </summary>
	public static void SetHostAim(bool active, Vector3 guestForward)
	{
		if (!active && !_lastHostAimActive)
		{
			return;
		}

		if (TryGetAbiVersion() is null || !IsGuestUp)
		{
			_lastHostAimActive = false;
			return;
		}

		if (active && guestForward.IsFinite() && guestForward.LengthSquared() > 1e-8f)
		{
			RefiiHostSetHostAim(1, guestForward.X, guestForward.Y, guestForward.Z);
			_lastHostAimActive = true;
		}
		else
		{
			RefiiHostSetHostAim(0, 0f, 0f, 0f);
			_lastHostAimActive = false;
		}
	}

	/// <summary>The mouse's account as of the guest's last camera update; see <see cref="GetMouseLook"/>.</summary>
	/// <param name="Sequence">Odd while an update is between taking and stating.</param>
	/// <param name="Tick">The game tick (`game+0xFC`) of the last take.</param>
	/// <param name="Posted">Yaw posted, cumulative, in posted degrees — the same origin as <paramref name="Taken"/>.</param>
	/// <param name="Taken">Posted yaw the camera updates have taken, cumulative.</param>
	/// <param name="Absorbed">Yaw the camera turned for it, cumulative, in the camera's degrees, rightward.</param>
	/// <param name="PostedPitch">Pitch posted, cumulative, posted degrees, upward.</param>
	/// <param name="TakenPitch">Posted pitch the camera updates have taken, cumulative.</param>
	/// <param name="AbsorbedPitch">Pitch the camera turned for it, cumulative, its degrees, upward.</param>
	/// <param name="Factor">The camera's degrees of turn per posted degree.</param>
	/// <param name="Pivot">
	/// Where a turn not yet taken is drawn about: for <see cref="Refii.Core.Engine_MouseLook.ModeOrbit"/>
	/// X is the focus's distance along the level line of sight; for
	/// <see cref="Refii.Core.Engine_MouseLook.ModeAim"/> the point X metres along the camera's level
	/// forward, Y along its level right, Z up.
	/// </param>
	/// <param name="Mode">How a turn not yet taken is drawn (<see cref="Refii.Core.Engine_MouseLook"/> modes).</param>
	/// <param name="Flicks">Target switches the mouse handed to a target lock (flicks and wheel notches), run total.</param>
	/// <param name="PitchLimit">For the aim mode: the camera's elevation bound, degrees.</param>
	/// <param name="Aim">For the aim mode: the ranged aim object whose reticule turns with the view.</param>
	/// <param name="HeadGuest">For the aim mode: hero head pivot in guest world space.</param>
	/// <param name="Flags">Flag bits: bit 0 LookInverted, bit 1 HostAimApplied, bit 2 HasHead.</param>
	public readonly record struct MouseLookState(
		uint Sequence, uint Tick, double Posted, double Taken, double Absorbed,
		double PostedPitch, double TakenPitch, double AbsorbedPitch, float Factor,
		Vector3 Pivot, int Mode, uint Flicks, float PitchLimit, uint Aim,
		Vector3 HeadGuest = default, uint Flags = 0u)
	{
		/// <summary>The focus distance along the level line of sight (the orbit mode's pivot).</summary>
		public float PivotMetres => Pivot.X;

		public bool LookInverted => (Flags & 1u) != 0u;
		public bool HostAimApplied => (Flags & 2u) != 0u;
		public bool HasHead => (Flags & 4u) != 0u;
	}

	private const int MouseLookValues = 19;

	[ThreadStatic]
	private static double[]? _mouseLookScratch;

	/// <summary>The mouse's account as of the guest's last camera update, or null without a guest.</summary>
	public static MouseLookState? GetMouseLook()
	{
		if (TryGetAbiVersion() is null || !IsGuestUp)
		{
			return null;
		}

		// Read every frame by the camera and UI: one buffer per thread, overwritten completely by native.
		double[] v = _mouseLookScratch ??= new double[MouseLookValues];
		uint sequence = RefiiHostGetMouseLook(v, MouseLookValues);
		return new MouseLookState(
			sequence, (uint)v[0], v[1], v[2], v[3], v[4], v[5], v[6], (float)v[7],
			new Vector3((float)v[8], (float)v[9], (float)v[10]), (int)v[11], (uint)v[12],
			(float)v[13], (uint)v[14], new Vector3((float)v[15], (float)v[16], (float)v[17]),
			(uint)v[18]);
	}

	/// <summary>The live rings, empty slots dropped.</summary>
	public static List<SceneStream> GetSceneStreams()
	{
		if (LegacyBridge is null)
		{
			return new List<SceneStream>();
		}
		uint[] words = new uint[24];
		LegacyBridge.GetSceneStreams(words);

		var streams = new List<SceneStream>(4);
		for (int slot = 0; slot < 4; ++slot)
		{
			int at = slot * 6;
			if (words[at] == 0)
			{
				continue;
			}

			streams.Add(new SceneStream(words[at], words[at + 1], words[at + 2],
				words[at + 3], words[at + 4], words[at + 5]));
		}

		return streams;
	}

	/// <summary>
	/// The guest's own "the world is loaded and ready" byte — `game + 0x105`, cleared by
	/// `CmdLevelChange_Update` when the load begins and set when its nine-state machine
	/// finishes. Not the same as the loading screen coming down.
	/// </summary>
	public static bool WorldIsReady()
	{
		return TryNative(() => RefiiHostWorldIsReady() != 0, false);
	}

	private static uint[]? _fenceArms;

	/// <summary>
	/// The engine-preloading gate the level load waits on (state 7), or null when the chain did
	/// not resolve. The object is the guest's "3D Engine" and the predicate its own
	/// `IsEnginePreLoading`. `Deadline` is the render deadline barrier at +176, NOT a
	/// retired-frame count: standing still while `Submitted` climbs past it is the resting
	/// state. The arms say which of the three producers is holding the flag.
	/// </summary>
	public static RenderFence? GetRenderFence()
	{
		if (LegacyBridge is null)
		{
			return null;
		}
		_fenceArms ??= new uint[5];
		return LegacyBridge.GetRenderFence(out uint manager, out double submitted,
			out double deadline, out uint busy, _fenceArms) != 0
			? new RenderFence(manager, submitted, deadline, busy != 0,
				_fenceArms[0], _fenceArms[1], _fenceArms[2], _fenceArms[3], _fenceArms[4])
			: null;
	}

	[DllImport(Library)]
	private static extern void RefiiHostPostMouseLook(float yawDegrees, float pitchDegrees);

	[DllImport(Library)]
	private static extern void RefiiHostSetMouseLookDevice(int mouse);

	[DllImport(Library)]
	private static extern void RefiiHostSetHostAim(int active, float fwdX, float fwdY, float fwdZ);

	[DllImport(Library)]
	private static extern uint RefiiHostGetMouseLook(double[] outValues, uint count);

	[DllImport(Library)]
	private static extern uint RefiiHostGetCameraStatements(uint after, [Out] uint[] outWords, uint maxRecords);

	[DllImport(Library)]
	private static extern void RefiiHostStateCamera(float[] eleven);

	[DllImport(Library)]
	private static extern void RefiiHostStateCameraViews(float[] words, uint count);

	[DllImport(Library)]
	private static extern int RefiiHostGetCameraOffset(int player, [Out] float[] seven);

	[DllImport(Library)]
	private static extern uint RefiiHostGetCoopPlayerEntities(out uint one, out uint two);

	[DllImport(Library)]
	private static extern uint RefiiHostWorldIsReady();

	[DllImport(Library)]
	private static extern void RefiiHostSetWorldBuildPending(uint pending);

	[DllImport(Library)]
	private static extern uint RefiiHostNoteWorldLook(uint looking);

	[DllImport(Library)]
	private static extern uint RefiiHostDescribeGameFlowQueue(byte[] outText, uint capacity);

	[DllImport(Library)]
	private static extern uint RefiiHostWorldIsActive();

	[DllImport(Library)]
	private static extern uint RefiiHostGetLevelChange(
		byte[] world, byte[] level, byte[] entrance, uint capacity,
		out uint outState, out uint outTravelType, out uint outFullLoad);

	[DllImport(Library)]
	private static extern uint RefiiHostGetCurrentLevel(
		byte[] world, byte[] level, byte[] entrance, uint capacity, out uint outKey);

	[DllImport(Library)]
	private static extern int RefiiHostGetStartScenario(byte[] scenario, uint capacity);

	[DllImport(Library)]
	private static extern int RefiiHostGetActiveScenario(byte[] scenario, uint capacity);

	[DllImport(Library)]
	private static extern uint RefiiHostGetActiveLayers(uint[] outHashes, uint capacity);

	[DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
	private static extern uint RefiiHostDrainStaticWorldEvents(
		[Out] StaticWorldEvent[] outEvents, uint maxEvents);

	[DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
	private static extern void RefiiHostClearStaticWorldState();

	public static void SetViewportAspect(float aspect)
	{
		if (TryGetAbiVersion() is null)
		{
			return;
		}
		RefiiHostSetViewportAspect(aspect);
	}

	[DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
	private static extern void RefiiHostSetViewportAspect(float aspect);

	/// <summary>Publishes the mounted region's VFS-owned <c>.save</c> record hashes to native P4A tracking.</summary>
	public static void SetStaticOwnedRecords(uint[]? hashes) =>
		SetStaticOwnedRecords(hashes, null);

	/// <summary>
	/// Publishes the mounted region's VFS-owned <c>.save</c> record hashes and optional standing
	/// guest-space XYZ positions (<c>hashes.Length * 3</c> floats; <c>NaN</c> triplets skip
	/// initial-position comparison) to native P4A tracking.
	/// </summary>
	public static void SetStaticOwnedRecords(uint[]? hashes, float[]? guestPositionsXyz)
	{
		if (TryGetAbiVersion() is null)
		{
			return;
		}

		if (hashes is null || hashes.Length == 0)
		{
			RefiiHostSetStaticOwnedRecordsWithPositions(null, null, 0u);
			return;
		}

		float[]? positions = guestPositionsXyz is not null && guestPositionsXyz.Length >= hashes.Length * 3
			? guestPositionsXyz
			: null;
		RefiiHostSetStaticOwnedRecordsWithPositions(hashes, positions, (uint)hashes.Length);
	}

	[DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
	private static extern void RefiiHostSetStaticOwnedRecordsWithPositions(
		uint[]? recordHashes, float[]? guestPositionsXyz, uint count);

}
