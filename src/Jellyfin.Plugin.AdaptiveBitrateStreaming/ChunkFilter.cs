using MediaBrowser.Controller.MediaEncoding;
using Microsoft.AspNetCore.Mvc.Controllers;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.AdaptiveBitrateStreaming;

/// <summary>Follows viewers from level to level, one chunk at a time.</summary>
/// <param name="compatibility">Whether this Jellyfin version is supported.</param>
/// <param name="playbacks">Applies the encode limits.</param>
/// <param name="early">Opens levels ahead of time.</param>
/// <param name="encodes">Jellyfin's encodes.</param>
/// <param name="logger">Jellyfin's log.</param>
public sealed class ChunkFilter(Compatibility compatibility, Playbacks playbacks, EarlyStart early, ITranscodeManager encodes, ILogger<ChunkFilter> logger) : IAsyncActionFilter
{
    /// <summary>The chunk number under which players ask for the header of an fMP4 stream.</summary>
    private const int Header = -1;

    /// <inheritdoc />
    public async Task OnActionExecutionAsync(ActionExecutingContext context, ActionExecutionDelegate next)
    {
        var level = ViewingReader.Argument<string>(context, "playSessionId");
        if (!compatibility.Ok
            || context.ActionDescriptor is not ControllerActionDescriptor { ControllerName: "DynamicHls", ActionName: "GetHlsVideoSegment" }
            || !LevelId.TryParse(level, out _)
            || EarlyStart.IsOwn(context.HttpContext.Request)
            || ViewingReader.OwnerOf(context) is not { } owner)
        {
            await next().ConfigureAwait(false);
            return;
        }

        var chunk = new Chunk(
            ViewingReader.Argument<int>(context, "segmentId"),
            ViewingReader.Argument<long>(context, "runtimeTicks"),
            ViewingReader.Argument<long>(context, "actualSegmentLengthTicks"));

        // Chrome requests the first chunk twice. Its cache would answer the second time, and the player would take that
        // for an incredibly fast connection and jump to the highest level.
        context.HttpContext.Response.Headers.CacheControl = "no-store";
        var settings = ViewingReader.Settings;
        var entered = await playbacks.Enter(level!, owner, settings, chunk.Number == Header ? null : chunk).ConfigureAwait(false);
        Chunk? served = null;
        try
        {
            if (chunk.Number == Header && entered.LastChunk is { } last && encodes.GetTranscodingJob(level!) is null)
            {
                await StartAt(last, context).ConfigureAwait(false);
            }

            var executed = await next().ConfigureAwait(false);
            served = executed.Exception is null && chunk.Number != Header ? chunk : null;
            if (served is not null && playbacks.TakeLikelyNext(level!, settings) is { } likely)
            {
                early.Open(context.HttpContext.Request, likely);
            }
        }
        finally
        {
            playbacks.Left(level!, served);
        }
    }

    /// <summary>
    /// Starts a level's encode where the viewer is. Players ask for the header first, and Jellyfin would answer that by
    /// encoding from the beginning of the film, only to start over when the player asks for the chunk it needs. The last
    /// chunk asked for is used rather than the next one because players fetch it again when a switch interrupted it, for
    /// example when it took too long after a skip.
    /// </summary>
    private async Task StartAt(Chunk chunk, ActionExecutingContext context)
    {
        try
        {
            await JellyfinAction.Run(context, new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase)
            {
                ["segmentId"] = chunk.Number,
                ["runtimeTicks"] = chunk.StartTicks,
                ["actualSegmentLengthTicks"] = chunk.LengthTicks,
            }).ConfigureAwait(false);
        }
        catch (Exception e) when (!context.HttpContext.RequestAborted.IsCancellationRequested)
        {
            logger.LogWarning(e, "Could not start a level at chunk {Chunk}, leaving it to Jellyfin", chunk.Number);
        }
    }
}
