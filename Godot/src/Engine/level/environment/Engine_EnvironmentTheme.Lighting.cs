using System;
using System.Collections.Generic;
using Refii.Gdb;

namespace Refii.Level;

public static partial class Engine_EnvironmentTheme
{

        /// <summary>The keyframe times of one day set for sky/fog extraction, sorted.</summary>
        public static List<float> DaySetTimes(IReadOnlyList<byte[]> gdbs, uint daySetHash) =>
            Refii.Lighting.Engine_LightingTheme.DaySetTimes(gdbs, daySetHash);

    /// <summary>The tone mapping one theme record states, by its record hash — see
    /// <see cref="Extractor.ExtractToneMapRecord"/>.</summary>
    public static bool TryExtractToneMapRecord(IReadOnlyList<byte[]> gdbs, uint recordHash, out ToneMapTheme theme)
    {
        theme = new ToneMapTheme();
        var extractor = Extractor.Create(gdbs);
        return extractor is not null && extractor.ExtractToneMapRecord(recordHash, theme);
    }

    /// <summary>
    /// The tone mapping ONE Fable 3 theme states at a time of day — the <c>.envtheme</c> a
    /// pushed map id resolves to (<see cref="Engine_EnvThemeFile.TryMapTheme"/>), evaluated at
    /// <paramref name="time"/> alone. Only the parameters the theme itself keyframes are marked
    /// present (<c>Block.IsStated</c>), so a fold over the chain's own tone map leaves the rest
    /// alone, as the guest's <c>sub_82228D38</c> does for a parameter a layer does not state.
    /// </summary>
    public static bool TryExtractToneMapEnvTheme(Engine_EnvThemeFile file, float time, ToneMapTheme theme)
    {
        for (int i = 0; i < ToneMapTheme.ParamCount; i++)
        {
            theme.Present[i] = false;
        }

        return Extractor.ApplyEnvThemeToneMap(Engine_EnvThemeFile.Evaluate(new[] { file }, time), time, theme);
    }

    public static bool TryExtractToneMap(IReadOnlyList<byte[]> gdbs, out ToneMapTheme theme) =>
        TryExtractToneMap(gdbs, 0.5f, out theme);

    public static bool TryExtractToneMap(
        IReadOnlyList<byte[]> gdbs, float targetTime, out ToneMapTheme theme)
    {
        theme = new ToneMapTheme();
        var extractor = Extractor.Create(gdbs);
        if (extractor is null)
        {
            return false;
        }

        extractor.TargetTime = targetTime;
        return extractor.ExtractToneMap(theme);
    }

}
