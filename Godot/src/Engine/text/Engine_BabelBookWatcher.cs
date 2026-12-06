using System;
using Godot;
using Refii.Assets;
using Refii.Core;
using Refii.Text;

namespace Refii.Ui;

/// <summary>
/// Shared watcher keeping the active <see cref="Engine_BabelDatabase"/> synchronized whenever the
/// guest culture or mounted assets change.
/// </summary>
public partial class Engine_BabelBookWatcher : Node
{
	public static Action<Engine_BabelDatabase>? OnBookLoaded { get; set; }

	public static Engine_BabelDatabase? Current
	{
		get
		{
			Refresh();
			return _strings;
		}
	}

	private static Engine_BabelDatabase? _strings;
	private static string _culture = string.Empty;
	private static bool _mounted;
	private static bool _read;

	public override void _Process(double delta) => Refresh();

	public static void Refresh()
	{
		bool mounted = Engine_GameAssets.Instance is { IsMounted: true };
		if (_read && _culture == Engine_GameCulture.Current && _mounted == mounted)
		{
			return;
		}

		_read = true;
		_culture = Engine_GameCulture.Current;
		_mounted = mounted;
		Engine_BabelDatabase? strings = Engine_UiPresentationHost.ReadStrings(
			Engine_GameData.Resolve(), diskFallback: true, out string source);
		if (strings is null)
		{
			return;
		}

		_strings = strings;
		OnBookLoaded?.Invoke(strings);
		GD.Print($"[strings] {strings.Count} strings in {_culture} {source}");
	}
}
