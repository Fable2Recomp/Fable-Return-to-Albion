using System.Collections.Generic;

namespace Refii.Ui;

/// <summary>
/// Asks to join over RexNet, both ways: the asks other players sent us (listed under Invitations until this
/// player lets them in or turns them down) and the asks we sent (what became of each, for the friend's page).
/// </summary>
/// <remarks>
/// <para>THE FLOW: a press on a friend in a game sends an ask (<c>NetBridge.Act.AskToJoin</c>); the host hears
/// it as a node notice, which this store lists and the toast announces; the host's yes is an ordinary invite
/// (<c>NetBridge.Act.Invite</c>), which the asker's node accepts by itself because it asked — that accept is
/// what joins; the host's no is a declining reply (<c>NetBridge.Act.DeclineInvite</c>). Nothing joins without
/// the host's yes.</para>
/// <para>PURE: no node and no engine type, every time handed in, so the rules are held by tests. The node keeps
/// its own copy of what we asked (to accept the answering invite); this one only words the outcome.</para>
/// </remarks>
public static class Engine_UiJoinAsks
{
	/// <summary>How long an ask stands unanswered, on both sides: RexNet's <c>kInviteLifetime</c> (300 s).</summary>
	public const ulong LifetimeMs = 300_000;

	/// <summary>How long the friend's page keeps saying what became of an answered ask.</summary>
	public const ulong OutcomeShownMs = 60_000;

	/// <summary>What became of an ask we sent.</summary>
	public enum Outcome
	{
		None,
		Waiting,
		Accepted,
		Declined,
		Lapsed,
		Undelivered,
	}

	private static readonly List<(string Peer, ulong At)> _incoming = new();

	private static readonly Dictionary<string, (Outcome Outcome, ulong At)> _outgoing = new();

	/// <summary>An ask arrived from <paramref name="peer"/>. True when it is news: a repeat of one still standing is not.</summary>
	public static bool Arrived(string peer, ulong nowMs)
	{
		Prune(nowMs);
		bool standing = _incoming.Exists(entry => entry.Peer == peer);
		_incoming.RemoveAll(entry => entry.Peer == peer);
		_incoming.Add((peer, nowMs));
		return !standing;
	}

	/// <summary>The asks standing now, oldest first.</summary>
	public static IReadOnlyList<(string Peer, ulong At)> Incoming(ulong nowMs)
	{
		Prune(nowMs);
		return _incoming.ToArray();
	}

	/// <summary>Whether <paramref name="peer"/>'s ask is still standing.</summary>
	public static bool IsAsking(string peer, ulong nowMs)
	{
		Prune(nowMs);
		return _incoming.Exists(entry => entry.Peer == peer);
	}

	/// <summary>The ask from <paramref name="peer"/> was answered (either way); it leaves the list.</summary>
	public static void Answered(string peer) => _incoming.RemoveAll(entry => entry.Peer == peer);

	/// <summary>We asked <paramref name="peer"/>; a repeat starts the wait again.</summary>
	public static void Sent(string peer, ulong nowMs) => _outgoing[peer] = (Outcome.Waiting, nowMs);

	/// <summary>Whether an ask to <paramref name="peer"/> is waiting for its answer.</summary>
	public static bool IsWaiting(string peer, ulong nowMs) => State(peer, nowMs) == Outcome.Waiting;

	/// <summary>
	/// The node said how an ask ended. Only a waiting ask takes it: a failed invite or a decline from a peer
	/// we never asked is someone else's news. True when it was ours.
	/// </summary>
	public static bool Heard(string peer, Outcome outcome, ulong nowMs)
	{
		if (outcome is Outcome.None or Outcome.Waiting || State(peer, nowMs) != Outcome.Waiting)
		{
			return false;
		}

		_outgoing[peer] = (outcome, nowMs);
		return true;
	}

	/// <summary>
	/// What became of our ask to <paramref name="peer"/>: waiting, until <see cref="LifetimeMs"/> turns it
	/// lapsed; an outcome is said for <see cref="OutcomeShownMs"/> and then nothing.
	/// </summary>
	public static Outcome State(string peer, ulong nowMs)
	{
		if (!_outgoing.TryGetValue(peer, out (Outcome Outcome, ulong At) held))
		{
			return Outcome.None;
		}

		if (held.Outcome == Outcome.Waiting)
		{
			if (nowMs - held.At < LifetimeMs)
			{
				return Outcome.Waiting;
			}

			held = (Outcome.Lapsed, held.At + LifetimeMs);
			_outgoing[peer] = held;
		}

		if (nowMs - held.At < OutcomeShownMs)
		{
			return held.Outcome;
		}

		_outgoing.Remove(peer);
		return Outcome.None;
	}

	/// <summary>
	/// Whether the join option lets a peer's ask through to Invitations: Anyone, any player; Invites only, a
	/// friend; No one, nobody. What it lets through still waits for the player's answer.
	/// </summary>
	public static bool MayAsk(Engine_UiJoinRequests.JoinMode mode, bool friend) => mode switch
	{
		Engine_UiJoinRequests.JoinMode.Anyone => true,
		Engine_UiJoinRequests.JoinMode.InvitesOnly => friend,
		_ => false,
	};

	/// <summary>
	/// Whether a player whose presence states <paramref name="theirTitle"/> is in ANOTHER game than ours: no ask
	/// and no invitation between the two (Fable 2 and Fable 3 never join each other). 0 states no game.
	/// </summary>
	public static bool OtherGame(uint theirTitle, uint ourTitle) => theirTitle != 0u && theirTitle != ourTitle;

	/// <summary>Forgets everything (tests).</summary>
	public static void Reset()
	{
		_incoming.Clear();
		_outgoing.Clear();
	}

	private static void Prune(ulong nowMs) => _incoming.RemoveAll(entry => nowMs - entry.At >= LifetimeMs);
}
