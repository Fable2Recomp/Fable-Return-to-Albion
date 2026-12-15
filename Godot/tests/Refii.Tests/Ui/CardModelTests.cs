namespace Refii.Tests.Ui;

using System.Collections.Generic;
using GdUnit4;
using static GdUnit4.Assertions;
using Refii.Core;
using Refii.Ui;
using Refii.Titles.Fable2;

/// <summary>
/// Fable 2's small cards on the card template: each card's layout against its template record, and
/// what the card model shows from its sources — the provider's channels and the guest's registries.
/// Pure model code — no Godot node is built.
/// </summary>
[TestSuite]
public class CardModelTests
{
	private static Engine_UiCardModel.Piece PieceOf(Engine_UiCardLayout layout, Engine_UiCardModel model, string art)
	{
		for (int i = 0; i < layout.Pieces.Count; ++i)
		{
			if (layout.Pieces[i].Art == art)
			{
				return model.Pieces[i];
			}
		}

		throw new KeyNotFoundException(art);
	}

	private static Engine_UiCardModel.Part PartOf(
		Engine_UiCardLayout layout, Engine_UiCardModel model, string art, string name)
	{
		for (int i = 0; i < layout.Pieces.Count; ++i)
		{
			if (layout.Pieces[i].Art != art)
			{
				continue;
			}

			for (int p = 0; p < layout.Pieces[i].Parts.Count; ++p)
			{
				if (layout.Pieces[i].Parts[p].Name == name)
				{
					return model.Pieces[i].Parts[p];
				}
			}
		}

		throw new KeyNotFoundException($"{art}/{name}");
	}

	[TestCase]
	public void EveryCardStandsOnItsRecordsPresentationAndKeepsOnlyItsPaper()
	{
		Engine_UiTemplateSet authored = Fable2UiTemplates.AuthoredDefaults();
		foreach ((uint screen, string paper) in new (uint, string)[]
		{
			(5, "PaperBackground"), (7, "Paper"), (11, "paperbox"), (12, "Component"),
		})
		{
			Engine_UiCardLayout? layout = Fable2CardLayouts.For(screen);
			AssertThat(layout).IsNotNull();
			Engine_UiScreenTemplate record = authored.Screens[screen];
			AssertThat(layout!.Presentation).IsEqual(record.Presentation);
			AssertThat(record.ChromeUnits).ContainsExactly(paper);
			AssertThat(record.OwnedElsewhere.Count).IsGreater(0);
		}

		foreach (uint screen in new uint[] { 13, 21, 29 })
		{
			AssertThat(Fable2CardLayouts.For(screen)).IsNull();
		}
	}

	/// <summary>
	/// The received-item card is a box card: no book, no chrome, its two sides placed by the template at
	/// `receiveitemsscreen.bgf`'s numbers (`Layer` carries no transform), front first.
	/// </summary>
	[TestCase]
	public void TheReceivedItemCardPlacesItsTwoSidesAtTheFilesNumbers()
	{
		Engine_UiScreenTemplate record = Fable2UiTemplates.AuthoredDefaults().Screens[8];
		Engine_UiCardLayout? layout = Fable2CardLayouts.For(8);
		AssertThat(layout).IsNotNull();
		AssertThat(layout!.Presentation).IsEqual(record.BoxPresentation);
		AssertThat(record.ChromeUnits.Count).IsEqual(0);
		AssertThat(layout.Pieces.Count).IsEqual(2);
		AssertThat(layout.Pieces[0].Art).IsEqual("Foreground");
		AssertThat(layout.Pieces[0].X).IsEqual(0f);
		AssertThat(layout.Pieces[0].Y).IsEqual(0f);
		AssertThat(layout.Pieces[1].Art).IsEqual("CardBack");
		AssertThat(layout.Pieces[1].Y).IsEqual(-2.88672f);
		AssertThat(layout.Pieces[1].Z).IsEqual(0f);
	}

