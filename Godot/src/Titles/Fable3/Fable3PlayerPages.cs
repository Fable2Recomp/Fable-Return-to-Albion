namespace Refii.Titles.Fable3;

using System.Collections.Generic;
using Godot;
using Refii.Host;
using Refii.Text;
using Refii.Ui;

/// <summary>
/// THE GUIDE'S PLAYER PAGES IN FABLE 3. The friends channel's three rows ask the guide for a page and close
/// (A on the channel, TU3 0x829C0600 / disc 0x82977B78): row 1 the game-invite picker (`XamShowGameInviteUI`,
/// TU3 sub_8236BA78 / disc sub_82365190; TU3 refuses the row in a live game, box +60), row 2 the joinable
/// sessions (`XamShowCommunitySessionsUI(user, 1)`, TU3 sub_8236BB08 / disc sub_82365220), row 3 the party
/// (`XamShowPartyUI`, TU3 sub_8236BC10 / disc sub_82365328). The shell is asked (rexglue shadow xam_ui.cpp,
/// <see cref="NetBridge.LatestPlayerPage"/>) and draws the page here, in the title's own list look; its rows and
/// acts are the shared ones (<see cref="Engine_UiPlayerPages"/> over <see cref="Engine_UiNetworkSource"/>).
/// A join is an ASK the host's player answers (their yes is an invite this node accepts by itself); an accepted
/// invitation arms the node's accept, which the title's own XN_LIVE_INVITE_ACCEPTED
/// handler joins from (TU3 sub_82364BF8 / disc sub_8235EA70) — leaving its own world first when it is in one,
/// as on the console, after the title's own Yes/No warning (`XamShowMessageBoxUI` with
/// GUI_JOIN_DESTRUCTIVE_ACTION_*, TU3 sub_8236BEC8 / disc sub_823655E0, drawn by <see cref="Engine_UiSystemBoxes"/>).
/// A row's description is the book's page for it. What A came to is told in a box under the page's title. An
/// invitation that arrives is told once, so the player knows to look here. The asking player's pad drives the
/// page; B leaves.
/// </summary>
public partial class Fable3PlayerPages : Fable3HostSurface
{
	private const double InvitePollSeconds = 0.5;

	private NetBridge.PlayerPageKind _page = NetBridge.PlayerPageKind.None;
	private uint _answered;
	private bool _primed;
	private int[] _pads = { 0, Fable3ActingPlayer.PadOfTwo };
	private List<Engine_UiMenuSources.Row> _rows = new();
	private readonly HashSet<string> _toldInvites = new(System.StringComparer.Ordinal);
	private double _invitePoll;
	private ulong _lastPagePollMs;
	private ulong _lastContentBuildMs;
	private Fable3ScreenPage? _cachedPage;
	private int _cachedCursor = -1;
	private NetBridge.PlayerPageKind _cachedKind = NetBridge.PlayerPageKind.None;

	/// <summary>The host asked and the "request sent" notice told for it, taken down when the ask is answered.</summary>
	private string _askedPeer = string.Empty;
	private string _askedSaid = string.Empty;

	protected override string LogTag => "fable3-player-pages";

	protected override IReadOnlyList<int> Pads => _pads;

	public override void _Process(double delta)
	{
		_invitePoll -= delta;
		if (_invitePoll <= 0.0)
		{
			_invitePoll = InvitePollSeconds;
			TellInvites();
			WithdrawAnsweredAsk();
		}

		base._Process(delta);
	}

