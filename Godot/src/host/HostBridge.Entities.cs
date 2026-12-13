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
	/// One overlay's per-bone weights, 0..255 by LIVE (guest) bone index, from the mask node
	/// the leaf names. Empty when the node is not a mask.
	/// </summary>
	/// <summary>One item an entity wears: its GDB record hash, and whether the wearer is female
	/// and whether the appearance component's open byte is set (the open-coat variants).</summary>
	public readonly record struct GuestWornItem(uint Hash, bool Female, bool Open);

	/// <summary>
	/// The items the entity wears, from its appearance-modifier component. Empty when the
	/// entity wears nothing or carries no such component.
	/// </summary>
	public static List<GuestWornItem> GetEntityWornItems(uint entity)
	{
		var result = new List<GuestWornItem>();
		if (entity == 0 || TryGetAbiVersion() is null || !IsGuestUp)
		{
			return result;
		}

		var words = new uint[128];
		uint count;
		try
		{
			count = RefiiHostGetEntityWornItems(entity, words, (uint)words.Length);
		}
		catch (EntryPointNotFoundException)
		{
			return result;
		}

		for (uint i = 0; i < count && 2 * i + 1 < words.Length; i++)
		{
			uint flags = words[2 * i + 1];
			result.Add(new GuestWornItem(words[2 * i], (flags & 1) != 0, (flags & 2) != 0));
		}

		return result;
	}

	/// <summary>
	/// An entity's stated draw distance D and fade factor, off its renderable (component 3): the
	/// definition's `MaxDrawDistance` times the guest's live class multiplier, and
	/// `DrawDistanceFadeRangeFactor`. The guest fades the instance out over the last factor of D
	/// and cuts its shadow hard at D. False when the entity carries no renderable.
	/// </summary>
	public static bool GetEntityClothDistance(uint entity, out float distance)
	{
		distance = 0f;
		if (entity == 0 || TryGetAbiVersion() is null || !IsGuestUp)
		{
			return false;
		}

		try
		{
			return RefiiHostGetEntityClothDistance(entity, out distance) != 0;
		}
		catch (EntryPointNotFoundException)
		{
			return false;
		}
	}

	/// <summary>
	/// The lighting zone an entity's geometry is drawn in (a building's own geometry: its
	/// definition hash; anything else: its renderable's zone). 1, outdoors, when the guest is not
	/// up or the native library predates the call.
	/// </summary>
	public static uint GetEntityLightZone(uint entity)
	{
		if (entity == 0 || _lightZoneMissing || TryGetAbiVersion() is null || !IsGuestUp)
		{
			return 1u;
		}

		try
		{
			return RefiiHostGetEntityLightZone(entity);
		}
		catch (EntryPointNotFoundException)
		{
			_lightZoneMissing = true;
			return 1u;
		}
	}

	/// <summary>
	/// The entity's OWN lighting zone (RefiiHostGetEntityOwnLightZone): its renderable's zone
	/// word with no static-mesh building override — what a light hosted on the entity lights
	/// from. Falls back to <see cref="GetEntityLightZone"/> on a native library that predates
	/// the call.
	/// </summary>
	public static uint GetEntityOwnLightZone(uint entity)
	{
		if (entity == 0 || TryGetAbiVersion() is null || !IsGuestUp)
		{
			return 1u;
		}

		if (_ownLightZoneMissing)
		{
			return GetEntityLightZone(entity);
		}

		try
		{
			return RefiiHostGetEntityOwnLightZone(entity);
		}
		catch (EntryPointNotFoundException)
		{
			_ownLightZoneMissing = true;
			return GetEntityLightZone(entity);
		}
	}

	private static bool _ownLightZoneMissing;

	/// <summary>One built part of a composite character: its model hash, its cluster sort
	/// layer, whether it is a body part, and the cluster names it covers.</summary>
	public readonly record struct GuestPartHides(uint Hash, int Layer, bool Body, string[] Covers);

	/// <summary>
	/// The guest's per-part cluster sets and sort layers for a composite entity (component
	/// 17's built vector). A part hides the union of the sets of every other part with a
	/// strictly greater layer. Empty for a single-model entity.
	/// </summary>
	private static byte[]? _partHidesText;

	public static List<GuestPartHides> GetEntityPartHides(uint entity) =>
		ParsePartHides(GetEntityPartHidesText(entity));

	/// <summary>
	/// Reads <paramref name="entity"/>'s part-hides text only if native generation moved past
	/// <paramref name="knownGeneration"/>; returns false without copying when unchanged.
	/// </summary>
	public static bool TryGetEntityPartHidesIfChanged(
		uint entity, uint knownGeneration, out uint generation, out ReadOnlySpan<byte> text)
	{
		generation = knownGeneration;
		text = ReadOnlySpan<byte>.Empty;
		if (entity == 0 || TryGetAbiVersion() is null || !IsGuestUp)
		{
			generation = 0;
			return false;
		}

		byte[] buf = _partHidesText ??= new byte[8192];
		buf[0] = 0;
		uint count = RefiiHostGetEntityPartHides(entity, knownGeneration, buf, (uint)buf.Length, out generation);
		if (count == StatedUnchangedSentinel)
		{
			return false;
		}

		if (count == 0)
		{
			return true;
		}

		int end = System.Array.IndexOf(buf, (byte)0);
		text = new ReadOnlySpan<byte>(buf, 0, end < 0 ? buf.Length : end);
		return true;
	}

	/// <summary>
	/// The guest's part-hides text for <paramref name="entity"/>, one line per part, in a buffer
	/// the next call overwrites; empty when there is none.
	/// </summary>
	private static ReadOnlySpan<byte> GetEntityPartHidesText(uint entity) =>
		TryGetEntityPartHidesIfChanged(entity, StatedUnchangedSentinel, out _, out ReadOnlySpan<byte> text)
			? text
			: ReadOnlySpan<byte>.Empty;

	/// <summary>Parses <see cref="GetEntityPartHidesText"/>'s lines.</summary>
	public static List<GuestPartHides> ParsePartHides(ReadOnlySpan<byte> text)
	{
		var result = new List<GuestPartHides>();
		if (text.IsEmpty)
		{
			return result;
		}

		string all = System.Text.Encoding.ASCII.GetString(text);
		foreach (string line in all.Split('\n', StringSplitOptions.RemoveEmptyEntries))
		{
			string[] fields = line.Split(' ');
			if (fields.Length < 3 ||
				!uint.TryParse(fields[0], System.Globalization.NumberStyles.HexNumber, null, out uint hash) ||
				!int.TryParse(fields[1], out int layer))
			{
				continue;
			}

			string[] covers = fields.Length >= 4 && fields[3].Length != 0
				? fields[3].Split(';', StringSplitOptions.RemoveEmptyEntries)
				: System.Array.Empty<string>();
			result.Add(new GuestPartHides(hash, layer, fields[2] == "1", covers));
		}

		return result;
	}

	/// <summary>One part's morph targets: the models the guest blends into it and their weights.</summary>
	public readonly record struct GuestPartMorph(uint BaseModel, (uint Model, float Weight)[] Targets);

	private static readonly uint[] _partMorphWords = new uint[24 * (2 + 16 * 2)];

	/// <summary>Run total of part submissions the hook has seen; 0 means it never ran.</summary>
	public static ulong PartMorphStatements { get; private set; }

	/// <summary>Of those, the submissions that listed at least one morph target.</summary>
	public static ulong PartMorphsMorphed { get; private set; }

	/// <summary>
	/// The entity's morphed parts as the guest stated them to <c>sub_82A48B90</c>; a part not
	/// listed draws as its own model. <paramref name="generation"/> moves when the statement did.
	/// </summary>
	public static GuestPartMorph[] GetEntityPartMorphs(uint entity, out uint generation,
		uint? knownGeneration = null, GuestPartMorph[]? knownParts = null)
	{
		generation = 0;
		if (entity == 0 || TryGetAbiVersion() is null || !IsGuestUp)
		{
			return System.Array.Empty<GuestPartMorph>();
		}

		uint[] words = _partMorphWords;
		uint written = RefiiHostGetEntityPartMorphs(
			entity, knownGeneration ?? StatedUnchangedSentinel, words, (uint)words.Length,
			out generation, out ulong statements);
		PartMorphStatements = statements & 0xFFFFFFFFUL;
		PartMorphsMorphed = statements >> 32;

		if (written == StatedUnchangedSentinel)
		{
			return knownParts ?? System.Array.Empty<GuestPartMorph>();
		}

		if (written == 0)
		{
			return System.Array.Empty<GuestPartMorph>();
		}

		var parts = new List<GuestPartMorph>();
		int at = 0;
		while (at + 2 <= written)
		{
			uint model = words[at];
			int count = (int)words[at + 1];
			at += 2;
			if (count <= 0 || at + count * 2 > written)
			{
				break;
			}

			var targets = new (uint, float)[count];
			for (int i = 0; i < count; i++)
			{
				float weight = BitConverter.Int32BitsToSingle((int)words[at + i * 2 + 1]);
				targets[i] = (words[at + i * 2], float.IsFinite(weight) ? weight : 0f);
			}

			at += count * 2;
			parts.Add(new GuestPartMorph(model, targets));
		}

		return parts.ToArray();
	}

	/// <summary>
	/// One layer of a texture composite. Mode: 0 opaque, 1 alpha, 2 additive, 3 blend-factor,
	/// 4 masked. Tint is the guest's bytes B, G, R, A in memory order. An overlay entry (a scar)
	/// carries its own specular and bump maps beside the diffuse in <see cref="Texture"/>.
	/// </summary>
	public readonly record struct GuestTextureLayer(
		uint Texture, int Mode, float Weight, bool HasTint, uint Tint, float Brightness, uint Bump = 0,
		uint Spec = 0);

	private const int TextureLayerWords = 7;

	internal static readonly uint[] _textureLayerWords = new uint[40 * (2 + 16 * TextureLayerWords)];

	/// <summary>Run total of composites the hook has seen stated; 0 means it never ran.</summary>
	public static ulong TextureLayerStatements { get; private set; }

	/// <summary>
	/// Every texture composite the guest states for the entity (<c>sub_825B38B0</c>).
	/// <paramref name="generation"/> moves when the statement did.
	/// </summary>
	public static GuestTextureComposite[] GetEntityTextureLayers(uint entity, out uint generation)
	{
		generation = 0;
		if (entity == 0 || TryGetAbiVersion() is null || !IsGuestUp)
		{
			return System.Array.Empty<GuestTextureComposite>();
		}

		bool haveHeld = _entityTextureLayers.TryGetValue(
			entity, out (uint Generation, uint Written, GuestTextureComposite[] Composites) held);
		uint knownGen = haveHeld ? held.Generation : StatedUnchangedSentinel;

		uint[] words = _textureLayerWords;
		uint written = RefiiHostGetEntityTextureLayers(
			entity, knownGen, words, (uint)words.Length, out generation, out ulong statements);
		TextureLayerStatements = statements;

		if (written == StatedUnchangedSentinel && haveHeld)
		{
			return held.Composites;
		}

		if (written == StatedUnchangedSentinel)
		{
			return System.Array.Empty<GuestTextureComposite>();
		}

		GuestTextureComposite[] decoded = DecodeTextureLayers(words, written);
		_entityTextureLayers[entity] = (generation, written, decoded);
		return decoded;
	}

	/// <summary>Evicts cached texture-layer composites for a retired guest entity.</summary>
	public static void ForgetEntityTextureLayers(uint entity) => _entityTextureLayers.Remove(entity);

	/// <summary>Clears all cached texture-layer composites across region teardown.</summary>
	public static void ClearEntityTextureLayers() => _entityTextureLayers.Clear();

	/// <summary>
	/// Row kind 3, Fable 3's dye (`sub_827771B0`: command +4 original, +8 "ColourMask" texture,
	/// +12..15 colour 1, +16 strength 1, +20..23 colour 2, +24 strength 2). The hook stages it as
	/// two rows {mask, 0, strength, tinted, colour, 0, 0}; the decoder folds them into the
	/// original's composite as masked layers (mode 4: coverage = the mask's alpha x strength) whose
	/// colour is the dye. The colour word is the component's four bytes B, G, R, A in memory order
	/// (`sub_82632420` stores r8/r7/r6 at +0/+1/+2 and 0xFF at +3, 0x82632518..2C; the engine's
	/// colour serialiser `sub_82D343E0` writes Blue +0, Green +1, Red +2) — the <see cref="GuestTextureLayer.Tint"/>
	/// order already.
	/// </summary>
	private const uint ColourMaskKind = 3u;

	private const int ColourMaskMode = 4;

	/// <summary>
	/// [original, count | kind &lt;&lt; 16, count x layer words] per texture, as the tables write
	/// them. Kinds: 0 composite, 1 overlay, 2 wildcard swap, 3 colour mask (folded, see
	/// <see cref="ColourMaskKind"/>).
	/// </summary>
	internal static GuestTextureComposite[] DecodeTextureLayers(uint[] words, uint written)
	{
		if (written == 0)
		{
			return System.Array.Empty<GuestTextureComposite>();
		}

		// Counted first, allocated once: a list grown and then copied was two arrays per decode.
		int total = 0;
		int colourMasks = 0;
		for (int at = 0; at + 2 <= written;)
		{
			int count = (int)(words[at + 1] & 0xFFFF);
			uint kind = words[at + 1] >> 16;
			at += 2;
			if (count <= 0 || at + count * TextureLayerWords > written)
			{
				break;
			}

			at += count * TextureLayerWords;
			if (kind == ColourMaskKind)
			{
				++colourMasks;
			}
			else
			{
				++total;
			}
		}

		if (total == 0 && colourMasks == 0)
		{
			return System.Array.Empty<GuestTextureComposite>();
		}

		var composites = new GuestTextureComposite[total];
		List<(uint Original, GuestTextureLayer[] Masks)>? masks =
			colourMasks == 0 ? null : new List<(uint, GuestTextureLayer[])>(colourMasks);
		int filled = 0;
		for (int at = 0; filled + (masks?.Count ?? 0) < total + colourMasks;)
		{
			uint original = words[at];
			int count = (int)(words[at + 1] & 0xFFFF);
			uint kind = words[at + 1] >> 16;
			at += 2;

			var layers = new GuestTextureLayer[count];
			for (int i = 0; i < count; i++)
			{
				int w = at + i * TextureLayerWords;
				layers[i] = kind == 1u
					? new GuestTextureLayer(
						words[w], (int)words[w + 1], BitConverter.Int32BitsToSingle((int)words[w + 2]),
						false, 0u, 0f, words[w + 6], words[w + 4])
					: new GuestTextureLayer(
						words[w],
						kind == ColourMaskKind ? ColourMaskMode : (int)words[w + 1],
						BitConverter.Int32BitsToSingle((int)words[w + 2]),
						words[w + 3] != 0,
						words[w + 4],
						BitConverter.Int32BitsToSingle((int)words[w + 5]),
						words[w + 6]);
			}

			at += count * TextureLayerWords;
			if (kind == ColourMaskKind)
			{
				masks!.Add((original, layers));
			}
			else
			{
				composites[filled++] = new GuestTextureComposite(original, layers, kind == 1u, kind == 2u);
			}
		}

		return masks is null ? composites : FoldColourMasks(composites, masks);
	}

	/// <summary>
	/// Each colour mask goes over the composite that replaces its original (the guest sorts both
	/// commands under that original, `sub_8277EC88`), else over the original itself as a plain base.
	/// </summary>
	private static GuestTextureComposite[] FoldColourMasks(
		GuestTextureComposite[] composites, List<(uint Original, GuestTextureLayer[] Masks)> masks)
	{
		var folded = new List<GuestTextureComposite>(composites);
		foreach ((uint original, GuestTextureLayer[] maskLayers) in masks)
		{
			int target = -1;
			for (int i = 0; i < folded.Count; i++)
			{
				if (folded[i].Original == original && !folded[i].Overlay && !folded[i].Wildcard)
				{
					target = i;
					break;
				}
			}

			GuestTextureLayer[] under = target >= 0
				? folded[target].Layers
				: new[] { new GuestTextureLayer(original, 0, 1f, false, 0, 0) };
			var layers = new GuestTextureLayer[under.Length + maskLayers.Length];
			under.CopyTo(layers, 0);
			maskLayers.CopyTo(layers, under.Length);

			if (target >= 0)
			{
				folded[target] = folded[target] with { Layers = layers };
			}
			else
			{
				folded.Add(new GuestTextureComposite(original, layers));
			}
		}

		return folded.ToArray();
	}

	/// <summary>
	/// One attachment the guest has STATED: <paramref name="Child"/> hangs on
	/// <paramref name="Parent"/>'s dummy <paramref name="Dummy"/>.
	/// </summary>
	/// <param name="Index">The ordinal among equally-named dummies on the parent model.</param>
	/// <param name="Ticket">The attachment's id; it changes when the child is re-attached.</param>
	public readonly record struct GuestAttachment(
		uint Child, uint Parent, int Index, uint Ticket, string Dummy);

	private static readonly ByteStrings AttachmentDummies = new(Encoding.ASCII);

	/// <summary>One live guest entity, in guest world space.</summary>
	/// <summary>
	/// One entity as the guest states it — including the PREVIOUS transform it interpolates from.
	/// </summary>
	/// <remarks>
	/// `PreviousPosition`/`PreviousRotation` are the guest's own latch: the first act of every
	/// game tick copies each renderable's transform to `obj+0xA0`/`+0xB0` (`sub_8222B2E0`), the
	/// tick then moves it, and the guest draws `prev*(1-alpha) + live*alpha` with a slerp for the
	/// rotation (`sub_822112D8`).
	///
	/// `Interpolate` is `obj+0xC9`, and it is an ENABLE: non-zero means blend, zero means take
	/// the live transform as-is. Set to 1 at construction and cleared only by the Havok
	/// rigid-body component's init, so it reads "interpolate unless physics owns this".
	/// </remarks>
	public readonly record struct GuestEntity(
		Vector3 Position, Quaternion Rotation, uint ModelHash,
		uint Address, ulong UniqueId, uint RecordHash, bool Changed = true,
		Vector3 PreviousPosition = default, Quaternion PreviousRotation = default,
		bool Interpolate = false, uint Highlight = 0x000000FFu,
		EntityAppearance Appearance = default)
	{
		/// <summary>
		/// Whether the guest is drawing a targeting outline on this entity right now.
		///
		/// The off state is a colour, not a flag: `sub_82429BB0` clears the highlight by writing
		/// `{0,0,0,255}` and leaves the flag word alone, so the 0x20 bit at component+144 stays
		/// set after the first colour. `sub_82572C18` submits the shader constant only when the
		/// bytes differ from `dword_8331B158` = 00 00 00 FF; that comparison defines on.
		/// </summary>
		public bool Highlighted => Highlight != 0x000000FFu;

		/// <summary>
		/// The stated outline colour. Taken, never re-derived from the category tables. The lanes
		/// are the guest's: `sub_82572C18` packs `(+98, +97, +96, +99) / 255` (0x82572d8c..
		/// 0x82572e58), so red is the THIRD stated byte and blue the first.
		/// </summary>
		public Color HighlightColour => Color.Color8(
			(byte)(Highlight >> 8), (byte)(Highlight >> 16), (byte)(Highlight >> 24), (byte)Highlight);
	}

	/// <summary>
	/// A renderable's look as the guest's appearance setters stated it — CECGraphicAppearance
	/// (component 3), whose setters all end in `sub_82573318`, hooked in entity_appearance.cpp.
	/// </summary>
	/// <remarks>
	/// Alpha (+112) is what gameplay fades: every creature death of DeathType 5, 6 and 7 ramps it
	/// 1 → 0 before the body is destroyed, anim "ALPHA" tracks drive it, a banshee and a shadow
	/// creature set it. CameraAlpha (+116) is the camera-occlusion fade alone. The guest draws
	/// their product, and draws nothing at all when it is not above 1e-4 or when Drawable (+197)
	/// is clear (`sub_822112D8`, 0x82211364) — except a PRINCIPAL, whom camera fade never hides.
	///
	/// The default is the constructor's (`sub_82571DF8`), so an entity the bridge said nothing
	/// about is fully drawn: `default` of this struct is NOT that, hence <see cref="Constructed"/>.
	/// </remarks>
	public readonly record struct EntityAppearance(
		float Alpha, float CameraAlpha, float Scale, Vector4 TintLanes, uint Flags)
	{
		public static readonly EntityAppearance Constructed = new(1f, 1f, 1f, Vector4.One, DrawableFlag);

		public const uint DrawableFlag = 1u;
		public const uint SaturationFlag = 2u;
		public const uint NoAlphaDepthFlag = 4u;
		public const uint DeadCreatureFlag = 8u;

		/// <summary>
		/// Stated by the Fable 2 bridge only (see Engine_CorpsePolicy.LeavesCorpse).
		/// </summary>
		public const uint GuestCorpseFlag = 16u;

		/// <summary>The liveness bits: what <see cref="VisualOnly"/> strips.</summary>
		private const uint LivenessFlags = DeadCreatureFlag | GuestCorpseFlag;

		/// <summary>SetAsDrawable (+197). Clear: the guest releases the proxies — no draw, no shadow.</summary>
		public bool Drawable => (Flags & DrawableFlag) != 0u;

		/// <summary>SetSaturationMask (+196).</summary>
		public bool SaturationMask => (Flags & SaturationFlag) != 0u;

		/// <summary>
		/// The definition's DisableAlphaDepthWrites (+192, vf8 `sub_825720A8`): the twin's alpha
		/// reference is 255 (`sub_82572C18`), so its alpha-tested draws keyed to that reference
		/// pass nothing (see Engine_EntityAppearance).
		/// </summary>
		public bool NoAlphaDepthWrites => (Flags & NoAlphaDepthFlag) != 0u;

		/// <summary>Entity carries a <c>CECCreature</c> component whose <c>alive</c> byte (<c>+0x18</c>) is 0.</summary>
		public bool IsDeadCreature => (Flags & DeadCreatureFlag) != 0u;

		/// <summary>See <see cref="GuestCorpseFlag"/>.</summary>
		public bool IsGuestCorpse => (Flags & GuestCorpseFlag) != 0u;

		/// <summary>Appearance stripped of the liveness bits so shader/tint caches ignore liveness flips.</summary>
		public EntityAppearance VisualOnly =>
			(Flags & LivenessFlags) == 0u ? this : this with { Flags = Flags & ~LivenessFlags };

		/// <summary>The opacity the guest blends by: `+116 * +112` (`sub_82572A58`).</summary>
		public float Opacity => Alpha * CameraAlpha;

		/// <summary>
		/// Whether the guest draws it at all (`sub_822112D8`): drawable, and the product above
		/// 1e-4 — or, for a principal, the gameplay alpha alone at or above it.
		/// </summary>
		public bool Drawn(bool principal) =>
			Drawable && (Opacity > 1e-4f || (principal && Alpha >= 1e-4f));

		/// <summary>
		/// Whether a drawn entity's colour-pass draws are built at all: the product above 0
		/// (`sub_82219AB8` 0x82219CB0 `fcmpu cr6, f31, f29` / `ble`, f29 = 0.0; disc 0x82219DE0).
		/// At 0 nothing of the pass is built — the body, the fur shells and their prelit
		/// textures. Only a principal is drawn with the product at 0.
		/// </summary>
		public bool Submitted => Opacity > 0f;

		/// <summary>
		/// <c>this == Constructed</c>, written out: the record's equality goes through a comparer per
		/// field, and every entity the walk does not skip asks this several times.
		/// </summary>
		public bool IsConstructed =>
			Alpha == 1f && CameraAlpha == 1f && Scale == 1f && (Flags & ~LivenessFlags) == DrawableFlag &&
			TintLanes.X == 1f && TintLanes.Y == 1f && TintLanes.Z == 1f && TintLanes.W == 1f;

		/// <summary>
		/// True when all per-node shader appearance uniforms (alpha, camera alpha, drawable/mask
		/// flags, tint) are at their default values, ignoring <see cref="Scale"/> (which MultiMesh
		/// batches carry natively in their per-instance transform without a standalone proxy swap).
		/// </summary>
		public bool HasDefaultShaderAppearance =>
			Alpha == 1f && CameraAlpha == 1f && (Flags & ~LivenessFlags) == DrawableFlag &&
			TintLanes.X == 1f && TintLanes.Y == 1f && TintLanes.Z == 1f && TintLanes.W == 1f;
	}

	public enum EntityDeltaKind : byte
	{
		None = 0,
		Spawn = 1,
		Update = 2,
		Despawn = 3,
		ResyncBegin = 4,
		ResyncDone = 5,
	}

	[Flags]
	public enum EntityChangeMask : byte
	{
		None = 0,
		Transform = 1 << 0,
		Model = 1 << 1,
		Appearance = 1 << 2,
		Highlight = 1 << 3,
		Zone = 1 << 4,
		StaticMeta = 1 << 5,
		Range = 1 << 6,
	}

	[Flags]
	public enum EntityStateFlags : byte
	{
		None = 0,
		Interpolate = 1 << 0,
		IsPrincipal = 1 << 1,
		IsMultiMesh = 1 << 2,
		HasInteriorMesh = 1 << 3,
		HasDrawRange = 1 << 4,
	}

	[Flags]
	public enum EntityFrameFlags : ushort
	{
		None = 0,
		Truncated = 1 << 0,
		Resync = 1 << 1,
		UnknownVtables = 1 << 2,
	}

	[StructLayout(LayoutKind.Sequential)]
	public struct EntityDelta
	{
		public byte Kind;
		public byte ChangeMask;
		public byte Flags;
		public byte AppearanceFlags;
		public uint EntityAddr;
		public ulong UniqueId;
		public uint RecordHash;
		public uint ModelHash;
		public uint HighlightRgba;
		public uint CasterFlags;
		public float PosX, PosY, PosZ;
		public float OriX, OriY, OriZ, OriW;
		public float PrevPosX, PrevPosY, PrevPosZ;
		public float PrevOriX, PrevOriY, PrevOriZ, PrevOriW;
		public float Alpha;
		public float CameraAlpha;
		public float Scale;
		public float TintX, TintY, TintZ, TintW;
		public float DrawDistance;
		public float DrawFadeFactor;
		public uint LightZone;
		public uint OwnLightZone;
		public uint Reserved0;
		public uint Reserved1;
		public uint Reserved2;

		public readonly Vector3 Position => new(PosX, PosY, PosZ);
		public readonly Quaternion Rotation => new(OriX, OriY, OriZ, OriW);
		public readonly Vector3 PreviousPosition => new(PrevPosX, PrevPosY, PrevPosZ);
		public readonly Quaternion PreviousRotation => new(PrevOriX, PrevOriY, PrevOriZ, PrevOriW);
		public readonly EntityAppearance Appearance => new(
			Alpha, CameraAlpha, Scale, new Vector4(TintX, TintY, TintZ, TintW), AppearanceFlags);
	}

	[StructLayout(LayoutKind.Sequential)]
	public struct EntityFrameHeader
	{
		public ulong SimTick;
		public uint GuestFrame;
		public uint HeroP1Addr;
		public uint HeroP2Addr;
		public uint HeroP1Zone;
		public uint HeroP2Zone;
		public uint DogP1Addr;
		public uint DogP2Addr;
		public ushort ActiveDynamicCount;
		public ushort Flags;
	}

	[StructLayout(LayoutKind.Sequential)]
	public struct AttachmentRecord
	{
		public uint ChildAddr;
		public uint ParentAddr;
		public int DummyIndex;
		public uint Ticket;
		public ulong Name0, Name1, Name2, Name3, Name4, Name5, Name6, Name7;
		public float M0, M1, M2, M3, M4, M5, M6, M7, M8, M9, M10, M11, M12, M13, M14, M15;

		public readonly string ReadDummyName()
		{
			ReadOnlySpan<ulong> qwords = MemoryMarshal.CreateReadOnlySpan(ref System.Runtime.CompilerServices.Unsafe.AsRef(in Name0), 8);
			ReadOnlySpan<byte> raw = MemoryMarshal.AsBytes(qwords);
			int len = raw.IndexOf((byte)0);
			if (len < 0) len = raw.Length;
			return len == 0 ? string.Empty : AttachmentDummies.Get(raw[..len]);
		}

		public readonly void CopyGripMatrix(float[] dest)
		{
			ReadOnlySpan<float> src = MemoryMarshal.CreateReadOnlySpan(ref System.Runtime.CompilerServices.Unsafe.AsRef(in M0), 16);
			src.CopyTo(dest);
		}
	}

	public static uint DrainEntityDeltas(out EntityFrameHeader header, EntityDelta[] outDeltas)
	{
		header = default;
		if (outDeltas.Length == 0 || TryGetAbiVersion() is null || !IsGuestUp)
		{
			return 0u;
		}
		return RefiiHostDrainEntityDeltas(out header, outDeltas, (uint)outDeltas.Length);
	}

	public static bool TryGetStatedAttachments(
		uint knownGeneration, out uint newGeneration, AttachmentRecord[] outRecords, out uint count)
	{
		newGeneration = knownGeneration;
		count = 0u;
		if (outRecords.Length == 0 || TryGetAbiVersion() is null || !IsGuestUp)
		{
			newGeneration = 0u;
			return false;
		}
		uint written = RefiiHostGetStatedAttachments(
			knownGeneration, out newGeneration, outRecords, (uint)outRecords.Length);
		if (written == StatedUnchangedSentinel)
		{
			return false;
		}
		count = written;
		return true;
	}

	/// <summary>Resets cached per-region entity walk state during region teardown.</summary>
	public static void ResetEntityWalkState()
	{
		_heroEntityFrame = -1L;
		_heroEntityCached = 0u;
	}

	/// <summary>
	/// The component ids one entity carries, in the order its own vector holds them. Whether an
	/// entity carries <c>CECGraphicAppearanceMorph</c> (id 17) — the parts list a character with
	/// a zero model hash is drawn from, see <see cref="GetEntityMorphParts"/> — is a live-memory
	/// question no decompile settles. The pointer half is dropped deliberately: existence is the
	/// question, and an address invites reading through an unverified layout.
	/// </summary>
	public static byte[] GetEntityComponents(uint entity)
	{
		if (TryGetAbiVersion() is null)
		{
			return System.Array.Empty<byte>();
		}

		_componentPairs ??= new uint[MaxComponents * 2];
		uint pairs = RefiiHostGetEntityComponents(entity, _componentPairs, MaxComponents);
		if (pairs == 0)
		{
			return System.Array.Empty<byte>();
		}

		var ids = new byte[pairs];
		for (int i = 0; i < pairs; ++i)
		{
			ids[i] = (byte)_componentPairs[i * 2];
		}

		return ids;
	}

	private static uint[]? _interiorParts;

	private static bool _interiorMissing;

	/// <summary>
	/// The INTERIOR records of a multi-mesh appearance (component 5): the model hashes the guest
	/// marks 0x2000 from the record's GDB `Interior`, which its rain and snow treat as roofs.
	/// Empty when none, or the bridge does not export it.
	/// </summary>
	public static uint[] GetEntityInteriorMeshes(uint entity)
	{
		if (_interiorMissing || TryGetAbiVersion() is null)
		{
			return System.Array.Empty<uint>();
		}
		_interiorParts ??= new uint[64];
		uint written;
		try
		{
			written = RefiiHostGetEntityInteriorMeshes(entity, _interiorParts, (uint)_interiorParts.Length);
		}
		catch (EntryPointNotFoundException)
		{
			_interiorMissing = true;
			return System.Array.Empty<uint>();
		}
		if (written == 0)
		{
			return System.Array.Empty<uint>();
		}
		var hashes = new uint[written];
		System.Array.Copy(_interiorParts, hashes, written);
		return hashes;
	}

	/// <summary>
	/// The meshes a multi-mesh appearance component (id 5) draws, or empty.
	/// </summary>
	/// <remarks>
	/// `GetEntities` reports ONE model hash, from the single-slot appearance components;
	/// component 5 keeps a vector of mesh records instead, so an entity using one reports no
	/// model there. Buildings are the case in point — `… interior` / `… exterior` are two
	/// records of one `MeshRecords` list. The hashes are lower-cased resource-name hashes,
	/// identical in kind to `ModelFile`.
	/// </remarks>
	public static uint[] GetEntityMeshParts(uint entity, out int totalParts)
	{
		totalParts = 0;
		if (TryGetAbiVersion() is null)
		{
			return System.Array.Empty<uint>();
		}

		_meshParts ??= new uint[MaxMorphParts];
		uint written = RefiiHostGetEntityMeshParts(
			entity, _meshParts, MaxMorphParts, out uint total);
		totalParts = (int)total;

		if (written == 0)
		{
			return System.Array.Empty<uint>();
		}

		var hashes = new uint[written];
		System.Array.Copy(_meshParts, hashes, written);
		return hashes;
	}

	/// <summary>
	/// The model hashes a composite character is assembled from, or empty for anything else.
	/// A character whose <c>CECGraphicAppearanceAnimatedMesh</c> states a model hash of zero is
	/// drawn from a LIST on <c>CECGraphicAppearanceMorph</c> (component 17) instead. Returns
	/// that component's BUILT list, the only one carrying WORN CLOTHING — garments are appended
	/// to it from CECAppearanceModifierManager (component 15) and never appear in the source
	/// list. <paramref name="builtParts"/> is that list's length and <paramref name="displacedMask"/>
	/// has bit <c>i</c> set when part <c>i</c> is marked as a displacement mesh.
	/// </summary>
	public static bool TryGetEntityMorphPartsIfChanged(
		uint entity, uint knownGeneration, out uint generation,
		out uint[] hashes, out int builtParts, out ulong displacedMask)
	{
		generation = knownGeneration;
		hashes = System.Array.Empty<uint>();
		builtParts = 0;
		displacedMask = 0ul;
		if (entity == 0 || TryGetAbiVersion() is null || !IsGuestUp)
		{
			generation = 0;
			return false;
		}

		_morphParts ??= new uint[MaxMorphParts];
		uint written = RefiiHostGetEntityMorphParts(
			entity, knownGeneration, _morphParts, MaxMorphParts, out uint built, out displacedMask, out generation);
		if (written == StatedUnchangedSentinel)
		{
			return false;
		}

		builtParts = (int)built;
		if (written == 0)
		{
			displacedMask = 0ul;
			return true;
		}

		hashes = new uint[written];
		System.Array.Copy(_morphParts, hashes, written);
		return true;
	}

	public static uint[] GetEntityMorphParts(uint entity, out int builtParts, out ulong displacedMask)
	{
		builtParts = 0;
		displacedMask = 0ul;
		if (TryGetEntityMorphPartsIfChanged(
			entity, StatedUnchangedSentinel, out _, out uint[] hashes, out builtParts, out displacedMask))
		{
			return hashes;
		}
		return System.Array.Empty<uint>();
	}

	public static uint[] GetEntityMorphParts(uint entity, out int builtParts) =>
		GetEntityMorphParts(entity, out builtParts, out _);

	/// <summary>
	/// Parts read per composite character. A layered appearance is a head, a torso, legs, eyes
	/// and accessories — 64 is far past anything the character creator can produce.
	/// </summary>
	private const uint MaxMorphParts = 64;

	private static uint[]? _morphParts;

	private static uint[]? _meshParts;

	/// <summary>
	/// One of a player's properties: the building's UID, its BuildingName tag, flags (bit 0 marital
	/// home, 1 rented out, 2 dungeon, 3 home, 4 tenants, 5 workers, 6 shared with the holder's
	/// partner), rent per drop, value, condition 0..1, a full repair's bill and what it was bought for
	/// — as the guest's own calls stated the owner's list (RefiiHostGetProperties).
	/// </summary>
	public readonly record struct Property(
		ulong Uid, string NameTag, uint Flags, int Income, int Value, float Condition, int RepairCost,
		int BoughtFor = 0)
	{
		public bool IsMarital => (Flags & 1u) != 0u;
		public bool HasWorkers => (Flags & 32u) != 0u;
		public bool IsHome => (Flags & 8u) != 0u;
		public bool IsRented => (Flags & 2u) != 0u;
		public bool HasTenants => (Flags & 16u) != 0u;
		public bool IsShared => (Flags & 64u) != 0u;

		/// <summary>The partner's own purchase, shared with this hero: its record is the partner's.</summary>
		public bool IsPartners => (Flags & 128u) != 0u;
	}

	/// <summary>A player's store value (the same on both co-op machines), or null when unset.</summary>
	public static float? GetPlayerValue(int player, string key)
	{
		if (TryGetAbiVersion() is null)
		{
			return null;
		}

		return TryNative<float?>(() => RefiiHostGetPlayerValue(player, key, out float value) != 0 ? value : null, null);
	}

	[System.ThreadStatic]
	private static byte[]? _playerTextScratch;

	/// <summary>A player's store TEXT (at most 256 bytes, kept exactly), or null when the key holds none.</summary>
	public static string? GetPlayerText(int player, string key)
	{
		if (TryGetAbiVersion() is null)
		{
			return null;
		}

		try
		{
			byte[] text = _playerTextScratch ??= new byte[260];
			int length = RefiiHostGetPlayerText(player, key, text, (uint)text.Length);
			return length < 0 ? null : Encoding.UTF8.GetString(text, 0, Math.Min(length, text.Length - 1));
		}
		catch (EntryPointNotFoundException)
		{
			return null;
		}
	}

	/// <summary>Writes a player's session TEXT (never saved; the same on both co-op machines).</summary>
	public static bool SetPlayerText(int player, string key, string text)
	{
		if (TryGetAbiVersion() is null)
		{
			return false;
		}

		try
		{
			return RefiiHostSetPlayerText(player, key, text) != 0;
		}
		catch (EntryPointNotFoundException)
		{
			return false;
		}
	}

	/// <summary>Writes a SAVED value into a player's store (kept with that player's save).</summary>
	public static bool SetPlayerValue(int player, string key, float value)
	{
		if (TryGetAbiVersion() is null)
		{
			return false;
		}

		return TryNative(() => RefiiHostSetPlayerValue(player, key, value) != 0, false);
	}

	/// <summary>The game's FNV-1 of a name: a GDB record's hash (refii_mod_fnv1).</summary>
	public static uint Fnv1(string name)
	{
		uint hash = 0x811C9DC5u;
		if (string.IsNullOrEmpty(name))
		{
			return hash;
		}

		int maxBytes = Encoding.UTF8.GetMaxByteCount(name.Length);
		byte[]? rented = null;
		Span<byte> buf = maxBytes <= 256
			? stackalloc byte[256]
			: (rented = System.Buffers.ArrayPool<byte>.Shared.Rent(maxBytes));
		try
		{
			int len = Encoding.UTF8.GetBytes(name.AsSpan(), buf);
			for (int i = 0; i < len; i++)
			{
				hash = unchecked(hash * 0x01000193u) ^ buf[i];
			}

			return hash;
		}
		finally
		{
			if (rented is not null)
			{
				System.Buffers.ArrayPool<byte>.Shared.Return(rented);
			}
		}
	}

	/// <summary>An entity's network id (the guest's 64-bit UID), or 0.</summary>
	public static ulong GetEntityUid(uint entity)
	{
		if (entity == 0u || TryGetAbiVersion() is null || !IsGuestUp)
		{
			return 0ul;
		}

		return TryNative(() => RefiiHostGetEntityUid(entity), 0ul);
	}

	/// <summary>
	/// The silver keys in the world a player has already taken (core/coop_collectables.cpp): entity
	/// address → mask (bit 0 player one, bit 1 player two). Filled into <paramref name="into"/>.
	/// </summary>
	public static void CollectedKeys(System.Collections.Generic.Dictionary<uint, uint> into)
	{
		into.Clear();
		if (TryGetAbiVersion() is null || !IsGuestUp)
		{
			return;
		}

		try
		{
			uint pairs = RefiiHostGetCollectedKeys(CollectedKeysBuffer, (uint)CollectedKeysBuffer.Length);
			for (uint i = 0; i < pairs; ++i)
			{
				into[CollectedKeysBuffer[i * 2]] = CollectedKeysBuffer[(i * 2) + 1];
			}
		}
		catch (DllNotFoundException)
		{
		}
		catch (EntryPointNotFoundException)
		{
		}
	}

	private static readonly uint[] CollectedKeysBuffer = new uint[512];

	/// <summary>
	/// The address of one component on an entity, by id, or 0 when the entity does not carry it
	/// — the pointer half of <see cref="GetEntityComponents"/>, for the reads that have a
	/// verified layout to apply to it.
	/// </summary>
	public static uint EntityComponentAddress(uint entity, uint id)
	{
		if (entity == 0 || TryGetAbiVersion() is null || !IsGuestUp)
		{
			return 0;
		}

		_componentPairs ??= new uint[MaxComponents * 2];
		uint pairs = RefiiHostGetEntityComponents(entity, _componentPairs, MaxComponents);
		for (int i = 0; i < pairs; ++i)
		{
			if (_componentPairs[i * 2] == id)
			{
				return _componentPairs[(i * 2) + 1];
			}
		}

		return 0;
	}

	/// <summary>
	/// The hero's text suffix as `sub_8230FC40` states it: component 12's word at +12, 2 for
	/// <c>_HM</c> and 1 for <c>_HF</c> (0x8230FDD8..0x8230FE14); empty without a hero or a value.
	/// </summary>
	public static string HeroTextSuffix()
	{
		uint record = EntityComponentAddress(HeroEntityAddress(), 12);
		if (record == 0 || !TryPeekWord(record + 12, out uint sex))
		{
			return string.Empty;
		}

		return sex switch
		{
			2 => "_HM",
			1 => "_HF",
			_ => string.Empty,
		};
	}

	[ThreadStatic]
	private static uint[]? _unlockIds, _unlockUsers;

	[ThreadStatic]
	private static ulong[]? _unlockSequences, _unlockBindings;

	/// <summary>The guest's achievement writes newer than <paramref name="afterSequence"/>, oldest first.</summary>
	public static AchievementUnlock[] GetAchievementUnlocks(ulong afterSequence, int max = 16)
	{
		if (TryGetAbiVersion() is null || max <= 0)
		{
			return System.Array.Empty<AchievementUnlock>();
		}

		// Polled on every guest frame and nearly always empty: the buffers are kept per thread.
		if (_unlockIds is null || _unlockIds.Length < max)
		{
			_unlockIds = new uint[max];
			_unlockUsers = new uint[max];
			_unlockSequences = new ulong[max];
			_unlockBindings = new ulong[max];
		}

		uint[] ids = _unlockIds;
		uint[] users = _unlockUsers!;
		ulong[] sequences = _unlockSequences!;
		ulong[] bindings = _unlockBindings!;
		uint count = RefiiHostGetAchievementUnlocks(afterSequence, ids, users, sequences, bindings, (uint)max);
		if (count == 0)
		{
			return System.Array.Empty<AchievementUnlock>();
		}

		var unlocks = new AchievementUnlock[System.Math.Min(count, (uint)max)];
		for (int i = 0; i < unlocks.Length; ++i)
		{
			unlocks[i] = new AchievementUnlock(users[i], ids[i], sequences[i], bindings[i]);
		}

		return unlocks;
	}

	/// <summary>The title's XDBF resource — sized with a null buffer first — or null before the module has launched.</summary>
	public static byte[]? GetTitleXdbf()
	{
		if (TryGetAbiVersion() is null)
		{
			return null;
		}

		uint size = RefiiHostGetTitleXdbf(null, 0);
		if (size == 0)
		{
			return null;
		}

		var bytes = new byte[size];
		uint written = RefiiHostGetTitleXdbf(bytes, size);
		return written == 0 ? null : bytes;
	}

	/// <summary>
	/// States every save's unlocked set for the guest's per-user achievement enumerator: one save per
	/// line, <c>save\tid:filetime,...</c> (<see cref="Refii.Achievements.Engine_AchievementCharacters.SaveTable"/>).
	/// </summary>
	public static void SetSaveAchievementUnlocks(string table)
	{
		if (TryGetAbiVersion() is null)
		{
			return;
		}

		RefiiHostSetSaveAchievementUnlocks(table);
	}

	private static readonly List<Engine_UiModel.AchievementBinding> EmptyAchievementBindings = new();

	/// <summary>
	/// The guest's adoption points' bindings newer than <paramref name="afterSerial"/>: <c>(serial, user,
	/// save)</c>, save empty for a hero no save holds yet.
	/// </summary>
	public static List<Engine_UiModel.AchievementBinding> GetAchievementBindings(ulong afterSerial)
	{
		if (TryGetAbiVersion() is null)
		{
			return EmptyAchievementBindings;
		}

		uint size = RefiiHostGetAchievementBindings(afterSerial, null, 0);
		if (size == 0)
		{
			return EmptyAchievementBindings;
		}

		var text = new byte[size + 1];
		if (RefiiHostGetAchievementBindings(afterSerial, text, (uint)text.Length) == 0)
		{
			return EmptyAchievementBindings;
		}

		var bindings = new List<Engine_UiModel.AchievementBinding>();

		foreach (string line in System.Text.Encoding.UTF8.GetString(text, 0, (int)size).Split('\n'))
		{
			string[] fields = line.Split('\t');
			if (fields.Length == 3 && ulong.TryParse(fields[0], out ulong serial) && uint.TryParse(fields[1], out uint user))
			{
				bindings.Add(new Engine_UiModel.AchievementBinding(serial, user, fields[2]));
			}
		}

		return bindings;
	}

	/// <summary>How many times the guest has called `XamShowAchievementsUI` this session.</summary>
	public static uint GetAchievementsUiRequests() =>
		TryGetAbiVersion() is null ? 0u : RefiiHostGetAchievementsUiRequests();

	/// <summary>
	/// The hero's vitals, read straight off its components — where a menu's contents come from.
	/// The `GUI` natives open screens but never populate them.
	/// </summary>
	/// <param name="MoralityBase">
	/// Base, never the number to display: the guest's accessor adds real-estate and worship
	/// bonuses plus an Evil/Holy term held on another component and a global config string.
	/// Same for <paramref name="PurityBase"/> and <paramref name="RenownBase"/>.
	/// </param>
	/// <param name="Strength">
	/// A BODY-MORPH percentage in [0,1] — how the hero LOOKS, not what they have spent. The
	/// experience arrays are the progression. Same for skill and will.
	/// </param>
	/// <param name="AbilityLevels">
	/// Raw levels for ability ids 1..14, indexed by id. Ids 2, 3 and 6 are BUFFED by the guest's
	/// accessor and clamped against a ceiling from the game defs, so those three are the raw
	/// slot rather than the displayed number.
	/// </param>
	public readonly record struct HeroVitals(
		uint Hero,
		int Gold,
		float Health, float BaseHealth, float MaxHealth,
		bool Invulnerable, bool CantDie,
		float MoralityBase, float PurityBase, int RenownBase,
		float MoralityMin, float MoralityMax, float PurityMin, float PurityMax,
		float Strength, float Skill, float Will,
		float[] ExperienceAvailable, float[] ExperienceEarned,
		int[] AbilityLevels)
	{
		/// <summary>True once a hero exists — false for every moment before a save is loaded.</summary>
		public bool Known => Hero != 0u;

		/// <summary>The pools, in the order the guest stores them.</summary>
		public enum Pool { General = 0, Strength = 1, Skill = 2, Will = 3 }

		/// <summary>Spent in a pool. The guest keeps no spent counter; this is the derivation.</summary>
		public float Spent(Pool pool) =>
			ExperienceEarned[(int)pool] - ExperienceAvailable[(int)pool];
	}

	/// <summary>
	/// The hero's DERIVED state — the guest accessors' own answers, which add GDB script
	/// constants, real-estate and worship terms and a renown modifier to the base values
	/// <see cref="HeroVitals"/> carries. The logbook's personality bands are tested at 0.375 and
	/// 0.625 of the normalised range, so the base names the wrong title near every threshold.
	/// Sampled by the pump on the guest's own thread, the only one allowed to call them.
	/// </summary>
	public readonly record struct HeroDerived(
		bool Known,
		float Morality, float MoralityMin, float MoralityMax,
		float Purity, float PurityMin, float PurityMax,
		int Renown,
		string TitleTag,
		float[] Attractiveness, float AttractivenessFraction,
		bool DogKnown, int DogCombat, int DogSearching, int DogState, string DogName,
		uint DogNameKey,
		uint[] DogTrickIds,
		int[] Stats, bool StatsKnown,
		float[] SpellDamage,
		uint DogDefinition = 0u,
		uint DogEntity = 0u)
	{
		/// <summary>Morality as a 0..1 position in its own range — what the bands are tested on.</summary>
		public float MoralityFraction => Span(Morality, MoralityMin, MoralityMax);

		/// <summary>Purity as a 0..1 position in its own range.</summary>
		public float PurityFraction => Span(Purity, PurityMin, PurityMax);

		/// <summary>
		/// Whether the dog has learned the trick with this GDB record id — a RECORD ID, not a
		/// name hash: the guest runs `FNV1(name)` through its hash-to-id table before storing.
		/// </summary>
		public bool DogKnowsTrick(uint recordId)
		{
			if (DogTrickIds is null || recordId == 0u)
			{
				return false;
			}

			foreach (uint id in DogTrickIds)
			{
				if (id == recordId)
				{
					return true;
				}
			}

			return false;
		}

		/// <summary>One logbook stat counter by id, or 0 when out of range.</summary>
		public int Stat(int id) =>
			Stats is not null && id >= 0 && id < Stats.Length ? Stats[id] : 0;

		/// <summary>
		/// A degenerate range answers 0.5, not a divide-by-zero.
		/// </summary>
		private static float Span(float value, float min, float max) =>
			max - min <= float.Epsilon ? 0.5f : (value - min) / (max - min);
	}

	/// <summary>Reads the hero's vitals. See <see cref="HeroVitals"/>.</summary>
	/// <summary>
	/// The player hero's entity address, or 0 — the handle every hero read resolves first.
	/// </summary>
	private static long _heroEntityFrame = -1L;

	private static uint _heroEntityCached;

	/// <summary>
	/// The player hero's entity address, or 0 — the handle every hero read resolves first.
	/// Cached per frame and uses the native null-buffer fast path to skip component reads.
	/// </summary>
	public static uint HeroEntityAddress()
	{
		if (TryGetAbiVersion() is null || !IsGuestUp)
		{
			_heroEntityFrame = -1L;
			_heroEntityCached = 0u;
			return 0;
		}

		long frame = CacheFrameKey();
		if (frame == _heroEntityFrame)
		{
			return _heroEntityCached;
		}

		try
		{
			uint hero = RefiiHostGetHeroVitals(null, 0u, null, 0u);
			_heroEntityFrame = frame;
			_heroEntityCached = hero;
			return hero;
		}
		catch (EntryPointNotFoundException)
		{
			return 0;
		}
	}

	[System.ThreadStatic]
	private static uint[]? _heroVitalWords;

	[System.ThreadStatic]
	private static float[]? _heroVitalValues;

	private static uint _cachedHeroVitalsGuestFrame;
	private static HeroVitals _cachedHeroVitals;

	/// <summary>
	/// Returns the hero's stated vitals, cached per <see cref="Engine_GuestFrame.Frame"/> so multiple
	/// HUD pieces (<c>Engine_HudModPieces</c>, <c>Engine_HudView</c>, <c>GameUi</c>) share a single
	/// native call and avoid duplicate per-frame array allocations.
	/// </summary>
	public static HeroVitals GetHeroVitals()
	{
		if (TryGetAbiVersion() is null || !IsGuestUp)
		{
			_cachedHeroVitalsGuestFrame = 0u;
			_cachedHeroVitals = default;
			return default;
		}

		uint guestFrame = Refii.Core.Engine_GuestFrame.Frame;
		if (guestFrame != 0u && guestFrame == _cachedHeroVitalsGuestFrame)
		{
			return _cachedHeroVitals;
		}

		// Per-thread scratch, not fresh: the HUD asks every frame, and the record built below
		// copies out of the buffers before returning. Matches `_poseTransforms`.
		uint[] words = _heroVitalWords ??= new uint[17];
		float[] values = _heroVitalValues ??= new float[20];
		uint hero;
		try
		{
			hero = RefiiHostGetHeroVitals(
				words, (uint)words.Length, values, (uint)values.Length);
		}
		catch (EntryPointNotFoundException)
		{
			return default;
		}

		if (hero == 0)
		{
			_cachedHeroVitalsGuestFrame = guestFrame;
			_cachedHeroVitals = default;
			return default;
		}

		var abilities = new int[15];
		for (int id = 1; id <= 14; ++id)
		{
			abilities[id] = (int)words[2 + id];
		}

		var available = new float[4];
		var earned = new float[4];
		for (int pool = 0; pool < 4; ++pool)
		{
			available[pool] = values[12 + pool];
			earned[pool] = values[16 + pool];
		}

		HeroVitals snapshot = new HeroVitals(
			hero, (int)words[0],
			values[0], values[1], values[2],
			(words[2] & 1u) != 0u, (words[2] & 2u) != 0u,
			values[3], values[4], (int)words[1],
			values[5], values[6], values[7], values[8],
			values[9], values[10], values[11],
			available, earned, abilities);
		_cachedHeroVitalsGuestFrame = guestFrame;
		_cachedHeroVitals = snapshot;
		return snapshot;
	}

	[DllImport(Library)]
	private static extern int RefiiHostGetPlayerValue(int player, [MarshalAs(UnmanagedType.LPUTF8Str)] string key, out float value);

	[DllImport(Library)]
	private static extern int RefiiHostGetPlayerText(int player, [MarshalAs(UnmanagedType.LPUTF8Str)] string key, [Out] byte[] text, uint capacity);

	[DllImport(Library)]
	private static extern ulong RefiiHostGetEntityUid(uint entity);

	[DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
	private static extern uint RefiiHostDrainEntityDeltas(
		out EntityFrameHeader outHeader, [Out] EntityDelta[] outDeltas, uint maxDeltas);

	[DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
	private static extern uint RefiiHostGetStatedAttachments(
		uint knownGeneration, out uint outGeneration, [Out] AttachmentRecord[] outRecords, uint maxRecords);

	[DllImport(Library)]
	private static extern uint RefiiHostGetEntityComponents(
		uint entity, uint[] outPairs, uint maxPairs);

	[DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
	private static extern uint RefiiHostGetEntityMorphParts(
		uint entity, uint knownGeneration, uint[] outHashes, uint maxHashes,
		out uint outBuilt, out ulong outDisplacedMask, out uint outGeneration);

	[DllImport(Library)]
	private static extern uint RefiiHostGetEntityMeshParts(
		uint entity, uint[] outHashes, uint maxHashes, out uint outTotal);

	[DllImport(Library)]
	private static extern int RefiiHostSetPlayerText(
		int player, [MarshalAs(UnmanagedType.LPUTF8Str)] string key,
		[MarshalAs(UnmanagedType.LPUTF8Str)] string text);

	[DllImport(Library)]
	private static extern int RefiiHostSetPlayerValue(
		int player, [MarshalAs(UnmanagedType.LPUTF8Str)] string key, float value);

	[DllImport(Library)]
	private static extern uint RefiiHostGetCollectedKeys(uint[] outPairs, uint capacity);

	[DllImport(Library)]
	private static extern uint RefiiHostGetHeroVitals(
		uint[]? outWords, uint wordCapacity, float[]? outValues, uint valueCapacity);

	[DllImport(Library)]
	private static extern uint RefiiHostGetAchievementUnlocks(
		ulong afterSequence, [Out] uint[] ids, [Out] uint[] users, [Out] ulong[] sequences,
		[Out] ulong[] bindings, uint maxUnlocks);

	[DllImport(Library)]
	private static extern uint RefiiHostGetAchievementBindings(ulong afterSerial, [Out] byte[]? text, uint capacity);

	[DllImport(Library)]
	private static extern void RefiiHostSetSaveAchievementUnlocks([MarshalAs(UnmanagedType.LPUTF8Str)] string table);

	[DllImport(Library)]
	private static extern uint RefiiHostGetTitleXdbf([Out] byte[]? bytes, uint capacity);

	[DllImport(Library)]
	private static extern uint RefiiHostGetAchievementsUiRequests();

	[DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
	private static extern uint RefiiHostGetEntityTextureLayers(
		uint entity, uint knownGeneration, [Out] uint[] outWords, uint wordCapacity,
		out uint generation, out ulong statements);

	[DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
	private static extern uint RefiiHostGetEntityPartMorphs(
		uint entity, uint knownGeneration, [Out] uint[] outWords, uint wordCapacity,
		out uint generation, out ulong statements);

	[DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
	private static extern uint RefiiHostGetEntityPartHides(
		uint entity, uint knownGeneration, [Out] byte[] outText, uint textCapacity, out uint outGeneration);

	[DllImport(Library)]
	private static extern int RefiiHostGetEntityClothDistance(uint entity, out float distance);

	[DllImport(Library)]
	private static extern uint RefiiHostGetEntityLightZone(uint entity);

	[DllImport(Library)]
	private static extern uint RefiiHostGetEntityOwnLightZone(uint entity);

	[DllImport(Library)]
	private static extern uint RefiiHostGetEntityInteriorMeshes(uint entity, [Out] uint[] outHashes, uint maxHashes);

	[DllImport(Library)]
	private static extern uint RefiiHostGetEntityWornItems(uint entity, [Out] uint[] outWords, uint wordCapacity);

	public static ulong GetEntityMorphState(uint entity, out float height)
	{
		height = 0f;
		if (entity == 0u || TryGetAbiVersion() is null || !IsGuestUp)
		{
			return 0ul;
		}
		ulong state = RefiiHostGetEntityMorphState(entity, out uint heightBits);
		height = BitConverter.Int32BitsToSingle((int)heightBits);
		return state;
	}

	[DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
	private static extern ulong RefiiHostGetEntityMorphState(uint entity, out uint outHeightBits);

	private static bool _lightZoneMissing;


	/// <summary>
	/// An original texture and the layers the guest composites in its place, base first; or,
	/// with <paramref name="Overlay"/>, the scars and mode-0 morphs it draws over the finished
	/// material whose diffuse is that texture; or, with <paramref name="Wildcard"/>, a swap of
	/// EVERY map of one kind on the entity (`sub_825B7100`: the shadow creature's Spire Rock) —
	/// Original 0 diffuse, 1 specular, 2 normal, one layer.
	/// </summary>
	public readonly record struct GuestTextureComposite(
		uint Original, GuestTextureLayer[] Layers, bool Overlay = false, bool Wildcard = false);

	private static readonly Dictionary<uint, (uint Generation, uint Written, GuestTextureComposite[] Composites)>
		_entityTextureLayers = new();


	[Flags]
	public enum AppearanceDirtyMask : uint
	{
		None = 0,
		MorphParts = 1u << 0,
		PartHides = 1u << 1,
		PartMorphs = 1u << 2,
		TextureLayers = 1u << 3,
		MorphState = 1u << 4,
		WornDyes = 1u << 5,
		All = MorphParts | PartHides | PartMorphs | TextureLayers | MorphState | WornDyes,
	}

	[StructLayout(LayoutKind.Sequential)]
	public struct AppearanceDirtyEvent
	{
		public uint EntityAddr;
		public uint DirtyMask;
	}

	public static uint DrainAppearanceDirty(AppearanceDirtyEvent[] outEvents)
	{
		if (outEvents.Length == 0 || TryGetAbiVersion() is null || !IsGuestUp)
		{
			return 0u;
		}
		return RefiiHostDrainAppearanceDirty(outEvents, (uint)outEvents.Length);
	}

	[DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
	private static extern uint RefiiHostDrainAppearanceDirty(
		[Out] AppearanceDirtyEvent[] outEvents, uint maxEvents);

}
