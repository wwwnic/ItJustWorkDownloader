using System.Collections.Concurrent;
using DownloadManager.App.Engine;
using DownloadManager.App.Http;

namespace DownloadManager.App.Downloads;

public sealed partial class DownloadScheduler
{
    readonly TimeProvider clock = timeProvider ?? TimeProvider.System;
    readonly ConcurrentDictionary<long, Check> checks = new();
    readonly Dictionary<string, DateTimeOffset> nextCheck = new(StringComparer.OrdinalIgnoreCase);

    sealed class Check(string host, DateTimeOffset dispatched, CancellationToken stopping)
    {
        public string Host { get; } = host;
        public DateTimeOffset PassAfter { get; } = dispatched + StartSpacing;
        public CancellationTokenSource Cancel { get; } = CancellationTokenSource.CreateLinkedTokenSource(stopping);
        public Task Task { get; set; } = Task.CompletedTask;
    }

    internal List<BatchDownloads.Item> Enqueue(List<BatchDownloads.Link> links, string mode, bool force, long? collectionId)
    {
        var results = new List<BatchDownloads.Item>();
        lock (gate)
        {
            var order = store.NextWaitingOrder();
            var rows = new List<(Download Row, string? Key)>();
            var lines = new List<int>();
            foreach (var link in links)
            {
                var key = DuplicateKey.For(link.Url);
                if (!force && FindPrevious(key) is { } duplicate)
                {
                    results.Add(new(link.Line, "duplicate", $"Already in the list — {duplicate.Title}", duplicate.Download?.Id));
                    continue;
                }
                var d = new Download
                {
                    Kind = link.Kind,
                    MediaUrl = link.Kind == DownloadKind.File ? link.Url : null,
                    PageUrl = link.Kind == DownloadKind.Video ? link.Url : null,
                    Title = link.Label,
                    BatchMode = mode,
                    ForceDuplicate = force,
                    State = DownloadState.Waiting,
                    CreatedAt = clock.GetUtcNow(),
                    WaitingOrder = order++,
                };
                rows.Add((d, key));
                lines.Add(link.Line);
            }
            // Commit all reservations together before any check can start.
            store.InsertBatch(rows, collectionId);
            if (rows.Count == 0) return results;
            for (var i = 0; i < rows.Count; i++)
                results.Add(new(lines[i], "added", Id: rows[i].Row.Id));
            StartWaiting();
        }
        return results;
    }

    // Shared one-shot wake up for preparation, recovery and server deadlines. Call under gate.
    ITimer? wake;
    DateTimeOffset? wakeDue;

