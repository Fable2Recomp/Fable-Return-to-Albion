namespace Refii.Animations;

using System;
using Godot;

public sealed class Engine_CrossfadeHandover
{
	public const float HandoverSeconds = 0.2f;

	private const float NormalizedWeightFloor = 1e-5f;

	private readonly Quaternion[] _drawnRotation;
	private readonly Vector3[] _drawnPosition;
	private readonly Quaternion[] _rotationOffset;
	private readonly Vector3[] _positionOffset;
	private uint _openTop;
	private uint _openPartner;
	private float _remaining;

	public Engine_CrossfadeHandover(int bones)
	{
		_drawnRotation = new Quaternion[bones];
		_drawnPosition = new Vector3[bones];
		_rotationOffset = new Quaternion[bones];
		_positionOffset = new Vector3[bones];
	}

	public bool Settling => _remaining > 0f;

	public bool Pending => _openTop != 0u || Settling;

	public void Reset()
	{
		_openTop = 0u;
		_remaining = 0f;
	}

	public void Apply(
		uint top,
		uint partner,
		float topShare,
		float seconds,
		Quaternion[] rotation,
		float[] rotationWeight,
		Vector3[] position,
		float[] positionWeight,
		Quaternion[] restRotation,
		Vector3[] restPosition)
	{
		bool interrupted = _openTop != 0u && (top != _openTop || partner != _openPartner);

		if (interrupted)
			_remaining = HandoverSeconds;

		_remaining = Mathf.Max(_remaining - seconds, 0f);
		_openTop = 1f > topShare ? top : 0u;
		_openPartner = partner;

		if (!interrupted && !Pending)
			return;

		float left = Mathf.SmoothStep(0f, 1f, _remaining / HandoverSeconds);

		for (int bone = 0; bone < _drawnRotation.Length; ++bone)
		{
			Quaternion targetRotation = rotationWeight[bone] > 0f ? rotation[bone].Normalized() : restRotation[bone];
			Vector3 targetPosition = positionWeight[bone] > NormalizedWeightFloor
				? position[bone] / positionWeight[bone]
				: restPosition[bone];

			if (interrupted)
			{
				_rotationOffset[bone] = (_drawnRotation[bone] * targetRotation.Inverse()).Normalized();
				_positionOffset[bone] = _drawnPosition[bone] - targetPosition;
			}

			if (_remaining > 0f)
			{
				targetRotation = (Quaternion.Identity.Slerp(_rotationOffset[bone], left) * targetRotation).Normalized();
				targetPosition += _positionOffset[bone] * left;
				rotation[bone] = targetRotation;
				rotationWeight[bone] = 1f;
				position[bone] = targetPosition;
				positionWeight[bone] = 1f;
			}

			_drawnRotation[bone] = targetRotation;
			_drawnPosition[bone] = targetPosition;
		}
	}
}
