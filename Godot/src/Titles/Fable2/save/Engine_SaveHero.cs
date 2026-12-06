using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Text;
using System.Xml;

namespace Refii.Titles.Fable2;

using Refii.Save;

/// <summary>
/// The hero out of a saved game's own files — read on the host, never loaded by the guest.
/// </summary>
/// <remarks>
/// TWO FORMATS, BOTH THE GUEST'S, BOTH VERIFIED AGAINST A REAL SAVE.
///
/// `mainsave.bin` is a sequence of `[u32 BE compressed][u32 BE raw][zlib]` chunks that form ONE
/// continuous zlib stream (the guest inflates with `Z_SYNC_FLUSH`; a chunk on its own is
/// truncated). The inflated bytes are tokenised XML: `00 name` opens an element, `03 name value`
/// is an attribute, `02 value` element text, `01` closes, `05` ends a document. A name is a
/// u16 index into a string table that RESTARTS PER DOCUMENT; an index equal to the table's size
/// introduces a new string as `u32 len` (NUL included) + bytes. A value is a type byte then
/// payload: 1 string (a name), 2 u32, 3 i32, 4 f32, 5 u8 bool. Every integer is big-endian.
/// Documents follow one another: `Header`, then `EntityManager`, whose `Entities` hold one
/// `Entity` per thing in the world. The hero is `UniqueID {UIDGameID 1, UIDEditorID 0}`;
/// its `EntityComponents` are `EC` elements keyed by `Hash = FNV1(name + "Component")` with the
/// class's `CEC` prefix dropped. Nothing after `EntityManager` is needed, so nothing after it
/// is parsed.
///
/// `herosave.bin` is a u32 BE length then plain XML: `Money`, `Gender` (2 = male), `Morality`,
/// `Purity`, `Renown`, `HeroAbility0..14`, `Experience0..3`, `TotalExperience0..3` as
/// `type="..."` elements whose text is the value (a float carries a trailing `%X` of its raw
/// bits, which is exact where the `%f` is not).
///
/// THE ORDER IS THE GUEST'S LOAD. The guest's entity builder (TU1 `sub_8238DCC8`, disc
/// `sub_82393498`) loads each hero component from the main save (vtable slot 9,
/// `lwz r10,0x24(r11)` 0x8238E8FC / disc 0x823940CC) and THEN applies the hero package over it
/// (slot 10, `lwz r10,0x28(r11)` 0x8238E930 / disc 0x82394100). The package's fields reach
/// CECStats' slot 10 (morality, purity, renown, the fifteen ability levels: package +8, +12, +16,
/// +20..), CECExperience's (experience and its totals: the vectors at +84, +100) and CECMoney's
/// (the purse, +0x78). So every field the package holds wins over the main save's — a co-op
/// partner's growth is written to their package alone — and the main save answers for a field
/// the package does not carry and for a save with no package. The purse slot 10 applies is the
/// PubInfo `GoldBalance`, which the package's capture sets from the package's own `Money` (TU1
/// 0x82440F60..0x82440F6C, `lwz r11,0(r29)` + `addi r3,r29,0x78` + `bl sub_82EE8640`): the same
/// value, read here from the package. The main save's purse is `MoneyComponent`'s `MoneyAmount`
/// (CECMoney slot 9).
///
/// Worn clothing is stored as a UNIT INDEX into the owner's inventory — the writer sums
/// `Count` over the items before the worn one — so a worn record id is the inventory item at
/// that cumulative index.
/// </remarks>
public static class Engine_SaveHero
{
	/// <summary>Everything the kit carries, read off the files.</summary>
	public sealed class Hero
	{
		public bool Female;
		public int Money;
		public float Morality, Purity;
		public int Renown;
		public float Strength, Skill, Will, Fat, Height, Tan;
		public int[] AbilityLevels = new int[15];
		public float[] Experience = new float[4];
		public float[] TotalExperience = new float[4];
		public uint Face;
		public uint Melee, Ranged;

