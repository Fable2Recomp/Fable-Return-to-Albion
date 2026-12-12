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
	private static readonly byte[] _estateIntent = new byte[128];

	private static readonly byte[] _properties = new byte[32768];

	/// <summary>
	/// The dye texture composites for ONE inventory item INSTANCE (worn or carried) —
	/// <paramref name="item"/> is its guest address, <see cref="InventoryRecord.Item"/> —
	/// built on the host from the item's <c>AppearanceModifierComponent</c> GDB spec and the
	/// instance's lock-free <c>CInventoryInstanceDataDyed</c> state (zero PPC calls). Empty for an
	/// undyed item.
	/// </summary>
	public static GuestTextureComposite[] GetItemDyeLayers(uint item, out uint generation)
	{
		generation = 0;
		if (item == 0 || TryGetAbiVersion() is null || !IsGuestUp)
		{
			return System.Array.Empty<GuestTextureComposite>();
		}

		var words = new uint[6];
		uint ok;
		try
		{
			ok = RefiiHostGetItemDyeState(item, words, (uint)words.Length);
		}
		catch (EntryPointNotFoundException)
		{
			return System.Array.Empty<GuestTextureComposite>();
		}

		if (ok == 0u)
		{
			return System.Array.Empty<GuestTextureComposite>();
		}

		uint hash = 2166136261u;
		for (int i = 0; i < 6; ++i)
		{
			hash = (hash * 16777619u) ^ words[i];
		}
		generation = hash == 0u ? 1u : hash;

		uint flags = words[1];
		bool isOpen = (flags & 4u) != 0u;
		Refii.Hero.ClothingSlotDye? primary = (flags & 1u) != 0u ? ToClothingSlot(words[2], words[3]) : null;
		Refii.Hero.ClothingSlotDye? secondary = (flags & 2u) != 0u ? ToClothingSlot(words[4], words[5]) : null;
		return Refii.Hero.Engine_ClothingDyeLayers.BuildForItem(words[0], primary, secondary, isOpen);
	}

	private static Refii.Hero.ClothingSlotDye ToClothingSlot(uint colour, uint brightness) => new(
		(byte)(colour >> 16), (byte)(colour >> 8), (byte)colour,
		BitConverter.UInt32BitsToSingle(brightness));

	/// <summary>A player's properties (1 or 2; 0 the player whose menus are open).</summary>
	public static List<Property> GetProperties(int player)
	{
		var list = new List<Property>();
		if (TryGetAbiVersion() is null || !IsGuestUp)
		{
			return list;
		}

		uint written;
		try
		{
			written = RefiiHostGetProperties(player, _properties, (uint)_properties.Length);
		}
		catch (EntryPointNotFoundException)
		{
			return list;
		}

		if (written == 0 || written >= _properties.Length)
		{
			return list;
		}

		foreach (string line in Encoding.UTF8.GetString(_properties, 0, (int)written).Split('\n'))
		{
			string[] p = line.Split('\t');
			if (p.Length >= 7 &&
				ulong.TryParse(p[0], System.Globalization.NumberStyles.HexNumber, null, out ulong uid) &&
				uint.TryParse(p[2], out uint flags) && int.TryParse(p[3], out int income) &&
				int.TryParse(p[4], out int value) &&
				float.TryParse(p[5], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out float condition) &&
				int.TryParse(p[6], out int cost))
			{
				int bought = p.Length >= 8 && int.TryParse(p[7], out int paid) ? paid : 0;
				list.Add(new Property(uid, p[1], flags, income, value, condition, cost, bought));
			}
		}

		return list;
	}

	/// <summary>
	/// The oldest property notice: kind 0 disrepair, 1 repaired, 2 not enough gold, 3 nothing to
	/// repair, 6 a purchase shared with the partner (the building's UID); 4 owed gold paid on return,
	/// 5 a sale's half paid to the partner (the gold in <c>Uid</c>).
	/// </summary>
	public static (int Kind, ulong Uid)? TakePropertyNotice()
	{
		if (TryGetAbiVersion() is null)
		{
			return null;
		}

		try
		{
			return RefiiHostTakePropertyNotice(out int kind, out ulong uid) != 0 ? (kind, uid) : null;
		}
		catch (EntryPointNotFoundException)
		{
			return null;
		}
	}

	/// <summary>
	/// The partnership between the two heroes in the game (Fable 3's): 0 none, 1 business partners,
	/// 2 married; null when both heroes are not here with their identities known.
	/// </summary>
	public static int? GetPartnership()
	{
		if (TryGetAbiVersion() is null || !IsGuestUp)
		{
			return null;
		}

		try
		{
			return RefiiHostGetPartnership(out int kind) != 0 ? kind : null;
		}
		catch (EntryPointNotFoundException)
		{
			return null;
		}
	}

	/// <summary>
	/// The oldest household action for the co-op peer to run (<c>&lt;action&gt;:&lt;uid&gt;:&lt;value&gt;</c>):
	/// a joiner's estate action, gift, furniture level or bed, or the host's kept gift; null when none.
	/// </summary>
	public static string? TakeEstateIntent()
	{
		if (TryGetAbiVersion() is null)
		{
			return null;
		}

		try
		{
			uint written = RefiiHostTakeEstateIntent(_estateIntent, (uint)_estateIntent.Length);
			return written == 0 ? null : Encoding.UTF8.GetString(_estateIntent, 0, (int)written);
		}
		catch (EntryPointNotFoundException)
		{
			return null;
		}
	}

	/// <summary>How many of an item (by its GDB record name) player <paramref name="player"/>'s hero carries; -1 without the hero.</summary>
	public static int GetItemCount(int player, string record)
	{
		if (TryGetAbiVersion() is null || !IsGuestUp)
		{
			return -1;
		}

		try
		{
			return RefiiHostGetItemCount(player, Fnv1(record));
		}
		catch (EntryPointNotFoundException)
		{
			return -1;
		}
	}

	/// <summary>Sets the partnership in both heroes' saved values (0 ends it). False when it could not.</summary>
	public static bool SetPartnership(int kind)
	{
		if (TryGetAbiVersion() is null || !IsGuestUp)
		{
			return false;
		}

		try
		{
			return RefiiHostSetPartnership(kind) != 0;
		}
		catch (EntryPointNotFoundException)
		{
			return false;
		}
	}

	/// <summary>
	/// A villager's opinion of player 1 or 2 by its network id: love, fear, attractiveness,
	/// morality and respect into <paramref name="axes"/> (five). False when it is not found here.
	/// </summary>
	public static bool GetOpinionOfUid(ulong uid, int player, float[] axes)
	{
		if (uid == 0ul || axes.Length < 5 || TryGetAbiVersion() is null || !IsGuestUp)
		{
			return false;
		}

		try
		{
			return RefiiHostGetOpinionOfUid(uid, player, axes) != 0;
		}
		catch (EntryPointNotFoundException)
		{
			return false;
		}
	}

	/// <summary>
	/// The 3D object the current in-game menu panel shows, as the guest states it. Null when
	/// no screen has one spawned.
	/// </summary>
	/// <remarks>
	/// `ScreenId` names which panel it belongs to (8 receive-items, 15 items/weapons, 22 shop,
	/// 25 gift, 26 selection, 27 decoration) — and therefore which anchor element to hang it
	/// on. The model hash is the same currency the model index keys on. `Item` is the inventory
	/// item INSTANCE the panel shows (<see cref="InventoryRecord.Item"/>), the key
	/// <see cref="GetItemDyeLayers"/> takes; 0 when the panel shows no owned item.
	/// </remarks>
	public readonly record struct UiPreviewObject(
		uint ScreenId, uint ModelHash, uint Entity,
		Vector3 Translation, Vector3 Rotation, float Scale, int RotationAxis,
		uint Item = 0);

	/// <summary>
	/// One record in the hero's inventory. NOT one item — see <see cref="Fable2Bridge.GetHeroInventory"/>.
	/// </summary>
	/// <param name="RecordId">The FNV-1 GDB key. NOT unique across records.</param>
	/// <param name="Count">How many of this thing the record holds.</param>
	/// <param name="Category">−1 when the item states none.</param>
	/// <param name="Viewed">The new-item marker the pause tabs decorate with.</param>
	/// <param name="Item">The item INSTANCE the inventory node holds (its guest address) — the
	/// key the dye reads take (<see cref="GetItemDyeLayers"/>); 0 when the snapshot stated none.
	/// Meaningful only until the next inventory sample.</param>
	public readonly record struct InventoryRecord(
		uint RecordId, int Count, int Category, bool Viewed, uint Item = 0);

	/// <summary>
	/// The hero's completed quests, UNSORTED. The page's order is descending by the GDB property
	/// `DisplayPriority`, which is a lookup for the caller to do.
	/// </summary>
	public static List<CompletedQuest> GetCompletedQuests()
	{
		var quests = new List<CompletedQuest>();
		if (TryGetAbiVersion() is null || !IsGuestUp)
		{
			return quests;
		}

		var conclusion = new byte[64];
		uint total;
		try
		{
			total = RefiiHostGetCompletedQuests(0u, out _, out _, out _, conclusion, 0u);
		}
		catch (EntryPointNotFoundException)
		{
			return quests;
		}

		for (uint index = 0; index < total; ++index)
		{
			RefiiHostGetCompletedQuests(
				index, out uint record, out int money, out int renown,
				conclusion, (uint)conclusion.Length);
			quests.Add(new CompletedQuest(record, money, renown, Utf8(conclusion)));
		}

		return quests;
	}

	/// <summary>
	/// One entry in the hero's quest log. `RecordId` is the quest DEFINITION's GDB key and the flags
	/// are the guest's own state bytes; every number is a plain field on the quest object, named by
	/// the save serialiser `sub_825237C8`: `Rating` +28, `RewardRenown` +32, `RewardMoney` +36,
	/// `CurrentObjectiveParameter` +40, `DaysRemaining` +44; <paramref name="TaskCount"/> is the length
	/// of the task vector at +104/+108. Read for the minimaps' quest markers (the world map's minimap
	/// page and the minimap mod).
	/// </summary>
	public readonly record struct QuestEntry(
		uint RecordId, bool Unlocked, bool Completed, bool Failed, bool OnWorldMap, bool Viewed,
		bool Primary, bool Active,
		int Rating, int RewardRenown, int RewardMoney, int ObjectiveParameter,
		float DaysRemaining, int TaskCount,

		/// <summary>The entity the quest's objective weak-references (`quest+84`), or 0 — what
		/// the minimap plots as an "other quest" marker.</summary>
		uint ObjectiveEntity = 0);

	/// <summary>
	/// One quest's task lines' completed flags, in the task vector's order (`quest+104` entries,
	/// byte +4). Empty when the quest has none or the guest is down.
	/// </summary>
	public static bool[] GetQuestTaskStates(uint recordId)
	{
		if (TryGetAbiVersion() is null || !IsGuestUp || recordId == 0u)
		{
			return System.Array.Empty<bool>();
		}

		var completed = new byte[128];
		uint count;
		try
		{
			count = RefiiHostGetQuestTaskStates(recordId, completed, (uint)completed.Length);
		}
		catch (System.EntryPointNotFoundException)
		{
			return System.Array.Empty<bool>();
		}

		var states = new bool[System.Math.Min(count, (uint)completed.Length)];
		for (int i = 0; i < states.Length; ++i)
		{
			states[i] = completed[i] != 0;
		}

		return states;
	}

	/// <summary>
	/// The hero's quest log. The world map's Quests and Jobs are this one list filtered
	/// differently — the split is the definition's GDB `Type` (5 is a Job), which the caller
	/// resolves because the host has no GDB. Empty when the walk saw the container move.
	/// </summary>
	public static List<QuestEntry> GetQuestLog()
	{
		var quests = new List<QuestEntry>();
		GetQuestLog(quests);
		return quests;
	}

	/// <summary><see cref="GetQuestLog()"/> into a kept list, replacing what it held: a mod's minimap asks every frame.</summary>
	public static void GetQuestLog(List<QuestEntry> quests)
	{
		quests.Clear();
		if (TryGetAbiVersion() is null || !IsGuestUp)
		{
			return;
		}

		const int max = 256;
		const int stride = 9;
		uint[] words = _questWords ??= new uint[max * stride];
		uint found;
		try
		{
			found = RefiiHostGetQuestLog(words, (uint)words.Length);
		}
		catch (System.DllNotFoundException)
		{
			return;
		}
		catch (System.EntryPointNotFoundException)
		{
			return;
		}

		for (uint i = 0; i < found && i < max; ++i)
		{
			uint at = i * stride;
			uint flags = words[at + 1];
			quests.Add(new QuestEntry(
				words[at],
				(flags & 1u) != 0u,
				(flags & 2u) != 0u,
				(flags & 4u) != 0u,
				(flags & 8u) != 0u,
				(flags & 16u) != 0u,
				(flags & 32u) != 0u,
				(flags & 64u) != 0u,
				(int)words[at + 2],
				(int)words[at + 3],
				(int)words[at + 4],
				(int)words[at + 5],
				System.BitConverter.Int32BitsToSingle((int)words[at + 6]),
				(int)words[at + 7],
				words[at + 8]));
		}
	}

	[System.ThreadStatic]
	private static uint[]? _questWords;

	/// <summary>
	/// The items the hero is WEARING, by GDB record id — what a clothing list must not offer
	/// again. Empty when nothing is worn, when the guest is down, and also when the walk saw the
	/// container move under it (a push reallocates); see the native side.
	/// </summary>
	public static List<InventoryRecord> GetHeroInventory()
	{
		var records = new List<InventoryRecord>();
		if (TryGetAbiVersion() is null || !IsGuestUp)
		{
			return records;
		}

		// Five words per record, the item instance last (RefiiHostGetHeroInventoryItems).
		const int stride = 5;
		uint count;
		try
		{
			count = RefiiHostGetHeroInventoryItems(null, 0);
		}
		catch (EntryPointNotFoundException)
		{
			return records;
		}

		if (count == 0)
		{
			return records;
		}

		// The snapshot is published whole on the guest's thread; headroom only for a publish
		// landing between the probe and the read.
		var words = new uint[(count + 32u) * stride];
		uint written = RefiiHostGetHeroInventoryItems(words, (uint)words.Length);

		int usable = (int)Math.Min(written, (uint)(words.Length / stride));
		for (int i = 0; i < usable; ++i)
		{
			int at = i * stride;
			records.Add(new InventoryRecord(
				words[at], (int)words[at + 1], (int)words[at + 2], words[at + 3] != 0u, words[at + 4]));
		}

		return records;
	}

	/// <summary>One worn item's dye slot: the colour the guest stores and the brightness.</summary>
	public readonly record struct SlotDye(byte Red, byte Green, byte Blue, float Brightness);

	/// <summary>
	/// One worn item's dye, off its own instance record (<c>RefiiHostGetEntityWornDyes</c>): the
	/// record hash and each slot the guest's own test (<c>sub_826CAFA8</c>) calls dyed; null for
	/// a slot that is not.
	/// </summary>
	public readonly record struct WornDye(uint Record, SlotDye? Primary, SlotDye? Secondary);

	/// <summary>What the entity wears, with each item's dye, in its worn order. Empty when unreadable.</summary>
	public static List<WornDye> GetEntityWornDyes(uint entity) => GetEntityWornDyes(entity, out _);

	/// <summary>
	/// What the entity wears, with each item's dye and the wearer's open-coat flag
	/// (<c>comp15+61</c>), in worn order. Empty when unreadable.
	/// </summary>
	public static List<WornDye> GetEntityWornDyes(uint entity, out bool isOpen)
	{
		isOpen = false;
		const int stride = 6;
		var result = new List<WornDye>();
		if (entity == 0u || TryGetAbiVersion() is null || !IsGuestUp)
		{
			return result;
		}

		var words = new uint[64 * stride];
		uint count;
		try
		{
			count = RefiiHostGetEntityWornDyes(entity, words, (uint)words.Length);
		}
		catch (EntryPointNotFoundException)
		{
			return result;
		}

		// A colour word packs the guest's bytes from the low end: blue, green, red, alpha.
		static SlotDye Slot(uint colour, uint brightness) => new(
			(byte)(colour >> 16), (byte)(colour >> 8), (byte)colour,
			BitConverter.UInt32BitsToSingle(brightness));

		for (int i = 0; i < count && (i + 1) * stride <= words.Length; ++i)
		{
			int at = i * stride;
			uint flags = words[at + 1];
			if ((flags & 4u) != 0u)
			{
				isOpen = true;
			}
			result.Add(new WornDye(
				words[at],
				(flags & 1u) != 0u ? Slot(words[at + 2], words[at + 3]) : null,
				(flags & 2u) != 0u ? Slot(words[at + 4], words[at + 5]) : null));
		}

		return result;
	}

	/// <summary>One scar as <c>CECMorph</c> holds it: body-area mask, texture-morph record, permanence.</summary>
	public readonly record struct Scar(uint Area, uint Record, bool Permanent);

	/// <summary>The entity's scars (<c>RefiiHostGetEntityScars</c>), in the guest's order. Empty when it has none.</summary>
	public static List<Scar> GetEntityScars(uint entity)
	{
		var result = new List<Scar>();
		if (entity == 0u || TryGetAbiVersion() is null || !IsGuestUp)
		{
			return result;
		}

		var words = new uint[64 * 3];
		uint count;
		try
		{
			count = RefiiHostGetEntityScars(entity, words, (uint)words.Length);
		}
		catch (EntryPointNotFoundException)
		{
			return result;
		}

		for (int i = 0; i < count && (i + 1) * 3 <= words.Length; ++i)
		{
			result.Add(new Scar(words[i * 3], words[(i * 3) + 1], words[(i * 3) + 2] != 0u));
		}

		return result;
	}

	/// <summary>
	/// The entity's own gender, as <c>CECGender</c> states it (<c>RefiiHostGetEntityGender</c>):
	/// true female, false male, null when the entity has no gender component.
	/// </summary>
	public static bool? GetEntityFemale(uint entity)
	{
		if (entity == 0u || TryGetAbiVersion() is null || !IsGuestUp)
		{
			return null;
		}

		try
		{
			return RefiiHostGetEntityGender(entity) switch
			{
				1u => true,
				2u => false,
				_ => null,
			};
		}
		catch (EntryPointNotFoundException)
		{
			return null;
		}
	}

	/// <summary>
	/// Player 1's or 2's inventory, whoever's menus are open (<c>RefiiHostGetPlayerInventory</c>, the pump's
	/// per-player snapshot), with whether the hero wears each record. Empty for any other player.
	/// </summary>
	public static List<(InventoryRecord Record, bool Worn)> GetPlayerInventory(int player)
	{
		var records = new List<(InventoryRecord, bool)>();
		if (player is not (1 or 2) || TryGetAbiVersion() is null || !IsGuestUp)
		{
			return records;
		}

		const int stride = 4;
		uint count;
		try
		{
			count = RefiiHostGetPlayerInventory(player, null, 0);
		}
		catch (EntryPointNotFoundException)
		{
			return records;
		}

		if (count == 0)
		{
			return records;
		}

		var words = new uint[(count + 32u) * stride];
		uint written = RefiiHostGetPlayerInventory(player, words, (uint)words.Length);
		int usable = (int)Math.Min(written, (uint)(words.Length / stride));
		for (int i = 0; i < usable; ++i)
		{
			int at = i * stride;
			records.Add((new InventoryRecord(words[at], (int)words[at + 1], (int)words[at + 2], (words[at + 3] & 1u) != 0u),
				(words[at + 3] & 2u) != 0u));
		}

		return records;
	}

}