    void WakeAt(DateTimeOffset at)
    {
        if (stopping.IsCancellationRequested || wakeDue <= at) return;
        var now = clock.GetUtcNow();
        wakeDue = at > now.AddDays(1) ? now.AddDays(1) : at;
        wake ??= clock.CreateTimer(_ =>
        {
            lock (gate)
            {
                wakeDue = null;
                StartWaiting();
            }
        }, null, Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
        var delay = wakeDue.Value - now;
        wake.Change(delay < TimeSpan.FromMilliseconds(1) ? TimeSpan.FromMilliseconds(1) : delay, Timeout.InfiniteTimeSpan);
        // Change takes a relative delay. The absolute deadline can pass between
        // reading the clock and arming the timer, including during a system suspend.
        if (wakeDue <= clock.GetUtcNow())
        {
            wake.Change(Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
            wakeDue = null;
            ThreadPool.QueueUserWorkItem(_ => StartWaiting());
        }
    }

    // Count checks at dispatch, not completion. An in-flight check reserves the host even if cancelled,
    // until the tool exits. All pastes share these counters and the same pacing deadlines.
    void PrepareAhead(List<Download> waiting, int ready)
    {
        var limit = settings.MaxDownloads;
        var available = limit + Math.Max(0, limit - downloading.Count) - ready - checks.Count;
        if (available <= 0 || checks.Count >= limit) return;
        var now = clock.GetUtcNow();
        foreach (var pair in nextCheck.Where(p => p.Value <= now).ToList()) nextCheck.Remove(pair.Key);
        foreach (var row in waiting)
        {
            if (reconnect > now) break;
            if (!row.NeedsCheck || checks.ContainsKey(row.Id)) continue;
            var host = new Uri(row.SourceUrl).IdnHost.TrimEnd('.');
            if (checks.Values.Any(c => c.Host.Equals(host, StringComparison.OrdinalIgnoreCase))) continue;
            if (nextCheck.TryGetValue(host, out var earliest))
            {
                WakeAt(earliest);
                continue;
            }
            var check = new Check(host, now, stopping.Token);
            checks[row.Id] = check;
            PaceReconnect();
            check.Task = Task.Run(() => CheckAsync(row, check));
            if (--available == 0 || checks.Count >= limit) break;
        }
    }

    async Task CheckAsync(Download row, Check check)
    {
        var ct = check.Cancel.Token;
        using var attempt = NetworkAttempt(ct);
        try
        {
            lock (gate)
            {
                if (ct.IsCancellationRequested || !Eligible(row, dispatched: true)) return;
                nextCheck[check.Host] = clock.GetUtcNow() + StartSpacing;
            }
            using var scope = policy?.Origin(row.SourceUrl);
            if (row.Kind == DownloadKind.File)
            {
                var probe = await fileEngine.ProbeAsync(new(row.SourceUrl, null, null, null), attempt.Token);
                if (probe.ContentType is "text/html" or "application/xhtml+xml" && probe.FileName is null)
                    throw new EngineException("This link returned a web page. Try Video or use the extension.");
                row.TotalBytes = probe.Size;
                row.FormatId = FileFormatId;
                row.FormatLabel = ConnectionsLabel(1);
                lock (gate)
                {
                    if (ct.IsCancellationRequested) return;
                    var name = probe.FileName ?? NameFromUrl(row.SourceUrl);
                    row.OutputStem = FileNames.FreeFilePath(settings.DownloadFolder, name, FilePathTaken);
                    row.Title = Path.GetFileName(row.OutputStem);
                    SaveChecked(row);
                }
            }
            else
            {
                using var deadline = CancellationTokenSource.CreateLinkedTokenSource(attempt.Token);
                deadline.CancelAfter(FormatLister.Deadline);
                var outcome = await formats.ListAsync(row.SourceUrl, null, null, null, deadline.Token);
                if (outcome.Response is not { } listing || listing.Formats.Count == 0)
                    throw outcome.Failure ?? new EngineException(outcome.Error ?? "No video found. Try File or use the extension.");
                // The picker orders formats by height, best first, then audio only.
                var best = listing.Formats[0];
                var title = TrimToNull(listing.Title)?.Replace(row.SourceUrl, row.Title);
                row.Title = title ?? row.Title;
                row.FormatId = best.Id;
                row.FormatLabel = TrimToNull(best.Label) ?? best.Id;
                row.SourceSizeBytes = best.ApproxSizeBytes > 0 ? best.ApproxSizeBytes : null;
                row.SizeIsExact = row.SourceSizeBytes != null && best.SizeIsExact;
                row.DurationSeconds = best.DurationSeconds > 0 ? best.DurationSeconds : null;
                lock (gate)
                {
                    if (ct.IsCancellationRequested) return;
                    row.OutputStem = FileNames.FreeStem(settings.DownloadFolder, title, StemTaken);
                    SaveChecked(row);
                }
            }
        }
        catch (Exception error)
        {
            lock (gate)
            {
                if (ct.IsCancellationRequested || store.Get(row.Id) is not { } d) return;
                if (attempt.IsCancellationRequested && RetryPolicy.IsTransient(error)) return;
                if (!TryRecover(d, error))
                {
                    d.State = DownloadState.Failed;
                    d.ErrorMessage = error is OperationCanceledException ? "The site took too long to answer."
                        : error.Message.Replace(d.SourceUrl, d.Title);
                }
                store.Update(d);
            }
        }
        finally
        {
            lock (gate)
            {
                checks.TryRemove(row.Id, out _);
                check.Cancel.Dispose();
                StartWaiting();
            }
        }
    }

    void SaveChecked(Download row)
    {
        row.ConnectionsOverride = store.Get(row.Id)!.ConnectionsOverride;
        ClearRecovery(row.Id);
        if (!WarnIfSimilar(row)) store.Update(row);
    }

    // Exact keys have been reserved since acceptance. Recheck fuzzy matches under the same lock
    // at preparation and first transfer, as other rows may have gained metadata in the meantime.
    bool WarnIfSimilar(Download d)
    {
        if (d.Kind != DownloadKind.Video || d.ForceDuplicate || FindSimilar(d) is not { } previous) return false;
        d.DuplicateWarning = true;
        d.State = DownloadState.Failed;
        d.ErrorMessage = $"Possible duplicate — {previous.Title}";
        store.Update(d);
        return true;
    }

    bool ConfirmReady(Download d)
    {
        if (d.BatchMode == null) return true;
        if (WarnIfSimilar(d)) return false;
        d.BatchMode = null;
        return true;
    }

    void CancelCheck(long id)
    {
        if (checks.TryGetValue(id, out var check)) check.Cancel.Cancel();
    }

    Task[] StopPreparations()
    {
        wake?.Dispose();
        return checks.Values.Select(c => c.Task).ToArray();
    }
}