		/// <summary>
		/// The weapons the hero's weapon set holds in its carry slots, as the guest saves and loads them:
		/// WeaponSetManagerComponent's <c>CarrySlotToWeapon</c> entries, each a <c>CarrySlot</c> name and a
		/// <c>WeaponUID</c> {UIDGameID, UIDEditorID} naming a saved entity, whose <c>RecordID</c> is the
		/// weapon's record. 0 for a UID no saved entity carries. See <see cref="CarriedWeapons(SaveNode, SaveNode)"/>.
		/// </summary>
		public List<(string Slot, uint Record)> Carried = new();
		public List<uint> Worn = new();

		/// <summary>The dye on each worn item that holds one, in <see cref="Worn"/>'s order: the
		/// item's record and its two slots off the inventory item's type-2 instance data, null for
		/// a slot the guest's test (<c>sub_826CAFA8</c>) would call undyed.</summary>
		public List<(uint Record, Dye? Primary, Dye? Secondary)> WornDyes = new();

		/// <summary>The hero's scars, as <c>CECMorph_vf9</c> saves them under `MorphComponent`.</summary>
		public List<(uint Area, uint Record, bool Permanent)> Scars = new();
		public List<(uint Record, int Count)> Inventory = new();
		public float ChapterProgress;
		public HashSet<string> CompletedQuests = new(StringComparer.OrdinalIgnoreCase);
		public bool HasInventoryInstanceData;
		public Dictionary<int, InventoryInstance> InventoryInstances = new();
		public List<uint> UnlockedExpressions = new();
		public List<(int Direction, int Slot, int Spell)> AssignedSpells = new();
		public List<string> UnlockedTitles = new();
		public List<string> FreeTitles = new();
		public uint Title;

		/// <summary>The hero's dog, from its own entity in the same save: its definition (the
		/// breed; 0 when the save has no dog), levels, learned tricks (record ids), given name
		/// and what it wears.</summary>
		public uint DogRecord;
		public int DogSniffing, DogCombat;
		public List<uint> DogTricks = new();
		public string DogName = string.Empty;
		public List<uint> DogWorn = new();
	}

	public sealed record Augmentation(uint Primary, uint Secondary);
	public sealed record Dye(byte Red, byte Green, byte Blue, float Brightness);
	public sealed class InventoryInstance
	{
		public List<Augmentation>? Augmentations;
		public Dye[]? Dyes;
		public bool Unsupported;
	}

	/// <summary>
	/// Finds the save directory named <paramref name="saveName"/> in the save profile at
	/// <paramref name="userDataRoot"/> — `<profile>/Fable 2/00000001/<name>/`.
	/// </summary>
	public static string? FindSaveDirectory(string userDataRoot, string saveName) =>
		Engine_SaveDirectory.Find(userDataRoot, saveName, Refii.Core.Engine_Title.Fable2.TitleId);

	/// <summary>Why the last <see cref="Read"/> returned null, for the log; empty on success.</summary>
	public static string LastError { get; private set; } = string.Empty;

	/// <summary>Reads the hero out of a save directory, or null when a file is missing or malformed.</summary>
	public static Hero? Read(string saveDirectory)
	{
		LastError = string.Empty;
		try
		{
			var hero = new Hero();
			if (!ReadMainSave(Path.Combine(saveDirectory, "mainsave.bin"), hero))
			{
				LastError = LastError.Length != 0 ? LastError : "mainsave.bin holds no hero entity";
				return null;
			}

			ApplyHeroSave(Path.Combine(saveDirectory, "herosave.bin"), hero);
			return hero;
		}
		catch (Exception exception) when (exception is IOException or InvalidDataException or XmlException or IndexOutOfRangeException or ArgumentException or InvalidOperationException or UnauthorizedAccessException or OverflowException)
		{
			LastError = $"{exception.GetType().Name}: {exception.Message}";
			return null;
		}
	}

