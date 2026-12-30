using Microsoft.AspNetCore.Mvc.Controllers;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.AdaptiveBitrateStreaming;

/// <summary>
/// Turns off direct play for viewers who may not keep up with the original file. A player can't change quality while it
/// downloads the original, so it has to start on a stream.
/// </summary>
/// <param name="compatibility">Whether this Jellyfin version is supported.</param>
/// <param name="reader">Reads the request.</param>
/// <param name="logger">Jellyfin's log.</param>
public sealed class PlaybackInfoFilter(Compatibility compatibility, ViewingReader reader, ILogger<PlaybackInfoFilter> logger) : IAsyncActionFilter
{
    /// <inheritdoc />
    public Task OnActionExecutionAsync(ActionExecutingContext context, ActionExecutionDelegate next)
    {
        if (compatibility.Ok && context.ActionDescriptor is ControllerActionDescriptor { ControllerName: "MediaInfo", ActionName: "GetPostedPlaybackInfo" })
        {
            try
            {
                // direct play is turned off for all versions of a film at once, so one that is fine as it is decides
                var settings = ViewingReader.Settings;
                var versions = reader.FromPlaybackInfo(context);
                var viewing = versions.FirstOrDefault(v => Rules.ReasonToStayOut(v, settings) is not null) ?? versions[0];
                var reason = Rules.ReasonToStayOut(viewing, settings);
                if (reason is null)
                {
                    context.ActionArguments["enableDirectPlay"] = false;
                }

                // viewers at home are never affected, and would fill the log
                logger.Log(viewing.AtHome ? LogLevel.Debug : LogLevel.Information, "{Decision}", Rules.Describe(viewing, reason is null ? "stream instead of the original file" : $"left to Jellyfin, {reason}"));
            }
            catch (Exception e)
            {
                logger.LogWarning(e, "Could not read a playback request, leaving it to Jellyfin");
            }
        }

        return next();
    }
}
