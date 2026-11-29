using System;
using System.Collections.Generic;
using System.IO;

namespace Refii.Save;

/// <summary>
/// A SAVE SLOT'S TIMES, KEPT ACROSS A WRITE THAT IS NOT A SAVE. The load list orders slots by when they were
/// saved, read off the slot's folder and files; the mods' save gate rewrites a slot's player store and sidecar
/// while it is being LOADED (held records put back, a missing mod's values held out), which is not a save and
/// must not move the slot. <see cref="Capture"/> takes the folder's and every file's last-write time;
/// <see cref="Restore"/> puts them back, and gives a file the write made new the folder's old time.
/// </summary>
public sealed class Engine_SaveSlotTimes
{
	private readonly string _directory;
	private readonly DateTime _folder;
	private readonly Dictionary<string, DateTime> _files = new(StringComparer.Ordinal);

	private Engine_SaveSlotTimes(string directory)
	{
		_directory = directory;
		_folder = Directory.GetLastWriteTimeUtc(directory);
		foreach (string file in Directory.EnumerateFiles(directory))
		{
			_files[file] = File.GetLastWriteTimeUtc(file);
		}
	}

	/// <summary>The slot's times now; null when the folder does not exist.</summary>
	public static Engine_SaveSlotTimes? Capture(string directory) =>
		Directory.Exists(directory) ? new Engine_SaveSlotTimes(directory) : null;

	/// <summary>Puts every captured time back; a file the write added takes the folder's old time.</summary>
	public void Restore()
	{
		if (!Directory.Exists(_directory))
		{
			return;
		}

		foreach (string file in Directory.EnumerateFiles(_directory))
		{
			File.SetLastWriteTimeUtc(file, _files.TryGetValue(file, out DateTime was) ? was : _folder);
		}

		Directory.SetLastWriteTimeUtc(_directory, _folder);
	}
}
