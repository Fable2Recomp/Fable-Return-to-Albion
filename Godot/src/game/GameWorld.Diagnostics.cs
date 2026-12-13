using Godot;
using Refii.Core;
using Refii.Host;

namespace Refii.Game;

public partial class GameWorld
{

	public override void _Ready()
	{
		HasActiveWorld = false;
		ReadyForWarmupAndSettle = false;
		System.Threading.Interlocked.Exchange(ref _activeWorldFrames, 0);
		System.Threading.Interlocked.Exchange(ref _settleFrames, 0);
		_camera = new Camera3D
		{
			Name = "GuestCamera",
			Near = 0.05f,
			Far = 20_000f,

			// The guest auto-exposes; a constant cannot follow a scene it was not measured on.
			Attributes = Refii.Lighting.Engine_LevelLighting.BuildCameraAttributes(),

			// The guest's tone curve, measured per frame. Godot's tonemapper is Linear
			// wherever this runs — see Engine_LevelLighting.ConfigureEnvironment.
			Compositor = Refii.Lighting.Engine_LevelLighting.BuildCompositor(),
		};

		AddChild(_camera);
		Refii.Lighting.Engine_DepthPrepassMarker.Attach(_camera);
		Refii.Level.Engine_ReflectionLayer.SyncMainCameraCullMask(_camera);

		// After the add, and explicitly. Godot renders a viewport through exactly one
		// current camera, and this is the window's — the front end renders into a viewport
		// of its own precisely so that it cannot take this one away, which it used to do
		// every time a widget changed state.
		_camera.MakeCurrent();

		// Local co-op on split screen: a view per player over this world (GameSplitView).
		_split = new GameSplitView { Name = "SplitView" };
		AddChild(_split);

		_preDrawDetailProvider = DescribePreDrawState;
		Refii.Core.Engine_FramePhases.PreDrawDetailProvider = _preDrawDetailProvider;
		Refii.Core.Engine_RdHealth.RegisterDeviceLostHandler(OnDeviceLost);
	}

	private string DescribePreDrawState()
	{
		Viewport? vp = GetViewport();
		WorldEnvironment? worldEnv = _region?.GetNodeOrNull<WorldEnvironment>(Refii.Level.Engine_SkyEnvironment.NodeName);
		bool ssao = worldEnv?.Environment?.SsaoEnabled ?? false;
		bool sdfgi = worldEnv?.Environment?.SdfgiEnabled ?? false;
		bool sunShadow = false;
		if (_region is not null)
		{
			foreach (Node child in _region.GetChildren())
			{
				if (child is DirectionalLight3D dir)
				{
					sunShadow = dir.ShadowEnabled;
					break;
				}
			}
		}
		int posAtlas = vp is not null && GodotObject.IsInstanceValid(vp) ? vp.PositionalShadowAtlasSize : -1;
		int reflBodies = _reflections is not null && GodotObject.IsInstanceValid(_reflections) ? _reflections.BodyCount : 0;
		Vector3 cam = _camera is not null && GodotObject.IsInstanceValid(_camera) ? _camera.GlobalPosition : Vector3.Zero;
		return $"driver={RenderingServer.GetCurrentRenderingDriverName()} coverHeld={CoverHeld} worldReady={ReadyForWarmupAndSettle} " +
			$"skip3d={_appliedSkip3dMask} sunShadow={sunShadow} ssao={ssao} sdfgi={sdfgi} posAtlas={posAtlas} " +
			$"depthMarker={Refii.Lighting.Engine_DepthPrepassMarker.EffectiveVisible} refl={reflBodies} " +
			$"placedLights={(Refii.Lighting.Engine_LightShadowBudget.LightsEnabled ? "on" : "off")} " +
			$"cam=({cam.X:0.0},{cam.Y:0.0},{cam.Z:0.0})";
	}

	/// <summary>One drawn frame of the camera trace: the drawn position beside the clock terms that placed it.</summary>
	private readonly record struct CameraTraceRow(
		ulong Usec, ulong Now, uint Tick, uint Stamp, uint Frame, int How, double Playhead,
		double Newest, double Alpha, double Margin);

	private readonly System.Collections.Generic.List<CameraTraceRow> _cameraTrace = new();

	/// <summary>Records the guest camera per frame, for the debug channel's stutter analysis.</summary>
	public void BeginCameraTrace(int frames)
	{
		_cameraTraceRemaining = frames;
		_cameraTrace.Clear();
		_cameraTracePositions.Clear();
	}