	// --- herosave.bin -----------------------------------------------------------------------

	/// <summary>The hero package over the main save's values: each field it carries replaces the
	/// main save's (the guest's slot-10 apply); a field it does not carry is left as read.</summary>
	private static void ApplyHeroSave(string path, Hero hero)
	{
		if (!File.Exists(path))
		{
			return;
		}

		if (new FileInfo(path).Length > 1024 * 1024)
			throw new InvalidDataException("herosave.bin exceeds the supported size limit");
		byte[] file = File.ReadAllBytes(path);
		if (file.Length < 4)
		{
			throw new InvalidDataException("herosave.bin is truncated");
		}

		int length = (file[0] << 24) | (file[1] << 16) | (file[2] << 8) | file[3];
		if (length <= 0 || length > file.Length - 4 || length > 1024 * 1024)
			throw new InvalidDataException("herosave.bin has an invalid XML length");
		string xml = Encoding.UTF8.GetString(file, 4, length);
		var doc = new XmlDocument { XmlResolver = null };
		using var xmlReader = XmlReader.Create(new StringReader(xml), new XmlReaderSettings
		{
			DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, MaxCharactersInDocument = 1024 * 1024,
		});
		doc.Load(xmlReader);
		XmlElement? root = doc.DocumentElement;
		if (root is null || root.Name != "HeroSave")
		{
			throw new InvalidDataException("herosave.bin does not contain HeroSave");
		}

		if (Int(root, "Money") is int money) hero.Money = money;
		if (Int(root, "Gender") is int gender) hero.Female = gender == 1;
		if (Float(root, "Morality") is float morality) hero.Morality = morality;
		if (Float(root, "Purity") is float purity) hero.Purity = purity;
		if (Int(root, "Renown") is int renown) hero.Renown = renown;
		for (int i = 0; i < 15; ++i)
		{
			if (Int(root, "HeroAbility" + i) is int level) hero.AbilityLevels[i] = level;
		}

		for (int i = 0; i < 4; ++i)
		{
			if (Float(root, "Experience" + i) is float value) hero.Experience[i] = value;
			if (Float(root, "TotalExperience" + i) is float total) hero.TotalExperience[i] = total;
		}

		static string? Text(XmlElement root, string name) =>
			root.SelectSingleNode(name)?.InnerText?.Trim();

		static int? Int(XmlElement root, string name) =>
			int.TryParse(Text(root, name), System.Globalization.NumberStyles.Integer,
				System.Globalization.CultureInfo.InvariantCulture, out int value) ? value : null;

		static float? Float(XmlElement root, string name)
		{
			string? text = Text(root, name);
			if (text is null)
			{
				return null;
			}

			// "%f %X": the hex word is the exact value; the decimal is a rounded courtesy.
			int space = text.LastIndexOf(' ');
			if (space > 0 && uint.TryParse(text[(space + 1)..], System.Globalization.NumberStyles.HexNumber,
				System.Globalization.CultureInfo.InvariantCulture, out uint bits))
			{
				return BitConverter.Int32BitsToSingle(unchecked((int)bits));
			}

			return float.TryParse(text, System.Globalization.NumberStyles.Float,
				System.Globalization.CultureInfo.InvariantCulture, out float value) ? value : null;
		}
	}

	// --- mainsave.bin -----------------------------------------------------------------------

	// The token stream and its chunks are SaveStream (Engine_SaveStream.cs): one codec for the
	// reader here, the mod filter and the console export.

	private static uint Fnv1(string text)
	{
		uint hash = 0x811C9DC5u;
		foreach (byte b in Encoding.ASCII.GetBytes(text))
		{
			hash = unchecked(hash * 0x01000193u) ^ b;
		}

		return hash;
	}

