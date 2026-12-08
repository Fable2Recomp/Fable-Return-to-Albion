using System;
using System.IO;
using System.Runtime.InteropServices;
using Godot;

namespace Refii.Core;

/// <summary>
/// The one directory every other path in the app is measured from.
/// </summary>
/// <remarks>
/// THERE USED TO BE THREE, and they only agreed in an exported build:
///
///   <c>GlobalizePath("res://")</c>   the project, or the executable's directory once exported
///   <c>AppContext.BaseDirectory</c>  the managed assemblies — under the editor that is
///                                    <c>.godot/mono/temp/bin/Debug</c>
///   <c>OS.GetExecutablePath()</c>    the host binary — under the editor that is wherever
///                                    the user keeps their Godot install
///
/// Each subsystem picked one, so the launcher wrote its config beside the assemblies while
/// the guest read it beside the Godot editor binary and the natives were staged beside the
/// project. Nothing was wrong in isolation and nothing lined up.
///
/// The rule now: the app root is where the SHIPPED layout lives, and the layout under it is
/// identical in a dev tree and an export, so a path that resolves in one resolves in the
/// other.
///
///   &lt;root&gt;/bin              native libraries, and bin/recompile
///   &lt;root&gt;/assets           each title's game, generated, unpacked; saves
///   &lt;root&gt;/&lt;key&gt;.toml       runtime config, one per title (refii.toml, refiii.toml)
///   &lt;root&gt;/logs             guest logs
///
/// Exported, that is the executable's own directory. In the editor the executable is
/// Godot's own binary, which is not our tree, so it is the per-architecture staging root
/// the native build already writes — the same shape, one level in.
///
/// TWO ROOTS WHERE THE PACKAGE IS SEALED. A macOS app bundle is read-only (and translocated
/// when quarantined), so there the shipped files — bin/, bin/recompile, bundled-mods/, the
/// bundled launcher data — are read from <see cref="ShippedRoot"/> (the bundle's
/// Contents/Resources), and everything written lives under <see cref="Path"/> (the user-data
/// directory, Engine_AppRoot.MacOS.cs). Everywhere else the two are the same directory.
/// </remarks>
public static partial class Engine_AppRoot
{
	/// <summary>Overrides the resolved root outright. For tests and odd deployments.</summary>
	public const string EnvironmentVariable = "REFII_APP_ROOT";

	private static readonly object Gate = new();
	private static string? _resolved;
	private static string? _shipped;

	/// <summary>Architecture folder for THIS process, matching REFII_GODOT_ARCH in CMake.</summary>
	public static string ArchFolder => RuntimeInformation.ProcessArchitecture switch
	{
		Architecture.Arm64 => "arm64",
		Architecture.X64 => "x86_64",
		var other => other.ToString().ToLowerInvariant(),
	};

	public static readonly bool IsTestHost =
		AppDomain.CurrentDomain.FriendlyName.Contains("testhost", StringComparison.OrdinalIgnoreCase) ||
		System.Environment.CommandLine.Contains("testhost", StringComparison.OrdinalIgnoreCase);

	/// <summary>
	/// True when executing inside ANY automated test runner: either headless .NET <c>testhost</c>
	/// or a GdUnit4 <c>[RequireGodotRuntime]</c> child <c>Godot</c> process. Unlike <see cref="IsTestHost"/>,
	/// this stays true inside Godot runtime tests so persistent disk caches never read or pollute the
	/// user's cache directory unless a test explicitly opts in.
	/// </summary>
	public static readonly bool IsAnyTestRunner = DetectTestRunner();

	private static bool DetectTestRunner()
	{
		if (IsTestHost ||
			System.Environment.CommandLine.Contains("gdunit", StringComparison.OrdinalIgnoreCase))
		{
			return true;
		}

		foreach (System.Reflection.Assembly assembly in AppDomain.CurrentDomain.GetAssemblies())
		{
			string? name = assembly.GetName().Name;
			if (string.Equals(name, "gdUnit4.api", StringComparison.OrdinalIgnoreCase) ||
				string.Equals(name, "Refii.Tests", StringComparison.OrdinalIgnoreCase))
			{
				return true;
			}
		}

		return false;
	}

