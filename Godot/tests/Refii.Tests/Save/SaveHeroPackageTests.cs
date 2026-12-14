namespace Refii.Tests.Save;

using System;
using System.IO;
using System.Text;
using GdUnit4;
using static GdUnit4.Assertions;
using Refii.Mods;
using Refii.Save;
using Refii.Titles.Fable2;

/// <summary>
/// The hero read off a save's own files in the guest's load order: the main save's hero components
/// first, then the hero package over them — a field the package carries wins, a field it does not
/// carry and a save with no package are the main save's. Synthetic files only, no Godot type.
/// </summary>
[TestSuite]
public class SaveHeroPackageTests
{
	private static SaveNode Component(string name)
	{
		var ec = new SaveNode("EC");
		ec.Attributes.Add(("Hash", ModSaveFilter.Fnv1(name)));
		return ec;
	}

	/// <summary>A main save whose hero holds renown 1504, morality 10, purity 20, ability 3 at level 1,
	/// general experience 100 of 500 earned, and 750 gold.</summary>
	private static SaveStream MainSave()
	{
		var header = new SaveNode("Header");
		header.Field("VersionNumber", 29u);
		var manager = new SaveNode("EntityManager");
		var entities = new SaveNode("Entities");
		manager.Children.Add(entities);

		var hero = new SaveNode("Entity");
		var uid = new SaveNode("UniqueID");
		uid.Field("UIDGameID", 1u);
		uid.Field("UIDEditorID", 0u);
		hero.Children.Add(uid);
		var components = new SaveNode("EntityComponents");
		hero.Children.Add(components);

		SaveNode purse = Component("MoneyComponent");
		purse.Field("MoneyAmount", 750);
		components.Children.Add(purse);

		SaveNode stats = Component("StatsComponent");
		stats.Field("Morality", 10f);
		stats.Field("Purity", 20f);
		stats.Field("Renown", 1504);
		var ability = new SaveNode("HeroAbility");
		ability.Field("Index", 3);
		ability.Field("Level", 1);
		stats.Children.Add(ability);
		components.Children.Add(stats);

		SaveNode experience = Component("ExperienceComponent");
		experience.Field("GeneralExp", 100f);
		experience.Field("TotalGeneralExpEarned", 500f);
		components.Children.Add(experience);

		entities.Children.Add(hero);
		var stream = new SaveStream();
		stream.Documents.Add(header);
		stream.Documents.Add(manager);
		return stream;
	}

	/// <summary>`herosave.bin`: a u32 BE length, then the XML the guest writes.</summary>
	private static void WriteHeroSave(string directory, string body)
	{
		byte[] xml = Encoding.UTF8.GetBytes("<?xml version=\"1.0\"?>\n<HeroSave>\n" + body + "</HeroSave>\n");
		byte[] file = new byte[4 + xml.Length];
		file[0] = (byte)(xml.Length >> 24);
		file[1] = (byte)(xml.Length >> 16);
		file[2] = (byte)(xml.Length >> 8);
		file[3] = (byte)xml.Length;
		xml.CopyTo(file, 4);
		File.WriteAllBytes(Path.Combine(directory, "herosave.bin"), file);
	}

	private static Engine_SaveHero.Hero ReadSave(string? heroSaveBody)
	{
		string directory = Path.Combine(TestTemp.Root, "refii-herosave-" + Guid.NewGuid().ToString("N"));
		Directory.CreateDirectory(directory);
		try
		{
			MainSave().WriteFixtureFile(Path.Combine(directory, "mainsave.bin"));
			if (heroSaveBody is not null)
			{
				WriteHeroSave(directory, heroSaveBody);
			}

			Engine_SaveHero.Hero? hero = Engine_SaveHero.Read(directory);
			AssertThat(hero).IsNotNull();
			return hero!;
		}
		finally
		{
			Directory.Delete(directory, true);
		}
	}

	private static string Every(int renown, string ability3, string general)
	{
		var body = new StringBuilder();
		body.Append("\t<Money type=\"int\">9000</Money>\n");
		body.Append("\t<Gender type=\"int\">1</Gender>\n");
		body.Append("\t<Morality type=\"float\">180.000000 43340000</Morality>\n");
		body.Append("\t<Purity type=\"float\">-40.000000 C2200000</Purity>\n");
		body.Append($"\t<Renown type=\"int\">{renown}</Renown>\n");
		for (int i = 0; i < 15; ++i)
		{
			body.Append($"\t<HeroAbility{i} type=\"int\">{(i == 3 ? ability3 : "2")}</HeroAbility{i}>\n");
		}

		for (int i = 0; i < 4; ++i)
		{
			body.Append($"\t<Experience{i} type=\"float\">{(i == 0 ? general : "7.000000 40E00000")}</Experience{i}>\n");
			body.Append($"\t<TotalExperience{i} type=\"float\">{(i == 0 ? "3698.000000 45672000" : "8.000000 41000000")}</TotalExperience{i}>\n");
		}

		return body.ToString();
	}

	[TestCase]
	public void ThePackageWinsOverTheMainSave()
	{
		Engine_SaveHero.Hero hero = ReadSave(Every(1542, "3", "674.000000 44288000"));
		AssertThat(hero.Renown).IsEqual(1542);
		AssertThat(hero.Morality).IsEqual(180f);
		AssertThat(hero.Purity).IsEqual(-40f);
		AssertThat(hero.AbilityLevels[3]).IsEqual(3);
		AssertThat(hero.AbilityLevels[0]).IsEqual(2);
		AssertThat(hero.Experience[0]).IsEqual(674f);
		AssertThat(hero.TotalExperience[0]).IsEqual(3698f);
		AssertThat(hero.Experience[2]).IsEqual(7f);
		AssertThat(hero.Money).IsEqual(9000);
		AssertThat(hero.Female).IsTrue();
	}

	[TestCase]
	public void NoPackageIsTheMainSave()
	{
		Engine_SaveHero.Hero hero = ReadSave(null);
		AssertThat(hero.Renown).IsEqual(1504);
		AssertThat(hero.Morality).IsEqual(10f);
		AssertThat(hero.Purity).IsEqual(20f);
		AssertThat(hero.AbilityLevels[3]).IsEqual(1);
		AssertThat(hero.Experience[0]).IsEqual(100f);
		AssertThat(hero.TotalExperience[0]).IsEqual(500f);
		AssertThat(hero.Money).IsEqual(750);
		AssertThat(hero.Female).IsFalse();
	}

	[TestCase]
	public void AFieldThePackageLacksIsTheMainSaves()
	{
		Engine_SaveHero.Hero hero = ReadSave("\t<Renown type=\"int\">1542</Renown>\n\t<Gender type=\"int\">2</Gender>\n");
		AssertThat(hero.Renown).IsEqual(1542);
		AssertThat(hero.Morality).IsEqual(10f);
		AssertThat(hero.Purity).IsEqual(20f);
		AssertThat(hero.AbilityLevels[3]).IsEqual(1);
		AssertThat(hero.Experience[0]).IsEqual(100f);
		AssertThat(hero.TotalExperience[0]).IsEqual(500f);
		AssertThat(hero.Money).IsEqual(750);
		AssertThat(hero.Female).IsFalse();
	}
}
