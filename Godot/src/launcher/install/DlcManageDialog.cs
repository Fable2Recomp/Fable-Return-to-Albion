using System;
using System.Collections.Generic;
using Godot;
using Refii.Core;
using Refii.Launcher.Core;

namespace Refii.Launcher;

/// <summary>
/// Modal dialog launched from <see cref="ReinstallPanel"/> to add or remove verified Xbox 360
/// Marketplace DLC packages after initial installation.
/// </summary>
[Tool]
public partial class DlcManageDialog : Control
{
	private const int PopupWidth = 640;

	private readonly Engine_Title _title;
	private readonly Font? _font;
	private readonly int _fontSize;
	private readonly SmartStyle _style;

	private DlcListControl _dlcList = null!;
	private Button _applyButton = null!;

	/// <summary>Emitted with (addPaths, removeCanonicalIds) when the player commits changes.</summary>
	public event Action<IReadOnlyList<string>, IReadOnlyList<string>>? ApplyRequested;

	public DlcManageDialog(Engine_Title title, Font? font, int fontSize, SmartStyle style)
	{
		_title = title;
		_font = font;
		_fontSize = fontSize;
		_style = style;
	}

	public override void _Ready()
	{
		SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
		MouseFilter = MouseFilterEnum.Stop;

		var dim = new ColorRect { Color = new Color(0.08f, 0.06f, 0.04f, 0.65f) };
		dim.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
		AddChild(dim);

		var centre = new CenterContainer();
		centre.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
		AddChild(centre);

		var frame = new PanelContainer { CustomMinimumSize = new Vector2(PopupWidth, 0) };
		var box = new StyleBoxFlat
		{
			BgColor = LauncherTokens.ParchmentGlassStrong,
			BorderColor = LauncherTokens.Gold,
			ShadowColor = new Color(0, 0, 0, 0.55f),
			ShadowSize = 24,
			ShadowOffset = new Vector2(0, 8),
		};
		box.SetBorderWidthAll(1);
		box.SetCornerRadiusAll(LauncherTokens.RadiusMd);
		box.ContentMarginLeft = 24;
		box.ContentMarginRight = 24;
		box.ContentMarginTop = 18;
		box.ContentMarginBottom = 20;
		frame.AddThemeStyleboxOverride("panel", box);
		centre.AddChild(frame);

		var column = new VBoxContainer();
		column.AddThemeConstantOverride("separation", 10);
		frame.AddChild(column);

		Label heading = MakeLabel($"Manage {_title.Name} DLC");
		var headingBar = new StyleBoxFlat { BgColor = new Color(0, 0, 0, 0) };
		headingBar.BorderColor = LauncherTokens.Gold;
		headingBar.BorderWidthBottom = 2;
		headingBar.ContentMarginBottom = 6;
		heading.AddThemeStyleboxOverride("normal", headingBar);
		heading.AddThemeFontSizeOverride("font_size", _fontSize + 4);
		heading.AddThemeColorOverride("font_color", LauncherTokens.Walnut);
		column.AddChild(heading);

		Label intro = MakeLabel(
			"Add verified Xbox 360 STFS Marketplace DLC packages or remove installed ones. " +
			"PC GFWL (.cab) archives and Xbox 360 Avatar items are not supported.");
		intro.AutowrapMode = TextServer.AutowrapMode.WordSmart;
		column.AddChild(intro);

		_dlcList = new DlcListControl(
			_title,
			Installer.GetDlcDirectoryPath(_title),
			_font,
			_fontSize,
			_style,
			allowRemoveInstalled: true,
			listHeight: 168);
		_dlcList.Changed += RefreshButtons;
		column.AddChild(_dlcList);

		column.AddChild(new Control { CustomMinimumSize = new Vector2(0, 4) });

		var buttonRow = new HBoxContainer();
		buttonRow.AddThemeConstantOverride("separation", 8);
		column.AddChild(buttonRow);

		_applyButton = MakeButton("Apply Changes", 160, isPrimary: true);
		_applyButton.Disabled = true;
		_applyButton.Pressed += OnApplyPressed;
		buttonRow.AddChild(_applyButton);

		Button cancel = MakeButton("Cancel", 110);
		cancel.Pressed += () => QueueFree();
		buttonRow.AddChild(cancel);
	}

	private void RefreshButtons()
	{
		if (IsInstanceValid(_applyButton) && IsInstanceValid(_dlcList))
		{
			_applyButton.Disabled = !_dlcList.HasPendingChanges;
		}
	}

