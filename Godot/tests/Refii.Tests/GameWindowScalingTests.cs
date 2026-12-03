using System.Collections.Generic;
using GdUnit4;
using Godot;
using Refii.Game;
using static GdUnit4.Assertions;

namespace Refii.Tests;

/// <summary>
/// Verifies 3D viewport scaling across maximized high-DPI windows, explicit target resolutions,
/// <c>display_resolution = "native"</c> (Match Window), and FSR quality modes.
/// </summary>
[TestSuite]
public sealed class GameWindowScalingTests
{
	[TestCase]
	public void Windowed1280x720MaximizedTo2880x1800_Clamps3DBufferTo720pHeight()
	{
		var settings = GameWindowSettings.FromValues(new Dictionary<string, string>
		{
			["display_resolution"] = "1280x720",
			["fullscreen"] = "false",
			["borderless"] = "false",
			["render_scaler"] = "bilinear",
			["render_scale_percent"] = "100",
			["mesh_lod_pixels"] = "1.0",
		}, "refii.toml");

		AssertThat(settings.MatchWindowResolution).IsFalse();
		(float scale, float lodThreshold) = settings.ComputeViewport3DParameters(new Vector2I(2880, 1800));
		// 720 / 1800 = 0.40 -> 1152x720 (~0.83M px) instead of 2880x1800 (5.18M px)!
		AssertThat(Mathf.Abs(scale - 0.40f) < 1e-4f).IsTrue();
		AssertThat(lodThreshold > 0f).IsTrue();
	}

	[TestCase]
	public void MatchWindowResolution_RendersFullWindowTimesScalePercent()
	{
		var settings = GameWindowSettings.FromValues(new Dictionary<string, string>
		{
			["display_resolution"] = "native",
			["fullscreen"] = "false",
			["render_scaler"] = "bilinear",
			["render_scale_percent"] = "100",
		}, "refii.toml");

		AssertThat(settings.MatchWindowResolution).IsTrue();
		(float scale, _) = settings.ComputeViewport3DParameters(new Vector2I(2880, 1800));
		AssertThat(Mathf.Abs(scale - 1.0f) < 1e-4f).IsTrue();
	}

	[TestCase]
	public void MatchWindowWithFsrUltraQuality_UsesActualWindowResolutionTimesFsrRatio()
	{
		var settings = GameWindowSettings.FromValues(new Dictionary<string, string>
		{
			["display_resolution"] = "native",
			["fullscreen"] = "true",
			["render_scaler"] = "fsr",
			["fsr_quality"] = "ultra_quality",
		}, "refii.toml");

		AssertThat(settings.Scaler).IsEqual("fsr");
		(float scale, _) = settings.ComputeViewport3DParameters(new Vector2I(2880, 1800));
		AssertThat(Mathf.Abs(scale - (1.0f / 1.3f)) < 1e-4f).IsTrue();
	}

	[TestCase]
	public void WindowSmallerThanTargetResolution_DoesNotSupersampleAccidentally()
	{
		var settings = GameWindowSettings.FromValues(new Dictionary<string, string>
		{
			["display_resolution"] = "1920x1080",
			["fullscreen"] = "false",
			["render_scaler"] = "bilinear",
			["render_scale_percent"] = "100",
		}, "refii.toml");

		(float scale, _) = settings.ComputeViewport3DParameters(new Vector2I(1280, 720));
		AssertThat(Mathf.Abs(scale - 1.0f) < 1e-4f).IsTrue();
	}

	[TestCase]
	public void ResolveVsyncMode_HonoursVsyncOffAcrossVulkanAndD3D12()
	{
		var vsyncOff = GameWindowSettings.FromValues(new Dictionary<string, string>
		{
			["vsync_mode"] = "off",
		}, "refii.toml");
		AssertThat(vsyncOff.Vsync).IsFalse();
		AssertThat(GameWindow.ResolveVsyncMode(vsyncOff, isD3d12: false)).IsEqual(DisplayServer.VSyncMode.Disabled);
		AssertThat(GameWindow.ResolveVsyncMode(vsyncOff, isD3d12: true)).IsEqual(DisplayServer.VSyncMode.Disabled);

		var mailbox = GameWindowSettings.FromValues(new Dictionary<string, string>
		{
			["vsync_mode"] = "mailbox",
		}, "refii.toml");
		AssertThat(GameWindow.ResolveVsyncMode(mailbox, isD3d12: false)).IsEqual(DisplayServer.VSyncMode.Mailbox);
		AssertThat(GameWindow.ResolveVsyncMode(mailbox, isD3d12: true)).IsEqual(DisplayServer.VSyncMode.Enabled);

		var adaptive = GameWindowSettings.FromValues(new Dictionary<string, string>
		{
			["vsync_mode"] = "adaptive",
		}, "refii.toml");
		AssertThat(GameWindow.ResolveVsyncMode(adaptive, isD3d12: false)).IsEqual(DisplayServer.VSyncMode.Adaptive);
		AssertThat(GameWindow.ResolveVsyncMode(adaptive, isD3d12: true)).IsEqual(DisplayServer.VSyncMode.Enabled);
	}

