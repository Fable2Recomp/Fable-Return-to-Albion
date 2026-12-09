using System;
using System.Collections.Generic;
using Godot;
using Refii.Host;

namespace Refii.Animations;

public sealed partial class Engine_ClipAnimator
{

	/// <summary>
	/// The rigs posed in one pass of the entity loop: each rig's fold is offered to the thread pool as
	/// soon as it is added, while <see cref="Finish"/> actively steals any unstarted rigs on the main
	/// thread so a busy/starved thread pool (e.g. background load workers waiting on GPU upload fences)
	/// can never stall the main thread. Each pose is the one <see cref="Apply"/> would have computed;
	/// only the thread differs. Main thread.
	/// </summary>
	public sealed class PoseBatch
	{
		private sealed class WorkerToken : System.Threading.IThreadPoolWorkItem
		{
			public readonly PoseBatch Batch;
			public int Queued;

			public WorkerToken(PoseBatch batch) => Batch = batch;

			public void Execute()
			{
				try
				{
					Batch.RunWorkerSlice();
				}
				finally
				{
					System.Threading.Volatile.Write(ref Queued, 0);
				}
			}
		}

		private readonly List<IPoseBatchItem> _rigs = new();
		private readonly object _gate = new();
		private readonly WorkerToken[] _workers;
		private int _nextIndex;
		private int _activeWorkers;
		private int _epoch;
		private bool _closed = true;

		/// <summary>Test hook: when false, workers are not dispatched so <see cref="Finish"/> exercises 100% main-thread work-stealing.</summary>
		internal bool DispatchToThreadPool { get; set; } = true;

		/// <summary>Rigs stolen and folded on the main thread during the most recent <see cref="Finish"/>.</summary>
		internal int LastStolenCount { get; private set; }

		public PoseBatch()
		{
			int maxWorkers = System.Math.Clamp(System.Environment.ProcessorCount - 1, 1, 8);
			_workers = new WorkerToken[maxWorkers];
			for (int i = 0; i < maxWorkers; i++)
			{
				_workers[i] = new WorkerToken(this);
			}
		}

		public void Add(Engine_ClipAnimator rig)
		{
			rig._batch = this;
			AddItem(rig);
		}

		internal void AddItem(IPoseBatchItem rig)
		{
			if (_rigs.Count == 0)
			{
				lock (_gate)
				{
					_epoch++;
					_nextIndex = 0;
					_activeWorkers = 0;
					_closed = false;
				}
			}

			rig.InBatch = true;
			rig.FoldError = null;
			lock (_gate)
			{
				_rigs.Add(rig);
			}

			if (rig.FoldOnMain || !DispatchToThreadPool)
			{
				return;
			}

			for (int i = 0; i < _workers.Length; i++)
			{
				WorkerToken token = _workers[i];
				if (System.Threading.Interlocked.CompareExchange(ref token.Queued, 1, 0) == 0)
				{
					System.Threading.ThreadPool.UnsafeQueueUserWorkItem(token, preferLocal: false);
					break;
				}
			}
		}

		private void RunWorkerSlice()
		{
			long allocFrom = System.GC.GetAllocatedBytesForCurrentThread();
			try
			{
				while (true)
				{
					IPoseBatchItem? rig = null;
					int claimedEpoch;
					lock (_gate)
					{
						if (_closed || _nextIndex >= _rigs.Count)
						{
							return;
						}

						int index = _nextIndex++;
						rig = _rigs[index];
						if (rig.FoldOnMain)
						{
							continue;
						}

						claimedEpoch = _epoch;
						_activeWorkers++;
					}

					try
					{
						rig.Fold();
					}
					catch (System.Exception error)
					{
						rig.FoldError = error;
					}
					finally
					{
						lock (_gate)
						{
							if (claimedEpoch == _epoch && --_activeWorkers == 0 && _closed)
							{
								System.Threading.Monitor.PulseAll(_gate);
							}
						}
					}
				}
			}
			finally
			{
				Refii.Core.Engine_GcFrames.Note(ref Refii.Core.Engine_GcFrames.PoseBatchBytes,
					System.GC.GetAllocatedBytesForCurrentThread() - allocFrom);
			}
		}

