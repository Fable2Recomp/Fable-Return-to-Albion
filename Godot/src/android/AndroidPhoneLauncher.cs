using Godot;
using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Refii.Core;
using Refii.Launcher.Core;

namespace Refii.AndroidRuntime;

/// <summary>Self-contained Android disc/update installer and compiler for the user's own game.</summary>
/// <remarks>Compilation is isolated from the active runtime. Selecting documents makes
/// private copies through SAF; playing the newly compiled game is the only action that activates
/// new output. Fresh disc assets use a separate private installation; original documents and saves
/// are preserved. The installer itself sends no guest input.</remarks>
public partial class AndroidPhoneLauncher : Control
{
    /// <summary>The app's data directory, and the active title's own folder in it (AndroidRuntimeOptions.TitleDirectory).</summary>
    private string _app = "", _user = "";
    private string _selected = "", _bundle = "", _native = "", _message = "";
    private Label? _status;
    private Button? _compile, _pick, _update, _play, _playCompiled, _cancel, _exportBoth, _exportSaves, _importSave;
    private Task<AndroidPhoneCompiler.Result>? _task;
    /// <summary>The baked lamp shadow sweep Play runs first (<see cref="Refii.Lighting.Engine_BakePolicy"/>).</summary>
    private Task<Refii.Lighting.Engine_LevelShadowPrebuild.Progress>? _bakeTask;
    /// <summary>The sweep finished, stopped or failed since the launcher opened; Play goes straight to the game.</summary>
    private bool _bakeSettled;
    /// <summary>Removes the sweep's listeners on the assets' mount.</summary>
    private Action? _detachBakeMount;
    /// <summary>Whether a compile, a bake or a DLC change owns the worker.</summary>
    private bool Busy => _task != null || _bakeTask != null || _dlcTask != null;
    private CancellationTokenSource? _cancellation;
    private AndroidPhoneCompiler.Result? _result;
    private AndroidRuntimeOptions? _runtime;
    private bool _keepScreenOn;
    private bool _verificationOnly;
    private string _isoUri = "", _updateUri = "";
    private AndroidGameInstaller.Prepared? _prepared;
    private AndroidInstallJob? _job;

    /// <summary>Uses this control as the original launcher's installation tab.</summary>
    public bool Hosted { get; set; }

    /// <summary>The button that plays the compiled game: the launcher's own when hosted in it.</summary>
    /// <summary>Whether the active title has a title update to install (Fable 3 has none).</summary>
    private static bool TakesUpdate => Engine_Title.Active.SupportsTitleUpdate;

    private string PlayLabel => Hosted ? "Play " + Engine_Title.Active.Name : "Play newly installed game";
    /// <summary>Current background worker status for the shared launcher's progress display.</summary>
    public string Status => !Busy && !_bundleStale && ModsChanged()
        ? "The enabled mods with native code change the game's code. Build it again to play." : _message;
    /// <summary>Whether an owned installation worker is still running.</summary>
    public bool IsInstalling => Busy;
    /// <summary>Whether a completed installation or previous runtime is available to play.</summary>
    public bool HasPlayableInstall => _result != null || _runtime != null;
    /// <summary>Whether the playable module must be built again before it is played: it was built from another
    /// APK's compiler bundle (<see cref="IsStale"/>), or with other hard mods than are enabled now
    /// (<see cref="ModsChanged"/>). The launcher's button offers Build Game Code, as on desktop.</summary>
    public bool NeedsBuild => _bundleStale || ModsChanged();

    private bool _bundleStale;
    private string _modsNow = "";
    private ulong _modsCheckedAt;
    private bool _modsCheckedOnce;

    /// <summary>Whether the enabled, consented hard mods differ from the ones the playable module was built with.
    /// Read again every 2 s at most: it opens each mod's package.</summary>
    private bool ModsChanged()
    {
        if (_result == null || Busy) return false;
        ulong now = Time.GetTicksMsec();
        if (!_modsCheckedOnce || now - _modsCheckedAt > 2000)
        {
            _modsNow = Refii.Launcher.Recompile.GameCodeBuild.HashNativeMods();
            _modsCheckedAt = now;
            _modsCheckedOnce = true;
        }
        return _modsNow != _result.Mods;
    }

    /// <summary>Starts the game-code build from the shared launcher's Build Game Code button.</summary>
    public void BuildFromLauncher() => StartCompile();
    /// <summary>Physical prepared or active game path shared with the original launcher's automatic runtime settings.</summary>
    public string? InstalledGameRoot => _prepared?.GameRoot ?? _runtime?.GameRoot;

    /// <summary>Runs the platform's verified activation path from the shared launcher's Play button.</summary>
    public void PlayFromLauncher()
    {
        if (Busy) return;
        if (BakeBeforePlaying) StartBake();
        else StartGame();
    }

    private void StartGame()
    {
        if (_result != null) PlayCompiled();
        else PlayInstalled();
    }

    /// <summary>Whether the launcher's Baked lamp shadows choice has a sweep to run before the game starts.</summary>
    private bool BakeBeforePlaying => InstalledGameRoot != null && Refii.Lighting.Engine_BakePolicy.ShouldBake(
        Refii.Lighting.Engine_BakePolicy.BakesBeforePlaying(Refii.Launcher.Core.RuntimeConfig.ReadValues(
            Path.Combine(_app, "runtime", Engine_Title.Active.ConfigFileName))),
        Engine_Title.Active, _bakeSettled);

