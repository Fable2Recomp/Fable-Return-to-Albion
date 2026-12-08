#pragma once

// The calling thread's id, stated once for the crash record, the guarded copy's per-thread slot
// and the hang watchdog. Unique per live thread; callable from a signal handler. Linux and
// Android: gettid. Apple: the 64-bit pthread thread id (Darwin's SYS_gettid is not a thread id).

#ifndef _WIN32
#if defined(__APPLE__)
#include <pthread.h>
#include <cstdint>
#else
#include <sys/syscall.h>
#include <unistd.h>
#endif

namespace refii_host_thread {
inline long CurrentTid() {
#if defined(__APPLE__)
    uint64_t tid = 0;
    ::pthread_threadid_np(nullptr, &tid);
    return static_cast<long>(tid);
#else
    return static_cast<long>(::syscall(SYS_gettid));
#endif
}
}  // namespace refii_host_thread
#endif
