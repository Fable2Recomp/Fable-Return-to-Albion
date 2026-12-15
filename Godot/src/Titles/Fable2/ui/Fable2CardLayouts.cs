using System.Collections.Generic;

namespace Refii.Titles.Fable2;

using Refii.Ui;

/// <summary>
/// Fable 2's small cards on the card template (<see cref="Engine_UiCardView"/>): each card's pieces,
/// cloned from its own .bgf as art and stood at the file's authored numbers, so the look is unchanged.
/// A piece's numbers are in its card's frame (the element the card's pieces hang under); a slide that
/// moves a piece is a variant pose, at the slide's numbers. The paper stays the book's.
/// </summary>
public static class Fable2CardLayouts
{
	/// <summary>A toggle's `On` slide (`lhGuiRegistry_SetToggle` enters 2 for on, 1 for off).</summary>
	private static readonly int[] On = { 2 };

	/// <summary>The `DetailsGroup` pieces, labels then amounts.</summary>
	private static readonly string[] Details =
	{
		"Occupation", "Appearance", "Features", "Whereabouts", "Name", "Reason",
		"OccupationAmount", "AppearanceAmount", "FeaturesAmount", "NameAmount", "WhereaboutsAmount", "ReasonAmount",
	};

	/// <summary>The card standing on <paramref name="screenId"/>'s book, or null.</summary>
	public static Engine_UiCardLayout? For(uint screenId) => screenId switch
	{
		5 => QuestBox,
		7 => InfoCard,
		8 => ReceivedItem,
		10 => Villager,
		11 => MiniGame,
		12 => QuestCompletion,
		_ => null,
	};

	/// <summary>
	/// The end credits' lines (screen 29): the style of `creditsscreen.bgf`'s 24 `Text` slots, all
	/// authored alike — x 0, maiandra 18, white (Engine_UiCreditsRoll draws them).
	/// </summary>
	public static readonly Engine_UiCreditsRoll.LineStyle Credits = new(0f, 18, new Godot.Color(1f, 1f, 1f));

	/// <summary>
	/// The received-item card (screen 8, `receiveitemsscreen`): a BOX card with no book, whose two sides
	/// the box view draws, flips and clips (Engine_UiReceiveItems); this places them, front then back, at
	/// the file's numbers under `Layer` (identity): `Foreground` (0, 0, 0), `CardBack` (0, -2.88672, 0).
	/// </summary>
	public static readonly Engine_UiCardLayout ReceivedItem = new()
	{
		Presentation = "receiveitemsscreen",
		Pieces = new Engine_UiCardPiece[]
		{
			new() { Art = "Foreground" },
			new() { Art = "CardBack", Y = -2.88672f },
		},
	};

	private static string Row(int row) => "Amounts.Amount" + row.ToString(System.Globalization.CultureInfo.InvariantCulture);

	/// <summary>
	/// The minigame tally (screen 11, `minigamecompleted`), in `Component`'s frame (0, -14): the title,
	/// the Done prompt, the motif and five rows. A row's texts show on its `On` slide (2), stated by the
	/// `minigame` provider, else by the `MiniGameAmount{n}` toggle; `Off` (1) is the file's rest.
	/// </summary>
	public static readonly Engine_UiCardLayout MiniGame = new()
	{
		Presentation = "minigamecompleted",
		Y = -14f,
		Pieces = MiniGamePieces(),
	};

