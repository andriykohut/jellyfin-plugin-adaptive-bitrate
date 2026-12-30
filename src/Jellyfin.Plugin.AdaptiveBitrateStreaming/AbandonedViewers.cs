using Microsoft.Extensions.Hosting;

namespace Jellyfin.Plugin.AdaptiveBitrateStreaming;

/// <summary>
/// Cleans up after viewers who disappear without saying so. Jellyfin does that for running encodes, but it keeps the files of
/// finished ones for a day.
/// </summary>
/// <param name="playbacks">The films being watched.</param>
public sealed class AbandonedViewers(Playbacks playbacks) : BackgroundService
{
    private static readonly TimeSpan _silence = TimeSpan.FromMinutes(5);

    /// <inheritdoc />
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromMinutes(1));
        try
        {
            while (await timer.WaitForNextTickAsync(stoppingToken).ConfigureAwait(false))
            {
                await playbacks.EndAbandoned(_silence).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException)
        {
        }
    }
}