	[TestCase]
	public void TheVillagerCardKeepsItsMetersAndButtonsAndHandsEveryPieceToTheCard()
	{
		Engine_UiScreenTemplate record = Fable2UiTemplates.AuthoredDefaults().Screens[10];
		Engine_UiCardLayout? layout = Fable2CardLayouts.For(10);
		AssertThat(layout).IsNotNull();
		AssertThat(layout!.Presentation).IsEqual(record.Presentation);
		AssertThat(record.ChromeUnits).ContainsExactly("elements");

		// Every piece the card draws is suppressed in the book, and nothing else is.
		var pieces = new List<string>();
		foreach (Engine_UiCardPiece piece in layout.Pieces)
		{
			pieces.Add(piece.Art);
		}

		var owned = new List<string>(record.OwnedElsewhere);
		pieces.Sort(System.StringComparer.Ordinal);
		owned.Sort(System.StringComparer.Ordinal);
		AssertThat(string.Join("|", owned)).IsEqual(string.Join("|", pieces));
		foreach (string kept in new[] { "elements.sliders", "elements.buttons", "elements.paperbox" })
		{
			AssertThat(owned.Contains(kept)).IsFalse();
		}
	}

	[TestCase]
	public void TheVillagerCardIsTheQueryRegistryStatements()
	{
		Engine_UiCardLayout layout = Fable2CardLayouts.Villager;
		uint name = Engine_GameHash.Fnv1("QueryName");
		uint row = Engine_GameHash.Fnv1("QueryLikes3");
		Engine_UiCardModel model = Engine_UiCardModel.Of(layout, new Engine_UiCardStatements
		{
			RegistryText = hash => hash == name ? "Hal" : hash == row ? string.Empty : null,
		});

		AssertThat(PartOf(layout, model, "elements.character", string.Empty).Text).IsEqual("Hal");

		// An unused row is published empty (`sub_826CDB88`), never left to the file's placeholder.
		AssertThat(PartOf(layout, model, "elements.Likes3", string.Empty).Text).IsEqual(string.Empty);
		AssertThat(PartOf(layout, model, "elements.Opinion", string.Empty).Text).IsNull();

		// The pieces stand at the file's numbers, in `elements`' frame.
		Engine_UiCardModel.Piece likes2 = PieceOf(layout, model, "elements.Likes2");
		AssertThat(likes2.X).IsEqual(-118f);
		AssertThat(likes2.Y).IsEqual(85f);
		AssertThat(PieceOf(layout, model, "elements.line4").Y).IsEqual(-19f);
	}

	[TestCase]
	public void TheMiniGameRowsShowWhatTheProviderClaims()
	{
		Engine_UiCardLayout layout = Fable2CardLayouts.MiniGame;
		Engine_UiCardModel model = Engine_UiCardModel.Of(layout, new Engine_UiCardStatements
		{
			Values = new Dictionary<string, string>
			{
				["Title"] = "Fist Fight",
				["Amounts.Amount1.Name"] = "Gold",
				["Amounts.Amount1.Amount"] = "120",
			},
			Slides = new Dictionary<string, int> { ["Amounts.Amount1"] = 2, ["Amounts.Amount2"] = 1 },
		});

		AssertThat(PartOf(layout, model, "Component.Title", string.Empty).Text).IsEqual("Fist Fight");
		AssertThat(PartOf(layout, model, "Amounts.Amount1", "Name").Text).IsEqual("Gold");
		AssertThat(PartOf(layout, model, "Amounts.Amount1", "Amount").Shown).IsEqual(true);
		AssertThat(PartOf(layout, model, "Amounts.Amount2", "Name").Shown).IsEqual(false);

		// Unstated, a row rests on the file's `Off`.
		AssertThat(PartOf(layout, model, "Amounts.Amount5", "Amount").Shown).IsEqual(false);

		// The rows stand at the file's numbers: `Amounts` at y -36, row 3 at y 51.
		Engine_UiCardModel.Piece third = PieceOf(layout, model, "Amounts.Amount3");
		AssertThat(third.X).IsEqual(-237f);
		AssertThat(third.Y).IsEqual(15f);
	}

