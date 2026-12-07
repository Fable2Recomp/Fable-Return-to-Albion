using System.Collections.Generic;
using Godot;
using Refii.Host;
using Refii.Mods;
using Refii.Ui;

namespace Refii.Titles.Fable2;

using Refii.Game;

/// <summary>
/// The controller's mod wheel (<see cref="ModWheel"/>) on the game's expression wheel: the guest's own
/// wheel opens, with its art, animation and stick cursor, and the eight wedges it fills with expression
/// groups show the mods' entries instead. Only what is drawn changes, in copies of the guest's stated
/// text and textures, so the wheel is the game's own again the moment it closes.
/// </summary>
public partial class GameUi
{
	/// <summary>
	/// GUEST TICKS the guest may take to open the wheel before a refused open is given up on: past the pump's asks
	/// again after a wheel_refused handler ended the cause (guest_tick_pump.cpp kWheelAskAgainTicks, 24 ticks after
	/// the refusing one), so the mods' wheel stands while the game is asked again. Counted in the pump's ticks, not
	/// in frames: a frame count shrinks against the guest's clock as the frame rate rises.
	/// </summary>
	public const ulong ModWheelOpenGraceTicks = 30;

	/// <summary>One seat's wait for the guest's wheel: the pump tick it began on, and the frame it was last followed.</summary>
	private struct ModWheelWait
	{
		public ulong Since;
		public ulong LastFrame;
	}

	private ModWheelWait _modWheelWaiting;
	private ModWheelWait _modWheelWaitingTwo;

	/// <summary>
	/// Whether a seat's mods' wheel has waited past <see cref="ModWheelOpenGraceTicks"/> for the guest to state its wheel
	/// up. The wait begins again on any frame the guest states one, and on the first frame of each stretch the seat is
	/// followed (a wheel closed and opened again waits afresh).
	/// </summary>
	private static bool ModWheelGaveUp(ref ModWheelWait wait)
	{
		ulong frame = Engine.GetProcessFrames();
		ulong ticks = HostBridge.GuestTickPump().Ticks;
		bool fresh = wait.LastFrame + 1 != frame;
		wait.LastFrame = frame;
		if (fresh || Fable2Bridge.GetExpressionWheelPlayer() != 0)
		{
			wait.Since = ticks;
			return false;
		}

		if (ticks - wait.Since <= ModWheelOpenGraceTicks)
		{
			return false;
		}

		wait.LastFrame = 0;
		return true;
	}

	private string?[]? _modWheelTexts;
	private Engine_UiScreen? _modWheelDoc;
	private (int Title, int[] Icons)[]? _modWheelItems;
	private uint _modWheelBlank;
	private bool _modWheelBlanked;

	/// <summary>The last wheel layout said (<see cref="SayModWheel"/>), so each open and page is said once.</summary>
	private string _modWheelSaid = string.Empty;

	/// <summary>Whether the HUD's textures must be stated afresh for the wheel: while it stands, and once after.</summary>
	private bool ModWheelIconsStale => ModWheel.OpenPlayer != 0 || _modWheelBlanked;

	/// <summary>
	/// Local player two's buttons on their own mods' wheel, as player one's are below: A chooses for
	/// player two, B closes, LB and RB turn the page. The cursor is theirs (<c>_wheelSectorTwo</c>).
	/// </summary>
	private void FollowModWheelButtonsTwo()
	{
		if (ModWheelGaveUp(ref _modWheelWaitingTwo))
		{
			ModWheel.Close(2);
			return;
		}

		if (Fable2Input.WheelTwoAcceptPressed)
		{
			ModWheel.Choose(2, _wheelSectorTwo);
		}
		else if (Fable2Input.WheelTwoBackPressed)
		{
			ModWheel.Close(2);
		}
		else if (Fable2Input.WheelTwoNextPressed)
		{
			ModWheel.StepPage(2, 1);
		}
		else if (Fable2Input.WheelTwoPrevPressed)
		{
			ModWheel.StepPage(2, -1);
		}
	}

	/// <summary>Photo mode's picture on the wheel: our own art (tools/mod_wheel_icons.py), nothing of the game's.</summary>
	public const string PhotoModeWheelIcon = "res://assets/ui/wheel/photo_mode.png";

