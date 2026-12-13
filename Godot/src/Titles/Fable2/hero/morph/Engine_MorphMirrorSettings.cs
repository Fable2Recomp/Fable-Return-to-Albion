using System;
using System.Collections.Generic;
using System.Linq;
using Refii.Ui;

namespace Refii.Titles.Fable2;

using Refii.Hero;

/// <summary>
/// The Mirror's rows: the player's look (the automatic switch, then the stat sliders while manual), then one
/// row per mod morph (<see cref="Engine_ModMorphs"/>), which is always live — mods' morphs answer in
/// both modes — and is written as it moves (<c>write</c>), not on Apply; Cancel and Reset put the
/// weights the Mirror opened with back.
/// </summary>
public sealed class Engine_MorphMirrorSettings : IEngine_MorphMirrorPage
{
    private readonly Engine_UiCharacterOptions _page;
    private readonly Dictionary<string, float> _opened;
    private readonly int[] _original;
    private readonly int[] _values;
    private readonly Action<int>? _moved;
    private readonly IReadOnlyList<ModMorph> _morphs;
    private readonly float[] _morphOriginal;
    private readonly float[] _morphValues;
    private readonly Action<ModMorph, float>? _write;
    public int Selected { get; private set; }
    public int Count => _page.Count + _morphs.Count;
    /// <summary>The look's own rows: 1 (the switch) while automatic.</summary>
    public int LookRows => _page.Count;
    public bool Automatic => _page.Count == 1;
    public string Subtitle => Refii.Text.Engine_OwnWords.Say("REFII_F2_MIRROR_SUBTITLE");
    public string Status => Automatic && Selected < LookRows ? Refii.Text.Engine_OwnWords.Say("REFII_F2_MIRROR_AUTOMATIC_ON") : "";
    public float Rotation { get; private set; }
    public float Zoom { get; private set; }

    /// <param name="look">The player's look in the store (<see cref="Engine_CharacterMorphs"/>), null while it holds none.</param>
    /// <param name="moved">Told the direction (-1 up, 1 down) each time the selection or a value moves.</param>
    /// <param name="morphs">The mod morphs, each with the player's weight now.</param>
    /// <param name="write">Told each mod morph weight as it moves.</param>
    public Engine_MorphMirrorSettings(IReadOnlyDictionary<string, float>? look, Action<int>? moved = null,
        IReadOnlyList<(ModMorph Morph, float Weight)>? morphs = null, Action<ModMorph, float>? write = null)
    {
        _moved = moved;
        _page = new Engine_UiCharacterOptions(look);
        _values = _page.Read();
        _original = (int[])_values.Clone();
        _opened = look is null ? Engine_CharacterMorphs.Look(row => _original[row]) : new Dictionary<string, float>(look);
        _morphs = morphs?.Select(m => m.Morph).ToList() ?? new List<ModMorph>();
        _morphValues = morphs?.Select(m => m.Morph.Value(m.Morph.Index(m.Weight))).ToArray() ?? Array.Empty<float>();
        _morphOriginal = morphs?.Select(m => m.Morph.Clamp(m.Weight)).ToArray() ?? Array.Empty<float>();
        _write = write;
    }

    private int MorphRow(int row) => row - _page.Count;

    public string Title(int row) => row == 0 ? Refii.Text.Engine_OwnWords.Say("REFII_F2_MIRROR_AUTOMATIC") : row < _page.Count ? _page.RowTitle(row) : _morphs[MorphRow(row)].Label;

    public string Display(int row)
    {
        if (row < _page.Count) return _page.Caption(row, _values[row]);
        ModMorph morph = _morphs[MorphRow(row)];
        float value = _morphValues[MorphRow(row)];
        return morph.Minimum == 0 && morph.Maximum == 1
            ? (value * 100).ToString("0", System.Globalization.CultureInfo.InvariantCulture) + "%"
            : value.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture);
    }

    /// <summary>The weight a mod morph row shows, or NaN for a look row.</summary>
    public float MorphWeight(int row) => row >= _page.Count && row < Count ? _morphValues[MorphRow(row)] : float.NaN;
    public void Select(int direction)
    {
        int next = Math.Clamp(Selected + direction, 0, Count - 1);
        if (next == Selected) return;
        Selected = next;
        _moved?.Invoke(Math.Sign(direction));
    }
    public bool Adjust(int row, int direction)
    {
        if (row < 0 || row >= Count) return false;
        if (row >= _page.Count)
        {
            int at = MorphRow(row);
            ModMorph morph = _morphs[at];
            float value = morph.Value(morph.Index(_morphValues[at]) + direction);
            if (value == _morphValues[at]) return false;
            _morphValues[at] = value;
            _write?.Invoke(morph, value);
            Selected = row;
            _moved?.Invoke(Math.Sign(direction));
            return true;
        }

        int choices = _page.Choices(row);
        int next = choices == 2
            ? Engine_UiOptionsPending.HostStep(_values[row], Math.Sign(direction), choices)
            : Math.Clamp(_values[row] + direction, 0, choices - 1);
        if (next == _values[row]) return false;
        _values[row] = next;
        _page.Changed(row, next);
        Selected = Math.Min(row, Count - 1);
        _moved?.Invoke(Math.Sign(direction));
        return true;
    }

    public void Reset()
    {
        Array.Copy(_original, _values, _values.Length);
        _page.Changed(0, _values[0]);
        RestoreMorphs();
        Selected = Math.Min(Selected, Count - 1);
        Rotation = 0;
        Zoom = 0;
    }

    public void Rotate(float stick, float drag, float seconds) => Rotation = Turned(Rotation, stick, drag, seconds);

    public static float Turned(float rotation, float stick, float drag, float seconds)
    {
        if (!float.IsFinite(stick)) stick = 0;
        if (!float.IsFinite(drag)) drag = 0;
        if (!float.IsFinite(seconds)) seconds = 0;
        float axis = Math.Clamp((Math.Abs(stick) - 0.18f) / 0.82f, 0, 1) * Math.Sign(stick);
        float turn = axis * Math.Clamp(seconds, 0, 0.1f) * 2.2f + drag * 0.008f;
        return MathF.IEEERemainder(rotation + turn, MathF.Tau);
    }

    public void ZoomBy(float stick, float wheel, float seconds) => Zoom = Zoomed(Zoom, stick, wheel, seconds);

    public static float Zoomed(float zoom, float stick, float wheel, float seconds)
    {
        if (!float.IsFinite(stick)) stick = 0;
        if (!float.IsFinite(wheel)) wheel = 0;
        if (!float.IsFinite(seconds)) seconds = 0;
        float axis = Math.Clamp((Math.Abs(stick) - 0.18f) / 0.82f, 0, 1) * Math.Sign(stick);
        return Math.Clamp(zoom + axis * Math.Clamp(seconds, 0, 0.1f) * 0.65f +
            Math.Clamp(wheel, -20, 20) * 0.12f, 0, 1);
    }

    /// <summary>The look the rows state: the look the Mirror opened on, exactly, while no row differs from it.</summary>
    public IReadOnlyDictionary<string, float> Look() =>
        _values.SequenceEqual(_original) ? _opened : Engine_CharacterMorphs.Look(row => _values[row]);

    /// <summary>Puts back each mod morph weight the Mirror opened with (Cancel, Reset), writing the ones that moved.</summary>
    public void RestoreMorphs()
    {
        for (int i = 0; i < _morphs.Count; i++)
        {
            if (_morphValues[i] == _morphOriginal[i]) continue;
            _morphValues[i] = _morphOriginal[i];
            _write?.Invoke(_morphs[i], _morphOriginal[i]);
        }
    }
}
