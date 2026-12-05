using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using Refii.Save;

namespace Refii.Mods;

/// <summary>
/// Takes a set of mods' records out of a save and puts them back: the inventory items whose
/// record id a missing mod added, the worn modifiers that pointed at them, the last-wielded
/// weapon ids among them, and the player store's keys under the mod's prefixes. Pure: works on
/// a <see cref="SaveStream"/>, a store's text and a kit's hero; the files are
/// <see cref="ModSaveGate"/>'s.
/// </summary>
/// <remarks>
/// WHAT THE SAVE HOLDS, as the guest writes it (verified against real saves, see
/// <see cref="Engine_SaveHero"/>): every entity's inventory is `EC[Hash=FNV1("InventoryComponent")]`
/// holding `InventoryItem{RecordID u32, Count i32, …}`; worn clothing is
/// `EC[Hash=FNV1("AppearanceModifierManagerComponent")]` holding `Modifier{InventoryIndex i32}`,
/// a UNIT index into that inventory (cumulative Count); the weapon set manager keeps
/// `LastMeleeWeaponID` / `LastRangedWeaponID` and other u32 record ids.
///
/// Removing an item shifts every unit index after it, so the modifiers are rewritten against the
/// kept list; a modifier whose item went is held with the item and restored pointing at it.
/// Every entity in the world is filtered (a chest can hold a mod's item too); the HERO's removals
/// (UniqueID {1,0}) are held as the hold's own items, every other entity's under its UniqueID
/// (<see cref="SaveSidecar.HeldEntity"/>), and each goes back to the entity it came from.
/// </remarks>
public static class ModSaveFilter
{
	private static readonly uint InventoryHash = Fnv1("InventoryComponent");
	private static readonly uint ModifierHash = Fnv1("AppearanceModifierManagerComponent");
	private static readonly uint WeaponSetHash = Fnv1("WeaponSetManagerComponent");

	// ---------------------------------------------------------------- the save stream

	/// <summary>
	/// Removes every item, modifier and weapon id among <paramref name="records"/> from every entity
	/// of <paramref name="stream"/>; the removals come back in the result, the hero's as its items and
	/// every other entity's under its UniqueID. Nothing is removed when <paramref name="records"/> is empty.
	/// </summary>
	public static SaveSidecar.HeldRecords Filter(SaveStream stream, ISet<uint> records)
	{
		var held = new SaveSidecar.HeldRecords();
		if (records.Count == 0 || stream.Document("EntityManager")?.Child("Entities") is not { } entities)
		{
			return held;
		}

		foreach (SaveNode entity in entities.All("Entity"))
		{
			bool hero = IsHero(entity);
			if (entity.Child("EntityComponents") is not { } components)
			{
				continue;
			}

			// Where this entity's removals are held: the hero's as the hold's own, another's under its UniqueID.
			SaveSidecar.HeldEntity? other = !hero && Uid(entity) is { } owner
				? new SaveSidecar.HeldEntity { Game = owner.Game, Editor = owner.Editor }
				: null;
			SaveSidecar.HeldRecords? into = hero ? held : other?.Held;

			SaveNode? inventory = Component(components, InventoryHash);
			SaveNode? modifiers = Component(components, ModifierHash);
			SaveNode? weapons = Component(components, WeaponSetHash);

			// The inventory: kept items keep their order; a removed item's unit range is noted so
			// the modifiers can be re-pointed.
			var removedUnits = new List<(int First, int Count, SaveNode Item, uint Record)>();
			var unitShift = new List<(int From, int By)>();  // after unit From, indices move back By
			if (inventory is not null)
			{
				int unit = 0;
				int removed = 0;
				var kept = new List<SaveNode>();
				foreach (SaveNode child in inventory.Children)
				{
					if (child.Name != "InventoryItem")
					{
						kept.Add(child);
						continue;
					}

					uint record = child.Child("RecordID")?.Text is uint r ? r : 0u;
					int count = Math.Max(1, child.Child("Count")?.Text is int c ? c : 1);
					if (record != 0u && records.Contains(record))
					{
						removedUnits.Add((unit, count, child, record));
						removed += count;
						into?.Inventory.Add(child);
					}
					else
					{
						kept.Add(child);
					}

					unit += count;
					unitShift.Add((unit, removed));
				}

				if (removedUnits.Count != 0)
				{
					inventory.Children = kept;
				}
			}

			if (modifiers is not null && removedUnits.Count != 0)
			{
				var kept = new List<SaveNode>();
				foreach (SaveNode child in modifiers.Children)
				{
					if (child.Name != "Modifier" || child.Child("InventoryIndex") is not { } indexNode || indexNode.Text is not int index)
					{
						kept.Add(child);
						continue;
					}

					var gone = removedUnits.Find(r => index >= r.First && index < r.First + r.Count);
					if (gone.Item is not null)
					{
						into?.Worn.Add((gone.Record, child));

						continue;
					}

					int shift = 0;
					foreach ((int from, int by) in unitShift)
					{
						if (index >= from)
						{
							shift = by;
						}
					}

					indexNode.Text = index - shift;
					kept.Add(child);
				}

				modifiers.Children = kept;
			}

			if (weapons is not null)
			{
				foreach (SaveNode field in weapons.Children)
				{
					if (field.Text is uint id && id != 0u && records.Contains(id))
					{
						if (into != null && field.Name == "LastMeleeWeaponID") into.Melee = id;
						if (into != null && field.Name == "LastRangedWeaponID") into.Ranged = id;
						field.Text = 0u;
					}

					// A slot map entry: `…{…, WeaponID}` nested one deeper.
					foreach (SaveNode nested in field.Children)
					{
						if (nested.Text is uint slotId && slotId != 0u && records.Contains(slotId))
						{
							nested.Text = 0u;
						}
					}
				}
			}

			if (other is { Held.IsEmpty: false })
			{
				held.Entities.Add(other);
			}
		}

		return held;
	}