	private static List<Engine_UiCardPiece> MiniGamePieces()
	{
		var pieces = new List<Engine_UiCardPiece>
		{
			new() { Art = "Component.Motif", Y = -54f, Z = -1f },
			new()
			{
				Art = "Component.Title", Y = 198f, Z = -1f,
				Parts = new[] { new Engine_UiCardPart { Value = "Title", Registry = "MiniGameTitle" } },
			},
			new()
			{
				Art = "Component.Select", X = 201f, Y = -148f,
				Parts = new[] { new Engine_UiCardPart { Name = "Select", Value = "Select.Select", Registry = "MiniGameButton" } },
			},
		};

		// `Amounts` stands at (0, -36, -1); its rows at x -237, every 30 down from y 111.
		float[] rows = { 111f, 81f, 51f, 21f, -9f };
		for (int i = 0; i < rows.Length; ++i)
		{
			string row = Row(i + 1);
			string n = (i + 1).ToString(System.Globalization.CultureInfo.InvariantCulture);
			pieces.Add(new Engine_UiCardPiece
			{
				Art = row, X = -237f, Y = -36f + rows[i], Z = -1f,
				Parts = new[]
				{
					new Engine_UiCardPart
					{
						Name = "Name", Value = row + ".Name", Registry = "MiniGameName" + n,
						Slide = row, Toggle = "MiniGameAmount" + n, ShownOn = On,
					},
					new Engine_UiCardPart
					{
						Name = "Amount", Value = row + ".Amount", Registry = "MiniGameAmount" + n,
						Slide = row, Toggle = "MiniGameAmount" + n, ShownOn = On,
					},
				},
			});
		}

		return pieces;
	}

	/// <summary>
	/// The info card (screen 7, `displaybox`'s `Paper`), in `Paper`'s frame, whose root slide 7 fades it
	/// in: the text, title, accept and info captions, the hold button and the Y/X glyph — each as the
	/// `infocard` provider states it from the class's Open.
	/// </summary>
	public static readonly Engine_UiCardLayout InfoCard = new()
	{
		Presentation = "displaybox",
		Stand = "Paper",
		Pieces = new Engine_UiCardPiece[]
		{
			new()
			{
				Art = "Paper.HoldButton", X = 288f, Y = -227f,
				Parts = new[]
				{
					new Engine_UiCardPart { Fade = "Paper.HoldButton" },
					new Engine_UiCardPart { Name = "HoldMeter", Fade = "Paper.HoldButton.HoldMeter" },
				},
			},
			new()
			{
				Art = "Paper.abyx", X = 290f, Y = -162f, Z = -1f,
				Parts = new[] { new Engine_UiCardPart { Switch = "Paper.abyx" } },
			},
			new()
			{
				Art = "Paper.Text", X = -73f, Y = -186f, Z = -1f,
				Parts = new[] { new Engine_UiCardPart { Value = "Paper.Text" } },
			},
			new()
			{
				Art = "Paper.Accept", X = 253f, Y = -214f, Z = -1f,
				Parts = new[] { new Engine_UiCardPart { Value = "Paper.Accept", Switch = "Paper.Accept" } },
			},
			new()
			{
				Art = "Paper.Info", X = 253f, Y = -147f, Z = -1f,
				Parts = new[] { new Engine_UiCardPart { Value = "Paper.Info", Switch = "Paper.Info" } },
			},
			new()
			{
				Art = "Paper.Title", Y = -84f, Z = -1f,
				Parts = new[] { new Engine_UiCardPart { Value = "Paper.Title" } },
			},
		},
	};

	/// <summary>
	/// The quest completion (screen 12, `questcompletion`), in `elements`' frame: every string, both
	/// bullets and the picture are the epilogue's registry statements (`ShowEpilogueScreen`,
	/// `SetGoldRewardInEpilogue`, `AddItemRewardToEpilogueScreen`); a bullet shows on its toggle's `On`.
	/// </summary>
	public static readonly Engine_UiCardLayout QuestCompletion = new()
	{
		Presentation = "questcompletion",
		Pieces = new Engine_UiCardPiece[]
		{
			new() { Art = "elements.frame2", X = -153f, Y = 16f, Z = -1f },
			new() { Art = "elements.leaf", X = 127f, Y = 234f },
			new()
			{
				Art = "elements.Image", X = -3f, Y = -124f,
				Parts = new[] { new Engine_UiCardPart { Image = "EpilogueImage" } },
			},
			Bullet(1, -45f),
			Bullet(2, -75f),
			new()
			{
				Art = "elements.Buttons", X = 31f, Y = -6f,
				Parts = new[] { new Engine_UiCardPart { Name = "Text", Registry = "EpilogueButton" } },
			},
			Said("elements.QuestTitle", 0f, 252f, "EpilogueTitle"),
			Said("elements.QuestDescription", 0f, 225f, "EpilogueDescription"),
			Said("elements.Reward", 0f, 92f, "EpilogueReward"),
			Said("elements.RenownPoints", -195f, 60f, "EpilogueRenown"),
			Said("elements.Points", 186f, 60f, "EpilogueRenownAmt"),
		},
	};

