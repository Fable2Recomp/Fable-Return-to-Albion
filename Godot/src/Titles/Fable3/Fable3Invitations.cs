namespace Refii.Titles.Fable3;

using System.Collections.Generic;
using Godot;
using Refii.Text;
using Refii.Ui;

/// <summary>
/// FABLE 3'S INVITATIONS, the basic page (QUESTIONS Q13, the user 2026-12-05: "make it basic for now"): the
/// asks to join this game (Let in / Decline), the invitations to someone else's (Accept / Decline) and the
/// friend requests, as the SHARED rows Fable 2's Multiplayer book lists (<see cref="Engine_UiNetworkSource"/>)
/// answered by the SHARED answers (<see cref="Engine_UiNetworkSource.AnswerRow"/>), on Fable 3's own list look.
/// Opened by Back while a network toast is up (<see cref="Fable3Input"/>) or from the Settings hub's row
/// (<see cref="Fable3SettingsHub"/>). Either local player's pad drives it, the pointer too; B leaves. Each
/// outcome is the page's description for a few seconds (no box over the page: it would take the pad too).
/// </summary>
public partial class Fable3Invitations : Fable3HostSurface
{
	/// <summary>The Settings hub row's command.</summary>
	public const string OpenCommand = "net:invitations";

	private static bool _open;
	private static bool _reset;
	private const ulong SaidShownMs = 5000;
	private string _said = string.Empty;
	private ulong _saidAt;
	private readonly int[] _pads = { 0, Fable3ActingPlayer.PadOfTwo };
	private List<Engine_UiMenuSources.Row> _rows = new();
	private Fable3ScreenPage? _cachedPage;
	private ulong _lastRefreshMs;
	private int _cachedCursor = -1;
	private string _cachedSaid = string.Empty;

	protected override string LogTag => "fable3-invitations";

	protected override IReadOnlyList<int> Pads => _pads;

	/// <summary>Opens the page at its first row.</summary>
	public static void Open()
	{
		_open = true;
		_reset = true;
		Engine_UiNetworkSource.Invalidate();
		GD.Print("[fable3-invitations] opened");
	}

	/// <summary>
	/// The rows: asks and invitations (each with its Decline), then the friend requests. The shared lists'
	/// placeholders are dropped, one stands only when nothing at all is waiting. Discord's asks stay where they
	/// are (QUESTIONS Q11).
	/// </summary>
	private static List<Engine_UiMenuSources.Row> Rows()
	{
		var rows = new List<Engine_UiMenuSources.Row>();
		Engine_UiMenuSources.Row? none = null;
		foreach (Engine_UiMenuSources.Row row in Engine_UiNetworkSource.Invites(string.Empty))
		{
			if (row.Name.StartsWith("none:", System.StringComparison.Ordinal))
			{
				none = row;
				continue;
			}

			rows.Add(row);
		}

		foreach (Engine_UiMenuSources.Row row in Engine_UiNetworkSource.Requests(string.Empty))
		{
			if (row.Name.StartsWith("request:", System.StringComparison.Ordinal) ||
				row.Name.StartsWith("dismiss:", System.StringComparison.Ordinal))
			{
				rows.Add(row);
			}
		}

		if (rows.Count == 0 && none is { } placeholder)
		{
			rows.Add(placeholder);
		}

		return rows;
	}

	protected override Fable3ScreenPage? Page()
	{
		if (!_open)
		{
			_cachedPage = null;
			return null;
		}

		if (_reset)
		{
			_reset = false;
			_cachedPage = null;
			Cursor = 0;
		}

		ulong nowMs = Time.GetTicksMsec();
		string activeSaid = _said.Length != 0 && (nowMs - _saidAt) < SaidShownMs ? _said : string.Empty;
		if (_cachedPage is { } cached &&
			_cachedCursor == Cursor &&
			_cachedSaid == activeSaid &&
			(nowMs - _lastRefreshMs) < 250ul)
		{
			return cached;
		}

		_lastRefreshMs = nowMs;
		_rows = Rows();
		var lines = new List<Fable3ScreenPage.Row>(_rows.Count);
		foreach (Engine_UiMenuSources.Row row in _rows)
		{
			bool placeholder = row.Name.StartsWith("none:", System.StringComparison.Ordinal);
			lines.Add(new Fable3ScreenPage.Row(row.Name, row.Label, row.Ghosted || placeholder,
				Engine_UiNetworkSource.Detail(row.Name)));
		}

		var prompts = new List<Fable3ScreenPage.Prompt>(2);
		if (_rows.Exists(r => !r.Name.StartsWith("none:", System.StringComparison.Ordinal)))
		{
			prompts.Add(new Fable3ScreenPage.Prompt("A", Engine_OwnWords.Say("REFII_SELECT")));
		}

		prompts.Add(new Fable3ScreenPage.Prompt("B", Engine_OwnWords.Say("REFII_BACK")));
		int cursor = System.Math.Clamp(Cursor, 0, System.Math.Max(0, lines.Count - 1));
		string description = activeSaid.Length != 0 ? activeSaid
			: cursor < lines.Count ? lines[cursor].Description : string.Empty;
		var built = new Fable3ScreenPage(Engine_OwnWords.Say("REFII_MP_INVITATIONS"), lines, cursor, description, prompts, true);
		_cachedPage = built;
		_cachedCursor = Cursor;
		_cachedSaid = activeSaid;
		return built;
	}

	/// <summary>A on a row: the shared answer for it, told; the page stays for the rest.</summary>
	protected override void Accept(int row)
	{
		_cachedPage = null;
		if (row < 0 || row >= _rows.Count)
		{
			return;
		}

		Engine_UiMenuSources.Row chosen = _rows[row];
		if (Engine_UiNetworkSource.AnswerRow(chosen.Command ?? string.Empty, Time.GetTicksMsec()) is not { } said)
		{
			return;
		}

		GD.Print($"[fable3-invitations] {chosen.Command}: {said}");
		_said = said;
		_saidAt = Time.GetTicksMsec();
	}

	protected override void Back()
	{
		_open = false;
		_said = string.Empty;
		GD.Print("[fable3-invitations] closed");
	}
}
