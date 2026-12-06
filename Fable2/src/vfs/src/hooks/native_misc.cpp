#include "vfs_hooks_private.h"

REX_EXTERN(rex_lhIoRefCounted_Release) {
  REX_FUNC_PROLOGUE();

  // No native passthrough macro: it returns before the check that recognises Refii-owned
  // objects. The call to the original at the end is the passthrough for the guest's own.

  const uint32_t object_guest = ctx.r3.u32;
  if (refii::vfs::TryHandleRefiiReadRequestRelease(
          ctx, base, object_guest)) {
    return;
  }

  __imp__rex_lhIoRefCounted_Release(ctx, base);
  if (ctx.r3.u32 == 0) {
    refii::vfs::RetireRefiiReadRequestAfterNativeRelease(
        ctx, base, object_guest, "sub_822C72E8");
    refii::vfs::EraseSyntheticBankRecord(object_guest);
    refii::vfs::EraseSyntheticBankIteratorRecord(object_guest);
    refii::vfs::EraseRefiiHostStreamRecord(object_guest);
    refii::vfs::EraseLooseStreamRecord(object_guest);
  }
}

REX_EXTERN(rex_lhIoRefCounted_AddRef) {
  REX_FUNC_PROLOGUE();

  // No native passthrough macro: it returns before the check that recognises Refii-owned
  // objects. The call to the original at the end is the passthrough for the guest's own.

  if (refii::vfs::TryHandleRefiiReadRequestAddRef(
          ctx, base, ctx.r3.u32)) {
    return;
  }

  __imp__rex_lhIoRefCounted_AddRef(ctx, base);
}

REX_EXTERN(rex_lhVFS_Win32Request_GetStatus) {
  REX_FUNC_PROLOGUE();

  // No native passthrough macro: it returns before the check that recognises Refii-owned
  // objects. The call to the original at the end is the passthrough for the guest's own.

  if (refii::vfs::TryHandleRefiiReadRequestGetStatus(
          ctx, base, ctx.r3.u32, "ReadRequest_GetStatus")) {
    return;
  }

  __imp__rex_lhVFS_Win32Request_GetStatus(ctx, base);
}

REX_EXTERN(rex_lhVFS_Win32Device_ScalarDeletingDtor) {
  REX_FUNC_PROLOGUE();

  // No native passthrough macro: it returns before the check that recognises Refii-owned
  // objects. The call to the original at the end is the passthrough for the guest's own.

  if (refii::vfs::TryHandleRefiiResourceWrapperDtor(
          ctx, base, ctx.r3.u32, ctx.r4.u32)) {
    return;
  }

  __imp__rex_lhVFS_Win32Device_ScalarDeletingDtor(ctx, base);
}

REX_EXTERN(rex_lhVFS_BasicBufferedRequest_WaitForCompletion) {
  REX_FUNC_PROLOGUE();

  // No native passthrough macro: it returns before the check that recognises Refii-owned
  // objects. The call to the original at the end is the passthrough for the guest's own.

  if (refii::vfs::TryHandleRefiiResourceWrapperWait(
          ctx, base, ctx.r3.u32, "ResourceWrapper_Wait")) {
    return;
  }

  __imp__rex_lhVFS_BasicBufferedRequest_WaitForCompletion(ctx, base);
}

REX_EXTERN(rex_lhVFS_BasicBufferedRequest_GetResultBuffer) {
  REX_FUNC_PROLOGUE();

  // No native passthrough macro: it returns before the check that recognises Refii-owned
  // objects. The call to the original at the end is the passthrough for the guest's own.

  const PPCContext original_ctx = ctx;
  const uint32_t out_guest = original_ctx.r3.u32;
  const uint32_t wrapper_guest = original_ctx.r4.u32;

  if (refii::vfs::TryHandleRefiiResourceWrapperGetBytes(
          ctx, base, ctx.r3.u32, ctx.r4.u32)) {
    return;
  }

  const bool trace_native =
      refii::vfs::ShouldTraceNativeResourceWrapperApi(
          "GetBytes", original_ctx.lr);
  const std::string out_before =
      trace_native ? refii::vfs::FormatGuestWords(base, out_guest, 2)
                   : std::string{};
  const std::string wrapper_before =
      trace_native ? refii::vfs::FormatGuestWords(base, wrapper_guest, 12)
                   : std::string{};

  __imp__rex_lhVFS_BasicBufferedRequest_GetResultBuffer(ctx, base);

  if (trace_native) {
    REXLOG_INFO("Native resource wrapper ResourceWrapper_GetBytes "

                "lr=0x{:08X} ctr=0x{:08X} r3=0x{:08X} r4=0x{:08X} "
                "result=0x{:08X} wrapper=0x{:08X} out=0x{:08X} "
                "out_before={} out_after={} wrapper_before={} "
                "wrapper_after={}",
                original_ctx.lr,
                original_ctx.ctr.u32,
                original_ctx.r3.u32,
                original_ctx.r4.u32,
                ctx.r3.u32,
                wrapper_guest,
                out_guest,
                out_before,
                refii::vfs::FormatGuestWords(base, out_guest, 2),
                wrapper_before,
                refii::vfs::FormatGuestWords(base, wrapper_guest, 12));
  }
}

