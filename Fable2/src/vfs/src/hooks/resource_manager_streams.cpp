#include "vfs_hooks_private.h"
#include "core/guest_build.h"

REX_EXTERN(__imp__rex_lhResourceManager_OpenByHash);

// One stage of the Open -> OpenInternal -> FindAndCreateStream -> Submit chain, logged
// (see resource_manager_open.cpp); the guest's own body runs.
REX_EXTERN(rex_lhResourceManager_FindAndCreateStream) {
  REX_FUNC_PROLOGUE();
  const PPCContext entry_ctx = ctx;
  __imp__rex_lhResourceManager_FindAndCreateStream(ctx, base);
  static std::atomic<uint32_t> chain_logged{0};
  if (chain_logged.fetch_add(1, std::memory_order_relaxed) < 8u) {
    const uint32_t produced =
        entry_ctx.r3.u32 != 0 ? refii::vfs::LoadGuestU32(base, entry_ctx.r3.u32) : 0u;
    REXLOG_INFO("Refii FindAndCreateStream: file=0x{:08X} offset=0x{:08X} size=0x{:08X} "
                "a6=0x{:08X} mode={} -> manifest=0x{:08X} vtable=0x{:08X}",
                entry_ctx.r4.u32, entry_ctx.r5.u32, entry_ctx.r6.u32,
                entry_ctx.r8.u32, entry_ctx.r9.u32, produced,
                produced != 0 ? refii::vfs::LoadGuestU32(base, produced) : 0u);
  }
}

// THE RESOURCE HASH A GetCached IS FOR. Its two hash-keyed callers pass the guest's resource
// manager (`dword_8333597C`, disc `dword_833357D8`) an EMPTY name and keep the hash, their own r3:
//   lhResourceManager_Open   TU1 0x82C68E50 / disc 0x82C647D0  `stw r3,0xD0+var_54(r1)`, then
//                            `li r6,1` / `addi r5,r1,0xD0+var_70` / `lwz r9,0x10(r10)` / `bctrl`
//                            (TU1 0x82C68EAC, disc 0x82C6482C), its first call
//   lhResourceManager_OpenByHash  TU1 0x82C68D88 / disc 0x82C64708  `stw r3,0xB0+var_34(r1)`, the
//                            same call its first (TU1 0x82C68DD4, disc 0x82C64754)
// The manager's vtable (TU1 0x8200DE40) has GetCached at +0x10. Each entry states its hash for the
// GetCached it makes; GetCached takes it once. Open's empty name may also be answered from the hash.
// THE RAW FILE OPEN. CLegacyMemoryFile_vf1 (TU1 0x82C6F2A8 / disc 0x82C638C0) opens a plain stream
// through its provider: `lwz r10,0x10(r11)` / `bctrl` at TU1 0x82C6F530 / disc 0x82C63B48, r4 the
// provider object (`lwz r4,0(r31)`), r5 the file name (whatever it gets is wrapped in
// lhStream_CreateBuffered); RefiiRawFileOpenBegin runs at that bctrl and
// RefiiRawFileOpenEnd at the instruction after it (TU1 0x82C6F534 / disc 0x82C63B4C).
namespace {

enum class HashCaller : uint8_t { kNone, kOpen, kOpenByHash };

struct StatedHash {
  uint32_t hash = 0u;
  HashCaller caller = HashCaller::kNone;
};

thread_local StatedHash t_stated_hash;
thread_local bool t_raw_file_open = false;

StatedHash TakeStatedHash() {
  const StatedHash taken = t_stated_hash;
  t_stated_hash = StatedHash{};
  return taken;
}

}  // namespace

REX_EXTERN(rex_lhResourceManager_Open) {
  REX_FUNC_PROLOGUE();
  const StatedHash outer = t_stated_hash;
  t_stated_hash = StatedHash{ctx.r3.u32, HashCaller::kOpen};
  __imp__rex_lhResourceManager_Open(ctx, base);
  t_stated_hash = outer;
}

REX_EXTERN(rex_lhResourceManager_OpenByHash) {
  REX_FUNC_PROLOGUE();
  const StatedHash outer = t_stated_hash;
  t_stated_hash = StatedHash{ctx.r3.u32, HashCaller::kOpenByHash};
  __imp__rex_lhResourceManager_OpenByHash(ctx, base);
  t_stated_hash = outer;
}

