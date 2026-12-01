using System;
using Godot;
using Refii.Core;

namespace Refii.Renderer.Mobile;

/// <summary>
/// <c>android_near_fog</c> (on by default): under the modern lighting model keeps the
/// atmosphere's fog near the camera, which the surface shaders would otherwise take out for Godot's
/// volumetric fog to put back, when the active renderer draws no volumetric fog.
/// </summary>
public static class MobileNearFog
{
	public const string Key = "android_near_fog";

	/// <summary>The density the surface shaders cancel: <paramref name="density"/>, or 0 when the renderer draws no volumetric fog.</summary>
	public static float Published(float density)
	{
		if (density <= 0f) return density;
		return Published(density, Keep, RendererDrawsVolumetricFog);
	}

	/// <summary><see cref="Published(float)"/> with the state given. Pure.</summary>
	public static float Published(float density, bool keepNearFog, bool rendererDrawsVolumetricFog) =>
		keepNearFog && !rendererDrawsVolumetricFog ? 0f : density;

	/// <summary>Whether a rendering method draws Godot's volumetric fog: Forward+ only. Pure.</summary>
	public static bool DrawsVolumetricFog(string renderingMethod) =>
		string.Equals(renderingMethod, "forward_plus", StringComparison.Ordinal);

	private static bool? _draws;

	private static bool RendererDrawsVolumetricFog =>
		_draws ??= Engine_AppRoot.IsTestHost || DrawsVolumetricFog(RenderingServer.GetCurrentRenderingMethod());

	private static int _generation = int.MinValue;
	private static bool _keep = true;

	private static bool Keep
	{
		get
		{
			int generation = Engine_Switches.Generation;
			if (generation == _generation) return _keep;
			try
			{
				_keep = Engine_RefiiConfig.Bool(Engine_RefiiConfig.Read(out _), Key, true);
			}
			catch (Exception)
			{
				_keep = true;
			}

			_generation = Engine_Switches.Generation;
			return _keep;
		}
	}
}
