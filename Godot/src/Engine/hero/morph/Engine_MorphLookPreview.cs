using System.Collections.Generic;

namespace Refii.Hero;

/// <summary>
/// The look drawn for one guest player over the look the player store holds for it
/// (<see cref="Engine_CharacterMorphs"/>, null for the game's own): the Mirror's preview while it is
/// open, then a look the Mirror applied until the store holds it or <see cref="PendingSeconds"/> pass
/// (<c>appearance_state</c> lands only where the player is played), then the store's.
/// </summary>
public sealed class Engine_MorphLookPreview
{
    public const double PendingSeconds = 1.0;

    private Dictionary<string, float>? _look;
    private double _appliedAt = double.NaN;

    /// <summary>True while an applied look waits for the store.</summary>
    public bool Pending => _look is not null && !double.IsNaN(_appliedAt);

    /// <summary>The Mirror's preview, drawn until it is replaced; null draws the store's look again.</summary>
    public void Show(IReadOnlyDictionary<string, float>? look)
    {
        _look = look is null ? null : new Dictionary<string, float>(look);
        _appliedAt = double.NaN;
    }

    /// <summary>A look stated to the store at <paramref name="now"/>, drawn until the store holds it.</summary>
    public void Applied(IReadOnlyDictionary<string, float> look, double now)
    {
        _look = new Dictionary<string, float>(look);
        _appliedAt = now;
    }

    /// <summary>The look to draw against the store's <paramref name="stored"/> look at <paramref name="now"/>.</summary>
    public IReadOnlyDictionary<string, float>? Drawn(IReadOnlyDictionary<string, float>? stored, double now)
    {
        if (Pending && (Engine_CharacterMorphs.SameLook(stored, _look) || now - _appliedAt >= PendingSeconds)) Show(null);
        return _look ?? stored;
    }
}