REX_EXTERN(rex_lhVFS_BasicBufferedRequest_GetStatus) {
  REX_FUNC_PROLOGUE();

  // No native passthrough macro: it returns before the check that recognises Refii-owned
  // objects. The call to the original at the end is the passthrough for the guest's own.

  const PPCContext original_ctx = ctx;
  const uint32_t wrapper_guest = original_ctx.r3.u32;

  if (refii::vfs::TryHandleRefiiResourceWrapperWait(
          ctx, base, ctx.r3.u32, "ResourceWrapper_Status")) {
    return;
  }

  const bool trace_native =
      refii::vfs::ShouldTraceNativeResourceWrapperApi(
          "Status", original_ctx.lr);
  const std::string wrapper_before =
      trace_native ? refii::vfs::FormatGuestWords(base, wrapper_guest, 12)
                   : std::string{};

  __imp__rex_lhVFS_BasicBufferedRequest_GetStatus(ctx, base);

  if (trace_native) {
    REXLOG_INFO("Native resource wrapper ResourceWrapper_Status "
                "lr=0x{:08X} ctr=0x{:08X} r3=0x{:08X} r4=0x{:08X} "
                "result=0x{:08X} wrapper=0x{:08X} wrapper_before={} "
                "wrapper_after={}",
                original_ctx.lr,
                original_ctx.ctr.u32,
                original_ctx.r3.u32,
                original_ctx.r4.u32,
                ctx.r3.u32,
                wrapper_guest,
                wrapper_before,
                refii::vfs::FormatGuestWords(base, wrapper_guest, 12));
  }
}

REX_EXTERN(rex_lhVFS_BasicBufferedRequest_GetDevice) { // Lumen: LHVFS::CBasicBufferedRequest::GetDevice(void)
  REX_FUNC_PROLOGUE();

  // No native passthrough macro: it returns before the check that recognises Refii-owned
  // objects. The call to the original at the end is the passthrough for the guest's own.

  if (refii::vfs::TryHandleRefiiResourceWrapperSlot36(
          ctx, base, ctx.r3.u32, ctx.r4.u32)) {
    return;
  }

  __imp__rex_lhVFS_BasicBufferedRequest_GetDevice(ctx, base);
}

REX_EXTERN(rex_lhResourceWrapper_GetSize) {
  REX_FUNC_PROLOGUE();

  // No native passthrough macro: it returns before the check that recognises Refii-owned
  // objects. The call to the original at the end is the passthrough for the guest's own.

  const PPCContext original_ctx = ctx;
  const uint32_t wrapper_guest = original_ctx.r3.u32;

  if (refii::vfs::TryHandleRefiiResourceWrapperGetSize(
          ctx, base, ctx.r3.u32)) {
    return;
  }

  const bool trace_native =
      refii::vfs::ShouldTraceNativeResourceWrapperApi(
          "GetSize", original_ctx.lr);
  const std::string wrapper_before =
      trace_native ? refii::vfs::FormatGuestWords(base, wrapper_guest, 12)
                   : std::string{};

  __imp__rex_lhResourceWrapper_GetSize(ctx, base);

  if (trace_native) {
    REXLOG_INFO("Native resource wrapper ResourceWrapper_GetSize "
                "lr=0x{:08X} ctr=0x{:08X} r3=0x{:08X} r4=0x{:08X} "
                "result={} wrapper=0x{:08X} wrapper_before={} "
                "wrapper_after={}",
                original_ctx.lr,
                original_ctx.ctr.u32,
                original_ctx.r3.u32,
                original_ctx.r4.u32,
                ctx.r3.u32,
                wrapper_guest,
                wrapper_before,
                refii::vfs::FormatGuestWords(base, wrapper_guest, 12));
  }
}

REX_EXTERN(rex_lhVFS_Win32Request_WaitForCompletion) {
  REX_FUNC_PROLOGUE();

  // No native passthrough macro: it returns before the check that recognises Refii-owned
  // objects. The call to the original at the end is the passthrough for the guest's own.

  if (refii::vfs::TryHandleRefiiReadRequestWait(
          ctx, base, ctx.r3.u32, "ReadRequest_Wait")) {
    return;
  }

  __imp__rex_lhVFS_Win32Request_WaitForCompletion(ctx, base);
}

REX_EXTERN(rex_lhVFS_Win32Request_GetBufferSpec) {
  REX_FUNC_PROLOGUE();

  // No native passthrough macro: it returns before the check that recognises Refii-owned
  // objects. The call to the original at the end is the passthrough for the guest's own.

  if (refii::vfs::TryHandleRefiiReadRequestGetBytes(
          ctx, base, ctx.r3.u32, ctx.r4.u32)) {
    return;
  }

  __imp__rex_lhVFS_Win32Request_GetBufferSpec(ctx, base);
}

