using Jellyfin.Plugin.AdaptiveBitrateStreaming;
using Xunit;

namespace UnitTests;

public class LevelIdTests
{
    [Fact]
    public void Contains_the_playback_and_the_bitrate()
    {
        Assert.Equal("abc-abr2872", LevelId.Make("abc", 2_872_000));
        Assert.True(LevelId.TryParse("abc-abr2872", out var playback));
        Assert.Equal("abc", playback);
    }

    [Theory]
    [InlineData("abc")]
    [InlineData("")]
    [InlineData(null)]
    [InlineData("-abr2872")]
    [InlineData("abc-abr")]
    [InlineData("abc-abrx1")]
    public void Other_ids_are_not_levels(string? id)
        => Assert.False(LevelId.TryParse(id, out _));
}
