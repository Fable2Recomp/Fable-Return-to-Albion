using System;
using Godot;
using Refii.Host;
using Refii.Core;
using Refii.Text;
using Refii.Ui;
using Refii.Video;

namespace Refii.Game;

/// <summary>
/// Plays the game's Bink videos: the guest states when and which (the movie-open hook reports
/// the file it passed BinkOpen), Godot decodes with FFmpeg. Nothing here depends on the guest
/// reaching its render path. YUV planes go to the GPU untouched; a shader converts them.
/// The sound is the tracks the guest selects for its language and hero, from the same decode.
/// </summary>
public partial class GameVideo : Node
{
	/// <summary>A movie has started. The argument is its frame count.</summary>
	[Signal] public delegate void MovieStartedEventHandler(int frames);

	/// <summary>The current movie ran out of frames.</summary>
	[Signal] public delegate void MovieFinishedEventHandler();

	/// <summary>True while a movie is on screen.</summary>
	public bool IsPlaying => _decoder is not null;

	/// <summary>The last process frame any player had a movie on screen.</summary>
	private static ulong _lastPlayingFrame;

	/// <summary>Whether any player had a movie on screen within the last <paramref name="frames"/> frames.</summary>
	public static bool PlayedWithin(ulong frames) =>
		_lastPlayingFrame != 0 && Engine.GetProcessFrames() - _lastPlayingFrame < frames;

	/// <summary>How many movies have played to the end this session.</summary>
	public int MoviesFinished { get; private set; }

	/// <summary>How many the guest has asked for, finished or not.</summary>
	public int MoviesRequested { get; private set; }

	/// <summary>How many were ended early by the player rather than running out of frames.</summary>
	public int MoviesSkipped { get; private set; }

	/// <summary>
	/// Whether Godot ends a movie when the GUEST says it was skipped. On unless
	/// <c>REFII_VIDEO_FOLLOW_SKIP=0</c>.
	/// </summary>
	private static readonly bool FollowGuestSkip =
		OS.GetEnvironment("REFII_VIDEO_FOLLOW_SKIP") != "0";

	/// <summary>
	/// The player's own skip: mouse or A ends a movie the guest states fullscreen, once it has
	/// been up for <c>video_skip_after</c> seconds. Both keys live in refii.toml
	/// (<c>RuntimeCVarsGodot</c>). The guest still owns its own skip gate for the front-end
	/// players; this one exists for the cutscene player, whose state the host cannot read.
	/// </summary>
	private static readonly bool VideoSkip;
	private static readonly float VideoSkipAfter;

	/// <summary>
	/// Whether the title's guest decides the skip of the movies it asks for now (set by
	/// <see cref="GameStartup"/> while the startup videos play, from
	/// <see cref="Refii.Core.Engine_Title.GuestSkipsStartupVideos"/>). The guest's listener then takes the
	/// press and the movie ends through the guest's own stop, which <see cref="FollowGuestSkip"/> follows.
	/// A movie played ahead of the guest's request is the host's alone, so the player's skip stays on it.
	/// </summary>
	public bool GuestDecidesSkip { get; set; }

	static GameVideo()
	{
		var values = Engine_RefiiConfig.Read(out _);
		VideoSkip = Engine_RefiiConfig.Bool(values, "video_skip", true);
		VideoSkipAfter = Engine_RefiiConfig.Float(values, "video_skip_after", 0.35f);
	}

	/// <summary>
	/// Ends the movie on screen now, as if it had reached its last frame: stop the picture,
	/// then tell the guest through the same byte its <c>Render_DrawBinkMovieFrame</c> writes on
	/// a natural end (<c>bink+221</c>, via <see cref="HostBridge.FinishMovie"/>) — to the guest
	/// a skipped and a finished movie are one event. Does not decide whether skipping is
	/// allowed; that is the guest's contract. Returns false when nothing was playing.
	/// </summary>
	public bool Skip(string reason)
	{
		if (_decoder is null)
		{
			return false;
		}

		bool wasAhead = _playingAhead;
		_playingAhead = false;
		_decoder.Dispose();
		_decoder = null;
		_view.Visible = false;
		_backdrop.Visible = false;
		StopSound();
		++MoviesSkipped;

		uint retired = wasAhead ? 0u : HostBridge.FinishMovie();
		GD.Print(wasAhead
			? $"[game-video] skipped ({reason}); pre-played startup video cleared"
			: $"[game-video] skipped ({reason})" +
				(retired != 0
					? $"; retired the guest's player 0x{retired:X8}"
					: "; NO LIVE GUEST PLAYER — the guest had already retired it"));
		EmitSignal(SignalName.MovieFinished);
		return true;
	}

	private TextureRect _view = null!;
	private ShaderMaterial _material = null!;

	private Engine_BinkDecoder? _decoder;
	private uint _lastRequest;
	private double _frameClock;

	private bool _skipMouseArmed;
	private bool _skipAArmed;
	private double _skipPlayClock;

	/// <summary>
	/// Most frames decoded in one host frame while catching up, so a stall cannot spiral.
	/// Four is roughly a 7 fps floor against a 30 fps movie; below that the clock is reset.
	/// </summary>
	private const int MaxCatchUpFrames = 4;

	private ImageTexture? _luma;
	private ImageTexture? _chromaU;
	private ImageTexture? _chromaV;
	private byte[] _y = Array.Empty<byte>();
	private byte[] _u = Array.Empty<byte>();
	private byte[] _v = Array.Empty<byte>();

