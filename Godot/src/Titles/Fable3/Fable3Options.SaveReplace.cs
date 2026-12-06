namespace Refii.Titles.Fable3;

using System.Collections.Generic;
using Godot;
using Refii.Game;
using Refii.Save;
using Refii.Text;

/// <summary>
/// "Replace a save" over New Game's limit query (<see cref="Fable3SaveReplace"/>): X opens the list of the
/// profile's saves on this screen's own page, A chooses (or un-chooses) a save, B goes back to the game's
/// query; the last choice asks once, A sets every chosen save aside and answers the game's query with its
/// own YES, B clears the choices. The guest's query stays up underneath throughout, untouched.
/// </summary>
public partial class Fable3Options
{
	private const string ReplaceASaveText = "REFII_F3_SAVES_REPLACE_A_SAVE";

	/// <summary>The left stick's last up (-1) / down (1) / rest (0) on the list, so a hold moves one row.</summary>
	private int _replaceStick;

	private static string SaveNumber(string key, int number) => Engine_OwnWords.Say(key, number);

	private void BeginReplace(Fable3OptionsState.State state)
	{
		List<Fable3SaveReplace.Save> saves =
			Fable3SaveReplace.List(Refii.Core.Engine_AppRoot.SaveDirectory, Refii.Core.Engine_Title.Fable3.TitleId);
		if (saves.Count == 0)
		{
			GD.PushWarning($"[{LogTag}] replace a save: the profile's slots hold no save (the guest counts {state.Saves})");
			return;
		}

		_replace = new Fable3SaveReplace(saves, Refii.Core.Engine_Title.Fable3.SaveSlots);
		GD.Print($"[{LogTag}] replace a save: {saves.Count} saves (the guest counts {state.Saves}), {_replace.Need} to set aside");
		Refii.Core.Engine_TitleGame.Active.Input.HoldUntilReleased();
	}

	/// <summary>The list, its confirmation or a failure, and the pad on them.</summary>
	private Fable3ScreenPage ComposeReplace(Fable3SaveReplace replacing)
	{
		GameInput.PadState pad = OwnersPad;
		uint pressed = _edges.Take(pad.Buttons);
		int stick = pad.LeftY > StickDeadZone ? -1 : pad.LeftY < -StickDeadZone ? 1 : 0;
		int step = stick != _replaceStick ? stick : 0;
		_replaceStick = stick;
		Fable3ScreenPage.QueryBox? over = null;
		if (replacing.Failure.Length > 0)
		{
			over = new Fable3ScreenPage.QueryBox(string.Empty, replacing.Failure,
				new[] { new Fable3ScreenPage.Prompt("A", Engine_OwnWords.Say("REFII_BACK")) });
			if ((pressed & (GameInput.ButtonA | GameInput.ButtonB)) != 0)
			{
				_replace = null;
				Refii.Core.Engine_TitleGame.Active.Input.HoldUntilReleased();
			}
		}
		else if (replacing.Confirming)
		{
			over = new Fable3ScreenPage.QueryBox(string.Empty,
				Engine_OwnWords.Say(replacing.Need == 1 ? "REFII_F3_SAVES_CONFIRM_ONE" : "REFII_F3_SAVES_CONFIRM_MANY",
					replacing.ChosenLabels(SaveNumber)),
				new[]
				{
					new Fable3ScreenPage.Prompt("A", Engine_OwnWords.Say("REFII_F3_SAVES_REPLACE")),
					new Fable3ScreenPage.Prompt("B", Engine_OwnWords.Say("REFII_CANCEL")),
				});
			if ((pressed & GameInput.ButtonA) != 0)
			{
				ReplaceChosen(replacing);
			}
			else if ((pressed & GameInput.ButtonB) != 0)
			{
				replacing.Unconfirm();
			}
		}
		else if ((pressed & GameInput.ButtonA) != 0)
		{
			replacing.Pick(replacing.Cursor);
		}
		else if ((pressed & GameInput.ButtonB) != 0)
		{
			_replace = null;
			Refii.Core.Engine_TitleGame.Active.Input.HoldUntilReleased();
		}
		else if ((pressed & (GameInput.DpadUp | GameInput.DpadDown)) != 0 || step != 0)
		{
			replacing.MoveTo(replacing.Cursor + ((pressed & GameInput.DpadUp) != 0 ? -1 : (pressed & GameInput.DpadDown) != 0 ? 1 : step));
		}

		int left = replacing.Need - replacing.Chosen.Count;
		string title = replacing.Need == 1 ? Engine_OwnWords.Say("REFII_F3_SAVES_CHOOSE_ONE")
			: replacing.Chosen.Count == 0 ? Engine_OwnWords.Say("REFII_F3_SAVES_CHOOSE_MANY", replacing.Need)
			: Engine_OwnWords.Say("REFII_F3_SAVES_MORE_TO_CHOOSE", left);
		List<Fable3ScreenPage.Row> rows = replacing.Rows(SaveNumber);
		var prompts = new List<Fable3ScreenPage.Prompt>(2)
		{
			new("A", Engine_OwnWords.Say("REFII_SELECT")),
			new("B", Engine_OwnWords.Say("REFII_BACK")),
		};
		string description = replacing.Cursor < rows.Count ? rows[replacing.Cursor].Description : string.Empty;
		return new Fable3ScreenPage(title, rows, replacing.Cursor, description, prompts, true, over);
	}

	/// <summary>The pointer on the list: hovering moves the cursor, a click chooses.</summary>
	private static void PointReplace(Fable3SaveReplace replacing, int row, bool clicked)
	{
		if (replacing.Confirming || replacing.Failure.Length > 0)
		{
			return;
		}

		if (clicked)
		{
			replacing.Pick(row);
		}
		else
		{
			replacing.MoveTo(row);
		}
	}

	/// <summary>
	/// Confirmed: every chosen save is set aside; with all of them out, the game's own YES starts the new game,
	/// whose create counts the device again. A save that could not be set aside starts nothing and says why.
	/// </summary>
	private void ReplaceChosen(Fable3SaveReplace replacing)
	{
		var failures = new List<string>();
		foreach (int index in replacing.Chosen)
		{
			string name = replacing.Saves[index].Name;
			string? aside = Engine_SaveMigration.SetAside(Refii.Core.Engine_AppRoot.SaveDirectory,
				Refii.Core.Engine_Title.Fable3.TitleId, name, Engine_SaveMigration.OverwrittenLabel, out string error);
			if (aside is null)
			{
				failures.Add($"{name}: {error}");
				GD.PushError($"[{LogTag}] replace a save: {name} NOT set aside — {error}");
			}
			else
			{
				GD.Print($"[{LogTag}] replace a save: {name} set aside to Older saves/{Engine_SaveMigration.OverwrittenLabel} as {aside}");
			}
		}

		if (failures.Count != 0)
		{
			replacing.Failure = Engine_OwnWords.Say("REFII_F3_SAVES_SET_ASIDE_FAILED", string.Join("\n", failures));
			return;
		}

		_replace = null;
		GD.Print($"[{LogTag}] replace a save: the game's own YES starts the new game");
		Act(Fable3BoxAnswers.ActionA);
	}
}
