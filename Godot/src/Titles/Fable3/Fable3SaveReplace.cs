namespace Refii.Titles.Fable3;

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using Refii.Save;

/// <summary>
/// NEW GAME AT THE SAVE LIMIT: "Replace a save". Fable 3 keeps ten saves (save_limit_hooks.cpp). Options page
/// 1 row 3, New Game, asks its query with TEXT_GUI_OPTIONS_NEWGAME_CANNOT_LIMIT when the box's save count +72
/// is at the limit (the A arm sub_825F60A8 / disc sub_825CB588, 0x825F63BC..0x825F63D4 / 0x825CB894..0x825CB8AC),
/// and the query's YES runs the same arm as under the limit — page 1, row 3: the hide, Network.
/// QuitMultiplayerGame and the start sub_8234F698 / sub_82347D48 (the answer sub_825F6D90 / sub_825CBF20,
/// 0x825F702C..0x825F7074 / 0x825CC120..0x825CC160), which reads no tag. So the query stays the game's (its
/// text, its YES and NO), and Refii adds a third choice: pick the saves to set aside — as many as bring the
/// profile under the limit — confirm once, and each is moved whole with its header into
/// <c>Older saves/Overwritten</c> (<see cref="Engine_SaveMigration.SetAside"/>, the launcher's Swap's own
/// move, Fable 2's replace's too); then the guest's own YES starts the game, whose save create counts the
/// device again (sub_822F5BD0 enumerates it at every call) and now has room. Nothing is deleted and the
/// saves keep the original game's names, files and layout.
/// <para>A row is the save as the profile holds it: the display name its own header carries (the guest's,
/// written with the package), else "Save N" from the package's index (HeroNNN is save NNN+1, as the save
/// room's info box numbers it); the time it was last written; its hero's name from Refii's sidecar. Pure
/// but for <see cref="List"/>, which reads the profile.</para>
/// </summary>
public sealed class Fable3SaveReplace
{
	/// <summary>One save in the slots: its package, its number, the header's display name, its hero, when it was written.</summary>
	public readonly record struct Save(string Name, int Number, string DisplayName, string Hero, DateTime? Written);

	/// <summary>Options' list page and New Game's row, as the guest's answer tests them (+80 == 1, +84 == 3).</summary>
	public const int OptionsPage = 1;

	public const int NewGameRow = 3;

	/// <summary>
	/// Whether the Options' query up is New Game's at the limit: the guest's own branch, on the page, row and
	/// save count it states (`@Options.State`).
	/// </summary>
	public static bool IsLimitQuery(Fable3OptionsState.State state, int limit) =>
		state.Query && state.Page == OptionsPage && state.Row == NewGameRow && state.Saves >= limit;

	/// <summary>How many saves a new game needs set aside: the count less the limit, plus one.</summary>
	public static int NeedFor(int saves, int limit) => Math.Max(1, saves - limit + 1);

