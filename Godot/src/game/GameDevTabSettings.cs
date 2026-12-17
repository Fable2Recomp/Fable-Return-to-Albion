using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using Godot;
using Refii.Core;
using Refii.Host;
using Refii.Launcher.Core;

namespace Refii.Game;

/// <summary>
/// Categorized, human-readable in-game Settings tab replacing the raw CVars table.
/// Surfaces friendly labels, dropdowns for enums, sliders with numeric inputs for ranges,
/// toggles for booleans, cross-category search, live in-memory application, and optional
/// persistence back to the active title's <c>refii.toml</c>.
/// </summary>
public partial class GameDevTabSettings : GameDevTab
{
	public override string Title => "Settings";

	public override double RefreshSeconds => 1.0;

	private const int ControlWidth = 240;
	private const int SpinWidth = 92;

	private static readonly Font MonoFont = new SystemFont { FontNames = new[] { "monospace" } };

	private sealed class RowBinding
	{
		public required DevSettingEntry Entry { get; set; }
		public required Button ResetButton { get; init; }
		public required Action<string> SyncControl { get; init; }
		public required Func<bool> IsEditing { get; init; }
	}

	private readonly LineEdit _search = new()
	{
		PlaceholderText = "Search settings by name, key, option, or description…",
		ClearButtonEnabled = true,
		SizeFlagsHorizontal = SizeFlags.ExpandFill,
	};
	private readonly CheckBox _modifiedOnly = new() { Text = "Modified only" };
	private readonly CheckBox _showAllRaw = new() { Text = "Show all raw CVars" };
	private readonly Button _saveBtn = new();

	private readonly HBoxContainer _categoryBar = new();
	private readonly Dictionary<DevSettingsCategory, Button> _categoryButtons = new();
	private readonly Label _searchBanner = new()
	{
		Visible = false,
		Modulate = new Color(0.95f, 0.82f, 0.45f),
	};

	private readonly ScrollContainer _scroll = new()
	{
		SizeFlagsVertical = SizeFlags.ExpandFill,
		SizeFlagsHorizontal = SizeFlags.ExpandFill,
		HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled,
	};
	private readonly VBoxContainer _list = new()
	{
		SizeFlagsHorizontal = SizeFlags.ExpandFill,
	};
	private readonly Label _status = new()
	{
		Modulate = new Color(0.76f, 0.82f, 0.88f),
		TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis,
	};

	private readonly HashSet<string> _collapsedSections = new(StringComparer.Ordinal);
	private readonly Dictionary<string, RowBinding> _bindings = new(StringComparer.OrdinalIgnoreCase);

	public const double DebounceDelaySeconds = 0.15;

	private DevSettingsCategory _activeCategory = DevSettingsCategory.Graphics;
	private List<DevSettingEntry> _allEntries = new();
	private string _builtSignature = string.Empty;
	private bool _syncing;
	private DevSettingEntry? _pendingDebouncedEntry;
	private string? _pendingDebouncedValue;
	private double _debounceRemaining;

	/// <summary>Returns true once the slider/spin debounce timer has elapsed and should flush. Pure.</summary>
	public static bool ShouldFlushDebouncedWrite(double remainingSeconds) => remainingSeconds <= 0.0;

	public GameDevTabSettings()
	{
		AddThemeConstantOverride("separation", 6);

		// 1. Top Toolbar
		var toolbar = new HBoxContainer();
		toolbar.AddThemeConstantOverride("separation", 6);
		toolbar.AddChild(_search);
		toolbar.AddChild(_modifiedOnly);
		toolbar.AddChild(_showAllRaw);

		_saveBtn.Text = $"Save to {Engine_Title.Active.ConfigFileName}";
		_saveBtn.TooltipText = $"Write current live settings to {Engine_Title.Active.ConfigFileName} on disk.";
		toolbar.AddChild(_saveBtn);
		AddChild(toolbar);

		// 2. Category Bar
		_categoryBar.AddThemeConstantOverride("separation", 4);
		foreach (DevSettingsCategory cat in GameDevSettingsModel.CategoryOrder)
		{
			var btn = new Button
			{
				Text = GameDevSettingsModel.CategoryTitle(cat),
				ToggleMode = true,
				ButtonPressed = cat == _activeCategory,
			};
			btn.Pressed += () =>
			{
				if (_syncing) return;
				_activeCategory = cat;
				UpdateCategoryButtons();
				RebuildList(force: true);
			};
			_categoryButtons[cat] = btn;
			_categoryBar.AddChild(btn);
		}
		AddChild(_categoryBar);

		_searchBanner.AddThemeFontSizeOverride("font_size", 13);
		AddChild(_searchBanner);

		// 3. Scrollable Categorized Body
		var margin = new MarginContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
		margin.AddThemeConstantOverride("margin_right", 8);
		_list.AddThemeConstantOverride("separation", 6);
		margin.AddChild(_list);
		_scroll.AddChild(margin);
		AddChild(_scroll);

		// 4. Footer Status
		_status.AddThemeFontSizeOverride("font_size", 13);
		_status.Text = "Changes apply live in memory; click Save to persist to disk.";
		AddChild(_status);

		_search.TextChanged += _ => RebuildList(force: true);
		_modifiedOnly.Toggled += _ => RebuildList(force: true);
		_showAllRaw.Toggled += _ => Refresh();
		_saveBtn.Pressed += SaveToDisk;
		SetProcess(false);
	}

