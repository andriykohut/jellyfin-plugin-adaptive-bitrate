using System.Globalization;
using System.Text;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Controllers;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.AdaptiveBitrateStreaming;

/// <summary>Offers a film in several qualities, by asking Jellyfin for one playlist per level and joining them.</summary>
/// <param name="compatibility">Whether this Jellyfin version is supported.</param>
/// <param name="reader">Reads the request.</param>
/// <param name="playbacks">Remembers who was offered levels.</param>
/// <param name="logger">Jellyfin's log.</param>
public sealed class PlaylistFilter(Compatibility compatibility, ViewingReader reader, Playbacks playbacks, ILogger<PlaylistFilter> logger) : IAsyncActionFilter
{
    /// <inheritdoc />
    public async Task OnActionExecutionAsync(ActionExecutingContext context, ActionExecutionDelegate next)
    {
        if (!compatibility.Ok
            || context.ActionDescriptor is not ControllerActionDescriptor { ControllerName: "DynamicHls", ActionName: "GetMasterHlsVideoPlaylist" }
            || !HttpMethods.IsGet(context.HttpContext.Request.Method))
        {
            await next().ConfigureAwait(false);
            return;
        }

        var playback = ViewingReader.Argument<string>(context, "playSessionId");
        var owner = ViewingReader.OwnerOf(context);
        IReadOnlyList<Level> levels = [];
        var speed = 0;
        var audioBitrate = ViewingReader.Argument<int?>(context, "audioBitRate");
        try
        {
            var viewing = reader.FromPlaylist(context);
            var reason = string.IsNullOrEmpty(playback) || owner is null ? "the request has no session or user" : Rules.ReasonToStayOut(viewing, ViewingReader.Settings);
            if (reason is null)
            {
                speed = viewing.Speed!.Value;
                levels = Ladder.Build(viewing.Film!.VideoBitrate, speed, reader.LimitOf(context), audioBitrate ?? 0);
                reason = levels.Count < 2 ? "there is no room for a second level" : null;
            }

            var decision = reason is null
                ? string.Create(CultureInfo.InvariantCulture, $"{levels.Count} levels from {levels[0].VideoBitrate / 1e6:0.0} to {levels[^1].VideoBitrate / 1e6:0.0} Mbps")
                : $"left to Jellyfin, {reason}";
            logger.Log(viewing.AtHome ? LogLevel.Debug : LogLevel.Information, "Playback {Playback}: {Decision}", playback, Rules.Describe(viewing, decision));
        }
        catch (Exception e)
        {
            logger.LogWarning(e, "Could not read a playlist request, leaving it to Jellyfin");
        }

        if (levels.Count < 2)
        {
            await next().ConfigureAwait(false);
            return;
        }

        var executed = await next().ConfigureAwait(false);
        if (executed.Result is not FileContentResult original)
        {
            return;
        }

        try
        {
            var requests = levels.Select(l => LevelRequest.For(
                l, l == levels[0], playback!, audioBitrate, ViewingReader.Argument<int?>(context, "maxWidth"), ViewingReader.Argument<int?>(context, "maxHeight"))).ToList();
            var playlists = new List<string>();
            foreach (var request in requests)
            {
                playlists.Add(await PlaylistOf(request, context).ConfigureAwait(false));
            }

            var joined = MasterPlaylist.Join(Encoding.UTF8.GetString(original.FileContents), playlists, speed);
            executed.Result = new FileContentResult(Encoding.UTF8.GetBytes(joined), original.ContentType);
            var fits = levels.Index().Where(l => l.Item.VideoBitrate + (audioBitrate ?? 0) <= speed).Select(l => requests[l.Index]).FirstOrDefault();
            playbacks.Begin(playback!, owner!, fits);
        }
        catch (Exception e)
        {
            logger.LogWarning(e, "Could not offer several qualities, leaving the playlist to Jellyfin");
        }
    }

    /// <summary>
    /// Runs Jellyfin's own action for one level. Jellyfin copies the request's query string into the addresses it writes, so
    /// both the arguments and the query string have to describe the level.
    /// </summary>
    private static async Task<string> PlaylistOf(LevelRequest level, ActionExecutingContext context)
    {
        var request = context.HttpContext.Request;
        var query = request.QueryString;
        try
        {
            request.QueryString = level.In(query);
            var result = await JellyfinAction.Run(context, level.Changes).ConfigureAwait(false);
            return Encoding.UTF8.GetString(((FileContentResult)result).FileContents);
        }
        finally
        {
            request.QueryString = query;

            // Jellyfin adds this header on every run, which would repeat it once per level
            context.HttpContext.Response.Headers.Expires = "0";
        }
    }
}
