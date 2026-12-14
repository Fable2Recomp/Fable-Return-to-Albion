using System;
using System.Collections.Generic;
using System.IO;
using Godot;
using Refii.Core;
using Refii.Launcher.Core;
using Refii.Launcher.Native;

namespace Refii.Launcher;

/// <summary>
/// Reusable DLC package list widget used by both <see cref="InstallDialog"/> and
/// <see cref="DlcManageDialog"/>. Validates Xbox 360 STFS Marketplace packages on add via
/// <see cref="SupportedDlc.TryQuickInspect"/> and tracks pending additions/removals without
/// touching disk until the install pipeline runs.
/// </summary>
public partial class DlcListControl : VBoxContainer
{
	private readonly Engine_Title _title;
	private readonly string _dlcRoot;
	private readonly Font? _font;
	private readonly int _fontSize;
	private readonly SmartStyle _style;
	private readonly bool _allowRemoveInstalled;
	private readonly int _listHeight;

	private readonly List<DlcPackage.InstalledDlc> _installed = new();
	private readonly List<(string Path, SupportedDlc.KnownDlc Dlc)> _queued = new();
	private readonly HashSet<string> _markedForRemoval = new(StringComparer.OrdinalIgnoreCase);

	private readonly List<EntryRef> _displayedEntries = new();
	private ItemList _list = null!;
	private Button _removeButton = null!;
	private Label _feedbackLabel = null!;

	private sealed record EntryRef(bool IsInstalled, string CanonicalId, string DisplayName, string FilePath);

	public event Action? Changed;

	public IReadOnlyList<string> QueuedPaths
	{
		get
		{
			var paths = new string[_queued.Count];
			for (int i = 0; i < _queued.Count; i++)
			{
				paths[i] = _queued[i].Path;
			}

			return paths;
		}
	}

	public IReadOnlyList<string> MarkedForRemovalIds => new List<string>(_markedForRemoval);

	public bool HasPendingChanges => _queued.Count > 0 || _markedForRemoval.Count > 0;

	public DlcListControl(
		Engine_Title title,
		string dlcRoot,
		Font? font,
		int fontSize,
		SmartStyle style,
		bool allowRemoveInstalled = true,
		int listHeight = 128)
	{
		_title = title;
		_dlcRoot = dlcRoot;
		_font = font;
		_fontSize = fontSize;
		_style = style;
		_allowRemoveInstalled = allowRemoveInstalled;
		_listHeight = listHeight;
	}

	public override void _Ready()
	{
		AddThemeConstantOverride("separation", 6);
		SizeFlagsHorizontal = SizeFlags.ExpandFill;

		_installed.Clear();
		_installed.AddRange(DlcPackage.ListInstalled(_title, _dlcRoot));

		_list = new ItemList
		{
			CustomMinimumSize = new Vector2(0, _listHeight),
			SizeFlagsHorizontal = SizeFlags.ExpandFill,
			SelectMode = ItemList.SelectModeEnum.Single,
		};
		Apply(_list, Math.Max(12, _fontSize - 2));
		var listFace = new StyleBoxFlat
		{
			BgColor = LauncherTokens.ParchmentLit,
			BorderColor = new Color(LauncherTokens.Gold, 0.4f),
		};
		listFace.SetBorderWidthAll(1);
		listFace.SetCornerRadiusAll(LauncherTokens.RadiusSm);
		listFace.ContentMarginLeft = 8;
		listFace.ContentMarginRight = 8;
		listFace.ContentMarginTop = 6;
		listFace.ContentMarginBottom = 6;
		_list.AddThemeStyleboxOverride("panel", listFace);
		_list.AddThemeColorOverride("font_color", LauncherTokens.Walnut);
		_list.AddThemeColorOverride("font_selected_color", LauncherTokens.Cream);
		_list.ItemSelected += _ => UpdateRemoveButtonState();
		AddChild(_list);

		var buttonRow = new HBoxContainer();
		buttonRow.AddThemeConstantOverride("separation", 8);
		AddChild(buttonRow);

		Button addFile = MakeActionButton("Add File...", OnAddFilePressed);
		buttonRow.AddChild(addFile);

		Button addFolder = MakeActionButton("Add Folder...", OnAddFolderPressed);
		buttonRow.AddChild(addFolder);

		_removeButton = MakeActionButton("Remove", OnRemovePressed);
		_removeButton.Disabled = true;
		buttonRow.AddChild(_removeButton);

		_feedbackLabel = new Label
		{
			Visible = false,
			AutowrapMode = TextServer.AutowrapMode.WordSmart,
		};
		Apply(_feedbackLabel, Math.Max(12, _fontSize - 2));
		_feedbackLabel.AddThemeColorOverride("font_color", _style.TextDisabled);
		AddChild(_feedbackLabel);

		RebuildList();
	}