		public void Finish()
		{
			if (_rigs.Count == 0)
			{
				LastStolenCount = 0;
				return;
			}

			for (int i = 0; i < _rigs.Count; i++)
			{
				IPoseBatchItem mainRig = _rigs[i];
				if (mainRig.FoldOnMain)
				{
					mainRig.Fold();
				}
			}

			// Steal any remaining unclaimed folds directly on the main thread so ThreadPool queue delays
			// never block entity pose updates.
			int stolen = 0;
			while (true)
			{
				IPoseBatchItem? rig = null;
				lock (_gate)
				{
					if (_nextIndex >= _rigs.Count)
					{
						break;
					}

					rig = _rigs[_nextIndex++];
				}

				if (rig.FoldOnMain)
				{
					continue;
				}

				stolen++;
				try
				{
					rig.Fold();
				}
				catch (System.Exception error)
				{
					rig.FoldError = error;
				}
			}

			LastStolenCount = stolen;

			lock (_gate)
			{
				_closed = true;
				if (_activeWorkers > 0)
				{
					long waitFrom = System.Diagnostics.Stopwatch.GetTimestamp();
					while (_activeWorkers > 0)
					{
						System.Threading.Monitor.Wait(_gate);
					}
					Refii.Core.Engine_SpikeNotes.Since(Refii.Core.Engine_SpikeNotes.Kind.PoseWait, waitFrom);
				}
			}

			foreach (IPoseBatchItem rig in _rigs)
			{
				rig.InBatch = false;
				if (rig.FoldError is { } error)
				{
					rig.FoldError = null;
					if (!Refii.Core.Engine_AppRoot.IsTestHost)
					{
						GD.PushError($"[anim] fold failed for 0x{rig.Address:X8}: {error}");
					}
					continue;
				}

				rig.Write();
			}

			lock (_gate)
			{
				_rigs.Clear();
			}
		}
	}

	/// <summary>
	/// WHAT THE GUEST'S PUBLISHED POSE STATES BEYOND HOST CLIP TRACKS, read once per guest frame
	/// on the main thread:
	/// <para>THE NON-CLIP SCALE LANES, for bones without host clip scale tracks (such as Fable 3's
	/// <c>3e-5</c> collapsed helpers or Fable 2's <c>(0,0,0)</c> procedural collapses), paired with
	/// the morph record (<see cref="Refii.Entities.Engine_EntitySkeleton.TakeSparseStatedLanes"/>).
	/// Once host clips own a bone's scale, guest sparse scale capture is skipped for those bones so
	/// clip scale tracks evaluate 100% on the host without redundant morph reads.</para>
	/// <para>THE FACE, on a facial rig. The block is what the mesh is skinned with and what the eye
	/// models ride (<c>sub_82209480</c> reads the posed <c>Shadow_L_Eye</c> / <c>Shadow_R_Eye</c>), so a facial
	/// bone's local rotation is that block's: conj(parent) ⊗ bone, eased on the host clock between
	/// guest frames.</para>
	/// A torn or absent block keeps the last statement.
	/// </summary>
	public void ApplyBatchAnimState(
		uint entity,
		in HostBridge.AnimBatchHeader header,
		ReadOnlySpan<uint> leafWords,
		ReadOnlySpan<uint> postOpWords)
	{
		uint guestFrame = Refii.Core.Engine_GuestFrame.Frame;
		if (entity != _readEntity)
		{
			_transientEmptyTicks = 0;
			_transientEmptyGuestFrame = 0u;
			ResetClipScaleOwnership();
		}

		_readFlags = header.AnimFlags;
		if ((header.Status & HostBridge.AnimBatchHeader.StatusAnimUnchanged) == 0)
		{
			_readCount = HostBridge.DecodeAnimLeaves(leafWords, header.LeafCount, _read);
		}

		_readFrame = guestFrame;
		_readEntity = entity;
		_batchAnimPrimed = true;

		if (IsCharacterRig)
		{
			if ((header.Status & HostBridge.AnimBatchHeader.StatusPostOpsUnchanged) == 0)
			{
				if ((header.Status & HostBridge.AnimBatchHeader.StatusHasPostOpHeader) != 0)
				{
					_heldPostOps.Take(HostBridge.DecodePostOps(postOpWords, header.PostOpCount));
				}
				else
				{
					_heldPostOps.Take(null);
				}
			}

			_postOpsFrame = guestFrame;
			_postOpsEntity = entity;
		}
	}

