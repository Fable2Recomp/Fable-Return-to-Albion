using System;
using System.IO;
using System.Threading.Tasks;
using Godot;
using Refii.Core;
using Refii.Launcher.Core;
using Refii.Launcher.Updates;

namespace Refii.AndroidRuntime;

/// <summary>
/// The phone's side of the launcher's updates (<see cref="UpdateChecker"/>): the release's APK is
/// downloaded through Godot (the NativeAOT build has no TLS library for .NET's own client), checked
/// against the SHA-256 GitHub states for it, and handed to Android's package installer through the
/// RefiiInstall plugin, where the player confirms it. Android replaces the app and ends this
/// process, so a finished install is never seen here; the next start finds the new APK installed.
/// </summary>
/// <remarks>
/// The build installed is told by content: the running APK's SHA-256 against the asset's digest.
/// Android keeps an installed APK byte for byte, and a version code says nothing here: every build
/// carries the same one, so any build of either channel installs over any other.
/// </remarks>
public static class AndroidSelfUpdate
{
	/// <summary>How the phone's package name ends, as .github/workflows/reusable-build-android.yml names it.</summary>
	public const string AssetSuffix = "-android-arm64.apk";

	private const string UserAgent = "refii-launcher/1.0";

	/// <summary>Where a download waits for the installer; emptied at every launcher start.</summary>
	private static string UpdateDirectory => Path.Combine(OS.GetCacheDir(), "update");

	/// <summary>The one download, the only file the plugin installs. A partial one is deleted when its download fails.</summary>
	private static string DownloadPath => Path.Combine(UpdateDirectory, "update.apk");

	/// <summary>The running APK's hash, kept with the size and time it was taken at.</summary>
	private static string HashCachePath => Path.Combine(OS.GetUserDataDir(), "update-apk-hash.txt");

	/// <summary>The launcher's update target on a phone.</summary>
	public static UpdateTarget Target { get; } = new(() => AssetSuffix, IsNewerAsync, Start);

	/// <summary>Removes a download an earlier run left: a cancelled or interrupted install.</summary>
	public static void CleanupAtStart()
	{
		try
		{
			if (Directory.Exists(UpdateDirectory))
			{
				Directory.Delete(UpdateDirectory, recursive: true);
			}
		}
		catch (Exception error) when (error is IOException or UnauthorizedAccessException)
		{
			GD.PushWarning("[update] leftover download: " + error.Message);
		}
	}

	/// <summary>The APK this process runs from, found through its own mappings; null when it cannot be told.</summary>
	internal static string? RunningApkPath()
	{
		try
		{
			foreach (string line in File.ReadLines("/proc/self/maps"))
			{
				int at = line.IndexOf('/');
				if (at >= 0 && line.EndsWith("/base.apk", StringComparison.Ordinal))
				{
					return line[at..];
				}
			}
		}
		catch (Exception)
		{
		}

		return null;
	}

	/// <summary>
	/// Whether the published build is not the one running: by digest when GitHub states one, by
	/// the recorded stamp otherwise. A match records the build's stamp for the Updates tab.
	/// </summary>
	private static async Task<bool> IsNewerAsync(ReleaseBuild build)
	{
		string? apk = build.AssetDigest.Length == 0 ? null : RunningApkPath();
		string? installed = apk is null ? null : await Task.Run(() => CachedSha256(apk, HashCachePath));
		if (installed is null)
		{
			return ReleaseUpdates.IsNewer(build, ReleaseUpdates.InstalledStamp, null);
		}

		bool same = string.Equals(installed, build.AssetDigest, StringComparison.Ordinal);
		if (same && ReleaseUpdates.InstalledStamp != build.Stamp)
		{
			ReleaseUpdates.InstalledStamp = build.Stamp;
		}

		return !same;
	}

