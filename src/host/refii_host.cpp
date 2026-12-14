// refii - ReXGlue Recompiled Project
//
// Shared host entry points for standalone and embedded launches.

#include "refii_host.h"
#include "refii_build_id.h"

#include "refii_app.h"

#include <algorithm>
#include <cstdio>
#include <cstdlib>
#include <atomic>
#include <chrono>
#include <cstdint>
#include <cstring>
#include <csignal>
#include <exception>
#include <functional>
#include <map>
#include <memory>
#include <mutex>
#include <string>
#include <system_error>
#include <thread>
#include <vector>

#include <rex/cvar.h>
#include <rex/logging.h>
#include <rex/ui/windowed_app.h>
#include <rex/ui/windowed_app_context_sdl.h>

#if defined(_WIN32)
#ifndef WIN32_LEAN_AND_MEAN
#define WIN32_LEAN_AND_MEAN
#endif
#ifndef NOMINMAX
#define NOMINMAX
#endif
#include <windows.h>
#include <objbase.h>
#include <processthreadsapi.h>
// Symbolizing the fault stack in WriteWindowsCrashRecord. refii_host is a static library
// inside refii_hostbridge.dll, which already links dbghelp for ReportEmbeddedFailure.
#include <dbghelp.h>
// Naming the guest side of a crash record: the payload's function table owns every host pc
// inside the recompiled module, the kernel's memory owns every host address inside the arena,
// and the faulting thread's PPC context carries the guest stack.
#include <rex/exception_handler.h>
#include <rex/system/mmio_handler.h>
#include <rex/system/thread_state.h>
#include <rex/system/xmemory.h>
#else
#include <cerrno>
#include <fcntl.h>
#include <pthread.h>
#include <unistd.h>
#ifdef __APPLE__
#include <mach-o/dyld.h>
#endif
#endif

namespace {

int RunHostMainLoop(rex::ui::SDLWindowedAppContext& appContext) {
    return appContext.RunMainMessageLoop();
}

#if !defined(_WIN32)
std::atomic_bool g_posix_external_shutdown_requested{false};
std::once_flag g_posix_terminate_handler_once;
std::terminate_handler g_previous_posix_terminate_handler = nullptr;

void PosixExternalShutdownTerminateHandler() {
    if (g_posix_external_shutdown_requested.load(std::memory_order_acquire)) {
        try {
            std::exception_ptr exception = std::current_exception();
            if (exception) {
                std::rethrow_exception(exception);
            }
        } catch (const std::system_error& e) {
            std::fprintf(stderr, "External shutdown hit system error after termination request: %s\n", e.what());
            std::fflush(nullptr);
            std::_Exit(EXIT_SUCCESS);
        } catch (const std::exception& e) {
            std::fprintf(stderr, "External shutdown hit exception after termination request: %s\n", e.what());
            std::fflush(nullptr);
            std::_Exit(EXIT_SUCCESS);
        } catch (...) {
            std::fputs("External shutdown hit unknown exception after termination request\n", stderr);
            std::fflush(nullptr);
            std::_Exit(EXIT_SUCCESS);
        }

        std::fputs("External shutdown requested terminate without an active exception\n", stderr);
        std::fflush(nullptr);
        std::_Exit(EXIT_SUCCESS);
    }

    if (g_previous_posix_terminate_handler != nullptr) {
        g_previous_posix_terminate_handler();
    }
    std::abort();
}

void InstallPosixExternalShutdownTerminateHandler() {
    std::call_once(g_posix_terminate_handler_once, [] {
        g_previous_posix_terminate_handler =
            std::set_terminate(PosixExternalShutdownTerminateHandler);
    });
}

void ReinstatePosixExternalShutdownTerminateHandler() {
    InstallPosixExternalShutdownTerminateHandler();
    std::set_terminate(PosixExternalShutdownTerminateHandler);
}

void MarkPosixExternalShutdownInProgress() {
    g_posix_external_shutdown_requested.store(true, std::memory_order_release);
    ReinstatePosixExternalShutdownTerminateHandler();
}
#endif

std::vector<char*> BuildArgvPointers(std::vector<std::string>& ownedArguments) {
    std::vector<char*> argvPointers;
    argvPointers.reserve(ownedArguments.size());
    for (std::string& argument : ownedArguments) {
        argvPointers.push_back(argument.data());
    }
    return argvPointers;
}

void ApplyPositionalArguments(
    rex::ui::WindowedApp& app,
    const std::vector<std::string>& remainingArguments) {
    const auto& optionNames = app.GetPositionalOptions();
    std::map<std::string, std::string> parsedArguments;
    const std::size_t count = std::min(remainingArguments.size(), optionNames.size());
    for (std::size_t i = 0; i < count; ++i) {
        parsedArguments[optionNames[i]] = remainingArguments[i];
    }
    app.SetParsedArguments(std::move(parsedArguments));
}

std::function<void()> MakeShutdownCallback(rex::ui::WindowedApp& app) {
    return [&app]() {
        app.RequestExternalShutdown();
    };
}

#if !defined(_WIN32)
class PosixTerminationSignalBridge {
public:
    PosixTerminationSignalBridge() {
        int pipeFds[2] = {-1, -1};
        if (pipe(pipeFds) != 0) {
            return;
        }
        readFd_ = pipeFds[0];
        writeFd_ = pipeFds[1];
        fcntl(readFd_, F_SETFD, FD_CLOEXEC);
        fcntl(writeFd_, F_SETFD, FD_CLOEXEC);
        fcntl(writeFd_, F_SETFL, fcntl(writeFd_, F_GETFL, 0) | O_NONBLOCK);

        InstallHandlers();
    }

