using Godot;
using System.Collections.Generic;
using Refii.Core;
using Refii.Hero;
using Refii.Host;

namespace Refii.Titles.Fable2;

/// <summary>
/// Murgo's Mirror for both players, each frame (<see cref="Engine_CharacterMorphs"/>): each guest
/// player's look in the player store — this machine's or the other machine's, saved with that
/// player's hero — or the Mirror's preview over it (<see cref="Engine_MorphLookPreview"/>), is
/// published for the morph hook as weights and judged inputs when it changes. The Mirror's Apply
/// states its look into the store, so the Mirror, a mod's <c>set_appearance</c> and the other machine
/// all reach the hook one way.
/// </summary>
public partial class GameCharacterMorphs : Node
{
    public const string SlotKeyPrefix = "refii.character_morphs.slot";

    private static readonly Engine_MorphLookPreview[] Previews = { new(), new() };
    private static readonly Engine_MorphLookPreview[] DogPreviews = { new(), new() };
    private static readonly Dictionary<string, float>?[] DogPublished = new Dictionary<string, float>?[2];
    private static readonly bool[] DogPublishedOnce = new bool[2];
    private static readonly Dictionary<string, float>?[] DogStored = new Dictionary<string, float>?[2];
    private static int _dogPublished;
    private static readonly Dictionary<string, float>?[] Published = new Dictionary<string, float>?[2];
    private static readonly bool[] PublishedOnce = new bool[2];
    private static readonly float[] Tans = { 0.5f, 0.5f };
    private static int _published;
    private static int _morphRegistry = -1;
    private static int _morphsPublished;
    private static bool _previewMoved;

    // This compares every frame, on a standing world too (a save load, a mod's write or the other
    // machine can move the store), so its readers and dictionaries are kept.
    private static readonly Dictionary<string, float>?[] Stored = new Dictionary<string, float>?[2];
    private static readonly Dictionary<string, float>[] StoredKept = { new(), new() };
    private static readonly string[] SlotKeys = { SlotKeyPrefix + "1", SlotKeyPrefix + "2" };

    private static readonly System.Func<string, float?>[] StoreReaders =
    {
        key => HostBridge.GetPlayerValue(1, key),
        key => HostBridge.GetPlayerValue(2, key),
    };

    public static int PreviewGeneration { get; private set; }

    /// <summary>
    /// The guest player whose body is to be rebuilt with <see cref="PreviewGeneration"/>: the one whose
    /// published look last changed; 0 for none.
    /// </summary>
    public static int PreviewPlayer { get; private set; }

    /// <summary>The skin tan player <paramref name="player"/>'s look states for its composites; 0.5 the guest's own.</summary>
    public static float ManualTanOf(int player) => player is 1 or 2 ? Tans[player - 1] : 0.5f;

    /// <summary>The guest player this machine's pad slot <paramref name="slot"/> plays (1 pad 0's, 2 local co-op's player two), 0 for none.</summary>
    public static int PlayerOfSlot(int slot) =>
        HostBridge.TryGetModValue(
            slot is 1 or 2 ? SlotKeys[slot - 1] : SlotKeyPrefix + slot.ToString(System.Globalization.CultureInfo.InvariantCulture),
            out float player) &&
        player is 1 or 2 ? (int)player : 0;

    /// <summary>The pad slot that plays guest player <paramref name="player"/> on this machine, 0 when it is played elsewhere.</summary>
    public static int SlotOfPlayer(int player) =>
        player is not (1 or 2) ? 0 : PlayerOfSlot(1) == player ? 1 : PlayerOfSlot(2) == player ? 2 : 0;

    /// <summary>Player <paramref name="player"/>'s look in the store now; null while it holds none, the game's own look.</summary>
    public static Dictionary<string, float>? StoredLookOf(int player) =>
        player is 1 or 2 ? Engine_CharacterMorphs.StoredLook(StoreReaders[player - 1]) : null;

    public static Dictionary<string, float>? StoredDogLookOf(int player) =>
        player is 1 or 2 ? Engine_DogMorphs.StoredLook(StoreReaders[player - 1]) : null;

    public static void PreviewDog(int player, IReadOnlyDictionary<string, float>? look)
    {
        if (player is not (1 or 2)) return;
        DogPreviews[player - 1].Show(look);
        _previewMoved = true;
        Step();
    }

    public static void ApplyDog(int player, IReadOnlyDictionary<string, float> look)
    {
        if (player is not (1 or 2)) return;
        if (Engine_DogMorphs.States(StoredDogLookOf(player), look))
        {
            foreach (string command in Engine_DogMorphs.StateCommands(player, look)) HostBridge.PostModCommand(command);
            DogPreviews[player - 1].Applied(look, Now);
        }
        else DogPreviews[player - 1].Show(null);
        _previewMoved = true;
        Step();
    }

