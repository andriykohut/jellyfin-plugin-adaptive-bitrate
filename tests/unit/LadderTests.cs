using Jellyfin.Plugin.AdaptiveBitrateStreaming;
using Xunit;

namespace UnitTests;

public class LadderTests
{
    [Fact]
    public void A_measured_speed_gets_levels_up_to_the_film_itself()
    {
        var levels = Ladder.Build(14_000_000, 5_123_457, null, 128_000);
        Assert.Equal(6, levels.Count);
        Assert.Equal(14_000_000, levels[0].VideoBitrate);
        Assert.Equal(700_000, levels[^1].VideoBitrate);
        Assert.All(levels.Zip(levels.Skip(1)), p => Assert.InRange((double)p.Second.VideoBitrate / p.First.VideoBitrate, 0.5, 0.65));
    }

    [Fact]
    public void A_speed_picked_by_hand_is_never_exceeded()
        => Assert.Equal(2_872_000, Ladder.Build(14_000_000, 3_000_000, null, 128_000)[0].VideoBitrate);

    /// <summary>Jellyfin lowers the video bitrate of the request to what the device can play, and those limits are round.</summary>
    [Fact]
    public void A_round_video_bitrate_is_a_limit_of_the_device()
        => Assert.Equal(8_000_000, Ladder.Build(14_000_000, 8_128_000, null, 128_000)[0].VideoBitrate);

    [Fact]
    public void A_bitrate_limit_is_never_exceeded()
        => Assert.Equal(7_872_000, Ladder.Build(14_000_000, 5_123_457, 8_000_000, 128_000)[0].VideoBitrate);

    [Theory]
    [InlineData(800_000, 5_123_457)]
    [InlineData(14_000_000, 720_000)]
    [InlineData(14_000_000, 420_000)]
    public void Too_little_room_for_two_levels(int film, int speed)
        => Assert.True(Ladder.Build(film, speed, null, 128_000).Count < 2);

    [Fact]
    public void At_the_films_own_bitrate_the_picture_keeps_its_size()
    {
        Assert.Equal(2160, Ladder.Build(4_000_000, 7_123_457, null, 128_000)[0].MaxHeight);
        Assert.Equal(720, Ladder.Build(4_000_000, 3_000_000, null, 128_000)[0].MaxHeight);
    }

    [Fact]
    public void The_picture_shrinks_with_the_bitrate()
    {
        var sizes = Ladder.Build(20_000_000, 9_123_457, null, 128_000).Select(l => l.MaxHeight).ToList();
        Assert.Equal(sizes.OrderDescending(), sizes);
        Assert.Equal((2160, 360), (sizes[0], sizes[^1]));
    }
}
