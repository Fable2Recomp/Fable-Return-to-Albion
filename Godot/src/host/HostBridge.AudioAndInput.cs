using Godot;
using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Text;
using Refii.Core;
using Refii.Text;
using Refii.Ui;

using static Refii.Ui.Engine_UiModel;

namespace Refii.Host;

public static partial class HostBridge
{
	/// <summary>
	/// Publishes one controller's state in the guest's units: X_INPUT_GAMEPAD_* button bits,
	/// triggers 0..255, sticks -32768..32767 with +Y up. Callers convert; see GameInput.
	/// </summary>
	public static void SetControllerState(
		int userIndex, bool connected, uint buttons, uint leftTrigger, uint rightTrigger,
		int thumbLx, int thumbLy, int thumbRx, int thumbRy) =>
		RefiiHostSetControllerState(
			(uint)userIndex, connected ? 1 : 0, buttons, leftTrigger, rightTrigger,
			thumbLx, thumbLy, thumbRx, thumbRy);

	/// <summary>
	/// Copies the .bik buffer the guest handed to BinkOpen (the startup logos). Movies opened by
	/// name return null here; see <see cref="GetRequestedVideoName"/>.
	/// </summary>
	public static byte[]? GetRequestedVideo(out uint generation) =>
		GetRequestedVideo(out generation, uint.MaxValue);

	/// <summary>
	/// The requested movie's bytes, or null without a copy when its generation is still
	/// <paramref name="unlessGeneration"/>. The guest keeps stating the last request after the
	/// movie ends, and copying a whole .bik out of guest memory every frame cost 25 ms and tens
	/// of megabytes of garbage per frame in the world (measured 2026-09-04).
	/// </summary>
	public static byte[]? GetRequestedVideo(out uint generation, uint unlessGeneration)
	{
		uint size = 0;
		uint gen = 0;
		if (RefiiHostGetRequestedVideo(null, 0, out size, out gen) == 0 || size == 0)
		{
			generation = gen;
			return null;
		}

		if (gen == unlessGeneration)
		{
			generation = gen;
			return null;
		}

		var buffer = new byte[size];
		int ok = RefiiHostGetRequestedVideo(buffer, size, out size, out gen);
		generation = gen;
		return ok != 0 ? buffer : null;
	}

	/// <summary>
	/// The path the guest handed to BinkOpen when it opened a movie by name; empty when the
	/// request carried bytes. Generation is shared with <see cref="GetRequestedVideo"/>.
	/// </summary>
	public static string GetRequestedVideoName(out uint generation)
	{
		var buffer = new byte[512];
		uint length = RefiiHostGetRequestedVideoName(buffer, (uint)buffer.Length, out generation);
		return length == 0 ? string.Empty : System.Text.Encoding.ASCII.GetString(buffer, 0, (int)length);
	}

	/// <summary>
	/// The sound the guest states for the movie it last opened: whether it is audible (the
	/// opener's `sound` argument), which Bink track IDS play (its `BinkSetSoundTrack`), and the
	/// linear volume it states for each (`sub_82A41D88`), which can change during playback.
	/// </summary>
	public static bool GetMovieSound(uint[] ids, float[] volumes, out int count)
	{
		count = (int)RefiiHostGetMovieSound(
			out uint sound, ids, volumes, (uint)Math.Min(ids.Length, volumes.Length));
		return sound != 0;
	}

	/// <summary>
	/// Tells the guest the host's movie has finished. Returns the player address retired, or 0.
	/// </summary>
	public static uint FinishMovie() => RefiiHostFinishMovie();

	/// <summary>
	/// One of the guest's XAudio source voices. Layout mirrors <c>refii::vfs::VoiceRecord</c>
	/// (static_asserted natively).
	/// </summary>
	[StructLayout(LayoutKind.Sequential)]
	public struct GuestVoice
	{
		/// <summary>The guest's voice pointer. Unique only together with Generation.</summary>
		public uint Handle;

		/// <summary>Bumped per voice creation; the guest reuses handles.</summary>
		public uint Generation;