	public override void _Process(double delta)
	{
		if (_pendingDebouncedEntry is null)
		{
			SetProcess(false);
			return;
		}

		_debounceRemaining -= delta;
		if (ShouldFlushDebouncedWrite(_debounceRemaining))
		{
			FlushPendingDebouncedApply();
		}
	}

	public override void _ExitTree()
	{
		FlushPendingDebouncedApply();
		base._ExitTree();
	}

	public override void Refresh()
	{
		_allEntries = GameDevSettingsModel.CaptureLive(_showAllRaw.ButtonPressed);
		UpdateCategoryButtons();

		List<DevSettingEntry> visible = GameDevSettingsModel.FilterEntries(
			_allEntries, _activeCategory, _search.Text, _modifiedOnly.ButtonPressed);

		string signature = ComputeSignature(visible);
		if (signature != _builtSignature)
		{
			RebuildList(visible, signature);
			return;
		}

		// No structural change: update control values in-place for rows the user is not actively editing.
		_syncing = true;
		try
		{
			foreach (DevSettingEntry entry in visible)
			{
				if (!_bindings.TryGetValue(entry.Key, out RowBinding? binding))
				{
					continue;
				}

				binding.Entry = entry;
				UpdateResetButton(binding.ResetButton, entry);
				if (!binding.IsEditing())
				{
					binding.SyncControl(entry.Value);
				}
			}
		}
		finally
		{
			_syncing = false;
		}
	}

	private void RebuildList(bool force)
	{
		if (force)
		{
			_builtSignature = string.Empty;
		}

		List<DevSettingEntry> visible = GameDevSettingsModel.FilterEntries(
			_allEntries, _activeCategory, _search.Text, _modifiedOnly.ButtonPressed);
		RebuildList(visible, ComputeSignature(visible));
	}

	private void RebuildList(List<DevSettingEntry> visible, string signature)
	{
		_builtSignature = signature;
		_bindings.Clear();

		foreach (Node child in _list.GetChildren())
		{
			child.QueueFree();
		}

		bool searching = !string.IsNullOrWhiteSpace(_search.Text);
		_categoryBar.Visible = !searching;
		_searchBanner.Visible = searching;
		if (searching)
		{
			_searchBanner.Text = $"Showing {visible.Count} match{(visible.Count == 1 ? "" : "es")} across all categories";
		}

		if (visible.Count == 0)
		{
			var empty = new Label
			{
				Text = "No matching settings.",
				Modulate = new Color(0.7f, 0.75f, 0.8f),
			};
			_list.AddChild(empty);
			return;
		}

		_syncing = true;
		try
		{
			List<(string Section, List<DevSettingEntry> Items)> groups = GameDevSettingsModel.GroupBySection(visible);
			foreach ((string section, List<DevSettingEntry> items) in groups)
			{
				bool collapsed = !searching && _collapsedSections.Contains(section);
				var headerBtn = new Button
				{
					Text = $"{(collapsed ? "\u25B8" : "\u25BE")} {section} ({items.Count})",
					Alignment = HorizontalAlignment.Left,
					SizeFlagsHorizontal = SizeFlags.ExpandFill,
				};
				headerBtn.AddThemeFontSizeOverride("font_size", 14);
				headerBtn.AddThemeColorOverride("font_color", new Color(0.75f, 0.88f, 1f));
				_list.AddChild(headerBtn);

				var body = new VBoxContainer
				{
					Visible = !collapsed,
					SizeFlagsHorizontal = SizeFlags.ExpandFill,
				};
				body.AddThemeConstantOverride("separation", 4);
				_list.AddChild(body);

				foreach (DevSettingEntry entry in items)
				{
					body.AddChild(BuildRow(entry));
				}

				headerBtn.Pressed += () =>
				{
					bool nowCollapsed = _collapsedSections.Add(section);
					if (!nowCollapsed)
					{
						_collapsedSections.Remove(section);
					}

					body.Visible = !nowCollapsed;
					headerBtn.Text = $"{(nowCollapsed ? "\u25B8" : "\u25BE")} {section} ({items.Count})";
				};
			}
		}
		finally
		{
			_syncing = false;
		}
	}

