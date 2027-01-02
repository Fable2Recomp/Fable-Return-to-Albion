using System;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Godot;

namespace Refii.Core;

/// <summary>
/// What the system lets this process hold in the graphics card's own memory, and what it holds.
/// Godot states neither: its video memory monitor counts resources, not the blocks they lie in.
/// </summary>
public static class Engine_VideoMemory
{
	/// <summary><paramref name="Budget"/>: bytes the process may hold before the system moves some to RAM.</summary>
	public readonly record struct Reading(long Budget, long Used)
	{
		public long Free => Math.Max(0L, Budget - Used);
	}

	private const int LocalSegment = 0;

	/// <summary>The reading for the adapter Godot draws on, or null where the system does not say.</summary>
	public static Reading? Read()
	{
		if (!OperatingSystem.IsWindows())
		{
			return null;
		}

		try
		{
			return ReadDxgi(RenderingServer.GetVideoAdapterName());
		}
		catch (DllNotFoundException)
		{
			return null;
		}
	}

	[SupportedOSPlatform("windows")]
	private static Reading? ReadDxgi(string adapterName)
	{
		Guid factoryId = typeof(IDXGIFactory1).GUID;
		if (CreateDXGIFactory1(ref factoryId, out IDXGIFactory1 factory) != 0)
		{
			return null;
		}

		try
		{
			for (uint index = 0; factory.EnumAdapters1(index, out object found) == 0; index++)
			{
				try
				{
					if (found is IDXGIAdapter3 adapter && adapter.GetDesc(out AdapterDescription description) == 0 &&
						string.Equals(description.Name, adapterName, StringComparison.OrdinalIgnoreCase) &&
						adapter.QueryVideoMemoryInfo(0, LocalSegment, out VideoMemoryInfo info) == 0)
					{
						return new Reading((long)info.Budget, (long)info.CurrentUsage);
					}
				}
				finally
				{
					Marshal.ReleaseComObject(found);
				}
			}

			return null;
		}
		finally
		{
			Marshal.ReleaseComObject(factory);
		}
	}

	[DllImport("dxgi.dll")]
	private static extern int CreateDXGIFactory1(ref Guid riid, out IDXGIFactory1 factory);

	[StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
	private struct AdapterDescription
	{
		[MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
		public string Name;
		public uint VendorId;
		public uint DeviceId;
		public uint SubSysId;
		public uint Revision;
		public nuint DedicatedVideoMemory;
		public nuint DedicatedSystemMemory;
		public nuint SharedSystemMemory;
		public long AdapterLuid;
	}

	[StructLayout(LayoutKind.Sequential)]
	private struct VideoMemoryInfo
	{
		public ulong Budget;
		public ulong CurrentUsage;
		public ulong AvailableForReservation;
		public ulong CurrentReservation;
	}

	[ComImport, Guid("770aae78-f26f-4dba-a829-253c83d1b387"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
	private interface IDXGIFactory1
	{
		void SetPrivateData();
		void SetPrivateDataInterface();
		void GetPrivateData();
		void GetParent();
		void EnumAdapters();
		void MakeWindowAssociation();
		void GetWindowAssociation();
		void CreateSwapChain();
		void CreateSoftwareAdapter();
		[PreserveSig]
		int EnumAdapters1(uint index, [MarshalAs(UnmanagedType.IUnknown)] out object adapter);
	}

	[ComImport, Guid("645967a4-1392-4310-a798-8053ce3e93fd"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
	private interface IDXGIAdapter3
	{
		void SetPrivateData();
		void SetPrivateDataInterface();
		void GetPrivateData();
		void GetParent();
		void EnumOutputs();
		[PreserveSig]
		int GetDesc(out AdapterDescription description);
		void CheckInterfaceSupport();
		void GetDesc1();
		void GetDesc2();
		void RegisterHardwareContentProtectionTeardownStatusEvent();
		void UnregisterHardwareContentProtectionTeardownStatus();
		[PreserveSig]
		int QueryVideoMemoryInfo(uint node, int segmentGroup, out VideoMemoryInfo info);
	}
}
