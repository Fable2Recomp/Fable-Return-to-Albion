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
	private static uint[]? _realEstateWords;

	[ThreadStatic]
	private static byte[]? _realEstateOccupant;

	private static readonly uint[] _dyeStateWords = new uint[160 * DyeStateWords];

	/// <summary>Words per entry of <c>RefiiHostGetDyeStates</c>: item, record, flags.</summary>
	private const int DyeStateWords = 3;

	private static readonly byte[] _estateIntent = new byte[128];

	private static uint[]? _furnitureWords;

	private static readonly byte[] _properties = new byte[32768];

	private static byte[]? _shopFrontText;

	private static uint[]? _shopFrontWords;

	/// <summary>
	/// The layers the guest's own dye builder states for ONE inventory item INSTANCE (worn or
	/// not) — <paramref name="item"/> is its guest address, <see cref="InventoryRecord.Item"/> —
	/// in the same words a character's composites use, so the menu shows a dyed garment through
	/// the very compositor that dresses the hero. The dye is the instance's own record, so two
	/// copies of one record answer apart. Empty for an undyed item.
	/// </summary>
	public static GuestTextureComposite[] GetItemDyeLayers(uint item, out uint generation)
	{
		generation = 0;
		if (item == 0 || TryGetAbiVersion() is null || !IsGuestUp)
		{
			return System.Array.Empty<GuestTextureComposite>();
		}

		uint[] words = _textureLayerWords;
		uint written;
		try
		{
			written = RefiiHostGetItemDyeLayers(item, words, (uint)words.Length, out generation);
		}
		catch (EntryPointNotFoundException)
		{
			return System.Array.Empty<GuestTextureComposite>();
		}

		return DecodeTextureLayers(words, written);
	}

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
	/// Names the region to sample. The pump answers one tick later — it cannot know which row
	/// is highlighted, and sampling calls eleven guest providers so it has to run over there.
	/// </summary>
	public static void SetWorldMapRegion(uint index)
	{
		if (TryGetAbiVersion() is null || !IsGuestUp)
		{
			return;
		}

		try
		{
			RefiiHostSetWorldMapRegion(index);
		}
		catch (EntryPointNotFoundException)
		{
		}
	}

	/// <summary>
	/// Screen 28's one building. The screen's left column is a list of COMMANDS, not of
	/// properties: there is a single building, resolved when it opens, and nothing to select.
	///
	/// Every number is the guest's own answer, because each walks something the host has no
	/// business reproducing — a prosperity term off a world component, a GDB adjustment array
	/// matched against <see cref="TypeMask"/>, an occupant-opinion term weighted over five
	/// personality axes. The PRESENTATION is entirely ours: the star bin, the gold prefix, the
	/// negative recolour, which Variable row stands and which legend Page 2 carries.
	///
	/// <paramref name="Record"/> is the GDB record the text hangs off — NOT the building
	/// entity's own record. `sub_821DA3B0` takes the entity's def handle, then a property named
	/// after the component's class, and the entry-ref that yields is this hash.
	///
	/// <paramref name="TitleRecord"/> is the hero's current title record (`heroComponent57+92`),
	/// which is how the guest names the owner of a building the hero owns and is not renting
	/// out: `HeroTitleComponent.TextTag` through Babel. <paramref name="Occupant"/> is the
	/// creature name of the tenant, or of the owner when that is not the hero — empty in the
	/// hero-owned case, because the hero has no creature name.
	/// </summary>
	public readonly record struct RealEstate(
		bool Known, uint Record, uint TypeMask, bool Owned, bool HasTenant,
		int Value, int Economy, int Decoration, int Income, int SalePrice, int SellingFees,
		int NotVacant, int OwnerKilled, int HeroOpinion, uint BonusesRecord, string Occupant,
		uint TitleRecord)
	{
		/// <summary>The guest's own "is a business" test — `mask &amp; 0xEFE` at 0x82999CF8.
		/// Every type but HOME and UNIQUE.</summary>
		public bool IsBusiness => (TypeMask & 0xEFEu) != 0u;

		/// <summary>Which BuildingType this is: the FIRST set bit, as `sub_8299A550` decodes it.
		/// 0 HOME, 1 DOCK, 2 FARM, 3 TOWNHALL, 4 WAREHOUSE, 5 SHOP, 6 BAR, 7 BORDELLO, 8 UNIQUE,
		/// 9 STALL, 10 HOUSE, 11 TEMPLE; -1 when nothing is set.</summary>
		public int Type
		{
			get
			{
				for (int bit = 0; bit < 12; ++bit)
				{
					if ((TypeMask & (1u << bit)) != 0u)
					{
						return bit;
					}
				}

				return -1;
			}
		}

		/// <summary>`sub_8299AF88`'s bins, over the building's current value.</summary>
		public int Stars => Value <= 0 ? 0
			: Value < 5000 ? 1
			: Value < 12000 ? 2
			: Value < 26000 ? 3
			: Value < 55000 ? 4
			: 5;
	}

	/// <summary>Names the property under the world map's cursor (0 for none); the pump samples it.</summary>
	public static void RequestPropertyEstate(ulong uid)
	{
		if (TryGetAbiVersion() is null)
		{
			return;
		}

		try
		{
			RefiiHostRequestPropertyEstate(uid);
		}
		catch (EntryPointNotFoundException)
		{
		}
	}

	/// <summary>
	/// Screen 28's numbers for the property <paramref name="uid"/>, sampled while its building's
	/// region is loaded; not <see cref="RealEstate.Known"/> otherwise, or before the pump answers.
	/// </summary>
	public static RealEstate GetPropertyEstate(ulong uid)
	{
		if (TryGetAbiVersion() is null || !IsGuestUp || uid == 0ul)
		{
			return default;
		}

		uint[] words = _realEstateWords ??= new uint[15];
		byte[] occupant = _realEstateOccupant ??= new byte[128];
		occupant[0] = 0;
		uint known;
		try
		{
			known = RefiiHostGetPropertyEstate(uid, words, (uint)words.Length, occupant, (uint)occupant.Length);
		}
		catch (EntryPointNotFoundException)
		{
			return default;
		}

		return known == 0u ? default : DecodeRealEstate(true, words, occupant);
	}

	/// <summary>Reads screen 28's building. See <see cref="RealEstate"/>.</summary>
	public static RealEstate GetRealEstate()
	{
		if (TryGetAbiVersion() is null || !IsGuestUp)
		{
			return default;
		}

		uint[] words = _realEstateWords ??= new uint[15];
		byte[] occupant = _realEstateOccupant ??= new byte[128];
		occupant[0] = 0;
		uint known;
		try
		{
			known = RefiiHostGetRealEstate(words, (uint)words.Length,
				occupant, (uint)occupant.Length);
		}
		catch (EntryPointNotFoundException)
		{
			return default;
		}

		return DecodeRealEstate(known != 0u, words, occupant);
	}

	private static RealEstate DecodeRealEstate(bool known, uint[] words, byte[] occupant) =>
		new(
			known, words[0], words[1], words[2] != 0u, words[3] != 0u,
			(int)words[4], (int)words[5], (int)words[6], (int)words[7], (int)words[8],
			(int)words[9], (int)words[10], (int)words[11], (int)words[12], words[13],
			occupant[0] == 0 ? string.Empty : Utf8(occupant), words[14]);

	/// <summary>Reads the crime screen. See <see cref="CrimeScreen"/>.</summary>
	public static CrimeScreen GetCrimeScreen()
	{
		if (TryGetAbiVersion() is null || !IsGuestUp)
		{
			return default;
		}

		var charge = new byte[512];
		var service = new byte[512];
		try
		{
			if (RefiiHostGetCrimeScreen(
					out int fine, out uint flags, charge, (uint)charge.Length,
					service, (uint)service.Length) == 0)
			{
				return default;
			}

			return new CrimeScreen(
				true, fine, (flags & 1u) != 0u, (flags & 2u) != 0u,
				Utf8(charge), Utf8(service));
		}
		catch (EntryPointNotFoundException)
		{
			return default;
		}
	}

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

	/// <summary>Every live sale and shortage, in the guest's own order — sales first.</summary>
	public static List<Sale> GetSaleDetails()
	{
		var sales = new List<Sale>();
		if (TryGetAbiVersion() is null || !IsGuestUp)
		{
			return sales;
		}

		const int max = 32;
		const int stride = 5;
		uint[] words = new uint[max * stride];
		uint found;
		try
		{
			found = RefiiHostGetSales(words, (uint)words.Length);
		}
		catch (System.EntryPointNotFoundException)
		{
			return sales;
		}

		for (uint i = 0; i < found && i < max; ++i)
		{
			uint at = i * stride;
			sales.Add(new Sale(
				words[at], words[at + 1], words[at + 2], (int)words[at + 3],
				System.BitConverter.Int32BitsToSingle((int)words[at + 4])));
		}

		return sales;
	}

	public static List<(uint NameKey, bool IsShortage)> GetSales()
	{
		var sales = new List<(uint, bool)>();
		if (TryGetAbiVersion() is null || !IsGuestUp)
		{
			return sales;
		}

		const int max = 32;
		const int stride = 5;
		uint[] words = new uint[max * stride];
		uint found;
		try
		{
			found = RefiiHostGetSales(words, (uint)words.Length);
		}
		catch (System.DllNotFoundException)
		{
			return sales;
		}
		catch (System.EntryPointNotFoundException)
		{
			return sales;
		}

		for (uint i = 0; i < found && i < max; ++i)
		{
			float multiplier =
				System.BitConverter.Int32BitsToSingle((int)words[(i * stride) + 4]);
			sales.Add((words[i * stride], multiplier > 1f));
		}

		return sales;
	}

	public static List<(uint NameHash, uint Ordinal)> GetFastTravelRegions()
	{
		var regions = new List<(uint, uint)>();
		if (TryGetAbiVersion() is null || !IsGuestUp)
		{
			return regions;
		}

		const int max = 64;
		uint[] words = new uint[max * 2];
		uint found;
		try
		{
			found = RefiiHostGetFastTravelRegions(words, (uint)words.Length);
		}
		catch (System.DllNotFoundException)
		{
			return regions;
		}
		catch (System.EntryPointNotFoundException)
		{
			return regions;
		}

		for (uint i = 0; i < found && i < max; ++i)
		{
			regions.Add((words[i * 2], words[(i * 2) + 1]));
		}

		return regions;
	}

	/// <summary>One entry in the hero's quest log. `RecordId` is the quest DEFINITION's GDB key —
	/// the same currency the item lists use — and the flags are the guest's own state bytes.</summary>
	/// <summary>
	/// One quest as the world map's pages need it. Every number is a plain field on the quest
	/// object, named by the save serialiser `sub_825237C8`: `Rating` at +28 (the star strip's
	/// slide, written unclamped), `RewardRenown` +32, `RewardMoney` +36,
	/// `CurrentObjectiveParameter` +40 (the `%1` every task line substitutes) and
	/// `DaysRemaining` +44.
	///
	/// <paramref name="Primary"/> and <paramref name="Active"/> choose the banner the quest
	/// page opens with; <paramref name="TaskCount"/> is the length of the task vector at
	/// +104/+108, whose tags come across separately — see <see cref="GetQuestTasks"/>.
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
	/// One job's journey — distance and travel time, already worded by the guest's own
	/// providers. <paramref name="Record"/> says which quest the answer is FOR: the pump replies
	/// a tick after the ask, so a page that has moved on must not draw the previous row's numbers.
	/// An empty <paramref name="Travel"/> is a real answer for a job under an hour away.
	/// </summary>
	public readonly record struct QuestJourney(
		bool Known, uint Record, string Distance, string Travel, string Region, string Prompt,
		string Days)
	{
		public bool IsFor(uint record) => Known && Record == record && record != 0u;
	}

	/// <summary>
	/// Whether the trail is following a sale or a family member instead of the primary quest —
	/// the quest log's TrailOverrideInfo at +40. While it is, the world map shows the primary
	/// quest as merely active (`sub_829A3260`). See RefiiHostGetQuestTrailOverride.
	/// </summary>
	public static bool QuestTrailOverridden()
	{
		if (TryGetAbiVersion() is null || !IsGuestUp)
		{
			return false;
		}

		try
		{
			return RefiiHostGetQuestTrailOverride() != 0u;
		}
		catch (EntryPointNotFoundException)
		{
			return false;
		}
	}

	/// <summary>Names the quest whose journey the pump should answer for next.</summary>
	public static void SetQuestTravel(uint record)
	{
		if (TryGetAbiVersion() is null)
		{
			return;
		}

		try
		{
			RefiiHostSetQuestTravel(record);
		}
		catch (System.EntryPointNotFoundException)
		{
		}
	}

	/// <summary>Reads back the journey — see <see cref="QuestJourney"/>.</summary>
	public static QuestJourney GetQuestTravel()
	{
		if (TryGetAbiVersion() is null || !IsGuestUp)
		{
			return default;
		}

		var distance = new byte[64];
		var travel = new byte[64];
		var region = new byte[64];
		var prompt = new byte[64];
		var days = new byte[64];
		try
		{
			uint known = RefiiHostGetQuestTravel(
				out uint record, distance, (uint)distance.Length, travel, (uint)travel.Length,
				region, (uint)region.Length, prompt, (uint)prompt.Length, days, (uint)days.Length);
			return new QuestJourney(
				known != 0u, record, Utf8(distance), Utf8(travel), Utf8(region), Utf8(prompt),
			Utf8(days));
		}
		catch (System.EntryPointNotFoundException)
		{
			return default;
		}
	}

	/// <summary>
	/// One quest's task lines, as Babel TAGS in the guest's own order — the LAST is the current
	/// task and everything before it is completed. Position is what decides that; the
	/// `Succeeded` byte beside each tag is stored and never read by the page.
	/// </summary>
	public static List<string> GetQuestTasks(uint recordId)
	{
		var tasks = new List<string>();
		if (TryGetAbiVersion() is null || !IsGuestUp || recordId == 0u)
		{
			return tasks;
		}

		var packed = new byte[2048];
		try
		{
			if (RefiiHostGetQuestTasks(recordId, packed, (uint)packed.Length) == 0u)
			{
				return tasks;
			}
		}
		catch (System.EntryPointNotFoundException)
		{
			return tasks;
		}

		foreach (string tag in Utf8(packed).Split('\t'))
		{
			if (tag.Length != 0)
			{
				tasks.Add(tag);
			}
		}

		return tasks;
	}

	public static Furniture GetFurniture()
	{
		if (TryGetAbiVersion() is null || !IsGuestUp)
		{
			return default;
		}

		uint[] words = _furnitureWords ??= new uint[15];
		try
		{
			if (RefiiHostGetFurniture(words, (uint)words.Length) == 0u)
			{
				return default;
			}
		}
		catch (System.EntryPointNotFoundException)
		{
			return default;
		}

		int count = (int)System.Math.Min(words[5], 8u);
		var values = new int[count];
		for (int i = 0; i < count; ++i)
		{
			values[i] = unchecked((int)words[7 + i]);
		}

		return new Furniture(
			true, words[1] != 0u, unchecked((int)words[2]), unchecked((int)words[3]),
			unchecked((int)words[4]), values,
			System.BitConverter.Int32BitsToSingle(unchecked((int)words[6])));
	}

	/// <summary>
	/// One quest's task lines' completed flags, index-parallel with <see cref="GetQuestTasks"/>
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
	/// <summary>
	/// One shop row's ASKING PRICE — what the shop charges, which is not the item's worth.
	/// </summary>
	/// <param name="Record">The item's GDB record — what the ticket names, read where the price reads it.</param>
	public readonly record struct ShopPrice(bool Known, uint Ticket, int Price, uint Record)
	{
		public bool IsFor(uint ticket) => Known && Ticket == ticket && ticket != 0u;
	}

	/// <summary>Names the row whose price the pump should answer for next.</summary>
	public static void SetShopPrice(uint ticket, bool sell)
	{
		if (TryGetAbiVersion() is null)
		{
			return;
		}

		try
		{
			RefiiHostSetShopPrice(ticket, sell ? 1u : 0u);
		}
		catch (System.EntryPointNotFoundException)
		{
		}
	}

	/// <summary>Reads back the asking price — see <see cref="ShopPrice"/>.</summary>
	public static ShopPrice GetShopPrice()
	{
		if (TryGetAbiVersion() is null || !IsGuestUp)
		{
			return default;
		}

		try
		{
			uint known = RefiiHostGetShopPrice(out uint ticket, out int price, out uint record);
			return new ShopPrice(known != 0u, ticket, price, record);
		}
		catch (System.EntryPointNotFoundException)
		{
			return default;
		}
	}

	/// <summary>
	/// ONE family member's page, in the guest's own field order.
	///
	/// Ten of the eleven are already-formatted text the collector wrote into the record —
	/// `sub_829B04E0` sets them with `sub_82425DD0`, which takes formatted text rather than a
	/// tag — so they are shown as they arrive. <see cref="Region"/> is the exception and IS a
	/// Babel tag, because the page sets it with `sub_82425F40`.
	/// </summary>
	public readonly record struct FamilyDetails(
		bool Known, string Name, string Children, string Region, string Distance, string Travel,
		string Note, string DailyUpkeep, string TotalUpkeep, string Happiness,
		string HomeHappiness, string UpkeepHappiness, string Prompt);

	/// <summary>
	/// The page for the family member at <paramref name="index"/> — the row's own id, which is
	/// the ordinal the guest's page indexes by.
	/// </summary>
	public static FamilyDetails GetFamilyDetails(uint index)
	{
		if (TryGetAbiVersion() is null || !IsGuestUp)
		{
			return default;
		}

		const int fields = 12;
		const int stride = 192;
		byte[] block = new byte[fields * stride];
		uint found;
		try
		{
			found = RefiiHostGetFamilyDetails(index, block, stride, fields);
		}
		catch (System.DllNotFoundException)
		{
			return default;
		}
		catch (System.EntryPointNotFoundException)
		{
			return default;
		}

		if (found == 0u)
		{
			return default;
		}

		string Field(int at)
		{
			if (at >= found)
			{
				return string.Empty;
			}

			int start = at * stride;
			int end = System.Array.IndexOf(block, (byte)0, start, stride);
			int length = (end < 0 ? start + stride : end) - start;
			return length > 0 ? Encoding.UTF8.GetString(block, start, length) : string.Empty;
		}

		return new FamilyDetails(
			true, Field(0), Field(1), Field(2), Field(3), Field(4), Field(5), Field(6),
			Field(7), Field(8), Field(9), Field(10), Field(11));
	}

	/// <summary>
	/// The world map's family members, in the order the guest's own collector produced them.
	///
	/// Sampled by the pump while the world map is up (`sub_8246F020`, freed with
	/// `sub_826C9450`) rather than walked here — the read goes through an entity-UID map and a
	/// component-20 name fallback, and the guest already has the function for it.
	/// </summary>
	public static List<string> GetFamily()
	{
		var family = new List<string>();
		if (TryGetAbiVersion() is null || !IsGuestUp)
		{
			return family;
		}

		const int max = 32;
		const int stride = 64;
		byte[] names = new byte[max * stride];
		uint found;
		try
		{
			found = RefiiHostGetFamily(names, stride, max);
		}
		catch (System.DllNotFoundException)
		{
			return family;
		}
		catch (System.EntryPointNotFoundException)
		{
			return family;
		}

		for (uint i = 0; i < found && i < max; ++i)
		{
			int start = (int)i * stride;
			int end = System.Array.IndexOf(names, (byte)0, start, stride);
			int length = (end < 0 ? start + stride : end) - start;
			if (length > 0)
			{
				family.Add(Encoding.UTF8.GetString(names, start, length));
			}
		}

		return family;
	}

	/// <summary>
	/// One garment's dye state, by the guest's own test (<c>sub_826CAFA8</c>), and the item
	/// instance it was read off (<see cref="InventoryRecord.Item"/>).
	/// </summary>
	public readonly record struct DyeState(bool Slot1, bool Slot2, bool Worn, uint Item = 0);

	/// <summary>
	/// Which of the hero's garments are dyed, keyed by item record: for each record, the instance
	/// a dye press acts on — the worn one, else the first the inventory lists (the pump's
	/// `Inventory:dye` takes the worn target first, else `sub_824F1C90`'s find). The sampler
	/// reports per instance, worn first then the inventory in list order, so the first entry of
	/// a record is that one. Sampled on the guest's GUI tick, so it is current while a book is
	/// open; a record not listed has not been sampled.
	/// </summary>
	public static Dictionary<uint, DyeState> GetDyeStates()
	{
		var states = new Dictionary<uint, DyeState>();
		if (TryGetAbiVersion() is null || !IsGuestUp)
		{
			return states;
		}

		uint found;
		try
		{
			found = RefiiHostGetDyeStates(_dyeStateWords, (uint)_dyeStateWords.Length);
		}
		catch (System.EntryPointNotFoundException)
		{
			return states;
		}

		for (uint i = 0; i < found && (i * DyeStateWords) + 2 < _dyeStateWords.Length; ++i)
		{
			uint flags = _dyeStateWords[(i * DyeStateWords) + 2];
			states.TryAdd(_dyeStateWords[(i * DyeStateWords) + 1],
				new DyeState((flags & 1u) != 0, (flags & 2u) != 0, (flags & 4u) != 0,
					_dyeStateWords[i * DyeStateWords]));
		}

		return states;
	}

	/// <summary>
	/// The augment pairs socketed into one inventory record — (PrimaryType, SecondaryType) GDB
	/// record ids, secondary 0 when there is none — off the item's own instance record, which
	/// is what `sub_82469AE8` prints on the weapon page. Null when no record of that id carries
	/// one: the item was never seeded, and the definition's `InitialAugmentations` stand.
	/// </summary>
	public static (uint Primary, uint Secondary)[]? GetItemAugments(uint recordId)
	{
		if (TryGetAbiVersion() is null || !IsGuestUp || recordId == 0u)
		{
			return null;
		}

		const int max = 16;
		uint[] words = new uint[max * 2];
		uint found;
		try
		{
			found = RefiiHostGetItemAugments(recordId, words, (uint)words.Length);
		}
		catch (System.DllNotFoundException)
		{
			return null;
		}
		catch (System.EntryPointNotFoundException)
		{
			return null;
		}

		if (found == uint.MaxValue)
		{
			return null;
		}

		var pairs = new (uint, uint)[System.Math.Min(found, max)];
		for (int i = 0; i < pairs.Length; ++i)
		{
			pairs[i] = (words[i * 2], words[(i * 2) + 1]);
		}

		return pairs;
	}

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
	public static List<WornDye> GetEntityWornDyes(uint entity)
	{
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

	/// <summary>The shop's front page as its writer computes it — see <c>ShopFront</c> in hero_derived.h.</summary>
	public readonly record struct ShopFront(
		bool Known, bool Trader, bool Crier, bool HasKeeperName, bool Owner, bool SaleKnown,
		float Stars, float Wealth, float OwnerDiscount, float Love, float Hate, float Fear,
		float Special, float SaleFactor, int SaleDays,
		string NameKey, string AnecdoteKey, string KeeperName, string TitleKey);

	public static ShopFront GetShopFront()
	{
		if (TryGetAbiVersion() is null || !IsGuestUp)
		{
			return default;
		}

		uint[] w = _shopFrontWords ??= new uint[11];
		byte[] text = _shopFrontText ??= new byte[512];
		System.Array.Clear(text);
		try
		{
			if (RefiiHostGetShopFront(w, (uint)w.Length, text, (uint)text.Length) == 0u)
			{
				return default;
			}
		}
		catch (System.EntryPointNotFoundException)
		{
			return default;
		}

		var pieces = new string[4];
		int at = 0;
		for (int i = 0; i < 4; ++i)
		{
			int end = System.Array.IndexOf(text, (byte)0, at);
			if (end < 0)
			{
				end = text.Length;
			}

			pieces[i] = Encoding.UTF8.GetString(text, at, end - at);
			at = System.Math.Min(end + 1, text.Length);
		}

		static float F(uint bits) => System.BitConverter.Int32BitsToSingle(unchecked((int)bits));
		uint flags = w[1];
		return new ShopFront(
			true, (flags & 1u) != 0u, (flags & 2u) != 0u, (flags & 4u) != 0u, (flags & 8u) != 0u,
			(flags & 16u) != 0u, F(w[2]), F(w[3]), F(w[4]), F(w[5]), F(w[6]), F(w[7]), F(w[8]),
			F(w[9]), unchecked((int)w[10]), pieces[0], pieces[1], pieces[2], pieces[3]);
	}

}
