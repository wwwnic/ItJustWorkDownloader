using System.Collections.Concurrent;
using System.Diagnostics;
using DownloadManager.App.Engine;
using DownloadManager.App.Settings;

namespace DownloadManager.App.Downloads;

/// <summary>Create Download input (HTTP API). Duplicate check / force: ticket 08.</summary>
public sealed record NewDownload(string? PageUrl, string? MediaUrl, string FormatId, string? FormatLabel, string? Title);

/// <summary>
/// Owns the Download state machine. Ticket 02: every new Download starts immediately
/// (ticket 05 adds the max-3 rule + Waiting). Live progress of running Downloads is kept in memory
/// (<see cref="List"/> overlays it) and written to the store at most every <see cref="SaveInterval"/>,
/// plus on every state change. Stopping the App cancels running Engine runs without touching their
/// stored state.
/// </summary>
public sealed class DownloadScheduler(DownloadStore store, IEngine engine, AppSettings settings, ILogger<DownloadScheduler> log)
    : IHostedService
{
    static readonly TimeSpan SaveInterval = TimeSpan.FromMilliseconds(500);

    readonly Lock createGate = new();
    readonly CancellationTokenSource stopping = new();
    readonly ConcurrentDictionary<long, Run> running = new();

    /// <summary>A Download being fetched: its live copy (guarded by Gate) and the Engine task.</summary>
    sealed class Run(Download live)
    {
        public Download Live { get; } = live;
        public Lock Gate { get; } = new();
        public Task Task { get; set; } = Task.CompletedTask;
        public Download Snapshot() { lock (Gate) return Live.Clone(); }
    }

    /// <summary>The whole Download List, newest first, with live progress.</summary>
    public IReadOnlyList<Download> List() =>
        store.All().Select(d => running.TryGetValue(d.Id, out var r) ? r.Snapshot() : d).ToList();

    public Download Create(NewDownload input)
    {
        Download d;
        lock (createGate) // reserve the file name + insert atomically
        {
            d = new Download
            {
                PageUrl = Blank(input.PageUrl),
                MediaUrl = Blank(input.MediaUrl),
                Title = Blank(input.Title) ?? Blank(input.PageUrl) ?? input.MediaUrl ?? "",
                FormatId = input.FormatId,
                FormatLabel = Blank(input.FormatLabel) ?? input.FormatId,
                State = DownloadState.Downloading,
                CreatedAt = DateTimeOffset.UtcNow,
            };
            d.OutputStem = FileNames.FreeStem(settings.DownloadFolder, Blank(input.Title), store.IsStemTaken);
            store.Insert(d);
        }
        Start(d.Clone());
        return d;
    }

    void Start(Download d)
    {
        var run = new Run(d);
        var ct = stopping.Token;
        lock (run.Gate) // RunAsync waits for Task to be set before it can finish
        {
            running[d.Id] = run;
            run.Task = Task.Run(() => RunAsync(run, ct));
        }
    }

    async Task RunAsync(Run run, CancellationToken ct)
    {
        var d = run.Live;
        var lastSave = Stopwatch.StartNew();
        var progress = new SyncProgress(p =>
        {
            lock (run.Gate)
            {
                d.ProgressPercent = p.Percent;
                d.DownloadedBytes = p.DownloadedBytes;
                d.TotalBytes = p.TotalBytes;
                d.SpeedBytesPerSecond = p.SpeedBytesPerSecond;
                if (lastSave.Elapsed < SaveInterval || ct.IsCancellationRequested) return;
                lastSave.Restart();
                store.Update(d);
            }
        });

        try
        {
            var outcome = await engine.DownloadAsync(
                new DownloadRequest(d.SourceUrl, d.FormatId, d.OutputStem), progress, ct);
            var size = new FileInfo(outcome.FilePath).Length;
            Finish(run, () =>
            {
                d.State = DownloadState.Done;
                d.FilePath = outcome.FilePath;
                d.DownloadedBytes = size;
                d.TotalBytes = size;
                d.ProgressPercent = 100;
                d.SpeedBytesPerSecond = null;
            });
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            // App stopping: leave the stored state as is (startup turns it into Paused, ticket 06).
            running.TryRemove(d.Id, out _);
        }
        catch (Exception e)
        {
            if (e is not EngineException) log.LogError(e, "Download {Id} crashed", d.Id);
            Finish(run, () =>
            {
                d.State = DownloadState.Failed;
                d.ErrorMessage = e.Message;
                d.SpeedBytesPerSecond = null;
            });
        }
    }

    /// <summary>Applies the final state, saves it, then drops the live copy.</summary>
    void Finish(Run run, Action apply)
    {
        lock (run.Gate)
        {
            apply();
            store.Update(run.Live);
            running.TryRemove(run.Live.Id, out _);
        }
    }

    static string? Blank(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();

    public Task StartAsync(CancellationToken ct) => Task.CompletedTask;

    public async Task StopAsync(CancellationToken ct)
    {
        await stopping.CancelAsync();
        try { await Task.WhenAll(running.Values.Select(r => r.Task)).WaitAsync(ct); }
        catch (OperationCanceledException) { /* host gave up waiting */ }
    }

    /// <summary>IProgress that reports synchronously, in order (Progress&lt;T&gt; posts to the thread pool).</summary>
    sealed class SyncProgress(Action<DownloadProgress> report) : IProgress<DownloadProgress>
    {
        public void Report(DownloadProgress value) => report(value);
    }
}