	[TestCase]
	public void UnifiedWindowSettings_Hdr2DMobileClampMipBiasAndVibrationStrength()
	{
		var noFile = GameWindowSettings.FromValues(new Dictionary<string, string>(), string.Empty);
		AssertThat(noFile.Hdr2D).IsTrue();

		var mobileConfig = GameWindowSettings.FromValues(new Dictionary<string, string>
		{
			["render_scaler"] = "fsr2",
			["taa"] = "true",
			["render_scale_percent"] = "50",
		}, "refii.toml");
		var mobileQuality = mobileConfig.ResolveRoot3DQuality(
			new Vector2I(1280, 720), activeWorld: true, isMobileRenderer: true);
		AssertThat(mobileQuality.ScalingMode).IsEqual(Viewport.Scaling3DModeEnum.Bilinear);
		AssertThat(mobileQuality.UseTaa).IsFalse();
		AssertThat(Mathf.Abs(mobileQuality.ScalingScale - 0.5f) < 1e-4f).IsTrue();

		AssertThat(Mathf.Abs(GameWindowSettings.ResolveTextureMipmapBias(
			0f, 0.5f, Viewport.Scaling3DModeEnum.Bilinear, useTaa: false) - 1.0f) < 1e-4f).IsTrue();
		AssertThat(Mathf.Abs(GameWindowSettings.ResolveTextureMipmapBias(
			0f, 0.5f, Viewport.Scaling3DModeEnum.Fsr2, useTaa: false)) < 1e-4f).IsTrue();
		AssertThat(Mathf.Abs(GameWindowSettings.ResolveTextureMipmapBias(
			0f, 0.5f, Viewport.Scaling3DModeEnum.Bilinear, useTaa: true)) < 1e-4f).IsTrue();

		AssertThat(GameInput.ResolveVibrationStrength(new Dictionary<string, string>(), isMobileOs: false)).IsEqual(1f);
		AssertThat(GameInput.ResolveVibrationStrength(new Dictionary<string, string>(), isMobileOs: true)).IsEqual(0.5f);
		AssertThat(GameInput.ResolveVibrationStrength(
			new Dictionary<string, string> { [GameInput.VibrationStrengthKey] = "60" }, isMobileOs: false)).IsEqual(0.6f);
	}

	[TestCase]
	public void SharedParserPreservesNoFileAndEmptyFileDefaults()
	{
		var empty = new Dictionary<string, string>();
		var absent = GameWindowSettings.FromValues(empty, string.Empty);
		var present = GameWindowSettings.FromValues(empty, "refii.toml");
		foreach (var settings in new[] { absent, present })
		{
			AssertThat(settings.Size).IsEqual(new Vector2I(1280, 720));
			AssertThat(settings.RenderScalePercent).IsEqual(100);
			AssertThat(settings.RenderScale).IsEqual(1f);
			AssertThat(settings.Vsync).IsTrue();
			AssertThat(settings.Scaler).IsEqual("bilinear");
			AssertThat(settings.Anisotropic).IsEqual(4);
		}
		AssertThat(absent.Source).IsEqual("defaults (no refii.toml found)");
		AssertThat(absent.VsyncMode).IsNull();
		AssertThat(absent.MeshLodPixels).IsEqual(0f);
		AssertThat(absent.SunShadowMap).IsEqual(0);
		AssertThat(present.Source).IsEqual("defaults (unset in refii.toml)");
		AssertThat(present.VsyncMode).IsEqual("mailbox");
		AssertThat(present.MeshLodPixels).IsEqual(1f);
		AssertThat(present.SunShadowMap).IsEqual(4096);
	}

	[TestCase]
	public void SharedResolutionPrecedenceAndClampsStayIntact()
	{
		var values = new Dictionary<string, string>
		{
			["display_resolution"] = "1920x1080", ["window_width"] = "1024", ["window_height"] = "576",
			["video_mode_width"] = "800", ["video_mode_height"] = "600",
		};
		AssertThat(GameWindowSettings.FromValues(values, "source.toml").Size).IsEqual(new Vector2I(1920, 1080));
		values["display_resolution"] = "bad";
		AssertThat(GameWindowSettings.FromValues(values, "source.toml").Size).IsEqual(new Vector2I(1024, 576));
		values["window_width"] = "-1";
		AssertThat(GameWindowSettings.FromValues(values, "source.toml").Size).IsEqual(new Vector2I(800, 600));
		values["display_resolution"] = "1x2";
		AssertThat(GameWindowSettings.FromValues(values, "source.toml").Size).IsEqual(new Vector2I(320, 240));
		AssertThat(GameWindowSettings.FromValues(values, "source.toml").Source).IsEqual("source.toml");
	}

