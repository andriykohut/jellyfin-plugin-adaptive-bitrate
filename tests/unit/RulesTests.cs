using Jellyfin.Plugin.AdaptiveBitrateStreaming;
using Xunit;

namespace UnitTests;

public class RulesTests
{
    private static readonly Viewing Qualifies = new(
        App: "Jellyfin Web",
        AtHome: false,
        IsLive: false,
        MayTranscode: true,
        UsesHls: true,
        Speed: 20_123_457,
        Film: new Film(14_000_000, 14_400_000, false),
        ToneMapping: false,
        HardwareEncoding: true,
        TranscodedAnyway: false,
        ServerBusy: false);

    [Fact]
    public void Steps_in_for_an_outside_viewer_without_enough_headroom()
        => Assert.Null(Rules.ReasonToStayOut(Qualifies, new PluginConfiguration()));

    public static TheoryData<string, Viewing> DisqualifyingFacts => new()
    {
        { "at home", Qualifies with { AtHome = true } },
        { "live TV", Qualifies with { IsLive = true } },
        { "no transcoding rights", Qualifies with { MayTranscode = false } },
        { "not HLS", Qualifies with { UsesHls = false } },
        { "speed unknown", Qualifies with { Speed = null } },
        { "speed zero", Qualifies with { Speed = 0 } },
        { "film unknown", Qualifies with { Film = null } },
        { "bitrate unknown", Qualifies with { Film = new Film(0, 0, false) } },
        { "HDR without tone mapping", Qualifies with { Film = new Film(14_000_000, 14_400_000, true) } },
        { "software encoding would replace a copy", Qualifies with { HardwareEncoding = false } },
        { "server busy", Qualifies with { ServerBusy = true } },
    };

    [Theory]
    [MemberData(nameof(DisqualifyingFacts))]
    public void Stays_out_and_says_why(string because, Viewing viewing)
        => Assert.False(string.IsNullOrEmpty(Rules.ReasonToStayOut(viewing, new PluginConfiguration())), because);

    [Fact]
    public void Steps_in_for_hdr_when_tone_mapping_is_on()
        => Assert.Null(Rules.ReasonToStayOut(Qualifies with { Film = new Film(14_000_000, 14_400_000, true), ToneMapping = true }, new PluginConfiguration()));

    [Fact]
    public void Steps_in_on_software_encoding_when_the_film_is_transcoded_anyway()
        => Assert.Null(Rules.ReasonToStayOut(Qualifies with { HardwareEncoding = false, TranscodedAnyway = true }, new PluginConfiguration()));

    [Theory]
    [InlineData("Jellyfin Web")]
    [InlineData("Kodi, jellyfin web ")]
    public void Leaves_listed_apps_alone(string list)
        => Assert.NotNull(Rules.ReasonToStayOut(Qualifies, new PluginConfiguration { AppsToLeaveAlone = list }));

    [Theory]
    [InlineData("Kodi")]
    [InlineData("Web")]
    [InlineData(" , ")]
    public void Other_apps_on_the_list_change_nothing(string list)
        => Assert.Null(Rules.ReasonToStayOut(Qualifies, new PluginConfiguration { AppsToLeaveAlone = list }));

    [Theory]
    [InlineData(27_000_001, true)]
    [InlineData(28_800_000, false)]
    public void Headroom_counts_the_whole_film_bitrate(int speed, bool stepsIn)
        => Assert.Equal(stepsIn, Rules.ReasonToStayOut(Qualifies with { Speed = speed }, new PluginConfiguration()) is null);

    [Theory]
    [InlineData(14_000_000, true)]
    [InlineData(4_000_000, false)]
    public void Slowest_upload_decides_when_it_is_below_the_reported_speed(int filmBitrate, bool stepsIn)
    {
        var fast = Qualifies with { Speed = 600_123_457, Film = new Film(filmBitrate, filmBitrate, false) };
        Assert.Equal(stepsIn, Rules.ReasonToStayOut(fast, new PluginConfiguration { SlowestUploadMbps = 10 }) is null);
    }

    [Theory]
    [InlineData(900_000, false)]
    [InlineData(920_000, true)]
    public void A_film_too_small_for_two_levels_is_left_alone(int video, bool stepsIn)
    {
        var small = Qualifies with { Speed = 1_123_457, Film = new Film(video, video + 100_000, false) };
        Assert.Equal(stepsIn, Rules.ReasonToStayOut(small, new PluginConfiguration()) is null);
    }

    [Theory]
    [InlineData(3_000_000, true)]
    [InlineData(3_000_001, true)]
    [InlineData(3_000_002, true)]
    [InlineData(140_000_000, true)]
    [InlineData(720_000, true)]
    [InlineData(603_679_260, false)]
    [InlineData(5_123_457, false)]
    [InlineData(4_570_057, false)]
    public void Round_speeds_were_picked_by_hand(int speed, bool byHand)
        => Assert.Equal(byHand, Rules.PickedByHand(speed));

    [Fact]
    public void Nonsense_settings_become_the_nearest_valid_value()
    {
        var c = new PluginConfiguration { EncodesPerViewer = 0, EncodesPerServer = -1, Headroom = 0, SlowestUploadMbps = -5 }.Clamped();
        Assert.Equal((1, 1, 1d, 0d), (c.EncodesPerViewer, c.EncodesPerServer, c.Headroom, c.SlowestUploadMbps));
    }

    [Fact]
    public void Clamping_keeps_valid_settings()
    {
        var c = new PluginConfiguration { EncodesPerViewer = 3, EncodesPerServer = 9, Headroom = 1.5, SlowestUploadMbps = 12.5, AppsToLeaveAlone = "Kodi" }.Clamped();
        Assert.Equal((3, 9, 1.5, 12.5, "Kodi"), (c.EncodesPerViewer, c.EncodesPerServer, c.Headroom, c.SlowestUploadMbps, c.AppsToLeaveAlone));
    }

    [Fact]
    public void Headroom_that_is_not_a_number_becomes_the_default()
        => Assert.Equal(2, new PluginConfiguration { Headroom = double.NaN }.Clamped().Headroom);
}
