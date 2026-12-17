namespace DownloadManager.App.Engine;

/// <summary>
/// Hands out the Segments or Fragments of one Track, by index, to its connections: always the first one that is
/// neither on disk nor in flight, starting at the Play Position and wrapping round to the start. So the Track fills
/// in order like a player's buffer, at full speed, and what a player skipped is filled afterwards.
/// When a player jumps to a missing index, the ones in flight far from it are stopped (each keeps what it fetched)
/// so their connections move there at once. Thread-safe.
/// </summary>
public sealed class FetchQueue
{
    readonly Lock gate = new();
    readonly bool[] done;
    readonly Dictionary<int, CancellationTokenSource> inFlight = new();
    readonly Pulse changed = new();
    int position;

    /// <param name="count">Segments or Fragments in the Track.</param>
    /// <param name="isDone">Which are already on disk (a resumed Download).</param>
    public FetchQueue(int count, Func<int, bool>? isDone = null)
    {
        done = new bool[count];
        for (int i = 0; i < count; i++) done[i] = isDone?.Invoke(i) ?? false;
    }

    public int Count => done.Length;

    /// <summary>Where the connections start looking (the player's last read).</summary>
    public int PlayPosition { get { lock (gate) return position; } }

    /// <summary>
    /// How many indexes after the Play Position count as "near": in flight there, they keep going when the player
    /// jumps. Set by the engine to about twice its connections.
    /// </summary>
    public int Window { get; set; } = 16;

    /// <summary>Signalled after every change (one done, progress noted by the engine): readers wait on it.</summary>
    public Pulse Changed => changed;

    public bool IsDone(int i) { lock (gate) return done[i]; }

    public bool AllDone { get { lock (gate) return Array.TrueForAll(done, d => d); } }

    public int DoneCount { get { lock (gate) return done.Count(d => d); } }

    /// <summary>True when some index is neither done nor in flight.</summary>
    public bool HasWork { get { lock (gate) return NextFree() >= 0; } }

    public int InFlightCount { get { lock (gate) return inFlight.Count; } }

    /// <summary>Indexes not done yet (in flight or waiting): more connections than this would have nothing to do.</summary>
    public int Remaining { get { lock (gate) return done.Count(d => !d); } }

    /// <summary>
    /// The next index to fetch and a token that is cancelled if a player's jump makes it wait (then
    /// <see cref="Release"/> it). False when every index is done or in flight.
    /// </summary>
    public bool TryTake(out int index, out CancellationToken stop)
    {
        lock (gate)
        {
            index = NextFree();
            if (index < 0) { stop = default; return false; }
            var cts = new CancellationTokenSource();
            inFlight[index] = cts;
            stop = cts.Token;
            return true;
        }
    }

    int NextFree()
    {
        for (int k = 0; k < done.Length; k++)
        {
            var i = (position + k) % done.Length;
            if (!done[i] && !inFlight.ContainsKey(i)) return i;
        }
        return -1;
    }

    /// <summary>The index is complete on disk.</summary>
    public void Complete(int index)
    {
        lock (gate)
        {
            done[index] = true;
            if (inFlight.Remove(index, out var cts)) cts.Dispose();
        }
        changed.Signal();
    }

    /// <summary>The index was stopped or failed: it goes back to the queue (its partial bytes, if any, are kept by the engine).</summary>
    public void Release(int index)
    {
        lock (gate)
        {
            if (inFlight.Remove(index, out var cts)) cts.Dispose();
        }
        changed.Signal();
    }

    /// <summary>
    /// A player reads at <paramref name="index"/>: the connections now start from there. If it is missing and nobody
    /// fetches it, the indexes in flight outside the window after it are stopped so their connections come here.
    /// </summary>
    public void MoveTo(int index)
    {
        List<CancellationTokenSource> stop = [];
        lock (gate)
        {
            index = Math.Clamp(index, 0, Math.Max(0, done.Length - 1));
            position = index;
            if (done.Length == 0 || done[index] || inFlight.ContainsKey(index)) return;
            foreach (var (i, cts) in inFlight)
                if (i < index || i >= index + Math.Max(1, Window)) stop.Add(cts);
        }
        foreach (var cts in stop)
        {
            try { cts.Cancel(); } catch (ObjectDisposedException) { /* just finished */ }
        }
    }

    /// <summary>Done indexes as ranges [From, To] (inclusive).</summary>
    public IReadOnlyList<(int From, int To)> DoneRanges()
    {
        var ranges = new List<(int, int)>();
        lock (gate)
        {
            for (int i = 0; i < done.Length; i++)
            {
                if (!done[i]) continue;
                var from = i;
                while (i + 1 < done.Length && done[i + 1]) i++;
                ranges.Add((from, i));
            }
        }
        return ranges;
    }
}

/// <summary>A signal readers can await repeatedly: each <see cref="Signal"/> completes the current wait.</summary>
public sealed class Pulse
{
    TaskCompletionSource next = New();

    static TaskCompletionSource New() => new(TaskCreationOptions.RunContinuationsAsynchronously);

    /// <summary>Completes on the next <see cref="Signal"/>.</summary>
    public Task Next => Volatile.Read(ref next).Task;

    public void Signal() => Interlocked.Exchange(ref next, New()).TrySetResult();

    /// <summary>Waits for the next signal, at most <paramref name="timeout"/> (so a reader also sees what it missed).</summary>
    public async Task WaitAsync(TimeSpan timeout, CancellationToken ct)
    {
        try { await Next.WaitAsync(timeout, ct); }
        catch (TimeoutException) { }
    }
}

/// <summary>
/// What a running Download shares with its engine while it runs: the connection count to use (can change at any
/// time; engines read it between Segments / Fragments) and the Tracks a player can read.
/// </summary>
public sealed class TransferControl(Func<bool, int> connections, TransferControl? parent = null)
{
    // Include saved pieces in the total, but loading a checkpoint is not recovery.
    long completed;
    internal long Completed => Interlocked.Read(ref completed);
    internal void CountSaved(int count)
    {
        Interlocked.Add(ref completed, count);
        parent?.CountSaved(count);
    }
    volatile bool recovered;
    internal bool Recovered => recovered;
    internal void MarkRecovered()
    {
        Interlocked.Increment(ref completed);
        recovered = true;
        parent?.MarkRecovered();
    }

    /// <summary>Connections for a plain-file Track (<paramref name="fragments"/> false) or an HLS / DASH Track.</summary>
    public int ConnectionsFor(bool fragments) => connections(fragments);

    volatile IReadOnlyList<PlaybackTrack> tracks = [];

    /// <summary>The Tracks a player can read while it downloads (empty until the engine knows them).</summary>
    public IReadOnlyList<PlaybackTrack> Tracks => tracks;

    public void SetTracks(IReadOnlyList<PlaybackTrack> value) => tracks = value;

    /// <summary>For a test or a run that needs no control: fixed connection counts.</summary>
    public static TransferControl Fixed(int files, int streams) => new(f => f ? streams : files);
}
