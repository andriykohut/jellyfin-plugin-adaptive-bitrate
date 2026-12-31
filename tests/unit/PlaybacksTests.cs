using Jellyfin.Plugin.AdaptiveBitrateStreaming;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace UnitTests;

public class PlaybacksTests
{
    private static readonly Owner Ann = new(Guid.NewGuid(), "phone", Guid.NewGuid());
    private static readonly Owner Bob = new(Guid.NewGuid(), "tv", Guid.NewGuid());
    private static readonly Chunk Tenth = new(10, 300_000_000, 30_000_000);

    private static readonly LevelRequest Best = new("film-abr14", new Dictionary<string, object?>());

    private readonly HashSet<string> _encoding = [];
    private readonly List<string> _stopped = [];
    private readonly Clock _clock = new();
    private TaskCompletionSource? _slowStop;
    private readonly Playbacks _playbacks;

    public PlaybacksTests()
        => _playbacks = new Playbacks(_encoding.Contains, Stop, _clock, NullLogger<Playbacks>.Instance);

    [Fact]
    public async Task The_level_used_longest_ago_stops_when_the_viewer_reaches_the_limit()
    {
        await Watch("film-abr3", Ann);
        await Watch("film-abr2", Ann);
        Assert.Empty(_stopped);
        await Watch("film-abr1", Ann);
        Assert.Equal(["film-abr3"], _stopped);
    }

    [Fact]
    public async Task With_a_limit_of_one_the_old_level_stops_at_once()
    {
        var one = new PluginConfiguration { EncodesPerViewer = 1 };
        await Watch("film-abr2", Ann, one);
        await Watch("film-abr1", Ann, one);
        Assert.Equal(["film-abr2"], _stopped);
    }

    [Fact]
    public async Task Going_back_to_a_level_keeps_it()
    {
        await Watch("film-abr3", Ann);
        await Watch("film-abr2", Ann);
        await Watch("film-abr3", Ann);
        await Watch("film-abr1", Ann);
        Assert.Equal(["film-abr2"], _stopped);
    }

    [Fact]
    public async Task A_level_that_finished_encoding_does_not_count()
    {
        await Watch("film-abr3", Ann);
        await Watch("film-abr2", Ann);
        _encoding.Remove("film-abr3");
        await Watch("film-abr1", Ann);
        Assert.Empty(_stopped);
    }

    [Fact]
    public async Task A_level_still_waiting_for_its_first_chunk_counts()
    {
        await _playbacks.Enter("film-abr4", Ann, new PluginConfiguration());
        await _playbacks.Enter("film-abr3", Ann, new PluginConfiguration());
        await _playbacks.Enter("film-abr2", Ann, new PluginConfiguration());
        await _playbacks.Enter("film-abr1", Ann, new PluginConfiguration());
        Assert.Equal(["film-abr4"], _stopped);
    }

    [Fact]
    public async Task The_older_levels_stay_until_the_new_one_has_delivered_a_chunk()
    {
        await Watch("film-abr3", Ann);
        await Watch("film-abr2", Ann);
        await _playbacks.Enter("film-abr1", Ann, new PluginConfiguration());
        _playbacks.Left("film-abr1", null);
        await _playbacks.Enter("film-abr1", Ann, new PluginConfiguration());
        Assert.Empty(_stopped);
        _playbacks.Left("film-abr1", Tenth);
        Assert.Equal(["film-abr3"], _stopped);
    }

    [Fact]
    public async Task A_late_chunk_of_the_old_level_stops_nothing()
    {
        await Watch("film-abr3", Ann);
        await Watch("film-abr2", Ann);
        await _playbacks.Enter("film-abr2", Ann, new PluginConfiguration());
        await _playbacks.Enter("film-abr1", Ann, new PluginConfiguration());
        _playbacks.Left("film-abr2", Tenth);
        Assert.Empty(_stopped);
    }

    [Fact]
    public async Task At_the_server_limit_a_switch_stops_only_the_viewers_own_level()
    {
        var two = new PluginConfiguration { EncodesPerServer = 2 };
        await Watch("bobs-abr3", Bob, two);
        await Watch("anns-abr3", Ann, two);
        await Watch("anns-abr1", Ann, two);
        Assert.Equal(["anns-abr3"], _stopped);
    }

    [Fact]
    public async Task Encodes_counts_every_film_at_least_once()
    {
        _playbacks.Begin("starting", Bob, null);
        await Watch("film-abr3", Ann);
        await Watch("film-abr2", Ann);
        Assert.Equal(3, _playbacks.EncodesBesides(new Owner(Guid.NewGuid(), "other", Guid.NewGuid())));
    }