	/// <summary>
	/// Puts <paramref name="held"/> back on the hero, and each other entity's part on the entity with
	/// its UniqueID (one no longer in the world has nothing to take it back): the items appended to the
	/// inventory, the worn modifiers re-pointed at them, the weapon ids restored where the slot is empty.
	/// False when the stream has no hero to give the hero's part to.
	/// </summary>
	public static bool Restore(SaveStream stream, SaveSidecar.HeldRecords held)
	{
		if (stream.Document("EntityManager")?.Child("Entities") is not { } entities)
		{
			return false;
		}

		SaveNode? hero = entities.All("Entity").FirstOrDefault(IsHero);
		if (hero?.Child("EntityComponents") is not { } components || !RestoreInto(components, held))
		{
			return false;
		}

		foreach (SaveSidecar.HeldEntity other in held.Entities)
		{
			SaveNode? owner = entities.All("Entity").FirstOrDefault(e => Uid(e) is { } id && id.Game == other.Game && id.Editor == other.Editor);
			if (owner?.Child("EntityComponents") is { } theirs)
			{
				RestoreInto(theirs, other.Held);
			}
		}

		return true;
	}

	private static bool RestoreInto(SaveNode components, SaveSidecar.HeldRecords held)
	{
		SaveNode? inventory = Component(components, InventoryHash);
		if (inventory is null && held.Inventory.Count != 0)
		{
			return false;
		}

		var firstUnit = new Dictionary<uint, int>();
		if (inventory is not null)
		{
			int unit = 0;
			foreach (SaveNode child in inventory.Children)
			{
				if (child.Name == "InventoryItem")
				{
					unit += Math.Max(1, child.Child("Count")?.Text is int c ? c : 1);
				}
			}

			foreach (SaveNode item in held.Inventory)
			{
				uint record = item.Child("RecordID")?.Text is uint r ? r : 0u;
				int count = Math.Max(1, item.Child("Count")?.Text is int c ? c : 1);
				firstUnit.TryAdd(record, unit);
				inventory.Children.Add(item.Clone());
				unit += count;
			}
		}

		SaveNode? modifiers = Component(components, ModifierHash);
		if (modifiers is not null)
		{
			foreach ((uint record, SaveNode modifier) in held.Worn)
			{
				if (!firstUnit.TryGetValue(record, out int at))
				{
					continue;
				}

				SaveNode copy = modifier.Clone();
				if (copy.Child("InventoryIndex") is { } index)
				{
					index.Text = at;
				}
				else
				{
					copy.Field("InventoryIndex", at);
				}

				modifiers.Children.Add(copy);
			}
		}

		SaveNode? weapons = Component(components, WeaponSetHash);
		if (weapons is not null)
		{
			if (held.Melee != 0u && weapons.Child("LastMeleeWeaponID") is { Text: uint melee } m && melee == 0u) m.Text = held.Melee;
			if (held.Ranged != 0u && weapons.Child("LastRangedWeaponID") is { Text: uint ranged } g && ranged == 0u) g.Text = held.Ranged;
		}

		return true;
	}

