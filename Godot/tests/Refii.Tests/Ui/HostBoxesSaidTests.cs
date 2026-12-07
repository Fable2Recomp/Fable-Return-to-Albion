namespace Refii.Tests.Ui;

using GdUnit4;
using static GdUnit4.Assertions;
using Refii.Ui;

/// <summary>
/// A host box raised with its title and text apart keeps the one body every presenter reads
/// (<see cref="Engine_UiHostBoxes.Question"/> / <see cref="Engine_UiHostBoxes.Notice"/>): the join is the
/// one the system boxes and the mod boxes already made, so Fable 2's paper box reads the same words.
/// </summary>
[TestSuite]
public class HostBoxesSaidTests
{
	private static string Record(params string[] fields) => string.Join(Engine_UiSystemBoxes.Separator, fields);

	[TestCase]
	public void TheJoinedBodyIsTheSystemBoxesAndModBoxesBody()
	{
		foreach ((string title, string text) in new[]
		{
			("No free save slots", "You have used all 5 save slots."), (string.Empty, "Body"), ("Title", string.Empty),
			(string.Empty, string.Empty), ("A notice from a mod", "Line one\nLine two"),
		})
		{
			Engine_UiSystemBoxes.Box box = Engine_UiSystemBoxes.Parse(Record("7", "0", "0", "0", "2", title, text, "Yes", "No"))!;
			AssertThat(Engine_UiHostBoxes.Joined(title, text)).IsEqual(Engine_UiSystemBoxes.Body(box));
			AssertThat(Engine_UiHostBoxes.Joined(title, text)).IsEqual(Engine_UiModRequest.Body(title, text));
		}

		AssertThat(Engine_UiHostBoxes.Joined("T", "X")).IsEqual("T\n\nX");
	}
}
