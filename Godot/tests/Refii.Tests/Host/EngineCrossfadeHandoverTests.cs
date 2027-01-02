namespace Refii.Tests;

using System;
using GdUnit4;
using static GdUnit4.Assertions;
using Godot;
using Refii.Animations;

[TestSuite]
public class EngineCrossfadeHandoverTests
{
	private const float FrameSeconds = 1f / 60f;
	private const float IdleHeight = 0.83f;
	private const float RunHeight = 0.75f;
	private const float RunAngle = 0.6f;
	private const float OpenShare = 0.2f;
	private const float LargestSmoothStep = 0.012f;
	private const uint WalkRecord = 0x53u;
	private const uint RunRecord = 0x54u;
	private const uint IdleRecord = 0x52u;
	private const uint NoRecord = 0u;

	private readonly Quaternion[] _rotation = new Quaternion[1];
	private readonly float[] _rotationWeight = new float[1];
	private readonly Vector3[] _position = new Vector3[1];
	private readonly float[] _positionWeight = new float[1];

	[TestCase]
	public void ARecordReplacedDuringItsFadeInDoesNotJump()
	{
		Engine_CrossfadeHandover handover = new Engine_CrossfadeHandover(1);
		float height = Draw(handover, WalkRecord, OpenShare, IdleHeight, 0f);
		float angle = _rotation[0].GetAngle();
		float largestStep = 0f;
		float largestTurn = 0f;
		int frames = (int)(Engine_CrossfadeHandover.HandoverSeconds / FrameSeconds) + 2;

		for (int frame = 0; frame < frames; ++frame)
		{
			float next = Draw(handover, RunRecord, 1f, RunHeight, RunAngle);
			float nextAngle = _rotation[0].GetAngle();
			largestStep = Mathf.Max(largestStep, Mathf.Abs(next - height));
			largestTurn = Mathf.Max(largestTurn, Mathf.Abs(nextAngle - angle));
			height = next;
			angle = nextAngle;
		}

		AssertThat(largestStep).IsLess(LargestSmoothStep);
		AssertThat(largestTurn).IsLess(RunAngle / 5f);
		AssertThat(height).IsEqualApprox(RunHeight, 1e-5f);
		AssertThat(angle).IsEqualApprox(RunAngle, 1e-3f);
		AssertThat(handover.Pending).IsFalse();
	}

	[TestCase(NoRecord)]
	[TestCase(IdleRecord + 0x10u)]
	public void AFadeThatLosesTheRecordUnderneathDoesNotJump(uint partner)
	{
		Engine_CrossfadeHandover handover = new Engine_CrossfadeHandover(1);
		float height = Draw(handover, WalkRecord, OpenShare, IdleHeight, 0f);
		float largestStep = 0f;
		int frames = (int)(Engine_CrossfadeHandover.HandoverSeconds / FrameSeconds) + 2;

		for (int frame = 0; frame < frames; ++frame)
		{
			float next = Draw(handover, WalkRecord, 1f, RunHeight, RunAngle, partner);
			largestStep = Mathf.Max(largestStep, Mathf.Abs(next - height));
			height = next;
		}

		AssertThat(largestStep).IsLess(LargestSmoothStep);
		AssertThat(height).IsEqualApprox(RunHeight, 1e-5f);
		AssertThat(handover.Pending).IsFalse();
	}

	[TestCase]
	public void AFadeThatRunsToItsEndIsDrawnAsStated()
	{
		Engine_CrossfadeHandover handover = new Engine_CrossfadeHandover(1);
		Draw(handover, WalkRecord, OpenShare, IdleHeight, 0f);
		float height = Draw(handover, WalkRecord, 1f, RunHeight, RunAngle);

		AssertThat(height).IsEqual(RunHeight);
	}

	[TestCase]
	public void ACutBetweenSettledRecordsStaysACut()
	{
		Engine_CrossfadeHandover handover = new Engine_CrossfadeHandover(1);
		Draw(handover, WalkRecord, 1f, IdleHeight, 0f);
		float height = Draw(handover, RunRecord, 1f, RunHeight, RunAngle);

		AssertThat(height).IsEqual(RunHeight);
	}

	private float Draw(Engine_CrossfadeHandover handover, uint top, float share, float height, float angle, uint partner = IdleRecord)
	{
		_rotation[0] = new Quaternion(Vector3.Right, angle);
		_rotationWeight[0] = 1f;
		_position[0] = new Vector3(0f, height, 0f);
		_positionWeight[0] = 1f;
		Quaternion[] restRotation = [Quaternion.Identity];
		Vector3[] restPosition = [Vector3.Zero];
		handover.Apply(
			top, partner, share, FrameSeconds, _rotation, _rotationWeight, _position, _positionWeight, restRotation, restPosition);

		return _position[0].Y / _positionWeight[0];
	}
}
