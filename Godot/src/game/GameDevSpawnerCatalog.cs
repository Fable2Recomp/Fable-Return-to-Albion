using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using Refii.Core;
using Refii.Equipment;
using Refii.Gdb;

namespace Refii.Game;

/// <summary>One selectable creature or inventory item record discovered from mounted GDB views.</summary>
public sealed record SpawnerCatalogEntry(
	uint RecordHash,
	string SpawnKey,
	string AuthoredName,
	string Label,
	string Category,
	string Subcategory,
	string MetaBadge,
	string SearchText,
	bool IsAbstractOrPlaceholder);

/// <summary>A subcategory bucket containing sorted catalog entries.</summary>
public sealed record SpawnerCatalogGroup(
	string Category,
	string Subcategory,
	IReadOnlyList<SpawnerCatalogEntry> Entries);

/// <summary>Filtered and grouped spawner view used by the Dev-Menu browser UI.</summary>
public sealed record SpawnerFilterResult(
	IReadOnlyList<(string Name, int Count)> Categories,
	IReadOnlyList<(string Name, int Count)> Subcategories,
	IReadOnlyList<SpawnerCatalogGroup> Groups,
	int TotalMatches);

/// <summary>
/// Pure, headless-testable builder that indexes every creature and inventory item across mounted
/// Fable 2 and Fable 3 GDB views into a 2-level <c>Category → Subcategory</c> catalog.
/// Reuses <see cref="Engine_ItemDetails"/>, <see cref="Engine_WeaponKinds"/>,
/// <see cref="Engine_ItemLabels"/>, and <see cref="Engine_RecordNameCatalog"/> so classification
/// and localization logic remain DRY across engine tools and the Dev Menu.
/// </summary>
public static class GameDevSpawnerCatalog
{
	private const int WalkDepth = 32;

	private static readonly uint CreatureComponentHash = Engine_GameHash.Fnv1("CreatureComponent");
	private static readonly uint CreatureBaseTypeHash = Engine_GameHash.Fnv1("CreatureBaseType");
	private static readonly uint SoundEventPrefixHash = Engine_GameHash.Fnv1("SoundEventPrefix");
	private static readonly uint CombatBalanceHash = Engine_GameHash.Fnv1("CombatBalanceDataTableName");
	private static readonly uint IsEliteHash = Engine_GameHash.Fnv1("IsElite");
	private static readonly uint MorphCompHash = Engine_GameHash.Fnv1("GraphicAppearanceMorphComponent");
	private static readonly uint AnimMeshCompHash = Engine_GameHash.Fnv1("GraphicAppearanceAnimatedMeshComponent");

	private static readonly HashSet<uint> AbstractCreatureBaseHashes = new()
	{
		Engine_RecordNameCatalog.CreaturesAndNpcsBaseHash,
		0xDA0554ABu, // Human & Villager Creatures Base
		0x73495263u, // Villagers, Guards & Bandits Base
		0x1FC8A6E5u, // Monsters & Enemy Creatures Base
		0xFD08ADECu, // Hobbes Base
		0x4A0AD8BEu, // Hollow Men Base
		0x4659E7C4u, // Balverines Base
		0x5AAACE13u, // Banshees Base
		0x08A1AB45u, // Trolls & Companions Base
		0x2BBA9A4Au, // Trolls Base
		0x65D9C904u, // Companion Dogs Base
		0xE619E6F7u, // Lucien's Soldiers & Spire Guards Base
		0x433FE28Cu, // Commandants & Necromancers Base
		0xF8B3B2F7u, // Ambient Wildlife Base
		0x0EA98958u, // Fauna Base
		0xFD53DE2Cu, // Hero & Henchman Templates Base
	};

	private static readonly string[] CategoryOrder =
	{
		// Creatures
		"Enemies",
		"Guards & Soldiers",
		"Villagers & NPCs",
		"Story & Hero NPCs",
		"Dogs & Animals",
		// Items
		"Weapons",
		"Clothing & Appearance",
		"Potions & Consumables",
		"Dyes",
		"Augments",
		"Gifts & Gems",
		"Books & Notes",
		"Furniture & Trophies",
		"Quest, Keys & Misc",
	};

	private static readonly string[] SubcategoryOrder =
	{
		// Enemies
		"Balverines",
		"Bandits & Renegades",
		"Hobbes",
		"Hollow Men",
		"Wolves",
		"Beetles",
		"Highwaymen & Dervishes",
		"Trolls",
		"Banshees",
		"Lucien's Forces",
		"Logan's Soldiers",
		"Spire Shards",
		"Sentinels",
		"Night Crawlers & Minions",
		"Cultists",
		"Shadow & Other Enemies",
		// Guards / Villagers / Story / Animals
		"Town Guards & Sheriffs",
		"Shopkeepers & Vendors",
		"Townsfolk & Workers",
		"Children",
		"Other Villagers",
		"Heroes & Companions",
		"Story Characters",
		"Dogs",
		"Chickens & Hares",
		"Other Wildlife",
		// Weapons
		"Swords",
		"Cutlasses",
		"Katanas",
		"Cleavers",
		"Axes",
		"Maces",
		"Hammers",
		"Hammers & Heavy",
		"Greatswords / 2H",
		"Pistols",
		"Rifles",
		"Rifles & Crossbows",
		"Crossbows",
		"Bows",
		"Spell Gauntlets",
		"Staves",
		"Special",
		"Other Weapons",
		// Clothing & Appearance
		"Outfits & Suits",
		"Hats",
		"Coats & Tops",
		"Shirts",
		"Gloves",
		"Trousers & Skirts",
		"Boots",
		"Accessories",
		"Hair",
		"Beards & Moustaches",
		"Tattoos",
		"Makeup",
		// Consumables / Misc
		"Health & Combat Potions",
		"XP Potions",
		"Morph & Stat Potions",
		"Food",
		"Alcohol & Drinks",
		"Dyes",
		"Augments",
		"Gems & Jewellery",
		"Toys & Dolls",
		"Flowers, Perfume & Sweets",
		"Other Gifts",
		"Expression & Dog Books",
		"Lore & Story Books",
		"Letters & Notes",
		"Beds",
		"Tables & Desks",
		"Chairs",
		"Cupboards & Dressers",
		"Rugs & Wall Decor",
		"Trophies",
		"Other Furniture",
		"Keys",
		"Quest Items",
		"Hero Titles",
		"Trade Goods",
		"Archaeology & Misc",
	};

