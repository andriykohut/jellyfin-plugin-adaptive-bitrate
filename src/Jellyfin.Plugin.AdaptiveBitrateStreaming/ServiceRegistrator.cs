using MediaBrowser.Controller;
using MediaBrowser.Controller.MediaEncoding;
using MediaBrowser.Controller.Plugins;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.AdaptiveBitrateStreaming;

/// <summary>Adds the plugin's parts to Jellyfin.</summary>
public sealed class ServiceRegistrator : IPluginServiceRegistrator
{
    /// <summary>Runs the filters right next to Jellyfin's action, inside the filters of other plugins.</summary>
    private const int Innermost = int.MaxValue - 100;

    /// <inheritdoc />
    public void RegisterServices(IServiceCollection serviceCollection, IServerApplicationHost applicationHost)
    {
        serviceCollection.AddSingleton(services =>
        {
            var encodes = services.GetRequiredService<ITranscodeManager>();
            return new Playbacks(
                level => encodes.GetTranscodingJob(level) is { HasExited: false },
                level => Task.Run(() => encodes.KillTranscodingJobs(string.Empty, level, _ => true)),
                TimeProvider.System,
                services.GetRequiredService<ILogger<Playbacks>>());
        });
        serviceCollection.AddSingleton<ViewingReader>();
        serviceCollection.AddSingleton<Compatibility>();
        serviceCollection.AddHostedService(services => services.GetRequiredService<Compatibility>());
        serviceCollection.AddSingleton<PlaybackInfoFilter>();
        serviceCollection.AddSingleton<PlaylistFilter>();
        serviceCollection.AddSingleton<ChunkListFilter>();
        serviceCollection.AddSingleton<EarlyStart>();
        serviceCollection.AddSingleton<ChunkFilter>();
        serviceCollection.AddSingleton<ReportFilter>();
        serviceCollection.AddHostedService<AbandonedViewers>();
        serviceCollection.Configure<MvcOptions>(options =>
        {
            options.Filters.AddService<PlaybackInfoFilter>(Innermost);
            options.Filters.AddService<PlaylistFilter>(Innermost);
            options.Filters.AddService<ChunkListFilter>(Innermost);
            options.Filters.AddService<ChunkFilter>(Innermost);
            options.Filters.AddService<ReportFilter>(Innermost);
        });
    }
}
