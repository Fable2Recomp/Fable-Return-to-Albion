using System;
using System.Collections.Generic;
using GdUnit4;
using Refii.Hero;
using Refii.Titles.Fable2;
using static GdUnit4.Assertions;

namespace Refii.Tests;

/// <summary>
/// Headless feature and unit tests for Stage P0 morph synchronization dirty gating
/// (<see cref="Engine_MorphLookSync.HasPendingPush"/> and <see cref="GameCharacterMorphs.ShouldSkipMorphStep"/>).
/// </summary>
[TestSuite]
public sealed class P0MorphSyncDirtyGateTests
{
    private static Dictionary<string, float> Look(float weight)
    {
        var values = new Dictionary<string, float> { [Engine_CharacterMorphs.StoreAutomaticKey] = 0f };
        foreach (var slider in Engine_CharacterMorphs.Sliders)
        {
            values[Engine_CharacterMorphs.StoreKey(slider.Input)] = weight;
        }
        return values;
    }

    [TestCase]
    public void ShouldSkipMorphStep_ReturnsTrueOnlyWhenAllInputsAreUnchangedAndNoPushPending()
    {
        AssertThat(GameCharacterMorphs.ShouldSkipMorphStep(
            hasSnapshot: true,
            storeGen: 42u, lastStoreGen: 42u,
            switchGen: 7, lastSwitchGen: 7,
            previewGen: 3, lastPreviewGen: 3,
            player1: 1, lastPlayer1: 1,
            player2: 0, lastPlayer2: 0,
            anyPendingPush: false)).IsTrue();

        // Missing snapshot or unavailable native bridge (storeGen == 0) must never skip.
        AssertThat(GameCharacterMorphs.ShouldSkipMorphStep(
            false, 42u, 42u, 7, 7, 3, 3, 1, 1, 0, 0, false)).IsFalse();
        AssertThat(GameCharacterMorphs.ShouldSkipMorphStep(
            true, 0u, 0u, 7, 7, 3, 3, 1, 1, 0, 0, false)).IsFalse();

        // Any generation or slot player change forces a step.
        AssertThat(GameCharacterMorphs.ShouldSkipMorphStep(
            true, 43u, 42u, 7, 7, 3, 3, 1, 1, 0, 0, false)).IsFalse();
        AssertThat(GameCharacterMorphs.ShouldSkipMorphStep(
            true, 42u, 42u, 8, 7, 3, 3, 1, 1, 0, 0, false)).IsFalse();
        AssertThat(GameCharacterMorphs.ShouldSkipMorphStep(
            true, 42u, 42u, 7, 7, 4, 3, 1, 1, 0, 0, false)).IsFalse();
        AssertThat(GameCharacterMorphs.ShouldSkipMorphStep(
            true, 42u, 42u, 7, 7, 3, 3, 2, 1, 0, 0, false)).IsFalse();
        AssertThat(GameCharacterMorphs.ShouldSkipMorphStep(
            true, 42u, 42u, 7, 7, 3, 3, 1, 1, 2, 0, false)).IsFalse();

        // Pending Push awaiting timeout/confirmation must force ticking even if storeGen is static.
        AssertThat(GameCharacterMorphs.ShouldSkipMorphStep(
            true, 42u, 42u, 7, 7, 3, 3, 1, 1, 0, 0, anyPendingPush: true)).IsFalse();
    }

    [TestCase]
    public void MorphLookSync_KeepsPendingPushUntilConfirmedOrTimedOut()
    {
        var sync = new Engine_MorphLookSync();
        Dictionary<string, float> initialStore = Look(0.25f);
        Dictionary<string, float> editedLocal = Look(0.75f);

        // Initial bind adopts store.
        Engine_MorphLookSync.Step first = sync.Next(1, initialStore, initialStore, now: 10.0, out _);
        AssertThat(first).IsEqual(Engine_MorphLookSync.Step.None);
        AssertThat(sync.HasPendingPush).IsFalse();

        // User edits slider -> Push sets HasPendingPush = true.
        Engine_MorphLookSync.Step push = sync.Next(1, editedLocal, initialStore, now: 10.1, out _);
        AssertThat(push).IsEqual(Engine_MorphLookSync.Step.Push);
        AssertThat(sync.HasPendingPush).IsTrue();

        // Store stays stale because guest rejected push: must remain pending and prevent skipping Step().
        AssertThat(GameCharacterMorphs.ShouldSkipMorphStep(
            true, 5u, 5u, 1, 1, 1, 1, 1, 1, 0, 0, sync.HasPendingPush)).IsFalse();

        Engine_MorphLookSync.Step wait = sync.Next(1, editedLocal, initialStore, now: 10.5, out _);
        AssertThat(wait).IsEqual(Engine_MorphLookSync.Step.None);
        AssertThat(sync.HasPendingPush).IsTrue();

        // Past PendingSeconds: sync reverts slot back to initialStore and clears pending push.
        Engine_MorphLookSync.Step revert = sync.Next(
            1, editedLocal, initialStore, now: 10.1 + Engine_MorphLookSync.PendingSeconds + 0.05, out _);
        AssertThat(revert).IsEqual(Engine_MorphLookSync.Step.Persist);
        AssertThat(sync.HasPendingPush).IsFalse();
    }

    [TestCase]
    public void MorphLookSync_ClearsPendingPushWhenStoreConfirms()
    {
        var sync = new Engine_MorphLookSync();
        Dictionary<string, float> initialStore = Look(0.25f);
        Dictionary<string, float> editedLocal = Look(0.75f);

        sync.Next(1, initialStore, initialStore, now: 1.0, out _);
        AssertThat(sync.Next(1, editedLocal, initialStore, now: 1.1, out _)).IsEqual(Engine_MorphLookSync.Step.Push);
        AssertThat(sync.HasPendingPush).IsTrue();

        // Guest applies pushed values and store now matches.
        AssertThat(sync.Next(1, editedLocal, editedLocal, now: 1.2, out _)).IsEqual(Engine_MorphLookSync.Step.None);
        AssertThat(sync.HasPendingPush).IsFalse();
    }
}
