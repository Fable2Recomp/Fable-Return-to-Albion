using Godot;
using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Text;
using Refii.Core;
using Refii.Text;
using Refii.Ui;
using static Refii.Ui.Engine_UiModel;

namespace Refii.Titles.Fable2;

using Refii.Host;
using static Refii.Host.HostBridge;

public static partial class Fable2Bridge
{
	[ThreadStatic]
	private static uint[]? _topBoxFrontWords;

	[ThreadStatic]
	private static uint[]? _targetedQueryWords;

	[ThreadStatic]
	private static uint[]? _playerTwoQueryWords;

	[ThreadStatic]
	private static byte[]? _playerTwoHudText;

	[System.ThreadStatic]
	private static uint[]? _minimapWords;

	[DllImport("refii_hostbridge")]
	private static extern int RefiiHostGetLoadingScreenLayout(uint[] outWords);

	[DllImport("refii_hostbridge")]
	private static extern int RefiiHostGetLoadingScreenText(
		uint[] outWords, byte[] text, uint capacity);

	private static byte[]? _topBoxLiteral;

	/// <summary>
	/// Which of the three ways the guest lays its loading art out. A normal level load packs the
	/// 1280x720 image into a square texture in two pieces with the right-hand strip stored
	/// ROTATED; a fixed-art screen is one plain full-bleed quad.
	/// </summary>
	/// <param name="FixedArt">`screen+315` — one quad, plain UVs (inset on 4:3).</param>
	/// <param name="QuitFade">`screen+310` — the quit-without-save fade; one quad, plain UVs.</param>
	/// <param name="Narrow">`screen+320` — the 4:3 inset variant.</param>
	public readonly record struct LoadingLayout(bool FixedArt, bool QuitFade, bool Narrow)
	{
		/// <summary>
		/// True when the art is the two-piece packing that has to be reassembled. A default
		/// rather than a case, matching `sub_8235FDC0`, which falls through to the two-quad
		/// path whenever neither flag is set.
		/// </summary>
		public bool IsSplit => !FixedArt && !QuitFade;
	}

	/// <summary>
	/// The loading screen's TEXT and its spinner clock.
	/// </summary>
	/// <param name="TipKey">
	/// The Babel key of the tip currently up, or 0 when the list is empty. It is a KEY, not a
	/// string: the guest keeps a list of tag hashes and localises on the fly, so the host
	/// resolves it through its own Babel database rather than calling into the guest.
	/// </param>
	/// <param name="TipIndex">Which tip, and <paramref name="TipCount"/> how many there are.</param>
	/// <param name="SpinnerFrame">
	/// The screen's frame counter. The spinner is `counter % 25` into a 5x5 grid — a timed
	/// flipbook, NOT load progress. The game has no progress bar at all.
	/// </param>
	/// <param name="TipsEnabled">`screen+313`.</param>
	/// <param name="BannerEnabled">`screen+314`.</param>
	/// <param name="LevelName">The level the banner names.</param>
	/// <param name="Overlay">Host-set overlay text, usually empty.</param>
	public readonly record struct LoadingText(
		uint TipKey, int TipIndex, int TipCount, uint SpinnerFrame,
		bool TipsEnabled, bool BannerEnabled, string LevelName, string Overlay);

	/// <summary>Reads the loading screen's text state, or null when there is no screen.</summary>
	public static LoadingText? GetLoadingScreenText()
	{
		uint[] words = new uint[6];
		byte[] buffer = new byte[512];
		try
		{
			if (RefiiHostGetLoadingScreenText(words, buffer, (uint)buffer.Length) == 0)
			{
				return null;
			}
		}
		catch (EntryPointNotFoundException)
		{
			return null;
		}

		string level = ReadUtf8(buffer, 0, out int next);
		string overlay = ReadUtf8(buffer, next, out _);

		return new LoadingText(words[2], (int)words[0], (int)words[1], words[3],
			words[4] != 0, words[5] != 0, level, overlay);
	}

	/// <summary>The loading screen's art layout, or null when no screen object exists.</summary>
	public static LoadingLayout? GetLoadingScreenLayout()
	{
		uint[] words = new uint[3];
		try
		{
			if (RefiiHostGetLoadingScreenLayout(words) == 0)
			{
				return null;
			}
		}
		catch (EntryPointNotFoundException)
		{
			return null;
		}

		return new LoadingLayout(words[0] != 0, words[1] != 0, words[2] != 0);
	}