REX_EXTERN(rex_lhVFS_Win32Request_GetSize) {
  REX_FUNC_PROLOGUE();

  // No native passthrough macro: it returns before the check that recognises Refii-owned
  // objects. The call to the original at the end is the passthrough for the guest's own.

  if (refii::vfs::TryHandleRefiiReadRequestGetOffset(ctx, ctx.r3.u32)) {
    return;
  }

  __imp__rex_lhVFS_Win32Request_GetSize(ctx, base);
}

REX_EXTERN(rex_lhVFS_Win32Request_ForwardToCompletionTarget) {
  REX_FUNC_PROLOGUE();

  // No native passthrough macro: it returns before the check that recognises Refii-owned
  // objects. The call to the original at the end is the passthrough for the guest's own.

  if (refii::vfs::TryHandleRefiiReadRequestReturnSuccess(
          ctx, base, ctx.r3.u32, "ReadRequest_Notify")) {
    return;
  }

  __imp__rex_lhVFS_Win32Request_ForwardToCompletionTarget(ctx, base);
}

REX_EXTERN(rex_lhVFS_Win32Request_SetCallbackAndSubmit) {
  REX_FUNC_PROLOGUE();

  // No native passthrough macro: it returns before the check that recognises Refii-owned
  // objects. The call to the original at the end is the passthrough for the guest's own.

  if (refii::vfs::TryHandleRefiiReadRequestReturnSuccess(
          ctx, base, ctx.r3.u32, "ReadRequest_SetCallback")) {
    return;
  }

  __imp__rex_lhVFS_Win32Request_SetCallbackAndSubmit(ctx, base);
}

REX_EXTERN(rex_lhRefPtr_Assign) {
  REX_FUNC_PROLOGUE();

  // No native passthrough macro: it returns before the check that recognises Refii-owned
  // objects. The call to the original at the end is the passthrough for the guest's own.

  if (refii::vfs::TryHandleRefiiReadRequestSmartPtrAssign(
          ctx, base, ctx.r3.u32, ctx.r4.u32)) {
    return;
  }

  __imp__rex_lhRefPtr_Assign(ctx, base);
}

REX_EXTERN(rex_lhVFS_PagedStream_LoadPageAt) {
  REX_FUNC_PROLOGUE();

  // No native passthrough macro: it returns before the check that recognises Refii-owned
  // objects. The call to the original at the end is the passthrough for the guest's own.

  if (refii::vfs::TryHandleRefiiStreamReaderRefill(
          ctx, base, ctx.r3.u32, ctx.r4.u32, ctx.r5.u64)) {

    return;
  }

  const PPCContext original_ctx = ctx;
  const uint32_t reader_guest = original_ctx.r3.u32;
  const uint32_t source_stream_guest =
      reader_guest == 0 ? 0 : refii::vfs::LoadGuestU32(base, reader_guest + 8);
  const bool interesting =
      refii::vfs::VfsVerboseIoTracingEnabled() &&
      (refii::vfs::IsRefiiHostDiskStream(base, source_stream_guest) ||
       refii::vfs::IsCompositeStreamWithRefiiHostSegment(base,
                                                             source_stream_guest)) &&
      refii::vfs::ShouldLogLooseStreamOperation(
          "StreamReaderRefillNative", reader_guest, 16);
  if (interesting) {
    REXLOG_INFO("VFS trace StreamReader refill enter lr=0x{:08X} "
                "reader={} source={} page=0x{:08X} target_offset=0x{:016X} "
                "reader_words={}",
                original_ctx.lr,
                refii::vfs::DescribeGuestObject(base, reader_guest, 12, 12),
                refii::vfs::DescribeGuestObject(
                    base, source_stream_guest, 12, 12),
                original_ctx.r4.u32,

                original_ctx.r5.u64,
                refii::vfs::FormatGuestWords(base, reader_guest, 16));
  }

  __imp__rex_lhVFS_PagedStream_LoadPageAt(ctx, base);

  if (interesting) {
    const uint32_t request_slot_guest =
        reader_guest == 0 ? 0 : reader_guest + 40 +
                                   (((refii::vfs::LoadGuestU32(
                                           base, reader_guest + 36) ^
                                      original_ctx.r4.u32)
                                     << 5) &
                                    0xFFFFFFE0) +

                                   16;
    const uint32_t request_guest =
        request_slot_guest == 0
            ? 0
            : refii::vfs::LoadGuestU32(base, request_slot_guest);
    REXLOG_INFO("VFS trace StreamReader refill exit lr=0x{:08X} result={} "
                "request_slot=0x{:08X} request=0x{:08X} slot_words={}",
                original_ctx.lr,
                ctx.r3.u32,
                request_slot_guest,
                request_guest,
                refii::vfs::FormatGuestWords(base, request_slot_guest, 4));
  }
}