	private static Engine_UiCardPiece Bullet(int n, float y)
	{
		string item = "EpilogueItem" + n.ToString(System.Globalization.CultureInfo.InvariantCulture);
		return new Engine_UiCardPiece
		{
			Art = "elements.Bullet" + n.ToString(System.Globalization.CultureInfo.InvariantCulture), X = -190f, Y = y,
			Parts = new[]
			{
				new Engine_UiCardPart { Name = "motifs", Toggle = item, ShownOn = On },
				new Engine_UiCardPart { Name = "item", Registry = item, Toggle = item, ShownOn = On },
			},
		};
	}

	/// <summary>
	/// The villager card (screen 10, `queryscreen`), in `elements`' frame, whose Intro and Outro fade
	/// it: the name, description, opinion heading, likes and dislikes headings, their rows and the two
	/// rules. Every text is the TextName registry statement the card's fill publishes by name
	/// (`sub_826CCC88` → `sub_826CCDB0`, `sub_826CD3A0`, `sub_826CDB88`; an unused row publishes "").
	/// The paper, the three meters (`MeterName`, scrubbed on the book's own timelines) and `buttons`
	/// (its slide the guest's told `GoToSlide`) stay the book's.
	/// </summary>
	public static readonly Engine_UiCardLayout Villager = new()
	{
		Presentation = "queryscreen",
		Stand = "elements",
		Pieces = new Engine_UiCardPiece[]
		{
			new() { Art = "elements.line2", X = -2f, Y = 118f },
			new() { Art = "elements.line4", X = -2f, Y = -19f },
			Said("elements.character", 0f, 236f, "QueryName"),
			Said("elements.characterdescription", 0f, 218f, "QueryDesc"),
			Said("elements.Likes", 0f, 139f, "QueryLikes"),
			Said("elements.LikesType1", -130f, 115f, "QueryLikesType1"),
			Said("elements.Likes1", -118f, 115f, "QueryLikes1"),
			Said("elements.LikesType2", -130f, 85f, "QueryLikesType2"),
			Said("elements.Likes2", -118f, 85f, "QueryLikes2"),
			Said("elements.LikesType3", -130f, 55f, "QueryLikesType3"),
			Said("elements.Likes3", -118f, 55f, "QueryLikes3"),
			Said("elements.Dislikes", 0f, 5f, "QueryDislikes"),
			Said("elements.DislikesType1", -130f, -23f, "QueryDislikesType1"),
			Said("elements.Dislikes1", -118f, -23f, "QueryDislikes1"),
			Said("elements.Opinion", 0f, -72f, "QueryOpinion"),
		},
	};

	private static Engine_UiCardPiece Said(string art, float x, float y, string registry) => new()
	{
		Art = art, X = x, Y = y,
		Parts = new[] { new Engine_UiCardPart { Registry = registry } },
	};