	/// <summary>
	/// The trace rows. `usec` is the sample's own instant, `now` the frame's draw instant every
	/// draw point used; `tick` is `dword_83319650` beside the sample, `stamp` the game tick read at
	/// frame start that stamped it, `frame` the guest's HF-pass counter; `how` is
	/// <see cref="CameraCarried"/>, <see cref="CameraObserved"/> or <see cref="CameraReset"/>;
	/// `playhead` the draw point, `newest` the camera line's newest stamp, `alpha` the shared
	/// pair's raw alpha (past 1 extrapolating, at 1.5 held), `margin` the latency taken off it.
	/// </summary>
	public System.Collections.Generic.List<System.Collections.Generic.Dictionary<string, object?>> CameraTraceReport()
	{
		var rows = new System.Collections.Generic.List<System.Collections.Generic.Dictionary<string, object?>>();
		for (int i = 0; i < _cameraTrace.Count; ++i)
		{
			CameraTraceRow r = _cameraTrace[i];
			Vector3 p = _cameraTracePositions[i];
			rows.Add(new System.Collections.Generic.Dictionary<string, object?>
			{
				["usec"] = r.Usec, ["now"] = r.Now, ["tick"] = r.Tick, ["stamp"] = r.Stamp,
				["frame"] = r.Frame, ["how"] = r.How, ["playhead"] = r.Playhead, ["newest"] = r.Newest,
				["alpha"] = r.Alpha, ["margin"] = r.Margin,
				["extrapolated"] = r.Alpha > 1.0, ["held"] = r.Alpha >= Refii.Core.Engine_PairPlayhead.Ceiling,
				["pos"] = new[] { p.X, p.Y, p.Z },
			});
		}

		return rows;
	}

	private void SampleCameraTrace(Vector3 position, int how, uint stamp)
	{
		if (_cameraTraceRemaining <= 0)
		{
			return;
		}

		--_cameraTraceRemaining;
		ulong now = Refii.Entities.Engine_DrawnFrame.NowUsec;
		Refii.Core.Engine_PairPlayhead pair = Refii.Entities.Engine_DrawnFrame.Playhead;
		_cameraTrace.Add(new CameraTraceRow(
			Godot.Time.GetTicksUsec(), now, HostBridge.SimTick, stamp, Refii.Core.Engine_GuestFrame.Frame, how,
			Refii.Entities.Engine_DrawnFrame.DrawTick, _cameraLine.NewestTick,
			pair.Ready ? pair.Alpha(now) : double.NaN, pair.MarginTicks));
		_cameraTracePositions.Add(position);
	}

