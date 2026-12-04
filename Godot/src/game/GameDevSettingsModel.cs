using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Refii.Core;
using Refii.Host;
using Refii.Launcher.Core;

namespace Refii.Game;

/// <summary>Top-level category tabs inside the F6 in-game Settings view.</summary>
public enum DevSettingsCategory
{
	All,
	Display,
	Graphics,
	Gameplay,
	Controls,
	Debug,
	Native,
}

/// <summary>Which UI widget edits a setting inside the F6 Settings tab.</summary>
public enum DevSettingControlKind
{
	Toggle,
	Dropdown,
	SliderSpin,
	SpinBox,
	Text,
}

/// <summary>Snapshot of one native CVar from <see cref="HostBridge.GetCvar"/>.</summary>
public readonly record struct NativeCvarSnapshot(
	string Name,
	string Value,
	string DefaultValue,
	string Category,
	uint Type,
	uint Lifecycle,
	bool Modified);

/// <summary>Snapshot of one Godot setting from <see cref="Engine_RefiiConfig.GetGodotCvars"/>.</summary>
public readonly record struct GodotCvarSnapshot(
	RuntimeCVarDefinition Definition,
	string Value,
	bool Modified);

/// <summary>Resolved presentation and live state for one setting row in the F6 Settings tab.</summary>
public sealed record DevSettingEntry(
	string Key,
	string Label,
	string Description,
	DevSettingsCategory Category,
	string Section,
	int Order,
	RuntimeCVarType ValueType,
	DevSettingControlKind ControlKind,
	IReadOnlyList<RuntimeCVarOption> Options,
	NumericRange? Range,
	string Value,
	string DefaultValue,
	bool Modified,
	string TimingLabel,
	bool ReadOnly,
	bool IsGodot,
	bool IsNative,
	bool IsRetired);

/// <summary>
/// Pure domain model for the in-game F6 Settings tab: merges native and Godot runtime settings,
/// attaches human-readable labels, dropdown options, slider ranges, categories, search matching,
/// and optional persistence back to <c>refii.toml</c>.
/// </summary>
public static class GameDevSettingsModel
{
	private sealed class MergedRow
	{
		public required string Key { get; init; }
		public NativeCvarSnapshot? Native { get; set; }
		public GodotCvarSnapshot? Godot { get; set; }
	}

	/// <summary>Display order for category pills in the F6 Settings tab.</summary>
	public static readonly DevSettingsCategory[] CategoryOrder =
	{
		DevSettingsCategory.Display,
		DevSettingsCategory.Graphics,
		DevSettingsCategory.Gameplay,
		DevSettingsCategory.Controls,
		DevSettingsCategory.Debug,
		DevSettingsCategory.Native,
		DevSettingsCategory.All,
	};

	public static string CategoryTitle(DevSettingsCategory category) => category switch
	{
		DevSettingsCategory.All => "All",
		DevSettingsCategory.Display => "Display",
		DevSettingsCategory.Graphics => "Graphics",
		DevSettingsCategory.Gameplay => "Gameplay",
		DevSettingsCategory.Controls => "Controls",
		DevSettingsCategory.Debug => "Debug",
		DevSettingsCategory.Native => "Native",
		_ => category.ToString(),
	};

	/// <summary>Reads live native and Godot settings from the active session.</summary>
	public static List<DevSettingEntry> CaptureLive(bool showAllRaw)
	{
		var native = new List<NativeCvarSnapshot>();
		int count = HostBridge.GetCvarCount();
		for (int i = 0; i < count; ++i)
		{
			if (HostBridge.GetCvar(i) is { } info)
			{
				native.Add(new NativeCvarSnapshot(
					info.Name, info.Value, info.Default, info.Category,
					info.Type, info.Lifecycle, info.Modified));
			}
		}

		var godot = new List<GodotCvarSnapshot>();
		foreach ((RuntimeCVarDefinition def, string val, bool modified) in Engine_RefiiConfig.GetGodotCvars())
		{
			godot.Add(new GodotCvarSnapshot(def, val, modified));
		}

		return BuildEntries(native, godot, showAllRaw);
	}