	private static bool ReadMainSave(string path, Hero hero)
	{
		if (!File.Exists(path))
		{
			return false;
		}

		byte[] inflated = SaveStream.Inflate(File.ReadAllBytes(path));
		SaveStream stream = SaveStream.Parse(inflated);
		SaveNode header = stream.Documents.Count > 0 ? stream.Documents[0] : new SaveNode("?");
		SaveNode manager = stream.Documents.Count > 1 ? stream.Documents[1] : new SaveNode("?");
		if (manager.Name != "EntityManager" || manager.Child("Entities") is not { } entities)
		{
			LastError = $"after {inflated.Length} inflated byte(s): documents '{header.Name}' then '{manager.Name}' " +
				$"({manager.Children.Count} child(ren): {string.Join(",", manager.Children.ConvertAll(c => c.Name))})";
			return false;
		}

		SaveNode? heroEntity = null;
		foreach (SaveNode entity in entities.All("Entity"))
		{
			if (entity.Child("UniqueID") is { } uid &&
				uid.Child("UIDGameID")?.Text is uint game && game == 1u &&
				uid.Child("UIDEditorID")?.Text is uint editor && editor == 0u)
			{
				heroEntity = entity;
				break;
			}
		}

		ReadDog(entities, hero);

		if (heroEntity?.Child("EntityComponents") is not { } components)
		{
			int total = 0;
			foreach (SaveNode _ in entities.All("Entity")) ++total;
			LastError = $"{total} entities, none with UniqueID {{1,0}} carrying EntityComponents";
			return false;
		}

		var byHash = new Dictionary<uint, SaveNode>();
		foreach (SaveNode ec in components.All("EC"))
		{
			if (ec.TryGetAttribute("Hash", out object? hash) && hash is uint key)
			{
				byHash[key] = ec;
			}
		}

		// Inventory first: worn items index into it.
		if (byHash.TryGetValue(Fnv1("InventoryComponent"), out SaveNode? inventory))
		{
			foreach (SaveNode item in inventory.All("InventoryItem"))
			{
				uint record = item.Child("RecordID")?.Text is uint r ? r : 0u;
				int count = item.Child("Count")?.Text is int c ? c : 1;
				if (record != 0u)
				{
					var instance = ReadInventoryInstance(item);
					if (instance is not null)
					{
						hero.HasInventoryInstanceData = true;
						hero.InventoryInstances.Add(hero.Inventory.Count, instance);
					}
					hero.Inventory.Add((record, Math.Max(1, count)));
				}
			}
		}

		if (byHash.TryGetValue(Fnv1("AppearanceModifierManagerComponent"), out SaveNode? modifiers))
		{
			foreach (SaveNode modifier in modifiers.All("Modifier"))
			{
				if (modifier.Child("InventoryIndex")?.Text is int index && ItemAtUnit(hero.Inventory, index) is uint record)
				{
					hero.Worn.Add(record);

					// The dye is the inventory item's own instance data — the entry the unit falls in.
					if (EntryAtUnit(hero.Inventory, index) is int entry &&
						hero.InventoryInstances.TryGetValue(entry, out InventoryInstance? instance) &&
						instance.Dyes is { Length: 2 } dyes &&
						(Dyed(dyes[0]) || Dyed(dyes[1])))
					{
						hero.WornDyes.Add((record, Dyed(dyes[0]) ? dyes[0] : null, Dyed(dyes[1]) ? dyes[1] : null));
					}
				}
			}
		}

		// CECMorph's scars: one `Scar` element each, BodyArea / TextureMorphRecordID / Permanent.
		if (byHash.TryGetValue(Fnv1("MorphComponent"), out SaveNode? scars))
		{
			foreach (SaveNode scar in scars.All("Scar"))
			{
				uint area = scar.Child("BodyArea")?.Text switch { uint u => u, int i => unchecked((uint)i), _ => 0u };
				uint texture = scar.Child("TextureMorphRecordID")?.Text switch { uint u => u, int i => unchecked((uint)i), _ => 0u };
				bool permanent = scar.Child("Permanent")?.Text is true;
				if (area != 0u && texture != 0u)
				{
					hero.Scars.Add((area, texture, permanent));
				}
			}
		}

		if (byHash.TryGetValue(Fnv1("WeaponSetManagerComponent"), out SaveNode? weapons))
		{
			hero.Melee = weapons.Child("LastMeleeWeaponID")?.Text is uint m ? m : 0u;
			hero.Ranged = weapons.Child("LastRangedWeaponID")?.Text is uint g ? g : 0u;
			hero.Carried = CarriedWeapons(weapons, entities);
		}

		if (byHash.TryGetValue(Fnv1("MoneyComponent"), out SaveNode? purse))
		{
			hero.Money = purse.Child("MoneyAmount")?.Text switch { int i => i, uint u => unchecked((int)u), _ => hero.Money };
		}

		if (byHash.TryGetValue(Fnv1("StatsComponent"), out SaveNode? stats))
		{
			hero.ChapterProgress = stats.Child("ChapterProgress")?.Text is float chapter ? chapter : 0f;
			hero.Morality = stats.Child("Morality")?.Text is float mo ? mo : hero.Morality;
			hero.Purity = stats.Child("Purity")?.Text is float pu ? pu : hero.Purity;
			hero.Renown = stats.Child("Renown")?.Text is int re ? re : hero.Renown;
			hero.Tan = stats.Child("TanPercentage")?.Text is float ta ? ta : 0f;
			hero.Fat = stats.Child("FatPercentage")?.Text is float fa ? fa : 0f;
			hero.Height = stats.Child("HeightPercentage")?.Text is float he ? he : 0f;
			hero.Strength = stats.Child("StrengthPercentage")?.Text is float st ? st : 0f;
			hero.Skill = stats.Child("SkillPercentage")?.Text is float sk ? sk : 0f;
			hero.Will = stats.Child("WillPercentage")?.Text is float wi ? wi : 0f;
			foreach (SaveNode ability in stats.All("HeroAbility"))
			{
				if (ability.Child("Index")?.Text is int index && ability.Child("Level")?.Text is int level &&
					index >= 0 && index < hero.AbilityLevels.Length)
				{
					hero.AbilityLevels[index] = level;
				}
			}
			hero.Title = stats.Child("TitleRecordID")?.Text is uint title ? title : 0u;
			foreach (SaveNode titleNode in stats.All("UnlockedTitleRecordName"))
				if (titleNode.Child("Name")?.Text is string titleName) hero.UnlockedTitles.Add(titleName);
			foreach (SaveNode titleNode in stats.All("FreeToBuyTitleRecordName"))
				if (titleNode.Child("Name")?.Text is string titleName) hero.FreeTitles.Add(titleName);
		}

		if (byHash.TryGetValue(Fnv1("ExperienceComponent"), out SaveNode? experience))
		{
			string[] types = { "General", "Strength", "Skill", "Will" };
			for (int i = 0; i < types.Length; i++)
			{
				if (experience.Child(types[i] + "Exp")?.Text is float value) hero.Experience[i] = value;
				if (experience.Child("Total" + types[i] + "ExpEarned")?.Text is float total) hero.TotalExperience[i] = total;
			}
		}

		if (byHash.TryGetValue(Fnv1("ExpressionPerformerComponent"), out SaveNode? expressions))
			foreach (SaveNode info in expressions.All("ExpressionInfo"))
				if (info.Child("Expression") is { } expression && expression.Child("Locked")?.Text is false &&
					expression.Child("RecordId")?.Text is uint record && record != 0)
					hero.UnlockedExpressions.Add(record);

		if (byHash.TryGetValue(Fnv1("SpellManagerComponent"), out SaveNode? spells))
			for (int direction = 0; direction < 2; direction++)
				for (int slot = 0; slot < 5; slot++)
					if (spells.Child($"AssignedSpells{direction}_{slot}")?.Text is int spell)
						hero.AssignedSpells.Add((direction, slot, spell));

		if (byHash.TryGetValue(Fnv1("GraphicAppearanceMorphComponent"), out SaveNode? morph))
		{
			hero.Face = morph.Child("CharacterUID")?.Text is uint face ? face : 0u;
		}

		if (byHash.TryGetValue(Fnv1("QuestTrackerComponent"), out SaveNode? quests))
		{
			foreach (SaveNode quest in quests.All("Quest"))
			{
				SaveNode? info = quest.Child("QuestInfo");
				if (info?.Child("Completed")?.Text is true && info.Child("QuestName")?.Text is string name)
					hero.CompletedQuests.Add(name);
			}
		}

		return true;
	}