	public override void _Ready()
	{
		var layer = new CanvasLayer { Name = "VideoLayer", Layer = 10 };
		AddChild(layer);

		// Black, not the window's clear colour: the bars around a 16:9 bink in a non-16:9
		// window read as gray without it.
		var backdrop = new ColorRect
		{
			Name = "VideoBackdrop",
			Color = Colors.Black,
		};
		backdrop.SetAnchorsPreset(Control.LayoutPreset.FullRect);
		layer.AddChild(backdrop);
		_backdrop = backdrop;

		_material = new ShaderMaterial
		{
			Shader = GD.Load<Shader>("res://src/Engine/video/bink_yuv.gdshader"),
		};

		_view = new TextureRect
		{
			Name = "VideoView",
			// Letterboxed, never stretched: the logos are 16:9 and the window may not be.
			ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize,
			StretchMode = TextureRect.StretchModeEnum.KeepAspectCentered,
			Material = _material,
			Visible = false,
		};
		_view.SetAnchorsPreset(Control.LayoutPreset.FullRect);
		layer.AddChild(_view);

		// The caption the guest draws over a story movie: centred, its last line's foot at 7/8 of the
		// screen height (`sub_823C1EC0`: x = (w − text w) / 2, y = 7h/8 − text h).
		_caption = new Label
		{
			Name = "VideoCaption",
			HorizontalAlignment = HorizontalAlignment.Center,
			VerticalAlignment = VerticalAlignment.Bottom,
			Visible = false,
		};
		_caption.SetAnchorsPreset(Control.LayoutPreset.FullRect);
		_caption.AnchorBottom = 0.875f;
		_caption.AddThemeColorOverride("font_color", Colors.White);
		_caption.AddThemeColorOverride("font_outline_color", Colors.Black);
		layer.AddChild(_caption);

		_sound = new AudioStreamPlayer { Name = "VideoSound" };
		AddChild(_sound);

		// Second destination for the same planes and material: a UI element's rect instead of
		// the screen. The SubViewport makes it a sampleable Texture2D.
		_embedded = new SubViewport
		{
			Name = "VideoEmbed",
			RenderTargetUpdateMode = SubViewport.UpdateMode.Disabled,
			RenderTargetClearMode = SubViewport.ClearMode.Always,
			TransparentBg = false,
			Disable3D = true,
			Size = new Vector2I(2, 2),
		};
		AddChild(_embedded);

		// Stretched, never letterboxed: the guest's draw (0x82A41F10) never reads the movie's
		// own width or height.
		_embeddedView = new TextureRect
		{
			Name = "EmbedView",
			ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize,
			StretchMode = TextureRect.StretchModeEnum.Scale,
			Material = _material,
		};
		_embeddedView.SetAnchorsPreset(Control.LayoutPreset.FullRect);
		_embedded.AddChild(_embeddedView);
	}

	private SubViewport _embedded = null!;
	private TextureRect _embeddedView = null!;
	private ColorRect _backdrop = null!;
	private Label _caption = null!;

	/// <summary>Shows the caption the guest states over its movie while a movie plays.</summary>
	private void FollowCaption()
	{
		string line = _decoder is not null ? HostBridge.GetMovieCaption(out _) : string.Empty;
		bool show = line.Length != 0;
		if (show && _caption.Text != line)
		{
			_caption.Text = line;
		}

		if (show)
		{
			int size = Mathf.Max(12, Mathf.RoundToInt(GetViewport().GetVisibleRect().Size.Y * 28f / 720f));
			_caption.AddThemeFontSizeOverride("font_size", size);
			_caption.AddThemeConstantOverride("outline_size", Mathf.Max(2, size / 8));
		}

		if (_caption.Visible != show)
		{
			_caption.Visible = show;
		}
	}

	/// <summary>
	/// Where the movie is going: an element ordinal, or -1 for the screen. Set by
	/// <see cref="Refii.Game.GameUi"/> — a sprite with a non-empty `Movie` string hosts it.
	/// </summary>
	public int EmbedOrdinal { get; set; } = -1;

	/// <summary>
	/// Whether the guest asked for this movie to cover the screen, from the rect it states after
	/// every open (`sub_82A41E30`, via <see cref="HostBridge.GetMovieRect"/>).
	///
	/// The rect is LEFT, TOP, RIGHT, BOTTOM — four ints converted to floats at B+8/+12/+16/+20
	/// (0x82a41e58 / e78 / e98 / eb8) — not x/y/w/h. Judged by WIDTH, because height cannot be
	/// the test: the two front-end owners both state the full backbuffer WIDTH and differ only
	/// in the height they letterbox to. The startup queue's constructor `sub_82389040` states
	/// `{0, 0, BackBufferWidth, BackBufferHeight}` unconditionally at 0x82389148, with no
	/// widescreen branch at all; the attract movie's `sub_82388ED0` states
	/// `{0, H/8, W, 7H/8}` in 4:3 and `{0, 0, W, H}` in widescreen. Only the cutscene player
	/// and the UI sprite's movie item state a sub-rect, and those are the embedded cases.
	///
	/// KNOWN LIMIT: the threshold is a fraction of the guest's 2D screen space while the rect
	/// is in BACKBUFFER units. They agree because the guest's canvas IS the backbuffer, but a
	/// backbuffer narrower than 960 would read every fullscreen movie as embedded. The guest
	/// rounds its width up to a multiple of 160 (`sub_82B6EBC0`), so this is a real edge rather
	/// than an impossible one.
	///
	/// No rect yet answers true rather than blanking the movie. The rect is the ARGUMENT of the
	/// guest's `sub_82A41E30`, handed over by the payload hook, so "none" means exactly that:
	/// no live player, or a player the guest has not stated a rect for yet.
	/// </summary>
	public bool StatedFullscreen() => StatedFullscreenIfKnown() ?? true;

