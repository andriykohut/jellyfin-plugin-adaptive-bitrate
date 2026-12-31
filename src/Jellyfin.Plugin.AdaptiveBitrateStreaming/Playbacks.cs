using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.AdaptiveBitrateStreaming;

/// <summary>Who is watching, on what, and which film.</summary>
/// <param name="User">The user the access token belongs to.</param>
/// <param name="Device">The device the access token belongs to.</param>
/// <param name="Item">The film.</param>
public sealed record Owner(Guid User, string Device, Guid Item);

/// <summary>One chunk of a film. Every level is cut at the same points, so a chunk means the same part of the film in each.</summary>
/// <param name="Number">Its number, counted from 0.</param>
/// <param name="StartTicks">Where in the film it starts.</param>
/// <param name="LengthTicks">How long it is.</param>
public sealed record Chunk(int Number, long StartTicks, long LengthTicks);

/// <summary>What was known about a viewer when they asked for a chunk.</summary>
/// <param name="LastChunk">The last chunk they asked for before, from any level, or null. They may never have got it.</param>
/// <param name="Changed">Whether they were on another level before.</param>
public sealed record Entered(Chunk? LastChunk, bool Changed);

/// <summary>
/// Keeps track of which level each viewer is on. It applies the encode limits and stops a film's levels when the viewer
/// is done. A film belongs to the first user seen with it, and requests of other users change nothing.
/// </summary>
/// <param name="isEncoding">Returns whether a level is being encoded right now.</param>
/// <param name="stop">Stops a level's encode and deletes its files. It must return quickly; the task ends when both are done.</param>
/// <param name="time">The clock.</param>
/// <param name="logger">Jellyfin's log.</param>
public sealed class Playbacks(Func<string, bool> isEncoding, Func<string, Task> stop, TimeProvider time, ILogger<Playbacks> logger)
{
    /// <summary>How many answered requests in a row for chunks of one level mean that the player has stopped trying others.</summary>
    private const int Settled = 3;

    /// <summary>
    /// How many answered requests a player gets to settle after a skip. One that takes longer may be switching because the server
    /// is too slow, and an extra encode would make that worse.
    /// </summary>
    private const int Patience = 10;

    /// <summary>How far from the last chunk counts as a skip. Jellyfin starts an encode over when a chunk is this much further ahead.</summary>
    private static readonly TimeSpan _skip = TimeSpan.FromSeconds(24);

    private readonly Lock _lock = new();
    private readonly Dictionary<string, Playback> _playbacks = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, Task> _stopping = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Notes that a viewer was offered levels.</summary>
    /// <param name="playback">The play session ID Jellyfin gave the app.</param>
    /// <param name="owner">The viewer.</param>
    /// <param name="likelyNext">The level that fits the viewer's speed, or null. See <see cref="TakeLikelyNext"/>.</param>
    public void Begin(string playback, Owner owner, LevelRequest? likelyNext)
    {
        lock (_lock)
        {
            if (Find(playback, owner) is { } found)
            {
                found.LikelyNext = likelyNext;
            }
        }
    }

    /// <summary>
    /// Returns the level a viewer will probably move to after the first chunk, so that it can be opened early. It counts as an
    /// encode from here on. Call <see cref="Left"/> for it when it has been opened.
    /// </summary>
    /// <param name="levelId">The level the viewer is on.</param>
    /// <param name="settings">The plugin's settings, already within their valid ranges.</param>
    /// <returns>The level, or null when the viewer is on it already, there is no room for another encode, or this was asked before.</returns>
    public LevelRequest? TakeLikelyNext(string levelId, PluginConfiguration settings)
    {
        lock (_lock)
        {
            if (!LevelId.TryParse(levelId, out var id) || !_playbacks.TryGetValue(id, out var playback) || playback.LikelyNext is not { } next)
            {
                return null;
            }

            playback.LikelyNext = null;
            if (playback.Levels.Exists(l => Same(l.Id, next.Id))
                || Count(playback) >= settings.EncodesPerViewer
                || _playbacks.Values.Sum(Count) >= settings.EncodesPerServer)
            {
                return null;
            }

            // first in the list, so that it is also the first to go if the viewer moves elsewhere
            playback.Levels.Insert(0, new LevelUse(next.Id) { Waiting = 1 });
            return next;
        }
    }