	protected override Fable3ScreenPage? Page()
	{
		ulong nowMs = Time.GetTicksMsec();
		if (Refii.Core.Engine_GuestFrame.Changed || !_primed || (nowMs - _lastPagePollMs) >= 250ul)
		{
			_lastPagePollMs = nowMs;
			if (NetBridge.LatestPlayerPage() is { } asked && asked.Request != _answered)
			{
				_answered = asked.Request;
				// A page asked before this UI stood is not shown at its start.
				if (_primed && HostBridge.IsGuestUp && asked.Kind != NetBridge.PlayerPageKind.None)
				{
					_page = asked.Kind;
					_pads = asked.User switch
					{
						0u => new[] { 0 },
						1u => new[] { Fable3ActingPlayer.PadOfTwo },
						_ => new[] { 0, Fable3ActingPlayer.PadOfTwo },
					};
					Cursor = 0;
					_cachedPage = null;
					if (_page == NetBridge.PlayerPageKind.Sessions)
					{
						Engine_UiNetworkSource.BeginSearch();
					}

					GD.Print($"[fable3-player-pages] page {asked.Request}: {_page} for user {asked.User}");
				}
			}
		}

		_primed = true;
		if (_page == NetBridge.PlayerPageKind.None)
		{
			_cachedPage = null;
			return null;
		}

		if (_cachedPage is { } cached &&
			_cachedKind == _page &&
			_cachedCursor == Cursor &&
			(nowMs - _lastContentBuildMs) < 250ul)
		{
			return cached;
		}

		_lastContentBuildMs = nowMs;
		if (_page == NetBridge.PlayerPageKind.Sessions)
		{
			Engine_UiNetworkSource.PollSearch();
		}

		_rows = Engine_UiPlayerPages.Rows(_page, Engine_UiNetworkSource.Friends(string.Empty),
			Engine_UiNetworkSource.Invites(string.Empty), Engine_UiNetworkSource.Games(string.Empty),
			Engine_UiNetworkSource.Players(string.Empty));
		_rows.Add(_page == NetBridge.PlayerPageKind.Sessions
			? Engine_UiNetworkSource.PasteInvite
			: Engine_UiNetworkSource.CopyInvite);
		var rows = new List<Fable3ScreenPage.Row>(_rows.Count);
		bool anyActs = false;
		foreach (Engine_UiMenuSources.Row row in _rows)
		{
			NetBridge.Act? act = Engine_UiPlayerPages.ActOf(_page, row.Name, row.Ghosted);
			bool code = IsCodeRow(row.Name);
			anyActs |= act is not null || code;
			string description = code ? Engine_UiNetworkSource.ActionDetail(row.Name) : Engine_UiNetworkSource.OtherGameLine(Engine_UiPlayerPages.PeerOf(row.Name))
				?? Engine_UiNetworkSource.Detail(Engine_UiPlayerPages.DescribedBy(act, row.Name));
			rows.Add(new Fable3ScreenPage.Row(row.Name, row.Label, code ? row.Ghosted : act is null, description));
		}

		var prompts = new List<Fable3ScreenPage.Prompt>(2);
		if (anyActs)
		{
			prompts.Add(new Fable3ScreenPage.Prompt("A", Engine_OwnWords.Say("REFII_SELECT")));
		}

		prompts.Add(new Fable3ScreenPage.Prompt("B", Engine_OwnWords.Say("REFII_BACK")));
		var built = new Fable3ScreenPage(TitleOf(_page), rows, Cursor,
			Cursor >= 0 && Cursor < rows.Count ? rows[Cursor].Description : string.Empty, prompts, true);
		_cachedPage = built;
		_cachedKind = _page;
		_cachedCursor = Cursor;
		return built;
	}