	/// <summary>True when running from an exported template rather than the editor.</summary>
	public static bool IsExported
	{
		get
		{
			if (IsTestHost)
				return false;
			try { return OS.HasFeature("template"); } catch { return false; }
		}
	}

	public static string Path
	{
		get
		{
			lock (Gate)
			{
				return _resolved ??= Resolve();
			}
		}
	}

	/// <summary>
	/// Where the shipped, read-only files are: the bundle's Contents/Resources in an exported
	/// macOS app, <see cref="Path"/> everywhere else.
	/// </summary>
	public static string ShippedRoot
	{
		get
		{
			lock (Gate)
			{
				return _shipped ??= ResolveShipped();
			}
		}
	}

	/// <summary>
	/// True when the shipped files are not under <see cref="Path"/>: the package is sealed, and
	/// nothing may be created, moved or deleted under <see cref="ShippedRoot"/>.
	/// </summary>
	public static bool HasSeparateShippedRoot =>
		!string.Equals(ShippedRoot, Path, StringComparison.Ordinal);

	/// <summary>Forces re-resolution. Only useful after an override changes.</summary>
	public static void Invalidate()
	{
		lock (Gate)
		{
			_resolved = null;
			_shipped = null;
		}
	}

	public static string SafeGetProjectDir()
	{
		if (IsTestHost)
		{
			string dir = Directory.GetCurrentDirectory();
			while (!string.IsNullOrEmpty(dir))
			{
				if (File.Exists(System.IO.Path.Combine(dir, "project.godot")))
					return dir;
				if (Directory.Exists(System.IO.Path.Combine(dir, "Godot")) && File.Exists(System.IO.Path.Combine(dir, "Godot", "project.godot")))
					return System.IO.Path.Combine(dir, "Godot");
				string? parent = Directory.GetParent(dir)?.FullName;
				if (parent == null || parent == dir) break;
				dir = parent;
			}
			return Directory.GetCurrentDirectory();
		}

		try
		{
			return ProjectSettings.GlobalizePath("res://");
		}
		catch
		{
			return Directory.GetCurrentDirectory();
		}
	}

	private static string Resolve()
	{
		// System.Environment: Godot.Environment is the 3D world environment resource.
		string? explicitRoot = System.Environment.GetEnvironmentVariable(EnvironmentVariable);
		if (!string.IsNullOrEmpty(explicitRoot))
		{
			return Normalize(explicitRoot!);
		}

		// Android: the app-private user-data directory (Engine_AppRoot.Android.cs).
		if (!IsTestHost && Engine_Platform.IsAndroid)
		{
			return ResolveAndroid();
		}

		// macOS: the user-data directory, because the bundle is sealed (Engine_AppRoot.MacOS.cs).
		if (IsExported && OperatingSystem.IsMacOS())
		{
			return ResolveMacOS();
		}

		if (IsExported)
		{
			// The executable's directory. Deliberately NOT res://: with an embedded PCK
			// there is no on-disk res://, and this is also exactly what the guest runtime
			// resolves its own paths from, so the two cannot drift.
			string? executable = null;
			try { executable = System.IO.Path.GetDirectoryName(OS.GetExecutablePath()); } catch { }
			if (!string.IsNullOrEmpty(executable))
			{
				return Normalize(executable!);
			}
		}

		// Editor: the staging root the native build writes, which already has the shipped
		// shape. Per-architecture, because an x86_64 and an ARM64 build produce identically
		// named libraries and a shared directory can only ever hold one of them.
		string project = SafeGetProjectDir();
		return Normalize(System.IO.Path.Combine(project, "build", ArchFolder));
	}

