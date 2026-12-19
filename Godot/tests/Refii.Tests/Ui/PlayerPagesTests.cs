namespace Refii.Tests.Ui;

using System.Collections.Generic;
using GdUnit4;
using static GdUnit4.Assertions;
using Refii.Host;
using Refii.Ui;

/// <summary>
/// The guide's player pages (Engine_UiPlayerPages): which of the book's rows each page lists and what A on a
/// row asks of the node — invite a friend, accept their invitation, join their game.
/// </summary>
[TestSuite]
public class PlayerPagesTests
{
	private static Engine_UiMenuSources.Row Row(string name, bool ghosted = false) =>
		new(name, name, string.Empty, 0, 0u, 0, false, ghosted, "Net:" + name);

	private static readonly IReadOnlyList<Engine_UiMenuSources.Row> NoFriends = new[] { Row("none:friends") };
	private static readonly IReadOnlyList<Engine_UiMenuSources.Row> NoInvites = new[] { Row("none:invites") };
	private static readonly IReadOnlyList<Engine_UiMenuSources.Row> NoGames = new[] { Row("none:games") };

	private static readonly IReadOnlyList<Engine_UiMenuSources.Row> NoPlayers = new[] { Row("none:players") };

	private static List<string> Names(List<Engine_UiMenuSources.Row> rows) => rows.ConvertAll(r => r.Name);

	[TestCase]
	public void TestTheInvitePickerAndThePartyListTheFriends()
	{
		var friends = new[] { Row("friend:A"), Row("invitefriend:A"), Row("friend:B", ghosted: true), Row("invitefriend:B", ghosted: true) };
		foreach (NetBridge.PlayerPageKind page in new[] { NetBridge.PlayerPageKind.Invite, NetBridge.PlayerPageKind.Party })
		{
			var rows = Engine_UiPlayerPages.Rows(page, friends, new[] { Row("invite:C") }, new[] { Row("game:D") }, NoPlayers);
			AssertThat(Names(rows)).ContainsExactly("friend:A", "friend:B");
			AssertThat(Engine_UiPlayerPages.ActOf(page, "friend:A", false)).IsEqual(NetBridge.Act.Invite);
			AssertThat(Engine_UiPlayerPages.ActOf(page, "friend:B", true)).IsNull();
		}
	}

	[TestCase]
	public void TestTheSessionsListInvitationsThenGamesEachPeerOnce()
	{
		var friends = new[] { Row("friend:H"), Row("invitefriend:H"), Row("friend:F"), Row("invitefriend:F"), Row("friend:O", ghosted: true) };
		var invites = new[] { Row("invite:H") };
		var games = new[] { Row("game:H"), Row("game:S") };
		var rows = Engine_UiPlayerPages.Rows(NetBridge.PlayerPageKind.Sessions, friends, invites, games, NoPlayers);
		AssertThat(Names(rows)).ContainsExactly("invite:H", "game:S");
		AssertThat(Engine_UiPlayerPages.ActOf(NetBridge.PlayerPageKind.Sessions, "invite:H", false))
			.IsEqual(NetBridge.Act.AcceptInvite);
		AssertThat(Engine_UiPlayerPages.ActOf(NetBridge.PlayerPageKind.Sessions, "game:S", false)).IsEqual(NetBridge.Act.AskToJoin);
		// A join is an ask the host's player answers, never a direct join.
		AssertThat(Engine_UiPlayerPages.ActOf(NetBridge.PlayerPageKind.Sessions, "friend:F", false)).IsEqual(NetBridge.Act.AskToJoin);
		AssertThat(Engine_UiPlayerPages.ActOf(NetBridge.PlayerPageKind.Invite, "invitefriend:F", false)).IsNull();
	}

	[TestCase]
	public void TestAnEmptyPageKeepsTheBooksPlaceholderWhichActsOnNothing()
	{
		AssertThat(Names(Engine_UiPlayerPages.Rows(NetBridge.PlayerPageKind.Invite, NoFriends, NoInvites, NoGames, NoPlayers)))
			.ContainsExactly("none:friends");
		AssertThat(Names(Engine_UiPlayerPages.Rows(NetBridge.PlayerPageKind.Sessions, NoFriends, NoInvites, NoGames, NoPlayers)))
			.ContainsExactly("none:games");
		AssertThat(Engine_UiPlayerPages.ActOf(NetBridge.PlayerPageKind.Sessions, "none:games", false)).IsNull();
		AssertThat(Engine_UiPlayerPages.ActOf(NetBridge.PlayerPageKind.Invite, "none:friends", false)).IsNull();
		AssertThat(Engine_UiPlayerPages.PeerOf("none:games")).IsEqual(string.Empty);
		AssertThat(Engine_UiPlayerPages.PeerOf("game:12D3KooWX")).IsEqual("12D3KooWX");
	}

