namespace DownloadManager.App.Engine;

/// <summary>What a Track holds: picture and sound, only the picture, or only the sound.</summary>
public enum TrackContent { Both, Video, Audio }

/// <summary>
/// One Track of a running Download as a player can read it, while it downloads. Reads wait for what isn't on disk
/// yet and move the Track's Play Position there.
/// </summary>
public abstract class PlaybackTrack(TrackContent content)
{
    public TrackContent Content { get; } = content;

    /// <summary>Signalled whenever more of the Track is on disk.</summary>
    public abstract Pulse Changed { get; }

    /// <summary>What is on disk, as merged fractions [From, To] of the Track (0..1).</summary>
    public abstract IReadOnlyList<(double From, double To)> Buffered();

    /// <summary>Merges ranges that touch, then keeps at most <paramref name="max"/> (the smallest gaps closed first).</summary>
    internal static IReadOnlyList<(double From, double To)> Merge(IEnumerable<(double From, double To)> ranges, int max = 100)
    {
        var list = new List<(double From, double To)>();
        foreach (var r in ranges.OrderBy(r => r.From))
        {
            if (list.Count > 0 && r.From <= list[^1].To + 1e-9) list[^1] = (list[^1].From, Math.Max(list[^1].To, r.To));
            else list.Add(r);
        }
        while (list.Count > max)
        {
            var gap = Enumerable.Range(0, list.Count - 1).MinBy(i => list[i + 1].From - list[i].To);
            list[gap] = (list[gap].From, list[gap + 1].To);
            list.RemoveAt(gap + 1);
        }
        return list;
    }
}

/// <summary>A plain file being written as Segments (<c>.part</c>, full size from the start).</summary>
public sealed class FileTrack(
    TrackContent content, string path, long size, string extension, FetchQueue queue,
    Func<long, long> available, Func<long, int> segmentAt, Func<IReadOnlyList<(long From, long To)>> onDisk)
    : PlaybackTrack(content)
{
    /// <summary>The partial file (renamed when complete: an open handle keeps working).</summary>
    public string Path { get; } = path;
    public long Size { get; } = size;
    /// <summary>File type of the finished file (".mp4"), for the player's content type.</summary>
    public string Extension { get; } = extension;

    public override Pulse Changed => queue.Changed;

    /// <summary>Bytes on disk from <paramref name="offset"/> on, without a gap (0 when that byte is missing).</summary>
    public long Available(long offset) => available(offset);

    /// <summary>A player reads at <paramref name="offset"/>: the connections fetch from there.</summary>
    public void MoveTo(long offset) => queue.MoveTo(segmentAt(offset));

    public override IReadOnlyList<(double From, double To)> Buffered() =>
        Size <= 0 ? [(0, 1)] : Merge(onDisk().Select(r => (r.From / (double)Size, (r.To + 1) / (double)Size)));
}

/// <summary>An HLS or DASH Track being fetched Fragment by Fragment, each saved as its own file.</summary>
public sealed class FragmentTrack(
    TrackContent content, FetchQueue queue, IReadOnlyList<double> durations, IReadOnlyList<bool> discontinuities,
    string? initPath, Func<int, string> fragmentPath, bool fragmentedMp4)
    : PlaybackTrack(content)
{
    public IReadOnlyList<double> Durations { get; } = durations;
    /// <summary>True for the Fragments that start a new timeline (#EXT-X-DISCONTINUITY before them).</summary>
    public IReadOnlyList<bool> Discontinuities { get; } = discontinuities;
    /// <summary>Init segment (fMP4 / DASH), or null.</summary>
    public string? InitPath { get; } = initPath;
    /// <summary>fMP4 Fragments (.m4s) rather than MPEG-TS (.ts).</summary>
    public bool FragmentedMp4 { get; } = fragmentedMp4;

    public int Count => Durations.Count;
    public string FragmentPath(int index) => fragmentPath(index);
    public bool IsDone(int index) => queue.IsDone(index);
    public void MoveTo(int index) => queue.MoveTo(index);
    public override Pulse Changed => queue.Changed;

    /// <summary>Waits until Fragment <paramref name="index"/> is on disk, moving the Play Position there.</summary>
    public async Task WaitAsync(int index, CancellationToken ct)
    {
        queue.MoveTo(index);
        while (!queue.IsDone(index)) await queue.Changed.WaitAsync(TimeSpan.FromSeconds(1), ct);
    }

    public override IReadOnlyList<(double From, double To)> Buffered()
    {
        var total = Durations.Sum();
        if (total <= 0) return Merge(queue.DoneRanges().Select(r => (r.From / (double)Count, (r.To + 1) / (double)Count)));
        var starts = new double[Count + 1];
        for (int i = 0; i < Count; i++) starts[i + 1] = starts[i] + Durations[i];
        return Merge(queue.DoneRanges().Select(r => (starts[r.From] / total, starts[r.To + 1] / total)));
    }
}
