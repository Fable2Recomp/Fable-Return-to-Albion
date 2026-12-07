using System;
using System.Collections.Generic;
using System.Globalization;

namespace Refii.Hero;

/// <summary>
/// Murgo's Mirror's look, in its two forms: the player STORE's <c>character_morphs.*</c> set (each
/// guest player's look, saved with that player's hero beside its save, owned by the machine that
/// plays the hero and the same on both co-op machines; a store without it is the game's own look),
/// and the weights and judged inputs published per guest player for the morph hook
/// (<c>refii.character_morphs.p&lt;N&gt;.*</c>, character_morph_hooks.cpp).
/// </summary>
public static class Engine_CharacterMorphs
{
    /// <summary>The store's look keys (refii_mod_appearance's): <c>character_morphs.automatic</c> and one per input.</summary>
    public const string StorePrefix = "character_morphs.";
    public const string StoreAutomaticKey = StorePrefix + "automatic";

    public static readonly HeroMorphSlider[] Sliders =
    {
        new(HeroMorphInput.Strength, "Strength", 0, 1, 0.05f),
        new(HeroMorphInput.Skill, "Skill", 0, 1, 0.05f),
        new(HeroMorphInput.Will, "Will", 0, 1, 0.05f),
        new(HeroMorphInput.Fat, "Weight", 0, 1, 0.05f),
        new(HeroMorphInput.Height, "Height", -1, 1, 0.05f),
        new(HeroMorphInput.Tan, "Tan", 0, 1, 0.05f),
        new(HeroMorphInput.Morality, "Morality appearance", 0, 1, 0.05f),
        new(HeroMorphInput.Purity, "Purity appearance", 0, 1, 0.05f),
        new(HeroMorphInput.Age, "Age appearance", 18, 60, 1),
    };

    /// <summary>
    /// The inputs villagers judge the hero's looks by, read as the CECStats fields and CECAge's years
    /// themselves rather than through the weight function: the appearance opinion
    /// <c>sub_82791658</c> (age, fat, tan, strength) and a reaction line's HeroAppearanceChecks
    /// <c>sub_8278F848</c> (fat, strength, height, tan, will, normalised purity, age).
    /// </summary>
    public static readonly HeroMorphInput[] JudgedInputs =
    {
        HeroMorphInput.Tan, HeroMorphInput.Fat, HeroMorphInput.Height, HeroMorphInput.Strength,
        HeroMorphInput.Will, HeroMorphInput.Purity, HeroMorphInput.Age,
    };

    private static string Name(HeroMorphInput input) => input.ToString().ToLowerInvariant();

    /// <summary>The store's keys, by input and made once: the look is compared every frame, on a standing world too.</summary>
    private static readonly string[] StoreKeys = StoreKeysByInput();

    private static string[] StoreKeysByInput()
    {
        var keys = new string[(int)HeroMorphInput.Age + 1];
        for (int i = 0; i < keys.Length; i++) keys[i] = StorePrefix + Name((HeroMorphInput)i);
        return keys;
    }

    public static string StoreKey(HeroMorphInput input) => StoreKeys[(int)input];

    public static string BridgePrefix(int player) =>
        "refii.character_morphs.p" + player.ToString(CultureInfo.InvariantCulture) + ".";

    public static string BridgeKey(HeroMorphInput input, int player) => BridgePrefix(player) + Name(input);

    /// <summary>True when a look is the game's own: no look, or one whose mode is automatic.</summary>
    public static bool Automatic(IReadOnlyDictionary<string, float>? look) =>
        look is null || !look.TryGetValue(StoreAutomaticKey, out float mode) || mode != 0;

    /// <summary>The inputs a look states, each clamped to its slider; an input it lacks, or holds as no number, is the default.</summary>
    public static HeroMorphStats Stats(IReadOnlyDictionary<string, float>? look)
    {
        var stats = new HeroMorphStats();
        if (look is null) return stats;
        foreach (var slider in Sliders)
        {
            if (look.TryGetValue(StoreKey(slider.Input), out float value) && float.IsFinite(value))
                Engine_HeroMorphSliders.Set(stats, slider, value);
        }
        return stats;
    }

    public static int Steps(HeroMorphSlider slider) =>
        (int)MathF.Round((slider.Maximum - slider.Minimum) / slider.Step) + 1;

    public static int Index(HeroMorphSlider slider, float value) =>
        Math.Clamp((int)MathF.Round((value - slider.Minimum) / slider.Step), 0, Steps(slider) - 1);

    public static float Value(HeroMorphSlider slider, int index) =>
        Math.Clamp(slider.Minimum + Math.Clamp(index, 0, Steps(slider) - 1) * slider.Step,
            slider.Minimum, slider.Maximum);