    ~PosixTerminationSignalBridge() {
        Stop();
        if (handlersCaptured_) {
            sigaction(SIGINT, &previousSigintAction_, nullptr);
            sigaction(SIGTERM, &previousSigtermAction_, nullptr);
            signalWriteFd_.store(-1, std::memory_order_release);
        }
        if (readFd_ != -1) {
            close(readFd_);
        }
        if (writeFd_ != -1) {
            close(writeFd_);
        }
    }

    PosixTerminationSignalBridge(const PosixTerminationSignalBridge&) = delete;
    PosixTerminationSignalBridge& operator=(const PosixTerminationSignalBridge&) = delete;

    void RefreshHandlers() {
        InstallHandlers();
    }

    void Start(
        rex::ui::WindowedAppContext& appContext,
        std::function<void()> shutdownCallback) {
        if (!installed_ || waiter_.joinable()) {
            return;
        }
        appContext_.store(&appContext, std::memory_order_release);
        shutdownCallback_ = std::move(shutdownCallback);
        waiter_ = std::thread([this]() {
            while (!stop_.load(std::memory_order_acquire)) {
                unsigned char signalByte = 0;
                const ssize_t readResult = read(readFd_, &signalByte, sizeof(signalByte));
                if (readResult < 0 && errno == EINTR) {
                    continue;
                }
                if (stop_.load(std::memory_order_acquire)) {
                    break;
                }
                if (readResult <= 0) {
                    continue;
                }
                std::fputs("Received termination signal; requesting graceful shutdown\n", stderr);
                MarkPosixExternalShutdownInProgress();
                if (appContext_.load(std::memory_order_acquire)) {
                    try {
                        shutdownCallback_();
                    } catch (const std::system_error& e) {
                        std::fprintf(stderr, "External shutdown callback hit system error: %s\n", e.what());
                    } catch (const std::exception& e) {
                        std::fprintf(stderr, "External shutdown callback hit exception: %s\n", e.what());
                    } catch (...) {
                        std::fputs("External shutdown callback hit unknown exception\n", stderr);
                    }
                    std::fflush(nullptr);
                }
                std::fputs("External shutdown request handled; exiting process\n", stderr);
                std::fflush(nullptr);
                std::_Exit(EXIT_SUCCESS);
            }
        });
    }

    void Stop() {
        stop_.store(true, std::memory_order_release);
        appContext_.store(nullptr, std::memory_order_release);
        if (waiter_.joinable()) {
            WakeSignalThread();
            waiter_.join();
        }
    }

private:
    void InstallHandlers() {
        if (writeFd_ == -1) {
            return;
        }
        struct sigaction action {};
        action.sa_handler = &SignalHandler;
        sigemptyset(&action.sa_mask);
        action.sa_flags = SA_RESTART;
        if (!handlersCaptured_) {
            sigaction(SIGINT, nullptr, &previousSigintAction_);
            sigaction(SIGTERM, nullptr, &previousSigtermAction_);
            handlersCaptured_ = true;
        }
        const bool sigintInstalled = sigaction(SIGINT, &action, nullptr) == 0;
        const bool sigtermInstalled = sigaction(SIGTERM, &action, nullptr) == 0;
        installed_ = sigintInstalled || sigtermInstalled;
        if (installed_) {
            signalWriteFd_.store(writeFd_, std::memory_order_release);
        }
    }

    static void SignalHandler(int) {
        const int fd = signalWriteFd_.load(std::memory_order_acquire);
        if (fd == -1) {
            return;
        }
        const unsigned char signalByte = 1;
        const ssize_t ignored = write(fd, &signalByte, sizeof(signalByte));
        (void)ignored;
    }

    void WakeSignalThread() const {
        if (writeFd_ == -1) {
            return;
        }
        const unsigned char signalByte = 0;
        const ssize_t ignored = write(writeFd_, &signalByte, sizeof(signalByte));
        (void)ignored;
    }

    std::atomic<rex::ui::WindowedAppContext*> appContext_{nullptr};
    struct sigaction previousSigintAction_ {};
    struct sigaction previousSigtermAction_ {};
    std::atomic<bool> stop_{false};
    int readFd_ = -1;
    int writeFd_ = -1;
    bool installed_ = false;
    bool handlersCaptured_ = false;
    std::function<void()> shutdownCallback_;
    std::thread waiter_;

