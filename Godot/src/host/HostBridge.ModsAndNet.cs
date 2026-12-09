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
	/// Sends one message to the co-op peer over Refii's own channel — port 0xEF11, carrying host
	/// state the title has no concept of. The guest wire is untouched.
	///
	/// Delivery is unreliable BY DESIGN, so send idempotent STATE ("player two's body is X"),
	/// restated while it matters, never a one-shot event. A lost datagram then costs one
	/// restatement instead of a desync.
	/// </summary>
	public static bool CoopSend(string message)
	{
		if (string.IsNullOrEmpty(message) || TryGetAbiVersion() is null || !IsGuestUp)
		{
			return false;
		}

		return TryNative(() => RefiiNetCoopSend(message) != 0, false);
	}

	/// <summary>
	/// The players' mod values this machine owes the co-op peer (core/player_state.h), one channel
	/// message each; empty when nothing is due. Call every frame: the bridge also learns the save
	/// root here. Send them only inside a session.
	/// </summary>
	public static string[] PlayerStateOutgoing()
	{
		if (TryGetAbiVersion() is null || !IsGuestUp)
		{
			return System.Array.Empty<string>();
		}

		uint written;
		try
		{
			written = RefiiHostPlayerStateOutgoing(PlayerStateBuffer, (uint)PlayerStateBuffer.Length);
		}
		catch (DllNotFoundException)
		{
			return System.Array.Empty<string>();
		}
		catch (EntryPointNotFoundException)
		{
			return System.Array.Empty<string>();
		}

		return written == 0 || written > PlayerStateBuffer.Length
			? System.Array.Empty<string>()
			: System.Text.Encoding.UTF8.GetString(PlayerStateBuffer, 0, (int)written)
				.Split('\n', System.StringSplitOptions.RemoveEmptyEntries);
	}

	/// <summary>One co-op channel message offered to the player state; true when it was one (taken).</summary>
	public static bool PlayerStateReceive(string message)
	{
		if (!message.StartsWith("ps.", System.StringComparison.Ordinal) || TryGetAbiVersion() is null || !IsGuestUp)
		{
			return false;
		}

		byte[] bytes = System.Text.Encoding.UTF8.GetBytes(message);
		return TryNative(() => RefiiHostPlayerStateReceive(bytes, (uint)bytes.Length) != 0, false);
	}

	/// <summary>Who this machine plays (core/player_state): 3 both, 1 player one (online host), 2 player two (online joiner); 3 without a payload.</summary>
	public static uint PlayerOwned()
	{
		if (TryGetAbiVersion() is null)
		{
			return 3u;
		}

		long frame = CacheFrameKey();
		if (frame == _playerOwnedFrame)
		{
			return _playerOwnedCached;
		}

		try
		{
			_playerOwnedCached = RefiiHostPlayerOwned();
			_playerOwnedFrame = frame;
			return _playerOwnedCached;
		}
		catch (DllNotFoundException)
		{
			return 3u;
		}
		catch (EntryPointNotFoundException)
		{
			return 3u;
		}
	}

	private static long _playerOwnedFrame = -1;

	private static uint _playerOwnedCached = 3u;

	/// <summary>Both players' mod values and their owners as one line, or empty.</summary>
	public static string PlayerStateDescribe()
	{
		if (TryGetAbiVersion() is null || !IsGuestUp)
		{
			return string.Empty;
		}

		try
		{
			uint written = RefiiHostPlayerStateDescribe(PlayerStateBuffer, (uint)PlayerStateBuffer.Length);
			return written == 0 || written > PlayerStateBuffer.Length
				? string.Empty
				: System.Text.Encoding.UTF8.GetString(PlayerStateBuffer, 0, (int)written);
		}
		catch (DllNotFoundException)
		{
			return string.Empty;
		}
		catch (EntryPointNotFoundException)
		{
			return string.Empty;
		}
	}

	/// <summary>Staging for the player state's messages; main thread only.</summary>
	private static readonly byte[] PlayerStateBuffer = new byte[16384];

	/// <summary>
	/// Takes the oldest message the peer sent, or null when nothing is waiting. Drain it every
	/// frame — the inbox holds 32 and drops the oldest.
	/// </summary>
	public static string? CoopReceive()
	{
		if (TryGetAbiVersion() is null || !IsGuestUp)
		{
			return null;
		}

		uint written;
		try
		{
			written = RefiiNetCoopReceive(CoopInbox, (uint)CoopInbox.Length);
		}
		catch (DllNotFoundException)
		{
			return null;
		}
		catch (EntryPointNotFoundException)
		{
			return null;
		}

		return written == 0 || written > CoopInbox.Length
			? null
			: System.Text.Encoding.UTF8.GetString(CoopInbox, 0, (int)written);
	}

	/// <summary>The state of Refii's mod sync stream (ABI 217).</summary>
	public enum SyncStreamState
	{
		Idle = 0,
		Connecting = 1,
		Open = 2,
		ClosedByPeer = 3,
		ConnectFailed = 4,
		Overflowed = 5,
	}

	/// <summary>
	/// Opens the mod sync stream to the co-op peer — the guest TCP shim's reliable, ordered
	/// rexnet stream on Refii's own port — for bulk bytes the datagram channel is the wrong shape
	/// for. True when requested or already up; the outcome is <see cref="SyncStreamStatus"/>.
	/// </summary>
	public static bool SyncStreamConnect()
	{
		if (TryGetAbiVersion() is null || !IsGuestUp)
		{
			return false;
		}

		return TryNative(() => RefiiNetSyncConnect() != 0, false);
	}

	public static SyncStreamState SyncStreamStatus()
	{
		if (TryGetAbiVersion() is null || !IsGuestUp)
		{
			return SyncStreamState.Idle;
		}

		return TryNative(() => (SyncStreamState)RefiiNetSyncState(), SyncStreamState.Idle);
	}

	/// <summary>Writes <paramref name="length"/> bytes of <paramref name="data"/> to the open stream.</summary>
	public static bool SyncStreamSend(byte[] data, int length)
	{
		if (length <= 0 || length > data.Length || TryGetAbiVersion() is null || !IsGuestUp)
		{
			return false;
		}

		return TryNative(() => RefiiNetSyncSend(data, (uint)length) != 0, false);
	}

	/// <summary>Takes received bytes into <paramref name="buffer"/>, in order; the count taken.</summary>
	public static int SyncStreamReceive(byte[] buffer)
	{
		if (TryGetAbiVersion() is null || !IsGuestUp)
		{
			return 0;
		}

		try
		{
			uint taken = RefiiNetSyncReceive(buffer, (uint)buffer.Length);
			return taken > buffer.Length ? 0 : (int)taken;
		}
		catch (DllNotFoundException)
		{
			return 0;
		}
		catch (EntryPointNotFoundException)
		{
			return 0;
		}
	}

	public static void SyncStreamClose()
	{
		if (TryGetAbiVersion() is null)
		{
			return;
		}

		TryNative(() => RefiiNetSyncClose());
	}

	/// <summary>
	/// The co-op inbox staging buffer. Must be LARGER THAN ANY MESSAGE THE KIT SENDS
	/// (WireLimit 1100): a truncated inventory chunk is refused by the decoder.
	/// </summary>
	/// <remarks>
	/// One buffer for the process, since the UI drive drains this every frame. Safe to share:
	/// the string is decoded before returning, and every caller is on Godot's main thread.
	/// </remarks>
	private static readonly byte[] CoopInbox = new byte[4096];

	/// <summary>
	/// The signature the guest calls back on. See `core/host_asset_reader.h`. `IntPtr` rather
	/// than `byte*` throughout, so none of this needs `unsafe`.
	/// </summary>
	[UnmanagedFunctionPointer(CallingConvention.Cdecl)]
	private delegate int AssetReaderDelegate(
		IntPtr path, IntPtr buffer, uint capacity, IntPtr outSize);

	/// <summary>
	/// Held for the process's lifetime, which is the whole reason this field exists:
	/// `GetFunctionPointerForDelegate` does not keep the delegate alive, and the guest would
	/// then be calling a pointer into reclaimed memory.
	/// </summary>
	private static AssetReaderDelegate? _assetReader;

	/// <summary>
	/// The hash side of the same boundary. See `core/host_asset_reader.h`. Returns the length
	/// written, 0 for "no such hash"; a name that would be truncated is refused, not shortened.
	/// </summary>
	[UnmanagedFunctionPointer(CallingConvention.Cdecl)]
	private delegate uint AssetNameForHashDelegate(uint hash, IntPtr buffer, uint capacity);

	/// <summary>Held for the process's lifetime, for the reason on <see cref="_assetReader"/>.</summary>
	private static AssetNameForHashDelegate? _assetNameResolver;

	/// <summary>Where a hash becomes a path — Godot's index over its own mount.</summary>
	private static Func<uint, string?>? _assetNameSource;

	/// <summary>Where the reader gets its bytes — Godot's own mount.</summary>
	private static Func<string, byte[]?>? _assetSource;

	/// <summary>
	/// Where it gets a LENGTH without reading — see `Engine_GameAssets.FileSize`. Separate from
	/// the byte source: answering a size probe with a read decompresses a whole bank entry.
	/// </summary>
	private static Func<string, long>? _assetSize;

	/// <summary>
	/// Where it writes bytes into the CALLER's buffer — see `Engine_GameAssets.ReadInto`: the first
	/// `destination.Length` bytes and the count, -1 for no such asset. With it a read neither builds a
	/// managed copy of the asset nor copies one, and a short buffer inflates only its front.
	/// </summary>
	private static Func<string, Memory<byte>, int>? _assetReadInto;

	[UnmanagedFunctionPointer(CallingConvention.Cdecl)]
	private delegate int AssetIsOverrideDelegate(IntPtr path, UIntPtr length);

	private static AssetIsOverrideDelegate? _assetIsOverride;

	private static Func<string, bool>? _assetModOwnedSource;

	private static Func<string, bool>? _assetOverrideSource;

	/// <summary>
	/// Points the guest's loaders at Godot's. Call after the mount succeeds, with the SAME reader
	/// every Godot loader uses. Pass null on the way out, so a guest read arriving after teardown
	/// gets "no reader" instead of a torn-down runtime.
	/// </summary>
	public static void SetAssetReader(
		Func<string, byte[]?>? source,
		Func<string, long>? size = null,
		Func<string, Memory<byte>, int>? readInto = null)
	{
		_assetSource = source;
		_assetSize = size;
		_assetReadInto = source is null ? null : readInto;

		if (TryGetAbiVersion() is null)
		{
			return;
		}

		try
		{
			if (source is null)
			{
				RefiiHostSetAssetReader(IntPtr.Zero);
				_assetReader = null;
				return;
			}

			_assetReader ??= ReadAssetForGuest;
			RefiiHostSetAssetReader(Marshal.GetFunctionPointerForDelegate(_assetReader));
		}
		catch (EntryPointNotFoundException)
		{
		}
	}

	[UnmanagedFunctionPointer(CallingConvention.Cdecl)]
	private delegate int ModTextDelegate(IntPtr text, uint length, IntPtr buffer, uint capacity);

	/// <summary>Held for the process's lifetime, for the reason on <see cref="_assetReader"/>.</summary>
	private static ModTextDelegate? _modTextLookup;

	private static Func<string, string>? _modTextSource;

	/// <summary>
	/// Installs the mods' text lookup (<c>Refii.Mods.ModText.Text</c>) for Lua's <c>Refii.text</c> and a
	/// native mod's <c>refii_mod_text</c> (<c>RefiiHostSetModTextLookup</c>, <c>refii_bridge_mod_text</c>).
	/// Called on the GUEST's thread; null unregisters. Tolerates a library without the export.
	/// </summary>
	public static void SetModTextLookup(Func<string, string>? source)
	{
		_modTextSource = source;
		if (TryGetAbiVersion() is null)
		{
			return;
		}

		try
		{
			if (source is null)
			{
				RefiiHostSetModTextLookup(IntPtr.Zero);
				_modTextLookup = null;
				return;
			}

			_modTextLookup ??= ModTextForGuest;
			RefiiHostSetModTextLookup(Marshal.GetFunctionPointerForDelegate(_modTextLookup));
		}
		catch (EntryPointNotFoundException)
		{
		}
	}

	/// <summary>One lookup for the guest: the answer as UTF-8, NUL-terminated and cut to the buffer; -1 on any failure. Never throws.</summary>
	private static int ModTextForGuest(IntPtr text, uint length, IntPtr buffer, uint capacity)
	{
		try
		{
			if (_modTextSource is not { } source || text == IntPtr.Zero || buffer == IntPtr.Zero || capacity == 0u)
			{
				return -1;
			}

			string asked = Marshal.PtrToStringUTF8(text, (int)Math.Min(length, 4096u)) ?? string.Empty;
			byte[] bytes = Encoding.UTF8.GetBytes(source(asked));
			int written = (int)Math.Min((uint)bytes.Length, capacity - 1u);

			// Never split a UTF-8 sequence: back off to the start of the last whole character.
			while (written > 0 && written < bytes.Length && (bytes[written] & 0xC0) == 0x80)
			{
				written--;
			}

			Marshal.Copy(bytes, 0, buffer, written);
			Marshal.WriteByte(buffer, written, 0);
			return written;
		}
		catch (Exception)
		{
			return -1;
		}
	}

	public delegate bool HostTextKeyQuery(uint key, out string value);
	public delegate bool HostTextTagQuery(string tag, out string value);

	[UnmanagedFunctionPointer(CallingConvention.Cdecl)]
	private delegate int HostTextLookupDelegate(uint key, IntPtr buffer, uint capacity);

	[UnmanagedFunctionPointer(CallingConvention.Cdecl)]
	private delegate int HostTextTagLookupDelegate(IntPtr tag, uint length, IntPtr buffer, uint capacity);

	/// <summary>Held for the process's lifetime, for the reason on <see cref="_assetReader"/>.</summary>
	private static HostTextLookupDelegate? _hostTextLookup;
	private static HostTextTagLookupDelegate? _hostTextTagLookup;

	private static HostTextKeyQuery? _hostTextSource;
	private static Func<bool>? _hostTextReady;
	private static HostTextTagQuery? _hostTextTagSource;
	private static Func<bool>? _hostTextTagReady;

	/// <summary>
	/// Installs the host's Babel lookup by uint32 key (<c>Engine_HostText.TryLookupKey</c>) for guest
	/// <c>TextManager_GetString</c> calls. Called on the guest's thread; null unregisters.
	/// </summary>
	public static void SetTextLookup(HostTextKeyQuery? source, Func<bool>? ready = null)
	{
		_hostTextSource = source;
		_hostTextReady = ready;
		if (TryGetAbiVersion() is null)
		{
			return;
		}

		try
		{
			if (source is null)
			{
				RefiiHostSetTextLookup(IntPtr.Zero);
				_hostTextLookup = null;
				return;
			}

			_hostTextLookup ??= HostTextForGuest;
			RefiiHostSetTextLookup(Marshal.GetFunctionPointerForDelegate(_hostTextLookup));
		}
		catch (EntryPointNotFoundException)
		{
		}
	}

	/// <summary>
	/// Installs the host's Babel lookup by tag string (<c>Engine_HostText.TryLookupTag</c>) for
	/// <c>SetTextFromTag</c> and <c>ExpressionWheel</c>. Called on the guest's thread; null unregisters.
	/// </summary>
	public static void SetTextTagLookup(HostTextTagQuery? source, Func<bool>? ready = null)
	{
		_hostTextTagSource = source;
		_hostTextTagReady = ready;
		if (TryGetAbiVersion() is null)
		{
			return;
		}

		try
		{
			if (source is null)
			{
				RefiiHostSetTextTagLookup(IntPtr.Zero);
				_hostTextTagLookup = null;
				return;
			}

			_hostTextTagLookup ??= HostTextTagForGuest;
			RefiiHostSetTextTagLookup(Marshal.GetFunctionPointerForDelegate(_hostTextTagLookup));
		}
		catch (EntryPointNotFoundException)
		{
		}
	}

	private static int WriteUtf16(string text, IntPtr buffer, uint capacity)
	{
		if (buffer == IntPtr.Zero || capacity == 0u)
		{
			return text.Length;
		}

		int written = (int)Math.Min((uint)text.Length, capacity - 1u);
		// Never split a UTF-16 surrogate pair: back off before an unpaired high surrogate.
		if (written > 0 && written < text.Length && char.IsHighSurrogate(text[written - 1]))
		{
			written--;
		}

		for (int i = 0; i < written; i++)
		{
			Marshal.WriteInt16(buffer, i * 2, (short)text[i]);
		}

		Marshal.WriteInt16(buffer, written * 2, 0);
		return written;
	}

	/// <summary>Host Babel lookup by uint32 key: UTF-16 unit count (&gt;= 0), -1 on miss, -2 when unready.</summary>
	private static int HostTextForGuest(uint key, IntPtr buffer, uint capacity)
	{
		try
		{
			if (_hostTextSource is not { } source || (_hostTextReady is { } ready && !ready()))
			{
				return -2;
			}

			if (!source(key, out string value))
			{
				return -1;
			}

			return WriteUtf16(value, buffer, capacity);
		}
		catch (Exception)
		{
			return -2;
		}
	}

	/// <summary>Host Babel lookup by tag string: UTF-16 unit count (&gt;= 0), -1 on miss, -2 when unready.</summary>
	private static int HostTextTagForGuest(IntPtr tagPtr, uint length, IntPtr buffer, uint capacity)
	{
		try
		{
			if (_hostTextTagSource is not { } source || (_hostTextTagReady is { } ready && !ready()))
			{
				return -2;
			}

			if (tagPtr == IntPtr.Zero || length == 0u)
			{
				return -1;
			}

			string tag = Marshal.PtrToStringUTF8(tagPtr, (int)Math.Min(length, 4096u)) ?? string.Empty;
			if (!source(tag, out string value))
			{
				return -1;
			}

			return WriteUtf16(value, buffer, capacity);
		}
		catch (Exception)
		{
			return -2;
		}
	}

	/// <summary>
	/// Points the guest VFS at Godot's asset override predicate.
	/// When Godot serves a virtual mod overlay (e.g. globals.gdb or book.babel), this answers 1
	/// so native VFS prioritizes Godot's virtual asset over loose files on disk; 2 when
	/// <paramref name="modOwned"/> states a mod contributed or composed the path, which a title that
	/// must tell a mod's file from the game's own loose file reads (core/host_asset_reader.h
	/// HostAssetOverrideKind).
	/// </summary>
	public static void SetAssetOverrideQuery(Func<string, bool>? source, Func<string, bool>? modOwned = null)
	{
		// Preserve the predicate callback so HostBridge.Initialize() can bind it once ABI is ready.
		_assetOverrideSource = source;
		_assetModOwnedSource = modOwned;

		if (TryGetAbiVersion() is null)
		{
			return;
		}

		try
		{
			if (source is null)
			{
				RefiiHostSetAssetOverrideQuery(IntPtr.Zero);
				_assetIsOverride = null;
				return;
			}

			_assetIsOverride ??= IsAssetOverrideForGuest;
			RefiiHostSetAssetOverrideQuery(Marshal.GetFunctionPointerForDelegate(_assetIsOverride));
		}
		catch (EntryPointNotFoundException)
		{
		}
	}

	private static int IsAssetOverrideForGuest(IntPtr path, UIntPtr length)
	{
		try
		{
			if (_assetOverrideSource is not { } source || path == IntPtr.Zero || length == UIntPtr.Zero)
			{
				return 0;
			}

			string name = Marshal.PtrToStringUTF8(path, (int)length);
			if (string.IsNullOrEmpty(name))
			{
				return 0;
			}

			bool isOverride = source(name);
			bool modOwned = isOverride && _assetModOwnedSource is { } owned && owned(name);
			if (isOverride || name.EndsWith(".gdb", StringComparison.OrdinalIgnoreCase) || name.EndsWith(".babel", StringComparison.OrdinalIgnoreCase))
			{
				GD.Print($"[host-bridge] IsAssetOverride('{name}') => {isOverride}{(modOwned ? " (mod-owned)" : string.Empty)}");
			}
			return modOwned ? 2 : isOverride ? 1 : 0;
		}
		catch (Exception e)
		{
			GD.PushWarning($"[host-assets] the guest's asset override check threw: {e.Message}");
			return 0;
		}
	}

	/// <summary>
	/// Points the guest's HASH lookups at Godot's index — the other half of
	/// <see cref="SetAssetReader"/>, registered separately. Pass null on the way out.
	/// </summary>
	public static void SetAssetNameResolver(Func<uint, string?>? source)
	{
		// Preserve the resolver delegate unconditionally.
		_assetNameSource = source;

		if (TryGetAbiVersion() is null)
		{
			return;
		}

		try
		{
			if (source is null)
			{
				RefiiHostSetAssetNameResolver(IntPtr.Zero);
				_assetNameResolver = null;
				return;
			}

			_assetNameResolver ??= AssetNameForHashForGuest;
			RefiiHostSetAssetNameResolver(
				Marshal.GetFunctionPointerForDelegate(_assetNameResolver));
		}
		catch (EntryPointNotFoundException)
		{
		}
	}

	/// <summary>
	/// One hash, resolved on the GUEST's thread. No exception may escape — it is reached through
	/// a C function pointer, so every failure leaves as a 0 return. ASCII, one byte per
	/// character; a name that would not fit is reported as a miss rather than truncated.
	/// </summary>
	private static uint AssetNameForHashForGuest(uint hash, IntPtr buffer, uint capacity)
	{
		try
		{
			if (_assetNameSource is not { } source || buffer == IntPtr.Zero || capacity == 0u)
			{
				return 0;
			}

			if (source(hash) is not { Length: > 0 } name)
			{
				return 0;
			}

			if ((uint)name.Length >= capacity)
			{
				return 0;
			}

			for (int i = 0; i < name.Length; i++)
			{
				Marshal.WriteByte(buffer, i, (byte)name[i]);
			}

			Marshal.WriteByte(buffer, name.Length, 0);
			return (uint)name.Length;
		}
		catch (Exception e)
		{
			GD.PushWarning($"[host-assets] the guest's hash lookup threw: {e.Message}");
			return 0;
		}
	}

	/// <summary>
	/// One asset, read on the GUEST's thread. No exception may escape — it is called through a
	/// C function pointer, so every failure leaves as a 0 return. Asked twice per asset: once
	/// with `buffer` null to state the size, once to fill it.
	/// </summary>
	private static int ReadAssetForGuest(IntPtr path, IntPtr buffer, uint capacity, IntPtr outSize)
	{
		long allocFrom = GC.GetAllocatedBytesForCurrentThread();
		try
		{
			if (outSize != IntPtr.Zero)
			{
				Marshal.WriteInt32(outSize, 0);
			}

			if (_assetSource is not { } source || path == IntPtr.Zero)
			{
				return 0;
			}

			if (Marshal.PtrToStringUTF8(path) is not { Length: > 0 } name)
			{
				return 0;
			}

			// A null buffer is the caller learning the length, not a failure — and nearly every
			// ask is this one, so it is served from the entry rather than a decompressed copy.
			if (buffer == IntPtr.Zero || capacity == 0u)
			{
				long known = _assetSize?.Invoke(name) ?? -1;
				if (known < 0)
				{
					return 0;
				}

				if (outSize != IntPtr.Zero)
				{
					Marshal.WriteInt32(outSize, (int)known);
				}

				return 1;
			}

			if (_assetReadInto is { } readInto)
			{
				var destination = new Refii.Core.Engine_NativeMemory(buffer, (int)Math.Min(capacity, int.MaxValue));
				int written = readInto(name, destination.Memory);
				if (written < 0)
				{
					return 0;
				}

				if (outSize != IntPtr.Zero)
				{
					Marshal.WriteInt32(outSize, written);
				}

				return 1;
			}

			if (source(name) is not { } bytes)
			{
				return 0;
			}

			if (outSize != IntPtr.Zero)
			{
				Marshal.WriteInt32(outSize, bytes.Length);
			}

			int copied = bytes.Length < (int)capacity ? bytes.Length : (int)capacity;
			Marshal.Copy(bytes, 0, buffer, copied);
			if (outSize != IntPtr.Zero)
			{
				Marshal.WriteInt32(outSize, copied);
			}

			return 1;
		}
		catch (Exception e)
		{
			GD.PushWarning($"[host-assets] the guest's asset read threw: {e.Message}");
			return 0;
		}
		finally
		{
			Refii.Core.Engine_GcFrames.Note(ref Refii.Core.Engine_GcFrames.GuestAssetReadBytes,
				GC.GetAllocatedBytesForCurrentThread() - allocFrom);
		}
	}

	/// <summary>
	/// A hard mod's published value by key (<c>combat.stamina</c>), or false when its hook has
	/// published none. The hook states the value; this never samples the guest.
	/// </summary>
	public static bool TryGetModValue(string key, out float value)
	{
		value = 0f;
		if (TryGetAbiVersion() is null || string.IsNullOrEmpty(key))
		{
			return false;
		}

		byte[] bytes = Utf8Scratch(key, out int length);
		try
		{
			return RefiiHostGetModValue(bytes, (uint)length, out value) != 0;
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

	/// <summary>Hands a hard mod a setting by key; its hook reads it with refii::mods::Setting.</summary>
	public static void SetModSetting(string key, float value)
	{
		if (TryGetAbiVersion() is null || string.IsNullOrEmpty(key))
		{
			return;
		}

		byte[] bytes = System.Text.Encoding.UTF8.GetBytes(key);
		TryNative(() => RefiiHostSetModSetting(bytes, (uint)bytes.Length, value));
	}

	/// <summary>
	/// <paramref name="text"/> as UTF-8 in a kept buffer, valid until this thread's next call: for a
	/// native call that copies what it needs, on a path a mod or the HUD takes every frame.
	/// </summary>
	private static byte[] Utf8Scratch(string text, out int length)
	{
		int needed = System.Text.Encoding.UTF8.GetByteCount(text);
		if (_utf8Scratch is null || _utf8Scratch.Length < needed)
		{
			_utf8Scratch = new byte[Math.Max(needed, 256)];
		}

		length = System.Text.Encoding.UTF8.GetBytes(text, _utf8Scratch);
		return _utf8Scratch;
	}

	[System.ThreadStatic]
	private static byte[]? _utf8Scratch;

	private static byte[]? _modEventBuffer;

	private static char[]? _modEventChars;

	/// <summary>
	/// Every mod event the payload posted since the last drain, oldest first: the kind
	/// (<c>Refii.Mods.ModApi.Events[kind]</c>) and the fields as the bus states them for Lua
	/// (<c>victim=123,damage=4.5,name='x'</c>). Only kinds in the mask set by
	/// <see cref="SetModEventMask"/> are ever posted.
	/// </summary>
	public static List<(int Kind, string Fields)> DrainModEvents()
	{
		var events = new List<(int, string)>();
		DrainModEvents(events);
		return events;
	}

	/// <summary><see cref="DrainModEvents()"/> into a kept list, replacing what it held. Main thread only.</summary>
	public static void DrainModEvents(List<(int Kind, string Fields)> events)
	{
		events.Clear();
		if (TryGetAbiVersion() is null || !IsGuestUp)
		{
			return;
		}

		_modEventBuffer ??= new byte[64 * 1024];
		_modEventChars ??= new char[System.Text.Encoding.UTF8.GetMaxCharCount(_modEventBuffer.Length)];
		try
		{
			for (int round = 0; round < 64; round++)
			{
				uint written = RefiiHostDrainModEvents(_modEventBuffer, (uint)_modEventBuffer.Length);
				if (written == 0)
				{
					break;
				}

				int count = System.Text.Encoding.UTF8.GetChars(_modEventBuffer, 0, (int)written, _modEventChars, 0);
				ReadModEventLines(_modEventChars.AsSpan(0, count), events);
			}
		}
		catch (EntryPointNotFoundException)
		{
		}
	}

	/// <summary>The drained records, <c>&lt;kind&gt;\t&lt;fields&gt;\n</c>: only the fields become a string.</summary>
	internal static void ReadModEventLines(ReadOnlySpan<char> text, List<(int Kind, string Fields)> events)
	{
		while (text.Length != 0)
		{
			int end = text.IndexOf('\n');
			ReadOnlySpan<char> line = end < 0 ? text : text[..end];
			text = end < 0 ? default : text[(end + 1)..];
			int tab = line.IndexOf('\t');
			if (tab > 0 && int.TryParse(line[..tab], out int kind))
			{
				events.Add((kind, new string(line[(tab + 1)..])));
			}
		}
	}

	/// <summary>
	/// Which event kinds the payload posts for <see cref="DrainModEvents"/>; an empty mask posts
	/// nothing. Words 0 and 1 go through the two mask exports, the words past them through the
	/// tick's <c>mask_word</c> command (mod_commands.cpp), so a kind at or past 128 takes effect
	/// on the next guest tick.
	/// </summary>
	public static void SetModEventMask(in Refii.Mods.ModEventMask mask)
	{
		if (TryGetAbiVersion() is null)
		{
			return;
		}

		try
		{
			RefiiHostSetModEventMaskHigh(mask.Word(1));
			RefiiHostSetModEventMask(mask.Word(0));
		}
		catch (EntryPointNotFoundException)
		{
		}

		for (int word = 2; word < Refii.Mods.ModEventMask.Words; word++)
		{
			PostModCommand($"mask_word event {word} {mask.Word(word):x}");
		}
	}

	/// <summary>
	/// One edge of a mod's input action ("mod.action", player 1 or 2, pressed or released); the
	/// guest raises the InputAction event on its next tick. Edges only, never per-frame state.
	/// </summary>
	public static void PostModInput(string action, int player, bool pressed)
	{
		if (TryGetAbiVersion() is null || string.IsNullOrEmpty(action) || (player != 1 && player != 2))
		{
			return;
		}

		byte[] bytes = System.Text.Encoding.UTF8.GetBytes(action);
		TryNative(() => RefiiHostPostModInput(bytes, (uint)bytes.Length, player, pressed ? 1 : 0));
	}

	/// <summary>
	/// A helper call or a query for the guest tick, one line: <c>give_gold 123 50</c>,
	/// <c>query 7 health 123</c> (the grammar is Fable2/src/vfs/src/hooks/mod_commands.cpp). A query's
	/// reply arrives through <see cref="DrainModEvents"/> under kind 1000 as
	/// <c>id=7,ok=true,current=80,max=120</c>.
	/// </summary>
	public static void PostModCommand(string line)
	{
		if (TryGetAbiVersion() is null || string.IsNullOrEmpty(line))
		{
			return;
		}

		byte[] bytes = Utf8Scratch(line, out int length);
		TryNative(() => RefiiHostPostModCommand(bytes, (uint)length));
	}

	private static byte[]? _modErrorBuffer;

	private static char[]? _modErrorChars;

	/// <summary>The mods' Lua errors (init and handlers) since the last drain, oldest first.</summary>
	public static List<string> DrainModErrors()
	{
		var errors = new List<string>();
		DrainModErrors(errors);
		return errors;
	}

	/// <summary><see cref="DrainModErrors()"/> into a kept list, replacing what it held. Main thread only.</summary>
	public static void DrainModErrors(List<string> errors)
	{
		errors.Clear();
		if (TryGetAbiVersion() is null || !IsGuestUp)
		{
			return;
		}

		_modErrorBuffer ??= new byte[32 * 1024];
		_modErrorChars ??= new char[System.Text.Encoding.UTF8.GetMaxCharCount(_modErrorBuffer.Length)];
		try
		{
			for (int round = 0; round < 8; round++)
			{
				uint written = RefiiHostDrainModErrors(_modErrorBuffer, (uint)_modErrorBuffer.Length);
				if (written == 0)
				{
					break;
				}

				int count = System.Text.Encoding.UTF8.GetChars(_modErrorBuffer, 0, (int)written, _modErrorChars, 0);
				ReadModErrorLines(_modErrorChars.AsSpan(0, count), errors);
			}
		}
		catch (EntryPointNotFoundException)
		{
		}
	}

	/// <summary>Splits drained newline-separated error lines without intermediate substring allocations.</summary>
	internal static void ReadModErrorLines(ReadOnlySpan<char> text, List<string> errors)
	{
		while (text.Length != 0)
		{
			int end = text.IndexOf('\n');
			ReadOnlySpan<char> line = end < 0 ? text : text[..end];
			text = end < 0 ? default : text[(end + 1)..];
			if (!line.IsEmpty)
			{
				errors.Add(new string(line));
			}
		}
	}

	/// <summary>
	/// A Godot script verdict handler: called by the payload ON THE GUEST THREAD, inside a seam,
	/// with the event's kind and table text; writes "cancel=1,&lt;field&gt;=&lt;number&gt;,…" into
	/// <c>output</c> and returns its length (0 for no change).
	/// </summary>
	[UnmanagedFunctionPointer(CallingConvention.Cdecl)]
	public delegate int ModVerdictFn(int kind, IntPtr fields, UIntPtr length, IntPtr output, UIntPtr capacity);

	/// <summary>Installs (or with null removes) the verdict handler; keep the delegate alive while installed.</summary>
	public static void SetModVerdictHandler(ModVerdictFn? handler)
	{
		if (TryGetAbiVersion() is null)
		{
			return;
		}

		TryNative(() => RefiiHostSetModVerdictHandler(handler));
	}

	/// <summary>
	/// A read-only query ("VERB ARGS...") answered at once from INSIDE the verdict handler, on the
	/// guest thread while the payload waits in the seam: the answer text ("ok=…,<fields>") and the
	/// native result — its length, or REFII_MOD_READ_OUTSIDE (-1) anywhere else, REFII_MOD_READ_REFUSED
	/// (-2) for a verb that is not a read.
	/// </summary>
	public static (int Result, string Answer) ModVerdictRead(string line)
	{
		if (TryGetAbiVersion() is null)
		{
			return (-1, string.Empty);
		}

		try
		{
			byte[] bytes = Encoding.UTF8.GetBytes(line);
			byte[] answer = new byte[2048];
			int result = RefiiHostModVerdictRead(bytes, (UIntPtr)bytes.Length, answer, (UIntPtr)answer.Length);
			return (result, result > 0 ? Encoding.UTF8.GetString(answer, 0, Math.Min(result, answer.Length - 1)) : string.Empty);
		}
		catch (EntryPointNotFoundException)
		{
			return (-1, string.Empty);
		}
	}

	/// <summary>Which event kinds the verdict handler is asked about; an empty mask asks about none. The words cross as <see cref="SetModEventMask"/>'s do.</summary>
	public static void SetModVerdictMask(in Refii.Mods.ModEventMask mask)
	{
		if (TryGetAbiVersion() is null)
		{
			return;
		}

		try
		{
			RefiiHostSetModVerdictMaskHigh(mask.Word(1));
			RefiiHostSetModVerdictMask(mask.Word(0));
		}
		catch (EntryPointNotFoundException)
		{
		}

		for (int word = 2; word < Refii.Mods.ModEventMask.Words; word++)
		{
			PostModCommand($"mask_word verdict {word} {mask.Word(word):x}");
		}
	}

	/// <summary>The guest entity a mod HANDLE stands for (what Lua and Godot scripts hold), or 0.</summary>
	public static uint ModHandleAddress(uint handle)
	{
		if (TryGetAbiVersion() is null || handle == 0)
		{
			return 0;
		}

		return TryNative(() => RefiiHostModHandleAddress(handle), 0u);
	}

	[DllImport(Library)]
	private static extern int RefiiNetCoopSend([MarshalAs(UnmanagedType.LPUTF8Str)] string text);

	[DllImport(Library)]
	private static extern uint RefiiNetCoopReceive(byte[] outText, uint capacity);

	[DllImport(Library)]
	private static extern void RefiiHostSetAssetReader(IntPtr reader);

	[DllImport(Library)]
	private static extern void RefiiHostSetModTextLookup(IntPtr lookup);

	[DllImport(Library)]
	private static extern void RefiiHostSetTextLookup(IntPtr lookup);

	[DllImport(Library)]
	private static extern void RefiiHostSetTextTagLookup(IntPtr lookup);

	[DllImport(Library)]
	private static extern void RefiiHostSetAssetOverrideQuery(IntPtr query);

	[DllImport(Library)]
	private static extern void RefiiHostSetAssetNameResolver(IntPtr resolver);

	[DllImport(Library)]
	private static extern int RefiiHostGetModValue(byte[] key, uint keyLength, out float value);

	[DllImport(Library)]
	private static extern void RefiiHostSetModSetting(byte[] key, uint keyLength, float value);

	[DllImport(Library)]
	private static extern uint RefiiHostDrainModEvents(byte[] outBuffer, uint capacity);

	[DllImport(Library)]
	private static extern void RefiiHostSetModEventMask(ulong mask);

	[DllImport(Library)]
	private static extern void RefiiHostSetModEventMaskHigh(ulong mask);

	[DllImport(Library)]
	private static extern void RefiiHostPostModInput(byte[] action, uint actionLength, int player, int pressed);

	[DllImport(Library)]
	private static extern void RefiiHostPostModCommand(byte[] line, uint lineLength);

	[DllImport(Library)]
	private static extern uint RefiiHostDrainModErrors(byte[] outBuffer, uint capacity);

	[DllImport(Library)]
	private static extern uint RefiiHostPlayerStateOutgoing(byte[] outBuffer, uint capacity);

	[DllImport(Library)]
	private static extern int RefiiHostPlayerStateReceive(byte[] message, uint length);

	[DllImport(Library)]
	private static extern uint RefiiHostPlayerStateDescribe(byte[] outBuffer, uint capacity);

	[DllImport(Library)]
	private static extern uint RefiiHostPlayerOwned();

	[DllImport(Library)]
	private static extern uint RefiiHostModHandleAddress(uint handle);

	[DllImport(Library)]
	private static extern void RefiiHostSetModVerdictHandler(ModVerdictFn? handler);

	[DllImport(Library)]
	private static extern void RefiiHostSetModVerdictMask(ulong mask);

	[DllImport(Library)]
	private static extern int RefiiHostModVerdictRead(byte[] line, UIntPtr lineLength, [Out] byte[] output, UIntPtr capacity);

	[DllImport(Library)]
	private static extern void RefiiHostSetModVerdictMaskHigh(ulong mask);

	/// <summary>Configures an explicit dynamic guest module path on platforms where it is supplied separately.</summary>
	public static bool SetGameModulePath(string absolutePath, out string message)
	{
		byte[] buffer = new byte[1024];
		int ok = RefiiHostSetGameModulePath(absolutePath, buffer, (nuint)buffer.Length);
		int length = System.Array.IndexOf(buffer, (byte)0);
		message = System.Text.Encoding.UTF8.GetString(buffer, 0, length < 0 ? buffer.Length : length);
		return ok == 1;
	}

	/// <summary>
	/// States the active renderer pipeline (<c>0</c> = Modern, <c>1</c> = Classic) to the native
	/// runtime so guest payload hooks skip Classic-only scene/particle work in Modern mode.
	/// </summary>
	public static void SetRendererMode(bool classic)
	{
		if (TryGetAbiVersion() is null)
		{
			return;
		}

		RefiiHostSetRendererMode(classic ? 1 : 0);
	}

	/// <summary>Monotonic player store generation counter; 0 when the native bridge is unavailable.</summary>
	public static uint GetPlayerStoreGeneration()
	{
		if (TryGetAbiVersion() is null)
		{
			return 0u;
		}

		return TryNative(() => RefiiHostGetPlayerStoreGeneration(), 0u);
	}

	[DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
	private static extern void RefiiHostSetRendererMode(int classic);

	[DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
	private static extern uint RefiiHostGetPlayerStoreGeneration();

	[DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
	private static extern int RefiiHostSetGameModulePath(
		[MarshalAs(UnmanagedType.LPUTF8Str)] string absolutePath, byte[] message, nuint capacity);
}