    [Fact]
    public async Task Encodes_leaves_out_the_same_viewers_earlier_session_of_the_film()
    {
        await Watch("film-abr3", Ann);
        Assert.Equal(0, _playbacks.EncodesBesides(Ann));
        Assert.Equal(1, _playbacks.EncodesBesides(Ann with { Item = Guid.NewGuid() }));
    }

    [Fact]
    public async Task A_level_that_is_still_stopping_can_only_be_entered_afterwards()
    {
        await Watch("film-abr3", Ann);
        await Watch("film-abr2", Ann);
        _slowStop = new TaskCompletionSource();
        await Watch("film-abr1", Ann);
        var back = _playbacks.Enter("film-abr3", Ann, new PluginConfiguration());
        Assert.False(back.IsCompleted);
        _slowStop.SetResult();
        await back.WaitAsync(TimeSpan.FromSeconds(5));
    }

    [Fact]
    public async Task An_encode_started_while_the_film_ended_is_stopped()
    {
        await Watch("film-abr3", Ann);
        await Watch("film-abr2", Ann);
        _slowStop = new TaskCompletionSource();
        await Watch("film-abr1", Ann);
        var back = _playbacks.Enter("film-abr3", Ann, new PluginConfiguration());
        var end = _playbacks.End("film", Ann.User, "stopped");
        _slowStop.SetResult();
        await Task.WhenAll(back, end).WaitAsync(TimeSpan.FromSeconds(5));
        _encoding.Add("film-abr3");
        _playbacks.Left("film-abr3", Tenth);
        Assert.DoesNotContain("film-abr3", _encoding);
    }

    [Fact]
    public async Task An_encode_started_for_a_level_that_was_dropped_meanwhile_is_stopped()
    {
        foreach (var level in new[] { "film-abr4", "film-abr3", "film-abr2", "film-abr1" })
        {
            await _playbacks.Enter(level, Ann, new PluginConfiguration());
        }

        _encoding.Add("film-abr4");
        _playbacks.Left("film-abr4", Tenth);
        Assert.DoesNotContain("film-abr4", _encoding);
    }

    [Fact]
    public async Task A_level_stopped_twice_can_only_be_entered_after_both()
    {
        var first = _slowStop = new TaskCompletionSource();
        foreach (var level in new[] { "film-abr4", "film-abr3", "film-abr2", "film-abr1" })
        {
            await _playbacks.Enter(level, Ann, new PluginConfiguration());
        }

        var second = _slowStop = new TaskCompletionSource();
        _playbacks.Left("film-abr4", null);
        second.SetResult();
        var back = _playbacks.Enter("film-abr4", Ann, new PluginConfiguration());
        await Task.WhenAny(back, Task.Delay(300));
        Assert.False(back.IsCompleted);
        first.SetResult();
        await back.WaitAsync(TimeSpan.FromSeconds(5));
    }

    [Fact]
    public async Task Remembers_the_last_chunk_and_notices_a_change_of_level()
    {
        var first = await _playbacks.Enter("film-abr3", Ann, new PluginConfiguration(), Tenth);
        _playbacks.Left("film-abr3", Tenth);
        var second = await _playbacks.Enter("film-abr2", Ann, new PluginConfiguration());
        _playbacks.Left("film-abr2", null);
        var third = await _playbacks.Enter("film-abr2", Ann, new PluginConfiguration());
        Assert.Equal(new Entered(null, false), first);
        Assert.Equal(new Entered(Tenth, true), second);
        Assert.Equal(new Entered(Tenth, false), third);
    }

    [Fact]
    public async Task Remembers_the_chunk_asked_for_last_even_when_an_older_one_arrives_later()
    {
        var skippedTo = new Chunk(50, 50 * Tenth.LengthTicks, Tenth.LengthTicks);
        await _playbacks.Enter("film-abr3", Ann, new PluginConfiguration(), Tenth);
        await _playbacks.Enter("film-abr3", Ann, new PluginConfiguration(), skippedTo);
        _playbacks.Left("film-abr3", Tenth);
        _playbacks.Left("film-abr3", null);
        Assert.Equal(new Entered(skippedTo, true), await _playbacks.Enter("film-abr1", Ann, new PluginConfiguration()));
    }

    [Theory]
    [InlineData(300)]
    [InlineData(-300)]
    [InlineData(27)]
    public async Task After_a_skip_the_older_levels_stay_until_the_viewer_got_three_chunks_in_a_row(int seconds)
    {
        await Watch("film-abr3", Ann, at: 1000);
        await Watch("film-abr2", Ann, at: 1000);
        await Watch("film-abr2", Ann, at: 1000 + seconds);
        await Watch("film-abr1", Ann, at: 1000 + seconds);
        await Watch("film-abr1", Ann, at: 1003 + seconds);
        Assert.Empty(_stopped);
        await Watch("film-abr1", Ann, at: 1006 + seconds);
        Assert.Equal(["film-abr3"], _stopped);
    }