	/// <summary>
	/// The core's wedges. Photo mode stands on the top wedge of every page of player one's wheel, so a
	/// controller always reaches it from Back; player two's wheel gives that wedge to the mods. Choosing it asks photo mode to open on its next frame; it is a controller's only way in
	/// (<see cref="GamePhotoMode.PadComboOpens"/>), and a refusal (co-op, a cutscene, a menu) is photo
	/// mode's own (<see cref="GamePhotoMode.OpenRefusal"/>). Go to Partner stands beside it while a co-op
	/// partner is in the game (<see cref="GamePartnerPort"/>), on each player's own wheel.
	/// </summary>
	private static void PutPhotoModeOnModWheel()
	{
		ModWheel.SetTop(new ModWheel.Fixed("{REFII_PHOTO_MODE}", PhotoModeWheelIcon, GamePhotoMode.RequestOpen)
		{
			// Player one's alone (an online joiner's seat plays player two): in co-op it answers with the refusal.
			Shown = seat => ModInput.PadPlayer(seat) == 1,
		});
		ModWheel.SetCore(GamePartnerPort.WheelSector, GamePartnerPort.WheelEntry);
	}

	/// <summary>The buttons of an open mod wheel. The wheel's own select never runs: nothing here is an expression.</summary>
	private void FollowModWheelButtons()
	{
		// The guest refuses a wheel for a busy hero (wheel_refused; a handler may end the cause and have it asked again),
		// and closes one for its own reasons.
		if (ModWheelGaveUp(ref _modWheelWaiting))
		{
			ModWheel.Close();
			return;
		}

		if (Fable2Input.MenuAcceptPressed)
		{
			ModWheel.Choose(_wheelSector);
		}
		else if (Fable2Input.MenuBackPressed)
		{
			ModWheel.Close();
		}
		else if (Fable2Input.MenuTabNextPressed)
		{
			ModWheel.StepPage(1);
		}
		else if (Fable2Input.MenuTabPrevPressed)
		{
			ModWheel.StepPage(-1);
		}
	}

	/// <summary>The wedge slide that shows an item's title and picture: 2 'normal' (`hud.bgf` `item&lt;N&gt;`).</summary>
	private const int WedgeShownSlide = 2;

	/// <summary>The wedge slide the guest's `extended` state goes to (3): it shows them too, so it stands.</summary>
	private const int WedgeExtendedSlide = 3;

	/// <summary>
	/// EVERY WEDGE HOLDING AN ENTRY SHOWS IT. The guest states each wedge's slide from its own item (TU1
	/// `sub_826ACBF8`: shown and enabled 2 'normal', shown and disabled 1 'empty'), and slide 1 switches the wedge's
	/// `Title` and `expressions` off. It disables the Safety item (slot 6) for player two's hero
	/// (`sub_823E0B50` answers 0 when the item's player component is hero two's, `lwz r11,0x74(r11)` /
	/// `cmplw r10,r11` 0x823e0b80..0x823e0bb0), the Dog item without a dog (slot 0), and leaves a wedge a hero with
	/// fewer expression groups never fills as it was. While the mods' wheel stands, each wedge that holds a core
	/// or mod entry goes to 2 (3 kept) with its slide's own active bits and opacities, as a stated slide does.
	/// </summary>
	private void ShowModWheelWedges(Engine_UiScreen doc, int[] slides, bool[] active, float?[] stated)
	{
		int player = ModWheel.OpenPlayer;
		if (player == 0 || doc.Document is not { } file)
		{
			return;
		}

		List<ModInput.Action> entries = ModWheel.Entries(player);
		uint core = ModWheel.CoreMask(player);
		for (int sector = 0; sector < ModWheel.CloseSector; ++sector)
		{
			if (ModWheel.CoreAt(player, sector) is null &&
				ModWheel.EntryAt(ModWheel.PageOf(player), sector, entries.Count, core) < 0)
			{
				continue;
			}

			int wedge = _wheelItems.ItemOrdinal(file, Engine_UiWheelItems.RingPath, sector);
			if (wedge < 0 || wedge >= slides.Length)
			{
				continue;
			}

			int wanted = slides[wedge] == WedgeExtendedSlide ? WedgeExtendedSlide : WedgeShownSlide;
			slides[wedge] = wanted;
			ReleaseHudOwnerSlide(doc, wedge, wanted, active, stated);
		}
	}