	/// <summary>
	/// The explicit override when set, the bundle's resources in an exported macOS app, and
	/// otherwise <see cref="Path"/> itself.
	/// </summary>
	private static string ResolveShipped()
	{
		string? explicitRoot = System.Environment.GetEnvironmentVariable(EnvironmentVariable);
		if (!string.IsNullOrEmpty(explicitRoot))
		{
			return Normalize(explicitRoot!);
		}

		if (IsExported && OperatingSystem.IsMacOS())
		{
			return ResolveMacOSShipped();
		}

		return Path;
	}

	private static string Normalize(string path) =>
		System.IO.Path.GetFullPath(path).TrimEnd(System.IO.Path.DirectorySeparatorChar);

	/// <summary>
	/// The shipped native libraries, and the install-time build inputs under <c>recompile</c>.
	/// Read-only: under <see cref="ShippedRoot"/>.
	/// </summary>
	public static string BinDirectory => System.IO.Path.Combine(ShippedRoot, "bin");

	/// <summary>
	/// Where the game-code build writes each title's module and its records
	/// (<see cref="Engine_Title.ModuleDirectory"/>): <c>bin</c> under the writable
	/// <see cref="Path"/>. The same directory as <see cref="BinDirectory"/> unless the package is
	/// sealed.
	/// </summary>
	public static string ModuleBinDirectory => System.IO.Path.Combine(Path, "bin");

	/// <summary>Everything derived from the player's own game.</summary>
	public static string AssetsDirectory => System.IO.Path.Combine(Path, "assets");

	/// <summary>
	/// The ACTIVE title's runtime config (<see cref="Engine_Title.ConfigPath"/>), written by the
	/// launcher and read by that title's guest.
	/// </summary>
	public static string ConfigPath => Engine_Title.Active.ConfigPath;

	public static string LogsDirectory => System.IO.Path.Combine(Path, "logs");

	/// <summary>
	/// Mods that ship with the app, as source: <c>bundled-mods</c> beside the binary once exported,
	/// the repo's own <c>Fable2/mods-src</c> in a dev tree. See <see cref="Refii.Mods.ModBundled"/>.
	/// </summary>
	public static string BundledModsDirectory => BundledModsDirectoryFor(Engine_Title.Active);

	/// <summary>
	/// One title's shipped mods: <c>bundled-mods/&lt;Folder&gt;</c> exported, the repo's
	/// <c>&lt;Folder&gt;/mods-src</c> in a dev tree.
	/// </summary>
	public static string BundledModsDirectoryFor(Engine_Title title) => IsExported
		? System.IO.Path.Combine(ShippedRoot, "bundled-mods", title.Folder)
		: System.IO.Path.GetFullPath(System.IO.Path.Combine(SafeGetProjectDir(), "..", title.Folder, "mods-src"));

	/// <summary>
	/// Every title's player-owned state, one folder for the app: <c>assets/saves</c>
	/// (<see cref="Refii.Save.Engine_SaveLayout"/>).
	/// </summary>
	public static string SavesDirectory => Refii.Save.Engine_SaveLayout.Root(AssetsDirectory);

	private static string? _profileFor;
	private static string? _profile;

	/// <summary>
	/// The active save profile's folder, <c>assets/saves/&lt;profile&gt;</c>: the guest's user_data_root,
	/// holding the RexNet identity and one folder per game (<see cref="Engine_Title.SaveDirectory"/>).
	/// </summary>
	public static string SaveDirectory
	{
		get
		{
			string root = SavesDirectory;
			lock (Gate)
			{
				if (_profile is null || _profileFor != root)
				{
					_profile = Refii.Save.Engine_SaveProfiles.ActiveDirectory(root);
					_profileFor = root;
				}

				return _profile;
			}
		}
	}

