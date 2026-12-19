using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using Refii.Core;
using Refii.Launcher.Core;

namespace Refii.AndroidRuntime;

/// <summary>
/// Xbox 360 Marketplace DLC on a phone, through the same verified install as the desktop launcher
/// (<see cref="DlcPackage.TryInstall"/>: full payload hash, staged extraction, unlocked header).
/// </summary>
/// <remarks>
/// WHERE THE PACKAGES GO. The game reads DLC from <see cref="Engine_GameData.DlcRootFor"/> beside
/// its data folder: <see cref="Refii.Host.HostBridge"/> passes it as <c>--dlc_data_root</c> and
/// the BNK filesystem indexes it. On a phone the data folder is the active install's
/// <c>phone-installs/install-&lt;id&gt;/game</c>, so DLC lives in that install's <c>dlc</c> folder.
/// <para>WHY A COPY FIRST. The Android document picker returns a <c>content://</c> address, and
/// the shared STFS reader takes a file path, so each package is streamed into private storage
/// (<see cref="AndroidInstallState.CopyDocument"/>), installed from there and deleted.</para>
/// <para>WHY <see cref="CarryOver"/>. A new install replaces the old <c>install-&lt;id&gt;</c>
/// folder, which <see cref="AndroidInstallState.PruneUnused"/> then deletes with its <c>dlc</c>
/// folder inside. Moving the folder into the new install before that keeps the player's DLC.</para>
/// </remarks>
public static class AndroidDlc
{
    /// <summary>The prefix of a package's temporary private copy, so a leftover from a killed app can be found.</summary>
    public const string IncomingPrefix = "dlc-incoming-";

    /// <summary>Whether <paramref name="title"/> has DLC the launcher can install.</summary>
    public static bool Offered(Engine_Title title) => SupportedDlc.HasKnownDlc(title);

    /// <summary>The DLC folder the game reads for an install whose data folder is <paramref name="gameRoot"/>.</summary>
    public static string Root(string gameRoot) => Engine_GameData.DlcRootFor(gameRoot);

    /// <summary>
    /// The largest package <paramref name="title"/> recognises: the copy's size limit, so the private
    /// copy stops at once on a file that can't be one of them. Zero when the title has none.
    /// </summary>
    public static ulong CopyLimit(Engine_Title title)
    {
        IReadOnlyList<SupportedDlc.KnownDlc> known = SupportedDlc.ForTitle(title);
        return known.Count == 0 ? 0UL : (ulong)known.Max(dlc => dlc.ExpectedFileSize);
    }

    /// <summary>The packages installed for an install whose data folder is <paramref name="gameRoot"/>.</summary>
    public static IReadOnlyList<DlcPackage.InstalledDlc> Installed(Engine_Title title, string gameRoot) =>
        DlcPackage.ListInstalled(title, Root(gameRoot));

    /// <summary>
    /// Copies one picked package into private storage, installs it beside <paramref name="gameRoot"/>
    /// and deletes the copy, whether or not it installed.
    /// </summary>
    /// <param name="title">The title the package must belong to.</param>
    /// <param name="gameRoot">The active install's data folder.</param>
    /// <param name="scratch">A private folder for the temporary copy.</param>
    /// <param name="copy">Writes the picked document to the path it is given (the SAF copy on a phone; a file copy in tests).</param>
    /// <param name="progress">Receives the install's progress lines.</param>
    /// <param name="cancellation">Stops the copy or the install between blocks.</param>
    /// <returns>The installed package.</returns>
    /// <exception cref="InvalidDataException">The file isn't a recognised package for <paramref name="title"/>, or it didn't install.</exception>
    public static SupportedDlc.KnownDlc Install(
        Engine_Title title,
        string gameRoot,
        string scratch,
        Action<string> copy,
        Action<string> progress,
        CancellationToken cancellation)
    {
        ArgumentNullException.ThrowIfNull(copy);
        ArgumentNullException.ThrowIfNull(progress);
        Directory.CreateDirectory(scratch);
        string temp = Path.Combine(scratch, IncomingPrefix + Guid.NewGuid().ToString("N"));
        try
        {
            copy(temp);
            cancellation.ThrowIfCancellationRequested();
            string dlcRoot = Root(gameRoot);
            DlcPackage.CleanupOrphanedStaging(dlcRoot);
            if (!DlcPackage.TryInstall(title, temp, dlcRoot, out SupportedDlc.KnownDlc? installed, out string error,
                    (fraction, line) => progress(ProgressLine(line, Path.GetFileName(temp), fraction)), cancellation) || installed is null)
                throw new InvalidDataException(error.Length > 0 ? error : "The package did not install.");
            return installed;
        }
        finally
        {
            if (File.Exists(temp)) File.Delete(temp);
        }
    }