    /// <summary>
    /// Notes that a viewer asks for a chunk of a level, and stops their other levels as far as the limits require. Stopping
    /// happens in the background. Waits only when this very level is still being stopped. Call <see cref="Left"/> afterwards.
    /// </summary>
    /// <param name="levelId">The level's play session ID. An unknown one is taken on, so nothing is lost when the server restarts.</param>
    /// <param name="owner">The viewer.</param>
    /// <param name="settings">The plugin's settings, already within their valid ranges.</param>
    /// <param name="asked">The chunk, or null when the viewer asks for the stream's header.</param>
    /// <returns>What was known about the viewer before this request.</returns>
    public async Task<Entered> Enter(string levelId, Owner owner, PluginConfiguration settings, Chunk? asked = null)
    {
        if (!LevelId.TryParse(levelId, out var id))
        {
            return new Entered(null, false);
        }

        Entered entered;
        Task? stillStopping;
        lock (_lock)
        {
            if (Find(id, owner) is not { } playback)
            {
                return new Entered(null, false);
            }

            entered = new Entered(playback.LastChunk, playback.Current is not null && !Same(playback.Current, levelId));
            if (asked is not null && playback.LastChunk is { } last && Math.Abs(asked.StartTicks - last.StartTicks) > _skip.Ticks)
            {
                playback.PatienceLeft = Patience;
                playback.InARow = 0;
            }

            playback.LastChunk = asked ?? playback.LastChunk;
            _stopping.TryGetValue(levelId, out stillStopping);
            if (playback.Current is null || entered.Changed)
            {
                playback.OpenedAt = time.GetUtcNow();
                playback.InARow = 0;
            }

            playback.Current = levelId;
            var level = playback.Levels.Find(l => Same(l.Id, levelId)) ?? new LevelUse(levelId);
            playback.Levels.Remove(level);
            level.Waiting++;
            playback.Levels.Add(level);

            // one more than the limit until the new level delivers: players that get nervous while it starts go back to an older one.
            // After a skip they try two or three levels in turn, so it then stays until they settle: a level that was stopped in
            // between takes seconds to start again, and they give up on it
            playback.Settings = settings;
            StopOlder(id, playback, 1);
        }

        if (stillStopping is not null)
        {
            await stillStopping.ConfigureAwait(false);
        }

        return entered;
    }

    /// <summary>
    /// Notes that a request announced with <see cref="Enter"/> has been answered. If the film ended or the level was dropped
    /// in the meantime, the request may have started an encode that nobody would stop, so the level is stopped here.
    /// </summary>
    /// <param name="levelId">The level's play session ID.</param>
    /// <param name="served">The chunk the viewer got, or null when there was none.</param>
    public void Left(string levelId, Chunk? served)
    {
        lock (_lock)
        {
            if (!LevelId.TryParse(levelId, out var id))
            {
                return;
            }

            if (!_playbacks.TryGetValue(id, out var playback) || playback.Levels.Find(l => Same(l.Id, levelId)) is not { } level)
            {
                _ = StopLevel(levelId);
                return;
            }

            playback.LastSeen = time.GetUtcNow();
            level.Waiting = Math.Max(0, level.Waiting - 1);
            if (served is not null && !Same(playback.Announced, levelId))
            {
                playback.Announced = levelId;
                logger.LogInformation("Playback {Playback}: on {Level} from chunk {Chunk}, after {Seconds:0.0} s", id, levelId, served.Number, (playback.LastSeen - playback.OpenedAt).TotalSeconds);
            }

            if (served is not null && Same(playback.Current, levelId))
            {
                playback.PatienceLeft = ++playback.InARow >= Settled ? 0 : Math.Max(0, playback.PatienceLeft - 1);
                if (playback.PatienceLeft == 0)
                {
                    StopOlder(id, playback, 0);
                }
            }
        }
    }

    /// <summary>Returns the level a viewer is on. Asking counts as a sign that they are still there.</summary>
    /// <param name="playback">The play session ID Jellyfin gave the app.</param>
    /// <param name="user">The user who asks.</param>
    /// <returns>The level's play session ID, or null when the film is unknown or somebody else's.</returns>
    public string? CurrentLevel(string playback, Guid user)
    {
        lock (_lock)
        {
            if (!_playbacks.TryGetValue(playback, out var found) || found.Owner.User != user)
            {
                return null;
            }

            found.LastSeen = time.GetUtcNow();
            return found.Current;
        }
    }

    /// <summary>Stops all levels of a film and deletes their files.</summary>
    /// <param name="playback">The play session ID Jellyfin gave the app.</param>
    /// <param name="user">The user who asks. Nothing happens when the film is somebody else's.</param>
    /// <param name="why">The reason, for the log.</param>
    /// <returns>A task that ends when everything is stopped and deleted.</returns>
    public Task End(string playback, Guid user, string why)
    {
        lock (_lock)
        {
            if (!_playbacks.TryGetValue(playback, out var found) || found.Owner.User != user)
            {
                return Task.CompletedTask;
            }

            _playbacks.Remove(playback);
            logger.LogInformation("Playback {Playback}: {Why}, levels to clean up: {Count}", playback, why, found.Levels.Count);
            return Task.WhenAll(found.Levels.Select(l => StopLevel(l.Id)).ToList());
        }
    }

