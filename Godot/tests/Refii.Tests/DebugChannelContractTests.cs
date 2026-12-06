using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using GdUnit4;
using static GdUnit4.Assertions;

namespace Refii.Tests;

/// <summary>
/// The refii-live MCP (`tools/refii_mcp`) and the in-game debug channel (GameDebugServer partials and
/// the titles' own ops) agree: every op the MCP sends is one the game answers, every op the "unknown
/// op" reply advertises is answered, and every `refii_render` lever the MCP advertises is read.
/// </summary>
[TestSuite]
public sealed class DebugChannelContractTests
{
    private static string ServerSource() =>
        RepoSourceHelper.ReadGodotPartials("src/game", "GameDebugServer");

    private static HashSet<string> AnsweredOps()
    {
        string titles = RepoSourceHelper.ReadGodotFile("src/Titles/Fable3/Fable3Title.cs") + "\n" +
            RepoSourceHelper.ReadGodotFile("src/Titles/Fable2/game/Fable2Debug.cs");
        var ops = new HashSet<string>(System.StringComparer.Ordinal);
        foreach (Match match in Regex.Matches(ServerSource() + "\n" + titles, "case \"([\\w-]+)\":"))
        {
            ops.Add(match.Groups[1].Value);
        }

        foreach (Match match in Regex.Matches(titles, "\"([\\w-]+)\" =>"))
        {
            ops.Add(match.Groups[1].Value);
        }

        return ops;
    }

    private static IEnumerable<(string File, string Text)> McpSources()
    {
        string dir = Path.Combine(RepoSourceHelper.RepoRoot, "tools", "refii_mcp");
        return Directory.GetFiles(dir, "*.py", SearchOption.AllDirectories)
            .Where(path => !path.Contains(Path.DirectorySeparatorChar + "tests" + Path.DirectorySeparatorChar))
            .OrderBy(path => path, System.StringComparer.Ordinal)
            .Select(path => (Path.GetFileName(path), File.ReadAllText(path)));
    }

    [TestCase]
    public void EveryOpTheMcpSendsIsAnswered()
    {
        HashSet<string> answered = AnsweredOps();
        var sent = new List<string>();
        foreach ((string file, string text) in McpSources())
        {
            foreach (Match match in Regex.Matches(text, "\"op\":\\s*\"([\\w-]+)\""))
            {
                sent.Add($"{file}:{match.Groups[1].Value}");
            }
        }

        AssertThat(sent.Count).IsGreater(40);
        AssertThat(sent.Where(entry => !answered.Contains(entry[(entry.IndexOf(':') + 1)..])).ToList()).IsEmpty();
    }

    [TestCase]
    public void EveryAdvertisedOpIsAnswered()
    {
        string source = ServerSource();
        Match list = Regex.Match(source, "\\[\"ops\"\\] = new\\[\\]\\s*\\{(?<body>[^}]*)\\}");
        AssertThat(list.Success).IsTrue();
        HashSet<string> answered = AnsweredOps();
        List<string> advertised = Regex.Matches(list.Groups["body"].Value, "\"([\\w-]+)\"")
            .Select(match => match.Groups[1].Value)
            .ToList();
        AssertThat(advertised.Count).IsGreater(30);
        AssertThat(advertised.Where(op => !answered.Contains(op)).ToList()).IsEmpty();
    }

    [TestCase]
    public void EveryRenderLeverTheMcpAdvertisesIsRead()
    {
        string hostperf = File.ReadAllText(Path.Combine(RepoSourceHelper.RepoRoot, "tools", "refii_mcp", "tools", "hostperf.py"));
        int start = hostperf.IndexOf("_RENDER_LEVERS = {", System.StringComparison.Ordinal);
        AssertThat(start).IsGreaterEqual(0);
        string block = hostperf[start..hostperf.IndexOf("\n}\n", start, System.StringComparison.Ordinal)];
        List<string> levers = Regex.Matches(block, "^    \"(\\w+)\":", RegexOptions.Multiline)
            .Select(match => match.Groups[1].Value)
            .ToList();

        string server = ServerSource() + "\n" + RepoSourceHelper.ReadGodotFile("src/Engine/core/Engine_ShaderCeiling.cs");
        int render = server.IndexOf("case \"render\":", System.StringComparison.Ordinal);
        int culling = server.IndexOf("case \"culling\":", System.StringComparison.Ordinal);
        AssertThat(render).IsGreaterEqual(0);
        string renderBody = culling > render ? server[render..culling] : server[render..];
        string ceiling = RepoSourceHelper.ReadGodotFile("src/Engine/core/Engine_ShaderCeiling.cs");

        AssertThat(levers.Count).IsGreater(20);
        AssertThat(levers
            .Where(lever => !renderBody.Contains($"\"{lever}\"", System.StringComparison.Ordinal) &&
                !ceiling.Contains($"\"{lever}\"", System.StringComparison.Ordinal))
            .ToList()).IsEmpty();
    }
}