	private Control BuildRow(DevSettingEntry entry)
	{
		var panel = new PanelContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
		var style = new StyleBoxFlat
		{
			BgColor = new Color(0.08f, 0.095f, 0.115f, 0.85f),
			BorderColor = new Color(0.18f, 0.22f, 0.27f, 0.7f),
			CornerRadiusTopLeft = 4,
			CornerRadiusTopRight = 4,
			CornerRadiusBottomLeft = 4,
			CornerRadiusBottomRight = 4,
			ContentMarginLeft = 8,
			ContentMarginRight = 8,
			ContentMarginTop = 5,
			ContentMarginBottom = 5,
		};
		style.SetBorderWidthAll(1);
		panel.AddThemeStyleboxOverride("panel", style);

		string tooltip = BuildTooltip(entry);
		panel.TooltipText = tooltip;

		var row = new HBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
		row.AddThemeConstantOverride("separation", 8);
		panel.AddChild(row);

		// Left: Friendly Label + subtle monospace raw key & timing
		var labelCol = new VBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
		labelCol.AddThemeConstantOverride("separation", 1);

		var title = new Label
		{
			Text = entry.Label,
			TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis,
			TooltipText = tooltip,
		};
		title.AddThemeFontSizeOverride("font_size", 14);
		labelCol.AddChild(title);

		var sub = new Label
		{
			Text = $"{entry.Key}  \u00B7  {entry.TimingLabel}",
			Modulate = entry.TimingLabel == "Live"
				? new Color(0.62f, 0.68f, 0.74f)
				: new Color(0.95f, 0.76f, 0.42f),
			TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis,
			TooltipText = tooltip,
		};
		sub.AddThemeFontOverride("font", MonoFont);
		sub.AddThemeFontSizeOverride("font_size", 11);
		labelCol.AddChild(sub);
		row.AddChild(labelCol);

		// Right: Reset button + Typed Control
		var resetBtn = new Button
		{
			Text = "\u21BA",
			CustomMinimumSize = new Vector2(28, 0),
		};
		UpdateResetButton(resetBtn, entry);
		row.AddChild(resetBtn);

		(Control editor, Action<string> syncControl, Func<bool> isEditing) = BuildEditor(entry);
		row.AddChild(editor);

		var binding = new RowBinding
		{
			Entry = entry,
			ResetButton = resetBtn,
			SyncControl = syncControl,
			IsEditing = isEditing,
		};
		_bindings[entry.Key] = binding;

		resetBtn.Pressed += () =>
		{
			DevSettingEntry current = binding.Entry;
			ApplyValue(current, current.DefaultValue, syncAfter: true);
		};

		return panel;
	}

