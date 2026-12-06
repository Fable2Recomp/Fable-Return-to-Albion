using System;
using System.Collections.Generic;
using System.IO;
using Godot;
using Refii.Host;
using Refii.Save;
using Refii.Ui;

namespace Refii.Mods;

/// <summary>
/// Mod filtering on the save system: every save is stamped with the mod set it was written under and
/// its mods' records are held out of the game's files into the sidecar (a save holds no mod record), an
/// enabled mod's put back when the save is loaded, a missing mod's kept held until it is enabled again.
/// </summary>
/// <remarks>
/// THE SEAMS, all the guest's own statements:
/// - THE STAMP: after the guest closes a save package (`rex_lhSaveManager_WritePackage` /
///   `WriteHeroPackage`, r4 the package name, r5 the player), the player-state hooks post
///   `REFII_MOD_HOST_SAVE_KIND` with the name and player; <see cref="OnSaveWritten"/> writes the
///   sidecar (<see cref="SaveSidecar"/>) beside it: the `refii` layer and the `mods` layer with the
///   running set (<see cref="ModSaveStamp.Current"/>), then every running mod's records are held out of
///   the files the guest just wrote (<see cref="HoldOnSave"/>; the running game keeps the items). Every
///   save path — manual, autosave, checkpoint, co-op, player two's own package — goes through those two
///   writers.
/// - THE GATE: the front end's own start call (`rex_lhFrontEnd_SetStartGameTarget`, event 99
///   `start_game`, r4 the save name) runs this class's verdict on the guest thread. A save
///   stamped with mods of its own is REFUSED once (the event's cancel) and the player is told
///   on the host page book (<see cref="Engine_UiHostBoxes.AskPage"/>) which mods it was made
///   with and which are not enabled now; on Continue held records of mods enabled again are
///   put back, the save is filtered when any are missing, and the event's own `commit` — the
///   pump action the start ran under: `LoadSave:N` from the fan, or "Load Game" when the one
///   save commits directly — is posted again and let through once, by (save, commit). Back
///   leaves the front end where it was — the fan — and the save's files untouched.
/// - THE FILTER (<see cref="ModSaveFilter"/>) rewrites `mainsave.bin` in the save's folder with
///   the missing mods' records out, the player store without their keys, and keeps everything it
///   removed under `mods.held` in the sidecar; the unfiltered main save is kept beside it
///   (<see cref="UnfilteredName"/>) until the next save replaces both. A mod enabled again gets
///   its held records put back on the next load, before the guest reads the file.
/// - RefiiModSave keys of a missing mod are dropped in the game VM once the save's Lua table is
///   loaded (`save_loaded`, event 4), through the host's `run_lua` command.
///
/// Player two's hero from a picked save is read host-side (<c>CoopHeroKit</c>) and filtered with
/// the same record sets by the title; online, a joiner's own save loads through
/// this gate on the joiner's machine.
///
/// What the guest does with a record it cannot resolve was read in the binary: it tolerates
/// one (see <see cref="ModSaveStamp.NoticeText"/>), so the filter is what keeps dead entries out
/// of a save, not what keeps the game up; it is not optional either way.
/// </remarks>
public static class ModSaveGate
{
	/// <summary>REFII_MOD_HOST_SAVE_KIND: a written package, `player=N,name='X'`.</summary>
	public const int SaveWrittenKind = 1004;

	/// <summary>The front end's start (`start_game`), where the verdict runs.</summary>
	public const int StartGameKind = 99;

	/// <summary>A save's Lua table loaded (`save_loaded`), where RefiiModSave keys are dropped.</summary>
	public const int SaveLoadedKind = 4;

	/// <summary>The unfiltered `mainsave.bin` kept beside a filtered one until the next save.</summary>
	public const string UnfilteredName = "refii_mainsave_unfiltered.bin";

	/// <summary>The active save profile (the guest's user_data_root), by convention; the title's folder is below it.</summary>
	public static string UserDataRoot { get; set; } =
		Refii.Core.Engine_AppRoot.SaveDirectory;