    static std::atomic<int> signalWriteFd_;
};

std::atomic<int> PosixTerminationSignalBridge::signalWriteFd_{-1};

#endif

#if defined(_WIN32)
/// Names a host pc inside the recompiled game module as the guest function whose body holds
/// it, `sub_8XXXXXXX+0xNN` — the address IDA wants.
///
/// The module exports nothing a symbol lookup can see and ships no PDB, so `SymFromAddr` names
/// none of it and a fault there used to be a bare RVA into a module that is built on the
/// player's machine for the player's CPU, which no map on this side can resolve. The payload's
/// function table pairs every guest entry with its host body: the body owning `pc` is the one
/// with the greatest host address not above it, bounded by the next body up. A hook's strong
/// override is what the table holds for a hooked function, so hooks name themselves too.
/// Nothing here allocates or locks; it reads a table the payload published at load.
bool DescribeGuestFunction(uintptr_t pc, char* out, size_t capacity) {
    if (pc == 0 || !refii::payload::IsLoaded()) {
        return false;
    }
    const PPCFuncMapping* mappings = refii::payload::FuncMappings();
    if (mappings == nullptr) {
        return false;
    }
    uintptr_t bestHost = 0;
    size_t bestGuest = 0;
    uintptr_t nextHost = UINTPTR_MAX;
    for (size_t i = 0; mappings[i].guest != 0; ++i) {
        const uintptr_t host = reinterpret_cast<uintptr_t>(mappings[i].host);
        if (host == 0) {
            continue;
        }
        if (host <= pc) {
            if (host > bestHost) {
                bestHost = host;
                bestGuest = mappings[i].guest;
            }
        } else if (host < nextHost) {
            nextHost = host;
        }
    }
    if (bestHost == 0 || pc >= nextHost) {
        return false;
    }
    // Past the table's last body the bound above is open, so a pc in some other module would
    // otherwise be handed to the highest guest function. The body and the pc must share a
    // module.
    HMODULE pcModule = nullptr;
    HMODULE bodyModule = nullptr;
    constexpr DWORD kFromAddress =
        GET_MODULE_HANDLE_EX_FLAG_FROM_ADDRESS | GET_MODULE_HANDLE_EX_FLAG_UNCHANGED_REFCOUNT;
    if (!GetModuleHandleExA(kFromAddress, reinterpret_cast<LPCSTR>(pc), &pcModule) ||
        !GetModuleHandleExA(kFromAddress, reinterpret_cast<LPCSTR>(bestHost), &bodyModule) ||
        pcModule != bodyModule) {
        return false;
    }
    std::snprintf(out, capacity, "sub_%08llX+0x%llX",
                  static_cast<unsigned long long>(bestGuest),
                  static_cast<unsigned long long>(pc - bestHost));
    return true;
}

/// The guest address a host address stands for, when it lies inside the guest arena: the 4 GB
/// virtual view first, the physical views above it (`Memory::MapViews`). A faulting access
/// address reported this way is the pointer the guest actually dereferenced.
bool GuestAddressOf(uintptr_t host, uint32_t* out, bool* physical) {
    rex::system::KernelState* kernel = rex::system::kernel_state();
    rex::memory::Memory* memory = kernel != nullptr ? kernel->memory() : nullptr;
    const uintptr_t base =
        memory != nullptr ? reinterpret_cast<uintptr_t>(memory->virtual_membase()) : 0;
    if (base == 0 || host < base) {
        return false;
    }
    const uintptr_t offset = host - base;
    if (offset >= 0x120000000ull) {
        return false;
    }
    *physical = offset >= 0x100000000ull;
    *out = static_cast<uint32_t>(*physical ? offset - 0x100000000ull : offset);
    return true;
}

/// A big-endian guest word, or false when the page is not committed. The Windows arena is a
/// SEC_RESERVE mapping (`CreateFileMappingHandle(..., commit=false)`), so an unallocated guest
/// page faults on read — and a fault inside the crash recorder would end the record mid-line.
/// No C++ object with a destructor lives in this frame, which is what SEH requires of it.
bool TryReadGuestWord(const uint8_t* base, uint32_t address, uint32_t* out) {
    __try {
        uint32_t raw = 0;
        std::memcpy(&raw, base + address, sizeof(raw));
        *out = _byteswap_ulong(raw);
        return true;
    } __except (EXCEPTION_EXECUTE_HANDLER) {
        return false;
    }
}

/// The faulting thread's GUEST stack, when it has one: `ThreadState::Get()` is the null-safe
/// TLS read, and the walk is the title's own back chain — the 32-bit word at [r1], saved LR at
/// back-chain - 8 — the same walk the Linux recorder does. Each frame is a guest return
/// address, which IDA takes as is.
void WriteGuestThread(FILE* crashLog) {
    rex::runtime::ThreadState* state = rex::runtime::ThreadState::Get();
    rex::system::KernelState* kernel = rex::system::kernel_state();
    rex::memory::Memory* memory = kernel != nullptr ? kernel->memory() : nullptr;
    if (state == nullptr || state->context() == nullptr || memory == nullptr) {
        return;
    }
    const uint8_t* base = memory->virtual_membase();
    if (base == nullptr) {
        return;
    }

    PPCContext* context = state->context();
    std::fprintf(crashLog, "guest_thread\ttid=%u r1=%08X lr=%08X\n",
                 static_cast<unsigned>(state->thread_id()), context->r1.u32,
                 static_cast<uint32_t>(context->lr));
    std::fprintf(crashLog, "guest_stack\n");
    uint32_t frames[32];
    const int count = RefiiWalkGuestStack(
        context->r1.u32, frames, 32,
        [base](uint32_t addr, uint32_t* out) { return TryReadGuestWord(base, addr, out); });
    for (int i = 0; i < count; ++i) {
        std::fprintf(crashLog, "  %08X\n", frames[i]);
    }
}

char g_crash_log_path[4096] = {};

void InitializeCrashSymbols(HANDLE process) {
    static std::once_flag symbolsOnce;
    std::call_once(symbolsOnce, [process] {
        SymSetOptions(SYMOPT_DEFERRED_LOADS | SYMOPT_UNDNAME);
        SymInitialize(process, nullptr, TRUE);
    });
}

void WriteWindowsFrame(FILE* crashLog,
                       HANDLE process,
                       SYMBOL_INFO* symbol,
                       int depth,
                       uintptr_t pc) {
    HMODULE owner = nullptr;
    char ownerName[MAX_PATH] = "?";
    uintptr_t rva = 0;
    if (GetModuleHandleExA(GET_MODULE_HANDLE_EX_FLAG_FROM_ADDRESS |
                               GET_MODULE_HANDLE_EX_FLAG_UNCHANGED_REFCOUNT,
                           reinterpret_cast<LPCSTR>(pc), &owner) &&
        owner != nullptr) {
        char path[MAX_PATH] = {};
        if (GetModuleFileNameA(owner, path, MAX_PATH) != 0) {
            const char* slash = std::strrchr(path, '\\');
            std::snprintf(ownerName, sizeof(ownerName), "%s",
                          slash != nullptr ? slash + 1 : path);
        }
        rva = pc - reinterpret_cast<uintptr_t>(owner);
    }

    DWORD64 displacement = 0;
    const char* name =
        SymFromAddr(process, static_cast<DWORD64>(pc), &displacement, symbol) ? symbol->Name : "";
    char guestFunction[64];
    if (name[0] == '\0' && DescribeGuestFunction(pc, guestFunction, sizeof(guestFunction))) {
        name = guestFunction;
    }
    std::fprintf(crashLog, "  #%02d\t%s+0x%llX\t%s\n", depth, ownerName,
                 static_cast<unsigned long long>(rva), name);
}

void WriteWindowsCrashRecord(const char* source,
                             EXCEPTION_POINTERS* exceptionPointers,
                             const char* detail = nullptr) {
    if (g_crash_log_path[0] == '\0') {
        RefiiPrepareCrashLogPath();
    }
    if (g_crash_log_path[0] == '\0') {
        return;
    }

    FILE* crashLog = nullptr;
    if (fopen_s(&crashLog, g_crash_log_path, "ab") != 0 || crashLog == nullptr) {
        return;
    }

    DWORD exceptionCode = 0;
    void* exceptionAddress = nullptr;
    void* instructionPointer = nullptr;
    bool haveAccessInfo = false;
    ULONG_PTR accessKind = 0;
    ULONG_PTR accessAddress = 0;
    if (exceptionPointers != nullptr) {
        if (exceptionPointers->ExceptionRecord != nullptr) {
            exceptionCode = exceptionPointers->ExceptionRecord->ExceptionCode;
            exceptionAddress = exceptionPointers->ExceptionRecord->ExceptionAddress;
            if (exceptionCode == EXCEPTION_ACCESS_VIOLATION &&
                exceptionPointers->ExceptionRecord->NumberParameters >= 2) {
                haveAccessInfo = true;
                accessKind =
                    exceptionPointers->ExceptionRecord->ExceptionInformation[0];
                accessAddress =
                    exceptionPointers->ExceptionRecord->ExceptionInformation[1];
            }
        }
        if (exceptionPointers->ContextRecord != nullptr) {
#if defined(_M_X64) || defined(__x86_64__)
            instructionPointer =
                reinterpret_cast<void*>(exceptionPointers->ContextRecord->Rip);
#elif defined(_M_IX86) || defined(__i386__)
            instructionPointer =
                reinterpret_cast<void*>(exceptionPointers->ContextRecord->Eip);
#elif defined(_M_ARM64)
            instructionPointer =
                reinterpret_cast<void*>(exceptionPointers->ContextRecord->Pc);
#endif
        }
    }

    std::fprintf(crashLog, "=== refii unhandled exception ===\n");
    std::fprintf(crashLog, "source\t%s\n", source != nullptr ? source : "unknown");
    if (detail != nullptr && detail[0] != '\0') {
        std::fprintf(crashLog, "detail\t%s\n", detail);
    }
    // Which build wrote this. The record file is append-only and lives beside the exe, so it
    // carries records across upgrades; without this line a beta-5 fault reads as a beta-6 one.
    std::fprintf(crashLog, "build\t%s\n", REFII_BUILD_ID);
    std::fprintf(crashLog, "process_id\t%lu\n",
                 static_cast<unsigned long>(GetCurrentProcessId()));
    std::fprintf(crashLog, "thread_id\t%lu\n",
                 static_cast<unsigned long>(GetCurrentThreadId()));
    std::fprintf(crashLog, "code\t0x%08lX\n", static_cast<unsigned long>(exceptionCode));
    std::fprintf(crashLog, "exception_address\t%p\n", exceptionAddress);
    std::fprintf(crashLog, "instruction_pointer\t%p\n", instructionPointer);
    // THE MODULE CONTAINING THE FAULT, not the process image.
    //
    // This used to report `GetModuleHandleA(nullptr)` — the EXE — and subtract that from the
    // instruction pointer. Embedded, the exe is Godot, while every interesting fault is inside
    // refii_hostbridge.dll or rexruntime.dll, so the "rva" was a difference between two
    // unrelated modules: a large number that resolves to nothing and cannot be looked up in any
    // map. Name the owning module and give an RVA relative to IT, which is what
    // refii_hostbridge.map is keyed by (the /MAP: link option of a title's host bridge).
    HMODULE faultModule = nullptr;
    char faultModuleName[MAX_PATH] = "?";
    if (instructionPointer != nullptr &&
        GetModuleHandleExA(GET_MODULE_HANDLE_EX_FLAG_FROM_ADDRESS |
                               GET_MODULE_HANDLE_EX_FLAG_UNCHANGED_REFCOUNT,
                           reinterpret_cast<LPCSTR>(instructionPointer), &faultModule) &&
        faultModule != nullptr) {
        char path[MAX_PATH] = {};
        if (GetModuleFileNameA(faultModule, path, MAX_PATH) != 0) {
            const char* slash = std::strrchr(path, '\\');
            std::snprintf(faultModuleName, sizeof(faultModuleName), "%s",
                          slash != nullptr ? slash + 1 : path);
        }
    }

    std::fprintf(crashLog, "fault_module\t%s\n", faultModuleName);
    std::fprintf(crashLog, "fault_module_base\t%p\n",
                 reinterpret_cast<void*>(faultModule));
    if (instructionPointer != nullptr && faultModule != nullptr) {
        std::fprintf(crashLog, "fault_rva\t0x%llX\n",
                     static_cast<unsigned long long>(
                         reinterpret_cast<uintptr_t>(instructionPointer) -
                         reinterpret_cast<uintptr_t>(faultModule)));
    }
    // The guest side of the fault: which recompiled function, and which guest pointer. An RVA
    // into refii_generated.dll resolves to nothing off the player's machine; `sub_8XXXXXXX` and
    // a guest address are what the binary can be asked about.
    char guestFunction[64];
    if (DescribeGuestFunction(reinterpret_cast<uintptr_t>(instructionPointer), guestFunction,
                              sizeof(guestFunction))) {
        std::fprintf(crashLog, "guest_function\t%s\n", guestFunction);
    }
    if (haveAccessInfo) {
        const char* kindText = accessKind == 0   ? "read"
                               : accessKind == 1 ? "write"
                               : accessKind == 8 ? "execute"
                                                 : "unknown";
        std::fprintf(crashLog, "access_kind\t%s\n", kindText);
        std::fprintf(crashLog, "access_address\t0x%llX\n",
                     static_cast<unsigned long long>(accessAddress));
        uint32_t guestAddress = 0;
        bool physical = false;
        if (GuestAddressOf(static_cast<uintptr_t>(accessAddress), &guestAddress, &physical)) {
            std::fprintf(crashLog, "guest_address\t0x%08X%s\n", guestAddress,
                         physical ? " (physical view)" : "");
        }
    }
    // What the machine had left. A null the engine dereferences is very often an allocation it
    // could not make: commit is what Direct3D and the heap both fail on, well before physical
    // memory runs out.
    MEMORYSTATUSEX memoryStatus = {};
    memoryStatus.dwLength = sizeof(memoryStatus);
    if (GlobalMemoryStatusEx(&memoryStatus)) {
        constexpr unsigned long long kMegabyte = 1024ull * 1024ull;
        std::fprintf(crashLog, "memory_load_percent\t%lu\n",
                     static_cast<unsigned long>(memoryStatus.dwMemoryLoad));
        std::fprintf(crashLog, "physical_free_mb\t%llu of %llu\n",
                     memoryStatus.ullAvailPhys / kMegabyte, memoryStatus.ullTotalPhys / kMegabyte);
        std::fprintf(crashLog, "commit_free_mb\t%llu of %llu\n",
                     memoryStatus.ullAvailPageFile / kMegabyte,
                     memoryStatus.ullTotalPageFile / kMegabyte);
        std::fprintf(crashLog, "address_space_free_mb\t%llu of %llu\n",
                     memoryStatus.ullAvailVirtual / kMegabyte,
                     memoryStatus.ullTotalVirtual / kMegabyte);
    }
    std::fprintf(crashLog, "engine_state\t%s\n", RefiiEngineState());
    // The engine's last reported errors, newest last (RefiiNoteEngineError).
    std::fprintf(crashLog, "engine_errors\n");
    RefiiVisitEngineErrors(
        [](void* file, const char* line) {
            std::fprintf(static_cast<FILE*>(file), "  %s\n", line);
        },
        crashLog);
    // Everything above is on disk before anything below walks memory the fault just proved
    // unreliable.
    std::fflush(crashLog);
    // THE STACK, symbolized as far as it can be.
    //
    // Without this a crash record is an address and nothing else, and on this box there is no
    // debugger to open a dump with — so an intermittent fault stays unattributable however many
    // times it happens. `StackWalk64` on the exception's own ContextRecord gives the faulting
    // thread's real frames. dbghelp is already linked (refii_host is a static lib inside
    // refii_hostbridge.dll); there are no PDBs, so `SymFromAddr` resolves exports only and the
    // rest is module+RVA — which is exactly what refii_hostbridge.map is keyed by.
    //
    // StackWalk64 MUTATES the context it walks, so it gets a copy: the real one belongs to the
    // exception dispatcher and corrupting it would turn a diagnosable fault into a mystery.
    const HANDLE process = GetCurrentProcess();
    InitializeCrashSymbols(process);
    alignas(SYMBOL_INFO) char symbolStorage[sizeof(SYMBOL_INFO) + 512] = {};
    auto* symbol = reinterpret_cast<SYMBOL_INFO*>(symbolStorage);
    symbol->SizeOfStruct = sizeof(SYMBOL_INFO);
    symbol->MaxNameLen = 511;

    if (exceptionPointers != nullptr && exceptionPointers->ContextRecord != nullptr) {
        CONTEXT walkContext = *exceptionPointers->ContextRecord;
        STACKFRAME64 frame = {};
        // The seed registers and the machine type are the only architecture-specific part of
        // this walk: ARM64's CONTEXT has no Rip/Rbp/Rsp, and its frame pointer is X29, which
        // winnt.h surfaces as CONTEXT::Fp.
#if defined(_M_ARM64) || defined(__aarch64__)
        constexpr DWORD kStackWalkMachine = IMAGE_FILE_MACHINE_ARM64;
        frame.AddrPC.Offset = walkContext.Pc;
        frame.AddrPC.Mode = AddrModeFlat;
        frame.AddrFrame.Offset = walkContext.Fp;
        frame.AddrFrame.Mode = AddrModeFlat;
        frame.AddrStack.Offset = walkContext.Sp;
        frame.AddrStack.Mode = AddrModeFlat;
#else
        constexpr DWORD kStackWalkMachine = IMAGE_FILE_MACHINE_AMD64;
        frame.AddrPC.Offset = walkContext.Rip;
        frame.AddrPC.Mode = AddrModeFlat;
        frame.AddrFrame.Offset = walkContext.Rbp;
        frame.AddrFrame.Mode = AddrModeFlat;
        frame.AddrStack.Offset = walkContext.Rsp;
        frame.AddrStack.Mode = AddrModeFlat;
#endif

        std::fprintf(crashLog, "stack\n");
        for (int depth = 0; depth < 24; ++depth) {
            if (!StackWalk64(kStackWalkMachine, process, GetCurrentThread(), &frame,
                             &walkContext, nullptr, SymFunctionTableAccess64,
                             SymGetModuleBase64, nullptr) ||
                frame.AddrPC.Offset == 0) {
                break;
            }
            WriteWindowsFrame(crashLog, process, symbol, depth, static_cast<uintptr_t>(frame.AddrPC.Offset));
        }
    } else {
        void* frames[32] = {};
        const USHORT captured = CaptureStackBackTrace(0, 32, frames, nullptr);
        std::fprintf(crashLog, "stack\n");
        for (USHORT depth = 0; depth < captured; ++depth) {
            WriteWindowsFrame(crashLog, process, symbol, static_cast<int>(depth),
                              reinterpret_cast<uintptr_t>(frames[depth]));
        }
    }
    std::fflush(crashLog);

    // The host walk stops at the first recompiled frame (no frame pointers, and the generated
    // code's unwind data is not what StackWalk64 follows), so the guest's own back chain is
    // the stack that says how the title got here.
    WriteGuestThread(crashLog);

    std::fprintf(crashLog, "\n");
    std::fclose(crashLog);
}

/// The fault the vectored path already recorded on this thread, so the unhandled filter does
/// not write it a second time when the same exception reaches it (a guest thread's does).
thread_local const void* t_recordedExceptionAddress = nullptr;
thread_local ULONG_PTR t_recordedAccessAddress = 0;

bool AlreadyRecorded(const EXCEPTION_POINTERS* exceptionPointers) {
    const EXCEPTION_RECORD* record = exceptionPointers->ExceptionRecord;
    const ULONG_PTR access =
        record->NumberParameters >= 2 ? record->ExceptionInformation[1] : 0;
    return t_recordedExceptionAddress == record->ExceptionAddress &&
           t_recordedAccessAddress == access;
}

void NoteRecorded(const EXCEPTION_POINTERS* exceptionPointers) {
    const EXCEPTION_RECORD* record = exceptionPointers->ExceptionRecord;
    t_recordedExceptionAddress = record->ExceptionAddress;
    t_recordedAccessAddress =
        record->NumberParameters >= 2 ? record->ExceptionInformation[1] : 0;
}

LPTOP_LEVEL_EXCEPTION_FILTER g_windows_previous_filter = nullptr;

LONG WINAPI RefiiWindowsUnhandledExceptionFilter(
    EXCEPTION_POINTERS* exceptionPointers) {
    if (exceptionPointers != nullptr && !AlreadyRecorded(exceptionPointers)) {
        WriteWindowsCrashRecord("unhandled_exception_filter", exceptionPointers);
        NoteRecorded(exceptionPointers);
    }
    return g_windows_previous_filter != nullptr ? g_windows_previous_filter(exceptionPointers)
                                                : EXCEPTION_CONTINUE_SEARCH;
}

/// A read or write of the guest arena that the runtime declined to handle, seen in its
/// vectored handler — BEFORE the managed runtime takes the fault. On a managed thread (Godot's
/// main thread reading guest state through the host bridge) coreclr's own handling ends the
/// process without ever reaching SetUnhandledExceptionFilter, so a fault there left no record:
/// a player's log ended at "Unhandled guest access violation: read of guest 0x4328910A on
/// thread 0x19E4" (2026-10-24) and nothing named the reader. This writes the record from the
/// one place that sees every such fault.
void RecordUnhandledGuestFault(uint32_t /*guestAddress*/, bool /*isWrite*/,
                               rex::arch::Exception* exception) {
    auto* exceptionPointers =
        static_cast<EXCEPTION_POINTERS*>(exception != nullptr ? exception->native_info() : nullptr);
    if (exceptionPointers == nullptr) {
        return;
    }
    WriteWindowsCrashRecord("guest_access_violation", exceptionPointers);
    NoteRecorded(exceptionPointers);
}

void InstallWindowsCrashRecorder() {
    static std::once_flag once;
    std::call_once(once, [] {
        RefiiPrepareCrashLogPath();
        // Guest-memory probes and MMIO can handle access violations normally. A vectored
        // handler runs before those handlers, so walking and logging every fault here
        // turns normal reads into synchronous crash reports. Record only unhandled faults:
        // the runtime names them in its own vectored handler, and the filter takes the rest.
        rex::runtime::SetUnhandledGuestFaultObserver(RecordUnhandledGuestFault);
        g_windows_previous_filter = SetUnhandledExceptionFilter(RefiiWindowsUnhandledExceptionFilter);
    });
}

class WindowsConsoleControlBridge {
public:
    WindowsConsoleControlBridge(
        rex::ui::WindowedAppContext& appContext,
        std::function<void()> shutdownCallback)
        : appContext_(&appContext), shutdownCallback_(std::move(shutdownCallback)) {
        {
            std::lock_guard<std::mutex> lock(activeContextMutex_);
            activeContext_ = appContext_;
            activeShutdownCallback_ = &shutdownCallback_;
        }
        installed_ = SetConsoleCtrlHandler(&ConsoleControlHandler, TRUE) != FALSE;
        if (!installed_) {
            std::lock_guard<std::mutex> lock(activeContextMutex_);
            if (activeContext_ == appContext_) {
                activeContext_ = nullptr;
                activeShutdownCallback_ = nullptr;
            }
        }
    }

