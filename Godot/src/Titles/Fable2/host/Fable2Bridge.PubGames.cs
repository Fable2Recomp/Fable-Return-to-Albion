using Godot;
using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Text;
using Refii.Core;
using Refii.Text;
using Refii.Ui;
using static Refii.Ui.Engine_UiModel;

namespace Refii.Titles.Fable2;

using Refii.Host;
using static Refii.Host.HostBridge;

public static partial class Fable2Bridge
{
	/// <summary>
	/// What the guest's pub-game manager currently says. §the pub games are the guest's, not ours.
	/// </summary>
	/// <remarks>
	/// The guest drives the whole lifecycle — which game, which variation, which pad and
	/// language, seeding the bank from the hero's gold, and settling it afterwards. Godot claims
	/// the games (<see cref="ClaimPubGames"/>), which takes the Scaleform module out of the
	/// guest's pump (<c>Fable2/src/vfs/src/hooks/pubgame_pump.cpp</c>): the guest still walks 1 → 2 → 3,
	/// Godot's game plays while it sits in 3, and the game's own fscommands — posted through
	/// <see cref="PostPubGameCommand"/> — carry it to 6 and the settle at 9.
	/// </remarks>
	public readonly record struct PubGameState(
		uint Stage, uint Profile, long Gold, long Debt, string Game, string Variation)
	{
		/// <summary>The session is up and nobody is drawing it yet.</summary>
		public bool WantsHost => Stage == RunningStage && Profile != 0;

		/// <summary>The state the session plays in; the pump enters it from 2 once per session.</summary>
		public const uint RunningStage = 3;

		/// <summary>
		/// True while a session is live and the host should keep drawing.
		/// </summary>
		/// <remarks>
		/// 3 is play; 4 and 5 are the save a holdings update triggers (the tick saves in 4, the
		/// pump hands back EndSave in 5); 7 and 8 are the guest ending the session itself. 2 comes
		/// before the board exists and 6 and 9 after it is gone.
		/// </remarks>
		public bool IsLive => Stage is 3 or 4 or 5 or 7 or 8;
	}

	/// <summary>What Godot's game says, in the guest's fscommand handler's own terms.</summary>
	/// <remarks>Each is one branch of <c>sub_82EF2AC0</c>; see <c>pubgame_pump.cpp</c>.</remarks>
	public enum PubGameCommand : uint
	{
		PlaySound = 1,
		PauseSound = 2,
		Holdings = 3,
		Points = 4,
		Rank = 5,
		SoundVolume = 6,
		MusicVolume = 7,
		GameOver = 8,
	}

	/// <summary>What the pump would have told the movie.</summary>
	[System.Flags]
	public enum PubGameEvent : uint
	{
		None = 0,

		/// <summary>2 → 3: the session is up.</summary>
		Running = 1,

		/// <summary>State 5: the save a holdings update started has finished — <c>pubGame.EndSave</c>.</summary>
		SaveEnded = 2,

		/// <summary>A holdings update arrived outside state 3, so no save follows it.</summary>
		SaveSkipped = 4,

		/// <summary>State 7: the guest is ending the session — <c>pubGame.EndGame</c>.</summary>
		EndGame = 8,
	}

	/// <summary>
	/// What <c>sub_82EF18A0</c> hands the movie before <c>pubGame.Run</c>.
	/// </summary>
	/// <remarks>
	/// <see cref="Points"/> is the profile's three per-game slots; the game reads the one its
	/// settings name as <c>gameIndex</c>, and the total is the sum of all three
	/// (<c>sub_82EE8710</c>). <see cref="SoundVolume"/> and <see cref="MusicVolume"/> are 0..1 —
	/// the movie is handed <c>(int)(v * 10)</c>. <see cref="Items"/> bit N means
	/// <c>pubGame.TournamentItemWon(N)</c>.
	/// </remarks>
	public readonly record struct PubGameProfile(
		string Name, long Rank, long[] Points, uint Items, uint Pad,
		float SoundVolume, float MusicVolume, long StartingGold, long StartingDebt, string Language)
	{
		public int TotalPoints => (int)(Points[0] + Points[1] + Points[2]);
	}

	public static PubGameState? GetPubGame()
	{
		if (!IsGuestUp)
		{
			return null;
		}

		// Polled every frame by the Android host: the buffers are kept per thread.
		uint[] values = _pubGameValues ??= new uint[6];
		byte[] name = _pubGameName ??= new byte[64];
		byte[] variation = _pubGameVariation ??= new byte[64];

		try
		{
			if (RefiiHostGetPubGame(
				values, name, (uint)name.Length, variation, (uint)variation.Length) == 0)
			{
				return null;
			}
		}
		catch (EntryPointNotFoundException)
		{
			return null;
		}

		// High word first: the guest is big endian and these are int64.
		long gold = ((long)values[2] << 32) | values[3];
		long debt = ((long)values[4] << 32) | values[5];

		return new PubGameState(
			values[0], values[1], gold, debt, HostBridge.Ascii(name), HostBridge.Ascii(variation));
	}

	/// <summary>Reads what the movie would be handed at start, or null when there is no profile.</summary>
	public static PubGameProfile? GetPubGameProfile()
	{
		if (!IsGuestUp)
		{
			return null;
		}

		var values = new uint[14];
		var name = new byte[256];
		var language = new byte[4];
		try
		{
			if (RefiiHostGetPubGameProfile(
				values, name, (uint)name.Length, language, (uint)language.Length) == 0)
			{
				return null;
			}
		}
		catch (EntryPointNotFoundException)
		{
			return null;
		}

		static long Wide(uint high, uint low) => ((long)high << 32) | low;

		int nameLength = System.Array.IndexOf(name, (byte)0);
		return new PubGameProfile(
			nameLength <= 0 ? string.Empty : System.Text.Encoding.UTF8.GetString(name, 0, nameLength),
			Wide(values[0], values[1]),
			[Wide(values[2], values[3]), Wide(values[4], values[5]), Wide(values[6], values[7])],
			values[8],
			values[9],
			BitConverter.UInt32BitsToSingle(values[10]),
			BitConverter.UInt32BitsToSingle(values[11]),
			(int)values[12],
			(int)values[13],
			HostBridge.Ascii(language));
	}

	/// <summary>
	/// Tells the guest Godot plays the pub games, so its pump never creates the Scaleform movie.
	/// </summary>
	public static bool ClaimPubGames(bool claimed)
	{
		if (!IsGuestUp)
		{
			return false;
		}

		try
		{
			return RefiiHostClaimPubGames(claimed ? 1 : 0) != 0;
		}
		catch (EntryPointNotFoundException)
		{
			return false;
		}
	}

	/// <summary>Hands the guest one fscommand from Godot's game.</summary>
	public static void PostPubGameCommand(
		PubGameCommand kind, string? text = null,
		double n0 = 0, double n1 = 0, double n2 = 0, long i0 = 0, long i1 = 0)
	{
		if (!IsGuestUp)
		{
			return;
		}

		try
		{
			RefiiHostPostPubGameCommand((uint)kind, text ?? string.Empty, n0, n1, n2, i0, i1);
		}
		catch (EntryPointNotFoundException)
		{
		}
	}

	/// <summary>What the pump told the movie since the last call.</summary>
	public static PubGameEvent TakePubGameEvents()
	{
		if (!IsGuestUp)
		{
			return PubGameEvent.None;
		}

		try
		{
			return (PubGameEvent)RefiiHostTakePubGameEvents();
		}
		catch (EntryPointNotFoundException)
		{
			return PubGameEvent.None;
		}
	}

}
