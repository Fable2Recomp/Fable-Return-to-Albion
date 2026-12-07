namespace Refii.Tests.Titles;

using System.Collections.Generic;
using GdUnit4;
using static GdUnit4.Assertions;
using Refii.Text;
using Refii.Titles.Fable3;
using Refii.Ui;

/// <summary>
/// Fable 3's host options driver (Fable3HostOptions), its pure rules: which click is A on a row,
/// and the prompts each kind of page offers.
/// </summary>
[TestSuite]
public class Fable3HostOptionsTests
{
	[TestCase]
	public void AnOpenerOpensOnTheFirstClick()
	{
		AssertThat(Fable3HostOptions.ClickAccepts(rowsTakeAccept: true, onCursor: false, choices: 1)).IsTrue();
		AssertThat(Fable3HostOptions.ClickAccepts(rowsTakeAccept: true, onCursor: true, choices: 1)).IsTrue();
	}

	[TestCase]
	public void ARebindRowTakesTheFirstClickAsThePickAndTheSecondAsA()
	{
		AssertThat(Fable3HostOptions.ClickAccepts(rowsTakeAccept: true, onCursor: false, choices: 5)).IsFalse();
		AssertThat(Fable3HostOptions.ClickAccepts(rowsTakeAccept: true, onCursor: true, choices: 5)).IsTrue();
	}

	/// <summary>A value page (the Display rows, the weather, a mod's settings) keeps A as its save: no click is A.</summary>
	[TestCase]
	public void AValuePagesClickNeverAccepts()
	{
		AssertThat(Fable3HostOptions.ClickAccepts(rowsTakeAccept: false, onCursor: true, choices: 5)).IsFalse();
		AssertThat(Fable3HostOptions.ClickAccepts(rowsTakeAccept: false, onCursor: false, choices: 1)).IsFalse();
		AssertThat(Fable3HostOptions.ClickAccepts(rowsTakeAccept: false, onCursor: true, choices: 1)).IsFalse();
	}

	[TestCase]
	public void ThePromptsFollowThePagesKind()
	{
		AssertThat(Spell(Fable3HostOptions.Prompts(rowsTakeAccept: true, commits: false))).IsEqual("A REFII_OPEN, B REFII_BACK");
		AssertThat(Spell(Fable3HostOptions.Prompts(rowsTakeAccept: true, commits: true))).IsEqual("A REFII_CHANGE, X REFII_SAVE, B REFII_BACK");
		AssertThat(Spell(Fable3HostOptions.Prompts(rowsTakeAccept: false, commits: true))).IsEqual("A REFII_SAVE, B REFII_BACK");
		AssertThat(Fable3HostOptions.CommitButton).IsEqual("X");
	}

	/// <summary>Every prompt word is one of ours, stated in every shipped language.</summary>
	[TestCase]
	public void EveryPromptWordIsStatedInEveryLanguage()
	{
		foreach (bool rows in new[] { false, true })
		{
			foreach (bool commits in new[] { false, true })
			{
				foreach ((string _, string word) in Fable3HostOptions.Prompts(rows, commits))
				{
					foreach (string culture in Engine_OwnWords.Cultures)
					{
						AssertThat(string.IsNullOrWhiteSpace(Engine_OwnWords.Shared.Get(word, culture))).OverrideFailureMessage(word + " [" + culture + "]").IsFalse();
					}
				}
			}
		}

		AssertThat(Engine_OwnWords.Shared.Get("REFII_CHANGE", "en-uk")).IsEqual("Change");
		AssertThat(Engine_OwnWords.Shared.Get("REFII_CHANGE", "de-de")).IsEqual("Ändern");
		AssertThat(Engine_OwnWords.Shared.Get("REFII_CHANGE", "sk-sk")).IsEqual("Změnit");
	}

	/// <summary>
	/// B on a page pushed over another (Controller and Keyboard over the settings hub) leaves the hub open with
	/// the hub's indices: its rows are the hub's. Composed from the page left, the hub's four indices
	/// were read for seven rows (IndexOutOfRangeException in Compose, run 11).
	/// </summary>
	[TestCase]
	public void TheRowsAreTheOpenPagesWithItsOwnIndices()
	{
		var hub = new Page("hub", 4, takesAccept: true);
		var controls = new Page("controls", 7, takesAccept: true);
		string[] lines = Fable3HostOptions.RowLines(hub, hub.Read(), -1, string.Empty);
		AssertThat(lines.Length).IsEqual(4);
		AssertThat(lines[3]).IsEqual("hub 3    3 X");
		AssertThrown(() => Fable3HostOptions.RowLines(controls, hub.Read(), -1, string.Empty))
			.IsInstanceOf<System.ArgumentException>();
	}

	[TestCase]
	public void TheListeningRowShowsTheListeningCaption()
	{
		var page = new Page("controls", 3, takesAccept: false);
		string[] lines = Fable3HostOptions.RowLines(page, new[] { 0, 1, 2 }, 1, "Press");
		AssertThat(lines[0]).IsEqual("controls 0    0");
		AssertThat(lines[1]).IsEqual("controls 1    Press");
		AssertThat(lines[2]).IsEqual("controls 2    2");
	}

	private sealed class Page : Engine_UiHostOptionsPage
	{
		private readonly string _name;
		private readonly int _rows;
		private readonly bool _takesAccept;

		public Page(string name, int rows, bool takesAccept)
		{
			_name = name;
			_rows = rows;
			_takesAccept = takesAccept;
		}

		public override string Name => _name;

		public override string Title => _name;

		public override int Count => _rows;

		public override bool RowsTakeAccept => _takesAccept;

		public override string RowTitle(int row) => _name + " " + row;

		public override int Choices(int row) => 5;

		public override string Caption(int row, int index) => index.ToString(System.Globalization.CultureInfo.InvariantCulture);

		public override string Caption(int row, int index, string commitButton) => Caption(row, index) + " " + commitButton;

		public override int[] Read()
		{
			var indices = new int[_rows];
			for (int i = 0; i < _rows; i++)
			{
				indices[i] = i;
			}

			return indices;
		}
	}

	private static string Spell(IReadOnlyList<(string Button, string Word)> prompts)
	{
		var parts = new List<string>();
		foreach ((string button, string word) in prompts)
		{
			parts.Add(button + " " + word);
		}

		return string.Join(", ", parts);
	}
}
