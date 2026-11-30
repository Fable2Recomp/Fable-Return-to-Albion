namespace Refii.Tests.Modding;

using System;
using System.IO;
using System.Linq;
using GdUnit4;
using static GdUnit4.Assertions;
using Refii.Mods;

/// <summary>
/// SPELL_CHARGE_LEVEL WHILE THE BUTTON IS HELD. The game reads the charge time
/// (CECSpellManager_ChargeLevelFromTime) only at the release; while held it states the charge's tier
/// in the spell manager through one writer (TU1 sub_8253EEE0 / disc sub_82429920, named
/// rex_CECSpellManager_AdvanceChargeTier), which the HUD's spells column reads. The event is raised
/// there, once per change, where the hero is played; and spell_charge_ended is the charge's last word:
/// a released end waits for the release action's cascade read, and the release's reads after it are
/// not raised. Spell Weaving's partner glyph (ui/hud.json, mod/init.lua) is drawn from exactly these
/// two events.
/// </summary>
[TestSuite]
public class SpellChargeLevelHeldTests
{
	private static string? RepoRoot()
	{
		string? at = AppContext.BaseDirectory;
		for (int i = 0; i < 12 && at != null; i++)
		{
			if (File.Exists(Path.Combine(at, "Fable2", "src", "vfs", "include", "core", "refii_mod_events.h")))
			{
				return at;
			}

			at = Path.GetDirectoryName(at.TrimEnd(Path.DirectorySeparatorChar));
		}

		return null;
	}

	private static string Bus(string root) =>
		File.ReadAllText(Path.Combine(root, "Fable2", "src", "vfs", "src", "hooks", "mod_events.cpp"));

	/// <summary>The body of one REX_EXTERN in the bus, up to the next one.</summary>
	private static string Hook(string bus, string name)
	{
		int at = bus.IndexOf("REX_EXTERN(" + name + ")", StringComparison.Ordinal);
		AssertThat(at >= 0).OverrideFailureMessage(name + " is not hooked in mod_events.cpp").IsTrue();
		int next = bus.IndexOf("REX_EXTERN(", at + 11, StringComparison.Ordinal);
		return next < 0 ? bus[at..] : bus[at..next];
	}

	[TestCase]
	public void TheHeldTierIsASeamInBothBuilds()
	{
		ModApiEvent level = ModApi.Find("spell_charge_level")!;
		AssertThat(level.Kind).IsEqual(16);
		AssertThat(level.SeamFunctions.Contains("rex_CECSpellManager_AdvanceChargeTier")).IsTrue();
		AssertThat(level.SeamFunctions.Contains("rex_CECSpellManager_ChargeLevelFromTime")).IsTrue();
		// The contract says when, and no longer claims every frame.
		AssertThat(level.Summary.Contains("every frame", StringComparison.Ordinal)).IsFalse();
		AssertThat(level.Summary.Contains("WHILE HELD", StringComparison.Ordinal)).IsTrue();
		AssertThat(level.Summary.Contains("once per change", StringComparison.Ordinal)).IsTrue();
		AssertThat(level.Summary.Contains("Never after the charge's spell_charge_ended", StringComparison.Ordinal)).IsTrue();
		AssertThat(ModApi.Find("spell_charge_ended")!.Summary.Contains("last word", StringComparison.Ordinal)).IsTrue();

		if (RepoRoot() is not { } root)
		{
			return;
		}

		// The same body at the same offsets in both executables (IDA, HF2 notes): TU1 and disc rows.
		string tu1 = File.ReadAllText(Path.Combine(root, "Fable2", "versions", "Fable2TU1", "refii_config.toml"));
		string disc = File.ReadAllText(Path.Combine(root, "Fable2", "versions", "Fable2", "refii_config.toml"));
		AssertThat(tu1.Contains("0x8253EEE0 = { name = \"rex_CECSpellManager_AdvanceChargeTier\" }", StringComparison.Ordinal)).IsTrue();
		AssertThat(disc.Contains("0x82429920 = { name = \"rex_CECSpellManager_AdvanceChargeTier\" }", StringComparison.Ordinal)).IsTrue();
		AssertThat(tu1.Contains("0x8253E4B8 = { name = \"rex_CECSpellManager_ChargeLevelFromTime\" }", StringComparison.Ordinal)).IsTrue();
		AssertThat(disc.Contains("0x82428EF8 = { name = \"rex_CECSpellManager_ChargeLevelFromTime\" }", StringComparison.Ordinal)).IsTrue();

		string reference = File.ReadAllText(Path.Combine(root, "Godot", "docs", "modding", "reference-events.md"));
		string row = reference.Split('\n').Single(l => l.StartsWith("| 16 | SpellChargeLevel / spell_charge_level |", StringComparison.Ordinal));
		AssertThat(row.Contains("Every frame", StringComparison.Ordinal)).IsFalse();
		AssertThat(row.Contains("**While held**", StringComparison.Ordinal)).IsTrue();
		AssertThat(row.Contains("rex_CECSpellManager_AdvanceChargeTier", StringComparison.Ordinal)).IsTrue();
	}

