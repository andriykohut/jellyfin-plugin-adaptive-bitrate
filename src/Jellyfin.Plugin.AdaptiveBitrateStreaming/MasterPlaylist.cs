using System.Globalization;
using System.Text.RegularExpressions;

namespace Jellyfin.Plugin.AdaptiveBitrateStreaming;

/// <summary>Edits HLS master playlists, the list of qualities a player chooses from.</summary>
public static partial class MasterPlaylist
{
    private const string StreamTag = "#EXT-X-STREAM-INF:";

    /// <summary>
    /// Puts the levels in place of Jellyfin's own stream. Subtitles and preview images stay as they are. Players start with
    /// the first stream listed, so that is the best level that fits the speed, or the lowest one when none does.
    /// </summary>
    /// <param name="original">Jellyfin's master playlist.</param>
    /// <param name="levels">One master playlist per level, highest first. Only the first stream of each is used.</param>
    /// <param name="speed">The speed the app reported, in bits per second.</param>
    /// <returns>The joined playlist.</returns>
    /// <exception cref="FormatException">A playlist has no stream.</exception>
    public static string Join(string original, IReadOnlyList<string> levels, int speed)
    {
        var streams = levels.Select(l => Streams(Lines(l)).FirstOrDefault() ?? throw new FormatException("a level has no stream")).ToList();
        var first = streams.FirstOrDefault(s => s.Bandwidth <= speed) ?? streams[^1];
        var ordered = streams.Where(s => s != first).Prepend(first).SelectMany(s => new[] { s.Info, s.Url });

        var lines = Lines(original);
        var replaced = Streams(lines);
        if (replaced.Count == 0)
        {
            throw new FormatException("the playlist has no stream");
        }

        var dropped = replaced.SelectMany(s => new[] { s.Line, s.Line + 1 }).ToHashSet();
        var before = lines.Take(replaced[0].Line);
        var after = lines.Skip(replaced[0].Line).Where((_, i) => !dropped.Contains(i + replaced[0].Line));
        return string.Join('\n', before.Concat(ordered).Concat(after)) + "\n";
    }

    private static List<string> Lines(string playlist)
        => playlist.Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries).ToList();

    private static List<Stream> Streams(List<string> lines)
        => lines.Index().Where(l => l.Item.StartsWith(StreamTag, StringComparison.Ordinal) && l.Index + 1 < lines.Count)
            .Select(l => new Stream(l.Index, l.Item, lines[l.Index + 1], long.Parse(Bandwidth().Match(l.Item).Groups[1].ValueSpan, CultureInfo.InvariantCulture)))
            .ToList();

    [GeneratedRegex("[:,]BANDWIDTH=([0-9]+)")]
    private static partial Regex Bandwidth();

    private sealed record Stream(int Line, string Info, string Url, long Bandwidth);
}
