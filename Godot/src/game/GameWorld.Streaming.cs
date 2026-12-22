using Godot;
using Refii.Core;
using Refii.Host;

namespace Refii.Game;

public partial class GameWorld
{

	private HostBridge.MouseLookState? _cameraLookBefore;
	private HostBridge.MouseLookState? _cameraLookAfter;
	private HostBridge.GuestCamera _lastStatedGuestCamera;
	private bool _hasStatedGuestCamera;
	private ulong _mouseLookSampleGuestFrame = ulong.MaxValue;

	/// <summary>Follow camera's current arrival-fit delay in microseconds so hero movement stays phase-locked to the camera.</summary>
	public static double? CameraDelayUsec { get; private set; }

	private void world_processBody(double delta)
	{
		if (HostBridge.TryGetAbiVersion() is null)
		{
			return;
		}

		// Pump camera statements once per guest step; between steps reuse the cached mouse look
		// unless KBM active-look or host-aim needs a mid-frame read.
		bool guestChanged = Refii.Core.Engine_GuestFrame.Changed;
		if (guestChanged || _mouseLookSampleGuestFrame != Refii.Core.Engine_GuestFrame.Frame)
		{
			_mouseLookSampleGuestFrame = Refii.Core.Engine_GuestFrame.Frame;
			_cameraLookBefore = HostBridge.GetMouseLook();
			Refii.Camera.Engine_CameraFeed.Pump();
			_cameraLookAfter = HostBridge.GetMouseLook();
		}
		else
		{
			_cameraLookAfter = _cameraLookBefore;
		}

		if (Refii.Camera.Engine_CameraFeed.AsGuestCamera(Refii.Camera.Engine_CameraFeed.Drawn?.Live) is { } drawnCamera &&
			(!_hasStatedGuestCamera || !drawnCamera.Equals(_lastStatedGuestCamera)))
		{
			_hasStatedGuestCamera = true;
			_lastStatedGuestCamera = drawnCamera;
			HostBridge.StateCamera(drawnCamera);
		}

		if (!PumpRegionRetirement()) return;

		FollowGuestIntoTheWorld();
		// Said after the look, not before: the hold it may have put up must be what the guest reads.
		// A frame that returns above has not looked, so the guest goes on waiting through it.
		if (GuestHasItsOwnThread)
		{
			HostBridge.NoteWorldLook(true);
		}

		if (HasActiveWorld)
		{
			System.Threading.Interlocked.Increment(ref _activeWorldFrames);
		}
		ReleaseWhenPropsHaveStreamed();
		if (_cachedRootViewport is null || !GodotObject.IsInstanceValid(_cachedRootViewport))
		{
			_cachedRootViewport = GetViewport();
		}
		if (_cachedRootViewport is { } rootViewport)
		{
			bool disable3D = !WindowDraws3D(
				ShouldEnableSceneRendering(HasActiveWorld, CoverHeld, ReadyForWarmupAndSettle), GameSplitView.Active);
			if (rootViewport.Disable3D != disable3D)
			{
				rootViewport.Disable3D = disable3D;
			}
		}
		UpdateGuestLoadFreeze();
		Refii.Core.Engine_ServerSyncs.LoadCoverActive = CoverHeld;
		PumpDeferredCompaction();
		PumpLohHighWatermark();
		TraceEntities();
		UpdateWorldCamera(delta);
		Refii.Core.Engine_VisibilityOracle.BeginFrame(delta, _camera);
		Refii.Level.Engine_GpuIndirectFoliage.ProbeIndirectSupport();
		Refii.Level.Engine_StaticHiZCuller.Tick();
		if (Refii.Core.Engine_CullingAudit.AnyActive)
		{
			Refii.Core.Engine_CullingAudit.Tick(
				delta, _camera, _region, _entities,
				inputPaused: GameDevMenu.BlocksInput || !GameInput.DevicesLive);
		}
	}

