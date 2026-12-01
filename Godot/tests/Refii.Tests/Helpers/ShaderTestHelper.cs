using System;
using System.Collections.Generic;
using System.Text.RegularExpressions;
using Refii.Models;

namespace Refii.Tests;

/// <summary>Loads and preprocesses shader files with Godot include/guard expansion for static shader tests.</summary>
internal static class ShaderTestHelper
{
    private static readonly Regex IncludeGuardPattern = new(
        @"^\s*#ifndef\s+(\w+)\s*\n\s*#define\s+\1\b",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly Regex IncludeDirectivePattern = new(
        @"^[ \t]*#include\s+""res://([^""]+)""[ \t]*$",
        RegexOptions.Compiled | RegexOptions.Multiline | RegexOptions.CultureInvariant);

    /// <summary>Reads raw shader text, composing lite variants through <see cref="Engine_ShaderVariant.Compose"/>.</summary>
    public static string ReadShader(string resPath) => Engine_ShaderVariant.IsBuild(resPath)
        ? Engine_ShaderVariant.Compose(RepoSourceHelper.ReadGodotFile(Engine_ShaderVariant.FullPathOf(resPath)), resPath)
        : RepoSourceHelper.ReadGodotFile(resPath);

    /// <summary>Recursively expands <c>#include "res://..."</c> directives while honoring <c>#ifndef</c>/<c>#define</c> guards.</summary>
    public static string ExpandIncludes(string godotRelativePath)
    {
        var stack = new HashSet<string>(StringComparer.Ordinal);
        var guards = new HashSet<string>(StringComparer.Ordinal);
        return ExpandRecursive(NormalizeRes(godotRelativePath), stack, guards);
    }

    private static string ExpandRecursive(string godotRelativePath, HashSet<string> stack, HashSet<string> guards)
    {
        if (!stack.Add(godotRelativePath))
        {
            throw new InvalidOperationException("Recursive shader include: " + godotRelativePath);
        }

        try
        {
            string text = RepoSourceHelper.ReadGodotFile(godotRelativePath);
            Match guard = IncludeGuardPattern.Match(text);
            if (guard.Success && !guards.Add(guard.Groups[1].Value))
            {
                return string.Empty;
            }

            return IncludeDirectivePattern.Replace(
                text,
                match => ExpandRecursive(NormalizeRes(match.Groups[1].Value), stack, guards));
        }
        finally
        {
            stack.Remove(godotRelativePath);
        }
    }

    private static string NormalizeRes(string path) =>
        (path.StartsWith("res://", StringComparison.Ordinal) ? path["res://".Length..] : path).Replace('\\', '/');
}
