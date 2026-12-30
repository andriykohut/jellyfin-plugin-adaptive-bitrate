using Jellyfin.Plugin.AdaptiveBitrateStreaming;
using MediaBrowser.Model.Dlna;
using Xunit;

namespace UnitTests;

public class ReportedSpeedTests
{
    [Fact]
    public void The_address_wins_over_the_body_and_the_body_over_the_profile()
    {
        var profile = new DeviceProfile { MaxStreamingBitrate = 3 };
        Assert.Equal(1, ViewingReader.ReportedSpeed(1, 2, profile));
        Assert.Equal(2, ViewingReader.ReportedSpeed(null, 2, profile));
        Assert.Equal(3, ViewingReader.ReportedSpeed(null, null, profile));
    }

    [Fact]
    public void The_value_jellyfin_fills_in_is_not_a_report()
    {
        Assert.Null(ViewingReader.ReportedSpeed(null, null, new DeviceProfile()));
        Assert.Null(ViewingReader.ReportedSpeed(null, null, null));
    }
}
