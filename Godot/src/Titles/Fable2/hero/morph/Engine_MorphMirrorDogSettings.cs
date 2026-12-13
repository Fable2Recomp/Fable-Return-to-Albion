using System;
using System.Collections.Generic;
using System.Globalization;
using Refii.Ui;

namespace Refii.Titles.Fable2;

using Refii.Hero;

public sealed class Engine_MorphMirrorDogSettings : IEngine_MorphMirrorPage
{
    public static readonly string[] Breeds =
        { "CreatureDogHero", "CreatureDogHeroHusky", "CreatureDogHeroBloodhound", "CreatureDogHeroDalmation" };

    private static readonly string[] BreedNames =
        { "REFII_F2_DOG_BREED_DEFAULT", "REFII_F2_DOG_BREED_HUSKY", "REFII_F2_DOG_BREED_BLOODHOUND", "REFII_F2_DOG_BREED_DALMATIAN" };

    public const int ModeRow = 0, AlignmentRow = 1;

    private readonly Action<int>? _moved;
    private readonly IReadOnlyDictionary<string, float>? _opened;
    private readonly bool _openedAutomatic;
    private readonly int _openedAlignment;
    private bool _automatic;
    private int _alignment;

    public int Breed { get; private set; }

    public int OpenedBreed { get; }

    public bool HasDog { get; }

    public int Selected { get; private set; }
    public bool Automatic => _automatic;
    public int Count => !HasDog ? 0 : _automatic ? 2 : 3;
    public int BreedRow => _automatic ? 1 : 2;
    private bool IsAlignment(int row) => !_automatic && row == AlignmentRow;
    public float Rotation { get; private set; }
    public float Zoom { get; private set; }
    public string Subtitle => Refii.Text.Engine_OwnWords.Say("REFII_F2_MIRROR_DOG_SUBTITLE");
    public string Status => "";

    public Engine_MorphMirrorDogSettings(int breed, IReadOnlyDictionary<string, float>? look, Action<int>? moved = null)
    {
        _moved = moved;
        HasDog = breed >= -1;
        Breed = OpenedBreed = breed >= 0 && breed < Breeds.Length ? breed : -1;
        _opened = look is null ? null : new Dictionary<string, float>(look);
        _automatic = _openedAutomatic = Engine_DogMorphs.Automatic(look);
        _alignment = _openedAlignment = Engine_DogMorphs.Index(Engine_DogMorphs.Alignment(look));
    }

    public static int BreedOf(float stated) =>
        !float.IsFinite(stated) || stated < -1.5f ? Engine_MorphMirrorRuntime.NoDog
        : stated < -0.5f || stated > Breeds.Length - 0.5f ? -1 : (int)MathF.Round(stated);

    public string Title(int row) => Refii.Text.Engine_OwnWords.Say(
        row == ModeRow ? "REFII_F2_DOG_ALIGNMENT" : IsAlignment(row) ? "REFII_F2_MORPH_MORALITY" : "REFII_F2_DOG_BREED");

    public string Display(int row)
    {
        if (row == ModeRow)
            return Refii.Text.Engine_OwnWords.Say(_automatic ? "REFII_F2_DOG_FOLLOW_HERO" : "REFII_F2_DOG_CUSTOM");
        if (!IsAlignment(row))
            return Refii.Text.Engine_OwnWords.Say(Breed >= 0 ? BreedNames[Breed] : "REFII_F2_DOG_BREED_OTHER");
        float value = Engine_DogMorphs.Value(_alignment);
        return value == 0 ? Refii.Text.Engine_OwnWords.Say("REFII_F2_MORPH_EVIL")
            : value == 1 ? Refii.Text.Engine_OwnWords.Say("REFII_F2_MORPH_GOOD")
            : value == 0.5f ? Refii.Text.Engine_OwnWords.Say("REFII_F2_MORPH_NEUTRAL")
            : Refii.Text.Engine_OwnWords.Say("REFII_F2_MORPH_PERCENT_GOOD", (value * 100).ToString("0", CultureInfo.InvariantCulture));
    }

    public void Select(int direction)
    {
        if (Count == 0) return;
        int next = Math.Clamp(Selected + direction, 0, Count - 1);
        if (next == Selected) return;
        Selected = next;
        _moved?.Invoke(Math.Sign(direction));
    }

    public bool Adjust(int row, int direction)
    {
        if (row < 0 || row >= Count || direction == 0) return false;
        if (row == BreedRow)
        {
            int next = Breed < 0 ? (direction > 0 ? 0 : Breeds.Length - 1) : (Breed + Math.Sign(direction) + Breeds.Length) % Breeds.Length;
            if (next == Breed) return false;
            Breed = next;
        }
        else if (row == ModeRow)
        {
            int next = Engine_UiOptionsPending.HostStep(_automatic ? 1 : 0, Math.Sign(direction), 2);
            if ((next != 0) == _automatic) return false;
            _automatic = next != 0;
        }
        else
        {
            int next = Math.Clamp(_alignment + Math.Sign(direction), 0, Engine_DogMorphs.Steps - 1);
            if (next == _alignment) return false;
            _alignment = next;
        }
        Selected = Math.Min(row, Count - 1);
        _moved?.Invoke(Math.Sign(direction));
        return true;
    }

    public void Reset()
    {
        Breed = OpenedBreed;
        _automatic = _openedAutomatic;
        _alignment = _openedAlignment;
        Selected = Math.Min(Selected, Math.Max(0, Count - 1));
        Rotation = 0;
        Zoom = 0;
    }

    public void ZoomBy(float stick, float wheel, float seconds) =>
        Zoom = Engine_MorphMirrorSettings.Zoomed(Zoom, stick, wheel, seconds);

    public void Rotate(float stick, float drag, float seconds) =>
        Rotation = Engine_MorphMirrorSettings.Turned(Rotation, stick, drag, seconds);

    public IReadOnlyDictionary<string, float>? Look() =>
        _automatic == _openedAutomatic && _alignment == _openedAlignment
            ? _opened
            : Engine_DogMorphs.Look(_automatic, Engine_DogMorphs.Value(_alignment));
}
