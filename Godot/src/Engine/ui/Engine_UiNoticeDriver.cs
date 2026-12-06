using System;
using System.Globalization;
using System.Text;
using Godot;
using Refii.Host;

namespace Refii.Ui;

/// <summary>
/// Shared queued notice driver forwarding <see cref="Engine_UiNotices"/> entries to the guest's
/// native TopBox command channel while in game.
/// </summary>
public partial class Engine_UiNoticeDriver : Node
{
	private double _remaining;

	public override void _Process(double delta)
	{
		if (Engine_UiNotices.Current is not null)
		{
			_remaining -= delta;
			if (_remaining <= 0)
			{
				Engine_UiNotices.Finish(0);
			}

			return;
		}

		if (!HostBridge.IsInGame || Engine_UiNotices.TakeNext() is not { } next)
		{
			return;
		}

		if (!Engine_UiModBoxes.PlayedHere(next.Player))
		{
			Engine_UiNotices.Finish(-1);
			return;
		}

		string text = Convert.ToBase64String(Encoding.UTF8.GetBytes(next.Body));
		HostBridge.PostModCommand(string.Create(CultureInfo.InvariantCulture,
			$"topbox_notice {next.Seconds * 1000f:0} {text}"));
		_remaining = next.Seconds;
	}
}
