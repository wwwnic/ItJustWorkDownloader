using System.Collections.Concurrent;
using System.Diagnostics;
using DownloadManager.App.Engine;
using DownloadManager.App.Settings;

namespace DownloadManager.App.Downloads;

/// <summary>Create Download input (HTTP API). Force: ticket 08 (duplicate warning).</summary>
public sealed record NewDownload(string? PageUrl, string? MediaUrl, string FormatId, string? FormatLabel, string? Title);

/// <summary>
/// Owns the Download state machine. Ticket 02: every new Download starts immediately
/// (ticket 05 adds the max-3 rule + Waiting). Live progress is kept in memory and written to the
/// store at most every <see cref="SaveInterval"/>, plus on every state change.
/// Stopping the App cancels running Engine runs without touching their stored state.
/// </summary>
public sealed class DownloadScheduler(DownloadStore store, IEngine engine, AppSettings settings, ILogger<DownloadScheduler> log)
    : IHostedService
{
    static readonly TimeSpan SaveInterval = TimeSpan.FromMilliseconds(500);

    readonly Lock createGate = new();
    readonly CancellationTokenSource stopping = new();
    readonly ConcurrentDictionary<long, Task> running = new();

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
            d.OutputStem = FileNames.FreeStem(settings.DownloadFolder, d.Title, store.IsStemTaken);
            store.Insert(d);
        }
        Start(d.Clone());
        return d;
    }

    void Start(Download d)
    {
        var ct = stopping.Token;
        var task = Task.Run(() => RunAsync(d, ct));
        running[d.Id] = task;
        task.ContinueWith(_ => running.TryRemove(KeyValuePair.Create(d.Id, task)), TaskScheduler.Default);
    }

    async Task RunAsync(Download d, CancellationToken ct)
    {
        var gate = new Lock();
        var lastSave = Stopwatch.StartNew();
        var progress = new SyncProgress(p =>
        {
            lock (gate)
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
            lock (gate)
            {
                var size = new FileInfo(outcome.FilePath).Length;
                d.State = DownloadState.Done;
                d.FilePath = outcome.FilePath;
                d.DownloadedBytes = size;
                d.TotalBytes = size;
                d.ProgressPercent = 100;
                d.SpeedBytesPerSecond = null;
                store.Update(d);
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            // App stopping: leave the stored state as is (startup turns it into Paused, ticket 06).
        }
        catch (Exception e)
        {
            if (e is not EngineException) log.LogError(e, "Download {Id} crashed", d.Id);
            lock (gate)
            {
                if (ct.IsCancellationRequested) return;
                d.State = DownloadState.Failed;
                d.ErrorMessage = e.Message;
                d.SpeedBytesPerSecond = null;
                store.Update(d);
            }
        }
    }

    static string? Blank(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();

    public Task StartAsync(CancellationToken ct) => Task.CompletedTask;

    public async Task StopAsync(CancellationToken ct)
    {
        await stopping.CancelAsync();
        try { await Task.WhenAll(running.Values).WaitAsync(ct); }
        catch (OperationCanceledException) { /* host gave up waiting */ }
    }

    /// <summary>IProgress that reports synchronously, in order (Progress&lt;T&gt; posts to the thread pool).</summary>
    sealed class SyncProgress(Action<DownloadProgress> report) : IProgress<DownloadProgress>
    {
        public void Report(DownloadProgress value) => report(value);
    }
}