	[TestCase]
	public void SharedDesktopSettingsKeepTheirNormalization()
	{
		var values = new Dictionary<string, string>
		{
			["fullscreen"] = "true", ["borderless"] = "1", ["monitor"] = "-1", ["vsync"] = "false",
			["vsync_mode"] = " ON ", ["max_fps"] = "-4", ["draw_latency_ticks"] = "2.5",
			["mesh_lod_pixels"] = "80", ["sun_shadow_map"] = "12", ["render_scale_percent"] = "67",
			["msaa"] = "4", ["render_scaler"] = " FSR2 ", ["fsr_quality"] = " PERFORMANCE ",
			["fsr_sharpness"] = "4", ["texture_mipmap_bias"] = "-3", ["screen_space_aa"] = " FXAA ",
			["taa"] = "true", ["anisotropic_filtering"] = "16", ["debanding"] = "true",
			["hdr_output"] = "true", ["hdr_reference_nits"] = "-2", ["hdr_peak_nits"] = "1000",
		};
		var settings = GameWindowSettings.FromValues(values, "source.toml");
		AssertThat(settings.Fullscreen && settings.Borderless && settings.Taa && settings.Debanding && settings.Hdr).IsTrue();
		AssertThat(settings.Monitor).IsEqual(0);
		AssertThat(settings.Vsync).IsFalse();
		AssertThat(settings.VsyncMode).IsEqual("on");
		AssertThat(settings.MaxFps).IsEqual(0);
		AssertThat(settings.DrawLatencyTicks).IsEqual(2.5f);
		AssertThat(settings.MeshLodPixels).IsEqual(64f);
		AssertThat(settings.SunShadowMap).IsEqual(512);
		AssertThat(settings.Msaa).IsEqual(4);
		AssertThat(settings.RenderScalePercent).IsEqual(67);
		AssertThat(settings.Scaler).IsEqual("fsr2");
		AssertThat(settings.FsrQuality).IsEqual("performance");
		AssertThat(settings.RenderScale).IsEqual(0.5f);
		AssertThat(settings.FsrSharpness).IsEqual(2f);
		AssertThat(settings.MipmapBias).IsEqual(-2f);
		AssertThat(settings.ScreenSpaceAa).IsEqual("fxaa");
		AssertThat(settings.Anisotropic).IsEqual(16);
		AssertThat(settings.HdrReferenceNits).IsEqual(0f);
		AssertThat(settings.HdrPeakNits).IsEqual(1000f);
	}

	[TestCase]
	public void RenderPercentageValidationUsesSharedPolicy()
	{
		foreach ((string raw, int expected) in new[]
		{
			("67", 67), ("\"50\"", 50), ("0", 25), ("-20", 25), ("201", 200),
			("25", 25), ("200", 200), ("1.5", 100), ("NaN", 100), ("invalid", 100),
		})
		{
			var settings = GameWindowSettings.FromValues(
				new Dictionary<string, string> { ["render_scale_percent"] = raw }, "runtime.toml");
			AssertThat(settings.RenderScalePercent).IsEqual(expected);
		}
	}

	[TestCase]
	public void MobileRendererUsesPercentageAndDebugServerRequiresPrivateHandshake()
	{
		var settings = GameWindowSettings.FromValues(new Dictionary<string, string>
		{
			["render_scale_percent"] = "67", ["render_scaler"] = "fsr2", ["fsr_quality"] = "performance",
		}, "runtime.toml");
		var quality = settings.ResolveRoot3DQuality(new Vector2I(1280, 720), activeWorld: true, isMobileRenderer: true);
		AssertThat(Mathf.Abs(quality.ScalingScale - 0.67f) < 1e-4f).IsTrue();

		AssertThat(GameDebugServer.IsWanted(isMobileOs: true, envPort: "8787", configWants: false)).IsFalse();
		AssertThat(GameDebugServer.IsWanted(isMobileOs: true, envPort: null, configWants: true)).IsTrue();
		AssertThat(GameDebugServer.IsWanted(isMobileOs: false, envPort: "1", configWants: false)).IsTrue();

		string appRoot = System.IO.Path.Combine("data", "runtime");
		string profile = System.IO.Path.Combine("users", "me");
		AssertThat(GameDebugServer.ResolveHandshakePath(isMobileOs: true, envHandshake: "/sdcard/bad.json", appRoot, profile))
			.IsEqual(System.IO.Path.Combine(appRoot, "debug", "refii-debug.json"));
		AssertThat(GameDebugServer.ResolveHandshakePath(isMobileOs: false, envHandshake: "/tmp/custom.json", appRoot, profile))
			.IsEqual("/tmp/custom.json");
	}
}
