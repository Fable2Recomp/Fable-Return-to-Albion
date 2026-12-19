using System.Collections.Generic;
using Refii.Host;

namespace Refii.Ui;

/// <summary>
/// THE GUIDE'S PLAYER PAGES, for every title: which rows a page the guest asked the guide for lists, and what A
/// on a row asks of the node. The guest asks (`XamShowGameInviteUI`, `XamShowCommunitySessionsUI`,
/// `XamShowPartyUI`; rexglue shadow xam_ui.cpp, read by <see cref="NetBridge.LatestPlayerPage"/>); the rows are
/// the multiplayer book's own (<see cref="Engine_UiNetworkSource"/>: its friends, invitations and games, in its
/// words); the act is the node's (<see cref="NetBridge.PeerAction"/>). Each title draws the page in its own look
/// (Fable 3 <c>Fable3PlayerPages</c>).
/// </summary>
/// <remarks>
/// PURE: rows in, rows and acts out. A JOIN IS THE GUEST'S OWN: the node arms the accept the title's
/// XN_LIVE_INVITE_ACCEPTED handler reads (Fable 3 TU3 sub_82364BF8 / disc sub_8235EA70, XInviteGetAcceptedInfo
/// then its title check against 0x4D5308D6), exactly as an invite accepted from the guide did.
/// </remarks>
public static class Engine_UiPlayerPages
{
	/// <summary>The row prefixes of <see cref="Engine_UiNetworkSource"/>'s lists.</summary>
	private const string FriendRow = "friend:";
	private const string InviteRow = "invite:";
	private const string GameRow = "game:";
	private const string PlayerRow = "player:";

	/// <summary>A player of another title: befriended, never invited or joined.</summary>
	private const string OtherRow = "otherplayer:";

	/// <summary>The book's second row per friend ("Invite to my game"): the book's own, never a page row here.</summary>
	private const string InviteFriendRow = "invitefriend:";
	private const string BefriendRow = "befriend:";
	private const string NoneRow = "none:";

	/// <summary>The peer a row names, or empty for a placeholder.</summary>
	public static string PeerOf(string rowName)
	{
		if (rowName.StartsWith(NoneRow, System.StringComparison.Ordinal))
		{
			return string.Empty;
		}

		int colon = rowName.IndexOf(':');
		return colon < 0 ? string.Empty : rowName[(colon + 1)..];
	}

	/// <summary>
	/// The rows of <paramref name="page"/>. The invite picker and the party: the friends (an offline one
	/// ghosted, as the book has it), then the other players online. The sessions: the invitations first (an accept), then the book's games list
	/// (<see cref="Engine_UiNetworkSource.Games"/>: hosts among the friends and the players online, and what the
	/// last search found), then the players online with no game up, whom A sends a friend request — a friend who
	/// states no session, or whose presence never reaches us (one who has not added us back), has no game to join.
	/// A on a game ASKS to join (<see cref="NetBridge.Act.AskToJoin"/>: the host's player answers), never a direct join. A page with
	/// nothing to list keeps the book's placeholder, so it never opens on no row.
	/// </summary>
	public static List<Engine_UiMenuSources.Row> Rows(NetBridge.PlayerPageKind page,
		IReadOnlyList<Engine_UiMenuSources.Row> friends, IReadOnlyList<Engine_UiMenuSources.Row> invites,
		IReadOnlyList<Engine_UiMenuSources.Row> games, IReadOnlyList<Engine_UiMenuSources.Row> players)
	{
		var rows = new List<Engine_UiMenuSources.Row>();
		if (page is NetBridge.PlayerPageKind.Invite or NetBridge.PlayerPageKind.Party)
		{
			Take(rows, friends, null);
			Take(rows, players, null);
			rows.RemoveAll(row => row.Name.StartsWith(OtherRow, System.StringComparison.Ordinal));
			return Placeheld(rows, friends);
		}

		if (page != NetBridge.PlayerPageKind.Sessions)
		{
			return rows;
		}

		var listed = new HashSet<string>(System.StringComparer.Ordinal);
		Take(rows, invites, listed);
		Take(rows, games, listed);
		Take(rows, players, listed);
		return Placeheld(rows, games);
	}

	/// <summary>
	/// What A on <paramref name="rowName"/> asks of the node on <paramref name="page"/>, or null for a row
	/// that acts on nothing (a placeholder, a ghosted friend).
	/// </summary>
	public static NetBridge.Act? ActOf(NetBridge.PlayerPageKind page, string rowName, bool ghosted)
	{
		if (ghosted || PeerOf(rowName).Length == 0)
		{
			return null;
		}

		if (page is NetBridge.PlayerPageKind.Invite or NetBridge.PlayerPageKind.Party)
		{
			return rowName.StartsWith(FriendRow, System.StringComparison.Ordinal) ||
				rowName.StartsWith(PlayerRow, System.StringComparison.Ordinal)
					? NetBridge.Act.Invite
					: null;
		}

		if (page != NetBridge.PlayerPageKind.Sessions)
		{
			return null;
		}

		if (rowName.StartsWith(InviteRow, System.StringComparison.Ordinal))
		{
			return NetBridge.Act.AcceptInvite;
		}

		if (rowName.StartsWith(PlayerRow, System.StringComparison.Ordinal) ||
			rowName.StartsWith(OtherRow, System.StringComparison.Ordinal))
		{
			return NetBridge.Act.AddFriend;
		}

		return rowName.StartsWith(GameRow, System.StringComparison.Ordinal) ||
			rowName.StartsWith(FriendRow, System.StringComparison.Ordinal)
				? NetBridge.Act.AskToJoin
				: null;
	}

	/// <summary>
	/// The book row whose description says what <paramref name="act"/> on <paramref name="rowName"/> does: an
	/// invite is the book's "Invite to my game" row for that player (their own row asks to join, or to be friends);
	/// every other row is its own.
	/// </summary>
	public static string DescribedBy(NetBridge.Act? act, string rowName) =>
		act == NetBridge.Act.Invite
			? InviteFriendRow + PeerOf(rowName)
			: rowName;

	private static bool IsBookOnly(string rowName) =>
		rowName.StartsWith(InviteFriendRow, System.StringComparison.Ordinal) ||
		rowName.StartsWith(BefriendRow, System.StringComparison.Ordinal);

	/// <summary>The rows of <paramref name="from"/> that name a peer, each peer once.</summary>
	private static void Take(List<Engine_UiMenuSources.Row> into, IReadOnlyList<Engine_UiMenuSources.Row> from,
		HashSet<string>? listed)
	{
		foreach (Engine_UiMenuSources.Row row in from)
		{
			string peer = PeerOf(row.Name);
			if (peer.Length != 0 && !IsBookOnly(row.Name) && (listed is null || listed.Add(peer)))
			{
				into.Add(row);
			}
		}
	}

	/// <summary><paramref name="rows"/>, or the source's own placeholder when it is empty.</summary>
	private static List<Engine_UiMenuSources.Row> Placeheld(List<Engine_UiMenuSources.Row> rows,
		IReadOnlyList<Engine_UiMenuSources.Row> source)
	{
		if (rows.Count != 0)
		{
			return rows;
		}

		foreach (Engine_UiMenuSources.Row row in source)
		{
			if (row.Name.StartsWith(NoneRow, System.StringComparison.Ordinal))
			{
				rows.Add(row);
				break;
			}
		}

		return rows;
	}
}