    /// <summary>
    /// An install progress line for the player: the private copy's file name, which means nothing to them,
    /// becomes "DLC package", and the percentage follows.
    /// </summary>
    /// <param name="line">The shared installer's line, such as "Verifying &lt;file&gt;".</param>
    /// <param name="copyName">The private copy's file name.</param>
    /// <param name="fraction">How far the install is, 0 to 1.</param>
    /// <returns>The line to show, such as "Verifying DLC package: 12%".</returns>
    public static string ProgressLine(string line, string copyName, float fraction) =>
        $"{(copyName.Length > 0 ? line.Replace(copyName, "DLC package", StringComparison.Ordinal) : line)}: {(int)(fraction * 100)}%";

    /// <summary>
    /// Puts "<paramref name="count"/>" (" 2 of 4", or empty for one package) before a line's percentage, so
    /// "Verifying DLC package: 12%" reads "Verifying DLC package 2 of 4: 12%".
    /// </summary>
    /// <param name="line">A progress line, with or without a ": n%" ending.</param>
    /// <param name="count">Which package of how many, with a leading space; empty for a single package.</param>
    /// <returns>The line with the count in place.</returns>
    public static string WithCount(string line, string count)
    {
        int colon = line.LastIndexOf(": ", StringComparison.Ordinal);
        return colon < 0 ? line + count : line[..colon] + count + line[colon..];
    }

    /// <summary>Removes an installed package beside <paramref name="gameRoot"/>.</summary>
    /// <param name="gameRoot">The active install's data folder.</param>
    /// <param name="canonicalId">The package's canonical id (<see cref="DlcPackage.InstalledDlc.CanonicalId"/>).</param>
    /// <param name="error">Why it could not be removed.</param>
    /// <returns>Whether it was removed.</returns>
    public static bool Remove(string gameRoot, string canonicalId, out string error) =>
        DlcPackage.TryRemove(Root(gameRoot), canonicalId, out error);

    /// <summary>
    /// Moves the previous install's DLC packages into a replacing install, before the previous install is
    /// pruned. A package the new install already has (added after it compiled, before its first Play) is
    /// kept as it is; the previous install's copy is left to be pruned with it.
    /// </summary>
    /// <param name="previousGameRoot">The data folder of the install being replaced, or null on a first install.</param>
    /// <param name="newGameRoot">The data folder of the install being activated.</param>
    /// <returns>Whether any package was moved.</returns>
    public static bool CarryOver(string? previousGameRoot, string newGameRoot)
    {
        if (string.IsNullOrEmpty(previousGameRoot)) return false;
        string from = Root(previousGameRoot), to = Root(newGameRoot);
        if (from.Length == 0 || to.Length == 0 || string.Equals(Path.GetFullPath(from), Path.GetFullPath(to), StringComparison.Ordinal))
            return false;
        if (!Directory.Exists(from)) return false;
        AndroidInstallState.RejectLinks(from);
        if (!Directory.Exists(to))
        {
            Directory.CreateDirectory(Path.GetDirectoryName(to)!);
            Directory.Move(from, to);
            return true;
        }

        bool moved = false;
        foreach (string package in Directory.EnumerateDirectories(from))
        {
            string id = Path.GetFileName(package);
            // The same folders DlcPackage.ListInstalled skips: headers, unfinished staging, hidden.
            if (string.Equals(id, DlcPackage.HeadersDirectoryName, StringComparison.OrdinalIgnoreCase) ||
                id.StartsWith(DlcPackage.StagingPrefix, StringComparison.OrdinalIgnoreCase) || id.StartsWith('.'))
                continue;
            string target = Path.Combine(to, id);
            if (Directory.Exists(target)) continue;
            Directory.Move(package, target);
            string header = Path.Combine(from, DlcPackage.HeadersDirectoryName, id + ".header");
            string targetHeader = Path.Combine(to, DlcPackage.HeadersDirectoryName, id + ".header");
            if (File.Exists(header) && !File.Exists(targetHeader))
            {
                Directory.CreateDirectory(Path.GetDirectoryName(targetHeader)!);
                File.Move(header, targetHeader);
            }

            moved = true;
        }

        return moved;
    }

    /// <summary>Deletes temporary package copies a killed app left in <paramref name="scratch"/>.</summary>
    /// <param name="scratch">The private folder <see cref="Install"/> copies into.</param>
    /// <returns>How many were deleted.</returns>
    public static int CleanupIncoming(string scratch)
    {
        if (!Directory.Exists(scratch)) return 0;
        int removed = 0;
        foreach (string file in Directory.EnumerateFiles(scratch, IncomingPrefix + "*"))
        {
            AndroidInstallState.RejectLinks(file);
            File.Delete(file);
            removed++;
        }

        return removed;
    }
}
