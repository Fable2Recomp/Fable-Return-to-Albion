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
	/// <summary>One effect's transform AS THE GUEST STATED IT, keyed by particle instance.</summary>
	/// <remarks>
	/// Position and orientation arrive as four lanes each because which lane holds x is a
	/// property of the recompiler's VMX layout, not of the guest. They are named here only once
	/// compared against the walk; do not assume an order.
	/// </remarks>
	public readonly record struct GuestStatedFx(
		uint Instance, uint Sequence,
		float P0, float P1, float P2, float P3,
		float Q0, float Q1, float Q2, float Q3);

	private const int StatedFxWords = 10;

	private static uint[]? _statedFxWords;

	/// <summary>The transforms the guest has stated through the particle hooks this frame.</summary>
	public static int GetStatedFx(List<GuestStatedFx> into)
	{
		into.Clear();
		if (TryGetAbiVersion() is null || !IsGuestUp)
		{
			return 0;
		}

		uint[] words = _statedFxWords ??= new uint[StatedFxWords * 512];
		uint rows;
		try
		{
			rows = RefiiHostGetStatedFx(words, (uint)words.Length);
		}
		catch (System.EntryPointNotFoundException)
		{
			return 0;
		}

		for (int i = 0; i < rows; ++i)
		{
			int at = i * StatedFxWords;
			float F(int k) => System.BitConverter.Int32BitsToSingle((int)words[at + k]);
			into.Add(new GuestStatedFx(
				words[at], words[at + 1],
				F(2), F(3), F(4), F(5), F(6), F(7), F(8), F(9)));
		}

		return (int)rows;
	}

	/// <summary>Transform statements the hook has seen; 0 means the hook is not loaded.</summary>
	public static uint StatedFxCount()
	{
		return TryGetAbiVersion() is null ? 0u : TryNative(static () => RefiiHostGetStatedFxCount(), 0u);
	}

	private static bool _spotFrustumsMissing;

	/// <summary>
	/// The spots' receive frustums: out[0] the count, then 66 floats each — the manager entry
	/// index, the plane count, 16 planes (n.xyz, w; inside is dot(n, p) + w &gt;= 0). Returns the
	/// floats written.
	/// </summary>
	public static uint GetSpotFrustums(float[] into)
	{
		return IsGuestUp
			? TryNative(ref _spotFrustumsMissing, into, static a => RefiiHostGetSpotFrustums(a, (uint)a.Length), 0u)
			: 0u;
	}

	/// <summary>Floats per light of <see cref="GetClassicLocalLights"/>.</summary>
	public const int ClassicLocalLightStride = 16;

	/// <summary>
	/// The manager's local lights as their packer and shadow object state them, 16 floats each:
	/// entry index, position L+288, direction L+304, has a spot map, fovY, near, far, depth bias,
	/// slope-scale bias, three reserved. Returns the lights written.
	/// </summary>
	public static uint GetClassicLocalLights(float[] into)
	{
		return IsGuestUp
			? TryNative(ref _localLightsMissing, into, static a => RefiiHostGetClassicLocalLights(a, (uint)a.Length), 0u)
			: 0u;
	}

	/// <summary>Floats per sphere of <see cref="GetClassicShadowSpheres"/>.</summary>
	public const int ClassicShadowSphereStride = 8;

	/// <summary>
	/// The render scene's shadow spheres, 8 floats each: previous centre and radius, newest
	/// centre and radius (guest axes). Returns the spheres written.
	/// </summary>
	public static uint GetClassicShadowSpheres(float[] into)
	{
		return IsGuestUp
			? TryNative(ref _shadowSpheresMissing, into, static a => RefiiHostGetClassicShadowSpheres(a, (uint)a.Length), 0u)
			: 0u;
	}

	/// <summary>Floats per FX mesh in <see cref="GetFxMeshes"/>.</summary>
	public const int FxMeshFloats = 24;

	/// <summary>
	/// The effects' mesh particles the guest states: out[0] the count, then 24 floats each —
	/// descriptor and model hash (bits), flags (0x800 displacement), the twin's world rows (3 x
	/// vec4, translation in w), the tint and alpha the effect states to the twin (model commands
	/// 17 and 16), distance fade (full within, slope, gone beyond), twin type. Returns the floats
	/// written.
	/// </summary>
	public static uint GetFxMeshes(float[] into)
	{
		return IsGuestUp
			? TryNative(ref _fxMeshesMissing, into, static a => RefiiHostGetFxMeshes(a, (uint)a.Length), 0u)
			: 0u;
	}

	private static bool _quadsMissing;

	/// <summary>
	/// The render scene's displacement quads (the drunk warp): out[0] the count, then 16 floats
	/// each — x0 y0 x1 y1 (pixels), z, rotation, the corners' uv, the guest's screen size. Returns
	/// the floats written, 0 without a scene or the export.
	/// </summary>
	public static uint GetDisplacementQuads(float[] into)
	{
		return IsGuestUp
			? TryNative(ref _quadsMissing, into, static a => RefiiHostGetDisplacementQuads(a, (uint)a.Length), 0u)
			: 0u;
	}

	/// <summary>
	/// Words per effect in <see cref="GetActiveFx"/>'s buffer. MUST match the native
	/// <c>kStride</c> — both sides index one flat buffer and a disagreement is an ABI break the
	/// compiler cannot see.
	/// </summary>
	public const int ActiveFxStride = 27;

	/// <summary>
	/// How many live particle NODES are read in one frame. The guest's vector holds every node,
	/// not every effect, so one spell is several entries.
	///
	/// The node count is `(dword_8349E494 - dword_8349E490)/8` and reaches ~500 in ordinary play.
	/// New effects are appended at the END (`sub_82450DB8` writes at `result[2]` and advances
	/// it) and the guest retires by swap-with-last, so a cap below the live count drops the
	/// newest effects and changes which survive every tick.
	///
	/// The native walk refuses a span above 0x40000 bytes (32768 nodes). The walk iterates the
	/// guest's own count, so the cap costs nothing when the guest holds fewer.
	/// </summary>
	private const uint MaxActiveFx = 4096;

	/// <summary>
	/// Whether the last walk filled the buffer, meaning the guest may have had more nodes than
	/// were read, since the walk stops writing at the cap. Callers must not treat an effect
	/// missing from a saturated walk as retired.
	/// </summary>
	public static bool ActiveFxSaturated { get; private set; }

	private static uint[]? _activeFx;

	/// <summary>One live particle node as the guest currently has it.</summary>
	/// <param name="Instance">
	/// The guest pointer, and the only STABLE identity. The guest retires effects by swapping
	/// with the last element and popping, so a node's index changes when an unrelated effect
	/// ends — keying a host node on the index makes effects swap places with each other.
	/// </param>
	/// <param name="NameHash">
	/// FNV-1 of the node's lowercased name, which is the same key the particle bank uses.
	/// </param>
	/// <param name="Alive">The guest's own has-work predicate, <c>sub_8322EB88</c>.</param>
	/// <param name="Emitting">Still spawning, as opposed to running its last particles out.</param>
	/// <param name="Stale">
	/// The guest has written the node's transform but not yet recomposed its cached matrix.
	/// At most one tick old.
	/// </param>
	public enum FxEventKind : uint
	{
		None = 0u,
		Create = 1u,
		Transform = 2u,
		Color = 3u,
		Alpha = 4u,
		Scale = 5u,
		Spline = 6u,
		Fade = 7u,
		Kill = 8u,
		Flush = 9u,
		SaturationMask = 10u,
		Attach = 11u,
		SceneKill = 12u,
		EntityFxActive = 13u,
		ResyncBegin = 14u,
		ResyncDone = 15u,
	}

	[Flags]
	public enum FxEventFlags : uint
	{
		None = 0u,
		HasPos = 1u << 0,
		HasOrient = 1u << 1,
		IdentityRot = 1u << 2,
		SplineBeam = 1u << 3,
		Saturation = 1u << 4,
		Started = 1u << 5,
		EntityActive = 1u << 6,
	}

	[StructLayout(LayoutKind.Sequential)]
	public struct FxEvent
	{
		public ulong Uid;
		public uint Handle;
		public FxEventKind Kind;
		public uint NameHash;
		public uint OwnerEntity;
		public uint AttachedEntity;
		public uint Scene;
		public FxEventFlags Flags;
		public float PosX;
		public float PosY;
		public float PosZ;
		public float OrientX;
		public float OrientY;
		public float OrientZ;
		public float OrientW;
		public float ColorR;
		public float ColorG;
		public float ColorB;
		public float ColorA;
		public float Scalar;
		public uint PointOffset;
		public uint PointCount;
		public uint Reserved;
		public readonly uint SplineEmitterId => Reserved;
	}

	/// <summary>
	/// Drains up to <paramref name="events"/>.Length push-driven FX events and any associated spline
	/// point triplets into <paramref name="points"/> across both Fable 2 and Fable 3.
	/// </summary>
	public static int DrainFxEvents(FxEvent[] events, float[] points, out int pointCount)
	{
		pointCount = 0;
		if (events is null || events.Length == 0 || TryGetAbiVersion() is null || !IsGuestUp)
		{
			return 0;
		}

		try
		{
			uint writtenPoints = 0u;
			uint writtenEvents = RefiiHostDrainFxEvents(
				events,
				(uint)events.Length,
				points,
				points is not null ? (uint)points.Length : 0u,
				out writtenPoints);
			pointCount = (int)writtenPoints;
			return (int)writtenEvents;
		}
		catch (EntryPointNotFoundException)
		{
			return 0;
		}
	}

	/// <summary>
	/// Publishes level-placed FX record hashes owned by the host (<see cref="Refii.Level.Engine_LevelFx"/>)
	/// so Modern guest particle hooks suppress standing duplicate effects.
	/// </summary>
	public static void SetHostOwnedFxRecords(uint[]? records)
	{
		if (TryGetAbiVersion() is null || !IsGuestUp)
		{
			return;
		}
		try
		{
			uint count = records is not null ? (uint)records.Length : 0u;
			RefiiHostSetHostOwnedFxRecords(records, count);
		}
		catch (EntryPointNotFoundException)
		{
		}
	}

	public readonly record struct ActiveFx(
		uint Instance,

		/// <summary>
		/// The EFFECT INSTANCE this node belongs to. One effect is many nodes, and they all share
		/// this — group on it or the whole effect is drawn once per node.
		/// </summary>
		uint Handle,
		uint NameHash,
		bool Alive,
		bool Emitting,
		bool Stale,
		uint LiveParticles,
		Vector3 Position,
		Vector3[] Rows,

		/// <summary>
		/// The type-vector's synthetic root: its transform is the effect's PLACEMENT, and it
		/// belongs to no effect of its own.
		/// </summary>
		bool Root,

		/// <summary>
		/// The effect instance's intensity, <c>handle+52</c>: 1.0 untouched, driven every tick
		/// by the breadcrumber, baked by the guest into each particle at spawn.
		/// </summary>
		float Intensity,

		/// <summary>
		/// The element's size scale, <c>element+412</c> (Lua SetScale, the spell action's
		/// ParticleScale). Garbage on a node that is not a standard emitter; the consumer
		/// checks the type through the bank first.
		/// </summary>
		float Scale,

		/// <summary>
		/// The element's fade-out fraction, +196/+192 while a kill-with-fade runs, else 1.
		/// </summary>
		float Fade,

		/// <summary>
		/// The entity whose emitter component plays this effect (the vortex entity, the
		/// fireball's shot, a sword's effect entity); 0 for a spell-owned trail or an unknown.
		/// </summary>
		uint Owner = 0,

		/// <summary>The entity the effect's own entity was attached to, or 0.</summary>
		uint Attached = 0,

		/// <summary>
		/// <see cref="NameHash"/> is the EFFECT's own bank key, not a node type to join through
		/// <see cref="Refii.Fx.FxBank.EffectForType"/>: Fable 3's guest states the effect at its
		/// create (flag 64), where Fable 2's rows are the effect's nodes.
		/// </summary>
		bool NamesEffect = false,

		/// <summary>
		/// The effect's stated colour (red, green, blue, alpha), multiplied into every draw of its
		/// particles: Fable 3's SetColour / SetAlpha (inst+80, copied to each emitter's +400 and
		/// uploaded per draw). White where the title states none.
		/// </summary>
		Color? StatedColour = null,

		/// <summary>Particle flushes stated since the effect's create (Fable 3's opcode 22).</summary>
		uint StatedFlushes = 0,

		/// <summary>The saturation mask is on for the effect's standard emitters (flag 256).</summary>
		bool SaturationMask = false,

		/// <summary>A spline setter stated points for this effect (flag 128): read them with
		/// <see cref="GetFxSpline"/>.</summary>
		bool SplineStated = false,

		/// <summary>A Type 5 <c>CParticleSplineNode</c> carries runtime world-space spline override
		/// endpoints in <see cref="Rows"/>[0..count-1] with count in <see cref="Scale"/> (flag 32).</summary>
		bool SplineOverride = false,

		/// <summary>A <c>Mode == 3</c> double-trail emitter node carries its newest world-space
		/// <c>(EdgeA, EdgeB)</c> endpoints in <see cref="Rows"/>[0..1] (flag 512).</summary>
		bool DoubleTrailSpan = false,

		/// <summary>A guest-driven <c>Mode == 2</c> single-trail emitter node carries its newest
		/// world-space head point in <see cref="Rows"/>[0] (flag 1024).</summary>
		bool SingleTrailHead = false,

		/// <summary>A guest trail ring buffer was cleared/reset (<c>n &lt; 2 || cnt &lt; 2</c>, flag 2048).</summary>
		bool TrailReset = false,

		/// <summary>Packed trail ring metadata <c>(min(n, 0xFFFF) &lt;&lt; 16) | min(cnt, 0xFFFF)</c>.</summary>
		uint TrailRingMeta = 0u,

		/// <summary>Guest trail ring write cursor <c>(head + cnt) &amp; mask</c>.</summary>
		uint TrailRingTail = 0u,

		/// <summary>A <c>Mode == 3</c> double-trail emitter carries a valid guest ring readable via
		/// <see cref="GetFxDoubleTrailRing"/> (flag 4096).</summary>
		bool DoubleTrailRing = false);

	/// <summary>
	/// Every particle effect the guest is currently playing, in world space — the only route
	/// runtime effects have to the screen (level ambients come from the GDB). Safe per frame:
	/// the native side re-reads both ends of the guest's vector together and refuses a span
	/// that is not a whole number of elements.
	/// </summary>
	public static System.Collections.Generic.List<ActiveFx> GetActiveFx() =>
		GetActiveFx(new System.Collections.Generic.List<ActiveFx>());

	/// <summary>The live effects into a caller-owned list, cleared first.</summary>
	public static System.Collections.Generic.List<ActiveFx> GetActiveFx(
		System.Collections.Generic.List<ActiveFx> effects)
	{
		effects.Clear();
		if (TryGetAbiVersion() is null)
		{
			return effects;
		}

		_activeFx ??= new uint[MaxActiveFx * ActiveFxStride];
		uint written = RefiiHostGetActiveFx(_activeFx, MaxActiveFx);
		ActiveFxSaturated = written >= MaxActiveFx;
		if (written == 0)
		{
			return effects;
		}

		for (uint i = 0; i < written; i++)
		{
			int at = (int)i * ActiveFxStride;
			uint flags = _activeFx[at + 2];

			// Raw guest axes: a node standing BESIDE the region needs `(-x, z, y)` and one built
			// INSIDE it needs `(x, z, y)`, so the consumer applies its own map.
			float bx = Bits(_activeFx[at + 4]);
			float by = Bits(_activeFx[at + 5]);
			float bz = Bits(_activeFx[at + 6]);

			bool isRoot = (flags & 8u) != 0;
			bool isSplineOverride = (flags & 32u) != 0;
			bool hasDoubleSpan = (flags & 512u) != 0;
			bool hasSingleHead = (flags & 1024u) != 0;
			bool hasTrailReset = (flags & 2048u) != 0;
			bool hasDoubleRing = (flags & 4096u) != 0;
			effects.Add(new ActiveFx(
				_activeFx[at + 0],
				_activeFx[at + 16],
				_activeFx[at + 1],
				(flags & 1u) != 0,
				(flags & 4u) != 0,
				(flags & 2u) != 0,
				_activeFx[at + 3],
				new Vector3(bx, by, bz),
				GuestRows(_activeFx, at + 7, RowSlot((int)i), normalize: isRoot && !isSplineOverride),
				isRoot,
				Bits(_activeFx[at + 17]),
				Bits(_activeFx[at + 18]),
				Bits(_activeFx[at + 19]),
				_activeFx[at + 20],
				_activeFx[at + 21],
				(flags & 64u) != 0,
				new Color(Bits(_activeFx[at + 22]), Bits(_activeFx[at + 23]), Bits(_activeFx[at + 24]), Bits(_activeFx[at + 25])),
				_activeFx[at + 26],
				(flags & 256u) != 0,
				(flags & 128u) != 0,
				SplineOverride: isSplineOverride,
				DoubleTrailSpan: hasDoubleSpan,
				SingleTrailHead: hasSingleHead,
				TrailReset: hasTrailReset,
				TrailRingMeta: (hasDoubleSpan || hasSingleHead) ? _activeFx[at + 13] : 0u,
				TrailRingTail: (hasDoubleSpan || hasSingleHead) ? _activeFx[at + 14] : 0u,
				DoubleTrailRing: hasDoubleRing));
		}

		return effects;
	}

	/// <summary>
	/// The rows array for list slot i, reused across reads: the record is consumed within the
	/// frame it was read and the array is overwritten at the next read of that slot.
	/// </summary>
	private static readonly List<Vector3[]> _rowSlots = new();

	private static Vector3[] RowSlot(int i)
	{
		while (_rowSlots.Count <= i)
		{
			_rowSlots.Add(new Vector3[3]);
		}

		return _rowSlots[i];
	}

	/// <summary>The guest's live time of day, or null while the world clock does not exist.</summary>
	/// <remarks>
	/// Null must not be substituted with a default: `GameTimeManager` is built at game-database
	/// init and destroyed with the world, so before a level exists there is no clock and callers
	/// hold their last good value. The fraction is in [0, 1) and is the same value the guest's
	/// own day-set selector blends on.
	/// </remarks>
	public static GuestClock? TimeOfDay()
	{
		try
		{
			// IsGuestUp, NOT IsRunning. IsRunning reports false for the whole of in-game play
			// (the debug overlay prints "guest running: False" beside "inGame=True"), so gating
			// on it made this return null every frame and the sky held its load-time sun for
			// the entire session. The native reader validates its own chain by vtable, so an
			// unbuilt world still answers 0.
			if (!IsGuestUp)
			{
				return null;
			}

			if (RefiiHostGetTimeOfDay(out float fraction, out int day, out int frozen,
				out int moonPhase) == 0)
			{
				return null;
			}

			return new GuestClock(fraction, day, frozen != 0, moonPhase);
		}
		catch (DllNotFoundException)
		{
			return null;
		}
	}

	/// <param name="Frozen">
	/// The guest's own pause: non-zero means something holds a stop-time request and the clock
	/// is not advancing.
	/// </param>
	/// <param name="MoonPhase">
	/// The phase the guest states (`Timing.GetMoonPhase`), 0..7 (a frame of the eight-frame
	/// atlas), or -1 when it could not be read.
	/// </param>
	public readonly record struct GuestClock(float Fraction, int DayCount, bool Frozen, int MoonPhase = -1);

	/// <summary>
	/// The guest's live precipitation: the four floats of its BLENDED environment theme that its
	/// own rain and snow draws gate on (0.05 in both). Null until the world is built, and null
	/// again while a value is not a sane float — hold what was last read in that case.
	/// </summary>
	public static GuestWeather? Weather()
	{
		try
		{
			if (!IsGuestUp)
			{
				return null;
			}

			if (RefiiHostGetWeather(out float snowSize, out float snowFallSpeed,
				out float rainSize, out float rainDensity) == 0)
			{
				return null;
			}

			return new GuestWeather(snowSize, snowFallSpeed, rainSize, rainDensity);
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

	/// <summary>Blended theme slots T+0x480, +0x490, +0x4A0, +0x4B0 — see RefiiHostGetWeather.</summary>
	public readonly record struct GuestWeather(
		float SnowSize, float SnowFallSpeed, float RainSize, float RainDensity);

	/// <summary>
	/// One theme the guest has pushed on its environment theme stack: the FNV-1 of its name,
	/// which is its record hash in `environmentthemes.gdb`, and the weight the guest is blending
	/// it at this tick (0..1, rising over the push's blend-in, falling over its fade-out) with
	/// the weight it is heading for.
	/// </summary>
	public readonly record struct GuestThemeLayer(uint RecordHash, float Weight, float Target);

	/// <summary>
	/// The themes on the guest's environment theme stack right now — Time Control's
	/// `EnvThemeSlowTime2`, spell charging, the banshee — see RefiiHostGetThemeStack. Empty at
	/// rest, so a host blending these over its own tone map changes nothing until the guest
	/// states a push.
	/// </summary>
	public static void ThemeStack(System.Collections.Generic.List<GuestThemeLayer> into) =>
		ReadThemeLayers(into, stack: true);

	/// <summary>
	/// The themes scripts have blended in with `EnvironmentTheme.BlendToEnvironmentTheme` — the
	/// Cursed Snowglobe's monochrome, combat failure, XP, the balverine poison — see
	/// RefiiHostGetThemeBlends. The guest folds these as one layer BEFORE the stack. Empty unless
	/// a script states one.
	/// </summary>
	public static void ThemeBlends(System.Collections.Generic.List<GuestThemeLayer> into) =>
		ReadThemeLayers(into, stack: false);

	private static uint _cachedThemeStackFrame;
	private static uint _cachedThemeBlendsFrame;
	private static readonly System.Collections.Generic.List<GuestThemeLayer> _cachedThemeStack = new();
	private static readonly System.Collections.Generic.List<GuestThemeLayer> _cachedThemeBlends = new();

	private static void ReadThemeLayers(System.Collections.Generic.List<GuestThemeLayer> into, bool stack)
	{
		into.Clear();
		uint frame = Refii.Core.Engine_GuestFrame.Frame;
		System.Collections.Generic.List<GuestThemeLayer> cached = stack ? _cachedThemeStack : _cachedThemeBlends;
		ref uint cachedFrame = ref (stack ? ref _cachedThemeStackFrame : ref _cachedThemeBlendsFrame);
		if (frame != 0u && frame == cachedFrame)
		{
			into.AddRange(cached);
			return;
		}

		try
		{
			if (TryGetAbiVersion() is null || !IsGuestUp)
			{
				return;
			}

			uint[] words = _themeStackWords ??= new uint[ThemeStackMax * 3];
			uint count = stack
				? RefiiHostGetThemeStack(words, ThemeStackMax)
				: RefiiHostGetThemeBlends(words, ThemeStackMax);
			cached.Clear();
			for (int i = 0; i < count; ++i)
			{
				var layer = new GuestThemeLayer(
					words[i * 3],
					System.BitConverter.Int32BitsToSingle(unchecked((int)words[(i * 3) + 1])),
					System.BitConverter.Int32BitsToSingle(unchecked((int)words[(i * 3) + 2])));
				cached.Add(layer);
				into.Add(layer);
			}
			cachedFrame = frame;
		}
		catch (DllNotFoundException)
		{
		}
		catch (EntryPointNotFoundException)
		{
		}
	}

	private const uint ThemeStackMax = 16;

	[System.ThreadStatic]
	private static uint[]? _themeStackWords;

	[System.ThreadStatic]
	private static float[]? _screenFadeRgba;

	/// <summary>Reads the live fade. See <see cref="ScreenFade"/>.</summary>
	public static ScreenFade GetScreenFade()
	{
		if (TryGetAbiVersion() is null || !IsGuestUp)
		{
			return default;
		}

		float[] rgba = _screenFadeRgba ??= new float[4];
		try
		{
			uint address = RefiiHostGetScreenFade(rgba, out float progress, out uint locked);
			return new ScreenFade(
				address, new Color(rgba[0], rgba[1], rgba[2], rgba[3]), progress, locked != 0u);
		}
		catch (EntryPointNotFoundException)
		{
			return default;
		}
	}

	[DllImport(Library)]
	private static extern uint RefiiHostGetClassicSceneLights([Out] float[] values, uint capacity);

	[DllImport(Library)]
	private static extern uint RefiiHostGetStatedFx(uint[] words, uint capacity);

	[DllImport(Library)]
	private static extern uint RefiiHostGetStatedFxCount();

	[DllImport(Library)]
	private static extern uint RefiiHostDrainFxEvents(
		[Out] FxEvent[] outEvents, uint maxEvents, [Out] float[]? outPoints, uint maxPoints, out uint outPointCount);

	[DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
	private static extern void RefiiHostSetHostOwnedFxRecords(uint[]? records, uint count);

	[DllImport(Library)]
	private static extern uint RefiiHostGetActiveFx(uint[]? outWords, uint maxEffects);

	[StructLayout(LayoutKind.Sequential)]
	public struct DrunkState
	{
		public uint Generation;
		public uint DrunkMask;
	}

	[DllImport(Library)]
	private static extern void RefiiHostGetDrunkState(out DrunkState outState);

	/// <summary>Sparse 8-byte drunk state for Modern host drunk warp: zero guest reads when sober.</summary>
	public static void GetDrunkState(out uint generation, out uint drunkMask)
	{
		generation = 0u;
		drunkMask = 0u;
		if (TryGetAbiVersion() is null || !IsGuestUp)
		{
			return;
		}
		try
		{
			RefiiHostGetDrunkState(out DrunkState state);
			generation = state.Generation;
			drunkMask = state.DrunkMask;
		}
		catch (EntryPointNotFoundException)
		{
			drunkMask = 0u;
		}
		catch (DllNotFoundException)
		{
			drunkMask = 0u;
		}
	}

	[DllImport(Library)]
	private static extern uint RefiiHostGetTimeOfDay(
		out float fraction, out int dayCount, out int frozen, out int moonPhase);

	[DllImport(Library)]
	private static extern uint RefiiHostGetWeather(
		out float snowSize, out float snowFallSpeed, out float rainSize, out float rainDensity);

	[DllImport(Library)]
	private static extern uint RefiiHostGetThemeStack(uint[] outWords, uint maxEntries);

	[DllImport(Library)]
	private static extern uint RefiiHostGetThemeBlends(uint[] outWords, uint maxEntries);

	[DllImport(Library)]
	private static extern uint RefiiHostGetClassicFrame(float[] outValues, uint capacity);

	[DllImport(Library)]
	private static extern uint RefiiHostGetClassicLights(float[] outValues, uint capacity);

	[DllImport(Library)]
	private static extern uint RefiiHostGetClassicMists(float[] outValues, uint capacity);

	[DllImport(Library)]
	private static extern uint RefiiHostGetClassicParticles(float[] outValues, uint capacity);

	[DllImport(Library)]
	private static extern void RefiiHostSetGuestRender(int on);

	/// <summary>
	/// Runs (true) or skips (false) the guest's own scene draw, or hands it back to
	/// REFII_GUEST_RENDER (null): a reference instrument for the classic renderer, whose constant
	/// setters then fill the device shadow. False when the native build predates the export.
	/// </summary>
	public static bool SetGuestRender(bool? on)
	{
		if (TryGetAbiVersion() is null)
		{
			return false;
		}
		try
		{
			RefiiHostSetGuestRender(on is null ? -1 : on.Value ? 1 : 0);
			return true;
		}
		catch (EntryPointNotFoundException)
		{
			return false;
		}
	}

	/// <summary>Floats in a particle group's header, and per record (see the native export).</summary>
	public const int ClassicParticleHeader = 340;

	/// <summary>Floats of a trail group's header (RefiiHostGetClassicTrails); its points follow, 8 floats each.</summary>
	public const int ClassicTrailHeader = 288;

	private static bool _classicTrailsMissing;

	/// <summary>
	/// The render scene's trails and double trails: out[0] groups, out[1] floats used, then per group
	/// a <see cref="ClassicTrailHeader"/>-float header and (c + 3) x 8 control-point floats.
	/// </summary>
	public static uint GetClassicTrails(float[] values)
	{
		return IsGuestUp
			? TryNative(ref _classicTrailsMissing, values, static a => RefiiHostGetClassicTrails(a, (uint)a.Length), 0u)
			: 0u;
	}

	[DllImport(Library)]
	private static extern uint RefiiHostGetClassicTrails([Out] float[] outValues, uint capacity);

	/// <summary>Words per decal in <see cref="GetDecals"/>: 16 stated (incl. OwnerEntity at [15]), 12 of the owner's matrix.</summary>
	public const int DecalWords = 28;

	private static bool _decalsMissing;

	/// <summary>
	/// The decals the guest stated, oldest first (RefiiHostGetDecals): per decal [0] serial, [1]
	/// owner twin, [2] texture name hash, [3..6] position, [7..10] direction, [11]/[12] half sizes,
	/// [13] life, [14] flag (float bits where a float), [15..26] the owner's matrix rows.
	/// <paramref name="serial"/> moves when the set changed.
	/// </summary>
	public static uint GetDecals(uint[] words, out uint serial)
	{
		serial = 0;
		if (_decalsMissing || TryGetAbiVersion() is null || !IsGuestUp)
		{
			return 0;
		}
		try
		{
			return RefiiHostGetDecals(words, (uint)words.Length, out serial);
		}
		catch (EntryPointNotFoundException)
		{
			_decalsMissing = true;
			return 0;
		}
	}

	/// <summary>Returns current decal serial and active owned-decal count for fast no-op skip.</summary>
	public static void GetDecalStateMeta(out uint serial, out uint ownedCount)
	{
		serial = 0u;
		ownedCount = 0u;
		if (_decalsMissing || TryGetAbiVersion() is null || !IsGuestUp)
		{
			return;
		}
		try
		{
			RefiiHostGetDecalStateMeta(out serial, out ownedCount);
		}
		catch (EntryPointNotFoundException)
		{
			serial = 0u;
			ownedCount = 1u;
		}
	}

	[DllImport(Library)]
	private static extern void RefiiHostGetDecalStateMeta(out uint outSerial, out uint outOwnedCount);

	[DllImport(Library)]
	private static extern uint RefiiHostGetDecals([Out] uint[] outWords, uint capacity, out uint outSerial);

	/// <summary>Floats before the lights in <see cref="GetClassicWeather"/>; each light is 8.</summary>
	public const int ClassicWeatherHeader = 80;

	private static bool _classicWeatherMissing;

	/// <summary>
	/// What the title's rain and snow draws read past the theme and wind: [0] a light zone is up,
	/// [1..3] its colour, [4] the guest clock, [5] n lights, then per light position xyz, radius,
	/// colour rgb, 0 — guest axes (RefiiHostGetClassicWeather).
	/// </summary>
	public static uint GetClassicWeather(float[] values)
	{
		return IsGuestUp
			? TryNative(ref _classicWeatherMissing, values, static a => RefiiHostGetClassicWeather(a, (uint)a.Length), 0u)
			: 0u;
	}

	[DllImport(Library)]
	private static extern uint RefiiHostGetClassicWeather([Out] float[] outValues, uint capacity);

	public const int ClassicParticleRecord = 12;

	/// <summary>
	/// The render scene's particle groups as their twins hold them: [0] groups, [1] floats
	/// used, then per group a header and its records. Returns the floats used, 0 when none.
	/// </summary>
	public static uint GetClassicParticles(float[] values)
	{
		if (TryGetAbiVersion() is null || !IsGuestUp)
		{
			return 0;
		}
		return RefiiHostGetClassicParticles(values, (uint)values.Length);
	}

	/// <summary>Floats per mist in <see cref="GetClassicMists"/>.</summary>
	public const int ClassicMistStride = 36;

	/// <summary>The render scene's mist volumes, 36 floats each (see the native export).</summary>
	public static uint GetClassicMists(float[] values)
	{
		if (TryGetAbiVersion() is null || !IsGuestUp)
		{
			return 0;
		}
		return RefiiHostGetClassicMists(values, (uint)values.Length);
	}

	/// <summary>Floats per light in <see cref="GetClassicLights"/>.</summary>
	public const int ClassicLightStride = 20;

	/// <summary>
	/// The render scene's active lights as the light manager holds them, 20 floats each (see
	/// the native export for the layout). Returns the lights written, or 0 before the scene is up.
	/// </summary>
	public static uint GetClassicLights(float[] values)
	{
		if (TryGetAbiVersion() is null || !IsGuestUp)
		{
			return 0;
		}
		return RefiiHostGetClassicLights(values, (uint)values.Length);
	}

	/// <summary>Floats per light in <see cref="GetClassicSceneLights"/>.</summary>
	public const int ClassicSceneLightStride = 36;

	/// <summary>
	/// Every light of the render scene, not only the manager's active list (see the native export
	/// for the 36-float layout). Returns the lights written.
	/// </summary>
	public static uint GetClassicSceneLights(float[] values)
	{
		if (TryGetAbiVersion() is null || !IsGuestUp)
		{
			return 0;
		}
		return TryNative(() => RefiiHostGetClassicSceneLights(values, (uint)values.Length), 0u);
	}

	/// <summary>
	/// The frame-constant sources the title's render passes read — ambient, sun direction,
	/// lightmap factor, normal-map darkening, the five-row atmosphere block, the scene's theme
	/// block, the sun light and the wind — as 148 floats (see the native export for the layout). Returns
	/// the floats written, or 0 before the lighting object exists.
	/// </summary>
	public static uint GetClassicFrame(float[] values)
	{
		if (TryGetAbiVersion() is null || !IsGuestUp)
		{
			return 0;
		}
		return RefiiHostGetClassicFrame(values, (uint)values.Length);
	}

	private static bool _classicThemeMissing;

	/// <summary>
	/// The scene's whole theme block (194 parameters x 4) and the sky object's sun colour and
	/// direction, moon direction and phase, as 789 floats (see the native export). 0 before the
	/// scene is up or when the native library predates the call.
	/// </summary>
	public static uint GetClassicTheme(float[] values)
	{
		return IsGuestUp
			? TryNative(ref _classicThemeMissing, values, static a => RefiiHostGetClassicTheme(a, (uint)a.Length), 0u)
			: 0u;
	}

	[DllImport(Library)]
	private static extern uint RefiiHostGetClassicTheme([Out] float[] outValues, uint capacity);

	private static bool _classicThemeTexturesMissing;

	/// <summary>
	/// The theme's texture slots, raw: per slot 17 words, the element count then up to eight
	/// (weight bits, hash) pairs in the vector's order (RefiiHostGetClassicThemeTextures). Words
	/// written, or 0 when the scene is not up.
	/// </summary>
	public static uint GetClassicThemeTextures(uint[] words)
	{
		return IsGuestUp
			? TryNative(ref _classicThemeTexturesMissing, words, static a => RefiiHostGetClassicThemeTextures(a, (uint)a.Length), 0u)
			: 0u;
	}

	[DllImport(Library)]
	private static extern uint RefiiHostGetClassicThemeTextures([Out] uint[] outWords, uint capacity);

	private static bool _lightHalosMissing;

	/// <summary>
	/// The light halos the guest draws this frame (RefiiHostGetLightHalos), 12 floats each:
	/// centre (guest axes), half-extent, colour, water factor and aspect, texture hash bits, light.
	/// Halos written, or 0.
	/// </summary>
	public static uint GetLightHalos(float[] values)
	{
		return IsGuestUp
			? TryNative(ref _lightHalosMissing, values, static a => RefiiHostGetLightHalos(a, (uint)a.Length), 0u)
			: 0u;
	}

	[DllImport(Library)]
	private static extern uint RefiiHostGetLightHalos([Out] float[] outValues, uint capacity);

	[DllImport(Library)]
	private static extern uint RefiiHostGetScreenFade(
		float[]? outRgba, out float outProgress, out uint outLocked);

	[DllImport(Library)]
	private static extern uint RefiiHostGetDisplacementQuads([Out] float[] outFloats, uint capacity);

	[DllImport(Library)]
	private static extern uint RefiiHostGetFxMeshes([Out] float[] outFloats, uint capacity);

	[DllImport(Library)]
	private static extern uint RefiiHostGetSpotFrustums([Out] float[] outFloats, uint capacity);

	[DllImport(Library)]
	private static extern uint RefiiHostGetClassicLocalLights([Out] float[] outFloats, uint capacity);

	[DllImport(Library)]
	private static extern uint RefiiHostGetClassicShadowSpheres([Out] float[] outFloats, uint capacity);

	/// <summary>Matches native <c>RefiiLightStateChangeEvent</c> (32 bytes) in <c>payload_bridge.h</c>.</summary>
	[StructLayout(LayoutKind.Sequential)]
	public struct LightStateChangeEvent
	{
		public uint RecordHash;
		public uint EntityAddress;
		public byte Active;
		public byte Flags;
		public ushort Reserved;
		public float ColorR;
		public float ColorG;
		public float ColorB;
		public float Radius;

		public const byte HasColorFlag = 1;
		public const byte HasRadiusFlag = 2;
	}

	/// <summary>Matches native <c>RefiiSnowPushEvent</c> (292 bytes) in <c>payload_bridge.h</c>.</summary>
	[StructLayout(LayoutKind.Sequential)]
	public unsafe struct SnowPushEvent
	{
		public float ClockSeconds;
		public fixed float Slots[72];
	}

	private static bool _lightDrainMissing;

	private static bool _snowDrainMissing;

	/// <summary>
	/// Drains sparse guest light active/color/radius events from the native ring into
	/// <paramref name="dst"/> (0 native calls when ring empty after draining).
	/// </summary>
	public static unsafe int DrainLightStateChanges(Span<LightStateChangeEvent> dst)
	{
		if (dst.IsEmpty || _lightDrainMissing || TryGetAbiVersion() is null || !IsGuestUp)
		{
			return 0;
		}

		try
		{
			fixed (LightStateChangeEvent* ptr = dst)
			{
				return (int)RefiiHostDrainLightStateChanges(ptr, (uint)dst.Length);
			}
		}
		catch (EntryPointNotFoundException)
		{
			_lightDrainMissing = true;
			return 0;
		}
	}

	/// <summary>
	/// Drains sparse snow-push events from the native ring into <paramref name="dst"/>.
	/// </summary>
	public static unsafe int DrainSnowPushEvents(Span<SnowPushEvent> dst)
	{
		if (dst.IsEmpty || _snowDrainMissing || TryGetAbiVersion() is null || !IsGuestUp)
		{
			return 0;
		}

		try
		{
			fixed (SnowPushEvent* ptr = dst)
			{
				return (int)RefiiHostDrainSnowPushEvents(ptr, (uint)dst.Length);
			}
		}
		catch (EntryPointNotFoundException)
		{
			_snowDrainMissing = true;
			return 0;
		}
	}

	[DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
	private static unsafe extern uint RefiiHostDrainLightStateChanges(
		LightStateChangeEvent* outEvents, uint maxEvents);

	[DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
	private static unsafe extern uint RefiiHostDrainSnowPushEvents(
		SnowPushEvent* outEvents, uint maxEvents);

	private static bool _localLightsMissing;

	private static bool _shadowSpheresMissing;

	private static bool _fxMeshesMissing;


	/// <summary>One raw guest-space entry from <see cref="GetFxDoubleTrailRing"/>.</summary>
	public readonly record struct GuestDoubleTrailPoint(Vector3 EdgeA, Vector3 EdgeB, float KeyTime);

	private static float Bits(uint raw) => BitConverter.Int32BitsToSingle(unchecked((int)raw));

	/// <summary>
	/// Rows 0..2 of the guest's world matrix, normalised when <paramref name="normalize"/> is true,
	/// in GUEST axes. Root nodes carry the node's scale (<c>sub_8222E678</c> pre-multiplies each
	/// basis row by its scale lane), hence the normalise; non-root spline override nodes carry
	/// world-space spline endpoints in <c>row[7..15]</c> and must not be normalised.
	/// </summary>
	public static Vector3[] GuestRows(uint[] words, int at, Vector3[] rows, bool normalize = true)
	{
		for (int r = 0; r < 3; r++)
		{
			var row = new Vector3(
				Bits(words[at + (r * 3) + 0]),
				Bits(words[at + (r * 3) + 1]),
				Bits(words[at + (r * 3) + 2]));
			rows[r] = !normalize
				? row
				: (row.LengthSquared() > 1e-8f ? row.Normalized() : Vector3.Zero);
		}

		return rows;
	}

	/// <summary>
	/// How far the guest has got into starting a game: the GDB manager, the in-game flag,
	/// and the two mode singletons. See RefiiHostGetInitMarkers.
	/// </summary>
}
