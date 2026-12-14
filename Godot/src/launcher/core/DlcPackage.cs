using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Threading;
using Refii.Core;
using Refii.Launcher.Stfs;

namespace Refii.Launcher.Core;

/// <summary>
/// Discovers, verifies, atomically extracts, lists, and removes Xbox 360 Marketplace DLC
/// packages under a title's <c>dlc/</c> directory, including writing the ReXGlue
/// <c>Headers/&lt;CanonicalId&gt;.header</c> metadata with full <c>0xFFFFFFFF</c> license unlock.
/// </summary>
public static class DlcPackage
{
	public const string HeadersDirectoryName = "Headers";
	public const string StagingPrefix = ".staging-";
	public const int HeaderRecordSize = 0x148;
	public const int TotalHeaderFileSize = 0x14C;
	public const uint FullLicenseMask = 0xFFFFFFFFu;

	private const uint DummyDeviceIdHdd = 1u;
	private const int DisplayNameOffset = 0x008;
	private const int DisplayNameUnits = 128;
	private const int FileNameOffset = 0x108;
	private const int FileNameBytes = 42;
	private const int XuidOffset = 0x138;
	private const int TitleIdOffset = 0x140;
	private const int LicenseMaskOffset = 0x148;

	public sealed record InstalledDlc(
		string CanonicalId,
		string DisplayName,
		string DirectoryPath,
		bool IsKnown);

	public sealed record DiscoveryResult(
		List<(string Path, SupportedDlc.KnownDlc Dlc)> Valid,
		List<(string Path, string Reason)> Skipped);

	/// <summary>
	/// Walks <paramref name="directory"/> for valid Xbox 360 STFS Marketplace DLCs for
	/// <paramref name="title"/>, skipping <c>00009000</c> Avatar folders and non-DLC archives.
	/// Deduplicates valid hits by <see cref="SupportedDlc.KnownDlc.CanonicalId"/>.
	/// </summary>
	public static DiscoveryResult DiscoverInDirectory(Engine_Title title, string directory)
	{
		var valid = new List<(string Path, SupportedDlc.KnownDlc Dlc)>();
		var skipped = new List<(string Path, string Reason)>();

		if (string.IsNullOrWhiteSpace(directory) || !Directory.Exists(directory))
		{
			return new DiscoveryResult(valid, skipped);
		}

		var seenIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
		var pendingDirs = new Stack<string>();
		pendingDirs.Push(directory);

		while (pendingDirs.Count > 0)
		{
			string current = pendingDirs.Pop();

			IEnumerable<string> subdirs;
			try
			{
				subdirs = Directory.EnumerateDirectories(current);
			}
			catch
			{
				continue;
			}

			foreach (string sub in subdirs)
			{
				string name = Path.GetFileName(sub);
				if (string.Equals(name, "00009000", StringComparison.OrdinalIgnoreCase) ||
					name.StartsWith(".", StringComparison.Ordinal))
				{
					continue;
				}

				pendingDirs.Push(sub);
			}

			IEnumerable<string> files;
			try
			{
				files = Directory.EnumerateFiles(current);
			}
			catch
			{
				continue;
			}

			var sortedFiles = new List<string>(files);
			sortedFiles.Sort(StringComparer.OrdinalIgnoreCase);
			foreach (string file in sortedFiles)
			{
				string ext = Path.GetExtension(file);
				if (string.Equals(ext, ".7z", StringComparison.OrdinalIgnoreCase) ||
					string.Equals(ext, ".zip", StringComparison.OrdinalIgnoreCase) ||
					string.Equals(ext, ".rar", StringComparison.OrdinalIgnoreCase) ||
					string.Equals(ext, ".txt", StringComparison.OrdinalIgnoreCase) ||
					string.Equals(ext, ".md", StringComparison.OrdinalIgnoreCase))
				{
					continue;
				}

				if (SupportedDlc.TryQuickInspect(title, file, out SupportedDlc.KnownDlc? match, out string error) &&
					match is not null)
				{
					if (seenIds.Add(match.CanonicalId))
					{
						valid.Add((file, match));
					}
				}
				else
				{
					skipped.Add((file, error));
				}
			}
		}

		return new DiscoveryResult(valid, skipped);
	}

