using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using GdUnit4;
using Refii.Host;
using static GdUnit4.Assertions;

namespace Refii.Tests;

[TestSuite]
public sealed class P4SeqlockedEntityDeltaStreamTests
{
    [TestCase]
    public void EntityDeltaAndAttachmentWireAbi_MatchP4Spec()
    {
        AssertThat(HostBridge.ExpectedAbiVersion).IsGreaterEqual(255);
        AssertThat(Marshal.SizeOf<HostBridge.EntityDelta>()).IsEqual(144);
        AssertThat(Marshal.SizeOf<HostBridge.AttachmentRecord>()).IsEqual(144);
        AssertThat(Marshal.SizeOf<HostBridge.EntityFrameHeader>()).IsEqual(40);
    }

    [TestCase]
    public void AttachmentRecord_ReadsNullTerminatedDummyNameAndGripMatrix()
    {
        var rec = new HostBridge.AttachmentRecord
        {
            ChildAddr = 0x10002000u,
            ParentAddr = 0x10001000u,
            DummyIndex = 3,
            Ticket = 42u,
            M0 = 1f,
            M5 = 2f,
            M10 = 3f,
            M15 = 1f,
        };

        byte[] nameBytes = Encoding.UTF8.GetBytes("DummyWeaponBack");
        Span<byte> nameSpan = MemoryMarshal.AsBytes(MemoryMarshal.CreateSpan(ref rec.Name0, 8));
        nameBytes.AsSpan().CopyTo(nameSpan);

        AssertThat(rec.ReadDummyName()).IsEqual("DummyWeaponBack");
        float[] mat = new float[16];
        rec.CopyGripMatrix(mat);
        AssertThat(mat[0]).IsEqual(1f);
        AssertThat(mat[5]).IsEqual(2f);
        AssertThat(mat[10]).IsEqual(3f);
        AssertThat(mat[15]).IsEqual(1f);
    }

    [TestCase]
    public void LegacyWalkAndStatedWordsAreDeleted_AndAttachmentGripsRetired()
    {
        string root = RepoSourceHelper.RepoRoot;
        AssertThat(File.Exists(Path.Combine(root, "Godot", "src", "host", "HostEntityWalk.cs"))).IsFalse();
        AssertThat(File.Exists(Path.Combine(root, "Godot", "src", "host", "HostStatedWords.cs"))).IsFalse();

        string attSrc = RepoSourceHelper.ReadGodotFile("src/Engine/entities/Engine_EntityAttachments.cs");
        string bridgeSrc = string.Concat(Array.ConvertAll(Directory.GetFiles(
            Path.Combine(root, "Godot", "src", "host"),
            "HostBridge*.cs"), File.ReadAllText));
        string gameSrc = RepoSourceHelper.ReadGodotPartials("src/game", "GameEntities");

        AssertThat(bridgeSrc.Contains("RefiiHostGetAttachmentGrips", StringComparison.Ordinal)).IsFalse();
        AssertThat(bridgeSrc.Contains("RefiiHostDrainEntityDeltas", StringComparison.Ordinal)).IsTrue();
        AssertThat(attSrc.Contains("GetAttachmentGrips", StringComparison.Ordinal)).IsFalse();
        AssertThat(attSrc.Contains("GetStatedAttachments", StringComparison.Ordinal)).IsTrue();
        AssertThat(gameSrc.Contains("ApplyEntityDeltaStream(", StringComparison.Ordinal)).IsTrue();
    }
}
