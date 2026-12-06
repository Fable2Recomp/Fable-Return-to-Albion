namespace Refii.Titles.Fable3;

using System.Collections.Generic;
using Godot;
using Refii.Achievements;
using Refii.Host;
using Refii.Text;
using Refii.Ui;

/// <summary>
/// ANOTHER PLAYER'S CARD IN FABLE 3: wherever the guest shows a player's gamer card it calls
/// `XamShowGamerCardUIForXUID` (the thunk TU3 sub_831314C0 / disc sub_830FF200), which the shell is asked
/// (rexglue shadow xam_ui.cpp RequestGamerCard; <see cref="NetBridge.LatestGamerCard"/> names the player).
/// Its callers: the co-op partners box's 77 (CMultiplayerPartnersBox_HandleInput sub_82B916C0 ->
/// sub_82B92B40 0x82B919C4 / disc sub_82B5CA70 -> sub_82B5DEE8), the marriage proposal's card
/// (CMarriageProposalQueryBox_HandleInput 0x8287B82C), the world map's player (CInteractionModeMenuWorldMap
/// slot 7, 0x8271A9D0), the stats box's friends page (CStatsBox_HandleInput page 4 -> sub_829B6830
/// 0x829B6310 / disc 0x8296DA10), and the session helpers sub_821A3AC0, sub_8236C168, sub_828BD968 (TU3).
/// Fable 3 drew nothing for it before; this is its card, in its own list look: the player's name, their
/// hero's and their profile's achievement counts as their machine states them over RexNet presence
/// (<see cref="Engine_Achievements.PeerView"/>), and a row that opens their list
/// (<see cref="Fable3AchievementsPage.OpenPeer"/>), and first the card's own question — Join Game while they host,
/// Invite to Game while this game hosts with its seat free (<see cref="Refii.Ui.Engine_UiCardOffer"/>); Join sends an ask
/// (<see cref="NetBridge.Act.AskToJoin"/>), never a direct join. Either local
/// player's pad drives it; B leaves.
/// </summary>
public partial class Fable3GamerCard : Fable3HostSurface
{
	private const string ViewRow = "ViewAchievements";

	private NetBridge.GamerCard? _card;
	private uint _answered;
	private bool _primed;
	private readonly int[] _pads = { 0, Fable3ActingPlayer.PadOfTwo };
	private ulong _lastPollMs;
	private Fable3ScreenPage? _cachedPage;
	private int _cachedCursor = -1;
	private uint _cachedRequest;
	private Refii.Ui.Engine_UiCardOffer.Offer _cachedOffer;
	private bool _cachedPeerKnown;
	private int _cachedAchGen = -1;

	/// <summary>The host asked from the card and the "request sent" notice told for it, taken down when the ask is answered.</summary>
	private string _askedPeer = string.Empty;
	private string _askedSaid = string.Empty;

	protected override string LogTag => "fable3-gamer-card";

	protected override IReadOnlyList<int> Pads => _pads;

	public override void _Process(double delta)
	{
		WithdrawAnsweredAsk();
		base._Process(delta);
	}

	protected override Fable3ScreenPage? Page()
	{
		ulong nowMs = Time.GetTicksMsec();
		if (Refii.Core.Engine_GuestFrame.Changed || !_primed || (nowMs - _lastPollMs) >= 250ul)
		{
			_lastPollMs = nowMs;
			if (NetBridge.LatestGamerCard(_answered) is { } asked && asked.Request != _answered)
			{
				_answered = asked.Request;
				// A card asked before this UI stood is not shown at its start.
				if (_primed && HostBridge.IsGuestUp)
				{
					_card = asked;
					Cursor = 0;
					_cachedPage = null;
					GD.Print($"[fable3-gamer-card] card {asked.Request}: xuid {asked.Xuid} -> '{asked.Name}' {asked.PeerId}");
				}
			}
		}

		_primed = true;
		if (_card is not { } card)
		{
			_cachedPage = null;
			return null;
		}

		Refii.Ui.Engine_UiCardOffer.Offer offer = Offer(card);
		bool achLoaded = Engine_Achievements.DefinitionsLoaded;
		Engine_AchievementWire.View? view = card.Known && achLoaded ? Engine_Achievements.PeerView(card.PeerId) : null;
		bool hasPeerView = view is not null;
		int achGen = Engine_Achievements.ChangeGeneration;
		if (_cachedPage is { } cached &&
			_cachedRequest == card.Request &&
			_cachedOffer == offer &&
			_cachedPeerKnown == hasPeerView &&
			_cachedAchGen == achGen &&
			_cachedCursor == Cursor)
		{
			return cached;
		}

		var rows = new List<Fable3ScreenPage.Row>(4);
		var prompts = new List<Fable3ScreenPage.Prompt>(2);
		// The card's question first, as the guide's card had it: join their game, or invite them into this
		// one (Engine_UiCardOffer, the rule Fable 2's card asks too).
		if (Refii.Ui.Engine_UiCardOffer.Asks(offer))
		{
			bool join = offer == Refii.Ui.Engine_UiCardOffer.Offer.Join;
			rows.Add(new Fable3ScreenPage.Row(join ? JoinRow : InviteRow,
				join ? GameWord("TEXT_GUI_ORB_JOIN_GAME", "REFII_F3_CARD_JOIN_GAME") : Engine_OwnWords.Say("REFII_F3_CARD_INVITE_TO_GAME"),
				false, join ? Refii.Ui.Engine_UiNetworkSource.Detail("game:" + card.PeerId) : string.Empty));
		}

		if (view is { } resolvedView)
		{
			string[] tally = Refii.Ui.Engine_UiAchievementPage.TallyLines(Fable3ActingPlayer.One, resolvedView, false, false);
			rows.Add(new Fable3ScreenPage.Row("Hero", tally[0], false, tally[1]));
			rows.Add(new Fable3ScreenPage.Row("Profile", tally[2]));
			rows.Add(new Fable3ScreenPage.Row(ViewRow, Engine_OwnWords.Say("REFII_ACH_VIEW")));
		}
		else
		{
			rows.Add(new Fable3ScreenPage.Row("None", Engine_OwnWords.Say("REFII_ACH_NONE_SHARED"), true));
		}

		_rows = rows;
		if (rows.Exists(r => r.Name is JoinRow or InviteRow or ViewRow))
		{
			prompts.Add(new Fable3ScreenPage.Prompt("A", Engine_OwnWords.Say("REFII_SELECT")));
		}

		prompts.Add(new Fable3ScreenPage.Prompt("B", Engine_OwnWords.Say("REFII_BACK")));
		int cursor = System.Math.Clamp(Cursor, 0, System.Math.Max(0, rows.Count - 1));
		var built = new Fable3ScreenPage(card.Name, rows, cursor, cursor < rows.Count ? rows[cursor].Description : string.Empty,
			prompts, true);
		_cachedPage = built;
		_cachedRequest = card.Request;
		_cachedOffer = offer;
		_cachedPeerKnown = hasPeerView;
		_cachedAchGen = achGen;
		_cachedCursor = Cursor;
		return built;
	}