	[TestCase]
	public void TestNoPageListsNothing()
	{
		AssertThat(Engine_UiPlayerPages.Rows(NetBridge.PlayerPageKind.None, NoFriends, NoInvites, NoGames, NoPlayers).Count).IsEqual(0);
	}

	[TestCase]
	public void TestAnInviteRowIsDescribedByTheBooksInviteRowAnAskByItsOwn()
	{
		// The invite picker's A invites: its hint is the book's "Invite to my game" row, never the friend row's ask.
		NetBridge.Act? invite = Engine_UiPlayerPages.ActOf(NetBridge.PlayerPageKind.Invite, "friend:A", false);
		AssertThat(Engine_UiPlayerPages.DescribedBy(invite, "friend:A")).IsEqual("invitefriend:A");
		NetBridge.Act? party = Engine_UiPlayerPages.ActOf(NetBridge.PlayerPageKind.Party, "friend:A", false);
		AssertThat(Engine_UiPlayerPages.DescribedBy(party, "friend:A")).IsEqual("invitefriend:A");
		// The sessions' A asks to join, as the friend row says; a ghosted friend acts on nothing and keeps its row.
		NetBridge.Act? ask = Engine_UiPlayerPages.ActOf(NetBridge.PlayerPageKind.Sessions, "friend:F", false);
		AssertThat(Engine_UiPlayerPages.DescribedBy(ask, "friend:F")).IsEqual("friend:F");
		AssertThat(Engine_UiPlayerPages.DescribedBy(NetBridge.Act.AskToJoin, "game:S")).IsEqual("game:S");
		AssertThat(Engine_UiPlayerPages.DescribedBy(NetBridge.Act.AcceptInvite, "invite:H")).IsEqual("invite:H");
		AssertThat(Engine_UiPlayerPages.DescribedBy(null, "friend:B")).IsEqual("friend:B");
		AssertThat(Engine_UiPlayerPages.DescribedBy(null, "none:friends")).IsEqual("none:friends");
	}

	[TestCase]
	public void TestTheSessionsListNoFriendWithoutAGame()
	{
		// A friend online with no session, one in the other title and one who has not added us back (no presence
		// reaches us) are on the book's friends list only: Join a Party lists the games, so the page opens on the
		// games placeholder ("No Games", as Fable 2's games list shows).
		var friends = new[] { Row("friend:F"), Row("invitefriend:F"), Row("friend:X"), Row("invitefriend:X"), Row("friend:M") };
		var rows = Engine_UiPlayerPages.Rows(NetBridge.PlayerPageKind.Sessions, friends, NoInvites, NoGames, NoPlayers);
		AssertThat(Names(rows)).ContainsExactly("none:games");
	}

	[TestCase]
	public void TestTheOtherTitleRuleIsTheBooksOneAPresenceInAnotherGame()
	{
		// Engine_UiJoinAsks.OtherGame, the rule Fable 2's games list applies: 0 is no game, our own id is ours.
		AssertThat(Engine_UiJoinAsks.OtherGame(0x4D5307F1u, 0x4D5308D6u)).IsTrue();
		AssertThat(Engine_UiJoinAsks.OtherGame(0x4D5308D6u, 0x4D5307F1u)).IsTrue();
		AssertThat(Engine_UiJoinAsks.OtherGame(0x4D5307F1u, 0x4D5307F1u)).IsFalse();
		AssertThat(Engine_UiJoinAsks.OtherGame(0u, 0x4D5307F1u)).IsFalse();
	}

	[TestCase]
	public void TestThePlayersOnlineAreInvitedOrAddedAsFriends()
	{
		var players = new[]
		{
			Row("player:H"), Row("befriend:H"), Row("invitefriend:H"), Row("player:S"), Row("invitefriend:S"),
		};
		var friends = new[] { Row("friend:A"), Row("invitefriend:A") };
		AssertThat(Names(Engine_UiPlayerPages.Rows(NetBridge.PlayerPageKind.Invite, friends, NoInvites, NoGames, players)))
			.ContainsExactly("friend:A", "player:H", "player:S");
		// The host is listed once, as a game; the one with no game up is offered a friend request.
		AssertThat(Names(Engine_UiPlayerPages.Rows(
				NetBridge.PlayerPageKind.Sessions, friends, NoInvites, new[] { Row("game:H") }, players)))
			.ContainsExactly("game:H", "player:S");
		NetBridge.Act? invite = Engine_UiPlayerPages.ActOf(NetBridge.PlayerPageKind.Invite, "player:S", false);
		AssertThat(invite).IsEqual(NetBridge.Act.Invite);
		AssertThat(Engine_UiPlayerPages.DescribedBy(invite, "player:S")).IsEqual("invitefriend:S");
		AssertThat(Engine_UiPlayerPages.ActOf(NetBridge.PlayerPageKind.Sessions, "player:S", false))
			.IsEqual(NetBridge.Act.AddFriend);
	}

