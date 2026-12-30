using System.Globalization;

namespace Jellyfin.Plugin.AdaptiveBitrateStreaming;

/// <summary>What is known about a film's file.</summary>
/// <param name="VideoBitrate">Bitrate of the video, in bits per second; 0 when unknown.</param>
/// <param name="TotalBitrate">Bitrate of the whole file, in bits per second; 0 when unknown.</param>
/// <param name="IsHdr">Whether the video is HDR or Dolby Vision.</param>
public sealed record Film(int VideoBitrate, int TotalBitrate, bool IsHdr);

/// <summary>The facts that decide whether the plugin steps in for one viewer and one film.</summary>
/// <param name="App">The app's name as Jellyfin knows it.</param>
/// <param name="AtHome">Whether the viewer is on the server's own network.</param>
/// <param name="IsLive">Whether this is live TV.</param>
/// <param name="MayTranscode">Whether the user is allowed to transcode both video and audio.</param>
/// <param name="UsesHls">Whether the app plays transcoded video over HLS.</param>
/// <param name="Speed">The speed the app reported, in bits per second.</param>
/// <param name="Film">The film, or null when it isn't a video file.</param>
/// <param name="ToneMapping">Whether Jellyfin converts HDR colours when transcoding.</param>
/// <param name="HardwareEncoding">Whether Jellyfin encodes on a graphics chip.</param>
/// <param name="TranscodedAnyway">Whether Jellyfin would re-encode the video without the plugin.</param>
/// <param name="ServerBusy">Whether the plugin's encodes have reached the limit for the whole server.</param>
public sealed record Viewing(
    string? App,
    bool AtHome,
    bool IsLive,
    bool MayTranscode,
    bool UsesHls,
    int? Speed,
    Film? Film,
    bool ToneMapping,
    bool HardwareEncoding,
    bool TranscodedAnyway,
    bool ServerBusy);

/// <summary>Decides when the plugin steps in.</summary>
public static class Rules
{
    /// <summary>Returns why Jellyfin's own playback should be left alone, or null when the plugin should step in.</summary>
    /// <param name="viewing">The viewer and the film.</param>
    /// <param name="settings">The plugin's settings, already within their valid ranges.</param>
    /// <returns>A short reason for the log, or null.</returns>
    public static string? ReasonToStayOut(Viewing viewing, PluginConfiguration settings)
    {
        if (viewing.AtHome)
        {
            return "the viewer is at home";
        }

        if (viewing.Film is not { TotalBitrate: > 0, VideoBitrate: > 0 } film)
        {
            return "it is not a video file with a known bitrate";
        }

        if (viewing.IsLive)
        {
            return "it is live TV";
        }

        if (film.VideoBitrate < Ladder.SmallestTop)
        {
            return "the film is too small for a second level";
        }

        if (settings.AppsToLeaveAlone.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
            .Contains(viewing.App?.Trim(), StringComparer.OrdinalIgnoreCase))
        {
            return "the app is on the list of apps to leave alone";
        }

        if (!viewing.MayTranscode)
        {
            return "the user is not allowed to transcode video and audio";
        }

        if (!viewing.UsesHls)
        {
            return "the app does not play transcoded video over HLS";
        }

        if (viewing.Speed is not > 0)
        {
            return "the app did not report a speed";
        }

        var speed = settings.SlowestUploadMbps > 0 ? Math.Min(viewing.Speed.Value, settings.SlowestUploadMbps * 1_000_000) : viewing.Speed.Value;
        if (speed >= film.TotalBitrate * settings.Headroom)
        {
            return "the connection is fast enough for the original";
        }

        if (film.IsHdr && !viewing.ToneMapping)
        {
            return "the film is HDR and tone mapping is off in Jellyfin";
        }

        if (!viewing.HardwareEncoding && !viewing.TranscodedAnyway)
        {
            return "Jellyfin has no hardware encoding and would not re-encode this film";
        }

        return viewing.ServerBusy ? "the limit of encodes for the whole server is reached" : null;
    }

    /// <summary>Describes a decision for the log, without anything that identifies the viewer.</summary>
    /// <param name="viewing">The viewer and the film.</param>
    /// <param name="decision">What was decided.</param>
    /// <returns>One line of text.</returns>
    public static string Describe(Viewing viewing, string decision)
        => string.Create(CultureInfo.InvariantCulture, $"{viewing.App ?? "unknown app"} reported {viewing.Speed / 1e6:0.0} Mbps for a film of {viewing.Film?.TotalBitrate / 1e6:0.0} Mbps: {decision}");

    /// <summary>
    /// Returns whether a reported speed was chosen by the viewer rather than measured. Choices are round numbers, to
    /// which the web app sometimes adds 1 or 2. About one measured speed in three thousand is mistaken for a choice.
    /// </summary>
    /// <param name="speed">The speed in bits per second.</param>
    /// <returns>True when the viewer picked it.</returns>
    public static bool PickedByHand(int speed) => speed % 10_000 <= 2;
}
