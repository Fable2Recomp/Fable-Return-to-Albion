using System.Collections.Generic;
using Godot;
using Refii.Lighting;

namespace Refii.Level;

/// <summary>
/// EACH VIEW'S OWN TONE MAP, when a look is one player's (Engine_PostFxViewThemes). A view's theme is the
/// one <see cref="WithGuestThemes"/> composes with two changes: the guest's script-blend list loses the
/// records another view owns, and gains this view's own layers, folded in that same group (the place
/// the guest's own blend of the look would have). The stack follows as before. Under a base the guest
/// has already folded (the classic renderer's theme block) or env themes, nothing can be taken out, and a
/// view only gains its own layers over the one theme.
/// </summary>
public partial class Engine_SkyEnvironmentNode
{
    private readonly ToneMapTheme?[] _viewThemes = new ToneMapTheme?[Engine_PostFxViewThemes.Views];

    private readonly ToneMapTheme[] _viewScripted = { new(), new() };

    private readonly ToneMapTheme[] _viewStacked = { new(), new() };

    private readonly ToneMapTheme[] _viewWorld = { new(), new() };

    private readonly List<Refii.Host.HostBridge.GuestThemeLayer> _viewBlendLayers = new();

    private readonly List<(uint Record, float Weight)> _viewOwnLayers = new();

    /// <summary>
    /// The views' own themes for <see cref="Engine_PostFxParams.PublishViews"/>, or null: one theme for
    /// every view (not split, or nothing one view's is standing).
    /// </summary>
    private IReadOnlyList<ToneMapTheme?>? ViewThemes(ToneMapTheme? baseTheme, bool baseIsGuestFolded)
    {
        Engine_PostFxViewThemes.Advance(Time.GetTicksMsec() / 1000.0);
        if (baseTheme is null || !GuestOverrideActive || !Refii.Core.Engine_Views.Split)
        {
            return null;
        }

        bool separable = !baseIsGuestFolded && !_guestIsEnvThemes;
        bool differ = false;
        if (separable)
        {
            RefreshGuestLayers();
            foreach (Refii.Host.HostBridge.GuestThemeLayer layer in _guestBlendLayers)
            {
                if (layer.Weight > 0f && Engine_PostFxViewThemes.OwnerOf(layer.RecordHash) >= 0)
                {
                    differ = true;
                    break;
                }
            }
        }

        for (int view = 0; view < Engine_PostFxViewThemes.Views && !differ; view++)
        {
            differ = Engine_PostFxViewThemes.HasLayers(view);
        }

        if (!differ)
        {
            return null;
        }

        for (int view = 0; view < Engine_PostFxViewThemes.Views; view++)
        {
            _viewThemes[view] = separable ? SeparateView(baseTheme, view) : OverView(baseTheme, baseIsGuestFolded, view);
        }

        return _viewThemes;
    }

    /// <summary>The base, the guest's script blends this view composes plus its own layers as one group,
    /// then the stack.</summary>
    private ToneMapTheme SeparateView(ToneMapTheme baseTheme, int view)
    {
        _viewBlendLayers.Clear();
        foreach (Refii.Host.HostBridge.GuestThemeLayer layer in _guestBlendLayers)
        {
            if (Engine_PostFxViewThemes.Composes(view, layer.RecordHash))
            {
                _viewBlendLayers.Add(layer);
            }
        }

        Engine_PostFxViewThemes.Layers(view, _viewOwnLayers);
        foreach ((uint record, float weight) in _viewOwnLayers)
        {
            _viewBlendLayers.Add(new Refii.Host.HostBridge.GuestThemeLayer(record, weight, weight));
        }

        ToneMapTheme scripted = ComposeGuestToneLayer(baseTheme, _viewBlendLayers, _viewScripted[view]);
        return ComposeGuestToneLayer(scripted, _guestStackLayers, _viewStacked[view]);
    }

    /// <summary>The one theme with this view's own layers folded over it as one group.</summary>
    private ToneMapTheme OverView(ToneMapTheme baseTheme, bool baseIsGuestFolded, int view)
    {
        ToneMapTheme world = baseTheme;
        if (!baseIsGuestFolded && _guestIsEnvThemes)
        {
            RefreshGuestLayers();
            world = ComposeGuestToneStack(baseTheme, _guestStackLayers, _viewWorld[view]);
        }

        Engine_PostFxViewThemes.Layers(view, _viewOwnLayers);
        _viewBlendLayers.Clear();
        foreach ((uint record, float weight) in _viewOwnLayers)
        {
            _viewBlendLayers.Add(new Refii.Host.HostBridge.GuestThemeLayer(record, weight, weight));
        }

        return ComposeGuestToneLayer(world, _viewBlendLayers, _viewScripted[view]);
    }
}
