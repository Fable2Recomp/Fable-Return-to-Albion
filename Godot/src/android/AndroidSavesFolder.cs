using Godot;
using System;
using System.IO;
using System.Linq;
using Refii.Core;

namespace Refii.AndroidRuntime;

/// <summary>
/// The Saves tab's "Open Saves Folder" on a phone: the save folder lives in the app's private
/// storage, which no file manager can see, so the APK shows it in Android's Files app instead
/// (RefiiSavesProvider.java). Players copy saves in and out there, as they would on a desktop.
/// </summary>
/// <remarks>
/// The Files app lists the save folder under the app's name, with the same folders inside it as
/// <see cref="Engine_AppRoot.SavesDirectory"/>: one per save profile, then one per game.
/// </remarks>
internal static class AndroidSavesFolder
{
	/// <summary>The path of <paramref name="folder"/> from <paramref name="savesRoot"/>, with "/" between names.</summary>
	/// <param name="savesRoot">The save folder the Files app shows.</param>
	/// <param name="folder">A folder at or inside it.</param>
	/// <returns>"" for the save folder itself, or null for a folder outside it.</returns>
	public static string? RelativeToSaves(string savesRoot, string folder)
	{
		string relative = Path.GetRelativePath(Path.GetFullPath(savesRoot), Path.GetFullPath(folder));
		if (relative == ".") return "";
		if (Path.IsPathRooted(relative) || relative.Split(Path.DirectorySeparatorChar).Contains("..")) return null;
		return relative.Replace(Path.DirectorySeparatorChar, '/');
	}

	/// <summary>Where the Files app shows <paramref name="folder"/>, for the Saves tab's "saves are in …" line.</summary>
	/// <param name="savesRoot">The save folder the Files app shows.</param>
	/// <param name="folder">A folder at or inside it.</param>
	/// <param name="appName">The name the Files app lists the save folder under: this app's name.</param>
	/// <returns>"the Files app, under App › Profile › Game", or the plain path for a folder outside the save folder.</returns>
	public static string Describe(string savesRoot, string folder, string appName)
	{
		if (RelativeToSaves(savesRoot, folder) is not { } relative) return folder;
		string place = relative.Length == 0 ? appName : appName + " › " + relative.Replace("/", " › ");
		return "the Files app, under " + place;
	}

	/// <summary>Where the Files app shows <paramref name="folder"/>, under this app's name.</summary>
	/// <param name="folder">A folder at or inside the save folder.</param>
	/// <returns>See <see cref="Describe(string, string, string)"/>.</returns>
	public static string Describe(string folder) =>
		Describe(Engine_AppRoot.SavesDirectory, folder, ProjectSettings.GetSetting("application/config/name").AsString());

	/// <summary>Opens <paramref name="folder"/> in Android's Files app.</summary>
	/// <param name="folder">A folder at or inside the save folder.</param>
	/// <returns>Null once the Files app is asked to open it, else why it could not be.</returns>
	public static string? Open(string folder)
	{
		if (RelativeToSaves(Engine_AppRoot.SavesDirectory, folder) is not { } relative)
			return "That folder is not in the save folder.";
		if (!Engine.HasSingleton("RefiiInstall"))
			return "This build can't open folders in the Files app.";
		string error = Engine.GetSingleton("RefiiInstall").Call("openSaves", relative).AsString();
		if (error.Length == 0) return null;
		GD.PushWarning("[saves] Files app not opened: " + error);
		return "Could not open the Files app: " + error;
	}
}