	private void UpdateWorldCamera(double delta)
	{
		if (!Refii.Core.Engine_CullingAudit.FreezeFreeCamActive && Engine_TitleGame.Active.ApplyCamera(_camera))
		{
			_cameraDirty = true;
			EndHostAim(forwardResidualDelta: false);
			return;
		}

		// Photo mode and Culling Free-Cam own the camera: place it each frame and restore when closed.
		if (GamePhotoMode.Active || Refii.Core.Engine_CullingAudit.FreezeFreeCamActive)
		{
			_cameraDirty = true;
			EndHostAim(forwardResidualDelta: false);
			return;
		}

		if (Refii.Core.Engine_FreeCamera.DevFreeCamActive && GodotObject.IsInstanceValid(_camera))
		{
			if (Refii.Core.Engine_FreeCamera.DevController.NeedsCapture)
			{
				Refii.Core.Engine_FreeCamera.DevController.CaptureFrom(_camera.GlobalTransform);
			}

			_camera.GlobalTransform = Refii.Core.Engine_FreeCamera.DevController.StepFromKeyboardAndMouse(
				(float)delta, _camera, inputPaused: GameDevMenu.BlocksInput || !GameInput.DevicesLive);
			_cameraDirty = true;
			EndHostAim(forwardResidualDelta: false);
			return;
		}

		if (!Refii.Core.Engine_GuestFrame.Changed && !_cameraLine.Empty && !_hostAimCamera.Active && !_cameraDirty)
		{
			// Host-ownership contract: guest camera only updates on guest simulation steps. Between
			// steps, advance the host camera timeline and apply local mouse-look at display Hz.
			if (Refii.Ui.Engine_UiInputMode.KeyboardMouse &&
				HostBridge.GetMouseLook() is { } lookMid)
			{
				_mouseLook.ObservePosted(lookMid.Posted, lookMid.PostedPitch);
			}

			_lineDrawn = _cameraLine.Advance(Refii.Entities.Engine_DrawnFrame.NowUsec,
				Refii.Entities.Engine_DrawnFrame.DrawTick);
			CameraDelayUsec = _cameraLine.CurrentDelayUsec;
			Transform3D drawnMid = DrawMouseLook(_lineDrawn);
			ApplyCameraToGodot(drawnMid, _cameraLine.DrawnScalar);
			SampleCameraTrace(drawnMid.Origin, CameraCarried, Refii.Core.Engine_TickClock.GuestGameTick);
			_split.Follow(_camera);
			return;
		}

		HostBridge.MouseLookState? lookBefore = _cameraLookBefore;
		Refii.Camera.Engine_CameraRig.Manager? drawnManager = Refii.Camera.Engine_CameraFeed.Drawn;
		if (Refii.Camera.Engine_CameraFeed.AsGuestCamera(drawnManager?.Live) is not { } camera)
		{
			return;
		}

		bool pairStated = drawnManager!.Previous is { Known: true };
		HostBridge.MouseLookState? lookAfter = _cameraLookAfter;

		if (camera.IsDefault)
		{
			return;
		}

		if (!TryStatedCamera(camera, out Transform3D stated, out float fov))
		{
			return;
		}

		uint cameraTick = Refii.Core.Engine_TickClock.GuestGameTick;
		bool torn = false;
		if (torn)
		{
			// The camera may or may not carry the update that was in flight: it is not stated
			// this frame, and the turn posted since the last whole read is drawn against the
			// camera already drawn (or integrated directly when host aim is active).
			++MouseLookTornReads;
			if (_hostAimCamera.Active)
			{
				EvaluateAndApplyHostAim(delta, cameraTick, pairStated);
				return;
			}

			if (lookAfter is { } partial)
			{
				_mouseLook.ObservePosted(partial.Posted, partial.PostedPitch);
			}

			if (!_cameraLine.Empty)
			{
				_lineDrawn = _cameraLine.Advance(Refii.Entities.Engine_DrawnFrame.NowUsec);
				CameraDelayUsec = _cameraLine.CurrentDelayUsec;
				Transform3D drawnTorn = DrawMouseLook(_lineDrawn);
				ApplyCameraToGodot(drawnTorn, _cameraLine.DrawnScalar);
				SampleCameraTrace(drawnTorn.Origin, CameraCarried, cameraTick);
				_split.Follow(_camera);
			}

			return;
		}

		if (lookBefore is not null && lookAfter is not null)
		{
			LastMouseLook = lookAfter;
		}

		bool snap = camera.Flag || drawnManager!.Cuts != _cameraCutsSeen;
		bool stepComplete = Refii.Core.Engine_GuestFrame.Changed;
		if (stepComplete)
		{
			_cameraCutsSeen = drawnManager!.Cuts;
		}
		bool wantsHostAim = lookBefore is not null && lookAfter is { } wholeAim &&
			Refii.Ui.Engine_UiInputMode.KeyboardMouse &&
			wholeAim.Mode == Refii.Core.Engine_MouseLook.ModeAim &&
			wholeAim.Aim != 0u &&
			wholeAim.HasHead &&
			wholeAim.HeadGuest.IsFinite();

		if (wantsHostAim)
		{
			HostBridge.MouseLookState whole = lookAfter!.Value;
			ObserveMouseLook(whole, allowTurnAbout: false);
			MouseLookOutstanding = 0.0;
			MouseLookOutstandingPitch = 0.0;

			Vector3 headGodot = ToGodot(whole.HeadGuest);
			bool starting = !_hostAimCamera.Active || HostAimObject != whole.Aim;
			if (starting)
			{
				Transform3D seed = _cameraLine.Empty ? stated : DrawMouseLook(_lineDrawn);
				_hostAimCamera.Begin(
					seed, stated, headGodot, fov,
					whole.PitchLimit, whole.Factor, whole.LookInverted, cameraTick);
				HostAimActive = true;
				HostAimObject = whole.Aim;
				_ = GameInput.TakeHostAimDelta();
			}
			else if (stepComplete)
			{
				_hostAimCamera.ObserveGuest(
					cameraTick, stated, headGodot, fov,
					whole.PitchLimit, whole.Factor, whole.LookInverted, snap);
			}

			if (stepComplete)
			{
				Refii.Entities.Engine_DrawnFrame.NoteRestated();
			}

			EvaluateAndApplyHostAim(delta, cameraTick, pairStated);
			return;
		}

		if (_hostAimCamera.Active || HostAimActive)
		{
			EndHostAim(forwardResidualDelta: true);
		}

		ActiveAimFov = (lookBefore is not null && lookAfter is { Mode: Refii.Core.Engine_MouseLook.ModeAim })
			? fov
			: 0f;

		if (lookBefore is not null && lookAfter is { } wholeNonHost)
		{
			// Only advance MouseLookSequence and apply TurnAbout on a completed guest step (or initial
			// seed) so deferred in-flight frames never desync GameWorld.MouseLookSequence from GameUi.
			if (stepComplete || _cameraLine.Empty)
			{
				ObserveMouseLook(wholeNonHost, allowTurnAbout: true);
			}
			else
			{
				_mouseLook.ObservePosted(wholeNonHost.Posted, wholeNonHost.PostedPitch);
			}
		}

		bool cameraManagerChanged = drawnManager!.Address != _lastObservedCameraManager;
		bool cameraPushed = _cameraLine.Empty || cameraManagerChanged || drawnManager.Pushes != _lastObservedCameraPush;

		bool changed = _cameraLine.Empty ||
			!stated.Origin.IsEqualApprox(_cameraLine.Newest.Origin) ||
			!stated.Basis.IsEqualApprox(_cameraLine.Newest.Basis) ||
			!Mathf.IsEqualApprox(fov, _cameraLine.NewestScalar);
		if (changed && stepComplete && cameraPushed)
		{
			Refii.Entities.Engine_DrawnFrame.NoteRestated();
		}

		Transform3D drawn = stated;
		float drawnFov = fov;
		int how;
		if ((!stepComplete || !cameraPushed) && !snap && !_cameraLine.Empty)
		{
			drawn = _cameraLine.Advance(Refii.Entities.Engine_DrawnFrame.NowUsec);
			CameraDelayUsec = _cameraLine.CurrentDelayUsec;
			drawnFov = _cameraLine.DrawnScalar;
			++CarriedCameras;
			how = CameraCarried;
		}
		else if (snap || _cameraLine.Empty ||
			_cameraLine.Newest.Origin.DistanceSquaredTo(stated.Origin) >
				Refii.Core.Engine_TickTimeline.TeleportMetres * Refii.Core.Engine_TickTimeline.TeleportMetres)
		{
			// A stated snap (`live+0x34`) restarts the smoother rather than gliding across it, and
			// so does a jump the bodies treat as a teleport — the two restart together.
			bool wasNonEmpty = !_cameraLine.Empty;
			_cameraLine.Reset(cameraTick, stated, fov);
			if ((snap || wasNonEmpty) && Refii.Camera.Engine_CutsceneShot.Holds(HostBridge.IsInGame))
			{
				Refii.Camera.Engine_CutsceneShot.NoteCameraCut(cameraTick);
			}
			RecordObservedCameraPush(drawnManager!);
			++LiveOnlyCameras;
			drawn = stated;
			how = CameraReset;
		}
		else
		{
			_cameraLine.Observe(cameraTick, stated, fov);
			RecordObservedCameraPush(drawnManager!);
			drawn = _cameraLine.Advance(Refii.Entities.Engine_DrawnFrame.NowUsec);
			CameraDelayUsec = _cameraLine.CurrentDelayUsec;
			drawnFov = _cameraLine.DrawnScalar;
			++BlendedCameras;
			how = CameraObserved;
		}

		_lineDrawn = drawn;
		drawn = DrawMouseLook(drawn);
		ApplyCameraToGodot(drawn, drawnFov);
		SampleCameraTrace(drawn.Origin, how, cameraTick);
		_split.Follow(_camera);

		if (!_reported)
		{
			_reported = true;
			GD.Print($"[game-world] driving Godot's camera from the guest: " +
				$"pos={drawn.Origin} fov={_camera.Fov:F1}deg " +
				$"pair={(pairStated ? "yes" : "no")}");
			Refii.Core.Engine_FramePhases.ArmDrawTrace("camera-drive", 5);
		}
	}