    [Theory]
    [InlineData(24)]
    [InlineData(3)]
    [InlineData(0)]
    [InlineData(-24)]
    public async Task A_chunk_close_to_the_last_one_is_no_skip(int seconds)
    {
        await Watch("film-abr3", Ann, at: 1000);
        await Watch("film-abr2", Ann, at: 1000);
        await Watch("film-abr1", Ann, at: 1000 + seconds);
        Assert.Equal(["film-abr3"], _stopped);
    }

    [Fact]
    public async Task After_a_skip_a_player_that_tries_three_levels_in_turn_loses_none_of_them()
    {
        await Watch("film-abr3", Ann, at: 0);
        for (var i = 0; i < 9; i++)
        {
            await Watch($"film-abr{i % 3 + 1}", Ann, at: 300 + (3 * i));
        }

        Assert.Empty(_stopped);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    public async Task After_a_skip_a_player_that_never_settles_is_held_to_the_limit_from_the_tenth_chunk_on(int limit)
    {
        var settings = new PluginConfiguration { EncodesPerViewer = limit };
        await Watch("film-abr0", Ann, settings, at: 0);
        for (var i = 1; i <= 40; i++)
        {
            await Watch($"film-abr{i % (limit + 1)}", Ann, settings, at: 300 + (3 * i));
            Assert.True(_encoding.Count <= limit || i < 10, $"{_encoding.Count} encodes after chunk {i}");
        }
    }

    [Theory]
    [InlineData(2, 9)]
    [InlineData(9, 2)]
    public async Task After_a_skip_there_is_never_more_than_one_encode_over_the_limits(int viewer, int server)
    {
        var settings = new PluginConfiguration { EncodesPerViewer = viewer, EncodesPerServer = server };
        await Watch("film-abr0", Ann, settings, at: 0);
        for (var i = 1; i <= 5; i++)
        {
            await Watch($"film-abr{i}", Ann, settings, at: 300 + (3 * i));
            Assert.InRange(_encoding.Count, 1, 3);
        }

        Assert.Equal(3, _encoding.Count);
    }

    [Fact]
    public async Task Another_skip_gives_the_player_the_full_time_to_settle_again()
    {
        await Watch("film-abr1", Ann, at: 0);
        for (var i = 0; i < 9; i++)
        {
            await Watch($"film-abr{i % 3 + 1}", Ann, at: 300 + (3 * i));
        }

        for (var i = 0; i < 9; i++)
        {
            await Watch($"film-abr{i % 3 + 1}", Ann, at: 900 + (3 * i));
        }

        Assert.Empty(_stopped);
    }

    [Fact]
    public async Task Once_the_viewer_settled_after_a_skip_one_chunk_is_enough_again()
    {
        await Watch("film-abr3", Ann, at: 0);
        await Watch("film-abr2", Ann, at: 300);
        await Watch("film-abr2", Ann, at: 303);
        await Watch("film-abr2", Ann, at: 306);
        await Watch("film-abr1", Ann, at: 309);
        Assert.Equal(["film-abr3"], _stopped);
    }

    [Fact]
    public async Task Chunks_from_before_the_skip_do_not_count_as_settled()
    {
        await Watch("film-abr3", Ann, at: 0);
        await Watch("film-abr2", Ann, at: 3);
        await Watch("film-abr2", Ann, at: 6);
        await Watch("film-abr2", Ann, at: 9);
        await Watch("film-abr2", Ann, at: 300);
        await Watch("film-abr1", Ann, at: 303);
        Assert.Empty(_stopped);
    }

    [Fact]
    public async Task Knows_the_current_level_for_its_owner_only()
    {
        await Watch("film-abr3", Ann);
        await Watch("film-abr2", Ann);
        Assert.Equal("film-abr2", _playbacks.CurrentLevel("film", Ann.User));
        Assert.Null(_playbacks.CurrentLevel("film", Bob.User));
        Assert.Null(_playbacks.CurrentLevel("other", Ann.User));
    }

    [Fact]
    public async Task Ending_stops_every_level_including_finished_ones()
    {
        await Watch("film-abr3", Ann);
        await Watch("film-abr2", Ann);
        _encoding.Remove("film-abr3");
        await _playbacks.End("film", Ann.User, "stopped");
        Assert.Equal(["film-abr2", "film-abr3"], _stopped.Order());
        Assert.Null(_playbacks.CurrentLevel("film", Ann.User));
    }

    [Fact]
    public async Task Another_user_can_neither_end_nor_take_over_a_film()
    {
        await Watch("film-abr3", Ann);
        await Watch("film-abr2", Bob);
        _playbacks.Begin("film", Bob, null);
        await _playbacks.End("film", Bob.User, "stopped");
        Assert.DoesNotContain("film-abr3", _stopped);
        Assert.Equal("film-abr3", _playbacks.CurrentLevel("film", Ann.User));
    }

    [Fact]
    public async Task Only_silent_viewers_are_cleaned_up()
    {
        await Watch("silent-abr1", Ann);
        await Watch("paused-abr1", Bob);
        _clock.Now += TimeSpan.FromMinutes(4);
        _playbacks.CurrentLevel("paused", Bob.User);
        _clock.Now += TimeSpan.FromMinutes(1.5);
        await _playbacks.EndAbandoned(TimeSpan.FromMinutes(5));
        Assert.Equal(["silent-abr1"], _stopped);
    }

    [Fact]
    public async Task A_stop_that_fails_disturbs_nobody()
    {
        var broken = new Playbacks(_ => true, _ => throw new InvalidOperationException(), _clock, NullLogger<Playbacks>.Instance);
        await broken.Enter("film-abr2", Ann, new PluginConfiguration { EncodesPerViewer = 1 });
        await broken.Enter("film-abr1", Ann, new PluginConfiguration { EncodesPerViewer = 1 });
        broken.Left("film-abr1", Tenth);
        await broken.End("film", Ann.User, "stopped");
    }

    [Fact]
    public async Task Ids_that_are_not_levels_are_ignored()
    {
        Assert.Equal(new Entered(null, false), await _playbacks.Enter("film", Ann, new PluginConfiguration()));
        await _playbacks.End(string.Empty, Ann.User, "stopped");
        Assert.Empty(_stopped);
    }

    [Fact]
    public async Task The_likely_next_level_is_opened_early_once()
    {
        _playbacks.Begin("film", Ann, Best);
        await Watch("film-abr4", Ann);
        Assert.Equal(Best, _playbacks.TakeLikelyNext("film-abr4", new PluginConfiguration()));
        Assert.Null(_playbacks.TakeLikelyNext("film-abr4", new PluginConfiguration()));
        Assert.Equal("film-abr4", _playbacks.CurrentLevel("film", Ann.User));
    }

    [Fact]
    public async Task Nothing_is_opened_early_when_the_viewer_is_already_there()
    {
        _playbacks.Begin("film", Ann, Best);
        await Watch(Best.Id, Ann);
        Assert.Null(_playbacks.TakeLikelyNext(Best.Id, new PluginConfiguration()));
    }

    [Theory]
    [InlineData(1, 4)]
    [InlineData(2, 1)]
    public async Task Nothing_is_opened_early_without_room_for_another_encode(int perViewer, int perServer)
    {
        var settings = new PluginConfiguration { EncodesPerViewer = perViewer, EncodesPerServer = perServer };
        _playbacks.Begin("film", Ann, Best);
        await Watch("film-abr4", Ann, settings);
        Assert.Null(_playbacks.TakeLikelyNext("film-abr4", settings));
    }

    [Fact]
    public async Task A_level_opened_early_counts_and_is_the_first_to_go()
    {
        _playbacks.Begin("film", Ann, Best);
        await Watch("film-abr4", Ann);
        _playbacks.TakeLikelyNext("film-abr4", new PluginConfiguration());
        await Watch("film-abr1", Ann);
        Assert.Equal([Best.Id], _stopped);
    }

    [Fact]
    public async Task A_level_opened_early_is_cleaned_up_at_the_end()
    {
        _playbacks.Begin("film", Ann, Best);
        await Watch("film-abr4", Ann);
        _playbacks.TakeLikelyNext("film-abr4", new PluginConfiguration());
        await _playbacks.End("film", Ann.User, "stopped");
        Assert.Equal([Best.Id, "film-abr4"], _stopped.Order(StringComparer.Ordinal));
    }

    /// <summary>Gets one chunk of a level, at the given second of the film if that matters.</summary>
    private async Task Watch(string level, Owner owner, PluginConfiguration? settings = null, int? at = null)
    {
        var asked = at is { } second ? new Chunk(second / 3, TimeSpan.FromSeconds(second).Ticks, Tenth.LengthTicks) : null;
        await _playbacks.Enter(level, owner, settings ?? new PluginConfiguration(), asked);
        _encoding.Add(level);
        _playbacks.Left(level, Tenth);
    }

    private Task Stop(string level)
    {
        _stopped.Add(level);
        _encoding.Remove(level);
        return _slowStop?.Task ?? Task.CompletedTask;
    }

    private sealed class Clock : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = DateTimeOffset.UnixEpoch;

        public override DateTimeOffset GetUtcNow() => Now;
    }
}
