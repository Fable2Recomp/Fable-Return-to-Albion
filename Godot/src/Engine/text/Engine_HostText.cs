using System;

namespace Refii.Text;

/// <summary>
/// Thread-safe host store for the active <see cref="Engine_BabelDatabase"/> loaded from
/// Godot's mounted assets (or UI culture reload), queried on both UI and guest threads.
/// </summary>
public static class Engine_HostText
{
	private static volatile Engine_BabelDatabase? _current;

	/// <summary>The currently adopted Babel database, or null before one is mounted/loaded.</summary>
	public static Engine_BabelDatabase? Current => _current;

	/// <summary>Whether a host Babel database is currently available for lookups.</summary>
	public static bool HasDatabase => _current is not null;

	/// <summary>Atomically replaces the active host Babel database.</summary>
	public static void Adopt(Engine_BabelDatabase? database) => _current = database;

	/// <summary>
	/// Loads <c>text/book.babel</c> for <see cref="Engine_GameCulture.Current"/> from the host
	/// mount reader and adopts it atomically.
	/// </summary>
	public static bool LoadFromMount(Func<string, byte[]?> readAllBytes)
	{
		if (readAllBytes is null)
		{
			return false;
		}

		foreach (string candidate in Engine_GameCulture.MountCandidates(Engine_GameCulture.Current, "text/book.babel"))
		{
			try
			{
				byte[]? bytes = readAllBytes(candidate);
				if (bytes is not { Length: > 0 })
				{
					continue;
				}

				Engine_BabelDatabase database = Engine_BabelDatabase.Parse(bytes);
				_current = database;
				return true;
			}
			catch (Exception)
			{
			}
		}

		return false;
	}

	/// <summary>Looks up a localized string by its uint32 Babel key.</summary>
	public static bool TryLookupKey(uint key, out string value)
	{
		Engine_BabelDatabase? db = _current;
		if (db is null)
		{
			value = string.Empty;
			return false;
		}

		return db.TryGetString(key, out value);
	}

	/// <summary>Looks up a localized string by tag (<c>GUI_*</c>, <c>0x...</c>, or <c>TEXT_&lt;uint&gt;</c>).</summary>
	public static bool TryLookupTag(string tag, out string value)
	{
		Engine_BabelDatabase? db = _current;
		if (db is null || string.IsNullOrEmpty(tag))
		{
			value = string.Empty;
			return false;
		}

		return db.TryGetString(tag, out value);
	}
}
