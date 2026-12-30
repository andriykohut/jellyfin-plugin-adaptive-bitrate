using MediaBrowser.Model.Plugins;

namespace Jellyfin.Plugin.AdaptiveBitrateStreaming;

/// <summary>The plugin's settings.</summary>
public sealed class PluginConfiguration : BasePluginConfiguration
{
    /// <summary>Gets or sets how many levels may encode at once for one viewer.</summary>
    public int EncodesPerViewer { get; set; } = 2;

    /// <summary>Gets or sets how many of the plugin's encodes may run at once on the whole server.</summary>
    public int EncodesPerServer { get; set; } = 4;

    /// <summary>Gets or sets how many times the film's bitrate a viewer needs to get the original file.</summary>
    public double Headroom { get; set; } = 2;

    /// <summary>Gets or sets the server's upload speed at its worst time of day, in Mbps; 0 when unknown.</summary>
    public double SlowestUploadMbps { get; set; }

    /// <summary>Gets or sets the names of apps that keep Jellyfin's own playback, separated by commas.</summary>
    public string AppsToLeaveAlone { get; set; } = string.Empty;

    /// <summary>Returns a copy in which every number is within its valid range, whatever the settings file says.</summary>
    /// <returns>The settings to work with.</returns>
    public PluginConfiguration Clamped() => new()
    {
        EncodesPerViewer = Math.Max(1, EncodesPerViewer),
        EncodesPerServer = Math.Max(1, EncodesPerServer),
        Headroom = double.IsFinite(Headroom) ? Math.Max(1, Headroom) : 2,
        SlowestUploadMbps = double.IsFinite(SlowestUploadMbps) ? Math.Max(0, SlowestUploadMbps) : 0,
        AppsToLeaveAlone = AppsToLeaveAlone ?? string.Empty,
    };
}
