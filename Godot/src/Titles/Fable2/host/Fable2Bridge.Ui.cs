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
	private static uint[]? _uiAttributeWords;

	[System.ThreadStatic]
	private static byte[]? _menuText;

	[System.ThreadStatic]
	private static byte[]? _menuKinds;

	[System.ThreadStatic]
	private static uint[]? _hudMeterHashes;

	[System.ThreadStatic]
	private static float[]? _hudMeterValues;

	[System.ThreadStatic]
	private static uint[]? _hudScriptIds;

	[System.ThreadStatic]
	private static uint[]? _spellBladeWords;

	private static readonly float[] _holdPromptAt = new float[3];
	private static readonly byte[] _holdPromptTitle = new byte[256];
	private static readonly byte[] _promptTitles = new byte[8192];

	public const uint FrontEndMainMenuList = 1010;

	public readonly record struct SaveCard(int Index, string Description);

	public static LiveAttribute[,]? GetUiAttributes(uint[] ids, uint presentation = 0) =>
		GetUiAttributes(ids, presentation, null);

	public static LiveAttribute[,]? GetUiAttributes(uint[] ids, uint presentation, LiveAttribute[,]? reuse)
	{
		if (ids.Length == 0)
		{
			return null;
		}

		uint elements = RefiiHostGetUiAttributes(presentation, ids, (uint)ids.Length, null, 0);
		if (elements == 0)
		{
			return null;
		}

		int stride = 2 + (ids.Length * 2);
		int needed = (int)elements * stride;
		if (_uiAttributeWords is null || _uiAttributeWords.Length < needed)
		{
			_uiAttributeWords = new uint[Math.Max(needed, 4096)];
		}

		uint[] words = _uiAttributeWords;
		uint written = RefiiHostGetUiAttributes(
			presentation, ids, (uint)ids.Length, words, (uint)needed);

		int rows = (int)Math.Min(written, elements);
		LiveAttribute[,] table = reuse is not null && reuse.GetLength(0) == rows && reuse.GetLength(1) == ids.Length
			? reuse
			: new LiveAttribute[rows, ids.Length];
		for (int row = 0; row < rows; ++row)
		{
			int at = row * stride;
			for (int column = 0; column < ids.Length; ++column)
			{
				int slot = at + 2 + (column * 2);
				table[row, column] = new LiveAttribute(words[slot], words[slot + 1] != 0);
			}
		}

		return table;
	}

	public static (uint Box, uint Vtable)? GetDisplayBox()
	{
		if (TryGetAbiVersion() is null)
		{
			return null;
		}

		uint box = RefiiHostGetDisplayBox(out uint vtable);
		vtable = GuestAddressToTu1(vtable);
		return box == 0 ? null : (box, vtable);
	}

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

	public static List<MenuChunk> TakeMenuChunks()
	{
		var chunks = new List<MenuChunk>();
		if (TryGetAbiVersion() is null)
		{
			return chunks;
		}

		byte[] text = _menuText ??= new byte[128 * 1024];
		byte[] kinds = _menuKinds ??= new byte[8192];
		Array.Clear(text);
		Array.Clear(kinds);
		uint count;
		try
		{
			count = RefiiHostTakeMenuChunks(text, (uint)text.Length, kinds, (uint)kinds.Length, 1024u);
		}
		catch (EntryPointNotFoundException)
		{
			return chunks;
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

		return chunks;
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

	public static List<(uint RecordId, int Category)> GetWornItems()
	{
		var worn = new List<(uint, int)>();
		if (TryGetAbiVersion() is null || !IsGuestUp)
		{
			return worn;
		}

		const int max = 64;
		uint[] words = new uint[max * 2];
		uint found;
		try
		{
			found = RefiiHostGetWornItems(words, (uint)words.Length);
		}
		catch (DllNotFoundException)
		{
			return worn;
		}
		catch (EntryPointNotFoundException)
		{
			return worn;
		}

		for (uint i = 0; i < found && i < max; ++i)
		{
			worn.Add((words[i * 2], (int)words[(i * 2) + 1]));
		}

		return worn;
	}

	public static SpellWheelState GetSpellBlade()
	{
		if (TryGetAbiVersion() is null || !IsGuestUp)
		{
			return default;
		}

		uint[] words = _spellBladeWords ??= new uint[53];
		try
		{
			if (RefiiHostGetSpellBlade(words, (uint)words.Length) == 0)
			{
				return default;
			}
		}
		catch (EntryPointNotFoundException)
		{
			return default;
		}

		return HostBridge.DecodeSpellWidget(words);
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

	public static List<SaveCard> GetSaveCards(out int cursor)
	{
		var list = new List<SaveCard>();
		cursor = 0;
		if (!TryGetAbiVersion().HasValue || !IsGuestUp)
		{
			return list;
		}

		byte[] array = new byte[4096];
		uint num;
		try
		{
			num = RefiiHostGetSaveCards(out var cursor2, out _, array, (uint)array.Length);
			cursor = (int)cursor2;
		}
		catch (EntryPointNotFoundException)
		{
			return list;
		}

		int num2 = 0;
		for (uint num3 = 0u; num3 < num; num3++)
		{
			if (num2 >= array.Length)
			{
				break;
			}

			int num4 = Array.IndexOf(array, (byte)0, num2);
			if (num4 < 0)
			{
				break;
			}

			list.Add(new SaveCard((int)num3, Encoding.UTF8.GetString(array, num2, num4 - num2)));
			num2 = num4 + 1;
		}

		return list;
	}

	public static Dictionary<uint, float> GetHudScriptMeters()
	{
		var values = new Dictionary<uint, float>();
		FillHudScriptMeters(values);
		return values;
	}

	public static void FillHudScriptMeters(Dictionary<uint, float> values)
	{
		values.Clear();
		if (!TryGetAbiVersion().HasValue || !IsGuestUp)
		{
			return;
		}

		uint[] hashes = _hudMeterHashes ??= new uint[256];
		float[] ratios = _hudMeterValues ??= new float[256];
		uint found;
		try
		{
			found = RefiiHostGetHudScriptMeters(hashes, ratios, (uint)hashes.Length);
		}
		catch (EntryPointNotFoundException)
		{
			return;
		}

		if (found > hashes.Length)
		{
			GD.PushWarning($"[host] the guest's HUD script store holds {found} meters, more " +
				$"than the {hashes.Length} asked for — the tail was not read");
			found = (uint)hashes.Length;
		}

		for (uint i = 0; i < found; ++i)
		{
			values[hashes[i]] = ratios[i] * 100f;
		}
	}

	public static Dictionary<uint, uint> GetHudScriptTexts()
	{
		var values = new Dictionary<uint, uint>();
		FillHudScriptTexts(values);
		return values;
	}

	public static void FillHudScriptTexts(Dictionary<uint, uint> values)
	{
		values.Clear();
		if (!TryGetAbiVersion().HasValue || !IsGuestUp)
		{
			return;
		}

		uint[] hashes = _hudMeterHashes ??= new uint[256];
		uint[] ids = _hudScriptIds ??= new uint[256];
		uint found;
		try
		{
			found = RefiiHostGetHudScriptTexts(hashes, ids, (uint)hashes.Length);
		}
		catch (EntryPointNotFoundException)
		{
			return;
		}

		if (found > hashes.Length)
		{
			GD.PushWarning($"[host] the guest's HUD script store holds {found} texts, more " +
				$"than the {hashes.Length} asked for — the tail was not read");
			found = (uint)hashes.Length;
		}

		for (uint i = 0; i < found; ++i)
		{
			values[hashes[i]] = ids[i];
		}
	}

	[DllImport(Library)]
	private static extern uint RefiiHostGetUiAttributes(
		uint presentation, uint[] ids, uint idCount, uint[]? outWords, uint outCapacity);

	[DllImport(Library)]
	private static extern uint RefiiHostGetDisplayBox(out uint vtable);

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
	private static extern uint RefiiHostGetWornItems(uint[] outWords, uint wordCapacity);

	[DllImport(Library)]
	private static extern int RefiiHostGetSpellBlade([Out] uint[] outWords, uint capacity);

	[DllImport(Library)]
	private static extern void RefiiHostSetListFoldDepth(uint screen, uint depth);

	[DllImport(Library)]
	private static extern uint RefiiHostGetSaveCards(
		out uint cursor, out uint baseSlot, [Out] byte[]? text, uint capacity);

	[DllImport(Library)]
	private static extern uint RefiiHostGetHudScriptMeters(
		[Out] uint[]? hashes, [Out] float[]? ratios, uint capacity);

	[DllImport(Library)]
	private static extern uint RefiiHostGetHudScriptTexts(
		[Out] uint[]? hashes, [Out] uint[]? textIds, uint capacity);
}