	/// <summary>
	/// Merges native and Godot snapshots into sorted, categorized <see cref="DevSettingEntry"/> items.
	/// </summary>
	public static List<DevSettingEntry> BuildEntries(
		IEnumerable<NativeCvarSnapshot> nativeCvars,
		IEnumerable<GodotCvarSnapshot> godotCvars,
		bool showAllRaw)
	{
		var merged = new Dictionary<string, MergedRow>(StringComparer.OrdinalIgnoreCase);
		var valueMap = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

		foreach (NativeCvarSnapshot native in nativeCvars)
		{
			if (!merged.TryGetValue(native.Name, out MergedRow? row))
			{
				row = new MergedRow { Key = native.Name };
				merged[native.Name] = row;
			}

			row.Native = native;
			valueMap[native.Name] = native.Value;
		}

		foreach (GodotCvarSnapshot godot in godotCvars)
		{
			if (!merged.TryGetValue(godot.Definition.Name, out MergedRow? row))
			{
				row = new MergedRow { Key = godot.Definition.Name };
				merged[godot.Definition.Name] = row;
			}

			row.Godot = godot;
			valueMap[godot.Definition.Name] = godot.Value;
		}

		var entries = new List<DevSettingEntry>(merged.Count);
		Engine_Title activeTitle = Engine_Title.Active;
		SettingCapabilities activeCaps = SettingMetadata.ActiveCapabilities;

		foreach (MergedRow row in merged.Values)
		{
			bool hasKnown = RuntimeCVarSet.TryGet(row.Key, out RuntimeCVarDefinition? known);
			RuntimeCVarDefinition def = known
				?? row.Godot?.Definition
				?? BuildFallbackDefinition(row.Native!.Value);

			bool isBookkeeping = def.Name is GraphicsPresets.Key
				or GraphicsPresets.RevisionKey
				or GraphicsPresets.LegacyDesktopKey
				or GraphicsPresets.LegacyDesktopRevisionKey
				or "lighting_preset";

			bool isRetired = isBookkeeping
				|| !def.AppliesTo(activeTitle)
				|| !def.IsSupportedBy(activeCaps)
				|| (row.Godot is null &&
					RuntimeConfig.IsRetiredNativeCategory(def.Category) &&
					!RuntimeConfig.IsDisplayCVar(def.Name));

			if (isRetired && !showAllRaw)
			{
				continue;
			}

			string value = row.Godot?.Value ?? row.Native?.Value ?? def.DefaultValue;
			string defaultValue = row.Godot?.Definition.DefaultValue ?? row.Native?.DefaultValue ?? def.DefaultValue;
			bool modified = row.Godot?.Modified ?? row.Native?.Modified ??
				!string.Equals(value, defaultValue, StringComparison.OrdinalIgnoreCase);

			DevSettingsCategory category;
			string section;
			string label;
			int order;
			if (hasKnown || row.Godot is not null)
			{
				SettingPresentation meta = SettingMetadata.Classify(def);
				category = MapTab(meta.Tab);
				section = meta.Section;
				label = meta.Label;
				order = meta.Order;
			}
			else
			{
				category = DevSettingsCategory.Native;
				section = string.IsNullOrWhiteSpace(def.Category) ? "Native Runtime" : $"Native: {def.Category}";
				label = RuntimeSettingsModel.FormatDisplayName(def);
				order = 1000;
			}

			string description = RuntimeSettingsModel.FormatDescription(def);
			List<RuntimeCVarOption> options = RuntimeSettingsModel.OptionsFor(def, valueMap);
			NumericRange? range = SettingMetadata.NumericRangeOf(def);

			DevSettingControlKind kind = ResolveControlKind(def.Type, options, range);
			(string timingLabel, bool readOnly) = ResolveTiming(def, row.Native);

			entries.Add(new DevSettingEntry(
				Key: def.Name,
				Label: label,
				Description: description,
				Category: category,
				Section: section,
				Order: order,
				ValueType: def.Type,
				ControlKind: kind,
				Options: options,
				Range: range,
				Value: value,
				DefaultValue: defaultValue,
				Modified: modified,
				TimingLabel: timingLabel,
				ReadOnly: readOnly,
				IsGodot: row.Godot is not null,
				IsNative: row.Native is not null,
				IsRetired: isRetired));
		}

		entries.Sort((a, b) =>
		{
			int cat = a.Category.CompareTo(b.Category);
			if (cat != 0) return cat;
			int ord = a.Order.CompareTo(b.Order);
			if (ord != 0) return ord;
			return string.Compare(a.Label, b.Label, StringComparison.OrdinalIgnoreCase);
		});

		return entries;
	}