	/// <summary>
	/// Reports the guest's live entities — the plan's phase 1, proved before anything is drawn
	/// from it.
	///
	/// Three numbers decide whether the feed is usable, and none of them needs a mesh:
	/// how many entities came back, how many were SKIPPED for an unrecognised placement vtable
	/// (the set of physics delegate classes could not be proven closed, so those are counted
	/// rather than guessed), and how many model hashes resolve through the prop index.
	///
	/// That last one settles an open question by measurement instead of argument. The guest
	/// stores a resource-name hash for ModelFile and our index keys on FNV-1 of the lowercased
	/// path; whether those are the same family was NOT established from the binary, so the
	/// honest test is to hash-match real entities and count the hits.
	/// </summary>
	private void TraceEntities()
	{
		if (!Refii.Core.Engine_Switches.Flag("trace_entities", false) ||
			!_loaded || ++_entityTicks % EntityReportFrames != 0 || _entityReports >= EntityReportLimit)
		{
			return;
		}

		System.Collections.Generic.List<HostBridge.GuestEntity> entities =
			GameEntities.Current?.SnapshotGuestEntities() ?? new System.Collections.Generic.List<HostBridge.GuestEntity>();
		if (entities.Count == 0)
		{
			return;
		}

		++_entityReports;

		// Three buckets, not two. "685 of 1049 resolved" reads as a 35% index miss and is
		// not one: an entity carrying NO model hash is a trigger or a marker and was never
		// going to draw. The miss rate that matters is against the entities that do name a
		// model, and conflating the two is the same wrong-denominator mistake that sent a
		// whole turn after a parser defect that did not exist.
		int withModel = 0;
		int resolved = 0;

		// WHAT THE MODELLESS ONES ACTUALLY ARE, rather than the assumption above.
		//
		// The comment says a modelless entity "is a trigger or a marker and was never going to
		// draw", and that has never been checked. It matters more than it reads: those entities
		// are the ENTIRE justification for building a second, static copy of the region from
		// the `.save`, which is what Engine_StaticTwins then spends the whole session hiding —
		// 1310 of 1674 copies in the measured region — and what leaves a ghost standing when
		// the guest destroys its live one. If they are markers, the static layer is carrying
		// nothing and can go. If they carry a graphic component we do not read, they are the
		// naked-hero bug again: geometry the guest states through a route we have not learned.
		//
		// Tallied by COMPONENT ID because that is what the guest states and what the class
		// registry names. Presence only — the pointer half is deliberately not followed.
		var modellessComponents = new System.Collections.Generic.Dictionary<byte, int>();
		int modellessSampled = 0;

		// Fable 3 only: the sampled modelless entities that are neither a light (component 8,
		// CECGraphicAppearanceLight, whose render part is never a mesh) nor a composite
		// character (component 20, CECGraphicAppearanceMorph), listed by address with their
		// whole component signature — the ones still to be explained.
		bool listRemainder = Engine_TitleGame.Active.TraceModellessRemainder;
		var modellessRemainder = new System.Text.StringBuilder();
		int modellessRemainderCount = 0;

		foreach (HostBridge.GuestEntity entity in entities)
		{
			if (entity.ModelHash == 0)
			{
				// Capped: this is one bridge call per entity and the answer saturates long
				// before the population does.
				if (modellessSampled < 512)
				{
					++modellessSampled;
					byte[] ids = HostBridge.GetEntityComponents(entity.Address);
					foreach (byte id in ids)
					{
						modellessComponents.TryGetValue(id, out int seen);
						modellessComponents[id] = seen + 1;
					}

					if (listRemainder && System.Array.IndexOf(ids, (byte)8) < 0 &&
						System.Array.IndexOf(ids, (byte)20) < 0)
					{
						++modellessRemainderCount;
						modellessRemainder.Append($"\n    0x{entity.Address:X8} components=[{string.Join(",", ids)}]");
					}
				}

				continue;
			}

			++withModel;
			if (Refii.Level.Engine_PropModelIndex.Resolve(
					entity.ModelHash, System.Array.Empty<string>()) is not null)
			{
				++resolved;
			}
		}

		GD.Print($"[guest-entities] live={entities.Count} " +
			$"withModel={withModel} (noModel={entities.Count - withModel}) " +
			$"resolved={resolved}/{withModel}");

		if (modellessSampled != 0)
		{
			var byCount = new System.Collections.Generic.List<System.Collections.Generic.KeyValuePair<byte, int>>(
				modellessComponents);
			byCount.Sort((a, b) => b.Value.CompareTo(a.Value));

			var top = new System.Collections.Generic.List<string>();
			for (int i = 0; i < byCount.Count && i < 16; i++)
			{
				// A component on EVERY sampled entity is structural and says nothing; one on a
				// subset is what separates the classes.
				top.Add($"{byCount[i].Key}x{byCount[i].Value}");
			}

			GD.Print($"[guest-entities] modelless sample {modellessSampled} entity(s), " +
				$"{modellessComponents.Count} distinct component id(s) — most common: " +
				string.Join(" ", top));
			if (listRemainder)
			{
				GD.Print($"[guest-modelless] {modellessRemainderCount} of {modellessSampled} sampled " +
					$"modelless entity(s) are neither a light (component 8) nor a composite " +
					$"(component 20):{modellessRemainder}");
			}
		}

		TracePoses(entities);

		// Concrete rows, because a count alone cannot say whether the transforms are sane —
		// an entity at the origin with an identity rotation is what a wrong offset looks like.
		//
		// UNRESOLVED ones by preference. The first few entities in list order were all
		// resolving already, so the rows confirmed what was working and said nothing about
		// the 364 that were not; these are the hashes to go and look up.
		int shown = 0;
		foreach (HostBridge.GuestEntity entity in entities)
		{
			if (shown >= 4 || entity.ModelHash == 0 ||
				Refii.Level.Engine_PropModelIndex.Resolve(
					entity.ModelHash, System.Array.Empty<string>()) is not null)
			{
				continue;
			}

			++shown;
			GD.Print($"    unresolved 0x{entity.Address:X8} pos={entity.Position} " +
				$"rot={entity.Rotation} model=0x{entity.ModelHash:X8} " +
				$"record=0x{entity.RecordHash:X8}");
		}
	}

