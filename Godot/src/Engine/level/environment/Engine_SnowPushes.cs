using Godot;
using Refii.Host;

namespace Refii.Level;

/// <summary>
/// The spells' pushes on the modern snow (dynamic_precip.gdshaderinc): the eight slots the guest's
/// weather primitive holds (header [8..79] of the weather export, Engine_ClassicWeather.StatePushes)
/// and its clock (header [4]), as a small texture and a global the snow reads.
/// </summary>
public static class Engine_SnowPushes
{
    private const int Texels = 18;

    private static class ShaderNames
    {
        public static readonly StringName PushesName = "fable_snow_pushes";
        public static readonly StringName PushName = "fable_snow_push";
    }

    private static readonly float[] _weather = new float[HostBridge.ClassicWeatherHeader];
    private static readonly float[] _held = new float[Texels * 4];
    private static readonly byte[] _bytes = new byte[Texels * 16];
    private static readonly HostBridge.SnowPushEvent[] _events = new HostBridge.SnowPushEvent[4];
    private static ImageTexture? _texture;
    private static bool _on;

    internal static int WeatherFallbackLength => _weather.Length;

    /// <summary>Publishes the slots when they change and the clock every frame. Main thread, once a frame.</summary>
    public static void Pump()
    {
        if (!Engine_DynamicSky.Enabled)
        {
            if (_on)
            {
                _on = false;
                RenderingServer.GlobalShaderParameterSet(ShaderNames.PushName, Vector2.Zero);
            }
            return;
        }

        float clockSeconds = 0f;
        bool live = false;
        unsafe
        {
            int drained = HostBridge.DrainSnowPushEvents(_events);
            if (drained > 0)
            {
                HostBridge.SnowPushEvent latest = _events[drained - 1];
                clockSeconds = latest.ClockSeconds;
                for (int i = 0; i < _held.Length; i++)
                {
                    _weather[8 + i] = latest.Slots[i];
                }
                live = true;
            }
        }

        // P1A header-only fallback (80 floats): skips walking 64 scene lights in GetClassicWeather
        // until P1B native hooks emit RefiiSnowPushEvent directly.
        if (!live)
        {
            live = HostBridge.GetClassicWeather(_weather) >= HostBridge.ClassicWeatherHeader;
            if (!live)
            {
                if (_on)
                {
                    _on = false;
                    RenderingServer.GlobalShaderParameterSet(ShaderNames.PushName, Vector2.Zero);
                }
                return;
            }
            clockSeconds = _weather[4];
        }

        bool changed = _texture is null;
        for (int i = 0; i < _held.Length; i++)
        {
            float v = _weather[8 + i];
            changed |= v != _held[i];
            _held[i] = v;
        }
        if (changed)
        {
            System.Buffer.BlockCopy(_held, 0, _bytes, 0, _bytes.Length);
            if (_texture is null)
            {
                var image = Image.CreateFromData(Texels, 1, false, Image.Format.Rgbaf, _bytes);
                _texture = Refii.Textures.Engine_TextureUpload.CreateTexture(image);
                RenderingServer.GlobalShaderParameterSet(ShaderNames.PushesName, _texture);
            }
            else
            {
                Refii.Textures.Engine_TextureUpload.UpdateFromData(
                    _texture, Texels, 1, false, Image.Format.Rgbaf, _bytes);
            }
        }
        _on = true;
        RenderingServer.GlobalShaderParameterSet(ShaderNames.PushName, new Vector2(clockSeconds, 1f));
    }
}