	/// <summary>
	/// Lets the guest go once the mounted region has actually finished paging in.
	///
	/// THE MOUNT IS NOT THE FINISH LINE. `Engine_PropStreamer` streams props over frames after
	/// the region enters the tree — 25 ms of work a frame by default — so a world released at
	/// AddChild is bare terrain under an empty sky that fills in while the player walks through
	/// it. That reads as a failed build and is not one: it is a build the guest was let into
	/// too early.
	///
	/// Runs every frame rather than hooking `ProgressChanged`, because the streamer publishes
	/// progress from its own tick and a missed final event would strand the hold forever. A
	/// poll cannot miss an edge.
	/// </summary>
	private void ReleaseWhenPropsHaveStreamed()
	{
		if (!_loaded || !_holdingForProps)
		{
			return;
		}

		// COUNTED UNDER THE STANDING REGION ONLY, not across every live streamer.
		//
		// `Engine_PropStreamer.TryGetProgress` sums the whole static `Live` list, which spans
		// regions. One leftover streamer that never drains — a region torn down mid-stream, a
		// node whose `_ExitTree` has not run yet — holds the total above the count for ever, and
		// the guest with it. Asking only for those beneath the region we actually mounted cannot be
		// poisoned that way.
		//
		// No streamer at all is DONE, not pending: a region with nothing to page in must not
		// hold the guest.
		int done = 0;
		int total = 0;
		int settling = 0;
		if (_region is not null)
		{
			Refii.Level.Engine_PropStreamer.SumProgress(_region, ref done, ref total, ref settling);
		}

		// Placed is not finished: a prop's vertex bake and its ambient variant land after its
		// step, and either one left for play is a main-thread apply in the middle of it.
		bool propsPending = (total > 0 && done < total) || settling > 0;

		// AND THE ENTITIES, AND THEN A FEW FRAMES. Props streamed is not "the world is there":
		// entity meshes build off-thread, the static copies reconcile against them, and the
		// first draw of every material compiles its pipeline. All of it happens under the
		// loading screen now, so the frame that hands the player control is the frame they keep.
		if (_entities is { } holding)
		{
			holding.LoadHold = true;
		}

		bool entitiesPending = Engine_TitleGame.Active.StatesEntities &&
			_entities is { } feed && !feed.ReadyForRelease;
		// THE CLASSIC SHADERS, last: every composition compiled and every light-group shape the
		// placed fixtures can produce built, so play composes and compiles nothing.
		string classicWait = _mountedFromPark
			? string.Empty
			: Refii.Models.Engine_ClassicLoad.Pump(!propsPending && !entitiesPending);
		// THEN THE PIPELINES (`android_pipeline_warmup`, Forward+ clustered or Mobile light counts): every surface
		// the level holds drawn beside the camera under each light count play can give it.
		bool uploadsPending = Refii.Core.Engine_ServerSyncs.PendingUploadCount > 0;
		bool lightingBakePending = Refii.Lighting.Engine_LevelShadowPrebuild.IsLoadBakePending;
		bool worldReady = !propsPending && !entitiesPending && !uploadsPending && !lightingBakePending && classicWait.Length == 0;
		if (worldReady)
		{
			if (!ReadyForWarmupAndSettle)
			{
				GD.Print($"[dx12-trace] worldReady reached for {_standing} after {_propHoldFrames} frames (props={done}/{total}, uploads=0)");
				Refii.Core.Engine_FramePhases.ArmDrawTrace("warmup-ready", 2);
			}
			ReadyForWarmupAndSettle = true;
			System.Threading.Interlocked.Increment(ref _settleFrames);
		}
		else
		{
			ReadyForWarmupAndSettle = false;
			System.Threading.Interlocked.Exchange(ref _settleFrames, 0);
		}
		string pipelineWait = _mountedFromPark
			? string.Empty
			: Refii.Models.Engine_PipelineWarmup.Pump(this, worldReady);
		bool pending = !worldReady || pipelineWait.Length != 0;
		Refii.Lighting.Engine_GiRefresh.HoldForWorldLoad = pending;
		// A warm-up frame draws the whole world too, so it counts towards the settle.
		int settleTarget = _mountedFromPark ? 2 : ReleaseSettleFrames;
		_readyFrames = worldReady ? _readyFrames + 1 : 0;
		if (!pending && _readyFrames < settleTarget)
		{
			pending = true;
		}

		if (!propsPending)
		{
			Refii.Core.Engine_LoadTimeline.Mark("props");
		}

		if (!entitiesPending)
		{
			Refii.Core.Engine_LoadTimeline.Mark("entities");
		}

		if (!lightingBakePending)
		{
			Refii.Core.Engine_LoadTimeline.Mark("lighting-bake");
		}

		if (worldReady)
		{
			Refii.Core.Engine_LoadTimeline.Mark("world");
		}

		if (worldReady && pipelineWait.Length == 0)
		{
			Refii.Core.Engine_LoadTimeline.Mark("warmed");
		}

		++_propHoldFrames;

		if (pending)
		{
			// A HOLD THAT NEVER RELEASES IS A HUNG GAME, so it reports itself and then gives up.
			// A wait with neither is indistinguishable from a crash, and the counts are what say
			// whether the streamer is progressing slowly or not progressing at all.
			if (_propHoldFrames % PropHoldReportFrames == 0)
			{
				string bakeDiag = lightingBakePending
					? $"lighting bake ({Refii.Lighting.Engine_LevelShadowPrebuild.LoadBakeStatus}), "
					: string.Empty;
				GD.Print($"[game-world] still holding the guest for {_standing}: " +
					$"{done}/{total} prop(s) streamed ({settling} bake(s) or variant(s) to apply), " +
					bakeDiag +
					$"classic waiting on {(classicWait.Length != 0 ? classicWait : "nothing")}, " +
					(pipelineWait.Length != 0 ? $"pipeline warm-up waiting on {pipelineWait}, " : "") + "entities waiting on " +
					$"{(_entities is { } e ? e.ReleaseWait : "no feed")}, {_readyFrames} settle frame(s) " +
					$"after {_propHoldFrames} frame(s)");
			}

			if (_propHoldFrames < PropHoldFrameLimit)
			{
				return;
			}

			GD.PrintErr($"[game-world] {_standing} did not finish loading " +
				$"({done}/{total} props, {settling} bake(s) or variant(s), classic waiting on " +
				$"{(classicWait.Length != 0 ? classicWait : "nothing")}) after {_propHoldFrames} frame(s) — releasing the guest " +
				"anyway. A world that fills in late is worse than one the player cannot leave.");
		}

		_holdingForProps = false;
		Refii.Lighting.Engine_GiRefresh.HoldForWorldLoad = false;
		Refii.Core.Engine_LoadTimeline.Released();
		Refii.Models.Engine_ClassicLoad.End();
		Refii.Models.Engine_PipelineWarmup.End();
		_entities?.ReportLoadBuilds();
		Refii.Core.Engine_FramePhases.ArmDrawTrace("cover-release", 3);
		// Wait to free build-time CPU mesh copies and compact LOH fragmentation WHILE the loading screen
		// cover is still active so active gameplay never inherits uncompacted 300+ MB LOH gaps.
		bool mountedFromPark = _mountedFromPark;
		_mountedFromPark = false;
		if (!mountedFromPark)
		{
			if (_region is not null && ShouldForgetRegionMeshCopies(ReferenceEquals(_meshCopiesForgottenForRegion, _region), _propHoldFrames >= PropHoldFrameLimit))
			{
				Refii.Core.Engine_MemoryHygiene.ForgetMeshCopies(_region);
				_meshCopiesForgottenForRegion = _region;
			}
			CompactBeforeLoadCoverRelease();
		}

		// The title clears its tone-map history for as long as a level streams
		// (`sub_82181B68`), so the first frame after the load snaps the statistics; a cave
		// theme with EXPOSURE_SPEED 0 then holds that snap.
		Refii.Lighting.Engine_PostFxEffect.ResetHistory();
		SetWorldBuildHeld(false);
		Refii.Entities.Engine_DrawnFrame.ResetForDiscontinuity();
		GameIdlePower.NotifyActivity();
		if (_entities is { } released)
		{
			released.LoadHold = false;
		}

		if (_region is not null)
		{
			SetStreamBudget(_region, Refii.Level.Engine_PropStreamer.DefaultMsPerFrame);
		}

		if (!pending)
		{
			double heldSeconds = (System.Diagnostics.Stopwatch.GetTimestamp() - _heldSince) /
				(double)System.Diagnostics.Stopwatch.Frequency;
			GD.Print($"[game-world] {_standing} loaded in {heldSeconds:0.00} s — finished streaming its props and their bakes, compiled its classic shaders, built every entity " +
				$"mesh, reconciled its copies and drew {ReleaseSettleFrames} settled frame(s) after " +
				$"{_propHoldFrames} frame(s) — releasing the guest; " +
				(_entities?.DescribeHero() ?? "no entity feed"));
		}

		Refii.Core.Engine_FramePhases.ResetMetrics();
	}

	private void UpdateGuestLoadFreeze()
	{
		// Note: `WorldIsReady()` (`game+0x105`) is cleared in state 3 and stays false until state 9
		// (after our hold releases), so gating on it would leave the guest running throughout the load.
		// `WorldIsActive()` (`World+0xA8`) is set by entity activation in state 5 / save-load state 2;
		// Fable 3's is set earlier, so a full level change in flight must also have reached state 5.
		HostBridge.LevelChange? inFlight = WorldBuildHeld ? HostBridge.GetLevelChange() : null;
		if (!WorldBuildHeld || !MayFreezeGuestForLoad(
				HostBridge.WorldIsActive(), inFlight is { FullLoad: true }, (int)(inFlight?.State ?? 0u)))
		{
			_activeHoldGuestSteps = 0;
			FreezeGuestForLoad = false;
			return;
		}

		if (_loaded && !_holdingForProps)
		{
			FreezeGuestForLoad = false;
			return;
		}

		if (Refii.Core.Engine_GuestFrame.Changed)
		{
			++_activeHoldGuestSteps;
		}

		// Allow at most 2 guest HF frames across the entire hold window after WorldIsActive() so initial
		// bone poses settle (including save-loads where WorldIsReady() activates early), without ever
		// dropping the freeze when `_loaded` flips true at mount (`GameEntities` pumps its initial walk
		// directly via `LoadHold && !ReadyForRelease` without requiring guest frames to advance).
		FreezeGuestForLoad = _activeHoldGuestSteps >= 2 || (_entities is not null && _entities.HasInitialWalk);
	}

	private static void SetWorldBuildHeld(bool held)
	{
		if (held && !WorldBuildHeld)
		{
			_heldSince = System.Diagnostics.Stopwatch.GetTimestamp();
			_activeHoldGuestSteps = 0;
			_lohWatermarkLogged = false;
			Refii.Lighting.Engine_GiRefresh.HoldForWorldLoad = true;
			// A compaction still owed by the last release runs under this loading screen, before
			// the next build's buffers land on top of the old gaps.
			RunDeferredCompaction("the next load");
		}

		if (!held)
		{
			_activeHoldGuestSteps = 0;
			FreezeGuestForLoad = false;
			Refii.Lighting.Engine_GiRefresh.HoldForWorldLoad = false;
			HostBridge.SetTimeBaseFrozen(false);
		}

		WorldBuildHeld = held;
		Refii.Core.Engine_ServerSyncs.LoadCoverActive = CoverHeld;
		HostBridge.SetWorldBuildPending(held);
	}

	private static bool CompactsLargeObjectsOnRetirement() =>
		CompactsLargeObjects();

	/// <summary>
	/// `loh_compaction_defer_seconds` (legacy key retained for config compatibility).
	/// </summary>
	private static int DeferSeconds()
	{
		try
		{
			return System.Math.Max(0, Refii.Core.Engine_RefiiConfig.Int(
				Refii.Core.Engine_RefiiConfig.Read(out _), DeferSecondsKey, 5));
		}
		catch (System.Exception)
		{
			return 5;
		}
	}

