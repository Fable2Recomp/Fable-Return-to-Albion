using System;
using System.Collections.Generic;
using Godot;
using Refii.Bnk;
using Refii.Textures;

using Refii.Core;

using Refii.Text;

namespace Refii.Ui;

/// <summary>
/// Serves UI textures by engine path, through the one loader everything else uses.
///
/// It owns no reading and no decoding: it points
/// <see cref="Engine_BnkTextureLoader"/> at the banks it was given and then asks for
/// <c>game://…</c>, which is exactly what the editor's asset browser and the running game
/// do. Godot's own resource cache shares a texture that is alive; this class keeps it alive.
///
/// That matters beyond tidiness. This class used to read the bank and call the decoder
/// itself, so a UI texture reached the screen by a different route than the same file
/// opened in the editor — two paths to keep in agreement, and a place for them to drift.
/// The decode was already shared; this makes the routing shared too.
///
/// A <c>.tex</c> arrives as ONE byte range: the bank filesystem stitches the header and
/// payload entries the format splits across two banks, so nothing here pairs them.
/// </summary>
public sealed class Engine_UiTextureCache
{
	private readonly Dictionary<string, string> _failures = new(StringComparer.OrdinalIgnoreCase);
	private readonly Dictionary<string, Texture2D?> _resolved = new(StringComparer.OrdinalIgnoreCase);
	private readonly HashSet<string> _askedSinceRelease = new(StringComparer.OrdinalIgnoreCase);
	private int _mountGeneration = -1;

	/// <summary>
	/// The <c>art/gui</c> folders holding full-size pictures shown one at a time: one map page, one
	/// loading screen (or never, for the prototypes). Together they are about 1.8 GB decoded.
	/// </summary>
	private static readonly string[] ShownAloneFolders =
	{
		"art/gui/loadingscreens/",
		"art/gui/minimaps/",
		"art/gui/prototypetextures/",
		"art/gui/questscreenshots/",
		"art/gui/worldmap/",
	};

	/// <summary>Whether a texture is a full-size picture shown one at a time, by either path spelling. Pure.</summary>
	public static bool IsShownAlone(string path)
	{
		string virtualPath = path.Replace('\\', '/');
		foreach (string folder in ShownAloneFolders)
		{
			if (virtualPath.StartsWith(folder, StringComparison.OrdinalIgnoreCase))
			{
				return true;
			}
		}

		return false;
	}

	/// <summary>
	/// Lets go of the full-size pictures nothing has asked for since the last call. The original
	/// destroys a page's art when the next page opens (`lhGuiScreenSet_EnsureLoaded`) and all of it
	/// on leaving the menu; here the area change is the moment, and one that is still up, or was
	/// just stood for the load, is kept. A picture some view still holds lives on in that view.
	/// </summary>
	public void ReleaseShownAlone()
	{
		foreach (string path in Unasked(_resolved.Keys, _askedSinceRelease))
		{
			_resolved.Remove(path);
		}

		_askedSinceRelease.Clear();
	}

	/// <summary>The full-size pictures among <paramref name="held"/> that are not in <paramref name="asked"/>. Pure.</summary>
	internal static List<string> Unasked(IEnumerable<string> held, IReadOnlySet<string> asked)
	{
		var unasked = new List<string>();
		foreach (string path in held)
		{
			if (IsShownAlone(path) && !asked.Contains(path))
			{
				unasked.Add(path);
			}
		}

		return unasked;
	}

	/// <summary>Paths that could not be loaded, and why.</summary>
	public IReadOnlyDictionary<string, string> Failures => _failures;

	/// <summary>How many distinct textures resolved.</summary>
	public int Loaded { get; private set; }

	/// <summary>
	/// Points the shared loader at these banks.
	///
	/// The resolver is process-wide because the loader is registered with Godot's
	/// ResourceLoader, which is process-wide. Callers that mount their own banks — the
	/// screen viewer, the scene exporter — set it here; the running game sets the same
	/// thing from Engine_GameAssets over the same mount.
	/// </summary>
	private BnkFileSystem _banks;

	public Engine_UiTextureCache(BnkFileSystem banks)
	{
		_banks = banks;
		Engine_BnkTextureLoader.EnsureRegistered();
		Repoint(banks);
	}

	/// <summary>Serves from another mount from here on, as when the game's has been built again.</summary>
	public void Repoint(BnkFileSystem banks)
	{
		_banks = banks;
		Engine_BnkTextureLoader.SetFallbackResolver(
			path => banks.TryGetFile(path, out BnkFile file) ? file.ReadAllBytes() : null);
	}