	[TestCase]
	public void WithoutTheProviderTheRegistryStates()
	{
		Engine_UiCardLayout layout = Fable2CardLayouts.MiniGame;
		uint title = Engine_GameHash.Fnv1("MiniGameTitle");
		uint toggle = Engine_GameHash.Fnv1("MiniGameAmount2");
		Engine_UiCardModel model = Engine_UiCardModel.Of(layout, new Engine_UiCardStatements
		{
			RegistryText = hash => hash == title ? "Chicken Kicking" : null,
			RegistrySlide = (registry, hash) => registry == Engine_UiCardModel.ToggleRegistry && hash == toggle ? 2 : null,
		});

		AssertThat(PartOf(layout, model, "Component.Title", string.Empty).Text).IsEqual("Chicken Kicking");
		AssertThat(PartOf(layout, model, "Amounts.Amount2", "Name").Shown).IsEqual(true);
		AssertThat(PartOf(layout, model, "Amounts.Amount1", "Name").Shown).IsEqual(false);
	}

	[TestCase]
	public void TheQuestCardTakesItsTypesPoseAndTheStatedSwitches()
	{
		Engine_UiCardLayout layout = Fable2CardLayouts.QuestBox;
		Engine_UiCardModel model = Engine_UiCardModel.Of(layout, new Engine_UiCardStatements
		{
			Values = new Dictionary<string, string> { ["elements.DetailsGroup.NameAmount"] = "Hal" },
			Active = new Dictionary<string, bool>
			{
				["elements.Remember"] = true, ["elements.Condition1"] = true, ["elements.Condition2"] = false,
			},
			Slides = new Dictionary<string, int> { ["#0"] = 2, ["elements.Stars"] = 3 + 5 },
		});

		AssertThat(model.Variant).IsEqual(2);
		Engine_UiCardModel.Piece title = PieceOf(layout, model, "elements.QuestTitle");
		AssertThat(title.Y).IsEqual(270f);
		AssertThat(title.Tag).IsEqual("TEXT_QUEST_QR_CARDS_HIT_CONTRACT_NAME");
		AssertThat(PieceOf(layout, model, "elements.QuestDescription").Box).IsEqual((0.55f, 0.14f));
		AssertThat(PieceOf(layout, model, "elements.Remember").Shown).IsTrue();
		AssertThat(PieceOf(layout, model, "elements.Condition2").Shown).IsFalse();
		Engine_UiCardModel.Piece name = PieceOf(layout, model, "DetailsGroup.NameAmount");
		AssertThat(name.Shown).IsTrue();
		AssertThat(name.Y).IsEqual(114f);
		AssertThat(name.Parts[0].Text).IsEqual("Hal");
		AssertThat(PieceOf(layout, model, "DetailsGroup.Appearance").Shown).IsFalse();

		// Risk 3, stated as slide 8: three stars, none empty.
		AssertThat(PartOf(layout, model, "elements.Stars", "staron3").Shown).IsEqual(true);
		AssertThat(PartOf(layout, model, "elements.Stars", "staron4").Shown).IsEqual(false);
		AssertThat(PartOf(layout, model, "elements.Stars", "staroff5").Shown).IsEqual(false);
	}

	[TestCase]
	public void AnUnstatedQuestCardRestsOnTheFilesFirstType()
	{
		Engine_UiCardLayout layout = Fable2CardLayouts.QuestBox;
		Engine_UiCardModel model = Engine_UiCardModel.Of(layout, default);

		AssertThat(model.Variant).IsEqual(1);
		AssertThat(PieceOf(layout, model, "elements.QuestDescription2").Shown).IsTrue();
		AssertThat(PieceOf(layout, model, "elements.Remember").Shown).IsFalse();

		// The file's first star slide: one star, four empty.
		AssertThat(PartOf(layout, model, "elements.Stars", "staron1").Shown).IsEqual(true);
		AssertThat(PartOf(layout, model, "elements.Stars", "staroff2").Shown).IsEqual(true);
		AssertThat(PartOf(layout, model, "elements.Stars", "staroff1").Shown).IsEqual(false);
	}