	/// <summary>
	/// Lists DLC packages already extracted under <paramref name="dlcRoot"/>.
	/// </summary>
	public static List<InstalledDlc> ListInstalled(Engine_Title? title, string? dlcRoot)
	{
		var installed = new List<InstalledDlc>();
		if (string.IsNullOrWhiteSpace(dlcRoot) || !Directory.Exists(dlcRoot))
		{
			return installed;
		}

		string[] dirs;
		try
		{
			dirs = Directory.GetDirectories(dlcRoot);
		}
		catch
		{
			return installed;
		}

		Array.Sort(dirs, StringComparer.OrdinalIgnoreCase);
		foreach (string dir in dirs)
		{
			string id = Path.GetFileName(dir);
			if (string.IsNullOrWhiteSpace(id) ||
				string.Equals(id, HeadersDirectoryName, StringComparison.OrdinalIgnoreCase) ||
				id.StartsWith(StagingPrefix, StringComparison.OrdinalIgnoreCase) ||
				id.StartsWith(".", StringComparison.Ordinal))
			{
				continue;
			}

			SupportedDlc.KnownDlc? known = SupportedDlc.FindByCanonicalId(title, id);
			string displayName = known?.DisplayName ?? id;
			installed.Add(new InstalledDlc(id, displayName, dir, known is not null));
		}

		return installed;
	}

	/// <summary>
	/// Writes the ReXGlue <c>Headers/&lt;CanonicalId&gt;.header</c> metadata file matching
	/// <c>XCONTENT_AGGREGATE_DATA</c> (<c>0x148</c> bytes) plus the host-endian 32-bit license mask
	/// (<c>0xFFFFFFFF</c> so every offer inside the package unlocks).
	/// </summary>
	public static void WriteHeaderFile(string dlcRoot, SupportedDlc.KnownDlc dlc)
	{
		string headersDir = Path.Combine(dlcRoot, HeadersDirectoryName);
		Directory.CreateDirectory(headersDir);

		byte[] buffer = new byte[TotalHeaderFileSize];
		Span<byte> span = buffer;

		BinaryPrimitives.WriteUInt32BigEndian(span[0x000..0x004], DummyDeviceIdHdd);
		BinaryPrimitives.WriteUInt32BigEndian(span[0x004..0x008], StfsPackage.ContentTypeMarketplace);

		string displayName = dlc.DisplayName ?? dlc.CanonicalId;
		int maxChars = Math.Min(displayName.Length, DisplayNameUnits - 1);
		for (int i = 0; i < maxChars; i++)
		{
			BinaryPrimitives.WriteUInt16BigEndian(span.Slice(DisplayNameOffset + (i * 2), 2), displayName[i]);
		}

		byte[] asciiName = Encoding.ASCII.GetBytes(dlc.CanonicalId);
		int nameLen = Math.Min(asciiName.Length, FileNameBytes);
		asciiName.AsSpan(0, nameLen).CopyTo(span.Slice(FileNameOffset, nameLen));

		BinaryPrimitives.WriteUInt64BigEndian(span[XuidOffset..(XuidOffset + 8)], 0UL);
		BinaryPrimitives.WriteUInt32BigEndian(span[TitleIdOffset..(TitleIdOffset + 4)], dlc.TitleId);

		// XContentPackage::LoadPackageLicenseMask reads host-endian uint32 at offset 0x148.
		if (BitConverter.IsLittleEndian)
		{
			BinaryPrimitives.WriteUInt32LittleEndian(span[LicenseMaskOffset..TotalHeaderFileSize], FullLicenseMask);
		}
		else
		{
			BinaryPrimitives.WriteUInt32BigEndian(span[LicenseMaskOffset..TotalHeaderFileSize], FullLicenseMask);
		}

		string headerPath = Path.Combine(headersDir, dlc.CanonicalId + ".header");
		string tempPath = headerPath + ".tmp";
		File.WriteAllBytes(tempPath, buffer);
		File.Move(tempPath, headerPath, overwrite: true);
	}