	public static string FormatHexHash(uint hash) =>
		$"0x{hash.ToString("X8", CultureInfo.InvariantCulture)}";

	/// <summary>
	/// Builds a recordHash → authored-name map across all views, skipping Fable 2's synthetic
	/// <c>RefiiCarry_*</c> carry aliases injected into <c>globals.gdb.tu</c>.
	/// </summary>
	public static Dictionary<uint, string> BuildAuthoredNameMap(GdbMulti multi)
	{
		var names = new Dictionary<uint, string>();
		if (multi is null)
		{
			return names;
		}

		foreach (GdbView view in multi.Views)
		{
			foreach ((uint alias, uint target) in view.AliasPairs())
			{
				if (view.Names.TryGetValue(alias, out string? name) &&
					IsUsableAuthoredName(name))
				{
					names.TryAdd(target, name!);
				}
			}

			foreach (KeyValuePair<uint, string> kv in view.RecordNames)
			{
				if (IsUsableAuthoredName(kv.Value))
				{
					names.TryAdd(kv.Key, kv.Value);
				}
			}
		}

		return names;
	}

	private static bool IsUsableAuthoredName(string? name) =>
		!string.IsNullOrWhiteSpace(name) &&
		!name.StartsWith("RefiiCarry_", StringComparison.Ordinal);

	/// <summary>
	/// Builds the categorized item catalog from mounted GDB views, accounting for the Fable 2 vs
	/// Fable 3 <c>InventoryItemComponent.Category</c> enum shift and localization tags.
	/// </summary>
	public static List<SpawnerCatalogEntry> BuildItemCatalog(
		GdbMulti multi,
		bool isFable3,
		Func<uint, string?>? localizeText = null)
	{
		if (multi is null || multi.RecordCount == 0)
		{
			return new List<SpawnerCatalogEntry>();
		}

		Func<uint, string?> resolveText = localizeText ?? DefaultLocalizeText;
		Dictionary<uint, string> authoredNames = BuildAuthoredNameMap(multi);
		List<ItemDetail> details = Engine_ItemDetails.Build(multi);
		var raw = new List<SpawnerCatalogEntry>(details.Count);

		foreach (ItemDetail detail in details)
		{
			if (detail.IsMoney || !detail.HasInventoryItem)
			{
				continue;
			}

			uint hash = detail.DefinitionHash != 0 ? detail.DefinitionHash : detail.RecordHash;
			string authored = ResolveAuthoredName(authoredNames, hash, detail.RecordHash);
			string spawnKey = authored.Length > 0 ? authored : FormatHexHash(hash);

			string? localized = detail.NameTag != 0 ? resolveText(detail.NameTag) : null;
			bool localizedValid = !string.IsNullOrWhiteSpace(localized) &&
				!Engine_RecordNameCatalog.IsGenericPlaceholderName(localized);

			bool isAbstract = !localizedValid &&
				(string.Equals(detail.NameTagName, Engine_WeaponKinds.PlaceholderTag, StringComparison.OrdinalIgnoreCase) ||
				 detail.Unnamed ||
				 hash == Engine_RecordNameCatalog.InventoryItemBaseHash ||
				 detail.RecordHash == Engine_RecordNameCatalog.InventoryItemBaseHash);

			string label = BuildItemLabel(detail, localized, localizedValid, authored, hash);
			(string category, string subcategory) = ClassifyItemDetail(detail, authored, label, isFable3);
			string badge = detail.Rating is >= 1 and <= 5 ? new string('★', detail.Rating) : string.Empty;

			raw.Add(CreateEntry(hash, spawnKey, authored, label, category, subcategory, badge, isAbstract));
		}

		return FinalizeEntries(raw);
	}