	/// <summary>The record ids of every inventory item any entity in the stream carries.</summary>
	public static HashSet<uint> RecordsIn(SaveStream stream)
	{
		var records = new HashSet<uint>();
		if (stream.Document("EntityManager")?.Child("Entities") is not { } entities)
		{
			return records;
		}

		foreach (SaveNode entity in entities.All("Entity"))
		{
			if (entity.Child("EntityComponents") is not { } components)
			{
				continue;
			}

			foreach (SaveNode ec in components.All("EC"))
			{
				foreach (SaveNode item in ec.All("InventoryItem"))
				{
					if (item.Child("RecordID")?.Text is uint r && r != 0u)
					{
						records.Add(r);
					}
				}
			}
		}

		return records;
	}

	// ---------------------------------------------------------------- the player store

	/// <summary>
	/// The store's text without the lines under <paramref name="prefixes"/>; the removed lines come
	/// back as key → value. Unchanged text when nothing matches.
	/// </summary>
	public static (string Text, Dictionary<string, string> Held) FilterPlayerStore(string text, IReadOnlyList<string> prefixes)
	{
		var held = new Dictionary<string, string>(StringComparer.Ordinal);
		var kept = new List<(string, string)>();
		foreach ((string key, string value) in SaveSidecar.ParsePlayerStore(text))
		{
			if (prefixes.Any(p => p.Length != 0 && key.StartsWith(p, StringComparison.OrdinalIgnoreCase)))
			{
				held[key] = value;
			}
			else
			{
				kept.Add((key, value));
			}
		}

		return (held.Count == 0 ? text : SaveSidecar.PlayerStoreText(kept), held);
	}

	/// <summary>The store's text with <paramref name="held"/> back in (a key present keeps its value).</summary>
	public static string RestorePlayerStore(string text, IReadOnlyDictionary<string, string> held)
	{
		var lines = SaveSidecar.ParsePlayerStore(text);
		var present = new HashSet<string>(lines.Select(l => l.Key), StringComparer.Ordinal);
		foreach ((string key, string value) in held)
		{
			if (!present.Contains(key))
			{
				lines.Add((key, value));
			}
		}

		return SaveSidecar.PlayerStoreText(lines);
	}

	// ---------------------------------------------------------------- RefiiModSave

	/// <summary>
	/// The game-VM chunk that drops <c>RefiiModSave</c> keys under <paramref name="prefixes"/>: run
	/// once the save's Lua table is loaded (<c>save_loaded</c>), so a missing mod's values never
	/// sit in the next save.
	/// </summary>
	public static string LuaClearKeys(IReadOnlyList<string> prefixes)
	{
		if (prefixes.Count == 0)
		{
			return string.Empty;
		}

		var chunk = new StringBuilder("if type(RefiiModSave)=='table' then local p={");
		foreach (string prefix in prefixes)
		{
			chunk.Append('"').Append(prefix.Replace("\\", "\\\\").Replace("\"", "\\\"")).Append("\",");
		}

		chunk.Append("} local gone={} for k in pairs(RefiiModSave) do if type(k)=='string' then for _,q in ipairs(p) do " +
			"if k:sub(1,#q)==q then gone[#gone+1]=k break end end end end for _,k in ipairs(gone) do RefiiModSave[k]=nil end end");
		return chunk.ToString();
	}