		public uint SampleRate;
		public uint Channels;

		/// <summary>Non-zero between the guest's Start and Stop.</summary>
		public uint Started;

		/// <summary>Set once the guest has destroyed the voice.</summary>
		public uint Retired;

		/// <summary>Linear amplitude, 1.0 unity.</summary>
		public float Volume;

		/// <summary>
		/// Frequency ratio (Godot's PitchScale). The guest states octaves; CSourceStream::SetPitch
		/// stores <c>powf(2.0f, arg)</c>, converted natively.
		/// </summary>
		public float PitchRatio;

		/// <summary>PCM bytes waiting to be drained for this voice.</summary>
		public uint QueuedBytes;

		/// <summary>Bumped per submit, so a consumer can spot buffers it missed.</summary>
		public uint SubmittedSeq;

		/// <summary>
		/// The guest's X3DAudio matrix (XAudioSetChannelVolumes) folded to a stereo balance.
		/// </summary>
		public float PanLeft;

		/// <inheritdoc cref="PanLeft"/>
		public float PanRight;
	}

	[DllImport(Library)]
	private static extern uint RefiiHostAudioSampleRate();

	[DllImport(Library)]
	private static extern uint RefiiHostAudioSamplesPerFrame();

	[DllImport(Library)]
	private static extern float RefiiHostAudioFrontGain(uint channels);

	[DllImport(Library)]
	private static extern void RefiiHostAudioOutputConfigure(uint speakerPairs, uint mixRate);

	[DllImport(Library)]
	private static extern void RefiiHostAudioOutputDetach();

	[DllImport(Library)]
	private static extern void RefiiHostAudioOutputStats(
		out ulong outFramesPulled, out ulong outUnderrunSteps, out uint outChannels);

	[DllImport(Library)]
	private static extern void RefiiHostAudioStats(
		out uint outQueuedFrames, out ulong outPushed, out ulong outPopped,
		out ulong outDropped, out int outDriverInstalled);

	[DllImport(Library)]
	private static extern uint RefiiHostGetVoices([Out] GuestVoice[]? outVoices, uint capacity);

	[DllImport(Library)]
	private static extern uint RefiiHostTakeVoicePcm(
		uint handle, uint generation, [Out] byte[] outPcm, uint capacity);

	[DllImport(Library)]
	private static extern void RefiiHostSetVoicePlaybackOwned(int owned);

	/// <summary>The guest's output rate — 48000, stated by its mastering voice.</summary>
	public static uint AudioSampleRate() => RefiiHostAudioSampleRate();

	/// <summary>256 — one frame is 5.333 ms, so 187.5 frames a second.</summary>
	public static uint AudioSamplesPerFrame() => RefiiHostAudioSamplesPerFrame();

	/// <summary>
	/// The linear weight the output stage gives the guest's front channels for a device of
	/// <paramref name="channels"/> (2 folds, 6 passes through). Sound the host decodes itself is
	/// scaled by this so it sits at the level of the guest's mix.
	/// </summary>
	public static float AudioFrontGain(uint channels) => RefiiHostAudioFrontGain(channels);

	/// <summary>
	/// Tells the output stage how many speaker pairs the bus has (Godot's bus channel count: 1
	/// stereo, 2 for 3.1, 3 for 5.1, 4 for 7.1) and the mix rate, and attaches it to the guest's
	/// frame ring. Call before the effect's first mix step, and again if the device changes.
	/// </summary>
	public static void AudioOutputConfigure(uint speakerPairs, uint mixRate) =>
		RefiiHostAudioOutputConfigure(speakerPairs, mixRate);

	/// <summary>Detaches the output stage; the guest's frames are then dropped, not waited for.</summary>
	public static void AudioOutputDetach() => RefiiHostAudioOutputDetach();

	/// <summary>
	/// Frames the effect has pulled, mix steps it found the ring empty on once the guest was
	/// producing, and the channel count it is producing (2 or 6).
	/// </summary>
	public static void AudioOutputStats(out ulong framesPulled, out ulong underrunSteps, out uint channels) =>
		RefiiHostAudioOutputStats(out framesPulled, out underrunSteps, out channels);

