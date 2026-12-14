namespace Refii.Ui;

/// <summary>
/// When a UI SubViewport that idles while it has nothing to show must still render.
/// </summary>
/// <remarks>
/// AN IDLE VIEWPORT KEEPS ITS LAST PICTURE (SubViewport.UpdateMode.Disabled), and the container over
/// it keeps drawing that picture. Idled in the same frame its content went, the picture kept is the
/// last one WITH the content. So the viewport renders at least once at startup (and after every
/// size change) to execute its transparent clear pass, while there is content, and ONCE MORE after
/// content leaves: the picture it keeps is an empty one. While held idle from outside (the loading
/// cover is above it) nothing renders and any owed clear or empty frame stands, so the first frame
/// after the hold renders what is there then. For a viewport whose container cannot simply be
/// hidden with it.
/// </remarks>
public sealed class Engine_UiViewportIdle
{
	/// <summary>Whether the frame the viewport last rendered held content.</summary>
	private bool _drewContent;

	/// <summary>True until the viewport executes at least one transparent clear pass at its current size.</summary>
	private bool _needsClear = true;

	/// <summary>Dimensions at which the last clear or draw occurred.</summary>
	private Godot.Vector2I? _clearedSize;

	/// <summary>Forces a single clear pass on the next unheld frame.</summary>
	public void Invalidate()
	{
		_needsClear = true;
		_clearedSize = null;
	}

	/// <summary>
	/// Whether the viewport renders this frame: <paramref name="held"/> idles it whatever it shows,
	/// <paramref name="content"/> is whether there is anything to draw now.
	/// </summary>
	public bool Renders(bool held, bool content)
	{
		bool renders = !held && (content || _drewContent || _needsClear);
		if (renders)
		{
			_drewContent = content;
			_needsClear = false;
		}

		return renders;
	}

	/// <summary>
	/// Size-aware overload of <see cref="Renders(bool, bool)"/> that also ensures a transparent
	/// clear pass executes after startup and after every non-zero size change.
	/// </summary>
	public bool Renders(bool held, bool content, Godot.Vector2I viewportSize)
	{
		if (viewportSize.X <= 0 || viewportSize.Y <= 0)
		{
			return false;
		}

		if (_clearedSize != viewportSize)
		{
			_needsClear = true;
		}

		bool renders = Renders(held, content);
		if (renders)
		{
			_clearedSize = viewportSize;
		}

		return renders;
	}
}
