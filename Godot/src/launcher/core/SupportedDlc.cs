using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using Refii.Core;
using Refii.Launcher.Stfs;

namespace Refii.Launcher.Core;

/// <summary>
/// Strict allowlist of verified Xbox 360 Marketplace STFS DLC packages for each supported title.
/// </summary>
/// <remarks>
/// Mirrors <see cref="SupportedGame"/>'s payload-identity discipline: file names, file extensions,
/// and mutable header labels (<c>ContentId</c>) are untrusted; a package is matched across all
/// supported DLCs by its STFS <c>TitleId</c>, <c>ContentType</c> (<c>0x00000002</c>),
/// <c>DescriptorType</c> (<c>0</c>), and payload-bound <c>TopHash</c>, and verified on install by
/// its expected file size and streamed payload (<c>0xC000..EOF</c>) SHA-256 digest.
/// </remarks>
public static class SupportedDlc
{
	public sealed record KnownDlc(
		string TitleKey,
		uint TitleId,
		string CanonicalId,
		string DisplayName,
		string ContentIdHex,
		string TopHashHex,
		string PayloadSha256,
		long ExpectedFileSize);

	private static readonly IReadOnlyList<KnownDlc> Fable3Packages = new KnownDlc[]
	{
		new(
			Engine_Title.Fable3.Key,
			0x4D5308D6u,
			"215DC229DFD34BB053F10EDF6F0A63D024FF8D7A4D",
			"Fable III: Retailer Pre-Order Offers",
			"215DC229DFD34BB053F10EDF6F0A63D024FF8D7A",
			"FE796E2C730A45A58839E0C0C55529ECEC842900",
			"B557A4C45E72F0CCC95C1F3B344DF5A6E5FCDBC2E57CC6200A76764681C3FF08",
			389_120L),
		new(
			Engine_Title.Fable3.Key,
			0x4D5308D6u,
			"23FFEE6BF75389EE3CFC645BB6234ECA1FC76A6D4D",
			"Fable III: Dog Breed Offers",
			"23FFEE6BF75389EE3CFC645BB6234ECA1FC76A6D",
			"F7B67197CDDE69E0DDB19061D772B8A66F58B800",
			"CE1CFC78C58072D96F008BDBDA82D6A33526098E10FCDC249BF517B555F85772",
			15_470_592L),
		new(
			Engine_Title.Fable3.Key,
			0x4D5308D6u,
			"A5383E1D894E91886D9AC2A4AB66FE168665501D4D",
			"Fable III: Day 1 & Understone Quest Pack",
			"A5383E1D894E91886D9AC2A4AB66FE168665501D",
			"9086FA19248D4EFE71ED629759EA962E81ABCC00",
			"D3E9DDD616D4DFCE6423AB29BD0854FCE765A3B5C4FA7C11030959F8698A2EBF",
			251_883_520L),
		new(
			Engine_Title.Fable3.Key,
			0x4D5308D6u,
			"CAB9067FA9E0D94A0313576B8DDD09A5091FA5C84D",
			"Fable III: Traitor's Keep Quest Pack",
			"CAB9067FA9E0D94A0313576B8DDD09A5091FA5C8",
			"595C8B20CEB62ABAC06A6E147FA181B157556300",
			"9DACED4395B5747B531FE918DB0617306BD0C464F7F556CE6147D89021C9D73A",
			854_941_696L),
	};

	public static IReadOnlyList<KnownDlc> ForTitle(Engine_Title? title)
	{
		if (title is not null && string.Equals(title.Key, Engine_Title.Fable3.Key, StringComparison.OrdinalIgnoreCase))
		{
			return Fable3Packages;
		}

		return Array.Empty<KnownDlc>();
	}

	public static bool HasKnownDlc(Engine_Title? title) => ForTitle(title).Count > 0;

	public static KnownDlc? FindByCanonicalId(Engine_Title? title, string canonicalId)
	{
		foreach (KnownDlc dlc in ForTitle(title))
		{
			if (string.Equals(dlc.CanonicalId, canonicalId, StringComparison.OrdinalIgnoreCase))
			{
				return dlc;
			}
		}

		return null;
	}

