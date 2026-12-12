using GdUnit4;
using Refii.Core;
using Refii.Textures;
using static GdUnit4.Assertions;

namespace Refii.Tests;

/// <summary>Checks the movie player's use of the shared texture validation policy.</summary>
[TestSuite]
public sealed class GameVideoTextureTests
{
    /// <summary>Movie planes must follow the same thread rules as other texture uploads.</summary>
    [TestCase]
    public void MoviePlaybackUsesTheUploadPolicy()
    {
        string source = RepoSourceHelper.ReadGodotFile("src/game/GameVideo.cs");
        AssertThat(source).Contains("verifyRdBacking: Refii.Textures.Engine_TextureUpload.VerifyRdBackingOnCallerThread");
        AssertThat(Engine_TextureUpload.ShouldVerifyRdBackingSynchronously(
            isD3D12: false, isSeparateRenderThread: true, isOnRenderThread: false)).IsFalse();
    }

    /// <summary>Skipping the backing query must still stop playback on a missing canvas texture.</summary>
    [TestCase]
    public void InvalidVideoPlaneStillTriggersDeviceLoss()
    {
        Engine_RdHealth.Reset();
        try
        {
            AssertThat(Engine_RdHealth.CheckTextureValid(default, "GameVideo.AdvanceVideo.luma",
                verifyRdBacking: Engine_TextureUpload.VerifyRdBackingOnCallerThread)).IsFalse();
            AssertThat(Engine_RdHealth.IsDeviceLost).IsTrue();
        }
        finally
        {
            Engine_RdHealth.Reset();
        }
    }
}
