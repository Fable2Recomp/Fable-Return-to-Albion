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
		if (_pauseState is { } up && _screenOnPeer != 0u && up.ScreenId == _screenOnPeer)
		{
			_pauseState = null;
		}

		return _pauseState;
	}

	/// <summary>
	/// A SCREEN THE CO-OP PEER SHOWS FOR ITS PLAYER: this machine's guest has it up, but it is answered on
	/// the other machine — an online host's arrest of player two, whose crime page is the joiner's
	/// (GameUiCoopConsent). While set, this machine reports that screen as not up (the pause state and the
	/// screen manager's current screen and presentation), so nothing here draws it or takes input for it. 0 none.
	/// </summary>
	public static uint ScreenOnPeer
	{
		get => _screenOnPeer;
		set
		{
			if (_screenOnPeer != value)
			{
				_screenOnPeer = value;
				_screenCache = null;
				_pauseStateGuestFrame = uint.MaxValue;
				_pauseStateProcessFrame = ulong.MaxValue;
			}
		}
	}

	private static uint _screenOnPeer;

	/// <summary>The screen the guest states as up, whatever <see cref="ScreenOnPeer"/> hides; null outside the game.</summary>
	public static uint? StatedScreenRaw()
	{
		if (TryGetAbiVersion() is null || !IsInGame)
		{
			return null;
		}

		try
		{
			return RefiiHostStatedScreen();
		}
		catch (EntryPointNotFoundException)
		{
			return null;
		}
	}

	private static PauseState? _pauseState;

	private static uint _pauseStateGuestFrame;

	private static ulong _pauseStateProcessFrame = ulong.MaxValue;

	/// <summary>
	/// Picks a pause tab: the guest's own tab push runs on its next tick (pump action
	/// <c>PauseTab:n</c>).
	/// </summary>
	/// <remarks>
	/// Tabs: 2 map, 3 abilities, 4 items, 5 weapons, 6 clothing, 7 logbook, 8 options. Refused
	/// off the pause root, under a box, or for the tab already shown. The guest's push does not
	/// re-check the unlock flags, so a ghosted entry must never reach this call.
	/// </remarks>
	public static bool PauseTabSelect(uint tab)
	{
		if (tab < 2u || tab > 8u || GetPauseState() is not { } pause ||
			pause.ScreenId != 0u || pause.ModalId != 0u || pause.CurrentTab == tab)
		{
			return false;
		}

		PostFrontEndAction("PauseTab:" + tab);
		return true;
	}

	/// <summary>The words a title's own calls state by key (payload_bridge.h).</summary>
	public enum StatedValue : uint
	{
		AbilitiesAssignMode = 1,
		FlowTopVtable = 2,
		FlowDepth = 3,
		LoadingFixedArt = 4,
		LoadingTextOnly = 5,
		LoadingQuitFade = 6,
		OptionGamma = 7,
		OptionSfx = 8,
		OptionMusic = 9,
		OptionSpeech = 10,
		OptionSpeaker = 11,
		OptionLevelsStated = 12,
		FrontEnd = 13,
		Rumble = 14,
		PendingMelee = 15,
		PendingRanged = 16,
		ExperienceShown = 17,
		FrontEndMode = 18,
		WorldHeld = 19,
		AbilityDiscardGate = 20,
		CoopTetherDistance = 21,
		CoopTetherSeparation = 22,
		CoopTetherSerial = 23,
		CoopLocalPartner = 24,
		PartnerPlayerIcons = 25,
		JobWorker = 26,
		GoldenCockUses = 27,
		InGame = 56,
		CurrentCulture = 57,
		HeroTextSuffix = 58,
		BackbufferWidth = 59,
		BackbufferHeight = 60,
	}

	private static readonly uint[] _statedCacheValues = new uint[64];
	private static readonly long[] _statedCacheFrames = new long[64];

	/// <summary>The word the guest's own call last stated under <paramref name="key"/>; 0 until one is.</summary>
	public static uint Stated(StatedValue key)
	{
		if (TryGetAbiVersion() is null)
		{
			return 0u;
		}

		uint idx = (uint)key;
		if (idx < (uint)_statedCacheValues.Length)
		{
			long stamp = CacheFrameKey();
			if (_statedCacheFrames[idx] == stamp)
			{
				return _statedCacheValues[idx];
			}

			uint value = RefiiHostStatedValue(idx);
			_statedCacheValues[idx] = value;
			_statedCacheFrames[idx] = stamp;
			return value;
		}

		return RefiiHostStatedValue(idx);
	}

	private static uint[] _partnerFadeEntities = new uint[64];
	private static float[] _partnerFadeAlphas = new float[64];

	/// <summary>
	/// Player two's camera's fade book (both titles): each entity player two's camera has faded, by guest address,
	/// and the camera alpha it gives it, as the core camera chunk stated it at the end of player two's last fade-up
	/// (Refii._partner_camera_alphas). The renderable's own camera alpha is player one's camera's. Fills
	/// <paramref name="into"/> (cleared first); returns the statement serial, 0 before the first or without a guest.
	/// </summary>
	public static uint PartnerCameraAlphas(System.Collections.Generic.Dictionary<uint, float> into)
	{
		uint serial = 0u;
		PartnerCameraAlphas(into, ref serial);
		return serial;
	}

	public static bool PartnerCameraAlphas(System.Collections.Generic.Dictionary<uint, float> into, ref uint serial)
	{
		if (TryGetAbiVersion() is null || !IsGuestUp)
		{
			bool had = into.Count != 0;
			into.Clear();
			serial = 0u;
			return had;
		}

		uint held = RefiiHostGetPartnerCameraAlphas(serial, _partnerFadeEntities, _partnerFadeAlphas,
			(uint)_partnerFadeEntities.Length, out uint now);
		if (held == StatedUnchangedSentinel)
		{
			serial = now;
			return false;
		}
		if (held > _partnerFadeEntities.Length && held < 0x10000000u)
		{
			int grown = (int)System.Math.Min(System.Numerics.BitOperations.RoundUpToPowerOf2(held), 4096u);
			_partnerFadeEntities = new uint[grown];
			_partnerFadeAlphas = new float[grown];
			held = RefiiHostGetPartnerCameraAlphas(0u, _partnerFadeEntities, _partnerFadeAlphas, (uint)grown, out now);
		}

		serial = now;
		into.Clear();
		int n = (int)System.Math.Min(held, (uint)_partnerFadeEntities.Length);
		for (int i = 0; i < n; i++)
		{
			into[_partnerFadeEntities[i]] = _partnerFadeAlphas[i];
		}

		return true;
	}

	private static uint[] _alphaOwned = new uint[64];
	private static uint[] _alphaOwners = new uint[64];

	/// <summary>
	/// The owned entities whose alpha follows their owner's, each to its owner (guest entity addresses): the guest
	/// sets an owned entity's alpha to its owner's alpha x camera alpha whenever that changes (Fable 2's OwnerEntity
	/// alpha message), so player one's camera's fade of the owner is in it. Fills <paramref name="into"/>.
	/// </summary>
	public static void AlphaOwners(System.Collections.Generic.Dictionary<uint, uint> into)
	{
		into.Clear();
		if (TryGetAbiVersion() is null || !IsGuestUp)
		{
			return;
		}

		uint held = RefiiHostGetAlphaOwners(_alphaOwned, _alphaOwners, (uint)_alphaOwned.Length);
		if (held > _alphaOwned.Length)
		{
			int grown = (int)System.Math.Min(System.Numerics.BitOperations.RoundUpToPowerOf2(held), 4096u);
			_alphaOwned = new uint[grown];
			_alphaOwners = new uint[grown];
			held = RefiiHostGetAlphaOwners(_alphaOwned, _alphaOwners, (uint)grown);
		}

		int n = (int)System.Math.Min(held, (uint)_alphaOwned.Length);
		for (int i = 0; i < n; i++)
		{
			into[_alphaOwned[i]] = _alphaOwners[i];
		}
	}


	private const int HudSpriteOwners = 16;
	private static readonly uint[] _hudSpriteOwnerWords = new uint[HudSpriteOwners * Engine_HudSprite.OwnerWords];
	private static readonly float[] _hudSpriteOwnerValues = new float[HudSpriteOwners * 2 * Engine_HudSprite.PassValues];
	private static readonly uint[] _hudSpriteWords = new uint[HudSpriteOwners * 16 * Engine_HudSprite.SpriteWords];
	private static readonly float[] _hudSpriteValues = new float[HudSpriteOwners * 16 * Engine_HudSprite.SpriteValues];

	/// <summary>
	/// The HUD's screen sprites (both titles; Fable 2: the aim reticule's petals and Time Control's dial,
	/// hud_sprites_stated.cpp), each as its draw's post stated it, by owner: the newest pass and the one
	/// before it. Refills <paramref name="into"/> when a statement was made since <paramref name="serial"/>
	/// (which it advances), and empties it without a guest; returns whether it changed.
	/// </summary>
	public static bool HudSprites(List<Engine_HudSprite.Set> into, ref uint serial)
	{
		if (TryGetAbiVersion() is null || !IsGuestUp)
		{
			bool had = into.Count != 0;
			into.Clear();
			serial = 0u;
			return had;
		}

		uint owners = RefiiHostGetHudSprites(serial, _hudSpriteOwnerWords, _hudSpriteOwnerValues, HudSpriteOwners,
			_hudSpriteWords, _hudSpriteValues, (uint)(_hudSpriteWords.Length / Engine_HudSprite.SpriteWords), out uint now);
		if (owners == StatedUnchangedSentinel || now == serial)
		{
			serial = now;
			return false;
		}

		serial = now;
		into.Clear();
		Engine_HudSprite.ReadOwners((int)System.Math.Min(owners, (uint)HudSpriteOwners), _hudSpriteOwnerWords,
			_hudSpriteOwnerValues, _hudSpriteWords, _hudSpriteValues, into);
		return true;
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

	/// <summary>
	/// The guest's front-end (title/main-menu) state object, or 0 while it is still
	/// booting. The guest builds it only once every startup logo has played and its bank
	/// mounter has finished, so a non-zero value is the guest saying it has reached the
	/// front end — rather than the host inferring it from a movie ending.
	/// </summary>
	public static uint FrontEndState() => LegacyBridge?.GetFrontEndState() ?? 0u;

	/// <summary>
	/// The live presentation the guest made from <paramref name="file"/> (a `.bgf` name without
	/// its extension), the newest when it made several; 0 when none is live. From the stated list.
	/// </summary>
	public static uint LivePresentation(string file)
	{
		if (TryGetAbiVersion() is null)
		{
			return 0;
		}

		uint generation = PresentationsGeneration();
		if (_liveByFile is null || generation != _liveByFileGeneration)
		{
			var built = new Dictionary<string, (uint Address, uint Serial)>(StringComparer.OrdinalIgnoreCase);
			foreach (Presentation p in GetPresentations())
			{
				string name = System.IO.Path.GetFileNameWithoutExtension(p.Name.Replace('\\', '/'));
				if (!built.TryGetValue(name, out var have) || p.Serial > have.Serial)
				{
					built[name] = (p.Address, p.Serial);
				}
			}

			_liveByFile = built;
			_liveByFileGeneration = generation;
		}

		return _liveByFile.TryGetValue(file, out var found) ? found.Address : 0u;
	}

	[ThreadStatic]
	private static Dictionary<string, (uint Address, uint Serial)>? _liveByFile;

	[ThreadStatic]
	private static uint _liveByFileGeneration;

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
	/// Takes the statements the guest told its presentations' elements (hooks/gui_element_hooks.cpp),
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
	private static readonly System.Collections.Generic.List<Engine_UiModel.GuiNativeCall> EmptyGuiNativeCalls = new();

	public static System.Collections.Generic.List<Engine_UiModel.GuiNativeCall> TakeGuiNativeCalls()
	{
		if (TryGetAbiVersion() is null || GuiNativeCounters().Pending == 0)
		{
			return EmptyGuiNativeCalls;
		}

		var calls = new System.Collections.Generic.List<Engine_UiModel.GuiNativeCall>();

		// The export hands over what fits and puts the rest back at the front of its queue: drain
		// until none waits. A first record that fits no buffer makes these grow (to the native
		// ceiling, where the export drops that one record by name).
		for (int pass = 0; pass < DrainPasses; ++pass)
		{
			uint taken = TakeGuiNativeCallsOnce(calls);
			if (GuiNativeCounters().Pending == 0 || (taken == 0 && !GrowDrain(ref _guiText, ref _guiKinds)))
			{
				break;
			}
		}

		return calls;
	}

	private const int DrainPasses = 64;
	private const int DrainTextCeiling = 16 * 1024 * 1024;
	private const int DrainKindCeiling = 1024 * 1024;

	/// <summary>Quadruples a drain's buffers up to the native ceilings; false when both are there.</summary>
	private static bool GrowDrain(ref byte[]? text, ref byte[]? kinds)
	{
		if (text is null || kinds is null ||
			(text.Length >= DrainTextCeiling && kinds.Length >= DrainKindCeiling))
		{
			return false;
		}

		text = new byte[System.Math.Min(text.Length * 4, DrainTextCeiling)];
		kinds = new byte[System.Math.Min(kinds.Length * 4, DrainKindCeiling)];
		return true;
	}

	private static uint TakeGuiNativeCallsOnce(System.Collections.Generic.List<Engine_UiModel.GuiNativeCall> calls)
	{
		byte[] text = _guiText ??= new byte[64 * 1024];
		byte[] kinds = _guiKinds ??= new byte[4096];
		uint count;
		try
		{
			count = RefiiHostTakeGuiNativeCalls(
				text, (uint)text.Length, kinds, (uint)kinds.Length, 256u);
		}
		catch (EntryPointNotFoundException)
		{
			return 0u;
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

		return count;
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
	/// The press carries the acting player (<see cref="Refii.Ui.Engine_UiSource.ActingPlayer"/>), the
	/// handler's r5. A handler that reads the highlighted row reads the row stated by
	/// <see cref="SetHighlightedRow"/>.
	/// </summary>
	/// <remarks>B's root test (`IsHighlightedItemAtRoot`) is answered from <see cref="SetListFoldDepth"/>,
	/// not carried with the press.</remarks>
	public static uint ScreenAction(uint code) =>
		PostFrontEndAction(Refii.Ui.Engine_UiSource.PlayerLever("ScreenAction", Refii.Ui.Engine_UiSource.Current.ActingPlayer, $"{code}"));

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
		byte[] icon = new byte[160];
		uint[] words = new uint[5];
		var legacy = LegacyBridge;
		if (legacy is null)
		{
			return rows;
		}

		uint total;
		try
		{
			total = legacy.GetMenuRow(0, name, (uint)name.Length, parent,
				(uint)parent.Length, out uint firstId, out int firstType, out generation,
				out int firstRating);

			if (total == 0)
			{
				return rows;
			}

			legacy.GetMenuRowLabel(0, label, (uint)label.Length);
			rows.Add(WithItem(0, new MenuRow(
				Text(name), Text(parent), firstId, firstType, firstRating, Text(label))));
			for (uint i = 1; i < total; ++i)
			{
				legacy.GetMenuRow(i, name, (uint)name.Length, parent, (uint)parent.Length,
					out uint id, out int type, out _, out int rating);
				legacy.GetMenuRowLabel(i, label, (uint)label.Length);
				rows.Add(WithItem(i, new MenuRow(Text(name), Text(parent), id, type, rating, Text(label))));
			}
		}
		catch (EntryPointNotFoundException)
		{
			return rows;
		}

		return rows;

		// The row's icon, mark and item (RefiiHostGetMenuRowItem); a title that states none answers no row.
		MenuRow WithItem(uint index, MenuRow row)
		{
			if (legacy.GetMenuRowItem(index, icon, (uint)icon.Length, out int emphasis, words, (uint)words.Length) <= index)
			{
				return row;
			}

			return row with
			{
				Icon = Text(icon),
				Emphasis = emphasis,
				Item = Refii.Ui.Engine_UiModel.MenuRowItem.FromWords(words[0], words[1], words[2], words[3], words[4]),
			};
		}

		static string Text(byte[] buffer)
		{
			int end = System.Array.IndexOf(buffer, (byte)0);
			return Encoding.UTF8.GetString(buffer, 0, end < 0 ? buffer.Length : end);
		}
	}

	/// <summary>
	/// The option LEVELS — gamma, the three volumes and the speaker mode — as the title's own calls
	/// state them; `Known` false until they have. Every level is 0..1. `Speaker` is 0 TV, 1 hi-fi,
	/// 2 surround.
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
	/// The guest's expression/job timing meter, as its own methods state it (`@Hud.ExpressionMeter`)
	/// — the guest runs it and judges it. <see cref="Known"/> is false until it is stated.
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

	private static ExpressionMeter _expressionMeter;
	private static ulong _expressionMeterGen;

	/// <summary>The meter as the title last stated it; unknown until it does.</summary>
	public static ExpressionMeter GetExpressionMeter() => _expressionMeter;

	/// <summary>Monotonically incremented whenever <see cref="StateExpressionMeter"/> updates.</summary>
	public static ulong ExpressionMeterGeneration => _expressionMeterGen;

	/// <summary>A title states its timing meter: the eleven values in the record's order, or none
	/// to say there is no meter.</summary>
	public static void StateExpressionMeter(float[]? values)
	{
		_expressionMeter = values is { Length: >= 11 }
			? new ExpressionMeter(
				true, values[0] != 0f, (int)values[1], values[2] != 0f, values[3] != 0f,
				values[4] != 0f, values[5], values[6], values[7] != 0f, values[8] != 0f,
				values[9] != 0f, (int)values[10])
			: default;
		++_expressionMeterGen;
	}

	/// <summary>
	/// The inventory screen's mode — 1 Items, 3 Weapons, 0 when unknown.
	///
	/// Screen 15 is one screen with two lists. Its enter shows the tab strip on the tab of the
	/// list it builds (`sub_826B8348(strip, 4)` items, `5` weapons, in `sub_826D13D0`), and that
	/// stated tab is the mode.
	/// </summary>
	public static uint GetInventoryScreenMode() =>
		GetPauseState() is { } pause ? pause.CurrentTab switch { 4u => 1u, 5u => 3u, _ => 0u } : 0u;

	private static readonly uint[] _spellSlotsScratch = new uint[6];

	/// <summary>
	/// Zero-allocation read of <paramref name="player"/>'s assigned d-pad wills (1 or 2, 0 the local
	/// player) into <paramref name="outAssigned"/>, -1 for an empty slot. Returns true when stated.
	/// </summary>
	public static bool TryGetSpellAssign(Span<int> outAssigned, int player = 0)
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
			if (LegacyBridge.GetSpellSlots(player, _spellSlotsScratch) == 0)
			{
				return false;
			}
		}
		catch (EntryPointNotFoundException)
		{
			return false;
		}

		for (int i = 0; i < slots; ++i)
		{
			uint v = _spellSlotsScratch[1 + i];
			outAssigned[i] = v == uint.MaxValue ? -1 : (int)v;
		}
		return true;
	}

	/// <summary>
	/// <paramref name="player"/>'s will assignment (1 or 2, 0 the local player): the slots as the
	/// guest's validator left them, and what each slot may be given as that player's shown widget
	/// (the quick wheel, else the abilities blade) lists it — empty while neither is up. Never null.
	/// </summary>
	public static SpellAssignState GetSpellAssign(int player = 0)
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

		uint[] words = new uint[6];
		try
		{
			LegacyBridge.GetSpellSlots(player, words);
		}
		catch (EntryPointNotFoundException)
		{
			return new SpellAssignState(0u, assigned, offered, -1, false, false);
		}

		for (int i = 0; i < SpellAssignState.Slots; ++i)
		{
			assigned[i] = words[1 + i] == uint.MaxValue ? -1 : (int)words[1 + i];
		}

		Engine_UiModel.SpellWheelState shown = ShownSpellWidget(player);
		if (shown.Known)
		{
			for (int row = 0; row < SpellAssignState.Slots && row < shown.Lists.Length; ++row)
			{
				foreach (int will in shown.Lists[row])
				{
					if (will >= 0 && will < SpellAssignState.Spells)
					{
						offered[row] |= 1u << will;
					}
				}
			}
		}

		uint mode = Stated(StatedValue.AbilitiesAssignMode);
		return new SpellAssignState(
			words[0], assigned, offered,
			mode == uint.MaxValue ? -1 : (int)mode,
			GetSpellWheel(1).Known, GetSpellWheel(2).Known);
	}

	/// <summary>The shown widget of <paramref name="player"/> (0 any): the quick wheel first, then the blade.</summary>
	private static Engine_UiModel.SpellWheelState ShownSpellWidget(int player)
	{
		Engine_UiModel.SpellWheelState blade = default;
		foreach (SpellWidget widget in _spellWidgets.Values)
		{
			if (!widget.Shown || (player != 0 && widget.Player != player))
			{
				continue;
			}

			if (!widget.Blade)
			{
				return widget.State;
			}

			blade = widget.State;
		}

		return blade;
	}

	/// <summary>One spell assignment widget as its own methods stated it (`@Spell.Widget`).</summary>
	private sealed record SpellWidget(int Player, bool Blade, bool Shown, Engine_UiModel.SpellWheelState State);

	private static readonly Dictionary<uint, SpellWidget> _spellWidgets = new();

	/// <summary>
	/// A title states a spell assignment widget. <paramref name="words"/> is the widget's 53:
	/// address, row, highest row, five counts, five cells, five lists of eight; null on a close.
	/// A widget is shown from its "show" to its "close"; <paramref name="blade"/> is the show's
	/// own mode argument, null on every other op.
	/// </summary>
	public static void StateSpellWidget(string op, uint widget, int player, bool? blade, uint[]? words)
	{
		if (op == "close" || words is null)
		{
			_spellWidgets.Remove(widget);
			return;
		}

		_spellWidgets.TryGetValue(widget, out SpellWidget? before);
		_spellWidgets[widget] = new SpellWidget(
			player, blade ?? before?.Blade ?? false, op == "show" || (op == "move" && before is { Shown: true }),
			DecodeSpellWidget(words));
	}

	/// <summary>Forgets every stated spell widget: the HUD and its screens were rebuilt.</summary>
	public static void ForgetSpellWidgets() => _spellWidgets.Clear();

	/// <summary>
	/// The quick spell wheel's cursor for <paramref name="player"/> (1 or 2), as the widget's own
	/// methods stated it. <see cref="Engine_UiModel.SpellWheelState.Known"/> is false while the
	/// wheel is closed.
	/// </summary>
	public static Engine_UiModel.SpellWheelState GetSpellWheel(int player)
	{
		foreach (SpellWidget widget in _spellWidgets.Values)
		{
			if (widget.Shown && !widget.Blade && widget.Player == player)
			{
				return widget.State;
			}
		}

		return default;
	}

	/// <summary>The abilities book's own spell blade, while it is shown.</summary>
	public static Engine_UiModel.SpellWheelState GetSpellBlade()
	{
		foreach (SpellWidget widget in _spellWidgets.Values)
		{
			if (widget.Shown && widget.Blade)
			{
				return widget.State;
			}
		}

		return default;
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

	[System.ThreadStatic]
	private static byte[]? _loadingArtScratch;

	/// <summary>The chosen loading art, or null when there is no loading screen.</summary>
	public static LoadingArt? GetLoadingScreenArt()
	{
		byte[] buffer = _loadingArtScratch ??= new byte[128];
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

	/// <summary>Whether the title's front-end GUI exists, as its own construction and destruction state it.</summary>
	public static bool FrontEndGuiIsUp => (Stated(StatedValue.FrontEnd) & 1u) != 0u;

	/// <summary>
	/// The front end as the title's own calls state it (payload_bridge.h, stated value 13): the
	/// active screen. False, and every value zero, while the front-end GUI does not exist. Both screens
	/// are ported (frontend_stated.cpp) and state no mode and no cursor: <paramref name="state"/> and
	/// <paramref name="cursor"/> are 0 — the modes, cards, fan and warnings are Godot's own.
	/// </summary>
	public static bool TryGetFrontEnd(out FrontEndScreen screen, out uint state, out uint cursor)
	{
		uint word = Stated(StatedValue.FrontEnd);
		bool up = (word & 1u) != 0u;
		screen = up ? (FrontEndScreen)((word >> 1) & 3u) : FrontEndScreen.None;
		state = 0u;
		cursor = 0u;
		return up;
	}

	/// <summary>
	/// The session's pad (stated value 13, bits 6-7, frontend_stated.cpp: written by the title's
	/// TitleStart lever or an accepted invite) — the only pad the main menu answers. 0 until one has.
	/// </summary>
	public static int FrontEndPad => (int)((Stated(StatedValue.FrontEnd) >> 6) & 3u);

	[System.ThreadStatic]
	private static uint[]? _presentationWords;

	[System.ThreadStatic]
	private static byte[]? _presentationNames;

	/// <summary>
	/// A count that moves whenever <see cref="GetPresentations"/> would answer differently: a
	/// presentation made or destroyed, or one of its gates written with another value.
	/// </summary>
	public static uint PresentationsGeneration()
	{
		if (TryGetAbiVersion() is null)
		{
			return 0;
		}

		try
		{
			return RefiiHostPresentationsGeneration();
		}
		catch (EntryPointNotFoundException)
		{
			return 0;
		}
	}

	/// <summary>
	/// Every presentation the guest has live — the HUD, whichever menus are open, and the front
	/// end — as its own create and destroy state them, with the two gates as it last wrote them.
	/// </summary>
	public static List<Presentation> GetPresentations()
	{
		if (TryGetAbiVersion() is null)
		{
			return new List<Presentation>();
		}

		uint count = RefiiHostGetPresentations(null, 0, null, 0);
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
		uint written = RefiiHostGetPresentations(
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
				words[i * 5], words[i * 5 + 1], name, words[i * 5 + 3], (int)words[i * 5 + 4] - 1));
		}

		return live;
	}

	[DllImport(Library)]
	private static extern uint RefiiHostGetWorldSprites(
		[Out] uint[] words, uint wordCapacity, [Out] float[] values, uint valueCapacity,
		[Out] byte[] text, uint textCapacity, uint maxIcons);

	[DllImport(Library)]
	private static extern uint RefiiHostGetPresentations(
		uint[]? outWords, uint wordCapacity, byte[]? outNames, uint nameCapacity);

	[DllImport(Library)]
	private static extern uint RefiiHostPresentationsGeneration();

	[DllImport(Library)]
	private static extern uint RefiiHostStatedScreen();

	[DllImport(Library)]
	private static extern uint RefiiHostStatedValue(uint key);

	[DllImport(Library)]
	private static extern uint RefiiHostGetHudSprites(uint knownSerial, uint[] outOwnerWords, float[] outOwnerValues, uint maxOwners,
		uint[] outSpriteWords, float[] outSpriteValues, uint maxSprites, out uint outSerial);

	[DllImport(Library)]
	private static extern uint RefiiHostGetPartnerCameraAlphas(
		uint knownSerial, uint[] outEntities, float[] outAlphas, uint capacity, out uint outSerial);

	[DllImport(Library)]
	private static extern uint RefiiHostGetAlphaOwners(uint[] outOwned, uint[] outOwners, uint capacity);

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
	/// <summary>
	/// The screen the guest's screen setter says is up and the screen each live presentation was
	/// loaded for, as the guest states them. Null outside the game.
	/// </summary>
	/// <remarks>
	/// Asked several times a frame; rebuilt only when the stated list's generation moves.
	/// </remarks>
	public static InGameScreens? GetInGameScreens()
	{
		if (TryGetAbiVersion() is null || !IsInGame)
		{
			_screenCache = null;
			return null;
		}

		uint generation = PresentationsGeneration();
		if (_screenCache is { } cached && generation == _screenGeneration)
		{
			return cached;
		}

		var owned = new System.Collections.Generic.Dictionary<uint, int>();
		foreach (Presentation p in GetPresentations())
		{
			if (p.Screen >= 0 && (_screenOnPeer == 0u || (uint)p.Screen != _screenOnPeer))
			{
				owned[p.Address] = p.Screen;
			}
		}

		uint stated = RefiiHostStatedScreen();
		if (_screenOnPeer != 0u && stated == _screenOnPeer)
		{
			stated = NoStatedScreen;
		}

		var built = new InGameScreens(
			stated == NoStatedScreen ? InGameScreen.None : (InGameScreen)stated, owned);
		_screenGeneration = generation;
		_screenCache = built;
		return built;
	}

	/// <summary>What <c>RefiiHostStatedScreen</c> answers when the guest says no screen is up.</summary>
	private const uint NoStatedScreen = 0xFFFFFFFFu;

	[System.ThreadStatic]
	private static uint _screenGeneration;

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
