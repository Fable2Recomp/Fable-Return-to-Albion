namespace Refii.Tests;

using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;

/// <summary>
/// Runs Lua text in the game's own interpreter (Lua 5.1.2 with <c>continue</c> and 4-byte float
/// numbers), the <c>refii-lua32</c> tool of the native build. A test gives stand-ins for the game's
/// tables, the port's Lua, and then <c>assert</c>s what it did.
/// </summary>
internal static class LuaRun
{
	/// <summary>True when the text ran to its end, and where the tool is not built; a Linux source tree
	/// always builds it, so there its absence is a failure.</summary>
	public static bool Passes(string lua, string name, out string error)
	{
		error = string.Empty;
		string? tool = Tool(out string looked);
		if (tool == null)
		{
			error = $"no refii-lua32 in this source tree ({looked})";
			return looked.Length == 0 || !OperatingSystem.IsLinux();
		}

		var start = new ProcessStartInfo(tool)
		{
			RedirectStandardInput = true,
			RedirectStandardOutput = true,
			RedirectStandardError = true,
			UseShellExecute = false,
		};
		start.ArgumentList.Add(name);
		using Process process = Process.Start(start)!;
		var output = process.StandardOutput.ReadToEndAsync();
		var stderr = process.StandardError.ReadToEndAsync();
		byte[] utf8 = Encoding.UTF8.GetBytes(lua);
		process.StandardInput.BaseStream.Write(utf8, 0, utf8.Length);
		process.StandardInput.Close();
		process.WaitForExit();
		error = (stderr.Result + output.Result).Trim();
		return process.ExitCode == 0;
	}

	private static string? Tool(out string looked)
	{
		looked = string.Empty;
		string file = OperatingSystem.IsWindows() ? "refii-lua32.exe" : "refii-lua32";
		for (string? at = AppContext.BaseDirectory; at != null; at = Path.GetDirectoryName(at))
		{
			if (!File.Exists(Path.Combine(at, "Fable2", "src", "lua", "CMakeLists.txt")))
			{
				continue;
			}

			string builds = Path.Combine(at, "out", "build");
			looked = Path.Combine(builds, "*", "tools", file);
			return Directory.Exists(builds)
				? Directory.GetDirectories(builds)
					.SelectMany(d => new[] { Path.Combine(d, "tools", file), Path.Combine(d, "Release", "tools", file) }).Where(File.Exists)
					.OrderByDescending(File.GetLastWriteTimeUtc).FirstOrDefault()
				: null;
		}

		return null;
	}
}
