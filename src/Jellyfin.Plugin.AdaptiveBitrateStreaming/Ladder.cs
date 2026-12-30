namespace Jellyfin.Plugin.AdaptiveBitrateStreaming;

/// <summary>One quality offered to the player.</summary>
/// <param name="VideoBitrate">Bitrate of the video, in bits per second.</param>
/// <param name="MaxWidth">Width the picture has to fit in.</param>
/// <param name="MaxHeight">Height the picture has to fit in.</param>
public sealed record Level(int VideoBitrate, int MaxWidth, int MaxHeight);

/// <summary>Works out which qualities a film is offered in.</summary>
public static class Ladder
{
    /// <summary>The lowest video bitrate that leaves room for a second level below it.</summary>
    public const int SmallestTop = 910_000;

    private const int Lowest = 700_000;
    private const int MostLevels = 6;
    private const double SmallestStep = 0.6;

    /// <summary>
    /// Returns the levels from high to low, evenly spaced between the film's own bitrate and 0.7 Mbps. Returns fewer than
    /// two when there is no room to switch.
    /// </summary>
    /// <param name="filmVideoBitrate">Bitrate of the film's video.</param>
    /// <param name="speed">
    /// The speed the app reported. A measured one is no upper limit, because it can improve. A speed picked by hand is, and so
    /// is one whose video part is round: that is what the device can play at most.
    /// </param>
    /// <param name="limit">Jellyfin's bitrate limit for this viewer, or null.</param>
    /// <param name="audioBitrate">Bitrate of the sound, which shares the speed and the limit with the video.</param>
    /// <returns>The levels, highest first.</returns>
    public static IReadOnlyList<Level> Build(int filmVideoBitrate, int speed, int? limit, int audioBitrate)
    {
        var top = filmVideoBitrate;
        if (Rules.PickedByHand(speed) || Rules.PickedByHand(speed - audioBitrate))
        {
            top = Math.Min(top, speed - audioBitrate);
        }

        if (limit is > 0)
        {
            top = Math.Min(top, limit.Value - audioBitrate);
        }

        if (top < SmallestTop)
        {
            return [At(top)];
        }

        var ratio = (double)Lowest / top;
        var steps = Math.Clamp((int)Math.Ceiling(Math.Log(ratio) / Math.Log(SmallestStep)), 1, MostLevels - 1);
        var levels = Enumerable.Range(0, steps + 1).Select(i => At((int)Math.Round(top * Math.Pow(ratio, (double)i / steps)))).ToList();

        // like Jellyfin, which doesn't shrink the picture when the bitrate stays the same
        return top == filmVideoBitrate ? [levels[0] with { MaxWidth = 3840, MaxHeight = 2160 }, .. levels.Skip(1)] : levels;
    }

    private static Level At(int bitrate) => bitrate switch
    {
        >= 15_000_000 => new(bitrate, 3840, 2160),
        >= 4_500_000 => new(bitrate, 1920, 1080),
        >= 2_000_000 => new(bitrate, 1280, 720),
        >= 1_000_000 => new(bitrate, 854, 480),
        _ => new(bitrate, 640, 360),
    };
}