	/// <summary>
	/// Builds the categorized creature/NPC catalog across all unique records in <paramref name="multi"/>
	/// that inherit <c>CreatureComponent</c>.
	/// </summary>
	public static List<SpawnerCatalogEntry> BuildCreatureCatalog(GdbMulti multi)
	{
		if (multi is null || multi.RecordCount == 0)
		{
			return new List<SpawnerCatalogEntry>();
		}

		Dictionary<uint, string> authoredNames = BuildAuthoredNameMap(multi);
		var seen = new HashSet<uint>();
		var raw = new List<SpawnerCatalogEntry>();

		foreach (GdbView view in multi.Views)
		{
			for (int index = 0; index < view.RecordCount; index++)
			{
				uint hash = view.RecordHash(index);
				if (!seen.Add(hash))
				{
					continue;
				}

				if (!multi.TryLookup(hash, out GdbCursor cursor) ||
					!multi.TryFindInherited(cursor, CreatureComponentHash, (int)GdbFieldType.Reference, out _, out uint compHash, out _) ||
					!IsValidRef(compHash) ||
					!multi.TryLookup(compHash, out GdbCursor creatureComp))
				{
					continue;
				}

				string authored = authoredNames.TryGetValue(hash, out string? n) ? n : string.Empty;
				string spawnKey = authored.Length > 0 ? authored : FormatHexHash(hash);

				int baseType = ReadInheritedInt(multi, creatureComp, CreatureBaseTypeHash, -1);
				string soundPrefix = ReadInheritedNameString(multi, creatureComp, SoundEventPrefixHash);
				string balanceTable = ReadInheritedNameString(multi, creatureComp, CombatBalanceHash);
				bool isElite = ReadInheritedBool(multi, creatureComp, IsEliteHash);
				bool hasAppearance = HasVisualAppearance(multi, cursor);
				string nearestAncestor = FindNearestAuthoredAncestor(multi, cursor, authoredNames);

				bool isAbstract = !hasAppearance ||
					(authored.Length == 0 && AbstractCreatureBaseHashes.Contains(hash));

				(string category, string subcategory) = ClassifyCreatureRecord(
					baseType, authored, nearestAncestor, soundPrefix);

				string label = BuildCreatureLabel(
					authored, soundPrefix, nearestAncestor, balanceTable, subcategory, isElite, hash);
				string badge = isElite ? "Elite" : string.Empty;

				raw.Add(CreateEntry(hash, spawnKey, authored, label, category, subcategory, badge, isAbstract));
			}
		}

		return FinalizeEntries(raw);
	}

	/// <summary>Filters entries by category, subcategory, multi-word search query, and abstract toggle.</summary>
	public static SpawnerFilterResult FilterAndGroup(
		IReadOnlyList<SpawnerCatalogEntry> allEntries,
		string categoryFilter,
		string subcategoryFilter,
		string searchQuery,
		bool includeAbstract)
	{
		if (allEntries is null || allEntries.Count == 0)
		{
			return new SpawnerFilterResult(
				Array.Empty<(string, int)>(),
				Array.Empty<(string, int)>(),
				Array.Empty<SpawnerCatalogGroup>(),
				0);
		}

		string[] tokens = SplitSearchTokens(searchQuery);
		bool hasSearch = tokens.Length > 0;
		bool filterCat = !string.IsNullOrEmpty(categoryFilter) &&
			!string.Equals(categoryFilter, "All", StringComparison.Ordinal);
		bool filterSub = !string.IsNullOrEmpty(subcategoryFilter) &&
			!string.Equals(subcategoryFilter, "All", StringComparison.Ordinal);

		var catCounts = new Dictionary<string, int>(StringComparer.Ordinal);
		var subCounts = new Dictionary<string, int>(StringComparer.Ordinal);
		var grouped = new Dictionary<(string Category, string Subcategory), List<SpawnerCatalogEntry>>();
		int visibleBeforeFilter = 0;
		int matchesForActiveCat = 0;
		int totalMatches = 0;

		foreach (SpawnerCatalogEntry entry in allEntries)
		{
			if (!includeAbstract && entry.IsAbstractOrPlaceholder)
			{
				continue;
			}

			catCounts.TryAdd(entry.Category, 0);

			if (hasSearch && !MatchesAllTokens(entry.SearchText, tokens))
			{
				continue;
			}

			visibleBeforeFilter++;
			catCounts[entry.Category] = catCounts[entry.Category] + 1;

			if (!filterCat || string.Equals(entry.Category, categoryFilter, StringComparison.Ordinal))
			{
				matchesForActiveCat++;
				subCounts[entry.Subcategory] = subCounts.TryGetValue(entry.Subcategory, out int sc) ? sc + 1 : 1;
			}

			// Search scans across all categories/groups when a search term is active unless the user
			// explicitly picked a specific category or subcategory? Keep explicit filters respected
			// while Category counts always show where search hits live across all categories!
			if (filterCat && !string.Equals(entry.Category, categoryFilter, StringComparison.Ordinal))
			{
				continue;
			}

			if (filterSub && !string.Equals(entry.Subcategory, subcategoryFilter, StringComparison.Ordinal))
			{
				continue;
			}

			var key = (entry.Category, entry.Subcategory);
			if (!grouped.TryGetValue(key, out List<SpawnerCatalogEntry>? bucket))
			{
				bucket = new List<SpawnerCatalogEntry>();
				grouped[key] = bucket;
			}

			bucket.Add(entry);
			totalMatches++;
		}

		var categories = new List<(string Name, int Count)>(1 + catCounts.Count)
		{
			("All", visibleBeforeFilter),
		};
		foreach (string cat in SortKeys(catCounts.Keys, CategoryOrder))
		{
			categories.Add((cat, catCounts[cat]));
		}

		var subcategories = new List<(string Name, int Count)>(1 + subCounts.Count)
		{
			("All", matchesForActiveCat),
		};
		foreach (string sub in SortKeys(subCounts.Keys, SubcategoryOrder))
		{
			subcategories.Add((sub, subCounts[sub]));
		}

		var orderedGroups = new List<SpawnerCatalogGroup>(grouped.Count);
		var keys = grouped.Keys.ToList();
		keys.Sort((a, b) =>
		{
			int catCmp = CompareOrdered(a.Category, b.Category, CategoryOrder);
			return catCmp != 0 ? catCmp : CompareOrdered(a.Subcategory, b.Subcategory, SubcategoryOrder);
		});

		foreach ((string Category, string Subcategory) key in keys)
		{
			orderedGroups.Add(new SpawnerCatalogGroup(key.Category, key.Subcategory, grouped[key]));
		}

		return new SpawnerFilterResult(categories, subcategories, orderedGroups, totalMatches);
	}

