using System;
using Godot;

using Refii.Core;

using Refii.Ui;

namespace Refii.Textures;

[Tool]
public partial class Engine_BnkTextureLoader : ResourceFormatLoader
{
	public const string PathPrefix = "game://";

	private static Func<string, byte[]?>? _resolver;
	private static Func<string, byte[]?>? _fallback;

	/// <summary>
	/// The game's own mount — mods folded in. Set by <c>Engine_GameAssets</c> and the editor's
	/// bank mount, and ASKED FIRST.
	/// </summary>
	public static void SetResolver(Func<string, byte[]?>? resolver) => _resolver = resolver;

	/// <summary>The resolver in place, for a caller that has to know where a read ends.</summary>
	public static Func<string, byte[]?>? Resolver => _resolver;

	/// <summary>
	/// A mount of the caller's own, asked only when the game's has nothing — the UI's bank cache,
	/// the screen viewer, the exporter. It was a second <see cref="SetResolver"/> and won by
	/// running last, which put the mod-less UI mount in front of the game's and left every
	/// texture a mod added unreadable through <c>game://</c>.
	/// </summary>
	public static void SetFallbackResolver(Func<string, byte[]?>? resolver) => _fallback = resolver;

	public static byte[]? ReadBytes(string virtualPath) =>
		_resolver?.Invoke(virtualPath) ?? _fallback?.Invoke(virtualPath);

	private static Engine_BnkTextureLoader? _registered;

	/// <summary>
	/// Registers this loader with Godot's ResourceLoader, once per process.
	///
	/// Without it <c>game://…</c> resolves to nothing, and the failure is silent — a
	/// screen simply comes up untextured. Callers that build a UI outside the running
	/// game (the screen viewer, the scene exporter) reach it through
	/// <see cref="Engine_UiTextureCache"/> rather than knowing to do this themselves.
	/// </summary>
	public static void EnsureRegistered()
	{
		if (_registered is not null)
		{
			return;
		}

		_registered = new Engine_BnkTextureLoader();

		// AT THE FRONT. Godot tries format loaders in registration order and moves on to the
		// next one whenever a loader returns null, so appending put ResourceFormatLoaderBinary
		// ahead of this: it ran FileAccess::open on every `game://…` path, failed, and logged
		// `Cannot open file '…'` (resource_format_binary.cpp:1156) before this loader was even
		// consulted. The texture still arrived, which is why it read as a missing asset and was
		// not one — 70 distinct paths in one run, and 28 per frame from the loading screen,
		// each costing a failed open first.
		ResourceLoader.AddResourceFormatLoader(_registered, atFront: true);
	}

	public static bool Recognises(string path) =>
		path.StartsWith(PathPrefix, StringComparison.OrdinalIgnoreCase) &&
		path.EndsWith(".tex", StringComparison.OrdinalIgnoreCase);

	public override string[] _GetRecognizedExtensions() => new[] { "tex" };

	public override bool _RecognizePath(string path, StringName type) => Recognises(path);

	public override bool _Exists(string path) => Recognises(path);

	public override bool _HandlesType(StringName type)
	{
		string name = type.ToString();
		return name is "Texture2D" or "Texture" or "Resource" or "ImageTexture";
	}

	public override string _GetResourceType(string path) =>
		Recognises(path) ? "ImageTexture" : string.Empty;

	/// <summary>Uploads one decoded UI image, releasing only its local CPU image afterwards.</summary>
	public override Variant _Load(
		string path, string originalPath, bool useSubThreads, int cacheMode)
	{
		if (!Recognises(path))
		{
			return Variant.CreateFrom((int)Error.FileUnrecognized);
		}

		if (Engine_RdHealth.IsDeviceLost)
		{
			Engine_RdHealth.NoteSuppressed();
			return Variant.CreateFrom((int)Error.CantCreate);
		}

		Func<string, byte[]?> read = ReadBytes;

		// THROUGH THE LIBRARY, not straight to the decoder. This route and the material route
		// decode the same files — a bank texture is a bank texture whether a prop's albedo or a
		// menu frame names it — so they share the persistent cache under user:// rather than each
		// paying the untile and re-encode once per process.
		//
		// Ui is the semantic because that is what this path is FOR: the front end, the HUD and
		// the editor's viewers all arrive here. It is the slot the caller bound, not a guess from
		// the file name, which is the rule the whole semantic enum exists to keep.
		//
		// Decode rather than Get: Godot's ResourceLoader is this route's memory tier and it also
		// FREES what it caches, so the texture must not also be pinned in the library's live map.
		string virtualPath = path[PathPrefix.Length..];
		Image? image = Engine_TexLibrary.DecodeUi(
			virtualPath, read, out bool enhanced, out Vector2I baseSize);
		if (image is null || image.IsEmpty())
		{
			image?.Dispose();
			// The library has already said why, in its own warning.
			return Variant.CreateFrom((int)Error.FileNotFound);
		}

		bool uploaded = false;
		try
		{
			ImageTexture texture = Refii.Textures.Engine_TextureUpload.CreateTexture(image);
			uploaded = true;
			if (Engine_RdHealth.IsDeviceLost ||
			    !GodotObject.IsInstanceValid(texture) ||
			    !texture.GetRid().IsValid ||
			    texture.GetWidth() <= 0)
			{
				return Variant.CreateFrom((int)Error.CantCreate);
			}

			if (Engine_UiKeyGlyphs.NeedsSourceImage(virtualPath))
			{
				Engine_UiKeyGlyphs.RegisterSourceImage(texture, (Image)image.Duplicate());
			}

			texture.ResourcePath = path;
			if (enhanced)
			{
				texture.SetMeta("base_size", baseSize);
			}

			// §7 PUTS THIS PATH FIRST. The HUD, the menus and the front end are priority 0, and they
			// were the one route that could never be enhanced at all — the loader handed its texture
			// to Godot and forgot it, so there was nothing left to swap. Tracked weakly, so Godot
			// still owns the lifetime. A no-op when the player has upscaling off, and in the editor.
			Engine_TexLibrary.TrackUi(virtualPath, texture, read, enhanced);

			return texture;
		}
		finally
		{
			if (uploaded)
			{
				Refii.Textures.Engine_TextureUpload.RetireTransientImage(image);
			}
			else
			{
				image.Dispose();
			}
		}
	}
}
