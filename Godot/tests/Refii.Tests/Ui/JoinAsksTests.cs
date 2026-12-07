namespace Refii.Tests.Ui;

using GdUnit4;
using static GdUnit4.Assertions;
using Refii.Ui;

/// <summary>
/// Asks to join (Engine_UiJoinAsks): an arriving ask is listed until answered or lapsed and is news once; an
/// ask we sent waits, takes only its own answer, lapses on RexNet's invite lifetime and is said for a minute.
/// </summary>
[TestSuite]
public class JoinAsksTests
{
	private const ulong Life = Engine_UiJoinAsks.LifetimeMs;

	[BeforeTest]
	public void Clean() => Engine_UiJoinAsks.Reset();

	[AfterTest]
	public void CleanAfter() => Engine_UiJoinAsks.Reset();

	[TestCase]
	public void AnAskIsListedOnceAndNewsOnce()
	{
		AssertThat(Engine_UiJoinAsks.Arrived("A", 1000)).IsTrue();
		AssertThat(Engine_UiJoinAsks.Arrived("B", 2000)).IsTrue();

		// A repeat is not news again and moves to the end; still one row each.
		AssertThat(Engine_UiJoinAsks.Arrived("A", 3000)).IsFalse();
		var standing = Engine_UiJoinAsks.Incoming(3000);
		AssertThat(standing.Count).IsEqual(2);
		AssertThat(standing[0].Peer).IsEqual("B");
		AssertThat(standing[1].Peer).IsEqual("A");
	}

	[TestCase]
	public void AnAnsweredOrLapsedAskLeavesTheList()
	{
		Engine_UiJoinAsks.Arrived("A", 1000);
		Engine_UiJoinAsks.Arrived("B", 1000);
		Engine_UiJoinAsks.Answered("A");
		AssertThat(Engine_UiJoinAsks.IsAsking("A", 2000)).IsFalse();
		AssertThat(Engine_UiJoinAsks.IsAsking("B", 2000)).IsTrue();

		AssertThat(Engine_UiJoinAsks.IsAsking("B", 1000 + Life - 1)).IsTrue();
		AssertThat(Engine_UiJoinAsks.IsAsking("B", 1000 + Life)).IsFalse();
		AssertThat(Engine_UiJoinAsks.Incoming(1000 + Life).Count).IsEqual(0);

		// Once lapsed, the same peer asking again is news again.
		AssertThat(Engine_UiJoinAsks.Arrived("B", 1000 + Life + 5)).IsTrue();
	}

	[TestCase]
	public void AnAskWeSentWaitsThenTakesItsAnswer()
	{
		AssertThat(Engine_UiJoinAsks.State("H", 0)).IsEqual(Engine_UiJoinAsks.Outcome.None);
		Engine_UiJoinAsks.Sent("H", 1000);
		AssertThat(Engine_UiJoinAsks.IsWaiting("H", 2000)).IsTrue();

		AssertThat(Engine_UiJoinAsks.Heard("H", Engine_UiJoinAsks.Outcome.Declined, 3000)).IsTrue();
		AssertThat(Engine_UiJoinAsks.State("H", 3000)).IsEqual(Engine_UiJoinAsks.Outcome.Declined);

		// An answered ask takes no second answer.
		AssertThat(Engine_UiJoinAsks.Heard("H", Engine_UiJoinAsks.Outcome.Accepted, 3500)).IsFalse();
		AssertThat(Engine_UiJoinAsks.State("H", 3500)).IsEqual(Engine_UiJoinAsks.Outcome.Declined);

		// The outcome is said for a while, then nothing.
		AssertThat(Engine_UiJoinAsks.State("H", 3000 + Engine_UiJoinAsks.OutcomeShownMs - 1))
			.IsEqual(Engine_UiJoinAsks.Outcome.Declined);
		AssertThat(Engine_UiJoinAsks.State("H", 3000 + Engine_UiJoinAsks.OutcomeShownMs))
			.IsEqual(Engine_UiJoinAsks.Outcome.None);
	}