	private static string? DefaultLocalizeText(uint tag) =>
		tag != 0 && Engine_BnkTextBankLoader.TryLookup(tag, out string text) && text.Length > 0
			? text
			: null;

	private static string ResolveAuthoredName(Dictionary<uint, string> authoredNames, uint primaryHash, uint secondaryHash)
	{
		if (authoredNames.TryGetValue(primaryHash, out string? name))
		{
			return name;
		}

		return secondaryHash != primaryHash && authoredNames.TryGetValue(secondaryHash, out string? alt)
			? alt
			: string.Empty;
	}

	private static string BuildItemLabel(
		ItemDetail detail,
		string? localized,
		bool localizedValid,
		string authored,
		uint hash)
	{
		if (localizedValid)
		{
			return localized!.Trim();
		}

		if (!string.IsNullOrEmpty(detail.NameTagName) &&
			!Engine_RecordNameCatalog.IsGenericPlaceholderName(detail.NameTagName))
		{
			string pretty = Engine_ItemLabels.Prettify(detail.NameTagName);
			if (!Engine_RecordNameCatalog.IsGenericPlaceholderName(pretty))
			{
				return pretty;
			}
		}

		if (!string.IsNullOrEmpty(authored))
		{
			return PrettifyIdentifier(authored, "ObjectInventory", "Object");
		}

		if (!string.IsNullOrEmpty(detail.ModelPath))
		{
			string stem = Path.GetFileNameWithoutExtension(Engine_ItemNames.LeafOf(detail.ModelPath));
			if (!string.IsNullOrEmpty(stem))
			{
				return PrettifyIdentifier(stem);
			}
		}

		return $"Item {FormatHexHash(hash)}";
	}

	private static (string Category, string Subcategory) ClassifyItemDetail(
		ItemDetail detail,
		string authored,
		string label,
		bool isFable3)
	{
		string combined = string.Concat(detail.NameTagName, " ", authored, " ", label, " ", detail.ModelPath)
			.ToUpperInvariant();

		if (detail.WeaponComponent != 0 || detail.Category == Engine_ItemCategories.Weapon || (isFable3 && detail.Category == 22))
		{
			return ("Weapons", ClassifyWeaponSubcategory(detail, combined, isFable3));
		}

		if (isFable3)
		{
			return detail.Category switch
			{
				2 => ("Quest, Keys & Misc", "Archaeology & Misc"),
				3 => ("Gifts & Gems", ClassifyGiftSubcategory(combined)),
				4 => ("Furniture & Trophies", "Trophies"),
				5 => ("Potions & Consumables", ClassifyFoodDrinkSubcategory(combined)),
				6 => ("Potions & Consumables", ClassifyPotionSubcategory(combined)),
				7 => ("Potions & Consumables", "Morph & Stat Potions"),
				9 => ("Dyes", "Dyes"),
				10 => ("Clothing & Appearance", "Hair"),
				11 or 12 => ("Clothing & Appearance", "Beards & Moustaches"),
				13 or 14 => ("Clothing & Appearance", "Tattoos"),
				15 => ("Clothing & Appearance", "Makeup"),
				16 => ("Quest, Keys & Misc", "Hero Titles"),
				17 => ("Furniture & Trophies", ClassifyFurnitureSubcategory(combined)),
				18 => ("Books & Notes", ClassifyBookSubcategory(combined)),
				19 => ("Clothing & Appearance", "Hats"),
				21 => ("Clothing & Appearance", "Coats & Tops"),
				22 => ("Weapons", "Spell Gauntlets"),
				23 => ("Clothing & Appearance", "Gloves"),
				24 => ("Clothing & Appearance", "Trousers & Skirts"),
				25 => ("Clothing & Appearance", "Boots"),
				26 => ("Clothing & Appearance", "Accessories"),
				28 => ("Clothing & Appearance", "Outfits & Suits"),
				29 => ("Quest, Keys & Misc", ClassifyQuestOrKeySubcategory(combined)),
				30 => ("Quest, Keys & Misc", "Trade Goods"),
				31 => ("Furniture & Trophies", "Rugs & Wall Decor"),
				_ => ClassifyMiscItemFallback(combined),
			};
		}

		return detail.Category switch
		{
			Engine_ItemCategories.Archaeology => ("Quest, Keys & Misc", "Archaeology & Misc"),
			Engine_ItemCategories.Gift => ("Gifts & Gems", ClassifyGiftSubcategory(combined)),
			Engine_ItemCategories.Trophy => ("Furniture & Trophies", "Trophies"),
			Engine_ItemCategories.Alcohol => ("Potions & Consumables", ClassifyFoodDrinkSubcategory(combined)),
			Engine_ItemCategories.Potion => ("Potions & Consumables", ClassifyPotionSubcategory(combined)),
			Engine_ItemCategories.Augment => ("Augments", "Augments"),
			Engine_ItemCategories.Dye => ("Dyes", "Dyes"),
			Engine_ItemCategories.Hair => ("Clothing & Appearance", "Hair"),
			Engine_ItemCategories.Beard or Engine_ItemCategories.Moustache => ("Clothing & Appearance", "Beards & Moustaches"),
			Engine_ItemCategories.Tattoo => ("Clothing & Appearance", "Tattoos"),
			Engine_ItemCategories.Makeup => ("Clothing & Appearance", "Makeup"),
			Engine_ItemCategories.HeroTitle => ("Quest, Keys & Misc", "Hero Titles"),
			Engine_ItemCategories.Furniture => ("Furniture & Trophies", ClassifyFurnitureSubcategory(combined)),
			Engine_ItemCategories.Quest => ClassifyFable2QuestOrBook(combined),
			Engine_ItemCategories.Hat => ("Clothing & Appearance", "Hats"),
			Engine_ItemCategories.Coat => ("Clothing & Appearance", "Coats & Tops"),
			Engine_ItemCategories.Shirt => ("Clothing & Appearance", "Shirts"),
			Engine_ItemCategories.Gloves => ("Clothing & Appearance", "Gloves"),
			Engine_ItemCategories.Trousers => ("Clothing & Appearance", "Trousers & Skirts"),
			Engine_ItemCategories.Boots => ("Clothing & Appearance", "Boots"),
			Engine_ItemCategories.Accessory => ("Clothing & Appearance", "Accessories"),
			Engine_ItemCategories.Outfit => ("Clothing & Appearance", "Outfits & Suits"),
			Engine_ItemCategories.MiscProp => ("Quest, Keys & Misc", ClassifyQuestOrKeySubcategory(combined)),
			_ => ClassifyMiscItemFallback(combined),
		};
	}

