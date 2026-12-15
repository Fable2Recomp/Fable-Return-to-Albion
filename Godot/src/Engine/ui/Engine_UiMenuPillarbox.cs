using Godot;

namespace Refii.Ui;

/// <summary>
/// Renders left (top-left Good Blue) and right (bottom-right Evil Red) corner-locked warmup smoke
/// pillarboxes outside the locked menu aspect region on ultrawide displays.
/// Zero draw cost when inactive or when the window is at or narrower than <c>menu_aspect_lock</c>.
/// </summary>
public sealed partial class Engine_UiMenuPillarbox : Control
{
	private const string ShaderPath = "res://src/Engine/ui/menu_pillarbox_smoke.gdshader";
	private const string NoisePath = "res://src/Engine/material/preparation_smoke_noise.tres";

	private static Shader? _cachedShader;
	private static Texture2D? _cachedNoise;

	private ColorRect _leftBar = null!;
	private ColorRect _rightBar = null!;
	private ShaderMaterial? _leftMat;
	private ShaderMaterial? _rightMat;
	private float _lastFrac = -1f;
	private float _lastAlpha = -1f;

	/// <summary>
	/// Optional per-frame predicate driving <see cref="UpdateBars"/> automatically from
	/// <see cref="_Process"/> (used when mounted on its own layer without an external driver).
	/// </summary>
	public System.Func<bool>? ActiveWhen { get; set; }

	public override void _Ready()
	{
		SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
		MouseFilter = MouseFilterEnum.Ignore;
		Visible = false;
		SetProcess(ActiveWhen is not null);

		_leftBar = CreateBar("LeftBlueSmoke", -1.0f, out _leftMat);
		_leftBar.AnchorLeft = 0f;
		_leftBar.AnchorTop = 0f;
		_leftBar.AnchorBottom = 1f;
		AddChild(_leftBar);

		_rightBar = CreateBar("RightRedSmoke", 1.0f, out _rightMat);
		_rightBar.AnchorTop = 0f;
		_rightBar.AnchorRight = 1f;
		_rightBar.AnchorBottom = 1f;
		AddChild(_rightBar);
	}

	public override void _Process(double delta)
	{
		if (ActiveWhen is { } predicate)
		{
			UpdateBars(predicate(), GetViewport().GetVisibleRect().Size);
		}
	}

	private static ColorRect CreateBar(string name, float side, out ShaderMaterial? material)
	{
		var rect = new ColorRect
		{
			Name = name,
			Color = Colors.Black,
			MouseFilter = MouseFilterEnum.Ignore,
		};

		material = null;
		_cachedShader ??= ResourceLoader.Exists(ShaderPath) ? ResourceLoader.Load<Shader>(ShaderPath) : null;
		if (_cachedShader is { } shader)
		{
			_cachedNoise ??= LoadNoiseTexture();
			material = new ShaderMaterial { Shader = shader };
			material.SetShaderParameter("bar_side", side);
			material.SetShaderParameter("noise_texture", _cachedNoise);
			rect.Material = material;
		}

		return rect;
	}

	private static Texture2D LoadNoiseTexture()
	{
		if (ResourceLoader.Exists(NoisePath) && ResourceLoader.Load<Texture2D>(NoisePath) is { } prebuilt)
		{
			return prebuilt;
		}

		var noise = new FastNoiseLite
		{
			NoiseType = FastNoiseLite.NoiseTypeEnum.Simplex,
			Frequency = 0.008f,
			FractalType = FastNoiseLite.FractalTypeEnum.Fbm,
			FractalOctaves = 4,
		};
		return new NoiseTexture2D
		{
			Width = 512,
			Height = 512,
			Seamless = true,
			Noise = noise,
		};
	}

	/// <summary>
	/// Updates pillarbox visibility, bar width anchors, and opacity; no-ops on unchanged state.
	/// </summary>
	public void UpdateBars(bool active, Vector2 viewportSize, float alpha = 1f)
	{
		float clampedAlpha = Mathf.Clamp(alpha, 0f, 1f);
		float barFrac = active && clampedAlpha > 0.001f
			? Engine_UiAspectLock.MenuPillarboxFraction(viewportSize)
			: 0f;

		bool wantVisible = barFrac > 0.001f;
		if (Visible != wantVisible)
		{
			Visible = wantVisible;
		}

		if (!wantVisible)
		{
			return;
		}

		if (!Mathf.IsEqualApprox(barFrac, _lastFrac))
		{
			_lastFrac = barFrac;
			_leftBar.AnchorRight = barFrac;
			_leftBar.OffsetLeft = 0f;
			_leftBar.OffsetTop = 0f;
			_leftBar.OffsetRight = 0f;
			_leftBar.OffsetBottom = 0f;

			_rightBar.AnchorLeft = 1f - barFrac;
			_rightBar.OffsetLeft = 0f;
			_rightBar.OffsetTop = 0f;
			_rightBar.OffsetRight = 0f;
			_rightBar.OffsetBottom = 0f;

			_leftMat?.SetShaderParameter("bar_fraction", barFrac);
			_rightMat?.SetShaderParameter("bar_fraction", barFrac);
		}

		if (!Mathf.IsEqualApprox(clampedAlpha, _lastAlpha))
		{
			_lastAlpha = clampedAlpha;
			Modulate = new Color(1f, 1f, 1f, clampedAlpha);
		}
	}
}