	private static readonly object Lock = new();

	// What the verdict refused and the box is asking about.
	private sealed record Pending(
		string Save, string Directory, ModSaveStamp.Diff Diff, string Commit,
		Engine_ExternalModManager.Diff? External, ModFingerprint Current);

	private static Pending? _pending;

	// The one start let through after Continue: the re-posted commit for that save. A statement
	// of the same save under another commit (the guest's own tick carries "") does not consume it.
	private static (string Save, string Commit)? _allowedOnce;
	private static string _luaClear = string.Empty;

	/// <summary>Whether the host wants `save_loaded` posted: a filtered load is waiting to drop keys.</summary>
	public static bool WantsSaveLoaded
	{
		get
		{
			lock (Lock)
			{
				return _luaClear.Length != 0;
			}
		}
	}

	// ---------------------------------------------------------------- the gate

	/// <summary>
	/// The verdict on <c>start_game</c>, on the guest thread: true to refuse the start. A save
	/// stamped with mods of its own is refused once and the player told; one with held records
	/// for mods enabled again has them restored here, before the guest reads the file.
	/// </summary>
	public static bool Verdict(int kind, IReadOnlyList<KeyValuePair<string, object>> fields)
	{
		if (kind != StartGameKind)
		{
			return false;
		}

		string save = Field(fields, "save");
		if (save.Length == 0)
		{
			return false;
		}

		string commit = CommitOf(fields);
		lock (Lock)
		{
			if (_allowedOnce is { } allowed && string.Equals(allowed.Save, save, StringComparison.Ordinal) &&
				string.Equals(allowed.Commit, commit, StringComparison.Ordinal))
			{
				_allowedOnce = null;
				return false;
			}
		}

		string? directory = Engine_SaveDirectory.Find(UserDataRoot, save);
		if (directory is null)
		{
			return false;
		}

		// What an earlier build of the title left in the game's own files is converted before they are read.
		Refii.Core.Engine_TitleGame.Active.PrepareSaveForLoad(directory);

		SaveSidecar sidecar = SaveSidecar.Read(directory);
		if (!sidecar.Modded)
		{
			return false;
		}

		// A save made under Archon's Toolbox alone has no mods layer; the page still names its mods.
		SaveSidecar.ModsLayer stamp = sidecar.Mods ?? new SaveSidecar.ModsLayer();
		ModFingerprint current;
		try
		{
			current = ModFingerprint.Current();
		}
		catch (Exception e) when (e is IOException or UnauthorizedAccessException)
		{
			GD.PushWarning($"[mod-save] the enabled set could not be read ({e.Message}); '{save}' loads unfiltered");
			return false;
		}

		ModSaveStamp.Diff diff = ModSaveStamp.Compare(stamp, current);

		// A SAVE WITH NO MODS OF ITS OWN loads as it is: a session mod is the host's, not the
		// save's, and says nothing about what the save holds.
		int own = 0;
		foreach (SaveSidecar.ModEntry mod in stamp.Set)
		{
			if (!mod.Session)
			{
				++own;
			}
		}

		// AN EXTERNAL MANAGER'S MODS are the save's own too (the title's sidecar layer — Fable 2's
		// Archon's Toolbox): compared with the install now, never filtered.
		Engine_ExternalModManager? external = Refii.Core.Engine_TitleGame.Active.ExternalMods;
		string? externalLayer = external is not null && sidecar.Layers.TryGetValue(external.Layer, out string? layer)
			? layer
			: null;
		Engine_ExternalModManager.Diff? externalDiff = externalLayer is null ? null : external!.Compare(externalLayer);
		int externalOwn = externalLayer is null ? 0 : external!.ModCount(externalLayer);
		if (own == 0 && externalOwn == 0)
		{
			// Nothing to ask, so held records of mods enabled again go back here, inside the
			// start call, before the guest reads the file. A save that is asked about has them
			// put back on Continue instead (never before the answer).
			RestoreHeldQuietly(save, directory, sidecar, current);
			return false;
		}

		if (diff.Added.Count != 0 || diff.Changed.Count != 0)
		{
			GD.Print($"[mod-save] '{save}': {diff.Added.Count} mod(s) new since it was saved, {diff.Changed.Count} changed — loads as it is, re-stamped on the next save");
		}

		// A TITLE THAT CANNOT ASK (no host page book) loads it as Continue would: held records of mods
		// enabled again back, the missing mods' values held out of the save, and the start let through.
		if (!Refii.Core.Engine_TitleGame.Active.AsksHostQuestions)
		{
			RestoreHeldQuietly(save, directory, sidecar, current);
			bool missing = diff.Missing.Count != 0;
			if (missing)
			{
				try
				{
					FilterSave(directory, diff);
				}
				catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException)
				{
					GD.PushError($"[mod-save] '{save}' could not be filtered: {e.Message} — loads as it is");
				}

				lock (Lock)
				{
					_luaClear = ModSaveFilter.LuaClearKeys(diff.MissingKeys());
				}
			}

			GD.Print($"[mod-save] '{save}' was saved under {own} mod(s), {diff.Missing.Count} not enabled now — " +
				(missing ? "their values held out" : "loads as it is") + " (this title asks no question)");
			return false;
		}