	private (Control Editor, Action<string> SyncControl, Func<bool> IsEditing) BuildEditor(DevSettingEntry entry)
	{
		switch (entry.ControlKind)
		{
			case DevSettingControlKind.Dropdown:
			{
				var opt = new OptionButton
				{
					CustomMinimumSize = new Vector2(ControlWidth, 0),
					FitToLongestItem = false,
					TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis,
					Disabled = entry.ReadOnly,
				};
				for (int i = 0; i < entry.Options.Count; ++i)
				{
					opt.AddItem(entry.Options[i].Label, i);
				}

				void Sync(string val)
				{
					int idx = FindOptionIndex(entry.Options, val);
					opt.Selected = idx >= 0 ? idx : 0;
				}

				Sync(entry.Value);
				opt.ItemSelected += idx =>
				{
					if (_syncing) return;
					int i = (int)idx;
					if (i >= 0 && i < entry.Options.Count)
					{
						ApplyValue(GetLiveEntry(entry), entry.Options[i].Value, syncAfter: false);
					}
				};
				return (opt, Sync, () => opt.HasFocus() || opt.GetPopup().Visible);
			}

			case DevSettingControlKind.Toggle:
			{
				var box = new HBoxContainer { CustomMinimumSize = new Vector2(ControlWidth, 0) };
				box.AddChild(new Control { SizeFlagsHorizontal = SizeFlags.ExpandFill });
				var toggle = new CheckButton
				{
					ButtonPressed = IsTruthy(entry.Value),
					Disabled = entry.ReadOnly,
				};
				box.AddChild(toggle);

				void Sync(string val) => toggle.ButtonPressed = IsTruthy(val);
				toggle.Toggled += pressed =>
				{
					if (_syncing) return;
					ApplyValue(GetLiveEntry(entry), pressed ? "true" : "false", syncAfter: false);
				};
				return (box, Sync, () => toggle.HasFocus());
			}

			case DevSettingControlKind.SliderSpin when entry.Range is { } range:
			{
				var box = new HBoxContainer { CustomMinimumSize = new Vector2(ControlWidth, 0) };
				box.AddThemeConstantOverride("separation", 6);

				bool allowNeg = entry.Key == "corpse_max_count";
				double initial = ParseDouble(entry.Value, entry.DefaultValue);

				var slider = new HSlider
				{
					MinValue = range.Min,
					MaxValue = range.Max,
					Step = range.Step,
					Value = Math.Clamp(initial, range.Min, range.Max),
					SizeFlagsHorizontal = SizeFlags.ExpandFill,
					SizeFlagsVertical = SizeFlags.ShrinkCenter,
					Scrollable = false,
					Editable = !entry.ReadOnly,
				};

				var spin = new SpinBox
				{
					MinValue = allowNeg ? -1 : range.Min,
					MaxValue = range.Max,
					Step = entry.ValueType == RuntimeCVarType.Int ? 1 : range.Step,
					AllowGreater = range.AllowGreater,
					AllowLesser = allowNeg,
					Suffix = range.Suffix,
					Value = allowNeg ? Math.Max(initial, -1) : (range.AllowGreater ? Math.Max(initial, range.Min) : Math.Clamp(initial, range.Min, range.Max)),
					CustomMinimumSize = new Vector2(SpinWidth, 0),
					Editable = !entry.ReadOnly,
				};
				if (range.ZeroLabel is not null)
				{
					spin.TooltipText = allowNeg
						? "0 = Auto, -1 = Unlimited, >0 = Exact cap"
						: $"0 = {range.ZeroLabel}";
				}

				box.AddChild(slider);
				box.AddChild(spin);

				bool innerSync = false;
				void Sync(string val)
				{
					innerSync = true;
					double parsed = ParseDouble(val, entry.DefaultValue);
					slider.Value = Math.Clamp(parsed, range.Min, range.Max);
					spin.Value = parsed;
					innerSync = false;
				}

				slider.ValueChanged += next =>
				{
					if (_syncing || innerSync) return;
					innerSync = true;
					spin.Value = next;
					innerSync = false;
					string formatted = GameDevSettingsModel.FormatNumericValue(entry.ValueType, next);
					QueueDebouncedApply(GetLiveEntry(entry), formatted);
				};

				spin.ValueChanged += next =>
				{
					if (_syncing || innerSync) return;
					innerSync = true;
					slider.Value = Math.Clamp(next, range.Min, range.Max);
					innerSync = false;
					string formatted = GameDevSettingsModel.FormatNumericValue(entry.ValueType, next);
					QueueDebouncedApply(GetLiveEntry(entry), formatted);
				};

				LineEdit? spinLineEdit = spin.GetLineEdit();
				return (box, Sync, () => slider.HasFocus() || spin.HasFocus() || (spinLineEdit?.HasFocus() ?? false));
			}

			case DevSettingControlKind.SpinBox:
			{
				bool isInt = entry.ValueType == RuntimeCVarType.Int;
				var spin = new SpinBox
				{
					MinValue = isInt ? -100000 : -10000.0,
					MaxValue = isInt ? 100000 : 10000.0,
					Step = isInt ? 1 : 0.05,
					AllowGreater = true,
					AllowLesser = true,
					Value = ParseDouble(entry.Value, entry.DefaultValue),
					CustomMinimumSize = new Vector2(ControlWidth, 0),
					Editable = !entry.ReadOnly,
				};

				void Sync(string val) => spin.Value = ParseDouble(val, entry.DefaultValue);
				spin.ValueChanged += next =>
				{
					if (_syncing) return;
					string formatted = GameDevSettingsModel.FormatNumericValue(entry.ValueType, next);
					QueueDebouncedApply(GetLiveEntry(entry), formatted);
				};

				LineEdit? spinLineEdit = spin.GetLineEdit();
				return (spin, Sync, () => spin.HasFocus() || (spinLineEdit?.HasFocus() ?? false));
			}

			default:
			{
				var edit = new LineEdit
				{
					Text = entry.Value,
					CustomMinimumSize = new Vector2(ControlWidth, 0),
					Editable = !entry.ReadOnly,
				};

				void Sync(string val) => edit.Text = val;
				void CommitEdit()
				{
					if (_syncing || entry.ReadOnly) return;
					DevSettingEntry current = GetLiveEntry(entry);
					if (edit.Text != current.Value)
					{
						ApplyValue(current, edit.Text, syncAfter: false);
					}
				}

				edit.TextSubmitted += _ => CommitEdit();
				edit.FocusExited += CommitEdit;
				return (edit, Sync, () => edit.HasFocus());
			}
		}
	}