	public const string DeferSecondsKey = "loh_compaction_defer_seconds";

	/// <summary>One frame of play: the owed compaction runs only once paused under the pause menu.</summary>
	private static void PumpDeferredCompaction()
	{
		if (_compactionDue == 0 || WorldBuildHeld)
		{
			return;
		}

		if (Refii.Core.Engine_GuestFrame.Frame == 0u || Refii.Core.Engine_GuestFrame.Changed)
		{
			_compactionPauseFrames = HostBridge.GetPauseState() is { RootActive: true } ? _compactionPauseFrames + 1 : 0;
		}
		if (_compactionPauseFrames >= CompactionPauseFrames)
		{
			RunDeferredCompaction("the pause menu");
		}
	}

	private static void RunDeferredCompaction(string when)
	{
		if (_compactionDue == 0)
		{
			return;
		}

		_compactionDue = 0;
		GD.Print($"[game-world] running the deferred large-object heap compaction at {when}");
		bool forceBlocking = string.Equals(when, "the next load", System.StringComparison.Ordinal);
		Compact(System.GC.GetTotalMemory(false), forceBlocking: forceBlocking);
	}

	internal static bool TryArmLohCompactionOnce()
	{
		try
		{
			System.Runtime.GCSettings.LargeObjectHeapCompactionMode =
				System.Runtime.GCLargeObjectHeapCompactionMode.CompactOnce;
			return true;
		}
		catch (System.PlatformNotSupportedException)
		{
			return false;
		}
	}

	private static void Compact(long before, bool forceBlocking = false)
	{
		long started = System.Diagnostics.Stopwatch.GetTimestamp();
		Refii.Hero.Engine_HeroTextureMorph.TrimDecodedSources();
		Refii.Level.Engine_TerrainSplatMaterial.ClearSharedCache();
		if (forceBlocking)
		{
			// Behind the loading screen cover: force a real sweep + finalizer drain + blocking LOH
			// compaction while live memory is at its minimum so gameplay never inherits uncompacted fragmentation.
			System.GC.Collect(2, System.GCCollectionMode.Forced, blocking: true, compacting: false);
			System.GC.WaitForPendingFinalizers();
			_ = TryArmLohCompactionOnce();
			System.GC.Collect(2, System.GCCollectionMode.Forced, blocking: true, compacting: true);
		}
		else
		{
			System.GC.Collect(2, System.GCCollectionMode.Optimized, blocking: false, compacting: false);
			_ = TryArmLohCompactionOnce();
			System.GC.Collect(2, System.GCCollectionMode.Optimized, blocking: false, compacting: true);
		}

		System.GCMemoryInfo info = System.GC.GetGCMemoryInfo();
		long lohAfter = ReadLohLiveBytes(info);
		if (lohAfter >= 0)
		{
			_lohBaselineBytes = lohAfter;
		}
		GD.Print($"[game-world] compacted the large-object heap: " +
			$"{before / 1048576.0:0} MB -> {System.GC.GetTotalMemory(false) / 1048576.0:0} MB live, " +
			$"{info.TotalCommittedBytes / 1048576.0:0} MB committed, " +
			$"{System.Diagnostics.Stopwatch.GetElapsedTime(started).TotalMilliseconds:0} ms");
	}

	private static void CompactBeforeLoadCoverRelease()
	{
		if (Refii.Core.Engine_RdHealth.IsDeviceLost)
		{
			return;
		}

		System.GCMemoryInfo info = System.GC.GetGCMemoryInfo();
		long fragmentedBytes = ReadLohFragmentedBytes(info);
		long liveLohBytes = ReadLohLiveBytes(info);
		if (_compactionDue != 0 || ShouldCompactBeforeLoadCoverRelease(fragmentedBytes, liveLohBytes, _lohBaselineBytes))
		{
			_compactionDue = 0;
			_compactionPauseFrames = 0;
			Compact(System.GC.GetTotalMemory(false), forceBlocking: true);
			return;
		}

		if (_lohBaselineBytes < 0 && liveLohBytes >= 0)
		{
			_lohBaselineBytes = liveLohBytes;
		}
	}

	private static long ReadLohLiveBytes(System.GCMemoryInfo info)
	{
		// GenerationInfo[3] is LOH in .NET (0=Gen0, 1=Gen1, 2=Gen2, 3=LOH, 4=POH).
		return info.GenerationInfo.Length > 3
			? info.GenerationInfo[3].SizeAfterBytes
			: -1L;
	}

	public static long ReadLohFragmentedBytes(System.GCMemoryInfo info)
	{
		return info.GenerationInfo.Length > 3
			? info.GenerationInfo[3].FragmentationAfterBytes
			: -1L;
	}

	public static bool ShouldCompactBeforeLoadCoverRelease(
		long lohFragmentedBytes,
		long lohLiveBytes,
		long baselineLohBytes,
		long thresholdBytes = 64L * 1024L * 1024L) =>
		lohFragmentedBytes >= thresholdBytes ||
		(lohLiveBytes >= 0 && (baselineLohBytes < 0
			? lohLiveBytes >= thresholdBytes
			: lohLiveBytes - baselineLohBytes >= thresholdBytes));

	/// <summary>
	/// Pure policy helper deciding whether .NET ServerGC LOH growth over the post-compaction baseline
	/// requires a proactive full compacting GC pass to bound uncollected LOH bloat.
	/// </summary>
	public static bool ShouldTriggerLohHighWatermark(
		long currentLohBytes,
		long baselineLohBytes,
		bool worldBuildHeld,
		bool deviceLost,
		long growthThresholdBytes = LohGrowthThresholdBytes) =>
		!worldBuildHeld &&
		!deviceLost &&
		baselineLohBytes >= 0 &&
		currentLohBytes - baselineLohBytes >= growthThresholdBytes;

	private static void PumpLohHighWatermark()
	{
		if (WorldBuildHeld || Refii.Core.Engine_RdHealth.IsDeviceLost)
		{
			return;
		}

		if (++_lohCheckFrameCounter < LohCheckIntervalFrames)
		{
			return;
		}

		_lohCheckFrameCounter = 0;
		System.GCMemoryInfo info = System.GC.GetGCMemoryInfo();
		long currentLoh = ReadLohLiveBytes(info);
		if (currentLoh < 0)
		{
			return;
		}

		if (_lohBaselineBytes < 0)
		{
			_lohBaselineBytes = currentLoh;
			return;
		}

		if (!ShouldTriggerLohHighWatermark(currentLoh, _lohBaselineBytes, WorldBuildHeld, Refii.Core.Engine_RdHealth.IsDeviceLost))
		{
			return;
		}

		if (!_lohWatermarkLogged)
		{
			_lohWatermarkLogged = true;
			_compactionDue = 1;
			GD.Print($"[game-world] LOH high-watermark reached (+{(currentLoh - _lohBaselineBytes) / 1048576.0:0} MB over {_lohBaselineBytes / 1048576.0:0} MB baseline); scheduled for pause menu or next load");
		}
	}

	private static void SetStreamBudget(Node node, double milliseconds) =>
		Refii.Level.Engine_PropStreamer.SetBudget(node, milliseconds);

	private static string ReadLiveScenario(bool allowStartFallback) =>
		ResolveEffectiveScenario(
			HostBridge.GetActiveScenario(),
			allowStartFallback ? HostBridge.GetStartScenario() : null,
			allowStartFallback);

	/// <summary>
	/// Kicks off the region build on a worker thread.
	///
	/// The scenario is resolved by the CALLER, on the main thread, before this is reached and passed
	/// explicitly to the worker so concurrent state reads cannot race or drift.
	/// </summary>
	private void StartBuild(Refii.Assets.Engine_GameAssets assets, HostBridge.CurrentLevel start, string scenario)
	{
		if (RetirementBlocksBuild) return;
		string world = start.World;
		string level = start.Level;
		_buildingLevel = $"{world}/{level}";
		_buildingScenario = scenario;

		_buildClock = System.Diagnostics.Stopwatch.StartNew();

		// HOLD THE GUEST, using its own question. State 7 of the level-change command polls
		// "IsEnginePreLoading" and waits while the answer is yes; Godot is the engine. Set
		// before the worker starts so there is no frame where the guest could be let through
		// between the decision to build and the build beginning.
		SetWorldBuildHeld(true);

		GD.Print($"[game-world] building {world}/{level} (scenario '{scenario}') on a worker thread; " +
			"the guest waits in its own loading screen");

		Refii.Core.Engine_LoadTimeline.Open($"build {world}/{level}");
		_build = System.Threading.Tasks.Task.Run(() =>
		{
			long buildFrom = System.Diagnostics.Stopwatch.GetTimestamp();
			try
			{
				Refii.Fx.Engine_PostFxHalos.WarmSpriteIndex();
				_builtRegion = assets.BuildLevelNode(world, level, scenario, out string error, includeStaticEntities: false);
				_buildError = error;
				Refii.Core.Engine_LoadTimeline.Add(Refii.Core.Engine_LoadTimeline.Category.RegionBuild,
					System.Diagnostics.Stopwatch.GetTimestamp() - buildFrom);
			}
			catch (System.Exception e)
			{
				// CAUGHT AND CARRIED BACK, never left to the task. An exception on a worker
				// does not stop the game — it is stored in the Task and silently discarded when
				// nothing observes it, so the world would simply never appear with nothing at
				// all in the log to say why.
				_builtRegion = null;
				_buildError = $"{e.GetType().Name}: {e.Message}";
			}
		});
	}