	/// <summary>The save's number from its package name, HeroNNN → NNN + 1; 0 for another name.</summary>
	public static int NumberOf(string name)
	{
		const string prefix = "Hero";
		return name.Length > prefix.Length && name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) &&
			int.TryParse(name.AsSpan(prefix.Length), NumberStyles.None, CultureInfo.InvariantCulture, out int index)
			? index + 1
			: 0;
	}

	/// <summary>The saves in a profile's slots for <paramref name="titleId"/>, in the guest's index order.</summary>
	public static List<Save> List(string profileDirectory, uint titleId)
	{
		var saves = new List<Save>();
		string slots = Engine_SaveLayout.SaveGames(profileDirectory, titleId);
		string headers = Engine_SaveLayout.Headers(profileDirectory, titleId);
		string[] packages;
		try
		{
			packages = Directory.Exists(slots) ? Directory.GetDirectories(slots) : Array.Empty<string>();
		}
		catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
		{
			return saves;
		}

		foreach (string package in packages)
		{
			string name = Path.GetFileName(package);
			string display = string.Empty;
			string hero = string.Empty;
			DateTime? written = null;
			try
			{
				string header = Path.Combine(headers, name + ".header");
				if (File.Exists(header))
				{
					display = Engine_SaveHeader.DisplayName(File.ReadAllBytes(header)) ?? string.Empty;
				}

				hero = SaveSidecar.Read(package).Refii?.Character?.Name ?? string.Empty;
				// The guest writes ChecksumSave.bin with every save; the folder's own time when it has none.
				string checksum = Path.Combine(package, "checksumsave.bin");
				written = File.Exists(checksum) ? File.GetLastWriteTime(checksum) : Directory.GetLastWriteTime(package);
			}
			catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
			{
			}

			saves.Add(new Save(name, NumberOf(name), display, hero, written));
		}

		return saves.OrderBy(save => save.Number == 0 ? int.MaxValue : save.Number)
			.ThenBy(save => save.Name, StringComparer.OrdinalIgnoreCase).ToList();
	}

	/// <summary>A save's label: its header's display name, else "Save N", else its package's name.</summary>
	public static string Label(Save save, Func<string, int, string> saveNumber) =>
		save.DisplayName.Length > 0 ? save.DisplayName : save.Number > 0 ? saveNumber("REFII_F3_SAVES_SAVE_N", save.Number) : save.Name;

	public Fable3SaveReplace(IReadOnlyList<Save> saves, int limit)
	{
		Saves = saves;
		Need = NeedFor(saves.Count, limit);
	}

	/// <summary>The saves to choose from.</summary>
	public IReadOnlyList<Save> Saves { get; }

	/// <summary>How many must be chosen.</summary>
	public int Need { get; }

	/// <summary>The chosen saves' indices, in the order chosen.</summary>
	public List<int> Chosen { get; } = new();

	/// <summary>The list's cursor.</summary>
	public int Cursor { get; private set; }

	/// <summary>True once every needed save is chosen: the confirmation is up.</summary>
	public bool Confirming => Chosen.Count >= Need && Need > 0;

	/// <summary>The set-aside failures, shown until A; empty while none.</summary>
	public string Failure { get; set; } = string.Empty;

	/// <summary>Moves the cursor to <paramref name="row"/>, within the list (no wrap).</summary>
	public void MoveTo(int row) => Cursor = Math.Clamp(row, 0, Math.Max(0, Saves.Count - 1));

	/// <summary>A on a row: chooses it, or un-chooses it. True when the choice is now complete.</summary>
	public bool Pick(int row)
	{
		if (row < 0 || row >= Saves.Count || Confirming)
		{
			return false;
		}

		Cursor = row;
		if (!Chosen.Remove(row))
		{
			Chosen.Add(row);
		}

		return Confirming;
	}

	/// <summary>B on the confirmation: every choice is cleared and the list is back.</summary>
	public void Unconfirm() => Chosen.Clear();

	/// <summary>
	/// The list's rows: label, the time last written, the hero and package as the description; a chosen save's
	/// square filled when more than one is needed.
	/// </summary>
	public List<Fable3ScreenPage.Row> Rows(Func<string, int, string> saveNumber)
	{
		var rows = new List<Fable3ScreenPage.Row>(Saves.Count);
		for (int i = 0; i < Saves.Count; ++i)
		{
			Save save = Saves[i];
			string line = Label(save, saveNumber);
			if (save.Written is { } when)
			{
				line += "    " + when.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);
			}

			string description = save.Hero.Length > 0 ? save.Hero + " (" + save.Name + ")" : save.Name;
			rows.Add(new Fable3ScreenPage.Row(save.Name, line, false, description,
				Pips: Need > 1 ? (Chosen.Contains(i) ? 1 : 0, 1) : null));
		}

		return rows;
	}

	/// <summary>The chosen saves' labels, one per line, for the confirmation.</summary>
	public string ChosenLabels(Func<string, int, string> saveNumber) =>
		string.Join("\n", Chosen.Select(i => Label(Saves[i], saveNumber)));
}