void RefiiRawFileOpenBegin() { t_raw_file_open = true; }

void RefiiRawFileOpenEnd(PPCRegister& /*r3*/) { t_raw_file_open = false; }

REX_EXTERN(rex_lhResourceManager_GetCached) {
  REX_FUNC_PROLOGUE();

  const StatedHash stated = TakeStatedHash();
  const bool raw_file_open = t_raw_file_open;
  t_raw_file_open = false;
  const PPCContext original_ctx = ctx;
  const uint32_t out_guest = ctx.r3.u32;
  const uint32_t resource_manager_guest = ctx.r4.u32;
  const uint32_t name_guest = ctx.r5.u32;
  const uint32_t mode = ctx.r6.u32;
  const std::string name =
      refii::vfs::ReadBestEffortGuestString(base, name_guest, 4096);

  // Startup videos stay on the guest's own path: a `.bik` is owned by the guest's Bink player,
  // whose completion field (`player+233`, written by Bink decode) advances the movie index, and
  // until the index reaches the count `sub_822F4CE8` never returns a next state. Keyed on the
  // boot path's startup-movie predicate, not on a caller address.
  if (refii::vfs::IsStartupBikAssetName(name)) {
    __imp__rex_lhResourceManager_GetCached(ctx, base);
    return;
  }

  const uint32_t caller_resource_hash = stated.hash;

  std::string resolved_hash_name;
  if (name.empty() && stated.caller == HashCaller::kOpen && caller_resource_hash != 0) {
    std::string candidate = refii::vfs::HostAssetNameForHash(caller_resource_hash);
    if (!candidate.empty() && refii::vfs::HostAssetIsOverride(candidate)) {
      resolved_hash_name = std::move(candidate);
    }
  }
  const std::string& effective_name =
      !name.empty() ? name : resolved_hash_name;

  if (refii::vfs::IsStartupBikAssetName(effective_name)) {
    __imp__rex_lhResourceManager_GetCached(ctx, base);
    return;
  }

  const bool trace =
      refii::vfs::LooseAssetOverrideTracingEnabled() ||
      refii::vfs::ShouldLogVfsTraceOperation("ResourceManager_GetCached");
  const std::string_view direct_bypass_reason =
      refii::vfs::GetResourceManagerCachedDirectBypassReason(effective_name);
  refii::vfs::RefiiVfsOwnershipDecision ownership;
  refii::vfs::RecordRefiiGetCachedHandoffEvent(
      effective_name, original_ctx.lr, 0);

  if (trace) {
    REXLOG_INFO("ResourceManager GetCached enter caller_lr=0x{:08X} "
                "caller_ctr=0x{:08X} out=0x{:08X} manager=0x{:08X} "
                "name_obj=0x{:08X} name={} effective_name={} mode=0x{:08X} "
                "caller_resource_hash=0x{:08X}",
                original_ctx.lr,
                original_ctx.ctr.u32,
                out_guest,
                resource_manager_guest,
                name_guest,
                name,
                effective_name,
                mode,
                caller_resource_hash);
  }

  if (!effective_name.empty()) {
    refii::vfs::RefiiVfsOpenResult open_result;
    const bool bik_object_open_stream =
        raw_file_open && refii::vfs::IsStartupBikAssetName(effective_name);
    // A file the guest opens as a plain stream through its file object (the raw file open above)
    // that a mod overrides in
    // the mount is that stream, raw, whatever its extension: the particle bank the boot mounter
    // reads (`sub_822F3898` -> `sub_82C6F870(.., "...\\particle_bank.bnk", 1)`) carries the mods'
    // effects this way (Engine_FxModEffects.ComposeGuestBank).
    const bool overridden_raw_file =
        raw_file_open && refii::vfs::HostAssetIsOverride(refii::vfs::NormalizeLooseAssetKey(effective_name));
    const refii::vfs::RefiiVfsOpenShape shape =
        bik_object_open_stream || overridden_raw_file ? refii::vfs::RefiiVfsOpenShape::RawStream
        : refii::vfs::IsLuaScriptAssetKey(effective_name)
            ? refii::vfs::RefiiVfsOpenShape::NativeGenerated
        : !direct_bypass_reason.empty()
            ? refii::vfs::RefiiVfsOpenShape::NativeGenerated
            : refii::vfs::RefiiVfsOpenShape::RawStream;
    if (bik_object_open_stream &&
        refii::vfs::ShouldLogRepeatedVfsTraceOperation(
            "StartupBikGetCachedRawStreamShape", 8)) {
      REXLOG_INFO("Refii VFS startup BIK GetCached raw-stream shape "
                  "lr=0x{:08X} name={} reason=native_constructor_buffers_after_open",
                  original_ctx.lr,
                  effective_name);
    }
    refii::vfs::TryOpenRefiiVfsAsset(
        ctx,
        base,
        original_ctx,
        shape,
        refii::vfs::RefiiVfsOpenRequest{
            .api = "ResourceManager_GetCached",
            .request_name = effective_name,
            .resource_hash = caller_resource_hash,
            .out_guest = out_guest,
            .manager_guest = resource_manager_guest,
            .mode = mode,
            .caller_lr = static_cast<uint32_t>(original_ctx.lr),
            .allow_optional_null_miss = true,
        },
        &open_result);
    if (open_result.disposition ==
        refii::vfs::RefiiVfsOpenDisposition::Opened) {
      const uint32_t opened_stream_guest =
          refii::vfs::TryReadOutputPointer(base, out_guest);
      refii::vfs::RecordRefiiGetCachedHandoffEvent(
          effective_name, original_ctx.lr, opened_stream_guest);
      if (refii::vfs::IsTextureAssetCandidate(effective_name)) {
        refii::vfs::LogRefiiOwnedTextureStreamBuilt(
            base,
            "ResourceManager_GetCached",
            static_cast<uint32_t>(original_ctx.lr),
            caller_resource_hash,
            effective_name,
            open_result.resolution,
            open_result.candidate,
            open_result.source,
            out_guest,
            open_result.opened_guest,
            false);
      }
      return;
    }
    if (refii::vfs::IsHandledRefiiVfsOpenDisposition(
            open_result.disposition)) {
      refii::vfs::RecordRefiiGetCachedHandoffEvent(effective_name, original_ctx.lr, 0);
      return;
    }
    if (open_result.disposition ==
        refii::vfs::RefiiVfsOpenDisposition::NativeGenerated) {
      ownership = open_result.ownership;
    }
  }

  ctx = original_ctx;
  __imp__rex_lhResourceManager_GetCached(ctx, base);

  const bool repaired_native_shape =
      refii::vfs::TryRepairNativeShapedGetCachedOutput(
          ctx,
          base,
          original_ctx,
          out_guest,
          name,
          direct_bypass_reason,
          ownership);

  const uint32_t stream_guest =
      out_guest != 0 ? refii::vfs::TryReadOutputPointer(base, out_guest) : 0;
  refii::vfs::RecordRefiiGetCachedHandoffEvent(
      name, original_ctx.lr, stream_guest);

  if (refii::vfs::VfsTracingEnabled() && !direct_bypass_reason.empty()) {
    refii::vfs::MaybeLogStartupLuaGetCachedShapeVerdict(
        base,
        name,
        static_cast<uint32_t>(original_ctx.lr),
        stream_guest,
        repaired_native_shape,
        direct_bypass_reason);
  }
  if (refii::vfs::VfsVerboseIoTracingEnabled() &&
      (trace || (!direct_bypass_reason.empty() &&
                 refii::vfs::VfsTracingEnabled()))) {
    REXLOG_INFO("ResourceManager GetCached exit caller_lr=0x{:08X} "
                "result=0x{:08X} out=0x{:08X} out_stream=0x{:08X} "
                "bypass_reason={} native_shape_repaired={} stream_words={} {}",
                original_ctx.lr,
                ctx.r3.u32,
                out_guest,
                stream_guest,
                direct_bypass_reason.empty() ? "none" : direct_bypass_reason,
                repaired_native_shape,
                refii::vfs::FormatGuestWords(base, stream_guest, 12),
                refii::vfs::FormatGuestObjectVTable(
                    base, stream_guest, 12));
  }
  if (refii::vfs::VfsTracingEnabled() &&
      !name.empty() &&
      ownership.kind != refii::vfs::RefiiVfsOwnershipKind::RefiiOwned) {
    REXLOG_INFO("Refii VFS native fallback api=ResourceManager_GetCached "
                "lr=0x{:08X} name={} ownership={} reason={}",
                original_ctx.lr,
                name,
                refii::vfs::ToString(ownership.kind),
                ownership.reason);
  }
}