	/// <summary>
	/// Filters <paramref name="all"/> by category, modified state, and search text. When <paramref name="search"/>
	/// is non-empty, searches across all categories simultaneously.
	/// </summary>
	public static List<DevSettingEntry> FilterEntries(
		IReadOnlyList<DevSettingEntry> all,
		DevSettingsCategory category,
		string? search,
		bool modifiedOnly)
	{
		string needle = search?.Trim() ?? string.Empty;
		bool searching = needle.Length != 0;
		var result = new List<DevSettingEntry>(all.Count);

		foreach (DevSettingEntry entry in all)
		{
			if (modifiedOnly && !entry.Modified)
			{
				continue;
			}

			if (!searching && category != DevSettingsCategory.All && entry.Category != category)
			{
				continue;
			}

			if (searching && !MatchesSearch(entry, needle))
			{
				continue;
			}

			result.Add(entry);
		}

		return result;
	}

	/// <summary>Groups entries by section, preserving section ordering by lowest member Order.</summary>
	public static List<(string Section, List<DevSettingEntry> Items)> GroupBySection(
		IReadOnlyList<DevSettingEntry> entries)
	{
		var bySection = new Dictionary<string, (int MinOrder, List<DevSettingEntry> Items)>(StringComparer.Ordinal);
		foreach (DevSettingEntry entry in entries)
		{
			if (!bySection.TryGetValue(entry.Section, out var group))
			{
				group = (entry.Order, new List<DevSettingEntry>());
				bySection[entry.Section] = group;
			}
			else if (entry.Order < group.MinOrder)
			{
				bySection[entry.Section] = (entry.Order, group.Items);
			}

			group.Items.Add(entry);
		}

		var sections = bySection
			.Select(kvp => (Section: kvp.Key, kvp.Value.MinOrder, kvp.Value.Items))
			.ToList();

		sections.Sort((a, b) =>
		{
			int ord = a.MinOrder.CompareTo(b.MinOrder);
			return ord != 0 ? ord : string.Compare(a.Section, b.Section, StringComparison.OrdinalIgnoreCase);
		});

		var output = new List<(string Section, List<DevSettingEntry> Items)>(sections.Count);
		foreach ((string section, _, List<DevSettingEntry> items) in sections)
		{
			items.Sort((a, b) =>
			{
				int ord = a.Order.CompareTo(b.Order);
				return ord != 0 ? ord : string.Compare(a.Label, b.Label, StringComparison.OrdinalIgnoreCase);
			});
			output.Add((section, items));
		}

		return output;
	}

	/// <summary>Formats a numeric slider/spinbox value cleanly for CVar storage.</summary>
	public static string FormatNumericValue(RuntimeCVarType type, double value) =>
		type == RuntimeCVarType.Int
			? ((int)Math.Round(value)).ToString(CultureInfo.InvariantCulture)
			: value.ToString("0.###", CultureInfo.InvariantCulture);

	/// <summary>Finds the friendly label for a setting's value if it has dropdown options.</summary>
	public static string FormatOptionPreview(DevSettingEntry entry, string value)
	{
		foreach (RuntimeCVarOption option in entry.Options)
		{
			if (string.Equals(option.Value, value, StringComparison.OrdinalIgnoreCase))
			{
				return $"{option.Label} ({option.Value})";
			}
		}

		return value;
	}

	/// <summary>
	/// Persists current live non-retired settings from <paramref name="entries"/> into the active
	/// title's config file (<c>refii.toml</c> / <c>refiii.toml</c>).
	/// </summary>
	public static bool TrySaveToDisk(IReadOnlyList<DevSettingEntry> entries, out string configPath, out string error)
	{
		configPath = Engine_RefiiConfig.ResolvePath();
		if (string.IsNullOrEmpty(configPath))
		{
			error = $"Could not locate {Engine_Title.Active.ConfigFileName} on disk.";
			return false;
		}

		return TrySaveToDisk(configPath, entries, out error);
	}