	public void ApplyBatchPoseDelta(
		uint entity,
		in HostBridge.PoseDeltaHeader header,
		ReadOnlySpan<HostBridge.SparseScale> scales,
		ReadOnlySpan<HostBridge.FacialQuat> facialQuats,
		bool withinFacialDistance)
	{
		if ((header.Status & HostBridge.PoseDeltaHeader.StatusInvalidRig) != 0)
		{
			return;
		}

		if (_hasFacialRig)
		{
			int bones = _skeleton.GetBoneCount();
			if (_faceRotation.Length != bones)
			{
				_faceRotation = new Quaternion[bones];
				_faceTarget = new Quaternion[bones];
				_faceHas = new bool[bones];
				_faceStated = false;
			}
		}

		if (entity != _faceEntity)
		{
			_faceEntity = entity;
			_faceStated = false;
			if (_faceHas.Length > 0)
			{
				System.Array.Fill(_faceHas, false);
			}
		}

		if ((header.Status & HostBridge.PoseDeltaHeader.StatusUnchanged) == 0)
		{
			if (Rig is { } rig && !AllSparseScalesOwnedByClip(scales, _guestToModel, _boneEverClipScaled, _anyBoneEverClipScaled))
			{
				rig.TakeSparseStatedLanes(entity, scales);
			}
			if (_hasFacialRig)
			{
				if (!withinFacialDistance)
				{
					_faceStated = false;
				}
				else if (!facialQuats.IsEmpty)
				{
					bool first = !_faceStated;
					int bones = _faceTarget.Length;
					for (int i = 0; i < facialQuats.Length; ++i)
					{
						ref readonly HostBridge.FacialQuat fq = ref facialQuats[i];
						int gb = fq.GuestBone;
						int b = gb >= 0 && gb < _guestToModel.Length ? _guestToModel[gb] : -1;
						if (b < 0 || b >= bones || !_isFacialBone[b])
						{
							continue;
						}

						Godot.Quaternion local = Refii.Entities.Engine_EntitySkeleton.GuestRotation(
							new Godot.Quaternion(fq.Qx, fq.Qy, fq.Qz, fq.Qw));
						if (!local.IsFinite() || local.LengthSquared() < 1e-8f)
						{
							continue;
						}

						_faceTarget[b] = local;
						if (first || !_faceHas[b])
						{
							_faceRotation[b] = local;
						}
						_faceHas[b] = true;
					}

					_faceStated = true;
				}
			}
		}
		else if (_hasFacialRig && !withinFacialDistance)
		{
			_faceStated = false;
		}

		_faceFrame = Refii.Core.Engine_GuestFrame.Frame;
		_batchPoseDeltaPrimed = true;
	}

	/// <summary>
	/// Returns true when <paramref name="scales"/> is non-empty and every mapped model bone it
	/// touches is already owned by host clip scale tracks, allowing <see cref="ApplyBatchPoseDelta"/>
	/// to skip redundant guest <c>TakeSparseStatedLanes</c> / <c>GetBoneMorph</c> work.
	/// </summary>
	internal static bool AllSparseScalesOwnedByClip(
		ReadOnlySpan<HostBridge.SparseScale> scales,
		ReadOnlySpan<int> guestToModel,
		ReadOnlySpan<bool> boneEverClipScaled,
		bool anyBoneEverClipScaled)
	{
		if (scales.IsEmpty || !anyBoneEverClipScaled)
		{
			return false;
		}

		for (int i = 0; i < scales.Length; ++i)
		{
			int gb = scales[i].GuestBone;
			int b = (uint)gb < (uint)guestToModel.Length ? guestToModel[gb] : -1;
			if ((uint)b >= (uint)boneEverClipScaled.Length)
			{
				continue;
			}

			if (!boneEverClipScaled[b])
			{
				return false;
			}
		}

		return true;
	}

}