	[TestCase]
	public void TheInfoCardTakesTheProvidersOpacitiesAndSwitches()
	{
		Engine_UiCardLayout layout = Fable2CardLayouts.InfoCard;
		Engine_UiCardModel model = Engine_UiCardModel.Of(layout, new Engine_UiCardStatements
		{
			Values = new Dictionary<string, string> { ["Paper.Text"] = "Uploading", ["Paper.Info"] = "Help" },
			Active = new Dictionary<string, bool> { ["Paper.Accept"] = false, ["Paper.Info"] = true, ["Paper.abyx"] = true },
			Opacities = new Dictionary<string, float> { ["Paper.HoldButton"] = 1f, ["Paper.HoldButton.HoldMeter"] = 0f },
		});

		AssertThat(PartOf(layout, model, "Paper.Text", string.Empty).Text).IsEqual("Uploading");
		AssertThat(PieceOf(layout, model, "Paper.Accept").Shown).IsFalse();
		AssertThat(PieceOf(layout, model, "Paper.Info").Shown).IsTrue();
		AssertThat(PartOf(layout, model, "Paper.HoldButton", string.Empty).Opacity).IsEqual(1f);
		AssertThat(PartOf(layout, model, "Paper.HoldButton", "HoldMeter").Opacity).IsEqual(0f);

		// Unstated, the title keeps its authored text.
		AssertThat(PartOf(layout, model, "Paper.Title", string.Empty).Text).IsNull();
	}

	[TestCase]
	public void TheQuestCompletionIsTheEpiloguesRegistryStatements()
	{
		Engine_UiCardLayout layout = Fable2CardLayouts.QuestCompletion;
		uint renown = Engine_GameHash.Fnv1("EpilogueRenownAmt");
		uint item = Engine_GameHash.Fnv1("EpilogueItem1");
		uint image = Engine_GameHash.Fnv1("EpilogueImage");
		Engine_UiCardModel model = Engine_UiCardModel.Of(layout, new Engine_UiCardStatements
		{
			RegistryText = hash => hash == renown ? "250" : hash == item ? "Cutlass" : null,
			RegistrySlide = (registry, hash) => registry == Engine_UiCardModel.ToggleRegistry && hash == item ? 2 : null,
			RegistryImage = hash => hash == image ? 0xFFFF0001u : null,
		});

		AssertThat(PartOf(layout, model, "elements.Points", string.Empty).Text).IsEqual("250");
		AssertThat(PartOf(layout, model, "elements.Bullet1", "item").Text).IsEqual("Cutlass");
		AssertThat(PartOf(layout, model, "elements.Bullet1", "motifs").Shown).IsEqual(true);
		AssertThat(PartOf(layout, model, "elements.Bullet2", "item").Shown).IsEqual(false);
		AssertThat(PartOf(layout, model, "elements.Image", string.Empty).Image).IsEqual(0xFFFF0001u);
	}

	[TestCase]
	public void TheCreditsRollInTheTitlesLineStyle()
	{
		var credits = new List<string> { "Lionhead Studios", "Peter Molyneux" };
		List<Engine_UiCreditsRoll.Line> lines = Engine_UiCreditsRoll.Roll(1.0, credits, Fable2CardLayouts.Credits);

		AssertThat(lines.Count).IsGreater(0);
		AssertThat(lines[0].Text).IsEqual("Lionhead Studios");
		AssertThat(lines[0].At.X).IsEqual(0f);
		AssertThat(lines[0].Size).IsEqual(18);
		AssertThat(lines[0].Colour).IsEqual(new Godot.Color(1f, 1f, 1f));
	}
}
