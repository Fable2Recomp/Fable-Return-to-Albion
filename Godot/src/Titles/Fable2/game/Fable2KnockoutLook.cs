namespace Refii.Titles.Fable2;

using Refii.Core;
using Refii.Host;
using Refii.Lighting;

/// <summary>
/// THE KNOCKOUT LOOK IS ITS PLAYER'S HALF (C-A2). The shipped look is hero one's alone: gameflow.lua's
/// <c>Hero_DeathTracker</c> (QuestManager.HeroEntity) calls
/// <c>EnvironmentTheme.BlendToEnvironmentTheme("EnvThemeNewCombatFailure", 1, 1)</c> at the knockout and
/// <c>(…, 0, 1)</c> before the revive — the only two calls of that theme in the shipped scripts — and the
/// binding takes no entity (TU1 <c>LuaAPI_BlendToEnvironmentTheme</c> 0x8254B950 / disc 0x82421D60 →
/// <c>lhEnvironmentThemeManager_BlendToTheme</c> 0x82549B80 / 0x824202C0, the record by the name's FNV-1
/// at 0x82549D58 / 0x82420498). So on split that guest layer is player one's view's. Player two's look is a
/// Refii rule (CoopHeroLua, <see cref="PlayerTwoKey"/>): the same theme in player two's view, at the same
/// blend time, never in the guest's list.
/// </summary>
internal static class Fable2KnockoutLook
{
    /// <summary>The theme Hero_DeathTracker blends.</summary>
    public const string Theme = "EnvThemeNewCombatFailure";

    /// <summary>The tracker's blend time, in and out (its third argument).</summary>
    public const float BlendSeconds = 1f;

    /// <summary>Published by CoopHeroLua: 1 while hero two's knockout look stands, else 0.</summary>
    public const string PlayerTwoKey = "refii.knockout_look.2";

    private static readonly uint Record = Engine_GameHash.Fnv1(Theme);

    /// <summary>Hero one's blend to view 0, hero two's stated look to view 1; every frame.</summary>
    public static void Drive()
    {
        Engine_PostFxViewThemes.OwnGuestLayer(Record, 0);
        bool two = CoopSession.LocalCoop && HostBridge.TryGetModValue(PlayerTwoKey, out float stated) && stated > 0f;
        Engine_PostFxViewThemes.State(1, Record, two ? 1f : 0f, BlendSeconds);
    }
}
