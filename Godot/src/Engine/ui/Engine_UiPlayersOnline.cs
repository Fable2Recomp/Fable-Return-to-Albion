using System.Collections.Generic;
using Refii.Host;

namespace Refii.Ui;

/// <summary>
/// The players the shard states, for every title: which of them a list shows and in what order, and what became
/// of a friend request sent to one.
/// </summary>
/// <remarks>
/// PURE: members in, players out; <see cref="Engine_UiNetworkSource"/> reads the node and draws the rows. The shard
/// is one title's, so everybody in it plays this game; the players of other titles come after them. Friends have a
/// list of their own and are left out.
/// </remarks>
public static class Engine_UiPlayersOnline
{
	/// <summary>The most players listed; the page states how many there are.</summary>
	public const int MostListed = 60;

	/// <summary>The presence state of a player in a game (<see cref="NetBridge.ShardMember.State"/>).</summary>
	private const int InGame = 2;

	/// <summary>
	/// The members of <paramref name="shard"/> who are not friends: those whose game can be asked for first, then
	/// those looking for co-op, then those in a game, then the rest; by peer id within each, so a row moves only when its player's state does.
	/// </summary>
	public static List<NetBridge.ShardMember> Strangers(IEnumerable<NetBridge.ShardMember> shard)
	{
		var players = new List<NetBridge.ShardMember>();
		foreach (NetBridge.ShardMember member in shard)
		{
			if (!member.IsFriend)
			{
				players.Add(member);
			}
		}

		players.Sort((a, b) => Rank(a) != Rank(b)
			? Rank(a).CompareTo(Rank(b))
			: string.CompareOrdinal(a.PeerId, b.PeerId));
		return players;
	}

	private static int Rank(NetBridge.ShardMember member) =>
		member.HasSession ? 0
			: member.Status == Engine_UiNetworkWords.LookingForCoop ? 1
			: member.State >= InGame ? 2 : 3;

	/// <summary>The players of other titles who are not friends (those are listed with the friends), by title, then peer id.</summary>
	public static List<NetBridge.OtherPlayer> Elsewhere(IEnumerable<NetBridge.OtherPlayer> others)
	{
		var players = new List<NetBridge.OtherPlayer>();
		foreach (NetBridge.OtherPlayer player in others)
		{
			if (!player.IsFriend)
			{
				players.Add(player);
			}
		}

		players.Sort((a, b) => a.TitleId != b.TitleId
			? a.TitleId.CompareTo(b.TitleId)
			: string.CompareOrdinal(a.PeerId, b.PeerId));
		return players;
	}

	/// <summary>What became of a friend request we sent.</summary>
	public enum Request
	{
		None,
		Looking,
		Delivered,
		Declined,
	}

	private static readonly Dictionary<string, Request> _requests = new(System.StringComparer.Ordinal);

	/// <summary>A request to <paramref name="peer"/> was handed to the node, which keeps trying until it arrives.</summary>
	public static void Sent(string peer) => _requests[peer] = Request.Looking;

	/// <summary>The other side acknowledged our request, or turned it down.</summary>
	public static void Heard(string peer, Request news) => _requests[peer] = news;

	/// <summary>What became of our request to <paramref name="peer"/> in this run.</summary>
	public static Request State(string peer) => _requests.GetValueOrDefault(peer, Request.None);

	/// <summary>The key of the line said for a request, or null for none. Its argument is the player's name.</summary>
	public static string? RequestKey(Request request) => request switch
	{
		Request.Looking => "REFII_MP_REQUEST_LOOKING",
		Request.Delivered => "REFII_MP_REQUEST_REACHED",
		Request.Declined => "REFII_MP_REQUEST_DECLINED",
		_ => null,
	};
}