	/// <summary>
	/// Reports which live entities are CHARACTERS, and whether their bones are readable.
	///
	/// A character is an entity carrying an animated mesh, and the pose the guest's animation
	/// system evaluated is left in that component. Proving the feed before drawing anything
	/// from it is the same discipline the placement read got: a rig posed from a wrong offset
	/// does not look like a bad offset, it looks like a broken character.
	///
	/// The space is reported because the guest states it. The bones are written LOCAL and
	/// converted to model space in place, so a pose caught mid-update is local — and only the
	/// guest can say which one we are holding.
	/// </summary>
	private void TracePoses(System.Collections.Generic.List<HostBridge.GuestEntity> entities)
	{
		int characters = 0;
		int modelSpace = 0;
		int localSpace = 0;
		int unposed = 0;
		int bones = 0;
		int scaled = 0;
		float scaleLow = float.PositiveInfinity;
		float scaleHigh = float.NegativeInfinity;
		string sample = string.Empty;
		string chainSample = string.Empty;

		// Characters the draw path cannot reach: a live skeleton and no model hash.
		int modelless = 0;
		int modellessWithMorph = 0;
		byte morphComponent = Engine_TitleGame.Active.MorphComponentId;
		string modellessSample = string.Empty;

		foreach (HostBridge.GuestEntity entity in entities)
		{
			if (HostBridge.GetEntityPose(entity.Address) is not { } pose)
			{
				continue;
			}

			++characters;
			bones += pose.BoneCount;

			// THREE buckets. "modelSpace=12 of 138" invited the reading that the other 126 were
			// local, and a local pose is usable — you compose it. A pose the animation system
			// has never written is not, and it was being composed anyway.
			switch (pose.Space)
			{
				case 2: ++modelSpace; break;
				case 1: ++localSpace; break;
				default: ++unposed; break;
			}

			// THE SCALE LANES, PROVEN RATHER THAN ASSUMED. The 48-byte element is read as
			// quaternion / translation / scale, and the third of those is the only field
			// nothing has ever printed — it went straight into the bone basis on the strength
			// of the layout alone. If these are the guest's scales they are 1 almost
			// everywhere; if the lanes are actually something else the extremes say so
			// immediately, and a wrong triple multiplied into every bone is another way to
			// tear a rig apart that looks nothing like a lane mix-up.
			for (int b = 0; b < pose.BoneCount; ++b)
			{
				Vector3 bone = pose.Scale(b);
				float low = Mathf.Min(bone.X, Mathf.Min(bone.Y, bone.Z));
				float high = Mathf.Max(bone.X, Mathf.Max(bone.Y, bone.Z));
				scaleLow = Mathf.Min(scaleLow, low);
				scaleHigh = Mathf.Max(scaleHigh, high);
				if (Mathf.Abs(bone.X - 1f) > 0.01f || Mathf.Abs(bone.Y - 1f) > 0.01f ||
					Mathf.Abs(bone.Z - 1f) > 0.01f)
				{
					++scaled;
				}
			}

			// The characters with no model hash, counted against the route that can still
			// draw them.
			//
			// An entity with a live skeleton and no model hash is one component 6 cannot
			// reach: `sub_8257E0C0` returns 0 for a zero hash with no fallback. Their geometry
			// is the part LIST on CECGraphicAppearanceMorph, component id 17 (Fable 3: 20, its
			// built list at +0x38/+0x3C), so whether they carry that id at all decides whether
			// anything can draw them — and that is a live-memory fact no amount of reading the
			// binary answers.
			//
			// Only the ids are read here; the parts themselves come from
			// RefiiHostGetEntityMorphParts, which knows the component's layout.
			if (entity.ModelHash == 0)
			{
				++modelless;

				byte[] ids = HostBridge.GetEntityComponents(entity.Address);
				bool hasMorph = System.Array.IndexOf(ids, morphComponent) >= 0;
				if (hasMorph)
				{
					++modellessWithMorph;
				}

				if (modelless <= 3)
				{
					modellessSample += $"\n    modelless character 0x{entity.Address:X8} " +
						$"bones={pose.BoneCount} components=[{string.Join(",", ids)}] " +
						$"morph{morphComponent}={(hasMorph ? "PRESENT" : "absent")}";
				}
			}

			// IS A "LOCAL" POSE ACTUALLY LOCAL? The one measurement that decides the explosion.
			//
			// Every rig that explodes does so by compounding down the chain, and each link adds
			// roughly the bone's REST offset rather than a bone-length delta — which is what
			// composing already-absolute transforms looks like. But that is an inference from
			// bounds, and the two possibilities need opposite fixes, so here is the direct test:
			// walk a parent chain and print each bone's stated translation.
			//
			// If they are LOCAL they are bone lengths and stay small and roughly constant with
			// depth. If they are already MODEL space they grow monotonically along the chain,
			// because each one is an absolute position further up the body. No arithmetic, no
			// theory — the numbers say which.
			if (chainSample.Length == 0 && pose.Space == 1 && pose.BoneCount > 24)
			{
				var chain = new System.Collections.Generic.List<int>();
				for (int b = pose.BoneCount - 1; b >= 0 && chain.Count < 6; b = pose.Parents[b])
				{
					chain.Add(b);
					if (pose.Parents[b] < 0 || pose.Parents[b] >= b)
					{
						break;
					}
				}

				chain.Reverse();
				var text = new System.Text.StringBuilder();
				foreach (int b in chain)
				{
					Vector3 t = pose.Translation(b);
					text.Append($"\n        bone[{b}] parent={pose.Parents[b]} " +
						$"t={t} |t|={t.Length():0.###}");
				}

				chainSample = $"\n    LOCAL-space chain on 0x{entity.Address:X8} " +
					"(|t| roughly constant with depth = genuinely local; growing = already " +
					$"model space and we are double-composing):{text}";
			}

			if (sample.Length == 0)
			{
				// Bone 0 and one mid-rig bone: a rig whose every bone sits at the origin is
				// what an array that was sized but never filled looks like, and it counts the
				// same as a good one until someone prints a position.
				int mid = pose.BoneCount / 2;
				sample = $"\n    0x{entity.Address:X8} bones={pose.BoneCount} " +
					$"space={pose.Space} root={pose.Translation(0)} " +
					$"bone{mid}={pose.Translation(mid)} rot{mid}={pose.Rotation(mid)} " +
					$"scale{mid}={pose.Scale(mid)} parent{mid}={pose.Parents[mid]}";
			}
		}

		// IS THE FACING EVEN COMING THROUGH? The measurement behind "everyone faces one way".
		//
		// A character's orientation reaches Godot through exactly one value — the quaternion in
		// the placement read — and several of the EC-2 layouts do not load one directly: the
		// hybrids delegate and fall back to IDENTITY when the chain yields nothing. If that is
		// what is happening, every affected character gets the same rotation forever, which is
		// precisely the symptom. Counted against NON-characters as the control: if props are
		// mostly oriented and characters are mostly identity, the fault is specific to the
		// class characters use and not to the read as a whole.
		int characterIdentity = 0;
		int characterOriented = 0;
		int otherIdentity = 0;
		int otherOriented = 0;

		foreach (HostBridge.GuestEntity entity in entities)
		{
			bool isCharacter = HostBridge.GetEntityPose(entity.Address) is not null;
			bool identity = Mathf.Abs(entity.Rotation.X) < 1e-5f &&
				Mathf.Abs(entity.Rotation.Y) < 1e-5f &&
				Mathf.Abs(entity.Rotation.Z) < 1e-5f;

			if (isCharacter)
			{
				if (identity) { ++characterIdentity; } else { ++characterOriented; }
			}
			else
			{
				if (identity) { ++otherIdentity; } else { ++otherOriented; }
			}
		}

		GD.Print($"[guest-facing] characters: {characterIdentity} IDENTITY rotation, " +
			$"{characterOriented} oriented | everything else: {otherIdentity} identity, " +
			$"{otherOriented} oriented — characters nearly all identity means the facing never " +
			"reaches us and no amount of bone work will turn them round");

		GD.Print($"[guest-poses] characters={characters} model={modelSpace} local={localSpace} " +
			$"NEVER-POSED={unposed} bones={bones} " +
			$"| scale lanes: {scaled} of {bones} bones are not unit, range " +
			$"{(bones == 0 ? 0f : scaleLow)}..{(bones == 0 ? 0f : scaleHigh)} " +
			$"| left in bind: " +
			$"noPose={Refii.Entities.Engine_EntitySkeleton.NoPose} " +
			$"countMismatch={Refii.Entities.Engine_EntitySkeleton.CountMismatch}" +
			$"{Refii.Entities.Engine_EntitySkeleton.LastMismatch} " +
			$"neverPosed={Refii.Entities.Engine_EntitySkeleton.NeverPosed}{sample}{chainSample}");

		// Reported separately from the pose counts above, because it says where a character
		// with no model hash gets its geometry: the morph component is the composite route
		// (drawn from its part records, by design), and only a modelless character WITHOUT it
		// is unreachable by either path.
		int unreachable = modelless - modellessWithMorph;
		GD.Print($"[guest-modelless] {modelless} of {characters} character(s) have a live " +
			$"skeleton and no model hash; {modellessWithMorph} carry component {morphComponent} " +
			$"(CECGraphicAppearanceMorph) and draw as composites, {unreachable} name no mesh " +
			$"by any route{modellessSample}");
	}

}
