using Godot;
using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Text;
using Refii.Ui;
using static Refii.Ui.Engine_UiModel;

namespace Refii.Titles.Fable2;

using Refii.Host;
using static Refii.Host.HostBridge;

public static partial class Fable2Bridge
{
	[System.ThreadStatic]
	private static byte[]? _menuText;

	[System.ThreadStatic]
	private static byte[]? _menuKinds;

	private static readonly float[] _holdPromptAt = new float[3];
	private static readonly byte[] _holdPromptTitle = new byte[256];
	private static readonly byte[] _promptTitles = new byte[8192];

	public const uint FrontEndMainMenuList = 1010;

	public static bool? GetSubtitles()
	{
		if (TryGetAbiVersion() is null)
		{
			return null;
		}

		return RefiiHostGetSubtitles() switch { 1 => true, 0 => false, _ => null };
	}

	public static (Vector3 Anchor, string Title)? GetPlayerTwoHoldPrompt()
	{
		if (TryGetAbiVersion() is null || !IsGuestUp)
		{
			return null;
		}

		try
		{
			if (RefiiHostGetPlayerTwoHoldPrompt(_holdPromptAt, _holdPromptTitle, (uint)_holdPromptTitle.Length) == 0)
			{
				return null;
			}
		}
		catch (EntryPointNotFoundException)
		{
			return null;
		}

		int length = Array.IndexOf(_holdPromptTitle, (byte)0);
		string title = Encoding.UTF8.GetString(_holdPromptTitle, 0, length < 0 ? _holdPromptTitle.Length : length);
		return (new Vector3(_holdPromptAt[0], _holdPromptAt[1], _holdPromptAt[2]), title);
	}

	public static void GetPromptTitles(Dictionary<uint, (int Player, string Title)> into)
	{
		into.Clear();
		if (TryGetAbiVersion() is null || !IsGuestUp)
		{
			return;
		}

		uint written;
		try
		{
			written = RefiiHostGetPromptTitles(_promptTitles, (uint)_promptTitles.Length);
		}
		catch (EntryPointNotFoundException)
		{
			return;
		}

		if (written == 0 || written >= _promptTitles.Length)
		{
			return;
		}

		foreach (string line in Encoding.UTF8.GetString(_promptTitles, 0, (int)written).Split('\n'))
		{
			string[] parts = line.Split('\t');
			if (parts.Length == 3 && uint.TryParse(parts[0], out uint thing) && int.TryParse(parts[1], out int player))
			{
				into[thing] = (player, parts[2]);
			}
		}
	}

	public static (ulong Recorded, uint Pending, ulong Dropped) MenuChunkCounters()
	{
		if (TryGetAbiVersion() is null)
		{
			return (0UL, 0u, 0UL);
		}

		RefiiHostMenuChunkCounters(out ulong recorded, out uint pending, out ulong dropped);
		return (recorded, pending, dropped);
	}

	private static readonly List<MenuChunk> EmptyMenuChunks = new();

	public static List<MenuChunk> TakeMenuChunks()
	{
		if (TryGetAbiVersion() is null || MenuChunkCounters().Pending == 0)
		{
			return EmptyMenuChunks;
		}

		var chunks = new List<MenuChunk>();

		// Drained until none waits, the buffers grown for a record that fits none.
		for (int pass = 0; pass < DrainPasses; ++pass)
		{
			uint taken = TakeMenuChunksOnce(chunks);
			if (MenuChunkCounters().Pending == 0 || (taken == 0 && !GrowDrain(ref _menuText, ref _menuKinds)))
			{
				break;
			}
		}

		return chunks;
	}

	private const int DrainPasses = 64;
	private const int DrainTextCeiling = 16 * 1024 * 1024;
	private const int DrainKindCeiling = 1024 * 1024;

	private static bool GrowDrain(ref byte[]? text, ref byte[]? kinds)
	{
		if (text is null || kinds is null ||
			(text.Length >= DrainTextCeiling && kinds.Length >= DrainKindCeiling))
		{
			return false;
		}

		text = new byte[Math.Min(text.Length * 4, DrainTextCeiling)];
		kinds = new byte[Math.Min(kinds.Length * 4, DrainKindCeiling)];
		return true;
	}

	private static uint TakeMenuChunksOnce(List<MenuChunk> chunks)
	{
		byte[] text = _menuText ??= new byte[128 * 1024];
		byte[] kinds = _menuKinds ??= new byte[8192];
		uint count;
		try
		{
			count = RefiiHostTakeMenuChunks(text, (uint)text.Length, kinds, (uint)kinds.Length, 1024u);
		}
		catch (EntryPointNotFoundException)
		{
			return 0u;
		}

		int at = 0;
		int kindAt = 0;
		string Next()
		{
			int end = Array.IndexOf(text, (byte)0, at);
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
			uint presentation = uint.TryParse(Next(),
				System.Globalization.NumberStyles.HexNumber,
				System.Globalization.CultureInfo.InvariantCulture, out uint parsed) ? parsed : 0u;
			string chunk = Next();
			int staged = kinds[kindAt++];

			var attributes = new Dictionary<string, string>(staged, StringComparer.Ordinal);
			for (int i = 0; i < staged && kindAt < kinds.Length; ++i)
			{
				++kindAt;
				string name = Next();
				attributes[name] = Next();
			}

			chunks.Add(new MenuChunk(presentation, chunk, attributes));
		}

		return count;
	}

	public static uint GetMenuScreenId()
	{
		if (TryGetAbiVersion() is null || !IsGuestUp)
		{
			return Engine_UiMenuSources.AnyScreen;
		}

		try
		{
			return RefiiHostGetMenuScreenId();
		}
		catch (EntryPointNotFoundException)
		{
			return Engine_UiMenuSources.AnyScreen;
		}
	}

	public static uint UiDataGeneration()
	{
		if (TryGetAbiVersion() is null)
		{
			return 0u;
		}

		try
		{
			return RefiiHostUiDataGeneration();
		}
		catch (EntryPointNotFoundException)
		{
			return 0u;
		}
	}

	public static void SetListFoldDepth(uint screen, uint depth)
	{
		if (TryGetAbiVersion() is null)
		{
			return;
		}

		try
		{
			RefiiHostSetListFoldDepth(screen, depth);
		}
		catch (EntryPointNotFoundException)
		{
		}
	}

	[DllImport(Library)]
	private static extern int RefiiHostGetSubtitles();

	[DllImport(Library)]
	private static extern int RefiiHostGetPlayerTwoHoldPrompt([Out] float[] at, [Out] byte[] title, uint capacity);

	[DllImport(Library)]
	private static extern uint RefiiHostGetPromptTitles([Out] byte[] text, uint capacity);

	[DllImport(Library)]
	private static extern void RefiiHostMenuChunkCounters(
		out ulong outRecorded, out uint outPending, out ulong outDropped);

	[DllImport(Library)]
	private static extern uint RefiiHostTakeMenuChunks(
		byte[] outUtf8, uint utf8Capacity, byte[] outKinds, uint kindsCapacity, uint maxRecords);

	[DllImport(Library)]
	private static extern uint RefiiHostGetMenuScreenId();

	[DllImport(Library)]
	private static extern uint RefiiHostUiDataGeneration();

	[DllImport(Library)]
	private static extern void RefiiHostSetListFoldDepth(uint screen, uint depth);
}