    /// <summary>Runs the shadow sweep under the installation's foreground service, which keeps it alive with the
    /// screen off; the game starts when it finishes. A problem starting it never stands between the player and the game.</summary>
    private void StartBake()
    {
        string game = InstalledGameRoot!;
        try
        {
            long free = new DriveInfo(Path.GetFullPath(_app)).AvailableFreeSpace;
            if (free < Refii.Lighting.Engine_BakePolicy.StorageNeeded)
                throw new IOException($"it needs about {Refii.Lighting.Engine_BakePolicy.StorageNeeded / 1000000000.0:0.#} GB free");
            if (!Engine.HasSingleton("RefiiInstall")) throw new IOException("this APK lacks the Android installation service");
            _cancellation = new CancellationTokenSource();
            CancellationToken token = _cancellation.Token;
            _job = new AndroidInstallJob(_app);
            string serviceError = Engine.GetSingleton("RefiiInstall").Call("begin", _job.Id).AsString();
            if (serviceError.Length > 0) throw new IOException(serviceError);
            var job = _job;
            DisplayServer.ScreenSetKeepOn(true);
            _message = "Checking baked lamp shadows...";
            // The bake reads the game's object database, which the assets' mount connects; the game mounts
            // again when it starts, replacing this one.
            Refii.Assets.Engine_GameAssets assets = Refii.Assets.Engine_GameAssets.Instance
                ?? throw new IOException("the game's asset service is missing");
            var mounted = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
            Refii.Assets.Engine_GameAssets.MountedEventHandler onMounted = _ => mounted.TrySetResult(null);
            Refii.Assets.Engine_GameAssets.MountFailedEventHandler onFailed = reason => mounted.TrySetResult(reason);
            assets.Mounted += onMounted;
            assets.MountFailed += onFailed;
            _detachBakeMount = () => { assets.Mounted -= onMounted; assets.MountFailed -= onFailed; };
            assets.Mount(game);
            _bakeTask = Task.Run(() => job.RunAsync(async protectedToken =>
            {
                string? failure = await mounted.Task.WaitAsync(protectedToken);
                if (failure != null) throw new IOException(failure);
                return Refii.Lighting.Engine_LevelShadowPrebuild.Run(game, progress =>
                {
                    string line = Refii.Lighting.Engine_BakePolicy.Line(progress);
                    _message = line;
                    job.Report(line);
                }, protectedToken);
            }, token));
            UpdateButtons();
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException)
        {
            _detachBakeMount?.Invoke();
            _detachBakeMount = null;
            _job?.Finish();
            _cancellation?.Dispose();
            _cancellation = null;
            _bakeSettled = true;
            _message = "Cannot bake lamp shadows: " + error.Message + ". Press Play to start without them.";
        }
    }

    /// <summary>Ends a finished sweep on the main thread: on to the game, or back to the launcher if it was stopped.</summary>
    private void FinishBake()
    {
        var task = _bakeTask!;
        _bakeTask = null;
        _bakeSettled = true;
        _detachBakeMount?.Invoke();
        _detachBakeMount = null;
        DisplayServer.ScreenSetKeepOn(_keepScreenOn);
        bool play = false;
        try
        {
            Refii.Lighting.Engine_LevelShadowPrebuild.Progress result = task.GetAwaiter().GetResult();
            GD.Print($"[launcher] lamp shadow bake: {result.Built} built, {result.UpToDate} up to date, " +
                $"{result.Failed} failed of {result.Total}");
            if (result.Done < result.Total) _message = Refii.Lighting.Engine_BakePolicy.Stopped(result);
            else play = true;
        }
        catch (OperationCanceledException) { _message = "Baking cancelled. Press Play to start without the rest."; }
        catch (Exception error) { _message = "Baking stopped: " + error.Message + ". Press Play to start without the rest."; }
        _cancellation?.Dispose();
        _cancellation = null;
        UpdateButtons();
        if (play) StartGame();
    }

    /// <summary>Explicitly cancels the owned worker; activity backgrounding is not a cancellation.</summary>
    public void CancelInstallation() => _cancellation?.Cancel();

    /// <summary>Whether an export or an import is under way; the transfer buttons wait for it.</summary>
    private bool _transferring;

    /// <summary>Saves the logs, the saves or both as a zip in the shared Download folder (AndroidLogBundle) and states where, or why not.</summary>
    /// <param name="contents">What the zip holds.</param>
    public async void Export(AndroidLogBundle.Contents contents)
    {
        if (_transferring) return;
        SetTransferring(true);
        _message = "Exporting " + AndroidLogBundle.Noun(contents).ToLowerInvariant() + "...";
        _message = await AndroidLogBundle.ExportAsync(contents);
        SetTransferring(false);
    }

    /// <summary>
    /// Picks an export in Android's document picker and restores its save (AndroidSaveTransfer), after
    /// writing the current save to Download as a backup; states the outcome. Never while an
    /// installation runs, and refused once the game has started.
    /// </summary>
    public void ImportSave()
    {
        if (_transferring || Busy) return;
        var error = DisplayServer.FileDialogShow("Import save", "", "", false, DisplayServer.FileDialogMode.OpenFile,
            // An export is a zip; some file managers report no MIME type for it, so show every document and check its contents.
            new[] { "*.zip;Fable 2 export;*/*" },
            Callable.From<bool, string[], int>((selected, paths, _) =>
            {
                if (!selected || paths.Length != 1) return;
                string uri = paths[0];
                Callable.From(() => RunImport(uri)).CallDeferred();
            }));
        if (error != Error.Ok) _message = "The Android document picker could not open: " + error;
    }