	/// <summary>
	/// Takes the finished region, or null when the build produced nothing.
	///
	/// <paramref name="failed"/> separates the two nulls: a build that ERRORED is worth saying
	/// once, while a build that simply found no banks mounted yet is the ordinary early state
	/// and is retried in silence.
	/// </summary>
	private Node3D? TakeBuiltRegion(HostBridge.CurrentLevel start, string targetScenario, out bool failed)
	{
		Node3D? region = _builtRegion;
		_builtRegion = null;
		failed = region is null && _buildError.Length != 0;

		// NAMED BY WHAT WAS BUILT, not by what the guest happens to say now.
		//
		// These lines used to print the CURRENT frame's level, so a build started for BWSMarket
		// and finished while the guest had moved on reported "BowerLake built" and "mounted
		// BowerLake" over BWSMarket's geometry. The log asserted a level change that had not
		// happened, which is worse than saying nothing — it is the reason this took a run to
		// spot. `_buildingLevel` and `_buildingScenario` are captured when the worker starts and cannot drift.
		if (region is not null && _buildClock is not null)
		{
			GD.Print($"[game-world] {_buildingLevel} ({_buildingScenario}) built in " +
				$"{_buildClock.ElapsedMilliseconds} ms of WALL time off the main thread");
			_buildClock = null;
		}

		if (region is not null &&
			(!_buildingLevel.Equals($"{start.World}/{start.Level}", System.StringComparison.OrdinalIgnoreCase) ||
			 !_buildingScenario.Equals(targetScenario, System.StringComparison.OrdinalIgnoreCase)))
		{
			// The guest moved or switched scenarios while we were building. Throwing the region away and rebuilding is
			// the only honest outcome — mounting it would put the wrong world under the camera
			// and call it the right one.
			GD.Print($"[game-world] built {_buildingLevel} ({_buildingScenario}) but the guest is now in " +
				$"{start.World}/{start.Level} ({targetScenario}) — discarding it and rebuilding");
			region.QueueFree();
			return null;
		}

		return region;
	}