	/// <summary>
	/// <see cref="StatedFullscreen"/>, or null while the guest has a live player it has not
	/// stated a rect for — 12 to 29 instructions after the open, on the guest's own thread. A
	/// decision that is made ONCE per movie waits on this instead of taking the default.
	/// </summary>
	public bool? StatedFullscreenIfKnown()
	{
		if (HostBridge.GetMovieRect() is { } rect)
		{
			// Two corners, either order (the UI sprite's component states its element's).
			return System.Math.Abs(rect.Size.X) >= GuestScreenWidth * 0.75f;
		}

		return HostBridge.MovieState() == HostBridge.MoviePlayback.None ? true : null;
	}

	/// <summary>The guest's 2D screen space, which its own UI is authored against.</summary>
	private const float GuestScreenWidth = 1280f;

	/// <summary>
	/// A LIVE guest player states a fullscreen rect. Unlike <see cref="StatedFullscreen"/>,
	/// no player answers false: a movie the host chose (the ability preview) has no guest
	/// rect and belongs in its element.
	/// </summary>
	/// <remarks>
	/// The in-game cutscene player (`sub_823C1658`, flags 0x4400) opens the intro through the
	/// same `sub_82A41B48` and states `{0, 0, W, H}` through the same `sub_82A41E30` as the
	/// front-end players; the guest also puts a `Movie` sprite up, which is only where its own
	/// draw would have painted the frame. That sprite hosted the intro in the UI viewport, at
	/// layer 5 under the loading screen at 8 — the intro plays WHILE the childhood level
	/// loads — and, being "embedded", it looped and never retired the guest's player, whose
	/// state machine advances 3->4 off the done byte (`823c18d0 lbz r11, 0xDD`). The stated
	/// rect decides: fullscreen goes on the video layer and ends like every other movie.
	/// </remarks>
	private bool GuestStatesFullscreen() =>
		HostBridge.GetMovieRect() is { } rect &&
		System.Math.Abs(rect.Size.X) >= GuestScreenWidth * 0.75f;

	/// <summary>Where the frame goes: the video layer, or the element hosting it.</summary>
	private bool OnVideoLayer() =>
		!_decoderIsHost && (EmbedOrdinal < 0 ? StatedFullscreen() : GuestStatesFullscreen());

	/// <summary>
	/// The decoder holds a movie the HOST chose (<see cref="PlayEmbedded"/>): it belongs in its
	/// element and nowhere else. With no live guest player <see cref="StatedFullscreen"/> answers
	/// true, so a detached preview read as fullscreen, skipped the "element gone" stop and drew on
	/// the video layer over everything until it ended — the rogue fullscreen ability movie.
	/// </summary>
	private bool _decoderIsHost;

	/// <summary>A guest open that arrived while the host's preview played, held until its rect says
	/// what it is: fullscreen replaces the preview, a UI sprite's movie (the guest's own frozen
	/// choice for the same card) is dropped.</summary>
	private byte[]? _heldGuestOpen;
	private ulong _lastVideoPollGuestFrame = ulong.MaxValue;

	/// <summary>The decoded frame as a texture a UI quad can sample, or null when not playing.</summary>
	public Texture2D? FrameTexture =>
		_decoder is null || EmbedOrdinal < 0 ? null : _embedded.GetTexture();