    /// <summary>Imports the picked export on the main thread's schedule, the work itself on a worker.</summary>
    private async void RunImport(string uri)
    {
        if (_transferring || Busy) return;
        SetTransferring(true);
        _message = "Importing the save...";
        _message = await AndroidSaveTransfer.ImportAsync(uri);
        SetTransferring(false);
    }

    /// <summary>Disables the export and import buttons while one runs.</summary>
    private void SetTransferring(bool running)
    {
        _transferring = running;
        foreach (Button? button in new[] { _exportBoth, _exportSaves, _importSave })
            if (button != null && IsInstanceValid(button)) button.Disabled = running;
        if (!running) UpdateButtons();
    }

    /// <summary>Explicit private debug request for an already audited phone-produced module.</summary>
    /// <param name="Module">Prior module beneath the launcher's private build root.</param>
    /// <param name="Sha256">Approved exact module bytes.</param>
    /// <param name="Version">Original executable layout.</param>
    internal sealed record DiagnosticRequest(string Module, string Sha256, string Version);

    /// <summary>Resolves the APK-extracted native directory from a small shipped helper library.</summary>
    [DllImport("librefii_phone_bridge.so", CallingConvention = CallingConvention.Cdecl)]
    private static extern IntPtr refii_phone_native_directory();

    /// <summary>Creates controller-focusable installer actions before any guest initialization.</summary>
    public override void _Ready()
    {
        _app = OS.GetUserDataDir();
        _user = AndroidRuntimeOptions.TitleDirectory(_app);
        Directory.CreateDirectory(_user);
        _keepScreenOn = DisplayServer.ScreenIsKeptOn();
        var margin = new MarginContainer { AnchorRight = 1, AnchorBottom = 1 };
        AddChild(margin);
        foreach (string side in new[] { "left", "top", "right", "bottom" }) margin.AddThemeConstantOverride("margin_" + side, Hosted ? 4 : 32);
        var box = new VBoxContainer();
        margin.AddChild(box);
        box.AddChild(new Label { Text = Engine_Title.Active.Name + " — install on this phone", ThemeTypeVariation = "HeaderLarge" });
        _status = new Label { Text = "Choose your legally ripped Xbox 360 ISO" + (TakesUpdate ? " and its title update" : "") +
            ". Installation can continue while you use other apps.",
            AutowrapMode = TextServer.AutowrapMode.WordSmart, SizeFlagsVertical = SizeFlags.ExpandFill };
        box.AddChild(_status);
        _pick = Button(box, "Choose Xbox 360 ISO", () => Pick(false));
        _update = Button(box, "Choose title update (TU file), optional", () => Pick(true));
        if (!TakesUpdate) _update.Hide();
        _compile = Button(box, "Extract and compile on this phone", StartCompile);
        _cancel = Button(box, "Cancel compilation", () => _cancellation?.Cancel());
        _play = Button(box, "Play installed game", PlayInstalled);
        _playCompiled = Button(box, "Play newly installed game", PlayCompiled);
        _exportBoth = Button(box, "Export logs and saves to Download (for bug reports)", () => Export(AndroidLogBundle.Contents.LogsAndSaves));
        _exportSaves = Button(box, "Export saves to Download (a backup)", () => Export(AndroidLogBundle.Contents.Saves));
        _importSave = Button(box, "Import save from an export", ImportSave);
        AddDlcControls(box);
        if (Hosted) { _play.Hide(); _playCompiled.Hide(); CustomMinimumSize = new Vector2(0, 320); }
        try
        {
            string config = Path.Combine(_user, AndroidRuntimeOptions.FileName);
            if (File.Exists(config))
            {
                _runtime = AndroidRuntimeOptions.Parse(File.ReadAllText(config), _user);
                _selected = _runtime.GameRoot;
            }
            AndroidInstallState.RecoverInterrupted(_user);
            PruneUnused();
            var saved = AndroidInstallState.Load(_user);
            _prepared = saved.Game;
            _result = saved.Compiled;
            if (_prepared != null) _selected = _prepared.GameRoot;
            Engine_NativeLibraries.Install();
            _native = Marshal.PtrToStringUTF8(refii_phone_native_directory()) ?? "";
            if (_native.Contains('!') || !Directory.Exists(_native))
                throw new IOException("The compiler APK must extract its native libraries");
            _message = _result != null ? Engine_Title.Active.Name + " is installed and ready to play." : _selected.Length > 0
                ? "The game files are ready. Choose Extract and compile on this phone to finish installing."
                : (TakesUpdate ? "Choose your ISO, then its TU file." : "Choose your ISO.") + " Original files stay untouched.";
            // AN UPDATE THAT CHANGES THE GAME CODE ASKS FOR A BUILD. The module is compiled on the phone
            // from the APK's bundle (hooks, version configs, headers), so a new APK can leave the
            // installed module behind; played anyway, it ran without the update's native fixes
            // (a co-op crash fix in a game hook did nothing until the module was compiled again).
            // The build starts when the player chooses it, as desktop's Build Game Code does.
            if (HasPlayableInstall && _selected.Length > 0 && _native.Length > 0 && IsStale(_result, ApkBundleIdentity()) && !AdoptIfCurrent())
            {
                _bundleStale = true;
                _message = "This update changes the game's code. Saves are kept.";
            }
        }
        catch (Exception error) { _message = error.Message; }
        UpdateButtons();
        _pick.GrabFocus();
    }

