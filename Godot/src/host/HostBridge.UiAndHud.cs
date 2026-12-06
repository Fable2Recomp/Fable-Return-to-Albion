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
	/// <summary>
	/// One snapshot per guest frame (or per process frame before the first guest step): the guest
	/// simulation mutates pause state only once per step, so all display-Hz frames between guest
	/// ticks reuse the same statement without re-crossing P/Invoke.
	/// </summary>
	public static PauseState? GetPauseState()
	{
		if (TryGetAbiVersion() is null)
		{
			return null;
		}

		uint guestFrame = Engine_GuestFrame.Frame;
		ulong processFrame = Godot.Engine.GetProcessFrames();
		if (guestFrame != 0u
			? guestFrame == _pauseStateGuestFrame
			: processFrame == _pauseStateProcessFrame)
		{
			return _pauseState;
		}

		_pauseStateGuestFrame = guestFrame;
		_pauseStateProcessFrame = processFrame;
		_pauseState = RefiiHostGetPauseState(out uint screen, out uint modal, out uint mode, out uint tab) == 0
			? null
			: new PauseState(screen, modal, mode, tab);
		return _pauseState;
	}

	private static PauseState? _pauseState;

	private static uint _pauseStateGuestFrame;

	private static ulong _pauseStateProcessFrame = ulong.MaxValue;

	/// <summary>
	/// Selects a pause tab through the guest's own lever — a pure write its GUI tick polls,
	/// after which the guest pushes the screen itself (`sub_826B89E0`).
	/// </summary>
	/// <remarks>
	/// Tabs: 1 root, 2 map, 3 abilities, 4 items, 5 weapons, 6 clothing, 7 logbook, 8 options.
	/// The bridge refuses outside the pause root or under a modal. The guest's push does not
	/// re-check the unlock flags, so a ghosted entry must never reach this call.
	/// </remarks>
	public static bool PauseTabSelect(uint tab) =>
		TryGetAbiVersion() is not null && (LegacyBridge?.PauseTabSelect(tab) ?? 0) != 0;

	public static MenuBoxState? GetMenuBox()
	{
		if (TryGetAbiVersion() is null || LegacyBridge is null)
		{
			return null;
		}

		uint count = LegacyBridge.GetMenuBox(out uint selected, out uint flags, out uint enabled);
		return count == 0
			? null
			: new MenuBoxState((int)count, (int)selected, (flags & 1) != 0, (flags & 2) != 0, enabled, (flags & 4) != 0);
	}

	/// <summary>All seven tab bits — what <see cref="PauseTabsAvailable"/> means by "everything".</summary>
	public const uint AllPauseTabs = 0x1FCu;

	/// <summary>The token names <see cref="GetMapMarkers"/> carries, by the bridge's index.</summary>
	private static readonly string[] MapMarkerTokens = { "Quest", "QuestExit", "QuestGiver" };

	/// <summary>
	/// The pause-root minimap's quest markers this open, as the guest names them to its placer
	/// (`sub_826A3FD8`): the token and the world point. Godot projects them like the hero's token.
	/// </summary>
	public static System.Collections.Generic.List<MapMarker> GetMapMarkers()
	{
		var markers = new System.Collections.Generic.List<MapMarker>();
		if (TryGetAbiVersion() is null || LegacyBridge is null)
		{
			return markers;
		}

		var tokens = new uint[8];
		var values = new float[80];
		uint count = LegacyBridge.GetMapMarkers(tokens, values, 8);
		for (uint i = 0; i < count && i < 8; ++i)
		{
			if (tokens[i] < MapMarkerTokens.Length)
			{
				markers.Add(new MapMarker(MapMarkerTokens[tokens[i]],
					values[i * 10], values[(i * 10) + 1], values[(i * 10) + 2]));
			}
		}

		return markers;
	}

	/// <summary>
	/// The world-icon queue and its two gates — the channel property income travels on.
	/// </summary>
	/// <remarks>
	/// `Enabled` is the guest's master gate (`WorldIconManager+48`), armed only when its HUD
	/// load finds exactly 16 children under the registry builder's slot 7, `Layer.WorldIcons`
	/// (`sub_828254D8`; headless, the child walk answers the file's — ExpandLocked); `IncomeIcons` is the hero's
	/// `CECMoney.ShowIncomeIcon`, without which the income payout never labels its icon as
	/// income. An always-empty queue means one of the two is dark.
	/// </remarks>
	public readonly record struct WorldIcons(
		bool Enabled, bool IncomeIcons, int Queued, uint[] Types, uint[] Entities,
		int Lit, uint Singles)
	{
		/// <summary>
		/// How many icons the guest currently has on screen, through its own elements:
		/// `sub_82825618` claims one of the 16 `WorldIcons` children the HUD load pooled and
		/// `sub_82824D60` writes its projected screen position every frame, so a lit icon is
		/// one the HUD mirror should already carry.
		/// </summary>
		public int Showing => Lit +
			((Singles & 1) != 0 ? 1 : 0) +
			((Singles & 2) != 0 ? 1 : 0) +
			((Singles & 4) != 0 ? 1 : 0);
	}

	/// <summary>
	/// One world-space icon the guest would have drawn through its renderer — property sign,
	/// income, gift gold, opinion splash, quest marker, dog point. `Anchor` is in the guest's
	/// world space; `Colour` carries the fade; `Scale` is the guest's own tween.
	/// </summary>
	/// <param name="Pooled">A pooled HUD-element icon (a prompt), not a renderer sprite: the HUD
	/// element draws it; only the world point is taken, into <c>WorldIcon{Slot+1}</c>.</param>
	public readonly record struct WorldSprite(
		uint Type, uint TextureHash, Color Colour, uint Entity, bool Persistent, bool Fading,
		Vector3 Anchor, float Scale, float SecondsLeft, float Age, string Title, string Opinion,
		bool Pooled = false, int Slot = -1, uint Object = 0, bool PlayerTwo = false);

	private const int SpriteWords = 8;

	/// <summary>A town of owned houses and admirers holds well over 64 at once (53 measured
	/// with four houses in view), and an icon past the cap is simply never drawn.</summary>
	private const int MaxSprites = 256;

	private static readonly uint[] _spriteWords = new uint[MaxSprites * SpriteWords];

	private static readonly float[] _spriteValues = new float[MaxSprites * 6];

	private static readonly byte[] _spriteText = new byte[32768];

	private static readonly List<WorldSprite> _sprites = new();

	private static readonly ByteStrings SpriteTexts = new(Encoding.UTF8);

	/// <remarks>The list is reused: it is valid until the next call.</remarks>
	public static List<WorldSprite> GetWorldSprites()
	{
		List<WorldSprite> sprites = _sprites;
		sprites.Clear();
		if (TryGetAbiVersion() is null || !IsGuestUp)
		{
			return sprites;
		}

		uint count;
		try
		{
			count = RefiiHostGetWorldSprites(
				_spriteWords, (uint)_spriteWords.Length, _spriteValues, (uint)_spriteValues.Length,
				_spriteText, (uint)_spriteText.Length, (uint)MaxSprites);
		}
		catch (EntryPointNotFoundException)
		{
			return sprites;
		}

		int textAt = 0;
		string Next()
		{
			int start = textAt;
			while (textAt < _spriteText.Length && _spriteText[textAt] != 0)
			{
				++textAt;
			}

			string value = SpriteTexts.Get(_spriteText, start, textAt - start);
			if (textAt < _spriteText.Length)
			{
				++textAt;
			}

			return value;
		}

		for (int i = 0; i < count; ++i)
		{
			int w = i * SpriteWords;
			uint rgba = _spriteWords[w + 2];
			var colour = new Color(
				((rgba >> 24) & 0xFF) / 255f, ((rgba >> 16) & 0xFF) / 255f,
				((rgba >> 8) & 0xFF) / 255f, (rgba & 0xFF) / 255f);
			string title = Next();
			string opinion = Next();
			uint flags = _spriteWords[w + 5];
			sprites.Add(new WorldSprite(
				_spriteWords[w], _spriteWords[w + 1], colour, _spriteWords[w + 3],
				_spriteWords[w + 4] != 0, (flags & 1) != 0,
				new Vector3(_spriteValues[i * 6], _spriteValues[i * 6 + 1], _spriteValues[i * 6 + 2]),
				_spriteValues[i * 6 + 3], _spriteValues[i * 6 + 4], _spriteValues[i * 6 + 5],
				title, opinion,
				Pooled: (flags & 2) != 0,
				Slot: _spriteWords[w + 6] == 0xFFFFFFFFu ? -1 : (int)_spriteWords[w + 6],
				Object: _spriteWords[w + 7],
				PlayerTwo: (flags & 4) != 0));
		}

		return sprites;
	}

	private static uint[]? _worldIconTypes;

	private static uint[]? _worldIconEntities;

	public static WorldIcons? GetWorldIcons(int max = 16)
	{
		if (TryGetAbiVersion() is null || max <= 0)
		{
			return null;
		}

		uint[] types = _worldIconTypes is { Length: >= 1 } && _worldIconTypes.Length >= max
			? _worldIconTypes
			: (_worldIconTypes = new uint[max]);
		uint[] entities = _worldIconEntities is { Length: >= 1 } && _worldIconEntities.Length >= max
			? _worldIconEntities
			: (_worldIconEntities = new uint[max]);
		uint count = RefiiHostGetWorldIcons(out uint flags, types, entities, (uint)max);
		return new WorldIcons((flags & 1) != 0, (flags & 2) != 0, (int)count, types, entities,
			(int)((flags >> 8) & 0xFF), (flags >> 16) & 0x7);
	}

	/// <summary>
	/// The guest's front-end (title/main-menu) state object, or 0 while it is still
	/// booting. The guest builds it only once every startup logo has played and its bank
	/// mounter has finished, so a non-zero value is the guest saying it has reached the
	/// front end — rather than the host inferring it from a movie ending.
	/// </summary>
	public static uint FrontEndState() => LegacyBridge?.GetFrontEndState() ?? 0u;

	/// <summary>The front end's active screen presentation while the front end owns the GUI, 0 otherwise.</summary>
	public static uint FrontEndPresentation()
	{
		if (TryGetAbiVersion() is null || !IsGuestUp || LegacyBridge is null)
		{
			return 0;
		}

		return TryNative(() => LegacyBridge.FrontEndPresentation(), 0u);
	}

	/// <summary>
	/// Takes the texts the guest wrote into its presentations' elements (`SetText` /
	/// `SetTextFromTag`, localised): four words each — presentation, root name hash, ordinal,
	/// UTF-16 length — the units back to back in <paramref name="units"/>. Returns how many.
	/// </summary>
	public static int TakeToldTexts(uint[] words, ushort[] units)
	{
		if (TryGetAbiVersion() is null || !IsGuestUp)
		{
			return 0;
		}

		return TryNative(() => (int)RefiiHostTakeToldTexts(words, (uint)words.Length, units, (uint)units.Length), 0);
	}

	/// <summary>
	/// A headless presentation's file, as its create named it (hooks/gui_headless_presentation.cpp):
	/// the key its statements carry is (presentation, <paramref name="serial"/> in the root-hash word,
	/// <c>0x80000000 | id</c>). Null when <paramref name="serial"/> is not the presentation there.
	/// </summary>
	public static string? ToldHeadlessFile(uint presentation, uint serial)
	{
		if (TryGetAbiVersion() is null || !IsGuestUp)
		{
			return null;
		}

		try
		{
			var buffer = new byte[512];
			uint length = RefiiHostToldHeadlessFile(presentation, serial, buffer, (uint)buffer.Length);
			return length == 0 ? null : Encoding.UTF8.GetString(buffer, 0, (int)length);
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

	/// <summary>One element of a headless presentation by its id: its parent's id (0 the root) and name hash.</summary>
	public static bool ToldHeadlessElement(uint presentation, uint serial, uint id, out uint parentId, out uint nameHash)
	{
		parentId = 0;
		nameHash = 0;
		if (TryGetAbiVersion() is null || !IsGuestUp)
		{
			return false;
		}

		try
		{
			return RefiiHostToldHeadlessElement(presentation, serial, id, out parentId, out nameHash) != 0;
		}
		catch (DllNotFoundException)
		{
			return false;
		}
		catch (EntryPointNotFoundException)
		{
			return false;
		}
	}

	/// <summary>
	/// Takes the statements the guest told its presentations' elements (hooks/gui_slide_hooks.cpp),
	/// oldest first, six words each — kind (1 slide entry, 2 paused, 3 attribute, 4 active),
	/// presentation, root name hash, ordinal, a, b. Returns how many records were written.
	/// </summary>
	public static int TakeToldStatements(uint[] into)
	{
		if (TryGetAbiVersion() is null || !IsGuestUp)
		{
			return 0;
		}

		return TryNative(() => (int)RefiiHostTakeToldStatements(into, (uint)into.Length), 0);
	}

	/// <summary>
	/// <c>PostFrontEndAction</c> — asks the guest to perform a front-end action by the NAME it
	/// dispatches on. Nothing happens on this thread: the name is queued and the guest picks it
	/// up inside its own tick. Returns the queue depth after posting; a climbing depth means the
	/// pump is holding the action because the front end is not up yet.
	/// </summary>
	/// <summary>
	/// Drains the <c>GUI.*</c> native calls the game VM has made since the last drain.
	/// </summary>
	/// <remarks>
	/// The UI cut's arrival point: the name the script used and the values it passed, before the
	/// guest's own implementation has done anything with them. Taking the call does not suppress
	/// it. The payload is NUL-separated fields plus a parallel kind array — one length byte per
	/// record, then one kind per argument. See docs/ui_native_cut.md.
	/// </remarks>
	public static System.Collections.Generic.List<Engine_UiModel.GuiNativeCall> TakeGuiNativeCalls()
	{
		var calls = new System.Collections.Generic.List<Engine_UiModel.GuiNativeCall>();
		if (TryGetAbiVersion() is null)
		{
			return calls;
		}

		byte[] text = _guiText ??= new byte[64 * 1024];
		byte[] kinds = _guiKinds ??= new byte[4096];
		System.Array.Clear(text);
		System.Array.Clear(kinds);
		uint count;
		try
		{
			count = RefiiHostTakeGuiNativeCalls(
				text, (uint)text.Length, kinds, (uint)kinds.Length, 256u);
		}
		catch (EntryPointNotFoundException)
		{
			return calls;
		}

		int at = 0;
		int kindAt = 0;
		string Next()
		{
			int end = System.Array.IndexOf(text, (byte)0, at);
			if (end < 0)
			{
				end = text.Length;
			}

			string value = Encoding.UTF8.GetString(text, at, end - at);
			at = end + 1;
			return value;
		}

		for (uint record = 0; record < count && kindAt < kinds.Length; ++record)
		{
			string name = Next();
			int arity = kinds[kindAt++];
			var arguments = new System.Collections.Generic.List<Engine_UiModel.GuiNativeArgument>(arity);
			for (int i = 0; i < arity && kindAt < kinds.Length; ++i)
			{
				var kind = (Engine_UiModel.GuiNativeArgumentKind)kinds[kindAt++];
				if (kind != Engine_UiModel.GuiNativeArgumentKind.Table)
				{
					arguments.Add(new Engine_UiModel.GuiNativeArgument(kind, Next()));
					continue;
				}

				// A table spends a count field, then name/kind/value per entry (ABI 84). Its
				// own text field is the count.
				string countText = Next();
				int fields = int.TryParse(countText,
					System.Globalization.NumberStyles.Integer,
					System.Globalization.CultureInfo.InvariantCulture, out int parsedFields)
					? parsedFields
					: 0;

				var table = new System.Collections.Generic.Dictionary<
					string, Engine_UiModel.GuiNativeArgument>(fields, System.StringComparer.Ordinal);
				for (int f = 0; f < fields && kindAt < kinds.Length; ++f)
				{
					string fieldName = Next();
					var fieldKind = (Engine_UiModel.GuiNativeArgumentKind)kinds[kindAt++];
					table[fieldName] = new Engine_UiModel.GuiNativeArgument(fieldKind, Next());
				}

				arguments.Add(new Engine_UiModel.GuiNativeArgument(kind, countText, table));
			}

			calls.Add(new Engine_UiModel.GuiNativeCall(name, arguments));
		}

		return calls;
	}

	/// <summary>
	/// How many `GUI` calls have been intercepted, how many wait, and how many names the
	/// registration hook resolved. <c>named</c> is 0 until `RegisterGUI` has run, which is what
	/// separates "intercepted nothing" from "never saw the namespace".
	/// </summary>
	public static (ulong Intercepted, uint Pending, uint Named) GuiNativeCounters()
	{
		if (TryGetAbiVersion() is null)
		{
			return (0UL, 0u, 0u);
		}

		try
		{
			RefiiHostGuiNativeCounters(out ulong intercepted, out uint pending, out uint named);
			return (intercepted, pending, named);
		}
		catch (EntryPointNotFoundException)
		{
			return (0UL, 0u, 0u);
		}
	}

	/// <summary>
	/// True while a menu population is in flight and the captured rows are not yet whole.
	/// </summary>
	/// <remarks>
	/// The host reads asynchronously and there is no end marker — the in-game lists never call
	/// `UpdateAfterSpawning` — so the window between `DeleteAllSpawnedMenuItems` and the last
	/// `SpawnButton` reads as an empty menu. Hold the last whole population while this is true.
	/// </remarks>
	public static bool MenuPopulating()
	{
		if (TryGetAbiVersion() is null || LegacyBridge is null)
		{
			return false;
		}

		return TryNative(() => LegacyBridge.MenuPopulating() != 0, false);
	}

	private static byte[]? _guiText;

	private static byte[]? _guiKinds;

	private static uint[]? _hudTextHashes;

	private static byte[]? _hudTextBytes;

	/// <summary>
	/// Answers one `GUI` predicate from the host INSTEAD of the guest — ABI 85.
	/// </summary>
	/// <remarks>
	/// The suppression lever: the thunk writes the value onto the Lua stack and returns without
	/// calling through. Opt-in by name — fifteen of the twenty predicates read state the guest's
	/// own setters maintain, so answering one whose setters the host has not taken over replaces
	/// a correct answer with a guess.
	/// </remarks>
	public static void SetGuiPredicate(string name, bool value)
	{
		if (TryGetAbiVersion() is not null)
		{
			TryNative(() => RefiiHostSetGuiPredicate(name, 1u, value ? 1u : 0u));
		}
	}

	/// <summary>Answers a float-returning predicate — `GetFillPercent` is the only one.</summary>
	public static void SetGuiPredicate(string name, float value)
	{
		if (TryGetAbiVersion() is not null)
		{
			TryNative(() => RefiiHostSetGuiPredicate(name, 2u, BitConverter.SingleToUInt32Bits(value)));
		}
	}

	/// <summary>
	/// Stops the guest running a native this host owns outright — ABI 85.
	/// </summary>
	/// <remarks>
	/// Only for a native whose side effects are inert. Owning the family is necessary and not
	/// sufficient: opening a display box pushes a GameFlow command that suspends gameplay, the
	/// minigame tally opens a screen, the golf meter plays sounds.
	/// </remarks>
	public static void SuppressGuiNative(string name)
	{
		if (TryGetAbiVersion() is not null)
		{
			TryNative(() => RefiiHostSetGuiPredicate(name, 3u, 0u));
		}
	}

	public static uint PostFrontEndAction(string name) => RefiiHostPostFrontEndAction(name);

	/// <summary>
	/// Feeds one action code to the current in-game screen's own <c>vtable+24</c> handler.
	///
	/// 36 select (the uniform <c>sub_826D58F0</c> "OnPressA"), 37 back, 39 the per-screen Y
	/// action, 59 inspect, 72/73 tab prev/next, 28..31 the directions and 32..35 their releases.
	/// The pump passes player index 1. A handler that reads the highlighted row reads the row
	/// stated by <see cref="SetHighlightedRow"/>.
	/// </summary>
	/// <remarks>B's root test (`IsHighlightedItemAtRoot`) is answered from <see cref="SetListFoldDepth"/>,
	/// not carried with the press.</remarks>
	public static uint ScreenAction(uint code) => PostFrontEndAction($"ScreenAction:{code}");

	/// <summary>
	/// Commits a menu row BY IDENTITY, the way the shipped script does: `g_Menu:SelectMenuItem`
	/// sends `GUI:PushButtonEvent(item.Name, item.EventType, item.IDLow, item.IDHigh)` — never
	/// an index — and `PushButtonEvent` is Lua, pushing onto four parallel arrays the guest's
	/// C++ drain (`sub_82370450`) pops one per tick into the current screen's `vtable+20`.
	/// Naming the row is what takes the cursor off the guest, since every list screen otherwise
	/// reads `g_Menu:GetHighlightedMenuItemData()`.
	/// <paramref name="id"/> is the FULL 32-bit row id — the halves the guest split into
	/// `Float1`/`Float2` at spawn, recombined here and split again on the way out.
	/// A ghosted row is the caller's to refuse: the script's early return is in `SelectMenuItem`,
	/// which this bypasses.
	/// </summary>
	public static uint MenuEvent(string name, int eventType, uint id) =>
		PostFrontEndAction($"MenuEvent:{name}:{eventType}:{id}");

	public static System.Collections.Generic.List<MenuRow> GetMenuRows(out ulong generation)
	{
		var rows = new System.Collections.Generic.List<MenuRow>();
		generation = 0;
		if (TryGetAbiVersion() is null || !IsGuestUp)
		{
			return rows;
		}

		byte[] name = new byte[128];
		byte[] parent = new byte[128];
		byte[] label = new byte[192];
		if (LegacyBridge is null)
		{
			return rows;
		}

		uint total;
		try
		{
			total = LegacyBridge.GetMenuRow(0, name, (uint)name.Length, parent,
				(uint)parent.Length, out uint firstId, out int firstType, out generation,
				out int firstRating);

			if (total == 0)
			{
				return rows;
			}

			LegacyBridge.GetMenuRowLabel(0, label, (uint)label.Length);
			rows.Add(new MenuRow(
				Text(name), Text(parent), firstId, firstType, firstRating, Text(label)));
			for (uint i = 1; i < total && i < 104u; ++i)
			{
				LegacyBridge.GetMenuRow(i, name, (uint)name.Length, parent, (uint)parent.Length,
					out uint id, out int type, out _, out int rating);
				LegacyBridge.GetMenuRowLabel(i, label, (uint)label.Length);
				rows.Add(new MenuRow(Text(name), Text(parent), id, type, rating, Text(label)));
			}
		}
		catch (EntryPointNotFoundException)
		{
			return rows;
		}

		return rows;

		static string Text(byte[] buffer)
		{
			int end = System.Array.IndexOf(buffer, (byte)0);
			return Encoding.UTF8.GetString(buffer, 0, end < 0 ? buffer.Length : end);
		}
	}

	/// <summary>
	/// The options screen's settings — pages 1 and 2.
	///
	/// `Breadcrumb` is the raw SIZE, a float, not an index: the row picks the last of
	/// {0.0, 0.5, 1.0, 1.5, 2.0} that is less than or equal to it.
	/// </summary>
	public readonly record struct GameOptions(
		bool Known, bool Subtitles, bool TutorialBoxes, int MultiplayerOrbs,
		bool AutoJoinable, bool InvertCamera, float Breadcrumb);

	/// <summary>
	/// The options screen's SLIDER pages — 3 and 4. Separate from <see cref="GameOptions"/>
	/// because the lifetime is: these five live on the options screen's two page controllers and
	/// exist only while that screen is open, so `Known` false means the screen is not up. Every
	/// value is 0..1, the slider's own clamp. `Speaker` is 0 TV, 1 hi-fi, 2 surround.
	/// </summary>
	public readonly record struct OptionSliders(
		bool Known, float Gamma, float Sfx, float Music, float Speech, int Speaker);

	/// <summary>Reads the options screen's sliders. See <see cref="OptionSliders"/>.</summary>
	public static OptionSliders GetOptionSliders()
	{
		if (TryGetAbiVersion() is null || !IsGuestUp)
		{
			return default;
		}

		try
		{
			if (RefiiHostGetOptionsSliders(
					out float gamma, out float sfx, out float music, out float speech,
					out uint speaker) == 0)
			{
				return default;
			}

			return new OptionSliders(true, gamma, sfx, music, speech, unchecked((int)speaker));
		}
		catch (EntryPointNotFoundException)
		{
			return default;
		}
	}

	/// <summary>
	/// The guest's expression/job timing meter object (`*(*(GUI+32)+44)`), read for drawing —
	/// the guest runs it and judges it. <see cref="Known"/> is false with no meter reachable.
	/// </summary>
	public readonly record struct ExpressionMeter(
		bool Known, bool On, int Mode, bool ArmedA, bool ArmedB, bool Latched,
		float Position, float Speed, bool HitA, bool HitB, bool Live, int Band)
	{
		/// <summary>
		/// Whether the meter is UP. Not the ON byte alone: `sub_823D1A48`, the path a plain
		/// expression takes, zeroes the mode at its head (0x823d1a70), calls
		/// `TurnOnExpressionMeter` at 0x823d1c1c and then clears that very byte one instruction
		/// later — `*(_BYTE *)a1 = 0` at 0x823d1c20 — before arming through `sub_823D2120`.
		/// So an emote runs with On and Mode both 0 while the guest's own registry-9 toggle says
		/// the meter is open, and every host test on On alone folded it shut.
		///
		/// These four are exactly what the teardown clears together, so their union cannot
		/// outlive the meter: `sub_823D1458` writes +0, +4 and +38 to 0 and drops the latch at
		/// +14 through its two armed bytes (0x823d1474..0x823d157c).
		///
		/// <see cref="Live"/> is `+38` = `+0x26`, the meter's ACTIVE LATCH: raised by
		/// `sub_823D1F98` at 0x823D1FE0 on every fill start, cleared by `TurnOffExpressionMeter`
		/// at 0x823D147C, and read by `sub_823D1A48` at 0x823D1BBC as the gate that skips its own
		/// reset block. On its own it is the most direct answer to "is the meter up".
		/// </summary>
		public bool Up => Known && (On || Mode != 0 || Latched || Live);

		/// <summary>
		/// Whether a pip is travelling. The flags say so; the mode does not.
		/// </summary>
		/// <remarks>
		/// Never gate this on the mode. `sub_823D1A48` — the path a plain expression takes —
		/// ZEROES `meter+4` at 0x823D1A70 and never writes it again. The only writers of the mode
		/// are the Lua natives: `StartExpressionMeterPip` sets 1 or 2 (`sub_82307050`,
		/// `*(meter+4) = (arg3 == 0) + 1`) and `StartBarJobFill` sets 3, used only by
		/// `qj001_jobwoodsman`, `qj002_jobblacksmith` and `qj003_jobbartender`. For the same
		/// reason `IsExpressionMeterActive`, which tests `meter+4 != 0`, reads false for a C++
		/// expression; its active latch is `+0x26` (<see cref="Live"/>) instead.
		///
		/// `sub_823D2120` raises `+0x0C` for the hero and `+0x0D` for a henchman, and seeds the
		/// position and speed behind the `+0x0E` latch.
		///
		/// The latch is part of the gate: `sub_822ACBF8` tests both terms and DESTROYS its draw
		/// item when the pair goes false:
		///
		///     822acc94  if ( *(_BYTE *)a1 || *(_BYTE *)(a1 + 1) ) v8 = 1;   ; +12 || +13
		///     822accb4  if ( v8 && *(_BYTE *)(a1 + 2) )                     ; && +14
		///     822ace74  sub_82A97368(...)                                   ; else destroy
		///
		/// (`a1` is `meter+12`, so `a1+2` is `meter+14`.) `sub_823D1D40` drops the arm bytes one
		/// at a time and only clears the latch once neither remains, so the two disagree for the
		/// window between one player finishing and the other.
		/// </remarks>
		public bool PipRunning => Known && (ArmedA || ArmedB) && Latched;
	}

	/// <summary>
	/// The targeted-citizen readout's own record, as `sub_82176808` rebuilds it each HUD tick.
	///
	/// <see cref="Present"/> is the guest's raise BYTE, not a channel heuristic: `sub_823FD8E8`
	/// sets it and `sub_823FD9B0` clears it. <see cref="SlideSet"/> is the opinion axis + 1,
	/// stated VERBATIM on registry 10 — 1 love, 2 fear, 3 ugly.
	///
	/// MARRY AND DIVORCE ARE NOT IN THE ORDER THEY LOOK: the record's +36/+40 publish under
	/// `TargetedDivorce` and +44/+48 under `TargetedMarry` (0x823fd884 / 0x823fd8c4). Both
	/// toggles always publish; only one of the two VALUES does.
	/// </summary>
	public readonly record struct TargetedQuery(
		bool Known, bool Present, uint Entity, bool Gift, float GiftValue, bool Button,
		int SlideSet, bool Divorce, float DivorceValue, bool Marry, float MarryValue,
		float Opinion);

	[ThreadStatic]
	private static float[]? _expressionMeterValues;

	public static ExpressionMeter GetExpressionMeter()
	{
		if (LegacyBridge is null)
		{
			return default;
		}

		float[] values = _expressionMeterValues ??= new float[11];
		uint count;
		try
		{
			count = LegacyBridge.GetExpressionMeter(values, (uint)values.Length);
		}
		catch (EntryPointNotFoundException)
		{
			return default;
		}

		if (count < 11u)
		{
			return default;
		}

		return new ExpressionMeter(
			true, values[0] != 0f, (int)values[1], values[2] != 0f, values[3] != 0f,
			values[4] != 0f, values[5], values[6], values[7] != 0f, values[8] != 0f,
			values[9] != 0f, (int)values[10]);
	}

	/// <summary>
	/// The hero's inventory, one entry per RECORD, which is not one item: the guest keeps an
	/// `std::list` of records each carrying a `Count`, and the item count is their sum (what
	/// `GetNumberOfItems` returns). `RecordId` is not unique either — two records share one id
	/// whenever the first still holds instance data.
	/// </summary>
	/// <summary>
	/// The active sales and shortages — the world map's `Sales`. `NameKey` is FNV-1 of the
	/// event's text tag, taken from the record as a raw hash, so nothing but numbers crosses.
	/// </summary>
	/// <summary>
	/// One sale or shortage, as its page needs it. The three keys are Babel key HASHES, not
	/// tags — the guest hashed them when the sale activated — so they resolve through the book
	/// by key rather than by name. <paramref name="DaysLeft"/> is the guest's own
	/// `Duration - today + activationDay`, and <paramref name="Multiplier"/> is signed against
	/// 1.0: below is a sale, above a shortage, and the page shows `(m - 1) * 100` as a percent.
	/// </summary>
	public readonly record struct Sale(
		uint NameKey, uint DescriptionKey, uint RegionKey, int DaysLeft, float Multiplier)
	{
		public bool IsShortage => Multiplier > 1f;
	}

	/// <summary>
	/// The fast-travel regions that have at least one active stop — the world map's `Regions`.
	/// Each is FNV-1 of the region's NAME, which is its own Babel key, so no string crosses the
	/// boundary and a misread name resolves to nothing rather than to rubbish.
	/// </summary>
	/// <summary>
	/// The fast-travel regions with an active stop, each with the ORDINAL that identifies it.
	///
	/// The ordinal, not the name, is the identity: event 41's handler `sub_826C7E90` takes the
	/// row's `Float1`, subtracts the 999 the spawner added, and indexes the guest's own walk of
	/// the region container with it. That walk counts every non-null entry, so a region with no
	/// active stop still consumes an ordinal even though no row is ever spawned for it.
	/// </summary>
	/// <summary>
	/// The inventory screen's mode — 1 Items, 3 Weapons, 4 Clothing, 0 when unknown.
	///
	/// Screen 15 is one screen with three lists, chosen by a word at `screen+372` that
	/// `sub_829B0A58` branches on. Without it the screen cannot be bound to a menu template by
	/// its id alone: the weapons list would come up holding the item categories.
	/// </summary>
	public static uint GetInventoryScreenMode()
	{
		if (TryGetAbiVersion() is null || !IsGuestUp || LegacyBridge is null)
		{
			return 0u;
		}

		return TryNative(() => LegacyBridge.GetInventoryScreenMode(), 0u);
	}

	/// <summary>
	/// The upgrade-furniture screen's targeted piece (screen 26) — its component 68 as the page
	/// fillers read it, and the building's value multiplier. See <c>Furniture</c> in hero_derived.h.
	/// </summary>
	public readonly record struct Furniture(
		bool Known, bool Gate, int Installed, int Kind, int Type, int[] Values, float Multiplier);

	private static readonly uint[] _spellAssignScratch = new uint[14];

	/// <summary>
	/// Zero-allocation read of assigned spell slot hashes into <paramref name="outAssigned"/>.
	/// Returns true when known.
	/// </summary>
	public static bool TryGetSpellAssign(Span<int> outAssigned)
	{
		int slots = Math.Min(outAssigned.Length, SpellAssignState.Slots);
		for (int i = 0; i < slots; ++i)
		{
			outAssigned[i] = -1;
		}

		if (TryGetAbiVersion() is null || !IsGuestUp || LegacyBridge is null)
		{
			return false;
		}

		try
		{
			LegacyBridge.GetSpellAssign(_spellAssignScratch);
		}
		catch (EntryPointNotFoundException)
		{
			return false;
		}

		if (_spellAssignScratch[0] == 0u)
		{
			return false;
		}

		for (int i = 0; i < slots; ++i)
		{
			uint v = _spellAssignScratch[1 + i];
			outAssigned[i] = v == uint.MaxValue ? -1 : (int)v;
		}
		return true;
	}

	/// <summary>Reads the will assignment state. Never null; unknown reads as an empty state.</summary>
	public static SpellAssignState GetSpellAssign()
	{
		var assigned = new int[SpellAssignState.Slots];
		var offered = new uint[SpellAssignState.Slots];
		for (int i = 0; i < assigned.Length; ++i)
		{
			assigned[i] = -1;
		}

		if (TryGetAbiVersion() is null || !IsGuestUp || LegacyBridge is null)
		{
			return new SpellAssignState(0u, assigned, offered, -1, false, false);
		}

		uint[] words = new uint[14];
		try
		{
			LegacyBridge.GetSpellAssign(words);
		}
		catch (EntryPointNotFoundException)
		{
			return new SpellAssignState(0u, assigned, offered, -1, false, false);
		}

		for (int i = 0; i < SpellAssignState.Slots; ++i)
		{
			assigned[i] = words[1 + i] == uint.MaxValue ? -1 : (int)words[1 + i];
			offered[i] = words[6 + i];
		}

		return new SpellAssignState(
			words[0], assigned, offered,
			words[11] == uint.MaxValue ? -1 : (int)words[11],
			words[12] != 0, words[13] != 0);
	}

	/// <summary>
	/// The quick spell wheel's cursor as the guest's own widget holds it — see
	/// RefiiHostGetSpellWheel. <see cref="Engine_UiModel.SpellWheelState.Known"/> is false while
	/// the wheel is closed, when its tables are uninitialised heap.
	/// </summary>
	public static Engine_UiModel.SpellWheelState GetSpellWheel(int player)
	{
		if (TryGetAbiVersion() is null || !IsGuestUp || LegacyBridge is null)
		{
			return default;
		}

		uint[] words = _spellWheelWords ??= new uint[53];
		try
		{
			if (LegacyBridge.GetSpellWheel((uint)player, words, (uint)words.Length) == 0)
			{
				return default;
			}
		}
		catch (EntryPointNotFoundException)
		{
			return default;
		}

		return DecodeSpellWidget(words);
	}

	internal static Engine_UiModel.SpellWheelState DecodeSpellWidget(uint[] words)
	{
		var counts = new int[Engine_UiModel.SpellAssignState.Slots];
		var cells = new int[Engine_UiModel.SpellAssignState.Slots];
		var lists = new int[Engine_UiModel.SpellAssignState.Slots][];
		for (int r = 0; r < counts.Length; ++r)
		{
			counts[r] = (int)words[3 + r];
			cells[r] = (int)words[8 + r];
			lists[r] = new int[counts[r]];
			for (int c = 0; c < counts[r]; ++c)
			{
				lists[r][c] = (int)words[13 + (8 * r) + c];
			}
		}

		return new Engine_UiModel.SpellWheelState(
			words[0], (int)words[1], unchecked((int)words[2]), counts, cells, lists);
	}

	[System.ThreadStatic]
	private static uint[]? _spellWheelWords;

	/// <summary>
	/// Puts a will on a d-pad slot, through the guest's own committing wrapper. Commit on
	/// LEFT/RIGHT, not on A: the guest's widget writes the moment the carousel moves
	/// (`sub_826B5330` / `sub_826B5240`), while A copies the current row's will down into every
	/// later row that also offers it.
	///
	/// The writer validates nothing, so only send a pair
	/// <see cref="SpellAssignState.Offers"/> admits.
	/// </summary>
	public static uint AssignSpell(int slot, int spell, int player = 1) =>
		PostFrontEndAction(player == 2 ? $"SpellAssign:{slot}:{spell}:2" : $"SpellAssign:{slot}:{spell}");

	/// <summary>
	/// What the guest would gate its own New Game and Load Game entries on. Two of the three
	/// numbers are plain guest memory; the count is a guest CALL and so arrives from the tick
	/// pump's sample rather than live. See RefiiHostGetSaveState.
	/// </summary>
	public static SaveState GetSaveState()
	{
		if (LegacyBridge is null)
		{
			return new SaveState(false, -1, 0);
		}
		try
		{
			LegacyBridge.GetSaveState(out uint signedIn, out int count, out uint limit);
			return new SaveState(signedIn != 0, count, (int)limit);
		}
		catch (EntryPointNotFoundException)
		{
			// An older native library. Unknown rather than empty, so the caller holds the entry
			// back instead of asserting there are no saves.
			return new SaveState(false, -1, 0);
		}
	}

	/// <summary>
	/// Loads the save at <paramref name="index"/> in the guest's own enumerated list — an INDEX,
	/// not a name: the guest identifies a save by the address of its handle slot inside its own
	/// vector (`Frontend_SetStartGameTarget` takes `*(screen+84) + 4*i` and
	/// `*(screen+148) + 40*i + 12`). Posted, not called: the commit allocates, rewrites
	/// `dword_83496AB8` and mutates refcounts non-atomically, so it must run on the tick thread.
	/// </summary>
	public static uint LoadSave(int index) => PostFrontEndAction($"LoadSave:{index}");

	/// <summary>
	/// The languages the guest has installed, in its own table order.
	/// <see cref="Language.Name"/> is the DISPLAY NAME the guest spawns its menu entry with, not
	/// the locale code — `sub_826E1C98` hands it to the spawner and the front end resolves it
	/// through Babel, so a caller should use the same book. The INDEX is the row: language
	/// entries are dispatched by command 302 with that index, never by name.
	/// </summary>
	public static System.Collections.Generic.List<Language> GetLanguages()
	{
		var languages = new System.Collections.Generic.List<Language>();

		// IsGuestUp, NOT IsRunning: IsRunning is false once the guest is past its boot, which
		// is precisely when the front end asks.
		if (TryGetAbiVersion() is null || !IsGuestUp)
		{
			return languages;
		}

		var names = new byte[2048];
		uint count;
		uint current;

		try
		{
			count = RefiiHostGetLanguages(out current, names, (uint)names.Length);
		}
		catch (EntryPointNotFoundException)
		{
			// An older native library. Degrade to "no languages" rather than throwing: a menu
			// that throws while being built takes the whole front end with it.
			return languages;
		}

		int at = 0;
		for (uint i = 0; i < count; ++i)
		{
			int end = System.Array.IndexOf(names, (byte)0, at);
			if (end < 0)
			{
				break;
			}

			languages.Add(new Language(
				(int)i,
				System.Text.Encoding.UTF8.GetString(names, at, end - at),
				i == current));
			at = end + 1;
		}

		return languages;
	}

	/// <summary>
	/// The locale code of the language the guest is running in ("en-uk", "hu-hu", ...): the
	/// current row of its installed-language table, the code it hands XLip when it switches.
	/// Null when no guest is up, the table is not built yet, or the native library predates it —
	/// the caller keeps the culture it has rather than guessing one.
	/// </summary>
	public static string? GetCurrentCulture()
	{
		if (TryGetAbiVersion() is null || !IsGuestUp)
		{
			return null;
		}

		var code = new byte[32];
		uint length;
		try
		{
			length = RefiiHostGetCurrentCulture(code, (uint)code.Length);
		}
		catch (EntryPointNotFoundException)
		{
			return null;
		}

		return length == 0 || length >= code.Length
			? null
			: System.Text.Encoding.ASCII.GetString(code, 0, (int)length);
	}

	/// <summary>The chosen loading art, or null when there is no loading screen.</summary>
	public static LoadingArt? GetLoadingScreenArt()
	{
		var buffer = new byte[128];
		try
		{
			uint ok = RefiiHostGetLoadingScreenArt(
				out uint type, out uint body, buffer, (uint)buffer.Length);
			if (body == 0 && ok == 0)
			{
				return null;
			}

			int end = System.Array.IndexOf(buffer, (byte)0);
			return new LoadingArt(type, body,
				System.Text.Encoding.UTF8.GetString(buffer, 0, end < 0 ? 0 : end));
		}
		catch (EntryPointNotFoundException)
		{
			return null;
		}
	}

	/// <summary>The handshake, or null when no loading screen object exists.</summary>
	public static LoadingScreen? GetLoadingScreen()
	{
		if (TryGetAbiVersion() is null || !IsGuestUp)
		{
			return null;
		}

		return RefiiHostGetLoadingScreen(out uint manager, out uint screen, out float fade,
			out uint requested, out uint done) != 0
			? new LoadingScreen(manager, screen, fade, requested != 0, done != 0)
			: null;
	}

	/// <summary>
	/// Whether the GUI the guest has up is its front end's: the title's bridge says which
	/// construction it published, and only then do <see cref="TryGetFrontEnd"/>'s fields mean
	/// anything.
	/// </summary>
	public static bool FrontEndGuiIsUp => (LegacyBridge?.FrontEndGuiIsUp() ?? 0) != 0;

	/// <summary>The front end's ten words, read per thread: asked several times a frame.</summary>
	[ThreadStatic]
	private static uint[]? _frontEndScratch;

	/// <summary>
	/// The guest's live front-end state.
	///
	/// <paramref name="state"/> is the screen's own state int. On the title screen the
	/// proven values are 9 legal sequence, 0 idle, 8 attract video, 10 start sequence,
	/// 11 handing over to the menu, 12 dialog. <paramref name="canPressA"/> is the flag
	/// the title's "CAN_PRESS_A" event sets — A is ignored until it is true.
	/// </summary>
	/// <summary>
	/// The raw eight words behind <see cref="TryGetFrontEnd"/>: the GUI object, the ACTIVE
	/// screen, which one it is, state, press-A-armed, cursor, scene slide, slide count.
	/// <see cref="Refii.Ui.Engine_UiModel.FrontEndScreen.None"/> is not "no screen" — it is a
	/// screen that is neither the title nor the menu, which is what the front end hands over to.
	/// </summary>
	public static uint[]? GetFrontEndRaw()
	{
		if (LegacyBridge is null)
		{
			return null;
		}
		uint[] words = new uint[10];
		return LegacyBridge.GetFrontEnd(words) != 0 ? words : null;
	}

	public static bool TryGetFrontEnd(
		out FrontEndScreen screen, out uint state, out bool canPressA, out uint cursor,
		out int sceneSlide, out int slideCount)
	{
		uint[] words = _frontEndScratch ??= new uint[10];
		int ok = LegacyBridge?.GetFrontEnd(words) ?? 0;

		screen = (FrontEndScreen)words[2];
		state = words[3];
		canPressA = words[4] != 0;
		cursor = words[5];
		sceneSlide = (int)words[6];
		slideCount = (int)words[7];
		return ok != 0;
	}

	/// <summary>Where the front end got to, for telling its failure modes apart.</summary>
	public readonly record struct FrontEndInit(
		uint LogoCell, uint ButtonCell, uint LogoReady, uint ButtonReady,
		uint Presentation, bool Stamped)
	{
		/// <summary>
		/// Whether the front end's Init ever ran. The constructor zeroes both cells and only
		/// Init writes them, so two nulls is the one unambiguous reading here.
		/// </summary>
		public bool InitRan => LogoCell != 0u || ButtonCell != 0u;

		/// <summary>
		/// Whether `sub_82379170` will get past its gate. Both cells must report ready or the
		/// whole front-end frame is discarded and the title can never tick.
		/// </summary>
		public bool TickGatePasses => LogoReady != 0u && ButtonReady != 0u;
	}

	/// <summary>The front end's init and gate state, or null when there is no front-end GUI.</summary>
	public static FrontEndInit? TryGetFrontEndInit()
	{
		if (LegacyBridge is null)
		{
			return null;
		}
		uint[] words = new uint[6];
		if (LegacyBridge.GetFrontEndInit(words) == 0)
		{
			return null;
		}

		return new FrontEndInit(words[0], words[1], words[2], words[3], words[4], words[5] != 0u);
	}

	[System.ThreadStatic]
	private static uint[]? _presentationWords;

	[System.ThreadStatic]
	private static byte[]? _presentationNames;

	/// <summary>
	/// Every presentation the guest has live — the HUD, whichever menus are open, and the front
	/// end — all from one registry. The front end's own "active screen" field sees only one
	/// screen, and only before the game takes over.
	/// </summary>
	public static List<Presentation> GetPresentations()
	{
		if (LegacyBridge is null)
		{
			return new List<Presentation>();
		}
		uint count = LegacyBridge.GetPresentations(null, 0, null, 0);
		if (count == 0)
		{
			return new List<Presentation>();
		}

		// Headroom: the guest mutates the registry while this reads, so the second call can find
		// more than the probe. Stride 5 since ABI 38 — two words say whether it is on screen.
		int neededWords = (int)(count * 5 + 32);
		int neededNames = (int)(count * 96 + 512);
		if (_presentationWords is null || _presentationWords.Length < neededWords)
		{
			_presentationWords = new uint[Math.Max(neededWords, 128)];
		}
		if (_presentationNames is null || _presentationNames.Length < neededNames)
		{
			_presentationNames = new byte[Math.Max(neededNames, 2048)];
		}
		uint[] words = _presentationWords;
		byte[] names = _presentationNames;
		uint written = LegacyBridge.GetPresentations(
			words, (uint)neededWords, names, (uint)neededNames);

		int usable = (int)Math.Min(written, (uint)(neededWords / 5));
		var live = new List<Presentation>(usable);
		for (int i = 0; i < usable; ++i)
		{
			uint offset = words[i * 5 + 2];
			string name = string.Empty;
			if (offset != 0xFFFFFFFFu && offset < neededNames)
			{
				int end = (int)offset;
				while (end < neededNames && names[end] != 0)
				{
					++end;
				}

				name = Encoding.ASCII.GetString(names, (int)offset, end - (int)offset);
			}

			live.Add(new Presentation(
				words[i * 5], words[i * 5 + 1], name, words[i * 5 + 3], words[i * 5 + 4]));
		}

		return live;
	}

	/// <summary>The four-argument form, for callers that only want the screen state.</summary>
	public static bool TryGetFrontEnd(
		out FrontEndScreen screen, out uint state, out bool canPressA, out uint cursor) =>
		TryGetFrontEnd(out screen, out state, out canPressA, out cursor, out _, out _);

	[DllImport(Library)]
	private static extern uint RefiiHostGetWorldSprites(
		[Out] uint[] words, uint wordCapacity, [Out] float[] values, uint valueCapacity,
		[Out] byte[] text, uint textCapacity, uint maxIcons);

	[DllImport(Library)]
	private static extern uint RefiiHostGetWorldIcons(
		out uint flags, [Out] uint[] types, [Out] uint[] entities, uint maxIcons);

	[DllImport(Library)]
	private static extern uint RefiiHostGetHudMeters([Out] uint[]? hashes, [Out] float[]? values, uint capacity);

	[DllImport(Library)]
	private static extern uint RefiiHostGetHudPulsers([Out] uint[]? hashes, [Out] float[]? phases, uint capacity);

	[DllImport(Library)]
	private static extern uint RefiiHostGetHudPulserStates([Out] uint[]? hashes, [Out] float[]? phases, [Out] uint[]? modes, uint capacity);

	[DllImport(Library)]
	private static extern uint RefiiHostGetHudTexts([Out] uint[]? hashes, uint capacity, [Out] byte[]? text, uint textCapacity);

	[DllImport(Library)]
	private static extern void RefiiHostSetGuiPredicate([MarshalAs(UnmanagedType.LPUTF8Str)] string name, uint kind, uint bits);

	[DllImport(Library)]
	private static extern uint RefiiHostTakeGuiNativeCalls(
		byte[] outUtf8, uint utf8Capacity, byte[] outKinds, uint kindsCapacity, uint maxRecords);

	[DllImport(Library)]
	private static extern void RefiiHostGuiNativeCounters(
		out ulong outIntercepted, out uint outPending, out uint outNamed);

	[DllImport(Library)]
	private static extern int RefiiHostGetPauseState(
		out uint screenId, out uint modalId, out uint modalMode, out uint currentTab);

	[DllImport(Library)]
	private static extern uint RefiiHostPostFrontEndAction([MarshalAs(UnmanagedType.LPUTF8Str)] string name);

	[DllImport(Library)]
	private static extern uint RefiiHostGetLanguages(
		out uint current, byte[] names, uint capacity);

	[DllImport(Library)]
	private static extern uint RefiiHostGetCurrentCulture(byte[] code, uint capacity);

	[DllImport(Library)]
	private static extern uint RefiiHostGetLoadingScreenArt(
		out uint type, out uint body, byte[] name, uint capacity);

	[DllImport(Library)]
	private static extern int RefiiHostGetLoadingScreen(
		out uint manager, out uint screen, out float fade, out uint requested, out uint done);

	/// <summary>States the highlighted row of an in-game screen's Godot list — what the guest's
	/// highlighted-row reader answers with (gui_menu_hooks.cpp). Screen 0 clears it.</summary>
	public static void SetHighlightedRow(uint screen, int eventType, int id, string name, string label)
	{
		if (TryGetAbiVersion() is null || LegacyBridge is null)
		{
			return;
		}

		try
		{
			LegacyBridge.SetHighlightedRow(screen, eventType, id, name, label);
		}
		catch (System.EntryPointNotFoundException)
		{
		}
	}

	[DllImport(Library)]
	private static extern uint RefiiHostTakeToldStatements(uint[] outWords, uint capacity);

	[DllImport(Library)]
	private static extern uint RefiiHostTakeToldTexts(uint[] outWords, uint wordCapacity, ushort[] units, uint unitCapacity);

	[DllImport(Library)]
	private static extern uint RefiiHostToldHeadlessFile(uint presentation, uint serial, [Out] byte[] output, uint capacity);

	[DllImport(Library)]
	private static extern int RefiiHostToldHeadlessElement(uint presentation, uint serial, uint id, out uint parentId, out uint nameHash);

		[System.ThreadStatic]
		private static uint[]? _hudMeterHashes;

		[System.ThreadStatic]
		private static float[]? _hudMeterValues;

		public static Dictionary<uint, float> GetHudMeters()
		{
			var dictionary = new Dictionary<uint, float>();
			FillHudMeters(dictionary);
			return dictionary;
		}

		/// <summary><see cref="GetHudMeters"/> into a dictionary the caller reuses (cleared first).</summary>
		public static void FillHudMeters(Dictionary<uint, float> dictionary)
		{
			dictionary.Clear();
			if (!TryGetAbiVersion().HasValue || !IsGuestUp)
			{
				return;
			}
			uint[] array = _hudMeterHashes ??= new uint[256];
			float[] array2 = _hudMeterValues ??= new float[256];
			const uint cap = 128u;
			uint num;
			try
			{
				num = RefiiHostGetHudMeters(array, array2, cap);
			}
			catch (EntryPointNotFoundException)
			{
				return;
			}
			if (num > cap)
			{
				GD.PushWarning($"[host] the guest holds {num} HUD meters, more than the {cap} asked for — the tail was not read");
				num = cap;
			}
			for (uint num2 = 0u; num2 < num; num2++)
			{
				dictionary[array[num2]] = array2[num2];
			}
		}

		private static uint[]? _hudPulserModes;

		/// <summary>
		/// The HUD's pulsers — registry 4 — keyed by `FNV1(PulserName)`: each one's loop PHASE 0..1
		/// (`rec+20`) and whether it RUNS (`rec+12`: 0 looping, 1 finishing its loop, 2 stopped; the
		/// stop zeroes the phase and applies tick 0). The guest advances a running one; the host
		/// runs it on its own clock between statements and holds a stopped one still.
		/// </summary>
		public static Dictionary<uint, Refii.Ui.Engine_UiSource.HudPulser> GetHudPulsers()
		{
			var dictionary = new Dictionary<uint, Refii.Ui.Engine_UiSource.HudPulser>();
			FillHudPulsers(dictionary);
			return dictionary;
		}

		/// <summary><see cref="GetHudPulsers"/> into a dictionary the caller reuses (cleared first).</summary>
		public static void FillHudPulsers(Dictionary<uint, Refii.Ui.Engine_UiSource.HudPulser> dictionary)
		{
			dictionary.Clear();
			if (!TryGetAbiVersion().HasValue || !IsGuestUp)
			{
				return;
			}
			uint[] array = _hudMeterHashes ??= new uint[256];
			float[] array2 = _hudMeterValues ??= new float[256];
			uint[] modes = _hudPulserModes ??= new uint[256];
			const uint cap = 64u;
			uint num;
			bool stated = true;
			try
			{
				num = RefiiHostGetHudPulserStates(array, array2, modes, cap);
			}
			catch (EntryPointNotFoundException)
			{
				// A bridge before 223 states the phase alone; a pulser it lists is taken as running.
				stated = false;
				try
				{
					num = RefiiHostGetHudPulsers(array, array2, cap);
				}
				catch (EntryPointNotFoundException)
				{
					return;
				}
			}
			if (num > cap)
			{
				num = cap;
			}
			for (uint i = 0u; i < num; i++)
			{
				dictionary[array[i]] = new Refii.Ui.Engine_UiSource.HudPulser(array2[i], !stated || modes[i] != 2u);
			}
		}

		public static Dictionary<uint, string> GetHudTexts()
		{
			var dictionary = new Dictionary<uint, string>();
			FillHudTexts(dictionary);
			return dictionary;
		}

		/// <summary>The last string decoded for each HUD text, with the bytes it came from.</summary>
		[System.ThreadStatic]
		private static Dictionary<uint, (byte[] Bytes, string Text)>? _hudTextDecoded;

		/// <summary>
		/// <see cref="GetHudTexts"/> into a dictionary the caller reuses (cleared first). A text
		/// whose bytes are unchanged since the last read is the same string, not a new decode.
		/// </summary>
		public static void FillHudTexts(Dictionary<uint, string> dictionary)
		{
			dictionary.Clear();
			if (!TryGetAbiVersion().HasValue || !IsGuestUp)
			{
				return;
			}
			uint[] array = _hudTextHashes ??= new uint[64];
			byte[] array2 = _hudTextBytes ??= new byte[8192];
			System.Array.Clear(array);
			System.Array.Clear(array2);
			uint num;
			try
			{
				num = RefiiHostGetHudTexts(array, (uint)array.Length, array2, (uint)array2.Length);
			}
			catch (EntryPointNotFoundException)
			{
				return;
			}
			if (num > array.Length)
			{
				GD.PushWarning($"[host] the guest holds {num} HUD texts, more than the {array.Length} asked for — the tail was not read");
				num = (uint)array.Length;
			}
			int num2 = 0;
			for (uint num3 = 0u; num3 < num; num3++)
			{
				if (num2 >= array2.Length)
				{
					break;
				}
				int num4 = Array.IndexOf(array2, (byte)0, num2);
				if (num4 < 0)
				{
					break;
				}
				dictionary[array[num3]] = DecodeHudText(array[num3], array2.AsSpan(num2, num4 - num2));
				num2 = num4 + 1;
			}
		}

		private static string DecodeHudText(uint hash, ReadOnlySpan<byte> bytes)
		{
			Dictionary<uint, (byte[] Bytes, string Text)> decoded = _hudTextDecoded ??= new();
			if (decoded.TryGetValue(hash, out (byte[] Bytes, string Text) last) && bytes.SequenceEqual(last.Bytes))
			{
				return last.Text;
			}

			string text = Encoding.UTF8.GetString(bytes);
			decoded[hash] = (bytes.ToArray(), text);
			return text;
		}

	/// <summary>
	/// The loading screen's take-down handshake — see RefiiHostGetLoadingScreen. <c>Fade</c>
	/// counts 1.0 down to ~0 at 1/15 per render-thread tick; <c>Requested</c> is set by the game
	/// thread just before it blocks on an INFINITE wait; <c>Done</c> is latched by the render
	/// thread when it signals. Fade pinned at 1.0 with Requested and no Done is the stall.
	/// </summary>
	public readonly record struct LoadingScreen(
		uint Manager, uint Screen, float Fade, bool Requested, bool Done);

	/// <summary>
	/// Reads the screen manager whole: the current screen and every presentation it owns.
	/// Null when there is no screen manager, which is the case before the game starts.
	/// </summary>
	/// <remarks>
	/// Cached on the words: this is asked several times a frame (`OwnedScreenId`,
	/// `PresentationFor`, the book set) and the map changes only when a screen is constructed.
	/// The guest is still read every call; only the rebuild is skipped, and only when all 36
	/// words match the ones the cached answer was built from.
	/// </remarks>
	public static InGameScreens? GetInGameScreens()
	{
		uint[] words = _screenWords ??= new uint[36];
		if (LegacyBridge is null || LegacyBridge.GetInGameScreen(words) == 0)
		{
			_screenCache = null;
			_screenWordsSeen = null;
			return null;
		}

		if (_screenWordsSeen is { } seen &&
			System.MemoryExtensions.SequenceEqual<uint>(words, seen))
		{
			return _screenCache;
		}

		var owned = new System.Collections.Generic.Dictionary<uint, int>();
		for (int id = 0; id < 30; ++id)
		{
			// A slot is null until that screen has been constructed, and most stay null for a
			// whole session — only the screens the player actually opens are ever built.
			uint presentation = words[4 + id];
			if (presentation != 0)
			{
				owned[presentation] = id;
			}
		}

		if (words[35] != 0)
		{
			owned[words[35]] = (int)words[34];
		}

		var built = new InGameScreens((InGameScreen)words[3], owned);
		_screenWordsSeen ??= new uint[36];
		System.Array.Copy(words, _screenWordsSeen, words.Length);
		_screenCache = built;
		return built;
	}

	[System.ThreadStatic]
	private static uint[]? _screenWords;

	[System.ThreadStatic]
	private static uint[]? _screenWordsSeen;

	[System.ThreadStatic]
	private static InGameScreens? _screenCache;


	/// <summary>
	/// The crime screen's arrest notice. Both strings are already localised — the guest's opener
	/// composed them through Babel — so they are drawn verbatim, not resolved again.
	/// </summary>
	public readonly record struct CrimeScreen(
		bool Known, int Fine, bool CanPayFine, bool CanServe, string Charge, string Service);

	/// <summary>One completed quest, as the logbook's page shows it.</summary>
	public readonly record struct CompletedQuest(uint Record, int Money, int Renown, string Conclusion);


	[DllImport(Library)]
	private static extern int RefiiHostGetOptionsSliders(
		out float outGamma, out float outSfx, out float outMusic, out float outSpeech,
		out uint outSpeaker);


	/// <summary>
	/// Which loading screen the guest picked — its type and the texture name it chose. The
	/// loading screen is NOT a Gameface presentation: `sub_8235F108` submits direct textured
	/// quads, so this pair is the whole interface. The name is read through an LHString handle
	/// — two dereferences from `screen+272`; every writer is `sub_822651A0(a1 + 272, ...)`.
	/// `Body` is reported so a wrong indirection shows an address rather than an empty name.
	/// </summary>
	public readonly record struct LoadingArt(uint Type, uint Body, string Name);

}