	private const string JoinRow = "Join";
	private const string InviteRow = "Invite";
	private List<Fable3ScreenPage.Row> _rows = new();

	/// <summary>
	/// What this card offers: join them while they host, invite them while this game hosts with its seat
	/// free (no partner joined), else nothing.
	/// </summary>
	private static Refii.Ui.Engine_UiCardOffer.Offer Offer(NetBridge.GamerCard card) =>
		Refii.Ui.Engine_UiCardOffer.Decide(card,
			Refii.Ui.Engine_UiNetworkSource.HostsSession && !Refii.Core.Engine_TitleGame.Active.PeerJoined,
			Refii.Ui.Engine_UiNetworkSource.OtherGameLine(card.PeerId) is not null);

	/// <summary>Fable 3's own line for <paramref name="key"/> when its text has one, else ours.</summary>
	private static string GameWord(string key, string own)
	{
		string text = Refii.Ui.Engine_UiGuiText.Resolve(key, Engine_BabelBookWatcher.Current);
		return text != key && text.Length != 0 ? text : Engine_OwnWords.Say(own);
	}

	/// <summary>
	/// A on the cursor's row: Join Game / Invite to Game asks the node to act on the player (as Fable 2's card
	/// does) and tells the outcome; any other row opens the player's achievements in place of the card.
	/// </summary>
	protected override void Accept(int row)
	{
		if (_card is not { } card || !card.Known)
		{
			return;
		}

		string name = row >= 0 && row < _rows.Count ? _rows[row].Name : string.Empty;
		if (name is JoinRow or InviteRow)
		{
			// JOIN IS AN ASK, never a direct join (the user, 2026-12-05): the host's player answers, and only their
			// yes — an invite our node accepts because we asked — starts the join, as on Fable 2's card.
			bool join = name == JoinRow;
			bool sent = NetBridge.PeerAction(card.PeerId, join ? NetBridge.Act.AskToJoin : NetBridge.Act.Invite);
			GD.Print($"[fable3-gamer-card] {(join ? "ask to join" : "invite")} {card.Name}: {(sent ? "sent" : "refused by the node")}");
			if (join && sent)
			{
				Refii.Ui.Engine_UiJoinAsks.Sent(card.PeerId, Time.GetTicksMsec());
			}

			_card = null;
			_cachedPage = null;
			string said = Engine_OwnWords.Say(
				join ? sent ? "REFII_MP_ASK_WAITING" : "REFII_MP_ASK_NOT_SENT"
				: sent ? "REFII_F3_CARD_INVITED" : "REFII_F3_CARD_NOT_INVITED", card.Name);
			if (join && sent)
			{
				_askedPeer = card.PeerId;
				_askedSaid = Refii.Ui.Engine_UiHostBoxes.Joined(card.Name, said);
			}

			Refii.Ui.Engine_UiHostBoxes.TellHeaded(card.Name, said, null);
			return;
		}

		if (Engine_Achievements.PeerView(card.PeerId) is not { } view)
		{
			return;
		}

		_card = null;
		Fable3AchievementsPage.OpenPeer(view, card.Name);
	}

	/// <summary>The "request sent, waiting" notice leaves once the host has answered (the join or the declined toast follows).</summary>
	private void WithdrawAnsweredAsk()
	{
		if (_askedSaid.Length == 0 || Refii.Ui.Engine_UiJoinAsks.IsWaiting(_askedPeer, Time.GetTicksMsec()))
		{
			return;
		}

		if (Refii.Ui.Engine_UiHostBoxes.Notice == _askedSaid)
		{
			Refii.Ui.Engine_UiHostBoxes.Dismiss();
		}

		_askedSaid = string.Empty;
	}

	protected override void Back()
	{
		_card = null;
		GD.Print("[fable3-gamer-card] closed");
	}
}