    /// <summary>Whether the playable module was built from another compiler bundle than this APK's.</summary>
    /// <param name="compiled">The completed build the launcher would play, or null when only an older
    /// runtime configuration names one; such a module's bundle is unknown, so it is stale.</param>
    /// <param name="apkBundle">This APK's bundle identity; empty when it ships none, which never asks for a rebuild.</param>
    public static bool IsStale(AndroidPhoneCompiler.Result? compiled, string apkBundle) =>
        apkBundle.Length > 0 && (compiled?.Bundle ?? "") != apkBundle;

    /// <summary>This APK's compiler bundle identity (<see cref="AndroidPhoneCompiler.BundleIdentity"/>), as
    /// <see cref="ExtractBundle"/> names its extraction. Empty when the APK ships no bundle or it cannot be read.</summary>
    internal static string ApkBundleIdentity()
    {
        byte[] bytes = Godot.FileAccess.GetFileAsBytes("res://phonecompiler/data.zip");
        if (bytes.Length == 0) return "";
        using var archive = new ZipArchive(new MemoryStream(bytes), ZipArchiveMode.Read);
        return AndroidPhoneCompiler.BundleIdentity(archive);
    }

    /// <summary>Marks the completed build as this APK's when nothing it was built from has changed
    /// (<see cref="AndroidPhoneCompiler.StillCurrent"/>), so that the update asks for no build.</summary>
    /// <returns>Whether the module stands.</returns>
    private bool AdoptIfCurrent()
    {
        if (_result == null) return false;
        try
        {
            byte[] bytes = Godot.FileAccess.GetFileAsBytes("res://phonecompiler/data.zip");
            if (bytes.Length == 0) return false;
            using var archive = new ZipArchive(new MemoryStream(bytes), ZipArchiveMode.Read);
            if (archive.GetEntry("bundle.json") is not { } entry) return false;
            using var reader = new StreamReader(entry.Open());
            var manifest = JsonSerializer.Deserialize(reader.ReadToEnd(), AndroidJsonContext.Default.BundleManifest);
            if (manifest == null || !AndroidPhoneCompiler.StillCurrent(_result, manifest, _native, Engine_Title.Active)) return false;
            _result = _result with { Bundle = AndroidPhoneCompiler.BundleIdentity(archive) };
            AndroidInstallState.Save(_user, new(_prepared, _result));
            GD.Print("[install] this APK's bundle builds the same module; no build needed");
            return true;
        }
        catch (Exception error) when (error is IOException or InvalidDataException or JsonException or UnauthorizedAccessException)
        {
            GD.PushWarning("[install] could not compare this APK's bundle: " + error.Message);
            return false;
        }
    }

    /// <summary>Shows worker progress on the main thread and restores normal idle screen behavior after completion.</summary>
    public override void _Process(double delta)
    {
        if (_task?.IsCompleted == true)
        {
            var task = _task;
            _task = null;
            DisplayServer.ScreenSetKeepOn(_keepScreenOn);
            try { _result = task.GetAwaiter().GetResult(); _bundleStale = false; _modsCheckedOnce = false; _message = _verificationOnly
                ? $"The game code already built on this phone checks out. Select {PlayLabel}."
                : $"Installation compiled and verified. Temporary copies and build files removed. Select {PlayLabel}."; }
            catch (OperationCanceledException) { _message = "Compilation cancelled. Your installed game is preserved."; }
            catch (Exception error) { _message = "Compilation stopped: " + error.Message; }
            _cancellation?.Dispose();
            _cancellation = null;
            UpdateButtons();
        }
        if (_bakeTask?.IsCompleted == true) FinishBake();
        if (_dlcTask?.IsCompleted == true) FinishDlc();
        if (_status != null) _status.Text = Status;
    }

    /// <summary>Releases the owned worker and restores the screen policy when leaving the launcher.</summary>
    public override void _ExitTree()
    {
        _cancellation?.Cancel();
        DisplayServer.ScreenSetKeepOn(_keepScreenOn);
    }

    /// <summary>Checks a completed output again before activation; tests call this without native Godot controls.</summary>
    /// <param name="result">Completed attempt and recorded module hash.</param>
    /// <returns>Whether the exact structurally valid module and completion marker still exist.</returns>
    public static bool CanActivate(AndroidPhoneCompiler.Result? result)
    {
        if (result == null || !File.Exists(result.Module) || !File.Exists(Path.Combine(result.Directory, "completed.json"))) return false;
        try
        {
            byte[] data = File.ReadAllBytes(result.Module);
            AndroidPhoneCompiler.ValidateModule(data);
            return Refii.Core.Engine_Hash.Sha256Hex(data) == result.Sha256;
        }
        catch (IOException) { return false; }
        catch (InvalidDataException) { return false; }
    }