	public override void _Process(double delta)
	{
		using var _framePhase = Refii.Core.Engine_FramePhases.Measure("gamevideo");
		if (_decoder is not null) _lastPlayingFrame = Engine.GetProcessFrames();
		// Mirrored here so no site that toggles _view can miss the backdrop.
		_backdrop.Visible = _view.Visible;
		SubViewport.UpdateMode embedMode = _decoder is not null && EmbedOrdinal >= 0
			? SubViewport.UpdateMode.Always
			: SubViewport.UpdateMode.Disabled;
		if (_embedded.RenderTargetUpdateMode != embedMode)
		{
			_embedded.RenderTargetUpdateMode = embedMode;
		}

		if (HostBridge.TryGetAbiVersion() is null)
		{
			return;
		}

		ulong gf = Refii.Core.Engine_GuestFrame.Frame;
		if (_decoder is not null || Refii.Core.Engine_GuestFrame.Changed || gf != _lastVideoPollGuestFrame)
		{
			_lastVideoPollGuestFrame = gf;

			byte[]? requested = HostBridge.GetRequestedVideo(out uint generation, _lastRequest);
			if (generation != _lastRequest)
			{
				_lastRequest = generation;

				// A request carries either the loaded file or its path; the name wins wherever
				// there is one and the guest's buffer is only the fallback. `Engine_VideoLibrary`
				// indexes `art/videos` and every `.bik` ships loose, so the host can resolve
				// anything the guest can — and a failed `BinkOpen` leaves a null handle the guest
				// derefs twice a frame (`BinkDoFrame` 0x82A41F34, and 0x82A42244).
				string path = HostBridge.GetRequestedVideoName(out _);
				if (path.Length != 0 && ResolveMovie(path) is { } byName)
				{
					requested = byName;
				}

				if (_decoderIsHost && HasHostMovie)
				{
					_heldGuestOpen = requested;
				}
				else
				{
					StartVideo(requested);
				}
			}
		}

		if (_heldGuestOpen is { } held && StatedFullscreenIfKnown() is { } fullscreen)
		{
			_heldGuestOpen = null;
			if (fullscreen || !HasHostMovie)
			{
				StartVideo(held);
			}
			else
			{
				GD.Print("[game-video] the guest's own preview open is dropped — the host names the card's movie");
			}
		}

		AdvanceVideo(delta);
		FollowCaption();

		if (VideoSkip && _decoder is not null && !HasHostMovie && OnVideoLayer() && !(GuestDecidesSkip && !_playingAhead))
		{
			_skipPlayClock += delta;
			bool mouse = GameInput.PointerLive && Input.IsMouseButtonPressed(MouseButton.Left);
			bool a = GameInput.AHeld;

			// A press held across the window taking focus is released before it skips.
			if (GameInput.DevicesLive && !_skipDevicesLive)
			{
				_skipMouseArmed = false;
				_skipAArmed = false;
			}

			_skipDevicesLive = GameInput.DevicesLive;
			if (!mouse)
			{
				_skipMouseArmed = true;
			}
			if (!a)
			{
				_skipAArmed = true;
			}

			if (_skipPlayClock >= VideoSkipAfter
				&& ((_skipMouseArmed && mouse) || (_skipAArmed && a)))
			{
				Skip(_skipMouseArmed && mouse ? "player: mouse" : "player: A");
			}
		}

		// The host of an embedded movie is gone — the sprite no longer states a movie, or its
		// presentation is down — so the decoder goes with it; a fullscreen movie ends on its own.
		bool embedded = EmbedOrdinal >= 0;
		if (_decoder is not null &&
			((_decoderIsHost && !HasHostMovie) || (_wasEmbedded && !embedded && !_decoderIsHost && !StatedFullscreen())))
		{
			GD.Print("[game-video] the element hosting the movie is gone — stopped");
			StopVideo();
		}

		_wasEmbedded = embedded;
	}

	private bool _wasEmbedded;

	/// <summary>Whether the devices were live when the skip last looked (<see cref="GameInput.DevicesLive"/>).</summary>
	private bool _skipDevicesLive = true;

	/// <summary>
	/// PLAYS A MOVIE THE HOST CHOSE, on the element the host names.
	///
	/// The abilities page needs this because the guest cannot answer for it any more. Its slot-3
	/// tick only swaps the `.bik` on a frame where the packed row hash at `screen+624` changed,
	/// and that hash is the guest's OWN highlight — which stops moving the moment Godot owns the
	/// cursor. So the guest picked exactly one movie, the first row's, and every other ability
	/// kept showing it.
	///
	/// Naming the file is the page's job (`Engine_UiAbilityPage.MovieFor`); opening it goes
	/// through the same library that resolves a movie the guest names, so there is one reader.
	/// Re-asking with the same path is free — the decoder is only replaced when the name changes.
	/// </summary>
	public void PlayEmbedded(string path, int ordinal)
	{
		if (path.Length == 0)
		{
			return;
		}

		// The SAME ask never reopens — playing OR already played. The original plays a
		// preview once per showing and hands the still back; a decoder-gated latch reopened
		// the film every time it ended, which looped it. A row change is a different path
		// and opens fresh.
		if (string.Equals(path, _hostMovie, System.StringComparison.OrdinalIgnoreCase))
		{
			EmbedOrdinal = ordinal;
			return;
		}

		if (ResolveMovie(path) is not { } bytes)
		{
			// Remembered anyway: a name that is not in the library will not be there next frame
			// either, and retrying it every frame would log the same warning at frame rate.
			_hostMovie = path;
			return;
		}

		_hostMovie = path;
		EmbedOrdinal = ordinal;
		StartVideo(bytes);
		_decoderIsHost = _decoder is not null;
		_view.Visible = false;
	}

	/// <summary>Drops the host's movie when the page that asked for it is gone.</summary>
	public void StopEmbedded()
	{
		if (_hostMovie.Length == 0)
		{
			return;
		}

		_hostMovie = string.Empty;
		EmbedOrdinal = -1;
		StopVideo();
	}

	/// <summary>
	/// DETACH the host preview without disposing anything: the latch is cleared so a return to
	/// the screen replays it, and the ordinal is dropped so GameVideo's own _Process notices
	/// (`EmbedOrdinal < 0`) and runs the single, owning `StopVideo`. GameUi calls this instead
	/// of `StopEmbedded` so the decoder is freed in exactly one place — see the heap-corruption
	/// note in GameUi._Process.
	/// </summary>
	public void DetachHostMovie()
	{
		_hostMovie = string.Empty;
		EmbedOrdinal = -1;
	}

	/// <summary>Which movie the host last asked for, so an unchanged ask costs no reopen.</summary>
	private string _hostMovie = string.Empty;

