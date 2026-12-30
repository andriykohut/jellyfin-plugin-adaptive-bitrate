using System.Globalization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.WebUtilities;

namespace Jellyfin.Plugin.AdaptiveBitrateStreaming;

/// <summary>How a request for a level differs from the request Jellyfin made up for the film.</summary>
/// <param name="Id">The level's play session ID.</param>
/// <param name="Changes">The arguments that differ, by name. Null removes an argument.</param>
public sealed record LevelRequest(string Id, IReadOnlyDictionary<string, object?> Changes)
{
    private const int LowerAudioBitrate = 256_000;

    /// <summary>Describes the request for a level.</summary>
    /// <param name="level">The level.</param>
    /// <param name="isTop">Whether it is the highest level, which keeps the sound at full quality.</param>
    /// <param name="playback">The play session ID Jellyfin gave the app.</param>
    /// <param name="audioBitrate">The requested bitrate of the sound, or null.</param>
    /// <param name="maxWidth">The widest picture the app accepts, or null.</param>
    /// <param name="maxHeight">The highest picture the app accepts, or null.</param>
    /// <returns>The request.</returns>
    public static LevelRequest For(Level level, bool isTop, string playback, int? audioBitrate, int? maxWidth, int? maxHeight)
    {
        var id = LevelId.Make(playback, level.VideoBitrate);
        return new LevelRequest(id, new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase)
        {
            ["playSessionId"] = id,
            ["videoBitRate"] = level.VideoBitrate,
            ["audioBitRate"] = isTop ? audioBitrate : Math.Min(audioBitrate ?? LowerAudioBitrate, LowerAudioBitrate),
            ["maxWidth"] = Math.Min(maxWidth ?? level.MaxWidth, level.MaxWidth),
            ["maxHeight"] = Math.Min(maxHeight ?? level.MaxHeight, level.MaxHeight),
            ["width"] = null,
            ["height"] = null,
            ["allowVideoStreamCopy"] = false,
            ["allowAudioStreamCopy"] = false,
            ["enableAdaptiveBitrateStreaming"] = false,
            ["enableTrickplay"] = false,
        });
    }

    /// <summary>Returns a query string with the changes made.</summary>
    /// <param name="query">The query string to start from.</param>
    /// <returns>The query string of the level.</returns>
    public QueryString In(QueryString query)
    {
        var kept = QueryHelpers.ParseQuery(query.Value).Where(p => !Changes.ContainsKey(p.Key)).SelectMany(p => p.Value.Select(v => KeyValuePair.Create(p.Key, v)));
        var added = Changes.Where(c => c.Value is not null).Select(c => KeyValuePair.Create(
            char.ToUpperInvariant(c.Key[0]) + c.Key[1..],
            c.Value is bool b ? (b ? "true" : "false") : Convert.ToString(c.Value, CultureInfo.InvariantCulture)));
        return QueryString.Create(kept.Concat(added));
    }
}