    /// <summary>Selects original ISO/TU documents without copying on the UI thread or requesting broad permissions.</summary>
    private void Pick(bool update)
    {
        var error = DisplayServer.FileDialogShow("", "", "", false, DisplayServer.FileDialogMode.OpenFile,
            // TU packages often have no recognized extension or MIME type. Let SAF show
            // all documents and validate their contents instead of hiding legitimate inputs.
            new[] { update ? "*;Xbox 360 title update;*/*" : "*.iso;Xbox 360 disc image;*/*" },
            Callable.From<bool, string[], int>((selected, paths, _) =>
            {
                if (!selected || paths.Length != 1) return;
                try
                {
                    if (update) _updateUri = paths[0];
                    else { _isoUri = paths[0]; _updateUri = ""; }
                    _prepared = null;
                    _result = null;
                    _message = update ? "ISO and title update selected. Ready to extract and compile."
                        : TakesUpdate ? "ISO selected. Choose its title update, then extract and compile." : "ISO selected. Ready to extract and compile.";
                    UpdateButtons();
                }
                catch (Exception exception) { _message = "Import stopped: " + exception.Message; }
            }));
        if (error != Error.Ok) _message = "The Android document picker could not open: " + error;
    }

    /// <summary>Streams an original document on the owned worker with bounded memory, cancellation and copy progress.</summary>
    /// <param name="uri">Read-only document URI returned by Android SAF.</param>
    /// <param name="target">Unique temporary destination owned by the installer.</param>
    /// <param name="progress">Receives human-readable progress without touching Godot UI controls.</param>
    /// <param name="cancellation">Stops the owned copy between chunks.</param>
    private static void CopyDocument(string uri, string target, Action<string> progress, CancellationToken cancellation)
    {
        ulong limit = target.EndsWith("disc.iso", StringComparison.Ordinal) ? 16UL * 1024 * 1024 * 1024 : 64UL * 1024 * 1024;
        AndroidInstallState.CopyDocument(uri, target, limit, "Selected document has an unsupported size",
            (pos, len) => progress($"Copying selected file: {pos * 100 / len}%"), cancellation);
    }

    /// <summary>Owns a complete prepare/compile/cleanup pipeline; progress writes contain no Godot UI calls.</summary>
    private void StartCompile()
    {
        if (Busy) return;
        try
        {
            _cancellation = new CancellationTokenSource();
            var token = _cancellation.Token;
            // Debug-only checks diagnose a prior real compiler output without redoing
            // an hour of compilation. Preserve the consumed request; never alter game config.
            string check = Path.Combine(_user, "phone-compiler-verify-once.json");
            DiagnosticRequest? diagnosis = OS.HasFeature("debug") && File.Exists(check)
                ? JsonSerializer.Deserialize(File.ReadAllText(check), AndroidJsonContext.Default.DiagnosticRequest)
                    ?? throw new InvalidDataException("Invalid private module verification request") : null;
            _verificationOnly = diagnosis != null;
            if (diagnosis != null) File.Move(check, Path.Combine(_user,
                "phone-compiler-verify-consumed-" + Guid.NewGuid().ToString("N") + ".json"), false);
            _result = null;
            _bundle = "";
            if (!Engine.HasSingleton("RefiiInstall")) throw new IOException("This APK lacks the Android installation service");
            _job = new AndroidInstallJob(_app);
            string serviceError = Engine.GetSingleton("RefiiInstall").Call("begin", _job.Id).AsString();
            if (serviceError.Length > 0) throw new IOException(serviceError);
            var job = _job;
            DisplayServer.ScreenSetKeepOn(true);
            _task = Task.Run(() => job.RunAsync(async protectedToken =>
            {
                token = protectedToken;
                void Progress(string status) { _message = status; job.Report(status); }
                if (_isoUri.Length > 0 && _prepared == null)
                {
                    _prepared = AndroidGameInstaller.Prepare(
                        (target, report, cancel) => CopyDocument(_isoUri, target, report, cancel),
                        _updateUri.Length == 0 ? null : (target, report, cancel) => CopyDocument(_updateUri, target, report, cancel),
                        Path.Combine(_user, "phone-installs"), Progress, token);
                    _selected = _prepared.GameRoot;
                    AndroidInstallState.Save(_user, new(_prepared, null));
                }
                string builds = Path.Combine(_user, "phone-builds");
                Directory.CreateDirectory(builds);
                var before = Directory.EnumerateDirectories(builds).ToHashSet(StringComparer.Ordinal);
                try
                {
                    Progress("Preparing the bundled compiler");
                    _bundle = ExtractBundle(token);
                    var request = new AndroidPhoneCompiler.Request(_bundle, _native, _selected, builds, Engine_Title.Active,
                        Path.Combine(_user, "phone-object-cache"), Mods: Engine_Title.Active.HasHardMods
                            ? AndroidHardMods.ForBuild(AndroidHardMods.Log) : null);
                    var result = diagnosis == null
                        ? await AndroidPhoneCompiler.CompileAsync(request, Progress, token)
                        : await AndroidPhoneCompiler.VerifyExistingAsync(request, diagnosis.Module, diagnosis.Sha256,
                            diagnosis.Version, Progress, token);
                    AndroidInstallState.Save(_user, new(_prepared, result));
                    Progress("Removing temporary build files");
                    if (File.Exists(Path.Combine(result.Directory, ".refii-build-owner")))
                        AndroidInstallState.TrimBuild(result.Directory, true);
                    AndroidInstallState.TrimBundle(_user, _bundle);
                    return result;
                }
                catch
                {
                    foreach (string attempt in Directory.EnumerateDirectories(builds).Where(path => !before.Contains(path)))
                        if (File.Exists(Path.Combine(attempt, ".refii-build-owner")))
                            AndroidInstallState.TrimBuild(attempt, File.Exists(Path.Combine(attempt, "completed.json")));
                    if (_bundle.Length > 0 && Directory.Exists(_bundle)) AndroidInstallState.TrimBundle(_user, _bundle);
                    throw;
                }
            }, token));
            UpdateButtons();
        }
        catch (Exception error)
        {
            _job?.Finish();
            _cancellation?.Dispose();
            _cancellation = null;
            _message = "Cannot start compilation: " + error.Message;
        }
    }