	/// <summary>
	/// What the world map's minimap page plots from live state — see RefiiHostGetMinimapLive.
	/// <see cref="Known"/> is false before a level stands.
	/// </summary>
	public readonly record struct MinimapLive(
		uint LevelKey, int MinX, int MinY, int MaxX, int MaxY,
		uint Dog, bool HasTrailTarget, Vector3 TrailTarget, bool PrimaryQuestHere, uint Hero,
		uint[] Merchants)
	{
		public bool Known => LevelKey != 0u || MaxX != MinX;

		/// <summary>`max(maxX − minX, maxY − minY)` — the page's projection divisor.</summary>
		public float Extent => System.Math.Max(MaxX - MinX, MaxY - MinY);
	}

	public static uint GetCompanionEntity()
	{
		if (TryGetAbiVersion() is null || !IsGuestUp)
		{
			return 0u;
		}
		try
		{
			return RefiiHostGetCompanionEntity();
		}
		catch (EntryPointNotFoundException)
		{
			return 0u;
		}
	}

	public static MinimapLive GetMinimapLive()
	{
		if (TryGetAbiVersion() is null || !IsGuestUp)
		{
			return default;
		}

		uint[] words = _minimapWords ??= new uint[13 + 32];
		try
		{
			if (RefiiHostGetMinimapLive(words, (uint)words.Length) == 0u)
			{
				return default;
			}
		}
		catch (EntryPointNotFoundException)
		{
			return default;
		}

		static float F(uint word) => System.BitConverter.Int32BitsToSingle(unchecked((int)word));
		int merchantCount = (int)System.Math.Min(words[12], 32u);
		var merchants = new uint[merchantCount];
		System.Array.Copy(words, 13, merchants, 0, merchantCount);
		return new MinimapLive(
			words[0], unchecked((int)words[1]), unchecked((int)words[2]),
			unchecked((int)words[3]), unchecked((int)words[4]),
			words[5], words[6] != 0u, new Vector3(F(words[7]), F(words[8]), F(words[9])),
			words[10] != 0u, words[11], merchants);
	}

	/// <summary>
	/// The TopBox manager's front record — see the bridge export. <see cref="Present"/> is false
	/// with no record up; <see cref="Known"/> is false with no manager reachable.
	/// </summary>
	public readonly record struct TopBoxFront(
		bool Known, bool Present, uint TitleTag, bool ShowA, bool HoldA, bool ShowY, bool HoldY,
		int Channel, uint NameHash, int LifetimeMs);

	/// <summary>
	/// The front TopBox record's body provider, as data: <paramref name="Class"/> 0 Babel key,
	/// 1 key with %1/%2/%3 numbers, 2 key with %s/%1/%2 keys, 3 a literal; see the native.
	/// </summary>
	public readonly record struct TopBoxBody(
		bool Known, bool Present, int Class, uint Key, uint Second, uint Third, uint Fourth,
		uint TitleTag, uint NameHash, string Literal);

	public static TopBoxBody GetTopBoxBody()
	{
		var words = new uint[8];
		_topBoxLiteral ??= new byte[1024];
		uint count;
		try
		{
			count = RefiiHostGetTopBoxBody(words, (uint)words.Length, _topBoxLiteral, (uint)_topBoxLiteral.Length);
		}
		catch (EntryPointNotFoundException)
		{
			return default;
		}

		if (count < 8u)
		{
			return default;
		}

		int length = System.Array.IndexOf(_topBoxLiteral, (byte)0);
		string literal = length > 0
			? System.Text.Encoding.UTF8.GetString(_topBoxLiteral, 0, length)
			: string.Empty;
		return new TopBoxBody(true, words[0] != 0u, (int)words[1], words[2], words[3], words[4],
			words[5], words[6], words[7], literal);
	}

	public static TopBoxFront GetTopBoxFront()
	{
		uint[] words = _topBoxFrontWords ??= new uint[9];
		uint count;
		try
		{
			count = RefiiHostGetTopBoxFront(words, (uint)words.Length);
		}
		catch (EntryPointNotFoundException)
		{
			return default;
		}

		if (count < 9u)
		{
			return default;
		}

		return new TopBoxFront(
			true, words[0] != 0u, words[1], words[2] != 0u, words[3] != 0u, words[4] != 0u,
			words[5] != 0u, (int)words[6], words[7], unchecked((int)words[8]));
	}

