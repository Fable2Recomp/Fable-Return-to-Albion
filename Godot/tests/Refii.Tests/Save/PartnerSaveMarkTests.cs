namespace Refii.Tests.Save;

using System;
using System.Text;
using GdUnit4;
using static GdUnit4.Assertions;
using Refii.Save;

/// <summary>
/// The couch partner's save mark in Refii's sidecar: written only when true, read back, and in the form the
/// shadow content layer looks for while player one's continue lists saves (content_manager.cpp
/// IsPartnerSave). Nothing of it is in the game's own files.
/// </summary>
[TestSuite]
public class PartnerSaveMarkTests
{
	[TestCase]
	public void AMarkedSaveSaysSoAndReadsBack()
	{
		var sidecar = new SaveSidecar { Refii = new SaveSidecar.RefiiLayer { PartnerSave = true } };
		string json = Encoding.UTF8.GetString(sidecar.ToJson());
		AssertThat(json.Contains("\"" + SaveSidecar.PartnerSaveKey + "\": true", StringComparison.Ordinal)).IsTrue();
		AssertThat(SaveSidecar.Parse(sidecar.ToJson()).Refii!.PartnerSave).IsTrue();
	}

	[TestCase]
	public void AnUnmarkedSaveHasNoMark()
	{
		var sidecar = new SaveSidecar { Refii = new SaveSidecar.RefiiLayer() };
		string json = Encoding.UTF8.GetString(sidecar.ToJson());
		AssertThat(json.Contains(SaveSidecar.PartnerSaveKey, StringComparison.Ordinal)).IsFalse();
		AssertThat(SaveSidecar.Parse(sidecar.ToJson()).Refii!.PartnerSave).IsFalse();
		AssertThat(SaveSidecar.Parse(Encoding.UTF8.GetBytes("{\"refii\":{\"partner_save\":false}}")).Refii!.PartnerSave).IsFalse();
	}

	[TestCase]
	public void TheContentLayerLooksForTheSameKey()
	{
		string layer = RepoSourceHelper.ReadRepoFile("rexglue-net/shadow/rexglue-sdk/src/system/xam/content_manager.cpp");
		AssertThat(layer.Contains("\"\\\"" + SaveSidecar.PartnerSaveKey + "\\\"\"", StringComparison.Ordinal)).IsTrue();
		AssertThat(layer.Contains("package_root / file_info.name", StringComparison.Ordinal)).IsTrue();
		AssertThat(layer.Contains("\"" + SaveSidecar.FileName + "\"", StringComparison.Ordinal)).IsTrue();
	}
}