	/// <summary>
	/// Audio health. <paramref name="pushed"/> settles at 187.5/s when the clock is right;
	/// <paramref name="dropped"/> climbing means nothing is draining.
	/// </summary>
	public static void AudioStats(
		out uint queuedFrames, out ulong pushed, out ulong popped, out ulong dropped,
		out bool driverInstalled)
	{
		RefiiHostAudioStats(out queuedFrames, out pushed, out popped, out dropped,
			out int installed);
		driverInstalled = installed != 0;
	}

	/// <summary>
	/// Snapshots the guest's live voices. Returns the number that exist, which may exceed
	/// the buffer — grow and ask again rather than lose voices.
	/// </summary>
	public static uint GetVoices(GuestVoice[]? outVoices)
	{
		uint total = RefiiHostGetVoices(outVoices, outVoices is null ? 0u : (uint)outVoices.Length);

		// The native side never reports a null handle, so a zeroed first record with a non-zero
		// count is a marshalling fault. Reported once.
		if (!_reportedVoiceMarshalFault && total > 0 && outVoices is not null &&
			outVoices.Length > 0 && outVoices[0].Handle == 0)
		{
			_reportedVoiceMarshalFault = true;
			GD.PushError(
				$"[audio] the bridge reported {total} voices but the first record came back " +
				"zeroed — the array is not reaching native code writable. Check [Out] on " +
				"RefiiHostGetVoices.");
		}

		return total;
	}

	private static bool _reportedVoiceMarshalFault;

	/// <summary>
	/// Drains one voice's PCM as interleaved 16-bit samples. A generation mismatch returns 0.
	/// </summary>
	public static uint TakeVoicePcm(uint handle, uint generation, byte[] outPcm) =>
		RefiiHostTakeVoicePcm(handle, generation, outPcm, (uint)outPcm.Length);

	/// <summary>
	/// Hands per-voice playback to Godot: the guest's mixed frame is discarded rather than
	/// queued, but its mixer keeps running and being credited (it remains the clock).
	/// </summary>
	public static void SetVoicePlaybackOwned(bool owned) =>
		RefiiHostSetVoicePlaybackOwned(owned ? 1 : 0);

	/// <summary>Whether the guest still wants the movie the host is showing.</summary>
	public enum MoviePlayback { None = 0, Wanted = 1, EndedByGuest = 2 }

	/// <summary>
	/// The guest's view of the movie in progress. Either side can end one: the host by running
	/// out of frames, the guest by finishing its own decode or by skipping.
	/// </summary>
	public static MoviePlayback MovieState() => (MoviePlayback)RefiiHostMovieState();

	/// <summary>
	/// Where the guest wants the live movie drawn, in its own 2D screen space — the rect it
	/// states right after every open and builds its own quad from. Null when no movie is live.
	/// </summary>
	/// <remarks>
	/// The fullscreen-vs-embedded answer, stated at OPEN: the fullscreen owners state the screen
	/// rect, the UI sprite owner states its element's.
	/// </remarks>
	public static Rect2? GetMovieRect()
	{
		if (TryGetAbiVersion() is null ||
			RefiiHostGetMovieRect(out float x0, out float y0, out float x1, out float y1) == 0)
		{
			return null;
		}

		return new Rect2(x0, y0, x1 - x0, y1 - y0);
	}

	/// <summary>
	/// The caption line the guest draws over its movie now (a story movie's timed lines), or empty;
	/// <paramref name="generation"/> changes whenever it does.
	/// </summary>
	public static string GetMovieCaption(out uint generation)
	{
		generation = 0;
		if (TryGetAbiVersion() is null)
		{
			return string.Empty;
		}

		uint length = RefiiHostGetMovieCaption(_captionBuffer, (uint)_captionBuffer.Length, out generation);
		if (generation == _captionGeneration)
		{
			return _caption;
		}

		_captionGeneration = generation;
		_caption = length == 0 ? string.Empty : System.Text.Encoding.UTF8.GetString(_captionBuffer, 0, (int)length);
		return _caption;
	}