	/// <summary>
	/// The hero's dog: the entity whose components include the dog's own (the one that saves
	/// `SniffingLevel`), skipping a co-op partner's dog (`RefiiPartnerDog`). Its `RecordID` is
	/// the definition — the breed — in the same record-id space the inventory uses.
	/// </summary>
	/// <summary>
	/// THE WEAPONS IN THE HERO'S HANDS AND SHEATHS, as the guest's weapon set states them in the save. Its
	/// serializer (TU1 <c>sub_824A92F8</c>, the WeaponSetManager's save method) writes <c>LastMeleeWeaponID</c>
	/// (+84), <c>LastRangedWeaponID</c> (+88), <c>SecondaryMeleeWeaponID</c>, <c>LastDisarmedWeaponID</c>,
	/// <c>DualWielding</c>, then one <c>CarrySlotToWeapon</c> per entry of its slot→weapon map (+28): the
	/// <c>CarrySlot</c> name and the weapon entity's UniqueID as <c>WeaponUID</c> (<c>sub_824B27B8</c>:
	/// <c>UIDGameID</c>, <c>UIDEditorID</c>). The load reads the same entries back into the map it resolves
	/// the held weapons from (the same function, its read arm). The Last*WeaponID fields are the weapon set's
	/// own bookkeeping, not the hands: a save can name records there that its hero does not hold.
	/// </summary>
	public static List<(string Slot, uint Record)> CarriedWeapons(SaveNode weapons, SaveNode entities)
	{
		var records = new Dictionary<(uint, uint), uint>();
		foreach (SaveNode entity in entities.All("Entity"))
		{
			if (entity.Child("UniqueID") is { } uid && uid.Child("UIDGameID")?.Text is uint game &&
				uid.Child("UIDEditorID")?.Text is uint editor && entity.Child("RecordID")?.Text is uint record)
			{
				records[(game, editor)] = record;
			}
		}

		var carried = new List<(string Slot, uint Record)>();
		foreach (SaveNode entry in weapons.All("CarrySlotToWeapon"))
		{
			string slot = entry.Child("CarrySlot")?.Text as string ?? string.Empty;
			uint record = 0u;
			if (entry.Child("WeaponUID") is { } weapon && weapon.Child("UIDGameID")?.Text is uint game &&
				weapon.Child("UIDEditorID")?.Text is uint editor)
			{
				record = records.GetValueOrDefault((game, editor));
			}

			carried.Add((slot, record));
		}

		return carried;
	}