    /// <summary>Extracts the immutable APK data bundle into a uniquely identified private tools directory.</summary>
    /// <param name="cancellation">Stops between public resource entries without retaining a large partial cache.</param>
    /// <returns>The owned public tool cache, removed after compilation or failure.</returns>
    private string ExtractBundle(CancellationToken cancellation)
    {
        byte[] bytes = Godot.FileAccess.GetFileAsBytes("res://phonecompiler/data.zip");
        if (bytes.Length == 0) throw new IOException("This APK does not include the compiler data bundle");
        using var archive = new ZipArchive(new MemoryStream(bytes), ZipArchiveMode.Read);
        string identity = AndroidPhoneCompiler.BundleIdentity(archive);
        string root = Path.Combine(_user, "phone-toolchain-" + identity);
        if (File.Exists(Path.Combine(root, "extracted.complete"))) return root;
        // A failed extraction is never reused or deleted: use a distinct directory.
        if (Directory.Exists(root)) root += "-" + Guid.NewGuid().ToString("N");
        Directory.CreateDirectory(root);
        File.WriteAllText(Path.Combine(root, ".refii-toolchain-owner"), Path.GetFileName(root));
        _bundle = root;
        foreach (var entry in archive.Entries)
        {
            cancellation.ThrowIfCancellationRequested();
            string path = Path.GetFullPath(Path.Combine(root, entry.FullName));
            if (!path.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.Ordinal) ||
                entry.FullName.Contains('\\') || ((entry.ExternalAttributes >> 16) & 0xf000) == 0xa000)
                throw new InvalidDataException("Unsafe compiler bundle entry");
            if (entry.FullName.EndsWith('/')) { Directory.CreateDirectory(path); continue; }
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            using var source = entry.Open();
            using var target = new FileStream(path, FileMode.CreateNew, System.IO.FileAccess.Write);
            source.CopyTo(target);
        }
        File.WriteAllText(Path.Combine(root, "extracted.complete"), identity);
        return root;
    }

    /// <summary>Runs the existing configured Android host without initializing a second guest.</summary>
    private void PlayInstalled()
    {
        if (!Busy && _runtime != null)
        {
            ReleaseLauncherMemoryBeforeGame();
            GetTree().ChangeSceneToFile("res://src/android/AndroidGame.tscn");
        }
    }

    /// <summary>Activates a verified fresh installation or replacement while preserving previous configuration and saves.</summary>
    private void PlayCompiled()
    {
        if (Busy || !CanActivate(_result)) return;
        try
        {
            string? previousGameRoot = _runtime?.GameRoot;
            _runtime = AndroidInstallState.Activate(_user, _selected, _result!);
            // Before the prune deletes the replaced install, and its DLC folder with it.
            if (AndroidDlc.CarryOver(previousGameRoot, _runtime.GameRoot)) GD.Print("[dlc] kept the installed DLC for the new installation");
            PruneUnused();
            Prepare(Path.Combine(_app, "runtime"), _runtime.GameRoot);
            ReleaseLauncherMemoryBeforeGame();
            GetTree().ChangeSceneToFile("res://src/android/AndroidGame.tscn");
        }
        catch (Exception error) { _message = "Cannot play this installation: " + error.Message; }
    }

    private static void ReleaseLauncherMemoryBeforeGame()
    {
        System.Runtime.GCSettings.LargeObjectHeapCompactionMode =
            System.Runtime.GCLargeObjectHeapCompactionMode.CompactOnce;
        GC.Collect(2, GCCollectionMode.Forced, blocking: true, compacting: true);
    }

    /// <summary>Removes the installs and builds the game no longer uses (<see cref="AndroidInstallState.PruneUnused"/>); a failure only logs.</summary>
    private void PruneUnused()
    {
        try
        {
            var removed = AndroidInstallState.PruneUnused(_user);
            if (removed.Count > 0) GD.Print("[install] removed unused " + string.Join(", ", removed));
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            GD.PushWarning("[install] cleanup stopped: " + error.Message);
        }
    }

    /// <summary>Disables conflicting actions during compilation and offers activation only for completed output.</summary>
    private void UpdateButtons()
    {
        bool running = Busy;
        _pick!.Disabled = running;
        _update!.Disabled = running || _isoUri.Length == 0;
        _compile!.Disabled = running || (_selected.Length == 0 && _isoUri.Length == 0) || _native.Length == 0;
        _cancel!.Disabled = !running;
        _play!.Disabled = running || _runtime == null;
        _playCompiled!.Disabled = running || _result == null;
        if (_importSave != null) _importSave.Disabled = running || _transferring;
        UpdateDlcControls();
    }

    /// <summary>Adds a controller-focusable action to the installer layout.</summary>
    private static Button Button(VBoxContainer parent, string text, Action action)
    {
        var button = new Button { Text = text };
        button.Pressed += action;
        parent.AddChild(button);
        return button;
    }

    /// <summary>Preserves launch options while making automatic native paths writable and consistent with the selected installation.</summary>
    public static void Prepare(string runtimeRoot, string? gameRoot)
    {
        string root = AndroidRuntimeOptions.PhysicalPath(runtimeRoot, "runtime root");
        string config = Path.Combine(root, Engine_Title.Active.ConfigFileName);
        var values = RuntimeConfig.ReadValues(config);
        bool changed = SeedTextureUpscaling(values);
        changed |= values.TryAdd("region_cache_budget_mb", InstallDefaults["region_cache_budget_mb"]);
        if (!values.TryGetValue("log_file", out string? log) || string.IsNullOrWhiteSpace(log))
        {
            values["log_file"] = Path.Combine(root, "logs", "refii.log");
            changed = true;
        }
        changed |= ApplyPresetOnce(values);
        changed |= GraphicsPresets.Upgrade(values);
        // ShareWithOtherTitles upgrades an existing sibling separately. Only a new file inherits this preset.
        var before = new Dictionary<string, string>(values, StringComparer.Ordinal);
        if (gameRoot != null)
        {
            string game = AndroidRuntimeOptions.PhysicalPath(gameRoot, "game root");
            PrepareUpdateBank(game);
            if (!values.TryGetValue("game_data_root", out string? previous) || string.IsNullOrWhiteSpace(previous) ||
                SamePath(previous, Path.Combine(root, "assets")) || (OwnedGamePath(previous, root) && !SamePath(previous, game)))
            {
                values["game_data_root"] = game;
                changed = true;
            }
        }
        if (changed && !RuntimeConfig.WriteValues(config, values, out string error))
        {
            throw new IOException("Cannot prepare Android launcher paths: " + error);
        }
        RuntimeConfig.ShareWithOtherTitles(config, before, values);
    }

    /// <summary>Reserve memory for level changes on phones with up to 12 GiB of RAM.</summary>
    /// <param name="bytes">Physical RAM in bytes, or zero if unknown.</param>
    internal static string BakedAoForMemory(long bytes) => bytes > (12L << 30) ? "true" : "false";

    private static readonly IReadOnlyDictionary<string, string> InstallDefaults = new Dictionary<string, string>
    {
        ["region_cache_budget_mb"] = "0",
        ["sun_shadow_splits"] = "2",
        ["shader_warmup_enabled"] = "false",
        ["texture_orm_enabled"] = "false",
        ["terrain_ao_resolution"] = "2048",
        ["baked_ao_enabled"] = BakedAoForMemory(Engine_Platform.IsAndroid ? Engine_MemoryTier.ReadTotalMemoryBytes() : 0),
    };

    /// <summary>Get a phone installation default that is independent of the selected tier.</summary>
    /// <param name="key">Setting to reset.</param>
    internal static string? InstallDefault(string key) =>
        AndroidGraphicsPresets.Supports(SettingMetadata.ActiveCapabilities) ? InstallDefaults.GetValueOrDefault(key) : null;

    /// <summary>Old stock ground bakes can exhaust memory on travel. Preserve any edits to the pair.</summary>
    /// <param name="values">Named preset being upgraded, independent of manual preset changes.</param>
    /// <param name="capabilities">Profile receiving the upgrade.</param>
    internal static void UpgradeLightingDefaults(IDictionary<string, string> values, SettingCapabilities capabilities)
    {
        if (!AndroidGraphicsPresets.Supports(capabilities)) return;
        if (values.TryGetValue("baked_ao_enabled", out string? enabled) && GraphicsPresets.SameValue(enabled, "true") &&
            values.TryGetValue("terrain_ao_resolution", out string? size) && GraphicsPresets.SameValue(size, "4096"))
        {
            values["baked_ao_enabled"] = InstallDefaults["baked_ao_enabled"];
            values["terrain_ao_resolution"] = InstallDefaults["terrain_ao_resolution"];
        }
    }

    /// <summary>Restore the same non-preset settings used by a fresh phone installation.</summary>
    /// <param name="values">New or reset settings.</param>
    internal static void ApplyInstallDefaults(IDictionary<string, string> values)
    {
        if (!AndroidGraphicsPresets.Supports(SettingMetadata.ActiveCapabilities)) return;
        foreach ((string key, string value) in InstallDefaults) values[key] = value;
    }

    /// <summary>Seeds a missing Android <c>refii.toml</c> with safe initial mobile defaults.</summary>
    /// <param name="configPath">Path to the title's configuration.</param>
    internal static void EnsureConfigSeeded(string configPath)
    {
        if (!File.Exists(configPath))
        {
            File.WriteAllLines(configPath, new[] { "max_fps = 0", "sun_shadow_map = 1024" }
                .Concat(InstallDefaults.Select(pair => $"{pair.Key} = {pair.Value}")));
        }
    }

    /// <summary>Launcher default for new configurations and settings resets.</summary>
    internal static string TextureUpscalingDefault { get; } = Engine_Platform.IsAndroid
        ? TextureUpscalingForMemory(Engine_MemoryTier.ReadProcMeminfoKilobytes("MemTotal:"))
        : "true";

    /// <summary>Enable enhancement above 8 GiB of physical RAM. Unknown capacity uses original textures.</summary>
    internal static string TextureUpscalingForMemory(long totalKiB) => totalKiB > 8L * 1024 * 1024 ? "true" : "false";

    /// <summary>Fill the missing setting in an existing phone configuration while preserving player choices.</summary>
    internal static bool SeedTextureUpscaling(IDictionary<string, string> values) => values.TryAdd("texture_upscaling_enabled", TextureUpscalingDefault);

    /// <summary>Seeds the default mobile preset and 30 FPS cap once for a fresh configuration.</summary>
    public static bool ApplyPresetOnce(IDictionary<string, string> values, string? adapter = null)
    {
        if (values.ContainsKey(GraphicsPresets.Key) || values.ContainsKey(GraphicsPresets.LegacyDesktopKey)) return false;
        if (!GraphicsPresets.Apply(RecommendedPreset(adapter), values)) return false;
        values["max_fps"] = GraphicsPresets.TouchFrameCap;
        values["placed_light_shadows_world"] = "false";
        return true;
    }

    private static readonly Lazy<string> GpuName = new(AdapterName);

    /// <summary>Limit the first-run GPU recommendation on low-memory Android hardware.</summary>
    /// <param name="adapter">Optional adapter name for an offline launcher.</param>
    internal static string RecommendedPreset(string? adapter = null) =>
        RecommendedPresetFor(adapter ?? GpuName.Value, Engine_MemoryTier.ReadTotalMemoryBytes(), Engine_Platform.IsAndroid);

    /// <summary>
    /// Pure first-run preset selector: &lt;7 GiB Android forces UltraLow, 7–8 GiB Android (8 GB devices)
    /// caps at Low (paired with low-memory=on), and 12 GB+ / desktop keeps the GPU recommendation.
    /// </summary>
    internal static string RecommendedPresetFor(string adapter, long totalBytes, bool isAndroid)
    {
        string gpuPreset = FirstPreset(adapter).Preset;
        if (!isAndroid || totalBytes <= 0)
        {
            return gpuPreset;
        }

        if (totalBytes < Engine_MemoryTier.LowRamThresholdBytes)
        {
            return GraphicsPresets.UltraLow;
        }

        if (totalBytes < Engine_MemoryTier.AndroidLowRamThresholdBytes)
        {
            return gpuPreset == GraphicsPresets.UltraLow ? GraphicsPresets.UltraLow : GraphicsPresets.Low;
        }

        return gpuPreset;
    }

    /// <summary>Selects the initial mobile preset and frame cap from the GPU adapter name.</summary>
    /// <param name="adapter">GPU name reported by the renderer.</param>
    public static (string Preset, string Cap) FirstPreset(string adapter)
    {
        Match adreno = Regex.Match(adapter, @"Adreno\D{0,8}(\d{3})", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        if (adreno.Success && int.TryParse(adreno.Groups[1].Value, System.Globalization.NumberStyles.None,
                System.Globalization.CultureInfo.InvariantCulture, out int model))
        {
            string preset = model switch
            {
                < 650 => GraphicsPresets.UltraLow,
                < 700 => GraphicsPresets.Low,
                >= 830 => GraphicsPresets.High,
                _ => GraphicsPresets.Balanced,
            };
            return (preset, GraphicsPresets.TouchFrameCap);
        }
        return (GraphicsPresets.Balanced, GraphicsPresets.TouchFrameCap);
    }

    private static string AdapterName()
    {
        if (!Engine_Platform.IsAndroid) return string.Empty;
        try
        {
            return RenderingServer.GetVideoAdapterName() ?? string.Empty;
        }
        catch (Exception)
        {
            return string.Empty;
        }
    }

    /// <summary>Copies the earlier Android TU layout into the update volume without replacing existing files.</summary>
    public static void PrepareUpdateBank(string gameRoot)
    {
        foreach (string name in Refii.Core.Engine_Title.Active.TitleUpdateDataFiles)
        {
            string source = Path.Combine(gameRoot, TitleUpdate.DataRelativePath(name));
            string target = Path.Combine(Engine_GameData.UpdateRootFor(gameRoot), TitleUpdate.DataRelativePath(name));
            if (!File.Exists(source) || File.Exists(target)) continue;
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.Copy(source, target, overwrite: false);
        }
    }

    private static bool OwnedGamePath(string path, string runtimeRoot)
    {
        string parent = AndroidRuntimeOptions.TitleDirectory(Path.GetDirectoryName(runtimeRoot) ?? runtimeRoot);
        string relative = Path.GetRelativePath(Path.Combine(parent, "phone-installs"), path).Replace('\\', '/');
        return Regex.IsMatch(relative, @"\Ainstall-[0-9a-f]{32}/game\z", RegexOptions.CultureInvariant);
    }

    private static bool SamePath(string left, string right) => string.Equals(
        Path.TrimEndingDirectorySeparator(Path.GetFullPath(left)), Path.TrimEndingDirectorySeparator(Path.GetFullPath(right)),
        OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);
}
