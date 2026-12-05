using Refii.Mods;
using Refii.Text;

namespace Refii.Ui;

/// <summary>
/// The dynamic sky's switches as a host options page, DESCRIBED IN A MOD'S OWN FORMAT: the rows
/// are a <c>settings.ui.json</c>-shaped description (<see cref="Description"/>) read by the same
/// parser a mod's page is built from (<see cref="ModSettingsUi.DescribeRows"/>), over the game's
/// config switches instead of a mod's settings (<see cref="ModSettingsUi.SwitchPage"/>) — the game's
/// page and a mod's are one kind, so a change to how pages read or draw reaches both.
/// </summary>
public static class Engine_UiWeatherOptions
{
	public const string PageName = "DynamicSkyAndWeather";
	public const string OpenCommand = "options:weather";
	public static string Title => Engine_OwnWords.Say("REFII_WEATHER_TITLE");

	/// <summary>
	/// The page's rows, keyed by the switch each one writes, in the order they show. A key's
	/// <c>default</c> is what the sky reads while the switch is unset (Engine_DynamicSky,
	/// Engine_DynamicNightSky, Engine_DynamicSurfaceWeather). The weather override's values are the
	/// presets the dynamic sky takes; the time of day is "auto" or a whole hour; the aurora reads
	/// "on"/"off" also as "true"/"1" and "false"/"0" (<c>Engine_DynamicNightSky.ParseMode</c>).
	/// </summary>
	public const string Description = """
		{
		  "dynamic_sky_and_weather":       { "label": "{REFII_WEATHER_ENABLE}", "type": "toggle", "default": false },
		  "dynamic_sky_volumetric_clouds": { "label": "{REFII_WEATHER_VOLUMETRIC_CLOUDS}", "type": "toggle", "default": false },
		  "dynamic_sky_cloud_shadows":     { "label": "{REFII_WEATHER_CLOUD_SHADOWS}", "type": "toggle", "default": false },
		  "dynamic_sky_weather": { "label": "{REFII_WEATHER_WEATHER_OVERRIDE}", "type": "choice", "default": "theme", "options": [
		    { "value": "theme", "label": "{REFII_WEATHER_AUTO}" }, { "value": "clear", "label": "{REFII_WEATHER_CLEAR}" },
		    { "value": "partlycloudy", "label": "{REFII_WEATHER_PARTLY_CLOUDY}" }, { "value": "cloudy", "label": "{REFII_WEATHER_CLOUDY}" },
		    { "value": "overcast", "label": "{REFII_WEATHER_OVERCAST}" }, { "value": "rain", "label": "{REFII_WEATHER_RAIN}" },
		    { "value": "storm", "label": "{REFII_WEATHER_STORM}" }, { "value": "snow", "label": "{REFII_WEATHER_SNOW}" },
		    { "value": "fog", "label": "{REFII_WEATHER_FOG}" }, { "value": "lightrain", "label": "{REFII_WEATHER_LIGHT_RAIN}" },
		    { "value": "lightsnow", "label": "{REFII_WEATHER_LIGHT_SNOW}" }, { "value": "blizzard", "label": "{REFII_WEATHER_BLIZZARD}" } ] },
		  "dynamic_sky_lighting_override": { "label": "{REFII_WEATHER_LIGHTING_OVERRIDE}", "type": "toggle", "default": false },
		  "dynamic_sky_time_of_day": { "label": "{REFII_WEATHER_TIME_OVERRIDE}", "type": "choice", "default": "auto", "options": [
		    { "value": "auto", "label": "{REFII_WEATHER_AUTO}" },
		    { "value": "0", "label": "00:00" }, { "value": "1", "label": "01:00" }, { "value": "2", "label": "02:00" },
		    { "value": "3", "label": "03:00" }, { "value": "4", "label": "04:00" }, { "value": "5", "label": "05:00" },
		    { "value": "6", "label": "06:00" }, { "value": "7", "label": "07:00" }, { "value": "8", "label": "08:00" },
		    { "value": "9", "label": "09:00" }, { "value": "10", "label": "10:00" }, { "value": "11", "label": "11:00" },
		    { "value": "12", "label": "12:00" }, { "value": "13", "label": "13:00" }, { "value": "14", "label": "14:00" },
		    { "value": "15", "label": "15:00" }, { "value": "16", "label": "16:00" }, { "value": "17", "label": "17:00" },
		    { "value": "18", "label": "18:00" }, { "value": "19", "label": "19:00" }, { "value": "20", "label": "20:00" },
		    { "value": "21", "label": "21:00" }, { "value": "22", "label": "22:00" }, { "value": "23", "label": "23:00" } ] },
		  "dynamic_sky_aurora": { "label": "{REFII_WEATHER_AURORA}", "type": "choice", "default": "auto", "options": [
		    { "value": "auto", "label": "{REFII_WEATHER_AUTO_AURORA}" },
		    { "value": "on", "label": "{GUI_CONTROLS_ON}", "aliases": [ "true", "1" ] },
		    { "value": "off", "label": "{GUI_CONTROLS_OFF}", "aliases": [ "false", "0" ] } ] },
		  "dynamic_sky_surface_weather": { "label": "{REFII_WEATHER_SURFACE_WEATHER}", "type": "toggle", "default": false }
		}
		""";

	private static ModSettingsUi.SwitchPage? _page;

	private static string? _pageCulture;

	/// <summary>
	/// The page the options row opens; registered by the host page kind under <see cref="OpenCommand"/>. Its
	/// rows hold their words resolved (<see cref="ModText.Game"/>), so it is built again when the culture changes.
	/// </summary>
	public static ModSettingsUi.SwitchPage Page
	{
		get
		{
			string culture = Engine_GameCulture.Current;
			if (_page is null || _pageCulture != culture)
			{
				_page = ModSettingsUi.SwitchPage.FromDescription(PageName, Title, Description);
				_pageCulture = culture;
			}

			return _page;
		}
	}
}
