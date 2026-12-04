//-----------------------------------------------------------------------------
// Filename: AgentAvatarTests.cs
//
// Description: Unit tests for AgentAvatar's --avatar name resolution: the named
// faces, model files, and the wav2lip default falling back to max when it cannot
// run on this machine.
//
// Author(s):
// Aaron Clauson (aaron@sipsorcery.com)
//
// History:
// 25 Oct 2026	Aaron Clauson	Created, Wexford, Ireland.
// 04 Dec 2026  Aaron Clauson   The cartoon, meter and model file avatars.
//
// License:
// BSD 3-Clause "New" or "Revised" License, see included LICENSE.md file.
//-----------------------------------------------------------------------------

using Microsoft.Extensions.Logging.Abstractions;
using SIPSorcery.Cli.Commands.Bridge;
using SIPSorcery.Cli.Commands.Route;
using Xunit;

namespace SIPSorcery.Cli.UnitTest;

[Trait("Category", "unit")]
public class AgentAvatarTests
{
    private static bool Wav2LipCanRun => AgentAvatar.Wav2LipUnavailableReason() == null;

    [Theory]
    [InlineData("max")]
    [InlineData("MAX")]
    [InlineData(" max ")]
    public void Max_resolves_to_the_cartoon(string requested)
    {
        Assert.Equal(AgentAvatar.MAX, AgentAvatar.Resolve(requested, NullLogger.Instance));
    }

    [Theory]
    [InlineData("cartoon", AgentAvatar.CARTOON)]
    [InlineData("Meter", AgentAvatar.METER)]
    public void Library_avatars_resolve_by_name(string requested, string expected)
    {
        Assert.Equal(expected, AgentAvatar.Resolve(requested, NullLogger.Instance));
    }

    [Fact]
    public void Unknown_avatar_is_an_error()
    {
        var ex = Assert.Throws<EdgeException>(() => AgentAvatar.Resolve("bogus", NullLogger.Instance));
        Assert.Contains("Unknown avatar", ex.Message);
    }

    [Fact]
    public void Missing_model_file_is_an_error()
    {
        string path = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"), "nobody.vrm");

        var ex = Assert.Throws<EdgeException>(() => AgentAvatar.Resolve(path, NullLogger.Instance));
        Assert.Contains("not found", ex.Message);
    }

    [Fact]
    public void Model_file_resolves_to_its_path()
    {
        string path = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N") + ".GLB");
        File.WriteAllBytes(path, Array.Empty<byte>());
        try
        {
            Assert.Equal(path, AgentAvatar.Resolve($" {path} ", NullLogger.Instance));
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void Default_is_wav2lip_when_it_can_run_else_max()
    {
        string expected = Wav2LipCanRun ? AgentAvatar.WAV2LIP : AgentAvatar.MAX;

        Assert.Equal(expected, AgentAvatar.Resolve(AgentAvatar.DEFAULT, NullLogger.Instance));
    }

    [Fact]
    public void Explicit_wav2lip_does_not_fall_back()
    {
        if (Wav2LipCanRun)
        {
            Assert.Equal(AgentAvatar.WAV2LIP, AgentAvatar.Resolve("wav2lip", NullLogger.Instance));
        }
        else
        {
            var ex = Assert.Throws<EdgeException>(() => AgentAvatar.Resolve("wav2lip", NullLogger.Instance));
            Assert.Contains("--avatar max", ex.Message);
        }
    }
}