	/// <summary>
	/// The quest card (screen 5, `questrepeatable`), in `elements`' frame (z -50), stated by the box's
	/// Open through the `questbox` provider. The card's type is the root slide (`#0`): 1 SlaveTrader,
	/// 2 Assassination, 3 CreatureHunter, 4 SlaveRescue, each placing, showing and retitling the pieces
	/// as the slide does; `DetailsGroup` is folded into its children's numbers (it stands at y 24 on 2,
	/// 0 elsewhere). The stars are `elements.Stars`' slide: 1..5 "N star" with the rest shown empty,
	/// 6..10 N stars alone (the provider states risk + 5).
	/// </summary>
	public static readonly Engine_UiCardLayout QuestBox = new()
	{
		Presentation = "questrepeatable",
		Z = -50f,
		VariantSlide = "#0",
		RestVariant = 1,
		Pieces = new Engine_UiCardPiece[]
		{
			new() { Art = "elements.Buttons", X = 184f, Y = -13f },
			new() { Art = "elements.QuestTitle", Y = 276f, Parts = new[] { new Engine_UiCardPart() } },
			new()
			{
				Art = "elements.QuestDescription", X = -290f, Y = 159f, Box = (0.6f, 0.22f),
				Parts = new[] { new Engine_UiCardPart { Value = "elements.QuestDescription" } },
			},
			new() { Art = "elements.QuestDescription2", X = -290f, Y = 124f, Shown = false },
			new() { Art = "elements.RiskLevel", Y = -152f },
			new() { Art = "elements.Stars", Parts = Stars() },
			new()
			{
				Art = "elements.Remember", X = -290f, Y = -26f, Shown = false,
				Parts = new[] { new Engine_UiCardPart { Switch = "elements.Remember" } },
			},
			Condition(1, -128f),
			Condition(2, -124f),
			Detail("Occupation", 0f, 62f),
			Detail("Appearance", 0f, 32f),
			Detail("Features", 0f, 2f),
			Detail("Whereabouts", 0f, -30f),
			Detail("Name", -20f, 90f),
			Detail("Reason", 0f, -56f),
			Detail("OccupationAmount", 10f, 62f),
			Detail("AppearanceAmount", 10f, 32f),
			Detail("FeaturesAmount", 10f, 2f),
			Detail("NameAmount", -10f, 90f),
			Detail("WhereaboutsAmount", 10f, -28f),
			Detail("ReasonAmount", 10f, -56f, (0.3f, 0.18f)),
		},
		Variants = new Dictionary<int, IReadOnlyDictionary<string, Engine_UiCardPose>>
		{
			[1] = new Dictionary<string, Engine_UiCardPose>
			{
				["elements.QuestTitle"] = new(0f, 253f, Tag: "TEXT_QUEST_QR_CARDS_SLAVECAPTURE_DETAILS"),
				["elements.QuestDescription"] = new(-290f, 203f, Box: (0.6f, 0.22f)),
				["elements.QuestDescription2"] = new(Shown: true),
				["elements.RiskLevel"] = new(0f, -152f),
				["elements.Stars"] = new(12f, -152f),
				["elements.Remember"] = new(-290f, -26f, false),
				["elements.Condition1"] = new(-290f, -128f, false),
				["elements.Condition2"] = new(-290f, -124f, false),
				["DetailsGroup.Occupation"] = new(0f, -10f, true),
				["DetailsGroup.Appearance"] = new(0f, -40f, true),
				["DetailsGroup.Features"] = new(-0.11f, -70f, true),
				["DetailsGroup.Whereabouts"] = new(0f, -30f, false),
				["DetailsGroup.Name"] = new(Shown: false),
				["DetailsGroup.Reason"] = new(0f, -56f, false),
				["DetailsGroup.OccupationAmount"] = new(10f, -10f, true),
				["DetailsGroup.AppearanceAmount"] = new(10f, -40f, true),
				["DetailsGroup.FeaturesAmount"] = new(10f, -70f, true),
				["DetailsGroup.NameAmount"] = new(Shown: false),
				["DetailsGroup.WhereaboutsAmount"] = new(10f, -28f, false),
				["DetailsGroup.ReasonAmount"] = new(10f, -56f, false, Box: (0.3f, 0.18f)),
			},
			[2] = new Dictionary<string, Engine_UiCardPose>
			{
				["elements.QuestTitle"] = new(0f, 270f, Tag: "TEXT_QUEST_QR_CARDS_HIT_CONTRACT_NAME"),
				["elements.QuestDescription"] = new(-269f, 231f, Box: (0.55f, 0.14f)),
				["elements.QuestDescription2"] = new(Shown: false),
				["elements.RiskLevel"] = new(0f, -210f),
				["elements.Stars"] = new(12f, -210f),
				["elements.Remember"] = new(-333f, -76f, true),
				["elements.Condition1"] = new(-320f, -88f, true),
				["elements.Condition2"] = new(-320f, -135f, true),
				["DetailsGroup.Occupation"] = new(-20f, 24f + 60f, true),
				["DetailsGroup.Appearance"] = new(Shown: false),
				["DetailsGroup.Features"] = new(Shown: false),
				["DetailsGroup.Whereabouts"] = new(-20f, 24f + 30f, true),
				["DetailsGroup.Name"] = new(-20f, 24f + 90f, true),
				["DetailsGroup.Reason"] = new(-20f, 24f + 0f, true),
				["DetailsGroup.OccupationAmount"] = new(-10f, 24f + 60f, true),
				["DetailsGroup.AppearanceAmount"] = new(Shown: false),
				["DetailsGroup.FeaturesAmount"] = new(Shown: false),
				["DetailsGroup.NameAmount"] = new(-10f, 24f + 90f, true),
				["DetailsGroup.WhereaboutsAmount"] = new(-10f, 24f + 30f, true),
				["DetailsGroup.ReasonAmount"] = new(-10f, 24f + 14f, true, Box: (0.38f, 0.18f)),
			},
			[3] = Hunter("TEXT_QUEST_QR_CARDS_ALBION_KILL", 12f),
			[4] = Hunter("TEXT_QUEST_QR_CARDS_ALBION_SAVE", 11f),
		},
	};