	private static void ReadDog(SaveNode entities, Hero hero)
	{
		foreach (SaveNode entity in entities.All("Entity"))
		{
			if (entity.Child("Name")?.Text is "RefiiPartnerDog" ||
				entity.Child("EntityComponents") is not { } components)
			{
				continue;
			}

			SaveNode? dog = null;
			foreach (SaveNode ec in components.All("EC"))
			{
				if (ec.Child("SniffingLevel") is not null)
				{
					dog = ec;
					break;
				}
			}

			if (dog is null)
			{
				continue;
			}

			hero.DogRecord = entity.Child("RecordID")?.Text is uint record ? record : 0u;
			hero.DogSniffing = dog.Child("SniffingLevel")?.Text is int sniffing ? sniffing : 0;
			hero.DogCombat = dog.Child("CombatLevel")?.Text is int combat ? combat : 0;
			foreach (SaveNode trick in dog.All("TrickRecordID"))
			{
				if (trick.Text is uint id && id != 0u)
				{
					hero.DogTricks.Add(id);
				}
			}

			var inventory = new List<(uint Record, int Count)>();
			foreach (SaveNode ec in components.All("EC"))
			{
				if (ec.Child("PlayerDefinedName")?.Text is string name)
				{
					hero.DogName = name;
				}

				foreach (SaveNode item in ec.All("InventoryItem"))
				{
					if (item.Child("RecordID")?.Text is uint r && r != 0u)
					{
						inventory.Add((r, 1));
					}
				}
			}

			foreach (SaveNode ec in components.All("EC"))
			{
				foreach (SaveNode modifier in ec.All("Modifier"))
				{
					if (modifier.Child("InventoryIndex")?.Text is int index && ItemAtUnit(inventory, index) is uint worn)
					{
						hero.DogWorn.Add(worn);
					}
				}
			}

			return;
		}
	}

