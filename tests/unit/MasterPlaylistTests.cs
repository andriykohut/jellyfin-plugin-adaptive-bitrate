using Jellyfin.Plugin.AdaptiveBitrateStreaming;
using Xunit;

namespace UnitTests;

public class MasterPlaylistTests
{
    private const string Original = """
        #EXTM3U
        #EXT-X-MEDIA:TYPE=SUBTITLES,GROUP-ID="subs",NAME="English",URI="subs.m3u8"
        #EXT-X-STREAM-INF:BANDWIDTH=14500000,AVERAGE-BANDWIDTH=14500000,SUBTITLES="subs"
        main.m3u8?original
        #EXT-X-IMAGE-STREAM-INF:BANDWIDTH=1000,URI="Trickplay/320/tiles.m3u8"
        """;

    private static string Level(int bandwidth) => $"#EXTM3U\n#EXT-X-STREAM-INF:BANDWIDTH={bandwidth}\nmain.m3u8?{bandwidth}\n";

    private static List<string> Lines(int speed) => MasterPlaylist.Join(Original, [Level(9_000_000), Level(5_000_000), Level(1_000_000)], speed)
        .Split('\n', StringSplitOptions.RemoveEmptyEntries).ToList();

    [Fact]
    public void Levels_replace_jellyfins_variant_and_everything_else_stays()
    {
        var lines = Lines(20_000_000);
        Assert.Equal("#EXTM3U", lines[0]);
        Assert.StartsWith("#EXT-X-MEDIA", lines[1]);
        Assert.StartsWith("#EXT-X-IMAGE-STREAM-INF", lines[^1]);
        Assert.DoesNotContain("main.m3u8?original", lines);
        Assert.Equal(3, lines.Count(l => l.StartsWith("#EXT-X-STREAM-INF:", StringComparison.Ordinal)));
    }

    [Theory]
    [InlineData(20_000_000, "9000000,5000000,1000000")]
    [InlineData(6_000_000, "5000000,9000000,1000000")]
    [InlineData(500_000, "1000000,9000000,5000000")]
    public void The_first_level_is_the_best_one_that_fits_the_speed(int speed, string order)
        => Assert.Equal(order, string.Join(',', Lines(speed).Where(l => l.StartsWith("main", StringComparison.Ordinal)).Select(l => l.Split('?')[1])));

    [Fact]
    public void A_level_without_a_stream_is_refused()
        => Assert.Throws<FormatException>(() => MasterPlaylist.Join(Original, [Level(9_000_000), "#EXTM3U\n"], 1_000_000));

    [Fact]
    public void Windows_line_endings_are_understood()
        => Assert.Contains("main.m3u8?1", MasterPlaylist.Join("#EXTM3U\r\n#EXT-X-STREAM-INF:BANDWIDTH=5\r\nmain.m3u8?x\r\n", ["#EXT-X-STREAM-INF:BANDWIDTH=1\r\nmain.m3u8?1\r\n"], 1).Split('\n'));
}