	/// <summary>The two "Albion needs you" cards: a title, the description and the risk, nothing else.</summary>
	private static Dictionary<string, Engine_UiCardPose> Hunter(string title, float starsX)
	{
		var poses = new Dictionary<string, Engine_UiCardPose>
		{
			["elements.QuestTitle"] = new(0f, 205f, Tag: title),
			["elements.QuestDescription"] = new(-290f, 100f, Box: (0.6f, 0.22f)),
			["elements.QuestDescription2"] = new(Shown: false),
			["elements.RiskLevel"] = new(0f, -172f),
			["elements.Stars"] = new(starsX, -172f),
			["elements.Remember"] = new(-290f, -26f, false),
			["elements.Condition1"] = new(-290f, -128f, false),
			["elements.Condition2"] = new(-290f, -124f, false),
		};

		foreach (string detail in Details)
		{
			poses["DetailsGroup." + detail] = new(Shown: false);
		}

		return poses;
	}

	private static Engine_UiCardPiece Condition(int n, float y)
	{
		string path = "elements.Condition" + n.ToString(System.Globalization.CultureInfo.InvariantCulture);
		return new Engine_UiCardPiece
		{
			Art = path, X = -290f, Y = y, Shown = false,
			Parts = new[] { new Engine_UiCardPart { Value = path, Switch = path } },
		};
	}

	/// <summary>A `DetailsGroup` label or amount; the amounts show the provider's value.</summary>
	private static Engine_UiCardPiece Detail(string name, float x, float y, (float, float) box = default) => new()
	{
		Art = "DetailsGroup." + name, X = x, Y = y, Shown = false, Box = box,
		Parts = name.EndsWith("Amount", System.StringComparison.Ordinal)
			? new[] { new Engine_UiCardPart { Value = "elements.DetailsGroup." + name } }
			: System.Array.Empty<Engine_UiCardPart>(),
	};

	/// <summary>
	/// `staron{k}` shows on the slides with at least k stars (k..5 and k+5..10); `staroff{k}` on the
	/// first set's slides with fewer (1..k-1).
	/// </summary>
	private static Engine_UiCardPart[] Stars()
	{
		var parts = new List<Engine_UiCardPart>();
		for (int k = 1; k <= 5; ++k)
		{
			var on = new List<int>();
			var off = new List<int>();
			for (int slide = 1; slide <= 10; ++slide)
			{
				int stars = slide > 5 ? slide - 5 : slide;
				if (stars >= k)
				{
					on.Add(slide);
				}
				else if (slide <= 5)
				{
					off.Add(slide);
				}
			}

			string n = k.ToString(System.Globalization.CultureInfo.InvariantCulture);
			parts.Add(new Engine_UiCardPart { Name = "staron" + n, Slide = "elements.Stars", ShownOn = on });
			parts.Add(new Engine_UiCardPart { Name = "staroff" + n, Slide = "elements.Stars", ShownOn = off });
		}

		return parts.ToArray();
	}
}
