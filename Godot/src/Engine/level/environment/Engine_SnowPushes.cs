using System;
using Godot;
using Refii.Host;

namespace Refii.Level;

/// <summary>
/// The spells' pushes on the modern snow (dynamic_precip.gdshaderinc): the eight slots the guest's
/// weather primitive pushes on `Weather_AddSnowPush` (`RefiiSnowPushEvent`) and the shader clock,
/// integrated frame-by-frame in Modern without polling `GetClassicWeather`.
/// </summary>
public static class Engine_SnowPushes
{
    private const int Texels = 18;
    private const int SlotCount = 8;
    private const float PushExpiryMarginSeconds = 10.0f;

    private static class ShaderNames
    {
        public static readonly StringName PushesName = "fable_snow_pushes";
        public static readonly StringName PushName = "fable_snow_push";
    }

    private static readonly float[] _held = new float[Texels * 4];
    private static readonly byte[] _bytes = new byte[Texels * 16];
    private static readonly HostBridge.SnowPushEvent[] _events = new HostBridge.SnowPushEvent[4];
    private static ImageTexture? _texture;
    private static bool _on;
    private static float _clockSeconds;
    private static float _maxPushEnd;

    internal static float ComputeMaxPushEnd(ReadOnlySpan<float> slots)
    {
        float maxEnd = float.NegativeInfinity;
        int limit = Math.Min(slots.Length, SlotCount * 8);
        for (int baseIndex = 0; baseIndex + 7 < limit; baseIndex += 8)
        {
            float t1 = slots[baseIndex + 3];
            float t2 = slots[baseIndex + 7];
            if (float.IsFinite(t1) && t1 > maxEnd)
            {
                maxEnd = t1;
            }
            if (float.IsFinite(t2) && t2 > maxEnd)
            {
                maxEnd = t2;
            }
        }
        return float.IsFinite(maxEnd) ? maxEnd : 0.0f;
    }

    internal static bool AdvanceClockAndCheckExpired(
        ref float clockSeconds, float maxPushEnd, double deltaSeconds)
    {
        if (deltaSeconds > 0.0 && double.IsFinite(deltaSeconds))
        {
            clockSeconds += (float)deltaSeconds;
        }
        return clockSeconds > maxPushEnd + PushExpiryMarginSeconds;
    }

    internal static void ResetForTest()
    {
        Array.Clear(_held);
        _on = false;
        _clockSeconds = 0.0f;
        _maxPushEnd = 0.0f;
    }

    /// <summary>Drains push events, updates the push texture, and advances the snow push clock while active.</summary>
    public static void Pump(double deltaSeconds = 0.0, bool drainEvents = true)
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

        int drained = 0;
        unsafe
        {
            if (drainEvents)
            {
                drained = HostBridge.DrainSnowPushEvents(_events);
            }
            if (drained > 0)
            {
                HostBridge.SnowPushEvent latest = _events[drained - 1];
                _clockSeconds = latest.ClockSeconds;

                bool changed = _texture is null;
                for (int i = 0; i < _held.Length; i++)
                {
                    float v = latest.Slots[i];
                    changed |= v != _held[i];
                    _held[i] = v;
                }
                _maxPushEnd = ComputeMaxPushEnd(_held);
                if (changed)
                {
                    Buffer.BlockCopy(_held, 0, _bytes, 0, _bytes.Length);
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
                RenderingServer.GlobalShaderParameterSet(
                    ShaderNames.PushName, new Vector2(_clockSeconds, 1.0f));
                return;
            }
        }

        if (!_on)
        {
            return;
        }

        if (AdvanceClockAndCheckExpired(ref _clockSeconds, _maxPushEnd, deltaSeconds))
        {
            _on = false;
            RenderingServer.GlobalShaderParameterSet(ShaderNames.PushName, Vector2.Zero);
            return;
        }

        RenderingServer.GlobalShaderParameterSet(
            ShaderNames.PushName, new Vector2(_clockSeconds, 1.0f));
    }
}
