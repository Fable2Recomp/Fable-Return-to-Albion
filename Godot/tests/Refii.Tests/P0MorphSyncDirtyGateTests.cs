using System;
using System.Collections.Generic;
using GdUnit4;
using Refii.Hero;
using Refii.Titles.Fable2;
using static GdUnit4.Assertions;

namespace Refii.Tests;

/// <summary>
/// The morph step's dirty gate (<see cref="GameCharacterMorphs.ShouldSkipMorphStep"/>) and the look it
/// draws per player over the store (<see cref="Engine_MorphLookPreview"/>).
/// </summary>
[TestSuite]
public sealed class P0MorphSyncDirtyGateTests
{
    private static Dictionary<string, float> Look(float weight, bool automatic = false)
    {
        var values = new Dictionary<string, float> { [Engine_CharacterMorphs.StoreAutomaticKey] = automatic ? 1f : 0f };
        foreach (var slider in Engine_CharacterMorphs.Sliders)
        {
            values[Engine_CharacterMorphs.StoreKey(slider.Input)] = weight;
        }
        return values;
    }

    [TestCase]
    public void ShouldSkipMorphStep_ReturnsTrueOnlyWhenTheStoreIsUnchangedAndNothingIsPending()
    {
        AssertThat(GameCharacterMorphs.ShouldSkipMorphStep(hasSnapshot: true, storeGen: 42u, lastStoreGen: 42u, anyPending: false)).IsTrue();

        // Missing snapshot or unavailable native bridge (storeGen == 0) must never skip.
        AssertThat(GameCharacterMorphs.ShouldSkipMorphStep(false, 42u, 42u, false)).IsFalse();
        AssertThat(GameCharacterMorphs.ShouldSkipMorphStep(true, 0u, 0u, false)).IsFalse();

        // A moved store (a save load, a mod's write, the other machine) forces a step.
        AssertThat(GameCharacterMorphs.ShouldSkipMorphStep(true, 43u, 42u, false)).IsFalse();

        // An applied look waiting for the store must keep ticking even while the store stands.
        AssertThat(GameCharacterMorphs.ShouldSkipMorphStep(true, 42u, 42u, anyPending: true)).IsFalse();
    }

    [TestCase]
    public void ThePreviewIsDrawnOverTheStoreAndEndingItDrawsTheStoreAgain()
    {
        var preview = new Engine_MorphLookPreview();
        Dictionary<string, float> stored = Look(0.25f);
        AssertThat(Engine_CharacterMorphs.SameLook(preview.Drawn(stored, 0), stored)).IsTrue();
        AssertThat(preview.Drawn(null, 0)).IsNull();

        Dictionary<string, float> edited = Look(0.75f);
        preview.Show(edited);
        edited[Engine_CharacterMorphs.StoreKey(HeroMorphInput.Fat)] = 0.1f;
        AssertThat(Engine_CharacterMorphs.SameLook(preview.Drawn(stored, 1), Look(0.75f))).IsTrue();
        AssertThat(Engine_CharacterMorphs.SameLook(preview.Drawn(stored, 100), Look(0.75f))).IsTrue();
        AssertThat(preview.Pending).IsFalse();

        preview.Show(null);
        AssertThat(Engine_CharacterMorphs.SameLook(preview.Drawn(stored, 101), stored)).IsTrue();
    }

    [TestCase]
    public void AnAppliedLookIsDrawnUntilTheStoreHoldsIt()
    {
        var preview = new Engine_MorphLookPreview();
        Dictionary<string, float> before = Look(0.25f);
        Dictionary<string, float> applied = Look(0.75f);

        preview.Applied(applied, 10.0);
        AssertThat(preview.Pending).IsTrue();
        AssertThat(Engine_CharacterMorphs.SameLook(preview.Drawn(before, 10.5), applied)).IsTrue();
        AssertThat(preview.Pending).IsTrue();

        // The store confirms: the store's look from here on.
        AssertThat(Engine_CharacterMorphs.SameLook(preview.Drawn(applied, 10.6), applied)).IsTrue();
        AssertThat(preview.Pending).IsFalse();
        Dictionary<string, float> later = Look(0.5f);
        AssertThat(Engine_CharacterMorphs.SameLook(preview.Drawn(later, 10.7), later)).IsTrue();
    }

    [TestCase]
    public void AnAppliedLookTheStoreNeverTakesGivesWayAfterPendingSeconds()
    {
        var preview = new Engine_MorphLookPreview();
        Dictionary<string, float> before = Look(0.25f);
        preview.Applied(Look(0.75f), 10.0);
        AssertThat(preview.Pending).IsTrue();
        AssertThat(Engine_CharacterMorphs.SameLook(
            preview.Drawn(before, 10.0 + Engine_MorphLookPreview.PendingSeconds + 0.05), before)).IsTrue();
        AssertThat(preview.Pending).IsFalse();
    }

    [TestCase]
    public void ApplyWritesOnlyWhatChangesTheStoredLook()
    {
        // A store without a look (a new game, a save made without one) stays without one while automatic.
        AssertThat(Engine_CharacterMorphs.States(null, Look(0.5f, automatic: true))).IsFalse();
        AssertThat(Engine_CharacterMorphs.States(null, Look(0.5f))).IsTrue();
        // A stored look is restated only when the Mirror moved it, automatic included.
        AssertThat(Engine_CharacterMorphs.States(Look(0.25f), Look(0.25f))).IsFalse();
        AssertThat(Engine_CharacterMorphs.States(Look(0.25f), Look(0.3f))).IsTrue();
        AssertThat(Engine_CharacterMorphs.States(Look(0.25f), Look(0.25f, automatic: true))).IsTrue();
    }

    [TestCase]
    public void TheMirrorOpenedOnAStoredLookStatesItExactlyUntilARowMoves()
    {
        // 0.37 sits between two slider steps: unchanged rows give the stored value back, not the step.
        Dictionary<string, float> stored = Look(0.37f);
        stored[Engine_CharacterMorphs.StoreKey(HeroMorphInput.Age)] = 41;
        stored[Engine_CharacterMorphs.StoreKey(HeroMorphInput.Height)] = 0;
        var mirror = new Engine_MorphMirrorSettings(stored);
        AssertThat(mirror.Automatic).IsFalse();
        AssertThat(Engine_CharacterMorphs.SameLook(mirror.Look(), stored)).IsTrue();
        AssertThat(Engine_CharacterMorphs.States(stored, mirror.Look())).IsFalse();

        AssertThat(mirror.Adjust(1, 1)).IsTrue();
        AssertThat(Engine_CharacterMorphs.States(stored, mirror.Look())).IsTrue();
        AssertThat(mirror.Adjust(1, -1)).IsTrue();
        AssertThat(Engine_CharacterMorphs.SameLook(mirror.Look(), stored)).IsTrue();

        // Opened on no look: the game's own, and Apply unchanged writes nothing.
        var none = new Engine_MorphMirrorSettings(null);
        AssertThat(none.Automatic).IsTrue();
        AssertThat(Engine_CharacterMorphs.Automatic(none.Look())).IsTrue();
        AssertThat(Engine_CharacterMorphs.States(null, none.Look())).IsFalse();
        AssertThat(none.Adjust(0, -1)).IsTrue();
        AssertThat(Engine_CharacterMorphs.States(null, none.Look())).IsTrue();
        AssertThat(none.Adjust(0, 1)).IsTrue();
        AssertThat(Engine_CharacterMorphs.States(null, none.Look())).IsFalse();
    }
}
