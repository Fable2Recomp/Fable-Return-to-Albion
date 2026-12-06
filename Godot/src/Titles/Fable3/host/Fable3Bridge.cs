using Godot;
using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;

namespace Refii.Titles.Fable3;

using Refii.Host;
using static Refii.Host.HostBridge;

/// <summary>
/// Fable 3's own part of the host bridge's ABI: hero dogs, map table, aim reticles, and stated
/// emotion choices. Bound from Fable 3's instance of <c>refii_hostbridge</c> (<c>bin/Fable3/</c>);
/// the shell's <see cref="HostBridge"/> binds only the shared ABI.
/// </summary>
public static class Fable3Bridge
{
	static Fable3Bridge() => Refii.Core.Engine_NativeLibraries.Install();

	public static uint GetHeroDogs(out uint one, out uint two)
	{
		one = 0u;
		two = 0u;
		try
		{
			return RefiiHostGetHeroDogs(out one, out two);
		}
		catch (EntryPointNotFoundException)
		{
			return 0u;
		}
	}

	public static uint GetMapTableWords(uint[] words)
	{
		if (words is null || words.Length == 0 || !IsGuestUp)
		{
			return 0u;
		}
		return RefiiHostGetFable3MapTable(words, (uint)words.Length);
	}

	public static uint GetReticle(uint player, uint slot, uint thing, float[] values, uint[] words) =>
		RefiiHostGetFable3Reticle(player, slot, thing, values, (uint)values.Length, words, (uint)words.Length);

	public static uint GetEmotionChoices(uint[] words, float[] values, byte[] text, uint maxChoices) =>
		RefiiHostGetFable3EmotionChoices(
			words, (uint)words.Length, values, (uint)values.Length, text, (uint)text.Length, maxChoices);

	[DllImport(Library)]
	private static extern uint RefiiHostGetHeroDogs(out uint one, out uint two);

	[DllImport(Library)]
	private static extern uint RefiiHostGetFable3MapTable([Out] uint[] words, uint capacity);

	[DllImport(Library)]
	private static extern uint RefiiHostGetFable3Reticle(uint player, uint slot, uint thing,
		[Out] float[] values, uint valueCapacity, [Out] uint[] words, uint wordCapacity);

	[DllImport(Library)]
	private static extern uint RefiiHostGetFable3EmotionChoices(
		[Out] uint[] words, uint wordCapacity, [Out] float[] values, uint valueCapacity,
		[Out] byte[] text, uint textCapacity, uint maxChoices);
}