    /// <summary>Ends the films of viewers who have gone silent.</summary>
    /// <param name="silence">How long without a sign of life counts as gone.</param>
    /// <returns>A task that ends when everything is stopped and deleted.</returns>
    public Task EndAbandoned(TimeSpan silence)
    {
        lock (_lock)
        {
            var now = time.GetUtcNow();
            return Task.WhenAll(_playbacks.Where(p => now - p.Value.LastSeen > silence && p.Value.Levels.TrueForAll(l => l.Waiting == 0)).ToList()
                .Select(p => End(p.Key, p.Value.Owner.User, "the viewer is gone")).ToList());
        }
    }

    /// <summary>
    /// Returns how many encodes the plugin's viewers use, counting each film at least once. The asking viewer's earlier
    /// sessions of the same film are left out: apps open a new session before they close the old one.
    /// </summary>
    /// <param name="owner">The asking viewer.</param>
    /// <returns>The number of encodes.</returns>
    public int EncodesBesides(Owner owner)
    {
        lock (_lock)
        {
            return _playbacks.Values.Where(p => p.Owner != owner).Sum(Count);
        }
    }

    private static bool Same(string? a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

    private bool IsRunning(LevelUse level) => level.Waiting > 0 || isEncoding(level.Id);

    private int Count(Playback playback) => Math.Max(1, playback.Levels.Count(IsRunning));

    /// <summary>Stops the levels used longest ago until the viewer and the server are within their limits. The current level stays.</summary>
    private void StopOlder(string id, Playback playback, int spare)
    {
        var others = playback.Levels.Where(l => !Same(playback.Current, l.Id) && IsRunning(l)).ToList();
        var server = _playbacks.Values.Sum(Count);
        while (others.Count > 0 && (others.Count + 1 > playback.Settings.EncodesPerViewer + spare || server > playback.Settings.EncodesPerServer + spare))
        {
            logger.LogInformation("Playback {Playback}: encode limit reached, stopping {Level}", id, others[0].Id);
            _ = StopLevel(others[0].Id);
            playback.Levels.Remove(others[0]);
            others.RemoveAt(0);
            server--;
        }
    }

    private Playback? Find(string id, Owner owner)
    {
        if (!_playbacks.TryGetValue(id, out var playback))
        {
            _playbacks[id] = playback = new Playback(owner);
        }

        if (playback.Owner.User != owner.User)
        {
            return null;
        }

        playback.LastSeen = time.GetUtcNow();
        return playback;
    }

    private Task StopLevel(string levelId)
    {
        // Jellyfin forgets an encode as soon as it begins to stop it, so a second stop ends before the first one has deleted the files
        var earlier = _stopping.GetValueOrDefault(levelId, Task.CompletedTask);
        var task = Run();
        if (!task.IsCompleted)
        {
            _stopping[levelId] = task;
            task.ContinueWith(
                _ =>
                {
                    lock (_lock)
                    {
                        if (_stopping.TryGetValue(levelId, out var current) && current == task)
                        {
                            _stopping.Remove(levelId);
                        }
                    }
                },
                TaskScheduler.Default);
        }

        return task;

        async Task Run()
        {
            try
            {
                await stop(levelId).ConfigureAwait(false);
            }
            catch (Exception e)
            {
                logger.LogWarning(e, "Could not stop {Level}", levelId);
            }

            await earlier.ConfigureAwait(false);
        }
    }

    private sealed class Playback(Owner owner)
    {
        public Owner Owner { get; } = owner;

        public string? Current { get; set; }

        public PluginConfiguration Settings { get; set; } = new();

        /// <summary>Gets or sets when the viewer first asked for the current level.</summary>
        public DateTimeOffset OpenedAt { get; set; }

        /// <summary>Gets or sets the last level the log has a line about.</summary>
        public string? Announced { get; set; }

        public Chunk? LastChunk { get; set; }

        /// <summary>Gets or sets how many requests for chunks the current level answered since the viewer moved to it or skipped.</summary>
        public int InARow { get; set; }

        /// <summary>Gets or sets how many more answered requests the player gets to settle. Above 0 only after a skip.</summary>
        public int PatienceLeft { get; set; }

        public LevelRequest? LikelyNext { get; set; }

        public DateTimeOffset LastSeen { get; set; }

        /// <summary>Gets the levels in the order they were last used.</summary>
        public List<LevelUse> Levels { get; } = [];
    }

    private sealed class LevelUse(string id)
    {
        public string Id { get; } = id;

        public int Waiting { get; set; }
    }
}