	/// <summary>True while the HOST's own embedded ask stands — playing, or finished and
	/// latched on its still. What the orphan teardown in GameUi tests (so it never touches a
	/// guest-named movie), and what clears the latch on leaving the screen so a return
	/// showing plays the preview once again.</summary>
	public bool HasHostMovie => _hostMovie.Length != 0;

	/// <summary>
	/// Reads a movie the guest named rather than loaded, through the same library the editor
	/// uses. The guest path is a console one ("game:\data\art\videos\x.bik"); the library keys
	/// on the file name, so neither the device prefix nor the separators are translated.
	/// </summary>
	private byte[]? ResolveMovie(string guestPath)
	{
		_library ??= Engine_VideoLibrary.Load(Engine_GameData.Resolve());

		byte[]? bytes = _library.Read(guestPath);
		if (bytes is null)
		{
			GD.PushWarning($"[game-video] the guest asked for '{guestPath}', " +
				$"which is not in {_library.Directory}");
		}
		else
		{
			GD.Print($"[game-video] guest asked for '{guestPath}'");
		}

		return bytes;
	}

	private Engine_VideoLibrary? _library;

	/// <summary>
	/// Plays the .bik the guest just opened, from the buffer it handed BinkOpen.
	/// </summary>
	private void StartVideo(byte[]? requested)
	{
		if (TakenAhead(requested)) return;
		// A movie the guest replaced before we finished showing it. `FinishMovie` is deliberately
		// NOT called: the open has already republished `g_bink_player`, so it would retire the
		// movie starting rather than the one being cut. Said out loud because it is otherwise
		// invisible — one run played three movies and logged one finish, and two of those were
		// this, not a movie left running.
		if (_decoder is not null)
		{
			GD.Print($"[game-video] movie {MoviesRequested} was cut short — the guest opened " +
				"another before this one reached its last frame");
		}

		_decoder?.Dispose();
		_decoder = null;
		_decoderIsHost = false;
		_view.Visible = false;
		StopSound();

		if (requested is null || requested.Length == 0)
		{
			return;
		}

		_decoder = Engine_BinkDecoder.Open(requested, out string error);
		if (_decoder is null)
		{
			GD.PushWarning($"[game-video] could not decode the guest's movie: {error}");
			return;
		}

		Allocate(_decoder);
		StartSound();
		_frameClock = 0.0;
		_skipMouseArmed = false;
		_skipAArmed = false;
		_skipPlayClock = 0.0;
		++MoviesRequested;
		GD.Print($"[game-video] playing {_decoder.Width}x{_decoder.Height}, " +
			$"{_decoder.FrameCount} frames @ {1.0 / _decoder.FrameSeconds:F2} fps");
		EmitSignal(SignalName.MovieStarted, _decoder.FrameCount);
	}

	/// <summary>Takes the current movie off screen and releases its decoder.</summary>
	private void StopVideo()
	{
		_decoder?.Dispose();
		_decoder = null;
		_decoderIsHost = false;
		_view.Visible = false;
		StopSound();
		EmitSignal(SignalName.MovieFinished);
	}

	/// <summary>
	/// The movie's sound: the tracks the guest states, decoded by the same decoder as the
	/// picture and mixed by it, played through a generator at the tracks' own rate.
	/// </summary>
	private AudioStreamPlayer _sound = null!;
	private AudioStreamGeneratorPlayback? _soundPlayback;
	private Vector2[] _soundPush = Array.Empty<Vector2>();
	private readonly float[] _soundPcm = new float[2 * 8192];
	private readonly uint[] _trackIds = new uint[8];
	private readonly int[] _trackSelect = new int[8];
	private readonly float[] _trackVolumes = new float[8];

	/// <summary>Generator capacity: a four-frame catch-up burst of a 25 fps movie, twice over.</summary>
	private const float SoundBufferSeconds = 0.5f;

	/// <summary>
	/// Opens the sound of the movie just started, from what the guest stated at its open
	/// (<see cref="HostBridge.GetMovieSound"/>). A movie the HOST chose has no guest open
	/// behind it and plays silent, as the guest opens its own previews.
	/// </summary>
	private void StartSound()
	{
		StopSound();
		if (_decoder is null || HasHostMovie || _decoder.AudioTrackCount == 0)
		{
			return;
		}

		bool audible = HostBridge.GetMovieSound(_trackIds, _trackVolumes, out int count);
		if (!audible || count == 0)
		{
			GD.Print("[game-video] sound: the guest opened this movie silent");
			return;
		}

		for (int i = 0; i < count; i++)
		{
			_trackSelect[i] = (int)_trackIds[i];
		}

		int matched = _decoder.SelectAudio(_trackSelect, count);
		string stated = string.Join(",", _trackIds[..count]);
		if (matched == 0 || _decoder.AudioRate == 0)
		{
			GD.PushWarning($"[game-video] sound: the guest stated track ids {stated} and the " +
				$"file carries none of them ({_decoder.AudioTrackCount} tracks)");
			return;
		}

		_sound.Stream = new AudioStreamGenerator
		{
			MixRate = _decoder.AudioRate,
			BufferLength = SoundBufferSeconds,
		};
		_sound.Play();
		_soundPlayback = _sound.GetStreamPlayback() as AudioStreamGeneratorPlayback;
		GD.Print($"[game-video] sound: track ids {stated} stated, {matched} of {count} in the " +
			$"file ({_decoder.AudioTrackCount} tracks), {_decoder.AudioRate} Hz");
	}

