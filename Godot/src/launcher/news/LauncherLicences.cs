using System;
using System.Collections.Generic;
using Godot;
using Refii.Core;
using Refii.Launcher.Core;

namespace Refii.Launcher;

/// <summary>
/// The info drawer's Licences page: the project's LICENSE and THIRD_PARTY_NOTICES.txt, as shipped
/// beside the binary (<see cref="Engine_AppRoot.ShippedRoot"/>) or, on Android, inside the APK.
/// </summary>
/// <remarks>
/// THE FILE IS SHOWN IN PAGES. It is 900 KB, which the drawer's label takes seconds to lay out: the
/// index lists the components, and a component opens its own text.
/// </remarks>
public static class LauncherLicences
{
	/// <summary>The page number of the index.</summary>
	public const int Index = -1;

	/// <summary>One ruled-off part of the notices: its heading, and its text (empty for a bare section heading).</summary>
	public sealed record Page(string Title, string Text, bool IsSection);

	// The rulers tools/licenses/gen_third_party_notices.py writes; no licence text has one this long.
	private static readonly string ComponentRule = new('-', 100);
	private static readonly string SectionRule = new('=', 100);

	private static string? _introduction;
	private static IReadOnlyList<Page> _pages = Array.Empty<Page>();

	/// <summary>Cuts the notices at their rulers; <paramref name="introduction"/> is what precedes the first.</summary>
	public static IReadOnlyList<Page> Split(string notices, out string introduction)
	{
		var pages = new List<Page>();
		string[] lines = notices.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n');
		int at = 0;
		introduction = TakeText(lines, ref at);
		while (at < lines.Length)
		{
			bool section = lines[at++] == SectionRule;
			int title = at;
			while (at < lines.Length && lines[at].Length != 0 && !IsRule(lines[at]))
			{
				at++;
			}

			string heading = string.Join('\n', lines, title, at - title);
			if (section && at < lines.Length && lines[at] == SectionRule)
			{
				at++;
			}

			pages.Add(new Page(heading, TakeText(lines, ref at), section));
		}

		return pages;
	}

	/// <summary>Writes the index, or the page <paramref name="open"/>; its links carry a page number.</summary>
	public static void Write(RichTextLabel body, int open)
	{
		if (_introduction is null)
		{
			_pages = Split(Read("THIRD_PARTY_NOTICES.txt"), out string introduction);
			_introduction = introduction;
		}

		body.Text = string.Empty;
		body.Clear();
		body.PushFontSize(LauncherScale.Font(11));
		if (open >= 0 && open < _pages.Count)
		{
			WriteLink(body, "Back to the list", Index);
			WriteHeading(body, _pages[open].Title);
			body.AddText(_pages[open].Text);
			body.PopAll();
			return;
		}

		body.AddText(Read("LICENSE"));
		body.AddText("\n\n");
		body.AddText(_introduction);
		body.AddText("\n\n");
		for (int i = 0; i < _pages.Count; i++)
		{
			if (_pages[i].IsSection)
			{
				WriteHeading(body, _pages[i].Title);
			}

			if (_pages[i].Text.Length != 0)
			{
				WriteLink(body, _pages[i].IsSection ? "Overview" : _pages[i].Title, i);
			}
		}

		body.PopAll();
	}

	private static string Read(string name)
	{
		// Beside the binary; in the APK; in the repository, when run from the editor.
		foreach (string path in new[] { Engine_AppRoot.ShippedRoot + "/" + name, "res://" + name, "res://../" + name })
		{
			if (FileAccess.FileExists(path))
			{
				return FileAccess.GetFileAsString(path).Trim();
			}
		}

		return name + " is missing from this installation.";
	}

	private static bool IsRule(string line) => line == ComponentRule || line == SectionRule;

	private static string TakeText(string[] lines, ref int at)
	{
		int first = at;
		while (at < lines.Length && !IsRule(lines[at]))
		{
			at++;
		}

		return string.Join('\n', lines, first, at - first).Trim('\n');
	}

	private static void WriteHeading(RichTextLabel body, string text)
	{
		body.Newline();
		body.PushColor(LauncherTokens.Walnut);
		body.PushFontSize(LauncherScale.Font(LauncherTokens.BodySize + 1));
		body.AddText(text);
		body.Pop();
		body.Pop();
		body.AddText("\n\n");
	}

	private static void WriteLink(RichTextLabel body, string text, int page)
	{
		body.PushMeta(page);
		body.PushColor(LauncherTokens.GoldInk);
		body.AddText(text);
		body.Pop();
		body.Pop();
		body.Newline();
	}
}