	private DevSettingEntry GetLiveEntry(DevSettingEntry fallback) =>
		_bindings.TryGetValue(fallback.Key, out RowBinding? b) ? b.Entry : fallback;

	private void QueueDebouncedApply(DevSettingEntry entry, string formatted)
	{
		if (entry.ReadOnly)
		{
			_status.Text = $"{entry.Label} is init-only (read-only at runtime).";
			return;
		}

		if (_pendingDebouncedEntry is not null &&
			!string.Equals(_pendingDebouncedEntry.Key, entry.Key, StringComparison.OrdinalIgnoreCase))
		{
			FlushPendingDebouncedApply();
		}

		_pendingDebouncedEntry = entry;
		_pendingDebouncedValue = formatted;
		_debounceRemaining = DebounceDelaySeconds;
		SetProcess(true);
		string preview = GameDevSettingsModel.FormatOptionPreview(entry, formatted);
		_status.Text = $"{entry.Label} = {preview} (pending…)";
	}

	private void FlushPendingDebouncedApply()
	{
		if (_pendingDebouncedEntry is not { } pending || _pendingDebouncedValue is not { } formatted)
		{
			_pendingDebouncedEntry = null;
			_pendingDebouncedValue = null;
			SetProcess(false);
			return;
		}

		_pendingDebouncedEntry = null;
		_pendingDebouncedValue = null;
		SetProcess(false);
		ApplyValue(GetLiveEntry(pending), formatted, syncAfter: false);
	}

	private void ApplyValue(DevSettingEntry entry, string newValue, bool syncAfter)
	{
		if (_pendingDebouncedEntry is { } pending)
		{
			if (string.Equals(pending.Key, entry.Key, StringComparison.OrdinalIgnoreCase))
			{
				_pendingDebouncedEntry = null;
				_pendingDebouncedValue = null;
				SetProcess(false);
			}
			else
			{
				FlushPendingDebouncedApply();
			}
		}

		if (entry.ReadOnly)
		{
			_status.Text = $"{entry.Label} is init-only (read-only at runtime).";
			return;
		}

		bool nativeAccepted = entry.IsNative && HostBridge.SetCvar(entry.Key, newValue);
		bool godotAccepted = entry.IsGodot && Engine_RefiiConfig.TrySetGodotCvar(entry.Key, newValue);
		// Fallback for edge cases where a key exists on only one side when invoked interactively:
		if (!entry.IsNative && !entry.IsGodot)
		{
			nativeAccepted = HostBridge.SetCvar(entry.Key, newValue);
			godotAccepted = Engine_RefiiConfig.TrySetGodotCvar(entry.Key, newValue);
		}

		bool accepted = nativeAccepted || godotAccepted;
		if (accepted)
		{
			if (entry.Category == DevSettingsCategory.Controls)
			{
				GameInput.RereadControlSettings();
			}

			string preview = GameDevSettingsModel.FormatOptionPreview(entry, newValue);
			_status.Text = $"{entry.Label} = {preview} — applied ({entry.TimingLabel})";
			GD.Print($"[dev-menu] setting {entry.Key} = '{newValue}' — accepted");
		}
		else
		{
			_status.Text = $"{entry.Label} = '{newValue}' — REFUSED by registry";
			GD.Print($"[dev-menu] setting {entry.Key} = '{newValue}' — refused");
		}

		if (syncAfter && _bindings.TryGetValue(entry.Key, out RowBinding? binding))
		{
			_syncing = true;
			try
			{
				binding.SyncControl(accepted ? newValue : entry.Value);
			}
			finally
			{
				_syncing = false;
			}
		}

		Refresh();
	}

