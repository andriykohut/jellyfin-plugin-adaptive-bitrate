using System.IO.Compression;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Controllers;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.Net.Http.Headers;

namespace Jellyfin.Plugin.AdaptiveBitrateStreaming;

/// <summary>
/// Compresses the list of chunks of a level for apps that accept it. The list repeats a long address for every chunk, which
/// adds up to megabytes for a whole film, and players fetch one for each level they move to. On a slow link that takes
/// longer than the film they have in reserve.
/// </summary>
/// <param name="compatibility">Whether this Jellyfin version is supported.</param>
public sealed class ChunkListFilter(Compatibility compatibility) : IAsyncActionFilter
{
    /// <inheritdoc />
    public async Task OnActionExecutionAsync(ActionExecutingContext context, ActionExecutionDelegate next)
    {
        var executed = await next().ConfigureAwait(false);
        if (!compatibility.Ok
            || context.ActionDescriptor is not ControllerActionDescriptor { ControllerName: "DynamicHls", ActionName: "GetVariantHlsVideoPlaylist" }
            || !LevelId.TryParse(ViewingReader.Argument<string>(context, "playSessionId"), out _)
            || executed.Result is not FileContentResult list)
        {
            return;
        }

        var http = context.HttpContext;
        http.Response.Headers.Append(HeaderNames.Vary, HeaderNames.AcceptEncoding);
        if (!http.Request.GetTypedHeaders().AcceptEncoding.Any(e => e.Value.Equals("gzip", StringComparison.OrdinalIgnoreCase) && e.Quality != 0))
        {
            return;
        }

        using var compressed = new MemoryStream();
        using (var gzip = new GZipStream(compressed, CompressionLevel.Optimal))
        {
            gzip.Write(list.FileContents);
        }

        http.Response.Headers.ContentEncoding = "gzip";
        executed.Result = new FileContentResult(compressed.ToArray(), list.ContentType);
    }
}