	/// <summary>The HUD's element text, with the mods' entries on the wedges while the mod wheel stands.</summary>
	private string?[] ModWheelTexts(Engine_UiScreen doc, string?[] told)
	{
		int player = ModWheel.OpenPlayer;
		if (player == 0 || ModWheelItems(doc) is not { Length: > 0 } items)
		{
			return told;
		}

		if (_modWheelTexts is null || _modWheelTexts.Length != told.Length)
		{
			_modWheelTexts = new string?[told.Length];
		}

		System.Array.Copy(told, _modWheelTexts, told.Length);
		List<ModInput.Action> entries = ModWheel.Entries(player);
		uint core = ModWheel.CoreMask(player);
		for (int sector = 0; sector < items.Length && sector < ModWheel.CloseSector; ++sector)
		{
			if (ModWheel.CoreAt(player, sector) is { } fixedEntry)
			{
				_modWheelTexts[items[sector].Title] = ModText.Game(fixedEntry.Label);
				continue;
			}

			int entry = ModWheel.EntryAt(ModWheel.PageOf(player), sector, entries.Count, core);
			_modWheelTexts[items[sector].Title] = entry >= 0 ? ModText.Game(entries[entry].Wheel) : string.Empty;
		}

		SayModWheel(doc, player, items, entries, core, told);
		return _modWheelTexts;
	}

	/// <summary>
	/// One line per open and page of the mods' wheel: the seat whose wheel it is (1 this machine's first pad, 2 local
	/// player two's) and the player that seat plays (an online joiner's seat 1 is player two), then each wedge's entry
	/// (core or mod, its label and picture), the title element it is written to, what the guest had stated there and
	/// the wedge's slide as the guest stated it and as drawn — what a wedge drawn empty is read from.
	/// </summary>
	private void SayModWheel(Engine_UiScreen doc, int player, (int Title, int[] Icons)[] items, List<ModInput.Action> entries, uint core,
		string?[] told)
	{
		var line = new System.Text.StringBuilder();
		line.Append("[mod-wheel] seat ").Append(player).Append(" (player ").Append(ModInput.PadPlayer(player)).Append(") page ")
			.Append(ModWheel.PageOf(player))
			.Append(" of ").Append(entries.Count).Append(" entries, core mask 0x").Append(core.ToString("X"));
		for (int sector = 0; sector < items.Length && sector < ModWheel.CloseSector; ++sector)
		{
			int title = items[sector].Title;
			string guest = title >= 0 && title < told.Length ? told[title] ?? "-" : "?";
			int wedge = doc.Document is { } file ? _wheelItems.ItemOrdinal(file, Engine_UiWheelItems.RingPath, sector) : -1;
			int stated = _hudStand?.Slides is { } stood && wedge >= 0 && wedge < stood.Length ? stood[wedge] : -1;
			int slide = _hudSlides is { } drawn && wedge >= 0 && wedge < drawn.Length ? drawn[wedge] : -1;
			line.Append(" | ").Append(sector).Append(": title #").Append(title).Append(" (guest '").Append(guest).Append("', ")
				.Append(items[sector].Icons.Length).Append(" quad(s), slide ").Append(stated).Append(" drawn ").Append(slide).Append(") ");
			if (ModWheel.CoreAt(player, sector) is { } fixedEntry)
			{
				line.Append("core '").Append(fixedEntry.Label).Append('\'');
				continue;
			}

			int entry = ModWheel.EntryAt(ModWheel.PageOf(player), sector, entries.Count, core);
			line.Append(entry >= 0 ? $"entry {entry} '{entries[entry].Wheel}' -> '{ModText.Game(entries[entry].Wheel)}' icon '{entries[entry].WheelIcon}'" : "none");
		}

		string said = line.ToString();
		if (said != _modWheelSaid)
		{
			_modWheelSaid = said;
			GD.Print(said);
		}
	}