	private void OnAddFilePressed()
	{
		NativeFilePicker.OpenFile(
			$"Select {_title.Name} Xbox 360 DLC Package",
			new[] { "* ; Xbox 360 STFS DLC package" },
			null,
			"LastDlcBrowseDir",
			path =>
			{
				if (!IsInstanceValid(this))
				{
					return;
				}

				if (SupportedDlc.TryQuickInspect(_title, path, out SupportedDlc.KnownDlc? match, out string error) &&
					match is not null)
				{
					QueuePackage(path, match);
					SetFeedback($"Queued {match.DisplayName}.", isError: false);
				}
				else
				{
					SetFeedback(error, isError: true);
				}

				RebuildList();
				Changed?.Invoke();
			});
	}

	private void OnAddFolderPressed()
	{
		NativeFilePicker.OpenDirectory(
			$"Select {_title.Name} Xbox 360 DLC Folder",
			null,
			"LastDlcBrowseDir",
			folder =>
			{
				if (!IsInstanceValid(this))
				{
					return;
				}

				DlcPackage.DiscoveryResult discovery = DlcPackage.DiscoverInDirectory(_title, folder);
				foreach ((string path, SupportedDlc.KnownDlc dlc) in discovery.Valid)
				{
					QueuePackage(path, dlc);
				}

				if (discovery.Valid.Count > 0)
				{
					string note = discovery.Skipped.Count > 0
						? $"Queued {discovery.Valid.Count} DLC package(s); skipped {discovery.Skipped.Count} other file(s)."
						: $"Queued {discovery.Valid.Count} DLC package(s).";
					SetFeedback(note, isError: false);
				}
				else
				{
					string reason = discovery.Skipped.Count > 0
						? discovery.Skipped[0].Reason
						: "No recognized Xbox 360 STFS DLC packages were found in that folder.";
					SetFeedback(reason, isError: true);
				}

				RebuildList();
				Changed?.Invoke();
			});
	}

	private void OnRemovePressed()
	{
		int[] selected = _list.GetSelectedItems();
		if (selected.Length == 0)
		{
			return;
		}

		int idx = selected[0];
		if (idx < 0 || idx >= _displayedEntries.Count)
		{
			return;
		}

		EntryRef entry = _displayedEntries[idx];
		if (!entry.IsInstalled)
		{
			_queued.RemoveAll(q => string.Equals(q.Dlc.CanonicalId, entry.CanonicalId, StringComparison.OrdinalIgnoreCase));
			SetFeedback($"Removed {entry.DisplayName} from queue.", isError: false);
		}
		else if (_allowRemoveInstalled)
		{
			if (!_markedForRemoval.Add(entry.CanonicalId))
			{
				_markedForRemoval.Remove(entry.CanonicalId);
			}
		}

		RebuildList();
		Changed?.Invoke();
	}

	private void QueuePackage(string path, SupportedDlc.KnownDlc dlc)
	{
		_markedForRemoval.Remove(dlc.CanonicalId);
		int existingIndex = _queued.FindIndex(q =>
			string.Equals(q.Dlc.CanonicalId, dlc.CanonicalId, StringComparison.OrdinalIgnoreCase));
		if (existingIndex >= 0)
		{
			_queued[existingIndex] = (path, dlc);
		}
		else
		{
			_queued.Add((path, dlc));
		}
	}