	/// <summary>Cuts the sound now. A movie that reaches its own end is left to play out.</summary>
	private void StopSound()
	{
		_soundPlayback = null;
		_sound.Stop();
	}

	/// <summary>
	/// Moves decoded sound to the generator, as much as it has room for; the rest stays
	/// queued in the decoder. Volumes are re-read every call because the guest restates them.
	/// </summary>
	private void PumpSound()
	{
		if (_decoder is null || _soundPlayback is null)
		{
			return;
		}

		// The guest's stated track volumes times the fold's front weight: on the console the
		// movie's voices went through the same mastering voice as every other sound, so the
		// host-decoded copy takes the same scale as the guest's mix.
		float front = HostBridge.AudioFrontGain((uint)Refii.Audio.Engine_AudioOutput.ActiveOutputChannels);
		HostBridge.GetMovieSound(_trackIds, _trackVolumes, out int count);
		for (int i = 0; i < count; i++)
		{
			_decoder.SetAudioVolume((int)_trackIds[i], _trackVolumes[i] * front);
		}

		while (true)
		{
			int room = _soundPlayback.GetFramesAvailable();
			int frames = room > 0 ? _decoder.TakeAudio(_soundPcm, room) : 0;
			if (frames <= 0)
			{
				return;
			}

			// PushBuffer takes a whole array, so the scratch is sized to the push.
			if (_soundPush.Length != frames)
			{
				_soundPush = new Vector2[frames];
			}

			for (int i = 0; i < frames; i++)
			{
				_soundPush[i] = new Vector2(_soundPcm[i * 2], _soundPcm[(i * 2) + 1]);
			}

			_soundPlayback.PushBuffer(_soundPush);
		}
	}

	private void AdvanceVideo(double delta)
	{
		if (_decoder is null)
		{
			return;
		}

		// Paced by the file's own frame rate rather than the display's: a 25 fps logo
		// stepped once per drawn frame would play at more than double speed.
		_frameClock += delta;
		if (_frameClock < _decoder.FrameSeconds)
		{
			PumpSound();
			return;
		}

		// Drain the clock, do not consume one frame from it: decoding one frame per host frame
		// makes the movie play slower than real time whenever a host frame outlasts a movie
		// frame, and the guest gates its startup sequence on this clock. Decode until caught
		// up and upload only the frame that lands on screen; intermediate frames are dropped.
		int chromaWidth = 0;
		int chromaHeight = 0;
		int decoded = 0;
		bool ended = false;

		// The guest decides skippability itself (its player holds a threshold and an elapsed
		// accumulator; its skip sites set the flag) and Godot feeds the real button through
		// XInput, so the host only has to notice: a movie the guest retired would otherwise
		// keep playing. REFII_VIDEO_FOLLOW_SKIP=0 ends movies on our decode alone.
		if (FollowGuestSkip && HostBridge.MovieState() == HostBridge.MoviePlayback.EndedByGuest)
		{
			Skip("the guest skipped it");
			return;
		}

		while (_frameClock >= _decoder.FrameSeconds && decoded < MaxCatchUpFrames)
		{
			_frameClock -= _decoder.FrameSeconds;
			if (!_decoder.NextFrame(_y, _u, _v, out chromaWidth, out chromaHeight))
			{
				ended = true;
				break;
			}

			++decoded;
		}

		// Before any of the endings below disposes the decoder: the last frames' sound is
		// still queued in it.
		PumpSound();

		// A pause past the catch-up cap must not leave debt that plays out as a fast-forward;
		// dropping the remainder resynchronises to now, where the guest already is.
		if (_frameClock >= _decoder.FrameSeconds)
		{
			_frameClock = 0.0;
		}

		if (ended && (HasHostMovie || _decoderIsHost))
		{
			// THE HOST'S PREVIEW PLAYS ONCE and hands the still back — the original's own
			// behaviour on the abilities page. `_hostMovie` stays latched so the per-frame
			// ask does not reopen it; a row change names a different path and does.
			// `FinishMovie` is deliberately NOT sent: there is no guest player to retire and
			// the startup bookkeeping is not this movie's.
			_decoder.Dispose();
			_decoder = null;
			_decoderIsHost = false;
			_view.Visible = false;
			GD.Print("[game-video] embedded preview finished — the still stands");
			return;
		}

		if (ended && EmbedOrdinal >= 0 && !GuestStatesFullscreen())
		{
			// AN EMBEDDED MOVIE LOOPS. The UI sprite's movie item never reads the done byte
			// (`B+221` has no reader in the UI path) and Bink wraps at the last frame, so the
			// ability preview plays until the item is destroyed — a selection change or leaving
			// the screen, both of which arrive here as the host losing the movie.
			//
			// ONLY AN EMBEDDED ONE. This used to loop on `!StatedFullscreen()` as well, as an
			// early stand-in for "embedded" — the rect is known on the first frame while
			// `EmbedOrdinal` is only sampled a few times a second. It is not the same statement,
			// and the failure was not symmetric: a FULLSCREEN movie that took this branch never
			// ended at all. It never called `FinishMovie`, so the guest's player stayed live, and
			// it kept decoding over the title and the menu. Three of six runs left a startup logo
			// unfinished that way.
			//
			// And the rect could not have said "embedded" for a startup logo anyway. The queue's
			// constructor `sub_82389040` states `{left 0, top 0, right BackBufferWidth, bottom
			// BackBufferHeight}` unconditionally at 0x82389148 — the full backbuffer, with no
			// widescreen branch — so a sub-width rect for one of these is never the guest
			// speaking. It is a rect read before the guest wrote it; see StatedFullscreen.
			//
			// Dropping the stand-in costs an embedded movie that reaches its last frame before
			// the follower has named its element: it stops instead of wrapping. That window is
			// well under a second against previews several seconds long, and the wrong answer
			// there is a preview that does not loop rather than a screen that will not clear.
			ReportLoop();

			_decoder.Rewind();
			_frameClock = 0.0;
			return;
		}

		if (ended)
		{
			// End of the movie: stop drawing rather than freezing on the last frame. The backdrop
			// goes in the same frame: mirrored only at the top of the next one, it drew a black frame.
			bool wasAhead = _playingAhead;
			_playingAhead = false;
			_decoder.Dispose();
			_decoder = null;
			_view.Visible = _backdrop.Visible = false;
			++MoviesFinished;

			// Tell the guest, or it never advances: its startup sequence blocks until every
			// movie has played, and it would otherwise decide that from its own Bink decode.
			uint retired = wasAhead ? 0u : HostBridge.FinishMovie();
			GD.Print(wasAhead
				? "[game-video] finished pre-played startup video"
				: $"[game-video] finished" +
					(retired != 0 ? $"; retired the guest's player 0x{retired:X8}" : string.Empty));
			EmitSignal(SignalName.MovieFinished);
			return;
		}

		if (decoded == 0)
		{
			return;  // caught up without a new frame — nothing to upload
		}

		if (_luma is null || _chromaU is null || _chromaV is null)
		{
			return;
		}

		if (Refii.Core.Engine_RdHealth.IsDeviceLost ||
			!IsTextureReady(_luma, "GameVideo.AdvanceVideo.luma") ||
			!IsTextureReady(_chromaU, "GameVideo.AdvanceVideo.chromaU") ||
			!IsTextureReady(_chromaV, "GameVideo.AdvanceVideo.chromaV"))
		{
			if (!_reportedInvalidTextures)
			{
				_reportedInvalidTextures = true;
				GD.PushWarning("[game-video] video GPU texture RD handle is invalid; stopping movie playback");
			}
			Skip("video GPU texture unavailable");
			return;
		}

		Refii.Textures.Engine_TextureUpload.UpdateFromData(_luma, _decoder.Width, _decoder.Height, false, Image.Format.R8, _y);
		Refii.Textures.Engine_TextureUpload.UpdateFromData(_chromaU, chromaWidth, chromaHeight, false, Image.Format.R8, _u);
		Refii.Textures.Engine_TextureUpload.UpdateFromData(_chromaV, chromaWidth, chromaHeight, false, Image.Format.R8, _v);

		// An embedded movie must not also paint the screen — the two share one material. A
		// hosting element keeps it off unless the guest's live player states a fullscreen
		// rect: that is the cutscene player, and the video layer sits above the loading
		// screen and the UI, which is where the guest's own fullscreen draw lands.
		_embeddedView.Texture = _luma;
		_view.Visible = OnVideoLayer();

		// Deterministic capture: keyed on frame count, not a wall-clock moment.
		++_shownFrames;
		string shot = OS.GetEnvironment("REFII_VIDEO_FRAME_SHOT");
		if (shot.Length != 0 && _shownFrames == 40)
		{
			// Deferred: the texture updates above are not on screen until this frame is
			// actually drawn, so grabbing the viewport now would capture the previous one.
			CallDeferred(nameof(SaveShot), shot);
		}
	}