	/// <summary>
	/// The SHA-256 of <paramref name="file"/>, lower-case hex, taken once per install: kept in
	/// <paramref name="cacheFile"/> with the file's size and write time, and taken again when either
	/// differs. Null when the file cannot be read.
	/// </summary>
	public static string? CachedSha256(string file, string cacheFile)
	{
		try
		{
			var info = new FileInfo(file);
			string key = info.Length + " " + info.LastWriteTimeUtc.Ticks + " ";
			if (File.Exists(cacheFile) && File.ReadAllText(cacheFile) is { } cached &&
				cached.StartsWith(key, StringComparison.Ordinal) && cached.Length == key.Length + 64)
			{
				return cached[key.Length..];
			}

			string hex;
			using (FileStream stream = File.OpenRead(file))
			{
				hex = Engine_Hash.Sha256Hex(stream).ToLowerInvariant();
			}

			File.WriteAllText(cacheFile, key + hex);
			return hex;
		}
		catch (Exception error) when (error is IOException or UnauthorizedAccessException)
		{
			return null;
		}
	}

	/// <summary>Whether a finished download is the published APK: its stated size and digest. Deletes it when not.</summary>
	/// <returns>Empty when it is, else why not, for the player.</returns>
	public static string VerifyDownload(string file, long size, string digest)
	{
		try
		{
			long length = new FileInfo(file).Length;
			string reason = size > 0 && length != size
				? $"the download ended early ({length} of {size} bytes)."
				: digest.Length != 0 && !string.Equals(Sha256(file), digest, StringComparison.Ordinal)
					? "the download does not match the published build."
					: string.Empty;
			if (reason.Length != 0)
			{
				File.Delete(file);
			}

			return reason;
		}
		catch (Exception error) when (error is IOException or UnauthorizedAccessException)
		{
			return "the download could not be read: " + error.Message;
		}
	}

	private static string Sha256(string file)
	{
		using FileStream stream = File.OpenRead(file);
		return Engine_Hash.Sha256Hex(stream).ToLowerInvariant();
	}

	/// <summary>
	/// What the plugin's install status means for the Updates tab: still under way (with what to
	/// show), or finished with an error for the player. Statuses are RefiiUpdateReceiver's.
	/// </summary>
	public static (bool Finished, string Stage, string Error) DescribeStatus(string status) => status switch
	{
		"" or "copying" => (false, "Handing the update to Android...", ""),
		"confirm" => (false, "Confirm the install on Android's screen...", ""),
		"installed" => (true, "", ""),
		"aborted" => (true, "", "The install was cancelled. Choose Update to try again; the download is kept."),
		"incompatible" => (true, "", "Android will not install this build over the app: it is signed with another key. " +
			"Export your saves (File > Export saves), uninstall, install the new build, then Import save."),
		"storage" => (true, "", "There is not enough space on the phone to install the update."),
		"downgrade" => (true, "", "Android refuses this build: it is older than the app installed."),
		_ when status.StartsWith("failed:", StringComparison.Ordinal) => (true, "", "Android could not install the update: " + status[7..]),
		_ => (true, "", "Android could not install the update: " + status),
	};

	/// <summary>Downloads the build's APK, checks it and hands it to the installer. Main thread.</summary>
	private static void Start(ReleaseBuild build, ManagedDownloadProgress progress, Action onInstalled)
	{
		if (!Engine.HasSingleton("RefiiInstall"))
		{
			Fail(progress, "This APK has no installer service.");
			return;
		}

		Directory.CreateDirectory(UpdateDirectory);
		SetBytes(progress, 0, build.AssetSize);
		// Kept from a cancelled install in this run: it was checked before it was handed over.
		if (File.Exists(DownloadPath) && build.AssetSize > 0 && new FileInfo(DownloadPath).Length == build.AssetSize)
		{
			Check(build, progress);
			return;
		}

		string space = ReleaseInstaller.SpaceError(2 * build.AssetSize + ReleaseInstaller.SpaceMargin,
			ReleaseInstaller.FreeBytes(UpdateDirectory));
		if (space.Length != 0)
		{
			Fail(progress, space);
			return;
		}

		// Threaded: the launcher runs in low-processor mode, and a request polled once a frame
		// would crawl. No timeout: the APK is hundreds of megabytes on a phone's connection.
		var request = new HttpRequest
		{
			DownloadFile = DownloadPath,
			UseThreads = true,
			Timeout = 0,
			DownloadChunkSize = 1 << 20,
		};
		var tick = new Godot.Timer { WaitTime = 0.25, Autostart = true };
		tick.Timeout += () => SetBytes(progress, request.GetDownloadedBytes(),
			request.GetBodySize() > 0 ? request.GetBodySize() : build.AssetSize);
		request.AddChild(tick);
		var tree = (SceneTree)Engine.GetMainLoop();
		tree.Root.AddChild(request);
		DisplayServer.ScreenSetKeepOn(true);
		request.RequestCompleted += (result, status, _, _) =>
		{
			DisplayServer.ScreenSetKeepOn(false);
			request.QueueFree();
			if ((HttpRequest.Result)result != HttpRequest.Result.Success || status != 200)
			{
				TryDelete(DownloadPath);
				Fail(progress, (HttpRequest.Result)result != HttpRequest.Result.Success
					? "the download failed (" + (HttpRequest.Result)result + ")."
					: "the download failed (HTTP " + status + ").");
				return;
			}

			SetBytes(progress, request.GetDownloadedBytes(), request.GetDownloadedBytes());
			Check(build, progress);
		};
		Error error = request.Request(build.AssetUrl,
			new[] { "User-Agent: " + UserAgent, "Accept: application/octet-stream" });
		if (error != Error.Ok)
		{
			DisplayServer.ScreenSetKeepOn(false);
			request.QueueFree();
			Fail(progress, "the download could not start (" + error + ").");
		}
	}

