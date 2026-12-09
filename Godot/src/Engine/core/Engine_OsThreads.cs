using System;
using System.Diagnostics;
using System.Runtime.InteropServices;

namespace Refii.Core;

/// <summary>
/// This process's OS threads by id: the name the OS keeps for one, and its CPU time.
/// </summary>
/// <remarks>
/// Linux and Android keep the name in `/proc/self/task/&lt;tid&gt;/comm` and the CPU time in `stat`
/// (utime + stime, in `CLOCK_TCK` ticks). Windows keeps the name as the thread DESCRIPTION
/// (`SetThreadDescription`, which Godot and .NET both call; read back with
/// `GetThreadDescription`, Windows 10 1607 and later) and the CPU time in `GetThreadTimes`
/// (kernel + user, 100 ns units). macOS keeps both in `proc_pidinfo(PROC_PIDTHREADINFO)` for
/// the thread's handle (.NET's thread id is that handle's low 32 bits). The clocks accrue at the scheduler tick, so a share is only
/// meaningful over many ticks — ask over a second, not over a frame.
/// </remarks>
public static class Engine_OsThreads
{
	/// <summary>The OS's name for a thread, or null when it keeps none.</summary>
	public static string? Name(int tid)
	{
		if (OperatingSystem.IsWindows())
		{
			return WindowsName(tid);
		}

		if (OperatingSystem.IsMacOS())
		{
			return MacOSThreadInfo(tid, out MacOSProcThreadInfo info) ? MacOSName(info) : null;
		}

		try
		{
			string path = $"/proc/self/task/{tid}/comm";
			return System.IO.File.Exists(path) ? System.IO.File.ReadAllText(path).Trim() : null;
		}
		catch (Exception)
		{
			return null;
		}
	}

	/// <summary>The id of this process's first thread with that exact name, or -1.</summary>
	public static int FindByName(string name)
	{
		try
		{
			using Process process = Process.GetCurrentProcess();
			foreach (ProcessThread thread in process.Threads)
			{
				if (Name(thread.Id) == name)
				{
					return thread.Id;
				}
			}
		}
		catch (Exception)
		{
		}

		return -1;
	}

	/// <summary>
	/// The thread's total CPU time in seconds, or NaN when it has exited or the OS does not say.
	/// </summary>
	public static double CpuSeconds(int tid)
	{
		if (OperatingSystem.IsWindows())
		{
			return WindowsCpuSeconds(tid);
		}

		if (OperatingSystem.IsMacOS())
		{
			return MacOSThreadInfo(tid, out MacOSProcThreadInfo info)
				? (info.UserNanoseconds + info.SystemNanoseconds) / 1e9
				: double.NaN;
		}

		// .NET reports Android as its own OS, not Linux; its /proc is the same.
		if (!OperatingSystem.IsLinux() && !Refii.Core.Engine_Platform.IsAndroid)
		{
			return double.NaN;
		}

		try
		{
			string stat = System.IO.File.ReadAllText($"/proc/self/task/{tid}/stat");
			int close = stat.LastIndexOf(')');
			string[] fields = stat[(close + 2)..].Split(' ', StringSplitOptions.RemoveEmptyEntries);
			return (long.Parse(fields[11]) + long.Parse(fields[12])) / LinuxClockTicksPerSecond;
		}
		catch (Exception)
		{
			return double.NaN;
		}
	}

	private const int ProcPidThreadInfo = 5;
	private const int ProcPidListThreads = 6;

	/// <summary>`struct proc_threadinfo` from &lt;sys/proc_info.h&gt;: times in nanoseconds.</summary>
	[StructLayout(LayoutKind.Sequential)]
	private unsafe struct MacOSProcThreadInfo
	{
		public ulong UserNanoseconds;
		public ulong SystemNanoseconds;
		public int CpuUsage;
		public int Policy;
		public int RunState;
		public int Flags;
		public int SleepTime;
		public int CurrentPriority;
		public int Priority;
		public int MaxPriority;
		public fixed byte Name[64];
	}

