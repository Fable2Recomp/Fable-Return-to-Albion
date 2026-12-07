using Godot;
using Refii.Core;
using Refii.Host;

namespace Refii.Game;

public partial class GameWorld
{

	public override void _ExitTree()
	{
		EndHostAim(forwardResidualDelta: false);
		_cameraDirty = true;
		_cachedRootViewport = null;
		if (_preDrawDetailProvider is not null &&
		    ReferenceEquals(Refii.Core.Engine_FramePhases.PreDrawDetailProvider, _preDrawDetailProvider))
		{
			Refii.Core.Engine_FramePhases.PreDrawDetailProvider = null;
		}
		_preDrawDetailProvider = null;
		Refii.Core.Engine_RdHealth.RegisterDeviceLostHandler(null);
		Refii.Lighting.Engine_LevelLighting.ReleaseCompositor(_camera, releaseStaticFallbacks: true);
		if (GetViewport() is { } rootViewport)
		{
			rootViewport.Disable3D = false;
		}
	}

	private ulong _cameraOffsetOneGuestFrame = ulong.MaxValue;
	private float[]? _cameraOffsetOneCached;

	private void ApplyCameraToGodot(Transform3D transform, float fov)
	{
		// A mod's display offset (camera_offset) moves the picture only: everything above keeps the
		// stated camera, and the guest is never told. Cached per guest frame.
		ulong gf = Refii.Core.Engine_GuestFrame.Frame;
		if (gf != _cameraOffsetOneGuestFrame || Refii.Core.Engine_GuestFrame.Changed)
		{
			_cameraOffsetOneGuestFrame = gf;
			_cameraOffsetOneCached = HostBridge.GetCameraOffset(1);
		}

		float[]? offset = _cameraOffsetOneCached;
		transform = Refii.Camera.Engine_CameraViews.Offset(transform, offset);
		fov = Refii.Camera.Engine_CameraViews.OffsetFov(fov, offset);
		if (_cameraDirty || !_lastCameraTransform.IsEqualApprox(transform))
		{
			_camera.GlobalTransform = transform;
			_lastCameraTransform = transform;
		}

		if (float.IsFinite(fov) && fov >= 1f && fov <= 179f &&
			(_cameraDirty || !Mathf.IsEqualApprox(_lastCameraFov, fov)))
		{
			_camera.Fov = fov;
			_lastCameraFov = fov;
		}

		if (_cameraDirty || _lastKeepAspect != Camera3D.KeepAspectEnum.Height)
		{
			_camera.KeepAspect = Camera3D.KeepAspectEnum.Height;
			_lastKeepAspect = Camera3D.KeepAspectEnum.Height;
		}

		_cameraDirty = false;
	}

	private void EndHostAim(bool forwardResidualDelta)
	{
		bool wasActive = _hostAimCamera.Active || HostAimActive;
		_hostAimCamera.End();
		_lastObservedCameraManager = 0u;
		_lastObservedCameraPush = 0u;
		_lastObservedCameraGameTick = 0u;
		HostBridge.SetHostAim(false, Vector3.Zero);
		HostAimActive = false;
		HostAimObject = 0u;
		ActiveAimFov = 0f;

		Vector2 residual = GameInput.TakeHostAimDelta();
		if (forwardResidualDelta && wasActive && residual != Vector2.Zero)
		{
			HostBridge.PostMouseLook(residual.X, residual.Y);
		}
	}

	private void EvaluateAndApplyHostAim(double delta, uint cameraTick, bool hasPair)
	{
		Vector2 hostDelta = GameInput.TakeHostAimDelta();
		_hostAimCamera.ApplyMouseDelta(hostDelta.X, hostDelta.Y);
		Transform3D aimDrawn = _hostAimCamera.Evaluate(
			Refii.Entities.Engine_DrawnFrame.NowUsec,
			Refii.Entities.Engine_DrawnFrame.DrawTick,
			delta,
			out float aimFov,
			out Vector3 guestForward);

		ActiveAimFov = aimFov;
		HostBridge.SetHostAim(true, guestForward);
		_cameraLine.Reset(cameraTick, aimDrawn, aimFov);
		_displayPair = false;
		_lineDrawn = aimDrawn;
		_aheadTurn = Basis.Identity;
		++BlendedCameras;

		ApplyCameraToGodot(aimDrawn, aimFov);
		SampleCameraTrace(aimDrawn.Origin, CameraObserved, cameraTick);
		_split.Follow(_camera);

		if (!_reported)
		{
			_reported = true;
			GD.Print($"[game-world] driving Godot's camera from host aim: " +
				$"pos={aimDrawn.Origin} fov={_camera.Fov:F1}deg " +
				$"pair={(hasPair ? "yes" : "no")}");
			Refii.Core.Engine_FramePhases.ArmDrawTrace("camera-drive", 5);
		}
	}

