using Jellyfin.Plugin.AdaptiveBitrateStreaming;
using Microsoft.AspNetCore.Mvc.Abstractions;
using Microsoft.AspNetCore.Mvc.Controllers;
using Xunit;

namespace UnitTests;

public class CompatibilityTests
{
    private static List<ActionDescriptor> Jellyfin(string? without = null) => Compatibility.Expected
        .Select(e => (ActionDescriptor)new ControllerActionDescriptor
        {
            ControllerName = e.Controller,
            ActionName = e.Action,
            Parameters = e.Parameters.Where(p => p != without).Select(p => new ParameterDescriptor { Name = p }).ToList(),
        }).ToList();

    [Fact]
    public void Nothing_is_missing_when_jellyfin_looks_as_expected()
        => Assert.Empty(Compatibility.Missing(Jellyfin()));

    [Fact]
    public void Names_the_actions_that_lost_a_parameter()
    {
        var missing = Compatibility.Missing(Jellyfin(without: "playSessionId"));
        Assert.Contains(missing, m => m.Contains("GetMasterHlsVideoPlaylist", StringComparison.Ordinal) && m.Contains("playSessionId", StringComparison.Ordinal));
        Assert.Contains(missing, m => m.Contains("StopEncodingProcess", StringComparison.Ordinal));
    }

    [Fact]
    public void Names_the_actions_that_are_gone()
    {
        var actions = Jellyfin();
        actions.RemoveAll(a => ((ControllerActionDescriptor)a).ActionName == "GetHlsVideoSegment");
        Assert.Contains("GetHlsVideoSegment", Assert.Single(Compatibility.Missing(actions)), StringComparison.Ordinal);
    }
}
