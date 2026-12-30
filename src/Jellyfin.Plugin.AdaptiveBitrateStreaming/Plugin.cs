using MediaBrowser.Common.Configuration;
using MediaBrowser.Common.Plugins;
using MediaBrowser.Model.Plugins;
using MediaBrowser.Model.Serialization;

namespace Jellyfin.Plugin.AdaptiveBitrateStreaming;

/// <summary>Lets players outside the home change quality during a film.</summary>
public sealed class Plugin : BasePlugin<PluginConfiguration>, IHasWebPages
{
    /// <summary>Initializes a new instance of the <see cref="Plugin"/> class.</summary>
    /// <param name="paths">Jellyfin's folders.</param>
    /// <param name="serializer">Reads and writes the settings file.</param>
    public Plugin(IApplicationPaths paths, IXmlSerializer serializer)
        : base(paths, serializer)
    {
        Instance = this;
    }

    /// <summary>Gets the loaded plugin, or null before Jellyfin has created it.</summary>
    public static Plugin? Instance { get; private set; }

    /// <summary>
    /// Gets the name shown in Jellyfin. Jellyfin 12.4 treats plugins that share a name as versions of one plugin and
    /// deletes the lower version, so this must stay different from "Adaptive Bitrate", which other plugins use.
    /// </summary>
    public override string Name => "Adaptive Bitrate Streaming";

    /// <inheritdoc />
    public override Guid Id => Guid.Parse("a6c69d89-6bf7-460a-b192-852e5b995400");

    /// <inheritdoc />
    public override string Description => "Lets players outside your home lower and raise the quality during a film, as their connection changes.";

    /// <inheritdoc />
    public IEnumerable<PluginPageInfo> GetPages()
        => [new PluginPageInfo { Name = "AdaptiveBitrateStreaming", EmbeddedResourcePath = GetType().Namespace + ".configPage.html" }];
}