	/// <summary>
	/// Verifies an STFS package's full payload hash, extracts it into a staging directory,
	/// atomically swaps it into <c>&lt;dlcRoot&gt;/&lt;CanonicalId&gt;</c>, and writes its
	/// unlocked <c>.header</c> metadata file.
	/// </summary>
	public static bool TryInstall(
		Engine_Title title,
		string stfsPath,
		string dlcRoot,
		out SupportedDlc.KnownDlc? installed,
		out string error,
		Action<float, string>? onProgress = null,
		CancellationToken cancellationToken = default)
	{
		installed = null;
		error = string.Empty;

		if (!SupportedDlc.TryVerifyFull(
				title,
				stfsPath,
				out SupportedDlc.KnownDlc? match,
				out error,
				(done, total) =>
				{
					float ratio = total > 0 ? Math.Clamp((float)done / total, 0f, 1f) : 0f;
					onProgress?.Invoke(ratio * 0.35f, $"Verifying {Path.GetFileName(stfsPath)}");
				},
				cancellationToken) ||
			match is null)
		{
			return false;
		}

		Directory.CreateDirectory(dlcRoot);
		string stagingDir = Path.Combine(dlcRoot, StagingPrefix + match.CanonicalId + "-" + Guid.NewGuid().ToString("N")[..8]);
		string targetDir = Path.Combine(dlcRoot, match.CanonicalId);

		try
		{
			onProgress?.Invoke(0.35f, $"Extracting {match.DisplayName}");
			if (!StfsPackage.TryExtractAll(
					stfsPath,
					stagingDir,
					out error,
					(done, total) =>
					{
						float ratio = total > 0 ? Math.Clamp((float)done / total, 0f, 1f) : 1f;
						onProgress?.Invoke(0.35f + (ratio * 0.60f), $"Extracting {match.DisplayName}");
					},
					cancellationToken))
			{
				SafeDeleteDirectory(stagingDir);
				return false;
			}

			cancellationToken.ThrowIfCancellationRequested();

			onProgress?.Invoke(0.95f, $"Finalizing {match.DisplayName}");
			if (Directory.Exists(targetDir))
			{
				Directory.Delete(targetDir, recursive: true);
			}

			Directory.Move(stagingDir, targetDir);
			WriteHeaderFile(dlcRoot, match);

			onProgress?.Invoke(1.0f, $"Installed {match.DisplayName}");
			installed = match;
			return true;
		}
		catch (OperationCanceledException)
		{
			SafeDeleteDirectory(stagingDir);
			throw;
		}
		catch (Exception exception)
		{
			SafeDeleteDirectory(stagingDir);
			error = exception.Message;
			return false;
		}
	}

	/// <summary>
	/// Removes an installed DLC package folder and its matching <c>.header</c> file.
	/// </summary>
	public static bool TryRemove(string dlcRoot, string canonicalId, out string error)
	{
		error = string.Empty;
		if (string.IsNullOrWhiteSpace(dlcRoot) || string.IsNullOrWhiteSpace(canonicalId))
		{
			return true;
		}

		try
		{
			string packageDir = Path.Combine(dlcRoot, canonicalId);
			if (Directory.Exists(packageDir))
			{
				Directory.Delete(packageDir, recursive: true);
			}

			string headerPath = Path.Combine(dlcRoot, HeadersDirectoryName, canonicalId + ".header");
			if (File.Exists(headerPath))
			{
				File.Delete(headerPath);
			}

			return true;
		}
		catch (Exception exception)
		{
			error = exception.Message;
			return false;
		}
	}

	/// <summary>
	/// Deletes any leftover <c>.staging-*</c> folders from an interrupted extraction.
	/// </summary>
	public static void CleanupOrphanedStaging(string? dlcRoot)
	{
		if (string.IsNullOrWhiteSpace(dlcRoot) || !Directory.Exists(dlcRoot))
		{
			return;
		}

		try
		{
			foreach (string dir in Directory.EnumerateDirectories(dlcRoot))
			{
				if (Path.GetFileName(dir).StartsWith(StagingPrefix, StringComparison.OrdinalIgnoreCase))
				{
					SafeDeleteDirectory(dir);
				}
			}
		}
		catch
		{
		}
	}

	private static void SafeDeleteDirectory(string path)
	{
		try
		{
			if (Directory.Exists(path))
			{
				Directory.Delete(path, recursive: true);
			}
		}
		catch
		{
		}
	}
}
