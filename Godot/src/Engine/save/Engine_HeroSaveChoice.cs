using System;
using System.Collections.Generic;
using System.Globalization;

namespace Refii.Save;

/// <summary>
/// THE SAVE A JOINING PLAYER'S HERO COMES FROM, as that player chooses it. The guest's drop-in join holds
/// while it asks (native achievement/hero_save_choice.h): the saves of the shared profile its own qualify
/// step passes, player one's excluded, in the order its walk takes them — the first is the one the guest
/// would have adopted — and a new hero, its own no-save path. The answer goes back as the save's index
/// or <see cref="NewHero"/>; the guest then adopts that save itself. Pure, so the tests run it.
/// </summary>
public static class Engine_HeroSaveChoice
{
	/// <summary>The answer for the new-hero row.</summary>
	public const int NewHero = -1;

	/// <summary>
	/// The answer for B: the joining player does not join after all — the guest's own cancel of its join (its
	/// sign-in warning's Cancel), so no hero is made and no save is adopted; START joins again.
	/// </summary>
	public const int Cancel = -3;

	/// <summary>
	/// The most saves a profile holds before the guest's new hero gets no save of its own: the save create's
	/// limit (Fable 3 sub_822F85A8: `bl sub_822F5BD0` / `cmpwi r3,5` / `bge` 0x822F85F8..0x822F8600), which
	/// RefiiF3SaveLimitReached answers against ten (save_limit_hooks.cpp; Engine_Title's SaveSlots).
	/// </summary>
	public const int SaveSlots = 10;

	/// <summary>
	/// One question: its id, the joining user (the guest pad they play on), how many saves the profile holds,
	/// the saves to choose from and each one's summary (null where the guest built none).
	/// </summary>
	public sealed record Question(uint Id, int User, int Listed, IReadOnlyList<string> Saves,
		IReadOnlyList<Summary?> Summaries);

	/// <summary>
	/// A save's summary as the title's own save list builds it — Fable 3's save room statue record
	/// (native character_binding_hooks.cpp, sub_82A9A3D8 / sub_82A59500): the location's text key, the
	/// relationships, the seconds played, the date (year, month, day) and the save's index.
	/// </summary>
	public readonly record struct Summary(uint Location, uint Relationships, uint Seconds, uint Year, uint Month, uint Day,
		uint Index)
	{
		/// <summary>The summary a record's field states: seven numbers split by ','; null for "" or anything else.</summary>
		public static Summary? Parse(string field)
		{
			string[] words = field.Split(',');
			if (words.Length != 7)
			{
				return null;
			}

			var n = new uint[7];
			for (int i = 0; i < 7; ++i)
			{
				if (!uint.TryParse(words[i], NumberStyles.None, CultureInfo.InvariantCulture, out n[i]))
				{
					return null;
				}
			}

			return new Summary(n[0], n[1], n[2], n[3], n[4], n[5], n[6]);
		}

		/// <summary>
		/// The hours played as the save room writes them: the seconds times 1/3600 in single precision, at one
		/// decimal (sub_82682850 / sub_82659300 with precision 1: `%.*f`, trailing zeros trimmed to one).
		/// </summary>
		public string Hours => ((float)Seconds * 0.00027777778f).ToString("F1", CultureInfo.InvariantCulture);
	}

	/// <summary>
	/// The title's own words a summary is shown in: a tag's text by name, a text key's by its hash; null for
	/// none (the book not up, or no such entry).
	/// </summary>
	public sealed record GameText(Func<string, string?> Tag, Func<uint, string?> Key);

	/// <summary>The save room's date line (sub_829677D0 / sub_82957E70: %month%, %year%, %day% each written as a plain number).</summary>
	public const string DateTag = "TEXT_GUI_DATE_FORMAT";

	/// <summary>
	/// The save room's title of a save that is not the one in play (%1% the save's index + 1): sub_829677D0 /
	/// sub_82957E70 look up `*dword_8359CDC0` / `*dword_8355C274` (TEXT_GUI_SAVE_GAME_TITLE, filled at
	/// 0x8320CAB4 / 0x831DA45C), take TEXT_GUI_SAVE_GAME_TITLE_CURRENT instead only for the current save
	/// (`clrlwi r10,r31,24` / `beq` 0x82967A40 / 0x829580E0), then write `lwz r11,0x40(r25)` / `addi r4,r11,1`
	/// for "%1%" (0x82967A94 / 0x82958134).
	/// </summary>
	public const string SaveTitleTag = "TEXT_GUI_SAVE_GAME_TITLE";

	/// <summary>The save room's play time line (%1% the hours).</summary>
	public const string TimePlayedTag = "TEXT_GUI_ORB_TIME_PLAYED";

	/// <summary>The save room's relationships label, shown with the count outside a Live game.</summary>
	public const string RelationshipsTag = "TEXT_GUI_SCREEN_MAP_OVERLAY_RELATIONSHIPS";

	/// <summary>One row of the choice: the save it names (null for the new hero), its label and its line's value.</summary>
	public readonly record struct Row(string? Save, string Label, string Value, string Description);

	/// <summary>
	/// A save's own facts: when it was last written, and the display name its own header carries
	/// (<see cref="Engine_SaveHeader"/>, "" for none).
	/// </summary>
	public readonly record struct SaveFacts(DateTime? Written, string DisplayName = "");

