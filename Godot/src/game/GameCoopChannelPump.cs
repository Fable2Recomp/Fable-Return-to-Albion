using System;
using Refii.Host;
using Refii.Level;

namespace Refii.Game;

/// <summary>
/// Shared Refii co-op channel node pumping player state lines and <see cref="Engine_CoopWeather"/>
/// replication over <see cref="HostBridge"/>.
/// </summary>
public partial class GameCoopChannelPump : Godot.Node
{
	private readonly Engine_CoopWeather _weather = new();
	private double _accumDelta;

	public Func<bool, string, string, string, string, string>? BuildWeatherModCommand { get; init; }

	public override void _Process(double delta)
	{
		_accumDelta += delta;
		if (!Refii.Core.Engine_GuestFrame.Changed)
		{
			return;
		}

		double stepDelta = _accumDelta;
		_accumDelta = 0.0;

		uint owner = HostBridge.PlayerOwned();
		bool online = owner is 1u or 2u;
		bool client = owner == 2u;
		if (!online)
		{
			// Solo offline play has no co-op peer transport or outgoing channel to poll.
			return;
		}

		if (HostBridge.IsInGame)
		{
			_weather.Drive(stepDelta, online, client,
				(remote, seconds, level, weather, previous) =>
				{
					string cmd = BuildWeatherModCommand is not null
						? BuildWeatherModCommand(remote, seconds, level, weather, previous)
						: $"dynamic_weather {(remote ? 1 : 0)} {seconds} {Word(level)} {Word(weather)} {Word(previous)}";
					HostBridge.PostModCommand(cmd);
				},
				HostBridge.CoopSend);
		}

		while (HostBridge.CoopReceive() is { } message)
		{
			if (!Engine_CoopWeather.Take(message, client))
			{
				HostBridge.PlayerStateReceive(message);
			}
		}

		string[] lines = HostBridge.PlayerStateOutgoing();
		foreach (string line in lines)
		{
			HostBridge.CoopSend(line);
		}
	}

	private static string Word(string text) => text.Length == 0 ? "-" : text.Replace(' ', '_');
}
