using System;
using Godot;

namespace Refii.Core;

/// <summary>
/// The exported macOS app's two roots.
/// </summary>
/// <remarks>
/// An app bundle is read-only, and a quarantined one is translocated to a random read-only
/// mount on every launch, so nothing can be written beside the executable. The writable root is
/// the user-data directory (project.godot's custom user dir:
/// <c>~/Library/Application Support/Fable Return to Albion</c>); the shipped files are read
/// from the bundle's <c>Contents/Resources</c>, beside <c>Contents/MacOS</c> that holds the
/// executable.
/// </remarks>
public static partial class Engine_AppRoot
{
	private static string ResolveMacOS()
	{
		string root = MacOSUserRoot(OS.GetUserDataDir());
		GD.Print($"[macos-path] app_root={root}");
		return root;
	}

	private static string ResolveMacOSShipped()
	{
		string shipped = MacOSBundleResources(OS.GetExecutablePath());
		GD.Print($"[macos-path] shipped_root={shipped}");
		return shipped;
	}

	/// <summary>Validates the user-data directory the engine names as the writable root.</summary>
	/// <param name="userDataDirectory">The path OS.GetUserDataDir returned.</param>
	/// <returns>The normalized root for assets, saves, caches, logs, config and the built module.</returns>
	/// <exception cref="ArgumentException">The engine returned no user-data directory.</exception>
	internal static string MacOSUserRoot(string userDataDirectory)
	{
		if (string.IsNullOrWhiteSpace(userDataDirectory))
			throw new ArgumentException("macOS user data directory is unavailable.", nameof(userDataDirectory));
		return Normalize(userDataDirectory);
	}

	/// <summary>The bundle's <c>Contents/Resources</c>, from the executable in <c>Contents/MacOS</c>.</summary>
	/// <param name="executablePath">The path OS.GetExecutablePath returned.</param>
	/// <returns>The normalized shipped root holding bin/, bundled-mods/ and the bundled launcher data.</returns>
	/// <exception cref="ArgumentException">The path has no directory.</exception>
	internal static string MacOSBundleResources(string executablePath)
	{
		string? contentsMacOS = System.IO.Path.GetDirectoryName(executablePath);
		if (string.IsNullOrEmpty(contentsMacOS))
			throw new ArgumentException("The executable path has no directory.", nameof(executablePath));
		return Normalize(System.IO.Path.Combine(contentsMacOS, "..", "Resources"));
	}
}