	/// <summary>
	/// Builds the region the guest named. `sub_82379628` writes the destination before it
	/// starts the game, so Godot is told which region to build rather than inferring one.
	/// </summary>
	private void FollowGuestIntoTheWorld()
	{
		// THE LEVEL THE GUEST IS STANDING IN, not the one a New Game asked for.
		//
		// This used to read `GetStartLevel`, and that only ever worked for a new game. Every
		// writer of those globals is a game-START path; a door (`sub_8283C7F8`), a teleporter,
		// fast travel (`sub_82519B08`) and `World.LoadLevel` (`sub_82350D20`) all put their
		// destination on the CmdLevelChange command object and never touch a global. The
		// version that appeared to work did so because the DEV DEBUG MENU happens to rewrite
		// those globals before it issues `Debug.LoadLevel` — right answer, wrong reason, and it
		// would have done nothing the first time anyone walked through a door.
		//
		// Null is ordinary: before the first load, and during the window when the old Level is
		// released and the new one not yet constructed.
		//
		// OUT OF THE GAME IS THE OTHER UNLOAD EDGE. `byte_83496A5E` is set once by
		// Game_InitDatabases (0x82311648) and cleared only by the game mode's shutdown — a level
		// change never touches it — so its falling edge is the guest stating that it has left
		// the game: Quit to Title, with or without a save. The guest's own shutdown frees its
		// Level and every entity; a region left standing past that point drew a world the guest
		// no longer had, and the front end came up over it.
		//
		// `_torndownKey` is NOT kept across this edge. It exists to stop a level change
		// rebuilding the level being LEFT while the guest still names it; a quit leaves no level
		// named, and the next game the player starts may well be the same level — Continue after
		// Quit to Title — which the guard would otherwise refuse to build until the guest named a
		// different one.
		if (!HostBridge.IsInGame)
		{
			ReleaseRetiredFence();
			_regionPark.DiscardAll(DisposeParkedRegion);
			if (_loaded || _build is not null)
			{
				GD.Print($"[game-world] the guest has left the game — taking " +
					$"{(_loaded ? _standing : _buildingLevel)} down");
				TearDownRegion();
				_torndownKey = 0u;
				_torndownScenario = string.Empty;
			}

			_hasMountedAnyRegion = false;
			if (WorldBuildHeld && _build is null && !RetirementBlocksBuild)
			{
				SetWorldBuildHeld(false);
			}
			return;
		}

		// THE UNLOAD EDGE IS STATE 3: the tick that leaves state 2 is the one that tears down.
		//
		// State 2 (`CmdLevelChange_Update` 0x823D5AA8, jump-table case 1) only waits for the
		// screen fader the command started (`sub_82180F28` at 0x823D5BA4; 1.5 s from
		// `flt_8209CBBC` at 0x82350CF0, for doors, teleporters and fast travel alike). When the
		// fade is done, ONE tick shows the loading screen (0x823D5C30), destroys the entities
		// (`sub_823D6798` at 0x823D5F9C) and stores state 3 (0x823D6054). So all through state 2
		// the old region is alive and fading out under the guest's fader. Freeing it at state 2
		// played that whole fade over an empty frame, which read as a stall after every fast
		// travel and door.
		//
		// `game+0x105` is no use here: it is not cleared until state 3's blocking load returns.
		//
		// FULLLOAD DECIDES WHETHER THERE IS ANYTHING TO TAKE DOWN AT ALL. With `cmd+0x32` clear
		// the guest tears nothing down — state 3 takes the player-manager branch instead of the
		// load, and the teardown is not reachable from it. That is a reposition inside the
		// resident level, so the region must stay standing; freeing it would rebuild a world the
		// guest never unloaded.
		if (_loaded && _build is null && _torndownKey == 0u && !Refii.Core.Engine_GuestFrame.Changed)
		{
			return;
		}

		HostBridge.LevelChange? inFlight = HostBridge.GetLevelChange();

		// ONLY IF WHAT IS STANDING IS NOT WHERE THE GUEST IS GOING.
		//
		// Testing the state alone tears down the region we have just built. The command stays in
		// the queue until state 9 retires it, so the frame after mounting the destination still
		// sees "a full load at state >= 3" and frees it again — a full rebuild of a region that
		// was already correct, repeating for as long as the command lives. The destination is
		// right there on the command; compare it.
		if (_loaded && inFlight is { } change && change.FullLoad && change.State >= 3)
		{
			string destination = $"{change.World}/{change.Level}";
			if (!destination.Equals(_standing, System.StringComparison.OrdinalIgnoreCase))
			{
				GD.Print($"[game-world] the guest is changing level (state {change.State}, " +
					$"travel {change.TravelType}) to {destination} — taking {_standing} down");
				_regionPark.DiscardAll(DisposeParkedRegion);
				TearDownRegion();
				return;
			}

			string liveScenario = ReadLiveScenario(allowStartFallback: false);
			if (ShouldTearDownStandingRegion(_standing, _standingScenario, destination, liveScenario))
			{
				GD.Print($"[game-world] the guest is changing scenario on {_standing} " +
					$"({_standingScenario} -> {liveScenario}, state {change.State}, travel {change.TravelType}) — taking it down");
				_regionPark.DiscardAll(DisposeParkedRegion);
				TearDownRegion();
				return;
			}
		}

		// AND DO NOT BUILD FROM A DESTINATION THAT DOES NOT EXIST YET.
		//
		// The new Level object is not constructed until state 3, so before that
		// `GetCurrentLevel` still names the level being LEFT — and building on it rebuilds the
		// region the player is walking away from. Worse, the completion lines name the CURRENT
		// level, so the log reports the destination over the old level's geometry: a level
		// change that silently rebuilds where you came from is indistinguishable from one that
		// never happened.
		if (inFlight is { FullLoad: true, State: < 3 })
		{
			return;
		}

		bool ready = HostBridge.WorldIsReady();

		// START BUILDING AS SOON AS THE DESTINATION EXISTS — MOUNT ONLY WHEN THE GUEST IS READY.
		//
		// These are two different moments and treating them as one wasted the whole overlap. Our
		// region build measured 18115 ms; gating its START on `ready` put all of that AFTER the
		// guest had finished loading, so the player waited for the guest and then waited for us.
		//
		// The new Level object is constructed in state 3, so from state 3 onward
		// `GetCurrentLevel` already names the destination — and states 4 through 8 (net ack,
		// entrance placement, fade, render fence, peer acks) all run while we build. That is the
		// preload: our work overlaps the guest's instead of following it.
		//
		// NOT EARLIER THAN STATE 3, deliberately. Before it the live Level is still the OLD one,
		// so `GetActiveScenario` — which resolves through the world's {level key -> scenario} map
		// — would hand us the previous level's scenario, and the scenario is what SELECTS THE
		// HEIGHTFIELD. That is the failure that put a childhood entrance in chapter 2's
		// Bowerstone: coherent, plausible, and the wrong map.
		if (HostBridge.GetCurrentLevel() is not { } here || here.Level.Length == 0)
		{
			return;
		}

		// THE SAME RULE WITHOUT THE COMMAND, because the command is not always findable.
		//
		// The state-3 gate above needs a CmdLevelChange in the queue, and the queue dump proved
		// we cannot count on that: a load-from-save carries CmdLoadSaveGame and no level-change
		// command at all, and even during a door transition the command is only in the queue for
		// part of it. So that guard went missing on exactly the frames that mattered, and the
		// build started against the level being LEFT.
		//
		// Remembering the key we tore down needs nothing from the queue. Whatever mechanism
		// moved the player, rebuilding the level we just left is never right — so wait until the
		// guest names a DIFFERENT one. Cleared as soon as it does.
		if (_torndownKey != 0u && here.Key == _torndownKey)
		{
			string guardScenario = ReadLiveScenario(allowStartFallback: false);
			if (IsSameRegionIdentity(here.Key, guardScenario, _torndownKey, _torndownScenario))
			{
				return;
			}
		}

		_torndownKey = 0u;
		_torndownScenario = string.Empty;

		// KEYED ON THE GUEST'S OWN KEY. `here.Key` is Level+0xB4, the guest's FNV-1 of lowercase
		// "world/level", stamped by the Level constructor from `World_ComputeWorldLevelFnv1Key`.
		// Comparing that rather than a formatted name means the edge does not depend on how
		// either side spells a level, and it is one dword instead of two string builds a frame.
		//
		// Still checked even though the unload above normally fires first: a transition that
		// never clears the ready byte would otherwise leave the wrong region standing forever,
		// and this is the cheaper of the two things to be wrong about.
		if (_loaded)
		{
			if (!ready)
			{
				_sawNotReadyWhileLoaded = true;
			}

			if (here.Key == _standingKey)
			{
				if (!ready || _sawNotReadyWhileLoaded)
				{
					string liveScenario = ReadLiveScenario(allowStartFallback: false);
					if (!string.Equals(liveScenario, _standingScenario, System.StringComparison.OrdinalIgnoreCase))
					{
						GD.Print($"[game-world] the guest changed scenario on {_standing} " +
							$"({_standingScenario} -> {liveScenario}) — taking it down");
						_regionPark.DiscardAll(DisposeParkedRegion);
						TearDownRegion();
						return;
					}

					if (ready)
					{
						_sawNotReadyWhileLoaded = false;
					}
				}

				return;
			}

			string destination = $"{here.World}/{here.Level}";
			if (GameRegionPark.ShouldParkForSanctuarySwap(
					Refii.Core.Engine_Title.Active == Refii.Core.Engine_Title.Fable3,
					Refii.Core.Engine_MemoryTier.EffectiveTier,
					unloaded: false,
					_holdingForProps,
					_standing,
					destination))
			{
				ParkStandingRegion(destination);
				string parkScenario = ReadLiveScenario(allowStartFallback: false);
				if (TryMountParkedRegion(here, parkScenario))
				{
					return;
				}
			}
			else
			{
				GD.Print($"[game-world] the guest is in {destination} but {_standing} " +
					$"is standing (key 0x{_standingKey:X8} -> 0x{here.Key:X8}) — taking it down");
				_regionPark.DiscardAll(DisposeParkedRegion);
				TearDownRegion();
				// Build the destination once the old region has retired (GameWorld.Retirement.cs).
				return;
			}
		}

		HostBridge.CurrentLevel start = here;

		// THE HOLD FROM THE GUEST'S STATED LOAD. Level-change state 7 asks IsEnginePreLoading once
		// (TU1 0x823D65D0 / disc 0x8245DBB0) and goes on when the answer is 0; the answer is the hold.
		// From state 3 the guest has stated the destination, and with nothing standing a build or a
		// parked mount follows, so the hold goes up now instead of when the build can start (banks
		// still mounting, a retirement still running). Not for a destination whose build failed:
		// the failure path releases the hold and must not have it raised again.
		if (_build is null && !WorldBuildHeld && inFlight is { FullLoad: true, State: >= 3 } &&
			!$"{start.World}/{start.Level}".Equals(_reportedFailure, System.StringComparison.Ordinal))
		{
			SetWorldBuildHeld(true);
			GD.Print($"[game-world] the guest states a load of {start.World}/{start.Level} (state {inFlight.Value.State}); " +
				"holding it in its loading screen until the region is built");
		}

		if (!_announced)
		{
			_announced = true;
			GD.Print($"[game-world] the guest is going to {start.World}/{start.Level} " +
				$"(entrance '{start.Entrance}')");
		}

		// The editor's own construction path, then mount it under the live camera.
		//
		// NOTHING BELOW LATCHES _loaded UNTIL IT HAS ACTUALLY BUILT. The guest can cross into
		// the game before Engine_GameAssets has finished mounting — the mount is asynchronous
		// and TryBuildLevel answers "banks are not mounted" until it completes — so latching on
		// the attempt turns a few frames of bad luck into a permanently empty world that no
		// later frame ever retries.
		if (Refii.Assets.Engine_GameAssets.Instance is not { } assets)
		{
			return;
		}

		if (_build is null)
		{
			string targetScenario = ReadLiveScenario(allowStartFallback: !_hasMountedAnyRegion);
			assets.CurrentScenario = targetScenario;
			if (!_scenarioReported)
			{
				_scenarioReported = true;
				uint[] layers = HostBridge.GetActiveLayers();
				GD.Print($"[game-world] the guest's scenario is '{targetScenario}', " +
					$"{layers.Length} layer(s) active");
			}

			// The back-off from a failed attempt. Costs nothing when there has not been one.
			if (_retryDelay > 0)
			{
				--_retryDelay;
				return;
			}

			if (TryMountParkedRegion(start, targetScenario))
			{
				return;
			}

			string buildDestination = $"{start.World}/{start.Level}";
			string buildKey = $"{buildDestination}|{targetScenario}";
			if (_latchedFailedTarget.Length != 0)
			{
				if (string.Equals(_latchedFailedTarget, buildKey, System.StringComparison.Ordinal))
				{
					return;
				}
				_latchedFailedTarget = string.Empty;
			}

			_regionPark.DiscardSlot(GameRegionPark.SlotFor(buildDestination), DisposeParkedRegion);

			StartBuild(assets, start, targetScenario);
			return;
		}

		if (!_build.IsCompleted)
		{
			return;
		}

		// THE MOUNT GATE — and it must not be `ready` alone, or it deadlocks against the hold.
		//
		// `ready` is state 9. We hold the guest at state 7. So waiting for state 9 to mount, and
		// holding until we mount, is a circular wait: the run stalled at exactly this line with
		// "built and waiting for the guest to finish its own load" as its last word, forever.
		//
		// STATE 5 IS THE REAL ANSWER, and the contract already said so. Every entity a region
		// contributes is constructed in the blocking load in state 3 and ACTIVATED IN STATE 5;
		// there is no budgeted or deferred spawn path. States 6, 7 and 8 are a screen fade, this
		// render fence and co-op peer acknowledgement — not one of them touches an entity. So a
		// command that has reached state 5 has a complete entity set, and `ready` is simply a
		// later, coarser signal for the same fact.
		//
		// `ready` is still honoured for the case with no command in flight — the command retires
		// itself in state 9, so anything that arrives after that has only the byte to go on.
		//
		// (Entities can still appear later, but only on demand: the deferred store at
		// entityMgr+160 instantiates one at a time by uid when a quest or AI asks. GameEntities
		// polls every frame, so those arrive on their own.)
		// AND A CEILING ON IT. Any wait whose release depends on the host correctly reading guest
		// memory can be wrong, and when it is wrong the player gets a frozen loading screen with
		// no recourse. Mounting a few frames early is a cosmetic risk; never mounting is not.
		// THE GUEST'S OWN "the world is activated" BIT, and it is the answer for both paths.
		//
		// `World+0xA8` is set by the entity activator `sub_823640E0` and cleared by the world
		// teardown. Travel reaches the activator from level-change state 5; a load-from-save
		// reaches the SAME function from its own state 2. So this one poll replaces both of the
		// mechanism-specific gates below, and needs nothing walked or matched.
		//
		// The other two stay as corroboration, and the frame limit stays as a backstop — but if
		// this works they should never be what decides, and the log will say which one did.
		bool active = HostBridge.WorldIsActive();
		bool activeSupported = (HostBridge.TryGetAbiVersion() ?? 0) >= 50;
		bool hasFullLoadInFlight = inFlight is { FullLoad: true };
		int inFlightState = (int)(inFlight?.State ?? 0u);
		bool guestEntitiesReady = AreGuestEntitiesReadyForMount(
			active, ready, activeSupported, hasFullLoadInFlight, inFlightState, waitFrames: 0, waitLimit: 1);
		bool entitiesComplete = guestEntitiesReady || _entityWaitFrames >= EntityWaitFrameLimit;

		if (!entitiesComplete)
		{
			++_entityWaitFrames;
			// NAMES WHAT IT IS WAITING FOR, and keeps saying so. "Waiting for the guest", said
			// once, is true and useless: with three signals feeding this gate the only useful
			// line is the one that prints all of them.
			if (_entityWaitFrames % EntityWaitReportFrames == 0)
			{
				_waitingForGuest = true;
				GD.Print($"[game-world] {start.World}/{start.Level} is built; waiting for the " +
					"guest to activate its entities (needs level-change state 5, currently " +
					$"{(inFlight is { } s ? s.State.ToString() : "no command in flight")}, " +
					$"worldReady={ready}, worldActive={active})" +
					// The queue itself when we cannot find the command in it. `worldReady` false
					// with no command found is a contradiction — the byte is only clear between
					// state 3 and state 9 — so one of the two reads is wrong, and this says which.
					(inFlight is null
						? $"\n    gameflow queue: {HostBridge.DescribeGameFlowQueue()}"
						: string.Empty));
			}

			return;
		}

		if (_entityWaitFrames >= EntityWaitFrameLimit && !guestEntitiesReady)
		{
			GD.PrintErr($"[game-world] the guest never reported its entities ready for " +
				$"{start.World}/{start.Level} after {_entityWaitFrames} frame(s) " +
				$"(worldActive={active}, worldReady={ready}, level change " +
				$"{(inFlight is { } c ? $"state {c.State}" : "not in the queue")}) — " +
				"mounting anyway rather than leaving the world unreachable.");
		}

		_waitingForGuest = false;
		_entityWaitFrames = 0;

		string currentScenario = ReadLiveScenario(allowStartFallback: !_hasMountedAnyRegion);
		Node3D? region = TakeBuiltRegion(start, currentScenario, out bool failed);
		if (region is null)
		{
			// A FAILED BUILD MUST NOT LATCH — but it must not spin either.
			//
			// `_loaded` stays false and `_build` clears so a later frame retries, because the
			// guest can reach the game before the banks finish mounting and treating those few
			// frames as fatal left a permanently empty world.
			//
			// But a build that failed for a REASON (rather than for "not mounted yet") will fail
			// again on the next frame with the same inputs, so retrying at frame rate cannot
			// help — it only spawns a task per frame and buries the real error under its own
			// repetition. Back off, and say so once per destination: a failure on a different
			// level is news, the same one again is not.
			// RELEASE ON FAILURE TOO. A hold that outlives its build parks the guest at state 7
			// forever, loading music playing, which is indistinguishable from a hung load — and
			// far worse than the empty world the failure would otherwise leave.
			SetWorldBuildHeld(false);
			_build = null;
			_retryDelay = RetryFrames;

			if (failed)
			{
				string destination = $"{start.World}/{start.Level}";
				if (_hasMountedAnyRegion)
				{
					_latchedFailedTarget = $"{destination}|{currentScenario}";
				}
				if (destination != _reportedFailure)
				{
					_reportedFailure = destination;
					GD.PrintErr($"[game-world] could not build {destination}: {_buildError}");
				}
			}

			return;
		}

		_loaded = true;
		ReadyForWarmupAndSettle = false;
		System.Threading.Interlocked.Exchange(ref _activeWorldFrames, 0);
		System.Threading.Interlocked.Exchange(ref _settleFrames, 0);
		HasActiveWorld = true;
		_standing = $"{start.World}/{start.Level}";
		_standingKey = here.Key;
		_standingScenario = _buildingScenario;
		_hasMountedAnyRegion = true;
		_sawNotReadyWhileLoaded = false;
		_meshCopiesForgottenForRegion = null;
		_region = region;
		_holdingForProps = true;
		_propHoldFrames = 0;
		_readyFrames = 0;
		long mountFrom = System.Diagnostics.Stopwatch.GetTimestamp();
		System.TimeSpan mountPause = System.GC.GetTotalPauseDuration();
		Dx12Skip3dMask skip3d = ResolveDx12Skip3d();
		ApplyDx12Skip3d(region, skip3d);
		AddChild(region);
		Refii.Level.Engine_StaticHiZCuller.RegisterRegionTerrain(region);
		Refii.Core.Engine_FramePhases.ArmDrawTrace("mount", 2);
		double mountTreeMs = System.Diagnostics.Stopwatch.GetElapsedTime(mountFrom).TotalMilliseconds;
		Refii.Models.Engine_ClassicLoad.Begin(region);
		Refii.Models.Engine_PipelineWarmup.Begin();

		SetStreamBudget(region, HeldStreamMsPerFrame);

		if ((skip3d & (Dx12Skip3dMask.Water | Dx12Skip3dMask.Reflections)) == 0)
		{
			MountWaterReflections(region);
		}

		// The sun's far cascades exist for the landscape; this stops every crate in 300 metres
		// riding along in them. Godot's sun casts nothing under classic (the guest's cascades
		// take the casters, each with its own stated reach), so there it has nothing to do.
		if (!Refii.Models.Engine_ClassicMaterial.Active)
		{
			region.AddChild(new Refii.Lighting.Engine_ShadowReach
			{
				Name = Refii.Lighting.Engine_ShadowReach.NodeName,
			});
		}

		// NOT RELEASED HERE. Mounting is not the same as being ready to look at.
		//
		// `Engine_PropStreamer` pages props in over frames AFTER the mount, at 25 ms a frame, so
		// the region enters the tree as terrain and fills in afterwards. Releasing on AddChild
		// let the guest resume into exactly that: a screenshot of bare ground under a white sky
		// with the hero walking through it. The hold now runs until the streamer has drained —
		// see `ReleaseWhenPropsHaveStreamed`.

		// THE REGION'S OWN COPY OF EVERY ENTITY THE GUEST PLACES, indexed so it can be retired
		// one record at a time as the guest claims it.
		//
		// Both halves of the region are built from the level's `.save` map and so is the guest,
		// so a door is drawn twice — a ghost you cannot interact with standing inside the one
		// you can. The obvious cure is to delete the static half outright and it is wrong twice
		// over: the props container also holds foliage, engine_level blocks and companion parts
		// that no `.save` record names and the guest never states, and of the guest's 1437 live
		// entities only 1030 name a model at all, so the rest have no live copy to replace the
		// static one with. Freeing the whole container emptied the street.
		//
		// The container is handed to GameEntities alive. Freeing it here and passing the freed
		// node on the next statement leaves nothing for the one-at-a-time retirement to do —
		// `IsInstanceValid` is already false when the first entity arrives.
		Refii.Core.Engine_LoadTimeline.Mark("mounted");
		long staticWorldFrom = System.Diagnostics.Stopwatch.GetTimestamp();
		Refii.Entities.Engine_StaticWorldRegistry.MountRegion(start.Level, region);
		long staticWorldTicks = System.Diagnostics.Stopwatch.GetTimestamp() - staticWorldFrom;
		Refii.Entities.Engine_StaticWorldRegistry.Stats staticStats = Refii.Entities.Engine_StaticWorldRegistry.GetStats();
		Refii.Core.Engine_LoadTimeline.Add(Refii.Core.Engine_LoadTimeline.Category.StaticWorld,
			staticWorldTicks, staticStats.TrackedRecords);
		GD.Print($"[game-world] P4 static world owns {staticStats.TrackedRecords} `.save` record(s) across region `{start.Level}`");

		// Alongside the region, not inside it: the live entities carry the whole guest-to-Godot
		// map themselves, exactly as the camera does.
		Refii.Level.Engine_LevelScene.TryGetLevelGdbView(region, out Refii.Gdb.GdbView? levelGdbView);
		Refii.Entities.Engine_CorpsePolicy.SetActiveLevelGdb(levelGdbView);
		if ((skip3d & Dx12Skip3dMask.Entities) == 0)
		{
			_entities = new GameEntities
			{
				Name = "GameEntities",
				ProcessPriority = 500,
			};
			AddChild(_entities);
		}

		// The effects the guest plays for itself, beside the entities and for the same reason:
		// the region's own FX are the ones the level STATES, and every effect that starts because
		// something happened — a spell, an impact, a fire catching — exists only in the guest.
		// It censuses by default and draws only under REFII_FX_LIVE=1; see GameFx.
		if (!Refii.Core.Engine_RendererMode.ClassicActive && (skip3d & Dx12Skip3dMask.Fx) == 0)
		{
			_fx = new GameFx
			{
				Name = "GameFx",
				ProcessPriority = 510,
			};
			AddChild(_fx);
		}

		// Zero-energy lights paired with every mesh, so Mobile's per-draw pipeline stops
		// changing with the lamps in reach (`stable_light_counts`, off unless configured).
		Refii.Renderer.Mobile.MobileStableLightCounts.Configure(Refii.Core.Engine_RefiiConfig.Read(out _));
		Refii.Renderer.Mobile.MobileStableLightCounts.Mount(this);
		GD.Print($"[game-world] built and mounted {start.World}/{start.Level} ({_standingScenario}) in " +
			$"{System.Diagnostics.Stopwatch.GetElapsedTime(mountFrom).TotalMilliseconds:0} ms (tree {mountTreeMs:0}, " +
			$"static world {staticWorldTicks * 1000.0 / System.Diagnostics.Stopwatch.Frequency:0}, " +
			$"gc pause {(System.GC.GetTotalPauseDuration() - mountPause).TotalMilliseconds:0})");
	}