	/// <summary>
	/// The record RefiiHostGetHeroSaveChoice gives: id, user, listed, count, each save's name, then each save's
	/// summary ("" for none; <see cref="Summary.Parse"/>), split by 0x1F. Null for a record that is not one.
	/// </summary>
	public static Question? Parse(string? record)
	{
		if (string.IsNullOrEmpty(record))
		{
			return null;
		}

		string[] fields = record.Split('\x1F');
		if (fields.Length < 4 ||
			!uint.TryParse(fields[0], NumberStyles.None, CultureInfo.InvariantCulture, out uint id) ||
			!int.TryParse(fields[1], NumberStyles.None, CultureInfo.InvariantCulture, out int user) ||
			!int.TryParse(fields[2], NumberStyles.None, CultureInfo.InvariantCulture, out int listed) ||
			!int.TryParse(fields[3], NumberStyles.None, CultureInfo.InvariantCulture, out int count) ||
			count <= 0 || fields.Length != 4 + (2 * count))
		{
			return null;
		}

		var saves = new List<string>(count);
		var summaries = new List<Summary?>(count);
		for (int i = 0; i < count; ++i)
		{
			if (fields[4 + i].Length == 0)
			{
				return null;
			}

			saves.Add(fields[4 + i]);
			summaries.Add(Summary.Parse(fields[4 + count + i]));
		}

		return new Question(id, user, listed, saves, summaries);
	}

	/// <summary>Whether the guest's new hero gets a save of its own: the profile has a free slot.</summary>
	public static bool NewHeroIsSaved(Question question) => question.Listed < SaveSlots;

	/// <summary>
	/// The rows: each save in the guest's order — the save room's title for it (<see cref="SaveTitle"/>), else
	/// the name its own header gives it, else the package's; its date as the save room writes it (else when it was last written); as its description
	/// the save room's location, play time and relationships lines, then its header's name and the package —
	/// then the new hero. <paramref name="facts"/> answers a save's own facts; <paramref name="say"/> our
	/// words; <paramref name="game"/> the title's (none: our words stand in).
	/// </summary>
	public static List<Row> Rows(Question question, Func<string, SaveFacts> facts, Func<string, string> say,
		GameText? game = null)
	{
		var rows = new List<Row>(question.Saves.Count + 1);
		for (int i = 0; i < question.Saves.Count; ++i)
		{
			string save = question.Saves[i];
			Summary? summary = i < question.Summaries.Count ? question.Summaries[i] : null;
			SaveFacts known = facts(save);
			string label = (summary is { } titled ? SaveTitle(titled, game) : null) ??
				(known.DisplayName.Length > 0 ? known.DisplayName : save);
			string value = summary is { } stated
				? Date(stated, game)
				: known.Written is { } when ? when.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture) : string.Empty;
			string description = known.DisplayName.Length > 0 && known.DisplayName != label ? known.DisplayName + " (" + save + ")" : save;
			if (summary is { } lines)
			{
				description = string.Join("\n", SummaryLines(lines, say, game)) + "\n" + description;
			}

			rows.Add(new Row(save, label, value, description));
		}

		rows.Add(new Row(null, say("REFII_NEW_HERO"), string.Empty,
			say(NewHeroIsSaved(question) ? "REFII_NEW_HERO_SAVED" : "REFII_NEW_HERO_UNSAVED")));
		return rows;
	}

	/// <summary>The save room's title for a summarised save: its title format with the index + 1; null without the format.</summary>
	public static string? SaveTitle(Summary summary, GameText? game)
	{
		string? format = game?.Tag(SaveTitleTag);
		return string.IsNullOrEmpty(format) || !format.Contains("%1%", StringComparison.Ordinal)
			? null
			: format.Replace("%1%", (summary.Index + 1u).ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal);
	}

	/// <summary>The date line: the title's date format with the summary's day, month and year, else ISO.</summary>
	public static string Date(Summary summary, GameText? game)
	{
		string? format = game?.Tag(DateTag);
		if (string.IsNullOrEmpty(format) || !format.Contains("%year%", StringComparison.Ordinal))
		{
			return string.Format(CultureInfo.InvariantCulture, "{0:D4}-{1:D2}-{2:D2}", summary.Year, summary.Month, summary.Day);
		}

		return format
			.Replace("%month%", summary.Month.ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal)
			.Replace("%year%", summary.Year.ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal)
			.Replace("%day%", summary.Day.ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal);
	}

	/// <summary>
	/// The save room's lines for a summary, in its order: the location (when its key has text), the play time,
	/// the relationships.
	/// </summary>
	public static List<string> SummaryLines(Summary summary, Func<string, string> say, GameText? game)
	{
		var lines = new List<string>(3);
		if (game?.Key(summary.Location) is { Length: > 0 } place)
		{
			lines.Add(place);
		}

		string hours = summary.Hours;
		lines.Add(game?.Tag(TimePlayedTag) is { } played && played.Contains("%1%", StringComparison.Ordinal)
			? played.Replace("%1%", hours, StringComparison.Ordinal)
			: string.Format(CultureInfo.InvariantCulture, say("REFII_SAVE_TIME_PLAYED"), hours));

		string count = summary.Relationships.ToString(CultureInfo.InvariantCulture);
		lines.Add(game?.Tag(RelationshipsTag) is { Length: > 0 } relationships
			? relationships.TrimEnd().TrimEnd(':') + ": " + count
			: string.Format(CultureInfo.InvariantCulture, say("REFII_SAVE_RELATIONSHIPS"), count));
		return lines;
	}

	/// <summary>The answer for 0-based <paramref name="row"/> of <see cref="Rows"/>: the save's index, <see cref="NewHero"/>, or null for no row.</summary>
	public static int? Answer(Question question, int row) =>
		row >= 0 && row < question.Saves.Count ? row : row == question.Saves.Count ? NewHero : null;
}
