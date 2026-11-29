using System.Collections.Generic;
using GdUnit4;
using Refii.Save;
using Refii.Titles.Fable2;
using static GdUnit4.Assertions;

namespace Refii.Tests;

/// <summary>
/// A saved hero's starting weapons: the weapon set's carry slots (what a solo load puts in its hands) over its
/// Last*WeaponID bookkeeping, never a record the hero does not own; a kept pick wins. Synthetic fixtures only.
/// </summary>
[TestSuite]
public sealed class CoopStartingWeaponsTests
{
    private const uint Longsword = 0x11111111u;   // owned, melee
    private const uint Flintlock = 0x22222222u;   // owned, ranged
    private const uint HenchSword = 0x1A01F786u;  // named by Last*WeaponID, not owned
    private const uint HenchGun = 0x3A153787u;

    private static int Class(uint record) => record switch
    {
        Longsword or HenchSword or 0x33333333u => 1,
        Flintlock or HenchGun => 2,
        _ => 0,
    };

    private static SaveNode Uid(string name, uint game, uint editor)
    {
        var node = new SaveNode(name);
        node.Children.Add(new SaveNode("UIDGameID") { Text = game });
        node.Children.Add(new SaveNode("UIDEditorID") { Text = editor });
        return node;
    }

    private static SaveNode Entity(uint game, uint record)
    {
        var entity = new SaveNode("Entity");
        entity.Children.Add(Uid("UniqueID", game, 0u));
        entity.Children.Add(new SaveNode("RecordID") { Text = record });
        return entity;
    }

    private static SaveNode Slot(string slot, uint game)
    {
        var entry = new SaveNode("CarrySlotToWeapon");
        entry.Children.Add(new SaveNode("CarrySlot") { Text = slot });
        entry.Children.Add(Uid("WeaponUID", game, 0u));
        return entry;
    }

    private static Engine_SaveHero.Hero Hero()
    {
        var entities = new SaveNode("Entities");
        entities.Children.Add(Entity(1u, 0x99999999u));   // the hero itself
        entities.Children.Add(Entity(0x700u, Longsword));
        entities.Children.Add(Entity(0x701u, Flintlock));
        var weapons = new SaveNode("EC");
        weapons.Children.Add(new SaveNode("LastMeleeWeaponID") { Text = HenchSword });
        weapons.Children.Add(new SaveNode("LastRangedWeaponID") { Text = HenchGun });
        weapons.Children.Add(Slot("Character.Carry.SheathWeaponBack", 0x700u));
        weapons.Children.Add(Slot("Character.Carry.SheathWeaponFront", 0x701u));
        weapons.Children.Add(Slot("Character.Carry.Hand.Left", 0x7FFu));   // a UID no entity carries
        var hero = new Engine_SaveHero.Hero
        {
            Melee = HenchSword,
            Ranged = HenchGun,
            Carried = Engine_SaveHero.CarriedWeapons(weapons, entities),
        };
        hero.Inventory.Add((Longsword, 1));
        hero.Inventory.Add((Flintlock, 1));
        hero.Inventory.Add((0x33333333u, 1));
        return hero;
    }

    [TestCase]
    public void CarriedWeaponsResolveByTheWeaponUid()
    {
        List<(string Slot, uint Record)> carried = Hero().Carried;
        AssertThat(carried.Count).IsEqual(3);
        AssertThat(carried[0].Record).IsEqual(Longsword);
        AssertThat(carried[1].Record).IsEqual(Flintlock);
        AssertThat(carried[2].Record).IsEqual(0u);
    }

    [TestCase]
    public void TheHandsWinOverTheBookkeepingAndUnownedIsNeverArmed()
    {
        (uint melee, uint ranged) = CoopHeroKit.StartingWeapons(Hero(), 0u, 0u, Class);
        AssertThat(melee).IsEqual(Longsword);
        AssertThat(ranged).IsEqual(Flintlock);

        Engine_SaveHero.Hero bare = Hero();
        bare.Carried.Clear();
        (uint m2, uint r2) = CoopHeroKit.StartingWeapons(bare, 0u, 0u, Class);
        AssertThat(m2).IsEqual(0u);   // Last*WeaponID names a record the hero does not own
        AssertThat(r2).IsEqual(0u);
    }

    [TestCase]
    public void AKeptPickStillWins()
    {
        (uint melee, uint ranged) = CoopHeroKit.StartingWeapons(Hero(), 0x33333333u, 0u, Class);
        AssertThat(melee).IsEqual(0x33333333u);
        AssertThat(ranged).IsEqual(Flintlock);

        (uint unowned, uint _) = CoopHeroKit.StartingWeapons(Hero(), 0x44444444u, 0u, Class);
        AssertThat(unowned).IsEqual(Longsword);   // a kept record the hero no longer owns is passed over
    }
}