	[TestCase]
	public void TestThePlayersOnlineAreTheStrangersHostsFirst()
	{
		var shard = new[]
		{
			new NetBridge.ShardMember("D", "", false, 1, false, ""),
			new NetBridge.ShardMember("C", "", false, 2, false, ""),
			new NetBridge.ShardMember("F", "Friend", true, 3, true, "00"),
			new NetBridge.ShardMember("B", "", false, 3, true, "00"),
			new NetBridge.ShardMember("A", "", false, 1, false, ""),
			new NetBridge.ShardMember("E", "", false, 1, false, "", Engine_UiNetworkWords.LookingForCoop),
		};
		AssertThat(Engine_UiPlayersOnline.Strangers(shard).ConvertAll(p => p.PeerId))
			.ContainsExactly("B", "E", "C", "A", "D");
	}

	[TestCase]
	public void TestAStrangersStatusIsDrawnOnlyWhenTheyChoseOneOfOurs()
	{
		string plain = Engine_UiNetworkWords.PlayerState(false, "");
		AssertThat(Engine_UiNetworkWords.PlayerState(false, Engine_UiNetworkWords.LookingForCoop)).IsNotEqual(plain);
		AssertThat(Engine_UiNetworkWords.PlayerState(false, "anything they typed")).IsEqual(plain);
		AssertThat(Engine_UiNetworkWords.PlayerState(false, Engine_UiNetworkWords.WireStatuses[0])).IsEqual(plain);
	}

	[TestCase]
	public void TestAPlayerOfTheOtherGameIsBefriendedNeverInvited()
	{
		var players = new[] { Row("player:S"), Row("otherplayer:O") };
		AssertThat(Names(Engine_UiPlayerPages.Rows(
				NetBridge.PlayerPageKind.Invite, new[] { Row("friend:F") }, NoInvites, NoInvites, players)))
			.ContainsExactly("friend:F", "player:S");
		AssertThat(Engine_UiPlayerPages.ActOf(NetBridge.PlayerPageKind.Invite, "otherplayer:O", false)).IsNull();
		AssertThat(Engine_UiPlayerPages.ActOf(NetBridge.PlayerPageKind.Sessions, "otherplayer:O", false))
			.IsEqual(NetBridge.Act.AddFriend);
	}

	[TestCase]
	public void TestThePlayersElsewhereLeaveOutFriends()
	{
		var others = new[]
		{
			new NetBridge.OtherPlayer("B", "", false, 2, 7u),
			new NetBridge.OtherPlayer("F", "Friend", true, 2, 7u),
			new NetBridge.OtherPlayer("A", "", false, 1, 7u),
		};
		AssertThat(Engine_UiPlayersOnline.Elsewhere(others).ConvertAll(p => p.PeerId)).ContainsExactly("A", "B");
	}

	[TestCase]
	public void TestARequestIsLookedForThenDeliveredOrDeclined()
	{
		const string peer = "request-state-test";
		AssertThat(Engine_UiPlayersOnline.RequestKey(Engine_UiPlayersOnline.State(peer))).IsNull();
		Engine_UiPlayersOnline.Sent(peer);
		AssertThat(Engine_UiPlayersOnline.RequestKey(Engine_UiPlayersOnline.State(peer))).IsEqual("REFII_MP_REQUEST_LOOKING");
		Engine_UiPlayersOnline.Heard(peer, Engine_UiPlayersOnline.Request.Delivered);
		AssertThat(Engine_UiPlayersOnline.RequestKey(Engine_UiPlayersOnline.State(peer))).IsEqual("REFII_MP_REQUEST_REACHED");
		Engine_UiPlayersOnline.Heard(peer, Engine_UiPlayersOnline.Request.Declined);
		AssertThat(Engine_UiPlayersOnline.RequestKey(Engine_UiPlayersOnline.State(peer))).IsEqual("REFII_MP_REQUEST_DECLINED");
	}
}