	private static readonly byte[] _captionBuffer = new byte[1024];
	private static uint _captionGeneration;
	private static string _caption = string.Empty;

	/// <summary>
	/// Adds mouse-wheel notches made while the mouse is the camera's, rightward positive: a notch
	/// down +1, up -1. Under a target lock a mod states switches by the wheel, each notch is one
	/// switch to the next target that way; otherwise the guest drops them.
	/// </summary>
	public static void PostMouseWheel(int notches)
	{
		if (notches == 0 || TryGetAbiVersion() is null || !IsGuestUp)
		{
			return;
		}

		RefiiHostPostMouseWheel(notches);
	}

	/// <summary>The rumble the guest last asked for, 0..65535 per motor.</summary>
	public static bool TryGetVibration(int userIndex, out uint left, out uint right)
	{
		left = 0;
		right = 0;
		return RefiiHostGetVibration((uint)userIndex, out left, out right) != 0;
	}

	[DllImport(Library)]
	private static extern int RefiiHostGetRequestedVideo(
		byte[]? outBuffer, uint capacity, out uint outSize, out uint outGeneration);

	[DllImport(Library)]
	private static extern uint RefiiHostFinishMovie();

	[DllImport(Library)]
	private static extern uint RefiiHostGetMovieSound(
		out uint sound, [Out] uint[] ids, [Out] float[] volumes, uint capacity);

	[DllImport(Library)]
	private static extern uint RefiiHostMovieState();

	[DllImport(Library)]
	private static extern int RefiiHostGetMovieRect(
		out float x0, out float y0, out float x1, out float y1);

	[DllImport(Library)]
	private static extern void RefiiHostPostMouseWheel(int notches);

	[DllImport(Library)]
	private static extern uint RefiiHostGetMovieCaption(byte[] outBuffer, uint capacity, out uint outGeneration);

	[DllImport(Library)]
	private static extern uint RefiiHostGetRequestedVideoName(
		byte[] outBuffer, uint capacity, out uint outGeneration);

	[DllImport(Library)]
	private static extern void RefiiHostSetControllerState(
		uint userIndex, int connected, uint buttons, uint leftTrigger, uint rightTrigger,
		int thumbLx, int thumbLy, int thumbRx, int thumbRy);

	[DllImport(Library)]
	private static extern int RefiiHostGetVibration(
		uint userIndex, out uint outLeft, out uint outRight);

	/// <summary>Publishes a tracked controller physical phase tag alongside pad state.</summary>
	internal static void SetControllerStateTracked(int userIndex, bool connected, uint buttons,
		uint leftTrigger, uint rightTrigger, int thumbLx, int thumbLy, int thumbRx, int thumbRy,
		ulong receiptToken) => RefiiHostSetControllerStateTracked((uint)userIndex, connected ? 1 : 0,
			buttons, leftTrigger, rightTrigger, thumbLx, thumbLy, thumbRx, thumbRy, receiptToken);

	/// <summary>Returns the exact phase last copied by a successful non-null guest XInput state read.</summary>
	internal static ulong GetControllerReadReceipt(int userIndex) => RefiiHostGetControllerReadReceipt((uint)userIndex);

	/// <summary>Probes an embedded Bink request without allocating or copying its guest-memory buffer.</summary>
	public static uint GetRequestedVideoSize(out uint generation)
	{
		int ok = RefiiHostGetRequestedVideo(null, 0, out uint size, out generation);
		return ok != 0 ? size : 0;
	}

	[DllImport(Library)]
	private static extern void RefiiHostSetControllerStateTracked(uint userIndex, int connected,
		uint buttons, uint leftTrigger, uint rightTrigger, int thumbLx, int thumbLy,
		int thumbRx, int thumbRy, ulong receiptToken);

	[DllImport(Library)]
	private static extern ulong RefiiHostGetControllerReadReceipt(uint userIndex);
}
