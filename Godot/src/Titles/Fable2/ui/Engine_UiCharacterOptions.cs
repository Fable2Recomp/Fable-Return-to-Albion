using System;
using System.Collections.Generic;
using System.Globalization;
using Refii.Hero;

namespace Refii.Titles.Fable2;

using Refii.Ui;

/// <summary>The Mirror's look rows over a player's look: the automatic switch, then each input's slider while manual.</summary>
public sealed class Engine_UiCharacterOptions : Engine_UiHostOptionsPage
{
    private readonly IReadOnlyDictionary<string, float>? _look;
    private bool _automatic = true;

    /// <param name="look">The player's look the rows open on (<see cref="Engine_CharacterMorphs"/>), null for the game's own.</param>
    public Engine_UiCharacterOptions(IReadOnlyDictionary<string, float>? look) => _look = look;

    public override string Name => "CharacterMorphs";
    public override string Title => Refii.Text.Engine_OwnWords.Say("REFII_F2_MORPHS_PAGE");
    public override int Count => _automatic ? 1 : Engine_CharacterMorphs.Sliders.Length + 1;
    public override string RowTitle(int row) => row == 0
        ? Refii.Text.Engine_OwnWords.Say("REFII_F2_MORPHS")
        : Refii.Text.Engine_OwnWords.Say("REFII_F2_MORPH_" + Engine_CharacterMorphs.Sliders[row - 1].Input.ToString().ToUpperInvariant());
    public override int Choices(int row) => row == 0 ? 2 : Engine_CharacterMorphs.Steps(Engine_CharacterMorphs.Sliders[row - 1]);

    public override string Caption(int row, int index)
    {
        if (row == 0) return Refii.Text.Engine_OwnWords.Say(index != 0 ? "REFII_DISPLAY_ON" : "REFII_DISPLAY_OFF");
        var slider = Engine_CharacterMorphs.Sliders[row - 1];
        float value = Engine_CharacterMorphs.Value(slider, index);
        if (slider.Input == HeroMorphInput.Age) return value.ToString("0", CultureInfo.InvariantCulture);
        if (slider.Input == HeroMorphInput.Morality)
            return value == 0 ? Refii.Text.Engine_OwnWords.Say("REFII_F2_MORPH_EVIL") : value == 1 ? Refii.Text.Engine_OwnWords.Say("REFII_F2_MORPH_GOOD")
                : value == 0.5f ? Refii.Text.Engine_OwnWords.Say("REFII_F2_MORPH_NEUTRAL")
                : Refii.Text.Engine_OwnWords.Say("REFII_F2_MORPH_PERCENT_GOOD", (value * 100).ToString("0", CultureInfo.InvariantCulture));
        if (slider.Input == HeroMorphInput.Purity)
            return value == 0 ? Refii.Text.Engine_OwnWords.Say("REFII_F2_MORPH_CORRUPT") : value == 1 ? Refii.Text.Engine_OwnWords.Say("REFII_F2_MORPH_PURE")
                : value == 0.5f ? Refii.Text.Engine_OwnWords.Say("REFII_F2_MORPH_NEUTRAL")
                : Refii.Text.Engine_OwnWords.Say("REFII_F2_MORPH_PERCENT_PURE", (value * 100).ToString("0", CultureInfo.InvariantCulture));
        return (value * 100).ToString("0", CultureInfo.InvariantCulture) + "%";
    }

    public override int[] Read()
    {
        _automatic = Engine_CharacterMorphs.Automatic(_look);
        var stats = Engine_CharacterMorphs.Stats(_look);
        var indices = new int[Engine_CharacterMorphs.Sliders.Length + 1];
        indices[0] = _automatic ? 1 : 0;
        for (int i = 0; i < Engine_CharacterMorphs.Sliders.Length; i++)
        {
            var slider = Engine_CharacterMorphs.Sliders[i];
            indices[i + 1] = Engine_CharacterMorphs.Index(slider, stats[slider.Input]);
        }
        return indices;
    }

    public override void Changed(int row, int index)
    {
        if (row == 0) _automatic = index != 0;
    }
}