	private static string ClassifyWeaponSubcategory(ItemDetail detail, string combined, bool isFable3)
	{
		if ((isFable3 && detail.Category == 22) || combined.Contains("GAUNTLET", StringComparison.Ordinal))
		{
			return "Spell Gauntlets";
		}

		string family = Engine_WeaponKinds.FamilyOf(detail);
		if (!string.IsNullOrEmpty(family) &&
			!string.Equals(family, Engine_WeaponKinds.Fallback, StringComparison.Ordinal) &&
			!string.Equals(family, Engine_WeaponKinds.Unnamed, StringComparison.Ordinal))
		{
			return family;
		}

		if (combined.Contains("BLUNDERBUSS", StringComparison.Ordinal))
		{
			return "Rifles";
		}
		if (combined.Contains("REVOLVER", StringComparison.Ordinal) || combined.Contains("SHOOTER", StringComparison.Ordinal))
		{
			return "Pistols";
		}

		return detail.WeaponType switch
		{
			2 => "Swords",
			3 => "Hammers & Heavy",
			4 => "Greatswords / 2H",
			6 => "Rifles & Crossbows",
			7 => "Pistols",
			_ => "Other Weapons",
		};
	}

	private static (string Category, string Subcategory) ClassifyFable2QuestOrBook(string combined)
	{
		if (ContainsAny(combined, "BOOK", "DIARY", "JOURNAL", "LETTER", "NOTE", "EXPRESSION", "TRICK", "GUIDE"))
		{
			return ("Books & Notes", ClassifyBookSubcategory(combined));
		}

		return ("Quest, Keys & Misc", ClassifyQuestOrKeySubcategory(combined));
	}

	private static string ClassifyGiftSubcategory(string combined)
	{
		if (ContainsAny(combined, "RING", "RUBY", "DIAMOND", "EMERALD", "JET", "GEM", "NECKLACE", "EARRING", "BRACELET"))
		{
			return "Gems & Jewellery";
		}
		if (ContainsAny(combined, "TOY", "DOLL", "TEDDY"))
		{
			return "Toys & Dolls";
		}
		if (ContainsAny(combined, "PERFUME", "FLOWER", "ROSE", "CHOCOLATE", "SWEET"))
		{
			return "Flowers, Perfume & Sweets";
		}

		return "Other Gifts";
	}

	private static string ClassifyFoodDrinkSubcategory(string combined) =>
		ContainsAny(combined, "BEER", "WINE", "ALE", "GIN", "RUM", "WHISKY", "CIDER", "SPIRIT", "ALCOHOL", "DRINK")
			? "Alcohol & Drinks"
			: "Food";

	private static string ClassifyPotionSubcategory(string combined)
	{
		if (ContainsAny(combined, "EXPERIENCE", "_XP", "SKILL", "STRENGTH", "WILL", "GENERAL"))
		{
			return "XP Potions";
		}
		if (ContainsAny(combined, "FAT", "MUSCLE", "SCAR", "HEIGHT", "WEIGHT", "YOUTH", "ATTRACTIVE", "SEX", "DOG_BREED", "MORPH"))
		{
			return "Morph & Stat Potions";
		}

		return "Health & Combat Potions";
	}

	private static string ClassifyFurnitureSubcategory(string combined)
	{
		if (combined.Contains("BED", StringComparison.Ordinal)) return "Beds";
		if (ContainsAny(combined, "TABLE", "DESK")) return "Tables & Desks";
		if (ContainsAny(combined, "CHAIR", "BENCH", "SOFA", "STOOL")) return "Chairs";
		if (ContainsAny(combined, "CUPBOARD", "DRESSER", "CLOSET", "BOOKCASE", "DRAWER", "CHEST")) return "Cupboards & Dressers";
		if (ContainsAny(combined, "RUG", "PICTURE", "PAINTING", "TAPESTRY", "BANNER")) return "Rugs & Wall Decor";
		return "Other Furniture";
	}