    ~WindowsConsoleControlBridge() {
        if (installed_) {
            SetConsoleCtrlHandler(&ConsoleControlHandler, FALSE);
        }
        std::lock_guard<std::mutex> lock(activeContextMutex_);
        if (activeContext_ == appContext_) {
            activeContext_ = nullptr;
            activeShutdownCallback_ = nullptr;
        }
    }

    WindowsConsoleControlBridge(const WindowsConsoleControlBridge&) = delete;
    WindowsConsoleControlBridge& operator=(const WindowsConsoleControlBridge&) = delete;

private:
    static BOOL WINAPI ConsoleControlHandler(DWORD controlType) {
        switch (controlType) {
            case CTRL_C_EVENT:
            case CTRL_BREAK_EVENT:
            case CTRL_CLOSE_EVENT:
            case CTRL_LOGOFF_EVENT:
            case CTRL_SHUTDOWN_EVENT:
                break;
            default:
                return FALSE;
        }

        std::function<void()> shutdownCallback;
        {
            std::lock_guard<std::mutex> lock(activeContextMutex_);
            if (activeContext_ == nullptr || activeShutdownCallback_ == nullptr) {
                return FALSE;
            }
            shutdownCallback = *activeShutdownCallback_;
        }
        shutdownCallback();
        return TRUE;
    }

