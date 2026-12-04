namespace Refii.Tests.Lighting;

using System;
using System.Collections.Generic;
using System.IO;
using System.Text.RegularExpressions;
using GdUnit4;
using Godot;
using Refii.Lighting;
using static GdUnit4.Assertions;

/// <summary>
/// Static and unit regression checks for MSAA-safe <see cref="RenderSceneBuffersRD"/> access,
/// compositor depth-resolve declarations, and stencil-backed saturation mask format checks.
/// </summary>
[TestSuite]
public sealed class MsaaBufferAccessTests
{
	private static readonly Regex LegacyLayerCallRegex = new(
		@"\bGet(?:Color|Depth|Velocity)Layer\s*\(\s*[^,)]+\s*\)",
		RegexOptions.Compiled);

	private static readonly Regex LegacyTextureCallRegex = new(
		@"\bGet(?:Color|Depth|Velocity)Texture\s*\(\s*\)",
		RegexOptions.Compiled);

	private static readonly Regex BlockOrLineCommentRegex = new(
		@"/\*[\s\S]*?\*/|//[^\r\n]*",
		RegexOptions.Compiled);

	private static string FindGodotRoot()
	{
		string? dir = AppContext.BaseDirectory;
		while (!string.IsNullOrEmpty(dir))
		{
			if (Directory.Exists(Path.Combine(dir, "src", "Engine", "Lighting")))
			{
				return dir;
			}

			string candidate = Path.Combine(dir, "Godot");
			if (Directory.Exists(Path.Combine(candidate, "src", "Engine", "Lighting")))
			{
				return candidate;
			}

			dir = Path.GetDirectoryName(dir);
		}

		throw new DirectoryNotFoundException("Could not locate Godot/src/Engine/Lighting from test base directory.");
	}

	/// <summary>
	/// Ensures no C# code under <c>Godot/src/</c> invokes Godot 4.7's legacy 1-arg/0-arg
	/// <see cref="RenderSceneBuffersRD"/> compatibility overloads (<c>_compat_80214</c>), which
	/// silently return raw multisampled buffers whenever MSAA is enabled.
	/// </summary>
	[TestCase]
	public void NoLegacySingleArgRenderSceneBufferCalls()
	{
		string srcRoot = Path.Combine(FindGodotRoot(), "src");
		var violations = new List<string>();

		foreach (string filePath in Directory.EnumerateFiles(srcRoot, "*.cs", SearchOption.AllDirectories))
		{
			string stripped = BlockOrLineCommentRegex.Replace(File.ReadAllText(filePath), string.Empty);

			foreach (Match match in LegacyLayerCallRegex.Matches(stripped))
			{
				violations.Add($"{Path.GetRelativePath(srcRoot, filePath)}: {match.Value}");
			}

			foreach (Match match in LegacyTextureCallRegex.Matches(stripped))
			{
				violations.Add($"{Path.GetRelativePath(srcRoot, filePath)}: {match.Value}");
			}
		}

		AssertThat(violations.Count)
			.OverrideFailureMessage("Legacy RenderSceneBuffersRD compat calls found:\n" + string.Join('\n', violations))
			.IsEqual(0);
	}

	/// <summary>
	/// Ensures every <see cref="CompositorEffect"/> that reads scene depth explicitly sets
	/// <c>AccessResolvedDepth = true</c> so Forward+ resolves MSAA depth before the callback.
	/// </summary>
	[TestCase]
	public void CompositorDepthEffectsRequestResolvedDepth()
	{
		string srcRoot = Path.Combine(FindGodotRoot(), "src");
		string[] files =
		{
			Path.Combine(srcRoot, "Engine", "Lighting", "Engine_ScreenSpaceAoEffect.cs"),
			Path.Combine(srcRoot, "Engine", "Lighting", "Engine_PostFxEffect.cs"),
			Path.Combine(srcRoot, "Engine", "fx", "Engine_FxDepthCaptureEffect.cs"),
			Path.Combine(srcRoot, "Engine", "material", "Engine_ClassicScreenShadow.cs"),
		};

		foreach (string filePath in files)
		{
			AssertThat(File.Exists(filePath)).IsTrue();
			string stripped = BlockOrLineCommentRegex.Replace(File.ReadAllText(filePath), string.Empty);
			AssertThat(stripped.Contains("AccessResolvedDepth = true;", StringComparison.Ordinal))
				.OverrideFailureMessage($"{Path.GetRelativePath(srcRoot, filePath)} must set AccessResolvedDepth = true;")
				.IsTrue();
		}
	}

	/// <summary>
	/// Verifies <see cref="Engine_PostFxSaturationMask.SupportsStencilFormat"/> accepts stencil-bearing
	/// depth attachments (including MSAA depth-stencil buffers) and rejects resolved single-plane formats.
	/// </summary>
	[TestCase]
	public void SaturationMaskSupportsStencilFormats()
	{
		AssertThat(Engine_PostFxSaturationMask.SupportsStencilFormat(RenderingDevice.DataFormat.D24UnormS8Uint)).IsTrue();
		AssertThat(Engine_PostFxSaturationMask.SupportsStencilFormat(RenderingDevice.DataFormat.D32SfloatS8Uint)).IsTrue();
		AssertThat(Engine_PostFxSaturationMask.SupportsStencilFormat(RenderingDevice.DataFormat.D16UnormS8Uint)).IsTrue();

		AssertThat(Engine_PostFxSaturationMask.SupportsStencilFormat(RenderingDevice.DataFormat.R32Sfloat)).IsFalse();
		AssertThat(Engine_PostFxSaturationMask.SupportsStencilFormat(RenderingDevice.DataFormat.D32Sfloat)).IsFalse();
		AssertThat(Engine_PostFxSaturationMask.SupportsStencilFormat(RenderingDevice.DataFormat.D16Unorm)).IsFalse();
		AssertThat(Engine_PostFxSaturationMask.SupportsStencilFormat(RenderingDevice.DataFormat.R8Unorm)).IsFalse();
	}
}