	[TestCase]
	public void AnAnswerFromAPeerWeNeverAskedIsNotOurs()
	{
		AssertThat(Engine_UiJoinAsks.Heard("X", Engine_UiJoinAsks.Outcome.Undelivered, 10)).IsFalse();
		AssertThat(Engine_UiJoinAsks.State("X", 10)).IsEqual(Engine_UiJoinAsks.Outcome.None);

		// "Waiting" and "none" are not answers.
		Engine_UiJoinAsks.Sent("H", 0);
		AssertThat(Engine_UiJoinAsks.Heard("H", Engine_UiJoinAsks.Outcome.Waiting, 10)).IsFalse();
		AssertThat(Engine_UiJoinAsks.Heard("H", Engine_UiJoinAsks.Outcome.None, 10)).IsFalse();
	}

	[TestCase]
	public void AnUnansweredAskLapsesOnTheInviteLifetime()
	{
		Engine_UiJoinAsks.Sent("H", 1000);
		AssertThat(Engine_UiJoinAsks.State("H", 1000 + Life - 1)).IsEqual(Engine_UiJoinAsks.Outcome.Waiting);
		AssertThat(Engine_UiJoinAsks.State("H", 1000 + Life)).IsEqual(Engine_UiJoinAsks.Outcome.Lapsed);

		// A late answer to a lapsed ask is not taken.
		AssertThat(Engine_UiJoinAsks.Heard("H", Engine_UiJoinAsks.Outcome.Accepted, 1000 + Life + 1)).IsFalse();
		AssertThat(Engine_UiJoinAsks.State("H", 1000 + Life + Engine_UiJoinAsks.OutcomeShownMs))
			.IsEqual(Engine_UiJoinAsks.Outcome.None);

		// Asking again starts the wait again.
		Engine_UiJoinAsks.Sent("H", 5_000_000);
		AssertThat(Engine_UiJoinAsks.State("H", 5_000_001)).IsEqual(Engine_UiJoinAsks.Outcome.Waiting);
	}

	[TestCase]
	public void TheJoinOptionSaysWhoMayAsk()
	{
		AssertThat(Engine_UiJoinAsks.MayAsk(Engine_UiJoinRequests.JoinMode.Anyone, friend: false)).IsTrue();
		AssertThat(Engine_UiJoinAsks.MayAsk(Engine_UiJoinRequests.JoinMode.Anyone, friend: true)).IsTrue();
		AssertThat(Engine_UiJoinAsks.MayAsk(Engine_UiJoinRequests.JoinMode.InvitesOnly, friend: false)).IsFalse();
		AssertThat(Engine_UiJoinAsks.MayAsk(Engine_UiJoinRequests.JoinMode.InvitesOnly, friend: true)).IsTrue();
		AssertThat(Engine_UiJoinAsks.MayAsk(Engine_UiJoinRequests.JoinMode.NoOne, friend: false)).IsFalse();
		AssertThat(Engine_UiJoinAsks.MayAsk(Engine_UiJoinRequests.JoinMode.NoOne, friend: true)).IsFalse();
	}

	/// <summary>Fable 2 and Fable 3 never ask or invite each other; one game's builds (TU and disc share the id) do.</summary>
	[TestCase]
	public void TheOtherTitleIsNeverAskedOrInvited()
	{
		const uint fable2 = 0x4D5307F1u, fable3 = 0x4D5308D6u;
		AssertThat(Engine_UiJoinAsks.OtherGame(fable3, fable2)).IsTrue();
		AssertThat(Engine_UiJoinAsks.OtherGame(fable2, fable3)).IsTrue();
		AssertThat(Engine_UiJoinAsks.OtherGame(fable2, fable2)).IsFalse();
		AssertThat(Engine_UiJoinAsks.OtherGame(0u, fable2)).IsFalse();

		var hosting = new Refii.Host.NetBridge.GamerCard(1u, "peer", "Name", Friend: true, Hosting: true, Partner: false);
		AssertThat(Engine_UiCardOffer.Decide(hosting, canInvite: true, otherGame: true))
			.IsEqual(Engine_UiCardOffer.Offer.Nothing);
		AssertThat(Engine_UiCardOffer.Decide(hosting with { Hosting = false }, canInvite: true, otherGame: true))
			.IsEqual(Engine_UiCardOffer.Offer.Nothing);
		AssertThat(Engine_UiCardOffer.Decide(hosting, canInvite: true)).IsEqual(Engine_UiCardOffer.Offer.Join);
	}
}