	public static TargetedQuery GetTargetedQuery()
	{
		uint[] words = _targetedQueryWords ??= new uint[12];
		uint count;
		try
		{
			count = RefiiHostGetTargetedQuery(words, (uint)words.Length);
		}
		catch (EntryPointNotFoundException)
		{
			return default;
		}

		if (count < 12u)
		{
			return default;
		}

		static float Bits(uint value) => BitConverter.Int32BitsToSingle(unchecked((int)value));
		return new TargetedQuery(
			true, words[0] != 0u, words[1], words[3] != 0u, Bits(words[4]), words[5] != 0u,
			unchecked((int)words[6]), words[7] != 0u, Bits(words[8]), words[9] != 0u,
			Bits(words[10]), Bits(words[11]));
	}

	/// <summary>
	/// PLAYER TWO'S targeted-citizen readout on split screen, in <see cref="TargetedQuery"/>'s
	/// shape: hero two's own focus target, the guest's gift reads, and the villager's opinion OF
	/// PLAYER TWO. Marry and divorce are hero one's questions in the guest and are never set.
	/// </summary>
	public static TargetedQuery GetPlayerTwoTargetedQuery()
	{
		uint[] words = _playerTwoQueryWords ??= new uint[12];
		uint count;
		try
		{
			count = RefiiHostGetPlayerTwoTargetedQuery(words, (uint)words.Length);
		}
		catch (EntryPointNotFoundException)
		{
			return default;
		}

		if (count < 12u)
		{
			return default;
		}

		static float Bits(uint value) => BitConverter.Int32BitsToSingle(unchecked((int)value));
		return new TargetedQuery(
			true, words[0] != 0u, words[1], words[3] != 0u, Bits(words[4]), words[5] != 0u,
			unchecked((int)words[6]), words[7] != 0u, Bits(words[8]), words[9] != 0u,
			Bits(words[10]), Bits(words[11]));
	}

	/// <summary>Player two's split-screen HUD as the guest's own builders state it for hero two.</summary>
	/// <param name="Target">The entity the title names, 0 when none.</param>
	/// <param name="Title">The targeted readout's title (`sub_823C87B0`).</param>
	/// <param name="Icons">The d-pad's four icon paths: up, left, down, right; empty for none.</param>
	public readonly record struct PlayerTwoHud(uint Target, string Title, string[] Icons);

	public static PlayerTwoHud? GetPlayerTwoHud()
	{
		byte[] text = _playerTwoHudText ??= new byte[2048];
		uint target = 0u;
		try
		{
			if (RefiiHostGetPlayerTwoHud(ref target, text, (uint)text.Length) == 0u)
			{
				return null;
			}
		}
		catch (EntryPointNotFoundException)
		{
			return null;
		}

		int length = Array.IndexOf(text, (byte)0);
		string[] lines = System.Text.Encoding.UTF8.GetString(text, 0, length < 0 ? text.Length : length).Split('\n');
		if (lines.Length < 5)
		{
			return null;
		}

		return new PlayerTwoHud(target, lines[0], new[] { lines[1], lines[2], lines[3], lines[4] });
	}

	/// <summary>
	/// The guest's stated blur width for the targeting highlight, in texels of its
	/// half-resolution highlight buffer. 0 when the guest is not up or the word is unreadable.
	/// </summary>
	/// <remarks>
	/// `dword_83318558` is the EXECUTE result of the thickness command and is already clamped:
	/// `sub_822BF690` truncates `flt_83319478 * flt_83496C70` with `fctiwz f13, f0`, then applies
	/// max(x, 1) (`subf r10, r7, r11`) and min(x, 16) (`add r11, r11, r10`). It has exactly two
	/// xrefs — that store at 0x822bf6c8 and the read at 0x82197c08 — so it is the whole of the
	/// guest's width contract, post-clamp. An absolute global, not a struct offset.
	///
	/// Peeked rather than exported through the ABI: one word at one fixed address. MAIN THREAD ONLY — the
	/// post chain runs on the render thread, so the layer samples this in `_Process` and
	/// publishes the result.
	/// </remarks>
	public static int HighlightWidthTexels()
	{
		return TryPeekWord(GuestAddress(0x83318558u), out uint word)
			? (int)Math.Clamp(word, 1u, 16u)
			: 0;
	}

}