	/// <summary>
	/// Frees the standing region so the next one can be built.
	///
	/// BOTH NODES, and the entity feed FIRST. `GameEntities` holds the region's static-twin
	/// map and one node per live entity keyed on a guest address; leaving it up across a level
	/// change would have it reconciling this region's records against the next region's
	/// entities, which is not a wrong picture so much as two worlds mixed together.
	///
	/// `QueueFree` rather than `Free`: this runs from `_Process`, which is inside the very
	/// tree walk that would be mutated, and freeing a node out from under that is the one way
	/// to crash a Godot frame from managed code. The nodes are detached immediately so nothing
	/// finds them again in the meantime, and reclaimed at the end of the frame.
	///
	/// THE TEARDOWN POLICY: retires the outgoing region over the next frames via
	/// <see cref="BeginRegionRetirement"/> (GameWorld.Retirement.cs).
	/// </summary>
	private void TearDownRegion()
	{
		Refii.Lighting.Engine_LevelShadowPrebuild.ClearActiveScenario();
		Refii.Core.Engine_FreeCamera.DevFreeCamActive = false;
		GameDevTabLua.ReleaseWorldPause();
		Refii.Level.Engine_PropStreamer.StopAll();
		Refii.Level.Engine_GpuIndirectFoliage.DetachAllOnMainThread();

		BeginRegionRetirement();
		if (_entities is not null)
		{
			RemoveChild(_entities);
			_entities.QueueFree();
			_entities = null;
		}
		Refii.Entities.Engine_CorpsePolicy.SetActiveLevelGdb(null);

		// Reset host-side walk & cached texture layer state before incoming region entities arrive.
		HostBridge.ResetEntityWalkState();
		HostBridge.ClearEntityTextureLayers();
		Refii.Entities.Engine_EntitySkeleton.ClearTopologyCache();

		// Alongside the entity feed, and for its reason: this holds one node per LIVE guest
		// effect keyed on a guest pointer, and the guest reuses those addresses. Left standing
		// across a level change it would match the next region's effects against this region's
		// nodes — not a wrong picture so much as two worlds mixed together.
		if (_fx is not null)
		{
			RemoveChild(_fx);
			_fx.QueueFree();
			_fx = null;
		}

		if (_reflections is not null)
		{
			// BEFORE the region, not after. These viewports hold a texture the region's water
			// materials point at, and a level change frees the region out from under them.
			RemoveChild(_reflections);
			_reflections.QueueFree();
			_reflections = null;
		}

		if (_region is not null)
		{
			RemoveChild(_region);
			_region.QueueFree();
			_region = null;
			_meshCopiesForgottenForRegion = null;
		}

		// QueueFree has not completed here; PumpRegionRetirement waits for producers and queued deletion before clearing caches.

		// REMEMBERED BEFORE IT IS CLEARED. Everything below forgets what was standing, and the
		// one thing the next build must not do is recreate it.
		_torndownKey = _standingKey;
		_torndownScenario = _standingScenario;

		EndHostAim(forwardResidualDelta: false);
		_cameraDirty = true;
		LastMouseLook = null;

		_loaded = false;
		HasActiveWorld = false;
		ReadyForWarmupAndSettle = false;
		System.Threading.Interlocked.Exchange(ref _activeWorldFrames, 0);
		System.Threading.Interlocked.Exchange(ref _settleFrames, 0);
		_standing = string.Empty;
		_standingKey = 0u;
		_standingScenario = string.Empty;
		_buildingScenario = string.Empty;
		_sawNotReadyWhileLoaded = false;
		_waitingForGuest = false;
		_holdingForProps = false;
		Refii.Lighting.Engine_GiRefresh.HoldForWorldLoad = false;
		Refii.Models.Engine_ClassicLoad.End();
		Refii.Models.Engine_PipelineWarmup.End();
		Refii.Models.Engine_ClassicVertexBakes.Clear();
		Refii.Models.Engine_ClassicPrtRows.Clear();
		Refii.Level.Engine_ModernMist.SetLevelVolumes(null);
		Refii.Level.Engine_BuildingVolumes.Clear();
		Refii.Level.Engine_ClassicRoofs.ClearStatic();
		Refii.Lighting.Engine_LevelLights.ResetRuntimeLightIndex();
		Refii.Level.Engine_WeatherShelter.Reset();

		_entityWaitFrames = 0;
		_build = null;
		_buildError = string.Empty;

		// The once-only reports are once PER REGION, not once per run. Left latched, the second
		// level would build in silence and the log would read as though nothing had happened —
		// and the scenario line matters most exactly here, since a level change is when the
		// guest is most likely to name a different one.
		_announced = false;
		_scenarioReported = false;

		// AND THE CAPPED ONES TOO, for the same reason and a sharper one. `TraceEntities` stops
		// after ten reports, and those ten were being spent on the first two regions of a run —
		// so Ravenscar, the region that actually had an entity problem, produced no
		// `[guest-entities]` line at all and the live count could not be read off the log. A
		// rate limit that never resets measures whichever level happened to load first.
		_entityReports = 0;
		_entityTicks = 0;

		// Per region for the same reason: a run total cannot say whether the level now standing
		// is the one whose models are not arriving.
		Refii.Models.Engine_BnkMeshLoader.ResetEmptyMeshCounts();
	}

	/// <summary>
	/// Gives every water body in the region a mirrored view of the world to reflect.
	///
	/// Mounted HERE rather than in <c>Engine_LevelScene</c> because a planar reflection needs the
	/// camera it is a reflection of, and the scene builder has none — it runs on a worker and
	/// produces a detached node. GameWorld owns the camera and the region both, so it is the one
	/// place where the two meet.
	/// </summary>
	private void MountWaterReflections(Node3D region)
	{
		// Keep the main camera reflection bit synchronized even on waterless levels so Hi-Z
		// preserveReflection masking still hides occluded props from the main pass.
		Refii.Level.Engine_ReflectionLayer.SyncMainCameraCullMask(_camera);

		if (region.GetNodeOrNull<Node3D>(Refii.Level.Engine_LevelScene.WaterNodeName)
			is not Node3D water)
		{
			return;
		}

		_reflections = new Refii.Level.Engine_WaterReflection
		{
			Name = Refii.Level.Engine_WaterReflection.NodeName,
		};

		// Added before Mount so the SubViewports are inside the tree when they are asked for their
		// textures — a detached SubViewport has no render target and hands back nothing.
		AddChild(_reflections);
		_reflections.Mount(water, _camera);
	}

}