    /// <summary>The Mirror's preview of player <paramref name="player"/>'s look, drawn over the store's; null ends it.</summary>
    public static void Preview(int player, IReadOnlyDictionary<string, float>? look)
    {
        if (player is not (1 or 2)) return;
        Previews[player - 1].Show(look);
        _previewMoved = true;
        Step();
    }

    /// <summary>
    /// The Mirror's Apply: <paramref name="look"/> stated into player <paramref name="player"/>'s store
    /// when it changes what the store holds (<see cref="Engine_CharacterMorphs.States"/>), and drawn
    /// until the store holds it; otherwise the preview ends and nothing is written.
    /// </summary>
    public static void Apply(int player, IReadOnlyDictionary<string, float> look)
    {
        if (player is not (1 or 2)) return;
        if (Engine_CharacterMorphs.States(StoredLookOf(player), look))
        {
            HostBridge.PostModCommand(Engine_CharacterMorphs.StateCommand(player, look));
            Previews[player - 1].Applied(look, Now);
        }
        else Previews[player - 1].Show(null);
        _previewMoved = true;
        Step();
    }

    private static double Now => Time.GetTicksMsec() / 1000.0;

    public override void _Process(double delta) => Step();

    private static void Step()
    {
        bool morphRegistryMoved = _morphRegistry != Engine_ModMorphs.Generation;
        bool pending = Previews[0].Pending || Previews[1].Pending || DogPreviews[0].Pending || DogPreviews[1].Pending;
        if (!morphRegistryMoved && !_previewMoved && !pending && _hasStoreSnapshot && _lastStoreGen != 0u &&
            !Refii.Core.Engine_GuestFrame.Changed)
        {
            return;
        }

        uint storeGen = HostBridge.GetPlayerStoreGeneration();
        if (!morphRegistryMoved && !_previewMoved &&
            ShouldSkipMorphStep(_hasStoreSnapshot, storeGen, _lastStoreGen, pending))
        {
            return;
        }
        _previewMoved = false;

        // The mods' own morphs (Engine_ModMorphs), for the morph hook to answer: again after each mount.
        if (morphRegistryMoved)
        {
            var morphs = Engine_ModMorphs.All;
            _morphRegistry = Engine_ModMorphs.Generation;
            foreach (string problem in Engine_ModMorphs.Problems) GD.PushWarning("[mods] morphs " + problem);
            Engine_ModMorphs.Publish(morphs, HostBridge.SetModSetting, ++_morphsPublished);
        }

        Dictionary<string, float>?[] stored = Stored;
        if (!_hasStoreSnapshot || storeGen != _lastStoreGen || storeGen == 0u)
        {
            for (int player = 1; player <= 2; player++)
            {
                Dictionary<string, float> kept = StoredKept[player - 1];
                stored[player - 1] = Engine_CharacterMorphs.StoredLook(StoreReaders[player - 1], kept) ? kept : null;
                DogStored[player - 1] = Engine_DogMorphs.StoredLook(StoreReaders[player - 1]);
            }
        }
        _hasStoreSnapshot = true;
        _lastStoreGen = storeGen;

        double now = Now;
        for (int player = 1; player <= 2; player++)
        {
            var look = Previews[player - 1].Drawn(stored[player - 1], now);
            if (PublishedOnce[player - 1] && Engine_CharacterMorphs.SameLook(look, Published[player - 1])) continue;
            PublishedOnce[player - 1] = true;
            Published[player - 1] = look is null ? null : new Dictionary<string, float>(look);
            Tans[player - 1] = Engine_CharacterMorphs.LookTan(look);
            Engine_CharacterMorphs.Publish(look, HostBridge.SetModSetting, player, ++_published);
            PreviewPlayer = player;
            ++PreviewGeneration;
        }

        for (int player = 1; player <= 2; player++)
        {
            var look = DogPreviews[player - 1].Drawn(DogStored[player - 1], now);
            if (DogPublishedOnce[player - 1] && Engine_CharacterMorphs.SameLook(look, DogPublished[player - 1])) continue;
            DogPublishedOnce[player - 1] = true;
            DogPublished[player - 1] = look is null ? null : new Dictionary<string, float>(look);
            Engine_DogMorphs.Publish(look, HostBridge.SetModSetting, player, ++_dogPublished);
        }
    }

    /// <summary>
    /// Returns true when the player store is unchanged and no applied look waits for it, so steady
    /// frames can skip polling 20+ native store keys.
    /// </summary>
    internal static bool ShouldSkipMorphStep(bool hasSnapshot, uint storeGen, uint lastStoreGen, bool anyPending) =>
        hasSnapshot &&
        storeGen != 0u &&
        storeGen == lastStoreGen &&
        !anyPending;

    private static bool _hasStoreSnapshot;
    private static uint _lastStoreGen;
}