	[DllImport("/usr/lib/libSystem.dylib", EntryPoint = "proc_pidinfo")]
	private static extern unsafe int MacOSProcPidInfo(int pid, int flavor, ulong arg, void* buffer, int size);

	/// <summary>The thread whose handle's low 32 bits are <paramref name="tid"/>, as .NET numbers it.</summary>
	private static unsafe bool MacOSThreadInfo(int tid, out MacOSProcThreadInfo info)
	{
		info = default;
		try
		{
			int pid = Environment.ProcessId;
			var handles = new ulong[4096];
			int bytes;
			fixed (ulong* list = handles)
			{
				bytes = MacOSProcPidInfo(pid, ProcPidListThreads, 0, list, handles.Length * sizeof(ulong));
			}

			for (int i = 0; i < bytes / sizeof(ulong); i++)
			{
				if ((int)handles[i] != tid)
				{
					continue;
				}

				fixed (MacOSProcThreadInfo* result = &info)
				{
					return MacOSProcPidInfo(pid, ProcPidThreadInfo, handles[i], result,
						sizeof(MacOSProcThreadInfo)) == sizeof(MacOSProcThreadInfo);
				}
			}
		}
		catch (Exception)
		{
		}

		return false;
	}

	private static unsafe string? MacOSName(MacOSProcThreadInfo info)
	{
		string name = Marshal.PtrToStringUTF8((IntPtr)info.Name) ?? string.Empty;
		return name.Length == 0 ? null : name;
	}

	/// <summary>Linux `CLOCK_TCK`; 100 on every distribution kernel.</summary>
	private const double LinuxClockTicksPerSecond = 100.0;

	/// <summary>`FILETIME` units per second.</summary>
	private const double WindowsTicksPerSecond = 10_000_000.0;

	private const uint ThreadQueryLimitedInformation = 0x0800;
	private const uint StillActive = 259;

	[DllImport("kernel32.dll", SetLastError = true)]
	private static extern IntPtr OpenThread(uint access, bool inherit, uint threadId);

	[DllImport("kernel32.dll")]
	private static extern int GetThreadDescription(IntPtr thread, out IntPtr description);

	[DllImport("kernel32.dll")]
	private static extern bool GetThreadTimes(IntPtr thread, out long creation, out long exit,
		out long kernel, out long user);

	[DllImport("kernel32.dll")]
	private static extern bool GetExitCodeThread(IntPtr thread, out uint exitCode);

	[DllImport("kernel32.dll")]
	private static extern IntPtr LocalFree(IntPtr memory);

	[DllImport("kernel32.dll")]
	private static extern bool CloseHandle(IntPtr handle);

	private static string? WindowsName(int tid)
	{
		IntPtr handle = IntPtr.Zero;
		try
		{
			handle = OpenThread(ThreadQueryLimitedInformation, false, (uint)tid);
			if (handle == IntPtr.Zero || GetThreadDescription(handle, out IntPtr text) < 0)
			{
				return null;
			}

			string? name = Marshal.PtrToStringUni(text);
			LocalFree(text);
			return string.IsNullOrWhiteSpace(name) ? null : name;
		}
		catch (Exception)
		{
			// EntryPointNotFoundException before Windows 10 1607.
			return null;
		}
		finally
		{
			if (handle != IntPtr.Zero)
			{
				CloseHandle(handle);
			}
		}
	}

	private static double WindowsCpuSeconds(int tid)
	{
		IntPtr handle = IntPtr.Zero;
		try
		{
			handle = OpenThread(ThreadQueryLimitedInformation, false, (uint)tid);
			if (handle == IntPtr.Zero ||
				!GetExitCodeThread(handle, out uint code) || code != StillActive ||
				!GetThreadTimes(handle, out _, out _, out long kernel, out long user))
			{
				return double.NaN;
			}

			return (kernel + user) / WindowsTicksPerSecond;
		}
		catch (Exception)
		{
			return double.NaN;
		}
		finally
		{
			if (handle != IntPtr.Zero)
			{
				CloseHandle(handle);
			}
		}
	}
}
