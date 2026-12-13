using System;
using System.Collections.Generic;
using System.Globalization;

namespace Refii.Hero;

public static class Engine_DogMorphs
{
    public const string StorePrefix = "dog_morphs.";
    public const string StoreAutomaticKey = StorePrefix + "automatic";
    public const string StoreAlignmentKey = StorePrefix + "alignment";

    public const uint TypeGood = 9;

    public const uint TypeEvil = 12;

    public const float Step = 0.05f;

    public const float Neutral = 0.5f;

    public static int Steps => (int)MathF.Round(1 / Step) + 1;

    public static int Index(float alignment) =>
        Math.Clamp((int)MathF.Round((float.IsFinite(alignment) ? alignment : Neutral) / Step), 0, Steps - 1);

    public static float Value(int index) => Math.Clamp(Math.Clamp(index, 0, Steps - 1) * Step, 0, 1);

    public static float GoodWeight(float alignment) =>
        float.IsFinite(alignment) && alignment > Neutral ? Math.Min(1, (alignment - Neutral) * 2) : 0;

    public static float EvilWeight(float alignment) =>
        float.IsFinite(alignment) && alignment < Neutral ? Math.Min(1, (Neutral - alignment) * 2) : 0;

    public static Dictionary<string, float> Look(bool automatic, float alignment) => new(2)
    {
        [StoreAutomaticKey] = automatic ? 1 : 0,
        [StoreAlignmentKey] = Value(Index(alignment)),
    };

    public static bool Automatic(IReadOnlyDictionary<string, float>? look) =>
        look is null || !look.TryGetValue(StoreAutomaticKey, out float mode) || mode != 0;

    public static float Alignment(IReadOnlyDictionary<string, float>? look) =>
        look is not null && look.TryGetValue(StoreAlignmentKey, out float value) && float.IsFinite(value)
            ? Math.Clamp(value, 0, 1)
            : Neutral;

    public static Dictionary<string, float>? StoredLook(Func<string, float?> get)
    {
        if (get(StoreAutomaticKey) is not { } automatic || !float.IsFinite(automatic)) return null;
        float alignment = get(StoreAlignmentKey) is { } value && float.IsFinite(value) ? value : Neutral;
        return Look(automatic != 0, alignment);
    }

    public static bool States(IReadOnlyDictionary<string, float>? stored, IReadOnlyDictionary<string, float> look) =>
        stored is null ? !Automatic(look) : !Engine_CharacterMorphs.SameLook(stored, look);

    public static string[] StateCommands(int player, IReadOnlyDictionary<string, float> look)
    {
        string who = player.ToString(CultureInfo.InvariantCulture);
        return new[]
        {
            "player_save " + who + " " + StoreAlignmentKey + " " + Alignment(look).ToString("R", CultureInfo.InvariantCulture),
            "player_save " + who + " " + StoreAutomaticKey + " " + (Automatic(look) ? "1" : "0"),
        };
    }

    public static string BridgePrefix(int player) => Engine_CharacterMorphs.BridgePrefix(player) + "dog.";

    public static void Publish(IReadOnlyDictionary<string, float>? look, Action<string, float> set, int player, int generation)
    {
        bool automatic = Automatic(look);
        float alignment = Alignment(look);
        string prefix = BridgePrefix(player);
        set(prefix + TypeGood.ToString(CultureInfo.InvariantCulture), automatic ? 0 : GoodWeight(alignment));
        set(prefix + TypeEvil.ToString(CultureInfo.InvariantCulture), automatic ? 0 : EvilWeight(alignment));
        set(prefix + "automatic", automatic ? 1 : 0);
        set(prefix + "generation", generation);
    }
}
