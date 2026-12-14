namespace Refii.Tests.Lighting;

using System;
using System.Collections.Generic;
using GdUnit4;
using Refii.Level;
using Refii.Lighting;
using static GdUnit4.Assertions;

/// <summary>
/// ONE PLAYER'S LOOK IN THAT PLAYER'S VIEW (C-A2, Engine_PostFxViewThemes). A guest script-blend record owned by
/// a view is composed into that view only; a stated layer of a view moves to its target over its time and is
/// that view's alone; nothing stated publishes one theme for every view, as before. Pure, plus source checks of
/// the composer and the two title statements.
/// </summary>
[TestSuite]
public class PostFxViewThemesTests
{
	private const uint Look = 0x1234ABCDu;

	[TestCase]
	public void AnOwnedGuestLayerIsComposedByItsViewOnly()
	{
		Engine_PostFxViewThemes.Reset();
		try
		{
			AssertThat(Engine_PostFxViewThemes.Composes(0, Look)).IsTrue();
			AssertThat(Engine_PostFxViewThemes.Composes(1, Look)).IsTrue();
			Engine_PostFxViewThemes.OwnGuestLayer(Look, 0);
			AssertThat(Engine_PostFxViewThemes.OwnerOf(Look)).IsEqual(0);
			AssertThat(Engine_PostFxViewThemes.Composes(0, Look)).IsTrue();
			AssertThat(Engine_PostFxViewThemes.Composes(1, Look)).IsFalse();
			AssertThat(Engine_PostFxViewThemes.Composes(1, Look + 1)).IsTrue();
		}
		finally
		{
			Engine_PostFxViewThemes.Reset();
		}
	}

	[TestCase]
	public void AStatedLayerBlendsInAndOutOverItsTimeInItsViewOnly()
	{
		Engine_PostFxViewThemes.Reset();
		try
		{
			var layers = new List<(uint Record, float Weight)>();
			Engine_PostFxViewThemes.Advance(10.0);
			Engine_PostFxViewThemes.State(1, Look, 1f, 1f);
			AssertThat(Engine_PostFxViewThemes.HasLayers(1)).IsFalse();
			Engine_PostFxViewThemes.Advance(10.5);
			Engine_PostFxViewThemes.Layers(1, layers);
			AssertThat(layers.Count).IsEqual(1);
			AssertThat(layers[0].Weight).IsEqualApprox(0.5f, 0.0001f);
			AssertThat(Engine_PostFxViewThemes.HasLayers(0)).IsFalse();

			// Re-stated every frame with the same target: the pace holds.
			Engine_PostFxViewThemes.State(1, Look, 1f, 1f);
			Engine_PostFxViewThemes.Advance(11.0);
			Engine_PostFxViewThemes.Layers(1, layers);
			AssertThat(layers[0].Weight).IsEqualApprox(1f, 0.0001f);

			Engine_PostFxViewThemes.State(1, Look, 0f, 1f);
			Engine_PostFxViewThemes.Advance(11.25);
			Engine_PostFxViewThemes.Layers(1, layers);
			AssertThat(layers[0].Weight).IsEqualApprox(0.75f, 0.0001f);
			Engine_PostFxViewThemes.Advance(13.0);
			AssertThat(Engine_PostFxViewThemes.HasLayers(1)).IsFalse();
		}
		finally
		{
			Engine_PostFxViewThemes.Reset();
		}
	}

	[TestCase]
	public void NothingStatedIsOneThemeForEveryView()
	{
		var theme = new ToneMapTheme { HasAny = true };
		Array.Copy(ToneMapTheme.Defaults, theme.V, ToneMapTheme.ParamCount);
		var grey = new ToneMapTheme { HasAny = true };
		Array.Copy(ToneMapTheme.Defaults, grey.V, ToneMapTheme.ParamCount);
		grey.V[(int)ToneMapParam.Saturation] = -1f;
		var shared = new Engine_PostFxModel.Derived();
		var view = new Engine_PostFxModel.Derived();
		try
		{
			Engine_PostFxParams.Publish(theme, null, null, null);
			Engine_PostFxParams.PublishViews(null);
			Engine_PostFxParams.Snapshot(shared);
			Engine_PostFxParams.Snapshot(view, 1);
			AssertThat(view.Saturation).IsEqual(shared.Saturation);

			Engine_PostFxParams.PublishViews(new ToneMapTheme?[] { null, grey });
			Engine_PostFxParams.Snapshot(view, 1);
			AssertThat(view.Saturation).IsEqual(-1f);
			Engine_PostFxParams.Snapshot(view, 0);
			AssertThat(view.Saturation).IsEqual(shared.Saturation);
		}
		finally
		{
			Engine_PostFxParams.PublishViews(null);
			Engine_PostFxParams.Publish(null, null, null, null);
		}
	}

	[TestCase]
	public void TheComposerPublishesTheViewsBesideTheOneTheme()
	{
		string node = Refii.Tests.RepoSourceHelper.ReadGodotPartials("src/Engine/level/environment", "Engine_SkyEnvironmentNode");
		AssertThat(node.Contains("Engine_PostFxParams.PublishViews(ViewThemes(live ?? _toneMapTheme, live is not null));", StringComparison.Ordinal)).IsTrue();
		AssertThat(node.Contains("if (baseTheme is null || !GuestOverrideActive || !Refii.Core.Engine_Views.Split)", StringComparison.Ordinal)).IsTrue();
		string layers = Refii.Tests.RepoSourceHelper.ReadGodotFile("src/Engine/Lighting/Engine_PostFxEffect.Layers.cs");
		AssertThat(layers.Contains("Engine_PostFxParams.Snapshot(_derived, View);", StringComparison.Ordinal)).IsTrue();
	}

	[TestCase]
	public void HeroOnesBlendIsViewZerosAndHeroTwosIsAStatedViewOneLayer()
	{
		string look = Refii.Tests.RepoSourceHelper.ReadGodotFile("src/Titles/Fable2/game/Fable2KnockoutLook.cs");
		AssertThat(look.Contains("public const string Theme = \"EnvThemeNewCombatFailure\";", StringComparison.Ordinal)).IsTrue();
		AssertThat(look.Contains("Engine_PostFxViewThemes.OwnGuestLayer(Record, 0);", StringComparison.Ordinal)).IsTrue();
		AssertThat(look.Contains("Engine_PostFxViewThemes.State(1, Record, two ? 1f : 0f, BlendSeconds);", StringComparison.Ordinal)).IsTrue();
		AssertThat(Refii.Core.Engine_GameHash.Fnv1("EnvThemeNewCombatFailure")).IsNotEqual(0u);

		string lua = Refii.Tests.RepoSourceHelper.ReadGodotFile("src/Titles/Fable2/host/CoopHeroLua.cs");
		AssertThat(lua.Contains("C.KnockoutLookKey = \"refii.knockout_look.2\"", StringComparison.Ordinal)).IsTrue();
		AssertThat(lua.Contains("MessageEvents.IsMessageSentTo(EMessageEventType.MESSAGE_EVENT_KILLED, two, C.KnockoutLast)", StringComparison.Ordinal)).IsTrue();
		AssertThat(lua.Contains("if C.KnockoutHero ~= nil and message.to == C.KnockoutHero and C.KnockoutLook ~= nil then", StringComparison.Ordinal)).IsTrue();
	}
}
