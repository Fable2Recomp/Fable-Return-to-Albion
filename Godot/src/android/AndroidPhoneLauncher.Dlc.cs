using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Godot;
using Refii.Core;
using Refii.Launcher.Core;

namespace Refii.AndroidRuntime;

/// <summary>
/// The Install tab's DLC section: add Xbox 360 Marketplace DLC packages to the installed game and
/// remove them, as the desktop launcher's Manage DLC does, through <see cref="AndroidDlc"/>.
/// </summary>
/// <remarks>
/// Offered only for a title with recognised packages (Fable III) once a game is installed: the
/// packages go beside that install's data folder. Adding and removing run on a worker, like the
/// installation, and the other installer actions wait for them (<see cref="Busy"/>).
/// </remarks>
public partial class AndroidPhoneLauncher
{
    private Button? _addDlc;
    private Label? _dlcHeading;
    private VBoxContainer? _dlcList;

    /// <summary>What <see cref="_dlcList"/> shows now, so a refresh that changes nothing leaves its controls alone.</summary>
    private string _dlcListShown = "";

    /// <summary>The DLC add or remove under way; its result is the line the status shows.</summary>
    private Task<string>? _dlcTask;

    /// <summary>The package whose Remove button was tapped once; a second tap removes it.</summary>
    private string? _confirmRemove;

    /// <summary>Whether the active title has DLC to manage on this phone.</summary>
    private static bool OffersDlc => AndroidDlc.Offered(Engine_Title.Active);

    /// <summary>
    /// The data folder DLC goes beside: a freshly compiled install's, even before its first Play activates
    /// it, otherwise the active install's. Null with neither.
    /// </summary>
    private string? DlcGameRoot => _result != null && _selected.Length > 0 ? _selected : _runtime?.GameRoot;

    /// <summary>Adds the DLC heading, the add button and the installed-package list below the installer actions.</summary>
    /// <param name="box">The installer's layout.</param>
    private void AddDlcControls(VBoxContainer box)
    {
        if (!OffersDlc) return;
        _dlcHeading = new Label { Text = Engine_Title.Active.Name + " DLC", ThemeTypeVariation = "HeaderSmall" };
        box.AddChild(_dlcHeading);
        _addDlc = Button(box, "Add DLC packages (Xbox 360 STFS files)", PickDlc);
        _dlcList = new VBoxContainer();
        box.AddChild(_dlcList);
        try
        {
            int removed = AndroidDlc.CleanupIncoming(_user);
            if (removed > 0) GD.Print($"[dlc] removed {removed} unfinished package copy/copies");
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            GD.PushWarning("[dlc] cleanup stopped: " + error.Message);
        }
    }

    /// <summary>Enables the DLC actions only with an installed game and nothing else running, and lists its packages.</summary>
    private void UpdateDlcControls()
    {
        if (_addDlc == null || _dlcList == null) return;
        bool idle = !Busy && !_transferring;
        string? gameRoot = DlcGameRoot;
        _addDlc.Disabled = !idle || gameRoot == null;

        string? note = null;
        IReadOnlyList<DlcPackage.InstalledDlc> installed = Array.Empty<DlcPackage.InstalledDlc>();
        if (gameRoot == null) note = "Install the game first; DLC is added to the installed game.";
        else
        {
            try { installed = AndroidDlc.Installed(Engine_Title.Active, gameRoot); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                note = "Installed DLC could not be read: " + error.Message;
            }

            if (note == null && installed.Count == 0) note = "No DLC installed.";
        }

        string shown = note ?? string.Join("\n", installed.Select(dlc => dlc.CanonicalId + (_confirmRemove == dlc.CanonicalId ? "?" : "")));
        if (shown == _dlcListShown)
        {
            foreach (Node child in _dlcList.GetChildren())
                if (child is Button button) button.Disabled = !idle;
            return;
        }

        _dlcListShown = shown;
        foreach (Node child in _dlcList.GetChildren())
        {
            _dlcList.RemoveChild(child);
            child.QueueFree();
        }

        if (note != null)
        {
            var label = new Label { Text = note, AutowrapMode = TextServer.AutowrapMode.WordSmart };
            _dlcList.AddChild(label);
            StyleLikeSiblings(label);
            return;
        }

        foreach (DlcPackage.InstalledDlc dlc in installed)
        {
            string id = dlc.CanonicalId, name = dlc.DisplayName;
            Button remove = Button(_dlcList, _confirmRemove == id ? "Tap again to remove " + name : "Remove " + name,
                () => RemoveDlc(id, name));
            remove.Disabled = !idle;
            StyleLikeSiblings(remove);
        }
    }