	private static string ClassifyBookSubcategory(string combined)
	{
		if (ContainsAny(combined, "EXPRESSION", "DOG", "TRICK", "COMBAT_BOOK", "GUIDE"))
		{
			return "Expression & Dog Books";
		}
		if (ContainsAny(combined, "LETTER", "NOTE", "WARRANT", "CONTRACT", "PERMIT", "CLUE"))
		{
			return "Letters & Notes";
		}

		return "Lore & Story Books";
	}

	private static string ClassifyQuestOrKeySubcategory(string combined) =>
		ContainsAny(combined, "_KEY", "SILVERKEY", "GOLDKEY", "KEY_") ? "Keys" : "Quest Items";

	private static (string Category, string Subcategory) ClassifyMiscItemFallback(string combined)
	{
		if (combined.Contains("DYE", StringComparison.Ordinal)) return ("Dyes", "Dyes");
		if (combined.Contains("AUGMENT", StringComparison.Ordinal)) return ("Augments", "Augments");
		if (combined.Contains("POTION", StringComparison.Ordinal)) return ("Potions & Consumables", ClassifyPotionSubcategory(combined));
		if (ContainsAny(combined, "KEY", "WARRANT", "SEAL")) return ("Quest, Keys & Misc", ClassifyQuestOrKeySubcategory(combined));
		if (ContainsAny(combined, "SUIT", "COAT", "HAT", "BOOTS", "GLOVES", "TROUSERS", "SHIRT")) return ("Clothing & Appearance", "Outfits & Suits");
		if (ContainsAny(combined, "RUG", "CUPBOARD", "BED", "CHAIR", "TABLE")) return ("Furniture & Trophies", ClassifyFurnitureSubcategory(combined));
		return ("Quest, Keys & Misc", "Quest Items");
	}

	private static (string Category, string Subcategory) ClassifyCreatureRecord(
		int baseType,
		string authored,
		string nearestAncestor,
		string soundPrefix)
	{
		string context = string.Concat(authored, " ", nearestAncestor, " ", soundPrefix).ToUpperInvariant();

		return baseType switch
		{
			2 => ("Enemies", "Hobbes"),
			5 or 6 => ("Enemies", "Lucien's Forces"),
			7 or 26 => ("Enemies", "Bandits & Renegades"),
			9 => ("Enemies", "Trolls"),
			10 => ("Enemies", "Balverines"),
			11 => ("Enemies", "Beetles"),
			12 => ("Enemies", "Highwaymen & Dervishes"),
			13 => ("Enemies", "Banshees"),
			14 => ("Enemies", "Hollow Men"),
			15 => ("Enemies", "Spire Shards"),
			18 or 19 => ("Enemies", "Shadow & Other Enemies"),
			20 => ("Enemies", "Sentinels"),
			21 or 25 => ("Enemies", "Night Crawlers & Minions"),
			23 => ("Enemies", "Cultists"),
			24 => ("Enemies", "Wolves"),
			27 => ("Enemies", "Logan's Soldiers"),
			4 => ("Guards & Soldiers", "Town Guards & Sheriffs"),
			3 => ClassifyHumanOrBanditByContext(context),
			1 => ("Story & Hero NPCs", "Heroes & Companions"),
			0 => ("Story & Hero NPCs", "Story Characters"),
			8 => ("Dogs & Animals", "Dogs"),
			16 or 17 => ("Dogs & Animals", "Chickens & Hares"),
			_ => ClassifyCreatureByKeywords(context),
		};
	}

	private static (string Category, string Subcategory) ClassifyHumanOrBanditByContext(string upperContext)
	{
		if (ContainsAny(upperContext, "BANDIT", "THUG", "HIGHWAYMAN", "RENEGADE", "ASSASSIN", "COMBATANT"))
		{
			return ("Enemies", "Bandits & Renegades");
		}
		if (ContainsAny(upperContext, "GUARD", "SHERIFF", "SOLDIER"))
		{
			return ("Guards & Soldiers", "Town Guards & Sheriffs");
		}
		if (ContainsAny(upperContext, "SHOPKEEPER", "VENDOR", "ALCHEMIST", "BLACKSMITH", "BARMAN", "BARMAID",
				"TAILOR", "STYLIST", "TATTOOIST", "TRADER", "GAMESMASTER", "INNKEEPER", "PAWNBROKER"))
		{
			return ("Villagers & NPCs", "Shopkeepers & Vendors");
		}
		if (upperContext.Contains("CHILD", StringComparison.Ordinal))
		{
			return ("Villagers & NPCs", "Children");
		}
		if (ContainsAny(upperContext, "FARMER", "GYPSY", "MONK", "NOBLE", "HOUSEWIFE", "HOUSEHUSBAND",
				"BEGGAR", "BARD", "BARFLY", "WHORE", "SLAVE", "STONECUTTER", "TOWNSFOLK", "GENERIC", "TOWNCRIER"))
		{
			return ("Villagers & NPCs", "Townsfolk & Workers");
		}

		return ("Villagers & NPCs", "Other Villagers");
	}

	private static (string Category, string Subcategory) ClassifyCreatureByKeywords(string upperContext)
	{
		if (upperContext.Contains("DOG", StringComparison.Ordinal)) return ("Dogs & Animals", "Dogs");
		if (ContainsAny(upperContext, "CHICKEN", "HARE", "RABBIT")) return ("Dogs & Animals", "Chickens & Hares");
		if (ContainsAny(upperContext, "GULL", "CROW", "RAT", "FAUNA", "BUTTERFLY")) return ("Dogs & Animals", "Other Wildlife");
		if (ContainsAny(upperContext, "BALVERINE", "HOBBE", "HOLLOWMAN", "BANDIT", "WOLF", "TROLL", "BANSHEE",
				"BEETLE", "SENTINEL", "CRAWLER", "CULTIST", "SHADOW", "SHARD", "MINION", "DERVISH"))
		{
			return ("Enemies", "Shadow & Other Enemies");
		}

		return ("Villagers & NPCs", "Other Villagers");
	}

