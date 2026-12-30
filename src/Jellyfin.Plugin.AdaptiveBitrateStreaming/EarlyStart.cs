using System.Net;
using Microsoft.AspNetCore.Connections.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.AdaptiveBitrateStreaming;

/// <summary>
/// Opens a level before the player asks for it. The web player starts at a low level and jumps to the best one after a
/// single chunk. It then has 3 seconds of film left, and a new encode takes about a second to start.
/// </summary>
/// <param name="playbacks">Counts the encode.</param>
/// <param name="logger">Jellyfin's log.</param>
public sealed class EarlyStart(Playbacks playbacks, ILogger<EarlyStart> logger)
{
    private const string Mark = "X-Adaptive-Bitrate-Early";

    /// <summary>What Jellyfin recognises the user by, and the app's name, which is part of the names of Jellyfin's files.</summary>
    private static readonly string[] _copied = ["Authorization", "X-Emby-Authorization", "X-Emby-Token", "X-MediaBrowser-Token", "User-Agent"];

    /// <summary>Requests go to the server's own address, which its certificate doesn't cover, and never through a proxy.</summary>
    private static readonly HttpClient _client = new(new SocketsHttpHandler
    {
        UseProxy = false,
        SslOptions = { RemoteCertificateValidationCallback = (_, _, _, _) => true },
    });

    /// <summary>Returns whether a request was sent by <see cref="Open"/> rather than by a player.</summary>
    /// <param name="request">The request.</param>
    /// <returns>True for the plugin's own requests.</returns>
    public static bool IsOwn(HttpRequest request) => request.Headers.ContainsKey(Mark);

    /// <summary>
    /// Asks the server for a chunk of another level, in the background. The server sends the request to itself, because
    /// Jellyfin ties an encode to the request it was started for, and the player's request ends too soon.
    /// </summary>
    /// <param name="request">The player's request for the same chunk of the level it is on.</param>
    /// <param name="level">The level to open. <see cref="Playbacks.Left"/> is called for it at the end.</param>
    public void Open(HttpRequest request, LevelRequest level)
    {
        _ = Send();

        async Task Send()
        {
            try
            {
                using var message = new HttpRequestMessage(HttpMethod.Get, AddressOf(request) + level.In(request.QueryString));
                message.Headers.Add(Mark, "1");
                foreach (var name in _copied.Where(request.Headers.ContainsKey))
                {
                    message.Headers.TryAddWithoutValidation(name, request.Headers[name].ToString());
                }

                using var answer = await _client.SendAsync(message, HttpCompletionOption.ResponseHeadersRead).ConfigureAwait(false);
                answer.EnsureSuccessStatusCode();
                await answer.Content.CopyToAsync(Stream.Null).ConfigureAwait(false);
            }
            catch (Exception e)
            {
                // the exception's message can contain the address, and that contains the access token
                logger.LogInformation("Could not open {Level} early ({Error}), it starts when the player asks for it", level.Id, e.GetType().Name);
            }
            finally
            {
                playbacks.Left(level.Id, null);
            }
        }
    }

    /// <summary>
    /// Returns the address at which the player's request reached the server. Jellyfin's own idea of its address can be the
    /// public one, and the request contains the user's access token.
    /// </summary>
    private static string AddressOf(HttpRequest request)
    {
        var connection = request.HttpContext.Connection;
        var ip = connection.LocalIpAddress ?? throw new InvalidOperationException("The server listens on something other than an IP address");
        var scheme = request.HttpContext.Features.Get<ITlsHandshakeFeature>() is null ? "http" : "https";
        return $"{scheme}://{new IPEndPoint(ip.IsIPv4MappedToIPv6 ? ip.MapToIPv4() : ip, connection.LocalPort)}{request.PathBase}{request.Path}";
    }
}