    rex::ui::WindowedAppContext* appContext_ = nullptr;
    std::function<void()> shutdownCallback_;
    bool installed_ = false;

    static std::mutex activeContextMutex_;
    static rex::ui::WindowedAppContext* activeContext_;
    static std::function<void()>* activeShutdownCallback_;
};

std::mutex WindowsConsoleControlBridge::activeContextMutex_;
rex::ui::WindowedAppContext* WindowsConsoleControlBridge::activeContext_ = nullptr;
std::function<void()>* WindowsConsoleControlBridge::activeShutdownCallback_ = nullptr;

int RunEmbeddedOnWindows(std::vector<std::string> ownedArguments) {
    InstallWindowsCrashRecorder();

    std::vector<char*> argvPointers = BuildArgvPointers(ownedArguments);
    auto remaining = rex::cvar::Init(static_cast<int>(argvPointers.size()), argvPointers.data());
    rex::cvar::ApplyEnvironment();

    rex::ui::SDLWindowedAppContext appContext;
    if (!appContext.Initialize()) {
        return EXIT_FAILURE;
    }
    std::unique_ptr<rex::ui::WindowedApp> app = CreateRefiiApp(appContext);
    ApplyPositionalArguments(*app, remaining);
    WindowsConsoleControlBridge consoleControlBridge(appContext, MakeShutdownCallback(*app));

    const HRESULT coInitializeResult = CoInitializeEx(nullptr, COINIT_APARTMENTTHREADED);
    if (FAILED(coInitializeResult)) {
        return EXIT_FAILURE;
    }

    const int result = app->OnInitialize() ? RunHostMainLoop(appContext) : EXIT_FAILURE;

    app->InvokeOnDestroy();
    rex::ShutdownLogging();
    CoUninitialize();
    return result;
}
#else
int RunEmbeddedOnPosix(std::vector<std::string> ownedArguments) {
    InstallPosixExternalShutdownTerminateHandler();

    std::vector<char*> argvPointers = BuildArgvPointers(ownedArguments);
    PosixTerminationSignalBridge signalBridge;

    auto remaining = rex::cvar::Init(
        static_cast<int>(argvPointers.size()),
        argvPointers.data());
    rex::cvar::ApplyEnvironment();

    rex::ui::SDLWindowedAppContext appContext;
    if (!appContext.Initialize()) {
        std::fputs("Failed to initialize SDL3 video\n", stderr);
        return EXIT_FAILURE;
    }
    std::unique_ptr<rex::ui::WindowedApp> app = CreateRefiiApp(appContext);
    ApplyPositionalArguments(*app, remaining);
    signalBridge.Start(appContext, MakeShutdownCallback(*app));

    int result = EXIT_FAILURE;
    if (app->OnInitialize()) {
        signalBridge.RefreshHandlers();
        RunHostMainLoop(appContext);
        MarkPosixExternalShutdownInProgress();
        result = EXIT_SUCCESS;
    }

    signalBridge.Stop();
    app->InvokeOnDestroy();
    rex::ShutdownLogging();
    return result;
}
#endif
}  // namespace

