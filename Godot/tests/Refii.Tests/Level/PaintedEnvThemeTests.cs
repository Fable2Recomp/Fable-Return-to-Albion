namespace Refii.Tests.Level;

using System;
using System.Collections.Generic;
using System.Text;
using GdUnit4;
using Refii.Level;
using Refii.Lighting;
using static GdUnit4.Assertions;

/// <summary>
/// Fable 3's painted layer resolves a cell's word through EnvironmentThemeMap.txt (sub_821766D0
/// matches entry+16) to an .envtheme, which states only the parameters it carries.
/// </summary>
[TestSuite]
public class PaintedEnvThemeTests
{
	private const uint NoLightId = 0x9EC122A5;

	private static string Colour(string name, float x, float y, float z, float w) =>
		$"<ThemeParam Name=\"{name}\" param_type=\"rgbcolourwithfactor\"><TimelineItem><Time type=\"float\">0.000000 0</Time>" +
		string.Create(System.Globalization.CultureInfo.InvariantCulture, $"<Value><X type=\"float\">{x}</X><Y type=\"float\">{y}</Y><Z type=\"float\">{z}</Z><W type=\"float\">{w}</W></Value>") +
		"</TimelineItem></ThemeParam>";

	private static byte[] Theme(float fadeIn, string parameters) => Encoding.ASCII.GetBytes(
		"<?xml version=\"1.0\"?>\n<EnvironmentTheme version=\"1\">" +
		$"<FadeInTime type=\"float\">{fadeIn}</FadeInTime><FadeOutTime type=\"float\">2</FadeOutTime>" +
		$"<ThemeParams>{parameters}</ThemeParams></EnvironmentTheme>");

	private static List<byte[]> Chain(Dictionary<string, byte[]> files)
	{
		var chain = new List<byte[]>();
		Engine_EnvThemeFile.AppendLevelThemes(null, path => files.TryGetValue(path, out byte[]? b) ? b : null, chain);
		return chain;
	}

	private static Dictionary<string, byte[]> Files() => new()
	{
		[Engine_EnvThemeFile.MapPath] = Encoding.ASCII.GetBytes(
			"Version=1\r\n576DCF9A\r\nEnvThemeBase\r\nnewenvironmentthemes\\EnvThemeBase.envtheme\r\nTrue\r\n" +
			"9EC122A5\r\nBWS_Castle_Interior_NoLight\r\nnewenvironmentthemes\\region_final\\NoLight.envtheme\r\nFalse\r\n"),
		["newenvironmentthemes/envthemebase.envtheme"] = Theme(5f,
			Colour("Main Light Colour", 1.5f, 1.38f, 1.38f, 1.5f) + Colour("Ambient Colour", 0.1f, 0.2f, 0.3f, 1f)),
		["newenvironmentthemes/region_final/nolight.envtheme"] = Theme(3f,
			Colour("Main Light Colour", 0f, 0f, 0f, 0f)),
	};

	[TestCase]
	public void PaintedIdResolvesThroughTheMap()
	{
		Chain(Files());
		AssertBool(Engine_EnvThemeFile.TryMapTheme(NoLightId, out Engine_EnvThemeFile theme, out string name)).IsTrue();
		AssertString(name).IsEqual("BWS_Castle_Interior_NoLight");
		AssertFloat(theme.FadeInTime).IsEqualApprox(3f, 1e-5f);
		AssertFloat(theme.FadeOutTime).IsEqualApprox(2f, 1e-5f);
		AssertBool(Engine_EnvThemeFile.TryMapTheme(0x12345678, out _, out _)).IsFalse();
	}

	[TestCase]
	public void PaintedLayerStatesOnlyWhatItCarries()
	{
		List<byte[]> chain = Chain(Files());
		AssertBool(Engine_LightingTheme.TryExtract(chain, 0.42f, NoLightId, out LightingTheme painted)).IsTrue();
		AssertBool(painted.HasMainLightColour).IsTrue();
		AssertBool(painted.HasAmbientColour).IsFalse();
		AssertFloat(painted.MainLightColour[0]).IsEqualApprox(0f, 1e-6f);

		AssertBool(Engine_LightingTheme.TryExtract(chain, 0.42f, out LightingTheme level)).IsTrue();
		LightingTheme folded = Engine_LightingTheme.FoldPainted(level, painted, 0.5f);
		AssertFloat(folded.MainLightColour[0]).IsEqualApprox(0.75f, 1e-5f);
		AssertFloat(folded.AmbientColour[2]).IsEqualApprox(0.3f, 1e-5f);
	}