	private int _shownFrames;

	/// <summary>
	/// Says WHY a movie went round again, the first time each movie does it — the rect the
	/// guest stated, whether a UI element is hosting it, and the guest's own playback state.
	/// One line, on the frame the decision is made, so a looping startup logo is not something
	/// that has to be inferred from a missing "finished".
	/// </summary>
	private void ReportLoop()
	{
		if (_reportedLoop == MoviesRequested)
		{
			return;
		}

		_reportedLoop = MoviesRequested;
		Rect2? rect = HostBridge.GetMovieRect();
		GD.Print($"[game-video] movie {MoviesRequested} reached its last frame and LOOPED — " +
			$"embedOrdinal {EmbedOrdinal}, " +
			(rect is { } stated
				? $"stated rect {stated.Position.X},{stated.Position.Y} " +
				  $"{stated.Size.X}x{stated.Size.Y} (fullscreen needs width >= " +
				  $"{GuestScreenWidth * 0.75f})"
				: "NO STATED RECT (no live guest player)") +
			$", guest says {HostBridge.MovieState()}");
	}

	private int _reportedLoop = -1;

	private void SaveShot(string path)
	{
		Image image = GetViewport().GetTexture().GetImage();
		System.IO.Directory.CreateDirectory(System.IO.Path.GetDirectoryName(path)!);
		GD.Print($"[game-video] frame shot -> {path} ({image.SavePng(path)})");
	}

	private int _allocatedWidth;
	private int _allocatedHeight;
	private bool _reportedInvalidTextures;