namespace {
std::filesystem::path g_refii_app_root;
std::filesystem::path g_refii_config_path;
std::filesystem::path g_refii_log_directory;

}  // namespace

void RefiiSetAppRoot(const std::filesystem::path& root) { g_refii_app_root = root; }

const std::filesystem::path& RefiiGetAppRoot() { return g_refii_app_root; }

void RefiiSetConfigPath(const std::filesystem::path& path) {
    g_refii_config_path = path;
    RefiiPrepareCrashLogPath();
}

const std::filesystem::path& RefiiGetConfigPath() { return g_refii_config_path; }

void RefiiSetLogDirectory(const std::filesystem::path& path) {
    g_refii_log_directory = path;
    RefiiPrepareCrashLogPath();
}

const std::filesystem::path& RefiiGetLogDirectory() { return g_refii_log_directory; }

std::filesystem::path RefiiResolveCrashLogPath() {
    std::error_code ec;
    std::filesystem::path logs = RefiiGetLogDirectory();
    if (logs.empty()) {
#if defined(_WIN32)
        char modulePath[MAX_PATH] = {};
        const DWORD len = GetModuleFileNameA(nullptr, modulePath, static_cast<DWORD>(sizeof(modulePath)));
        std::filesystem::path dir =
            (len > 0 && len < sizeof(modulePath))
                ? std::filesystem::path(modulePath).parent_path()
                : std::filesystem::current_path(ec);
        logs = dir / "logs";
#elif defined(__ANDROID__)
        const std::filesystem::path& root = RefiiGetAppRoot();
        if (root.empty()) {
            return {};
        }
        logs = root / "logs";
#elif defined(__APPLE__)
        char exe_buffer[4096] = {};
        uint32_t exe_size = sizeof(exe_buffer);
        std::filesystem::path dir =
            _NSGetExecutablePath(exe_buffer, &exe_size) == 0
                ? std::filesystem::path(exe_buffer).parent_path()
                : std::filesystem::current_path(ec);
        logs = dir / "logs";
#else
        std::filesystem::path exe = std::filesystem::read_symlink("/proc/self/exe", ec);
        std::filesystem::path dir = ec ? std::filesystem::current_path(ec) : exe.parent_path();
        logs = dir / "logs";
#endif
    }

    std::string stem = RefiiGetConfigPath().stem().string();
    if (stem.empty()) {
        stem = "refii";
    }
    return logs / (stem + "_crash.log");
}