	private void SaveToDisk()
	{
		FlushPendingDebouncedApply();
		if (_allEntries.Count == 0)
		{
			_allEntries = GameDevSettingsModel.CaptureLive(_showAllRaw.ButtonPressed);
		}

		if (GameDevSettingsModel.TrySaveToDisk(_allEntries, out string path, out string error))
		{
			_status.Text = $"Saved settings to {path}";
			GD.Print($"[dev-menu] saved settings to {path}");
		}
		else
		{
			_status.Text = $"Save failed: {error}";
		}
	}

	private void UpdateCategoryButtons()
	{
		var counts = new Dictionary<DevSettingsCategory, int>();
		foreach (DevSettingEntry entry in _allEntries)
		{
			counts.TryGetValue(entry.Category, out int c);
			counts[entry.Category] = c + 1;
		}

		_syncing = true;
		try
		{
			foreach ((DevSettingsCategory cat, Button btn) in _categoryButtons)
			{
				int count = cat == DevSettingsCategory.All
					? _allEntries.Count
					: counts.GetValueOrDefault(cat, 0);
				btn.Text = $"{GameDevSettingsModel.CategoryTitle(cat)} ({count})";
				btn.ButtonPressed = cat == _activeCategory;
				btn.Visible = cat != DevSettingsCategory.Native || count > 0;
			}
		}
		finally
		{
			_syncing = false;
		}
	}

	private static void UpdateResetButton(Button btn, DevSettingEntry entry)
	{
		bool canReset = !entry.ReadOnly && entry.Modified;
		btn.Disabled = !canReset;
		btn.Modulate = canReset ? Colors.White : new Color(1f, 1f, 1f, 0.25f);
		btn.TooltipText = canReset
			? $"Reset to default ({GameDevSettingsModel.FormatOptionPreview(entry, entry.DefaultValue)})"
			: "At default value";
	}

	private static string BuildTooltip(DevSettingEntry entry)
	{
		var sb = new StringBuilder();
		if (!string.IsNullOrWhiteSpace(entry.Description))
		{
			sb.Append(entry.Description);
		}
		else
		{
			sb.Append(entry.Label);
		}

		sb.Append("\n\nKey: ").Append(entry.Key);
		sb.Append("\nDefault: ").Append(GameDevSettingsModel.FormatOptionPreview(entry, entry.DefaultValue));
		sb.Append("\nApplies: ").Append(entry.TimingLabel);
		return sb.ToString();
	}

	private static string ComputeSignature(IReadOnlyList<DevSettingEntry> entries)
	{
		var sb = new StringBuilder(entries.Count * 16);
		foreach (DevSettingEntry e in entries)
		{
			sb.Append(e.Key).Append('|').Append(e.Section).Append('|').Append((int)e.ControlKind).Append('\n');
		}
		return sb.ToString();
	}

	private static int FindOptionIndex(IReadOnlyList<RuntimeCVarOption> options, string value)
	{
		string trimmed = value.Trim().Trim('"');
		for (int i = 0; i < options.Count; ++i)
		{
			if (string.Equals(options[i].Value, trimmed, StringComparison.OrdinalIgnoreCase))
			{
				return i;
			}
		}

		return -1;
	}

	private static bool IsTruthy(string value)
	{
		string trimmed = value.Trim().Trim('"');
		return trimmed.Equals("true", StringComparison.OrdinalIgnoreCase) || trimmed == "1";
	}

	private static double ParseDouble(string value, string fallback)
	{
		string trimmed = value.Trim().Trim('"');
		if (double.TryParse(trimmed, NumberStyles.Float, CultureInfo.InvariantCulture, out double d) &&
			double.IsFinite(d))
		{
			return d;
		}

		string fb = fallback.Trim().Trim('"');
		return double.TryParse(fb, NumberStyles.Float, CultureInfo.InvariantCulture, out double f) &&
			double.IsFinite(f)
			? f
			: 0.0;
	}
}
