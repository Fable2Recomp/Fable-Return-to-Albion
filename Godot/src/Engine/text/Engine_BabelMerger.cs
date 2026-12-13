using System;
using System.Collections.Generic;

namespace Refii.Text;

/// <summary>
/// Merges stacked <see cref="Engine_BabelDatabase"/> layers (base game, title update, and DLC
/// banks) into one unified Babel database so higher layers override matching string keys while
/// preserving every distinct string key from lower layers and keeping base tail sections intact.
/// </summary>
public static class Engine_BabelMerger
{
	public static bool TryMergeLayers(
		IReadOnlyList<byte[]> layersBottomToTop,
		out byte[] mergedBytes,
		out string error)
	{
		mergedBytes = Array.Empty<byte>();
		error = string.Empty;

		if (layersBottomToTop is null || layersBottomToTop.Count == 0)
		{
			error = "No Babel layers supplied.";
			return false;
		}

		Engine_BabelDatabase? baseDb = null;
		int baseIndex = -1;
		for (int i = 0; i < layersBottomToTop.Count; i++)
		{
			byte[] layer = layersBottomToTop[i];
			if (layer is null || layer.Length == 0)
			{
				continue;
			}

			try
			{
				baseDb = Engine_BabelDatabase.Parse(layer);
				baseIndex = i;
				break;
			}
			catch (Exception exception)
			{
				error = $"Failed to parse base Babel layer {i}: {exception.Message}";
				return false;
			}
		}

		if (baseDb is null)
		{
			error = "All supplied Babel layers are empty.";
			return false;
		}

		if (baseIndex == layersBottomToTop.Count - 1)
		{
			mergedBytes = layersBottomToTop[baseIndex];
			return true;
		}

		var overrides = new Dictionary<uint, string>();
		for (int i = baseIndex + 1; i < layersBottomToTop.Count; i++)
		{
			byte[] layer = layersBottomToTop[i];
			if (layer is null || layer.Length == 0)
			{
				continue;
			}

			Engine_BabelDatabase overlayDb;
			try
			{
				overlayDb = Engine_BabelDatabase.Parse(layer);
			}
			catch (Exception exception)
			{
				error = $"Failed to parse Babel overlay layer {i}: {exception.Message}";
				return false;
			}

			foreach ((uint key, string value) in overlayDb.Entries())
			{
				overrides[key] = value;
			}
		}

		if (overrides.Count == 0)
		{
			mergedBytes = layersBottomToTop[baseIndex];
			return true;
		}

		var writeErrors = new List<string>();
		mergedBytes = Engine_BabelWriter.Write(baseDb, overrides, writeErrors);
		if (writeErrors.Count > 0)
		{
			error = string.Join("; ", writeErrors);
		}

		return true;
	}
}