	private void OnApplyPressed()
	{
		if (!_dlcList.HasPendingChanges)
		{
			return;
		}

		ApplyRequested?.Invoke(_dlcList.QueuedPaths, _dlcList.MarkedForRemovalIds);
		QueueFree();
	}

	private Label MakeLabel(string text)
	{
		var label = new Label { Text = text };
		Apply(label);
		label.AddThemeColorOverride("font_color", _style.Text);
		return label;
	}

	private Button MakeButton(string text, int minimumWidth, bool isPrimary = false)
	{
		var button = new Button
		{
			Text = text,
			CustomMinimumSize = new Vector2(minimumWidth, 38),
			MouseDefaultCursorShape = CursorShape.PointingHand,
		};
		Apply(button);

		if (isPrimary)
		{
			var btnNormal = new StyleBoxFlat
			{
				BgColor = LauncherTokens.Emerald,
				BorderColor = LauncherTokens.Gold,
				ShadowColor = new Color(LauncherTokens.Gold, 0.25f),
				ShadowSize = 8,
			};
			btnNormal.SetBorderWidthAll(1);
			btnNormal.SetCornerRadiusAll(LauncherTokens.RadiusSm);
			btnNormal.ContentMarginLeft = 14;
			btnNormal.ContentMarginRight = 14;

			var btnHover = new StyleBoxFlat
			{
				BgColor = LauncherTokens.EmeraldLit,
				BorderColor = LauncherTokens.GoldBright,
				ShadowColor = new Color(LauncherTokens.Gold, 0.4f),
				ShadowSize = 12,
			};
			btnHover.SetBorderWidthAll(1);
			btnHover.SetCornerRadiusAll(LauncherTokens.RadiusSm);
			btnHover.ContentMarginLeft = 14;
			btnHover.ContentMarginRight = 14;

			button.AddThemeStyleboxOverride("normal", btnNormal);
			button.AddThemeStyleboxOverride("hover", btnHover);
			button.AddThemeStyleboxOverride("pressed", btnNormal);
			button.AddThemeStyleboxOverride("disabled", Fill(new Color(0.2f, 0.2f, 0.2f, 0.35f)));
			button.AddThemeColorOverride("font_color", LauncherTokens.Cream);
			button.AddThemeColorOverride("font_disabled_color", LauncherTokens.Sepia);
		}
		else
		{
			var btnNormal = new StyleBoxFlat
			{
				BgColor = new Color(0, 0, 0, 0),
				BorderColor = LauncherTokens.Sepia,
			};
			btnNormal.SetBorderWidthAll(1);
			btnNormal.SetCornerRadiusAll(LauncherTokens.RadiusSm);
			btnNormal.ContentMarginLeft = 14;
			btnNormal.ContentMarginRight = 14;

			var btnHover = new StyleBoxFlat
			{
				BgColor = new Color(LauncherTokens.Gold, 0.15f),
				BorderColor = LauncherTokens.Gold,
			};
			btnHover.SetBorderWidthAll(1);
			btnHover.SetCornerRadiusAll(LauncherTokens.RadiusSm);
			btnHover.ContentMarginLeft = 14;
			btnHover.ContentMarginRight = 14;

			button.AddThemeStyleboxOverride("normal", btnNormal);
			button.AddThemeStyleboxOverride("hover", btnHover);
			button.AddThemeStyleboxOverride("pressed", btnHover);
			button.AddThemeStyleboxOverride("disabled", Fill(new Color(0.3f, 0.3f, 0.3f, 0.35f)));
			button.AddThemeColorOverride("font_color", LauncherTokens.Walnut);
			button.AddThemeColorOverride("font_hover_color", LauncherTokens.GoldInk);
			button.AddThemeColorOverride("font_disabled_color", LauncherTokens.Sepia);
		}

		return button;
	}

	private static StyleBoxFlat Fill(Color color)
	{
		var box = new StyleBoxFlat { BgColor = color };
		box.SetCornerRadiusAll(LauncherTokens.RadiusSm);
		box.ContentMarginLeft = 10;
		box.ContentMarginRight = 10;
		box.ContentMarginTop = 6;
		box.ContentMarginBottom = 6;
		return box;
	}

	private void Apply(Control control)
	{
		if (_font is not null)
		{
			control.AddThemeFontOverride("font", _font);
		}

		control.AddThemeFontSizeOverride("font_size", _fontSize);
	}
}
