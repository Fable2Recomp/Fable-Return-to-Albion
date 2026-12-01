using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Godot;
using Refii.Models;

namespace Refii.Game;

/// <summary>
/// From the game scene's start to the front end: the desktop's startup screen (the seal over moving
/// smoke, with its music) and the guest's startup videos, which a click or tap skips.
/// </summary>
/// <remarks>
/// <para>The screen stays up through the mount, the guest's boot and its startup sequence, and goes
/// for good once <see cref="Finished"/> holds. While a video plays it stays drawn under it and its
/// music pauses.</para>
/// <para>The videos reuse the shared <see cref="Video"/> player (<see cref="GameVideo"/>), which stays
/// alive after startup finishes so in-game cutscenes and ability preview videos keep working.</para>
/// <para>PLAYED AHEAD. The guest only asks for its startup videos once the mount and its own boot are
/// done, and does little behind them. So the videos it asked for last time (<see cref="LearnedFile"/>,
/// loose files under <c>art/videos</c>) start as soon as this scene does, and the guest's own requests
/// for them are retired at once (<see cref="GameSession.AheadVideoSizes"/>): the loading happens behind
/// the videos. A first start, or a new install, plays them when the guest asks, and learns them.</para>
/// <para>The clear colour is black until the world is up, as the screen's ground: the front end's first
/// page (the legal text) has none of its own, and showed it grey for a moment.</para>
/// </remarks>
public partial class GameStartup : Node
{
	/// <summary>The video layer while startup videos play, just over the startup screen (145).</summary>
	private const int VideoLayer = 146;

	/// <summary>The launcher's Skip intro videos setting. Off unless the player turns it on.</summary>
	public const string SkipVideosKey = "android_skip_intro_videos";

	private bool _skip;

	/// <summary>Whether the player asked to skip the startup videos.</summary>
	public static bool SkipsVideos(IReadOnlyDictionary<string, string> values) =>
		Refii.Core.Engine_RefiiConfig.Bool(values, SkipVideosKey, false);

	/// <summary>The startup videos the guest asked for last time, one file name a line, in the title's cache directory.</summary>
	public const string LearnedFile = "startup-videos.txt";

	/// <summary>Whether the front end, the world or an error has the screen now.</summary>
	public Func<bool> Finished { get; set; } = static () => false;

	/// <summary>Whether the game world is up, after which the clear colour is the project's again.</summary>
	public Func<bool> InWorld { get; set; } = static () => false;

	/// <summary>Whether the guest is up and its front end not attached yet: the next video played ahead waits a frame for it.</summary>
	public Func<bool> FrontEndPending { get; set; } = static () => false;

	/// <summary>Shared video player owned by <see cref="GameWindow"/>; never freed by startup.</summary>
	public GameVideo? Video { get; set; }

	/// <summary>
	/// Whether a startup video is on screen (or waiting one frame after ending for the seal screen to redraw),
	/// so attaching a heavy front end waits for the pause between logos.
	/// </summary>
	public bool HoldsFrontEnd => !_done && _video is not null &&
		(_video.IsPlaying || _screenUpAt < 0 || Engine.GetFramesDrawn() <= _screenUpAt + 1);

	private long _screenUpAt = -1;

	private GameSession? _session;
	private GameVideo? _video;
	private int _originalVideoLayer = 10;
	private bool _done;
	private int _guestBus = -1;
	private bool _guestMuted;

	private readonly Queue<byte[]> _queue = new();
	private HashSet<uint> _aheadSizes = new();
	private Task<Videos>? _loading;
	private Dictionary<long, string> _names = new();
	private readonly List<string> _asked = new();
	private List<string> _previous = new();
	private string _learned = string.Empty;

	private sealed record Videos(List<string> Learned, List<byte[]> Ahead, Dictionary<long, string> Names);

	/// <summary>Black until the world is up; configures the shared video player and reads last time's videos.</summary>
	public override void _Ready()
	{
		ProcessPriority = 1;
		RenderingServer.SetDefaultClearColor(Colors.Black);
		_video = Video;
		if (_video is null)
		{
			_video = new GameVideo { Name = "GameVideo" };
			AddChild(_video);
		}
		if (_video.GetNodeOrNull<CanvasLayer>("VideoLayer") is { } layer)
		{
			_originalVideoLayer = layer.Layer;
			layer.Layer = VideoLayer;
		}
		if (_video.GetNodeOrNull<CanvasItem>("VideoLayer/VideoBackdrop") is { } backdrop)
		{
			backdrop.Visible = false;
		}
		_video.GuestRequested = Asked;
		_skip = SkipsVideos(Refii.Core.Engine_RefiiConfig.Read(out _));
		if (_skip)
		{
			if (_session is not null)
			{
				_session.RetireEveryMovie = true;
			}
			return;
		}

		string learned = _learned = Path.Combine(Refii.Core.Engine_Title.Active.CacheDirectory, LearnedFile);
		string root = Refii.Core.Engine_GameData.Resolve();
		_loading = Task.Run(() => Load(root, learned));
	}