	[TestCase]
	public void TheHoldRaisesTheLevelOncePerChangeWhereTheHeroIsPlayed()
	{
		if (RepoRoot() is not { } root)
		{
			return;
		}

		string bus = Bus(root);
		AssertThat(bus.Contains("PPC_EXTERN_FUNC(__imp__rex_CECSpellManager_AdvanceChargeTier);", StringComparison.Ordinal)).IsTrue();
		string hold = Hook(bus, "rex_CECSpellManager_AdvanceChargeTier");
		// After the game's own advance, from the count it wrote (+0x16C), for a hero played here.
		int original = hold.IndexOf("__imp__rex_CECSpellManager_AdvanceChargeTier(ctx, base);", StringComparison.Ordinal);
		int read = hold.IndexOf("Load32(base, manager + kManagerChargedCount)", StringComparison.Ordinal);
		int dispatch = hold.IndexOf("Dispatch(e);", StringComparison.Ordinal);
		AssertThat(original >= 0 && read > original && dispatch > read).IsTrue();
		AssertThat(hold.Contains("SpellChargeLevelEvent e{};", StringComparison.Ordinal)).IsTrue();
		AssertThat(hold.Contains("ChargeWordsOf(player)", StringComparison.Ordinal)).IsTrue();
		AssertThat(hold.Contains("if (level == words->held_level) {", StringComparison.Ordinal)).IsTrue();
		AssertThat(hold.Contains("e.player = player;", StringComparison.Ordinal)).IsTrue();
		// Played here: player one, a couch player two, an online joiner's own hero; never the other machine's clone.
		AssertThat(bus.Contains("(player == 1 || player == 2) && refii_mod_player_here(player) != 0 ? &g_charge_words[player - 1] : nullptr",
			StringComparison.Ordinal)).IsTrue();
		AssertThat(bus.Contains("constexpr uint32_t kManagerChargedCount = 0x16C;", StringComparison.Ordinal)).IsTrue();
		AssertThat(bus.Contains("constexpr uint32_t kManagerFirstSlot = 0x168;", StringComparison.Ordinal)).IsTrue();

		// A new hold (the charging state's entry) starts its levels again, after the last charge's end.
		string state = Hook(bus, "rex_CECSpellManager_SetState");
		int begin = state.IndexOf("if (state == kStateCharging && manager != 0) {", StringComparison.Ordinal);
		int flush = state.IndexOf("FlushChargeEnded(ctx, base, player);", StringComparison.Ordinal);
		int setState = state.IndexOf("__imp__rex_CECSpellManager_SetState(ctx, base);", StringComparison.Ordinal);
		AssertThat(begin >= 0 && flush > begin && setState > flush).IsTrue();
		AssertThat(state.Contains("words->held_level = -1;", StringComparison.Ordinal)).IsTrue();
		AssertThat(bus.Contains("constexpr int32_t kStateCharging = 2;", StringComparison.Ordinal)).IsTrue();
	}

	/// <summary>The level a hold means, as HeldChargeLevel states it (the release's floor of one slot).</summary>
	[TestCase]
	public void TheHeldLevelIsTheSlotAReleaseWouldCast()
	{
		if (RepoRoot() is not { } root)
		{
			return;
		}

		string bus = Bus(root);
		AssertThat(bus.Contains("const int32_t count = charged < 1 ? 1 : (charged > 5 ? 5 : charged);\n  return count - 1;", StringComparison.Ordinal)).IsTrue();
		// The same rule, worked: nothing charged yet and the first tier charged both cast slot 0.
		foreach ((int charged, int level) in new[] { (0, 0), (1, 0), (2, 1), (3, 2), (5, 4), (7, 4), (-1, 0) })
		{
			int count = charged < 1 ? 1 : (charged > 5 ? 5 : charged);
			AssertThat(count - 1).IsEqual(level);
		}
	}