	/// <summary>The HUD's textures, with the expression groups' icons off the wedges while the mod wheel stands.</summary>
	private uint[] ModWheelIcons(Engine_UiScreen doc, uint[] textures)
	{
		int player = ModWheel.OpenPlayer;
		_modWheelBlanked = player != 0;
		if (player == 0 || ModWheelItems(doc) is not { Length: > 0 } items)
		{
			return textures;
		}

		if (_modWheelBlank == 0u)
		{
			var clear = Image.CreateEmpty(1, 1, false, Image.Format.Rgba8);
			_modWheelBlank = Engine_UiHostTextures.Register(
				Refii.Textures.Engine_TextureUpload.CreateFromImageSafe(clear));
		}

		List<ModInput.Action> entries = ModWheel.Entries(player);
		uint core = ModWheel.CoreMask(player);
		for (int sector = 0; sector < items.Length && sector < ModWheel.CloseSector; ++sector)
		{
			uint shown;
			if (ModWheel.CoreAt(player, sector) is { } fixedEntry)
			{
				shown = ModWheelIcon(fixedEntry.Icon);
			}
			else
			{
				int entry = ModWheel.EntryAt(ModWheel.PageOf(player), sector, entries.Count, core);
				shown = entry >= 0 ? ModWheelIcon(entries[entry].WheelIcon) : _modWheelBlank;
			}

			foreach (int icon in items[sector].Icons)
			{
				if (icon < textures.Length && textures[icon] != 0u)
				{
					textures[icon] = shown;
				}
			}

			// The element SetItem puts an item's picture on (`expressions`, 0x826ac69c), whether or not the guest
			// filled this wedge: a hero with fewer expression groups leaves it without a texture.
			int own = doc.Document is { } file
				? _wheelItems.OrdinalsOf(file, new Engine_UiWheelItems.Item(Engine_UiWheelItems.RingPath, sector, string.Empty, 0u, string.Empty)).Icon
				: -1;
			if (own >= 0 && own < textures.Length && (ModWheel.CoreAt(player, sector) is not null ||
				ModWheel.EntryAt(ModWheel.PageOf(player), sector, entries.Count, core) >= 0))
			{
				textures[own] = shown;
			}
		}

		return textures;
	}

	private readonly Dictionary<string, uint> _modWheelIconKeys = new(System.StringComparer.Ordinal);

	/// <summary>The stated texture for an entry's picture; the blank one for none, or one that does not load.</summary>
	private uint ModWheelIcon(string path)
	{
		if (path.Length == 0)
		{
			return _modWheelBlank;
		}

		if (!_modWheelIconKeys.TryGetValue(path, out uint key))
		{
			key = Engine_HudModPieces.LoadAnyTexture(path) is { } texture ? Engine_UiHostTextures.Register(texture) : _modWheelBlank;
			_modWheelIconKeys[path] = key;
		}

		return key;
	}

	/// <summary>
	/// The wheel's eight wedges, in the guest's sector order: the first eight text elements under
	/// `wheelmenu` are their titles, and each wedge's quads are the elements its title stands among.
	/// </summary>
	private (int Title, int[] Icons)[]? ModWheelItems(Engine_UiScreen doc)
	{
		if (ReferenceEquals(_modWheelDoc, doc))
		{
			return _modWheelItems;
		}

		_modWheelDoc = doc;
		_modWheelItems = null;
		UiNode? wheel = null;
		foreach (UiNode node in doc.Nodes)
		{
			if (node.Name == Fable2HudLayout.ExpressionWheelName)
			{
				wheel = node;
				break;
			}
		}

		if (wheel is null)
		{
			GD.PushWarning("[mod-wheel] hud has no wheelmenu; the wheel keeps the game's entries");
			return null;
		}

		var titles = new List<UiNode>();
		CollectTitles(wheel, titles);
		if (titles.Count < ModWheel.CloseSector + 1)
		{
			GD.PushWarning($"[mod-wheel] wheelmenu has {titles.Count} text element(s), not the eight wedges");
			return null;
		}

		titles.RemoveRange(ModWheel.CloseSector + 1, titles.Count - (ModWheel.CloseSector + 1));
		var items = new (int, int[])[titles.Count];
		for (int i = 0; i < titles.Count; ++i)
		{
			UiNode wedge = titles[i];
			while (wedge.Parent is { } parent && !ReferenceEquals(parent, wheel) && TitlesUnder(parent, titles) == 1)
			{
				wedge = parent;
			}

			var quads = new List<int>();
			CollectQuads(wedge, quads);
			items[i] = (titles[i].Ordinal, quads.ToArray());
		}

		_modWheelItems = items;
		return items;
	}

	private static void CollectTitles(UiNode node, List<UiNode> into)
	{
		foreach (UiNode child in node.Children)
		{
			if (child.Text is not null)
			{
				into.Add(child);
			}

			CollectTitles(child, into);
		}
	}

	private static int TitlesUnder(UiNode node, List<UiNode> titles)
	{
		int count = titles.Contains(node) ? 1 : 0;
		foreach (UiNode child in node.Children)
		{
			count += TitlesUnder(child, titles);
		}

		return count;
	}

	private static void CollectQuads(UiNode node, List<int> into)
	{
		if (node.Quad is not null)
		{
			into.Add(node.Ordinal);
		}

		foreach (UiNode child in node.Children)
		{
			CollectQuads(child, into);
		}
	}
}