	/// <summary>Validate each movie plane without forcing a render-thread sync on Vulkan.</summary>
	private static bool IsTextureReady(ImageTexture? tex, string context = "GameVideo.IsTextureReady")
	{
		if (tex is null || Refii.Core.Engine_RdHealth.IsDeviceLost)
		{
			return false;
		}

		Rid rid = tex.GetRid();
		return Refii.Core.Engine_RdHealth.CheckTextureValid(rid, context,
			verifyRdBacking: Refii.Textures.Engine_TextureUpload.VerifyRdBackingOnCallerThread);
	}

	private void Allocate(Engine_BinkDecoder decoder)
	{
		if (decoder.Width <= 0 || decoder.Height <= 0 || Refii.Core.Engine_RdHealth.IsDeviceLost)
		{
			return;
		}

		int chromaWidth = (decoder.Width + 1) / 2;
		int chromaHeight = (decoder.Height + 1) / 2;

		if (decoder.Width == _allocatedWidth && decoder.Height == _allocatedHeight &&
			IsTextureReady(_luma, "GameVideo.Allocate.reuseLuma") &&
			IsTextureReady(_chromaU, "GameVideo.Allocate.reuseChromaU") &&
			IsTextureReady(_chromaV, "GameVideo.Allocate.reuseChromaV") &&
			_y is not null && _u is not null && _v is not null)
		{
			_embedded.Size = new Vector2I(decoder.Width, decoder.Height);
			_view.Texture = _luma;
			_reportedInvalidTextures = false;
			return;
		}

		// Buffers sized exactly to their planes: image data must match the texture layout on UpdateFromData.
		_y = new byte[decoder.Width * decoder.Height];
		_u = new byte[chromaWidth * chromaHeight];
		_v = new byte[chromaWidth * chromaHeight];

		var lumaImage = Image.CreateEmpty(decoder.Width, decoder.Height, false, Image.Format.R8);
		var chromaUImage = Image.CreateEmpty(chromaWidth, chromaHeight, false, Image.Format.R8);
		var chromaVImage = Image.CreateEmpty(chromaWidth, chromaHeight, false, Image.Format.R8);

		_luma = Refii.Textures.Engine_TextureUpload.CreateTexture(lumaImage);
		_chromaU = Refii.Textures.Engine_TextureUpload.CreateTexture(chromaUImage);
		_chromaV = Refii.Textures.Engine_TextureUpload.CreateTexture(chromaVImage);

		if (!IsTextureReady(_luma, "GameVideo.Allocate.luma") ||
			!IsTextureReady(_chromaU, "GameVideo.Allocate.chromaU") ||
			!IsTextureReady(_chromaV, "GameVideo.Allocate.chromaV"))
		{
			if (!_reportedInvalidTextures)
			{
				_reportedInvalidTextures = true;
				GD.PushWarning("[game-video] GPU texture allocation failed (device lost or out of memory); skipping video playback");
			}
			_luma = null;
			_chromaU = null;
			_chromaV = null;
			_allocatedWidth = 0;
			_allocatedHeight = 0;
			return;
		}

		_allocatedWidth = decoder.Width;
		_allocatedHeight = decoder.Height;
		_reportedInvalidTextures = false;
		_embedded.Size = new Vector2I(decoder.Width, decoder.Height);
		_view.Texture = _luma;
		_material.SetShaderParameter("luma", _luma);
		_material.SetShaderParameter("chroma_r", _chromaV);
		_material.SetShaderParameter("chroma_b", _chromaU);
	}

	public override void _ExitTree() => _decoder?.Dispose();

	private readonly System.Collections.Generic.List<byte[]> _ahead = new();
	private bool _startingAhead;
	private bool _playingAhead;

	/// <summary>Every movie the guest asks for, with the bytes it would play; the host learns its startup videos from these.</summary>
	public Action<byte[]>? GuestRequested { get; set; }

	/// <summary>Whether the movie on screen is one the host started ahead of the guest.</summary>
	public bool PlayingAhead => _playingAhead && _decoder is not null;

	/// <summary>The videos the host will play ahead, so a request of the guest's for one is not shown twice.</summary>
	public void ExpectAhead(byte[] bik) => _ahead.Add(bik);

	/// <summary>Plays <paramref name="bik"/> now, with its first sound track.</summary>
	public void PlayAhead(byte[] bik)
	{
		_startingAhead = true;
		StartVideo(bik);
		_startingAhead = false;
		_playingAhead = _decoder is not null;
		if (_decoder is null || _soundPlayback is not null || _decoder.AudioTrackCount == 0) return;
		_trackSelect[0] = 0;
		if (_decoder.SelectAudio(_trackSelect, 1) == 0 || _decoder.AudioRate == 0) return;
		_sound.Stream = new AudioStreamGenerator { MixRate = _decoder.AudioRate, BufferLength = SoundBufferSeconds };
		_sound.Play();
		_soundPlayback = _sound.GetStreamPlayback() as AudioStreamGeneratorPlayback;
	}

	/// <summary>The hook in <see cref="StartVideo"/>: whether this request of the guest's is a video played ahead.</summary>
	private bool TakenAhead(byte[]? requested)
	{
		if (_startingAhead || requested is null) return false;
		GuestRequested?.Invoke(requested);
		foreach (byte[] bik in _ahead)
		{
			if (bik.AsSpan().SequenceEqual(requested))
			{
				GD.Print($"[game-video] the guest asked for a video played ahead ({requested.Length} bytes); not shown again");
				return true;
			}
		}

		_playingAhead = false;
		return false;
	}
}
