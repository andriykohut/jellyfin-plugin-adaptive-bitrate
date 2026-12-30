using MediaBrowser.Model.Session;
using Microsoft.AspNetCore.Mvc.Controllers;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.AdaptiveBitrateStreaming;

/// <summary>
/// Connects what apps report to the level being watched. Apps only know the play session ID Jellyfin gave them, which has no
/// encode of its own: without the level's ID, Jellyfin would give up on the encode during a pause and show the viewer as
/// playing the original file.
/// </summary>
/// <param name="compatibility">Whether this Jellyfin version is supported.</param>
/// <param name="playbacks">Knows the levels.</param>
/// <param name="logger">Jellyfin's log.</param>
public sealed class ReportFilter(Compatibility compatibility, Playbacks playbacks, ILogger<ReportFilter> logger) : IAsyncActionFilter
{
    private const string SessionArgument = "playSessionId";

    /// <inheritdoc />
    public async Task OnActionExecutionAsync(ActionExecutingContext context, ActionExecutionDelegate next)
    {
        string? ended = null;
        var user = Guid.Empty;
        if (compatibility.Ok
            && context.ActionDescriptor is ControllerActionDescriptor { ControllerName: "Playstate" or "HlsSegment" } action
            && ViewingReader.UserId(context.HttpContext) is { } sender)
        {
            user = sender;
            try
            {
                ended = Read(action.ActionName, context, user);
            }
            catch (Exception e)
            {
                logger.LogWarning(e, "Could not read a playback report, leaving it to Jellyfin");
            }
        }

        await next().ConfigureAwait(false);
        if (!string.IsNullOrEmpty(ended))
        {
            _ = playbacks.End(ended, user, "the viewer stopped");
        }
    }

    /// <summary>Puts the current level into a report, and returns the play session ID when the report ends a film.</summary>
    private string? Read(string action, ActionExecutingContext context, Guid user)
    {
        switch (action)
        {
            case "ReportPlaybackStart" or "ReportPlaybackProgress":
                if (context.ActionArguments.Values.OfType<PlaybackProgressInfo>().FirstOrDefault() is { PlaySessionId.Length: > 0 } report)
                {
                    report.PlaySessionId = playbacks.CurrentLevel(report.PlaySessionId, user) ?? report.PlaySessionId;
                }

                return null;
            case "PingPlaybackSession" or "OnPlaybackStart" or "OnPlaybackStartLegacy" or "OnPlaybackProgress" or "OnPlaybackProgressLegacy":
                if (ViewingReader.Argument<string>(context, SessionArgument) is { Length: > 0 } session && playbacks.CurrentLevel(session, user) is { } level)
                {
                    context.ActionArguments[SessionArgument] = level;
                }

                return null;
            case "ReportPlaybackStopped":
                return context.ActionArguments.Values.OfType<PlaybackStopInfo>().FirstOrDefault()?.PlaySessionId;
            case "StopEncodingProcess" or "OnPlaybackStopped" or "OnPlaybackStoppedLegacy":
                return ViewingReader.Argument<string>(context, SessionArgument);
            default:
                return null;
        }
    }
}
