using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Xml.Linq;

namespace Refii.Core;

/// <summary>
/// Discovers installed DLC <c>.bnk</c> archives in Fable 3's <c>package_collection_info</c>
/// mount order, resolving <c>&lt;bankName&gt;</c> references case-insensitively on disk.
/// </summary>
public static class Engine_DlcCollection
{
	public sealed record DlcBankEntry(string PackageId, int MountOrder, string BankPath);

	/// <summary>
	/// Sorted package directory names under <paramref name="dlcRoot"/>, excluding
	/// <c>Headers</c> and hidden/staging folders.
	/// </summary>
	public static IReadOnlyList<string> ListPackageIds(string? dlcRoot)
	{
		if (string.IsNullOrWhiteSpace(dlcRoot) || !Directory.Exists(dlcRoot))
		{
			return Array.Empty<string>();
		}

		string[] dirs;
		try
		{
			dirs = Directory.GetDirectories(dlcRoot);
		}
		catch
		{
			return Array.Empty<string>();
		}

		var ids = new List<string>();
		foreach (string dir in dirs)
		{
			string name = Path.GetFileName(dir);
			if (string.IsNullOrWhiteSpace(name) ||
				string.Equals(name, "Headers", StringComparison.OrdinalIgnoreCase) ||
				name.StartsWith(".staging-", StringComparison.OrdinalIgnoreCase) ||
				name.StartsWith(".", StringComparison.Ordinal))
			{
				continue;
			}

			ids.Add(name);
		}

		ids.Sort(StringComparer.OrdinalIgnoreCase);
		return ids;
	}

	public static IReadOnlyList<DlcBankEntry> DiscoverBanks(string? dlcRoot)
	{
		if (string.IsNullOrWhiteSpace(dlcRoot) || !Directory.Exists(dlcRoot))
		{
			return Array.Empty<DlcBankEntry>();
		}

		string[] packageDirs;
		try
		{
			packageDirs = Directory.GetDirectories(dlcRoot);
		}
		catch
		{
			return Array.Empty<DlcBankEntry>();
		}

		var discovered = new List<DlcBankEntry>();
		var seenBankPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

		foreach (string packageDir in packageDirs)
		{
			string packageId = Path.GetFileName(packageDir);
			if (string.IsNullOrWhiteSpace(packageId) ||
				string.Equals(packageId, "Headers", StringComparison.OrdinalIgnoreCase) ||
				packageId.StartsWith(".staging-", StringComparison.OrdinalIgnoreCase) ||
				packageId.StartsWith(".", StringComparison.Ordinal))
			{
				continue;
			}

			string? collectionFile = FindFileCaseInsensitive(packageDir, "package_collection_info.xml")
				?? FindFileCaseInsensitive(packageDir, "package_collection_info.xmb");

			bool addedFromCollection = false;
			if (collectionFile is not null && TryParseCollectionXml(collectionFile, out List<(int MountOrder, string BankName)> parsed))
			{
				foreach ((int mountOrder, string bankName) in parsed)
				{
					string? resolved = ResolveBankPathCaseInsensitive(packageDir, bankName);
					if (resolved is null || !seenBankPaths.Add(resolved))
					{
						continue;
					}

					discovered.Add(new DlcBankEntry(packageId, mountOrder, resolved));
					addedFromCollection = true;
				}
			}

			if (!addedFromCollection)
			{
				AddFallbackBanks(packageDir, packageId, discovered, seenBankPaths);
			}
		}

		discovered.Sort(static (a, b) =>
		{
			int cmp = a.MountOrder.CompareTo(b.MountOrder);
			if (cmp != 0)
			{
				return cmp;
			}

			cmp = StringComparer.OrdinalIgnoreCase.Compare(a.PackageId, b.PackageId);
			return cmp != 0 ? cmp : StringComparer.OrdinalIgnoreCase.Compare(a.BankPath, b.BankPath);
		});

		return discovered;
	}

	private static bool TryParseCollectionXml(
		string path,
		out List<(int MountOrder, string BankName)> entries)
	{
		entries = new List<(int, string)>();
		try
		{
			XDocument doc = XDocument.Load(path);
			foreach (XElement pkg in doc.Descendants())
			{
				if (!string.Equals(pkg.Name.LocalName, "package", StringComparison.OrdinalIgnoreCase))
				{
					continue;
				}

				string? bankName = null;
				int mountOrder = int.MaxValue;

				foreach (XElement child in pkg.Elements())
				{
					if (string.Equals(child.Name.LocalName, "bankName", StringComparison.OrdinalIgnoreCase))
					{
						string trimmed = child.Value.Trim();
						if (trimmed.Length > 0)
						{
							bankName = trimmed;
						}
					}
					else if (string.Equals(child.Name.LocalName, "mountOrder", StringComparison.OrdinalIgnoreCase))
					{
						if (int.TryParse(child.Value.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int order))
						{
							mountOrder = order;
						}
					}
				}

				if (!string.IsNullOrEmpty(bankName))
				{
					entries.Add((mountOrder, bankName));
				}
			}

			return entries.Count > 0;
		}
		catch
		{
			entries.Clear();
			return false;
		}
	}

	private static string? ResolveBankPathCaseInsensitive(string packageDir, string bankName)
	{
		string normalized = bankName.Replace('\\', Path.DirectorySeparatorChar).Replace('/', Path.DirectorySeparatorChar).Trim();
		if (string.IsNullOrEmpty(normalized))
		{
			return null;
		}

		string direct = Path.Combine(packageDir, normalized);
		if (File.Exists(direct))
		{
			return direct;
		}

		string? targetFileName = Path.GetFileName(normalized);
		if (string.IsNullOrEmpty(targetFileName))
		{
			return null;
		}

		return FindFileCaseInsensitive(packageDir, targetFileName);
	}

	private static string? FindFileCaseInsensitive(string directory, string fileName)
	{
		try
		{
			foreach (string file in Directory.EnumerateFiles(directory, "*", SearchOption.AllDirectories))
			{
				if (string.Equals(Path.GetFileName(file), fileName, StringComparison.OrdinalIgnoreCase))
				{
					return file;
				}
			}
		}
		catch
		{
		}

		return null;
	}

	private static void AddFallbackBanks(
		string packageDir,
		string packageId,
		List<DlcBankEntry> discovered,
		HashSet<string> seenBankPaths)
	{
		try
		{
			var banks = new List<string>(Directory.EnumerateFiles(packageDir, "*.bnk", SearchOption.AllDirectories));
			banks.Sort(StringComparer.OrdinalIgnoreCase);
			foreach (string bank in banks)
			{
				if (seenBankPaths.Add(bank))
				{
					discovered.Add(new DlcBankEntry(packageId, int.MaxValue, bank));
				}
			}
		}
		catch
		{
		}
	}
}
