using DownloadManager.App.Engine;

namespace DownloadManager.Tests;

/// <summary>The order Segments and Fragments are handed to connections (watch-while-downloading 01).</summary>
public class FetchQueueTests
{
    static List<int> TakeAll(FetchQueue q)
    {
        var taken = new List<int>();
        while (q.TryTake(out var i, out _)) taken.Add(i);
        return taken;
    }

    [Fact]
    public void Hands_out_indexes_in_order_skipping_those_on_disk()
    {
        var q = new FetchQueue(6, i => i is 1 or 4);
        Assert.Equal([0, 2, 3, 5], TakeAll(q));
        Assert.False(q.HasWork);
        Assert.Equal(4, q.Remaining);
    }

    [Fact]
    public void Starts_at_the_play_position_then_wraps_round_to_what_was_skipped()
    {
        var q = new FetchQueue(6);
        q.MoveTo(3);
        Assert.Equal([3, 4, 5, 0, 1, 2], TakeAll(q));
    }

    [Fact]
    public void A_released_index_is_taken_again_first()
    {
        var q = new FetchQueue(4);
        Assert.True(q.TryTake(out var a, out _));
        Assert.True(q.TryTake(out var b, out _));
        q.Release(a);
        Assert.True(q.TryTake(out var again, out _));
        Assert.Equal(a, again);
        q.Complete(b);
        Assert.True(q.IsDone(b));
    }

    [Fact]
    public void Jumping_to_a_missing_index_stops_the_far_ones_in_flight()
    {
        var q = new FetchQueue(100) { Window = 4 };
        var tokens = new Dictionary<int, CancellationToken>();
        for (int k = 0; k < 3; k++) { q.TryTake(out var i, out var t); tokens[i] = t; } // 0, 1, 2
        q.MoveTo(50);
        Assert.All(tokens.Values, t => Assert.True(t.IsCancellationRequested));
        Assert.True(q.TryTake(out var next, out _));
        Assert.Equal(50, next);
    }

    [Fact]
    public void Reading_what_is_being_fetched_stops_nothing_but_a_jump_ahead_stops_what_is_behind()
    {
        var q = new FetchQueue(100) { Window = 4 };
        q.TryTake(out _, out var t0);
        q.TryTake(out _, out var t1);
        q.TryTake(out _, out var t2);
        q.MoveTo(1); // in flight already: every connection keeps going
        Assert.False(t0.IsCancellationRequested);
        Assert.False(t1.IsCancellationRequested);
        q.MoveTo(4); // missing: 0..2 are behind the player, their connections come here
        Assert.True(t0.IsCancellationRequested);
        Assert.True(t2.IsCancellationRequested);
        q.TryTake(out var next, out var t4);
        Assert.Equal(4, next);
        q.TryTake(out var five, out _);
        q.TryTake(out _, out var t6);
        q.TryTake(out _, out var t7);
        q.Release(five);
        q.MoveTo(5); // missing: 6 and 7 are just ahead (inside the window) and keep going; 4 is behind
        Assert.False(t6.IsCancellationRequested);
        Assert.False(t7.IsCancellationRequested);
        Assert.True(t4.IsCancellationRequested);
    }

    [Fact]
    public void Done_ranges_merge_neighbours()
    {
        var q = new FetchQueue(8, i => i is 0 or 1 or 2 or 5 or 7);
        Assert.Equal([(0, 2), (5, 5), (7, 7)], q.DoneRanges());
    }
}