	/// <summary>A on the cursor's row: the friend is invited, their invitation accepted or their host asked, and the outcome is told.</summary>
	protected override void Accept(int row)
	{
		if (row < 0 || row >= _rows.Count)
		{
			return;
		}

		Engine_UiMenuSources.Row picked = _rows[row];
		if (IsCodeRow(picked.Name) && !picked.Ghosted)
		{
			string headed = TitleOf(_page);
			_page = NetBridge.PlayerPageKind.None;
			string told = picked.Name == Engine_UiNetworkSource.PasteInviteRow
				? Engine_UiNetworkSource.JoinByClipboard()
				: Engine_UiNetworkSource.CopyInviteCode();
			GD.Print($"[fable3-player-pages] {picked.Name}: {told}");
			Engine_UiHostBoxes.TellHeaded(headed, Engine_OwnWords.Say(told), null);
			return;
		}

		if (Engine_UiPlayerPages.ActOf(_page, picked.Name, picked.Ghosted) is not { } act)
		{
			return;
		}

		string peer = Engine_UiPlayerPages.PeerOf(picked.Name);
		string name = Engine_UiNetworkSource.Named(peer);
		string title = TitleOf(_page);
		_page = NetBridge.PlayerPageKind.None;
		// NEVER INTO THE OTHER TITLE: the friend's own game is named and nothing is sent.
		if (Engine_UiNetworkSource.OtherGameLine(peer) is { } otherGame)
		{
			GD.Print($"[fable3-player-pages] {act} {name} ({peer}): refused, they play the other title; nothing sent");
			Engine_UiHostBoxes.TellHeaded(title, otherGame, null);
			return;
		}

		// The shared answers (Engine_UiNetworkSource), as Fable 2's book takes them. A JOIN IS AN ASK the host's
		// player answers, never a direct join (the user, 2026-12-05).
		string key;
		switch (act)
		{
			case NetBridge.Act.Invite:
				key = Engine_UiNetworkSource.InviteFriend(peer);
				break;
			case NetBridge.Act.AddFriend:
				key = Engine_UiNetworkSource.Befriend(peer) ?? "REFII_MP_REQUEST_LOOKING";
				break;
			case NetBridge.Act.AcceptInvite:
				key = Engine_UiNetworkSource.AcceptInvite(peer);
				break;
			default:
				key = !Engine_UiNetworkSource.IsHosting(peer) ? "REFII_MP_ASK_NOT_PLAYING"
					: Engine_UiNetworkSource.AskToJoin(peer, Time.GetTicksMsec()) ?? "REFII_MP_ASK_WAITING";
				break;
		}

		GD.Print($"[fable3-player-pages] {act} {name} ({peer}): {key}");
		string said = Engine_OwnWords.Say(key, name);
		if (key == "REFII_MP_ASK_WAITING")
		{
			_askedPeer = peer;
			_askedSaid = Engine_UiHostBoxes.Joined(title, said);
		}

		Engine_UiHostBoxes.TellHeaded(title, said, null);
	}

	/// <summary>A row that copies or takes an invitation code: it names no player.</summary>
	private static bool IsCodeRow(string name) =>
		name is Engine_UiNetworkSource.PasteInviteRow or Engine_UiNetworkSource.CopyInviteRow;

	/// <summary>The page's title: the box an answer on it is told in carries it too.</summary>
	private static string TitleOf(NetBridge.PlayerPageKind page) => Engine_OwnWords.Say(page switch
	{
		NetBridge.PlayerPageKind.Sessions => "REFII_F3_JOIN_PARTY",
		NetBridge.PlayerPageKind.Party => "REFII_F3_INVITE_PARTY",
		_ => "REFII_MP_FRIENDS",
	});

	/// <summary>The "request sent, waiting" notice leaves once the host has answered (the join or the declined toast follows).</summary>
	private void WithdrawAnsweredAsk()
	{
		if (_askedSaid.Length == 0 || Engine_UiJoinAsks.IsWaiting(_askedPeer, Time.GetTicksMsec()))
		{
			return;
		}

		if (Engine_UiHostBoxes.Notice == _askedSaid)
		{
			Engine_UiHostBoxes.Dismiss();
		}

		_askedSaid = string.Empty;
	}

	protected override void Back()
	{
		_page = NetBridge.PlayerPageKind.None;
		GD.Print("[fable3-player-pages] closed");
	}

	/// <summary>Each invitation the node holds (a host and its session), told once while it stands and the guest is up: the console's guide toast, said in a host box.</summary>
	private void TellInvites()
	{
		if (!HostBridge.IsGuestUp)
		{
			return;
		}

		var standing = new HashSet<string>(System.StringComparer.Ordinal);
		foreach (NetBridge.Invite invite in NetBridge.Invites())
		{
			string key = invite.PeerId + "/" + invite.SessionId;
			standing.Add(key);
			if (_toldInvites.Add(key))
			{
				string name = Engine_UiNetworkSource.Named(invite.PeerId);
				GD.Print($"[fable3-player-pages] invitation from {name} ({invite.PeerId}) told");
				Engine_UiHostBoxes.Tell(Engine_OwnWords.Say("REFII_MP_INVITED_YOU", name));
			}
		}

		// An invitation that left (declined, withdrawn) is told again when the same host sends it anew.
		_toldInvites.IntersectWith(standing);
	}
}
