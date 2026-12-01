using System;
using System.IO;
using System.Runtime.CompilerServices;

namespace Refii.Tests;

/// <summary>Locates repository and Godot source files reliably regardless of test runner working directory.</summary>
internal static class RepoSourceHelper
{
    private static readonly Lazy<string> RootPath = new(() => LocateRepoRoot());

    /// <summary>Absolute path to the repository root (the folder containing <c>Godot/project.godot</c>).</summary>
    public static string RepoRoot => RootPath.Value;

    /// <summary>Reads a file relative to the repository root, normalized to LF line endings.</summary>
    public static string ReadRepoFile(string repoRelativePath) =>
        File.ReadAllText(Path.Combine(RepoRoot, repoRelativePath.Replace('/', Path.DirectorySeparatorChar)))
            .Replace("\r\n", "\n");

    /// <summary>Reads a file under <c>Godot/</c> given a <c>res://...</c> or Godot-relative path.</summary>
    public static string ReadGodotFile(string path)
    {
        string relative = path.StartsWith("res://", StringComparison.Ordinal)
            ? path["res://".Length..]
            : path;
        return ReadRepoFile(Path.Combine("Godot", relative));
    }

    private static string LocateRepoRoot([CallerFilePath] string callerPath = "")
    {
        string? probe = string.IsNullOrEmpty(callerPath) ? AppContext.BaseDirectory : Path.GetDirectoryName(callerPath);
        for (int i = 0; i < 12 && probe is not null; i++)
        {
            if (File.Exists(Path.Combine(probe, "Godot", "project.godot")))
            {
                return probe;
            }
            probe = Path.GetDirectoryName(probe);
        }

        probe = AppContext.BaseDirectory;
        for (int i = 0; i < 12 && probe is not null; i++)
        {
            if (File.Exists(Path.Combine(probe, "Godot", "project.godot")))
            {
                return probe;
            }
            probe = Path.GetDirectoryName(probe);
        }

        throw new DirectoryNotFoundException("Could not locate repository root containing Godot/project.godot.");
    }
}