	[TestCase]
	public void TheEndIsTheChargesLastWord()
	{
		if (RepoRoot() is not { } root)
		{
			return;
		}

		string bus = Bus(root);
		// A released end is held for the cascade's read; an unreleased one is raised at once.
		string end = Hook(bus, "rex_CAction_End");
		AssertThat(end.Contains("AnySubscriber(REFII_EVENT_SPELL_CHARGE_LEVEL)", StringComparison.Ordinal)).IsTrue();
		AssertThat(end.Contains("words->end_pending = true;", StringComparison.Ordinal)).IsTrue();
		AssertThat(end.Contains("RaiseChargeEnded(ctx, base, player, entity, false);", StringComparison.Ordinal)).IsTrue();
		AssertThat(end.Contains("SpellChargeEndedEvent e{};", StringComparison.Ordinal)).OverrideFailureMessage("the end is raised in one place, RaiseChargeEnded").IsFalse();

		// The release's reads: the cascade's own read (into the manager) raises its level, THEN the held end;
		// a read of a release that has spoken is not raised.
		string release = Hook(bus, "rex_CECSpellManager_ChargeLevelFromTime");
		int spoken = release.IndexOf("words->spoken_manager == manager && words->spoken_tick == g_tick", StringComparison.Ordinal);
		int raise = release.IndexOf("Dispatch(e);", StringComparison.Ordinal);
		int cascade = release.IndexOf("count_out == manager + kManagerChargedCount", StringComparison.Ordinal);
		int last = release.IndexOf("RaiseChargeEnded(ctx, base, player, words->end_caster, true);", StringComparison.Ordinal);
		AssertThat(spoken >= 0 && raise > spoken && cascade > raise && last > cascade).IsTrue();
		AssertThat(release.Contains("first_out == manager + kManagerFirstSlot", StringComparison.Ordinal)).IsTrue();
		// The cap a subscriber writes still reaches the count (or the first slot in single-slot mode).
		AssertThat(release.Contains("refii::mods::StoreU32(base, count_out, static_cast<uint32_t>(clamped + 1));", StringComparison.Ordinal)).IsTrue();

		// A release action that never reads: the end is raised after kChargeEndWaitTicks, in the tick, before Tick.
		AssertThat(bus.Contains("constexpr uint32_t kChargeEndWaitTicks = 8;", StringComparison.Ordinal)).IsTrue();
		int pump = bus.IndexOf("  PumpChargeWords(ctx, base);", StringComparison.Ordinal);
		int tick = bus.IndexOf("  TickEvent tick{};", StringComparison.Ordinal);
		AssertThat(pump >= 0 && tick > pump).IsTrue();
		AssertThat(bus.Contains("if (words.end_pending && g_tick - words.end_tick >= kChargeEndWaitTicks) {", StringComparison.Ordinal)).IsTrue();
	}

	/// <summary>
	/// Spell Weaving's glyph is the mod's statement of these two events: the level's partner while
	/// charging, -1 at the end. With the level raised while held, it shows while a slot with a partner
	/// is charging and goes at the end.
	/// </summary>
	[TestCase]
	public void TheGlyphFollowsTheHeldLevelAndTheEnd()
	{
		if (RepoRoot() is not { } root)
		{
			return;
		}

		string mod = Path.Combine(root, "Fable2", "mods-src", "spell_weaving");
		if (!Directory.Exists(mod))
		{
			return;
		}

		string lua = File.ReadAllText(Path.Combine(mod, "mod", "init.lua"));
		int level = lua.IndexOf("Refii.on(\"spell_charge_level\", function(e)", StringComparison.Ordinal);
		int ended = lua.IndexOf("Refii.on(\"spell_charge_ended\", function(e)", StringComparison.Ordinal);
		AssertThat(level >= 0 && ended > level).IsTrue();
		string onLevel = lua[level..ended];
		AssertThat(onLevel.Contains("Refii.player_set(p, \"spell_weaving.hud_partner\", HudPartner(p, e.level))", StringComparison.Ordinal)).IsTrue();
		string onEnded = lua[ended..lua.IndexOf("end)", ended, StringComparison.Ordinal)];
		AssertThat(onEnded.Contains("Refii.player_set(p, \"spell_weaving.hud_partner\", -1)", StringComparison.Ordinal)).IsTrue();
		AssertThat(onEnded.Contains("hud_slot[p] = -1", StringComparison.Ordinal)).IsTrue();

		string hud = File.ReadAllText(Path.Combine(mod, "ui", "hud.json"));
		AssertThat(hud.Contains("\"index\": \"player:spell_weaving.hud_partner\"", StringComparison.Ordinal)).IsTrue();
		AssertThat(hud.Contains("\"follow\": \"group.SpellCharging.SpellCharging\"", StringComparison.Ordinal)).IsTrue();
	}
}