	/// <summary>
	/// A whole read of the mouse's account, paired with the camera read inside it. A turn the
	/// guest's camera absorbed since the last whole read is carried by this camera and was drawn
	/// ahead of the last one, so the drawn history is restated by it, about the point it was drawn
	/// turning about (<see cref="Refii.Core.Engine_MouseLook"/>): the view does not move, and the
	/// timeline goes on blending only the camera's own motion. A turn absorbed while none was drawn
	/// ahead (the camera had refused the mouse until this update) is left to the timeline to glide.
	/// </summary>
	private void ObserveMouseLook(HostBridge.MouseLookState look, bool allowTurnAbout = true)
	{
		int drawnMode = _mouseLook.Mode;
		Vector3 drawnPivot = _mouseLook.PivotOffsets;
		(double right, double up) = _mouseLook.Observe(look.Posted, look.Taken, look.Absorbed,
			look.PostedPitch, look.TakenPitch, look.AbsorbedPitch, look.Factor, look.Pivot, look.Mode,
			look.PitchLimit, look.Aim);
		if (allowTurnAbout && (right != 0.0 || up != 0.0) &&
			drawnMode != Refii.Core.Engine_MouseLook.ModeNone && !_cameraLine.Empty)
		{
			Transform3D newest = _cameraLine.Newest;
			_cameraLine.TurnAbout(Refii.Core.Engine_MouseLook.PivotFor(newest, drawnMode, drawnPivot),
				Refii.Core.Engine_MouseLook.Rotation(newest, drawnMode, right, up));
		}

		MouseLookMode = _mouseLook.Mode;
		MouseLookPivot = _mouseLook.PivotOffsets;
		MouseLookAbsorbed = _mouseLook.Absorbed;
		MouseLookAbsorbedPitch = _mouseLook.AbsorbedPitch;
		MouseLookFlicks = look.Flicks;
		MouseLookSequence = look.Sequence;
	}

	/// <summary>
	/// THE MOUSE'S TURN AT THE DISPLAY RATE: the camera the timeline draws, turned by the part of
	/// the mouse's turn no guest camera update has taken yet, the way the guest's camera turns —
	/// about its focus, in place, or with the ranged aim about the hero's head. Nothing is predicted:
	/// the guest turns exactly this much in its next update, and the statement that carries it
	/// restates the history by the same.
	/// </summary>
	private Transform3D DrawMouseLook(Transform3D drawn)
	{
		MouseLookOutstanding = _mouseLook.Outstanding;
		(Vector3 pivot, Basis turn) = _mouseLook.Ahead(drawn);
		MouseLookOutstandingPitch = _mouseLook.Mode == Refii.Core.Engine_MouseLook.ModeAim
			? Refii.Core.Engine_MouseLook.BoundPitch(drawn, _mouseLook.OutstandingPitch, _mouseLook.PitchLimit)
			: 0.0;
		MouseLookAim = _mouseLook.Aim;
		_aheadPivot = pivot;
		_aheadTurn = turn;
		return _mouseLook.DrawAhead(drawn);
	}

	/// <summary>
	/// One stated camera as a Godot transform and a vertical fov, or false when it cannot be
	/// drawn from. Applied to BOTH halves of the guest's pair, so a torn or half-built previous
	/// camera can never reach the blend.
	/// </summary>
	/// <remarks>
	/// A non-finite camera makes every depth NaN: Godot sorts its render list with std::sort,
	/// whose unguarded final pass walks off the array on NaN comparisons and faults forever.
	/// `IsZeroApprox()` admits NaN, and an infinite forward becomes NaN in `Normalized()`, hence
	/// the explicit finiteness tests. The blocks this reads are unsynchronised, so a torn read
	/// is expected; the caller holds the last good camera.
	///
	/// The fov needs its own check: `Camera3D.set_fov` tests `fov &lt; 1 || fov > 179`, which
	/// stores a NaN. `VerticalFovDegrees` is `Atan(Tan(h * 0.5))`, so an infinite horizontal fov
	/// arrives as NaN.
	/// </remarks>
	internal static bool TryStatedCamera(
		HostBridge.GuestCamera camera, out Transform3D stated, out float verticalFov)
	{
		stated = Transform3D.Identity;
		verticalFov = 0f;

		Vector3 position = ToGodot(camera.Position);
		Vector3 forward = ToGodot(camera.Forward).Normalized();
		Vector3 up = ToGodot(camera.Up);

		if (!position.IsFinite() || !forward.IsFinite() || !up.IsFinite() ||
			position.Length() > MaxCameraReach || forward.IsZeroApprox())
		{
			++NonFiniteCameras;
			return false;
		}

		// Re-orthonormalise up against forward. This matches the guest rather than fighting
		// it — it does the same Gram-Schmidt itself in sub_822B52F8, correcting UP and
		// holding FORWARD fixed.
		Vector3 basisZ = -forward;
		Vector3 basisY = (up - basisZ * up.Dot(basisZ)).Normalized();

		// Gram-Schmidt can hand back NaN from finite inputs when up is parallel to forward:
		// the subtraction cancels to zero and Normalized() divides by it. Same reason as
		// above, IsZeroApprox alone would not see it.
		if (!basisY.IsFinite() || basisY.IsZeroApprox())
		{
			++NonFiniteCameras;
			return false;
		}

		float fov = camera.VerticalFovDegrees;
		if (!float.IsFinite(fov) || fov < 1f || fov > 179f)
		{
			++NonFiniteCameras;
			return false;
		}

		stated = new Transform3D(new Basis(basisY.Cross(basisZ), basisY, basisZ), position);
		verticalFov = fov;
		return true;
	}

