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

	private static List<string> Names(List<Engine_UiMenuSources.Row> rows) => rows.ConvertAll(r => r.Name);

	[TestCase]
	public void TestTheInvitePickerAndThePartyListTheFriends()
	{
		var friends = new[] { Row("friend:A"), Row("invitefriend:A"), Row("friend:B", ghosted: true), Row("invitefriend:B", ghosted: true) };
		foreach (NetBridge.PlayerPageKind page in new[] { NetBridge.PlayerPageKind.Invite, NetBridge.PlayerPageKind.Party })
		{
			var rows = Engine_UiPlayerPages.Rows(page, friends, new[] { Row("invite:C") }, new[] { Row("game:D") });
			AssertThat(Names(rows)).ContainsExactly("friend:A", "friend:B");
			AssertThat(Engine_UiPlayerPages.ActOf(page, "friend:A", false)).IsEqual(NetBridge.Act.Invite);
			AssertThat(Engine_UiPlayerPages.ActOf(page, "friend:B", true)).IsNull();
		}
	}

	[TestCase]
	public void TestTheSessionsListInvitationsThenGamesThenOtherOnlineFriendsEachPeerOnce()
	{
		var friends = new[] { Row("friend:H"), Row("invitefriend:H"), Row("friend:F"), Row("invitefriend:F"), Row("friend:O", ghosted: true) };
		var invites = new[] { Row("invite:H") };
		var games = new[] { Row("game:H"), Row("game:S") };
		var rows = Engine_UiPlayerPages.Rows(NetBridge.PlayerPageKind.Sessions, friends, invites, games);
		AssertThat(Names(rows)).ContainsExactly("invite:H", "game:S", "friend:F");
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
		AssertThat(Names(Engine_UiPlayerPages.Rows(NetBridge.PlayerPageKind.Invite, NoFriends, NoInvites, NoGames)))
			.ContainsExactly("none:friends");
		AssertThat(Names(Engine_UiPlayerPages.Rows(NetBridge.PlayerPageKind.Sessions, NoFriends, NoInvites, NoGames)))
			.ContainsExactly("none:games");
		AssertThat(Engine_UiPlayerPages.ActOf(NetBridge.PlayerPageKind.Sessions, "none:games", false)).IsNull();
		AssertThat(Engine_UiPlayerPages.ActOf(NetBridge.PlayerPageKind.Invite, "none:friends", false)).IsNull();
		AssertThat(Engine_UiPlayerPages.PeerOf("none:games")).IsEqual(string.Empty);
		AssertThat(Engine_UiPlayerPages.PeerOf("game:12D3KooWX")).IsEqual("12D3KooWX");
	}

	[TestCase]
	public void TestOnlyAnAskToJoinOrAnAcceptedInvitationLeavesThisGame()
	{
		AssertThat(Engine_UiPlayerPages.Joins(NetBridge.Act.AskToJoin)).IsTrue();
		AssertThat(Engine_UiPlayerPages.Joins(NetBridge.Act.Join)).IsFalse();
		AssertThat(Engine_UiPlayerPages.Joins(NetBridge.Act.AcceptInvite)).IsTrue();
		AssertThat(Engine_UiPlayerPages.Joins(NetBridge.Act.Invite)).IsFalse();
		AssertThat(Engine_UiPlayerPages.Joins(null)).IsFalse();
		AssertThat(Engine_UiPlayerPages.Rows(NetBridge.PlayerPageKind.None, NoFriends, NoInvites, NoGames).Count).IsEqual(0);
	}
}