	/// <summary>
	/// Persists current live non-retired settings from <paramref name="entries"/> into <paramref name="configPath"/>.
	/// </summary>
	public static bool TrySaveToDisk(
		string configPath,
		IReadOnlyList<DevSettingEntry> entries,
		out string error)
	{
		if (string.IsNullOrEmpty(configPath))
		{
			error = "Config path is empty.";
			return false;
		}

		SortedDictionary<string, string> values = RuntimeConfig.ReadValues(configPath);
		foreach (DevSettingEntry entry in entries)
		{
			if (entry.IsRetired || entry.ReadOnly)
			{
				continue;
			}

			if (entry.IsGodot || RuntimeCVarSet.TryGet(entry.Key, out _))
			{
				values[entry.Key] = entry.Value;
			}
		}

		if (!RuntimeConfig.WriteValues(configPath, values, out error))
		{
			return false;
		}

		Engine_RefiiConfig.PollReload();
		return true;
	}

	private static bool MatchesSearch(DevSettingEntry entry, string needle)
	{
		if (entry.Label.Contains(needle, StringComparison.OrdinalIgnoreCase) ||
			entry.Key.Contains(needle, StringComparison.OrdinalIgnoreCase) ||
			entry.Section.Contains(needle, StringComparison.OrdinalIgnoreCase) ||
			entry.Description.Contains(needle, StringComparison.OrdinalIgnoreCase))
		{
			return true;
		}

		foreach (RuntimeCVarOption opt in entry.Options)
		{
			if (opt.Label.Contains(needle, StringComparison.OrdinalIgnoreCase) ||
				opt.Value.Contains(needle, StringComparison.OrdinalIgnoreCase))
			{
				return true;
			}
		}

		return false;
	}

	private static DevSettingsCategory MapTab(SettingsTab tab) => tab switch
	{
		SettingsTab.Display => DevSettingsCategory.Display,
		SettingsTab.Graphics => DevSettingsCategory.Graphics,
		SettingsTab.Gameplay => DevSettingsCategory.Gameplay,
		SettingsTab.Controls or SettingsTab.Keybindings => DevSettingsCategory.Controls,
		SettingsTab.Developer => DevSettingsCategory.Debug,
		_ => DevSettingsCategory.Native,
	};

	private static DevSettingControlKind ResolveControlKind(
		RuntimeCVarType type,
		IReadOnlyList<RuntimeCVarOption> options,
		NumericRange? range)
	{
		if (options.Count > 0)
		{
			return DevSettingControlKind.Dropdown;
		}

		if (type == RuntimeCVarType.Bool)
		{
			return DevSettingControlKind.Toggle;
		}

		if (range is not null && type is RuntimeCVarType.Int or RuntimeCVarType.Double)
		{
			return DevSettingControlKind.SliderSpin;
		}

		if (type is RuntimeCVarType.Int or RuntimeCVarType.Double)
		{
			return DevSettingControlKind.SpinBox;
		}

		return DevSettingControlKind.Text;
	}

	private static (string TimingLabel, bool ReadOnly) ResolveTiming(
		RuntimeCVarDefinition def,
		NativeCvarSnapshot? native)
	{
		if (native is { } n && def.ApplyTiming == SettingApplyTiming.Live)
		{
			return n.Lifecycle switch
			{
				0 => ("Init-only", true),
				2 => ("Next launch", false),
				_ => ("Live", false),
			};
		}

		return def.ApplyTiming switch
		{
			SettingApplyTiming.NextLevelLoad => ("Next load", false),
			SettingApplyTiming.NextLaunch => ("Next launch", false),
			_ => ("Live", false),
		};
	}

	private static RuntimeCVarDefinition BuildFallbackDefinition(NativeCvarSnapshot native)
	{
		RuntimeCVarType type = native.Type switch
		{
			0 => RuntimeCVarType.Bool,
			1 or 2 or 3 or 4 => RuntimeCVarType.Int,
			5 => RuntimeCVarType.Double,
			_ => RuntimeCVarType.String,
		};

		SettingApplyTiming timing = native.Lifecycle == 2
			? SettingApplyTiming.NextLaunch
			: SettingApplyTiming.Live;

		return new RuntimeCVarDefinition(
			native.Name,
			native.Category,
			type,
			native.DefaultValue,
			string.Empty,
			ApplyTiming: timing);
	}
}
