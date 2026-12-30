using System.Globalization;
using System.Text.RegularExpressions;

namespace Jellyfin.Plugin.AdaptiveBitrateStreaming;

/// <summary>
/// The play session ID of a level. Jellyfin names its output files after the play session ID but not after the bitrate,
/// so levels that shared one ID would also share one encode, and a switch would keep serving the old quality.
/// </summary>
public static partial class LevelId
{
    /// <summary>Returns the ID of a level.</summary>
    /// <param name="playback">The play session ID Jellyfin gave the app.</param>
    /// <param name="videoBitrate">The level's bitrate. It is part of the ID so that a different set of levels never reuses another level's files.</param>
    /// <returns>The level's own play session ID.</returns>
    public static string Make(string playback, int videoBitrate)
        => string.Create(CultureInfo.InvariantCulture, $"{playback}-abr{videoBitrate / 1000}");

    /// <summary>Finds the playback a level belongs to.</summary>
    /// <param name="id">Any play session ID.</param>
    /// <param name="playback">The play session ID Jellyfin gave the app, or an empty string.</param>
    /// <returns>False when the ID isn't one of the plugin's levels.</returns>
    public static bool TryParse(string? id, out string playback)
    {
        var match = Pattern().Match(id ?? string.Empty);
        playback = match.Groups[1].Value;
        return match.Success;
    }

    [GeneratedRegex("^(.+)-abr[0-9]+$")]
    private static partial Regex Pattern();
}