	/// <summary>
	/// Pre-warms one UI texture when not already resolved, returning true if a decode/GPU upload ran
	/// or false if it was already cached/empty/unavailable.
	/// </summary>
	public bool TryWarmOne(string relativePath)
	{
		if (relativePath.Length == 0 || Engine_RdHealth.IsDeviceLost)
		{
			return false;
		}

		int currentMountGen = Refii.Assets.Engine_GameAssets.Instance is { IsMounted: true } mounted
			? mounted.MountGeneration
			: 0;
		if (currentMountGen == _mountGeneration)
		{
			string virtualPath = relativePath.Replace('\\', '/');
			if (_resolved.TryGetValue(virtualPath, out Texture2D? cached) &&
				(cached is null || GodotObject.IsInstanceValid(cached)))
			{
				return false;
			}
		}

		_ = Load(relativePath);
		return true;
	}

	/// <summary>Non-blocking check for whether <paramref name="relativePath"/> is already resolved in memory.</summary>
	public bool IsCached(string relativePath)
	{
		if (relativePath.Length == 0)
		{
			return false;
		}

		int currentMountGen = Refii.Assets.Engine_GameAssets.Instance is { IsMounted: true } mounted
			? mounted.MountGeneration
			: 0;
		if (currentMountGen != _mountGeneration)
		{
			return false;
		}

		string virtualPath = relativePath.Replace('\\', '/');
		return _resolved.TryGetValue(virtualPath, out Texture2D? cached) &&
			(cached is null || GodotObject.IsInstanceValid(cached));
	}

	/// <summary>
	/// Resolves a path such as <c>art\gui\frames\frames_04.tex</c>, or null when the
	/// asset is missing or its codec is not supported; the reason lands in
	/// <see cref="Failures"/>.
	/// </summary>
	public Texture2D? Load(string relativePath)
	{
		if (relativePath.Length == 0 || Engine_RdHealth.IsDeviceLost)
		{
			return null;
		}

		int currentMountGen = Refii.Assets.Engine_GameAssets.Instance is { IsMounted: true } mounted
			? mounted.MountGeneration
			: 0;
		if (currentMountGen != _mountGeneration)
		{
			_mountGeneration = currentMountGen;
			_resolved.Clear();
		}

		// Separators are normalised because the same texture is named with backslashes in
		// the .fac sidecar and forward slashes in the bank index; a cache keyed on the raw
		// string would hold both and a loader keyed on one would miss the other.
		string virtualPath = relativePath.Replace('\\', '/');
		_askedSinceRelease.Add(virtualPath);

		if (_resolved.TryGetValue(virtualPath, out Texture2D? cached))
		{
			if (cached is null || GodotObject.IsInstanceValid(cached))
			{
				return Engine_UiKeyGlyphs.ForSurface(cached);
			}

			_resolved.Remove(virtualPath);
		}

		// ASKED OF THE BANK BEFORE ResourceLoader, not after. A path the bank does not hold
		// still walks Godot's whole loader chain, and ResourceFormatLoaderBinary answers it by
		// running FileAccess::open and logging `Cannot open file '…'`. Callers that probe two
		// spellings — GameLoadingScreen.Resolve tries the bare path then the prefixed one —
		// therefore logged an error for every probe, every frame, for art that was present all
		// along. Same lookup Engine_BnkTextureLoader's own resolver uses, so the two cannot
		// disagree about what "the bank has it" means. The game's mount is asked first: it holds the
		// enabled mods' layers, and the loader's primary resolver reads through it, so a texture a
		// mod ADDS is "in the bank" too.
		if (!(Refii.Assets.Engine_GameAssets.Instance is { IsMounted: true } assets &&
				assets.TryGetFile(virtualPath, out BnkFile probe)) &&
			!_banks.TryGetFile(virtualPath, out probe))
		{
			_failures[relativePath] = "not in the bank under this path";
			_resolved[virtualPath] = null;
			return null;
		}

		var texture = ResourceLoader.Load<Texture2D>(
			Engine_BnkTextureLoader.PathPrefix + virtualPath);
		if (texture is null || !GodotObject.IsInstanceValid(texture) ||
			!Engine_RdHealth.CheckTextureValid(
				texture.GetRid(),
				$"Engine_UiTextureCache.Load({virtualPath})",
				verifyRdBacking: Refii.Textures.Engine_TextureUpload.VerifyRdBackingOnCallerThread))
		{
			// The bank HAS the bytes and the load still failed, so the fault is the loader
			// route or the decode — not a missing asset.
			_failures[relativePath] =
				$"bank has it ({probe.Size} bytes) but the loader returned null";
			_resolved[virtualPath] = null;
			return null;
		}

		++Loaded;

		// A controller button's art becomes the keycap proxy the device switch redraws; the cache keeps
		// the shared proxy, and a player-two surface is handed player two's twin (Engine_UiKeyGlyphs.ForSurface).
		Texture2D wrapped = Engine_UiKeyGlyphs.Wrap(virtualPath, texture);
		_resolved[virtualPath] = wrapped;
		return Engine_UiKeyGlyphs.ForSurface(wrapped);
	}
}