void RefiiPrepareCrashLogPath() {
    const std::filesystem::path path = RefiiResolveCrashLogPath();
    if (path.empty()) {
        return;
    }
    std::error_code ec;
    std::filesystem::create_directories(path.parent_path(), ec);
#if defined(_WIN32)
    std::snprintf(g_crash_log_path, sizeof(g_crash_log_path), "%s", path.string().c_str());
#endif
}

#if defined(_WIN32)
void RefiiInstallWindowsCrashRecorder() {
    InstallWindowsCrashRecorder();
}

void RefiiWriteWindowsCrashRecord(const char* source,
                                  void* exception_pointers,
                                  const char* detail) {
    WriteWindowsCrashRecord(source, static_cast<EXCEPTION_POINTERS*>(exception_pointers), detail);
}
#endif

namespace {

constexpr uint32_t kEngineErrorSlots = 32;
constexpr size_t kEngineErrorLength = 384;

struct EngineErrorSlot {
    char text[kEngineErrorLength];
    std::atomic<uint32_t> repeats;
    uint32_t milliseconds;
};

EngineErrorSlot g_engine_errors[kEngineErrorSlots];
/// Lines ever kept; the newest is slot (written - 1) % kEngineErrorSlots.
std::atomic<uint32_t> g_engine_errors_written{0};
std::mutex g_engine_errors_gate;

}  // namespace