	private static string BuildCreatureLabel(
		string authored,
		string soundPrefix,
		string nearestAncestor,
		string balanceTable,
		string subcategory,
		bool isElite,
		uint hash)
	{
		string label;
		if (authored.Length > 0)
		{
			label = PrettifyIdentifier(authored, "Creature");
		}
		else
		{
			string soundLabel = PrettifySoundPrefix(soundPrefix);
			string ancLabel = nearestAncestor.Length > 0 ? PrettifyIdentifier(nearestAncestor, "Creature") : string.Empty;
			bool soundGeneric = IsGenericCreatureSoundLabel(soundLabel);
			bool ancGeneric = IsGenericBaseIdentifier(nearestAncestor);

			if (soundLabel.Length > 0 && !soundGeneric && (ancLabel.Length == 0 || ancGeneric))
			{
				label = soundLabel;
			}
			else if (ancLabel.Length > 0 && !ancGeneric)
			{
				label = ancLabel;
			}
			else if (soundLabel.Length > 0)
			{
				label = soundLabel;
			}
			else
			{
				string balanceLabel = PrettifyIdentifier(balanceTable, "CombatBalanceParams");
				label = balanceLabel.Length > 0 ? balanceLabel : $"{subcategory} {FormatHexHash(hash)}";
			}
		}

		if (isElite && !label.Contains("Elite", StringComparison.OrdinalIgnoreCase))
		{
			label += " (Elite)";
		}

		return label;
	}

	private static string PrettifySoundPrefix(string raw)
	{
		if (string.IsNullOrWhiteSpace(raw))
		{
			return string.Empty;
		}

		string s = raw.StartsWith("SO_", StringComparison.OrdinalIgnoreCase) ? raw[3..] : raw;
		return Engine_ItemLabels.Prettify(s);
	}

	private static bool IsGenericCreatureSoundLabel(string soundLabel) =>
		soundLabel.Length == 0 ||
		soundLabel.Equals("Villager", StringComparison.OrdinalIgnoreCase) ||
		soundLabel.Equals("Guard", StringComparison.OrdinalIgnoreCase);

	private static bool IsGenericBaseIdentifier(string id) =>
		string.IsNullOrEmpty(id) ||
		id.EndsWith("Base", StringComparison.OrdinalIgnoreCase) ||
		id.EndsWith("Basic", StringComparison.OrdinalIgnoreCase) ||
		id.Equals("Creature", StringComparison.OrdinalIgnoreCase) ||
		id.Equals("CreatureVillager", StringComparison.OrdinalIgnoreCase);