	/// <summary>Checks the download on a worker, then hands it to the installer on the main thread.</summary>
	private static void Check(ReleaseBuild build, ManagedDownloadProgress progress)
	{
		progress.Stage = "Checking the download...";
		Task.Run(() => VerifyDownload(DownloadPath, build.AssetSize, build.AssetDigest)).ContinueWith(task =>
		{
			string reason = task.IsFaulted ? task.Exception!.GetBaseException().Message : task.Result;
			Callable.From(() =>
			{
				if (reason.Length != 0)
				{
					Fail(progress, reason);
				}
				else
				{
					Install(progress);
				}
			}).CallDeferred();
		}, TaskScheduler.Default);
	}

	/// <summary>Asks the plugin to install the checked download, then follows its status about once a second.</summary>
	private static void Install(ManagedDownloadProgress progress)
	{
		GodotObject plugin = Engine.GetSingleton("RefiiInstall");
		string answer = plugin.Call("installApk", DownloadPath).AsString();
		if (answer == "unknown-sources")
		{
			// Android asks once per app: the settings screen opens on this app's switch.
			string opened = plugin.Call("allowInstalls").AsString();
			Fail(progress, opened.Length != 0
				? "Allow this app to install apps in Android's settings, then choose Update again. " + opened
				: "Turn on \"Allow from this source\" in the settings screen that opened, then choose Update again; the download is kept.");
			return;
		}

		if (answer.Length != 0)
		{
			Fail(progress, answer);
			return;
		}

		progress.Stage = DescribeStatus("").Stage;
		var poll = new Godot.Timer { WaitTime = 1.0, Autostart = true };
		poll.Timeout += () =>
		{
			(bool finished, string stage, string error) = DescribeStatus(plugin.Call("installStatus").AsString());
			if (!finished)
			{
				progress.Stage = stage;
				return;
			}

			poll.QueueFree();
			if (error.Length != 0)
			{
				Fail(progress, error);
				return;
			}

			progress.Stage = string.Empty;
			progress.IsComplete = true;
		};
		((SceneTree)Engine.GetMainLoop()).Root.AddChild(poll);
	}

	private static void SetBytes(ManagedDownloadProgress progress, long downloaded, long total)
	{
		System.Threading.Interlocked.Exchange(ref progress.TotalBytes, total);
		System.Threading.Interlocked.Exchange(ref progress.BytesDownloaded, downloaded);
	}

	private static void Fail(ManagedDownloadProgress progress, string message)
	{
		progress.Stage = string.Empty;
		progress.SetErrorMessage(message);
		progress.HasError = true;
		progress.IsComplete = true;
	}

	private static void TryDelete(string path)
	{
		try
		{
			File.Delete(path);
		}
		catch (Exception error) when (error is IOException or UnauthorizedAccessException)
		{
		}
	}
}