	/// <summary>
	/// Derived data that can be thrown away and regenerated: <c>&lt;app&gt;/cache</c>.
	/// </summary>
	/// <remarks>
	/// ITS OWN CONTAINER AT THE INSTALL ROOT, and deliberately NOT under <see cref="SaveDirectory"/>.
	/// Cache is regenerable and save data is not, so the one directory a player may delete to
	/// reclaim disk must not contain the one directory they can never get back — and a cache
	/// sweep walking assets/save is a sweep pointed at their profile. It is also what
	/// refii_app.h already names as the native default (<c>appRoot / "cache"</c>); the guest only
	/// ends up under assets/save because the SDK derives cache_root from user_data_root before
	/// that default is consulted.
	///
	/// Everything regenerable lives here, one folder per title (<see cref="Engine_Title.CacheDirectory"/>)
	/// beside the guest's own shader storage — converted and upscaled textures alike — so clearing
	/// the app's derived data is one folder, inside the install, and saves are untouched.
	/// </remarks>
	public static string CacheDirectory => System.IO.Path.Combine(Path, "cache");

	/// <summary>
	/// Moves a pre-title install into its title folder (<see cref="Engine_TitleLayout"/>), every
	/// earlier save location into the one save folder (<see cref="Refii.Save.Engine_SaveMigration"/>),
	/// makes sure a save profile is active (<see cref="Refii.Save.Engine_SaveProfiles.Ensure"/>), then
	/// creates the directories the app expects to write into. Runs before any guest starts.
	/// </summary>
	/// <remarks>
	/// Never writes under a separate <see cref="ShippedRoot"/>: a sealed package's bin/ already
	/// exists, and creating anything in it would break its signature.
	/// </remarks>
	public static void EnsureLayout()
	{
		// FIRST: creating the active title's folders before the move would leave it nowhere to go.
		foreach (string line in Engine_TitleLayout.MigrateLegacyLayout())
		{
			GD.Print("[layout] " + line);
		}

		MigrateSaves();

		var directories = new System.Collections.Generic.List<string>
		{
			ModuleBinDirectory, AssetsDirectory, LogsDirectory, SaveDirectory, CacheDirectory,
			Engine_Title.Active.AssetsDirectory, Engine_Title.Active.ModuleDirectory,
			Engine_Title.Active.LogsDirectory,
		};
		if (!HasSeparateShippedRoot)
		{
			directories.Add(BinDirectory);
			directories.Add(Engine_Title.Active.BinDirectory);
		}

		foreach (string directory in directories)
		{
			try
			{
				Directory.CreateDirectory(directory);
			}
			catch (Exception)
			{
			}
		}
	}

	/// <summary>
	/// The one-time save migration and the profile check, logged as <c>[saves]</c>. The folders outside
	/// the install (an earlier build's <c>~/.local/share/refii</c>, Xenia's content) are copied from
	/// where they exist; a phone's private home has none of them.
	/// </summary>
	private static void MigrateSaves()
	{
		string root = SavesDirectory;
		try
		{
			string home = System.Environment.GetFolderPath(System.Environment.SpecialFolder.UserProfile);
			string? dataHome = System.Environment.GetEnvironmentVariable("XDG_DATA_HOME");
			string documents = System.Environment.GetFolderPath(System.Environment.SpecialFolder.MyDocuments);
			var sources = Refii.Save.Engine_SaveMigration.DefaultSources(AssetsDirectory, home, dataHome, documents);
			Refii.Save.Engine_SaveMigration.Report report = Refii.Save.Engine_SaveMigration.Run(root, sources, DateTime.Now);
			if (report.Ran)
			{
				GD.Print($"[saves] migrated into {report.ProfileDirectory}: {report.Summary} (see {System.IO.Path.Combine(root, Refii.Save.Engine_SaveLayout.MigrationLogName)})");
			}

			var lines = new System.Collections.Generic.List<string>();
			string profile = Refii.Save.Engine_SaveProfiles.Ensure(root, lines);
			foreach (string line in lines)
			{
				GD.Print("[saves] " + line);
			}

			lock (Gate)
			{
				_profile = profile;
				_profileFor = root;
			}

			GD.Print("[saves] profile " + profile);
		}
		catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
		{
			GD.PushError("[saves] the save folder could not be prepared: " + exception.Message);
		}
	}
}