	/// <summary>Splits PascalCase and underscore identifiers into readable space-separated words.</summary>
	internal static string PrettifyIdentifier(string raw, params string[] stripPrefixes)
	{
		if (string.IsNullOrWhiteSpace(raw))
		{
			return string.Empty;
		}

		string text = raw.Trim();
		foreach (string prefix in stripPrefixes)
		{
			if (text.Length > prefix.Length && text.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
			{
				string rest = text[prefix.Length..].TrimStart('_');
				if (rest.Length > 0)
				{
					text = rest;
					break;
				}
			}
		}

		if (text.IndexOf('_') >= 0 && !HasLowerCase(text))
		{
			return Engine_ItemLabels.Prettify(text);
		}

		var sb = new StringBuilder(text.Length + 8);
		for (int i = 0; i < text.Length; i++)
		{
			char c = text[i];
			if (c == '_')
			{
				if (sb.Length > 0 && sb[^1] != ' ')
				{
					sb.Append(' ');
				}
				continue;
			}

			if (i > 0 && sb.Length > 0 && sb[^1] != ' ')
			{
				char prev = text[i - 1];
				bool boundary =
					(char.IsUpper(c) && (char.IsLower(prev) || char.IsDigit(prev) ||
						(char.IsUpper(prev) && i + 1 < text.Length && char.IsLower(text[i + 1])))) ||
					(char.IsDigit(c) && !char.IsDigit(prev));

				if (boundary)
				{
					sb.Append(' ');
				}
			}

			sb.Append(c);
		}

		return sb.ToString().Trim();
	}

	private static bool HasLowerCase(string s)
	{
		foreach (char c in s)
		{
			if (char.IsLower(c)) return true;
		}
		return false;
	}

	private static bool HasVisualAppearance(GdbMulti multi, GdbCursor cursor) =>
		HasComponentModel(multi, cursor, MorphCompHash) ||
		HasComponentModel(multi, cursor, AnimMeshCompHash);

	private static bool HasComponentModel(GdbMulti multi, GdbCursor cursor, uint componentField)
	{
		if (!multi.TryFindInherited(cursor, componentField, (int)GdbFieldType.Reference, out _, out uint compHash, out _) ||
			!IsValidRef(compHash) ||
			!multi.TryLookup(compHash, out GdbCursor compCursor))
		{
			return false;
		}

		return multi.TryFindInherited(compCursor, Engine_ItemDetails.ModelFile, -1, out _, out uint modelHash, out _) &&
			modelHash != 0;
	}

	private static string FindNearestAuthoredAncestor(
		GdbMulti multi,
		GdbCursor cursor,
		Dictionary<uint, string> authoredNames)
	{
		var visited = new HashSet<uint>();
		GdbCursor walk = cursor;
		for (int depth = 0; depth < WalkDepth; depth++)
		{
			if (!walk.View.TryFindLocalRaw(walk.Record, GdbView.HashParent, (int)GdbFieldType.Reference, out uint parent, out _) ||
				!IsValidRef(parent) ||
				!visited.Add(parent))
			{
				return string.Empty;
			}

			if (authoredNames.TryGetValue(parent, out string? authored))
			{
				return authored;
			}

			if (!multi.TryLookup(parent, out GdbCursor next))
			{
				return string.Empty;
			}

			walk = next;
		}

		return string.Empty;
	}

	private static int ReadInheritedInt(GdbMulti multi, GdbCursor cursor, uint fieldHash, int fallback) =>
		multi.TryFindInherited(cursor, fieldHash, -1, out _, out uint raw, out GdbFieldType type) &&
		type is GdbFieldType.Int or GdbFieldType.Enum
			? unchecked((int)raw)
			: fallback;

	private static bool ReadInheritedBool(GdbMulti multi, GdbCursor cursor, uint fieldHash) =>
		multi.TryFindInherited(cursor, fieldHash, -1, out _, out uint raw, out GdbFieldType type) &&
		type == GdbFieldType.Bool &&
		raw != 0;

	private static string ReadInheritedNameString(GdbMulti multi, GdbCursor cursor, uint fieldHash)
	{
		if (!multi.TryFindInherited(cursor, fieldHash, -1, out _, out uint raw, out GdbFieldType type) ||
			type is not (GdbFieldType.String or GdbFieldType.ResourceReference or GdbFieldType.Enum) ||
			raw == 0)
		{
			return string.Empty;
		}

		return multi.NameOf(raw);
	}

	private static SpawnerCatalogEntry CreateEntry(
		uint hash,
		string spawnKey,
		string authoredName,
		string label,
		string category,
		string subcategory,
		string metaBadge,
		bool isAbstract)
	{
		string hex = FormatHexHash(hash);
		string search = string.Concat(
			label, " ", authoredName, " ", category, " ", subcategory, " ", metaBadge, " ", hex)
			.ToLowerInvariant();
		return new SpawnerCatalogEntry(hash, spawnKey, authoredName, label, category, subcategory, metaBadge, search, isAbstract);
	}

	private static List<SpawnerCatalogEntry> FinalizeEntries(List<SpawnerCatalogEntry> entries)
	{
		var counts = new Dictionary<(string Category, string Subcategory, string Label), int>();
		foreach (SpawnerCatalogEntry e in entries)
		{
			var key = (e.Category, e.Subcategory, e.Label);
			counts[key] = counts.TryGetValue(key, out int c) ? c + 1 : 1;
		}

		var result = new List<SpawnerCatalogEntry>(entries.Count);
		foreach (SpawnerCatalogEntry e in entries)
		{
			if (counts[(e.Category, e.Subcategory, e.Label)] > 1)
			{
				string hex = FormatHexHash(e.RecordHash);
				string label = e.Label.Contains(hex, StringComparison.OrdinalIgnoreCase)
					? e.Label
					: $"{e.Label} [{hex}]";
				result.Add(CreateEntry(
					e.RecordHash, e.SpawnKey, e.AuthoredName, label,
					e.Category, e.Subcategory, e.MetaBadge, e.IsAbstractOrPlaceholder));
			}
			else
			{
				result.Add(e);
			}
		}

		result.Sort((a, b) =>
		{
			int catCmp = CompareOrdered(a.Category, b.Category, CategoryOrder);
			if (catCmp != 0) return catCmp;
			int subCmp = CompareOrdered(a.Subcategory, b.Subcategory, SubcategoryOrder);
			if (subCmp != 0) return subCmp;
			return Engine_ItemLabels.CompareLabels(a.Label, b.Label);
		});

		return result;
	}

	private static string[] SplitSearchTokens(string query) =>
		string.IsNullOrWhiteSpace(query)
			? Array.Empty<string>()
			: query.Trim().ToLowerInvariant().Split(' ', StringSplitOptions.RemoveEmptyEntries);

	private static bool MatchesAllTokens(string searchText, string[] tokens)
	{
		foreach (string token in tokens)
		{
			if (!searchText.Contains(token, StringComparison.Ordinal))
			{
				return false;
			}
		}

		return true;
	}

	private static List<string> SortKeys(IEnumerable<string> keys, string[] order)
	{
		var list = keys.ToList();
		list.Sort((a, b) => CompareOrdered(a, b, order));
		return list;
	}

	private static int CompareOrdered(string a, string b, string[] order)
	{
		int ia = Array.IndexOf(order, a);
		int ib = Array.IndexOf(order, b);
		int ra = ia < 0 ? order.Length : ia;
		int rb = ib < 0 ? order.Length : ib;
		int cmp = ra.CompareTo(rb);
		return cmp != 0 ? cmp : string.Compare(a, b, StringComparison.OrdinalIgnoreCase);
	}

	private static bool ContainsAny(string haystack, params string[] needles)
	{
		foreach (string needle in needles)
		{
			if (haystack.Contains(needle, StringComparison.Ordinal))
			{
				return true;
			}
		}

		return false;
	}

	private static bool IsValidRef(uint hash) => hash != 0 && hash != GdbHash.Null;
}