void RefiiNoteEngineError(const char* text) {
    if (text == nullptr || text[0] == '\0') {
        return;
    }
    static const auto started = std::chrono::steady_clock::now();
    const auto elapsed = std::chrono::duration_cast<std::chrono::milliseconds>(
        std::chrono::steady_clock::now() - started);

    std::lock_guard<std::mutex> lock(g_engine_errors_gate);
    const uint32_t written = g_engine_errors_written.load(std::memory_order_relaxed);
    // One line per record: the text is the engine's, and may carry its own breaks.
    char line[kEngineErrorLength];
    std::snprintf(line, sizeof(line), "%s", text);
    for (char& c : line) {
        if (c == '\n' || c == '\r' || c == '\t') {
            c = ' ';
        }
    }
    // An error raised every frame is one line with a count, so it cannot push the others out.
    const uint32_t kept = written < kEngineErrorSlots ? written : kEngineErrorSlots;
    for (uint32_t i = written - kept; i != written; ++i) {
        EngineErrorSlot& known = g_engine_errors[i % kEngineErrorSlots];
        if (std::strcmp(known.text, line) == 0) {
            known.repeats.fetch_add(1, std::memory_order_relaxed);
            known.milliseconds = static_cast<uint32_t>(elapsed.count());
            return;
        }
    }
    EngineErrorSlot& slot = g_engine_errors[written % kEngineErrorSlots];
    std::memcpy(slot.text, line, sizeof(line));
    slot.repeats.store(1, std::memory_order_relaxed);
    slot.milliseconds = static_cast<uint32_t>(elapsed.count());
    g_engine_errors_written.store(written + 1, std::memory_order_release);
}

namespace {
/// Two copies and the index of the one a reader may take: the writer fills the other, then
/// swaps, so a fault handler never reads a line half written.
char g_engine_state[2][768];
std::atomic<uint32_t> g_engine_state_current{0};
}  // namespace

void RefiiNoteEngineState(const char* text) {
    if (text == nullptr) {
        return;
    }
    std::lock_guard<std::mutex> lock(g_engine_errors_gate);
    const uint32_t next = g_engine_state_current.load(std::memory_order_relaxed) ^ 1u;
    std::snprintf(g_engine_state[next], sizeof(g_engine_state[next]), "%s", text);
    for (char& c : g_engine_state[next]) {
        if (c == '\n' || c == '\r' || c == '\t') {
            c = ' ';
        }
    }
    g_engine_state_current.store(next, std::memory_order_release);
}

const char* RefiiEngineState() {
    return g_engine_state[g_engine_state_current.load(std::memory_order_acquire)];
}

void RefiiVisitEngineErrors(void (*visit)(void* context, const char* line), void* context) {
    // No lock: this runs in a fault handler, possibly on the thread that holds the gate. A
    // line being written while it is read comes out torn, never out of bounds.
    const uint32_t written = g_engine_errors_written.load(std::memory_order_acquire);
    const uint32_t kept = written < kEngineErrorSlots ? written : kEngineErrorSlots;
    for (uint32_t i = written - kept; i != written; ++i) {
        const EngineErrorSlot& slot = g_engine_errors[i % kEngineErrorSlots];
        char line[kEngineErrorLength + 48];
        const int head = std::snprintf(
            line, sizeof(line), "%u.%03u x%u ", slot.milliseconds / 1000u,
            slot.milliseconds % 1000u, slot.repeats.load(std::memory_order_relaxed));
        std::memcpy(line + head, slot.text, kEngineErrorLength);
        line[head + kEngineErrorLength - 1] = '\0';
        visit(context, line);
    }
}

std::unique_ptr<rex::ui::WindowedApp> CreateRefiiApp(rex::ui::WindowedAppContext& app_context) {
#if defined(_WIN32)
    InstallWindowsCrashRecorder();
#endif
    return RefiiApp::Create(app_context);
}

int RunRefiiEmbedded(
    const std::filesystem::path& game_directory,
    const std::vector<std::string>& launch_arguments) {
    std::vector<std::string> ownedArguments;
    ownedArguments.reserve(launch_arguments.size() + 2);
    ownedArguments.emplace_back("refii");
    ownedArguments.insert(ownedArguments.end(), launch_arguments.begin(), launch_arguments.end());
    ownedArguments.push_back(game_directory.string());

#if defined(_WIN32)
    return RunEmbeddedOnWindows(std::move(ownedArguments));
#else
    return RunEmbeddedOnPosix(std::move(ownedArguments));
#endif
}
