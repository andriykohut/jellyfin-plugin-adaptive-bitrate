using Microsoft.AspNetCore.Mvc.Abstractions;
using Microsoft.AspNetCore.Mvc.Controllers;
using Microsoft.AspNetCore.Mvc.Infrastructure;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.AdaptiveBitrateStreaming;

/// <summary>
/// Checks at startup that the parts of Jellyfin the plugin builds on look as expected. They are not a public interface, so a
/// new Jellyfin version may change them; the plugin then does nothing.
/// </summary>
/// <param name="actions">Jellyfin's list of actions.</param>
/// <param name="logger">Jellyfin's log.</param>
public sealed class Compatibility(IActionDescriptorCollectionProvider actions, ILogger<Compatibility> logger) : IHostedService
{
    /// <summary>The actions the plugin builds on, with the parameters it reads or changes.</summary>
    public static readonly IReadOnlyList<(string Controller, string Action, string[] Parameters)> Expected =
    [
        ("MediaInfo", "GetPostedPlaybackInfo", ["itemId", "mediaSourceId", "maxStreamingBitrate", "liveStreamId", "enableDirectPlay", "playbackInfoDto"]),
        ("DynamicHls", "GetMasterHlsVideoPlaylist", ["itemId", "mediaSourceId", "playSessionId", "liveStreamId", "videoBitRate", "audioBitRate", "maxWidth", "maxHeight", "width", "height", "allowVideoStreamCopy", "allowAudioStreamCopy", "enableAdaptiveBitrateStreaming", "enableTrickplay", "transcodeReasons"]),
        ("DynamicHls", "GetVariantHlsVideoPlaylist", ["playSessionId"]),
        ("DynamicHls", "GetHlsVideoSegment", ["itemId", "playSessionId", "segmentId", "runtimeTicks", "actualSegmentLengthTicks"]),
        ("Playstate", "ReportPlaybackStart", ["playbackStartInfo"]),
        ("Playstate", "ReportPlaybackProgress", ["playbackProgressInfo"]),
        ("Playstate", "PingPlaybackSession", ["playSessionId"]),
        ("Playstate", "ReportPlaybackStopped", ["playbackStopInfo"]),
        ("HlsSegment", "StopEncodingProcess", ["playSessionId"]),
    ];

    /// <summary>Gets a value indicating whether the plugin can work with this Jellyfin version.</summary>
    public bool Ok { get; private set; }

    /// <summary>Compares Jellyfin's actions with the expected ones.</summary>
    /// <param name="actions">Jellyfin's actions.</param>
    /// <returns>One description per action that is gone or lacks a parameter.</returns>
    public static IReadOnlyList<string> Missing(IEnumerable<ActionDescriptor> actions)
    {
        var found = actions.OfType<ControllerActionDescriptor>().ToLookup(a => (a.ControllerName, a.ActionName), a => a.Parameters.Select(p => p.Name).ToHashSet());
        var missing = new List<string>();
        foreach (var (controller, action, parameters) in Expected)
        {
            var variants = found[(controller, action)].ToList();
            var lost = parameters.Where(p => !variants.TrueForAll(v => v.Contains(p))).ToList();
            if (variants.Count == 0)
            {
                missing.Add($"{controller}.{action}");
            }
            else if (lost.Count > 0)
            {
                missing.Add($"{controller}.{action}({string.Join(", ", lost)})");
            }
        }

        return missing;
    }

    /// <inheritdoc />
    public Task StartAsync(CancellationToken cancellationToken)
    {
        var missing = Missing(actions.ActionDescriptors.Items);
        Ok = missing.Count == 0;
        if (!Ok)
        {
            logger.LogWarning("This Jellyfin version is not supported, playback is left alone. Missing: {Missing}", string.Join("; ", missing));
        }

        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}