	private static InventoryInstance? ReadInventoryInstance(SaveNode item)
	{
		uint declared = Unsigned(item.Child("NumInstanceData"), 0);
		var data = new InventoryInstance();
		int found = 0;
		foreach (SaveNode instance in item.All("InstanceData"))
		{
			found++;
			switch (Unsigned(instance.Child("InstanceType")))
			{
				case 1 when data.Augmentations is null:
					data.Augmentations = new();
					foreach (SaveNode augment in instance.All("Augmentation"))
						data.Augmentations.Add(new(Unsigned(augment.Child("Primary")), Unsigned(augment.Child("Secondary"))));
					break;
				case 2 when data.Dyes is null:
					data.Dyes = new Dye[2];
					for (int i = 0; i < 2; i++)
					{
						SaveNode colour = instance.Child("Colour" + (i + 1)) ?? throw new InvalidDataException("Missing item dye colour.");
						if (instance.Child("Brightness" + (i + 1))?.Text is not float brightness || !float.IsFinite(brightness))
							throw new InvalidDataException("Invalid item dye brightness.");
						data.Dyes[i] = new(checked((byte)Unsigned(colour.Child("Red"))), checked((byte)Unsigned(colour.Child("Green"))),
							checked((byte)Unsigned(colour.Child("Blue"))), brightness);
					}
					break;
				default:
					data.Unsupported = true;
					break;
			}
		}
		if (found != declared) throw new InvalidDataException("The saved item instance count does not match its data.");
		return found == 0 ? null : data;
	}

	private static uint Unsigned(SaveNode? node, uint? fallback = null) => node?.Text switch
	{
		uint value => value,
		int value when value >= 0 => (uint)value,
		null when fallback.HasValue => fallback.Value,
		_ => throw new InvalidDataException("Invalid saved inventory value.")
	};

	/// <summary>
	/// Whether a saved slot is dyed by the guest's test (<c>sub_826CAFA8</c>): brightness other
	/// than 0 or a colour other than black (<c>dword_8331B158</c>; the save carries no alpha).
	/// </summary>
	private static bool Dyed(Dye dye) => dye.Brightness != 0f || dye.Red != 0 || dye.Green != 0 || dye.Blue != 0;

	/// <summary>The inventory entry a worn unit index falls in, as <see cref="ItemAtUnit"/> walks it.</summary>
	private static int? EntryAtUnit(List<(uint Record, int Count)> inventory, int unit)
	{
		int accumulated = 0;
		for (int i = 0; i < inventory.Count; ++i)
		{
			if (unit < accumulated + inventory[i].Count)
			{
				return i;
			}

			accumulated += inventory[i].Count;
		}

		return null;
	}

	private static uint? ItemAtUnit(List<(uint Record, int Count)> inventory, int unit)
	{
		int accumulated = 0;
		foreach ((uint record, int count) in inventory)
		{
			if (unit < accumulated + count)
			{
				return record;
			}

			accumulated += count;
		}

		return null;
	}
}