	/// <summary>
	/// Fast header-only validation for UI selection and folder scanning. Rejects PC GFWL
	/// <c>.cab</c> archives, Avatar items, Title Updates, other titles' packages, and
	/// unrecognized STFS packages before queuing.
	/// </summary>
	public static bool TryQuickInspect(
		Engine_Title title,
		string path,
		out KnownDlc? match,
		out string error)
	{
		match = null;
		error = string.Empty;

		if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
		{
			error = "The selected DLC file does not exist.";
			return false;
		}

		try
		{
			byte[] magic = new byte[4];
			using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
			{
				if (stream.Length < 4 || stream.Read(magic, 0, 4) < 4)
				{
					error = "The selected file is too short to be an Xbox 360 STFS DLC package.";
					return false;
				}
			}

			if (magic[0] == (byte)'M' && magic[1] == (byte)'S' && magic[2] == (byte)'C' && magic[3] == (byte)'F')
			{
				error = "PC Games for Windows Live (.cab) DLC files are not supported. Select an Xbox 360 STFS Marketplace package.";
				return false;
			}
		}
		catch (Exception exception)
		{
			error = exception.Message;
			return false;
		}

		if (!StfsPackage.TryReadHeader(path, out StfsPackage.Header header, out string headerError))
		{
			error = headerError;
			return false;
		}

		if (header.ContentType == StfsPackage.ContentTypeAvatarItem)
		{
			error = "Xbox 360 Avatar items (content type 00009000) are not game DLC.";
			return false;
		}

		if (header.ContentType == StfsPackage.ContentTypeTitleUpdate)
		{
			error = "This file is a Title Update (content type 000B0000), not a DLC package. Select it under Title Update instead.";
			return false;
		}

		if (header.ContentType != StfsPackage.ContentTypeMarketplace)
		{
			error = $"Unsupported STFS content type 0x{header.ContentType:X8}; expected Marketplace DLC (0x00000002).";
			return false;
		}

		if (header.TitleId != title.TitleId)
		{
			error = $"This DLC is for title ID 0x{header.TitleId:X8}, not {title.Name} (0x{title.TitleId:X8}).";
			return false;
		}

		if (header.DescriptorType != 0)
		{
			error = "SVOD containers are not supported for DLC installation; expected an STFS Marketplace package.";
			return false;
		}

		IReadOnlyList<KnownDlc> allowlist = ForTitle(title);
		if (allowlist.Count == 0)
		{
			error = $"No verified DLC allowlist is configured for {title.Name}.";
			return false;
		}

		foreach (KnownDlc candidate in allowlist)
		{
			if (string.Equals(header.TopHash, candidate.TopHashHex, StringComparison.OrdinalIgnoreCase))
			{
				match = candidate;
				return true;
			}
		}

		error = $"Unrecognized or unverified {title.Name} DLC package (ContentId {header.ContentId}, TopHash {header.TopHash}).";
		return false;
	}

	/// <summary>
	/// Full verification performed prior to extraction: header inspection plus streaming
	/// SHA-256 verification over the STFS payload (<c>0xC000..EOF</c>).
	/// </summary>
	public static bool TryVerifyFull(
		Engine_Title title,
		string path,
		out KnownDlc? match,
		out string error,
		Action<long, long>? onProgress = null,
		CancellationToken cancellationToken = default)
	{
		if (!TryQuickInspect(title, path, out match, out error) || match is null)
		{
			return false;
		}

		long actualLength = new FileInfo(path).Length;
		if (actualLength != match.ExpectedFileSize)
		{
			error = $"{match.DisplayName}: unexpected size {actualLength:N0} bytes (expected {match.ExpectedFileSize:N0} bytes).";
			match = null;
			return false;
		}

		if (!StfsPackage.TryComputePayloadSha256(
				path,
				out string actualSha256,
				out string hashError,
				onProgress,
				cancellationToken))
		{
			error = $"{match.DisplayName}: {hashError}";
			match = null;
			return false;
		}

		if (!string.Equals(actualSha256, match.PayloadSha256, StringComparison.OrdinalIgnoreCase))
		{
			error = $"{match.DisplayName}: payload SHA-256 mismatch (expected {match.PayloadSha256}, got {actualSha256}).";
			match = null;
			return false;
		}

		return true;
	}
}