	private uint _cameraCutsSeen;
	private uint _lastObservedCameraPush;
	private uint _lastObservedCameraManager;
	private uint _lastObservedCameraGameTick;
	private Refii.Camera.Engine_CameraDisplay.Step _displayFrom;
	private Refii.Camera.Engine_CameraDisplay.Step _displayTo;
	private uint _displayPush;
	private bool _displayPair;

	/// <summary>
	/// Resolves the timeline stamp for a camera observation. Standard 15 Hz camera pushes align
	/// with integer game ticks (<paramref name="cameraTick"/>), matching <see cref="GameEntities"/>;
	/// a sub-tick <paramref name="frameStamp"/> is used only when a second distinct push arrives
	/// within the same integer game tick (e.g. a genuine 30 Hz camera update).
	/// </summary>
	public static double ResolveCameraObserveStamp(
		bool isEmpty,
		bool snap,
		bool managerChanged,
		bool pushed,
		uint cameraTick,
		uint lastObservedGameTick,
		double frameStamp,
		double newestTick)
	{
		if (!isEmpty && !snap && !managerChanged && pushed &&
			cameraTick == lastObservedGameTick && !double.IsNaN(frameStamp) && frameStamp > newestTick)
		{
			return frameStamp;
		}

		return cameraTick;
	}

	private void RecordObservedCameraPush(Refii.Camera.Engine_CameraRig.Manager manager, uint cameraTick)
	{
		_lastObservedCameraPush = manager.Pushes;
		_lastObservedCameraManager = manager.Address;
		_lastObservedCameraGameTick = cameraTick;
	}

	/// <summary>Frames whose drawn camera took the law's shape between two stated steps; run total.</summary>
	public static long ShapedCameras;

	private void TakeDisplayStep(Refii.Camera.Engine_CameraRig.Manager manager, bool restart)
	{
		if (manager.Live is not { } live)
		{
			_displayPair = false;
			return;
		}

		if (!restart && manager.Pushes == _displayPush)
		{
			return;
		}

		_displayPair = !restart && manager.Pushes == _displayPush + 1u && manager.Previous is { Known: true };
		_displayPush = manager.Pushes;
		_displayTo = new Refii.Camera.Engine_CameraDisplay.Step(live, manager.LiveEase);
		_displayFrom = _displayPair
			? new Refii.Camera.Engine_CameraDisplay.Step(manager.Previous!.Value, manager.PreviousEase)
			: _displayTo;
	}

	private Transform3D AdvanceCameraLine(out float fov)
	{
		Transform3D drawn = _cameraLine.Advance(Refii.Entities.Engine_DrawnFrame.NowUsec,
			Refii.Entities.Engine_DrawnFrame.DrawTick);
		fov = _cameraLine.DrawnScalar;
		if (!_displayPair || !Refii.Camera.Engine_CameraDisplay.Shaped(_displayFrom, _displayTo))
		{
			return drawn;
		}

		float phase = (float)_cameraLine.Phase(Refii.Entities.Engine_DrawnFrame.DrawTick);
		if (!(phase > 0f) || phase >= 1f)
		{
			return drawn;
		}

		if (Refii.Camera.Engine_CameraFeed.AsGuestCamera(
				Refii.Camera.Engine_CameraDisplay.Evaluate(_displayFrom, _displayTo, phase)) is not { } law ||
			Refii.Camera.Engine_CameraFeed.AsGuestCamera(
				Refii.Camera.Engine_CameraDisplay.Blend(_displayFrom.Block, _displayTo.Block, phase)) is not { } straight ||
			!TryStatedCamera(law, out Transform3D lawDrawn, out float lawFov) ||
			!TryStatedCamera(straight, out Transform3D straightDrawn, out float straightFov))
		{
			return drawn;
		}

		++ShapedCameras;
		fov += lawFov - straightFov;
		return drawn * (straightDrawn.AffineInverse() * lawDrawn);
	}

}