	private static string FloatParam(string name, float v) =>
		$"<ThemeParam Name=\"{name}\" param_type=\"float\"><TimelineItem><Time type=\"float\">0.000000 0</Time>" +
		$"<Value type=\"float\">{v.ToString(System.Globalization.CultureInfo.InvariantCulture)}</Value>" +
		"</TimelineItem></ThemeParam>";

	private static string TexParam(string name, string texPath) =>
		$"<ThemeParam Name=\"{name}\" param_type=\"texture\"><TimelineItem><Time type=\"float\">0.000000 0</Time>" +
		$"<TexturePath>{texPath}</TexturePath></TimelineItem></ThemeParam>";

	[TestCase]
	public void EnvThemeWaterExtractsAndFoldsOnlyStatedFields()
	{
		var files = new Dictionary<string, byte[]>
		{
			[Engine_EnvThemeFile.MapPath] = Encoding.ASCII.GetBytes(
				"Version=1\r\n576DCF9A\r\nEnvThemeBase\r\nnewenvironmentthemes\\EnvThemeBase.envtheme\r\nTrue\r\n" +
				"9EC122A5\r\nVistaVariant\r\nnewenvironmentthemes\\region_final\\VistaVariant.envtheme\r\nFalse\r\n"),
			["newenvironmentthemes/envthemebase.envtheme"] = Theme(5f,
				FloatParam("Disable Vista Water", 0f) +
				FloatParam("Ocean Water Height Offset", 2.6f) +
				FloatParam("Water Reflection Strength", 0.95f) +
				FloatParam("Water Glittering Scatter Factor", 0.16f) +
				FloatParam("Water Glittering Strength", 1.5f) +
				FloatParam("Water Glittering Shininess", 440f) +
				FloatParam("Water Colour Extinction Depth Red", 2f) +
				FloatParam("Water Colour Extinction Depth Green", 8f) +
				FloatParam("Water Colour Extinction Depth Blue", 16f) +
				TexParam("Water Normal Map", @"globals\engine\textures\test\WaterNormalmap01.tex")),
			["newenvironmentthemes/region_final/vistavariant.envtheme"] = Theme(2f,
				FloatParam("Ocean Water Height Offset", -2.6f)),
		};

		List<byte[]> chain = Chain(files);
		AssertBool(Engine_ThemeTimeline.TryExtractWaterBlended(chain, 0.5f, out WaterTheme level)).IsTrue();
		AssertFloat(level[WaterThemeParam.DisableVistaWater]).IsEqualApprox(0f, 1e-5f);
		AssertFloat(level[WaterThemeParam.OceanWaterHeightOffset]).IsEqualApprox(2.6f, 1e-5f);
		AssertFloat(level[WaterThemeParam.ReflectionStrength]).IsEqualApprox(0.95f, 1e-5f);
		AssertFloat(level[WaterThemeParam.GlitterPower]).IsEqualApprox(440f, 1e-4f);
		AssertBool(level.HasNormalMap).IsTrue();
		AssertInt((int)level.NormalMapHash).IsNotEqual(0);
		AssertBool(level[WaterThemeParam.ShallowB] > level[WaterThemeParam.ShallowR]).IsTrue();

		AssertBool(Engine_ThemeTimeline.TryExtractWaterBlended(chain, 0.5f, NoLightId, out WaterTheme painted)).IsTrue();
		AssertBool(painted.Stated[WaterThemeParam.OceanWaterHeightOffset]).IsTrue();
		AssertBool(painted.Stated[WaterThemeParam.DisableVistaWater]).IsFalse();
		AssertBool(painted.Stated[WaterThemeParam.ShallowR]).IsFalse();
		AssertFloat(painted[WaterThemeParam.OceanWaterHeightOffset]).IsEqualApprox(-2.6f, 1e-5f);

		WaterTheme folded = Engine_WaterTheme.FoldPainted(level, painted, 0.5f);
		AssertFloat(folded[WaterThemeParam.OceanWaterHeightOffset]).IsEqualApprox(0f, 1e-5f);
		AssertFloat(folded[WaterThemeParam.ReflectionStrength]).IsEqualApprox(0.95f, 1e-5f);
	}
}