	// ---------------------------------------------------------------- a kit's hero

	// ---------------------------------------------------------------- helpers

	private static (uint Game, uint Editor)? Uid(SaveNode entity) =>
		entity.Child("UniqueID") is { } uid && uid.Child("UIDGameID")?.Text is uint game && uid.Child("UIDEditorID")?.Text is uint editor
			? (game, editor)
			: null;

	/// <summary>The part of <paramref name="held"/> among <paramref name="records"/> (one mod's share of a hold).</summary>
	public static SaveSidecar.HeldRecords Part(SaveSidecar.HeldRecords held, ISet<uint> records)
	{
		var part = new SaveSidecar.HeldRecords();
		foreach (SaveNode item in held.Inventory)
		{
			if (item.Child("RecordID")?.Text is uint r && records.Contains(r)) part.Inventory.Add(item);
		}

		foreach ((uint record, SaveNode modifier) in held.Worn)
		{
			if (records.Contains(record)) part.Worn.Add((record, modifier));
		}

		if (records.Contains(held.Melee)) part.Melee = held.Melee;
		if (records.Contains(held.Ranged)) part.Ranged = held.Ranged;
		foreach (SaveSidecar.HeldEntity other in held.Entities)
		{
			SaveSidecar.HeldRecords theirs = Part(other.Held, records);
			if (!theirs.IsEmpty) part.Entities.Add(new SaveSidecar.HeldEntity { Game = other.Game, Editor = other.Editor, Held = theirs });
		}

		if (held.FailQuest is { } failQuest && Part(failQuest, records) is { IsEmpty: false } fromFailQuest)
		{
			part.FailQuest = fromFailQuest;
		}

		return part;
	}

	/// <summary>An earlier hold of the same mod kept with a new one: its items first, its weapon ids where the new one has none.</summary>
	public static void Merge(SaveSidecar.HeldRecords into, SaveSidecar.HeldRecords before)
	{
		into.Inventory.InsertRange(0, before.Inventory);
		into.Worn.InsertRange(0, before.Worn);
		if (into.Melee == 0) into.Melee = before.Melee;
		if (into.Ranged == 0) into.Ranged = before.Ranged;
		into.Entities.InsertRange(0, before.Entities);
		if (before.FailQuest is { } failQuest)
		{
			if (into.FailQuest is null) into.FailQuest = failQuest;
			else Merge(into.FailQuest, failQuest);
		}

		foreach ((string player, Dictionary<string, string> kept) in before.Player)
		{
			if (!into.Player.TryGetValue(player, out Dictionary<string, string>? mine))
			{
				into.Player[player] = kept;
				continue;
			}

			foreach ((string key, string value) in kept) mine.TryAdd(key, value);
		}
	}

	private static bool IsHero(SaveNode entity) =>
		entity.Child("UniqueID") is { } uid &&
		uid.Child("UIDGameID")?.Text is uint game && game == 1u &&
		uid.Child("UIDEditorID")?.Text is uint editor && editor == 0u;

	private static SaveNode? Component(SaveNode components, uint hash)
	{
		foreach (SaveNode ec in components.All("EC"))
		{
			if (ec.TryGetAttribute("Hash", out object? key) && key is uint k && k == hash)
			{
				return ec;
			}
		}

		return null;
	}

	public static uint Fnv1(string text)
	{
		uint hash = 0x811C9DC5u;
		foreach (byte b in Encoding.ASCII.GetBytes(text))
		{
			hash = unchecked(hash * 0x01000193u) ^ b;
		}

		return hash;
	}
}
