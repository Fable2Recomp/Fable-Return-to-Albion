using System.Collections.Generic;
using Refii.Core;

namespace Refii.Ui;

/// <summary>
/// Rewrites host-only menu labels that refer to a desktop when running on a mobile/handheld
/// OS without a desktop shell. Each title supplies its own overrides via
/// <see cref="Engine_TitleGame.MobileHostLabels"/>.
/// </summary>
public static class Engine_UiHostLabels
{
    /// <summary>A title with no host-label overrides.</summary>
    public static readonly IReadOnlyDictionary<string, string> None = new Dictionary<string, string>();

    /// <summary>Returns the host-appropriate display text for an unresolved literal label <paramref name="tag"/>.</summary>
    public static string Resolve(string tag) =>
        Resolve(tag, Engine_Platform.IsMobileOs, Engine_TitleGame.Active);

    /// <summary>Returns the host-appropriate display text for <paramref name="tag"/> on the given shell and title.</summary>
    internal static string Resolve(string tag, bool mobileShell, Engine_Title title) =>
        Resolve(tag, mobileShell, Engine_TitleGame.For(title));

    /// <summary>Returns the host-appropriate display text for <paramref name="tag"/> on the given shell and title game.</summary>
    internal static string Resolve(string tag, bool mobileShell, Engine_TitleGame titleGame) =>
        mobileShell && titleGame.MobileHostLabels.TryGetValue(tag, out string? label) ? label : tag;
}