	private static Videos Load(string root, string learned)
	{
		var videos = new Videos(new(), new(), new());
		var library = Refii.Video.Engine_VideoLibrary.Load(root);
		string folder = Path.Combine(library.Directory, "art", "videos");
		if (library.Directory.Length == 0 || !Directory.Exists(folder)) return videos;
		foreach (string path in Directory.EnumerateFiles(folder, "*.bik"))
			videos.Names.TryAdd(new FileInfo(path).Length, Path.GetFileName(path));
		if (!File.Exists(learned)) return videos;
		foreach (string name in File.ReadAllLines(learned).Select(line => line.Trim()).Where(line => line.Length > 0))
		{
			videos.Learned.Add(name);
			string path = Path.Combine(folder, Path.GetFileName(name));
			if (File.Exists(path)) videos.Ahead.Add(File.ReadAllBytes(path));
		}
		return videos;
	}

	private void Asked(byte[] bytes)
	{
		if (_names.TryGetValue(bytes.Length, out string? name) && !_asked.Contains(name)) _asked.Add(name);
	}

	/// <summary>Wires startup ahead-video sizes and skip flags onto the shared <see cref="GameSession"/>.</summary>
	internal void AttachSession(GameSession session)
	{
		if (_done) return;
		_session = session;
		session.AheadVideoSizes = _aheadSizes;
		session.RetireEveryMovie = _skip;
	}

	public override void _Process(double delta)
	{
		if (_done)
		{
			if (!InWorld()) return;
			RenderingServer.SetDefaultClearColor(
				ProjectSettings.GetSetting("rendering/environment/defaults/default_clear_color").AsColor());
			QueueFree();
			return;
		}

		TakeLoaded();
		if (_video is not null && !_video.IsPlaying && _queue.Count > 0 && !FrontEndPending())
		{
			_video.PlayAhead(_queue.Dequeue());
		}
		bool playing = _video is { IsPlaying: true };
		bool ahead = _video is { PlayingAhead: true };
		if (_session is not null) _session.HostShowsMovie = playing && !ahead;
		MuteGuest(ahead);
		if (playing || !Finished())
		{
			Engine_ShaderWarmup.ShowStartupScreen(true, music: !playing && _queue.Count == 0);
			if (playing) _screenUpAt = -1;
			else if (_screenUpAt < 0) _screenUpAt = Engine.GetFramesDrawn();
			return;
		}

		_done = true;
		Engine_ShaderWarmup.ReleaseScreen();
		MuteGuest(false);
		if (_session is not null)
		{
			_session.HostShowsMovie = false;
			_session.RetireEveryMovie = false;
			_session.AheadVideoSizes = null;
		}
		if (_video is not null)
		{
			if (_video.GetNodeOrNull<CanvasLayer>("VideoLayer") is { } layer)
			{
				layer.Layer = _originalVideoLayer;
			}
			_video.GuestRequested = null;
			GD.Print($"[startup] startup over at {Time.GetTicksMsec()} ms: {_video.MoviesRequested} video(s), " +
				$"{_video.MoviesSkipped} skipped; the guest asked for [{string.Join(", ", _asked)}]");
		}
		if (!_skip) Learn();
	}

	private void TakeLoaded()
	{
		if (_loading is not { IsCompleted: true } loading) return;
		_loading = null;
		if (loading.IsFaulted)
		{
			GD.PushWarning("[startup] startup videos not read: " + loading.Exception?.GetBaseException().Message);
			return;
		}

		Videos videos = loading.Result;
		_names = videos.Names;
		_previous = videos.Learned;
		if (_video is null) return;
		var updated = new HashSet<uint>(_aheadSizes);
		foreach (byte[] bik in videos.Ahead)
		{
			_video.ExpectAhead(bik);
			_queue.Enqueue(bik);
			updated.Add((uint)bik.Length);
		}
		_aheadSizes = updated;
		if (_session is not null) _session.AheadVideoSizes = updated;
		if (videos.Ahead.Count > 0) GD.Print($"[startup] playing {videos.Ahead.Count} startup video(s) ahead of the guest");
	}

	private void Learn()
	{
		if (_learned.Length == 0) return;
		List<string> learned = Merge(_previous, _asked);
		if (learned.SequenceEqual(_previous)) return;
		try
		{
			string? dir = Path.GetDirectoryName(_learned);
			if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
			File.WriteAllLines(_learned, learned);
		}
		catch (Exception error) when (error is IOException or UnauthorizedAccessException)
		{
			GD.PushWarning("[startup] startup videos not recorded: " + error.Message);
		}
	}

	/// <summary>The learned videos with those the guest asked for added, in the guest's order.</summary>
	public static List<string> Merge(IReadOnlyList<string> previous, IReadOnlyList<string> asked)
	{
		var learned = new List<string>();
		int kept = 0;
		foreach (string name in asked)
		{
			int at = previous.ToList().FindIndex(known => known.Equals(name, StringComparison.OrdinalIgnoreCase));
			for (; kept < at; kept++) if (!learned.Contains(previous[kept])) learned.Add(previous[kept]);
			kept = Math.Max(kept, at + 1);
			if (!learned.Contains(name, StringComparer.OrdinalIgnoreCase)) learned.Add(name);
		}
		for (; kept < previous.Count; kept++) if (!learned.Contains(previous[kept])) learned.Add(previous[kept]);
		return learned;
	}

	private void MuteGuest(bool mute)
	{
		if (mute == _guestMuted) return;
		if (_guestBus < 0) _guestBus = AudioServer.GetBusIndex("GuestAudio");
		if (_guestBus < 0) return;
		AudioServer.SetBusMute(_guestBus, mute);
		_guestMuted = mute;
	}
}