	private void RebuildList()
	{
		_list.Clear();
		_displayedEntries.Clear();

		var queuedIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
		foreach ((_, SupportedDlc.KnownDlc dlc) in _queued)
		{
			queuedIds.Add(dlc.CanonicalId);
		}

		foreach (DlcPackage.InstalledDlc installed in _installed)
		{
			if (queuedIds.Contains(installed.CanonicalId))
			{
				continue;
			}

			string tag = _markedForRemoval.Contains(installed.CanonicalId)
				? "Will remove"
				: "Installed";
			_displayedEntries.Add(new EntryRef(true, installed.CanonicalId, installed.DisplayName, installed.DirectoryPath));
			_list.AddItem($"{installed.DisplayName} — {tag}");
		}

		foreach ((string path, SupportedDlc.KnownDlc dlc) in _queued)
		{
			bool overwrites = _installed.Exists(i =>
				string.Equals(i.CanonicalId, dlc.CanonicalId, StringComparison.OrdinalIgnoreCase));
			string tag = overwrites ? "Queued (reinstall)" : "Queued";
			_displayedEntries.Add(new EntryRef(false, dlc.CanonicalId, dlc.DisplayName, path));
			_list.AddItem($"{dlc.DisplayName} — {tag}");
		}

		if (_displayedEntries.Count == 0)
		{
			_list.AddItem("No DLC packages selected.");
			_list.SetItemDisabled(0, true);
		}

		UpdateRemoveButtonState();
	}

	private void UpdateRemoveButtonState()
	{
		int[] selected = _list.GetSelectedItems();
		if (selected.Length == 0 || selected[0] < 0 || selected[0] >= _displayedEntries.Count)
		{
			_removeButton.Text = "Remove";
			_removeButton.Disabled = true;
			return;
		}

		EntryRef entry = _displayedEntries[selected[0]];
		if (!entry.IsInstalled)
		{
			_removeButton.Text = "Remove";
			_removeButton.Disabled = false;
		}
		else if (_allowRemoveInstalled)
		{
			_removeButton.Text = _markedForRemoval.Contains(entry.CanonicalId) ? "Keep" : "Remove";
			_removeButton.Disabled = false;
		}
		else
		{
			_removeButton.Text = "Remove";
			_removeButton.Disabled = true;
		}
	}

	private void SetFeedback(string message, bool isError)
	{
		_feedbackLabel.Visible = !string.IsNullOrEmpty(message);
		_feedbackLabel.Text = message;
		_feedbackLabel.AddThemeColorOverride(
			"font_color",
			isError ? LauncherTokens.Crimson : LauncherTokens.Sepia);
	}

	private Button MakeActionButton(string text, Action onPressed)
	{
		var button = new Button
		{
			Text = text,
			CustomMinimumSize = new Vector2(104, 32),
			MouseDefaultCursorShape = CursorShape.PointingHand,
		};
		Apply(button, Math.Max(12, _fontSize - 1));

		var normal = new StyleBoxFlat
		{
			BgColor = new Color(0, 0, 0, 0),
			BorderColor = LauncherTokens.Sepia,
		};
		normal.SetBorderWidthAll(1);
		normal.SetCornerRadiusAll(LauncherTokens.RadiusSm);
		normal.ContentMarginLeft = 10;
		normal.ContentMarginRight = 10;

		var hover = new StyleBoxFlat
		{
			BgColor = new Color(LauncherTokens.Gold, 0.15f),
			BorderColor = LauncherTokens.Gold,
		};
		hover.SetBorderWidthAll(1);
		hover.SetCornerRadiusAll(LauncherTokens.RadiusSm);
		hover.ContentMarginLeft = 10;
		hover.ContentMarginRight = 10;

		var disabled = new StyleBoxFlat
		{
			BgColor = new Color(0.3f, 0.3f, 0.3f, 0.25f),
		};
		disabled.SetCornerRadiusAll(LauncherTokens.RadiusSm);
		disabled.ContentMarginLeft = 10;
		disabled.ContentMarginRight = 10;

		button.AddThemeStyleboxOverride("normal", normal);
		button.AddThemeStyleboxOverride("hover", hover);
		button.AddThemeStyleboxOverride("pressed", hover);
		button.AddThemeStyleboxOverride("disabled", disabled);
		button.AddThemeColorOverride("font_color", LauncherTokens.Walnut);
		button.AddThemeColorOverride("font_hover_color", LauncherTokens.GoldInk);
		button.AddThemeColorOverride("font_disabled_color", LauncherTokens.Sepia);
		button.Pressed += onPressed;
		return button;
	}

	private void Apply(Control control, int size)
	{
		if (_font is not null)
		{
			control.AddThemeFontOverride("font", _font);
		}

		control.AddThemeFontSizeOverride("font_size", size);
	}
}