		// EVERY STAMPED SAVE IS TOLD ABOUT: the player sees which mods it was made with before it
		// loads, and which of them are not enabled now. Refused once, asked on the page book, and
		// let through on Continue.
		var pending = new Pending(save, directory, diff, commit, externalDiff, current);
		lock (Lock)
		{
			// THE FRONT END STATES THE SAME START TWICE: once under the pump's action, with the
			// commit to post again, and once more on its own tick with none. Taking the second as
			// the pending load replaced `LoadSave:N` with "", so Yes on the box had nothing to
			// post and the player was told to choose once more instead of loading (2026-10-26).
			// The refusal stands; the box already up is the one answered.
			if (_pending is { } asked && string.Equals(asked.Save, save, StringComparison.Ordinal) &&
				pending.Commit.Length == 0 && asked.Commit.Length != 0)
			{
				GD.Print($"[mod-save] '{save}' stated again with no commit while its box is up — keeping '{asked.Commit}'");
				return true;
			}
			_pending = pending;
		}

		GD.Print($"[mod-save] '{save}' was saved under {own} mod(s), {diff.Missing.Count} not enabled now" +
			(externalOwn == 0 ? string.Empty : $"; {externalOwn} {external!.Name} mod(s), {externalDiff!.Missing} not running now{(externalDiff.Present ? string.Empty : $" ({external.Name} not applied)")}") +
			$" — refused, asking (commit '{pending.Commit}')");
		Callable.From(() => ShowNotice(stamp)).CallDeferred();
		return true;
	}

	/// <summary>
	/// The action posted again once the box is answered: the event's `commit`, the guest-tick
	/// pump's name for the action the start ran under (`LoadSave:N` from the fan, "Load Game"
	/// when the one save commits directly). "" for a start the pump did not run — nothing is
	/// posted then, and the player is told to choose once more; a commit remembered host-side
	/// could be a previous load's, so it is never read from anywhere else.
	/// </summary>
	public static string CommitOf(IReadOnlyList<KeyValuePair<string, object>> fields) => Field(fields, "commit");

	private static string Field(IReadOnlyList<KeyValuePair<string, object>> fields, string name)
	{
		string found = string.Empty;
		foreach ((string key, object value) in fields)
		{
			if (key == name && value is string s)
			{
				found = s;
			}
		}

		return found;
	}

	private static void ShowNotice(SaveSidecar.ModsLayer stamp)
	{
		Pending? pending;
		lock (Lock)
		{
			pending = _pending;
		}

		if (pending is null)
		{
			return;
		}

		Engine_UiHostBoxes.AskPage(ModSaveStamp.NoticeTitle, ModSaveStamp.NoticeText(stamp, pending.Diff, pending.External),
			onYes: () => Continue(pending), onNo: () => Cancel(pending), key: "mod-save");
	}

	private static void Cancel(Pending pending)
	{
		lock (Lock)
		{
			if (ReferenceEquals(_pending, pending))
			{
				_pending = null;
			}
		}

		GD.Print($"[mod-save] '{pending.Save}' not loaded — the player cancelled");
	}

	private static void Continue(Pending pending)
	{
		lock (Lock)
		{
			if (ReferenceEquals(_pending, pending))
			{
				_pending = null;
			}
		}

		// The answer is in: first held records of mods enabled again go back, then the save is
		// filtered of the missing ones; a save whose mods are all enabled loads as it is.
		RestoreHeldQuietly(pending.Save, pending.Directory, SaveSidecar.Read(pending.Directory), pending.Current);
		bool filter = pending.Diff.Missing.Count != 0;
		if (filter)
		{
			try
			{
				FilterSave(pending.Directory, pending.Diff);
			}
			catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException)
			{
				GD.PushError($"[mod-save] '{pending.Save}' could not be filtered: {e.Message} — not loaded");
				Engine_UiHostBoxes.Tell("The save could not be filtered:\n" + e.Message);
				return;
			}
		}

		if (pending.Commit.Length == 0)
		{
			GD.PushWarning($"[mod-save] '{pending.Save}' filtered, but no commit to post again — choose it once more");
			return;
		}

		lock (Lock)
		{
			_allowedOnce = (pending.Save, pending.Commit);
			_luaClear = filter ? ModSaveFilter.LuaClearKeys(pending.Diff.MissingKeys()) : string.Empty;
		}

		HostBridge.PostFrontEndAction(pending.Commit);
		GD.Print($"[mod-save] '{pending.Save}' {(filter ? "filtered" : "unchanged")} — '{pending.Commit}' posted again");
	}

	// ---------------------------------------------------------------- the files

	/// <summary>
	/// Filters the save in <paramref name="directory"/> of the missing mods' records: the main
	/// save rewritten (the unfiltered one kept beside it), the player store without their keys,
	/// everything removed held in the sidecar for restore.
	/// </summary>
	public static void FilterSave(string directory, ModSaveStamp.Diff diff)
	{
		// A LOAD IS NOT A SAVE: the slot keeps its times, so it keeps its place in the load list.
		Engine_SaveSlotTimes? times = Engine_SaveSlotTimes.Capture(directory);
		try
		{
			FilterSaveFiles(directory, diff);
		}
		finally
		{
			times?.Restore();
		}
	}

	private static void FilterSaveFiles(string directory, ModSaveStamp.Diff diff)
	{
		List<string> keys = diff.MissingKeys();
		SaveSidecar sidecar = SaveSidecar.Read(directory);
		sidecar.Mods ??= new SaveSidecar.ModsLayer();
		SaveSidecar.HeldRecords held = Refii.Core.Engine_TitleGame.Active.FiltersSaveRecords
			? HoldRecords(directory, sidecar, diff.Missing, keepUnfiltered: true)
			: new SaveSidecar.HeldRecords();

		string store = Path.Combine(directory, SaveSidecar.PlayerStateFiles[0]);
		Dictionary<string, string> storeHeld = new();
		if (keys.Count != 0 && File.Exists(store))
		{
			(string text, storeHeld) = ModSaveFilter.FilterPlayerStore(File.ReadAllText(store), keys);
			if (storeHeld.Count != 0)
			{
				File.WriteAllText(store, text);
			}
		}

		// A key is held under the mod whose prefix it carries.
		foreach (SaveSidecar.ModEntry mod in diff.Missing)
		{
			var values = new Dictionary<string, string>(StringComparer.Ordinal);
			foreach ((string key, string value) in storeHeld)
			{
				foreach (string prefix in mod.Keys.Count != 0 ? mod.Keys : ModSaveStamp.KeyPrefixes(mod.Name))
				{
					if (key.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
					{
						values[key] = value;
					}
				}
			}

			if (values.Count == 0)
			{
				continue;
			}

			if (!sidecar.Mods.Held.TryGetValue(mod.Name, out SaveSidecar.HeldRecords? own))
			{
				sidecar.Mods.Held[mod.Name] = own = new SaveSidecar.HeldRecords { Title = mod.Title, Version = mod.Version };
			}

			if (!own.Player.TryGetValue("1", out Dictionary<string, string>? mine))
			{
				own.Player["1"] = mine = new Dictionary<string, string>(StringComparer.Ordinal);
			}

			foreach ((string key, string value) in values) mine[key] = value;
		}

		sidecar.Write(directory);
		GD.Print($"[mod-save] filtered '{Path.GetFileName(directory)}': {held.Inventory.Count} item(s), {held.Worn.Count} worn, " +
			$"{(held.Melee != 0 ? 1 : 0) + (held.Ranged != 0 ? 1 : 0)} weapon id(s), {storeHeld.Count} store key(s) held for {diff.Missing.Count} mod(s)");
	}

	/// <summary>The game's files that carry the world's entities, so the records a mod added.</summary>
	private static readonly string[] EntityFiles = { "mainsave.bin", "failquestsave.bin" };

	/// <summary>
	/// Holds every record of <paramref name="mods"/> out of the game's files in <paramref name="directory"/>
	/// (<see cref="ModSaveFilter.Filter"/>: inventory items, the worn modifiers on them, weapon ids — the
	/// hero's, and every other entity's by UniqueID), each mod's share into <paramref name="sidecar"/>'s held
	/// set, an earlier hold of the same mod kept. The caller writes the sidecar. Returns all that was taken.
	/// </summary>
	public static SaveSidecar.HeldRecords HoldRecords(string directory, SaveSidecar sidecar,
		IReadOnlyList<SaveSidecar.ModEntry> mods, bool keepUnfiltered)
	{
		var all = new SaveSidecar.HeldRecords();
		var records = new HashSet<uint>();
		foreach (SaveSidecar.ModEntry mod in mods) records.UnionWith(mod.Records);
		if (records.Count == 0)
		{
			return all;
		}

		foreach (string file in EntityFiles)
		{
			string path = Path.Combine(directory, file);
			if (!File.Exists(path))
			{
				continue;
			}

			SaveStream stream = SaveStream.ReadFile(path);
			if (!ModSaveFilter.RecordsIn(stream).Overlaps(records))
			{
				continue;
			}

			SaveSidecar.HeldRecords taken = ModSaveFilter.Filter(stream, records);
			string unfiltered = Path.Combine(directory, UnfilteredName);
			if (keepUnfiltered && file == EntityFiles[0] && !File.Exists(unfiltered))
			{
				File.Copy(path, unfiltered);
			}

			stream.WriteFile(path);
			if (file == EntityFiles[0]) all = taken;
			else all.FailQuest = taken;
		}

		sidecar.Mods ??= new SaveSidecar.ModsLayer();
		foreach (SaveSidecar.ModEntry mod in mods)
		{
			SaveSidecar.HeldRecords own = ModSaveFilter.Part(all, new HashSet<uint>(mod.Records));
			if (own.IsEmpty)
			{
				continue;
			}

			own.Title = mod.Title;
			own.Version = mod.Version;
			if (sidecar.Mods.Held.TryGetValue(mod.Name, out SaveSidecar.HeldRecords? before))
			{
				ModSaveFilter.Merge(own, before);
			}

			sidecar.Mods.Held[mod.Name] = own;
		}

		return all;
	}

	/// <summary>
	/// THE SAVE HOLDS NO MOD RECORD. After the guest wrote the save in <paramref name="directory"/>, every
	/// running mod's records are held out of its files into the sidecar exactly as a missing mod's are at a
	/// load (<see cref="HoldRecords"/>): the running game keeps the items, the next load of the save puts an
	/// enabled mod's back before the guest reads it (<see cref="RestoreHeld"/>), and a stock game loads a
	/// save without them. <paramref name="previous"/> is the mods layer before this save's stamp (which drops
	/// an enabled mod's hold: the game wrote its items again): the game writes <c>failquestsave.bin</c> only
	/// at a quest's start, so while that file is as the last hold left it, its part of the hold is kept.
	/// Returns what was held now.
	/// </summary>
	public static SaveSidecar.HeldRecords HoldOnSave(string directory, IReadOnlyList<SaveSidecar.ModEntry> running,
		SaveSidecar.ModsLayer? previous)
	{
		Engine_SaveSlotTimes? times = Engine_SaveSlotTimes.Capture(directory);
		try
		{
			SaveSidecar sidecar = SaveSidecar.Read(directory);
			string failQuest = Path.Combine(directory, EntityFiles[1]);
			bool failQuestAsLeft = previous is { FailQuestDigest.Length: > 0 } && File.Exists(failQuest) &&
				Digest(failQuest) == previous.FailQuestDigest;
			SaveSidecar.HeldRecords held = HoldRecords(directory, sidecar, running, keepUnfiltered: false);
			sidecar.Mods ??= new SaveSidecar.ModsLayer();
			if (failQuestAsLeft)
			{
				foreach (SaveSidecar.ModEntry mod in running)
				{
					if (previous!.Held.TryGetValue(mod.Name, out SaveSidecar.HeldRecords? before) && before.FailQuest is { IsEmpty: false } kept)
					{
						if (!sidecar.Mods.Held.TryGetValue(mod.Name, out SaveSidecar.HeldRecords? own))
						{
							sidecar.Mods.Held[mod.Name] = own = new SaveSidecar.HeldRecords { Title = mod.Title, Version = mod.Version };
						}

						if (own.FailQuest is null) own.FailQuest = kept;
						else ModSaveFilter.Merge(own.FailQuest, kept);
					}
				}
			}

			sidecar.Mods.FailQuestDigest = File.Exists(failQuest) ? Digest(failQuest) : string.Empty;
			sidecar.Write(directory);
			return held;
		}
		finally
		{
			times?.Restore();
		}
	}

	private static string Digest(string path) =>
		Convert.ToHexString(Refii.Core.Engine_Hash.Sha256(File.ReadAllBytes(path)));

	/// <summary><see cref="RestoreHeld"/> with a file failure reported, not thrown.</summary>
	private static void RestoreHeldQuietly(string save, string directory, SaveSidecar sidecar, ModFingerprint current)
	{
		try
		{
			RestoreHeld(directory, sidecar, current);
		}
		catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException)
		{
			GD.PushWarning($"[mod-save] held records of '{save}' could not be restored: {e.Message}");
		}
	}

	/// <summary>
	/// Puts back the held records of every mod in <paramref name="current"/>, into the main save, the
	/// fail-quest save and the player store, and drops the hold.
	/// </summary>
	private static void RestoreHeld(string directory, SaveSidecar sidecar, ModFingerprint current)
	{
		if (sidecar.Mods is not { } mods || mods.Held.Count == 0)
		{
			return;
		}

		var enabled = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
		foreach (ModFingerprint.Mod mod in current.Mods)
		{
			enabled.Add(mod.Name);
		}

		// A LOAD IS NOT A SAVE: the slot keeps its times, so it keeps its place in the load list.
		Engine_SaveSlotTimes? times = Engine_SaveSlotTimes.Capture(directory);
		try
		{
			PutHeldBack(directory, sidecar, mods, enabled);
		}
		finally
		{
			times?.Restore();
		}
	}

	private static void PutHeldBack(string directory, SaveSidecar sidecar, SaveSidecar.ModsLayer mods, HashSet<string> enabled)
	{
		List<string> restored = PutHeldBackFiles(directory, sidecar, mods, enabled, out List<string> heroless);
		foreach (string name in heroless)
		{
			GD.PushWarning($"[mod-save] '{Path.GetFileName(directory)}' has no hero to give {name}'s held records back to");
		}

		if (restored.Count != 0)
		{
			GD.Print($"[mod-save] '{Path.GetFileName(directory)}': held records of {string.Join(", ", restored)} put back");
		}
	}

	/// <summary>
	/// <see cref="RestoreHeld"/>'s files: every held record of a mod in <paramref name="enabled"/> back where it
	/// was taken from, the hold dropped and the sidecar written. Returns the mods put back; a mod whose
	/// main save has no hero stays held (<paramref name="heroless"/>).
	/// </summary>
	public static List<string> PutHeldBackFiles(string directory, SaveSidecar sidecar, SaveSidecar.ModsLayer mods,
		ISet<string> enabled, out List<string> heroless)
	{
		var restored = new List<string>();
		heroless = new List<string>();
		SaveStream? stream = null;
		SaveStream? failQuestStream = null;
		string main = Path.Combine(directory, EntityFiles[0]);
		string failQuestFile = Path.Combine(directory, EntityFiles[1]);
		string store = Path.Combine(directory, SaveSidecar.PlayerStateFiles[0]);
		string storeText = File.Exists(store) ? File.ReadAllText(store) : string.Empty;
		bool storeChanged = false;
		foreach ((string name, SaveSidecar.HeldRecords held) in mods.Held)
		{
			if (!enabled.Contains(name))
			{
				continue;
			}

			if ((held.Inventory.Count != 0 || held.Worn.Count != 0 || held.Melee != 0 || held.Ranged != 0 || held.Entities.Count != 0) &&
				File.Exists(main) && Refii.Core.Engine_TitleGame.Active.FiltersSaveRecords)
			{
				stream ??= SaveStream.ReadFile(main);
				if (!ModSaveFilter.Restore(stream, held))
				{
					heroless.Add(name);
					continue;
				}
			}

			if (held.FailQuest is { IsEmpty: false } failQuest && File.Exists(failQuestFile) &&
				Refii.Core.Engine_TitleGame.Active.FiltersSaveRecords)
			{
				failQuestStream ??= SaveStream.ReadFile(failQuestFile);
				ModSaveFilter.Restore(failQuestStream, failQuest);
			}

			if (held.Player.TryGetValue("1", out Dictionary<string, string>? values) && values.Count != 0)
			{
				storeText = ModSaveFilter.RestorePlayerStore(storeText, values);
				storeChanged = true;
			}

			restored.Add(name);
		}

		if (restored.Count == 0)
		{
			return restored;
		}

		stream?.WriteFile(main);
		failQuestStream?.WriteFile(failQuestFile);

		if (storeChanged)
		{
			File.WriteAllText(store, storeText);
		}

		foreach (string name in restored)
		{
			mods.Held.Remove(name);
		}

		sidecar.Write(directory);
		return restored;
	}

	// ---------------------------------------------------------------- the stamp

	/// <summary>
	/// A written package (`player=N,name='X'`, `,partner=1` for the couch partner's): the sidecar beside it
	/// re-stamped with the running set and the hero it now holds (player N's).
	/// </summary>
	public static void OnSaveWritten(string fields)
	{
		string name = string.Empty;
		int player = 0;
		bool partner = false;
		foreach ((string key, object value) in RefiiHost.ParseFieldsPlain(fields))
		{
			if (key == "name" && value is string s) name = s;
			if (key == "player" && value is double d) player = (int)d;
			if (key == "player" && value is long l) player = (int)l;
			if (key == "partner" && value is long p) partner = p != 0;
			if (key == "partner" && value is double q) partner = q != 0;
		}

		if (name.Length == 0)
		{
			return;
		}

		// A hero package alone (player two's new save in Fable 3 holds no world) is still the hero's save.
		string? directory = Engine_SaveDirectory.Find(UserDataRoot, name) ?? Engine_SaveDirectory.FindPackage(UserDataRoot, name);
		if (directory is null)
		{
			GD.PushWarning($"[mod-save] save '{name}' (player {player}) written but no folder found under {UserDataRoot}; not stamped");
			return;
		}

		try
		{
			SaveSidecar.ModsLayer? previous = SaveSidecar.Read(directory).Mods;
			SaveSidecar stamped = Stamp(directory, player, name, partner);
			GD.Print($"[mod-save] '{name}' (player {player}) stamped{(stamped.Refii?.PartnerSave == true ? " as the couch partner's save" : string.Empty)}");
			if (stamped.Mods is { Set.Count: > 0 } running && Refii.Core.Engine_TitleGame.Active.FiltersSaveRecords)
			{
				SaveSidecar.HeldRecords held = HoldOnSave(directory, running.Set, previous);
				if (!held.IsEmpty)
				{
					GD.Print($"[mod-save] '{name}': mod records held beside the save ({held.Inventory.Count} item(s), {held.Worn.Count} worn, " +
						$"{held.Entities.Count} other holder(s){(held.FailQuest is { IsEmpty: false } ? ", the fail-quest save's too" : string.Empty)})");
				}
			}
		}
		catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException)
		{
			GD.PushWarning($"[mod-save] '{name}' could not be stamped: {e.Message}");
		}
	}

	/// <summary>
	/// Writes the sidecar for the save in <paramref name="directory"/> under the running set; with a
	/// player, the save now holds that player's hero (its character and unlocks,
	/// <see cref="Refii.Achievements.Engine_Achievements.StampSave"/>) and is the couch partner's save
	/// exactly when <paramref name="partner"/> says so; without one its mark is kept.
	/// </summary>
	public static SaveSidecar Stamp(string directory, int player = 0, string save = "", bool partner = false)
	{
		SaveSidecar sidecar = SaveSidecar.Read(directory);
		SaveSidecar.CharacterLayer? held = sidecar.Refii?.Character;
		bool partnerSave = player is 1 or 2 ? partner : sidecar.Refii?.PartnerSave ?? false;
		sidecar.Refii = new SaveSidecar.RefiiLayer
		{
			Build = ModApi.Version.ToString(System.Globalization.CultureInfo.InvariantCulture),
			Written = SaveSidecar.Now(),
			Character = held,
			PartnerSave = partnerSave,
		};
		if (player is 1 or 2)
		{
			Refii.Achievements.Engine_Achievements.StampSave(sidecar, player,
				save.Length != 0 ? save : Path.GetFileName(directory));
		}
		SaveSidecar.ModsLayer current = ModSaveStamp.Restamp(sidecar.Mods, ModSaveStamp.Current());
		sidecar.Mods = current.Set.Count != 0 || current.Held.Count != 0 ? current : null;
		// The title's external mod manager, as applied to the install now: present or not,
		// re-stamped every save.
		if (Refii.Core.Engine_TitleGame.Active.ExternalMods is { } external)
		{
			if (external.StampNow() is { } stamped)
			{
				sidecar.Layers[external.Layer] = stamped;
			}
			else
			{
				sidecar.Layers.Remove(external.Layer);
			}
		}
		sidecar.Write(directory);

		// The guest wrote a new main save: the unfiltered copy of the old one is stale.
		string unfiltered = Path.Combine(directory, UnfilteredName);
		if (File.Exists(unfiltered))
		{
			File.Delete(unfiltered);
		}

		return sidecar;
	}

	// ---------------------------------------------------------------- after the load

	/// <summary>`save_loaded`: a filtered load drops the missing mods' RefiiModSave keys in the game VM.</summary>
	public static void OnSaveLoaded()
	{
		string chunk;
		lock (Lock)
		{
			chunk = _luaClear;
			_luaClear = string.Empty;
		}

		if (chunk.Length != 0)
		{
			HostBridge.PostModCommand("run_lua " + chunk);
		}
	}
}