    /// <summary>
    /// Gives a control added to the list after the panel was laid out the text size and colour the
    /// launcher gave the controls around it (the hosted launcher styles the panel's controls as it lays it
    /// out, so a control added later would otherwise keep the default theme's).
    /// </summary>
    /// <param name="control">A label or button just added to <see cref="_dlcList"/>.</param>
    private void StyleLikeSiblings(Control control)
    {
        if (_addDlc == null) return;
        if (_addDlc.HasThemeFontSizeOverride("font_size"))
            control.AddThemeFontSizeOverride("font_size", _addDlc.GetThemeFontSize("font_size"));
        if (control is Label && _status != null && _status.HasThemeColorOverride("font_color"))
            control.AddThemeColorOverride("font_color", _status.GetThemeColor("font_color"));
    }

    /// <summary>Opens Android's document picker for one or more packages, then installs them on a worker.</summary>
    private void PickDlc()
    {
        if (Busy || _transferring || DlcGameRoot == null) return;
        _confirmRemove = null;
        var error = DisplayServer.FileDialogShow("Add " + Engine_Title.Active.Name + " DLC", "", "", false,
            DisplayServer.FileDialogMode.OpenFiles,
            // Marketplace packages have no extension or MIME type: show every document and check its contents.
            new[] { "*;Xbox 360 DLC package;*/*" },
            Callable.From<bool, string[], int>((selected, paths, _) =>
            {
                if (!selected || paths.Length == 0) return;
                string[] uris = (string[])paths.Clone();
                Callable.From(() => StartDlcInstall(uris)).CallDeferred();
            }));
        if (error != Error.Ok) _message = "The Android document picker could not open: " + error;
    }

    /// <summary>Installs the picked packages one after another into the installed game.</summary>
    /// <param name="uris">The picked documents' addresses.</param>
    private void StartDlcInstall(string[] uris)
    {
        if (Busy || _transferring || DlcGameRoot is not { } gameRoot) return;
        Engine_Title title = Engine_Title.Active;
        string scratch = _user;
        ulong limit = AndroidDlc.CopyLimit(title);
        _cancellation = new CancellationTokenSource();
        CancellationToken token = _cancellation.Token;
        DisplayServer.ScreenSetKeepOn(true);
        _dlcTask = Task.Run(() =>
        {
            var installed = new List<string>();
            var failed = new List<string>();
            for (int i = 0; i < uris.Length; i++)
            {
                token.ThrowIfCancellationRequested();
                string uri = uris[i], count = uris.Length > 1 ? $" {i + 1} of {uris.Length}" : "";
                try
                {
                    SupportedDlc.KnownDlc dlc = AndroidDlc.Install(title, gameRoot, scratch,
                        target => AndroidInstallState.CopyDocument(uri, target, limit,
                            "This file isn't a recognised " + title.Name + " DLC package.",
                            (position, length) => _message = $"Copying DLC package{count}: {position * 100 / length}%", token),
                        line => _message = AndroidDlc.WithCount(line, count), token);
                    installed.Add(dlc.DisplayName);
                }
                catch (OperationCanceledException) { throw; }
                catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException)
                {
                    failed.Add(error.Message);
                }
            }

            string done = installed.Count > 0 ? "Installed " + string.Join(", ", installed) + "." : "";
            string notDone = failed.Count > 0 ? "Not installed: " + string.Join(" ", failed) : "";
            return (done + " " + notDone).Trim();
        }, token);
        UpdateButtons();
    }

    /// <summary>Removes an installed package after a second tap on its button.</summary>
    /// <param name="canonicalId">The package's canonical id.</param>
    /// <param name="name">Its display name, for the status.</param>
    private void RemoveDlc(string canonicalId, string name)
    {
        if (Busy || _transferring || DlcGameRoot is not { } gameRoot) return;
        if (_confirmRemove != canonicalId)
        {
            _confirmRemove = canonicalId;
            UpdateButtons();
            return;
        }

        _confirmRemove = null;
        _message = "Removing " + name + "...";
        _dlcTask = Task.Run(() => AndroidDlc.Remove(gameRoot, canonicalId, out string error)
            ? "Removed " + name + "."
            : "Could not remove " + name + ": " + error);
        UpdateButtons();
    }

    /// <summary>Shows the finished add or remove and lists the packages again.</summary>
    private void FinishDlc()
    {
        Task<string> task = _dlcTask!;
        _dlcTask = null;
        DisplayServer.ScreenSetKeepOn(_keepScreenOn);
        try { _message = task.GetAwaiter().GetResult(); }
        catch (OperationCanceledException) { _message = "DLC installation cancelled."; }
        catch (Exception error) { _message = "DLC installation stopped: " + error.Message; }
        _cancellation?.Dispose();
        _cancellation = null;
        UpdateButtons();
    }
}
