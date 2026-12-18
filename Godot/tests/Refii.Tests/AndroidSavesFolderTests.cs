namespace Refii.Tests;

using System.IO;
using GdUnit4;
using static GdUnit4.Assertions;
using Refii.AndroidRuntime;

/// <summary>The phone's "Open Saves Folder": which folders the Files app can open, and how the Saves tab names them.</summary>
[TestSuite]
public class AndroidSavesFolderTests
{
	private static readonly string Saves = Path.Combine(Path.GetTempPath(), "refii-phone", "runtime", "assets", "saves");

	/// <summary>A folder in the save folder becomes its path from there, the document id the Files app opens.</summary>
	[TestCase]
	public void FoldersInTheSaveFolderOpenByTheirPathFromIt()
	{
		AssertThat(AndroidSavesFolder.RelativeToSaves(Saves, Saves)).IsEqual("");
		AssertThat(AndroidSavesFolder.RelativeToSaves(Saves, Saves + Path.DirectorySeparatorChar)).IsEqual("");
		AssertThat(AndroidSavesFolder.RelativeToSaves(Saves, Path.Combine(Saves, "Crimson Penguin", "Fable 2")))
			.IsEqual("Crimson Penguin/Fable 2");
	}

	/// <summary>Nothing outside the save folder is offered, even a folder whose name starts the same way.</summary>
	[TestCase]
	public void FoldersOutsideTheSaveFolderAreRefused()
	{
		string parent = Path.GetDirectoryName(Saves)!;
		AssertThat(AndroidSavesFolder.RelativeToSaves(Saves, parent)).IsNull();
		AssertThat(AndroidSavesFolder.RelativeToSaves(Saves, Saves + "-old")).IsNull();
		AssertThat(AndroidSavesFolder.RelativeToSaves(Saves, Path.Combine(Saves, "..", "mods"))).IsNull();
		AssertThat(AndroidSavesFolder.RelativeToSaves(Saves, Path.Combine(Saves, "..foo"))).IsEqual("..foo");
	}

	/// <summary>The Saves tab says where the Files app lists the folder, not the private path nobody can browse to.</summary>
	[TestCase]
	public void TheSavesTabNamesTheFolderAsTheFilesAppShowsIt()
	{
		const string app = "Fable: Return to Albion";
		AssertThat(AndroidSavesFolder.Describe(Saves, Path.Combine(Saves, "Crimson Penguin", "Fable 2"), app))
			.IsEqual("the Files app, under Fable: Return to Albion › Crimson Penguin › Fable 2");
		AssertThat(AndroidSavesFolder.Describe(Saves, Saves, app)).IsEqual("the Files app, under Fable: Return to Albion");
		string elsewhere = Path.Combine(Path.GetTempPath(), "elsewhere");
		AssertThat(AndroidSavesFolder.Describe(Saves, elsewhere, app)).IsEqual(elsewhere);
	}

	/// <summary>The Files app's provider shows the same folder the game saves to.</summary>
	[TestCase]
	public void TheFilesAppShowsTheFolderTheGameSavesTo()
	{
		string user = Path.Combine(Path.GetTempPath(), "refii-phone");
		AssertThat(Refii.Save.Engine_SaveLayout.Root(Path.Combine(user, "runtime", "assets"))).IsEqual(Saves);
		string? root = RepoRoot();
		if (root is null) return;
		string provider = File.ReadAllText(Path.Combine(root, "Godot", "src", "android", "installer", "RefiiSavesProvider.java"));
		AssertThat(provider).Contains("new File(context.getFilesDir(), \"runtime/assets/saves\")");
	}

	private static string? RepoRoot()
	{
		for (string? at = System.AppContext.BaseDirectory; at is not null; at = Path.GetDirectoryName(at))
			if (File.Exists(Path.Combine(at, "Godot", "project.godot"))) return at;
		return null;
	}
}