    /// <summary>The look the Mirror's rows state: row 0 the mode (non-zero automatic), then each slider's step.</summary>
    public static Dictionary<string, float> Look(Func<int, int> index)
    {
        var look = new Dictionary<string, float>(Sliders.Length + 1) { [StoreAutomaticKey] = index(0) != 0 ? 1 : 0 };
        for (int i = 0; i < Sliders.Length; i++) look[StoreKey(Sliders[i].Input)] = Value(Sliders[i], index(i + 1));
        return look;
    }

    /// <summary>
    /// True when the Mirror's Apply of <paramref name="look"/> has something to write over the
    /// <paramref name="stored"/> look: a store without a look stays without one while the look is automatic.
    /// </summary>
    public static bool States(IReadOnlyDictionary<string, float>? stored, IReadOnlyDictionary<string, float> look) =>
        stored is null ? !Automatic(look) : !SameLook(stored, look);

    /// <summary>The look the store holds for a player, or null while it lacks any key (a store just emptied).</summary>
    public static Dictionary<string, float>? StoredLook(Func<string, float?> get)
    {
        var look = new Dictionary<string, float>(Sliders.Length + 1);
        return StoredLook(get, look) ? look : null;
    }

    /// <summary><see cref="StoredLook(Func{string, float?})"/> into a kept dictionary, replacing what it held; false where that answers null.</summary>
    public static bool StoredLook(Func<string, float?> get, Dictionary<string, float> look)
    {
        look.Clear();
        if (get(StoreAutomaticKey) is not { } automatic) return false;
        look[StoreAutomaticKey] = automatic;
        foreach (var slider in Sliders)
        {
            if (get(StoreKey(slider.Input)) is not { } value || !float.IsFinite(value)) return false;
            look[StoreKey(slider.Input)] = value;
        }
        return true;
    }

    /// <summary>The guest command that states <paramref name="player"/>'s look into the store (mod_commands.cpp <c>appearance_state</c>).</summary>
    public static string StateCommand(int player, IReadOnlyDictionary<string, float> look)
    {
        static string Number(float value) => value.ToString("R", CultureInfo.InvariantCulture);
        var line = new System.Text.StringBuilder("appearance_state ");
        line.Append(player.ToString(CultureInfo.InvariantCulture)).Append(' ')
            .Append(look.TryGetValue(StoreAutomaticKey, out float automatic) && automatic == 0 ? '0' : '1');
        foreach (HeroMorphInput input in StateOrder)
            line.Append(' ').Append(Number(look.TryGetValue(StoreKey(input), out float value) ? value : new HeroMorphStats()[input]));
        return line.ToString();
    }

    /// <summary>The inputs of an <c>appearance_state</c> line, in refii_mod_appearance_t's order.</summary>
    public static readonly HeroMorphInput[] StateOrder =
    {
        HeroMorphInput.Tan, HeroMorphInput.Fat, HeroMorphInput.Height, HeroMorphInput.Strength, HeroMorphInput.Skill,
        HeroMorphInput.Will, HeroMorphInput.Morality, HeroMorphInput.Purity, HeroMorphInput.Age,
    };

    public static bool SameLook(IReadOnlyDictionary<string, float>? a, IReadOnlyDictionary<string, float>? b)
    {
        if (a is null || b is null) return a is null && b is null;
        if (a.Count != b.Count) return false;
        // The concrete enumerator where there is one: through the interface it is an object per compare.
        if (a is Dictionary<string, float> concrete)
        {
            foreach (var (key, value) in concrete)
            {
                if (!b.TryGetValue(key, out float other) || other != value) return false;
            }
            return true;
        }
        foreach (var (key, value) in a)
        {
            if (!b.TryGetValue(key, out float other) || other != value) return false;
        }
        return true;
    }

    /// <summary>The skin tan a look states for the composites, 0..1; 0.5 is the guest's own.</summary>
    public static float LookTan(IReadOnlyDictionary<string, float>? look) =>
        look is not null && look.TryGetValue(StoreAutomaticKey, out float automatic) && automatic == 0 &&
        look.TryGetValue(StoreKey(HeroMorphInput.Tan), out float tan) ? Math.Clamp(tan, 0, 1) : 0.5f;

    /// <summary>
    /// Publishes guest player <paramref name="player"/>'s look for the morph hook: the weight of each
    /// morph type 2..18 (<see cref="Engine_HeroMorphState.Weight"/>, the weight function), the
    /// judged inputs, the mode, then the generation the hook re-reads on. No look is automatic.
    /// </summary>
    public static void Publish(IReadOnlyDictionary<string, float>? look, Action<string, float> set, int player, int generation)
    {
        HeroMorphStats stats = Stats(look);
        bool automatic = Automatic(look);
        string prefix = BridgePrefix(player);
        for (uint type = 2; type <= 18; type++)
            set(prefix + type.ToString(CultureInfo.InvariantCulture), Engine_HeroMorphState.Weight(stats, type));
        foreach (HeroMorphInput input in JudgedInputs)
            set(BridgeKey(input, player), stats[input]);
        set(prefix + "automatic", automatic ? 1 : 0);
        set(prefix + "generation", generation);
    }
}
